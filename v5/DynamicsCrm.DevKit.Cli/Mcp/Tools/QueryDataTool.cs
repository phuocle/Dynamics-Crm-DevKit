#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class QueryDataTool(IMcpConnectionResolver connections) : McpToolBase
    {
        [McpServerTool(
            Name = "query_data",
            Title = "Query Dataverse records (FetchXML, SQL, or Relevance Search)",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Read-only Dataverse queries.\n" +
            "- 'fetchxml': FetchXML with bounded paging (returns continuationToken when more pages exist)\n" +
            "- 'sql': Web API SQL SELECT with JOINs, aggregates, WHERE, ORDER BY. No SELECT *\n" +
            "- 'search': keyword relevance\n" +
            "- 'search_status': provisioning and index readiness. Configure via manage_admin search_index.\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://data_operations_guide | sections: fetchxml_query; search_syntax\n" +
            "- docs://instructions_for_sql | sections: inspect_schema, column_types, paging_limits, conversion_cheat_sheet\n" +
            "XML schema via resources/read: schema://fetchxml")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            string? mode = null,
            [Description("FetchXML (no top/count/page/paging-cookie), SQL SELECT or search keywords (1-100 chars). Omit for search_status.")] string? query = null,
            [Description("Default/max: fetchxml 5000/5000, sql 5000/50000, search 50/100")] int? max_records = null,
            [Description("fetchxml/sql: page to max_records, default first page")] bool? get_all = null,
            [Description("fetchxml only: opaque continuation_token returned by a previous page (cannot combine with get_all=true)")] string? continuation_token = null,
            [Description("search: CSV display/logical names. Empty: all")] string? entities = null,
            [Description("search: post-search OData")] string? filter = null,
            [Description("sql: compact (default) strips annotations/etag; full keeps them. search/search_status: compact default, full saves .devkit/{envId}/search/")] string? detail_level = null,
            [Description("fetchxml/sql: auto saves JSON above 500 rows or 24 KB to .devkit/{envId}/exports/. import_json for manage_data bulk upsert")] string? export_format = null,
            [Description("fetchxml/sql export: keep GUID (default true)")] bool? include_id = null,
            [Description("csv/import_json: map createdon to overriddencreatedon where supported, always strip createdon")] bool? preserve_createdon = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(mode))
                return Task.FromResult(Error("mode is required.", "Valid values: 'fetchxml', 'sql', 'search', 'search_status'."));

            var normalizedMode = mode.Trim().ToLowerInvariant();
            if (normalizedMode is not ("fetchxml" or "sql" or "search" or "search_status"))
                return Task.FromResult(Error($"Invalid mode '{mode.Trim()}'.", "Valid values: 'fetchxml', 'sql', 'search', 'search_status'."));

            if (!string.IsNullOrWhiteSpace(continuation_token) && normalizedMode != "fetchxml")
                return Task.FromResult(Error("continuation_token is only supported for mode='fetchxml'.",
                    "Omit continuation_token when using sql, search, or search_status."));

            return McpToolInvocation.InvokeAsync(connections, env, conn => normalizedMode switch
            {
                "fetchxml" => new ExecuteFetchXmlTool(conn.OrgService) { _envFolder = conn.EnvFolderName, _envHost = conn.EnvironmentHost ?? "", _metadataService = conn.Metadata }
                    .ExecuteWithExportAsync(server, query ?? "", max_records ?? 5000, get_all ?? false, export_format ?? "auto", include_id ?? true, cancellationToken, preserve_createdon ?? false, continuation_token),
                "sql" => new ExecuteSqlTool(conn.WebApi, conn.Metadata) { _envFolder = conn.EnvFolderName }
                    .ExecuteWithExportAsync(server, query ?? "", max_records ?? 5000, get_all ?? false, export_format ?? "auto", include_id ?? true, cancellationToken, preserve_createdon ?? false, detail_level),
                "search" => new SearchRecordsTool(conn.OrgService, conn.Options, conn.WebApi) { _envFolder = conn.EnvFolderName }
                    .search_records(server, "search", query ?? "", entities ?? "", max_records ?? 50, filter ?? "", detail_level ?? "compact"),
                _ => new SearchRecordsTool(conn.OrgService, conn.Options, conn.WebApi) { _envFolder = conn.EnvFolderName }
                    .search_records(server, "status", "", "", 50, "", detail_level ?? "compact")
            }, cancellationToken);
        }
    }
}
