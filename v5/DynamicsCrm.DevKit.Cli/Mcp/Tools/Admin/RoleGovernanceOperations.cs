#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class RoleGovernanceOperations
    {
        internal const int IsInheritedTeamOnly = 0;
        internal const int IsInheritedDirectUserAndTeam = 1;

        internal static readonly string[] RoleColumns =
        [
            "roleid", "name", "businessunitid", "parentroleid", "parentrootroleid",
            "isinherited", "ismanaged", "iscustomizable"
        ];

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                var normalizedAction = (action ?? "").Trim().ToLowerInvariant();
                return normalizedAction switch
                {
                    "list_members" => HandleListMembers(conn.OrgService, target, payload, cancellationToken),
                    "list_bu_roles" => HandleListBuRoles(conn.OrgService, target, payload, cancellationToken),
                    "get_misc_privileges" => RoleMiscPrivilegeOperations.HandleGet(conn.OrgService, target, payload, cancellationToken),
                    "set_misc_privileges" => await RoleMiscPrivilegeOperations.HandleSetAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid role governance action '{action}'.",
                        "Valid actions: 'list_members', 'list_bu_roles', 'get_misc_privileges', 'set_misc_privileges'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleListMembers(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var rawScope = payload.GetNullableString("scope")?.Trim().ToLowerInvariant();
            var scope = string.IsNullOrEmpty(rawScope) ? "exact" : rawScope;
            if (scope is not ("exact" or "role_family"))
                return McpToolResults.Error(
                    $"Invalid payload.scope '{rawScope}'.",
                    "Valid values: 'exact' (default) or 'role_family'.");

            var includeDisabled = payload.GetBool("include_disabled", false);
            var page = Math.Max(1, payload.GetInt("page", 1));
            var defaultPageSize = payload.HasKey("page_size")
                ? payload.GetInt("page_size", 50)
                : payload.GetInt("max_records", 50);
            var pageSize = Math.Clamp(defaultPageSize, 1, 250);

            var resolved = ResolveRole(orgService, target, payload, "list_members", scope, allowFamilyRootCollapse: scope == "role_family", cancellationToken);
            if (resolved.Error != null)
                return resolved.Error;

            var targetRole = resolved.Role!;
            var rootRoleId = GetRootRoleId(targetRole);
            var rolesInScope = scope == "role_family"
                ? QueryRoleFamily(orgService, rootRoleId, targetRole, cancellationToken)
                : [targetRole];

            var roleById = new Dictionary<Guid, Entity>();
            foreach (var r in rolesInScope)
            {
                var id = GetRoleId(r);
                if (id != Guid.Empty)
                    roleById[id] = r;
            }
            var scopeRoleIds = roleById.Keys.ToList();

            // 1. Direct user role assignments (systemuserroles)
            var directAssignments = QueryIntersectPairs(orgService, "systemuserroles", "roleid", "systemuserid", scopeRoleIds, cancellationToken);

            // 2. Team role assignments (teamroles)
            var teamAssignments = QueryIntersectPairs(orgService, "teamroles", "roleid", "teamid", scopeRoleIds, cancellationToken);
            var assignedTeamIds = teamAssignments.Select(p => p.PrincipalId).Distinct().ToList();

            // 3. Team records and team memberships
            var teamById = QueryEntitiesByIds(
                orgService, "team", "teamid", assignedTeamIds,
                new ColumnSet("teamid", "name", "teamtype", "businessunitid", "isdefault"),
                cancellationToken);

            var teamMemberPairs = QueryIntersectPairs(orgService, "teammembership", "teamid", "systemuserid", assignedTeamIds, cancellationToken);

            // 4. All distinct users (direct + via team)
            var allUserIds = directAssignments.Select(p => p.PrincipalId)
                .Concat(teamMemberPairs.Select(p => p.PrincipalId))
                .Distinct()
                .ToList();

            var userById = QueryEntitiesByIds(
                orgService, "systemuser", "systemuserid", allUserIds,
                new ColumnSet("systemuserid", "fullname", "internalemailaddress", "domainname", "isdisabled", "businessunitid"),
                cancellationToken);

            // Index team -> roles and team -> users
            var rolesByTeam = teamAssignments
                .GroupBy(p => p.PrincipalId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.SourceId).Distinct().ToList());

            var usersByTeam = teamMemberPairs
                .GroupBy(p => p.SourceId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.PrincipalId).Distinct().ToList());

            // Build team entries
            var allTeams = assignedTeamIds
                .Select(teamId =>
                {
                    teamById.TryGetValue(teamId, out var teamEntity);
                    var teamType = teamEntity?.GetAttributeValue<OptionSetValue>("teamtype")?.Value;
                    var buRef = teamEntity?.GetAttributeValue<EntityReference>("businessunitid");
                    var teamRoleIds = rolesByTeam.TryGetValue(teamId, out var rids) ? rids : [];
                    var memberCount = usersByTeam.TryGetValue(teamId, out var uids) ? uids.Count : 0;

                    var roleRows = teamRoleIds
                        .Where(roleById.ContainsKey)
                        .Select(rid => FormatTeamRoleAssignment(roleById[rid]))
                        .OrderBy(r => r.RoleName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(r => r.BusinessUnitName, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    return new TeamMemberEntry(
                        TeamId: teamId.ToString("D"),
                        Name: teamEntity?.GetAttributeValue<string>("name") ?? "",
                        TeamType: teamType,
                        TeamTypeName: FormatTeamTypeName(teamType),
                        IsDefault: teamEntity?.GetAttributeValue<bool?>("isdefault") ?? false,
                        BusinessUnitId: buRef?.Id.ToString("D"),
                        BusinessUnitName: buRef?.Name,
                        MemberCount: memberCount,
                        Roles: roleRows);
                })
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.TeamId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Index user -> direct roles and user -> (team, role) pairs without merging away sources
            var directRolesByUser = directAssignments
                .GroupBy(p => p.PrincipalId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.SourceId).Distinct().ToList());

            var teamRolesByUser = new Dictionary<Guid, List<(Guid TeamId, Guid RoleId)>>();
            foreach (var (teamId, userId) in teamMemberPairs)
            {
                if (!rolesByTeam.TryGetValue(teamId, out var teamRoleIds))
                    continue;
                if (!teamRolesByUser.TryGetValue(userId, out var list))
                {
                    list = [];
                    teamRolesByUser[userId] = list;
                }
                foreach (var roleId in teamRoleIds)
                    list.Add((teamId, roleId));
            }

            // Build full user entries
            var allUsersUnfiltered = allUserIds
                .Select(userId =>
                {
                    userById.TryGetValue(userId, out var userEntity);
                    var isDisabled = userEntity?.GetAttributeValue<bool?>("isdisabled") ?? false;
                    var buRef = userEntity?.GetAttributeValue<EntityReference>("businessunitid");

                    var directRows = (directRolesByUser.TryGetValue(userId, out var dIds) ? dIds : [])
                        .Where(roleById.ContainsKey)
                        .Select(rid => FormatDirectRoleAssignment(roleById[rid]))
                        .OrderBy(r => r.RoleName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(r => r.BusinessUnitName, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    var teamRows = (teamRolesByUser.TryGetValue(userId, out var tPairs) ? tPairs : [])
                        .Distinct()
                        .Where(pair => roleById.ContainsKey(pair.RoleId))
                        .Select(pair =>
                        {
                            teamById.TryGetValue(pair.TeamId, out var teamEntity);
                            return FormatUserTeamRoleAssignment(pair.TeamId, teamEntity, roleById[pair.RoleId]);
                        })
                        .OrderBy(r => r.TeamName, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(r => r.RoleName, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    var source = (directRows.Count > 0, teamRows.Count > 0) switch
                    {
                        (true, true) => "both",
                        (true, false) => "direct",
                        (false, true) => "team",
                        _ => "none"
                    };

                    return new UserMemberEntry(
                        UserId: userId.ToString("D"),
                        FullName: userEntity?.GetAttributeValue<string>("fullname") ?? "",
                        Email: userEntity?.GetAttributeValue<string>("internalemailaddress") ?? "",
                        DomainName: userEntity?.GetAttributeValue<string>("domainname") ?? "",
                        BusinessUnitId: buRef?.Id.ToString("D"),
                        BusinessUnitName: buRef?.Name,
                        IsDisabled: isDisabled,
                        Status: isDisabled ? "Disabled" : "Active",
                        AssignmentSource: source,
                        DirectRoles: directRows,
                        TeamRoles: teamRows);
                })
                .OrderBy(u => u.FullName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(u => u.UserId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var disabledUsersTotal = allUsersUnfiltered.Count(u => u.IsDisabled);
            var filteredUsers = includeDisabled
                ? allUsersUnfiltered
                : allUsersUnfiltered.Where(u => !u.IsDisabled).ToList();
            var disabledUsersExcluded = includeDisabled ? 0 : disabledUsersTotal;

            var skip = (page - 1) * pageSize;
            var pagedUsers = filteredUsers.Skip(skip).Take(pageSize).ToList();
            var hasMoreUsers = skip + pagedUsers.Count < filteredUsers.Count;
            var pagedTeams = allTeams.Skip(skip).Take(pageSize).ToList();
            var hasMoreTeams = skip + pagedTeams.Count < allTeams.Count;

            var directOnlyCount = filteredUsers.Count(u => u.AssignmentSource == "direct");
            var teamOnlyCount = filteredUsers.Count(u => u.AssignmentSource == "team");
            var bothCount = filteredUsers.Count(u => u.AssignmentSource == "both");

            var roleName = targetRole.GetAttributeValue<string>("name") ?? GetRoleId(targetRole).ToString("D");
            var disabledSuffix = disabledUsersExcluded > 0 ? $" ({disabledUsersExcluded} disabled user(s) excluded; pass include_disabled=true to include)" : "";
            var summary = $"Role '{roleName}' (scope={scope}, {rolesInScope.Count} role(s) in scope): {filteredUsers.Count} user(s) [direct={directOnlyCount}, team={teamOnlyCount}, both={bothCount}] and {allTeams.Count} team(s){disabledSuffix}.";

            return McpToolResults.Success(summary, new
            {
                action = "list_members",
                scope,
                role = FormatRoleSummary(targetRole),
                rolesInScopeCount = rolesInScope.Count,
                rolesInScope = rolesInScope.Select(FormatRoleSummary).ToArray(),
                includeDisabled,
                disabledUsersExcluded,
                counts = new
                {
                    totalUsers = filteredUsers.Count,
                    directOnlyUsers = directOnlyCount,
                    teamOnlyUsers = teamOnlyCount,
                    bothSourceUsers = bothCount,
                    totalTeams = allTeams.Count
                },
                page,
                pageSize,
                hasMoreUsers,
                hasMoreTeams,
                users = pagedUsers.Select(u => new
                {
                    userId = u.UserId,
                    fullName = u.FullName,
                    email = u.Email,
                    domainName = u.DomainName,
                    businessUnitId = u.BusinessUnitId,
                    businessUnitName = u.BusinessUnitName,
                    isDisabled = u.IsDisabled,
                    status = u.Status,
                    assignmentSource = u.AssignmentSource,
                    directRoles = u.DirectRoles.Select(r => new
                    {
                        roleId = r.RoleId,
                        roleName = r.RoleName,
                        businessUnitId = r.BusinessUnitId,
                        businessUnitName = r.BusinessUnitName,
                        parentRootRoleId = r.ParentRootRoleId,
                        isInherited = r.IsInherited,
                        isInheritedLabel = r.IsInheritedLabel
                    }).ToArray(),
                    teamRoles = u.TeamRoles.Select(r => new
                    {
                        teamId = r.TeamId,
                        teamName = r.TeamName,
                        teamType = r.TeamType,
                        teamTypeName = r.TeamTypeName,
                        roleId = r.RoleId,
                        roleName = r.RoleName,
                        businessUnitId = r.BusinessUnitId,
                        businessUnitName = r.BusinessUnitName,
                        parentRootRoleId = r.ParentRootRoleId,
                        isInherited = r.IsInherited,
                        isInheritedLabel = r.IsInheritedLabel,
                        teamPrivilegeInheritanceNote = r.TeamPrivilegeInheritanceNote
                    }).ToArray()
                }).ToArray(),
                teams = pagedTeams.Select(t => new
                {
                    teamId = t.TeamId,
                    name = t.Name,
                    teamType = t.TeamType,
                    teamTypeName = t.TeamTypeName,
                    isDefault = t.IsDefault,
                    businessUnitId = t.BusinessUnitId,
                    businessUnitName = t.BusinessUnitName,
                    memberCount = t.MemberCount,
                    roles = t.Roles.Select(r => new
                    {
                        roleId = r.RoleId,
                        roleName = r.RoleName,
                        businessUnitId = r.BusinessUnitId,
                        businessUnitName = r.BusinessUnitName,
                        parentRootRoleId = r.ParentRootRoleId,
                        isInherited = r.IsInherited,
                        isInheritedLabel = r.IsInheritedLabel,
                        teamPrivilegeInheritanceNote = r.TeamPrivilegeInheritanceNote
                    }).ToArray()
                }).ToArray(),
                isInheritedLegend = new Dictionary<string, string>
                {
                    ["0"] = FormatIsInheritedLabel(IsInheritedTeamOnly),
                    ["1"] = FormatIsInheritedLabel(IsInheritedDirectUserAndTeam)
                }
            });
        }

        private static CallToolResult HandleListBuRoles(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var rawScope = payload.GetNullableString("scope")?.Trim().ToLowerInvariant();
            var scope = string.IsNullOrEmpty(rawScope) ? "role_family" : rawScope;
            if (scope is not ("exact" or "role_family"))
                return McpToolResults.Error(
                    $"Invalid payload.scope '{rawScope}'.",
                    "Valid values: 'role_family' (default) or 'exact'.");

            var resolved = ResolveRole(orgService, target, payload, "list_bu_roles", scope, allowFamilyRootCollapse: scope == "role_family", cancellationToken);
            if (resolved.Error != null)
                return resolved.Error;

            var targetRole = resolved.Role!;
            var requestedRoleId = GetRoleId(targetRole);
            var rootRoleId = GetRootRoleId(targetRole);
            var roles = scope == "role_family"
                ? QueryRoleFamily(orgService, rootRoleId, targetRole, cancellationToken)
                : [targetRole];

            var byId = roles.ToDictionary(GetRoleId);
            var depthMap = ComputeDepths(roles, rootRoleId, byId);

            var flatOrdered = roles
                .OrderBy(r => depthMap.TryGetValue(GetRoleId(r), out var d) ? d : int.MaxValue)
                .ThenBy(r => r.GetAttributeValue<EntityReference>("businessunitid")?.Name ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => GetRoleId(r))
                .ToList();

            var tree = BuildHierarchyTree(flatOrdered, rootRoleId, byId, depthMap);
            var roleName = targetRole.GetAttributeValue<string>("name") ?? requestedRoleId.ToString("D");

            var summary = scope == "exact"
                ? $"Role '{roleName}' ({requestedRoleId:D}, exact scope): 1 BU role entry (rootRoleId={rootRoleId:D})."
                : $"Role family '{roleName}' (rootRoleId={rootRoleId:D}): {flatOrdered.Count} BU role(s) across business unit hierarchy.";

            return McpToolResults.Success(summary, new
            {
                action = "list_bu_roles",
                scope,
                requestedRoleId = requestedRoleId.ToString("D"),
                rootRoleId = rootRoleId.ToString("D"),
                roleName,
                totalCount = flatOrdered.Count,
                roles = flatOrdered.Select(r => FormatRoleHierarchyItem(r, depthMap)).ToArray(),
                tree
            });
        }

        internal static (Entity? Role, CallToolResult? Error) ResolveRole(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            string action,
            string scope,
            bool allowFamilyRootCollapse,
            CancellationToken cancellationToken)
        {
            var rawRoleRef = !string.IsNullOrWhiteSpace(target)
                ? target.Trim()
                : (!string.IsNullOrWhiteSpace(payload.GetNullableString("role_id"))
                    ? payload.GetNullableString("role_id")!.Trim()
                    : (payload.GetNullableString("role_name")?.Trim() ?? ""));

            if (string.IsNullOrWhiteSpace(rawRoleRef))
                return (null, McpToolResults.Error(
                    $"target, payload.role_id, or payload.role_name is required for '{action}'.",
                    "Pass a role GUID or exact role name (with optional payload.business_unit_id to disambiguate across business units)."));

            Guid? buFilter = null;
            var rawBu = payload.GetNullableString("business_unit_id")?.Trim();
            if (!string.IsNullOrEmpty(rawBu))
            {
                if (!Guid.TryParse(rawBu, out var parsedBu) || parsedBu == Guid.Empty)
                    return (null, McpToolResults.Error(
                        $"'{rawBu}' is not a valid GUID for payload.business_unit_id.",
                        "Pass a valid businessunitid GUID or omit payload.business_unit_id."));
                buFilter = parsedBu;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (Guid.TryParse(rawRoleRef, out var roleGuid) && roleGuid != Guid.Empty)
            {
                var byIdQuery = new QueryExpression("role")
                {
                    ColumnSet = new ColumnSet(RoleColumns),
                    TopCount = 1
                };
                byIdQuery.Criteria.AddCondition("roleid", ConditionOperator.Equal, roleGuid);
                var found = orgService.RetrieveMultiple(byIdQuery)?.Entities?.FirstOrDefault();
                if (found == null)
                    return (null, McpToolResults.Error(
                        $"No security role found with ID '{roleGuid:D}'.",
                        "Use manage_admin(resource='role', action='list') to discover valid role IDs."));

                if (buFilter.HasValue)
                {
                    var actualBu = found.GetAttributeValue<EntityReference>("businessunitid")?.Id;
                    if (actualBu.HasValue && actualBu.Value != buFilter.Value)
                        return (null, McpToolResults.Error(
                            $"Security role '{roleGuid:D}' belongs to Business Unit '{actualBu.Value:D}', not '{buFilter.Value:D}'."));
                }
                return (found, null);
            }

            var nameQuery = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet(RoleColumns),
                TopCount = 250
            };
            nameQuery.Criteria.AddCondition("name", ConditionOperator.Equal, rawRoleRef);
            if (buFilter.HasValue)
                nameQuery.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, buFilter.Value);
            nameQuery.AddOrder("businessunitid", OrderType.Ascending);

            var matches = orgService.RetrieveMultiple(nameQuery)?.Entities?.ToList() ?? [];
            if (matches.Count == 0)
            {
                var buHint = buFilter.HasValue ? $" in Business Unit '{buFilter.Value:D}'" : "";
                return (null, McpToolResults.Error(
                    $"No security role found with exact name '{rawRoleRef}'{buHint}.",
                    "Use manage_admin(resource='role', action='list') to discover valid role names and IDs."));
            }

            if (matches.Count == 1)
                return (matches[0], null);

            // Multiple matches exist for this exact role name.
            var distinctFamilies = matches
                .GroupBy(GetRootRoleId)
                .ToList();

            if (distinctFamilies.Count > 1)
            {
                return (null, McpToolResults.Error(
                    $"Ambiguous role name '{rawRoleRef}': found {matches.Count} roles across {distinctFamilies.Count} distinct role branches (different parentrootroleid).",
                    "Pass the exact role GUID (target or payload.role_id) or payload.business_unit_id to select a single role branch.",
                    new
                    {
                        action,
                        status = "ambiguous",
                        scope,
                        distinctFamilyCount = distinctFamilies.Count,
                        candidates = matches.Select(FormatRoleSummary).ToArray()
                    }));
            }

            // All matches belong to the SAME parentrootroleid family (root role + BU child copies).
            if (allowFamilyRootCollapse)
            {
                var rootCandidate = matches.FirstOrDefault(r => r.GetAttributeValue<EntityReference>("parentroleid") == null)
                    ?? matches.FirstOrDefault(r => GetRoleId(r) == GetRootRoleId(r))
                    ?? matches[0];
                return (rootCandidate, null);
            }

            return (null, McpToolResults.Error(
                $"Ambiguous role name '{rawRoleRef}' for scope='{scope}': found {matches.Count} roles across different Business Units.",
                "Pass payload.business_unit_id, the exact role GUID, or scope='role_family' to include the full BU role family.",
                new
                {
                    action,
                    status = "ambiguous",
                    scope,
                    distinctFamilyCount = distinctFamilies.Count,
                    candidates = matches.Select(FormatRoleSummary).ToArray()
                }));
        }

        internal static List<Entity> QueryRoleFamily(
            IOrganizationService orgService,
            Guid rootRoleId,
            Entity fallbackRole,
            CancellationToken cancellationToken)
        {
            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet(RoleColumns),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            var or = new FilterExpression(LogicalOperator.Or);
            or.AddCondition("parentrootroleid", ConditionOperator.Equal, rootRoleId);
            or.AddCondition("roleid", ConditionOperator.Equal, rootRoleId);
            query.Criteria.AddFilter(or);

            var byId = new Dictionary<Guid, Entity>();
            EntityCollection page;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                {
                    foreach (var entity in page.Entities)
                    {
                        var id = GetRoleId(entity);
                        if (id != Guid.Empty)
                            byId[id] = entity;
                    }
                }
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page?.PagingCookie;
            } while (page?.MoreRecords == true);

            var fallbackId = GetRoleId(fallbackRole);
            if (fallbackId != Guid.Empty && !byId.ContainsKey(fallbackId))
                byId[fallbackId] = fallbackRole;

            return byId.Values.ToList();
        }

        private static List<(Guid SourceId, Guid PrincipalId)> QueryIntersectPairs(
            IOrganizationService orgService,
            string entityName,
            string filterAttribute,
            string principalAttribute,
            List<Guid> filterIds,
            CancellationToken cancellationToken)
        {
            var pairs = new List<(Guid SourceId, Guid PrincipalId)>();
            if (filterIds.Count == 0)
                return pairs;

            const int chunkSize = 200;
            for (var offset = 0; offset < filterIds.Count; offset += chunkSize)
            {
                var chunk = filterIds.Skip(offset).Take(chunkSize).Cast<object>().ToArray();
                var query = new QueryExpression(entityName)
                {
                    ColumnSet = new ColumnSet(filterAttribute, principalAttribute),
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
                };
                query.Criteria.AddCondition(filterAttribute, ConditionOperator.In, chunk);

                EntityCollection page;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    page = orgService.RetrieveMultiple(query);
                    if (page?.Entities != null)
                    {
                        foreach (var row in page.Entities)
                        {
                            var sourceId = row.GetAttributeValue<Guid>(filterAttribute);
                            var principalId = row.GetAttributeValue<Guid>(principalAttribute);
                            if (sourceId != Guid.Empty && principalId != Guid.Empty)
                                pairs.Add((sourceId, principalId));
                        }
                    }
                    query.PageInfo.PageNumber++;
                    query.PageInfo.PagingCookie = page?.PagingCookie;
                } while (page?.MoreRecords == true);
            }

            return pairs;
        }

        private static Dictionary<Guid, Entity> QueryEntitiesByIds(
            IOrganizationService orgService,
            string entityName,
            string idAttribute,
            List<Guid> ids,
            ColumnSet columns,
            CancellationToken cancellationToken)
        {
            var map = new Dictionary<Guid, Entity>();
            if (ids.Count == 0)
                return map;

            const int chunkSize = 200;
            for (var offset = 0; offset < ids.Count; offset += chunkSize)
            {
                var chunk = ids.Skip(offset).Take(chunkSize).Cast<object>().ToArray();
                var query = new QueryExpression(entityName)
                {
                    ColumnSet = columns,
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
                };
                query.Criteria.AddCondition(idAttribute, ConditionOperator.In, chunk);

                EntityCollection page;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    page = orgService.RetrieveMultiple(query);
                    if (page?.Entities != null)
                    {
                        foreach (var row in page.Entities)
                        {
                            var id = row.Id != Guid.Empty ? row.Id : row.GetAttributeValue<Guid>(idAttribute);
                            if (id != Guid.Empty)
                                map[id] = row;
                        }
                    }
                    query.PageInfo.PageNumber++;
                    query.PageInfo.PagingCookie = page?.PagingCookie;
                } while (page?.MoreRecords == true);
            }

            return map;
        }

        private static Dictionary<Guid, int> ComputeDepths(List<Entity> roles, Guid rootRoleId, Dictionary<Guid, Entity> byId)
        {
            var depths = new Dictionary<Guid, int>();

            int ResolveDepth(Guid id, HashSet<Guid> visiting)
            {
                if (depths.TryGetValue(id, out var cached))
                    return cached;
                if (!byId.TryGetValue(id, out var entity))
                    return 0;
                var parentId = entity.GetAttributeValue<EntityReference>("parentroleid")?.Id;
                if (!parentId.HasValue || parentId.Value == Guid.Empty || parentId.Value == id)
                {
                    depths[id] = 0;
                    return 0;
                }
                if (!visiting.Add(id))
                    return 1; // guard against malformed cycle
                var depth = byId.ContainsKey(parentId.Value)
                    ? ResolveDepth(parentId.Value, visiting) + 1
                    : (id == rootRoleId ? 0 : 1);
                visiting.Remove(id);
                depths[id] = depth;
                return depth;
            }

            foreach (var role in roles)
                ResolveDepth(GetRoleId(role), []);

            return depths;
        }

        private static object[] BuildHierarchyTree(
            List<Entity> orderedRoles,
            Guid rootRoleId,
            Dictionary<Guid, Entity> byId,
            Dictionary<Guid, int> depthMap)
        {
            var childrenByParent = new Dictionary<Guid, List<Entity>>();
            var roots = new List<Entity>();

            foreach (var role in orderedRoles)
            {
                var id = GetRoleId(role);
                var parentId = role.GetAttributeValue<EntityReference>("parentroleid")?.Id;
                if (parentId.HasValue && parentId.Value != Guid.Empty && parentId.Value != id && byId.ContainsKey(parentId.Value))
                {
                    if (!childrenByParent.TryGetValue(parentId.Value, out var list))
                    {
                        list = [];
                        childrenByParent[parentId.Value] = list;
                    }
                    list.Add(role);
                }
                else if (id != rootRoleId && byId.ContainsKey(rootRoleId) && (!parentId.HasValue || !byId.ContainsKey(parentId.Value)))
                {
                    if (!childrenByParent.TryGetValue(rootRoleId, out var list))
                    {
                        list = [];
                        childrenByParent[rootRoleId] = list;
                    }
                    list.Add(role);
                }
                else
                {
                    roots.Add(role);
                }
            }

            object BuildNode(Entity role, HashSet<Guid> visited)
            {
                var id = GetRoleId(role);
                visited.Add(id);
                var buRef = role.GetAttributeValue<EntityReference>("businessunitid");
                var parentRef = role.GetAttributeValue<EntityReference>("parentroleid");
                var rootId = GetRootRoleId(role);
                var isInherited = GetIsInheritedValue(role);
                var childList = childrenByParent.TryGetValue(id, out var kids)
                    ? kids.Where(k => !visited.Contains(GetRoleId(k))).Select(k => BuildNode(k, visited)).ToArray()
                    : Array.Empty<object>();

                return new
                {
                    roleId = id.ToString("D"),
                    name = role.GetAttributeValue<string>("name") ?? "",
                    businessUnitId = buRef?.Id.ToString("D"),
                    businessUnitName = buRef?.Name,
                    parentRoleId = parentRef?.Id.ToString("D"),
                    parentRootRoleId = rootId.ToString("D"),
                    isRootRole = parentRef == null || id == rootId,
                    depth = depthMap.TryGetValue(id, out var d) ? d : 0,
                    isInherited,
                    isInheritedLabel = FormatIsInheritedLabel(isInherited),
                    isManaged = role.GetAttributeValue<bool?>("ismanaged") ?? false,
                    children = childList
                };
            }

            return roots.Select(r => BuildNode(r, [])).ToArray();
        }

        private static object FormatRoleHierarchyItem(Entity role, Dictionary<Guid, int> depthMap)
        {
            var id = GetRoleId(role);
            var buRef = role.GetAttributeValue<EntityReference>("businessunitid");
            var parentRef = role.GetAttributeValue<EntityReference>("parentroleid");
            var rootId = GetRootRoleId(role);
            var isInherited = GetIsInheritedValue(role);
            return new
            {
                roleId = id.ToString("D"),
                name = role.GetAttributeValue<string>("name") ?? "",
                businessUnitId = buRef?.Id.ToString("D"),
                businessUnitName = buRef?.Name,
                parentRoleId = parentRef?.Id.ToString("D"),
                parentRootRoleId = rootId.ToString("D"),
                isRootRole = parentRef == null || id == rootId,
                depth = depthMap.TryGetValue(id, out var d) ? d : 0,
                isInherited,
                isInheritedLabel = FormatIsInheritedLabel(isInherited),
                isManaged = role.GetAttributeValue<bool?>("ismanaged") ?? false
            };
        }

        internal static object FormatRoleSummary(Entity role)
        {
            var id = GetRoleId(role);
            var buRef = role.GetAttributeValue<EntityReference>("businessunitid");
            var parentRef = role.GetAttributeValue<EntityReference>("parentroleid");
            var rootId = GetRootRoleId(role);
            var isInherited = GetIsInheritedValue(role);
            return new
            {
                roleId = id.ToString("D"),
                name = role.GetAttributeValue<string>("name") ?? "",
                businessUnitId = buRef?.Id.ToString("D"),
                businessUnitName = buRef?.Name,
                parentRoleId = parentRef?.Id.ToString("D"),
                parentRootRoleId = rootId.ToString("D"),
                isRootRole = parentRef == null || id == rootId,
                isInherited,
                isInheritedLabel = FormatIsInheritedLabel(isInherited),
                isManaged = role.GetAttributeValue<bool?>("ismanaged") ?? false
            };
        }

        internal static Guid GetRoleId(Entity role) =>
            role.Id != Guid.Empty ? role.Id : role.GetAttributeValue<Guid>("roleid");

        internal static Guid GetRootRoleId(Entity role) =>
            role.GetAttributeValue<EntityReference>("parentrootroleid")?.Id ?? GetRoleId(role);

        internal static int? GetIsInheritedValue(Entity role) =>
            role.GetAttributeValue<OptionSetValue>("isinherited")?.Value;

        internal static string FormatIsInheritedLabel(int? isInherited) => isInherited switch
        {
            IsInheritedTeamOnly => "Team privileges only",
            IsInheritedDirectUserAndTeam => "Direct User (Basic) access level and Team privileges",
            null => "Unknown",
            _ => $"Unknown ({isInherited.Value})"
        };

        private static string? FormatTeamPrivilegeInheritanceNote(int? isInherited) => isInherited switch
        {
            IsInheritedTeamOnly => "Members only receive team-owned privileges (no direct User/Basic level access).",
            IsInheritedDirectUserAndTeam => "Members receive both Direct User (Basic) access level and Team privileges.",
            _ => null
        };

        private static string FormatTeamTypeName(int? code) => code switch
        {
            0 => "Owner",
            1 => "Access",
            2 => "AAD Security Group",
            3 => "AAD Office Group",
            null => "Unknown",
            _ => code.Value.ToString()
        };

        private static DirectRoleAssignmentRow FormatDirectRoleAssignment(Entity role)
        {
            var id = GetRoleId(role);
            var buRef = role.GetAttributeValue<EntityReference>("businessunitid");
            var isInherited = GetIsInheritedValue(role);
            return new DirectRoleAssignmentRow(
                RoleId: id.ToString("D"),
                RoleName: role.GetAttributeValue<string>("name") ?? "",
                BusinessUnitId: buRef?.Id.ToString("D"),
                BusinessUnitName: buRef?.Name,
                ParentRootRoleId: GetRootRoleId(role).ToString("D"),
                IsInherited: isInherited,
                IsInheritedLabel: FormatIsInheritedLabel(isInherited));
        }

        private static TeamRoleAssignmentRow FormatTeamRoleAssignment(Entity role)
        {
            var id = GetRoleId(role);
            var buRef = role.GetAttributeValue<EntityReference>("businessunitid");
            var isInherited = GetIsInheritedValue(role);
            return new TeamRoleAssignmentRow(
                RoleId: id.ToString("D"),
                RoleName: role.GetAttributeValue<string>("name") ?? "",
                BusinessUnitId: buRef?.Id.ToString("D"),
                BusinessUnitName: buRef?.Name,
                ParentRootRoleId: GetRootRoleId(role).ToString("D"),
                IsInherited: isInherited,
                IsInheritedLabel: FormatIsInheritedLabel(isInherited),
                TeamPrivilegeInheritanceNote: FormatTeamPrivilegeInheritanceNote(isInherited));
        }

        private static UserTeamRoleAssignmentRow FormatUserTeamRoleAssignment(Guid teamId, Entity? teamEntity, Entity role)
        {
            var id = GetRoleId(role);
            var buRef = role.GetAttributeValue<EntityReference>("businessunitid");
            var isInherited = GetIsInheritedValue(role);
            var teamType = teamEntity?.GetAttributeValue<OptionSetValue>("teamtype")?.Value;
            return new UserTeamRoleAssignmentRow(
                TeamId: teamId.ToString("D"),
                TeamName: teamEntity?.GetAttributeValue<string>("name") ?? "",
                TeamType: teamType,
                TeamTypeName: FormatTeamTypeName(teamType),
                RoleId: id.ToString("D"),
                RoleName: role.GetAttributeValue<string>("name") ?? "",
                BusinessUnitId: buRef?.Id.ToString("D"),
                BusinessUnitName: buRef?.Name,
                ParentRootRoleId: GetRootRoleId(role).ToString("D"),
                IsInherited: isInherited,
                IsInheritedLabel: FormatIsInheritedLabel(isInherited),
                TeamPrivilegeInheritanceNote: FormatTeamPrivilegeInheritanceNote(isInherited));
        }

        private sealed record DirectRoleAssignmentRow(
            string RoleId,
            string RoleName,
            string? BusinessUnitId,
            string? BusinessUnitName,
            string ParentRootRoleId,
            int? IsInherited,
            string IsInheritedLabel);

        private sealed record TeamRoleAssignmentRow(
            string RoleId,
            string RoleName,
            string? BusinessUnitId,
            string? BusinessUnitName,
            string ParentRootRoleId,
            int? IsInherited,
            string IsInheritedLabel,
            string? TeamPrivilegeInheritanceNote);

        private sealed record UserTeamRoleAssignmentRow(
            string TeamId,
            string TeamName,
            int? TeamType,
            string TeamTypeName,
            string RoleId,
            string RoleName,
            string? BusinessUnitId,
            string? BusinessUnitName,
            string ParentRootRoleId,
            int? IsInherited,
            string IsInheritedLabel,
            string? TeamPrivilegeInheritanceNote);

        private sealed record TeamMemberEntry(
            string TeamId,
            string Name,
            int? TeamType,
            string TeamTypeName,
            bool IsDefault,
            string? BusinessUnitId,
            string? BusinessUnitName,
            int MemberCount,
            List<TeamRoleAssignmentRow> Roles);

        private sealed record UserMemberEntry(
            string UserId,
            string FullName,
            string Email,
            string DomainName,
            string? BusinessUnitId,
            string? BusinessUnitName,
            bool IsDisabled,
            string Status,
            string AssignmentSource,
            List<DirectRoleAssignmentRow> DirectRoles,
            List<UserTeamRoleAssignmentRow> TeamRoles);
    }
}
