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
            "Read-only Dataverse data queries via FetchXML, SQL SELECT, or Dataverse Relevance Search.\n\n" +
            "MODES:\n" +
            "- 'fetchxml': deterministic FetchXML query (single-page or bounded auto-paging)\n" +
            "- 'sql': Dataverse Web API SQL SELECT subset (JOINs, aggregates, WHERE, ORDER BY; no SELECT *)\n" +
            "- 'search': keyword relevance search across searchable tables (detail_level='full' saves raw payload under .devkit/{envId}/search/)\n" +
            "- 'search_status': diagnose Dataverse Search provisioning and entity index readiness (for table/Quick Find index config, use manage_admin(resource='search_index', action='status'))\n\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://data_operations_guide | sections: fetchxml_query; search_syntax\n" +
            "- docs://instructions_for_sql | sections: inspect_schema, column_types, paging_limits, conversion_cheat_sheet\n" +
            "XML schema via resources/read: schema://fetchxml")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            [Description("Required: 'fetchxml', 'sql', 'search', or 'search_status'.")] string? mode = null,
            [Description("Required for fetchxml (<fetch>...), sql (SELECT ...), or search (1-100 chars keyword query). Omit for search_status. (For fetchxml, do NOT put top, count, page, or paging-cookie attributes inside <fetch>; use max_records and get_all instead.)")] string? query = null,
            [Description("Max rows. Defaults: fetchxml 5000 (1-5000), sql 5000 (1-50000), search 50 (1-100).")] int? max_records = null,
            [Description("fetchxml/sql only: true = auto-page until max_records; false (default) = first page only.")] bool? get_all = null,
            [Description("search only: comma-separated Display Names or logical names (e.g. 'Account,contact'). Empty = all searchable.")] string? entities = null,
            [Description("search only: OData filter applied after search, e.g. 'statecode eq 0'.")] string? filter = null,
            [Description("sql/search/search_status: 'full' (sql default, preserves OData annotations/etag; search saves raw payload under .devkit/{envId}/search/) or 'compact' (search default; sql strips @OData/@Microsoft.Dynamics.CRM annotations and @odata.etag).")] string? detail_level = null,
            [Description("fetchxml/sql export: 'auto' (default, saves JSON to .devkit/{envId}/exports/ when >500 rows), 'none', 'csv', 'json', or 'import_json' (exact syntax for manage_data bulk upsert).")] string? export_format = null,
            [Description("fetchxml/sql export: true (default) preserves record GUID (<entity>id) for migration; false omits primary key GUID.")] bool? include_id = null,
            [Description("fetchxml/sql export (import_json/csv): true maps source 'createdon' to writable 'overriddencreatedon' (ISO 8601 UTC) when the table supports it, while still stripping read-only 'createdon'. Default false.")] bool? preserve_createdon = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(mode))
                return Task.FromResult(Error("mode is required.", "Valid values: 'fetchxml', 'sql', 'search', 'search_status'."));

            var normalizedMode = mode.Trim().ToLowerInvariant();
            if (normalizedMode is not ("fetchxml" or "sql" or "search" or "search_status"))
                return Task.FromResult(Error($"Invalid mode '{mode.Trim()}'.", "Valid values: 'fetchxml', 'sql', 'search', 'search_status'."));

            return McpToolInvocation.InvokeAsync(connections, env, conn => normalizedMode switch
            {
                "fetchxml" => new ExecuteFetchXmlTool(conn.OrgService) { _envFolder = conn.EnvFolderName, _metadataService = conn.Metadata }
                    .ExecuteWithExportAsync(server, query ?? "", max_records ?? 5000, get_all ?? false, export_format ?? "auto", include_id ?? true, cancellationToken, preserve_createdon ?? false),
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
