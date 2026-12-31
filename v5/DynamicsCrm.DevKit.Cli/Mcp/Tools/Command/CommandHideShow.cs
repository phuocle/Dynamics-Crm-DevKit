using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public partial class ManageCommandTool
    {
        // ── Hide / Show ──────────────────────────────────────────

        private CallToolResult HandleHideShow(string commandId, string entityName, string location, string appId, string appName, string label, bool wantHidden) =>
            HandleHideShowScoped(commandId, entityName, location, appId, appName, label, wantHidden, "", "");

        private CallToolResult HandleHideShowScoped(string commandId, string entityName, string location, string appId, string appName, string label, bool wantHidden, string scope) =>
            HandleHideShowScoped(commandId, entityName, location, appId, appName, label, wantHidden, scope, "");

        private CallToolResult HandleHideShowScoped(string commandId, string entityName, string location, string appId, string appName, string label, bool wantHidden, string scope, string solutionName)
        {
            var (resolvedSolutionUniqueName, solErr) = ResolveSolutionUniqueName(solutionName);
            if (solErr != null)
                return solErr;

            if (_options.DryRun)
            {
                var action = wantHidden ? "hide" : "show";
                var dryMsg = $"Would {action} appaction command '{commandId}'." +
                    (resolvedSolutionUniqueName != null ? $" (solution={resolvedSolutionUniqueName})" : "");
                return DryRun(dryMsg, new ManageCommandResult
                {
                    Action = action,
                    Status = "not_executed",
                    CommandId = commandId,
                    Message = $"The appaction command was not {(wantHidden ? "hidden" : "shown")}.",
                    SolutionName = resolvedSolutionUniqueName,
                    CreateMode = resolvedSolutionUniqueName != null
                        ? SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent.ToString()
                        : SolutionComponentCreateMode.None.ToString(),
                    IsAddToSolution = resolvedSolutionUniqueName != null,
                    AddToSolutionMethod = resolvedSolutionUniqueName != null ? "AddSolutionComponentRequest" : "none"
                });
            }

            var verb = wantHidden ? "hide" : "show";

            if (!string.IsNullOrWhiteSpace(scope) && !ValidScopes.Contains(scope.Trim()))
                return Error($"Invalid scope '{scope.Trim()}'.",
                    "Valid values: 'app' (default), 'table', 'global'.");

            // Path 1: command_id provided
            if (!string.IsNullOrWhiteSpace(commandId))
            {
                if (!Guid.TryParse(commandId.Trim(), out var cmdGuid))
                    return Error($"'{commandId.Trim()}' is not a valid GUID.",
                        "Pass an appaction GUID. Use manage_commanding(resource='command', action='list') to find command IDs.");

                var existing = RetrieveAppActionOrNull(cmdGuid,
                    "name", "buttonlabeltext", "hidden", "context", "contextvalue",
                    "location", "origin", "appmoduleid", "sequence", "fonticon",
                    "onclickeventtype", "onclickeventjavascriptfunctionname",
                    "onclickeventjavascriptwebresourceid", "visibilitytype");
                if (existing == null)
                    return Error($"Command '{commandId.Trim()}' not found.",
                        "Use manage_commanding(resource='command', action='list') to find valid command IDs.");

                var existingContext = existing.GetAttributeValue<OptionSetValue>("context")?.Value;
                var existingContextVal = existing.GetAttributeValue<string>("contextvalue");
                var existingAppId = existing.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
                var existingName = existing.GetAttributeValue<string>("name") ?? "";
                var isGlobalCommand = existingContext == 0
                    || string.IsNullOrWhiteSpace(existingContextVal)
                    || string.Equals(existingContextVal, "{!EntityLogicalName}", StringComparison.OrdinalIgnoreCase);

                if (isGlobalCommand)
                {
                    var normalizedCmdScope = string.IsNullOrWhiteSpace(scope) ? "" : scope.Trim().ToLowerInvariant();
                    var hasEntityOrAppArgs = !string.IsNullOrWhiteSpace(entityName)
                        || !string.IsNullOrWhiteSpace(appId)
                        || !string.IsNullOrWhiteSpace(appName);

                    if (normalizedCmdScope == "global")
                    {
                        if (hasEntityOrAppArgs)
                            return Error($"entity_name, app_id, and app_name must not be specified when scope='global' for action='{verb}'.",
                                "Global commands apply to all tables and all apps.");
                    }
                    else if (hasEntityOrAppArgs || normalizedCmdScope == "table" || normalizedCmdScope == "app")
                    {
                        var effectiveScope = string.IsNullOrEmpty(normalizedCmdScope) ? "app" : normalizedCmdScope;
                        if (effectiveScope == "table" && (!string.IsNullOrWhiteSpace(appId) || !string.IsNullOrWhiteSpace(appName)))
                            return Error($"app_id and app_name must not be specified when scope='table' for action='{verb}'.",
                                "Table-scoped commands apply across all apps.");
                        if (string.IsNullOrWhiteSpace(entityName))
                            return Error($"entity_name is required when hiding or showing a global command at scope='{effectiveScope}'.",
                                "Pass the entity Display Name or logical name. Use inspect_metadata(resource='tables') to list available tables.");
                        if (effectiveScope == "app" && wantHidden && string.IsNullOrWhiteSpace(appId) && string.IsNullOrWhiteSpace(appName))
                            return Error("app_id or app_name is required for action='hide'.",
                                "Multiple apps may exist — specify which app to apply the hide override to, or pass scope='table' to hide across all apps.");

                        int cmdLocValue;
                        if (!string.IsNullOrWhiteSpace(location))
                        {
                            if (!LocationFilterMap.TryGetValue(location.Trim(), out cmdLocValue))
                                return Error($"Invalid location '{location.Trim()}'.",
                                    "Valid values: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");
                        }
                        else
                        {
                            cmdLocValue = existing.GetAttributeValue<OptionSetValue>("location")?.Value ?? 0;
                        }

                        var (targetEntityLogical, targetEntityErr) = ResolveEntityLogicalName(entityName);
                        if (targetEntityErr != null)
                            return Error(targetEntityErr.Split("\r\n")[0],
                                "Use inspect_metadata(resource='tables') to list available tables.");

                        var existingLabel = existing.GetAttributeValue<string>("buttonlabeltext");
                        var effectiveLabel = !string.IsNullOrWhiteSpace(label)
                            ? label.Trim()
                            : (!string.IsNullOrWhiteSpace(existingLabel) ? existingLabel.Trim() : ExtractLabelFromCommandName(existingName));

                        return ExecuteEntityScopedHideShow(
                            effectiveLabel,
                            targetEntityLogical,
                            cmdLocValue,
                            effectiveScope,
                            appId,
                            appName,
                            wantHidden,
                            oobTemplateOverride: existing,
                            overrideCommandName: NullIfEmpty(existingName),
                            solutionName: solutionName);
                    }
                    else if (existingName.Contains("{!EntityLogicalName}", StringComparison.OrdinalIgnoreCase))
                    {
                        return Error(
                            $"Command '{existingName}' is a global OOB command (context=All). Hiding or showing it directly would affect all tables in the organization.",
                            "Pass entity_name with scope='table' (or scope='app' with app_id/app_name) to create a table/app override, or pass scope='global' to explicitly modify the global command.");
                    }
                }

                if (!wantHidden && IsOobOverrideCommand(existing))
                {
                    var commandName = existing.GetAttributeValue<string>("name") ?? commandId.Trim();
                    DataverseMutationExecutor.Delete(_context, _orgService, "appaction", cmdGuid);
                    var pubNote = PublishCommandTarget(existingContextVal, existingAppId);

                    var deletedMsg = $"OOB command override '{commandName}' deleted. {pubNote}";
                    var deletedResult = new ManageCommandResult { Action = verb, Status = "success", CommandId = commandId.Trim(), Message = deletedMsg };
                    return Success(deletedMsg, deletedResult);
                }

                var alreadyHidden = existing.GetAttributeValue<bool?>("hidden") ?? false;
                if (alreadyHidden == wantHidden)
                {
                    var noopSolResult = wantHidden ? AddCommandToSolution(cmdGuid, resolvedSolutionUniqueName) : null;
                    var state = wantHidden ? "already hidden" : "already visible";
                    var msg = $"Command '{existing.GetAttributeValue<string>("name") ?? commandId.Trim()}' is {state}. No change needed." +
                        (wantHidden ? FormatSolutionSuffix(resolvedSolutionUniqueName, noopSolResult) : "");
                    var noopResult = new ManageCommandResult
                    {
                        Action = verb,
                        Status = "success",
                        CommandId = commandId.Trim(),
                        Message = msg,
                        SolutionName = wantHidden ? resolvedSolutionUniqueName : null,
                        IsAddToSolution = noopSolResult?.IsAddToSolution ?? false,
                        AddToSolutionMethod = noopSolResult?.AddToSolutionMethod ?? "none",
                        AddToSolutionWarning = noopSolResult?.AddToSolutionWarning
                    };
                    return Success(msg, noopResult);
                }

                var update = new Entity("appaction", cmdGuid);
                update["hidden"] = wantHidden;
                DataverseMutationExecutor.Update(_context, _orgService, update);
                var cmdSolResult = wantHidden ? AddCommandToSolution(cmdGuid, resolvedSolutionUniqueName) : null;
                var publishNote = PublishCommandTarget(isGlobalCommand ? null : existingContextVal, existingAppId);

                var doneMsg = $"Command '{existing.GetAttributeValue<string>("name") ?? commandId.Trim()}' is now {(wantHidden ? "hidden" : "visible")}. {publishNote}" +
                    (wantHidden ? FormatSolutionSuffix(resolvedSolutionUniqueName, cmdSolResult) : "");
                var doneResult = new ManageCommandResult
                {
                    Action = verb,
                    Status = "success",
                    CommandId = commandId.Trim(),
                    Message = doneMsg,
                    SolutionName = wantHidden ? resolvedSolutionUniqueName : null,
                    IsAddToSolution = cmdSolResult?.IsAddToSolution ?? false,
                    AddToSolutionMethod = cmdSolResult?.AddToSolutionMethod ?? "none",
                    AddToSolutionWarning = cmdSolResult?.AddToSolutionWarning
                };
                return Success(doneMsg, doneResult);
            }

            var normalizedScope = string.IsNullOrWhiteSpace(scope) ? "app" : scope.Trim().ToLowerInvariant();

            if (normalizedScope == "global")
            {
                if (string.IsNullOrWhiteSpace(label))
                    return Error($"Provide command_id OR (label + location) for action='{verb}' with scope='global'.",
                        "Pass command_id (appaction GUID), or label together with location.");
                if (!string.IsNullOrWhiteSpace(entityName) || !string.IsNullOrWhiteSpace(appId) || !string.IsNullOrWhiteSpace(appName))
                    return Error($"entity_name, app_id, and app_name must not be specified when scope='global' for action='{verb}'.",
                        "Global commands apply to all tables and all apps.");
                if (string.IsNullOrWhiteSpace(location))
                    return Error($"location is required when using label lookup for action='{verb}'.",
                        "Pass one of: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");
                if (!LocationFilterMap.TryGetValue(location.Trim(), out var globalLocValue))
                    return Error($"Invalid location '{location.Trim()}'.",
                        "Valid values: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");

                var globalFound = FindCommandByLabelScoped(label.Trim(), null, globalLocValue, "global");
                if (globalFound == null)
                    return Error($"Global command '{label.Trim()}' not found at location '{LocationMap[globalLocValue]}'.",
                        "Use manage_commanding(resource='command', action='list', scope='global') to find existing global commands.");

                var globalAlreadyHidden = globalFound.GetAttributeValue<bool?>("hidden") ?? false;
                if (globalAlreadyHidden == wantHidden)
                {
                    var globalNoopSol = wantHidden ? AddCommandToSolution(globalFound.Id, resolvedSolutionUniqueName) : null;
                    var state = wantHidden ? "already hidden" : "already visible";
                    var msg = $"Command '{label.Trim()}' is {state}. No change needed." +
                        (wantHidden ? FormatSolutionSuffix(resolvedSolutionUniqueName, globalNoopSol) : "");
                    return Success(msg, new ManageCommandResult
                    {
                        Action = verb,
                        Status = "success",
                        CommandId = globalFound.Id.ToString(),
                        Message = msg,
                        SolutionName = wantHidden ? resolvedSolutionUniqueName : null,
                        IsAddToSolution = globalNoopSol?.IsAddToSolution ?? false,
                        AddToSolutionMethod = globalNoopSol?.AddToSolutionMethod ?? "none",
                        AddToSolutionWarning = globalNoopSol?.AddToSolutionWarning
                    });
                }

                var globalUpdate = new Entity("appaction", globalFound.Id) { ["hidden"] = wantHidden };
                DataverseMutationExecutor.Update(_context, _orgService, globalUpdate);
                var globalSolResult = wantHidden ? AddCommandToSolution(globalFound.Id, resolvedSolutionUniqueName) : null;
                var globalPubNote = PublishCommandTarget(null);
                var globalDoneMsg = $"Command '{label.Trim()}' is now {(wantHidden ? "hidden" : "visible")}. {globalPubNote}" +
                    (wantHidden ? FormatSolutionSuffix(resolvedSolutionUniqueName, globalSolResult) : "");
                return Success(globalDoneMsg, new ManageCommandResult
                {
                    Action = verb,
                    Status = "success",
                    CommandId = globalFound.Id.ToString(),
                    Message = globalDoneMsg,
                    SolutionName = wantHidden ? resolvedSolutionUniqueName : null,
                    IsAddToSolution = globalSolResult?.IsAddToSolution ?? false,
                    AddToSolutionMethod = globalSolResult?.AddToSolutionMethod ?? "none",
                    AddToSolutionWarning = globalSolResult?.AddToSolutionWarning
                });
            }

            if (normalizedScope == "table")
            {
                if (string.IsNullOrWhiteSpace(label))
                    return Error($"Provide command_id OR (label + entity_name + location) for action='{verb}' with scope='table'.",
                        "Pass command_id (appaction GUID), or label together with entity_name and location.");
                if (!string.IsNullOrWhiteSpace(appId) || !string.IsNullOrWhiteSpace(appName))
                    return Error($"app_id and app_name must not be specified when scope='table' for action='{verb}'.",
                        "Table-scoped commands apply across all apps.");
                if (string.IsNullOrWhiteSpace(entityName))
                    return Error($"entity_name is required when using label lookup for action='{verb}'.",
                        "Pass the entity Display Name or logical name. Use inspect_metadata(resource='tables') to list available tables.");
                if (string.IsNullOrWhiteSpace(location))
                    return Error($"location is required when using label lookup for action='{verb}'.",
                        "Pass one of: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");
                if (!LocationFilterMap.TryGetValue(location.Trim(), out var tableLocValue))
                    return Error($"Invalid location '{location.Trim()}'.",
                        "Valid values: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");

                var (tableEntityLogical, tableEntityErr) = ResolveEntityLogicalName(entityName);
                if (tableEntityErr != null)
                    return Error(tableEntityErr.Split("\r\n")[0],
                        "Use inspect_metadata(resource='tables') to list available tables.");

                return ExecuteEntityScopedHideShow(label.Trim(), tableEntityLogical, tableLocValue, "table", appId, appName, wantHidden, solutionName: solutionName);
            }

            // Path 2: lookup by label + entity + location (scope = 'app' default)
            if (string.IsNullOrWhiteSpace(label))
                return Error($"Provide command_id OR (label + entity_name + location) for action='{verb}'.",
                    "Pass command_id (appaction GUID), or label together with entity_name and location for fuzzy lookup.");
            if (string.IsNullOrWhiteSpace(entityName))
                return Error($"entity_name is required when using label lookup for action='{verb}'.",
                    "Pass the entity Display Name or logical name. Use inspect_metadata(resource='tables') to list available tables.");
            if (string.IsNullOrWhiteSpace(location))
                return Error($"location is required when using label lookup for action='{verb}'.",
                    "Pass one of: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");
            if (wantHidden && string.IsNullOrWhiteSpace(appId) && string.IsNullOrWhiteSpace(appName))
                return Error("app_id or app_name is required for action='hide'.",
                    "Multiple apps may exist — specify which app to apply the hide override to. Use manage_ui(resource='app', action='list') to discover apps.");

            if (!LocationFilterMap.TryGetValue(location.Trim(), out var locationValue))
                return Error($"Invalid location '{location.Trim()}'.",
                    "Valid values: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");

            var (resolvedEntityName, entityError) = ResolveEntityLogicalName(entityName);
            if (entityError != null)
                return Error(entityError.Split("\r\n")[0],
                    "Use inspect_metadata(resource='tables') to list available tables.");

            return ExecuteEntityScopedHideShow(label.Trim(), resolvedEntityName, locationValue, "app", appId, appName, wantHidden, solutionName: solutionName);
        }

        private CallToolResult ExecuteEntityScopedHideShow(
            string trimmedLabel,
            string entityLogical,
            int locationValue,
            string normalizedScope,
            string appId,
            string appName,
            bool wantHidden,
            Entity oobTemplateOverride = null,
            string overrideCommandName = null,
            string solutionName = null)
        {
            var (resolvedSolutionUniqueName, solErr) = ResolveSolutionUniqueName(solutionName);
            if (solErr != null)
                return solErr;

            var verb = wantHidden ? "hide" : "show";

            Guid? resolvedAppId = null;
            if (normalizedScope == "app" && (!string.IsNullOrWhiteSpace(appId) || !string.IsNullOrWhiteSpace(appName)))
            {
                resolvedAppId = ResolveAppId(appId, appName, out var appResolveError2);
                if (resolvedAppId == null)
                    return Error((appResolveError2 ?? "Could not resolve app.").Split("\r\n")[0],
                        "Pass app_id (app module GUID) or app_name. Use manage_ui(resource='app', action='list') to discover apps.");
            }

            var (resolvedOobName, resolvedButtonLabel, resolvedOobTemplate, oobCandidates) =
                ResolveCanonicalOobCommand(trimmedLabel, entityLogical, locationValue, overrideCommandName, oobTemplateOverride);

            var found = !string.IsNullOrWhiteSpace(resolvedOobName)
                ? FindCommandByNameScoped(resolvedOobName, entityLogical, locationValue, normalizedScope, resolvedAppId)
                : FindCommandByLabelScoped(trimmedLabel, entityLogical, locationValue, normalizedScope, resolvedAppId);

            if (found != null)
            {
                if (!wantHidden && IsOobOverrideCommand(found))
                {
                    var commandName = found.GetAttributeValue<string>("name") ?? trimmedLabel;
                    var rawContext = found.GetAttributeValue<string>("contextvalue");
                    var contextValue = !string.IsNullOrWhiteSpace(rawContext) ? rawContext : entityLogical;
                    DataverseMutationExecutor.Delete(_context, _orgService, "appaction", found.Id);
                    var deletedPubNote = PublishCommandTarget(contextValue.Trim().ToLowerInvariant());

                    var deletedMsg2 = $"OOB command override '{commandName}' deleted. {deletedPubNote}";
                    var deletedResult2 = new ManageCommandResult { Action = verb, Status = "success", CommandId = found.Id.ToString(), Message = deletedMsg2 };
                    return Success(deletedMsg2, deletedResult2);
                }

                var alreadyHidden = found.GetAttributeValue<bool?>("hidden") ?? false;
                if (alreadyHidden == wantHidden)
                {
                    var noopSol = wantHidden ? AddCommandToSolution(found.Id, resolvedSolutionUniqueName) : null;
                    var state = wantHidden ? "already hidden" : "already visible";
                    var msg2 = $"Command '{trimmedLabel}' is {state}. No change needed." +
                        (wantHidden ? FormatSolutionSuffix(resolvedSolutionUniqueName, noopSol) : "");
                    var noopResult2 = new ManageCommandResult
                    {
                        Action = verb,
                        Status = "success",
                        CommandId = found.Id.ToString(),
                        Message = msg2,
                        SolutionName = wantHidden ? resolvedSolutionUniqueName : null,
                        IsAddToSolution = noopSol?.IsAddToSolution ?? false,
                        AddToSolutionMethod = noopSol?.AddToSolutionMethod ?? "none",
                        AddToSolutionWarning = noopSol?.AddToSolutionWarning
                    };
                    return Success(msg2, noopResult2);
                }

                var update2 = new Entity("appaction", found.Id);
                update2["hidden"] = wantHidden;
                DataverseMutationExecutor.Update(_context, _orgService, update2);
                var existingSol = wantHidden ? AddCommandToSolution(found.Id, resolvedSolutionUniqueName) : null;
                var rawPublish = found.GetAttributeValue<string>("contextvalue");
                var publishEntity = !string.IsNullOrWhiteSpace(rawPublish) ? rawPublish : entityLogical;
                var updatedPubNote = PublishCommandTarget(publishEntity.Trim().ToLowerInvariant());

                var doneMsg2 = $"Command '{trimmedLabel}' is now {(wantHidden ? "hidden" : "visible")}. {updatedPubNote}" +
                    (wantHidden ? FormatSolutionSuffix(resolvedSolutionUniqueName, existingSol) : "");
                var doneResult2 = new ManageCommandResult
                {
                    Action = verb,
                    Status = "success",
                    CommandId = found.Id.ToString(),
                    Message = doneMsg2,
                    SolutionName = wantHidden ? resolvedSolutionUniqueName : null,
                    IsAddToSolution = existingSol?.IsAddToSolution ?? false,
                    AddToSolutionMethod = existingSol?.AddToSolutionMethod ?? "none",
                    AddToSolutionWarning = existingSol?.AddToSolutionWarning
                };
                return Success(doneMsg2, doneResult2);
            }

            // No appaction record exists yet
            if (!wantHidden)
            {
                // show: OOB button with no override record is visible by default — nothing to do
                var noRecordMsg = $"Command '{trimmedLabel}' has no appaction override record. OOB buttons are visible by default — no action needed.";
                var noRecordResult = new ManageCommandResult { Action = verb, Status = "success", Message = noRecordMsg };
                return Success(noRecordMsg, noRecordResult);
            }

            // Block if this label belongs solely to a custom classic ribbon button (not an OOB command)
            if (string.IsNullOrWhiteSpace(resolvedOobName) && IsClassicRibbonButton(trimmedLabel, entityLogical))
                return Error($"'{trimmedLabel}' is a classic ribbon button defined via manage_commanding(resource='ribbon') and cannot be hidden using manage_commanding(resource='command').",
                    "Use manage_commanding(resource='ribbon') to hide it instead.");

            // Never silently create an orphan stub when no existing custom or OOB command matched
            if (string.IsNullOrWhiteSpace(resolvedOobName))
                return BuildCommandNotFoundError(trimmedLabel, entityLogical, locationValue, oobCandidates);

            var overrideName = resolvedOobName;
            var effectiveButtonLabel = !string.IsNullOrWhiteSpace(resolvedButtonLabel) ? resolvedButtonLabel : trimmedLabel;
            Entity resolvedAppEntity = null;
            var isDraftOnlyApp = false;
            var appUniqueName = "global";
            if (resolvedAppId.HasValue)
            {
                var appMeta = ResolveAppModuleMetadata(resolvedAppId.Value);
                resolvedAppEntity = appMeta.Entity;
                isDraftOnlyApp = appMeta.IsDraftOnly;
                appUniqueName = resolvedAppEntity?.GetAttributeValue<string>("uniquename") ?? resolvedAppId.Value.ToString("N");
            }
            var publisherPrefix = ResolvePublisherPrefix(entityLogical);
            _ = ResolveEntitySchemaName(entityLogical);
            var uniqueName = $"{publisherPrefix}__{overrideName}!{appUniqueName}!{entityLogical}!{locationValue}";

            var contextEntityId = ResolveEntityId(entityLogical);

            // Look up OOB template to copy fonticon, sequence, onclickeventtype, etc.
            var oobTemplate = oobTemplateOverride ?? resolvedOobTemplate ?? FindOobTemplate(overrideName, locationValue);

            var newEntity = new Entity("appaction");
            newEntity["name"] = overrideName;
            newEntity["uniquename"] = uniqueName;
            newEntity["context"] = new OptionSetValue(1); // Entity
            newEntity["contextvalue"] = entityLogical;
            if (contextEntityId.HasValue)
                newEntity["contextentity"] = new EntityReference("entity", contextEntityId.Value);
            newEntity["location"] = new OptionSetValue(locationValue);
            newEntity["buttonlabeltext"] = effectiveButtonLabel;
            newEntity["type"] = new OptionSetValue(0); // Standard Button
            newEntity["hidden"] = true;
            newEntity["origin"] = new OptionSetValue(2); // Enhanced Migrated — required for designer to show Hide option
            if (resolvedAppId.HasValue)
                newEntity["appmoduleid"] = new EntityReference("appmodule", resolvedAppId.Value);

            if (oobTemplate != null)
            {
                // Copy sequence from OOB template
                newEntity["sequence"] = oobTemplate.GetAttributeValue<decimal?>("sequence") ?? (decimal)100;

                // Copy fonticon (may be null — that is correct)
                var fontIconVal = oobTemplate.GetAttributeValue<string>("fonticon");
                if (!string.IsNullOrEmpty(fontIconVal))
                    newEntity["fonticon"] = fontIconVal;

                // Copy onclickeventtype
                var onClickType = oobTemplate.GetAttributeValue<OptionSetValue>("onclickeventtype");
                if (onClickType != null)
                    newEntity["onclickeventtype"] = new OptionSetValue(onClickType.Value);

                // Copy JS function name if present
                var jsFuncName = oobTemplate.GetAttributeValue<string>("onclickeventjavascriptfunctionname");
                if (!string.IsNullOrEmpty(jsFuncName))
                    newEntity["onclickeventjavascriptfunctionname"] = jsFuncName;

                // Copy JS webresource if present
                var jsWrRef = oobTemplate.GetAttributeValue<EntityReference>("onclickeventjavascriptwebresourceid");
                if (jsWrRef != null)
                    newEntity["onclickeventjavascriptwebresourceid"] = new EntityReference("webresource", jsWrRef.Id);

                // Copy visibilitytype
                var visType = oobTemplate.GetAttributeValue<OptionSetValue>("visibilitytype");
                if (visType != null)
                    newEntity["visibilitytype"] = new OptionSetValue(visType.Value);
            }
            else
            {
                newEntity["sequence"] = (decimal)100;
            }

            Guid newId;
            try
            {
                newId = DataverseMutationExecutor.Create(_context, _orgService, newEntity);
            }
            catch (Exception ex) when (resolvedAppId.HasValue && IsAppModuleMissingFault(ex, resolvedAppId.Value))
            {
                var draftApp = resolvedAppEntity ?? TryReadDraftAppModule(resolvedAppId.Value);
                if (isDraftOnlyApp || draftApp != null)
                    return BuildAppRequiresPublishError(verb, resolvedAppId.Value, draftApp, ex);
                throw;
            }

            var addResult = AddCommandToSolution(newId, resolvedSolutionUniqueName);

            var createdPubNote = PublishCommandTarget(entityLogical.Trim().ToLowerInvariant());

            var createdMsg = $"Created appaction override: command '{trimmedLabel}' on {entityLogical} ({LocationMap[locationValue]}) is now hidden. {createdPubNote}";
            if (!string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
            {
                createdMsg += (addResult?.IsAddToSolution == true)
                    ? $" Added to solution '{resolvedSolutionUniqueName}'."
                    : $" Not added to solution '{resolvedSolutionUniqueName}' (see addToSolutionWarning).";
            }

            var createdResult = new ManageCommandResult
            {
                Action = verb,
                Status = "success",
                CommandId = newId.ToString(),
                Message = createdMsg,
                SolutionName = resolvedSolutionUniqueName,
                CreateMode = resolvedSolutionUniqueName != null
                    ? SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent.ToString()
                    : SolutionComponentCreateMode.None.ToString(),
                IsAddToSolution = addResult?.IsAddToSolution ?? false,
                AddToSolutionMethod = addResult?.AddToSolutionMethod ?? "none",
                AddToSolutionWarning = addResult?.AddToSolutionWarning
            };
            return Success(createdMsg, createdResult);
        }

        private static string ExtractLabelFromCommandName(string commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName))
                return "Command";
            var lastDot = commandName.LastIndexOf('.');
            return lastDot >= 0 && lastDot < commandName.Length - 1
                ? commandName.Substring(lastDot + 1)
                : commandName;
        }

        private static readonly Dictionary<(string Prefix, string Alias), string[]> OobLabelAliasMap =
            new(PrefixAliasComparer.Instance)
            {
                // SubGrid & AssociatedGrid (both use Mscrm.SubGrid.{!EntityLogicalName}.*)
                [("SubGrid", "new")] = new[] { "AddNewStandard", "NewRecord" },
                [("SubGrid", "add new")] = new[] { "AddNewStandard" },
                [("SubGrid", "addnew")] = new[] { "AddNewStandard" },
                [("SubGrid", "addnewstandard")] = new[] { "AddNewStandard" },
                [("SubGrid", "add existing")] = new[] { "AddExistingStandard", "AddExistingAssoc" },
                [("SubGrid", "addexisting")] = new[] { "AddExistingStandard", "AddExistingAssoc" },
                [("SubGrid", "addexistingstandard")] = new[] { "AddExistingStandard" },
                [("SubGrid", "addexistingassoc")] = new[] { "AddExistingAssoc" },
                [("SubGrid", "delete")] = new[] { "DeleteSelectedRecord", "Delete" },
                [("SubGrid", "edit")] = new[] { "Edit" },
                [("SubGrid", "refresh")] = new[] { "Refresh" },
                [("SubGrid", "export to excel")] = new[] { "ExportToExcel" },
                [("SubGrid", "see associated records")] = new[] { "OpenAssociatedGridView" },
                [("SubGrid", "open associated grid")] = new[] { "OpenAssociatedGridView" },
                [("SubGrid", "word templates")] = new[] { "WordTemplate" },
                [("SubGrid", "run report")] = new[] { "RunReport" },

                // HomepageGrid (MainGrid)
                [("HomepageGrid", "new")] = new[] { "NewRecord" },
                [("HomepageGrid", "new record")] = new[] { "NewRecord" },
                [("HomepageGrid", "newrecord")] = new[] { "NewRecord" },
                [("HomepageGrid", "delete")] = new[] { "DeleteMenu", "Delete" },
                [("HomepageGrid", "edit")] = new[] { "Edit" },
                [("HomepageGrid", "activate")] = new[] { "Activate" },
                [("HomepageGrid", "deactivate")] = new[] { "Deactivate" },
                [("HomepageGrid", "refresh")] = new[] { "RefreshModern", "Refresh" },
                [("HomepageGrid", "export to excel")] = new[] { "ExportToExcel" },

                // Form
                [("Form", "new")] = new[] { "NewRecord" },
                [("Form", "new record")] = new[] { "NewRecord" },
                [("Form", "newrecord")] = new[] { "NewRecord" },
                [("Form", "save")] = new[] { "Save" },
                [("Form", "save & close")] = new[] { "SaveAndClose" },
                [("Form", "save and close")] = new[] { "SaveAndClose" },
                [("Form", "saveandclose")] = new[] { "SaveAndClose" },
                [("Form", "save & new")] = new[] { "SaveAndNew" },
                [("Form", "save and new")] = new[] { "SaveAndNew" },
                [("Form", "saveandnew")] = new[] { "SaveAndNew" },
                [("Form", "delete")] = new[] { "Delete" },
                [("Form", "activate")] = new[] { "Activate" },
                [("Form", "deactivate")] = new[] { "Deactivate" },
                [("Form", "refresh")] = new[] { "Refresh" },
            };

        private sealed class PrefixAliasComparer : IEqualityComparer<(string Prefix, string Alias)>
        {
            public static readonly PrefixAliasComparer Instance = new();
            public bool Equals((string Prefix, string Alias) x, (string Prefix, string Alias) y) =>
                string.Equals(x.Prefix, y.Prefix, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Alias, y.Alias, StringComparison.OrdinalIgnoreCase);
            public int GetHashCode((string Prefix, string Alias) obj) =>
                HashCode.Combine(
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Prefix ?? ""),
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Alias ?? ""));
        }

        internal static string[] GetOobAliasSuffixes(string label, int locationValue)
        {
            if (string.IsNullOrWhiteSpace(label))
                return Array.Empty<string>();
            var prefix = LocationOobNamePrefix(locationValue);
            var trimmed = label.Trim();
            if (OobLabelAliasMap.TryGetValue((prefix, trimmed), out var suffixes))
                return suffixes;
            var sanitized = SanitizeLabelForUniqueName(trimmed);
            if (!string.Equals(sanitized, trimmed, StringComparison.OrdinalIgnoreCase)
                && OobLabelAliasMap.TryGetValue((prefix, sanitized), out var sanitizedSuffixes))
                return sanitizedSuffixes;
            return Array.Empty<string>();
        }

        private (string CanonicalOobName, string DisplayLabel, Entity OobTemplate, List<(string Name, string Label)> OobCandidates)
            ResolveCanonicalOobCommand(
                string trimmedLabel,
                string entityLogical,
                int locationValue,
                string overrideCommandName,
                Entity oobTemplateOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(overrideCommandName))
                return (ToOobTemplateName(overrideCommandName, entityLogical), trimmedLabel, oobTemplateOverride, new List<(string, string)>());

            var candidates = new List<(string Name, string Label)>();

            // 1. Check ribbon XML for OOB buttons on this surface
            var (ribbonOobName, ribbonDisplayLabel, ribbonCandidates) =
                TryResolveOobCommandFromRibbon(trimmedLabel, entityLogical, locationValue);
            if (ribbonCandidates != null && ribbonCandidates.Count > 0)
                candidates.AddRange(ribbonCandidates);

            if (!string.IsNullOrWhiteSpace(ribbonOobName))
                return (ribbonOobName, !string.IsNullOrWhiteSpace(ribbonDisplayLabel) ? ribbonDisplayLabel : trimmedLabel, null, candidates);

            // 2. If caller passed an explicit Mscrm.* name, verify it exists as a global OOB appaction template
            if (trimmedLabel.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase))
            {
                var canonical = ToOobTemplateName(trimmedLabel, entityLogical);
                var explicitTpl = FindOobTemplate(canonical, locationValue);
                if (explicitTpl != null)
                {
                    var tplLabel = ResolveOobTemplateDisplayLabel(explicitTpl, canonical);
                    return (canonical, tplLabel, explicitTpl, candidates);
                }
            }

            // 3. Check known OOB label aliases for this location against global OOB appaction templates
            var oobPrefix = LocationOobNamePrefix(locationValue);
            var aliasSuffixes = GetOobAliasSuffixes(trimmedLabel, locationValue);
            foreach (var suffix in aliasSuffixes)
            {
                var candidateName = $"Mscrm.{oobPrefix}.{{!EntityLogicalName}}.{suffix}";
                var aliasTpl = FindOobTemplate(candidateName, locationValue);
                if (aliasTpl != null)
                {
                    var tplName = aliasTpl.GetAttributeValue<string>("name");
                    var canonicalName = !string.IsNullOrWhiteSpace(tplName)
                        ? ToOobTemplateName(tplName, entityLogical)
                        : candidateName;
                    var tplLabel = ResolveOobTemplateDisplayLabel(aliasTpl, canonicalName);
                    return (canonicalName, tplLabel, aliasTpl, candidates);
                }
            }

            // 4. Exact buttonlabeltext match against global OOB appaction templates
            var templateByLabel = FindOobTemplateByLabel(trimmedLabel, locationValue);
            if (templateByLabel != null)
            {
                var tplName = templateByLabel.GetAttributeValue<string>("name");
                if (!string.IsNullOrWhiteSpace(tplName))
                    return (ToOobTemplateName(tplName, entityLogical), trimmedLabel, templateByLabel, candidates);
            }

            // 5. Fallback: scan global OOB appaction templates for this location to match
            //    $Resources(...):Ribbon.* labels, command suffixes, and collect suggestions
            var globalTemplates = ListGlobalOobTemplates(locationValue);
            if (globalTemplates.Count > 0)
            {
                var sanitizedInput = SanitizeLabelForUniqueName(trimmedLabel);
                var aliasSet = new HashSet<string>(aliasSuffixes, StringComparer.OrdinalIgnoreCase);

                foreach (var tpl in globalTemplates)
                {
                    var tplName = tpl.GetAttributeValue<string>("name") ?? "";
                    var resolvedLbl = ResolveOobTemplateDisplayLabel(tpl, tplName);
                    candidates.Add((NormalizeCommandName(tplName, entityLogical), resolvedLbl));
                }

                var matchedTpl = globalTemplates.FirstOrDefault(tpl =>
                {
                    var tplName = tpl.GetAttributeValue<string>("name") ?? "";
                    var lastSeg = ExtractLabelFromCommandName(tplName);
                    if (aliasSet.Count > 0 && aliasSet.Contains(lastSeg))
                        return true;
                    var resolvedLbl = ResolveOobTemplateDisplayLabel(tpl, tplName);
                    return string.Equals(resolvedLbl, trimmedLabel, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(SanitizeLabelForUniqueName(resolvedLbl), sanitizedInput, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(lastSeg, sanitizedInput, StringComparison.OrdinalIgnoreCase);
                });

                if (matchedTpl != null)
                {
                    var tplName = matchedTpl.GetAttributeValue<string>("name");
                    if (!string.IsNullOrWhiteSpace(tplName))
                    {
                        var canonical = ToOobTemplateName(tplName, entityLogical);
                        return (canonical, ResolveOobTemplateDisplayLabel(matchedTpl, canonical), matchedTpl, candidates);
                    }
                }
            }

            return (null, trimmedLabel, null, candidates);
        }

        private static string ResolveOobTemplateDisplayLabel(Entity template, string fallbackName)
        {
            var rawLabel = template?.GetAttributeValue<string>("buttonlabeltext");
            if (!string.IsNullOrWhiteSpace(rawLabel))
                return ResolveLabel(rawLabel.Trim(), fallbackName ?? "", null);
            return ExtractLabelFromCommandName(fallbackName);
        }

        private CallToolResult BuildCommandNotFoundError(
            string trimmedLabel,
            string entityLogical,
            int locationValue,
            List<(string Name, string Label)> oobCandidates)
        {
            var locationDisplay = LocationMap.TryGetValue(locationValue, out var locName) ? locName : locationValue.ToString();
            var locationKey = LocationFilterMap.FirstOrDefault(kvp => kvp.Value == locationValue).Key ?? locationDisplay;
            var message = $"Command '{trimmedLabel}' not found in '{locationDisplay}' for '{entityLogical}'.";

            var suggestions = RankOobSuggestions(trimmedLabel, oobCandidates, 5);
            if (suggestions.Count > 0)
            {
                var formatted = suggestions.Select(s =>
                    !string.IsNullOrWhiteSpace(s.Label) && !string.Equals(s.Label, ExtractLabelFromCommandName(s.Name), StringComparison.OrdinalIgnoreCase)
                        ? $"'{s.Name}' ({s.Label})"
                        : $"'{s.Name}'");
                return Error(message,
                    $"Closest OOB commands in {locationDisplay}: {string.Join(", ", formatted)}. " +
                    $"Pass an exact command name/label or call manage_commanding(resource='command', action='list', entity_name='{entityLogical}', location='{locationKey}') to inspect available commands.");
            }

            return Error(message,
                $"No matching custom or OOB command exists in {locationDisplay} for '{entityLogical}'. " +
                $"Call manage_commanding(resource='command', action='list', entity_name='{entityLogical}', location='{locationKey}') to inspect available commands.");
        }

        internal static List<(string Name, string Label)> RankOobSuggestions(
            string query,
            IEnumerable<(string Name, string Label)> candidates,
            int maxCount)
        {
            if (candidates == null || maxCount <= 0)
                return new List<(string, string)>();

            var queryTrim = (query ?? "").Trim();
            var queryTokens = queryTrim
                .Split(new[] { ' ', '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries)
                .ToArray();

            var deduped = new Dictionary<string, (string Name, string Label)>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in candidates)
            {
                if (string.IsNullOrWhiteSpace(c.Name))
                    continue;
                if (!deduped.ContainsKey(c.Name))
                    deduped[c.Name] = (c.Name, c.Label ?? "");
            }

            int Score((string Name, string Label) item)
            {
                var score = 0;
                var lastSeg = ExtractLabelFromCommandName(item.Name);
                if (!string.IsNullOrEmpty(queryTrim))
                {
                    if (item.Label.Contains(queryTrim, StringComparison.OrdinalIgnoreCase)
                        || lastSeg.Contains(queryTrim, StringComparison.OrdinalIgnoreCase))
                        score += 100;
                    foreach (var token in queryTokens)
                    {
                        if (token.Length < 2) continue;
                        if (item.Label.Contains(token, StringComparison.OrdinalIgnoreCase)
                            || item.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
                            score += 30;
                    }
                }
                if (IsPrimaryOobButtonId(item.Name))
                    score += 10;
                if (item.Name.Contains("ForBPF", StringComparison.OrdinalIgnoreCase))
                    score -= 5;
                return score;
            }

            return deduped.Values
                .OrderByDescending(Score)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Take(maxCount)
                .ToList();
        }

        private (string CanonicalOobName, string DisplayLabel, List<(string Name, string Label)> Candidates)
            TryResolveOobCommandFromRibbon(string labelOrName, string entityLogical, int locationValue)
        {
            // associated_grid (3) shares the SubGrid (2) ribbon surface
            var effectiveLocation = locationValue == 3 ? 2 : locationValue;
            var surfaceEntry = CommandSurfaceMap.Values.FirstOrDefault(v => v.LocationValue == effectiveLocation);
            if (surfaceEntry.GroupSuffix == null)
                return (null, null, null);

            try
            {
                var request = new RetrieveEntityRibbonRequest
                {
                    EntityName = entityLogical,
                    RibbonLocationFilter = surfaceEntry.Filter
                };
                if (_orgService.Execute(request) is not RetrieveEntityRibbonResponse response
                    || response.CompressedEntityXml is not { Length: > 0 })
                    return (null, null, null);

                var ribbonXml = UnzipRibbonXml(response.CompressedEntityXml);
                if (string.IsNullOrWhiteSpace(ribbonXml))
                    return (null, null, null);

                var locLabels = ribbonXml.Contains("$LocLabels:", StringComparison.OrdinalIgnoreCase)
                    ? LoadLocLabels(entityLogical)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                var buttons = ParseButtonsFromRibbonForSurface(
                    ribbonXml, entityLogical, surfaceEntry.GroupSuffix, locLabels, GetCommandSurfacePrefix(surfaceEntry.Filter));
                var oobButtons = buttons
                    .Where(b => b.IsOob || b.Id.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (oobButtons.Count == 0)
                    return (null, null, null);

                var candidateList = oobButtons
                    .Select(b => (NormalizeCommandName(b.Id, entityLogical), b.Label ?? ""))
                    .ToList();

                var normalizedTarget = NormalizeCommandName(labelOrName, entityLogical);
                var exactIdMatch = oobButtons.FirstOrDefault(b =>
                    string.Equals(NormalizeCommandName(b.Id, entityLogical), normalizedTarget, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(exactIdMatch.Id))
                    return (ToOobTemplateName(exactIdMatch.Id, entityLogical), exactIdMatch.Label, candidateList);

                var exactLabelMatches = oobButtons
                    .Where(b => string.Equals(b.Label?.Trim(), labelOrName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(b => b.Id.Contains("ForBPF", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(b => IsPrimaryOobButtonId(b.Id) ? 0 : 1)
                    .ThenBy(b => b.Sequence)
                    .ThenBy(b => b.Id.Length)
                    .ToList();
                if (exactLabelMatches.Count > 0)
                    return (ToOobTemplateName(exactLabelMatches[0].Id, entityLogical), exactLabelMatches[0].Label, candidateList);

                // Match known OOB aliases per location (e.g., sub_grid + "New" -> AddNewStandard)
                var aliasSuffixes = GetOobAliasSuffixes(labelOrName, locationValue);
                if (aliasSuffixes.Length > 0)
                {
                    foreach (var suffix in aliasSuffixes)
                    {
                        var aliasMatch = oobButtons
                            .Where(b => string.Equals(ExtractLabelFromCommandName(b.Id), suffix, StringComparison.OrdinalIgnoreCase))
                            .OrderBy(b => b.Id.Contains("ForBPF", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                            .ThenBy(b => b.Sequence)
                            .ThenBy(b => b.Id.Length)
                            .FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(aliasMatch.Id))
                            return (ToOobTemplateName(aliasMatch.Id, entityLogical), aliasMatch.Label, candidateList);
                    }
                }

                // Match normalized label or command suffix (e.g., "Add New" -> "AddNew")
                var sanitizedTarget = SanitizeLabelForUniqueName(labelOrName);
                var normalizedMatches = oobButtons
                    .Where(b => string.Equals(SanitizeLabelForUniqueName(b.Label), sanitizedTarget, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ExtractLabelFromCommandName(b.Id), sanitizedTarget, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(b => b.Id.Contains("ForBPF", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(b => IsPrimaryOobButtonId(b.Id) ? 0 : 1)
                    .ThenBy(b => b.Sequence)
                    .ThenBy(b => b.Id.Length)
                    .ToList();
                if (normalizedMatches.Count > 0)
                    return (ToOobTemplateName(normalizedMatches[0].Id, entityLogical), normalizedMatches[0].Label, candidateList);

                var prefix = labelOrName + " ";
                var prefixLabelMatches = oobButtons
                    .Where(b => !string.IsNullOrWhiteSpace(b.Label)
                        && b.Label.Trim().StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(b => IsPrimaryOobButtonId(b.Id) ? 0 : 1)
                    .ThenBy(b => b.Id.Contains("ForBPF", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(b => b.Sequence)
                    .ThenBy(b => b.Id.Length)
                    .ToList();
                if (prefixLabelMatches.Count > 0)
                    return (ToOobTemplateName(prefixLabelMatches[0].Id, entityLogical), prefixLabelMatches[0].Label, candidateList);

                return (null, null, candidateList);
            }
            catch (Exception ex) when (!IsAuthOrPermissionError(ex))
            {
                return (null, null, null);
            }
        }

        private List<Entity> ListGlobalOobTemplates(int locationValue)
        {
            var fetchXml = $@"<fetch>
  <entity name='appaction'>
    <attribute name='appactionid'/>
    <attribute name='name'/>
    <attribute name='buttonlabeltext'/>
    <attribute name='context'/>
    <attribute name='contextvalue'/>
    <attribute name='sequence'/>
    <attribute name='fonticon'/>
    <attribute name='onclickeventtype'/>
    <attribute name='onclickeventjavascriptfunctionname'/>
    <attribute name='onclickeventjavascriptwebresourceid'/>
    <attribute name='visibilitytype'/>
    <filter type='and'>
      <condition attribute='context' operator='eq' value='0'/>
      <condition attribute='location' operator='eq' value='{locationValue}'/>
      <condition attribute='statecode' operator='eq' value='0'/>
    </filter>
  </entity>
</fetch>";

            try
            {
                var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
                var oobPrefix = $"Mscrm.{LocationOobNamePrefix(locationValue)}.";
                return result.Entities
                    .Where(e =>
                    {
                        var ctx = e.GetAttributeValue<OptionSetValue>("context")?.Value;
                        var ctxVal = e.GetAttributeValue<string>("contextvalue");
                        var isGlobal = ctx == 0 || string.Equals(ctxVal, "{!EntityLogicalName}", StringComparison.OrdinalIgnoreCase);
                        var name = e.GetAttributeValue<string>("name") ?? "";
                        return isGlobal
                            && name.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase)
                            && name.Contains("{!EntityLogicalName}", StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderBy(e => (e.GetAttributeValue<string>("name") ?? "").StartsWith(oobPrefix, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(e => (e.GetAttributeValue<string>("name") ?? "").Contains("ForBPF", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(e => IsPrimaryOobButtonId(e.GetAttributeValue<string>("name")) ? 0 : 1)
                    .ToList();
            }
            catch (Exception ex) when (!IsAuthOrPermissionError(ex))
            {
                return new List<Entity>();
            }
        }

        private static bool IsPrimaryOobButtonId(string buttonId) =>
            !string.IsNullOrWhiteSpace(buttonId)
            && (buttonId.EndsWith(".NewRecord", StringComparison.OrdinalIgnoreCase)
                || buttonId.EndsWith(".AddNewStandard", StringComparison.OrdinalIgnoreCase));

        internal static string ToOobTemplateName(string commandName, string entityLogical)
        {
            if (string.IsNullOrWhiteSpace(commandName))
                return commandName;
            var trimmed = commandName.Trim();
            if (!string.IsNullOrWhiteSpace(entityLogical)
                && trimmed.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase))
            {
                var entitySegment = $".{entityLogical.Trim()}.";
                if (trimmed.Contains(entitySegment, StringComparison.OrdinalIgnoreCase))
                    trimmed = trimmed.Replace(entitySegment, ".{!EntityLogicalName}.", StringComparison.OrdinalIgnoreCase);
            }
            return trimmed;
        }

        private Entity FindOobTemplateByLabel(string label, int locationValue)
        {
            var fetchXml = $@"<fetch>
  <entity name='appaction'>
    <attribute name='appactionid'/>
    <attribute name='name'/>
    <attribute name='context'/>
    <attribute name='contextvalue'/>
    <attribute name='sequence'/>
    <attribute name='fonticon'/>
    <attribute name='onclickeventtype'/>
    <attribute name='onclickeventjavascriptfunctionname'/>
    <attribute name='onclickeventjavascriptwebresourceid'/>
    <attribute name='visibilitytype'/>
    <filter type='and'>
      <condition attribute='context' operator='eq' value='0'/>
      <condition attribute='location' operator='eq' value='{locationValue}'/>
      <condition attribute='buttonlabeltext' operator='eq' value='{EscapeXml(label)}'/>
      <condition attribute='statecode' operator='eq' value='0'/>
    </filter>
  </entity>
</fetch>";

            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            var oobPrefix = $"Mscrm.{LocationOobNamePrefix(locationValue)}.";
            var candidates = result.Entities
                .Where(e =>
                {
                    var ctx = e.GetAttributeValue<OptionSetValue>("context")?.Value;
                    var ctxVal = e.GetAttributeValue<string>("contextvalue");
                    var isGlobal = ctx == 0 || string.Equals(ctxVal, "{!EntityLogicalName}", StringComparison.OrdinalIgnoreCase);
                    var name = e.GetAttributeValue<string>("name") ?? "";
                    return isGlobal
                        && name.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase)
                        && name.Contains("{!EntityLogicalName}", StringComparison.OrdinalIgnoreCase);
                })
                .OrderBy(e => (e.GetAttributeValue<string>("name") ?? "").StartsWith(oobPrefix, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(e => (e.GetAttributeValue<string>("name") ?? "").Contains("ForBPF", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(e => IsPrimaryOobButtonId(e.GetAttributeValue<string>("name")) ? 0 : 1)
                .ThenBy(e => e.Contains("sequence") ? e["sequence"] switch
                {
                    decimal d => d,
                    int i => i,
                    double dbl => (decimal)dbl,
                    _ => decimal.MaxValue
                } : decimal.MaxValue)
                .ToList();

            return candidates.Count > 0 ? candidates[0] : null;
        }

        private Entity FindCommandByNameScoped(string canonicalCommandName, string entityName, int locationValue, string normalizedScope, Guid? appModuleId = null)
        {
            var concreteName = NormalizeCommandName(canonicalCommandName, entityName);
            var scopeConditions = normalizedScope == "table"
                ? $"      <condition attribute='context' operator='eq' value='1'/>\n      <condition attribute='contextvalue' operator='eq' value='{EscapeXml(entityName)}'/>\n      <condition attribute='appmoduleid' operator='null'/>"
                : appModuleId.HasValue
                    ? $"      <condition attribute='contextvalue' operator='eq' value='{EscapeXml(entityName)}'/>\n      <condition attribute='appmoduleid' operator='eq' value='{appModuleId.Value}'/>"
                    : $"      <condition attribute='contextvalue' operator='eq' value='{EscapeXml(entityName)}'/>";

            var nameCondition = string.Equals(canonicalCommandName, concreteName, StringComparison.OrdinalIgnoreCase)
                ? $"      <condition attribute='name' operator='eq' value='{EscapeXml(canonicalCommandName)}'/>"
                : $"      <filter type='or'>\n        <condition attribute='name' operator='eq' value='{EscapeXml(canonicalCommandName)}'/>\n        <condition attribute='name' operator='eq' value='{EscapeXml(concreteName)}'/>\n      </filter>";

            var fetchXml = $@"<fetch>
  <entity name='appaction'>
    <attribute name='appactionid'/>
    <attribute name='name'/>
    <attribute name='hidden'/>
    <attribute name='contextvalue'/>
    <attribute name='origin'/>
    <attribute name='appmoduleid'/>
    <filter type='and'>
{scopeConditions}
      <condition attribute='location' operator='eq' value='{locationValue}'/>
{nameCondition}
      <condition attribute='statecode' operator='eq' value='0'/>
    </filter>
  </entity>
</fetch>";

            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            return result.Entities.FirstOrDefault(e =>
            {
                var rowName = e.GetAttributeValue<string>("name");
                if (string.IsNullOrWhiteSpace(rowName))
                    return false;
                var normalizedRowName = NormalizeCommandName(rowName, entityName);
                return string.Equals(normalizedRowName, concreteName, StringComparison.OrdinalIgnoreCase);
            });
        }

        private Entity FindCommandByLabelScoped(string label, string entityName, int locationValue, string normalizedScope, Guid? appModuleId = null)
        {
            string scopeConditions;
            if (normalizedScope == "global")
            {
                scopeConditions = "      <condition attribute='context' operator='eq' value='0'/>\n      <condition attribute='appmoduleid' operator='null'/>";
            }
            else if (normalizedScope == "table")
            {
                scopeConditions = $"      <condition attribute='context' operator='eq' value='1'/>\n      <condition attribute='contextvalue' operator='eq' value='{EscapeXml(entityName)}'/>\n      <condition attribute='appmoduleid' operator='null'/>";
            }
            else if (appModuleId.HasValue)
            {
                scopeConditions = $"      <condition attribute='contextvalue' operator='eq' value='{EscapeXml(entityName)}'/>\n      <condition attribute='appmoduleid' operator='eq' value='{appModuleId.Value}'/>";
            }
            else
            {
                scopeConditions = $"      <condition attribute='contextvalue' operator='eq' value='{EscapeXml(entityName)}'/>";
            }

            var fetchXml = $@"<fetch top='1'>
  <entity name='appaction'>
    <attribute name='appactionid'/>
    <attribute name='name'/>
    <attribute name='hidden'/>
    <attribute name='contextvalue'/>
    <attribute name='origin'/>
    <filter type='and'>
{scopeConditions}
      <condition attribute='location' operator='eq' value='{locationValue}'/>
      <condition attribute='buttonlabeltext' operator='eq' value='{EscapeXml(label)}'/>
      <condition attribute='statecode' operator='eq' value='0'/>
    </filter>
  </entity>
</fetch>";

            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            return result.Entities.Count > 0 ? result.Entities[0] : null;
        }

        private static bool IsOobOverrideCommand(Entity command)
        {
            var origin = command.GetAttributeValue<OptionSetValue>("origin")?.Value;
            var name = command.GetAttributeValue<string>("name") ?? "";

            return origin == 2
                && name.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase)
                && name.Contains("{!EntityLogicalName}", StringComparison.OrdinalIgnoreCase);
        }

        private Entity FindOobTemplate(string buttonName, int locationValue)
        {
            var fetchXml = $@"<fetch top='1'>
  <entity name='appaction'>
    <attribute name='appactionid'/>
    <attribute name='name'/>
    <attribute name='buttonlabeltext'/>
    <attribute name='sequence'/>
    <attribute name='fonticon'/>
    <attribute name='onclickeventtype'/>
    <attribute name='onclickeventjavascriptfunctionname'/>
    <attribute name='onclickeventjavascriptwebresourceid'/>
    <attribute name='visibilitytype'/>
    <filter type='and'>
      <condition attribute='name' operator='eq' value='{EscapeXml(buttonName)}'/>
      <condition attribute='location' operator='eq' value='{locationValue}'/>
      <condition attribute='statecode' operator='eq' value='0'/>
    </filter>
  </entity>
</fetch>";

            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            return result.Entities.Count > 0 ? result.Entities[0] : null;
        }

        private bool IsClassicRibbonButton(string label, string entityName)
        {
            // Custom ribbon buttons are always in the devkit_ribbon solution.
            // If devkit_ribbon does not exist on the org, there are no devkit_ribbon classic buttons.
            var solutionZip = TryExportDevKitRibbonSolution();
            if (solutionZip == null || solutionZip.Length == 0) return false;

            var ribbonXml = ExtractRibbonDiffXmlForEntity(solutionZip, entityName);
            if (string.IsNullOrWhiteSpace(ribbonXml)) return false;

            var doc = XDocument.Parse(ribbonXml);
            // LocLabels: <LocLabel Id="..."><Titles><Title description="label text" languagecode="1033"/></Titles></LocLabel>
            return doc.Descendants("Title").Any(t =>
                string.Equals(t.Attribute("description")?.Value, label, StringComparison.OrdinalIgnoreCase));
        }

        private static string ExtractRibbonDiffXmlForEntity(byte[] zipBytes, string entityName)
        {
            using var ms = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
            var entry = archive.Entries.FirstOrDefault(e =>
                e.FullName.Equals("customizations.xml", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;

            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            var entityNode = doc.Descendants("Entity").FirstOrDefault(e =>
            {
                var nameEl = e.Element("Name");
                return nameEl != null && string.Equals(nameEl.Value, entityName, StringComparison.OrdinalIgnoreCase);
            });
            return entityNode?.Element("RibbonDiffXml")?.ToString();
        }

        private static string LocationOobNamePrefix(int locationValue) => locationValue switch
        {
            0 => "Form",
            1 => "HomepageGrid",
            2 => "SubGrid",
            3 => "SubGrid",  // Associated Grid uses same SubGrid prefix in OOB naming
            4 => "QuickForm",
            5 => "GlobalHeader",
            6 => "Dashboard",
            _ => "Form"
        };

        private string ResolveAppUniqueName(Guid appModuleId)
        {
            var meta = ResolveAppModuleMetadata(appModuleId);
            return meta.Entity?.GetAttributeValue<string>("uniquename") ?? appModuleId.ToString("N");
        }

        private (Entity Entity, bool IsDraftOnly) ResolveAppModuleMetadata(Guid appModuleId)
        {
            var columns = new ColumnSet("appmoduleid", "uniquename", "name");
            try
            {
                var published = _orgService.Retrieve("appmodule", appModuleId, columns);
                if (published != null)
                    return (published, false);
            }
            catch (Exception ex) when (IsAppModuleMissingFault(ex, appModuleId))
            {
                var draft = TryReadDraftAppModule(appModuleId, columns);
                if (draft != null)
                    return (draft, true);
                throw;
            }

            var fallbackDraft = TryReadDraftAppModule(appModuleId, columns);
            return fallbackDraft != null ? (fallbackDraft, true) : (null, false);
        }

        private Entity TryReadDraftAppModule(Guid appModuleId, ColumnSet columns = null)
        {
            columns ??= new ColumnSet("appmoduleid", "uniquename", "name");
            try
            {
                var response = _orgService.Execute(new RetrieveUnpublishedRequest
                {
                    Target = new EntityReference("appmodule", appModuleId),
                    ColumnSet = columns
                });
                if (response?.Results.TryGetValue("Entity", out var row) == true && row is Entity entity)
                    return entity;
            }
            catch
            {
                // Fall back to RetrieveUnpublishedMultipleRequest via DraftReader when RetrieveUnpublishedRequest is unavailable.
            }

            try
            {
                var query = new QueryExpression("appmodule")
                {
                    ColumnSet = columns,
                    TopCount = 1
                };
                query.Criteria.AddCondition("appmoduleid", ConditionOperator.Equal, appModuleId);
                return DraftReader.Read(_orgService, query).Entities.FirstOrDefault();
            }
            catch
            {
                return null;
            }
        }

        private static bool IsAppModuleMissingFault(Exception ex, Guid appModuleId)
        {
            const int ObjectDoesNotExist = unchecked((int)0x80040217);
            var fault = FindFaultException(ex);
            var code = fault?.Detail?.ErrorCode ?? 0;
            var msg = fault?.Detail?.Message ?? ex?.Message ?? "";
            var hasNotFoundCode = code == ObjectDoesNotExist
                || msg.Contains("0x80040217", StringComparison.OrdinalIgnoreCase);
            var hasNotFoundText = msg.Contains("does not exist", StringComparison.OrdinalIgnoreCase);

            if (!hasNotFoundCode && !hasNotFoundText)
                return false;

            return msg.Contains("appmodule", StringComparison.OrdinalIgnoreCase)
                || msg.Contains(appModuleId.ToString("D"), StringComparison.OrdinalIgnoreCase);
        }

        private static System.ServiceModel.FaultException<OrganizationServiceFault> FindFaultException(Exception ex)
        {
            var cur = ex;
            while (cur != null)
            {
                if (cur is System.ServiceModel.FaultException<OrganizationServiceFault> fault)
                    return fault;
                cur = cur.InnerException;
            }
            return null;
        }

        private CallToolResult BuildAppRequiresPublishError(string verb, Guid appModuleId, Entity draftApp, Exception ex)
        {
            var fault = FindFaultException(ex);
            var dvCode = fault?.Detail != null ? $"0x{fault.Detail.ErrorCode:X8}" : null;
            var dvMessage = fault?.Detail?.Message ?? ex.Message;
            var dvDetail = !string.IsNullOrWhiteSpace(dvCode) ? $"Dataverse {dvCode}: {dvMessage}" : dvMessage;
            var appLabel = draftApp?.GetAttributeValue<string>("name")
                ?? draftApp?.GetAttributeValue<string>("uniquename")
                ?? appModuleId.ToString("D");

            var errMsg = $"app_requires_publish: Model-driven app '{appLabel}' ({appModuleId:D}) is still in draft (unpublished) and must be published before app-scoped commands can be written. {dvDetail}";
            var hint = $"Publish app '{appModuleId:D}' first (for example via manage_ui(resource='app', action='publish', id='{appModuleId:D}')), then retry. The app's draft/publish state was preserved unchanged.";
            return Error(errMsg, hint, new ManageCommandResult
            {
                Action = verb,
                Status = "error",
                ErrorCode = "app_requires_publish",
                AppId = appModuleId.ToString("D"),
                DataverseErrorCode = dvCode,
                DataverseError = dvMessage,
                Message = errMsg
            });
        }

        private string ResolvePublisherPrefix(string entityLogicalName)
        {
            if (string.IsNullOrWhiteSpace(entityLogicalName))
                return "devkit";
            // Entity logical name starts with publisher prefix, e.g. "v4_mcp" → "v4"
            var idx = entityLogicalName.IndexOf('_');
            return idx > 0 ? entityLogicalName.Substring(0, idx) : entityLogicalName;
        }

        private (string LogicalName, string Error) ResolveEntityLogicalName(string entityName)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return (null, "entity_name is required.");

            var result = DisplayNameFirstResolver.ResolveEntity(_orgService, entityName.Trim(), "manage_commanding(resource='command')");
            return result.IsSuccess
                ? (result.Value.LogicalName, null)
                : (null, $"entity_name '{entityName.Trim()}': {result.Error}");
        }

        private Guid? ResolveEntityId(string entityLogicalName)
        {
            var fetchXml = $@"<fetch top='1'>
  <entity name='entity'>
    <attribute name='entityid'/>
    <filter>
      <condition attribute='logicalname' operator='eq' value='{EscapeXml(entityLogicalName)}'/>
    </filter>
  </entity>
</fetch>";
            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            return result.Entities.Count > 0 ? result.Entities[0].Id : (Guid?)null;
        }

        private string ResolveEntitySchemaName(string entityLogicalName)
        {
            var request = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest
            {
                LogicalName = entityLogicalName,
                EntityFilters = Microsoft.Xrm.Sdk.Metadata.EntityFilters.Entity
            };
            var response = (Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse)_orgService.Execute(request);
            return response?.EntityMetadata?.SchemaName ?? entityLogicalName;
        }
    }
}
