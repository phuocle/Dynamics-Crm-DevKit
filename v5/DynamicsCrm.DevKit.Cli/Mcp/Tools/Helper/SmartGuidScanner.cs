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
            IEnumerable<string>? extensions = null) =>
            ProcessDirectory(rootDirectory, idMap, applyReplacements: false, extensions);

        public static GuidScanReport RewriteDirectory(
            string rootDirectory,
            IdMapStore idMap,
            IEnumerable<string>? extensions = null) =>
            ProcessDirectory(rootDirectory, idMap, applyReplacements: true, extensions);

        private static GuidScanReport ProcessDirectory(
            string rootDirectory,
            IdMapStore idMap,
            bool applyReplacements,
            IEnumerable<string>? extensions)
        {
            ArgumentNullException.ThrowIfNull(idMap);
            if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
                return new GuidScanReport(0, 0, 0, 0, []);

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
                filesScanned++;
                var content = File.ReadAllText(file);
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
                        File.WriteAllText(file, rewritten, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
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
                    if (idMap.Entries.TryGetValue(match.Value, out var entry))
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
