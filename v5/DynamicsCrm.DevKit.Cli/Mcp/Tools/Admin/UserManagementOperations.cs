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
    /// DEVKIT-USERS-001 (L546.1, L546.2): User lifecycle and Business Unit transfer operations
    /// for <c>manage_admin(resource='user')</c>.
    /// </summary>
    internal static class UserManagementOperations
    {
        private const string EntraBoundaryNote =
            "Dataverse user operations are strictly separated from Microsoft Entra ID identity management and M365/Power Platform license assignment. " +
            "Online user enabled/disabled state may be reconciled by Entra ID and license sync.";

        private const string AppUserBoundaryNote =
            "Provisioning creates a Dataverse Application User linked to an existing Microsoft Entra App Registration (applicationid) in the selected Business Unit. " +
            "It does not create or modify Entra ID registrations, does not assign security roles automatically, and role assignment does not change Business Unit. " +
            "For tenant-level provisioning, `pac admin assign-user --application-user` can also be used.";

        internal static readonly string[] AllowedPayloadKeys =
        [
            "user_id",
            "application_id",
            "business_unit_id",
            "first_name",
            "last_name",
            "email",
            "reassign_principal_id",
            "reassign_principal_type",
            "do_not_move_all_records",
            "target_owner_id",
            "target_owner_type",
            "preview",
            "include_disabled",
            "application_users_only",
            "name_filter",
            "max_records"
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
                    "provision_app_user" => await HandleProvisionAppUserAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "enable" => await HandleSetDisabledAsync(conn, target, payload, disable: false, askUser, cancellationToken).ConfigureAwait(false),
                    "disable" => await HandleSetDisabledAsync(conn, target, payload, disable: true, askUser, cancellationToken).ConfigureAwait(false),
                    "move" => await HandleMoveAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "reassign" => await HandleReassignAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='user').",
                        "Valid actions: 'list' (default), 'detail', 'provision_app_user', 'enable', 'disable', 'move', 'reassign'.")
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
            var appUsersOnly = payload.GetBool("application_users_only", false);
            var nameFilter = payload.GetNullableString("name_filter")?.Trim();

            Guid? buFilter = null;
            var rawBu = payload.GetNullableString("business_unit_id")?.Trim();
            if (!string.IsNullOrEmpty(rawBu))
            {
                if (!Guid.TryParse(rawBu, out var parsedBu) || parsedBu == Guid.Empty)
                    return McpToolResults.Error("payload.business_unit_id must be a non-empty Business Unit GUID.");
                buFilter = parsedBu;
            }

            Guid? appIdFilter = null;
            var rawAppId = payload.GetNullableString("application_id")?.Trim();
            if (!string.IsNullOrEmpty(rawAppId))
            {
                if (!Guid.TryParse(rawAppId, out var parsedApp) || parsedApp == Guid.Empty)
                    return McpToolResults.Error("payload.application_id must be a non-empty Application ID GUID.");
                appIdFilter = parsedApp;
            }

            var query = new QueryExpression("systemuser")
            {
                ColumnSet = UserColumns(),
                PageInfo = new PagingInfo { PageNumber = 1, Count = Math.Min(maxRecords, 500) }
            };
            query.AddOrder("fullname", OrderType.Ascending);

            if (!includeDisabled)
                query.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
            if (appUsersOnly)
                query.Criteria.AddCondition("applicationid", ConditionOperator.NotNull);
            if (buFilter.HasValue)
                query.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, buFilter.Value);
            if (appIdFilter.HasValue)
                query.Criteria.AddCondition("applicationid", ConditionOperator.Equal, appIdFilter.Value);
            if (!string.IsNullOrEmpty(nameFilter))
                query.Criteria.AddCondition("fullname", ConditionOperator.Like, $"%{nameFilter}%");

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

            var items = all.Take(maxRecords).Select(FormatUser).ToArray();
            return McpToolResults.Success(
                $"Found {items.Length} user(s){(hasMore || all.Count > maxRecords ? " (more available)" : "")}.",
                new
                {
                    action = "list",
                    totalCount = items.Length,
                    hasMore = hasMore || all.Count > maxRecords,
                    includeDisabled,
                    applicationUsersOnly = appUsersOnly,
                    users = items
                });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? target, McpPayload payload)
        {
            if (!TryResolveUser(orgService, target, payload, out var user, out var error))
                return error!;

            var roles = RetrieveDirectRoles(orgService, user!.Id);
            var fullName = user.GetAttributeValue<string>("fullname") ?? user.Id.ToString("D");

            return McpToolResults.Success(
                $"Read user '{fullName}' ({user.Id:D}) with {roles.Count} direct role(s).",
                new
                {
                    action = "detail",
                    user = FormatUser(user),
                    directRoleCount = roles.Count,
                    directRoles = roles.Select(FormatRole).ToArray(),
                    boundaryNote = EntraBoundaryNote
                });
        }

        private static async Task<CallToolResult> HandleProvisionAppUserAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var rawAppId = !string.IsNullOrWhiteSpace(payload.GetNullableString("application_id"))
                ? payload.GetNullableString("application_id")!.Trim()
                : target?.Trim();

            if (!Guid.TryParse(rawAppId, out var appId) || appId == Guid.Empty)
                return McpToolResults.Error(
                    "payload.application_id (or target) must be a non-empty Microsoft Entra Application (Client) ID GUID.",
                    "Provide the Entra App Registration client ID GUID and payload.business_unit_id.");

            var rawBuId = payload.GetNullableString("business_unit_id")?.Trim();
            if (!Guid.TryParse(rawBuId, out var buId) || buId == Guid.Empty)
                return McpToolResults.Error("payload.business_unit_id must be a non-empty Business Unit GUID.");

            var firstName = payload.GetNullableString("first_name")?.Trim();
            var lastName = payload.GetNullableString("last_name")?.Trim();
            var email = payload.GetNullableString("email")?.Trim();

            // Check duplicate Application User by applicationid
            var existingAppUser = FindUserByApplicationId(conn.OrgService, appId);
            if (existingAppUser != null)
            {
                var existingName = existingAppUser.GetAttributeValue<string>("fullname") ?? existingAppUser.Id.ToString("D");
                var existingBu = existingAppUser.GetAttributeValue<EntityReference>("businessunitid");
                var existingDisabled = existingAppUser.GetAttributeValue<bool?>("isdisabled") ?? false;
                return McpToolResults.Error(
                    $"Application User for application_id '{appId:D}' already exists in Dataverse: '{existingName}' ({existingAppUser.Id:D}, isDisabled={existingDisabled}).",
                    "Do not create a duplicate Application User. Use manage_admin(resource='role', action='assign') to assign roles (note: role assignment does not change Business Unit), or manage_admin(resource='user', action='move') to change Business Unit.",
                    new
                    {
                        action = "provision_app_user",
                        status = "already_exists",
                        existingUserId = existingAppUser.Id.ToString("D"),
                        existingFullName = existingName,
                        existingBusinessUnitId = existingBu?.Id.ToString("D"),
                        existingBusinessUnitName = existingBu?.Name,
                        existingIsDisabled = existingDisabled,
                        applicationId = appId.ToString("D")
                    });
            }

            // Verify target Business Unit exists and is enabled
            var bu = TryRetrieveBusinessUnit(conn.OrgService, buId);
            if (bu == null)
                return McpToolResults.Error($"Business Unit '{buId:D}' was not found.");

            var buName = bu.GetAttributeValue<string>("name") ?? buId.ToString("D");
            if (bu.GetAttributeValue<bool?>("isdisabled") == true)
                return McpToolResults.Error(
                    $"Cannot provision Application User in disabled Business Unit '{buName}' ({buId:D}).",
                    "Choose an enabled Business Unit or enable the Business Unit first.");

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (preview || isDryRun)
            {
                var planData = new
                {
                    action = "provision_app_user",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    applicationId = appId.ToString("D"),
                    businessUnitId = buId.ToString("D"),
                    businessUnitName = buName,
                    firstName,
                    lastName,
                    email,
                    boundaryNote = AppUserBoundaryNote,
                    nextSteps = new[]
                    {
                        "Assign security roles separately via manage_admin(resource='role', action='assign').",
                        "Assigning a role does not change the user's Business Unit."
                    }
                };
                return isDryRun
                    ? McpToolResults.DryRun($"Would PROVISION Application User for app '{appId:D}' in Business Unit '{buName}' ({buId:D}).", planData)
                    : McpToolResults.Success($"Preview: would PROVISION Application User for app '{appId:D}' in Business Unit '{buName}' ({buId:D}).", planData);
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Provision Dataverse Application User in {conn.EnvFolderName}?\n" +
                $"• Application ID: {appId:D}\n" +
                $"• Business Unit: {buName} ({buId:D})\n" +
                "• Note: This only creates the Dataverse systemuser record (no Entra changes, no automatic role assignment).",
                "confirmProvisionAppUser",
                "Yes, provision Application User",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Provision Application User {appId:D}").ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Provisioning Application User '{appId:D}'",
                    new
                    {
                        action = "provision_app_user",
                        applicationId = appId.ToString("D"),
                        businessUnitId = buId.ToString("D"),
                        businessUnitName = buName
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var entity = new Entity("systemuser")
            {
                ["applicationid"] = appId,
                ["businessunitid"] = new EntityReference("businessunit", buId)
            };
            if (!string.IsNullOrWhiteSpace(firstName)) entity["firstname"] = firstName;
            if (!string.IsNullOrWhiteSpace(lastName)) entity["lastname"] = lastName;
            if (!string.IsNullOrWhiteSpace(email)) entity["internalemailaddress"] = email;

            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
            return McpToolResults.Success(
                $"Provisioned Application User '{createdId:D}' for application_id '{appId:D}' in Business Unit '{buName}' ({buId:D}).",
                new
                {
                    action = "provision_app_user",
                    status = "created",
                    userId = createdId.ToString("D"),
                    applicationId = appId.ToString("D"),
                    businessUnitId = buId.ToString("D"),
                    businessUnitName = buName,
                    firstName,
                    lastName,
                    email,
                    boundaryNote = AppUserBoundaryNote,
                    steps = new[]
                    {
                        new { step = "check_duplicate_app_id", result = "passed" },
                        new { step = "verify_business_unit", result = "passed" },
                        new { step = "create_systemuser", result = "created" }
                    }
                });
        }

        private static async Task<CallToolResult> HandleSetDisabledAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            bool disable,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var actionName = disable ? "disable" : "enable";
            if (!TryResolveUser(conn.OrgService, target, payload, out var user, out var error))
                return error!;

            var userId = user!.Id;
            var fullName = user.GetAttributeValue<string>("fullname") ?? userId.ToString("D");
            var currentDisabled = user.GetAttributeValue<bool?>("isdisabled") ?? false;
            var appId = user.GetAttributeValue<Guid?>("applicationid");
            var isAppUser = appId.HasValue && appId.Value != Guid.Empty;

            if (currentDisabled == disable)
            {
                return McpToolResults.Success(
                    $"User '{fullName}' ({userId:D}) is already {(disable ? "disabled" : "enabled")} (no changes).",
                    new
                    {
                        action = actionName,
                        status = "no_changes",
                        userId = userId.ToString("D"),
                        fullName,
                        isDisabled = currentDisabled,
                        isApplicationUser = isAppUser,
                        boundaryNote = EntraBoundaryNote
                    });
            }

            if (disable)
            {
                // Guard 1: Protect the calling user from self-disable
                var who = (WhoAmIResponse)DataverseMutationExecutor.ExecuteReadOnly(conn.OrgService, new WhoAmIRequest());
                if (who.UserId == userId)
                {
                    return McpToolResults.Error(
                        $"Cannot disable the currently authenticated calling user '{fullName}' ({userId:D}).",
                        "Sign in as another System Administrator before disabling this account.",
                        new
                        {
                            action = "disable",
                            status = "blocked_self_disable",
                            userId = userId.ToString("D"),
                            fullName
                        });
                }

                // Guard 2: Protect the last active System Administrator
                var targetRoles = RetrieveDirectRoles(conn.OrgService, userId);
                var requiredAdminRole = (DynamicsCrm.DevKit.Shared.Const.SystemAdministratorRoleName ?? "System Administrator").Trim();
                var targetIsAdmin = targetRoles.Any(r =>
                    string.Equals(r.GetAttributeValue<string>("name")?.Trim(), requiredAdminRole, StringComparison.OrdinalIgnoreCase));

                if (targetIsAdmin)
                {
                    var activeAdminIds = RetrieveActiveSystemAdministratorIds(conn.OrgService, requiredAdminRole);
                    var otherActiveAdmins = activeAdminIds.Where(id => id != userId).ToList();
                    if (otherActiveAdmins.Count == 0)
                    {
                        return McpToolResults.Error(
                            $"Cannot disable '{fullName}' ({userId:D}): this user is the last active '{requiredAdminRole}' in the environment.",
                            $"Assign '{requiredAdminRole}' to another active user before disabling '{fullName}'.",
                            new
                            {
                                action = "disable",
                                status = "blocked_last_admin",
                                userId = userId.ToString("D"),
                                fullName,
                                activeSystemAdminCount = activeAdminIds.Count
                            });
                    }
                }
            }

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (preview || isDryRun)
            {
                var planData = new
                {
                    action = actionName,
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    userId = userId.ToString("D"),
                    fullName,
                    currentIsDisabled = currentDisabled,
                    targetIsDisabled = disable,
                    isApplicationUser = isAppUser,
                    boundaryNote = EntraBoundaryNote
                };
                return isDryRun
                    ? McpToolResults.DryRun($"Would {actionName.ToUpperInvariant()} user '{fullName}' ({userId:D}) in Dataverse (isdisabled={disable}).", planData)
                    : McpToolResults.Success($"Preview: would {actionName.ToUpperInvariant()} user '{fullName}' ({userId:D}) in Dataverse (isdisabled={disable}).", planData);
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"{(disable ? "Disable" : "Enable")} Dataverse user \"{fullName}\" ({userId:D}) in {conn.EnvFolderName}?\n" +
                $"• Change: isdisabled {currentDisabled} → {disable}\n" +
                $"• Boundary: {EntraBoundaryNote}",
                disable ? "confirmDisableUser" : "confirmEnableUser",
                disable ? "Yes, disable user" : "Yes, enable user",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"{actionName} user {fullName}").ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"{(disable ? "Disabling" : "Enabling")} user '{fullName}'",
                    new
                    {
                        action = actionName,
                        userId = userId.ToString("D"),
                        fullName,
                        currentIsDisabled = currentDisabled,
                        targetIsDisabled = disable
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var update = new Entity("systemuser", userId)
            {
                ["isdisabled"] = disable
            };
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            return McpToolResults.Success(
                $"{(disable ? "Disabled" : "Enabled")} user '{fullName}' ({userId:D}) in Dataverse (isdisabled={disable}).",
                new
                {
                    action = actionName,
                    status = "updated",
                    userId = userId.ToString("D"),
                    fullName,
                    previousIsDisabled = currentDisabled,
                    isDisabled = disable,
                    isApplicationUser = isAppUser,
                    boundaryNote = EntraBoundaryNote,
                    steps = new[]
                    {
                        new { step = "validate_user_and_guards", result = "passed" },
                        new { step = "update_isdisabled", result = "updated" }
                    }
                });
        }

        private static async Task<CallToolResult> HandleMoveAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveUser(conn.OrgService, target, payload, out var user, out var error))
                return error!;

            var rawTargetBu = payload.GetNullableString("business_unit_id")?.Trim();
            if (!Guid.TryParse(rawTargetBu, out var targetBuId) || targetBuId == Guid.Empty)
                return McpToolResults.Error("payload.business_unit_id must be a non-empty target Business Unit GUID for user move.");

            var userId = user!.Id;
            var fullName = user.GetAttributeValue<string>("fullname") ?? userId.ToString("D");
            var sourceBuRef = user.GetAttributeValue<EntityReference>("businessunitid");
            var sourceBuId = sourceBuRef?.Id ?? Guid.Empty;
            var sourceBuName = sourceBuRef?.Name ?? (sourceBuId != Guid.Empty ? sourceBuId.ToString("D") : "(unknown)");

            if (sourceBuId == targetBuId)
                return McpToolResults.Error(
                    $"User '{fullName}' ({userId:D}) is already in Business Unit '{sourceBuName}' ({targetBuId:D}).");

            var targetBu = TryRetrieveBusinessUnit(conn.OrgService, targetBuId);
            if (targetBu == null)
                return McpToolResults.Error($"Target Business Unit '{targetBuId:D}' was not found.");

            var targetBuName = targetBu.GetAttributeValue<string>("name") ?? targetBuId.ToString("D");
            if (targetBu.GetAttributeValue<bool?>("isdisabled") == true)
                return McpToolResults.Error(
                    $"Cannot move user '{fullName}' to disabled Business Unit '{targetBuName}' ({targetBuId:D}).",
                    "Enable the target Business Unit first or choose an enabled Business Unit.");

            // Resolve ReassignPrincipal (required by SetBusinessSystemUserRequest; defaults to the user)
            var reassignPrincipalId = userId;
            var rawPrincipalId = payload.GetNullableString("reassign_principal_id")?.Trim();
            if (!string.IsNullOrEmpty(rawPrincipalId))
            {
                if (!Guid.TryParse(rawPrincipalId, out reassignPrincipalId) || reassignPrincipalId == Guid.Empty)
                    return McpToolResults.Error("payload.reassign_principal_id must be a non-empty GUID.");
            }

            var reassignPrincipalType = (payload.GetNullableString("reassign_principal_type")?.Trim() ?? "systemuser").ToLowerInvariant();
            if (reassignPrincipalType is not ("systemuser" or "team"))
                return McpToolResults.Error($"Invalid payload.reassign_principal_type '{reassignPrincipalType}'.", "Valid values: 'systemuser' (default) or 'team'.");

            var doNotMoveAllRecords = payload.GetBool("do_not_move_all_records", false);

            // Inspect current direct roles to produce a role impact plan before any write
            var directRoles = RetrieveDirectRoles(conn.OrgService, userId);
            var roleImpact = directRoles.Select(r =>
            {
                var rBu = r.GetAttributeValue<EntityReference>("businessunitid");
                return new
                {
                    roleId = r.Id.ToString("D"),
                    name = r.GetAttributeValue<string>("name"),
                    businessUnitId = rBu?.Id.ToString("D"),
                    businessUnitName = rBu?.Name,
                    impact = "Business Unit change in Dataverse removes legacy BU-scoped direct roles; verify and re-assign required roles in target Business Unit after moving."
                };
            }).ToArray();

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (preview || isDryRun)
            {
                var plan = new
                {
                    action = "move",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    userId = userId.ToString("D"),
                    fullName,
                    sourceBusinessUnit = new { id = sourceBuId.ToString("D"), name = sourceBuName },
                    targetBusinessUnit = new { id = targetBuId.ToString("D"), name = targetBuName },
                    reassignPrincipal = new { id = reassignPrincipalId.ToString("D"), logicalName = reassignPrincipalType },
                    doNotMoveAllRecords,
                    affectedRoleCount = roleImpact.Length,
                    directRolesAffected = roleImpact,
                    reassignedObjectsAutomatically = false,
                    note = "Moving a user executes SetBusinessSystemUser only. ReassignObjectsSystemUser is NOT run automatically; call action='reassign' separately if you need to reassign owned records."
                };
                return isDryRun
                    ? McpToolResults.DryRun(
                        $"Would MOVE user '{fullName}' ({userId:D}) from BU '{sourceBuName}' to '{targetBuName}' ({roleImpact.Length} direct role(s) impacted).",
                        plan)
                    : McpToolResults.Success(
                        $"Preview: would MOVE user '{fullName}' ({userId:D}) from BU '{sourceBuName}' to '{targetBuName}' ({roleImpact.Length} direct role(s) impacted).",
                        plan);
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Move user \"{fullName}\" ({userId:D}) to Business Unit \"{targetBuName}\" in {conn.EnvFolderName}?\n" +
                $"• Source BU: {sourceBuName} ({sourceBuId:D})\n" +
                $"• Target BU: {targetBuName} ({targetBuId:D})\n" +
                $"• Direct roles impacted: {roleImpact.Length}\n" +
                $"• DoNotMoveAllRecords: {doNotMoveAllRecords}\n" +
                "• Note: ReassignObjectsSystemUser will NOT be executed automatically.",
                "confirmMoveUserBusinessUnit",
                "Yes, move user Business Unit",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Move user {fullName} to BU {targetBuName}").ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Moving user '{fullName}' to Business Unit '{targetBuName}'",
                    new
                    {
                        action = "move",
                        userId = userId.ToString("D"),
                        fullName,
                        sourceBusinessUnitId = sourceBuId.ToString("D"),
                        targetBusinessUnitId = targetBuId.ToString("D"),
                        affectedRoleCount = roleImpact.Length
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var request = new SetBusinessSystemUserRequest
            {
                UserId = userId,
                BusinessId = targetBuId,
                ReassignPrincipal = new EntityReference(reassignPrincipalType, reassignPrincipalId),
                DoNotMoveAllRecords = doNotMoveAllRecords
            };
            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, request);

            return McpToolResults.Success(
                $"Moved user '{fullName}' ({userId:D}) from Business Unit '{sourceBuName}' to '{targetBuName}'. {roleImpact.Length} direct role(s) impacted.",
                new
                {
                    action = "move",
                    status = "moved",
                    userId = userId.ToString("D"),
                    fullName,
                    sourceBusinessUnit = new { id = sourceBuId.ToString("D"), name = sourceBuName },
                    targetBusinessUnit = new { id = targetBuId.ToString("D"), name = targetBuName },
                    reassignPrincipal = new { id = reassignPrincipalId.ToString("D"), logicalName = reassignPrincipalType },
                    doNotMoveAllRecords,
                    affectedRoleCount = roleImpact.Length,
                    directRolesAffected = roleImpact,
                    reassignedObjectsAutomatically = false,
                    steps = new[]
                    {
                        new { step = "validate_user_and_business_units", result = "passed" },
                        new { step = "compute_role_impact", result = $"{roleImpact.Length} role(s) inspected" },
                        new { step = "execute_set_business_system_user", result = "completed" }
                    }
                });
        }

        private static async Task<CallToolResult> HandleReassignAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveUser(conn.OrgService, target, payload, out var sourceUser, out var error))
                return error!;

            var rawTargetOwnerId = payload.GetNullableString("target_owner_id")?.Trim();
            if (!Guid.TryParse(rawTargetOwnerId, out var targetOwnerId) || targetOwnerId == Guid.Empty)
                return McpToolResults.Error("payload.target_owner_id must be a non-empty User or Team GUID for reassign.");

            var targetOwnerType = (payload.GetNullableString("target_owner_type")?.Trim() ?? "systemuser").ToLowerInvariant();
            if (targetOwnerType is not ("systemuser" or "team"))
                return McpToolResults.Error($"Invalid payload.target_owner_type '{targetOwnerType}'.", "Valid values: 'systemuser' (default) or 'team'.");

            var sourceUserId = sourceUser!.Id;
            var sourceName = sourceUser.GetAttributeValue<string>("fullname") ?? sourceUserId.ToString("D");

            if (targetOwnerType == "systemuser" && targetOwnerId == sourceUserId)
                return McpToolResults.Error("Source user and target_owner_id cannot be the same user.");

            string targetOwnerName;
            if (targetOwnerType == "systemuser")
            {
                var targetUser = TryRetrieveUser(conn.OrgService, targetOwnerId);
                if (targetUser == null)
                    return McpToolResults.Error($"Target owner user '{targetOwnerId:D}' was not found.");
                targetOwnerName = targetUser.GetAttributeValue<string>("fullname") ?? targetOwnerId.ToString("D");
                if (targetUser.GetAttributeValue<bool?>("isdisabled") == true)
                    return McpToolResults.Error(
                        $"Cannot reassign records to disabled user '{targetOwnerName}' ({targetOwnerId:D}).",
                        "Choose an active user or team as target_owner_id.");
            }
            else
            {
                var targetTeam = TryRetrieveTeam(conn.OrgService, targetOwnerId);
                if (targetTeam == null)
                    return McpToolResults.Error($"Target owner team '{targetOwnerId:D}' was not found.");
                targetOwnerName = targetTeam.GetAttributeValue<string>("name") ?? targetOwnerId.ToString("D");
            }

            const string scopeWarning =
                "ReassignObjectsSystemUser reassigns ALL applicable records owned by the source user across the organization. " +
                "This Dataverse message does not accept a table or record filter.";

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (preview || isDryRun)
            {
                var plan = new
                {
                    action = "reassign",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    sourceUser = new { id = sourceUserId.ToString("D"), fullName = sourceName },
                    targetOwner = new { id = targetOwnerId.ToString("D"), logicalName = targetOwnerType, name = targetOwnerName },
                    scope = "all_applicable_records_unfiltered",
                    warning = scopeWarning
                };
                return isDryRun
                    ? McpToolResults.DryRun(
                        $"Would REASSIGN all applicable records from '{sourceName}' ({sourceUserId:D}) to {targetOwnerType} '{targetOwnerName}' ({targetOwnerId:D}).",
                        plan)
                    : McpToolResults.Success(
                        $"Preview: would REASSIGN all applicable records from '{sourceName}' ({sourceUserId:D}) to {targetOwnerType} '{targetOwnerName}' ({targetOwnerId:D}).",
                        plan);
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Reassign ALL applicable records owned by \"{sourceName}\" ({sourceUserId:D}) in {conn.EnvFolderName}?\n" +
                $"• Target owner: {targetOwnerName} ({targetOwnerType}, {targetOwnerId:D})\n" +
                $"• Scope: {scopeWarning}",
                "confirmReassignUserObjects",
                "Yes, reassign all applicable records",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Reassign records from {sourceName} to {targetOwnerName}").ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Reassigning records from '{sourceName}' to '{targetOwnerName}'",
                    new
                    {
                        action = "reassign",
                        sourceUserId = sourceUserId.ToString("D"),
                        targetOwnerId = targetOwnerId.ToString("D"),
                        targetOwnerType
                    });

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new ReassignObjectsSystemUserRequest
                {
                    UserId = sourceUserId,
                    ReassignPrincipal = new EntityReference(targetOwnerType, targetOwnerId)
                });
            }
            catch (FaultException<OrganizationServiceFault> fex)
            {
                var errorCode = fex.Detail != null ? $"0x{fex.Detail.ErrorCode:X8}" : "unknown";
                return McpToolResults.Error(
                    $"ReassignObjectsSystemUser failed mid-flight ({errorCode}): {fex.Message}",
                    "Some records may have been reassigned before Dataverse aborted the operation. Inspect remaining ownership and resolve the blocking record/privilege before retrying.",
                    new
                    {
                        action = "reassign",
                        status = "failed_mid_flight",
                        sourceUserId = sourceUserId.ToString("D"),
                        targetOwnerId = targetOwnerId.ToString("D"),
                        targetOwnerType,
                        errorCode,
                        faultMessage = fex.Message
                    });
            }

            return McpToolResults.Success(
                $"Reassigned all applicable records from '{sourceName}' ({sourceUserId:D}) to {targetOwnerType} '{targetOwnerName}' ({targetOwnerId:D}).",
                new
                {
                    action = "reassign",
                    status = "reassigned",
                    sourceUser = new { id = sourceUserId.ToString("D"), fullName = sourceName },
                    targetOwner = new { id = targetOwnerId.ToString("D"), logicalName = targetOwnerType, name = targetOwnerName },
                    scope = "all_applicable_records_unfiltered",
                    warning = scopeWarning,
                    steps = new[]
                    {
                        new { step = "validate_source_and_target_owner", result = "passed" },
                        new { step = "execute_reassign_objects_system_user", result = "completed" }
                    }
                });
        }

        private static bool TryResolveUser(IOrganizationService orgService, string? target, McpPayload payload, out Entity? user, out CallToolResult? error)
        {
            user = null;
            var raw = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetNullableString("user_id")?.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = McpToolResults.Error("target (or payload.user_id) is required.");
                return false;
            }

            if (Guid.TryParse(raw, out var userId))
            {
                if (userId == Guid.Empty)
                {
                    error = McpToolResults.Error("target (or payload.user_id) must be a non-empty User GUID.");
                    return false;
                }
                user = TryRetrieveUser(orgService, userId);
                if (user == null)
                {
                    error = McpToolResults.Error($"User '{userId:D}' was not found.");
                    return false;
                }
                error = null;
                return true;
            }

            var query = new QueryExpression("systemuser") { ColumnSet = UserColumns(), TopCount = 2 };
            query.Criteria.FilterOperator = LogicalOperator.Or;
            query.Criteria.AddCondition("domainname", ConditionOperator.Equal, raw);
            query.Criteria.AddCondition("internalemailaddress", ConditionOperator.Equal, raw);
            var matches = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            if (matches.Count == 0)
            {
                error = McpToolResults.Error($"User '{raw}' was not found.");
                return false;
            }
            if (matches.Count > 1)
            {
                error = McpToolResults.Error($"Multiple users matched '{raw}'. Pass the exact systemuser GUID instead.");
                return false;
            }
            user = matches[0];
            error = null;
            return true;
        }

        private static Entity? TryRetrieveUser(IOrganizationService orgService, Guid userId)
        {
            try
            {
                return orgService.Retrieve("systemuser", userId, UserColumns());
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }

        private static Entity? FindUserByApplicationId(IOrganizationService orgService, Guid applicationId)
        {
            var query = new QueryExpression("systemuser") { ColumnSet = UserColumns(), TopCount = 1 };
            query.Criteria.AddCondition("applicationid", ConditionOperator.Equal, applicationId);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static Entity? TryRetrieveBusinessUnit(IOrganizationService orgService, Guid buId)
        {
            try
            {
                return orgService.Retrieve("businessunit", buId, new ColumnSet("businessunitid", "name", "parentbusinessunitid", "isdisabled"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }

        private static Entity? TryRetrieveTeam(IOrganizationService orgService, Guid teamId)
        {
            try
            {
                return orgService.Retrieve("team", teamId, new ColumnSet("teamid", "name", "teamtype", "businessunitid"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }

        private static List<Entity> RetrieveDirectRoles(IOrganizationService orgService, Guid userId)
        {
            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet("roleid", "name", "businessunitid", "parentrootroleid")
            };
            var link = query.AddLink("systemuserroles", "roleid", "roleid");
            link.LinkCriteria.AddCondition("systemuserid", ConditionOperator.Equal, userId);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
        }

        private static List<Guid> RetrieveActiveSystemAdministratorIds(IOrganizationService orgService, string adminRoleName)
        {
            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("systemuserid"),
                Distinct = true
            };
            query.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
            var userRoleLink = query.AddLink("systemuserroles", "systemuserid", "systemuserid");
            var roleLink = userRoleLink.AddLink("role", "roleid", "roleid");
            roleLink.LinkCriteria.AddCondition("name", ConditionOperator.Equal, adminRoleName);
            return orgService.RetrieveMultiple(query)?.Entities?
                .Select(e => e.Id)
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToList() ?? [];
        }

        private static ColumnSet UserColumns() => new(
            "systemuserid", "fullname", "firstname", "lastname", "domainname",
            "internalemailaddress", "applicationid", "azureactivedirectoryobjectid",
            "isdisabled", "businessunitid", "accessmode", "caltype");

        private static object FormatUser(Entity e)
        {
            var bu = e.GetAttributeValue<EntityReference>("businessunitid");
            var appId = e.GetAttributeValue<Guid?>("applicationid");
            var aadId = e.GetAttributeValue<Guid?>("azureactivedirectoryobjectid");
            return new
            {
                userId = e.Id.ToString("D"),
                fullName = e.GetAttributeValue<string>("fullname"),
                firstName = e.GetAttributeValue<string>("firstname"),
                lastName = e.GetAttributeValue<string>("lastname"),
                domainName = e.GetAttributeValue<string>("domainname"),
                email = e.GetAttributeValue<string>("internalemailaddress"),
                applicationId = appId.HasValue && appId.Value != Guid.Empty ? appId.Value.ToString("D") : null,
                isApplicationUser = appId.HasValue && appId.Value != Guid.Empty,
                aadObjectId = aadId.HasValue && aadId.Value != Guid.Empty ? aadId.Value.ToString("D") : null,
                isDisabled = e.GetAttributeValue<bool?>("isdisabled") ?? false,
                businessUnitId = bu?.Id.ToString("D"),
                businessUnitName = bu?.Name,
                accessMode = e.GetAttributeValue<OptionSetValue>("accessmode")?.Value,
                calType = e.GetAttributeValue<OptionSetValue>("caltype")?.Value
            };
        }

        private static object FormatRole(Entity r)
        {
            var bu = r.GetAttributeValue<EntityReference>("businessunitid");
            return new
            {
                roleId = r.Id.ToString("D"),
                name = r.GetAttributeValue<string>("name"),
                businessUnitId = bu?.Id.ToString("D"),
                businessUnitName = bu?.Name
            };
        }
    }
}
