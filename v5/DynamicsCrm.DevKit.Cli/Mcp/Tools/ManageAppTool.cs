using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.App;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SiteMap;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.ServiceModel;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageAppTool : McpToolBase
    {
        private const int EntityComponentType = 1;
        private const int WorkflowComponentType = 29;
        private const int WebResourceComponentType = 61;
        private const int ViewComponentType = 26;
        private const int ChartComponentType = 59;
        private const int SystemFormComponentType = 60;
        private const int MobileOfflineProfileComponentType = 161;
        private const int CanvasAppComponentType = 300;
        private static readonly object[] DashboardFormTypes = [0, 10, 13, 103];
        private const int SvgWebResourceType = 11;
        private const string NotPublishedNextStep =
            "Not published. Run manage_admin(resource='publish', payload={\"appmodules\":\"<AppModuleId>\"}) when ready.";
        private static readonly Guid DefaultAppIconWebResourceId = new("953b9fac-1e5e-e611-80d6-00155ded156f");
        private static XmlSchemaSet _cachedSiteMapSchemaSet;
        private static readonly object _schemaLock = new();

        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        internal string _workspaceFolder;
        internal string _envFolder = "default";
        internal string _environmentHost;
        internal Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AskUser { get; set; }

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public ManageAppTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageAppTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "List, inspect, create, update, and validate model-driven apps, edit app sitemap navigation, or restore an app from a .app.json backup.\n\n" +
            "WHEN TO USE:\n" +
            "- List/inspect model-driven apps, or create/update app metadata (name, description, icon)\n" +
            "- Apply app-scoped sitemap navigation operations, validate an app, or restore from a .app.json backup (undo) — the result's backupPath points to the pre-change snapshot; pass it as operations to action='undo' to restore\n" +
            "- Add or remove tables, system views, forms, charts, and dashboards using add_components or remove_components. Pass GUIDs or exact names, then check backupPath and published.\n" +
            "- Read docs://instructions_for_manage_app before update_navigation for operation fields, positions, and examples.\n" +
            "- App is resolved by Display Name first, then unique name/GUID; ambiguous Display Names return the candidates\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='solution_components') → solution names for create\n" +
            "- manage_admin(resource='publish') → publish other components (manage_ui(resource='app') mutations auto-publish the app)\n" +
            "- execute_webapi → blocked for appmodule/sitemap/appmodulecomponent; use this tool instead")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            McpServer server,
            [Description("'list', 'detail', 'create', 'update', 'update_navigation', 'add_components', 'remove_components', 'get_roles', 'set_roles', 'get_settings', 'set_setting', 'validate', 'undo', or 'delete'.")] string action = "detail",
            [Description("App display name, unique name, or GUID. Required except for list and create.")] string app = "",
            [Description("list only. App display/unique name contains filter.")] string app_name = "",
            [Description("Required for create. Used to resolve the solution publisher prefix.")] string solution_name = "",
            [Description("Required for create. Optional for update.")] string display_name = "",
            [Description("Optional for create. The solution publisher prefix is always prepended (e.g. 'MyApp' with solution all_in_one becomes 'all_MyApp'). If empty, derived from display_name.")] string unique_name = "",
            [Description("Optional for create/update.")] string description = null,
            [Description("Optional app icon web resource name or GUID.")] string icon_webresource = "",
            [Description("update_navigation: JSON array serialized as a string. add_item/update_item targets: entity, url, dashboard_id (alias default_dashboard), or webresource. Dashboard and WebResource items accept icon (SVG web resource name, $webresource: reference, or /WebResources/ path). See docs://instructions_for_manage_app for examples. undo: .app.json backup file path from result.backupPath.")] string operations = "",
            [Description("list/get_settings. 1-500.")] int max_records = 100,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default,
            [Description("add_components/remove_components. Table display or logical name. Required with view_ids, form_ids, or chart_ids. Add ensures the table is in the app when supplied. To remove the table itself, supply entity_name alone.")] string entity_name = "",
            [Description("add_components/remove_components. Array of system view GUIDs or exact names for entity_name.")] string[] view_ids = null,
            [Description("add_components/remove_components. Array of system form GUIDs or exact names for entity_name.")] string[] form_ids = null,
            [Description("add_components/remove_components. Array of system dashboard GUIDs or exact names.")] string[] dashboard_ids = null,
            [Description("add_components/remove_components. Array of system chart GUIDs or exact names for entity_name. Removing default-visible charts explicitly selects the remaining charts. At least one chart must remain.")] string[] chart_ids = null,
            [Description("set_roles: desired security role GUID array. [] clears configurable associations. System Administrator and System Customizer are preserved.")] string[] role_ids = null,
            [Description("get_settings/set_setting: exact setting definition unique name. Omit to list settings.")] string setting_name = null,
            [Description("set_setting: JSON Boolean, Number, or String matching the definition data type.")] JsonElement? value = null)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageAppTool(conn.OrgService, conn.Options, conn.Context)
                {
                    _envFolder = conn.EnvFolderName,
                    _environmentHost = conn.EnvironmentHost,
                    AskUser = InteractiveConfirmation.FormHandler(server)
                };
                return worker.manage_app(server, action, app, app_name, solution_name, display_name, unique_name, description, icon_webresource, operations, max_records,
                    entity_name, view_ids, form_ids, dashboard_ids, chart_ids, role_ids, setting_name, value, cancellationToken: cancellationToken);
            }, cancellationToken);
        }

        public async Task<CallToolResult> manage_app(
            McpServer server,
            [Description("'list', 'detail', 'create', 'update', 'update_navigation', 'add_components', 'remove_components', 'get_roles', 'set_roles', 'get_settings', 'set_setting', 'reset_setting', 'validate', 'undo', or 'delete'.")] string action = "detail",
            [Description("App display name, unique name, or GUID. Required except for list and create.")] string app = "",
            [Description("list only. App display/unique name contains filter.")] string app_name = "",
            [Description("Required for create. Used to resolve the solution publisher prefix.")] string solution_name = "",
            [Description("Required for create. Optional for update.")] string display_name = "",
            [Description("Optional for create. The solution publisher prefix is always prepended (e.g. 'MyApp' with solution all_in_one becomes 'all_MyApp'). If empty, derived from display_name.")] string unique_name = "",
            [Description("Optional for create/update.")] string description = null,
            [Description("Optional app icon web resource name or GUID.")] string icon_webresource = "",
            [Description("update_navigation: JSON array serialized as a string. Dashboard and WebResource add_item/update_item operations accept icon (SVG web resource name, $webresource: reference, or /WebResources/ path). See docs://instructions_for_manage_app for examples. undo: .app.json backup file path from result.backupPath.")] string operations = "",
            [Description("list/get_settings. 1-500.")] int max_records = 100,
            string entity_name = "",
            string[] view_ids = null,
            string[] form_ids = null,
            string[] dashboard_ids = null,
            string[] chart_ids = null,
            string[] role_ids = null,
            string setting_name = null,
            JsonElement? value = null,
            string[] page_ids = null,
            string[] bpf_ids = null,
            CancellationToken cancellationToken = default,
            string backup_path = "",
            string welcome_page_webresource = null,
            string setting_filter = null,
            bool? overridable_only = null,
            bool overridden_only = false,
            bool include_hidden = true,
            string[] offline_profile_ids = null,
            bool clear_description = false,
            JsonElement? settings = null,
            string[] webresource_ids = null,
            int[] component_types = null)
        {
            try
            {
                var normalizedAction = (action ?? "detail").Trim().ToLowerInvariant();

                if (string.IsNullOrWhiteSpace(_workspaceFolder) &&
                    (normalizedAction is "update" or "update_navigation" or "add_components" or "remove_components" or "undo" or "delete" ||
                     (server != null && normalizedAction is "set_setting" or "set_settings" or "reset_setting")))
                    _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);

                return normalizedAction switch
                {
                    "list" => HandleList(app_name, max_records),
                    "detail" => HandleDetail(app),
                    "get_roles" or "set_roles" => HandleAppRoles(normalizedAction, app, role_ids),
                    "get_settings" or "set_setting" or "reset_setting" => HandleAppSettings(normalizedAction, app, setting_name, value, max_records, solution_name, setting_filter, overridable_only, overridden_only, include_hidden),
                    "set_settings" => HandleAppSettingsBatch(app, settings, solution_name),
                    "create" => HandleCreateCore(solution_name, display_name, unique_name, description, icon_webresource, welcome_page_webresource),
                    "update" => HandleUpdateCore(app, display_name, description, icon_webresource, welcome_page_webresource, clear_description),
                    "update_navigation" => HandleUpdateNavigation(app, operations),
                    "add_components" or "remove_components" => HandleAppComponentsCore(
                        normalizedAction, app, entity_name, view_ids ?? [], form_ids ?? [], dashboard_ids ?? [], chart_ids ?? [], page_ids ?? [], bpf_ids ?? [], offline_profile_ids ?? [], webresource_ids ?? [], component_types ?? []),
                    "validate" => HandleValidate(app),
                    "undo" => HandleUndo(app, backup_path, solution_name),
                    "delete" => await HandleDeleteAsync(app, cancellationToken).ConfigureAwait(false),
                    _ => Error($"Invalid action '{action}'.", "Valid values: 'list', 'detail', 'create', 'update', 'update_navigation', 'add_components', 'remove_components', 'get_roles', 'set_roles', 'get_settings', 'set_setting', 'set_settings', 'reset_setting', 'validate', 'undo', 'delete'.")
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleList(string appNameFilter, int maxRecords)
        {
            maxRecords = Math.Clamp(maxRecords <= 0 ? 100 : maxRecords, 1, 500);

            var query = new QueryExpression("appmodule")
            {
                ColumnSet = new ColumnSet("appmoduleid", "appmoduleidunique", "name", "uniquename", "description"),
                TopCount = maxRecords,
                Orders = { new OrderExpression("name", OrderType.Ascending) }
            };

            if (!string.IsNullOrWhiteSpace(appNameFilter))
            {
                var filter = appNameFilter.Trim();
                var nameFilter = new FilterExpression(LogicalOperator.Or);
                nameFilter.AddCondition("name", ConditionOperator.Like, $"%{filter}%");
                nameFilter.AddCondition("uniquename", ConditionOperator.Like, $"%{filter}%");
                query.Criteria.AddFilter(nameFilter);
            }

            var apps = RetrieveAppModules(query);
            var entries = apps.Select(appEntity =>
            {
                var appModuleIdUnique = appEntity.GetAttributeValue<Guid?>("appmoduleidunique");
                return new ManageAppListEntryResult
                {
                    AppModuleId = appEntity.Id.ToString(),
                    AppModuleIdUnique = appModuleIdUnique?.ToString(),
                    Name = appEntity.GetAttributeValue<string>("name"),
                    UniqueName = appEntity.GetAttributeValue<string>("uniquename"),
                    HasSiteMap = appModuleIdUnique.HasValue && HasSiteMap(appModuleIdUnique.Value, appEntity.GetAttributeValue<string>("uniquename")),
                    Description = appEntity.GetAttributeValue<string>("description")
                };
            }).ToList();

            return Success($"Found {entries.Count} model-driven app(s).", new ManageAppResult
            {
                Action = "list",
                Status = "success",
                TotalCount = entries.Count,
                Apps = entries.Count > 0 ? entries : null
            });
        }

        private CallToolResult HandleAppRoles(string action, string app, string[] roleIds)
        {
            if (string.IsNullOrWhiteSpace(app))
                return Error($"app is required for action='{action}'. Provide an app display name, unique name, or GUID.", DiscoverAppsHint);
            var (appModule, resolveError) = ResolveApp(app.Trim());
            return resolveError ?? AppSecurityRoles.Apply(_orgService, _options, _context, action, appModule, roleIds);
        }

        private CallToolResult HandleAppSettings(string action, string app, string settingName, JsonElement? value,
            int maxRecords, string solutionName, string settingFilter = null, bool? overridableOnly = null,
            bool overriddenOnly = false, bool includeHidden = true)
        {
            if (string.IsNullOrWhiteSpace(app))
                return Error($"app is required for action='{action}'. Provide an app display name, unique name, or GUID.", DiscoverAppsHint);
            var (appModule, resolveError) = ResolveApp(app.Trim());
            return resolveError ?? AppSettings.Apply(_orgService, _options, _context, action, appModule,
                settingName, value, maxRecords, solutionName,
                settingFilter, overridableOnly, overriddenOnly, includeHidden,
                _workspaceFolder, _envFolder, _environmentHost);
        }

        private CallToolResult HandleAppSettingsBatch(string app, JsonElement? settings, string solutionName)
        {
            if (string.IsNullOrWhiteSpace(app))
                return Error("app is required for action='set_settings'. Provide an app display name, unique name, or GUID.", DiscoverAppsHint);
            var (appModule, resolveError) = ResolveApp(app.Trim());
            return resolveError ?? AppSettings.ApplyBatch(_orgService, _options, _context, appModule,
                settings, solutionName, _workspaceFolder, _envFolder, _environmentHost);
        }

        private async Task<CallToolResult> HandleDeleteAsync(string app, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(app))
                return Error("app is required for action='delete'. Provide an app display name, unique name, or GUID.",
                    DiscoverAppsHint);

            var progress = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(progress, 10, $"Resolving model-driven app '{app.Trim()}'...", cancellationToken).ConfigureAwait(false);

            var (appModule, resolveError) = ResolveApp(app.Trim());
            if (resolveError != null)
                return resolveError;

            var appName = appModule.GetAttributeValue<string>("name") ?? appModule.GetAttributeValue<string>("uniquename") ?? appModule.Id.ToString("D");
            var uniqueName = appModule.GetAttributeValue<string>("uniquename") ?? "";
            var confirmToken = !string.IsNullOrWhiteSpace(uniqueName) ? uniqueName : appName;
            var isManaged = appModule.GetAttributeValue<bool?>("ismanaged");
            if (isManaged != false)
                return Error($"Model-driven app '{confirmToken}' ({appModule.Id:D}) is managed (or ismanaged could not be verified as unmanaged) and cannot be deleted.");

            await McpDeletePipeline.ReportStageAsync(progress, 30, $"Checking deletion dependencies for app '{confirmToken}'...", cancellationToken).ConfigureAwait(false);

            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(_orgService, 80, appModule.Id);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError($"Model-driven app '{confirmToken}' ({appModule.Id:D})", depCheck);

            var appModuleIdUnique = appModule.GetAttributeValue<Guid?>("appmoduleidunique");
            var appComponents = appModuleIdUnique.HasValue ? GetAppComponents(appModuleIdUnique.Value) : [];
            var componentRefs = appComponents
                .Select(c => $"{c.GetAttributeValue<OptionSetValue>("componenttype")?.Value}:{c.GetAttributeValue<Guid?>("objectid")}")
                .ToList();
            var siteMapId = appModuleIdUnique.HasValue ? ResolveSiteMapId(appModuleIdUnique.Value, uniqueName) : null;
            var siteMap = siteMapId.HasValue ? RetrieveSiteMap(siteMapId.Value) : null;
            var siteMapXml = siteMap?.GetAttributeValue<string>("sitemapxml");
            var siteMapShared = siteMapId.HasValue && appModuleIdUnique.HasValue && IsSiteMapSharedByOtherApps(siteMapId.Value, appModuleIdUnique.Value);

            var siteMapNote = siteMapId.HasValue
                ? (siteMapShared
                    ? $"Associated SiteMap ({siteMapId.Value:D}) is shared by other apps and will NOT be deleted."
                    : $"Associated SiteMap ({siteMapId.Value:D}) will NOT be deleted automatically (backed up in snapshot). Use manage_ui(resource='sitemap', action='delete', id='{siteMapId.Value:D}') to delete it if no longer needed.")
                : "No associated SiteMap found.";

            if (_options.DryRun)
            {
                return DryRun(
                    $"Would DELETE model-driven app '{appName}' ({confirmToken}, {appModule.Id:D}). Components: {appComponents.Count}. Dependencies: 0 blocker(s). {siteMapNote}",
                    new ManageAppResult
                    {
                        Action = "delete",
                        Status = "not_executed",
                        AppModuleId = appModule.Id.ToString(),
                        AppModuleIdUnique = appModuleIdUnique?.ToString(),
                        AppName = appModule.GetAttributeValue<string>("name"),
                        UniqueName = uniqueName,
                        SiteMapId = siteMapId?.ToString(),
                        AppComponents = componentRefs.Count > 0 ? componentRefs : null,
                        Published = false
                    });
            }

            await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting 2FA confirmation to delete app '{confirmToken}'...", cancellationToken).ConfigureAwait(false);

            var envName = string.IsNullOrWhiteSpace(_envFolder) ? "default" : _envFolder;
            var shortSiteMapNote = siteMapId.HasValue ? "\n• Associated SiteMap will not be deleted." : "";
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.BypassElicitation,
                $"Delete model-driven app \"{appName}\" ({confirmToken}, {appComponents.Count} component(s)) in {envName}?{shortSiteMapNote}\n" +
                "Backup saved automatically.",
                "confirmDeleteApp",
                "Yes, delete app",
                $"Deleting model-driven app '{confirmToken}'",
                cancelledResult: new ManageAppResult
                {
                    Action = "delete",
                    Status = "not_confirmed",
                    AppModuleId = appModule.Id.ToString(),
                    AppModuleIdUnique = appModuleIdUnique?.ToString(),
                    AppName = appModule.GetAttributeValue<string>("name"),
                    UniqueName = uniqueName,
                    SiteMapId = siteMapId?.ToString(),
                    Published = false
                },
                requiredTextField: "confirmAppName",
                requiredTextTitle: $"Type '{confirmToken}' to confirm",
                expectedTextValue: confirmToken,
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup of model-driven app '{confirmToken}'...", cancellationToken).ConfigureAwait(false);

            var appRoleIds = TryReadAppModuleRoleIds(appModule.Id);
            var appSettingRows = TryReadAppSettings(appModule.Id);

            var backupPath = McpDeletePipeline.SaveJsonBackup(
                _workspaceFolder,
                _envFolder,
                McpUndoPipeline.ResolveHost(_orgService, _environmentHost),
                tool: "manage_ui",
                resourceFolder: "app",
                action: "delete",
                objectId: appModule.Id,
                objectName: appName,
                undoSupported: true,
                suffixWithExt: "delete.app.json",
                snapshot: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    appModuleId = appModule.Id,
                    appModuleIdUnique,
                    name = appModule.GetAttributeValue<string>("name"),
                    uniqueName,
                    description = appModule.GetAttributeValue<string>("description"),
                    isManaged,
                    clientType = appModule.GetAttributeValue<int?>("clienttype"),
                    navigationType = appModule.GetAttributeValue<OptionSetValue>("navigationtype")?.Value,
                    formFactor = appModule.GetAttributeValue<int?>("formfactor"),
                    webResourceId = appModule.GetAttributeValue<Guid?>("webresourceid"),
                    welcomePageId = GetGuidAttribute(appModule, "welcomepageid"),
                    siteMapId,
                    siteMapShared,
                    siteMapXml,
                    showHome = siteMap?.GetAttributeValue<bool?>("showhome"),
                    showRecents = siteMap?.GetAttributeValue<bool?>("showrecents"),
                    showPinned = siteMap?.GetAttributeValue<bool?>("showpinned"),
                    enableCollapsibleGroups = siteMap?.GetAttributeValue<bool?>("enablecollapsiblegroups"),
                    roleIds = appRoleIds,
                    appSettings = appSettingRows,
                    components = appComponents.Select(c => new
                    {
                        componentType = c.GetAttributeValue<OptionSetValue>("componenttype")?.Value,
                        objectId = c.GetAttributeValue<Guid?>("objectid"),
                        rootComponentBehavior = c.GetAttributeValue<OptionSetValue>("rootcomponentbehavior")?.Value
                    }).ToArray()
                });

            await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting model-driven app '{confirmToken}' from Dataverse...", cancellationToken).ConfigureAwait(false);

            using (progress.StartHeartbeat($"Deleting model-driven app '{confirmToken}'", 85, 100))
            {
                DataverseMutationExecutor.Delete(_context, _orgService, "appmodule", appModule.Id);
            }

            await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted model-driven app '{confirmToken}'.", cancellationToken).ConfigureAwait(false);

            return Success($"Deleted model-driven app '{appName}' ({confirmToken}, {appModule.Id:D}). {siteMapNote} Backup: {backupPath}", new ManageAppResult
            {
                Action = "delete",
                Status = "deleted",
                AppModuleId = appModule.Id.ToString(),
                AppModuleIdUnique = appModuleIdUnique?.ToString(),
                AppName = appModule.GetAttributeValue<string>("name"),
                UniqueName = uniqueName,
                SiteMapId = siteMapId?.ToString(),
                BackupPath = backupPath,
                Published = true
            });
        }

        private bool IsSiteMapSharedByOtherApps(Guid siteMapId, Guid currentAppModuleIdUnique) =>
            SiteMapDelete.FindLiveReferencingApps(_orgService, siteMapId, currentAppModuleIdUnique).Count > 0;

        private CallToolResult HandleDetail(string app)
        {
            if (string.IsNullOrWhiteSpace(app))
                return Error("app is required for action='detail'. Provide an app display name, unique name, or GUID.",
                    DiscoverAppsHint);

            var (appModule, resolveError) = ResolveApp(app.Trim());
            if (resolveError != null)
                return resolveError;

            var appModuleIdUnique = appModule.GetAttributeValue<Guid?>("appmoduleidunique");
            var siteMapId = appModuleIdUnique.HasValue
                ? ResolveSiteMapId(appModuleIdUnique.Value, appModule.GetAttributeValue<string>("uniquename"))
                : null;
            var siteMap = siteMapId.HasValue ? RetrieveSiteMap(siteMapId.Value) : null;
            var siteMapXml = siteMap?.GetAttributeValue<string>("sitemapxml");
            var navigationTree = FormatNavigationTree(siteMapXml);
            var navigationAreas = ParseNavigationAreas(siteMapXml);
            var navigationOptions = BuildNavigationOptionsResult(siteMap);
            var welcomePageId = GetGuidAttribute(appModule, "welcomepageid");
            var welcomePageName = welcomePageId.HasValue ? ResolveWebResourceName(welcomePageId.Value) : null;
            var iconWebResourceId = GetGuidAttribute(appModule, "webresourceid");
            var iconWebResourceName = iconWebResourceId.HasValue ? ResolveWebResourceName(iconWebResourceId.Value) : null;
            var navigationType = appModule.GetAttributeValue<OptionSetValue>("navigationtype")?.Value switch
            {
                0 => "SingleSession",
                1 => "MultiSession",
                int other => other.ToString(),
                _ => null
            };
            var appComponents = appModuleIdUnique.HasValue
                ? GetAppComponents(appModuleIdUnique.Value)
                : [];

            var componentRefs = appComponents
                .Select(c => $"{c.GetAttributeValue<OptionSetValue>("componenttype")?.Value}:{c.GetAttributeValue<Guid?>("objectid")}")
                .ToList();
            var appName = appModule.GetAttributeValue<string>("name") ?? appModule.GetAttributeValue<string>("uniquename");

            return Success($"App '{appName}' ({appModule.Id}). SiteMap: {(siteMapId.HasValue ? siteMapId.Value.ToString() : "none")}. Components: {appComponents.Count}. Navigation areas: {navigationAreas.Count}.", new ManageAppResult
            {
                Action = "detail",
                Status = "success",
                AppModuleId = appModule.Id.ToString(),
                AppModuleIdUnique = appModuleIdUnique?.ToString(),
                AppName = appModule.GetAttributeValue<string>("name"),
                UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                Description = appModule.GetAttributeValue<string>("description"),
                IconWebResourceId = iconWebResourceId?.ToString(),
                IconWebResourceName = iconWebResourceName,
                NavigationType = navigationType,
                WelcomePageId = welcomePageId?.ToString(),
                WelcomePageName = welcomePageName,
                SiteMapId = siteMapId?.ToString(),
                NavigationOptions = navigationOptions,
                NavigationTree = navigationAreas.Count > 0 || string.IsNullOrWhiteSpace(navigationTree) ? null : navigationTree,
                NavigationAreas = navigationAreas.Count > 0 ? navigationAreas : null,
                AppComponents = componentRefs.Count > 0 ? componentRefs : null
            });
        }

        private CallToolResult HandleCreate(string solutionName, string displayName, string uniqueName,
            string description, string iconWebResource) =>
            HandleCreateCore(solutionName, displayName, uniqueName, description, iconWebResource, null);

        private CallToolResult HandleCreateCore(string solutionName, string displayName, string uniqueName,
            string description, string iconWebResource, string welcomePageWebResource)
        {
            if (string.IsNullOrWhiteSpace(solutionName))
                return Error("solution_name is required for action='create'.",
                    "Provide the unique or display name of the solution that will contain the app.");
            if (string.IsNullOrWhiteSpace(displayName))
                return Error("display_name is required for action='create'.",
                    "Provide the app display name shown to users.");

            var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim());
            if (!solResult.IsSuccess)
            {
                if (solResult.Status == ResolveStatus.Ambiguous)
                    return Error(solResult.Error.Split("\r\n")[0], "Re-call with a more specific solution_name value.", new ManageAppResult
                    {
                        Action = "create",
                        Status = "blocked_solution_resolution",
                        SolutionMatches = solResult.Candidates?.Select(c => new AppMatchEntry
                        {
                            DisplayName = c.DisplayName ?? "",
                            UniqueName = c.UniqueName ?? "",
                            Id = c.Id?.ToString()
                        }).ToList(),
                        Published = false
                    });
                return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");
            }

            var appUniqueName = string.IsNullOrWhiteSpace(uniqueName)
                ? $"{solResult.Prefix}_{SanitizeUniqueName(displayName)}"
                : uniqueName.Trim();
            if (!appUniqueName.StartsWith(solResult.Prefix + "_", StringComparison.OrdinalIgnoreCase))
                appUniqueName = $"{solResult.Prefix}_{SanitizeUniqueName(appUniqueName)}";
            if (appUniqueName.Length > 40)
                appUniqueName = appUniqueName.Substring(0, 40);

            if (AppUniqueNameExists(appUniqueName))
                return Error($"Model-driven app unique_name '{appUniqueName}' already exists.",
                    "Use action='update' to modify the existing app.");

            var iconId = ResolveIconWebResourceId(iconWebResource, out var iconError);
            if (iconError != null)
                return Error(iconError, "Provide an existing image web resource name/GUID (allowed types: png, jpg, gif, svg, ico), or omit icon_webresource to use the default icon.");

            Guid? welcomePageId = null;
            if (!string.IsNullOrWhiteSpace(welcomePageWebResource) &&
                !string.Equals(welcomePageWebResource.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            {
                welcomePageId = ResolveWelcomePageWebResourceId(welcomePageWebResource, out var welcomeError);
                if (welcomeError != null)
                    return Error(welcomeError, "Provide an existing HTML web resource name/GUID (webresourcetype = 1), or omit welcome_page_webresource.");
            }

            var baseLanguage = McpHelper.GetBaseLanguageCode(_orgService);
            var starterSiteMapXml = BuildStarterSiteMapXml(baseLanguage);
            var (xsdErrors, xsdWarnings) = ValidateSiteMapXml(starterSiteMapXml);
            if (xsdErrors.Count > 0)
                return Error("Starter sitemap XML failed XSD validation — app was not created.", "The tool-generated starter sitemap is invalid; report this as a tool bug.", details: new ManageAppResult
                {
                    Action = "create",
                    Status = "blocked_validation",
                    Validated = true,
                    ValidationErrors = xsdErrors,
                    ValidationWarnings = xsdWarnings.Count > 0 ? xsdWarnings : null,
                    Published = false,
                    NextStep = NotPublishedNextStep
                });

            if (_options.DryRun)
                return DryRun(
                    $"Would create app '{displayName.Trim()}' ({appUniqueName}) in solution '{solResult.UniqueName}'. Published: yes.",
                    new ManageAppResult
                    {
                        Action = "create",
                        Status = "not_executed",
                        AppName = displayName.Trim(),
                        UniqueName = appUniqueName,
                        SolutionUniqueName = solResult.UniqueName,
                        Published = false
                    });

            var appModuleIdUnique = Guid.NewGuid();
            var appModule = new Entity("appmodule")
            {
                ["appmoduleidunique"] = appModuleIdUnique,
                ["name"] = displayName.Trim(),
                ["uniquename"] = appUniqueName,
                ["webresourceid"] = iconId,
                ["clienttype"] = 4,
                ["formfactor"] = 1,
                ["isdefault"] = false,
                ["navigationtype"] = new OptionSetValue(0),
                ["publisherid"] = new EntityReference("publisher", solResult.PublisherId)
            };
            if (!string.IsNullOrWhiteSpace(description))
                appModule["description"] = description.Trim();
            if (welcomePageId.HasValue)
                appModule["welcomepageid"] = welcomePageId.Value;

            var appModuleId = DataverseMutationExecutor.Create(_context, _orgService, appModule);
            var createdApp = RetrieveCreatedApp(appModuleId, appUniqueName);
            appModuleIdUnique = createdApp.GetAttributeValue<Guid>("appmoduleidunique");

            var siteMap = new Entity("sitemap")
            {
                ["sitemapname"] = $"{displayName.Trim()} SiteMap",
                ["sitemapnameunique"] = $"{appUniqueName}SiteMap",
                ["sitemapxml"] = starterSiteMapXml
            };
            var siteMapId = DataverseMutationExecutor.Create(_context, _orgService, siteMap);

            var starterComponents = BuildEntityAppComponents("account");
            starterComponents.Insert(0, new EntityReference("sitemap", siteMapId));
            AddAppComponents(appModuleId, starterComponents);

            var appSolutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                _context, _orgService, appModuleId, 80, solResult.UniqueName, addRequiredComponents: true);
            var siteMapSolutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                _context, _orgService, siteMapId, 62, solResult.UniqueName, addRequiredComponents: true);

            var published = PublishAppModule(appModuleId);

            var validation = ValidateApp(appModuleId);

            var addedSolutionComponents = new List<string>();
            if (appSolutionResult.IsAddToSolution) addedSolutionComponents.Add("appmodule");
            if (siteMapSolutionResult.IsAddToSolution) addedSolutionComponents.Add("sitemap");
            if (!string.IsNullOrWhiteSpace(appSolutionResult.AddToSolutionWarning))
                addedSolutionComponents.Add($"appmodule warning: {appSolutionResult.AddToSolutionWarning}");
            if (!string.IsNullOrWhiteSpace(siteMapSolutionResult.AddToSolutionWarning))
                addedSolutionComponents.Add($"sitemap warning: {siteMapSolutionResult.AddToSolutionWarning}");

            var warnings = MergeWarnings(validation.Warnings, xsdWarnings);
            var text = $"Created app '{displayName.Trim()}' ({appUniqueName}) in solution '{solResult.UniqueName}'{PublishSuffix(published)}" +
                (validation.Errors?.Count > 0 ? " Validation failed." : "") +
                (warnings?.Count > 0 ? $" {warnings.Count} validation warning(s)." : "");

            return CompleteMutation(text, "created", published, validation, new ManageAppResult
            {
                Action = "create",
                AppModuleId = appModuleId.ToString(),
                AppModuleIdUnique = appModuleIdUnique.ToString(),
                AppName = displayName.Trim(),
                UniqueName = appUniqueName,
                SiteMapId = siteMapId.ToString(),
                SolutionUniqueName = solResult.UniqueName,
                Validated = true,
                ValidationErrors = validation.Errors,
                ValidationWarnings = MergeWarnings(validation.Warnings, xsdWarnings),
                AddedAppComponents = DescribeEntityAppComponents("account", starterComponents, includeSitemap: true),
                AddedSolutionComponents = addedSolutionComponents.Count > 0 ? addedSolutionComponents : null
            });
        }

        private CallToolResult HandleUpdate(string app, string displayName, string description,
            string iconWebResource) =>
            HandleUpdateCore(app, displayName, description, iconWebResource, null, false);

        private CallToolResult HandleUpdateCore(string app, string displayName, string description,
            string iconWebResource, string welcomePageWebResource, bool clearDescription = false)
        {
            if (string.IsNullOrWhiteSpace(app))
                return Error("app is required for action='update'. Provide an app display name, unique name, or GUID.",
                    DiscoverAppsHint);

            var (appModule, resolveError) = ResolveApp(app.Trim());
            if (resolveError != null)
                return resolveError;

            var hasName = !string.IsNullOrWhiteSpace(displayName);
            var hasDescription = clearDescription || !string.IsNullOrWhiteSpace(description);
            var hasIcon = !string.IsNullOrWhiteSpace(iconWebResource);
            var hasWelcomePage = welcomePageWebResource != null;
            if (!hasName && !hasDescription && !hasIcon && !hasWelcomePage)
                return Error("action='update' requires at least one of display_name, description, icon_webresource, or welcome_page_webresource.",
                    "Provide the value(s) to change; omitting all fields is a no-op.");

            var update = new Entity("appmodule", appModule.Id);
            var changes = new List<string>();
            if (hasName)
            {
                update["name"] = displayName.Trim();
                changes.Add($"name='{displayName.Trim()}'");
            }
            if (hasDescription)
            {
                var trimmedDesc = clearDescription ? "" : (description ?? "").Trim();
                update["description"] = trimmedDesc;
                changes.Add(trimmedDesc.Length == 0 ? "description cleared" : "description updated");
            }
            if (hasIcon)
            {
                var trimmedIcon = iconWebResource.Trim();
                if (string.Equals(trimmedIcon, "default", StringComparison.OrdinalIgnoreCase))
                {
                    update["webresourceid"] = DefaultAppIconWebResourceId;
                    changes.Add("icon_webresource reset to default");
                }
                else
                {
                    var iconId = ResolveIconWebResourceId(trimmedIcon, out var iconError);
                    if (iconError != null)
                        return Error(iconError, "Provide an existing image web resource name/GUID (allowed types: png, jpg, gif, svg, ico), 'default' to reset to the default icon, or omit icon_webresource.");
                    update["webresourceid"] = iconId;
                    changes.Add($"icon_webresource='{trimmedIcon}'");
                }
            }
            if (hasWelcomePage)
            {
                var trimmedWelcome = welcomePageWebResource.Trim();
                if (string.IsNullOrEmpty(trimmedWelcome) || string.Equals(trimmedWelcome, "none", StringComparison.OrdinalIgnoreCase))
                {
                    update["welcomepageid"] = null;
                    changes.Add("welcome_page_webresource cleared");
                }
                else
                {
                    var welcomeId = ResolveWelcomePageWebResourceId(trimmedWelcome, out var welcomeError);
                    if (welcomeError != null)
                        return Error(welcomeError, "Provide an existing HTML web resource name/GUID (webresourcetype = 1), or '' / 'none' to clear.");
                    update["welcomepageid"] = welcomeId.Value;
                    changes.Add($"welcome_page_webresource='{trimmedWelcome}'");
                }
            }

            if (_options.DryRun)
                return DryRun(
                    $"Would update app '{appModule.GetAttributeValue<string>("name")}' with: {string.Join(", ", changes)}. Published: yes.",
                    new ManageAppResult
                    {
                        Action = "update",
                        Status = "not_executed",
                        AppModuleId = appModule.Id.ToString(),
                        AppName = appModule.GetAttributeValue<string>("name"),
                        UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                        Published = false
                    });

            // Snapshot only when actually mutating
            var backupPath = SaveAppSnapshot(appModule, action: "update");

            DataverseMutationExecutor.Update(_context, _orgService, update);
            var published = PublishAppModule(appModule.Id);
            var refreshQuery = new QueryExpression("appmodule")
            {
                ColumnSet = new ColumnSet("appmoduleid", "appmoduleidunique", "name", "uniquename", "description", "webresourceid", "welcomepageid"),
                TopCount = 1
            };
            refreshQuery.Criteria.AddCondition("appmoduleid", ConditionOperator.Equal, appModule.Id);
            var refreshed = RetrieveAppModules(refreshQuery).FirstOrDefault()
                ?? throw new InvalidOperationException($"App '{appModule.Id}' could not be retrieved after update.");
            var validation = ValidateApp(refreshed.Id);
            var refreshedWelcomeId = GetGuidAttribute(refreshed, "welcomepageid");

            var text = $"Updated app '{refreshed.GetAttributeValue<string>("name")}' ({refreshed.GetAttributeValue<string>("uniquename")}){(published ? " and published" : "")}: {string.Join(", ", changes)}." +
                PublishTrailingNote(published) +
                (validation.Errors?.Count > 0 ? " Validation failed." : "") +
                (validation.Warnings?.Count > 0 ? $" {validation.Warnings.Count} validation warning(s)." : "");

            return CompleteMutation(text, "updated", published, validation, new ManageAppResult
            {
                Action = "update",
                AppModuleId = refreshed.Id.ToString(),
                AppModuleIdUnique = refreshed.GetAttributeValue<Guid>("appmoduleidunique").ToString(),
                AppName = refreshed.GetAttributeValue<string>("name"),
                UniqueName = refreshed.GetAttributeValue<string>("uniquename"),
                WelcomePageId = refreshedWelcomeId?.ToString(),
                WelcomePageName = refreshedWelcomeId.HasValue ? ResolveWebResourceName(refreshedWelcomeId.Value) : null,
                SiteMapId = ResolveSiteMapId(refreshed.GetAttributeValue<Guid>("appmoduleidunique"), refreshed.GetAttributeValue<string>("uniquename"))?.ToString(),
                Validated = true,
                ValidationErrors = validation.Errors,
                ValidationWarnings = validation.Warnings,
                BackupPath = backupPath
            });
        }

        private CallToolResult HandleValidate(string app)
        {
            if (string.IsNullOrWhiteSpace(app))
                return Error("app is required for action='validate'. Provide an app display name, unique name, or GUID.",
                    DiscoverAppsHint);

            var (appModule, resolveError) = ResolveApp(app.Trim());
            if (resolveError != null)
                return resolveError;

            var validation = ValidateApp(appModule.Id);
            var text = $"Validated app '{appModule.GetAttributeValue<string>("name")}' ({appModule.Id}): {validation.Status}." +
                (validation.Errors?.Count > 0 ? $" {validation.Errors.Count} error(s)." : "") +
                (validation.Warnings?.Count > 0 ? $" {validation.Warnings.Count} warning(s)." : "");

            return Success(text, new ManageAppResult
            {
                Action = "validate",
                Status = validation.Status,
                AppModuleId = appModule.Id.ToString(),
                AppModuleIdUnique = appModule.GetAttributeValue<Guid?>("appmoduleidunique")?.ToString(),
                AppName = appModule.GetAttributeValue<string>("name"),
                UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                Validated = true,
                ValidationErrors = validation.Errors,
                ValidationWarnings = validation.Warnings
            });
        }

        private CallToolResult HandleUpdateNavigation(string app, string operations)
        {
            if (string.IsNullOrWhiteSpace(app))
                return Error("app is required for action='update_navigation'. Provide an app display name, unique name, or GUID.",
                    DiscoverAppsHint);
            if (string.IsNullOrWhiteSpace(operations))
                return Error("operations is required for action='update_navigation'.",
                    "Provide a JSON array of navigation operations, e.g. [{\"action\":\"add_group\",\"area\":\"area_default\",\"id\":\"group_x\",\"title\":\"X\"}].");
            if (!operations.TrimStart().StartsWith("["))
                return Error("update_navigation only accepts operation JSON arrays. Raw sitemap XML and backup paths are not supported by this action.",
                    "Pass a JSON array of navigation operations, e.g. [{\"action\":\"add_group\",\"area\":\"area_default\",\"id\":\"group_x\",\"title\":\"X\"}]. To restore from a backup, use action='undo'.");

            var (appModule, resolveError) = ResolveApp(app.Trim());
            if (resolveError != null)
                return resolveError;

            var appModuleIdUnique = appModule.GetAttributeValue<Guid?>("appmoduleidunique");
            if (!appModuleIdUnique.HasValue)
                return Error($"App '{appModule.GetAttributeValue<string>("name")}' has no appmoduleidunique.",
                    "The app record is incomplete; re-create it with manage_ui(resource='app', action='create') or fix it in the app designer.");

            var siteMapId = ResolveSiteMapId(appModuleIdUnique.Value, appModule.GetAttributeValue<string>("uniquename"));
            if (!siteMapId.HasValue)
                return Error($"App '{appModule.GetAttributeValue<string>("name")}' has no sitemap component.",
                    "Create the app with manage_ui(resource='app', action='create') so a starter sitemap is generated.");

            var currentSiteMap = RetrieveSiteMap(siteMapId.Value);
            var currentSiteMapXml = currentSiteMap?.GetAttributeValue<string>("sitemapxml");
            if (string.IsNullOrWhiteSpace(currentSiteMapXml))
                return Error($"Sitemap '{siteMapId}' has no sitemapxml content.",
                    "The sitemap record is empty; edit it in the app designer or re-create the app with manage_ui(resource='app', action='create').");

            var ops = JsonSerializer.Deserialize<List<JsonElement>>(operations);
            if (ops == null || ops.Count == 0)
                return Error("operations must be a non-empty JSON array.",
                    "Provide at least one navigation operation, e.g. [{\"action\":\"add_group\",\"area\":\"area_default\",\"id\":\"group_x\",\"title\":\"X\"}].");

            var (normalizedOps, operationNameErrors) = NormalizeNavigationEntityReferences(ops);
            if (operationNameErrors.Count > 0)
                return Error("Navigation name resolution failed.",
                    "Display Name contains is resolved first, then logical/schema contains. Use a more specific entity value when matches are ambiguous.",
                    new ManageAppResult
                    {
                        Action = "update_navigation",
                        Status = "blocked_entity_resolution",
                        AppModuleId = appModule.Id.ToString(),
                        AppName = appModule.GetAttributeValue<string>("name"),
                        UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                        ValidationErrors = operationNameErrors,
                        Published = false
                    });
            ops = normalizedOps;

            AppNavigationOperationsResult navResult;
            try
            {
                var doc = XDocument.Parse(currentSiteMapXml);
                navResult = AppNavigationOperationsHelper.ApplyOperations(
                    doc, ops, McpHelper.GetBaseLanguageCode(_orgService));
            }
            catch (AppNavigationOperationException ex)
            {
                return string.IsNullOrWhiteSpace(ex.Action)
                    ? Error($"Navigation operation failed: {ex.Message}", ex.Hint)
                    : Error($"Navigation operation '{ex.Action}' failed: {ex.Message}", ex.Hint);
            }

            var entityComponentErrors = new List<string>();
            var entityComponentRefs = new EntityReferenceCollection();
            foreach (var entityName in navResult.AddedEntities.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var component in BuildEntityAppComponents(entityName))
                        entityComponentRefs.Add(component);
                }
                catch (Exception ex)
                {
                    entityComponentErrors.Add($"{entityName}: {ex.Message}");
                }
            }
            if (entityComponentErrors.Count > 0)
                return Error($"Entity validation failed — navigation not updated. {string.Join("; ", entityComponentErrors)}", "Fix the listed entity references and re-call with the same operations.", details: new ManageAppResult
                {
                    Action = "update_navigation",
                    Status = "blocked_entity_validation",
                    AppModuleId = appModule.Id.ToString(),
                    AppModuleIdUnique = appModuleIdUnique.Value.ToString(),
                    AppName = appModule.GetAttributeValue<string>("name"),
                    UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                    SiteMapId = siteMapId.Value.ToString(),
                    ValidationErrors = entityComponentErrors,
                    Published = false,
                    NextStep = NotPublishedNextStep
                });

            var (xsdErrors, xsdWarnings) = ValidateSiteMapXml(navResult.ModifiedSiteMapXml);
            if (xsdErrors.Count > 0)
                return Error($"Updated sitemap XML failed XSD validation — navigation not updated. {string.Join("; ", xsdErrors)}", "Fix the listed sitemap schema errors in the operations and re-call.", details: new ManageAppResult
                {
                    Action = "update_navigation",
                    Status = "blocked_validation",
                    AppModuleId = appModule.Id.ToString(),
                    AppModuleIdUnique = appModuleIdUnique.Value.ToString(),
                    AppName = appModule.GetAttributeValue<string>("name"),
                    UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                    SiteMapId = siteMapId.Value.ToString(),
                    Validated = true,
                    ValidationErrors = xsdErrors,
                    ValidationWarnings = xsdWarnings.Count > 0 ? xsdWarnings : null,
                    Published = false,
                    OperationsCount = ops.Count,
                    NavigationChanged = navResult.HasChanges,
                    ChangedOperations = navResult.ChangedOperations,
                    NoOpOperations = navResult.NoOpOperations,
                    OperationSummaries = navResult.OperationSummaries,
                    NextStep = NotPublishedNextStep
                });

            var iconError = ValidateNavigationIcons(navResult.ItemIconNames);
            if (iconError != null)
                return Error(iconError, "Use the exact name of an existing SVG web resource, its '$webresource:' reference, or its '/WebResources/' path.");

            var pageComponents = new EntityReferenceCollection();
            var addedComponents = new List<string>(navResult.AddedEntities);
            var pageItems = navResult.ComponentItems.Where(item => item.Document != null).ToList();
            if (pageItems.Count > 0)
            {
                var existing = GetAppComponents(appModuleIdUnique.Value)
                    .Select(c => (c.GetAttributeValue<OptionSetValue>("componenttype")?.Value, c.GetAttributeValue<Guid>("objectid")))
                    .ToHashSet();
                var targets = pageItems
                    .Select(item => ((string)item.Attribute("DefaultDashboard"), (string)item.Attribute("Url"), (string)item.Attribute("Page")))
                    .Distinct();
                bool? supportsWebResourceComponents = null;
                foreach (var (dashboard, url, page) in targets)
                {
                    var (reference, componentType, error) = ResolveNavigationPage(dashboard, url, page);
                    if (error != null)
                        return Error(error, "Provide an existing system dashboard GUID, web resource name, or custom/generative page name.");

                    if (!existing.Add((componentType, reference.Id)))
                        continue;
                    // $webresource creates a SiteMap dependency even when the app component type is unavailable.
                    if (componentType == WebResourceComponentType)
                    {
                        supportsWebResourceComponents ??= SupportsWebResourceAppComponents();
                        if (supportsWebResourceComponents == false)
                            continue;
                    }

                    pageComponents.Add(reference);
                    addedComponents.Add($"{reference.LogicalName}:{reference.Id:D}");
                }
            }

            var navOptionUpdates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            void CheckNavFlag(string col, bool? requested)
            {
                if (!requested.HasValue) return;
                if (currentSiteMap.GetAttributeValue<bool?>(col) != requested.Value)
                    navOptionUpdates[col] = requested.Value;
            }
            CheckNavFlag("showhome", navResult.ShowHome);
            CheckNavFlag("showrecents", navResult.ShowRecents);
            CheckNavFlag("showpinned", navResult.ShowPinned);
            CheckNavFlag("enablecollapsiblegroups", navResult.EnableCollapsibleGroups);
            var effectiveNavChanged = navResult.HasXmlChanges || navOptionUpdates.Count > 0;
            var effectiveNavOptions = navResult.HasNavigationOptionChanges
                ? new ManageAppNavigationOptionsResult
                {
                    ShowHome = navResult.ShowHome ?? currentSiteMap.GetAttributeValue<bool?>("showhome"),
                    ShowRecents = navResult.ShowRecents ?? currentSiteMap.GetAttributeValue<bool?>("showrecents"),
                    ShowPinned = navResult.ShowPinned ?? currentSiteMap.GetAttributeValue<bool?>("showpinned"),
                    EnableCollapsibleGroups = navResult.EnableCollapsibleGroups ?? currentSiteMap.GetAttributeValue<bool?>("enablecollapsiblegroups")
                }
                : null;

            if (_options.DryRun)
            {
                var previewText = $"Would update navigation of app '{appModule.GetAttributeValue<string>("name")}' with {ops.Count} operation(s): {navResult.ChangedOperations} changed, {navResult.NoOpOperations} no-op.";
                return DryRun(previewText, new ManageAppResult
                {
                    Action = "update_navigation",
                    Status = "not_executed",
                    AppModuleId = appModule.Id.ToString(),
                    AppModuleIdUnique = appModuleIdUnique.Value.ToString(),
                    AppName = appModule.GetAttributeValue<string>("name"),
                    UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                    SiteMapId = siteMapId.Value.ToString(),
                    NavigationOptions = effectiveNavOptions,
                    Published = false,
                    OperationsCount = ops.Count,
                    NavigationChanged = effectiveNavChanged,
                    ChangedOperations = navResult.ChangedOperations,
                    NoOpOperations = navResult.NoOpOperations,
                    OperationSummaries = navResult.OperationSummaries,
                    AddedAppComponents = addedComponents.Count > 0 ? addedComponents : null
                });
            }

            if (!effectiveNavChanged && pageComponents.Count == 0)
            {
                var noOpText = $"No changes for app '{appModule.GetAttributeValue<string>("name")}': all {ops.Count} navigation operation(s) already satisfied — sitemap update and publish skipped.";

                return Success(noOpText, new ManageAppResult
                {
                    Action = "update_navigation",
                    Status = "no_changes",
                    AppModuleId = appModule.Id.ToString(),
                    AppModuleIdUnique = appModuleIdUnique.Value.ToString(),
                    AppName = appModule.GetAttributeValue<string>("name"),
                    UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                    SiteMapId = siteMapId.Value.ToString(),
                    NavigationOptions = effectiveNavOptions,
                    BackupPath = null,
                    Validated = true,
                    ValidationWarnings = xsdWarnings.Count > 0 ? xsdWarnings : null,
                    Published = false,
                    OperationsCount = ops.Count,
                    NavigationChanged = false,
                    ChangedOperations = 0,
                    NoOpOperations = ops.Count,
                    OperationSummaries = navResult.OperationSummaries
                });
            }

            // Snapshot only when actually mutating
            var backupPath = SaveAppSnapshot(appModule, action: "update_navigation");

            // Associate page components first so a retry never sees a new page pointing at a missing component.
            if (pageComponents.Count > 0)
                AddAppComponents(appModule.Id, pageComponents);

            if (effectiveNavChanged)
            {
                var updateSiteMap = new Entity("sitemap", siteMapId.Value)
                {
                    // Dataverse validates sitemapxml on every sitemap Update (0x8004F402 if omitted).
                    ["sitemapxml"] = navResult.HasXmlChanges ? navResult.ModifiedSiteMapXml : currentSiteMapXml
                };
                foreach (var kvp in navOptionUpdates)
                    updateSiteMap[kvp.Key] = kvp.Value;
                DataverseMutationExecutor.Update(_context, _orgService, updateSiteMap);
            }

            if (entityComponentRefs.Count > 0)
                AddAppComponents(appModule.Id, entityComponentRefs);

            var published = PublishHelper.PublishTargeted(_context, _orgService, new PublishTargetedPayload
            {
                AppModuleIds = [appModule.Id],
                SiteMapId = siteMapId.Value
            });

            var validation = ValidateApp(appModule.Id);
            var text = $"Updated navigation of app '{appModule.GetAttributeValue<string>("name")}'{(published ? " and published" : "")}: {navResult.ChangedOperations} changed, {navResult.NoOpOperations} no-op." +
                PublishTrailingNote(published) +
                (validation.Errors?.Count > 0 ? " Validation failed." : "") +
                (MergeWarnings(validation.Warnings, xsdWarnings)?.Count > 0 ? $" {MergeWarnings(validation.Warnings, xsdWarnings).Count} validation warning(s)." : "");

            return CompleteMutation(text, "updated", published, validation, new ManageAppResult
            {
                Action = "update_navigation",
                AppModuleId = appModule.Id.ToString(),
                AppModuleIdUnique = appModuleIdUnique.Value.ToString(),
                AppName = appModule.GetAttributeValue<string>("name"),
                UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                SiteMapId = siteMapId.Value.ToString(),
                NavigationOptions = effectiveNavOptions,
                Validated = true,
                ValidationErrors = validation.Errors,
                ValidationWarnings = MergeWarnings(validation.Warnings, xsdWarnings),
                BackupPath = backupPath,
                NextStep = published ? null : "Publish the app from Power Apps App Designer to apply the saved navigation changes.",
                OperationsCount = ops.Count,
                NavigationChanged = effectiveNavChanged,
                ChangedOperations = navResult.ChangedOperations,
                NoOpOperations = navResult.NoOpOperations,
                OperationSummaries = navResult.OperationSummaries,
                AddedAppComponents = addedComponents.Count > 0 ? addedComponents : null
            });
        }

        private CallToolResult HandleAppComponents(string action, string app, string entityName,
            string[] views, string[] forms, string[] dashboards, string[] charts) =>
            HandleAppComponentsCore(action, app, entityName, views, forms, dashboards, charts, [], [], []);

        private CallToolResult HandleAppComponentsCore(string action, string app, string entityName,
            string[] views, string[] forms, string[] dashboards, string[] charts, string[] pages, string[] bpfs,
            string[] offlineProfiles = null, string[] webResources = null, int[] componentTypes = null)
        {
            pages ??= [];
            bpfs ??= [];
            offlineProfiles ??= [];
            webResources ??= [];
            componentTypes ??= [];
            if (webResources.Length > 0 || componentTypes.Contains(WebResourceComponentType))
            {
                return Error(
                    $"Web Resources (component type {WebResourceComponentType} / webresource_ids) are blocked for action='{action}' because Dataverse AddAppComponents does not document standalone Web Resource component membership.",
                    "Use manage_ui(resource='app', action='update_navigation') to add a SiteMap SubArea referencing the web resource (e.g. {\"action\":\"add_item\",\"area\":\"<area>\",\"group\":\"<group>\",\"webresource\":\"<webresource_name>\",\"label\":\"<title>\"}).",
                    new ManageAppResult
                    {
                        Action = action,
                        Status = "blocked_unsupported_component",
                        Published = false
                    });
            }
            if (string.IsNullOrWhiteSpace(app))
                return Error($"app is required for action='{action}'. Provide an app display name, unique name, or GUID.", DiscoverAppsHint);
            var add = action == "add_components";
            var hasEntity = !string.IsNullOrWhiteSpace(entityName);
            var noSelectors = views.Length + forms.Length + dashboards.Length + charts.Length + pages.Length + bpfs.Length + offlineProfiles.Length == 0;
            if (noSelectors && !hasEntity)
                return Error($"At least one component is required for action='{action}'.",
                    "Supply entity_name for a table or view_ids, form_ids, chart_ids, dashboard_ids, page_ids, bpf_ids, or offline_profile_ids as an array of GUIDs or names.");
            if (views.Concat(forms).Concat(dashboards).Concat(charts).Concat(pages).Concat(bpfs).Concat(offlineProfiles).Any(string.IsNullOrWhiteSpace))
                return Error("Component selectors must be non-empty GUIDs or names.");
            if (!hasEntity && charts.Length > 0)
                return Error($"entity_name is required with chart_ids for action='{action}'.",
                    "Provide the table display name or logical name.");
            if (!hasEntity && (views.Length > 0 || forms.Length > 0))
                return Error($"entity_name is required with view_ids or form_ids for action='{action}'.",
                    "Provide the table display name or logical name.");

            var (appModule, resolveError) = ResolveApp(app.Trim());
            if (resolveError != null)
                return resolveError;

            EntityMetadata entityMetadata = null;
            if (hasEntity)
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(_orgService, entityName.Trim(), "manage_ui(resource='app')");
                if (!resolved.IsSuccess)
                    return Error(resolved.Error, "Use inspect_metadata(resource='tables') to find the table's logical name.");
                entityMetadata = resolved.Value;
            }

            var logicalName = entityMetadata?.LogicalName;
            var components = ResolveComponentSelectors(views, logicalName, "view")
                .Concat(ResolveComponentSelectors(forms, logicalName, "form"))
                .Concat(ResolveComponentSelectors(dashboards, logicalName, "dashboard", rejectTableScopedDashboards: add && !hasEntity))
                .Concat(ResolveComponentSelectors(charts, logicalName, "chart"))
                .Concat(ResolvePageSelectors(pages))
                .Concat(ResolveBpfSelectors(bpfs))
                .Concat(ResolveOfflineProfileSelectors(offlineProfiles))
                .Distinct().ToList();
            var tableId = entityMetadata?.MetadataId;
            var removeCharts = !add && charts.Length > 0;
            if (hasEntity && (add || noSelectors || removeCharts) && (!tableId.HasValue || tableId == Guid.Empty))
                return Error($"Entity metadata id not found for '{logicalName}'.");
            if (hasEntity && (add || noSelectors))
                components.Insert(0, new AppComponent(EntityComponentType, tableId.Value));
            return ApplyComponentMembership(appModule, components, _ => add,
                new ManageAppResult { Action = action, EntityName = logicalName }, removeCharts ? tableId : null);
        }

        private IEnumerable<AppComponent> ResolvePageSelectors(string[] selectors)
        {
            foreach (var selector in selectors.Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var query = new QueryExpression("canvasapp") { ColumnSet = new ColumnSet("canvasappid", "name"), TopCount = 2 };
                if (Guid.TryParse(selector, out var id))
                    query.Criteria.AddCondition("canvasappid", ConditionOperator.Equal, id);
                else
                {
                    var orFilter = query.Criteria.AddFilter(LogicalOperator.Or);
                    orFilter.AddCondition("name", ConditionOperator.Equal, selector);
                    orFilter.AddCondition("displayname", ConditionOperator.Equal, selector);
                }

                var matches = _orgService.RetrieveMultiple(query).Entities;
                if (matches.Count == 0)
                    throw new ArgumentException($"Custom/Generative Page '{selector}' was not found. Use inspect_metadata(resource='pages') to discover available pages.");
                if (matches.Count > 1)
                    throw new ArgumentException($"Page name '{selector}' is ambiguous. Use its GUID. Matches: {string.Join(", ", matches.Select(row => row.Id))}.");
                yield return new AppComponent(CanvasAppComponentType, matches[0].Id);
            }
        }

        private IEnumerable<AppComponent> ResolveBpfSelectors(string[] selectors)
        {
            foreach (var selector in selectors.Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var query = new QueryExpression("workflow") { ColumnSet = new ColumnSet("workflowid", "name"), TopCount = 2 };
                query.Criteria.AddCondition("category", ConditionOperator.Equal, 4); // Business Process Flow
                if (Guid.TryParse(selector, out var id))
                    query.Criteria.AddCondition("workflowid", ConditionOperator.Equal, id);
                else
                    query.Criteria.AddCondition("name", ConditionOperator.Equal, selector);

                var matches = _orgService.RetrieveMultiple(query).Entities;
                if (matches.Count == 0)
                    throw new ArgumentException($"Business Process Flow '{selector}' was not found. Use inspect_automation(resource='bpfs') to discover available BPFs.");
                if (matches.Count > 1)
                    throw new ArgumentException($"BPF name '{selector}' is ambiguous. Use its GUID. Matches: {string.Join(", ", matches.Select(row => row.Id))}.");
                yield return new AppComponent(WorkflowComponentType, matches[0].Id);
            }
        }

        private IEnumerable<AppComponent> ResolveOfflineProfileSelectors(string[] selectors)
        {
            foreach (var selector in selectors.Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var query = new QueryExpression("mobileofflineprofile") { ColumnSet = new ColumnSet("mobileofflineprofileid", "name"), TopCount = 2 };
                if (Guid.TryParse(selector, out var id))
                    query.Criteria.AddCondition("mobileofflineprofileid", ConditionOperator.Equal, id);
                else
                    query.Criteria.AddCondition("name", ConditionOperator.Equal, selector);

                var matches = _orgService.RetrieveMultiple(query).Entities;
                if (matches.Count == 0)
                    throw new ArgumentException($"Mobile Offline Profile '{selector}' was not found. Use manage_ui(resource='offline_profile', action='list') to discover available profiles.");
                if (matches.Count > 1)
                    throw new ArgumentException($"Mobile Offline Profile name '{selector}' is ambiguous. Use its GUID. Matches: {string.Join(", ", matches.Select(row => row.Id))}.");
                yield return new AppComponent(MobileOfflineProfileComponentType, matches[0].Id);
            }
        }

        private IEnumerable<AppComponent> ResolveComponentSelectors(string[] selectors, string table, string kind, bool rejectTableScopedDashboards = false)
        {
            var (logicalName, idAttribute, scopeAttribute, componentType) = kind switch
            {
                "view" => ("savedquery", "savedqueryid", "returnedtypecode", ViewComponentType),
                "chart" => ("savedqueryvisualization", "savedqueryvisualizationid", "primaryentitytypecode", ChartComponentType),
                _ => ("systemform", "formid", "objecttypecode", SystemFormComponentType)
            };
            var isDashboard = kind == "dashboard";
            foreach (var selector in selectors.Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var query = new QueryExpression(logicalName)
                {
                    ColumnSet = isDashboard ? new ColumnSet("objecttypecode", "name") : new ColumnSet(false),
                    TopCount = 2
                };
                if (Guid.TryParse(selector, out var id))
                    query.Criteria.AddCondition(idAttribute, ConditionOperator.Equal, id);
                else
                    query.Criteria.AddCondition("name", ConditionOperator.Equal, selector);

                if (componentType == SystemFormComponentType)
                    query.Criteria.AddCondition("type", isDashboard ? ConditionOperator.In : ConditionOperator.NotIn, DashboardFormTypes);

                if (table != null)
                {
                    if (isDashboard)
                    {
                        // A dashboard can be scoped to a table or shared across the app.
                        var scope = query.Criteria.AddFilter(LogicalOperator.Or);
                        scope.AddCondition("objecttypecode", ConditionOperator.Equal, table);
                        scope.AddCondition("objecttypecode", ConditionOperator.Null);
                    }
                    else
                        query.Criteria.AddCondition(scopeAttribute, ConditionOperator.Equal, table);
                }

                var matches = _orgService.RetrieveMultiple(query).Entities;
                var tableScope = table == null ? "" : $" for table '{table}'";
                if (isDashboard && table != null)
                    tableScope += " or across the app";
                if (matches.Count == 0)
                    throw new ArgumentException($"System {kind} '{selector}' was not found{tableScope}.");
                if (matches.Count > 1)
                    throw new ArgumentException($"System {kind} name '{selector}' is ambiguous{tableScope}. Use its GUID. Matches: {string.Join(", ", matches.Select(row => row.Id))}.");
                if (isDashboard && rejectTableScopedDashboards)
                {
                    var dashEntity = matches[0].GetAttributeValue<string>("objecttypecode")?.Trim();
                    if (!string.IsNullOrEmpty(dashEntity) && !dashEntity.Equals("none", StringComparison.OrdinalIgnoreCase))
                    {
                        var dashLabel = matches[0].GetAttributeValue<string>("name") ?? matches[0].Id.ToString("D");
                        throw new ArgumentException(
                            $"Table-specific dashboard '{dashLabel}' ({matches[0].Id:D}, objecttypecode='{dashEntity}') cannot be added as a global app dashboard via dashboard_ids because it belongs to its parent table and can prevent UCI from surfacing global System Dashboards. Pass entity_name='{dashEntity}' to associate it via its parent table, or create a global dashboard with objecttypecode='none' (omit entity_name on dashboard create).");
                    }
                }
                yield return new AppComponent(componentType, matches[0].Id);
            }
        }

        private CallToolResult ApplyComponentMembership(Entity app, IReadOnlyList<AppComponent> scope,
            Func<AppComponent, bool> shouldBePresent, ManageAppResult result, Guid? chartRemovalTableId = null)
        {
            var appIdUnique = app.GetAttributeValue<Guid?>("appmoduleidunique");
            var name = app.GetAttributeValue<string>("name");
            if (!appIdUnique.HasValue)
                return Error($"App '{name}' has no appmoduleidunique.",
                    "The app record is incomplete; re-create it with manage_ui(resource='app', action='create') or fix it in the app designer.");

            var existing = GetAppComponents(appIdUnique.Value);
            var membership = existing.Select(row => new AppComponent(row.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0,
                row.GetAttributeValue<Guid>("objectid"))).ToHashSet();
            var (chartsToKeep, defaultChartsToRemove, chartError) = PlanChartRemoval(chartRemovalTableId, result.EntityName, scope, membership);
            if (chartError != null)
                return chartError;

            var add = scope.Where(component => shouldBePresent(component) && !membership.Contains(component)).Concat(chartsToKeep).ToList();
            var remove = scope.Where(component => !shouldBePresent(component) && membership.Contains(component)).ToList();
            var changes = add.Concat(remove).ToList();
            var removedComponents = remove.Concat(defaultChartsToRemove).Select(component => component.ToString()).ToList();

            result.AppModuleId = app.Id.ToString();
            result.AppModuleIdUnique = appIdUnique.Value.ToString();
            result.AppName = name;
            result.UniqueName = app.GetAttributeValue<string>("uniquename");
            result.OperationsCount = scope.Count + chartsToKeep.Count;
            result.ChangedOperations = changes.Count + defaultChartsToRemove.Count;
            result.NoOpOperations = result.OperationsCount - result.ChangedOperations;
            result.Published = false;

            if (_options.DryRun)
            {
                result.Status = "not_executed";
                result.AddedAppComponents = add.Count > 0 ? add.Select(component => component.ToString()).ToList() : null;
                result.RemovedAppComponents = removedComponents.Count > 0 ? removedComponents : null;
                var preview = defaultChartsToRemove.Count > 0
                    ? $"Would explicitly select {chartsToKeep.Count} remaining chart(s) and remove {removedComponents.Count} component(s) on app '{name}'."
                    : $"Would add {add.Count} and remove {remove.Count} explicit component(s) on app '{name}'.";
                return DryRun(preview, result);
            }

            if (changes.Count == 0)
            {
                result.Status = "no_changes";
                return Success($"App '{name}' already has the requested explicit component membership.", result);
            }

            _context.AssertMutationAllowed(result.Action);
            var snapshotAction = result.Action == "undo" ? "pre_undo" : (result.Action ?? "components");
            result.BackupPath = SaveAppSnapshot(app, existing, changes, action: snapshotAction);
            try
            {
                if (add.Count > 0)
                {
                    AddAppComponents(app.Id, new EntityReferenceCollection(add.Select(component => ToComponentReference(component, result.EntityName)).ToList()));
                    result.AddedAppComponents = add.Select(component => component.ToString()).ToList();
                    if (defaultChartsToRemove.Count > 0)
                        result.RemovedAppComponents = defaultChartsToRemove.Select(component => component.ToString()).ToList();
                }
                if (remove.Count > 0)
                {
                    DataverseMutationExecutor.Execute(_context, _orgService, new RemoveAppComponentsRequest
                    {
                        AppId = app.Id,
                        Components = new EntityReferenceCollection(remove.Select(component => ToComponentReference(component, result.EntityName)).ToList())
                    });
                    result.RemovedAppComponents = removedComponents;
                }
            }
            catch (Exception ex)
            {
                var confirmedChanges = (result.AddedAppComponents?.Count ?? 0) + (result.RemovedAppComponents?.Count ?? 0);
                result.ChangedOperations = confirmedChanges;
                result.NextStep = "Inspect the app with manage_ui(resource='app', action='detail') before retrying, or pass backupPath to action='undo'.";
                result.Status = confirmedChanges == 0 ? "component_update_failed" : "component_update_partial";
                var message = $"Component update for app '{name}' failed: {ex.Message}";
                return confirmedChanges == 0 ? Error(message, result.NextStep, details: result) : Partial(message, result);
            }

            var published = PublishAppModule(app.Id);
            var validation = ValidateApp(app.Id);
            result.Validated = true;
            result.ValidationErrors = validation.Errors;
            result.ValidationWarnings = validation.Warnings;
            var summary = defaultChartsToRemove.Count > 0
                ? $"Explicitly selected {chartsToKeep.Count} remaining chart(s) and removed {removedComponents.Count} component(s) on app '{name}'"
                : $"Added {add.Count} and removed {remove.Count} explicit component(s) on app '{name}'";
            var text = summary +
                PublishSuffix(published) +
                (validation.Errors?.Count > 0 ? " Validation failed." : "");
            return CompleteMutation(text, result.Action == "undo" ? "restored" : "updated", published, validation, result);
        }

        private (List<AppComponent> ChartsToKeep, List<AppComponent> DefaultChartsToRemove, CallToolResult Error) PlanChartRemoval(
            Guid? tableId, string table, IReadOnlyList<AppComponent> scope, HashSet<AppComponent> membership)
        {
            if (!tableId.HasValue || !membership.Contains(new AppComponent(EntityComponentType, tableId.Value)))
                return ([], [], null);

            var query = new QueryExpression("savedqueryvisualization") { ColumnSet = new ColumnSet(false) };
            query.Criteria.AddCondition("primaryentitytypecode", ConditionOperator.Equal, table);
            var tableCharts = RetrieveComponentRows(query, "savedqueryvisualizationid")
                .Select(chart => new AppComponent(ChartComponentType, chart.Id)).ToList();
            var explicitCharts = tableCharts.Where(membership.Contains).ToList();
            var requestedRemovals = scope.Where(component => component.Type == ChartComponentType).ToHashSet();
            var visibleCharts = explicitCharts.Count > 0 ? explicitCharts : tableCharts;
            var chartsToRemove = visibleCharts.Where(requestedRemovals.Contains).ToList();
            if (chartsToRemove.Count == 0)
                return ([], [], null);

            var remaining = visibleCharts.Where(chart => !requestedRemovals.Contains(chart)).ToList();

            // An empty chart selection enables all of the table's system charts in Dataverse.
            if (remaining.Count == 0)
                return ([], [], Error($"Cannot remove these charts from '{table}': at least one system chart must remain selected in the app.",
                    "Dataverse displays all system charts when the selection is empty. Keep at least one chart selected."));

            return explicitCharts.Count > 0
                ? ([], [], null)
                : (remaining, chartsToRemove, null);
        }

        private CallToolResult RestoreComponentSnapshot(Entity app, ManageAppSnapshot snapshot, string path)
        {
            var scope = snapshot.ComponentScope.Select(entry => entry?.ToComponent()).ToList();
            if (snapshot.AppComponents == null || scope.Count == 0 || scope.Any(component => !component.HasValue))
                return Error("Backup contains an invalid app component scope.",
                    "Use an unmodified .app.json backup from backupPath of a previous manage_ui(resource='app') mutation.");

            var original = snapshot.AppComponents.Select(entry => entry?.ToComponent()).ToHashSet();
            return ApplyComponentMembership(app, scope.Select(component => component.Value).Distinct().ToList(), component => original.Contains(component),
                new ManageAppResult { Action = "undo", RestoredFromBackup = path });
        }

        private CallToolResult HandleUndo(string app, string backupFile, string solutionName = "")
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgService, _environmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupFile,
                _workspaceFolder,
                expectedResource: "app",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".app.json");
            if (loadError != null)
                return loadError;

            var backupFullPath = loaded.ResolvedPath;
            if (string.Equals(loaded.Envelope.Action, "delete", StringComparison.OrdinalIgnoreCase))
                return HandleUndoDeleteApp(app, loaded, solutionName);

            if (string.IsNullOrWhiteSpace(app))
            {
                var inferredId = McpUndoPipeline.GetString(loaded.Envelope.Data, "appModuleId");
                if (!string.IsNullOrWhiteSpace(inferredId))
                    app = inferredId;
                else
                    return Error("app is required for action='undo'. Provide an app display name, unique name, or GUID.", DiscoverAppsHint);
            }

            var (appModule, resolveError) = ResolveApp(app.Trim());
            if (resolveError != null)
                return resolveError;

            var backupKind = McpUndoPipeline.GetString(loaded.Envelope.Data, "kind");
            if (string.Equals(backupKind, AppSettings.SettingSnapshotKind, StringComparison.Ordinal))
                return AppSettings.Undo(_orgService, _options, _context, appModule, loaded);
            if (string.Equals(backupKind, AppSettings.SettingBatchSnapshotKind, StringComparison.Ordinal))
                return AppSettings.UndoBatch(_orgService, _options, _context, appModule, loaded);

            var appModuleIdUnique = appModule.GetAttributeValue<Guid?>("appmoduleidunique");
            if (!appModuleIdUnique.HasValue)
                return Error($"App '{appModule.GetAttributeValue<string>("name")}' has no appmoduleidunique.",
                    "The app record is incomplete; re-create it with manage_ui(resource='app', action='create') or fix it in the app designer.");

            var siteMapId = ResolveSiteMapId(appModuleIdUnique.Value, appModule.GetAttributeValue<string>("uniquename"));
            CallToolResult MissingSiteMap() => Error($"App '{appModule.GetAttributeValue<string>("name")}' has no sitemap component.",
                "Create the app with manage_ui(resource='app', action='create') so a starter sitemap is generated.");

            var snapshot = loaded.Envelope.Data.Deserialize<ManageAppSnapshot>(McpUndoPipeline.EnvelopeJsonOptions);
            if (snapshot == null || !string.Equals(snapshot.Kind, "manage_app.snapshot", StringComparison.Ordinal))
                return Error("backup file is not a manage_ui(resource='app') snapshot.",
                    "Use a .app.json file written by manage_ui(resource='app').");
            if (!Guid.TryParse(snapshot.AppModuleId, out var backupAppModuleId) || backupAppModuleId != appModule.Id)
                return Error(
                    $"backup app ID does not match current app. BackupAppModuleId: {snapshot.AppModuleId}. CurrentAppModuleId: {appModule.Id}.",
                    "Re-call with the app the backup was taken from, or pick a backup whose appModuleId matches this app.");
            if (snapshot.ComponentScope != null)
                return RestoreComponentSnapshot(appModule, snapshot, backupFullPath);

            var currentName = appModule.GetAttributeValue<string>("name");
            var currentDescription = appModule.GetAttributeValue<string>("description");
            var currentIconId = GetGuidAttribute(appModule, "webresourceid");
            var currentWelcomePageId = GetGuidAttribute(appModule, "welcomepageid");
            var appUpdate = new Entity("appmodule", appModule.Id);
            var restoredAppFields = new List<string>();
            if (!string.IsNullOrWhiteSpace(snapshot.AppName) &&
                !string.Equals(snapshot.AppName, currentName, StringComparison.Ordinal))
            {
                appUpdate["name"] = snapshot.AppName;
                restoredAppFields.Add($"name='{snapshot.AppName}'");
            }
            if (snapshot.Description != null &&
                !string.Equals(snapshot.Description, currentDescription ?? "", StringComparison.Ordinal))
            {
                appUpdate["description"] = snapshot.Description;
                restoredAppFields.Add("description");
            }
            if (Guid.TryParse(snapshot.IconWebResourceId, out var snapshotIconId) &&
                snapshotIconId != currentIconId)
            {
                appUpdate["webresourceid"] = snapshotIconId;
                restoredAppFields.Add("icon");
            }
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(loaded.Envelope.Data, "welcomePageId", out _))
            {
                Guid? snapshotWelcomeId = Guid.TryParse(snapshot.WelcomePageId, out var parsedWelcome) ? parsedWelcome : null;
                if (snapshotWelcomeId != currentWelcomePageId)
                {
                    appUpdate["welcomepageid"] = snapshotWelcomeId.HasValue ? (object)snapshotWelcomeId.Value : null;
                    restoredAppFields.Add("welcome_page");
                }
            }

            var hasSiteMapXml = !string.IsNullOrWhiteSpace(snapshot.SiteMapXml);
            var hasNavOptionRestore = snapshot.ShowHome.HasValue || snapshot.ShowRecents.HasValue || snapshot.ShowPinned.HasValue || snapshot.EnableCollapsibleGroups.HasValue;
            if ((hasSiteMapXml || hasNavOptionRestore) && !siteMapId.HasValue)
                return MissingSiteMap();
            if (!hasSiteMapXml && !hasNavOptionRestore && restoredAppFields.Count == 0)
            {
                if (!siteMapId.HasValue)
                    return MissingSiteMap();
                return Error("backup does not contain sitemapxml.",
                    "The backup file is incomplete; use a different .app.json backup from backupPath of a previous manage_ui(resource='app') mutation.");
            }

            var xsdWarnings = new List<string>();
            if (hasSiteMapXml)
            {
                var (xsdErrors, warnings) = ValidateSiteMapXml(snapshot.SiteMapXml);
                xsdWarnings = warnings;
                if (xsdErrors.Count > 0)
                    return Error($"Backup sitemap XML failed XSD validation — undo not applied. {string.Join("; ", xsdErrors)}", "The backup's sitemap no longer passes schema validation; use a newer backup or fix the sitemap via update_navigation.", details: new ManageAppResult
                    {
                        Action = "undo",
                        Status = "blocked_validation",
                        AppModuleId = appModule.Id.ToString(),
                        AppModuleIdUnique = appModuleIdUnique.Value.ToString(),
                        AppName = appModule.GetAttributeValue<string>("name"),
                        UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                        SiteMapId = siteMapId?.ToString(),
                        RestoredFromBackup = backupFullPath,
                        Validated = true,
                        ValidationErrors = xsdErrors,
                        ValidationWarnings = xsdWarnings.Count > 0 ? xsdWarnings : null,
                        Published = false,
                        NextStep = NotPublishedNextStep
                    });
            }

            if (_options.DryRun)
            {
                var previewTarget = restoredAppFields.Count > 0 && hasSiteMapXml
                    ? "metadata and navigation"
                    : (restoredAppFields.Count > 0 ? $"metadata ({string.Join(", ", restoredAppFields)})" : "navigation");
                var previewText = $"Would undo app '{currentName}' {previewTarget} from backup '{backupFullPath}'.";
                return DryRun(previewText, new ManageAppResult
                {
                    Action = "undo",
                    Status = "not_executed",
                    AppModuleId = appModule.Id.ToString(),
                    AppModuleIdUnique = appModuleIdUnique.Value.ToString(),
                    AppName = currentName,
                    UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                    SiteMapId = siteMapId?.ToString(),
                    RestoredFromBackup = backupFullPath,
                    Published = false
                });
            }

            var currentBackupPath = SaveAppSnapshot(appModule, action: "pre_undo");

            if (restoredAppFields.Count > 0)
                DataverseMutationExecutor.Update(_context, _orgService, appUpdate);
            if (hasSiteMapXml || hasNavOptionRestore)
            {
                var siteMapRestore = new Entity("sitemap", siteMapId.Value);
                var restoreXml = hasSiteMapXml
                    ? snapshot.SiteMapXml
                    : RetrieveSiteMap(siteMapId.Value)?.GetAttributeValue<string>("sitemapxml");
                if (!string.IsNullOrWhiteSpace(restoreXml))
                    siteMapRestore["sitemapxml"] = restoreXml;
                if (snapshot.ShowHome.HasValue) siteMapRestore["showhome"] = snapshot.ShowHome.Value;
                if (snapshot.ShowRecents.HasValue) siteMapRestore["showrecents"] = snapshot.ShowRecents.Value;
                if (snapshot.ShowPinned.HasValue) siteMapRestore["showpinned"] = snapshot.ShowPinned.Value;
                if (snapshot.EnableCollapsibleGroups.HasValue) siteMapRestore["enablecollapsiblegroups"] = snapshot.EnableCollapsibleGroups.Value;
                DataverseMutationExecutor.Update(_context, _orgService, siteMapRestore);
            }
            var published = PublishAppModule(appModule.Id);

            var validation = ValidateApp(appModule.Id);
            var effectiveAppName = restoredAppFields.Count > 0 && !string.IsNullOrWhiteSpace(snapshot.AppName)
                ? snapshot.AppName
                : currentName;
            var restoredScopeLabel = restoredAppFields.Count > 0 && hasSiteMapXml
                ? $"metadata ({string.Join(", ", restoredAppFields)}) and navigation"
                : (restoredAppFields.Count > 0 ? $"metadata ({string.Join(", ", restoredAppFields)})" : "navigation");
            var text = $"Undid app '{effectiveAppName}' {restoredScopeLabel} from backup '{backupFullPath}'{PublishSuffix(published)}" +
                (validation.Errors?.Count > 0 ? " Validation failed." : "") +
                (MergeWarnings(validation.Warnings, xsdWarnings)?.Count > 0 ? $" {MergeWarnings(validation.Warnings, xsdWarnings).Count} validation warning(s)." : "");

            var summaries = new List<string>();
            if (restoredAppFields.Count > 0)
                summaries.Add($"Undid app metadata ({string.Join(", ", restoredAppFields)}) from manage_ui(resource='app') snapshot");
            if (hasSiteMapXml)
                summaries.Add("Undid sitemap XML from manage_ui(resource='app') snapshot");

            return CompleteMutation(text, "undone", published, validation, new ManageAppResult
            {
                Action = "undo",
                AppModuleId = appModule.Id.ToString(),
                AppModuleIdUnique = appModuleIdUnique.Value.ToString(),
                AppName = effectiveAppName,
                UniqueName = appModule.GetAttributeValue<string>("uniquename"),
                SiteMapId = siteMapId?.ToString(),
                Validated = true,
                ValidationErrors = validation.Errors,
                ValidationWarnings = MergeWarnings(validation.Warnings, xsdWarnings),
                BackupPath = currentBackupPath,
                RestoredFromBackup = backupFullPath,
                OperationSummaries = summaries
            });
        }

        private CallToolResult HandleUndoDeleteApp(string appSelector, LoadedBackupEnvelope loaded, string solutionName)
        {
            var data = loaded.Envelope.Data;
            var backupAppId = McpUndoPipeline.GetGuid(data, "appModuleId") ?? Guid.Empty;
            var name = McpUndoPipeline.GetString(data, "name") ?? "Restored App";
            var uniqueName = McpUndoPipeline.GetString(data, "uniqueName") ?? "";
            var description = McpUndoPipeline.GetString(data, "description");
            var clientType = McpUndoPipeline.GetInt(data, "clientType") ?? 4;
            var navigationType = McpUndoPipeline.GetInt(data, "navigationType") ?? 0;
            var formFactor = McpUndoPipeline.GetInt(data, "formFactor") ?? 1;
            var webResourceId = McpUndoPipeline.GetGuid(data, "webResourceId") ?? DefaultAppIconWebResourceId;
            var welcomePageId = McpUndoPipeline.GetGuid(data, "welcomePageId");
            var backupSiteMapId = McpUndoPipeline.GetGuid(data, "siteMapId");
            var siteMapXml = McpUndoPipeline.GetString(data, "siteMapXml", "sitemapxml");
            var showHome = McpUndoPipeline.GetBool(data, "showHome");
            var showRecents = McpUndoPipeline.GetBool(data, "showRecents");
            var showPinned = McpUndoPipeline.GetBool(data, "showPinned");
            var enableCollapsibleGroups = McpUndoPipeline.GetBool(data, "enableCollapsibleGroups");

            if (!string.IsNullOrWhiteSpace(appSelector) &&
                Guid.TryParse(appSelector.Trim(), out var requestedAppId) &&
                backupAppId != Guid.Empty && requestedAppId != backupAppId)
            {
                return Error($"Backup file belongs to app '{backupAppId:D}', not '{requestedAppId:D}'.");
            }

            if (_options.DryRun)
                return DryRun($"Would UNDO delete (re-create) model-driven app '{name}' ({uniqueName}, {backupAppId:D}) from '{loaded.ResolvedPath}'.",
                    new ManageAppResult
                    {
                        Action = "undo",
                        Status = "not_executed",
                        AppModuleId = backupAppId == Guid.Empty ? null : backupAppId.ToString(),
                        AppName = name,
                        UniqueName = uniqueName,
                        SiteMapId = backupSiteMapId?.ToString(),
                        RestoredFromBackup = loaded.ResolvedPath,
                        Published = false
                    });

            var appEntity = new Entity("appmodule")
            {
                ["name"] = name,
                ["uniquename"] = uniqueName,
                ["webresourceid"] = webResourceId,
                ["clienttype"] = clientType,
                ["formfactor"] = formFactor,
                ["navigationtype"] = new OptionSetValue(navigationType)
            };
            if (description != null) appEntity["description"] = description;
            if (welcomePageId.HasValue) appEntity["welcomepageid"] = welcomePageId.Value;

            var warnings = new List<string>();
            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                _context, _orgService, appEntity, backupAppId,
                out var reusedOriginalGuid, out var fallbackWarning);
            if (!string.IsNullOrWhiteSpace(fallbackWarning))
                warnings.Add(fallbackWarning);

            Guid? effectiveSiteMapId = null;
            var componentsToAdd = new EntityReferenceCollection();

            if (backupSiteMapId.HasValue && TryEntityExists("sitemap", "sitemapid", backupSiteMapId.Value))
            {
                effectiveSiteMapId = backupSiteMapId.Value;
                componentsToAdd.Add(new EntityReference("sitemap", backupSiteMapId.Value));
            }
            else if (!string.IsNullOrWhiteSpace(siteMapXml))
            {
                var smEntity = new Entity("sitemap")
                {
                    ["sitemapname"] = name,
                    ["sitemapnameunique"] = string.IsNullOrWhiteSpace(uniqueName) ? name : uniqueName,
                    ["sitemapxml"] = siteMapXml
                };
                if (showHome.HasValue) smEntity["showhome"] = showHome.Value;
                if (showRecents.HasValue) smEntity["showrecents"] = showRecents.Value;
                if (showPinned.HasValue) smEntity["showpinned"] = showPinned.Value;
                if (enableCollapsibleGroups.HasValue) smEntity["enablecollapsiblegroups"] = enableCollapsibleGroups.Value;
                effectiveSiteMapId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                    _context, _orgService, smEntity, backupSiteMapId ?? Guid.Empty, out _, out var smWarn);
                if (!string.IsNullOrWhiteSpace(smWarn)) warnings.Add(smWarn);
                componentsToAdd.Add(new EntityReference("sitemap", effectiveSiteMapId.Value));
            }

            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "components", out var compsEl) &&
                compsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in compsEl.EnumerateArray())
                {
                    var ct = McpUndoPipeline.GetInt(item, "componentType");
                    var oid = McpUndoPipeline.GetGuid(item, "objectId");
                    if (!ct.HasValue || !oid.HasValue) continue;
                    var logical = ct.Value switch
                    {
                        EntityComponentType => "entity",
                        ViewComponentType => "savedquery",
                        ChartComponentType => "savedqueryvisualization",
                        SystemFormComponentType => "systemform",
                        WorkflowComponentType => "workflow",
                        MobileOfflineProfileComponentType => "mobileofflineprofile",
                        CanvasAppComponentType => "canvasapp",
                        62 => "sitemap",
                        _ => null
                    };
                    if (logical == null || logical == "sitemap") continue;
                    componentsToAdd.Add(new EntityReference(logical, oid.Value));
                }
            }

            if (componentsToAdd.Count > 0)
            {
                try
                {
                    DataverseMutationExecutor.Execute(_context, _orgService, new AddAppComponentsRequest
                    {
                        AppId = createdId,
                        Components = componentsToAdd
                    });
                }
                catch (Exception ex)
                {
                    warnings.Add($"AddAppComponents warning: {ex.Message}");
                }
            }

            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "roleIds", out var rolesEl) &&
                rolesEl.ValueKind == JsonValueKind.Array)
            {
                var roleRefs = new EntityReferenceCollection();
                foreach (var r in rolesEl.EnumerateArray())
                {
                    if (r.ValueKind == JsonValueKind.String && Guid.TryParse(r.GetString(), out var rid) && rid != Guid.Empty)
                        roleRefs.Add(new EntityReference("role", rid));
                }
                if (roleRefs.Count > 0)
                {
                    try
                    {
                        DataverseMutationExecutor.Associate(_context, _orgService, "appmodule", createdId,
                            new Relationship("appmoduleroles_association"), roleRefs);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Could not restore app security roles: {ex.Message}");
                    }
                }
            }

            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "appSettings", out var settingsEl) &&
                settingsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in settingsEl.EnumerateArray())
                {
                    var defId = McpUndoPipeline.GetGuid(s, "settingDefinitionId");
                    var val = McpUndoPipeline.GetString(s, "value");
                    if (!defId.HasValue) continue;
                    try
                    {
                        DataverseMutationExecutor.Create(_context, _orgService, new Entity("appsetting")
                        {
                            ["parentappmoduleid"] = new EntityReference("appmodule", createdId),
                            ["settingdefinitionid"] = new EntityReference("settingdefinition", defId.Value),
                            ["value"] = val ?? ""
                        });
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Could not restore app setting '{defId.Value:D}': {ex.Message}");
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var resolvedSol = SolutionResolverHelper.Resolve(_orgService, solutionName, requireUnmanaged: true);
                if (resolvedSol.IsSuccess && !string.IsNullOrWhiteSpace(resolvedSol.UniqueName))
                    SolutionComponentCreateHelper.AddExistingComponent(_context, _orgService, createdId, 80, resolvedSol.UniqueName);
            }

            var published = PublishAppModule(createdId);
            var validation = ValidateApp(createdId);
            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdId:D}) preserved"
                : $"assigned NEW ID ({createdId:D}; original {backupAppId:D} fallback)";
            var text = $"Undid delete — re-created model-driven app '{name}' ({guidSummary}) from '{loaded.ResolvedPath}'{PublishSuffix(published)}";

            return CompleteMutation(text, "undone", published, validation, new ManageAppResult
            {
                Action = "undo",
                AppModuleId = createdId.ToString(),
                AppName = name,
                UniqueName = uniqueName,
                SiteMapId = effectiveSiteMapId?.ToString(),
                Validated = true,
                ValidationErrors = validation.Errors,
                ValidationWarnings = MergeWarnings(validation.Warnings, warnings),
                RestoredFromBackup = loaded.ResolvedPath
            });
        }

        private bool TryEntityExists(string logicalName, string idColumn, Guid id)
        {
            try
            {
                var q = new QueryExpression(logicalName) { ColumnSet = new ColumnSet(idColumn), TopCount = 1 };
                q.Criteria.AddCondition(idColumn, ConditionOperator.Equal, id);
                return _orgService.RetrieveMultiple(q).Entities.Count > 0;
            }
            catch { return false; }
        }

        private Guid[] TryReadAppModuleRoleIds(Guid appModuleId)
        {
            try
            {
                var q = new QueryExpression("appmoduleroles") { ColumnSet = new ColumnSet("roleid") };
                q.Criteria.AddCondition("appmoduleid", ConditionOperator.Equal, appModuleId);
                var rows = _orgService.RetrieveMultiple(q)?.Entities;
                return (rows == null ? Enumerable.Empty<Entity>() : rows)
                    .Select(e => GetGuidAttribute(e, "roleid"))
                    .Where(g => g.HasValue && g.Value != Guid.Empty)
                    .Select(g => g!.Value)
                    .Distinct()
                    .ToArray();
            }
            catch { return []; }
        }

        private object[] TryReadAppSettings(Guid appModuleId)
        {
            try
            {
                var q = new QueryExpression("appsetting")
                {
                    ColumnSet = new ColumnSet("appsettingid", "settingdefinitionid", "value", "uniquename")
                };
                q.Criteria.AddCondition("parentappmoduleid", ConditionOperator.Equal, appModuleId);
                var rows = _orgService.RetrieveMultiple(q)?.Entities;
                return (rows == null ? Enumerable.Empty<Entity>() : rows)
                    .Select(e => (object)new
                    {
                        id = e.Id,
                        settingDefinitionId = e.GetAttributeValue<EntityReference>("settingdefinitionid")?.Id,
                        uniqueName = e.GetAttributeValue<string>("uniquename"),
                        value = e.GetAttributeValue<string>("value")
                    })
                    .ToArray();
            }
            catch { return []; }
        }

        private const string DiscoverAppsHint = "Use manage_ui(resource='app', action='list') to discover apps.";

        private (Entity AppModule, CallToolResult Error) ResolveApp(string app)
        {
            if (Guid.TryParse(app, out var appModuleId))
            {
                var queryById = new QueryExpression("appmodule")
                {
                    ColumnSet = new ColumnSet("appmoduleid", "appmoduleidunique", "name", "uniquename", "description", "webresourceid", "welcomepageid", "ismanaged", "clienttype", "navigationtype", "formfactor"),
                    TopCount = 1
                };
                queryById.Criteria.AddCondition("appmoduleid", ConditionOperator.Equal, appModuleId);
                var match = RetrieveAppModules(queryById).FirstOrDefault();
                return match != null
                    ? (match, null)
                    : (null, Error($"No model-driven app found for GUID '{app}'.", DiscoverAppsHint));
            }

            var query = new QueryExpression("appmodule")
            {
                ColumnSet = new ColumnSet("appmoduleid", "appmoduleidunique", "name", "uniquename", "description", "webresourceid", "welcomepageid", "ismanaged", "clienttype", "navigationtype", "formfactor"),
                TopCount = 10,
                Criteria = new FilterExpression(LogicalOperator.Or)
            };
            query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{app}%");
            query.Criteria.AddCondition("uniquename", ConditionOperator.Like, $"%{app}%");
            query.Orders.Add(new OrderExpression("name", OrderType.Ascending));

            var matches = RetrieveAppModules(query);
            if (matches.Count == 0)
                return (null, Error($"No model-driven app found matching '{app}'.", DiscoverAppsHint));

            var result = DisplayNameFirstResolver.Resolve(
                app,
                matches.Select(match => new DisplayNameFirstCandidate<Entity>
                {
                    Value = match,
                    DisplayName = match.GetAttributeValue<string>("name"),
                    UniqueName = match.GetAttributeValue<string>("uniquename"),
                    Id = match.Id,
                    Kind = "app",
                    CanonicalName = match.GetAttributeValue<string>("uniquename")
                }),
                "[AmbiguousApp]",
                "[NotFoundApp]",
                null,
                "app");

            if (result.IsSuccess)
                return (result.Value, null);
            if (result.Status == ResolveStatus.Ambiguous)
                return (null, Error(result.Error.Split("\r\n")[0], "Re-call with a more specific app value.", new ManageAppResult
                {
                    AppMatches = result.Candidates.Select(c => new AppMatchEntry
                    {
                        DisplayName = c.DisplayName ?? "",
                        UniqueName = c.UniqueName ?? "",
                        Id = c.Id?.ToString()
                    }).ToList()
                }));
            return (null, Error(result.Error.Split("\r\n")[0], DiscoverAppsHint));
        }

        private (List<JsonElement> Operations, List<string> Errors) NormalizeNavigationEntityReferences(List<JsonElement> ops)
        {
            var errors = new List<string>();
            var normalizedOps = new List<JsonElement>(ops.Count);

            for (var i = 0; i < ops.Count; i++)
            {
                var op = ops[i];
                var node = JsonNode.Parse(op.GetRawText());
                if (node is not JsonObject obj)
                {
                    normalizedOps.Add(op.Clone());
                    continue;
                }

                var action = GetJsonString(obj, "action")?.Trim().ToLowerInvariant();
                if ((action is "add_item" or "update_item") &&
                    !obj.ContainsKey("url") && !obj.ContainsKey("dashboard_id") &&
                    !obj.ContainsKey("default_dashboard") && !obj.ContainsKey("webresource") &&
                    !obj.ContainsKey("page"))
                {
                    var entity = GetJsonString(obj, "entity");
                    if (!string.IsNullOrWhiteSpace(entity))
                    {
                        var result = DisplayNameFirstResolver.ResolveEntity(_orgService, entity, "manage_ui(resource='app')");
                        if (result.IsSuccess)
                        {
                            obj["entity"] = result.Value.LogicalName;
                            if (action == "add_item" && !HasNavigationLabel(obj))
                            {
                                var displayName = result.Value.DisplayName?.UserLocalizedLabel?.Label;
                                if (!string.IsNullOrWhiteSpace(displayName))
                                    obj["label"] = displayName;
                            }
                        }
                        else
                        {
                            errors.Add($"operations[{i}].entity '{entity}': {result.Error}");
                        }
                    }
                }

                normalizedOps.Add(ToJsonElement(obj));
            }

            return (normalizedOps, errors);
        }

        private static bool HasNavigationLabel(JsonObject obj)
            => !string.IsNullOrWhiteSpace(GetJsonString(obj, "label"))
                || !string.IsNullOrWhiteSpace(GetJsonString(obj, "title"))
                || !string.IsNullOrWhiteSpace(GetJsonString(obj, "name"));

        private static string GetJsonString(JsonObject obj, string propertyName)
        {
            if (obj.TryGetPropertyValue(propertyName, out var node) &&
                node is JsonValue value &&
                value.TryGetValue<string>(out var text))
            {
                return text;
            }
            return null;
        }

        private static JsonElement ToJsonElement(JsonNode node)
        {
            using var doc = JsonDocument.Parse(node.ToJsonString());
            return doc.RootElement.Clone();
        }

        private List<Entity> RetrieveAppModules(QueryExpression query)
        {
            var byId = new Dictionary<Guid, Entity>();
            foreach (var entity in _orgService.RetrieveMultiple(query).Entities)
                byId[entity.Id] = entity;

            try
            {
                var unpublished = (RetrieveUnpublishedMultipleResponse)_orgService.Execute(new RetrieveUnpublishedMultipleRequest
                {
                    Query = query
                });
                foreach (var entity in unpublished.EntityCollection.Entities)
                    byId[entity.Id] = entity;
            }
            catch (Exception ex)
            {
                // Some environments or filters may not support unpublished reads; published results are still useful.
                System.Diagnostics.Debug.WriteLine($"manage_ui(resource='app'): unpublished read skipped: {ex.Message}");
            }

            return byId.Values.ToList();
        }

        private Entity RetrieveCreatedApp(Guid appModuleId, string uniqueName)
        {
            var query = new QueryExpression("appmodule")
            {
                ColumnSet = new ColumnSet("appmoduleid", "appmoduleidunique", "name", "uniquename", "description", "webresourceid"),
                TopCount = 1,
                Criteria = new FilterExpression(LogicalOperator.Or)
            };
            query.Criteria.AddCondition("appmoduleid", ConditionOperator.Equal, appModuleId);
            query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, uniqueName);

            return RetrieveAppModules(query).FirstOrDefault()
                ?? throw new InvalidOperationException($"Created app '{uniqueName}' could not be retrieved from published or unpublished appmodule data.");
        }

        private bool HasSiteMap(Guid appModuleIdUnique, string appUniqueName) =>
            ResolveSiteMapId(appModuleIdUnique, appUniqueName).HasValue;

        private bool AppUniqueNameExists(string uniqueName)
        {
            var query = new QueryExpression("appmodule")
            {
                ColumnSet = new ColumnSet("appmoduleid"),
                TopCount = 1,
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("uniquename", ConditionOperator.Equal, uniqueName)
                    }
                }
            };
            return RetrieveAppModules(query).Count > 0;
        }

        private Guid? ResolveSiteMapId(Guid appModuleIdUnique, string appUniqueName = null)
        {
            var query = new QueryExpression("appmodulecomponent")
            {
                ColumnSet = new ColumnSet("objectid"),
                TopCount = 1,
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("appmoduleidunique", ConditionOperator.Equal, appModuleIdUnique),
                        new ConditionExpression("componenttype", ConditionOperator.Equal, 62)
                    }
                }
            };

            var component = _orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
            var siteMapId = component?.GetAttributeValue<Guid?>("objectid");
            if (siteMapId.HasValue)
                return siteMapId;

            if (!string.IsNullOrWhiteSpace(appUniqueName))
                return ResolveSiteMapByUniqueName($"{appUniqueName}SiteMap");

            return null;
        }

        private Guid? ResolveSiteMapByUniqueName(string siteMapNameUnique)
        {
            var query = new QueryExpression("sitemap")
            {
                ColumnSet = new ColumnSet("sitemapid"),
                TopCount = 1
            };
            query.Criteria.AddCondition("sitemapnameunique", ConditionOperator.Equal, siteMapNameUnique);

            return _orgService.RetrieveMultiple(query).Entities.FirstOrDefault()?.Id;
        }

        private Entity RetrieveSiteMap(Guid siteMapId)
        {
            var query = new QueryExpression("sitemap")
            {
                ColumnSet = new ColumnSet("sitemapxml", "showhome", "showrecents", "showpinned", "enablecollapsiblegroups"),
                TopCount = 1
            };
            query.Criteria.AddCondition("sitemapid", ConditionOperator.Equal, siteMapId);
            return _orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
        }

        private string RetrieveSiteMapXml(Guid siteMapId) =>
            RetrieveSiteMap(siteMapId)?.GetAttributeValue<string>("sitemapxml");

        private static ManageAppNavigationOptionsResult BuildNavigationOptionsResult(Entity siteMap)
        {
            if (siteMap == null)
                return null;
            var showHome = siteMap.GetAttributeValue<bool?>("showhome");
            var showRecents = siteMap.GetAttributeValue<bool?>("showrecents");
            var showPinned = siteMap.GetAttributeValue<bool?>("showpinned");
            var enableCollapsibleGroups = siteMap.GetAttributeValue<bool?>("enablecollapsiblegroups");
            if (!showHome.HasValue && !showRecents.HasValue && !showPinned.HasValue && !enableCollapsibleGroups.HasValue)
                return null;
            return new ManageAppNavigationOptionsResult
            {
                ShowHome = showHome,
                ShowRecents = showRecents,
                ShowPinned = showPinned,
                EnableCollapsibleGroups = enableCollapsibleGroups
            };
        }

        private EntityReference ToComponentReference(AppComponent component, string entityLogicalName)
        {
            var logicalName = component.Type switch
            {
                EntityComponentType => entityLogicalName ?? ResolveEntityLogicalName(component.Id),
                ViewComponentType => "savedquery",
                ChartComponentType => "savedqueryvisualization",
                SystemFormComponentType => "systemform",
                CanvasAppComponentType => "canvasapp",
                MobileOfflineProfileComponentType => "mobileofflineprofile",
                WorkflowComponentType => "workflow",
                _ => throw new ArgumentException($"Unsupported app component type '{component.Type}'.", nameof(component))
            };
            return new EntityReference(logicalName, component.Id);
        }

        private string ResolveEntityLogicalName(Guid metadataId)
        {
            // Undo snapshots store the component type and ID, without the table name.
            var response = (RetrieveEntityResponse)_orgService.Execute(new RetrieveEntityRequest
            {
                MetadataId = metadataId,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            return response.EntityMetadata?.LogicalName
                ?? throw new InvalidOperationException($"Entity logical name not found for metadata id '{metadataId}'.");
        }

        private EntityMetadata ResolveEntityMetadata(string entityLogicalName)
        {
            var response = (RetrieveEntityResponse)_orgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = entityLogicalName,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            return response.EntityMetadata
                ?? throw new InvalidOperationException($"Entity metadata not found for '{entityLogicalName}'.");
        }

        private EntityReferenceCollection BuildEntityAppComponents(string entityLogicalName)
        {
            var metadata = ResolveEntityMetadata(entityLogicalName);
            var metadataId = metadata.MetadataId
                ?? throw new InvalidOperationException($"Entity metadata id not found for '{entityLogicalName}'.");

            var components = new EntityReferenceCollection
            {
                new(entityLogicalName, metadataId)
            };

            return components;
        }

        private void AddAppComponents(Guid appModuleId, EntityReferenceCollection components)
        {
            DataverseMutationExecutor.Execute(_context, _orgService, new AddAppComponentsRequest
            {
                AppId = appModuleId,
                Components = components
            });
        }

        private (EntityReference Reference, int ComponentType, string Error) ResolveNavigationPage(string dashboard, string url, string page = null)
        {
            if (page != null)
            {
                var query = new QueryExpression("canvasapp") { ColumnSet = new ColumnSet("canvasappid", "name"), TopCount = 1 };
                if (Guid.TryParse(page, out var pageId))
                    query.Criteria.AddCondition("canvasappid", ConditionOperator.Equal, pageId);
                else
                    query.Criteria.AddCondition("name", ConditionOperator.Equal, page);
                var match = _orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
                if (match == null)
                    return (null, 0, $"Custom/Generative Page '{page}' was not found.");
                return (new EntityReference("canvasapp", match.Id), CanvasAppComponentType, null);
            }

            if (dashboard != null)
            {
                var id = Guid.Parse(dashboard);
                var query = new QueryExpression("systemform") { ColumnSet = new ColumnSet(false), TopCount = 1 };
                query.Criteria.AddCondition("formid", ConditionOperator.Equal, id);
                query.Criteria.AddCondition("type", ConditionOperator.Equal, 0);
                if (_orgService.RetrieveMultiple(query).Entities.Count == 0)
                    return (null, 0, $"System dashboard '{id:D}' was not found.");
                return (new EntityReference("systemform", id), 60, null);
            }

            var name = url[AppNavigationOperationsHelper.WebResourcePrefix.Length..];
            var resource = FindNavigationWebResource(name, new ColumnSet(false));
            return resource == null
                ? (null, 0, $"Web resource '{name}' was not found.")
                : (resource.ToEntityReference(), WebResourceComponentType, null);
        }

        private string ValidateNavigationIcons(IReadOnlyDictionary<XElement, string> itemIconNames)
        {
            var items = itemIconNames.Where(entry => entry.Key.Document != null)
                .DistinctBy(entry => entry.Value, StringComparer.OrdinalIgnoreCase);
            foreach (var (item, name) in items)
            {
                var iconDescription = item.Attribute("DefaultDashboard") != null ? "Dashboard icon web resource" : "WebResource icon";
                var resource = FindNavigationWebResource(name, new ColumnSet("webresourcetype"));
                if (resource == null)
                    return $"{iconDescription} '{name}' was not found.";
                if (resource.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value != SvgWebResourceType)
                    return $"{iconDescription} '{name}' must be an SVG.";
            }
            return null;
        }

        private Entity FindNavigationWebResource(string name, ColumnSet columns)
        {
            var query = new QueryExpression("webresource") { ColumnSet = columns, TopCount = 1 };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, name);
            return _orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
        }

        private bool SupportsWebResourceAppComponents()
        {
            try
            {
                var response = (RetrieveAttributeResponse)_orgService.Execute(new RetrieveAttributeRequest
                {
                    EntityLogicalName = "appmodulecomponent",
                    LogicalName = "componenttype"
                });
                return response.AttributeMetadata is EnumAttributeMetadata attribute &&
                    attribute.OptionSet?.Options.Any(option => option.Value == WebResourceComponentType) == true;
            }
            catch (FaultException<OrganizationServiceFault> ex)
            {
                System.Diagnostics.Debug.WriteLine($"manage_ui(resource='app'): app component type metadata unavailable: {ex.Message}");
                return false;
            }
        }

        private Guid ResolveIconWebResourceId(string iconWebResource, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(iconWebResource))
                return DefaultAppIconWebResourceId;

            var trimmed = iconWebResource.Trim();
            Entity icon = null;
            if (Guid.TryParse(trimmed, out var iconId))
            {
                var iconQuery = new QueryExpression("webresource")
                {
                    ColumnSet = new ColumnSet("name", "displayname", "webresourcetype"),
                    TopCount = 1
                };
                iconQuery.Criteria.AddCondition("webresourceid", ConditionOperator.Equal, iconId);
                icon = _orgService.RetrieveMultiple(iconQuery).Entities.FirstOrDefault();
                if (icon == null)
                {
                    error = $"icon_webresource GUID '{trimmed}' was not found.";
                    return Guid.Empty;
                }            }
            else
            {
                var result = DisplayNameFirstResolver.ResolveWebResource(_orgService, trimmed, "manage_ui(resource='app')");
                if (!result.IsSuccess)
                {
                    error = $"icon_webresource '{trimmed}': {result.Error}";
                    return Guid.Empty;
                }
                icon = result.Value;
            }

            var typeCode = icon.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? -1;
            if (!IsImageWebResourceType(typeCode))
            {
                error =
                    $"icon_webresource '{trimmed}' is not an image web resource. " +
                    "Allowed types: png, jpg, gif, svg, ico.";
                return Guid.Empty;
            }

            return icon.Id;
        }

        private static bool IsImageWebResourceType(int typeCode) =>
            typeCode is 5 or 6 or 7 or 10 or SvgWebResourceType;

        private Guid? ResolveWelcomePageWebResourceId(string welcomePageWebResource, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(welcomePageWebResource))
                return null;

            var trimmed = welcomePageWebResource.Trim();
            Entity wr;
            if (Guid.TryParse(trimmed, out var wrId))
            {
                var query = new QueryExpression("webresource")
                {
                    ColumnSet = new ColumnSet("name", "displayname", "webresourcetype"),
                    TopCount = 1
                };
                query.Criteria.AddCondition("webresourceid", ConditionOperator.Equal, wrId);
                wr = _orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
                if (wr == null)
                {
                    error = $"welcome_page_webresource GUID '{trimmed}' was not found.";
                    return null;
                }
            }
            else
            {
                var result = DisplayNameFirstResolver.ResolveWebResource(_orgService, trimmed, "manage_ui(resource='app')");
                if (!result.IsSuccess)
                {
                    error = $"welcome_page_webresource '{trimmed}': {result.Error}";
                    return null;
                }
                wr = result.Value;
            }

            var typeCode = wr.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? -1;
            if (typeCode != 1)
            {
                error = $"welcome_page_webresource '{trimmed}' must be an HTML web resource (webresourcetype = 1).";
                return null;
            }

            return wr.Id;
        }

        private string ResolveWebResourceName(Guid webResourceId)
        {
            try
            {
                return _orgService.Retrieve("webresource", webResourceId, new ColumnSet("name"))
                    ?.GetAttributeValue<string>("name");
            }
            catch
            {
                return null;
            }
        }

        private List<Entity> GetAppComponents(Guid appModuleIdUnique)
        {
            var query = new QueryExpression("appmodulecomponent")
            {
                ColumnSet = new ColumnSet("componenttype", "objectid"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("appmoduleidunique", ConditionOperator.Equal, appModuleIdUnique)
                    }
                },
                Orders = { new OrderExpression("componenttype", OrderType.Ascending) }
            };

            return RetrieveComponentRows(query, "appmodulecomponentid");
        }

        private List<Entity> RetrieveComponentRows(QueryExpression query, string primaryId)
        {
            query.AddOrder(primaryId, OrderType.Ascending);
            query.PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 };
            var rows = new List<Entity>();
            while (true)
            {
                var page = _orgService.RetrieveMultiple(query);
                rows.AddRange(page.Entities);
                if (!page.MoreRecords)
                    return rows;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }

        private static string BuildStarterSiteMapXml(int baseLanguage) => $@"<SiteMap>
  <Area Id=""area_default"" ResourceId=""SitemapDesigner.NewArea"" ShowGroups=""true"">
    <Titles>
      <Title LCID=""{baseLanguage}"" Title=""Workspace"" />
    </Titles>
    <Group Id=""group_default"" ResourceId=""SitemapDesigner.NewGroup"" IsProfile=""false"" ToolTipResourseId=""SitemapDesigner.Unknown"">
      <Titles>
        <Title LCID=""{baseLanguage}"" Title=""Default"" />
      </Titles>
      <SubArea Id=""sa_account"" Entity=""account"">
        <Titles>
          <Title LCID=""{baseLanguage}"" Title=""Accounts"" />
        </Titles>
      </SubArea>
    </Group>
  </Area>
