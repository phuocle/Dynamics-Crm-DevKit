#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Automation;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class InspectAutomationTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] PluginOptionKeys =
        [
            "message_name", "type_name", "stage", "mode", "active_only",
            "include_images", "include_config", "download", "package_id", "package_name"
        ];
        private static readonly string[] WorkflowOptionKeys = ["mode", "trigger_field"];
        private static readonly string[] FlowOptionKeys = ["action", "owner_filter", "status_filter", "minutes_ago", "include_definition", "run_id", "action_name"];
        private static readonly string[] BpfOptionKeys = ["include_stages", "include_details"];
        private static readonly string[] BusinessRuleOptionKeys = [];
        private static readonly string[] MessageOptionKeys = ["include_custom_actions"];

        [McpServerTool(
            Name = "inspect_automation",
            Title = "Inspect plugins, workflows, cloud flows, BPFs, business rules, SLAs, duplicate rules, and SDK messages",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Inspect Dataverse server logic and automation. Use id for definition detail, message name for SDK detail.\n" +
            "- 'plugins': assemblies, types, steps, images, DLL/.nupkg download\n" +
            "- 'workflows': classic, decompiled XAML\n" +
            "- 'flows': Power Automate. With id: include_definition, options.action='runs', or options.action='action_io' (requires run_id + action_name; respects secureInputs/secureOutputs)\n" +
            "- 'bpfs': Business Process Flows, stages, steps, branches, and security roles\n" +
            "- 'business_rules': client DSL for entity_name\n" +
            "- 'slas': Service Level Agreements and items\n" +
            "- 'duplicate_rules': detection rules and conditions\n" +
            "- 'messages': SDK messages and legacy Custom Actions. Inspect/convert ONE action at a time in detail.\n" +
            "Custom APIs and Power Fx: manage_logic.\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://server_logic_guide | sections: tool_overview, list_vs_detail; plugins, workflows, flows; bpfs, business_rules, messages")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            string? resource = null,
            [Description("Display/logical name. Required for business_rules. messages: none/empty for global")] string? entity_name = null,
            [Description("Detail GUID or assembly GUID to download")] string? id = null,
            [Description("Assembly, workflow/flow filter, BPF or message (detail)")] string? name = null,
            [Description("Defaults active for workflows/flows, all for bpfs/business_rules")] string? status = null,
            [Description("List cap. Defaults: plugins/messages=100, others=50.")] int? max_records = null,
            JsonObject? options = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error(
                    "resource is required.",
                    "Valid values: 'plugins', 'workflows', 'flows', 'bpfs', 'business_rules', 'slas', 'duplicate_rules', 'messages'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("plugins" or "workflows" or "flows" or "bpfs" or "business_rules" or "slas" or "duplicate_rules" or "messages"))
                return Task.FromResult(Error(
                    $"Invalid resource '{resource.Trim()}'.",
                    "Valid values: 'plugins', 'workflows', 'flows', 'bpfs', 'business_rules', 'slas', 'duplicate_rules', 'messages'."));

            var payload = McpPayload.From(options);
            var allowedKeys = normalizedResource switch
            {
                "plugins" => PluginOptionKeys,
                "workflows" => WorkflowOptionKeys,
                "flows" => FlowOptionKeys,
                "bpfs" => BpfOptionKeys,
                "business_rules" or "slas" or "duplicate_rules" => BusinessRuleOptionKeys,
                _ => MessageOptionKeys
            };
            var keyError = payload.ValidateAllowedKeys(allowedKeys, $"inspect_automation({normalizedResource})", "docs://server_logic_guide",
                ["resource", "entity_name", "id", "name", "status", "max_records", "env"]);
            if (keyError != null)
                return Task.FromResult(keyError);

            var includeFlowDefinition = false;
            if (normalizedResource == "flows" && payload.HasKey("include_definition"))
            {
                var includeDefinition = payload.GetJsonElement("include_definition");
                if (includeDefinition?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Task.FromResult(Error("options.include_definition must be a JSON Boolean."));
                includeFlowDefinition = includeDefinition.Value.GetBoolean();
            }

            return McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    return normalizedResource switch
                    {
                        "plugins" => await new GetPluginsTool(conn.OrgService) { _envFolder = conn.EnvFolderName }.get_plugins(
                            name ?? "",
                            entity_name ?? "",
                            payload.GetString("message_name", ""),
                            payload.GetString("type_name", ""),
                            payload.GetBool("include_images", true),
                            payload.GetBool("include_config", false),
                            payload.GetString("stage", ""),
                            payload.GetString("mode", ""),
                            payload.GetBool("active_only", true),
                            max_records ?? 100,
                            payload.GetBool("download", false),
                            id ?? "",
                            server,
                            payload.GetString("package_id", ""),
                            payload.GetString("package_name", "")).ConfigureAwait(false),

                        "workflows" => new GetWorkflowsTool(conn.OrgService).get_workflows(
                            id ?? "",
                            entity_name ?? "",
                            payload.GetString("mode", ""),
                            status ?? "active",
                            payload.GetString("trigger_field", ""),
                            name ?? "",
                            max_records ?? 50),

                        "flows" => new GetFlowsTool(conn.OrgService)
                        {
                            EnvironmentLabel = conn.EnvFolderName
                        }.get_flows(
                            id ?? "",
                            payload.GetString("action", "list"),
                            name ?? "",
                            payload.GetString("owner_filter", ""),
                            status ?? "active",
                            payload.GetString("status_filter", ""),
                            payload.GetInt("minutes_ago", 1440),
                            max_records ?? 50,
                            includeFlowDefinition,
                            run_id: payload.GetString("run_id", ""),
                            action_name: payload.GetString("action_name", "")),

                        "bpfs" => new GetBusinessProcessFlowsTool(conn.OrgService).get_business_process_flows(
                            id,
                            name,
                            entity_name,
                            status ?? "all",
                            payload.GetBool("include_stages", false) || payload.GetBool("include_details", false),
                            max_records ?? 50),

                        "business_rules" => new GetBusinessRulesTool(conn.OrgService).get_business_rules(
                            entity_name ?? "",
                            id ?? "",
                            status ?? "",
                            max_records ?? 50),

                        "slas" => EnterpriseRulesInspector.InspectSlas(
                            conn.OrgService,
                            id,
                            entity_name,
                            name,
                            status,
                            max_records ?? 50),

                        "duplicate_rules" => EnterpriseRulesInspector.InspectDuplicateRules(
                            conn.OrgService,
                            id,
                            entity_name,
                            name,
                            status,
                            max_records ?? 50),

                        _ => await new GetMessagesTool(conn.Metadata, conn.OrgService).get_messages(
                            string.IsNullOrWhiteSpace(entity_name) ? "none" : entity_name,
                            name ?? "",
                            payload.GetBool("include_custom_actions", true),
                            max_records ?? 100).ConfigureAwait(false)
                    };
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check options types and retry.");
                }
            }, cancellationToken);
        }
    }
}
