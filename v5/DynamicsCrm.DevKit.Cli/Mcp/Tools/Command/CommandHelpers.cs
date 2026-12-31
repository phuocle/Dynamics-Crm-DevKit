using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Command;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public partial class ManageCommandTool
    {
        // ── Flyout helpers ──────────────────────────────────────

        private (string error, string itemId) CreateFlyoutItem(
            string entityLogical, int locationValue, Guid appModuleId, string appUniqueName,
            string publisherPrefix, Guid? entityId, Guid groupId,
            string flyoutSafeLabel, string locPrefix,
            string itemLabel, string onclickType, string jsWebResource, string jsFunction, int itemSeq) =>
            CreateFlyoutItemWithParameters(entityLogical, locationValue, appModuleId, appUniqueName,
                publisherPrefix, entityId, groupId, flyoutSafeLabel, locPrefix,
                itemLabel, onclickType, jsWebResource, jsFunction, itemSeq, "");

        private (string error, string itemId) CreateFlyoutItemWithParameters(
            string entityLogical, int locationValue, Guid appModuleId, string appUniqueName,
            string publisherPrefix, Guid? entityId, Guid groupId,
            string flyoutSafeLabel, string locPrefix,
            string itemLabel, string onclickType, string jsWebResource, string jsFunction, int itemSeq,
            string jsParametersJson)
        {
            var onclickValue = 0;
            if (!string.IsNullOrWhiteSpace(onclickType))
            {
                if (!ActionTypeFilterMap.TryGetValue(onclickType.Trim(), out onclickValue))
                    return ($"Invalid onclick_type '{onclickType.Trim()}'. Use 'none', 'javascript', or 'formula'.", null);
            }

            var safeItemLabel = SanitizeLabelForUniqueName(itemLabel);
            var itemName = $"{publisherPrefix}.{entityLogical}.{flyoutSafeLabel}.{locPrefix}.{safeItemLabel}.Button";
            var itemUniqueName = $"{publisherPrefix}__{itemName}!{appUniqueName}!{entityLogical}!{locationValue}";

            var itemEntity = new Entity("appaction");
            itemEntity["name"] = itemName;
            itemEntity["uniquename"] = itemUniqueName;
            itemEntity["context"] = new OptionSetValue(1);
            itemEntity["contextvalue"] = entityLogical;
            if (entityId.HasValue)
                itemEntity["contextentity"] = new EntityReference("entity", entityId.Value);
            itemEntity["location"] = new OptionSetValue(locationValue);
            itemEntity["buttonlabeltext"] = itemLabel.Trim();
            itemEntity["type"] = new OptionSetValue(0); // Standard Button
            itemEntity["onclickeventtype"] = new OptionSetValue(onclickValue);
            itemEntity["appmoduleid"] = new EntityReference("appmodule", appModuleId);
            itemEntity["sequence"] = (decimal)itemSeq;
            itemEntity["hidden"] = false;
            itemEntity["isdisabled"] = false;
            itemEntity["origin"] = new OptionSetValue(0);
            itemEntity["parentappactionid"] = new EntityReference("appaction", groupId);

            if (onclickValue == 2) // JavaScript
            {
                if (!string.IsNullOrWhiteSpace(jsWebResource))
                {
                    var wrId = ResolveWebResourceId(jsWebResource.Trim());
                    if (wrId == null)
                        return ($"Web resource '{jsWebResource.Trim()}' not found.", null);
                    itemEntity["onclickeventjavascriptwebresourceid"] = new EntityReference("webresource", wrId.Value);
                }
                if (!string.IsNullOrWhiteSpace(jsFunction))
                    itemEntity["onclickeventjavascriptfunctionname"] = jsFunction.Trim();

                var (resolvedParams, paramErr) = ResolveModernJavaScriptParametersJson(jsParametersJson, locationValue);
                if (paramErr != null)
                    return (paramErr, null);
                if (resolvedParams != null)
                    itemEntity["onclickeventjavascriptparameters"] = resolvedParams;
            }

            var newId = DataverseMutationExecutor.Create(_context, _orgService, itemEntity);
            return (null, newId.ToString());
        }

        internal static string SanitizeLabelForUniqueName(string label)
        {
            if (string.IsNullOrWhiteSpace(label))
                return "Cmd";

            var decomposed = label.Trim().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (var ch in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                    continue;
                var mapped = ch switch
                {
                    '\u0110' => 'D',
                    '\u0111' => 'd',
                    _ => ch
                };
                if ((mapped >= 'A' && mapped <= 'Z') || (mapped >= 'a' && mapped <= 'z') || (mapped >= '0' && mapped <= '9') || mapped == '_')
                    sb.Append(mapped);
            }
            return sb.Length > 0 ? sb.ToString() : "Cmd";
        }

        internal static (string Json, string Error) ResolveModernJavaScriptParametersJson(string jsParametersJson, int? defaultLocationValue)
        {
            List<CommandParameterSpec> specs;
            if (!string.IsNullOrWhiteSpace(jsParametersJson))
            {
                var (parsed, parseErr) = CommandParameterBuilder.ParseJson(jsParametersJson);
                if (parseErr != null || parsed == null)
                    return (null, parseErr ?? "Invalid javascript_parameters.");
                specs = parsed;
            }
            else if (defaultLocationValue.HasValue)
            {
                var defaults = CommandParameterBuilder.DefaultForLocation(defaultLocationValue.Value);
                if (defaults == null)
                    return (null, null);
                specs = defaults;
            }
            else
            {
                return (null, null);
            }

            return CommandParameterBuilder.ToModernAppActionJson(specs);
        }

        private Guid? FindFlyoutGroup(Guid flyoutDropdownId)
        {
            var fetchXml = $@"<fetch top='1'>
  <entity name='appaction'>
    <attribute name='appactionid'/>
    <filter>
      <condition attribute='parentappactionid' operator='eq' value='{flyoutDropdownId}'/>
      <condition attribute='type' operator='eq' value='3'/>
      <condition attribute='statecode' operator='eq' value='0'/>
    </filter>
    <order attribute='sequence'/>
  </entity>
</fetch>";
            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            return result.Entities.Count > 0 ? result.Entities[0].Id : (Guid?)null;
        }

        private int CountFlyoutItems(Guid flyoutDropdownId)
        {
            // Count Standard Button descendants (children of the Group which is child of Dropdown)
            var fetchXml = $@"<fetch aggregate='true'>
  <entity name='appaction'>
    <attribute name='appactionid' alias='cnt' aggregate='count'/>
    <filter>
      <condition attribute='type' operator='eq' value='0'/>
      <condition attribute='statecode' operator='eq' value='0'/>
    </filter>
    <link-entity name='appaction' from='appactionid' to='parentappactionid' alias='grp'>
      <filter>
        <condition attribute='parentappactionid' operator='eq' value='{flyoutDropdownId}'/>
        <condition attribute='type' operator='eq' value='3'/>
      </filter>
    </link-entity>
  </entity>
</fetch>";
            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            if (result.Entities.Count > 0)
            {
                var val = result.Entities[0].GetAttributeValue<AliasedValue>("cnt");
                return val != null ? Convert.ToInt32(val.Value) : 0;
            }
            return 0;
        }

        private static string DeriveFlyoutSafeLabel(string flyoutName, string publisherPrefix, string entityLogical, string locPrefix)
        {
            // Pattern: {prefix}.{entity}.{safeLabel}.{locPrefix}.Dropdown
            var strip = $"{publisherPrefix}.{entityLogical}.";
            var suffix = $".{locPrefix}.Dropdown";
            if (flyoutName.StartsWith(strip, StringComparison.OrdinalIgnoreCase) &&
                flyoutName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return flyoutName.Substring(strip.Length, flyoutName.Length - strip.Length - suffix.Length);
            }
            // Fallback: use everything after last dot before .Dropdown
            var parts = flyoutName.Split('.');
            return parts.Length >= 2 ? parts[parts.Length - 2] : flyoutName.Replace(" ", "");
        }

        private static string GetJsonString(JsonElement el, string key)
        {
            if (el.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString() ?? "";
            return "";
        }

        private static int GetJsonInt(JsonElement el, string key, int fallback)
        {
            if (el.TryGetProperty(key, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var num))
                    return num;
                if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out var parsed))
                    return parsed;
            }
            return fallback;
        }

        // ── Resolution helpers ──────────────────────────────────

        private Guid? ResolveAppId(string appId, string appName, out string errorMessage)
        {
            errorMessage = null;

            if (!string.IsNullOrWhiteSpace(appId))
            {
                if (Guid.TryParse(appId.Trim(), out var parsed))
                    return parsed;
                errorMessage = $"'{appId.Trim()}' is not a valid app_id GUID.";
                return null;
            }

            if (string.IsNullOrWhiteSpace(appName))
            {
                errorMessage = "app_id or app_name is required. Provide the exact app name or GUID.";
                return null;
            }

            var result = DisplayNameFirstResolver.ResolveApp(_orgService, appName.Trim(), "manage_commanding(resource='command')", readDraft: true);
            if (!result.IsSuccess && result.Status == ResolveStatus.Error)
                result = DisplayNameFirstResolver.ResolveApp(_orgService, appName.Trim(), "manage_commanding(resource='command')", readDraft: false);
            if (result.IsSuccess)
                return result.Value.Id;

            errorMessage = $"app_name '{appName.Trim()}': {result.Error}";
            return null;
        }

        private Guid? ResolveWebResourceId(string nameOrGuid)
        {
            if (Guid.TryParse(nameOrGuid, out var parsed))
                return parsed;

            var result = DisplayNameFirstResolver.ResolveWebResource(_orgService, nameOrGuid, "manage_commanding(resource='command')");
            if (!result.IsSuccess)
                throw new InvalidOperationException($"web_resource '{nameOrGuid}': {result.Error}");

            return result.Value.Id;
        }

        // ── Shared helpers ──────────────────────────────────────────────

        private List<CommandRuleEntry> GetRulesForCommand(string commandId)
        {
            var fetchXml = $@"<fetch>
  <entity name='appactionrule'>
    <attribute name='appactionruleid'/>
    <attribute name='name'/>
    <attribute name='uniquename'/>
    <attribute name='type'/>
    <attribute name='definition'/>
    <attribute name='contextvalue'/>
    <link-entity name='{ClassicRulesRelationship}' from='appactionruleid' to='appactionruleid' intersect='true'>
      <filter>
        <condition attribute='appactionid' operator='eq' value='{EscapeXml(commandId)}'/>
      </filter>
    </link-entity>
    <order attribute='name'/>
  </entity>
</fetch>";

            try
            {
                var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
                return result.Entities.Select(e =>
                {
                    var typeValue = e.GetAttributeValue<OptionSetValue>("type")?.Value;
                    return new CommandRuleEntry
                    {
                        RuleId = e.Id.ToString(),
                        Name = e.GetAttributeValue<string>("name") ?? "",
                        UniqueName = NullIfEmpty(e.GetAttributeValue<string>("uniquename")),
                        RuleType = typeValue == 0 ? "EnableRule" : typeValue == 1 ? "DisplayRule" : "Unknown",
                        Definition = NullIfEmpty(e.GetAttributeValue<string>("definition")),
                        ContextValue = NullIfEmpty(e.GetAttributeValue<string>("contextvalue"))
                    };
                }).ToList();
            }
            catch (Exception ex) when (!IsAuthOrPermissionError(ex))
            {
                // Some orgs reject appactionrule intersect queries; degrade gracefully instead of failing list/detail.
                return [];
            }
        }

        private static bool IsAuthOrPermissionError(Exception ex)
        {
            if (ex is UnauthorizedAccessException || ex is System.ServiceModel.Security.SecurityAccessDeniedException)
                return true;

            if (ex is System.ServiceModel.FaultException<OrganizationServiceFault> fault)
            {
                var code = fault.Detail?.ErrorCode ?? 0;
                // 0x80040220 (PrivilegeDenied), 0x80040222 (AccessDenied), 0x80040256 (InsufficientPermissions)
                if (code is unchecked((int)0x80040220) or unchecked((int)0x80040222) or unchecked((int)0x80040256))
                    return true;
            }

            var msg = ex.Message ?? string.Empty;
            return msg.Contains("401", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("403", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("Forbidden", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("prvRead", StringComparison.OrdinalIgnoreCase);
        }

        private List<CommandChildEntry> GetChildCommands(string parentCommandId)
        {
            var directFetch = $@"<fetch>
  <entity name='appaction'>
    <attribute name='appactionid'/>
    <attribute name='name'/>
    <attribute name='uniquename'/>
    <attribute name='buttonlabeltext'/>
    <attribute name='type'/>
    <attribute name='onclickeventtype'/>
    <attribute name='onclickeventjavascriptfunctionname'/>
    <attribute name='sequence'/>
    <attribute name='hidden'/>
    <attribute name='isdisabled'/>
    <filter>
      <condition attribute='parentappactionid' operator='eq' value='{EscapeXml(parentCommandId)}'/>
      <condition attribute='statecode' operator='eq' value='0'/>
    </filter>
    <order attribute='sequence'/>
  </entity>
</fetch>";

                var directResult = _orgService.RetrieveMultiple(new FetchExpression(directFetch));
                var items = new List<CommandChildEntry>();

                foreach (var e in directResult.Entities)
                {
                    var typeValue = e.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;

                    if (typeValue == 3) // Group — transparent container, recurse into it
                    {
                        items.AddRange(GetChildCommands(e.Id.ToString()));
                        continue;
                    }

                    var onClickValue = e.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value ?? 0;
                    items.Add(new CommandChildEntry
                    {
                        CommandId = e.Id.ToString(),
                        Name = e.GetAttributeValue<string>("name") ?? "",
                        UniqueName = e.GetAttributeValue<string>("uniquename") ?? "",
                        ButtonLabel = NullIfEmpty(e.GetAttributeValue<string>("buttonlabeltext")),
                        Type = TypeMap.TryGetValue(typeValue, out var t) ? t : typeValue.ToString(),
                        OnClickEventType = OnClickEventTypeMap.TryGetValue(onClickValue, out var oc) ? oc : onClickValue.ToString(),
                        JavaScriptFunction = NullIfEmpty(e.GetAttributeValue<string>("onclickeventjavascriptfunctionname")),
                        Sequence = Convert.ToInt32(e["sequence"] ?? 0),
                        Hidden = e.GetAttributeValue<bool?>("hidden") ?? false,
                        IsDisabled = e.GetAttributeValue<bool?>("isdisabled") ?? false
                    });
                }

                return items;
        }

        private void ResolveWebResourceNames(Entity entity, CommandEntry entry)
        {
            var wrRef = entity.GetAttributeValue<EntityReference>("onclickeventjavascriptwebresourceid");
            if (wrRef != null)
                entry.JavaScriptWebResource = wrRef.Name ?? wrRef.Id.ToString();

            var iconRef = entity.GetAttributeValue<EntityReference>("iconwebresourceid");
            if (iconRef != null)
                entry.IconWebResource = iconRef.Name ?? iconRef.Id.ToString();
        }

        private void ResolveComponentLibraryNames(Entity entity, CommandEntry entry)
        {
            var onClickLibRef = entity.GetAttributeValue<EntityReference>("onclickeventformulacomponentlibraryid");
            if (onClickLibRef != null)
            {
                entry.OnClickComponentLibrary = onClickLibRef.Name ?? onClickLibRef.Id.ToString();
                entry.OnClickComponentLibraryId = onClickLibRef.Id.ToString("D");
            }

            entry.OnClickComponentName = NullIfEmpty(entity.GetAttributeValue<string>("onclickeventformulacomponentname"));
            entry.OnClickFunctionName = NullIfEmpty(entity.GetAttributeValue<string>("onclickeventformulafunctionname"));

            var visLibRef = entity.GetAttributeValue<EntityReference>("visibilityformulacomponentlibraryid");
            if (visLibRef != null)
            {
                entry.VisibilityComponentLibrary = visLibRef.Name ?? visLibRef.Id.ToString();
                entry.VisibilityComponentLibraryId = visLibRef.Id.ToString("D");
            }

            entry.VisibilityComponentName = NullIfEmpty(entity.GetAttributeValue<string>("visibilityformulacomponentname"));
            entry.VisibilityFunctionName = NullIfEmpty(entity.GetAttributeValue<string>("visibilityformulafunctionname"));

            entry.VisibilityFormula = NullIfEmpty(entity.GetAttributeValue<string>("visibilityformulacomponentlibrary"));
            entry.OnClickFormula = NullIfEmpty(entity.GetAttributeValue<string>("onclickeventformulacomponentlibrary"));
        }

        private int? ResolveAppActionComponentType(out string resolveError)
        {
            resolveError = null;
            try
            {
                var definitions = SolutionComponentDefinitions.Get(_orgService);
                var exact = definitions
                    .Where(pair => string.Equals(pair.Value.PrimaryEntityName, "appaction", StringComparison.OrdinalIgnoreCase))
                    .Select(pair => pair.Key)
                    .Take(2)
                    .ToArray();
                if (exact.Length == 1)
                    return exact[0];

                var resolved = SolutionComponentDefinitions.ResolveType(_orgService, "appaction");
                if (resolved.TypeId > 0)
                    return resolved.TypeId;

                resolveError = "Could not resolve dynamic solution component type for 'appaction' from solutioncomponentdefinition (no matching definition found).";
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                resolveError = $"Could not resolve dynamic solution component type for 'appaction' from solutioncomponentdefinition: {ex.Message}";
                return null;
            }
        }

        private (string UniqueName, CallToolResult Error) ResolveSolutionUniqueName(string solutionName)
        {
            if (string.IsNullOrWhiteSpace(solutionName))
                return (null, null);

            if (_orgService == null && _options.DryRun)
                return (solutionName.Trim(), null);

            var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim(), requireUnmanaged: true);
            if (!solResult.IsSuccess)
                return (null, Error(solResult.Error.Split("\r\n")[0],
                    "Use inspect_metadata(resource='solution_components') to find valid solution names."));

            if (string.IsNullOrWhiteSpace(solResult.UniqueName))
                return (null, Error($"Solution '{solutionName.Trim()}' resolved but unique name is null/empty.",
                    "Pick another solution via inspect_metadata(resource='solution_components'), or omit solution_name."));

            return (solResult.UniqueName, null);
        }

        private SolutionComponentCreateResult AddCommandToSolution(Guid commandId, string solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(solutionUniqueName) || commandId == Guid.Empty)
                return null;

            var trimmedSolutionName = solutionUniqueName.Trim();
            var componentType = ResolveAppActionComponentType(out var resolveError);
            if (!componentType.HasValue)
            {
                _context.AssertMutationAllowed($"AddSolutionComponentRequest {trimmedSolutionName}");
                return new SolutionComponentCreateResult
                {
                    ComponentId = commandId,
                    SolutionUniqueName = trimmedSolutionName,
                    IsAddToSolution = false,
                    AddToSolutionMethod = "AddSolutionComponentRequest",
                    AddToSolutionWarning = resolveError
                };
            }

            return SolutionComponentCreateHelper.AddExistingComponent(
                _context,
                _orgService,
                commandId,
                componentType.Value,
                trimmedSolutionName);
        }

        private SolutionComponentCreateResult AddCommandsToSolution(string solutionUniqueName, Guid primaryCommandId, IEnumerable<Guid> childCommandIds)
        {
            if (string.IsNullOrWhiteSpace(solutionUniqueName) || primaryCommandId == Guid.Empty)
                return null;

            var primaryResult = AddCommandToSolution(primaryCommandId, solutionUniqueName);
            var warnings = new List<string>();
            if (!string.IsNullOrWhiteSpace(primaryResult?.AddToSolutionWarning))
                warnings.Add(primaryResult.AddToSolutionWarning);

            if (childCommandIds != null)
            {
                foreach (var childId in childCommandIds)
                {
                    if (childId == Guid.Empty)
                        continue;
                    var childResult = AddCommandToSolution(childId, solutionUniqueName);
                    if (!string.IsNullOrWhiteSpace(childResult?.AddToSolutionWarning))
                        warnings.Add(childResult.AddToSolutionWarning);
                }
            }

            if (warnings.Count > 0 && primaryResult != null)
            {
                return new SolutionComponentCreateResult
                {
                    ComponentId = primaryResult.ComponentId,
                    SolutionUniqueName = primaryResult.SolutionUniqueName,
                    IsAddToSolution = false,
                    AddToSolutionMethod = primaryResult.AddToSolutionMethod,
                    AddToSolutionWarning = string.Join("; ", warnings.Distinct())
                };
            }

            return primaryResult;
        }

        private static string FormatSolutionSuffix(string resolvedSolutionUniqueName, SolutionComponentCreateResult addResult)
        {
            if (string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                return string.Empty;

            return addResult?.IsAddToSolution == true
                ? $" Added to solution '{resolvedSolutionUniqueName}'."
                : $" Not added to solution '{resolvedSolutionUniqueName}' (see addToSolutionWarning).";
        }

        private byte[] TryExportDevKitRibbonSolution()
        {
            try
            {
                var exportReq = new ExportSolutionRequest { SolutionName = "devkit_ribbon", Managed = false };
                var exportResp = (ExportSolutionResponse)_orgService.Execute(exportReq);
                return exportResp?.ExportSolutionFile;
            }
            catch
            {
                return null;
            }
        }

        private string PublishCommandTable(string entity)
        {
            if (PublishHelper.IsPublishSuppressed)
                return " " + PublishHelper.Skipped;
            return PublishHelper.PublishEntity(_context, _orgService, entity)
                ? $" Table '{entity}' published."
                : $" Publishing table '{entity}' failed. Use manage_admin(resource='publish') with target='{entity}' to retry the publish.";
        }

        internal HashSet<string> SuppressedPublishEntities { get; set; }
        internal HashSet<Guid> SuppressedPublishApps { get; set; }
        internal bool SuppressedPublishRibbon { get; set; }

        internal Guid? FindAppActionIdByUniqueName(string uniqueName)
        {
            if (string.IsNullOrWhiteSpace(uniqueName))
                return null;
            var query = new QueryExpression("appaction")
            {
                ColumnSet = new ColumnSet("appactionid"),
                TopCount = 1
            };
            query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, uniqueName.Trim());
            var result = _orgService.RetrieveMultiple(query);
            return result?.Entities?.FirstOrDefault()?.Id;
        }

        private string PublishCommandTarget(string entityLogicalName, Guid? appModuleId = null)
        {
            if (PublishHelper.IsPublishSuppressed)
            {
                if (!string.IsNullOrWhiteSpace(entityLogicalName))
                    SuppressedPublishEntities?.Add(entityLogicalName.Trim().ToLowerInvariant());
                else if (appModuleId.HasValue && appModuleId.Value != Guid.Empty)
                    SuppressedPublishApps?.Add(appModuleId.Value);
                else
                    SuppressedPublishRibbon = true;
                return PublishHelper.Skipped;
            }

            if (!string.IsNullOrWhiteSpace(entityLogicalName))
                return PublishHelper.PublishEntity(_context, _orgService, entityLogicalName.Trim().ToLowerInvariant())
                    ? "Entity published." : $"Publishing table '{entityLogicalName}' failed.";

            if (appModuleId.HasValue && appModuleId.Value != Guid.Empty)
                return PublishHelper.PublishAppModule(_context, _orgService, appModuleId.Value)
                    ? "App published." : "Publishing app failed.";

            return PublishHelper.PublishRibbon(_context, _orgService)
                ? "Global command bar published." : "Publishing global command bar failed.";
        }

        private static CommandEntry MapCommandEntry(Entity e)
        {
            var typeValue = e.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;
            var locationValue = e.GetAttributeValue<OptionSetValue>("location")?.Value ?? 0;
            var onClickValue = e.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value ?? 0;
            var visibilityValue = e.GetAttributeValue<OptionSetValue>("visibilitytype")?.Value ?? 0;
            var originValue = e.GetAttributeValue<OptionSetValue>("origin")?.Value ?? 0;
            var contextOpt = e.GetAttributeValue<OptionSetValue>("context");
            var contextValue = contextOpt?.Value;
            var entityLogicalVal = e.GetAttributeValue<string>("contextvalue") ?? "";
            var appModuleRef = e.GetAttributeValue<EntityReference>("appmoduleid");

            var appName = GetAliasedString(e, "app.name");

            string mappedContext = null;
            if (contextValue.HasValue)
                mappedContext = ContextMap.TryGetValue(contextValue.Value, out var ctxStr) ? ctxStr : contextValue.Value.ToString();
            else if (!string.IsNullOrWhiteSpace(entityLogicalVal))
                mappedContext = "Entity";

            string mappedScope = null;
            if (contextValue == 0)
                mappedScope = appModuleRef != null || !string.IsNullOrEmpty(appName) ? "App" : "Global";
            else if (contextValue == 1 || !string.IsNullOrWhiteSpace(entityLogicalVal))
                mappedScope = appModuleRef != null || !string.IsNullOrEmpty(appName) ? "App" : "Table";

            return new CommandEntry
            {
                CommandId = e.Id.ToString(),
                Name = e.GetAttributeValue<string>("name") ?? "",
                UniqueName = e.GetAttributeValue<string>("uniquename") ?? "",
                ButtonLabel = NullIfEmpty(e.GetAttributeValue<string>("buttonlabeltext")),
                Entity = entityLogicalVal,
                Context = mappedContext,
                Scope = mappedScope,
                Location = LocationMap.TryGetValue(locationValue, out var loc) ? loc : locationValue.ToString(),
                Type = TypeMap.TryGetValue(typeValue, out var t) ? t : typeValue.ToString(),
                OnClickEventType = OnClickEventTypeMap.TryGetValue(onClickValue, out var oc) ? oc : onClickValue.ToString(),
                JavaScriptFunction = NullIfEmpty(e.GetAttributeValue<string>("onclickeventjavascriptfunctionname")),
                JavaScriptParameters = NullIfEmpty(e.GetAttributeValue<string>("onclickeventjavascriptparameters")),
                VersionNumber = FormatVersionNumber(e),
                VisibilityType = VisibilityTypeMap.TryGetValue(visibilityValue, out var vis) ? vis : visibilityValue.ToString(),
                FontIcon = NullIfEmpty(e.GetAttributeValue<string>("fonticon")),
                Origin = OriginMap.TryGetValue(originValue, out var orig) ? orig : originValue.ToString(),
                Sequence = Convert.ToInt32(e["sequence"] ?? 0),
                ButtonSequencePriority = e.Contains("buttonsequencepriority") && e["buttonsequencepriority"] != null
                    ? Convert.ToInt32(e["buttonsequencepriority"])
                    : (int?)null,
                Hidden = e.GetAttributeValue<bool?>("hidden") ?? false,
                IsDisabled = e.GetAttributeValue<bool?>("isdisabled") ?? false,
                ParentCommandId = e.GetAttributeValue<EntityReference>("parentappactionid")?.Id.ToString(),
                AppName = string.IsNullOrEmpty(appName) ? null : appName,
                ClientType = NullIfEmpty(e.GetAttributeValue<string>("clienttype")),
                OnClickComponentLibraryId = e.GetAttributeValue<EntityReference>("onclickeventformulacomponentlibraryid")?.Id.ToString("D"),
                OnClickComponentName = NullIfEmpty(e.GetAttributeValue<string>("onclickeventformulacomponentname")),
                OnClickFunctionName = NullIfEmpty(e.GetAttributeValue<string>("onclickeventformulafunctionname")),
                VisibilityComponentLibraryId = e.GetAttributeValue<EntityReference>("visibilityformulacomponentlibraryid")?.Id.ToString("D"),
                VisibilityComponentName = NullIfEmpty(e.GetAttributeValue<string>("visibilityformulacomponentname")),
                VisibilityFunctionName = NullIfEmpty(e.GetAttributeValue<string>("visibilityformulafunctionname"))
            };
        }

        private static string GetAliasedString(Entity e, string alias)
        {
            var aliased = e.GetAttributeValue<AliasedValue>(alias);
            return aliased?.Value?.ToString() ?? "";
        }

        // Normalize fonticon: "Accept" → "$clientsvg:Accept", "$clientsvg:Accept" → unchanged
        private static string NormalizeFontIcon(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return value;
            var v = value.Trim();
            if (v.StartsWith("$clientsvg:", StringComparison.OrdinalIgnoreCase) ||
                v.StartsWith("$webresource:", StringComparison.OrdinalIgnoreCase))
                return v;
            return $"$clientsvg:{v}";
        }

        private static string NullIfEmpty(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string FormatVersionNumber(Entity e) =>
            e.GetAttributeValue<long?>("versionnumber")?.ToString()
            ?? NullIfEmpty(e.GetAttributeValue<string>("versionnumber"));

        private static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value)) return "";
            return value.Length <= maxLength ? value : value.Substring(0, maxLength) + "...";
        }

        private static string EscapeXml(string value) =>
            value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&apos;").Replace("\"", "&quot;");

        private Entity RetrieveAppActionOrNull(Guid id, params string[] columns)
        {
            var colSet = columns != null && columns.Length > 0
                ? string.Join("", columns.Select(c => $"<attribute name='{c}'/>"))
                : "<all-attributes/>";
            var fetchXml = $@"<fetch>
  <entity name='appaction'>
    {colSet}
    <filter>
      <condition attribute='appactionid' operator='eq' value='{EscapeXml(id.ToString())}'/>
    </filter>
  </entity>
</fetch>";
            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            return result.Entities.Count == 0 ? null : result.Entities[0];
        }

        private static string EscapeTab(string value) =>
            value.Replace("\t", " ").Replace("\n", " ").Replace("\r", "");
    }
}
