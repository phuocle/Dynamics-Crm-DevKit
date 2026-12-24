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
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    /// <summary>
    /// DEVKIT-HIERARCHY-001 (L551.1): Hierarchy security operations (<c>position</c> CRUD,
    /// <c>systemuser.positionid</c> assignment, and <c>organization</c> Manager/Position hierarchy model)
    /// for <c>manage_admin(resource='hierarchy')</c>.
    /// Strictly separated from table metadata hierarchical relationships.
    /// </summary>
    internal static class HierarchyOperations
    {
        private const string OrgEnabledColumn = "ishierarchicalsecuritymodelenabled";
        private const string OrgUsePositionColumn = "usepositionhierarchy";
        private const string OrgMaxDepthColumn = "maxdepthforhierarchicalsecuritymodel";

        private static readonly string[] AllowedOrgColumns =
        [
            OrgEnabledColumn,
            OrgUsePositionColumn,
            OrgMaxDepthColumn
        ];

        internal static readonly string[] AllowedPayloadKeys =
        [
            "position_id",
            "name",
            "parent_position_id",
            "description",
            "user_id",
            "enabled",
            "model",
            "use_position_hierarchy",
            "max_depth",
            "name_filter",
            "max_records",
            "dry_run"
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
                cancellationToken.ThrowIfCancellationRequested();
                var effectiveAction = string.IsNullOrWhiteSpace(action)
                    ? "list_positions"
                    : action.Trim().ToLowerInvariant();

                return effectiveAction switch
                {
                    "list_positions" or "list" => HandleListPositions(conn.OrgService, payload, cancellationToken),
                    "detail_position" or "detail" => HandleDetailPosition(conn.OrgService, target, payload, cancellationToken),
                    "create_position" or "create" => HandleCreatePosition(conn, payload, cancellationToken),
                    "update_position" or "update" => HandleUpdatePosition(conn, target, payload, cancellationToken),
                    "delete_position" or "delete" => await HandleDeletePositionAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "assign_position" => HandleAssignPosition(conn, target, payload, cancellationToken),
                    "inspect_model" => HandleInspectModel(conn, cancellationToken),
                    "configure_model" => await HandleConfigureModelAsync(conn, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='hierarchy').",
                        "Valid actions: 'list_positions' (alias 'list', default), 'detail_position' ('detail'), 'create_position' ('create'), 'update_position' ('update'), 'delete_position' ('delete'), 'assign_position', 'inspect_model', 'configure_model'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Positions: list / detail / create / update / delete
        // ─────────────────────────────────────────────────────────────────────

        private static CallToolResult HandleListPositions(
            IOrganizationService orgService,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var nameFilter = payload.GetNullableString("name_filter")?.Trim();

            var allPositions = LoadAllPositions(orgService, cancellationToken);
            var byId = allPositions.ToDictionary(e => e.Id);

            IEnumerable<Entity> filtered = allPositions;
            if (!string.IsNullOrEmpty(nameFilter))
            {
                filtered = filtered.Where(e =>
                    (e.GetAttributeValue<string>("name") ?? "")
                    .IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            var ordered = filtered
                .OrderBy(e => e.GetAttributeValue<string>("name") ?? "", StringComparer.OrdinalIgnoreCase)
                .ToList();

            var hasMore = ordered.Count > maxRecords;
            var items = ordered
                .Take(maxRecords)
                .Select(e => FormatPositionSummary(e, byId))
                .ToArray();

            return McpToolResults.Success(
                $"Found {items.Length} position(s){(hasMore ? " (more available)" : "")}.",
                new
                {
                    action = "list_positions",
                    totalCount = items.Length,
                    hasMore,
                    positions = items
                });
        }

        private static CallToolResult HandleDetailPosition(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolvePositionId(target, payload, out var positionId, out var idError))
                return idError!;

            var allPositions = LoadAllPositions(orgService, cancellationToken);
            var byId = allPositions.ToDictionary(e => e.Id);
            if (!byId.TryGetValue(positionId, out var position))
            {
                position = TryRetrievePosition(orgService, positionId);
                if (position == null)
                    return McpToolResults.Error($"Position '{positionId:D}' was not found.");
                byId[positionId] = position;
            }

            var ancestors = BuildAncestorChain(position, byId);
            var childPositions = allPositions
                .Where(e => e.GetAttributeValue<EntityReference>("parentpositionid")?.Id == positionId)
                .OrderBy(e => e.GetAttributeValue<string>("name") ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(e => new
                {
                    positionId = e.Id.ToString("D"),
                    name = e.GetAttributeValue<string>("name") ?? e.Id.ToString("D")
                })
                .ToArray();

            var assignedUsers = QueryUsersByPosition(orgService, positionId, cancellationToken)
                .Select(FormatAssignedUser)
                .ToArray();

            var name = position.GetAttributeValue<string>("name") ?? positionId.ToString("D");
            var path = BuildHierarchyPath(position, ancestors);

            return McpToolResults.Success(
                $"Read position '{name}' ({positionId:D}, depth={ancestors.Count}, children={childPositions.Length}, assignedUsers={assignedUsers.Length}).",
                new
                {
                    action = "detail_position",
                    position = FormatPositionSummary(position, byId),
                    hierarchyPath = path,
                    depth = ancestors.Count,
                    ancestors = ancestors.Select(a => new
                    {
                        positionId = a.Id.ToString("D"),
                        name = a.GetAttributeValue<string>("name") ?? a.Id.ToString("D")
                    }).ToArray(),
                    childPositionCount = childPositions.Length,
                    childPositions,
                    assignedUserCount = assignedUsers.Length,
                    assignedUsers,
                    hasDependencies = childPositions.Length > 0 || assignedUsers.Length > 0
                });
        }

        private static CallToolResult HandleCreatePosition(
            ConnectionBundle conn,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var name = payload.GetNullableString("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("payload.name is required for create_position.");

            var description = payload.GetNullableString("description");

            Guid? parentPositionId = null;
            string? parentPositionName = null;
            var rawParent = payload.GetNullableString("parent_position_id")?.Trim();
            if (!string.IsNullOrEmpty(rawParent))
            {
                if (!Guid.TryParse(rawParent, out var parsedParentId) || parsedParentId == Guid.Empty)
                    return McpToolResults.Error("payload.parent_position_id must be a non-empty Position GUID when provided.");

                var parentPos = TryRetrievePosition(conn.OrgService, parsedParentId);
                if (parentPos == null)
                    return McpToolResults.Error($"Parent position '{parsedParentId:D}' was not found.");

                parentPositionId = parsedParentId;
                parentPositionName = parentPos.GetAttributeValue<string>("name") ?? parsedParentId.ToString("D");
            }

            if (IsDryRun(conn, payload))
            {
                var parentDesc = parentPositionId.HasValue
                    ? $" under parent '{parentPositionName}' ({parentPositionId.Value:D})"
                    : " as a root position";
                return McpToolResults.DryRun(
                    $"Would CREATE position '{name}'{parentDesc}.",
                    new
                    {
                        action = "create_position",
                        status = "not_executed",
                        dryRun = true,
                        name,
                        parentPositionId = parentPositionId?.ToString("D"),
                        parentPositionName,
                        description
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            var entity = new Entity("position")
            {
                ["name"] = name
            };
            if (parentPositionId.HasValue)
                entity["parentpositionid"] = new EntityReference("position", parentPositionId.Value);
            if (!string.IsNullOrEmpty(description))
                entity["description"] = description;

            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
            return McpToolResults.Success(
                $"Created position '{name}' ({createdId:D}){(parentPositionId.HasValue ? $" under parent '{parentPositionName}' ({parentPositionId.Value:D})" : "")}.",
                new
                {
                    action = "create_position",
                    status = "created",
                    positionId = createdId.ToString("D"),
                    name,
                    parentPositionId = parentPositionId?.ToString("D"),
                    parentPositionName,
                    description
                });
        }

        private static CallToolResult HandleUpdatePosition(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolvePositionId(target, payload, out var positionId, out var idError))
                return idError!;

            var allPositions = LoadAllPositions(conn.OrgService, cancellationToken);
            var byId = allPositions.ToDictionary(e => e.Id);
            if (!byId.TryGetValue(positionId, out var current))
            {
                current = TryRetrievePosition(conn.OrgService, positionId);
                if (current == null)
                    return McpToolResults.Error($"Position '{positionId:D}' was not found.");
                byId[positionId] = current;
            }

            var currentName = current.GetAttributeValue<string>("name") ?? positionId.ToString("D");
            var currentParentRef = current.GetAttributeValue<EntityReference>("parentpositionid");
            Guid? currentParentId = currentParentRef?.Id;
            var currentDescription = current.GetAttributeValue<string>("description");

            var update = new Entity("position", positionId);
            var changed = new List<string>();
            var newName = currentName;
            Guid? newParentId = currentParentId;
            string? newParentName = currentParentRef?.Name
                ?? (currentParentId.HasValue && byId.TryGetValue(currentParentId.Value, out var cp)
                    ? cp.GetAttributeValue<string>("name")
                    : null);

            if (payload.HasKey("name"))
            {
                var candidateName = payload.GetNullableString("name")?.Trim();
                if (string.IsNullOrWhiteSpace(candidateName))
                    return McpToolResults.Error("payload.name cannot be empty.");
                if (!string.Equals(candidateName, currentName, StringComparison.Ordinal))
                {
                    update["name"] = candidateName;
                    newName = candidateName;
                    changed.Add("name");
                }
            }

            if (payload.HasKey("description"))
            {
                var candidateDescription = payload.GetNullableString("description");
                if (!string.Equals(candidateDescription, currentDescription, StringComparison.Ordinal))
                {
                    update["description"] = candidateDescription;
                    changed.Add("description");
                }
            }

            if (payload.HasKey("parent_position_id"))
            {
                var rawParent = payload.GetNullableString("parent_position_id")?.Trim();
                if (string.IsNullOrEmpty(rawParent))
                {
                    newParentId = null;
                    newParentName = null;
                    if (currentParentId.HasValue)
                    {
                        update["parentpositionid"] = null;
                        changed.Add("parent_position_id");
                    }
                }
                else
                {
                    if (!Guid.TryParse(rawParent, out var parsedParentId) || parsedParentId == Guid.Empty)
                        return McpToolResults.Error("payload.parent_position_id must be a non-empty Position GUID (or empty/null to clear).");

                    if (parsedParentId == positionId)
                    {
                        var selfCyclePath = new[] { currentName, currentName };
                        return McpToolResults.Error(
                            $"Cannot set position '{currentName}' ({positionId:D}) as its own parent (cycle detected).",
                            "Choose a parent position that is not the position itself or one of its descendants.",
                            new
                            {
                                action = "update_position",
                                status = "cycle_detected",
                                positionId = positionId.ToString("D"),
                                proposedParentPositionId = parsedParentId.ToString("D"),
                                cyclePath = selfCyclePath
                            });
                    }

                    if (!byId.TryGetValue(parsedParentId, out var proposedParent))
                    {
                        proposedParent = TryRetrievePosition(conn.OrgService, parsedParentId);
                        if (proposedParent == null)
                            return McpToolResults.Error($"Parent position '{parsedParentId:D}' was not found.");
                        byId[parsedParentId] = proposedParent;
                    }

                    var proposedParentName = proposedParent.GetAttributeValue<string>("name") ?? parsedParentId.ToString("D");

                    var cyclePath = DetectCyclePath(byId, positionId, parsedParentId);
                    if (cyclePath != null)
                    {
                        return McpToolResults.Error(
                            $"Cannot move position '{currentName}' ({positionId:D}) under '{proposedParentName}' ({parsedParentId:D}): cycle detected ({string.Join(" -> ", cyclePath)}).",
                            "Choose a parent position that is not a descendant of the target position.",
                            new
                            {
                                action = "update_position",
                                status = "cycle_detected",
                                positionId = positionId.ToString("D"),
                                proposedParentPositionId = parsedParentId.ToString("D"),
                                cyclePath
                            });
                    }

                    newParentId = parsedParentId;
                    newParentName = proposedParentName;
                    if (currentParentId != parsedParentId)
                    {
                        update["parentpositionid"] = new EntityReference("position", parsedParentId);
                        changed.Add("parent_position_id");
                    }
                }
            }

            if (changed.Count == 0)
            {
                return McpToolResults.Success(
                    $"Position '{currentName}' ({positionId:D}) already matches the requested values (no changes).",
                    new
                    {
                        action = "update_position",
                        status = "no_changes",
                        positionId = positionId.ToString("D"),
                        name = currentName,
                        parentPositionId = currentParentId?.ToString("D")
                    });
            }

            if (IsDryRun(conn, payload))
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE position '{currentName}' ({positionId:D}): {string.Join(", ", changed)}.",
                    new
                    {
                        action = "update_position",
                        status = "not_executed",
                        dryRun = true,
                        positionId = positionId.ToString("D"),
                        name = newName,
                        changedFields = changed,
                        previousParentPositionId = currentParentId?.ToString("D"),
                        newParentPositionId = newParentId?.ToString("D"),
                        newParentPositionName = newParentName,
                        cycleCheck = "passed"
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            return McpToolResults.Success(
                $"Updated position '{newName}' ({positionId:D}): {string.Join(", ", changed)}.",
                new
                {
                    action = "update_position",
                    status = "updated",
                    positionId = positionId.ToString("D"),
                    name = newName,
                    changedFields = changed,
                    previousParentPositionId = currentParentId?.ToString("D"),
                    newParentPositionId = newParentId?.ToString("D"),
                    newParentPositionName = newParentName,
                    cycleCheck = "passed"
                });
        }

        private static async Task<CallToolResult> HandleDeletePositionAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolvePositionId(target, payload, out var positionId, out var idError))
                return idError!;

            var position = TryRetrievePosition(conn.OrgService, positionId);
            if (position == null)
                return McpToolResults.Error($"Position '{positionId:D}' was not found.");

            var name = position.GetAttributeValue<string>("name") ?? positionId.ToString("D");

            var childPositions = QueryChildPositions(conn.OrgService, positionId, cancellationToken);
            var assignedUsers = QueryUsersByPosition(conn.OrgService, positionId, cancellationToken);

            if (childPositions.Count > 0 || assignedUsers.Count > 0)
            {
                var reasons = new List<string>();
                if (childPositions.Count > 0)
                    reasons.Add($"{childPositions.Count} child position(s)");
                if (assignedUsers.Count > 0)
                    reasons.Add($"{assignedUsers.Count} assigned user(s)");

                return McpToolResults.Error(
                    $"Cannot delete position '{name}' ({positionId:D}) because it still has {string.Join(" and ", reasons)}.",
                    "Reparent or delete child positions and clear or reassign users via action='assign_position' before deleting.",
                    new
                    {
                        action = "delete_position",
                        status = "blocked_dependencies",
                        positionId = positionId.ToString("D"),
                        name,
                        childPositionCount = childPositions.Count,
                        childPositions = childPositions.Select(c => new
                        {
                            positionId = c.Id.ToString("D"),
                            name = c.GetAttributeValue<string>("name") ?? c.Id.ToString("D")
                        }).ToArray(),
                        assignedUserCount = assignedUsers.Count,
                        assignedUsers = assignedUsers.Select(FormatAssignedUser).ToArray()
                    });
            }

            if (IsDryRun(conn, payload))
            {
                return McpToolResults.DryRun(
                    $"Would DELETE position '{name}' ({positionId:D}) in '{conn.EnvFolderName}' (0 child positions, 0 assigned users).",
                    new
                    {
                        action = "delete_position",
                        status = "not_executed",
                        dryRun = true,
                        positionId = positionId.ToString("D"),
                        name,
                        childPositionCount = 0,
                        assignedUserCount = 0
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Delete position \"{name}\" ({positionId:D}) in {conn.EnvFolderName}?\n" +
                "• Verified 0 child positions and 0 assigned users.\n" +
                "• This action permanently deletes the position record.",
                "confirmDeletePosition",
                "Yes, delete position",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Delete position {name}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting position '{name}'",
                    new
                    {
                        action = "delete_position",
                        positionId = positionId.ToString("D"),
                        name
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, "position", positionId);

            return McpToolResults.Success(
                $"Deleted position '{name}' ({positionId:D}).",
                new
                {
                    action = "delete_position",
                    status = "deleted",
                    positionId = positionId.ToString("D"),
                    name
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // User assignment: assign_position (systemuser.positionid only)
        // ─────────────────────────────────────────────────────────────────────

        private static CallToolResult HandleAssignPosition(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var rawUserId = payload.GetNullableString("user_id")?.Trim();
            if (string.IsNullOrEmpty(rawUserId))
                rawUserId = target?.Trim();

            if (!Guid.TryParse(rawUserId, out var userId) || userId == Guid.Empty)
                return McpToolResults.Error("payload.user_id (or target) must be a non-empty systemuser GUID for assign_position.");

            if (!payload.HasKey("position_id"))
                return McpToolResults.Error(
                    "payload.position_id is required for assign_position.",
                    "Pass a Position GUID to assign, or null / empty string \"\" to clear the user's position.");

            Guid? targetPositionId = null;
            string? targetPositionName = null;
            var rawPositionId = payload.GetNullableString("position_id")?.Trim();
            if (!string.IsNullOrEmpty(rawPositionId))
            {
                if (!Guid.TryParse(rawPositionId, out var parsedPosId) || parsedPosId == Guid.Empty)
                    return McpToolResults.Error("payload.position_id must be a non-empty Position GUID (or null/empty to clear).");
                targetPositionId = parsedPosId;
            }

            var user = TryRetrieveUser(conn.OrgService, userId);
            if (user == null)
                return McpToolResults.Error($"User '{userId:D}' was not found.");

            if (targetPositionId.HasValue)
            {
                var pos = TryRetrievePosition(conn.OrgService, targetPositionId.Value);
                if (pos == null)
                    return McpToolResults.Error($"Position '{targetPositionId.Value:D}' was not found.");
                targetPositionName = pos.GetAttributeValue<string>("name") ?? targetPositionId.Value.ToString("D");
            }

            var userFullName = user.GetAttributeValue<string>("fullname") ?? userId.ToString("D");
            var currentPosRef = user.GetAttributeValue<EntityReference>("positionid");
            Guid? currentPosId = currentPosRef?.Id;
            var managerRef = user.GetAttributeValue<EntityReference>("parentsystemuserid");

            if (currentPosId == targetPositionId)
            {
                return McpToolResults.Success(
                    targetPositionId.HasValue
                        ? $"User '{userFullName}' ({userId:D}) is already assigned to position '{targetPositionName}' ({targetPositionId.Value:D}) (no changes)."
                        : $"User '{userFullName}' ({userId:D}) already has no assigned position (no changes).",
                    new
                    {
                        action = "assign_position",
                        status = "no_changes",
                        userId = userId.ToString("D"),
                        userFullName,
                        previousPositionId = currentPosId?.ToString("D"),
                        newPositionId = targetPositionId?.ToString("D"),
                        newPositionName = targetPositionName,
                        managerPreserved = true,
                        managerUserId = managerRef?.Id.ToString("D")
                    });
            }

            if (IsDryRun(conn, payload))
            {
                var summary = targetPositionId.HasValue
                    ? $"Would ASSIGN user '{userFullName}' ({userId:D}) to position '{targetPositionName}' ({targetPositionId.Value:D}) without modifying manager (parentsystemuserid)."
                    : $"Would CLEAR position for user '{userFullName}' ({userId:D}) without modifying manager (parentsystemuserid).";

                return McpToolResults.DryRun(
                    summary,
                    new
                    {
                        action = "assign_position",
                        status = "not_executed",
                        dryRun = true,
                        userId = userId.ToString("D"),
                        userFullName,
                        previousPositionId = currentPosId?.ToString("D"),
                        newPositionId = targetPositionId?.ToString("D"),
                        newPositionName = targetPositionName,
                        managerPreserved = true,
                        managerUserId = managerRef?.Id.ToString("D")
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();

            // Strictly update systemuser.positionid only — NEVER alter parentsystemuserid (manager).
            var update = new Entity("systemuser", userId)
            {
                ["positionid"] = targetPositionId.HasValue
                    ? new EntityReference("position", targetPositionId.Value)
                    : null
            };
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            return McpToolResults.Success(
                targetPositionId.HasValue
                    ? $"Assigned user '{userFullName}' ({userId:D}) to position '{targetPositionName}' ({targetPositionId.Value:D}). Manager (parentsystemuserid) was not modified."
                    : $"Cleared position for user '{userFullName}' ({userId:D}). Manager (parentsystemuserid) was not modified.",
                new
                {
                    action = "assign_position",
                    status = targetPositionId.HasValue ? "assigned" : "cleared",
                    userId = userId.ToString("D"),
                    userFullName,
                    previousPositionId = currentPosId?.ToString("D"),
                    newPositionId = targetPositionId?.ToString("D"),
                    newPositionName = targetPositionName,
                    managerPreserved = true,
                    managerUserId = managerRef?.Id.ToString("D")
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // Organization hierarchy security model: inspect_model / configure_model
        // ─────────────────────────────────────────────────────────────────────

        private static CallToolResult HandleInspectModel(ConnectionBundle conn, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadOrganizationHierarchy(conn.OrgService, "inspect_model", out var orgConfig, out var error))
                return error!;

            return McpToolResults.Success(
                $"Hierarchy security model on '{conn.EnvFolderName}': {orgConfig!.Model} (enabled={orgConfig.IsEnabled}, usePositionHierarchy={orgConfig.UsePositionHierarchy}, maxDepth={orgConfig.MaxDepth?.ToString() ?? "null"}).",
                new
                {
                    action = "inspect_model",
                    status = "success",
                    organizationId = orgConfig.OrganizationId.ToString("D"),
                    env = conn.EnvFolderName,
                    isHierarchicalSecurityModelEnabled = orgConfig.IsEnabled,
                    usePositionHierarchy = orgConfig.UsePositionHierarchy,
                    model = orgConfig.Model,
                    maxDepthForHierarchicalSecurityModel = orgConfig.MaxDepth,
                    scopeNote = "Hierarchy security controls org-wide Manager/Position record access and is separate from table metadata hierarchical relationships."
                });
        }

        private static async Task<CallToolResult> HandleConfigureModelAsync(
            ConnectionBundle conn,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            bool? requestedEnabled = payload.HasKey("enabled") ? payload.GetBool("enabled", false) : null;
            bool? requestedUsePosition = payload.HasKey("use_position_hierarchy") ? payload.GetBool("use_position_hierarchy", false) : null;

            int? requestedMaxDepth = null;
            if (payload.HasKey("max_depth"))
            {
                var parsedDepth = payload.GetInt("max_depth", 0);
                if (parsedDepth < 1)
                {
                    return McpToolResults.Error(
                        $"payload.max_depth must be an integer >= 1 (received {parsedDepth}).",
                        "Omit max_depth to preserve the existing organization hierarchy depth.");
                }
                requestedMaxDepth = parsedDepth;
            }

            if (payload.HasKey("model"))
            {
                var rawModel = payload.GetNullableString("model")?.Trim().ToLowerInvariant();
                switch (rawModel)
                {
                    case "disabled":
                        if (requestedEnabled == true)
                            return McpToolResults.Error("Conflicting options: model='disabled' cannot be combined with enabled=true.");
                        requestedEnabled = false;
                        break;
                    case "manager":
                        if (requestedEnabled == false)
                            return McpToolResults.Error("Conflicting options: model='manager' cannot be combined with enabled=false.");
                        if (requestedUsePosition == true)
                            return McpToolResults.Error("Conflicting options: model='manager' cannot be combined with use_position_hierarchy=true.");
                        requestedEnabled = true;
                        requestedUsePosition = false;
                        break;
                    case "position":
                        if (requestedEnabled == false)
                            return McpToolResults.Error("Conflicting options: model='position' cannot be combined with enabled=false.");
                        if (requestedUsePosition == false)
                            return McpToolResults.Error("Conflicting options: model='position' cannot be combined with use_position_hierarchy=false.");
                        requestedEnabled = true;
                        requestedUsePosition = true;
                        break;
                    default:
                        return McpToolResults.Error(
                            $"Invalid payload.model '{rawModel}'.",
                            "Valid values: 'disabled', 'manager', 'position'.");
                }
            }

            if (!requestedEnabled.HasValue && !requestedUsePosition.HasValue && !requestedMaxDepth.HasValue)
            {
                return McpToolResults.Error(
                    "configure_model requires at least one of payload.model, payload.enabled, payload.use_position_hierarchy, or payload.max_depth.",
                    "Omit max_depth to preserve the existing depth.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadOrganizationHierarchy(conn.OrgService, "configure_model", out var current, out var readError))
                return readError!;

            var desiredEnabled = requestedEnabled ?? current!.IsEnabled;
            var desiredUsePosition = requestedUsePosition ?? current!.UsePositionHierarchy;
            var desiredMaxDepth = requestedMaxDepth ?? current!.MaxDepth;
            var depthPreserved = !requestedMaxDepth.HasValue || requestedMaxDepth == current!.MaxDepth;

            var desiredModel = ComputeModelName(desiredEnabled, desiredUsePosition);

            // Strictly allow ONLY the 3 organization hierarchy security columns.
            var update = new Entity("organization", current!.OrganizationId);
            var changedColumns = new List<string>();

            if (desiredEnabled != current.IsEnabled)
            {
                update[OrgEnabledColumn] = desiredEnabled;
                changedColumns.Add(OrgEnabledColumn);
            }
            if (desiredUsePosition != current.UsePositionHierarchy)
            {
                update[OrgUsePositionColumn] = desiredUsePosition;
                changedColumns.Add(OrgUsePositionColumn);
            }
            if (requestedMaxDepth.HasValue && requestedMaxDepth != current.MaxDepth)
            {
                update[OrgMaxDepthColumn] = requestedMaxDepth.Value;
                changedColumns.Add(OrgMaxDepthColumn);
            }

            var impactSummary = BuildModelImpactSummary(
                current.Model,
                desiredModel,
                current.MaxDepth,
                desiredMaxDepth);

            if (changedColumns.Count == 0)
            {
                return McpToolResults.Success(
                    $"Organization hierarchy security model on '{conn.EnvFolderName}' already matches the requested configuration (no changes).",
                    new
                    {
                        action = "configure_model",
                        status = "no_changes",
                        organizationId = current.OrganizationId.ToString("D"),
                        isHierarchicalSecurityModelEnabled = current.IsEnabled,
                        usePositionHierarchy = current.UsePositionHierarchy,
                        model = current.Model,
                        maxDepthForHierarchicalSecurityModel = current.MaxDepth,
                        depthPreserved = true
                    });
            }

            if (IsDryRun(conn, payload))
            {
                return McpToolResults.DryRun(
                    $"Would CONFIGURE org-wide hierarchy security on '{conn.EnvFolderName}': {current.Model} -> {desiredModel} (maxDepth: {current.MaxDepth?.ToString() ?? "null"} -> {desiredMaxDepth?.ToString() ?? "null"}). {impactSummary}",
                    new
                    {
                        action = "configure_model",
                        status = "not_executed",
                        dryRun = true,
                        organizationId = current.OrganizationId.ToString("D"),
                        previousModel = current.Model,
                        newModel = desiredModel,
                        previousIsHierarchicalSecurityModelEnabled = current.IsEnabled,
                        newIsHierarchicalSecurityModelEnabled = desiredEnabled,
                        previousUsePositionHierarchy = current.UsePositionHierarchy,
                        newUsePositionHierarchy = desiredUsePosition,
                        previousMaxDepth = current.MaxDepth,
                        newMaxDepth = desiredMaxDepth,
                        depthPreserved,
                        changedColumns,
                        impactSummary
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Update organization-wide hierarchy security model in {conn.EnvFolderName}?\n" +
                $"• Model: {current.Model} -> {desiredModel}\n" +
                $"• Enabled: {current.IsEnabled} -> {desiredEnabled}\n" +
                $"• Use Position Hierarchy: {current.UsePositionHierarchy} -> {desiredUsePosition}\n" +
                $"• Max Depth: {current.MaxDepth?.ToString() ?? "null"} -> {desiredMaxDepth?.ToString() ?? "null"}{(depthPreserved ? " (preserved)" : "")}\n" +
                $"• Org-wide security impact: {impactSummary}",
                "confirmConfigureHierarchyModel",
                "Yes, update hierarchy security model",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Configure hierarchy model {current.Model} -> {desiredModel}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Updating hierarchy security model ({current.Model} -> {desiredModel})",
                    new
                    {
                        action = "configure_model",
                        organizationId = current.OrganizationId.ToString("D"),
                        previousModel = current.Model,
                        requestedModel = desiredModel,
                        previousMaxDepth = current.MaxDepth,
                        requestedMaxDepth = desiredMaxDepth,
                        depthPreserved,
                        impactSummary
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);
            }
            catch (Exception ex) when (ex is FaultException or UnauthorizedAccessException)
            {
                return McpToolResults.Error(
                    $"Failed to update organization hierarchy security configuration: {ex.Message}",
                    "Verify that the calling user has System Administrator / organization write privileges and that hierarchy security configuration is available in this environment.",
                    new
                    {
                        action = "configure_model",
                        status = "config_unavailable",
                        organizationId = current.OrganizationId.ToString("D")
                    });
            }

            return McpToolResults.Success(
                $"Updated organization hierarchy security model on '{conn.EnvFolderName}' from '{current.Model}' to '{desiredModel}' (maxDepth={desiredMaxDepth?.ToString() ?? "null"}{(depthPreserved ? ", preserved" : "")}).",
                new
                {
                    action = "configure_model",
                    status = "updated",
                    organizationId = current.OrganizationId.ToString("D"),
                    previousModel = current.Model,
                    model = desiredModel,
                    isHierarchicalSecurityModelEnabled = desiredEnabled,
                    usePositionHierarchy = desiredUsePosition,
                    maxDepthForHierarchicalSecurityModel = desiredMaxDepth,
                    depthPreserved,
                    changedColumns,
                    impactSummary
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────

        private static bool IsDryRun(ConnectionBundle conn, McpPayload payload) =>
            payload.GetBool("dry_run", false) || conn.Options.DryRun || conn.Context.MutationsBlocked;

        private static bool TryResolvePositionId(string? target, McpPayload payload, out Guid positionId, out CallToolResult? error)
        {
            var raw = payload.GetNullableString("position_id")?.Trim();
            if (string.IsNullOrEmpty(raw))
                raw = target?.Trim();

            if (!Guid.TryParse(raw, out positionId) || positionId == Guid.Empty)
            {
                error = McpToolResults.Error("target or payload.position_id must be a non-empty Position GUID.");
                return false;
            }
            error = null;
            return true;
        }

        private static ColumnSet PositionColumns() => new(
            "positionid", "name", "parentpositionid", "description", "statecode", "statuscode", "modifiedon");

        private static List<Entity> LoadAllPositions(IOrganizationService orgService, CancellationToken cancellationToken)
        {
            var query = new QueryExpression("position")
            {
                ColumnSet = PositionColumns(),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            query.AddOrder("name", OrderType.Ascending);

            var all = new List<Entity>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities == null || page.Entities.Count == 0)
                    break;
                all.AddRange(page.Entities);
                if (!page.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return all;
        }

        private static Entity? TryRetrievePosition(IOrganizationService orgService, Guid positionId)
        {
            try
            {
                return orgService.Retrieve("position", positionId, PositionColumns());
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }

        private static Entity? TryRetrieveUser(IOrganizationService orgService, Guid userId)
        {
            try
            {
                return orgService.Retrieve(
                    "systemuser",
                    userId,
                    new ColumnSet("systemuserid", "fullname", "internalemailaddress", "domainname", "positionid", "parentsystemuserid", "isdisabled"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }

        private static List<Entity> QueryChildPositions(
            IOrganizationService orgService,
            Guid parentPositionId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = new QueryExpression("position")
            {
                ColumnSet = new ColumnSet("positionid", "name", "parentpositionid"),
                TopCount = 500
            };
            query.Criteria.AddCondition("parentpositionid", ConditionOperator.Equal, parentPositionId);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
        }

        private static List<Entity> QueryUsersByPosition(
            IOrganizationService orgService,
            Guid positionId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("systemuserid", "fullname", "internalemailaddress", "domainname", "isdisabled", "positionid", "parentsystemuserid"),
                TopCount = 500
            };
            query.Criteria.AddCondition("positionid", ConditionOperator.Equal, positionId);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
        }

        /// <summary>
        /// Walks upward from <paramref name="proposedParentId"/>; if <paramref name="movingPositionId"/>
        /// is encountered, moving <paramref name="movingPositionId"/> under <paramref name="proposedParentId"/>
        /// would form a cycle. Returns the cycle path labels, or <c>null</c> if acyclic.
        /// </summary>
        private static string[]? DetectCyclePath(
            Dictionary<Guid, Entity> byId,
            Guid movingPositionId,
            Guid proposedParentId)
        {
            var visited = new HashSet<Guid>();
            var chain = new List<string>();
            var cursor = proposedParentId;

            while (cursor != Guid.Empty && visited.Add(cursor))
            {
                var label = byId.TryGetValue(cursor, out var node)
                    ? (node.GetAttributeValue<string>("name") ?? cursor.ToString("D"))
                    : cursor.ToString("D");
                chain.Add(label);

                if (cursor == movingPositionId)
                {
                    chain.Reverse();
                    chain.Add(label);
                    return chain.ToArray();
                }

                if (node == null)
                    break;

                var parentRef = node.GetAttributeValue<EntityReference>("parentpositionid");
                cursor = parentRef?.Id ?? Guid.Empty;
            }

            return null;
        }

        private static List<Entity> BuildAncestorChain(Entity position, Dictionary<Guid, Entity> byId)
        {
            var ancestors = new List<Entity>();
            var visited = new HashSet<Guid> { position.Id };
            var parentRef = position.GetAttributeValue<EntityReference>("parentpositionid");

            while (parentRef != null && parentRef.Id != Guid.Empty && visited.Add(parentRef.Id))
            {
                if (!byId.TryGetValue(parentRef.Id, out var parent))
                    break;
                ancestors.Add(parent);
                parentRef = parent.GetAttributeValue<EntityReference>("parentpositionid");
            }

            ancestors.Reverse();
            return ancestors;
        }

        private static string BuildHierarchyPath(Entity position, List<Entity> ancestors)
        {
            var segments = ancestors
                .Select(a => a.GetAttributeValue<string>("name") ?? a.Id.ToString("D"))
                .Append(position.GetAttributeValue<string>("name") ?? position.Id.ToString("D"));
            return string.Join(" > ", segments);
        }

        private static object FormatPositionSummary(Entity position, Dictionary<Guid, Entity> byId)
        {
            var parentRef = position.GetAttributeValue<EntityReference>("parentpositionid");
            var parentName = parentRef?.Name
                ?? (parentRef != null && byId.TryGetValue(parentRef.Id, out var parentEntity)
                    ? parentEntity.GetAttributeValue<string>("name")
                    : null);
            var ancestors = BuildAncestorChain(position, byId);

            return new
            {
                positionId = position.Id.ToString("D"),
                name = position.GetAttributeValue<string>("name"),
                description = position.GetAttributeValue<string>("description"),
                parentPositionId = parentRef?.Id.ToString("D"),
                parentPositionName = parentName,
                depth = ancestors.Count,
                hierarchyPath = BuildHierarchyPath(position, ancestors),
                ancestorIds = ancestors.Select(a => a.Id.ToString("D")).ToArray(),
                stateCode = position.GetAttributeValue<OptionSetValue>("statecode")?.Value
            };
        }

        private static object FormatAssignedUser(Entity user) => new
        {
            userId = user.Id.ToString("D"),
            fullName = user.GetAttributeValue<string>("fullname"),
            email = user.GetAttributeValue<string>("internalemailaddress") ?? user.GetAttributeValue<string>("domainname"),
            isDisabled = user.GetAttributeValue<bool?>("isdisabled") ?? false,
            managerUserId = user.GetAttributeValue<EntityReference>("parentsystemuserid")?.Id.ToString("D")
        };

        private static bool TryReadOrganizationHierarchy(
            IOrganizationService orgService,
            string actionName,
            out OrganizationHierarchyConfig? config,
            out CallToolResult? error)
        {
            config = null;
            try
            {
                var organizationId = ((WhoAmIResponse)orgService.Execute(new WhoAmIRequest())).OrganizationId;
                if (organizationId == Guid.Empty)
                {
                    error = McpToolResults.Error(
                        "Dataverse did not return an organization ID for this connection.",
                        details: new { action = actionName, status = "config_unavailable" });
                    return false;
                }

                var org = orgService.Retrieve("organization", organizationId, new ColumnSet(AllowedOrgColumns));
                if (org == null || !org.Attributes.ContainsKey(OrgEnabledColumn))
                {
                    error = McpToolResults.Error(
                        "Organization hierarchy security configuration is unavailable on this environment.",
                        "Verify organization read permissions and that hierarchy security columns are exposed.",
                        new { action = actionName, status = "config_unavailable", organizationId = organizationId.ToString("D") });
                    return false;
                }

                var isEnabled = org.GetAttributeValue<bool?>(OrgEnabledColumn) == true;
                var usePosition = org.GetAttributeValue<bool?>(OrgUsePositionColumn) == true;
                var maxDepth = org.GetAttributeValue<int?>(OrgMaxDepthColumn);

                config = new OrganizationHierarchyConfig(
                    organizationId,
                    isEnabled,
                    usePosition,
                    maxDepth,
                    ComputeModelName(isEnabled, usePosition));
                error = null;
                return true;
            }
            catch (Exception ex) when (ex is FaultException or UnauthorizedAccessException)
            {
                error = McpToolResults.Error(
                    $"Organization hierarchy security configuration is unavailable or permission was denied: {ex.Message}",
                    "Verify that the calling user has permission to read organization hierarchy security settings.",
                    new { action = actionName, status = "config_unavailable" });
                return false;
            }
        }

        private static string ComputeModelName(bool isEnabled, bool usePositionHierarchy) =>
            !isEnabled ? "disabled" : (usePositionHierarchy ? "position" : "manager");

        private static string BuildModelImpactSummary(
            string currentModel,
            string desiredModel,
            int? currentMaxDepth,
            int? desiredMaxDepth)
        {
            var depthLabel = desiredMaxDepth?.ToString() ?? "unchanged";
            if (!string.Equals(currentModel, desiredModel, StringComparison.OrdinalIgnoreCase))
            {
                return desiredModel switch
                {
                    "disabled" =>
                        $"Disabling hierarchy security (from '{currentModel}') revokes org-wide hierarchical record access across all hierarchy-enabled tables; users revert to standard role, team, and Business Unit permissions.",
                    "manager" =>
                        $"Switching org-wide hierarchy security from '{currentModel}' to 'manager' (depth={depthLabel}) grants managers read/write/append/appendto access to direct reports' records and read-only access to deeper reports via systemuser.parentsystemuserid.",
                    "position" =>
                        $"Switching org-wide hierarchy security from '{currentModel}' to 'position' (depth={depthLabel}) grants higher positions org-wide access to records owned by users in lower positions via position.parentpositionid and systemuser.positionid.",
                    _ => $"Changing org-wide hierarchy security model from '{currentModel}' to '{desiredModel}' (depth={depthLabel})."
                };
            }

            return $"Adjusting org-wide hierarchy security max depth from {currentMaxDepth?.ToString() ?? "null"} to {depthLabel} under the '{desiredModel}' model changes how many levels down hierarchical record access extends across all hierarchy-enabled tables.";
        }

        private sealed record OrganizationHierarchyConfig(
            Guid OrganizationId,
            bool IsEnabled,
            bool UsePositionHierarchy,
            int? MaxDepth,
            string Model);
    }
}
