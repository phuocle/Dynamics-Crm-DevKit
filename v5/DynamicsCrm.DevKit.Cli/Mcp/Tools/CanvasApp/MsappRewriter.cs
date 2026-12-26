#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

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
    /// JSON-aware rewriter for environment-specific references inside a .msapp ZIP package and canvasapp metadata JSON
    /// (environmentId, instanceUrl, IdMapStore GUIDs such as workflowId/viewId, connection reference logical names).
    /// Parses JSON structurally so UI labels, tooltips, and Power Fx expressions are never corrupted and JSON escaping
    /// remains valid (P1-07). Preserves canvasapp.name intact for SiteMap and JS Xrm.Navigation.navigateTo callers.
    /// </summary>
    internal static class MsappRewriter
    {
        // Properties that hold environment/connection/reference identifiers (safe to rewrite).
        // UI display text properties (Text, Label, DisplayName, Tooltip, InvariantScript, Description) are excluded
        // from URL/env/connRef string rewrites so Power Fx formulas and labels are never accidentally altered.
        private static readonly HashSet<string> EnvironmentReferenceKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "environmentId",
            "environment",
            "instanceUrl",
            "databaseDetails",
            "connectionReferenceLogicalName",
            "connectionId",
            "connectionInstanceId",
            "apiId",
            "datasetName",
            "dataSourceInfo",
            "workflowId",
            "viewId",
            "url",
            "endpoint",
            "id"
        };

        private static readonly HashSet<string> ProtectedUiTextKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "Text",
            "Label",
            "Tooltip",
            "HintText",
            "DisplayName",
            "Description",
            "InvariantScript"
        };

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

            var rewrittenDbRefs = RewriteJsonDocument(databaseReferencesJson, opts, isMetadataJson: true, out var dbCount);
            totalReplacements += dbCount;

            var rewrittenConnRefs = RewriteJsonDocument(connectionReferencesJson, opts, isMetadataJson: true, out var connCount);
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
                        byte[] originalBytes;
                        using (var src = sourceEntry.Open())
                        using (var buf = new MemoryStream())
                        {
                            src.CopyTo(buf);
                            originalBytes = buf.ToArray();
                        }

                        var originalText = Encoding.UTF8.GetString(originalBytes);
                        var isControlJson = normalizedName.StartsWith("Controls/", StringComparison.OrdinalIgnoreCase);
                        var updatedText = RewriteJsonDocument(originalText, opts, isMetadataJson: !isControlJson, out var entryCount);

                        using var dest = targetEntry.Open();
                        if (entryCount > 0 && updatedText != null)
                        {
                            totalReplacements += entryCount;
                            modifiedEntries.Add(normalizedName);
                            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(updatedText);
                            dest.Write(bytes, 0, bytes.Length);
                        }
                        else
                        {
                            // Preserve exact original bytes when no structural rewrite occurred
                            dest.Write(originalBytes, 0, originalBytes.Length);
                        }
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

        internal static string? RewriteJsonDocument(string? json, MsappRewriteOptions opts, bool isMetadataJson, out int replacementCount)
        {
            replacementCount = 0;
            if (string.IsNullOrWhiteSpace(json))
                return json;

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(json);
            }
            catch (JsonException)
            {
                // Non-JSON payload: leave untouched rather than risking blind string corruption
                return json;
            }

            if (root == null)
                return json;

            RewriteNode(root, parentKey: null, opts, isMetadataJson, ref replacementCount);
            if (replacementCount == 0)
                return json;

            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        }

        private static void RewriteNode(
            JsonNode node,
            string? parentKey,
            MsappRewriteOptions opts,
            bool isMetadataJson,
            ref int replacementCount)
        {
            if (node is JsonObject obj)
            {
                var keys = new List<string>(obj.Count);
                foreach (var kv in obj)
                    keys.Add(kv.Key);

                foreach (var key in keys)
                {
                    var child = obj[key];
                    if (child == null)
                        continue;

                    var targetKey = key;
                    if (isMetadataJson && opts.ConnectionReferenceNameMap != null)
                    {
                        foreach (var kv in opts.ConnectionReferenceNameMap)
                        {
                            if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value) &&
                                string.Equals(key, kv.Key.Trim(), StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(kv.Key.Trim(), kv.Value.Trim(), StringComparison.OrdinalIgnoreCase))
                            {
                                targetKey = kv.Value.Trim();
                                obj.Remove(key);
                                obj[targetKey] = child;
                                replacementCount++;
                                break;
                            }
                        }
                    }

                    if (child is JsonValue val && val.TryGetValue<string>(out var strVal))
                    {
                        var updated = RewriteScalarString(targetKey, strVal, opts, isMetadataJson, out var c);
                        if (c > 0)
                        {
                            obj[targetKey] = JsonValue.Create(updated);
                            replacementCount += c;
                        }
                    }
                    else
                    {
                        RewriteNode(child, targetKey, opts, isMetadataJson, ref replacementCount);
                    }
                }
            }
            else if (node is JsonArray arr)
            {
                for (var i = 0; i < arr.Count; i++)
                {
                    var item = arr[i];
                    if (item == null) continue;
                    if (item is JsonValue val && val.TryGetValue<string>(out var strVal))
                    {
                        var updated = RewriteScalarString(parentKey, strVal, opts, isMetadataJson, out var c);
                        if (c > 0)
                        {
                            arr[i] = JsonValue.Create(updated);
                            replacementCount += c;
                        }
                    }
                    else
                    {
                        RewriteNode(item, parentKey, opts, isMetadataJson, ref replacementCount);
                    }
                }
            }
        }

        private static string RewriteScalarString(
            string? propertyName,
            string value,
            MsappRewriteOptions opts,
            bool isMetadataJson,
            out int replacementCount)
        {
            replacementCount = 0;
            if (string.IsNullOrEmpty(value))
                return value;

            var isProtectedUiText = !string.IsNullOrWhiteSpace(propertyName) && ProtectedUiTextKeys.Contains(propertyName);
            var allowEnvRewrite = isMetadataJson ||
                                  (!isProtectedUiText && !string.IsNullOrWhiteSpace(propertyName) && EnvironmentReferenceKeys.Contains(propertyName));

            var current = value;

            if (allowEnvRewrite)
            {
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

                        // Exact match or structured key match for connection reference logical names
                        if (string.Equals(current, kv.Key.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            current = kv.Value.Trim();
                            replacementCount++;
                        }
                    }
                }
            }

            // Explicit IdMap GUID remapping (36-char GUIDs only) is safe even in Controls JSON except display labels
            if (!isProtectedUiText && opts.IdMap != null && opts.IdMap.Count > 0)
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
            var start = 0;
            while (idx >= 0)
            {
                sb.Append(input, start, idx - start);
                sb.Append(newValue);
                count++;
                start = idx + oldValue.Length;
                idx = input.IndexOf(oldValue, start, StringComparison.OrdinalIgnoreCase);
            }
            sb.Append(input, start, input.Length - start);
            return sb.ToString();
        }
    }
}
