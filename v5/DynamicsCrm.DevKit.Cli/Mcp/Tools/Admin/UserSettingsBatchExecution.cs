#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow
{
    private static bool CanContinue(Progress row) => row.Status is "pending" or "uncertain";
    private static bool CanUndo(Progress row) => row.Backup != null && row.Status is "updated" or "uncertain" or "undo_uncertain";

    private PlanHeader CheckPlan(string id, PlanHeader? plan)
    {
        if (plan is not { Version: 1, Size: >= 1 and <= 5000, Changes: >= 1, Hashes: not null, Selector: not null,
                Operation: "bulk_set" or "bulk_copy" or "apply_preset" or "reset_regional" or "import" } ||
            plan.Changes > plan.Size || plan.Hashes.Length != (plan.Size + SegmentSize - 1) / SegmentSize ||
            id != Fingerprint(plan) || string.IsNullOrWhiteSpace(host) || plan.Host != host ||
            plan.Organization != who.OrganizationId || plan.Caller != who.UserId || who.OrganizationId == Guid.Empty)
            throw new InvalidDataException("Invalid plan checksum, caller or environment.");
        return plan;
    }

    private Journal? GetJournal(string id)
    {
        if (!File.Exists(BatchFile(id))) return null;
        var journal = LoadSigned<Journal>(BatchFile(id));
        if (journal.BatchId != id || journal.Mode is not ("forward" or "undo"))
            throw new InvalidDataException("Invalid batch journal.");
        return journal;
    }

    private Dictionary<Guid, Entity> RecheckMembers(PlanHeader plan, Guid[] ids)
    {
        var selector = plan.Selector.DeepClone().AsObject();
        if (!new[] { "role_id", "role_name", "all_users", "fetch_xml", "team_id", "business_unit_id" }.Any(selector.ContainsKey))
            selector["targets"] = JsonSerializer.SerializeToNode(ids);
        Require(UserSettingsRequest.Parse("list_targets", null, McpPayload.From(selector), out var input));
        var users = AdvancedTargets(input).ToDictionary(t => t.User!.Id, t => t.User!);
        if (roleRoot != plan.RoleRoot || organizationWide && !plan.OrganizationWide)
            throw new InvalidDataException("Selector scope changed. Prepare a new batch.");
        return users;
    }

    private UserSettingsBackup VerifyBackup(string id, int number, PlanHeader plan, Snapshot snapshot, Progress row)
    {
        if (string.IsNullOrEmpty(row.Backup) || Path.GetFileName(row.Backup) != row.Backup)
            throw new InvalidDataException("Invalid batch backup path.");
        var path = BatchFile(id, $"segments/{number:D4}/{row.Backup}");
        if (Hash(path) != row.Hash) throw new InvalidDataException("Batch backup checksum mismatch.");
        Require(UserSettingsBackup.Load(path, workspace, host, who.OrganizationId, out var backup, plan.Operation));
        if (backup!.UserId != row.UserId ||
            !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(backup.Previous), snapshot.Before!.Value) ||
            !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(backup.Requested), snapshot.Requested!.Value))
            throw new InvalidDataException("Backup does not match the prepared change.");
        return backup;
    }

    private async Task<CallToolResult> RunPrepared(string? undoId = null)
    {
        var undo = undoId != null;
        var path = request.Text(undo ? "backup_path" : "plan_path");
        var input = path == null ? null : files.Checked(path);
        var id = undoId ?? request.Text("batch_id") ?? Path.GetFileName(Path.GetDirectoryName(input));
        if (id is not { Length: 64 } || !id.All(char.IsAsciiHexDigit) ||
            input != null && !string.Equals(input, undo ? BatchFile(id) : PlanFile(id),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return McpToolResults.Error("Invalid prepared batch path.");
        var inspect = operation is "batch_status" or "batch_detail";
        // The header is immutable. Hold an exclusive handle through confirmation and execution.
        using var lease = File.Open(PlanFile(id), FileMode.Open, FileAccess.Read, inspect ? FileShare.Read : FileShare.None);
        if (lease.Length > UserSettingsFiles.Limit) throw new InvalidDataException("Oversized plan header.");
        var plan = CheckPlan(id, JsonSerializer.Deserialize<PlanHeader>(lease, UserSettingsFiles.Json));
        var snapshots = LoadSnapshots(id, plan);
        var segments = LoadSegments(id, snapshots);
        var journal = GetJournal(id);
        if (inspect) return BatchReport(id, plan, journal, segments, snapshots);
        if (operation == "apply_batch")
        {
            if (journal != null || segments.Any(s => File.Exists(ProgressPath(id, s.Number))))
                return McpToolResults.Error("Batch already started. Inspect batch_status and use resume_batch.");
            if (Expired(plan)) return McpToolResults.Error("Expired plan. Prepare another batch.");
        }
        else if (journal == null || !undo && journal.Mode != "forward")
            return McpToolResults.Error("Cannot resume this batch. Check batch_status.");

        var selected = request.Targets.Select(t => Resolve(t).Id).ToHashSet();
        if (!selected.IsSubsetOf(snapshots.Select(s => s.UserId)))
            return McpToolResults.Error("Selected user is not in the prepared plan.");
        bool Eligible(Progress row) => undo ? CanUndo(row) && (selected.Count == 0 || selected.Contains(row.UserId)) : CanContinue(row);
        var segment = (undo ? segments.Reverse() : segments).FirstOrDefault(s => s.Rows.Any(Eligible));
        if (segment == null) return BatchReport(id, plan, journal, segments, snapshots);
        var indexes = Enumerable.Range(0, segment.Rows.Length).Where(i => Eligible(segment.Rows[i])).ToArray();
        var ids = indexes.Select(i => segment.Rows[i].UserId).ToArray();
        var fields = indexes.SelectMany(i => snapshots[segment.Number * SegmentSize + i].Requested!.Value.EnumerateObject())
            .Select(p => p.Name).Distinct().ToArray();
        if (!request.Preview && !Dry)
        {
            var typed = plan.OrganizationWide || plan.Changes > 20;
            var expected = ids.Length.ToString(CultureInfo.InvariantCulture) +
                (plan.OrganizationWide || plan.Changes > 100 ? $" {connection.EnvFolderName}" : "") +
                (plan.Changes > 1000 ? $" {id}" : "");
            var settingsPreview = fields.Length <= 5
                ? string.Join(", ", fields)
                : $"{string.Join(", ", fields.Take(5))} (+{fields.Length - 5} more)";
            var actionTitle = undo ? "Undo user settings batch" : "Apply user settings batch";
            var message = $"{actionTitle} ({plan.Operation}) for {ids.Length} of {plan.Changes} user(s) (segment {segment.Number + 1}) in {connection.EnvFolderName}?\n" +
                $"• Settings: {settingsPreview}\n" +
                (undo ? "Restores verified backups." : "Backups are saved automatically before writing.");
            if (await InteractiveConfirmation.ConfirmAsync(askUser, false, message, "confirmUserSettings",
                undo ? "Yes, undo batch" : "Yes, apply batch", operation, cancellationToken: token, treatFalseAsDeclined: true,
                requiredTextField: typed ? "confirmCount" : null, requiredTextTitle: typed ? $"Type '{expected}' to confirm" : null,
                expectedTextValue: typed ? expected : null).ConfigureAwait(false) is { } declined) return declined;
            Require(RoleGateHelper.EnsureSystemAdministrator(orgService));
            if (journal == null && Expired(plan)) return McpToolResults.Error("Plan expired during confirmation.");
        }

        var members = undo ? ids.ToDictionary(i => i, i => Resolve(i.ToString())) : RecheckMembers(plan, ids);
        var metadata = UserSettingsChangePlan.Metadata(orgService);
        var columns = new ColumnSet(fields.Select(k => UserSettingsInput.Columns[k]).ToArray());
        if (fields.Contains("time_zone")) columns.AddColumn("timezonebias");
        UserSettingsValues.IncludePairedColumns(columns);
        if (metadata.IsOptimisticConcurrencyEnabled == true && metadata.Attributes.Any(a => a.LogicalName == "versionnumber"))
            columns.AddColumn("versionnumber");
        var current = ReadMany(ids, columns.Columns.ToArray());
        var ready = new Dictionary<int, UserSettingsChangePlan>();
        foreach (var index in indexes)
        {
            token.ThrowIfCancellationRequested();
            var row = segment.Rows[index];
            var snapshot = snapshots[segment.Number * SegmentSize + index];
            var backup = row.Backup == null && row.Status == "pending" ? null : VerifyBackup(id, segment.Number, plan, snapshot, row);
            var userId = row.UserId;
            if (!current.TryGetValue(userId, out var settings))
                throw new InvalidDataException($"Missing settings for {userId}.");
            bool Matches(JsonElement? values) => values!.Value.EnumerateObject().All(p =>
                JsonElement.DeepEquals(JsonSerializer.SerializeToElement(UserSettingsValues.Read(settings, p.Name)), p.Value));
            if (Matches(undo ? snapshot.Before : snapshot.Requested))
            {
                var expected = undo ? snapshot.Before : snapshot.Requested;
                if (expected!.Value.TryGetProperty("time_zone", out var zone) && zone.ValueKind == JsonValueKind.Number &&
                    zones.Bias(zone.GetInt32()) is int bias && settings.GetAttributeValue<int?>("timezonebias") != bias)
                    throw new InvalidDataException("Stored time zone bias differs. Verify the target before retrying.");
                segment.Rows[index] = row with { Status = undo ? "restored" : row.Status == "pending" ? "unchanged" : "updated", Reason = null };
                continue;
            }
            if (!Matches(undo ? snapshot.Requested : snapshot.Before) || !members.TryGetValue(userId, out var user))
            {
                segment.Rows[index] = row with { Status = "conflict", Reason = "Settings or eligibility changed since preparation." };
                continue;
            }
            var item = new Item { UserId = userId, Backup = undo ? backup : null };
            Prepare(item, user, undo ? backup!.Previous : UserSettingsFiles.Values(snapshot.Requested, false), metadata, settings);
            if (item.Status != "pending") throw new InvalidDataException("The prepared change is no longer valid.");
            ready.Add(index, item.Plan!);
        }
        if (Dry || request.Preview) return BatchReport(id, plan, journal, segments, snapshots, previewCount: ready.Count);
        if ((undo || !plan.ContinueOnError) && indexes.Any(i => segment.Rows[i].Status == "conflict"))
            return McpToolResults.Error("Settings or eligibility changed. No writes to this segment. Review and prepare again.",
                details: new { batchId = id, conflicts = indexes.Where(i => segment.Rows[i].Status == "conflict").Select(i => segment.Rows[i].UserId).ToArray() });

        var progress = ProgressPath(id, segment.Number);
        journal = new Journal(id, undo ? "undo" : "forward", journal?.Started ?? DateTimeOffset.UtcNow);
        PersistSigned(BatchFile(id), journal);
        try
        {
            foreach (var (index, change) in ready)
            {
                token.ThrowIfCancellationRequested();
                var row = segment.Rows[index];
                if (row.Backup != null) continue;
                var child = change.Save(workspace, connection.EnvFolderName, host!, who.OrganizationId, plan.Operation, null,
                    "batches", id, "segments", $"{segment.Number:D4}");
                segment.Rows[index] = row with { Backup = Path.GetFileName(child), Hash = Hash(child) };
            }
            PersistSigned(progress, segment);
            foreach (var chunk in ready.Chunk(20))
            {
                foreach (var (index, change) in chunk)
                {
                    token.ThrowIfCancellationRequested();
                    var row = segment.Rows[index];
                    if (!change.IsCurrent(orgService))
                        segment.Rows[index] = row with { Status = "conflict", Reason = "Settings changed after validation." };
                    else
                    {
                        // Persist uncertainty first. On interruption only a fresh read can decide whether a retry is needed.
                        segment.Rows[index] = row with { Status = undo ? "undo_uncertain" : "uncertain", Reason = null };
                        PersistSigned(progress, segment);
                        var result = change.Apply(connection, undo, token);
                        segment.Rows[index] = result.Status is "updated" or "restored"
                            ? row with { Status = result.Status, Reason = null }
                            : segment.Rows[index] with { Reason = result.Message };
                    }
                    PersistSigned(progress, segment);
                    if (segment.Rows[index].Status is not ("updated" or "restored") && (undo || !plan.ContinueOnError))
                        return BatchReport(id, plan, journal, segments, snapshots, "Stopped after a failure.");
                }
            }
        }
        catch (Exception ex)
        {
            return BatchReport(id, plan, journal, segments, snapshots,
                ex is OperationCanceledException ? "Interrupted. Check batch_status before continuing." : ex.Message);
        }
        return BatchReport(id, plan, journal, segments, snapshots);
    }
}
