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

        private static JsonObject Str(string desc, string? defaultValue = null) => Prop("string", desc, defaultValue);
        private static JsonObject StrEnum(string desc, string[] values, string? defaultValue = null)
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
        private static JsonObject Bool(string desc, bool? defaultValue = null) => Prop("boolean", desc, defaultValue);
        private static JsonObject Int(string desc, int? defaultValue = null, int? minimum = null)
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
                ? "apply_preset overrides (map of user_setting keys to typed values; Send As excluded)."
                : "user_setting set, bulk_set or save_preset (map of user_setting keys to typed values; Send As only on set; do not combine with setting/value). Call detail or read_instruction for valid keys.";
            var schema = ObjectWith(desc, new JsonObject
            {
                ["time_zone"] = StringOrInt("Example user_setting key (code, standard name, city or UTC offset).")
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

        private static JsonObject Prop(string type, string desc, object? defaultValue = null)
        {
            var obj = new JsonObject { ["type"] = type, ["description"] = desc };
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
                ["action"] = Str("Operation to perform.")
            }), acceptString: true);

        private static JsonObject CellUpdates() =>
            ArrayOf("view create/update. Patch cells in an existing, custom, or auto-generated LayoutXML grid.", ObjectWith("Layout cell patch.", new JsonObject
            {
                ["cell_name"] = Str("Name of the cell to patch."),
                ["set_attributes"] = ObjectWith("Attributes to set.", new JsonObject
                {
                    ["width"] = Str("Example width in pixels, encoded as XML attribute text."),
                    ["imageproviderwebresource"] = Str("Icon provider web resource."),
                    ["imageproviderfunctionname"] = Str("Icon provider function.")
                }),
                ["remove_attributes"] = StrArray("Attribute names to remove.")
            }), acceptString: true);

        private static JsonObject ChoiceOptions(string desc) =>
            ArrayOf(desc, ObjectWith("Choice option.", new JsonObject
            {
                ["label"] = Str("Option label."),
                ["value"] = Int("Numeric option value."),
                ["state"] = Int("Linked state code for a Status Reason option."),
                ["color"] = Str("Optional hex color (#RRGGBB) for column choice or statuscode options."),
                ["allowed_transitions"] = ArrayOf("Optional target statuscode values or localized labels allowed from this status (statuscode only; [] for terminal status). Labels resolve via UserLocalizedLabel -> org base language -> any localized label.", new JsonObject { ["type"] = new JsonArray("integer", "string") })
            }), acceptString: true);

        private static JsonObject CustomApiItems(string desc, bool includeIsOptional = true)
        {
            var props = new JsonObject
            {
                ["name"] = Str("Unique name."),
                ["display_name"] = Str("Display label."),
                ["type"] = StringOrInt("Dataverse type name or code."),
                ["logical_entity_name"] = Str("Logical name for an entity reference or entity value."),
            };
            if (includeIsOptional)
                props["is_optional"] = Bool("Whether a request parameter is optional.");
            props["description"] = Str("Description.");
            props["action"] = StrEnum("Change to make to an existing item.", ["add", "update", "remove"]);
            return ArrayOf(desc, ObjectWith("Custom API parameter or property.", props));
        }

        private static JsonObject FunctionParameters(string desc) =>
            ArrayOf(desc, ObjectWith("Function parameter.", new JsonObject
            {
                ["name"] = Str("Parameter name."),
                ["type"] = StrEnum("Declared Power Fx parameter type (MUST be lowercase).", ["boolean", "datetime", "decimal", "float", "integer", "string"]),
                ["description"] = Str("Description.")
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
                    ["custom_only"] = Bool("tables. Include only custom tables.", false),
                    ["include_intersect"] = Bool("tables. Include many-to-many intersect tables.", false),
                    ["names"] = Str("tables. Comma-separated table logical names."),
                    ["table_type"] = StrEnum("tables. Filter by table type.", ["standard", "virtual", "elastic", "activity"]),
                    ["include_active_layers"] = Bool("solution_components or env_diff. Inspect unmanaged active layers.", false),
                    ["active_layers_only"] = Bool("solution_components. Return only components with an active layer.", false),
                    ["component_type"] = ComponentTypeFilter(),
                    ["object_id"] = Str("component_layers or dependencies. Component GUID."),
                    ["mode"] = StrEnum("dependencies. Dependency inspection mode.", ["for_delete", "dependent", "required"], "for_delete"),
                    ["name_match"] = StrEnum("custom_controls. How to match a PCF control name.", ["contains", "prefix", "exact"], "contains"),
                    ["kind"] = StrEnum("custom_controls ('field'|'dataset') or pages ('all'|'custom_page'|'generative_page'|'canvas_app'). Filter by control or page kind.", ["field", "dataset", "all", "custom_page", "generative_page", "canvas_app"]),
                    ["data_type"] = Str("custom_controls. Filter by supported column type."),
                    ["solution_name"] = Str("pages. Solution display or unique name."),
                    ["include_sdk_dependencies"] = Bool("impact. Include Dataverse SDK dependencies.", true),
                    ["include_forms"] = Bool("impact. Include form references.", true),
                    ["include_views"] = Bool("impact. Include view references.", true),
                    ["include_formulas"] = Bool("impact. Include formula references.", true),
                    ["include_plugins"] = Bool("impact. Include plug-in step references.", true),
                    ["include_workflows"] = Bool("impact. Include workflow references.", true),
                    ["max_items_per_category"] = Int("impact. Limit results per category.", 50),
                    ["compare_env"] = Str("env_diff. Destination environment group ID or alias."),
                    ["scope"] = StrEnum("env_diff. Comparison scope.", ["solution", "table", "env_vars", "roles"], "solution"),
                    ["target"] = Str("env_diff. Solution, table, or role selector for the selected scope."),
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
                    ["message_name"] = Str("plugins. Filter steps by SDK message name."),
                    ["type_name"] = Str("plugins. Filter by plug-in class name."),
                    ["stage"] = StrEnum("plugins. Filter by pipeline stage name.", ["prevalidation", "preoperation", "postoperation", "mainoperation"]),
                    ["mode"] = StrEnum("plugins: 'sync' or 'async'; workflows: 'background' or 'realtime'.", ["sync", "async", "background", "realtime"]),
                    ["active_only"] = Bool("plugins. Include only active steps.", true),
                    ["include_images"] = Bool("plugins. Include step images.", true),
                    ["include_config"] = Bool("plugins. Include step configuration.", false),
                    ["download"] = Bool("plugins. Download an assembly or package.", false),
                    ["package_id"] = Str("plugins. Package GUID."),
                    ["package_name"] = Str("plugins. Package name."),
                    ["trigger_field"] = Str("workflows. Filter by the triggering column logical name."),
                    ["action"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("list", "runs"),
                        ["default"] = "list",
                        ["description"] = "flows. List flows or inspect runs by flow GUID."
                    },
                    ["owner_filter"] = Str("flows. Filter by owner."),
                    ["status_filter"] = StrEnum("flows. Filter runs by status (note double 'l' in 'cancelled').", ["succeeded", "failed", "running", "cancelled", "waiting", "paused", "skipped", "suspended"]),
                    ["minutes_ago"] = Int("flows. Run lookback in minutes.", 1440),
                    ["include_definition"] = Bool("flows. Include the full definition for detail by GUID.", false),
                    ["include_stages"] = Bool("bpfs. Include process stage details.", false),
                    ["include_custom_actions"] = Bool("messages. Include custom actions and APIs.", true),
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
                    ["user_filter"] = Str("audit. Filter by user display name or email."),
                    ["operation"] = StrEnum("audit. Filter by operation (Access/Share not supported).", ["Create", "Update", "Delete", "Activate", "Deactivate", "Assign", "Merge", "Cascade", "SetState"]),
                    ["attribute_name"] = Str("audit. Filter by column logical name."),
                    ["from_date"] = Str("audit. ISO 8601 start date."),
                    ["to_date"] = Str("audit. ISO 8601 end date."),
                    ["type_name"] = Str("plugin_traces. Filter by plug-in class name."),
                    ["message_name"] = Str("plugin_traces. Filter by SDK message name."),
                    ["mode"] = StrEnum("plugin_traces. Filter synchronous or asynchronous execution.", ["sync", "async"]),
                    ["status"] = StrEnum("system_jobs. Filter by job status (note single 'l' in 'canceled').", ["failed", "succeeded", "waiting", "in_progress", "canceled", "all"], "failed"),
                    ["operation_type"] = StrEnum("system_jobs. Filter by operation type.", ["plugin", "workflow", "bulk_delete", "import", "goal_rollup", "solution", "all"]),
                    ["name_filter"] = Str("system_jobs. Filter by job name."),
                    ["user_id"] = Str("record_access. User GUID."),
                    ["team_id"] = Str("record_access. Team GUID."),
                    ["solution_name"] = Str("health_check. Solution display or unique name."),
                    ["checks"] = StrEnumArray("health_check. Check names to run.", ["active_layers", "missing_dependencies", "plugin_filtering", "env_vars", "audit_summary"]),
                    ["severity_filter"] = StrEnum("health_check. Filter findings by severity.", ["all", "warning", "error"], "all"),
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
                    ["display_name"] = Str("Display label for a table, column, key, or global choice."),
                    ["display_collection_name"] = Str("table. Plural display label."),
                    ["description"] = Str("Table, column, or choice description."),
                    ["primary_attribute_name"] = Str("table. Primary column logical name."),
                    ["primary_attribute_display_name"] = Str("table. Primary column display label."),
                    ["primary_attribute_max_length"] = Int("table. Primary text column maximum length."),
                    ["primary_attribute_schema_name"] = Str("table. Primary column schema name."),
                    ["ownership_type"] = StrEnum("table. Record ownership model (Virtual tables require Organization).", ["User", "Organization"], "User"),
                    ["table_type"] = StrEnum("table. Dataverse table type.", ["Standard", "Elastic", "Activity", "Virtual"], "Standard"),
                    ["data_provider_id"] = Str("table (Virtual). EntityDataProvider GUID (EntityMetadata.DataProviderId)."),
                    ["data_source_id"] = Str("table (Virtual). Optional EntityDataSource GUID (EntityMetadata.DataSourceId)."),
                    ["external_name"] = Str("table or column (Virtual). External entity or column name in the data source (EntityMetadata.ExternalName / AttributeMetadata.ExternalName)."),
                    ["external_collection_name"] = Str("table (Virtual). External entity set / collection name in the data source (EntityMetadata.ExternalCollectionName)."),
                    ["primary_id_external_name"] = Str("table (Virtual, create only). ExternalName for the auto-created primary key (<logicalname>id) column."),
                    ["primary_attribute_external_name"] = Str("table (Virtual, create only). ExternalName for the primary name column."),
                    ["schema_name"] = Str("Table, column, or key schema name (for key create, pass exact prefixed snake_case name such as 'prefix_my_key' to avoid auto-derivation from display_name)."),
                    ["icon_vector_name"] = Str("table. SVG web resource name."),
                    ["is_quick_create_enabled"] = Bool("table. Enable Quick Create."),
                    ["is_audit_enabled"] = Bool("table or column (create only). Enable auditing on create; use manage_admin(resource='audit') to change auditing on existing tables or columns."),
                    ["is_duplicate_detection_enabled"] = Bool("table. Enable duplicate detection."),
                    ["is_access_teams_enabled"] = Bool("table. Enable access teams."),
                    ["is_document_management_enabled"] = Bool("table. Enable document management."),
                    ["is_onenote_integration_enabled"] = Bool("table. Enable OneNote integration."),
                    ["is_mail_merge_enabled"] = Bool("table. Enable mail merge."),
                    ["is_custom_help_enabled"] = Bool("table. Enable custom help."),
                    ["custom_help_url"] = Str("table. URL for custom help."),
                    ["is_mobile_offline_enabled"] = Bool("table. Enable mobile offline support."),
                    ["is_available_offline"] = Bool("table. Make the table available offline."),
                    ["is_visible_in_mobile"] = Bool("table. Show the table in mobile."),
                    ["is_visible_in_mobile_client"] = Bool("table. Show the table in the mobile client."),
                    ["is_read_only_in_mobile_client"] = Bool("table. Make the table read-only on mobile."),
                    ["is_retention_enabled"] = Bool("table. Enable long-term retention."),
                    ["is_interaction_centric_enabled"] = Bool("table. Enable for Interactive Experience / Interactive Dashboards (EntityMetadata.IsInteractionCentricEnabled)."),
                    ["enforce_state_transitions"] = Bool("table or statuscode column. Enforce status reason transitions (EntityMetadata.EnforceStateTransitions) via minimal unmanaged solution import (devkit_temp, auto-deleted after import)."),
                    ["status_transitions"] = ArrayOf(
                        "table update batch: configure enforce_state_transitions and/or statuscode allowed_transitions for multiple tables in a single devkit_temp solution import.",
                        new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["entity_name"] = Str("Table logical or display name."),
                                ["enforce_state_transitions"] = Bool("Optional boolean to enable or disable EnforceStateTransitions."),
                                ["update_options"] = ArrayOf(
                                    "Optional statuscode transition rules: [{\"value\":1,\"allowed_transitions\":[2]}].",
                                    new JsonObject
                                    {
                                        ["type"] = "object",
                                        ["properties"] = new JsonObject
                                        {
                                            ["value"] = new JsonObject { ["type"] = new JsonArray("integer", "string"), ["description"] = "Source statuscode integer value or localized label." },
                                            ["label"] = Str("Optional source status label when 'value' is omitted."),
                                            ["allowed_transitions"] = ArrayOf("Allowed target statuscode integer values or localized labels ([] for terminal status).", new JsonObject { ["type"] = new JsonArray("integer", "string") })
                                        }
                                    })
                            }
                        }),
                    ["attribute_type"] = StrEnum("column. Dataverse column data type.", ["string", "memo", "integer", "bigint", "decimal", "money", "float", "boolean", "datetime", "lookup", "customer", "picklist", "multipicklist", "image", "file"]),
                    ["required_level"] = StrEnum("column. Requirement level.", ["None", "Recommended", "ApplicationRequired"]),
                    ["max_length"] = Int("column. Maximum text length."),
                    ["min_value"] = Prop("number", "column. Minimum numeric value."),
                    ["max_value"] = Prop("number", "column. Maximum numeric value."),
                    ["precision"] = Int("column. Number of decimal places."),
                    ["format"] = StrEnum("column. Format by type — string: Text/Email/Url/Phone/TextArea/TickerSymbol/RichText; memo: Text/TextArea/RichText; integer: None/Duration/TimeZone/Language/Locale; datetime: DateOnly/DateAndTime.", ["Text", "Email", "Url", "Phone", "TextArea", "TickerSymbol", "RichText", "None", "Duration", "TimeZone", "Language", "Locale", "DateOnly", "DateAndTime"]),
                    ["behavior"] = StrEnum("column. Date/time behavior.", ["UserLocal", "DateOnly", "TimeZoneIndependent"]),
                    ["precision_source"] = IntEnum("column (money). Precision source: 0=Attribute (default), 1=Organization, 2=Currency.", [0, 1, 2]),
                    ["options"] = ChoiceOptions("Initial options. For a column use an array; for a global choice use semicolon-separated labels or value:label pairs."),
                    ["global_optionset_name"] = Str("column. Global choice unique name."),
                    ["lookup_target"] = Str("column. Target table logical name."),
                    ["lookup_relationship_name"] = Str("column. Lookup relationship schema name."),
                    ["true_label"] = Str("column. Label for true."),
                    ["false_label"] = Str("column. Label for false."),
                    ["add_options"] = ChoiceOptions("Options to add. Use the same format as options."),
                    ["update_options"] = ChoiceOptions("Options to update. For a column use an array (supports label, value, optional color '#RRGGBB', and allowed_transitions int[] for statuscode); for a global choice use semicolon-separated Old:New pairs."),
                    ["delete_options"] = ArrayOf("column. Option values to delete.", new JsonObject { ["type"] = "integer" }, acceptString: true),
                    ["is_valid_for_advanced_find"] = Bool("column. Expose the column in Advanced Find."),
                    ["is_secured"] = Bool("column. Enable field-level security."),
                    ["is_sortable"] = Bool("column. Allow sorting where supported."),
                    ["is_global_filter_enabled"] = Bool("column. Allow global filtering in Interactive Dashboards (AttributeMetadata.IsGlobalFilterEnabled)."),
                    ["default_value"] = TypedValue("column. Default value in the format accepted for the selected column type."),
                    ["formula_definition"] = Str("column. Clone reference 'source_table:source_column' (e.g. 'account:new_total') to copy an existing calculated/rollup/PowerFx formula. For new formulas use formula_expression or raw_formula_definition."),
                    ["formula_source_type"] = StrEnum("column. Formula source type.", ["powerfx", "calculated", "rollup"]),
                    ["can_store_full_image"] = Bool("column. Store the full-size image."),
                    ["is_primary_image"] = Bool("column (Image). Set as the table's primary image column."),
                    ["auto_number_format"] = Str("column. Autonumber template."),
                    ["clear_auto_number"] = Bool("column. Remove the autonumber template."),
                    ["auto_number_seed"] = Int("column. Next autonumber sequence seed."),
                    ["formula_expression"] = Str("column. Power Fx formula expression."),
                    ["raw_formula_definition"] = Str("column. Raw formula definition."),
                    ["referenced_entity"] = Str("relationship. Referenced table."),
                    ["referencing_entity"] = Str("relationship. Referencing table."),
                    ["entity1"] = Str("relationship create_nn. First participating table."),
                    ["entity2"] = Str("relationship create_nn. Second participating table."),
                    ["intersect_entity_name"] = Str("relationship create_nn. Intersect table name."),
                    ["attribute_name"] = Str("relationship. Lookup column logical name."),
                    ["cascade_preset"] = StrEnum("relationship or lookup/customer column create. Preset for cascading operations.", ["Parental", "Referential", "ReferentialRestrictDelete"]),
                    ["cascade_assign"] = StrEnum("relationship or lookup/customer column create. Cascade behavior for assign.", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_delete"] = StrEnum("relationship or lookup/customer column create. Cascade behavior for delete.", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_merge"] = StrEnum("relationship or lookup/customer column create. Cascade behavior for merge.", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_reparent"] = StrEnum("relationship or lookup/customer column create. Cascade behavior for reparent.", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_share"] = StrEnum("relationship or lookup/customer column create. Cascade behavior for share.", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["cascade_unshare"] = StrEnum("relationship or lookup/customer column create. Cascade behavior for unshare.", ["Cascade", "NoCascade", "RemoveLink", "Restrict", "Active", "UserOwned"]),
                    ["menu_behavior"] = StrEnum("relationship. Associated menu behavior.", ["UseCollectionName", "UseLabel", "DoNotDisplay"]),
                    ["menu_group"] = StrEnum("relationship. Associated menu group.", ["Details", "Sales", "Service", "Marketing"]),
                    ["menu_order"] = Int("relationship. Associated menu order.", 10000),
                    ["lookup_display_name"] = Str("relationship. Display label for the generated lookup."),
                    ["is_hierarchical"] = Bool("relationship. Enable hierarchy.", false),
                    ["filter"] = Str("choice list. Filter by name or label."),
                    ["remove_options"] = Str("choice. Comma-separated option labels or integer values."),
                    ["option_colors"] = Str("choice only (not column; for column options set 'color' inside options/add_options/update_options items). Semicolon-separated label:#RRGGBB or value:#RRGGBB entries."),
                    ["on_external_created"] = Bool("table virtual_events. Enable or disable OnExternalCreated. Omit to preserve on update."),
                    ["on_external_updated"] = Bool("table virtual_events. Enable or disable OnExternalUpdated. Omit to preserve on update."),
                    ["on_external_deleted"] = Bool("table virtual_events. Enable or disable OnExternalDeleted. Omit to preserve on update."),
                    ["has_notes"] = Bool("table enable_capabilities. Enable notes."),
                    ["has_activities"] = Bool("table enable_capabilities. Enable activities."),
                    ["has_feedback"] = Bool("table enable_capabilities. Enable feedback."),
                    ["change_tracking"] = Bool("table enable_capabilities. Enable change tracking."),
                    ["is_bpf_enabled"] = Bool("table enable_capabilities. Enable business process flows."),
                    ["is_connections_enabled"] = Bool("table enable_capabilities. Enable connections."),
                    ["is_queues_enabled"] = Bool("table enable_capabilities. Enable queues."),
                    ["is_sending_email_enabled"] = Bool("table enable_capabilities. Enable email."),
                    ["key_attributes"] = StrArray("key. Column logical names in the alternate key."),
                    ["backup_path"] = Str("key, choice, or column undo. Path to the Envelope v2 backup file."),
                    ["publish"] = Bool("Publish affected customization after mutation (default: true). Set false when batching multiple schema changes and call manage_admin(resource='publish') once at the end.", true),
                }),

            ["manage_ui"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["form", "dashboard", "theme", "view", "table_grid", "chart", "app", "sitemap", "offline_profile"],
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
                    ["include_formxml"] = Bool("form or dashboard. Include raw FormXML. Typically true for detail and false for list."),
                    ["formxml"] = Str("form or dashboard. Inline FormXML."),
                    ["backup_path"] = Str("undo. Path to the Envelope v2 backup file (or .fetchxml.xml for view update pair)."),
                    ["backup_path2"] = Str("view undo (update pair only). Path to the paired .layoutxml.xml backup file."),
                    ["operations"] = Operations("form or app. Structured edit operations (app supports add/update/move/remove area/group/item and set_navigation_options). See the corresponding instructions."),
                    ["role_ids"] = StrArray("form or app set_roles. Desired role GUIDs. An empty form array selects Everyone."),
                    ["is_fallback"] = Bool("form set_roles. Set whether the form is available as a fallback."),
                    ["form_ids"] = StrArray("form set_order or app components. Form GUIDs, ordered for set_order."),
                    ["state"] = StrEnum("form or view set_state.", ["active", "inactive"]),
                    ["new_name"] = Str("form or view copy, or theme clone. Name of the new artifact."),
                    ["description"] = Str("Description of the UI artifact."),
                    ["is_personal_view"] = Bool("view. Use a personal view instead of a system view.", false),
                    ["fetchxml"] = Str("view. FetchXML defining the data query."),
                    ["layoutxml"] = Str("view create/update. Optional custom LayoutXML (validated against FetchXML; auto-generated from fetchxml when omitted, preserving existing cell attributes and grid controls on update). For undo, use backup_path + backup_path2."),
                    ["cell_updates_json"] = CellUpdates(),
                    ["include_layoutjson"] = Bool("view. Include the layout as JSON.", false),
                    ["user_id"] = Str("view share or unshare. User GUID. Provide one principal."),
                    ["team_id"] = Str("view share or unshare. Team GUID. Provide one principal."),
                    ["publish"] = Bool("form, view, table_grid, chart, dashboard, app, or sitemap. Publish the customization after mutation (default: true). Set false when batching multiple UI changes and call manage_admin(resource='publish') once at the end.", true),
                    ["view_type"] = StrEnum("view grid binding. Resolve a system view by type when id is omitted.", ["public", "associated", "quick_find", "lookup", "advanced_find"]),
                    ["custom_control_name"] = Str("table_grid or view grid binding. PCF control name (defaults to Microsoft.PowerApps.PowerAppsOneGrid)."),
                    ["form_factors"] = ArrayOf("table_grid or view grid binding. Device codes: 0 Phone, 1 Tablet, 2 Web.", new JsonObject { ["type"] = "integer", ["enum"] = new JsonArray(0, 1, 2) }),
                    ["enable_dropdown_color"] = Bool("table_grid or view grid binding. Enable OptionSet / StatusCode colors (EnableDropdownColor)."),
                    ["enable_status_icons"] = Bool("table_grid or view grid binding. Enable status icons (EnableStatusIcons)."),
                    ["enable_type_icons"] = Bool("table_grid or view grid binding. Enable record type icons (EnableTypeIcons)."),
                    ["enable_status_column"] = Bool("table_grid or view grid binding. Enable status column (EnableStatusColumn)."),
                    ["enable_editing"] = Bool("table_grid or view grid binding. Enable inline editing (EnableEditing)."),
                    ["disable_child_items_editing"] = Bool("table_grid or view grid binding. Disable editing on nested child items (DisableChildItemsEditing)."),
                    ["enable_filtering"] = Bool("table_grid or view grid binding. Enable filtering (EnableFiltering)."),
                    ["enable_sorting"] = Bool("table_grid or view grid binding. Enable sorting (EnableSorting)."),
                    ["enable_grouping"] = Bool("table_grid or view grid binding. Enable grouping (EnableGrouping)."),
                    ["enable_aggregation"] = Bool("table_grid or view grid binding. Enable aggregation (EnableAggregation)."),
                    ["enable_column_moving"] = Bool("table_grid or view grid binding. Enable column reordering (EnableColumnMoving)."),
                    ["enable_multiple_selection"] = Bool("table_grid or view grid binding. Enable multi-row selection (EnableMultipleSelection)."),
                    ["enable_range_selection"] = Bool("table_grid or view grid binding. Enable range selection (EnableRangeSelection)."),
                    ["enable_jump_bar"] = new JsonObject
                    {
                        ["type"] = new JsonArray("boolean", "string"),
                        ["description"] = "table_grid or view grid binding. Enable the jump bar (boolean or 'yes'|'auto'|'no')."
                    },
                    ["enable_pagination"] = Bool("table_grid or view grid binding. Enable pagination (EnablePagination)."),
                    ["navigation_types_allowed"] = StrEnum("table_grid or view grid binding. Allowed navigation links (NavigationTypesAllowed).", ["all", "primaryOnly", "none"]),
                    ["reflow_behavior"] = StrEnum("table_grid or view grid binding. Responsive reflow behavior (ReflowBehavior).", ["Reflow", "GridOnly", "ListOnly"]),
                    ["show_avatar"] = Bool("table_grid or view grid binding. Show row avatar in list view (ShowAvatar)."),
                    ["show_column_names_for_list_view"] = Bool("table_grid or view grid binding. Show column names in list view (ShowColumnNamesForListView)."),
                    ["enable_banded_rows_for_list_view"] = Bool("table_grid or view grid binding. Enable banded rows in list view (EnableBandedRowsForListView)."),
                    ["number_of_list_columns"] = Int("table_grid or view grid binding. Number of columns in list view (NumberOfListColumns)."),
                    ["show_footer"] = Bool("table_grid or view grid binding. Show grid footer (ShowFooter)."),
                    ["show_column_headers"] = Bool("table_grid or view grid binding. Show column headers (ShowColumnHeaders)."),
                    ["date_time_format"] = StrEnum("table_grid or view grid binding. Date-time display format (DateTimeFormat).", ["longDate", "shortDate", "shortDateTime", "none"]),
                    ["date_only_format"] = StrEnum("table_grid or view grid binding. Date-only display format (DateOnlyFormat).", ["longDate", "shortDate", "none"]),
                    ["grid_customizer_control_full_name"] = Str("table_grid or view grid binding. Customizer control full name (GridCustomizerControlFullName)."),
                    ["nested_grid"] = ObjectWith("table_grid or view grid binding. Nested child grid configuration.", new JsonObject
                    {
                        ["target_entity"] = Str("Related table logical name."),
                        ["view_id"] = Str("Nested view GUID."),
                        ["relationship_name"] = Str("Relationship schema name."),
                        ["parent_entity_reference"] = Str("Optional parent entity reference column.")
                    }),
                    ["parameters"] = ObjectWith("table_grid or view grid binding. Additional PCF parameter names and string values.", new JsonObject
                    {
                        ["EnableDropdownColor"] = Str("Example Power Apps grid parameter.")
                    }),
                    ["chart_type"] = StrEnum("chart. Series type.", ["Column", "Bar", "Line", "Pie", "Doughnut", "Funnel", "Area", "Bubble", "Radar", "StackedColumn", "StackedColumn100", "StackedBar", "StackedBar100", "StackedArea", "StackedArea100"]),
                    ["group_by_column"] = Str("chart. Logical name of the primary grouping column."),
                    ["secondary_group_by_column"] = Str("chart create/update. Optional secondary grouping column logical name for stacked/multi-category charts."),
                    ["date_grouping"] = StrEnum("chart create/update. Optional DateTime grouping granularity for group_by_column.", ["day", "week", "month", "quarter", "year"]),
                    ["top_count"] = Int("chart create/update. Top N records ordered descending by the primary aggregate (mutually exclusive with bottom_count).", minimum: 1),
                    ["bottom_count"] = Int("chart create/update. Bottom N records ordered ascending by the primary aggregate (mutually exclusive with top_count).", minimum: 1),
                    ["series_colors"] = ArrayOf("chart create/update. Custom series colors as #RRGGBB hex array or semicolon-separated string.", Str("#RRGGBB hex color."), acceptString: true),
                    ["aggregate_column"] = Str("chart. Logical name of the aggregate column."),
                    ["aggregate_type"] = StrEnum("chart. Aggregation type.", ["count", "countcolumn", "sum", "avg", "min", "max"]),
                    ["measures"] = Str("chart. Semicolon-separated column:aggregate_type[:label[:chartType]] definitions (optional 4th segment sets per-series chart type for Combo charts)."),
                    ["filter"] = Str("chart filter clauses (e.g. 'statecode=0') or app get_settings contains filter on name/displayName."),
                    ["presentationdescription"] = Str("chart. Presentation XML override (create/update). For undo, use backup_path."),
                    ["validate"] = Bool("chart. Validate the chart before writing.", true),
                    ["confirmed"] = Bool("chart create. Confirm the planned write.", false),
                    ["app"] = Str("app. Alternative app selector (GUID, unique name, or display name) when top-level id/name is omitted."),
                    ["display_name"] = Str("app create or update. Display name."),
                    ["unique_name"] = Str("app create. Unique name."),
                    ["icon_webresource"] = Str("app. Icon web resource name or GUID ('default' on update to reset)."),
                    ["welcome_page_webresource"] = Str("app create/update. HTML web resource name/GUID for app welcome page ('' or 'none' to clear on update)."),
                    ["view_ids"] = StrArray("app components. View GUIDs."),
                    ["dashboard_ids"] = StrArray("app components. Dashboard GUIDs."),
                    ["chart_ids"] = StrArray("app components. Chart GUIDs."),
                    ["page_ids"] = StrArray("app components. Custom page GUIDs."),
                    ["bpf_ids"] = StrArray("app components. Business process flow GUIDs."),
                    ["offline_profile_ids"] = StrArray("app components. Mobile offline profile GUIDs or exact names (component type 161)."),
                    ["setting_name"] = Str("app settings. Setting unique name."),
                    ["value"] = SettingValue("app set_setting. JSON value matching the setting type."),
                    ["settings"] = ObjectWith("app set_settings. Map of setting unique names to typed JSON values (1-50 entries, single backup + single publish).", new JsonObject
                    {
                        ["AsyncOnSave"] = SettingValue("Example key. Use exact setting_name keys from get_settings.")
                    }),
                    ["overridable_only"] = Bool("app get_settings. Only return app-overridable settings (default: true).", true),
                    ["overridden_only"] = Bool("app get_settings. Only return settings with an app-level override.", false),
                    ["include_hidden"] = Bool("app get_settings. Include hidden setting definitions (default: true).", true),
                    ["max_records"] = Int("app or offline_profile. Limit results. Default 100 for apps and 50 for offline profiles."),
                    ["kind"] = StrEnum("dashboard. Dashboard kind ('all' for list).", ["standard", "interactive_multi", "interactive_single", "all"], "standard"),
                    ["layout"] = StrEnum("dashboard create/update. Layout preset for the tile builder.", ["2_column_regular", "3_column_regular", "3_column_overview", "4_column_overview", "focal_left"]),
                    ["tiles"] = ArrayOf("dashboard create/update. Tiles for the dashboard layout.",
                        ObjectWith("Dashboard tile.", new JsonObject
                        {
                            ["kind"] = StrEnum("Tile kind ('tile' is an interactive_single counter tile).", ["chart", "view", "tile", "webresource", "iframe"]),
                            ["label"] = Str("Tile label."),
                            ["column"] = Int("1-based layout column index (1..column count; omit to auto-distribute left-to-right).", minimum: 1),
                            ["rowspan"] = Int("Number of rows to span."),
                            ["control_id"] = Str("Control identifier."),
                            ["entity"] = Str("Chart, view, or tile table logical name."),
                            ["view_id"] = Str("Chart, view, or tile GUID for the backing view."),
                            ["chart_id"] = Str("Chart GUID."),
                            ["show_as_tile"] = Bool("interactive_single view tile only: render as a counter tile (ShowAsTiles=true) in the right-hand Tiles column.", false),
                            ["rows_per_page"] = Int("Number of rows to display in a view.", 10),
                            ["enable_view_picker"] = Bool("Show the view picker (default false for chart tiles, true for view tiles)."),
                            ["enable_chart_picker"] = Bool("Show the chart picker (default true for chart tiles, false for view tiles)."),
                            ["enable_quick_find"] = Bool("Enable Quick Find for a view.", true),
                            ["webresource"] = Str("Web resource name or path."),
                            ["url"] = Str("URL for an iframe."),
                            ["pass_parameters"] = Bool("Pass parameters to the web resource or iframe.", false),
                            ["border"] = Bool("Show the tile border."),
                            ["security"] = Bool("Restrict iframe scripting.", true)
                        })),
                    ["filter_by_column"] = Str("dashboard. Logical name of the interactive filter column."),
                    ["timeframe"] = StrEnum("dashboard. Interactive dashboard default timeframe preset.", ["Today", "Yesterday", "ThisWeek", "LastWeek", "ThisMonth", "LastMonth", "MonthToDate", "ThisQuarter", "LastQuarter"]),
                    ["webresource_name"] = Str("theme apply_modern. Custom theme XML web resource name."),
                    ["font"] = Str("theme apply_modern. Font family."),
                    ["colors"] = ObjectWith("theme apply_modern or update. Map of #RRGGBB hex colors. Modern keys: base_palette_color, background, foreground, background_hover, foreground_hover, background_pressed, foreground_pressed, background_selected, foreground_selected. Classic keys: navbar_background_color, navbar_shelf_color, main_color, accent_color, global_link_color, header_color, page_header_background_color, panel_header_background_color, hover_link_effect, selected_link_effect, process_control_color, default_entity_color, default_custom_entity_color, control_border, control_shade, background_color.", new JsonObject
                    {
                        ["base_palette_color"] = Str("Modern theme base palette #RRGGBB."),
                        ["navbar_background_color"] = Str("Classic theme navbar background #RRGGBB.")
                    }),
                    ["app_unique_name"] = Str("theme apply_modern. Target app unique name."),
                    ["logo_webresource"] = Str("classic theme. Logo web resource name."),
                    ["logo_tooltip"] = Str("classic theme. Logo tooltip."),
                    ["criteria"] = StrEnum("offline_profile add_entity. Record download criterion ('custom_filter' requires filter_xml).", ["related_only", "all_records", "other", "custom_filter"], "all_records"),
                    ["filter_xml"] = Str("offline_profile. FetchXML for the custom filter criterion."),
                }),

            ["manage_commanding"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["ribbon", "command"],
                    ["action"] =
                    [
                        "list", "buttons", "detail", "update", "undo", "create", "delete", "revert", "hide", "show",
                        "add_flyout", "update_flyout", "add_flyout_item", "remove_flyout_item",
                        "add_split_button", "update_split_button"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["operations"] = ArrayOf(
                        "ribbon update. RibbonDiffXml operations (call read_instruction(docs://instructions_for_manage_ribbon, 'operation_contract') for per-operation fields).",
                        ObjectWith("Operation parameters depend on the action.", new JsonObject
                        {
                            ["action"] = StrEnum("Ribbon operation to perform.", ["add_button", "update_button", "hide_button", "show_button", "uncustomise_button", "add_split_button", "update_split_button", "add_flyout_static", "update_flyout_static", "add_flyout_dynamic", "update_flyout_dynamic", "hide_flyout_item", "show_flyout_item"])
                        }),
                        acceptString: true),
                    ["ribbonxml"] = Str("ribbon update. Inline RibbonDiffXml or file path."),
                    ["publish"] = Bool("Publish affected entity/ribbon/app after mutation (default: true). Set false when batching multiple ribbon or command changes across tables, then call manage_admin(resource='publish') once at the end.", true),
                    ["backup_path"] = Str("ribbon or command undo. Path to the Envelope v2 backup file."),
                    ["expected_version"] = Str("command update. Optional appaction versionnumber for optimistic concurrency check."),
                    ["location"] = StrEnum("command. Command bar location.", ["form", "main_grid", "sub_grid", "associated_grid", "quick_form", "global_header", "dashboard"]),
                    ["app_id"] = Str("command. Model-driven app GUID."),
                    ["label"] = Str("command. Button label."),
                    ["onclick_type"] = StrEnum("command. On-click implementation type.", ["none", "javascript", "formula"]),
                    ["javascript_webresource"] = Str("command. JavaScript web resource name."),
                    ["javascript_function"] = Str("command. JavaScript function name."),
                    ["javascript_parameters"] = ArrayOf("command. Ordered JS parameter list: CrmParameter strings (e.g. 'PrimaryControl', 'SelectedControl', 'SelectedControlSelectedItemIds') or typed static objects ({\"type\":\"string|bool|int|decimal\",\"value\":...}).", new JsonObject { ["description"] = "CrmParameter name or typed static parameter object." }, acceptString: true),
                    ["font_icon"] = Str("command. Font icon name."),
                    ["icon_webresource"] = Str("command. Icon web resource name."),
                    ["tooltip_title"] = Str("command. Tooltip title."),
                    ["tooltip_description"] = Str("command. Tooltip description."),
                    ["sequence"] = Int("command. Position on the command bar."),
                    ["hidden"] = Bool("command. Hide the command."),
                    ["app_name"] = Str("command. Model-driven app display or unique name."),
                    ["origin"] = StrEnum("command list. Filter by command origin.", ["default", "migrated", "enhanced_migrated", "all"]),
                    ["action_type"] = StrEnum("command list. Filter by action type.", ["none", "formula", "javascript"]),
                    ["name_filter"] = Str("command list. Filter by command name."),
                    ["include_rules"] = Bool("command. Include command rules.", false),
                    ["include_children"] = Bool("command. Include flyout children.", false),
                    ["max_records"] = Int("command list. Limit results.", 50),
                    ["items"] = ArrayOf("command. Flyout and split button items.",
                        ObjectWith("Command item.", new JsonObject
                        {
                            ["label"] = Str("Menu item label."),
                            ["onclick_type"] = StrEnum("On-click implementation type.", ["none", "javascript", "formula"]),
                            ["javascript_webresource"] = Str("JavaScript web resource name."),
                            ["javascript_function"] = Str("JavaScript function name."),
                            ["javascript_parameters"] = ArrayOf("Ordered JS parameter list (CrmParameter strings or typed static objects).", new JsonObject { ["description"] = "CrmParameter name or typed static parameter object." }, acceptString: true),
                            ["sequence"] = StringOrInt("Optional item sequence number (e.g. 10000, 20000).")
                        }), acceptString: true),
                    ["flyout_command_id"] = Str("command. Parent flyout command GUID."),
                    ["scope"] = StrEnum("command. Command scope.", ["app", "table", "global"]),
                    ["uniquename"] = Str("command. Command unique name."),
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
                    ["display_name"] = Str("custom_api. Display label."),
                    ["description"] = Str("custom_api. Description."),
                    ["binding_type"] = StrEnum("custom_api. Binding type.", ["Global", "Entity", "EntityCollection"]),
                    ["is_function"] = Bool("custom_api. Expose the API as a function."),
                    ["is_private"] = Bool("custom_api. Mark the API private."),
                    ["allowed_custom_processing_step_type"] = StrEnum("custom_api. Allowed custom processing step type.", ["None", "AsyncOnly", "SyncAndAsync"]),
                    ["workflow_sdk_step_enabled"] = Bool("custom_api. Allow use as a workflow SDK step."),
                    ["execute_privilege_name"] = Str("custom_api. Privilege required for execution."),
                    ["request_parameters"] = CustomApiItems("custom_api. Request parameter definitions."),
                    ["response_properties"] = CustomApiItems("custom_api. Response property definitions.", includeIsOptional: false),
                    ["include_microsoft"] = Bool("custom_api list. Include managed APIs (Microsoft and 3rd-party).", false),
                    ["status"] = StrEnum("custom_api list. Filter by status.", ["active", "inactive", "all"], "active"),
                    ["definition_json"] = ObjectWith("function validate. DevKit function definition.", new JsonObject
                    {
                        ["displayName"] = Str("Function display name."),
                        ["formula"] = Str("Power Fx record expression (MUST start with '{', e.g. '{ Output: Input }')."),
                        ["description"] = Str("Function description."),
                        ["inputs"] = FunctionParameters("Declared inputs."),
                        ["outputs"] = FunctionParameters("Declared outputs."),
                        ["tableReferences"] = StrArray("Referenced table logical names.")
                    }),
                    ["arguments_json"] = ObjectWith("custom_api or function invoke. Map declared input names to argument values.", new JsonObject
                    {
                        ["inputName"] = TypedValue("Example key. Use the real input name and type from detail.")
                    }),
                    ["record_id"] = Str("custom_api or function invoke. Bound record GUID when bindingtype is Entity."),
                    ["redact_fields"] = TypedValue("custom_api invoke. Optional boolean (true redacts sensitive output fields by name) or array of output property names to redact."),
                    ["max_records"] = Int("custom_api or function list. Limit results. Defaults to 100 and 50, respectively."),
                    ["include_managed"] = Bool("function list. Include managed functions.", false),
                    ["backup_path"] = Str("custom_api, flow, workflow, or business_rule undo. Path to the Envelope v2 backup file."),
                }),

            ["manage_assets"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["webresource", "report"],
                    ["action"] = ["list", "detail", "create", "update", "delete", "undo", "download", "add_dataset", "update_dataset"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["display_name"] = Str("webresource. Display label."),
                    ["description"] = Str("Web resource or report description."),
                    ["file_path"] = Str("Local source file path for the web resource or report."),
                    ["type"] = StrEnum("webresource. Web resource type.", ["html", "css", "js", "xml", "png", "jpg", "gif", "xap", "xsl", "ico", "svg", "resx"]),
                    ["type_filter"] = StrEnum("webresource list. Filter by resource type.", ["html", "css", "js", "xml", "png", "jpg", "gif", "xap", "xsl", "ico", "svg", "resx"]),
                    ["max_records"] = Int("List result limit.", 50),
                    ["include_content"] = Bool("webresource detail. Include the stored content.", false),
                    ["language"] = Str("report update. Report language."),
                    ["name_filter"] = Str("report list. Filter by name."),
                    ["dataset_name"] = Str("report. Name of the RDL dataset."),
                    ["fetchxml"] = Str("report. FetchXML for the dataset."),
                    ["entity_name"] = Str("report. Table logical name for the dataset."),
                    ["output_folder"] = Str("report. Local output folder."),
                    ["prefilter"] = Bool("report. Enable Dataverse prefiltering for the dataset.", true),
                    ["backup_path"] = Str("webresource or report undo. Path to the Envelope v2 .meta.json (or companion content) backup file."),
                    ["publish"] = Bool("webresource. Publish the web resource after create/update/delete/undo (default: true). Set false when batching multiple web resource changes and call manage_admin(resource='publish') once at the end.", true),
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
                    ["fields_json"] = ObjectWith("record create or update. Map logical column names to values.", RowProperties(), acceptString: true),
                    ["records_json"] = ArrayOf("bulk upsert. Inline rows. Supply exactly one of records_json or records_file_path.",
                        ObjectWith("Row fields keyed by logical column name.", RowProperties())),
                    ["records_file_path"] = Str("bulk upsert. Local .json or .csv file path. Supply exactly one of records_file_path or records_json."),
                    ["columns"] = Str("record read. Comma-separated column logical names."),
                    ["related_entity_name"] = Str("record associate or disassociate. Related table logical name."),
                    ["related_record_id"] = Str("record associate or disassociate. Related record GUID."),
                    ["relationship_name"] = Str("record associate or disassociate. Relationship schema name."),
                    ["component_type"] = StringOrInt("record add_solution_component. Solution component name or code."),
                    ["bypass_custom_logic"] = Bool("Skip custom plug-ins and workflows when supported. Requires System Administrator.", false),
                    ["partition_id"] = Str("record delete or bulk delete. Elastic Table partition key value (partitionId)."),
                    ["user_id"] = Str("record share, unshare, or remove_from_access_team. Target user GUID."),
                    ["team_id"] = Str("record share or unshare. Target team GUID."),
                    ["team_template_id"] = Str("record remove_from_access_team. Access Team Template GUID."),
                    ["access_rights"] = StrEnumArray("record share. Access rights (defaults to Read).", ["Read", "Write", "Append", "AppendTo", "Delete", "Assign", "Share"]),
                    ["state"] = StringOrInt("record set_state. Desired Dataverse state label or integer code."),
                    ["status"] = StringOrInt("record set_state. Desired status reason label or integer code."),
                    ["key_fields"] = StrArray("bulk upsert. Logical names of alternate-key columns."),
                    ["record_ids"] = StrArray("bulk delete or deleted undo. Record GUIDs."),
                    ["preview"] = Bool("bulk delete or delete_job. Preview without deleting.", true),
                    ["fetchxml"] = Str("bulk delete_job. FetchXML selecting the matching rows."),
                    ["job_name"] = Str("bulk delete_job. Asynchronous bulk delete job name."),
                    ["batch_size"] = Int("bulk delete. Rows per batch (1-100).", 25),
                    ["max_parallelism"] = Int("bulk upsert or delete. Parallelism limit (bulk delete: 1-4, default 4; bulk upsert: 0 for server hint or 1-52)."),
                    ["importsequencenumber"] = Int("bulk delete. Positive import sequence number."),
                    ["send_email"] = Bool("bulk delete_job. Send an email when the job completes.", false),
                    ["bypass_recycle_bin"] = Bool("bulk delete_job. Permanently bypass Recycle Bin (BulkDeleteOptions.CanRecoverDeletedRecords=false). Requires System Administrator and 2FA.", false),
                    ["column_name"] = Str("file. File or image column logical name."),
                    ["file_path"] = Str("file. Local path (absolute or workspace-relative) or http(s):// URL for upload."),
                    ["content_base64"] = Str("file upload. Inline base64-encoded data (< 1 MB; requires file_name)."),
                    ["file_name"] = Str("file upload. Name for inline data."),
                    ["full_size"] = Bool("file download. Request the full-size image.", false),
                    ["backup_path"] = Str("file undo. Path to the Envelope v2 .meta.json or companion binary returned by file delete."),
                    ["name_filter"] = Str("deleted list. Filter by record name."),
                    ["max_records"] = Int("deleted list. Limit results.", 100),
                    ["turn"] = StrEnum("deleted turn. Enable or disable Recycle Bin.", ["on", "off"]),
                    ["retention_days"] = Int("deleted turn or set_retention. Retention in days (1-30).", 30),
                    ["name_prefix"] = Str("deleted undo. Prefix for restored record names.", "[RESTORE] "),
                    ["from_date"] = Str("demo. REQUIRED — ISO 8601 start date (ask user if omitted)."),
                    ["to_date"] = Str("demo. REQUIRED — ISO 8601 end date (ask user if omitted)."),
                    ["count"] = Int("demo. Number of rows to generate (1-500).", 10),
                    ["fields"] = Str("demo. Comma-separated column logical names."),
                    ["seed"] = Int("demo. Seed for reproducible demo data."),
                    ["field_overrides"] = ArrayOf("demo. Value-generation rules per column.",
                        ObjectWith("Demo field override.", new JsonObject
                        {
                            ["logicalname"] = Str("Column logical name."),
                            ["operator"] = StrEnum("Generation operator.", ["eq", "in", "startswith", "endswith", "contains", "regex"]),
                            ["values"] = ArrayOf("Values to use for the selected operator.", TypedValue("Value for the target Dataverse field."))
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
                        "import", "clone_patch", "clone_solution", "add_component", "remove_active_layer", "bind", "unbind", "assign_column", "unassign_column", "list_bindings", "test", "status",
                        "set_org", "set_table", "set_column", "delete_record_history", "purge_logs", "cleanup",
                        "remove_members", "set_find_columns", "publish"
                    ]
                },
                ObjectParamName: "payload",
                ObjectProperties: new()
                {
                    ["role_id"] = Str("user_setting. Security role GUID. Defaults to exact scope."),
                    ["role_scope"] = StrEnum("user_setting. Default scope for role_name is role_family.", ["exact", "role_family"]),
                    ["role_membership"] = StrEnum("user_setting role membership. Defaults to effective.", ["direct", "team", "effective"]),
                    ["fetch_xml"] = Str("user_setting. Restricted systemuser FetchXML selector, no paging or aggregate."),
                    ["all_users"] = Bool("user_setting. Explicit organization-wide selection. Writes require prepare_batch."),
                    ["exclude_self"] = Bool("Exclude current caller from selected users."),
                    ["exclude_admins"] = Bool("Exclude direct and team administrators. Defaults to true for organization-wide selectors."),
                    ["exclude_user_ids"] = StrArray("User GUIDs to exclude."),
                    ["include_excluded"] = Bool("list_targets. Include ineligible users."),
                    ["include_reason"] = Bool("list_targets. Include exclusion reason."),
                    ["page"] = Int("user_setting reports and history. 1-based page."),
                    ["days"] = Int("user_setting history. Defaults to 30 days."),
                    ["checks"] = StrEnumArray("user_setting validate. Rule groups.", Tools.Admin.UserSettingsRequest.Checks),
                    ["plan_path"] = Str("apply_batch. Use the original planPath from prepare_batch."),
                    ["batch_id"] = Str("batch_status, batch_detail or resume_batch. Use the batchId returned by prepare_batch."),
                    ["targets"] = StrArray("user_setting bulk, import, export, apply_preset or manifest undo. Up to 100 direct or 5000 prepared identifiers."),
                    ["operation"] = StrEnum("user_setting preview or prepare_batch. Prepare supports bulk_set, bulk_copy, apply_preset, reset_regional and import.", Tools.Admin.UserSettingsRequest.PreviewOperations),
                    ["locale_id"] = Int("user_setting reset_regional. Optional Windows LCID to reset regional formats to (defaults to each user's current locale_id)."),
                    ["preset"] = Str("user_setting preset ID. Built-ins are read-only."),
                    ["profile"] = Str("user_setting import. Profile key from a portable export."),
                    ["user_mapping"] = ArrayOf("user_setting import. Explicit mapping of profiles to users.", ObjectWith("Profile mapping.", new JsonObject
                    {
                        ["profile"] = Str("Profile key."), ["target"] = Str("Destination user GUID, email or domain name.")
                    })),
                    ["continue_on_error"] = Bool("user_setting bulk (default false) or role batch assign/unassign (default true). Continue after individual validation or update failures.", false),
                    ["max_parallelism"] = Int("role batch assign/unassign. Maximum concurrent operations (1-8, default 1).", 1),
                    ["include_identity"] = Bool("user_setting export or list_targets. Include email.", false),
                    ["overwrite"] = Bool("user_setting save_preset. Replace an existing custom preset after confirmation.", false),
                    ["overrides"] = UserSettingFields(true),
                    ["source_user"] = Str("user_setting bulk_copy, save_preset or copy/compare. Source GUID, email or domain name. Only copy/compare require top-level target."),
                    ["groups"] = StrEnumArray("user_setting field selection. Defaults to timezone, regional, language and number if no selection.", Tools.Admin.UserSettingsSelection.GroupNames),
                    ["setting_names"] = StrArray("user_setting field selection. Individual keys combined with any explicit groups (Send As excluded)."),
                    ["value"] = TypedValue("env_var, env_setting or user_setting (with setting). Typed value."),
                    ["settings"] = UserSettingFields(false),
                    ["setting"] = Str("user_setting set. Single setting key with payload.value (call detail or read_instruction for valid keys)."),
                    ["sync_date_separator"] = Bool("user_setting set or bulk_set with date_format_string only. Defaults to true."),
                    ["filter"] = Str("env_setting list_definitions by name, or user_setting preset or lookup by ID, code, name, LCID, currency GUID, city or offset."),
                    ["privileges"] = ArrayOf("role update. Security privilege changes.",
                        ObjectWith("Security privilege.", new JsonObject
                        {
                            ["entity"] = Str("Table logical name."),
                            ["right"] = StrEnum("Access right.", ["Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share", "*"]),
                            ["depth"] = StrEnum("Privilege depth.", ["User", "BusinessUnit", "Parent:ChildBU", "Organization", "None"])
                        }), acceptString: true),
                    ["user_id"] = Str("user_setting detail/set target alias (GUID, email or domain name), role (GUID or email), field_security or team remove_members (GUID)."),
                    ["team_id"] = Str("role (GUID or exact name), field_security, team remove_members or user_setting. Team GUID."),
                    ["role_name"] = Str("user_setting role selector or role. Name for a new or renamed role, or a name filter. Use top-level target to select an existing role when supported."),
                    ["business_unit_id"] = Str("role or user_setting. Business unit GUID."),
                    ["backup_path"] = Str("undo. Path to the Envelope v2 backup file or user_setting bulk manifest."),
                    ["compare_role"] = Str("role compare. Second role GUID or name."),
                    ["only_differences"] = Bool("role compare or user_setting compare/bulk_compare. Return only differences.", true),
                    ["display_name"] = Str("Display label for the variable, publisher, or solution."),
                    ["type"] = StrEnum("env_var. Environment variable type.", ["string", "number", "boolean", "json", "datasource", "secret"]),
                    ["default_value"] = TypedValue("env_var. Default value matching the variable type."),
                    ["description"] = Str("Description of the selected component."),
                    ["optionset_names"] = Str("publish. Comma-separated Global choice unique names."),
                    ["include_ribbons"] = Bool("publish. Include ribbons."),
                    ["dashboards"] = Str("publish. Comma-separated Dashboard GUIDs."),
                    ["webresources"] = Str("publish. Comma-separated Web resource GUIDs or logical names."),
                    ["include_global_optionset"] = Bool("publish. Include global choices."),
                    ["include_sitemap"] = Bool("publish. Include the sitemap."),
                    ["appmodules"] = Str("publish. Comma-separated Model-driven app GUIDs, display names, or unique names."),
                    ["component_id"] = Str("solution add_component. Component object GUID to add to the unmanaged solution."),
                    ["component_type"] = Int("solution remove_active_layer or add_component. Solution component type code (e.g. 70 for Field Security Profile)."),
                    ["add_required_components"] = Bool("solution add_component. Include required dependent components.", false),
                    ["do_not_include_subcomponents"] = Bool("solution add_component. Exclude subcomponents when adding. Defaults to true for Entity (component_type 1) and false for all other component types."),
                    ["included_component_settings_values"] = StrArray("solution add_component. Optional component setting values to include."),
                    ["unique_name"] = Str("publisher or solution. Unique name when creating. Use top-level target to select an existing publisher or solution."),
                    ["prefix"] = Str("publisher create only. Customization prefix (immutable on update)."),
                    ["option_value_prefix"] = Int("publisher create or update. Numeric choice value prefix."),
                    ["max_records"] = Int("List result limit. Defaults to 50 for user_setting lookups."),
                    ["include_microsoft"] = Bool("publisher list. Include Microsoft publishers.", false),
                    ["version"] = Str("solution create or update. Four-part version."),
                    ["publisher"] = Str("solution create. Publisher GUID, unique name, or prefix."),
                    ["managed"] = Bool("solution export. Export as managed.", false),
                    ["include_managed"] = Bool("solution list. Include managed solutions.", false),
                    ["output_path"] = Str("solution export or user_setting export, bulk_compare or validate. Use a new workspace JSON file for user settings."),
                    ["target_version"] = Str("solution clone. New four-part version."),
                    ["file_path"] = Str("solution import ZIP or user_setting portable JSON path."),
                    ["overwrite_unmanaged_customizations"] = Bool("solution import. Overwrite unmanaged customizations.", true),
                    ["publish_workflows"] = Bool("solution import. Activate imported workflows where applicable.", true),
                    ["holding_solution"] = Bool("solution import. Stage a holding solution.", false),
                    ["async"] = Bool("solution import. Run asynchronously.", false),
                    ["unbound_only"] = Bool("connection_ref list. Include only unbound references.", false),
                    ["connection_id"] = Str("connection_ref bind. Connection identifier."),
                    ["name"] = Str("field_security create or update. Profile name."),
                    ["permissions"] = ArrayOf("field_security set_permissions. Per-column permissions.",
                        ObjectWith("Field security permissions.", new JsonObject
                        {
                            ["entity_name"] = Str("Table logical name."),
                            ["attribute_name"] = Str("Column logical name."),
                            ["can_read"] = Bool("Allow read."),
                            ["can_create"] = Bool("Allow setting on create."),
                            ["can_update"] = Bool("Allow update."),
                            ["can_read_unmasked"] = TypedValue("Optional unmasked read permission: 'NotAllowed' (0), 'OneRecord' (1), or 'AllRecords' (3). Omit to preserve existing value.")
                        })),
                    ["regular_expression"] = Str("masking_rule create/update/test. Valid .NET regular expression (e.g. '(?<=^.{4}).+')."),
                    ["masked_character"] = Str("masking_rule create/update/test. Single replacement character (default '*')."),
                    ["rule"] = Str("masking_rule detail/update/delete/test/bind/list_bindings. Masking rule GUID or uniquename (fallback for target)."),
                    ["entity_name"] = Str("masking_rule bind/unbind/list_bindings. Target table logical or display name (fallback for top-level entity_name)."),
                    ["attribute_name"] = Str("masking_rule bind/unbind. Secured column logical name."),
                    ["sample_input"] = Str("masking_rule test. Single sample input string to preview masking."),
                    ["sample_inputs"] = StrArray("masking_rule test. Array of sample input strings to preview masking."),
                    ["is_audit_enabled"] = Bool("audit. Enable auditing for the selected scope."),
                    ["is_user_access_audit_enabled"] = Bool("audit set_org. Enable user access auditing."),
                    ["record_id"] = Str("audit delete_record_history. Record GUID whose audit history will be purged."),
                    ["older_than_days"] = Int("audit purge_logs or diagnostics cleanup. Delete rows older than N days (>= 1)."),
                    ["before_date"] = Str("audit purge_logs. ISO 8601 UTC cutoff date in the past."),
                    ["mode"] = StrEnum("audit purge_logs. 'bulk_delete' (BulkDeleteRequest) or 'partitions' (DeleteAuditDataRequest by EndDate).", ["bulk_delete", "partitions"], "bulk_delete"),
                    ["preview"] = Bool("audit purge_logs or diagnostics cleanup. Preview without submitting a BulkDelete job.", true),
                    ["job_name"] = Str("audit purge_logs or diagnostics cleanup. Optional asynchronous BulkDelete job name."),
                    ["target_type"] = StrEnum("diagnostics cleanup. Target log table.", ["plugin_traces", "system_jobs", "bulk_delete_jobs", "import_files"]),
                    ["status_filter"] = StrEnum("diagnostics cleanup or user_setting batch_detail.", ["completed_all", "succeeded", "canceled", .. Tools.Admin.UserSettingsRequest.Statuses]),
                    ["user_ids"] = StrArray("team remove_members (SystemUser GUIDs), or role assign/unassign (array of user GUIDs or emails for batch operation; do not combine with user_id)."),
                    ["team_ids"] = StrArray("role assign/unassign. Array of team GUIDs or exact team names for batch operation (do not combine with team_id)."),
                    ["columns"] = StrArray("audit set_column or search_index set_find_columns. Column logical names."),
                    ["add_columns"] = StrArray("search_index set_find_columns. Columns to add."),
                    ["remove_columns"] = StrArray("search_index set_find_columns. Columns to remove."),
                    ["custom_only"] = Bool("audit or search_index status. Show only custom tables.", false),
                    ["publish"] = Bool("audit or search_index. Publish after a supported change.", true),
                    ["enabled"] = Bool("search_index. Enable or disable search."),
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
