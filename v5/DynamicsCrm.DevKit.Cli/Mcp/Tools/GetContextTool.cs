#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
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
    public sealed class GetContextTool(IMcpConnectionResolver connections) : McpToolBase
    {
        [McpServerTool(
            Name = "get_context",
            Title = "Inspect identity, .env groups, built-in playbooks, or parse URL",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Inspect the active Dataverse identity/runtime, list .env connection groups or built-in workflow playbooks offline, render a playbook, or parse a Dataverse URL/GUID.\n\n" +
            "ACTIONS:\n" +
            "- 'whoami' (default): verify live user, org, direct roles, dry-run policy, and DevKit runtime\n" +
            "- 'connections': list .env connection groups, aliases, startup selection, and per-group policy offline\n" +
            "- 'prompts': list built-in playbooks offline (debug_plugin_error, dynamic_ribbon_flyout, entity_erd, impact_analysis, pre_release_audit, scaffold_dialog, scaffold_mda_module, security_troubleshoot, solution_rea); pass input='<name>' (and optional arguments) to render one\n" +
            "- 'parse_url': parse a main.aspx, Web API, maker/admin portal, or legacy URL (or raw GUID) into entity + recordId")]
        public Task<CallToolResult> InvokeAsync(
            [Description("'whoami' (default), 'connections' (offline), 'prompts' (offline), or 'parse_url'.")] string? action = "whoami",
            [Description("For action='parse_url': Dataverse URL or GUID. For action='prompts': optional prompt name (or 'prompt://<name>') to render.")] string? input = null,
            [Description("Optional JSON object of prompt arguments for action='prompts' when input is a prompt name.")] JsonNode? arguments = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default,
            McpServer? server = null)
        {
            var normalizedAction = string.IsNullOrWhiteSpace(action)
                ? "whoami"
                : action.Trim().ToLowerInvariant();

            switch (normalizedAction)
            {
                case "connections":
                    if (!string.IsNullOrWhiteSpace(env))
                        return Task.FromResult(Error(
                            "env is not used with action='connections'.",
                            "Call get_context(action='connections') without env to list all configured .env connection groups."));
                    return Task.FromResult(new ConnectionListTool(connections).connection_list());

                case "prompts":
                    if (!string.IsNullOrWhiteSpace(env))
                        return Task.FromResult(Error(
                            "env is not used with action='prompts'.",
                            "Call get_context(action='prompts') without env to list or render built-in workflow playbooks offline."));
                    return Task.FromResult(string.IsNullOrWhiteSpace(input)
                        ? DevKitPromptCatalog.ListPromptsResult()
                        : DevKitPromptCatalog.RenderPromptResult(input, arguments));

                case "whoami":
                    return McpToolInvocation.InvokeAsync(connections, env, async conn =>
                    {
                        var workspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);
                        var worker = new WhoAmITool(conn.OrgService, conn.Context, conn.ConnectionInfo)
                        {
                            RoutingEnvId = conn.EnvId,
                            EnvFolderName = conn.EnvFolderName,
                            _workspaceFolder = workspaceFolder
                        };
                        return worker.whoami();
                    }, cancellationToken);

                case "parse_url":
                    if (!ParseRecordUrlTool.NeedsOrgService(input ?? ""))
                        return Task.FromResult(new ParseRecordUrlTool(null!).parse_record_url(input ?? ""));
                    return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    {
                        var worker = new ParseRecordUrlTool(conn.OrgService);
                        return Task.FromResult(worker.parse_record_url(input ?? ""));
                    }, cancellationToken);

                default:
                    return Task.FromResult(Error(
                        $"Invalid action '{action?.Trim()}'.",
                        "Valid values: 'whoami', 'connections', 'prompts', 'parse_url'."));
            }
        }
    }
}
