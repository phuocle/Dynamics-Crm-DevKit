#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class ManageAdminTool(IMcpConnectionResolver connections) : McpToolBase
    {
        internal Func<CancellationToken, Task<string>>? WorkspaceResolver { get; init; }
        internal Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? UserSettingsConfirmation { get; init; }
        private static readonly string[] RoleKeys =
        [
            "user_id", "team_id", "user_ids", "team_ids", "continue_on_error", "max_parallelism",
            "role_name", "business_unit_id",
            "privileges", "backup_path", "max_records", "compare_role", "only_differences"
        ];

        private static readonly string[] EnvVarKeys =
        [
            "display_name", "type", "default_value", "value", "description", "max_records", "backup_path"
        ];

        private static readonly string[] PublishKeys =
        [
            "optionset_names", "include_ribbons", "dashboards", "webresources",
            "include_global_optionset", "include_sitemap", "appmodules"
        ];

        private static readonly string[] RemoveActiveLayerKeys = ["component_type"];
        private static readonly string[] AddComponentKeys =
        [
            "component_id", "component_type", "add_required_components",
            "do_not_include_subcomponents", "included_component_settings_values"
        ];
        private static readonly string[] PublisherKeys =
        [
            "unique_name", "display_name", "description", "prefix", "option_value_prefix", "max_records", "include_microsoft", "backup_path"
        ];
        private static readonly string[] SolutionLifecycleKeys =
        [
            "unique_name", "display_name", "description", "version", "publisher", "managed",
            "include_managed", "max_records", "output_path", "target_version",
            "file_path", "overwrite_unmanaged_customizations", "publish_workflows", "holding_solution", "async", "backup_path"
        ];
        private static readonly string[] ConnectionRefKeys = ["unbound_only", "connection_id", "max_records", "backup_path"];
        private static readonly string[] UserSettingReadKeys = ["user_id"];
        private static readonly string[] UserSettingCopyKeys = ["source_user", "groups", "setting_names"];
        private static readonly string[] UserSettingCompareKeys = [.. UserSettingCopyKeys, "only_differences"];
        private static readonly string[] UserSettingSetKeys = ["user_id", "settings", "setting", "value", "sync_date_separator"];
        private static readonly string[] EnvSettingSetKeys = ["value"];
        private static readonly string[] EnvSettingListKeys = ["filter"];
        private static readonly string[] EnvSettingListDefinitionsKeys = ["filter", "max_records"];
        private static readonly string[] EnvSettingUndoKeys = ["backup_path"];
        private static readonly string[] FieldSecurityProfileKeys = ["name", "description"];
        private static readonly string[] FieldSecurityPermissionKeys = ["permissions"];
        private static readonly string[] FieldSecurityMembershipKeys = ["user_id", "team_id"];
        private static readonly string[] FieldSecurityUndoKeys = ["backup_path"];
        private static readonly string[] MaskingRuleKeys =
        [
            "unique_name", "display_name", "description", "regular_expression", "masked_character",
            "rule", "entity_name", "attribute_name", "sample_input", "sample_inputs",
            "filter", "max_records", "publish", "backup_path"
        ];
        private static readonly string[] AuditKeys = ["is_audit_enabled", "is_user_access_audit_enabled", "columns", "custom_only", "publish", "record_id", "older_than_days", "before_date", "mode", "preview", "job_name"];
        private static readonly string[] DiagnosticsKeys = ["target_type", "older_than_days", "status_filter", "preview", "job_name"];
        private static readonly string[] TeamKeys = ["team_id", "user_id", "user_ids"];
        private static readonly string[] SearchIndexKeys = ["enabled", "columns", "add_columns", "remove_columns", "custom_only", "publish"];

        [McpServerTool(
            Name = "manage_admin",
            Title = "Manage roles, field security, env vars/settings, user settings, publishers, solutions, connection refs, audit, cleanup, teams, search index, and publishing",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Manage Dataverse administration, security, and deployment operations: security roles & privileges, field security, environment variables, environment settings, personal user settings, publishers, solutions, and PublishXml / PublishAll.\n\n" +
            "RESOURCES & ACTIONS:\n" +
            "- 'role': list | detail | user | effective_privileges | compare | assign | unassign | create | update | delete | copy | undo\n" +
            "- 'field_security': list (default) | detail (profile GUID in target; includes canReadUnmasked) | create (optional solution_name) | update | set_permissions (can_read/can_create/can_update + optional can_read_unmasked) | assign | unassign | delete | undo\n" +
            "- 'masking_rule': list (default) | detail | create | update | delete (Elicitation) | test (local regex preview) | bind (alias assign_column) | unbind (alias unassign_column, Elicitation) | list_bindings | undo\n" +
            "- 'env_var': list | detail | create | update | delete | clear | undo\n" +
            "- 'env_setting': list (default) | detail (setting key, 'orgdb_raw', or 'setting:<UniqueName>') | set (typed value) | list_definitions (overridable settingdefinition catalog) | undo (payload.backup_path)\n" +
            "- 'user_setting': detail (default, alias list) | set (payload.settings or setting + value) | copy / compare (explicit target, payload.source_user, optional groups and setting_names) | list_timezones / list_currencies / list_languages / list_locales (filter, max_records) | bulk_set / bulk_copy (targets, team_id, business_unit_id, role_id, role_name or fetch_xml) | export / import | list_presets / apply_preset / save_preset / delete_preset | reset_regional (optional locale_id, groups, setting_names) | preview (operation) | list_targets / bulk_compare / validate | prepare_batch / apply_batch / batch_status / resume_batch / batch_detail / history | undo (backup_path). Use prepare_batch for all_users or over 100 users. Omit target for self on detail/set/reset_regional. Use a GUID, email or domain name for another user. Changing is_send_as_allowed requires SysAdmin + Elicitation.\n" +
            "- 'publisher': list (default) | detail | create | update | delete | undo\n" +
            "- 'solution': list (default) | detail | create | update | add_component (payload.component_id + component_type) | export | import (file_path .zip, Elicitation) | clone_patch | clone_solution | delete | undo | remove_active_layer (component GUID in target, Elicitation)\n" +
            "- 'connection_ref': list (default, optional solution_name/unbound_only) | detail | bind (payload.connection_id) | delete | undo\n" +
            "- 'audit': status (default) | set_org | set_table | set_column (Elicitation when disabling audit) | delete_record_history (GDPR DeleteRecordChangeHistoryRequest, SysAdmin + 2FA) | purge_logs (BulkDeleteRequest on audit older than cutoff, preview=true default, SysAdmin + 2FA)\n" +
            "- 'diagnostics': cleanup (BulkDeleteRequest for old plugin_traces, completed system_jobs, completed bulk_delete_jobs, or import_files; preview=true default, SysAdmin + Elicitation)\n" +
            "- 'team': remove_members (RemoveMembersTeamRequest for non-default owner/AAD teams, Elicitation)\n" +
            "- 'search_index': status (default) | set_org | set_table | set_find_columns (Dataverse Search org/table index & Quick Find View Find Columns; Elicitation when disabling org search)\n" +
            "- 'publish': publish (default) — targeted PublishXml or full PublishAll (when no targets are supplied)\n\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://instructions_for_manage_admin | sections: role, field_security, masking_rule, env_var; env_settings, env_apps_teams_ai; env_orgdb, env_overrides, env_mcp_clients; user_setting, user_setting_regional, user_setting_bulk, user_setting_profiles; user_setting_batches; publisher, connection_ref; solution_lifecycle; remove_active_layer; audit, diagnostics; team, search_index, publish\n" +
            "Use get_context(action='whoami') to inspect the current user and direct roles, and inspect_diagnostics(resource='system_jobs') to monitor async publish jobs.")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            [Description("Required: 'role', 'field_security', 'masking_rule', 'env_var', 'env_setting', 'user_setting', 'publisher', 'solution', 'connection_ref', 'audit', 'diagnostics', 'team', 'search_index', or 'publish'.")] string? resource = null,
            [Description("Action for the selected resource (see tool description and schema enum).")] string? action = null,
            [Description("Primary target: field_security profile GUID, role GUID/name, env_var schema name, env_setting key ('orgdb_raw', curated key, or 'setting:<UniqueName>'), user_setting user GUID/email/domain name (default current caller), publisher GUID/name/prefix, solution GUID/name (or component GUID for solution remove_active_layer), connection_ref GUID/name, team GUID, audit/search_index table name, diagnostics target_type, or comma-separated entities for publish.")] string? target = null,
            [Description("role (detail/user/effective_privileges/compare), audit (set_table/set_column/status), search_index (status/set_table/set_find_columns), or publish (fallback entity list when target is empty).")] string? entity_name = null,
            [Description("Unmanaged solution Display or unique name (role create/update/copy/undo, field_security create, env_var list/create/undo, connection_ref list/undo, solution fallback target).")] string? solution_name = null,
            [Description("Resource-specific JSON object (see payload schema properties for the selected resource).")] JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'role', 'field_security', 'masking_rule', 'env_var', 'env_setting', 'user_setting', 'publisher', 'solution', 'connection_ref', 'audit', 'diagnostics', 'team', 'search_index', 'publish'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("role" or "field_security" or "masking_rule" or "env_var" or "env_setting" or "user_setting" or "publisher" or "solution" or "connection_ref" or "audit" or "diagnostics" or "team" or "search_index" or "publish"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'role', 'field_security', 'masking_rule', 'env_var', 'env_setting', 'user_setting', 'publisher', 'solution', 'connection_ref', 'audit', 'diagnostics', 'team', 'search_index', 'publish'."));

            var p = McpPayload.From(payload);
            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            if (normalizedResource == "user_setting" && UserSettingsRequest.Handles(normalizedAction, p))
            {
                if (entity_name != null || solution_name != null)
                    return Task.FromResult(Error("Omit entity_name and solution_name for user_setting."));
                if (payload != null && payload.Select(pair => McpPayload.NormalizeKey(pair.Key)).Distinct().Count() != payload.Count)
                    return Task.FromResult(Error("Do not supply duplicate aliases for the same user_setting payload key."));
                if (UserSettingsRequest.Parse(normalizedAction, target, p, out var request) is { } invalid)
                    return Task.FromResult(invalid);
                return McpToolInvocation.InvokeAsync(connections, env, async conn =>
                {
                    var workspace = await (WorkspaceResolver != null ? WorkspaceResolver(cancellationToken) :
                        WorkspaceFolderHelper.GetAsync(server, cancellationToken)).ConfigureAwait(false);
                    return await new UserSettingsWorkflow(conn, request, workspace, cancellationToken,
                        UserSettingsConfirmation ?? InteractiveConfirmation.FormHandler(server)).Run().ConfigureAwait(false);
                }, cancellationToken);
            }
            var allowedKeys = normalizedResource switch
            {
                "role" => RoleKeys,
                "field_security" => normalizedAction switch
                {
                    "create" or "update" => FieldSecurityProfileKeys,
                    "set_permissions" => FieldSecurityPermissionKeys,
                    "assign" or "unassign" => FieldSecurityMembershipKeys,
                    "undo" => FieldSecurityUndoKeys,
                    _ => Array.Empty<string>()
                },
                "masking_rule" => MaskingRuleKeys,
                "user_setting" => normalizedAction switch
                {
                    "set" => UserSettingSetKeys,
                    "copy" => UserSettingCopyKeys,
                    "compare" => UserSettingCompareKeys,
                    "list_timezones" or "list_currencies" or "list_languages" or "list_locales" => EnvSettingListDefinitionsKeys,
                    "undo" => EnvSettingUndoKeys,
                    _ => UserSettingReadKeys
                },
                "env_var" => EnvVarKeys,
                "env_setting" => normalizedAction switch
                {
                    "set" => EnvSettingSetKeys,
                    "list_definitions" => EnvSettingListDefinitionsKeys,
                    "undo" => EnvSettingUndoKeys,
                    "" or "list" => EnvSettingListKeys,
                    _ => Array.Empty<string>()
                },
                "publisher" => PublisherKeys,
                "solution" => normalizedAction switch
                {
                    "remove_active_layer" => RemoveActiveLayerKeys,
                    "add_component" => AddComponentKeys,
                    _ => SolutionLifecycleKeys
                },
                "connection_ref" => ConnectionRefKeys,
                "audit" => AuditKeys,
                "diagnostics" => DiagnosticsKeys,
                "team" => TeamKeys,
                "search_index" => SearchIndexKeys,
                _ => PublishKeys
            };
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_admin({normalizedResource})", "docs://instructions_for_manage_admin");
            if (keyError != null)
                return Task.FromResult(keyError);

            if (normalizedResource == "user_setting")
            {
                if (payload != null && payload.Select(pair => McpPayload.NormalizeKey(pair.Key)).Distinct().Count() != payload.Count)
                    return Task.FromResult(Error("Do not supply duplicate aliases for the same user_setting payload key."));
                var userAction = normalizedAction is "" or "list" ? "detail" : normalizedAction;
                if (userAction is not ("detail" or "set" or "copy" or "compare" or "undo") && !UserSettingsInput.IsLookup(userAction))
                    return Task.FromResult(Error($"Invalid action '{action}' for resource 'user_setting'.", "Valid actions: 'detail', 'list', 'set', 'copy', 'compare', 'list_timezones', 'list_currencies', 'list_languages', 'list_locales', 'undo', 'bulk_set', 'bulk_copy', 'import', 'export', 'list_presets', 'apply_preset', 'save_preset', 'delete_preset', 'reset_regional', 'preview', 'list_targets', 'bulk_compare', 'validate', 'prepare_batch', 'apply_batch', 'batch_status', 'resume_batch', 'batch_detail', 'history'."));
                if (entity_name != null || solution_name != null)
                    return Task.FromResult(Error("Omit entity_name and solution_name for user_setting."));
                if ((UserSettingsInput.IsLookup(userAction) || userAction == "undo") && target != null)
                    return Task.FromResult(Error($"Omit target for user_setting {userAction}."));
                if (UserSettingsInput.Parse(userAction, target, p, out var input) is { } error)
                    return Task.FromResult(error);

                return McpToolInvocation.InvokeAsync(connections, env, conn => UserSettingsOperations.RunAsync(
                    conn, input, () => WorkspaceResolver != null ? WorkspaceResolver(cancellationToken) : WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                    cancellationToken, InteractiveConfirmation.FormHandler(server)), cancellationToken);
            }

            if (normalizedResource == "field_security")
            {
                var readAction = normalizedAction.Length == 0 ? "list" : normalizedAction;
                if (readAction is not ("list" or "detail" or "create" or "update" or "set_permissions" or "assign" or "unassign" or "delete" or "undo"))
                    return Task.FromResult(Error("field_security supports 'list', 'detail', 'create', 'update', 'set_permissions', 'assign', 'unassign', 'delete', and 'undo'."));
                if (!string.IsNullOrWhiteSpace(entity_name))
                    return Task.FromResult(Error("Field security operations do not accept entity_name."));
                if (!string.IsNullOrWhiteSpace(solution_name) && readAction != "create")
                    return Task.FromResult(Error("solution_name is only supported for field_security create."));
                if (readAction == "undo")
                {
                    return McpToolInvocation.InvokeAsync(connections, env, conn =>
                        FieldSecurityDelete.UndoAsync(conn, p.GetNullableString("backup_path"),
                            async () => WorkspaceResolver != null ? await WorkspaceResolver(cancellationToken).ConfigureAwait(false) : await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false),
                            cancellationToken), cancellationToken);
                }
                var profileId = Guid.Empty;
                if (readAction is "detail" or "update" or "set_permissions" or "assign" or "unassign" or "delete" && (!Guid.TryParse(target?.Trim(), out profileId) || profileId == Guid.Empty))
                    return Task.FromResult(Error("target must be a non-empty Field Security Profile GUID for detail, update, set_permissions, assign, unassign, or delete."));
                if (readAction is "list" or "create" && !string.IsNullOrWhiteSpace(target))
                    return Task.FromResult(Error("Omit target for field_security list or create."));
                if (readAction == "delete")
                {
                    return McpToolInvocation.InvokeAsync(connections, env, conn =>
                        FieldSecurityDelete.RunAsync(conn, profileId,
                            InteractiveConfirmation.FormHandler(server),
                            async () => WorkspaceResolver != null ? await WorkspaceResolver(cancellationToken).ConfigureAwait(false) : await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false),
                            cancellationToken), cancellationToken);
                }
                if (readAction is "assign" or "unassign")
                {
                    if (p.HasKey("user_id") == p.HasKey("team_id"))
                        return Task.FromResult(Error("Provide exactly one of payload.user_id or payload.team_id."));
                    var key = p.HasKey("user_id") ? "user_id" : "team_id";
                    var principal = p.GetJsonElement(key);
                    if (principal?.ValueKind != JsonValueKind.String ||
                        !Guid.TryParse(principal.Value.GetString(), out var principalId) || principalId == Guid.Empty)
                        return Task.FromResult(Error($"payload.{key} must be a non-empty GUID string."));
                    return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                        FieldSecurityMembership.Set(conn, profileId, key == "user_id" ? "systemuser" : "team",
                            principalId, readAction == "assign", false, cancellationToken)), cancellationToken);
                }
                if (readAction is "create" or "update" or "set_permissions")
                {
                    try
                    {
                        var request = FieldSecurityMutation.Parse(readAction, payload);
                        return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                            FieldSecurityMutation.Run(conn, readAction, profileId, request, cancellationToken,
                                readAction == "create" ? solution_name : null)), cancellationToken);
                    }
                    catch (ArgumentException ex) { return Task.FromResult(Error(ex.Message)); }
                }
                return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                    FieldSecurityInspection.Read(conn, readAction, profileId, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "env_setting")
            {
                var settingAction = normalizedAction.Length == 0 ? "list" : normalizedAction;
                if (settingAction is not ("list" or "detail" or "set" or "list_definitions" or "undo"))
                    return Task.FromResult(Error($"Invalid action '{action?.Trim()}' for resource 'env_setting'.", "Valid actions: 'list', 'detail', 'set', 'list_definitions', 'undo'."));
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Environment settings apply to the selected environment. Omit entity_name and solution_name."));
                if (settingAction == "undo")
                {
                    return McpToolInvocation.InvokeAsync(connections, env, conn => OrganizationSettings.UndoAsync(
                        conn, p.GetNullableString("backup_path"),
                        () => WorkspaceResolver != null ? WorkspaceResolver(cancellationToken) : WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                        cancellationToken), cancellationToken);
                }
                if (settingAction is "list" or "list_definitions" && !string.IsNullOrWhiteSpace(target))
                    return Task.FromResult(Error($"Omit target for env_setting {settingAction}. Use detail to read one setting."));
                var filter = p.GetString("filter");
                var maxRecords = p.GetInt("max_records", 100);
                return McpToolInvocation.InvokeAsync(connections, env, conn => OrganizationSettings.RunAsync(
                    conn, settingAction, target, p.GetJsonElement("value"), false,
                    () => WorkspaceResolver != null ? WorkspaceResolver(cancellationToken) : WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                    cancellationToken, filter, maxRecords), cancellationToken);
            }

            if (normalizedResource == "masking_rule")
            {
                return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    MaskingRuleOperations.RunAsync(conn, normalizedAction, target, entity_name, solution_name, p,
                        UserSettingsConfirmation ?? InteractiveConfirmation.FormHandler(server),
                        async () => WorkspaceResolver != null ? await WorkspaceResolver(cancellationToken).ConfigureAwait(false) : await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false),
                        cancellationToken), cancellationToken);
            }

            if (normalizedResource == "publisher")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Publisher operations do not accept entity_name or solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    PublisherManagement.RunAsync(conn, normalizedAction, target, p,
                        InteractiveConfirmation.FormHandler(server),
                        async () => WorkspaceResolver != null ? await WorkspaceResolver(cancellationToken).ConfigureAwait(false) : await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false),
                        cancellationToken), cancellationToken);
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
                    return McpToolInvocation.InvokeAsync(connections, env, conn => ActiveLayerRemoval.RunAsync(conn, componentType, objectId,
                        false, InteractiveConfirmation.FormHandler(server), cancellationToken,
                        async () => await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false)), cancellationToken);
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
                return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    ConnectionReferenceOperations.RunAsync(conn, normalizedAction, target, solution_name, p,
                        InteractiveConfirmation.FormHandler(server),
                        async () => WorkspaceResolver != null ? await WorkspaceResolver(cancellationToken).ConfigureAwait(false) : await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false),
                        cancellationToken), cancellationToken);
            }

            if (normalizedResource == "audit")
            {
                if (!string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Audit operations do not accept solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => AuditConfigurationOperations.RunAsync(
                    conn, normalizedAction, target, entity_name, p,
                    InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "diagnostics")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Diagnostics cleanup does not accept entity_name or solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => OperationalLogsCleanup.RunAsync(
                    conn, normalizedAction, target, p,
                    InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "team")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Team operations do not accept entity_name or solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => TeamMembershipOperations.RunAsync(
                    conn, normalizedAction, target, p,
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

                            var roleId = normalizedAction == "user" ? "" : (target ?? "");
                            var userId = !string.IsNullOrWhiteSpace(p.GetString("user_id"))
                                ? p.GetString("user_id")
                                : (normalizedAction == "user" && !string.IsNullOrWhiteSpace(target) ? target : "");
                            return await new ManageRoleTool(conn.OrgService, conn.Options, conn.Context)
                            {
                                _envFolder = conn.EnvFolderName,
                                _environmentHost = conn.EnvironmentHost,
                                AskUser = InteractiveConfirmation.FormHandler(server),
                                BatchUserIds = p.HasKey("user_ids") ? (p.GetStringArray("user_ids") ?? []) : null,
                                BatchTeamIds = p.HasKey("team_ids") ? (p.GetStringArray("team_ids") ?? []) : null,
                                ContinueOnError = p.GetBool("continue_on_error", true),
                                MaxParallelism = p.GetInt("max_parallelism", 1)
                            }.manage_role(
                                server,
                                action ?? "",
                                userId,
                                p.GetString("team_id"),
                                roleId,
                                p.GetString("role_name"),
                                p.GetString("business_unit_id"),
                                entity_name ?? "",
                                p.GetJsonString("privileges"),
                                p.GetString("backup_path"),
                                p.GetInt("max_records", 50),
                                solution_name,
                                cancellationToken).ConfigureAwait(false);
                        }

                        case "env_var":
                        {
                            var varName = target ?? "";
                            var envVarWorker = new ManageEnvironmentVariableTool(conn.OrgService, conn.Options, conn.Context)
                            {
                                AskUser = InteractiveConfirmation.FormHandler(server),
                                EnvironmentLabel = conn.EnvFolderName,
                                EnvironmentHost = conn.EnvironmentHost
                            };
                            if (normalizedAction is "delete" or "clear" or "undo")
                                envVarWorker.WorkspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);
                            return await envVarWorker.manage_environment_variable_async(
                                action ?? "",
                                varName,
                                solution_name ?? "",
                                p.GetInt("max_records", 50),
                                p.GetString("display_name"),
                                p.GetString("type"),
                                p.GetString("default_value"),
                                p.GetString("value"),
                                p.GetString("description"),
                                cancellationToken,
                                backup_path: p.GetString("backup_path")).ConfigureAwait(false);
                        }

                        default:
                        {
                            var entities = !string.IsNullOrWhiteSpace(target) ? target : (entity_name ?? "");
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
