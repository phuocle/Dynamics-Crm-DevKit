using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public partial class ManageCommandTool
    {
        private const string ClassicRulesRelationship = "appaction_appactionrule_classicrules";

        private static readonly string[] CommandBackupColumns =
        {
            "appactionid", "name", "uniquename", "buttonlabeltext", "location", "type", "sequence", "buttonsequencepriority",
            "ismanaged", "context", "contextvalue", "contextentity", "parentappactionid", "appmoduleid",
            "hidden", "isdisabled", "origin", "fonticon", "iconwebresourceid",
            "buttontooltiptitle", "buttontooltipdescription",
            "onclickeventtype",
            "onclickeventjavascriptwebresourceid", "onclickeventjavascriptfunctionname", "onclickeventjavascriptparameters",
            "onclickeventformulacomponentlibrary", "onclickeventformulacomponentlibraryid",
            "onclickeventformulacomponentname", "onclickeventformulafunctionname",
            "visibilitytype",
            "visibilityformulacomponentlibrary", "visibilityformulacomponentlibraryid",
            "visibilityformulacomponentname", "visibilityformulafunctionname"
        };

        private static readonly string[] RuleBackupColumns =
        {
            "appactionruleid", "name", "uniquename", "type", "definition", "contextvalue", "ismanaged"
        };

        private async Task<CallToolResult> HandleDeleteAsync(string commandId, string entityName, string location, string appId, string appName, string label, string uniqueName, string scope, CancellationToken cancellationToken)
        {
            Entity command;
            if (!string.IsNullOrWhiteSpace(commandId))
            {
                if (!Guid.TryParse(commandId.Trim(), out var id) || id == Guid.Empty)
                    return Error($"'{commandId.Trim()}' is not a valid command_id GUID.");

                if (_options.DryRun && _orgService == null)
                    return PreviewCommandDeletion(id.ToString(), id.ToString());

                command = RetrieveAppActionOrNull(id, CommandBackupColumns);
            }
            else
            {
                var (match, result) = FindCommandToDelete(entityName, location, appId, appName, label, uniqueName, scope);
                if (result != null)
                    return result;
                command = match;
            }

            if (command == null)
                return Error("No matching appaction found for action='delete'.",
                    "Check the scope or use manage_commanding(resource='command', action='list', include_children=true) to find command IDs.");

            cancellationToken.ThrowIfCancellationRequested();
            var commands = new List<Entity>();
            var commandIds = new HashSet<Guid>();
            var treeError = CollectCommandDeletionTree(command, commands, commandIds);
            if (treeError != null)
                return treeError;

            var rules = new Dictionary<Guid, Entity>();
            foreach (var item in commands)
            {
                var ruleQuery = new QueryExpression("appactionrule") { ColumnSet = new ColumnSet(RuleBackupColumns) };
                ruleQuery.AddLink(ClassicRulesRelationship, "appactionruleid", "appactionruleid")
                    .LinkCriteria.AddCondition("appactionid", ConditionOperator.Equal, item.Id);
                foreach (var rule in ReadCommandDependencies(ruleQuery, "appactionruleid"))
                    rules.TryAdd(rule.Id, rule);
            }

            var exclusiveRules = new List<Entity>();
            var transaction = new ExecuteTransactionRequest { Requests = new OrganizationRequestCollection() };
            foreach (var rule in rules.Values)
            {
                // Classic rules are many-to-many. Deleting a shared row would also remove it from unrelated commands.
                var owners = new QueryExpression("appaction") { ColumnSet = new ColumnSet("appactionid") };
                owners.AddLink(ClassicRulesRelationship, "appactionid", "appactionid")
                    .LinkCriteria.AddCondition("appactionruleid", ConditionOperator.Equal, rule.Id);
                if (ReadCommandDependencies(owners, "appactionid").Any(owner => !commandIds.Contains(owner.Id)))
                    continue;

                if (rule.GetAttributeValue<bool>("ismanaged"))
                    return Error($"Cannot delete appaction '{command.Id}' because dependent appactionrule '{rule.Id}' is managed (ismanaged=true).");

                exclusiveRules.Add(rule);
                transaction.Requests.Add(new DeleteRequest { Target = rule.ToEntityReference() });
            }

            var ruleCount = transaction.Requests.Count;
            foreach (var item in commands)
                transaction.Requests.Add(new DeleteRequest { Target = item.ToEntityReference() });

            var commandDisplay = command.GetAttributeValue<string>("buttonlabeltext") ?? command.GetAttributeValue<string>("name") ?? command.Id.ToString("D");
            if (_options.DryRun)
                return DryRun(
                    $"Would back up and delete appaction '{commandDisplay}' ({command.Id:D}) with {commands.Count - 1} child appaction(s) and {ruleCount} exclusive rule(s), then publish its context table if present.",
                    new ManageCommandResult
                    {
                        Action = "delete",
                        Status = "not_executed",
                        CommandId = command.Id.ToString(),
                        Message = "The appaction command was not deleted."
                    });

            var envName = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.BypassElicitation,
                $"Delete command \"{commandDisplay}\" ({commands.Count - 1} child item(s), {ruleCount} rule(s)) in {envName}?\n" +
                "Backup saved automatically.",
                "confirmDeleteCommand",
                "Yes, delete command",
                $"Deleting command '{commandDisplay}' ({command.Id:D})",
                cancelledResult: new ManageCommandResult { Action = "delete", Status = "not_confirmed", CommandId = command.Id.ToString(), Message = "Deletion was not confirmed." },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 20, $"Backing up command '{commandDisplay}' ({commands.Count} action(s), {ruleCount} rule(s))...", cancellationToken).ConfigureAwait(false);
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                WorkspaceFolder,
                EnvironmentLabel,
                McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost),
                tool: "manage_commanding",
                resource: "command",
                action: "delete",
                objectId: command.Id,
                objectName: commandDisplay,
                undoSupported: true,
                suffixWithExt: "delete.command.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    rootCommandId = command.Id,
                    commands = commands.Select(SerializeCommandForBackup).ToArray(),
                    exclusiveRules = exclusiveRules.Select(SerializeRuleForBackup).ToArray()
                });

            await McpDeletePipeline.ReportStageAsync(reporter, 50, $"Deleting command '{commandDisplay}'...", cancellationToken).ConfigureAwait(false);
            var publishEntity = GetCommandDeletePublishEntity(command);
            using (reporter.StartHeartbeat($"Deleting command '{commandDisplay}'", 55, 100))
            {
                if (transaction.Requests.Count == 1)
                    DataverseMutationExecutor.Delete(_context, _orgService, command.LogicalName, command.Id);
                else
                    DataverseMutationExecutor.Execute(_context, _orgService, transaction);
            }

            var message = $"Deleted appaction '{command.Id}' with {commands.Count - 1} child appaction(s) and {ruleCount} appactionrule(s). Backup saved to '{backupPath}'.";
            if (publishEntity != null)
            {
                await McpDeletePipeline.ReportStageAsync(reporter, 80, $"Publishing table '{publishEntity}'...", cancellationToken).ConfigureAwait(false);
                message += PublishHelper.PublishEntity(_context, _orgService, publishEntity)
                    ? $" Table '{publishEntity}' published."
                    : $" Publishing table '{publishEntity}' failed. Use manage_admin(resource='publish') to retry the publish.";
            }
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted command '{commandDisplay}'.", cancellationToken).ConfigureAwait(false);

            return Success(message, new ManageCommandResult
            {
                Action = "delete",
                Status = "success",
                CommandId = command.Id.ToString(),
                Message = message,
                BackupPath = backupPath
            });
        }

        private CallToolResult HandleUndo(string backupPathInput)
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                WorkspaceFolder,
                expectedResource: "command",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".command.json");
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var commandElements = new List<System.Text.Json.JsonElement>();
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "commands", out var cmdsEl) &&
                cmdsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var c in cmdsEl.EnumerateArray())
                    commandElements.Add(c);
            }
            else if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "item", out var itemEl) &&
                     itemEl.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                commandElements.Add(itemEl);
            }

            if (commandElements.Count == 0)
                return Error($"Command backup '{loaded.ResolvedPath}' contains no commands to restore.");

            var ruleElements = new List<System.Text.Json.JsonElement>();
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "exclusiveRules", out var rulesEl) &&
                rulesEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var r in rulesEl.EnumerateArray())
                    ruleElements.Add(r);
            }

            // Order parents before children (delete stores children before root)
            var orderedCommands = OrderCommandsParentFirst(commandElements);
            var rootEl = orderedCommands[0];
            var rootId = McpUndoPipeline.GetGuid(rootEl, "id") ?? Guid.Empty;
            var rootLabel = McpUndoPipeline.GetString(rootEl, "buttonLabelText", "name") ?? rootId.ToString("D");

            if (_options.DryRun || _context.MutationsBlocked)
                return DryRun(
                    $"Would UNDO delete (re-create) {orderedCommands.Count} appaction(s) starting with '{rootLabel}' ({rootId:D}) and {ruleElements.Count} exclusive rule(s) from '{loaded.ResolvedPath}'.",
                    new ManageCommandResult
                    {
                        Action = "undo",
                        Status = "not_executed",
                        CommandId = rootId.ToString(),
                        BackupPath = loaded.ResolvedPath,
                        Message = $"Would re-create {orderedCommands.Count} appaction(s) and {ruleElements.Count} rule(s)."
                    });

            var idMap = new Dictionary<Guid, Guid>();
            string publishEntity = null;
            Guid? effectiveRootId = null;

            foreach (var cmdEl in orderedCommands)
            {
                var origId = McpUndoPipeline.GetGuid(cmdEl, "id") ?? Guid.Empty;
                var entity = BuildAppActionFromBackup(cmdEl, idMap);
                var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                    _context, _orgService, entity, origId, out _, out _);
                if (origId != Guid.Empty) idMap[origId] = createdId;
                effectiveRootId ??= createdId;
                if (publishEntity == null)
                {
                    var ctxVal = McpUndoPipeline.GetString(cmdEl, "contextValue");
                    if (!string.IsNullOrWhiteSpace(ctxVal))
                        publishEntity = ctxVal;
                }
            }

            var restoredRules = 0;
            if (ruleElements.Count > 0 && effectiveRootId.HasValue)
            {
                var createdRuleRefs = new EntityReferenceCollection();
                foreach (var ruleEl in ruleElements)
                {
                    var origRuleId = McpUndoPipeline.GetGuid(ruleEl, "id") ?? Guid.Empty;
                    var ruleEntity = new Entity("appactionrule");
                    var rName = McpUndoPipeline.GetString(ruleEl, "name");
                    var rUnique = McpUndoPipeline.GetString(ruleEl, "uniqueName");
                    var rType = McpUndoPipeline.GetInt(ruleEl, "type");
                    var rDefinition = McpUndoPipeline.GetString(ruleEl, "definition", "rule");
                    var rContextValue = McpUndoPipeline.GetString(ruleEl, "contextValue");
                    if (!string.IsNullOrWhiteSpace(rName)) ruleEntity["name"] = rName;
                    if (!string.IsNullOrWhiteSpace(rUnique)) ruleEntity["uniquename"] = rUnique;
                    if (rType.HasValue) ruleEntity["type"] = new OptionSetValue(rType.Value);
                    if (!string.IsNullOrWhiteSpace(rDefinition)) ruleEntity["definition"] = rDefinition;
                    if (!string.IsNullOrWhiteSpace(rContextValue)) ruleEntity["contextvalue"] = rContextValue;

                    var createdRuleId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                        _context, _orgService, ruleEntity, origRuleId, out _, out _);
                    createdRuleRefs.Add(new EntityReference("appactionrule", createdRuleId));
                    restoredRules++;
                }
                if (createdRuleRefs.Count > 0)
                {
                    try
                    {
                        DataverseMutationExecutor.Associate(_context, _orgService, "appaction", effectiveRootId.Value,
                            new Relationship(ClassicRulesRelationship), createdRuleRefs);
                    }
                    catch { /* best-effort rule association */ }
                }
            }

            var msg = $"Undid command deletion — re-created {orderedCommands.Count} appaction(s) (root '{rootLabel}', {effectiveRootId:D}) and {restoredRules} exclusive rule(s) from '{loaded.ResolvedPath}'.";
            if (!string.IsNullOrWhiteSpace(publishEntity))
            {
                msg += PublishHelper.PublishEntity(_context, _orgService, publishEntity)
                    ? $" Table '{publishEntity}' published."
                    : $" Publishing table '{publishEntity}' failed.";
            }

            return Success(msg, new ManageCommandResult
            {
                Action = "undo",
                Status = "undone",
                CommandId = effectiveRootId?.ToString(),
                BackupPath = loaded.ResolvedPath,
                Message = msg
            });
        }

        private static List<System.Text.Json.JsonElement> OrderCommandsParentFirst(List<System.Text.Json.JsonElement> items)
        {
            var idSet = items
                .Select(c => McpUndoPipeline.GetGuid(c, "id") ?? Guid.Empty)
                .Where(g => g != Guid.Empty)
                .ToHashSet();

            var ordered = new List<System.Text.Json.JsonElement>(items.Count);
            var placed = new HashSet<Guid>();
            var remaining = new List<System.Text.Json.JsonElement>(items);

            while (remaining.Count > 0)
            {
                var progress = false;
                for (var i = remaining.Count - 1; i >= 0; i--)
                {
                    var el = remaining[i];
                    var parentId = McpUndoPipeline.GetGuid(el, "parentAppActionId") ?? Guid.Empty;
                    if (parentId == Guid.Empty || !idSet.Contains(parentId) || placed.Contains(parentId))
                    {
                        ordered.Add(el);
                        var id = McpUndoPipeline.GetGuid(el, "id") ?? Guid.Empty;
                        if (id != Guid.Empty) placed.Add(id);
                        remaining.RemoveAt(i);
                        progress = true;
                    }
                }
                if (!progress)
                {
                    ordered.AddRange(remaining);
                    break;
                }
            }
            return ordered;
        }

        private static Entity BuildAppActionFromBackup(System.Text.Json.JsonElement cmdEl, Dictionary<Guid, Guid> idMap)
        {
            var entity = new Entity("appaction");
            var name = McpUndoPipeline.GetString(cmdEl, "name");
            var uniqueName = McpUndoPipeline.GetString(cmdEl, "uniqueName");
            var label = McpUndoPipeline.GetString(cmdEl, "buttonLabelText");
            var location = McpUndoPipeline.GetInt(cmdEl, "location");
            var type = McpUndoPipeline.GetInt(cmdEl, "type");
            var context = McpUndoPipeline.GetInt(cmdEl, "context");
            var contextValue = McpUndoPipeline.GetString(cmdEl, "contextValue");
            var contextEntityId = McpUndoPipeline.GetGuid(cmdEl, "contextEntityId");
            var parentId = McpUndoPipeline.GetGuid(cmdEl, "parentAppActionId");
            var appModuleId = McpUndoPipeline.GetGuid(cmdEl, "appModuleId");
            var hidden = McpUndoPipeline.GetBool(cmdEl, "hidden");
            var isDisabled = McpUndoPipeline.GetBool(cmdEl, "isDisabled");
            var origin = McpUndoPipeline.GetInt(cmdEl, "origin");
            var fontIcon = McpUndoPipeline.GetString(cmdEl, "fontIcon");
            var iconWrId = McpUndoPipeline.GetGuid(cmdEl, "iconWebResourceId");
            var tooltipTitle = McpUndoPipeline.GetString(cmdEl, "buttonTooltipTitle");
            var tooltipDescription = McpUndoPipeline.GetString(cmdEl, "buttonTooltipDescription");
            var onclickType = McpUndoPipeline.GetInt(cmdEl, "onclickEventType");
            var jsWrId = McpUndoPipeline.GetGuid(cmdEl, "onclickJavaScriptWebResourceId");
            var jsFn = McpUndoPipeline.GetString(cmdEl, "onclickJavaScriptFunction");
            var jsParams = McpUndoPipeline.GetString(cmdEl, "onclickJavaScriptParameters");
            var formulaCompLib = McpUndoPipeline.GetString(cmdEl, "onclickFormulaComponentLibrary");
            var formulaCompLibId = McpUndoPipeline.GetGuid(cmdEl, "onclickFormulaComponentLibraryId");
            var formulaCompLibLogical = McpUndoPipeline.GetString(cmdEl, "onclickFormulaComponentLibraryLogicalName") ?? "canvasapp";
            var formulaCompName = McpUndoPipeline.GetString(cmdEl, "onclickFormulaComponentName");
            var formulaFnName = McpUndoPipeline.GetString(cmdEl, "onclickFormulaFunctionName");
            var visType = McpUndoPipeline.GetInt(cmdEl, "visibilityType");
            var visCompLib = McpUndoPipeline.GetString(cmdEl, "visibilityFormulaComponentLibrary");
            var visCompLibId = McpUndoPipeline.GetGuid(cmdEl, "visibilityFormulaComponentLibraryId");
            var visCompLibLogical = McpUndoPipeline.GetString(cmdEl, "visibilityFormulaComponentLibraryLogicalName") ?? "canvasapp";
            var visCompName = McpUndoPipeline.GetString(cmdEl, "visibilityFormulaComponentName");
            var visFnName = McpUndoPipeline.GetString(cmdEl, "visibilityFormulaFunctionName");

            if (!string.IsNullOrWhiteSpace(name)) entity["name"] = name;
            if (!string.IsNullOrWhiteSpace(uniqueName)) entity["uniquename"] = uniqueName;
            if (!string.IsNullOrWhiteSpace(label)) entity["buttonlabeltext"] = label;
            if (location.HasValue) entity["location"] = new OptionSetValue(location.Value);
            if (type.HasValue) entity["type"] = new OptionSetValue(type.Value);
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(cmdEl, "sequence", out var seqEl) && seqEl.ValueKind == System.Text.Json.JsonValueKind.Number)
            {
                if (seqEl.TryGetDecimal(out var decSeq)) entity["sequence"] = decSeq;
            }
            var buttonSeqPriority = McpUndoPipeline.GetInt(cmdEl, "buttonSequencePriority");
            if (buttonSeqPriority.HasValue) entity["buttonsequencepriority"] = buttonSeqPriority.Value;
            if (context.HasValue) entity["context"] = new OptionSetValue(context.Value);
            if (!string.IsNullOrWhiteSpace(contextValue)) entity["contextvalue"] = contextValue;
            if (contextEntityId.HasValue && contextEntityId.Value != Guid.Empty)
                entity["contextentity"] = new EntityReference("entity", contextEntityId.Value);
            if (parentId.HasValue && parentId.Value != Guid.Empty)
            {
                var mappedParent = idMap.TryGetValue(parentId.Value, out var mp) ? mp : parentId.Value;
                entity["parentappactionid"] = new EntityReference("appaction", mappedParent);
            }
            if (appModuleId.HasValue && appModuleId.Value != Guid.Empty)
                entity["appmoduleid"] = new EntityReference("appmodule", appModuleId.Value);
            if (hidden.HasValue) entity["hidden"] = hidden.Value;
            if (isDisabled.HasValue) entity["isdisabled"] = isDisabled.Value;
            if (origin.HasValue) entity["origin"] = new OptionSetValue(origin.Value);
            if (!string.IsNullOrWhiteSpace(fontIcon)) entity["fonticon"] = fontIcon;
            if (iconWrId.HasValue && iconWrId.Value != Guid.Empty)
                entity["iconwebresourceid"] = new EntityReference("webresource", iconWrId.Value);
            if (!string.IsNullOrWhiteSpace(tooltipTitle)) entity["buttontooltiptitle"] = tooltipTitle;
            if (!string.IsNullOrWhiteSpace(tooltipDescription)) entity["buttontooltipdescription"] = tooltipDescription;
            if (onclickType.HasValue) entity["onclickeventtype"] = new OptionSetValue(onclickType.Value);
            if (jsWrId.HasValue && jsWrId.Value != Guid.Empty)
                entity["onclickeventjavascriptwebresourceid"] = new EntityReference("webresource", jsWrId.Value);
            if (!string.IsNullOrWhiteSpace(jsFn)) entity["onclickeventjavascriptfunctionname"] = jsFn;
            if (!string.IsNullOrWhiteSpace(jsParams)) entity["onclickeventjavascriptparameters"] = jsParams;
            if (!string.IsNullOrWhiteSpace(formulaCompLib)) entity["onclickeventformulacomponentlibrary"] = formulaCompLib;
            if (formulaCompLibId.HasValue && formulaCompLibId.Value != Guid.Empty)
                entity["onclickeventformulacomponentlibraryid"] = new EntityReference(formulaCompLibLogical, formulaCompLibId.Value);
            if (!string.IsNullOrWhiteSpace(formulaCompName)) entity["onclickeventformulacomponentname"] = formulaCompName;
            if (!string.IsNullOrWhiteSpace(formulaFnName)) entity["onclickeventformulafunctionname"] = formulaFnName;
            if (visType.HasValue) entity["visibilitytype"] = new OptionSetValue(visType.Value);
            if (!string.IsNullOrWhiteSpace(visCompLib)) entity["visibilityformulacomponentlibrary"] = visCompLib;
            if (visCompLibId.HasValue && visCompLibId.Value != Guid.Empty)
                entity["visibilityformulacomponentlibraryid"] = new EntityReference(visCompLibLogical, visCompLibId.Value);
            if (!string.IsNullOrWhiteSpace(visCompName)) entity["visibilityformulacomponentname"] = visCompName;
            if (!string.IsNullOrWhiteSpace(visFnName)) entity["visibilityformulafunctionname"] = visFnName;
            return entity;
        }

        private static object SerializeCommandForBackup(Entity item)
        {
            var jsWrRef = item.GetAttributeValue<EntityReference>("onclickeventjavascriptwebresourceid");
            var onclickLibRef = item.GetAttributeValue<EntityReference>("onclickeventformulacomponentlibraryid");
            var visLibRef = item.GetAttributeValue<EntityReference>("visibilityformulacomponentlibraryid");
            var iconWrRef = item.GetAttributeValue<EntityReference>("iconwebresourceid");
            return new
            {
                id = item.Id,
                name = item.GetAttributeValue<string>("name"),
                uniqueName = item.GetAttributeValue<string>("uniquename"),
                buttonLabelText = item.GetAttributeValue<string>("buttonlabeltext"),
                location = item.GetAttributeValue<OptionSetValue>("location")?.Value,
                type = item.GetAttributeValue<OptionSetValue>("type")?.Value,
                sequence = item.Contains("sequence") ? item["sequence"] : null,
                buttonSequencePriority = item.Contains("buttonsequencepriority") ? item["buttonsequencepriority"] : null,
                context = item.GetAttributeValue<OptionSetValue>("context")?.Value,
                contextValue = item.GetAttributeValue<string>("contextvalue"),
                contextEntityId = item.GetAttributeValue<EntityReference>("contextentity")?.Id,
                parentAppActionId = item.GetAttributeValue<EntityReference>("parentappactionid")?.Id,
                appModuleId = item.GetAttributeValue<EntityReference>("appmoduleid")?.Id,
                hidden = item.GetAttributeValue<bool?>("hidden"),
                isDisabled = item.GetAttributeValue<bool?>("isdisabled"),
                origin = item.GetAttributeValue<OptionSetValue>("origin")?.Value,
                fontIcon = item.GetAttributeValue<string>("fonticon"),
                iconWebResourceId = iconWrRef?.Id,
                iconWebResourceName = iconWrRef?.Name,
                buttonTooltipTitle = item.GetAttributeValue<string>("buttontooltiptitle"),
                buttonTooltipDescription = item.GetAttributeValue<string>("buttontooltipdescription"),
                onclickEventType = item.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value,
                onclickJavaScriptWebResourceId = jsWrRef?.Id,
                onclickJavaScriptWebResourceName = jsWrRef?.Name,
                onclickJavaScriptFunction = item.GetAttributeValue<string>("onclickeventjavascriptfunctionname"),
                onclickJavaScriptParameters = item.GetAttributeValue<string>("onclickeventjavascriptparameters"),
                onclickFormulaComponentLibrary = item.GetAttributeValue<string>("onclickeventformulacomponentlibrary"),
                onclickFormulaComponentLibraryId = onclickLibRef?.Id,
                onclickFormulaComponentLibraryLogicalName = onclickLibRef?.LogicalName,
                onclickFormulaComponentLibraryName = onclickLibRef?.Name,
                onclickFormulaComponentName = item.GetAttributeValue<string>("onclickeventformulacomponentname"),
                onclickFormulaFunctionName = item.GetAttributeValue<string>("onclickeventformulafunctionname"),
                visibilityType = item.GetAttributeValue<OptionSetValue>("visibilitytype")?.Value,
                visibilityFormulaComponentLibrary = item.GetAttributeValue<string>("visibilityformulacomponentlibrary"),
                visibilityFormulaComponentLibraryId = visLibRef?.Id,
                visibilityFormulaComponentLibraryLogicalName = visLibRef?.LogicalName,
                visibilityFormulaComponentLibraryName = visLibRef?.Name,
                visibilityFormulaComponentName = item.GetAttributeValue<string>("visibilityformulacomponentname"),
                visibilityFormulaFunctionName = item.GetAttributeValue<string>("visibilityformulafunctionname")
            };
        }

        private static object SerializeRuleForBackup(Entity r) => new
        {
            id = r.Id,
            name = r.GetAttributeValue<string>("name"),
            uniqueName = r.GetAttributeValue<string>("uniquename"),
            type = r.GetAttributeValue<OptionSetValue>("type")?.Value,
            definition = r.GetAttributeValue<string>("definition"),
            contextValue = r.GetAttributeValue<string>("contextvalue")
        };

        private (Entity Match, CallToolResult Result) FindCommandToDelete(string entityName, string location, string appId, string appName, string label, string uniqueName, string scope)
        {
            var hasLabel = !string.IsNullOrWhiteSpace(label);
            var hasUniqueName = !string.IsNullOrWhiteSpace(uniqueName);
            if (hasLabel == hasUniqueName)
                return (null, Error("For action='delete', pass command_id or exactly one of label and uniquename."));

            if (!LocationFilterMap.TryGetValue(location?.Trim() ?? "", out var locationValue))
                return (null, Error("A valid location is required for action='delete' without command_id.",
                    "Valid values: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'."));

            var hasApp = !string.IsNullOrWhiteSpace(appId) || !string.IsNullOrWhiteSpace(appName);
            var hasEntity = !string.IsNullOrWhiteSpace(entityName);
            var targetScope = string.IsNullOrWhiteSpace(scope) ? (hasApp ? "app" : hasEntity ? "table" : "global") : scope.Trim().ToLowerInvariant();
            if (!ValidScopes.Contains(targetScope))
                return (null, Error($"Invalid scope '{targetScope}'.", "Valid values: 'app', 'table', 'global'."));
            if (targetScope == "app" && !hasApp)
                return (null, Error("app_id or app_name is required for action='delete' with scope='app'."));
            if (targetScope != "app" && hasApp)
                return (null, Error($"Omit app_id and app_name for action='delete' with scope='{targetScope}'."));
            if (targetScope == "table" && !hasEntity)
                return (null, Error("entity_name is required for action='delete' with scope='table'."));
            if (targetScope == "global" && hasEntity)
                return (null, Error("Omit entity_name for action='delete' with scope='global'. Use scope='table' for a command on a specific table across apps."));
            if (!string.IsNullOrWhiteSpace(appId) && (!Guid.TryParse(appId.Trim(), out var parsedAppId) || parsedAppId == Guid.Empty))
                return (null, Error($"'{appId.Trim()}' is not a valid app_id GUID."));

            var key = hasLabel ? "buttonlabeltext" : "uniquename";
            var value = (hasLabel ? label : uniqueName).Trim();
            if (_options.DryRun && _orgService == null)
                return (null, PreviewCommandDeletion($"{targetScope} command matching {key}='{value}' at {location.Trim()}", null));

            var query = new QueryExpression("appaction")
            {
                ColumnSet = new ColumnSet(CommandBackupColumns),
                TopCount = 2
            };
            query.Criteria.AddCondition(key, ConditionOperator.Equal, value);
            query.Criteria.AddCondition("location", ConditionOperator.Equal, locationValue);
            if (hasApp)
            {
                var resolvedAppId = ResolveAppId(appId, appName, out var appError);
                if (!resolvedAppId.HasValue)
                    return (null, Error(appError.Split("\r\n")[0], "Use manage_ui(resource='app', action='list') to find the app."));
                query.Criteria.AddCondition("appmoduleid", ConditionOperator.Equal, resolvedAppId.Value);
            }
            else
                query.Criteria.AddCondition("appmoduleid", ConditionOperator.Null);

            if (hasEntity)
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(_orgService, entityName.Trim(), "manage_commanding(resource='command')");
                if (!resolved.IsSuccess)
                    return (null, Error(resolved.Error.Split("\r\n")[0], "Use inspect_metadata(resource='tables') to list available tables."));

                var table = query.Criteria.AddFilter(LogicalOperator.Or);
                table.AddCondition("contextvalue", ConditionOperator.Equal, resolved.Value.LogicalName);
                if (resolved.Value.MetadataId is Guid tableId)
                    table.AddCondition("contextentity", ConditionOperator.Equal, tableId);
            }
            else
            {
                query.Criteria.AddCondition("contextentity", ConditionOperator.Null);
                query.Criteria.AddCondition("contextvalue", ConditionOperator.Null);
            }

            var matches = _orgService.RetrieveMultiple(query).Entities;
            if (matches.Count > 1)
                return (null, Error($"Multiple appactions match {key}='{value}' in scope '{targetScope}'.",
                    "Pass command_id to disambiguate. Matching IDs include: " + string.Join(", ", matches.Select(match => match.Id))));

            return (matches.FirstOrDefault(), null);
        }

        private CallToolResult CollectCommandDeletionTree(Entity command, List<Entity> commands, HashSet<Guid> commandIds)
        {
            if (!commandIds.Add(command.Id))
                return Error($"Cannot delete appaction '{command.Id}' because its child hierarchy has a cycle.");
            if (command.GetAttributeValue<bool>("ismanaged"))
                return Error($"Cannot delete appaction '{command.Id}' because it is managed (ismanaged=true).");

            var query = new QueryExpression("appaction") { ColumnSet = new ColumnSet(CommandBackupColumns) };
            query.Criteria.AddCondition("parentappactionid", ConditionOperator.Equal, command.Id);
            foreach (var child in ReadCommandDependencies(query, "appactionid"))
            {
                var error = CollectCommandDeletionTree(child, commands, commandIds);
                if (error != null)
                    return error;
            }

            commands.Add(command);
            return null;
        }

        private IEnumerable<Entity> ReadCommandDependencies(QueryExpression query, string idColumn)
        {
            query.AddOrder(idColumn, OrderType.Ascending);
            query.PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 };
            while (true)
            {
                var page = _orgService.RetrieveMultiple(query);
                foreach (var row in page.Entities)
                    yield return row;
                if (!page.MoreRecords)
                    yield break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }

        private string GetCommandDeletePublishEntity(Entity command)
        {
            var contextEntity = command.GetAttributeValue<EntityReference>("contextentity");
            if (contextEntity == null)
                return null;

            var logicalName = NullIfEmpty(command.GetAttributeValue<string>("contextvalue"));
            if (logicalName != null)
                return logicalName;

            var response = (RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(_orgService, new RetrieveEntityRequest
            {
                MetadataId = contextEntity.Id,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            return NullIfEmpty(response.EntityMetadata?.LogicalName)
                ?? throw new InvalidOperationException($"Could not resolve the table to publish for appaction '{command.Id}'.");
        }

        private CallToolResult PreviewCommandDeletion(string target, string commandId) =>
            DryRun($"Would delete {target} and its child appactions and exclusive rules, then publish its context table if present.",
                new ManageCommandResult
                {
                    Action = "delete",
                    Status = "not_executed",
                    CommandId = commandId,
                    Message = "The appaction command was not deleted."
                });
    }
}
