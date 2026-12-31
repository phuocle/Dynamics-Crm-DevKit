using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public class ExecuteWebApiTool : McpToolBase
    {
        internal const string BodyDescription = "JSON object for POST/PUT/PATCH, or {\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.<virtual_table>\",...}} for virtual table events.";

        private readonly IWebApiExecutor _webApi;
        private readonly IMcpConnectionInfo _connectionInfo;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal IOrganizationService OrgService { private get; init; }
        internal Func<ElicitRequestParams, System.Threading.CancellationToken, System.Threading.Tasks.Task<ElicitResult>> AskUser { get; set; }
        internal string EnvironmentLabel { get; init; }
        internal string WorkspaceFolder { get; init; }
        internal const int OffloadCharThreshold = 16 * 1024;
        internal const int OffloadPreviewChars = 2048;

        public ExecuteWebApiTool(IWebApiExecutor webApi, McpDryRunOptions options, McpExecutionContext context, IMcpConnectionInfo connectionInfo) : this(webApi, options, context, connectionInfo, null) { }

        public ExecuteWebApiTool(IWebApiExecutor webApi, McpDryRunOptions options, McpExecutionContext context, IMcpConnectionInfo connectionInfo, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _webApi = webApi;
            _connectionInfo = connectionInfo;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ExecuteWebApiTool(DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        }

        [McpServerTool(Name = "execute_webapi", Title = "Execute a raw Web API request",
            Destructive = true, ReadOnly = false, Idempotent = false,
            UseStructuredContent = true, OutputSchemaType = typeof(WebApiResult)),
        Description(
            "Dataverse Web API fallback. GET includes $metadata. Relative URLs. Confirm destructive PUT/PATCH/DELETE.\n" +
            "Writes only to verified row CRUD endpoints or POST <entitySet>/Microsoft.Dynamics.CRM.OnExternalCreated|OnExternalUpdated|OnExternalDeleted. No $batch, imports or other raw actions.\n" +
            "Metadata/system routes redirect to dedicated tools. WhoAmI: get_context. asyncoperations: inspect_diagnostics. workflows: inspect_automation. SQL: query_data(mode='sql'), never ?sql=.")]
#nullable enable
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            string? method = "GET",
            [Description("Relative path, e.g. accounts, contacts(guid), $metadata. SDK supplies base URL.")] string? url = null,
            [Description(BodyDescription)] JsonNode? body = null,
            [Description("JSON object/string")] JsonNode? headers = null,
            [Description("In text output")] bool? include_headers = null,
            [Description("Default 200, 20,000 chars max. Use 50 for $metadata.")] int? max_response_lines = null,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string? env = null,
            McpServer? server = null,
            System.Threading.CancellationToken cancellationToken = default)
#nullable restore
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ExecuteWebApiTool(conn.WebApi, conn.Options, conn.Context, conn.ConnectionInfo)
                {
                    OrgService = conn.OrgService,
                    AskUser = InteractiveConfirmation.FormHandler(server),
                    EnvironmentLabel = conn.EnvFolderName
                };
                return worker.execute_webapi_async(
                    method ?? "GET", url ?? "", CoerceJsonNodeToString(body), CoerceJsonNodeToString(headers), include_headers ?? false, max_response_lines ?? 200, cancellationToken);
            }, cancellationToken);
        }

#nullable enable
        internal static string CoerceJsonNodeToString(JsonNode? node)
        {
            if (node == null) return "";
            if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s ?? "";
            return node.ToJsonString();
        }
