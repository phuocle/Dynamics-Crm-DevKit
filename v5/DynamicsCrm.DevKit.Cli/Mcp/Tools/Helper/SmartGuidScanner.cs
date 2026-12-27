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
            string? workspaceRoot = null,
            string? excludedFilePhysicalPath = null) =>
            ProcessDirectory(rootDirectory, idMap, applyReplacements: false, extensions, workspaceRoot, excludedFilePhysicalPath);

        public static GuidScanReport RewriteDirectory(
            string rootDirectory,
            IdMapStore idMap,
            IEnumerable<string>? extensions = null,
            string? workspaceRoot = null,
            string? excludedFilePhysicalPath = null) =>
            ProcessDirectory(rootDirectory, idMap, applyReplacements: true, extensions, workspaceRoot, excludedFilePhysicalPath);

        internal static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private const int MaxSymlinkHops = 40;

        /// <summary>
        /// R4-06: Fail-closed top-down physical path resolution. Resolves EVERY symbolic link and reparse point
        /// along all ancestor and leaf segments, detects symlink loops and broken links, and NEVER falls back
        /// to the logical path on error.
        /// </summary>
        internal static bool TryResolvePhysicalPath(string path, out string physicalPath, out string? error)
        {
            physicalPath = "";
            error = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "Path is empty.";
                return false;
            }

            try
            {
                var current = Path.GetFullPath(path);
                var hops = 0;

                while (true)
                {
                    var root = Path.GetPathRoot(current);
                    if (string.IsNullOrEmpty(root))
                    {
                        error = $"Cannot determine filesystem root for '{path}'.";
                        return false;
                    }

                    var remainder = current.Substring(root.Length);
                    var segments = remainder.Split(
                        [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                        StringSplitOptions.RemoveEmptyEntries);
                    var rebuilt = root;
                    var restarted = false;

                    for (var i = 0; i < segments.Length; i++)
                    {
                        rebuilt = Path.Combine(rebuilt, segments[i]);
                        FileSystemInfo? info = null;
                        if (File.Exists(rebuilt))
                            info = new FileInfo(rebuilt);
                        else if (Directory.Exists(rebuilt))
                            info = new DirectoryInfo(rebuilt);
                        else
                        {
                            var fi = new FileInfo(rebuilt);
                            if (fi.LinkTarget != null)
                            {
                                error = $"Broken or unresolvable symbolic link at '{rebuilt}'.";
                                return false;
                            }
                            var di = new DirectoryInfo(rebuilt);
                            if (di.LinkTarget != null)
                            {
                                error = $"Broken or unresolvable symbolic link at '{rebuilt}'.";
                                return false;
                            }
                            error = $"Path segment '{rebuilt}' does not exist or is inaccessible.";
                            return false;
                        }

                        if (info.LinkTarget != null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            hops++;
                            if (hops > MaxSymlinkHops)
                            {
                                error = $"Symbolic link loop detected while resolving '{path}' (exceeded {MaxSymlinkHops} hops).";
                                return false;
                            }

                            var linkTarget = info.LinkTarget;
                            if (string.IsNullOrWhiteSpace(linkTarget))
                            {
                                var resolved = info is DirectoryInfo
                                    ? Directory.ResolveLinkTarget(rebuilt, returnFinalTarget: false)
                                    : File.ResolveLinkTarget(rebuilt, returnFinalTarget: false);
                                if (resolved == null)
                                {
                                    error = $"Unresolvable reparse point at '{rebuilt}'.";
                                    return false;
                                }
                                linkTarget = resolved.FullName;
                            }

                            var parentDir = Path.GetDirectoryName(rebuilt) ?? root;
                            var resolvedStep = Path.IsPathRooted(linkTarget)
                                ? Path.GetFullPath(linkTarget)
                                : Path.GetFullPath(Path.Combine(parentDir, linkTarget));

                            var rest = segments.Skip(i + 1).ToArray();
                            current = rest.Length > 0
                                ? Path.GetFullPath(Path.Combine([resolvedStep, .. rest]))
                                : resolvedStep;
                            restarted = true;
                            break;
                        }
                    }

                    if (!restarted)
                    {
                        physicalPath = Path.GetFullPath(rebuilt);
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                error = $"Failed to resolve physical path for '{path}': {ex.Message}";
                return false;
            }
        }

        internal static string ResolvePhysicalPath(string path)
        {
            if (!TryResolvePhysicalPath(path, out var physical, out var error))
                throw new InvalidOperationException(error ?? $"Failed to resolve physical path for '{path}'.");
            return physical;
        }

        internal static bool IsPathInsideDirectory(string candidatePath, string boundaryRoot)
        {
            if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(boundaryRoot))
                return false;
            if (!TryResolvePhysicalPath(candidatePath, out var physicalCandidate, out _))
                return false;
            if (!TryResolvePhysicalPath(boundaryRoot, out var physicalRoot, out _))
                return false;

            physicalCandidate = physicalCandidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            physicalRoot = physicalRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(physicalCandidate, physicalRoot, PathComparison))
                return true;
            return physicalCandidate.StartsWith(physicalRoot + Path.DirectorySeparatorChar, PathComparison);
        }

        private static GuidScanReport ProcessDirectory(
            string rootDirectory,
            IdMapStore idMap,
            bool applyReplacements,
            IEnumerable<string>? extensions,
            string? workspaceRoot,
            string? excludedFilePhysicalPath = null)
        {
            ArgumentNullException.ThrowIfNull(idMap);
            if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
                return new GuidScanReport(0, 0, 0, 0, []);

            var physicalRootDir = ResolvePhysicalPath(rootDirectory);
            var physicalWorkspace = !string.IsNullOrWhiteSpace(workspaceRoot) ? ResolvePhysicalPath(workspaceRoot) : null;
            var physicalExcluded = !string.IsNullOrWhiteSpace(excludedFilePhysicalPath) ? ResolvePhysicalPath(excludedFilePhysicalPath) : null;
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
                // R3-06 / R4-06: Fail closed if physical path resolution fails or escapes rootDirectory / workspaceRoot
                if (!TryResolvePhysicalPath(file, out var physicalFile, out var resolveErr))
                {
                    if (applyReplacements)
                        throw new InvalidOperationException(
                            $"Refusing to rewrite '{file}': cannot verify physical workspace boundary ({resolveErr}).");
                    continue;
                }

                // PR186-03: Never scan or rewrite the active IdMap file itself (even when given a custom filename)
                if (physicalExcluded != null && string.Equals(physicalFile, physicalExcluded, PathComparison))
                    continue;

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
                        // R4-06: Re-verify physical workspace boundary immediately before file write
                        if (!TryResolvePhysicalPath(file, out var verifiedWritePath, out var writeResolveErr) ||
                            !IsPathInsideDirectory(verifiedWritePath, physicalRootDir) ||
                            (physicalWorkspace != null && !IsPathInsideDirectory(verifiedWritePath, physicalWorkspace)))
                        {
                            throw new InvalidOperationException(
                                $"Refusing to write '{file}': pre-write physical boundary check failed ({writeResolveErr ?? "target escaped boundary"}).");
                        }
                        File.WriteAllText(verifiedWritePath, rewritten, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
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
