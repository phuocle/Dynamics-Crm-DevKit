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
        private static readonly string[] PoaReportOptionKeys = ["scope", "top_n", "cursor"];
        private static readonly string[] WorkflowLogOptionKeys = ["action", "workflow_id", "instance_id", "asyncoperation_id", "status", "from_date", "to_date", "cursor"];
        private static readonly string[] HealthCheckOptionKeys = ["solution_name", "checks", "severity_filter", "include_findings"];

        [McpServerTool(
            Name = "inspect_diagnostics",
            Title = "Inspect audit history, traces, system jobs, record access, POA, and health checks",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Inspect Dataverse diagnostics, audit history and pre-release health.\n" +
            "- 'audit': events or field changes (record_id + entity_name)\n" +
            "- 'plugin_traces' and 'system_jobs': list or detail by record_id. Jobs default to failed.\n" +
            "- 'record_access': direct shares and effective user/team rights\n" +
            "- 'poa_report': POA counts for Activity, regular table (scope='table'), or org-wide top_n (scope='organization')\n" +
            "- 'workflow_log': Classic workflow execution step logs (list, steps, detail) with redacted errors and cursor paging\n" +
            "- 'health_check': active layers, dependencies, unfiltered Update plugins, empty env vars, audit/trace\n" +
            "Cloud runs: inspect_automation flows. Audit config: manage_admin audit.\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://data_operations_guide | sections: record_access, poa_report, workflow_log")]
        public Task<CallToolResult> InvokeAsync(
            string? resource = null,
            [Description("Detail GUID: trace, job, poa_report or audit (+entity_name). Required for record_access")] string? record_id = null,
            [Description("Display/logical name for record_access and audit detail. Omit for all POA activities")] string? entity_name = null,
            [Description("Max 43200. Default 1440, plugin_traces 60")] int? minutes_ago = null,
            [Description("Default 50. Max audit/system_jobs/record_access 500, plugin_traces 200")] int? max_records = null,
            [Description("GUID to trace one request across plugin_traces or system_jobs.")] string? correlation_id = null,
            JsonObject? options = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error(
                    "resource is required.",
                    "Valid values: 'audit', 'plugin_traces', 'system_jobs', 'record_access', 'poa_report', 'workflow_log', 'health_check'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("audit" or "plugin_traces" or "system_jobs" or "record_access" or "poa_report" or "workflow_log" or "health_check"))
                return Task.FromResult(Error(
                    $"Invalid resource '{resource.Trim()}'.",
                    "Valid values: 'audit', 'plugin_traces', 'system_jobs', 'record_access', 'poa_report', 'workflow_log', 'health_check'."));

            var payload = McpPayload.From(options);
            var allowedKeys = normalizedResource switch
            {
                "audit" => AuditOptionKeys,
                "plugin_traces" => PluginTraceOptionKeys,
                "record_access" => RecordAccessOptionKeys,
                "poa_report" => PoaReportOptionKeys,
                "workflow_log" => WorkflowLogOptionKeys,
                "health_check" => HealthCheckOptionKeys,
                _ => SystemJobOptionKeys
            };
            var keyError = payload.ValidateAllowedKeys(allowedKeys, $"inspect_diagnostics({normalizedResource})",
                normalizedResource is "record_access" or "poa_report" or "workflow_log" ? "docs://data_operations_guide" : null,
                ["resource", "record_id", "entity_name", "minutes_ago", "max_records", "correlation_id", "env"]);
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

                        "poa_report" => ActivityPoaReport.Inspect(conn.OrgService, entity_name, record_id, payload, max_records, cancellationToken),

                        "workflow_log" => WorkflowLogInspector.Inspect(conn.OrgService, record_id, entity_name, minutes_ago, max_records, correlation_id, payload, cancellationToken),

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
