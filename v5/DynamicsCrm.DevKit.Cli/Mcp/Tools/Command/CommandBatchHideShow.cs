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

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Command
{
    internal static class CommandBatchHideShow
    {
        private static readonly string[] BatchTopLevelPayloadKeys =
        [
            "items", "publish", "continue_on_error",
            "location", "scope", "app_id", "app_name"
        ];

        internal static readonly string[] ItemAllowedKeys =
        [
            "id", "command_id", "entity_name", "label", "name", "uniquename",
            "location", "scope", "app_id", "app_name", "solution_name"
        ];

        private static readonly HashSet<string> ValidScopes = new(StringComparer.OrdinalIgnoreCase)
        {
            "app", "table", "global"
        };

        private static readonly HashSet<string> ValidLocations = new(StringComparer.OrdinalIgnoreCase)
        {
            "form", "main_grid", "maingrid", "sub_grid", "subgrid",
            "associated_grid", "associatedgrid", "quick_form", "quickform",
            "global_header", "globalheader", "dashboard"
        };

        internal static CallToolResult? ValidateBatchEnvelope(
            string normalizedAction,
            string? topLevelId,
            McpPayload payload,
            out JsonArray? items,
            out bool publishRequested,
            out bool continueOnError)
        {
            items = null;
            publishRequested = false;
            continueOnError = true;

            if (!string.IsNullOrWhiteSpace(topLevelId))
            {
                return McpToolResults.Error(
                    $"Do not pass top-level id when using payload.items for command '{normalizedAction}' batch.",
                    "Specify id (or label/name/uniquename) inside each object of payload.items.");
            }

            var topKeyErr = payload.ValidateAllowedKeys(
                BatchTopLevelPayloadKeys,
                $"manage_commanding(command:{normalizedAction} batch)",
                "docs://instructions_for_manage_command",
                ["resource", "action", "entity_name", "id", "solution_name", "env"]);
            if (topKeyErr != null)
                return topKeyErr;

            if (!payload.TryGetNode("items", out var itemsNode) || itemsNode is not JsonArray arr || arr.Count == 0)
            {
                return McpToolResults.Error(
                    "payload.items must be a non-empty JSON array of command target objects.",
                    "Pass at least one command object in payload.items.");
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
            string normalizedAction,
            string? defaultEntityName,
            string? defaultSolutionName,
            McpPayload topPayload,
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

            var defaultLocation = topPayload.GetNullableString("location") ?? "";
            var defaultScope = topPayload.GetNullableString("scope") ?? "";
            var defaultAppId = topPayload.GetNullableString("app_id") ?? "";
            var defaultAppName = topPayload.GetNullableString("app_name") ?? "";

            var results = new List<McpBatchItemResult>(items.Count);
            var suppressedEntities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var suppressedApps = new HashSet<Guid>();
            var suppressedRibbon = false;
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
                    var itemId = FirstNonEmpty(itemP.GetNullableString("id"), itemP.GetNullableString("command_id"));
                    var itemUniqueName = itemP.GetNullableString("uniquename") ?? "";
                    var itemLabel = FirstNonEmpty(itemP.GetNullableString("label"), itemP.GetNullableString("name"));
                    var itemScope = itemP.GetNullableString("scope") ?? defaultScope;
                    var normalizedItemScope = itemScope.Trim().ToLowerInvariant();

                    var itemEntity = itemP.HasKey("entity_name")
                        ? (itemP.GetNullableString("entity_name") ?? "")
                        : (normalizedItemScope == "global" ? "" : (defaultEntityName ?? ""));

                    var itemLocation = itemP.HasKey("location")
                        ? (itemP.GetNullableString("location") ?? "")
                        : defaultLocation;

                    var itemAppId = itemP.HasKey("app_id")
                        ? (itemP.GetNullableString("app_id") ?? "")
                        : (normalizedItemScope is "table" or "global" ? "" : defaultAppId);

                    var itemAppName = itemP.HasKey("app_name")
                        ? (itemP.GetNullableString("app_name") ?? "")
                        : (normalizedItemScope is "table" or "global" ? "" : defaultAppName);

                    var itemSolution = itemP.GetNullableString("solution_name") ?? defaultSolutionName ?? "";
                    var fallbackKey = FirstNonEmpty(itemLabel, itemUniqueName, itemId, $"item[{i}]");

                    var keyError = itemP.ValidateAllowedKeys(
                        ItemAllowedKeys,
                        $"manage_commanding(command:{normalizedAction}) items[{i}]",
                        "docs://instructions_for_manage_command");
                    if (keyError != null)
                    {
                        failed++;
                        results.Add(new McpBatchItemResult
                        {
                            Index = i,
                            Key = fallbackKey,
                            Entity = NullIfBlank(itemEntity),
                            Status = "error",
                            Error = McpBatchResultHelper.ExtractErrorMessage(keyError)
                        });
                        if (!continueOnError) break;
                        continue;
                    }

                    var preValidationError = ValidateItemSelectors(
                        normalizedAction, itemId, itemLabel, itemUniqueName, itemEntity,
                        itemLocation, normalizedItemScope, itemAppId, itemAppName);
                    if (preValidationError != null)
                    {
                        failed++;
                        results.Add(new McpBatchItemResult
                        {
                            Index = i,
                            Key = fallbackKey,
                            Entity = NullIfBlank(itemEntity),
                            Status = "error",
                            Error = preValidationError
                        });
                        if (!continueOnError) break;
                        continue;
                    }

                    reporter.Report(i + 1, items.Count, $"Command batch {normalizedAction} {i + 1}/{items.Count} ('{fallbackKey}')...");

                    CallToolResult itemResult;
                    var worker = new ManageCommandTool(conn.OrgService, effectiveOptions, conn.Context)
                    {
                        AskUser = askUser,
                        EnvironmentLabel = conn.EnvFolderName,
                        EnvironmentHost = conn.EnvironmentHost,
                        WorkspaceFolder = workspaceFolder,
                        SuppressedPublishEntities = suppressedEntities,
                        SuppressedPublishApps = suppressedApps
                    };

                    try
                    {
                        var effectiveCommandId = itemId;
                        var effectiveLabel = itemLabel;

                        if (string.IsNullOrWhiteSpace(effectiveCommandId) && !string.IsNullOrWhiteSpace(itemUniqueName))
                        {
                            var matchedByUniqueName = worker.FindAppActionIdByUniqueName(itemUniqueName);
                            if (matchedByUniqueName.HasValue)
                                effectiveCommandId = matchedByUniqueName.Value.ToString("D");
                            else if (string.IsNullOrWhiteSpace(effectiveLabel))
                                effectiveLabel = itemUniqueName;
                        }

                        itemResult = await worker.manage_command_async(
                            action: normalizedAction,
                            command_id: effectiveCommandId,
                            entity_name: itemEntity,
                            location: itemLocation,
                            app_id: itemAppId,
                            label: effectiveLabel,
                            app_name: itemAppName,
                            scope: itemScope,
                            solution_name: itemSolution,
                            uniquename: itemUniqueName,
                            cancellationToken: cancellationToken).ConfigureAwait(false);

                        if (worker.SuppressedPublishRibbon)
                            suppressedRibbon = true;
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
                            Entity = NullIfBlank(itemEntity),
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
                            Entity = NullIfBlank(itemEntity),
                            Status = "error",
                            Error = McpBatchResultHelper.ExtractErrorMessage(itemResult)
                        });
                        if (!continueOnError) break;
                        continue;
                    }

                    var resolvedId = McpBatchResultHelper.TryGetStructuredString(itemResult, "commandId");
                    succeeded++;
                    results.Add(new McpBatchItemResult
                    {
                        Index = i,
                        Key = fallbackKey,
                        Entity = NullIfBlank(itemEntity),
                        Status = isDryRun ? "not_executed" : "ok",
                        Id = resolvedId
                    });
                }
            }

            var published = false;
            List<string>? publishedEntities = null;
            string? publishWarning = null;
            var hasPublishTargets = suppressedEntities.Count > 0 || suppressedApps.Count > 0 || suppressedRibbon;
            if (publishRequested && !isDryRun && hasPublishTargets)
            {
                var entityList = suppressedEntities.OrderBy(e => e, StringComparer.OrdinalIgnoreCase).ToList();
                var appList = suppressedApps.ToList();

                if (appList.Count == 0 && !suppressedRibbon)
                    published = PublishHelper.PublishEntities(conn.Context, conn.OrgService, entityList);
                else if (entityList.Count == 0 && !suppressedRibbon)
                    published = PublishHelper.PublishAppModules(conn.Context, conn.OrgService, appList);
                else if (entityList.Count == 0 && appList.Count == 0)
                    published = PublishHelper.PublishRibbon(conn.Context, conn.OrgService);
                else
                    published = PublishHelper.PublishTargeted(conn.Context, conn.OrgService, new PublishTargetedPayload
                    {
                        EntityNames = entityList,
                        AppModuleIds = appList,
                        IncludeRibbons = suppressedRibbon
                    });

                if (published)
                {
                    if (entityList.Count > 0)
                        publishedEntities = entityList;
                }
                else
                {
                    var targetDesc = entityList.Count > 0 ? string.Join(",", entityList) : "command targets";
                    publishWarning = $"Batch changes saved, but publishing ({targetDesc}) failed. Retry with manage_admin(resource='publish').";
                }
            }

            return McpBatchResultHelper.BuildResult(
                "manage_commanding(command)",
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

        private static string? ValidateItemSelectors(
            string action,
            string itemId,
            string itemLabel,
            string itemUniqueName,
            string itemEntity,
            string itemLocation,
            string normalizedScope,
            string itemAppId,
            string itemAppName)
        {
            if (!string.IsNullOrWhiteSpace(normalizedScope) && !ValidScopes.Contains(normalizedScope))
                return $"Invalid scope '{normalizedScope}'. Valid values: 'app', 'table', 'global'.";

            if (!string.IsNullOrWhiteSpace(itemLocation) && !ValidLocations.Contains(itemLocation.Trim()))
                return $"Invalid location '{itemLocation.Trim()}'.";

            if (!string.IsNullOrWhiteSpace(itemId))
            {
                if (!Guid.TryParse(itemId.Trim(), out var parsed) || parsed == Guid.Empty)
                    return $"'{itemId.Trim()}' is not a valid GUID.";
                return null;
            }

            if (string.IsNullOrWhiteSpace(itemLabel) && string.IsNullOrWhiteSpace(itemUniqueName))
                return $"Provide id OR (label/name/uniquename + location) for action='{action}'.";

            if (string.IsNullOrWhiteSpace(itemUniqueName))
            {
                var effectiveScope = string.IsNullOrEmpty(normalizedScope) ? "app" : normalizedScope;
                if (string.IsNullOrWhiteSpace(itemLocation))
                    return $"location is required when using label/name lookup for action='{action}'.";
                if (effectiveScope != "global" && string.IsNullOrWhiteSpace(itemEntity))
                    return $"entity_name is required for action='{action}' with scope='{effectiveScope}'.";
                if (effectiveScope == "app" && action == "hide" &&
                    string.IsNullOrWhiteSpace(itemAppId) && string.IsNullOrWhiteSpace(itemAppName))
                    return "app_id or app_name is required for action='hide' with scope='app'.";
                if (effectiveScope == "table" && (!string.IsNullOrWhiteSpace(itemAppId) || !string.IsNullOrWhiteSpace(itemAppName)))
                    return $"app_id and app_name must not be specified when scope='table' for action='{action}'.";
                if (effectiveScope == "global" && (!string.IsNullOrWhiteSpace(itemEntity) || !string.IsNullOrWhiteSpace(itemAppId) || !string.IsNullOrWhiteSpace(itemAppName)))
                    return $"entity_name, app_id, and app_name must not be specified when scope='global' for action='{action}'.";
            }

            return null;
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
