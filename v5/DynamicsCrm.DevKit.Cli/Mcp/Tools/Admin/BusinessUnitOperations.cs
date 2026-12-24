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
    /// <summary>
    /// DEVKIT-USERS-001 (L548.1): Business Unit CRUD, hierarchy reparenting (<c>SetParentBusinessUnitRequest</c>),
    /// disable/enable, and guarded delete operations for <c>manage_admin(resource='business_unit')</c>.
    /// </summary>
    internal static class BusinessUnitOperations
    {
        internal static readonly string[] AllowedPayloadKeys =
        [
            "business_unit_id",
            "name",
            "parent_id",
            "description",
            "division_name",
            "cost_center",
            "website_url",
            "email",
            "include_disabled",
            "name_filter",
            "max_records",
            "preview"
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
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, payload, cancellationToken),
                    "detail" => HandleDetail(conn.OrgService, target, payload),
                    "create" => HandleCreate(conn, payload, cancellationToken),
                    "update" => HandleUpdate(conn, target, payload, cancellationToken),
                    "set_parent" => await HandleSetParentAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "enable" => await HandleEnableAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "disable" => await HandleDisableAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "delete" => await HandleDeleteAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='business_unit').",
                        "Valid actions: 'list' (default), 'detail', 'create', 'update', 'set_parent', 'enable', 'disable', 'delete'.")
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
            var includeDisabled = payload.GetBool("include_disabled", true);
            var nameFilter = payload.GetNullableString("name_filter")?.Trim();

            var query = new QueryExpression("businessunit")
            {
                ColumnSet = BusinessUnitColumns(),
                PageInfo = new PagingInfo { PageNumber = 1, Count = Math.Min(maxRecords, 500) }
            };
            query.AddOrder("name", OrderType.Ascending);

            if (!includeDisabled)
                query.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
            if (!string.IsNullOrEmpty(nameFilter))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{nameFilter}%");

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

            var items = all.Take(maxRecords).Select(FormatBusinessUnit).ToArray();
            return McpToolResults.Success(
                $"Found {items.Length} business unit(s){(hasMore || all.Count > maxRecords ? " (more available)" : "")}.",
                new
                {
                    action = "list",
                    totalCount = items.Length,
                    hasMore = hasMore || all.Count > maxRecords,
                    includeDisabled,
                    businessUnits = items
                });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? target, McpPayload payload)
        {
            if (!TryResolveBusinessUnit(orgService, target, payload, out var bu, out var error))
                return error!;

            var deps = InspectDependencies(orgService, bu!.Id);
            var name = bu.GetAttributeValue<string>("name") ?? bu.Id.ToString("D");

            return McpToolResults.Success(
                $"Read business unit '{name}' ({bu.Id:D}, isRoot={IsRoot(bu)}, isDisabled={IsDisabled(bu)}).",
                new
                {
                    action = "detail",
                    businessUnit = FormatBusinessUnit(bu),
                    dependencies = FormatDependencies(deps)
                });
        }

        private static CallToolResult HandleCreate(ConnectionBundle conn, McpPayload payload, CancellationToken cancellationToken)
        {
            var name = payload.GetNullableString("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("payload.name is required for business_unit create.");

            var rawParentId = payload.GetNullableString("parent_id")?.Trim();
            if (!Guid.TryParse(rawParentId, out var parentId) || parentId == Guid.Empty)
                return McpToolResults.Error(
                    "payload.parent_id must be a non-empty parent Business Unit GUID.",
                    "Dataverse allows only one Root Business Unit; every new Business Unit must specify an enabled parent.");

            var parentBu = TryRetrieveBusinessUnit(conn.OrgService, parentId);
            if (parentBu == null)
                return McpToolResults.Error($"Parent Business Unit '{parentId:D}' was not found.");

            var parentName = parentBu.GetAttributeValue<string>("name") ?? parentId.ToString("D");
            if (IsDisabled(parentBu))
                return McpToolResults.Error(
                    $"Cannot create Business Unit under disabled parent '{parentName}' ({parentId:D}).",
                    "Enable the parent Business Unit first or choose an enabled parent.");

            // Check duplicate name under the same parent
            var dupQuery = new QueryExpression("businessunit") { ColumnSet = new ColumnSet("businessunitid"), TopCount = 1 };
            dupQuery.Criteria.AddCondition("name", ConditionOperator.Equal, name);
            dupQuery.Criteria.AddCondition("parentbusinessunitid", ConditionOperator.Equal, parentId);
            if (conn.OrgService.RetrieveMultiple(dupQuery)?.Entities?.Count > 0)
                return McpToolResults.Error($"A Business Unit named '{name}' already exists under parent '{parentName}' ({parentId:D}).");

            var description = payload.GetNullableString("description");
            var divisionName = payload.GetNullableString("division_name")?.Trim();
            var costCenter = payload.GetNullableString("cost_center")?.Trim();
            var websiteUrl = payload.GetNullableString("website_url")?.Trim();
            var email = payload.GetNullableString("email")?.Trim();

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE Business Unit '{name}' under parent '{parentName}' ({parentId:D}).",
                    new
                    {
                        action = "create",
                        status = "not_executed",
                        name,
                        parentId = parentId.ToString("D"),
                        parentName,
                        description,
                        divisionName,
                        costCenter,
                        websiteUrl,
                        email
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            var entity = new Entity("businessunit")
            {
                ["name"] = name,
                ["parentbusinessunitid"] = new EntityReference("businessunit", parentId)
            };
            if (!string.IsNullOrEmpty(description)) entity["description"] = description;
            if (!string.IsNullOrEmpty(divisionName)) entity["divisionname"] = divisionName;
            if (!string.IsNullOrEmpty(costCenter)) entity["costcenter"] = costCenter;
            if (!string.IsNullOrEmpty(websiteUrl)) entity["websiteurl"] = websiteUrl;
            if (!string.IsNullOrEmpty(email)) entity["emailaddress"] = email;

            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
            return McpToolResults.Success(
                $"Created Business Unit '{name}' ({createdId:D}) under parent '{parentName}' ({parentId:D}).",
                new
                {
                    action = "create",
                    status = "created",
                    businessUnitId = createdId.ToString("D"),
                    name,
                    parentId = parentId.ToString("D"),
                    parentName,
                    description,
                    divisionName,
                    costCenter,
                    websiteUrl,
                    email
                });
        }

        private static CallToolResult HandleUpdate(ConnectionBundle conn, string? target, McpPayload payload, CancellationToken cancellationToken)
        {
            if (payload.HasKey("parent_id"))
                return McpToolResults.Error(
                    "Cannot change parent_id via action='update'.",
                    "Use action='set_parent' so full tree cycle validation and Root Business Unit guards are enforced via SetParentBusinessUnitRequest.");

            if (!TryResolveBusinessUnit(conn.OrgService, target, payload, out var bu, out var error))
                return error!;

            var buId = bu!.Id;
            var currentName = bu.GetAttributeValue<string>("name") ?? buId.ToString("D");

            var update = new Entity("businessunit", buId);
            var changed = new List<string>();

            if (payload.HasKey("name"))
            {
                var newName = payload.GetNullableString("name")?.Trim();
                if (string.IsNullOrWhiteSpace(newName))
                    return McpToolResults.Error("payload.name cannot be empty.");
                if (!string.Equals(newName, currentName, StringComparison.Ordinal))
                {
                    update["name"] = newName;
                    changed.Add("name");
                }
            }
            if (payload.HasKey("description"))
            {
                var newVal = payload.GetNullableString("description");
                if (!string.Equals(newVal, bu.GetAttributeValue<string>("description"), StringComparison.Ordinal))
                {
                    update["description"] = newVal;
                    changed.Add("description");
                }
            }
            if (payload.HasKey("division_name"))
            {
                var newVal = payload.GetNullableString("division_name")?.Trim();
                if (!string.Equals(newVal, bu.GetAttributeValue<string>("divisionname"), StringComparison.Ordinal))
                {
                    update["divisionname"] = newVal;
                    changed.Add("division_name");
                }
            }
            if (payload.HasKey("cost_center"))
            {
                var newVal = payload.GetNullableString("cost_center")?.Trim();
                if (!string.Equals(newVal, bu.GetAttributeValue<string>("costcenter"), StringComparison.Ordinal))
                {
                    update["costcenter"] = newVal;
                    changed.Add("cost_center");
                }
            }
            if (payload.HasKey("website_url"))
            {
                var newVal = payload.GetNullableString("website_url")?.Trim();
                if (!string.Equals(newVal, bu.GetAttributeValue<string>("websiteurl"), StringComparison.Ordinal))
                {
                    update["websiteurl"] = newVal;
                    changed.Add("website_url");
                }
            }
            if (payload.HasKey("email"))
            {
                var newVal = payload.GetNullableString("email")?.Trim();
                if (!string.Equals(newVal, bu.GetAttributeValue<string>("emailaddress"), StringComparison.Ordinal))
                {
                    update["emailaddress"] = newVal;
                    changed.Add("email");
                }
            }

            if (changed.Count == 0)
            {
                return McpToolResults.Success(
                    $"Business Unit '{currentName}' ({buId:D}) already matches the requested values (no changes).",
                    new { action = "update", status = "no_changes", businessUnitId = buId.ToString("D"), name = currentName });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE Business Unit '{currentName}' ({buId:D}): {string.Join(", ", changed)}.",
                    new { action = "update", status = "not_executed", businessUnitId = buId.ToString("D"), name = currentName, changedFields = changed });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);
            return McpToolResults.Success(
                $"Updated Business Unit '{currentName}' ({buId:D}): {string.Join(", ", changed)}.",
                new { action = "update", status = "updated", businessUnitId = buId.ToString("D"), name = currentName, changedFields = changed });
        }

        private static async Task<CallToolResult> HandleSetParentAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveBusinessUnitId(target, payload, out var buId, out var idError))
                return idError!;

            var rawParentId = payload.GetNullableString("parent_id")?.Trim();
            if (!Guid.TryParse(rawParentId, out var newParentId) || newParentId == Guid.Empty)
                return McpToolResults.Error("payload.parent_id must be a non-empty Business Unit GUID for set_parent.");

            if (buId == newParentId)
                return McpToolResults.Error(
                    $"Cannot set Business Unit '{buId:D}' as its own parent (self-cycle detected).",
                    "Choose a different ancestor or sibling Business Unit as parent_id.");

            // Load full BU tree to enforce root protection and cycle detection before any write
            var allBus = LoadAllBusinessUnits(conn.OrgService, cancellationToken);
            var byId = allBus.ToDictionary(e => e.Id);

            if (!byId.TryGetValue(buId, out var targetBu))
                return McpToolResults.Error($"Business Unit '{buId:D}' was not found.");

            var targetName = targetBu.GetAttributeValue<string>("name") ?? buId.ToString("D");
            if (IsRoot(targetBu))
                return McpToolResults.Error(
                    $"Cannot reparent the Root Business Unit '{targetName}' ({buId:D}).",
                    "The Root Business Unit has no parent and must remain at the top of the hierarchy.");

            if (!byId.TryGetValue(newParentId, out var newParentBu))
                return McpToolResults.Error($"Target parent Business Unit '{newParentId:D}' was not found.");

            var newParentName = newParentBu.GetAttributeValue<string>("name") ?? newParentId.ToString("D");
            if (IsDisabled(newParentBu))
                return McpToolResults.Error(
                    $"Cannot set parent of '{targetName}' to disabled Business Unit '{newParentName}' ({newParentId:D}).",
                    "Enable the target parent Business Unit first or choose an enabled parent.");

            var currentParentRef = targetBu.GetAttributeValue<EntityReference>("parentbusinessunitid");
            var currentParentId = currentParentRef?.Id ?? Guid.Empty;
            var currentParentName = currentParentRef?.Name
                ?? (byId.TryGetValue(currentParentId, out var curP) ? curP.GetAttributeValue<string>("name") : null)
                ?? currentParentId.ToString("D");

            if (currentParentId == newParentId)
            {
                return McpToolResults.Success(
                    $"Business Unit '{targetName}' ({buId:D}) already has parent '{newParentName}' ({newParentId:D}) (no changes).",
                    new
                    {
                        action = "set_parent",
                        status = "no_changes",
                        businessUnitId = buId.ToString("D"),
                        name = targetName,
                        parentId = newParentId.ToString("D"),
                        parentName = newParentName
                    });
            }

            // Walk upward from newParentId: if we reach buId, newParentId is a descendant of buId -> cycle!
            var cyclePath = DetectCyclePath(byId, buId, newParentId);
            if (cyclePath != null)
            {
                return McpToolResults.Error(
                    $"Cannot set parent of Business Unit '{targetName}' ({buId:D}) to '{newParentName}' ({newParentId:D}): this would create a hierarchy cycle ({string.Join(" -> ", cyclePath)}).",
                    "Choose a parent Business Unit that is not a descendant of the target Business Unit.",
                    new
                    {
                        action = "set_parent",
                        status = "blocked_cycle",
                        businessUnitId = buId.ToString("D"),
                        proposedParentId = newParentId.ToString("D"),
                        cyclePath
                    });
            }

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (preview || isDryRun)
            {
                var plan = new
                {
                    action = "set_parent",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    businessUnitId = buId.ToString("D"),
                    name = targetName,
                    previousParentId = currentParentId.ToString("D"),
                    previousParentName = currentParentName,
                    newParentId = newParentId.ToString("D"),
                    newParentName,
                    cycleCheck = "passed"
                };
                return isDryRun
                    ? McpToolResults.DryRun($"Would SET PARENT of Business Unit '{targetName}' ({buId:D}) from '{currentParentName}' to '{newParentName}'.", plan)
                    : McpToolResults.Success($"Preview: would SET PARENT of Business Unit '{targetName}' ({buId:D}) from '{currentParentName}' to '{newParentName}'.", plan);
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Reparent Business Unit \"{targetName}\" ({buId:D}) in {conn.EnvFolderName}?\n" +
                $"• Current parent: {currentParentName} ({currentParentId:D})\n" +
                $"• New parent: {newParentName} ({newParentId:D})\n" +
                "• Hierarchy cycle check passed. Parent-child BU access visibility will follow the new branch.",
                "confirmSetParentBusinessUnit",
                "Yes, change parent Business Unit",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Set parent of BU {targetName} to {newParentName}").ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Changing parent of Business Unit '{targetName}'",
                    new
                    {
                        action = "set_parent",
                        businessUnitId = buId.ToString("D"),
                        name = targetName,
                        previousParentId = currentParentId.ToString("D"),
                        newParentId = newParentId.ToString("D")
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new SetParentBusinessUnitRequest
            {
                BusinessUnitId = buId,
                ParentId = newParentId
            });

            return McpToolResults.Success(
                $"Changed parent of Business Unit '{targetName}' ({buId:D}) from '{currentParentName}' to '{newParentName}' ({newParentId:D}).",
                new
                {
                    action = "set_parent",
                    status = "updated",
                    businessUnitId = buId.ToString("D"),
                    name = targetName,
                    previousParentId = currentParentId.ToString("D"),
                    previousParentName = currentParentName,
                    newParentId = newParentId.ToString("D"),
                    newParentName,
                    steps = new[]
                    {
                        new { step = "validate_root_and_parent", result = "passed" },
                        new { step = "detect_hierarchy_cycle", result = "passed" },
                        new { step = "execute_set_parent_business_unit", result = "completed" }
                    }
                });
        }

        private static async Task<CallToolResult> HandleEnableAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveBusinessUnit(conn.OrgService, target, payload, out var bu, out var error))
                return error!;

            var buId = bu!.Id;
            var name = bu.GetAttributeValue<string>("name") ?? buId.ToString("D");
            if (!IsDisabled(bu))
            {
                return McpToolResults.Success(
                    $"Business Unit '{name}' ({buId:D}) is already enabled (no changes).",
                    new { action = "enable", status = "no_changes", businessUnitId = buId.ToString("D"), name, isDisabled = false });
            }

            var parentRef = bu.GetAttributeValue<EntityReference>("parentbusinessunitid");
            if (parentRef != null && parentRef.Id != Guid.Empty)
            {
                var parent = TryRetrieveBusinessUnit(conn.OrgService, parentRef.Id);
                if (parent != null && IsDisabled(parent))
                {
                    var parentName = parent.GetAttributeValue<string>("name") ?? parentRef.Id.ToString("D");
                    return McpToolResults.Error(
                        $"Cannot enable Business Unit '{name}' ({buId:D}) while its parent Business Unit '{parentName}' ({parentRef.Id:D}) is disabled.",
                        "Enable the parent Business Unit first.");
                }
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would ENABLE Business Unit '{name}' ({buId:D}).",
                    new { action = "enable", status = "not_executed", businessUnitId = buId.ToString("D"), name, targetIsDisabled = false });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Enable Business Unit \"{name}\" ({buId:D}) in {conn.EnvFolderName}?",
                "confirmEnableBusinessUnit",
                "Yes, enable Business Unit",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Enable Business Unit {name}").ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Enabling Business Unit '{name}'",
                    new { action = "enable", businessUnitId = buId.ToString("D"), name });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, new Entity("businessunit", buId) { ["isdisabled"] = false });
            return McpToolResults.Success(
                $"Enabled Business Unit '{name}' ({buId:D}).",
                new { action = "enable", status = "enabled", businessUnitId = buId.ToString("D"), name, isDisabled = false });
        }

        private static async Task<CallToolResult> HandleDisableAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveBusinessUnit(conn.OrgService, target, payload, out var bu, out var error))
                return error!;

            var buId = bu!.Id;
            var name = bu.GetAttributeValue<string>("name") ?? buId.ToString("D");

            if (IsRoot(bu))
                return McpToolResults.Error(
                    $"Cannot disable the Root Business Unit '{name}' ({buId:D}).",
                    "The Root Business Unit cannot be disabled or deleted.");

            if (IsDisabled(bu))
            {
                return McpToolResults.Success(
                    $"Business Unit '{name}' ({buId:D}) is already disabled (no changes).",
                    new { action = "disable", status = "no_changes", businessUnitId = buId.ToString("D"), name, isDisabled = true });
            }

            var deps = InspectDependencies(conn.OrgService, buId);
            if (deps.ActiveChildBus.Count > 0 || deps.ActiveUsers.Count > 0)
            {
                var reasons = new List<string>();
                if (deps.ActiveChildBus.Count > 0)
                    reasons.Add($"{deps.ActiveChildBus.Count} active child Business Unit(s)");
                if (deps.ActiveUsers.Count > 0)
                    reasons.Add($"{deps.ActiveUsers.Count} active user(s)");

                return McpToolResults.Error(
                    $"Cannot disable Business Unit '{name}' ({buId:D}) while it still has {string.Join(" and ", reasons)}.",
                    "Disable or reparent child Business Units and move or disable active users before disabling this Business Unit.",
                    new
                    {
                        action = "disable",
                        status = "blocked_dependencies",
                        businessUnitId = buId.ToString("D"),
                        name,
                        dependencies = FormatDependencies(deps)
                    });
            }

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (preview || isDryRun)
            {
                var plan = new
                {
                    action = "disable",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    businessUnitId = buId.ToString("D"),
                    name,
                    targetIsDisabled = true,
                    dependencies = FormatDependencies(deps),
                    note = "Disabling is separate from deletion. Verify disabled state before calling action='delete'."
                };
                return isDryRun
                    ? McpToolResults.DryRun($"Would DISABLE Business Unit '{name}' ({buId:D}).", plan)
                    : McpToolResults.Success($"Preview: would DISABLE Business Unit '{name}' ({buId:D}).", plan);
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Disable Business Unit \"{name}\" ({buId:D}) in {conn.EnvFolderName}?\n" +
                $"• Active child BUs: {deps.ActiveChildBus.Count} (total child BUs: {deps.TotalChildBuCount})\n" +
                $"• Active users: {deps.ActiveUsers.Count} (total users: {deps.TotalUserCount})\n" +
                $"• Teams: {deps.TotalTeamCount}, Roles: {deps.RoleCount}\n" +
                "• Disabling is separate from deletion.",
                "confirmDisableBusinessUnit",
                "Yes, disable Business Unit",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Disable Business Unit {name}").ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Disabling Business Unit '{name}'",
                    new
                    {
                        action = "disable",
                        businessUnitId = buId.ToString("D"),
                        name,
                        dependencies = FormatDependencies(deps)
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, new Entity("businessunit", buId) { ["isdisabled"] = true });

            return McpToolResults.Success(
                $"Disabled Business Unit '{name}' ({buId:D}).",
                new
                {
                    action = "disable",
                    status = "disabled",
                    businessUnitId = buId.ToString("D"),
                    name,
                    isDisabled = true,
                    dependencies = FormatDependencies(deps),
                    nextStep = "Confirm disabled state and remove any remaining users/child BUs/teams before calling action='delete'.",
                    steps = new[]
                    {
                        new { step = "validate_not_root", result = "passed" },
                        new { step = "inspect_dependencies", result = "passed" },
                        new { step = "update_isdisabled", result = "disabled" }
                    }
                });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveBusinessUnit(conn.OrgService, target, payload, out var bu, out var error))
                return error!;

            var buId = bu!.Id;
            var name = bu.GetAttributeValue<string>("name") ?? buId.ToString("D");

            if (IsRoot(bu))
                return McpToolResults.Error(
                    $"Cannot delete the Root Business Unit '{name}' ({buId:D}).",
                    "The Root Business Unit cannot be disabled or deleted.");

            if (!IsDisabled(bu))
                return McpToolResults.Error(
                    $"Cannot delete active Business Unit '{name}' ({buId:D}): Business Unit must be disabled first.",
                    "Call manage_admin(resource='business_unit', action='disable') and confirm its disabled state before deleting.",
                    new
                    {
                        action = "delete",
                        status = "blocked_not_disabled",
                        businessUnitId = buId.ToString("D"),
                        name,
                        isDisabled = false
                    });

            var deps = InspectDependencies(conn.OrgService, buId);
            if (deps.TotalChildBuCount > 0 || deps.TotalUserCount > 0 || deps.NonDefaultTeams.Count > 0)
            {
                var blockers = new List<string>();
                if (deps.TotalChildBuCount > 0) blockers.Add($"{deps.TotalChildBuCount} child Business Unit(s)");
                if (deps.TotalUserCount > 0) blockers.Add($"{deps.TotalUserCount} user(s)");
                if (deps.NonDefaultTeams.Count > 0) blockers.Add($"{deps.NonDefaultTeams.Count} non-default team(s)");

                return McpToolResults.Error(
                    $"Cannot delete Business Unit '{name}' ({buId:D}) while dependencies remain: {string.Join(", ", blockers)}.",
                    "Reparent or delete child Business Units, move users to another Business Unit, and remove/reparent non-default teams first.",
                    new
                    {
                        action = "delete",
                        status = "blocked_dependencies",
                        businessUnitId = buId.ToString("D"),
                        name,
                        dependencies = FormatDependencies(deps)
                    });
            }

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (preview || isDryRun)
            {
                var plan = new
                {
                    action = "delete",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    businessUnitId = buId.ToString("D"),
                    name,
                    isDisabled = true,
                    dependencies = FormatDependencies(deps)
                };
                return isDryRun
                    ? McpToolResults.DryRun($"Would DELETE disabled Business Unit '{name}' ({buId:D}).", plan)
                    : McpToolResults.Success($"Preview: would DELETE disabled Business Unit '{name}' ({buId:D}).", plan);
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Delete disabled Business Unit \"{name}\" ({buId:D}) in {conn.EnvFolderName}?\n" +
                "• Dependencies verified: 0 child BUs, 0 users, 0 non-default teams.\n" +
                "• Deleting a Business Unit cannot be undone.",
                "confirmDeleteBusinessUnit",
                "Yes, delete Business Unit",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Delete Business Unit {name}").ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting Business Unit '{name}'",
                    new { action = "delete", businessUnitId = buId.ToString("D"), name });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, "businessunit", buId);

            return McpToolResults.Success(
                $"Deleted Business Unit '{name}' ({buId:D}).",
                new
                {
                    action = "delete",
                    status = "deleted",
                    businessUnitId = buId.ToString("D"),
                    name,
                    steps = new[]
                    {
                        new { step = "validate_not_root_and_disabled", result = "passed" },
                        new { step = "verify_zero_blocking_dependencies", result = "passed" },
                        new { step = "delete_businessunit", result = "deleted" }
                    }
                });
        }

        private static List<string>? DetectCyclePath(Dictionary<Guid, Entity> byId, Guid movingBuId, Guid proposedParentId)
        {
            var path = new List<string>();
            var visited = new HashSet<Guid>();
            var currentId = proposedParentId;

            while (currentId != Guid.Empty)
            {
                if (!byId.TryGetValue(currentId, out var currentBu))
                    break;

                var label = currentBu.GetAttributeValue<string>("name") ?? currentId.ToString("D");
                path.Add(label);

                if (currentId == movingBuId)
                {
                    path.Reverse();
                    var movingLabel = byId[movingBuId].GetAttributeValue<string>("name") ?? movingBuId.ToString("D");
                    path.Add(movingLabel);
                    return path;
                }

                if (!visited.Add(currentId))
                    return path;

                var parentRef = currentBu.GetAttributeValue<EntityReference>("parentbusinessunitid");
                currentId = parentRef?.Id ?? Guid.Empty;
            }

            return null;
        }

        private static List<Entity> LoadAllBusinessUnits(IOrganizationService orgService, CancellationToken cancellationToken)
        {
            var query = new QueryExpression("businessunit")
            {
                ColumnSet = new ColumnSet("businessunitid", "name", "parentbusinessunitid", "isdisabled"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            var all = new List<Entity>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                all.AddRange(page.Entities);
                if (!page.MoreRecords || page.Entities.Count == 0) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return all;
        }

        private sealed record BusinessUnitDependencies(
            List<Entity> ChildBus,
            List<Entity> ActiveChildBus,
            List<Entity> Users,
            List<Entity> ActiveUsers,
            List<Entity> Teams,
            List<Entity> NonDefaultTeams,
            int RoleCount)
        {
            public int TotalChildBuCount => ChildBus.Count;
            public int TotalUserCount => Users.Count;
            public int TotalTeamCount => Teams.Count;
        }

        private static BusinessUnitDependencies InspectDependencies(IOrganizationService orgService, Guid buId)
        {
            var childQuery = new QueryExpression("businessunit") { ColumnSet = new ColumnSet("businessunitid", "name", "isdisabled") };
            childQuery.Criteria.AddCondition("parentbusinessunitid", ConditionOperator.Equal, buId);
            var childBus = orgService.RetrieveMultiple(childQuery)?.Entities?.ToList() ?? [];
            var activeChildBus = childBus.Where(c => !IsDisabled(c)).ToList();

            var userQuery = new QueryExpression("systemuser") { ColumnSet = new ColumnSet("systemuserid", "fullname", "isdisabled") };
            userQuery.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, buId);
            var users = orgService.RetrieveMultiple(userQuery)?.Entities?.ToList() ?? [];
            var activeUsers = users.Where(u => !(u.GetAttributeValue<bool?>("isdisabled") ?? false)).ToList();

            var teamQuery = new QueryExpression("team") { ColumnSet = new ColumnSet("teamid", "name", "isdefault") };
            teamQuery.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, buId);
            var teams = orgService.RetrieveMultiple(teamQuery)?.Entities?.ToList() ?? [];
            var nonDefaultTeams = teams.Where(t => t.GetAttributeValue<bool?>("isdefault") != true).ToList();

            var roleQuery = new QueryExpression("role") { ColumnSet = new ColumnSet("roleid", "name") };
            roleQuery.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, buId);
            var roles = orgService.RetrieveMultiple(roleQuery)?.Entities?.ToList() ?? [];

            return new BusinessUnitDependencies(childBus, activeChildBus, users, activeUsers, teams, nonDefaultTeams, roles.Count);
        }

        private static object FormatDependencies(BusinessUnitDependencies deps) => new
        {
            totalChildBuCount = deps.TotalChildBuCount,
            activeChildBuCount = deps.ActiveChildBus.Count,
            childBusinessUnits = deps.ChildBus.Take(20).Select(c => new
            {
                businessUnitId = c.Id.ToString("D"),
                name = c.GetAttributeValue<string>("name"),
                isDisabled = IsDisabled(c)
            }).ToArray(),
            totalUserCount = deps.TotalUserCount,
            activeUserCount = deps.ActiveUsers.Count,
            users = deps.Users.Take(20).Select(u => new
            {
                userId = u.Id.ToString("D"),
                fullName = u.GetAttributeValue<string>("fullname"),
                isDisabled = u.GetAttributeValue<bool?>("isdisabled") ?? false
            }).ToArray(),
            totalTeamCount = deps.TotalTeamCount,
            nonDefaultTeamCount = deps.NonDefaultTeams.Count,
            nonDefaultTeams = deps.NonDefaultTeams.Take(20).Select(t => new
            {
                teamId = t.Id.ToString("D"),
                name = t.GetAttributeValue<string>("name")
            }).ToArray(),
            roleCount = deps.RoleCount
        };

        private static bool TryResolveBusinessUnitId(string? target, McpPayload payload, out Guid buId, out CallToolResult? error)
        {
            var raw = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetNullableString("business_unit_id")?.Trim();
            if (!Guid.TryParse(raw, out buId) || buId == Guid.Empty)
            {
                error = McpToolResults.Error("target (or payload.business_unit_id) must be a non-empty Business Unit GUID.");
                return false;
            }
            error = null;
            return true;
        }

        private static bool TryResolveBusinessUnit(IOrganizationService orgService, string? target, McpPayload payload, out Entity? bu, out CallToolResult? error)
        {
            bu = null;
            var raw = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetNullableString("business_unit_id")?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = McpToolResults.Error("target (or payload.business_unit_id) is required.");
                return false;
            }

            if (Guid.TryParse(raw, out var buId))
            {
                if (buId == Guid.Empty)
                {
                    error = McpToolResults.Error("target (or payload.business_unit_id) must be a non-empty Business Unit GUID.");
                    return false;
                }
                bu = TryRetrieveBusinessUnit(orgService, buId);
                if (bu == null)
                {
                    error = McpToolResults.Error($"Business Unit '{buId:D}' was not found.");
                    return false;
                }
                error = null;
                return true;
            }

            var query = new QueryExpression("businessunit") { ColumnSet = BusinessUnitColumns(), TopCount = 2 };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, raw);
            var matches = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            if (matches.Count == 0)
            {
                error = McpToolResults.Error($"Business Unit '{raw}' was not found.");
                return false;
            }
            if (matches.Count > 1)
            {
                error = McpToolResults.Error($"Multiple Business Units matched '{raw}'. Pass the exact Business Unit GUID instead.");
                return false;
            }
            bu = matches[0];
            error = null;
            return true;
        }

        private static Entity? TryRetrieveBusinessUnit(IOrganizationService orgService, Guid buId)
        {
            try
            {
                return orgService.Retrieve("businessunit", buId, BusinessUnitColumns());
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }

        private static bool IsRoot(Entity bu) => bu.GetAttributeValue<EntityReference>("parentbusinessunitid") == null;

        private static bool IsDisabled(Entity bu) => bu.GetAttributeValue<bool?>("isdisabled") ?? false;

        private static ColumnSet BusinessUnitColumns() => new(
            "businessunitid", "name", "parentbusinessunitid", "isdisabled",
            "divisionname", "description", "costcenter", "websiteurl", "emailaddress");

        private static object FormatBusinessUnit(Entity e)
        {
            var parent = e.GetAttributeValue<EntityReference>("parentbusinessunitid");
            return new
            {
                businessUnitId = e.Id.ToString("D"),
                name = e.GetAttributeValue<string>("name"),
                isRoot = parent == null,
                parentId = parent?.Id.ToString("D"),
                parentName = parent?.Name,
                isDisabled = IsDisabled(e),
                divisionName = e.GetAttributeValue<string>("divisionname"),
                description = e.GetAttributeValue<string>("description"),
                costCenter = e.GetAttributeValue<string>("costcenter"),
                websiteUrl = e.GetAttributeValue<string>("websiteurl"),
                email = e.GetAttributeValue<string>("emailaddress")
            };
        }
    }
}
