#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Models
{
    internal sealed class McpBatchItemResult
    {
        [JsonPropertyName("index")]
        public int Index { get; set; }

        [JsonPropertyName("key")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Key { get; set; }

        [JsonPropertyName("entity")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Entity { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; } = "ok";

        [JsonPropertyName("id")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Id { get; set; }

        [JsonPropertyName("error")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Error { get; set; }
    }

    internal sealed class McpBatchResult
    {
        [JsonPropertyName("action")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Action { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; } = "success";

        [JsonPropertyName("total")]
        public int Total { get; set; }

        [JsonPropertyName("succeeded")]
        public int Succeeded { get; set; }

        [JsonPropertyName("failed")]
        public int Failed { get; set; }

        [JsonPropertyName("skipped")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int Skipped { get; set; }

        [JsonPropertyName("published")]
        public bool Published { get; set; }

        [JsonPropertyName("publishedEntities")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? PublishedEntities { get; set; }

        [JsonPropertyName("publishWarning")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PublishWarning { get; set; }

        [JsonPropertyName("results")]
        public List<McpBatchItemResult> Results { get; set; } = new();
    }

    internal static class McpBatchResultHelper
    {
        internal static string? TryGetStructuredString(CallToolResult result, params string[] propertyNames)
        {
            if (result.StructuredContent is not { ValueKind: JsonValueKind.Object } obj)
                return null;

            foreach (var name in propertyNames)
            {
                if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                {
                    var val = prop.GetString();
                    if (!string.IsNullOrWhiteSpace(val))
                        return val;
                }
            }
            return null;
        }

        internal static string ExtractErrorMessage(CallToolResult result)
        {
            var structured = TryGetStructuredString(result, "error", "message", "summary");
            if (!string.IsNullOrWhiteSpace(structured))
                return StripPrefix(structured!);

            var text = string.Join(" ", result.Content.OfType<TextContentBlock>().Select(b => b.Text)).Trim();
            if (string.IsNullOrWhiteSpace(text))
                return "Operation failed.";

            var firstLine = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? text;
            return StripPrefix(firstLine);
        }

        internal static CallToolResult BuildResult(
            string label,
            string action,
            int total,
            int succeeded,
            int failed,
            bool isDryRun,
            bool published,
            List<string>? publishedEntities,
            string? publishWarning,
            List<McpBatchItemResult> results)
        {
            var skipped = Math.Max(0, total - results.Count);
            var status = isDryRun
                ? (failed == 0 ? "not_executed" : (succeeded > 0 ? "partial" : "failed"))
                : (failed == 0 ? "success" : (succeeded > 0 ? "partial" : "failed"));

            var batch = new McpBatchResult
            {
                Action = action,
                Status = status,
                Total = total,
                Succeeded = succeeded,
                Failed = failed,
                Skipped = skipped,
                Published = published,
                PublishedEntities = publishedEntities is { Count: > 0 } ? publishedEntities : null,
                PublishWarning = publishWarning,
                Results = results
            };

            var skipNote = skipped > 0 ? $", {skipped} skipped" : "";
            var pubNote = isDryRun
                ? ""
                : published
                    ? ", published"
                    : !string.IsNullOrWhiteSpace(publishWarning)
                        ? ", publish failed"
                        : ", publish skipped";

            if (isDryRun)
            {
                var drySummary = $"Would execute {label} batch '{action}': {succeeded}/{total} valid" +
                    (failed > 0 ? $", {failed} invalid" : "") + $"{skipNote}.";
                return McpToolResults.DryRun(drySummary, batch);
            }

            var summary = $"{label} batch '{action}': {succeeded}/{total} succeeded, {failed} failed{skipNote}{pubNote}.";
            if (!string.IsNullOrWhiteSpace(publishWarning))
                summary += $" {publishWarning}";

            return status switch
            {
                "success" when string.IsNullOrWhiteSpace(publishWarning) => McpToolResults.Success(summary, batch),
                "success" => McpToolResults.Partial(summary, batch),
                "partial" => McpToolResults.Partial(summary, batch),
                _ => McpToolResults.Failed(summary, batch)
            };
        }

        private static string StripPrefix(string text)
        {
            foreach (var prefix in new[]
            {
                McpToolResults.ErrorPrefix,
                McpToolResults.FailedPrefix,
                McpToolResults.BlockedPrefix,
                McpToolResults.PartialPrefix
            })
            {
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return text.Substring(prefix.Length).Trim();
            }
            return text;
        }
    }
}
