#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class EnvSettingResetOverrideOperations
    {
        private const string GenericPrefix = "setting:";

        internal static async Task<CallToolResult> ResetOverrideAsync(
            ConnectionBundle connection,
            string? target,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string>>? getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var validationError = ValidateTarget(target, out var uniqueName);
            if (validationError != null)
                return validationError;

            var displayTarget = $"{GenericPrefix}{uniqueName}";
            var orgService = connection.OrgService;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (state, readError) = ReadDefinitionState(orgService, uniqueName);
                if (readError != null || state == null)
                    return readError!;

                var defaultParsed = EnvironmentSettingDefinitions.ParseWireValue(state.DefaultRaw, state.DataType);
                var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;

                if (state.OverrideId == null || state.EnvironmentRaw == null)
                {
                    return McpToolResults.Success(
                        $"No environment override exists for '{state.UniqueName}'; already using inherited default value.",
                        new
                        {
                            resource = "env_setting",
                            action = "reset_override",
                            status = "no_changes",
                            scope = "environment",
                            source = "settingdefinition",
                            env = envName,
                            name = displayTarget,
                            uniqueName = state.UniqueName,
                            displayName = state.DisplayName,
                            dataType = state.DataType,
                            overridableLevel = state.OverridableLevel,
                            changed = false,
                            had_override = false,
                            previous_override = (object?)null,
                            defaultValue = defaultParsed,
                            effective_value = defaultParsed,
                            effectiveValue = defaultParsed,
                            environmentValue = (object?)null,
                            app_overrides_untouched = true,
                            user_settings_untouched = true,
                            definition_untouched = true,
                            appOverridesMayApply = state.OverridableLevelCode == 0
                        });
                }

                var previousOverrideParsed = EnvironmentSettingDefinitions.ParseWireValue(state.EnvironmentRaw, state.DataType);

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would reset environment override for '{state.UniqueName}' (removing organizationsetting override '{state.EnvironmentRaw}', restoring inherited default '{state.DefaultRaw ?? "(null)"}') on '{envName}'.",
                        new
                        {
                            resource = "env_setting",
                            action = "reset_override",
                            status = "not_executed",
                            scope = "environment",
                            source = "settingdefinition",
                            env = envName,
                            name = displayTarget,
                            uniqueName = state.UniqueName,
                            displayName = state.DisplayName,
                            dataType = state.DataType,
                            overridableLevel = state.OverridableLevel,
                            changed = false,
                            had_override = true,
                            overrideId = state.OverrideId.Value,
                            previous_override = previousOverrideParsed,
                            previousOverrideRaw = state.EnvironmentRaw,
                            defaultValue = defaultParsed,
                            effective_value = defaultParsed,
                            effectiveValue = defaultParsed,
                            current_effective_value = previousOverrideParsed,
                            app_overrides_untouched = true,
                            user_settings_untouched = true,
                            definition_untouched = true,
                            appOverridesMayApply = state.OverridableLevelCode == 0,
                            backup_path = (string?)null,
                            backupPath = (string?)null
                        });
                }

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                cancellationToken.ThrowIfCancellationRequested();
                var confirmMessage =
                    $"Reset environment override for setting \"{state.UniqueName}\" in {envName}?\n" +
                    $"• Current environment override: {JsonSerializer.Serialize(previousOverrideParsed)} (raw: {state.EnvironmentRaw})\n" +
                    $"• Inherited default after reset: {JsonSerializer.Serialize(defaultParsed)} (raw: {state.DefaultRaw ?? "null"})\n" +
                    "Only the environment override (organizationsetting) will be deleted; the setting definition, app overrides, and user settings will not be modified.\n" +
                    "Backup saved automatically.";

                var blockedDetails = new
                {
                    resource = "env_setting",
                    action = "reset_override",
                    scope = "environment",
                    source = "settingdefinition",
                    env = envName,
                    name = displayTarget,
                    uniqueName = state.UniqueName,
                    changed = false,
                    had_override = true,
                    previous_override = previousOverrideParsed,
                    effective_value = previousOverrideParsed,
                    app_overrides_untouched = true,
                    user_settings_untouched = true,
                    definition_untouched = true
                };

                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser,
                    connection.Context.BypassElicitation,
                    confirmMessage,
                    "confirmResetEnvSettingOverride",
                    "Yes, reset environment override",
                    $"Resetting environment override for '{state.UniqueName}'",
                    unavailableDetails: blockedDetails,
                    cancelledResult: blockedDetails,
                    cancellationToken: cancellationToken,
                    treatFalseAsDeclined: true).ConfigureAwait(false);
                if (blocked != null)
                    return blocked;

                cancellationToken.ThrowIfCancellationRequested();
                var workspace = getWorkspaceFolder != null
                    ? await getWorkspaceFolder().ConfigureAwait(false)
                    : WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory());

                var backupPath = WriteBackup(
                    workspace,
                    connection.EnvFolderName,
                    McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost),
                    displayTarget,
                    state);

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Delete(connection.Context, orgService, "organizationsetting", state.OverrideId.Value);

                try
                {
                    var (after, afterError) = ReadDefinitionState(orgService, state.UniqueName);
                    if (afterError != null || after == null)
                    {
                        return McpToolResults.Partial(
                            $"Reset environment override for '{state.UniqueName}', but reading it back failed.",
                            new
                            {
                                resource = "env_setting",
                                action = "reset_override",
                                status = "reset_readback_failed",
                                scope = "environment",
                                source = "settingdefinition",
                                env = envName,
                                name = displayTarget,
                                uniqueName = state.UniqueName,
                                changed = true,
                                had_override = true,
                                deletedOverrideId = state.OverrideId.Value,
                                previous_override = previousOverrideParsed,
                                previousOverrideRaw = state.EnvironmentRaw,
                                defaultValue = defaultParsed,
                                effective_value = defaultParsed,
                                effectiveValue = defaultParsed,
                                app_overrides_untouched = true,
                                user_settings_untouched = true,
                                definition_untouched = true,
                                backup_path = backupPath,
                                backupPath
                            });
                    }

                    var afterEffectiveParsed = EnvironmentSettingDefinitions.ParseWireValue(after.EffectiveRaw, after.DataType);
                    var afterDefaultParsed = EnvironmentSettingDefinitions.ParseWireValue(after.DefaultRaw, after.DataType);

                    if (after.OverrideId != null || after.EnvironmentRaw != null)
                    {
                        return McpToolResults.Partial(
                            $"Deleted environment override for '{state.UniqueName}', but readback still showed an environment override.",
                            new
                            {
                                resource = "env_setting",
                                action = "reset_override",
                                status = "reset_readback_mismatch",
                                scope = "environment",
                                source = "settingdefinition",
                                env = envName,
                                name = displayTarget,
                                uniqueName = state.UniqueName,
                                dataType = after.DataType,
                                overridableLevel = after.OverridableLevel,
                                changed = true,
                                had_override = true,
                                deletedOverrideId = state.OverrideId.Value,
                                previous_override = previousOverrideParsed,
                                previousOverrideRaw = state.EnvironmentRaw,
                                defaultValue = afterDefaultParsed,
                                effective_value = afterEffectiveParsed,
                                effectiveValue = afterEffectiveParsed,
                                environmentValue = EnvironmentSettingDefinitions.ParseWireValue(after.EnvironmentRaw, after.DataType),
                                app_overrides_untouched = true,
                                user_settings_untouched = true,
                                definition_untouched = true,
                                appOverridesMayApply = after.OverridableLevelCode == 0,
                                backup_path = backupPath,
                                backupPath
                            });
                    }

                    return McpToolResults.Success(
                        $"Reset environment override for '{state.UniqueName}'. Effective environment value is now inherited default {JsonSerializer.Serialize(afterEffectiveParsed)}.",
                        new
                        {
                            resource = "env_setting",
                            action = "reset_override",
                            status = "reset",
                            scope = "environment",
                            source = "settingdefinition",
                            env = envName,
                            name = displayTarget,
                            uniqueName = state.UniqueName,
                            displayName = after.DisplayName,
                            dataType = after.DataType,
                            overridableLevel = after.OverridableLevel,
                            changed = true,
                            had_override = true,
                            deletedOverrideId = state.OverrideId.Value,
                            previous_override = previousOverrideParsed,
                            previousOverrideRaw = state.EnvironmentRaw,
                            defaultValue = afterDefaultParsed,
                            effective_value = afterEffectiveParsed,
                            effectiveValue = afterEffectiveParsed,
                            environmentValue = (object?)null,
                            app_overrides_untouched = true,
                            user_settings_untouched = true,
                            definition_untouched = true,
                            appOverridesMayApply = after.OverridableLevelCode == 0,
                            backup_path = backupPath,
                            backupPath
                        });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial(
                        $"Reset environment override for '{state.UniqueName}', but reading it back failed: {ex.Message}",
                        new
                        {
                            resource = "env_setting",
                            action = "reset_override",
                            status = "reset_readback_failed",
                            scope = "environment",
                            source = "settingdefinition",
                            env = envName,
                            name = displayTarget,
                            uniqueName = state.UniqueName,
                            changed = true,
                            had_override = true,
                            deletedOverrideId = state.OverrideId.Value,
                            previous_override = previousOverrideParsed,
                            previousOverrideRaw = state.EnvironmentRaw,
                            defaultValue = defaultParsed,
                            effective_value = defaultParsed,
                            effectiveValue = defaultParsed,
                            app_overrides_untouched = true,
                            user_settings_untouched = true,
                            definition_untouched = true,
                            backup_path = backupPath,
                            backupPath
                        });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult? ValidateTarget(string? target, out string uniqueName)
        {
            uniqueName = string.Empty;
            var trimmed = target?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return McpToolResults.Error(
                    "target is required for env_setting reset_override.",
                    "Provide 'setting:<UniqueName>' from manage_admin(resource='env_setting', action='list_definitions').");
            }

            if (trimmed.StartsWith("app:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("appsetting:", StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error(
                    $"App-scoped target '{trimmed}' is not supported by env_setting reset_override.",
                    "env_setting reset_override only removes environment-level (organizationsetting) overrides using 'setting:<UniqueName>' and never modifies app overrides.");
            }

            if (OrgDbSettings.IsRawTarget(trimmed) || OrgDbSettings.FindCurated(trimmed) != null)
            {
                return McpToolResults.Error(
                    $"OrgDB setting '{trimmed}' does not use organizationsetting overrides and cannot be reset with reset_override.",
                    "Use manage_admin(resource='env_setting', action='set') or action='undo' for OrgDB settings.");
            }

            if (OrganizationSettings.IsDirectOrganizationSetting(trimmed))
            {
                return McpToolResults.Error(
                    $"Direct organization setting '{trimmed}' does not use organizationsetting overrides and cannot be reset with reset_override.",
                    "Use manage_admin(resource='env_setting', action='set') or action='undo' for organization table settings.");
            }

            if (EnvironmentSettingDefinitions.FindAlias(trimmed) is { } alias)
            {
                return McpToolResults.Error(
                    $"env_setting reset_override requires an explicit 'setting:<UniqueName>' target (got curated alias '{trimmed}').",
                    $"Use target='setting:{alias.SettingUniqueName}'.");
            }

            if (!EnvironmentSettingDefinitions.TryParseGenericTarget(trimmed, out uniqueName))
            {
                return McpToolResults.Error(
                    $"Invalid target '{trimmed}' for env_setting reset_override. Expected 'setting:<UniqueName>'.",
                    "Call manage_admin(resource='env_setting', action='list_definitions') to find environment-overridable setting definitions.");
            }

            return null;
        }

        private static (ResetDefinitionState? State, CallToolResult? Error) ReadDefinitionState(
            IOrganizationService orgService,
            string uniqueName)
        {
            var query = new QueryExpression("settingdefinition")
            {
                ColumnSet = new ColumnSet("uniquename", "displayname", "datatype", "defaultvalue", "isoverridable", "overridablelevel", "statecode"),
                TopCount = 2
            };
            query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, uniqueName);
            var defs = orgService.RetrieveMultiple(query).Entities;

            if (defs.Count == 0)
            {
                return (null, McpToolResults.Error(
                    $"Setting definition '{uniqueName}' was not found.",
                    "Call manage_admin(resource='env_setting', action='list_definitions') to discover valid setting unique names."));
            }

            if (defs.Count > 1)
            {
                return (null, McpToolResults.Error(
                    $"Multiple setting definitions matched '{uniqueName}'. Refusing ambiguous reset_override."));
            }

            var def = defs[0];
            var actualUniqueName = def.GetAttributeValue<string>("uniquename") ?? uniqueName;
            var displayName = def.GetAttributeValue<string>("displayname") ?? actualUniqueName;
            var isOverridable = def.GetAttributeValue<bool?>("isoverridable") ?? false;
            var isReadOnly = def.GetAttributeValue<bool?>("isreadonly") ?? false;
            var stateCode = def.GetAttributeValue<OptionSetValue>("statecode")?.Value;
            var levelCode = def.GetAttributeValue<OptionSetValue>("overridablelevel")?.Value ?? -1;

            if (isReadOnly || !isOverridable)
            {
                return (null, McpToolResults.Error(
                    $"Setting definition '{actualUniqueName}' is read-only / not overridable and cannot be reset at the environment level.",
                    "Only environment-overridable setting definitions (isoverridable=true, overridablelevel in 0 or 1) support reset_override."));
            }

            if (stateCode.HasValue && stateCode.Value != 0)
            {
                return (null, McpToolResults.Error(
                    $"Setting definition '{actualUniqueName}' is inactive (statecode={stateCode.Value}) and cannot be modified."));
            }

            if (levelCode == 2)
            {
                return (null, McpToolResults.Error(
                    $"Setting definition '{actualUniqueName}' is App Only (overridablelevel=App Only) and does not support environment-level overrides.",
                    "env_setting reset_override only operates on environment-level overrides and never modifies app-scoped overrides."));
            }

            if (levelCode is not (0 or 1))
            {
                return (null, McpToolResults.Error(
                    $"Setting definition '{actualUniqueName}' cannot be overridden at the environment level (overridablelevel={levelCode})."));
            }

            var overrideQuery = new QueryExpression("organizationsetting")
            {
                ColumnSet = new ColumnSet("organizationsettingid", "value"),
                TopCount = 2
            };
            overrideQuery.Criteria.AddCondition("settingdefinitionid", ConditionOperator.Equal, def.Id);
            var rows = orgService.RetrieveMultiple(overrideQuery).Entities;
            if (rows.Count > 1)
            {
                return (null, McpToolResults.Error(
                    $"Multiple environment overrides exist for '{actualUniqueName}'. Refusing ambiguous reset_override."));
            }

            var overrideRow = rows.SingleOrDefault();
            var dataType = EnvironmentSettingDefinitions.FormatDataType(def.GetAttributeValue<OptionSetValue>("datatype")?.Value);
            var defaultRaw = def.GetAttributeValue<string>("defaultvalue");
            var envRaw = overrideRow?.GetAttributeValue<string>("value");

            return (new ResetDefinitionState(
                def.Id,
                actualUniqueName,
                displayName,
                dataType,
                levelCode,
                EnvironmentSettingDefinitions.FormatOverridableLevel(levelCode),
                defaultRaw,
                overrideRow?.Id,
                envRaw), null);
        }

        private static string WriteBackup(
            string workspace,
            string envFolder,
            string? environmentHost,
            string displayTarget,
            ResetDefinitionState state)
        {
            var safeName = string.Concat(displayTarget.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder: workspace,
                envFolder: envFolder,
                environmentHost: environmentHost,
                tool: "manage_admin",
                resource: "env_setting",
                action: "reset_override",
                objectId: state.OverrideId ?? Guid.Empty,
                objectName: safeName,
                undoSupported: true,
                suffixWithExt: $"{safeName}.reset_override.json",
                data: new
                {
                    source = "settingdefinition",
                    env = envFolder,
                    settingName = displayTarget,
                    uniqueName = state.UniqueName,
                    dataType = state.DataType,
                    previousDefaultRaw = state.DefaultRaw,
                    previousEnvironmentRaw = state.EnvironmentRaw,
                    removedOverrideId = state.OverrideId,
                    requestedAction = "reset_override"
                });
        }

        private sealed record ResetDefinitionState(
            Guid DefinitionId,
            string UniqueName,
            string DisplayName,
            string DataType,
            int OverridableLevelCode,
            string OverridableLevel,
            string? DefaultRaw,
            Guid? OverrideId,
            string? EnvironmentRaw)
        {
            internal string? EffectiveRaw => EnvironmentRaw ?? DefaultRaw;
        }
    }
}
