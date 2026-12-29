using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk;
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
        // ── L345.2: Independent Group CRUD (appaction type=3) ───────────────────

        private CallToolResult HandleCreateGroup(
            string entityName,
            string location,
            string appId,
            string appName,
            string label,
            int sequence,
            int buttonSequencePriority,
            string parentAppActionId,
            bool hidden,
            string scope,
            string solutionName)
        {
            var (resolvedSolutionUniqueName, solErr) = ResolveSolutionUniqueName(solutionName);
            if (solErr != null)
                return solErr;

            var normalizedScope = string.IsNullOrWhiteSpace(scope) ? "app" : scope.Trim().ToLowerInvariant();
            if (!ValidScopes.Contains(normalizedScope))
                return Error($"Invalid scope '{scope.Trim()}'.", "Valid values: 'app' (default), 'table', 'global'.");

            if (normalizedScope == "table" && (!string.IsNullOrWhiteSpace(appId) || !string.IsNullOrWhiteSpace(appName)))
                return Error("app_id and app_name must not be specified when scope='table'.");
            if (normalizedScope == "global" && (!string.IsNullOrWhiteSpace(entityName) || !string.IsNullOrWhiteSpace(appId) || !string.IsNullOrWhiteSpace(appName)))
                return Error("entity_name, app_id, and app_name must not be specified when scope='global'.");
            if (normalizedScope != "global" && string.IsNullOrWhiteSpace(entityName))
                return Error("entity_name is required for action='create_group' in app/table scope.");
            if (string.IsNullOrWhiteSpace(location))
                return Error("location is required for action='create_group' (location can only be set on create).",
                    "Pass one of: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");
            if (!LocationFilterMap.TryGetValue(location.Trim(), out var locationValue))
                return Error($"Invalid location '{location.Trim()}'.",
                    "Valid values: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");

            if (_options.DryRun && _orgService == null)
            {
                return DryRun(
                    $"Would create command Group (type=3) at '{LocationMap[locationValue]}'." +
                    (resolvedSolutionUniqueName != null ? $" (solution={resolvedSolutionUniqueName})" : ""),
                    new ManageCommandResult
                    {
                        Action = "create_group",
                        Status = "not_executed",
                        Message = "The command group was not created.",
                        SolutionName = resolvedSolutionUniqueName,
                        IsAddToSolution = resolvedSolutionUniqueName != null,
                        AddToSolutionMethod = resolvedSolutionUniqueName != null ? "AddSolutionComponentRequest" : "none"
                    });
            }

            Guid? resolvedAppId = null;
            if (normalizedScope == "app")
            {
                resolvedAppId = ResolveAppId(appId, appName, out var appResolveError);
                if (resolvedAppId == null)
                    return Error((appResolveError ?? "Could not resolve app.").Split("\r\n")[0],
                        "Pass app_id or app_name.");
            }

            string entityLogical = null;
            Guid? entityId = null;
            if (normalizedScope != "global")
            {
                var (resolvedLogical, entityError) = ResolveEntityLogicalName(entityName);
                if (entityError != null)
                    return Error(entityError.Split("\r\n")[0], "Use inspect_metadata(resource='tables') to list available tables.");
                entityLogical = resolvedLogical;
                entityId = ResolveEntityId(entityLogical);
            }

            Guid? parentGuid = null;
            if (!string.IsNullOrWhiteSpace(parentAppActionId))
            {
                var (validatedParent, parentErr) = ValidateGroupParentContainer(
                    groupId: null,
                    parentAppActionId: parentAppActionId.Trim(),
                    expectedAppId: resolvedAppId,
                    expectedLocation: locationValue);
                if (parentErr != null)
                    return parentErr;
                parentGuid = validatedParent;
            }

            if (_options.DryRun)
            {
                return DryRun(
                    $"Would create command Group (type=3) '{(string.IsNullOrWhiteSpace(label) ? "(unnamed)" : label.Trim())}' at '{LocationMap[locationValue]}' (sequence={(sequence > 0 ? sequence : 10000)}).",
                    new ManageCommandResult
                    {
                        Action = "create_group",
                        Status = "not_executed",
                        Message = "The command group was not created.",
                        SolutionName = resolvedSolutionUniqueName,
                        IsAddToSolution = resolvedSolutionUniqueName != null,
                        AddToSolutionMethod = resolvedSolutionUniqueName != null ? "AddSolutionComponentRequest" : "none"
                    });
            }

            var appUniqueName = resolvedAppId.HasValue ? ResolveAppUniqueName(resolvedAppId.Value) : "global";
            var publisherPrefix = ResolvePublisherPrefix(entityLogical);
            var safeLabel = string.IsNullOrWhiteSpace(label) ? $"Group{Guid.NewGuid():N}".Substring(0, 12) : SanitizeLabelForUniqueName(label);
            var locPrefix = LocationOobNamePrefix(locationValue);
            var entityToken = normalizedScope == "global" ? "all" : entityLogical;
            var groupName = $"{publisherPrefix}.{entityToken}.{safeLabel}.{locPrefix}.Group";
            var groupUniqueName = $"{publisherPrefix}__{groupName}!{appUniqueName}!{entityToken}!{locationValue}";

            var groupEntity = new Entity("appaction");
            groupEntity["name"] = groupName;
            groupEntity["uniquename"] = groupUniqueName;
            if (normalizedScope == "global")
            {
                groupEntity["context"] = new OptionSetValue(0);
            }
            else
            {
                groupEntity["context"] = new OptionSetValue(1);
                groupEntity["contextvalue"] = entityLogical;
                if (entityId.HasValue)
                    groupEntity["contextentity"] = new EntityReference("entity", entityId.Value);
            }
            groupEntity["location"] = new OptionSetValue(locationValue);
            if (!string.IsNullOrWhiteSpace(label))
                groupEntity["buttonlabeltext"] = label.Trim();
            groupEntity["type"] = new OptionSetValue(3); // Group
            groupEntity["onclickeventtype"] = new OptionSetValue(0);
            if (resolvedAppId.HasValue)
                groupEntity["appmoduleid"] = new EntityReference("appmodule", resolvedAppId.Value);
            groupEntity["sequence"] = (decimal)(sequence > 0 ? sequence : 10000);
            if (buttonSequencePriority > 0)
                groupEntity["buttonsequencepriority"] = buttonSequencePriority;
            if (parentGuid.HasValue)
                groupEntity["parentappactionid"] = new EntityReference("appaction", parentGuid.Value);
            groupEntity["hidden"] = hidden;
            groupEntity["isdisabled"] = false;
            groupEntity["origin"] = new OptionSetValue(0);

            var newGroupId = DataverseMutationExecutor.Create(_context, _orgService, groupEntity);
            var addResult = AddCommandToSolution(newGroupId, resolvedSolutionUniqueName);
            var publishSuffix = PublishCommandTarget(entityLogical, resolvedAppId);
            var readBack = ReadBackCommandEntry(newGroupId, includeRules: false, includeChildren: true);

            var msg = $"Group '{(string.IsNullOrWhiteSpace(label) ? groupName : label.Trim())}' ({newGroupId:D}) created at {LocationMap[locationValue]}. {publishSuffix}" +
                FormatSolutionSuffix(resolvedSolutionUniqueName, addResult);

            return Success(msg, new ManageCommandResult
            {
                Action = "create_group",
                Status = "success",
                CommandId = newGroupId.ToString("D"),
                Message = msg,
                TotalCount = readBack != null ? 1 : 0,
                Commands = readBack != null ? [readBack] : null,
                SolutionName = resolvedSolutionUniqueName,
                CreateMode = resolvedSolutionUniqueName != null
                    ? SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent.ToString()
                    : SolutionComponentCreateMode.None.ToString(),
                IsAddToSolution = addResult?.IsAddToSolution ?? false,
                AddToSolutionMethod = addResult?.AddToSolutionMethod ?? "none",
                AddToSolutionWarning = addResult?.AddToSolutionWarning
            });
        }

        private CallToolResult HandleUpdateGroup(
            string actionName,
            string commandId,
            string label,
            string location,
            int sequence,
            int buttonSequencePriority,
            string parentAppActionId,
            string solutionName,
            string expectedVersion)
        {
            var (resolvedSolutionUniqueName, solErr) = ResolveSolutionUniqueName(solutionName);
            if (solErr != null)
                return solErr;

            if (string.IsNullOrWhiteSpace(commandId))
                return Error($"command_id is required for action='{actionName}'.",
                    "Pass the target Group (type=3) appaction GUID.");
            if (!Guid.TryParse(commandId.Trim(), out var groupGuid) || groupGuid == Guid.Empty)
                return Error($"'{commandId.Trim()}' is not a valid GUID.");

            // appaction.location is create-only — never allow PATCH/Update to change location!
            if (!string.IsNullOrWhiteSpace(location))
                return Error(
                    $"Cannot modify 'location' via action='{actionName}': appaction.location is create-only in Dataverse and cannot be changed via PATCH/Update.",
                    "To move a group to a different location, create a new group at the target location and migrate its child commands.");

            var existing = _orgService == null
                ? null
                : RetrieveAppActionOrNull(groupGuid, "name", "buttonlabeltext", "type", "location", "contextvalue", "appmoduleid", "parentappactionid", "sequence", "buttonsequencepriority", "versionnumber", "ismanaged");
            if (_orgService != null && existing == null)
                return Error($"Group '{groupGuid:D}' not found.");

            var existingType = existing?.GetAttributeValue<OptionSetValue>("type")?.Value ?? 3;
            if (existing != null && existingType != 3)
                return Error(
                    $"Command '{groupGuid:D}' is not a Group (type={TypeMap.GetValueOrDefault(existingType, existingType.ToString())}).",
                    "Use action='update' for Standard buttons, 'update_flyout' for Dropdowns, or 'update_split_button' for Split buttons.");

            if (existing != null && !string.IsNullOrWhiteSpace(expectedVersion))
            {
                var currentVersion = FormatVersionNumber(existing);
                if (!string.Equals(currentVersion, expectedVersion.Trim(), StringComparison.Ordinal))
                    return Error(
                        $"Concurrency conflict: group '{groupGuid:D}' has versionnumber '{currentVersion ?? "(null)"}', expected '{expectedVersion.Trim()}'.",
                        "Reload the group via action='detail' before retrying.");
            }

            var entity = new Entity("appaction", groupGuid);
            var changes = new List<string>();

            if (!string.IsNullOrWhiteSpace(label))
            {
                entity["buttonlabeltext"] = label.Trim();
                changes.Add($"label='{label.Trim()}'");
            }

            if (sequence > 0)
            {
                entity["sequence"] = (decimal)sequence;
                changes.Add($"sequence={sequence}");
            }

            if (buttonSequencePriority > 0)
            {
                entity["buttonsequencepriority"] = buttonSequencePriority;
                changes.Add($"buttonSequencePriority={buttonSequencePriority}");
            }

            if (!string.IsNullOrWhiteSpace(parentAppActionId))
            {
                var trimmedParent = parentAppActionId.Trim();
                if (trimmedParent.Equals("none", StringComparison.OrdinalIgnoreCase)
                    || trimmedParent.Equals("null", StringComparison.OrdinalIgnoreCase))
                {
                    entity["parentappactionid"] = null;
                    changes.Add("parentAppActionId=cleared");
                }
                else
                {
                    var groupAppId = existing?.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
                    var groupLocation = existing?.GetAttributeValue<OptionSetValue>("location")?.Value ?? 0;
                    var (validatedParent, parentErr) = ValidateGroupParentContainer(
                        groupId: groupGuid,
                        parentAppActionId: trimmedParent,
                        expectedAppId: groupAppId,
                        expectedLocation: groupLocation);
                    if (parentErr != null)
                        return parentErr;

                    entity["parentappactionid"] = new EntityReference("appaction", validatedParent.Value);
                    changes.Add($"parentAppActionId='{validatedParent.Value:D}'");
                }
            }

            if (changes.Count == 0)
                return Error($"No fields to update for action='{actionName}'.",
                    "Provide at least one of: label, sequence, button_sequence_priority, parent_appaction_id.");

            if (_options.DryRun)
            {
                return DryRun(
                    $"Would update Group '{groupGuid:D}': {string.Join(", ", changes)} (child commands preserved).",
                    new ManageCommandResult
                    {
                        Action = actionName,
                        Status = "not_executed",
                        CommandId = groupGuid.ToString("D"),
                        Message = "The command group was not updated.",
                        SolutionName = resolvedSolutionUniqueName,
                        IsAddToSolution = resolvedSolutionUniqueName != null,
                        AddToSolutionMethod = resolvedSolutionUniqueName != null ? "AddSolutionComponentRequest" : "none"
                    });
            }

            var isManaged = existing.GetAttributeValue<bool?>("ismanaged") == true;
            SolutionComponentCreateResult addResult;
            if (isManaged)
            {
                addResult = AddCommandToSolution(groupGuid, resolvedSolutionUniqueName);
                DataverseMutationExecutor.Update(_context, _orgService, entity);
            }
            else
            {
                DataverseMutationExecutor.Update(_context, _orgService, entity);
                addResult = AddCommandToSolution(groupGuid, resolvedSolutionUniqueName);
            }

            var entityLogical = existing.GetAttributeValue<string>("contextvalue");
            var appId = existing.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
            var publishSuffix = PublishCommandTarget(entityLogical, appId);

            // Read back group + its preserved children so caller sees updated order and intact child commands
            var readBack = ReadBackCommandEntry(groupGuid, includeRules: false, includeChildren: true);
            var groupName = existing.GetAttributeValue<string>("name") ?? groupGuid.ToString("D");
            var childCount = readBack?.Children?.Count ?? 0;
            var msg = $"Group '{groupName}' updated: {string.Join(", ", changes)} ({childCount} child command(s) preserved). {publishSuffix}" +
                FormatSolutionSuffix(resolvedSolutionUniqueName, addResult);

            return Success(msg, new ManageCommandResult
            {
                Action = actionName,
                Status = "success",
                CommandId = groupGuid.ToString("D"),
                Message = msg,
                TotalCount = readBack != null ? 1 : 0,
                Commands = readBack != null ? [readBack] : null,
                SolutionName = resolvedSolutionUniqueName,
                IsAddToSolution = addResult?.IsAddToSolution ?? false,
                AddToSolutionMethod = addResult?.AddToSolutionMethod ?? "none",
                AddToSolutionWarning = addResult?.AddToSolutionWarning
            });
        }

        private async Task<CallToolResult> HandleDeleteGroupAsync(string commandId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(commandId))
                return Error("command_id is required for action='delete_group'.",
                    "Pass the Group (type=3) appaction GUID.");
            if (!Guid.TryParse(commandId.Trim(), out var groupGuid) || groupGuid == Guid.Empty)
                return Error($"'{commandId.Trim()}' is not a valid GUID.");

            if (_options.DryRun && _orgService == null)
            {
                return DryRun(
                    $"Would verify Group '{groupGuid:D}' has no dependent child commands and delete it.",
                    new ManageCommandResult
                    {
                        Action = "delete_group",
                        Status = "not_executed",
                        CommandId = groupGuid.ToString("D"),
                        Message = "The command group was not deleted."
                    });
            }

            var group = RetrieveAppActionOrNull(groupGuid, CommandBackupColumns);
            if (group == null)
                return Error($"Group '{groupGuid:D}' not found.");

            var groupType = group.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;
            if (groupType != 3)
                return Error(
                    $"Command '{groupGuid:D}' is not a Group (type={TypeMap.GetValueOrDefault(groupType, groupType.ToString())}).",
                    "Use action='delete' for non-group commands.");

            if (group.GetAttributeValue<bool>("ismanaged"))
                return Error($"Cannot delete Group '{groupGuid:D}' because it is managed (ismanaged=true).");

            // Strict dependency check: refuse deletion if ANY child appaction still references this group (NO implicit cascade)
            var childQuery = new QueryExpression("appaction")
            {
                ColumnSet = new ColumnSet("appactionid", "name", "buttonlabeltext", "type")
            };
            childQuery.Criteria.AddCondition("parentappactionid", ConditionOperator.Equal, groupGuid);
            var children = ReadCommandDependencies(childQuery, "appactionid")
                .Where(c => c.Id != groupGuid && c.GetAttributeValue<EntityReference>("parentappactionid")?.Id == groupGuid)
                .ToList();

            if (children.Count > 0)
            {
                var childSummary = string.Join(", ", children.Select(c =>
                {
                    var lbl = NullIfEmpty(c.GetAttributeValue<string>("buttonlabeltext"))
                        ?? NullIfEmpty(c.GetAttributeValue<string>("name"))
                        ?? c.Id.ToString("D");
                    return $"'{lbl}' ({c.Id:D})";
                }));
                return Error(
                    $"Cannot delete Group '{groupGuid:D}' because it still has {children.Count} dependent child command(s): {childSummary}. Implicit cascade delete is disabled.",
                    "Move child commands to another group (or clear their parent_appaction_id) or delete them explicitly before deleting the group.");
            }

            var groupDisplay = group.GetAttributeValue<string>("buttonlabeltext")
                ?? group.GetAttributeValue<string>("name")
                ?? groupGuid.ToString("D");

            if (_options.DryRun)
            {
                return DryRun(
                    $"Would back up and delete empty Group '{groupDisplay}' ({groupGuid:D}).",
                    new ManageCommandResult
                    {
                        Action = "delete_group",
                        Status = "not_executed",
                        CommandId = groupGuid.ToString("D"),
                        Message = "The command group was not deleted."
                    });
            }

            var envName = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.ElicitationPolicy,
                $"Delete empty command Group \"{groupDisplay}\" in {envName}?\nBackup saved automatically.",
                "confirmDeleteCommandGroup",
                "Yes, delete group",
                $"Deleting command group '{groupDisplay}' ({groupGuid:D})",
                cancelledResult: new ManageCommandResult { Action = "delete_group", Status = "not_confirmed", CommandId = groupGuid.ToString("D"), Message = "Group deletion was not confirmed." },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                WorkspaceFolder,
                EnvironmentLabel,
                McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost),
                tool: "manage_commanding",
                resource: "command",
                action: "delete_group",
                objectId: groupGuid,
                objectName: groupDisplay,
                undoSupported: true,
                suffixWithExt: "delete.command.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    rootCommandId = groupGuid,
                    commands = new[] { SerializeCommandForBackup(group) },
                    exclusiveRules = Array.Empty<object>()
                });

            DataverseMutationExecutor.Delete(_context, _orgService, "appaction", groupGuid);

            var publishEntity = GetCommandDeletePublishEntity(group);
            var message = $"Deleted empty Group '{groupDisplay}' ({groupGuid:D}). Backup saved to '{backupPath}'.";
            if (publishEntity != null)
            {
                message += PublishHelper.PublishEntity(_context, _orgService, publishEntity)
                    ? $" Table '{publishEntity}' published."
                    : $" Publishing table '{publishEntity}' failed.";
            }

            return Success(message, new ManageCommandResult
            {
                Action = "delete_group",
                Status = "success",
                CommandId = groupGuid.ToString("D"),
                Message = message,
                BackupPath = backupPath
            });
        }

        private (Guid? ParentId, CallToolResult Error) ValidateGroupParentContainer(
            Guid? groupId,
            string parentAppActionId,
            Guid? expectedAppId,
            int expectedLocation)
        {
            if (!Guid.TryParse(parentAppActionId, out var parentGuid) || parentGuid == Guid.Empty)
                return (null, Error($"'{parentAppActionId}' is not a valid parent_appaction_id GUID."));

            if (groupId.HasValue && parentGuid == groupId.Value)
                return (null, Error(
                    $"Cycle detected: Group '{groupId.Value:D}' cannot be set as its own parent_appaction_id.",
                    "Specify a different valid container (Dropdown, Split, or Group) in the same app and location."));

            if (_orgService == null)
                return (parentGuid, null);

            var parent = RetrieveAppActionOrNull(parentGuid, "name", "type", "location", "appmoduleid", "parentappactionid");
            if (parent == null)
                return (null, Error($"Parent container '{parentGuid:D}' not found."));

            var parentType = parent.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;
            if (parentType is not (1 or 2 or 3))
                return (null, Error(
                    $"Parent '{parentGuid:D}' has type={TypeMap.GetValueOrDefault(parentType, parentType.ToString())}, which is not a valid container for a Group.",
                    "A Group's parent_appaction_id must be a Dropdown (1), Split (2), or Group (3) container — not a Standard button (0)."));

            var parentLocation = parent.GetAttributeValue<OptionSetValue>("location")?.Value;
            if (parentLocation.HasValue && parentLocation.Value != expectedLocation)
                return (null, Error(
                    $"Parent container '{parentGuid:D}' is at location '{LocationMap.GetValueOrDefault(parentLocation.Value, parentLocation.Value.ToString())}', which does not match group location '{LocationMap.GetValueOrDefault(expectedLocation, expectedLocation.ToString())}'.",
                    "Parent container and Group must share the same location."));

            var parentAppId = parent.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
            if (expectedAppId.HasValue != parentAppId.HasValue
                || (expectedAppId.HasValue && expectedAppId.Value != parentAppId.Value))
                return (null, Error(
                    $"Parent container '{parentGuid:D}' belongs to a different app scope than the Group.",
                    "Parent container and Group must belong to the same app."));

            // Walk ancestor chain to prevent indirect cycles (A -> B -> A)
            if (groupId.HasValue)
            {
                var visited = new HashSet<Guid> { groupId.Value, parentGuid };
                var cursor = parent.GetAttributeValue<EntityReference>("parentappactionid")?.Id;
                var depth = 0;
                while (cursor.HasValue && cursor.Value != Guid.Empty && depth < 32)
                {
                    if (cursor.Value == groupId.Value)
                        return (null, Error(
                            $"Cycle detected: parent container '{parentGuid:D}' is a descendant of Group '{groupId.Value:D}'.",
                            "Choose a parent container that does not descend from this Group."));

                    if (!visited.Add(cursor.Value))
                        break;

                    var ancestor = RetrieveAppActionOrNull(cursor.Value, "parentappactionid");
                    cursor = ancestor?.GetAttributeValue<EntityReference>("parentappactionid")?.Id;
                    depth++;
                }
            }

            return (parentGuid, null);
        }
    }
}
