#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class EnvironmentSettingDefinitions
    {
        private const string GenericPrefix = "setting:";
        private const string FormFillAssistanceTarget = "form_fill_assistance";
        private static readonly string[] FormFillAssistanceSettingNames =
        [
            "FormPredictEnabled", "FormPredictSmartPasteEnabledOnByDefault",
            "FormFillFileUploadEnabled", "FormFillBarUXEnabled"
        ];
        private static readonly JsonSerializerOptions BackupJsonOptions = new() { WriteIndented = true };

        internal enum CuratedKind { ModeChoice012, Boolean }

        internal sealed record CuratedAlias(
            string Name,
            string SettingUniqueName,
            string Label,
            CuratedKind Kind,
            string? BehaviorHint = null);

        internal static readonly CuratedAlias[] CuratedAliases =
        [
            new("natural_language_grid_search", "NLGridSearchSetting",
                "Natural language grid and view search", CuratedKind.ModeChoice012,
                "Stored modes: default (0), off (1), on (2). App-specific overrides may also apply."),
            new("ai_chart_generation", "NLChartDataVisualizationSetting",
                "Allow AI to generate charts to visualize data in a view", CuratedKind.ModeChoice012,
                "Stored modes: default (0), off (1), on (2). App-specific overrides may also apply."),
            new("ai_chart_styling", "NLChartConvergeStylingSetting",
                "Apply AI-generated chart styling to all charts", CuratedKind.Boolean),
            new("ai_insight_cards_forms", "EnableFormInsights",
                "AI insight cards on main forms", CuratedKind.Boolean),
            new("ai_insight_cards_views", "EnableGridInsights",
                "AI insight cards on view pages", CuratedKind.Boolean),
            new("enable_copilot_answer_control", "EnableCopilotAnswerControl",
                "Allow canvas editors to insert the Copilot answer component", CuratedKind.Boolean),
            new("enable_generative_pages", "EnableGenerativePages",
                "Enable Power Apps Generative Pages", CuratedKind.Boolean),
            new("enable_power_bi_quick_report", "EnablePowerBIQuickReport",
                "Enable Power BI quick report visualization on a table", CuratedKind.Boolean),
            new("allow_mentions_in_rte", "MentionsInNotes",
                "Allow @mention in rich text editors", CuratedKind.Boolean,
                "In-app notifications must be enabled for users to receive mention notifications."),
            new("enable_canvas_app_security_roles", "PowerAppsAppLevelSecurityRolesEnabled",
                "Enable app-level security roles for canvas apps", CuratedKind.Boolean),
            new("enable_plan_security_roles", "PlanShareSecurityRolesEnabled",
                "Enable plan-level security roles for plan designer", CuratedKind.Boolean),
            new("show_share_button", "UCIShareButton",
                "Show Share button in model-driven apps", CuratedKind.Boolean),
            new("copilot_in_apps", "appcopilotenabled",
                "Allow users to analyze data using AI-powered chat in apps", CuratedKind.ModeChoice012,
                "Stored modes: default (0), off (1), on (2). App-specific overrides may also apply."),
            new("ai_insight_cards_forms_mode", "EnableFormInsightsAppSetting",
                "AI insight cards on main forms (tri-state mode)", CuratedKind.ModeChoice012,
                "Stored modes: default (0), off (1), on (2). App-specific overrides may also apply.")
        ];

        internal static object[] CatalogEntries => GetCatalogEntries(null);

        internal static object[] GetCatalogEntries(string? filter)
        {
            var trimmed = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
            bool Matches(string? a, string? b, string? c = null) =>
                trimmed == null ||
                (a?.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 ||
                (b?.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 ||
                (c?.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0;

            var list = new List<object>();
            if (Matches(FormFillAssistanceTarget, "AI Form fill assistance"))
            {
                list.Add(new
                {
                    name = FormFillAssistanceTarget, label = "AI Form fill assistance", type = "choice",
                    allowedValues = new[] { "on", "off", "default" }, scope = "environment",
                    detailRequired = true, settingNames = FormFillAssistanceSettingNames
                });
            }

            foreach (var item in CuratedAliases)
            {
                if (!Matches(item.Name, item.Label, item.SettingUniqueName))
                    continue;
                list.Add(new
                {
                    name = item.Name,
                    label = item.Label,
                    type = item.Kind == CuratedKind.ModeChoice012 ? "choice" : "boolean",
                    allowedValues = item.Kind == CuratedKind.ModeChoice012 ? new[] { "on", "off", "default" } : null,
                    source = "settingdefinition",
                    settingName = item.SettingUniqueName,
                    scope = "environment",
                    detailRequired = true
                });
            }
            return list.ToArray();
        }

        internal static CuratedAlias? FindAlias(string? target)
        {
            var trimmed = target?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) return null;
            return CuratedAliases.FirstOrDefault(item => string.Equals(item.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool TryParseGenericTarget(string? target, out string uniqueName)
        {
            uniqueName = string.Empty;
            var trimmed = target?.Trim();
            if (string.IsNullOrEmpty(trimmed) || !trimmed.StartsWith(GenericPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            uniqueName = trimmed[GenericPrefix.Length..].Trim();
            return uniqueName.Length > 0;
        }

        internal static bool IsSettingTarget(string? target) =>
            string.Equals(target?.Trim(), FormFillAssistanceTarget, StringComparison.OrdinalIgnoreCase) ||
            FindAlias(target) != null ||
            TryParseGenericTarget(target, out _);

        internal static CallToolResult ListDefinitions(
            ConnectionBundle connection,
            string? filter,
            int maxRecords,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var limit = Math.Clamp(maxRecords <= 0 ? 100 : maxRecords, 1, 500);
                var trimmedFilter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();

                var defQuery = new QueryExpression("settingdefinition")
                {
                    ColumnSet = new ColumnSet("uniquename", "displayname", "datatype", "defaultvalue", "isoverridable", "overridablelevel")
                };
                defQuery.Criteria.AddCondition("isoverridable", ConditionOperator.Equal, true);
                defQuery.Criteria.AddCondition("overridablelevel", ConditionOperator.In, 0, 1);
                defQuery.Orders.Add(new OrderExpression("uniquename", OrderType.Ascending));

                var definitions = connection.OrgService.RetrieveMultiple(defQuery).Entities;

                var overrideQuery = new QueryExpression("organizationsetting")
                {
                    ColumnSet = new ColumnSet("settingdefinitionid", "value")
                };
                var overrides = connection.OrgService.RetrieveMultiple(overrideQuery).Entities;
                var overrideMap = new Dictionary<Guid, string?>();
                foreach (var row in overrides)
                {
                    var defRef = row.GetAttributeValue<EntityReference>("settingdefinitionid");
                    if (defRef != null && defRef.Id != Guid.Empty)
                        overrideMap[defRef.Id] = row.GetAttributeValue<string>("value");
                }

                var items = new List<object>();
                foreach (var def in definitions)
                {
                    var uniqueName = def.GetAttributeValue<string>("uniquename") ?? "";
                    var displayName = def.GetAttributeValue<string>("displayname") ?? "";
                    if (trimmedFilter != null &&
                        uniqueName.IndexOf(trimmedFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                        displayName.IndexOf(trimmedFilter, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    var dataTypeCode = def.GetAttributeValue<OptionSetValue>("datatype")?.Value;
                    var dataType = FormatDataType(dataTypeCode);
                    var defaultRaw = def.GetAttributeValue<string>("defaultvalue");
                    overrideMap.TryGetValue(def.Id, out var envRaw);
                    var overridableLevel = FormatOverridableLevel(def.GetAttributeValue<OptionSetValue>("overridablelevel")?.Value);

                    items.Add(new
                    {
                        target = $"{GenericPrefix}{uniqueName}",
                        uniqueName,
                        displayName,
                        dataType,
                        overridableLevel,
                        defaultValue = ParseWireValue(defaultRaw, dataType),
                        environmentValue = envRaw == null ? null : ParseWireValue(envRaw, dataType),
                        effectiveValue = ParseWireValue(envRaw ?? defaultRaw, dataType)
                    });
                }

                const int offloadThreshold = 100;
                const int offloadPreviewCount = 50;
                var sliced = items.Take(limit).ToArray();
                string? filePath = null;
                if (sliced.Length > offloadThreshold)
                {
                    var fullJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        action = "list_definitions",
                        status = "success",
                        env = connection.EnvFolderName,
                        filter = trimmedFilter,
                        totalCount = items.Count,
                        definitions = sliced
                    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(null, connection.EnvFolderName, "env_settings");
                    filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, Guid.NewGuid(), "definitions.json", fullJson);
                    sliced = sliced.Take(offloadPreviewCount).ToArray();
                }

                var summary = filePath != null
                    ? $"Found {items.Count} environment-overridable setting definition(s) (written to '{filePath}', showing first {sliced.Length} inline)."
                    : $"Found {items.Count} environment-overridable setting definition(s).";

                return McpToolResults.Success(
                    summary,
                    new
                    {
                        action = "list_definitions",
                        status = "success",
                        env = connection.EnvFolderName,
                        filter = trimmedFilter,
                        totalCount = items.Count,
                        truncated = items.Count > limit || filePath != null,
                        filePath,
                        definitions = sliced
                    },
                    filePath != null ? McpFileOffloadHint.InspectFile(filePath) : null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            string? target,
            JsonElement? value,
            bool dryRun,
            Func<Task<string>>? getWorkspace,
            CancellationToken cancellationToken)
        {
            if (string.Equals(target?.Trim(), FormFillAssistanceTarget, StringComparison.OrdinalIgnoreCase))
                return await RunFormFillAssistanceAsync(connection, action, value, dryRun, getWorkspace, cancellationToken).ConfigureAwait(false);

            var alias = FindAlias(target);
            string uniqueName;
            string displayTarget;
            if (alias != null)
            {
                uniqueName = alias.SettingUniqueName;
                displayTarget = alias.Name;
            }
            else if (TryParseGenericTarget(target, out uniqueName))
            {
                displayTarget = $"{GenericPrefix}{uniqueName}";
            }
            else
            {
                return McpToolResults.Error(
                    $"Invalid setting definition target '{target?.Trim()}'.",
                    "Use a curated alias or 'setting:<UniqueName>' from manage_admin(resource='env_setting', action='list_definitions').");
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var state = ReadDefinitionState(connection.OrgService, uniqueName);
                if (action != "set")
                {
                    return McpToolResults.Success(
                        $"Read environment setting definition '{state.UniqueName}'.",
                        new
                        {
                            resource = "env_setting",
                            action,
                            status = "success",
                            scope = "environment",
                            source = "settingdefinition",
                            env = connection.EnvFolderName,
                            name = displayTarget,
                            uniqueName = state.UniqueName,
                            displayName = state.DisplayName,
                            dataType = state.DataType,
                            overridableLevel = state.OverridableLevel,
                            defaultValue = alias?.Kind == CuratedKind.ModeChoice012 ? ToModeLabel(state.DefaultRaw) : ParseWireValue(state.DefaultRaw, state.DataType),
                            environmentValue = state.EnvironmentRaw == null ? null : (alias?.Kind == CuratedKind.ModeChoice012 ? ToModeLabel(state.EnvironmentRaw) : ParseWireValue(state.EnvironmentRaw, state.DataType)),
                            effectiveValue = alias?.Kind == CuratedKind.ModeChoice012 ? ToModeLabel(state.EffectiveRaw) : ParseWireValue(state.EffectiveRaw, state.DataType),
                            rawDefaultValue = state.DefaultRaw,
                            rawEnvironmentValue = state.EnvironmentRaw,
                            appOverridesMayApply = state.OverridableLevelCode == 0
                        }, alias?.BehaviorHint);
                }

                if (!TryConvertInput(alias, state.DataType, value, out var wireValue, out var displayRequested, out var validationError))
                    return McpToolResults.Error(validationError!);

                var previousDisplay = alias?.Kind == CuratedKind.ModeChoice012
                    ? (object?)ToModeLabel(state.EffectiveRaw)
                    : ParseWireValue(state.EffectiveRaw, state.DataType);

                object Details(string status, object? current = null, string? backupPath = null) => new
                {
                    resource = "env_setting",
                    action,
                    status,
                    scope = "environment",
                    source = "settingdefinition",
                    env = connection.EnvFolderName,
                    name = displayTarget,
                    uniqueName = state.UniqueName,
                    dataType = state.DataType,
                    previousValue = previousDisplay,
                    previousEnvironmentRaw = state.EnvironmentRaw,
                    requestedValue = displayRequested,
                    requestedStoredValue = wireValue,
                    currentValue = current,
                    backupPath,
                    appOverridesMayApply = state.OverridableLevelCode == 0
                };

                if (string.Equals(state.EnvironmentRaw, wireValue, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Success(
                        $"Environment setting '{displayTarget}' already has the requested override.",
                        Details("no_changes", previousDisplay), alias?.BehaviorHint);

                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would save environment override for '{state.UniqueName}' to '{wireValue}' on '{connection.EnvFolderName}'.",
                        Details("not_executed", previousDisplay));

                if (RoleGateHelper.EnsureSystemAdministrator(connection.OrgService) is { } gate)
                    return gate;

                cancellationToken.ThrowIfCancellationRequested();
                var workspace = getWorkspace != null
                    ? await getWorkspace().ConfigureAwait(false)
                    : WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory());
                var backupPath = WriteBackup(workspace, connection.EnvFolderName,
                    McpUndoPipeline.ResolveHost(connection.OrgService, connection.EnvironmentHost),
                    displayTarget, state, displayRequested, wireValue!);

                cancellationToken.ThrowIfCancellationRequested();
                var request = new OrganizationRequest("SaveSettingValue")
                {
                    ["SettingName"] = state.UniqueName,
                    ["Value"] = wireValue
                };
                DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, request);

                try
                {
                    var after = ReadDefinitionState(connection.OrgService, state.UniqueName);
                    var currentDisplay = alias?.Kind == CuratedKind.ModeChoice012
                        ? (object?)ToModeLabel(after.EffectiveRaw)
                        : ParseWireValue(after.EffectiveRaw, after.DataType);
                    if (!string.Equals(after.EnvironmentRaw, wireValue, StringComparison.OrdinalIgnoreCase))
                        return McpToolResults.Partial(
                            $"Saved environment setting '{displayTarget}', but readback differed.",
                            Details("updated_readback_mismatch", currentDisplay, backupPath));

                    return McpToolResults.Success(
                        $"Saved and verified environment setting '{displayTarget}'.",
                        Details("updated", currentDisplay, backupPath), alias?.BehaviorHint);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial(
                        $"Saved environment setting '{displayTarget}', but reading it back failed: {ex.Message}",
                        Details("updated_readback_failed", backupPath: backupPath));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static DefinitionState ReadDefinitionState(IOrganizationService orgService, string uniqueName)
        {
            var query = new QueryExpression("settingdefinition")
            {
                ColumnSet = new ColumnSet("uniquename", "displayname", "datatype", "defaultvalue", "isoverridable", "overridablelevel"),
                TopCount = 2
            };
            query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, uniqueName);
            var defs = orgService.RetrieveMultiple(query).Entities;
            if (defs.Count == 0)
                throw new InvalidOperationException($"Setting definition '{uniqueName}' was not found.");
            if (defs.Count > 1)
                throw new InvalidOperationException($"Multiple setting definitions matched '{uniqueName}'.");

            var def = defs[0];
            var isOverridable = def.GetAttributeValue<bool>("isoverridable");
            var levelCode = def.GetAttributeValue<OptionSetValue>("overridablelevel")?.Value ?? -1;
            if (!isOverridable || levelCode is not (0 or 1))
                throw new InvalidOperationException($"Setting definition '{uniqueName}' cannot be overridden at the environment level.");

            var overrideQuery = new QueryExpression("organizationsetting")
            {
                ColumnSet = new ColumnSet("value"),
                TopCount = 2
            };
            overrideQuery.Criteria.AddCondition("settingdefinitionid", ConditionOperator.Equal, def.Id);
            var rows = orgService.RetrieveMultiple(overrideQuery).Entities;
            if (rows.Count > 1)
                throw new InvalidOperationException($"Multiple environment overrides exist for '{uniqueName}'.");

            var actualUniqueName = def.GetAttributeValue<string>("uniquename") ?? uniqueName;
            var displayName = def.GetAttributeValue<string>("displayname") ?? actualUniqueName;
            var dataType = FormatDataType(def.GetAttributeValue<OptionSetValue>("datatype")?.Value);
            var defaultRaw = def.GetAttributeValue<string>("defaultvalue");
            var envRaw = rows.SingleOrDefault()?.GetAttributeValue<string>("value");

            return new DefinitionState(actualUniqueName, displayName, dataType, levelCode, FormatOverridableLevel(levelCode), defaultRaw, envRaw);
        }

        private static bool TryConvertInput(
            CuratedAlias? alias,
            string dataType,
            JsonElement? input,
            out string? wireValue,
            out object? displayRequested,
            out string? error)
        {
            wireValue = null;
            displayRequested = null;
            error = null;

            if (alias?.Kind == CuratedKind.ModeChoice012)
            {
                var mode = input is { ValueKind: JsonValueKind.String } s ? s.GetString()?.Trim().ToLowerInvariant() : null;
                wireValue = mode switch
                {
                    "default" => "0",
                    "off" => "1",
                    "on" => "2",
                    _ => null
                };
                if (wireValue == null)
                {
                    error = $"payload.value for '{alias.Name}' must be 'on', 'off', or 'default'.";
                    return false;
                }
                displayRequested = mode;
                return true;
            }

            if (input == null)
            {
                error = $"payload.value is required and must be a JSON {dataType}.";
                return false;
            }

            switch (dataType)
            {
                case "Boolean":
                    if (input.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = "payload.value must be a JSON Boolean (true or false).";
                        return false;
                    }
                    var flag = input.Value.GetBoolean();
                    wireValue = flag ? "true" : "false";
                    displayRequested = flag;
                    return true;

                case "Number":
                    if (input.Value.ValueKind != JsonValueKind.Number || !input.Value.TryGetInt32(out var number))
                    {
                        error = "payload.value must be a 32-bit JSON integer.";
                        return false;
                    }
                    wireValue = number.ToString(CultureInfo.InvariantCulture);
                    displayRequested = number;
                    return true;

                case "String":
                    if (input.Value.ValueKind != JsonValueKind.String)
                    {
                        error = "payload.value must be a JSON string.";
                        return false;
                    }
                    var text = input.Value.GetString()!;
                    wireValue = text;
                    displayRequested = text;
                    return true;

                default:
                    error = $"Unsupported setting definition data type '{dataType}'.";
                    return false;
            }
        }

        internal static string FormatDataType(int? code) => code switch
        {
            0 => "Number",
            1 => "String",
            2 => "Boolean",
            _ => "Unknown"
        };

        internal static string FormatOverridableLevel(int? code) => code switch
        {
            0 => "App And Organization",
            1 => "Organization",
            2 => "App Only",
            _ => "Unknown"
        };

        internal static object? ParseWireValue(string? raw, string dataType)
        {
            if (raw == null) return null;
            return dataType switch
            {
                "Boolean" when bool.TryParse(raw, out var b) => b,
                "Number" when int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
                _ => raw
            };
        }

        private static string? ToModeLabel(string? raw) => raw switch
        {
            "0" => "default",
            "1" => "off",
            "2" => "on",
            _ => raw
        };

        internal static CallToolResult Undo(
            ConnectionBundle connection,
            LoadedBackupEnvelope loaded,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            var data = loaded.Envelope.Data;
            var uniqueName = McpUndoPipeline.GetString(data, "uniqueName");
            var displayTarget = McpUndoPipeline.GetString(data, "settingName") ?? uniqueName ?? "setting";
            if (string.IsNullOrWhiteSpace(uniqueName))
                return McpToolResults.Error("settingdefinition backup is missing 'uniqueName'.");

            var previousEnvRaw = McpUndoPipeline.GetString(data, "previousEnvironmentRaw");
            var previousDefaultRaw = McpUndoPipeline.GetString(data, "previousDefaultRaw");
            var restoreRaw = previousEnvRaw ?? previousDefaultRaw;

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would UNDO environment setting '{displayTarget}' ({uniqueName}) back to '{restoreRaw ?? "(default)"}' from '{loaded.ResolvedPath}'.",
                    new { action = "undo", status = "not_executed", source = "settingdefinition", name = displayTarget, uniqueName, restoredRaw = restoreRaw, backupPath = loaded.ResolvedPath });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            if (previousEnvRaw != null)
            {
                var request = new OrganizationRequest("SaveSettingValue")
                {
                    ["SettingName"] = uniqueName,
                    ["Value"] = previousEnvRaw
                };
                DataverseMutationExecutor.Execute(connection.Context, orgService, request);
            }
            else
            {
                var defQuery = new QueryExpression("settingdefinition") { ColumnSet = new ColumnSet("settingdefinitionid"), TopCount = 1 };
                defQuery.Criteria.AddCondition("uniquename", ConditionOperator.Equal, uniqueName);
                var def = orgService.RetrieveMultiple(defQuery).Entities.FirstOrDefault();
                var deletedOverride = false;
                if (def != null)
                {
                    var ovQuery = new QueryExpression("organizationsetting") { ColumnSet = new ColumnSet("organizationsettingid"), TopCount = 2 };
                    ovQuery.Criteria.AddCondition("settingdefinitionid", ConditionOperator.Equal, def.Id);
                    foreach (var row in orgService.RetrieveMultiple(ovQuery).Entities)
                    {
                        DataverseMutationExecutor.Delete(connection.Context, orgService, "organizationsetting", row.Id);
                        deletedOverride = true;
                    }
                }
                if (!deletedOverride && previousDefaultRaw != null)
                {
                    var request = new OrganizationRequest("SaveSettingValue")
                    {
                        ["SettingName"] = uniqueName,
                        ["Value"] = previousDefaultRaw
                    };
                    DataverseMutationExecutor.Execute(connection.Context, orgService, request);
                }
            }

            return McpToolResults.Success(
                $"Undid environment setting '{displayTarget}' ({uniqueName}) from '{loaded.ResolvedPath}'.",
                new { action = "undo", status = "undone", source = "settingdefinition", name = displayTarget, uniqueName, restoredRaw = restoreRaw, backupPath = loaded.ResolvedPath });
        }

        private static string WriteBackup(
            string workspace,
            string envFolder,
            string? environmentHost,
            string displayTarget,
            DefinitionState state,
            object? requestedValue,
            string requestedStoredValue)
        {
            var safeName = string.Concat(displayTarget.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder: workspace,
                envFolder: envFolder,
                environmentHost: environmentHost,
                tool: "manage_admin",
                resource: "env_setting",
                action: "set",
                objectId: Guid.Empty,
                objectName: safeName,
                undoSupported: true,
                suffixWithExt: $"{safeName}.json",
                data: new
                {
                    source = "settingdefinition",
                    env = envFolder,
                    settingName = displayTarget,
                    uniqueName = state.UniqueName,
                    dataType = state.DataType,
                    previousDefaultRaw = state.DefaultRaw,
                    previousEnvironmentRaw = state.EnvironmentRaw,
                    requestedValue,
                    requestedStoredValue
                });
        }

        private static async Task<CallToolResult> RunFormFillAssistanceAsync(ConnectionBundle connection, string action, JsonElement? value,
            bool dryRun, Func<Task<string>>? getWorkspace, CancellationToken cancellationToken)
        {
            var mode = value is { ValueKind: JsonValueKind.String } input ? input.GetString()?.Trim().ToLowerInvariant() : null;
            if (action == "set" && mode is not ("on" or "off" or "default"))
                return McpToolResults.Error("payload.value for form_fill_assistance must be 'on', 'off', or 'default'.");
            var applied = false;
            var before = new List<FormFillSettingState>();
            string? backupPath = null;
            object Details(string status, IReadOnlyList<FormFillSettingState>? current = null) => new
            {
                resource = "env_setting", name = FormFillAssistanceTarget, action, status, scope = "environment",
                env = connection.EnvFolderName, requestedValue = mode,
                requestedStoredValue = ModeToStoredValue(mode),
                previousSettings = before, currentSettings = current,
                backupPath,
                appOverridesMayApply = true
            };
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                before = ReadFormFillAssistance(connection.OrgService);
                if (action == "detail")
                    return McpToolResults.Success("Read environment AI Form fill assistance settings.", Details("success", before));
                var desired = ModeToStoredValue(mode)!;
                var transaction = new ExecuteTransactionRequest { Requests = new OrganizationRequestCollection(), ReturnResponses = false };
                foreach (var setting in before)
                {
                    if (setting.EnvironmentValue == desired) continue;
                    transaction.Requests.Add(new OrganizationRequest("SaveSettingValue")
                    {
                        ["SettingName"] = setting.SettingName, ["Value"] = desired
                    });
                }
                if (transaction.Requests.Count == 0)
                    return McpToolResults.Success("The environment overrides already match the requested mode.", Details("no_changes", before));
                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun("Would change the four environment Form fill assistance settings.",
                        Details("not_executed", before));
                if (RoleGateHelper.EnsureSystemAdministrator(connection.OrgService) is { } gate) return gate;
                cancellationToken.ThrowIfCancellationRequested();
                var workspace = getWorkspace != null
                    ? await getWorkspace().ConfigureAwait(false)
                    : WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory());
                backupPath = WriteFormFillBackup(workspace, connection.EnvFolderName,
                    McpUndoPipeline.ResolveHost(connection.OrgService, connection.EnvironmentHost),
                    before, mode!, desired);
                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, transaction);
                applied = true;
                var after = ReadFormFillAssistance(connection.OrgService);
                if (after.Any(setting => setting.EnvironmentValue != desired))
                    return McpToolResults.Partial("Saved Form fill assistance settings but readback differed.", Details("updated_readback_mismatch", after));
                return McpToolResults.Success("Saved and verified environment Form fill assistance settings.", Details("updated", after));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return applied
                    ? McpToolResults.Partial($"Saved Form fill assistance settings but readback failed: {ex.Message}", Details("updated_readback_failed"))
                    : McpToolResults.Error($"Could not access Form fill assistance settings: {ex.Message}");
            }
        }

        internal static CallToolResult UndoFormFillAssistance(
            ConnectionBundle connection,
            LoadedBackupEnvelope loaded,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            var data = loaded.Envelope.Data;
            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "settings", out var settingsEl) ||
                settingsEl.ValueKind != JsonValueKind.Array ||
                settingsEl.GetArrayLength() == 0)
                return McpToolResults.Error("form_fill_assistance backup is missing 'settings' array.");

            var entries = new List<(string UniqueName, string? PreviousEnvRaw, string? PreviousDefaultRaw)>();
            foreach (var item in settingsEl.EnumerateArray())
            {
                var uniqueName = McpUndoPipeline.GetString(item, "uniqueName");
                if (string.IsNullOrWhiteSpace(uniqueName))
                    return McpToolResults.Error("form_fill_assistance backup contains an entry missing 'uniqueName'.");
                var prevEnv = McpUndoPipeline.GetString(item, "previousEnvironmentRaw");
                var prevDef = McpUndoPipeline.GetString(item, "previousDefaultRaw");
                entries.Add((uniqueName, prevEnv, prevDef));
            }

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would UNDO '{FormFillAssistanceTarget}' ({entries.Count} setting(s)) from '{loaded.ResolvedPath}'.",
                    new
                    {
                        action = "undo",
                        status = "not_executed",
                        source = FormFillAssistanceTarget,
                        name = FormFillAssistanceTarget,
                        restoredSettings = entries.Select(e => new { uniqueName = e.UniqueName, restoredRaw = e.PreviousEnvRaw ?? e.PreviousDefaultRaw }).ToArray(),
                        backupPath = loaded.ResolvedPath
                    });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            foreach (var (uniqueName, previousEnvRaw, previousDefaultRaw) in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (previousEnvRaw != null)
                {
                    DataverseMutationExecutor.Execute(connection.Context, orgService, new OrganizationRequest("SaveSettingValue")
                    {
                        ["SettingName"] = uniqueName,
                        ["Value"] = previousEnvRaw
                    });
                }
                else
                {
                    var defQuery = new QueryExpression("settingdefinition") { ColumnSet = new ColumnSet("settingdefinitionid"), TopCount = 1 };
                    defQuery.Criteria.AddCondition("uniquename", ConditionOperator.Equal, uniqueName);
                    var def = orgService.RetrieveMultiple(defQuery).Entities.FirstOrDefault();
                    var deletedOverride = false;
                    if (def != null)
                    {
                        var ovQuery = new QueryExpression("organizationsetting") { ColumnSet = new ColumnSet("organizationsettingid"), TopCount = 2 };
                        ovQuery.Criteria.AddCondition("settingdefinitionid", ConditionOperator.Equal, def.Id);
                        foreach (var row in orgService.RetrieveMultiple(ovQuery).Entities)
                        {
                            DataverseMutationExecutor.Delete(connection.Context, orgService, "organizationsetting", row.Id);
                            deletedOverride = true;
                        }
                    }
                    if (!deletedOverride && previousDefaultRaw != null)
                    {
                        DataverseMutationExecutor.Execute(connection.Context, orgService, new OrganizationRequest("SaveSettingValue")
                        {
                            ["SettingName"] = uniqueName,
                            ["Value"] = previousDefaultRaw
                        });
                    }
                }
            }

            return McpToolResults.Success(
                $"Undid environment setting '{FormFillAssistanceTarget}' ({entries.Count} setting(s)) from '{loaded.ResolvedPath}'.",
                new
                {
                    action = "undo",
                    status = "undone",
                    source = FormFillAssistanceTarget,
                    name = FormFillAssistanceTarget,
                    restoredSettings = entries.Select(e => new { uniqueName = e.UniqueName, restoredRaw = e.PreviousEnvRaw ?? e.PreviousDefaultRaw }).ToArray(),
                    backupPath = loaded.ResolvedPath
                });
        }

        private static string WriteFormFillBackup(
            string workspace,
            string envFolder,
            string? environmentHost,
            IReadOnlyList<FormFillSettingState> before,
            string requestedValue,
            string requestedStoredValue)
        {
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder: workspace,
                envFolder: envFolder,
                environmentHost: environmentHost,
                tool: "manage_admin",
                resource: "env_setting",
                action: "set",
                objectId: Guid.Empty,
                objectName: FormFillAssistanceTarget,
                undoSupported: true,
                suffixWithExt: $"{FormFillAssistanceTarget}.json",
                data: new
                {
                    source = FormFillAssistanceTarget,
                    env = envFolder,
                    settingName = FormFillAssistanceTarget,
                    requestedValue,
                    requestedStoredValue,
                    settings = before.Select(s => new
                    {
                        uniqueName = s.SettingName,
                        previousDefaultRaw = s.DefaultValue,
                        previousEnvironmentRaw = s.EnvironmentValue
                    }).ToArray()
                });
        }

        private static string? ModeToStoredValue(string? mode) => mode switch
        {
            "default" => "0",
            "off" => "1",
            "on" => "2",
            _ => null
        };

        private static List<FormFillSettingState> ReadFormFillAssistance(IOrganizationService orgService)
        {
            var result = new List<FormFillSettingState>();
            foreach (var name in FormFillAssistanceSettingNames)
            {
                var query = new QueryExpression("settingdefinition")
                {
                    ColumnSet = new ColumnSet("uniquename", "datatype", "defaultvalue", "isoverridable", "overridablelevel"),
                    TopCount = 2
                };
                query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, name);
                var definitions = orgService.RetrieveMultiple(query).Entities;
                if (definitions.Count != 1)
                    throw new InvalidOperationException($"Expected one setting definition for '{name}', found {definitions.Count}.");
                var definition = definitions[0];
                if (definition.GetAttributeValue<OptionSetValue>("datatype")?.Value != 0 ||
                    !definition.GetAttributeValue<bool>("isoverridable") ||
                    definition.GetAttributeValue<OptionSetValue>("overridablelevel")?.Value is not (0 or 1))
                    throw new InvalidOperationException($"'{name}' does not support a numeric environment override.");
                var overrides = new QueryExpression("organizationsetting") { ColumnSet = new ColumnSet("value"), TopCount = 2 };
                overrides.Criteria.AddCondition("settingdefinitionid", ConditionOperator.Equal, definition.Id);
                var rows = orgService.RetrieveMultiple(overrides).Entities;
                if (rows.Count > 1)
                    throw new InvalidOperationException($"Multiple environment overrides exist for '{name}'.");
                var stored = rows.SingleOrDefault()?.GetAttributeValue<string>("value");
                var defaultValue = definition.GetAttributeValue<string>("defaultvalue");
                if (defaultValue is not ("0" or "1" or "2") || stored is not (null or "0" or "1" or "2"))
                    throw new InvalidOperationException($"'{name}' has an unfamiliar value.");
                result.Add(new FormFillSettingState(name, defaultValue, stored, stored ?? defaultValue));
            }
            return result;
        }

        private sealed record FormFillSettingState(
            [property: JsonPropertyName("settingName")] string SettingName,
            [property: JsonPropertyName("defaultValue")] string DefaultValue,
            [property: JsonPropertyName("environmentValue")] string? EnvironmentValue,
            [property: JsonPropertyName("value")] string Value);

        private sealed record DefinitionState(
            string UniqueName,
            string DisplayName,
            string DataType,
            int OverridableLevelCode,
            string OverridableLevel,
            string? DefaultRaw,
            string? EnvironmentRaw)
        {
            internal string? EffectiveRaw => EnvironmentRaw ?? DefaultRaw;
        }
    }
}
