#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete
{
    /// <summary>
    /// Standardized Envelope v2 header wrapping every JSON backup written under <c>.devkit/{env}/</c>.
    /// </summary>
    internal sealed class BackupEnvelope
    {
        public const int CurrentSchemaVersion = 2;

        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;

        [JsonPropertyName("tool")]
        public string Tool { get; set; } = "";

        [JsonPropertyName("resource")]
        public string Resource { get; set; } = "";

        [JsonPropertyName("action")]
        public string Action { get; set; } = "";

        [JsonPropertyName("environment")]
        public string Environment { get; set; } = "";

        [JsonPropertyName("environmentHost")]
        public string? EnvironmentHost { get; set; }

        [JsonPropertyName("backedUpAtUtc")]
        public DateTimeOffset BackedUpAtUtc { get; set; }

        [JsonPropertyName("objectId")]
        public string? ObjectId { get; set; }

        [JsonPropertyName("objectName")]
        public string? ObjectName { get; set; }

        [JsonPropertyName("undoSupported")]
        public bool UndoSupported { get; set; }

        [JsonPropertyName("data")]
        public JsonElement Data { get; set; }
    }

    internal sealed record LoadedBackupEnvelope(
        BackupEnvelope Envelope,
        string ResolvedPath);

    internal sealed record LoadedBinaryBackup(
        BackupEnvelope Envelope,
        byte[] ContentBytes,
        string ResolvedMetaPath,
        string ResolvedContentPath);

    /// <summary>
    /// Shared internal safety primitives for all Dataverse MCP undo operations:
    /// Backup Envelope v2 writing/parsing, resource validation, and strict Cross-Environment Hard-Block.
    /// </summary>
    internal static class McpUndoPipeline
    {
        internal static readonly JsonSerializerOptions EnvelopeJsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNameCaseInsensitive = true
        };

        internal static string? NormalizeHost(string? host)
        {
            if (string.IsNullOrWhiteSpace(host))
                return null;
            var trimmed = host.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
                return uri.Host.Trim().ToLowerInvariant();
            return trimmed.ToLowerInvariant();
        }

        internal static string? ResolveHost(IOrganizationService? orgService, string? explicitHost = null)
        {
            var normalizedExplicit = NormalizeHost(explicitHost);
            if (normalizedExplicit != null)
                return normalizedExplicit;
            if (orgService is ServiceClient sc && sc.ConnectedOrgUriActual != null)
                return NormalizeHost(sc.ConnectedOrgUriActual.Host);
            return null;
        }

        internal static string SaveEnvelopeBackup(
            string? workspaceFolder,
            string? envFolder,
            string? environmentHost,
            string tool,
            string resource,
            string action,
            Guid objectId,
            string? objectName,
            bool undoSupported,
            string suffixWithExt,
            object data,
            params string[] subSegments)
        {
            var normalizedEnv = DevKitWorkspaceHelper.NormalizeEnvFolder(envFolder);
            var normalizedHost = NormalizeHost(environmentHost);
            var directory = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, normalizedEnv, resource, subSegments);
            var dataElement = JsonSerializer.SerializeToElement(data, EnvelopeJsonOptions);
            var envelope = new BackupEnvelope
            {
                SchemaVersion = BackupEnvelope.CurrentSchemaVersion,
                Tool = tool,
                Resource = resource,
                Action = action,
                Environment = normalizedEnv,
                EnvironmentHost = normalizedHost,
                BackedUpAtUtc = DateTimeOffset.UtcNow,
                ObjectId = objectId == Guid.Empty ? null : objectId.ToString("D"),
                ObjectName = string.IsNullOrWhiteSpace(objectName) ? null : objectName,
                UndoSupported = undoSupported,
                Data = dataElement
            };
            var json = JsonSerializer.Serialize(envelope, EnvelopeJsonOptions);
            return DevKitWorkspaceHelper.WriteUniqueBackupText(directory, objectId, suffixWithExt, json);
        }

        internal static (string ContentPath, string MetaPath) SaveEnvelopeBinaryBackup(
            string? workspaceFolder,
            string? envFolder,
            string? environmentHost,
            string tool,
            string resource,
            string action,
            Guid objectId,
            string? objectName,
            bool undoSupported,
            string contentExtension,
            byte[] contentBytes,
            object metadata,
            params string[] subSegments)
        {
            var normalizedEnv = DevKitWorkspaceHelper.NormalizeEnvFolder(envFolder);
            var normalizedHost = NormalizeHost(environmentHost);
            var directory = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, normalizedEnv, resource, subSegments);
            var dataElement = JsonSerializer.SerializeToElement(metadata, EnvelopeJsonOptions);
            var envelope = new BackupEnvelope
            {
                SchemaVersion = BackupEnvelope.CurrentSchemaVersion,
                Tool = tool,
                Resource = resource,
                Action = action,
                Environment = normalizedEnv,
                EnvironmentHost = normalizedHost,
                BackedUpAtUtc = DateTimeOffset.UtcNow,
                ObjectId = objectId == Guid.Empty ? null : objectId.ToString("D"),
                ObjectName = string.IsNullOrWhiteSpace(objectName) ? null : objectName,
                UndoSupported = undoSupported,
                Data = dataElement
            };
            var metaJson = JsonSerializer.Serialize(envelope, EnvelopeJsonOptions);
            return DevKitWorkspaceHelper.CreateUniqueBackupPair(
                directory,
                objectId,
                action,
                contentExtension,
                ".meta.json",
                stream => stream.Write(contentBytes, 0, contentBytes.Length),
                stream =>
                {
                    var bytes = Encoding.UTF8.GetBytes(metaJson);
                    stream.Write(bytes, 0, bytes.Length);
                });
        }

        /// <summary>
        /// Strict Cross-Environment Hard-Block: blocks undo whenever the backup's
        /// <c>environmentHost</c> does not match the active connection's host.
        /// </summary>
        internal static CallToolResult? ValidateEnvironmentHost(
            string? backupHost,
            string? currentHost,
            string? backupPath = null)
        {
            var normalizedBackup = NormalizeHost(backupHost);
            var normalizedCurrent = NormalizeHost(currentHost);

            if (normalizedBackup == null && normalizedCurrent == null)
                return null;

            if (string.Equals(normalizedBackup, normalizedCurrent, StringComparison.OrdinalIgnoreCase))
                return null;

            var reason = normalizedBackup == null
                ? $"Cross-environment undo blocked: backup file has no environmentHost metadata, cannot verify match with active environment '{normalizedCurrent}'."
                : (normalizedCurrent == null
                    ? $"Cross-environment undo blocked: backup was created from '{normalizedBackup}', but the active connection host could not be verified."
                    : $"Cross-environment undo blocked: backup was created from '{normalizedBackup}', but the active connection is '{normalizedCurrent}'.");

            return McpToolResults.Error(
                reason,
                "Undo is strictly restricted to the exact Dataverse environment host where the backup was created. Connect to the original environment and retry.",
                new
                {
                    action = "undo",
                    status = "blocked_cross_environment",
                    backupEnvironmentHost = normalizedBackup,
                    currentEnvironmentHost = normalizedCurrent,
                    backupPath
                });
        }

        internal static (LoadedBackupEnvelope? Loaded, CallToolResult? Error) LoadEnvelope(
            string? backupPathInput,
            string? workspaceFolder,
            string expectedResource,
            string? currentEnvironmentHost,
            string[]? allowedActions = null,
            string? requiredExtension = null)
        {
            if (string.IsNullOrWhiteSpace(backupPathInput))
            {
                return (null, McpToolResults.Error(
                    "payload.backup_path is required for action='undo'.",
                    $"Pass the backupPath returned by a previous {expectedResource} mutation/delete."));
            }

            var resolvedPath = DevKitWorkspaceHelper.ResolveBackupPath(backupPathInput, workspaceFolder);
            if (!string.IsNullOrWhiteSpace(requiredExtension) &&
                !resolvedPath.EndsWith(requiredExtension, StringComparison.OrdinalIgnoreCase))
            {
                return (null, McpToolResults.Error(
                    $"payload.backup_path must be a '{requiredExtension}' backup file: '{backupPathInput.Trim()}'.",
                    $"Pass the backupPath returned by a previous {expectedResource} mutation/delete."));
            }

            if (!File.Exists(resolvedPath))
            {
                return (null, McpToolResults.Error(
                    $"Backup file not found: '{resolvedPath}'.",
                    $"Check payload.backup_path. Backups are stored under .devkit/{{env}}/{expectedResource}/."));
            }

            BackupEnvelope? envelope;
            try
            {
                var json = File.ReadAllText(resolvedPath, Encoding.UTF8);
                envelope = JsonSerializer.Deserialize<BackupEnvelope>(json, EnvelopeJsonOptions);
            }
            catch (JsonException ex)
            {
                return (null, McpToolResults.Error(
                    $"Backup file is not valid JSON: '{resolvedPath}'. {ex.Message}",
                    "Use an unmodified Envelope v2 backup file created by DevKit MCP."));
            }

            if (envelope == null || envelope.SchemaVersion != BackupEnvelope.CurrentSchemaVersion ||
                envelope.Data.ValueKind != JsonValueKind.Object)
            {
                return (null, McpToolResults.Error(
                    $"Backup file '{resolvedPath}' is not a valid Backup Envelope v{BackupEnvelope.CurrentSchemaVersion} file.",
                    "Use a v2 backup file generated by DevKit MCP."));
            }

            if (!string.Equals(envelope.Resource?.Trim(), expectedResource, StringComparison.OrdinalIgnoreCase))
            {
                return (null, McpToolResults.Error(
                    $"Backup file belongs to resource '{envelope.Resource}', not '{expectedResource}'.",
                    $"Pass a backup file created by resource='{expectedResource}'."));
            }

            if (allowedActions is { Length: > 0 } &&
                !allowedActions.Any(a => string.Equals(a, envelope.Action?.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return (null, McpToolResults.Error(
                    $"Backup file action '{envelope.Action}' is not supported for {expectedResource} undo (supported: {string.Join(", ", allowedActions)}).",
                    $"Pass a valid {expectedResource} backup file."));
            }

            var envError = ValidateEnvironmentHost(envelope.EnvironmentHost, currentEnvironmentHost, resolvedPath);
            if (envError != null)
                return (null, envError);

            return (new LoadedBackupEnvelope(envelope, resolvedPath), null);
        }

        internal static (LoadedBinaryBackup? Loaded, CallToolResult? Error) LoadBinaryEnvelope(
            string? backupPathInput,
            string? workspaceFolder,
            string expectedResource,
            string? currentEnvironmentHost,
            string? defaultContentExtension = null)
        {
            if (string.IsNullOrWhiteSpace(backupPathInput))
            {
                return (null, McpToolResults.Error(
                    "payload.backup_path is required for action='undo'.",
                    $"Pass the backupPath (.meta.json or content file) returned by a previous {expectedResource} delete."));
            }

            var resolvedInput = DevKitWorkspaceHelper.ResolveBackupPath(backupPathInput, workspaceFolder);
            string metaPath;
            string? contentPath = null;

            if (resolvedInput.EndsWith(".meta.json", StringComparison.OrdinalIgnoreCase))
            {
                metaPath = resolvedInput;
            }
            else
            {
                contentPath = resolvedInput;
                var dir = Path.GetDirectoryName(resolvedInput) ?? "";
                var fileName = Path.GetFileName(resolvedInput);
                var ext = Path.GetExtension(fileName);
                var stem = string.IsNullOrEmpty(ext) ? fileName : fileName.Substring(0, fileName.Length - ext.Length);
                metaPath = Path.Combine(dir, stem + ".meta.json");
            }

            var (loaded, loadError) = LoadEnvelope(metaPath, workspaceFolder, expectedResource, currentEnvironmentHost);
            if (loadError != null)
                return (null, loadError);

            if (contentPath == null)
            {
                var dir = Path.GetDirectoryName(metaPath) ?? "";
                var metaFileName = Path.GetFileName(metaPath);
                var stem = metaFileName.Substring(0, metaFileName.Length - ".meta.json".Length);

                var extFromData = GetString(loaded!.Envelope.Data, "contentExtension")
                    ?? GetString(loaded.Envelope.Data, "fileExtension")
                    ?? defaultContentExtension;

                if (!string.IsNullOrWhiteSpace(extFromData))
                {
                    var candidate = Path.Combine(dir, stem + (extFromData.StartsWith(".") ? extFromData : "." + extFromData));
                    if (File.Exists(candidate))
                        contentPath = candidate;
                }

                if (contentPath == null && Directory.Exists(dir))
                {
                    contentPath = Directory.GetFiles(dir, stem + ".*")
                        .FirstOrDefault(f => !f.EndsWith(".meta.json", StringComparison.OrdinalIgnoreCase));
                }
            }

            if (string.IsNullOrWhiteSpace(contentPath) || !File.Exists(contentPath))
            {
                return (null, McpToolResults.Error(
                    $"Paired backup content file not found alongside '{metaPath}'.",
                    "Ensure both the content file and its .meta.json pair exist in the same backup directory."));
            }

            var bytes = File.ReadAllBytes(contentPath);
            return (new LoadedBinaryBackup(loaded!.Envelope, bytes, metaPath, contentPath), null);
        }

        internal static string? GetString(JsonElement obj, params string[] names)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.String)
                    return prop.GetString();
            }
            return null;
        }

        internal static int? GetInt(JsonElement obj, params string[] names)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val))
                    return val;
            }
            return null;
        }

        internal static bool? GetBool(JsonElement obj, params string[] names)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(obj, name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    return prop.GetBoolean();
            }
            return null;
        }

        internal static Guid? GetGuid(JsonElement obj, params string[] names)
        {
            var raw = GetString(obj, names);
            return Guid.TryParse(raw, out var g) && g != Guid.Empty ? g : null;
        }

        internal static bool TryGetPropertyIgnoreCase(JsonElement obj, string propertyName, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object)
            {
                if (obj.TryGetProperty(propertyName, out value))
                    return true;
                foreach (var p in obj.EnumerateObject())
                {
                    if (string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                    {
                        value = p.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }
    }
}
