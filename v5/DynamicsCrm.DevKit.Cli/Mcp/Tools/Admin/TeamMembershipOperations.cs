#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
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
    internal static class TeamMembershipOperations
    {
        private const int OwnerTeamType = 0;
        private const int AccessTeamType = 1;
        private const int AadSecurityGroupTeamType = 2;
        private const int AadOfficeGroupTeamType = 3;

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
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "remove_members" : action.Trim().ToLowerInvariant();
                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, payload, cancellationToken),
                    "detail" => HandleDetail(conn.OrgService, target, payload),
                    "list_members" => HandleListMembers(conn.OrgService, target, payload, cancellationToken),
                    "create" => HandleCreate(conn, payload, cancellationToken),
                    "update" => HandleUpdate(conn, target, payload, cancellationToken),
                    "delete" => await HandleDeleteAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "add_members" => HandleAddMembers(conn, target, payload, cancellationToken),
                    "remove_members" => await HandleRemoveMembersAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='team').",
                        "Valid actions: 'list', 'detail', 'list_members', 'create', 'update', 'delete', 'add_members', 'remove_members'.")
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

        private static CallToolResult HandleList(IOrganizationService orgService, McpPayload payload, CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var nameFilter = payload.GetNullableString("name_filter")?.Trim();
            var rawType = payload.GetNullableString("team_type")?.Trim();
            int? teamTypeFilter = null;
            if (!string.IsNullOrEmpty(rawType))
            {
                if (!TryParseTeamType(rawType, out var parsedType))
                    return McpToolResults.Error($"Invalid payload.team_type '{rawType}'.", "Use owner (0), access (1), aad_security_group (2), or aad_office_group (3).");
                teamTypeFilter = parsedType;
            }
            Guid? buFilter = null;
            var rawBu = payload.GetNullableString("business_unit_id")?.Trim();
            if (!string.IsNullOrEmpty(rawBu))
            {
                if (!Guid.TryParse(rawBu, out var parsedBu) || parsedBu == Guid.Empty)
                    return McpToolResults.Error("payload.business_unit_id must be a non-empty GUID.");
                buFilter = parsedBu;
            }

            var query = new QueryExpression("team")
            {
                ColumnSet = new ColumnSet("name", "description", "teamtype", "isdefault", "businessunitid", "administratorid", "azureactivedirectoryobjectid", "membershiptype"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = Math.Min(maxRecords, 500) }
            };
            query.AddOrder("name", OrderType.Ascending);
            if (!string.IsNullOrEmpty(nameFilter))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{nameFilter}%");
            if (teamTypeFilter.HasValue)
                query.Criteria.AddCondition("teamtype", ConditionOperator.Equal, teamTypeFilter.Value);
            if (buFilter.HasValue)
                query.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, buFilter.Value);

            var all = new List<Entity>();
            var hasMore = false;
            while (all.Count < maxRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                all.AddRange(page.Entities);
                hasMore = page.MoreRecords;
                if (!page.MoreRecords || page.Entities.Count == 0) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            var items = all.Take(maxRecords).Select(FormatTeam).ToArray();
            return McpToolResults.Success(
                $"Found {items.Length} team(s){(hasMore || all.Count > maxRecords ? " (more available)" : "")}.",
                new { action = "list", totalCount = items.Length, hasMore = hasMore || all.Count > maxRecords, teams = items });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? target, McpPayload payload)
        {
            if (!TryResolveTeamId(target, payload, out var teamId, out var idError))
                return idError!;

            var team = TryRetrieveTeam(orgService, teamId);
            if (team == null)
                return McpToolResults.Error($"Team '{teamId:D}' was not found.");

            var formatted = FormatTeam(team);
            return McpToolResults.Success($"Read team '{team.GetAttributeValue<string>("name") ?? teamId.ToString("D")}'.",
                new { action = "detail", team = formatted });
        }

        private static CallToolResult HandleListMembers(IOrganizationService orgService, string? target, McpPayload payload, CancellationToken cancellationToken)
        {
            if (!TryResolveTeamId(target, payload, out var teamId, out var idError))
                return idError!;

            var team = TryRetrieveTeam(orgService, teamId);
            if (team == null)
                return McpToolResults.Error($"Team '{teamId:D}' was not found.");

            var maxRecords = Math.Clamp(payload.GetInt("max_records", 250), 1, 5000);
            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("systemuserid", "fullname", "domainname", "isdisabled"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = Math.Min(maxRecords, 500) }
            };
            query.AddOrder("fullname", OrderType.Ascending);
            var link = query.AddLink("teammembership", "systemuserid", "systemuserid");
            link.LinkCriteria.AddCondition("teamid", ConditionOperator.Equal, teamId);

            var all = new List<Entity>();
            var hasMore = false;
            while (all.Count < maxRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                all.AddRange(page.Entities);
                hasMore = page.MoreRecords;
                if (!page.MoreRecords || page.Entities.Count == 0) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            var members = all.Take(maxRecords).Select(u => new
            {
                userId = u.Id.ToString("D"),
                fullName = u.GetAttributeValue<string>("fullname"),
                domainName = u.GetAttributeValue<string>("domainname"),
                isDisabled = u.GetAttributeValue<bool?>("isdisabled") ?? false
            }).ToArray();

            var teamName = team.GetAttributeValue<string>("name") ?? teamId.ToString("D");
            return McpToolResults.Success(
                $"Team '{teamName}' has {members.Length} direct member(s){(hasMore || all.Count > maxRecords ? " (more available)" : "")}.",
                new
                {
                    action = "list_members",
                    teamId = teamId.ToString("D"),
                    teamName,
                    teamType = FormatTeamTypeName(team.GetAttributeValue<OptionSetValue>("teamtype")?.Value ?? 0),
                    totalCount = members.Length,
                    hasMore = hasMore || all.Count > maxRecords,
                    members
                });
        }

        private static CallToolResult HandleCreate(ConnectionBundle conn, McpPayload payload, CancellationToken cancellationToken)
        {
            var name = payload.GetNullableString("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("payload.name is required for team create.");

            var rawBu = payload.GetNullableString("business_unit_id")?.Trim();
            if (!Guid.TryParse(rawBu, out var buId) || buId == Guid.Empty)
                return McpToolResults.Error("payload.business_unit_id must be a non-empty Business Unit GUID.");

            var rawType = payload.GetNullableString("team_type")?.Trim();
            var teamType = OwnerTeamType;
            if (!string.IsNullOrEmpty(rawType) && !TryParseTeamType(rawType, out teamType))
                return McpToolResults.Error($"Invalid payload.team_type '{rawType}'.", "Use owner (0), access (1), aad_security_group (2), or aad_office_group (3).");

            Guid? adminId = null;
            var rawAdmin = payload.GetNullableString("administrator_id")?.Trim();
            if (!string.IsNullOrEmpty(rawAdmin))
            {
                if (!Guid.TryParse(rawAdmin, out var parsedAdmin) || parsedAdmin == Guid.Empty)
                    return McpToolResults.Error("payload.administrator_id must be a non-empty User GUID.");
                adminId = parsedAdmin;
            }

            Guid? aadObjectId = null;
            var rawAad = payload.GetNullableString("aad_object_id")?.Trim();
            if (!string.IsNullOrEmpty(rawAad))
            {
                if (!Guid.TryParse(rawAad, out var parsedAad) || parsedAad == Guid.Empty)
                    return McpToolResults.Error("payload.aad_object_id must be a non-empty Entra group Object ID GUID.");
                aadObjectId = parsedAad;
            }

            int? membershipType = null;
            var rawMembership = payload.GetNullableString("membership_type")?.Trim();
            if (!string.IsNullOrEmpty(rawMembership))
            {
                if (!TryParseMembershipType(rawMembership, out var parsedMembership))
                    return McpToolResults.Error($"Invalid payload.membership_type '{rawMembership}'.", "Use members_and_guests (0), members (1), owners (2), or guests (3).");
                membershipType = parsedMembership;
            }

            var isEntraTeam = teamType is AadSecurityGroupTeamType or AadOfficeGroupTeamType;
            if (isEntraTeam && !aadObjectId.HasValue)
                return McpToolResults.Error("payload.aad_object_id (Entra group Object ID GUID) is required when team_type is aad_security_group (2) or aad_office_group (3).");
            if (!isEntraTeam && (aadObjectId.HasValue || membershipType.HasValue))
                return McpToolResults.Error("payload.aad_object_id and payload.membership_type are only valid for Entra group teams (team_type 2 or 3).");

            var description = payload.GetNullableString("description");

            // Check duplicate name in same BU
            var dupQuery = new QueryExpression("team") { ColumnSet = new ColumnSet("teamid"), TopCount = 1 };
            dupQuery.Criteria.AddCondition("name", ConditionOperator.Equal, name);
            dupQuery.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, buId);
            if (conn.OrgService.RetrieveMultiple(dupQuery)?.Entities?.Count > 0)
                return McpToolResults.Error($"A team named '{name}' already exists in Business Unit '{buId:D}'.");

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE {FormatTeamTypeName(teamType)} team '{name}' in Business Unit '{buId:D}'.",
                    new
                    {
                        action = "create",
                        status = "not_executed",
                        name,
                        businessUnitId = buId.ToString("D"),
                        teamType = FormatTeamTypeName(teamType),
                        administratorId = adminId?.ToString("D"),
                        aadObjectId = aadObjectId?.ToString("D"),
                        membershipType
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            var entity = new Entity("team")
            {
                ["name"] = name,
                ["businessunitid"] = new EntityReference("businessunit", buId),
                ["teamtype"] = new OptionSetValue(teamType)
            };
            if (!string.IsNullOrEmpty(description)) entity["description"] = description;
            if (adminId.HasValue) entity["administratorid"] = new EntityReference("systemuser", adminId.Value);
            if (aadObjectId.HasValue) entity["azureactivedirectoryobjectid"] = aadObjectId.Value;
            if (membershipType.HasValue) entity["membershiptype"] = new OptionSetValue(membershipType.Value);

            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
            return McpToolResults.Success(
                $"Created {FormatTeamTypeName(teamType)} team '{name}' ({createdId:D}).",
                new
                {
                    action = "create",
                    status = "created",
                    teamId = createdId.ToString("D"),
                    name,
                    businessUnitId = buId.ToString("D"),
                    teamType = FormatTeamTypeName(teamType),
                    administratorId = adminId?.ToString("D"),
                    aadObjectId = aadObjectId?.ToString("D"),
                    membershipType
                });
        }

        private static CallToolResult HandleUpdate(ConnectionBundle conn, string? target, McpPayload payload, CancellationToken cancellationToken)
        {
            if (!TryResolveTeamId(target, payload, out var teamId, out var idError))
                return idError!;

            // Enforce immutability of create-only fields per Dataverse metadata / live DEVKITV4 proof
            if (payload.HasKey("team_type"))
                return McpToolResults.Error("team_type is create-only and cannot be changed via update.");
            if (payload.HasKey("aad_object_id") || payload.HasKey("membership_type"))
                return McpToolResults.Error("aad_object_id and membership_type are create-only on Dataverse teams and cannot be changed or unlinked via update.");

            var team = TryRetrieveTeam(conn.OrgService, teamId);
            if (team == null)
                return McpToolResults.Error($"Team '{teamId:D}' was not found.");

            var teamName = team.GetAttributeValue<string>("name") ?? teamId.ToString("D");
            if (team.GetAttributeValue<bool?>("isdefault") == true)
                return McpToolResults.Error($"Team '{teamName}' ({teamId:D}) is a default Business Unit team and cannot be modified here.");
            if (IsSystemManagedAccessTeam(team))
                return McpToolResults.Error($"Team '{teamName}' ({teamId:D}) is a system-managed record Access Team and cannot be modified.");

            var update = new Entity("team", teamId);
            var changed = new List<string>();
            if (payload.HasKey("name"))
            {
                var newName = payload.GetNullableString("name")?.Trim();
                if (string.IsNullOrWhiteSpace(newName)) return McpToolResults.Error("payload.name cannot be empty.");
                if (!string.Equals(newName, teamName, StringComparison.Ordinal))
                {
                    update["name"] = newName;
                    changed.Add("name");
                }
            }
            if (payload.HasKey("description"))
            {
                var newDesc = payload.GetNullableString("description");
                if (!string.Equals(newDesc, team.GetAttributeValue<string>("description"), StringComparison.Ordinal))
                {
                    update["description"] = newDesc;
                    changed.Add("description");
                }
            }
            if (payload.HasKey("administrator_id"))
            {
                var rawAdmin = payload.GetNullableString("administrator_id")?.Trim();
                if (!Guid.TryParse(rawAdmin, out var adminId) || adminId == Guid.Empty)
                    return McpToolResults.Error("payload.administrator_id must be a non-empty User GUID.");
                if (team.GetAttributeValue<EntityReference>("administratorid")?.Id != adminId)
                {
                    update["administratorid"] = new EntityReference("systemuser", adminId);
                    changed.Add("administrator_id");
                }
            }
            if (payload.HasKey("business_unit_id"))
            {
                var rawBu = payload.GetNullableString("business_unit_id")?.Trim();
                if (!Guid.TryParse(rawBu, out var buId) || buId == Guid.Empty)
                    return McpToolResults.Error("payload.business_unit_id must be a non-empty Business Unit GUID.");
                if (team.GetAttributeValue<EntityReference>("businessunitid")?.Id != buId)
                {
                    update["businessunitid"] = new EntityReference("businessunit", buId);
                    changed.Add("business_unit_id");
                }
            }

            if (changed.Count == 0)
                return McpToolResults.Success($"Team '{teamName}' already matches the requested values (no changes).",
                    new { action = "update", status = "no_changes", teamId = teamId.ToString("D"), teamName });

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                return McpToolResults.DryRun($"Would UPDATE team '{teamName}' ({teamId:D}): {string.Join(", ", changed)}.",
                    new { action = "update", status = "not_executed", teamId = teamId.ToString("D"), teamName, changedFields = changed });

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);
            return McpToolResults.Success($"Updated team '{teamName}' ({teamId:D}): {string.Join(", ", changed)}.",
                new { action = "update", status = "updated", teamId = teamId.ToString("D"), teamName, changedFields = changed });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn, string? target, McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveTeamId(target, payload, out var teamId, out var idError))
                return idError!;

            var team = TryRetrieveTeam(conn.OrgService, teamId);
            if (team == null)
                return McpToolResults.Error($"Team '{teamId:D}' was not found.");

            var teamName = team.GetAttributeValue<string>("name") ?? teamId.ToString("D");
            if (team.GetAttributeValue<bool?>("isdefault") == true)
                return McpToolResults.Error($"Team '{teamName}' ({teamId:D}) is a default Business Unit team and cannot be deleted.");
            if (IsSystemManagedAccessTeam(team))
                return McpToolResults.Error($"Team '{teamName}' ({teamId:D}) is a system-managed record Access Team and cannot be deleted directly.");

            var memberIds = RetrieveExistingMemberIds(conn.OrgService, teamId);
            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would DELETE team '{teamName}' ({teamId:D}) with {memberIds.Count} direct member(s).",
                    new { action = "delete", status = "not_executed", teamId = teamId.ToString("D"), teamName, memberCount = memberIds.Count });

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Delete team \"{teamName}\" ({teamId:D}) in {conn.EnvFolderName}?\n• Direct members: {memberIds.Count}\n• Deleting a team cannot be undone and fails if the team still owns records.",
                "confirmDeleteTeam",
                "Yes, delete team",
                cancellationToken,
                conn.Context.BypassElicitation).ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(confirm, $"Deleting team '{teamName}'",
                    new { action = "delete", teamId = teamId.ToString("D"), teamName, memberCount = memberIds.Count });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, "team", teamId);
            return McpToolResults.Success($"Deleted team '{teamName}' ({teamId:D}).",
                new { action = "delete", status = "deleted", teamId = teamId.ToString("D"), teamName, previousMemberCount = memberIds.Count });
        }

        private static CallToolResult HandleAddMembers(ConnectionBundle conn, string? target, McpPayload payload, CancellationToken cancellationToken)
        {
            if (!TryResolveTeamId(target, payload, out var teamId, out var idError))
                return idError!;

            if (!TryParseUserIds(payload, out var userIds, out var duplicateCount, out var userError))
                return userError!;

            var team = TryRetrieveTeam(conn.OrgService, teamId);
            if (team == null)
                return McpToolResults.Error($"Team '{teamId:D}' was not found.");

            var teamName = team.GetAttributeValue<string>("name") ?? teamId.ToString("D");
            if (team.GetAttributeValue<bool?>("isdefault") == true)
                return McpToolResults.Error($"Team '{teamName}' ({teamId:D}) is a default Business Unit team. Members cannot be added manually.");

            var teamType = team.GetAttributeValue<OptionSetValue>("teamtype")?.Value ?? 0;
            if (teamType == AccessTeamType)
                return McpToolResults.Error($"Team '{teamName}' ({teamId:D}) is an Access Team (teamtype=1). Manual AddMembersTeam is not supported on record Access Teams.");
            if (teamType is AadSecurityGroupTeamType or AadOfficeGroupTeamType)
                return McpToolResults.Error($"Team '{teamName}' ({teamId:D}) is managed by Microsoft Entra ID ({FormatTeamTypeName(teamType)}). Manage group membership in Entra ID instead of adding users manually.");

            var existingMembers = RetrieveExistingMemberIds(conn.OrgService, teamId);
            var alreadyMembers = userIds.Where(id => existingMembers.Contains(id)).ToList();
            var toAdd = userIds.Where(id => !existingMembers.Contains(id)).ToList();

            if (toAdd.Count == 0)
            {
                return McpToolResults.Success(
                    $"All {alreadyMembers.Count} requested user(s) are already members of team '{teamName}' (no changes).",
                    new
                    {
                        action = "add_members",
                        status = "no_changes",
                        teamId = teamId.ToString("D"),
                        teamName,
                        addedIds = Array.Empty<string>(),
                        alreadyMemberIds = alreadyMembers.Select(id => id.ToString("D")).ToArray(),
                        duplicateInputCount = duplicateCount
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would add {toAdd.Count} user(s) to team '{teamName}' ({teamId:D}); {alreadyMembers.Count} already member(s), {duplicateCount} duplicate input(s) ignored.",
                    new
                    {
                        action = "add_members",
                        status = "not_executed",
                        teamId = teamId.ToString("D"),
                        teamName,
                        plannedAddIds = toAdd.Select(id => id.ToString("D")).ToArray(),
                        alreadyMemberIds = alreadyMembers.Select(id => id.ToString("D")).ToArray(),
                        duplicateInputCount = duplicateCount
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new AddMembersTeamRequest
            {
                TeamId = teamId,
                MemberIds = toAdd.ToArray()
            });

            return McpToolResults.Success(
                $"Added {toAdd.Count} user(s) to team '{teamName}' ({teamId:D})." +
                (alreadyMembers.Count > 0 ? $" {alreadyMembers.Count} already member(s) skipped." : ""),
                new
                {
                    action = "add_members",
                    status = "added",
                    teamId = teamId.ToString("D"),
                    teamName,
                    addedIds = toAdd.Select(id => id.ToString("D")).ToArray(),
                    addedCount = toAdd.Count,
                    alreadyMemberIds = alreadyMembers.Select(id => id.ToString("D")).ToArray(),
                    duplicateInputCount = duplicateCount
                });
        }

        private static async Task<CallToolResult> HandleRemoveMembersAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveTeamId(target, payload, out var teamId, out var idError))
                return idError!;

            if (!TryParseUserIds(payload, out var userIds, out _, out var userError))
                return userError!;

            cancellationToken.ThrowIfCancellationRequested();

            Entity? team;
            try
            {
                team = conn.OrgService.Retrieve("team", teamId, new ColumnSet("name", "teamtype", "isdefault"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                team = null;
            }
            if (team == null)
                return McpToolResults.Error($"Team '{teamId:D}' was not found.");

            var teamName = team.GetAttributeValue<string>("name") ?? teamId.ToString("D");
            if (team.GetAttributeValue<bool?>("isdefault") == true)
                return McpToolResults.Error(
                    $"Team '{teamName}' ({teamId:D}) is a default Business Unit team. Members cannot be removed manually from a default team.",
                    "Change the user's Business Unit instead of removing them from the default team.");

            var teamType = team.GetAttributeValue<OptionSetValue>("teamtype")?.Value ?? 0;
            if (teamType == AccessTeamType)
                return McpToolResults.Error(
                    $"Team '{teamName}' ({teamId:D}) is an Access Team (teamtype=1). Use manage_data(resource='record', action='remove_from_access_team') for record-scoped access teams.",
                    "RemoveMembersTeamRequest applies to Owner / AAD teams rather than auto-created record Access Teams.");

            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var envName = conn.EnvFolderName;
            var memberIdStrings = userIds.Select(id => id.ToString("D")).ToArray();

            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would remove {userIds.Count} member(s) from team '{teamName}' ({teamId:D}) in '{envName}'.",
                    new
                    {
                        action = "remove_members",
                        status = "not_executed",
                        dryRun = true,
                        teamId = teamId.ToString("D"),
                        teamName,
                        memberIds = memberIdStrings,
                        memberCount = userIds.Count
                    });
            }

            var previewUsers = memberIdStrings.Length <= 5
                ? string.Join(", ", memberIdStrings)
                : $"{string.Join(", ", memberIdStrings.Take(5))} (+{memberIdStrings.Length - 5} more)";
            var confirmMessage =
                $"Remove {userIds.Count} user(s) from team \"{teamName}\" in {envName}?\n" +
                $"• Users: {previewUsers}\n" +
                "They will lose roles and record access inherited from this team.";
            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                confirmMessage,
                "confirmRemoveTeamMembers",
                "Yes, remove members",
                cancellationToken,
                conn.Context.BypassElicitation).ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Removing {userIds.Count} member(s) from team '{teamName}'",
                    new
                    {
                        action = "remove_members",
                        teamId = teamId.ToString("D"),
                        teamName,
                        memberIds = memberIdStrings
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 30, $"Removing {userIds.Count} member(s) from team '{teamName}'...", cancellationToken).ConfigureAwait(false);

            using (reporter.StartHeartbeat($"Executing RemoveMembersTeam on '{teamName}'...", 70, 100))
            {
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new RemoveMembersTeamRequest
                {
                    TeamId = teamId,
                    MemberIds = userIds.ToArray()
                });
            }

            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Removed {userIds.Count} member(s) from team '{teamName}'.", cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Removed {userIds.Count} member(s) from team '{teamName}' ({teamId:D}).",
                new
                {
                    action = "remove_members",
                    status = "removed",
                    teamId = teamId.ToString("D"),
                    teamName,
                    memberIds = memberIdStrings,
                    memberCount = userIds.Count
                });
        }

        private static bool TryResolveTeamId(string? target, McpPayload payload, out Guid teamId, out CallToolResult? error)
        {
            var rawTeamId = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("team_id").Trim();
            if (!Guid.TryParse(rawTeamId, out teamId) || teamId == Guid.Empty)
            {
                error = McpToolResults.Error("target (or payload.team_id) must be a non-empty Team GUID.");
                return false;
            }
            error = null;
            return true;
        }

        private static bool TryParseUserIds(McpPayload payload, out List<Guid> userIds, out int duplicateCount, out CallToolResult? error)
        {
            userIds = [];
            duplicateCount = 0;
            var seen = new HashSet<Guid>();
            var singleUser = payload.GetString("user_id").Trim();
            if (!string.IsNullOrWhiteSpace(singleUser))
            {
                if (!Guid.TryParse(singleUser, out var parsed) || parsed == Guid.Empty)
                {
                    error = McpToolResults.Error("payload.user_id must be a non-empty User GUID.");
                    return false;
                }
                if (seen.Add(parsed)) userIds.Add(parsed);
                else duplicateCount++;
            }
            var multiUsers = payload.GetStringArray("user_ids");
            if (multiUsers != null)
            {
                foreach (var raw in multiUsers)
                {
                    if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw.Trim(), out var parsed) || parsed == Guid.Empty)
                    {
                        error = McpToolResults.Error($"payload.user_ids contains an invalid GUID '{raw}'.");
                        return false;
                    }
                    if (seen.Add(parsed)) userIds.Add(parsed);
                    else duplicateCount++;
                }
            }
            if (userIds.Count == 0)
            {
                error = McpToolResults.Error("Provide payload.user_id or a non-empty payload.user_ids array of User GUIDs.");
                return false;
            }
            error = null;
            return true;
        }

        private static Entity? TryRetrieveTeam(IOrganizationService orgService, Guid teamId)
        {
            try
            {
                return orgService.Retrieve("team", teamId,
                    new ColumnSet("name", "description", "teamtype", "isdefault", "systemmanaged", "regardingobjectid", "businessunitid", "administratorid", "azureactivedirectoryobjectid", "membershiptype"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }

        private static bool IsSystemManagedAccessTeam(Entity team)
        {
            var type = team.GetAttributeValue<OptionSetValue>("teamtype")?.Value ?? 0;
            if (type != AccessTeamType) return false;
            return team.GetAttributeValue<bool?>("systemmanaged") == true ||
                   team.GetAttributeValue<EntityReference>("regardingobjectid") != null;
        }

        private static HashSet<Guid> RetrieveExistingMemberIds(IOrganizationService orgService, Guid teamId)
        {
            var query = new QueryExpression("teammembership") { ColumnSet = new ColumnSet("systemuserid") };
            query.Criteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
            var rows = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            return rows.Select(r => r.GetAttributeValue<Guid>("systemuserid")).Where(id => id != Guid.Empty).ToHashSet();
        }

        private static bool TryParseTeamType(string value, out int code)
        {
            switch (value.Trim().ToLowerInvariant())
            {
                case "0" or "owner": code = OwnerTeamType; return true;
                case "1" or "access": code = AccessTeamType; return true;
                case "2" or "aad_security_group" or "security_group" or "aadsecuritygroup": code = AadSecurityGroupTeamType; return true;
                case "3" or "aad_office_group" or "office_group" or "aadofficegroup": code = AadOfficeGroupTeamType; return true;
                default: code = 0; return false;
            }
        }

        private static bool TryParseMembershipType(string value, out int code)
        {
            switch (value.Trim().ToLowerInvariant())
            {
                case "0" or "members_and_guests": code = 0; return true;
                case "1" or "members": code = 1; return true;
                case "2" or "owners": code = 2; return true;
                case "3" or "guests": code = 3; return true;
                default: code = 0; return false;
            }
        }

        private static string FormatTeamTypeName(int code) => code switch
        {
            OwnerTeamType => "Owner",
            AccessTeamType => "Access",
            AadSecurityGroupTeamType => "AAD Security Group",
            AadOfficeGroupTeamType => "AAD Office Group",
            _ => code.ToString()
        };

        private static object FormatTeam(Entity e)
        {
            var typeCode = e.GetAttributeValue<OptionSetValue>("teamtype")?.Value ?? 0;
            var bu = e.GetAttributeValue<EntityReference>("businessunitid");
            var admin = e.GetAttributeValue<EntityReference>("administratorid");
            var aadId = e.GetAttributeValue<Guid?>("azureactivedirectoryobjectid");
            return new
            {
                teamId = e.Id.ToString("D"),
                name = e.GetAttributeValue<string>("name"),
                description = e.GetAttributeValue<string>("description"),
                teamType = typeCode,
                teamTypeName = FormatTeamTypeName(typeCode),
                isDefault = e.GetAttributeValue<bool?>("isdefault") ?? false,
                businessUnitId = bu?.Id.ToString("D"),
                businessUnitName = bu?.Name,
                administratorId = admin?.Id.ToString("D"),
                administratorName = admin?.Name,
                aadObjectId = aadId.HasValue && aadId.Value != Guid.Empty ? aadId.Value.ToString("D") : null,
                membershipType = e.GetAttributeValue<OptionSetValue>("membershiptype")?.Value
            };
        }
    }
}
