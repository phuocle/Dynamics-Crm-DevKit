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

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard
{
    internal static class PersonalDashboardOperations
    {
        private const int PersonalDashboardType = ManageDashboardTool.StandardDashboardType;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string normalizedAction,
            string kind,
            string? id,
            string? name,
            string? solutionName,
            McpPayload payload,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
        {
            if (kind == "powerbi")
                return BuildPersonalPowerBiBlockedError();

            if (kind is "interactive_multi" or "interactive_single")
                return McpToolResults.Error(
                    $"Personal dashboards (payload.scope='personal') only support standard dashboards (type=0, payload.kind='standard'), not '{kind}'.",
                    "Omit payload.kind or pass payload.kind='standard' (or 'all' for list) when payload.scope='personal'.");

            return normalizedAction switch
            {
                "list" => HandleList(connection.OrgService, kind, name, payload.GetBool("include_formxml", false)),
                "detail" => HandleDetail(connection.OrgService, id, name, payload.GetBool("include_formxml", true)),
                "create" => HandleCreate(connection, name, solutionName, payload),
                "update" => await HandleUpdateAsync(connection, id, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                "rename" => HandleRename(connection, id, name),
                "set_default" => McpToolResults.Error(
                    "Action 'set_default' is not supported for personal dashboards (payload.scope='personal').",
                    "Personal dashboards (userform) do not support systemform.isdefault. Use payload.scope='system' to set a default system dashboard."),
                "delete" => await HandleDeleteAsync(connection, id, resolveWorkspace, askUser, cancellationToken).ConfigureAwait(false),
                "undo" => await HandleUndoAsync(connection, id, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                "get_roles" or "set_roles" => DashboardSecurityRoles.BuildPersonalUnsupportedResult(normalizedAction),
                _ => McpToolResults.Error(
                    $"Invalid personal dashboard action '{normalizedAction}'.",
                    "Valid actions for payload.scope='personal': list, detail, create, update, rename, delete, undo.")
            };
        }

        internal static CallToolResult BuildPersonalPowerBiBlockedError() =>
            McpToolResults.Error(
                "Power BI dashboards (payload.kind='powerbi') are not supported for personal dashboards (payload.scope='personal').",
                "Personal dashboards (userform) only support standard dashboards (type=0, payload.kind='standard'). Create or edit Power BI dashboards in Power Apps maker portal (make.powerapps.com).",
                details: new { scope = "personal", kind = "powerbi", status = "unsupported" });

        private static CallToolResult HandleList(IOrganizationService orgService, string kind, string? name, bool includeFormXml)
        {
            var cols = new List<string> { "userformid", "name", "description", "type", "ownerid" };
            if (includeFormXml) cols.Add("formxml");

            var query = new QueryExpression("userform") { ColumnSet = new ColumnSet(cols.ToArray()) };
            query.Criteria.AddCondition("type", ConditionOperator.Equal, PersonalDashboardType);
            if (!string.IsNullOrWhiteSpace(name))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{name.Trim()}%");
            query.AddOrder("name", OrderType.Ascending);

            var entities = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            var dashboards = entities.Select(e => DescribePersonalDashboard(e, includeFormXml)).ToList();
            return McpToolResults.Success(
                $"Found {dashboards.Count} personal dashboard(s) (scope='personal').",
                new { action = "list", scope = "personal", kind, totalCount = dashboards.Count, dashboards });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? id, string? name, bool includeFormXml)
        {
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("id (GUID) or name is required for personal dashboard detail.");

            var query = new QueryExpression("userform")
            {
                ColumnSet = new ColumnSet("userformid", "name", "description", "type", "ownerid", "formxml"),
                TopCount = 2
            };
            query.Criteria.AddCondition("type", ConditionOperator.Equal, PersonalDashboardType);
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out var guid) || guid == Guid.Empty)
                    return McpToolResults.Error($"'{id}' is not a valid GUID.");
                query.Criteria.AddCondition("userformid", ConditionOperator.Equal, guid);
            }
            else
            {
                query.Criteria.AddCondition("name", ConditionOperator.Equal, name!.Trim());
            }

            var entities = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            if (entities.Count == 0)
                return McpToolResults.Error($"Personal dashboard '{id ?? name}' not found.");
            if (entities.Count > 1)
                return McpToolResults.Error($"Multiple personal dashboards match '{name}'. Pass the exact GUID in id.");

            var d = entities[0];
            return McpToolResults.Success(
                $"Personal dashboard '{d.GetAttributeValue<string>("name")}' ({d.Id:D}).",
                new { action = "detail", scope = "personal", dashboard = DescribePersonalDashboard(d, includeFormXml) });
        }

        private static CallToolResult HandleCreate(ConnectionBundle connection, string? name, string? solutionName, McpPayload payload)
        {
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("name is required for personal dashboard create.");
            if (!string.IsNullOrWhiteSpace(solutionName))
                return McpToolResults.Error("solution_name is not supported for personal dashboards (userform).");

            var rawXml = payload.GetNullableString("formxml");
            var formXml = !string.IsNullOrWhiteSpace(rawXml)
                ? ManageDashboardTool.ResolveFormXmlInput(rawXml!)
                : DashboardXmlBuilder.Build(
                    payload.GetNullableString("layout") ?? "2_column_regular",
                    payload.GetJsonElement("tiles"),
                    "standard");

            var description = payload.GetNullableString("description");
            var trimmedName = name.Trim();

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would create personal dashboard '{trimmedName}' (userform, type={PersonalDashboardType}).",
                    new { action = "create", scope = "personal", status = "not_executed", kind = "standard", name = trimmedName, description, formType = PersonalDashboardType, formXml });

            var entity = new Entity("userform")
            {
                ["name"] = trimmedName,
                ["type"] = new OptionSetValue(PersonalDashboardType),
                ["formxml"] = formXml
            };
            if (description != null)
                entity["description"] = description;

            var newId = DataverseMutationExecutor.Create(connection.Context, connection.OrgService, entity);
            return McpToolResults.Success(
                $"Created personal dashboard '{trimmedName}' ({newId:D}).",
                new { action = "create", scope = "personal", status = "created", dashboardId = newId, name = trimmedName, kind = "standard", formType = PersonalDashboardType });
        }

        private static async Task<CallToolResult> HandleUpdateAsync(
            ConnectionBundle connection,
            string? id,
            string? solutionName,
            McpPayload payload,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty personal dashboard GUID) is required for personal dashboard update.");
            if (!string.IsNullOrWhiteSpace(solutionName))
                return McpToolResults.Error("solution_name is not supported for personal dashboards (userform).");

            var existing = RetrievePersonalDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Personal dashboard '{dashboardId:D}' not found.");

            var existingName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");

            var rawXml = payload.GetNullableString("formxml");
            string? newXml = null;
            if (!string.IsNullOrWhiteSpace(rawXml))
            {
                newXml = ManageDashboardTool.ResolveFormXmlInput(rawXml!);
            }
            else if (payload.HasKey("layout") || payload.HasKey("tiles"))
            {
                newXml = DashboardXmlBuilder.Build(
                    payload.GetNullableString("layout") ?? "2_column_regular",
                    payload.GetJsonElement("tiles"),
                    "standard");
            }

            var hasDescription = payload.HasKey("description");
            var description = hasDescription ? (payload.GetNullableString("description") ?? "") : null;

            if (newXml == null && !hasDescription)
                return McpToolResults.Error("Personal dashboard update requires payload.formxml, payload.layout / payload.tiles, or payload.description.");

            if (CheckPrincipalAccess(orgService, existing, AccessRights.WriteAccess, "update") is { } accessError)
                return accessError;

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would update personal dashboard '{existingName}' ({dashboardId:D}).",
                    new { action = "update", scope = "personal", status = "not_executed", dashboardId, name = existingName, formXml = newXml, description });

            var workspace = await resolveWorkspace().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var backupPath = WritePersonalDashboardEnvelopeBackup(workspace, connection, existing, "update");

            var updateEntity = new Entity("userform", dashboardId);
            if (newXml != null)
                updateEntity["formxml"] = newXml;
            if (hasDescription)
                updateEntity["description"] = description;

            DataverseMutationExecutor.Update(connection.Context, orgService, updateEntity);
            return McpToolResults.Success(
                $"Updated personal dashboard '{existingName}' ({dashboardId:D}).",
                new { action = "update", scope = "personal", status = "updated", dashboardId, name = existingName, backupPath });
        }

        private static CallToolResult HandleRename(ConnectionBundle connection, string? id, string? name)
        {
            var orgService = connection.OrgService;
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty personal dashboard GUID) is required for personal dashboard rename.");
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("name (new dashboard name) is required for personal dashboard rename.");

            var existing = RetrievePersonalDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Personal dashboard '{dashboardId:D}' not found.");

            var oldName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            if (CheckPrincipalAccess(orgService, existing, AccessRights.WriteAccess, "rename") is { } accessError)
                return accessError;

            var trimmedName = name.Trim();
            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would rename personal dashboard '{oldName}' ({dashboardId:D}) to '{trimmedName}'.",
                    new { action = "rename", scope = "personal", status = "not_executed", dashboardId, oldName, newName = trimmedName });

            DataverseMutationExecutor.Update(connection.Context, orgService, new Entity("userform", dashboardId) { ["name"] = trimmedName });
            return McpToolResults.Success(
                $"Renamed personal dashboard '{oldName}' → '{trimmedName}' ({dashboardId:D}).",
                new { action = "rename", scope = "personal", status = "renamed", dashboardId, oldName, newName = trimmedName });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle connection,
            string? id,
            Func<Task<string>> resolveWorkspace,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty personal dashboard GUID) is required for personal dashboard delete.");

            var existing = RetrievePersonalDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Personal dashboard '{dashboardId:D}' not found.");

            var existingName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            if (CheckPrincipalAccess(orgService, existing, AccessRights.DeleteAccess, "delete") is { } accessError)
                return accessError;

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would back up and delete personal dashboard '{existingName}' ({dashboardId:D}).",
                    new { action = "delete", scope = "personal", status = "not_executed", dashboardId, name = existingName });

            var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser, connection.Context.BypassElicitation,
                $"Delete personal dashboard \"{existingName}\" in {envName}?\n" +
                "Backup saved automatically.",
                "confirmDeletePersonalDashboard",
                "Yes, delete personal dashboard",
                $"Deleting personal dashboard '{existingName}' ({dashboardId:D})",
                cancelledResult: new { action = "delete", scope = "personal", status = "not_confirmed", dashboardId, name = existingName },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 20, $"Backing up personal dashboard '{existingName}'...", cancellationToken).ConfigureAwait(false);
            var workspace = await resolveWorkspace().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var backupPath = WritePersonalDashboardEnvelopeBackup(workspace, connection, existing, "delete");

            await McpDeletePipeline.ReportStageAsync(reporter, 60, $"Deleting personal dashboard '{existingName}'...", cancellationToken).ConfigureAwait(false);
            DataverseMutationExecutor.Delete(connection.Context, orgService, "userform", dashboardId);
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted personal dashboard '{existingName}'.", cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Deleted personal dashboard '{existingName}' ({dashboardId:D}).",
                new { action = "delete", scope = "personal", status = "deleted", dashboardId, name = existingName, backupPath });
        }

        internal static async Task<CallToolResult> HandleUndoAsync(
            ConnectionBundle connection,
            string? id,
            string? solutionName,
            McpPayload payload,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (!string.IsNullOrWhiteSpace(solutionName))
                return McpToolResults.Error("solution_name is not supported for personal dashboards (userform).");

            Guid requestedId = Guid.Empty;
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out requestedId) || requestedId == Guid.Empty)
                    return McpToolResults.Error("id must be a non-empty personal dashboard GUID when provided for undo.");
            }

            var backupPathInput = payload.GetNullableString("backup_path");
            var workspace = await resolveWorkspace().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                workspace,
                expectedResource: "dashboard",
                currentEnvironmentHost: connection.EnvironmentHost);
            if (loadError != null)
                return loadError;

            var data = loaded!.Envelope.Data;
            var backupScope = (McpUndoPipeline.GetString(data, "scope") ?? "system").Trim().ToLowerInvariant();
            if (backupScope != "personal")
                return McpToolResults.Error(
                    $"Backup file '{loaded.ResolvedPath}' is for a '{backupScope}' dashboard, not a personal dashboard.",
                    "Omit payload.scope or pass payload.scope='system' to restore a system dashboard backup.");

            var kind = McpUndoPipeline.GetString(data, "kind");
            var backupType = McpUndoPipeline.GetInt(data, "type") ?? PersonalDashboardType;
            if (string.Equals(kind, "powerbi", StringComparison.OrdinalIgnoreCase) || backupType == ManageDashboardTool.PowerBiDashboardType)
                return BuildPersonalPowerBiBlockedError();

            var backupDashboardId = McpUndoPipeline.GetGuid(data, "dashboardId") ?? Guid.Empty;
            if (requestedId != Guid.Empty && backupDashboardId != Guid.Empty && requestedId != backupDashboardId)
                return McpToolResults.Error(
                    $"Backup file belongs to personal dashboard '{backupDashboardId:D}', not '{requestedId:D}'.",
                    "Pass the backup_path created for the target personal dashboard.");

            var dashboardId = requestedId != Guid.Empty ? requestedId : backupDashboardId;
            if (dashboardId == Guid.Empty)
                return McpToolResults.Error("Personal dashboard GUID could not be resolved from id or backup file.");

            var xml = McpUndoPipeline.GetString(data, "formxml", "formXml");
            if (string.IsNullOrWhiteSpace(xml))
                return McpToolResults.Error($"Personal dashboard backup '{loaded.ResolvedPath}' does not contain formxml.");

            var backupName = McpUndoPipeline.GetString(data, "name") ?? "Restored Personal Dashboard";
            var backupDescription = McpUndoPipeline.GetString(data, "description");

            var existing = RetrievePersonalDashboardById(orgService, dashboardId);
            if (existing != null)
            {
                if (CheckPrincipalAccess(orgService, existing, AccessRights.WriteAccess, "undo") is { } accessError)
                    return accessError;

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would UNDO personal dashboard '{backupName}' ({dashboardId:D}) from '{loaded.ResolvedPath}'.",
                        new { action = "undo", scope = "personal", status = "not_executed", dashboardId, name = backupName, backupPath = loaded.ResolvedPath });

                var preUndoBackup = WritePersonalDashboardEnvelopeBackup(workspace, connection, existing, "pre_undo");
                var updateEntity = new Entity("userform", dashboardId)
                {
                    ["name"] = backupName,
                    ["formxml"] = xml
                };
                if (backupDescription != null)
                    updateEntity["description"] = backupDescription;

                DataverseMutationExecutor.Update(connection.Context, orgService, updateEntity);
                return McpToolResults.Success(
                    $"Undid personal dashboard '{backupName}' ({dashboardId:D}) from '{loaded.ResolvedPath}'.",
                    new { action = "undo", scope = "personal", status = "undone", dashboardId, name = backupName, backupPath = preUndoBackup, restoredFromBackup = loaded.ResolvedPath });
            }

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would UNDO delete (re-create) personal dashboard '{backupName}' ({dashboardId:D}) from '{loaded.ResolvedPath}'.",
                    new { action = "undo", scope = "personal", status = "not_executed", dashboardId, name = backupName, backupPath = loaded.ResolvedPath });

            var createEntity = new Entity("userform")
            {
                ["name"] = backupName,
                ["type"] = new OptionSetValue(PersonalDashboardType),
                ["formxml"] = xml
            };
            if (backupDescription != null)
                createEntity["description"] = backupDescription;

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                connection.Context, orgService, createEntity, dashboardId,
                out var reusedOriginalGuid, out var fallbackWarning);

            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdId:D}) preserved"
                : $"assigned NEW ID ({createdId:D}; original {dashboardId:D} fallback)";
            return McpToolResults.Success(
                $"Undid delete — re-created personal dashboard '{backupName}' ({guidSummary}) from '{loaded.ResolvedPath}'.",
                new
                {
                    action = "undo",
                    scope = "personal",
                    status = "undone",
                    dashboardId = createdId,
                    originalDashboardId = dashboardId,
                    reusedOriginalGuid,
                    fallbackWarning,
                    name = backupName,
                    restoredFromBackup = loaded.ResolvedPath
                });
        }

        private static Entity? RetrievePersonalDashboardById(IOrganizationService orgService, Guid id)
        {
            var q = new QueryExpression("userform")
            {
                ColumnSet = new ColumnSet("userformid", "name", "description", "type", "ownerid", "formxml"),
                TopCount = 1
            };
            q.Criteria.AddCondition("userformid", ConditionOperator.Equal, id);
            q.Criteria.AddCondition("type", ConditionOperator.Equal, PersonalDashboardType);
            return orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
        }

        private static CallToolResult? CheckPrincipalAccess(
            IOrganizationService orgService,
            Entity userForm,
            AccessRights requiredRight,
            string operationLabel)
        {
            var dashboardName = userForm.GetAttributeValue<string>("name") ?? userForm.Id.ToString("D");
            Guid callerId;
            try
            {
                if (orgService.Execute(new WhoAmIRequest()) is not WhoAmIResponse whoAmI || whoAmI.UserId == Guid.Empty)
                    return null;
                callerId = whoAmI.UserId;
            }
            catch
            {
                return null;
            }

            try
            {
                var accessResp = orgService.Execute(new RetrievePrincipalAccessRequest
                {
                    Principal = new EntityReference("systemuser", callerId),
                    Target = new EntityReference("userform", userForm.Id)
                });

                if (accessResp is RetrievePrincipalAccessResponse typedResp)
                {
                    if ((typedResp.AccessRights & requiredRight) == 0)
                    {
                        return McpToolResults.Error(
                            $"Caller ({callerId:D}) does not have {requiredRight} to {operationLabel} personal dashboard '{dashboardName}' ({userForm.Id:D}).",
                            "Only the owner or a principal with sufficient access rights on the userform record can modify or delete this personal dashboard.",
                            details: new
                            {
                                scope = "personal",
                                status = "forbidden",
                                dashboardId = userForm.Id,
                                callerId,
                                requiredRight = requiredRight.ToString(),
                                grantedRights = typedResp.AccessRights.ToString()
                            });
                    }

                    return null;
                }

                // Fallback when RetrievePrincipalAccessRequest returns a generic OrganizationResponse (e.g. minimal mock):
                // verify ownerid when present.
                var owner = userForm.GetAttributeValue<EntityReference>("ownerid");
                if (owner != null && owner.Id != Guid.Empty && owner.Id != callerId)
                {
                    return McpToolResults.Error(
                        $"Caller ({callerId:D}) is not the owner ({owner.Id:D}) of personal dashboard '{dashboardName}' ({userForm.Id:D}) and {requiredRight} could not be verified.",
                        "Only the owner or a principal with verified access rights on the userform record can modify or delete this personal dashboard.",
                        details: new
                        {
                            scope = "personal",
                            status = "forbidden",
                            dashboardId = userForm.Id,
                            callerId,
                            ownerId = owner.Id,
                            requiredRight = requiredRight.ToString()
                        });
                }

                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to verify {requiredRight} on personal dashboard '{dashboardName}' ({userForm.Id:D}): {ex.Message}",
                    "Verify that the caller has sufficient privileges on the target userform record.");
            }
        }

        private static object DescribePersonalDashboard(Entity e, bool includeFormXml)
        {
            var owner = e.GetAttributeValue<EntityReference>("ownerid");
            return new
            {
                dashboardId = e.Id,
                scope = "personal",
                name = e.GetAttributeValue<string>("name"),
                description = e.GetAttributeValue<string>("description"),
                formType = e.GetAttributeValue<OptionSetValue>("type")?.Value ?? PersonalDashboardType,
                kind = "standard",
                ownerId = owner?.Id,
                ownerName = owner?.Name,
                ownerType = owner?.LogicalName,
                formXml = includeFormXml ? e.GetAttributeValue<string>("formxml") : null
            };
        }

        private static string WritePersonalDashboardEnvelopeBackup(string workspace, ConnectionBundle connection, Entity dashboard, string action)
        {
            var dashboardId = dashboard.Id;
            var name = dashboard.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            var safeAction = string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();
            var owner = dashboard.GetAttributeValue<EntityReference>("ownerid");
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                connection.EnvFolderName,
                connection.EnvironmentHost,
                tool: "manage_ui",
                resource: "dashboard",
                action: safeAction,
                objectId: dashboardId,
                objectName: name,
                undoSupported: true,
                suffixWithExt: $"{safeAction}.personal-dashboard.json",
                data: new
                {
                    scope = "personal",
                    dashboardId,
                    name,
                    description = dashboard.GetAttributeValue<string>("description"),
                    type = dashboard.GetAttributeValue<OptionSetValue>("type")?.Value ?? PersonalDashboardType,
                    ownerId = owner?.Id,
                    formxml = dashboard.GetAttributeValue<string>("formxml") ?? ""
                });
        }
    }
}
