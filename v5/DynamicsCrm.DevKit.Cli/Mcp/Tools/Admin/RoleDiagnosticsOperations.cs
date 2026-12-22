#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class RoleDiagnosticsOperations
    {
        private static readonly string[] EntityPrivilegePrefixes =
        [
            "prvCreate", "prvRead", "prvWrite", "prvDelete",
            "prvAppendTo", "prvAppend", "prvAssign", "prvShare"
        ];

        internal static CallToolResult Run(
            IOrganizationService orgService,
            string action,
            string? target,
            string? entityName,
            McpPayload payload)
        {
            try
            {
                return action switch
                {
                    "effective_privileges" => HandleEffectivePrivileges(orgService, target, entityName, payload),
                    "compare" => HandleCompare(orgService, target, entityName, payload),
                    _ => McpToolResults.Error($"Unsupported role diagnostic action '{action}'.")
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

        private static CallToolResult HandleEffectivePrivileges(
            IOrganizationService orgService,
            string? target,
            string? entityName,
            McpPayload payload)
        {
            var userInput = !string.IsNullOrWhiteSpace(target)
                ? target.Trim()
                : payload.GetString("user_id").Trim();

            if (string.IsNullOrWhiteSpace(userInput))
                return McpToolResults.Error(
                    "User GUID, email, or domain name is required (pass target or payload.user_id).",
                    "Example: manage_admin(resource='role', action='effective_privileges', target='user@contoso.com', entity_name='account').");

            var user = ResolveUser(orgService, userInput);
            if (user == null)
                return McpToolResults.Error($"User '{userInput}' was not found in systemuser.");

            string? resolvedEntityLogical = null;
            if (!string.IsNullOrWhiteSpace(entityName))
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "manage_admin(role)");
                resolvedEntityLogical = resolved.IsSuccess ? resolved.Value.LogicalName : entityName.Trim().ToLowerInvariant();
            }

            // 1. Direct roles
            var directRoles = QueryUserDirectRoles(orgService, user.Id);

            // 2. Teams and team roles
            var teams = QueryUserTeams(orgService, user.Id);
            var teamRoles = new List<(Entity Team, Entity Role)>();
            foreach (var team in teams)
            {
                var rolesForTeam = QueryTeamRoles(orgService, team.Id);
                foreach (var role in rolesForTeam)
                    teamRoles.Add((team, role));
            }

            // 3. Aggregate max depth across direct + team roles
            var effective = new Dictionary<string, (int MaxMask, HashSet<string> Sources)>(StringComparer.OrdinalIgnoreCase);
            var rolePrivCache = new Dictionary<Guid, Dictionary<string, int>>();

            void MergeRole(Entity role, string sourceLabel)
            {
                var rootRoleId = role.GetAttributeValue<EntityReference>("parentrootroleid")?.Id ?? role.Id;
                if (!rolePrivCache.TryGetValue(rootRoleId, out var privs))
                {
                    privs = ReadRolePrivilegeMasks(orgService, rootRoleId);
                    if (privs.Count == 0 && rootRoleId != role.Id)
                        privs = ReadRolePrivilegeMasks(orgService, role.Id);
                    rolePrivCache[rootRoleId] = privs;
                }

                foreach (var kv in privs)
                {
                    if (resolvedEntityLogical != null && !MatchesEntityPrivilege(kv.Key, resolvedEntityLogical))
                        continue;

                    if (!effective.TryGetValue(kv.Key, out var current))
                    {
                        effective[kv.Key] = (kv.Value, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sourceLabel });
                    }
                    else if (kv.Value > current.MaxMask)
                    {
                        effective[kv.Key] = (kv.Value, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sourceLabel });
                    }
                    else if (kv.Value == current.MaxMask)
                    {
                        current.Sources.Add(sourceLabel);
                    }
                }
            }

            foreach (var role in directRoles)
                MergeRole(role, $"Direct: {role.GetAttributeValue<string>("name")}");

            foreach (var (team, role) in teamRoles)
                MergeRole(role, $"Team({team.GetAttributeValue<string>("name")}): {role.GetAttributeValue<string>("name")}");

            var privileges = effective
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => new
                {
                    privilege = kv.Key,
                    right = ExtractAccessRight(kv.Key),
                    maxDepth = CrossEnvDiffTool.DepthMaskToLabel(kv.Value.MaxMask),
                    depthMask = kv.Value.MaxMask,
                    grantedBy = kv.Value.Sources.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray()
                })
                .ToArray();

            var userDisplay = user.GetAttributeValue<string>("fullname")
                              ?? user.GetAttributeValue<string>("internalemailaddress")
                              ?? user.Id.ToString("D");

            const int inlineEffectiveLimit = 200;
            const int inlineEffectivePreview = 50;
            string? offloadFilePath = null;
            bool? privilegesTruncated = null;
            int? privilegesPreviewCount = null;
            string? offloadHint = null;
            var inlinePrivileges = privileges;

            if (resolvedEntityLogical == null && privileges.Length > inlineEffectiveLimit)
            {
                var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(null, "default", "roles");
                var fullJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    action = "effective_privileges",
                    userId = user.Id,
                    userDisplay,
                    effectivePrivilegeCount = privileges.Length,
                    privileges
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                offloadFilePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, user.Id, "effective_privileges.json", fullJson);
                inlinePrivileges = privileges.Take(inlineEffectivePreview).ToArray();
                privilegesTruncated = true;
                privilegesPreviewCount = inlinePrivileges.Length;
                offloadHint = McpFileOffloadHint.InspectFile(offloadFilePath) +
                    " Or re-call with entity_name='<table_logical_name>' to filter inline.";
            }

            var summary = $"Effective privileges for '{userDisplay}'" +
                          (resolvedEntityLogical != null ? $" on '{resolvedEntityLogical}'" : "") +
                          $": {privileges.Length} privilege(s) merged from {directRoles.Count} direct role(s) and {teamRoles.Count} team role(s) across {teams.Count} team(s)." +
                          (offloadFilePath != null ? $" Full list written to file (showing first {privilegesPreviewCount} preview privileges)." : "");

            return McpToolResults.Success(summary, new
            {
                action = "effective_privileges",
                user = new
                {
                    userId = user.Id,
                    fullName = user.GetAttributeValue<string>("fullname"),
                    email = user.GetAttributeValue<string>("internalemailaddress"),
                    domainName = user.GetAttributeValue<string>("domainname"),
                    businessUnit = user.GetAttributeValue<EntityReference>("businessunitid")?.Name,
                    isDisabled = user.GetAttributeValue<bool?>("isdisabled") ?? false
                },
                entityFilter = resolvedEntityLogical,
                directRoles = directRoles.Select(r => new { roleId = r.Id, name = r.GetAttributeValue<string>("name") }).ToArray(),
                teamRoles = teamRoles.Select(tr => new
                {
                    teamId = tr.Team.Id,
                    teamName = tr.Team.GetAttributeValue<string>("name"),
                    roleId = tr.Role.Id,
                    roleName = tr.Role.GetAttributeValue<string>("name")
                }).ToArray(),
                effectivePrivilegeCount = privileges.Length,
                privileges = inlinePrivileges,
                filePath = offloadFilePath,
                privilegesTruncated,
                privilegesPreviewCount
            }, hint: offloadHint);
        }

        private static CallToolResult HandleCompare(
            IOrganizationService orgService,
            string? target,
            string? entityName,
            McpPayload payload)
        {
            var roleAInput = !string.IsNullOrWhiteSpace(target)
                ? target.Trim()
                : (!string.IsNullOrWhiteSpace(payload.GetString("role_id")) ? payload.GetString("role_id").Trim() : payload.GetString("role_name").Trim());
            var roleBInput = payload.GetString("compare_role").Trim();
            var onlyDifferences = payload.GetBool("only_differences", true);

            if (string.IsNullOrWhiteSpace(roleAInput) || string.IsNullOrWhiteSpace(roleBInput))
                return McpToolResults.Error(
                    "Both target (Role A GUID or name) and payload.compare_role (Role B GUID or name) are required for action='compare'.",
                    "Example: manage_admin(resource='role', action='compare', target='Salesperson', payload={compare_role:'System Customizer'}).");

            var roleA = ResolveRootRole(orgService, roleAInput);
            if (roleA == null)
                return McpToolResults.Error($"Role A '{roleAInput}' was not found.");

            var roleB = ResolveRootRole(orgService, roleBInput);
            if (roleB == null)
                return McpToolResults.Error($"Role B '{roleBInput}' was not found.");

            string? resolvedEntityLogical = null;
            if (!string.IsNullOrWhiteSpace(entityName))
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "manage_admin(role)");
                resolvedEntityLogical = resolved.IsSuccess ? resolved.Value.LogicalName : entityName.Trim().ToLowerInvariant();
            }

            var privA = ReadRolePrivilegeMasks(orgService, roleA.Id)
                .Where(kv => resolvedEntityLogical == null || MatchesEntityPrivilege(kv.Key, resolvedEntityLogical))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

            var privB = ReadRolePrivilegeMasks(orgService, roleB.Id)
                .Where(kv => resolvedEntityLogical == null || MatchesEntityPrivilege(kv.Key, resolvedEntityLogical))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

            var onlyInA = privA.Keys.Except(privB.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => new { privilege = k, right = ExtractAccessRight(k), roleADepth = CrossEnvDiffTool.DepthMaskToLabel(privA[k]) })
                .ToArray();

            var onlyInB = privB.Keys.Except(privA.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => new { privilege = k, right = ExtractAccessRight(k), roleBDepth = CrossEnvDiffTool.DepthMaskToLabel(privB[k]) })
                .ToArray();

            var commonKeys = privA.Keys.Intersect(privB.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

            var depthChanged = commonKeys
                .Where(k => privA[k] != privB[k])
                .Select(k => new
                {
                    privilege = k,
                    right = ExtractAccessRight(k),
                    roleADepth = CrossEnvDiffTool.DepthMaskToLabel(privA[k]),
                    roleBDepth = CrossEnvDiffTool.DepthMaskToLabel(privB[k])
                })
                .ToArray();

            var unchanged = commonKeys
                .Where(k => privA[k] == privB[k])
                .Select(k => new { privilege = k, right = ExtractAccessRight(k), depth = CrossEnvDiffTool.DepthMaskToLabel(privA[k]) })
                .ToArray();

            var nameA = roleA.GetAttributeValue<string>("name") ?? roleA.Id.ToString("D");
            var nameB = roleB.GetAttributeValue<string>("name") ?? roleB.Id.ToString("D");

            var totalReturnedItems = onlyInA.Length + onlyInB.Length + depthChanged.Length + (onlyDifferences ? 0 : unchanged.Length);
            string? filePath = null;
            bool? truncated = null;
            var inlineOnlyInA = onlyInA;
            var inlineOnlyInB = onlyInB;
            var inlineDepthChanged = depthChanged;
            var inlineUnchanged = onlyDifferences ? null : unchanged;

            if (resolvedEntityLogical == null && totalReturnedItems > 200)
            {
                var fullPayload = System.Text.Json.JsonSerializer.Serialize(new
                {
                    action = "compare",
                    roleA = new { roleId = roleA.Id, name = nameA },
                    roleB = new { roleId = roleB.Id, name = nameB },
                    onlyInRoleACount = onlyInA.Length,
                    onlyInRoleBCount = onlyInB.Length,
                    depthChangedCount = depthChanged.Length,
                    unchangedCount = unchanged.Length,
                    onlyInRoleA = onlyInA,
                    onlyInRoleB = onlyInB,
                    depthChanged,
                    unchanged = onlyDifferences ? null : unchanged
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(null, "default", "roles");
                filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, roleA.Id, "compare.json", fullPayload);
                truncated = true;
                inlineOnlyInA = onlyInA.Take(25).ToArray();
                inlineOnlyInB = onlyInB.Take(25).ToArray();
                inlineDepthChanged = depthChanged.Take(25).ToArray();
                if (inlineUnchanged != null)
                    inlineUnchanged = inlineUnchanged.Take(25).ToArray();
            }

            var summary = $"Role comparison '{nameA}' vs '{nameB}'" +
                          (resolvedEntityLogical != null ? $" on '{resolvedEntityLogical}'" : "") +
                          $": onlyInRoleA={onlyInA.Length}, onlyInRoleB={onlyInB.Length}, depthChanged={depthChanged.Length}, unchanged={unchanged.Length}" +
                          (filePath != null ? $" (full diff written to '{filePath}', showing up to 25 preview items per bucket)." : ".");

            var hint = filePath != null
                ? McpFileOffloadHint.InspectFile(filePath) + " Or re-run with entity_name='<table_logical_name>' to filter inline."
                : null;

            return McpToolResults.Success(summary, new
            {
                action = "compare",
                entityFilter = resolvedEntityLogical,
                roleA = new { roleId = roleA.Id, name = nameA },
                roleB = new { roleId = roleB.Id, name = nameB },
                onlyInRoleACount = onlyInA.Length,
                onlyInRoleBCount = onlyInB.Length,
                depthChangedCount = depthChanged.Length,
                unchangedCount = unchanged.Length,
                onlyInRoleA = inlineOnlyInA,
                onlyInRoleB = inlineOnlyInB,
                depthChanged = inlineDepthChanged,
                unchanged = inlineUnchanged,
                filePath,
                truncated
            }, hint);
        }

        private static Entity? ResolveUser(IOrganizationService orgService, string input)
        {
            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("systemuserid", "fullname", "domainname", "internalemailaddress", "businessunitid", "isdisabled"),
                TopCount = 5
            };
            if (Guid.TryParse(input, out var userGuid) && userGuid != Guid.Empty)
            {
                query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, userGuid);
            }
            else
            {
                var or = new FilterExpression(LogicalOperator.Or);
                or.AddCondition("internalemailaddress", ConditionOperator.Equal, input);
                or.AddCondition("domainname", ConditionOperator.Equal, input);
                or.AddCondition("fullname", ConditionOperator.Equal, input);
                query.Criteria.AddFilter(or);
            }
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static Entity? ResolveRootRole(IOrganizationService orgService, string input)
        {
            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet("roleid", "name", "parentrootroleid"),
                TopCount = 5
            };
            if (Guid.TryParse(input, out var roleGuid) && roleGuid != Guid.Empty)
            {
                query.Criteria.AddCondition("roleid", ConditionOperator.Equal, roleGuid);
            }
            else
            {
                query.Criteria.AddCondition("name", ConditionOperator.Equal, input);
                query.Criteria.AddCondition("parentroleid", ConditionOperator.Null);
            }
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static List<Entity> QueryUserDirectRoles(IOrganizationService orgService, Guid userId)
        {
            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet("roleid", "name", "parentrootroleid", "businessunitid"),
                TopCount = 200
            };
            var link = query.AddLink("systemuserroles", "roleid", "roleid");
            link.LinkCriteria.AddCondition("systemuserid", ConditionOperator.Equal, userId);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? new List<Entity>();
        }

        private static List<Entity> QueryUserTeams(IOrganizationService orgService, Guid userId)
        {
            var query = new QueryExpression("team")
            {
                ColumnSet = new ColumnSet("teamid", "name", "teamtype", "businessunitid"),
                TopCount = 200
            };
            var link = query.AddLink("teammembership", "teamid", "teamid");
            link.LinkCriteria.AddCondition("systemuserid", ConditionOperator.Equal, userId);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? new List<Entity>();
        }

        private static List<Entity> QueryTeamRoles(IOrganizationService orgService, Guid teamId)
        {
            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet("roleid", "name", "parentrootroleid", "businessunitid"),
                TopCount = 200
            };
            var link = query.AddLink("teamroles", "roleid", "roleid");
            link.LinkCriteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? new List<Entity>();
        }

        private static Dictionary<string, int> ReadRolePrivilegeMasks(IOrganizationService orgService, Guid roleId)
        {
            var query = new QueryExpression("roleprivileges")
            {
                ColumnSet = new ColumnSet("privilegedepthmask", "privilegeid"),
                PageInfo = new PagingInfo { Count = 500, PageNumber = 1 }
            };
            query.Criteria.AddCondition("roleid", ConditionOperator.Equal, roleId);
            var privLink = query.AddLink("privilege", "privilegeid", "privilegeid");
            privLink.EntityAlias = "p";
            privLink.Columns = new ColumnSet("name");

            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            EntityCollection page;
            do
            {
                page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                {
                    foreach (var row in page.Entities)
                    {
                        var privName = row.GetAttributeValue<AliasedValue>("p.name")?.Value?.ToString();
                        if (string.IsNullOrEmpty(privName)) continue;
                        var mask = row.GetAttributeValue<int?>("privilegedepthmask") ?? 0;
                        if (!map.TryGetValue(privName, out var existing) || mask > existing)
                            map[privName] = mask;
                    }
                }
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page?.PagingCookie;
            } while (page?.MoreRecords == true);
            return map;
        }

        private static bool MatchesEntityPrivilege(string privilegeName, string entityLogicalName)
        {
            foreach (var prefix in EntityPrivilegePrefixes)
            {
                if (privilegeName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var suffix = privilegeName[prefix.Length..];
                    if (string.Equals(suffix, entityLogicalName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static string? ExtractAccessRight(string privilegeName)
        {
            foreach (var prefix in EntityPrivilegePrefixes)
            {
                if (privilegeName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return prefix[3..];
            }
            return null;
        }
    }
}
