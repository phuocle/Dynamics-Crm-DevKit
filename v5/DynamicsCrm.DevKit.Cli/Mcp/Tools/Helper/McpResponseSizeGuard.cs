#nullable enable
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Shared response-size guard for MCP tools that may return large payloads.
    /// Measures the combined UTF-8 serialized byte size of <see cref="CallToolResult.Content"/>
    /// and <see cref="CallToolResult.StructuredContent"/> so stdio JSON-RPC clients
    /// (typically 1–4 MB line limits) never disconnect due to oversized responses.
    /// </summary>
    internal static class McpResponseSizeGuard
    {
        /// <summary>
        /// Safe UTF-8 byte ceiling (128 KB) for the combined MCP <c>content</c> + <c>structuredContent</c> payload.
        /// </summary>
        internal const int DefaultMaxCombinedPayloadBytes = 128 * 1024;

        private static readonly UTF8Encoding Utf8NoBom = new(false);

        internal static readonly JsonSerializerOptions RelaxedIndentedJsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>
        /// Computes the combined UTF-8 wire byte size of <see cref="CallToolResult.Content"/>
        /// (JSON-escaped text strings) and <see cref="CallToolResult.StructuredContent"/> (raw JSON bytes).
        /// </summary>
        internal static int MeasureCombinedPayloadBytes(CallToolResult? result)
        {
            if (result == null)
                return 0;

            var total = 0;
            if (result.Content != null)
            {
                foreach (var block in result.Content)
                {
                    if (block is TextContentBlock tb && tb.Text != null)
                        total += JsonSerializer.SerializeToUtf8Bytes(tb.Text).Length;
                }
            }

            if (result.StructuredContent is JsonElement element)
                total += Encoding.UTF8.GetByteCount(element.GetRawText());

            return total;
        }

        internal static bool ExceedsBudget(CallToolResult? result, int maxBytes = DefaultMaxCombinedPayloadBytes) =>
            MeasureCombinedPayloadBytes(result) > maxBytes;

        /// <summary>
        /// Sanitizes a value for safe use as a file name segment.
        /// </summary>
        internal static string SanitizeFileNameSegment(string? value, string fallback = "item")
        {
            if (string.IsNullOrWhiteSpace(value))
                return fallback;

            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(value.Trim()
                .Select(c => Array.IndexOf(invalid, c) >= 0 || char.IsWhiteSpace(c) ? '_' : c)
                .ToArray());
            return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
        }

        /// <summary>
        /// Generates a unique timestamped metadata overflow file path under
        /// <c>.devkit/{envId}/metadata/{prefix}_{sanitizedName}_{timestamp}.json</c>.
        /// </summary>
        internal static string BuildUniqueMetadataOverflowPath(
            string? workspaceFolder,
            string? envFolder,
            string prefix,
            string? name)
        {
            var dir = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, "metadata");
            var safePrefix = SanitizeFileNameSegment(prefix, "metadata");
            var safeName = SanitizeFileNameSegment(name, "item");
            var timestamp = DateTime.Now.ToString("yyyyMMddHHmmss");

            for (var suffix = 1; ; suffix++)
            {
                var fileName = suffix == 1
                    ? $"{safePrefix}_{safeName}_{timestamp}.json"
                    : $"{safePrefix}_{safeName}_{timestamp}_{suffix}.json";
                var candidate = Path.Combine(dir, fileName);
                if (!File.Exists(candidate))
                    return candidate;
            }
        }

        /// <summary>
        /// Writes UTF-8 (no BOM) JSON text to <paramref name="filePath"/>, creating parent
        /// directories if needed, and returns the exact file size in bytes.
        /// </summary>
        internal static long WriteJsonFile(string filePath, string json)
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            var bytes = Utf8NoBom.GetBytes(json);
            File.WriteAllBytes(filePath, bytes);
            return bytes.LongLength;
        }

        /// <summary>
        /// If <paramref name="raw"/> is a JSON object or array string, parses it into a <see cref="JsonNode"/>
        /// so saved files do not suffer from double-encoded <c>\u0022</c> escaping.
        /// </summary>
        internal static bool TryParseJsonContainer(string? raw, out JsonNode? parsed)
        {
            parsed = null;
            if (string.IsNullOrWhiteSpace(raw))
                return false;

            var trimmed = raw.TrimStart();
            if (!trimmed.StartsWith('{') && !trimmed.StartsWith('['))
                return false;

            try
            {
                var node = JsonNode.Parse(raw);
                if (node is JsonObject or JsonArray)
                {
                    parsed = node;
                    return true;
                }
            }
            catch (JsonException)
            {
                // Keep original string if it is not valid JSON.
            }

            return false;
        }

        /// <summary>
        /// Unwraps <paramref name="changesKey"/> and <paramref name="componentJsonKey"/> in <paramref name="obj"/>
        /// from double-encoded JSON strings into real JSON nodes, omitting <paramref name="componentJsonKey"/>
        /// when it is identical to <paramref name="changesKey"/>.
        /// </summary>
        internal static void UnwrapAndDeduplicateJsonPair(JsonObject obj, string changesKey, string componentJsonKey)
        {
            var changesRaw = obj[changesKey] is JsonValue cv && cv.TryGetValue<string>(out var cs) ? cs : null;
            var componentRaw = obj[componentJsonKey] is JsonValue cj && cj.TryGetValue<string>(out var cjs) ? cjs : null;

            if (obj[componentJsonKey] == null)
            {
                obj.Remove(componentJsonKey);
                componentRaw = null;
            }
            else if (componentRaw != null && changesRaw != null && string.Equals(componentRaw, changesRaw, StringComparison.Ordinal))
            {
                obj.Remove(componentJsonKey);
                componentRaw = null;
            }

            if (TryParseJsonContainer(changesRaw, out var changesNode))
                obj[changesKey] = changesNode;

            if (TryParseJsonContainer(componentRaw, out var componentNode))
                obj[componentJsonKey] = componentNode;
        }
    }
}
