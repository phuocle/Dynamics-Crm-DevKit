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

        private static JsonObject DialogControls() => ArrayOf(null, ObjectWith(null, new()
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
                ["bindings"]=ArrayOf(null,ObjectWith(null,new(){["property"]=Str(),["target"]=Str()}))
            }),
            ["view"]=ObjectWith(null,new(){["entity"]=Str(),["default_view"]=Str(),["available_views"]=StrArray()}),
            ["visualization"]=Str(),["resource"]=Str(),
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
                ["state"] = Int("Status state"),
                ["color"] = Str("#RRGGBB"),
                ["allowed_transitions"] = ArrayOf("statuscode targets; [] terminal", new JsonObject { ["type"] = new JsonArray("integer", "string") })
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
                    ["include_relationships"] = Bool("tables detail: false omits relationships", true),
                    ["include_raw_formula"] = Bool("tables detail full: false omits rawFormulaDefinition", true),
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
                    ["max_length"] = Int("column"),
                    ["min_value"] = Prop("number", "column"),
                    ["max_value"] = Prop("number", "column"),
                    ["precision"] = Int("column"),
                    ["format"] = StrEnum("column: see docs", ["Text", "Email", "Url", "Phone", "TextArea", "TickerSymbol", "RichText", "None", "Duration", "TimeZone", "Language", "Locale", "DateOnly", "DateAndTime"]),
                    ["behavior"] = StrEnum("column", ["UserLocal", "DateOnly", "TimeZoneIndependent"]),
                    ["precision_source"] = IntEnum("money: 0 attr, 1 org, 2 currency", [0, 1, 2]),
                    ["options"] = ChoiceOptions("column array or choice semicolon list"),
                    ["global_optionset_name"] = Str("choice unique name"),
                    ["lookup_target"] = Str("target logical name"),
                    ["lookup_relationship_name"] = Str("rel schema name"),
                    ["true_label"] = Str(),
                    ["false_label"] = Str(),
                    ["add_options"] = ChoiceOptions("same as options"),
                    ["update_options"] = ChoiceOptions("column array or choice Old:New;..."),
                    ["delete_options"] = ArrayOf("column option codes", new JsonObject { ["type"] = "integer" }, acceptString: true),
                    ["is_valid_for_advanced_find"] = Bool("column"),
                    ["is_secured"] = Bool("column"),
                    ["is_sortable"] = Bool("column"),
                    ["is_global_filter_enabled"] = Bool("column"),
                    ["default_value"] = TypedValue("column default"),
                    ["formula_definition"] = Str("clone source_table:source_column"),
                    ["formula_source_type"] = StrEnum("column", ["powerfx", "calculated", "rollup"]),
                    ["can_store_full_image"] = Bool("column"),
                    ["is_primary_image"] = Bool("image"),
                    ["auto_number_format"] = Str("column"),
                    ["clear_auto_number"] = Bool("column"),
                    ["auto_number_seed"] = Int("next sequence"),
                    ["formula_expression"] = Str("Power Fx"),
                    ["raw_formula_definition"] = Str("raw XAML"),
                    ["calculated_definition"] = ObjectWith("Calculated Column JSON ({value}|{branches}); see column_formula", new JsonObject
                    {
                        ["value"] = ObjectWith(null, new JsonObject
                        {
                            ["field"] = Str(),
                            ["literal"] = TypedValue("literal"),
                            ["fn"] = Str(),
                            ["args"] = ArrayOf(null, ObjectWith(null, new JsonObject
                            {
                                ["field"] = Str(),
                                ["literal"] = TypedValue("literal"),
                                ["fn"] = Str(),
                                ["op"] = Str()
                            })),
                            ["op"] = Str(),
                            ["left"] = ObjectWith(null, new JsonObject
                            {
                                ["field"] = Str(),
                                ["literal"] = TypedValue("literal")
                            }),
                            ["right"] = ObjectWith(null, new JsonObject
                            {
                                ["field"] = Str(),
                                ["literal"] = TypedValue("literal")
                            })
                        }),
                        ["branches"] = ArrayOf(null, ObjectWith(null, new JsonObject
                        {
                            ["logic"] = StrEnum(null, ["and", "or"]),
                            ["is_else"] = Bool(),
                            ["conditions"] = ArrayOf(null, ObjectWith(null, new JsonObject
                            {
                                ["field"] = Str(),
                                ["operator"] = Str(),
                                ["value"] = TypedValue("literal"),
                                ["value_field"] = Str()
                            })),
                            ["value"] = ObjectWith(null, new JsonObject
                            {
                                ["field"] = Str(),
                                ["literal"] = TypedValue("literal"),
                                ["fn"] = Str(),
                                ["op"] = Str()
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
                    ["attribute_name"] = Str("lookup logical name"),
                    ["cascade_preset"] = StrEnum("rel/lookup", ["Parental", "Referential", "ReferentialRestrictDelete"]),
                    ["cascade_assign"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_delete"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_merge"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_reparent"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_share"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_unshare"] = StrEnum("rel/lookup", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["menu_behavior"] = StrEnum("relationship", ["UseCollectionName", "UseLabel", "DoNotDisplay"]),
                    ["menu_group"] = StrEnum("relationship", ["Details", "Sales", "Service", "Marketing"]),
                    ["menu_order"] = Int("relationship", 10000),
                    ["lookup_display_name"] = Str("lookup label"),
                    ["is_hierarchical"] = Bool("relationship", false),
                    ["filter"] = Str("choice list"),
                    ["remove_options"] = Str("choice CSV"),
                    ["option_colors"] = Str("choice only: label/value:#RRGGBB;... (column: item color)"),
                    ["on_external_created"] = Bool("virtual_events"),
                    ["on_external_updated"] = Bool("virtual_events"),
                    ["on_external_deleted"] = Bool("virtual_events"),
                    ["has_notes"] = Bool("capability"),
                    ["has_activities"] = Bool("capability"),
                    ["has_feedback"] = Bool("capability"),
                    ["change_tracking"] = Bool("capability"),
                    ["is_bpf_enabled"] = Bool("capability"),
                    ["is_connections_enabled"] = Bool("capability"),
                    ["is_queues_enabled"] = Bool("capability"),
                    ["is_sending_email_enabled"] = Bool("capability"),
                    ["is_sla_enabled"] = Bool("capability"),
                    ["key_attributes"] = StrArray("key columns"),
                    ["backup_path"] = Str("undo v2 file"),
                    ["publish"] = Bool("false to batch publish", true),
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
                    ["form_type"] = IntEnum("form: 2 Main, 6 QV, 7 QC, 8 Dialog, 11 Card, 12 MainInt", [2, 4, 5, 6, 7, 8, 11, 12]),
                    ["include_formxml"] = Bool("form/dashboard default true, dialog false"),
                    ["formxml"] = Str("form/dashboard XML"),
                    ["backup_path"] = Str("undo v2 or .fetchxml.xml"),
                    ["backup_path2"] = Str("view undo: .layoutxml.xml"),
                    ["operations"] = Operations("form/app edit ops"),
                    ["role_ids"] = StrArray("form/app role GUIDs"),
                    ["is_fallback"] = Bool("form set_roles"),
                    ["form_ids"] = StrArray("form/app GUIDs"),
                    ["state"] = StrEnum("form/view", ["active", "inactive"]),
                    ["new_name"] = Str("copy/clone name"),
                    ["description"] = Str(),
                    ["is_personal_view"] = Bool("view", false),
                    ["fetchxml"] = Str("view"),
                    ["layoutxml"] = Str("view LayoutXML (omit for auto)"),
                    ["cell_updates_json"] = CellUpdates(),
                    ["include_layoutjson"] = Bool("view layout JSON", false),
                    ["include_view_definition"] = Bool("view: false omits XML/layout", true),
                    ["user_id"] = Str("view share GUID"),
                    ["team_id"] = Str("view share GUID"),
                    ["publish"] = Bool("false to batch publish", true),
                    ["view_type"] = StrEnum("view grid selector", ["public", "associated", "quick_find", "lookup", "advanced_find"]),
                    ["custom_control_name"] = Str("grid PCF name"),
                    ["form_factors"] = ArrayOf("grid: 0 Phone, 1 Tablet, 2 Web", new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray(0, 1, 2) }),
                    ["enable_dropdown_color"] = Bool("grid"),
                    ["enable_status_icons"] = Bool("grid"),
                    ["enable_type_icons"] = Bool("grid"),
                    ["enable_status_column"] = Bool("grid"),
                    ["enable_editing"] = Bool("grid"),
                    ["disable_child_items_editing"] = Bool("grid"),
                    ["enable_filtering"] = Bool("grid"),
                    ["enable_sorting"] = Bool("grid"),
                    ["enable_grouping"] = Bool("grid"),
                    ["enable_aggregation"] = Bool("grid"),
                    ["enable_column_moving"] = Bool("grid"),
                    ["enable_multiple_selection"] = Bool("grid"),
                    ["enable_range_selection"] = Bool("grid"),
                    ["enable_jump_bar"] = new JsonObject
                    {
                        ["type"] = new JsonArray("boolean", "string"),
                        ["description"] = "grid: bool|yes|auto|no"
                    },
                    ["enable_pagination"] = Bool("grid"),
                    ["navigation_types_allowed"] = StrEnum("grid", ["all", "primaryOnly", "none"]),
                    ["reflow_behavior"] = StrEnum("grid", ["Reflow", "GridOnly", "ListOnly"]),
                    ["show_avatar"] = Bool("grid"),
                    ["show_column_names_for_list_view"] = Bool("grid"),
                    ["enable_banded_rows_for_list_view"] = Bool("grid"),
                    ["number_of_list_columns"] = Int("grid"),
                    ["show_footer"] = Bool("grid"),
                    ["show_column_headers"] = Bool("grid"),
                    ["date_time_format"] = StrEnum("grid", ["longDate", "shortDate", "shortDateTime", "none"]),
                    ["date_only_format"] = StrEnum("grid", ["longDate", "shortDate", "none"]),
                    ["grid_customizer_control_full_name"] = Str("grid"),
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
                            ["name"]=Str(),["label"]=Str(),["header"]=DialogControls(),["footer"]=DialogControls(),["sections"]=ArrayOf(null,ObjectWith(null,new()
                            { ["name"]=Str(),["label"]=Str(),["controls"]=DialogControls() }))
                        })),
                        ["footer"]=DialogControls(), ["events"]=ArrayOf(null,ObjectWith(null,new(){["name"]=Str(),["library"]=Str(),["function"]=Str(),["target"]=Str(),["args"]=StrArray()}))
                    }),
                    ["expected_version"] = Str("dialog version guard"),
                    ["expected_digest"] = Str("dialog publish digest"),
                    ["include_spec"] = Bool("dialog detail", true),
                    ["continuation_token"] = Str("dialog list"),
                    ["kind"] = StrEnum("dashboard", ["standard", "interactive_multi", "interactive_single", "all"], "standard"),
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
                    ["logo_webresource"] = Str("theme"),
                    ["logo_tooltip"] = Str("theme"),
                    ["criteria"] = StrEnum("offline_profile", ["related_only", "all_records", "other", "custom_filter"], "all_records"),
                    ["filter_xml"] = Str("offline_profile FetchXML"),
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
                    ["definition_json"] = ObjectWith("function/business_rule JSON", new JsonObject
                    {
                        ["displayName"] = Str(),
                        ["formula"] = Str("Power Fx {..}"),
                        ["description"] = Str(),
                        ["inputs"] = FunctionParameters("Inputs"),
                        ["outputs"] = FunctionParameters("Outputs"),
                        ["tableReferences"] = StrArray()
                    }),
                    ["definition"] = ObjectWith("business_rule JSON; see business_rule_authoring", new JsonObject
                    {
                        ["name"] = Str(),
                        ["description"] = Str(),
                        ["scope"] = StrEnum(null, ["entity", "all_forms", "form"], "entity"),
                        ["form"] = Str("scope='form' name/GUID"),
                        ["branches"] = ArrayOf(null, ObjectWith(null, new JsonObject
                        {
                            ["name"] = Str(),
                            ["is_else"] = Bool(null, false),
                            ["logic"] = StrEnum(null, ["and", "or"], "and"),
                            ["conditions"] = ArrayOf(null, ObjectWith(null, new JsonObject
                            {
                                ["field"] = Str(),
                                ["operator"] = StrEnum(null, ["equal", "not_equal", "greater_than", "greater_or_equal", "less_than", "less_or_equal", "contains", "does_not_contain", "begins_with", "does_not_begin_with", "ends_with", "does_not_end_with", "null", "not_null"]),
                                ["value"] = TypedValue("literal"),
                                ["compare_field"] = Str(),
                                ["lookup"] = ObjectWith(null, new JsonObject { ["entity"] = Str(), ["id"] = Str(), ["name"] = Str() }),
                                ["formula"] = ObjectWith(null, new JsonObject { ["field"] = Str(), ["op"] = StrEnum(null, ["add", "subtract", "multiply", "divide"]), ["value"] = TypedValue("number"), ["value_field"] = Str(), ["days"] = Int(), ["hours"] = Int(), ["minutes"] = Int(), ["months"] = Int(), ["years"] = Int() })
                            })),
                            ["actions"] = ArrayOf(null, ObjectWith(null, new JsonObject
                            {
                                ["type"] = StrEnum(null, ["lock", "unlock", "show", "hide", "set_required", "set_optional", "set_value", "clear", "set_default", "show_error", "recommendation"]),
                                ["field"] = Str(),
                                ["label"] = Str(),
                                ["value"] = TypedValue("literal"),
                                ["source_field"] = Str(),
                                ["lookup"] = ObjectWith(null, new JsonObject { ["entity"] = Str(), ["id"] = Str(), ["name"] = Str() }),
                                ["formula"] = ObjectWith(null, new JsonObject { ["field"] = Str(), ["op"] = StrEnum(null, ["add", "subtract", "multiply", "divide"]), ["value"] = TypedValue("number"), ["value_field"] = Str(), ["days"] = Int(), ["hours"] = Int(), ["minutes"] = Int(), ["months"] = Int(), ["years"] = Int() }),
                                ["message"] = Str(),
                                ["title"] = Str(),
                                ["details"] = Str(),
                                ["language_code"] = Int(null, 1033),
                                ["actions"] = ArrayOf(null, ObjectWith(null, new JsonObject { ["type"] = StrEnum(null, ["set_value", "clear"]), ["field"] = Str(), ["value"] = TypedValue("value") }))
                            }))
                        }))
                    }, acceptString: true),
                    ["activate"] = Bool("business_rule"),
                    ["include_xaml"] = Bool("business_rule XAML", false),
                    ["expected_version"] = Str("business_rule version guard"),
                    ["arguments_json"] = ObjectWith("invoke inputs", new JsonObject
                    {
                        ["inputName"] = TypedValue("Input value")
                    }),
                    ["record_id"] = Str("invoke GUID"),
                    ["redact_fields"] = TypedValue("custom_api invoke: bool or output names"),
                    ["max_records"] = Int("custom_api/function"),
                    ["include_managed"] = Bool("function list", false),
                    ["backup_path"] = Str("undo v2 file"),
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
                    ["role_id"] = Str("user_setting GUID"),
                    ["role_scope"] = StrEnum("user_setting", ["exact", "role_family"]),
                    ["role_membership"] = StrEnum("user_setting", ["direct", "team", "effective"]),
                    ["fetch_xml"] = Str("user_setting FetchXML"),
                    ["all_users"] = Bool("use prepare_batch"),
                    ["exclude_self"] = Bool("user_setting"),
                    ["exclude_admins"] = Bool("user_setting"),
                    ["exclude_user_ids"] = StrArray("user GUIDs"),
                    ["include_excluded"] = Bool("list_targets"),
                    ["include_reason"] = Bool("list_targets"),
                    ["page"] = Int("1-based"),
                    ["days"] = Int("history"),
                    ["checks"] = StrEnumArray("validate", Tools.Admin.UserSettingsRequest.Checks),
                    ["plan_path"] = Str("apply_batch"),
                    ["batch_id"] = Str("batch_*"),
                    ["targets"] = StrArray("user_setting targets"),
                    ["operation"] = StrEnum("preview/prepare_batch", Tools.Admin.UserSettingsRequest.PreviewOperations),
                    ["locale_id"] = Int("reset_regional LCID"),
                    ["preset"] = Str("preset ID"),
                    ["profile"] = Str("import profile"),
                    ["user_mapping"] = ArrayOf("import mapping", ObjectWith(null, new JsonObject
                    {
                        ["profile"] = Str(), ["target"] = Str()
                    })),
                    ["continue_on_error"] = Bool("bulk/batch", false),
                    ["max_parallelism"] = Int("role batch 1-8", 1),
                    ["include_identity"] = Bool("export/list_targets", false),
                    ["overwrite"] = Bool("save_preset", false),
                    ["overrides"] = UserSettingFields(true),
                    ["source_user"] = Str("user_setting source"),
                    ["groups"] = StrEnumArray("user_setting groups", Tools.Admin.UserSettingsSelection.GroupNames),
                    ["setting_names"] = StrArray("user_setting keys"),
                    ["value"] = TypedValue("env_var/env_setting/user_setting"),
                    ["settings"] = UserSettingFields(false),
                    ["setting"] = Str("user_setting key"),
                    ["sync_date_separator"] = Bool("with date_format_string"),
                    ["filter"] = Str("env_setting/user_setting filter"),
                    ["privileges"] = ArrayOf("role update",
                        ObjectWith(null, new JsonObject
                        {
                            ["entity"] = Str(),
                            ["right"] = StrEnum(null, ["Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share", "*"]),
                            ["depth"] = StrEnum(null, ["User", "BusinessUnit", "Parent:ChildBU", "Organization", "None"])
                        }), acceptString: true),
                    ["user_id"] = Str("user GUID/email"),
                    ["team_id"] = Str("team GUID/name"),
                    ["role_name"] = Str("role/user_setting"),
                    ["business_unit_id"] = Str("BU GUID"),
                    ["backup_path"] = Str("undo v2/manifest"),
                    ["compare_role"] = Str("role compare"),
                    ["only_differences"] = Bool("compare", true),
                    ["display_name"] = Str("env_var/publisher/solution"),
                    ["type"] = StrEnum("env_var", ["string", "number", "boolean", "json", "datasource", "secret"]),
                    ["default_value"] = TypedValue("env_var default"),
                    ["description"] = Str(),
                    ["optionset_names"] = Str("publish CSV"),
                    ["include_ribbons"] = Bool("publish"),
                    ["dashboards"] = Str("publish CSV"),
                    ["webresources"] = Str("publish CSV"),
                    ["include_global_optionset"] = Bool("publish"),
                    ["include_sitemap"] = Bool("publish"),
                    ["appmodules"] = Str("publish CSV"),
                    ["component_id"] = Str("component GUID"),
                    ["component_type"] = Int("component code"),
                    ["add_required_components"] = Bool("add_component", false),
                    ["do_not_include_subcomponents"] = Bool("add_component: true for component_type 1, else false"),
                    ["included_component_settings_values"] = StrArray("add_component"),
                    ["unique_name"] = Str("publisher/solution"),
                    ["prefix"] = Str("publisher"),
                    ["option_value_prefix"] = Int("publisher"),
                    ["max_records"] = Int("list limit"),
                    ["include_microsoft"] = Bool("publisher list", false),
                    ["version"] = Str("solution x.x.x.x"),
                    ["publisher"] = Str("solution create"),
                    ["managed"] = Bool("solution export", false),
                    ["include_managed"] = Bool("solution list", false),
                    ["output_path"] = Str("export/report path"),
                    ["target_version"] = Str("solution clone"),
                    ["file_path"] = Str("import path"),
                    ["overwrite_unmanaged_customizations"] = Bool("solution import", true),
                    ["publish_workflows"] = Bool("solution import", true),
                    ["holding_solution"] = Bool("solution import", false),
                    ["async"] = Bool("solution import", false),
                    ["unbound_only"] = Bool("connection_ref", false),
                    ["connection_id"] = Str("connection_ref bind"),
                    ["name"] = Str("field_security"),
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
                    ["regular_expression"] = Str("masking_rule regex"),
                    ["masked_character"] = Str("masking_rule char"),
                    ["rule"] = Str("masking_rule fallback"),
                    ["entity_name"] = Str("masking_rule table"),
                    ["attribute_name"] = Str("masking_rule column"),
                    ["sample_input"] = Str("masking_rule test"),
                    ["sample_inputs"] = StrArray("masking_rule test"),
                    ["is_audit_enabled"] = Bool("audit"),
                    ["is_user_access_audit_enabled"] = Bool("audit set_org"),
                    ["record_id"] = Str("delete_record_history GUID"),
                    ["older_than_days"] = Int("purge/cleanup >=1"),
                    ["before_date"] = Str("purge_logs ISO UTC"),
                    ["mode"] = StrEnum("purge_logs", ["bulk_delete", "partitions"], "bulk_delete"),
                    ["preview"] = Bool("purge/cleanup", true),
                    ["job_name"] = Str("purge/cleanup"),
                    ["target_type"] = StrEnum("diagnostics cleanup", ["plugin_traces", "system_jobs", "bulk_delete_jobs", "import_files"]),
                    ["status_filter"] = StrEnum("cleanup/batch_detail", ["completed_all", "succeeded", "canceled", .. Tools.Admin.UserSettingsRequest.Statuses]),
                    ["user_ids"] = StrArray("role/remove_members"),
                    ["team_ids"] = StrArray("role batch"),
                    ["columns"] = StrArray("audit/search_index"),
                    ["add_columns"] = StrArray("set_find_columns"),
                    ["remove_columns"] = StrArray("set_find_columns"),
                    ["custom_only"] = Bool("audit/search_index", false),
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
