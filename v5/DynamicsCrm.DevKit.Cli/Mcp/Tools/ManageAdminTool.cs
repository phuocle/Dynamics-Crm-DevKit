#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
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
    public sealed class ManageAdminTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] RoleKeys =
        [
            "user_id", "team_id", "role_id", "role_name", "business_unit_id",
            "privileges", "backup_path", "max_records", "compare_role", "only_differences"
        ];

        private static readonly string[] EnvVarKeys =
        [
            "variable_name", "display_name", "type", "default_value", "value", "description", "max_records"
        ];

        private static readonly string[] PublishKeys =
        [
            "entities", "optionset_names", "include_ribbons", "dashboards", "webresources",
            "include_global_optionset", "include_sitemap", "appmodules"
        ];

        private static readonly string[] RemoveActiveLayerKeys = ["component_type", "dry_run"];
        private static readonly string[] PublisherKeys =
        [
            "unique_name", "display_name", "description", "prefix", "option_value_prefix", "max_records", "include_microsoft", "dry_run"
        ];
        private static readonly string[] SolutionLifecycleKeys =
        [
            "unique_name", "display_name", "description", "version", "publisher", "managed",
            "include_managed", "max_records", "output_path", "target_version", "dry_run",
            "file_path", "overwrite_unmanaged_customizations", "publish_workflows", "holding_solution", "async"
        ];
        private static readonly string[] ConnectionRefKeys = ["unbound_only", "connection_id", "max_records", "dry_run"];
        private static readonly string[] OrganizationSettingKeys = ["value", "dry_run"];
        private static readonly string[] FieldSecurityProfileKeys = ["name", "description", "dry_run"];
        private static readonly string[] FieldSecurityPermissionKeys = ["permissions", "dry_run"];
        private static readonly string[] FieldSecurityMembershipKeys = ["user_id", "team_id", "dry_run"];
        private static readonly string[] AuditKeys = ["is_audit_enabled", "is_user_access_audit_enabled", "columns", "custom_only", "publish", "dry_run"];
        private static readonly string[] SearchIndexKeys = ["enabled", "columns", "add_columns", "remove_columns", "custom_only", "publish", "dry_run"];

        [McpServerTool(
            Name = "manage_admin",
            Title = "Manage Dataverse security roles, environment variables, organization settings, publishers, solutions, and publishing",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Manage Dataverse administration, security, and deployment operations: security roles & privileges, field security, environment variables, organization settings, publishers, solutions, and PublishXml / PublishAll.\n\n" +
            "RESOURCES & ACTIONS:\n" +
            "- 'role': list | detail | user | effective_privileges | compare | assign | unassign | create | update | delete | copy | restore\n" +
            "- 'field_security': list (default) | detail (profile GUID in target) | create | update | set_permissions | assign | unassign (dry-run by default)\n" +
            "- 'env_var': list | detail | create | update | delete | clear\n" +
            "- 'org_setting': list (default) | detail (setting key as target) | set (typed value, dry-run by default)\n" +
            "- 'publisher': list (default) | detail | create | update\n" +
            "- 'solution': list (default) | detail | create | update | export | import (file_path .zip, dry-run default, Elicitation) | clone_patch | clone_solution | delete (unmanaged, Elicitation) | remove_active_layer (component GUID in target, Elicitation)\n" +
            "- 'connection_ref': list (default, optional solution_name/unbound_only) | detail | bind (payload.connection_id, dry-run default)\n" +
            "- 'audit': status (default) | set_org | set_table | set_column (dry-run by default; Elicitation when disabling audit)\n" +
            "- 'search_index': status (default) | set_org | set_table | set_find_columns (Dataverse Search org/table index & Quick Find View Find Columns; dry-run by default; Elicitation when disabling org search)\n" +
            "- 'publish': publish (default) — targeted PublishXml or full PublishAll (when no targets are supplied)\n\n" +
            "Read docs://instructions_for_manage_admin for payload examples. Use get_context(action='whoami') to inspect the current user and direct roles, and inspect_diagnostics(resource='system_jobs') to monitor async publish jobs.")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            [Description("Required: 'role', 'field_security', 'env_var', 'org_setting', 'publisher', 'solution', 'connection_ref', 'audit', 'search_index', or 'publish'.")] string? resource = null,
            [Description("Action: field_security='list' (default)|'detail'|'create'|'update'|'set_permissions'|'assign'|'unassign'; role='list'|'detail'|'user'|'effective_privileges'|'compare'|'assign'|'unassign'|'create'|'update'|'delete'|'copy'|'restore'; env_var='list'|'detail'|'create'|'update'|'delete'|'clear'; org_setting='list' (default)|'detail'|'set'; publisher='list' (default)|'detail'|'create'|'update'; solution='list' (default)|'detail'|'create'|'update'|'export'|'import'|'clone_patch'|'clone_solution'|'delete'|'remove_active_layer'; connection_ref='list' (default)|'detail'|'bind'; audit='status' (default)|'set_org'|'set_table'|'set_column'; search_index='status' (default)|'set_org'|'set_table'|'set_find_columns'; publish='publish' (default).")] string? action = null,
            [Description("Primary target: field_security profile GUID, role GUID/name, variable_name for env_var, org_setting key, publisher GUID/name/prefix, solution GUID/name (or component object GUID for solution remove_active_layer), or comma-separated entities for publish.")] string? target = null,
            [Description("role: filter privileges by entity (detail/user); publish: fallback entity list when target is empty.")] string? entity_name = null,
            [Description("Unmanaged solution Display or unique name (role create/update/copy, env_var list/create).")] string? solution_name = null,
            [Description("Resource-specific JSON object. Read docs://instructions_for_manage_admin for full keys. publisher: {unique_name, display_name, description, prefix, option_value_prefix, max_records, include_microsoft, dry_run}. solution lifecycle: {unique_name, display_name, description, version, publisher, managed, include_managed, max_records, output_path, target_version, dry_run}. solution remove_active_layer: {component_type, dry_run}.")] JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'role', 'field_security', 'env_var', 'org_setting', 'publisher', 'solution', 'connection_ref', 'audit', 'search_index', 'publish'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("role" or "field_security" or "env_var" or "org_setting" or "publisher" or "solution" or "connection_ref" or "audit" or "search_index" or "publish"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'role', 'field_security', 'env_var', 'org_setting', 'publisher', 'solution', 'connection_ref', 'audit', 'search_index', 'publish'."));

            var p = McpPayload.From(payload);
            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            var allowedKeys = normalizedResource switch
            {
                "role" => RoleKeys,
                "field_security" => normalizedAction switch
                {
                    "create" or "update" => FieldSecurityProfileKeys,
                    "set_permissions" => FieldSecurityPermissionKeys,
                    "assign" or "unassign" => FieldSecurityMembershipKeys,
                    _ => Array.Empty<string>()
                },
                "env_var" => EnvVarKeys,
                "org_setting" => normalizedAction == "set" ? OrganizationSettingKeys : Array.Empty<string>(),
                "publisher" => PublisherKeys,
                "solution" => normalizedAction == "remove_active_layer" ? RemoveActiveLayerKeys : SolutionLifecycleKeys,
                "connection_ref" => ConnectionRefKeys,
                "audit" => AuditKeys,
                "search_index" => SearchIndexKeys,
                _ => PublishKeys
            };
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_admin({normalizedResource})",
                normalizedResource is "solution" or "publisher" or "org_setting" ? "docs://instructions_for_manage_admin" : null);
            if (keyError != null)
                return Task.FromResult(keyError);

            if (normalizedResource == "field_security")
            {
                var readAction = normalizedAction.Length == 0 ? "list" : normalizedAction;
                if (readAction is not ("list" or "detail" or "create" or "update" or "set_permissions" or "assign" or "unassign"))
                    return Task.FromResult(Error("field_security supports 'list', 'detail', 'create', 'update', 'set_permissions', 'assign', and 'unassign'."));
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Field security inspection uses target only. Omit entity_name and solution_name."));
                var profileId = Guid.Empty;
                if (readAction is "detail" or "update" or "set_permissions" or "assign" or "unassign" && (!Guid.TryParse(target?.Trim(), out profileId) || profileId == Guid.Empty))
                    return Task.FromResult(Error("target must be a non-empty Field Security Profile GUID for detail, update, set_permissions, assign or unassign."));
                if (readAction is "list" or "create" && !string.IsNullOrWhiteSpace(target))
                    return Task.FromResult(Error("Omit target for field_security list or create."));
                if (readAction is "assign" or "unassign")
                {
                    if (p.HasKey("user_id") == p.HasKey("team_id"))
                        return Task.FromResult(Error("Provide exactly one of payload.user_id or payload.team_id."));
                    var key = p.HasKey("user_id") ? "user_id" : "team_id";
                    var principal = p.GetJsonElement(key);
                    if (principal?.ValueKind != JsonValueKind.String ||
                        !Guid.TryParse(principal.Value.GetString(), out var principalId) || principalId == Guid.Empty)
                        return Task.FromResult(Error($"payload.{key} must be a non-empty GUID string."));
                    var dryRun = p.GetJsonElement("dry_run");
                    if (p.HasKey("dry_run") && dryRun?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return Task.FromResult(Error("payload.dry_run must be a JSON Boolean."));
                    return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                        FieldSecurityMembership.Set(conn, profileId, key == "user_id" ? "systemuser" : "team",
                            principalId, readAction == "assign", dryRun?.ValueKind != JsonValueKind.False, cancellationToken)), cancellationToken);
                }
                if (readAction is "create" or "update" or "set_permissions")
                {
                    try
                    {
                        var request = FieldSecurityMutation.Parse(readAction, payload);
                        return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                            FieldSecurityMutation.Run(conn, readAction, profileId, request, cancellationToken)), cancellationToken);
                    }
                    catch (ArgumentException ex) { return Task.FromResult(Error(ex.Message)); }
                }
                return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    FieldSecurityInspection.Read(conn, readAction, profileId, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "org_setting")
            {
                var settingAction = normalizedAction.Length == 0 ? "list" : normalizedAction;
                if (settingAction is not ("list" or "detail" or "set"))
                    return Task.FromResult(Error($"Invalid action '{action?.Trim()}' for resource 'org_setting'.", "Valid actions: 'list', 'detail', 'set'."));
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Organization settings apply to the selected environment. Omit entity_name and solution_name."));
                if (settingAction == "list" && !string.IsNullOrWhiteSpace(target))
                    return Task.FromResult(Error("Omit target for org_setting list. Use detail to read one setting."));
                var dryRun = p.GetJsonElement("dry_run");
                if (p.HasKey("dry_run") && dryRun?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Task.FromResult(Error("payload.dry_run must be a JSON Boolean."));

                return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    OrganizationSettings.Run(conn, settingAction, target, p.GetJsonElement("value"),
                        dryRun?.ValueKind != JsonValueKind.False, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "publisher")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Publisher operations do not accept entity_name or solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    PublisherManagement.Run(conn, normalizedAction, target, p, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "solution")
            {
                if (normalizedAction == "remove_active_layer")
                {
                    if (!string.IsNullOrWhiteSpace(solution_name) || !string.IsNullOrWhiteSpace(entity_name))
                        return Task.FromResult(Error("Select the component with target and payload.component_type for remove_active_layer."));
                    if (!Guid.TryParse(target, out var objectId) || objectId == Guid.Empty)
                        return Task.FromResult(Error("target must be a non-empty component object GUID for remove_active_layer.",
                            "Use the objectId from inspect_metadata(resource='component_layers' or 'solution_components')."));
                    if (p.GetJsonElement("component_type") is not { ValueKind: JsonValueKind.Number } type ||
                        !type.TryGetInt32(out var componentType) || componentType <= 0)
                        return Task.FromResult(Error("payload.component_type must be a positive 32-bit integer."));
                    var dryRun = p.GetJsonElement("dry_run");
                    if (p.HasKey("dry_run") && dryRun?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return Task.FromResult(Error("payload.dry_run must be a JSON Boolean."));

                    return McpToolInvocation.InvokeAsync(connections, env, conn => ActiveLayerRemoval.RunAsync(conn, componentType, objectId,
                        dryRun?.ValueKind != JsonValueKind.False, InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
                }

                if (!string.IsNullOrWhiteSpace(entity_name))
                    return Task.FromResult(Error("Solution lifecycle operations do not accept entity_name."));
                var resolvedTarget = !string.IsNullOrWhiteSpace(target) ? target : solution_name;
                return McpToolInvocation.InvokeAsync(connections, env, conn => SolutionManagement.RunAsync(
                    conn, normalizedAction, resolvedTarget, p,
                    () => WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                    InteractiveConfirmation.FormHandler(server),
                    cancellationToken), cancellationToken);
            }

            if (normalizedResource == "connection_ref")
            {
                if (!string.IsNullOrWhiteSpace(entity_name))
                    return Task.FromResult(Error("Connection reference operations do not accept entity_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    ConnectionReferenceOperations.Run(conn, normalizedAction, target, solution_name, p, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "audit")
            {
                if (!string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Audit operations do not accept solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => AuditConfigurationOperations.RunAsync(
                    conn, normalizedAction, target, entity_name, p,
                    InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "search_index")
            {
                if (!string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Search index operations do not accept solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => SearchIndexOperations.RunAsync(
                    conn, normalizedAction, target, entity_name, p,
                    InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "publish" && !string.IsNullOrEmpty(normalizedAction) && normalizedAction != "publish")
                return Task.FromResult(Error($"Invalid action '{action?.Trim()}' for resource 'publish'.", "Valid action: 'publish' (or omit action)."));

            return McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    switch (normalizedResource)
                    {
                        case "role":
                        {
                            if (normalizedAction is "effective_privileges" or "compare")
                                return RoleDiagnosticsOperations.Run(conn.OrgService, normalizedAction, target, entity_name, p);

                            var roleId = !string.IsNullOrWhiteSpace(target) ? target : p.GetString("role_id");
                            return await new ManageRoleTool(conn.OrgService, conn.Options, conn.Context) { _envFolder = conn.EnvFolderName }.manage_role(
                                server,
                                action ?? "",
                                p.GetString("user_id"),
                                p.GetString("team_id"),
                                roleId,
                                p.GetString("role_name"),
                                p.GetString("business_unit_id"),
                                entity_name ?? "",
                                p.GetJsonString("privileges"),
                                p.GetString("backup_path"),
                                p.GetInt("max_records", 50),
                                solution_name).ConfigureAwait(false);
                        }

                        case "env_var":
                        {
                            var varName = !string.IsNullOrWhiteSpace(target) ? target : p.GetString("variable_name");
                            return new ManageEnvironmentVariableTool(conn.OrgService, conn.Options, conn.Context).manage_environment_variable(
                                action ?? "",
                                varName,
                                solution_name ?? "",
                                p.GetInt("max_records", 50),
                                p.GetString("display_name"),
                                p.GetString("type"),
                                p.GetString("default_value"),
                                p.GetString("value"),
                                p.GetString("description"));
                        }

                        default:
                        {
                            var entities = !string.IsNullOrWhiteSpace(target)
                                ? target
                                : (!string.IsNullOrWhiteSpace(entity_name) ? entity_name : p.GetString("entities"));
                            return new PublishCustomizationsTool(conn.OrgService, conn.Options, conn.Context).publish_customizations(
                                entities,
                                p.GetString("optionset_names"),
                                p.GetBool("include_ribbons", false),
                                p.GetString("dashboards"),
                                p.GetString("webresources"),
                                p.GetBool("include_global_optionset", false),
                                p.GetBool("include_sitemap", false),
                                p.GetString("appmodules"));
                        }
                    }
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check payload types and retry.");
                }
            }, cancellationToken);
        }
    }
}
