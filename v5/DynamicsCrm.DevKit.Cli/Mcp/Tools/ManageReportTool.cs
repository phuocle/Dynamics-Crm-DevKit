using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Crm.Sdk.Messages;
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
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml;
using System.Globalization;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Report;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Lib;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using DynamicsCrm.DevKit.Shared.Services;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageReportTool : McpToolBase
    {
        private readonly IOrganizationServiceAsync2 _orgServiceAsync;
        private readonly IMcpConnectionInfo _connectionInfo;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        internal string _envFolder = "default";
        internal string _workspaceFolder;
        internal Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AskUser { get; set; }
        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public ManageReportTool(IOrganizationServiceAsync2 orgServiceAsync, McpDryRunOptions options, McpExecutionContext context, IMcpConnectionInfo connectionInfo) : this(orgServiceAsync, options, context, connectionInfo, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageReportTool(IOrganizationServiceAsync2 orgServiceAsync, McpDryRunOptions options, McpExecutionContext context, IMcpConnectionInfo connectionInfo, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgServiceAsync = orgServiceAsync;
            _connectionInfo = connectionInfo;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        private const string DiscoverReportsHint = "Use manage_assets(resource='report', action='list') to discover reports.";
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        
        [Description(
            "Manage Dataverse SSRS reports and local RDL files: list/detail/download read Dataverse; update/delete mutate an existing unmanaged report (no publish needed). create, list_datasets, validate_dataset, add_dataset, update_dataset and delete_dataset operate on local RDL files only. To create a new live unmanaged report in Dataverse from an RDL, run 'devkit report --type upload --create --file <path.rdl> [--report <name>] [--language <lcid>] [--solution <solution>]' (or VSIX).\n\n" +
            "Before RDL or dataset work, read docs://instructions_for_manage_report for local paths, backups, FetchXML support, language selection and deployment behavior.\n\n" +
            "Use inspect_metadata(resource='solution_components') to find solutions and query_data(mode='fetchxml') to query report records.")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            McpServer server,
            [Description("'list', 'detail', 'create', 'download', 'update', 'delete', 'list_datasets', 'validate_dataset', 'add_dataset', 'update_dataset', 'delete_dataset'.")] string action = "",
            [Description("Report identifier: GUID, report name, or .rdl file name. Required for detail/download/update/delete.")] string report_id = "",
            [Description("create/update: local .rdl file path. Relative paths resolve against the workspace folder (auto-resolved from MCP roots or server cwd). create: content source for the new local file — omit to use the embedded ReportTemplate.rdl.")] string file_path = "",
            [Description("create: report name, also used for the new local file name. Default: file_path file name without extension, or 'Report Template' when using the embedded template.")] string name = "",
            [Description("update: report description.")] string description = "",
            [Description("update: language name (e.g. 'English') or LCID selecting which language copy of a same-named report to update. Ignored when report_id is a GUID. Default: organization's base language.")] string language = "",
            [Description("list: filter reports by solution unique or display name.")] string solution_name = "",
            [Description("list: case-insensitive contains filter on report name or file name.")] string name_filter = "",
            [Description("list: max records, 1-500. Default 50.")] int max_records = 50,
            [Description("add_dataset/update_dataset: dataset name to create or update. Required for dataset actions.")] string dataset_name = "",
            [Description("add_dataset/update_dataset: FetchXML or a system view name. A view name also requires entity_name. Required for add_dataset/update_dataset.")] string fetchxml = "",
            [Description("add_dataset/update_dataset: entity display/logical name required when fetchxml is a system view name; optional for direct FetchXML and validated when supplied.")] string entity_name = "",
            [Description("create/download: local folder to save the .rdl into instead of the default folder (.devkit/{envId}/report/ for create, .devkit/{envId}/report/downloads/{languageCode}/ for download). Relative paths resolve against the workspace folder. If the folder contains exactly one .rptproj, the saved .rdl is added to it as a Report item when missing.")] string output_folder = "",
            [Description("add_dataset/update_dataset: enable the VSIX-style pre-filter for the root entity. Linked entities are never pre-filtered.")] bool prefilter = true,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageReportTool(conn.OrgServiceAsync, conn.Options, conn.Context, conn.ConnectionInfo)
                {
                    _envFolder = conn.EnvFolderName,
                    AskUser = InteractiveConfirmation.FormHandler(server)
                };
                return worker.manage_report(server, action, report_id, file_path, name, description, language, solution_name, name_filter, max_records, dataset_name, fetchxml, entity_name, output_folder, prefilter, cancellationToken);
            }, cancellationToken);
        }

        public async Task<CallToolResult> manage_report(
            McpServer server,
            [Description("'list', 'detail', 'create', 'download', 'update', 'delete', 'undo', 'list_datasets', 'validate_dataset', 'add_dataset', 'update_dataset', 'delete_dataset'.")] string action = "",
            [Description("Report identifier: GUID, report name, or .rdl file name. Required for detail/download/update/delete.")] string report_id = "",
            [Description("create/update: local .rdl file path. Relative paths resolve against the workspace folder (auto-resolved from MCP roots or server cwd). create: content source for the new local file — omit to use the embedded ReportTemplate.rdl.")] string file_path = "",
            [Description("create: report name, also used for the new local file name. Default: file_path file name without extension, or 'Report Template' when using the embedded template.")] string name = "",
            [Description("update: report description.")] string description = "",
            [Description("update: language name (e.g. 'English') or LCID selecting which language copy of a same-named report to update. Ignored when report_id is a GUID. Default: organization's base language.")] string language = "",
            [Description("list: filter reports by solution unique or display name.")] string solution_name = "",
            [Description("list: case-insensitive contains filter on report name or file name.")] string name_filter = "",
            [Description("list: max records, 1-500. Default 50.")] int max_records = 50,
            [Description("add_dataset/update_dataset: dataset name to create or update. Required for dataset actions.")] string dataset_name = "",
            [Description("add_dataset/update_dataset: FetchXML or a system view name. A view name also requires entity_name. Required for add_dataset/update_dataset.")] string fetchxml = "",
            [Description("add_dataset/update_dataset: entity display/logical name required when fetchxml is a system view name; optional for direct FetchXML and validated when supplied.")] string entity_name = "",
            [Description("create/download: local folder to save the .rdl into instead of the default folder (.devkit/{envId}/report/ for create, .devkit/{envId}/report/downloads/{languageCode}/ for download). Relative paths resolve against the workspace folder. If the folder contains exactly one .rptproj, the saved .rdl is added to it as a Report item when missing.")] string output_folder = "",
            [Description("add_dataset/update_dataset: enable the VSIX-style pre-filter for the root entity. Linked entities are never pre-filtered.")] bool prefilter = true,
            CancellationToken cancellationToken = default,
            string backup_path = "",
            bool force = false,
            string[] visibility = null,
            string[] related_entities = null,
            string parent_report = null,
            string[] categories = null,
            string[] category_codes = null)
        {
            try
            {
                const string validActions = "'list', 'detail', 'create', 'download', 'update', 'delete', 'undo', 'list_datasets', 'validate_dataset', 'add_dataset', 'update_dataset', 'delete_dataset'";
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.", $"Valid values: {validActions}.");
                var normalizedAction = action.Trim().ToLowerInvariant();
                var workspaceFolder = normalizedAction is "create" or "download" or "update" or "delete" or "undo" or "list_datasets" or "validate_dataset" or "add_dataset" or "update_dataset" or "delete_dataset"
                    ? (!string.IsNullOrWhiteSpace(_workspaceFolder) ? _workspaceFolder : await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false))
                    : "";
                return normalizedAction switch
                {
                    "list" => HandleList(name_filter, solution_name, max_records),
                    "detail" => HandleDetail(report_id),
                    "create" => await HandleCreate(file_path, name, workspaceFolder, output_folder),
                    "download" => await HandleDownload(report_id, workspaceFolder, output_folder),
                    "update" => await HandleUpdate(report_id, file_path, description, language, workspaceFolder, visibility, related_entities, parent_report, solution_name, categories, category_codes),
                    "delete" => await HandleDeleteAsync(report_id, workspaceFolder, cancellationToken).ConfigureAwait(false),
                    "undo" => HandleUndo(backup_path, solution_name, workspaceFolder),
                    "list_datasets" => HandleListDatasetsLocal(file_path, workspaceFolder),
                    "validate_dataset" => await HandleValidateDatasetLocal(file_path, dataset_name, fetchxml, entity_name, workspaceFolder),
                    "add_dataset" or "update_dataset" =>
                        await HandleDatasetLocal(normalizedAction, file_path, dataset_name, fetchxml, entity_name, workspaceFolder, prefilter),
                    "delete_dataset" =>
                        await HandleDeleteDatasetLocal(file_path, dataset_name, force, workspaceFolder),
                    _ => Error($"Invalid action '{action}'.", $"Valid values: {validActions}.")
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleList(string nameFilter, string solutionName, int maxRecords)
        {
            if (maxRecords <= 0)
                return Error("max_records must be between 1 and 500.", "Use a value from 1 to 500. Default is 50.");
            if (maxRecords > 500) maxRecords = 500;
            var filters = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(nameFilter))
            {
                var escapedNameFilter = EscapeXml(nameFilter.Trim());
                filters.AppendLine("      <filter type='or'>");
                filters.AppendLine($"        <condition attribute='name' operator='like' value='%{escapedNameFilter}%'/>");
                filters.AppendLine($"        <condition attribute='filename' operator='like' value='%{escapedNameFilter}%'/>");
                filters.AppendLine("      </filter>");
            }
            var solutionJoin = "";
            var resolvedSolutionName = (string)null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solResult = SolutionResolverHelper.Resolve(_orgServiceAsync, solutionName.Trim());
                if (!solResult.IsSuccess)
                    return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                resolvedSolutionName = solResult.UniqueName;
                solutionJoin = $@"
    <link-entity name='solutioncomponent' from='objectid' to='reportid' link-type='inner'>
      <link-entity name='solution' from='solutionid' to='solutionid' link-type='inner'>
        <filter>
          <condition attribute='uniquename' operator='eq' value='{EscapeXml(resolvedSolutionName)}'/>
        </filter>
      </link-entity>
    </link-entity>";
            }
            var fetchXml = $@"<fetch top='{maxRecords}'>
  <entity name='report'>
    <attribute name='reportid'/>
    <attribute name='name'/>
    <attribute name='filename'/>
    <attribute name='languagecode'/>
    <attribute name='ismanaged'/>
    <attribute name='modifiedon'/>
    <attribute name='modifiedby'/>
    <filter type='and'>
{filters}    </filter>
    <order attribute='name'/>
    <link-entity name='languagelocale' from='localeid' to='languagecode' link-type='outer' alias='l'>
      <attribute name='language'/>
    </link-entity>{solutionJoin}
  </entity>
</fetch>";
            var result = _orgServiceAsync.RetrieveMultiple(new FetchExpression(fetchXml));
            if (result.Entities.Count == 0)
            {
                var emptyResult = new ManageReportResult { Action = "list", TotalCount = 0, SolutionName = resolvedSolutionName };
                return Success("0 reports found.", emptyResult);
            }
            var entries = result.Entities.Select(MapEntry).ToList();
            var structured = new ManageReportResult
            {
                Action = "list",
                TotalCount = entries.Count,
                Reports = entries,
                SolutionName = resolvedSolutionName
            };
            var countWord = entries.Count == 1 ? "report" : "reports";
            return Success($"{entries.Count} {countWord} found.", structured);
        }

        private async Task<CallToolResult> HandleDeleteAsync(string reportId, string workspaceFolder, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(reportId))
                return Error("report_id is required for 'delete'.", DiscoverReportsHint);

            var progress = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(progress, 10, $"Resolving report '{reportId.Trim()}'...", cancellationToken).ConfigureAwait(false);

            var resolved = ResolveReportIdInput(reportId);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], DiscoverReportsHint);

            var id = resolved.Id.Value;
            var existing = RetrieveById(id, new ColumnSet(
                "reportid", "name", "filename", "languagecode", "ismanaged", "iscustomreport",
                "reporttypecode", "description", "bodytext", "parentreportid", "defaultfilter",
                "modifiedby", "modifiedon"));
            if (existing == null)
                return Error($"Report '{reportId}' not found.", DiscoverReportsHint);

            var entry = MapEntry(existing);
            var reportName = entry.Name ?? id.ToString("D");
            var isManaged = existing.GetAttributeValue<bool?>("ismanaged");
            if (isManaged != false)
                return Error($"Report '{reportName}' ({id:D}) is managed (or ismanaged could not be verified as unmanaged) and cannot be deleted.");

            var childQuery = new QueryExpression("report")
            {
                ColumnSet = new ColumnSet("reportid", "name", "filename"),
                TopCount = 10
            };
            childQuery.Criteria.AddCondition("parentreportid", ConditionOperator.Equal, id);
            var childReports = _orgServiceAsync.RetrieveMultiple(childQuery)?.Entities?.ToList() ?? [];
            if (childReports.Count > 0)
            {
                var childNames = string.Join(", ", childReports.Take(5).Select(c => c.GetAttributeValue<string>("name") ?? c.Id.ToString("D")));
                return Error(
                    $"Report '{reportName}' ({id:D}) cannot be deleted because {childReports.Count} child sub-report(s) still reference it ({childNames}).",
                    "Delete or reparent the child sub-reports first, then retry report delete.");
            }

            await McpDeletePipeline.ReportStageAsync(progress, 30, $"Checking deletion dependencies for report '{reportName}'...", cancellationToken).ConfigureAwait(false);

            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(_orgServiceAsync, 31, id);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError($"Report '{reportName}' ({id:D})", depCheck);

            var bodyText = existing.GetAttributeValue<string>("bodytext") ?? "";
            entry.Description = NullIfEmpty(existing.GetAttributeValue<string>("description"));
            entry.BodyTextSize = bodyText.Length;

            if (_options.DryRun || _context.MutationsBlocked)
            {
                return DryRun(
                    $"Would DELETE SSRS report '{reportName}' ({id:D}, file='{entry.FileName ?? "(none)"}', RDL={bodyText.Length:N0} chars). Dependencies: 0 blocker(s).",
                    new ManageReportResult
                    {
                        Action = "delete",
                        Status = "not_executed",
                        TotalCount = 1,
                        Reports = [entry]
                    });
            }

            await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting confirmation to delete report '{reportName}'...", cancellationToken).ConfigureAwait(false);

            var envName = string.IsNullOrWhiteSpace(_envFolder) ? "default" : _envFolder;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser,
                _context.BypassElicitation,
                $"Delete report \"{reportName}\" in {envName}?\n" +
                "Backup saved automatically. Cannot be undone.",
                "confirmDeleteReport",
                "Yes, delete report",
                $"Deleting SSRS report '{reportName}'",
                cancelledResult: new ManageReportResult
                {
                    Action = "delete",
                    Status = "not_confirmed",
                    TotalCount = 1,
                    Reports = [entry]
                },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup (.rdl + .meta.json) of report '{reportName}'...", cancellationToken).ConfigureAwait(false);

            var reportEntities = TryReadReportChildStrings("reportentity", "objecttypecode", id);
            var reportCategories = TryReadReportChildInts("reportcategory", "categorycode", id);
            var reportVisibilities = TryReadReportChildInts("reportvisibility", "visibilitycode", id);
            var currentHost = McpUndoPipeline.ResolveHost(_orgServiceAsync, _connectionInfo?.ConnectedOrgUri?.Host);

            var (contentPath, metaPath) = McpDeletePipeline.SaveBinaryBackup(
                workspaceFolder,
                _envFolder,
                currentHost,
                tool: "manage_assets",
                resourceFolder: "report",
                action: "delete",
                objectId: id,
                objectName: reportName,
                undoSupported: true,
                contentExtension: ".rdl",
                contentBytes: Encoding.UTF8.GetBytes(bodyText),
                metadata: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    reportId = id,
                    name = reportName,
                    fileName = entry.FileName,
                    languageCode = entry.LanguageCode,
                    description = entry.Description,
                    isManaged,
                    isCustomReport = existing.GetAttributeValue<bool?>("iscustomreport"),
                    reportTypeCode = existing.GetAttributeValue<OptionSetValue>("reporttypecode")?.Value,
                    parentReportId = existing.GetAttributeValue<EntityReference>("parentreportid")?.Id,
                    defaultFilter = existing.GetAttributeValue<string>("defaultfilter"),
                    bodyTextLength = bodyText.Length,
                    reportEntities,
                    reportCategories,
                    reportVisibilities
                });

            await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting report '{reportName}' from Dataverse...", cancellationToken).ConfigureAwait(false);

            using (progress.StartHeartbeat($"Deleting report '{reportName}'", 85, 100))
            {
                DataverseMutationExecutor.Delete(_context, _orgServiceAsync, "report", id);
            }

            await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted report '{reportName}'.", cancellationToken).ConfigureAwait(false);

            return Success(
                $"Deleted SSRS report '{reportName}' ({id:D}). Backup: {contentPath} (metadata: {metaPath})",
                new ManageReportResult
                {
                    Action = "delete",
                    Status = "deleted",
                    TotalCount = 1,
                    Reports = [entry],
                    BackupPath = contentPath,
                    MetaBackupPath = metaPath
                });
        }

        private CallToolResult HandleUndo(string backupPathInput, string solutionName, string workspaceFolder)
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgServiceAsync, _connectionInfo?.ConnectedOrgUri?.Host);
            if (!string.IsNullOrWhiteSpace(backupPathInput) &&
                backupPathInput.Trim().EndsWith(".report.json", StringComparison.OrdinalIgnoreCase))
            {
                return HandleUndoServerUpdate(backupPathInput, workspaceFolder, currentHost);
            }

            var (loaded, loadError) = McpUndoPipeline.LoadBinaryEnvelope(
                backupPathInput,
                workspaceFolder,
                expectedResource: "report",
                currentEnvironmentHost: currentHost,
                defaultContentExtension: ".rdl");
            if (loadError != null || loaded == null)
                return loadError!;

            if (string.Equals(loaded.Envelope.Action, "update_dataset", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(loaded.Envelope.Action, "delete_dataset", StringComparison.OrdinalIgnoreCase))
                return HandleUndoLocalDataset(loaded);

            var data = loaded.Envelope.Data;
            var backupId = McpUndoPipeline.GetGuid(data, "reportId") ?? Guid.Empty;
            var reportName = McpUndoPipeline.GetString(data, "name") ?? "Restored Report";
            var fileName = McpUndoPipeline.GetString(data, "fileName") ?? (FileColumnTransferHelper.SanitizeFolderName(reportName) + ".rdl");
            var languageCode = McpUndoPipeline.GetInt(data, "languageCode") ?? 1033;
            var description = McpUndoPipeline.GetString(data, "description");
            var reportTypeCode = McpUndoPipeline.GetInt(data, "reportTypeCode") ?? 1;
            var parentReportId = McpUndoPipeline.GetGuid(data, "parentReportId");
            var defaultFilter = McpUndoPipeline.GetString(data, "defaultFilter");
            var bodyText = Encoding.UTF8.GetString(loaded.ContentBytes);

            string resolvedSolution = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(_orgServiceAsync, solutionName.Trim(), requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return Error(sol.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid unmanaged solution names.");
                resolvedSolution = sol.UniqueName;
            }

            if (_options.DryRun || _context.MutationsBlocked)
                return DryRun(
                    $"Would UNDO delete (re-create) SSRS report '{reportName}' ({backupId:D}, file='{fileName}', RDL={bodyText.Length:N0} chars) from '{loaded.ResolvedMetaPath}'.",
                    new ManageReportResult
                    {
                        Action = "undo",
                        Status = "not_executed",
                        TotalCount = 1,
                        BackupPath = loaded.ResolvedContentPath,
                        MetaBackupPath = loaded.ResolvedMetaPath,
                        SolutionName = resolvedSolution,
                        Reports = [new ReportEntry { ReportId = backupId.ToString(), Name = reportName, FileName = fileName, LanguageCode = languageCode, BodyTextSize = bodyText.Length }]
                    });

            var entity = new Entity("report")
            {
                ["name"] = reportName,
                ["filename"] = fileName,
                ["languagecode"] = languageCode,
                ["reporttypecode"] = new OptionSetValue(reportTypeCode),
                ["bodytext"] = bodyText
            };
            if (!string.IsNullOrEmpty(description)) entity["description"] = description;
            if (!string.IsNullOrEmpty(defaultFilter)) entity["defaultfilter"] = defaultFilter;
            if (parentReportId.HasValue && parentReportId.Value != Guid.Empty)
                entity["parentreportid"] = new EntityReference("report", parentReportId.Value);

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                _context, _orgServiceAsync, entity, backupId,
                out var reusedOriginalGuid, out var fallbackWarning);

            var reportRef = new EntityReference("report", createdId);
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "reportEntities", out var reEl) && reEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in reEl.EnumerateArray())
                {
                    var otc = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                    if (string.IsNullOrWhiteSpace(otc)) continue;
                    try { DataverseMutationExecutor.Create(_context, _orgServiceAsync, new Entity("reportentity") { ["reportid"] = reportRef, ["objecttypecode"] = otc }); } catch { }
                }
            }
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "reportCategories", out var rcEl) && rcEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in rcEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var cat)) continue;
                    try { DataverseMutationExecutor.Create(_context, _orgServiceAsync, new Entity("reportcategory") { ["reportid"] = reportRef, ["categorycode"] = new OptionSetValue(cat) }); } catch { }
                }
            }
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "reportVisibilities", out var rvEl) && rvEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in rvEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var vis)) continue;
                    try { DataverseMutationExecutor.Create(_context, _orgServiceAsync, new Entity("reportvisibility") { ["reportid"] = reportRef, ["visibilitycode"] = new OptionSetValue(vis) }); } catch { }
                }
            }

            bool? addedToSolution = null;
            string addMethod = null;
            string addWarning = null;
            if (!string.IsNullOrWhiteSpace(resolvedSolution))
            {
                var assoc = SolutionComponentCreateHelper.AddExistingComponent(_context, _orgServiceAsync, createdId, 31, resolvedSolution);
                addedToSolution = assoc.IsAddToSolution;
                addMethod = assoc.AddToSolutionMethod;
                addWarning = assoc.AddToSolutionWarning;
            }

            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdId:D}) preserved"
                : $"assigned NEW ID ({createdId:D}; original {backupId:D} fallback)";
            return Success(
                $"Undid delete — re-created SSRS report '{reportName}' ({guidSummary}, file='{fileName}') from '{loaded.ResolvedMetaPath}'." +
                (!string.IsNullOrWhiteSpace(fallbackWarning) ? $" {fallbackWarning}" : ""),
                new ManageReportResult
                {
                    Action = "undo",
                    Status = "undone",
                    TotalCount = 1,
                    BackupPath = loaded.ResolvedContentPath,
                    MetaBackupPath = loaded.ResolvedMetaPath,
                    SolutionName = resolvedSolution,
                    IsAddToSolution = addedToSolution,
                    AddToSolutionMethod = addMethod,
                    AddToSolutionWarning = addWarning,
                    Reports = [new ReportEntry { ReportId = createdId.ToString(), Name = reportName, FileName = fileName, LanguageCode = languageCode, BodyTextSize = bodyText.Length }]
                });
        }

        private CallToolResult HandleUndoServerUpdate(string backupPathInput, string workspaceFolder, string currentHost)
        {
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                workspaceFolder,
                expectedResource: "report",
                currentEnvironmentHost: currentHost);
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var reportId = McpUndoPipeline.GetGuid(data, "reportId") ?? Guid.Empty;
            if (reportId == Guid.Empty)
                return Error("Report update backup is missing a valid reportId.");

            var reportName = McpUndoPipeline.GetString(data, "name") ?? reportId.ToString("D");
            var fileName = McpUndoPipeline.GetString(data, "fileName");
            var languageCode = McpUndoPipeline.GetInt(data, "languageCode");
            var description = McpUndoPipeline.GetString(data, "description");
            var defaultFilter = McpUndoPipeline.GetString(data, "defaultFilter");
            var bodyText = McpUndoPipeline.GetString(data, "bodyText");
            var hasParentReportId = McpUndoPipeline.TryGetPropertyIgnoreCase(data, "parentReportId", out _);
            var parentReportId = McpUndoPipeline.GetGuid(data, "parentReportId");
            var parentReportName = McpUndoPipeline.GetString(data, "parentReportName");
            var restoredParentIdStr = parentReportId.HasValue && parentReportId.Value != Guid.Empty ? parentReportId.Value.ToString() : null;

            if (_options.DryRun || _context.MutationsBlocked)
                return DryRun(
                    $"Would UNDO update on SSRS report '{reportName}' ({reportId:D}) from '{loaded.ResolvedPath}'.",
                    new ManageReportResult
                    {
                        Action = "undo",
                        Status = "not_executed",
                        TotalCount = 1,
                        BackupPath = loaded.ResolvedPath,
                        ParentReportId = restoredParentIdStr,
                        ParentReportName = parentReportName,
                        Reports = [new ReportEntry { ReportId = reportId.ToString(), Name = reportName, FileName = fileName, LanguageCode = languageCode, BodyTextSize = bodyText?.Length, ParentReportId = restoredParentIdStr, ParentReportName = parentReportName }]
                    });

            var update = new Entity("report", reportId);
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "name", out _)) update["name"] = reportName;
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "fileName", out _)) update["filename"] = fileName;
            if (languageCode.HasValue) update["languagecode"] = languageCode.Value;
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "description", out _)) update["description"] = description;
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "defaultFilter", out _)) update["defaultfilter"] = defaultFilter;
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "bodyText", out _)) update["bodytext"] = bodyText;
            if (hasParentReportId)
                update["parentreportid"] = parentReportId.HasValue && parentReportId.Value != Guid.Empty
                    ? new EntityReference("report", parentReportId.Value)
                    : null;

            DataverseMutationExecutor.Update(_context, _orgServiceAsync, update);

            return Success(
                $"Undid update on SSRS report '{reportName}' ({reportId:D}) from '{loaded.ResolvedPath}'.",
                new ManageReportResult
                {
                    Action = "undo",
                    Status = "undone",
                    TotalCount = 1,
                    BackupPath = loaded.ResolvedPath,
                    ParentReportId = restoredParentIdStr,
                    ParentReportName = parentReportName,
                    Reports = [new ReportEntry { ReportId = reportId.ToString(), Name = reportName, FileName = fileName, LanguageCode = languageCode, BodyTextSize = bodyText?.Length, ParentReportId = restoredParentIdStr, ParentReportName = parentReportName }]
                });
        }

        private CallToolResult HandleUndoLocalDataset(LoadedBinaryBackup loaded)
        {
            var data = loaded.Envelope.Data;
            var targetPath = McpUndoPipeline.GetString(data, "targetPath");
            var datasetName = McpUndoPipeline.GetString(data, "datasetName");
            if (string.IsNullOrWhiteSpace(targetPath))
                return Error("Report dataset backup is missing 'targetPath' in metadata.");

            var contentText = Encoding.UTF8.GetString(loaded.ContentBytes);
            if (_options.DryRun || _context.MutationsBlocked)
                return DryRun(
                    $"Would UNDO local RDL dataset edit ('{datasetName ?? "unknown"}') by restoring '{targetPath}' from '{loaded.ResolvedContentPath}'.",
                    new ManageReportResult
                    {
                        Action = "undo",
                        Status = "not_executed",
                        TotalCount = 1,
                        DatasetName = datasetName,
                        SavedPath = targetPath,
                        BackupPath = loaded.ResolvedContentPath,
                        MetaBackupPath = loaded.ResolvedMetaPath
                    });

            File.WriteAllText(targetPath, contentText, Encoding.UTF8);
            return Success(
                $"Undid local RDL dataset edit ('{datasetName ?? "unknown"}') — restored '{targetPath}' from '{loaded.ResolvedContentPath}'.",
                new ManageReportResult
                {
                    Action = "undo",
                    Status = "undone",
                    TotalCount = 1,
                    DatasetName = datasetName,
                    SavedPath = targetPath,
                    BackupPath = loaded.ResolvedContentPath,
                    MetaBackupPath = loaded.ResolvedMetaPath
                });
        }

        private string[] TryReadReportChildStrings(string entityName, string attributeName, Guid reportId)
        {
            try
            {
                var q = new QueryExpression(entityName) { ColumnSet = new ColumnSet(attributeName) };
                q.Criteria.AddCondition("reportid", ConditionOperator.Equal, reportId);
                return _orgServiceAsync.RetrieveMultiple(q)?.Entities?
                    .Select(e => e.GetAttributeValue<string>(attributeName))
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray() ?? [];
            }
            catch { return []; }
        }

        private int[] TryReadReportChildInts(string entityName, string attributeName, Guid reportId)
        {
            try
            {
                var q = new QueryExpression(entityName) { ColumnSet = new ColumnSet(attributeName) };
                q.Criteria.AddCondition("reportid", ConditionOperator.Equal, reportId);
                return _orgServiceAsync.RetrieveMultiple(q)?.Entities?
                    .Select(e => e.GetAttributeValue<OptionSetValue>(attributeName)?.Value)
                    .Where(v => v.HasValue)
                    .Select(v => v!.Value)
                    .Distinct()
                    .ToArray() ?? [];
            }
            catch { return []; }
        }

        private CallToolResult HandleDetail(string reportId)
        {
            if (string.IsNullOrWhiteSpace(reportId))
                return Error("report_id is required for 'detail'.",
                             "Use action='list' to find report IDs.");
            var resolved = ResolveReportIdInput(reportId);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], DiscoverReportsHint);
            var entity = RetrieveById(resolved.Id.Value, new ColumnSet(
                "reportid", "name", "filename", "languagecode", "ismanaged", "iscustomizable",
                "description", "bodytext", "parentreportid", "createdby", "createdon", "modifiedby", "modifiedon"));
            if (entity == null)
                return Error($"Report '{reportId}' not found.",
                             "Use action='list' to find valid report IDs.");
            var entry = MapEntry(entity);
            if (string.IsNullOrWhiteSpace(entry.Language) && entry.LanguageCode.HasValue)
            {
                var languageFetch = $@"<fetch top='1'>
  <entity name='languagelocale'>
    <attribute name='language'/>
    <filter>
      <condition attribute='localeid' operator='eq' value='{entry.LanguageCode.Value}'/>
    </filter>
  </entity>
</fetch>";
                var languageRows = _orgServiceAsync.RetrieveMultiple(new FetchExpression(languageFetch));
                entry.Language = languageRows.Entities.FirstOrDefault()?.GetAttributeValue<string>("language");
            }
            entry.Description = NullIfEmpty(entity.GetAttributeValue<string>("description"));
            entry.IsCustomizable = entity.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value;
            var bodyText = entity.GetAttributeValue<string>("bodytext") ?? "";
            entry.BodyTextSize = bodyText.Length;
            try
            {
                var doc = XDocument.Parse(bodyText);
                var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
                entry.DataSources = doc.Descendants(ns + "DataSource")
                    .Select(d => d.Attribute("Name")?.Value)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .ToList();
                entry.DataSets = doc.Descendants(ns + "DataSet")
                    .Select(d => d.Attribute("Name")?.Value)
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .ToList();
            }
            catch
            {
                // bodytext is not parseable XML — leave DataSources/DataSets null
            }
            var createdBy = entity.GetAttributeValue<EntityReference>("createdby");
            entry.CreatedBy = createdBy != null ? (createdBy.Name ?? createdBy.Id.ToString()) : null;
            entry.CreatedOn = entity.GetAttributeValue<DateTime?>("createdon")?.ToString("yyyy-MM-dd HH:mm:ss");
            entry.Visibility = ReportCategorizationHelper.FormatVisibilityCodes(
                TryReadReportChildInts("reportvisibility", "visibilitycode", resolved.Id.Value));
            entry.RelatedEntities = ReportCategorizationHelper.FormatRelatedEntities(
                TryReadReportChildStrings("reportentity", "objecttypecode", resolved.Id.Value));
            var detailCategoryCodes = TryReadReportChildInts("reportcategory", "categorycode", resolved.Id.Value)
                .OrderBy(c => c)
                .ToList();
            entry.CategoryCodes = detailCategoryCodes;
            entry.Categories = ReportCategoryAndSolutionHelper.FormatCategoryCodes(detailCategoryCodes);
            if (!string.IsNullOrEmpty(entry.ParentReportId) && string.IsNullOrWhiteSpace(entry.ParentReportName) && Guid.TryParse(entry.ParentReportId, out var detailParentGuid))
            {
                try { entry.ParentReportName = NullIfEmpty(RetrieveById(detailParentGuid, new ColumnSet("name"))?.GetAttributeValue<string>("name")); }
                catch { }
            }
            var detailLinks = TryReadReportLinks(resolved.Id.Value);
            entry.ReportLinks = detailLinks;
            var structured = new ManageReportResult
            {
                Action = "detail",
                TotalCount = 1,
                Reports = [entry]
            };
            return Success($"Report '{entry.Name}' ({entry.ReportId}), language {entry.Language} ({entry.LanguageCode}).", structured);
        }

        private async Task<CallToolResult> HandleCreate(string filePath, string name, string workspaceFolder, string outputFolder)
        {
            string bodyText;
            string createSource;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                bodyText = await DynamicsCrm.DevKit.Shared.Helper.ReadEmbeddedResourceAsync("DynamicsCrm.DevKit.Cli.Resources.ReportTemplate.rdl");
                if (string.IsNullOrEmpty(bodyText))
                    return Error("Embedded ReportTemplate.rdl resource not found.",
                                 "Rebuild the CLI — the resource is embedded from DynamicsCrm.DevKit.Shared/Resources/ReportTemplate.rdl.");
                bodyText = PrepareEmbeddedReportTemplate(bodyText);
                createSource = "embedded_template";
            }
            else
            {
                var resolvedPath = ResolveFilePath(filePath, workspaceFolder);
                if (!File.Exists(resolvedPath))
                    return Error($"File not found at path '{filePath}'.",
                                 "Provide a valid absolute or relative path to an .rdl file.");
                if (!resolvedPath.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                    return Error($"File '{filePath}' is not an .rdl report definition.",
                                 "Provide a file with the .rdl extension.");
                bodyText = await FileHelper.ReadAllTextAsync(resolvedPath);
                createSource = "file";
            }
            var reportName = !string.IsNullOrWhiteSpace(name)
                ? name.Trim()
                : (string.IsNullOrWhiteSpace(filePath) ? "Report Template" : Path.GetFileNameWithoutExtension(filePath.Trim()));
            var fileName = !string.IsNullOrWhiteSpace(filePath)
                ? Path.GetFileName(filePath.Trim())
                : (!string.IsNullOrWhiteSpace(name)
                    ? FileColumnTransferHelper.SanitizeFolderName(reportName) + ".rdl"
                    : "ReportTemplate.rdl");
            var useCustomOutputFolder = !string.IsNullOrWhiteSpace(outputFolder);
            var outputFolderPath = useCustomOutputFolder
                ? ResolveFilePath(outputFolder, workspaceFolder)
                : DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, _envFolder, "report");
            var savedFileName = FileColumnTransferHelper.SanitizeFolderName(reportName) + ".rdl";
            var outputPath = Path.Combine(outputFolderPath, savedFileName);
            if (File.Exists(outputPath))
                return Error($"Local report file '{outputPath}' already exists.",
                             "Choose a different report name or remove the existing local file before creating the report.");
            var dryRunRptproj = useCustomOutputFolder ? SyncSingleRptProj(outputFolderPath, savedFileName, dryRun: true) : (null, null);
            if (_options.DryRun)
                return DryRun($"Would CREATE local report file '{outputPath}' (source: {createSource}) — no Dataverse changes." +
                    RptprojSummarySuffix(dryRunRptproj), new ManageReportResult
                {
                    Action = "create",
                    Status = "not_executed",
                    TotalCount = 1,
                    Reports =
                    [
                        new ReportEntry
                        {
                            Name = reportName,
                            FileName = fileName,
                            BodyTextSize = bodyText.Length
                        }
                    ],
                    CreateMode = createSource,
                    RptprojPath = dryRunRptproj.RptProjPath,
                    RptprojStatus = dryRunRptproj.Status
                });
            Directory.CreateDirectory(outputFolderPath);
            if (createSource == "embedded_template")
                await File.WriteAllTextAsync(outputPath, bodyText, Utf8NoBom);
            else
                await FileHelper.ForceWriteAllTextAsync(outputPath, bodyText);
            var sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bodyText))).ToLowerInvariant();
            var rptproj = useCustomOutputFolder ? SyncSingleRptProj(outputFolderPath, savedFileName, dryRun: false) : (null, null);
            var summary = $"[Success] Created local report file '{outputPath}' (source: {createSource}) — no Dataverse changes; deploy it with the VSIX report dialog or the CLI." +
                RptprojSummarySuffix(rptproj);
            return Success(summary, new ManageReportResult
            {
                Action = "created",
                Status = "created_local",
                TotalCount = 1,
                Reports =
                [
                    new ReportEntry
                    {
                        Name = reportName,
                        FileName = fileName,
                        BodyTextSize = bodyText.Length
                    }
                ],
                CreateMode = createSource,
                SavedPath = outputPath,
                Sha256 = sha256,
                RptprojPath = rptproj.RptProjPath,
                RptprojStatus = rptproj.Status
            });
        }

        private async Task<CallToolResult> ValidateProvisionedLanguageAsync(string language, int languageCode)
        {
            var response = (RetrieveProvisionedLanguagesResponse)await _orgServiceAsync.ExecuteAsync(
                new RetrieveProvisionedLanguagesRequest());
            if (response.RetrieveProvisionedLanguages.Contains(languageCode))
                return null;

            var requestedLanguage = string.IsNullOrWhiteSpace(language) ? "organization base language" : $"'{language}'";
            return Error(
                $"Language {requestedLanguage} (LCID {languageCode}) is not installed in the organization.",
                "Install/provision this language in Dataverse, or choose a language already listed by the organization, then retry.");
        }

        private async Task<CallToolResult> HandleDatasetLocal(string action, string filePath,
            string datasetName, string fetchXmlOrViewName, string entityName, string workspaceFolder, bool prefilter)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return Error("file_path is required for dataset actions.",
                    "Provide the local .rdl path to edit; dataset actions never create or update a Dataverse report.");
            if (!filePath.Trim().EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                return Error($"File '{filePath}' is not an .rdl report definition.",
                    "Provide a local file with the .rdl extension.");

            var resolvedPath = ResolveFilePath(filePath, workspaceFolder);
            if (!File.Exists(resolvedPath))
                return Error($"File not found at path '{filePath}'.", "Provide a valid local .rdl path.");
            if (string.IsNullOrWhiteSpace(datasetName))
                return Error("dataset_name is required for dataset actions.",
                    "Provide the RDL dataset name to add, update, or delete.");
            var trimmedDatasetName = datasetName.Trim();
            if (!IsValidRdlName(trimmedDatasetName))
                return Error($"dataset_name '{trimmedDatasetName}' is not a valid simple RDL name.",
                    "Use letters, digits, and underscores, starting with a letter or underscore.");

            string bodyText;
            try
            {
                bodyText = await FileHelper.ReadAllTextAsync(resolvedPath);
            }
            catch (Exception ex)
            {
                return Error($"Could not read RDL file '{resolvedPath}': {ex.Message}",
                    "Ensure the file exists and is readable, then retry.");
            }

            XDocument document;
            try
            {
                document = XDocument.Parse(bodyText, LoadOptions.PreserveWhitespace);
            }
            catch (Exception ex)
            {
                return Error($"RDL file '{filePath}' is not well-formed XML: {ex.Message}",
                    "Fix the RDL XML in SSRS Designer, then retry.");
            }
            var reportRoot = document.Root;
            var reportNamespace = reportRoot?.GetDefaultNamespace();
            if (reportRoot == null || reportRoot.Name.LocalName != "Report" || reportNamespace == null)
                return Error($"File '{filePath}' is not a valid RDL report definition.",
                    "Provide an RDL file with a Report root and report-definition namespace.");

            var datasets = reportRoot.Element(reportNamespace + "DataSets");
            if (datasets == null)
                return Error("The RDL has no DataSets container.",
                    "Open the file in SSRS Designer or provide an RDL with a DataSets element.");
            if (!reportRoot.Elements(reportNamespace + "DataSources")
                .Elements(reportNamespace + "DataSource")
                .Any(d => string.Equals((string)d.Attribute("Name"), "Dynamics365", StringComparison.OrdinalIgnoreCase)))
                return Error("The RDL has no 'Dynamics365' data source.",
                    "Provide an RDL with the Dataverse MSCRMFETCH data source named 'Dynamics365'.");
            var existingDataset = datasets.Elements(reportNamespace + "DataSet")
                .FirstOrDefault(d => string.Equals((string)d.Attribute("Name"), trimmedDatasetName, StringComparison.OrdinalIgnoreCase));

            if (string.IsNullOrWhiteSpace(fetchXmlOrViewName))
                return Error($"fetchxml is required for '{action}'.",
                    "Provide FetchXML or a system view name; view names also require entity_name.");
            if (action == "add_dataset" && existingDataset != null)
                return Error($"Dataset '{trimmedDatasetName}' already exists in '{filePath}'.",
                    "Use action='update_dataset' or choose a different dataset_name.");
            if (action == "update_dataset" && existingDataset == null)
                return Error($"Dataset '{trimmedDatasetName}' was not found in '{filePath}'.",
                    "Use action='add_dataset' for a new dataset or provide an existing dataset_name.");

            var source = await ResolveSimpleDatasetSourceAsync(fetchXmlOrViewName, entityName);
            if (!source.IsSuccess)
                return Error(source.Error, source.Hint);

            List<XElement> fields;
            try
            {
                fields = await BuildDatasetFieldsAsync(source.Fetch, reportNamespace);
            }
            catch (InvalidOperationException ex)
            {
                return Error(ex.Message, "Fix the FetchXML projection and retry.");
            }
            var prefilteredFetch = EnsurePrefilter(reportRoot, source.Fetch, source.EntityLogicalName, reportNamespace, prefilter);
            var sourceDataSet = CreateRdlDataSetWithPrefilter(reportNamespace, prefilteredFetch, fields, prefilter);
            ApplyFetchParameters(reportRoot, sourceDataSet, source.Fetch, reportNamespace);
            List<string> removedPrefilters = null;
            if (existingDataset == null)
                datasets.Add(sourceDataSet);
            else
            {
                existingDataset.Element(reportNamespace + "Query")?.Remove();
                existingDataset.Element(reportNamespace + "Fields")?.Remove();
                existingDataset.Add(sourceDataSet.Element(reportNamespace + "Query"));
                existingDataset.Add(sourceDataSet.Element(reportNamespace + "Fields"));
                var cleaned = ReportDatasetService.CleanupOrphanedPrefilterArtifacts(reportRoot);
                if (cleaned.Count > 0)
                    removedPrefilters = cleaned;
            }
            return await SaveDatasetRdlAsync(document, resolvedPath, action, trimmedDatasetName,
                fields.Select(f => (string)f.Attribute("Name")).ToList(), source.Fetch.ToString(SaveOptions.DisableFormatting), workspaceFolder,
                removedPrefilters, bodyText);
        }

        private CallToolResult HandleListDatasetsLocal(string filePath, string workspaceFolder)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return Error("file_path is required for 'list_datasets'.", "Provide the local .rdl path to inspect.");
            if (!filePath.Trim().EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                return Error($"File '{filePath}' is not an .rdl report definition.", "Provide a local file with the .rdl extension.");

            var resolvedPath = ResolveFilePath(filePath, workspaceFolder);
            if (!File.Exists(resolvedPath))
                return Error($"File not found at path '{filePath}'.", "Provide a valid local .rdl path.");

            ReportDatasetService service;
            try
            {
                service = new ReportDatasetService(resolvedPath);
            }
            catch (Exception ex)
            {
                return Error($"Could not parse RDL file '{filePath}': {ex.Message}", "Fix the RDL XML in SSRS Designer, then retry.");
            }

            var datasets = service.List();
            var items = datasets.Select(d => new
            {
                name = d.Name,
                dataSourceName = d.DataSourceName,
                rootEntityName = d.RootEntityName,
                fieldCount = d.Fields.Count,
                fieldNames = d.Fields.Select(f => f.Name).ToList(),
                parameters = d.Parameters.Select(p => new
                {
                    fetchToken = p.FetchToken,
                    reportParameterName = p.ReportParameterName,
                    dataType = p.DataType,
                    isMultiValue = p.IsMultiValue
                }).ToList(),
                preFilterSummary = d.PreFilterSummary,
                referenceCount = d.ReferenceCount,
                referencePaths = d.ReferencePaths,
                warnings = d.Warnings.Count > 0 ? d.Warnings : null
            }).ToList();

            return Success($"Found {items.Count} dataset(s) in '{resolvedPath}'.", new ManageReportResult
            {
                Action = "list_datasets",
                Status = "ok",
                TotalCount = items.Count,
                SavedPath = resolvedPath,
                Datasets = items
            });
        }

        private async Task<CallToolResult> HandleValidateDatasetLocal(
            string filePath, string datasetName, string fetchXmlOrViewName, string entityName, string workspaceFolder)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return Error("file_path is required for 'validate_dataset'.", "Provide the local .rdl path.");
            if (!filePath.Trim().EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                return Error($"File '{filePath}' is not an .rdl report definition.", "Provide a local file with the .rdl extension.");

            var resolvedPath = ResolveFilePath(filePath, workspaceFolder);
            if (!File.Exists(resolvedPath))
                return Error($"File not found at path '{filePath}'.", "Provide a valid local .rdl path.");

            var trimmedDatasetName = datasetName?.Trim() ?? "";
            var effectiveFetch = fetchXmlOrViewName;
            if (string.IsNullOrWhiteSpace(effectiveFetch))
            {
                if (string.IsNullOrWhiteSpace(trimmedDatasetName))
                    return Error("fetchxml or dataset_name is required for 'validate_dataset'.",
                        "Provide payload.fetchxml (or omit it and provide payload.dataset_name to re-validate an existing dataset).");

                ReportDatasetService service;
                try { service = new ReportDatasetService(resolvedPath); }
                catch (Exception ex) { return Error($"Could not parse RDL file '{filePath}': {ex.Message}", "Fix the RDL XML and retry."); }

                var current = service.Get(trimmedDatasetName);
                if (current == null)
                    return Error($"Dataset '{trimmedDatasetName}' was not found in '{filePath}'.", "Use action='list_datasets' to inspect available datasets.");
                effectiveFetch = current.CommandText;
            }

            var source = await ResolveSimpleDatasetSourceAsync(effectiveFetch, entityName);
            if (!source.IsSuccess)
                return Error(source.Error, source.Hint);

            XNamespace reportNamespace;
            try
            {
                var doc = XDocument.Parse(await FileHelper.ReadAllTextAsync(resolvedPath), LoadOptions.PreserveWhitespace);
                reportNamespace = doc.Root?.GetDefaultNamespace() ?? XNamespace.None;
            }
            catch (Exception ex)
            {
                return Error($"RDL file '{filePath}' is not well-formed XML: {ex.Message}", "Fix the RDL XML and retry.");
            }

            List<XElement> fields;
            try { fields = await BuildDatasetFieldsAsync(source.Fetch, reportNamespace); }
            catch (InvalidOperationException ex) { return Error(ex.Message, "Fix the FetchXML projection and retry."); }

            var fieldNames = fields.Select(f => (string)f.Attribute("Name")).ToList();
            return Success($"Dataset FetchXML is valid for entity '{source.EntityLogicalName}' ({fieldNames.Count} field(s)).", new ManageReportResult
            {
                Action = "validate_dataset",
                Status = "valid",
                TotalCount = 1,
                DatasetName = string.IsNullOrWhiteSpace(trimmedDatasetName) ? null : trimmedDatasetName,
                FieldNames = fieldNames,
                SavedPath = resolvedPath
            });
        }

        private async Task<CallToolResult> HandleDeleteDatasetLocal(
            string filePath, string datasetName, bool force, string workspaceFolder)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return Error("file_path is required for 'delete_dataset'.",
                    "Provide the local .rdl path; delete_dataset never modifies Dataverse.");
            if (!filePath.Trim().EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                return Error($"File '{filePath}' is not an .rdl report definition.",
                    "Provide a local file with the .rdl extension.");

            var resolvedPath = ResolveFilePath(filePath, workspaceFolder);
            if (!File.Exists(resolvedPath))
                return Error($"File not found at path '{filePath}'.", "Provide a valid local .rdl path.");
            if (string.IsNullOrWhiteSpace(datasetName))
                return Error("dataset_name is required for 'delete_dataset'.",
                    "Provide the RDL dataset name to delete.");
            var trimmedDatasetName = datasetName.Trim();
            if (!IsValidRdlName(trimmedDatasetName))
                return Error($"dataset_name '{trimmedDatasetName}' is not a valid simple RDL name.",
                    "Use letters, digits, and underscores, starting with a letter or underscore.");

            string bodyText;
            try { bodyText = await FileHelper.ReadAllTextAsync(resolvedPath); }
            catch (Exception ex) { return Error($"Could not read RDL file '{resolvedPath}': {ex.Message}", "Ensure the file exists and is readable, then retry."); }

            ReportDatasetService service;
            try { service = new ReportDatasetService(resolvedPath); }
            catch (Exception ex) { return Error($"Could not parse RDL file '{filePath}': {ex.Message}", "Fix the RDL XML in SSRS Designer, then retry."); }

            var existingInfo = service.Get(trimmedDatasetName);
            if (existingInfo == null)
                return Error($"Dataset '{trimmedDatasetName}' was not found in '{filePath}'.",
                    "Use action='list_datasets' to inspect available datasets.");

            var references = service.FindReferences(trimmedDatasetName).ToList();
            if (references.Count > 0 && !force)
                return Error(
                    $"Dataset '{trimmedDatasetName}' is still referenced by {references.Count} element(s): {string.Join(", ", references)}.",
                    "Remove those references or pass payload.force=true to delete it anyway.");

            if (_options.DryRun)
                return DryRun(
                    $"Would DELETE local RDL dataset '{trimmedDatasetName}' from '{resolvedPath}'" +
                    (references.Count > 0 ? $" (force=true, {references.Count} reference(s))" : "") + " — no file written.",
                    new ManageReportResult
                    {
                        Action = "delete_dataset",
                        Status = "not_executed",
                        TotalCount = 1,
                        DatasetName = trimmedDatasetName,
                        SavedPath = resolvedPath,
                        References = references.Count > 0 ? references : null
                    });

            var document = XDocument.Parse(bodyText, LoadOptions.PreserveWhitespace);
            var reportRoot = document.Root;
            var ns = reportRoot.GetDefaultNamespace();
            var target = reportRoot.Element(ns + "DataSets")?.Elements(ns + "DataSet")
                .FirstOrDefault(d => string.Equals((string)d.Attribute("Name"), trimmedDatasetName, StringComparison.OrdinalIgnoreCase));
            if (target?.PreviousNode is XText prevText && string.IsNullOrWhiteSpace(prevText.Value))
                prevText.Remove();
            target?.Remove();

            var removedPrefilters = ReportDatasetService.CleanupOrphanedPrefilterArtifacts(reportRoot);

            var backupPath = ReportBackupHelper.SaveBackup(
                resolvedPath,
                trimmedDatasetName,
                workspaceFolder,
                _envFolder,
                McpUndoPipeline.ResolveHost(_orgServiceAsync, _connectionInfo?.ConnectedOrgUri?.Host),
                backupAction: "delete_dataset");

            var output = SerializeRdlDocument(document, bodyText, ensureDeclaration: false);
            await File.WriteAllTextAsync(resolvedPath, output, Utf8NoBom);

            var cleanupSuffix = removedPrefilters.Count > 0
                ? $" Cleaned orphaned pre-filter parameter(s): {string.Join(", ", removedPrefilters)}."
                : "";
            return Success(
                $"Deleted local RDL dataset '{trimmedDatasetName}' from '{resolvedPath}'.{cleanupSuffix}",
                new ManageReportResult
                {
                    Action = "delete_dataset",
                    Status = "deleted_local",
                    TotalCount = 1,
                    DatasetName = trimmedDatasetName,
                    SavedPath = resolvedPath,
                    BackupPath = backupPath,
                    Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(output))).ToLowerInvariant(),
                    References = references.Count > 0 ? references : null,
                    RemovedPrefilterParameters = removedPrefilters.Count > 0 ? removedPrefilters : null
                });
        }

        private async Task<(bool IsSuccess, string Error, string Hint, string EntityLogicalName, XDocument Fetch)> ResolveSimpleDatasetSourceAsync(
            string fetchXmlOrViewName, string entityName)
        {
            var input = fetchXmlOrViewName.Trim();
            XDocument fetch;
            string logicalName;
            if (input.StartsWith("<", StringComparison.Ordinal))
            {
                try { fetch = XDocument.Parse(input, LoadOptions.PreserveWhitespace); }
                catch (Exception ex) { return (false, $"fetchxml is not well-formed XML: {ex.Message}", "Fix the FetchXML and retry.", null, null); }
                if (fetch.Root?.Name.LocalName != "fetch")
                    return (false, "fetchxml must contain one <fetch> document.", "Provide FetchXML starting with <fetch>.", null, null);
                var entity = fetch.Root.Element("entity");
                logicalName = (string)entity?.Attribute("name");
                if (string.IsNullOrWhiteSpace(logicalName))
                    return (false, "fetchxml must contain one root entity with a name.", "Provide a valid FetchXML document.", null, null);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(entityName))
                    return (false, "entity_name is required when fetchxml is a system view name.", "Provide the entity display/logical name together with the system view name.", null, null);
                var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgServiceAsync, entityName.Trim(), "manage_assets(resource='report')");
                if (!entityResult.IsSuccess)
                    return (false, entityResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='tables') to resolve a valid entity name.", null, null);
                logicalName = entityResult.Value.LogicalName;
                var viewQuery = new QueryExpression("savedquery")
                {
                    ColumnSet = new ColumnSet("name", "fetchxml", "returnedtypecode"),
                    TopCount = 2
                };
                viewQuery.Criteria.AddCondition("name", ConditionOperator.Equal, input);
                viewQuery.Criteria.AddCondition("returnedtypecode", ConditionOperator.Equal, logicalName);
                var views = _orgServiceAsync.RetrieveMultiple(viewQuery).Entities;
                if (views.Count == 0)
                    return (false, $"System view '{input}' was not found for entity '{logicalName}'.", "Use a valid system view name; personal views are not supported.", null, null);
                if (views.Count > 1)
                    return (false, $"System view '{input}' is ambiguous for entity '{logicalName}'.", "Use a unique system view name.", null, null);
                try { fetch = XDocument.Parse(views[0].GetAttributeValue<string>("fetchxml") ?? ""); }
                catch (Exception ex) { return (false, $"System view '{input}' has invalid FetchXML: {ex.Message}", "Repair the system view FetchXML, then retry.", null, null); }
            }
            var rootEntity = fetch.Root.Elements().Where(e => e.Name.LocalName == "entity").ToList();
            if (rootEntity.Count != 1)
                return (false, "fetchxml must contain exactly one root entity.", "Provide one root <entity> in the FetchXML.", null, null);
            try { ValidateFetchEntityGraph(rootEntity[0], new HashSet<string>(StringComparer.OrdinalIgnoreCase)); }
            catch (InvalidOperationException ex) { return (false, ex.Message, "Fix the FetchXML entity/link aliases and retry.", null, null); }
            if (!string.IsNullOrWhiteSpace(entityName) && input.StartsWith("<", StringComparison.Ordinal))
            {
                var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgServiceAsync, entityName.Trim(), "manage_assets(resource='report')");
                if (!entityResult.IsSuccess || !string.Equals(entityResult.Value.LogicalName, logicalName, StringComparison.OrdinalIgnoreCase))
                    return (false, $"entity_name '{entityName}' does not match FetchXML entity '{logicalName}'.", "Use the matching entity display/logical name.", null, null);
            }
            var validationFetch = BuildFetchProbe(fetch);
            try { _orgServiceAsync.RetrieveMultiple(new FetchExpression(validationFetch.ToString(SaveOptions.DisableFormatting))); }
            catch (Exception ex) { return (false, $"FetchXML validation failed: {ex.Message}", "Fix the FetchXML or system view, then retry.", null, null); }
            return (true, null, null, logicalName, fetch);
        }

        private async Task<EntityMetadata> GetEntityMetadataAsync(string logicalName)
        {
            var response = (RetrieveEntityResponse)await _orgServiceAsync.ExecuteAsync(new RetrieveEntityRequest
            {
                LogicalName = logicalName,
                EntityFilters = EntityFilters.Attributes
            });
            return response.EntityMetadata;
        }

        private async Task<List<XElement>> BuildDatasetFieldsAsync(XDocument fetch, XNamespace reportNamespace)
        {
            var root = fetch?.Root?.Elements().SingleOrDefault(e => e.Name.LocalName == "entity")
                ?? throw new InvalidOperationException("fetchxml must contain exactly one root entity.");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fields = new List<XElement>();
            await AppendDatasetFieldsAsync(root, true, root.Attribute("name")?.Value, fields, names, reportNamespace,
                IsTrue((string)fetch.Root.Attribute("aggregate")));
            if (fetch.Root.Attribute("page") != null || fetch.Root.Attribute("count") != null)
            {
                AddDatasetFields(fields, names, reportNamespace, "PagingCookie", null, null, AttributeTypeCode.String);
                AddDatasetFields(fields, names, reportNamespace, "MoreRecords", null, null, AttributeTypeCode.Boolean);
            }
            if (fields.Count == 0)
                throw new InvalidOperationException("FetchXML must contain at least one attribute or all-attributes projection.");
            return fields;
        }

        private async Task AppendDatasetFieldsAsync(XElement entity, bool isRoot, string path,
            List<XElement> fields, ISet<string> names, XNamespace reportNamespace, bool aggregateFetch)
        {
            var logicalName = (string)entity.Attribute("name");
            if (string.IsNullOrWhiteSpace(logicalName))
                throw new InvalidOperationException("Every entity/link-entity requires a name.");
            var alias = (string)entity.Attribute("alias");
            var metadata = await GetEntityMetadataAsync(logicalName);
            if (metadata == null)
                throw new InvalidOperationException($"Entity '{logicalName}' metadata could not be resolved.");

            var attributes = entity.Elements().Where(e => e.Name.LocalName == "attribute").ToList();
            if (attributes.Count > 0)
            {
                foreach (var attribute in attributes)
                {
                    var attributeName = (string)attribute.Attribute("name");
                    if (string.IsNullOrWhiteSpace(attributeName))
                        throw new InvalidOperationException("Every <attribute> requires a name.");
                    var attributeMetadata = metadata.Attributes.FirstOrDefault(a =>
                        string.Equals(a.LogicalName, attributeName, StringComparison.OrdinalIgnoreCase));
                    if (attributeMetadata == null)
                        throw new InvalidOperationException($"Attribute '{attributeName}' was not found on entity '{logicalName}'.");
                    if (!IsSupportedReportAttribute(attributeMetadata))
                        throw new InvalidOperationException($"Attribute '{attributeName}' on entity '{logicalName}' is not supported by the SSRS fetch extension (MSCRMFETCH).");
                    var aggregate = (string)attribute.Attribute("aggregate");
                    var grouped = IsTrue((string)attribute.Attribute("groupby"));
                    if ((aggregateFetch || !string.IsNullOrWhiteSpace(aggregate) || grouped) &&
                        string.IsNullOrWhiteSpace((string)attribute.Attribute("alias")))
                        throw new InvalidOperationException($"Aggregate/grouped attribute '{attributeName}' requires an explicit alias.");
                    var integerOverride = !string.IsNullOrWhiteSpace(aggregate) &&
                        (aggregate.Equals("count", StringComparison.OrdinalIgnoreCase) || aggregate.Equals("countcolumn", StringComparison.OrdinalIgnoreCase));
                    integerOverride = integerOverride || grouped && attributeMetadata.AttributeType == AttributeTypeCode.DateTime && attribute.Attribute("dategrouping") != null;
                    var baseName = (string)attribute.Attribute("alias");
                    if (string.IsNullOrWhiteSpace(baseName)) baseName = isRoot ? attributeName : alias + "." + attributeName;
                    AddDatasetFields(fields, names, reportNamespace, NormalizeFieldName(baseName), attributeName, path,
                        integerOverride ? AttributeTypeCode.Integer : attributeMetadata.AttributeType);
                }
            }
            else if (entity.Elements().Any(e => e.Name.LocalName == "all-attributes"))
            {
                foreach (var attributeMetadata in metadata.Attributes.Where(a => a.IsValidForRead != false && a.AttributeOf == null))
                {
                    if (!IsSupportedReportAttribute(attributeMetadata))
                        throw new InvalidOperationException($"Attribute '{attributeMetadata.LogicalName}' on entity '{logicalName}' is not supported by the SSRS fetch extension (MSCRMFETCH).");
                    var baseName = isRoot ? attributeMetadata.LogicalName : alias + "." + attributeMetadata.LogicalName;
                    AddDatasetFields(fields, names, reportNamespace, NormalizeFieldName(baseName), attributeMetadata.LogicalName, path, attributeMetadata.AttributeType);
                }
            }

            foreach (var link in GetOwnedLinks(entity))
            {
                var childName = (string)link.Attribute("name");
                var childAlias = (string)link.Attribute("alias");
                await AppendDatasetFieldsAsync(link, false,
                    path + "/" + childName + "[" + childAlias + "]", fields, names, reportNamespace, aggregateFetch);
            }
        }

        private static void AddDatasetFields(List<XElement> fields, ISet<string> names, XNamespace reportNamespace, string fieldName,
            string sourceAttribute, string sourcePath, AttributeTypeCode? type)
        {
            foreach (var field in CreateRdlFields(reportNamespace, fieldName, type))
            {
                var generatedName = (string)field.Attribute("Name");
                if (!names.Add(generatedName))
                    throw new InvalidOperationException($"Duplicate generated RDL field '{generatedName}'. Add explicit FetchXML aliases.");
                fields.Add(field);
            }
        }

        private static bool IsSupportedReportAttribute(AttributeMetadata metadata) =>
            !IsUnsupportedReportAttribute(metadata) && metadata.AttributeType.HasValue &&
            new[] { AttributeTypeCode.BigInt, AttributeTypeCode.Boolean, AttributeTypeCode.Customer, AttributeTypeCode.DateTime,
                AttributeTypeCode.Decimal, AttributeTypeCode.Double, AttributeTypeCode.EntityName, AttributeTypeCode.Integer,
                AttributeTypeCode.Lookup, AttributeTypeCode.Memo, AttributeTypeCode.Money, AttributeTypeCode.Owner,
                AttributeTypeCode.Picklist, AttributeTypeCode.State, AttributeTypeCode.Status, AttributeTypeCode.String,
                AttributeTypeCode.Uniqueidentifier }.Contains(metadata.AttributeType.Value);

        private static IEnumerable<XElement> GetOwnedLinks(XElement entity) =>
            entity.Descendants().Where(x => x.Name.LocalName == "link-entity")
                .Where(x => x.Ancestors().FirstOrDefault(a => a.Name.LocalName == "entity" || a.Name.LocalName == "link-entity") == entity);

        private static bool IsTrue(string value) =>
            string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";

        private static string NormalizeFieldName(string name) =>
            Regex.Replace(name ?? string.Empty, "[^A-Za-z0-9_]", "_");

        private static void ValidateFetchEntityGraph(XElement entity, ISet<string> aliases)
        {
            var name = (string)entity.Attribute("name");
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Every entity/link-entity requires a name.");
            var alias = (string)entity.Attribute("alias");
            if (entity.Name.LocalName == "link-entity" && string.IsNullOrWhiteSpace(alias))
                throw new InvalidOperationException($"link-entity '{name}' is missing alias; add an explicit alias.");
            if (!string.IsNullOrWhiteSpace(alias) && !aliases.Add(alias))
                throw new InvalidOperationException($"Duplicate entity alias '{alias}'.");
            foreach (var link in GetOwnedLinks(entity)) ValidateFetchEntityGraph(link, aliases);
        }

        private static XDocument BuildFetchProbe(XDocument source)
        {
            var clone = new XDocument(source);
            foreach (var filter in clone.Descendants().Where(x => x.Name.LocalName == "filter").ToList()) filter.Remove();
            foreach (var name in new[] { "page", "count", "paging-cookie", "returntotalrecordcount" }) clone.Root?.Attribute(name)?.Remove();
            if (IsTrue((string)clone.Root?.Attribute("aggregate"))) clone.Root?.Attribute("top")?.Remove();
            else clone.Root?.SetAttributeValue("top", "1");
            foreach (var entity in clone.Descendants().Where(x => x.Name.LocalName == "entity" || x.Name.LocalName == "link-entity"))
            {
                entity.Attribute("enableprefiltering")?.Remove();
                entity.Attribute("prefilterparametername")?.Remove();
            }
            return clone;
        }

        private static void ApplyFetchParameters(XElement reportRoot, XElement dataSet, XDocument fetch, XNamespace reportNamespace)
        {
            var query = dataSet.Element(reportNamespace + "Query");
            if (query == null) return;
            var commandText = query.Element(reportNamespace + "CommandText");
            var queryParameters = query.Element(reportNamespace + "QueryParameters");
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var condition in fetch.Descendants().Where(x => x.Name.LocalName == "condition"))
            {
                AddParameterToken(tokens, (string)condition.Attribute("value"));
                foreach (var value in condition.Elements().Where(x => x.Name.LocalName == "value"))
                    AddParameterToken(tokens, value.Value.Trim());
            }
            foreach (var attribute in new[] { "page", "count", "paging-cookie" })
                AddParameterToken(tokens, (string)fetch.Root?.Attribute(attribute));

            foreach (var token in tokens)
            {
                var name = token.TrimStart('@');
                queryParameters ??= new XElement(reportNamespace + "QueryParameters");
                if (query.Element(reportNamespace + "QueryParameters") == null) query.Add(queryParameters);
                if (!queryParameters.Elements(reportNamespace + "QueryParameter")
                    .Any(p => string.Equals((string)p.Attribute("Name"), token, StringComparison.OrdinalIgnoreCase)))
                    queryParameters.Add(new XElement(reportNamespace + "QueryParameter",
                        new XAttribute("Name", token),
                        new XElement(reportNamespace + "Value", $"=Parameters!{name}.Value")));
                EnsureReportParameter(reportRoot, reportNamespace, name);
            }
        }

        private static void AddParameterToken(ISet<string> tokens, string value)
        {
            if (Regex.IsMatch(value ?? string.Empty, @"^@[A-Za-z_][A-Za-z0-9_]*$")) tokens.Add(value);
        }

        private static void EnsureReportParameter(XElement reportRoot, XNamespace ns, string name)
        {
            var parameters = reportRoot.Element(ns + "ReportParameters");
            if (parameters == null)
            {
                parameters = new XElement(ns + "ReportParameters");
                reportRoot.Add(parameters);
            }
            if (!parameters.Elements(ns + "ReportParameter").Any(p =>
                string.Equals((string)p.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase)))
                parameters.Add(new XElement(ns + "ReportParameter",
                    new XAttribute("Name", name),
                    new XElement(ns + "DataType", "String"),
                    new XElement(ns + "Prompt", name)));
            EnsureReportParameterLayoutCell(reportRoot, ns, name);
        }

        private static XElement CreateRdlDataSet(XNamespace ns, XDocument fetch, List<XElement> fields)
            => CreateRdlDataSetWithPrefilter(ns, fetch, fields, true);

        private static XElement CreateRdlDataSetWithPrefilter(XNamespace ns, XDocument fetch, List<XElement> fields, bool prefilter)
        {
            var dataSourceName = "Dynamics365";
            var rootEntity = fetch.Root?.Element("entity");
            var logicalName = (string)rootEntity?.Attribute("name") ?? "entity";
            var prefilterParameter = "CRM_Filtered" + char.ToUpperInvariant(logicalName[0]) + logicalName.Substring(1);
            return new XElement(ns + "DataSet",
                new XAttribute("Name", "__DATASET_NAME__"),
                new XElement(ns + "Query",
                    new XElement(ns + "DataSourceName", dataSourceName),
                    prefilter ? new XElement(ns + "QueryParameters",
                        new XElement(ns + "QueryParameter",
                            new XAttribute("Name", prefilterParameter),
                            new XElement(ns + "Value", $"=Parameters!{prefilterParameter}.Value"))) : null,
                    new XElement(ns + "CommandText", fetch.ToString(SaveOptions.DisableFormatting))),
                new XElement(ns + "Fields", fields));
        }

        private static XDocument EnsurePrefilter(XElement reportRoot, XDocument sourceFetch, string entityLogicalName, XNamespace reportNamespace, bool enabled = true)
        {
            var fetch = new XDocument(new XElement(sourceFetch.Root));
            var rootEntity = fetch.Root?.Element("entity");
            if (rootEntity == null || string.IsNullOrWhiteSpace(entityLogicalName))
                return fetch;

            var logicalName = entityLogicalName.Trim().ToLowerInvariant();
            var parameterName = "CRM_Filtered" + char.ToUpperInvariant(logicalName[0]) + logicalName.Substring(1);
            // MCP intentionally supports the root pre-filter switch only. Strip any
            // link-entity pre-filter attributes supplied by a view or caller.
            foreach (var link in fetch.Descendants("link-entity"))
            {
                link.Attribute("enableprefiltering")?.Remove();
                link.Attribute("prefilterparametername")?.Remove();
            }
            if (!enabled)
            {
                rootEntity.Attribute("enableprefiltering")?.Remove();
                rootEntity.Attribute("prefilterparametername")?.Remove();
                return fetch;
            }
            rootEntity.SetAttributeValue("enableprefiltering", "1");
            rootEntity.SetAttributeValue("prefilterparametername", parameterName);

            // No <filter> here: a generated condition on the primary id breaks the Edit Filter
            // dialog when the id attribute is not valid for Advanced Find (all-attributes is
            // valid in the default filter fetch — only CommandText requires explicit attributes).
            var defaultFetch = new XDocument(new XElement("fetch",
                new XAttribute("version", "1.0"),
                new XAttribute("output-format", "xml-platform"),
                new XAttribute("mapping", "logical"),
                new XAttribute("distinct", "false"),
                new XElement("entity", new XAttribute("name", logicalName),
                    new XElement("all-attributes"))));

            var reportParameters = reportRoot.Element(reportNamespace + "ReportParameters");
            if (reportParameters == null)
            {
                reportParameters = new XElement(reportNamespace + "ReportParameters");
                reportRoot.Add(reportParameters);
            }
            if (!reportParameters.Elements(reportNamespace + "ReportParameter")
                .Any(p => string.Equals((string)p.Attribute("Name"), parameterName, StringComparison.OrdinalIgnoreCase)))
            {
                reportParameters.Add(new XElement(reportNamespace + "ReportParameter",
                    new XAttribute("Name", parameterName),
                    new XElement(reportNamespace + "DataType", "String"),
                    new XElement(reportNamespace + "DefaultValue", new XElement(reportNamespace + "Values", new XElement(reportNamespace + "Value", defaultFetch.ToString(SaveOptions.DisableFormatting)))),
                    new XElement(reportNamespace + "Prompt", parameterName),
                    new XElement(reportNamespace + "Hidden", "true")));
            }
            EnsureReportParameterLayoutCell(reportRoot, reportNamespace, parameterName);

            var customProperties = reportRoot.Element(reportNamespace + "CustomProperties");
            if (customProperties == null)
            {
                customProperties = new XElement(reportNamespace + "CustomProperties");
                reportRoot.Add(customProperties);
            }
            var custom = customProperties.Elements(reportNamespace + "CustomProperty")
                .FirstOrDefault(p => string.Equals((string)p.Element(reportNamespace + "Name"), "Custom", StringComparison.OrdinalIgnoreCase));
            if (custom == null)
            {
                custom = new XElement(reportNamespace + "CustomProperty",
                    new XElement(reportNamespace + "Name", "Custom"),
                    new XElement(reportNamespace + "Value"));
                customProperties.Add(custom);
            }
            var customValue = custom.Element(reportNamespace + "Value");
            var reportFilter = new XElement("ReportFilter");
            if (customValue != null && !string.IsNullOrWhiteSpace(customValue.Value))
            {
                try
                {
                    var crm = XDocument.Parse(customValue.Value);
                    var existingFilter = crm.Root?.Value;
                    if (!string.IsNullOrWhiteSpace(existingFilter))
                    {
                        var parsedFilter = XDocument.Parse(existingFilter).Root;
                        if (parsedFilter != null) reportFilter.Add(parsedFilter.Elements());
                    }
                }
                catch (XmlException) { }
            }
            if (!reportFilter.Elements("ReportEntity").Any(e => string.Equals((string)e.Attribute("paramname"), parameterName, StringComparison.OrdinalIgnoreCase)))
            {
                reportFilter.Add(new XElement("ReportEntity",
                    new XAttribute("paramname", parameterName),
                    new XAttribute("displayname", logicalName),
                    new XAttribute("donotconvert", "1"),
                    new XText(defaultFetch.ToString(SaveOptions.DisableFormatting))));
            }
            var crmValue = new XElement(XNamespace.Get("mscrm") + "MSCRM", new XText(reportFilter.ToString(SaveOptions.DisableFormatting)));
            if (customValue != null)
                customValue.ReplaceWith(new XElement(reportNamespace + "Value", crmValue.ToString(SaveOptions.DisableFormatting)));
            return fetch;
        }

        private static void EnsureReportParameterLayoutCell(XElement reportRoot, XNamespace reportNamespace, string parameterName)
        {
            var layout = reportRoot.Element(reportNamespace + "ReportParametersLayout");
            if (layout == null)
            {
                layout = new XElement(reportNamespace + "ReportParametersLayout",
                    new XElement(reportNamespace + "GridLayoutDefinition",
                        new XElement(reportNamespace + "NumberOfColumns", "1"),
                        new XElement(reportNamespace + "NumberOfRows", "1"),
                        new XElement(reportNamespace + "CellDefinitions")));
                reportRoot.Add(layout);
            }

            var grid = layout.Element(reportNamespace + "GridLayoutDefinition");
            var definitions = grid?.Element(reportNamespace + "CellDefinitions");
            if (grid == null || definitions == null || definitions.Elements(reportNamespace + "CellDefinition")
                .Any(c => string.Equals((string)c.Element(reportNamespace + "ParameterName"), parameterName, StringComparison.OrdinalIgnoreCase)))
                return;

            var columnsElement = grid.Element(reportNamespace + "NumberOfColumns");
            var rowsElement = grid.Element(reportNamespace + "NumberOfRows");
            var columns = int.TryParse(columnsElement?.Value, out var parsedColumns) && parsedColumns > 0 ? parsedColumns : 1;
            var rows = int.TryParse(rowsElement?.Value, out var parsedRows) && parsedRows > 0 ? parsedRows : 1;
            var used = definitions.Elements(reportNamespace + "CellDefinition")
                .Select(c => ((string)c.Element(reportNamespace + "ColumnIndex"), (string)c.Element(reportNamespace + "RowIndex")))
                .Where(p => int.TryParse(p.Item1, out _) && int.TryParse(p.Item2, out _))
                .Select(p => (Column: int.Parse(p.Item1), Row: int.Parse(p.Item2)))
                .ToHashSet();

            var row = 0;
            var column = 0;
            while (used.Contains((column, row)))
            {
                column++;
                if (column >= columns) { column = 0; row++; }
            }
            if (row >= rows)
            {
                rows = row + 1;
                rowsElement.Value = rows.ToString(CultureInfo.InvariantCulture);
            }
            definitions.Add(new XElement(reportNamespace + "CellDefinition",
                new XElement(reportNamespace + "ColumnIndex", column),
                new XElement(reportNamespace + "RowIndex", row),
                new XElement(reportNamespace + "ParameterName", parameterName)));
        }

        private static XElement CreateRdlField(XNamespace ns, string fieldName, string typeName) =>
            new XElement(ns + "Field", new XAttribute("Name", fieldName),
                new XElement(ns + "DataField", fieldName),
                new XAttribute(XNamespace.Xmlns + "rd", "http://schemas.microsoft.com/SQLServer/reporting/reportdesigner"),
                new XElement(XNamespace.Get("http://schemas.microsoft.com/SQLServer/reporting/reportdesigner") + "TypeName", typeName));

        // Extracts the MSCRM ReportFilter from an RDL body in the plain-XML shape the
        // report.defaultfilter column stores (fetch as child elements, no displayname).
        private static string ExtractDefaultFilter(string rdlBodyText)
        {
            try
            {
                var document = XDocument.Parse(rdlBodyText);
                var reportNamespace = document.Root?.GetDefaultNamespace();
                if (reportNamespace == null) return null;
                var customValue = document.Descendants(reportNamespace + "CustomProperty")
                    .FirstOrDefault(p => string.Equals((string)p.Element(reportNamespace + "Name"), "Custom", StringComparison.OrdinalIgnoreCase))
                    ?.Element(reportNamespace + "Value")?.Value;
                if (string.IsNullOrWhiteSpace(customValue)) return null;
                var mscrm = XDocument.Parse(customValue);
                var reportFilterText = mscrm.Root?.Value;
                if (string.IsNullOrWhiteSpace(reportFilterText)) return null;
                var reportFilter = XDocument.Parse(reportFilterText).Root;
                if (reportFilter == null || reportFilter.Name.LocalName != "ReportFilter") return null;
                foreach (var reportEntity in reportFilter.Elements("ReportEntity"))
                {
                    reportEntity.Attribute("displayname")?.Remove();
                    var fetchText = reportEntity.Value.Trim();
                    if (fetchText.StartsWith("<", StringComparison.Ordinal))
                    {
                        try { reportEntity.ReplaceNodes(XDocument.Parse(fetchText).Root); }
                        catch (XmlException) { }
                    }
                }
                return reportFilter.ToString(SaveOptions.DisableFormatting);
            }
            catch (XmlException) { return null; }
        }

        private static bool IsUnsupportedReportAttribute(AttributeMetadata attributeMetadata) =>
            attributeMetadata is MultiSelectPicklistAttributeMetadata
                or FileAttributeMetadata
                or ImageAttributeMetadata;

        // MSCRMFETCH returns every field as a formatted string; the typed companions
        // (<name>Value, and <name>EntityName for lookup-family) match what the SSRS
        // designer produces on refresh fields.
        private static List<XElement> CreateRdlFields(XNamespace ns, string fieldName, AttributeTypeCode? type)
        {
            var fields = new List<XElement> { CreateRdlField(ns, fieldName, "System.String") };
            var valueTypeName = GetRdlValueTypeName(type);
            if (valueTypeName != null)
                fields.Add(CreateRdlField(ns, fieldName + "Value", valueTypeName));
            if (type is AttributeTypeCode.Lookup or AttributeTypeCode.Customer or AttributeTypeCode.Owner)
                fields.Add(CreateRdlField(ns, fieldName + "EntityName", "System.String"));
            return fields;
        }

        private static string GetRdlValueTypeName(AttributeTypeCode? type) => type switch
        {
            AttributeTypeCode.Boolean => "System.Boolean",
            AttributeTypeCode.DateTime => "System.DateTime",
            AttributeTypeCode.Decimal or AttributeTypeCode.Money => "System.Decimal",
            AttributeTypeCode.Double => "System.Double",
            AttributeTypeCode.Integer or AttributeTypeCode.Picklist or AttributeTypeCode.State or AttributeTypeCode.Status => "System.Int32",
            AttributeTypeCode.BigInt => "System.Int64",
            AttributeTypeCode.Lookup or AttributeTypeCode.Customer or AttributeTypeCode.Owner => "System.Guid",
            _ => null
        };

        private async Task<CallToolResult> SaveDatasetRdlAsync(XDocument document, string resolvedPath,
            string action, string datasetName, List<string> fieldNames, string fetchXml, string workspaceFolder,
            List<string> removedPrefilters = null, string originalBodyText = null)
        {
            var placeholder = document.Descendants(document.Root.GetDefaultNamespace() + "DataSet")
                .FirstOrDefault(d => (string)d.Attribute("Name") == "__DATASET_NAME__");
            placeholder?.SetAttributeValue("Name", datasetName);
            var backupPath = ReportBackupHelper.SaveBackup(
                resolvedPath,
                datasetName,
                workspaceFolder,
                _envFolder,
                McpUndoPipeline.ResolveHost(_orgServiceAsync, _connectionInfo?.ConnectedOrgUri?.Host));
            var output = SerializeRdlDocument(document, originalBodyText, ensureDeclaration: false);
            await File.WriteAllTextAsync(resolvedPath, output, Utf8NoBom);
            return Success($"Local RDL dataset action '{action}' completed for '{datasetName}' (see savedPath).",
                new ManageReportResult
                {
                    Action = action,
                    Status = "updated_local",
                    TotalCount = 1,
                    DatasetName = datasetName,
                    FieldNames = fieldNames,
                    SavedPath = resolvedPath,
                    BackupPath = backupPath,
                    Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(output))).ToLowerInvariant(),
                    RemovedPrefilterParameters = removedPrefilters
                });
        }

        private static string SerializeRdlDocument(XDocument document, string originalText, bool ensureDeclaration)
        {
            var newline = (originalText ?? "").Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var hasOriginalDeclaration = !string.IsNullOrEmpty(originalText) &&
                originalText.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith("<?xml", StringComparison.OrdinalIgnoreCase);
            var rootXml = document.Root.ToString(SaveOptions.DisableFormatting);
            if (ensureDeclaration || hasOriginalDeclaration || document.Declaration != null)
            {
                var declaration = hasOriginalDeclaration
                    ? Regex.Match(originalText, @"<\?xml[^?]*\?>", RegexOptions.IgnoreCase).Value
                    : "<?xml version=\"1.0\" encoding=\"utf-8\"?>";
                return $"{declaration}{newline}{rootXml}";
            }
            return document.ToString(SaveOptions.DisableFormatting);
        }

        private static bool IsValidRdlName(string value) =>
            value.Length > 0 && (char.IsLetter(value[0]) || value[0] == '_') &&
            value.All(c => char.IsLetterOrDigit(c) || c == '_');

        private string PrepareEmbeddedReportTemplate(string bodyText)
        {
            var document = XDocument.Parse(bodyText, LoadOptions.PreserveWhitespace);
            var reportNamespace = document.Root?.GetDefaultNamespace()
                ?? throw new InvalidOperationException("Embedded ReportTemplate.rdl has no report-definition namespace.");
            var baseUrl = _connectionInfo.ConnectedOrgUri?.GetLeftPart(UriPartial.Authority)?.TrimEnd('/');
            var orgUniqueName = _connectionInfo.ConnectedOrgUniqueName?.Trim();
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(orgUniqueName))
                throw new InvalidOperationException("Connected Dataverse organization URL or unique name is unavailable.");

            var connectString = document.Descendants(reportNamespace + "ConnectString").FirstOrDefault();
            if (connectString == null)
                throw new InvalidOperationException("Embedded ReportTemplate.rdl has no Dynamics 365 ConnectString.");
            connectString.Value = $"{baseUrl}/;{orgUniqueName}";

            var languageCode = McpHelper.GetBaseLanguageCode(_orgServiceAsync);
            if (languageCode <= 0)
                throw new InvalidOperationException("The organization's base language could not be resolved.");

            var languageParameter = document.Descendants(reportNamespace + "ReportParameter")
                .FirstOrDefault(p => string.Equals((string)p.Attribute("Name"), "CRM_UILanguageId", StringComparison.Ordinal));
            SetReportParameterDefault(languageParameter, languageCode.ToString(CultureInfo.InvariantCulture));

            var crmUrlParameter = document.Descendants(reportNamespace + "ReportParameter")
                .FirstOrDefault(p => string.Equals((string)p.Attribute("Name"), "CRM_URL", StringComparison.Ordinal));
            SetReportParameterDefault(crmUrlParameter, baseUrl);

            var reportLanguage = document.Root.Element(reportNamespace + "Language");
            try
            {
                var culture = CultureInfo.GetCultureInfo(languageCode);
                if (reportLanguage != null && !string.IsNullOrWhiteSpace(culture.Name))
                    reportLanguage.Value = culture.Name;
            }
            catch (CultureNotFoundException)
            {
                // The Dataverse LCID remains authoritative; keep the template culture when .NET has no mapping.
            }

            var rdNamespace = XNamespace.Get("http://schemas.microsoft.com/SQLServer/reporting/reportdesigner");
            var reportIdElement = document.Root.Element(rdNamespace + "ReportID");
            if (reportIdElement != null)
                reportIdElement.Value = Guid.NewGuid().ToString("D");

            return SerializeRdlDocument(document, bodyText, ensureDeclaration: true);
        }

        private static void SetReportParameterDefault(XElement parameter, string value)
        {
            if (parameter == null) return;
            var reportNamespace = parameter.Name.Namespace;
            var defaultValue = parameter.Element(reportNamespace + "DefaultValue");
            if (defaultValue == null)
            {
                defaultValue = new XElement(reportNamespace + "DefaultValue");
                parameter.AddFirst(defaultValue);
            }
            var values = defaultValue.Element(reportNamespace + "Values");
            if (values == null)
            {
                values = new XElement(reportNamespace + "Values");
                defaultValue.Add(values);
            }
            values.RemoveNodes();
            values.Add(new XElement(reportNamespace + "Value", value));
        }

        private async Task<CallToolResult> HandleDownload(string reportId, string workspaceFolder, string outputFolder)
        {
            if (string.IsNullOrWhiteSpace(reportId))
                return Error("report_id is required for 'download'.",
                             "Use action='list' to find report IDs.");
            var resolved = ResolveReportIdInput(reportId);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], DiscoverReportsHint);
            var entity = RetrieveById(resolved.Id.Value, new ColumnSet("reportid", "name", "filename", "languagecode", "ismanaged", "bodytext"));
            if (entity == null)
                return Error($"Report '{reportId}' not found.",
                             "Use action='list' to find valid report IDs.");
            var bodyText = entity.GetAttributeValue<string>("bodytext");
            if (string.IsNullOrEmpty(bodyText))
                return Error($"Report '{reportId}' has an empty bodytext — nothing to download.",
                             "Deploy a definition first with action='update' and file_path.");
            var entry = MapEntry(entity);
            var downloadFileName = !string.IsNullOrWhiteSpace(entry.FileName)
                ? entry.FileName
                : FileColumnTransferHelper.SanitizeFolderName(entry.Name) + ".rdl";
            var useCustomOutputFolder = !string.IsNullOrWhiteSpace(outputFolder);
            var folder = useCustomOutputFolder
                ? ResolveFilePath(outputFolder, workspaceFolder)
                : ResolveReportOutputFolder(workspaceFolder, entry.LanguageCode);
            var dryRunRptproj = useCustomOutputFolder ? SyncSingleRptProj(folder, downloadFileName, dryRun: true) : (null, null);
            if (_options.DryRun)
            {
                var dryRunResult = new ManageReportResult
                {
                    Action = "download",
                    Status = "not_executed",
                    TotalCount = 1,
                    Reports = [entry],
                    Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bodyText))).ToLowerInvariant(),
                    RptprojPath = dryRunRptproj.RptProjPath,
                    RptprojStatus = dryRunRptproj.Status
                };
                return DryRun(
                    $"Would download report '{entry.Name}' ({resolved.Id.Value}) bodytext ({bodyText.Length:N0} chars) to '{folder}' as '{downloadFileName}'. No file written." + RptprojSummarySuffix(dryRunRptproj),
                    dryRunResult);
            }
            Directory.CreateDirectory(folder);
            var savedPath = FileColumnTransferHelper.GetUniqueFilePath(folder, downloadFileName);
            await FileHelper.ForceWriteAllTextAsync(savedPath, bodyText);
            var sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bodyText))).ToLowerInvariant();
            var rptproj = useCustomOutputFolder ? SyncSingleRptProj(folder, Path.GetFileName(savedPath), dryRun: false) : (null, null);
            return Success(
                $"Downloaded report '{entry.Name}' ({resolved.Id.Value}) bodytext ({bodyText.Length:N0} chars) — saved to file (see savedPath)." + RptprojSummarySuffix(rptproj),
                new ManageReportResult
                {
                    Action = "download",
                    Status = "downloaded",
                    TotalCount = 1,
                    Reports = [entry],
                    SavedPath = savedPath,
                    Sha256 = sha256,
                    RptprojPath = rptproj.RptProjPath,
                    RptprojStatus = rptproj.Status
                });
        }

        private async Task<CallToolResult> HandleUpdate(string reportId, string filePath, string description, string language, string workspaceFolder,
            string[] visibility = null, string[] relatedEntities = null, string parentReport = null,
            string solutionName = null, string[] categories = null, string[] categoryCodes = null)
        {
            if (string.IsNullOrWhiteSpace(reportId))
                return Error("report_id is required for 'update'.",
                             "Use action='list' to find report IDs.");
            if (categories != null && categoryCodes != null)
                return Error("Provide either 'categories' or 'category_codes', not both.",
                             $"Valid values: {ReportCategoryAndSolutionHelper.ValidCategoriesHint}.");
            var rawCategories = categories ?? categoryCodes;
            Guid id;
            if (Guid.TryParse(reportId.Trim(), out var guid))
            {
                id = guid;
            }
            else
            {
                var languageCode = string.IsNullOrWhiteSpace(language)
                    ? McpHelper.GetBaseLanguageCode(_orgServiceAsync)
                    : await new DeploymentService(_orgServiceAsync).GetLanguageCodeAsync(language.Trim());
                if (languageCode == null || languageCode <= 0)
                    return string.IsNullOrWhiteSpace(language)
                        ? Error("Organization base language could not be resolved.",
                                 "Verify the Dataverse connection can read organization.languagecode, then retry the update operation.")
                        : Error($"Language '{language}' not found.",
                                 "Provide a language name (e.g. 'English') or LCID (e.g. 1033) that is provisioned in the organization.");
                if (!string.IsNullOrWhiteSpace(language))
                {
                    var provisionedLanguageError = await ValidateProvisionedLanguageAsync(language, languageCode.Value);
                    if (provisionedLanguageError != null)
                        return provisionedLanguageError;
                }
                var safe = EscapeXml(reportId.Trim());
                var fetch = "<fetch>\n" +
                    "  <entity name='report'>\n" +
                    "    <attribute name='reportid'/>\n" +
                    "    <attribute name='name'/>\n" +
                    "    <attribute name='filename'/>\n" +
                    "    <attribute name='languagecode'/>\n" +
                    "    <filter type='or'>\n" +
                    $"      <condition attribute='name' operator='eq' value='{safe}'/>\n" +
                    $"      <condition attribute='filename' operator='eq' value='{safe}'/>\n" +
                    "    </filter>\n" +
                    "  </entity>\n" +
                    "</fetch>";
                var candidates = _orgServiceAsync.RetrieveMultiple(new FetchExpression(fetch)).Entities;
                var matches = candidates.Where(r => r.GetAttributeValue<int?>("languagecode") == languageCode.Value).ToList();
                if (matches.Count == 0)
                    return Error($"Report '{reportId}' not found for language {languageCode.Value}.",
                                 "Use action='list' to find report names and languages; pass language to target a non-base-language copy.");
                if (matches.Count > 1)
                    return Error($"Multiple reports match '{reportId}' for language {languageCode.Value}.",
                                 "Use action='list' to get the report GUID and pass it as report_id.");
                id = matches[0].Id;
            }
            var existing = RetrieveById(id, new ColumnSet("reportid", "name", "filename", "languagecode", "ismanaged", "iscustomizable", "ispersonal", "description", "bodytext", "defaultfilter", "parentreportid"));
            if (existing == null)
                return Error($"Report '{reportId}' not found.",
                             "Use action='list' to find valid report IDs.");
            var isManaged = existing.GetAttributeValue<bool?>("ismanaged");
            var isCustomizable = existing.GetAttributeValue<BooleanManagedProperty>("iscustomizable");
            if (isManaged == true && (parentReport != null || rawCategories != null || isCustomizable?.Value == false))
            {
                var managedMsg = parentReport != null
                    ? $"Cannot update parent_report on report '{reportId}' — it is managed."
                    : rawCategories != null
                        ? $"Cannot update categories on report '{reportId}' — it is managed."
                        : $"Cannot update report '{reportId}' — it is managed and not customizable.";
                return Error(managedMsg,
                    "Only unmanaged reports can be updated — use action='list' to find one (isManaged=false), or action='create' your own.");
            }
            string newBodyText = null;
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                var resolvedPath = ResolveFilePath(filePath, workspaceFolder);
                if (!File.Exists(resolvedPath))
                    return Error($"File not found at path '{filePath}'.",
                                 "Provide a valid absolute or relative path to an .rdl file.");
                if (!resolvedPath.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase))
                    return Error($"File '{filePath}' is not an .rdl report definition.",
                                 "Provide a file with the .rdl extension.");
                newBodyText = await FileHelper.ReadAllTextAsync(resolvedPath);
            }
            List<int> targetVisibility = null;
            if (visibility != null)
            {
                var (ok, codes, err) = ReportCategorizationHelper.ParseVisibility(visibility);
                if (!ok) return Error(err, $"Valid values: {ReportCategorizationHelper.ValidVisibilityHint}.");
                targetVisibility = codes;
            }
            List<string> targetEntities = null;
            if (relatedEntities != null)
            {
                var (ok, list, err) = ReportCategorizationHelper.ParseRelatedEntities(relatedEntities);
                if (!ok) return Error(err, "Provide Dataverse table logical names (e.g. ['account', 'contact']).");
                targetEntities = list;
            }
            List<int> targetCategories = null;
            if (rawCategories != null)
            {
                var (ok, codes, err) = ReportCategoryAndSolutionHelper.ParseCategories(rawCategories);
                if (!ok) return Error(err, $"Valid values: {ReportCategoryAndSolutionHelper.ValidCategoriesHint}.");
                targetCategories = codes;
            }
            var hasSolutionName = !string.IsNullOrWhiteSpace(solutionName);
            string resolvedSolutionUniqueName = null;
            var resolvedSolutionId = Guid.Empty;
            if (hasSolutionName)
            {
                var isPersonal = existing.GetAttributeValue<bool?>("ispersonal") == true;
                if (isPersonal)
                    return Error(
                        $"Cannot add personal report '{existing.GetAttributeValue<string>("name") ?? reportId}' ({id:D}) to solution '{solutionName.Trim()}' — personal reports cannot belong to a solution.",
                        "Only organization-owned reports (ispersonal=false) can be added to a solution.");

                var solResult = SolutionResolverHelper.Resolve(_orgServiceAsync, solutionName.Trim(), requireUnmanaged: true);
                if (!solResult.IsSuccess)
                    return Error(
                        solResult.Error.Split("\r\n")[0],
                        "Use inspect_metadata(resource='solution_components') to find valid unmanaged solution names.");
                resolvedSolutionUniqueName = solResult.UniqueName;
                resolvedSolutionId = solResult.SolutionId;
            }
            var parentSpec = ResolveParentReportForUpdate(parentReport, id, existing.GetAttributeValue<int?>("languagecode"));
            if (!parentSpec.IsValid)
                return Error(parentSpec.Error, parentSpec.Hint ?? DiscoverReportsHint);
            var existingParentRef = existing.GetAttributeValue<EntityReference>("parentreportid");
            var existingParentId = existingParentRef != null && existingParentRef.Id != Guid.Empty ? existingParentRef.Id : (Guid?)null;
            var existingParentName = NullIfEmpty(existingParentRef?.Name);
            var parentChanged = parentSpec.Specified && (parentSpec.Clear ? existingParentId.HasValue : existingParentId != parentSpec.ParentId);
            var hasDescription = !string.IsNullOrWhiteSpace(description);
            if (newBodyText == null && !hasDescription && targetVisibility == null && targetEntities == null && !parentSpec.Specified && targetCategories == null && !hasSolutionName)
                return Error("No fields to update.", "Provide at least one of: file_path, description, visibility, related_entities, parent_report, categories, solution_name.");
            // Dataverse extracts ReportFilter into report.defaultfilter only when the report is
            // created — bodytext updates never re-sync it, so a stale filter survives deploys and
            // keeps breaking the Edit Filter dialog. Sync it here from the RDL being uploaded.
            var newDefaultFilter = newBodyText != null ? ExtractDefaultFilter(newBodyText) : null;
            var defaultFilterChanged = newDefaultFilter != null
                && !string.Equals(newDefaultFilter, existing.GetAttributeValue<string>("defaultfilter") ?? "", StringComparison.Ordinal);
            var bodyUnchanged = newBodyText != null && !defaultFilterChanged && DynamicsCrm.DevKit.Shared.Helper.IsTheSame(existing.GetAttributeValue<string>("bodytext"), newBodyText);
            if (bodyUnchanged && !hasDescription && targetVisibility == null && targetEntities == null && !parentChanged && targetCategories == null && !hasSolutionName)
                return Success($"Report '{existing.GetAttributeValue<string>("name")}' ({id}) is up-to-date — bodytext identical, nothing to do.",
                    new ManageReportResult
                    {
                        Action = "update",
                        Status = "no_change",
                        TotalCount = 1,
                        ParentReportId = existingParentId?.ToString(),
                        ParentReportName = existingParentName,
                        Reports = [MapEntry(existing)]
                    });
            var update = new Entity("report", id);
            var fieldsUpdated = 0;
            if (newBodyText != null && !bodyUnchanged)
            {
                update["bodytext"] = newBodyText;
                fieldsUpdated++;
            }
            if (hasDescription)
            {
                update["description"] = description.Trim();
                fieldsUpdated++;
            }
            if (defaultFilterChanged)
            {
                update["defaultfilter"] = newDefaultFilter;
                fieldsUpdated++;
            }
            if (parentChanged)
            {
                update["parentreportid"] = parentSpec.Clear ? null : new EntityReference("report", parentSpec.ParentId.Value);
                fieldsUpdated++;
            }
            var existingName = existing.GetAttributeValue<string>("name") ?? "";
            var formattedVisibility = targetVisibility != null ? ReportCategorizationHelper.FormatVisibilityCodes(targetVisibility) : null;
            var formattedCategories = targetCategories != null ? ReportCategoryAndSolutionHelper.FormatCategoryCodes(targetCategories) : null;
            var effectiveParentId = parentSpec.Specified
                ? (parentSpec.Clear ? null : parentSpec.ParentId?.ToString())
                : existingParentId?.ToString();
            var effectiveParentName = parentSpec.Specified
                ? (parentSpec.Clear ? null : parentSpec.ParentName)
                : existingParentName;
            if (_options.DryRun || _context.MutationsBlocked)
            {
                var plannedCategorySync = targetCategories != null
                    ? ReportCategoryAndSolutionHelper.PlanCategorySync(_orgServiceAsync, id, targetCategories)
                    : null;
                bool? dryRunAlreadyInSolution = hasSolutionName
                    ? SolutionComponentCreateHelper.IsComponentInSolution(_orgServiceAsync, resolvedSolutionId, id, ReportCategoryAndSolutionHelper.ReportComponentType)
                    : null;
                return DryRun($"Would UPDATE report '{existingName}' ({id}), {fieldsUpdated} field(s)" +
                    (formattedVisibility != null ? $", visibility=[{string.Join(", ", formattedVisibility)}]" : "") +
                    (targetEntities != null ? $", relatedEntities=[{string.Join(", ", targetEntities)}]" : "") +
                    (formattedCategories != null ? $", categories=[{string.Join(", ", formattedCategories)}]" : "") +
                    (parentSpec.Specified ? (parentSpec.Clear ? ", parentReport=none" : $", parentReport='{effectiveParentName}' ({effectiveParentId})") : "") +
                    (hasSolutionName ? (dryRunAlreadyInSolution == true ? $", solution='{resolvedSolutionUniqueName}' (already in solution)" : $", would add to solution='{resolvedSolutionUniqueName}'") : "") +
                    ". No publish needed for reports.", new ManageReportResult
                {
                    Action = "update",
                    Status = "not_executed",
                    TotalCount = 1,
                    SolutionName = resolvedSolutionUniqueName,
                    SolutionAdded = hasSolutionName ? false : null,
                    AlreadyInSolution = dryRunAlreadyInSolution,
                    CategorySync = plannedCategorySync?.ToSummary(),
                    ParentReportId = effectiveParentId,
                    ParentReportName = effectiveParentName,
                    Reports =
                    [
                        new ReportEntry
                        {
                            ReportId = id.ToString(),
                            Name = existingName,
                            FileName = NullIfEmpty(existing.GetAttributeValue<string>("filename")),
                            LanguageCode = existing.GetAttributeValue<int?>("languagecode"),
                            IsManaged = isManaged ?? false,
                            BodyTextSize = newBodyText?.Length,
                            Description = hasDescription ? description.Trim() : null,
                            Visibility = formattedVisibility,
                            RelatedEntities = targetEntities,
                            Categories = formattedCategories,
                            CategoryCodes = targetCategories,
                            ParentReportId = effectiveParentId,
                            ParentReportName = effectiveParentName
                        }
                    ]
                });
            }
            var backupPath = ReportBackupHelper.SaveServerUpdateBackup(
                id,
                existingName,
                existing.GetAttributeValue<string>("filename"),
                existing.GetAttributeValue<int?>("languagecode"),
                existing.GetAttributeValue<string>("description"),
                existing.GetAttributeValue<string>("defaultfilter"),
                existing.GetAttributeValue<string>("bodytext"),
                workspaceFolder,
                _envFolder,
                McpUndoPipeline.ResolveHost(_orgServiceAsync, _connectionInfo?.ConnectedOrgUri?.Host),
                existingParentId,
                existingParentName);
            if (fieldsUpdated > 0)
                DataverseMutationExecutor.Update(_context, _orgServiceAsync, update);
            CategorizationSyncResult visSync = null;
            if (targetVisibility != null)
            {
                visSync = await ReportCategorizationHelper.SyncVisibilityAsync(
                    _orgServiceAsync, id, targetVisibility,
                    e => { DataverseMutationExecutor.Create(_context, _orgServiceAsync, e); return Task.CompletedTask; },
                    (name, rowId) => { DataverseMutationExecutor.Delete(_context, _orgServiceAsync, name, rowId); return Task.CompletedTask; });
            }
            CategorizationSyncResult entSync = null;
            if (targetEntities != null)
            {
                entSync = await ReportCategorizationHelper.SyncRelatedEntitiesAsync(
                    _orgServiceAsync, id, targetEntities,
                    e => { DataverseMutationExecutor.Create(_context, _orgServiceAsync, e); return Task.CompletedTask; },
                    (name, rowId) => { DataverseMutationExecutor.Delete(_context, _orgServiceAsync, name, rowId); return Task.CompletedTask; });
            }
            CategorySyncResult catSync = null;
            if (targetCategories != null)
            {
                catSync = await ReportCategoryAndSolutionHelper.SyncCategoriesAsync(
                    _orgServiceAsync, id, targetCategories,
                    e => { DataverseMutationExecutor.Create(_context, _orgServiceAsync, e); return Task.CompletedTask; },
                    (name, rowId) => { DataverseMutationExecutor.Delete(_context, _orgServiceAsync, name, rowId); return Task.CompletedTask; });

                if (catSync.HasError)
                {
                    var reportUpdatedBeforeCatFailure = fieldsUpdated > 0 || visSync?.Changed == true || entSync?.Changed == true;
                    return Partial(
                        $"Partial category sync on report '{existingName}' ({id}): removed=[{string.Join(", ", catSync.RemovedCodes)}], added=[{string.Join(", ", catSync.AddedCodes)}], kept=[{string.Join(", ", catSync.KeptCodes)}]; failed during {catSync.FailedOperation} of category {catSync.FailedCode}: {catSync.Error}",
                        new ManageReportResult
                        {
                            Action = "update",
                            Status = "partial",
                            TotalCount = 1,
                            BackupPath = backupPath,
                            ReportUpdated = reportUpdatedBeforeCatFailure,
                            SolutionName = resolvedSolutionUniqueName,
                            CategorySync = catSync.ToSummary(),
                            ParentReportId = effectiveParentId,
                            ParentReportName = effectiveParentName,
                            Reports =
                            [
                                new ReportEntry
                                {
                                    ReportId = id.ToString(),
                                    Name = existingName,
                                    FileName = NullIfEmpty(existing.GetAttributeValue<string>("filename")),
                                    LanguageCode = existing.GetAttributeValue<int?>("languagecode"),
                                    IsManaged = isManaged ?? false,
                                    BodyTextSize = newBodyText?.Length,
                                    Description = hasDescription ? description.Trim() : null,
                                    Visibility = formattedVisibility,
                                    RelatedEntities = targetEntities,
                                    Categories = formattedCategories,
                                    CategoryCodes = targetCategories,
                                    ParentReportId = effectiveParentId,
                                    ParentReportName = effectiveParentName
                                }
                            ]
                        });
                }
            }
            var reportLinks = parentSpec.Specified ? TryReadReportLinks(id) : null;
            var reportMutated = fieldsUpdated > 0 || visSync?.Changed == true || entSync?.Changed == true || catSync?.Changed == true;

            bool? alreadyInSolution = null;
            bool? solutionAdded = null;
            bool? isAddToSolution = null;
            string addMethod = null;
            if (hasSolutionName)
            {
                alreadyInSolution = SolutionComponentCreateHelper.IsComponentInSolution(
                    _orgServiceAsync, resolvedSolutionId, id, ReportCategoryAndSolutionHelper.ReportComponentType);
                if (alreadyInSolution == true)
                {
                    solutionAdded = false;
                    isAddToSolution = false;
                    addMethod = "already_in_solution";
                }
                else
                {
                    var assoc = SolutionComponentCreateHelper.AddExistingComponent(
                        _context,
                        _orgServiceAsync,
                        id,
                        ReportCategoryAndSolutionHelper.ReportComponentType,
                        resolvedSolutionUniqueName,
                        addRequiredComponents: false);
                    isAddToSolution = assoc.IsAddToSolution;
                    addMethod = assoc.AddToSolutionMethod;
                    if (!assoc.IsAddToSolution)
                    {
                        var partialMsg = reportMutated
                            ? $"Report '{existingName}' ({id}) was updated, but adding it to solution '{resolvedSolutionUniqueName}' failed: {assoc.AddToSolutionWarning}"
                            : $"Adding report '{existingName}' ({id}) to solution '{resolvedSolutionUniqueName}' failed: {assoc.AddToSolutionWarning}";
                        return Partial(partialMsg, new ManageReportResult
                        {
                            Action = "update",
                            Status = "partial",
                            TotalCount = 1,
                            BackupPath = backupPath,
                            ReportUpdated = reportMutated,
                            SolutionName = resolvedSolutionUniqueName,
                            SolutionAdded = false,
                            AlreadyInSolution = false,
                            IsAddToSolution = false,
                            AddToSolutionMethod = assoc.AddToSolutionMethod,
                            AddToSolutionWarning = assoc.AddToSolutionWarning,
                            SolutionError = assoc.AddToSolutionWarning,
                            CategorySync = catSync?.ToSummary(),
                            ParentReportId = effectiveParentId,
                            ParentReportName = effectiveParentName,
                            ReportLinks = reportLinks,
                            Reports =
                            [
                                new ReportEntry
                                {
                                    ReportId = id.ToString(),
                                    Name = existingName,
                                    FileName = NullIfEmpty(existing.GetAttributeValue<string>("filename")),
                                    LanguageCode = existing.GetAttributeValue<int?>("languagecode"),
                                    IsManaged = isManaged ?? false,
                                    BodyTextSize = newBodyText?.Length,
                                    Description = hasDescription ? description.Trim() : null,
                                    Visibility = formattedVisibility,
                                    RelatedEntities = targetEntities,
                                    Categories = formattedCategories,
                                    CategoryCodes = targetCategories,
                                    ParentReportId = effectiveParentId,
                                    ParentReportName = effectiveParentName,
                                    ReportLinks = reportLinks
                                }
                            ]
                        });
                    }
                    solutionAdded = true;
                }
            }

            if (!reportMutated && solutionAdded != true)
                return Success($"Report '{existingName}' ({id}) is up-to-date — nothing to do.",
                    new ManageReportResult
                    {
                        Action = "update",
                        Status = "no_change",
                        TotalCount = 1,
                        BackupPath = backupPath,
                        ReportUpdated = false,
                        SolutionName = resolvedSolutionUniqueName,
                        SolutionAdded = solutionAdded,
                        AlreadyInSolution = alreadyInSolution,
                        IsAddToSolution = isAddToSolution,
                        AddToSolutionMethod = addMethod,
                        CategorySync = catSync?.ToSummary(),
                        ParentReportId = effectiveParentId,
                        ParentReportName = effectiveParentName,
                        ReportLinks = reportLinks,
                        Reports =
                        [
                            new ReportEntry
                            {
                                ReportId = id.ToString(),
                                Name = existingName,
                                FileName = NullIfEmpty(existing.GetAttributeValue<string>("filename")),
                                LanguageCode = existing.GetAttributeValue<int?>("languagecode"),
                                IsManaged = isManaged ?? false,
                                Visibility = formattedVisibility,
                                RelatedEntities = targetEntities,
                                Categories = formattedCategories,
                                CategoryCodes = targetCategories,
                                ParentReportId = effectiveParentId,
                                ParentReportName = effectiveParentName,
                                ReportLinks = reportLinks
                            }
                        ]
                    });
            var extraSummary = "";
            if (visSync?.Changed == true) extraSummary += $", visibility (+{visSync.Added}/-{visSync.Removed})";
            if (entSync?.Changed == true) extraSummary += $", relatedEntities (+{entSync.Added}/-{entSync.Removed})";
            if (catSync?.Changed == true) extraSummary += $", categories (+{catSync.AddedCodes.Count}/-{catSync.RemovedCodes.Count})";
            if (parentChanged)
                extraSummary += parentSpec.Clear
                    ? ", parentReport=cleared"
                    : $", parentReport='{effectiveParentName}' ({effectiveParentId})";
            if (reportLinks?.Count > 0)
                extraSummary += $", reportLinks={reportLinks.Count}";
            if (hasSolutionName)
                extraSummary += solutionAdded == true
                    ? $", solution='{resolvedSolutionUniqueName}' (added)"
                    : $", solution='{resolvedSolutionUniqueName}' (already in solution)";
            return Success($"Updated report '{existingName}' ({id}): fieldsUpdated={fieldsUpdated}{extraSummary}. Backup saved. No publish needed for reports.", new ManageReportResult
            {
                Action = "updated",
                TotalCount = 1,
                BackupPath = backupPath,
                ReportUpdated = reportMutated,
                SolutionName = resolvedSolutionUniqueName,
                SolutionAdded = solutionAdded,
                AlreadyInSolution = alreadyInSolution,
                IsAddToSolution = isAddToSolution,
                AddToSolutionMethod = addMethod,
                CategorySync = catSync?.ToSummary(),
                ParentReportId = effectiveParentId,
                ParentReportName = effectiveParentName,
                ReportLinks = reportLinks,
                Reports =
                [
                    new ReportEntry
                    {
                        ReportId = id.ToString(),
                        Name = existingName,
                        FileName = NullIfEmpty(existing.GetAttributeValue<string>("filename")),
                        LanguageCode = existing.GetAttributeValue<int?>("languagecode"),
                        IsManaged = isManaged ?? false,
                        BodyTextSize = newBodyText?.Length,
                        Description = hasDescription ? description.Trim() : null,
                        Visibility = formattedVisibility,
                        RelatedEntities = targetEntities,
                        Categories = formattedCategories,
                        CategoryCodes = targetCategories,
                        ParentReportId = effectiveParentId,
                        ParentReportName = effectiveParentName,
                        ReportLinks = reportLinks
                    }
                ]
            });
        }

        private Entity RetrieveById(Guid id, ColumnSet columnSet)
        {
            var query = new QueryExpression("report")
            {
                ColumnSet = columnSet,
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("reportid", ConditionOperator.Equal, id) }
                },
                TopCount = 1
            };
            var result = _orgServiceAsync.RetrieveMultiple(query);
            return result.Entities.FirstOrDefault();
        }

        private static ReportEntry MapEntry(Entity e)
        {
            var modifiedBy = e.GetAttributeValue<EntityReference>("modifiedby");
            var modifiedOn = e.GetAttributeValue<DateTime?>("modifiedon");
            var parentRef = e.GetAttributeValue<EntityReference>("parentreportid");
            return new ReportEntry
            {
                ReportId = e.Id.ToString(),
                Name = e.GetAttributeValue<string>("name") ?? "",
                FileName = NullIfEmpty(e.GetAttributeValue<string>("filename")),
                LanguageCode = e.GetAttributeValue<int?>("languagecode"),
                Language = e.GetAttributeValue<AliasedValue>("l.language")?.Value?.ToString(),
                IsManaged = e.GetAttributeValue<bool?>("ismanaged") ?? false,
                ModifiedOn = modifiedOn?.ToString("yyyy-MM-dd HH:mm:ss"),
                ModifiedBy = modifiedBy != null ? (modifiedBy.Name ?? modifiedBy.Id.ToString()) : null,
                ParentReportId = parentRef != null && parentRef.Id != Guid.Empty ? parentRef.Id.ToString() : null,
                ParentReportName = NullIfEmpty(parentRef?.Name)
            };
        }

        private (bool IsValid, bool Specified, bool Clear, Guid? ParentId, string ParentName, string Error, string Hint)
            ResolveParentReportForUpdate(string parentReportInput, Guid targetReportId, int? targetLanguageCode)
        {
            if (parentReportInput == null)
                return (true, false, false, null, null, null, null);

            var trimmed = parentReportInput.Trim();
            if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase))
                return (true, true, true, null, null, null, null);

            Entity parentEntity = null;
            if (Guid.TryParse(trimmed, out var parentGuid))
            {
                if (parentGuid == Guid.Empty)
                    return (false, true, false, null, null, "parent_report GUID cannot be empty.", "Pass a valid parent report GUID, name, or filename, or ''/'none' to clear.");
                if (parentGuid == targetReportId)
                    return (false, true, false, null, null, $"Report ({targetReportId:D}) cannot be its own parent.", "Specify a different parent report or pass ''/'none' to clear parent_report.");
                parentEntity = RetrieveById(parentGuid, new ColumnSet("reportid", "name", "filename", "parentreportid"));
                if (parentEntity == null)
                    return (false, true, false, null, null, $"Parent report '{trimmed}' not found.", DiscoverReportsHint);
            }
            else
            {
                var safe = EscapeXml(trimmed);
                var withExt = trimmed.EndsWith(".rdl", StringComparison.OrdinalIgnoreCase) ? safe : EscapeXml(trimmed + ".rdl");
                var fetch = "<fetch>\n" +
                    "  <entity name='report'>\n" +
                    "    <attribute name='reportid'/>\n" +
                    "    <attribute name='name'/>\n" +
                    "    <attribute name='filename'/>\n" +
                    "    <attribute name='languagecode'/>\n" +
                    "    <attribute name='parentreportid'/>\n" +
                    "    <filter type='or'>\n" +
                    $"      <condition attribute='name' operator='eq' value='{safe}'/>\n" +
                    $"      <condition attribute='filename' operator='eq' value='{safe}'/>\n" +
                    $"      <condition attribute='filename' operator='eq' value='{withExt}'/>\n" +
                    "    </filter>\n" +
                    "  </entity>\n" +
                    "</fetch>";
                var candidates = _orgServiceAsync.RetrieveMultiple(new FetchExpression(fetch))?.Entities?.ToList() ?? [];
                if (candidates.Count > 1 && targetLanguageCode.HasValue)
                {
                    var sameLang = candidates.Where(c => c.GetAttributeValue<int?>("languagecode") == targetLanguageCode.Value).ToList();
                    if (sameLang.Count > 0)
                        candidates = sameLang;
                }
                if (candidates.Count == 0)
                    return (false, true, false, null, null, $"Parent report '{trimmed}' not found.", DiscoverReportsHint);
                if (candidates.Count > 1)
                    return (false, true, false, null, null, $"Multiple parent reports match '{trimmed}'.", "Pass the parent report GUID in payload.parent_report.");
                parentEntity = candidates[0];
            }

            var resolvedId = parentEntity.Id != Guid.Empty ? parentEntity.Id : parentEntity.GetAttributeValue<Guid>("reportid");
            var resolvedName = NullIfEmpty(parentEntity.GetAttributeValue<string>("name")) ?? trimmed;
            if (resolvedId == targetReportId)
                return (false, true, false, null, null, $"Report '{resolvedName}' ({targetReportId:D}) cannot be its own parent.", "Specify a different parent report or pass ''/'none' to clear parent_report.");

            if (HasParentReportCycle(targetReportId, parentEntity))
                return (false, true, false, null, null, $"Setting parent report '{resolvedName}' ({resolvedId:D}) would create a circular parentreportid cycle.", "Choose a parent report that does not already descend from this report.");

            return (true, true, false, resolvedId, resolvedName, null, null);
        }

        private bool HasParentReportCycle(Guid targetReportId, Entity candidateParent)
        {
            var visited = new HashSet<Guid> { targetReportId };
            var currentId = candidateParent.Id != Guid.Empty ? candidateParent.Id : candidateParent.GetAttributeValue<Guid>("reportid");
            var nextParentRef = candidateParent.GetAttributeValue<EntityReference>("parentreportid");
            for (var depth = 0; depth < 20 && nextParentRef != null && nextParentRef.Id != Guid.Empty; depth++)
            {
                if (nextParentRef.Id == targetReportId)
                    return true;
                if (!visited.Add(currentId))
                    break;
                currentId = nextParentRef.Id;
                try
                {
                    var ancestor = RetrieveById(currentId, new ColumnSet("parentreportid"));
                    nextParentRef = ancestor?.GetAttributeValue<EntityReference>("parentreportid");
                }
                catch
                {
                    break;
                }
            }
            return false;
        }

        private List<ReportLinkEntry> TryReadReportLinks(Guid reportId)
        {
            try
            {
                var q = new QueryExpression("reportlink")
                {
                    ColumnSet = new ColumnSet("reportlinkid", "reportid", "linkedreportid", "linkedreportname", "linktypecode"),
                    Criteria = new FilterExpression(LogicalOperator.Or)
                    {
                        Conditions =
                        {
                            new ConditionExpression("reportid", ConditionOperator.Equal, reportId),
                            new ConditionExpression("linkedreportid", ConditionOperator.Equal, reportId)
                        }
                    }
                };
                var rows = _orgServiceAsync.RetrieveMultiple(q)?.Entities;
                if (rows == null || rows.Count == 0)
                    return null;
                return rows.Select(r =>
                {
                    var ownerRef = r.GetAttributeValue<EntityReference>("reportid");
                    var linkedRef = r.GetAttributeValue<EntityReference>("linkedreportid");
                    var linkTypeCode = r.GetAttributeValue<OptionSetValue>("linktypecode")?.Value;
                    return new ReportLinkEntry
                    {
                        ReportLinkId = r.Id.ToString(),
                        ReportId = ownerRef?.Id.ToString(),
                        ReportName = NullIfEmpty(ownerRef?.Name),
                        LinkedReportId = linkedRef?.Id.ToString(),
                        LinkedReportName = NullIfEmpty(r.GetAttributeValue<string>("linkedreportname")) ?? NullIfEmpty(linkedRef?.Name),
                        LinkTypeCode = linkTypeCode,
                        LinkType = FormatReportLinkType(linkTypeCode)
                    };
                }).ToList();
            }
            catch
            {
                return null;
            }
        }

        private static string FormatReportLinkType(int? code) => code switch
        {
            1 => "DrillThrough",
            2 => "SubReport",
            3 => "DrillThroughAndSubReport",
            _ => null
        };

        private (Guid? Id, string Error) ResolveReportIdInput(string reportInput)
        {
            var trimmed = reportInput?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                return (null, "report_id is required.");
            if (Guid.TryParse(trimmed, out var guid))
                return (guid, null);
            if (_orgServiceAsync == null)
                return (null, $"'{trimmed}' is not a valid GUID. Use action='list' to find valid report IDs.");
            var resolved = DisplayNameFirstResolver.ResolveReport(_orgServiceAsync, trimmed, "manage_assets(resource='report')");
            if (!resolved.IsSuccess)
                return (null, resolved.Error);
            var resolvedId = resolved.Value.Id;
            if (resolvedId == Guid.Empty && resolved.Value.Contains("reportid"))
                resolvedId = resolved.Value.GetAttributeValue<Guid>("reportid");
            if (resolvedId == Guid.Empty)
                return (null, $"Report '{trimmed}' resolved without a valid ID. Use action='list' to find valid report IDs.");
            return (resolvedId, null);
        }

        private static string ResolveFilePath(string filePath, string workspaceFolder)
        {
            var trimmed = filePath.Trim();
            if (Path.IsPathRooted(trimmed))
                return trimmed;
            return Path.GetFullPath(Path.Combine(workspaceFolder, trimmed));
        }

        private string ResolveReportOutputFolder(string workspaceFolder, int? languageCode)
        {
            var languageFolder = FileColumnTransferHelper.SanitizeFolderName((languageCode ?? 1033).ToString());
            return DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, _envFolder, "report", "downloads", languageFolder);
        }

        private static string GetReportOutputFolder(string workspaceFolder, int? languageCode)
        {
            var languageFolder = FileColumnTransferHelper.SanitizeFolderName((languageCode ?? 1033).ToString());
            return DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, "default", "report", "downloads", languageFolder);
        }

        private static string GetReportOutputPath(string workspaceFolder, string reportName, int? languageCode)
        {
            var fileName = FileColumnTransferHelper.SanitizeFolderName(reportName) + ".rdl";
            return Path.Combine(GetReportOutputFolder(workspaceFolder, languageCode), fileName);
        }

        private static readonly XNamespace MsBuildNamespace = "http://schemas.microsoft.com/developer/msbuild/2003";

        private static (string RptProjPath, string Status) SyncSingleRptProj(string folder, string rdlFileName, bool dryRun)
        {
            if (!Directory.Exists(folder)) return (null, null);
            var projects = Directory.GetFiles(folder, "*.rptproj", SearchOption.TopDirectoryOnly);
            if (projects.Length == 0) return (null, null);
            if (projects.Length > 1) return (null, "skipped_multiple_rptproj");
            var projectPath = projects[0];
            XDocument document;
            try { document = XDocument.Load(projectPath, LoadOptions.PreserveWhitespace); }
            catch (Exception ex) { return (projectPath, $"error: {ex.Message}"); }
            var root = document.Root;
            if (root == null) return (projectPath, "error: empty project file");
            var ns = root.Name.Namespace;
            var alreadyPresent = document.Descendants(ns + "Report")
                .Any(r => string.Equals(Path.GetFileName((string)r.Attribute("Include") ?? ""), rdlFileName, StringComparison.OrdinalIgnoreCase));
            if (alreadyPresent) return (projectPath, "already_present");
            if (dryRun) return (projectPath, "would_add");
            var itemGroup = root.Elements(ns + "ItemGroup").FirstOrDefault(g => g.Elements(ns + "Report").Any())
                ?? root.Elements(ns + "ItemGroup").FirstOrDefault();
            if (itemGroup == null)
            {
                itemGroup = new XElement(ns + "ItemGroup");
                var import = root.Elements(ns + "Import").FirstOrDefault();
                if (import != null) import.AddBeforeSelf(itemGroup); else root.Add(itemGroup);
            }
            itemGroup.Add(new XElement(ns + "Report", new XAttribute("Include", rdlFileName)));
            document.Save(projectPath);
            return (projectPath, "added");
        }

        private static string RptprojSummarySuffix((string RptProjPath, string Status) sync) => sync.Status switch
        {
            "added" => $" Added report to project '{Path.GetFileName(sync.RptProjPath)}'.",
            "already_present" => $" Report already listed in project '{Path.GetFileName(sync.RptProjPath)}'.",
            "would_add" => $" Would add report to project '{Path.GetFileName(sync.RptProjPath)}'.",
            "skipped_multiple_rptproj" => " Multiple .rptproj files found in the folder — project left untouched.",
            { } s when s.StartsWith("error:", StringComparison.Ordinal) => $" Could not update project '{Path.GetFileName(sync.RptProjPath)}': {s.Substring("error:".Length).Trim()}.",
            _ => ""
        };

        private static string NullIfEmpty(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        private static string EscapeXml(string value) =>
            value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&apos;").Replace("\"", "&quot;");

    }
}
