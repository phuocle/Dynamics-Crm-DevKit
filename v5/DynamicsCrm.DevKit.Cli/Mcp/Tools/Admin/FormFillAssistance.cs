#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class FormFillAssistance
    {
        private static readonly string[] SettingNames =
        [
            "FormPredictEnabled", "FormPredictSmartPasteEnabledOnByDefault",
            "FormFillFileUploadEnabled", "FormFillBarUXEnabled"
        ];
        internal static object CatalogEntry => new
        {
            name = "form_fill_assistance", label = "AI Form fill assistance", type = "choice",
            allowedValues = new[] { "on", "off", "default" }, scope = "environment",
            detailRequired = true, settingNames = SettingNames
        };

        internal static CallToolResult Run(ConnectionBundle connection, string action, JsonElement? value,
            bool dryRun, CancellationToken cancellationToken)
        {
            var mode = value is { ValueKind: JsonValueKind.String } input ? input.GetString()?.Trim().ToLowerInvariant() : null;
            if (action == "set" && mode is not ("on" or "off" or "default"))
                return McpToolResults.Error("payload.value for form_fill_assistance must be 'on', 'off', or 'default'.");
            var applied = false;
            var before = new List<SettingState>();
            object Details(string status, IReadOnlyList<SettingState>? current = null) => new
            {
                resource = "org_setting", name = "form_fill_assistance", action, status, scope = "environment",
                env = connection.EnvFolderName, requestedValue = mode,
                requestedStoredValue = ToStoredValue(mode),
                previousSettings = before, currentSettings = current,
                appOverridesMayApply = true
            };
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                before = Read(connection.OrgService);
                if (action == "detail")
                    return McpToolResults.Success("Read environment AI Form fill assistance settings.", Details("success", before));
                var desired = ToStoredValue(mode)!;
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
                DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, transaction);
                applied = true;
                var after = Read(connection.OrgService);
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

        private static string? ToStoredValue(string? mode) => mode switch
        {
            "default" => "0",
            "off" => "1",
            "on" => "2",
            _ => null
        };

        private static List<SettingState> Read(IOrganizationService orgService)
        {
            var result = new List<SettingState>();
            foreach (var name in SettingNames)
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
                result.Add(new SettingState(name, defaultValue, stored, stored ?? defaultValue));
            }
            return result;
        }

        internal sealed record SettingState(
            [property: JsonPropertyName("settingName")] string SettingName,
            [property: JsonPropertyName("defaultValue")] string DefaultValue,
            [property: JsonPropertyName("environmentValue")] string? EnvironmentValue,
            [property: JsonPropertyName("value")] string Value);
    }
}
