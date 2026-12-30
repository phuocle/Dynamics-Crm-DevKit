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
        internal const int StandardDashboardType = 0;
        internal const int InteractiveDashboardType = 10;
        internal const int PowerBiDashboardType = 103;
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
                var scope = (payload.GetNullableString("scope") ?? "system").Trim().ToLowerInvariant();
                if (scope is not ("system" or "personal"))
                    return McpToolResults.Error($"Invalid payload.scope '{scope}'.",
                        "Valid values for payload.scope: 'system' (default, systemform) or 'personal' (userform).");

                var kind = (payload.GetNullableString("kind") ?? "standard").Trim().ToLowerInvariant();
                if (kind is not ("standard" or "interactive_multi" or "interactive_single" or "powerbi" or "all"))
                    return McpToolResults.Error($"Invalid payload.kind '{kind}'.",
                        "Valid values: 'standard' (default, type=0), 'interactive_multi' (type=10), 'interactive_single' (type=10, optional entity_name), 'powerbi' (type=103, system list/detail only), or 'all' (list only).");

                if (scope == "personal")
                    return await PersonalDashboardOperations.RunAsync(
                        connection, normalizedAction, kind, id, name, solutionName, payload, resolveWorkspace, cancellationToken, askUser).ConfigureAwait(false);

                if (kind == "powerbi" && normalizedAction is not ("list" or "detail"))
                    return BuildPowerBiMutationBlockedError(normalizedAction);

                return normalizedAction switch
                {
                    "list" => HandleList(orgService, kind, entityName, name, payload.GetBool("include_formxml", false)),
                    "detail" => HandleDetail(orgService, id, name, payload.GetBool("include_formxml", true)),
                    "create" => await HandleCreateAsync(connection, kind, entityName, name, solutionName, payload, cancellationToken).ConfigureAwait(false),
                    "update" => await HandleUpdateAsync(connection, kind, id, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "rename" => HandleRename(connection, id, name, payload),
                    "set_default" => HandleSetDefault(connection, id, payload),
                    "delete" => await HandleDeleteAsync(connection, id, payload, resolveWorkspace, askUser, cancellationToken).ConfigureAwait(false),
                    "undo" => await HandleUndoAsync(connection, id, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "get_roles" => DashboardSecurityRoles.HandleGetRoles(orgService, id, cancellationToken),
                    "set_roles" => DashboardSecurityRoles.HandleSetRoles(connection, id, payload, cancellationToken),
                    _ => McpToolResults.Error($"Invalid dashboard action '{action}'.",
                        "Valid actions: list, detail, create, update, rename, set_default, delete, undo, get_roles, set_roles.")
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

        internal static CallToolResult BuildPowerBiMutationBlockedError(string action, Guid? dashboardId = null, string? dashboardName = null)
        {
            var targetDesc = dashboardId.HasValue
                ? $" '{dashboardName ?? dashboardId.Value.ToString("D")}' ({dashboardId.Value:D})"
                : "";
            return McpToolResults.Error(
                $"Power BI dashboard{targetDesc} (type={PowerBiDashboardType}, payload.kind='powerbi') does not support action '{action}' in DevKit MCP because Dataverse does not expose a public FormXml contract for Power BI workspace/report bindings.",
                "Create or edit Power BI embedded dashboards in Power Apps maker portal (make.powerapps.com). Use manage_ui(resource='dashboard', action='list'|'detail', payload={'kind':'powerbi'}) to inspect existing Power BI dashboards, or use payload.kind='standard', 'interactive_multi', or 'interactive_single' for supported dashboard mutations.",
                details: new { action, scope = "system", kind = "powerbi", formType = PowerBiDashboardType, dashboardId, status = "unsupported" });
        }

        private static CallToolResult HandleList(IOrganizationService orgService, string kind, string? entityName, string? name, bool includeFormXml)
        {
            var cols = new List<string> { "formid", "name", "description", "type", "objecttypecode", "isdefault", "ismanaged", "formactivationstate" };
            if (includeFormXml || kind != "standard") cols.Add("formxml");

            var query = new QueryExpression("systemform") { ColumnSet = new ColumnSet(cols.ToArray()) };
            if (kind == "standard")
                query.Criteria.AddCondition("type", ConditionOperator.Equal, StandardDashboardType);
            else if (kind is "interactive_multi" or "interactive_single")
                query.Criteria.AddCondition("type", ConditionOperator.Equal, InteractiveDashboardType);
            else if (kind == "powerbi")
                query.Criteria.AddCondition("type", ConditionOperator.Equal, PowerBiDashboardType);
            else
                query.Criteria.AddCondition("type", ConditionOperator.In, StandardDashboardType, InteractiveDashboardType, PowerBiDashboardType);

            if (!string.IsNullOrWhiteSpace(entityName))
                query.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, entityName.Trim().ToLowerInvariant());
            if (!string.IsNullOrWhiteSpace(name))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{name.Trim()}%");
            query.AddOrder("name", OrderType.Ascending);

            var entities = DraftReader.Read(orgService, query)?.Entities?.ToList() ?? [];
            var dashboards = entities.Select(e => DescribeDashboard(e, includeFormXml)).ToList();
            return McpToolResults.Success(
                $"Found {dashboards.Count} dashboard(s) (kind='{kind}').",
                new { action = "list", scope = "system", kind, totalCount = dashboards.Count, dashboards });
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
            query.Criteria.AddCondition("type", ConditionOperator.In, StandardDashboardType, InteractiveDashboardType, PowerBiDashboardType);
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

            var entities = DraftReader.Read(orgService, query)?.Entities?.ToList() ?? [];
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

            var formType = kind is "interactive_multi" or "interactive_single" ? InteractiveDashboardType : StandardDashboardType;
            var rawXml = payload.GetNullableString("formxml");
            var formXml = !string.IsNullOrWhiteSpace(rawXml)
                ? ResolveFormXmlInput(rawXml!)
                : DashboardXmlBuilder.Build(
                    payload.GetNullableString("layout") ?? "2_column_regular",
                    payload.GetJsonElement("tiles"),
                    kind,
                    payload.GetNullableString("filter_by_column"),
                    payload.GetNullableString("timeframe"),
                    entityName);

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
            if (kind is "interactive_multi" or "interactive_single")
                entity["isdesktopenabled"] = true;
            if (!string.IsNullOrWhiteSpace(entityName))
                entity["objecttypecode"] = entityName.Trim().ToLowerInvariant();
            else if (kind == "interactive_single")
                entity["objecttypecode"] = "none";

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

            var publishSuppressed = PublishHelper.IsPublishSuppressed || !payload.GetBool("publish", true);
            var published = !publishSuppressed && PublishDashboard(connection, newId, entityName);
            return Task.FromResult(McpToolResults.Success(
                $"Created {kind} dashboard '{name.Trim()}' ({newId:D}){(published ? " and published" : "")}.",
                new { action = "create", status = published || publishSuppressed ? "created" : "created_publish_failed", dashboardId = newId, name = name.Trim(), kind, formType, published, isAddToSolution = addedToSolution, solutionWarning }));
        }

        private static async Task<CallToolResult> HandleUpdateAsync(
            ConnectionBundle connection, string kind, string? id, string? solutionName, McpPayload payload, Func<Task<string>> resolveWorkspace, CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty dashboard GUID) is required for dashboard update.");

            var existing = RetrieveSystemDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Dashboard '{dashboardId:D}' not found.");

            var existingName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            var existingType = existing.GetAttributeValue<OptionSetValue>("type")?.Value;
            if (existingType == PowerBiDashboardType)
                return BuildPowerBiMutationBlockedError("update", dashboardId, existingName);

            var existingXml = existing.GetAttributeValue<string>("formxml") ?? "";
            var entity = existing.GetAttributeValue<string>("objecttypecode");

            string? existingFilterBy = null;
            string? existingTimeframe = null;
            string? existingDashboardCategory = null;
            if (!string.IsNullOrWhiteSpace(existingXml))
            {
                try
                {
                    var existingTabs = System.Xml.Linq.XDocument.Parse(existingXml).Root?.Element("tabs");
                    existingFilterBy = existingTabs?.Attribute("filterby")?.Value;
                    existingDashboardCategory = existingTabs?.Attribute("dashboardCategory")?.Value?.Trim();
                    var rawExistingTf = existingTabs?.Attribute("timeframe")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(rawExistingTf) &&
                        int.TryParse(rawExistingTf, out var tfCode) &&
                        tfCode >= 0 && tfCode < DashboardXmlBuilder.ValidTimeFrames.Length)
                    {
                        existingTimeframe = DashboardXmlBuilder.ValidTimeFrames[tfCode];
                    }
                }
                catch { }
            }

            var effectiveKind = payload.HasKey("kind")
                ? kind
                : (existingType == InteractiveDashboardType
                    ? (string.Equals(existingDashboardCategory, "2_0", StringComparison.OrdinalIgnoreCase) ||
                       (!string.IsNullOrWhiteSpace(entity) && !entity.Equals("none", StringComparison.OrdinalIgnoreCase))
                        ? "interactive_single"
                        : "interactive_multi")
                    : kind);

            var rawXml = payload.GetNullableString("formxml");
            var newXml = !string.IsNullOrWhiteSpace(rawXml)
                ? ResolveFormXmlInput(rawXml!)
                : (payload.HasKey("layout") || payload.HasKey("tiles"))
                    ? DashboardXmlBuilder.Build(
                        payload.GetNullableString("layout") ?? "2_column_regular",
                        payload.GetJsonElement("tiles"),
                        effectiveKind,
                        payload.HasKey("filter_by_column") ? payload.GetNullableString("filter_by_column") : existingFilterBy,
                        payload.HasKey("timeframe") ? payload.GetNullableString("timeframe") : existingTimeframe,
                        entity)
                    : throw new InvalidOperationException("Dashboard update requires payload.formxml or payload.layout / payload.tiles.");

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would update dashboard '{existingName}' ({dashboardId:D}).",
                    new { action = "update", status = "not_executed", dashboardId, name = existingName, formXml = newXml });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            var workspace = await resolveWorkspace().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var backupPath = WriteDashboardEnvelopeBackup(workspace, connection, existing, "update");

            DataverseMutationExecutor.Update(connection.Context, orgService, new Entity("systemform", dashboardId) { ["formxml"] = newXml });

            var addedToSolution = false;
            if (!string.IsNullOrWhiteSpace(solutionName))
                addedToSolution = SolutionComponentCreateHelper.AddExistingComponent(connection.Context, orgService, dashboardId, SystemFormComponentType, solutionName.Trim()).IsAddToSolution;

            var published = PublishDashboard(connection, dashboardId, entity);
            return McpToolResults.Success(
                $"Updated dashboard '{existingName}' ({dashboardId:D}){PublishHelper.Suffix(published)}",
                new { action = "update", status = PublishHelper.Status(published, "updated"), dashboardId, name = existingName, published, isAddToSolution = addedToSolution, backupPath });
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
                $"Renamed dashboard '{oldName}' → '{name.Trim()}' ({dashboardId:D}){PublishHelper.Suffix(published)}",
                new { action = "rename", status = PublishHelper.Status(published, "renamed"), dashboardId, oldName, newName = name.Trim(), published });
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
                $"Set dashboard '{existingName}' ({dashboardId:D}) as default{PublishHelper.Suffix(published)}",
                new { action = "set_default", status = PublishHelper.Status(published, "updated"), dashboardId, name = existingName, published });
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
                askUser, connection.Context.ElicitationPolicy,
                $"Delete system dashboard \"{existingName}\" in {envName}?\n" +
                (PublishHelper.IsPublishSuppressed ? "Backup saved automatically. Publish skipped (publish=false)." : "Backup saved automatically and change will be published."),
                "confirmDeleteDashboard",
                "Yes, delete dashboard",
                $"Deleting dashboard '{existingName}' ({dashboardId:D})",
                cancelledResult: new { action = "delete", status = "not_confirmed", dashboardId, name = existingName },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 15, $"Backing up dashboard '{existingName}'...", cancellationToken).ConfigureAwait(false);
            var workspace = await resolveWorkspace().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var backupPath = WriteDashboardEnvelopeBackup(workspace, connection, existing, "delete");

            await McpDeletePipeline.ReportStageAsync(reporter, 45, $"Deleting dashboard '{existingName}'...", cancellationToken).ConfigureAwait(false);
            using (reporter.StartHeartbeat($"Deleting dashboard '{existingName}'", 55, 100))
            {
                DataverseMutationExecutor.Delete(connection.Context, orgService, "systemform", dashboardId);
            }
            if (!PublishHelper.IsPublishSuppressed)
                await McpDeletePipeline.ReportStageAsync(reporter, 75, $"Publishing dashboard deletion...", cancellationToken).ConfigureAwait(false);
            var published = PublishDashboard(connection, dashboardId, existing.GetAttributeValue<string>("objecttypecode"));
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted dashboard '{existingName}'.", cancellationToken).ConfigureAwait(false);
            return McpToolResults.Success(
                $"Deleted dashboard '{existingName}' ({dashboardId:D}){PublishHelper.Suffix(published)}",
                new { action = "delete", status = PublishHelper.Status(published, "deleted"), dashboardId, name = existingName, published, backupPath });
        }

        private static async Task<CallToolResult> HandleUndoAsync(
            ConnectionBundle connection,
            string? id,
            string? solutionName,
            McpPayload payload,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            Guid requestedId = Guid.Empty;
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out requestedId) || requestedId == Guid.Empty)
                    return McpToolResults.Error("id must be a non-empty dashboard GUID when provided for dashboard undo.");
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
            if (backupScope == "personal")
            {
                if (payload.HasKey("scope"))
                    return McpToolResults.Error(
                        $"Backup file '{loaded.ResolvedPath}' is for a personal dashboard, not a system dashboard.",
                        "Pass payload.scope='personal' (or omit payload.scope) to restore this personal dashboard backup.");

                return await PersonalDashboardOperations.HandleUndoAsync(
                    connection, id, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false);
            }

            var kind = McpUndoPipeline.GetString(data, "kind");
            var backupType = McpUndoPipeline.GetInt(data, "type") ?? StandardDashboardType;
            if (string.Equals(kind, "powerbi", StringComparison.OrdinalIgnoreCase) || backupType == PowerBiDashboardType)
                return BuildPowerBiMutationBlockedError("undo");

            var backupDashboardId = McpUndoPipeline.GetGuid(data, "dashboardId") ?? Guid.Empty;
            if (requestedId != Guid.Empty && backupDashboardId != Guid.Empty && requestedId != backupDashboardId)
                return McpToolResults.Error($"Backup file belongs to dashboard '{backupDashboardId:D}', not '{requestedId:D}'.",
                    "Pass the backup_path created for the target dashboard.");

            var dashboardId = requestedId != Guid.Empty ? requestedId : backupDashboardId;
            if (dashboardId == Guid.Empty)
                return McpToolResults.Error("Dashboard GUID could not be resolved from id or backup file.");

            var xml = McpUndoPipeline.GetString(data, "formxml", "formXml");
            if (string.IsNullOrWhiteSpace(xml))
                return McpToolResults.Error($"Dashboard backup '{loaded.ResolvedPath}' does not contain formxml.");

            var backupName = McpUndoPipeline.GetString(data, "name") ?? "Restored Dashboard";
            var backupDescription = McpUndoPipeline.GetString(data, "description");
            var backupEntity = McpUndoPipeline.GetString(data, "objecttypecode", "objectTypeCode");
            var backupActivation = McpUndoPipeline.GetInt(data, "formactivationstate", "formActivationState");

            var existing = RetrieveDashboardById(orgService, dashboardId);
            if (existing != null)
            {
                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would UNDO dashboard '{backupName}' ({dashboardId:D}) from '{loaded.ResolvedPath}'.",
                        new { action = "undo", status = "not_executed", dashboardId, name = backupName, backupPath = loaded.ResolvedPath });

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                var preUndoBackup = WriteDashboardEnvelopeBackup(workspace, connection, existing, "pre_undo");
                DataverseMutationExecutor.Update(connection.Context, orgService, new Entity("systemform", dashboardId) { ["formxml"] = xml });
                var addedToSolution = false;
                if (!string.IsNullOrWhiteSpace(solutionName))
                    addedToSolution = SolutionComponentCreateHelper.AddExistingComponent(connection.Context, orgService, dashboardId, SystemFormComponentType, solutionName.Trim()).IsAddToSolution;
                var published = PublishDashboard(connection, dashboardId, existing.GetAttributeValue<string>("objecttypecode"));
                return McpToolResults.Success($"Undid dashboard '{backupName}' ({dashboardId:D}) from '{loaded.ResolvedPath}'{PublishHelper.Suffix(published)}",
                    new { action = "undo", status = PublishHelper.Status(published, "undone"), dashboardId, name = backupName, published, isAddToSolution = addedToSolution, backupPath = preUndoBackup, restoredFromBackup = loaded.ResolvedPath });
            }

            // Deleted system dashboard -> re-create via TryCreateWithOriginalGuid
            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun($"Would UNDO delete (re-create) dashboard '{backupName}' ({dashboardId:D}) from '{loaded.ResolvedPath}'.",
                    new { action = "undo", status = "not_executed", dashboardId, name = backupName, backupPath = loaded.ResolvedPath });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } recreateGate)
                return recreateGate;

            var createEntity = new Entity("systemform")
            {
                ["name"] = backupName,
                ["type"] = new OptionSetValue(backupType),
                ["objecttypecode"] = string.IsNullOrWhiteSpace(backupEntity) ? "none" : backupEntity,
                ["formxml"] = xml
            };
            if (backupDescription != null)
                createEntity["description"] = backupDescription;
            if (backupActivation.HasValue)
                createEntity["formactivationstate"] = new OptionSetValue(backupActivation.Value);

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                connection.Context, orgService, createEntity, dashboardId,
                out var reusedOriginalGuid, out var fallbackWarning);

            var addedNewToSolution = false;
            if (!string.IsNullOrWhiteSpace(solutionName))
                addedNewToSolution = SolutionComponentCreateHelper.AddExistingComponent(connection.Context, orgService, createdId, SystemFormComponentType, solutionName.Trim()).IsAddToSolution;

            var publishedNew = PublishDashboard(connection, createdId, backupEntity);
            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdId:D}) preserved"
                : $"assigned NEW ID ({createdId:D}; original {dashboardId:D} fallback)";
            return McpToolResults.Success(
                $"Undid delete — re-created dashboard '{backupName}' ({guidSummary}) from '{loaded.ResolvedPath}'{PublishHelper.Suffix(publishedNew)}",
                new
                {
                    action = "undo",
                    status = PublishHelper.Status(publishedNew, "undone"),
                    dashboardId = createdId,
                    originalDashboardId = dashboardId,
                    reusedOriginalGuid,
                    fallbackWarning,
                    name = backupName,
                    published = publishedNew,
                    isAddToSolution = addedNewToSolution,
                    restoredFromBackup = loaded.ResolvedPath
                });
        }

        internal static Entity? RetrieveSystemDashboardById(IOrganizationService orgService, Guid id)
        {
            var q = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("formid", "name", "description", "type", "objecttypecode", "isdefault", "ismanaged", "canbedeleted", "formxml"),
                TopCount = 1
            };
            q.Criteria.AddCondition("formid", ConditionOperator.Equal, id);
            q.Criteria.AddCondition("type", ConditionOperator.In, StandardDashboardType, InteractiveDashboardType, PowerBiDashboardType);
            return DraftReader.Read(orgService, q)?.Entities?.FirstOrDefault();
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
            return DraftReader.Read(orgService, q)?.Entities?.FirstOrDefault();
        }

        private static object DescribeDashboard(Entity e, bool includeFormXml)
        {
            var typeVal = e.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;
            var entity = e.GetAttributeValue<string>("objecttypecode");
            return new
            {
                dashboardId = e.Id,
                scope = "system",
                name = e.GetAttributeValue<string>("name"),
                description = e.GetAttributeValue<string>("description"),
                formType = typeVal,
                kind = DetectDashboardKind(typeVal, entity, e.GetAttributeValue<string>("formxml")),
                entity = string.IsNullOrWhiteSpace(entity) || entity == "none" ? null : entity,
                isDefault = e.GetAttributeValue<bool?>("isdefault") ?? false,
                isManaged = e.GetAttributeValue<bool?>("ismanaged") ?? false,
                formXml = includeFormXml ? e.GetAttributeValue<string>("formxml") : null
            };
        }

        internal static string DetectDashboardKind(int typeVal, string? entity, string? formXml)
        {
            if (typeVal == PowerBiDashboardType)
                return "powerbi";

            if (typeVal != InteractiveDashboardType)
                return "standard";

            if (!string.IsNullOrWhiteSpace(formXml))
            {
                try
                {
                    var category = System.Xml.Linq.XDocument.Parse(formXml).Root?.Element("tabs")?.Attribute("dashboardCategory")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(category))
                        return category.StartsWith("2_", StringComparison.OrdinalIgnoreCase) ? "interactive_single" : "interactive_multi";
                }
                catch { }
            }

            return string.IsNullOrWhiteSpace(entity) || entity.Equals("none", StringComparison.OrdinalIgnoreCase)
                ? "interactive_multi"
                : "interactive_single";
        }

        internal static string ResolveFormXmlInput(string raw)
        {
            var trimmed = raw.Trim();
            if (!trimmed.StartsWith("<", StringComparison.Ordinal) && File.Exists(trimmed))
                return File.ReadAllText(trimmed);
            return trimmed;
        }

        private static string WriteDashboardEnvelopeBackup(string workspace, ConnectionBundle connection, Entity dashboard, string action)
        {
            var dashboardId = dashboard.Id;
            var name = dashboard.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            var safeAction = string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();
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
                suffixWithExt: $"{safeAction}.dashboard.json",
                data: new
                {
                    dashboardId,
                    name,
                    description = dashboard.GetAttributeValue<string>("description"),
                    type = dashboard.GetAttributeValue<OptionSetValue>("type")?.Value ?? StandardDashboardType,
                    objecttypecode = dashboard.GetAttributeValue<string>("objecttypecode") ?? "none",
                    formactivationstate = dashboard.GetAttributeValue<OptionSetValue>("formactivationstate")?.Value,
                    isDefault = dashboard.GetAttributeValue<bool?>("isdefault"),
                    formxml = dashboard.GetAttributeValue<string>("formxml") ?? ""
                });
        }

        internal static bool PublishDashboard(ConnectionBundle connection, Guid dashboardId, string? entity)
        {
            if (PublishHelper.IsPublishSuppressed)
                return false;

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
