#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class InspectDiagnosticsTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] AuditOptionKeys = ["user_filter", "operation", "attribute_name", "from_date", "to_date"];
        private static readonly string[] PluginTraceOptionKeys = ["type_name", "message_name", "mode"];
        private static readonly string[] SystemJobOptionKeys = ["status", "operation_type", "name_filter"];
        private static readonly string[] RecordAccessOptionKeys = ["user_id", "team_id"];
        private static readonly string[] HealthCheckOptionKeys = ["solution_name", "checks", "severity_filter"];

        [McpServerTool(
            Name = "inspect_diagnostics",
            Title = "Inspect audit history, traces, system jobs, record access, POA, and health checks",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Inspect Dataverse runtime diagnostics, execution traces, audit history, and pre-release health checks.\n\n" +
            "RESOURCES:\n" +
            "- 'audit': browse recent audit events or inspect field-level changes for one record (record_id + entity_name)\n" +
            "- 'plugin_traces': list recent plugin trace logs or inspect one trace by record_id\n" +
            "- 'system_jobs': list asynchronous system jobs (default status='failed') or inspect one job by record_id\n" +
            "- 'record_access': inspect direct shares for entity_name + record_id and effective rights for one optional User or Team\n" +
            "- 'poa_report': count Activity POA rows by type and access source\n" +
            "- 'health_check': pre-release audit for active layers, missing dependencies, unfiltered Update plugins, empty env vars, and audit/trace summary\n\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://data_operations_guide | sections: record_access, poa_report\n" +
            "Cross-refs: Cloud Flow runs -> inspect_automation(resource='flows', id='<guid>', options={action:'runs'}); Audit config -> manage_admin(resource='audit', action='status').")]
        public Task<CallToolResult> InvokeAsync(
            [Description("Required: 'audit', 'plugin_traces', 'system_jobs', 'record_access', 'poa_report', or 'health_check'.")] string? resource = null,
            [Description("Record/trace/job GUID. Required for record_access; optional detail selector for audit (+ entity_name), plugin_traces, system_jobs, or poa_report.")] string? record_id = null,
            [Description("Entity Display/logical name (required for record_access and for audit with record_id). For poa_report, omit to include all Activity types.")] string? entity_name = null,
            [Description("Lookback minutes (max 43200). Defaults: audit=1440, plugin_traces=60, system_jobs=1440.")] int? minutes_ago = null,
            [Description("List cap (default 50; max: audit/system_jobs/record_access=500, plugin_traces=200).")] int? max_records = null,
            [Description("GUID to trace one request across plugin_traces or system_jobs.")] string? correlation_id = null,
            [Description("Resource filters. audit: {user_filter, operation, attribute_name, from_date, to_date}. plugin_traces: {type_name, message_name, mode}. system_jobs: {status, operation_type, name_filter}. record_access: {user_id or team_id}. health_check: {solution_name, checks, severity_filter}.")] JsonObject? options = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error(
                    "resource is required.",
                    "Valid values: 'audit', 'plugin_traces', 'system_jobs', 'record_access', 'poa_report', 'health_check'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("audit" or "plugin_traces" or "system_jobs" or "record_access" or "poa_report" or "health_check"))
                return Task.FromResult(Error(
                    $"Invalid resource '{resource.Trim()}'.",
                    "Valid values: 'audit', 'plugin_traces', 'system_jobs', 'record_access', 'poa_report', 'health_check'."));

            var payload = McpPayload.From(options);
            var allowedKeys = normalizedResource switch
            {
                "audit" => AuditOptionKeys,
                "plugin_traces" => PluginTraceOptionKeys,
                "record_access" => RecordAccessOptionKeys,
                "poa_report" => Array.Empty<string>(),
                "health_check" => HealthCheckOptionKeys,
                _ => SystemJobOptionKeys
            };
            var keyError = payload.ValidateAllowedKeys(allowedKeys, $"inspect_diagnostics({normalizedResource})",
                normalizedResource is "record_access" or "poa_report" ? "docs://data_operations_guide" : null);
            if (keyError != null)
                return Task.FromResult(keyError);

            return McpToolInvocation.InvokeAsync(connections, env, conn =>
            {
                try
                {
                    var result = normalizedResource switch
                    {
                        "audit" => new GetAuditHistoryTool(conn.OrgService).get_audit_history(
                            entity_name ?? "",
                            record_id ?? "",
                            minutes_ago ?? 1440,
                            payload.GetString("user_filter", ""),
                            payload.GetString("operation", ""),
                            payload.GetString("attribute_name", ""),
                            max_records ?? 50,
                            payload.GetString("from_date", ""),
                            payload.GetString("to_date", "")),

                        "plugin_traces" => new GetPluginTraceLogsTool(conn.OrgService).get_plugin_trace_logs(
                            record_id ?? "",
                            payload.GetString("type_name", ""),
                            entity_name ?? "",
                            payload.GetString("message_name", ""),
                            payload.GetString("mode", ""),
                            correlation_id ?? "",
                            minutes_ago ?? 0,
                            max_records ?? 50),

                        "record_access" => RecordAccessInspector.Inspect(conn.OrgService, entity_name, record_id,
                            payload.GetNullableString("user_id"), payload.GetNullableString("team_id"), max_records ?? 50),

                        "poa_report" => ActivityPoaReport.Inspect(conn.OrgService, entity_name, record_id, cancellationToken),

                        "health_check" => HealthCheckInspector.Inspect(conn.OrgService, payload, cancellationToken),

                        _ => new GetSystemJobsTool(conn.OrgService).get_system_jobs(
                            record_id ?? "",
                            entity_name ?? "",
                            payload.GetString("status", "failed"),
                            payload.GetString("operation_type", ""),
                            payload.GetString("name_filter", ""),
                            correlation_id ?? "",
                            minutes_ago ?? 0,
                            max_records ?? 50)
                    };
                    return Task.FromResult(result);
                }
                catch (ArgumentException ex)
                {
                    return Task.FromResult(Error(ex.Message, "Check options types and retry."));
                }
            }, cancellationToken);
        }
    }
}
