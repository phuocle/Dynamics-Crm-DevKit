#nullable enable
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp
{
    /// <summary>
    /// Publishes the router contracts alongside the SDK-generated parameters while
    /// leaving argument parsing and resource/action validation to the tools.
    /// </summary>
    internal static class McpInputSchemaEnricher
    {
        private sealed record ToolSchemaSpec(
            string[] Required,
            Dictionary<string, string[]> Enums,
            string? ObjectParamName = null,
            JsonObject? ObjectProperties = null,
            string[]? StringParams = null);

        private static JsonObject Str(string? desc = null, string? defaultValue = null) => Prop("string", desc, defaultValue);
        private static JsonObject StrEnum(string? desc, string[] values, string? defaultValue = null)
        {
            var obj = Prop("string", desc, defaultValue);
            var arr = new JsonArray();
            foreach (var v in values) arr.Add(v);
            obj["enum"] = arr;
            return obj;
        }
        private static JsonObject IntEnum(string desc, int[] values, int? defaultValue = null)
        {
            var obj = Prop("integer", desc, defaultValue);
            var arr = new JsonArray();
            foreach (var v in values) arr.Add(v);
            obj["enum"] = arr;
            return obj;
        }
        private static JsonObject Bool(string? desc = null, bool? defaultValue = null) => Prop("boolean", desc, defaultValue);
        private static JsonObject Num(string? desc = null) => Prop("number", desc);
        private static JsonObject Int(string? desc = null, int? defaultValue = null, int? minimum = null)
        {
            var obj = Prop("integer", desc, defaultValue);
            if (minimum.HasValue) obj["minimum"] = minimum.Value;
            return obj;
        }
        private static JsonObject ComponentTypeFilter()
        {
            return new JsonObject
            {
                ["type"] = new JsonArray("integer", "string", "array", "null"),
                ["description"] = "component_layers/dependencies: one integer. solution_components: optional code, CSV or array (1=Entity, 60=SystemForm, 61=WebResource).",
                ["minimum"] = 1,
                ["maximum"] = int.MaxValue,
                ["pattern"] = @"^\s*\+?0*[1-9][0-9]*(?:\s*,\s*\+?0*[1-9][0-9]*)*\s*$",
                ["minItems"] = 1,
                ["items"] = new JsonObject
                {
                    ["type"] = new JsonArray("integer", "string"),
                    ["minimum"] = 1,
                    ["maximum"] = int.MaxValue,
                    ["pattern"] = @"^\s*\+?0*[1-9][0-9]*\s*$"
                }
            };
        }

        private static JsonObject UserSettingFields()
        {
            var schema = ObjectWith("read section: user_setting", new JsonObject
            {
                ["time_zone"] = StringOrInt("Zone code/name/offset")
            });
            schema["minProperties"] = 1;
            return schema;
        }

        private static JsonObject StrArray(string? desc = null) => ArrayOf(desc, new JsonObject { ["type"] = "string" });
        private static JsonObject StrEnumArray(string? desc, string[] values)
        {
            var arr = new JsonArray();
            foreach (var v in values) arr.Add(v);
            return ArrayOf(desc, new JsonObject { ["type"] = "string", ["enum"] = arr });
        }
        private static JsonObject ArrayOf(string? desc, JsonObject items, bool acceptString = false)
        {
            var obj = new JsonObject
            {
                ["type"] = acceptString ? new JsonArray("array", "string") : JsonValue.Create("array"),
                ["items"] = items
            };
            if (desc != null) obj["description"] = desc;
            return obj;
        }

        private static JsonObject ObjectWith(string? desc, JsonObject properties, bool acceptString = false)
        {
            var obj = new JsonObject
            {
                ["type"] = acceptString ? new JsonArray("object", "string") : JsonValue.Create("object"),
                ["properties"] = properties,
                ["additionalProperties"] = true
            };
            if (desc != null) obj["description"] = desc;
            return obj;
        }

        private static JsonObject Prop(string type, string? desc, object? defaultValue = null)
        {
            var obj = new JsonObject { ["type"] = type };
            if (desc != null) obj["description"] = desc;
            if (defaultValue != null)
                obj["default"] = JsonSerializer.SerializeToNode(defaultValue);
            return obj;
        }

        private static JsonObject RowProperties() => new()
        {
            ["name"] = TypedValue("Field"),
            ["description"] = TypedValue("Field")
        };

        private static JsonObject TypedValue(string desc) => new() { ["description"] = desc };

        private static JsonObject SettingValue(string desc) => new()
        {
            ["type"] = new JsonArray("boolean", "integer", "string"),
            ["description"] = desc
        };

        private static JsonObject StringOrInt(string desc) => new()
        {
            ["type"] = new JsonArray("string", "integer"),
            ["description"] = desc
        };

        private static JsonObject Operations(string desc) =>
            ArrayOf(desc, ObjectWith(null, new JsonObject
            {
                ["action"] = Str()
            }), acceptString: true);

        private static JsonObject CellUpdates() =>
            ArrayOf(null, ObjectWith(null, new JsonObject
            {
                ["cell_name"] = Str(),
                ["set_attributes"] = ObjectWith(null, new JsonObject
                {
                    ["width"] = Str("px"),
                    ["imageproviderwebresource"] = Str(),
                    ["imageproviderfunctionname"] = Str()
                }),
                ["remove_attributes"] = StrArray()
            }), acceptString: true);

        private static JsonObject ChoiceOptions(string? desc = null) =>
            ArrayOf(desc, ObjectWith(null, new JsonObject
            {
                ["label"] = Str(),
                ["value"] = Int(),
                ["state"] = Int(),
                ["color"] = Str(),
                ["allowed_transitions"] = ArrayOf(null, new JsonObject { ["type"] = new JsonArray("integer", "string") })
            }), acceptString: true);

        private static JsonObject CustomApiItems(string? desc = null, bool includeIsOptional = true)
        {
            var props = new JsonObject
            {
                ["name"] = Str(),
                ["display_name"] = Str(),
                ["type"] = StringOrInt("Name/code"),
                ["logical_entity_name"] = Str(),
            };
            if (includeIsOptional)
                props["is_optional"] = Bool();
            props["description"] = Str();
            props["action"] = StrEnum(null, ["add", "update", "remove"]);
            return ArrayOf(desc, ObjectWith(null, props));
        }

        private static readonly Dictionary<string, ToolSchemaSpec> Specs = new(StringComparer.Ordinal)
        {
            ["read_instruction"] = new(
                Required: ["name", "section"],
                Enums: new(StringComparer.Ordinal),
                StringParams: ["name", "section"]),

            ["get_context"] = new(
                Required: [],
                Enums: new(StringComparer.Ordinal)
                {
                    ["action"] = ["whoami", "connections", "prompts", "parse_url"]
                },
                ObjectParamName: "arguments",
                ObjectProperties: new()
                {
                    ["entity_name"] = Str("Prompt argument (e.g. impact_analysis, dynamic_ribbon_flyout)"),
                    ["solution_name"] = Str("Prompt argument (e.g. pre_release_audit, scaffold_mda_module, solution_rea)"),
                    ["source_env"] = Str("Prompt argument (solution_rea)"),
                    ["target_env"] = Str("Prompt argument (solution_rea)")
                }),

            ["query_data"] = new(
                Required: ["mode"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["mode"] = ["fetchxml", "sql", "search", "suggest", "autocomplete", "search_status"],
                    ["detail_level"] = ["compact", "full"],
                    ["export_format"] = ["auto", "none", "csv", "json", "import_json"]
                }),

            ["execute_webapi"] = new(
                Required: ["url"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["method"] = ["GET", "POST", "PUT", "PATCH", "DELETE"]
                }),

            ["inspect_metadata"] = new(
                Required: [],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["tables", "solution_components", "component_layers", "custom_controls", "dependencies", "pages", "impact", "env_diff", "virtual_providers"],
                    ["detail_level"] = ["compact", "standard", "full"]
                },
                ObjectParamName: "options",
                ObjectProperties: new()
                {
                    ["custom_only"] = Bool("tables: custom tables/columns/relationships only", false),
                    ["include_intersect"] = Bool("tables", false),
                    ["names"] = Str("tables: CSV logical names"),
                    ["table_type"] = StrEnum("tables", ["standard", "virtual", "elastic", "activity"]),
                    ["include_relationships"] = Bool("tables detail: false omits relationships (defaults false with column filter)", true),
                    ["action"] = StrEnum("tables: 'get_auto_number_seed'|'get_labels'; virtual_providers: 'list_providers'|'list_sources'|'detail'; pages: 'detail'; custom_controls: 'bundle_info'", ["get_auto_number_seed", "get_labels", "list_providers", "list_sources", "detail", "bundle_info"]),
                    ["attribute_name"] = Str("tables: column logical name filter (or get_auto_number_seed/get_labels)"),
                    ["attribute_names"] = StrArray("tables: exact column logical/schema names"),
                    ["option_value"] = Int("tables (get_labels): option integer value"),
                    ["lcids"] = ArrayOf("tables (get_labels): filter LCIDs", Int()),
                    ["provider_id"] = Str("virtual_providers: EntityDataProvider GUID"),
                    ["data_source_id"] = Str("virtual_providers: EntityDataSource / datasource record GUID"),
                    ["include_sources"] = Bool("virtual_providers: include datasource records (no secrets)", true),
                    ["include_virtual_tables"] = Bool("virtual_providers: include linked virtual tables", true),
                    ["include_active_layers"] = Bool("solution_components/env_diff: unmanaged layers", false),
                    ["active_layers_only"] = Bool("solution_components", false),
                    ["include_layer_delta"] = Bool("solution_components: compare active unmanaged vs base managed layer", false),
                    ["output_path"] = Str("solution_components: optional path to save full JSON inventory (auto-saved when oversized)"),
                    ["component_type"] = ComponentTypeFilter(),
                    ["object_id"] = Str("component_layers/dependencies: component GUID"),
                    ["include_changes"] = Bool("component_layers: opt-in read msdyn_changes per layer", false),
                    ["include_component_json"] = Bool("component_layers: opt-in read msdyn_componentjson per layer", false),
                    ["max_json_chars"] = Int("component_layers: max chars per JSON field before truncation", 8000, minimum: 1),
                    ["mode"] = StrEnum("dependencies", ["for_delete", "dependent", "required"], "for_delete"),
                    ["name_match"] = StrEnum("custom_controls", ["contains", "prefix", "exact"], "contains"),
                    ["kind"] = StrEnum("custom_controls: field/dataset. Other values: pages", ["field", "dataset", "all", "custom_page", "generative_page", "canvas_app"]),
                    ["data_type"] = Str("custom_controls: supported type"),
                    ["solution_name"] = Str("pages: display/unique name"),
                    ["include_sdk_dependencies"] = Bool("impact", true),
                    ["include_forms"] = Bool("impact", true),
                    ["include_views"] = Bool("impact", true),
                    ["include_formulas"] = Bool("impact", true),
                    ["include_plugins"] = Bool("impact", true),
                    ["include_workflows"] = Bool("impact", true),
                    ["max_items_per_category"] = Int("impact", 50),
                    ["compare_env"] = Str("env_diff destination ID/alias"),
                    ["scope"] = StrEnum("env_diff", ["solution", "table", "env_vars", "roles"], "solution"),
                    ["target"] = Str("env_diff selector for scope"),
                }),

            ["inspect_automation"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["plugins", "workflows", "flows", "bpfs", "business_rules", "slas", "duplicate_rules", "messages"]
                },
                ObjectParamName: "options",
                ObjectProperties: new()
                {
                    ["message_name"] = Str("plugins: SDK message"),
                    ["type_name"] = Str("plugins: class"),
                    ["stage"] = StrEnum("plugins", ["prevalidation", "preoperation", "postoperation", "mainoperation"]),
                    ["mode"] = StrEnum("plugins: 'sync' or 'async'; workflows: 'background' or 'realtime'.", ["sync", "async", "background", "realtime"]),
                    ["active_only"] = Bool("plugins", true),
                    ["include_images"] = Bool("plugins", true),
                    ["include_config"] = Bool("plugins", false),
                    ["download"] = Bool("plugins: assembly/package", false),
                    ["package_id"] = Str("plugins: GUID"),
                    ["package_name"] = Str("plugins"),
                    ["trigger_field"] = Str("workflows: trigger column logical name"),
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("list", "runs", "action_io"),
                        ["default"] = "list",
                        ["description"] = "flows. List flows, inspect runs by flow GUID, or inspect action_io metadata (respects secureInputs/secureOutputs)."
                    },
                    ["run_id"] = Str("flows (action='action_io'): flow run GUID"),
                    ["action_name"] = Str("flows (action='action_io'): action name"),
                    ["owner_filter"] = Str("flows"),
                    ["status_filter"] = StrEnum("flows: run status", ["succeeded", "failed", "running", "cancelled", "waiting", "paused", "skipped", "suspended"]),
                    ["minutes_ago"] = Int("flows", 1440),
                    ["include_definition"] = Bool("flows: detail by GUID", false),
                    ["include_stages"] = Bool("bpfs: include stages, steps, branches, and security roles", false),
                    ["include_details"] = Bool("bpfs: alias for include_stages", false),
                    ["include_custom_actions"] = Bool("messages: include APIs too", true),
                }),

            ["inspect_diagnostics"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["audit", "plugin_traces", "system_jobs", "solution_history", "record_access", "poa_report", "workflow_log", "import_log", "health_check"]
                },
                ObjectParamName: "options",
                ObjectProperties: new()
                {
                    ["user_filter"] = Str("audit: display name/email"),
                    ["operation"] = StrEnum("audit/solution_history: operation or action name", ["Create", "Update", "Delete", "Activate", "Deactivate", "Assign", "Merge", "Cascade", "SetState", "UserAccess", "Login", "Share", "ModifyShare", "Unshare"]),
                    ["action_code"] = Str("audit: numeric action code"),
                    ["audit_id"] = Str("audit (action='detail'): audit record GUID for RetrieveAuditDetails"),
                    ["attribute_name"] = Str("audit: logical name"),
                    ["from_date"] = Str("audit/workflow_log/solution_history: ISO 8601"),
                    ["to_date"] = Str("audit/workflow_log/solution_history: ISO 8601"),
                    ["type_name"] = Str("plugin_traces: class"),
                    ["message_name"] = Str("plugin_traces"),
                    ["mode"] = StrEnum("plugin_traces", ["sync", "async"]),
                    ["errors_only"] = Bool("plugin_traces: only traces with exceptions", false),
                    ["min_duration_ms"] = Int("plugin_traces: minimum execution duration ms", minimum: 0),
                    ["pluginstepid"] = Str("plugin_traces: SdkMessageProcessingStep GUID"),
                    ["status"] = StrEnum("system_jobs/workflow_log/solution_history", ["failed", "succeeded", "waiting", "in_progress", "canceled", "running", "all"], "failed"),
                    ["operation_type"] = StrEnum("system_jobs", ["plugin", "workflow", "bulk_delete", "import", "duplicate_detection", "rollup_calculate", "rollup_calculate_single", "rollup_mass_calculate", "goal_rollup", "solution", "all"]),
                    ["name_filter"] = Str("system_jobs"),
                    ["import_job_id"] = Str("solution_history (import_log): importjob GUID"),
                    ["import_file_id"] = Str("import_log: importfile GUID"),
                    ["import_id"] = Str("import_log: import GUID"),
                    ["line_number"] = Int("import_log: line number filter", minimum: 1),
                    ["error_number"] = Int("import_log: error code filter"),
                    ["async_operation_id"] = Str("solution_history (import_log): asyncoperation GUID"),
                    ["page"] = Int("solution_history: page number", minimum: 1),
                    ["user_id"] = Str("record_access GUID"),
                    ["team_id"] = Str("record_access GUID"),
                    ["scope"] = StrEnum("poa_report", ["activity", "table", "organization"]),
                    ["top_n"] = Int("poa_report (scope='organization'): 1-100", minimum: 1),
                    ["cursor"] = Str("poa_report/workflow_log/solution_history: opaque nextCursor for paging"),
                    ["action"] = StrEnum("workflow_log/audit/solution_history", ["list", "steps", "detail", "history", "import_log"]),
                    ["workflow_id"] = Str("workflow_log: classic workflow GUID (category=0)"),
                    ["instance_id"] = Str("workflow_log: workflow instance/asyncoperation GUID"),
                    ["asyncoperation_id"] = Str("workflow_log: alias for instance_id"),
                    ["solution_name"] = Str("health_check/solution_history: display/unique name"),
                    ["checks"] = StrEnumArray("health_check", ["active_layers", "missing_dependencies", "plugin_filtering", "env_vars", "audit_summary"]),
                    ["include_findings"] = Bool("health_check: false for status and counts only", true),
                    ["severity_filter"] = StrEnum("health_check", ["all", "warning", "error"], "all"),
                }),

            ["manage_schema"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["table", "column", "relationship", "attribute_map", "key", "choice", "team_template"],
                    ["action"] =
                    [
                        "upsert", "create", "update", "enable_capabilities", "virtual_events", "create_1n", "create_nn", "delete", "undo", "add_target", "remove_target", "list", "detail", "reactivate",
                        "reorder", "update_external_values", "update_state_labels", "update_option_descriptions",
                        "validate_formula", "check_rollup_limits", "inspect_prompt"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["display_name"] = Str(),
                    ["display_collection_name"] = Str(),
                    ["description"] = Str(),
                    ["schema_name"] = Str(),
                    ["ownership_type"] = StrEnum(null, ["User", "Organization"], "User"),
                    ["table_type"] = StrEnum(null, ["Standard", "Elastic", "Activity", "Virtual"], "Standard"),
                    ["data_provider_id"] = Str(),
                    ["data_source_id"] = Str(),
                    ["external_name"] = Str(),
                    ["external_collection_name"] = Str(),
                    ["primary_id_external_name"] = Str(),
                    ["primary_attribute_external_name"] = Str(),
                    ["primary_attribute_name"] = Str(),
                    ["primary_attribute_display_name"] = Str(),
                    ["primary_attribute_max_length"] = Int(),
                    ["is_quick_create_enabled"] = Bool(),
                    ["is_audit_enabled"] = Bool("create only"),
                    ["is_duplicate_detection_enabled"] = Bool(),
                    ["change_tracking"] = Bool(),
                    ["has_notes"] = Bool(),
                    ["has_activities"] = Bool(),
                    ["is_sla_enabled"] = Bool(),
                    ["on_external_created"] = Bool(),
                    ["on_external_updated"] = Bool(),
                    ["on_external_deleted"] = Bool(),
                    ["enforce_state_transitions"] = Bool(),
                    ["status_transitions"] = ArrayOf("read section: column_status", ObjectWith(null, new JsonObject { ["entity_name"] = Str() })),
                    ["attribute_type"] = StrEnum(null, ["string", "memo", "integer", "bigint", "decimal", "money", "float", "boolean", "datetime", "lookup", "customer", "picklist", "multipicklist", "image", "file"]),
                    ["required_level"] = StrEnum(null, ["None", "Recommended", "ApplicationRequired"]),
                    ["max_length"] = Int(),
                    ["min_value"] = Num(),
                    ["max_value"] = Num(),
                    ["precision"] = Int(),
                    ["precision_source"] = IntEnum("0 attr, 1 org, 2 currency", [0, 1, 2]),
                    ["format"] = StrEnum(null, ["Text", "Email", "Url", "Phone", "TextArea", "TickerSymbol", "RichText", "Json", "PhoneticGuide", "VersionNumber", "None", "Duration", "TimeZone", "Language", "Locale", "DateOnly", "DateAndTime"]),
                    ["visualization"] = StrEnum(null, Tools.Schema.ColumnVisualization.Names),
                    ["behavior"] = StrEnum(null, ["UserLocal", "DateOnly", "TimeZoneIndependent"]),
                    ["default_value"] = TypedValue("default"),
                    ["true_label"] = Str(),
                    ["false_label"] = Str(),
                    ["is_secured"] = Bool(),
                    ["auto_number_format"] = Str(),
                    ["auto_number_seed"] = Int(),
                    ["formula_expression"] = Str("Power Fx"),
                    ["calculated_definition"] = ObjectWith("read section: column_formula", new JsonObject { ["value"] = ObjectWith(null, new JsonObject { ["field"] = Str() }) }),
                    ["rollup_definition"] = ObjectWith("read section: column_formula", new JsonObject
                    {
                        ["related_entity"] = Str(),
                        ["relationship"] = Str(),
                        ["aggregate"] = ObjectWith(null, new JsonObject { ["function"] = Str(), ["field"] = Str() })
                    }),
                    ["options"] = ChoiceOptions(),
                    ["add_options"] = ChoiceOptions(),
                    ["update_options"] = ChoiceOptions(),
                    ["delete_options"] = ArrayOf(null, Int(), acceptString: true),
                    ["option_colors"] = Str("choice only: label/value:#RRGGBB;... (column: item color)"),
                    ["global_optionset_name"] = Str(),
                    ["lookup_target"] = Str(),
                    ["lookup_display_name"] = Str(),
                    ["referenced_entity"] = Str(),
                    ["referencing_entity"] = Str(),
                    ["entity1"] = Str(),
                    ["entity2"] = Str(),
                    ["intersect_entity_name"] = Str(),
                    ["cascade_preset"] = StrEnum(null, ["Parental", "Referential", "ReferentialRestrictDelete"]),
                    ["cascade_rollup_view"] = StrEnum(null, ["NoCascade", "Cascade"]),
                    ["key_attributes"] = StrArray(),
                    ["backup_path"] = Str(),
                    ["items"] = ArrayOf(null, ObjectWith(null, new JsonObject { ["name"] = Str(), ["attribute_type"] = Str(), ["display_name"] = Str() })),
                    ["continue_on_error"] = Bool(null, true),
                    ["publish"] = Bool("false defers publish on tables/choices", true),
                }),

            ["manage_ui"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["form", "dialog", "dashboard", "theme", "view", "table_grid", "chart", "app", "sitemap", "offline_profile"],
                    ["action"] =
                    [
                        "list", "detail", "navigation_list", "get_roles", "set_roles", "set_order", "set_state",
                        "copy", "delete", "create", "update", "rename", "undo", "set_default", "create_classic", "get_modern", "reset_modern", "apply_modern",
                        "clone", "publish", "share", "unshare", "list_shares", "share_batch", "bind_control", "update_control",
                        "unbind_control", "update_navigation", "add_components", "remove_components",
                        "get_settings", "set_setting", "set_settings", "reset_setting", "validate", "add_entity", "remove_entity",
                        "update_profile", "update_item_filter", "assign", "unassign", "add_association", "remove_association"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["form_type"] = IntEnum("2 Main, 6 QV, 7 QC, 8 Dialog, 11 Card, 12 MainInt", [2, 4, 5, 6, 7, 8, 11, 12]),
                    ["include_formxml"] = Bool("form/dashboard default true, dialog false"),
                    ["formxml"] = Str(),
                    ["operations"] = Operations("read section: operation_contract (form) or create_app (app)"),
                    ["role_ids"] = StrArray(),
                    ["is_fallback"] = Bool(),
                    ["form_ids"] = StrArray(),
                    ["state"] = StrEnum(null, ["active", "inactive"]),
                    ["new_name"] = Str(),
                    ["description"] = Str(),
                    ["is_personal_view"] = Bool(null, false),
                    ["query_type"] = StringOrInt("0 Public, 1 AdvFind, 2 Assoc, 4 QuickFind, 64 Lookup"),
                    ["fetchxml"] = Str(),
                    ["layoutxml"] = Str(),
                    ["cell_updates_json"] = CellUpdates(),
                    ["include_view_definition"] = Bool("false omits XML/layout", true),
                    ["user_id"] = Str(),
                    ["team_id"] = Str(),
                    ["access_rights"] = StrEnumArray(null, ["Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share"]),
                    ["view_type"] = StrEnum(null, ["public", "associated", "quick_find", "lookup", "advanced_find"]),
                    ["custom_control_name"] = Str(),
                    ["form_factors"] = ArrayOf("0 Phone, 1 Tablet, 2 Web", new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray(0, 1, 2) }),
                    ["enable_editing"] = Bool(),
                    ["enable_filtering"] = Bool(),
                    ["chart_type"] = StrEnum(null, ["Column", "Bar", "Line", "Pie", "Doughnut", "Funnel", "Area", "Bubble", "Radar", "StackedColumn", "StackedColumn100", "StackedBar", "StackedBar100", "StackedArea", "StackedArea100"]),
                    ["group_by_column"] = Str(),
                    ["secondary_group_by_column"] = Str(),
                    ["date_grouping"] = StrEnum(null, ["day", "week", "month", "quarter", "year"]),
                    ["aggregate_column"] = Str(),
                    ["aggregate_type"] = StrEnum(null, ["count", "countcolumn", "sum", "avg", "min", "max"]),
                    ["measures"] = Str("col:agg[:label];..."),
                    ["filter"] = Str(),
                    ["confirmed"] = Bool(null, false),
                    ["scope"] = StrEnum(null, ["system", "personal"], "system"),
                    ["kind"] = StrEnum("powerbi: system read-only", ["standard", "interactive_multi", "interactive_single", "powerbi", "all"], "standard"),
                    ["layout"] = StrEnum(null, ["2_column_regular", "3_column_regular", "3_column_overview", "4_column_overview", "focal_left"]),
                    ["tiles"] = ArrayOf("read section: dashboards", ObjectWith(null, new JsonObject { ["kind"] = Str(), ["column"] = Int("1-based", minimum: 1), ["enable_chart_picker"] = Bool() })),
                    ["app"] = Str(),
                    ["display_name"] = Str(),
                    ["unique_name"] = Str(),
                    ["view_ids"] = StrArray(),
                    ["dashboard_ids"] = StrArray(),
                    ["page_ids"] = StrArray(),
                    ["sitemap_xml"] = Str(),
                    ["setting_name"] = Str(),
                    ["value"] = SettingValue("setting"),
                    ["settings"] = ObjectWith(null, new JsonObject { ["AsyncOnSave"] = Bool() }),
                    ["spec"] = ObjectWith("dialog v1 spec (read section: spec, controls)", new JsonObject { ["version"] = IntEnum("v1", [1]), ["unique_name"] = Str() }),
                    ["expected_version"] = Str(),
                    ["backup_path"] = Str(),
                    ["publish"] = Bool("false skips publish (theme: apply_modern/reset_modern)", true),
                }),

            ["manage_commanding"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["ribbon", "command"],
                    ["action"] =
                    [
                        "list", "buttons", "detail", "update", "undo", "rebuild_cache", "create", "delete", "revert", "hide", "show",
                        "add_flyout", "update_flyout", "add_flyout_item", "remove_flyout_item",
                        "add_split_button", "update_split_button",
                        "set_visibility", "list_rules", "associate_rule", "create_rule", "update_rule", "delete_rule",
                        "create_group", "update_group", "reorder_group", "delete_group"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["operations"] = ArrayOf(
                        "read section: operation_contract",
                        ObjectWith(null, new JsonObject
                        {
                            ["action"] = StrEnum(null, [
                                "add_button", "update_button", "hide_button", "show_button", "uncustomise_button",
                                "add_oob_enable_rule", "remove_oob_enable_rule",
                                "add_split_button", "update_split_button", "add_flyout_static", "update_flyout_static",
                                "add_flyout_dynamic", "update_flyout_dynamic", "hide_flyout_item", "show_flyout_item",
                                "add_tab", "update_tab", "remove_tab",
                                "add_group", "update_group", "remove_group",
                                "set_scaling", "set_tab_display_rule", "add_tab_display_rule", "remove_tab_display_rule"
                            ])
                        }),
                        acceptString: true),
                    ["ribbonxml"] = Str(),
                    ["surface"] = StrEnum(null, ["all", "form", "main_grid", "sub_grid"], "all"),
                    ["custom_only"] = Bool(null, false),
                    ["detail_level"] = StrEnum(null, ["compact", "full"]),
                    ["publish"] = Bool("false defers publish; rebuild_cache requires true", true),
                    ["continue_on_error"] = Bool(null, true),
                    ["backup_path"] = Str(),
                    ["expected_version"] = Str(),
                    ["location"] = StrEnum(null, ["form", "main_grid", "sub_grid", "associated_grid", "quick_form", "global_header", "dashboard"]),
                    ["scope"] = StrEnum(null, ["app", "table", "global"]),
                    ["app_id"] = Str(),
                    ["app_name"] = Str(),
                    ["label"] = Str(),
                    ["uniquename"] = Str(),
                    ["onclick_type"] = StrEnum(null, ["none", "javascript", "formula"]),
                    ["javascript_webresource"] = Str(),
                    ["javascript_function"] = Str(),
                    ["javascript_parameters"] = ArrayOf(null, TypedValue("Param"), acceptString: true),
                    ["font_icon"] = Str(),
                    ["icon_webresource"] = Str(),
                    ["tooltip_title"] = Str(),
                    ["tooltip_description"] = Str(),
                    ["sequence"] = Int(),
                    ["hidden"] = Bool(),
                    ["origin"] = StrEnum(null, ["default", "migrated", "enhanced_migrated", "all"]),
                    ["action_type"] = StrEnum(null, ["none", "formula", "javascript"]),
                    ["name_filter"] = Str(),
                    ["include_rules"] = Bool(null, false),
                    ["include_children"] = Bool(null, false),
                    ["max_records"] = Int(null, 50),
                    ["items"] = ArrayOf(null,
                        ObjectWith(null, new JsonObject
                        {
                            ["id"] = Str(),
                            ["entity_name"] = Str(),
                            ["label"] = Str(),
                            ["name"] = Str(),
                            ["uniquename"] = Str(),
                            ["onclick_type"] = StrEnum(null, ["none", "javascript", "formula"]),
                            ["javascript_webresource"] = Str(),
                            ["javascript_function"] = Str(),
                            ["sequence"] = StringOrInt("Sequence")
                        }), acceptString: true),
                    ["flyout_command_id"] = Str(),
                    ["formula_component_library_id"] = Str(),
                    ["formula_component_name"] = Str(),
                    ["formula_function_name"] = Str(),
                    ["powerfx_formula"] = Str(),
                    ["visibility_type"] = StrEnum(null, ["none", "formula", "classic"]),
                    ["visibility_component_library_id"] = Str(),
                    ["visibility_component_name"] = Str(),
                    ["visibility_function_name"] = Str(),
                    ["visibility_formula"] = Str(),
                    ["rule_id"] = Str(),
                    ["rule_name"] = Str(),
                    ["rule_type"] = StrEnum(null, ["enable", "display"]),
                    ["rule_definition"] = Str("JSON ({...})"),
                    ["parent_appaction_id"] = Str(),
                    ["button_sequence_priority"] = Int(),
                }),

            ["manage_logic"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["custom_api", "classic_action", "function", "flow", "workflow", "business_rule", "bpf", "duplicate_rule"],
                    ["action"] = ["list", "detail", "create", "update", "delete", "undo", "validate", "invoke", "list_automated", "capabilities", "activate", "deactivate", "execute_workflow", "publish", "unpublish", "validate_definition", "create_definition", "update_definition", "assign_roles", "revoke_roles", "run", "resubmit", "cancel"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["unique_name"] = Str(),
                    ["uniquename"] = Str(),
                    ["display_name"] = Str(),
                    ["description"] = Str(),
                    ["binding_type"] = StrEnum(null, ["Global", "Entity", "EntityCollection"]),
                    ["is_function"] = Bool(),
                    ["is_private"] = Bool(),
                    ["allowed_custom_processing_step_type"] = StrEnum(null, ["None", "AsyncOnly", "SyncAndAsync"]),
                    ["workflow_sdk_step_enabled"] = Bool(),
                    ["execute_privilege_name"] = Str(),
                    ["request_parameters"] = CustomApiItems(),
                    ["response_properties"] = CustomApiItems(includeIsOptional: false),
                    ["include_microsoft"] = Bool("managed incl. 3rd-party", false),
                    ["include_managed"] = Bool(null, false),
                    ["status"] = StrEnum(null, ["active", "inactive", "draft", "suspended", "published", "unpublished", "all"], "active"),
                    ["definition_json"] = ObjectWith("read section: function", new JsonObject { ["displayName"] = Str(), ["formula"] = Str() }),
                    ["definition"] = ObjectWith("read section: business_rule_authoring / workflow_authoring", new JsonObject { ["name"] = Str(), ["scope"] = StrEnum(null, ["entity", "all_forms", "form"], "entity") }, acceptString: true),
                    ["activate"] = Bool(),
                    ["expected_version"] = Str(),
                    ["xaml"] = Str(),
                    ["mode"] = StrEnum(null, ["background", "realtime"]),
                    ["scope"] = StrEnum(null, ["user", "business_unit", "parent_child_business_units", "organization"]),
                    ["ondemand"] = Bool(),
                    ["triggeroncreate"] = Bool(),
                    ["triggerondelete"] = Bool(),
                    ["triggeronupdateattributelist"] = Str(),
                    ["clientdata"] = Str(),
                    ["run_id"] = Str(),
                    ["inputs_json"] = ObjectWith(null, RowProperties()),
                    ["arguments_json"] = ObjectWith(null, new JsonObject { ["inputName"] = TypedValue("Value") }),
                    ["record_id"] = Str(),
                    ["backing_entity"] = Str(),
                    ["role_ids"] = StrArray(),
                    ["matching_entity_name"] = Str(),
                    ["matching_attribute"] = Str(),
                    ["ignore_blank_values"] = Bool(),
                    ["exclude_inactive_records"] = Bool(),
                    ["conditions"] = ArrayOf(null, ObjectWith(null, new JsonObject { ["base_attribute"] = Str(), ["operator"] = Str() })),
                    ["max_records"] = Int(),
                    ["backup_path"] = Str(),
                }),

            ["manage_assets"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["webresource", "report", "document_template"],
                    ["action"] = ["list", "detail", "create", "update", "delete", "undo", "download", "inspect", "generate", "validate", "list_datasets", "validate_dataset", "add_dataset", "update_dataset", "delete_dataset", "activate", "deactivate", "share", "unshare"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["display_name"] = Str("webresource"),
                    ["description"] = Str(),
                    ["file_path"] = Str("Local source or template file path"),
                    ["type"] = StrEnum("webresource", ["html", "css", "js", "xml", "png", "jpg", "gif", "xap", "xsl", "ico", "svg", "resx"]),
                    ["type_filter"] = StrEnum("webresource list", ["html", "css", "js", "xml", "png", "jpg", "gif", "xap", "xsl", "ico", "svg", "resx"]),
                    ["max_records"] = Int("Max records (default 50; document_template 1-200)", 50),
                    ["include_content"] = Bool("webresource detail", false),
                    ["include_managed"] = Bool("webresource list", false),
                    ["dependencies"] = StrArray("webresource create/update: dependent web resource unique names (omit/null keeps existing on update; [] clears)"),
                    ["language"] = Str("report"),
                    ["name_filter"] = Str("report"),
                    ["dataset_name"] = Str("report: RDL dataset"),
                    ["fetchxml"] = Str("report dataset"),
                    ["entity_name"] = Str("report dataset or document_template table logical name"),
                    ["output_folder"] = Str("report: local"),
                    ["prefilter"] = Bool("report", true),
                    ["force"] = Bool("report delete_dataset: delete even if referenced", false),
                    ["visibility"] = StrArray("report update: reports_area|form|list or 1|2|3"),
                    ["related_entities"] = StrArray("report update: table logical names"),
                    ["parent_report"] = Str("report update: parent report GUID, name, or filename ('' or 'none' to clear)"),
                    ["categories"] = ArrayOf("report update: category codes 1-4 or standard names (omit/null keeps existing; [] clears)", new JsonObject { ["type"] = new JsonArray("integer", "string") }),
                    ["category_codes"] = ArrayOf("report update: alias for categories (1-4)", new JsonObject { ["type"] = new JsonArray("integer", "string") }),
                    ["user_id"] = Str("document_template share/unshare (personal): systemuser GUID"),
                    ["team_id"] = Str("document_template share/unshare (personal): team GUID"),
                    ["access_rights"] = StrEnumArray("document_template share (personal): default ['Read']", ["Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share"]),
                    ["replace"] = Bool("document_template share (personal): true replaces direct rights instead of merging", false),
                    ["backup_path"] = Str("undo: v2 .meta.json (document_template requires .meta.json only; webresource/report also accept companion)"),
                    ["publish"] = Bool("webresource create/update/undo only. false defers publishing until manage_admin publish with webresources.", true),
                    ["scope"] = StrEnum("document_template: required scope", ["organization", "personal"]),
                    ["document_type"] = StrEnum("document_template: Word (.docx) or Excel (.xlsx)", ["word", "excel"]),
                    ["language_code"] = Int("document_template: provisioned LCID integer (e.g. 1033)", minimum: 1),
                    ["mode"] = StrEnum("document_template generate: blank seed or compose layout", ["blank", "compose"]),
                    ["input_sha256"] = Str("document_template generate(compose): SHA-256 from inspect"),
                    ["seed_path"] = Str("document_template generate: native seed file path"),
                    ["source_path"] = Str("document_template validate/create/update: explicit .source.json manifest path"),
                    ["source_host"] = Str("document_template: bare Dataverse host for UI-downloaded template"),
                    ["view_id"] = Str("document_template excel generate: savedquery/userquery GUID"),
                    ["is_personal_view"] = Bool("document_template excel generate: true for userquery, false for savedquery", false),
                    ["columns"] = StrArray("document_template generate: ordered column logical names"),
                    ["relationships"] = StrArray("document_template word generate: 1:N or N:1 relationship schema names"),
                    ["mappings"] = ArrayOf("document_template compose mappings ({anchor,field,relationship?,repeat_group?})", ObjectWith(null, new JsonObject
                    {
                        ["anchor"] = Str("Anchor ID from inspect"),
                        ["field"] = Str("Column logical name"),
                        ["relationship"] = Str("Optional Word relationship schema name"),
                        ["repeat_group"] = Str("Optional Word 1:N repeating row group ID from inspect")
                    })),
                }),

            ["manage_data"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["record", "connection", "import", "bulk", "file", "deleted", "duplicates", "demo"],
                    ["action"] =
                    [
                        "create", "read", "read_by_key", "update", "delete", "associate", "disassociate", "add_to_solution",
                        "remove_from_solution", "list_solutions", "add_solution_component", "share", "set_share", "unshare",
                        "set_state", "assign", "merge", "qualify_lead", "win_opportunity", "close_incident", "send_email",
                        "calculate_rollup", "add_to_queue", "pick_from_queue", "pick", "release_to_queue", "release",
                        "route_to_queue", "route", "add_to_access_team", "remove_from_access_team", "remove_from_queue",
                        "list_maps", "detail_map", "create_map", "update_map", "delete_map", "replace_mappings",
                        "validate", "submit", "list_dataflows", "detail_dataflow",
                        "upsert", "update_only", "delete_job",
                        "async_delete", "delete_job_status", "count", "schedule_delete", "list_schedules", "cancel_schedule",
                        "transaction", "info", "upload", "download", "list", "detail",
                        "undo", "status", "turn", "set_retention", "empty", "retrieve", "bulk_detect", "results", "generate"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["fields_json"] = ObjectWith(null, RowProperties(), acceptString: true),
                    ["columns"] = Str("CSV logical names"),
                    ["keys"] = ObjectWith(null, RowProperties()),
                    ["owner_id"] = Str(),
                    ["owner_type"] = StrEnum(null, ["systemuser", "team"]),
                    ["target_id"] = Str(),
                    ["subordinate_id"] = Str(),
                    ["field_name"] = Str(),
                    ["email_id"] = Str(),
                    ["destination_queue_id"] = Str(),
                    ["queue_item_id"] = Str(),
                    ["worker_id"] = Str(),
                    ["team_template_id"] = Str(),
                    ["related_entity_name"] = Str(),
                    ["related_record_id"] = Str(),
                    ["relationship_name"] = Str(),
                    ["user_id"] = Str(),
                    ["team_id"] = Str(),
                    ["access_rights"] = StrEnumArray(null, ["Read", "Write", "Append", "AppendTo", "Delete", "Assign", "Share", "None"]),
                    ["replace"] = Bool(null, false),
                    ["state"] = StringOrInt("label/code"),
                    ["status"] = StringOrInt("reason label/code"),
                    ["bypass_custom_logic"] = Bool("SysAdmin only", false),
                    ["partition_id"] = Str("Elastic partitionId"),
                    ["records_json"] = ArrayOf(null, ObjectWith(null, RowProperties())),
                    ["records_file_path"] = Str("local .json/.csv"),
                    ["records"] = ArrayOf(null, ObjectWith(null, RowProperties()), acceptString: true),
                    ["key_fields"] = StrArray(),
                    ["record_ids"] = StrArray(),
                    ["fetchxml"] = Str(),
                    ["job_name"] = Str(),
                    ["preview"] = Bool(null, true),
                    ["dry_run"] = Bool(null, false),
                    ["continue_on_error"] = Bool(null, true),
                    ["batch_size"] = Int(null, 25),
                    ["max_parallelism"] = Int("delete 1-4, upsert 0 or 1-52"),
                    ["column_name"] = Str(),
                    ["file_path"] = Str("local path or http(s)://"),
                    ["content_base64"] = Str("< 1 MB, requires file_name"),
                    ["file_name"] = Str(),
                    ["full_size"] = Bool(null, false),
                    ["backup_path"] = Str("file undo .meta.json/binary"),
                    ["turn"] = StrEnum(null, ["on", "off"]),
                    ["retention_days"] = Int("1-30", 30),
                    ["max_records"] = Int(null, 100),
                    ["from_date"] = Str("ISO 8601"),
                    ["to_date"] = Str("ISO 8601"),
                    ["count"] = Int(null, 10),
                    ["fields"] = Str("demo CSV"),
                }),

            ["manage_admin"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["role", "user", "business_unit", "retention_policy", "field_security", "masking_rule", "env_var", "env_setting", "currency", "service_endpoint", "sharepoint_site", "document_location", "user_setting", "publisher", "solution", "connection_ref", "connection_role", "audit", "diagnostics", "team", "queue", "hierarchy", "search_index", "publish"],
                    ["action"] =
                    [
                        "list", "detail", "create", "update", "set_permissions", "assign", "unassign", "user",
                        "effective_privileges", "compare", "list_bu_roles", "get_misc_privileges", "set_misc_privileges",
                        "provision_app_user", "enable", "disable", "move", "reassign", "set_parent", "suspend", "resume",
                        "delete", "copy", "undo", "clear", "set", "reset_override", "set_rate", "check_steps", "register", "unregister",
                        "list_definitions", "list_timezones",
                        "list_currencies", "list_languages", "list_locales", "export",
                        "bulk_set", "bulk_copy", "list_presets", "apply_preset", "save_preset", "delete_preset", "reset_regional", "preview",
                        .. Tools.Admin.UserSettingsRequest.Actions,
                        "import", "clone_patch", "clone_solution", "preflight_upgrade", "apply_upgrade", "stage_and_upgrade", "uninstall",
                        "import_log", "validate_settings", "export_translation", "validate_translation", "import_translation", "update_labels",
                        "add_component", "remove_component", "remove_active_layer",
                        "rea_preflight", "rea_layer_delta", "rea_canvas_app", "rea_pcf", "rea_plugin", "rea_webresource", "rea_report", "rea_ui", "rea_scan_guids", "rea_connector", "rea_replay_config",
                        "bind", "unbind", "assign_column", "unassign_column", "list_bindings", "test", "status",
                        "remove_permissions", "effective_permissions", "export_batch", "validate_batch",
                        "set_org", "set_table", "set_column", "set_retention", "list_partitions", "delete_record_history", "purge_logs",
                        "cleanup", "cancel_job", "pause_job", "resume_job", "retry_job", "list_schedules", "create_schedule", "cancel_schedule",
                        "list_members", "add_members", "remove_members", "add_member", "remove_member", "associate_roles", "disassociate_roles",
                        "list_positions", "detail_position", "create_position", "update_position", "delete_position", "assign_position", "inspect_model", "configure_model",
                        "search_status", "reindex", "set_find_columns", "publish"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["display_name"] = Str(),
                    ["unique_name"] = Str(),
                    ["name"] = Str(),
                    ["description"] = Str(),
                    ["role_id"] = Str(),
                    ["role_name"] = Str(),
                    ["privileges"] = ArrayOf(null,
                        ObjectWith(null, new JsonObject
                        {
                            ["entity"] = Str(),
                            ["right"] = StrEnum(null, ["Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share", "*"]),
                            ["depth"] = StrEnum(null, ["User", "BusinessUnit", "Parent:ChildBU", "Organization", "None"])
                        }), acceptString: true),
                    ["privilege_names"] = StrArray(),
                    ["permissions"] = ArrayOf(null,
                        ObjectWith(null, new JsonObject
                        {
                            ["entity_name"] = Str(),
                            ["attribute_name"] = Str(),
                            ["can_read"] = Bool(),
                            ["can_create"] = Bool(),
                            ["can_update"] = Bool()
                        })),
                    ["regular_expression"] = Str(),
                    ["masked_character"] = Str(),
                    ["application_id"] = Str(),
                    ["user_id"] = Str(),
                    ["team_id"] = Str(),
                    ["user_ids"] = StrArray(),
                    ["team_ids"] = StrArray(),
                    ["business_unit_id"] = Str(),
                    ["type"] = StrEnum(null, ["string", "number", "boolean", "json", "datasource", "secret", "archival"]),
                    ["value"] = TypedValue("value"),
                    ["default_value"] = TypedValue("default"),
                    ["setting"] = Str(),
                    ["settings"] = UserSettingFields(),
                    ["source_user"] = Str(),
                    ["component_id"] = Str(),
                    ["component_type"] = Int(),
                    ["do_not_include_subcomponents"] = Bool("true for component_type 1, else false"),
                    ["publisher"] = Str(),
                    ["prefix"] = Str(),
                    ["version"] = Str(),
                    ["managed"] = Bool(null, false),
                    ["include_managed"] = Bool(null, false),
                    ["overwrite_unmanaged_customizations"] = Bool(),
                    ["file_path"] = Str(),
                    ["output_path"] = Str(),
                    ["connection_id"] = Str(),
                    ["connector_id"] = Str(),
                    ["enabled"] = Bool(),
                    ["columns"] = StrArray(),
                    ["add_columns"] = StrArray(),
                    ["remove_columns"] = StrArray(),
                    ["webresources"] = Str("publish CSV"),
                    ["appmodules"] = Str("publish CSV"),
                    ["mode"] = StrEnum(null, ["bulk_delete", "partitions", "extract", "deploy", "reverse"], "bulk_delete"),
                    ["preview"] = Bool(null, true),
                    ["max_records"] = Int(),
                    ["backup_path"] = Str(),
                    ["publish"] = Bool("false defers publish; specify targets to avoid PublishAll", true),
                })
        };

        internal static void Enrich(Tool? protocolTool)
        {
            if (protocolTool == null || string.IsNullOrWhiteSpace(protocolTool.Name))
                return;

            if (!Specs.TryGetValue(protocolTool.Name, out var spec))
                return;

            if (protocolTool.InputSchema.ValueKind != JsonValueKind.Object)
                return;

            if (JsonNode.Parse(protocolTool.InputSchema.GetRawText()) is not JsonObject root)
                return;

            var properties = root["properties"] as JsonObject;
            if (properties == null)
                return;

            // 1. Add required fields and normalize their type to non-null.
            if (spec.Required.Length > 0)
            {
                var reqArray = new JsonArray();
                foreach (var reqName in spec.Required)
                {
                    if (!properties.ContainsKey(reqName)) continue;
                    reqArray.Add(reqName);
                    if (properties[reqName] is JsonObject propObj)
                    {
                        NormalizeNonNullType(propObj);
                        propObj.Remove("default");
                    }
                }
                if (reqArray.Count > 0)
                    root["required"] = reqArray;
            }

            // 1b. Parameters bound to JsonNode are generated without a type; the tool accepts strings only.
            if (spec.StringParams != null)
            {
                foreach (var paramName in spec.StringParams)
                {
                    if (properties[paramName] is JsonObject stringProp)
                        stringProp["type"] = "string";
                }
            }

            // 2. Add enum constraints for fixed-value string parameters.
            foreach (var (paramName, enumValues) in spec.Enums)
            {
                if (properties[paramName] is not JsonObject propObj) continue;
                propObj["type"] = "string";
                if (propObj["default"] == null)
                    propObj.Remove("default");
                var enumArray = new JsonArray();
                foreach (var val in enumValues)
                    enumArray.Add(val);
                propObj["enum"] = enumArray;
            }

            // Keep additionalProperties open for existing key aliases. Routers validate keys per action.
            if (spec.ObjectParamName != null && spec.ObjectProperties != null
                && properties[spec.ObjectParamName] is JsonObject objParam)
            {
                objParam["type"] = "object";
                objParam.Remove("default");
                objParam["additionalProperties"] = true;
                objParam["properties"] = spec.ObjectProperties.DeepClone();
            }

            if (protocolTool.Name == "inspect_metadata")
            {
                // The resource selector is a sibling of options. Omission defaults to tables.
                root["if"] = new JsonObject
                {
                    ["required"] = new JsonArray("resource"),
                    ["properties"] = new JsonObject { ["resource"] = new JsonObject { ["const"] = "solution_components" } }
                };
                root["else"] = new JsonObject
                {
                    ["properties"] = new JsonObject
                    {
                        ["options"] = new JsonObject
                        {
                            ["properties"] = new JsonObject { ["component_type"] = new JsonObject { ["type"] = "integer" } }
                        }
                    }
                };
            }

            if (protocolTool.Name == "execute_webapi")
            {
                // Advertise one public type so function schema converters retain the row object.
                // InvokeAsync still binds JsonNode for existing callers that send arrays or serialized JSON.
                var rowProperties = RowProperties();
                rowProperties["@odata.type"] = Str();
                rowProperties["Target"] = ObjectWith(
                    "Virtual table event payload",
                    new JsonObject
                    {
                        ["@odata.type"] = Str("Microsoft.Dynamics.CRM.<virtual_table>"),
                        ["odata_type"] = Str("Alias for @odata.type")
                    });
                properties["body"] = ObjectWith(Tools.ExecuteWebApiTool.BodyDescription, rowProperties);
                properties["headers"] = ObjectWith("Extra HTTP headers (object or JSON string)", new JsonObject
                {
                    ["Prefer"] = Str(),
                    ["If-Match"] = Str(),
                    ["If-None-Match"] = Str()
                }, acceptString: true);
            }

            protocolTool.InputSchema = JsonSerializer.SerializeToElement(root);
        }

        private static void NormalizeNonNullType(JsonObject propObj)
        {
            if (propObj["type"] is JsonArray typeArr)
            {
                var nonNull = new List<string>();
                foreach (var item in typeArr)
                {
                    var s = item?.GetValue<string>();
                    if (!string.IsNullOrEmpty(s) && !string.Equals(s, "null", StringComparison.Ordinal))
                        nonNull.Add(s);
                }
                if (nonNull.Count == 1)
                    propObj["type"] = nonNull[0];
                else if (nonNull.Count > 1)
                {
                    var next = new JsonArray();
                    foreach (var s in nonNull) next.Add(s);
                    propObj["type"] = next;
                }
            }
        }
    }
}
