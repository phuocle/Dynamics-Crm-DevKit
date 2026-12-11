#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    internal static class RecordFileBackup
    {
        private const string MetaSuffix = ".meta.json";

        internal sealed record RestoreContent(string EntityName, Guid RecordId, string ColumnName,
            string FileName, bool IsImage, byte[] Bytes, string Sha256, string MetaPath);

        internal static (string ContentPath, string MetaPath) Save(string workspaceFolder, string environment,
            string environmentHost, string entityName, Guid recordId, string columnName, string fileName, bool isImage, byte[] bytes)
        {
            var directory = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, environment, "file", entityName);
            var safeFileName = FileColumnTransferHelper.SanitizeFolderName(fileName).TrimEnd('.', ' ');
            if (safeFileName.Length == 0)
                safeFileName = "file";

            // Leave room for the record ID, timestamp, collision counter and metadata suffix.
            var nameLimit = Math.Max(1, 176 - columnName.Length);
            if (safeFileName.Length > nameLimit)
            {
                var extension = Path.GetExtension(safeFileName);
                if (extension.Length >= nameLimit || extension.Length > 16)
                    extension = "";
                var trimAt = nameLimit - extension.Length;
                if (char.IsHighSurrogate(safeFileName[trimAt - 1]))
                    trimAt--;
                safeFileName = safeFileName[..trimAt].TrimEnd('.', ' ') + extension;
            }

            var sha256 = Hash(bytes);
            return DevKitWorkspaceHelper.CreateUniqueBackupPair(directory, recordId.ToString("D"),
                $"{columnName}-{safeFileName}", "", MetaSuffix, stream => stream.Write(bytes), (stream, contentBackupPath) =>
                {
                    var envelope = new BackupEnvelope
                    {
                        Tool = "manage_data",
                        Resource = "file",
                        Action = "delete",
                        Environment = DevKitWorkspaceHelper.NormalizeEnvFolder(environment),
                        EnvironmentHost = environmentHost,
                        BackedUpAtUtc = DateTimeOffset.UtcNow,
                        ObjectId = recordId.ToString("D"),
                        ObjectName = fileName,
                        UndoSupported = true,
                        Data = JsonSerializer.SerializeToElement(new
                        {
                            entityName,
                            recordId,
                            columnName,
                            fileName,
                            mimeType = FileColumnTransferHelper.GetMimeType(fileName),
                            sizeBytes = bytes.LongLength,
                            sha256,
                            isImage,
                            contentBackupPath
                        })
                    };
                    JsonSerializer.Serialize(stream, envelope, McpUndoPipeline.EnvelopeJsonOptions);
                });
        }

        internal static (RestoreContent? Content, CallToolResult? Error) Load(string backupPath, string workspaceFolder, string? environmentHost)
        {
            var resolved = DevKitWorkspaceHelper.ResolveBackupPath(backupPath, workspaceFolder);
            // A Dataverse filename can itself end in .meta.json. Its appended sidecar takes precedence.
            var metaPath = resolved;
            if (!string.IsNullOrWhiteSpace(resolved) &&
                (!resolved.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase) || File.Exists(resolved + MetaSuffix)))
                metaPath += MetaSuffix;
            var (loaded, error) = McpUndoPipeline.LoadEnvelope(metaPath, workspaceFolder, "file", environmentHost, ["delete"], MetaSuffix);
            if (error != null)
                return (null, error);

            var envelope = loaded!.Envelope;
            if (string.IsNullOrWhiteSpace(envelope.EnvironmentHost) || string.IsNullOrWhiteSpace(environmentHost))
                return (null, McpToolResults.Error("Cross-environment undo blocked: the Dataverse environment host could not be verified."));

            var data = envelope.Data;
            var entityName = McpUndoPipeline.GetString(data, "entityName");
            var recordId = McpUndoPipeline.GetGuid(data, "recordId");
            var columnName = McpUndoPipeline.GetString(data, "columnName");
            var fileName = McpUndoPipeline.GetString(data, "fileName");
            var isImage = McpUndoPipeline.GetBool(data, "isImage");
            if (envelope.Tool != "manage_data" || !envelope.UndoSupported ||
                !Guid.TryParse(envelope.ObjectId, out var objectId) || recordId != objectId ||
                string.IsNullOrWhiteSpace(entityName) || string.IsNullOrWhiteSpace(columnName) ||
                string.IsNullOrWhiteSpace(fileName) || !isImage.HasValue)
                return (null, McpToolResults.Error("Backup metadata does not describe a restorable manage_data file delete."));

            var contentPath = loaded.ResolvedPath[..^MetaSuffix.Length];
            if (!File.Exists(contentPath))
                return (null, McpToolResults.Error($"Paired backup content file not found alongside '{loaded.ResolvedPath}'."));

            var bytes = File.ReadAllBytes(contentPath);
            var sha256 = Hash(bytes);
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "sha256", out var expectedHash) &&
                (expectedHash.ValueKind != JsonValueKind.String || !string.Equals(expectedHash.GetString(), sha256, StringComparison.OrdinalIgnoreCase)))
                return (null, McpToolResults.Error($"SHA-256 mismatch for backup content '{contentPath}'."));

            return (new RestoreContent(entityName, objectId, columnName, fileName, isImage.Value, bytes, sha256, loaded.ResolvedPath), null);
        }

        private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
