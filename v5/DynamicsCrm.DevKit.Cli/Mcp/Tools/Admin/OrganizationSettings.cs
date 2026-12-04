#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class OrganizationSettings
    {
        private static readonly Setting DuplicateDetection = new("is_duplicate_detection_enabled", "isduplicatedetectionenabled", "Duplicate detection");

        private static readonly Setting[] Settings =
        [
            new("quick_find_record_limit_enabled", "quickfindrecordlimitenabled", "Quick Find record limit"),
            new("is_auto_save_enabled", "isautosaveenabled", "AutoSave for model-driven forms"),
            new("modern_advanced_find_enabled", "modernadvancedfindfiltering", "Modern Advanced Find"),
            new("allow_users_hiding_system_views", "allowusershidingsystemviews", "Allow users to hide System Views"),
            DuplicateDetection,
            new("duplicate_detection_on_create_update", "isduplicatedetectionenabledforonlinecreateupdate",
                "Duplicate detection during online create/update", RequiresEnabled: DuplicateDetection),
            new("max_records_for_export_to_excel", "maxrecordsforexporttoexcel", "Maximum rows for Excel export",
                SettingType.Integer, Min: 0, Max: int.MaxValue, Unit: "rows"),
            new("plugin_trace_log", "plugintracelogsetting", "Plug-in Trace Log", SettingType.Choice,
                Choices: [new("off", 0), new("exception", 1), new("all", 2)]),
            new("max_upload_file_size_bytes", "maxuploadfilesize", "Maximum attachment upload size", SettingType.Integer,
                Min: 1, Max: 131_072_000, Unit: "bytes")
        ];

        internal static CallToolResult Run(ConnectionBundle connection, string action, string? target,
            JsonElement? value, bool dryRun, CancellationToken cancellationToken)
        {
            var trimmedTarget = target?.Trim();
            if (string.Equals(trimmedTarget, "is_audit_enabled", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmedTarget, "is_user_access_audit_enabled", StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error(
                    $"Organization audit setting '{trimmedTarget}' moved to manage_admin(resource='audit').",
                    "Use manage_admin(resource='audit', action='status'|'set_org') instead.");
            if (string.Equals(trimmedTarget, "form_fill_assistance", StringComparison.OrdinalIgnoreCase))
                return FormFillAssistance.Run(connection, action, value, dryRun, cancellationToken);
            var setting = Settings.FirstOrDefault(item => string.Equals(item.Name, target?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (action != "list" && setting == null)
                return McpToolResults.Error(string.IsNullOrWhiteSpace(target) ? "target is required for org_setting detail or set."
                        : $"Unsupported organization setting '{target.Trim()}'.",
                    "Call manage_admin(resource='org_setting', action='list') to discover valid setting names.");

            object? desired = null;
            if (action == "set" && !TryReadInput(setting!, value, out desired))
                return McpToolResults.Error($"payload.value for '{setting!.Name}' must be {setting.InputDescription}.");

            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var organizationId = ((WhoAmIResponse)orgService.Execute(new WhoAmIRequest())).OrganizationId;
                if (organizationId == Guid.Empty)
                    return McpToolResults.Error("Dataverse did not return an organization ID for this connection.");

                var columns = action == "list"
                    ? new ColumnSet(Settings.Select(item => item.Column).ToArray())
                    : new ColumnSet(setting!.Column);
                if (action == "set" && setting!.RequiresEnabled is { } required)
                    columns.AddColumn(required.Column);

                var organization = orgService.Retrieve("organization", organizationId, columns);
                if (action != "set")
                {
                    var selected = action == "list" ? Settings : [setting!];
                    return McpToolResults.Success($"Read {selected.Length + (action == "list" ? 1 : 0)} organization setting(s).", new
                    {
                        action, status = "success", organizationId, env = connection.EnvFolderName,
                        settings = selected.Select(item => (object)new
                        {
                            name = item.Name, label = item.Label, type = item.Type.ToString().ToLowerInvariant(),
                            value = ReadValue(item, organization), allowedValues = item.Choices?.Select(choice => choice.Name).ToArray(),
                            min = item.Min, max = item.Max, unit = item.Unit, requiresEnabled = item.RequiresEnabled?.Name
                        }).Concat(action == "list" ? new[] { FormFillAssistance.CatalogEntry } : Array.Empty<object>()).ToArray()
                    });
                }

                var change = setting!;
                var before = ReadValue(change, organization);
                object Details(string status, object? current = null) => new
                {
                    action, status, organizationId, env = connection.EnvFolderName, name = change.Name,
                    previousValue = before, requestedValue = desired, currentValue = current
                };
                if (before == null)
                    return McpToolResults.Error($"Dataverse did not return a recognized value for '{change.Name}'.",
                        details: Details("value_unavailable"));
                if (desired is true && !PrerequisiteEnabled(change, organization))
                    return McpToolResults.Error($"Enable '{change.RequiresEnabled!.Name}' before enabling '{change.Name}'.",
                        details: Details("prerequisite_disabled", before));
                if (Equals(before, desired))
                    return McpToolResults.Success($"Organization setting '{change.Name}' already has the requested value.", Details("no_changes", before));
                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would change '{change.Name}' from {JsonSerializer.Serialize(before)} to {JsonSerializer.Serialize(desired)} on '{connection.EnvFolderName}'.",
                        Details("not_executed", before));
                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                cancellationToken.ThrowIfCancellationRequested();
                var storedValue = change.Type == SettingType.Choice
                    ? new OptionSetValue(change.Choices!.Single(option => option.Name == (string)desired!).Value)
                    : desired!;
                DataverseMutationExecutor.Update(connection.Context, orgService,
                    new Entity("organization", organizationId) { [change.Column] = storedValue });

                try
                {
                    var readback = orgService.Retrieve("organization", organizationId, columns);
                    var current = ReadValue(change, readback);
                    if (!Equals(current, desired) || (desired is true && !PrerequisiteEnabled(change, readback)))
                        return McpToolResults.Partial($"Dataverse accepted the update for '{change.Name}', but the requested setting could not be verified.",
                            Details("updated_readback_mismatch", current));
                    return McpToolResults.Success($"Updated and verified organization setting '{change.Name}'.", Details("updated", current));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial($"Dataverse accepted the update for '{change.Name}', but reading it back failed: {ex.Message}",
                        Details("updated_readback_failed"));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static bool PrerequisiteEnabled(Setting setting, Entity organization) =>
            setting.RequiresEnabled == null || organization.GetAttributeValue<bool?>(setting.RequiresEnabled.Column) == true;

        private static object? ReadValue(Setting setting, Entity organization) =>
            (setting.Type, organization.Attributes.TryGetValue(setting.Column, out var value) ? value : null) switch
            {
                (SettingType.Boolean, bool flag) => flag,
                (SettingType.Integer, int number) => number,
                (SettingType.Choice, OptionSetValue option) => setting.Choices!.FirstOrDefault(choice => choice.Value == option.Value)?.Name,
                _ => null
            };

        private static bool TryReadInput(Setting setting, JsonElement? input, out object? value)
        {
            value = (setting.Type, input) switch
            {
                (SettingType.Boolean, { ValueKind: JsonValueKind.True or JsonValueKind.False } flag) => flag.GetBoolean(),
                (SettingType.Integer, { ValueKind: JsonValueKind.Number } number) when number.TryGetInt32(out var integer) &&
                    integer >= setting.Min && integer <= setting.Max => integer,
                (SettingType.Choice, { ValueKind: JsonValueKind.String } choice) => setting.Choices!
                    .FirstOrDefault(option => string.Equals(option.Name, choice.GetString()?.Trim(), StringComparison.OrdinalIgnoreCase))?.Name,
                _ => null
            };
            return value != null;
        }

        private enum SettingType { Boolean, Choice, Integer }

        private sealed record Choice(string Name, int Value);

        private sealed record Setting(string Name, string Column, string Label, SettingType Type = SettingType.Boolean,
            Choice[]? Choices = null, int? Min = null, int? Max = null, string? Unit = null, Setting? RequiresEnabled = null)
        {
            internal string InputDescription => Type switch
            {
                SettingType.Boolean => "a JSON Boolean (true or false)",
                SettingType.Choice => $"one of {string.Join(", ", Choices!.Select(option => $"'{option.Name}'"))}",
                _ => $"an integer from {Min} to {Max} {Unit}".TrimEnd()
            };
        }
    }
}
