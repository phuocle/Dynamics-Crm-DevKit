using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public partial class ManageCommandTool
    {
        private static readonly Dictionary<string, int> RuleTypeFilterMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["enable"] = 0,
            ["enablerule"] = 0,
            ["0"] = 0,
            ["display"] = 1,
            ["displayrule"] = 1,
            ["1"] = 1
        };

        private CallToolResult ValidateClassicRuleDefinition(string definition)
        {
            if (string.IsNullOrWhiteSpace(definition))
                return Error("rule_definition is required.",
                    "Provide a valid classic XML or JSON rule definition for appactionrule.definition.");

            var trimmed = definition.Trim();

            if (trimmed.StartsWith("<", StringComparison.Ordinal))
            {
                try
                {
                    XDocument.Parse(trimmed);
                    return null;
                }
                catch (Exception ex)
                {
                    return Error($"Invalid XML in rule_definition: {ex.Message}",
                        "Provide well-formed classic Ribbon/Command rule XML for appactionrule.definition.");
                }
            }

            if (trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    using var _ = JsonDocument.Parse(trimmed);
                    return null;
                }
                catch (Exception ex)
                {
                    return Error($"Invalid JSON in rule_definition: {ex.Message}",
                        "Provide well-formed classic rule JSON or XML for appactionrule.definition.");
                }
            }

            return Error(
                "Invalid rule_definition: appactionrule.definition accepts classic XML or JSON rule definitions only — do not store raw Power Fx expressions in classic appactionrule.definition.",
                "For Power Fx visibility, use action='set_visibility' (or update with visibility_type='formula') and bind a verified Component Library.");
        }

        private Entity RetrieveAppActionRuleOrNull(Guid ruleId)
        {
            var query = new QueryExpression("appactionrule")
            {
                ColumnSet = new ColumnSet(RuleBackupColumns),
                TopCount = 1
            };
            query.Criteria.AddCondition("appactionruleid", ConditionOperator.Equal, ruleId);
            return _orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault(r => r.Id == ruleId);
        }

        private List<Guid> GetRuleOwnerCommandIds(Guid ruleId)
        {
            var owners = new QueryExpression("appaction") { ColumnSet = new ColumnSet("appactionid") };
            owners.AddLink(ClassicRulesRelationship, "appactionid", "appactionid")
                .LinkCriteria.AddCondition("appactionruleid", ConditionOperator.Equal, ruleId);
            return ReadCommandDependencies(owners, "appactionid").Select(e => e.Id).Distinct().ToList();
        }

        // ── List Rules ───────────────────────────────────────────

        private CallToolResult HandleListRules(string nameFilter, string ruleType, int maxRecords)
        {
            int? ruleTypeFilter = null;
            if (!string.IsNullOrWhiteSpace(ruleType))
            {
                if (!RuleTypeFilterMap.TryGetValue(ruleType.Trim(), out var parsedType))
                    return Error($"Invalid rule_type '{ruleType.Trim()}'.",
                        "Valid values: 'enable' (0) or 'display' (1).");
                ruleTypeFilter = parsedType;
            }

            var limit = Math.Clamp(maxRecords <= 0 ? 50 : maxRecords, 1, 500);
            var trimmedFilter = (nameFilter ?? "").Trim();

            var query = new QueryExpression("appactionrule")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("appactionruleid", "name", "uniquename", "type", "definition", "contextvalue"),
                TopCount = limit
            };
            if (ruleTypeFilter.HasValue)
                query.Criteria.AddCondition("type", ConditionOperator.Equal, ruleTypeFilter.Value);
            if (!string.IsNullOrWhiteSpace(trimmedFilter))
            {
                var orFilter = query.Criteria.AddFilter(LogicalOperator.Or);
                orFilter.AddCondition("name", ConditionOperator.Like, $"%{trimmedFilter}%");
                orFilter.AddCondition("uniquename", ConditionOperator.Like, $"%{trimmedFilter}%");
            }
            query.AddOrder("name", OrderType.Ascending);

            // Apply in-memory filtering as well so partial matches and test fakes behave identically.
            IEnumerable<Entity> filtered = _orgService?.RetrieveMultiple(query)?.Entities ?? Enumerable.Empty<Entity>();
            if (ruleTypeFilter.HasValue)
            {
                filtered = filtered.Where(e =>
                    (e.GetAttributeValue<OptionSetValue>("type")?.Value ?? e.GetAttributeValue<int?>("type")) == ruleTypeFilter.Value);
            }
            if (!string.IsNullOrWhiteSpace(trimmedFilter))
            {
                filtered = filtered.Where(e =>
                    (e.GetAttributeValue<string>("name")?.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase) == true) ||
                    (e.GetAttributeValue<string>("uniquename")?.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase) == true));
            }

            var items = filtered
                .Take(limit)
                .Select(e =>
                {
                    var typeVal = e.GetAttributeValue<OptionSetValue>("type")?.Value ?? e.GetAttributeValue<int?>("type");
                    var typeLabel = typeVal switch
                    {
                        0 => "EnableRule",
                        1 => "DisplayRule",
                        _ => typeVal?.ToString() ?? "Unknown"
                    };
                    return new
                    {
                        ruleId = e.Id.ToString("D"),
                        name = e.GetAttributeValue<string>("name") ?? "",
                        uniqueName = e.GetAttributeValue<string>("uniquename"),
                        type = typeLabel,
                        definition = e.GetAttributeValue<string>("definition"),
                        contextValue = e.GetAttributeValue<string>("contextvalue")
                    };
                })
                .ToList();

            var filterNote = string.IsNullOrWhiteSpace(trimmedFilter) ? "" : $" matching '{trimmedFilter}'";
            var msg = $"Found {items.Count} appactionrule record(s){filterNote}.";
            return Success(msg, new
            {
                action = "list_rules",
                status = "success",
                totalCount = items.Count,
                rules = items
            });
        }

        // ── Associate Rule ───────────────────────────────────────

        private CallToolResult HandleAssociateRule(string commandId, string ruleId)
        {
            if (string.IsNullOrWhiteSpace(commandId))
                return Error("command_id (id) is required for action='associate_rule'.",
                    "Pass the target appaction GUID in id.");
            if (!Guid.TryParse(commandId.Trim(), out var cmdGuid) || cmdGuid == Guid.Empty)
                return Error($"'{commandId.Trim()}' is not a valid command_id GUID.",
                    "Pass a valid appaction GUID.");

            if (string.IsNullOrWhiteSpace(ruleId))
                return Error("rule_id is required for action='associate_rule'.",
                    "Pass an existing appactionrule GUID in payload.rule_id. Use action='list_rules' to find OOB rules.");
            if (!Guid.TryParse(ruleId.Trim(), out var ruleGuid) || ruleGuid == Guid.Empty)
                return Error($"'{ruleId.Trim()}' is not a valid rule_id GUID.",
                    "Pass a valid appactionrule GUID.");

            var command = _orgService == null
                ? null
                : RetrieveAppActionOrNull(cmdGuid, "name", "buttonlabeltext", "contextvalue", "appmoduleid", "visibilitytype", "onclickeventtype");
            if (_orgService != null && command == null)
                return Error($"Command '{cmdGuid:D}' not found.",
                    "Use manage_commanding(resource='command', action='list') to find valid command IDs.");

            var rule = _orgService == null ? null : RetrieveAppActionRuleOrNull(ruleGuid);
            if (_orgService != null && rule == null)
                return Error($"Rule '{ruleGuid:D}' not found.",
                    "Use manage_commanding(resource='command', action='list_rules') to find existing appactionrule IDs.");

            var cmdName = command?.GetAttributeValue<string>("name") ?? cmdGuid.ToString("N");
            var ruleName = rule?.GetAttributeValue<string>("name") ?? ruleGuid.ToString("D");

            if (_options.DryRun)
            {
                var dryMsg = $"Would associate existing appactionrule '{ruleName}' ({ruleGuid:D}) with appaction '{cmdName}' ({cmdGuid:D}) via '{ClassicRulesRelationship}' (setting visibilitytype=Classic if None, preserving onclick and existing rules).";
                return DryRun(dryMsg, new ManageCommandResult
                {
                    Action = "associate_rule",
                    Status = "not_executed",
                    CommandId = cmdGuid.ToString("D"),
                    RuleId = ruleGuid.ToString("D"),
                    Message = "The appactionrule was not associated."
                });
            }

            var owners = GetRuleOwnerCommandIds(ruleGuid);
            var alreadyAssociated = owners.Contains(cmdGuid);
            if (!alreadyAssociated)
            {
                DataverseMutationExecutor.Associate(
                    _context,
                    _orgService,
                    "appaction",
                    cmdGuid,
                    new Relationship(ClassicRulesRelationship),
                    new EntityReferenceCollection { new EntityReference("appactionrule", ruleGuid) });
            }

            // Only switch visibilitytype from None (0) -> ClassicRules (2); never overwrite Formula (1) or onclick
            var currentVisType = command.GetAttributeValue<OptionSetValue>("visibilitytype")?.Value ?? 0;
            var updatedVisibility = false;
            if (currentVisType == 0)
            {
                var visPatch = new Entity("appaction", cmdGuid)
                {
                    ["visibilitytype"] = new OptionSetValue(2) // ClassicRules
                };
                DataverseMutationExecutor.Update(_context, _orgService, visPatch);
                updatedVisibility = true;
            }

            var contextValue = command.GetAttributeValue<string>("contextvalue");
            var appId = command.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
            var publishSuffix = (!alreadyAssociated || updatedVisibility)
                ? PublishCommandTarget(contextValue, appId)
                : "";
            var readBack = ReadBackCommandEntry(cmdGuid, includeRules: true, includeChildren: false);
            var rules = readBack?.Rules ?? GetRulesForCommand(cmdGuid.ToString("D"));

            var msg = alreadyAssociated && !updatedVisibility
                ? $"Rule '{ruleName}' ({ruleGuid:D}) is already associated with command '{cmdName}'."
                : $"Associated appactionrule '{ruleName}' ({ruleGuid:D}) with command '{cmdName}'." +
                  (string.IsNullOrEmpty(publishSuffix) ? "" : $" {publishSuffix}");

            return Success(msg, new ManageCommandResult
            {
                Action = "associate_rule",
                Status = alreadyAssociated && !updatedVisibility ? "no_changes" : "success",
                CommandId = cmdGuid.ToString("D"),
                RuleId = ruleGuid.ToString("D"),
                Message = msg,
                TotalCount = rules.Count,
                Commands = readBack != null ? [readBack] : null,
                Rules = rules
            });
        }

        // ── Create Rule ──────────────────────────────────────────

        private CallToolResult HandleCreateRule(
            string commandId,
            string ruleName,
            string ruleType,
            string ruleDefinition,
            string uniqueName,
            string visibilityComponentLibraryId,
            string solutionName)
        {
            var (resolvedSolutionUniqueName, solErr) = ResolveSolutionUniqueName(solutionName);
            if (solErr != null)
                return solErr;

            if (string.IsNullOrWhiteSpace(commandId))
                return Error("command_id is required for action='create_rule'.",
                    "Pass the target appaction GUID.");
            if (!Guid.TryParse(commandId.Trim(), out var cmdGuid) || cmdGuid == Guid.Empty)
                return Error($"'{commandId.Trim()}' is not a valid command_id GUID.",
                    "Pass a valid appaction GUID.");

            if (string.IsNullOrWhiteSpace(ruleType) || !RuleTypeFilterMap.TryGetValue(ruleType.Trim(), out var ruleTypeValue))
                return Error($"Invalid or missing rule_type '{ruleType}'.",
                    "Valid values: 'enable' (0) or 'display' (1).");

            var defErr = ValidateClassicRuleDefinition(ruleDefinition);
            if (defErr != null)
                return defErr;

            var command = _orgService == null
                ? null
                : RetrieveAppActionOrNull(cmdGuid, "name", "buttonlabeltext", "contextvalue", "appmoduleid", "visibilitytype", "onclickeventtype");
            if (_orgService != null && command == null)
                return Error($"Command '{cmdGuid:D}' not found.",
                    "Use manage_commanding(resource='command', action='list') to find valid command IDs.");

            // If caller supplied a Component Library ID alongside a rule, verify app scope (reject cross-app library binding)
            if (!string.IsNullOrWhiteSpace(visibilityComponentLibraryId))
            {
                if (!Guid.TryParse(visibilityComponentLibraryId.Trim(), out var libGuid) || libGuid == Guid.Empty)
                    return Error($"'{visibilityComponentLibraryId.Trim()}' is not a valid visibility_component_library_id GUID.",
                        "Pass a valid Component Library GUID or omit visibility_component_library_id for classic rules.");

                var cmdAppId = command?.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
                if (!cmdAppId.HasValue || cmdAppId.Value == Guid.Empty)
                    return Error("Cannot verify visibility_component_library_id on a command without appmoduleid.",
                        "Omit visibility_component_library_id for table/global classic rules or target an app-scoped command.");

                if (_orgService != null)
                {
                    var (_, libErr) = VerifyComponentLibraryBelongsToApp(libGuid, cmdAppId.Value, "visibility rule");
                    if (libErr != null)
                        return libErr;
                }
            }

            var ruleTypeLabel = ruleTypeValue == 0 ? "EnableRule" : "DisplayRule";
            var cmdName = command?.GetAttributeValue<string>("name") ?? cmdGuid.ToString("N");
            var effectiveName = string.IsNullOrWhiteSpace(ruleName)
                ? $"{cmdName}.{ruleTypeLabel}"
                : ruleName.Trim();
            var effectiveUniqueName = string.IsNullOrWhiteSpace(uniqueName)
                ? $"{effectiveName}_{Guid.NewGuid():N}"
                : uniqueName.Trim();

            if (_options.DryRun)
            {
                var dryMsg = $"Would create classic {ruleTypeLabel} '{effectiveName}' and associate it with appaction '{cmdGuid:D}' via '{ClassicRulesRelationship}' (preserving onclick and existing rules).";
                return DryRun(dryMsg, new ManageCommandResult
                {
                    Action = "create_rule",
                    Status = "not_executed",
                    CommandId = cmdGuid.ToString("D"),
                    Message = "The appactionrule was not created.",
                    SolutionName = resolvedSolutionUniqueName
                });
            }

            var ruleEntity = new Entity("appactionrule");
            ruleEntity["name"] = effectiveName;
            ruleEntity["uniquename"] = effectiveUniqueName;
            ruleEntity["type"] = new OptionSetValue(ruleTypeValue);
            ruleEntity["definition"] = ruleDefinition.Trim();
            var contextValue = command.GetAttributeValue<string>("contextvalue");
            if (!string.IsNullOrWhiteSpace(contextValue))
                ruleEntity["contextvalue"] = contextValue;

            Guid newRuleId;
            try
            {
                newRuleId = DataverseMutationExecutor.Create(_context, _orgService, ruleEntity);
            }
            catch (Exception ex) when (ex.Message.Contains("Microsoft First party Solutions", StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    $"Failed to create appactionrule '{effectiveName}': {ex.Message}",
                    "Dataverse restricts creating new appactionrule records to Microsoft first-party solutions only. " +
                    "To apply a classic visibility rule on a custom modern command, reuse an existing OOB appactionrule via " +
                    "manage_commanding(resource='command', action='list_rules') + action='associate_rule' " +
                    "(e.g., Mscrm.FormStateExistingOrReadOnly), author Power Fx visibility in Command Designer, " +
                    "or use classic manage_commanding(resource='ribbon') for custom classic/JS rules.");
            }
            catch (Exception ex) when (ex.Message.Contains("must start with { and end with }", StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    $"Failed to create appactionrule '{effectiveName}': {ex.Message}",
                    "Dataverse appactionrule.definition requires a JSON object ({...}), not XML. " +
                    "Note that Dataverse also restricts creating new appactionrule records to Microsoft first-party solutions — " +
                    "use action='list_rules' + action='associate_rule' to reuse an existing OOB appactionrule.");
            }

            DataverseMutationExecutor.Associate(
                _context,
                _orgService,
                "appaction",
                cmdGuid,
                new Relationship(ClassicRulesRelationship),
                new EntityReferenceCollection { new EntityReference("appactionrule", newRuleId) });

            // Only switch visibilitytype from None (0) -> ClassicRules (2); never overwrite Formula (1) or onclick
            var currentVisType = command.GetAttributeValue<OptionSetValue>("visibilitytype")?.Value ?? 0;
            if (currentVisType == 0)
            {
                var visPatch = new Entity("appaction", cmdGuid)
                {
                    ["visibilitytype"] = new OptionSetValue(2) // ClassicRules
                };
                DataverseMutationExecutor.Update(_context, _orgService, visPatch);
            }

            var appId = command.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
            var publishSuffix = PublishCommandTarget(contextValue, appId);
            var readBack = ReadBackCommandEntry(cmdGuid, includeRules: true, includeChildren: false);
            var rules = readBack?.Rules ?? GetRulesForCommand(cmdGuid.ToString("D"));

            var msg = $"Created classic {ruleTypeLabel} '{effectiveName}' ({newRuleId:D}) and associated it with command '{cmdName}'. {publishSuffix}";
            return Success(msg, new ManageCommandResult
            {
                Action = "create_rule",
                Status = "success",
                CommandId = cmdGuid.ToString("D"),
                RuleId = newRuleId.ToString("D"),
                Message = msg,
                TotalCount = rules.Count,
                Commands = readBack != null ? [readBack] : null,
                Rules = rules,
                SolutionName = resolvedSolutionUniqueName
            });
        }

        // ── Update Rule ──────────────────────────────────────────

        private CallToolResult HandleUpdateRule(
            string commandId,
            string ruleId,
            string ruleName,
            string ruleType,
            string ruleDefinition,
            string visibilityComponentLibraryId)
        {
            if (string.IsNullOrWhiteSpace(ruleId))
                return Error("rule_id is required for action='update_rule'.",
                    "Pass the target appactionrule GUID. Use action='detail' with include_rules=true to find rule IDs.");
            if (!Guid.TryParse(ruleId.Trim(), out var ruleGuid) || ruleGuid == Guid.Empty)
                return Error($"'{ruleId.Trim()}' is not a valid rule_id GUID.",
                    "Pass a valid appactionrule GUID.");

            Guid? cmdGuid = null;
            if (!string.IsNullOrWhiteSpace(commandId))
            {
                if (!Guid.TryParse(commandId.Trim(), out var parsedCmd) || parsedCmd == Guid.Empty)
                    return Error($"'{commandId.Trim()}' is not a valid command_id GUID.");
                cmdGuid = parsedCmd;
            }

            var existingRule = _orgService == null ? null : RetrieveAppActionRuleOrNull(ruleGuid);
            if (_orgService != null && existingRule == null)
                return Error($"Rule '{ruleGuid:D}' not found.",
                    "Use action='detail' with include_rules=true to inspect linked rules.");

            if (existingRule != null && existingRule.GetAttributeValue<bool>("ismanaged"))
                return Error($"Cannot update appactionrule '{ruleGuid:D}' because it is managed (ismanaged=true).",
                    "Only unmanaged classic rules can be updated.");

            if (cmdGuid.HasValue && _orgService != null)
            {
                var owners = GetRuleOwnerCommandIds(ruleGuid);
                if (!owners.Contains(cmdGuid.Value))
                    return Error($"Rule '{ruleGuid:D}' is not associated with command '{cmdGuid.Value:D}'.",
                        "Verify command_id and rule_id via action='detail' with include_rules=true.");

                if (!string.IsNullOrWhiteSpace(visibilityComponentLibraryId))
                {
                    if (!Guid.TryParse(visibilityComponentLibraryId.Trim(), out var libGuid) || libGuid == Guid.Empty)
                        return Error($"'{visibilityComponentLibraryId.Trim()}' is not a valid visibility_component_library_id GUID.");

                    var cmd = RetrieveAppActionOrNull(cmdGuid.Value, "appmoduleid");
                    var cmdAppId = cmd?.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
                    if (!cmdAppId.HasValue || cmdAppId.Value == Guid.Empty)
                        return Error("Cannot verify visibility_component_library_id on a command without appmoduleid.");

                    var (_, libErr) = VerifyComponentLibraryBelongsToApp(libGuid, cmdAppId.Value, "visibility rule");
                    if (libErr != null)
                        return libErr;
                }
            }

            var updateEntity = new Entity("appactionrule", ruleGuid);
            var changes = new List<string>();

            if (!string.IsNullOrWhiteSpace(ruleName))
            {
                updateEntity["name"] = ruleName.Trim();
                changes.Add($"name='{ruleName.Trim()}'");
            }

            if (!string.IsNullOrWhiteSpace(ruleType))
            {
                if (!RuleTypeFilterMap.TryGetValue(ruleType.Trim(), out var rtVal))
                    return Error($"Invalid rule_type '{ruleType.Trim()}'.",
                        "Valid values: 'enable' (0) or 'display' (1).");
                updateEntity["type"] = new OptionSetValue(rtVal);
                changes.Add($"type={(rtVal == 0 ? "EnableRule" : "DisplayRule")}");
            }

            if (!string.IsNullOrWhiteSpace(ruleDefinition))
            {
                var defErr = ValidateClassicRuleDefinition(ruleDefinition);
                if (defErr != null)
                    return defErr;
                updateEntity["definition"] = ruleDefinition.Trim();
                changes.Add("definition");
            }

            if (changes.Count == 0)
                return Error("No fields to update for action='update_rule'.",
                    "Provide at least one of: rule_name, rule_type, rule_definition.");

            if (_options.DryRun)
            {
                return DryRun(
                    $"Would update appactionrule '{ruleGuid:D}': {string.Join(", ", changes)} (preserving onclick and other rules).",
                    new ManageCommandResult
                    {
                        Action = "update_rule",
                        Status = "not_executed",
                        CommandId = cmdGuid?.ToString("D"),
                        RuleId = ruleGuid.ToString("D"),
                        Message = "The appactionrule was not updated."
                    });
            }

            DataverseMutationExecutor.Update(_context, _orgService, updateEntity);

            var contextValue = existingRule.GetAttributeValue<string>("contextvalue");
            var publishSuffix = !string.IsNullOrWhiteSpace(contextValue) ? PublishCommandTarget(contextValue, null) : "";
            var readBack = cmdGuid.HasValue ? ReadBackCommandEntry(cmdGuid.Value, includeRules: true, includeChildren: false) : null;
            var msg = $"Updated appactionrule '{ruleGuid:D}': {string.Join(", ", changes)}." +
                (string.IsNullOrEmpty(publishSuffix) ? "" : $" {publishSuffix}");

            return Success(msg, new ManageCommandResult
            {
                Action = "update_rule",
                Status = "success",
                CommandId = cmdGuid?.ToString("D"),
                RuleId = ruleGuid.ToString("D"),
                Message = msg,
                Commands = readBack != null ? [readBack] : null,
                Rules = readBack?.Rules
            });
        }

        // ── Delete Rule ──────────────────────────────────────────

        private CallToolResult HandleDeleteRule(string commandId, string ruleId)
        {
            if (string.IsNullOrWhiteSpace(commandId))
                return Error("command_id is required for action='delete_rule'.",
                    "Pass the appaction GUID from which to remove the rule.");
            if (!Guid.TryParse(commandId.Trim(), out var cmdGuid) || cmdGuid == Guid.Empty)
                return Error($"'{commandId.Trim()}' is not a valid command_id GUID.");

            if (string.IsNullOrWhiteSpace(ruleId))
                return Error("rule_id is required for action='delete_rule'.",
                    "Pass the appactionrule GUID to disassociate/delete.");
            if (!Guid.TryParse(ruleId.Trim(), out var ruleGuid) || ruleGuid == Guid.Empty)
                return Error($"'{ruleId.Trim()}' is not a valid rule_id GUID.");

            var command = _orgService == null ? null : RetrieveAppActionOrNull(cmdGuid, "name", "contextvalue", "appmoduleid");
            if (_orgService != null && command == null)
                return Error($"Command '{cmdGuid:D}' not found.");

            var rule = _orgService == null ? null : RetrieveAppActionRuleOrNull(ruleGuid);
            if (_orgService != null && rule == null)
                return Error($"Rule '{ruleGuid:D}' not found.");

            var owners = _orgService == null ? new List<Guid> { cmdGuid } : GetRuleOwnerCommandIds(ruleGuid);
            if (_orgService != null && !owners.Contains(cmdGuid))
                return Error($"Rule '{ruleGuid:D}' is not associated with command '{cmdGuid:D}'.");

            var isShared = owners.Any(o => o != cmdGuid);
            var isManaged = rule?.GetAttributeValue<bool>("ismanaged") == true;
            var willDeleteRuleRecord = !isShared && !isManaged;

            if (_options.DryRun)
            {
                var preview = willDeleteRuleRecord
                    ? $"Would disassociate and delete exclusive appactionrule '{ruleGuid:D}' from command '{cmdGuid:D}' (preserving onclick and other rules)."
                    : $"Would disassociate shared/managed appactionrule '{ruleGuid:D}' from command '{cmdGuid:D}' without deleting the rule record.";
                return DryRun(preview, new ManageCommandResult
                {
                    Action = "delete_rule",
                    Status = "not_executed",
                    CommandId = cmdGuid.ToString("D"),
                    RuleId = ruleGuid.ToString("D"),
                    Message = "The appactionrule was not removed."
                });
            }

            DataverseMutationExecutor.Disassociate(
                _context,
                _orgService,
                "appaction",
                cmdGuid,
                new Relationship(ClassicRulesRelationship),
                new EntityReferenceCollection { new EntityReference("appactionrule", ruleGuid) });

            if (willDeleteRuleRecord)
                DataverseMutationExecutor.Delete(_context, _orgService, "appactionrule", ruleGuid);

            var contextValue = command.GetAttributeValue<string>("contextvalue");
            var appId = command.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
            var publishSuffix = PublishCommandTarget(contextValue, appId);
            var readBack = ReadBackCommandEntry(cmdGuid, includeRules: true, includeChildren: false);

            var msg = willDeleteRuleRecord
                ? $"Disassociated and deleted exclusive appactionrule '{ruleGuid:D}' from command '{cmdGuid:D}'. {publishSuffix}"
                : $"Disassociated appactionrule '{ruleGuid:D}' from command '{cmdGuid:D}' (rule record preserved because it is {(isShared ? "shared with other commands" : "managed")}). {publishSuffix}";

            return Success(msg, new ManageCommandResult
            {
                Action = "delete_rule",
                Status = "success",
                CommandId = cmdGuid.ToString("D"),
                RuleId = ruleGuid.ToString("D"),
                Message = msg,
                Commands = readBack != null ? [readBack] : null,
                Rules = readBack?.Rules
            });
        }
    }
}
