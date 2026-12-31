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

        private static JsonObject UserSettingFields(bool overrides)
        {
            var desc = overrides
                ? "apply_preset overrides (no Send As)"
                : "user_setting map (not with setting/value; see detail)";
            var schema = ObjectWith(desc, new JsonObject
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

        private static JsonObject DialogControls() => ArrayOf(null, ObjectWith("Dialog control ({kind,id,label,...}); see docs://instructions_for_dialogxml controls", new()
        {
            ["kind"] = Str(), ["id"] = Str(), ["label"] = Str(), ["required"] = Bool(), ["disabled"] = Bool(), ["visible"] = Bool()
        }));

        private static JsonObject DialogSectionControls() => ArrayOf(null, ObjectWith(null, new()
        {
            ["kind"]=Str(),["id"]=Str(),["label"]=Str(),["required"]=Bool(),["disabled"]=Bool(),
            ["visible"]=Bool(),["title"]=Bool(),["max_length"]=Int(),["rows"]=Int(),["min"]=Prop("number",null),["max"]=Prop("number",null),
            ["precision"]=Int(),["format"]=Str(),["default_value"]=new JsonObject{["type"]=new JsonArray("integer","boolean")},
            ["targets"]=ArrayOf(null,ObjectWith(null,new(){["entity"]=Str(),["default_view"]=Str(),["available_views"]=StrArray()})),
            ["disable_view_picker"]=Bool(),["disable_quick_find"]=Bool(),["disable_mru"]=Bool(),["auto_resolve"]=Bool(),
            ["use_main_form_dialog_for_create"]=Bool(),["use_main_form_dialog_for_edit"]=Bool(),
            ["pcf"]=ObjectWith(null,new()
            {
                ["name"]=Str(),["factors"]=ArrayOf(null,Int()),["config_resource"]=Str(),
                ["bindings"]=ArrayOf(null,ObjectWith(null,new(){["property"]=Str(),["target"]=Str(),["static"]=Bool(),["type"]=Str()}))
            }),
            ["view"]=ObjectWith(null,new(){["entity"]=Str(),["default_view"]=Str(),["available_views"]=StrArray()}),
            ["visualization"]=Str(),["resource"]=Str(),
            ["records_per_page"]=Int(),["enable_quick_find"]=Bool(),["enable_view_picker"]=Bool(),["enable_jump_bar"]=Bool(),
            ["enable_chart_picker"]=Bool(),["relationship_name"]=Str(),["auto_expand"]=Str(),
            ["pass_parameters"]=Bool(),["security"]=Bool(),["border"]=Bool(),["scrolling"]=Str(),
            ["source"]=ObjectWith(null,new(){["mode"]=Str(),["name"]=Str(),["entity"]=Str(),["column"]=Str(),["initializer"]=Str(),
                ["options"]=ArrayOf(null,ObjectWith(null,new(){["value"]=Int(),["label"]=Str()}))})
        }));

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
            ArrayOf("view: patch LayoutXML cells", ObjectWith(null, new JsonObject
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

        private static JsonObject ChoiceOptions(string desc) =>
            ArrayOf(desc, ObjectWith(null, new JsonObject
            {
                ["label"] = Str(),
                ["value"] = Int(),
                ["state"] = Int(),
                ["color"] = Str(),
                ["allowed_transitions"] = ArrayOf(null, new JsonObject { ["type"] = new JsonArray("integer", "string") })
            }), acceptString: true);

        private static JsonObject CustomApiItems(string desc, bool includeIsOptional = true)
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

        private static JsonObject FunctionParameters(string desc) =>
            ArrayOf(desc, ObjectWith(null, new JsonObject
            {
                ["name"] = Str(),
                ["type"] = StrEnum(null, ["boolean", "datetime", "decimal", "float", "integer", "string"]),
                ["description"] = Str()
            }));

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
                    ["display_name"] = Str("table/column/key/choice"),
                    ["display_collection_name"] = Str("table plural"),
                    ["description"] = Str(),
                    ["primary_attribute_name"] = Str("table: logical name"),
                    ["primary_attribute_display_name"] = Str(),
                    ["primary_attribute_max_length"] = Int(),
                    ["primary_attribute_schema_name"] = Str(),
                    ["ownership_type"] = StrEnum("Virtual requires Organization", ["User", "Organization"], "User"),
                    ["table_type"] = StrEnum("table", ["Standard", "Elastic", "Activity", "Virtual"], "Standard"),
                    ["data_provider_id"] = Str("Virtual: EntityDataProvider GUID"),
                    ["data_source_id"] = Str("Virtual: EntityDataSource GUID"),
                    ["external_name"] = Str("Virtual table/column source name"),
                    ["external_collection_name"] = Str("Virtual entity set"),
                    ["primary_id_external_name"] = Str("Virtual create: external primary ID"),
                    ["primary_attribute_external_name"] = Str("Virtual create: external primary name"),
                    ["schema_name"] = Str("Table/column/key. Key create: exact prefixed snake_case to skip derivation"),
                    ["icon_vector_name"] = Str("table. SVG web resource name."),
                    ["icon_small_name"] = Str("table. Legacy 16x16 raster web resource name (not GUID/binary)."),
                    ["icon_medium_name"] = Str("table. Legacy 32x32 raster web resource name (not GUID/binary)."),
                    ["icon_large_name"] = Str("table. Legacy 64x64 raster web resource name (not GUID/binary)."),
                    ["activity_type_mask"] = IntEnum("table create only (custom Activity): 1 shown in activity menu (default), 0 hidden; rejected on update", [0, 1]),
                    ["entity_color"] = Str("table create/update: #RRGGBB hex color (case-insensitive, preserves leading zeros; omit to keep current)"),
                    ["is_quick_create_enabled"] = Bool(),
                    ["is_audit_enabled"] = Bool("create only; existing: manage_admin audit"),
                    ["is_duplicate_detection_enabled"] = Bool(),
                    ["is_access_teams_enabled"] = Bool(),
                    ["is_document_management_enabled"] = Bool(),
                    ["is_onenote_integration_enabled"] = Bool(),
                    ["is_mail_merge_enabled"] = Bool(),
                    ["is_custom_help_enabled"] = Bool(),
                    ["custom_help_url"] = Str(),
                    ["is_mobile_offline_enabled"] = Bool(),
                    ["is_available_offline"] = Bool(),
                    ["is_visible_in_mobile"] = Bool(),
                    ["is_visible_in_mobile_client"] = Bool(),
                    ["is_read_only_in_mobile_client"] = Bool(),
                    ["is_retention_enabled"] = Bool("enable after creation"),
                    ["is_archival_enabled"] = Bool("table update: archival flag distinct from is_retention_enabled"),
                    ["auto_route_to_owner_queue"] = Bool("table update: requires IsValidForQueue=true"),
                    ["is_ms_teams_integration_enabled"] = Bool("table update: Teams integration flag"),
                    ["is_enabled_for_external_channels"] = Bool("table update: external channels flag (independent of Teams)"),
                    ["managed_properties"] = ObjectWith("table update: allowlisted BooleanManagedProperty values (requires CanBeChanged=true)", new JsonObject
                    {
                        ["is_customizable"] = Bool(),
                        ["can_create_attributes"] = Bool(),
                        ["can_create_views"] = Bool(),
                        ["can_create_forms"] = Bool()
                    }),
                    ["is_interaction_centric_enabled"] = Bool("interactive dashboards"),
                    ["enforce_state_transitions"] = Bool("table/statuscode via temporary solution import"),
                    ["status_transitions"] = ArrayOf(
                        "table update: batch status transitions",
                        new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["entity_name"] = Str(),
                                ["enforce_state_transitions"] = Bool(),
                                ["update_options"] = ArrayOf(
                                    null,
                                    new JsonObject
                                    {
                                        ["type"] = "object",
                                        ["properties"] = new JsonObject
                                        {
                                            ["value"] = new JsonObject { ["type"] = new JsonArray("integer", "string") },
                                            ["label"] = Str(),
                                            ["allowed_transitions"] = ArrayOf(null, new JsonObject { ["type"] = new JsonArray("integer", "string") })
                                        }
                                    })
                            }
                        }),
                    ["attribute_type"] = StrEnum("column", ["string", "memo", "integer", "bigint", "decimal", "money", "float", "boolean", "datetime", "lookup", "customer", "picklist", "multipicklist", "image", "file"]),
                    ["required_level"] = StrEnum("column", ["None", "Recommended", "ApplicationRequired"]),
                    ["max_length"] = Int(),
                    ["min_value"] = Prop("number", null),
                    ["max_value"] = Prop("number", null),
                    ["precision"] = Int(),
                    ["format"] = StrEnum(null, ["Text", "Email", "Url", "Phone", "TextArea", "TickerSymbol", "RichText", "Json", "PhoneticGuide", "VersionNumber", "None", "Duration", "TimeZone", "Language", "Locale", "DateOnly", "DateAndTime"]),
                    ["visualization"] = StrEnum("LineChart: plain text CSV. HeatMap: number or single choice. RadialDial: number. StarRating: whole number. None clears. Omit to keep.", Tools.Schema.ColumnVisualization.Names),
                    ["ime_mode"] = StrEnum("column (string/memo/datetime/decimal/double/money only; omit = unchanged)", ["Auto", "Inactive", "Active", "Disabled"]),
                    ["behavior"] = StrEnum(null, ["UserLocal", "DateOnly", "TimeZoneIndependent"]),
                    ["precision_source"] = IntEnum("money: 0 attr, 1 org, 2 currency", [0, 1, 2]),
                    ["options"] = ChoiceOptions("column array or choice semicolon list"),
                    ["global_optionset_name"] = Str("choice unique name"),
                    ["lookup_target"] = Str("target logical name"),
                    ["lookup_relationship_name"] = Str("rel schema name"),
                    ["true_label"] = Str(),
                    ["false_label"] = Str(),
                    ["true_color"] = Str("boolean TrueOption hex color (#RRGGBB)"),
                    ["false_color"] = Str("boolean FalseOption hex color (#RRGGBB)"),
                    ["true_description"] = Str("boolean TrueOption description"),
                    ["false_description"] = Str("boolean FalseOption description"),
                    ["add_options"] = ChoiceOptions("same as options"),
                    ["update_options"] = ChoiceOptions("or Old:New;..."),
                    ["delete_options"] = ArrayOf("option codes", new JsonObject { ["type"] = "integer" }, acceptString: true),
                    ["is_valid_for_advanced_find"] = Bool(),
                    ["is_secured"] = Bool(),
                    ["is_sortable"] = Bool(),
                    ["is_global_filter_enabled"] = Bool(),
                    ["default_value"] = TypedValue("column default"),
                    ["can_store_full_image"] = Bool(),
                    ["is_primary_image"] = Bool(),
                    ["auto_number_format"] = Str(),
                    ["clear_auto_number"] = Bool(),
                    ["auto_number_seed"] = Int("next sequence"),
                    ["formula_expression"] = Str("Power Fx"),
                    ["calculated_definition"] = ObjectWith("Calculated Column JSON ({value}|{branches}); see column_formula", new JsonObject
                    {
                        ["value"] = ObjectWith(null, new JsonObject { ["field"] = Str(), ["literal"] = TypedValue("literal"), ["fn"] = Str(), ["op"] = Str() }),
                        ["branches"] = ArrayOf(null, ObjectWith(null, new JsonObject { ["logic"] = StrEnum(null, ["and", "or"]), ["is_else"] = Bool() }))
                    }),
                    ["rollup_definition"] = ObjectWith("Rollup Column JSON ({related_entity?,relationship?,aggregate,source_filter?,related_filter?,use_hierarchy?}); see column_formula", new JsonObject
                    {
                        ["use_hierarchy"] = Bool(null, false),
                        ["hierarchy_relationship"] = Str(),
                        ["related_entity"] = Str(),
                        ["relationship"] = Str(),
                        ["aggregate"] = ObjectWith(null, new JsonObject
                        {
                            ["function"] = StrEnum(null, ["count", "sum", "average", "minimum", "maximum"]),
                            ["field"] = Str()
                        })
                    }),
                    ["referenced_entity"] = Str("relationship"),
                    ["referencing_entity"] = Str("relationship"),
                    ["entity1"] = Str("create_nn"),
                    ["entity2"] = Str("create_nn"),
                    ["intersect_entity_name"] = Str("create_nn"),
                    ["team_template_id"] = Str("team_template GUID"),
                    ["access_rights"] = StrArray("team_template rights"),
                    ["default_access_rights_mask"] = Int("team_template access rights bitmask"),
                    ["attribute_name"] = Str("lookup logical name"),
                    ["cascade_preset"] = StrEnum("rel/lookup", ["Parental", "Referential", "ReferentialRestrictDelete"]),
                    ["cascade_assign"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_delete"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_merge"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_reparent"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_share"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_unshare"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_rollup_view"] = StrEnum("relationship: Activity Associated View rollup", ["NoCascade", "Cascade"]),
                    ["menu_behavior"] = StrEnum("relationship", ["UseCollectionName", "UseLabel", "DoNotDisplay"]),
                    ["menu_group"] = StrEnum("relationship", ["Details", "Sales", "Service", "Marketing"]),
                    ["menu_order"] = Int("relationship", 10000),
                    ["menu_label"] = Str("relationship: required when menu_behavior='UseLabel'"),
                    ["menu_label_lcid"] = Int("relationship: menu_label LCID", 1033),
                    ["entity1_menu"] = ObjectWith("relationship N:N: Entity1AssociatedMenuConfiguration", new JsonObject
                    {
                        ["behavior"] = StrEnum(null, ["UseCollectionName", "UseLabel", "DoNotDisplay"]),
                        ["group"] = StrEnum(null, ["Details", "Sales", "Service", "Marketing"]),
                        ["order"] = Int(),
                        ["label"] = Str(),
                        ["lcid"] = Int()
                    }, acceptString: true),
                    ["entity2_menu"] = ObjectWith("relationship N:N: Entity2AssociatedMenuConfiguration", new JsonObject
                    {
                        ["behavior"] = StrEnum(null, ["UseCollectionName", "UseLabel", "DoNotDisplay"]),
                        ["group"] = StrEnum(null, ["Details", "Sales", "Service", "Marketing"]),
                        ["order"] = Int(),
                        ["label"] = Str(),
                        ["lcid"] = Int()
                    }, acceptString: true),
                    ["menu_side"] = Str("relationship N:N: 'entity1' or 'entity2' (explicit side for self-referencing N:N)"),
                    ["lookup_display_name"] = Str("lookup label"),
                    ["is_hierarchical"] = Bool("relationship: explicit true/false on update; omit to preserve"),
                    ["filter"] = Str("choice list"),
                    ["remove_options"] = Str("choice CSV"),
                    ["option_colors"] = Str("choice only: label/value:#RRGGBB;... (column: item color)"),
                    ["option_order"] = ArrayOf("choice/column reorder: exact permutation of integer option values (blocks statuscode/statecode)", new JsonObject { ["type"] = "integer" }),
                    ["external_values"] = ArrayOf("choice/column update_external_values: [{value, external_value}] via Web API UpdateOptionValue",
                        ObjectWith(null, new JsonObject
                        {
                            ["value"] = Int("Option integer value"),
                            ["external_value"] = Str("ExternalValue string")
                        })),
                    ["state_labels"] = ArrayOf("column update_state_labels (statecode only): [{value, label, description?, lcid?, default_status_code?}]",
                        ObjectWith(null, new JsonObject
                        {
                            ["value"] = Int("State integer value"),
                            ["label"] = Str("New state label"),
                            ["description"] = Str("Optional state description"),
                            ["lcid"] = Int("Language LCID", 1033),
                            ["default_status_code"] = Int("Optional DefaultStatusCode")
                        })),
                    ["option_descriptions"] = ArrayOf("choice update / update_option_descriptions: [{value, description, lcid?}]",
                        ObjectWith(null, new JsonObject
                        {
                            ["value"] = Int("Option integer value"),
                            ["description"] = Str("Option description"),
                            ["lcid"] = Int("Language LCID", 1033)
                        })),
                    ["source_entity"] = Str("attribute_map: source table logical name"),
                    ["target_entity"] = Str("attribute_map: target table logical name"),
                    ["source_attribute"] = Str("attribute_map: source column logical name"),
                    ["target_attribute"] = Str("attribute_map: target column logical name"),
                    ["entity_map_id"] = Str("attribute_map: entitymap GUID"),
                    ["attribute_map_id"] = Str("attribute_map: attributemap GUID"),
                    ["include_system"] = Bool("attribute_map list: include system mappings", false),
                    ["max_records"] = Int("attribute_map list: max mappings returned", 100),
                    ["lcid"] = Int("key create/undo: verified provisioned language LCID (omit for org default / backup labels)", minimum: 1),
                    ["wait_for_index"] = Bool("key create/reactivate: poll EntityKeyIndexStatus until Active/Failed/timeout", false),
                    ["timeout_seconds"] = Int("key wait_for_index: bounded wait seconds (1-600)", 60, minimum: 1),
                    ["poll_interval_ms"] = Int("key wait_for_index: poll interval ms (100-60000)", 2000, minimum: 100),
                    ["on_external_created"] = Bool(),
                    ["on_external_updated"] = Bool(),
                    ["on_external_deleted"] = Bool(),
                    ["has_notes"] = Bool(),
                    ["has_activities"] = Bool(),
                    ["has_feedback"] = Bool(),
                    ["change_tracking"] = Bool(),
                    ["is_bpf_enabled"] = Bool(),
                    ["is_connections_enabled"] = Bool(),
                    ["is_queues_enabled"] = Bool(),
                    ["is_sending_email_enabled"] = Bool(),
                    ["is_sla_enabled"] = Bool(),
                    ["key_attributes"] = StrArray("key columns"),
                    ["backup_path"] = Str("undo v2 file"),
                    ["items"] = ArrayOf("column create/update batch: column objects (inherits entity_name/solution_name; defaults publish=false, or publish=true for one final publish)",
                        ObjectWith(null, new JsonObject
                        {
                            ["entity_name"] = Str("Optional table override"),
                            ["name"] = Str("Logical name (update/create)"),
                            ["schema_name"] = Str("PascalCase SchemaName (create)"),
                            ["display_name"] = Str("Column display name"),
                            ["attribute_type"] = Str("Column type (create)"),
                            ["required_level"] = Str("None|Recommended|ApplicationRequired"),
                            ["max_length"] = Int("Max length"),
                            ["is_audit_enabled"] = Bool("Create only"),
                            ["solution_name"] = Str("Optional solution override")
                        })),
                    ["continue_on_error"] = Bool("column batch: continue remaining items on error", true),
                    ["publish"] = Bool("Supported schema writes only. false defers explicit publish (column batch items[] defaults to false; pass true for one final publish). Publish affected tables/choices before dependent runtime operations.", true),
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
                    ["form_type"] = IntEnum("form: 2 Main, 6 QV, 7 QC, 8 Dialog, 11 Card, 12 MainInt", [2, 4, 5, 6, 7, 8, 11, 12]),
                    ["include_formxml"] = Bool("form/dashboard default true, dialog false"),
                    ["formxml"] = Str("form/dashboard XML"),
                    ["backup_path"] = Str("undo v2 or .fetchxml.xml"),
                    ["backup_path2"] = Str("view undo: .layoutxml.xml"),
                    ["operations"] = Operations("form/app edit ops"),
                    ["role_ids"] = StrArray("form/app/dashboard role GUIDs"),
                    ["is_fallback"] = Bool("form set_roles"),
                    ["form_ids"] = StrArray("form/app GUIDs"),
                    ["state"] = StrEnum("form/view", ["active", "inactive"]),
                    ["new_name"] = Str("copy/clone name"),
                    ["description"] = Str(),
                    ["is_personal_view"] = Bool("view", false),
                    ["query_type"] = StringOrInt("view create/update: 0 Public (create only), 1 AdvancedFind, 2 Associated, 4 QuickFind, 64 Lookup"),
                    ["status_code"] = Int("personal view set_state: 1 Active, 2 Inactive, 3 All"),
                    ["fetchxml"] = Str("view"),
                    ["layoutxml"] = Str("view LayoutXML (omit for auto)"),
                    ["cell_updates_json"] = CellUpdates(),
                    ["include_layoutjson"] = Bool("view layout JSON", false),
                    ["include_view_definition"] = Bool("view: false omits XML/layout", true),
                    ["user_id"] = Str("view share GUID"),
                    ["team_id"] = Str("view share GUID"),
                    ["recipients"] = ArrayOf("view share_batch: principal entries (deduplicated)", ObjectWith(null, new JsonObject
                    {
                        ["user_id"] = Str(),
                        ["team_id"] = Str(),
                        ["access_rights"] = StrEnumArray(null, ["Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share"]),
                        ["replace"] = Bool()
                    })),
                    ["user_ids"] = StrArray("view share_batch: systemuser GUIDs"),
                    ["team_ids"] = StrArray("view share_batch: team GUIDs"),
                    ["access_rights"] = StrEnumArray("view share_batch: default ['Read']", ["Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share"]),
                    ["replace"] = Bool("view share_batch: true replaces direct rights", false),
                    ["page"] = Int("view list_shares: 1-based page", 1, minimum: 1),
                    ["publish"] = Bool("Supported edits only. Batch app navigation in operations. Theme only apply_modern/reset_modern. false skips automatic publish. Check draft and final targets.", true),
                    ["view_type"] = StrEnum("view grid selector", ["public", "associated", "quick_find", "lookup", "advanced_find"]),
                    ["custom_control_name"] = Str("grid PCF name"),
                    ["form_factors"] = ArrayOf("grid: 0 Phone, 1 Tablet, 2 Web", new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray(0, 1, 2) }),
                    ["enable_dropdown_color"] = Bool(),
                    ["enable_status_icons"] = Bool(),
                    ["enable_type_icons"] = Bool(),
                    ["enable_status_column"] = Bool(),
                    ["enable_editing"] = Bool(),
                    ["disable_child_items_editing"] = Bool(),
                    ["enable_filtering"] = Bool(),
                    ["enable_sorting"] = Bool(),
                    ["enable_grouping"] = Bool(),
                    ["enable_aggregation"] = Bool(),
                    ["enable_column_moving"] = Bool(),
                    ["enable_multiple_selection"] = Bool(),
                    ["enable_range_selection"] = Bool(),
                    ["enable_jump_bar"] = new JsonObject
                    {
                        ["type"] = new JsonArray("boolean", "string"),
                        ["description"] = "bool|yes|auto|no"
                    },
                    ["enable_pagination"] = Bool(),
                    ["navigation_types_allowed"] = StrEnum(null, ["all", "primaryOnly", "none"]),
                    ["reflow_behavior"] = StrEnum(null, ["Reflow", "GridOnly", "ListOnly"]),
                    ["show_avatar"] = Bool(),
                    ["show_column_names_for_list_view"] = Bool(),
                    ["enable_banded_rows_for_list_view"] = Bool(),
                    ["number_of_list_columns"] = Int(),
                    ["show_footer"] = Bool(),
                    ["show_column_headers"] = Bool(),
                    ["date_time_format"] = StrEnum(null, ["longDate", "shortDate", "shortDateTime", "none"]),
                    ["date_only_format"] = StrEnum(null, ["longDate", "shortDate", "none"]),
                    ["grid_customizer_control_full_name"] = Str(),
                    ["nested_grid"] = ObjectWith("grid", new JsonObject
                    {
                        ["target_entity"] = Str(),
                        ["view_id"] = Str(),
                        ["relationship_name"] = Str(),
                        ["parent_entity_reference"] = Str()
                    }),
                    ["parameters"] = ObjectWith("grid PCF map", new JsonObject
                    {
                        ["EnableDropdownColor"] = Str()
                    }),
                    ["chart_type"] = StrEnum("chart", ["Column", "Bar", "Line", "Pie", "Doughnut", "Funnel", "Area", "Bubble", "Radar", "StackedColumn", "StackedColumn100", "StackedBar", "StackedBar100", "StackedArea", "StackedArea100"]),
                    ["group_by_column"] = Str("chart"),
                    ["secondary_group_by_column"] = Str("chart"),
                    ["date_grouping"] = StrEnum("chart", ["day", "week", "month", "quarter", "year"]),
                    ["top_count"] = Int("chart", minimum: 1),
                    ["bottom_count"] = Int("chart", minimum: 1),
                    ["series_colors"] = ArrayOf("chart #RRGGBB list", Str(), acceptString: true),
                    ["aggregate_column"] = Str("chart"),
                    ["aggregate_type"] = StrEnum("chart", ["count", "countcolumn", "sum", "avg", "min", "max"]),
                    ["measures"] = Str("chart col:agg[:label[:type]];..."),
                    ["filter"] = Str("chart or app get_settings"),
                    ["presentationdescription"] = Str("chart XML"),
                    ["datadescription"] = Str("chart create/update: raw datadescription XML (mutually exclusive with spec params)"),
                    ["owner_id"] = Str("chart (scope='personal'): owner GUID"),
                    ["validate"] = Bool("chart", true),
                    ["confirmed"] = Bool("chart create", false),
                    ["app"] = Str("app GUID/name"),
                    ["display_name"] = Str("app"),
                    ["unique_name"] = Str("app create"),
                    ["icon_webresource"] = Str("app: name/GUID/'default'"),
                    ["welcome_page_webresource"] = Str("app: HTML name/GUID/'none'"),
                    ["view_ids"] = StrArray("app GUIDs"),
                    ["dashboard_ids"] = StrArray("app GUIDs"),
                    ["chart_ids"] = StrArray("app GUIDs"),
                    ["page_ids"] = StrArray("app GUIDs"),
                    ["bpf_ids"] = StrArray("app GUIDs"),
                    ["offline_profile_ids"] = StrArray("app GUIDs/names"),
                    ["setting_name"] = Str("app"),
                    ["value"] = SettingValue("app set_setting"),
                    ["settings"] = ObjectWith("app set_settings (1-50)", new JsonObject
                    {
                        ["AsyncOnSave"] = SettingValue("Setting value")
                    }),
                    ["overridable_only"] = Bool("app", true),
                    ["overridden_only"] = Bool("app", false),
                    ["include_hidden"] = Bool("app", true),
                    ["max_records"] = Int("app/offline/dialog"),
                    ["include_managed"] = Bool("dialog list", true),
                    ["spec"] = ObjectWith("Dialog v1 spec; see instructions_for_dialogxml",new()
                    {
                        ["version"]=IntEnum("Dialog version",[1]), ["unique_name"]=Str(),
                        ["lcid"]=Int(), ["description"]=Str(), ["includes"]=StrArray(),
                        ["parameters"]=ArrayOf(null,ObjectWith(null,new()
                        {
                            ["name"]=Str(), ["type"]=Str(),
                            ["direction"]=StrEnum(null, ["in", "out", "inout"], "inout")
                        })),
                        ["header"]=DialogControls(),
                        ["tabs"]=ArrayOf(null,ObjectWith(null,new()
                        {
                            ["name"]=Str(),["label"]=Str(),["visible"]=Bool(),["header"]=DialogControls(),["footer"]=DialogControls(),["sections"]=ArrayOf(null,ObjectWith(null,new()
                            {
                                ["name"]=Str(),["label"]=Str(),["show_label"]=Bool(),["width"]=Str(),["column"]=Int(),
                                ["cell_label_position"]=Str(),["cell_label_alignment"]=Str(),["label_width"]=Int(),["visible"]=Bool(),
                                ["controls"]=DialogSectionControls()
                            }))
                        })),
                        ["footer"]=DialogControls(), ["events"]=ArrayOf(null,ObjectWith(null,new()
                        {
                            ["name"]=Str(),["library"]=Str(),["function"]=Str(),["target"]=Str(),["args"]=StrArray(),
                            ["pass_execution_context"]=Bool(),["parameters"]=Str(),["internal"]=Bool()
                        }))
                    }),
                    ["expected_version"] = Str("dialog version guard"),
                    ["expected_digest"] = Str("dialog publish digest"),
                    ["include_spec"] = Bool("dialog detail", true),
                    ["continuation_token"] = Str("dialog list"),
                    ["scope"] = StrEnum("dashboard/chart/view: 'system' (default) or 'personal'", ["system", "personal"], "system"),
                    ["kind"] = StrEnum("dashboard (powerbi: system list/detail read-only)", ["standard", "interactive_multi", "interactive_single", "powerbi", "all"], "standard"),
                    ["layout"] = StrEnum("dashboard", ["2_column_regular", "3_column_regular", "3_column_overview", "4_column_overview", "focal_left"]),
                    ["tiles"] = ArrayOf("dashboard tiles",
                        ObjectWith(null, new JsonObject
                        {
                            ["kind"] = StrEnum(null, ["chart", "view", "tile", "webresource", "iframe"]),
                            ["label"] = Str(),
                            ["column"] = Int("1-based", minimum: 1),
                            ["rowspan"] = Int(),
                            ["control_id"] = Str(),
                            ["entity"] = Str(),
                            ["view_id"] = Str(),
                            ["chart_id"] = Str(),
                            ["show_as_tile"] = Bool(null, false),
                            ["rows_per_page"] = Int(null, 10),
                            ["enable_view_picker"] = Bool(),
                            ["enable_chart_picker"] = Bool(),
                            ["enable_quick_find"] = Bool(null, true),
                            ["webresource"] = Str(),
                            ["url"] = Str(),
                            ["pass_parameters"] = Bool(null, false),
                            ["border"] = Bool(),
                            ["security"] = Bool(null, true)
                        })),
                    ["filter_by_column"] = Str("dashboard"),
                    ["timeframe"] = StrEnum("dashboard", ["Today", "Yesterday", "ThisWeek", "LastWeek", "ThisMonth", "LastMonth", "MonthToDate", "ThisQuarter", "LastQuarter"]),
                    ["webresource_name"] = Str("theme"),
                    ["font"] = Str("theme"),
                    ["colors"] = ObjectWith("theme #RRGGBB map", new JsonObject
                    {
                        ["base_palette_color"] = Str("Modern"),
                        ["navbar_background_color"] = Str("Classic")
                    }),
                    ["app_unique_name"] = Str("theme"),
                    ["logo_id"] = Str("theme: logo webresource GUID"),
                    ["logo_webresource"] = Str("theme"),
                    ["logo_tooltip"] = Str("theme"),
                    ["criteria"] = StrEnum("offline_profile", ["related_only", "all_records", "other", "custom_filter"], "all_records"),
                    ["filter_xml"] = Str("offline_profile FetchXML"),
                    ["item_id"] = Str("offline_profile update_item_filter: mobileofflineprofileitem GUID"),
                    ["allow_multiple"] = Bool("offline_profile assign: allow multiple profiles (advanced mode)", false),
                    ["relationship_name"] = Str("offline_profile add_association/remove_association: relationship schema name"),
                    ["target_entity"] = Str("offline_profile add_association: target entity logical name"),
                    ["association_name"] = Str("offline_profile add_association: display name"),
                    ["association_id"] = Str("offline_profile remove_association: mobileofflineprofileitemassociation GUID"),
                    ["is_app_aware"] = Bool("sitemap list: filter app-aware vs standalone"),
                    ["include_xml"] = Bool("sitemap detail: include sitemapxml", true),
                    ["sitemap_xml"] = Str("sitemap update: raw SiteMap XML (DTD/XXE blocked)"),
                    ["confirm_default_sitemap"] = Bool("sitemap update: explicit confirmation for suspected org default SiteMap", false),
                    ["dry_run"] = Bool("sitemap update: preview without writes", false),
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
                        "ribbon update: see operation_contract",
                        ObjectWith("Operation parameters depend on the action.", new JsonObject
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
                    ["ribbonxml"] = Str("ribbon update: RibbonDiffXml/path"),
                    ["surface"] = StrEnum("ribbon buttons", ["all", "form", "main_grid", "sub_grid"], "all"),
                    ["custom_only"] = Bool("ribbon buttons: custom/hidden only", false),
                    ["detail_level"] = StrEnum("ribbon buttons", ["compact", "full"]),
                    ["publish"] = Bool("false defers command or ribbon update/undo publishing (command hide/show batch defaults to false; pass true for one final publish). rebuild_cache requires true.", true),
                    ["continue_on_error"] = Bool("command hide/show batch: continue remaining items on error", true),
                    ["backup_path"] = Str("undo: v2 file"),
                    ["expected_version"] = Str("command update: appaction versionnumber guard"),
                    ["location"] = StrEnum("command", ["form", "main_grid", "sub_grid", "associated_grid", "quick_form", "global_header", "dashboard"]),
                    ["app_id"] = Str("command: app GUID"),
                    ["label"] = Str("command"),
                    ["onclick_type"] = StrEnum("command", ["none", "javascript", "formula"]),
                    ["javascript_webresource"] = Str(),
                    ["javascript_function"] = Str(),
                    ["javascript_parameters"] = ArrayOf("CrmParameter names or {type,value}", TypedValue("Param"), acceptString: true),
                    ["font_icon"] = Str(),
                    ["icon_webresource"] = Str(),
                    ["tooltip_title"] = Str(),
                    ["tooltip_description"] = Str(),
                    ["sequence"] = Int(),
                    ["hidden"] = Bool(),
                    ["app_name"] = Str("display/unique name"),
                    ["origin"] = StrEnum(null, ["default", "migrated", "enhanced_migrated", "all"]),
                    ["action_type"] = StrEnum(null, ["none", "formula", "javascript"]),
                    ["name_filter"] = Str("command/ribbon buttons: id or label substring"),
                    ["include_rules"] = Bool(null, false),
                    ["include_children"] = Bool(null, false),
                    ["max_records"] = Int(null, 50),
                    ["items"] = ArrayOf("flyout/split items, or command hide/show batch target objects (inherits entity_name/solution_name/app_id/app_name/location/scope)",
                        ObjectWith(null, new JsonObject
                        {
                            ["id"] = Str("hide/show batch: appaction GUID"),
                            ["entity_name"] = Str("hide/show batch: table override"),
                            ["label"] = Str("button label (flyout/split or hide/show batch)"),
                            ["name"] = Str("hide/show batch: command label or OOB name"),
                            ["uniquename"] = Str("hide/show batch: exact appaction uniquename"),
                            ["location"] = Str("hide/show batch: location override"),
                            ["scope"] = Str("hide/show batch: app|table|global"),
                            ["app_id"] = Str("hide/show batch: app GUID override"),
                            ["app_name"] = Str("hide/show batch: app name override"),
                            ["solution_name"] = Str("hide/show batch: solution override"),
                            ["onclick_type"] = StrEnum(null, ["none", "javascript", "formula"]),
                            ["javascript_webresource"] = Str(),
                            ["javascript_function"] = Str(),
                            ["javascript_parameters"] = ArrayOf("CrmParameter names or {type,value}", TypedValue("Param"), acceptString: true),
                            ["sequence"] = StringOrInt("Sequence")
                        }), acceptString: true),
                    ["flyout_command_id"] = Str("command parent GUID"),
                    ["scope"] = StrEnum("command", ["app", "table", "global"]),
                    ["uniquename"] = Str("command"),
                    ["formula_component_library_id"] = Str("command onclick_type='formula': same-app Component Library canvasapp GUID"),
                    ["formula_component_name"] = Str("command onclick_type='formula': Component Library component identifier (not raw Power Fx)"),
                    ["formula_function_name"] = Str("command onclick_type='formula': Component Library function identifier (not raw Power Fx)"),
                    ["powerfx_formula"] = Str("command: rejected if raw Power Fx text is passed (author formula body in Command Designer)"),
                    ["visibility_type"] = StrEnum("command visibility", ["none", "formula", "classic"]),
                    ["visibility_component_library_id"] = Str("command visibility_type='formula': same-app Component Library canvasapp GUID"),
                    ["visibility_component_name"] = Str("command visibility_type='formula': Component Library component identifier"),
                    ["visibility_function_name"] = Str("command visibility_type='formula': Component Library function identifier"),
                    ["visibility_formula"] = Str("command: rejected if raw Power Fx text is passed"),
                    ["rule_id"] = Str("command associate_rule/update_rule/delete_rule: appactionrule GUID"),
                    ["rule_name"] = Str("command create_rule/update_rule: classic rule name"),
                    ["rule_type"] = StrEnum("command list_rules/create_rule/update_rule", ["enable", "display"]),
                    ["rule_definition"] = Str("command create_rule/update_rule: Dataverse JSON-only ({...}) rule definition (XML and raw Power Fx are rejected; custom orgs should reuse OOB rules via list_rules + associate_rule)"),
                    ["parent_appaction_id"] = Str("command group/child: parent container appaction GUID"),
                    ["button_sequence_priority"] = Int("command group/child: ButtonSequencePriority ordering"),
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
                    ["unique_name"] = Str("classic_action: unique name"),
                    ["display_name"] = Str("custom_api/classic_action"),
                    ["description"] = Str("custom_api/classic_action/workflow/duplicate_rule"),
                    ["binding_type"] = StrEnum("custom_api", ["Global", "Entity", "EntityCollection"]),
                    ["binding"] = StrEnum("classic_action", ["global", "bound"]),
                    ["is_function"] = Bool("custom_api"),
                    ["is_private"] = Bool("custom_api"),
                    ["allowed_custom_processing_step_type"] = StrEnum("custom_api", ["None", "AsyncOnly", "SyncAndAsync"]),
                    ["workflow_sdk_step_enabled"] = Bool("custom_api"),
                    ["execute_privilege_name"] = Str("custom_api"),
                    ["request_parameters"] = CustomApiItems("custom_api"),
                    ["response_properties"] = CustomApiItems("custom_api", includeIsOptional: false),
                    ["input_parameters"] = ArrayOf("classic_action validate: input parameter descriptors", ObjectWith(null, new JsonObject { ["name"] = Str(), ["type"] = Str() })),
                    ["output_parameters"] = ArrayOf("classic_action validate: output parameter descriptors", ObjectWith(null, new JsonObject { ["name"] = Str(), ["type"] = Str() })),
                    ["include_microsoft"] = Bool("custom_api list: managed including 3rd-party", false),
                    ["status"] = StrEnum("custom_api/classic_action/duplicate_rule list", ["active", "inactive", "draft", "suspended", "published", "unpublished", "all"], "active"),
                    ["definition_json"] = ObjectWith("function/business_rule/classic_action JSON", new JsonObject
                    {
                        ["displayName"] = Str(),
                        ["formula"] = Str("Power Fx {..}"),
                        ["description"] = Str(),
                        ["inputs"] = FunctionParameters("Inputs"),
                        ["outputs"] = FunctionParameters("Outputs"),
                        ["tableReferences"] = StrArray()
                    }),
                    ["definition"] = ObjectWith("business_rule JSON ({name,scope,form?,branches:[{conditions,actions}]}); see business_rule_authoring", new JsonObject
                    {
                        ["name"] = Str(),
                        ["description"] = Str(),
                        ["scope"] = StrEnum(null, ["entity", "all_forms", "form"], "entity"),
                        ["form"] = Str("scope='form' name/GUID"),
                        ["branches"] = ArrayOf(null, ObjectWith(null, new JsonObject
                        {
                            ["name"] = Str(),
                            ["is_else"] = Bool(null, false),
                            ["logic"] = StrEnum(null, ["and", "or"], "and")
                        }))
                    }, acceptString: true),
                    ["activate"] = Bool("business_rule"),
                    ["expected_version"] = Str("business_rule/workflow versionnumber guard"),
                    ["xaml"] = Str("workflow validate/create/update: exported Workflow Foundation XAML (never freeform/DSL)"),
                    ["template_id"] = Str("workflow create: workflow template GUID (type=3, category=0)"),
                    ["mode"] = StrEnum("workflow create", ["background", "realtime"]),
                    ["scope"] = StrEnum("workflow create", ["user", "business_unit", "parent_child_business_units", "organization"]),
                    ["ondemand"] = Bool("workflow create/update: allow on-demand execution"),
                    ["triggeroncreate"] = Bool("workflow create/update: trigger on create"),
                    ["triggerondelete"] = Bool("workflow create/update: trigger on delete"),
                    ["triggeronupdateattributelist"] = Str("workflow create/update: CSV update trigger attributes"),
                    ["subprocess"] = Bool("workflow create/update: allow as child process"),
                    ["runas"] = StringOrInt("workflow create/update: owner|calling_user or 0|1"),
                    ["asyncautodelete"] = Bool("workflow create/update: auto-delete async jobs"),
                    ["syncworkflowlogonfailure"] = Bool("workflow create/update: log sync failure"),
                    ["matching_entity_name"] = Str("duplicate_rule: matching table logical name (defaults to entity_name)"),
                    ["exclude_inactive_records"] = Bool("duplicate_rule: exclude inactive records", true),
                    ["is_case_sensitive"] = Bool("duplicate_rule: case-sensitive matching", false),
                    ["conditions"] = ArrayOf("duplicate_rule create/update: duplicaterulecondition entries",
                        ObjectWith(null, new JsonObject
                        {
                            ["base_attribute"] = Str("Base table attribute logical name"),
                            ["matching_attribute"] = Str("Matching table attribute logical name"),
                            ["operator"] = Str("exact_match|same_first_characters|same_last_characters|same_date|same_date_and_time|exact_match_picklist_label|exact_match_picklist_value"),
                            ["operator_param"] = Int("Character count 1-450 for first/last characters", minimum: 1),
                            ["ignore_blank_values"] = Bool(null, false)
                        })),
                    ["wait_for_completion"] = Bool("duplicate_rule publish: poll publish job status", true),
                    ["arguments_json"] = ObjectWith("invoke inputs", new JsonObject
                    {
                        ["inputName"] = TypedValue("Input value")
                    }),
                    ["record_id"] = Str("invoke or workflow execute_workflow target record GUID"),
                    ["redact_fields"] = TypedValue("custom_api invoke: bool or output names"),
                    ["max_records"] = Int("custom_api/classic_action/function/duplicate_rule"),
                    ["include_managed"] = Bool("function/classic_action list", false),
                    ["backup_path"] = Str("undo v2 file"),
                    ["clientdata"] = Str("flow validate_definition/create_definition/update_definition: Cloud Flow clientdata JSON"),
                    ["check_connection_references"] = Bool("flow authoring: verify connectionreference records in Dataverse", true),
                    ["run_id"] = Str("flow resubmit/cancel: Power Automate run ID"),
                    ["trigger_name"] = Str("flow run: trigger name"),
                    ["inputs_json"] = ObjectWith("flow run: trigger inputs", RowProperties(), acceptString: true),
                    ["idempotency_key"] = Str("flow resubmit: duplicate-resubmit guard key"),
                    ["environment_id"] = Str("flow run/resubmit/cancel: Power Platform environment ID"),
                    ["check_active_instances"] = Bool("bpf validate: warn about active BPF instances", true),
                    ["uniquename"] = Str("bpf create_definition: schema unique name"),
                    ["preserve_id"] = Str("bpf create_definition: preserve source workflow GUID"),
                    ["backing_entity"] = Str("bpf assign_roles/revoke_roles: backing entity logical name"),
                    ["role_ids"] = StrArray("bpf assign_roles/revoke_roles: security role GUIDs"),
                    ["role_names"] = StrArray("bpf assign_roles/revoke_roles: security role names"),
                    ["depth"] = StrEnum("bpf assign_roles: privilege depth", ["User", "BusinessUnit", "Parent:ChildBU", "Organization"]),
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
                    ["fields_json"] = ObjectWith("record create/update by logical name", RowProperties(), acceptString: true),
                    ["keys"] = ObjectWith("record read_by_key: alternate key map preserving string values (e.g. '001')", RowProperties()),
                    ["key_values"] = ObjectWith("record read_by_key: alias for keys", RowProperties()),
                    ["owner_id"] = Str("record/bulk assign: systemuser or team GUID"),
                    ["owner_type"] = StrEnum("record/bulk assign: owner table", ["systemuser", "team"]),
                    ["target_id"] = Str("record merge: destination record GUID"),
                    ["subordinate_id"] = Str("record merge: subordinate record GUID (must differ from target_id)"),
                    ["perform_parenting_checks"] = Bool("record merge: PerformParentingChecks", true),
                    ["update_content"] = ObjectWith("record merge: destination field updates (ignored for incident)", RowProperties()),
                    ["create_account"] = Bool("qualify_lead: create account"),
                    ["create_contact"] = Bool("qualify_lead: create contact"),
                    ["create_opportunity"] = Bool("qualify_lead: create opportunity"),
                    ["opportunity_currency_id"] = Str("qualify_lead: transactioncurrency GUID"),
                    ["opportunity_customer_id"] = Str("qualify_lead: customer GUID"),
                    ["opportunity_customer_type"] = StrEnum("qualify_lead: customer table", ["account", "contact"]),
                    ["source_campaign_id"] = Str("qualify_lead: campaign GUID"),
                    ["subject"] = Str("win_opportunity/close_incident: activity subject"),
                    ["actual_revenue"] = Num("win_opportunity: actual revenue"),
                    ["actual_end"] = Str("win_opportunity: ISO 8601 actual close date"),
                    ["description"] = Str("win_opportunity/close_incident: resolution/close description"),
                    ["time_spent"] = Int("close_incident: billable minutes", minimum: 0),
                    ["email_id"] = Str("send_email: email record GUID (alternative to record_id)"),
                    ["field_name"] = Str("record calculate_rollup: rollup column logical name"),
                    ["tracking_token"] = Str("send_email: optional tracking token"),
                    ["records_json"] = ArrayOf("bulk upsert/batch: inline XOR records_file_path",
                        ObjectWith("Row fields keyed by logical column name.", RowProperties())),
                    ["records"] = ArrayOf("bulk update_only/set_state/assign/associate/disassociate: inline rows",
                        ObjectWith("Batch item fields.", RowProperties()), acceptString: true),
                    ["items"] = ArrayOf("bulk associate/disassociate: association items",
                        ObjectWith("Association item.", new JsonObject
                        {
                            ["id"] = Str("Target record GUID"),
                            ["relationship"] = Str("Relationship schema name"),
                            ["related_entity"] = Str("Related table logical name"),
                            ["related_id"] = Str("Related record GUID")
                        }), acceptString: true),
                    ["records_file_path"] = Str("bulk upsert: local .json/.csv XOR records_json"),
                    ["continue_on_error"] = Bool("bulk batch: ExecuteMultiple ContinueOnError (non-atomic)", true),
                    ["dry_run"] = Bool("bulk batch/schedule/transaction: preview without writes", false),
                    ["relationship"] = Str("bulk associate/disassociate: default relationship schema name"),
                    ["related_entity"] = Str("bulk associate/disassociate: default related table logical name"),
                    ["primary_entity_role"] = StrEnum("bulk associate/disassociate: self-referencing role", ["Referencing", "Referenced"]),
                    ["entities"] = StrArray("bulk count: table logical/display names"),
                    ["entity_names"] = StrArray("bulk count: alias for entities"),
                    ["fetch_xml"] = Str("bulk schedule_delete: filtered FetchXML"),
                    ["filter"] = Str("bulk schedule_delete: OData/FetchXML filter condition"),
                    ["recurrence_pattern"] = Str("bulk schedule_delete: e.g. FREQ=DAILY;INTERVAL=1;"),
                    ["start_date_time"] = Str("bulk schedule_delete: ISO 8601 start time (converted to UTC)"),
                    ["time_zone"] = Str("bulk schedule_delete: IANA/Windows timezone ID"),
                    ["to_recipients"] = StrArray("bulk schedule_delete: systemuser GUIDs"),
                    ["cc_recipients"] = StrArray("bulk schedule_delete: systemuser GUIDs"),
                    ["include_completed"] = Bool("bulk list_schedules: include completed/canceled schedules", false),
                    ["async_operation_id"] = Str("bulk cancel_schedule: asyncoperation GUID"),
                    ["operations"] = ArrayOf("bulk transaction: bounded allowlist atomic operations (max 50)",
                        ObjectWith("Transaction item.", new JsonObject
                        {
                            ["operation"] = StrEnum(null, ["create", "update", "delete", "associate", "disassociate", "set_state", "assign"]),
                            ["entity"] = Str("Table logical name"),
                            ["id"] = Str("Record GUID")
                        }), acceptString: true),
                    ["operations_json"] = Str("bulk transaction: JSON array string of operations"),
                    ["columns"] = Str("record read: CSV logical names"),
                    ["related_entity_name"] = Str("associate/disassociate: logical name"),
                    ["related_record_id"] = Str("associate/disassociate: GUID"),
                    ["relationship_name"] = Str("associate/disassociate: schema name"),
                    ["component_type"] = StringOrInt("add_solution_component: name/code"),
                    ["bypass_custom_logic"] = Bool("Skip plugins/workflows. SysAdmin only", false),
                    ["partition_id"] = Str("Elastic partitionId for record create/read/delete (and bulk delete); blocked on record update"),
                    ["user_id"] = Str("share/unshare/remove_from_access_team GUID"),
                    ["team_id"] = Str("share/unshare GUID"),
                    ["team_template_id"] = Str("remove_from_access_team GUID"),
                    ["access_rights"] = StrEnumArray("share/set_share: default Read for share; [] or ['None'] revokes in set_share", ["Read", "Write", "Append", "AppendTo", "Delete", "Assign", "Share", "None"]),
                    ["replace"] = Bool("share: true replaces exact direct rights instead of merging", false),
                    ["state"] = StringOrInt("set_state: label/code"),
                    ["status"] = StringOrInt("set_state: reason label/code"),
                    ["key_fields"] = StrArray("bulk upsert: alternate key logical names"),
                    ["record_ids"] = StrArray("bulk delete or deleted undo: GUIDs"),
                    ["preview"] = Bool("bulk delete/delete_job", true),
                    ["fetchxml"] = Str("bulk delete_job / duplicates bulk_detect"),
                    ["job_name"] = Str("bulk delete_job / duplicates bulk_detect"),
                    ["matching_entity_name"] = Str("duplicates retrieve: matching table logical name"),
                    ["template_id"] = Str("duplicates bulk_detect: email template GUID"),
                    ["recurrence_start_time"] = Str("duplicates bulk_detect: ISO 8601 start time"),
                    ["page"] = Int("duplicates retrieve/results: 1-based page number", minimum: 1),
                    ["cursor"] = Str("duplicates retrieve/results: opaque paging cookie"),
                    ["batch_size"] = Int("bulk delete: 1-100", 25),
                    ["max_parallelism"] = Int("bulk delete 1-4 (default 4), upsert 0 server hint or 1-52"),
                    ["importsequencenumber"] = Int("bulk delete: positive"),
                    ["send_email"] = Bool("delete_job completion", false),
                    ["bypass_recycle_bin"] = Bool("delete_job: permanent. SysAdmin + 2FA", false),
                    ["column_name"] = Str("file/image logical name"),
                    ["file_path"] = Str("file upload: local absolute/workspace path or http(s):// URL"),
                    ["content_base64"] = Str("upload < 1 MB, requires file_name"),
                    ["file_name"] = Str("Inline upload"),
                    ["full_size"] = Bool("Image download", false),
                    ["backup_path"] = Str("file undo: delete .meta.json or companion binary"),
                    ["name_filter"] = Str("deleted list"),
                    ["max_records"] = Int("deleted list", 100),
                    ["turn"] = StrEnum("deleted: Recycle Bin", ["on", "off"]),
                    ["retention_days"] = Int("deleted turn/set_retention: 1-30", 30),
                    ["name_prefix"] = Str("deleted undo", "[RESTORE] "),
                    ["from_date"] = Str("demo: required ISO 8601, ask if missing"),
                    ["to_date"] = Str("demo: required ISO 8601, ask if missing"),
                    ["count"] = Int("demo: 1-500", 10),
                    ["fields"] = Str("demo: CSV logical names"),
                    ["seed"] = Int("demo"),
                    ["destination_queue_id"] = Str("add_to_queue/route_to_queue: queue GUID"),
                    ["source_queue_id"] = Str("add_to_queue: optional source queue GUID"),
                    ["queue_item_id"] = Str("pick/release/route: queueitem GUID"),
                    ["worker_id"] = Str("pick_from_queue: systemuser/team GUID"),
                    ["remove_queue_item"] = Bool("pick_from_queue: remove item after pick", false),
                    ["endpoint_id"] = Str("route_to_queue: destination queue/user/team GUID"),
                    ["connection_id"] = Str("connection GUID"),
                    ["record1_entity"] = Str("connection record1 table"),
                    ["record1_id"] = Str("connection record1 GUID"),
                    ["record1_role_id"] = Str("connection record1 role GUID"),
                    ["record2_entity"] = Str("connection record2 table"),
                    ["record2_id"] = Str("connection record2 GUID"),
                    ["record2_role_id"] = Str("connection record2 role GUID"),
                    ["effective_start"] = Str("connection start ISO 8601"),
                    ["effective_end"] = Str("connection end ISO 8601"),
                    ["import_map_id"] = Str("import: importmap GUID"),
                    ["import_id"] = Str("import: import GUID"),
                    ["import_file_id"] = Str("import: importfile GUID"),
                    ["dataflow_id"] = Str("import: msdyn_dataflow GUID"),
                    ["mappings"] = ArrayOf("import: columnmapping specs", ObjectWith(null, new JsonObject { ["source_attribute_name"] = Str(), ["target_attribute_name"] = Str() }), acceptString: true),
                    ["csv_content"] = Str("import: inline CSV text"),
                    ["target_entity_name"] = Str("import: target table logical name"),
                    ["field_overrides"] = ArrayOf("demo by column",
                        ObjectWith("Demo field override.", new JsonObject
                        {
                            ["logicalname"] = Str("Logical name"),
                            ["operator"] = StrEnum(null, ["eq", "in", "startswith", "endswith", "contains", "regex"]),
                            ["values"] = ArrayOf("Operator values", TypedValue("Value for the target Dataverse field."))
                        }), acceptString: true),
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
                    ["role_id"] = Str(),
                    ["role_scope"] = StrEnum(null, ["exact", "role_family"]),
                    ["role_membership"] = StrEnum(null, ["direct", "team", "effective"]),
                    ["fetch_xml"] = Str(),
                    ["all_users"] = Bool("use prepare_batch"),
                    ["exclude_self"] = Bool(),
                    ["exclude_admins"] = Bool(),
                    ["exclude_user_ids"] = StrArray(),
                    ["include_excluded"] = Bool(),
                    ["include_reason"] = Bool(),
                    ["page"] = Int(),
                    ["days"] = Int(),
                    ["checks"] = StrEnumArray(null, Tools.Admin.UserSettingsRequest.Checks),
                    ["plan_path"] = Str(),
                    ["batch_id"] = Str(),
                    ["targets"] = StrArray(),
                    ["operation"] = StrEnum(null, Tools.Admin.UserSettingsRequest.PreviewOperations),
                    ["locale_id"] = Int(),
                    ["preset"] = Str(),
                    ["profile"] = Str(),
                    ["user_mapping"] = ArrayOf(null, ObjectWith(null, new JsonObject
                    {
                        ["profile"] = Str(), ["target"] = Str()
                    })),
                    ["continue_on_error"] = Bool(null, false),
                    ["max_parallelism"] = Int("role batch 1-8", 1),
                    ["include_identity"] = Bool(null, false),
                    ["overwrite"] = Bool(null, false),
                    ["overrides"] = UserSettingFields(true),
                    ["source_user"] = Str(),
                    ["groups"] = StrEnumArray(null, Tools.Admin.UserSettingsSelection.GroupNames),
                    ["setting_names"] = StrArray(),
                    ["value"] = TypedValue("env_var/env_setting/user_setting"),
                    ["settings"] = UserSettingFields(false),
                    ["setting"] = Str(),
                    ["sync_date_separator"] = Bool(),
                    ["filter"] = Str(),
                    ["privileges"] = ArrayOf("role update",
                        ObjectWith(null, new JsonObject
                        {
                            ["entity"] = Str(),
                            ["right"] = StrEnum(null, ["Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share", "*"]),
                            ["depth"] = StrEnum(null, ["User", "BusinessUnit", "Parent:ChildBU", "Organization", "None"])
                        }), acceptString: true),
                    ["user_id"] = Str(),
                    ["team_id"] = Str(),
                    ["role_name"] = Str(),
                    ["business_unit_id"] = Str(),
                    ["backup_path"] = Str(),
                    ["compare_role"] = Str(),
                    ["only_differences"] = Bool(null, true),
                    ["display_name"] = Str(),
                    ["type"] = StrEnum(null, ["string", "number", "boolean", "json", "datasource", "secret", "archival"]),
                    ["default_value"] = TypedValue("env_var default"),
                    ["description"] = Str(),
                    ["is_required"] = Bool("env_var: require value on import"),
                    ["hint"] = Str("env_var (string only): placeholder hint text, max 2000 chars"),
                    ["learn_more_url"] = Str("env_var: documentation URL (http/https), max 2000 chars"),
                    ["input_control_config"] = ObjectWith("env_var: OOB Dataverse inputcontrolconfig JSON ({inputcontroltype, control, validation})", new JsonObject
                    {
                        ["inputcontroltype"] = StrEnum(null, ["dropdown", "toggle", "textbox", "slider"]),
                        ["control"] = ObjectWith(null, new JsonObject
                        {
                            ["minvalue"] = Num(),
                            ["maxvalue"] = Num(),
                            ["step"] = Num(),
                            ["customerrormessage"] = Str()
                        }),
                        ["validation"] = ObjectWith(null, new JsonObject
                        {
                            ["minlength"] = Int(),
                            ["maxlength"] = Int(),
                            ["regex"] = Str(),
                            ["minvalue"] = Num(),
                            ["maxvalue"] = Num(),
                            ["maxdecimalplaces"] = Int()
                        })
                    }, acceptString: true),
                    ["optionset_names"] = Str("publish CSV"),
                    ["include_ribbons"] = Bool(),
                    ["dashboards"] = Str("publish CSV"),
                    ["webresources"] = Str("publish CSV"),
                    ["include_global_optionset"] = Bool(),
                    ["include_sitemap"] = Bool(),
                    ["appmodules"] = Str("publish CSV"),
                    ["component_id"] = Str(),
                    ["component_type"] = Int(),
                    ["add_required_components"] = Bool(null, false),
                    ["do_not_include_subcomponents"] = Bool("true for component_type 1, else false"),
                    ["included_component_settings_values"] = StrArray(),
                    ["unique_name"] = Str(),
                    ["prefix"] = Str(),
                    ["option_value_prefix"] = Int(),
                    ["max_records"] = Int(),
                    ["include_microsoft"] = Bool(null, false),
                    ["version"] = Str("x.x.x.x"),
                    ["publisher"] = Str(),
                    ["managed"] = Bool(null, false),
                    ["include_managed"] = Bool(null, false),
                    ["output_path"] = Str(),
                    ["target_version"] = Str(),
                    ["file_path"] = Str(),
                    ["overwrite_unmanaged_customizations"] = Bool(null, true),
                    ["publish_workflows"] = Bool(null, true),
                    ["holding_solution"] = Bool(null, false),
                    ["async"] = Bool(null, false),
                    ["unbound_only"] = Bool(null, false),
                    ["connection_id"] = Str(),
                    ["connector_id"] = Str(),
                    ["logical_name"] = Str(),
                    ["include_members"] = Bool(null, false),
                    ["administrator_id"] = Str(),
                    ["team_type"] = StrEnum(null, ["owner", "access", "aad_security_group", "aad_office_group"]),
                    ["aad_object_id"] = Str(),
                    ["membership_type"] = StrEnum(null, ["members_and_guests", "members", "owners", "guests"]),
                    ["name_filter"] = Str(),
                    ["secret_store"] = StrEnum(null, ["azure_key_vault"]),
                    ["connection_reference"] = Str(),
                    ["parameter_key"] = Str(),
                    ["variables"] = ArrayOf(null, ObjectWith(null, new JsonObject { ["schema_name"] = Str() })),
                    ["name"] = Str(),
                    ["permissions"] = ArrayOf("field_security",
                        ObjectWith(null, new JsonObject
                        {
                            ["entity_name"] = Str(),
                            ["attribute_name"] = Str(),
                            ["can_read"] = Bool(),
                            ["can_create"] = Bool(),
                            ["can_update"] = Bool(),
                            ["can_read_unmasked"] = TypedValue("0|1|3")
                        })),
                    ["regular_expression"] = Str(),
                    ["masked_character"] = Str(),
                    ["rule"] = Str(),
                    ["entity_name"] = Str(),
                    ["attribute_name"] = Str(),
                    ["sample_input"] = Str(),
                    ["sample_inputs"] = StrArray(),
                    ["is_audit_enabled"] = Bool(),
                    ["is_user_access_audit_enabled"] = Bool(),
                    ["record_id"] = Str(),
                    ["older_than_days"] = Int(">=1"),
                    ["before_date"] = Str("ISO UTC"),
                    ["mode"] = StrEnum(null, ["bulk_delete", "partitions"], "bulk_delete"),
                    ["preview"] = Bool(null, true),
                    ["job_name"] = Str(),
                    ["target_type"] = StrEnum(null, ["plugin_traces", "system_jobs", "bulk_delete_jobs", "import_files"]),
                    ["status_filter"] = StrEnum(null, ["completed_all", "succeeded", "canceled", .. Tools.Admin.UserSettingsRequest.Statuses]),
                    ["user_ids"] = StrArray(),
                    ["team_ids"] = StrArray(),
                    ["columns"] = StrArray(),
                    ["add_columns"] = StrArray(),
                    ["remove_columns"] = StrArray(),
                    ["custom_only"] = Bool(null, false),
                    ["publish"] = Bool("Selected audit, masking_rule and search_index writes only. false defers publish. Omit for resource=publish and specify targets to avoid PublishAll.", true),
                    ["enabled"] = Bool(),
                    ["scope"] = StrEnum(null, ["exact", "role_family"]),
                    ["include_disabled"] = Bool(),
                    ["page_size"] = Int(),
                    ["privilege_names"] = StrArray(),
                    ["misc_privileges"] = ArrayOf(null, ObjectWith(null, new JsonObject { ["name"] = Str(), ["operation"] = StrEnum(null, ["grant", "revoke"]), ["depth"] = Str() }), acceptString: true),
                    ["application_id"] = Str(),
                    ["first_name"] = Str(),
                    ["last_name"] = Str(),
                    ["email"] = Str(),
                    ["reassign_principal_id"] = Str(),
                    ["reassign_principal_type"] = StrEnum(null, ["systemuser", "team"]),
                    ["do_not_move_all_records"] = Bool(),
                    ["target_owner_id"] = Str(),
                    ["target_owner_type"] = StrEnum(null, ["systemuser", "team"]),
                    ["application_users_only"] = Bool(),
                    ["parent_id"] = Str(),
                    ["division_name"] = Str(),
                    ["cost_center"] = Str(),
                    ["website_url"] = Str(),
                    ["criteria"] = Str(),
                    ["start_time"] = Str(),
                    ["timezone"] = Str(),
                    ["recurrence"] = Str(),
                    ["state"] = StrEnum(null, ["active", "inactive", "suspended"]),
                    ["include_operations"] = Bool(),
                    ["iso_code"] = Str(),
                    ["symbol"] = Str(),
                    ["precision"] = Int(),
                    ["exchange_rate"] = Num(),
                    ["include_inactive"] = Bool(),
                    ["contract"] = TypedValue("2|5|6|7|8|queue|topic|event_hub|webhook"),
                    ["url"] = Str(),
                    ["namespace_address"] = Str(),
                    ["path"] = Str(),
                    ["auth_type"] = TypedValue("auth type"),
                    ["auth_value"] = Str(),
                    ["sas_key_name"] = Str(),
                    ["sas_key"] = Str(),
                    ["message_format"] = TypedValue("1|2|3"),
                    ["namespace_format"] = TypedValue("1|2"),
                    ["user_claim"] = TypedValue("1|2|3"),
                    ["remove_steps"] = Bool(),
                    ["absolute_url"] = Str(),
                    ["relative_url"] = Str(),
                    ["parent_type"] = StrEnum(null, ["sharepointsite", "sharepointdocumentlocation"]),
                    ["regarding_entity"] = Str(),
                    ["regarding_id"] = Str(),
                    ["is_default"] = Bool(),
                    ["site_type"] = Int(),
                    ["location_type"] = Int(),
                    ["service_type"] = Int(),
                    ["allowed_tenant_host"] = Str(),
                    ["settings_file"] = Str(),
                    ["settings_json"] = TypedValue("deployment settings JSON"),
                    ["export_settings"] = TypedValue("Export*Settings boolean map"),
                    ["import_job_id"] = Str(),
                    ["async_operation_id"] = Str(),
                    ["from_date"] = Str(),
                    ["to_date"] = Str(),
                    ["status"] = Str(),
                    ["cursor"] = Str(),
                    ["is_read_audit_enabled"] = Bool(),
                    ["retention_days"] = Int(),
                    ["postpone_until"] = Str(),
                    ["option_value"] = Int(),
                    ["labels"] = TypedValue("LCID label map"),
                    ["lcids"] = ArrayOf(null, Int()),
                    ["queue_id"] = Str(),
                    ["queue_view_type"] = Int(),
                    ["email_address"] = Str(),
                    ["principal_id"] = Str(),
                    ["principal_type"] = Str(),
                    ["category"] = Int(),
                    ["object_types"] = StrArray(),
                    ["associated_role_id"] = Str(),
                    ["associated_role_ids"] = StrArray(),
                    ["phone"] = Str(),
                    ["address_line1"] = Str(),
                    ["address_line2"] = Str(),
                    ["city"] = Str(),
                    ["state_or_province"] = Str(),
                    ["postal_code"] = Str(),
                    ["country"] = Str(),
                    ["position_id"] = Str(),
                    ["parent_position_id"] = Str(),
                    ["model"] = Str(),
                    ["use_position_hierarchy"] = Bool(),
                    ["max_depth"] = Int(),
                    ["source_env"] = Str(),
                    ["target_env"] = Str(),
                    ["source_solution"] = Str(),
                    ["target_solution"] = Str(),
                    ["checkpoint_dir"] = Str(),
                    ["allow_reuse_unmanaged"] = Bool(),
                    ["object_id"] = Str(),
                    ["include_changes"] = Bool(),
                    ["include_component_json"] = Bool(),
                    ["canvas_app"] = Str(),
                    ["output_dir"] = Str(),
                    ["id_map_path"] = Str(),
                    ["source_environment_id"] = Str(),
                    ["target_environment_id"] = Str(),
                    ["source_instance_url"] = Str(),
                    ["target_instance_url"] = Str(),
                    ["connection_reference_map"] = TypedValue("REA connection ref map"),
                    ["publisher_unique_name"] = Str(),
                    ["publisher_display_name"] = Str(),
                    ["publisher_prefix"] = Str(),
                    ["control_name"] = Str(),
                    ["assembly_id"] = Str(),
                    ["solution_path"] = Str(),
                    ["include_unsecure_config"] = Bool(),
                    ["directory"] = Str(),
                    ["rewrite"] = Bool(),
                    ["extensions"] = StrArray(),
                    ["tables"] = StrArray(),
                    ["seed_tables"] = StrArray(),
                    ["record_ids"] = StrArray(),
                    ["activate_parents"] = Bool(),
                    ["inline_detail"] = Bool("rea_* full inline", false),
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
