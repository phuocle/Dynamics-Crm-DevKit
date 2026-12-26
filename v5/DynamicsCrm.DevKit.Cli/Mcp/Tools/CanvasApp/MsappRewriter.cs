#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.CanvasApp
{
    internal sealed record MsappRewriteOptions(
        string? SourceEnvironmentId = null,
        string? TargetEnvironmentId = null,
        string? SourceInstanceUrl = null,
        string? TargetInstanceUrl = null,
        IdMapStore? IdMap = null,
        IReadOnlyDictionary<string, string>? ConnectionReferenceNameMap = null);

    internal sealed record MsappRewriteResult(
        byte[] RewrittenMsappBytes,
        string? RewrittenDatabaseReferencesJson,
        string? RewrittenConnectionReferencesJson,
        int TotalReplacements,
        string[] ModifiedEntries);

    /// <summary>
    /// Rewrites environment-specific references inside a .msapp ZIP package and canvasapp metadata JSON
    /// (environmentId, instanceUrl, IdMapStore GUIDs such as workflowId/viewId, connection reference names)
    /// while preserving canvasapp.name intact for SiteMap and JS Xrm.Navigation.navigateTo callers.
    /// </summary>
    internal static class MsappRewriter
    {
        public static MsappRewriteResult Rewrite(
            byte[] msappBytes,
            string? databaseReferencesJson,
            string? connectionReferencesJson,
            MsappRewriteOptions? options)
        {
            if (msappBytes == null || msappBytes.Length == 0)
                throw new ArgumentException("msappBytes cannot be empty.", nameof(msappBytes));

            var opts = options ?? new MsappRewriteOptions();
            var totalReplacements = 0;
            var modifiedEntries = new List<string>();

            var rewrittenDbRefs = RewriteText(databaseReferencesJson, opts, out var dbCount);
            totalReplacements += dbCount;

            var rewrittenConnRefs = RewriteText(connectionReferencesJson, opts, out var connCount);
            totalReplacements += connCount;

            using var inputStream = new MemoryStream(msappBytes);
            using var sourceArchive = new ZipArchive(inputStream, ZipArchiveMode.Read);
            using var outputStream = new MemoryStream();
            using (var targetArchive = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var sourceEntry in sourceArchive.Entries)
                {
                    var normalizedName = sourceEntry.FullName.Replace('\\', '/');
                    var targetEntry = targetArchive.CreateEntry(normalizedName, CompressionLevel.Optimal);

                    if (ShouldRewriteEntry(normalizedName))
                    {
                        string originalText;
                        using (var reader = new StreamReader(sourceEntry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                            originalText = reader.ReadToEnd();

                        var updatedText = RewriteText(originalText, opts, out var entryCount);
                        if (entryCount > 0)
                        {
                            totalReplacements += entryCount;
                            modifiedEntries.Add(normalizedName);
                        }

                        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(updatedText ?? "");
                        using var dest = targetEntry.Open();
                        dest.Write(bytes, 0, bytes.Length);
                    }
                    else
                    {
                        using var src = sourceEntry.Open();
                        using var dest = targetEntry.Open();
                        src.CopyTo(dest);
                    }
                }
            }

            return new MsappRewriteResult(
                RewrittenMsappBytes: outputStream.ToArray(),
                RewrittenDatabaseReferencesJson: rewrittenDbRefs,
                RewrittenConnectionReferencesJson: rewrittenConnRefs,
                TotalReplacements: totalReplacements,
                ModifiedEntries: modifiedEntries.ToArray());
        }

        private static bool ShouldRewriteEntry(string normalizedPath)
        {
            if (string.Equals(normalizedPath, "Properties.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(normalizedPath, "References/DataSources.json", StringComparison.OrdinalIgnoreCase))
                return true;

            return normalizedPath.StartsWith("Controls/", StringComparison.OrdinalIgnoreCase) &&
                   normalizedPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        }

        private static string? RewriteText(string? text, MsappRewriteOptions opts, out int replacementCount)
        {
            replacementCount = 0;
            if (string.IsNullOrEmpty(text))
                return text;

            var current = text;

            if (!string.IsNullOrWhiteSpace(opts.SourceEnvironmentId) &&
                !string.IsNullOrWhiteSpace(opts.TargetEnvironmentId) &&
                !string.Equals(opts.SourceEnvironmentId.Trim(), opts.TargetEnvironmentId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                current = ReplaceOrdinalIgnoreCase(current, opts.SourceEnvironmentId.Trim(), opts.TargetEnvironmentId.Trim(), out var c);
                replacementCount += c;
            }

            if (!string.IsNullOrWhiteSpace(opts.SourceInstanceUrl) &&
                !string.IsNullOrWhiteSpace(opts.TargetInstanceUrl))
            {
                var srcUrl = opts.SourceInstanceUrl.Trim().TrimEnd('/');
                var dstUrl = opts.TargetInstanceUrl.Trim().TrimEnd('/');
                if (!string.Equals(srcUrl, dstUrl, StringComparison.OrdinalIgnoreCase))
                {
                    current = ReplaceOrdinalIgnoreCase(current, srcUrl, dstUrl, out var c);
                    replacementCount += c;
                }
            }

            if (opts.ConnectionReferenceNameMap != null)
            {
                foreach (var kv in opts.ConnectionReferenceNameMap)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value) ||
                        string.Equals(kv.Key.Trim(), kv.Value.Trim(), StringComparison.OrdinalIgnoreCase))
                        continue;

                    current = ReplaceOrdinalIgnoreCase(current, kv.Key.Trim(), kv.Value.Trim(), out var c);
                    replacementCount += c;
                }
            }

            if (opts.IdMap != null && opts.IdMap.Count > 0)
            {
                current = opts.IdMap.RewriteGuidsInText(current, out var guidCount);
                replacementCount += guidCount;
            }

            return current;
        }

        private static string ReplaceOrdinalIgnoreCase(string input, string oldValue, string newValue, out int count)
        {
            count = 0;
            var idx = input.IndexOf(oldValue, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return input;

            var sb = new StringBuilder(input.Length);
            var lastPos = 0;
            while (idx >= 0)
            {
                sb.Append(input, lastPos, idx - lastPos);
                sb.Append(newValue);
                count++;
                lastPos = idx + oldValue.Length;
                idx = input.IndexOf(oldValue, lastPos, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(input, lastPos, input.Length - lastPos);
            return sb.ToString();
        }
    }
}
