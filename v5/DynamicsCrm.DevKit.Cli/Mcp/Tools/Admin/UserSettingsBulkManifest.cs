#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow
{
    private sealed class Manifest
    {
        public int SchemaVersion { get; init; } = 1;
        public string Kind { get; init; } = "user_settings_bulk_manifest";
        public required Guid BatchId { get; init; }
        public required string Action { get; init; }
        public string Resource { get; init; } = "user_setting";
        public required string Environment { get; init; }
        public required string EnvironmentHost { get; init; }
        public required Guid OrganizationId { get; init; }
        public string Status { get; set; } = "in_progress";
        public required List<Item> Items { get; init; }
        public string? Checksum { get; set; }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > UserSettingsFiles.Limit) throw new InvalidDataException("Oversized user backup.");
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string Digest(Manifest manifest)
    {
        manifest.Checksum = null;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(manifest, UserSettingsFiles.Json)));
    }

    private void Persist(string path, Manifest manifest)
    {
        manifest.Checksum = Digest(manifest);
        files.Write(path, manifest, true);
    }

    private (string, Manifest) CreateManifest(List<Item> items, Item[] ready)
    {
        var batchId = Guid.NewGuid();
        var folder = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{batchId:N}";
        var path = files.Checked(Path.Combine(files.Resource, "bulk", folder, "manifest.json"));
        var batch = new Manifest
        {
            BatchId = batchId, Action = operation, Environment = connection.EnvFolderName, EnvironmentHost = host!,
            OrganizationId = who.OrganizationId, Items = items
        };
        foreach (var item in ready)
        {
            token.ThrowIfCancellationRequested();
            var backup = item.Plan!.Save(workspace, connection.EnvFolderName, host!, who.OrganizationId, operation, null, "bulk", folder);
            item.BackupPath = Path.GetFileName(backup);
            item.Sha256 = Hash(backup);
        }
        Persist(path, batch);
        return (path, batch);
    }

    private async Task<CallToolResult> UndoBatch(string path)
    {
        path = files.Checked(path);
        var batch = JsonSerializer.Deserialize<Manifest>(files.Read(path), UserSettingsFiles.Json);
        if (batch is not { SchemaVersion: 1, Resource: "user_setting", Kind: "user_settings_bulk_manifest",
            Items.Count: >= 1 and <= 100, Action: "bulk_set" or "bulk_copy" or "import" or "apply_preset" or "reset_regional" } ||
            batch.BatchId == Guid.Empty || batch.Checksum != Digest(batch) || string.IsNullOrWhiteSpace(host) ||
            !string.Equals(batch.EnvironmentHost, host, StringComparison.OrdinalIgnoreCase) ||
            batch.OrganizationId != who.OrganizationId || who.OrganizationId == Guid.Empty)
            return McpToolResults.Error("Invalid bulk manifest, checksum or environment.");
        var seen = new HashSet<Guid>();
        foreach (var item in batch.Items)
        {
            token.ThrowIfCancellationRequested();
            if (item == null || (item.UserId != Guid.Empty && !seen.Add(item.UserId)))
                return McpToolResults.Error("Invalid or duplicate batch entry.");
            if (item.Status is "no_changes" or "skipped_source" || item.Status == "blocked" && item.BackupPath == null) continue;
            if (item.Status is not ("updated" or "blocked" or "update_failed" or "updated_readback_failed" or "updated_readback_mismatch" or "pending" or "in_progress")
                || item.UserId == Guid.Empty || string.IsNullOrEmpty(item.BackupPath) || Path.GetFileName(item.BackupPath) != item.BackupPath)
                return McpToolResults.Error("Invalid user backup entry.");
            var child = files.Checked(Path.Combine(Path.GetDirectoryName(path)!, item.BackupPath));
            if (Hash(child) != item.Sha256) return McpToolResults.Error("User backup checksum mismatch.");
            Require(UserSettingsBackup.Load(child, workspace, host, who.OrganizationId, out var backup, batch.Action));
            if (backup!.UserId != item.UserId) return McpToolResults.Error("User backup ID mismatch.");
            item.Backup = backup;
        }

        var targets = request.Targets.Select(s => Resolve(s).Id).ToHashSet();
        if (!targets.IsSubsetOf(seen)) return McpToolResults.Error("Selected user is not in the backup.");
        var items = batch.Items.Where(i => targets.Count == 0 || targets.Contains(i.UserId)).ToList();
        var metadata = UserSettingsChangePlan.Metadata(orgService);
        foreach (var item in items)
        {
            if (item.Status is "pending" or "blocked" || item.Backup == null)
            {
                item.Status = "skipped_unmodified";
                continue;
            }
            item.Status = "pending";
            Prepare(item, Resolve(item.UserId.ToString()), item.Backup.Previous, metadata);
        }
        return await Execute(items, path).ConfigureAwait(false);
    }
}
