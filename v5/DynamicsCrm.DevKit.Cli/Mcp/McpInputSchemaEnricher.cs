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
        private static JsonObject Int(string? desc = null, int? defaultValue = null, int? minimum = null)
        {
            var obj = Prop("integer", desc, defaultValue);
            if (minimum.HasValue) obj["minimum"] = minimum.Value;
            return obj;
        }
        private static JsonObject ComponentTypeFilter()
        {
            // JSON Schema maximum does not apply to strings. For ten significant digits,
            // follow the prefix of 2147483647 until the first smaller digit.
            const string positiveInt32 = @"(?:[1-9][0-9]{0,8}|1[0-9]{9}|20[0-9]{8}|21[0-3][0-9]{7}|" +
                @"214[0-6][0-9]{6}|2147[0-3][0-9]{5}|21474[0-7][0-9]{4}|214748[0-2][0-9]{3}|" +
                @"2147483[0-5][0-9]{2}|21474836[0-3][0-9]|214748364[0-7])";
            const string code = "0*" + positiveInt32 + @"\s*";
            return new JsonObject
            {
                ["type"] = new JsonArray("integer", "string", "array", "null"),
                ["description"] = "component_layers/dependencies: one integer. solution_components: optional code, CSV or array (1=Entity, 60=SystemForm, 61=WebResource).",
                ["minimum"] = 1,
                ["maximum"] = int.MaxValue,
                // After a comma and optional sign, the word boundary requires another digit.
                // This keeps the range in the CSV pattern once, without lookaround.
                ["pattern"] = $@"^\s*\+?(?:{code}(?:,\s*\+?\b|$))+$",
                ["minItems"] = 1,
                ["items"] = new JsonObject
                {
                    ["type"] = new JsonArray("integer", "string"),
                    ["minimum"] = 1,
                    ["maximum"] = int.MaxValue,
                    ["pattern"] = $@"^\s*\+?{code}$"
                }
            };
        }

        private static JsonObject UserSettingFields(bool overrides)
        {
            var desc = overrides
                ? "apply_preset: typed settings except Send As"
                : "Typed user_setting map for set/bulk_set/save_preset. Never mix with setting/value. Send As only on set. Keys via detail/read_instruction.";
            var schema = ObjectWith(desc, new JsonObject
            {
                ["time_zone"] = StringOrInt("Example: zone code, standard name, city or UTC offset")
            });
            schema["minProperties"] = 1;
            return schema;
        }

        private static JsonObject StrArray(string desc) => ArrayOf(desc, new JsonObject { ["type"] = "string" });
        private static JsonObject StrEnumArray(string desc, string[] values)
        {
            var arr = new JsonArray();
            foreach (var v in values) arr.Add(v);
            return ArrayOf(desc, new JsonObject { ["type"] = "string", ["enum"] = arr });
        }
        private static JsonObject ArrayOf(string desc, JsonObject items, bool acceptString = false) => new()
        {
            ["type"] = acceptString ? new JsonArray("array", "string") : JsonValue.Create("array"),
            ["description"] = desc,
            ["items"] = items
        };

        private static JsonObject ObjectWith(string desc, JsonObject properties, bool acceptString = false) => new()
        {
            ["type"] = acceptString ? new JsonArray("object", "string") : JsonValue.Create("object"),
            ["description"] = desc,
            ["properties"] = properties,
            ["additionalProperties"] = true
        };

        private static JsonObject DialogControls() => ArrayOf("Dialog controls", ObjectWith("Typed control",new()
        {
            ["kind"]=Str(),["id"]=Str(),["label"]=Str(),["required"]=Bool(),["disabled"]=Bool(),
            ["visible"]=Bool(),["title"]=Bool(),["max_length"]=Int(),["rows"]=Int(),["min"]=Prop("number",null),["max"]=Prop("number",null),
            ["precision"]=Int(),["format"]=Str(),["default_value"]=new JsonObject{["type"]=new JsonArray("integer","boolean")},
            ["targets"]=ArrayOf("Lookup targets",ObjectWith("Target",new(){["entity"]=Str(),["default_view"]=Str(),["available_views"]=StrArray("Views")})),
            ["disable_view_picker"]=Bool(),["disable_quick_find"]=Bool(),["disable_mru"]=Bool(),["auto_resolve"]=Bool(),
            ["use_main_form_dialog_for_create"]=Bool(),["use_main_form_dialog_for_edit"]=Bool(),
            ["pcf"]=ObjectWith("Allowlisted adapter",new()
            {
                ["name"]=Str(),["factors"]=ArrayOf("Form factors",Int()),["config_resource"]=Str(),
                ["bindings"]=ArrayOf("References",ObjectWith("Binding",new(){["property"]=Str(),["target"]=Str()}))
            }),
            ["view"]=ObjectWith("Public view",new(){["entity"]=Str(),["default_view"]=Str(),["available_views"]=StrArray("Views")}),
            ["visualization"]=Str(),["resource"]=Str("HTML web resource"),
            ["source"]=ObjectWith("Choice",new(){["mode"]=Str(),["name"]=Str(),["entity"]=Str(),["column"]=Str(),["initializer"]=Str(),
                ["options"]=ArrayOf("Options",ObjectWith("Option",new(){["value"]=Int(),["label"]=Str()}))})
        }));

        private static JsonObject Prop(string type, string? desc, object? defaultValue = null)
        {
            var obj = new JsonObject { ["type"] = type };
            if (desc != null) obj["description"] = desc;
            if (defaultValue != null)
                obj["default"] = JsonSerializer.SerializeToNode(defaultValue);
            return obj;
        }

        // Row fields are tenant-specific. These are real examples and additional column names are allowed.
        private static JsonObject RowProperties() => new()
        {
            ["name"] = new JsonObject { ["description"] = "Example field. The value type depends on table metadata." },
            ["description"] = new JsonObject { ["description"] = "Example description field." }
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
            ArrayOf(desc, ObjectWith("Operation parameters depend on the action.", new JsonObject
            {
                ["action"] = Str()
            }), acceptString: true);

        private static JsonObject CellUpdates() =>
            ArrayOf("view create/update. Patch cells in an existing, custom, or auto-generated LayoutXML grid.", ObjectWith("Layout cell patch.", new JsonObject
            {
                ["cell_name"] = Str(),
                ["set_attributes"] = ObjectWith("Attributes to set.", new JsonObject
                {
                    ["width"] = Str("Pixels as XML text"),
                    ["imageproviderwebresource"] = Str(),
                    ["imageproviderfunctionname"] = Str()
                }),
                ["remove_attributes"] = StrArray("Attribute names to remove.")
            }), acceptString: true);

        private static JsonObject ChoiceOptions(string desc) =>
            ArrayOf(desc, ObjectWith("Choice option.", new JsonObject
            {
                ["label"] = Str(),
                ["value"] = Int(),
                ["state"] = Int("Status Reason state code"),
                ["color"] = Str("Column choice/status #RRGGBB"),
                ["allowed_transitions"] = ArrayOf("statuscode targets: codes or localized labels, [] terminal. See column_status.", new JsonObject { ["type"] = new JsonArray("integer", "string") })
            }), acceptString: true);

        private static JsonObject CustomApiItems(string desc, bool includeIsOptional = true)
        {
            var props = new JsonObject
            {
                ["name"] = Str("Unique name"),
                ["display_name"] = Str(),
                ["type"] = StringOrInt("Dataverse name/code"),
                ["logical_entity_name"] = Str("Entity/reference table logical name"),
            };
            if (includeIsOptional)
                props["is_optional"] = Bool();
            props["description"] = Str();
            props["action"] = StrEnum(null, ["add", "update", "remove"]);
            return ArrayOf(desc, ObjectWith("Custom API parameter or property.", props));
        }

        private static JsonObject FunctionParameters(string desc) =>
            ArrayOf(desc, ObjectWith("Function parameter.", new JsonObject
            {
                ["name"] = Str(),
                ["type"] = StrEnum("Lowercase Power Fx type", ["boolean", "datetime", "decimal", "float", "integer", "string"]),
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
                    ["action"] = ["whoami", "connections", "parse_url"]
                }),

            ["query_data"] = new(
                Required: ["mode"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["mode"] = ["fetchxml", "sql", "search", "search_status"],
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
                    ["resource"] = ["tables", "solution_components", "component_layers", "custom_controls", "dependencies", "pages", "impact", "env_diff"],
                    ["detail_level"] = ["compact", "standard", "full"]
                },
                ObjectParamName: "options",
                ObjectProperties: new()
                {
                    ["custom_only"] = Bool("tables", false),
                    ["include_intersect"] = Bool("tables", false),
                    ["names"] = Str("tables: CSV logical names"),
                    ["table_type"] = StrEnum("tables", ["standard", "virtual", "elastic", "activity"]),
                    ["include_active_layers"] = Bool("solution_components/env_diff: unmanaged layers", false),
                    ["active_layers_only"] = Bool("solution_components", false),
                    ["component_type"] = ComponentTypeFilter(),
                    ["object_id"] = Str("component_layers/dependencies: component GUID"),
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
                        ["enum"] = new JsonArray("list", "runs"),
                        ["default"] = "list",
                        ["description"] = "flows. List flows or inspect runs by flow GUID."
                    },
                    ["owner_filter"] = Str("flows"),
                    ["status_filter"] = StrEnum("flows: run status", ["succeeded", "failed", "running", "cancelled", "waiting", "paused", "skipped", "suspended"]),
                    ["minutes_ago"] = Int("flows", 1440),
                    ["include_definition"] = Bool("flows: detail by GUID", false),
                    ["include_stages"] = Bool("bpfs", false),
                    ["include_custom_actions"] = Bool("messages: include APIs too", true),
                }),

            ["inspect_diagnostics"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["audit", "plugin_traces", "system_jobs", "record_access", "poa_report", "health_check"]
                },
                ObjectParamName: "options",
                ObjectProperties: new()
                {
                    ["user_filter"] = Str("audit: display name/email"),
                    ["operation"] = StrEnum("audit: no Access/Share", ["Create", "Update", "Delete", "Activate", "Deactivate", "Assign", "Merge", "Cascade", "SetState"]),
                    ["attribute_name"] = Str("audit: logical name"),
                    ["from_date"] = Str("audit: ISO 8601"),
                    ["to_date"] = Str("audit: ISO 8601"),
                    ["type_name"] = Str("plugin_traces: class"),
                    ["message_name"] = Str("plugin_traces"),
                    ["mode"] = StrEnum("plugin_traces", ["sync", "async"]),
                    ["status"] = StrEnum("system_jobs", ["failed", "succeeded", "waiting", "in_progress", "canceled", "all"], "failed"),
                    ["operation_type"] = StrEnum("system_jobs", ["plugin", "workflow", "bulk_delete", "import", "goal_rollup", "solution", "all"]),
                    ["name_filter"] = Str("system_jobs"),
                    ["user_id"] = Str("record_access GUID"),
                    ["team_id"] = Str("record_access GUID"),
                    ["solution_name"] = Str("health_check: display/unique name"),
                    ["checks"] = StrEnumArray("health_check", ["active_layers", "missing_dependencies", "plugin_filtering", "env_vars", "audit_summary"]),
                    ["include_findings"] = Bool("health_check: false for status and counts only", true),
                    ["severity_filter"] = StrEnum("health_check", ["all", "warning", "error"], "all"),
                }),

            ["manage_schema"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["table", "column", "relationship", "key", "choice"],
                    ["action"] =
                    [
                        "upsert", "create", "update", "enable_capabilities", "virtual_events", "create_1n", "create_nn", "delete", "undo", "add_target", "remove_target", "list", "detail", "reactivate"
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
                    ["is_quick_create_enabled"] = Bool("table"),
                    ["is_audit_enabled"] = Bool("table/column create only. Existing: manage_admin audit"),
                    ["is_duplicate_detection_enabled"] = Bool("table"),
                    ["is_access_teams_enabled"] = Bool("table"),
                    ["is_document_management_enabled"] = Bool("table"),
                    ["is_onenote_integration_enabled"] = Bool("table"),
                    ["is_mail_merge_enabled"] = Bool("table"),
                    ["is_custom_help_enabled"] = Bool("table"),
                    ["custom_help_url"] = Str("table"),
                    ["is_mobile_offline_enabled"] = Bool("table"),
                    ["is_available_offline"] = Bool("table"),
                    ["is_visible_in_mobile"] = Bool("table"),
                    ["is_visible_in_mobile_client"] = Bool("table"),
                    ["is_read_only_in_mobile_client"] = Bool("table"),
                    ["is_retention_enabled"] = Bool("table: enable after creation"),
                    ["is_interaction_centric_enabled"] = Bool("table: interactive dashboards"),
                    ["enforce_state_transitions"] = Bool("table/statuscode via temporary solution import"),
                    ["status_transitions"] = ArrayOf(
                        "table update only: multiple tables in one temporary solution import",
                        new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["entity_name"] = Str("Logical/display name"),
                                ["enforce_state_transitions"] = Bool(),
                                ["update_options"] = ArrayOf(
                                    "statuscode transition rules",
                                    new JsonObject
                                    {
                                        ["type"] = "object",
                                        ["properties"] = new JsonObject
                                        {
                                            ["value"] = new JsonObject { ["type"] = new JsonArray("integer", "string"), ["description"] = "Source statuscode integer value or localized label." },
                                            ["label"] = Str("Source status if value omitted"),
                                            ["allowed_transitions"] = ArrayOf("Target codes/labels, [] terminal", new JsonObject { ["type"] = new JsonArray("integer", "string") })
                                        }
                                    })
                            }
                        }),
                    ["attribute_type"] = StrEnum("column", ["string", "memo", "integer", "bigint", "decimal", "money", "float", "boolean", "datetime", "lookup", "customer", "picklist", "multipicklist", "image", "file"]),
                    ["required_level"] = StrEnum("column", ["None", "Recommended", "ApplicationRequired"]),
                    ["max_length"] = Int("column"),
                    ["min_value"] = Prop("number", "column"),
                    ["max_value"] = Prop("number", "column"),
                    ["precision"] = Int("Column decimal places"),
                    ["format"] = StrEnum("column: see schema_tools_guide section column for formats by type", ["Text", "Email", "Url", "Phone", "TextArea", "TickerSymbol", "RichText", "None", "Duration", "TimeZone", "Language", "Locale", "DateOnly", "DateAndTime"]),
                    ["behavior"] = StrEnum("column", ["UserLocal", "DateOnly", "TimeZoneIndependent"]),
                    ["precision_source"] = IntEnum("money: 0 attribute (default), 1 org, 2 currency", [0, 1, 2]),
                    ["options"] = ChoiceOptions("Column array. Global choice: labels or value:label separated by semicolons"),
                    ["global_optionset_name"] = Str("Global choice unique name"),
                    ["lookup_target"] = Str("Target logical name"),
                    ["lookup_relationship_name"] = Str("Relationship schema name"),
                    ["true_label"] = Str(),
                    ["false_label"] = Str(),
                    ["add_options"] = ChoiceOptions("Same as options"),
                    ["update_options"] = ChoiceOptions("Column array. Global choice: Old:New separated by semicolons"),
                    ["delete_options"] = ArrayOf("column. Option values to delete.", new JsonObject { ["type"] = "integer" }, acceptString: true),
                    ["is_valid_for_advanced_find"] = Bool("column"),
                    ["is_secured"] = Bool("column"),
                    ["is_sortable"] = Bool("column"),
                    ["is_global_filter_enabled"] = Bool("Column: interactive dashboards"),
                    ["default_value"] = TypedValue("Match column type"),
                    ["formula_definition"] = Str("Clone source_table:source_column. For new formulas: formula_expression or raw_formula_definition"),
                    ["formula_source_type"] = StrEnum("column. Formula source type.", ["powerfx", "calculated", "rollup"]),
                    ["can_store_full_image"] = Bool("column"),
                    ["is_primary_image"] = Bool("Image column"),
                    ["auto_number_format"] = Str("column"),
                    ["clear_auto_number"] = Bool("column"),
                    ["auto_number_seed"] = Int("Next sequence"),
                    ["formula_expression"] = Str("Power Fx expression"),
                    ["raw_formula_definition"] = Str("Raw formula"),
                    ["calculated_definition"] = ObjectWith("Structured Calculated Column JSON ({value} or {branches:[{logic?,conditions?,is_else?,value}]}). Compiles to XAML and validates against metadata. Mutually exclusive with rollup_definition, formula_definition, formula_expression, raw_formula_definition.", new JsonObject
                    {
                        ["value"] = ObjectWith("Unconditional expression ({field}|{literal}|{fn,args?}|{op,left,right})", new JsonObject
                        {
                            ["field"] = Str("Column logical name or 1-level N:1 lookup.column"),
                            ["literal"] = TypedValue("String, number, or boolean literal"),
                            ["fn"] = Str("Built-in function (Concat, TrimLeft, TrimRight, Now, Add*, Subtract*, DiffIn*)"),
                            ["args"] = ArrayOf("Function arguments", ObjectWith("Function argument expression", new JsonObject
                            {
                                ["field"] = Str("Column or lookup.column"),
                                ["literal"] = TypedValue("Literal value"),
                                ["fn"] = Str("Nested function"),
                                ["op"] = Str("Nested arithmetic operator")
                            })),
                            ["op"] = Str("Arithmetic operator (+, -, *, /, negate)"),
                            ["left"] = ObjectWith("Left arithmetic operand", new JsonObject
                            {
                                ["field"] = Str("Column or lookup.column"),
                                ["literal"] = TypedValue("Numeric literal")
                            }),
                            ["right"] = ObjectWith("Right arithmetic operand", new JsonObject
                            {
                                ["field"] = Str("Column or lookup.column"),
                                ["literal"] = TypedValue("Numeric literal")
                            })
                        }),
                        ["branches"] = ArrayOf("Ordered IF / ELSE IF / ELSE branches", ObjectWith("Calculated branch", new JsonObject
                        {
                            ["logic"] = StrEnum("Condition combiner", ["and", "or"]),
                            ["is_else"] = Bool("Final unconditional fallback branch"),
                            ["conditions"] = ArrayOf("Branch conditions", ObjectWith("Calculated condition", new JsonObject
                            {
                                ["field"] = Str("Column logical name or 1-level N:1 lookup.column"),
                                ["operator"] = Str("equal, not_equal, greater_than, greater_equal, less_than, less_equal, contains, does_not_contain, begins_with, does_not_begin_with, ends_with, does_not_end_with, null, not_null"),
                                ["value"] = TypedValue("Comparison literal"),
                                ["value_field"] = Str("Field-vs-field comparison column")
                            })),
                            ["value"] = ObjectWith("Branch result expression ({field}|{literal}|{fn,args?}|{op,left,right})", new JsonObject
                            {
                                ["field"] = Str("Column logical name or 1-level N:1 lookup.column"),
                                ["literal"] = TypedValue("String, number, or boolean literal"),
                                ["fn"] = Str("Built-in function"),
                                ["op"] = Str("Arithmetic operator (+, -, *, /, negate)")
                            })
                        }))
                    }),
                    ["rollup_definition"] = ObjectWith("Structured Rollup Column JSON ({use_hierarchy?,hierarchy_relationship?,source_filter?,related_entity?,relationship?,related_filter?,aggregate:{function,field?}}). Compiles to XAML and validates against metadata. Mutually exclusive with calculated_definition, formula_definition, formula_expression, raw_formula_definition.", new JsonObject
                    {
                        ["use_hierarchy"] = Bool("Roll up across hierarchical child records (requires an IsHierarchical=true self-1:N relationship on the source table)", false),
                        ["hierarchy_relationship"] = Str("Optional explicit hierarchical self-1:N relationship schema name (auto-selected when omitted and use_hierarchy=true)"),
                        ["source_filter"] = ObjectWith("Optional filter on the source table ({logic?,conditions})", new JsonObject
                        {
                            ["logic"] = StrEnum("Condition combiner", ["and", "or"]),
                            ["conditions"] = ArrayOf("Source filter conditions", ObjectWith("Rollup filter condition", new JsonObject
                            {
                                ["field"] = Str("Source table column logical name"),
                                ["operator"] = Str("equal, not_equal, greater_than, greater_equal, less_than, less_equal, contains, does_not_contain, begins_with, does_not_begin_with, ends_with, does_not_end_with, null, not_null"),
                                ["value"] = TypedValue("Comparison literal (omit for null/not_null)")
                            }))
                        }),
                        ["related_entity"] = Str("Optional 1:N child table logical name (omit for self-hierarchy rollup)"),
                        ["relationship"] = Str("Optional 1:N relationship schema name (auto-selected if unambiguous)"),
                        ["related_filter"] = ObjectWith("Optional filter on the related 1:N child table ({logic?,conditions})", new JsonObject
                        {
                            ["logic"] = StrEnum("Condition combiner", ["and", "or"]),
                            ["conditions"] = ArrayOf("Related filter conditions", ObjectWith("Rollup filter condition", new JsonObject
                            {
                                ["field"] = Str("Related table column logical name"),
                                ["operator"] = Str("equal, not_equal, greater_than, greater_equal, less_than, less_equal, contains, does_not_contain, begins_with, does_not_begin_with, ends_with, does_not_end_with, null, not_null"),
                                ["value"] = TypedValue("Comparison literal (omit for null/not_null)")
                            }))
                        }),
                        ["aggregate"] = ObjectWith("Required aggregation ({function,field?})", new JsonObject
                        {
                            ["function"] = StrEnum("Aggregate function (avg/min/max accepted as aliases)", ["count", "sum", "average", "minimum", "maximum"]),
                            ["field"] = Str("Aggregated column logical name (optional for count; defaults to target table primary ID)")
                        })
                    }),
                    ["referenced_entity"] = Str("relationship"),
                    ["referencing_entity"] = Str("relationship"),
                    ["entity1"] = Str("create_nn"),
                    ["entity2"] = Str("create_nn"),
                    ["intersect_entity_name"] = Str("create_nn"),
                    ["attribute_name"] = Str("Lookup logical name"),
                    ["cascade_preset"] = StrEnum("relationship or lookup/customer create", ["Parental", "Referential", "ReferentialRestrictDelete"]),
                    ["cascade_assign"] = StrEnum("relationship or lookup/customer create", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_delete"] = StrEnum("relationship or lookup/customer create", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_merge"] = StrEnum("relationship or lookup/customer create", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_reparent"] = StrEnum("relationship or lookup/customer create", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_share"] = StrEnum("relationship or lookup/customer create", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_unshare"] = StrEnum("relationship or lookup/customer create", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["menu_behavior"] = StrEnum("relationship", ["UseCollectionName", "UseLabel", "DoNotDisplay"]),
                    ["menu_group"] = StrEnum("relationship", ["Details", "Sales", "Service", "Marketing"]),
                    ["menu_order"] = Int("relationship", 10000),
                    ["lookup_display_name"] = Str("Generated lookup label"),
                    ["is_hierarchical"] = Bool("relationship", false),
                    ["filter"] = Str("choice list. Filter by name or label."),
                    ["remove_options"] = Str("choice: CSV labels/codes"),
                    ["option_colors"] = Str("choice only: label:#RRGGBB or value:#RRGGBB separated by semicolons. Column: item color"),
                    ["on_external_created"] = Bool("virtual_events: omit to preserve"),
                    ["on_external_updated"] = Bool("virtual_events: omit to preserve"),
                    ["on_external_deleted"] = Bool("virtual_events: omit to preserve"),
                    ["has_notes"] = Bool("enable_capabilities"),
                    ["has_activities"] = Bool("enable_capabilities"),
                    ["has_feedback"] = Bool("enable_capabilities"),
                    ["change_tracking"] = Bool("enable_capabilities"),
                    ["is_bpf_enabled"] = Bool("enable_capabilities"),
                    ["is_connections_enabled"] = Bool("enable_capabilities"),
                    ["is_queues_enabled"] = Bool("enable_capabilities"),
                    ["is_sending_email_enabled"] = Bool("enable_capabilities"),
                    ["is_sla_enabled"] = Bool("enable_capabilities: irreversible SLA support"),
                    ["key_attributes"] = StrArray("key. Column logical names in the alternate key."),
                    ["backup_path"] = Str("key/choice/column undo: v2 file"),
                    ["publish"] = Bool("Batch: false then manage_admin publish once", true),
                }),

            ["manage_ui"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["form", "dialog", "dashboard", "theme", "view", "table_grid", "chart", "app", "sitemap", "offline_profile"],
                    ["action"] =
                    [
                        "list", "detail", "navigation_list", "get_roles", "set_roles", "set_order", "set_state",
                        "copy", "delete", "create", "update", "rename", "undo", "set_default", "apply_modern",
                        "clone", "publish", "share", "unshare", "bind_control", "update_control",
                        "unbind_control", "update_navigation", "add_components", "remove_components",
                        "get_settings", "set_setting", "set_settings", "reset_setting", "validate", "add_entity", "remove_entity"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["form_type"] = IntEnum("form. 2 Main, 4 Preview, 5 Mobile, 6 Quick View, 7 Quick Create, 8 Dialog, 11 Card, 12 MainInteractive. Use dashboard for dashboards.", [2, 4, 5, 6, 7, 8, 11, 12]),
                    ["include_formxml"] = Bool("Detail defaults true for form/dashboard and false for dialog. Dialog validation defaults false."),
                    ["formxml"] = Str("form/dashboard: inline"),
                    ["backup_path"] = Str("undo v2 file. View update: .fetchxml.xml"),
                    ["backup_path2"] = Str("view update undo: paired .layoutxml.xml"),
                    ["operations"] = Operations("form/app edits. App: add/update/move/remove area/group/item, set_navigation_options"),
                    ["role_ids"] = StrArray("form/app set_roles GUIDs. Empty form array: Everyone"),
                    ["is_fallback"] = Bool("form set_roles"),
                    ["form_ids"] = StrArray("form set_order (ordered) or app components: GUIDs"),
                    ["state"] = StrEnum("form/view set_state", ["active", "inactive"]),
                    ["new_name"] = Str("form/view copy or theme clone"),
                    ["description"] = Str(),
                    ["is_personal_view"] = Bool("view", false),
                    ["fetchxml"] = Str("view"),
                    ["layoutxml"] = Str("view: checked against FetchXML. Omit for auto layout preserving existing grid/cell attributes. Undo needs both paths"),
                    ["cell_updates_json"] = CellUpdates(),
                    ["include_layoutjson"] = Bool("view: include layout JSON in text", false),
                    ["include_view_definition"] = Bool("view list/detail: false for columns without XML, layout JSON or formatting", true),
                    ["user_id"] = Str("view share/unshare: one principal GUID"),
                    ["team_id"] = Str("view share/unshare: one principal GUID"),
                    ["publish"] = Bool("form/view/table_grid/chart/dashboard/app/sitemap. Batch: false then manage_admin publish once", true),
                    ["view_type"] = StrEnum("view grid selector if no id", ["public", "associated", "quick_find", "lookup", "advanced_find"]),
                    ["custom_control_name"] = Str("table_grid/view PCF. Default Microsoft.PowerApps.PowerAppsOneGrid"),
                    ["form_factors"] = ArrayOf("table_grid/view: 0 Phone, 1 Tablet, 2 Web", new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray(0, 1, 2) }),
                    ["enable_dropdown_color"] = Bool("table_grid/view: choice/status colors"),
                    ["enable_status_icons"] = Bool("table_grid/view"),
                    ["enable_type_icons"] = Bool("table_grid/view"),
                    ["enable_status_column"] = Bool("table_grid/view"),
                    ["enable_editing"] = Bool("table_grid/view"),
                    ["disable_child_items_editing"] = Bool("table_grid/view"),
                    ["enable_filtering"] = Bool("table_grid/view"),
                    ["enable_sorting"] = Bool("table_grid/view"),
                    ["enable_grouping"] = Bool("table_grid/view"),
                    ["enable_aggregation"] = Bool("table_grid/view"),
                    ["enable_column_moving"] = Bool("table_grid/view"),
                    ["enable_multiple_selection"] = Bool("table_grid/view"),
                    ["enable_range_selection"] = Bool("table_grid/view"),
                    ["enable_jump_bar"] = new JsonObject
                    {
                        ["type"] = new JsonArray("boolean", "string"),
                        ["description"] = "table_grid/view: bool or yes/auto/no"
                    },
                    ["enable_pagination"] = Bool("table_grid/view"),
                    ["navigation_types_allowed"] = StrEnum("table_grid/view", ["all", "primaryOnly", "none"]),
                    ["reflow_behavior"] = StrEnum("table_grid/view", ["Reflow", "GridOnly", "ListOnly"]),
                    ["show_avatar"] = Bool("table_grid/view"),
                    ["show_column_names_for_list_view"] = Bool("table_grid/view"),
                    ["enable_banded_rows_for_list_view"] = Bool("table_grid/view"),
                    ["number_of_list_columns"] = Int("table_grid/view"),
                    ["show_footer"] = Bool("table_grid/view"),
                    ["show_column_headers"] = Bool("table_grid/view"),
                    ["date_time_format"] = StrEnum("table_grid/view", ["longDate", "shortDate", "shortDateTime", "none"]),
                    ["date_only_format"] = StrEnum("table_grid/view", ["longDate", "shortDate", "none"]),
                    ["grid_customizer_control_full_name"] = Str("table_grid/view"),
                    ["nested_grid"] = ObjectWith("table_grid/view", new JsonObject
                    {
                        ["target_entity"] = Str("Related logical name"),
                        ["view_id"] = Str("GUID"),
                        ["relationship_name"] = Str("Schema name"),
                        ["parent_entity_reference"] = Str("Parent reference column")
                    }),
                    ["parameters"] = ObjectWith("table_grid/view: PCF string map", new JsonObject
                    {
                        ["EnableDropdownColor"] = Str("Example")
                    }),
                    ["chart_type"] = StrEnum("chart", ["Column", "Bar", "Line", "Pie", "Doughnut", "Funnel", "Area", "Bubble", "Radar", "StackedColumn", "StackedColumn100", "StackedBar", "StackedBar100", "StackedArea", "StackedArea100"]),
                    ["group_by_column"] = Str("chart: logical name"),
                    ["secondary_group_by_column"] = Str("chart: stacked/multi-category logical name"),
                    ["date_grouping"] = StrEnum("chart: group_by_column DateTime", ["day", "week", "month", "quarter", "year"]),
                    ["top_count"] = Int("chart: highest primary aggregates, excludes bottom_count", minimum: 1),
                    ["bottom_count"] = Int("chart: lowest primary aggregates, excludes top_count", minimum: 1),
                    ["series_colors"] = ArrayOf("chart: #RRGGBB array or semicolon list", Str("#RRGGBB hex color."), acceptString: true),
                    ["aggregate_column"] = Str("chart: logical name"),
                    ["aggregate_type"] = StrEnum("chart", ["count", "countcolumn", "sum", "avg", "min", "max"]),
                    ["measures"] = Str("chart: column:aggregate_type[:label[:chartType]] separated by semicolons"),
                    ["filter"] = Str("chart clauses or app get_settings name/display substring"),
                    ["presentationdescription"] = Str("chart create/update XML. Undo via backup_path"),
                    ["validate"] = Bool("chart", true),
                    ["confirmed"] = Bool("chart create", false),
                    ["app"] = Str("app fallback for id/name: GUID, unique/display name"),
                    ["display_name"] = Str("app create/update"),
                    ["unique_name"] = Str("app create"),
                    ["icon_webresource"] = Str("app: name/GUID, 'default' resets"),
                    ["welcome_page_webresource"] = Str("app: HTML name/GUID, '' or 'none' clears"),
                    ["view_ids"] = StrArray("app component GUIDs"),
                    ["dashboard_ids"] = StrArray("app component GUIDs"),
                    ["chart_ids"] = StrArray("app component GUIDs"),
                    ["page_ids"] = StrArray("app component GUIDs"),
                    ["bpf_ids"] = StrArray("app component GUIDs"),
                    ["offline_profile_ids"] = StrArray("app components: GUIDs/exact names"),
                    ["setting_name"] = Str("app: unique name"),
                    ["value"] = SettingValue("app set_setting: typed"),
                    ["settings"] = ObjectWith("app set_settings: 1-50 typed values by unique name. One backup and publish", new JsonObject
                    {
                        ["AsyncOnSave"] = SettingValue("Example key from get_settings")
                    }),
                    ["overridable_only"] = Bool("app get_settings", true),
                    ["overridden_only"] = Bool("app get_settings", false),
                    ["include_hidden"] = Bool("app get_settings", true),
                    ["max_records"] = Int("app 100, offline_profile 50, dialog 1..200"),
                    ["include_managed"] = Bool("dialog list", true),
                    ["spec"] = ObjectWith("Dialog v1 for validate, create and update. See instructions_for_dialogxml.",new()
                    {
                        ["version"]=IntEnum("Dialog version",[1]), ["unique_name"]=Str("Publisher-prefixed logical name"),
                        ["lcid"]=Int("Base language"), ["description"]=Str(), ["includes"]=StrArray("JS names"),
                        ["parameters"]=ArrayOf("Parameters",ObjectWith("Parameter",new()
                        {
                            ["name"]=Str(), ["type"]=Str(),
                            ["direction"]=StrEnum("Optional caller metadata. Dialog XML stores only name and type.", ["in", "out", "inout"], "inout")
                        })),
                        ["header"]=DialogControls(),
                        ["tabs"]=ArrayOf("Layout",ObjectWith("Tab",new()
                        {
                            ["name"]=Str(),["label"]=Str(),["header"]=DialogControls(),["footer"]=DialogControls(),["sections"]=ArrayOf("Sections",ObjectWith("Section",new()
                            { ["name"]=Str(),["label"]=Str(),["controls"]=DialogControls() }))
                        })),
                        ["footer"]=DialogControls(), ["events"]=ArrayOf("Handlers",ObjectWith("Event",new(){["name"]=Str(),["library"]=Str(),["function"]=Str(),["target"]=Str(),["args"]=StrArray("Destination tab")}))
                    }),
                    ["expected_version"] = Str("Dialog replacement preview, update, publish or undo. Use the matching version string."),
                    ["expected_digest"] = Str("Dialog publish. Use the digest from the verified draft receipt."),
                    ["include_spec"] = Bool("dialog detail", true),
                    ["continuation_token"] = Str("dialog list, same filters and connection"),
                    ["kind"] = StrEnum("dashboard: all for list", ["standard", "interactive_multi", "interactive_single", "all"], "standard"),
                    ["layout"] = StrEnum("dashboard tiles", ["2_column_regular", "3_column_regular", "3_column_overview", "4_column_overview", "focal_left"]),
                    ["tiles"] = ArrayOf("dashboard create/update",
                        ObjectWith("Dashboard tile.", new JsonObject
                        {
                            ["kind"] = StrEnum("tile: interactive_single counter", ["chart", "view", "tile", "webresource", "iframe"]),
                            ["label"] = Str(),
                            ["column"] = Int("1-based. Omit for automatic placement", minimum: 1),
                            ["rowspan"] = Int(),
                            ["control_id"] = Str(),
                            ["entity"] = Str("Logical name"),
                            ["view_id"] = Str("Backing view GUID"),
                            ["chart_id"] = Str(),
                            ["show_as_tile"] = Bool("interactive_single view counter on right", false),
                            ["rows_per_page"] = Int("View", 10),
                            ["enable_view_picker"] = Bool("Default true except chart"),
                            ["enable_chart_picker"] = Bool("Default true for chart, false for view"),
                            ["enable_quick_find"] = Bool(null, true),
                            ["webresource"] = Str("Name/path"),
                            ["url"] = Str("Iframe"),
                            ["pass_parameters"] = Bool(null, false),
                            ["border"] = Bool(),
                            ["security"] = Bool("Restrict iframe scripts", true)
                        })),
                    ["filter_by_column"] = Str("dashboard: logical name"),
                    ["timeframe"] = StrEnum("interactive dashboard", ["Today", "Yesterday", "ThisWeek", "LastWeek", "ThisMonth", "LastMonth", "MonthToDate", "ThisQuarter", "LastQuarter"]),
                    ["webresource_name"] = Str("theme apply_modern: XML name"),
                    ["font"] = Str("theme apply_modern"),
                    ["colors"] = ObjectWith("theme #RRGGBB map. See theme for modern/classic keys", new JsonObject
                    {
                        ["base_palette_color"] = Str("Modern"),
                        ["navbar_background_color"] = Str("Classic")
                    }),
                    ["app_unique_name"] = Str("theme apply_modern"),
                    ["logo_webresource"] = Str("classic theme"),
                    ["logo_tooltip"] = Str("classic theme"),
                    ["criteria"] = StrEnum("offline_profile add_entity: custom_filter needs filter_xml", ["related_only", "all_records", "other", "custom_filter"], "all_records"),
                    ["filter_xml"] = Str("offline_profile: FetchXML"),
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
                        "add_split_button", "update_split_button"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["operations"] = ArrayOf(
                        "ribbon update: see operation_contract",
                        ObjectWith("Operation parameters depend on the action.", new JsonObject
                        {
                            ["action"] = StrEnum(null, ["add_button", "update_button", "hide_button", "show_button", "uncustomise_button", "add_split_button", "update_split_button", "add_flyout_static", "update_flyout_static", "add_flyout_dynamic", "update_flyout_dynamic", "hide_flyout_item", "show_flyout_item"])
                        }),
                        acceptString: true),
                    ["ribbonxml"] = Str("ribbon update: RibbonDiffXml/path"),
                    ["publish"] = Bool("Batch: false then manage_admin publish once", true),
                    ["backup_path"] = Str("undo: v2 file"),
                    ["expected_version"] = Str("command update: appaction versionnumber guard"),
                    ["location"] = StrEnum("command", ["form", "main_grid", "sub_grid", "associated_grid", "quick_form", "global_header", "dashboard"]),
                    ["app_id"] = Str("command: app GUID"),
                    ["label"] = Str("command"),
                    ["onclick_type"] = StrEnum("command", ["none", "javascript", "formula"]),
                    ["javascript_webresource"] = Str("command"),
                    ["javascript_function"] = Str("command"),
                    ["javascript_parameters"] = ArrayOf("command: ordered CrmParameter names (PrimaryControl, SelectedControl, SelectedControlSelectedItemIds) or objects {type, value} with type string/bool/int/decimal", new JsonObject { ["description"] = "CrmParameter name or typed static parameter object." }, acceptString: true),
                    ["font_icon"] = Str("command"),
                    ["icon_webresource"] = Str("command"),
                    ["tooltip_title"] = Str("command"),
                    ["tooltip_description"] = Str("command"),
                    ["sequence"] = Int("command"),
                    ["hidden"] = Bool("command"),
                    ["app_name"] = Str("command: display/unique name"),
                    ["origin"] = StrEnum("command list", ["default", "migrated", "enhanced_migrated", "all"]),
                    ["action_type"] = StrEnum("command list", ["none", "formula", "javascript"]),
                    ["name_filter"] = Str("command list"),
                    ["include_rules"] = Bool("command", false),
                    ["include_children"] = Bool("command: flyout", false),
                    ["max_records"] = Int("command list", 50),
                    ["items"] = ArrayOf("command: flyout/split",
                        ObjectWith("Command item.", new JsonObject
                        {
                            ["label"] = Str(),
                            ["onclick_type"] = StrEnum(null, ["none", "javascript", "formula"]),
                            ["javascript_webresource"] = Str(),
                            ["javascript_function"] = Str(),
                            ["javascript_parameters"] = ArrayOf("Ordered CrmParameter names or typed static objects", new JsonObject { ["description"] = "CrmParameter name or typed static parameter object." }, acceptString: true),
                            ["sequence"] = StringOrInt("Sequence number")
                        }), acceptString: true),
                    ["flyout_command_id"] = Str("command parent GUID"),
                    ["scope"] = StrEnum("command", ["app", "table", "global"]),
                    ["uniquename"] = Str("command"),
                }),

            ["manage_logic"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["custom_api", "function", "flow", "workflow", "business_rule", "bpf"],
                    ["action"] = ["list", "detail", "create", "update", "delete", "undo", "validate", "invoke", "activate", "deactivate"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["display_name"] = Str("custom_api"),
                    ["description"] = Str("custom_api"),
                    ["binding_type"] = StrEnum("custom_api", ["Global", "Entity", "EntityCollection"]),
                    ["is_function"] = Bool("custom_api"),
                    ["is_private"] = Bool("custom_api"),
                    ["allowed_custom_processing_step_type"] = StrEnum("custom_api", ["None", "AsyncOnly", "SyncAndAsync"]),
                    ["workflow_sdk_step_enabled"] = Bool("custom_api"),
                    ["execute_privilege_name"] = Str("custom_api"),
                    ["request_parameters"] = CustomApiItems("custom_api"),
                    ["response_properties"] = CustomApiItems("custom_api", includeIsOptional: false),
                    ["include_microsoft"] = Bool("custom_api list: managed including 3rd-party", false),
                    ["status"] = StrEnum("custom_api list", ["active", "inactive", "all"], "active"),
                    ["definition_json"] = ObjectWith("function validate or business_rule validate/create/update", new JsonObject
                    {
                        ["displayName"] = Str(),
                        ["formula"] = Str("Power Fx record starting with {"),
                        ["description"] = Str(),
                        ["inputs"] = FunctionParameters("Inputs"),
                        ["outputs"] = FunctionParameters("Outputs"),
                        ["tableReferences"] = StrArray("Logical names")
                    }),
                    ["definition"] = ObjectWith("business_rule validate/create/update JSON definition. See docs://server_logic_guide section business_rule_authoring.", new JsonObject
                    {
                        ["name"] = Str("Rule name (max 100 chars; optional if top-level name is set)"),
                        ["description"] = Str(),
                        ["scope"] = StrEnum("Default 'entity'", ["entity", "all_forms", "form"], "entity"),
                        ["form"] = Str("Required when scope='form': Main form name or GUID"),
                        ["branches"] = ArrayOf("Ordered flat IF / ELSE IF / ELSE branches (no nested IF)", ObjectWith("Branch", new JsonObject
                        {
                            ["name"] = Str("Optional condition label"),
                            ["is_else"] = Bool("Last branch only; omit conditions", false),
                            ["logic"] = StrEnum("When multiple conditions", ["and", "or"], "and"),
                            ["conditions"] = ArrayOf("Condition rules", ObjectWith("Condition", new JsonObject
                            {
                                ["field"] = Str("Primary table column logical name"),
                                ["operator"] = StrEnum(null, ["equal", "not_equal", "greater_than", "greater_or_equal", "less_than", "less_or_equal", "contains", "does_not_contain", "begins_with", "does_not_begin_with", "ends_with", "does_not_end_with", "null", "not_null"]),
                                ["value"] = TypedValue("Scalar literal, option label/code, or ISO date"),
                                ["compare_field"] = Str("Another column on the same table"),
                                ["lookup"] = ObjectWith("Lookup/Customer/Owner target", new JsonObject { ["entity"] = Str(), ["id"] = Str("GUID"), ["name"] = Str("Optional display name") }),
                                ["formula"] = ObjectWith("Numeric or Date formula", new JsonObject { ["field"] = Str(), ["op"] = StrEnum(null, ["add", "subtract", "multiply", "divide"]), ["value"] = TypedValue("Numeric literal"), ["value_field"] = Str(), ["days"] = Int(), ["hours"] = Int(), ["minutes"] = Int(), ["months"] = Int(), ["years"] = Int() })
                            })),
                            ["actions"] = ArrayOf("Actions on branch", ObjectWith("Action", new JsonObject
                            {
                                ["type"] = StrEnum(null, ["lock", "unlock", "show", "hide", "set_required", "set_optional", "set_value", "clear", "set_default", "show_error", "recommendation"]),
                                ["field"] = Str("Target column logical name"),
                                ["label"] = Str("Optional Designer step label"),
                                ["value"] = TypedValue("set_value/set_default scalar literal"),
                                ["source_field"] = Str("set_value/set_default from another column"),
                                ["lookup"] = ObjectWith("Lookup/Customer/Owner target", new JsonObject { ["entity"] = Str(), ["id"] = Str("GUID"), ["name"] = Str() }),
                                ["formula"] = ObjectWith("Numeric or Date formula", new JsonObject { ["field"] = Str(), ["op"] = StrEnum(null, ["add", "subtract", "multiply", "divide"]), ["value"] = TypedValue("Numeric literal"), ["value_field"] = Str(), ["days"] = Int(), ["hours"] = Int(), ["minutes"] = Int(), ["months"] = Int(), ["years"] = Int() }),
                                ["message"] = Str("show_error text"),
                                ["title"] = Str("recommendation title"),
                                ["details"] = Str("recommendation details"),
                                ["language_code"] = Int("Default 1033", 1033),
                                ["actions"] = ArrayOf("recommendation Apply actions (set_value/clear)", ObjectWith("Apply action", new JsonObject { ["type"] = StrEnum(null, ["set_value", "clear"]), ["field"] = Str(), ["value"] = TypedValue("Value") }))
                            }))
                        }))
                    }, acceptString: true),
                    ["activate"] = Bool("business_rule create (default true) / update (default preserve previous state)"),
                    ["include_xaml"] = Bool("business_rule validate/create/update: include compiled XAML in response", false),
                    ["expected_version"] = Str("business_rule update: optional row versionnumber concurrency guard"),
                    ["arguments_json"] = ObjectWith("invoke: inputs by name", new JsonObject
                    {
                        ["inputName"] = TypedValue("Example. Use name/type from detail")
                    }),
                    ["record_id"] = Str("invoke: bound Entity GUID"),
                    ["redact_fields"] = TypedValue("custom_api invoke: true for sensitive outputs or list output names"),
                    ["max_records"] = Int("custom_api 100, function 50"),
                    ["include_managed"] = Bool("function list", false),
                    ["backup_path"] = Str("custom_api/flow/workflow/business_rule undo: v2 file"),
                }),

            ["manage_assets"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["webresource", "report"],
                    ["action"] = ["list", "detail", "create", "update", "delete", "undo", "download", "list_datasets", "validate_dataset", "add_dataset", "update_dataset", "delete_dataset"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["display_name"] = Str("webresource"),
                    ["description"] = Str(),
                    ["file_path"] = Str("Local source"),
                    ["type"] = StrEnum("webresource", ["html", "css", "js", "xml", "png", "jpg", "gif", "xap", "xsl", "ico", "svg", "resx"]),
                    ["type_filter"] = StrEnum("webresource list", ["html", "css", "js", "xml", "png", "jpg", "gif", "xap", "xsl", "ico", "svg", "resx"]),
                    ["max_records"] = Int(null, 50),
                    ["include_content"] = Bool("webresource detail", false),
                    ["include_managed"] = Bool("webresource list", false),
                    ["language"] = Str("report"),
                    ["name_filter"] = Str("report"),
                    ["dataset_name"] = Str("report: RDL dataset"),
                    ["fetchxml"] = Str("report dataset"),
                    ["entity_name"] = Str("report dataset logical name"),
                    ["output_folder"] = Str("report: local"),
                    ["prefilter"] = Bool("report", true),
                    ["force"] = Bool("report delete_dataset: delete even if referenced", false),
                    ["visibility"] = StrArray("report update: reports_area|form|list or 1|2|3"),
                    ["related_entities"] = StrArray("report update: table logical names"),
                    ["parent_report"] = Str("report update: parent report GUID, name, or filename ('' or 'none' to clear)"),
                    ["backup_path"] = Str("undo: v2 .meta.json or companion file"),
                    ["publish"] = Bool("webresource batch: false then manage_admin publish once", true),
                }),

            ["manage_data"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["record", "bulk", "file", "deleted", "demo"],
                    ["action"] =
                    [
                        "create", "read", "update", "delete", "associate", "disassociate", "add_to_solution",
                        "remove_from_solution", "list_solutions", "add_solution_component", "share", "unshare",
                        "set_state", "remove_from_access_team", "remove_from_queue", "upsert", "delete_job",
                        "async_delete", "delete_job_status", "info", "upload", "download", "list", "detail",
                        "undo", "status", "turn", "set_retention", "empty", "generate"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["fields_json"] = ObjectWith("record create/update by logical name", RowProperties(), acceptString: true),
                    ["records_json"] = ArrayOf("bulk upsert: inline XOR records_file_path",
                        ObjectWith("Row fields keyed by logical column name.", RowProperties())),
                    ["records_file_path"] = Str("bulk upsert: local .json/.csv XOR records_json"),
                    ["columns"] = Str("record read: CSV logical names"),
                    ["related_entity_name"] = Str("associate/disassociate: logical name"),
                    ["related_record_id"] = Str("associate/disassociate: GUID"),
                    ["relationship_name"] = Str("associate/disassociate: schema name"),
                    ["component_type"] = StringOrInt("add_solution_component: name/code"),
                    ["bypass_custom_logic"] = Bool("Skip plugins/workflows. SysAdmin only", false),
                    ["partition_id"] = Str("Elastic partitionId for record/bulk delete"),
                    ["user_id"] = Str("share/unshare/remove_from_access_team GUID"),
                    ["team_id"] = Str("share/unshare GUID"),
                    ["team_template_id"] = Str("remove_from_access_team GUID"),
                    ["access_rights"] = StrEnumArray("share: default Read", ["Read", "Write", "Append", "AppendTo", "Delete", "Assign", "Share"]),
                    ["state"] = StringOrInt("set_state: label/code"),
                    ["status"] = StringOrInt("set_state: reason label/code"),
                    ["key_fields"] = StrArray("bulk upsert: alternate key logical names"),
                    ["record_ids"] = StrArray("bulk delete or deleted undo: GUIDs"),
                    ["preview"] = Bool("bulk delete/delete_job", true),
                    ["fetchxml"] = Str("bulk delete_job"),
                    ["job_name"] = Str("bulk delete_job"),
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
                    ["resource"] = ["role", "field_security", "masking_rule", "env_var", "env_setting", "user_setting", "publisher", "solution", "connection_ref", "audit", "diagnostics", "team", "search_index", "publish"],
                    ["action"] =
                    [
                        "list", "detail", "create", "update", "set_permissions", "assign", "unassign", "user",
                        "effective_privileges", "compare", "delete", "copy", "undo", "clear", "set", "list_definitions", "list_timezones",
                        "list_currencies", "list_languages", "list_locales", "export",
                        "bulk_set", "bulk_copy", "list_presets", "apply_preset", "save_preset", "delete_preset", "reset_regional", "preview",
                        .. Tools.Admin.UserSettingsRequest.Actions,
                        "import", "clone_patch", "clone_solution", "add_component", "remove_component", "remove_active_layer", "bind", "unbind", "assign_column", "unassign_column", "list_bindings", "test", "status",
                        "set_org", "set_table", "set_column", "delete_record_history", "purge_logs", "cleanup",
                        "remove_members", "set_find_columns", "publish"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["role_id"] = Str("user_setting GUID, default exact scope"),
                    ["role_scope"] = StrEnum("role_name defaults to role_family", ["exact", "role_family"]),
                    ["role_membership"] = StrEnum("user_setting: default effective", ["direct", "team", "effective"]),
                    ["fetch_xml"] = Str("user_setting: systemuser, no paging/aggregate"),
                    ["all_users"] = Bool("Org-wide writes require prepare_batch"),
                    ["exclude_self"] = Bool("user_setting"),
                    ["exclude_admins"] = Bool("Org-wide defaults true. Direct/team admins"),
                    ["exclude_user_ids"] = StrArray("User GUIDs"),
                    ["include_excluded"] = Bool("list_targets: ineligible"),
                    ["include_reason"] = Bool("list_targets: exclusions"),
                    ["page"] = Int("user_setting reports/history: 1-based"),
                    ["days"] = Int("user_setting history: 30 default"),
                    ["checks"] = StrEnumArray("validate groups", Tools.Admin.UserSettingsRequest.Checks),
                    ["plan_path"] = Str("apply_batch: original planPath"),
                    ["batch_id"] = Str("batch_status/batch_detail/resume_batch: prepare_batch batchId"),
                    ["targets"] = StrArray("user_setting bulk/import/export/apply_preset/manifest undo: 100 direct, 5000 prepared"),
                    ["operation"] = StrEnum("preview. prepare_batch: bulk_set, bulk_copy, apply_preset, reset_regional, import", Tools.Admin.UserSettingsRequest.PreviewOperations),
                    ["locale_id"] = Int("reset_regional: Windows LCID, defaults to user locale"),
                    ["preset"] = Str("Preset ID. Built-ins read-only"),
                    ["profile"] = Str("import: portable profile key"),
                    ["user_mapping"] = ArrayOf("import: profile to user", ObjectWith("Profile mapping.", new JsonObject
                    {
                        ["profile"] = Str(), ["target"] = Str("Destination user GUID, email or domain name.")
                    })),
                    ["continue_on_error"] = Bool("user_setting bulk defaults false, role batch assign/unassign true", false),
                    ["max_parallelism"] = Int("role batch assign/unassign: 1-8", 1),
                    ["include_identity"] = Bool("export/list_targets: include email", false),
                    ["overwrite"] = Bool("save_preset: confirm replacement", false),
                    ["overrides"] = UserSettingFields(true),
                    ["source_user"] = Str("bulk_copy/save_preset/copy/compare: GUID/email/domain. Last two require target"),
                    ["groups"] = StrEnumArray("Defaults: timezone, regional, language, number", Tools.Admin.UserSettingsSelection.GroupNames),
                    ["setting_names"] = StrArray("Combined with groups. Excludes Send As"),
                    ["value"] = TypedValue("Typed env_var/env_setting/user_setting (with setting)"),
                    ["settings"] = UserSettingFields(false),
                    ["setting"] = Str("user_setting set with value. Keys via detail"),
                    ["sync_date_separator"] = Bool("set/bulk_set with date_format_string only"),
                    ["filter"] = Str("list_definitions name or user_setting preset/lookup: ID, code, name, LCID, GUID, city, offset"),
                    ["privileges"] = ArrayOf("role update",
                        ObjectWith("Security privilege.", new JsonObject
                        {
                            ["entity"] = Str("Table logical name"),
                            ["right"] = StrEnum(null, ["Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share", "*"]),
                            ["depth"] = StrEnum(null, ["User", "BusinessUnit", "Parent:ChildBU", "Organization", "None"])
                        }), acceptString: true),
                    ["user_id"] = Str("user_setting detail/set alias GUID/email/domain. role GUID/email. field_security/remove_members GUID"),
                    ["team_id"] = Str("GUID: role (or exact name), field_security, remove_members, user_setting"),
                    ["role_name"] = Str("user_setting selector or role new name/filter. Existing role via target"),
                    ["business_unit_id"] = Str("role/user_setting GUID"),
                    ["backup_path"] = Str("undo v2 file or bulk manifest"),
                    ["compare_role"] = Str("role compare: GUID/name"),
                    ["only_differences"] = Bool("role/user_setting compare or bulk_compare", true),
                    ["display_name"] = Str("env_var/publisher/solution"),
                    ["type"] = StrEnum("env_var", ["string", "number", "boolean", "json", "datasource", "secret"]),
                    ["default_value"] = TypedValue("Match env_var type"),
                    ["description"] = Str(),
                    ["optionset_names"] = Str("publish: CSV global choice names"),
                    ["include_ribbons"] = Bool("publish"),
                    ["dashboards"] = Str("publish: CSV GUIDs"),
                    ["webresources"] = Str("publish: CSV GUIDs/logical names"),
                    ["include_global_optionset"] = Bool("publish"),
                    ["include_sitemap"] = Bool("publish"),
                    ["appmodules"] = Str("publish: CSV GUIDs/display/unique names"),
                    ["component_id"] = Str("add_component/remove_component: object GUID"),
                    ["component_type"] = Int("remove_active_layer/add_component/remove_component code, e.g. 50 ApplicationRibbon, 70 Field Security Profile"),
                    ["add_required_components"] = Bool("add_component", false),
                    ["do_not_include_subcomponents"] = Bool("add_component. Defaults to true for Entity (component_type 1), false otherwise."),
                    ["included_component_settings_values"] = StrArray("add_component"),
                    ["unique_name"] = Str("publisher/solution create. Existing via target"),
                    ["prefix"] = Str("publisher create: immutable"),
                    ["option_value_prefix"] = Int("publisher create/update"),
                    ["max_records"] = Int("user_setting lookups default 50"),
                    ["include_microsoft"] = Bool("publisher list", false),
                    ["version"] = Str("solution create/update: four parts"),
                    ["publisher"] = Str("solution create: GUID/unique name/prefix"),
                    ["managed"] = Bool("solution export", false),
                    ["include_managed"] = Bool("solution list", false),
                    ["output_path"] = Str("solution export or new workspace JSON for user_setting export/bulk_compare/validate"),
                    ["target_version"] = Str("solution clone: four parts"),
                    ["file_path"] = Str("solution import ZIP or user_setting JSON"),
                    ["overwrite_unmanaged_customizations"] = Bool("solution import", true),
                    ["publish_workflows"] = Bool("solution import", true),
                    ["holding_solution"] = Bool("solution import", false),
                    ["async"] = Bool("solution import", false),
                    ["unbound_only"] = Bool("connection_ref list", false),
                    ["connection_id"] = Str("connection_ref bind"),
                    ["name"] = Str("field_security create/update"),
                    ["permissions"] = ArrayOf("set_permissions per column",
                        ObjectWith("Field security permissions.", new JsonObject
                        {
                            ["entity_name"] = Str("Table logical name"),
                            ["attribute_name"] = Str("Column logical name"),
                            ["can_read"] = Bool(),
                            ["can_create"] = Bool(),
                            ["can_update"] = Bool(),
                            ["can_read_unmasked"] = TypedValue("0 NotAllowed, 1 OneRecord, 3 AllRecords. Omit to preserve")
                        })),
                    ["regular_expression"] = Str("masking_rule create/update/test: .NET regex"),
                    ["masked_character"] = Str("masking_rule: one character"),
                    ["rule"] = Str("masking_rule GUID/unique name fallback for target"),
                    ["entity_name"] = Str("masking_rule bind/unbind/list_bindings: display/logical name fallback"),
                    ["attribute_name"] = Str("bind/unbind: secured logical name"),
                    ["sample_input"] = Str("masking_rule test"),
                    ["sample_inputs"] = StrArray("masking_rule test"),
                    ["is_audit_enabled"] = Bool("audit"),
                    ["is_user_access_audit_enabled"] = Bool("audit set_org"),
                    ["record_id"] = Str("delete_record_history GUID"),
                    ["older_than_days"] = Int("purge_logs/cleanup: >=1"),
                    ["before_date"] = Str("purge_logs: past ISO 8601 UTC"),
                    ["mode"] = StrEnum("purge_logs: BulkDelete or partitions by EndDate", ["bulk_delete", "partitions"], "bulk_delete"),
                    ["preview"] = Bool("purge_logs/cleanup: no submission", true),
                    ["job_name"] = Str("purge_logs/cleanup: BulkDelete"),
                    ["target_type"] = StrEnum("diagnostics cleanup", ["plugin_traces", "system_jobs", "bulk_delete_jobs", "import_files"]),
                    ["status_filter"] = StrEnum("cleanup/batch_detail", ["completed_all", "succeeded", "canceled", .. Tools.Admin.UserSettingsRequest.Statuses]),
                    ["user_ids"] = StrArray("remove_members GUIDs or role assign/unassign GUIDs/emails. Excludes user_id"),
                    ["team_ids"] = StrArray("role assign/unassign GUIDs/exact names. Excludes team_id"),
                    ["columns"] = StrArray("set_column/set_find_columns: logical names"),
                    ["add_columns"] = StrArray("set_find_columns"),
                    ["remove_columns"] = StrArray("set_find_columns"),
                    ["custom_only"] = Bool("audit/search_index status", false),
                    ["publish"] = Bool("audit/search_index", true),
                    ["enabled"] = Bool("search_index"),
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
                rowProperties["@odata.type"] = Str("Optional OData type annotation.");
                rowProperties["Target"] = ObjectWith(
                    "Virtual table entity payload for OnExternalCreated, OnExternalUpdated, or OnExternalDeleted.",
                    new JsonObject
                    {
                        ["@odata.type"] = Str("OData type, e.g. 'Microsoft.Dynamics.CRM.<virtual_table_logical_name>'."),
                        ["odata_type"] = Str("Optional alias for '@odata.type' when an MCP client strips '@' property keys.")
                    });
                properties["body"] = ObjectWith(Tools.ExecuteWebApiTool.BodyDescription, rowProperties);
                properties["headers"] = ObjectWith("Extra HTTP headers: accepts a JSON object (e.g. {\"Prefer\":\"return=representation\"}) or serialized JSON. Default empty.", new JsonObject
                {
                    ["Prefer"] = Str("OData preference, for example return=representation."),
                    ["If-Match"] = Str("ETag precondition for an update or delete."),
                    ["If-None-Match"] = Str("ETag precondition for a conditional request.")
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