</SiteMap>";

        private static string FormatNavigationTree(string siteMapXml)
        {
            if (string.IsNullOrWhiteSpace(siteMapXml))
                return "";

            try
            {
                var doc = XDocument.Parse(siteMapXml);
                var sb = new StringBuilder();
                foreach (var area in doc.Root?.Elements("Area") ?? [])
                {
                    sb.AppendLine($"Area: {GetTitle(area) ?? area.Attribute("Id")?.Value ?? "(unnamed)"}");
                    foreach (var group in area.Elements("Group"))
                    {
                        sb.AppendLine($"  Group: {GetTitle(group) ?? group.Attribute("Id")?.Value ?? "(unnamed)"}");
                        foreach (var subArea in group.Elements("SubArea"))
                        {
                            var entity = subArea.Attribute("Entity")?.Value;
                            var label = GetTitle(subArea);
                            if (!string.IsNullOrWhiteSpace(entity))
                                sb.AppendLine($"    Entity: {entity}" + (!string.IsNullOrWhiteSpace(label) ? $" ({label})" : ""));
                            else
                                sb.AppendLine($"    Item: {label ?? subArea.Attribute("Id")?.Value ?? "(unnamed)"}");
                        }
                    }
                }
                return sb.ToString().TrimEnd();
            }
            catch (Exception ex)
            {
                return $"- failed to parse sitemap XML: {ex.Message}";
            }
        }

        private static List<ManageAppNavigationAreaResult> ParseNavigationAreas(string siteMapXml)
        {
            if (string.IsNullOrWhiteSpace(siteMapXml))
                return [];

            try
            {
                var doc = XDocument.Parse(siteMapXml);
                return (doc.Root?.Elements("Area") ?? [])
                    .Select(area => new ManageAppNavigationAreaResult
                    {
                        Id = area.Attribute("Id")?.Value,
                        Title = GetTitle(area),
                        Groups = area.Elements("Group")
                            .Select(group => new ManageAppNavigationGroupResult
                            {
                                Id = group.Attribute("Id")?.Value,
                                Title = GetTitle(group),
                                Items = group.Elements("SubArea")
                                    .Select(subArea => new ManageAppNavigationItemResult
                                    {
                                        Id = subArea.Attribute("Id")?.Value,
                                        Title = GetTitle(subArea),
                                        Entity = subArea.Attribute("Entity")?.Value,
                                        Url = subArea.Attribute("Url")?.Value,
                                        DefaultDashboard = subArea.Attribute("DefaultDashboard")?.Value,
                                        Icon = AppNavigationOperationsHelper.GetItemIcon(subArea)
                                    })
                                    .ToList()
                            })
                            .ToList()
                    })
                    .ToList();
            }
            catch (XmlException)
            {
                return [];
            }
        }

        private static string GetTitle(XElement element) =>
            element.Element("Titles")?.Elements("Title").FirstOrDefault()?.Attribute("Title")?.Value;

        private static (List<string> Errors, List<string> Warnings) ValidateSiteMapXml(string siteMapXml)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            try
            {
                var schemaSet = GetSiteMapSchemaSet();
                if (schemaSet == null || schemaSet.Count == 0)
                    return (errors, warnings);

                var settings = new XmlReaderSettings
                {
                    ValidationType = ValidationType.Schema,
                    Schemas = schemaSet
                };

                settings.ValidationEventHandler += (_, e) =>
                {
                    var location = e.Exception?.LineNumber > 0
                        ? $"Line {e.Exception.LineNumber}, Col {e.Exception.LinePosition}: "
                        : "";
                    var message = $"{location}{e.Message}";
                    if (IsSchemaEvolutionError(e.Message) || e.Severity == XmlSeverityType.Warning)
                        warnings.Add(message);
                    else
                        errors.Add(message);
                };

                using var stringReader = new StringReader(siteMapXml);
                using var xmlReader = XmlReader.Create(stringReader, settings);
                while (xmlReader.Read()) { }
            }
            catch (XmlException ex)
            {
                errors.Add($"XML parsing error at Line {ex.LineNumber}, Col {ex.LinePosition}: {ex.Message}");
            }

            return (errors, warnings);
        }

        private static bool IsSchemaEvolutionError(string message) =>
            message.Contains("attribute is not declared") ||
            message.Contains("is not declared");

        private static XmlSchemaSet GetSiteMapSchemaSet()
        {
            if (_cachedSiteMapSchemaSet != null)
                return _cachedSiteMapSchemaSet;

            lock (_schemaLock)
            {
                if (_cachedSiteMapSchemaSet != null)
                    return _cachedSiteMapSchemaSet;

                var schemas = new XmlSchemaSet();
                var assembly = Assembly.GetExecutingAssembly();
                var resourceNames = assembly.GetManifestResourceNames();
                foreach (var schemaFile in new[] { "SiteMap.xsd", "SiteMapType.xsd" })
                {
                    var resourceName = resourceNames.FirstOrDefault(n => n.EndsWith(schemaFile));
                    if (resourceName == null) continue;

                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream == null) continue;

                    var schema = XmlSchema.Read(stream, null);
                    if (schema != null)
                        schemas.Add(schema);
                }

                if (schemas.Count > 0)
                {
                    schemas.Compile();
                    _cachedSiteMapSchemaSet = schemas;
                }

                return _cachedSiteMapSchemaSet;
            }
        }

        private AppValidationResult ValidateApp(Guid appModuleId)
        {
            try
            {
                var request = new OrganizationRequest("ValidateApp")
                {
                    ["AppModuleId"] = appModuleId
                };
                var response = _orgService.Execute(request);
                return AppValidationResult.FromResponse(response);
            }
            catch (Exception ex)
            {
                return new AppValidationResult
                {
                    Status = "validation_failed",
                    Errors = [$"ValidateApp failed: {ex.Message}"]
                };
            }
        }

        private string SaveAppSnapshot(Entity appModule, List<Entity> existingComponents = null,
            IReadOnlyList<AppComponent> componentScope = null, string action = "snapshot")
        {
            var appModuleIdUnique = appModule.GetAttributeValue<Guid?>("appmoduleidunique");
            var siteMapId = appModuleIdUnique.HasValue
                ? ResolveSiteMapId(appModuleIdUnique.Value, appModule.GetAttributeValue<string>("uniquename"))
                : null;
            var siteMap = siteMapId.HasValue ? RetrieveSiteMap(siteMapId.Value) : null;
            var siteMapXml = siteMap?.GetAttributeValue<string>("sitemapxml");
            var components = existingComponents ?? (appModuleIdUnique.HasValue ? GetAppComponents(appModuleIdUnique.Value) : []);

            var uniqueName = appModule.GetAttributeValue<string>("uniquename");
            var safeScope = SanitizeFileName(!string.IsNullOrWhiteSpace(uniqueName) ? uniqueName : appModule.Id.ToString("N"));
            var backupDir = DevKitWorkspaceHelper.GetResourceDirectory(_workspaceFolder, _envFolder, "app", safeScope);
            var safeAction = SanitizeFileName(string.IsNullOrWhiteSpace(action) ? "snapshot" : action.Trim().ToLowerInvariant());

            var snapshot = JsonSerializer.SerializeToNode(new
            {
                kind = "manage_app.snapshot",
                timestampUtc = DateTime.UtcNow.ToString("O"),
                appModuleId = appModule.Id.ToString(),
                appModuleIdUnique = appModuleIdUnique?.ToString(),
                appName = appModule.GetAttributeValue<string>("name"),
                uniqueName,
                description = appModule.GetAttributeValue<string>("description"),
                iconWebResourceId = GetGuidAttribute(appModule, "webresourceid")?.ToString(),
                welcomePageId = GetGuidAttribute(appModule, "welcomepageid")?.ToString(),
                siteMapId = siteMapId?.ToString(),
                showHome = siteMap?.GetAttributeValue<bool?>("showhome"),
                showRecents = siteMap?.GetAttributeValue<bool?>("showrecents"),
                showPinned = siteMap?.GetAttributeValue<bool?>("showpinned"),
                enableCollapsibleGroups = siteMap?.GetAttributeValue<bool?>("enablecollapsiblegroups"),
                appComponents = components.Select(c => new
                {
                    componentType = c.GetAttributeValue<OptionSetValue>("componenttype")?.Value,
                    objectId = c.GetAttributeValue<Guid?>("objectid")?.ToString()
                }).ToList(),
                sitemapxml = siteMapXml
            }).AsObject();
            if (componentScope != null)
                snapshot["componentScope"] = JsonSerializer.SerializeToNode(componentScope.Select(component => new
                {
                    componentType = component.Type,
                    objectId = component.Id
                }));

            return McpUndoPipeline.SaveEnvelopeBackup(
                _workspaceFolder,
                _envFolder,
                McpUndoPipeline.ResolveHost(_orgService, _environmentHost),
                tool: "manage_ui",
                resource: "app",
                action: safeAction,
                objectId: appModule.Id,
                objectName: appModule.GetAttributeValue<string>("name"),
                undoSupported: true,
                suffixWithExt: $"{safeAction}.app.json",
                data: snapshot,
                subSegments: safeScope);
        }

        private static Guid? GetGuidAttribute(Entity entity, string attributeName)
        {
            if (entity == null || !entity.Attributes.TryGetValue(attributeName, out var value) || value == null)
                return null;
            return value switch
            {
                Guid guid => guid,
                EntityReference entityReference => entityReference.Id,
                _ => null
            };
        }

        private bool PublishAppModule(Guid appModuleId) =>
            PublishHelper.PublishAppModule(_context, _orgService, appModuleId);

        private static string PublishSuffix(bool published) =>
            published ? " and published."
            : PublishHelper.IsPublishSuppressed ? " (publish skipped; publish=false)."
            : ". Publishing failed.";

        private static string PublishTrailingNote(bool published) =>
            published ? ""
            : PublishHelper.IsPublishSuppressed ? " Publish skipped (publish=false)."
            : " Publishing failed.";

        private CallToolResult CompleteMutation(string text, string successStatus, bool published,
            AppValidationResult validation, ManageAppResult result)
        {
            var publishSuppressed = PublishHelper.IsPublishSuppressed;
            result.Published = published;
            result.Status = published || publishSuppressed
                ? validation.StatusForMutation(successStatus)
                : $"{successStatus}_publish_failed";
            if (published)
                return Success(text, result);

            result.NextStep ??= NotPublishedNextStep;
            return publishSuppressed ? Success(text, result) : Partial(text, result);
        }

        private static List<string> MergeWarnings(List<string> validationWarnings, List<string> xsdWarnings)
        {
            var merged = new List<string>();
            if (validationWarnings?.Count > 0) merged.AddRange(validationWarnings);
            if (xsdWarnings?.Count > 0) merged.AddRange(xsdWarnings.Select(w => $"SiteMap XSD: {w}"));
            return merged.Count > 0 ? merged : null;
        }

        private static List<string> DescribeEntityAppComponents(string entityLogicalName,
            EntityReferenceCollection components, bool includeSitemap)
        {
            var result = new List<string>();
            if (includeSitemap && components.Any(c => string.Equals(c.LogicalName, "sitemap", StringComparison.OrdinalIgnoreCase)))
                result.Add("sitemap");
            result.Add(entityLogicalName);
            return result;
        }

        private static string SanitizeUniqueName(string value)
        {
            var sb = new StringBuilder();
            foreach (var ch in value ?? "")
            {
                if (char.IsLetterOrDigit(ch))
                    sb.Append(ch);
                else if (ch == '_')
                    sb.Append(ch);
            }
            var result = sb.ToString();
            return string.IsNullOrWhiteSpace(result) ? "App" : result;
        }

        private static string SanitizeFileName(string value)
        {
            var invalid = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).Distinct().ToArray();
            var chars = (value ?? "app")
                .Select(ch => invalid.Contains(ch) ? '_' : ch)
                .ToArray();
            return new string(chars).Replace(' ', '_').ToLowerInvariant();
        }

        private static string EscapeTable(string value) =>
            (value ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

        private static string FormatException(Exception exception)
        {
            if (exception?.InnerException == null)
                return exception?.Message ?? "Unknown error";
            return $"{exception.Message}\nInnerException: {exception.InnerException.Message}";
        }

        private static string BuildCreateUpdateText(
            string status,
            string appName,
            string uniqueName,
            Guid appId,
            Guid appUniqueId,
            Guid siteMapId,
            string publisherPrefix,
            string backupPath,
            AppValidationResult validation,
            List<string> xsdWarnings)
        {
            var sb = new StringBuilder($"[ManageApp] {status}\nApp: {appName}\nUniqueName: {uniqueName}\nAppId: {appId}\nAppModuleIdUnique: {appUniqueId}\nSiteMapId: {siteMapId}\nPublisherPrefix: {publisherPrefix}\nBackupSaved: yes");
            sb.Append("\nNextStep: manage_admin(resource='publish')");
            foreach (var error in validation?.Errors ?? []) sb.Append($"\nValidationError: {error}");
            foreach (var warning in validation?.Warnings ?? []) sb.Append($"\nValidationWarning: {warning}");
            foreach (var warning in xsdWarnings ?? []) sb.Append($"\nSiteMap XSD: {warning}");
            return sb.ToString();
        }

        private static string BuildNavigationText(
            string status,
            Entity app,
            Guid appUniqueId,
            Guid siteMapId,
            string backupPath,
            AppValidationResult validation,
            AppNavigationOperationsResult navigation,
            List<string> xsdWarnings,
            bool published,
            bool backupCreated)
        {
            var sb = new StringBuilder($"[ManageAppNavigation] {status}\nApp: {app?.GetAttributeValue<string>("name")}\nAppModuleIdUnique: {appUniqueId}\nSiteMapId: {siteMapId}\nBackupSaved: yes\nPublished: {(published ? "yes" : "no")}");
            if (navigation?.AddedEntities?.Count > 0)
                sb.Append($"\nAddedAppComponents: {string.Join(", ", navigation.AddedEntities)}");
            if (backupCreated) sb.Append("\nBackupCreated: yes");
            foreach (var error in validation?.Errors ?? []) sb.Append($"\nValidationError: {error}");
            foreach (var warning in xsdWarnings ?? []) sb.Append($"\nSiteMap XSD: {warning}");
            return sb.ToString();
        }

        private static string BuildUndoText(
            string status,
            Entity app,
            Guid appUniqueId,
            Guid siteMapId,
            string currentBackupPath,
            string restoredFromBackup,
            AppValidationResult validation,
            List<string> xsdWarnings)
        {
            var sb = new StringBuilder($"[ManageAppUndo] {status}\nApp: {app?.GetAttributeValue<string>("name")}\nAppModuleIdUnique: {appUniqueId}\nSiteMapId: {siteMapId}\nBackupSaved: yes\nRestoredFromBackup: {restoredFromBackup}");
            foreach (var error in validation?.Errors ?? []) sb.Append($"\nValidationError: {error}");
            foreach (var warning in xsdWarnings ?? []) sb.Append($"\nSiteMap XSD: {warning}");
            return sb.ToString();
        }

        private sealed class AppValidationResult
        {
            public string Status { get; set; } = "skipped";
            public List<string> Errors { get; set; }
            public List<string> Warnings { get; set; }
            public bool Validated => Status != "skipped";

            public static AppValidationResult Skipped() => new();

            public string StatusForMutation(string successStatus) =>
                Errors?.Count > 0 ? $"{successStatus}_validation_failed" : successStatus;

            public static AppValidationResult FromResponse(OrganizationResponse response)
            {
                var result = new AppValidationResult { Status = "validated" };
                if (response?.Results == null || !response.Results.Contains("AppValidationResponse"))
                    return result;

                var validationResponse = response.Results["AppValidationResponse"];
                var issues = ExtractValidationIssues(validationResponse);
                if (issues.Errors.Count > 0)
                    result.Errors = issues.Errors;
                if (issues.Warnings.Count > 0)
                    result.Warnings = issues.Warnings;
                result.Status = result.Errors?.Count > 0 ? "validation_failed" : "validated";
                return result;
            }

            private static (List<string> Errors, List<string> Warnings) ExtractValidationIssues(object validationResponse)
            {
                var errors = new List<string>();
                var warnings = new List<string>();
                if (validationResponse == null)
                    return (errors, warnings);

                var issueListProp = validationResponse.GetType().GetProperty("ValidationIssueList");
                var issueList = issueListProp?.GetValue(validationResponse) as System.Collections.IEnumerable;
                if (issueList == null)
                    return (errors, warnings);

                foreach (var issue in issueList)
                {
                    if (issue == null)
                        continue;

                    var issueType = issue.GetType();
                    var errorType = issueType.GetProperty("ErrorType")?.GetValue(issue)?.ToString();
                    var isWarning = string.Equals(errorType, "Warning", StringComparison.OrdinalIgnoreCase);
                    var message = issue as string ?? issueType.GetProperty("Message")?.GetValue(issue)?.ToString();
                    if (string.IsNullOrWhiteSpace(message))
                    {
                        var component = issueType.GetProperty("DisplayName")?.GetValue(issue)?.ToString();
                        if (string.IsNullOrWhiteSpace(component))
                            component = issueType.GetProperty("ParentEntityName")?.GetValue(issue)?.ToString();
                        var errorCode = issueType.GetProperty("CRMErrorCode")?.GetValue(issue) as int?;
                        message = $"Dataverse returned a validation {(isWarning ? "warning" : "error")}" +
                            (string.IsNullOrWhiteSpace(component) ? "" : $" for '{component}'") +
                            (errorCode is null or 0 ? "" : $" (code {errorCode})") +
                            " without a message.";
                    }

                    (isWarning ? warnings : errors).Add(message);
                }
                return (errors, warnings);
            }
        }

        private sealed class ManageAppSnapshot
        {
            public string Kind { get; set; }
            public string AppModuleId { get; set; }
            public string AppModuleIdUnique { get; set; }
            public string AppName { get; set; }
            public string UniqueName { get; set; }
            public string Description { get; set; }
            public string IconWebResourceId { get; set; }
            public string WelcomePageId { get; set; }
            public string SiteMapId { get; set; }
            public bool? ShowHome { get; set; }
            public bool? ShowRecents { get; set; }
            public bool? ShowPinned { get; set; }
            public bool? EnableCollapsibleGroups { get; set; }
            public List<ManageAppSnapshotComponent> AppComponents { get; set; }
            public List<ManageAppSnapshotComponent> ComponentScope { get; set; }
            public string SiteMapXml { get; set; }
        }

        private sealed class ManageAppSnapshotComponent
        {
            public int? ComponentType { get; set; }
            public string ObjectId { get; set; }

            public AppComponent? ToComponent() =>
                ComponentType is EntityComponentType or ViewComponentType or ChartComponentType or SystemFormComponentType or MobileOfflineProfileComponentType or CanvasAppComponentType or WorkflowComponentType &&
                Guid.TryParse(ObjectId, out var id) && id != Guid.Empty
                    ? new AppComponent(ComponentType.Value, id)
                    : null;
        }

        private readonly record struct AppComponent(int Type, Guid Id)
        {
            public override string ToString() => $"{Type}:{Id:D}";
        }
    }
}
