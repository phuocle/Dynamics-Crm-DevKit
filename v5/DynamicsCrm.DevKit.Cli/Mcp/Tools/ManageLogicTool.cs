#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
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
    public sealed class ManageLogicTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] CustomApiKeys =
        [
            "display_name", "description", "binding_type", "is_function", "is_private",
            "allowed_custom_processing_step_type", "workflow_sdk_step_enabled",
            "execute_privilege_name", "request_parameters", "response_properties",
            "include_microsoft", "status", "max_records", "backup_path",
            "arguments_json", "record_id", "redact_fields"
        ];

        private static readonly string[] FunctionKeys =
        [
            "definition_json", "arguments_json", "record_id", "max_records", "include_managed"
        ];
        private static readonly string[] AutomationStateKeys = [];
        private static readonly string[] AutomationUndoKeys = ["backup_path"];
        private static readonly string[] BusinessRuleAuthoringKeys =
        [
            "definition", "definition_json", "activate", "include_xaml", "expected_version"
        ];

        [McpServerTool(
            Name = "manage_logic",
            Title = "Manage Dataverse Custom APIs, Power Fx functions, and automation lifecycle",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Manage Custom API definitions, Dataverse Power Fx functions, and automation activation.\n" +
            "- 'custom_api': list | detail | create | update | delete | undo | invoke\n" +
            "- 'function': list | detail | validate | invoke (create/update/delete gated)\n" +
            "- 'business_rule': validate | create | update | activate | deactivate | delete | undo\n" +
            "- 'flow' | 'workflow': activate | deactivate | delete | undo (Draft-state recreate from backup)\n" +
            "- 'bpf': activate | deactivate | delete (JSON backup only; undo not supported due to backing-entity lifecycle)\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://server_logic_guide | sections: custom_api, function, business_rule_authoring; activate/deactivate=set_state\n" +
            "Inspection: inspect_automation.")]
        public Task<CallToolResult> InvokeAsync(
            string? resource = null,
            string? action = null,
            [Description("API/function display/unique name or GUID; optional business_rule name override")] string? name = null,
            [Description("custom_api bound or business_rule target table display/logical name")] string? entity_name = null,
            [Description("Unmanaged solution Display or unique name.")] string? solution_name = null,
            [Description("invoke: arguments_json, record_id if bound. function: definition_json. business_rule: definition, activate, include_xaml, expected_version.")] JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            [Description("Automation definition GUID (activate/deactivate/delete and business_rule update).")] string? id = null,
            McpServer? server = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'custom_api', 'function', 'flow', 'workflow', 'business_rule', 'bpf'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            var p = McpPayload.From(payload);
            if (normalizedResource is "flow" or "workflow" or "business_rule" or "bpf")
            {
                var stateAction = action?.Trim().ToLowerInvariant();
                if (normalizedResource == "business_rule" && stateAction is "validate" or "create" or "update")
                {
                    var brKeyError = p.ValidateAllowedKeys(BusinessRuleAuthoringKeys, "manage_logic(business_rule)", "docs://server_logic_guide",
                        ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                    if (brKeyError != null)
                        return Task.FromResult(brKeyError);

                    Guid? existingBrId = null;
                    if (stateAction == "update")
                    {
                        if (!Guid.TryParse(id?.Trim(), out var parsedBrId) || parsedBrId == Guid.Empty)
                            return Task.FromResult(Error("id must be a non-empty business rule definition GUID for 'update'.",
                                "Use inspect_automation(resource='business_rules') to find the ruleId."));
                        existingBrId = parsedBrId;
                    }
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(id))
                            return Task.FromResult(Error($"business_rule '{stateAction}' does not accept id. Omit id and pass entity_name and payload.definition."));
                        if (string.IsNullOrWhiteSpace(entity_name))
                            return Task.FromResult(Error($"entity_name is required for business_rule '{stateAction}'.",
                                "Pass the target table logical or display name in entity_name."));
                    }

                    return McpToolInvocation.InvokeAsync(connections, env, async conn =>
                    {
                        try
                        {
                            return await BusinessRuleAuthoring.RunAsync(
                                conn,
                                stateAction,
                                entity_name,
                                name,
                                solution_name,
                                existingBrId,
                                p,
                                () => Helper.WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                                cancellationToken).ConfigureAwait(false);
                        }
                        catch (ArgumentException ex)
                        {
                            return Error(ex.Message, "Check payload types and retry. See docs://server_logic_guide (section: business_rule_authoring).");
                        }
                    }, cancellationToken);
                }

                if (normalizedResource == "bpf" && stateAction == "undo")
                    return Task.FromResult(Error("BPF action must be 'activate', 'deactivate', or 'delete'."));
                if (stateAction == "undo")
                {
                    if (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                        return Task.FromResult(Error("Automation undo uses payload.backup_path only. Omit name, entity_name, and solution_name."));
                    var undoKeyError = p.ValidateAllowedKeys(AutomationUndoKeys, $"manage_logic({normalizedResource})", "docs://server_logic_guide",
                        ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                    if (undoKeyError != null)
                        return Task.FromResult(undoKeyError);
                    return McpToolInvocation.InvokeAsync(connections, env, conn =>
                        AutomationDelete.UndoAsync(conn, normalizedResource, p.GetNullableString("backup_path"),
                            () => Helper.WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                            cancellationToken), cancellationToken);
                }
                if (stateAction is not ("activate" or "deactivate" or "delete"))
                    return Task.FromResult(Error(normalizedResource switch
                    {
                        "bpf" => "BPF action must be 'activate', 'deactivate', or 'delete'.",
                        "business_rule" => "Business rule action must be 'validate', 'create', 'update', 'activate', 'deactivate', 'delete', or 'undo'.",
                        _ => "Automation action must be 'activate', 'deactivate', 'delete', or 'undo'."
                    }));
                if (!Guid.TryParse(id?.Trim(), out var workflowId) || workflowId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty process definition GUID.",
                        "Use inspect_automation to find the workflowid for the requested resource."));
                if (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Automation actions use id only. Omit name, entity_name, and solution_name."));
                var automationKeyError = p.ValidateAllowedKeys(AutomationStateKeys, $"manage_logic({normalizedResource})", "docs://server_logic_guide",
                    ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                if (automationKeyError != null)
                    return Task.FromResult(automationKeyError);
                if (stateAction == "delete")
                {
                    return McpToolInvocation.InvokeAsync(connections, env, conn =>
                        AutomationDelete.RunAsync(conn, normalizedResource, workflowId,
                            Helper.InteractiveConfirmation.FormHandler(server),
                            () => Helper.WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                            cancellationToken), cancellationToken);
                }
                return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    AutomationState.Set(conn, normalizedResource, workflowId, stateAction, false,
                        cancellationToken)), cancellationToken);
            }

            if (normalizedResource is not ("custom_api" or "function"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'custom_api', 'function', 'flow', 'workflow', 'business_rule', 'bpf'."));

            var effectiveName = !string.IsNullOrWhiteSpace(name) ? name.Trim() : (id?.Trim() ?? "");

            var allowedKeys = normalizedResource == "custom_api" ? CustomApiKeys : FunctionKeys;
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_logic({normalizedResource})", "docs://server_logic_guide",
                ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
            if (keyError != null)
                return Task.FromResult(keyError);

            return McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    if (normalizedResource == "custom_api")
                    {
                        return await new ManageCustomApiTool(conn.OrgService, conn.Options, conn.Context)
                        {
                            AskUser = Helper.InteractiveConfirmation.FormHandler(server),
                            EnvironmentLabel = conn.EnvFolderName,
                            EnvironmentHost = conn.EnvironmentHost,
                            WorkspaceFolder = await Helper.WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false)
                        }.manage_custom_api_async(
                            action ?? "",
                            effectiveName,
                            entity_name ?? "",
                            solution_name ?? "",
                            p.GetString("display_name"),
                            p.GetString("description"),
                            p.GetString("binding_type"),
                            p.GetNullableBool("is_function"),
                            p.GetNullableBool("is_private"),
                            p.GetString("allowed_custom_processing_step_type"),
                            p.GetNullableBool("workflow_sdk_step_enabled"),
                            p.GetString("execute_privilege_name"),
                            p.GetJsonString("request_parameters"),
                            p.GetJsonString("response_properties"),
                            p.GetBool("include_microsoft", false),
                            p.GetString("status", "active"),
                            p.GetInt("max_records", 100),
                            cancellationToken,
                            backup_path: p.GetString("backup_path"),
                            arguments_json: p.GetJsonString("arguments_json"),
                            record_id: p.GetString("record_id"),
                            redact_fields: p.GetJsonString("redact_fields")).ConfigureAwait(false);
                    }

                    return new ManageFunctionTool(conn.OrgService, conn.Options, conn.Context).manage_function(
                        action ?? "",
                        effectiveName,
                        solution_name ?? "",
                        p.GetJsonString("definition_json"),
                        p.GetJsonString("arguments_json"),
                        p.GetString("record_id"),
                        p.GetInt("max_records", 50),
                        p.GetBool("include_managed", false));
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check payload types and retry. See the tool description for optional docs://server_logic_guide sections.");
                }
            }, cancellationToken);
        }
    }
}
