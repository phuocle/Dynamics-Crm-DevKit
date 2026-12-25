using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using System.IO;
using System.Security.Cryptography;
#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;


internal sealed partial class DialogWriter
{
    private sealed record Snapshot(string Organization, string EnvironmentId, Guid SolutionId, string Solution,
        string UniqueName, string Name, string? Description, string FormXml, string Version, string Digest,
        string PlannedDigest, string? PostDigest = null, string? PostVersion = null, bool Published = false, int FormType = 8);

    internal sealed record DeleteSnapshot(string Organization, string EnvironmentId, Guid FormId,
        string? UniqueName, string Name, string? Description, string FormXml, string ObjectTypeCode,
        int? ActivationState, string? Version, string Digest, int FormType = 8,
        string[]? SolutionUniqueNames = null);

    // A v2 envelope is user-editable. Bind verified receipts to the process that observed the postimage.
    private static readonly Dictionary<string, byte[]> VerifiedFiles = new(StringComparer.Ordinal);
    private string DirectoryFor(string root)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root) || string.IsNullOrWhiteSpace(connection.EnvironmentHost) ||
           string.IsNullOrWhiteSpace(connection.ConnectionInfo?.ConnectedOrgUniqueName) ||
           string.IsNullOrWhiteSpace(connection.ConnectionInfo.EnvironmentId))
            throw new InvalidDataException("Workspace or connection identity unavailable.");
        var env = DevKitWorkspaceHelper.NormalizeEnvFolder(connection.EnvFolderName);
        if (env is "." or ".." || env.EndsWith('.')) throw new InvalidDataException("Invalid environment folder.");
        var directory = Path.GetFullPath(DevKitWorkspaceHelper.GetResourceDirectory(root, env, "dialog"));
        for (DirectoryInfo? node = new(directory); node != null; node = node.Parent)
            if (node.LinkTarget != null || node.Exists && node.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Linked backup path.");
        return directory;
    }

    internal string SaveDeleteBackup(string root, Entity row)
    {
        var directory = DirectoryFor(root);
        var name = row.GetAttributeValue<string>("name") ?? row.Id.ToString("D");
        string[]? solutions = null;
        try
        {
            var found = records.UnmanagedSolutionUniqueNames(row.Id);
            if (found.Length > 0) solutions = found;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { }
        var data = new DeleteSnapshot(
            connection.ConnectionInfo.ConnectedOrgUniqueName,
            connection.ConnectionInfo.EnvironmentId,
            row.Id,
            row.GetAttributeValue<string>("uniquename"),
            name,
            row.GetAttributeValue<string>("description"),
            row.GetAttributeValue<string>("formxml") ?? "",
            row.GetAttributeValue<string>("objecttypecode") ?? "none",
            row.GetAttributeValue<OptionSetValue>("formactivationstate")?.Value,
            DialogRecords.Version(row),
            DialogRecords.Digest(row),
            DialogRecords.Type,
            solutions);
        var path = McpUndoPipeline.SaveEnvelopeBackup(root, connection.EnvFolderName, connection.EnvironmentHost,
            "manage_ui", "dialog", "delete", row.Id, name, true, "delete.json", data);
        if (Path.GetDirectoryName(path) != directory) throw new InvalidDataException("Unexpected backup location.");
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        lock (VerifiedFiles)
        {
            if (VerifiedFiles.Count >= 256) VerifiedFiles.Remove(VerifiedFiles.Keys.First());
            VerifiedFiles[path] = hash;
        }
        return path;
    }

    private DeleteSnapshot? LoadDeleteBackup(string root, Guid id, string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path || Path.GetDirectoryName(path) != DirectoryFor(root)) return null;
        byte[]? proof;
        lock (VerifiedFiles)
            if (!VerifiedFiles.TryGetValue(path, out proof)) return null;
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 16 * 1024 * 1024) return null;
        using var stream = File.OpenRead(path);
        if (!SHA256.HashData(stream).SequenceEqual(proof)) return null;
        stream.Position = 0;
        var backup = JsonSerializer.Deserialize<BackupEnvelope>(stream, McpUndoPipeline.EnvelopeJsonOptions);
        if (backup is not { SchemaVersion: 2, Tool: "manage_ui", Resource: "dialog", Action: "delete", UndoSupported: true } ||
            backup.ObjectId != id.ToString("D") || backup.Environment != DevKitWorkspaceHelper.NormalizeEnvFolder(connection.EnvFolderName) ||
            backup.EnvironmentHost != McpUndoPipeline.NormalizeHost(connection.EnvironmentHost) ||
            backup.BackedUpAtUtc == default || backup.BackedUpAtUtc > DateTimeOffset.UtcNow) return null;
        var data = backup.Data.Deserialize<DeleteSnapshot>(McpUndoPipeline.EnvelopeJsonOptions);
        return data is { FormType: 8 } && data.FormId == id && !string.IsNullOrWhiteSpace(data.FormXml) &&
            data.Organization == connection.ConnectionInfo.ConnectedOrgUniqueName &&
            data.EnvironmentId == connection.ConnectionInfo.EnvironmentId && backup.ObjectName == data.Name ? data : null;
    }

    private string Store(string root, Guid id, Snapshot data, string action)
    {
        var directory = DirectoryFor(root);
        var verified = action == "update" && data.PostVersion != null;
        var path = McpUndoPipeline.SaveEnvelopeBackup(root, connection.EnvFolderName, connection.EnvironmentHost,
            "manage_ui", "dialog", action, id, data.Name, verified, action + ".json", data);
        if (Path.GetDirectoryName(path) != directory) throw new InvalidDataException("Unexpected backup location.");
        if (verified)
        {
            using var stream = File.OpenRead(path);
            var hash = SHA256.HashData(stream);
            lock (VerifiedFiles)
            {
                if (VerifiedFiles.Count >= 256) VerifiedFiles.Remove(VerifiedFiles.Keys.First());
                VerifiedFiles[path] = hash;
            }
        }
        return path;
    }

    private Snapshot? Load(string root, Guid id, string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path || Path.GetDirectoryName(path) != DirectoryFor(root)) return null;
        byte[]? proof;
        lock (VerifiedFiles)
            if (!VerifiedFiles.TryGetValue(path, out proof)) return null;
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 16 * 1024 * 1024) return null;
        using var stream = File.OpenRead(path);
        if (!SHA256.HashData(stream).SequenceEqual(proof)) return null;
        stream.Position = 0;
        var backup = JsonSerializer.Deserialize<BackupEnvelope>(stream, McpUndoPipeline.EnvelopeJsonOptions);
        if (backup is not { SchemaVersion: 2, Tool: "manage_ui", Resource: "dialog", Action: "update", UndoSupported: true } ||
            backup.ObjectId != id.ToString("D") || backup.Environment != DevKitWorkspaceHelper.NormalizeEnvFolder(connection.EnvFolderName) ||
            backup.EnvironmentHost != McpUndoPipeline.NormalizeHost(connection.EnvironmentHost) ||
            backup.BackedUpAtUtc == default || backup.BackedUpAtUtc > DateTimeOffset.UtcNow) return null;
        var data = backup.Data.Deserialize<Snapshot>(McpUndoPipeline.EnvelopeJsonOptions);
        return data is { FormType: 8, PostVersion: not null, PostDigest: not null } && data.Organization == connection.ConnectionInfo.ConnectedOrgUniqueName &&
            data.EnvironmentId == connection.ConnectionInfo.EnvironmentId && backup.ObjectName == data.Name ? data : null;
    }
}
