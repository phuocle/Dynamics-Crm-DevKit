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
        // ── Create ──────────────────────────────────────────────

        private CallToolResult HandleCreate(string entityName, string location, string appId, string appName, string label, string onclickType, string jsWebResource, string jsFunction, string fontIcon, string iconWebResource, string tooltipTitle, string tooltipDescription, int sequence, bool hidden) =>
            HandleCreateScoped(entityName, location, appId, appName, label, onclickType, jsWebResource, jsFunction, fontIcon, iconWebResource, tooltipTitle, tooltipDescription, sequence, hidden, "", "");

        private CallToolResult HandleCreateScoped(string entityName, string location, string appId, string appName, string label, string onclickType, string jsWebResource, string jsFunction, string fontIcon, string iconWebResource, string tooltipTitle, string tooltipDescription, int sequence, bool hidden, string scope) =>
            HandleCreateScoped(entityName, location, appId, appName, label, onclickType, jsWebResource, jsFunction, fontIcon, iconWebResource, tooltipTitle, tooltipDescription, sequence, hidden, scope, "");

        private CallToolResult HandleCreateScoped(
            string entityName, string location, string appId, string appName, string label,
            string onclickType, string jsWebResource, string jsFunction, string fontIcon, string iconWebResource,
            string tooltipTitle, string tooltipDescription, int sequence, bool hidden, string scope,
            string solutionName, string jsParametersJson = "",
            string formulaComponentLibraryId = "", string formulaComponentName = "", string formulaFunctionName = "", string powerfxFormula = "",
            string visibilityType = "", string visibilityComponentLibraryId = "", string visibilityComponentName = "", string visibilityFunctionName = "", string visibilityFormula = "",
            string parentAppActionId = "", int buttonSequencePriority = 0)
        {
            var rawOnClickErr = RejectRawPowerFxPayload(powerfxFormula, "powerfx_formula");
            if (rawOnClickErr != null)
                return rawOnClickErr;

            var rawVisErr = RejectRawPowerFxPayload(visibilityFormula, "visibility_formula");
            if (rawVisErr != null)
                return rawVisErr;

            var (resolvedSolutionUniqueName, solErr) = ResolveSolutionUniqueName(solutionName);
            if (solErr != null)
                return solErr;

            var hasFormulaOrVisibilityInput =
                string.Equals(onclickType?.Trim(), "formula", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(formulaComponentLibraryId)
                || !string.IsNullOrWhiteSpace(formulaComponentName)
                || !string.IsNullOrWhiteSpace(formulaFunctionName)
                || !string.IsNullOrWhiteSpace(visibilityType)
                || !string.IsNullOrWhiteSpace(visibilityComponentLibraryId)
                || !string.IsNullOrWhiteSpace(visibilityComponentName)
                || !string.IsNullOrWhiteSpace(visibilityFunctionName);

            if (_options.DryRun && !hasFormulaOrVisibilityInput)
            {
                var dryMsg = "Would create an appaction command." +
                    (resolvedSolutionUniqueName != null ? $" (solution={resolvedSolutionUniqueName})" : "");
                return DryRun(dryMsg, new ManageCommandResult
                {
                    Action = "create",
                    Status = "not_executed",
                    Message = "The appaction command was not created.",
                    SolutionName = resolvedSolutionUniqueName,
                    CreateMode = resolvedSolutionUniqueName != null
                        ? SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent.ToString()
                        : SolutionComponentCreateMode.None.ToString(),
                    IsAddToSolution = resolvedSolutionUniqueName != null,
                    AddToSolutionMethod = resolvedSolutionUniqueName != null ? "AddSolutionComponentRequest" : "none"
                });
            }

            var normalizedScope = string.IsNullOrWhiteSpace(scope) ? "app" : scope.Trim().ToLowerInvariant();
            if (!ValidScopes.Contains(normalizedScope))
                return Error($"Invalid scope '{scope.Trim()}'.",
                    "Valid values: 'app' (default), 'table', 'global'.");

            if (normalizedScope == "table" && (!string.IsNullOrWhiteSpace(appId) || !string.IsNullOrWhiteSpace(appName)))
                return Error("app_id and app_name must not be specified when scope='table'.",
                    "Use scope='app' (default) to target a specific app, or omit app_id/app_name for table-scoped commands across all apps.");

            if (normalizedScope == "global" && (!string.IsNullOrWhiteSpace(entityName) || !string.IsNullOrWhiteSpace(appId) || !string.IsNullOrWhiteSpace(appName)))
                return Error("entity_name, app_id, and app_name must not be specified when scope='global'.",
                    "Global commands apply to all tables and all apps. Use scope='table' for a specific table or scope='app' for a specific app and table.");

            if (normalizedScope != "global" && string.IsNullOrWhiteSpace(entityName))
                return Error("entity_name is required for action='create'.",
                    "Pass the entity Display Name or logical name. Use inspect_metadata(resource='tables') to list available tables.");
            if (string.IsNullOrWhiteSpace(location))
                return Error("location is required for action='create'.",
                    "Pass one of: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");
            if (string.IsNullOrWhiteSpace(label))
                return Error("label is required for action='create'.",
                    "Pass the button label text in label.");

            if (!LocationFilterMap.TryGetValue(location.Trim(), out var locationValue))
                return Error($"Invalid location '{location.Trim()}'.",
                    "Valid values: 'form', 'main_grid', 'sub_grid', 'associated_grid', 'quick_form', 'global_header', 'dashboard'.");

            Guid? resolvedAppId = null;
            if (normalizedScope == "app")
            {
                resolvedAppId = ResolveAppId(appId, appName, out var appResolveError);
                if (resolvedAppId == null)
                    return Error((appResolveError ?? "Could not resolve app.").Split("\r\n")[0],
                        "Pass app_id (app module GUID) or app_name. Use manage_ui(resource='app', action='list') to discover apps.");
            }

            var onclickTypeValue = 0;
            if (!string.IsNullOrWhiteSpace(onclickType))
            {
                if (!ActionTypeFilterMap.TryGetValue(onclickType.Trim(), out onclickTypeValue))
                    return Error($"Invalid onclick_type '{onclickType.Trim()}'.",
                        "Valid values: 'none', 'javascript', 'formula'.");
            }

            VerifiedFormulaBinding verifiedOnClickFormula = null;
            if (onclickTypeValue == 1)
            {
                var (binding, bindErr) = ValidateAndResolveFormulaBinding(
                    resolvedAppId,
                    formulaComponentLibraryId,
                    formulaComponentName,
                    formulaFunctionName,
                    powerfxFormula,
                    "powerfx_formula",
                    "onclick");
                if (bindErr != null)
                    return bindErr;
                verifiedOnClickFormula = binding;
            }

            int? visibilityTypeValue = null;
            VerifiedFormulaBinding verifiedVisibilityFormula = null;
            if (!string.IsNullOrWhiteSpace(visibilityType))
            {
                if (!VisibilityTypeFilterMap.TryGetValue(visibilityType.Trim(), out var parsedVisType))
                    return Error($"Invalid visibility_type '{visibilityType.Trim()}'.",
                        "Valid values: 'none', 'formula', 'classic'.");
                visibilityTypeValue = parsedVisType;
            }
            else if (!string.IsNullOrWhiteSpace(visibilityComponentLibraryId)
                || !string.IsNullOrWhiteSpace(visibilityComponentName)
                || !string.IsNullOrWhiteSpace(visibilityFunctionName))
            {
                visibilityTypeValue = 1; // Formula
            }

            if (visibilityTypeValue == 1)
            {
                var (visBinding, visErr) = ValidateAndResolveFormulaBinding(
                    resolvedAppId,
                    visibilityComponentLibraryId,
                    visibilityComponentName,
                    visibilityFunctionName,
                    visibilityFormula,
                    "visibility_formula",
                    "visibility");
                if (visErr != null)
                    return visErr;
                verifiedVisibilityFormula = visBinding;
            }

            if (_options.DryRun)
            {
                var dryMsg = "Would create an appaction command" +
                    (verifiedOnClickFormula != null ? $" with Power Fx onclick binding '{verifiedOnClickFormula.ComponentName}.{verifiedOnClickFormula.FunctionName}'" : "") +
                    (verifiedVisibilityFormula != null ? $" and Power Fx visibility binding '{verifiedVisibilityFormula.ComponentName}.{verifiedVisibilityFormula.FunctionName}'" : "") +
                    "." +
                    (resolvedSolutionUniqueName != null ? $" (solution={resolvedSolutionUniqueName})" : "");
                return DryRun(dryMsg, new ManageCommandResult
                {
                    Action = "create",
                    Status = "not_executed",
                    Message = "The appaction command was not created.",
                    SolutionName = resolvedSolutionUniqueName,
                    CreateMode = resolvedSolutionUniqueName != null
                        ? SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent.ToString()
                        : SolutionComponentCreateMode.None.ToString(),
                    IsAddToSolution = resolvedSolutionUniqueName != null,
                    AddToSolutionMethod = resolvedSolutionUniqueName != null ? "AddSolutionComponentRequest" : "none"
                });
            }

            string createEntityLogical = null;
            Guid? createEntityId = null;
            if (normalizedScope != "global")
            {
                var (resolvedLogical, createEntityError) = ResolveEntityLogicalName(entityName);
                if (createEntityError != null)
                    return Error(createEntityError.Split("\r\n")[0],
                        "Use inspect_metadata(resource='tables') to list available tables.");
                createEntityLogical = resolvedLogical;
                createEntityId = ResolveEntityId(createEntityLogical);
            }

            var createAppUniqueName = resolvedAppId.HasValue ? ResolveAppUniqueName(resolvedAppId.Value) : "global";
            var createPublisherPrefix = ResolvePublisherPrefix(createEntityLogical);
            var createSafeLabel = SanitizeLabelForUniqueName(label);
            var createLocationPrefix = LocationOobNamePrefix(locationValue);
            var entityToken = normalizedScope == "global" ? "all" : createEntityLogical;
            var createName = $"{createPublisherPrefix}.{entityToken}.{createSafeLabel}.{createLocationPrefix}.Button";
            var createUniqueName = $"{createPublisherPrefix}__{createName}!{createAppUniqueName}!{entityToken}!{locationValue}";

            var entity = new Entity("appaction");
            entity["name"] = createName;
            entity["uniquename"] = createUniqueName;
            if (normalizedScope == "global")
            {
                entity["context"] = new OptionSetValue(0); // All (Global)
            }
            else
            {
                entity["context"] = new OptionSetValue(1); // Entity
                entity["contextvalue"] = createEntityLogical;
                if (createEntityId.HasValue)
                    entity["contextentity"] = new EntityReference("entity", createEntityId.Value);
            }
            entity["location"] = new OptionSetValue(locationValue);
            entity["buttonlabeltext"] = label.Trim();
            entity["onclickeventtype"] = new OptionSetValue(onclickTypeValue);
            if (resolvedAppId.HasValue)
                entity["appmoduleid"] = new EntityReference("appmodule", resolvedAppId.Value);
            entity["type"] = new OptionSetValue(0); // Standard
            entity["sequence"] = sequence > 0 ? (decimal)sequence : (decimal)100;
            if (buttonSequencePriority > 0)
                entity["buttonsequencepriority"] = buttonSequencePriority;
            if (!string.IsNullOrWhiteSpace(parentAppActionId))
            {
                if (!Guid.TryParse(parentAppActionId.Trim(), out var parsedParentId) || parsedParentId == Guid.Empty)
                    return Error($"'{parentAppActionId.Trim()}' is not a valid parent_appaction_id GUID.");
                entity["parentappactionid"] = new EntityReference("appaction", parsedParentId);
            }
            entity["hidden"] = hidden;
            entity["isdisabled"] = false;
            entity["origin"] = new OptionSetValue(0); // Default (custom)

            if (!string.IsNullOrWhiteSpace(fontIcon))
                entity["fonticon"] = NormalizeFontIcon(fontIcon.Trim());

            if (!string.IsNullOrWhiteSpace(iconWebResource))
            {
                var iconWrId = ResolveWebResourceId(iconWebResource.Trim());
                if (iconWrId == null)
                    return Error($"Icon web resource '{iconWebResource.Trim()}' not found.",
                        "Use manage_assets(resource='webresource', action='list') to find valid web resource names.");
                entity["iconwebresourceid"] = new EntityReference("webresource", iconWrId.Value);
            }

            if (!string.IsNullOrWhiteSpace(tooltipTitle))
                entity["buttontooltiptitle"] = tooltipTitle.Trim();

            if (!string.IsNullOrWhiteSpace(tooltipDescription))
                entity["buttontooltipdescription"] = tooltipDescription.Trim();

            if (onclickTypeValue == 1 && verifiedOnClickFormula != null) // Formula
            {
                ApplyOnClickFormulaBinding(entity, verifiedOnClickFormula);
            }
            else if (onclickTypeValue == 2) // JavaScript
            {
                if (!string.IsNullOrWhiteSpace(jsWebResource))
                {
                    var wrId = ResolveWebResourceId(jsWebResource.Trim());
                    if (wrId == null)
                        return Error($"Web resource '{jsWebResource.Trim()}' not found.",
                            "Use manage_assets(resource='webresource', action='list') to find valid web resource names.");
                    entity["onclickeventjavascriptwebresourceid"] = new EntityReference("webresource", wrId.Value);
                }
                if (!string.IsNullOrWhiteSpace(jsFunction))
                    entity["onclickeventjavascriptfunctionname"] = jsFunction.Trim();

                var (resolvedParams, paramErr) = ResolveModernJavaScriptParametersJson(jsParametersJson, locationValue);
                if (paramErr != null)
                    return Error(paramErr, "Pass javascript_parameters as a JSON array of CrmParameter strings or typed static objects.");
                if (resolvedParams != null)
                    entity["onclickeventjavascriptparameters"] = resolvedParams;
            }

            if (visibilityTypeValue.HasValue)
            {
                if (visibilityTypeValue.Value == 1 && verifiedVisibilityFormula != null)
                    ApplyVisibilityFormulaBinding(entity, verifiedVisibilityFormula);
                else
                    entity["visibilitytype"] = new OptionSetValue(visibilityTypeValue.Value);
            }

            var newId = DataverseMutationExecutor.Create(_context, _orgService, entity);

            var addResult = AddCommandToSolution(newId, resolvedSolutionUniqueName);

            var createPublishNote = PublishCommandTarget(createEntityLogical, resolvedAppId);
            var readBack = hasFormulaOrVisibilityInput ? ReadBackCommandEntry(newId, includeRules: false, includeChildren: false) : null;

            var successMsg = normalizedScope switch
            {
                "global" => PublishHelper.IsPublishSuppressed
                    ? $"Global command '{label.Trim()}' created successfully ({LocationMap[locationValue]}). {createPublishNote}"
                    : $"Global command '{label.Trim()}' created successfully ({LocationMap[locationValue]}) and global command bar published.",
                "table" => PublishHelper.IsPublishSuppressed
                    ? $"Table-scoped command '{label.Trim()}' created successfully on {entityName.Trim()} ({LocationMap[locationValue]}) across all apps. {createPublishNote}"
                    : $"Table-scoped command '{label.Trim()}' created successfully on {entityName.Trim()} ({LocationMap[locationValue]}) across all apps and entity published.",
                _ => PublishHelper.IsPublishSuppressed
                    ? $"Command '{label.Trim()}' created successfully on {entityName.Trim()} ({LocationMap[locationValue]}). {createPublishNote}"
                    : $"Command '{label.Trim()}' created successfully on {entityName.Trim()} ({LocationMap[locationValue]}) and entity published."
            };

            successMsg += FormatSolutionSuffix(resolvedSolutionUniqueName, addResult);

            var structured = new ManageCommandResult
            {
                Action = "create",
                Status = "success",
                CommandId = newId.ToString(),
                Message = successMsg,
                TotalCount = readBack != null ? 1 : 0,
                Commands = readBack != null ? [readBack] : null,
                SolutionName = resolvedSolutionUniqueName,
                CreateMode = resolvedSolutionUniqueName != null
                    ? SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent.ToString()
                    : SolutionComponentCreateMode.None.ToString(),
                IsAddToSolution = addResult?.IsAddToSolution ?? false,
                AddToSolutionMethod = addResult?.AddToSolutionMethod ?? "none",
                AddToSolutionWarning = addResult?.AddToSolutionWarning
            };

            return Success(structured.Message, structured);
        }

        // ── Update ──────────────────────────────────────────────

        private CallToolResult HandleUpdate(string commandId, string label, string onclickType, string jsWebResource, string jsFunction, string fontIcon, string iconWebResource, string tooltipTitle, string tooltipDescription, int sequence, string expectedVersion = "", string jsParametersJson = "") =>
            HandleUpdateWithSolution(commandId, label, onclickType, jsWebResource, jsFunction, fontIcon, iconWebResource, tooltipTitle, tooltipDescription, sequence, "", expectedVersion, jsParametersJson);

        private CallToolResult HandleUpdateWithSolution(
            string commandId, string label, string onclickType, string jsWebResource, string jsFunction,
            string fontIcon, string iconWebResource, string tooltipTitle, string tooltipDescription, int sequence,
            string solutionName, string expectedVersion = "", string jsParametersJson = "",
            string formulaComponentLibraryId = "", string formulaComponentName = "", string formulaFunctionName = "", string powerfxFormula = "",
            string visibilityType = "", string visibilityComponentLibraryId = "", string visibilityComponentName = "", string visibilityFunctionName = "", string visibilityFormula = "",
            int buttonSequencePriority = 0)
        {
            var rawOnClickErr = RejectRawPowerFxPayload(powerfxFormula, "powerfx_formula");
            if (rawOnClickErr != null)
                return rawOnClickErr;

            var rawVisErr = RejectRawPowerFxPayload(visibilityFormula, "visibility_formula");
            if (rawVisErr != null)
                return rawVisErr;

            var (resolvedSolutionUniqueName, solErr) = ResolveSolutionUniqueName(solutionName);
            if (solErr != null)
                return solErr;

            var hasFormulaOrVisibilityInput =
                string.Equals(onclickType?.Trim(), "formula", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(formulaComponentLibraryId)
                || !string.IsNullOrWhiteSpace(formulaComponentName)
                || !string.IsNullOrWhiteSpace(formulaFunctionName)
                || !string.IsNullOrWhiteSpace(visibilityType)
                || !string.IsNullOrWhiteSpace(visibilityComponentLibraryId)
                || !string.IsNullOrWhiteSpace(visibilityComponentName)
                || !string.IsNullOrWhiteSpace(visibilityFunctionName);

            if (_options.DryRun && !hasFormulaOrVisibilityInput)
            {
                var dryMsg = $"Would update appaction command '{commandId}'." +
                    (resolvedSolutionUniqueName != null ? $" (solution={resolvedSolutionUniqueName})" : "");
                return DryRun(dryMsg, new ManageCommandResult
                {
                    Action = "update",
                    Status = "not_executed",
                    CommandId = commandId,
                    Message = "The appaction command was not updated.",
                    SolutionName = resolvedSolutionUniqueName,
                    IsAddToSolution = resolvedSolutionUniqueName != null,
                    AddToSolutionMethod = resolvedSolutionUniqueName != null ? "AddSolutionComponentRequest" : "none"
                });
            }

            if (string.IsNullOrWhiteSpace(commandId))
                return Error("command_id is required for action='update'.",
                    "Pass the target appaction GUID. Use manage_commanding(resource='command', action='list') to find command IDs.");
            if (!Guid.TryParse(commandId.Trim(), out var cmdGuid))
                return Error($"'{commandId.Trim()}' is not a valid GUID.",
                    "Pass an appaction GUID. Use manage_commanding(resource='command', action='list') to find command IDs.");

            var existing = RetrieveAppActionOrNull(cmdGuid, "name", "buttonlabeltext", "contextvalue", "appmoduleid", "versionnumber", "ismanaged");
            if (existing == null)
                return Error($"Command '{commandId.Trim()}' not found.",
                    "Use manage_commanding(resource='command', action='list') to find valid command IDs.");

            if (!string.IsNullOrWhiteSpace(expectedVersion))
            {
                var currentVersion = existing.GetAttributeValue<long?>("versionnumber")?.ToString()
                    ?? existing.GetAttributeValue<string>("versionnumber");
                if (!string.Equals(currentVersion, expectedVersion.Trim(), StringComparison.Ordinal))
                {
                    return Error(
                        $"Concurrency conflict: command '{cmdGuid:D}' has versionnumber '{currentVersion ?? "(null)"}', expected '{expectedVersion.Trim()}'.",
                        "Reload the command via action='detail' to inspect the latest changes before retrying.");
                }
            }

            var entity = new Entity("appaction", cmdGuid);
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

            var existingAppId = existing.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
            var wantsOnClickFormula = string.Equals(onclickType?.Trim(), "formula", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(formulaComponentLibraryId)
                || !string.IsNullOrWhiteSpace(formulaComponentName)
                || !string.IsNullOrWhiteSpace(formulaFunctionName);

            if (wantsOnClickFormula)
            {
                var (binding, bindErr) = ValidateAndResolveFormulaBinding(
                    existingAppId,
                    formulaComponentLibraryId,
                    formulaComponentName,
                    formulaFunctionName,
                    powerfxFormula,
                    "powerfx_formula",
                    "onclick");
                if (bindErr != null)
                    return bindErr;

                ApplyOnClickFormulaBinding(entity, binding);
                changes.Add($"onclickType='formula'({binding.ComponentName}.{binding.FunctionName})");
            }
            else if (!string.IsNullOrWhiteSpace(onclickType))
            {
                if (!ActionTypeFilterMap.TryGetValue(onclickType.Trim(), out var onclickValue))
                    return Error($"Invalid onclick_type '{onclickType.Trim()}'.",
                        "Valid values: 'none', 'javascript', 'formula'.");
                entity["onclickeventtype"] = new OptionSetValue(onclickValue);
                changes.Add($"onclickType='{onclickType.Trim()}'");
            }

            var wantsVisibilityFormula = string.Equals(visibilityType?.Trim(), "formula", StringComparison.OrdinalIgnoreCase)
                || (string.IsNullOrWhiteSpace(visibilityType)
                    && (!string.IsNullOrWhiteSpace(visibilityComponentLibraryId)
                        || !string.IsNullOrWhiteSpace(visibilityComponentName)
                        || !string.IsNullOrWhiteSpace(visibilityFunctionName)));

            if (wantsVisibilityFormula)
            {
                var (visBinding, visErr) = ValidateAndResolveFormulaBinding(
                    existingAppId,
                    visibilityComponentLibraryId,
                    visibilityComponentName,
                    visibilityFunctionName,
                    visibilityFormula,
                    "visibility_formula",
                    "visibility");
                if (visErr != null)
                    return visErr;

                ApplyVisibilityFormulaBinding(entity, visBinding);
                changes.Add($"visibilityType='formula'({visBinding.ComponentName}.{visBinding.FunctionName})");
            }
            else if (!string.IsNullOrWhiteSpace(visibilityType))
            {
                if (!VisibilityTypeFilterMap.TryGetValue(visibilityType.Trim(), out var visTypeVal))
                    return Error($"Invalid visibility_type '{visibilityType.Trim()}'.",
                        "Valid values: 'none', 'formula', 'classic'.");
                entity["visibilitytype"] = new OptionSetValue(visTypeVal);
                changes.Add($"visibilityType='{VisibilityTypeMap[visTypeVal]}'");
            }

            if (!string.IsNullOrWhiteSpace(jsWebResource))
            {
                var wrId = ResolveWebResourceId(jsWebResource.Trim());
                if (wrId == null)
                    return Error($"Web resource '{jsWebResource.Trim()}' not found.",
                        "Use manage_assets(resource='webresource', action='list') to find valid web resource names.");
                entity["onclickeventjavascriptwebresourceid"] = new EntityReference("webresource", wrId.Value);
                changes.Add($"jsWebResource='{jsWebResource.Trim()}'");
            }

            if (!string.IsNullOrWhiteSpace(jsFunction))
            {
                entity["onclickeventjavascriptfunctionname"] = jsFunction.Trim();
                changes.Add($"jsFunction='{jsFunction.Trim()}'");
            }

            if (!string.IsNullOrWhiteSpace(jsParametersJson))
            {
                var (resolvedParams, paramErr) = ResolveModernJavaScriptParametersJson(jsParametersJson, defaultLocationValue: null);
                if (paramErr != null)
                    return Error(paramErr, "Pass javascript_parameters as a JSON array of CrmParameter strings or typed static objects.");
                entity["onclickeventjavascriptparameters"] = resolvedParams;
                changes.Add("jsParameters");
            }

            if (!string.IsNullOrWhiteSpace(fontIcon))
            {
                if (fontIcon.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    entity["fonticon"] = null;
                    changes.Add("fontIcon=cleared");
                }
                else
                {
                    entity["fonticon"] = NormalizeFontIcon(fontIcon.Trim());
                    changes.Add($"fontIcon='{fontIcon.Trim()}'");
                }
            }

            if (!string.IsNullOrWhiteSpace(iconWebResource))
            {
                if (iconWebResource.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    entity["iconwebresourceid"] = null;
                    changes.Add("iconWebResource=cleared");
                }
                else
                {
                    var iconWrId = ResolveWebResourceId(iconWebResource.Trim());
                    if (iconWrId == null)
                        return Error($"Icon web resource '{iconWebResource.Trim()}' not found.",
                            "Use manage_assets(resource='webresource', action='list') to find valid web resource names.");
                    entity["iconwebresourceid"] = new EntityReference("webresource", iconWrId.Value);
                    changes.Add($"iconWebResource='{iconWebResource.Trim()}'");
                }
            }

            if (!string.IsNullOrWhiteSpace(tooltipTitle))
            {
                entity["buttontooltiptitle"] = tooltipTitle.Trim();
                changes.Add($"tooltipTitle='{tooltipTitle.Trim()}'");
            }

            if (!string.IsNullOrWhiteSpace(tooltipDescription))
            {
                entity["buttontooltipdescription"] = tooltipDescription.Trim();
                changes.Add($"tooltipDescription='{tooltipDescription.Trim()}'");
            }

            if (changes.Count == 0)
                return Error("No fields to update.",
                    "Provide at least one field to change (label, sequence, button_sequence_priority, onclick_type, formula_component_library_id, visibility_type, javascript_webresource, javascript_function, font_icon, icon_webresource, tooltip_title, tooltip_description). Use action='hide'/'show' to toggle hidden state.");

            if (_options.DryRun)
            {
                var dryMsg = $"Would update appaction command '{commandId}': {string.Join(", ", changes)}." +
                    (resolvedSolutionUniqueName != null ? $" (solution={resolvedSolutionUniqueName})" : "");
                return DryRun(dryMsg, new ManageCommandResult
                {
                    Action = "update",
                    Status = "not_executed",
                    CommandId = commandId,
                    Message = "The appaction command was not updated.",
                    SolutionName = resolvedSolutionUniqueName,
                    IsAddToSolution = resolvedSolutionUniqueName != null,
                    AddToSolutionMethod = resolvedSolutionUniqueName != null ? "AddSolutionComponentRequest" : "none"
                });
            }

            var isManaged = existing.GetAttributeValue<bool?>("ismanaged") == true;
            SolutionComponentCreateResult addResult;
            if (isManaged)
            {
                // For managed commands, register in the target unmanaged solution BEFORE updating
                // so Dataverse attaches the Active layer cleanly to the solution.
                addResult = AddCommandToSolution(cmdGuid, resolvedSolutionUniqueName);
                DataverseMutationExecutor.Update(_context, _orgService, entity);
            }
            else
            {
                DataverseMutationExecutor.Update(_context, _orgService, entity);
                addResult = AddCommandToSolution(cmdGuid, resolvedSolutionUniqueName);
            }
            var updateEntityLogical = existing.GetAttributeValue<string>("contextvalue");
            var updateAppId = existing.GetAttributeValue<EntityReference>("appmoduleid")?.Id;
            var publishSuffix = PublishCommandTarget(updateEntityLogical, updateAppId);
            var readBack = hasFormulaOrVisibilityInput ? ReadBackCommandEntry(cmdGuid, includeRules: true, includeChildren: false) : null;

            var commandName = existing.GetAttributeValue<string>("name") ?? commandId.Trim();
            var message = $"Command '{commandName}' updated: {string.Join(", ", changes)}. {publishSuffix}" +
                FormatSolutionSuffix(resolvedSolutionUniqueName, addResult);

            var structured = new ManageCommandResult
            {
                Action = "update",
                Status = "success",
                CommandId = commandId.Trim(),
                Message = message,
                TotalCount = readBack != null ? 1 : 0,
                Commands = readBack != null ? [readBack] : null,
                Rules = readBack?.Rules,
                SolutionName = resolvedSolutionUniqueName,
                IsAddToSolution = addResult?.IsAddToSolution ?? false,
                AddToSolutionMethod = addResult?.AddToSolutionMethod ?? "none",
                AddToSolutionWarning = addResult?.AddToSolutionWarning
            };

            return Success(message, structured);
        }
    }
}
