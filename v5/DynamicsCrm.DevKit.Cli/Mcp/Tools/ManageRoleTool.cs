using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageRoleTool : McpToolBase
    {
        private const int RoleComponentType = 20;
        internal const int InlinePrivilegeLimit = 200;
        private const int InlinePrivilegeGroupPreviewLimit = 25;

        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        private string _workspaceFolder;
        internal string _envFolder = "default";
        internal string _environmentHost;
        internal string WorkspaceFolder { get => _workspaceFolder; init => _workspaceFolder = value; }

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal Func<ModelContextProtocol.Protocol.ElicitRequestParams, System.Threading.CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>> AskUser { get; set; }
        internal string[] BatchUserIds { get; init; }
        internal string[] BatchTeamIds { get; init; }
        internal bool ContinueOnError { get; init; } = true;
        internal int MaxParallelism { get; init; } = 1;

        public ManageRoleTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageRoleTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Manage Dataverse security roles: list/detail/user, assign/unassign, create/update/delete/copy and undo. Mutations require System Administrator. list shows root roles; user includes direct and team-inherited roles.\n\n" +
            "update/delete save a pre-change backup; undo takes backup_path. Undoing a deleted role attempts to re-create it with its original role ID (falling back to a new role ID if rejected); delete backups also record assigned users/teams for manual re-assignment (never auto-reassigned). Managed roles cannot be deleted; copy them instead. Ambiguous role-name matches return candidates.\n\n" +
            "Use user with entity_name to inspect effective privileges; detail shows role privileges. Use get_context(action='whoami') for the current user.\n\n" +
            "WHEN TO USE:\n" +
            "- Debug 'access denied' (action='user' + entity_name)\n" +
            "- Audit role privileges (action='detail')\n" +
            "- Provision access (assign/unassign or create/copy)\n" +
            "- Roll back a bad privilege update or a mistaken delete (action='undo')\n\n" +
            "RELATED TOOLS:\n" +
            "- get_context(action='whoami') → verify the connected user and their direct roles\n" +
            "- manage_data(resource='record') → read/create/update role and team records directly\n" +
            "- query_data(mode='fetchxml') → query roles and privileges with deterministic filters")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            McpServer server,
            [Description("list, detail, user, assign, unassign, create, update, delete, copy, undo.")] string action = "",
            [Description("Email or GUID. Required for user; assign/unassign require user_id or team_id.")] string user_id = "",
            [Description("Team GUID or exact name. assign/unassign: assign the role to this team instead of a user (members inherit it).")] string team_id = "",
            [Description("Role GUID. For detail only, this may also be a role name; if empty, role_name is used. Required: detail/assign/unassign/update/delete/copy.")] string role_id = "",
            [Description("list: filter (contains). detail: role display name when role_id is empty. create/update/copy: new name.")] string role_name = "",
            [Description("BU GUID. list: filter. create: target BU (empty = root).")] string business_unit_id = "",
            [Description("detail/user: filter privileges by entity Display Name or logical name.")] string entity_name = "",
            [Description("update only. JSON array: [{\"entity\":\"account\",\"right\":\"Read\",\"depth\":\"Organization\"},...]. entity = Display Name or logical name. activitypointer, activity, and email use shared activity privileges; right = Create|Read|Write|Delete|Append|AppendTo|Assign|Share, or '*' for available rights on the entity; depth = User|BusinessUnit|Parent:ChildBU|Organization (broadest coverage: User < BusinessUnit < Parent:ChildBU < Organization), or None to remove.")] string privileges = "",
            [Description("undo only: .role.json backup file path written by update/delete (result's backupPath). Backups are at .devkit/{envId}/role/{roleId}/.")] string backup_path = "",
            [Description("list only. Max 250.")] int max_records = 50,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default,
            [Description("Optional unmanaged solution display or unique name for create, update, or copy. Update can add an existing role with just role_id and solution_name.")] string solution_name = null)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageRoleTool(conn.OrgService, conn.Options, conn.Context) { _envFolder = conn.EnvFolderName, _environmentHost = conn.EnvironmentHost };
                return worker.manage_role(server, action, user_id, team_id, role_id, role_name, business_unit_id, entity_name, privileges, backup_path, max_records, solution_name);
            }, cancellationToken);
        }

        public async Task<CallToolResult> manage_role(
            McpServer server,
            [Description("list, detail, user, assign, unassign, create, update, delete, copy, undo.")] string action = "",
            [Description("Email or GUID. Required for user; assign/unassign require user_id or team_id.")] string user_id = "",
            [Description("Team GUID or exact name. assign/unassign: assign the role to this team instead of a user (members inherit it).")] string team_id = "",
            [Description("Role GUID. For detail only, this may also be a role name; if empty, role_name is used. Required: detail/assign/unassign/update/delete/copy.")] string role_id = "",
            [Description("list: filter (contains). detail: role display name when role_id is empty. create/update/copy: new name.")] string role_name = "",
            [Description("BU GUID. list: filter. create: target BU (empty = root).")] string business_unit_id = "",
            [Description("detail/user: filter privileges by entity Display Name or logical name.")] string entity_name = "",
            [Description("update only. JSON array: [{\"entity\":\"account\",\"right\":\"Read\",\"depth\":\"Organization\"},...]. entity = Display Name or logical name. activitypointer, activity, and email use shared activity privileges; right = Create|Read|Write|Delete|Append|AppendTo|Assign|Share, or '*' for available rights on the entity; depth = User|BusinessUnit|Parent:ChildBU|Organization (broadest coverage: User < BusinessUnit < Parent:ChildBU < Organization), or None to remove.")] string privileges = "",
            [Description("undo only: .role.json backup file path written by update/delete (result's backupPath). Backups are at .devkit/{envId}/role/{roleId}/.")] string backup_path = "",
            [Description("list only. Max 250.")] int max_records = 50,
            string solution_name = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.",
                        "Valid values: 'list', 'detail', 'user', 'assign', 'unassign', 'create', 'update', 'delete', 'copy', 'undo'.");

                var normalizedAction = action.Trim().ToLowerInvariant();

                var isMutation = normalizedAction is "assign" or "unassign" or "create" or "update" or "delete" or "copy" or "undo";
                if (isMutation)
                {
                    var gateError = RequireSystemAdministrator(normalizedAction);
                    if (gateError != null)
                        return gateError;
                }

                string solutionUniqueName = null;
                if (!string.IsNullOrWhiteSpace(solution_name))
                {
                    if (normalizedAction is not ("create" or "update" or "copy" or "undo"))
                        return Error("solution_name is supported for role create, update, copy, and undo.");

                    var solution = SolutionResolverHelper.Resolve(_orgService, solution_name, requireUnmanaged: true);
                    if (!solution.IsSuccess)
                        return Error(solution.Error, "Use inspect_metadata(resource='solution_components') to find an unmanaged solution.");

                    solutionUniqueName = solution.UniqueName;
                }

                if (normalizedAction is "update" or "delete" or "undo")
                    _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken);

                if ((BatchUserIds != null || BatchTeamIds != null) && normalizedAction is not ("assign" or "unassign"))
                    return Error("user_ids and team_ids are only supported for 'assign' and 'unassign' actions.");

                return normalizedAction switch
                {
                    "list" => HandleList(role_name?.Trim(), business_unit_id?.Trim(), max_records),
                    "detail" => HandleDetail(role_id?.Trim(), role_name?.Trim(), entity_name?.Trim()),
                    "user" => HandleUser(user_id?.Trim(), entity_name?.Trim()),
                    "assign" => await HandleAssignAsync(user_id?.Trim(), team_id?.Trim(), role_id?.Trim(), cancellationToken).ConfigureAwait(false),
                    "unassign" => await HandleUnassignAsync(user_id?.Trim(), team_id?.Trim(), role_id?.Trim(), cancellationToken).ConfigureAwait(false),
                    "create" => HandleCreate(role_name?.Trim(), business_unit_id?.Trim(), solutionUniqueName),
                    "update" => HandleUpdate(role_id?.Trim(), role_name?.Trim(), privileges, solutionUniqueName),
                    "delete" => await HandleDeleteAsync(role_id?.Trim(), cancellationToken).ConfigureAwait(false),
                    "copy" => HandleCopy(role_id?.Trim(), role_name?.Trim(), solutionUniqueName),
                    "undo" => HandleUndo(backup_path?.Trim(), solutionUniqueName),
                    _ => Error($"Invalid action '{action}'.",
                        "Valid values: 'list', 'detail', 'user', 'assign', 'unassign', 'create', 'update', 'delete', 'copy', 'undo'.")
                };
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleList(string roleName, string businessUnitId, int maxRecords)
        {
            if (maxRecords < 1) maxRecords = 50;
            if (maxRecords > 250) maxRecords = 250;

            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet(
                    "roleid", "name", "businessunitid", "parentroleid", "ismanaged",
                    "iscustomizable", "createdon"),
                TopCount = maxRecords
            };

            query.Criteria.AddCondition("parentroleid", ConditionOperator.Null);

            if (!string.IsNullOrWhiteSpace(roleName))
            {
                var escapedName = roleName.Replace("[", "[[]").Replace("%", "[%]");
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{escapedName}%");
            }

            if (!string.IsNullOrWhiteSpace(businessUnitId))
            {
                if (!Guid.TryParse(businessUnitId, out var buId))
                    return Error($"'{businessUnitId}' is not a valid GUID for business_unit_id.",
                        "Pass the businessunitid GUID of an existing business unit, or omit business_unit_id.");
                query.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, buId);
            }

            query.AddOrder("name", OrderType.Ascending);

            var result = _orgService.RetrieveMultiple(query);
            var roles = result.Entities;

            if (roles.Count == 0)
            {
                var hint = !string.IsNullOrWhiteSpace(roleName) ? $" matching '{roleName}'" : "";
                return Success($"0 roles found{hint}.", new ManageRoleResult
                {
                    Action = "list",
                    TotalCount = 0
                });
            }

            var entries = roles.Select(MapRoleEntry).ToList();

            var countWord = entries.Count == 1 ? "role" : "roles";
            return Success($"{entries.Count} {countWord} found.", new ManageRoleResult
            {
                Action = "list",
                TotalCount = entries.Count,
                Roles = entries
            });
        }

        private CallToolResult HandleDetail(string roleId, string roleNameInput, string entityFilter)
        {
            var roleReference = !string.IsNullOrWhiteSpace(roleId) ? roleId : roleNameInput;
            var resolvedRole = ResolveRoleForDetail(roleReference);
            if (resolvedRole.AmbiguousRoles != null)
                return Error(resolvedRole.Error,
                    "Re-call with the exact roleid GUID or a more specific role_name.",
                    new ManageRoleResult
                    {
                        Action = "detail",
                        TotalCount = resolvedRole.AmbiguousRoles.Count,
                        Roles = resolvedRole.AmbiguousRoles
                    });
            if (!string.IsNullOrEmpty(resolvedRole.Error))
            {
                if (resolvedRole.Error.StartsWith("role_id or role_name is required", StringComparison.Ordinal))
                    return Error(resolvedRole.Error,
                        "Pass role_id (GUID) or role_name (Display Name). Use action='list' to discover roles.");
                if (resolvedRole.Error.EndsWith("is not a valid GUID.", StringComparison.Ordinal) ||
                    resolvedRole.Error.StartsWith("No security role found with ID", StringComparison.Ordinal))
                    return Error(resolvedRole.Error,
                        "Use action='list' to find valid role IDs.");
                return Error(resolvedRole.Error,
                    "Use action='list' to find valid roles.");
            }

            var role = resolvedRole.Role;
            var id = role.GetAttributeValue<Guid>("roleid");
            var roleName = role.GetAttributeValue<string>("name") ?? "";
            var entry = MapRoleEntry(role);

            var privileges = GetRolePrivileges(id);
            var totalPrivileges = privileges.Count;

            if (totalPrivileges == 0 && string.IsNullOrWhiteSpace(entityFilter))
                return Success($"Security role '{roleName}' ({id}): 0 privileges.", new ManageRoleResult
                {
                    Action = "detail",
                    TotalCount = 0,
                    RoleId = id.ToString(),
                    RoleName = roleName,
                    Roles = [entry]
                });

            var resolvedEntityFilter = ResolveEntityFilter(entityFilter);
            if (resolvedEntityFilter != null && !resolvedEntityFilter.IsSuccess)
                return EntityFilterError(entityFilter, "detail", resolvedEntityFilter);
            entityFilter = resolvedEntityFilter?.Value.LogicalName;

            var matchedPrivilegeIds = string.IsNullOrWhiteSpace(entityFilter)
                ? null
                : GetPrivilegeIdsForEntity(entityFilter);
            var groups = GroupPrivilegesByEntityWithIds(privileges, entityFilter, matchedPrivilegeIds)
                .Select(g => new RolePrivilegeGroup
                {
                    Entity = g.Key,
                    Count = g.Value.Count,
                    Privileges = g.Value
                        .OrderBy(p => p.Right)
                        .Select(p => new RolePrivilegeEntry { Right = p.Right, Depth = p.Depth })
                        .ToList()
                })
                .OrderBy(g => g.Entity)
                .ToList();
            var shownCount = groups.Sum(g => g.Count ?? 0);

            var filterSuffix = string.IsNullOrWhiteSpace(entityFilter) ? "" : $" on entity '{entityFilter}'";

            if (groups.Count == 0)
                return Success($"Security role '{roleName}' ({id}): 0 privileges{filterSuffix} (role has {totalPrivileges} total).", new ManageRoleResult
                {
                    Action = "detail",
                    TotalCount = 0,
                    RoleId = id.ToString(),
                    RoleName = roleName,
                    EntityName = entityFilter,
                    Roles = [entry]
                });

            string offloadFilePath = null;
            bool? privilegesTruncated = null;
            int? privilegesPreviewCount = null;
            string offloadHint = null;
            var inlineGroups = groups;

            if (string.IsNullOrWhiteSpace(entityFilter) && shownCount > InlinePrivilegeLimit)
            {
                var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(_workspaceFolder, _envFolder, "roles");
                var fullJson = JsonSerializer.Serialize(new
                {
                    action = "detail",
                    roleId = id.ToString(),
                    roleName,
                    totalCount = shownCount,
                    privilegeGroups = groups
                }, new JsonSerializerOptions { WriteIndented = true });
                offloadFilePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, id, "privileges.json", fullJson);
                inlineGroups = groups.Take(InlinePrivilegeGroupPreviewLimit).ToList();
                privilegesTruncated = true;
                privilegesPreviewCount = inlineGroups.Sum(g => g.Count ?? 0);
                offloadHint = McpFileOffloadHint.InspectFile(offloadFilePath) +
                    " Or re-call with entity_name='<table_logical_name>' to filter privileges for one table inline.";
            }

            var detailSummary = offloadFilePath != null
                ? $"Security role '{roleName}' ({id}): {shownCount} privileges across {groups.Count} entities (full list written to file; showing first {inlineGroups.Count} entity groups / {privilegesPreviewCount} privileges)."
                : $"Security role '{roleName}' ({id}): {shownCount} privileges across {groups.Count} entities{filterSuffix} (role has {totalPrivileges} total).";

            return Success(detailSummary, new ManageRoleResult
            {
                Action = "detail",
                TotalCount = shownCount,
                RoleId = id.ToString(),
                RoleName = roleName,
                EntityName = entityFilter,
                Roles = [entry],
                PrivilegeGroups = inlineGroups,
                FilePath = offloadFilePath,
                PrivilegesTruncated = privilegesTruncated,
                PrivilegesPreviewCount = privilegesPreviewCount
            }, hint: offloadHint);
        }

        private CallToolResult HandleUser(string userId, string entityFilter)
        {
            if (string.IsNullOrWhiteSpace(userId))
                return Error("user_id is required for 'user' action.",
                    "Provide the user's email or systemuserid GUID.");

            var userResult = GetUser(userId);
            if (userResult.MultipleUsers != null)
                return Error(userResult.Error,
                    "Re-call with the exact systemuserid GUID from the Detail list.",
                    BuildMultipleUsersDetails("user", userResult.MultipleUsers));
            if (userResult.Error != null)
                return Error(userResult.Error,
                    "Pass the user's email (internalemailaddress) or systemuserid GUID.");

            var userEntity = userResult.User;
            var userIdGuid = userEntity.GetAttributeValue<Guid>("systemuserid");
            var fullName = userEntity.GetAttributeValue<string>("fullname") ?? "";
            var email = userEntity.GetAttributeValue<string>("internalemailaddress") ?? "";
            var isDisabled = userEntity.GetAttributeValue<bool>("isdisabled");
            var buRef = userEntity.GetAttributeValue<EntityReference>("businessunitid");

            var userEntry = new RoleUserEntry
            {
                UserId = userIdGuid.ToString(),
                FullName = fullName,
                Email = email,
                Status = isDisabled ? "Disabled" : "Active",
                BusinessUnit = buRef?.Name ?? buRef?.Id.ToString()
            };

            var rolesFetchXml = $@"
<fetch>
  <entity name='systemuserroles'>
    <attribute name='roleid' />
    <link-entity name='role' from='roleid' to='roleid' alias='r'>
      <attribute name='name' />
      <attribute name='ismanaged' />
      <attribute name='iscustomizable' />
      <attribute name='businessunitid' />
    </link-entity>
    <filter>
      <condition attribute='systemuserid' operator='eq' value='{userIdGuid}' />
    </filter>
  </entity>
</fetch>";

            var rolesResult = _orgService.RetrieveMultiple(new FetchExpression(rolesFetchXml));

            var roleEntries = new List<RoleEntry>();
            var roleIds = new List<Guid>();
            foreach (var roleEntity in rolesResult.Entities)
            {
                var roleId = roleEntity.GetAttributeValue<Guid>("roleid");
                var roleName = GetAliasedValue<string>(roleEntity, "r.name") ?? "";
                var isManaged = GetAliasedValue<bool>(roleEntity, "r.ismanaged");
                var isCustomizable = GetAliasedValue<bool>(roleEntity, "r.iscustomizable");
                var roleBuRef = GetAliasedValue<EntityReference>(roleEntity, "r.businessunitid");

                roleIds.Add(roleId);
                roleEntries.Add(new RoleEntry
                {
                    RoleId = roleId.ToString(),
                    Name = roleName,
                    BusinessUnit = roleBuRef?.Name ?? roleBuRef?.Id.ToString(),
                    IsManaged = isManaged,
                    IsCustomizable = isCustomizable
                });
            }

            var teamRoleEntries = GetTeamRolesForUser(userIdGuid);
            var structured = new ManageRoleResult
            {
                Action = "user",
                TotalCount = roleEntries.Count,
                UserId = userIdGuid.ToString(),
                UserName = fullName,
                User = userEntry,
                Roles = roleEntries.Count > 0 ? roleEntries : null,
                RolesViaTeams = teamRoleEntries.Count > 0 ? teamRoleEntries : null
            };
            var allRoleIds = roleIds.Concat(teamRoleEntries.Select(t => Guid.Parse(t.RoleId))).ToList();

            var teamSuffix = teamRoleEntries.Count > 0
                ? $", {teamRoleEntries.Count} role(s) via team(s)"
                : "";

            if (!string.IsNullOrWhiteSpace(entityFilter))
            {
                var resolvedEntityFilter = ResolveEntityFilter(entityFilter);
                if (resolvedEntityFilter != null && !resolvedEntityFilter.IsSuccess)
                    return EntityFilterError(entityFilter, "user", resolvedEntityFilter);
                entityFilter = resolvedEntityFilter?.Value.LogicalName;

                structured.EntityName = entityFilter;

                var allPrivileges = new List<PrivilegeInfo>();
                foreach (var roleId in allRoleIds)
                {
                    var privs = GetRolePrivileges(roleId);
                    allPrivileges.AddRange(privs);
                }

                var entityPrivs = allPrivileges
                    .Where(p => string.Equals(p.EntityName, entityFilter, StringComparison.OrdinalIgnoreCase))
                    .GroupBy(p => p.Right)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(p => DepthRank(p.Depth)).First());

                if (entityPrivs.Count == 0)
                {
                    structured.EffectivePrivileges = null;
                    structured.MissingRights = null;
                    return Success($"User '{fullName}' ({userIdGuid}): {roleEntries.Count} role(s) assigned{teamSuffix}, NO privileges on entity '{entityFilter}'.", structured);
                }

                structured.EffectivePrivileges = entityPrivs
                    .OrderBy(p => p.Key)
                    .Select(p => new RolePrivilegeEntry { Right = p.Key, Depth = p.Value.Depth })
                    .ToList();

                var missingRights = StandardRights
                    .Where(r => !entityPrivs.ContainsKey(r))
                    .ToList();
                structured.MissingRights = missingRights.Count > 0 ? missingRights : null;

                var missingSuffix = missingRights.Count > 0 ? $", missing: {string.Join(", ", missingRights)}" : "";
                return Success($"User '{fullName}' ({userIdGuid}): {roleEntries.Count} role(s) assigned{teamSuffix}, {entityPrivs.Count} rights on entity '{entityFilter}'{missingSuffix}.", structured);
            }

            var countWord = roleEntries.Count == 1 ? "role" : "roles";
            return Success($"User '{fullName}' ({userIdGuid}): {roleEntries.Count} {countWord} assigned{teamSuffix}.", structured);
        }

        private CallToolResult HandleAssign(string userId, string teamId, string roleId) =>
            ApplyAssignment(userId, teamId, roleId, isAssign: true);

        private CallToolResult HandleUnassign(string userId, string teamId, string roleId) =>
            ApplyAssignment(userId, teamId, roleId, isAssign: false);

        private Task<CallToolResult> HandleAssignAsync(string userId, string teamId, string roleId, CancellationToken cancellationToken)
        {
            return ApplyAssignmentAsync(userId, teamId, roleId, isAssign: true, cancellationToken);
        }

        private Task<CallToolResult> HandleUnassignAsync(string userId, string teamId, string roleId, CancellationToken cancellationToken)
        {
            return ApplyAssignmentAsync(userId, teamId, roleId, isAssign: false, cancellationToken);
        }

        private async Task<CallToolResult> ApplyAssignmentAsync(string userId, string teamId, string roleId, bool isAssign, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(userId) && BatchUserIds != null)
                return Error("Cannot specify both 'user_id' and 'user_ids'. Use either 'user_id' (single) or 'user_ids' (batch).");
            if (!string.IsNullOrWhiteSpace(teamId) && BatchTeamIds != null)
                return Error("Cannot specify both 'team_id' and 'team_ids'. Use either 'team_id' (single) or 'team_ids' (batch).");

            if (BatchUserIds != null || BatchTeamIds != null)
                return await ApplyBatchAssignmentAsync(roleId, isAssign, cancellationToken).ConfigureAwait(false);

            return ApplyAssignment(userId, teamId, roleId, isAssign);
        }

        private async Task<CallToolResult> ApplyBatchAssignmentAsync(string roleId, bool isAssign, CancellationToken cancellationToken)
        {
            var actionWord = isAssign ? "assign" : "unassign";
            if (MaxParallelism < 1 || MaxParallelism > 8)
                return Error($"Invalid max_parallelism '{MaxParallelism}'.", "Provide an integer between 1 and 8.");

            var hasBlankUser = BatchUserIds != null && BatchUserIds.Any(string.IsNullOrWhiteSpace);
            var hasBlankTeam = BatchTeamIds != null && BatchTeamIds.Any(string.IsNullOrWhiteSpace);
            if (hasBlankUser || hasBlankTeam)
                return Error("All entries in user_ids and team_ids must be non-empty strings.");

            var uniqueUsers = (BatchUserIds ?? [])
                .Select(s => s.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var uniqueTeams = (BatchTeamIds ?? [])
                .Select(s => s.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (uniqueUsers.Count == 0 && uniqueTeams.Count == 0)
                return Error($"user_ids (or team_ids) must contain at least one entry for batch '{actionWord}'.",
                    "Pass an array of user GUIDs/emails in user_ids and/or team GUIDs/exact names in team_ids.");

            if (string.IsNullOrWhiteSpace(roleId))
                return Error($"role_id is required for '{actionWord}' action.",
                    "Pass the role GUID or exact root role name. Use action='list' to find valid roles.");

            var (role, resolveError) = ResolveRoleForMutation(roleId, actionWord);
            if (resolveError != null)
                return resolveError;
            var roleGuid = role.Id;
            var roleName = role.GetAttributeValue<string>("name") ?? "";

            // Resolve selectors once and deduplicate by resolved principal GUID
            var items = new List<BatchAssignmentItem>();
            var resolvedTargets = new List<(bool IsTeam, Guid Id, string Name)>();
            var seenUserGuids = new HashSet<Guid>();
            var seenTeamGuids = new HashSet<Guid>();
            var stoppedEarly = false;

            foreach (var selector in uniqueUsers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var userResult = GetUser(selector);
                if (userResult.Error != null)
                {
                    items.Add(new BatchAssignmentItem { Id = selector, Name = null, Status = "failed", Error = userResult.Error });
                    if (!ContinueOnError) { stoppedEarly = true; break; }
                    continue;
                }
                var uid = userResult.User.GetAttributeValue<Guid>("systemuserid");
                if (uid == Guid.Empty) uid = userResult.User.Id;
                var uname = userResult.User.GetAttributeValue<string>("fullname") ?? "";
                if (seenUserGuids.Add(uid))
                    resolvedTargets.Add((false, uid, uname));
            }

            if (!stoppedEarly)
            {
                foreach (var selector in uniqueTeams)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var teamResult = ResolveTeam(selector);
                    if (teamResult.Error != null)
                    {
                        items.Add(new BatchAssignmentItem { Id = selector, Name = null, Status = "failed", Error = teamResult.Error });
                        if (!ContinueOnError) { stoppedEarly = true; break; }
                        continue;
                    }
                    var tid = teamResult.Team.GetAttributeValue<Guid>("teamid");
                    if (tid == Guid.Empty) tid = teamResult.Team.Id;
                    var tname = teamResult.Team.GetAttributeValue<string>("name") ?? "";
                    if (seenTeamGuids.Add(tid))
                        resolvedTargets.Add((true, tid, tname));
                }
            }

            if (!stoppedEarly && resolvedTargets.Count > 0)
            {
                var existingUsers = GetExistingAssignedIds("systemuserroles", "systemuserid", roleGuid, seenUserGuids);
                var existingTeams = GetExistingAssignedIds("teamroles", "teamid", roleGuid, seenTeamGuids);

                BatchAssignmentItem ProcessTarget((bool IsTeam, Guid Id, string Name) target)
                {
                    var alreadyAssigned = target.IsTeam
                        ? existingTeams.Contains(target.Id)
                        : existingUsers.Contains(target.Id);

                    if ((isAssign && alreadyAssigned) || (!isAssign && !alreadyAssigned))
                        return new BatchAssignmentItem { Id = target.Id.ToString("D"), Name = target.Name, Status = "skipped", Error = null };

                    if (_options.DryRun)
                        return new BatchAssignmentItem { Id = target.Id.ToString("D"), Name = target.Name, Status = "not_executed", Error = null };

                    var targetLogical = target.IsTeam ? "team" : "systemuser";
                    var relationship = target.IsTeam ? "teamroles_association" : "systemuserroles_association";
                    try
                    {
                        if (isAssign)
                            DataverseMutationExecutor.Associate(_context, _orgService,
                                targetLogical, target.Id, new Relationship(relationship),
                                new EntityReferenceCollection { new EntityReference("role", roleGuid) });
                        else
                            DataverseMutationExecutor.Disassociate(_context, _orgService,
                                targetLogical, target.Id, new Relationship(relationship),
                                new EntityReferenceCollection { new EntityReference("role", roleGuid) });
                        return new BatchAssignmentItem { Id = target.Id.ToString("D"), Name = target.Name, Status = "succeeded", Error = null };
                    }
                    catch (System.ServiceModel.FaultException<OrganizationServiceFault> ex) when (IsIdempotentAssignmentFault(ex, isAssign))
                    {
                        return new BatchAssignmentItem { Id = target.Id.ToString("D"), Name = target.Name, Status = "skipped", Error = null };
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        return new BatchAssignmentItem { Id = target.Id.ToString("D"), Name = target.Name, Status = "failed", Error = ex.Message };
                    }
                }

                if (MaxParallelism > 1 && ContinueOnError && _orgService is ServiceClient && !_options.DryRun)
                {
                    var results = new BatchAssignmentItem[resolvedTargets.Count];
                    await Parallel.ForEachAsync(
                        Enumerable.Range(0, resolvedTargets.Count),
                        new ParallelOptions { MaxDegreeOfParallelism = MaxParallelism, CancellationToken = cancellationToken },
                        (index, _) =>
                        {
                            results[index] = ProcessTarget(resolvedTargets[index]);
                            return ValueTask.CompletedTask;
                        }).ConfigureAwait(false);
                    items.AddRange(results);
                }
                else
                {
                    foreach (var target in resolvedTargets)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var item = ProcessTarget(target);
                        items.Add(item);
                        if (item.Status == "failed" && !ContinueOnError)
                            break;
                    }
                }
            }

            var succeeded = items.Count(i => i.Status == "succeeded");
            var skipped = items.Count(i => i.Status == "skipped");
            var failed = items.Count(i => i.Status == "failed");
            var total = items.Count;
            var payload = new
            {
                action = actionWord,
                roleId = roleGuid.ToString("D"),
                roleName,
                total,
                succeeded,
                skipped,
                failed,
                items
            };

            if (_options.DryRun)
            {
                var planned = items.Count(i => i.Status == "not_executed");
                return DryRun($"Would {actionWord.ToUpperInvariant()} role '{roleName}' ({roleGuid:D}): {planned} planned, {skipped} skipped, {failed} failed (total {total}).", payload);
            }

            var verb = isAssign ? "Assigned" : "Unassigned";
            return Success($"{verb} role '{roleName}' ({roleGuid:D}): {succeeded} succeeded, {skipped} skipped, {failed} failed (total {total}).", payload);
        }

        private HashSet<Guid> GetExistingAssignedIds(string intersectEntity, string principalAttr, Guid roleId, HashSet<Guid> candidateIds)
        {
            var assigned = new HashSet<Guid>();
            if (candidateIds.Count == 0)
                return assigned;
            try
            {
                var query = new QueryExpression(intersectEntity)
                {
                    ColumnSet = new ColumnSet(principalAttr)
                };
                query.Criteria.AddCondition("roleid", ConditionOperator.Equal, roleId);
                query.Criteria.AddCondition(principalAttr, ConditionOperator.In, candidateIds.Cast<object>().ToArray());
                var rows = _orgService.RetrieveMultiple(query)?.Entities;
                if (rows != null)
                {
                    foreach (var row in rows)
                    {
                        var id = row.GetAttributeValue<Guid>(principalAttr);
                        if (id != Guid.Empty)
                            assigned.Add(id);
                    }
                }
            }
            catch
            {
                // Fall back to Associate/Disassociate fault handling if intersect query is unsupported.
            }
            return assigned;
        }

        private static bool IsIdempotentAssignmentFault(System.ServiceModel.FaultException<OrganizationServiceFault> ex, bool isAssign)
        {
            var code = ex.Detail?.ErrorCode ?? 0;
            // 0x80040237 (-2147220937) = DuplicateRecord; 0x80040217 (-2147220969) = ObjectDoesNotExist
            return isAssign ? code == unchecked((int)0x80040237) : code == unchecked((int)0x80040217);
        }

        private sealed class BatchAssignmentItem
        {
            [System.Text.Json.Serialization.JsonPropertyName("id")]
            public string Id { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("name")]
            public string Name { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("status")]
            public string Status { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("error")]
            public string Error { get; set; }
        }

        private CallToolResult ApplyAssignment(string userId, string teamId, string roleId, bool isAssign)
        {
            var actionWord = isAssign ? "assign" : "unassign";
            var resultWord = isAssign ? "assigned" : "unassigned";

            if (string.IsNullOrWhiteSpace(userId) && string.IsNullOrWhiteSpace(teamId))
                return Error($"user_id (or team_id) is required for '{actionWord}' action.",
                    $"Pass user_id (email or systemuserid GUID) to {actionWord} the role for a user, or team_id (team GUID or exact name) for a team.");
            if (string.IsNullOrWhiteSpace(roleId))
                return Error($"role_id is required for '{actionWord}' action.",
                    "Pass the role GUID or exact root role name. Use action='list' to find valid roles.");

            var (role, resolveError) = ResolveRoleForMutation(roleId, actionWord);
            if (resolveError != null)
                return resolveError;
            var roleGuid = role.Id;
            var roleName = role.GetAttributeValue<string>("name") ?? "";

            string targetLogical;
            Guid targetId;
            string targetName;

            if (!string.IsNullOrWhiteSpace(teamId))
            {
                var teamResult = ResolveTeam(teamId);
                if (teamResult.MultipleTeams != null)
                    return Error(teamResult.Error,
                        "Re-call with the exact teamid GUID from the Detail list.",
                        BuildMultipleTeamsDetails(actionWord, teamResult.MultipleTeams));
                if (teamResult.Error != null)
                    return Error(teamResult.Error,
                        "Pass the teamid GUID or the exact team name.");

                targetLogical = "team";
                targetId = teamResult.Team.GetAttributeValue<Guid>("teamid");
                targetName = teamResult.Team.GetAttributeValue<string>("name") ?? "";
            }
            else
            {
                var userResult = GetUser(userId);
                if (userResult.MultipleUsers != null)
                    return Error(userResult.Error,
                        "Re-call with the exact systemuserid GUID from the Detail list.",
                        BuildMultipleUsersDetails(actionWord, userResult.MultipleUsers));
                if (userResult.Error != null)
                    return Error(userResult.Error,
                        "Pass the user's email (internalemailaddress) or systemuserid GUID.");

                targetLogical = "systemuser";
                targetId = userResult.User.GetAttributeValue<Guid>("systemuserid");
                targetName = userResult.User.GetAttributeValue<string>("fullname") ?? "";
            }

            var relationship = targetLogical == "team"
                ? "teamroles_association"
                : "systemuserroles_association";
            var targetLabel = targetLogical == "team" ? "team" : "user";

            var structured = new ManageRoleResult
            {
                Action = resultWord,
                RoleId = roleGuid.ToString(),
                RoleName = roleName,
                Status = resultWord
            };
            if (targetLogical == "team")
            {
                structured.TeamId = targetId.ToString();
                structured.TeamName = targetName;
            }
            else
            {
                structured.UserId = targetId.ToString();
                structured.UserName = targetName;
            }

            if (_options.DryRun)
            {
                structured.Action = actionWord;
                structured.Status = "not_executed";
                var direction = isAssign ? "to" : "from";
                return DryRun($"Would {actionWord.ToUpperInvariant()} role '{roleName}' ({roleGuid}) {direction} {targetLabel} '{targetName}' ({targetId}).", structured);
            }

            if (isAssign)
                DataverseMutationExecutor.Associate(_context, _orgService,
                    targetLogical,
                    targetId,
                    new Relationship(relationship),
                    new EntityReferenceCollection { new EntityReference("role", roleGuid) });
            else
                DataverseMutationExecutor.Disassociate(_context, _orgService,
                    targetLogical,
                    targetId,
                    new Relationship(relationship),
                    new EntityReferenceCollection { new EntityReference("role", roleGuid) });

            var verb = isAssign ? "Assigned" : "Unassigned";
            var preposition = isAssign ? "to" : "from";
            return Success($"{verb} role '{roleName}' {preposition} {targetLabel} '{targetName}'.", structured);
        }

        private CallToolResult HandleCreate(string roleName, string businessUnitId, string solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(roleName))
                return Error("role_name is required for 'create' action.",
                    "Pass role_name — the display name for the new role.");

            Guid buId;
            string buName;

            if (!string.IsNullOrWhiteSpace(businessUnitId))
            {
                if (!Guid.TryParse(businessUnitId, out buId))
                    return Error($"'{businessUnitId}' is not a valid GUID for business_unit_id.",
                        "Pass the businessunitid GUID of an existing business unit, or omit business_unit_id to use the root business unit.");

                var buQuery = new QueryExpression("businessunit")
                {
                    ColumnSet = new ColumnSet("name")
                };
                buQuery.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, buId);
                var buResult = _orgService.RetrieveMultiple(buQuery);
                if (buResult.Entities.Count == 0)
                    return Error($"No business unit found with ID '{businessUnitId}'.",
                        "Pass the businessunitid GUID of an existing business unit, or omit business_unit_id to use the root business unit.");
                buName = buResult.Entities[0].GetAttributeValue<string>("name") ?? "";
            }
            else
            {
                var rootBuQuery = new QueryExpression("businessunit")
                {
                    ColumnSet = new ColumnSet("businessunitid", "name")
                };
                rootBuQuery.Criteria.AddCondition("parentbusinessunitid", ConditionOperator.Null);
                var rootResult = _orgService.RetrieveMultiple(rootBuQuery);
                if (rootResult.Entities.Count == 0)
                    return Error("Could not find the root business unit.",
                        "Pass business_unit_id of an existing business unit explicitly.");
                buId = rootResult.Entities[0].GetAttributeValue<Guid>("businessunitid");
                buName = rootResult.Entities[0].GetAttributeValue<string>("name") ?? "";
            }

            if (_options.DryRun)
                return PreviewSolutionMutation($"Would CREATE role '{roleName}' in business unit '{buName}' ({buId}).", new ManageRoleResult
                {
                    Action = "create",
                    RoleName = roleName,
                    BusinessUnitId = buId.ToString(),
                    Status = "not_executed",
                    CreateMode = "metadata"
                }, solutionUniqueName);

            var roleEntity = new Entity("role")
            {
                ["name"] = roleName,
                ["businessunitid"] = new EntityReference("businessunit", buId)
            };

            var newId = DataverseMutationExecutor.Create(_context, _orgService, roleEntity);

            return CompleteSolutionMutation($"Created role '{roleName}' ({newId}) in business unit '{buName}'.", new ManageRoleResult
            {
                Action = "created",
                RoleId = newId.ToString(),
                RoleName = roleName,
                BusinessUnitId = buId.ToString(),
                Status = "created",
                CreateMode = (solutionUniqueName == null ? SolutionComponentCreateMode.None
                    : SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent).ToString()
            }, newId, solutionUniqueName);
        }

        private CallToolResult HandleUpdate(string roleId, string roleName, string privilegesJson, string solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(roleId))
                return Error("role_id is required for 'update' action.",
                    "Pass the roleid GUID of the role to update. Use action='list' to find valid role IDs.");
            var hasRoleChanges = !string.IsNullOrWhiteSpace(roleName) || !string.IsNullOrWhiteSpace(privilegesJson);
            if (!hasRoleChanges && solutionUniqueName == null)
                return Error("Nothing to update. Provide role_name (rename) and/or privileges (JSON array).",
                    "Example privileges: [{\"entity\":\"account\",\"right\":\"Read\",\"depth\":\"Organization\"}]. Use depth 'None' to remove a privilege.");
            var (existingRole, resolveError) = ResolveRoleForMutation(roleId, "update");
            if (resolveError != null)
                return resolveError;
            var id = existingRole.Id;

            var oldName = existingRole.GetAttributeValue<string>("name") ?? "";
            if (!hasRoleChanges)
            {
                var result = new ManageRoleResult
                {
                    Action = _options.DryRun ? "update" : "updated",
                    RoleId = id.ToString(),
                    RoleName = oldName,
                    Status = _options.DryRun ? "not_executed" : "updated"
                };
                return _options.DryRun
                    ? PreviewSolutionMutation($"Role '{oldName}' ({id}).", result, solutionUniqueName)
                    : CompleteSolutionMutation($"Role '{oldName}' ({id}).", result, id, solutionUniqueName);
            }

            var isCustomizable = existingRole.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value ?? true;
            if (!isCustomizable)
                return Error($"Role '{existingRole.GetAttributeValue<string>("name")}' is not customizable and cannot be updated.",
                    "Use action='copy' to clone its privileges into a new custom role, then update the copy.");

            var hasRename = !string.IsNullOrWhiteSpace(roleName) && !string.Equals(roleName, oldName, StringComparison.Ordinal);

            List<PrivilegeChangeInput> changes = null;
            if (!string.IsNullOrWhiteSpace(privilegesJson))
            {
                try
                {
                    changes = System.Text.Json.JsonSerializer.Deserialize<List<PrivilegeChangeInput>>(privilegesJson,
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }
                catch (System.Text.Json.JsonException ex)
                {
                    return Error($"privileges JSON is invalid: {ex.Message}",
                        "Format: [{\"entity\":\"account\",\"right\":\"Read\",\"depth\":\"Organization\"}].");
                }
                if (changes == null || changes.Count == 0)
                    return Error("privileges JSON must be a non-empty array.",
                        "Format: [{\"entity\":\"account\",\"right\":\"Read\",\"depth\":\"Organization\"}].");
            }

            var added = new List<string>();
            var updatedList = new List<string>();
            var removed = new List<string>();
            Dictionary<string, PrivilegeInfo> current = null;

            if (changes != null)
            {
                current = new Dictionary<string, PrivilegeInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in GetRolePrivileges(id))
                    current[$"{p.EntityName}|{p.Right}"] = p;

                foreach (var change in changes)
                {
                    var rightRaw = change.Right?.Trim();
                    var isWildcard = rightRaw == "*" || string.Equals(rightRaw, "all", StringComparison.OrdinalIgnoreCase);
                    if (!isWildcard)
                    {
                        var rightError = ValidateRight(rightRaw);
                        if (rightError != null) return Error(rightError.Value.Message, rightError.Value.Hint);
                    }
                    var depthError = ValidateDepth(change.Depth);
                    if (depthError != null) return Error(depthError.Value.Message, depthError.Value.Hint);

                    var entityInput = change.Entity?.Trim();
                    var isActivityAlias = string.Equals(entityInput, "activity", StringComparison.OrdinalIgnoreCase);
                    var resolvedEntity = isActivityAlias
                        ? DisplayNameFirstResolver.ResolveEntity(_orgService, "activitypointer", "manage_admin(resource='role')", matchMode: EntityNameMatchMode.ExactLogicalNameOnly)
                        : DisplayNameFirstResolver.ResolveEntity(_orgService, entityInput, "manage_admin(resource='role')");
                    if (!resolvedEntity.IsSuccess)
                    {
                        if (resolvedEntity.Status == ResolveStatus.Ambiguous)
                        {
                            var entityMatches = resolvedEntity.Candidates.Select(c => new TableMatchEntry
                            {
                                DisplayName = c.DisplayName ?? "",
                                LogicalName = c.LogicalName ?? "",
                                SchemaName = c.SchemaName ?? ""
                            }).ToList();
                            return Error(
                                $"privileges entity '{change.Entity}': {resolvedEntity.Error.Split("\r\n")[0]}",
                                "Re-call with a more specific entity value in privileges[].entity.",
                                new ManageRoleResult { Action = "update", EntityMatches = entityMatches });
                        }
                        return Error(
                            $"privileges entity '{change.Entity}': {resolvedEntity.Error.Split("\r\n")[0]}",
                            "Fix privileges[].entity: pass a valid entity Display Name or logical name (use inspect_metadata(resource='tables') to discover).");
                    }
                    var entityLogical = resolvedEntity.Value.LogicalName;

                    var isRemove = string.Equals(change.Depth?.Trim(), "None", StringComparison.OrdinalIgnoreCase);

                    if (isWildcard)
                    {
                        var privilegeEntity = GetPrivilegeEntityName(entityLogical);
                        var isOrganizationOwned = resolvedEntity.Value.OwnershipType?.HasFlag(OwnershipTypes.OrganizationOwned) == true;
                        var rights = isRemove
                            ? current.Keys
                                .Where(k => k.StartsWith(privilegeEntity + "|", StringComparison.OrdinalIgnoreCase))
                                .Select(k => k.Substring(privilegeEntity.Length + 1))
                                .ToArray()
                            : StandardRights;

                        foreach (var right in rights)
                        {
                            if (!isRemove && isOrganizationOwned && right is ("Assign" or "Share"))
                                continue;

                            var applyError = ApplyPrivilegeChange(current, entityLogical, right, change.Depth, isRemove, added, updatedList, removed, skipMissingPrivilege: true);
                            if (applyError != null) return Error(applyError.Value.Message, applyError.Value.Hint);
                        }
                        continue;
                    }

                    var applyErrorSingle = ApplyPrivilegeChange(current, entityLogical, rightRaw, change.Depth, isRemove, added, updatedList, removed);
                    if (applyErrorSingle != null) return Error(applyErrorSingle.Value.Message, applyErrorSingle.Value.Hint);
                }

                if (added.Count == 0 && updatedList.Count == 0 && removed.Count == 0 && !hasRename)
                    return Error("No effective privilege changes. All requested privileges already match the current role.",
                        "Use action='detail' to see current privileges, then change a depth, add a new right, or set depth 'None' to remove.");
            }

            var renamePart = hasRename ? $" → rename to '{roleName.Trim()}'" : "";
            var privPart = changes == null ? "" : $", privileges: {added.Count} added, {updatedList.Count} depth-changed, {removed.Count} removed";

            if (_options.DryRun)
                return PreviewSolutionMutation($"Would UPDATE role '{oldName}' ({id}){renamePart}{privPart}.", new ManageRoleResult
                {
                    Action = "update",
                    RoleId = id.ToString(),
                    RoleName = hasRename ? roleName.Trim() : null,
                    Status = "not_executed",
                    PrivilegesAdded = added.Count > 0 ? added : null,
                    PrivilegesUpdated = updatedList.Count > 0 ? updatedList : null,
                    PrivilegesRemoved = removed.Count > 0 ? removed : null
                }, solutionUniqueName);

            // Backup runs only when actually mutating (after DryRun check above)
            var backupBuRef = existingRole.GetAttributeValue<EntityReference>("businessunitid");
            var backupPath = RoleBackupHelper.SaveBackup(id, oldName, backupBuRef?.Id ?? Guid.Empty,
                GetRolePrivileges(id).Select(ToBackupPrivilege).ToList(), _workspaceFolder, _envFolder, "update",
                environmentHost: McpUndoPipeline.ResolveHost(_orgService, _environmentHost));

            if (hasRename)
            {
                var updateEntity = new Entity("role", id)
                {
                    ["name"] = roleName.Trim()
                };
                DataverseMutationExecutor.Update(_context, _orgService, updateEntity);
            }

            if (changes != null)
            {
                var finalPrivileges = new RolePrivilege[current.Count];
                var i = 0;
                foreach (var p in current.Values)
                {
                    finalPrivileges[i] = new RolePrivilege
                    {
                        PrivilegeId = p.PrivilegeId,
                        Depth = p.DepthMask >= 0 ? (PrivilegeDepth)MaskToDepthValue(p.DepthMask) : (PrivilegeDepth)ReverseDepthMask(p.Depth)
                    };
                    i++;
                }

                DataverseMutationExecutor.Execute(_context, _orgService, new ReplacePrivilegesRoleRequest
                {
                    RoleId = id,
                    Privileges = finalPrivileges
                });
            }

            var displayName = hasRename ? $"{oldName}' → '{roleName.Trim()}" : oldName;
            return CompleteSolutionMutation($"Updated role '{displayName}' ({id}){privPart}. Backup saved.", new ManageRoleResult
            {
                Action = "updated",
                RoleId = id.ToString(),
                RoleName = hasRename ? roleName.Trim() : oldName,
                Status = "updated",
                PrivilegesAdded = added.Count > 0 ? added : null,
                PrivilegesUpdated = updatedList.Count > 0 ? updatedList : null,
                PrivilegesRemoved = removed.Count > 0 ? removed : null,
                BackupPath = backupPath
            }, id, solutionUniqueName);
        }

        private static readonly string[] StandardRights =
            { "Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share" };

        private static readonly Dictionary<string, string> EntityToPrivilegeSuffix = new(StringComparer.OrdinalIgnoreCase)
        {
            ["activitypointer"] = "Activity",
            ["email"] = "Activity",
            ["task"] = "Activity",
            ["phonecall"] = "Activity",
            ["appointment"] = "Activity",
            ["letter"] = "Activity",
            ["fax"] = "Activity",
            ["systemuser"] = "User",
            ["annotation"] = "Note",
            ["savedquery"] = "Query",
            ["template"] = "EmailTemplate",
            ["kbarticle"] = "Article",
            ["kbarticletemplate"] = "ArticleTemplate",
            ["uom"] = "Unit",
            ["uomschedule"] = "UnitGroup"
        };

        internal static string GetPrivilegeEntityName(string entityLogical) =>
            !string.IsNullOrEmpty(entityLogical) && EntityToPrivilegeSuffix.TryGetValue(entityLogical, out var suffix)
                ? suffix
                : entityLogical;

        private (string Message, string Hint)? ApplyPrivilegeChange(
            Dictionary<string, PrivilegeInfo> current,
            string entityLogical,
            string right,
            string depthInput,
            bool isRemove,
            List<string> added,
            List<string> updatedList,
            List<string> removed,
            bool skipMissingPrivilege = false)
        {
            var privilegeEntity = GetPrivilegeEntityName(entityLogical);
            var key = $"{privilegeEntity}|{right}";
            var privilegeName = $"prv{right}{privilegeEntity}";

            if (isRemove)
            {
                if (current.TryGetValue(key, out _) && current.Remove(key))
                {
                    removed.Add($"{entityLogical}:{right}");
                    return null;
                }
                var resolvedRemove = FindPrivilege(privilegeName, entityLogical, right);
                if (resolvedRemove.HasValue)
                {
                    var matchKey = current.FirstOrDefault(kv => kv.Value.PrivilegeId == resolvedRemove.Value.Id).Key;
                    if (matchKey != null && current.Remove(matchKey))
                        removed.Add($"{entityLogical}:{right}");
                }
                return null;
            }

            var depth = NormalizeDepth(depthInput);
            if (current.TryGetValue(key, out var existingPriv))
            {
                if (!string.Equals(existingPriv.Depth, depth, StringComparison.Ordinal))
                {
                    existingPriv.Depth = depth;
                    existingPriv.DepthMask = -1;
                    updatedList.Add($"{entityLogical}:{right}={depth}");
                }
                return null;
            }

            var resolved = FindPrivilege(privilegeName, entityLogical, right);
            if (resolved == null)
                return skipMissingPrivilege ? null : ($"No privilege found for right '{right}' on entity '{entityLogical}'.",
                    "Check the right value and entity name. Use action='detail' with entity_name to see privileges the role already has.");

            var existingById = current.Values.FirstOrDefault(p => p.PrivilegeId == resolved.Value.Id);
            if (existingById != null)
            {
                if (!string.Equals(existingById.Depth, depth, StringComparison.Ordinal))
                {
                    existingById.Depth = depth;
                    existingById.DepthMask = -1;
                    updatedList.Add($"{entityLogical}:{right}={depth}");
                }
                return null;
            }

            current[key] = new PrivilegeInfo
            {
                FullName = resolved.Value.Name,
                Right = right,
                EntityName = privilegeEntity,
                Depth = depth,
                DepthMask = -1,
                PrivilegeId = resolved.Value.Id
            };
            added.Add($"{entityLogical}:{right}={depth}");
            return null;
        }

        private static (string Message, string Hint)? ValidateRight(string right)
        {
            if (string.IsNullOrWhiteSpace(right) || !StandardRights.Contains(right.Trim(), StringComparer.OrdinalIgnoreCase))
                return ($"Invalid privilege right '{right}'.",
                    $"Valid values: {string.Join(", ", StandardRights)}, or '*' for all rights on the entity.");
            return null;
        }

        private static (string Message, string Hint)? ValidateDepth(string depth)
        {
            var valid = new[] { "User", "BusinessUnit", "BU", "Parent:ChildBU", "Organization", "Org", "None" };
            if (string.IsNullOrWhiteSpace(depth) || !valid.Contains(depth.Trim(), StringComparer.OrdinalIgnoreCase))
                return ($"Invalid privilege depth '{depth}'.",
                    "Valid values: User, BusinessUnit, Parent:ChildBU, Organization, None (remove).");
            return null;
        }

        internal static string NormalizeDepth(string depth) => depth.Trim().ToLowerInvariant() switch
        {
            "user" => "User",
            "businessunit" or "bu" => "BusinessUnit",
            "parent:childbu" => "Parent:ChildBU",
            "organization" or "org" => "Organization",
            "none" => "None",
            var d => char.ToUpperInvariant(d[0]) + d.Substring(1)
        };

        private static int MaskToDepthValue(int depthMask) => depthMask switch
        {
            1 => 0,
            2 => 1,
            4 => 2,
            8 => 3,
            _ => 0
        };

        private Guid? FindPrivilegeId(string privilegeName) =>
            FindPrivilege(privilegeName, null, null)?.Id;

        private (Guid Id, string Name)? FindPrivilege(string privilegeName, string entityLogical, string right)
        {
            if (_orgService == null)
                return null;
            var query = new QueryExpression("privilege")
            {
                ColumnSet = new ColumnSet("privilegeid", "name"),
                TopCount = 2
            };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, privilegeName);
            var result = _orgService.RetrieveMultiple(query);
            if (result.Entities.Count == 1)
            {
                var e = result.Entities[0];
                return (e.GetAttributeValue<Guid>("privilegeid"), e.GetAttributeValue<string>("name") ?? privilegeName);
            }

            if (!string.IsNullOrWhiteSpace(entityLogical) && !string.IsNullOrWhiteSpace(right))
            {
                var accessRightMask = RightToAccessRightMask(right);
                if (accessRightMask > 0)
                {
                    try
                    {
                        var otcQuery = new QueryExpression("privilege")
                        {
                            ColumnSet = new ColumnSet("privilegeid", "name"),
                            TopCount = 2
                        };
                        otcQuery.Criteria.AddCondition("accessright", ConditionOperator.Equal, accessRightMask);
                        var link = otcQuery.AddLink("privilegeobjecttypecodes", "privilegeid", "privilegeid");
                        link.LinkCriteria.AddCondition("objecttypecode", ConditionOperator.Equal, entityLogical);
                        var otcResult = _orgService.RetrieveMultiple(otcQuery);
                        if (otcResult.Entities.Count == 1)
                        {
                            var e = otcResult.Entities[0];
                            var id = e.GetAttributeValue<Guid>("privilegeid");
                            if (id == Guid.Empty) id = e.Id;
                            return (id, e.GetAttributeValue<string>("name") ?? privilegeName);
                        }
                    }
                    catch
                    {
                        // Ignore if privilegeobjecttypecodes link query is unsupported in a mock/test double.
                    }
                }
            }

            return null;
        }

        private HashSet<Guid> GetPrivilegeIdsForEntity(string entityLogical)
        {
            var ids = new HashSet<Guid>();
            if (string.IsNullOrWhiteSpace(entityLogical))
                return ids;
            try
            {
                var query = new QueryExpression("privilegeobjecttypecodes")
                {
                    ColumnSet = new ColumnSet("privilegeid")
                };
                query.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, entityLogical);
                var rows = _orgService.RetrieveMultiple(query)?.Entities;
                if (rows != null)
                {
                    foreach (var row in rows)
                    {
                        var privRef = row.GetAttributeValue<EntityReference>("privilegeid");
                        var id = privRef?.Id ?? row.GetAttributeValue<Guid>("privilegeid");
                        if (id != Guid.Empty)
                            ids.Add(id);
                    }
                }
            }
            catch
            {
                // Fall back to static entity-to-privilege suffix mapping.
            }
            return ids;
        }

        private static int RightToAccessRightMask(string right) => right.Trim().ToLowerInvariant() switch
        {
            "read" => (int)AccessRights.ReadAccess,
            "write" => (int)AccessRights.WriteAccess,
            "append" => (int)AccessRights.AppendAccess,
            "appendto" => (int)AccessRights.AppendToAccess,
            "create" => (int)AccessRights.CreateAccess,
            "delete" => (int)AccessRights.DeleteAccess,
            "share" => (int)AccessRights.ShareAccess,
            "assign" => (int)AccessRights.AssignAccess,
            _ => 0
        };

        private sealed class PrivilegeChangeInput
        {
            public string Entity { get; set; }
            public string Right { get; set; }
            public string Depth { get; set; }
        }

        private CallToolResult HandleDelete(string roleId) =>
            HandleDeleteAsync(roleId, CancellationToken.None).GetAwaiter().GetResult();

        private async Task<CallToolResult> HandleDeleteAsync(string roleId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(roleId))
                return Error("role_id is required for 'delete' action.",
                    "Pass the roleid GUID of the role to delete. Use action='list' to find valid role IDs.");
            cancellationToken.ThrowIfCancellationRequested();
            var (existingRole, resolveError) = ResolveRoleForMutation(roleId, "delete");
            if (resolveError != null)
                return resolveError;
            var id = existingRole.Id;

            var roleName = existingRole.GetAttributeValue<string>("name") ?? "";
            var isManaged = existingRole.GetAttributeValue<bool?>("ismanaged");
            if (isManaged == true)
                return Error($"Role '{roleName}' is managed and cannot be deleted.",
                    "Use action='copy' to clone its privileges into a new custom role, then adjust user assignments.");

            var parentRoleRef = existingRole.GetAttributeValue<EntityReference>("parentroleid");
            if (parentRoleRef != null && parentRoleRef.Id != Guid.Empty)
                return Error($"Role '{roleName}' ({id:D}) is an inherited child business unit role and cannot be deleted directly.",
                    $"Delete the root business unit role ({parentRoleRef.Id:D}) instead.");

            cancellationToken.ThrowIfCancellationRequested();
            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(_orgService, RoleComponentType, id);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError(
                    $"Security role '{roleName}' ({id:D})",
                    depCheck,
                    extraGuidance: "Remove references from model-driven apps, forms, or other components first.");

            if (_options.DryRun)
                return DryRun($"Would DELETE role '{roleName}' ({id}). A backup would be saved first; restore attempts to reuse the original role ID (falling back to a new ID if needed).", new ManageRoleResult
                {
                    Action = "delete",
                    RoleId = id.ToString(),
                    RoleName = roleName,
                    Status = "not_executed"
                });

            // Backup runs only when actually mutating (after DryRun & Elicitation checks above)
            var deleteBuRef = existingRole.GetAttributeValue<EntityReference>("businessunitid");
            var (assignedUsers, assignedTeams) = GetRoleAssignmentsForBackup(id);
            var envName = string.IsNullOrWhiteSpace(_envFolder) ? "default" : _envFolder;
            var hasAssignments = assignedUsers.Count + assignedTeams.Count > 0;
            var assignLine = hasAssignments
                ? $"\n• Assigned to {assignedUsers.Count} user(s) and {assignedTeams.Count} team(s) (assignments must be restored manually)."
                : "";
            var confirmMessage =
                $"Delete security role \"{roleName}\" in {envName}?{assignLine}\n" +
                "Backup saved automatically.";

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.BypassElicitation,
                confirmMessage,
                "confirmDeleteRole",
                "Yes, delete security role",
                $"Deleting security role '{roleName}' ({id:D})",
                cancelledResult: new ManageRoleResult { Action = "delete", RoleId = id.ToString(), RoleName = roleName, Status = "not_confirmed" },
                cancellationToken: cancellationToken,
                requiredTextField: hasAssignments && !string.IsNullOrWhiteSpace(roleName) ? "confirmRoleName" : null,
                requiredTextTitle: hasAssignments && !string.IsNullOrWhiteSpace(roleName) ? $"Type '{roleName}' to confirm" : null,
                expectedTextValue: hasAssignments && !string.IsNullOrWhiteSpace(roleName) ? roleName : null).ConfigureAwait(false);
            if (blocked != null) return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            var backupPath = RoleBackupHelper.SaveBackup(id, roleName, deleteBuRef?.Id ?? Guid.Empty,
                GetRolePrivileges(id).Select(ToBackupPrivilege).ToList(), _workspaceFolder, _envFolder, "delete",
                assignedUsers, assignedTeams,
                environmentHost: McpUndoPipeline.ResolveHost(_orgService, _environmentHost));

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 30, $"Deleting security role '{roleName}'...", cancellationToken).ConfigureAwait(false);
            using (reporter.StartHeartbeat($"Deleting security role '{roleName}'", 55, 100))
            {
                DataverseMutationExecutor.Delete(_context, _orgService, "role", id);
            }
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted security role '{roleName}'.", cancellationToken).ConfigureAwait(false);

            return Success($"Deleted role '{roleName}' ({id}). Backup saved.", new ManageRoleResult
            {
                Action = "deleted",
                RoleId = id.ToString(),
                RoleName = roleName,
                Status = "deleted",
                BackupPath = backupPath
            });
        }

        private CallToolResult HandleCopy(string roleId, string roleName, string solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(roleId))
                return Error("role_id is required for 'copy' action.",
                    "Pass the roleid GUID of the role to copy. Use action='list' to find valid role IDs.");
            if (string.IsNullOrWhiteSpace(roleName))
                return Error("role_name is required for 'copy' action (name for the new role).",
                    "Pass role_name — the display name for the cloned role.");
            var (sourceRole, resolveError) = ResolveRoleForMutation(roleId, "copy");
            if (resolveError != null)
                return resolveError;
            var sourceId = sourceRole.Id;

            var sourceRoleName = sourceRole.GetAttributeValue<string>("name") ?? "";
            var buRef = sourceRole.GetAttributeValue<EntityReference>("businessunitid");
            var buId = buRef?.Id ?? Guid.Empty;

            var privileges = GetRolePrivileges(sourceId);

            if (_options.DryRun)
                return PreviewSolutionMutation($"Would COPY role '{sourceRoleName}' ({sourceId}) → new role '{roleName}' with {privileges.Count} privileges.", new ManageRoleResult
                {
                    Action = "copy",
                    SourceRoleId = sourceId.ToString(),
                    RoleName = roleName,
                    BusinessUnitId = buId.ToString(),
                    PrivilegesCopied = privileges.Count,
                    Status = "not_executed",
                    CreateMode = "metadata"
                }, solutionUniqueName);

            var newRoleEntity = new Entity("role")
            {
                ["name"] = roleName,
                ["businessunitid"] = new EntityReference("businessunit", buId)
            };
            var newRoleId = DataverseMutationExecutor.Create(_context, _orgService, newRoleEntity);

            if (privileges.Count > 0)
            {
                var privilegeInfos = new RolePrivilege[privileges.Count];
                for (var i = 0; i < privileges.Count; i++)
                {
                    var depthMask = ReverseDepthMask(privileges[i].Depth);
                    privilegeInfos[i] = new RolePrivilege
                    {
                        PrivilegeId = privileges[i].PrivilegeId,
                        Depth = (PrivilegeDepth)depthMask
                    };
                }

                var addPrivRequest = new AddPrivilegesRoleRequest
                {
                    RoleId = newRoleId,
                    Privileges = privilegeInfos
                };
                DataverseMutationExecutor.Execute(_context, _orgService, addPrivRequest);
            }

            return CompleteSolutionMutation($"Copied role '{sourceRoleName}' ({sourceId}) → '{roleName}' ({newRoleId}) with {privileges.Count} privileges.", new ManageRoleResult
            {
                Action = "copied",
                RoleId = newRoleId.ToString(),
                RoleName = roleName,
                SourceRoleId = sourceId.ToString(),
                PrivilegesCopied = privileges.Count,
                Status = "copied"
            }, newRoleId, solutionUniqueName);
        }

        private CallToolResult PreviewSolutionMutation(string summary, ManageRoleResult result, string solutionUniqueName)
        {
            if (solutionUniqueName != null)
                summary += $" Would add role to solution '{solutionUniqueName}'.";

            return DryRun(summary, result);
        }

        private CallToolResult CompleteSolutionMutation(string summary, ManageRoleResult result, Guid roleId, string solutionUniqueName)
        {
            if (solutionUniqueName != null)
            {
                var association = SolutionComponentCreateHelper.AddExistingComponent(
                    _context, _orgService, roleId, RoleComponentType, solutionUniqueName, addRequiredComponents: false);
                result.IsAddToSolution = association.IsAddToSolution;
                result.AddToSolutionMethod = association.AddToSolutionMethod;
                summary += association.IsAddToSolution
                    ? $" Added role to solution '{solutionUniqueName}'."
                    : $" Failed to add role to solution '{solutionUniqueName}': {association.AddToSolutionWarning}";
            }

            return Success(summary, result);
        }

        private CallToolResult HandleUndo(string backupPath, string solutionUniqueName = null)
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgService, _environmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPath,
                _workspaceFolder,
                expectedResource: "role",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".role.json");
            if (loadError != null)
                return loadError;

            var path = loaded.ResolvedPath;
            RoleBackupSnapshot snapshot;
            try
            {
                snapshot = RoleBackupHelper.DeserializeSnapshot(loaded.Envelope.Data);
            }
            catch (System.Text.Json.JsonException ex)
            {
                return Error($"Backup file is not valid JSON: '{path}'. {ex.Message}",
                    "The backup file may be corrupted — fix the JSON or use an earlier backup.");
            }
            if (snapshot == null || !Guid.TryParse(snapshot.RoleId, out var backupRoleId))
                return Error($"Backup file has no valid roleId: '{path}'.",
                    "The backup file may be corrupted — fix the JSON or use an earlier backup.");

            var snapshotPrivileges = snapshot.Privileges ?? new List<RoleBackupPrivilege>();
            var existingRole = RetrieveRole(backupRoleId);

            if (existingRole != null)
            {
                var isCustomizable = existingRole.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value ?? true;
                if (!isCustomizable)
                    return Error($"Role '{existingRole.GetAttributeValue<string>("name")}' is not customizable and cannot be undone.",
                        "Use action='copy' to clone its privileges into a new custom role, then update the copy.");

                var currentName = existingRole.GetAttributeValue<string>("name") ?? "";
                var restoreName = string.IsNullOrWhiteSpace(snapshot.RoleName) ? currentName : snapshot.RoleName;
                var renamePart = string.Equals(currentName, restoreName, StringComparison.Ordinal) ? "" : $", rename '{currentName}' → '{restoreName}'";

                if (_options.DryRun)
                    return DryRun($"Would UNDO role '{restoreName}' ({backupRoleId}) from backup — {snapshotPrivileges.Count} privileges{renamePart}.", new ManageRoleResult
                    {
                        Action = "undo",
                        RoleId = backupRoleId.ToString(),
                        RoleName = restoreName,
                        Status = "not_executed"
                    });

                var currentBuRef = existingRole.GetAttributeValue<EntityReference>("businessunitid");
                var preUndoBackupPath = RoleBackupHelper.SaveBackup(backupRoleId, currentName, currentBuRef?.Id ?? Guid.Empty,
                    GetRolePrivileges(backupRoleId).Select(ToBackupPrivilege).ToList(), _workspaceFolder, _envFolder, "pre_undo",
                    environmentHost: currentHost);

                if (!string.Equals(currentName, restoreName, StringComparison.Ordinal))
                {
                    var renameEntity = new Entity("role", backupRoleId)
                    {
                        ["name"] = restoreName
                    };
                    DataverseMutationExecutor.Update(_context, _orgService, renameEntity);
                }

                var finalPrivileges = new RolePrivilege[snapshotPrivileges.Count];
                for (var i = 0; i < snapshotPrivileges.Count; i++)
                {
                    finalPrivileges[i] = new RolePrivilege
                    {
                        PrivilegeId = Guid.Parse(snapshotPrivileges[i].PrivilegeId),
                        Depth = (PrivilegeDepth)ReverseDepthMask(snapshotPrivileges[i].Depth)
                    };
                }
                DataverseMutationExecutor.Execute(_context, _orgService, new ReplacePrivilegesRoleRequest
                {
                    RoleId = backupRoleId,
                    Privileges = finalPrivileges
                });

                var updateResult = new ManageRoleResult
                {
                    Action = "undo",
                    RoleId = backupRoleId.ToString(),
                    RoleName = restoreName,
                    Status = "undone",
                    PrivilegesCopied = snapshotPrivileges.Count,
                    BackupPath = preUndoBackupPath
                };
                var updateSummary = $"Undid role '{restoreName}' ({backupRoleId}) from backup — {snapshotPrivileges.Count} privileges{renamePart}. Pre-undo backup saved.";
                return CompleteSolutionMutation(updateSummary, updateResult, backupRoleId, solutionUniqueName);
            }

            if (_options.DryRun)
                return DryRun($"Would UNDO (re-create) role '{snapshot.RoleName}' from backup — original role ({backupRoleId}) no longer exists; will attempt to reuse original role ID ({backupRoleId}) or fall back to a new role ID. {snapshotPrivileges.Count} privileges.", new ManageRoleResult
                {
                    Action = "undo",
                    RoleName = snapshot.RoleName,
                    Status = "not_executed"
                });

            var buId = Guid.TryParse(snapshot.BusinessUnitId, out var parsedBuId) ? parsedBuId : Guid.Empty;
            var newRoleEntity = new Entity("role")
            {
                ["name"] = snapshot.RoleName
            };
            if (buId != Guid.Empty)
                newRoleEntity["businessunitid"] = new EntityReference("businessunit", buId);
            var newRoleId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(_context, _orgService, newRoleEntity, backupRoleId,
                out var reusedOriginalGuid, out var fallbackWarning);

            if (snapshotPrivileges.Count > 0)
            {
                var addPrivileges = new RolePrivilege[snapshotPrivileges.Count];
                for (var i = 0; i < snapshotPrivileges.Count; i++)
                {
                    addPrivileges[i] = new RolePrivilege
                    {
                        PrivilegeId = Guid.Parse(snapshotPrivileges[i].PrivilegeId),
                        Depth = (PrivilegeDepth)ReverseDepthMask(snapshotPrivileges[i].Depth)
                    };
                }
                DataverseMutationExecutor.Execute(_context, _orgService, new AddPrivilegesRoleRequest
                {
                    RoleId = newRoleId,
                    Privileges = addPrivileges
                });
            }

            var assignmentNote = (snapshot.AssignedUsers?.Count > 0 || snapshot.AssignedTeams?.Count > 0)
                ? $" Backup recorded {snapshot.AssignedUsers?.Count ?? 0} user(s) and {snapshot.AssignedTeams?.Count ?? 0} team(s) for reference only — re-assign them manually via action='assign'."
                : " Re-assign users/teams manually via action='assign' if needed.";

            var message = reusedOriginalGuid
                ? $"Undid delete for role '{snapshot.RoleName}' ({newRoleId}) from backup — original role ID preserved. {snapshotPrivileges.Count} privileges recreated.{assignmentNote}"
                : $"Undid delete for role '{snapshot.RoleName}' as NEW role ({newRoleId}) from backup — original ({backupRoleId}) was deleted ({fallbackWarning}). {snapshotPrivileges.Count} privileges recreated.{assignmentNote}";

            var recreateResult = new ManageRoleResult
            {
                Action = "undo",
                RoleId = newRoleId.ToString(),
                RoleName = snapshot.RoleName,
                SourceRoleId = backupRoleId.ToString(),
                Status = "undone",
                PrivilegesCopied = snapshotPrivileges.Count
            };
            return CompleteSolutionMutation(message, recreateResult, newRoleId, solutionUniqueName);
        }

        private (List<RoleBackupPrincipal> Users, List<RoleBackupPrincipal> Teams) GetRoleAssignmentsForBackup(Guid roleId)
        {
            var users = new List<RoleBackupPrincipal>();
            var teams = new List<RoleBackupPrincipal>();
            try
            {
                var userFetch = $@"<fetch>
                    <entity name='systemuser'>
                        <attribute name='systemuserid'/>
                        <attribute name='fullname'/>
                        <link-entity name='systemuserroles' from='systemuserid' to='systemuserid'>
                            <filter><condition attribute='roleid' operator='eq' value='{roleId}'/></filter>
                        </link-entity>
                    </entity>
                </fetch>";
                foreach (var u in _orgService.RetrieveMultiple(new FetchExpression(userFetch)).Entities)
                {
                    var uid = u.Id != Guid.Empty ? u.Id : u.GetAttributeValue<Guid>("systemuserid");
                    if (uid != Guid.Empty)
                        users.Add(new RoleBackupPrincipal { Id = uid.ToString(), Name = u.GetAttributeValue<string>("fullname") });
                }

                var teamFetch = $@"<fetch>
                    <entity name='team'>
                        <attribute name='teamid'/>
                        <attribute name='name'/>
                        <link-entity name='teamroles' from='teamid' to='teamid'>
                            <filter><condition attribute='roleid' operator='eq' value='{roleId}'/></filter>
                        </link-entity>
                    </entity>
                </fetch>";
                foreach (var t in _orgService.RetrieveMultiple(new FetchExpression(teamFetch)).Entities)
                {
                    var tid = t.Id != Guid.Empty ? t.Id : t.GetAttributeValue<Guid>("teamid");
                    if (tid != Guid.Empty)
                        teams.Add(new RoleBackupPrincipal { Id = tid.ToString(), Name = t.GetAttributeValue<string>("name") });
                }
            }
            catch
            {
                // Best-effort assignment capture must not block role deletion backup.
            }
            return (users, teams);
        }

        private static RoleBackupPrivilege ToBackupPrivilege(PrivilegeInfo p) => new RoleBackupPrivilege
        {
            PrivilegeId = p.PrivilegeId.ToString(),
            Name = p.FullName,
            Depth = p.Depth
        };

        private CallToolResult RequireSystemAdministrator(string action)
        {
            if (RoleGateHelper.IsSystemAdministrator(_orgService))
                return null;

            var haveRoles = RoleGateHelper.GetCurrentRoleNames(_orgService);
            var haveList = haveRoles.Count > 0
                ? string.Join(", ", haveRoles)
                : "(no roles assigned)";
            const string requiredRoleName = DynamicsCrm.DevKit.Shared.Const.SystemAdministratorRoleName;
            return Error(
                $"Action '{action}' requires the '{requiredRoleName}' role. The calling user does not have it.",
                $"Security role mutations change org-wide access. Ask a System Administrator to assign the '{requiredRoleName}' role to your user, then retry. Current roles on the calling user: {haveList}.");
        }

        private (Entity Role, CallToolResult ErrorResult) ResolveRoleForMutation(string roleReference, string actionName)
        {
            roleReference = roleReference?.Trim() ?? "";
            if (Guid.TryParse(roleReference, out var parsedId))
            {
                var byId = RetrieveRole(parsedId);
                if (byId == null)
                    return (null, Error($"No security role found with ID '{roleReference}'.",
                        "Use action='list' to find valid role IDs."));
                return (byId, null);
            }

            if (_orgService == null)
                return (null, Error($"'{roleReference}' is not a valid GUID.",
                    "Pass a valid role GUID or exact root role name. Use action='list' to find valid roles."));

            var nameMatches = FindRootRolesByNameContains(roleReference);
            var exactMatches = nameMatches
                .Where(r => string.Equals(r.GetAttributeValue<string>("name"), roleReference, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (exactMatches.Count == 1)
                return (exactMatches[0], null);
            if (exactMatches.Count > 1)
            {
                var ids = string.Join(", ", exactMatches.Select(r => $"{r.GetAttributeValue<string>("name")} ({r.Id:D})"));
                return (null, Error($"Multiple root roles match '{roleReference}' for '{actionName}': {ids}.",
                    "Pass the exact role GUID to disambiguate."));
            }
            if (nameMatches.Count == 1)
                return (nameMatches[0], null);
            if (nameMatches.Count > 1)
            {
                var ids = string.Join(", ", nameMatches.Take(10).Select(r => $"{r.GetAttributeValue<string>("name")} ({r.Id:D})"));
                return (null, Error($"Multiple roles match '{roleReference}' for '{actionName}': {ids}.",
                    "Pass the exact role name or role GUID."));
            }

            return (null, Error($"No security role found matching '{roleReference}'.",
                "Pass a valid role GUID or exact root role name. Use action='list' to find valid roles."));
        }

        private (Entity Role, string Error, List<RoleEntry> AmbiguousRoles) ResolveRoleForDetail(string roleReference)
        {
            if (string.IsNullOrWhiteSpace(roleReference))
                return (null, "role_id or role_name is required for 'detail' action.", null);

            roleReference = roleReference.Trim();

            var nameMatches = FindRootRolesByNameContains(roleReference);
            if (nameMatches.Count == 1)
                return (nameMatches[0], null, null);

            if (nameMatches.Count > 1)
            {
                var exactMatches = nameMatches
                    .Where(r => string.Equals(r.GetAttributeValue<string>("name"), roleReference, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (exactMatches.Count == 1)
                    return (exactMatches[0], null, null);

                return (null, $"{nameMatches.Count} roles match '{roleReference}'.", nameMatches.Select(MapRoleEntry).ToList());
            }

            if (!Guid.TryParse(roleReference, out var id))
                return (null, $"'{roleReference}' is not a valid GUID.", null);

            var role = RetrieveRole(id);
            if (role == null)
                return (null, $"No security role found with ID '{roleReference}'.", null);

            return (role, null, null);
        }

        private DataCollection<Entity> FindRootRolesByNameContains(string roleName)
        {
            var escapedName = roleName.Replace("[", "[[]").Replace("%", "[%]");
            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet(
                    "roleid", "name", "businessunitid", "parentroleid", "ismanaged",
                    "iscustomizable", "createdon"),
                TopCount = 50
            };
            query.Criteria.AddCondition("parentroleid", ConditionOperator.Null);
            query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{escapedName}%");
            query.AddOrder("name", OrderType.Ascending);

            return _orgService.RetrieveMultiple(query).Entities;
        }

        private Entity RetrieveRole(Guid roleId)
        {
            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet(
                    "roleid", "name", "businessunitid", "parentroleid", "ismanaged",
                    "iscustomizable", "createdon")
            };
            query.Criteria.AddCondition("roleid", ConditionOperator.Equal, roleId);
            var result = _orgService.RetrieveMultiple(query);
            return result.Entities.Count > 0 ? result.Entities[0] : null;
        }

        private (Entity User, string Error, List<Entity> MultipleUsers) GetUser(string userId)
        {
            var userQuery = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("systemuserid", "fullname", "internalemailaddress", "isdisabled", "businessunitid")
            };

            if (Guid.TryParse(userId, out var userGuid))
                userQuery.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, userGuid);
            else
                userQuery.Criteria.AddCondition("internalemailaddress", ConditionOperator.Equal, userId);

            var userResult = _orgService.RetrieveMultiple(userQuery);
            if (userResult.Entities.Count == 0)
                return (null, $"No user found with '{userId}'.", null);

            if (userResult.Entities.Count > 1)
                return (null, $"{userResult.Entities.Count} users match '{userId}'.", userResult.Entities.ToList());

            return (userResult.Entities[0], null, null);
        }

        private static object BuildMultipleUsersDetails(string action, List<Entity> users) => new
        {
            action,
            totalCount = users.Count,
            users = users.Select(u => new
            {
                systemUserId = u.GetAttributeValue<Guid>("systemuserid"),
                fullName = u.GetAttributeValue<string>("fullname") ?? "",
                email = u.GetAttributeValue<string>("internalemailaddress") ?? "",
                status = u.GetAttributeValue<bool>("isdisabled") ? "Disabled" : "Active",
                businessUnit = u.GetAttributeValue<EntityReference>("businessunitid")?.Name ?? ""
            }).ToList()
        };

        private (Entity Team, string Error, List<Entity> MultipleTeams) ResolveTeam(string teamId)
        {
            var query = new QueryExpression("team")
            {
                ColumnSet = new ColumnSet("teamid", "name", "teamtype", "businessunitid")
            };

            if (Guid.TryParse(teamId, out var teamGuid))
                query.Criteria.AddCondition("teamid", ConditionOperator.Equal, teamGuid);
            else
                query.Criteria.AddCondition("name", ConditionOperator.Equal, teamId);

            var result = _orgService.RetrieveMultiple(query);
            if (result.Entities.Count == 0)
                return (null, $"No team found with '{teamId}'.", null);

            if (result.Entities.Count > 1)
                return (null, $"{result.Entities.Count} teams match '{teamId}'.", result.Entities.ToList());

            return (result.Entities[0], null, null);
        }

        private static object BuildMultipleTeamsDetails(string action, List<Entity> teams) => new
        {
            action,
            totalCount = teams.Count,
            teams = teams.Select(t => new
            {
                teamId = t.GetAttributeValue<Guid>("teamid"),
                name = t.GetAttributeValue<string>("name") ?? "",
                teamType = MapTeamType(t.GetAttributeValue<OptionSetValue>("teamtype")?.Value),
                businessUnit = t.GetAttributeValue<EntityReference>("businessunitid")?.Name ?? ""
            }).ToList()
        };

        private static string MapTeamType(int? teamType) => teamType switch
        {
            0 => "Owner",
            1 => "Access",
            2 => "Group",
            _ => null
        };

        private List<TeamRoleEntry> GetTeamRolesForUser(Guid userId)
        {
            var teamsFetchXml = $@"
<fetch>
  <entity name='team'>
    <attribute name='teamid' />
    <attribute name='name' />
    <attribute name='teamtype' />
    <link-entity name='teammembership' from='teamid' to='teamid' alias='m'>
      <filter>
        <condition attribute='systemuserid' operator='eq' value='{userId}' />
      </filter>
    </link-entity>
    <order attribute='name' />
  </entity>
</fetch>";

            var teams = _orgService.RetrieveMultiple(new FetchExpression(teamsFetchXml)).Entities;
            if (teams.Count == 0)
                return [];

            var entries = new List<TeamRoleEntry>();

            foreach (var team in teams)
            {
                var teamId = team.GetAttributeValue<Guid>("teamid");
                var teamRolesFetchXml = $@"
<fetch>
  <entity name='teamroles'>
    <attribute name='roleid' />
    <link-entity name='role' from='roleid' to='roleid' alias='r'>
      <attribute name='name' />
    </link-entity>
    <filter>
      <condition attribute='teamid' operator='eq' value='{teamId}' />
    </filter>
  </entity>
</fetch>";

                var teamRoles = _orgService.RetrieveMultiple(new FetchExpression(teamRolesFetchXml)).Entities;
                foreach (var teamRole in teamRoles)
                {
                    entries.Add(new TeamRoleEntry
                    {
                        TeamId = teamId.ToString(),
                        TeamName = team.GetAttributeValue<string>("name") ?? "",
                        TeamType = MapTeamType(team.GetAttributeValue<OptionSetValue>("teamtype")?.Value),
                        RoleId = teamRole.GetAttributeValue<Guid>("roleid").ToString(),
                        RoleName = GetAliasedValue<string>(teamRole, "r.name") ?? ""
                    });
                }
            }

            return entries;
        }

        private List<PrivilegeInfo> GetRolePrivileges(Guid roleId)
        {
            var privileges = new List<PrivilegeInfo>();
            var page = 1;
            string pagingCookie = null;

            while (true)
            {
                var fetchXml = pagingCookie == null
                    ? $@"
<fetch count='5000' page='{page}'>
  <entity name='roleprivileges'>
    <attribute name='privilegedepthmask' />
    <link-entity name='privilege' from='privilegeid' to='privilegeid' alias='priv'>
      <attribute name='name' />
      <attribute name='accessright' />
      <attribute name='privilegeid' />
    </link-entity>
    <filter>
      <condition attribute='roleid' operator='eq' value='{roleId}' />
    </filter>
  </entity>
</fetch>"
                    : $@"
<fetch count='5000' page='{page}' paging-cookie='{System.Security.SecurityElement.Escape(pagingCookie)}'>
  <entity name='roleprivileges'>
    <attribute name='privilegedepthmask' />
    <link-entity name='privilege' from='privilegeid' to='privilegeid' alias='priv'>
      <attribute name='name' />
      <attribute name='accessright' />
      <attribute name='privilegeid' />
    </link-entity>
    <filter>
      <condition attribute='roleid' operator='eq' value='{roleId}' />
    </filter>
  </entity>
</fetch>";

                var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));

                foreach (var entity in result.Entities)
                {
                    var privName = GetAliasedValue<string>(entity, "priv.name") ?? "";
                    var depthMask = entity.GetAttributeValue<int>("privilegedepthmask");
                    var privId = GetAliasedValue<Guid>(entity, "priv.privilegeid");

                    if (string.IsNullOrEmpty(privName)) continue;

                    var parsed = ParsePrivilegeName(privName);
                    privileges.Add(new PrivilegeInfo
                    {
                        FullName = privName,
                        Right = parsed.right,
                        EntityName = parsed.entity,
                        Depth = MapDepthMask(depthMask),
                        DepthMask = depthMask,
                        PrivilegeId = privId
                    });
                }

                if (!result.MoreRecords)
                    break;

                pagingCookie = result.PagingCookie;
                page++;
            }

            return privileges;
        }



        private static RoleEntry MapRoleEntry(Entity role) => new()
        {
            RoleId = role.GetAttributeValue<Guid>("roleid").ToString(),
            Name = role.GetAttributeValue<string>("name") ?? "",
            BusinessUnit = role.GetAttributeValue<EntityReference>("businessunitid")?.Name,
            IsManaged = role.GetAttributeValue<bool>("ismanaged"),
            IsCustomizable = role.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value ?? true
        };

        private static Dictionary<string, List<PrivilegeInfo>> GroupPrivilegesByEntity(
            List<PrivilegeInfo> privileges, string entityFilter) =>
            GroupPrivilegesByEntityWithIds(privileges, entityFilter, null);

        private static Dictionary<string, List<PrivilegeInfo>> GroupPrivilegesByEntityWithIds(
            List<PrivilegeInfo> privileges, string entityFilter, HashSet<Guid> matchedPrivilegeIds)
        {
            var query = privileges.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(entityFilter))
            {
                var privEntity = GetPrivilegeEntityName(entityFilter);
                query = query.Where(p =>
                    string.Equals(p.EntityName, entityFilter, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.EntityName, privEntity, StringComparison.OrdinalIgnoreCase) ||
                    (matchedPrivilegeIds != null && matchedPrivilegeIds.Contains(p.PrivilegeId)));
            }

            return query
                .GroupBy(p => p.EntityName)
                .ToDictionary(g => g.Key, g => g.ToList());
        }

        private ResolveResult<EntityMetadata> ResolveEntityFilter(string entityFilter)
        {
            if (string.IsNullOrWhiteSpace(entityFilter))
                return null;

            return DisplayNameFirstResolver.ResolveEntity(_orgService, entityFilter.Trim(), "manage_admin(resource='role')");
        }

        private CallToolResult EntityFilterError(string entityFilter, string action, ResolveResult<EntityMetadata> resolved)
        {
            if (resolved.Status == ResolveStatus.Ambiguous)
            {
                var entityMatches = resolved.Candidates.Select(c => new TableMatchEntry
                {
                    DisplayName = c.DisplayName ?? "",
                    LogicalName = c.LogicalName ?? "",
                    SchemaName = c.SchemaName ?? ""
                }).ToList();
                return Error(
                    $"entity_name '{entityFilter.Trim()}': {resolved.Error.Split("\r\n")[0]}",
                    "Re-call with a more specific entity_name value.",
                    new ManageRoleResult { Action = action, EntityMatches = entityMatches });
            }
            return Error(
                $"entity_name '{entityFilter.Trim()}': {resolved.Error.Split("\r\n")[0]}",
                "Use inspect_metadata(resource='tables') to discover valid entity names.");
        }

        private static (string right, string entity) ParsePrivilegeName(string privilegeName)
        {
            var prefixes = new[]
            {
                "prvCreat", "prvRead", "prvWrite", "prvDelet",
                "prvAppendTo", "prvAppend", "prvAssign", "prvShare"
            };

            var displayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["prvCreat"] = "Create",
                ["prvRead"] = "Read",
                ["prvWrite"] = "Write",
                ["prvDelet"] = "Delete",
                ["prvAppendTo"] = "AppendTo",
                ["prvAppend"] = "Append",
                ["prvAssign"] = "Assign",
                ["prvShare"] = "Share"
            };

            foreach (var prefix in prefixes)
            {
                if (privilegeName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var entity = privilegeName.Substring(prefix.Length);
                    if (prefix == "prvCreat" && entity.StartsWith("e", StringComparison.OrdinalIgnoreCase))
                        entity = entity.Substring(1);
                    if (prefix == "prvDelet" && entity.StartsWith("e", StringComparison.OrdinalIgnoreCase))
                        entity = entity.Substring(1);

                    return (displayNames[prefix], entity.ToLowerInvariant());
                }
            }

            return (privilegeName, "(misc)");
        }

        private static string MapDepthMask(int depthMask) => depthMask switch
        {
            1 => "User",
            2 => "BusinessUnit",
            4 => "Parent:ChildBU",
            8 => "Organization",
            _ => $"Unknown({depthMask})"
        };

        private static int DepthRank(string depth) => depth switch
        {
            "Organization" => 4,
            "Parent:ChildBU" => 3,
            "BusinessUnit" => 2,
            "User" => 1,
            _ => 0
        };

        internal static int ReverseDepthMask(string depth) => depth?.Trim().ToLowerInvariant() switch
        {
            "user" => (int)PrivilegeDepth.Basic,
            "businessunit" or "bu" => (int)PrivilegeDepth.Local,
            "parent:childbu" => (int)PrivilegeDepth.Deep,
            "organization" or "org" => (int)PrivilegeDepth.Global,
            _ => (int)PrivilegeDepth.Basic
        };

        private static T GetAliasedValue<T>(Entity entity, string alias)
        {
            if (entity.Attributes.TryGetValue(alias, out var obj) && obj is AliasedValue av)
                return av.Value is T val ? val : default;
            return default;
        }

        private sealed class PrivilegeInfo
        {
            public string FullName { get; set; }
            public string Right { get; set; }
            public string EntityName { get; set; }
            public string Depth { get; set; }
            public int DepthMask { get; set; }
            public Guid PrivilegeId { get; set; }
        }

    }
}
