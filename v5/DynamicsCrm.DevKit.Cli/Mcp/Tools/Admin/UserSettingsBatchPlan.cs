#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow
{
    private const int SegmentSize = 100;
    private sealed record Snapshot(Guid UserId, string Status, JsonElement? Before, JsonElement? Requested, string? Reason);
    private sealed record PlanHeader(int Version, Guid Organization, string Host, Guid Caller, DateTimeOffset Created,
        string Operation, JsonObject Selector, Guid? RoleRoot, bool OrganizationWide, bool ContinueOnError,
        int Size, int Changes, string[] Hashes);
    private sealed record Progress(Guid UserId, string Status, string? Backup = null, string? Hash = null, string? Reason = null);
    private sealed record Segment(string BatchId, int Number, Progress[] Rows);
    private sealed record Journal(string BatchId, string Mode, DateTimeOffset Started);
    private sealed record Signed<T>(T Data, string Checksum);

    private static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(value, UserSettingsFiles.Json))).ToLowerInvariant();
    private string PlanFile(string id, string file = "plan.json") =>
        files.Checked(Path.Combine(files.Resource, "plans", id, file));
    private string BatchFile(string id, string file = "manifest.json") =>
        files.Checked(Path.Combine(files.Resource, "batches", id, file));

    private CallToolResult PrepareBatch(List<Item> items)
    {
        if (host == null || who.OrganizationId == Guid.Empty) return McpToolResults.Error("Missing batch environment identity.");
        if (items.Count == 0) return McpToolResults.Error("No eligible users.");
        if (items.Any(i => i.Failed) && (!request.Flag("continue_on_error") || items.All(i => i.Status != "pending")))
            return Report(items, null, "blocked");
        var rows = items.OrderByDescending(i => i.Status == "pending").ThenBy(i => i.UserId).Select(i =>
            new Snapshot(i.UserId, i.Status == "no_changes" ? "unchanged" : i.Status == "skipped_source" ? "skipped" : i.Status,
                i.Status == "pending" ? JsonSerializer.SerializeToElement(i.Plan!.Previous) : null,
                i.Status == "pending" ? JsonSerializer.SerializeToElement(i.Plan!.Requested) : null, i.Error)).ToArray();
        var sample = rows.Take(20).Select(r => new { userId = r.UserId, status = r.Status, reason = r.Reason,
            before = r.Before, requested = r.Requested }).ToArray();
        var changed = rows.Count(r => r.Status == "pending");
        var counts = new { matched = candidates.Count, eligible = rows.Length, wouldUpdate = changed,
            unchanged = rows.Count(r => r.Status == "unchanged"), excluded = candidates.Count - rows.Length,
            blocked = rows.Count(r => r.Status == "blocked"), skipped = rows.Count(r => r.Status == "skipped") };
        if (Dry || changed == 0)
        {
            var output = new { action = "prepare_batch", status = Dry ? "not_executed" : "no_changes", counts, items = sample };
            return Dry ? McpToolResults.DryRun("No plan saved in dry-run mode.", output)
                : McpToolResults.Success("No changes to prepare.", output);
        }
        var selector = request.SelectorSnapshot();
        // Explicit identities and mappings are frozen as GUIDs in the individual snapshots.
        selector.Remove("targets");
        var shards = rows.Chunk(SegmentSize).ToArray();
        var plan = new PlanHeader(1, who.OrganizationId, host, who.UserId, DateTimeOffset.UtcNow, operation, selector,
            roleRoot, organizationWide, request.Flag("continue_on_error"), rows.Length, changed, shards.Select(Fingerprint).ToArray());
        var id = Fingerprint(plan);
        for (var i = 0; i < shards.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            files.Write(PlanFile(id, $"changes-{i:D4}.json"), shards[i]);
        }
        // Publish the content-addressed header last, so incomplete plans cannot be executed.
        var path = files.Write(PlanFile(id), plan);
        return McpToolResults.Success($"Prepared {changed} changes across {(changed + 99) / 100} segments.", new
        {
            action = "prepare_batch", operation, status = "prepared", batchId = id, planId = id, planPath = path, counts,
            segmentSize = SegmentSize, totalSegments = (changed + 99) / 100, expiresInMinutes = 60, expiresAtUtc = plan.Created.AddHours(1),
            items = sample
        });
    }

    private T Load<T>(string path) where T : class =>
        JsonSerializer.Deserialize<T>(files.Read(path), UserSettingsFiles.Json) ?? throw new InvalidDataException("Invalid batch file.");

    private T LoadSigned<T>(string path) where T : class
    {
        var envelope = Load<Signed<T>>(path);
        if (envelope.Data == null || envelope.Checksum != Fingerprint(envelope.Data))
            throw new InvalidDataException("Invalid batch state checksum.");
        return envelope.Data;
    }
    private void PersistSigned<T>(string path, T value) => files.Write(path, new Signed<T>(value, Fingerprint(value)), true);
    private string ProgressPath(string id, int segment) => BatchFile(id, $"segments/{segment:D4}/progress.json");

    private Snapshot[] LoadSnapshots(string id, PlanHeader plan)
    {
        var snapshots = new List<Snapshot>();
        for (var i = 0; i < plan.Hashes.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var path = PlanFile(id, $"changes-{i:D4}.json");
            var shard = Load<Snapshot[]>(path);
            if (shard.Length != Math.Min(SegmentSize, plan.Size - snapshots.Count) || Fingerprint(shard) != plan.Hashes[i])
                throw new InvalidDataException("Plan segment checksum mismatch.");
            snapshots.AddRange(shard);
        }
        if (snapshots.Count != plan.Size || snapshots.Any(r => r == null || r.UserId == Guid.Empty) ||
            snapshots.Select(r => r.UserId).Distinct().Count() != plan.Size ||
            snapshots.Count(r => r.Status == "pending") != plan.Changes)
            throw new InvalidDataException("Invalid batch targets.");
        return snapshots.ToArray();
    }

    private Segment[] LoadSegments(string id, Snapshot[] rows)
    {
        return rows.Chunk(SegmentSize).Select((shard, number) =>
        {
            var path = ProgressPath(id, number);
            if (!File.Exists(path)) return new Segment(id, number, shard.Select(s => new Progress(s.UserId, s.Status, Reason: s.Reason)).ToArray());
            var segment = LoadSigned<Segment>(path);
            if (segment.BatchId != id || segment.Number != number || segment.Rows == null ||
                !segment.Rows.Select(r => r.UserId).SequenceEqual(shard.Select(s => s.UserId)))
                throw new InvalidDataException("Progress file does not match the prepared plan.");
            return segment;
        }).ToArray();
    }
}
