#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Command;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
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
    public sealed class ManageCommandingTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] RibbonKeys =
        [
            "operations", "ribbonxml", "backup_path", "publish_scope", "publish",
            "surface", "custom_only", "name_filter", "detail_level"
        ];

        private static readonly string[] CommandKeys =
        [
            "location", "app_id", "label", "onclick_type", "javascript_webresource",
            "javascript_function", "javascript_parameters", "font_icon", "icon_webresource", "tooltip_title",
            "tooltip_description", "sequence", "hidden", "app_name", "origin",
            "action_type", "name_filter", "include_rules", "include_children",
            "max_records", "items", "flyout_command_id", "scope", "uniquename", "backup_path", "expected_version", "publish", "continue_on_error",
            "formula_component_library_id", "formula_component_name", "formula_function_name", "powerfx_formula",
            "visibility_type", "visibility_component_library_id", "visibility_component_name", "visibility_function_name", "visibility_formula",
            "rule_id", "rule_name", "rule_type", "rule_definition",
            "parent_appaction_id", "button_sequence_priority"
        ];

        [McpServerTool(
            Name = "manage_commanding",
            Title = "Manage Dataverse classic ribbon buttons and modern command bar actions",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Dataverse command bar. DEFAULT to resource='ribbon' (classic RibbonDiffXml) for buttons, Ribbon Workbench and JS. Use resource='command' ONLY for explicit modern appaction, Power Fx command or Command Designer requests.\n" +
            "Before wiring JS, inspect the web resource and match handler and enable parameters exactly. Map parameters/enable_parameters/javascript_parameters explicitly. Pass [] for zero arguments.\n" +
            "- 'ribbon': list | buttons | detail | update | undo | rebuild_cache (entity ribbons & global ApplicationRibbon via entity_name='applicationribbon'; buttons, flyouts, tabs/groups/scaling, TabDisplayRules, Url actions, rules)\n" +
            "- 'command': list | detail | create | update | delete | revert | undo | hide | show | add_flyout | update_flyout | add_flyout_item | remove_flyout_item | add_split_button | update_split_button | set_visibility | list_rules | associate_rule | create_rule | update_rule | delete_rule | create_group | update_group | reorder_group | delete_group\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://instructions_for_manage_ribbon | sections: update=operation_contract, ribbon_js; ribbon_rules, ribbon_dependencies; dynamic_flyout\n" +
            "- docs://instructions_for_manage_command | sections: create, update, revert, delete; dependencies_publishing, visibility, flyout_split")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            string? resource = null,
            string? action = null,
            [Description("Display/logical name. Global ribbon: applicationribbon (alias global)")] string? entity_name = null,
            [Description("command: appaction GUID")] string? id = null,
            [Description("command: unmanaged display/unique name; ribbon list: solution filter")] string? solution_name = null,
            JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'ribbon' (classic default) or 'command' (modern appaction)."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("ribbon" or "command"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'ribbon' (classic default) or 'command' (modern appaction)."));

            var p = McpPayload.From(payload);
            var (allowedKeys, docUri) = normalizedResource == "ribbon"
                ? (RibbonKeys, "docs://instructions_for_manage_ribbon")
                : (CommandKeys, "docs://instructions_for_manage_command");
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_commanding({normalizedResource})", docUri,
                ["resource", "action", "entity_name", "id", "solution_name", "env"]);
            if (keyError != null)
                return Task.FromResult(keyError);

            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            if (normalizedResource == "command" && normalizedAction is "hide" or "show" && p.HasKey("items"))
            {
                var batchErr = CommandBatchHideShow.ValidateBatchEnvelope(
                    normalizedAction,
                    id,
                    p,
                    out var batchItems,
                    out var batchPublish,
                    out var continueOnError);
                if (batchErr != null)
                    return Task.FromResult(batchErr);

                return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    CommandBatchHideShow.RunAsync(
                        conn,
                        normalizedAction,
                        entity_name,
                        solution_name,
                        p,
                        batchItems!,
                        batchPublish,
                        continueOnError,
                        () => Helper.WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                        Helper.InteractiveConfirmation.FormHandler(server),
                        cancellationToken), cancellationToken);
            }

            return McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    var publish = p.GetBool("publish", true);
                    using var publishScope = publish ? null : PublishHelper.SuppressPublish();

                    if (normalizedResource == "ribbon")
                    {
                        return await new ManageRibbonTool(conn.OrgService, conn.Options, conn.Context)
                        {
                            _envFolder = conn.EnvFolderName,
                            _environmentHost = conn.EnvironmentHost
                        }.manage_ribbon(
                            server,
                            action ?? "",
                            entity_name ?? "",
                            p.GetJsonString("operations"),
                            p.GetString("ribbonxml"),
                            p.GetString("backup_path"),
                            solution_name ?? "",
                            p.GetString("surface"),
                            p.GetBool("custom_only", false),
                            p.GetString("name_filter"),
                            p.GetString("detail_level")).ConfigureAwait(false);
                    }

                    var labelArg = p.GetString("label");
                    if (string.IsNullOrWhiteSpace(labelArg)
                        && (string.Equals(action?.Trim(), "hide", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(action?.Trim(), "show", StringComparison.OrdinalIgnoreCase)))
                    {
                        labelArg = p.GetString("name");
                    }

                    return await new ManageCommandTool(conn.OrgService, conn.Options, conn.Context)
                    {
                        AskUser = Helper.InteractiveConfirmation.FormHandler(server),
                        EnvironmentLabel = conn.EnvFolderName,
                        EnvironmentHost = conn.EnvironmentHost,
                        WorkspaceFolder = await Helper.WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false)
                    }.manage_command_async(
                        action ?? "",
                        id ?? "",
                        entity_name ?? "",
                        p.GetString("location"),
                        p.GetString("app_id"),
                        labelArg,
                        p.GetString("onclick_type"),
                        p.GetString("javascript_webresource"),
                        p.GetString("javascript_function"),
                        p.GetString("font_icon"),
                        p.GetString("icon_webresource"),
                        p.GetString("tooltip_title"),
                        p.GetString("tooltip_description"),
                        p.GetInt("sequence", 0),
                        p.GetBool("hidden", false),
                        p.GetString("app_name"),
                        p.GetString("origin"),
                        p.GetString("action_type"),
                        p.GetString("name_filter"),
                        p.GetBool("include_rules", false),
                        p.GetBool("include_children", false),
                        p.GetInt("max_records", 50),
                        p.GetJsonString("items"),
                        p.GetString("flyout_command_id"),
                        p.GetString("scope"),
                        solution_name ?? "",
                        p.GetString("uniquename"),
                        cancellationToken,
                        backup_path: p.GetString("backup_path"),
                        expected_version: p.GetString("expected_version"),
                        javascript_parameters: p.GetJsonString("javascript_parameters"),
                        formula_component_library_id: p.GetString("formula_component_library_id"),
                        formula_component_name: p.GetString("formula_component_name"),
                        formula_function_name: p.GetString("formula_function_name"),
                        powerfx_formula: p.GetString("powerfx_formula"),
                        visibility_type: p.GetString("visibility_type"),
                        visibility_component_library_id: p.GetString("visibility_component_library_id"),
                        visibility_component_name: p.GetString("visibility_component_name"),
                        visibility_function_name: p.GetString("visibility_function_name"),
                        visibility_formula: p.GetString("visibility_formula"),
                        rule_id: p.GetString("rule_id"),
                        rule_name: p.GetString("rule_name"),
                        rule_type: p.GetString("rule_type"),
                        rule_definition: p.GetString("rule_definition"),
                        parent_appaction_id: p.GetString("parent_appaction_id"),
                        button_sequence_priority: p.GetInt("button_sequence_priority", 0)).ConfigureAwait(false);
                }
                catch (ArgumentException ex)
                {
                    var sectionHint = normalizedResource == "ribbon"
                        ? "Call read_instruction(name='docs://instructions_for_manage_ribbon', section='operation_contract')."
                        : "Call read_instruction(name='docs://instructions_for_manage_command', section='create').";
                    return Error(ex.Message, $"Check payload types and retry. {sectionHint}");
                }
            }, cancellationToken);
        }
    }
}
