#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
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
            "form_type", "include_formxml", "formxml", "operations"
        ];

        private static readonly string[] FormCreateKeys = [.. FormKeys, "dry_run"];
        private static readonly string[] FormSetRoleKeys = ["role_ids", "is_fallback", "dry_run"];
        private static readonly string[] FormSetOrderKeys = ["form_ids", "form_type", "dry_run"];
        private static readonly string[] FormSetStateKeys = ["state", "dry_run"];
        private static readonly string[] FormDeleteKeys = ["dry_run"];
        private static readonly string[] FormCopyKeys = ["new_name", "description", "dry_run"];

        private static readonly string[] ViewKeys =
        [
            "is_personal_view", "fetchxml", "layoutxml", "cell_updates_json", "include_layoutjson", "description", "state"
        ];

        private static readonly string[] ViewDeleteKeys = ["is_personal_view", "publish", "dry_run"];

        private static readonly string[] ViewCopyKeys = ["new_name", "description", "is_personal_view", "dry_run"];

        private static readonly string[] ViewSharingKeys = ["user_id", "team_id"];

        private static readonly string[] ViewControlKeys =
        [
            "custom_control_name", "form_factors", "enable_editing", "enable_filtering",
            "enable_grouping", "enable_aggregation", "enable_jump_bar", "nested_grid",
            "parameters", "publish", "dry_run"
        ];

        private static readonly string[] ChartKeys =
        [
            "chart_type", "group_by_column", "aggregate_column", "aggregate_type", "measures",
            "filter", "presentationdescription", "description", "validate", "publish", "confirmed"
        ];

        private static readonly string[] AppKeys =
        [
            "app", "app_name", "display_name", "unique_name", "description", "icon_webresource",
            "operations", "max_records", "view_ids", "form_ids", "dashboard_ids", "chart_ids",
            "page_ids", "bpf_ids"
        ];

        private static readonly string[] DashboardKeys =
        [
            "kind", "layout", "tiles", "formxml", "include_formxml",
            "filter_by_column", "timeframe", "powerbi_group_id", "powerbi_dashboard_id", "embed_url", "dry_run"
        ];

        private static readonly string[] ThemeKeys =
        [
            "webresource_name", "base_palette_color", "font",
            "background", "foreground", "background_hover", "foreground_hover",
            "background_pressed", "foreground_pressed", "background_selected", "foreground_selected",
            "app_unique_name", "new_name", "logo_webresource", "logo_tooltip",
            "navbar_background_color", "navbar_shelf_color", "main_color", "accent_color",
            "global_link_color", "header_color", "page_header_background_color",
            "panel_header_background_color", "hover_link_effect", "selected_link_effect",
            "process_control_color", "default_entity_color", "default_custom_entity_color",
            "control_border", "control_shade", "background_color", "dry_run"
        ];

        private static readonly string[] AppRoleKeys = ["role_ids"];
        private static readonly string[] AppGetSettingKeys = ["setting_name", "max_records"];
        private static readonly string[] AppSetSettingKeys = ["setting_name", "value"];
        private static readonly string[] OfflineProfileKeys = ["criteria", "filter_xml", "max_records", "dry_run"];

        [McpServerTool(
            Name = "manage_ui",
            Title = "Manage Dataverse forms, views, charts, and model-driven apps",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Manage Model-Driven App UI artifacts: table forms, system/interactive/Power BI dashboards, system/personal views, system charts, and model-driven apps (SiteMap navigation + app components).\n\n" +
            "RESOURCES & ACTIONS:\n" +
            "- 'form': Table forms only (2 Main, 6 Quick View, 7 Quick Create, 11 Card): list | detail | navigation_list | get_roles | set_roles (role_ids and/or is_fallback; dry-run default) | set_order (form_type 2/6/7/11; dry-run default) | set_state | copy (payload.new_name; dry-run default) | delete (unmanaged 2/6/7/11; dry-run default) | create | update | rename | undo (read docs://instructions_for_formxml [sections: roles, order, state, delete, create, tab, fields, subgrid, webresource, pcf, navigation, event, specialized] & schema://formxml)\n" +
            "- 'dashboard': System Dashboards (kind='standard' type=0), Interactive Experience Dashboards (kind='interactive_multi'|'interactive_single' type=10), and Power BI Dashboards (kind='powerbi'): list | detail | create (layout + tiles builder or raw formxml) | update | rename | set_default | delete (dry-run default) | undo\n" +
            "- 'theme': Modern Theme XML WebResource (apply_modern → CustomThemeDefinition / OverrideAppHeaderColor) and Classic Theme (list | detail | clone | update | publish | delete with MCP Elicitation)\n" +
            "- 'view': list | detail | create (System savedquery or Personal userquery via is_personal_view=true) | update | rename | copy (Save As system/personal view; dry-run default) | set_default | set_state | delete (Public View or Personal View with MCP Elicitation) | share | unshare (Personal View GUID) | bind_control | update_control | unbind_control (PowerAppsOneGrid) | undo (read docs://instructions_for_views & schema://layoutxml)\n" +
            "- 'chart': list | detail | create | update | rename | set_default | delete (GUID only, unmanaged, dependency check, backup) | undo (read docs://schema_tools_guide [section: chart] for chart examples)\n" +
            "- 'app': list | detail (default) | create | update | update_navigation | add_components | remove_components | get_roles | set_roles (role_ids array) | get_settings (optional setting_name, max_records) | set_setting (setting_name, typed JSON value, dry-run supported) | validate | undo (read docs://instructions_for_manage_app & schema://sitemapxml)\n" +
            "- 'offline_profile': list (default) | detail | add_entity | remove_entity | publish (Mobile Offline Profiles; dry-run default)\n\n" +
            "Also see docs://schema_tools_guide. For buttons/command bars use manage_commanding.")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            [Description("Required: 'form', 'dashboard', 'theme', 'view', 'chart', 'app', or 'offline_profile'.")] string? resource = null,
            [Description("Action for the selected resource (e.g. 'list', 'detail', 'create', 'update', 'rename', 'set_default', 'set_state', 'delete', 'share', 'unshare', 'update_navigation', 'add_components', 'remove_components', 'validate', 'undo').")] string? action = null,
            [Description("Entity Display or logical name (logical name for form set_order; omit for form get_roles/set_roles/set_state/delete, system dashboard form_type=0, or app list/create).")] string? entity_name = null,
            [Description("Target GUID: form_id (required for form get_roles/set_roles/set_state/delete), view_id, chart_id, or app GUID.")] string? id = null,
            [Description("Target name or filter: form_name, view_name, chart_name, or app name/unique_name.")] string? name = null,
            [Description("Unmanaged solution Display or unique name.")] string? solution_name = null,
            [Description("Resource-specific JSON object. form: {form_type, include_formxml, formxml, operations}. form create: {form_type (2 Main, 6 Quick View, 7 Quick Create, 11 Card), formxml (inline or file), dry_run (boolean, defaults true for 2, 6, 11)}. form get_roles: omit payload. form set_roles: {role_ids (desired GUID array, [] selects Everyone), is_fallback (optional boolean), dry_run (boolean, default true)}. form set_order: {form_ids (complete ordered Form GUID array; omit for discovery), form_type (2/6/7/11, default 2), dry_run (boolean, default true)}. form set_state: {state ('active' or 'inactive'), dry_run (boolean, default true)}. form copy: {new_name (required), description (optional), dry_run (boolean, default true)}. form delete: {dry_run (boolean, default true)}. view: {is_personal_view, fetchxml, layoutxml, cell_updates_json, include_layoutjson, description, state ('active' or 'inactive' for set_state), publish (boolean for delete), user_id or team_id (one GUID for share/unshare)}. chart: {chart_type, group_by_column, aggregate_column, aggregate_type, measures, filter, presentationdescription, description, validate, publish, confirmed}. app: {app, app_name, display_name, unique_name, description, icon_webresource, operations, max_records, view_ids, form_ids, dashboard_ids, chart_ids}. app set_roles: {role_ids} (desired GUID array, preserves system roles). app get_roles: omit payload. app get_settings: {setting_name, max_records} (optional). app set_setting: {setting_name, value} (Boolean, Number, or String matching metadata).")] JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'form', 'dashboard', 'theme', 'view', 'chart', 'app', 'offline_profile'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("form" or "dashboard" or "theme" or "view" or "chart" or "app" or "offline_profile"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'form', 'dashboard', 'theme', 'view', 'chart', 'app', 'offline_profile'."));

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
                "form" => (FormKeys, "docs://instructions_for_formxml"),
                "dashboard" => (DashboardKeys, (string?)null),
                "theme" => (ThemeKeys, (string?)null),
                "view" when normalizedAction == "delete" => (ViewDeleteKeys, "docs://instructions_for_views"),
                "view" when normalizedAction == "copy" => (ViewCopyKeys, "docs://instructions_for_views"),
                "view" when normalizedAction is "share" or "unshare" => (ViewSharingKeys, "docs://instructions_for_views"),
                "view" when normalizedAction is "bind_control" or "update_control" or "unbind_control" => (ViewControlKeys, "docs://instructions_for_views"),
                "view" => (ViewKeys, "docs://instructions_for_views"),
                "chart" => (ChartKeys, (string?)null),
                "app" when normalizedAction == "get_roles" => (Array.Empty<string>(), "docs://instructions_for_manage_app"),
                "app" when normalizedAction == "set_roles" => (AppRoleKeys, "docs://instructions_for_manage_app"),
                "app" when normalizedAction == "get_settings" => (AppGetSettingKeys, "docs://instructions_for_manage_app"),
                "app" when normalizedAction == "set_setting" => (AppSetSettingKeys, "docs://instructions_for_manage_app"),
                "offline_profile" => (OfflineProfileKeys, (string?)null),
                _ => (AppKeys, "docs://instructions_for_manage_app")
            };
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_ui({normalizedResource})", docUri);
            if (keyError != null)
                return Task.FromResult(keyError);

            if (normalizedResource == "offline_profile")
            {
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(MobileOfflineProfileOperations.Run(conn, normalizedAction ?? "list", entity_name, id, name, p, cancellationToken)),
                    cancellationToken);
            }

            if (normalizedResource == "dashboard")
            {
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => ManageDashboardTool.RunAsync(conn, normalizedAction ?? "list", entity_name, id, name, solution_name, p,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "theme")
            {
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => ManageThemeTool.RunAsync(conn, normalizedAction ?? "list", id, name, solution_name, p,
                        InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "form" &&
                normalizedAction is "list" or "detail" or "create" or "update" or "undo" &&
                ((p.HasKey("form_type") && p.GetInt("form_type", -1) == 0 && (normalizedAction == "create" || string.IsNullOrWhiteSpace(entity_name))) ||
                 (string.IsNullOrWhiteSpace(entity_name) && !p.HasKey("form_type") && normalizedAction is "list" or "create")))
            {
                return Task.FromResult(Error(
                    "System Dashboards moved to manage_ui(resource='dashboard').",
                    "Use manage_ui(resource='dashboard', action='list'|'detail'|'create'|'update'|'rename'|'set_default'|'delete'|'undo') for Standard, Interactive, and Power BI dashboards."));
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

                var dryRun = p.GetJsonElement("dry_run");
                if (p.HasKey("dry_run") && dryRun?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Task.FromResult(Error("payload.dry_run must be a JSON Boolean."));

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => FormSecurityRoles.SetAsync(conn, formId, desiredIds, dryRun?.ValueKind != JsonValueKind.False,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken, isFallback), cancellationToken);
            }

            if (normalizedResource == "form" && normalizedAction == "set_order")
            {
                if (string.IsNullOrWhiteSpace(entity_name))
                    return Task.FromResult(Error("entity_name must be the table logical name for form set_order."));
                if (!string.IsNullOrWhiteSpace(id) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Form set_order uses entity_name and payload.form_ids. Omit id, name, and solution_name."));

                var dryRun = p.GetJsonElement("dry_run");
                if (p.HasKey("dry_run") && dryRun?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Task.FromResult(Error("payload.dry_run must be a JSON Boolean."));
                var preview = dryRun?.ValueKind != JsonValueKind.False;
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
                else if (!preview)
                    return Task.FromResult(Error("payload.form_ids is required when payload.dry_run is false."));

                var orderFormType = 2;
                if (p.HasKey("form_type"))
                {
                    if (p.GetJsonElement("form_type") is not { ValueKind: JsonValueKind.Number } ft || !ft.TryGetInt32(out orderFormType) ||
                        orderFormType is not (2 or 6 or 7 or 11))
                        return Task.FromResult(Error("payload.form_type must be 2 (Main), 6 (Quick View), 7 (Quick Create), or 11 (Card)."));
                }

                var entity = entity_name.Trim().ToLowerInvariant();
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => FormOrder.SetAsync(conn, entity, desiredIds, preview,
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
                var dryRun = p.GetJsonElement("dry_run");
                if (p.HasKey("dry_run") && dryRun?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Task.FromResult(Error("payload.dry_run must be a JSON Boolean."));

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(FormState.Set(conn, formId, state == "active",
                        dryRun?.ValueKind != JsonValueKind.False, cancellationToken)), cancellationToken);
            }

            if (normalizedResource == "form" && normalizedAction == "delete")
            {
                if (!Guid.TryParse(id, out var formId) || formId == Guid.Empty)
                    return Task.FromResult(Error("id must be a non-empty Main Form GUID for form delete.",
                        "Use manage_ui(resource='form', action='set_order', entity_name=<table>) to discover active and inactive forms."));
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Form delete selects by GUID in id. Omit entity_name, name, and solution_name."));
                var dryRun = p.GetJsonElement("dry_run");
                if (p.HasKey("dry_run") && dryRun?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Task.FromResult(Error("payload.dry_run must be a JSON Boolean."));

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => FormDelete.RunAsync(conn, formId, dryRun?.ValueKind != JsonValueKind.False,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken), cancellationToken);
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
                var dryRun = p.GetJsonElement("dry_run");
                if (p.HasKey("dry_run") && dryRun?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Task.FromResult(Error("payload.dry_run must be a JSON Boolean."));

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(FormCopy.Run(conn, sourceFormId, newName!, description, solution_name,
                        dryRun?.ValueKind != JsonValueKind.False, cancellationToken)), cancellationToken);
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
                var dryRun = p.GetBool("dry_run", true);
                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => Task.FromResult(ViewPersonalAndCopyOperations.CopyView(conn, sourceViewId, newName!,
                        p.GetNullableString("description"), isPersonal, solution_name, dryRun, cancellationToken)), cancellationToken);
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
                        InteractiveConfirmation.FormHandler(server), cancellationToken), cancellationToken);
            }

            if (normalizedResource == "view" && normalizedAction is "bind_control" or "update_control" or "unbind_control")
            {
                if (!Guid.TryParse(id, out var viewId) || viewId == Guid.Empty)
                    return Task.FromResult(Error($"id must be a non-empty System View (savedquery) GUID for view {normalizedAction}.",
                        "Use manage_ui(resource='view', action='list', entity_name=<table>) to find the view ID."));
                if (!string.IsNullOrWhiteSpace(name))
                    return Task.FromResult(Error($"View {normalizedAction} selects by GUID in id. Omit name."));

                return McpToolInvocation.InvokeAsync(connections, env,
                    conn => ViewCustomControlOperations.RunAsync(conn, normalizedAction, viewId, p, solution_name,
                        () => WorkspaceFolderHelper.GetAsync(server, cancellationToken), cancellationToken), cancellationToken);
            }

            var isFormCreate = normalizedResource == "form" && normalizedAction == "create";
            bool? formCreateDryRun = null;
            if (isFormCreate && p.HasKey("dry_run"))
            {
                var dryRun = p.GetJsonElement("dry_run");
                if (dryRun?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return Task.FromResult(Error("payload.dry_run must be a JSON Boolean."));
                formCreateDryRun = dryRun.Value.GetBoolean();
            }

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
                            return await new ManageFormTool(conn.OrgService, conn.Options, conn.Context) { _envFolder = conn.EnvFolderName }.manage_form(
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
                                formCreateDryRun).ConfigureAwait(false);

                        case "view":
                            return await new ManageViewTool(conn.OrgService, conn.Options, conn.Context, conn.WebApi) { _envFolder = conn.EnvFolderName }.manage_view(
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
                                p.GetNullableString("team_id")).ConfigureAwait(false);

                        case "chart":
                            return await new ManageChartTool(conn.OrgService, conn.Options, conn.Context) { _envFolder = conn.EnvFolderName }.manage_chart(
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
                                p.GetBool("confirmed", false)).ConfigureAwait(false);

                        default:
                        {
                            var appSelector = !string.IsNullOrWhiteSpace(id)
                                ? id
                                : (!string.IsNullOrWhiteSpace(name) ? name : p.GetString("app"));
                            var appNameFilter = p.HasKey("app_name") ? p.GetString("app_name") : (name ?? "");
                            return await new ManageAppTool(conn.OrgService, conn.Options, conn.Context) { _envFolder = conn.EnvFolderName }.manage_app(
                                server,
                                string.IsNullOrWhiteSpace(action) ? "detail" : action,
                                appSelector,
                                appNameFilter,
                                solution_name ?? "",
                                p.GetString("display_name"),
                                p.GetString("unique_name"),
                                p.GetString("description"),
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
                                p.GetStringArray("bpf_ids")).ConfigureAwait(false);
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
