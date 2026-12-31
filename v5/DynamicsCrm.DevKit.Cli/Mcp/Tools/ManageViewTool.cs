using DynamicsCrm.DevKit.Shared.Services;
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
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageViewTool : McpToolBase
    {
        private const int SavedQueryComponentType = 26;
        private static readonly object _schemaLock = new();

        private readonly IOrganizationService _orgService;
        private readonly IWebApiExecutor _webApi;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        private string _workspaceFolder;
        private bool _publishOnUpdate = true;
        private int? _requestedQueryType;
        internal string _envFolder = "default";
        internal string _environmentHost;
        internal bool IncludeViewDefinition { get; init; } = true;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal Func<ModelContextProtocol.Protocol.ElicitRequestParams, System.Threading.CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>> AskUser { get; set; }

        public ManageViewTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, IWebApiExecutor webApi) : this(orgService, options, context, webApi, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageViewTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, IWebApiExecutor webApi, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _webApi = webApi;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Manage views (savedquery/userquery). Actions: 'list', 'detail' (read-only) | 'create', 'update', 'rename', 'set_default', 'set_state', 'delete', 'share', 'unshare', 'undo' (mutations).\n\n" +
            "WHEN TO USE:\n" +
            "- List or inspect views of an entity (system savedquery or personal userquery, scoped by is_personal_view; use detail for XML) — always list/detail BEFORE editing\n" +
            "- Create/update a view from FetchXML. Grid columns follow attribute order and start with widths based on data type. On update, use cell_updates_json to patch the current grid or the grid rebuilt from fetchxml in the same call. Use layoutxml for undo. Created views are always Public (querytype=0).\n" +
            "- Add a system view to an unmanaged solution with solution_name. Use manage_ui(resource='app') action='add_components' for app membership\n" +
            "- QuickFind views: searchable fields are <condition> in <filter isquickfindfields=\"1\">; grid columns are display only\n" +
            "- Delete an unmanaged Public View by GUID after checking protection and dependencies and saving a .view.json backup\n" +
            "- Share a Personal View by GUID with one User or Team, or revoke that recipient's direct share\n" +
            "- Restore a view from a backup pair written by update/rename/undo (undo) — the result's fetchXmlBackupPath + layoutXmlBackupPath point to the pre-change backup; pass both to action='undo' to restore\n\n" +
            "Read docs://instructions_for_views before creating or changing views, especially layout cell attributes and icon/tooltip functions.\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='tables') → column logical names for FetchXML attributes/conditions\n" +
            "- query_data(mode='fetchxml') → test a FetchXML before putting it into a view\n" +
            "- manage_ui(resource='form') → entity forms; manage_admin(resource='publish') → batch publish; execute_webapi → raw savedquery access")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            McpServer server,
            [Description("'list', 'detail', 'create', 'update', 'rename', 'set_default', 'set_state', 'delete', 'share', 'unshare', 'undo'.")] string action = "",
            [Description("Entity Display/logical name (Display Name resolved first). Optional for delete/share/unshare.")] string entity_name = "",
            [Description("View GUID. Required for rename/set_state/delete/share/unshare/undo. Use it to select a specific view when names are ambiguous.")] string view_id = "",
            [Description("Create/rename: the new name. System views on the same table may share a name. List/detail/update/set_default: name filter. Use view_id to select a specific view when names are ambiguous.")] string view_name = "",
            [Description("false = system views (savedquery), true = personal views (userquery) — scopes list and view_name resolution.")] bool is_personal_view = false,
            [Description("create/update: FetchXML — grid columns are auto-generated from it (follow attribute order, width by data type). undo: .fetchxml.xml backup file path (pass layoutxml too).")] string fetchxml = "",
            [Description("undo only: .layoutxml.xml backup file path paired with fetchxml. For update, use cell_updates_json to edit grid cells.")] string layoutxml = "",
            [Description("create/update: JSON array serialized as a string, e.g. [{\"cell_name\":\"name\",\"set_attributes\":{\"width\":\"125\"}}]. Each item must carry set_attributes, remove_attributes (an array of names), or both. On create, patches the auto-generated or custom layout. On update, patches the current layout when used alone, or the regenerated layout when combined with fetchxml. See docs://instructions_for_views.")] string cell_updates_json = "",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default,
            [Description("Detail: include raw layoutJson in Antigravity's text result when layoutXml is available. Use when you need the JSON grid settings.")] bool include_layoutjson = false,
            [Description("Optional system view description for create/update. Update can change the description by itself. Omitted or null keeps the current description on update.")] string description = null,
            [Description("Optional unmanaged solution display or unique name for system view create/update/rename/set_default/set_state. Update can add an existing view to the solution by itself.")] string solution_name = null,
            [Description("Public view set_state only: 'active' or 'inactive'.")] string state = null,
            [Description("Delete only: publish the view's table after deletion. Defaults to true.")] bool publish = true,
            [Description("Share/unshare only: systemuserid GUID. Pass exactly one of user_id or team_id.")] string user_id = null,
            [Description("Share/unshare only: teamid GUID. Pass exactly one of user_id or team_id.")] string team_id = null,
            [Description("Optional system view querytype for create/update/list: 0/'public', 1/'advanced_find', 2/'associated', 4/'quick_find', 64/'lookup'.")] string query_type = null)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageViewTool(conn.OrgService, conn.Options, conn.Context, conn.WebApi) { _envFolder = conn.EnvFolderName, _environmentHost = conn.EnvironmentHost };
                return worker.manage_view(server, action, entity_name, view_id, view_name, is_personal_view, fetchxml, layoutxml, cell_updates_json, include_layoutjson, description, solution_name, state, publish, user_id, team_id, query_type: query_type);
            }, cancellationToken);
        }

        public async Task<CallToolResult> manage_view(
            McpServer server,
            [Description("'list', 'detail', 'create', 'update', 'rename', 'set_default', 'set_state', 'delete', 'share', 'unshare', 'undo'.")] string action = "",
            [Description("Entity Display/logical name (Display Name resolved first). Optional for delete/share/unshare.")] string entity_name = "",
            [Description("View GUID. Required for rename/set_state/delete/share/unshare/undo. Use it to select a specific view when names are ambiguous.")] string view_id = "",
            [Description("Create/rename: the new name. System views on the same table may share a name. List/detail/update/set_default: name filter. Use view_id to select a specific view when names are ambiguous.")] string view_name = "",
            [Description("false = system views (savedquery), true = personal views (userquery) — scopes list and view_name resolution.")] bool is_personal_view = false,
            [Description("create/update: FetchXML — grid columns are auto-generated from it (follow attribute order, width by data type). undo: .fetchxml.xml backup file path (pass layoutxml too).")] string fetchxml = "",
            [Description("undo only: .layoutxml.xml backup file path paired with fetchxml. For update, use cell_updates_json to edit grid cells.")] string layoutxml = "",
            [Description("create/update: JSON array serialized as a string, e.g. [{\"cell_name\":\"name\",\"set_attributes\":{\"width\":\"125\"}}]. Each item must carry set_attributes, remove_attributes (an array of names), or both. On create, patches the auto-generated or custom layout. On update, patches the current layout when used alone, or the regenerated layout when combined with fetchxml. See docs://instructions_for_views.")] string cell_updates_json = "",
            bool include_layoutjson = false,
            string description = null,
            string solution_name = null,
            string state = null,
            bool publish = true,
            string user_id = null,
            string team_id = null,
            string backup_path = null,
            string backup_path2 = null,
            string query_type = null)
        {
            try
            {
                _requestedQueryType = null;
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.", "Valid values: 'list', 'detail', 'create', 'update', 'rename', 'set_default', 'set_state', 'delete', 'share', 'unshare', 'undo'.");

                var normalizedAction = action.Trim().ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(query_type))
                {
                    if (!TryParseQueryType(query_type, out var parsedQueryType, out var queryTypeError))
                        return Error(queryTypeError, "Valid query_type values: 0 ('public'), 1 ('advanced_find'), 2 ('associated'), 4 ('quick_find'), 64 ('lookup').");
                    if (normalizedAction is not ("create" or "update"))
                        return Error("payload.query_type is supported only for action='create' or 'update'.");
                    if (normalizedAction == "create" && parsedQueryType.HasValue && parsedQueryType.Value != 0)
                        return Error(
                            $"Creating a system view with querytype={parsedQueryType.Value} ({MapQueryType(parsedQueryType.Value)}) is not supported — only Public views (querytype=0) can be created.",
                            $"Use action='update' on the existing {MapQueryType(parsedQueryType.Value)} view (pass id, or entity_name + query_type={parsedQueryType.Value}) instead.");
                    _requestedQueryType = parsedQueryType;
                }
                if (normalizedAction == "delete")
                {
                    if (!string.IsNullOrWhiteSpace(solution_name))
                        return Error("solution_name is supported for system view create, update, rename, set_default and set_state.");
                    if (state != null)
                        return Error("payload.state is supported only for action='set_state'.");
                    if (description != null)
                        return Error("description is supported for system view create and update.");
                    return await HandleDeleteAsync(server, entity_name, view_id, is_personal_view, publish).ConfigureAwait(false);
                }
                if (normalizedAction is "share" or "unshare")
                {
                    if (!string.IsNullOrWhiteSpace(solution_name))
                        return Error("solution_name is supported for system view create, update, rename, set_default, set_state and undo.");
                    return HandlePersonalViewSharing(normalizedAction, entity_name, view_id, user_id, team_id);
                }
                if (normalizedAction == "undo" && string.IsNullOrWhiteSpace(entity_name))
                {
                    string undoSolUniqueName = null;
                    if (!string.IsNullOrWhiteSpace(solution_name))
                    {
                        var sol = SolutionResolverHelper.Resolve(_orgService, solution_name.Trim(), requireUnmanaged: true);
                        if (!sol.IsSuccess || string.IsNullOrWhiteSpace(sol.UniqueName))
                            return Error(sol.Error ?? $"Solution '{solution_name.Trim()}' has no unique name.", "Pass an unmanaged solution with a unique name.");
                        undoSolUniqueName = sol.UniqueName;
                    }
                    _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server);
                    _publishOnUpdate = publish;
                    return HandleUndo(null, view_id, backup_path, backup_path2, undoSolUniqueName);
                }

                if (string.IsNullOrWhiteSpace(entity_name))
                    return Error("entity_name is required.", "Use inspect_metadata(resource='tables') to list valid entity names.");

                var entityName = entity_name.Trim();
                var requestedState = state?.Trim().ToLowerInvariant();
                var stateViewId = Guid.Empty;

                if (normalizedAction == "set_state")
                {
                    if (requestedState is not ("active" or "inactive"))
                        return Error("payload.state must be 'active' or 'inactive' for action='set_state'.");
                    if (is_personal_view)
                        return Error("set_state is supported only for Public Views.");
                    if (!Guid.TryParse(view_id, out stateViewId) || stateViewId == Guid.Empty)
                        return Error("A valid Public View GUID is required for action='set_state'.",
                            "Use manage_ui(resource='view', action='list') to find the view, then pass its GUID as id.");
                }
                else if (state != null)
                    return Error("payload.state is supported only for action='set_state'.");

                if (normalizedAction != "set_state" && !string.IsNullOrWhiteSpace(view_id) && !Guid.TryParse(view_id.Trim(), out _))
                    return Error($"'{view_id}' is not a valid GUID.",
                        "Use manage_ui(resource='view') action='list' to find views, then pass a valid view_id GUID.");

                var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, entityName, "manage_ui(resource='view')");
                if (!entityResult.IsSuccess)
                {
                    if (entityResult.Status == ResolveStatus.Ambiguous)
                    {
                        var entityMatches = entityResult.Candidates.Select(c => new TableMatchEntry
                        {
                            DisplayName = c.DisplayName ?? "",
                            LogicalName = c.LogicalName ?? "",
                            SchemaName = c.SchemaName ?? ""
                        }).ToList();
                        return Error(
                            $"entity_name '{entityName}': {entityResult.Error.Split("\r\n")[0]}",
                            "Re-call with a more specific entity_name value.",
                            new UpsertViewResult { EntityMatches = entityMatches });
                    }
                    return Error(
                        $"entity_name '{entityName}': {entityResult.Error.Split("\r\n")[0]}",
                        "Use inspect_metadata(resource='tables') to discover valid entity names.");
                }
                entityName = entityResult.Value.LogicalName;

                if (description != null && normalizedAction is not ("create" or "update"))
                    return Error("description is supported for system view create and update.");

                string solutionUniqueName = null;
                if (!string.IsNullOrWhiteSpace(solution_name))
                {
                    if (normalizedAction is not ("create" or "update" or "rename" or "set_default" or "set_state" or "undo"))
                        return Error("solution_name is supported for system view create, update, rename, set_default, set_state and undo.");

                    var solution = DisplayNameFirstResolver.ResolveDataverseRecord(
                        _orgService, solution_name.Trim(), entityName: "solution", idColumn: "solutionid",
                        columns: new ColumnSet("solutionid", "friendlyname", "uniquename", "ismanaged"),
                        displayColumn: "friendlyname", logicalColumn: null, uniqueColumn: "uniquename",
                        schemaColumn: null, kind: "solution", ambiguousTag: "[AmbiguousSolution]",
                        notFoundTag: "[NotFoundSolution]", notFoundTip: "Hint: Use inspect_metadata(resource='solution_components') to list available solutions.",
                        retryParameterName: "solution_name");
                    if (!solution.IsSuccess)
                        return Error(solution.Error, "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                    if (solution.Value.GetAttributeValue<bool>("ismanaged"))
                        return Error($"Solution '{solution_name.Trim()}' is managed.", "Pass an unmanaged solution in solution_name.");

                    solutionUniqueName = solution.Value.GetAttributeValue<string>("uniquename");
                    if (string.IsNullOrWhiteSpace(solutionUniqueName))
                        return Error($"Solution '{solution_name.Trim()}' has no unique name.", "Pass an unmanaged solution with a unique name.");
                }

                if (normalizedAction is "update" or "rename" or "undo")
                    _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server);

                _publishOnUpdate = publish;
                return normalizedAction switch
                {
                    "list" => HandleList(entityName, view_name, is_personal_view, include_layoutjson),
                    "detail" => HandleDetail(entityName, view_id, view_name, is_personal_view, include_layoutjson),
                    "create" => HandleCreate(entityName, view_name, fetchxml, layoutxml, cell_updates_json, description, solutionUniqueName),
                    "update" => HandleUpdate(entityName, view_id, view_name, is_personal_view, fetchxml, layoutxml, cell_updates_json, description, solutionUniqueName),
                    "rename" => HandleRename(entityName, view_id, view_name, solutionUniqueName),
                    "set_default" => HandleSetDefault(entityName, view_id, view_name, solutionUniqueName),
                    "set_state" => HandleSetState(entityName, stateViewId, requestedState, solutionUniqueName),
                    "undo" => HandleUndo(entityName, view_id, backup_path, backup_path2, solutionUniqueName),
                    _ => Error($"Invalid action '{action}'.", "Valid values: 'list', 'detail', 'create', 'update', 'rename', 'set_default', 'set_state', 'delete', 'share', 'unshare', 'undo'.")
                };
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }


        private CallToolResult HandleList(string entityName, string viewName, bool isPersonalView, bool includeLayoutJson)
        {
            var empty = new EntityCollection().Entities;
            if (!string.IsNullOrWhiteSpace(viewName))
            {
                var nameFilter = viewName.Trim();
                var matchingViews = isPersonalView ? empty : FindViewsByNameContains(entityName, nameFilter);
                var matchingPersonal = isPersonalView ? FindPersonalViewsByNameContains(entityName, nameFilter) : empty;

                if (matchingViews.Count == 0 && matchingPersonal.Count == 0)
                    return Success($"No views found for '{entityName}' matching '{nameFilter}'.", new UpsertViewResult
                    {
                        Action = "list", Entity = entityName, TotalCount = 0, Status = "success"
                    });
                if (matchingViews.Count == 1 && matchingPersonal.Count == 0)
                {
                    var matchId = matchingViews[0].GetAttributeValue<Guid>("savedqueryid");
                    return HandleDetail(entityName, matchId.ToString(), "", false, includeLayoutJson);
                }
                if (matchingViews.Count == 0 && matchingPersonal.Count == 1)
                {
                    var matchId = matchingPersonal[0].GetAttributeValue<Guid>("userqueryid");
                    return HandleDetail(entityName, matchId.ToString(), "", true, includeLayoutJson);
                }

                var matchingEntries = BuildViewListEntries(matchingViews, matchingPersonal);
                return Success($"Found {matchingEntries.Count} views for '{entityName}' matching '{nameFilter}'.", new UpsertViewResult
                {
                    Action = "list", Entity = entityName, TotalCount = matchingEntries.Count,
                    Views = matchingEntries.Count > 0 ? matchingEntries : null, Status = "success"
                });
            }

            var systemViews = isPersonalView ? empty : GetSystemViews(entityName);
            var personalViews = isPersonalView ? GetPersonalViews(entityName) : empty;

            if (systemViews.Count == 0 && personalViews.Count == 0)
            {
                return Success($"No {(isPersonalView ? "personal" : "system")} views found for '{entityName}'.", new UpsertViewResult
                {
                    Action = "list", Entity = entityName, TotalCount = 0, Status = "success"
                });
            }

            var entries = BuildViewListEntries(systemViews, personalViews);
            var summary = isPersonalView
                ? $"Found {personalViews.Count} personal views for '{entityName}'."
                : $"Found {systemViews.Count} system views for '{entityName}'.";
            return Success(summary, new UpsertViewResult
            {
                Action = "list", Entity = entityName, TotalCount = entries.Count,
                Views = entries.Count > 0 ? entries : null, Status = "success"
            });
        }

        private static List<ViewListEntry> BuildViewListEntries(DataCollection<Entity> systemViews, DataCollection<Entity> personalViews)
        {
            var entries = new List<ViewListEntry>(systemViews.Count + personalViews.Count);
            foreach (var view in systemViews)
                entries.Add(ToViewListEntry(view));
            foreach (var view in personalViews)
                entries.Add(ToViewListEntry(view));
            return entries;
        }

        private static ViewListEntry ToViewListEntry(Entity view)
        {
            var isSystem = string.Equals(view.LogicalName, "savedquery", StringComparison.OrdinalIgnoreCase);
            var qt = view.GetAttributeValue<int?>("querytype");
            var description = view.GetAttributeValue<string>("description");
            return new ViewListEntry
            {
                ViewId = GetViewId(view).ToString(),
                ViewName = view.GetAttributeValue<string>("name") ?? "",
                QueryType = qt,
                QueryTypeName = qt.HasValue ? MapQueryType(qt.Value) : null,
                IsDefault = isSystem ? view.GetAttributeValue<bool?>("isdefault") : null,
                IsActive = (view.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == 0,
                IsManaged = isSystem ? view.GetAttributeValue<bool?>("ismanaged") : null,
                Source = isSystem ? "system" : "personal",
                ModifiedOn = view.GetAttributeValue<DateTime?>("modifiedon")?.ToString("yyyy-MM-dd HH:mm:ss"),
                Description = string.IsNullOrWhiteSpace(description) ? null : description
            };
        }


        private CallToolResult HandleDetail(string entityName, string viewId, string viewName, bool isPersonalView, bool includeLayoutJson)
        {
            if (string.IsNullOrWhiteSpace(viewId) && string.IsNullOrWhiteSpace(viewName))
                return Error("view_id or view_name is required when action='detail'.",
                    "Use manage_ui(resource='view') action='list' to find views, then pass view_id or a unique view_name.");

            Guid id;
            if (!string.IsNullOrWhiteSpace(viewId))
            {
                if (!Guid.TryParse(viewId.Trim(), out id))
                    return Error($"'{viewId}' is not a valid GUID.",
                        "Use manage_ui(resource='view') action='list' to find views, then pass a valid view_id GUID.");
            }
            else
            {
                var resolved = ResolveViewByName(entityName, viewName, isPersonalView, "detail");
                if (!string.IsNullOrEmpty(resolved.Error))
                    return Error(resolved.Error, resolved.Hint, details: resolved.Candidates);
                id = resolved.ViewId;
            }

            var view = isPersonalView ? TryGetPersonalView(id) : TryGetSystemView(id);
            if (view == null)
                return Error($"No {(isPersonalView ? "personal" : "system")} view found with ID '{id}'.",
                    $"Use manage_ui(resource='view') action='list' entity_name='{entityName}' to find valid view IDs.");

            return BuildViewDetailResult(view, includeLayoutJson);
        }


        private CallToolResult HandleCreate(string entityName, string viewName, string fetchxml,
            string layoutxml, string cellUpdatesJson, string description, string solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(viewName))
                return Error("view_name is required when action='create'.",
                    "Pass the new view name in view_name.");

            viewName = viewName.Trim();

            var meta = RetrieveEntityMetadata(entityName);
            var newFetchXml = string.IsNullOrWhiteSpace(fetchxml)
                ? $"<fetch><entity name='{entityName}'><attribute name='{meta.PrimaryIdAttribute}'/><attribute name='{meta.PrimaryNameAttribute}'/></entity></fetch>"
                : ViewXmlHelper.StripXmlDeclaration(fetchxml.Trim());

            var fetchNormalization = NormalizeFetchXmlNames(newFetchXml, entityName);
            if (fetchNormalization.Errors.Count > 0)
                return Error(NameResolutionMessage("create", entityName, fetchNormalization.Errors),
                    $"Use inspect_metadata(resource='tables', name='{entityName}') to list valid fields. Use a more specific name when matches are ambiguous.", new { errors = fetchNormalization.Errors });
            newFetchXml = fetchNormalization.Xml;
            newFetchXml = EnsureLayoutBuildableFetchXml(newFetchXml, meta);

            var (fetchErrors, fetchWarnings) = ViewXmlHelper.ValidateFetchXml(newFetchXml);
            if (fetchErrors.Count > 0)
                return Error(
                    $"CREATE view '{viewName}' on '{entityName}' blocked — {fetchErrors.Count} validation error(s). First: {fetchErrors[0]}",
                    ValidationFailedHint,
                    new UpsertViewResult
                    {
                        Action = "create", Entity = entityName, ViewName = viewName,
                        Status = "blocked_validation", Validated = true,
                        ValidationErrors = fetchErrors,
                        ValidationWarnings = fetchWarnings.Count > 0 ? fetchWarnings : null, Published = false
                    });

            var fieldErrors = ValidateFieldNames(entityName, newFetchXml);
            if (fieldErrors.Count > 0)
                return Error(
                    $"CREATE view '{viewName}' on '{entityName}' blocked — {fieldErrors.Count} field(s) not found in entity metadata. First: {fieldErrors[0]}",
                    $"Use inspect_metadata(resource='tables', name='{entityName}') to list all available fields.",
                    new UpsertViewResult
                    {
                        Action = "create", Entity = entityName, ViewName = viewName,
                        Status = "blocked_validation", Validated = true, ValidationErrors = fieldErrors, Published = false
                    });

            var serverError = ValidateFetchXmlExpression(newFetchXml);
            if (serverError != null)
                return Error(
                    $"CREATE view '{viewName}' on '{entityName}' blocked — FetchXML failed server-side validation. {serverError}",
                    ServerValidationHint,
                    BuildBlockedValidationDto("create", entityName, Guid.Empty, viewName,
                        [serverError], null));

            var hasCustomLayout = !string.IsNullOrWhiteSpace(layoutxml);
            string newLayoutXml;
            int columnCount;
            if (hasCustomLayout)
            {
                newLayoutXml = EnsureObjectTypeCode(ViewXmlHelper.StripXmlDeclaration(layoutxml.Trim()), entityName);
                var (layoutErrors, layoutWarnings) = ViewXmlHelper.ValidateLayoutXml(newLayoutXml);
                if (layoutErrors.Count > 0)
                    return Error(
                        $"CREATE view '{viewName}' on '{entityName}' blocked — LayoutXML failed validation ({layoutErrors.Count} error(s)). First: {layoutErrors[0]}",
                        ValidationFailedHint,
                        BuildBlockedValidationDto("create", entityName, Guid.Empty, viewName,
                            layoutErrors, layoutWarnings.Count > 0 ? layoutWarnings : null));
                columnCount = ParseViewColumns(newLayoutXml)?.Count ?? 0;
            }
            else
            {
                var layout = BuildLayoutXmlFromFetch(entityName, newFetchXml, meta);
                if (layout.Error != null)
                    return Error($"CREATE view '{viewName}' on '{entityName}' blocked — {layout.Error}",
                        $"Fix the FetchXML — grid columns are auto-generated from its attributes. Use inspect_metadata(resource='tables', name='{entityName}') to list valid fields.");
                newLayoutXml = layout.Xml;
                columnCount = layout.ColumnCount;
            }

            var hasCellUpdates = !string.IsNullOrWhiteSpace(cellUpdatesJson);
            List<string> cellPatchWarnings = null;
            if (hasCellUpdates)
            {
                var (patchedLayout, patchError, patchWarnings) = ApplyCellUpdatesForCreate(
                    entityName, viewName, newFetchXml, newLayoutXml, cellUpdatesJson, hasCustomLayout);
                if (patchError != null)
                    return patchError;

                newLayoutXml = patchedLayout;
                if (patchWarnings?.Count > 0)
                    cellPatchWarnings = patchWarnings;
            }

            var syncErrors = ViewXmlHelper.ValidateSync(newFetchXml, newLayoutXml);
            if (syncErrors.Count > 0)
                return Error(
                    $"CREATE view '{viewName}' on '{entityName}' blocked — {(hasCustomLayout ? "custom" : "generated")} layout failed sync check ({syncErrors.Count} error(s)). First: {syncErrors[0]}",
                    ValidationFailedHint,
                    BuildBlockedValidationDto("create", entityName, Guid.Empty, viewName,
                        syncErrors, null));

            var newView = new Entity("savedquery")
            {
                ["name"] = viewName,
                ["returnedtypecode"] = entityName,
                ["querytype"] = 0,
                ["fetchxml"] = newFetchXml,
                ["layoutxml"] = newLayoutXml
            };
            if (description != null)
                newView["description"] = description;

            var layoutOrigin = hasCustomLayout
                ? $"{columnCount} columns from custom LayoutXML"
                : $"{columnCount} columns auto-generated from FetchXML";
            if (hasCellUpdates)
                layoutOrigin += " with cell patch";

            if (_options.DryRun)
                return PreviewMutation($"Would CREATE view '{viewName}' on entity '{entityName}' — {layoutOrigin}.", new UpsertViewResult
                {
                    Action = "create",
                    Entity = entityName,
                    ViewName = viewName,
                    Status = "not_executed",
                    Validated = true,
                    Published = false,
                    CreateMode = "metadata",
                    Description = description,
                    FetchXml = newFetchXml,
                ValidationWarnings = cellPatchWarnings?.Count > 0 ? cellPatchWarnings : null,
                    LayoutXml = newLayoutXml
                }, solutionUniqueName);

            var newViewId = DataverseMutationExecutor.Create(_context, _orgService, newView);

            var published = PublishHelper.PublishEntity(_context, _orgService, entityName);
            var publishSuffix = published
                ? "published"
                : PublishHelper.IsPublishSuppressed ? "publish skipped (publish=false)" : "not published";

            var text = $"Created view '{viewName}' ({newViewId}) on '{entityName}' — Public view, {layoutOrigin}" +
                $", validated (client + server), {publishSuffix}." +
                (cellPatchWarnings?.Count > 0 ? $" {cellPatchWarnings.Count} cell patch warning(s) (see validationWarnings)." : "");

            return CompleteMutation(text, new UpsertViewResult
            {
                Action = "created", Entity = entityName, ViewId = newViewId.ToString(), ViewName = viewName,
                Status = "created", Validated = true, Published = published,
                CreateMode = (solutionUniqueName == null ? SolutionComponentCreateMode.None
                    : SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent).ToString(),
                Description = description,
                FetchXml = newFetchXml,
                ValidationWarnings = cellPatchWarnings?.Count > 0 ? cellPatchWarnings : null,
                LayoutXml = newLayoutXml
            }, newViewId, solutionUniqueName);
        }

        internal (string LayoutXml, CallToolResult Error, List<string> Warnings) ApplyCellUpdatesForCreate(
            string entityName,
            string viewName,
            string fetchXml,
            string layoutXml,
            string cellUpdatesJson,
            bool hasCustomLayout)
        {
            var (instructions, parseError) = ParseCellUpdates(cellUpdatesJson);
            if (parseError != null)
                return (null, Error(parseError,
                    "Expected format: [{\"cell_name\":\"...\",\"set_attributes\":{\"ishidden\":\"1\"}}]. Call read_instruction(name='docs://instructions_for_views', section='hidden_columns')."), null);

            var cellNameErrors = NormalizeCellUpdateNames(instructions, fetchXml, entityName);
            if (cellNameErrors.Count > 0)
                return (null, Error(NameResolutionMessage("create", entityName, cellNameErrors),
                    $"Use inspect_metadata(resource='tables', name='{entityName}') to list valid fields. Use a more specific name when matches are ambiguous.", new { errors = cellNameErrors }), null);

            var iconError = NormalizeAndValidateIconUpdates(instructions);
            if (iconError != null)
                return (null, Error($"CREATE view '{viewName}' on '{entityName}' blocked — {iconError}",
                    "Call read_instruction(name='docs://instructions_for_views', section='custom_icons') for the cell attribute contract."), null);

            var (patchedXml, patchErrors, patchWarnings) = ViewXmlHelper.ApplyCellAttributeUpdates(layoutXml, instructions);
            if (patchErrors.Count > 0)
                return (null, Error(
                    $"CREATE view '{viewName}' on '{entityName}' blocked — cell patch failed ({patchErrors.Count} error(s)). First: {patchErrors[0]}",
                    hasCustomLayout
                        ? "Use a cell name present in the supplied layoutxml."
                        : "Use a cell name generated from the attributes in the supplied fetchxml.",
                    new { errors = patchErrors }), null);

            var (patchedLayoutErrors, patchedLayoutWarnings) = ViewXmlHelper.ValidateLayoutXml(patchedXml);
            if (patchedLayoutErrors.Count > 0)
                return (null, Error(
                    $"CREATE view '{viewName}' on '{entityName}' blocked — LayoutXML failed validation ({patchedLayoutErrors.Count} error(s)). First: {patchedLayoutErrors[0]}",
                    ValidationFailedHint,
                    BuildBlockedValidationDto("create", entityName, Guid.Empty, viewName,
                        patchedLayoutErrors, patchedLayoutWarnings.Count > 0 ? patchedLayoutWarnings : null)), null);

            return (patchedXml, null, patchWarnings);
        }


        private CallToolResult HandleUpdate(string entityName, string viewId,
            string viewName, bool isPersonalView,
            string fetchxml, string layoutxml,
            string cellUpdatesJson, string description, string solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(viewId) && string.IsNullOrWhiteSpace(viewName) && !_requestedQueryType.HasValue)
                return Error("view_id or view_name is required when action='update'.",
                    "Use manage_ui(resource='view') action='list' to find views, then pass view_id, a unique view_name, or payload.query_type.");

            Guid updateId;
            if (!string.IsNullOrWhiteSpace(viewId))
            {
                if (!Guid.TryParse(viewId.Trim(), out updateId))
                    return Error($"'{viewId}' is not a valid GUID.",
                        "Use manage_ui(resource='view') action='list' to find views, then pass a valid view_id GUID.");
            }
            else if (!string.IsNullOrWhiteSpace(viewName))
            {
                var resolved = ResolveViewByName(entityName, viewName, isPersonalView, "update", _requestedQueryType);
                if (!string.IsNullOrEmpty(resolved.Error))
                    return Error(resolved.Error, resolved.Hint, details: resolved.Candidates);
                updateId = resolved.ViewId;
            }
            else
            {
                var resolved = ResolveViewByQueryType(entityName, _requestedQueryType.Value, isPersonalView, "update");
                if (!string.IsNullOrEmpty(resolved.Error))
                    return Error(resolved.Error, resolved.Hint, details: resolved.Details);
                updateId = resolved.ViewId;
            }

            var hasCellUpdates = !string.IsNullOrWhiteSpace(cellUpdatesJson);
            var hasFetchXml = !string.IsNullOrWhiteSpace(fetchxml);

            var hasLayoutXml = !string.IsNullOrWhiteSpace(layoutxml);

            if (!hasCellUpdates && !hasFetchXml && !hasLayoutXml && description == null && solutionUniqueName == null)
                return Error("Pass at least one of fetchxml, layoutxml, cell_updates_json, description or solution_name when action='update'.",
                    "Pass fetchxml to rebuild the grid, layoutxml to set custom LayoutXML, cell_updates_json to patch cells, description to edit the description, or solution_name to add a system view to a solution.");

            var newFetchXml = hasFetchXml ? ViewXmlHelper.StripXmlDeclaration(fetchxml.Trim()) : null;

            var currentView = RetrieveView(updateId);
            if (currentView == null)
                return Error(
                    $"View not found (view_id={updateId}).",
                    $"Use manage_ui(resource='view') action='list' entity_name='{entityName}' to find valid view IDs.");

            var actualReturnedTypeCode = currentView.GetAttributeValue<string>("returnedtypecode");
            if (!string.IsNullOrWhiteSpace(actualReturnedTypeCode) &&
                !string.Equals(actualReturnedTypeCode, entityName, StringComparison.OrdinalIgnoreCase))
            {
                return Error(
                    $"View '{updateId:D}' belongs to table '{actualReturnedTypeCode}', not '{entityName}'.",
                    $"Pass entity_name='{actualReturnedTypeCode}' or provide a view GUID belonging to '{entityName}'.");
            }

            var isPersonal = currentView.LogicalName == "userquery";
            if (isPersonal && (description != null || solutionUniqueName != null))
                return Error("description and solution_name are only supported for system views (savedquery).");

            var currentQueryType = currentView.GetAttributeValue<int>("querytype");
            if (_requestedQueryType.HasValue && currentQueryType != _requestedQueryType.Value)
            {
                return Error(
                    $"View '{updateId:D}' is {MapQueryType(currentQueryType)} (querytype={currentQueryType}), which does not match requested query_type={_requestedQueryType.Value} ({MapQueryType(_requestedQueryType.Value)}).",
                    "Omit query_type when updating by id, or pass the matching query_type.");
            }

            if (CheckViewCustomizable(currentView, entityName, "update") is { } nonCustomizableUpdateError)
                return nonCustomizableUpdateError;

            if (!hasCellUpdates && !hasFetchXml && !hasLayoutXml)
                return UpdateViewMetadata(entityName, currentView, description, solutionUniqueName);

            var currentFetchXml = currentView.GetAttributeValue<string>("fetchxml") ?? "";
            var currentLayoutXml = currentView.GetAttributeValue<string>("layoutxml") ?? "";
            var currentViewName = currentView.GetAttributeValue<string>("name") ?? "";
            var returnedTypeCode = actualReturnedTypeCode ?? entityName;

            if (newFetchXml != null)
            {
                var fetchNormalization = NormalizeFetchXmlNames(newFetchXml, entityName);
                if (fetchNormalization.Errors.Count > 0)
                    return Error(NameResolutionMessage("update", entityName, fetchNormalization.Errors),
                        $"Use inspect_metadata(resource='tables', name='{entityName}') to list valid fields. Use a more specific name when matches are ambiguous.", new { errors = fetchNormalization.Errors });
                newFetchXml = fetchNormalization.Xml;
            }

            var effectiveFetchXml = newFetchXml ?? currentFetchXml;

            var regenerateLayout = newFetchXml != null && !hasLayoutXml;

            var newLayoutXml = hasLayoutXml
                ? ViewXmlHelper.StripXmlDeclaration(layoutxml.Trim())
                : currentLayoutXml;
            List<string> cellPatchWarnings = null;

            if (newFetchXml != null)
            {
                var meta = RetrieveEntityMetadata(returnedTypeCode);
                newFetchXml = EnsureLayoutBuildableFetchXml(newFetchXml, meta);
                effectiveFetchXml = newFetchXml;

                {
                    var serverError = ValidateFetchXmlExpression(newFetchXml);
                    if (serverError != null)
                    {
                        var validationHint = currentQueryType == 4
                            ? $"{ServerValidationHint} For Quick Find views (querytype=4), FetchXML validation can reject 'like' conditions on Memo, long-text (2000+ chars), or PowerFx Formula columns — use manage_admin(resource='search_index', action='set_find_columns', entity_name='{entityName}', payload={{\"columns\":[...]}}) to apply Quick Find find columns instead."
                            : ServerValidationHint;
                        return Error(
                            $"UPDATE view '{currentViewName}' ({updateId}) on '{entityName}' blocked — FetchXML failed server-side validation. {serverError}",
                            validationHint,
                            BuildBlockedValidationDto("update", entityName, updateId, currentViewName,
                                [serverError], null));
                    }
                }

                if (regenerateLayout)
                {
                    var built = BuildLayoutXmlFromFetch(returnedTypeCode, newFetchXml, meta);
                    if (built.Error != null)
                        return Error($"UPDATE view '{currentViewName}' ({updateId}) on '{entityName}' blocked — {built.Error}",
                            $"Fix the FetchXML — grid columns are auto-generated from its attributes. Use inspect_metadata(resource='tables', name='{entityName}') to list valid fields.");
                    var (mergedXml, mergeWarnings) = ViewXmlHelper.MergeLayoutCustomizations(built.Xml, currentLayoutXml);
                    newLayoutXml = mergedXml;
                    if (mergeWarnings.Count > 0)
                        cellPatchWarnings = mergeWarnings;
                }
            }
            if (hasCellUpdates)
            {
                var (instructions, parseError) = ParseCellUpdates(cellUpdatesJson);
                if (parseError != null)
                    return Error(parseError,
                        "Expected format: [{\"cell_name\":\"...\",\"set_attributes\":{\"ishidden\":\"1\"}}]. Call read_instruction(name='docs://instructions_for_views', section='hidden_columns').");

                var cellNameErrors = NormalizeCellUpdateNames(instructions, effectiveFetchXml, entityName);
                if (cellNameErrors.Count > 0)
                    return Error(NameResolutionMessage("update", entityName, cellNameErrors),
                        $"Use inspect_metadata(resource='tables', name='{entityName}') to list valid fields. Use a more specific name when matches are ambiguous.", new { errors = cellNameErrors });

                var iconError = NormalizeAndValidateIconUpdates(instructions);
                if (iconError != null)
                    return Error($"UPDATE view '{currentViewName}' ({updateId}) on '{entityName}' blocked — {iconError}",
                        "Call read_instruction(name='docs://instructions_for_views', section='custom_icons') for the cell attribute contract.");

                var (patchedXml, patchErrors, patchWarnings) = ViewXmlHelper.ApplyCellAttributeUpdates(newLayoutXml, instructions);
                if (patchErrors.Count > 0)
                    return Error(
                        $"UPDATE view '{currentViewName}' ({updateId}) blocked — cell patch failed ({patchErrors.Count} error(s)). First: {patchErrors[0]}",
                        regenerateLayout ? "Use a cell name generated from the attributes in the supplied fetchxml."
                            : "Use manage_ui(resource='view') action='detail' to see current LayoutXML cells.",
                        new { errors = patchErrors });

                newLayoutXml = patchedXml;
                if (patchWarnings.Count > 0)
                {
                    cellPatchWarnings ??= [];
                    cellPatchWarnings.AddRange(patchWarnings);
                }
            }

            if (!regenerateLayout)
                newLayoutXml = EnsureObjectTypeCode(newLayoutXml, entityName);

            // Backup runs only when actually mutating (after DryRun check below)
            {
                var validationResult = RunValidation(newLayoutXml, newFetchXml, effectiveFetchXml,
                    currentQueryType, currentFetchXml);
                if (validationResult != null)
                    return Error(
                        $"UPDATE view '{currentViewName}' ({updateId}) on '{entityName}' blocked — {validationResult.Value.Errors.Count} validation error(s). First: {validationResult.Value.Errors[0]}",
                        ValidationFailedHint,
                        BuildBlockedValidationDto("update", entityName, updateId, currentViewName,
                            validationResult.Value.Errors, validationResult.Value.Warnings));
            }

            {
                var fieldErrors = ValidateFieldNames(entityName, effectiveFetchXml);
                if (fieldErrors.Count > 0)
                    return Error(
                        $"UPDATE view '{currentViewName}' ({updateId}) on '{entityName}' blocked — {fieldErrors.Count} field(s) not found in entity metadata. First: {fieldErrors[0]}",
                        $"Use inspect_metadata(resource='tables', name='{entityName}') to list all available fields.",
                        BuildBlockedValidationDto("update", entityName, updateId, currentViewName,
                            fieldErrors, null));
            }

            var updatedParts = DetermineUpdatedParts(hasCellUpdates, newFetchXml != null, regenerateLayout, hasLayoutXml);
            if (description != null)
                updatedParts += " + Description";

            var update = new Entity(currentView.LogicalName, updateId);
            update["layoutxml"] = newLayoutXml;
            if (newFetchXml != null)
                update["fetchxml"] = newFetchXml;
            if (!isPersonal)
                update["returnedtypecode"] = returnedTypeCode;
            if (description != null)
                update["description"] = description;
            if (_options.DryRun)
                return PreviewMutation($"Would UPDATE view '{currentViewName}' ({updateId}) on entity '{entityName}'.", new UpsertViewResult
                {
                    Action = "update",
                    Entity = entityName,
                    ViewId = updateId.ToString(),
                    ViewName = currentViewName,
                    QueryType = currentQueryType,
                    QueryTypeName = MapQueryType(currentQueryType),
                    Status = "not_executed",
                    Validated = true,
                    UpdatedParts = updatedParts,
                    Description = description,
                    Published = false
                }, solutionUniqueName);

            var (fetchBackupPath, layoutBackupPath) = ViewBackupHelper.SaveBackup(entityName, updateId, currentViewName, currentFetchXml, currentLayoutXml, _workspaceFolder, _envFolder, "update", McpUndoPipeline.ResolveHost(_orgService, _environmentHost));
            DataverseMutationExecutor.Update(_context, _orgService, update);

            var published = _publishOnUpdate && PublishHelper.PublishEntity(_context, _orgService, returnedTypeCode);

            var quickFindColumns = currentQueryType == 4 ? ExtractQuickFindColumns(effectiveFetchXml) : null;

            var publishSuffix = published ? "published" : "not published";
            var text = $"Updated view '{currentViewName}' ({updateId}) on '{entityName}' — {updatedParts}" +
                $", validated, {publishSuffix}. Backup saved." +
                (quickFindColumns?.Count > 0 ? $" {quickFindColumns.Count} find columns (see quickFindColumns)." : "") +
                (cellPatchWarnings?.Count > 0 ? $" {cellPatchWarnings.Count} cell patch warning(s) (see validationWarnings)." : "");

            return CompleteMutation(text, new UpsertViewResult
            {
                Action = "updated", Entity = entityName, ViewId = updateId.ToString(), ViewName = currentViewName,
                QueryType = currentQueryType, QueryTypeName = MapQueryType(currentQueryType),
                Status = "updated", Validated = true,
                UpdatedParts = updatedParts, Description = description, ValidationWarnings = cellPatchWarnings,
                FetchXmlBackupPath = fetchBackupPath, LayoutXmlBackupPath = layoutBackupPath, Published = published,
                QuickFindColumns = quickFindColumns?.Count > 0 ? quickFindColumns : null
            }, updateId, solutionUniqueName);
        }

        private CallToolResult UpdateViewMetadata(string entityName, Entity currentView,
            string description, string solutionUniqueName)
        {
            var viewName = currentView.GetAttributeValue<string>("name") ?? "";
            var result = new UpsertViewResult
            {
                Action = "update", Entity = entityName, ViewId = currentView.Id.ToString(), ViewName = viewName,
                Status = "not_executed", UpdatedParts = description != null ? "Description" : null,
                Description = description
            };
            var viewLabel = $"'{viewName}' ({currentView.Id}) on '{entityName}'";
            var text = $"View {viewLabel}.";
            if (_options.DryRun)
                return PreviewMutation(description != null ? $"Would update description for view {viewLabel}." : $"View {viewLabel}.",
                    result, solutionUniqueName);

            if (description != null)
            {
                var update = new Entity("savedquery", currentView.Id) { ["description"] = description };
                DataverseMutationExecutor.Update(_context, _orgService, update);
                var tableName = currentView.GetAttributeValue<string>("returnedtypecode") ?? entityName;
                result.Published = _publishOnUpdate && PublishHelper.PublishEntity(_context, _orgService, tableName);
                text = $"Updated description for view {viewLabel}.";
            }

            result.Action = "updated";
            result.Status = "updated";
            return CompleteMutation(text, result, currentView.Id, solutionUniqueName);
        }

        private static string DetermineUpdatedParts(bool usedCellPatch, bool hasFetchXml, bool regeneratedLayout, bool hasCustomLayout = false)
        {
            string layoutPart;
            if (regeneratedLayout)
                layoutPart = usedCellPatch ? "LayoutXML (regenerated from FetchXML with cell patch)" : "LayoutXML (regenerated from FetchXML)";
            else if (hasCustomLayout)
                layoutPart = usedCellPatch ? "LayoutXML (custom with cell patch)" : "LayoutXML (custom)";
            else if (usedCellPatch)
                layoutPart = "LayoutXML (cell patch)";
            else
                layoutPart = "LayoutXML only";

            return hasFetchXml
                ? layoutPart.Replace(" only", "") + " + FetchXML"
                : layoutPart;
        }


        private CallToolResult HandleRename(string entityName, string viewId, string viewName, string solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(viewId))
                return Error("view_id is required when action='rename'.",
                    "Use manage_ui(resource='view') action='list' to find views, then pass view_id.");
            if (!Guid.TryParse(viewId.Trim(), out var renameId))
                return Error($"'{viewId}' is not a valid GUID.",
                    "Use manage_ui(resource='view') action='list' to find views, then pass a valid view_id GUID.");
            if (string.IsNullOrWhiteSpace(viewName))
                return Error("view_name is required when action='rename'.",
                    "Pass the new name in view_name.");

            viewName = viewName.Trim();

            var currentView = RetrieveView(renameId);
            if (currentView == null)
                return Error(
                    $"View not found (view_id={renameId}).",
                    $"Use manage_ui(resource='view') action='list' entity_name='{entityName}' to find valid view IDs.");

            if (solutionUniqueName != null && currentView.LogicalName == "userquery")
                return Error("solution_name is only supported for system views (savedquery).");

            if (CheckViewCustomizable(currentView, entityName, "rename") is { } nonCustomizableRenameError)
                return nonCustomizableRenameError;

            var oldName = currentView.GetAttributeValue<string>("name") ?? "";
            var returnedTypeCode = currentView.GetAttributeValue<string>("returnedtypecode") ?? entityName;

            var currentFetchXml = currentView.GetAttributeValue<string>("fetchxml") ?? "";
            var currentLayoutXml = currentView.GetAttributeValue<string>("layoutxml") ?? "";
            var update = new Entity(currentView.LogicalName, renameId) { ["name"] = viewName };
            if (_options.DryRun)
                return PreviewMutation($"Would RENAME view '{oldName}' to '{viewName}' ({renameId}) on entity '{entityName}'.", new UpsertViewResult
                {
                    Action = "rename",
                    Entity = entityName,
                    ViewId = renameId.ToString(),
                    ViewName = viewName,
                    Status = "not_executed",
                    Published = false
                }, solutionUniqueName);

            // Backup only when actually mutating
            var (fetchBackupPath, layoutBackupPath) = ViewBackupHelper.SaveBackup(entityName, renameId, oldName, currentFetchXml, currentLayoutXml, _workspaceFolder, _envFolder, "rename", McpUndoPipeline.ResolveHost(_orgService, _environmentHost));
            DataverseMutationExecutor.Update(_context, _orgService, update);

            var published = PublishHelper.PublishEntity(_context, _orgService, returnedTypeCode);

            var text = $"Renamed view '{oldName}' to '{viewName}' ({renameId}) on '{entityName}'{PublishHelper.Suffix(published)} Backup saved.";

            return CompleteMutation(text, new UpsertViewResult
            {
                Action = "renamed", Entity = entityName, ViewId = renameId.ToString(), ViewName = viewName,
                Status = PublishHelper.Status(published, "renamed"), Validated = false,
                FetchXmlBackupPath = fetchBackupPath, LayoutXmlBackupPath = layoutBackupPath, Published = published
            }, renameId, solutionUniqueName);
        }


        private CallToolResult HandleSetDefault(string entityName, string viewId, string viewName, string solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(viewId) && string.IsNullOrWhiteSpace(viewName))
                return Error("view_id or view_name is required when action='set_default'.",
                    "Use manage_ui(resource='view') action='list' to find views, then pass view_id or a unique view_name.");

            Guid targetId;

            if (!string.IsNullOrWhiteSpace(viewId))
            {
                if (!Guid.TryParse(viewId.Trim(), out targetId))
                    return Error($"'{viewId}' is not a valid GUID.",
                        "Use manage_ui(resource='view') action='list' to find views, then pass a valid view_id GUID.");

                var check = TryGetSystemView(targetId);
                if (check == null)
                    return Error(
                        $"View not found (view_id={targetId}).",
                        $"Use manage_ui(resource='view') action='list' entity_name='{entityName}' to find valid view IDs.");

                viewName = check.GetAttributeValue<string>("name") ?? targetId.ToString();
                var qt = check.GetAttributeValue<int>("querytype");
                if (qt != 0)
                    return Error($"Only Public views (querytype=0) can be set as default — view {targetId} is {MapQueryType(qt)} (querytype={qt}).",
                        $"Pick a Public view (querytype=0) — use manage_ui(resource='view') action='list' entity_name='{entityName}' to find one.");
            }
            else
            {
                var resolved = ResolveViewByName(entityName, viewName, false, "set_default");
                if (!string.IsNullOrEmpty(resolved.Error))
                    return Error(resolved.Error, resolved.Hint, details: resolved.Candidates);
                targetId = resolved.ViewId;
                viewName = resolved.View.GetAttributeValue<string>("name") ?? targetId.ToString();
            }

            // Dataverse allows multiple isdefault=true at data level (UI enforces one) —
            // clear previous Public defaults of this entity so exactly one remains.
            var prevQuery = new QueryExpression("savedquery") { ColumnSet = new ColumnSet("savedqueryid") };
            prevQuery.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entityName);
            prevQuery.Criteria.AddCondition("querytype", ConditionOperator.Equal, 0);
            prevQuery.Criteria.AddCondition("isdefault", ConditionOperator.Equal, true);
            prevQuery.Criteria.AddCondition("savedqueryid", ConditionOperator.NotEqual, targetId);
            var previousDefaults = DraftReader.Read(_orgService, prevQuery).Entities;

            if (_options.DryRun)
                return PreviewMutation($"Would SET DEFAULT view '{viewName}' ({targetId}) on entity '{entityName}'" +
                    (previousDefaults.Count > 0 ? $", clearing {previousDefaults.Count} previous default(s)." : "."), new UpsertViewResult
                {
                    Action = "set_default",
                    Entity = entityName,
                    ViewId = targetId.ToString(),
                    ViewName = viewName,
                    Status = "not_executed",
                    ClearedPreviousDefaults = previousDefaults.Count > 0 ? previousDefaults.Count : null,
                    Published = false
                }, solutionUniqueName);

            foreach (var prev in previousDefaults)
                DataverseMutationExecutor.Update(_context, _orgService, new Entity("savedquery", prev.Id) { ["isdefault"] = false });

            var update = new Entity("savedquery", targetId) { ["isdefault"] = true };
            DataverseMutationExecutor.Update(_context, _orgService, update);

            var published = PublishHelper.PublishEntity(_context, _orgService, entityName);

            var clearedText = previousDefaults.Count > 0 ? $", cleared {previousDefaults.Count} previous default(s)" : "";
            return CompleteMutation($"Set default view for '{entityName}' to '{viewName}' ({targetId}){clearedText}{PublishHelper.Suffix(published)}", new UpsertViewResult
            {
                Action = "set_default", Entity = entityName, ViewId = targetId.ToString(), ViewName = viewName,
                Status = PublishHelper.Status(published, "set_default"), Validated = false,
                ClearedPreviousDefaults = previousDefaults.Count > 0 ? previousDefaults.Count : null,
                Published = published
            }, targetId, solutionUniqueName);
        }

        private CallToolResult HandleSetState(string entityName, Guid viewId, string requestedState, string solutionUniqueName)
        {
            var view = TryGetSystemView(viewId);
            if (view == null || !string.Equals(view.GetAttributeValue<string>("returnedtypecode"), entityName, StringComparison.OrdinalIgnoreCase))
                return Error($"View '{viewId:D}' was not found for table '{entityName}'.",
                    "Use manage_ui(resource='view', action='list') to find a Public View on the requested table.");

            if (view.GetAttributeValue<int?>("querytype") != 0)
                return Error("set_state is supported only for Public Views (querytype=0).");

            var activate = requestedState == "active";
            var isDefault = view.GetAttributeValue<bool>("isdefault");
            if (!activate && isDefault)
                return Error("The default Public View cannot be deactivated.",
                    "Use manage_ui(resource='view', action='set_default') to choose another active Public View first.");

            var targetState = activate ? 0 : 1;
            var currentState = view.GetAttributeValue<OptionSetValue>("statecode")?.Value;
            var result = new UpsertViewResult
            {
                Action = "set_state",
                Entity = entityName,
                ViewId = viewId.ToString(),
                ViewName = view.GetAttributeValue<string>("name"),
                QueryType = 0,
                Source = "system",
                IsDefault = isDefault,
                IsActive = currentState.HasValue ? currentState == 0 : null,
                RequestedState = requestedState,
                SolutionName = solutionUniqueName
            };
            var label = $"Public View '{result.ViewName ?? result.ViewId}' ({viewId:D})";
            if (currentState == targetState)
            {
                result.Status = "no_changes";
                var unchanged = $"{label} is already {requestedState}.";
                return _options.DryRun ? DryRun(unchanged, result) : Success(unchanged, result);
            }

            if (view.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value == false)
                return Error($"{label} is protected by a managed property and its state cannot be changed.");

            if (_options.DryRun)
            {
                result.Status = "not_executed";
                return DryRun($"Would set {label} to {requestedState} {(PublishHelper.IsPublishSuppressed ? "without publishing" : $"and publish table '{entityName}'")}.", result);
            }

            var request = new UpdateRequest
            {
                Target = new Entity("savedquery", viewId)
                {
                    ["statecode"] = new OptionSetValue(targetState),
                    ["statuscode"] = new OptionSetValue(activate ? 1 : 2)
                }
            };
            if (solutionUniqueName != null)
                request["SolutionUniqueName"] = solutionUniqueName;
            DataverseMutationExecutor.Execute(_context, _orgService, request);

            result.IsActive = activate;
            result.Published = PublishHelper.PublishEntity(_context, _orgService, entityName);
            result.Status = PublishHelper.Status(result.Published, "state_changed");
            var message = $"Set {label} to {requestedState}.";
            if (PublishHelper.IsPublishSuppressed)
                return Success($"{message} {PublishHelper.Skipped}", result);
            return result.Published
                ? Success($"{message} Published table '{entityName}'.", result)
                : Partial($"{message} Publishing failed. Retry with manage_admin(resource='publish', target='{entityName}').", result);
        }

        private async Task<CallToolResult> HandleDeleteAsync(McpServer server, string entityNameInput, string viewIdInput,
            bool isPersonalView, bool publish)
        {
            if (isPersonalView)
                return Error("delete is supported only for Public Views (savedquery, querytype=0).");
            if (!Guid.TryParse(viewIdInput, out var viewId) || viewId == Guid.Empty)
                return Error("A valid Public View GUID is required for action='delete'.",
                    "Use manage_ui(resource='view', action='list') to find the view, then pass its GUID as id.");

            var view = TryGetSystemView(viewId);
            if (view == null)
                return Error($"Public View '{viewId:D}' was not found.");

            var isManaged = view.GetAttributeValue<bool?>("ismanaged");
            if (isManaged == true)
                return Error($"Managed Public View '{viewId:D}' cannot be deleted.");
            if (isManaged == null)
                return Error($"Could not verify that Public View '{viewId:D}' is unmanaged. Deletion blocked.");

            if (view.GetAttributeValue<int?>("querytype") != 0)
                return Error("delete is supported only for Public Views (savedquery, querytype=0).");
            var isDefault = view.GetAttributeValue<bool?>("isdefault");
            if (isDefault == true)
                return Error($"The default Public View '{viewId:D}' cannot be deleted.",
                    "Use manage_ui(resource='view', action='set_default') to choose another active Public View first.");
            if (isDefault == null || view.GetAttributeValue<BooleanManagedProperty>("canbedeleted")?.Value != true)
                return Error($"Public View '{viewId:D}' is protected or could not be verified as deletable.");

            var entityName = view.GetAttributeValue<string>("returnedtypecode");
            if (string.IsNullOrWhiteSpace(entityName) || !Regex.IsMatch(entityName, @"\A[a-zA-Z0-9_]+\z"))
                return Error($"Could not verify the table for Public View '{viewId:D}'. Deletion blocked.");
            if (!string.IsNullOrWhiteSpace(entityNameInput))
            {
                var scopedEntity = DisplayNameFirstResolver.ResolveEntity(_orgService, entityNameInput.Trim(), "manage_ui(resource='view')");
                if (!scopedEntity.IsSuccess || !string.Equals(scopedEntity.Value.LogicalName, entityName, StringComparison.OrdinalIgnoreCase))
                    return Error($"Public View '{viewId:D}' belongs to table '{entityName}'.",
                        "Pass the view's table in entity_name or omit it to select by GUID.");
            }

            var dependencies = DependencyInspector.RetrieveForDelete(_orgService, SavedQueryComponentType, viewId);
            if (dependencies.Entities.Count != 0 || dependencies.MoreRecords)
                return Error($"Public View '{viewId:D}' has deletion dependencies or the dependency result is incomplete.",
                    "Use inspect_metadata(resource='dependencies') with component_type=26 and mode='for_delete' to review blockers.",
                    new
                    {
                        viewId,
                        count = dependencies.Entities.Count,
                        hasMore = dependencies.MoreRecords,
                        dependencies = dependencies.Entities.Select(DependencyInspector.Describe).ToArray()
                    });

            var result = new UpsertViewResult
            {
                Action = "delete",
                Entity = entityName,
                ViewId = viewId.ToString(),
                ViewName = view.GetAttributeValue<string>("name"),
                QueryType = 0,
                Source = "system",
                IsManaged = false,
                IsDefault = false
            };
            var label = $"Public View '{result.ViewName ?? result.ViewId}' ({viewId:D})";
            if (_options.DryRun)
            {
                result.Status = "not_executed";
                var publishPlan = publish ? $" and publish table '{entityName}'" : "";
                return DryRun($"Would back up and delete {label}{publishPlan}. No deletion blockers found.", result);
            }

            _context.AssertMutationAllowed($"Delete savedquery {viewId:D}");
            var askUser = AskUser ?? InteractiveConfirmation.FormHandler(server);
            var envName = string.IsNullOrWhiteSpace(_envFolder) ? "default" : _envFolder;
            result.Status = "not_confirmed";
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser, _context.ElicitationPolicy,
                $"Delete Public View \"{result.ViewName ?? result.ViewId}\" on \"{entityName}\" in {envName}?\n" +
                "Affects all users. Backup saved automatically.",
                "confirmDeleteSystemView",
                "Yes, delete Public View",
                $"Deleting {label}",
                cancelledResult: result).ConfigureAwait(false);
            if (blocked != null) return blocked;

            var reporter = McpProgressContext.Current;
            await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 20, $"Backing up {label}...").ConfigureAwait(false);
            var workspaceFolder = await WorkspaceFolderHelper.GetAsync(server).ConfigureAwait(false);
            result.BackupPath = ViewBackupHelper.SaveDeleteBackup(workspaceFolder, entityName, view, _envFolder, McpUndoPipeline.ResolveHost(_orgService, _environmentHost));

            await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 50, $"Deleting {label}...").ConfigureAwait(false);
            try
            {
                using (reporter.StartHeartbeat($"Deleting {label}", 55, 100))
                {
                    DataverseMutationExecutor.Delete(_context, _orgService, "savedquery", viewId);
                }
            }
            catch (Exception)
            {
                result.Status = "delete_unconfirmed";
                return Error($"Dataverse did not confirm deletion of {label}.",
                    "The backup was saved. Check whether the view still exists before retrying.", result);
            }

            if (publish)
                await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 80, $"Publishing table '{entityName}'...").ConfigureAwait(false);
            result.Published = publish && PublishHelper.PublishEntity(_context, _orgService, entityName);
            result.Status = publish && !result.Published ? "deleted_publish_failed" : "deleted";
            await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted {label}.").ConfigureAwait(false);
            var message = $"Deleted {label}. Backup saved to '{result.BackupPath}'.";
            if (result.Status == "deleted_publish_failed")
                return Partial($"{message} Publishing failed. Retry with manage_admin(resource='publish', target='{entityName}').", result);
            return Success(result.Published ? $"{message} Published table '{entityName}'." : message, result);
        }

        private CallToolResult HandlePersonalViewSharing(string action, string entityNameInput, string viewIdInput,
            string userId, string teamId)
        {
            if (!Guid.TryParse(viewIdInput, out var viewId) || viewId == Guid.Empty)
                return Error($"A valid Personal View GUID is required for action='{action}'.",
                    "Use manage_ui(resource='view', action='list') with payload.is_personal_view=true, then pass its GUID as id.");

            var hasUser = !string.IsNullOrWhiteSpace(userId);
            var hasTeam = !string.IsNullOrWhiteSpace(teamId);
            if (hasUser == hasTeam)
                return Error("Pass exactly one of payload.user_id or payload.team_id.");
            var principalKey = hasUser ? "user_id" : "team_id";
            if (!Guid.TryParse(hasUser ? userId : teamId, out var principalId) || principalId == Guid.Empty)
                return Error($"payload.{principalKey} must be a non-empty GUID.");

            var view = TryGetPersonalView(viewId, new ColumnSet("name", "returnedtypecode", "ownerid"));
            if (view == null)
                return Error($"Personal View '{viewId:D}' was not found.");

            var entityName = view.GetAttributeValue<string>("returnedtypecode");
            if (!string.IsNullOrWhiteSpace(entityNameInput))
            {
                var scopedEntity = DisplayNameFirstResolver.ResolveEntity(_orgService, entityNameInput.Trim(), "manage_ui(resource='view')");
                if (!scopedEntity.IsSuccess || !string.Equals(scopedEntity.Value.LogicalName, entityName, StringComparison.OrdinalIgnoreCase))
                    return Error($"Personal View '{viewId:D}' belongs to table '{entityName}'.",
                        "Pass the view's table in entity_name or omit it to select by GUID.");
            }

            var principalType = hasUser ? "systemuser" : "team";
            var principalNameColumn = hasUser ? "fullname" : "name";
            var principalRef = new EntityReference(principalType, principalId);
            var principal = DataverseSharingReader.FindRecipient(_orgService, principalRef);
            var recipientType = hasUser ? "User" : "Team";
            if (principal == null)
                return Error($"{recipientType} '{principalId:D}' was not found.");

            var result = new UpsertViewResult
            {
                Action = action,
                Entity = entityName,
                ViewId = viewId.ToString("D"),
                ViewName = view.GetAttributeValue<string>("name"),
                Source = "personal",
                PrincipalId = principalId.ToString("D"),
                PrincipalType = hasUser ? "user" : "team",
                PrincipalName = principal.GetAttributeValue<string>(principalNameColumn)
            };
            var viewLabel = $"Personal View '{result.ViewName ?? result.ViewId}' ({viewId:D})";
            var recipient = $"{recipientType} '{result.PrincipalName ?? result.PrincipalId}' ({principalId:D})";
            var owner = view.GetAttributeValue<EntityReference>("ownerid");
            if (owner?.Id == principalId && string.Equals(owner.LogicalName, principalType, StringComparison.OrdinalIgnoreCase))
                return Error($"{recipient} owns {viewLabel}. Sharing applies to recipients other than the owner.", details: result);

            var target = view.ToEntityReference();
            var previous = DataverseSharingReader.ReadDirectAccess(_orgService, target, principalRef);
            var isShare = action == "share";
            var requested = isShare ? previous | AccessRights.ReadAccess : AccessRights.None;
            result.PreviousAccessRights = previous.ToString();
            result.RequestedAccessRights = requested.ToString();

            if (requested == previous)
            {
                result.Status = "no_changes";
                var message = isShare ? $"{recipient} already has shared Read access to {viewLabel}."
                    : $"{viewLabel} has no direct share for {recipient}.";
                return _options.DryRun ? DryRun(message, result) : Success(message, result);
            }

            if (_options.DryRun)
            {
                result.Status = "not_executed";
                return DryRun(isShare ? $"Would grant Read access to {viewLabel} for {recipient}."
                    : $"Would revoke direct shared access to {viewLabel} for {recipient}.", result);
            }

            DataverseSharingWriter.SetDirectAccess(_context, _orgService, target, principalRef, previous, requested);
            result.Status = isShare ? "shared" : "unshared";
            return Success(isShare ? $"Shared {viewLabel} with {recipient} for Read access."
                : $"Revoked direct shared access to {viewLabel} for {recipient}.", result);
        }

        private CallToolResult PreviewMutation(string text, UpsertViewResult result, string solutionUniqueName)
        {
            result.SolutionName = solutionUniqueName;
            if (solutionUniqueName != null)
                text += $" Would add view to solution '{solutionUniqueName}'.";

            return DryRun(text, result);
        }

        private CallToolResult CompleteMutation(string text, UpsertViewResult result, Guid viewId, string solutionUniqueName)
        {
            if (solutionUniqueName != null)
            {
                var association = SolutionComponentCreateHelper.AddExistingComponent(
                    _context, _orgService, viewId, SavedQueryComponentType, solutionUniqueName);
                result.SolutionName = association.SolutionUniqueName;
                result.IsAddToSolution = association.IsAddToSolution;
                result.AddToSolutionMethod = association.AddToSolutionMethod;
                result.AddToSolutionWarning = association.AddToSolutionWarning;
                text += association.IsAddToSolution
                    ? $" Added view to solution '{association.SolutionUniqueName}'."
                    : $" Failed to add view to solution '{association.SolutionUniqueName}': {association.AddToSolutionWarning}";
            }

            return Success(text, result);
        }


        private CallToolResult HandleUndo(string entityName, string viewId,
            string backupPathArg, string layoutBackupPathArg, string solutionUniqueName = null)
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgService, _environmentHost);
            Guid requestedId = Guid.Empty;
            if (!string.IsNullOrWhiteSpace(viewId))
            {
                if (!Guid.TryParse(viewId.Trim(), out requestedId) || requestedId == Guid.Empty)
                    return Error($"'{viewId}' is not a valid GUID.",
                        "Use manage_ui(resource='view') action='list' to find views, then pass a valid view_id GUID.");
            }
            if (string.IsNullOrWhiteSpace(backupPathArg))
                return Error("payload.backup_path is required when action='undo'.",
                    "Pass payload.backup_path=<.view.json or .personal-view.json> (for delete undo) OR payload.backup_path=<.fetchxml.xml> + payload.backup_path2=<.layoutxml.xml> (for update undo). Backups are at: .devkit/{envId}/view/{entity}/");

            var resolvedPrimaryPath = DevKitWorkspaceHelper.ResolveBackupPath(backupPathArg, _workspaceFolder);
            if (string.IsNullOrWhiteSpace(layoutBackupPathArg) &&
                (resolvedPrimaryPath.EndsWith(".view.json", StringComparison.OrdinalIgnoreCase) ||
                 resolvedPrimaryPath.EndsWith(".personal-view.json", StringComparison.OrdinalIgnoreCase)))
            {
                return RestoreDeletedViewFromBackup(entityName, requestedId, resolvedPrimaryPath, solutionUniqueName, currentHost);
            }

            if (requestedId == Guid.Empty)
                return Error("view_id is required when action='undo' with a .fetchxml.xml/.layoutxml.xml pair.",
                    "Use manage_ui(resource='view') action='list' to find views, then pass id.");
            var undoId = requestedId;
            if (string.IsNullOrWhiteSpace(entityName))
                return Error("entity_name is required when action='undo' with a .fetchxml.xml/.layoutxml.xml pair.");

            if (string.IsNullOrWhiteSpace(layoutBackupPathArg))
                return Error("payload.backup_path2 (.layoutxml.xml backup file path) is required when undoing a view update pair.",
                    "Pass BOTH backup files of one pair: payload.backup_path=<.fetchxml.xml path> and payload.backup_path2=<.layoutxml.xml path>. Backup pairs are at: .devkit/{envId}/view/{entity}/");

            var fetchBackupPath = resolvedPrimaryPath;
            if (!fetchBackupPath.EndsWith(".fetchxml.xml", StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"payload.backup_path must be a .fetchxml.xml, .view.json, or .personal-view.json backup file: '{fetchBackupPath}'.",
                    "Pass payload.backup_path=<.fetchxml.xml> and payload.backup_path2=<.layoutxml.xml> for update undo, or payload.backup_path=<.view.json> for delete undo.");
            var layoutBackupPath = DevKitWorkspaceHelper.ResolveBackupPath(layoutBackupPathArg, _workspaceFolder);
            if (!layoutBackupPath.EndsWith(".layoutxml.xml", StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"payload.backup_path2 must be a .layoutxml.xml backup file: '{layoutBackupPath}'.",
                    "A backup pair is {viewId:N}-{timestamp}-{action}.fetchxml.xml + .layoutxml.xml at: .devkit/{envId}/view/{entity}/ — pass the .fetchxml.xml file as payload.backup_path and the .layoutxml.xml file as payload.backup_path2.");

            var fetchStem = Path.GetFileName(fetchBackupPath);
            fetchStem = fetchStem.Substring(0, fetchStem.Length - ".fetchxml.xml".Length);
            var layoutStem = Path.GetFileName(layoutBackupPath);
            layoutStem = layoutStem.Substring(0, layoutStem.Length - ".layoutxml.xml".Length);
            if (!string.Equals(fetchStem, layoutStem, StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"backup_path and backup_path2 are not one backup pair — stems differ: '{fetchStem}' vs '{layoutStem}'.",
                    "Pass BOTH files of ONE pair (same {viewId}-{timestamp}-{action} stem) from a single update/rename/undo result — mixing files from different backups restores a hybrid state.");

            if (!File.Exists(fetchBackupPath))
                return Error(
                    $"Fetch backup file not found: '{fetchBackupPath}'.",
                    "Check the file path. Backup pairs are at: .devkit/{envId}/view/{entity}/");
            if (!File.Exists(layoutBackupPath))
                return Error(
                    $"Layout backup file not found: '{layoutBackupPath}'.",
                    "Check the file path. Backup pairs are at: .devkit/{envId}/view/{entity}/.");

            var fetchContent = File.ReadAllText(fetchBackupPath, Encoding.UTF8);
            var layoutContent = File.ReadAllText(layoutBackupPath, Encoding.UTF8);

            var backupHost = ViewBackupHelper.ExtractEnvironmentHostFromXmlComment(fetchContent)
                ?? ViewBackupHelper.ExtractEnvironmentHostFromXmlComment(layoutContent);
            var envError = McpUndoPipeline.ValidateEnvironmentHost(backupHost, currentHost, fetchBackupPath);
            if (envError != null)
                return envError;

            if (TryExtractViewIdFromBackup(fetchBackupPath, fetchContent, out var backupViewId) && backupViewId != undoId)
                return Error(
                    $"Backup file belongs to view '{backupViewId:D}', not '{undoId:D}'.",
                    "Pass the backup pair written for the target view_id.");
            var strippedFetch = ViewXmlHelper.StripXmlComments(fetchContent);
            if (string.IsNullOrWhiteSpace(strippedFetch))
                return Error(
                    $"Fetch backup file is empty (no FetchXML content): '{fetchBackupPath}'.",
                    "This backup has no FetchXML to undo. Try an earlier backup.");
            var fetchDoc = XDocument.Parse(strippedFetch);
            var restoredFetchXml = ViewXmlHelper.StripXmlDeclaration(fetchDoc.ToString());

            var strippedLayout = ViewXmlHelper.StripXmlComments(layoutContent);
            if (string.IsNullOrWhiteSpace(strippedLayout))
                return Error(
                    $"Layout backup file is empty (no LayoutXML content): '{layoutBackupPath}'.",
                    "This backup has no LayoutXML to undo. Try an earlier backup pair.");
            var layoutDoc = XDocument.Parse(strippedLayout);
            var restoredLayoutXml = ViewXmlHelper.StripXmlDeclaration(layoutDoc.ToString());

            var currentView = RetrieveView(undoId);
            if (currentView == null)
                return Error(
                    $"View not found (view_id={undoId}).",
                    $"Use manage_ui(resource='view') action='list' entity_name='{entityName}' to find valid view IDs.");

            var viewName = currentView.GetAttributeValue<string>("name") ?? "";
            var returnedTypeCode = currentView.GetAttributeValue<string>("returnedtypecode") ?? entityName;

            List<string> validationWarnings = null;
            {
                var allErrors = new List<string>();
                var allWarnings = new List<string>();

                var (layoutErrors, layoutWarnings) = ViewXmlHelper.ValidateLayoutXml(restoredLayoutXml);
                allErrors.AddRange(layoutErrors);
                allWarnings.AddRange(layoutWarnings);

                if (restoredFetchXml != null)
                {
                    var (fetchErrors, fetchWarnings) = ViewXmlHelper.ValidateFetchXml(restoredFetchXml);
                    allErrors.AddRange(fetchErrors);
                    allWarnings.AddRange(fetchWarnings);

                    var (syncErrors, syncWarnings) = ViewXmlHelper.ValidateSyncWithWarnings(
                        restoredFetchXml, restoredLayoutXml, currentView.GetAttributeValue<int?>("querytype"));
                    allErrors.AddRange(syncErrors);
                    allWarnings.AddRange(syncWarnings);
                }

                validationWarnings = allWarnings.Count > 0 ? allWarnings : null;

                if (allErrors.Count > 0)
                    return Error(
                        $"UNDO view '{viewName}' ({undoId}) on '{entityName}' blocked — backup file(s) failed validation ({allErrors.Count} error(s)). First: {allErrors[0]}",
                        "The backup file(s) may be corrupted — fix the XML in the backup file or use an earlier backup.",
                        BuildBlockedValidationDto("undo", entityName, undoId, viewName,
                            allErrors, allWarnings));
            }

            {
                var serverError = ValidateFetchXmlExpression(restoredFetchXml);
                if (serverError != null)
                    return Error(
                        $"UNDO view '{viewName}' ({undoId}) on '{entityName}' blocked — FetchXML failed server-side validation. {serverError}",
                        ServerValidationHint,
                        BuildBlockedValidationDto("undo", entityName, undoId, viewName,
                            [serverError], null));
            }

            var currentFetchXml = currentView.GetAttributeValue<string>("fetchxml") ?? "";
            var currentLayoutXml = currentView.GetAttributeValue<string>("layoutxml") ?? "";

            var isPersonalView = currentView.LogicalName == "userquery";
            var update = new Entity(currentView.LogicalName, undoId);
            update["layoutxml"] = restoredLayoutXml;
            update["fetchxml"] = restoredFetchXml;
            if (!isPersonalView)
                update["returnedtypecode"] = returnedTypeCode;
            if (_options.DryRun)
                return DryRun($"Would UNDO view '{viewName}' ({undoId}) from backup.", new UpsertViewResult
                {
                    Action = "undo",
                    Entity = entityName,
                    ViewId = undoId.ToString(),
                    ViewName = viewName,
                    Status = "not_executed",
                    Published = false
                });

            var (preFetchBackupPath, preLayoutBackupPath) = ViewBackupHelper.SaveBackup(entityName, undoId, viewName, currentFetchXml, currentLayoutXml, _workspaceFolder, _envFolder, "pre_undo", currentHost);
            DataverseMutationExecutor.Update(_context, _orgService, update);

            var published = !isPersonalView && PublishHelper.PublishEntity(_context, _orgService, returnedTypeCode);
            var undoResult = new UpsertViewResult
            {
                Action = "undo",
                Entity = entityName, ViewId = undoId.ToString(), ViewName = viewName,
                Status = "undone", Validated = true,
                ValidationWarnings = validationWarnings,
                FetchXmlBackupPath = preFetchBackupPath, LayoutXmlBackupPath = preLayoutBackupPath,
                Published = published
            };
            if (!isPersonalView && !string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                var assoc = SolutionComponentCreateHelper.AddExistingComponent(_context, _orgService, undoId, SavedQueryComponentType, solutionUniqueName);
                undoResult.SolutionName = assoc.SolutionUniqueName;
                undoResult.IsAddToSolution = assoc.IsAddToSolution;
                undoResult.AddToSolutionMethod = assoc.AddToSolutionMethod;
                undoResult.AddToSolutionWarning = assoc.AddToSolutionWarning;
            }

            var text = $"Undid view '{viewName}' ({undoId}) on '{entityName}' from backup pair" +
                ", validated" + (published ? ", published." : ".") +
                " Pre-undo state backed up." +
                (validationWarnings?.Count > 0 ? $" {validationWarnings.Count} validation warning(s) (see validationWarnings)." : "");

            return Success(text, undoResult);
        }

        private static bool TryExtractViewIdFromBackup(string path, string content, out Guid viewId)
        {
            if (DevKitWorkspaceHelper.TryExtractBackupGuidFromFileName(path, out viewId))
                return true;
            if (!string.IsNullOrWhiteSpace(content))
            {
                var match = Regex.Match(content, @"<!--\s*ViewId:\s*([0-9a-fA-F\-]{32,36})\s*-->", RegexOptions.IgnoreCase);
                if (match.Success && Guid.TryParse(match.Groups[1].Value, out viewId) && viewId != Guid.Empty)
                    return true;
            }
            viewId = Guid.Empty;
            return false;
        }

        private CallToolResult RestoreDeletedViewFromBackup(string entityName, Guid requestedId, string deleteBackupPath, string solutionUniqueName, string currentHost)
        {
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                deleteBackupPath,
                _workspaceFolder,
                expectedResource: "view",
                currentEnvironmentHost: currentHost);
            if (loadError != null)
                return loadError;

            var data = loaded.Envelope.Data;
            var backupViewId = McpUndoPipeline.GetGuid(data, "viewId") ?? Guid.Empty;
            if (backupViewId == Guid.Empty)
                return Error($"Delete backup file has no valid viewId: '{loaded.ResolvedPath}'.");
            if (requestedId != Guid.Empty && backupViewId != requestedId)
                return Error($"Backup file belongs to view '{backupViewId:D}', not '{requestedId:D}'.",
                    "Pass the delete backup file created for the target view_id.");
            var undoId = requestedId != Guid.Empty ? requestedId : backupViewId;

            var backupEntity = McpUndoPipeline.GetString(data, "entity");
            if (!string.IsNullOrWhiteSpace(entityName) && !string.IsNullOrWhiteSpace(backupEntity) &&
                !string.Equals(backupEntity, entityName, StringComparison.OrdinalIgnoreCase))
                return Error($"Backup file belongs to entity '{backupEntity}', not '{entityName}'.",
                    "Pass the delete backup file created for the target entity.");

            var isPersonalView = McpUndoPipeline.GetBool(data, "isPersonalView") == true
                || loaded.ResolvedPath.EndsWith(".personal-view.json", StringComparison.OrdinalIgnoreCase);

            var existing = RetrieveView(undoId);
            if (existing != null)
                return Error($"View '{undoId:D}' already exists.",
                    "To undo an existing view's XML, pass the .fetchxml.xml and .layoutxml.xml backup pair in backup_path and backup_path2.");

            var viewName = McpUndoPipeline.GetString(data, "viewName", "name") ?? "Restored View";
            var fetchXml = McpUndoPipeline.GetString(data, "fetchXml");
            var layoutXml = McpUndoPipeline.GetString(data, "layoutXml");
            var queryType = McpUndoPipeline.GetInt(data, "queryType") ?? 0;
            var description = McpUndoPipeline.GetString(data, "description");
            var targetEntity = string.IsNullOrWhiteSpace(backupEntity) ? entityName : backupEntity;

            if (isPersonalView)
            {
                if (_options.DryRun)
                    return DryRun($"Would UNDO delete (re-create) Personal View '{viewName}' ({undoId}) on '{targetEntity}' from '{loaded.ResolvedPath}'.",
                        new UpsertViewResult
                        {
                            Action = "undo",
                            Entity = targetEntity,
                            ViewId = undoId.ToString(),
                            ViewName = viewName,
                            Status = "not_executed",
                            Published = false
                        });

                var createPersonal = new Entity("userquery")
                {
                    ["name"] = viewName,
                    ["returnedtypecode"] = targetEntity,
                    ["querytype"] = queryType
                };
                if (!string.IsNullOrWhiteSpace(fetchXml)) createPersonal["fetchxml"] = fetchXml;
                if (!string.IsNullOrWhiteSpace(layoutXml)) createPersonal["layoutxml"] = layoutXml;
                if (description != null) createPersonal["description"] = description;

                var createdPersonalId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                    _context, _orgService, createPersonal, undoId,
                    out var reusedPersonalGuid, out var personalFallbackWarning);
                var sharedCount = McpUndoPipeline.GetInt(data, "sharedPrincipalCount") ?? 0;
                var shareNote = sharedCount > 0
                    ? $" Backup recorded {sharedCount} previously shared user/team principal(s) for reference only — re-share manually via action='share'."
                    : "";
                var personalGuidSummary = reusedPersonalGuid
                    ? $"original view ID ({createdPersonalId}) preserved"
                    : $"assigned NEW view ID ({createdPersonalId}; original {undoId} fallback)";

                return Success($"Undid delete — re-created Personal View '{viewName}' ({personalGuidSummary}) on '{targetEntity}' from '{loaded.ResolvedPath}'.{shareNote}",
                    new UpsertViewResult
                    {
                        Action = "undo",
                        Entity = targetEntity,
                        ViewId = createdPersonalId.ToString(),
                        ViewName = viewName,
                        Status = "undone",
                        BackupPath = loaded.ResolvedPath,
                        ValidationWarnings = personalFallbackWarning != null ? new List<string> { personalFallbackWarning } : null,
                        Published = false
                    });
            }

            var layoutJson = McpUndoPipeline.GetString(data, "layoutJson");
            var columnSetXml = McpUndoPipeline.GetString(data, "columnSetXml");
            var conditionalFormatting = McpUndoPipeline.GetString(data, "conditionalFormatting");
            var roleDisplayConditionsXml = McpUndoPipeline.GetString(data, "roleDisplayConditionsXml");
            var advancedGroupBy = McpUndoPipeline.GetString(data, "advancedGroupBy");
            var offlineSqlQuery = McpUndoPipeline.GetString(data, "offlineSqlQuery");
            var enableCrossPartition = McpUndoPipeline.GetBool(data, "enableCrossPartition");

            if (_options.DryRun)
                return DryRun($"Would UNDO delete (re-create) view '{viewName}' ({undoId}) on '{targetEntity}' from '{loaded.ResolvedPath}'.",
                    new UpsertViewResult
                    {
                        Action = "undo",
                        Entity = targetEntity,
                        ViewId = undoId.ToString(),
                        ViewName = viewName,
                        Status = "not_executed",
                        Published = false
                    });

            var createEntity = new Entity("savedquery")
            {
                ["name"] = viewName,
                ["returnedtypecode"] = targetEntity,
                ["querytype"] = queryType
            };
            if (!string.IsNullOrWhiteSpace(fetchXml)) createEntity["fetchxml"] = fetchXml;
            if (!string.IsNullOrWhiteSpace(layoutXml)) createEntity["layoutxml"] = layoutXml;
            if (description != null) createEntity["description"] = description;
            if (!string.IsNullOrWhiteSpace(layoutJson)) createEntity["layoutjson"] = layoutJson;
            if (!string.IsNullOrWhiteSpace(columnSetXml)) createEntity["columnsetxml"] = columnSetXml;
            if (!string.IsNullOrWhiteSpace(conditionalFormatting)) createEntity["conditionalformatting"] = conditionalFormatting;
            if (!string.IsNullOrWhiteSpace(roleDisplayConditionsXml)) createEntity["roledisplayconditionsxml"] = roleDisplayConditionsXml;
            if (!string.IsNullOrWhiteSpace(advancedGroupBy)) createEntity["advancedgroupby"] = advancedGroupBy;
            if (!string.IsNullOrWhiteSpace(offlineSqlQuery)) createEntity["offlinesqlquery"] = offlineSqlQuery;
            if (enableCrossPartition.HasValue) createEntity["enablecrosspartition"] = enableCrossPartition.Value;

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                _context, _orgService, createEntity, undoId,
                out var reusedOriginalGuid, out var fallbackWarning);
            var published = PublishHelper.PublishEntity(_context, _orgService, targetEntity);
            var guidSummary = reusedOriginalGuid
                ? $"original view ID ({createdId}) preserved"
                : $"assigned NEW view ID ({createdId}; original {undoId} fallback)";

            var result = new UpsertViewResult
            {
                Action = "undo",
                Entity = targetEntity,
                ViewId = createdId.ToString(),
                ViewName = viewName,
                Status = "undone",
                BackupPath = loaded.ResolvedPath,
                ValidationWarnings = fallbackWarning != null ? new List<string> { fallbackWarning } : null,
                Published = published
            };
            var summaryText = $"Undid delete — re-created view '{viewName}' ({guidSummary}) on '{targetEntity}' from '{loaded.ResolvedPath}'.";
            if (!string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                var assoc = SolutionComponentCreateHelper.AddExistingComponent(_context, _orgService, createdId, SavedQueryComponentType, solutionUniqueName);
                result.SolutionName = assoc.SolutionUniqueName;
                result.IsAddToSolution = assoc.IsAddToSolution;
                result.AddToSolutionMethod = assoc.AddToSolutionMethod;
                result.AddToSolutionWarning = assoc.AddToSolutionWarning;
                if (assoc.IsAddToSolution) summaryText += $" Added to solution '{assoc.SolutionUniqueName}'.";
            }

            return Success(summaryText, result);
        }


        private CallToolResult BuildViewDetailResult(Entity view, bool includeLayoutJson)
        {
            var isSystem = view.LogicalName == "savedquery";
            var viewId = GetViewId(view);
            var name = view.GetAttributeValue<string>("name") ?? "";
            var qt = view.GetAttributeValue<int>("querytype");
            var isActive = (view.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == 0;
            var description = view.GetAttributeValue<string>("description");
            var fetchXml = view.GetAttributeValue<string>("fetchxml") ?? "";
            var layoutXml = view.GetAttributeValue<string>("layoutxml") ?? "";
            var layoutJson = view.GetAttributeValue<string>("layoutjson");
            var conditionalFormatting = view.GetAttributeValue<string>("conditionalformatting");

            var columns = ParseViewColumns(layoutXml);
            var hiddenCount = columns?.Count(c => c.IsHidden) ?? 0;

            var entityLogical = view.GetAttributeValue<string>("returnedtypecode") ?? "";
            var text = $"'{name}' ({viewId}) on '{entityLogical}' — {MapQueryType(qt)} view, " +
                $"{(isSystem ? "system" : "personal")}" +
                (isSystem && view.GetAttributeValue<bool>("isdefault") ? ", default" : "") +
                $", {(isActive ? "active" : "inactive")}" +
                (columns != null ? $", {columns.Count} columns" + (hiddenCount > 0 ? $" ({hiddenCount} hidden)" : "") : "") +
                (IncludeViewDefinition ? ". fetchxml/layoutxml in structuredContent." : ". View definition omitted.");

            var omitLayoutJson = !includeLayoutJson && !string.IsNullOrEmpty(layoutXml);
            var layoutJsonHint = IncludeViewDefinition && omitLayoutJson && !string.IsNullOrWhiteSpace(layoutJson)
                ? "Pass include_layoutjson=true to include layoutJson."
                : null;

            return Success(text, new UpsertViewResult
            {
                Action = "detail",
                Entity = entityLogical,
                ViewId = viewId.ToString(),
                ViewName = name,
                Status = "success",
                QueryType = qt,
                QueryTypeName = MapQueryType(qt),
                IsActive = isActive,
                IsDefault = isSystem ? view.GetAttributeValue<bool>("isdefault") : null,
                IsManaged = isSystem ? view.GetAttributeValue<bool>("ismanaged") : null,
                Source = isSystem ? "system" : "personal",
                Description = string.IsNullOrWhiteSpace(description) ? null : description,
                Columns = columns,
                FetchXml = !IncludeViewDefinition || string.IsNullOrEmpty(fetchXml) ? null : fetchXml,
                LayoutXml = !IncludeViewDefinition || string.IsNullOrEmpty(layoutXml) ? null : layoutXml,
                LayoutJson = !IncludeViewDefinition || omitLayoutJson || string.IsNullOrWhiteSpace(layoutJson) ? null : layoutJson,
                IncludeLayoutJson = includeLayoutJson,
                ConditionalFormatting = !IncludeViewDefinition || string.IsNullOrWhiteSpace(conditionalFormatting) ? null : conditionalFormatting,
                QuickFindColumns = qt == 4 ? ExtractQuickFindColumns(fetchXml) : null
            }, hint: layoutJsonHint);
        }

        private static List<ViewColumnEntry> ParseViewColumns(string layoutXml)
        {
            if (string.IsNullOrEmpty(layoutXml))
                return null;

            var cells = XDocument.Parse(layoutXml).Descendants("cell")
                .Select(cell => new ViewColumnEntry
                {
                    Name = cell.Attribute("name")?.Value ?? "",
                    Width = cell.Attribute("width")?.Value,
                    IsHidden = cell.Attribute("ishidden")?.Value == "1",
                    ImageProviderWebResource = cell.Attribute("imageproviderwebresource")?.Value,
                    ImageProviderFunctionName = cell.Attribute("imageproviderfunctionname")?.Value
                })
                .ToList();

            return cells.Count > 0 ? cells : null;
        }

        private (Guid ViewId, Entity View, string Error, string Hint, List<ViewListEntry> Candidates) ResolveViewByName(
            string entityName,
            string viewName,
            bool isPersonalView,
            string actionName,
            int? queryTypeFilter = null)
        {
            if (string.IsNullOrWhiteSpace(viewName))
                return (Guid.Empty, null, $"view_name is required for '{actionName}' action.",
                    "Use manage_ui(resource='view') action='list' to find views, then pass view_name or view_id.", null);

            var nameFilter = viewName.Trim();
            var systemMatches = isPersonalView
                ? new List<Entity>()
                : FindViewsByNameContains(entityName, nameFilter).ToList();
            var personalMatches = isPersonalView
                ? FindPersonalViewsByNameContains(entityName, nameFilter).ToList()
                : new List<Entity>();

            IEnumerable<Entity> combined = systemMatches.Concat(personalMatches);
            if (queryTypeFilter.HasValue)
                combined = combined.Where(v => v.GetAttributeValue<int?>("querytype") == queryTypeFilter.Value);

            var matches = PreferExactViewNameMatches(combined, nameFilter);

            if (matches.Count == 0)
            {
                var scope = isPersonalView ? "personal view" : "system view";
                var qtSuffix = queryTypeFilter.HasValue ? $" with querytype={queryTypeFilter.Value} ({MapQueryType(queryTypeFilter.Value)})" : "";
                return (Guid.Empty, null,
                    $"No {scope} found matching name '{nameFilter}'{qtSuffix} for entity '{entityName}'.",
                    $"Use manage_ui(resource='view') action='list' entity_name='{entityName}' to find valid view names.", null);
            }

            if (matches.Count == 1)
            {
                var match = matches[0];
                return (GetViewId(match), match, null, null, null);
            }

            var candidates = matches.Select(v => ToViewListEntry(v)).ToList();
            return (Guid.Empty, null,
                $"Multiple views match '{nameFilter}' on '{entityName}'.",
                "Provide view_id to disambiguate.", candidates);
        }

        private (Guid ViewId, Entity View, string Error, string Hint, UpsertViewResult Details) ResolveViewByQueryType(
            string entityName,
            int queryType,
            bool isPersonalView,
            string actionName)
        {
            var tableName = isPersonalView ? "userquery" : "savedquery";
            var columns = isPersonalView
                ? new ColumnSet("userqueryid", "name", "querytype", "statecode", "modifiedon", "returnedtypecode")
                : new ColumnSet("savedqueryid", "name", "querytype", "isdefault", "statecode", "ismanaged", "modifiedon", "returnedtypecode");

            var query = new QueryExpression(tableName) { ColumnSet = columns };
            query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entityName);
            query.Criteria.AddCondition("querytype", ConditionOperator.Equal, queryType);
            query.AddOrder("name", OrderType.Ascending);

            var matches = DraftReader.Read(_orgService, query).Entities;
            if (matches.Count == 0)
            {
                var scope = isPersonalView ? "personal view" : "system view";
                return (Guid.Empty, null,
                    $"No {scope} found on '{entityName}' with querytype={queryType} ({MapQueryType(queryType)}).",
                    $"Use manage_ui(resource='view', action='list', entity_name='{entityName}') to inspect available views.",
                    null);
            }

            if (matches.Count == 1)
            {
                var match = matches[0];
                return (GetViewId(match), match, null, null, null);
            }

            // Never assume uniqueness by querytype (e.g., account has multiple Active Associated views).
            var candidates = matches.Select(ToViewListEntry).ToList();
            var summaryList = string.Join(", ", candidates.Select(c => $"'{c.ViewName}' ({c.ViewId})"));
            return (Guid.Empty, null,
                $"Ambiguous lookup for action='{actionName}': found {candidates.Count} {MapQueryType(queryType)} views (querytype={queryType}) on '{entityName}': {summaryList}. Pass the exact view GUID in id.",
                "Select one of the returned views and re-call with id='<view GUID>'.",
                new UpsertViewResult
                {
                    Action = actionName,
                    Entity = entityName,
                    QueryType = queryType,
                    QueryTypeName = MapQueryType(queryType),
                    TotalCount = candidates.Count,
                    Views = candidates,
                    Status = "ambiguous"
                });
        }

        internal static bool TryParseQueryType(string raw, out int? queryType, out string error)
        {
            queryType = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
                return true;

            var trimmed = raw.Trim();
            if (int.TryParse(trimmed, out var numeric))
            {
                if (numeric is 0 or 1 or 2 or 4 or 64 or 131072)
                {
                    queryType = numeric;
                    return true;
                }
                error = $"Unsupported query_type '{trimmed}'.";
                return false;
            }

            queryType = trimmed.ToLowerInvariant().Replace("-", "_").Replace(" ", "_") switch
            {
                "public" => 0,
                "advancedfind" or "advanced_find" => 1,
                "associated" => 2,
                "quickfind" or "quick_find" => 4,
                "lookup" => 64,
                _ => null
            };

            if (queryType.HasValue)
                return true;

            error = $"Invalid query_type '{trimmed}'.";
            return false;
        }

        private static List<Entity> PreferExactViewNameMatches(IEnumerable<Entity> views, string nameFilter)
        {
            var matches = views.ToList();
            if (matches.Count <= 1)
                return matches;

            var exactMatches = matches
                .Where(v => string.Equals(v.GetAttributeValue<string>("name")?.Trim(), nameFilter.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            return exactMatches.Count > 0 ? exactMatches : matches;
        }

        private static Guid GetViewId(Entity view)
        {
            var id = string.Equals(view.LogicalName, "userquery", StringComparison.OrdinalIgnoreCase)
                ? view.GetAttributeValue<Guid>("userqueryid")
                : view.GetAttributeValue<Guid>("savedqueryid");
            return id != Guid.Empty ? id : view.Id;
        }

        private static string GetViewSource(Entity view) =>
            string.Equals(view.LogicalName, "userquery", StringComparison.OrdinalIgnoreCase) ? "personal" : "system";


        private DataCollection<Entity> FindViewsByNameContains(string entityName, string nameFilter)
        {
            var columns = new ColumnSet("savedqueryid", "name", "querytype", "isdefault", "statecode", "ismanaged", "modifiedon");
            var query = new QueryExpression("savedquery")
            {
                ColumnSet = columns
            };
            query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entityName);
            query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{nameFilter}%");
            query.AddOrder("name", OrderType.Ascending);
            return DraftReader.Read(_orgService, query).Entities;
        }

        private DataCollection<Entity> FindPersonalViewsByNameContains(string entityName, string nameFilter)
        {
            var columns = new ColumnSet("userqueryid", "name", "querytype", "statecode", "modifiedon");
            var query = new QueryExpression("userquery")
            {
                ColumnSet = columns
            };
            query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entityName);
            query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{nameFilter}%");
            query.AddOrder("name", OrderType.Ascending);
            return _orgService.RetrieveMultiple(query).Entities;
        }

        private DataCollection<Entity> GetSystemViews(string entityName)
        {
            var columns = new ColumnSet(
                "savedqueryid", "name", "querytype", "isdefault",
                "statecode", "ismanaged", "description", "modifiedon");

            var query = new QueryExpression("savedquery") { ColumnSet = columns };
            query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entityName);
            query.AddOrder("querytype", OrderType.Ascending);
            query.AddOrder("name", OrderType.Ascending);
            return DraftReader.Read(_orgService, query).Entities;
        }

        private DataCollection<Entity> GetPersonalViews(string entityName)
        {
            var columns = new ColumnSet(
                "userqueryid", "name", "querytype", "statecode", "description", "modifiedon");

            var query = new QueryExpression("userquery") { ColumnSet = columns };
            query.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, entityName);
            query.AddOrder("querytype", OrderType.Ascending);
            query.AddOrder("name", OrderType.Ascending);
            return _orgService.RetrieveMultiple(query).Entities;
        }

        private Entity TryGetSystemView(Guid viewId)
        {
            var query = new QueryExpression("savedquery") { ColumnSet = new ColumnSet(true) };
            query.Criteria.AddCondition("savedqueryid", ConditionOperator.Equal, viewId);
            var result = DraftReader.Read(_orgService, query);
            return result.Entities.Count > 0 ? result.Entities[0] : null;
        }

        private Entity TryGetPersonalView(Guid viewId, ColumnSet columns = null)
        {
            var query = new QueryExpression("userquery") { ColumnSet = columns ?? new ColumnSet(true) };
            query.Criteria.AddCondition("userqueryid", ConditionOperator.Equal, viewId);
            var result = _orgService.RetrieveMultiple(query);
            return result.Entities.Count > 0 ? result.Entities[0] : null;
        }


        private static string MapQueryType(int queryType) => queryType switch
        {
            0 => "Public",
            1 => "AdvancedFind",
            2 => "Associated",
            4 => "QuickFind",
            64 => "Lookup",
            131072 => "Custom",
            _ => $"Other({queryType})"
        };

        private static List<string> ExtractQuickFindColumns(string fetchXml)
        {
            if (string.IsNullOrWhiteSpace(fetchXml))
                return [];

            var fetchDoc = XDocument.Parse(fetchXml);
            var qfFilter = fetchDoc.Descendants("filter")
                .FirstOrDefault(f => f.Attribute("isquickfindfields")?.Value == "1");

            if (qfFilter == null)
                return [];

            return qfFilter.Elements("condition")
                .Select(c => c.Attribute("attribute")?.Value)
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }


        private struct ValidationResult
        {
            public List<string> Errors;
            public List<string> Warnings;
        }

        private static ValidationResult? RunValidation(string newLayoutXml, string newFetchXml,
            string effectiveFetchXml, int queryType, string currentFetchXml)
        {
            var allErrors = new List<string>();
            var allWarnings = new List<string>();

            var (layoutErrors, layoutWarnings) = ViewXmlHelper.ValidateLayoutXml(newLayoutXml);
            allErrors.AddRange(layoutErrors);
            allWarnings.AddRange(layoutWarnings);

            if (newFetchXml != null)
            {
                var (fetchErrors, fetchWarnings) = ViewXmlHelper.ValidateFetchXml(newFetchXml);
                allErrors.AddRange(fetchErrors);
                allWarnings.AddRange(fetchWarnings);
            }

            var (syncErrors, syncWarnings) = ViewXmlHelper.ValidateSyncWithWarnings(effectiveFetchXml, newLayoutXml, queryType);
            allErrors.AddRange(syncErrors);
            allWarnings.AddRange(syncWarnings);

            if (queryType == 4 && newFetchXml != null && currentFetchXml != null)
            {
                var qfErrors = ViewXmlHelper.ValidateQuickFindPreservation(currentFetchXml, newFetchXml);
                allErrors.AddRange(qfErrors);
                if (qfErrors.Count == 0 &&
                    ExtractQuickFindColumns(currentFetchXml).Count > 0 &&
                    ExtractQuickFindColumns(newFetchXml).Count == 0)
                {
                    allErrors.Add(
                        "QuickFind: The <filter isquickfindfields=\"1\"> block must retain at least one find-column <condition>.");
                }
            }

            if (allErrors.Count > 0)
                return new ValidationResult { Errors = allErrors, Warnings = allWarnings };

            return null;
        }

        private const string ValidationFailedHint = "Fix the validation errors and retry. Call read_instruction(name='docs://instructions_for_views', section='fetchxml_query, structure, layoutxml') for the FetchXML and layout rules.";
        private const string ServerValidationHint = "Fix the FetchXML and retry. Read schema://fetchxml for valid FetchXML structure.";

        private static string NameResolutionMessage(string actionName, string entityName, List<string> errors) =>
            $"manage_ui(resource='view') action='{actionName}' blocked on '{entityName}' — name resolution failed ({errors.Count} error(s)). First: {errors[0]}";

        private static UpsertViewResult BuildBlockedValidationDto(string action, string entityName, Guid viewId, string viewName,
            List<string> errors, List<string> warnings)
        {
            var allIssues = new List<string>(errors);
            if (warnings != null && warnings.Count > 0) allIssues.AddRange(warnings);

            return new UpsertViewResult
            {
                Action = action, Entity = entityName,
                ViewId = viewId != Guid.Empty ? viewId.ToString() : null, ViewName = viewName,
                Status = "blocked_validation", Validated = true,
                ValidationErrors = allIssues.Count > 0 ? allIssues : null,
                Published = false
            };
        }

        private string ValidateFetchXmlExpression(string fetchXml)
        {
            var param = System.Net.WebUtility.UrlEncode("'" + fetchXml + "'");
            using var resp = _webApi.ExecuteWebRequest(
                HttpMethod.Get, $"ValidateFetchXmlExpression(FetchXml=@p1)?@p1={param}",
                null, new Dictionary<string, List<string>>
                {
                    { "Accept", new List<string> { "application/json" } },
                    { "OData-MaxVersion", new List<string> { "4.0" } },
                    { "OData-Version", new List<string> { "4.0" } }
                });

            if (!resp.IsSuccessStatusCode)
                return $"Web API returned HTTP {(int)resp.StatusCode} {resp.StatusCode}";

            var body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(body))
                return null;

            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("ValidationResults", out var vr)
                || !vr.TryGetProperty("Messages", out var msgs)
                || msgs.GetArrayLength() == 0)
                return null;

            var parts = new List<string>();
            foreach (var m in msgs.EnumerateArray())
            {
                var txt = m.TryGetProperty("LocalizedMessageText", out var t) ? t.GetString() : null;
                var sev = m.TryGetProperty("Severity", out var s) ? s.ToString() : "?";
                if (!string.IsNullOrWhiteSpace(txt))
                    parts.Add($"[Severity={sev}] {txt}");
            }
            return parts.Count > 0 ? string.Join("; ", parts) : null;
        }

        private (string Xml, List<string> Errors) NormalizeFetchXmlNames(string fetchXml, string entityName)
        {
            var errors = new List<string>();
            if (string.IsNullOrWhiteSpace(fetchXml)) return (fetchXml, errors);

            XDocument doc;
            doc = XDocument.Parse(fetchXml);

            var mainEntity = ElementsByLocalName(doc.Root, "entity").FirstOrDefault();
            if (mainEntity == null) return (fetchXml, errors);

            var declaredEntityName = mainEntity.Attribute("name")?.Value;
            if (!string.IsNullOrWhiteSpace(declaredEntityName))
            {
                var resolvedEntityName = ResolveEntityInput(declaredEntityName, errors, "FetchXML root entity");
                if (errors.Count > 0)
                    return (fetchXml, errors);

                if (!string.Equals(resolvedEntityName, entityName, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"FetchXML root entity '{declaredEntityName}' resolves to '{resolvedEntityName}', but manage_ui(resource='view') entity_name resolves to '{entityName}'.");
                    return (fetchXml, errors);
                }
            }

            mainEntity.SetAttributeValue("name", entityName);
            var aliasEntityMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var attributeCache = new Dictionary<string, List<DisplayNameFirstCandidate<AttributeMetadata>>>(StringComparer.OrdinalIgnoreCase);

            NormalizeFetchEntity(mainEntity, entityName, aliasEntityMap, attributeCache, errors);

            return errors.Count > 0
                ? (fetchXml, errors)
                : (doc.Root.ToString(SaveOptions.DisableFormatting), errors);
        }

        private List<string> NormalizeCellUpdateNames(
            List<CellUpdateInstruction> instructions, string effectiveFetchXml, string entityName)
        {
            var errors = new List<string>();
            var aliasEntityMap = BuildFetchAliasEntityMap(effectiveFetchXml);
            var attributeCache = new Dictionary<string, List<DisplayNameFirstCandidate<AttributeMetadata>>>(StringComparer.OrdinalIgnoreCase);

            foreach (var instruction in instructions)
            {
                instruction.CellName = ResolveLayoutFieldReference(
                    instruction.CellName, entityName, aliasEntityMap, attributeCache, errors, "cell_updates_json cell_name");
            }

            return errors;
        }

        private void NormalizeFetchEntity(XElement entityElement, string entityName,
            Dictionary<string, string> aliasEntityMap,
            Dictionary<string, List<DisplayNameFirstCandidate<AttributeMetadata>>> attributeCache,
            List<string> errors)
        {
            foreach (var link in ElementsByLocalName(entityElement, "link-entity").ToList())
            {
                var rawLinkEntityName = link.Attribute("name")?.Value;
                if (string.IsNullOrWhiteSpace(rawLinkEntityName))
                {
                    errors.Add("FetchXML link-entity is missing required 'name' attribute.");
                    continue;
                }

                var linkEntityName = ResolveEntityInput(rawLinkEntityName, errors, "FetchXML link-entity name");
                link.SetAttributeValue("name", linkEntityName);

                var alias = link.Attribute("alias")?.Value;
                if (!string.IsNullOrWhiteSpace(alias))
                    aliasEntityMap[alias] = linkEntityName;

                NormalizeXmlAttribute(link, "from", linkEntityName, aliasEntityMap, attributeCache, errors, "FetchXML link-entity from");
                NormalizeXmlAttribute(link, "to", entityName, aliasEntityMap, attributeCache, errors, "FetchXML link-entity to");
                NormalizeFetchEntity(link, linkEntityName, aliasEntityMap, attributeCache, errors);
            }

            foreach (var attr in ElementsByLocalName(entityElement, "attribute"))
                NormalizeXmlAttribute(attr, "name", entityName, aliasEntityMap, attributeCache, errors, "FetchXML attribute");

            foreach (var order in ElementsByLocalName(entityElement, "order"))
                NormalizeXmlAttribute(order, "attribute", entityName, aliasEntityMap, attributeCache, errors, "FetchXML order");

            foreach (var condition in ConditionsOwnedBy(entityElement))
            {
                var targetEntityName = entityName;
                var alias = condition.Attribute("entityname")?.Value;
                if (!string.IsNullOrWhiteSpace(alias) && aliasEntityMap.TryGetValue(alias, out var aliasEntityName))
                    targetEntityName = aliasEntityName;

                NormalizeXmlAttribute(condition, "attribute", targetEntityName, aliasEntityMap, attributeCache, errors, "FetchXML condition");
            }
        }

        private void NormalizeXmlAttribute(XElement element, string attributeName, string entityName,
            Dictionary<string, string> aliasEntityMap,
            Dictionary<string, List<DisplayNameFirstCandidate<AttributeMetadata>>> attributeCache,
            List<string> errors,
            string context)
        {
            var value = element.Attribute(attributeName)?.Value;
            if (string.IsNullOrWhiteSpace(value)) return;

            if (TrySplitAliasedField(value, out var alias, out var aliasedFieldName))
            {
                if (!aliasEntityMap.TryGetValue(alias, out var aliasEntityName))
                {
                    errors.Add($"{context}: alias '{alias}' was not found in FetchXML.");
                    return;
                }

                var resolvedAliasedFieldName = ResolveAttributeInput(aliasEntityName, aliasedFieldName, attributeCache, errors, context);
                element.SetAttributeValue(attributeName, $"{alias}.{resolvedAliasedFieldName}");
                return;
            }

            element.SetAttributeValue(attributeName, ResolveAttributeInput(entityName, value, attributeCache, errors, context));
        }

        private string ResolveLayoutFieldReference(string cellName, string entityName,
            Dictionary<string, string> aliasEntityMap,
            Dictionary<string, List<DisplayNameFirstCandidate<AttributeMetadata>>> attributeCache,
            List<string> errors,
            string context)
        {
            if (string.IsNullOrWhiteSpace(cellName)) return cellName;
            var trimmed = cellName.Trim();

            if (TrySplitAliasedField(trimmed, out var alias, out var fieldName))
            {
                if (!aliasEntityMap.TryGetValue(alias, out var aliasEntityName))
                {
                    errors.Add($"{context}: alias '{alias}' was not found in FetchXML for '{trimmed}'.");
                    return trimmed;
                }

                var resolvedFieldName = ResolveAttributeInput(aliasEntityName, fieldName, attributeCache, errors, context);
                return $"{alias}.{resolvedFieldName}";
            }

            return ResolveAttributeInput(entityName, trimmed, attributeCache, errors, context);
        }

        private string ResolveEntityInput(string input, List<string> errors, string context)
        {
            var result = DisplayNameFirstResolver.ResolveEntity(_orgService, input, "manage_ui(resource='view')");
            if (result.IsSuccess) return result.Value.LogicalName;

            errors.Add($"{context}: {result.Error}");
            return input.Trim();
        }

        private string ResolveAttributeInput(string entityName, string input,
            Dictionary<string, List<DisplayNameFirstCandidate<AttributeMetadata>>> attributeCache,
            List<string> errors,
            string context)
        {
            var candidates = GetAttributeCandidates(entityName, attributeCache, errors, context);
            if (candidates == null || candidates.Count == 0)
                return input.Trim();

            var result = DisplayNameFirstResolver.Resolve(
                input,
                candidates,
                "[AmbiguousField]",
                "[NotFoundField]",
                null,
                "field name");

            if (result.IsSuccess) return result.Value.LogicalName;

            errors.Add($"{context} '{input}' on entity '{entityName}': {result.Error.Split("\r\n")[0]}");
            return input.Trim();
        }

        private List<DisplayNameFirstCandidate<AttributeMetadata>> GetAttributeCandidates(string entityName,
            Dictionary<string, List<DisplayNameFirstCandidate<AttributeMetadata>>> attributeCache,
            List<string> errors,
            string context)
        {
            if (attributeCache.TryGetValue(entityName, out var cached))
                return cached;

            var request = new RetrieveEntityRequest
            {
                LogicalName = entityName,
                EntityFilters = EntityFilters.Attributes,
                RetrieveAsIfPublished = true
            };
            var response = (RetrieveEntityResponse)_orgService.Execute(request);
            var candidates = response.EntityMetadata.Attributes.Select(a => new DisplayNameFirstCandidate<AttributeMetadata>
            {
                Value = a,
                DisplayName = a.DisplayName?.UserLocalizedLabel?.Label,
                LogicalName = a.LogicalName,
                SchemaName = a.SchemaName,
                Id = a.MetadataId,
                Kind = "attribute",
                CanonicalName = a.LogicalName
            }).ToList();

            attributeCache[entityName] = candidates;
            return candidates;
        }

        private static Dictionary<string, string> BuildFetchAliasEntityMap(string fetchXml)
        {
            var aliasEntityMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(fetchXml)) return aliasEntityMap;

            var doc = XDocument.Parse(fetchXml);
            foreach (var link in DescendantsByLocalName(doc.Root, "link-entity"))
            {
                var alias = link.Attribute("alias")?.Value;
                var entityName = link.Attribute("name")?.Value;
                if (!string.IsNullOrWhiteSpace(alias) && !string.IsNullOrWhiteSpace(entityName))
                    aliasEntityMap[alias] = entityName;
            }

            return aliasEntityMap;
        }

        private static bool TrySplitAliasedField(string value, out string alias, out string fieldName)
        {
            alias = null;
            fieldName = null;
            if (string.IsNullOrWhiteSpace(value)) return false;

            var dotIndex = value.IndexOf('.');
            if (dotIndex <= 0 || dotIndex >= value.Length - 1)
                return false;

            alias = value.Substring(0, dotIndex).Trim();
            fieldName = value.Substring(dotIndex + 1).Trim();
            return !string.IsNullOrWhiteSpace(alias) && !string.IsNullOrWhiteSpace(fieldName);
        }

        private static IEnumerable<XElement> ConditionsOwnedBy(XElement owner)
        {
            var ownerIsLink = IsLocalName(owner, "link-entity");
            return DescendantsByLocalName(owner, "condition").Where(condition =>
            {
                var nearestLink = condition.Ancestors().FirstOrDefault(a => IsLocalName(a, "link-entity"));
                return ownerIsLink ? nearestLink == owner : nearestLink == null;
            });
        }

        private static IEnumerable<XElement> ElementsByLocalName(XElement element, string localName) =>
            element?.Elements().Where(e => IsLocalName(e, localName)) ?? Enumerable.Empty<XElement>();

        private static IEnumerable<XElement> DescendantsByLocalName(XElement element, string localName) =>
            element?.Descendants().Where(e => IsLocalName(e, localName)) ?? Enumerable.Empty<XElement>();

        private static bool IsLocalName(XElement element, string localName) =>
            string.Equals(element?.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase);

        private List<string> ValidateFieldNames(string entityName, string fetchXml)
        {
            var errors = new List<string>();
            var mainEntity = XDocument.Parse(fetchXml).Root?.Element("entity");
            if (mainEntity == null)
                return errors;

            var fieldsByEntity = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
            {
                [entityName] = ExtractFieldNames(mainEntity)
            };
            var aliasEntityMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var mainAlias = mainEntity.Attribute("alias")?.Value;
            if (!string.IsNullOrWhiteSpace(mainAlias))
                aliasEntityMap[mainAlias] = entityName;

            foreach (var link in DescendantsByLocalName(mainEntity, "link-entity"))
            {
                var linkedEntityName = link.Attribute("name")?.Value;
                if (string.IsNullOrEmpty(linkedEntityName))
                    continue;

                var alias = link.Attribute("alias")?.Value;
                if (!string.IsNullOrWhiteSpace(alias))
                    aliasEntityMap[alias] = linkedEntityName;

                var linkFields = ExtractFieldNames(link);
                if (fieldsByEntity.TryGetValue(linkedEntityName, out var fields))
                    fields.UnionWith(linkFields);
                else
                    fieldsByEntity[linkedEntityName] = linkFields;
            }

            foreach (var condition in DescendantsByLocalName(mainEntity, "condition"))
            {
                var qualifier = condition.Attribute("entityname")?.Value;
                var field = condition.Attribute("attribute")?.Value;
                if (string.IsNullOrWhiteSpace(qualifier) || string.IsNullOrEmpty(field))
                    continue;

                var targetEntity = aliasEntityMap.GetValueOrDefault(qualifier, qualifier);
                if (fieldsByEntity.TryGetValue(targetEntity, out var fields))
                    fields.Add(field);
                else
                    errors.Add($"FetchXML condition entityname '{qualifier}' was not found in FetchXML.");
            }

            foreach (var (entity, fields) in fieldsByEntity)
            {
                if (fields.Count == 0)
                    continue;

                var request = new RetrieveEntityRequest { LogicalName = entity, EntityFilters = EntityFilters.Attributes, RetrieveAsIfPublished = true };
                var response = (RetrieveEntityResponse)_orgService.Execute(request);
                var attributeNames = response.EntityMetadata.Attributes.Select(a => a.LogicalName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var field in fields.Where(field => !attributeNames.Contains(field)))
                {
                    var error = $"'{field}' not found on '{entity}'";
                    var similar = attributeNames
                        .Where(k => k.Contains(field) || field.Contains(k) || LevenshteinClose(k, field))
                        .Take(5)
                        .ToList();
                    if (similar.Count > 0)
                        error += $" (Similar: {string.Join(", ", similar)})";
                    errors.Add(error);
                }
            }
            return errors;
        }

        private static HashSet<string> ExtractFieldNames(XElement entityElement)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var attr in entityElement.Elements("attribute"))
            {
                var name = attr.Attribute("name")?.Value;
                if (!string.IsNullOrEmpty(name))
                    names.Add(name);
            }
            foreach (var cond in ConditionsOwnedBy(entityElement))
            {
                var name = cond.Attribute("attribute")?.Value;
                if (!string.IsNullOrEmpty(name) && string.IsNullOrWhiteSpace(cond.Attribute("entityname")?.Value))
                    names.Add(name);
            }
            foreach (var order in entityElement.Elements("order"))
            {
                var name = order.Attribute("attribute")?.Value;
                if (!string.IsNullOrEmpty(name))
                    names.Add(name);
            }
            return names;
        }

        private static bool LevenshteinClose(string a, string b)
        {
            if (Math.Abs(a.Length - b.Length) > 3) return false;
            var dist = 0;
            var len = Math.Min(a.Length, b.Length);
            for (var i = 0; i < len; i++)
                if (char.ToLowerInvariant(a[i]) != char.ToLowerInvariant(b[i]))
                    dist++;
            dist += Math.Abs(a.Length - b.Length);
            return dist <= 2;
        }


        private static readonly HashSet<string> ProtectedCellAttributes = new(StringComparer.OrdinalIgnoreCase) { "name" };
        private static readonly HashSet<string> NoRemoveCellAttributes = new(StringComparer.OrdinalIgnoreCase) { "name", "width" };

        private const string WebResourcePrefix = "$webresource:";

        private string NormalizeAndValidateIconUpdates(List<CellUpdateInstruction> instructions)
        {
            foreach (var item in instructions)
            {
                if (item.SetAttributes == null) continue;

                string fnKey = null;
                foreach (var key in item.SetAttributes.Keys)
                    if (string.Equals(key, "imageproviderfunctionname", StringComparison.OrdinalIgnoreCase)) { fnKey = key; break; }
                if (fnKey != null)
                {
                    var fn = item.SetAttributes[fnKey];
                    if (string.IsNullOrWhiteSpace(fn) || fn.Any(char.IsWhiteSpace))
                        return $"imageproviderfunctionname '{fn}' on cell '{item.CellName}' is invalid — must be a non-empty JS function name without whitespace.";
                }

                string wrKey = null;
                foreach (var key in item.SetAttributes.Keys)
                    if (string.Equals(key, "imageproviderwebresource", StringComparison.OrdinalIgnoreCase)) { wrKey = key; break; }
                if (wrKey == null) continue;

                var wr = (item.SetAttributes[wrKey] ?? "").Trim();
                if (wr.Length == 0)
                    return $"imageproviderwebresource on cell '{item.CellName}' is empty — pass the JS web resource name, or use remove_attributes to detach the icon.";
                if (wr.StartsWith(WebResourcePrefix, StringComparison.OrdinalIgnoreCase))
                    wr = wr.Substring(WebResourcePrefix.Length).Trim();
                if (wr.Length == 0)
                    return $"imageproviderwebresource on cell '{item.CellName}' has the '{WebResourcePrefix}' prefix but no web resource name.";

                item.SetAttributes[wrKey] = WebResourcePrefix + wr;

                if (!WebResourceExists(wr))
                    return $"JS web resource '{wr}' not found — create it first with manage_assets(resource='webresource') action='create' (imageproviderwebresource must be a script file, not an image).";
            }
            return null;
        }

        private bool WebResourceExists(string name)
        {
            var query = new QueryExpression("webresource")
            {
                ColumnSet = new ColumnSet("webresourceid"),
                TopCount = 1
            };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, name);
            query.Criteria.AddCondition("webresourcetype", ConditionOperator.Equal, 3); // JS only — icon provider must be a script
            return DraftReader.Read(_orgService, query).Entities.Count > 0;
        }

        private static (List<CellUpdateInstruction> Instructions, string Error) ParseCellUpdates(string cellUpdatesJson)
        {
            List<CellUpdateInstruction> instructions;
            try
            {
                instructions = JsonSerializer.Deserialize<List<CellUpdateInstruction>>(cellUpdatesJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (JsonException ex)
            {
                return (null, $"cell_updates_json is not valid JSON: {ex.Message}");
            }

            if (instructions == null || instructions.Count == 0)
                return (null, "cell_updates_json is empty or not a JSON array.");

            var seenNames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < instructions.Count; i++)
            {
                var item = instructions[i];

                if (string.IsNullOrWhiteSpace(item.CellName))
                    return (null, $"cell_updates_json item at index {i} is missing required 'cell_name'.");

                var cellName = item.CellName.Trim();
                item.CellName = cellName;

                if (seenNames.TryGetValue(cellName, out var prevIndex))
                    return (null, $"cell_updates_json has duplicate cell_name '{cellName}' at indices {prevIndex} and {i}.");
                seenNames[cellName] = i;

                var hasSet = item.SetAttributes != null && item.SetAttributes.Count > 0;
                var hasRemove = item.RemoveAttributes != null && item.RemoveAttributes.Count > 0;
                if (!hasSet && !hasRemove)
                    return (null, $"cell_updates_json item '{cellName}' must have at least one of 'set_attributes' or 'remove_attributes'.");

                if (hasSet)
                {
                    foreach (var key in item.SetAttributes.Keys)
                    {
                        if (ProtectedCellAttributes.Contains(key))
                            return (null, $"cell_updates_json cannot set protected attribute '{key}' on cell '{cellName}'.");
                    }
                }

                if (hasRemove)
                {
                    foreach (var key in item.RemoveAttributes)
                    {
                        if (NoRemoveCellAttributes.Contains(key))
                            return (null, $"cell_updates_json cannot remove protected attribute '{key}' from cell '{cellName}'" +
                                (string.Equals(key, "width", StringComparison.OrdinalIgnoreCase) ? " (use set_attributes to resize)." : "."));
                    }
                }
            }

            return (instructions, null);
        }

        private string EnsureObjectTypeCode(string layoutXml, string entityName)
        {
            var doc = XDocument.Parse(layoutXml);
            var grid = doc.Root;
            if (grid?.Name.LocalName != "grid" || grid.Attribute("object") != null)
                return layoutXml;

            var request = new RetrieveEntityRequest
            {
                LogicalName = entityName,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            };
            var response = (RetrieveEntityResponse)_orgService.Execute(request);
            var otc = response.EntityMetadata.ObjectTypeCode;
            if (otc.HasValue)
            {
                grid.SetAttributeValue("object", otc.Value);
                return grid.ToString(SaveOptions.DisableFormatting);
            }
            return layoutXml;
        }

        private EntityMetadata RetrieveEntityMetadata(string entityName)
        {
            var request = new RetrieveEntityRequest
            {
                LogicalName = entityName,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = true
            };
            return ((RetrieveEntityResponse)_orgService.Execute(request)).EntityMetadata;
        }

        private static string EnsureLayoutBuildableFetchXml(string fetchXml, EntityMetadata meta)
        {
            var doc = XDocument.Parse(fetchXml);
            var mainEntity = doc.Root?.Element("entity");
            if (mainEntity == null)
                return fetchXml;

            var usedAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var link in mainEntity.Elements("link-entity"))
            {
                var alias = link.Attribute("alias")?.Value;
                if (!string.IsNullOrWhiteSpace(alias))
                {
                    usedAliases.Add(alias);
                    continue;
                }
                if (!link.Elements("attribute").Any())
                    continue;

                var linkName = link.Attribute("name")?.Value ?? "link";
                var candidate = linkName;
                var i = 1;
                while (!usedAliases.Add(candidate))
                    candidate = linkName + ++i;
                link.SetAttributeValue("alias", candidate);
            }

            var primaryId = meta?.PrimaryIdAttribute;
            var hasDisplayColumn =
                mainEntity.Elements("attribute").Any(a =>
                {
                    var n = a.Attribute("name")?.Value;
                    return !string.IsNullOrWhiteSpace(n) && !string.Equals(n, primaryId, StringComparison.OrdinalIgnoreCase);
                })
                || mainEntity.Elements("link-entity").Any(l => l.Elements("attribute").Any());

            if (!hasDisplayColumn && !string.IsNullOrWhiteSpace(meta?.PrimaryNameAttribute))
                mainEntity.AddFirst(new XElement("attribute", new XAttribute("name", meta.PrimaryNameAttribute)));

            return doc.Root.ToString(SaveOptions.DisableFormatting);
        }

        private (string Xml, int ColumnCount, string Error) BuildLayoutXmlFromFetch(string entityName, string fetchXml, EntityMetadata mainMeta)
        {
            var doc = XDocument.Parse(fetchXml);
            var mainEntity = doc.Root?.Element("entity");
            if (mainEntity == null)
                return (null, 0, "FetchXML has no <entity> element.");

            mainMeta ??= RetrieveEntityMetadata(entityName);
            var primaryId = mainMeta.PrimaryIdAttribute ?? entityName + "id";
            var primaryName = mainMeta.PrimaryNameAttribute ?? primaryId;
            var attrMap = mainMeta.Attributes?.ToDictionary(a => a.LogicalName, a => a, StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, AttributeMetadata>(StringComparer.OrdinalIgnoreCase);

            var cells = new List<XElement>();

            foreach (var attr in mainEntity.Elements("attribute"))
            {
                var name = attr.Attribute("name")?.Value;
                if (string.IsNullOrWhiteSpace(name) || string.Equals(name, primaryId, StringComparison.OrdinalIgnoreCase))
                    continue;
                attrMap.TryGetValue(name, out var am);
                cells.Add(BuildCell(name, GetColumnWidth(am, name, primaryName), disableSorting: false));
            }

            foreach (var link in mainEntity.Elements("link-entity"))
            {
                var linkAttrs = link.Elements("attribute").ToList();
                if (linkAttrs.Count == 0)
                    continue;

                var alias = link.Attribute("alias")?.Value;
                var linkName = link.Attribute("name")?.Value;
                if (string.IsNullOrWhiteSpace(alias) || string.IsNullOrWhiteSpace(linkName))
                    return (null, 0, $"link-entity '{linkName}' has attributes but no alias — cannot build LayoutXML cells.");

                var linkMeta = RetrieveEntityMetadata(linkName);
                var linkMap = linkMeta.Attributes?.ToDictionary(a => a.LogicalName, a => a, StringComparer.OrdinalIgnoreCase)
                    ?? new Dictionary<string, AttributeMetadata>(StringComparer.OrdinalIgnoreCase);
                foreach (var attr in linkAttrs)
                {
                    var name = attr.Attribute("name")?.Value;
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    linkMap.TryGetValue(name, out var am);
                    cells.Add(BuildCell($"{alias}.{name}", GetColumnWidth(am, name, null), disableSorting: true));
                }
            }

            if (cells.Count == 0)
                return (null, 0, "FetchXML has no displayable columns — cannot build LayoutXML.");

            var grid = new XElement("grid",
                new XAttribute("name", "resultset"),
                mainMeta.ObjectTypeCode.HasValue ? new XAttribute("object", mainMeta.ObjectTypeCode.Value) : null,
                new XAttribute("jump", primaryName),
                new XAttribute("select", "1"),
                new XAttribute("icon", "1"),
                new XAttribute("preview", "1"),
                new XElement("row",
                    new XAttribute("name", "result"),
                    new XAttribute("id", primaryId),
                    cells));

            return (grid.ToString(SaveOptions.DisableFormatting), cells.Count, null);
        }

        private static XElement BuildCell(string name, int width, bool disableSorting)
        {
            var cell = new XElement("cell",
                new XAttribute("name", name),
                new XAttribute("width", width));
            if (disableSorting)
                cell.SetAttributeValue("disableSorting", "1");
            return cell;
        }

        private static int GetColumnWidth(AttributeMetadata attr, string logicalName, string primaryName)
        {
            if (primaryName != null && string.Equals(logicalName, primaryName, StringComparison.OrdinalIgnoreCase))
                return 300;
            if (attr is StringAttributeMetadata sm)
            {
                if (sm.Format == StringFormat.Phone)
                    return 100;
                if (sm.Format == StringFormat.Email || sm.Format == StringFormat.Url)
                    return 200;
                return 150;
            }
            return attr?.AttributeType switch
            {
                AttributeTypeCode.Boolean => 75,
                AttributeTypeCode.Integer or AttributeTypeCode.BigInt => 125,
                AttributeTypeCode.Decimal or AttributeTypeCode.Double or AttributeTypeCode.Money => 125,
                AttributeTypeCode.DateTime => 150,
                AttributeTypeCode.Lookup or AttributeTypeCode.Customer or AttributeTypeCode.Owner => 150,
                AttributeTypeCode.Picklist or AttributeTypeCode.State or AttributeTypeCode.Status => 125,
                AttributeTypeCode.Memo => 250,
                AttributeTypeCode.Uniqueidentifier => 250,
                _ => 150
            };
        }

        private CallToolResult CheckViewCustomizable(Entity view, string entityName, string action)
        {
            if (view == null || !string.Equals(view.LogicalName, "savedquery", StringComparison.OrdinalIgnoreCase))
                return null;

            var isCustomizable = view.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value
                ?? view.GetAttributeValue<bool?>("iscustomizable");
            if (isCustomizable == false)
            {
                var viewName = view.GetAttributeValue<string>("name") ?? view.Id.ToString();
                var isManaged = view.GetAttributeValue<bool?>("ismanaged") == true;
                var managedLabel = isManaged ? "managed system view" : "system view";
                return Error(
                    $"Cannot {action} {managedLabel} '{viewName}' ({view.Id}) on '{entityName}' because iscustomizable is false.",
                    "This view is non-customizable (Dataverse ignores writes to it). Create a new custom view or copy it with manage_ui(resource='view', action='copy') instead.");
            }
            return null;
        }

        private Entity RetrieveView(Guid viewId)
        {
            var sqQuery = new QueryExpression("savedquery")
            {
                ColumnSet = new ColumnSet("fetchxml", "layoutxml", "name", "returnedtypecode", "querytype", "iscustomizable", "ismanaged")
            };
            sqQuery.Criteria.AddCondition("savedqueryid", ConditionOperator.Equal, viewId);
            var sqResult = DraftReader.Read(_orgService, sqQuery);
            if (sqResult.Entities.Count > 0) return sqResult.Entities[0];

            var uqQuery = new QueryExpression("userquery")
            {
                ColumnSet = new ColumnSet("fetchxml", "layoutxml", "name", "returnedtypecode", "querytype")
            };
            uqQuery.Criteria.AddCondition("userqueryid", ConditionOperator.Equal, viewId);
            var uqResult = _orgService.RetrieveMultiple(uqQuery);
            return uqResult.Entities.Count > 0 ? uqResult.Entities[0] : null;
        }
    }
}
