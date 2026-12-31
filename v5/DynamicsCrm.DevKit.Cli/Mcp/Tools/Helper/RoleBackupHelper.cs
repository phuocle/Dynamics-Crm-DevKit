using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class RoleBackupHelper
    {
        public static string SaveBackup(Guid roleId, string roleName, Guid businessUnitId,
            List<RoleBackupPrivilege> privileges, string workspaceFolder,
            string envFolder = "default", string action = "update",
            List<RoleBackupPrincipal> assignedUsers = null,
            List<RoleBackupPrincipal> assignedTeams = null,
            string environmentHost = null)
        {
            var safeAction = string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();

            var snapshot = new RoleBackupSnapshot
            {
                Note = "Backup of security role privileges. To undo: call manage_admin(resource='role', action='undo', payload={\"backup_path\":\"<this file>\"}). If the role was deleted, undo attempts to re-create it with the original role ID (falling back to a new role ID if Dataverse rejects the original ID). Assigned users/teams are recorded for reference only and are never auto-reassigned.",
                RoleId = roleId.ToString(),
                RoleName = roleName,
                BusinessUnitId = businessUnitId.ToString(),
                BackedUpOn = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                Privileges = privileges,
                AssignedUsers = assignedUsers is { Count: > 0 } ? assignedUsers : null,
                AssignedTeams = assignedTeams is { Count: > 0 } ? assignedTeams : null
            };

            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder,
                envFolder,
                environmentHost,
                tool: "manage_admin",
                resource: "role",
                action: safeAction,
                objectId: roleId,
                objectName: roleName,
                undoSupported: true,
                suffixWithExt: $"{safeAction}.role.json",
                data: snapshot,
                subSegments: roleId.ToString("N"));
        }

        public static RoleBackupSnapshot DeserializeSnapshot(JsonElement data) =>
            data.Deserialize<RoleBackupSnapshot>(McpUndoPipeline.EnvelopeJsonOptions);

        public static RoleBackupSnapshot LoadBackup(string backupPath)
        {
            var json = System.IO.File.ReadAllText(backupPath, System.Text.Encoding.UTF8);
            var envelope = JsonSerializer.Deserialize<BackupEnvelope>(json, McpUndoPipeline.EnvelopeJsonOptions);
            return envelope != null && envelope.SchemaVersion == BackupEnvelope.CurrentSchemaVersion && envelope.Data.ValueKind == JsonValueKind.Object
                ? DeserializeSnapshot(envelope.Data)
                : null;
        }
    }

    internal sealed class RoleBackupSnapshot
    {
        [JsonPropertyName("note")]
        public string Note { get; set; }

        [JsonPropertyName("roleId")]
        public string RoleId { get; set; }

        [JsonPropertyName("roleName")]
        public string RoleName { get; set; }

        [JsonPropertyName("businessUnitId")]
        public string BusinessUnitId { get; set; }

        [JsonPropertyName("backedUpOn")]
        public string BackedUpOn { get; set; }

        [JsonPropertyName("timestampUtc")]
        public string TimestampUtc { get; set; }

        [JsonPropertyName("privileges")]
        public List<RoleBackupPrivilege> Privileges { get; set; } = new List<RoleBackupPrivilege>();

        [JsonPropertyName("assignedUsers")]
        public List<RoleBackupPrincipal> AssignedUsers { get; set; }

        [JsonPropertyName("assignedTeams")]
        public List<RoleBackupPrincipal> AssignedTeams { get; set; }
    }

    internal sealed class RoleBackupPrincipal
    {
        [JsonPropertyName("id")]
        public string Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; }
    }

    internal sealed class RoleBackupPrivilege
    {
        [JsonPropertyName("privilegeId")]
        public string PrivilegeId { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; }

        [JsonPropertyName("depth")]
        public string Depth { get; set; }
    }
}
