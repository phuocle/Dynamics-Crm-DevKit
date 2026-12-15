#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal static class UserSettingsOperations
{
    private static readonly Dictionary<string, string> Columns = UserSettingsInput.Columns;

    internal static async Task<CallToolResult> RunAsync(ConnectionBundle connection, UserSettingsInput input,
        Func<Task<string>> getWorkspace, CancellationToken cancellationToken,
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser, bool preview = false)
    {
        var orgService = connection.OrgService;
        try
        {
            var zones = new UserTimeZones(orgService, cancellationToken);
            if (input.Action == "list_timezones") return zones.List(input.Filter, input.MaxRecords);

            if (UserSettingsInput.IsLookup(input.Action))
                return UserSettingsLookups.List(orgService, input, cancellationToken);

            var who = (WhoAmIResponse)orgService.Execute(new WhoAmIRequest());
            if (who.UserId == Guid.Empty) return McpToolResults.Error("WhoAmI did not return a valid caller.");
            var host = McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost);
            UserSettingsBackup? backup = null;
            if (input.Action == "undo")
            {
                var workspace = await getWorkspace().ConfigureAwait(false);
                if (UserSettingsBackup.Load(input.BackupPath!, workspace, host, who.OrganizationId, out backup) is { } loadError)
                    return loadError;
            }

            var selector = backup?.UserId.ToString() ?? input.Target ?? input.UserId ?? who.UserId.ToString();
            if (ResolveUser(orgService, selector, out var user) is { } error) return error;
            if (input.Target != null && input.UserId != null)
            {
                if (ResolveUser(orgService, input.UserId, out var other) is { } aliasError) return aliasError;
                if (other.Id != user.Id) return McpToolResults.Error("target and payload.user_id identify different users.");
            }

            var isSelf = user.Id == who.UserId;
            var isDisabled = user.GetAttributeValue<bool>("isdisabled");
            var isApplicationUser = user.GetAttributeValue<Guid>("applicationid") != Guid.Empty;
            var targetUser = new
            {
                userId = user.Id, fullName = user.GetAttributeValue<string>("fullname"),
                email = user.GetAttributeValue<string>("internalemailaddress"), isSelf, isDisabled, isApplicationUser,
                resolvedFrom = backup != null ? "backup" : input.Target != null ? "target" :
                    input.UserId != null ? "payload.user_id" : "current_user (whoami)"
            };
            var warning = isApplicationUser ? $"Target is an Application User (Service Principal) '{targetUser.fullName}'. Specify a human user's email or GUID if needed." : null;
            var impersonatedUser = connection.Context.ImpersonatedUser;
            if (input.Action is not ("detail" or "compare") && isDisabled)
                return McpToolResults.Error("Cannot change settings for a disabled user.", details: new { targetUser });

            var desired = backup?.Previous ?? input.Values;
            Entity? source = null;
            if (input.Selection is { } selection)
            {
                if (ResolveUser(orgService, selection.Source, out var sourceUser) is { } sourceError) return sourceError;
                if (sourceUser.Id == user.Id) return McpToolResults.Error("Source and target must be different users.");
                var selected = new ColumnSet(selection.Names.Select(name => Columns[name]).ToArray());
                cancellationToken.ThrowIfCancellationRequested();
                source = orgService.Retrieve("usersettings", sourceUser.Id, selected);
                if (source == null || source.Id != sourceUser.Id)
                    return McpToolResults.Error($"No usersettings record was returned for source '{sourceUser.Id}'.");
                if (input.Action == "compare")
                {
                    var target = orgService.Retrieve("usersettings", user.Id, selected);
                    if (target == null || target.Id != user.Id)
                        return McpToolResults.Error($"No usersettings record was returned for user '{user.Id}'.");
                    return selection.Compare(source, target, targetUser, warning);
                }
                if (selection.ReadSource(source, desired) is { } invalidSource) return invalidSource;
            }
            if (input.Action == "detail")
            {
                var detail = orgService.Retrieve("usersettings", user.Id, new ColumnSet([.. Columns.Values, "timezonebias"]));
                if (detail == null || detail.Id != user.Id)
                    return McpToolResults.Error($"No usersettings record was returned for user '{user.Id}'.");
                var settings = Columns.Keys.ToDictionary(key => key, key => UserSettingsValues.Read(detail, key));
                return McpToolResults.Success($"Read personal settings for '{user.Id}'.", new
                {
                    action = "detail", targetUser, impersonatedUser, warning, settings,
                    effectiveValues = settings.Select(pair => new
                    {
                        setting = pair.Key, userValue = pair.Value, effectiveValue = pair.Value,
                        // Organization regional defaults initialize new users, not a verified runtime fallback.
                        source = pair.Value == null ? "unknown" : "user"
                    }).ToArray(),
                    timeZoneLabel = zones.Label(settings["time_zone"]), timeZoneBias = detail.GetAttributeValue<int?>("timezonebias"),
                    localeLabel = LocaleLabel(settings["locale_id"])
                }, warning);
            }

            var metadata = UserSettingsChangePlan.Metadata(orgService);
            if (UserSettingsChangePlan.Prepare(orgService, metadata, zones, user.Id, desired, cancellationToken, out var plan) is { } planError)
                return planError;
            var before = plan.Before;
            var localeWarning = UserSettingsValues.DateFormatLocaleWarning(before, desired, backup != null);
            if (localeWarning != null)
                warning = warning == null ? localeWarning : $"{warning} {localeWarning}";
            var changed = plan.Requested.Keys.ToArray();
            var previousValues = plan.Previous;
            var requestedValues = plan.Requested;
            string? backupPath = backup?.Path;
            string? Label(string key, object? value) => key switch
            {
                "time_zone" => zones.Label(value),
                "locale_id" => LocaleLabel(value),
                _ => null
            };
            object Details(string status, Entity? readback = null)
            {
                var changes = changed.Select(key => new
                {
                    name = key, previousValue = previousValues[key], requestedValue = desired[key],
                    currentValue = UserSettingsValues.Read(readback, key),
                    autoSynced = (key == "date_separator" && input.AutoSynced) ||
                        (key == "date_format_code" && input.AutoSyncedDateFormatCode),
                    previousLabel = Label(key, previousValues[key]),
                    currentLabel = Label(key, UserSettingsValues.Read(readback, key)),
                    verifiedBiasMinutes = key == "time_zone" ? readback?.GetAttributeValue<int?>("timezonebias") : null
                }).ToArray();
                if (input.Selection is { } selected)
                    return new
                    {
                        action = input.Action, status, targetUser, impersonatedUser, warning, backupPath, changes,
                        sourceUserId = source!.Id, skipped = selected.Names.Except(desired.Keys).ToArray()
                    };
                return new { action = input.Action, status, targetUser, impersonatedUser, warning, backupPath, changes };
            }

            if (changed.Length == 0)
                return McpToolResults.Success("User settings already match.", Details("no_changes", before), warning);
            if (plan.Conflict(backup))
                return McpToolResults.Error("Undo blocked: user settings have changed since this backup.", "Review detail before applying any further changes.",
                    Details("undo_conflict", before));

            if (UserSettingsValues.ValidatePairs(before, desired, backup != null) is { } invalidPair) return invalidPair;
            var dryRun = preview || connection.Options.DryRun || connection.Context.MutationsBlocked;
            var sendAsChanged = requestedValues.TryGetValue("is_send_as_allowed", out var sendAs);
            // Keep the direct-role policy used by other manage_admin writes. Send As also needs it for self.
            if (!dryRun && (!isSelf || sendAsChanged) && RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;
            if (ValidateWrite(orgService, requestedValues, metadata!) is { } validation) return validation;
            if (dryRun)
                return McpToolResults.DryRun($"Would change {changed.Length} personal settings for '{user.Id}'.", Details("not_executed", before));

            if (plan.MissingVersion)
                return McpToolResults.Error("Missing row version for a concurrency-enabled usersettings record.");
            if (sendAsChanged)
            {
                var effect = sendAs is true ? "Allow" : "Disallow";
                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser, connection.Context.BypassElicitation,
                    $"{effect} sending email on behalf of \"{targetUser.fullName}\" in {connection.EnvFolderName}?\n" +
                    $"Updates {changed.Length} personal setting(s). Backup saved automatically.",
                    "confirmUserSendAs", "Yes, update Send As", "Changing the Send As personal option",
                    unavailableDetails: Details("not_executed", before), cancelledResult: Details("not_executed", before),
                    cancellationToken: cancellationToken, treatFalseAsDeclined: true).ConfigureAwait(false);
                if (blocked != null) return blocked;
            }
            if (backup == null)
            {
                if (string.IsNullOrWhiteSpace(host) || who.OrganizationId == Guid.Empty)
                    return McpToolResults.Error("Cannot create a restorable user_setting backup without the environment host and organization.");
                var workspace = await getWorkspace().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                backupPath = plan.Save(workspace, connection.EnvFolderName, host, who.OrganizationId, input.Action, targetUser.fullName);
            }
            return plan.Apply(connection, backup != null, cancellationToken).Result(Details, warning);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return McpToolResults.ThrowExceptionFriendly(ex);
        }
    }

    private static string? LocaleLabel(object? value) =>
        value is int id && RegionalSettingValidation.TryValidateLocaleId(id, out var culture)
            ? $"{culture!.Name} ({culture.EnglishName})" : null;

    internal static CallToolResult? ResolveUser(IOrganizationService orgService, string selector, out Entity user)
    {
        var query = new QueryExpression("systemuser")
        {
            ColumnSet = new ColumnSet("systemuserid", "fullname", "internalemailaddress", "domainname", "applicationid", "isdisabled"),
            TopCount = 2
        };
        if (Guid.TryParse(selector, out var id))
            query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, id);
        else
        {
            var identity = query.Criteria.AddFilter(LogicalOperator.Or);
            foreach (var column in new[] { "internalemailaddress", "domainname", "windowsliveid" })
                identity.AddCondition(column, ConditionOperator.Equal, selector);
        }

        var matches = orgService.RetrieveMultiple(query).Entities;
        user = matches.FirstOrDefault()!;
        if (matches.Count > 1)
            return McpToolResults.Error($"Multiple systemusers matched '{selector}'.", "Specify a systemuserid GUID.",
                new { candidates = matches.Select(row => new
                {
                    systemuserid = row.Id, fullname = row.GetAttributeValue<string>("fullname"),
                    domainname = row.GetAttributeValue<string>("domainname"), isdisabled = row.GetAttributeValue<bool>("isdisabled")
                }).ToArray() });
        if (user == null || user.Id == Guid.Empty || (id != Guid.Empty && user.Id != id))
            return McpToolResults.Error($"User '{selector}' was not found in systemuser.");
        return null;
    }

    internal static CallToolResult? ValidateWrite(IOrganizationService orgService, Dictionary<string, object?> values,
        EntityMetadata metadata, int[]? languages = null)
    {
        foreach (var (key, value) in values)
        {
            var column = metadata.Attributes.FirstOrDefault(a => a.LogicalName == Columns[key]);
            var expected = UserSettingsValues.ExpectedType(key);
            if (column?.IsValidForUpdate != true || column.AttributeType != expected)
                return McpToolResults.Error($"Column 'usersettings.{Columns[key]}' is unavailable, read-only or not of type {expected}.");
            if (column is LookupAttributeMetadata lookup && lookup.Targets?.Contains("transactioncurrency") != true)
                return McpToolResults.Error("The usersettings currency lookup must target transactioncurrency.");
            if (value == null && column.RequiredLevel?.Value == AttributeRequiredLevel.SystemRequired)
                return McpToolResults.Error($"Cannot clear required user setting '{key}'.");
            if (column is StringAttributeMetadata text && value is string s && s.Length > text.MaxLength)
                return McpToolResults.Error($"Value for '{key}' exceeds the column length.");
            if (key is "ui_language_id" or "help_language_id" && value is int language)
            {
                languages ??= UserSettingsLookups.ProvisionedLanguages(orgService);
                if (!languages.Contains(language))
                    return McpToolResults.Error($"Language {language} for '{key}' is not provisioned in this environment.");
            }
        }
        return null;
    }
}
