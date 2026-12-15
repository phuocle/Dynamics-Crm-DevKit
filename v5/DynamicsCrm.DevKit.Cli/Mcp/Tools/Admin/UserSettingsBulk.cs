#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow
{
    private sealed class Item
    {
        public Guid UserId { get; init; }
        public string Status { get; set; } = "pending";
        public string? BackupPath { get; set; }
        public string? Sha256 { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] internal string? Error { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] internal string? Warning { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] internal bool Application { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] internal UserSettingsChangePlan? Plan { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] internal UserSettingsBackup? Backup { get; set; }
        internal bool Failed => Status is "blocked" or "update_failed" or "updated_readback_failed" or "updated_readback_mismatch" or "undo_conflict";
    }

    private readonly Dictionary<object, Guid> currencies = [];
    private void Prepare(Item item, Entity user, Dictionary<string, object?> values, EntityMetadata metadata, Entity? snapshot = null)
    {
        item.Application = user.GetAttributeValue<Guid>("applicationid") != Guid.Empty;
        if (user.GetAttributeValue<bool>("isdisabled")) throw new InvalidDataException("Cannot change settings for a disabled user.");
        Require(UserSettingsChangePlan.Prepare(orgService, metadata, zones, user.Id, new(values), token, out var plan, snapshot, currencies));
        item.Plan = plan;
        item.Warning = UserSettingsValues.DateFormatLocaleWarning(plan.Before, values, item.Backup != null);
        if (plan.Requested.Count == 0)
        {
            item.Status = "no_changes";
            return;
        }
        if (plan.Conflict(item.Backup))
        {
            item.Status = "undo_conflict";
            item.Error = "User settings have changed since this backup.";
            return;
        }
        if (item.Backup == null && !UserSettingsBackup.CanRestore(plan))
            throw new InvalidDataException("A current value cannot be restored from backup. Review the selected settings.");
        Require(UserSettingsValues.ValidatePairs(plan.Before, values, item.Backup != null));
        if (plan.Requested.ContainsKey("ui_language_id") || plan.Requested.ContainsKey("help_language_id"))
            provisioned ??= UserSettingsLookups.ProvisionedLanguages(orgService);
        Require(UserSettingsOperations.ValidateWrite(orgService, plan.Requested, metadata, provisioned));
        if (plan.MissingVersion) throw new InvalidDataException("Missing row version for a concurrency-enabled usersettings record.");
    }

    private async Task<CallToolResult> PlanBatch()
    {
        var items = new List<Item>();
        var profiles = operation == "import" ? Import() : null;
        var source = operation == "bulk_copy" ? Resolve(request.Text("source_user")!) : null;
        var shared = operation switch
        {
            "bulk_set" => request.Legacy!.Values,
            "bulk_copy" => SourceValues(source!),
            "apply_preset" => PresetValues(),
            "reset_regional" when request.ResetLocaleId is int lcid => RegionalResetValues(lcid, includeLocaleId: true),
            _ => null
        };
        var metadata = UserSettingsChangePlan.Metadata(orgService);
        var targets = Targets();
        Dictionary<Guid, Entity>? snapshots = null;
        if (request.Preparing || targets.Count > 100)
        {
            var keys = shared?.Keys.AsEnumerable()
                ?? (operation == "reset_regional"
                    ? (request.HasSelection ? RegionalSettingValidation.RegionalResetKeys.Where(request.Names.Contains) : RegionalSettingValidation.RegionalResetKeys)
                    : profiles!.Values.SelectMany(p => p.Keys));
            var columns = keys.Distinct().Select(k => UserSettingsInput.Columns[k]).ToList();
            if (operation == "reset_regional" && request.ResetLocaleId == null && !columns.Contains("localeid"))
                columns.Add("localeid");
            var projection = new Microsoft.Xrm.Sdk.Query.ColumnSet(columns.ToArray());
            UserSettingsValues.IncludePairedColumns(projection);
            if (metadata.IsOptimisticConcurrencyEnabled == true && metadata.Attributes.Any(a => a.LogicalName == "versionnumber"))
                projection.AddColumn("versionnumber");
            snapshots = ReadMany(targets.Select(t => t.User!.Id), projection.Columns.ToArray());
        }
        foreach (var target in targets)
        {
            if (target.User is not { } user)
            {
                items.Add(new() { Status = "blocked", Error = target.Error });
                continue;
            }
            var item = new Item { UserId = user.Id };
            items.Add(item);
            if (source?.Id == user.Id)
            {
                item.Status = "skipped_source";
                continue;
            }
            if (!request.Bulk && user.Id != who.UserId) Require(RoleGateHelper.EnsureSystemAdministrator(orgService));
            try
            {
                if (snapshots != null && !snapshots.ContainsKey(user.Id)) throw new InvalidDataException("Missing user settings.");
                var snapshot = snapshots?.GetValueOrDefault(user.Id);
                var values = shared ?? (operation == "reset_regional"
                    ? RegionalResetValuesForUser(user.Id, snapshot)
                    : profiles![target.Profile ?? profiles.Keys.Single()]);
                Prepare(item, user, values, metadata, snapshot);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                item.Status = "blocked";
                item.Error = ex is Rejected rejected ? Message(rejected.Error) : ex.Message;
            }
        }
        if (request.Preparing) return PrepareBatch(items);
        return await Execute(items).ConfigureAwait(false);
    }

    private Dictionary<string, object?> RegionalResetValues(int lcid, bool includeLocaleId)
    {
        var values = RegionalSettingValidation.RegionalDefaultsForLocale(lcid, includeLocaleId);
        if (request.HasSelection) values = Select(values);
        if (values.Count == 0) throw new InvalidDataException("No regional settings match the selection.");
        return values;
    }

    private Dictionary<string, object?> RegionalResetValuesForUser(Guid userId, Entity? snapshot)
    {
        var row = snapshot ?? orgService.Retrieve("usersettings", userId, new Microsoft.Xrm.Sdk.Query.ColumnSet("localeid"));
        if (row == null || row.Id != userId) throw new InvalidDataException($"No usersettings record was returned for user '{userId}'.");
        if (row.GetAttributeValue<int?>("localeid") is not int lcid || !RegionalSettingValidation.TryValidateLocaleId(lcid, out _))
            throw new InvalidDataException("User does not have a valid locale_id. Supply payload.locale_id to reset.");
        return RegionalResetValues(lcid, includeLocaleId: false);
    }

    private CallToolResult Report(List<Item> items, string? path, string status, string? error = null)
    {
        var preview = request.Preview || Dry;
        var ready = items.Where(item => item.Status == "pending").ToArray();
        var counts = new
        {
            requested = items.Count + duplicates, totalUsers = items.Count, duplicates,
            resolved = items.Count(i => i.UserId != Guid.Empty),
            usersWithChanges = items.Count(i => i.Plan?.Requested.Count > 0 && !i.Failed),
            totalChanges = items.Where(i => !i.Failed).Sum(i => i.Plan?.Requested.Count ?? 0),
            updated = items.Count(i => i.Status == "updated"), restored = items.Count(i => i.Status == "restored"),
            unchanged = items.Count(i => i.Status == "no_changes"), skipped = items.Count(i => i.Status.StartsWith("skipped_", StringComparison.Ordinal)),
            blockedUsers = items.Count(i => i.Status is "blocked" or "undo_conflict"),
            failed = items.Count(i => i.Failed), pending = preview ? 0 : ready.Length, uncertain = items.Count(i => i.Status is "in_progress" or "update_failed")
        };
        var data = new
        {
            action = request.Preview ? "preview" : operation, operation, status, counts,
            backupPath = path, undoSupported = path != null && operation != "undo", error,
            failures = items.Where(i => i.Failed).Take(20).Select(i => new { userId = i.UserId, reason = i.Status, error = i.Error }).ToArray(),
            items = items.Take(20).Select(i => new
            {
                userId = i.UserId, status = preview && i.Status == "pending" ? "would_update" : i.Status,
                warning = i.Application && i.Warning != null
                    ? $"Application User (Service Principal). {i.Warning}"
                    : i.Application ? "Application User (Service Principal)" : i.Warning,
                changes = i.Plan?.Requested.Select(p => new
                {
                    name = p.Key, previousValue = UserSettingsValues.Read(i.Plan.Before, p.Key), requestedValue = p.Value
                }).ToArray()
            }).ToArray()
        };
        var summary = $"{operation}: {status}, {counts.totalUsers} users, {counts.totalChanges} setting changes, {counts.failed} failures.";
        return status switch
        {
            "blocked" => McpToolResults.Error(error ?? items.FirstOrDefault(i => i.Failed)?.Error ?? summary, details: data),
            "partial_success" => McpToolResults.Partial(summary, data),
            "not_executed" => McpToolResults.DryRun(summary, data),
            _ => McpToolResults.Success(summary, data)
        };
    }

    private async Task<CallToolResult> Execute(List<Item> items, string? undoPath = null)
    {
        var undo = undoPath != null;
        var bulk = request.Bulk || undo;
        var proceed = request.Flag("continue_on_error");
        var ready = items.Where(i => i.Status == "pending").ToArray();
        if (request.Preview || Dry) return Report(items, null, request.Preview ? "preview" : "not_executed");
        if (items.Any(i => i.Failed) && (!proceed || ready.Length == 0)) return Report(items, undoPath, "blocked");
        if (ready.Length == 0) return Report(items, undoPath, "no_changes");
        if (string.IsNullOrWhiteSpace(host) || who.OrganizationId == Guid.Empty)
            return McpToolResults.Error("Cannot verify the environment host and organization.");
        if (bulk || operation == "import" || ready[0].UserId != who.UserId)
        {
            var keys = ready.SelectMany(i => i.Plan!.Requested.Keys).Distinct();
            var message = $"{ready.Length} of {items.Count} users, {ready.Sum(i => i.Plan!.Requested.Count)} changes. " +
                $"Settings: {string.Join(", ", keys)}. Targets: {string.Join(", ", ready.Take(20).Select(i => i.UserId))}. " +
                (ready.Any(i => i.Application) ? "Includes Application Users. " : "") +
                (undo ? "Restore from the selected backup." : "Backups will be created first.");
            if (await Confirm(message, ready.Length).ConfigureAwait(false) is { } cancelled) return cancelled;
            if (bulk || ready[0].UserId != who.UserId) Require(RoleGateHelper.EnsureSystemAdministrator(orgService));
            if (request.Extended && !undo)
            {
                var originalRoot = roleRoot;
                var originalDuplicates = duplicates;
                var eligible = AdvancedTargets(request).Select(t => t.User!.Id).ToHashSet();
                duplicates = originalDuplicates;
                if (originalRoot != roleRoot || ready.Any(item => !eligible.Contains(item.UserId)))
                    return McpToolResults.Error("Target eligibility changed during confirmation. Preview again.");
            }
        }
        token.ThrowIfCancellationRequested();
        var path = undoPath;
        Manifest? manifest = null;
        if (!undo)
        {
            if (bulk) (path, manifest) = CreateManifest(items, ready);
            else
            {
                files.Checked(Path.Combine(files.Resource, "backup.json"));
                path = ready[0].Plan!.Save(workspace, connection.EnvFolderName, host, who.OrganizationId, operation, null);
            }
        }

        try
        {
            foreach (var chunk in ready.Chunk(20))
            {
                foreach (var item in chunk)
                {
                    token.ThrowIfCancellationRequested();
                    if (!item.Plan!.IsCurrent(orgService))
                    {
                        item.Status = "blocked";
                        item.Error = "User settings changed after validation. Preview again.";
                    }
                    else
                    {
                        item.Status = "in_progress";
                        if (manifest != null) Persist(path!, manifest);
                        var result = item.Plan.Apply(connection, undo, token);
                        item.Status = result.Status;
                        if (item.Failed) item.Error = result.Message;
                    }
                    if (manifest != null) Persist(path!, manifest);
                    if (item.Failed && !proceed) break;
                }
                if (!proceed && chunk.Any(i => i.Failed)) break;
            }
            if (manifest != null)
            {
                manifest.Status = items.Any(i => i.Failed) ? "partial_success" : "completed";
                Persist(path!, manifest);
                files.Write(Path.Combine(Path.GetDirectoryName(path!)!, "result.json"),
                    new { manifest.Status, items = items.Select(i => new { i.UserId, i.Status, i.Error }) });
            }
        }
        catch (OperationCanceledException) when (path != null)
        {
            return Report(items, path, "partial_success", "Cancelled during execution. Inspect the saved backup and preview undo before retrying.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Report(items, path, "partial_success", ex.Message);
        }
        return Report(items, path, items.Any(i => i.Failed) ? "partial_success" :
            undo ? "restored" : bulk ? "completed" : "updated");
    }
}
