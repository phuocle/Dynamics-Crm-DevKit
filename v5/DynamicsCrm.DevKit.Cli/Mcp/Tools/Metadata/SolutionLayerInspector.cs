#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata
{
    internal static class SolutionLayerInspector
    {
        internal const int DefaultMaxJsonChars = 8000;
        internal const int MaxAllowedJsonChars = 200_000;
        private const string RedactedPlaceholder = "[REDACTED]";

        internal static readonly string[] OptionKeys =
        [
            "component_type",
            "object_id",
            "include_changes",
            "include_component_json",
            "max_json_chars"
        ];

        private static readonly string[] SensitiveKeyTokens =
        [
            "secret",
            "password",
            "passwd",
            "pwd",
            "connectionstring",
            "clientsecret",
            "apikey",
            "accesskey",
            "privatekey",
            "signingkey",
            "token",
            "sas",
            "credential",
            "authorization",
            "bearer",
            "pfx"
        ];

        private static readonly Regex RawJsonSensitivePairRegex = new(
            "(\"(?:[^\"]*(?:secret|password|passwd|pwd|connectionstring|client_?secret|api_?key|access_?key|private_?key|signing_?key|token|credential|authorization|bearer)[^\"]*)\"\\s*:\\s*\")((?:\\\\.|[^\"\\\\])*)(\")",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RawConnectionSecretRegex = new(
            @"\b(Password|Pwd|ClientSecret|Secret|AccountKey|SharedAccessKey|ApiKey|Token)\s*=\s*([^;""'\s]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static CallToolResult Inspect(IOrganizationService orgService, int componentType, Guid objectId,
            CancellationToken cancellationToken) =>
            Inspect(orgService, componentType, objectId, cancellationToken,
                includeChanges: false, includeComponentJson: false, maxJsonChars: DefaultMaxJsonChars);

        internal static CallToolResult Inspect(
            IOrganizationService orgService,
            int componentType,
            Guid objectId,
            CancellationToken cancellationToken,
            bool includeChanges,
            bool includeComponentJson,
            int maxJsonChars = DefaultMaxJsonChars)
        {
            if (maxJsonChars < 1 || maxJsonChars > MaxAllowedJsonChars)
                return McpToolResults.Error(
                    $"options.max_json_chars must be between 1 and {MaxAllowedJsonChars} (got {maxJsonChars}).",
                    $"Omit max_json_chars for the default ({DefaultMaxJsonChars}) or specify a positive integer.");

            try
            {
                var layerComponentName = GetLayerComponentName(orgService, componentType);

                if (!includeChanges && !includeComponentJson)
                {
                    var stack = ReadLayers(orgService, layerComponentName, objectId, cancellationToken)
                        .Select(DescribeLayer)
                        .ToArray();
                    var hasActiveLayer = stack.Any(layer => layer.isActiveLayer);
                    return McpToolResults.Success(
                        $"Found {stack.Length} solution layer(s) for component {objectId:D} (type {componentType}).",
                        new { componentType, objectId, count = stack.Length, hasActiveLayer, layers = stack });
                }

                var warnings = new List<string>();
                Entity[] rows;
                try
                {
                    rows = ReadLayers(orgService, layerComponentName, objectId, cancellationToken,
                        includeDetails: false,
                        includeChanges: includeChanges,
                        includeComponentJson: includeComponentJson);
                }
                catch (FaultException<OrganizationServiceFault> ex) when (IsMissingColumnFault(ex))
                {
                    warnings.Add($"msdyn_componentlayer does not expose all requested JSON columns on this environment: {ex.Message}");
                    rows = ReadLayers(orgService, layerComponentName, objectId, cancellationToken, includeDetails: false);
                }

                var detailedLayers = rows
                    .Select(row => DescribeLayerWithJson(row, includeChanges, includeComponentJson, maxJsonChars))
                    .ToArray();
                var hasActive = detailedLayers.Any(layer => layer.IsActiveLayer);

                return McpToolResults.Success(
                    $"Found {detailedLayers.Length} solution layer(s) for component {objectId:D} (type {componentType}).",
                    new
                    {
                        componentType,
                        objectId,
                        count = detailedLayers.Length,
                        hasActiveLayer = hasActive,
                        includeChanges,
                        includeComponentJson,
                        maxJsonChars,
                        layers = detailedLayers,
                        warnings = warnings.Count > 0 ? warnings : null
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (IsAccessDenied(ex))
                    return McpToolResults.Error(
                        $"Access denied while reading solution layers (msdyn_componentlayer) for component {objectId:D} (type {componentType}).",
                        "Ensure the signed-in user has read privilege on msdyn_componentlayer (Solution Layer) and retry.",
                        new
                        {
                            accessDenied = true,
                            componentType,
                            objectId,
                            message = ex.Message
                        });

                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static string GetLayerComponentName(IOrganizationService orgService, int componentType)
        {
            var definitions = componentType >= SolutionComponentDefinitions.FirstDynamicComponentType
                ? SolutionComponentDefinitions.Get(orgService)
                : null;
            // The layer provider expects AppModule for model-driven apps (component type 80).
            return componentType == 80 ? "AppModule" : GetSolutionComponentsTool.GetComponentApiName(componentType, definitions);
        }

        internal static Entity[] ReadLayers(IOrganizationService orgService, string layerComponentName, Guid objectId,
            CancellationToken cancellationToken, bool includeDetails = false) =>
            ReadLayers(orgService, layerComponentName, objectId, cancellationToken,
                includeDetails: includeDetails,
                includeChanges: includeDetails,
                includeComponentJson: includeDetails);

        internal static Entity[] ReadLayers(IOrganizationService orgService, string layerComponentName, Guid objectId,
            CancellationToken cancellationToken, bool includeDetails, bool includeChanges, bool includeComponentJson)
        {
            var query = new QueryExpression("msdyn_componentlayer")
            {
                ColumnSet = new ColumnSet("msdyn_order", "msdyn_solutionname"),
                PageInfo = new PagingInfo { Count = 500, PageNumber = 1 }
            };
            if (includeDetails)
                query.ColumnSet.AddColumns("msdyn_name", "msdyn_overwritetime", "msdyn_solutionversion");
            if (includeDetails || includeChanges)
                query.ColumnSet.AddColumn("msdyn_changes");
            if (includeDetails || includeComponentJson)
                query.ColumnSet.AddColumn("msdyn_componentjson");

            query.Criteria.AddCondition("msdyn_solutioncomponentname", ConditionOperator.Equal, layerComponentName);
            query.Criteria.AddCondition("msdyn_componentid", ConditionOperator.Equal, objectId.ToString("D"));

            var layers = new List<Entity>();
            EntityCollection page;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                page = orgService.RetrieveMultiple(query);
                layers.AddRange(page.Entities);
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            } while (page.MoreRecords);
            return layers.OrderByDescending(layer => layer.GetAttributeValue<int?>("msdyn_order")).ToArray();
        }

        internal static SolutionLayer DescribeLayer(Entity row)
        {
            var solutionName = row.GetAttributeValue<string>("msdyn_solutionname");
            return new(row.GetAttributeValue<int?>("msdyn_order"), solutionName,
                string.Equals(solutionName, "Active", StringComparison.OrdinalIgnoreCase));
        }

        internal static DetailedSolutionLayer DescribeLayerWithJson(
            Entity row,
            bool includeChanges,
            bool includeComponentJson,
            int maxJsonChars)
        {
            var baseLayer = DescribeLayer(row);
            return new DetailedSolutionLayer
            {
                Order = baseLayer.order,
                SolutionName = baseLayer.solutionName,
                IsActiveLayer = baseLayer.isActiveLayer,
                Changes = includeChanges ? InspectJsonField(row, "msdyn_changes", maxJsonChars) : null,
                ComponentJson = includeComponentJson ? InspectJsonField(row, "msdyn_componentjson", maxJsonChars) : null
            };
        }

        internal static LayerJsonField InspectJsonField(Entity row, string attributeName, int maxJsonChars)
        {
            if (row == null || !row.Attributes.TryGetValue(attributeName, out var rawObj) || rawObj == null)
                return new LayerJsonField { Status = "missing" };

            var raw = rawObj as string ?? rawObj.ToString();
            if (raw == null)
                return new LayerJsonField { Status = "missing" };

            if (string.IsNullOrWhiteSpace(raw))
                return new LayerJsonField
                {
                    Status = "empty",
                    OriginalLength = raw.Length
                };

            try
            {
                var parsed = JsonNode.Parse(raw);
                var redactedFields = new List<string>();
                if (parsed != null)
                    RedactSensitiveNodes(parsed, redactedFields);

                var safeJson = parsed?.ToJsonString() ?? "null";
                if (safeJson.Length > maxJsonChars)
                {
                    return new LayerJsonField
                    {
                        Status = "truncated",
                        Truncated = true,
                        OriginalLength = raw.Length,
                        MaxChars = maxJsonChars,
                        Content = safeJson.Substring(0, maxJsonChars),
                        RedactedFields = redactedFields.Count > 0 ? redactedFields.Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : null
                    };
                }

                return new LayerJsonField
                {
                    Status = "valid",
                    Truncated = false,
                    OriginalLength = raw.Length,
                    Json = parsed,
                    RedactedFields = redactedFields.Count > 0 ? redactedFields.Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : null
                };
            }
            catch (JsonException ex)
            {
                var redactedCount = 0;
                var safeRaw = RedactRawText(raw, ref redactedCount);
                var isTruncated = safeRaw.Length > maxJsonChars;
                return new LayerJsonField
                {
                    Status = "malformed",
                    Truncated = isTruncated,
                    OriginalLength = raw.Length,
                    MaxChars = isTruncated ? maxJsonChars : null,
                    ParseError = ex.Message,
                    RawPreview = isTruncated ? safeRaw.Substring(0, maxJsonChars) : safeRaw,
                    RedactedFields = redactedCount > 0 ? ["raw_sensitive_value"] : null
                };
            }
        }

        private static void RedactSensitiveNodes(JsonNode node, List<string> redactedFields)
        {
            if (node is JsonObject obj)
            {
                var keys = obj.Select(kvp => kvp.Key).ToArray();
                foreach (var key in keys)
                {
                    var child = obj[key];
                    if (child == null) continue;

                    if (IsSensitiveKey(key))
                    {
                        obj[key] = RedactedPlaceholder;
                        redactedFields.Add(key);
                        continue;
                    }

                    if (child is JsonValue val && val.TryGetValue<string>(out var str) && !string.IsNullOrEmpty(str))
                    {
                        var count = 0;
                        var sanitized = RedactRawText(str, ref count);
                        if (count > 0)
                        {
                            obj[key] = sanitized;
                            redactedFields.Add(key);
                        }
                    }
                    else
                    {
                        RedactSensitiveNodes(child, redactedFields);
                    }
                }
            }
            else if (node is JsonArray arr)
            {
                for (var i = 0; i < arr.Count; i++)
                {
                    var item = arr[i];
                    if (item == null) continue;
                    if (item is JsonValue val && val.TryGetValue<string>(out var str) && !string.IsNullOrEmpty(str))
                    {
                        var count = 0;
                        var sanitized = RedactRawText(str, ref count);
                        if (count > 0)
                        {
                            arr[i] = sanitized;
                            redactedFields.Add($"[{i}]");
                        }
                    }
                    else
                    {
                        RedactSensitiveNodes(item, redactedFields);
                    }
                }
            }
        }

        private static bool IsSensitiveKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            var normalized = key.Replace("_", "", StringComparison.Ordinal)
                .Replace("-", "", StringComparison.Ordinal)
                .ToLowerInvariant();
            foreach (var token in SensitiveKeyTokens)
            {
                if (normalized.Contains(token, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static string RedactRawText(string input, ref int redactedCount)
        {
            var localCount = 0;
            var result = RawJsonSensitivePairRegex.Replace(input, match =>
            {
                localCount++;
                return $"{match.Groups[1].Value}{RedactedPlaceholder}{match.Groups[3].Value}";
            });
            result = RawConnectionSecretRegex.Replace(result, match =>
            {
                localCount++;
                return $"{match.Groups[1].Value}={RedactedPlaceholder}";
            });
            redactedCount += localCount;
            return result;
        }

        private static bool IsMissingColumnFault(FaultException<OrganizationServiceFault> ex)
        {
            var msg = ex.Message ?? "";
            return msg.Contains("doesn't contain attribute", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("does not contain attribute", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsAccessDenied(Exception ex)
        {
            if (ex is UnauthorizedAccessException) return true;
            if (ex is FaultException<OrganizationServiceFault> fex)
            {
                // 0x80040220 = -2147220960 (Principal user is missing prvRead... privilege)
                if (fex.Detail?.ErrorCode == unchecked((int)0x80040220))
                    return true;
            }
            var msg = ex.Message ?? "";
            return msg.Contains("missing prv", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("access is denied", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("access denied", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("insufficient permission", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("seclib::accesscheckex", StringComparison.OrdinalIgnoreCase);
        }

        internal sealed record SolutionLayer(int? order, string? solutionName, bool isActiveLayer);

        internal sealed class DetailedSolutionLayer
        {
            [JsonPropertyName("order")]
            public int? Order { get; set; }

            [JsonPropertyName("solutionName")]
            public string? SolutionName { get; set; }

            [JsonPropertyName("isActiveLayer")]
            public bool IsActiveLayer { get; set; }

            [JsonPropertyName("changes")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public LayerJsonField? Changes { get; set; }

            [JsonPropertyName("componentJson")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public LayerJsonField? ComponentJson { get; set; }
        }

        internal sealed class LayerJsonField
        {
            [JsonPropertyName("status")]
            public string Status { get; set; } = "missing";

            [JsonPropertyName("truncated")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public bool? Truncated { get; set; }

            [JsonPropertyName("originalLength")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? OriginalLength { get; set; }

            [JsonPropertyName("maxChars")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? MaxChars { get; set; }

            [JsonPropertyName("json")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public JsonNode? Json { get; set; }

            [JsonPropertyName("content")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Content { get; set; }

            [JsonPropertyName("parseError")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? ParseError { get; set; }

            [JsonPropertyName("rawPreview")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? RawPreview { get; set; }

            [JsonPropertyName("redactedFields")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string[]? RedactedFields { get; set; }
        }
    }
}
