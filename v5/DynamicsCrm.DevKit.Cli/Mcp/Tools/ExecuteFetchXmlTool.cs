using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Server;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ExecuteFetchXmlTool : McpToolBase
    {
        private readonly IOrganizationService _orgService;
        private const int DataversePageLimit = 5000;
        internal string _envFolder = "default";
        internal string _envHost = "";
        internal Func<DateTimeOffset> _utcNow = () => DateTimeOffset.UtcNow;
        internal DynamicsCrm.DevKit.Shared.Services.MetadataService _metadataService;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public ExecuteFetchXmlTool(IOrganizationService orgService) : this(orgService, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ExecuteFetchXmlTool(IOrganizationService orgService, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
        }

        
        [Description(
            "Run a FetchXML query in single-page or bounded auto-paging mode.\n\n" +
            "WHEN TO USE:\n" +
            "- Query Dataverse records with deterministic columns, filters, joins, or aggregates\n" +
            "- Page through a bounded result after validating logical names\n\n" +
            "For FetchXML joins, operators and paging rules, read docs://data_operations_guide when building a query.\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='tables') → discover entity and attribute logical names\n" +
            "- query_data(mode='search') → keyword relevance search\n" +
            "- schema://fetchxml → FetchXML syntax and examples")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("FetchXML starting with <fetch>. Lowercase logical names.")] string fetchxml = "",
            [Description("1-5000. Default 5000. Use 10-100 for samples.")] int max_records = 5000,
            [Description("true = auto-page until max_records. false = first page only.")] bool get_all = false,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ExecuteFetchXmlTool(conn.OrgService);
                return System.Threading.Tasks.Task.FromResult(worker.execute_fetchxml(fetchxml, max_records, get_all));
            }, cancellationToken);
        }

        public CallToolResult execute_fetchxml(
            [Description("FetchXML starting with <fetch>. Lowercase logical names.")] string fetchxml = "",
            [Description("1-5000. Default 5000. Use 10-100 for samples.")] int max_records = 5000,
            [Description("true = auto-page until max_records. false = first page only.")] bool get_all = false) =>
            ExecuteWithExportAsync(null, fetchxml, max_records, get_all, "none", true).GetAwaiter().GetResult();

        internal async System.Threading.Tasks.Task<CallToolResult> ExecuteWithExportAsync(
            McpServer server,
            string fetchxml,
            int max_records,
            bool get_all,
            string export_format,
            bool include_id,
            System.Threading.CancellationToken cancellationToken = default,
            bool preserve_createdon = false,
            string continuation_token = null)
        {
            try
            {
                if (!QueryExportHelper.TryNormalizeExportFormat(export_format, out var normalizedExport, out var exportError))
                    return Error(exportError, "Valid export_format values: 'auto' (default, exports JSON when >500 rows), 'none', 'csv', 'json', or 'import_json'.");

                if (string.IsNullOrWhiteSpace(fetchxml))
                    return Error("fetchxml is required.",
                        "Call read_instruction(name='docs://data_operations_guide', section='fetchxml_query') for FetchXML query structure and examples (or schema://fetchxml via resources/read for full XSD).");

                var trimmedFetchXml = fetchxml.Trim();
                if (!trimmedFetchXml.StartsWith("<fetch", StringComparison.OrdinalIgnoreCase) ||
                    !trimmedFetchXml.EndsWith("</fetch>", StringComparison.OrdinalIgnoreCase))
                    return Error("fetchxml must contain one complete <fetch>...</fetch> document.",
                        "Call read_instruction(name='docs://data_operations_guide', section='fetchxml_query') for FetchXML query structure and examples (or schema://fetchxml via resources/read for full XSD).");

                var fetchStartTag = Regex.Match(trimmedFetchXml, @"^<fetch\b[^>]*>", RegexOptions.IgnoreCase).Value;
                if (Regex.IsMatch(fetchStartTag, @"\s(top|count|page|paging-cookie)\s*=", RegexOptions.IgnoreCase))
                    return Error("Do not set top, count, page, or paging-cookie in <fetch>.",
                        "Use max_records, get_all, or continuation_token; the tool owns paging attributes.");

                // Well-formedness gate: the start/end tag check above only inspects the
                // outer shell. Parse once here so malformed inner XML becomes a
                // validation Error instead of an unexpected XmlException downstream.
                try
                {
                    System.Xml.Linq.XDocument.Parse(trimmedFetchXml);
                }
                catch (System.Xml.XmlException xmlEx)
                {
                    return Error($"fetchxml is not well-formed XML: {xmlEx.Message}",
                        "Call read_instruction(name='docs://data_operations_guide', section='fetchxml_query') for FetchXML query structure and examples (or schema://fetchxml via resources/read for full XSD).");
                }

                if (max_records <= 0)
                    return Error("max_records must be a positive integer (1-5000).",
                        "Pass max_records in the range 1-5000 (default 5000).");
                if (max_records > DataversePageLimit)
                    max_records = DataversePageLimit;

                var hasContinuationToken = !string.IsNullOrWhiteSpace(continuation_token);
                if (hasContinuationToken && get_all)
                    return Error("continuation_token cannot be combined with get_all=true.",
                        "Omit get_all (or set get_all=false) when paging with continuation_token.");

                var currentPage = 1;
                string inputPagingCookie = null;
                if (hasContinuationToken)
                {
                    if (!FetchXmlPagingHelper.TryParseContinuationToken(
                        continuation_token, trimmedFetchXml, _envFolder, _envHost,
                        out var cursor, out var tokenError, _utcNow()))
                    {
                        return Error(tokenError, "Re-run query_data(mode='fetchxml') from page 1 to obtain a fresh continuation_token.");
                    }
                    currentPage = cursor.Page;
                    inputPagingCookie = cursor.PagingCookie;
                }

                List<Entity> rawEntities;
                bool hasMore;
                string nextPagingCookie = null;
                if (get_all)
                {
                    (rawEntities, hasMore) = ExecuteAllPagesRaw(fetchxml, max_records);
                }
                else
                {
                    (rawEntities, hasMore, nextPagingCookie) = ExecuteSinglePageRaw(fetchxml, max_records, currentPage, inputPagingCookie);
                }

                string nextToken = null;
                var pagingWarnings = new List<string>();
                if (!get_all && hasMore)
                {
                    nextToken = FetchXmlPagingHelper.CreateContinuationToken(
                        trimmedFetchXml, _envFolder, _envHost, currentPage + 1, nextPagingCookie, _utcNow());
                    if (string.IsNullOrWhiteSpace(nextPagingCookie))
                        pagingWarnings.Add("Source did not return a paging cookie; the next page will advance by page number only.");
                    if (!FetchXmlPagingHelper.HasOrderClause(trimmedFetchXml))
                        pagingWarnings.Add("Query has no <order> element; row ordering across pages may be unstable.");
                }

                var records = ConvertEntities(rawEntities);
                var singleEntity = GetSingleEntity(records);
                if (singleEntity != null)
                {
                    foreach (var row in records)
                        row.Remove("_entity");
                }
                var structured = new FetchXmlResult
                {
                    Records = records,
                    TotalReturned = records.Count,
                    HasMore = hasMore,
                    Page = (!get_all && (hasMore || currentPage > 1)) ? currentPage : null,
                    ContinuationToken = nextToken,
                    PagingWarning = pagingWarnings.Count > 0 ? string.Join(" ", pagingWarnings) : null,
                    Entity = singleEntity
                };

                var estimatedBytes = QueryExportHelper.EstimateUtf8Bytes(records);
                if (QueryExportHelper.ShouldExport(normalizedExport, records.Count, estimatedBytes, out var effectiveFormat, out var autoExported, out var exportReason))
                {
                    var workspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);
                    var canPreserveCreatedOn = preserve_createdon &&
                        effectiveFormat is "import_json" or "csv" &&
                        await QueryExportHelper.SupportsOverriddenCreatedOnAsync(_metadataService, _orgService, singleEntity).ConfigureAwait(false);
                    var importRows = effectiveFormat == "import_json"
                        ? QueryExportHelper.BuildImportReadyRecords(rawEntities, include_id, canPreserveCreatedOn)
                        : null;
                    var displayExportRows = effectiveFormat == "import_json"
                        ? null
                        : (effectiveFormat == "csv" && canPreserveCreatedOn
                            ? QueryExportHelper.ApplyPreserveCreatedOnToDisplayRows(records)
                            : records);
                    var exportPath = QueryExportHelper.WriteExportFile(
                        workspaceFolder,
                        _envFolder,
                        singleEntity ?? "fetchxml",
                        effectiveFormat,
                        displayExportRows,
                        importRows,
                        include_id);

                    structured.ExportPath = exportPath;
                    structured.ExportFormat = effectiveFormat;
                    structured.ExportedRows = records.Count;
                    if (autoExported)
                        structured.AutoExported = true;
                    if (effectiveFormat == "import_json")
                        structured.ImportHint = QueryExportHelper.BuildImportHint(singleEntity, exportPath);
                    if (records.Count > QueryExportHelper.InlinePreviewLimit || estimatedBytes > QueryExportHelper.InlinePreviewByteBudget)
                        structured.Records = QueryExportHelper.TakeByteCappedPreview(records);

                    var exportSummary = autoExported
                        ? $"{structured.TotalReturned} records auto-exported ({effectiveFormat}) to '{exportPath}' ({exportReason}; showing first {structured.Records.Count} preview rows)."
                        : $"{structured.TotalReturned} records exported ({effectiveFormat}) to '{exportPath}' (showing {structured.Records.Count} preview rows).";
                    var offloadHint = effectiveFormat == "import_json"
                        ? McpFileOffloadHint.PassToBulkUpsert(exportPath)
                        : McpFileOffloadHint.InspectFile(exportPath);
                    return Success(exportSummary, structured, hint: offloadHint);
                }

                var summary = structured.HasMore
                    ? $"{structured.TotalReturned} records returned (more available)."
                    : $"{structured.TotalReturned} records returned.";
                return Success(summary, structured);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private (List<Entity> Entities, bool HasMore, string PagingCookie) ExecuteSinglePageRaw(
            string fetchxml, int maxRecords, int page = 1, string pagingCookie = null)
        {
            var effectiveFetchXml = FetchXmlPagingHelper.ApplyPaging(fetchxml, page, maxRecords, pagingCookie);
            var result = _orgService.RetrieveMultiple(new FetchExpression(effectiveFetchXml));
            return (result.Entities.Take(maxRecords).ToList(), result.MoreRecords, result.PagingCookie);
        }

        private (List<Entity> Entities, bool HasMore) ExecuteAllPagesRaw(string fetchxml, int maxRecords)
        {
            var allEntities = new List<Entity>();
            var page = 1;
            string pagingCookie = null;
            var hasMore = false;
            var reporter = McpProgressContext.Current;

            while (allEntities.Count < maxRecords)
            {
                reporter.CancellationToken.ThrowIfCancellationRequested();
                if (page > 1)
                    reporter.Report(page, null, $"Fetching FetchXML page {page} ({allEntities.Count:N0} rows loaded)...");

                var remaining = maxRecords - allEntities.Count;
                var count = Math.Min(DataversePageLimit, remaining);
                var effectiveFetchXml = FetchXmlPagingHelper.ApplyPaging(fetchxml, page, count, pagingCookie);

                var result = _orgService.RetrieveMultiple(new FetchExpression(effectiveFetchXml));
                allEntities.AddRange(result.Entities.Take(remaining));

                hasMore = result.MoreRecords;
                if (!result.MoreRecords || result.Entities.Count == 0)
                    break;

                pagingCookie = result.PagingCookie;
                page++;
            }

            if (page > 1)
                reporter.Report(page, null, $"Loaded {allEntities.Count:N0} FetchXML record(s) across {page} page(s).", force: true);

            return (allEntities, hasMore);
        }

        private static List<Dictionary<string, string>> ConvertEntities(IEnumerable<Entity> entities)
        {
            return entities
                .Select(entity =>
                {
                    var dict = new Dictionary<string, string>
                    {
                        ["_entity"] = entity.LogicalName
                    };
                    var idString = entity.Id.ToString();
                    var pkKey = entity.LogicalName + "id";
                    foreach (var attr in entity.Attributes.OrderBy(x => x.Key))
                    {
                        if (attr.Value is DateTime dt)
                            dict[attr.Key] = QueryExportHelper.FormatUtcIso8601(dt);
                        else if (attr.Value is AliasedValue { Value: DateTime aliasedDt })
                            dict[attr.Key] = QueryExportHelper.FormatUtcIso8601(aliasedDt);
                        else
                            dict[attr.Key] = DataverseValueFormatter.FormatValue(entity, attr.Key);

                        var lookupRef = attr.Value as EntityReference
                            ?? (attr.Value as AliasedValue)?.Value as EntityReference;
                        if (lookupRef != null && lookupRef.Id != Guid.Empty)
                        {
                            var dot = attr.Key.LastIndexOf('.');
                            var valueKey = dot >= 0
                                ? $"{attr.Key.Substring(0, dot + 1)}_{attr.Key.Substring(dot + 1)}_value"
                                : $"_{attr.Key}_value";
                            dict.TryAdd(valueKey, lookupRef.Id.ToString("D"));
                            if (!string.IsNullOrWhiteSpace(lookupRef.LogicalName))
                            {
                                var logicalKey = dot >= 0
                                    ? $"{attr.Key.Substring(0, dot + 1)}_{attr.Key.Substring(dot + 1)}_logicalname"
                                    : $"_{attr.Key}_logicalname";
                                dict.TryAdd(logicalKey, lookupRef.LogicalName);
                            }
                        }
                    }
                    if (!(dict.TryGetValue(pkKey, out var pkVal) && string.Equals(pkVal, idString, StringComparison.OrdinalIgnoreCase)))
                        dict["_id"] = idString;
                    return dict;
                })
                .ToList();
        }

        private static string GetSingleEntity(List<Dictionary<string, string>> records)
        {
            var entities = records
                .Select(r => r.TryGetValue("_entity", out var entity) ? entity : null)
                .Where(entity => entity != null)
                .Distinct()
                .ToList();
            return entities.Count == 1 ? entities[0] : null;
        }

    }
}
