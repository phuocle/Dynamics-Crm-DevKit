#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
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
        internal const string SettingSnapshotKind = "manage_app.setting_snapshot";
        internal const string SettingBatchSnapshotKind = "manage_app.settings_batch_snapshot";

        internal static CallToolResult Apply(IOrganizationService orgService, McpDryRunOptions options,
            McpExecutionContext context, string action, Entity app, string? settingName, JsonElement? value,
            int maxRecords, string? solutionName,
            string? filter = null, bool? overridableOnly = null, bool overriddenOnly = false, bool includeHidden = true,
            string? workspaceFolder = null, string? envFolder = null, string? environmentHost = null)
        {
            settingName = string.IsNullOrWhiteSpace(settingName) ? null : settingName.Trim();
            if (action is "set_setting" or "reset_setting" && string.IsNullOrWhiteSpace(settingName))
                return McpToolResults.Error($"payload.setting_name is required for {action}. Use the setting definition unique name.");

            var settings = ReadSettings(orgService, app.Id, settingName);
            if (!string.IsNullOrEmpty(settingName) && settings.Count == 0)
                return McpToolResults.Error($"Setting '{settingName}' was not found.", "Use get_settings to discover setting names.");

            if (action == "get_settings")
            {
                var filtered = settings.AsEnumerable();
                if (string.IsNullOrEmpty(settingName))
                {
                    var effectiveOverridableOnly = overridableOnly ?? true;
                    if (effectiveOverridableOnly)
                        filtered = filtered.Where(s => s.canOverrideForApp);
                    if (overriddenOnly)
                        filtered = filtered.Where(s => s.appSettingId != null);
                    if (!includeHidden)
                        filtered = filtered.Where(s => !s.isHidden);
                    if (!string.IsNullOrWhiteSpace(filter))
                    {
                        var term = filter.Trim();
                        filtered = filtered.Where(s =>
                            s.settingName.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            (s.displayName?.IndexOf(term, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0);
                    }
                }

                var list = filtered.ToList();
                var limit = Math.Clamp(maxRecords <= 0 ? 100 : maxRecords, 1, 500);
                return McpToolResults.Success($"Found {list.Count} setting(s) for App '{app.GetAttributeValue<string>("name")}'.",
                    new
                    {
                        action, appModuleId = app.Id, appName = app.GetAttributeValue<string>("name"),
                        status = "success", totalCount = list.Count, truncated = list.Count > limit,
                        settings = list.Take(limit).Select(FormatPublicEntry).ToArray()
                    });
            }

            var before = settings.Single();
            if (action == "reset_setting")
                return ResetSetting(orgService, options, context, app, before, workspaceFolder, envFolder, environmentHost);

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
            string? backupPath = null;
            var after = before;
            if (changed && options.DryRun)
                status = "not_executed";
            else if (changed)
            {
                if (!string.IsNullOrWhiteSpace(workspaceFolder))
                {
                    backupPath = WriteSettingBackup(workspaceFolder, envFolder,
                        McpUndoPipeline.ResolveHost(orgService, environmentHost),
                        app, before, action: "set_setting", requestedRaw: wireValue);
                }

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
                if (published == false && !PublishHelper.IsPublishSuppressed)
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
                        return McpToolResults.Error($"App setting was saved{(published == true ? " and published" : "")}, but verification failed: {ex.Message}",
                            "Call get_settings to inspect the current value before retrying.");
                    }
                }
            }

            var result = new
            {
                action, appModuleId = app.Id, appName = app.GetAttributeValue<string>("name"),
                settingName = before.settingName, before.dataType, status,
                previousValue = before.effectiveValue, previousAppValue = before.appValue,
                value = requestedValue, setting = FormatPublicEntry(after), published, backupPath, nextStep
            };
            var summary = $"App '{result.appName}', setting '{before.settingName}': {status}." + (published == false && PublishHelper.IsPublishSuppressed ? " " + PublishHelper.Skipped : "");
            return options.DryRun ? McpToolResults.DryRun(summary, result) : McpToolResults.Success(summary, result);
        }

        private static CallToolResult ResetSetting(
            IOrganizationService orgService,
            McpDryRunOptions options,
            McpExecutionContext context,
            Entity app,
            SettingEntry before,
            string? workspaceFolder,
            string? envFolder,
            string? environmentHost)
        {
            var appName = app.GetAttributeValue<string>("name");
            if (before.appSettingId == null)
            {
                return McpToolResults.Success(
                    $"App '{appName}', setting '{before.settingName}': no_changes (no app-level override exists).",
                    new
                    {
                        action = "reset_setting", appModuleId = app.Id, appName,
                        settingName = before.settingName, before.dataType, status = "no_changes",
                        previousValue = before.effectiveValue, previousAppValue = (object?)null,
                        effectiveValue = before.effectiveValue, source = before.source,
                        setting = FormatPublicEntry(before)
                    });
            }

            if (before.isManagedOverride == true)
            {
                return McpToolResults.Error(
                    $"App setting override '{before.settingName}' on App '{appName}' is managed and cannot be deleted.",
                    "Use set_setting to apply an unmanaged override value instead.");
            }

            var fallbackSource = before.environmentValue != null ? "environment" : "default";
            var fallbackValue = before.environmentValue ?? before.defaultValue;
            if (options.DryRun || context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would reset App '{appName}', setting '{before.settingName}' from {JsonSerializer.Serialize(before.appValue)} back to {fallbackSource} value {JsonSerializer.Serialize(fallbackValue)}.",
                    new
                    {
                        action = "reset_setting", appModuleId = app.Id, appName,
                        settingName = before.settingName, before.dataType, status = "not_executed",
                        previousValue = before.effectiveValue, previousAppValue = before.appValue,
                        effectiveValue = fallbackValue, source = fallbackSource,
                        setting = FormatPublicEntry(before)
                    });
            }

            string? backupPath = null;
            if (!string.IsNullOrWhiteSpace(workspaceFolder))
            {
                backupPath = WriteSettingBackup(workspaceFolder, envFolder,
                    McpUndoPipeline.ResolveHost(orgService, environmentHost),
                    app, before, action: "reset_setting", requestedRaw: null);
            }

            DataverseMutationExecutor.Delete(context, orgService, "appsetting", before.appSettingId.Value);
            var published = PublishHelper.PublishAppModule(context, orgService, app.Id);
            if (PublishHelper.Failed(published))
            {
                return McpToolResults.Success(
                    $"App '{appName}', setting '{before.settingName}': reset_publish_failed.",
                    new
                    {
                        action = "reset_setting", appModuleId = app.Id, appName,
                        settingName = before.settingName, before.dataType, status = "reset_publish_failed",
                        previousValue = before.effectiveValue, previousAppValue = before.appValue,
                        effectiveValue = fallbackValue, source = fallbackSource,
                        published = false, backupPath,
                        nextStep = $"App override deleted. Publish the App with manage_admin(resource='publish', payload={{appmodules:'{app.Id:D}'}}), then call get_settings."
                    });
            }

            var after = ReadSettings(orgService, app.Id, before.settingName).Single();
            if (after.appSettingId != null)
            {
                return McpToolResults.Error(
                    $"App setting override '{before.settingName}' was deleted{(published ? " and published" : "")}, but readback still shows an app override.",
                    "Call get_settings to inspect the current value before retrying.");
            }

            return McpToolResults.Success(
                $"Reset App '{appName}', setting '{before.settingName}' to {after.source} value ({JsonSerializer.Serialize(after.effectiveValue)})." + (published ? "" : " " + PublishHelper.Skipped),
                new
                {
                    action = "reset_setting", appModuleId = app.Id, appName,
                    settingName = before.settingName, before.dataType, status = "reset",
                    previousValue = before.effectiveValue, previousAppValue = before.appValue,
                    effectiveValue = after.effectiveValue, source = after.source,
                    setting = FormatPublicEntry(after), published, backupPath
                });
        }

        internal static CallToolResult Undo(
            IOrganizationService orgService,
            McpDryRunOptions options,
            McpExecutionContext context,
            Entity app,
            LoadedBackupEnvelope loaded)
        {
            var data = loaded.Envelope.Data;
            var backupAppId = McpUndoPipeline.GetGuid(data, "appModuleId");
            if (!backupAppId.HasValue || backupAppId.Value != app.Id)
                return McpToolResults.Error(
                    $"backup app ID does not match current app. BackupAppModuleId: {backupAppId}. CurrentAppModuleId: {app.Id}.");

            var settingName = McpUndoPipeline.GetString(data, "settingName");
            if (string.IsNullOrWhiteSpace(settingName))
                return McpToolResults.Error("App setting backup is missing 'settingName'.");

            var previousAppRaw = McpUndoPipeline.GetString(data, "previousAppRaw");
            var appName = app.GetAttributeValue<string>("name");
            var appUniqueName = app.GetAttributeValue<string>("uniquename");
            if (string.IsNullOrWhiteSpace(appUniqueName))
                return McpToolResults.Error("The selected App has no unique name. Cannot undo App-scoped setting.");

            if (options.DryRun || context.MutationsBlocked)
            {
                var targetDesc = previousAppRaw != null
                    ? $"restore app override '{previousAppRaw}'"
                    : "remove app override (revert to environment/default)";
                return McpToolResults.DryRun(
                    $"Would UNDO App '{appName}', setting '{settingName}': {targetDesc} from '{loaded.ResolvedPath}'.",
                    new
                    {
                        action = "undo", status = "not_executed", appModuleId = app.Id, appName,
                        settingName, restoredAppRaw = previousAppRaw, backupPath = loaded.ResolvedPath
                    });
            }

            if (previousAppRaw != null)
            {
                var request = new OrganizationRequest("SaveSettingValue")
                {
                    ["AppUniqueName"] = appUniqueName,
                    ["SettingName"] = settingName,
                    ["Value"] = previousAppRaw
                };
                DataverseMutationExecutor.Execute(context, orgService, request);
            }
            else
            {
                var current = ReadSettings(orgService, app.Id, settingName).SingleOrDefault();
                if (current?.appSettingId != null)
                {
                    if (current.isManagedOverride == true)
                        return McpToolResults.Error($"Cannot undo '{settingName}': current app override is managed.");
                    DataverseMutationExecutor.Delete(context, orgService, "appsetting", current.appSettingId.Value);
                }
            }

            var published = PublishHelper.PublishAppModule(context, orgService, app.Id);
            var after = ReadSettings(orgService, app.Id, settingName).SingleOrDefault();
            return McpToolResults.Success(
                $"Undid App '{appName}', setting '{settingName}' from '{loaded.ResolvedPath}'{PublishHelper.Suffix(published)}",
                new
                {
                    action = "undo", status = PublishHelper.Status(published, "undone"),
                    appModuleId = app.Id, appName, settingName,
                    restoredAppRaw = previousAppRaw,
                    effectiveValue = after?.effectiveValue,
                    source = after?.source,
                    published,
                    backupPath = loaded.ResolvedPath
                });
        }

        internal static CallToolResult ApplyBatch(
            IOrganizationService orgService,
            McpDryRunOptions options,
            McpExecutionContext context,
            Entity app,
            JsonElement? settingsObj,
            string? solutionName,
            string? workspaceFolder = null,
            string? envFolder = null,
            string? environmentHost = null)
        {
            if (settingsObj is not { ValueKind: JsonValueKind.Object } obj)
                return McpToolResults.Error("payload.settings is required for set_settings and must be a non-empty JSON object mapping setting_name to value.");

            var requested = new List<(string Name, JsonElement Value)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in obj.EnumerateObject())
            {
                var key = prop.Name?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(key))
                    return McpToolResults.Error("payload.settings cannot contain empty setting names.");
                if (!seen.Add(key))
                    return McpToolResults.Error($"payload.settings contains duplicate setting name '{key}'.");
                requested.Add((key, prop.Value));
            }
            if (requested.Count == 0)
                return McpToolResults.Error("payload.settings must contain at least one setting.");
            if (requested.Count > 50)
                return McpToolResults.Error($"payload.settings supports at most 50 settings per batch (received {requested.Count}).");

            var uniqueName = app.GetAttributeValue<string>("uniquename");
            if (string.IsNullOrWhiteSpace(uniqueName))
                return McpToolResults.Error("The selected App has no unique name. Cannot save App-scoped settings.");

            var appName = app.GetAttributeValue<string>("name");
            var allSettings = ReadSettings(orgService, app.Id, null);
            var byName = allSettings.ToDictionary(s => s.settingName, StringComparer.OrdinalIgnoreCase);

            var errors = new List<string>();
            var planned = new List<(SettingEntry Before, string WireValue, object? RequestedValue, bool Changed)>();
            foreach (var (name, val) in requested)
            {
                if (!byName.TryGetValue(name, out var before))
                {
                    errors.Add($"Setting '{name}' was not found.");
                    continue;
                }
                if (!before.canOverrideForApp)
                {
                    errors.Add($"Setting '{before.settingName}' cannot be overridden at App level.");
                    continue;
                }
                if (!MatchesType(val, before.dataType))
                {
                    errors.Add($"Value for '{before.settingName}' must be a JSON {before.dataType}.");
                    continue;
                }
                var wireValue = val.ValueKind == JsonValueKind.String ? val.GetString()! : val.GetRawText();
                var parsedValue = ParseStored(wireValue, before.dataType);
                var changed = before.appSettingId == null || !Equals(before.appValue, parsedValue);
                planned.Add((before, wireValue, parsedValue, changed));
            }

            if (errors.Count > 0)
                return McpToolResults.Error(
                    $"Batch set_settings validation failed ({errors.Count} error(s)) — no settings were written: {string.Join(" ", errors)}",
                    "Fix the invalid setting name(s) or value type(s) and retry. Use get_settings to inspect definitions.");

            var changedItems = planned.Where(p => p.Changed).ToList();
            var unchangedCount = planned.Count - changedItems.Count;

            string? solutionUniqueName = null;
            if (changedItems.Count > 0 && !string.IsNullOrWhiteSpace(solutionName))
            {
                var solution = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                if (!solution.IsSuccess)
                    return McpToolResults.Error(solution.Error);
                solutionUniqueName = solution.UniqueName;
            }

            if (changedItems.Count == 0)
            {
                return McpToolResults.Success(
                    $"App '{appName}': no_changes — all {planned.Count} setting(s) already have the requested app override values.",
                    new
                    {
                        action = "set_settings", appModuleId = app.Id, appName, status = "no_changes",
                        updatedCount = 0, unchangedCount,
                        settings = planned.Select(p => FormatPublicEntry(p.Before)).ToArray()
                    });
            }

            if (options.DryRun || context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would update {changedItems.Count} app setting(s) on App '{appName}' ({unchangedCount} unchanged) {(PublishHelper.IsPublishSuppressed ? "without publishing" : "and publish once")}.",
                    new
                    {
                        action = "set_settings", appModuleId = app.Id, appName, status = "not_executed",
                        updatedCount = changedItems.Count, unchangedCount,
                        plannedChanges = changedItems.Select(p => new
                        {
                            settingName = p.Before.settingName,
                            dataType = p.Before.dataType,
                            previousValue = p.Before.effectiveValue,
                            previousAppValue = p.Before.appValue,
                            requestedValue = p.RequestedValue
                        }).ToArray()
                    });
            }

            string? backupPath = null;
            if (!string.IsNullOrWhiteSpace(workspaceFolder))
            {
                backupPath = WriteBatchSettingBackup(workspaceFolder, envFolder,
                    McpUndoPipeline.ResolveHost(orgService, environmentHost),
                    app, changedItems);
            }

            foreach (var item in changedItems)
            {
                var request = new OrganizationRequest("SaveSettingValue")
                {
                    ["AppUniqueName"] = uniqueName,
                    ["SettingName"] = item.Before.settingName,
                    ["Value"] = item.WireValue
                };
                if (solutionUniqueName != null)
                    request["SolutionUniqueName"] = solutionUniqueName;
                DataverseMutationExecutor.Execute(context, orgService, request);
            }

            var published = PublishHelper.PublishAppModule(context, orgService, app.Id);
            if (PublishHelper.Failed(published))
            {
                return McpToolResults.Success(
                    $"Saved {changedItems.Count} app setting(s) on App '{appName}', but publishing failed.",
                    new
                    {
                        action = "set_settings", appModuleId = app.Id, appName, status = "updated_publish_failed",
                        updatedCount = changedItems.Count, unchangedCount, published = false, backupPath,
                        nextStep = $"App settings were saved. Publish the App with manage_admin(resource='publish', payload={{appmodules:'{app.Id:D}'}}), then call get_settings."
                    });
            }

            var afterMap = ReadSettings(orgService, app.Id, null).ToDictionary(s => s.settingName, StringComparer.OrdinalIgnoreCase);
            var updatedEntries = planned
                .Select(p => afterMap.TryGetValue(p.Before.settingName, out var after) ? FormatPublicEntry(after) : FormatPublicEntry(p.Before))
                .ToArray();

            return McpToolResults.Success(
                $"Updated {changedItems.Count} app setting(s) on App '{appName}' ({unchangedCount} unchanged){PublishHelper.Suffix(published)}",
                new
                {
                    action = "set_settings", appModuleId = app.Id, appName, status = "updated",
                    updatedCount = changedItems.Count, unchangedCount, published, backupPath,
                    settings = updatedEntries
                });
        }

        internal static CallToolResult UndoBatch(
            IOrganizationService orgService,
            McpDryRunOptions options,
            McpExecutionContext context,
            Entity app,
            LoadedBackupEnvelope loaded)
        {
            var data = loaded.Envelope.Data;
            var backupAppId = McpUndoPipeline.GetGuid(data, "appModuleId");
            if (!backupAppId.HasValue || backupAppId.Value != app.Id)
                return McpToolResults.Error(
                    $"backup app ID does not match current app. BackupAppModuleId: {backupAppId}. CurrentAppModuleId: {app.Id}.");

            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "entries", out var entriesEl) || entriesEl.ValueKind != JsonValueKind.Array)
                return McpToolResults.Error("Batch app settings backup is missing 'entries' array.");

            var items = new List<(string SettingName, string? PreviousAppRaw)>();
            foreach (var entry in entriesEl.EnumerateArray())
            {
                var name = McpUndoPipeline.GetString(entry, "settingName");
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                items.Add((name, McpUndoPipeline.GetString(entry, "previousAppRaw")));
            }
            if (items.Count == 0)
                return McpToolResults.Error("Batch app settings backup contains no restorable entries.");

            var appName = app.GetAttributeValue<string>("name");
            var appUniqueName = app.GetAttributeValue<string>("uniquename");
            if (string.IsNullOrWhiteSpace(appUniqueName))
                return McpToolResults.Error("The selected App has no unique name. Cannot undo App-scoped settings.");

            if (options.DryRun || context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UNDO {items.Count} app setting(s) on App '{appName}' from '{loaded.ResolvedPath}'.",
                    new
                    {
                        action = "undo", status = "not_executed", appModuleId = app.Id, appName,
                        restoredCount = items.Count,
                        restoredSettings = items.Select(i => new { settingName = i.SettingName, restoredAppRaw = i.PreviousAppRaw }).ToArray(),
                        backupPath = loaded.ResolvedPath
                    });
            }

            var currentByName = ReadSettings(orgService, app.Id, null)
                .ToDictionary(s => s.settingName, StringComparer.OrdinalIgnoreCase);

            foreach (var (settingName, previousAppRaw) in items)
            {
                if (previousAppRaw != null)
                {
                    var request = new OrganizationRequest("SaveSettingValue")
                    {
                        ["AppUniqueName"] = appUniqueName,
                        ["SettingName"] = settingName,
                        ["Value"] = previousAppRaw
                    };
                    DataverseMutationExecutor.Execute(context, orgService, request);
                }
                else if (currentByName.TryGetValue(settingName, out var current) && current.appSettingId != null)
                {
                    if (current.isManagedOverride == true)
                        return McpToolResults.Error($"Cannot undo '{settingName}': current app override is managed.");
                    DataverseMutationExecutor.Delete(context, orgService, "appsetting", current.appSettingId.Value);
                }
            }

            var published = PublishHelper.PublishAppModule(context, orgService, app.Id);
            return McpToolResults.Success(
                $"Undid {items.Count} app setting(s) on App '{appName}' from '{loaded.ResolvedPath}'{PublishHelper.Suffix(published)}",
                new
                {
                    action = "undo", status = PublishHelper.Status(published, "undone"),
                    appModuleId = app.Id, appName, restoredCount = items.Count,
                    restoredSettings = items.Select(i => new { settingName = i.SettingName, restoredAppRaw = i.PreviousAppRaw }).ToArray(),
                    published,
                    backupPath = loaded.ResolvedPath
                });
        }

        private static string WriteBatchSettingBackup(
            string workspaceFolder,
            string? envFolder,
            string? environmentHost,
            Entity app,
            List<(SettingEntry Before, string WireValue, object? RequestedValue, bool Changed)> changedItems)
        {
            var uniqueName = app.GetAttributeValue<string>("uniquename");
            var safeScope = SanitizeSegment(!string.IsNullOrWhiteSpace(uniqueName) ? uniqueName : app.Id.ToString("N"));
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder: workspaceFolder,
                envFolder: envFolder ?? "default",
                environmentHost: environmentHost,
                tool: "manage_ui",
                resource: "app",
                action: "set_settings",
                objectId: app.Id,
                objectName: app.GetAttributeValue<string>("name"),
                undoSupported: true,
                suffixWithExt: "set_settings.app.json",
                data: new
                {
                    kind = SettingBatchSnapshotKind,
                    timestampUtc = DateTime.UtcNow.ToString("O"),
                    appModuleId = app.Id.ToString(),
                    appUniqueName = uniqueName,
                    appName = app.GetAttributeValue<string>("name"),
                    entries = changedItems.Select(item => new
                    {
                        settingName = item.Before.settingName,
                        dataType = item.Before.dataType,
                        previousAppSettingId = item.Before.appSettingId?.ToString(),
                        previousAppRaw = item.Before.appRawValue,
                        previousEffectiveValue = item.Before.effectiveValue,
                        previousSource = item.Before.source,
                        requestedRaw = item.WireValue
                    }).ToArray()
                },
                subSegments: safeScope);
        }

        private static string WriteSettingBackup(
            string workspaceFolder,
            string? envFolder,
            string? environmentHost,
            Entity app,
            SettingEntry before,
            string action,
            string? requestedRaw)
        {
            var uniqueName = app.GetAttributeValue<string>("uniquename");
            var safeScope = SanitizeSegment(!string.IsNullOrWhiteSpace(uniqueName) ? uniqueName : app.Id.ToString("N"));
            var safeSetting = SanitizeSegment(before.settingName);
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder: workspaceFolder,
                envFolder: envFolder ?? "default",
                environmentHost: environmentHost,
                tool: "manage_ui",
                resource: "app",
                action: action,
                objectId: app.Id,
                objectName: app.GetAttributeValue<string>("name"),
                undoSupported: true,
                suffixWithExt: $"{action}-{safeSetting}.app.json",
                data: new
                {
                    kind = SettingSnapshotKind,
                    timestampUtc = DateTime.UtcNow.ToString("O"),
                    appModuleId = app.Id.ToString(),
                    appUniqueName = uniqueName,
                    appName = app.GetAttributeValue<string>("name"),
                    settingName = before.settingName,
                    dataType = before.dataType,
                    previousAppSettingId = before.appSettingId?.ToString(),
                    previousAppRaw = before.appRawValue,
                    previousEffectiveValue = before.effectiveValue,
                    previousSource = before.source,
                    requestedRaw
                },
                subSegments: safeScope);
        }

        private static string SanitizeSegment(string value) =>
            string.Concat(value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

        private static readonly Dictionary<string, object[]> CuratedAllowedValues = new(StringComparer.OrdinalIgnoreCase)
        {
            ["AppChannel"] =
            [
                new { value = 0, label = "Auto" },
                new { value = 1, label = "Monthly channel" },
                new { value = 2, label = "Semi-annual channel" }
            ],
            ["ChannelAvailability"] =
            [
                new { value = "PowerAppsMobile", label = "Power Apps mobile" },
                new { value = "FieldServiceMobile", label = "Field Service mobile" },
                new { value = "SalesMobile", label = "Sales mobile" }
            ],
            ["m365copilotmodelappenabled"] =
            [
                new { value = 0, label = "Default" },
                new { value = 1, label = "Off" },
                new { value = 2, label = "On" }
            ],
            ["FormFillBarUXEnabled"] =
            [
                new { value = 0, label = "Default" },
                new { value = 1, label = "Off" },
                new { value = 2, label = "On" }
            ],
            ["HeaderAndNavigationRefresh"] =
            [
                new { value = 0, label = "Default" },
                new { value = 1, label = "Off" },
                new { value = 2, label = "On" }
            ],
            ["DisplayDensity"] =
            [
                new { value = 0, label = "Compact" },
                new { value = 1, label = "Comfortable" }
            ],
            ["AppLandingPage"] =
            [
                new { value = 0, label = "Default" },
                new { value = 1, label = "Home" },
                new { value = 2, label = "First navigation item" }
            ]
        };

        private static object FormatPublicEntry(SettingEntry s)
        {
            CuratedAllowedValues.TryGetValue(s.settingName, out var allowedValues);
            return new
            {
                s.settingId,
                s.settingName,
                s.displayName,
                s.description,
                s.releaseLevel,
                s.isHidden,
                s.dataType,
                s.canOverrideForApp,
                s.overridableLevel,
                s.defaultValue,
                s.environmentValue,
                s.appValue,
                s.effectiveValue,
                s.source,
                s.appSettingId,
                allowedValues
            };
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

        private static string? FormatReleaseLevel(int? code) => code switch
        {
            0 => "GA",
            1 => "Preview",
            2 => "Early Access",
            _ => null
        };

        private static List<SettingEntry> ReadSettings(IOrganizationService orgService, Guid appId, string? name)
        {
            var query = new QueryExpression("settingdefinition")
            {
                ColumnSet = new ColumnSet("settingdefinitionid", "uniquename", "displayname", "description", "datatype",
                    "defaultvalue", "isoverridable", "overridablelevel", "releaselevel", "ishidden"),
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
                var appRaw = appValue?.GetAttributeValue<string>("value");
                var appSettingValue = ParseStored(appRaw, type);
                var organizationValue = ParseStored(orgValue?.GetAttributeValue<string>("value"), type);
                var source = appAllowed && appValue != null ? "app" : orgAllowed && orgValue != null ? "environment" : "default";
                var effective = source == "app" ? appSettingValue : source == "environment" ? organizationValue : defaultValue;
                return new SettingEntry(definition.Id, definition.GetAttributeValue<string>("uniquename"),
                    definition.GetAttributeValue<string>("displayname"),
                    definition.GetAttributeValue<string>("description"),
                    FormatReleaseLevel(definition.GetAttributeValue<OptionSetValue>("releaselevel")?.Value),
                    definition.GetAttributeValue<bool>("ishidden"),
                    type, appAllowed, level,
                    defaultValue, organizationValue, appSettingValue, appRaw, effective, source,
                    appValue?.Id, appValue?.GetAttributeValue<bool?>("ismanaged"));
            }).OrderBy(setting => setting.settingName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static Dictionary<Guid, Entity> ReadOverrides(IOrganizationService orgService, string table, Guid? appId,
            List<Entity> definitions, bool filtered)
        {
            var cols = table == "appsetting"
                ? new ColumnSet(table + "id", "settingdefinitionid", "value", "ismanaged")
                : new ColumnSet(table + "id", "settingdefinitionid", "value");
            var query = new QueryExpression(table)
            {
                ColumnSet = cols,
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
                page = query.EntityName == "appsetting"
                    ? DraftReader.Read(orgService, query)
                    : orgService.RetrieveMultiple(query);
                rows.AddRange(page.Entities);
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            } while (page.MoreRecords);
            return rows;
        }

        private sealed record SettingEntry(Guid settingId, string settingName, string? displayName,
            string? description, string? releaseLevel, bool isHidden, string dataType,
            bool canOverrideForApp, int? overridableLevel, object? defaultValue, object? environmentValue,
            object? appValue, string? appRawValue, object? effectiveValue, string source,
            Guid? appSettingId, bool? isManagedOverride);
    }
}
