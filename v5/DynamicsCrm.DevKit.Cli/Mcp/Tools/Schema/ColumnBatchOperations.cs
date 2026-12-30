#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    internal static class ColumnBatchOperations
    {
        private static readonly string[] BatchTopLevelPayloadKeys = ["items", "publish", "continue_on_error"];

        internal static readonly string[] ItemAllowedKeys =
        [
            "entity_name", "name", "solution_name",
            "attribute_type", "display_name", "description", "required_level",
            "max_length", "min_value", "max_value", "precision", "format", "behavior",
            "precision_source", "options", "global_optionset_name", "lookup_target",
            "lookup_relationship_name", "true_label", "false_label", "add_options",
            "update_options", "delete_options", "is_audit_enabled", "is_valid_for_advanced_find",
            "is_secured", "is_sortable", "is_global_filter_enabled", "default_value", "schema_name",
            "can_store_full_image", "is_primary_image", "auto_number_format",
            "clear_auto_number", "auto_number_seed", "formula_expression",
            "calculated_definition", "rollup_definition", "cascade_preset", "cascade_assign",
            "cascade_delete", "cascade_merge", "cascade_reparent",
            "cascade_share", "cascade_unshare", "enforce_state_transitions", "external_name",
            "visualization", "ime_mode", "true_color", "false_color", "true_description", "false_description",
            "source_type", "prompt_definition"
        ];

        internal static CallToolResult? ValidateBatchEnvelope(
            string normalizedAction,
            string? topLevelName,
            McpPayload payload,
            out JsonArray? items,
            out bool publishRequested,
            out bool continueOnError)
        {
            items = null;
            publishRequested = false;
            continueOnError = true;

            if (normalizedAction is not ("create" or "update"))
            {
                return McpToolResults.Error(
                    $"payload.items is only supported for manage_schema(resource='column') with action='create' or 'update', not '{(string.IsNullOrEmpty(normalizedAction) ? "upsert" : normalizedAction)}'.",
                    "Pass action='create' or action='update' when batching columns via payload.items.");
            }

            if (!string.IsNullOrWhiteSpace(topLevelName))
            {
                return McpToolResults.Error(
                    "Do not pass top-level name when using payload.items for column batch.",
                    "Specify name and/or schema_name inside each object of payload.items.");
            }

            var topKeyErr = payload.ValidateAllowedKeys(
                BatchTopLevelPayloadKeys,
                $"manage_schema(column:{normalizedAction} batch)",
                "docs://schema_tools_guide",
                ["resource", "action", "entity_name", "solution_name", "env"]);
            if (topKeyErr != null)
                return topKeyErr;

            if (!payload.TryGetNode("items", out var itemsNode) || itemsNode is not JsonArray arr || arr.Count == 0)
            {
                return McpToolResults.Error(
                    "payload.items must be a non-empty JSON array of column objects.",
                    "Pass at least one column object in payload.items.");
            }

            try
            {
                publishRequested = payload.GetBool("publish", false);
                continueOnError = payload.GetBool("continue_on_error", true);
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "payload.publish and payload.continue_on_error must be booleans.");
            }

            items = arr;
            return null;
        }

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            IMcpConnectionResolver connections,
            string normalizedAction,
            string? defaultEntityName,
            string? defaultSolutionName,
            JsonArray items,
            bool publishRequested,
            bool continueOnError,
            Func<Task<string>> resolveWorkspace,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var effectiveOptions = isDryRun ? new McpDryRunOptions { DryRun = true } : conn.Options;
            var workspaceFolder = await resolveWorkspace().ConfigureAwait(false);
            var reporter = McpProgressContext.Current;

            var results = new List<McpBatchItemResult>(items.Count);
            var affectedEntities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var succeeded = 0;
            var failed = 0;

            using (PublishHelper.SuppressPublish())
            {
                for (var i = 0; i < items.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var rawNode = items[i];
                    if (rawNode is not JsonObject itemObj)
                    {
                        failed++;
                        results.Add(new McpBatchItemResult
                        {
                            Index = i,
                            Key = $"item[{i}]",
                            Status = "error",
                            Error = $"payload.items[{i}] must be a JSON object."
                        });
                        if (!continueOnError) break;
                        continue;
                    }

                    var itemP = McpPayload.From(itemObj);
                    var itemEntityName = itemP.GetNullableString("entity_name") ?? defaultEntityName ?? "";
                    var itemName = itemP.GetNullableString("name") ?? "";
                    var itemSolutionName = itemP.GetNullableString("solution_name") ?? defaultSolutionName ?? "";
                    var fallbackKey = FirstNonEmpty(
                        itemName,
                        itemP.GetNullableString("schema_name"),
                        itemP.GetNullableString("display_name"),
                        $"item[{i}]");

                    var keyError = itemP.ValidateAllowedKeys(
                        ItemAllowedKeys,
                        $"manage_schema(column:{normalizedAction}) items[{i}]",
                        "docs://schema_tools_guide");
                    if (keyError != null)
                    {
                        failed++;
                        results.Add(new McpBatchItemResult
                        {
                            Index = i,
                            Key = fallbackKey,
                            Entity = NullIfBlank(itemEntityName),
                            Status = "error",
                            Error = McpBatchResultHelper.ExtractErrorMessage(keyError)
                        });
                        if (!continueOnError) break;
                        continue;
                    }

                    string? visualization = null;
                    if (itemP.HasKey("visualization"))
                    {
                        visualization = ColumnVisualization.Parse(itemP.GetNullableString("visualization"));
                        if (visualization == null || itemP.HasDuplicateKey("visualization"))
                        {
                            failed++;
                            results.Add(new McpBatchItemResult
                            {
                                Index = i,
                                Key = fallbackKey,
                                Entity = NullIfBlank(itemEntityName),
                                Status = "error",
                                Error = $"Invalid visualization. Pass one of {string.Join(", ", ColumnVisualization.Names)}."
                            });
                            if (!continueOnError) break;
                            continue;
                        }
                    }

                    if (PromptColumnOperations.IsPromptMutationRequest(normalizedAction, itemP))
                    {
                        var blocked = PromptColumnOperations.BlockPromptMutation(normalizedAction, itemEntityName, itemName);
                        failed++;
                        results.Add(new McpBatchItemResult
                        {
                            Index = i,
                            Key = fallbackKey,
                            Entity = NullIfBlank(itemEntityName),
                            Status = "error",
                            Error = McpBatchResultHelper.ExtractErrorMessage(blocked)
                        });
                        if (!continueOnError) break;
                        continue;
                    }

                    reporter.Report(i + 1, items.Count, $"Column batch {normalizedAction} {i + 1}/{items.Count} ('{fallbackKey}')...");

                    CallToolResult itemResult;
                    try
                    {
                        itemP.TryGetNode("calculated_definition", out var calculatedDefinitionNode);
                        itemP.TryGetNode("rollup_definition", out var rollupDefinitionNode);

                        var worker = new ManageColumnTool(conn.OrgService, effectiveOptions, conn.Context, conn.WebApi, connections)
                        {
                            _envFolder = conn.EnvFolderName,
                            _environmentHost = conn.EnvironmentHost,
                            _workspaceFolder = workspaceFolder,
                            AskUser = askUser,
                            RequestedAction = normalizedAction,
                            CalculatedDefinitionNode = calculatedDefinitionNode,
                            RollupDefinitionNode = rollupDefinitionNode,
                            CascadePreset = itemP.GetString("cascade_preset"),
                            CascadeAssign = itemP.GetString("cascade_assign"),
                            CascadeDelete = itemP.GetString("cascade_delete"),
                            CascadeMerge = itemP.GetString("cascade_merge"),
                            CascadeReparent = itemP.GetString("cascade_reparent"),
                            CascadeShare = itemP.GetString("cascade_share"),
                            CascadeUnshare = itemP.GetString("cascade_unshare"),
                            EnforceStateTransitions = itemP.GetNullableBool("enforce_state_transitions"),
                            ExternalName = itemP.GetString("external_name"),
                            Visualization = visualization,
                            ImeModeValue = itemP.GetString("ime_mode"),
                            TrueColor = itemP.GetString("true_color"),
                            FalseColor = itemP.GetString("false_color"),
                            TrueDescription = itemP.GetString("true_description"),
                            FalseDescription = itemP.GetString("false_description"),
                            RawMinValue = itemP.TryGetNode("min_value", out var minNode) ? minNode?.ToString() ?? "" : "",
                            RawMaxValue = itemP.TryGetNode("max_value", out var maxNode) ? maxNode?.ToString() ?? "" : ""
                        };

                        itemResult = await worker.manage_column_async(
                            itemEntityName,
                            itemName,
                            itemP.GetString("attribute_type"),
                            itemP.GetString("display_name"),
                            itemSolutionName,
                            itemP.GetString("description"),
                            itemP.GetString("required_level"),
                            itemP.GetInt("max_length", 0),
                            itemP.GetNullableDouble("min_value"),
                            itemP.GetNullableDouble("max_value"),
                            itemP.GetInt("precision", -1),
                            itemP.GetString("format"),
                            itemP.GetString("behavior"),
                            itemP.GetInt("precision_source", -1),
                            itemP.GetJsonString("options"),
                            itemP.GetString("global_optionset_name"),
                            itemP.GetString("lookup_target"),
                            itemP.GetString("lookup_relationship_name"),
                            itemP.GetString("true_label"),
                            itemP.GetString("false_label"),
                            itemP.GetJsonString("add_options"),
                            itemP.GetJsonString("update_options"),
                            itemP.GetJsonString("delete_options"),
                            itemP.GetNullableBool("is_audit_enabled"),
                            itemP.GetNullableBool("is_valid_for_advanced_find"),
                            itemP.GetNullableBool("is_secured"),
                            itemP.GetNullableBool("is_sortable"),
                            itemP.GetString("default_value"),
                            itemP.GetString("schema_name"),
                            itemP.GetNullableBool("can_store_full_image"),
                            itemP.GetString("auto_number_format"),
                            itemP.GetNullableBool("clear_auto_number"),
                            itemP.GetNullableLong("auto_number_seed"),
                            null,
                            itemP.GetNullableString("formula_expression"),
                            itemP.GetNullableBool("is_primary_image"),
                            cancellationToken,
                            itemP.GetNullableBool("is_global_filter_enabled")).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        results.Add(new McpBatchItemResult
                        {
                            Index = i,
                            Key = fallbackKey,
                            Entity = NullIfBlank(itemEntityName),
                            Status = "error",
                            Error = ex.Message
                        });
                        if (!continueOnError) break;
                        continue;
                    }

                    if (itemResult.IsError == true)
                    {
                        failed++;
                        results.Add(new McpBatchItemResult
                        {
                            Index = i,
                            Key = fallbackKey,
                            Entity = NullIfBlank(itemEntityName),
                            Status = "error",
                            Error = McpBatchResultHelper.ExtractErrorMessage(itemResult)
                        });
                        if (!continueOnError) break;
                        continue;
                    }

                    var resolvedKey = McpBatchResultHelper.TryGetStructuredString(itemResult, "logicalName", "attributeName", "schemaName") ?? fallbackKey;
                    var resolvedEntity = McpBatchResultHelper.TryGetStructuredString(itemResult, "entityName") ?? NullIfBlank(itemEntityName);
                    var metadataId = McpBatchResultHelper.TryGetStructuredString(itemResult, "metadataId");

                    if (!isDryRun && !string.IsNullOrWhiteSpace(resolvedEntity))
                        affectedEntities.Add(resolvedEntity!);

                    succeeded++;
                    results.Add(new McpBatchItemResult
                    {
                        Index = i,
                        Key = resolvedKey,
                        Entity = resolvedEntity,
                        Status = isDryRun ? "not_executed" : "ok",
                        Id = metadataId
                    });
                }
            }

            var published = false;
            List<string>? publishedEntities = null;
            string? publishWarning = null;
            if (publishRequested && !isDryRun && affectedEntities.Count > 0)
            {
                var entityList = affectedEntities.OrderBy(e => e, StringComparer.OrdinalIgnoreCase).ToList();
                published = PublishHelper.PublishEntities(conn.Context, conn.OrgService, entityList);
                if (published)
                    publishedEntities = entityList;
                else
                    publishWarning = $"Batch changes saved, but publishing [{string.Join(", ", entityList)}] failed. Retry with manage_admin(resource='publish', target='{string.Join(",", entityList)}').";
            }

            return McpBatchResultHelper.BuildResult(
                "manage_schema(column)",
                normalizedAction,
                items.Count,
                succeeded,
                failed,
                isDryRun,
                published,
                publishedEntities,
                publishWarning,
                results);
        }

        private static string FirstNonEmpty(params string?[] candidates)
        {
            foreach (var c in candidates)
            {
                if (!string.IsNullOrWhiteSpace(c))
                    return c!.Trim();
            }
            return "";
        }

        private static string? NullIfBlank(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
