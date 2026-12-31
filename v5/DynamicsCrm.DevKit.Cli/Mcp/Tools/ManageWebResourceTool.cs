using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageWebResourceTool : McpToolBase
    {
        private const int WebResourceComponentType = 61;
        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal string _workspaceFolder;
        internal string _envId = "default";
        internal string EnvironmentHost { get; set; }
        internal Func<ModelContextProtocol.Protocol.ElicitRequestParams, System.Threading.CancellationToken, System.Threading.Tasks.Task<ModelContextProtocol.Protocol.ElicitResult>> AskUser { get; set; }

        private static readonly UTF8Encoding StrictUtf8 = new(false, true);

        public ManageWebResourceTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageWebResourceTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }
        private static readonly Dictionary<int, string> TypeCodeMap = new()
        {
            [1] = "HTML",
            [2] = "CSS",
            [3] = "JS",
            [4] = "XML",
            [5] = "PNG",
            [6] = "JPG",
            [7] = "GIF",
            [8] = "XAP",
            [9] = "XSL",
            [10] = "ICO",
            [11] = "SVG",
            [12] = "RESX"
        };

        private static readonly Dictionary<string, int> TypeFilterMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["html"] = 1,
            ["css"] = 2,
            ["js"] = 3,
            ["xml"] = 4,
            ["png"] = 5,
            ["jpg"] = 6,
            ["gif"] = 7,
            ["xap"] = 8,
            ["xsl"] = 9,
            ["ico"] = 10,
            ["svg"] = 11,
            ["resx"] = 12
        };

        
        [Description(
            "Manage Dataverse web resources — list / detail / create / update / delete.\n" +
            "detail/update/delete need web_resource_id (GUID, Display Name, or unique name); " +
            "create needs name + file_path + type + solution_name.\n" +
            "For detail, include_content=true saves the resource under the workspace's .devkit/{envId}/webresource/ folder. " +
            "Open the returned absolute contentPath to read the file. byteLength counts the saved bytes and encoding is utf-8 (BOM removed) or binary.\n" +
            "On create the prefix in name must match the solution's publisher prefix; on mismatch the tool errors " +
            "with the suggested name — re-call with it. Create adds the web resource to the solution and publishes; " +
            "update accepts file_path to replace content and then publishes; delete is irreversible.\n" +
            "Types: js, html, css, xml, png, jpg, gif, svg, ico, resx, xsl, xap. " +
            "Naming: {prefix}_/path/filename.ext (e.g. 'v4_/entities/Account.form.js').\n\n" +
            "WHEN TO USE:\n" +
            "- Upload/update/inspect a web resource\n" +
            "- Find library_name for manage_ui(resource='form') manage_event/manage_library operations (run list first)\n" +
            "- Use manage_ui(resource='form') to wire JS into a form or place an HTML or image web resource control in the form body\n" +
            "- Creating a JS web resource for view icons/tooltips → the function contract (rowData/{col}_Value, [imgName, tooltip] return) is in docs://instructions_for_views — read it first\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='solution_components') → find solution names for create\n" +
            "- manage_ui(resource='form') → wire JS libraries or place web resource controls on a form\n" +
            "- manage_admin(resource='publish') → publish other components (create/update auto-publish)")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            McpServer server,
            [Description("list / detail / create / update / delete.")] string action = "",
            [Description("GUID, Display Name, or unique name. Required: detail/update/delete.")] string web_resource_id = "",
            [Description("Unique name (e.g. 'v4_/entities/Account.form.js'). Required: create. list: contains filter across Display Name and unique name.")] string name = "",
            [Description("Display Name. Optional: create/update.")] string display_name = "",
            [Description("Description. Optional: create/update.")] string description = "",
            [Description("Absolute or relative file path. Required: create. Optional: update. The tool reads text or binary bytes and converts them to base64 internally.")] string file_path = "",
            [Description("Required: create. See description for values. Ignored on other actions.")] string type = "",
            [Description("list: filter. create: REQUIRED — used to resolve publisher prefix and add WR to solution.")] string solution_name = "",
            [Description("list only. See type values.")] string type_filter = "",
            [Description("1-500.")] int max_records = 50,
            [Description("detail only. Save decoded content to a local file and return its absolute contentPath. Default false (metadata only).")]
            bool include_content = false,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, async conn =>
            {
                var worker = new ManageWebResourceTool(conn.OrgService, conn.Options, conn.Context) { _envId = conn.EnvFolderName };
                if (include_content && string.Equals(action?.Trim(), "detail", StringComparison.OrdinalIgnoreCase))
                    worker._workspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken);
                return worker.manage_webresource(action, web_resource_id, name, display_name, description, file_path, type, solution_name, type_filter, max_records, include_content);
            }, cancellationToken);
        }

        public CallToolResult manage_webresource(
            [Description("list / detail / create / update / delete.")] string action = "",
            [Description("GUID, Display Name, or unique name. Required: detail/update/delete.")] string web_resource_id = "",
            [Description("Unique name (e.g. 'v4_/entities/Account.form.js'). Required: create. list: contains filter across Display Name and unique name.")] string name = "",
            [Description("Display Name. Optional: create/update.")] string display_name = "",
            [Description("Description. Optional: create/update.")] string description = "",
            [Description("Absolute or relative file path. Required: create. Optional: update. The tool reads text or binary bytes and converts them to base64 internally.")] string file_path = "",
            [Description("Required: create. See description for values. Ignored on other actions.")] string type = "",
            [Description("list: filter. create: REQUIRED — used to resolve publisher prefix and add WR to solution.")] string solution_name = "",
            [Description("list only. See type values.")] string type_filter = "",
            [Description("1-500.")] int max_records = 50,
            bool include_content = false) =>
            manage_webresource_async(action, web_resource_id, name, display_name, description, file_path, type, solution_name, type_filter, max_records, include_content, CancellationToken.None)
                .GetAwaiter().GetResult();

        internal async Task<CallToolResult> manage_webresource_async(
            string action = "",
            string web_resource_id = "",
            string name = "",
            string display_name = "",
            string description = "",
            string file_path = "",
            string type = "",
            string solution_name = "",
            string type_filter = "",
            int max_records = 50,
            bool include_content = false,
            CancellationToken cancellationToken = default,
            string backup_path = "",
            bool include_managed = false,
            string[] dependencies = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.", "Valid values: 'list', 'detail', 'create', 'update', 'delete', 'undo'.");
                var normalizedAction = action.Trim().ToLowerInvariant();
                return normalizedAction switch
                {
                    "list" => HandleList(name, type_filter, solution_name, max_records, include_managed),
                    "detail" => HandleDetail(web_resource_id, include_content),
                    "create" => HandleCreate(name, display_name, description, file_path, type, solution_name, dependencies),
                    "update" => HandleUpdate(web_resource_id, display_name, description, file_path, dependencies),
                    "delete" => await HandleDeleteAsync(web_resource_id, cancellationToken).ConfigureAwait(false),
                    "undo" => HandleUndo(backup_path, solution_name),
                    _ => Error($"Invalid action '{action}'.", "Valid values: 'list', 'detail', 'create', 'update', 'delete', 'undo'.")
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleList(string nameFilter, string typeFilter, string solutionName, int maxRecords, bool includeManaged = false)
        {
            if (!string.IsNullOrWhiteSpace(typeFilter) && !TypeFilterMap.ContainsKey(typeFilter.Trim()))
                return Error($"Invalid type_filter '{typeFilter.Trim()}'.", $"Use: {string.Join(", ", TypeFilterMap.Keys)}.");

            if (maxRecords <= 0)
                return Error("max_records must be between 1 and 500.", "Use a value from 1 to 500. Default is 50.");
            if (maxRecords > 500) maxRecords = 500;

            var filters = new StringBuilder();
            if (!includeManaged)
                filters.AppendLine("      <condition attribute='ismanaged' operator='eq' value='0'/>");

            if (!string.IsNullOrWhiteSpace(nameFilter))
            {
                var escapedNameFilter = EscapeXml(nameFilter.Trim());
                filters.AppendLine("      <filter type='or'>");
                filters.AppendLine($"        <condition attribute='displayname' operator='like' value='%{escapedNameFilter}%'/>");
                filters.AppendLine($"        <condition attribute='name' operator='like' value='%{escapedNameFilter}%'/>");
                filters.AppendLine("      </filter>");
            }

            if (!string.IsNullOrWhiteSpace(typeFilter) && TypeFilterMap.TryGetValue(typeFilter.Trim(), out var typeCode))
                filters.AppendLine($"      <condition attribute='webresourcetype' operator='eq' value='{typeCode}'/>");

            var solutionJoin = "";
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim());
                if (!solResult.IsSuccess)
                    return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");

                solutionName = solResult.UniqueName;
                solutionJoin = $@"
    <link-entity name='solutioncomponent' from='objectid' to='webresourceid' link-type='inner'>
      <link-entity name='solution' from='solutionid' to='solutionid' link-type='inner'>
        <filter>
          <condition attribute='uniquename' operator='eq' value='{EscapeXml(solutionName.Trim())}'/>
        </filter>
      </link-entity>
    </link-entity>";
            }

            var filterXml = filters.Length > 0
                ? $"\n    <filter type='and'>\n{filters}    </filter>"
                : "";
            var fetchXml = $@"<fetch top='{maxRecords}'>
  <entity name='webresource'>
    <attribute name='webresourceid'/>
    <attribute name='name'/>
    <attribute name='displayname'/>
    <attribute name='webresourcetype'/>
    <attribute name='ismanaged'/>
    <attribute name='modifiedon'/>
    <attribute name='modifiedby'/>{filterXml}
    <order attribute='name'/>{solutionJoin}
  </entity>
</fetch>";

            var managedNote = includeManaged ? "" : " (managed excluded; pass include_managed=true to include)";
            var result = DraftReader.Read(_orgService, new FetchExpression(fetchXml));
            if (result.Entities.Count == 0)
            {
                var emptyResult = new ManageWebResourceResult { Action = "list", TotalCount = 0, IncludeManaged = includeManaged };
                return Success($"0 web resources found.{managedNote}", emptyResult);
            }

            var entries = result.Entities.Select(MapEntry).ToList();

            var structured = new ManageWebResourceResult
            {
                Action = "list",
                TotalCount = entries.Count,
                IncludeManaged = includeManaged,
                WebResources = entries
            };

            var countWord = entries.Count == 1 ? "web resource" : "web resources";
            return Success($"{entries.Count} {countWord} found.{managedNote}", structured);
        }

        private CallToolResult HandleDetail(string webResourceId, bool includeContent)
        {
            if (string.IsNullOrWhiteSpace(webResourceId))
                return Error("web_resource_id is required for 'detail'.",
                             "Use action='list' to find web resource IDs.");

            var resolved = ResolveWebResourceIdInput(webResourceId);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], DiscoverWebResourcesHint);
            var query = new QueryExpression("webresource")
            {
                ColumnSet = new ColumnSet(
                    "webresourceid", "name", "displayname", "webresourcetype",
                    "description", "languagecode", "ismanaged", "iscustomizable",
                    "canbedeleted", "ishidden", "isenabledformobileclient",
                    "createdby", "createdon", "modifiedby", "modifiedon",
                    "solutionid", "introducedversion", "dependencyxml")
            };
            if (includeContent)
                query.ColumnSet.AddColumn("content");
            query.Criteria.AddCondition("webresourceid", ConditionOperator.Equal, resolved.Id.Value);
            var result = DraftReader.Read(_orgService, query);
            if (result.Entities.Count == 0)
                return Error($"Web resource '{webResourceId}' not found.",
                             "Use action='list' to find valid web resource IDs.");
            var entity = result.Entities[0];
            var entry = MapEntry(entity);
            entry.Description = NullIfEmpty(entity.GetAttributeValue<string>("description"));
            entry.LanguageCode = entity.GetAttributeValue<int?>("languagecode");
            entry.IsCustomizable = entity.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value;
            entry.IsHidden = entity.GetAttributeValue<BooleanManagedProperty>("ishidden")?.Value;
            entry.IsEnabledForMobile = entity.GetAttributeValue<bool?>("isenabledformobileclient");
            entry.IntroducedVersion = NullIfEmpty(entity.GetAttributeValue<string>("introducedversion"));
            var createdBy = entity.GetAttributeValue<EntityReference>("createdby");
            entry.CreatedBy = createdBy != null ? (createdBy.Name ?? createdBy.Id.ToString()) : null;
            var createdOn = entity.GetAttributeValue<DateTime?>("createdon");
            entry.CreatedOn = createdOn?.ToString("yyyy-MM-dd HH:mm:ss");
            var modifiedBy = entity.GetAttributeValue<EntityReference>("modifiedby");
            entry.ModifiedBy = modifiedBy != null ? (modifiedBy.Name ?? modifiedBy.Id.ToString()) : null;
            var rawDependencyXml = NullIfEmpty(entity.GetAttributeValue<string>("dependencyxml"));
            entry.DependencyXml = rawDependencyXml;
            var parsedDependencies = WebResourceDependencyXmlHelper.ParseDependencies(rawDependencyXml);
            if (parsedDependencies.Count > 0)
                entry.Dependencies = parsedDependencies;
            var structured = new ManageWebResourceResult
            {
                Action = "detail",
                TotalCount = 1,
                WebResources = [entry]
            };
            var summary = $"Web resource '{entry.Name}' ({entry.WebResourceId}), type {entry.Type}.";
            if (!includeContent)
                return Success(summary, structured);

            var content = entity.GetAttributeValue<string>("content");
            if (content == null)
                return Error($"Dataverse did not return content for web resource '{entry.Name}' ({entry.WebResourceId}).");
            return SaveContent(content, entity.Id, entry.TypeCode, summary, structured);
        }

        private CallToolResult SaveContent(string content, Guid id, int typeCode, string summary, ManageWebResourceResult result)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(content); }
            catch (FormatException) { return Error($"Web resource '{id}' contains invalid base64 content."); }

            var isText = typeCode is 1 or 2 or 3 or 4 or 9 or 11 or 12;
            ReadOnlySpan<byte> payload = bytes;
            if (isText)
            {
                if (payload.StartsWith(Encoding.UTF8.Preamble))
                    payload = payload[Encoding.UTF8.Preamble.Length..];
                // Validate UTF-8 without re-encoding or changing line endings.
                try { StrictUtf8.GetCharCount(payload); }
                catch (DecoderFallbackException) { return Error($"Web resource '{id}' contains invalid UTF-8 content."); }
            }

            var extension = TypeCodeMap.TryGetValue(typeCode, out var type) ? type.ToLowerInvariant() : "bin";
            var folder = Path.GetFullPath(DevKitWorkspaceHelper.GetResourceDirectory(_workspaceFolder, _envId, "webresource"));
            Directory.CreateDirectory(folder);
            // Keep each export so two calls can be compared even for the same resource ID.
            var path = Path.Combine(folder, $"{id:D}_{Guid.NewGuid():N}.{extension}");
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                file.Write(payload);
            result.ContentPath = path;
            result.ByteLength = payload.Length;
            result.Encoding = isText ? "utf-8" : "binary";
            return Success($"{summary} Saved {result.ByteLength} bytes to '{path}'.", result);
        }

        private CallToolResult HandleCreate(string name, string displayName, string description,
            string filePath, string type, string solutionName, string[] dependencies = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Error("name is required for 'create'.",
                             "Provide a unique name, e.g. 'prefix_/entities/Account.form.js'.");
            if (string.IsNullOrWhiteSpace(filePath))
                return Error("file_path is required for 'create'.",
                             "Provide an absolute or relative path to the file.");

            if (string.IsNullOrWhiteSpace(type))
                return Error("type is required for 'create'.", "Valid values: js, html, css, xml, png, jpg, gif, svg, ico, resx, xsl, xap.");

            if (!File.Exists(filePath))
                return Error($"File not found at path '{filePath}'.",
                             "Provide a valid absolute or relative file path.");
            var content = Convert.ToBase64String(File.ReadAllBytes(filePath));

            var typeTrimmed = type.Trim().ToLowerInvariant();
            if (!TypeFilterMap.TryGetValue(typeTrimmed, out var typeCode))
                return Error($"Invalid type '{type}'.", "Valid values: js, html, css, xml, png, jpg, gif, svg, ico, resx, xsl, xap.");

            if (string.IsNullOrWhiteSpace(solutionName))
                return Error("solution_name is required for 'create'.",
                             "Provide the solution unique name or display name. Use inspect_metadata(resource='solution_components') to find available solutions.");

            var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim());
            if (!solResult.IsSuccess)
                return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");

            name = name.Trim();

            var existingByInput = DisplayNameFirstResolver.ResolveWebResource(_orgService, name, "manage_assets(resource='webresource')", readDraft: true);
            if (existingByInput.IsSuccess)
            {
                var existingName = existingByInput.Value.GetAttributeValue<string>("name") ?? existingByInput.CanonicalName ?? existingByInput.Value.Id.ToString();
                return Error($"Web resource input '{name}' resolves to existing web resource '{existingName}' (ID: {existingByInput.Value.Id}).", "Use action='update' to modify it.");
            }
            if (existingByInput.Status == ResolveStatus.Ambiguous || existingByInput.Status == ResolveStatus.Error)
                return Error(existingByInput.Error.Split("\r\n")[0], DiscoverWebResourcesHint);

            if (!string.IsNullOrWhiteSpace(displayName))
            {
                var existingByDisplayName = DisplayNameFirstResolver.ResolveWebResource(_orgService, displayName.Trim(), "manage_assets(resource='webresource')", readDraft: true);
                if (existingByDisplayName.IsSuccess)
                {
                    var existingName = existingByDisplayName.Value.GetAttributeValue<string>("name") ?? existingByDisplayName.CanonicalName ?? existingByDisplayName.Value.Id.ToString();
                    return Error($"Display Name '{displayName.Trim()}' resolves to existing web resource '{existingName}' (ID: {existingByDisplayName.Value.Id}).", "Use action='update' to modify it.");
                }
                if (existingByDisplayName.Status == ResolveStatus.Ambiguous || existingByDisplayName.Status == ResolveStatus.Error)
                    return Error(existingByDisplayName.Error.Split("\r\n")[0], DiscoverWebResourcesHint);
            }

            var underscoreIndex = name.IndexOf('_');
            if (underscoreIndex < 1)
                return Error(
                    $"name '{name}' has no prefix.",
                    $"Rename it to '{solResult.Prefix}_{name}' to match solution '{solResult.UniqueName}' (publisher prefix: {solResult.Prefix}).");

            var prefixInName = name.Substring(0, underscoreIndex).ToLowerInvariant();
            if (!string.Equals(prefixInName, solResult.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                var suggestedName = $"{solResult.Prefix}_{name.Substring(underscoreIndex + 1)}";
                return Error(
                    $"PrefixMismatch: name '{name}' has prefix '{prefixInName}' but solution '{solResult.UniqueName}' publisher prefix is '{solResult.Prefix}'.",
                    $"Re-call with name='{suggestedName}' to use the correct solution prefix, or confirm your intended prefix is correct and check solution_name.");
            }

            var webResource = new Entity("webresource")
            {
                ["name"] = name,
                ["content"] = content.Trim(),
                ["webresourcetype"] = new OptionSetValue(typeCode)
            };

            if (!string.IsNullOrWhiteSpace(displayName))
                webResource["displayname"] = displayName.Trim();
            else
                webResource["displayname"] = name;

            if (!string.IsNullOrWhiteSpace(description))
                webResource["description"] = description.Trim();

            List<string> resolvedDependencies = null;
            string builtDependencyXml = null;
            if (dependencies != null && dependencies.Length > 0)
            {
                var depResult = WebResourceDependencyXmlHelper.ResolveAndBuildDependencyXml(_orgService, dependencies);
                if (!string.IsNullOrEmpty(depResult.Error))
                    return Error(depResult.Error, "Create the referenced web resource(s) first, then retry with payload.dependencies.");
                if (!string.IsNullOrEmpty(depResult.DependencyXml))
                {
                    webResource["dependencyxml"] = depResult.DependencyXml;
                    builtDependencyXml = depResult.DependencyXml;
                    resolvedDependencies = depResult.ResolvedNames;
                }
            }

            if (_options.DryRun)
                return DryRun($"Would CREATE web resource '{name}' (type: {typeTrimmed}) in solution '{solResult.UniqueName}'.", new ManageWebResourceResult
                {
                    Action = "create",
                    Status = "not_executed",
                    TotalCount = 1,
                    WebResources =
                    [
                        new WebResourceEntry
                        {
                            Name = name,
                            DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim(),
                            Type = typeTrimmed,
                            TypeCode = typeCode,
                            Description = NullIfEmpty(description),
                            Dependencies = resolvedDependencies,
                            DependencyXml = builtDependencyXml
                        }
                    ],
                    SolutionName = solResult.UniqueName,
                    CreateMode = "record_create_then_add_solution_component",
                    IsAddToSolution = true,
                    AddToSolutionMethod = "SolutionUniqueName",
                    Published = false
                });

            var webResourceId = DataverseMutationExecutor.Create(_context, _orgService, webResource);

            var addResult = SolutionComponentCreateHelper.AddExistingComponent(
                _context, _orgService,
                webResourceId,
                61,
                solResult.UniqueName,
                addRequiredComponents: true);
            var solWarning = string.IsNullOrWhiteSpace(addResult.AddToSolutionWarning)
                ? null
                : $"Failed to add to solution '{solResult.UniqueName}': {addResult.AddToSolutionWarning}";

            var published = PublishHelper.PublishWebResource(_context, _orgService, webResourceId);

            var typeLabel = TypeCodeMap.TryGetValue(typeCode, out var t) ? t : typeCode.ToString();

            var summary = $"Created web resource '{name}' ({webResourceId}): type={typeLabel}" +
                (solWarning == null
                    ? $", added to solution '{solResult.UniqueName}', {PublishNote(published)}"
                    : $". Not added to solution '{solResult.UniqueName}' (see addToSolutionWarning). {PublishNote(published, startSentence: true)}");

            return Success(summary, new ManageWebResourceResult
            {
                Action = "created",
                Status = PublishHelper.Failed(published) ? "created_publish_failed" : null,
                TotalCount = 1,
                WebResources =
                [
                    new WebResourceEntry
                    {
                        WebResourceId = webResourceId.ToString(),
                        Name = name,
                        DisplayName = string.IsNullOrWhiteSpace(displayName) ? name : displayName.Trim(),
                        Type = typeLabel,
                        TypeCode = typeCode,
                        IsManaged = false,
                        Description = NullIfEmpty(description),
                        Dependencies = resolvedDependencies,
                        DependencyXml = builtDependencyXml
                    }
                ],
                SolutionName = solResult.UniqueName,
                CreateMode = SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent.ToString(),
                IsAddToSolution = addResult.IsAddToSolution,
                AddToSolutionMethod = addResult.AddToSolutionMethod,
                AddToSolutionWarning = addResult.AddToSolutionWarning,
                Published = published
            });
        }

        private static string PublishNote(bool published, bool startSentence = false)
        {
            var note = published ? "published."
                : PublishHelper.IsPublishSuppressed ? "publish skipped (publish=false)." : "publishing failed.";
            return startSentence ? char.ToUpperInvariant(note[0]) + note[1..] : note;
        }

        private CallToolResult HandleUpdate(string webResourceId, string displayName,
            string description, string filePath, string[] dependencies = null)
        {
            if (string.IsNullOrWhiteSpace(webResourceId))
                return Error("web_resource_id is required for 'update'.",
                             "Use action='list' to find web resource IDs.");

            var resolved = ResolveWebResourceIdInput(webResourceId);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], DiscoverWebResourcesHint);
            var id = resolved.Id.Value;

            var existing = RetrieveById(id);
            if (existing == null)
                return Error($"Web resource '{webResourceId}' not found.",
                             "Use action='list' to find valid web resource IDs.");

            var isManaged = existing.GetAttributeValue<bool?>("ismanaged");
            var isCustomizable = existing.GetAttributeValue<BooleanManagedProperty>("iscustomizable");
            if (isManaged == true && isCustomizable?.Value == false)
                return Error($"Cannot update web resource '{webResourceId}' — it is managed and not customizable.",
                             "Only unmanaged web resources can be updated — use action='list' to find one (isManaged=false), or action='create' your own.");

            var update = new Entity("webresource", id);
            var fieldsUpdated = 0;

            if (!string.IsNullOrWhiteSpace(filePath))
            {
                if (!File.Exists(filePath))
                    return Error($"File not found at path '{filePath}'.",
                                 "Provide a valid absolute or relative file path.");
                update["content"] = Convert.ToBase64String(File.ReadAllBytes(filePath));
                fieldsUpdated++;
            }
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                update["displayname"] = displayName.Trim();
                fieldsUpdated++;
            }
            if (!string.IsNullOrWhiteSpace(description))
            {
                update["description"] = description.Trim();
                fieldsUpdated++;
            }

            List<string> resolvedDependencies = null;
            string builtDependencyXml = null;
            if (dependencies != null)
            {
                var depResult = WebResourceDependencyXmlHelper.ResolveAndBuildDependencyXml(_orgService, dependencies);
                if (!string.IsNullOrEmpty(depResult.Error))
                    return Error(depResult.Error, "Create the referenced web resource(s) first, then retry with payload.dependencies.");
                update["dependencyxml"] = depResult.DependencyXml;
                builtDependencyXml = NullIfEmpty(depResult.DependencyXml);
                resolvedDependencies = depResult.ResolvedNames.Count > 0 ? depResult.ResolvedNames : null;
                fieldsUpdated++;
            }

            if (fieldsUpdated == 0)
                return Error("No fields to update.", "Provide at least one of: file_path, display_name, description, dependencies.");

            if (_options.DryRun)
            {
                var existingNameDry = existing.GetAttributeValue<string>("name") ?? "";
                return DryRun($"Would UPDATE web resource '{existingNameDry}' ({id}), {fieldsUpdated} field(s).", new ManageWebResourceResult
                {
                    Action = "update",
                    Status = "not_executed",
                    TotalCount = 1,
                    WebResources =
                    [
                        new WebResourceEntry
                        {
                            WebResourceId = id.ToString(),
                            Name = existingNameDry,
                            DisplayName = !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : NullIfEmpty(existing.GetAttributeValue<string>("displayname")),
                            Type = TypeCodeMap.TryGetValue(existing.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 0, out var previewType) ? previewType : "Unknown",
                            TypeCode = existing.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 0,
                            IsManaged = isManaged ?? false,
                            Dependencies = resolvedDependencies,
                            DependencyXml = builtDependencyXml
                        }
                    ],
                    Published = false
                });
            }

            DataverseMutationExecutor.Update(_context, _orgService, update);

            var published = PublishHelper.PublishWebResource(_context, _orgService, id);
            var existingName = existing.GetAttributeValue<string>("name") ?? "";

            return Success($"Updated web resource '{existingName}' ({id}): fieldsUpdated={fieldsUpdated}, {PublishNote(published)}", new ManageWebResourceResult
            {
                Action = "updated",
                Status = PublishHelper.Failed(published) ? "updated_publish_failed" : null,
                TotalCount = 1,
                WebResources =
                [
                    new WebResourceEntry
                    {
                        WebResourceId = id.ToString(),
                        Name = existingName,
                        DisplayName = !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : NullIfEmpty(existing.GetAttributeValue<string>("displayname")),
                        Type = TypeCodeMap.TryGetValue(existing.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 0, out var t2) ? t2 : "Unknown",
                        TypeCode = existing.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 0,
                        IsManaged = isManaged ?? false,
                        Dependencies = resolvedDependencies,
                        DependencyXml = builtDependencyXml
                    }
                ],
                Published = published
            });
        }

        private async Task<CallToolResult> HandleDeleteAsync(string webResourceId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(webResourceId))
                return Error("web_resource_id is required for 'delete'.",
                             "Use action='list' to find web resource IDs.");

            cancellationToken.ThrowIfCancellationRequested();
            var resolved = ResolveWebResourceIdInput(webResourceId);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], DiscoverWebResourcesHint);
            var id = resolved.Id.Value;

            var existing = RetrieveById(id, includeContent: true);
            if (existing == null)
                return Error($"Web resource '{webResourceId}' not found.",
                             "Use action='list' to find valid web resource IDs.");

            var existingName = existing.GetAttributeValue<string>("name") ?? "";
            var existingDisplayName = existing.GetAttributeValue<string>("displayname");
            var existingDescription = existing.GetAttributeValue<string>("description");
            var typeValue = existing.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 0;
            var typeLabel = TypeCodeMap.TryGetValue(typeValue, out var tLabel) ? tLabel : "Unknown";

            // Dataverse forbids deleting ANY managed web resource (even when IsCustomizable=true).
            var isManaged = existing.GetAttributeValue<bool?>("ismanaged");
            if (isManaged == true)
                return Error($"Cannot delete managed web resource '{(string.IsNullOrWhiteSpace(existingName) ? webResourceId : existingName)}' ({id:D}).",
                             "Only unmanaged web resources can be deleted — uninstall the managed solution that owns it instead.");

            // Fast-fail dependency check (ComponentType = 61: WebResource).
            cancellationToken.ThrowIfCancellationRequested();
            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(_orgService, WebResourceComponentType, id);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError(
                    $"Web resource '{(string.IsNullOrWhiteSpace(existingName) ? id.ToString("D") : existingName)}' ({id:D})",
                    depCheck,
                    extraGuidance: "Remove references from forms, ribbons, sitemaps, or model-driven apps first.");

            if (_options.DryRun)
                return DryRun($"Would DELETE web resource '{existingName}' ({id}). A backup would be saved first; no deletion dependencies found.", new ManageWebResourceResult
                {
                    Action = "delete",
                    Status = "not_executed",
                    TotalCount = 1,
                    WebResources =
                    [
                        new WebResourceEntry
                        {
                            WebResourceId = id.ToString(),
                            Name = existingName,
                            Type = typeLabel,
                            TypeCode = typeValue,
                            IsManaged = isManaged ?? false
                        }
                    ],
                    Published = false
                });

            var envName = string.IsNullOrWhiteSpace(_envId) ? "default" : _envId;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.ElicitationPolicy,
                $"Delete web resource \"{existingName}\" in {envName}?\n" +
                "Backup saved automatically.",
                "confirmDeleteWebResource",
                "Yes, delete web resource",
                $"Deleting web resource '{existingName}' ({id:D})",
                cancelledResult: new ManageWebResourceResult { Action = "delete", Status = "not_confirmed", TotalCount = 1, Published = false },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            var rawBase64 = existing.GetAttributeValue<string>("content") ?? "";
            byte[] contentBytes = string.IsNullOrWhiteSpace(rawBase64)
                ? Array.Empty<byte>()
                : Convert.FromBase64String(rawBase64);
            var ext = ResolveBackupExtension(typeValue, existingName);
            var (contentBackupPath, metaBackupPath) = McpDeletePipeline.SaveBinaryBackup(
                _workspaceFolder,
                envName,
                McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost),
                tool: "manage_assets",
                resourceFolder: "webresource",
                action: "delete",
                objectId: id,
                objectName: existingName,
                undoSupported: true,
                contentExtension: ext,
                contentBytes: contentBytes,
                metadata: new
                {
                    action = "delete",
                    savedAtUtc = DateTimeOffset.UtcNow,
                    environment = envName,
                    webResourceId = id,
                    name = existingName,
                    displayName = existingDisplayName,
                    description = existingDescription,
                    type = typeLabel,
                    typeCode = typeValue,
                    contentExtension = ext,
                    byteLength = contentBytes.Length
                });

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 25, $"Deleting web resource '{existingName}'...", cancellationToken).ConfigureAwait(false);
            using (reporter.StartHeartbeat($"Deleting web resource '{existingName}'", 45, 100))
            {
                DataverseMutationExecutor.Delete(_context, _orgService, "webresource", id);
            }
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted web resource '{existingName}'.", cancellationToken).ConfigureAwait(false);

            return Success($"Deleted web resource '{existingName}' ({id}). Backup saved to '{contentBackupPath}' (metadata: '{metaBackupPath}').", new ManageWebResourceResult
            {
                Action = "deleted",
                TotalCount = 1,
                BackupPath = contentBackupPath,
                MetaBackupPath = metaBackupPath,
                WebResources =
                [
                    new WebResourceEntry
                    {
                        WebResourceId = id.ToString(),
                        Name = existingName,
                        Type = typeLabel,
                        TypeCode = typeValue
                    }
                ]
            });
        }

        private CallToolResult HandleUndo(string backupPathInput, string solutionName)
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadBinaryEnvelope(
                backupPathInput,
                _workspaceFolder,
                expectedResource: "webresource",
                currentEnvironmentHost: currentHost);
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var backupId = McpUndoPipeline.GetGuid(data, "webResourceId") ?? Guid.Empty;
            var wrName = McpUndoPipeline.GetString(data, "name");
            var displayName = McpUndoPipeline.GetString(data, "displayName");
            var description = McpUndoPipeline.GetString(data, "description");
            var typeCode = McpUndoPipeline.GetInt(data, "typeCode") ?? 0;
            var typeLabel = TypeCodeMap.TryGetValue(typeCode, out var mapped) ? mapped : (McpUndoPipeline.GetString(data, "type") ?? "Unknown");

            if (string.IsNullOrWhiteSpace(wrName) || typeCode <= 0)
                return Error($"Backup metadata '{loaded.ResolvedMetaPath}' is missing required 'name' or 'typeCode'.");

            string resolvedSolution = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim(), requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return Error(sol.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid unmanaged solution names.");
                resolvedSolution = sol.UniqueName;
            }

            if (_options.DryRun || _context.MutationsBlocked)
                return DryRun(
                    $"Would UNDO delete (re-create) web resource '{wrName}' ({backupId:D}, type={typeLabel}, {loaded.ContentBytes.Length:N0} bytes) from '{loaded.ResolvedMetaPath}'.",
                    new ManageWebResourceResult
                    {
                        Action = "undo",
                        Status = "not_executed",
                        TotalCount = 1,
                        BackupPath = loaded.ResolvedContentPath,
                        MetaBackupPath = loaded.ResolvedMetaPath,
                        SolutionName = resolvedSolution,
                        Published = false,
                        WebResources = [new WebResourceEntry { WebResourceId = backupId.ToString(), Name = wrName, DisplayName = displayName, Type = typeLabel, TypeCode = typeCode }]
                    });

            var entity = new Entity("webresource")
            {
                ["name"] = wrName,
                ["webresourcetype"] = new OptionSetValue(typeCode),
                ["content"] = Convert.ToBase64String(loaded.ContentBytes)
            };
            if (!string.IsNullOrEmpty(displayName)) entity["displayname"] = displayName;
            if (!string.IsNullOrEmpty(description)) entity["description"] = description;

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                _context, _orgService, entity, backupId,
                out var reusedOriginalGuid, out var fallbackWarning);

            bool? addedToSolution = null;
            string addMethod = null;
            string addWarning = null;
            if (!string.IsNullOrWhiteSpace(resolvedSolution))
            {
                var assoc = SolutionComponentCreateHelper.AddExistingComponent(_context, _orgService, createdId, WebResourceComponentType, resolvedSolution);
                addedToSolution = assoc.IsAddToSolution;
                addMethod = assoc.AddToSolutionMethod;
                addWarning = assoc.AddToSolutionWarning;
            }

            var published = PublishHelper.PublishWebResource(_context, _orgService, createdId);
            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdId:D}) preserved"
                : $"assigned NEW ID ({createdId:D}; original {backupId:D} fallback)";
            var msg = $"Undid delete — re-created web resource '{wrName}' ({guidSummary}, type={typeLabel}, {loaded.ContentBytes.Length:N0} bytes)" +
                      PublishHelper.Suffix(published) +
                      (!string.IsNullOrWhiteSpace(fallbackWarning) ? $" {fallbackWarning}" : "");

            return Success(msg, new ManageWebResourceResult
            {
                Action = "undo",
                Status = PublishHelper.Status(published, "undone"),
                TotalCount = 1,
                BackupPath = loaded.ResolvedContentPath,
                MetaBackupPath = loaded.ResolvedMetaPath,
                SolutionName = resolvedSolution,
                IsAddToSolution = addedToSolution,
                AddToSolutionMethod = addMethod,
                AddToSolutionWarning = addWarning,
                Published = published,
                WebResources = [new WebResourceEntry { WebResourceId = createdId.ToString(), Name = wrName, DisplayName = displayName, Type = typeLabel, TypeCode = typeCode }]
            });
        }

        private static string ResolveBackupExtension(int typeCode, string name)
        {
            var extFromType = typeCode switch
            {
                1 => ".html",
                2 => ".css",
                3 => ".js",
                4 => ".xml",
                5 => ".png",
                6 => ".jpg",
                7 => ".gif",
                8 => ".xap",
                9 => ".xsl",
                10 => ".ico",
                11 => ".svg",
                12 => ".resx",
                _ => null
            };
            if (extFromType != null) return extFromType;
            var nameExt = string.IsNullOrWhiteSpace(name) ? null : Path.GetExtension(name);
            return !string.IsNullOrWhiteSpace(nameExt) && nameExt.Length <= 10 ? nameExt.ToLowerInvariant() : ".bin";
        }

        private Entity RetrieveById(Guid id, bool includeContent = false)
        {
            var cols = includeContent
                ? new ColumnSet("webresourceid", "name", "displayname", "description", "webresourcetype", "ismanaged", "iscustomizable", "content")
                : new ColumnSet("webresourceid", "name", "displayname", "webresourcetype", "ismanaged", "iscustomizable");
            var query = new QueryExpression("webresource")
            {
                ColumnSet = cols,
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("webresourceid", ConditionOperator.Equal, id) }
                },
                TopCount = 1
            };
            var result = DraftReader.Read(_orgService, query);
            return result.Entities.FirstOrDefault();
        }

        private const string DiscoverWebResourcesHint = "Use manage_assets(resource='webresource', action='list') to discover web resources.";

        private static WebResourceEntry MapEntry(Entity e)
        {
            var typeValue = e.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 0;
            var modifiedBy = e.GetAttributeValue<EntityReference>("modifiedby");
            var modifiedOn = e.GetAttributeValue<DateTime?>("modifiedon");

            return new WebResourceEntry
            {
                WebResourceId = e.Id.ToString(),
                Name = e.GetAttributeValue<string>("name") ?? "",
                DisplayName = NullIfEmpty(e.GetAttributeValue<string>("displayname")),
                Type = TypeCodeMap.TryGetValue(typeValue, out var t) ? t : typeValue.ToString(),
                TypeCode = typeValue,
                IsManaged = e.GetAttributeValue<bool?>("ismanaged") ?? false,
                ModifiedOn = modifiedOn?.ToString("yyyy-MM-dd HH:mm:ss"),
                ModifiedBy = modifiedBy != null ? (modifiedBy.Name ?? modifiedBy.Id.ToString()) : null
            };
        }

        private static string NullIfEmpty(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string EscapeXml(string value) =>
            value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&apos;").Replace("\"", "&quot;");

        private (Guid? Id, string Error) ResolveWebResourceIdInput(string webResourceInput)
        {
            var trimmed = webResourceInput?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                return (null, "web_resource_id is required.");

            if (Guid.TryParse(trimmed, out var guid))
                return (guid, null);

            if (_orgService == null)
                return (null, $"'{trimmed}' is not a valid GUID. Use action='list' to find valid web resource IDs.");

            var resolved = DisplayNameFirstResolver.ResolveWebResource(_orgService, trimmed, "manage_assets(resource='webresource')", readDraft: true);
            if (!resolved.IsSuccess)
                return (null, resolved.Error);

            var resolvedId = resolved.Value.Id;
            if (resolvedId == Guid.Empty && resolved.Value.Contains("webresourceid"))
                resolvedId = resolved.Value.GetAttributeValue<Guid>("webresourceid");

            if (resolvedId == Guid.Empty)
                return (null, $"Web resource '{trimmed}' resolved without a valid ID. Use action='list' to find valid web resource IDs.");

            return (resolvedId, null);
        }
    }
}
