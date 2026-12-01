#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.App
{
    internal static class AppSettings
    {
        internal static CallToolResult Apply(IOrganizationService orgService, McpDryRunOptions options,
            McpExecutionContext context, string action, Entity app, string? settingName, JsonElement? value,
            int maxRecords, string? solutionName)
        {
            settingName = string.IsNullOrWhiteSpace(settingName) ? null : settingName.Trim();
            if (action == "set_setting" && string.IsNullOrWhiteSpace(settingName))
                return McpToolResults.Error("payload.setting_name is required for set_setting. Use the setting definition unique name.");

            var settings = ReadSettings(orgService, app.Id, settingName);
            if (!string.IsNullOrEmpty(settingName) && settings.Count == 0)
                return McpToolResults.Error($"Setting '{settingName}' was not found.", "Use get_settings to discover setting names.");
            if (action == "get_settings")
            {
                var limit = Math.Clamp(maxRecords <= 0 ? 100 : maxRecords, 1, 500);
                return McpToolResults.Success($"Found {settings.Count} setting(s) for App '{app.GetAttributeValue<string>("name")}'.",
                    new
                    {
                        action, appModuleId = app.Id, appName = app.GetAttributeValue<string>("name"),
                        status = "success", totalCount = settings.Count, truncated = settings.Count > limit,
                        settings = settings.Take(limit).ToArray()
                    });
            }

            var before = settings.Single();
            if (!before.canOverrideForApp)
                return McpToolResults.Error($"Setting '{before.settingName}' cannot be overridden at App level.");
            if (value == null || !MatchesType(value.Value, before.dataType))
                return McpToolResults.Error($"payload.value for '{before.settingName}' must be a JSON {before.dataType}.",
                    "Use a Boolean, Number (32-bit integer), or String matching get_settings. Null, arrays, objects, and quoted Boolean/Number values are invalid.");
            var uniqueName = app.GetAttributeValue<string>("uniquename");
            if (string.IsNullOrWhiteSpace(uniqueName))
                return McpToolResults.Error("The selected App has no unique name. Cannot save an App-scoped setting.");

            var wireValue = value.Value.ValueKind == JsonValueKind.String ? value.Value.GetString()! : value.Value.GetRawText();
            var requestedValue = ParseStored(wireValue, before.dataType);
            var changed = before.appSettingId == null || !Equals(before.appValue, requestedValue);
            string? solutionUniqueName = null;
            if (changed && !string.IsNullOrWhiteSpace(solutionName))
            {
                var solution = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                if (!solution.IsSuccess)
                    return McpToolResults.Error(solution.Error);
                solutionUniqueName = solution.UniqueName;
            }
            var status = changed ? "updated" : "no_changes";
            bool? published = null;
            string? nextStep = null;
            var after = before;
            if (changed && options.DryRun)
                status = "not_executed";
            else if (changed)
            {
                var request = new OrganizationRequest("SaveSettingValue")
                {
                    ["AppUniqueName"] = uniqueName,
                    ["SettingName"] = before.settingName,
                    ["Value"] = wireValue
                };
                if (solutionUniqueName != null)
                    request["SolutionUniqueName"] = solutionUniqueName;
                DataverseMutationExecutor.Execute(context, orgService, request);
                published = PublishHelper.PublishAppModule(context, orgService, app.Id);
                if (published == false)
                {
                    status = "updated_publish_failed";
                    nextStep = $"Setting saved. Publish the App with manage_admin(resource='publish', payload={{appmodules:'{app.Id:D}'}}), then call get_settings.";
                }
                else
                {
                    try
                    {
                        after = ReadSettings(orgService, app.Id, before.settingName).Single();
                        if (after.appSettingId == null || !Equals(after.appValue, requestedValue))
                            throw new InvalidOperationException("The current App override differs from the requested value.");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        return McpToolResults.Error($"App setting was saved and published, but verification failed: {ex.Message}",
                            "Call get_settings to inspect the current value before retrying.");
                    }
                }
            }

            var result = new
            {
                action, appModuleId = app.Id, appName = app.GetAttributeValue<string>("name"),
                settingName = before.settingName, before.dataType, status,
                previousValue = before.effectiveValue, previousAppValue = before.appValue,
                value = requestedValue, setting = after, published, nextStep
            };
            var summary = $"App '{result.appName}', setting '{before.settingName}': {status}.";
            return options.DryRun ? McpToolResults.DryRun(summary, result) : McpToolResults.Success(summary, result);
        }

        private static bool MatchesType(JsonElement value, string type) => type switch
        {
            "Boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "String" => value.ValueKind == JsonValueKind.String,
            "Number" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
            _ => false
        };

        private static object? ParseStored(string? value, string type)
        {
            if (value == null)
                return null;
            return type switch
            {
                "Boolean" => bool.Parse(value),
                "Number" => int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture),
                "String" => value,
                _ => throw new InvalidOperationException($"Unsupported setting data type '{type}'.")
            };
        }

        private static List<SettingEntry> ReadSettings(IOrganizationService orgService, Guid appId, string? name)
        {
            var query = new QueryExpression("settingdefinition")
            {
                ColumnSet = new ColumnSet("settingdefinitionid", "uniquename", "displayname", "datatype",
                    "defaultvalue", "isoverridable", "overridablelevel"),
                Orders = { new OrderExpression("settingdefinitionid", OrderType.Ascending) }
            };
            if (!string.IsNullOrEmpty(name))
                query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, name);
            var definitions = ReadAll(orgService, query);
            if (definitions.Count == 0)
                return [];
            if (!string.IsNullOrEmpty(name) && definitions.Count != 1)
                throw new InvalidOperationException($"Multiple definitions match '{name}'. Resolve the duplicate definitions before changing this setting.");
            var appValues = ReadOverrides(orgService, "appsetting", appId, definitions, name != null);
            var orgValues = ReadOverrides(orgService, "organizationsetting", null, definitions, name != null);
            return definitions.Select(definition =>
            {
                var type = definition.GetAttributeValue<OptionSetValue>("datatype")?.Value switch
                {
                    0 => "Number",
                    1 => "String",
                    2 => "Boolean",
                    _ => throw new InvalidOperationException($"Unknown data type for setting '{definition.GetAttributeValue<string>("uniquename")}'.")
                };
                var level = definition.GetAttributeValue<OptionSetValue>("overridablelevel")?.Value;
                var overridable = definition.GetAttributeValue<bool>("isoverridable");
                var appAllowed = overridable && level is 0 or 2;
                var orgAllowed = overridable && level is 0 or 1;
                appValues.TryGetValue(definition.Id, out var appValue);
                orgValues.TryGetValue(definition.Id, out var orgValue);
                var defaultValue = ParseStored(definition.GetAttributeValue<string>("defaultvalue"), type);
                var appSettingValue = ParseStored(appValue?.GetAttributeValue<string>("value"), type);
                var organizationValue = ParseStored(orgValue?.GetAttributeValue<string>("value"), type);
                var source = appAllowed && appValue != null ? "app" : orgAllowed && orgValue != null ? "environment" : "default";
                var effective = source == "app" ? appSettingValue : source == "environment" ? organizationValue : defaultValue;
                return new SettingEntry(definition.Id, definition.GetAttributeValue<string>("uniquename"),
                    definition.GetAttributeValue<string>("displayname"), type, appAllowed, level,
                    defaultValue, organizationValue, appSettingValue, effective, source, appValue?.Id);
            }).OrderBy(setting => setting.settingName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static Dictionary<Guid, Entity> ReadOverrides(IOrganizationService orgService, string table, Guid? appId,
            List<Entity> definitions, bool filtered)
        {
            var query = new QueryExpression(table)
            {
                ColumnSet = new ColumnSet(table + "id", "settingdefinitionid", "value"),
                Orders = { new OrderExpression(table + "id", OrderType.Ascending) }
            };
            if (appId != null)
                query.Criteria.AddCondition("parentappmoduleid", ConditionOperator.Equal, appId.Value);
            if (filtered)
                query.Criteria.AddCondition("settingdefinitionid", ConditionOperator.Equal, definitions.Single().Id);
            return ReadAll(orgService, query).GroupBy(row => row.GetAttributeValue<EntityReference>("settingdefinitionid").Id)
                .ToDictionary(group => group.Key, group => group.Single());
        }

        private static List<Entity> ReadAll(IOrganizationService orgService, QueryExpression query)
        {
            query.PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 };
            var rows = new List<Entity>();
            EntityCollection page;
            do
            {
                page = orgService.RetrieveMultiple(query);
                rows.AddRange(page.Entities);
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            } while (page.MoreRecords);
            return rows;
        }

        private sealed record SettingEntry(Guid settingId, string settingName, string? displayName, string dataType,
            bool canOverrideForApp, int? overridableLevel, object? defaultValue, object? environmentValue, object? appValue,
            object? effectiveValue, string source, Guid? appSettingId);
    }
}
