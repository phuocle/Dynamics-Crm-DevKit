#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal sealed record GuidScanHit(
        string FilePath,
        int LineNumber,
        string OldGuid,
        string NewGuid,
        string ComponentType,
        string? LogicalName);

    internal sealed record GuidScanReport(
        int FilesScanned,
        int FilesWithHits,
        int TotalHits,
        int FilesModified,
        IReadOnlyList<GuidScanHit> Hits);

    /// <summary>
    /// Scans decompiled C# (.cs), WebResource (.js/.ts), and metadata (.xml/.json) files
    /// against an IdMapStore to detect or auto-replace stale source-environment GUIDs
    /// before dotnet build or upload to env_target.
    /// </summary>
    internal static class SmartGuidScanner
    {
        private static readonly HashSet<string> DefaultExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".js", ".ts", ".xml", ".json", ".xaml"
        };

        private static readonly Regex GuidRegex = new(
            @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
            RegexOptions.Compiled);

        public static GuidScanReport ScanDirectory(
            string rootDirectory,
            IdMapStore idMap,
            IEnumerable<string>? extensions = null,
            string? workspaceRoot = null) =>
            ProcessDirectory(rootDirectory, idMap, applyReplacements: false, extensions, workspaceRoot);

        public static GuidScanReport RewriteDirectory(
            string rootDirectory,
            IdMapStore idMap,
            IEnumerable<string>? extensions = null,
            string? workspaceRoot = null) =>
            ProcessDirectory(rootDirectory, idMap, applyReplacements: true, extensions, workspaceRoot);

        internal static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>
        /// Resolves symlinks / reparse points along the full path hierarchy (not just the final segment)
        /// so boundary checks always compare physical filesystem locations (R3-06).
        /// </summary>
        internal static string ResolvePhysicalPath(string path)
        {
            var full = Path.GetFullPath(path);
            try
            {
                if (File.Exists(full))
                {
                    var fi = new FileInfo(full);
                    if (fi.LinkTarget != null)
                    {
                        var resolved = File.ResolveLinkTarget(full, returnFinalTarget: true);
                        if (resolved != null)
                            full = Path.GetFullPath(resolved.FullName);
                    }
                }
                else if (Directory.Exists(full))
                {
                    var di = new DirectoryInfo(full);
                    if (di.LinkTarget != null)
                    {
                        var resolved = Directory.ResolveLinkTarget(full, returnFinalTarget: true);
                        if (resolved != null)
                            full = Path.GetFullPath(resolved.FullName);
                    }
                }
            }
            catch
            {
                // Fall through to ancestor walk
            }

            // Walk ancestors to catch symlinked parent directories (e.g. /workspace/link_dir/file.cs)
            var trailing = new Stack<string>();
            var cursor = full;
            while (!string.IsNullOrEmpty(cursor))
            {
                try
                {
                    if (Directory.Exists(cursor))
                    {
                        var resolvedDir = Directory.ResolveLinkTarget(cursor, returnFinalTarget: true);
                        if (resolvedDir != null)
                        {
                            var basePath = Path.GetFullPath(resolvedDir.FullName);
                            while (trailing.Count > 0)
                                basePath = Path.Combine(basePath, trailing.Pop());
                            return Path.GetFullPath(basePath);
                        }
                    }
                }
                catch
                {
                    // Ignore unresolvable intermediate segment and keep walking
                }

                var parent = Path.GetDirectoryName(cursor);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, cursor, PathComparison))
                    break;
                var name = Path.GetFileName(cursor);
                if (!string.IsNullOrEmpty(name))
                    trailing.Push(name);
                cursor = parent;
            }

            return full;
        }

        internal static bool IsPathInsideDirectory(string candidatePath, string boundaryRoot)
        {
            if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(boundaryRoot))
                return false;
            var physicalCandidate = ResolvePhysicalPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var physicalRoot = ResolvePhysicalPath(boundaryRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(physicalCandidate, physicalRoot, PathComparison))
                return true;
            return physicalCandidate.StartsWith(physicalRoot + Path.DirectorySeparatorChar, PathComparison);
        }

        private static GuidScanReport ProcessDirectory(
            string rootDirectory,
            IdMapStore idMap,
            bool applyReplacements,
            IEnumerable<string>? extensions,
            string? workspaceRoot)
        {
            ArgumentNullException.ThrowIfNull(idMap);
            if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
                return new GuidScanReport(0, 0, 0, 0, []);

            var physicalRootDir = ResolvePhysicalPath(rootDirectory);
            var physicalWorkspace = !string.IsNullOrWhiteSpace(workspaceRoot) ? ResolvePhysicalPath(workspaceRoot) : null;
            if (physicalWorkspace != null && !IsPathInsideDirectory(physicalRootDir, physicalWorkspace))
            {
                throw new InvalidOperationException(
                    $"Target directory '{physicalRootDir}' resolves outside workspace boundary '{physicalWorkspace}'.");
            }

            var allowedExts = extensions != null
                ? new HashSet<string>(extensions.Select(e => e.StartsWith('.') ? e : "." + e), StringComparer.OrdinalIgnoreCase)
                : DefaultExtensions;

            var hits = new List<GuidScanHit>();
            var filesScanned = 0;
            var filesWithHits = 0;
            var filesModified = 0;

            var files = Directory.EnumerateFiles(rootDirectory, "*", SearchOption.AllDirectories)
                .Where(f => allowedExts.Contains(Path.GetExtension(f)) &&
                            !IsIgnoredBuildDirectory(f) &&
                            !IsCheckpointMetadataFile(f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                // R3-06: Validate EVERY file's physical target stays inside rootDirectory (and workspaceRoot when provided)
                var physicalFile = ResolvePhysicalPath(file);
                if (!IsPathInsideDirectory(physicalFile, physicalRootDir) ||
                    (physicalWorkspace != null && !IsPathInsideDirectory(physicalFile, physicalWorkspace)))
                {
                    if (applyReplacements)
                    {
                        throw new InvalidOperationException(
                            $"Refusing to rewrite symlink/reparse file '{file}' whose physical target '{physicalFile}' resolves outside allowed boundary.");
                    }
                    continue;
                }

                filesScanned++;
                var content = File.ReadAllText(physicalFile);
                if (string.IsNullOrEmpty(content) || idMap.Count == 0)
                    continue;

                var fileHits = FindHitsInText(file, content, idMap);
                if (fileHits.Count == 0)
                    continue;

                filesWithHits++;
                hits.AddRange(fileHits);

                if (applyReplacements)
                {
                    var rewritten = idMap.RewriteGuidsInText(content, out var replacedCount);
                    if (replacedCount > 0 && !string.Equals(content, rewritten, StringComparison.Ordinal))
                    {
                        File.WriteAllText(physicalFile, rewritten, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                        filesModified++;
                    }
                }
            }

            return new GuidScanReport(filesScanned, filesWithHits, hits.Count, filesModified, hits);
        }

        private static List<GuidScanHit> FindHitsInText(string filePath, string content, IdMapStore idMap)
        {
            var hits = new List<GuidScanHit>();
            var lines = content.Replace("\r\n", "\n").Split('\n');

            for (var i = 0; i < lines.Length; i++)
            {
                var matches = GuidRegex.Matches(lines[i]);
                foreach (Match match in matches)
                {
                    if (idMap.TryGetUnambiguousEntry(match.Value, out var entry) && entry != null)
                    {
                        hits.Add(new GuidScanHit(
                            FilePath: filePath,
                            LineNumber: i + 1,
                            OldGuid: match.Value.ToLowerInvariant(),
                            NewGuid: entry.NewGuid,
                            ComponentType: entry.ComponentType,
                            LogicalName: entry.LogicalName));
                    }
                }
            }

            return hits;
        }

        private static bool IsIgnoredBuildDirectory(string filePath)
        {
            var sep = Path.DirectorySeparatorChar;
            return filePath.Contains($"{sep}bin{sep}", StringComparison.OrdinalIgnoreCase) ||
                   filePath.Contains($"{sep}obj{sep}", StringComparison.OrdinalIgnoreCase) ||
                   filePath.Contains($"{sep}.git{sep}", StringComparison.OrdinalIgnoreCase) ||
                   filePath.Contains($"{sep}node_modules{sep}", StringComparison.OrdinalIgnoreCase);
        }
        private static bool IsCheckpointMetadataFile(string fullPath)
        {
            var fileName = Path.GetFileName(fullPath);
            return string.Equals(fileName, "id-map.json", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(fileName, "manifest.json", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(fileName, "progress.json", StringComparison.OrdinalIgnoreCase);
        }
    }
}
