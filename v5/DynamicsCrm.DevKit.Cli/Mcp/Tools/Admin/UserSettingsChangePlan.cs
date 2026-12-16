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

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

// A plan owns one target snapshot. Preview, single-user writes and batches use the same diff.
internal sealed class UserSettingsChangePlan(Entity before, ColumnSet columns, Dictionary<string, object?> desired,
    int? expectedBias, bool versioned, bool autoSyncedDateFormatCode = false)
{
    internal Guid Id => before.Id;
    internal Entity Before => before;
    internal bool AutoSyncedDateFormatCode => autoSyncedDateFormatCode;
    internal Dictionary<string, object?> Requested { get; } = desired
        .Where(pair => !Equals(UserSettingsValues.Read(before, pair.Key), pair.Value)).ToDictionary();
    internal Dictionary<string, object?> Previous => Requested.Keys.ToDictionary(k => k, k => UserSettingsValues.Read(Before, k));
    private string? RowVersion => Before.RowVersion ?? Before.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);
    internal bool MissingVersion => versioned && string.IsNullOrEmpty(RowVersion);

    internal static EntityMetadata Metadata(IOrganizationService orgService) =>
        ((RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
        {
            LogicalName = "usersettings", EntityFilters = EntityFilters.Entity | EntityFilters.Attributes
        })).EntityMetadata;

    internal static CallToolResult? Prepare(IOrganizationService orgService, EntityMetadata metadata, UserTimeZones zones,
        Guid id, Dictionary<string, object?> desired, CancellationToken token, out UserSettingsChangePlan plan,
        Entity? snapshot = null, Dictionary<object, Guid>? currencies = null, bool undo = false)
    {
        plan = null!;
        token.ThrowIfCancellationRequested();
        if (desired.TryGetValue("time_zone", out var zone) && zone != null)
        {
            if (zones.Resolve(zone, out var code) is { } error) return error;
            desired["time_zone"] = code;
        }
        if (desired.TryGetValue("transaction_currency_id", out var selector) && selector != null)
        {
            if (currencies != null && currencies.TryGetValue(selector, out var cached)) desired["transaction_currency_id"] = cached;
            else
            {
                if (UserSettingsValues.ResolveCurrency(orgService, desired) is { } currencyError) return currencyError;
                if (currencies != null) currencies[selector] = (Guid)desired["transaction_currency_id"]!;
            }
        }
        var versioned = metadata.IsOptimisticConcurrencyEnabled == true;
        var columns = new ColumnSet(desired.Keys.Select(key => UserSettingsInput.Columns[key]).ToArray());
        if (versioned && metadata.Attributes.Any(a => a.LogicalName == "versionnumber")) columns.AddColumn("versionnumber");
        if (desired.ContainsKey("time_zone")) columns.AddColumn("timezonebias");
        UserSettingsValues.IncludePairedColumns(columns);
        var row = snapshot ?? orgService.Retrieve("usersettings", id, columns);
        if (row == null || row.Id != id)
            return McpToolResults.Error($"No usersettings record was returned for user '{id}'.");
        var autoSyncedDateFormatCode = false;
        if (!undo && UserSettingsValues.ResolveAndValidateDateFormat(row, desired, out autoSyncedDateFormatCode) is { } dateFormatError)
            return dateFormatError;
        plan = new(row, columns, desired, zones.Bias(desired.GetValueOrDefault("time_zone")), versioned, autoSyncedDateFormatCode);
        return null;
    }

    internal bool Conflict(UserSettingsBackup? backup) => Requested.Count > 0 && backup != null &&
        backup.Requested.Any(pair => !Equals(UserSettingsValues.Read(Before, pair.Key), pair.Value));

    internal string Save(string workspace, string env, string host, Guid orgId, string action, string? name, params string[] folders)
        => McpUndoPipeline.SaveEnvelopeBackup(workspace, env, host, "manage_admin", "user_setting",
            action, Id, name, true, $"{action}.json",
            new { organizationId = orgId, userId = Id, previousValues = Previous, requestedValues = Requested }, folders);

    internal sealed record Outcome(string Status, string Message, Entity? Row = null)
    {
        internal CallToolResult Result(Func<string, Entity?, object> details, string? warning) => Status switch
        {
            "updated" or "restored" => McpToolResults.Success(Message, details(Status, Row),
                warning ?? "Refresh the browser or sign in again to see updated personal options."),
            "update_failed" => McpToolResults.Error(Message,
                "The backup was retained. Read detail before retrying or undoing the change.", details(Status, Row)),
            _ => McpToolResults.Partial(Message, details(Status, Row))
        };
    }

    // Without optimistic concurrency, recheck selected and paired fields after the confirmation delay.
    internal bool IsCurrent(IOrganizationService orgService)
    {
        if (versioned) return true;
        var latest = orgService.Retrieve("usersettings", Id, columns);
        return latest?.Id == Id && UserSettingsInput.Columns
            .Where(pair => columns.Columns.Contains(pair.Value))
            .All(pair => Equals(UserSettingsValues.Read(Before, pair.Key), UserSettingsValues.Read(latest, pair.Key)));
    }

    internal Outcome Apply(ConnectionBundle connection, bool undo, CancellationToken token)
    {
        var orgService = connection.OrgService;
        var update = new Entity("usersettings", Id);
        foreach (var (key, value) in Requested) update[UserSettingsInput.Columns[key]] = UserSettingsValues.ToDataverse(key, value);
        token.ThrowIfCancellationRequested();
        try
        {
            if (versioned)
            {
                update.RowVersion = RowVersion;
                DataverseMutationExecutor.Execute(connection.Context, orgService, new UpdateRequest
                {
                    Target = update, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                });
            }
            else
                DataverseMutationExecutor.Update(connection.Context, orgService, update);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new("update_failed", $"User settings update could not be confirmed: {ex.Message}");
        }

        try
        {
            var after = orgService.Retrieve("usersettings", Id, columns);
            if (after.Id != Id || (expectedBias.HasValue && after.GetAttributeValue<int?>("timezonebias") != expectedBias) ||
                desired.Any(pair => !Equals(UserSettingsValues.Read(after, pair.Key), pair.Value)))
                return new("updated_readback_mismatch", "Dataverse accepted the update but user settings did not match on readback.", after);
            return new(undo ? "restored" : "updated", $"Verified {Requested.Count} personal settings for '{Id}'.", after);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new("updated_readback_failed", $"Dataverse accepted the update but readback failed: {ex.Message}");
        }
    }
}
