using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class RoleBackupHelper
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static string SaveBackup(Guid roleId, string roleName, Guid businessUnitId,
            List<RoleBackupPrivilege> privileges, string workspaceFolder,
            string envFolder = "default", string action = "update",
            List<RoleBackupPrincipal> assignedUsers = null,
            List<RoleBackupPrincipal> assignedTeams = null)
        {
            var backupDir = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, "role", roleId.ToString("N"));
            var safeAction = string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();

            var snapshot = new RoleBackupSnapshot
            {
                Note = "Backup of security role privileges. To restore: call manage_admin(resource='role') with action='restore' and backup_path=<this file>. If the role was deleted, restore attempts to re-create it with the original role ID (falling back to a new role ID if Dataverse rejects the original ID).",
                RoleId = roleId.ToString(),
                RoleName = roleName,
                BusinessUnitId = businessUnitId.ToString(),
                BackedUpOn = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                Privileges = privileges,
                AssignedUsers = assignedUsers is { Count: > 0 } ? assignedUsers : null,
                AssignedTeams = assignedTeams is { Count: > 0 } ? assignedTeams : null
            };

            return DevKitWorkspaceHelper.WriteUniqueBackupText(
                backupDir,
                roleId,
                $"{safeAction}.role.json",
                JsonSerializer.Serialize(snapshot, JsonOptions));
        }

        public static RoleBackupSnapshot LoadBackup(string backupPath)
        {
            var json = File.ReadAllText(backupPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<RoleBackupSnapshot>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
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
