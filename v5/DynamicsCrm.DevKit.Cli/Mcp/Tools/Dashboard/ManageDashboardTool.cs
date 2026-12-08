#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard
{
    internal static class ManageDashboardTool
    {
        private const int StandardDashboardType = 0;
        private const int InteractiveDashboardType = 10;
        private const int SystemFormComponentType = 60;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            string? entityName,
            string? id,
            string? name,
            string? solutionName,
            McpPayload payload,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser = null)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var normalizedAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                var kind = (payload.GetNullableString("kind") ?? "standard").Trim().ToLowerInvariant();
                if (kind is not ("standard" or "interactive_multi" or "interactive_single" or "powerbi" or "all"))
                    return McpToolResults.Error($"Invalid payload.kind '{kind}'.",
                        "Valid values: 'standard' (default, type=0), 'interactive_multi' (type=10), 'interactive_single' (type=10 + entity_name), 'powerbi', or 'all' (list only).");

                if (kind == "powerbi")
                    return await HandlePowerBiAsync(connection, normalizedAction, id, name, payload, resolveWorkspace, askUser, cancellationToken).ConfigureAwait(false);

                return normalizedAction switch
                {
                    "list" => HandleList(orgService, kind, entityName, name, payload.GetBool("include_formxml", false)),
                    "detail" => HandleDetail(orgService, id, name, payload.GetBool("include_formxml", true)),
                    "create" => await HandleCreateAsync(connection, kind, entityName, name, solutionName, payload, cancellationToken).ConfigureAwait(false),
                    "update" => await HandleUpdateAsync(connection, kind, id, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "rename" => HandleRename(connection, id, name, payload),
                    "set_default" => HandleSetDefault(connection, id, payload),
                    "delete" => await HandleDeleteAsync(connection, id, payload, resolveWorkspace, askUser, cancellationToken).ConfigureAwait(false),
                    "undo" => await HandleUndoAsync(connection, id, payload, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error($"Invalid dashboard action '{action}'.",
                        "Valid actions: list, detail, create, update, rename, set_default, delete, undo.")
                };
            }
            catch (InvalidOperationException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(IOrganizationService orgService, string kind, string? entityName, string? name, bool includeFormXml)
        {
            var cols = new List<string> { "formid", "name", "description", "type", "objecttypecode", "isdefault", "ismanaged", "formactivationstate" };
            if (includeFormXml) cols.Add("formxml");

            var query = new QueryExpression("systemform") { ColumnSet = new ColumnSet(cols.ToArray()) };
            if (kind == "standard")
                query.Criteria.AddCondition("type", ConditionOperator.Equal, StandardDashboardType);
            else if (kind is "interactive_multi" or "interactive_single")
                query.Criteria.AddCondition("type", ConditionOperator.Equal, InteractiveDashboardType);
            else
                query.Criteria.AddCondition("type", ConditionOperator.In, StandardDashboardType, InteractiveDashboardType);

            if (!string.IsNullOrWhiteSpace(entityName))
                query.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, entityName.Trim().ToLowerInvariant());
            if (!string.IsNullOrWhiteSpace(name))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{name.Trim()}%");
            query.AddOrder("name", OrderType.Ascending);

            var entities = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            var dashboards = entities.Select(e => DescribeDashboard(e, includeFormXml)).ToList();
            return McpToolResults.Success(
                $"Found {dashboards.Count} dashboard(s) (kind='{kind}').",
                new { action = "list", kind, totalCount = dashboards.Count, dashboards });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? id, string? name, bool includeFormXml)
        {
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("id (GUID) or name is required for dashboard detail.");

            var query = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("formid", "name", "description", "type", "objecttypecode", "isdefault", "ismanaged", "formactivationstate", "formxml"),
                TopCount = 2
            };
            query.Criteria.AddCondition("type", ConditionOperator.In, StandardDashboardType, InteractiveDashboardType);
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out var guid) || guid == Guid.Empty)
                    return McpToolResults.Error($"'{id}' is not a valid GUID.");
                query.Criteria.AddCondition("formid", ConditionOperator.Equal, guid);
            }
            else
            {
                query.Criteria.AddCondition("name", ConditionOperator.Equal, name!.Trim());
            }

            var entities = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            if (entities.Count == 0)
                return McpToolResults.Error($"Dashboard '{id ?? name}' not found.");
            if (entities.Count > 1)
                return McpToolResults.Error($"Multiple dashboards match '{name}'. Pass the exact GUID in id.");

            var d = entities[0];
            return McpToolResults.Success(
                $"Dashboard '{d.GetAttributeValue<string>("name")}' ({d.Id:D}).",
                new { action = "detail", dashboard = DescribeDashboard(d, includeFormXml) });
        }

        private static Task<CallToolResult> HandleCreateAsync(
            ConnectionBundle connection, string kind, string? entityName, string? name, string? solutionName, McpPayload payload, CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (string.IsNullOrWhiteSpace(name))
                return Task.FromResult(McpToolResults.Error("name is required for dashboard create."));
            if (kind == "interactive_single" && string.IsNullOrWhiteSpace(entityName))
                return Task.FromResult(McpToolResults.Error("entity_name is required when kind='interactive_single'."));

            var formType = kind is "interactive_multi" or "interactive_single" ? InteractiveDashboardType : StandardDashboardType;
            var rawXml = payload.GetNullableString("formxml");
            var formXml = !string.IsNullOrWhiteSpace(rawXml)
                ? ResolveFormXmlInput(rawXml!)
                : DashboardXmlBuilder.Build(
                    payload.GetNullableString("layout") ?? "2_column_regular",
                    payload.GetJsonElement("tiles"),
                    kind,
                    payload.GetNullableString("filter_by_column"),
                    payload.GetNullableString("timeframe"));

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return Task.FromResult(McpToolResults.DryRun(
                    $"Would create {kind} dashboard '{name.Trim()}' (type={formType}).",
                    new { action = "create", status = "not_executed", kind, name = name.Trim(), formType, entity = entityName?.Trim().ToLowerInvariant(), formXml }));

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return Task.FromResult(gate);

            var entity = new Entity("systemform")
            {
                ["name"] = name.Trim(),
                ["type"] = new OptionSetValue(formType),
                ["formactivationstate"] = new OptionSetValue(1),
                ["formxml"] = formXml
            };
            if (!string.IsNullOrWhiteSpace(entityName))
                entity["objecttypecode"] = entityName.Trim().ToLowerInvariant();

            var newId = DataverseMutationExecutor.Create(connection.Context, orgService, entity);
            var addedToSolution = false;
            string? solutionWarning = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var assoc = SolutionComponentCreateHelper.AddExistingComponent(
                    connection.Context, orgService, newId, SystemFormComponentType, solutionName.Trim());
                addedToSolution = assoc.IsAddToSolution;
                solutionWarning = assoc.AddToSolutionWarning;
            }

            var published = PublishDashboard(connection, newId, entityName);
            return Task.FromResult(McpToolResults.Success(
                $"Created {kind} dashboard '{name.Trim()}' ({newId:D}){(published ? " and published" : "")}.",
                new { action = "create", status = published ? "created" : "created_publish_failed", dashboardId = newId, name = name.Trim(), kind, formType, published, isAddToSolution = addedToSolution, solutionWarning }));
        }

        private static async Task<CallToolResult> HandleUpdateAsync(
            ConnectionBundle connection, string kind, string? id, string? solutionName, McpPayload payload, Func<Task<string>> resolveWorkspace, CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty dashboard GUID) is required for dashboard update.");

            var existing = RetrieveDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Dashboard '{dashboardId:D}' not found.");

            var existingName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            var existingXml = existing.GetAttributeValue<string>("formxml") ?? "";
            var entity = existing.GetAttributeValue<string>("objecttypecode");

            var rawXml = payload.GetNullableString("formxml");
            var newXml = !string.IsNullOrWhiteSpace(rawXml)
                ? ResolveFormXmlInput(rawXml!)
                : (payload.HasKey("layout") || payload.HasKey("tiles"))
                    ? DashboardXmlBuilder.Build(
                        payload.GetNullableString("layout") ?? "2_column_regular",
                        payload.GetJsonElement("tiles"),
                        kind,
                        payload.GetNullableString("filter_by_column"),
                        payload.GetNullableString("timeframe"))
                    : throw new InvalidOperationException("Dashboard update requires payload.formxml or payload.layout / payload.tiles.");

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would update dashboard '{existingName}' ({dashboardId:D}).",
                    new { action = "update", status = "not_executed", dashboardId, name = existingName, formXml = newXml });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            var workspace = await resolveWorkspace().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var backupPath = await WriteBackupAsync(workspace, connection.EnvFolderName, dashboardId, existingName, existingXml, cancellationToken).ConfigureAwait(false);

            DataverseMutationExecutor.Update(connection.Context, orgService, new Entity("systemform", dashboardId) { ["formxml"] = newXml });

            var addedToSolution = false;
            if (!string.IsNullOrWhiteSpace(solutionName))
                addedToSolution = SolutionComponentCreateHelper.AddExistingComponent(connection.Context, orgService, dashboardId, SystemFormComponentType, solutionName.Trim()).IsAddToSolution;

            var published = PublishDashboard(connection, dashboardId, entity);
            return McpToolResults.Success(
                $"Updated dashboard '{existingName}' ({dashboardId:D}){(published ? " and published" : "")}.",
                new { action = "update", status = published ? "updated" : "updated_publish_failed", dashboardId, name = existingName, published, isAddToSolution = addedToSolution, backupPath });
        }

        private static CallToolResult HandleRename(ConnectionBundle connection, string? id, string? name, McpPayload payload)
        {
            var orgService = connection.OrgService;
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty dashboard GUID) is required for dashboard rename.");
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("name (new dashboard name) is required for dashboard rename.");

            var existing = RetrieveDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Dashboard '{dashboardId:D}' not found.");

            var oldName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun($"Would rename dashboard '{oldName}' ({dashboardId:D}) to '{name.Trim()}'.",
                    new { action = "rename", status = "not_executed", dashboardId, oldName, newName = name.Trim() });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            DataverseMutationExecutor.Update(connection.Context, orgService, new Entity("systemform", dashboardId) { ["name"] = name.Trim() });
            var published = PublishDashboard(connection, dashboardId, existing.GetAttributeValue<string>("objecttypecode"));
            return McpToolResults.Success(
                $"Renamed dashboard '{oldName}' → '{name.Trim()}' ({dashboardId:D}).",
                new { action = "rename", status = published ? "renamed" : "renamed_publish_failed", dashboardId, oldName, newName = name.Trim(), published });
        }

        private static CallToolResult HandleSetDefault(ConnectionBundle connection, string? id, McpPayload payload)
        {
            var orgService = connection.OrgService;
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty dashboard GUID) is required for dashboard set_default.");

            var existing = RetrieveDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Dashboard '{dashboardId:D}' not found.");

            var existingName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun($"Would set dashboard '{existingName}' ({dashboardId:D}) as default.",
                    new { action = "set_default", status = "not_executed", dashboardId, name = existingName });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            DataverseMutationExecutor.Update(connection.Context, orgService, new Entity("systemform", dashboardId) { ["isdefault"] = true });
            var published = PublishDashboard(connection, dashboardId, existing.GetAttributeValue<string>("objecttypecode"));
            return McpToolResults.Success(
                $"Set dashboard '{existingName}' ({dashboardId:D}) as default.",
                new { action = "set_default", status = published ? "updated" : "updated_publish_failed", dashboardId, name = existingName, published });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle connection, string? id, McpPayload payload, Func<Task<string>> resolveWorkspace,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty dashboard GUID) is required for dashboard delete.");

            var existing = RetrieveDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Dashboard '{dashboardId:D}' not found.");

            var existingName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            var isManaged = existing.GetAttributeValue<bool?>("ismanaged");
            if (isManaged == true)
                return McpToolResults.Error($"Managed dashboard '{existingName}' ({dashboardId:D}) cannot be deleted.");
            if (isManaged == null)
                return McpToolResults.Error($"Could not verify that dashboard '{existingName}' ({dashboardId:D}) is unmanaged. Deletion blocked.");
            if (existing.GetAttributeValue<bool?>("isdefault") == true)
                return McpToolResults.Error($"Default dashboard '{existingName}' ({dashboardId:D}) cannot be deleted.");
            if (existing.Contains("canbedeleted") && existing.GetAttributeValue<BooleanManagedProperty>("canbedeleted")?.Value != true)
                return McpToolResults.Error($"Dashboard '{existingName}' ({dashboardId:D}) is protected (canbedeleted=false) and cannot be deleted.");

            cancellationToken.ThrowIfCancellationRequested();
            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(orgService, SystemFormComponentType, dashboardId);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError(
                    $"Dashboard '{existingName}' ({dashboardId:D})",
                    depCheck,
                    details: new { action = "delete", status = "blocked_dependencies", dashboardId, name = existingName, dependencyCheck = depCheck.Structured });

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would back up and delete dashboard '{existingName}' ({dashboardId:D}). No deletion blockers found.",
                    new { action = "delete", status = "not_executed", dashboardId, name = existingName });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser, connection.Context.BypassElicitation,
                $"Permanently delete system dashboard '{existingName}' ({dashboardId:D}) in '{envName}'?\n" +
                "Dependencies checked (for_delete): 0 blockers found. A backup will be saved first, and the deletion will be published.",
                "confirmDeleteDashboard",
                $"Confirm permanent deletion of dashboard '{existingName}'",
                $"Deleting dashboard '{existingName}' ({dashboardId:D})",
                cancelledResult: new { action = "delete", status = "not_confirmed", dashboardId, name = existingName },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 15, $"Backing up dashboard '{existingName}'...", cancellationToken).ConfigureAwait(false);
            var workspace = await resolveWorkspace().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var backupPath = await WriteBackupAsync(workspace, connection.EnvFolderName, dashboardId, existingName, existing.GetAttributeValue<string>("formxml") ?? "", cancellationToken).ConfigureAwait(false);

            await McpDeletePipeline.ReportStageAsync(reporter, 45, $"Deleting dashboard '{existingName}'...", cancellationToken).ConfigureAwait(false);
            using (reporter.StartHeartbeat($"Deleting dashboard '{existingName}'", 55, 100))
            {
                DataverseMutationExecutor.Delete(connection.Context, orgService, "systemform", dashboardId);
            }
            await McpDeletePipeline.ReportStageAsync(reporter, 75, $"Publishing dashboard deletion...", cancellationToken).ConfigureAwait(false);
            var published = PublishDashboard(connection, dashboardId, existing.GetAttributeValue<string>("objecttypecode"));
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted dashboard '{existingName}'.", cancellationToken).ConfigureAwait(false);
            return McpToolResults.Success(
                $"Deleted dashboard '{existingName}' ({dashboardId:D}).",
                new { action = "delete", status = "deleted", dashboardId, name = existingName, published, backupPath });
        }

        private static async Task<CallToolResult> HandleUndoAsync(ConnectionBundle connection, string? id, McpPayload payload, CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty dashboard GUID) is required for dashboard undo.");
            var backupPath = payload.GetNullableString("formxml");
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                return McpToolResults.Error("payload.formxml must be an existing .dashboard.xml backup file path.");

            var xml = await File.ReadAllTextAsync(backupPath, cancellationToken).ConfigureAwait(false);
            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun($"Would restore dashboard '{dashboardId:D}' from '{backupPath}'.",
                    new { action = "undo", status = "not_executed", dashboardId, backupPath });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            DataverseMutationExecutor.Update(connection.Context, orgService, new Entity("systemform", dashboardId) { ["formxml"] = xml });
            var published = PublishDashboard(connection, dashboardId, null);
            return McpToolResults.Success($"Restored dashboard '{dashboardId:D}' from '{backupPath}'.",
                new { action = "undo", status = published ? "restored" : "restored_publish_failed", dashboardId, published });
        }

        private static async Task<CallToolResult> HandlePowerBiAsync(
            ConnectionBundle connection, string action, string? id, string? name, McpPayload payload,
            Func<Task<string>> resolveWorkspace,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            switch (action)
            {
                case "list":
                {
                    var q = new QueryExpression("powerbidashboard") { ColumnSet = new ColumnSet("powerbidashboardid", "name", "description", "groupid", "dashboardid", "embedurl") };
                    if (!string.IsNullOrWhiteSpace(name))
                        q.Criteria.AddCondition("name", ConditionOperator.Like, $"%{name.Trim()}%");
                    var items = (orgService.RetrieveMultiple(q)?.Entities?.ToList() ?? []).Select(e => new
                    {
                        id = e.Id,
                        name = e.GetAttributeValue<string>("name"),
                        groupId = e.GetAttributeValue<string>("groupid"),
                        powerBiDashboardId = e.GetAttributeValue<string>("dashboardid"),
                        embedUrl = e.GetAttributeValue<string>("embedurl")
                    }).ToList();
                    return McpToolResults.Success($"Found {items.Count} Power BI dashboard(s).",
                        new { action = "list", kind = "powerbi", totalCount = items.Count, dashboards = items });
                }
                case "create":
                {
                    if (string.IsNullOrWhiteSpace(name))
                        return McpToolResults.Error("name is required to create a Power BI dashboard.");
                    var groupId = payload.GetNullableString("powerbi_group_id");
                    var pbiDashId = payload.GetNullableString("powerbi_dashboard_id");
                    var embedUrl = payload.GetNullableString("embed_url");
                    if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(pbiDashId))
                        return McpToolResults.Error("payload.powerbi_group_id and payload.powerbi_dashboard_id are required for kind='powerbi' create.");

                    if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                        return McpToolResults.DryRun($"Would create Power BI dashboard '{name.Trim()}'.",
                            new { action = "create", kind = "powerbi", status = "not_executed", name = name.Trim(), groupId, powerBiDashboardId = pbiDashId });

                    var record = new Entity("powerbidashboard")
                    {
                        ["name"] = name.Trim(),
                        ["groupid"] = groupId.Trim(),
                        ["dashboardid"] = pbiDashId.Trim()
                    };
                    if (!string.IsNullOrWhiteSpace(embedUrl))
                        record["embedurl"] = embedUrl.Trim();
                    var createdId = DataverseMutationExecutor.Create(connection.Context, orgService, record);
                    return McpToolResults.Success($"Created Power BI dashboard '{name.Trim()}' ({createdId:D}).",
                        new { action = "create", kind = "powerbi", status = "created", dashboardId = createdId, name = name.Trim() });
                }
                case "delete":
                {
                    if (!Guid.TryParse(id, out var pbiId) || pbiId == Guid.Empty)
                        return McpToolResults.Error("id (non-empty Power BI dashboard GUID) is required for delete.");

                    cancellationToken.ThrowIfCancellationRequested();
                    var pbiQuery = new QueryExpression("powerbidashboard")
                    {
                        ColumnSet = new ColumnSet("powerbidashboardid", "name", "description", "groupid", "dashboardid", "embedurl"),
                        TopCount = 1
                    };
                    pbiQuery.Criteria.AddCondition("powerbidashboardid", ConditionOperator.Equal, pbiId);
                    var existingPbi = orgService.RetrieveMultiple(pbiQuery)?.Entities?.FirstOrDefault();
                    if (existingPbi == null)
                        return McpToolResults.Error($"Power BI dashboard '{pbiId:D}' was not found.");

                    var pbiName = existingPbi.GetAttributeValue<string>("name") ?? pbiId.ToString("D");
                    var groupId = existingPbi.GetAttributeValue<string>("groupid");
                    var pbiDashId = existingPbi.GetAttributeValue<string>("dashboardid");
                    var embedUrl = existingPbi.GetAttributeValue<string>("embedurl");

                    if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                        return McpToolResults.DryRun($"Would back up and delete Power BI dashboard '{pbiName}' ({pbiId:D}).",
                            new { action = "delete", kind = "powerbi", status = "not_executed", dashboardId = pbiId, name = pbiName });

                    var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
                    var pbiBlocked = await InteractiveConfirmation.ConfirmAsync(
                        askUser, connection.Context.BypassElicitation,
                        $"Permanently delete Power BI dashboard '{pbiName}' ({pbiId:D}) in '{envName}'?\n" +
                        "A JSON backup (name, groupId, dashboardId, embedUrl) will be saved before deletion.",
                        "confirmDeletePowerBiDashboard",
                        $"Confirm permanent deletion of Power BI dashboard '{pbiName}'",
                        $"Deleting Power BI dashboard '{pbiName}' ({pbiId:D})",
                        cancelledResult: new { action = "delete", kind = "powerbi", status = "not_confirmed", dashboardId = pbiId, name = pbiName },
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (pbiBlocked != null) return pbiBlocked;

                    cancellationToken.ThrowIfCancellationRequested();
                    var reporter = McpProgressContext.Current;
                    await McpDeletePipeline.ReportStageAsync(reporter, 20, $"Backing up Power BI dashboard '{pbiName}'...", cancellationToken).ConfigureAwait(false);
                    var workspace = await resolveWorkspace().ConfigureAwait(false);
                    var backupPath = McpDeletePipeline.SaveJsonBackup(
                        workspace,
                        connection.EnvFolderName,
                        "dashboard",
                        pbiId,
                        "delete.powerbi.json",
                        new
                        {
                            backedUpAtUtc = DateTime.UtcNow,
                            kind = "powerbi",
                            dashboardId = pbiId,
                            name = pbiName,
                            description = existingPbi.GetAttributeValue<string>("description"),
                            groupId,
                            powerBiDashboardId = pbiDashId,
                            embedUrl
                        });

                    await McpDeletePipeline.ReportStageAsync(reporter, 55, $"Deleting Power BI dashboard '{pbiName}'...", cancellationToken).ConfigureAwait(false);
                    DataverseMutationExecutor.Delete(connection.Context, orgService, "powerbidashboard", pbiId);
                    await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted Power BI dashboard '{pbiName}'.", cancellationToken).ConfigureAwait(false);
                    return McpToolResults.Success($"Deleted Power BI dashboard '{pbiName}' ({pbiId:D}). Backup saved to '{backupPath}'.",
                        new { action = "delete", kind = "powerbi", status = "deleted", dashboardId = pbiId, name = pbiName, backupPath });
                }
                default:
                    return McpToolResults.Error($"Power BI dashboards support actions: list, create, delete (received '{action}').");
            }
        }

        private static Entity? RetrieveDashboardById(IOrganizationService orgService, Guid id)
        {
            var q = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("formid", "name", "description", "type", "objecttypecode", "isdefault", "ismanaged", "canbedeleted", "formxml"),
                TopCount = 1
            };
            q.Criteria.AddCondition("formid", ConditionOperator.Equal, id);
            q.Criteria.AddCondition("type", ConditionOperator.In, StandardDashboardType, InteractiveDashboardType);
            return orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
        }

        private static object DescribeDashboard(Entity e, bool includeFormXml)
        {
            var typeVal = e.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;
            var entity = e.GetAttributeValue<string>("objecttypecode");
            return new
            {
                dashboardId = e.Id,
                name = e.GetAttributeValue<string>("name"),
                description = e.GetAttributeValue<string>("description"),
                formType = typeVal,
                kind = typeVal == InteractiveDashboardType
                    ? (string.IsNullOrWhiteSpace(entity) || entity == "none" ? "interactive_multi" : "interactive_single")
                    : "standard",
                entity = string.IsNullOrWhiteSpace(entity) || entity == "none" ? null : entity,
                isDefault = e.GetAttributeValue<bool?>("isdefault") ?? false,
                isManaged = e.GetAttributeValue<bool?>("ismanaged") ?? false,
                formXml = includeFormXml ? e.GetAttributeValue<string>("formxml") : null
            };
        }

        private static string ResolveFormXmlInput(string raw)
        {
            var trimmed = raw.Trim();
            if (!trimmed.StartsWith("<", StringComparison.Ordinal) && File.Exists(trimmed))
                return File.ReadAllText(trimmed);
            return trimmed;
        }

        private static async Task<string> WriteBackupAsync(string workspace, string envFolder, Guid id, string name, string xml, CancellationToken ct)
        {
            var dir = Path.Combine(workspace, ".devkit", envFolder, "dashboard");
            Directory.CreateDirectory(dir);
            var safe = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            var path = Path.Combine(dir, $"{safe}_{id:N}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.dashboard.xml");
            await File.WriteAllTextAsync(path, xml, ct).ConfigureAwait(false);
            return path;
        }

        private static bool PublishDashboard(ConnectionBundle connection, Guid dashboardId, string? entity)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(entity) && !string.Equals(entity, "none", StringComparison.OrdinalIgnoreCase))
                    return PublishHelper.PublishEntity(connection.Context, connection.OrgService, entity);

                var reporter = McpProgressContext.Current;
                reporter.Report(1, 2, $"Publishing dashboard '{dashboardId:D}'...", force: true);
                using (reporter.StartHeartbeat($"Publishing dashboard '{dashboardId:D}'", 1, 2))
                {
                    DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, new PublishXmlRequest
                    {
                        ParameterXml = $"<importexportxml><dashboards><dashboard>{dashboardId:B}</dashboard></dashboards></importexportxml>"
                    });
                }
                reporter.Report(2, 2, $"Published dashboard '{dashboardId:D}'.", force: true);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
