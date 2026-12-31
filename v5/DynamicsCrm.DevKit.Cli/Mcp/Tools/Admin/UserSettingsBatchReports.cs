#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow
{
    private static bool Expired(PlanHeader plan) => plan.Created > DateTimeOffset.UtcNow || plan.Created.AddHours(1) <= DateTimeOffset.UtcNow;
    private static string PublicStatus(Progress row) => row.Status == "undo_uncertain" ? "uncertain" : row.Status;
    private static bool Failed(Progress row) => PublicStatus(row) is "blocked" or "conflict" or "uncertain";

    private CallToolResult BatchReport(string id, PlanHeader plan, Journal? journal, Segment[] segments,
        Snapshot[] snapshots, string? problem = null, int? previewCount = null)
    {
        var rows = segments.SelectMany(s => s.Rows).ToArray();
        var resume = journal?.Mode == "forward" && rows.Any(CanContinue);
        var undo = rows.Any(CanUndo);
        var failed = rows.Count(Failed);
        var remaining = rows.Count(CanContinue);
        int Count(string status) => rows.Count(r => PublicStatus(r) == status);
        var status = previewCount != null ? request.Preview ? "preview" : "not_executed" :
            problem != null ? "partial_success" :
            journal == null ? Expired(plan) ? "expired" : "prepared" :
            journal.Mode == "undo" ? undo ? "undo_pending" : failed > 0 ? "partial_success" : "restored" :
            failed > 0 ? "partial_success" : resume ? "in_progress" : "completed";
        var filter = request.Text("status_filter");
        var details = rows.Zip(snapshots).Where(pair => filter == null || (filter == "failed" ? Failed(pair.First) :
            PublicStatus(pair.First) == filter)).ToArray();
        var data = new
        {
            action = request.Preview ? "preview" : operation, operation = plan.Operation, batchId = id, status, problem,
            createdAtUtc = plan.Created, expiresAtUtc = plan.Created.AddHours(1), startedAtUtc = journal?.Started,
            backupPath = journal == null ? null : BatchFile(id), resumeSupported = resume, undoSupported = undo,
            totalSegments = (plan.Changes + SegmentSize - 1) / SegmentSize,
            nextSegment = resume ? segments.First(s => s.Rows.Any(CanContinue)).Number + 1 : (int?)null,
            progressPercent = Math.Round(100.0 * (plan.Changes - remaining) / plan.Changes, 2),
            counts = new { totalUsers = rows.Length, planned = plan.Changes, pending = Count("pending"), updated = Count("updated"),
                unchanged = Count("unchanged"), skipped = Count("skipped"), blocked = Count("blocked"), conflict = Count("conflict"),
                uncertain = Count("uncertain"), restored = Count("restored"), failed, wouldUpdate = previewCount },
            page = request.Page, hasMore = operation == "batch_detail" && details.Length > request.Page * request.Size,
            items = operation == "batch_detail" ? request.Slice(details).Select(pair => new
            {
                userId = pair.First.UserId, status = PublicStatus(pair.First), reason = pair.First.Reason, before = pair.Second.Before, requested = pair.Second.Requested
            }).ToArray() : null
        };
        var summary = $"Batch {id}: {status}. {remaining} remaining, {failed} need review.";
        if (previewCount != null && !request.Preview) return McpToolResults.DryRun(summary, data);
        return status == "partial_success" && operation is not ("batch_status" or "batch_detail")
            ? McpToolResults.Partial(summary, data) : McpToolResults.Success(summary, data);
    }

    private sealed record HistoryEntry(DateTimeOffset TimestampUtc, string Operation, string Status, Guid? UserId,
        string? BatchId, string? BackupPath);

    private CallToolResult History()
    {
        var target = request.Target == null ? (Guid?)null : Resolve(request.Target).Id;
        if (target != null && target != who.UserId) Require(RoleGateHelper.EnsureSystemAdministrator(orgService));
        if (string.IsNullOrWhiteSpace(host) || who.OrganizationId == Guid.Empty)
            return McpToolResults.Error("Missing environment identity.");
        var cutoff = DateTimeOffset.UtcNow.AddDays(-request.Number("days", 30));
        var entries = new List<HistoryEntry>();
        void Inspect(string path, Action read)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                files.Checked(path);
                read();
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or UnauthorizedAccessException
                or InvalidOperationException or ArgumentException or Rejected)
            {
                // Ignore unrelated exports, corrupt files, active writers and other environments.
            }
        }
        var root = files.Resource;
        files.Checked(Path.Combine(root, "history.json"));
        if (Directory.Exists(root))
            foreach (var path in Directory.EnumerateFiles(root, "*.json"))
                Inspect(path, () =>
                {
                    var envelope = Load<BackupEnvelope>(path);
                    if (envelope.BackedUpAtUtc < cutoff || UserSettingsBackup.Load(path, workspace, host,
                        who.OrganizationId, out var backup) != null || target != null && backup!.UserId != target) return;
                    entries.Add(new(envelope.BackedUpAtUtc, envelope.Action, "backup_only", backup!.UserId, null, path));
                });

        foreach (var folder in new[] { "bulk", "plans" })
        {
            var directory = Path.Combine(root, folder);
            files.Checked(Path.Combine(directory, "history.json"));
            if (!Directory.Exists(directory)) continue;
            foreach (var sub in Directory.EnumerateDirectories(directory))
            {
                var bulk = folder == "bulk";
                var path = Path.Combine(sub, bulk ? "manifest.json" : "plan.json");
                Inspect(path, () =>
                {
                    if (bulk)
                    {
                        var batch = Load<Manifest>(path);
                        var time = File.GetLastWriteTimeUtc(path);
                        if (time < cutoff || batch.EnvironmentHost != host || batch.OrganizationId != who.OrganizationId ||
                            batch.Resource != "user_setting" || batch.Items == null || batch.Checksum != Digest(batch)) return;
                        if (target != null && !batch.Items.Any(i => i?.UserId == target)) return;
                        entries.Add(new(time, batch.Action, "backup_only", target, target == null ? batch.BatchId.ToString() : null,
                            target == null ? path : null));
                        return;
                    }
                    var id = Path.GetFileName(sub);
                    var plan = CheckPlan(id, Load<PlanHeader>(path));
                    if (plan.Created < cutoff) return;
                    var journal = GetJournal(id);
                    var rows = LoadSegments(id, LoadSnapshots(id, plan)).SelectMany(s => s.Rows)
                        .Where(r => target == null || r.UserId == target).ToArray();
                    if (rows.Length == 0) return;
                    var state = journal == null ? Expired(plan) ? "expired" : "prepared" :
                        target != null ? PublicStatus(rows.Single()) : rows.Any(Failed) ? "partial_success" :
                        journal.Mode == "undo" ? rows.Any(CanUndo) ? "undo_pending" : "restored" :
                        rows.Any(CanContinue) ? "in_progress" : "completed";
                    entries.Add(new(plan.Created, plan.Operation, state, target, target == null ? id : null,
                        target == null && journal != null ? BatchFile(id) : null));
                });
            }
        }
        return McpToolResults.Success($"Found {entries.Count} local records. A backup alone does not prove a successful write.", new
        {
            action = operation, source = "local_workspace", total = entries.Count, page = request.Page,
            hasMore = entries.Count > request.Page * request.Size,
            items = request.Slice(entries.OrderByDescending(e => e.TimestampUtc)).Select(e => new
            {
                timestampUtc = e.TimestampUtc, operation = e.Operation, status = e.Status,
                userId = e.UserId, batchId = e.BatchId, backupPath = e.BackupPath
            }).ToArray()
        });
    }
}
