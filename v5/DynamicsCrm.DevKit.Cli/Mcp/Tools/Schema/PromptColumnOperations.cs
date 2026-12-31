#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    /// <summary>
    /// AI Prompt column (SourceType=4) operations for DEVKIT-PROMPT-001 (L225.1 / L565.1):
    /// - Read-only metadata inspection via RetrieveAttributeRequest (0 writes, never calls AI services).
    /// - Explicit write-block for create/update attempts because Dataverse does not expose a public
    ///   metadata write contract for AI Prompt column bindings; directs callers to Power Apps maker portal.
    /// </summary>
    internal static class PromptColumnOperations
    {
        internal const int PromptSourceType = 4;
        internal const string PromptSourceTypeName = "AI Prompt";
        internal const string PromptColumnDocsUrl = "https://learn.microsoft.com/en-us/power-apps/maker/data-platform/prompt-column";

        internal const string MakerGuidance =
            "Create or edit AI Prompt column bindings in Power Apps maker portal (Tables > Columns > New/Edit column > Data type: Prompt). " +
            "AI Prompt columns are distinct from environment-level AI feature settings and AI Builder model management. " +
            "See https://learn.microsoft.com/en-us/power-apps/maker/data-platform/prompt-column";

        internal const string ScopeNote =
            "AI Prompt columns (SourceType=4) are distinct from environment-level AI feature settings and AI Builder model management (DEVKIT-AI-001).";

        internal static readonly string[] InspectPromptAllowedKeys = [];

        internal static readonly string[] PromptMutationAllowedKeys =
        [
            "attribute_type", "display_name", "description", "source_type",
            "prompt_definition", "formula_expression", "formula_definition",
            "schema_name", "max_length", "publish"
        ];

        /// <summary>
        /// Returns true when a manage_schema(resource='column') request attempts to create or update
        /// an AI Prompt column (action='create_prompt'/'update_prompt', payload.prompt_definition, or payload.source_type=4).
        /// </summary>
        internal static bool IsPromptMutationRequest(string? action, McpPayload? payload)
        {
            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            if (normalizedAction is "create_prompt" or "update_prompt")
                return true;

            if (payload == null)
                return false;

            if (payload.HasKey("prompt_definition"))
                return true;

            if (payload.TryGetNode("source_type", out var sourceTypeNode) && sourceTypeNode != null)
            {
                if (sourceTypeNode is System.Text.Json.Nodes.JsonValue val)
                {
                    if (val.TryGetValue<int>(out var intVal) && intVal == PromptSourceType)
                        return true;
                    if (val.TryGetValue<string>(out var strVal) && !string.IsNullOrWhiteSpace(strVal))
                    {
                        var norm = strVal.Trim().ToLowerInvariant();
                        if (norm is "4" or "prompt" or "ai prompt" or "ai_prompt")
                            return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Read-only inspection of an AI Prompt column (SourceType=4) via RetrieveAttributeRequest.
        /// Performs strictly 0 writes and never invokes any AI service.
        /// </summary>
        internal static Task<CallToolResult> InspectPromptAsync(
            ConnectionBundle connection,
            string? entityName,
            string? attributeName,
            CancellationToken cancellationToken = default)
        {
            if (connection == null)
                return Task.FromResult(McpToolResults.Error("Connection is required for 'inspect_prompt'."));

            if (string.IsNullOrWhiteSpace(entityName))
                return Task.FromResult(McpToolResults.Error(
                    "entity_name is required for 'inspect_prompt'.",
                    "Specify the table logical name (e.g. entity_name='account')."));

            if (string.IsNullOrWhiteSpace(attributeName))
                return Task.FromResult(McpToolResults.Error(
                    "name (attribute logical name) is required for 'inspect_prompt'.",
                    "Specify the AI Prompt column logical name (e.g. name='new_summary')."));

            var logicalEntity = entityName.Trim().ToLowerInvariant();
            var logicalAttr = attributeName.Trim().ToLowerInvariant();

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var response = (RetrieveAttributeResponse?)connection.OrgService.Execute(new RetrieveAttributeRequest
                {
                    EntityLogicalName = logicalEntity,
                    LogicalName = logicalAttr,
                    RetrieveAsIfPublished = true
                });

                var attribute = response?.AttributeMetadata;
                if (attribute == null)
                {
                    return Task.FromResult(McpToolResults.Error(
                        $"Column '{logicalEntity}.{logicalAttr}' was not found.",
                        "Verify the table and column logical names via inspect_metadata(resource='tables')."));
                }

                if (attribute.SourceType != PromptSourceType)
                {
                    var actualSourceName = ResolveSourceTypeName(attribute.SourceType);
                    return Task.FromResult(McpToolResults.Error(
                        $"Column '{logicalEntity}.{logicalAttr}' is not an AI Prompt column (SourceType={attribute.SourceType?.ToString() ?? "null"}, '{actualSourceName}'; expected SourceType={PromptSourceType}).",
                        "AI Prompt columns have SourceType=4. Use inspect_metadata(resource='tables', detail_level='full') to locate columns with isPromptColumn=true.",
                        new PromptInspectMismatchDetails
                        {
                            Action = "inspect_prompt",
                            Status = "not_prompt_column",
                            EntityName = logicalEntity,
                            LogicalName = attribute.LogicalName ?? logicalAttr,
                            SchemaName = attribute.SchemaName,
                            AttributeType = attribute.AttributeType?.ToString(),
                            SourceType = attribute.SourceType,
                            SourceTypeName = actualSourceName,
                            IsPromptColumn = false,
                            ReadSupported = false,
                            WriteSupported = false,
                            MakerGuidance = MakerGuidance
                        }));
                }

                var rawFormula = FormulaColumnSpec.ReadDefinition(attribute);
                var trimmedFormula = string.IsNullOrWhiteSpace(rawFormula) ? null : rawFormula.Trim();

                var result = new PromptInspectResult
                {
                    Action = "inspect_prompt",
                    Status = "read_only",
                    EntityName = logicalEntity,
                    LogicalName = attribute.LogicalName ?? logicalAttr,
                    SchemaName = attribute.SchemaName,
                    DisplayName = attribute.DisplayName?.UserLocalizedLabel?.Label,
                    AttributeType = attribute.AttributeType?.ToString(),
                    SourceType = PromptSourceType,
                    SourceTypeName = PromptSourceTypeName,
                    IsPromptColumn = true,
                    FormulaDefinition = trimmedFormula,
                    ReadSupported = true,
                    WriteSupported = false,
                    MakerGuidance = MakerGuidance,
                    DocsUrl = PromptColumnDocsUrl,
                    ScopeNote = ScopeNote
                };

                var summary = trimmedFormula != null
                    ? $"AI Prompt column '{logicalEntity}.{result.LogicalName}' (SourceType=4, read-only) with prompt definition."
                    : $"AI Prompt column '{logicalEntity}.{result.LogicalName}' (SourceType=4, read-only; no FormulaDefinition exposed).";

                return Task.FromResult(McpToolResults.Success(summary, result));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Task.FromResult(McpToolResults.ThrowExceptionFriendly(ex));
            }
        }

        /// <summary>
        /// Explicitly blocks AI Prompt column create/update mutations (strictly 0 writes, 0 SDK calls)
        /// and guides the caller to Power Apps maker portal.
        /// </summary>
        internal static CallToolResult BlockPromptMutation(
            string? action,
            string? entityName = null,
            string? attributeName = null,
            string? reason = null)
        {
            var normalizedAction = string.IsNullOrWhiteSpace(action) ? "update_prompt" : action.Trim().ToLowerInvariant();
            var trimmedEntity = string.IsNullOrWhiteSpace(entityName) ? null : entityName.Trim();
            var trimmedAttr = string.IsNullOrWhiteSpace(attributeName) ? null : attributeName.Trim();
            var targetLabel = (trimmedEntity, trimmedAttr) switch
            {
                (not null, not null) => $" '{trimmedEntity}.{trimmedAttr}'",
                (not null, null) => $" on '{trimmedEntity}'",
                (null, not null) => $" '{trimmedAttr}'",
                _ => ""
            };

            var effectiveReason = string.IsNullOrWhiteSpace(reason)
                ? "Dataverse does not expose a public metadata write contract for AI Prompt column bindings (SourceType=4); AI Prompt columns remain read-only."
                : reason.Trim();

            var details = new PromptWriteBlockedDetails
            {
                Action = normalizedAction,
                Status = "unsupported",
                EntityName = trimmedEntity,
                LogicalName = trimmedAttr,
                SourceType = PromptSourceType,
                SourceTypeName = PromptSourceTypeName,
                ReadSupported = true,
                WriteSupported = false,
                Executed = false,
                Reason = effectiveReason,
                MakerGuidance = MakerGuidance,
                DocsUrl = PromptColumnDocsUrl,
                ScopeNote = ScopeNote
            };

            return McpToolResults.Error(
                $"AI Prompt column mutation '{normalizedAction}'{targetLabel} is unsupported (read-only). {effectiveReason}",
                $"{MakerGuidance} Use manage_schema(resource='column', action='inspect_prompt') or inspect_metadata(resource='tables') for read-only inspection.",
                details);
        }

        internal static string ResolveSourceTypeName(int? sourceType) => sourceType switch
        {
            null or 0 => "Simple",
            1 => "Calculated",
            2 => "Rollup",
            3 => "Power Fx",
            4 => PromptSourceTypeName,
            _ => $"SourceType{sourceType.Value}"
        };

        private sealed class PromptInspectResult
        {
            [JsonPropertyName("action")]
            public string Action { get; init; } = "inspect_prompt";

            [JsonPropertyName("status")]
            public string Status { get; init; } = "read_only";

            [JsonPropertyName("entityName")]
            public string EntityName { get; init; } = "";

            [JsonPropertyName("logicalName")]
            public string LogicalName { get; init; } = "";

            [JsonPropertyName("schemaName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? SchemaName { get; init; }

            [JsonPropertyName("displayName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DisplayName { get; init; }

            [JsonPropertyName("attributeType")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? AttributeType { get; init; }

            [JsonPropertyName("sourceType")]
            public int SourceType { get; init; }

            [JsonPropertyName("sourceTypeName")]
            public string SourceTypeName { get; init; } = PromptSourceTypeName;

            [JsonPropertyName("isPromptColumn")]
            public bool IsPromptColumn { get; init; }

            [JsonPropertyName("formulaDefinition")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? FormulaDefinition { get; init; }

            [JsonPropertyName("readSupported")]
            public bool ReadSupported { get; init; }

            [JsonPropertyName("writeSupported")]
            public bool WriteSupported { get; init; }

            [JsonPropertyName("makerGuidance")]
            public string MakerGuidance { get; init; } = PromptColumnOperations.MakerGuidance;

            [JsonPropertyName("docsUrl")]
            public string DocsUrl { get; init; } = PromptColumnDocsUrl;

            [JsonPropertyName("scopeNote")]
            public string ScopeNote { get; init; } = PromptColumnOperations.ScopeNote;
        }

        private sealed class PromptInspectMismatchDetails
        {
            [JsonPropertyName("action")]
            public string Action { get; init; } = "inspect_prompt";

            [JsonPropertyName("status")]
            public string Status { get; init; } = "not_prompt_column";

            [JsonPropertyName("entityName")]
            public string EntityName { get; init; } = "";

            [JsonPropertyName("logicalName")]
            public string LogicalName { get; init; } = "";

            [JsonPropertyName("schemaName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? SchemaName { get; init; }

            [JsonPropertyName("attributeType")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? AttributeType { get; init; }

            [JsonPropertyName("sourceType")]
            public int? SourceType { get; init; }

            [JsonPropertyName("sourceTypeName")]
            public string SourceTypeName { get; init; } = "";

            [JsonPropertyName("isPromptColumn")]
            public bool IsPromptColumn { get; init; }

            [JsonPropertyName("readSupported")]
            public bool ReadSupported { get; init; }

            [JsonPropertyName("writeSupported")]
            public bool WriteSupported { get; init; }

            [JsonPropertyName("makerGuidance")]
            public string MakerGuidance { get; init; } = PromptColumnOperations.MakerGuidance;
        }

        private sealed class PromptWriteBlockedDetails
        {
            [JsonPropertyName("action")]
            public string Action { get; init; } = "";

            [JsonPropertyName("status")]
            public string Status { get; init; } = "unsupported";

            [JsonPropertyName("entityName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? EntityName { get; init; }

            [JsonPropertyName("logicalName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? LogicalName { get; init; }

            [JsonPropertyName("sourceType")]
            public int SourceType { get; init; }

            [JsonPropertyName("sourceTypeName")]
            public string SourceTypeName { get; init; } = PromptSourceTypeName;

            [JsonPropertyName("readSupported")]
            public bool ReadSupported { get; init; }

            [JsonPropertyName("writeSupported")]
            public bool WriteSupported { get; init; }

            [JsonPropertyName("executed")]
            public bool Executed { get; init; }

            [JsonPropertyName("reason")]
            public string Reason { get; init; } = "";

            [JsonPropertyName("makerGuidance")]
            public string MakerGuidance { get; init; } = PromptColumnOperations.MakerGuidance;

            [JsonPropertyName("docsUrl")]
            public string DocsUrl { get; init; } = PromptColumnDocsUrl;

            [JsonPropertyName("scopeNote")]
            public string ScopeNote { get; init; } = PromptColumnOperations.ScopeNote;
        }
    }
}
