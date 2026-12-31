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
            "definition", "definition_json", "activate", "expected_version"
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
            "Manage Custom API definitions, Classic Custom Actions, Dataverse Power Fx functions, duplicate detection rules, and automation lifecycle.\n" +
            "- 'custom_api': list | detail | create | update | delete | undo | invoke\n" +
            "- 'classic_action': list | detail | validate | create | update | activate | deactivate | delete (category=3; XAML authoring blocked with Designer/Solution guidance)\n" +
            "- 'function': list | detail | validate | invoke | list_automated | capabilities (create/update/delete & automated authoring gated; invoke supports scalars + Entity/EntityReference/Money/Picklist)\n" +
            "- 'business_rule': validate | create | update | activate | deactivate | delete | undo (flat IF/ELSE IF/ELSE only; blocks nested IF, BPF stage, and related-entity conditions)\n" +
            "- 'workflow': validate | create | update | execute_workflow | activate | deactivate | delete | undo (Draft-only authoring from template/exported XAML; Active on-demand execute_workflow)\n" +
            "- 'flow': validate_definition | create_definition | update_definition | run | resubmit | cancel | activate | deactivate | delete | undo (Draft-state authoring; run/resubmit/cancel require Power Automate Management external channel)\n" +
            "- 'bpf': validate | create_definition | update_definition | assign_roles | revoke_roles | activate | deactivate | delete (direct stage mutation & undo blocked)\n" +
            "- 'duplicate_rule': list | detail | create | update | publish | unpublish | delete (requires unpublish before update/delete)\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://server_logic_guide | sections: custom_api, classic_action, function; business_rule_authoring, workflow_authoring, duplicate_rule; activate/deactivate=set_state\n" +
            "Inspection: inspect_automation.")]
        public Task<CallToolResult> InvokeAsync(
            string? resource = null,
            string? action = null,
            [Description("API/function display/unique name or GUID; optional business_rule name override")] string? name = null,
            [Description("custom_api bound or business_rule target table display/logical name")] string? entity_name = null,
            [Description("Unmanaged solution Display or unique name.")] string? solution_name = null,
            [Description("invoke: arguments_json, record_id if bound. function: definition_json. business_rule: definition, activate, expected_version.")] JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            [Description("Automation definition GUID (activate/deactivate/delete and business_rule update).")] string? id = null,
            McpServer? server = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'custom_api', 'classic_action', 'function', 'flow', 'workflow', 'business_rule', 'bpf', 'duplicate_rule'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            var p = McpPayload.From(payload);

            if (normalizedResource == "classic_action")
            {
                var caKeyError = p.ValidateAllowedKeys(ClassicActionOperations.PayloadKeys, "manage_logic(classic_action)", "docs://server_logic_guide",
                    ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                if (caKeyError != null)
                    return Task.FromResult(caKeyError);

                return McpToolInvocation.InvokeAsync(connections, env, async conn =>
                {
                    try
                    {
                        return await ClassicActionOperations.RunAsync(
                            conn,
                            action ?? "",
                            id,
                            name,
                            entity_name,
                            solution_name,
                            p,
                            Helper.InteractiveConfirmation.FormHandler(server),
                            () => Helper.WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (ArgumentException ex)
                    {
                        return Error(ex.Message, "Check payload types and retry. See docs://server_logic_guide (section: classic_action).");
                    }
                }, cancellationToken);
            }

            if (normalizedResource == "duplicate_rule")
            {
                var drKeyError = p.ValidateAllowedKeys(DuplicateRuleOperations.PayloadKeys, "manage_logic(duplicate_rule)", "docs://server_logic_guide",
                    ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                if (drKeyError != null)
                    return Task.FromResult(drKeyError);

                return McpToolInvocation.InvokeAsync(connections, env, async conn =>
                {
                    try
                    {
                        return await DuplicateRuleOperations.RunAsync(
                            conn,
                            action ?? "",
                            id,
                            name,
                            entity_name,
                            p,
                            Helper.InteractiveConfirmation.FormHandler(server),
                            cancellationToken,
                            solution_name).ConfigureAwait(false);
                    }
                    catch (ArgumentException ex)
                    {
                        return Error(ex.Message, "Check payload types and retry. See docs://server_logic_guide (section: duplicate_rule).");
                    }
                }, cancellationToken);
            }

            if (normalizedResource is "flow" or "workflow" or "business_rule" or "bpf")
            {
                var stateAction = action?.Trim().ToLowerInvariant();
                if (normalizedResource == "workflow" && stateAction is "validate" or "create" or "update" or "execute_workflow")
                {
                    var wfAllowedKeys = stateAction == "execute_workflow"
                        ? ClassicWorkflowOperations.ExecuteKeys
                        : ClassicWorkflowOperations.AuthoringKeys;
                    var wfKeyError = p.ValidateAllowedKeys(wfAllowedKeys, $"manage_logic(workflow:{stateAction})", "docs://server_logic_guide",
                        ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                    if (wfKeyError != null)
                        return Task.FromResult(wfKeyError);

                    if (stateAction == "create")
                    {
                        if (!string.IsNullOrWhiteSpace(id))
                            return Task.FromResult(Error("workflow 'create' does not accept id. Omit id and pass name with payload.template_id or payload.xaml."));
                        if (string.IsNullOrWhiteSpace(name))
                            return Task.FromResult(Error("name is required for workflow 'create'.",
                                "Pass the new workflow display name in top-level name along with payload.template_id or payload.xaml."));
                    }
                    else if (stateAction is "update" or "execute_workflow")
                    {
                        if (!Guid.TryParse(id?.Trim(), out var parsedWfId) || parsedWfId == Guid.Empty)
                            return Task.FromResult(Error($"id must be a non-empty classic workflow GUID for '{stateAction}'.",
                                "Use inspect_automation(resource='workflows') to find the workflowid."));
                    }

                    return McpToolInvocation.InvokeAsync(connections, env, async conn =>
                    {
                        try
                        {
                            return await ClassicWorkflowOperations.RunAsync(
                                conn,
                                stateAction,
                                id,
                                name,
                                entity_name,
                                solution_name,
                                p,
                                cancellationToken).ConfigureAwait(false);
                        }
                        catch (ArgumentException ex)
                        {
                            return Error(ex.Message, "Check payload types and retry. See docs://server_logic_guide (section: workflow_authoring).");
                        }
                    }, cancellationToken);
                }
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

                if (normalizedResource == "flow" && stateAction is "validate_definition" or "create_definition" or "update_definition")
                {
                    var flowKeyError = p.ValidateAllowedKeys(CloudFlowAuthoringOperations.PayloadKeys, $"manage_logic(flow:{stateAction})", "docs://server_logic_guide",
                        ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                    if (flowKeyError != null)
                        return Task.FromResult(flowKeyError);

                    return McpToolInvocation.InvokeAsync(connections, env, async conn =>
                    {
                        try
                        {
                            return await CloudFlowAuthoringOperations.RunAsync(
                                conn, stateAction, id, name, solution_name, p,
                                () => Helper.WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                                cancellationToken).ConfigureAwait(false);
                        }
                        catch (ArgumentException ex)
                        {
                            return Error(ex.Message, "Check payload types and retry. See docs://server_logic_guide (section: flows).");
                        }
                    }, cancellationToken);
                }

                if (normalizedResource == "flow" && stateAction is "run" or "resubmit" or "cancel")
                {
                    var flowRunKeyError = p.ValidateAllowedKeys(CloudFlowRunControlOperations.RunControlPayloadKeys, $"manage_logic(flow:{stateAction})", "docs://server_logic_guide",
                        ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                    if (flowRunKeyError != null)
                        return Task.FromResult(flowRunKeyError);

                    return McpToolInvocation.InvokeAsync(connections, env, async conn =>
                    {
                        try
                        {
                            return await CloudFlowRunControlOperations.RunControlAsync(
                                conn, stateAction, id, p,
                                Helper.InteractiveConfirmation.FormHandler(server),
                                managementClient: null,
                                cancellationToken).ConfigureAwait(false);
                        }
                        catch (ArgumentException ex)
                        {
                            return Error(ex.Message, "Check payload types and retry. See docs://server_logic_guide (section: flows).");
                        }
                    }, cancellationToken);
                }

                if (normalizedResource == "bpf" && stateAction == "validate")
                {
                    var bpfKeyError = p.ValidateAllowedKeys(BpfGraphOperations.ValidatePayloadKeys, "manage_logic(bpf:validate)", "docs://server_logic_guide",
                        ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                    if (bpfKeyError != null)
                        return Task.FromResult(bpfKeyError);

                    return McpToolInvocation.InvokeAsync(connections, env, conn =>
                        BpfGraphOperations.RunAsync(conn, stateAction, id, name, entity_name, solution_name, p, cancellationToken),
                        cancellationToken);
                }

                if (normalizedResource == "bpf" && stateAction is "create_definition" or "update_definition" or "assign_roles" or "revoke_roles")
                {
                    var bpfAllowedKeys = stateAction is "assign_roles" or "revoke_roles"
                        ? BpfAuthoringOperations.RolePayloadKeys
                        : BpfAuthoringOperations.DefinitionPayloadKeys;
                    var bpfAuthKeyError = p.ValidateAllowedKeys(bpfAllowedKeys, $"manage_logic(bpf:{stateAction})", "docs://server_logic_guide",
                        ["resource", "action", "name", "entity_name", "solution_name", "env", "id"]);
                    if (bpfAuthKeyError != null)
                        return Task.FromResult(bpfAuthKeyError);

                    return McpToolInvocation.InvokeAsync(connections, env, conn =>
                        BpfAuthoringOperations.RunAsync(conn, stateAction, id, name, entity_name, solution_name, p, cancellationToken,
                            Helper.InteractiveConfirmation.FormHandler(server)),
                        cancellationToken);
                }

                if (normalizedResource == "bpf" && BpfGraphOperations.IsBlockedMutationAction(stateAction))
                    return Task.FromResult(BpfGraphOperations.BlockDirectStageMutation(stateAction!, id, name, entity_name));

                if (normalizedResource == "bpf" && stateAction == "undo")
                    return Task.FromResult(Error(
                        "BPF action must be 'validate', 'create_definition', 'update_definition', 'assign_roles', 'revoke_roles', 'activate', 'deactivate', or 'delete'. BPF undo from JSON snapshot is blocked because definition, backing entity, and active instances have separate lifecycles; re-import the solution containing the BPF definition instead.",
                        "Use manage_admin(resource='solution', action='import') to restore a BPF definition from a solution package."));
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
                        "bpf" => "BPF action must be 'validate', 'create_definition', 'update_definition', 'assign_roles', 'revoke_roles', 'activate', 'deactivate', or 'delete'.",
                        "business_rule" => "Business rule action must be 'validate', 'create', 'update', 'activate', 'deactivate', 'delete', or 'undo'.",
                        "workflow" => "Workflow action must be 'validate', 'create', 'update', 'execute_workflow', 'activate', 'deactivate', 'delete', or 'undo'.",
                        "flow" => "Flow action must be 'validate_definition', 'create_definition', 'update_definition', 'run', 'resubmit', 'cancel', 'activate', 'deactivate', 'delete', or 'undo'.",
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
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'custom_api', 'classic_action', 'function', 'flow', 'workflow', 'business_rule', 'bpf', 'duplicate_rule'."));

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
                        p.GetBool("include_managed", false),
                        entity_name ?? "");
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check payload types and retry. See the tool description for optional docs://server_logic_guide sections.");
                }
            }, cancellationToken);
        }
    }
}
