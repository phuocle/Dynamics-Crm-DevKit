using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public partial class ManageCommandTool
    {
        private static readonly Regex ValidFormulaIdentifierRegex =
            new(@"^[A-Za-z_][A-Za-z0-9_.\-]{0,199}$", RegexOptions.Compiled);

        private static readonly string[] RawPowerFxIndicators =
        {
            "(", ")", ";", "=", "{", "}", "[", "]", "\"", "'", "\n", "\r",
            "&&", "||", "<>", "!=", "<=", ">=", "+", "*", "/", ","
        };

        private static readonly string[] RawPowerFxFunctionPrefixes =
        {
            "Set(", "Navigate(", "Notify(", "Patch(", "Collect(", "ClearCollect(",
            "If(", "Switch(", "ForAll(", "UpdateContext(", "Remove(", "Launch(",
            "Self.", "ThisItem.", "Selected."
        };

        internal sealed class VerifiedFormulaBinding
        {
            public Guid ComponentLibraryId { get; init; }
            public string ComponentLibraryName { get; init; }
            public string ComponentName { get; init; }
            public string FunctionName { get; init; }
        }

        private static bool IsLikelyRawPowerFxExpression(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var trimmed = value.Trim();
            if (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase)
                || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (var indicator in RawPowerFxIndicators)
            {
                if (trimmed.Contains(indicator, StringComparison.Ordinal))
                    return true;
            }

            foreach (var prefix in RawPowerFxFunctionPrefixes)
            {
                if (trimmed.Contains(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private CallToolResult ValidateFormulaReferenceName(string value, string paramName, string bindingKind)
        {
            if (string.IsNullOrWhiteSpace(value))
                return Error(
                    $"{paramName} is required when {bindingKind} type is 'formula'.",
                    $"Pass the verified Component Library reference name for {paramName} (not a raw Power Fx expression). Author Power Fx formula bodies in Power Apps Command Designer.");

            var trimmed = value.Trim();
            if (IsLikelyRawPowerFxExpression(trimmed) || !ValidFormulaIdentifierRegex.IsMatch(trimmed))
                return Error(
                    $"Invalid {paramName} '{trimmed}': raw Power Fx expressions or invalid identifier characters are not allowed in {paramName}.",
                    "OnClickEventFormulaComponentLibraryId, ComponentName, and FunctionName (and VisibilityFormula* equivalents) are references to an existing Power Apps Component Library function — never write raw Power Fx formula text into name fields. Author the Power Fx expression in Power Apps Command Designer, then bind the verified component and function reference names.");

            return null;
        }

        private CallToolResult RejectRawPowerFxPayload(string rawFormula, string paramName)
        {
            if (string.IsNullOrWhiteSpace(rawFormula))
                return null;

            return Error(
                $"Direct authoring of raw Power Fx formula bodies via '{paramName}' is not supported by the Dataverse appaction contract.",
                "appaction formula columns (OnClickEventFormulaComponentLibraryId, ComponentName, FunctionName and VisibilityFormula* equivalents) store Component Library function references, not formula source text. Author the Power Fx expression in Power Apps Command Designer, then bind the verified Component Library GUID, component name, and function name.");
        }

        private (VerifiedFormulaBinding Binding, CallToolResult Error) ValidateAndResolveFormulaBinding(
            Guid? commandAppId,
            string componentLibraryIdRaw,
            string componentNameRaw,
            string functionNameRaw,
            string rawFormulaPayload,
            string rawFormulaParamName,
            string bindingKind)
        {
            var rawErr = RejectRawPowerFxPayload(rawFormulaPayload, rawFormulaParamName);
            if (rawErr != null)
                return (null, rawErr);

            var libParamName = bindingKind == "visibility" ? "visibility_component_library_id" : "formula_component_library_id";
            var compParamName = bindingKind == "visibility" ? "visibility_component_name" : "formula_component_name";
            var fnParamName = bindingKind == "visibility" ? "visibility_function_name" : "formula_function_name";

            if (string.IsNullOrWhiteSpace(componentLibraryIdRaw))
                return (null, Error(
                    $"{libParamName} is required when {bindingKind} type is 'formula'.",
                    $"Do not set {bindingKind} to 'formula' without a verified Component Library binding. Pass {libParamName} (canvasapp GUID), {compParamName}, and {fnParamName}."));

            if (!Guid.TryParse(componentLibraryIdRaw.Trim(), out var libraryGuid) || libraryGuid == Guid.Empty)
                return (null, Error(
                    $"'{componentLibraryIdRaw.Trim()}' is not a valid {libParamName} GUID.",
                    $"Pass a valid Component Library (canvasapp) GUID in {libParamName}."));

            var compErr = ValidateFormulaReferenceName(componentNameRaw, compParamName, bindingKind);
            if (compErr != null)
                return (null, compErr);

            var fnErr = ValidateFormulaReferenceName(functionNameRaw, fnParamName, bindingKind);
            if (fnErr != null)
                return (null, fnErr);

            if (!commandAppId.HasValue || commandAppId.Value == Guid.Empty)
                return (null, Error(
                    $"Formula {bindingKind} binding requires an app-scoped command (appmoduleid).",
                    "Table-scoped or global commands cannot bind an app-scoped Component Library. Specify app_id/app_name or target an app-scoped command."));

            if (_orgService == null)
            {
                return (new VerifiedFormulaBinding
                {
                    ComponentLibraryId = libraryGuid,
                    ComponentLibraryName = libraryGuid.ToString("D"),
                    ComponentName = componentNameRaw.Trim(),
                    FunctionName = functionNameRaw.Trim()
                }, null);
            }

            var (libraryName, scopeErr) = VerifyComponentLibraryBelongsToApp(libraryGuid, commandAppId.Value, bindingKind);
            if (scopeErr != null)
                return (null, scopeErr);

            return (new VerifiedFormulaBinding
            {
                ComponentLibraryId = libraryGuid,
                ComponentLibraryName = libraryName,
                ComponentName = componentNameRaw.Trim(),
                FunctionName = functionNameRaw.Trim()
            }, null);
        }

        private (string LibraryName, CallToolResult Error) VerifyComponentLibraryBelongsToApp(
            Guid libraryId, Guid commandAppId, string bindingKind)
        {
            // Note: canvasapp does NOT have a 'uniquename' attribute in Dataverse (0x80041103); its logical unique name is 'name'.
            var canvasQuery = new QueryExpression("canvasapp")
            {
                ColumnSet = new ColumnSet("canvasappid", "name", "displayname", "canvasapptype"),
                TopCount = 1
            };
            canvasQuery.Criteria.AddCondition("canvasappid", ConditionOperator.Equal, libraryId);

            var canvasMatches = _orgService.RetrieveMultiple(canvasQuery)?.Entities;
            var libraryEntity = canvasMatches?.FirstOrDefault(e => e.Id == libraryId);
            if (libraryEntity == null)
                return (null, Error(
                    $"Component library '{libraryId:D}' was not found in canvasapp.",
                    "Verify the Component Library GUID exists in the environment and is added to the target model-driven app."));

            var canvasAppType = libraryEntity.GetAttributeValue<OptionSetValue>("canvasapptype")?.Value;
            if (canvasAppType.HasValue && canvasAppType.Value != 1)
                return (null, Error(
                    $"Canvas app '{libraryId:D}' has canvasapptype={canvasAppType.Value}, which is not a Component Library (expected canvasapptype=1).",
                    "Only verified Component Libraries (canvasapptype=1) can be bound to modern command Power Fx properties."));

            var libraryName = NullIfEmpty(libraryEntity.GetAttributeValue<string>("displayname"))
                ?? NullIfEmpty(libraryEntity.GetAttributeValue<string>("name"))
                ?? libraryId.ToString("D");

            // Resolve appmodule.appmoduleidunique if available (appmodulecomponent links via appmoduleidunique)
            var validAppKeys = new HashSet<Guid> { commandAppId };
            try
            {
                var appEntity = _orgService.Retrieve("appmodule", commandAppId, new ColumnSet("appmoduleid", "appmoduleidunique", "name"));
                if (appEntity != null)
                {
                    var uniqueId = appEntity.GetAttributeValue<Guid?>("appmoduleidunique");
                    if (uniqueId.HasValue && uniqueId.Value != Guid.Empty)
                        validAppKeys.Add(uniqueId.Value);
                }
            }
            catch
            {
                // Fall back to commandAppId matching when appmoduleidunique cannot be retrieved
            }

            // Check appmodulecomponent associations for this Component Library
            var compQuery = new QueryExpression("appmodulecomponent")
            {
                ColumnSet = new ColumnSet("appmodulecomponentid", "appmoduleidunique", "objectid", "componenttype")
            };
            compQuery.Criteria.AddCondition("objectid", ConditionOperator.Equal, libraryId);
            var appCompRows = _orgService.RetrieveMultiple(compQuery)?.Entities;

            var matchedSameApp = false;
            var otherAppIds = new List<Guid>();

            if (appCompRows != null && appCompRows.Count > 0)
            {
                foreach (var row in appCompRows)
                {
                    var rowObjectId = row.GetAttributeValue<Guid?>("objectid");
                    if (rowObjectId.HasValue && rowObjectId.Value != Guid.Empty && rowObjectId.Value != libraryId)
                        continue;

                    var rowAppId = ExtractAppGuid(row, "appmoduleidunique")
                        ?? ExtractAppGuid(row, "appmoduleid");
                    if (!rowAppId.HasValue || rowAppId.Value == Guid.Empty)
                        continue;

                    if (validAppKeys.Contains(rowAppId.Value))
                        matchedSameApp = true;
                    else
                        otherAppIds.Add(rowAppId.Value);
                }
            }
            else
            {
                // Secondary check: direct appmoduleid on canvasapp (if populated by host/fixture)
                var directAppId = ExtractAppGuid(libraryEntity, "appmoduleid");
                if (directAppId.HasValue && directAppId.Value != Guid.Empty)
                {
                    if (validAppKeys.Contains(directAppId.Value))
                        matchedSameApp = true;
                    else
                        otherAppIds.Add(directAppId.Value);
                }
            }

            if (matchedSameApp)
                return (libraryName, null);

            if (otherAppIds.Count > 0)
                return (null, Error(
                    $"Component library '{libraryName}' ({libraryId:D}) belongs to a different app ({string.Join(", ", otherAppIds.Distinct().Select(g => g.ToString("D")))}) and cannot be bound for {bindingKind} to a command in app '{commandAppId:D}'.",
                    "Binding was rejected and the existing command configuration was not modified. Bind a Component Library that belongs to the same app."));

            return (null, Error(
                $"Component library '{libraryName}' ({libraryId:D}) is not associated with app '{commandAppId:D}' (no matching appmodulecomponent link verified).",
                "Only Component Libraries verified as belonging to the same app can be bound. Add the Component Library to the app in Command Designer first."));
        }

        private static Guid? ExtractAppGuid(Entity entity, string attributeName)
        {
            if (entity == null || !entity.Contains(attributeName) || entity[attributeName] == null)
                return null;

            return entity[attributeName] switch
            {
                EntityReference er when er.Id != Guid.Empty => er.Id,
                Guid g when g != Guid.Empty => g,
                string s when Guid.TryParse(s, out var parsed) && parsed != Guid.Empty => parsed,
                _ => null
            };
        }

        private static void ApplyOnClickFormulaBinding(Entity target, VerifiedFormulaBinding binding)
        {
            target["onclickeventtype"] = new OptionSetValue(1); // Formula
            target["onclickeventformulacomponentlibraryid"] = new EntityReference("canvasapp", binding.ComponentLibraryId);
            target["onclickeventformulacomponentname"] = binding.ComponentName;
            target["onclickeventformulafunctionname"] = binding.FunctionName;
        }

        private static void ApplyVisibilityFormulaBinding(Entity target, VerifiedFormulaBinding binding)
        {
            target["visibilitytype"] = new OptionSetValue(1); // Formula
            target["visibilityformulacomponentlibraryid"] = new EntityReference("canvasapp", binding.ComponentLibraryId);
            target["visibilityformulacomponentname"] = binding.ComponentName;
            target["visibilityformulafunctionname"] = binding.FunctionName;
        }

        private CommandEntry ReadBackCommandEntry(Guid commandId, bool includeRules = false, bool includeChildren = false)
        {
            var refreshed = RetrieveAppActionOrNull(commandId);
            if (refreshed == null)
                return null;

            var entry = MapCommandEntry(refreshed);
            ResolveWebResourceNames(refreshed, entry);
            ResolveComponentLibraryNames(refreshed, entry);

            if (includeRules)
                entry.Rules = GetRulesForCommand(commandId.ToString("D"));

            if (includeChildren)
                entry.Children = GetChildCommands(commandId.ToString("D"));

            return entry;
        }

        // ── L345.1: Set Visibility (separate from onclick) ──────────────────────

        private CallToolResult HandleSetVisibility(
            string commandId,
            string visibilityType,
            string visibilityComponentLibraryId,
            string visibilityComponentName,
            string visibilityFunctionName,
            string visibilityFormula,
            string solutionName,
            string expectedVersion)
        {
            var rawErr = RejectRawPowerFxPayload(visibilityFormula, "visibility_formula");
            if (rawErr != null)
                return rawErr;

            var (resolvedSolutionUniqueName, solErr) = ResolveSolutionUniqueName(solutionName);
            if (solErr != null)
                return solErr;

            if (string.IsNullOrWhiteSpace(commandId))
                return Error("command_id is required for action='set_visibility'.",
                    "Pass the target appaction GUID.");
            if (!Guid.TryParse(commandId.Trim(), out var cmdGuid) || cmdGuid == Guid.Empty)
                return Error($"'{commandId.Trim()}' is not a valid GUID.",
                    "Pass a valid appaction GUID.");

            if (string.IsNullOrWhiteSpace(visibilityType))
                return Error("visibility_type is required for action='set_visibility'.",
                    "Valid values: 'none', 'formula', 'classic'.");

            if (!VisibilityTypeFilterMap.TryGetValue(visibilityType.Trim(), out var visTypeValue))
                return Error($"Invalid visibility_type '{visibilityType.Trim()}'.",
                    "Valid values: 'none', 'formula', 'classic'.");

            var existing = _orgService == null
                ? null
                : RetrieveAppActionOrNull(cmdGuid, "name", "buttonlabeltext", "contextvalue", "appmoduleid", "versionnumber", "ismanaged", "onclickeventtype", "visibilitytype");
            if (_orgService != null && existing == null)
                return Error($"Command '{cmdGuid:D}' not found.",
                    "Use manage_commanding(resource='command', action='list') to find valid command IDs.");

            if (existing != null && !string.IsNullOrWhiteSpace(expectedVersion))
            {
                var currentVersion = FormatVersionNumber(existing);
                if (!string.Equals(currentVersion, expectedVersion.Trim(), StringComparison.Ordinal))
                    return Error(
                        $"Concurrency conflict: command '{cmdGuid:D}' has versionnumber '{currentVersion ?? "(null)"}', expected '{expectedVersion.Trim()}'.",
                        "Reload the command via action='detail' before retrying.");
            }

            VerifiedFormulaBinding verifiedVisBinding = null;
            if (visTypeValue == 1) // Formula
            {
                var commandAppId = existing?.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
                var (binding, bindErr) = ValidateAndResolveFormulaBinding(
                    commandAppId,
                    visibilityComponentLibraryId,
                    visibilityComponentName,
                    visibilityFunctionName,
                    visibilityFormula,
                    "visibility_formula",
                    "visibility");
                if (bindErr != null)
                    return bindErr;
                verifiedVisBinding = binding;
            }

            if (_options.DryRun)
            {
                var dryMsg = $"Would set visibility_type='{VisibilityTypeMap[visTypeValue]}' on appaction '{cmdGuid:D}' without modifying onclick configuration." +
                    (resolvedSolutionUniqueName != null ? $" (solution={resolvedSolutionUniqueName})" : "");
                return DryRun(dryMsg, new ManageCommandResult
                {
                    Action = "set_visibility",
                    Status = "not_executed",
                    CommandId = cmdGuid.ToString("D"),
                    Message = "Command visibility was not modified.",
                    SolutionName = resolvedSolutionUniqueName,
                    IsAddToSolution = resolvedSolutionUniqueName != null,
                    AddToSolutionMethod = resolvedSolutionUniqueName != null ? "AddSolutionComponentRequest" : "none"
                });
            }

            // Update ONLY visibility attributes — preserve onclickeventtype and JavaScript/Formula onclick untouched.
            var updateEntity = new Entity("appaction", cmdGuid);
            if (visTypeValue == 1)
            {
                ApplyVisibilityFormulaBinding(updateEntity, verifiedVisBinding);
            }
            else
            {
                updateEntity["visibilitytype"] = new OptionSetValue(visTypeValue);
            }

            var isManaged = existing.GetAttributeValue<bool?>("ismanaged") == true;
            SolutionComponentCreateResult addResult;
            if (isManaged)
            {
                addResult = AddCommandToSolution(cmdGuid, resolvedSolutionUniqueName);
                DataverseMutationExecutor.Update(_context, _orgService, updateEntity);
            }
            else
            {
                DataverseMutationExecutor.Update(_context, _orgService, updateEntity);
                addResult = AddCommandToSolution(cmdGuid, resolvedSolutionUniqueName);
            }

            var entityLogical = existing.GetAttributeValue<string>("contextvalue");
            var appId = existing.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
            var publishSuffix = PublishCommandTarget(entityLogical, appId);

            var readBack = ReadBackCommandEntry(cmdGuid, includeRules: true, includeChildren: false);
            var cmdName = existing.GetAttributeValue<string>("name") ?? cmdGuid.ToString("D");
            var message = $"Visibility on command '{cmdName}' updated to '{VisibilityTypeMap[visTypeValue]}' (onclick preserved). {publishSuffix}" +
                FormatSolutionSuffix(resolvedSolutionUniqueName, addResult);

            return Success(message, new ManageCommandResult
            {
                Action = "set_visibility",
                Status = "success",
                CommandId = cmdGuid.ToString("D"),
                Message = message,
                TotalCount = readBack != null ? 1 : 0,
                Commands = readBack != null ? [readBack] : null,
                Rules = readBack?.Rules,
                SolutionName = resolvedSolutionUniqueName,
                IsAddToSolution = addResult?.IsAddToSolution ?? false,
                AddToSolutionMethod = addResult?.AddToSolutionMethod ?? "none",
                AddToSolutionWarning = addResult?.AddToSolutionWarning
            });
        }
    }
}