#nullable restore

        public CallToolResult execute_webapi(
            [Description("GET, POST, PUT, PATCH, or DELETE. Default GET.")] string method = "GET",
            [Description("Relative path, e.g. 'accounts', 'contacts(guid)', '$metadata'. SDK adds base URL. Required.")] string url = "",
            [Description("JSON body for POST/PUT/PATCH. Default empty (no body).")] string body = "",
            [Description("Extra headers as JSON object, e.g. '{\"Prefer\":\"return=representation\"}'. Default empty.")] string headers = "",
            [Description("Include response headers in text output. Default false.")] bool include_headers = false,
            [Description("Truncate response body. Use 50 for large outputs ($metadata). Default 200.")] int max_response_lines = 200) =>
            execute_webapi_async(method, url, body, headers, include_headers, max_response_lines, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();

        internal async System.Threading.Tasks.Task<CallToolResult> execute_webapi_async(
            string method, string url, string body, string headers, bool include_headers, int max_response_lines,
            System.Threading.CancellationToken cancellationToken)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(method))
                    return Error(
                        "method is required.",
                        "Valid values: GET, POST, PUT, PATCH, DELETE.");

                if (string.IsNullOrWhiteSpace(url))
                    return Error(
                        "url is required.",
                        "Provide a relative URL path, e.g. 'accounts', 'contacts?$select=name', '$metadata'.");

                var httpMethod = ParseHttpMethod(method.Trim().ToUpperInvariant());
                if (httpMethod == null)
                    return Error($"Invalid HTTP method '{method}'.", "Use GET, POST, PUT, PATCH, or DELETE.");

                if (max_response_lines <= 0)
                    max_response_lines = 200;

                var trimmedUrl = url.Trim();
                if (IsAbsoluteUrl(trimmedUrl))
                    return Error(
                        "url must be a relative Dataverse Web API path; absolute URLs are not allowed.",
                        "Provide a relative path, e.g. 'accounts?$top=1' or '$metadata' — the SDK adds the organization base URL.");

                var blocked = GetBlocked(httpMethod, trimmedUrl);
                if (blocked != null)
                    return Error(blocked.Value.Message, blocked.Value.Hint);

                var customHeaders = ParseHeaders(headers, out var headersError);
                if (headersError != null)
                    return Error(headersError, "Pass a JSON object, e.g. {\"Prefer\":\"return=representation\"}.");

                if (customHeaders?.Keys.Any(header => RequestOverrideHeaders.Contains(header.Trim(), StringComparer.OrdinalIgnoreCase)) == true)
                    return Error("HTTP method or URL override headers are not allowed via execute_webapi.");

                var decodedPath = DecodePath(trimmedUrl);
                var fileBlocked = GetFileColumnBlocked(httpMethod, decodedPath, customHeaders);
                if (fileBlocked != null)
                    return Error(fileBlocked.Value.Message, fileBlocked.Value.Hint);

                var requestBody = string.IsNullOrWhiteSpace(body) ? null : body.Trim();
                if (httpMethod != HttpMethod.Get && !IsRowMutation(httpMethod, decodedPath))
                {
                    var virtualEventCheck = ValidateVirtualTableExternalEventWrite(httpMethod, decodedPath, requestBody);
                    if (virtualEventCheck.IsMatch)
                    {
                        if (virtualEventCheck.Error != null)
                            return Error(virtualEventCheck.Error.Value.Message, virtualEventCheck.Error.Value.Hint);
                        if (virtualEventCheck.NormalizedBody != null)
                            requestBody = virtualEventCheck.NormalizedBody;
                    }
                    else
                    {
                        return Error("Only verified Dataverse row CRUD endpoints are allowed for Web API writes.",
                            "Use manage_data(resource='record') for row changes or a dedicated MCP tool for supported metadata changes.");
                    }
                }
                if (_options.DryRun && httpMethod != HttpMethod.Get)
                {
                    var preview = new WebApiResult
                    {
                        Method = httpMethod.Method,
                        Url = trimmedUrl,
                        StatusCode = 0,
                        StatusText = "Not executed",
                        IsSuccess = false
                    };
                    return DryRun(
                        $"Would execute {httpMethod.Method} {trimmedUrl}" +
                        (!string.IsNullOrWhiteSpace(requestBody) ? $" with body ({requestBody.Length} chars)" : "") + ".",
                        preview);
                }

                if (httpMethod == HttpMethod.Delete)
                {
                    var envHost = _connectionInfo?.ConnectedOrgUri is { IsAbsoluteUri: true } orgUri ? orgUri.Host : null;
                    var envName = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
                    var confirm = await InteractiveConfirmation.RequestAsync(
                        AskUser,
                        $"Send HTTP DELETE to \"{trimmedUrl}\" in {envName}?\nThis action cannot be undone.",
                        "confirmWebApiDelete",
                        "Yes, send DELETE",
                        cancellationToken,
                        _context.ElicitationPolicy).ConfigureAwait(false);
                    if (confirm.Decision != ConfirmationDecision.Accepted)
                        return InteractiveConfirmation.BuildBlockedResult(
                            confirm,
                            $"HTTP DELETE '{trimmedUrl}'",
                            new WebApiResult { Method = "DELETE", Url = trimmedUrl, StatusCode = 0, StatusText = "Not confirmed", IsSuccess = false });
                }

                HttpResponseMessage response;
                if (httpMethod != HttpMethod.Get)
                {
                    response = DataverseWebApiMutationExecutor.Execute(
                        _context,
                        _webApi,
                        httpMethod,
                        trimmedUrl,
                        requestBody,
                        customHeaders);
                }
                else
                {
                    var isMetadata = string.Equals(decodedPath, "$metadata", StringComparison.OrdinalIgnoreCase);
                    var getHeaders = customHeaders ?? new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                    if (isMetadata)
                    {
                        if (_connectionInfo.ConnectedOrgUri == null)
                            return Error("ServiceClient is not connected to a Dataverse organization. Call get_context(action='whoami') first to verify the connection.");
                        if (!getHeaders.Keys.Any(k => string.Equals(k, "Accept", StringComparison.OrdinalIgnoreCase)))
                            getHeaders["Accept"] = new List<string> { "application/xml" };
                        response = GetMetadataRaw(trimmedUrl, getHeaders);
                    }
                    else
                    {
                        response = _webApi.ExecuteWebRequest(httpMethod, trimmedUrl, requestBody, getHeaders, "application/json");
                    }
                }
                var statusCode = (int)response.StatusCode;
                var reasonPhrase = response.ReasonPhrase ?? response.StatusCode.ToString();
                var responseBody = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

                var sb = new StringBuilder(1024);
                sb.AppendLine($"{httpMethod.Method} {url.Trim()}");
                sb.AppendLine($"Status: {statusCode} {reasonPhrase}");

                if (include_headers)
                {
                    sb.AppendLine();
                    sb.AppendLine("[Response Headers]");
                    foreach (var header in response.Headers)
                    {
                        sb.AppendLine($"{header.Key}: {string.Join(", ", header.Value)}");
                    }
                    if (response.Content.Headers.Any())
                    {
                        foreach (var header in response.Content.Headers)
                        {
                            sb.AppendLine($"{header.Key}: {string.Join(", ", header.Value)}");
                        }
                    }
                }

                string structuredBody = null;
                string offloadPath = null;
                bool? truncated = null;
                if (!string.IsNullOrWhiteSpace(responseBody))
                {
                    const int MaxResponseChars = 20000;
                    if (responseBody.Length > OffloadCharThreshold && !_options.DryRun)
                    {
                        var (contentToWrite, ext) = FormatWebApiOffloadContent(responseBody);
                        var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(WorkspaceFolder, EnvironmentLabel, "webapi");
                        offloadPath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, Guid.NewGuid(), $"{httpMethod.Method.ToLowerInvariant()}.{ext}", contentToWrite);
                        structuredBody = responseBody.Substring(0, Math.Min(OffloadPreviewChars, responseBody.Length));
                        truncated = true;
                        sb.Append($" ({responseBody.Length:N0} chars; full response written to file, showing first {structuredBody.Length:N0} chars inline)");
                    }
                    else
                    {
                        var lines = responseBody.Split('\n');
                        string note = null;
                        if (lines.Length > max_response_lines)
                        {
                            structuredBody = string.Join("\n", lines.Take(max_response_lines));
                            note = $"(truncated, showing first {max_response_lines} lines of {lines.Length} total)";
                            truncated = true;
                        }
                        if (structuredBody == null)
                            structuredBody = responseBody;
                        if (structuredBody.Length > MaxResponseChars)
                        {
                            structuredBody = structuredBody.Substring(0, MaxResponseChars);
                            note = $"(truncated, showing first {MaxResponseChars} chars of {responseBody.Length} total)";
                            truncated = true;
                        }
                        sb.Append($" ({structuredBody.Length:N0} chars)");
                        if (note != null) sb.Append($" {note}");
                    }
                }

                var structured = new WebApiResult
                {
                    Method = httpMethod.Method,
                    Url = url.Trim(),
                    StatusCode = statusCode,
                    StatusText = reasonPhrase,
                    IsSuccess = response.IsSuccessStatusCode,
                    ResponseBody = structuredBody,
                    FilePath = offloadPath,
                    Truncated = truncated
                };

                return offloadPath != null
                    ? Success(sb.ToString(), structured, hint: McpFileOffloadHint.InspectFile(offloadPath))
                    : Success(sb.ToString(), structured);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private static (string Content, string Extension) FormatWebApiOffloadContent(string responseBody)
        {
            var trimmed = responseBody.TrimStart();
            if (trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                try
                {
                    using var doc = JsonDocument.Parse(responseBody);
                    return (JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true }), "json");
                }
                catch (JsonException)
                {
                }
            }
            if (trimmed.StartsWith("<", StringComparison.Ordinal))
                return (responseBody, "xml");
            return (responseBody, "txt");
        }

        private static readonly (string UrlPattern, string RedirectTool, string Reason)[] BlockedEndpoints =
        [
            ("usersettingscollection(", "manage_admin(resource='user_setting')",
                "Personal options require user resolution, validation, permission checks and a backup."),
            ("organizations(", "manage_admin(resource='env_setting'), manage_admin(resource='audit'), or manage_admin(resource='search_index')",
                "Organization settings control org-wide auditing and Dataverse Search. Disabling audit or search requires interactive Elicitation."),
            ("themes(", "manage_ui(resource='theme')",
                "Theme mutations and deletions require dedicated guardrails and interactive Elicitation."),
            ("savedqueryvisualizations(", "manage_ui(resource='chart')",
                "System charts require XML validation, backups, and solution management via manage_ui(resource='chart')."),
            ("fieldsecurityprofiles(", "manage_admin(resource='field_security')",
                "Field Security Profiles control column-level access. Use manage_admin(resource='field_security')."),
            ("fieldpermissions(", "manage_admin(resource='field_security')",
                "Field permissions must be managed via manage_admin(resource='field_security', action='set_permissions')."),
            ("recyclebinconfigs(", "manage_data(resource='deleted', action='turn')",
                "Recycle Bin configuration controls org-wide soft-delete retention. Use manage_data(resource='deleted', action='turn')."),
            ("appactions(", "manage_commanding(resource='command')",
                "Modern command bar actions must be managed via manage_commanding(resource='command')."),
            ("appactionrules(", "manage_commanding(resource='command')",
                "Command bar visibility/enable rules are managed with their parent appaction via manage_commanding(resource='command')."),
            ("mobileofflineprofiles(", "manage_ui(resource='offline_profile')",
                "Mobile Offline Profiles must be managed via manage_ui(resource='offline_profile')."),
            ("mobileofflineprofileitems(", "manage_ui(resource='offline_profile')",
                "Mobile Offline Profile table items must be managed via manage_ui(resource='offline_profile') (with Elicitation for remove_entity)."),
            ("msdyn_componentlayers", "manage_admin(resource='solution', action='remove_active_layer')", "Solution layer writes require interactive user confirmation."),
            ("systemforms(", "manage_ui(resource='form') or manage_ui(resource='form', operations)",
                "FormXML defines the UI layout for ALL users. A malformed FormXML breaks the entire entity form with no undo."),
            ("savedqueries(", "manage_ui(resource='view')",
                "SavedQuery defines view columns and query for ALL users. A FetchXML/LayoutXML mismatch hides all data or crashes the grid."),
            ("userqueries(", "manage_ui(resource='view')",
                "UserQuery defines personal views. A malformed FetchXML/LayoutXML breaks the view with no undo."),
            ("sitemaps(", "manage_ui(resource='app')",
                "SiteMap defines app navigation for ALL users. A malformed SiteMap breaks navigation for the entire app. SiteMap is managed together with its model-driven app. Do not use execute_webapi for app or sitemap creation/update. Use manage_ui(resource='app')."),

            ("environmentvariabledefinitions(", "manage_admin(resource='env_var')",
                "Environment variable definitions have linked value records. The manage_admin(resource='env_var') tool handles definition+value atomically with solution awareness."),
            ("environmentvariablevalues(", "manage_admin(resource='env_var')",
                "Environment variable values are linked to definitions. The manage_admin(resource='env_var') tool handles create/update/clear correctly with definition lookup."),

            ("entitydefinitions", "manage_schema(resource='table') or manage_schema(resource='column')",
                "Entity metadata contains IRREVERSIBLE flags, including Change Tracking, Activities, Notes, BPF, Feedback, Connections, Queues, and Sending email. Use manage_schema(resource='table') or manage_schema(resource='column') for supported metadata changes."),
            ("relationshipdefinitions", "manage_schema(resource='relationship')",
                "Relationship metadata controls cascading behavior and referential integrity. Incorrect changes can cause data loss. Use manage_schema(resource='relationship') for safe relationship management."),
            ("managedpropertydefinitions", "manage_schema(resource='table')",
                "Managed properties control solution layering behavior. Incorrect changes affect solution export/import."),

            ("globaloptionsetdefinitions", "manage_schema(resource='choice')",
                "Global option sets are shared across multiple entities. Use manage_schema(resource='choice') to list, create, update, add/remove options safely."),
            ("optionsetdefinitions", "manage_schema(resource='choice') or manage_schema(resource='column')",
                "Option set definitions should be managed via manage_schema(resource='choice') (global) or manage_schema(resource='column') (local picklist)."),

            ("webresources(", "manage_assets(resource='webresource')",
                "Web resources require base64 content encoding and proper type codes. manage_assets(resource='webresource') handles encoding, validation, publish, and solution assignment."),
            ("webresourceset(", "manage_assets(resource='webresource')",
                "Web resource updates/deletes must go through manage_assets(resource='webresource') for prefix check, publish, and customizable gate. manage_assets(resource='webresource') handles encoding, validation, publish, and solution assignment."),

            ("roles(", "manage_admin(resource='role')",
                "Security roles control access for ALL users in a business unit. manage_admin(resource='role') provides safe CRUD, privilege copying, and user assignment."),

            ("solutions(", "manage_admin(resource='solution')",
                "Use manage_admin(resource='solution') for solution list, detail, create, update, export, import, clone, or unmanaged delete."),
            ("publishers(", "manage_admin(resource='publisher')",
                "Publishers control customization prefixes and solution ownership. Manage via manage_admin(resource='publisher') or Power Apps UI."),
            ("reports(", "manage_assets(resource='report')",
                "SSRS reports require RDL validation, backups, and solution management via manage_assets(resource='report')."),
            ("solutioncomponents(", null,
                "Adding/removing solution components incorrectly can break solution exports. Manage via Power Apps UI or PAC CLI."),

            ("pluginassemblies(", null,
                "Plugin assemblies contain server-side business logic. Register/update plugins via the DevKit server command or Plugin Registration Tool."),
            ("plugintypes(", null,
                "Plugin type registrations link assemblies to message processing. Manage via DevKit server command or Plugin Registration Tool."),
            ("sdkmessageprocessingsteps(", null,
                "SDK message processing steps control plugin execution pipeline. Incorrect step registration can break all CRUD operations. Manage via DevKit server command."),
            ("sdkmessageprocessingstepimages(", null,
                "SDK message processing step images belong to plugin step registrations. Manage via DevKit server command or Plugin Registration Tool."),
            ("serviceendpoints(", null,
                "Service endpoints configure Azure integration. Manage via Plugin Registration Tool or Power Apps UI."),
            ("pluginpackages(", null,
                "Plugin packages (dependent assemblies) must be managed together with their plugin assemblies. Use DevKit server command."),

            ("workflows(", null,
                "Workflows contain business process definitions. Modifying workflow XAML incorrectly breaks automation. Manage via Power Apps UI or Power Automate."),
            ("processes(", null,
                "Process definitions control business logic flows. Manage via Power Apps UI."),

            ("canvasapps(", null,
                "Canvas apps have complex internal structure. Manage via Power Apps Studio."),
            ("appmodules(", "manage_ui(resource='app')",
                "Model-driven app definitions control app structure and navigation. Do not use execute_webapi for model-driven app or sitemap creation/update. Use manage_ui(resource='app')."),
            ("appmodulecomponents(", "manage_ui(resource='app')",
                "App module components link model-driven apps to sitemaps, entities, forms, views, and commands. Do not use execute_webapi for app component creation/update. Use manage_ui(resource='app')."),

            ("connectionreferences(", "manage_admin(resource='connection_ref')",
                "Connection references link flows and apps to external services. Use manage_admin(resource='connection_ref') for list/detail/bind, or manage_data(resource='record', action='add_to_solution'|'remove_from_solution'|'list_solutions') for solution membership."),

            ("customapis(", "manage_logic(resource='custom_api')",
                "Custom APIs have linked request parameters, response properties, and publisher prefix/solution rules. Use manage_logic(resource='custom_api') for safe create, update, and delete."),
            ("customapirequestparameters(", "manage_logic(resource='custom_api')",
                "Custom API request parameters are managed together with their parent Custom API. Use manage_logic(resource='custom_api', action='create'|'update', request_parameters=...)."),
            ("customapiresponseproperties(", "manage_logic(resource='custom_api')",
                "Custom API response properties are managed together with their parent Custom API. Use manage_logic(resource='custom_api', action='create'|'update', response_properties=...).")
        ];

        private static readonly (string UrlPattern, string RedirectTool, string Message)[] RedirectedGetEndpoints =
        [
            ("whoami", "get_context(action='whoami')",
                "get_context(action='whoami') returns the current connection identity in one call: user, organization, environment URL, Dataverse version, security roles, and DevKit build info."),

            ("entitydefinitions", "inspect_metadata(resource='tables')",
                "inspect_metadata(resource='tables') provides filtered, tiered metadata (compact/standard/full) optimized for AI consumption."),

            ("attributedefinitions", "inspect_metadata(resource='tables')",
                "inspect_metadata(resource='tables', name='...') returns attributes with filtering, detail levels, and relationships."),

            ("relationshipdefinitions", "inspect_metadata(resource='tables') or manage_schema(resource='relationship')",
                "inspect_metadata(resource='tables', name='...') includes 1:N, N:1, N:N relationships; manage_schema(resource='relationship') creates/updates/deletes them safely."),

            ("globaloptionsetdefinitions", "manage_schema(resource='choice')",
                "manage_schema(resource='choice') lists and manages global option sets; manage_schema(resource='column') handles local picklists on an entity."),

            ("optionsetdefinitions", "manage_schema(resource='choice')",
                "manage_schema(resource='choice') lists and manages global option sets; manage_schema(resource='column') handles local picklists on an entity."),

            ("asyncoperations", "inspect_diagnostics(resource='system_jobs')",
                "inspect_diagnostics(resource='system_jobs') provides status/operation_type filters, time scope, correlation_id tracing, and detail mode with message + friendlyMessage."),

            ("workflows", "inspect_automation(resource='workflows')",
                "inspect_automation(resource='workflows') provides entity_name/mode/status filters, trigger_field discovery, and workflow execution metadata."),

            ("processes", "inspect_automation(resource='workflows')",
                "inspect_automation(resource='workflows') covers classic workflows (background + realtime) with filters and detail mode."),

            ("deletionstatecode", "manage_data(resource='deleted')",
                "Standard OData $filter on 'deletionstatecode' or 'statecode eq 1' is unreliable for non-activity entities " +
                "(returns empty for account/contact default statecode=0 even after soft-delete). " +
                "manage_data(resource='deleted', action='list') uses FetchXml datasource='bin' " +
                "and returns records with modifiedOn ≈ delete time."),

            ("appactions", "manage_commanding(resource='command')",
                "manage_commanding(resource='command') provides app-scoped list/detail with ribbon-style OOB+custom detection, visibility/enable rules, and flyout/split-button children.")
        ];

        private static readonly (string UrlPattern, string RedirectTool, string Reason)[] BlockedPostEndpoints =
        [
            ("removeactivecustomization", "manage_admin(resource='solution', action='remove_active_layer')", "Active layer removal requires interactive user confirmation."),
            ("bulkdelete", "manage_data(resource='bulk', action='delete_job')", "Bulk delete job requires interactive user confirmation."),
            ("deletemultiple", "manage_data(resource='bulk', action='delete')", "Bulk delete requires interactive user confirmation."),
            ("emptyrecyclebin", "manage_data(resource='deleted', action='empty')",
                "Emptying the Recycle Bin permanently purges all soft-deleted records and requires System Administrator role and 2FA interactive user confirmation."),
            ("deleterecordchangehistory", "manage_admin(resource='audit', action='delete_record_history')",
                "Deleting audit change history is irreversible and requires System Administrator role and 2FA interactive user confirmation."),
            ("deleteauditdata", "manage_admin(resource='audit', action='purge_logs')",
                "Deleting audit log partitions is irreversible and requires System Administrator role and 2FA interactive user confirmation via manage_admin(resource='audit', action='purge_logs')."),
            ("purgeretainedcontent", null,
                "Microsoft Dataverse documentation warns developers not to invoke PurgeRetainedContent manually; long-term retention purges are managed by the platform."),
            ("deleteoptionset", "manage_schema(resource='choice', action='delete')",
                "Deleting a global choice is irreversible and requires dependency checks, backup, and 2FA interactive user confirmation via manage_schema(resource='choice', action='delete')."),
            ("removemembersteam", "manage_admin(resource='team', action='remove_members')",
                "Removing team members requires interactive user confirmation via manage_admin(resource='team', action='remove_members')."),
            ("removeuserfromrecordteam", "manage_data(resource='record', action='remove_from_access_team')",
                "Removing a user from an Access Team requires interactive user confirmation via manage_data(resource='record', action='remove_from_access_team')."),
            ("removefromqueue", "manage_data(resource='record', action='remove_from_queue')",
                "Removing a queue item requires interactive user confirmation via manage_data(resource='record', action='remove_from_queue')."),
            ("importsolution", null, "Solution imports can change protected table metadata."),
            ("stagesolution", null, "Staging a solution can prepare changes to protected table metadata."),
            ("stageandupgrade", null, "Solution upgrades can change protected table metadata."),
            ("applysolutionupgrade", null, "Solution upgrades can change protected table metadata."),
            ("deleteandpromote", null, "Solution upgrades can change protected table metadata."),
            ("publishxml", "manage_admin(resource='publish')",
                "PublishXml requires correctly formatted ParameterXml. The manage_admin(resource='publish') tool handles entity-specific vs all publishing with proper XML generation."),
            ("publishallxml", "manage_admin(resource='publish')",
                "PublishAllXml publishes ALL customizations. The manage_admin(resource='publish') tool provides a simpler interface with proper status reporting."),

            ("createoptionset", "manage_schema(resource='choice')",
                "Creating option sets requires proper metadata structure. Use manage_schema(resource='choice') for global option sets or manage_schema(resource='column') for local picklists."),
            ("updateoptionset", "manage_schema(resource='choice')",
                "Updating option set metadata requires proper label handling. Use manage_schema(resource='choice') for safe updates."),
            ("insertoptionvalue", "manage_schema(resource='choice') or manage_schema(resource='column')",
                "Inserting option values requires correct value/label pairs. Use manage_schema(resource='choice') (global) or manage_schema(resource='column') (local) for safe option management."),
            ("updateoptionvalue", "manage_schema(resource='choice') or manage_schema(resource='column')",
                "Updating option value labels requires merge label handling. Use manage_schema(resource='choice') (global) or manage_schema(resource='column') (local)."),
            ("deleteoptionvalue", "manage_schema(resource='choice') or manage_schema(resource='column')",
                "Deleting option values is irreversible. Use manage_schema(resource='choice') (global) or manage_schema(resource='column') (local) for safe deletion."),
            ("insertstatusvalue", "manage_schema(resource='column')",
                "Inserting statuscode values requires linking to a statecode. Use manage_schema(resource='column') with logical_name='statuscode' and add_options JSON including a 'state' field for the linked statecode value."),
            ("updatestatusvalue", "manage_schema(resource='column')",
                "Updating statuscode value labels requires merge label handling. Use manage_schema(resource='column') with logical_name='statuscode' and update_options."),
            ("deletestatusvalue", "manage_schema(resource='column')",
                "Deleting statuscode values is irreversible. Use manage_schema(resource='column') with logical_name='statuscode' and delete_options."),

            ("webresources", "manage_assets(resource='webresource')",
                "Creating web resources requires base64 encoding and type codes. Use manage_assets(resource='webresource') for safe creation with solution assignment."),
            ("savedqueryvisualizations", "manage_ui(resource='chart')",
                "System charts require XML validation and solution management. Use manage_ui(resource='chart') for system chart creation, updates, and backups."),
            ("roles", "manage_admin(resource='role')",
                "Creating security roles requires proper business unit assignment. Use manage_admin(resource='role') for safe role management."),

            ("appmodules", "manage_ui(resource='app')",
                "Do not use execute_webapi for model-driven app or sitemap creation/update. Use manage_ui(resource='app')."),
            ("sitemaps", "manage_ui(resource='app')",
                "Do not use execute_webapi for model-driven app or sitemap creation/update. Use manage_ui(resource='app')."),
            ("appmodulecomponents", "manage_ui(resource='app')",
                "Do not use execute_webapi for appmodulecomponent creation/update. Use manage_ui(resource='app')."),

            ("appactions", "manage_commanding(resource='command')",
                "Use manage_commanding(resource='command') for modern appaction create/update/delete/hide/show/flyout/split-button operations. Delete supports app, table, and global scope and handles child commands, rules, and context table publishing."),
            ("appactionrules", "manage_commanding(resource='command')",
                "appactionrule (visibility/enable rules) are managed with their parent appaction via manage_commanding(resource='command') (include_rules=true to inspect)."),

            ("customapis", "manage_logic(resource='custom_api')",
                "Creating Custom APIs requires publisher prefix validation, solution assignment, and parameter definitions. Use manage_logic(resource='custom_api', action='create')."),
            ("customapirequestparameters", "manage_logic(resource='custom_api')",
                "Custom API request parameters must be created with their parent Custom API in the target solution. Use manage_logic(resource='custom_api', action='create'|'update', request_parameters=...)."),
            ("customapiresponseproperties", "manage_logic(resource='custom_api')",
                "Custom API response properties must be created with their parent Custom API in the target solution. Use manage_logic(resource='custom_api', action='create'|'update', response_properties=...)."),

            ("restore", "manage_data(resource='deleted')",
                "Web API 'Restore' action works (returns 200 with restored id) but requires complex body with @odata.id/@odata.type. " +
                "Use manage_data(resource='deleted', action='undo', entity_name='<entity>', record_id='<guid>') " +
                "which uses the SDK OrganizationRequest('Restore') late-bound with a simple Entity param " +
                "and returns full per-record status (success/failed with reason). " +
                "Also supports batch via record_ids[].")
        ];

        private static readonly string[] FileColumnSdkActions =
        [
            "Microsoft.Dynamics.CRM.InitializeFileBlocksUpload",
            "Microsoft.Dynamics.CRM.UploadBlock",
            "Microsoft.Dynamics.CRM.CommitFileBlocksUpload",
            "Microsoft.Dynamics.CRM.InitializeFileBlocksDownload",
            "Microsoft.Dynamics.CRM.DownloadBlock",
            "Microsoft.Dynamics.CRM.DeleteFile"
        ];

        private const string FileColumnBlockReason =
            "File/image column data requires the SDK block protocol " +
            "(InitializeFileBlocksUpload → UploadBlock 4MB → CommitFileBlocksUpload, or the download equivalent). " +
            "Raw PATCH/GET on these endpoints corrupts data or fails on chunk continuation.";

        private const string FileColumnBlockHint =
            "Use manage_data(resource='file') instead. Actions: 'info', 'upload', 'download', 'delete' " +
            "(auto-detects File vs Image columns, supports local path, http(s) URL and base64 sources).";

        private static (string Message, string Hint)? GetFileColumnBlocked(HttpMethod method, string url, Dictionary<string, List<string>> headers)
        {
            var path = url.Split('?')[0];

            if (path.EndsWith("/$value", StringComparison.OrdinalIgnoreCase))
                return ($"{method.Method} on a /$value binary endpoint is not allowed via execute_webapi. {FileColumnBlockReason}", FileColumnBlockHint);

            foreach (var action in FileColumnSdkActions)
            {
                if (path.IndexOf(action, StringComparison.OrdinalIgnoreCase) >= 0)
                    return ($"{method.Method} on the file/image block-protocol action '{action}' is not allowed via execute_webapi. {FileColumnBlockReason}", FileColumnBlockHint);
            }

            if (IsSingleColumnValueUrl(path))
            {
                if (method == HttpMethod.Patch || method == HttpMethod.Put)
                {
                    var isChunked = HasHeader(headers, "x-ms-chunk-size");
                    var isBinary = HeaderContains(headers, "Content-Type", "octet-stream");
                    if (isChunked || isBinary)
                        return ($"{method.Method} binary upload to a single-column endpoint is not allowed via execute_webapi. {FileColumnBlockReason}", FileColumnBlockHint);
                }
                else if (method == HttpMethod.Delete)
                {
                    return ($"DELETE on a single-column endpoint is not allowed via execute_webapi. {FileColumnBlockReason}", FileColumnBlockHint);
                }
            }

            return null;
        }

        private static bool HasSqlQueryOption(string urlLower) =>
            urlLower.Contains("?sql=") || urlLower.Contains("&sql=");

        private static bool IsSingleColumnValueUrl(string path)
        {
            var firstSlash = path.IndexOf('/');
            if (firstSlash <= 0 || firstSlash != path.LastIndexOf('/')) return false;
            var key = path.Substring(0, firstSlash);
            var column = path.Substring(firstSlash + 1);
            var open = key.IndexOf('(');
            if (open <= 0 || !key.EndsWith(")", StringComparison.Ordinal)) return false;
            if (column.Length == 0 || column.StartsWith("$", StringComparison.Ordinal) || column.Contains('(')) return false;
            foreach (var c in column)
                if (!char.IsLetterOrDigit(c) && c != '_') return false;
            return true;
        }

        private static bool HasHeader(Dictionary<string, List<string>> headers, string name) =>
            headers != null && headers.Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

        private static bool HeaderContains(Dictionary<string, List<string>> headers, string name, string valuePart) =>
            headers != null && headers.Any(kv =>
                string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase) &&
                kv.Value != null && kv.Value.Any(v => v != null && v.IndexOf(valuePart, StringComparison.OrdinalIgnoreCase) >= 0));

        private static readonly string[] RequestOverrideHeaders =
            ["X-HTTP-Method", "X-HTTP-Method-Override", "X-Method-Override", "X-Original-URL", "X-Rewrite-URL"];

        private static readonly Regex RowPathPattern = new(
            @"\A(?<entitySet>[a-zA-Z_][a-zA-Z0-9_]*)(?<key>\([^/()]+\))?\z", RegexOptions.CultureInvariant);

        private static readonly Regex VirtualTableExternalEventPathPattern = new(
            @"\A(?:(?<entitySet>[a-zA-Z_][a-zA-Z0-9_]*)(?:\([^/()]+\))?/)?(?:Microsoft\.Dynamics\.CRM\.)?(?<action>OnExternalCreated|OnExternalUpdated|OnExternalDeleted)\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex VirtualTableLogicalNamePattern = new(
            @"\A[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private bool IsRowMutation(HttpMethod method, string decodedPath)
        {
            var match = RowPathPattern.Match(decodedPath);
            if (!match.Success || match.Groups["key"].Success == (method == HttpMethod.Post) || OrgService == null)
                return false;

            var response = (RetrieveAllEntitiesResponse)OrgService.Execute(new RetrieveAllEntitiesRequest { EntityFilters = EntityFilters.Entity });
            var entity = response.EntityMetadata?.FirstOrDefault(table =>
                string.Equals(table.EntitySetName, match.Groups["entitySet"].Value, StringComparison.OrdinalIgnoreCase));
            return entity != null && ProtectedSystemTables.MatchLogicalName(entity.LogicalName) == null;
        }

        private (bool IsMatch, string NormalizedBody, (string Message, string Hint)? Error) ValidateVirtualTableExternalEventWrite(
            HttpMethod method, string decodedPath, string requestBody)
        {
            var match = VirtualTableExternalEventPathPattern.Match(decodedPath);
            if (!match.Success)
                return (false, null, null);

            var action = match.Groups["action"].Value;
            if (method != HttpMethod.Post)
                return (true, null, (
                    $"Virtual table external event action '{action}' requires HTTP POST.",
                    "Use method='POST' with a JSON object body containing a 'Target' entity payload."));

            if (OrgService == null)
                return (true, null, (
                    $"Cannot verify virtual table metadata for '{action}' without an organization service connection.",
                    "Verify the Dataverse connection with get_context(action='whoami') and retry."));

            var response = (RetrieveAllEntitiesResponse)OrgService.Execute(new RetrieveAllEntitiesRequest { EntityFilters = EntityFilters.Entity });
            var entities = response.EntityMetadata ?? [];
            var entitySet = match.Groups["entitySet"].Success ? match.Groups["entitySet"].Value : null;

            const string payloadHint =
                "Use POST <entitySet>/Microsoft.Dynamics.CRM.OnExternalCreated|OnExternalUpdated|OnExternalDeleted with body='{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.<virtual_table_logical_name>\",\"<primary_id>\":\"<guid>\"}}' (or 'odata_type' if your MCP client strips '@' keys).";
            const string tableHint =
                "Verify the virtual table with inspect_metadata(resource='tables') and ensure virtual events are enabled via manage_schema(resource='table', action='virtual_events').";

            if (!string.IsNullOrEmpty(entitySet))
            {
                var boundEntity = entities.FirstOrDefault(table =>
                    string.Equals(table.EntitySetName, entitySet, StringComparison.OrdinalIgnoreCase));
                if (!IsVerifiedVirtualTable(boundEntity))
                    return (true, null, (
                        $"Virtual table external event action '{action}' is only allowed for non-protected Virtual tables. Entity set '{entitySet}' is not a verified Virtual table.",
                        tableHint));

                if (!string.IsNullOrWhiteSpace(requestBody))
                {
                    if (!TryParseVirtualEventTargetType(requestBody, entities, requireTarget: false, boundLogicalName: boundEntity.LogicalName, out var bodyTargetLogicalName, out var normalizedBoundBody, out var parseError))
                        return (true, null, (parseError, payloadHint));

                    if (!string.IsNullOrEmpty(bodyTargetLogicalName) &&
                        !string.Equals(bodyTargetLogicalName, boundEntity.LogicalName, StringComparison.OrdinalIgnoreCase))
                        return (true, null, (
                            $"Target @odata.type '{bodyTargetLogicalName}' does not match bound virtual table '{boundEntity.LogicalName}'.",
                            payloadHint));

                    return (true, normalizedBoundBody, null);
                }

                return (true, null, null);
            }

            if (string.IsNullOrWhiteSpace(requestBody))
                return (true, null, (
                    $"Unbound virtual table external event action '{action}' requires a JSON object body with a 'Target' entity payload.",
                    payloadHint));

            if (!TryParseVirtualEventTargetType(requestBody, entities, requireTarget: true, boundLogicalName: null, out var targetLogicalName, out var normalizedBody, out var bodyError))
                return (true, null, (bodyError, payloadHint));

            var targetEntity = entities.FirstOrDefault(table =>
                string.Equals(table.LogicalName, targetLogicalName, StringComparison.OrdinalIgnoreCase));
            if (!IsVerifiedVirtualTable(targetEntity))
                return (true, null, (
                    $"Virtual table external event action '{action}' is only allowed for non-protected Virtual tables. Table '{targetLogicalName}' is not a verified Virtual table.",
                    tableHint));

            return (true, normalizedBody, null);
        }

        private static bool IsVerifiedVirtualTable(EntityMetadata entity) =>
            entity != null &&
            ProtectedSystemTables.MatchLogicalName(entity.LogicalName) == null &&
            entity.IsActivity != true &&
            string.Equals(GetTablesTool.ResolveTableType(entity), "Virtual", StringComparison.OrdinalIgnoreCase) &&
            entity.DataProviderId.GetValueOrDefault() != Guid.Empty;

        private static bool TryParseVirtualEventTargetType(
            string requestBody, EntityMetadata[] entities, bool requireTarget, string boundLogicalName,
            out string logicalName, out string normalizedBody, out string error)
        {
            logicalName = null;
            normalizedBody = requestBody;
            error = null;
            JsonNode rootNode;
            try
            {
                rootNode = JsonNode.Parse(requestBody);
            }
            catch (JsonException)
            {
                error = "Invalid JSON in body for virtual table external event action.";
                return false;
            }

            if (rootNode is not JsonObject rootObj)
            {
                error = "body for virtual table external event action must be a JSON object.";
                return false;
            }

            string targetKey = null;
            JsonNode targetNode = null;
            foreach (var kv in rootObj)
            {
                if (string.Equals(kv.Key, "Target", StringComparison.OrdinalIgnoreCase))
                {
                    targetKey = kv.Key;
                    targetNode = kv.Value;
                    break;
                }
            }

            if (targetKey == null)
            {
                if (requireTarget)
                {
                    error = "Unbound virtual table external event action requires a 'Target' JSON object in body.";
                    return false;
                }
                return true;
            }

            if (targetNode is not JsonObject targetObj)
            {
                error = "body.Target must be a JSON object.";
                return false;
            }

            string matchedTypeKey = null;
            string rawTypeValue = null;
            foreach (var kv in targetObj)
            {
                if (string.Equals(kv.Key, "@odata.type", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, "odata.type", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, "odata_type", StringComparison.OrdinalIgnoreCase))
                {
                    matchedTypeKey = kv.Key;
                    if (kv.Value is JsonValue val && val.TryGetValue<string>(out var s))
                        rawTypeValue = s;
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(rawTypeValue))
            {
                if (!requireTarget)
                {
                    if (!string.IsNullOrWhiteSpace(boundLogicalName))
                    {
                        rootObj[targetKey] = RebuildTargetWithODataTypeFirst(
                            targetObj, $"Microsoft.Dynamics.CRM.{boundLogicalName}", matchedTypeKey);
                        normalizedBody = rootObj.ToJsonString();
                    }
                    return true;
                }

                // Fallback for MCP clients that strip '@' keys from JSON objects:
                // infer the unique verified Virtual table from its PrimaryIdAttribute if present in Target.
                var inferred = entities
                    .Where(e => IsVerifiedVirtualTable(e) && !string.IsNullOrWhiteSpace(e.PrimaryIdAttribute))
                    .Where(e => targetObj.Any(kv => string.Equals(kv.Key, e.PrimaryIdAttribute, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (inferred.Count == 1)
                {
                    logicalName = inferred[0].LogicalName;
                    rootObj[targetKey] = RebuildTargetWithODataTypeFirst(
                        targetObj, $"Microsoft.Dynamics.CRM.{logicalName}", matchedTypeKey);
                    normalizedBody = rootObj.ToJsonString();
                    return true;
                }

                var receivedKeys = string.Join(", ", targetObj.Select(kv => kv.Key));
                error = $"body.Target must include '@odata.type' set to 'Microsoft.Dynamics.CRM.<virtual_table_logical_name>'." +
                    (receivedKeys.Length > 0 ? $" Received Target keys: [{receivedKeys}]." : "");
                return false;
            }

            var rawType = rawTypeValue.Trim();
            var normalizedTypeValue = rawType;
            if (rawType.StartsWith("#", StringComparison.Ordinal))
                rawType = rawType[1..];

            const string crmPrefix = "Microsoft.Dynamics.CRM.";
            if (!rawType.StartsWith(crmPrefix, StringComparison.OrdinalIgnoreCase) || rawType.Length <= crmPrefix.Length)
            {
                error = $"body.Target['{matchedTypeKey}'] value '{rawTypeValue}' must be 'Microsoft.Dynamics.CRM.<virtual_table_logical_name>'.";
                return false;
            }

            logicalName = rawType[crmPrefix.Length..].Trim();
            if (!VirtualTableLogicalNamePattern.IsMatch(logicalName))
            {
                error = $"body.Target['{matchedTypeKey}'] value '{rawTypeValue}' does not contain a valid table logical name.";
                return false;
            }

            // OData v4 CrmODataResourceDeserializer requires @odata.type to be the very first property
            // in Target before any structural attribute so it resolves the derived virtual table type
            // instead of crmbaseentity. Preserve verbatim @odata.type when already canonical.
            var finalODataType = string.Equals(matchedTypeKey, "@odata.type", StringComparison.Ordinal)
                ? normalizedTypeValue
                : $"Microsoft.Dynamics.CRM.{logicalName}";
            rootObj[targetKey] = RebuildTargetWithODataTypeFirst(targetObj, finalODataType, matchedTypeKey);
            normalizedBody = rootObj.ToJsonString();

            return true;
        }

        private static JsonObject RebuildTargetWithODataTypeFirst(JsonObject targetObj, string odataTypeValue, string matchedTypeKey)
        {
            var reordered = new JsonObject
            {
                ["@odata.type"] = odataTypeValue
            };
            foreach (var kv in targetObj.ToList())
            {
                if (string.Equals(kv.Key, "@odata.type", StringComparison.OrdinalIgnoreCase) ||
                    (matchedTypeKey != null && string.Equals(kv.Key, matchedTypeKey, StringComparison.Ordinal)))
                    continue;
                targetObj.Remove(kv.Key);
                reordered[kv.Key] = kv.Value;
            }
            return reordered;
        }

        private static string DecodePath(string url) => Uri.UnescapeDataString(url.Split('?', 2)[0]);

        private static (string Message, string Hint)? GetBlocked(HttpMethod method, string url)
        {
            var path = DecodePath(url);
            if (string.IsNullOrWhiteSpace(path) || IsAbsoluteUrl(path) || path.StartsWith('/') ||
                url.Contains('#') || path.IndexOfAny(['%', '#', '?', '\\']) >= 0 || path.Any(char.IsControl) ||
                path.Split('/').Any(segment => segment is "" or "." or ".."))
                return ("url must be an unambiguous relative Dataverse Web API path.",
                    "Pass a relative endpoint without path traversal, fragments, or nested URL encoding.");

            var pathLower = path.ToLowerInvariant();
            if (pathLower.Contains("$batch"))
                return ($"Direct {method.Method} on $batch is not allowed via execute_webapi. Batch requests can contain protected writes.",
                    "Use the dedicated MCP tool for each supported operation.");

            if (method == HttpMethod.Post)
            {
                foreach (var (pattern, tool, reason) in BlockedPostEndpoints)
                {
                    if (pathLower.Contains(pattern))
                        return ($"Direct POST to {pattern} is not allowed via execute_webapi. {reason}", BlockedHint(tool));
                }
            }

            if (method == HttpMethod.Get)
            {
                var urlLower = Uri.UnescapeDataString(url).ToLowerInvariant();
                if (HasSqlQueryOption(urlLower))
                    return ("The ?sql= query option is not supported in execute_webapi.",
                        "Use query_data(mode='sql') instead — pass the SQL via its query parameter (without URL-encoding). " +
                        "query_data(mode='sql') validates syntax, handles paging, and returns tabular results. " +
                        "See query_data(mode='sql') or read_instruction(name='docs://instructions_for_sql', section='conversion_cheat_sheet') for Dataverse SQL rules.");
                var pathSegments = pathLower
                    .Split('/', StringSplitOptions.RemoveEmptyEntries)
                    .Select(seg =>
                    {
                        var paren = seg.IndexOf('(');
                        return paren >= 0 ? seg[..paren] : seg;
                    })
                    .ToArray();
                foreach (var (pattern, tool, message) in RedirectedGetEndpoints)
                {
                    if (pattern == "__guid_url__") continue;
                    if (pattern == "deletionstatecode")
                    {
                        if (urlLower.Contains(pattern))
                            return (message, $"Use {tool} instead.");
                        continue;
                    }
                    if (pathSegments.Any(seg => string.Equals(seg, pattern, StringComparison.Ordinal)))
                        return (message, $"Use {tool} instead.");
                }
            }

            if (method == HttpMethod.Get)
                return null;

            foreach (var (pattern, tool, reason) in BlockedEndpoints)
            {
                if (pathLower.Contains(pattern) || pathLower == pattern.TrimEnd('('))
                    return ($"Direct {method.Method} on {pattern.TrimEnd('(')} is not allowed via execute_webapi. {reason}", BlockedHint(tool));
            }

            return null;
        }

        private static string BlockedHint(string tool) =>
            tool != null
                ? $"Use {tool} instead."
                : "Manage this via Power Apps UI, PAC CLI, or the DevKit CLI.";

        private static bool IsAbsoluteUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            return url.StartsWith("//", StringComparison.Ordinal) ||
                   Uri.TryCreate(url, UriKind.Absolute, out _);
        }

        private static HttpMethod ParseHttpMethod(string method)
        {
            return method switch
            {
                "GET" => HttpMethod.Get,
                "POST" => HttpMethod.Post,
                "PUT" => HttpMethod.Put,
                "PATCH" => HttpMethod.Patch,
                "DELETE" => HttpMethod.Delete,
                _ => null
            };
        }

        private HttpResponseMessage GetMetadataRaw(string relativeUrl, Dictionary<string, List<string>> headers)
        {
            var baseHost = _connectionInfo.ConnectedOrgUri.GetLeftPart(UriPartial.Authority);
            var token = _webApi.CurrentAccessToken;
            var fullUrl = $"{baseHost}/api/data/v9.2/{relativeUrl.TrimStart('/')}";
            using var http = new HttpClient();
            using var req = new HttpRequestMessage(HttpMethod.Get, fullUrl);
            if (!string.IsNullOrWhiteSpace(token))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            req.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/xml"));
            req.Headers.Add("OData-MaxVersion", "4.0");
            req.Headers.Add("OData-Version", "4.0");
            if (headers != null)
            {
                foreach (var kv in headers)
                {
                    if (string.Equals(kv.Key, "Accept", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(kv.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
                        continue;
                    foreach (var v in kv.Value)
                        req.Headers.TryAddWithoutValidation(kv.Key, v);
                }
            }
            return http.SendAsync(req).GetAwaiter().GetResult();
        }

        private static Dictionary<string, List<string>> ParseHeaders(string headersJson, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(headersJson))
                return null;

            var trimmed = headersJson.Trim();
            if (trimmed[0] != '{' || trimmed[^1] != '}')
            {
                error = "Invalid JSON in headers parameter.";
                return null;
            }

            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Invalid JSON in headers parameter.";
                return null;
            }

            var result = new Dictionary<string, List<string>>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var value = prop.Value.ValueKind == JsonValueKind.String
                    ? prop.Value.GetString()
                    : prop.Value.GetRawText();
                if (value == null) continue;
                result[prop.Name] = new List<string> { value };
            }

            if (result.Count == 0)
                return null;

            return result;
        }
    }
}
