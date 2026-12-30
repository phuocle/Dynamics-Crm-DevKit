#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SiteMap;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Theme;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.View;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class ManageUiTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] FormKeys =
        [
            "form_type", "include_formxml", "formxml", "operations", "backup_path", "publish"
        ];
        private static readonly string[] FormUndoKeys = ["backup_path", "publish"];

        private static readonly string[] FormCreateKeys = [.. FormKeys];
        private static readonly string[] FormSetRoleKeys = ["role_ids", "is_fallback", "publish"];
        private static readonly string[] FormSetOrderKeys = ["form_ids", "form_type", "publish"];
        private static readonly string[] FormSetStateKeys = ["state", "publish"];
        private static readonly string[] FormDeleteKeys = ["publish"];
        private static readonly string[] FormCopyKeys = ["new_name", "description", "publish"];

        private static readonly string[] ViewKeys =
        [
            "is_personal_view", "scope", "query_type", "fetchxml", "layoutxml", "cell_updates_json", "include_layoutjson", "description", "state", "status_code", "statuscode", "publish", "backup_path", "backup_path2"
        ];
        private static readonly string[] ViewUndoKeys = ["backup_path", "backup_path2", "is_personal_view", "publish"];

        private static readonly string[] ViewReadKeys = ["is_personal_view", "include_layoutjson", "include_view_definition"];

        private static readonly string[] ViewDeleteKeys = ["is_personal_view", "publish"];

        private static readonly string[] ViewCopyKeys = ["new_name", "description", "is_personal_view", "publish"];

        private static readonly string[] ViewSharingKeys = ["user_id", "team_id"];
        private static readonly string[] ViewListSharesKeys = ["max_records", "page", "is_personal_view", "scope"];
        private static readonly string[] ViewShareBatchKeys = ["recipients", "user_ids", "team_ids", "access_rights", "replace", "is_personal_view", "scope"];

        private static readonly string[] ViewControlKeys =
        [
            .. PowerAppsGridControlBuilder.SharedGridOptionKeys, "view_type", "is_personal_view", "scope", "publish"
        ];

        private static readonly string[] TableGridControlKeys =
        [
            .. PowerAppsGridControlBuilder.SharedGridOptionKeys, "publish"
        ];
        private static readonly string[] TableGridUndoKeys = ["backup_path", "publish"];

        private static readonly string[] ChartKeys =
        [
            "scope", "owner_id", "datadescription",
            "chart_type", "group_by_column", "secondary_group_by_column", "date_grouping",
            "top_count", "bottom_count", "series_colors",
            "aggregate_column", "aggregate_type", "measures",
            "filter", "presentationdescription", "description", "validate", "publish", "confirmed", "backup_path"
        ];

        private static readonly string[] AppKeys =
        [
            "app", "display_name", "unique_name", "description", "icon_webresource", "welcome_page_webresource",
            "operations", "max_records", "view_ids", "form_ids", "dashboard_ids", "chart_ids",
            "page_ids", "bpf_ids", "offline_profile_ids", "webresource_ids", "component_types", "backup_path", "publish"
        ];

        private static readonly string[] DashboardKeys =
        [
            "scope", "kind", "layout", "tiles", "formxml", "include_formxml",
            "filter_by_column", "timeframe", "description", "role_ids", "backup_path", "publish"
        ];

        private static readonly string[] ThemeKeys =
        [
            "webresource_name", "font", "colors", "app_unique_name",
            "new_name", "logo_id", "logo_webresource", "logo_tooltip", "setting_name", "backup_path",
            "navbarbackgroundcolor", "navbarshelfcolor", "headercolor", "globallinkcolor",
            "selectedlinkeffect", "hoverlinkeffect", "processcontrolcolor", "defaultentitycolor",
            "defaultcustomentitycolor", "controlshade", "controlborder", "backgroundcolor",
            "accentcolor", "maincolor", "pageheaderbackgroundcolor", "panelheaderbackgroundcolor"
        ];

        private static readonly string[] AppRoleKeys = ["role_ids", "publish"];
        private static readonly string[] AppGetSettingKeys = ["setting_name", "max_records", "filter", "overridable_only", "overridden_only", "include_hidden"];
        private static readonly string[] AppSetSettingKeys = ["setting_name", "value", "publish"];
        private static readonly string[] AppSetSettingsKeys = ["settings", "publish"];
        private static readonly string[] AppResetSettingKeys = ["setting_name", "publish"];
        private static readonly string[] AppDeleteKeys = ["app", "publish"];
        private static readonly string[] SiteMapDeleteKeys = ["publish"];
        private static readonly string[] OfflineProfileKeys =
        [
            "description", "new_name", "item_id", "criteria", "filter_xml",
            "user_id", "team_id", "allow_multiple",
            "relationship_name", "target_entity", "association_name", "association_id",
            "max_records", "backup_path"
        ];

        [McpServerTool(
            Name = "manage_ui",
            Title = "Manage Dataverse forms, dialogs, dashboards, themes, views, charts, model-driven apps, sitemaps, and offline profiles",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Manage model-driven app UI artifacts.\n" +
            "| Resource | Actions | Key params |\n" +
            "| --- | --- | --- |\n" +
            "| form | list, detail, navigation_list, create, update, rename, copy, get_roles, set_roles, set_order, set_state, delete, undo | entity_name; id/name |\n" +
            "| dialog | list, detail, validate, create, publish, update, copy, delete, undo | type 8 global only (set_state & entity-bound blocked); omit entity_name; name+solution_name+spec |\n" +
            "| dashboard | list (default), detail, create, update, rename, set_default, delete, undo, get_roles, set_roles | id/name; omit entity_name for global; payload.scope='system'|'personal' |\n" +
            "| theme | list (default), detail, create_classic, get_modern, reset_modern, apply_modern, clone, update, publish, delete, undo | id/name or webresource_name |\n" +
            "| view | list, detail, create, update, rename, copy, set_default, set_state, share, unshare, list_shares, share_batch, bind_control, update_control, unbind_control, delete, undo | entity_name; id/name |\n" +
            "| table_grid | detail (default), bind_control, update_control, unbind_control, undo | entity_name |\n" +
            "| chart | list, detail, create, update, rename, set_default, delete, undo | entity_name; id/name; payload.scope='system'|'personal', datadescription |\n" +
            "| app | list, detail (default), create, update, update_navigation, add_components, remove_components, get_roles, set_roles, get_settings, set_setting, set_settings, reset_setting, validate, delete, undo | id/name; create: solution_name+display_name |\n" +
            "| sitemap | list (default), detail, update, delete | id/name; update supports operations/sitemap_xml (blocks managed & unconfirmed default); delete unmanaged unreferenced non-default |\n" +
            "| offline_profile | list (default), detail, create, update_profile, add_entity, update_item_filter, remove_entity, assign, unassign, add_association, remove_association, publish, delete, undo | id/name; entity_name for item/association edits |\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://instructions_for_dialogxml | sections: intent, list_detail; spec, controls, parameters, events; lookup, wizard, pcf; validate, create, publish, update_undo; diagnostics, limitations, client_example\n" +
            "- docs://instructions_for_formxml | sections: create_form; read_roles, set_roles; set_order; set_state; delete_form; update=operation_contract, tabs_sections, tab_section_positioning; manage_fields, manage_subgrid; controls=form_webresource, form_pcf, related_navigation; libraries_events, specialized_controls; safety=backup, rollback; checks=verify_fields, before_changes, after_changes; naming_conventions, placement_rules; structure_reference, control_classids; dashboards\n" +
            "- docs://instructions_for_views | sections: fetchxml_query; quick_find; custom_icons; view_pcf; set_state; delete_view; share_personal_view; view_names; description_solution; structure, layoutxml, hidden_columns; safety=auto_backup, rollback, verify_fields, after_changes\n" +
            "- docs://instructions_for_manage_app | sections: create_app; update_app; nav_positions, nav_examples; app_roles; app_settings; app_components, pages_bpf_wiring; golden_rules, read_before_write; in_app_notifications; theme, offline_profile\n" +
            "- docs://schema_tools_guide | sections: chart\n" +
            "XML schemas: schema://dialogxml, schema://formxml, schema://layoutxml. Command bars: manage_commanding; Custom Pages/PCF: inspect_metadata.")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            string? resource = null,
            string? action = null,
            [Description("Display/logical name. set_order: logical")] string? entity_name = null,
            [Description("Artifact GUID")] string? id = null,
            [Description("Display/unique name, filter or new name")] string? name = null,
            [Description("Unmanaged solution Display or unique name.")] string? solution_name = null,
            [Description("Use only keys for this action")] JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'form', 'dialog', 'dashboard', 'theme', 'view', 'table_grid', 'chart', 'app', 'sitemap', 'offline_profile'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource == "dialog")
                return DialogOperations.InvokeAsync(connections, action, entity_name, id, name, solution_name, payload, env, cancellationToken,
                    () => WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                    InteractiveConfirmation.FormHandler(server));

            if (normalizedResource is not ("form" or "dashboard" or "theme" or "view" or "table_grid" or "chart" or "app" or "sitemap" or "offline_profile"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'form', 'dialog', 'dashboard', 'theme', 'view', 'table_grid', 'chart', 'app', 'sitemap', 'offline_profile'."));

            var p = McpPayload.From(payload);
            var normalizedAction = action?.Trim().ToLowerInvariant();
            var (allowedKeys, docUri) = normalizedResource switch
            {
                "form" when normalizedAction == "get_roles" => (Array.Empty<string>(), "docs://instructions_for_formxml"),
                "form" when normalizedAction == "set_roles" => (FormSetRoleKeys, "docs://instructions_for_formxml"),
                "form" when normalizedAction == "set_order" => (FormSetOrderKeys, "docs://instructions_for_formxml"),
                "form" when normalizedAction == "set_state" => (FormSetStateKeys, "docs://instructions_for_formxml"),
                "form" when normalizedAction == "delete" => (FormDeleteKeys, "docs://instructions_for_formxml"),
                "form" when normalizedAction == "copy" => (FormCopyKeys, "docs://instructions_for_formxml"),
                "form" when normalizedAction == "create" => (FormCreateKeys, "docs://instructions_for_formxml"),
                "form" when normalizedAction == "undo" => (FormUndoKeys, "docs://instructions_for_formxml"),
                "form" => (FormKeys, "docs://instructions_for_formxml"),
                "dashboard" => (DashboardKeys, "docs://instructions_for_formxml"),
                "theme" when normalizedAction is "apply_modern" or "reset_modern" => ([.. ThemeKeys, "publish"], "docs://instructions_for_manage_app"),
                "theme" => (ThemeKeys, "docs://instructions_for_manage_app"),
                "view" when normalizedAction is "list" or "detail" => (ViewReadKeys, "docs://instructions_for_views"),
                "view" when normalizedAction == "delete" => (ViewDeleteKeys, "docs://instructions_for_views"),
                "view" when normalizedAction == "copy" => (ViewCopyKeys, "docs://instructions_for_views"),
                "view" when normalizedAction == "undo" => (ViewUndoKeys, "docs://instructions_for_views"),
                "view" when normalizedAction is "share" or "unshare" => (ViewSharingKeys, "docs://instructions_for_views"),
                "view" when normalizedAction == "list_shares" => (ViewListSharesKeys, "docs://instructions_for_views"),
                "view" when normalizedAction == "share_batch" => (ViewShareBatchKeys, "docs://instructions_for_views"),
                "view" when normalizedAction is "bind_control" or "update_control" or "unbind_control" => (ViewControlKeys, "docs://instructions_for_views"),
                "view" => (ViewKeys, "docs://instructions_for_views"),
                "table_grid" when string.IsNullOrEmpty(normalizedAction) || normalizedAction == "detail" => (Array.Empty<string>(), "docs://instructions_for_views"),
                "table_grid" when normalizedAction == "undo" => (TableGridUndoKeys, "docs://instructions_for_views"),
                "table_grid" => (TableGridControlKeys, "docs://instructions_for_views"),
                "chart" => (ChartKeys, "docs://schema_tools_guide"),
                "app" when normalizedAction == "get_roles" => (Array.Empty<string>(), "docs://instructions_for_manage_app"),
                "app" when normalizedAction == "set_roles" => (AppRoleKeys, "docs://instructions_for_manage_app"),
                "app" when normalizedAction == "get_settings" => (AppGetSettingKeys, "docs://instructions_for_manage_app"),
                "app" when normalizedAction == "set_setting" => (AppSetSettingKeys, "docs://instructions_for_manage_app"),
                "app" when normalizedAction == "set_settings" => (AppSetSettingsKeys, "docs://instructions_for_manage_app"),
                "app" when normalizedAction == "reset_setting" => (AppResetSettingKeys, "docs://instructions_for_manage_app"),
                "app" when normalizedAction == "delete" => (AppDeleteKeys, "docs://instructions_for_manage_app"),
                "sitemap" when string.IsNullOrEmpty(normalizedAction) || normalizedAction == "list" => (SiteMapOperations.ListKeys, "docs://instructions_for_manage_app"),
                "sitemap" when normalizedAction == "detail" => (SiteMapOperations.DetailKeys, "docs://instructions_for_manage_app"),
                "sitemap" when normalizedAction == "update" => (SiteMapOperations.UpdateKeys, "docs://instructions_for_manage_app"),
                "sitemap" => (SiteMapDeleteKeys, "docs://instructions_for_manage_app"),
                "offline_profile" => (OfflineProfileKeys, "docs://instructions_for_manage_app"),
                _ => (AppKeys, "docs://instructions_for_manage_app")
            };
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_ui({normalizedResource})", docUri,
                ["resource", "action", "entity_name", "id", "name", "solution_name", "env"]);
            if (keyError != null)
                return Task.FromResult(keyError);

            bool publish;
            try
            {
                publish = p.GetBool("publish", true);
            }
            catch (ArgumentException ex)
            {
                return Task.FromResult(Error(ex.Message, "payload.publish must be a boolean (true or false)."));
            }

            return InvokeWithPublishScopeAsync(publish, () =>
                InvokeCoreAsync(server, normalizedResource, action, normalizedAction, entity_name, id, name, solution_name, p, env, cancellationToken));
        }

        private static async Task<CallToolResult> InvokeWithPublishScopeAsync(bool publish, Func<Task<CallToolResult>> execute)
        {
            using var publishScope = publish ? null : PublishHelper.SuppressPublish();
            return await execute().ConfigureAwait(false);
        }

        private Task<CallToolResult> InvokeCoreAsync(
            McpServer? server,
            string normalizedResource,
            string? action,
            string? normalizedAction,
            string? entity_name,
            string? id,
            string? name,
            string? solution_name,
            McpPayload p,
            string? env,
            CancellationToken cancellationToken)
        {
            if (normalizedResource == "sitemap")
            {
                if (normalizedAction == "delete")
                {
                    if (!Guid.TryParse(id, out var siteMapId) || siteMapId == Guid.Empty)
                        return Task.FromResult(Error("id must be a non-empty SiteMap GUID for sitemap delete.",
                            "Provide the orphaned SiteMap GUID in id."));
                    if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(solution_name))
                        return Task.FromResult(Error("SiteMap delete selects by GUID in id. Omit entity_name, name, and solution_name."));
                }

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => SiteMapOperations.RunAsync(conn, action, id, name, p,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken,
                        InteractiveConfirmation.FormHandler(server)), cancellationToken);
            }

            if (normalizedResource == "offline_profile")
            {
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => MobileOfflineProfileOperations.RunAsync(conn, normalizedAction ?? "list", entity_name, id, name, p, cancellationToken,
                        InteractiveConfirmation.FormHandler(server),
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken),
                        solution_name),
                    cancellationToken);
            }

            if (normalizedResource == "dashboard")
            {
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => ManageDashboardTool.RunAsync(conn, normalizedAction ?? "list", entity_name, id, name, solution_name, p,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken,
                        InteractiveConfirmation.FormHandler(server)), cancellationToken);
            }

            if (normalizedResource == "theme")
            {
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => ManageThemeTool.RunAsync(conn, normalizedAction ?? "list", id, name, solution_name, p,
                        InteractiveConfirmation.FormHandler(server), cancellationToken,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "form" &&
                normalizedAction is "list" or "detail" or "create" or "update" &&
                ((p.HasKey("form_type") && p.GetInt("form_type", -1) == 0 && (normalizedAction == "create" || string.IsNullOrWhiteSpace(entity_name))) ||
                 (string.IsNullOrWhiteSpace(entity_name) && !p.HasKey("form_type") && normalizedAction is "list" or "create")))
            {
                return Task.FromResult(Error(
                    "System Dashboards moved to manage_ui(resource='dashboard').",
                    "Use manage_ui(resource='dashboard', action='list'|'detail'|'create'|'update'|'rename'|'set_default'|'delete'|'undo'|'get_roles'|'set_roles') for Standard and Interactive system dashboards (or payload.scope='personal' for userform standard dashboards). Power BI dashboards (type=103) are read-only (list/detail only; create/update in make.powerapps.com)."));
            }

            if (normalizedResource == "form" && normalizedAction is ("get_roles" or "set_roles"))
            {
                if (!Guid.TryParse(id, out var formId) || formId == Guid.Empty)
                    return Task.FromResult(Error($"id must be a non-empty Main Form GUID for form {normalizedAction}.",
                        "Use manage_ui(resource='form', action='list', entity_name=<table>) to find the form ID."));
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error($"Form {normalizedAction} uses id only. Omit entity_name, name, and solution_name."));

                if (normalizedAction == "get_roles")
                    return McpToolInvocation.InvokeAsync(connections, env,
                        conn => Task.FromResult(FormSecurityRoles.Read(conn.OrgService, formId, cancellationToken)), cancellationToken);

                bool? isFallback = null;
                if (p.HasKey("is_fallback"))
                {
                    var fbProp = p.GetJsonElement("is_fallback");
                    if (fbProp?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return Task.FromResult(Error("payload.is_fallback must be a JSON Boolean."));
                    isFallback = fbProp.Value.GetBoolean();
                }

                HashSet<Guid>? desiredIds = null;
                if (p.HasKey("role_ids"))
                {
                    if (p.GetJsonElement("role_ids") is not { ValueKind: JsonValueKind.Array } roleIds)
                        return Task.FromResult(Error("payload.role_ids must be an array of role GUIDs. Pass [] to select Everyone."));
                    desiredIds = new HashSet<Guid>();
                    foreach (var roleId in roleIds.EnumerateArray())
                    {
                        if (roleId.ValueKind != JsonValueKind.String || !Guid.TryParse(roleId.GetString(), out var roleGuid) ||
                            roleGuid == Guid.Empty || !desiredIds.Add(roleGuid))
                            return Task.FromResult(Error("payload.role_ids must contain distinct non-empty role GUIDs."));
                    }
                }
                else if (isFallback == null)
                {
                    return Task.FromResult(Error("payload.role_ids must be an array of role GUIDs. Pass [] to select Everyone."));
                }

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => FormSecurityRoles.SetAsync(conn, formId, desiredIds, false,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken, isFallback), cancellationToken);
            }

            if (normalizedResource == "form" && normalizedAction == "set_order")
            {
                if (string.IsNullOrWhiteSpace(entity_name))
                    return Task.FromResult(Error("entity_name must be the table logical name for form set_order."));
                if (!string.IsNullOrWhiteSpace(id) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Form set_order uses entity_name and payload.form_ids. Omit id, name, and solution_name."));

                List<Guid>? desiredIds = null;
                if (p.HasKey("form_ids"))
                {
                    if (p.GetJsonElement("form_ids") is not { ValueKind: JsonValueKind.Array } formIds || formIds.GetArrayLength() == 0)
                        return Task.FromResult(Error("payload.form_ids must be a non-empty ordered array of Main Form GUIDs."));
                    desiredIds = [];
                    var seen = new HashSet<Guid>();
                    foreach (var formId in formIds.EnumerateArray())
                    {
                        if (formId.ValueKind != JsonValueKind.String || !Guid.TryParse(formId.GetString(), out var guid) ||
                            guid == Guid.Empty || !seen.Add(guid))
                            return Task.FromResult(Error("payload.form_ids must contain distinct non-empty Main Form GUIDs."));
                        desiredIds.Add(guid);
                    }
                }

                var orderFormType = 2;
                if (p.HasKey("form_type"))
                {
                    if (p.GetJsonElement("form_type") is not { ValueKind: JsonValueKind.Number } ft || !ft.TryGetInt32(out orderFormType) ||
                        orderFormType is not (2 or 6 or 7 or 11))
                        return Task.FromResult(Error("payload.form_type must be 2 (Main), 6 (Quick View), 7 (Quick Create), or 11 (Card)."));
                }

                var entity = entity_name.Trim().ToLowerInvariant();
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => FormOrder.SetAsync(conn, entity, desiredIds, false,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken, orderFormType), cancellationToken);
            }

            if (normalizedResource == "form" && normalizedAction == "set_state")
            {
                if (!Guid.TryParse(id, out var formId) || formId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty Main Form GUID for form set_state.",
                        "Use manage_ui(resource='form', action='set_order', entity_name=<table>) to discover active and inactive forms."));
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Form set_state uses id only. Omit entity_name, name, and solution_name."));
                var state = p.GetJsonElement("state") is { ValueKind: JsonValueKind.String } requested
                    ? requested.GetString()?.Trim().ToLowerInvariant() : null;
                if (state is not ("active" or "inactive"))
                    return Task.FromResult(Error("payload.state must be 'active' or 'inactive' for form set_state."));

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(FormState.Set(conn, formId, state == "active",
                        false, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "form" && normalizedAction == "delete")
            {
                if (!Guid.TryParse(id, out var formId) || formId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty Main Form GUID for form delete.",
                        "Use manage_ui(resource='form', action='set_order', entity_name=<table>) to discover active and inactive forms."));
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Form delete selects by GUID in id. Omit entity_name, name, and solution_name."));

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => FormDelete.RunAsync(conn, formId, false,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken,
                        InteractiveConfirmation.FormHandler(server)), cancellationToken);
            }

            if (normalizedResource == "form" && normalizedAction == "copy")
            {
                if (!Guid.TryParse(id, out var sourceFormId) || sourceFormId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty source Form GUID for form copy.",
                        "Use manage_ui(resource='form', action='list', entity_name=<table>) to find the source form ID."));
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(name))
                    return Task.FromResult(Error("Form copy selects source by GUID in id. Omit entity_name and name; pass payload.new_name."));
                var newName = p.GetNullableString("new_name");
                if (string.IsNullOrWhiteSpace(newName))
                    return Task.FromResult(Error("payload.new_name is required for form copy."));
                var description = p.GetNullableString("description");

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(FormCopy.Run(conn, sourceFormId, newName!, description, solution_name,
                        false, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "view" && normalizedAction == "copy")
            {
                if (!Guid.TryParse(id, out var sourceViewId) || sourceViewId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty source View GUID for view copy.",
                        "Use manage_ui(resource='view', action='list', entity_name=<table>) to find the view ID."));
                var newName = p.GetNullableString("new_name");
                if (string.IsNullOrWhiteSpace(newName))
                    return Task.FromResult(Error("payload.new_name is required for view copy."));
                var isPersonal = p.GetBool("is_personal_view", false);
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(ViewPersonalAndCopyOperations.CopyView(conn, sourceViewId, newName!,
                        p.GetNullableString("description"), isPersonal, solution_name, false, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "view" && normalizedAction == "create" && p.GetBool("is_personal_view", false))
            {
                if (!string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("solution_name is not supported for Personal Views (userquery)."));
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(ViewPersonalAndCopyOperations.CreatePersonalView(conn, entity_name, name, p)), cancellationToken);
            }

            if (normalizedResource == "view" && normalizedAction == "delete" && p.GetBool("is_personal_view", false))
            {
                if (!Guid.TryParse(id, out var viewId) || viewId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty Personal View (userquery) GUID for delete."));
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => ViewPersonalAndCopyOperations.DeletePersonalViewAsync(conn, viewId, p,
                        InteractiveConfirmation.FormHandler(server), cancellationToken,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "view" && normalizedAction == "set_state" &&
                (p.GetBool("is_personal_view", false) || string.Equals(p.GetNullableString("scope")?.Trim(), "personal", StringComparison.OrdinalIgnoreCase)))
            {
                if (!Guid.TryParse(id, out var viewId) || viewId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty Personal View (userquery) GUID for set_state."));
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(ViewPersonalAndCopyOperations.SetPersonalViewState(conn, viewId, entity_name, p, solution_name, cancellationToken)),
                    cancellationToken);
            }

            if (normalizedResource == "view" && normalizedAction == "list_shares")
            {
                if (!Guid.TryParse(id, out var viewId) || viewId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty Personal View (userquery) GUID for list_shares."));
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(ViewPersonalSharingOperations.ListShares(conn, viewId, entity_name, p, cancellationToken)),
                    cancellationToken);
            }

            if (normalizedResource == "view" && normalizedAction == "share_batch")
            {
                if (!Guid.TryParse(id, out var viewId) || viewId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty Personal View (userquery) GUID for share_batch."));
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(ViewPersonalSharingOperations.ShareBatch(conn, viewId, entity_name, p, cancellationToken)),
                    cancellationToken);
            }

            if (normalizedResource == "table_grid")
            {
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => TableGridControlOperations.RunAsync(conn, normalizedAction, entity_name, solution_name, p,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "view" && normalizedAction is "bind_control" or "update_control" or "unbind_control")
            {
                Guid? parsedViewId = null;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    if (!Guid.TryParse(id, out var g) || g == Guid.Empty)
                        return Task.FromResult(Error($"id must be a non-empty System View (savedquery) GUID for view {normalizedAction}.",
                            "Use manage_ui(resource='view', action='list', entity_name=<table>) to find the view ID."));
                    parsedViewId = g;
                }

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => ViewCustomControlOperations.RunAsync(conn, normalizedAction, parsedViewId, entity_name, name, p, solution_name,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken), cancellationToken);
            }

            var isFormCreate = normalizedResource == "form" && normalizedAction == "create";

            if (normalizedResource == "app" && normalizedAction == "set_roles" &&
                p.GetJsonElement("role_ids") is { ValueKind: not System.Text.Json.JsonValueKind.Array })
                return Task.FromResult(Error("payload.role_ids must be an array of role GUIDs."));

            return McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    switch (normalizedResource)
                    {
                        case "form":
                            return await new ManageFormTool(conn.OrgService, conn.Options, conn.Context)
                            {
                                _envFolder = conn.EnvFolderName,
                                _environmentHost = conn.EnvironmentHost
                            }.manage_form(
                                server,
                                action ?? "",
                                entity_name ?? "",
                                id ?? "",
                                name ?? "",
                                isFormCreate ? checked((int)(p.GetNullableLong("form_type") ?? 0)) : p.GetInt("form_type", 0),
                                p.GetBool("include_formxml", normalizedAction == "detail"),
                                p.GetString("formxml"),
                                p.GetJsonString("operations"),
                                solution_name ?? "",
                                dry_run: null,
                                backup_path: p.GetString("backup_path")).ConfigureAwait(false);

                        case "view":
                            var includeDefinition = p.GetBool("include_view_definition", true);
                            if (!includeDefinition && p.GetBool("include_layoutjson", false))
                                return Error("include_layoutjson=true requires include_view_definition=true.",
                                    "Omit include_layoutjson to request columns without the view definition.");
                            return await new ManageViewTool(conn.OrgService, conn.Options, conn.Context, conn.WebApi)
                            {
                                IncludeViewDefinition = includeDefinition,
                                _envFolder = conn.EnvFolderName,
                                _environmentHost = conn.EnvironmentHost,
                                AskUser = InteractiveConfirmation.FormHandler(server)
                            }.manage_view(
                                server,
                                action ?? "",
                                entity_name ?? "",
                                id ?? "",
                                name ?? "",
                                p.GetBool("is_personal_view", false),
                                p.GetString("fetchxml"),
                                p.GetString("layoutxml"),
                                p.GetJsonString("cell_updates_json"),
                                p.GetBool("include_layoutjson", false),
                                p.GetNullableString("description"),
                                solution_name,
                                p.GetNullableString("state"),
                                p.GetBool("publish", true),
                                p.GetNullableString("user_id"),
                                p.GetNullableString("team_id"),
                                p.GetNullableString("backup_path"),
                                p.GetNullableString("backup_path2"),
                                query_type: p.GetJsonElement("query_type") is { ValueKind: JsonValueKind.Number } qtNum
                                    ? qtNum.GetRawText()
                                    : p.GetNullableString("query_type")).ConfigureAwait(false);

                        case "chart":
                        {
                            string? seriesColors = null;
                            var colorsEl = p.GetJsonElement("series_colors");
                            if (colorsEl is { ValueKind: JsonValueKind.Array } arr)
                            {
                                var colorItems = new List<string>();
                                foreach (var item in arr.EnumerateArray())
                                    colorItems.Add(item.ValueKind == JsonValueKind.String ? (item.GetString() ?? "") : item.GetRawText());
                                seriesColors = string.Join(";", colorItems);
                            }
                            else if (p.HasKey("series_colors"))
                                seriesColors = p.GetString("series_colors");

                            return await new ManageChartTool(conn.OrgService, conn.Options, conn.Context)
                            {
                                _envFolder = conn.EnvFolderName,
                                _environmentHost = conn.EnvironmentHost,
                                AskUser = InteractiveConfirmation.FormHandler(server)
                            }.manage_chart(
                                server,
                                action ?? "",
                                entity_name ?? "",
                                id ?? "",
                                name ?? "",
                                p.GetString("chart_type"),
                                p.GetString("group_by_column"),
                                p.GetString("aggregate_column"),
                                p.GetString("aggregate_type"),
                                p.GetString("measures"),
                                p.GetString("filter"),
                                p.GetString("presentationdescription"),
                                p.GetString("description"),
                                solution_name ?? "",
                                p.GetBool("validate", true),
                                p.GetBool("publish", true),
                                p.GetBool("confirmed", false),
                                p.GetString("backup_path"),
                                p.GetString("secondary_group_by_column"),
                                p.GetString("date_grouping"),
                                p.HasKey("top_count") ? p.GetInt("top_count", 0) : null,
                                p.HasKey("bottom_count") ? p.GetInt("bottom_count", 0) : null,
                                seriesColors,
                                p.GetNullableString("scope") ?? "system",
                                p.GetString("owner_id"),
                                p.GetString("datadescription")).ConfigureAwait(false);
                        }

                        default:
                        {
                            var appSelector = !string.IsNullOrWhiteSpace(id)
                                ? id
                                : (!string.IsNullOrWhiteSpace(name) ? name : p.GetString("app"));
                            var appNameFilter = name ?? "";
                            return await new ManageAppTool(conn.OrgService, conn.Options, conn.Context)
                            {
                                _envFolder = conn.EnvFolderName,
                                _environmentHost = conn.EnvironmentHost,
                                AskUser = InteractiveConfirmation.FormHandler(server)
                            }.manage_app(
                                server,
                                string.IsNullOrWhiteSpace(action) ? "detail" : action,
                                appSelector,
                                appNameFilter,
                                solution_name ?? "",
                                p.GetString("display_name"),
                                p.GetString("unique_name"),
                                p.HasKey("description") ? (p.GetString("description") ?? "") : null,
                                p.GetString("icon_webresource"),
                                p.GetJsonString("operations"),
                                p.GetInt("max_records", 100),
                                entity_name ?? "",
                                p.GetStringArray("view_ids"),
                                p.GetStringArray("form_ids"),
                                p.GetStringArray("dashboard_ids"),
                                p.GetStringArray("chart_ids"),
                                p.GetStringArray("role_ids"),
                                p.GetNullableString("setting_name"),
                                p.GetJsonElement("value"),
                                p.GetStringArray("page_ids"),
                                p.GetStringArray("bpf_ids"),
                                cancellationToken,
                                p.GetString("backup_path"),
                                p.HasKey("welcome_page_webresource") ? (p.GetString("welcome_page_webresource") ?? "") : null,
                                p.GetNullableString("filter"),
                                p.HasKey("overridable_only") ? p.GetBool("overridable_only", true) : null,
                                p.GetBool("overridden_only", false),
                                p.GetBool("include_hidden", true),
                                p.GetStringArray("offline_profile_ids"),
                                p.HasKey("description") && string.IsNullOrWhiteSpace(p.GetString("description")),
                                p.GetJsonElement("settings"),
                                webresource_ids: p.GetStringArray("webresource_ids"),
                                component_types: ParseOptionalIntArray(p, "component_types")).ConfigureAwait(false);
                        }
                    }
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check payload types and retry.");
                }
            }, cancellationToken);
        }

        private static int[]? ParseOptionalIntArray(McpPayload payload, string key)
        {
            if (!payload.HasKey(key)) return null;
            var el = payload.GetJsonElement(key);
            if (el is not { } val || val.ValueKind == JsonValueKind.Null) return null;
            if (val.ValueKind == JsonValueKind.Array)
            {
                var list = new List<int>();
                foreach (var item in val.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var n))
                        list.Add(n);
                    else if (item.ValueKind == JsonValueKind.String && int.TryParse(item.GetString(), out var s))
                        list.Add(s);
                    else
                        throw new ArgumentException($"payload.{key} must contain integer component type codes.");
                }
                return list.ToArray();
            }
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out var single))
                return [single];
            throw new ArgumentException($"payload.{key} must be an array of integers.");
        }
    }
}
