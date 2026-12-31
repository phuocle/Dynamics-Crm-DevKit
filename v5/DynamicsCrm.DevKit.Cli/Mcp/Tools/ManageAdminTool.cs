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
        internal Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ConfirmationHandler { get; init; }
        private static readonly string[] RoleKeys =
        [
            "user_id", "team_id", "user_ids", "team_ids", "continue_on_error", "max_parallelism",
            "role_id", "role_name", "business_unit_id", "scope", "include_disabled", "page", "page_size",
            "privileges", "privilege_names", "misc_privileges", "backup_path", "max_records", "compare_role", "only_differences"
        ];

        private static readonly string[] EnvVarKeys =
        [
            "display_name", "type", "default_value", "value", "description",
            "is_required", "hint", "learn_more_url", "input_control_config",
            "secret_store", "connection_reference", "parameter_key",
            "variables", "file_path", "output_path",
            "max_records", "backup_path"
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
        private static readonly string[] RemoveComponentKeys = ["component_id", "component_type"];
        private static readonly string[] PublisherKeys = PublisherManagement.AllowedPayloadKeys;
        private static readonly string[] SolutionLifecycleKeys =
        [
            "unique_name", "display_name", "description", "version", "publisher", "managed",
            "include_managed", "max_records", "output_path", "target_version",
            "file_path", "overwrite_unmanaged_customizations", "publish_workflows", "holding_solution", "async", "backup_path",
            .. SolutionManagement.AdditionalSolutionKeys
        ];
        private static readonly string[] SolutionTranslationKeys = SolutionTranslationOperations.AllowedPayloadKeys;
        private static readonly string[] ConnectionRefKeys = ["unbound_only", "connection_id", "connector_id", "logical_name", "display_name", "description", "max_records", "backup_path"];
        private static readonly string[] UserSettingReadKeys = ["user_id"];
        private static readonly string[] UserSettingCopyKeys = ["source_user", "groups", "setting_names"];
        private static readonly string[] UserSettingCompareKeys = [.. UserSettingCopyKeys, "only_differences"];
        private static readonly string[] UserSettingSetKeys = ["user_id", "settings", "setting", "value", "sync_date_separator"];
        private static readonly string[] EnvSettingSetKeys = ["value"];
        private static readonly string[] EnvSettingListKeys = ["filter"];
        private static readonly string[] EnvSettingListDefinitionsKeys = ["filter", "max_records"];
        private static readonly string[] EnvSettingUndoKeys = ["backup_path"];
        private static readonly string[] FieldSecurityProfileKeys = ["name", "description"];
        private static readonly string[] FieldSecurityCopyKeys = ["name", "description", "include_members"];
        private static readonly string[] FieldSecurityPermissionKeys = ["permissions"];
        private static readonly string[] FieldSecurityMembershipKeys = ["user_id", "team_id", "user_ids", "team_ids"];
        private static readonly string[] FieldSecurityEffectiveKeys = ["user_id"];
        private static readonly string[] FieldSecurityUndoKeys = ["backup_path"];
        private static readonly string[] MaskingRuleKeys =
        [
            "unique_name", "display_name", "description", "regular_expression", "masked_character",
            "rule", "entity_name", "attribute_name", "sample_input", "sample_inputs",
            "filter", "max_records", "publish", "backup_path"
        ];
        private static readonly string[] AuditKeys = AuditConfigurationOperations.AllowedPayloadKeys;
        private static readonly string[] DiagnosticsKeys = OperationalLogsCleanup.AllowedPayloadKeys;
        private static readonly string[] TeamKeys =
        [
            "team_id", "user_id", "user_ids", "name", "description", "business_unit_id", "administrator_id",
            "team_type", "aad_object_id", "membership_type", "name_filter", "max_records"
        ];
        private static readonly string[] SearchIndexKeys = ["enabled", "columns", "add_columns", "remove_columns", "custom_only", "publish"];
        private static readonly string[] UserKeys = UserManagementOperations.AllowedPayloadKeys;
        private static readonly string[] BusinessUnitKeys = BusinessUnitOperations.AllowedPayloadKeys;
        private static readonly string[] RetentionPolicyKeys = RetentionPolicyOperations.AllowedKeys;
        private static readonly string[] CurrencyKeys = CurrencyOperations.AllowedPayloadKeys;
        private static readonly string[] ServiceEndpointKeys = ServiceEndpointOperations.AllowedPayloadKeys;
        private static readonly string[] SharePointKeys = SharePointOperations.AllowedPayloadKeys;
        private static readonly string[] QueueKeys = QueueOperations.AllowedPayloadKeys;
        private static readonly string[] ConnectionRoleKeys = ConnectionRoleOperations.AllowedPayloadKeys;
        private static readonly string[] HierarchyKeys = HierarchyOperations.AllowedPayloadKeys;

        [McpServerTool(
            Name = "manage_admin",
            Title = "Manage roles, field security, env vars/settings, user settings, publishers, solutions, connection refs, audit, cleanup, teams, search index, and publishing",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Dataverse security, env vars/settings, user settings, solutions, audit, search index and publishing.\n" +
            "- role: list | detail | user | effective_privileges | compare | list_members | list_bu_roles | get_misc_privileges | set_misc_privileges | assign | unassign | create | update | delete | copy | undo\n" +
            "- user: list (default) | detail | provision_app_user | enable | disable | move | reassign\n" +
            "- business_unit: list (default) | detail | create | update | set_parent | enable | disable | delete\n" +
            "- retention_policy: list (default) | detail | validate | create | update | suspend | resume | delete | status\n" +
            "- field_security: list (default) | detail | create | update | copy | set_permissions | remove_permissions | assign | unassign | effective_permissions | delete | undo\n" +
            "- masking_rule: list (default) | detail | create | update | delete | test | bind | unbind | list_bindings | undo\n" +
            "- env_var: list | detail | create | update | delete | clear | undo | export_batch | validate_batch | apply_batch\n" +
            "- env_setting: list (default) | detail | set | reset_override | list_definitions | undo\n" +
            "- currency: list (default) | detail | create | update | set_rate\n" +
            "- service_endpoint: list (default) | detail | check_steps | register | update | unregister\n" +
            "- sharepoint_site, document_location: list (default) | detail | validate | create | update | delete\n" +
            "- user_setting: detail (default), set, copy, compare, list_timezones/currencies/languages/locales, bulk_set/copy/compare, export/import, list/apply/save/delete_preset, reset_regional, preview, list_targets, validate, prepare/apply/resume_batch, batch_status/detail, history, undo (use prepare_batch for all_users or over 100 users)\n" +
            "- publisher: list (default) | detail | create | update | delete | undo\n" +
            "- solution: list (default) | detail | create | update | add_component | remove_component | export | import | validate_settings | history | import_log | export_translation | validate_translation | import_translation | update_labels | clone_patch | clone_solution | preflight_upgrade | apply_upgrade | stage_and_upgrade | uninstall | delete | undo | remove_active_layer | rea_preflight | rea_layer_delta | rea_canvas_app | rea_pcf | rea_plugin | rea_webresource | rea_report | rea_ui | rea_scan_guids | rea_connector | rea_replay_config\n" +
            "- connection_ref: list (default) | detail | create | update | bind | unbind | delete | undo\n" +
            "- audit: status (default) | set_org | set_table | set_column | set_retention | list_partitions | delete_record_history | purge_logs\n" +
            "- diagnostics: cleanup (preview by default) | cancel_job | pause_job | resume_job | retry_job | list_schedules | create_schedule | cancel_schedule\n" +
            "- team: list | detail | list_members | create | update | delete | add_members | remove_members\n" +
            "- queue: list (default) | detail | create | update | delete | list_members | add_member | remove_member\n" +
            "- connection_role: list (default) | detail | create | update | delete | associate_roles | disassociate_roles\n" +
            "- hierarchy: list_positions (default) | detail_position | create_position | update_position | delete_position | assign_position | inspect_model | configure_model\n" +
            "- search_index: status (default) | search_status | reindex (read-only guard; no public API) | set_org | set_table | set_find_columns\n" +
            "- publish: publish (default; PublishXml or PublishAll if no targets)\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://instructions_for_manage_admin | sections: role, user, business_unit, retention_policy; field_security, masking_rule, env_var; env_settings, env_apps_teams_ai; env_orgdb, env_overrides, env_mcp_clients; currency, service_endpoint, sharepoint; user_setting, user_setting_regional, user_setting_bulk, user_setting_profiles; user_setting_batches; publisher, connection_ref; solution_lifecycle; remove_active_layer; audit, diagnostics; team, search_index, publish\n" +
            "- docs://solution_rea_guide | sections: preflight_gate, checkpoint_layout, token_budget_and_batching, hard_limitations; replay_order, final_verification_gate\n" +
            "Identity: get_context(action='whoami'). Async publish: inspect_diagnostics(resource='system_jobs').")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            string? resource = null,
            string? action = null,
            [Description("Target GUID/name/key (role, solution, publisher, profile, user, env_var, env_setting, table, or publish entity CSV)")] string? target = null,
            [Description("Table filter for role/audit/search_index or publish fallback")] string? entity_name = null,
            [Description("Unmanaged solution name")] string? solution_name = null,
            JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'role', 'user', 'business_unit', 'retention_policy', 'field_security', 'masking_rule', 'env_var', 'env_setting', 'currency', 'service_endpoint', 'sharepoint_site', 'document_location', 'user_setting', 'publisher', 'solution', 'connection_ref', 'connection_role', 'audit', 'diagnostics', 'team', 'queue', 'hierarchy', 'search_index', 'publish'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("role" or "user" or "business_unit" or "retention_policy" or "field_security" or "masking_rule" or "env_var" or "env_setting" or "currency" or "service_endpoint" or "sharepoint_site" or "document_location" or "user_setting" or "publisher" or "solution" or "connection_ref" or "connection_role" or "audit" or "diagnostics" or "team" or "queue" or "hierarchy" or "search_index" or "publish"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'role', 'user', 'business_unit', 'retention_policy', 'field_security', 'masking_rule', 'env_var', 'env_setting', 'currency', 'service_endpoint', 'sharepoint_site', 'document_location', 'user_setting', 'publisher', 'solution', 'connection_ref', 'connection_role', 'audit', 'diagnostics', 'team', 'queue', 'hierarchy', 'search_index', 'publish'."));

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
            if (normalizedResource == "solution" && SolutionPackaging.SolutionReaOperations.Handles(normalizedAction))
            {
                if (payload != null && payload.Select(pair => McpPayload.NormalizeKey(pair.Key)).Distinct().Count() != payload.Count)
                    return Task.FromResult(Error($"Do not supply duplicate aliases for the same '{normalizedAction}' payload key."));
                var reaKeyError = p.ValidateAllowedKeys(
                    SolutionPackaging.SolutionReaOperations.AllowedPayloadKeys(normalizedAction),
                    $"manage_admin(solution:{normalizedAction})",
                    "docs://solution_rea_guide",
                    ["resource", "action", "target", "entity_name", "solution_name", "env"]);
                if (reaKeyError != null)
                    return Task.FromResult(reaKeyError);

                return SolutionPackaging.SolutionReaOperations.RunAsync(
                    connections, normalizedAction, target, solution_name, p, env,
                    ConfirmationHandler ?? InteractiveConfirmation.FormHandler(server),
                    () => WorkspaceResolver != null ? WorkspaceResolver(cancellationToken) : WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                    cancellationToken);
            }
            var allowedKeys = normalizedResource switch
            {
                "role" => RoleKeys,
                "user" => UserKeys,
                "business_unit" => BusinessUnitKeys,
                "retention_policy" => RetentionPolicyKeys,
                "field_security" => normalizedAction switch
                {
                    "create" or "update" => FieldSecurityProfileKeys,
                    "copy" => FieldSecurityCopyKeys,
                    "set_permissions" or "remove_permissions" => FieldSecurityPermissionKeys,
                    "assign" or "unassign" => FieldSecurityMembershipKeys,
                    "effective_permissions" => FieldSecurityEffectiveKeys,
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
                "currency" => CurrencyKeys,
                "service_endpoint" => ServiceEndpointKeys,
                "sharepoint_site" or "document_location" => SharePointKeys,
                "publisher" => PublisherKeys,
                "solution" => normalizedAction switch
                {
                    "remove_active_layer" => RemoveActiveLayerKeys,
                    "add_component" => AddComponentKeys,
                    "remove_component" => RemoveComponentKeys,
                    "export_translation" or "validate_translation" or "import_translation" or "update_labels" => SolutionTranslationKeys,
                    _ => SolutionLifecycleKeys
                },
                "connection_ref" => ConnectionRefKeys,
                "connection_role" => ConnectionRoleKeys,
                "audit" => AuditKeys,
                "diagnostics" => DiagnosticsKeys,
                "team" => TeamKeys,
                "queue" => QueueKeys,
                "hierarchy" => HierarchyKeys,
                "search_index" => SearchIndexKeys,
                _ => PublishKeys
            };
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_admin({normalizedResource})", "docs://instructions_for_manage_admin",
                ["resource", "action", "target", "entity_name", "solution_name", "env"]);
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

            if (normalizedResource == "queue")
            {
                return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    QueueOperations.RunAsync(conn, normalizedAction, target, p, InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "connection_role")
            {
                return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    ConnectionRoleOperations.RunAsync(conn, normalizedAction, target, p, InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "hierarchy")
            {
                return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    HierarchyOperations.RunAsync(conn, normalizedAction, target, p, InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "field_security")
            {
                var readAction = normalizedAction.Length == 0 ? "list" : normalizedAction;
                if (readAction is not ("list" or "detail" or "create" or "update" or "copy" or "set_permissions" or "remove_permissions" or "assign" or "unassign" or "effective_permissions" or "delete" or "undo"))
                    return Task.FromResult(Error("field_security supports 'list', 'detail', 'create', 'update', 'copy', 'set_permissions', 'remove_permissions', 'assign', 'unassign', 'effective_permissions', 'delete', and 'undo'."));
                if (!string.IsNullOrWhiteSpace(entity_name))
                    return Task.FromResult(Error("Field security operations do not accept entity_name."));
                if (!string.IsNullOrWhiteSpace(solution_name) && readAction is not ("create" or "copy"))
                    return Task.FromResult(Error("solution_name is only supported for field_security create or copy."));
                if (readAction == "undo")
                {
                    return McpToolInvocation.InvokeAsync(connections, env, conn =>
                        FieldSecurityDelete.UndoAsync(conn, p.GetNullableString("backup_path"),
                            async () => WorkspaceResolver != null ? await WorkspaceResolver(cancellationToken).ConfigureAwait(false) : await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false),
                            cancellationToken), cancellationToken);
                }
                if (readAction == "effective_permissions")
                {
                    var rawUserId = p.GetNullableString("user_id") ?? target;
                    if (!Guid.TryParse(rawUserId?.Trim(), out var effectiveUserId) || effectiveUserId == Guid.Empty)
                        return Task.FromResult(Error("target or payload.user_id must be a non-empty systemuser GUID for effective_permissions."));
                    return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                        FieldSecurityInspection.ReadEffectivePermissions(conn, effectiveUserId, cancellationToken)), cancellationToken);
                }
                var profileId = Guid.Empty;
                if (readAction is "detail" or "update" or "copy" or "set_permissions" or "remove_permissions" or "assign" or "unassign" or "delete" && (!Guid.TryParse(target?.Trim(), out profileId) || profileId == Guid.Empty))
                    return Task.FromResult(Error("target must be a non-empty Field Security Profile GUID for detail, update, copy, set_permissions, remove_permissions, assign, unassign, or delete."));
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
                if (readAction == "copy")
                {
                    return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                        FieldSecurityMutation.Copy(conn, profileId, p.GetNullableString("name"), p.GetNullableString("description"),
                            p.GetBool("include_members", false), solution_name, cancellationToken)), cancellationToken);
                }
                if (readAction == "remove_permissions")
                {
                    return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                        FieldSecurityMutation.RemovePermissions(conn, profileId, payload, cancellationToken)), cancellationToken);
                }
                if (readAction is "assign" or "unassign")
                {
                    if (p.HasKey("user_ids") || p.HasKey("team_ids"))
                    {
                        if (p.HasKey("user_id") || p.HasKey("team_id"))
                            return Task.FromResult(Error("Do not combine single user_id/team_id with batch user_ids/team_ids."));
                        return McpToolInvocation.InvokeAsync(connections, env, conn => Task.FromResult(
                            FieldSecurityMembership.SetBatch(conn, profileId, p.GetStringArray("user_ids"), p.GetStringArray("team_ids"),
                                readAction == "assign", false, cancellationToken)), cancellationToken);
                    }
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
                if (settingAction is not ("list" or "detail" or "set" or "reset_override" or "list_definitions" or "undo"))
                    return Task.FromResult(Error($"Invalid action '{action?.Trim()}' for resource 'env_setting'.", "Valid actions: 'list', 'detail', 'set', 'reset_override', 'list_definitions', 'undo'."));
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Environment settings apply to the selected environment. Omit entity_name and solution_name."));
                if (settingAction == "undo")
                {
                    return McpToolInvocation.InvokeAsync(connections, env, conn => OrganizationSettings.UndoAsync(
                        conn, p.GetNullableString("backup_path"),
                        () => WorkspaceResolver != null ? WorkspaceResolver(cancellationToken) : WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                        cancellationToken), cancellationToken);
                }
                if (settingAction == "reset_override")
                {
                    return McpToolInvocation.InvokeAsync(connections, env, conn => OrganizationSettings.ResetOverrideAsync(
                        conn, target,
                        UserSettingsConfirmation ?? InteractiveConfirmation.FormHandler(server),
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

            if (normalizedResource == "currency")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Currency operations do not accept entity_name or solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => CurrencyOperations.RunAsync(
                    conn, normalizedAction, target, p,
                    UserSettingsConfirmation ?? InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "service_endpoint")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Service endpoint operations do not accept entity_name or solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => ServiceEndpointOperations.RunAsync(
                    conn, normalizedAction, target, p,
                    UserSettingsConfirmation ?? InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource is "sharepoint_site" or "document_location")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("SharePoint operations do not accept entity_name or solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => SharePointOperations.RunAsync(
                    conn, normalizedResource, normalizedAction, target, p,
                    UserSettingsConfirmation ?? InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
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

                if (normalizedAction is "export_translation" or "validate_translation" or "import_translation" or "update_labels")
                {
                    var translationTarget = !string.IsNullOrWhiteSpace(target) ? target : solution_name;
                    return McpToolInvocation.InvokeAsync(connections, env, conn => SolutionTranslationOperations.RunAsync(
                        conn, normalizedAction, translationTarget, entity_name, p,
                        () => WorkspaceResolver != null ? WorkspaceResolver(cancellationToken) : WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                        UserSettingsConfirmation ?? InteractiveConfirmation.FormHandler(server),
                        cancellationToken), cancellationToken);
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

            if (normalizedResource == "user")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("User operations do not accept entity_name or solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => UserManagementOperations.RunAsync(
                    conn, normalizedAction, target, p,
                    InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "business_unit")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Business unit operations do not accept entity_name or solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => BusinessUnitOperations.RunAsync(
                    conn, normalizedAction, target, p,
                    InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "retention_policy")
            {
                if (!string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Retention policy operations do not accept solution_name."));
                return McpToolInvocation.InvokeAsync(connections, env, conn => RetentionPolicyOperations.RunAsync(
                    conn, normalizedAction, target, entity_name, p,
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
                            if (normalizedAction is "list_members" or "list_bu_roles" or "get_misc_privileges" or "set_misc_privileges")
                                return await RoleGovernanceOperations.RunAsync(
                                    conn, normalizedAction, target, p,
                                    InteractiveConfirmation.FormHandler(server), cancellationToken).ConfigureAwait(false);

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
                            if (normalizedAction == "export_batch")
                                return await EnvironmentVariableBatchOperations.ExportBatchAsync(conn, solution_name, p, cancellationToken).ConfigureAwait(false);
                            if (normalizedAction is "validate_batch" or "apply_batch")
                                return await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(conn, normalizedAction, solution_name, p, cancellationToken).ConfigureAwait(false);

                            var varName = target ?? "";
                            var envVarWorker = new ManageEnvironmentVariableTool(conn.OrgService, conn.Options, conn.Context)
                            {
                                AskUser = InteractiveConfirmation.FormHandler(server),
                                EnvironmentLabel = conn.EnvFolderName,
                                EnvironmentHost = conn.EnvironmentHost
                            };
                            if (normalizedAction is "delete" or "clear" or "undo")
                                envVarWorker.WorkspaceFolder = await WorkspaceFolderHelper.GetAsync(server, cancellationToken).ConfigureAwait(false);
                            var advanced = ParseEnvVarAdvancedInput(p, out var advancedError);
                            if (advancedError != null)
                                return advancedError;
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
                                backup_path: p.GetString("backup_path"),
                                advanced: advanced).ConfigureAwait(false);
                        }

                        default:
                        {
                            var entities = !string.IsNullOrWhiteSpace(target) ? target : (entity_name ?? "");
                            return await new PublishCustomizationsTool(conn.OrgService, conn.Options, conn.Context).PublishAsync(
                                conn, InteractiveConfirmation.FormHandler(server), cancellationToken,
                                entities,
                                p.GetString("optionset_names"),
                                p.GetBool("include_ribbons", false),
                                p.GetString("dashboards"),
                                p.GetString("webresources"),
                                p.GetBool("include_global_optionset", false),
                                p.GetBool("include_sitemap", false),
                                p.GetString("appmodules")).ConfigureAwait(false);
                        }
                    }
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check payload types and retry.");
                }
            }, cancellationToken);
        }

        private ManageEnvironmentVariableTool.EnvVarAdvancedInput? ParseEnvVarAdvancedInput(McpPayload p, out CallToolResult? error)
        {
            error = null;
            var hasIsRequired = p.HasKey("is_required");
            var hasHint = p.HasKey("hint");
            var hasLearnMoreUrl = p.HasKey("learn_more_url");
            var hasInputControlConfig = p.HasKey("input_control_config");
            var hasSecretStore = p.HasKey("secret_store");
            var hasConnectionReference = p.HasKey("connection_reference");
            var hasParameterKey = p.HasKey("parameter_key");
            if (!hasIsRequired && !hasHint && !hasLearnMoreUrl && !hasInputControlConfig &&
                !hasSecretStore && !hasConnectionReference && !hasParameterKey)
                return null;

            bool? isRequired = null;
            if (hasIsRequired)
            {
                isRequired = p.GetNullableBool("is_required");
                if (!isRequired.HasValue)
                {
                    error = Error("payload.is_required must be a boolean (true or false).");
                    return null;
                }
            }

            int? secretStore = null;
            if (hasSecretStore)
            {
                var rawStore = p.GetNullableString("secret_store")?.Trim()?.ToLowerInvariant();
                if (rawStore is "0" or "azure_key_vault")
                    secretStore = 0;
                else
                {
                    error = Error($"Invalid payload.secret_store '{rawStore}'.", "Valid value: 'azure_key_vault' (0).");
                    return null;
                }
            }

            string? inputControlConfig = null;
            if (hasInputControlConfig && p.TryGetNode("input_control_config", out var cfgNode) && cfgNode != null)
            {
                if (cfgNode is JsonObject cfgObj)
                    inputControlConfig = cfgObj.ToJsonString();
                else if (cfgNode is JsonValue cfgVal && cfgVal.TryGetValue<string>(out var cfgStr))
                    inputControlConfig = cfgStr;
                else
                {
                    error = Error("payload.input_control_config must be a JSON object, a JSON object string, or null/empty string to clear.");
                    return null;
                }
            }

            return new ManageEnvironmentVariableTool.EnvVarAdvancedInput
            {
                HasIsRequired = hasIsRequired,
                IsRequired = isRequired,
                HasHint = hasHint,
                Hint = p.GetNullableString("hint"),
                HasLearnMoreUrl = hasLearnMoreUrl,
                LearnMoreUrl = p.GetNullableString("learn_more_url"),
                HasInputControlConfig = hasInputControlConfig,
                InputControlConfig = inputControlConfig,
                HasSecretStore = hasSecretStore,
                SecretStore = secretStore,
                HasConnectionReference = hasConnectionReference,
                ConnectionReference = p.GetNullableString("connection_reference"),
                HasParameterKey = hasParameterKey,
                ParameterKey = p.GetNullableString("parameter_key")
            };
        }
    }
}
