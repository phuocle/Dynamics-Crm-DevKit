#nullable enable
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp
{
    /// <summary>
    /// Enriches MCP tool InputSchema definitions after SDK reflection generation:
    /// 1. Marks truly mandatory parameters as required.
    /// 2. Adds JSON Schema enum constraints for fixed-value string parameters.
    /// 3. Adds additionalProperties: true and common optional property type hints
    ///    to dynamic payload/options objects so strict MCP clients do not inject
    ///    synthetic placeholder fields (such as required: ["reason"]).
    /// </summary>
    internal static class McpInputSchemaEnricher
    {
        private sealed record ToolSchemaSpec(
            string[] Required,
            Dictionary<string, string[]> Enums,
            string? ObjectParamName = null,
            Dictionary<string, Func<JsonObject>>? ObjectProperties = null);

        private static JsonObject Str(string? desc = null) => Prop("string", desc);
        private static JsonObject Bool(string? desc = null) => Prop("boolean", desc);
        private static JsonObject Int(string? desc = null) => Prop("integer", desc);
        private static JsonObject StrArray(string? desc = null)
        {
            var obj = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject { ["type"] = "string" }
            };
            if (!string.IsNullOrWhiteSpace(desc)) obj["description"] = desc;
            return obj;
        }
        private static JsonObject AnyJson(string? desc = null)
        {
            var obj = new JsonObject
            {
                ["type"] = new JsonArray("object", "array", "string")
            };
            if (!string.IsNullOrWhiteSpace(desc)) obj["description"] = desc;
            return obj;
        }
        private static JsonObject Obj(string? desc = null)
        {
            var obj = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = true
            };
            if (!string.IsNullOrWhiteSpace(desc)) obj["description"] = desc;
            return obj;
        }
        private static JsonObject Prop(string type, string? desc)
        {
            var obj = new JsonObject { ["type"] = type };
            if (!string.IsNullOrWhiteSpace(desc)) obj["description"] = desc;
            return obj;
        }

        private static readonly Dictionary<string, ToolSchemaSpec> Specs = new(StringComparer.Ordinal)
        {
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
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["custom_only"] = () => Bool("tables: filter custom tables only."),
                    ["include_intersect"] = () => Bool("tables: include N:N intersect tables."),
                    ["names"] = () => StrArray("tables: list of table logical names."),
                    ["table_type"] = () => Str("tables: 'standard', 'virtual', 'elastic', or 'activity'."),
                    ["include_active_layers"] = () => Bool("solution_components/env_diff: check unmanaged ActiveLayer."),
                    ["active_layers_only"] = () => Bool("solution_components: return only active-layer components."),
                    ["component_type"] = () => Str("component_layers/dependencies: component type name or integer code."),
                    ["object_id"] = () => Str("component_layers/dependencies: target component GUID."),
                    ["mode"] = () => Str("dependencies: 'for_delete', 'dependent', or 'required'."),
                    ["compare_env"] = () => Str("env_diff: target .env group ID or alias to compare against."),
                    ["scope"] = () => Str("env_diff: 'solution', 'table', 'env_vars', or 'roles'."),
                    ["max_items_per_category"] = () => Int("impact: cap items returned per category.")
                }),

            ["inspect_automation"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["plugins", "workflows", "flows", "bpfs", "business_rules", "slas", "duplicate_rules", "messages"]
                },
                ObjectParamName: "options",
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["mode"] = () => Str("workflows: inspection mode."),
                    ["action"] = () => Str("flows: flow inspection action."),
                    ["include_definition"] = () => Bool("flows: include full flow JSON definition."),
                    ["include_stages"] = () => Bool("bpfs: include BPF stage details."),
                    ["include_custom_actions"] = () => Bool("messages: include custom actions/APIs."),
                    ["minutes_ago"] = () => Int("flows: filter recent runs within N minutes."),
                    ["owner_filter"] = () => Str("flows: filter by owner name."),
                    ["status_filter"] = () => Str("flows: filter by run status.")
                }),

            ["inspect_diagnostics"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["audit", "plugin_traces", "system_jobs", "record_access", "poa_report", "health_check"]
                },
                ObjectParamName: "options",
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["user_filter"] = () => Str("audit: filter by user name or GUID."),
                    ["operation"] = () => Str("audit: filter by audit operation."),
                    ["attribute_name"] = () => Str("audit: filter by attribute logical name."),
                    ["from_date"] = () => Str("audit: ISO-8601 start date."),
                    ["to_date"] = () => Str("audit: ISO-8601 end date."),
                    ["type_name"] = () => Str("plugin_traces: plugin class/type name filter."),
                    ["message_name"] = () => Str("plugin_traces: SDK message name filter."),
                    ["status"] = () => Str("system_jobs: job status filter."),
                    ["user_id"] = () => Str("record_access: user GUID."),
                    ["team_id"] = () => Str("record_access: team GUID."),
                    ["solution_name"] = () => Str("health_check: solution unique or display name."),
                    ["checks"] = () => StrArray("health_check: subset of check names to run.")
                }),

            ["manage_schema"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["table", "column", "relationship", "key", "choice"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["display_name"] = () => Str("Display name for table/column/choice."),
                    ["description"] = () => Str("Description text."),
                    ["data_type"] = () => Str("column: Dataverse column data type."),
                    ["required_level"] = () => Str("column: 'None', 'Recommended', or 'ApplicationRequired'."),
                    ["max_length"] = () => Int("column: maximum string/memo length."),
                    ["options"] = () => AnyJson("choice/column: option items array or JSON string."),
                    ["key_attributes"] = () => StrArray("key: logical names of alternate key columns."),
                    ["dry_run"] = () => Bool("Preview changes without mutating Dataverse."),
                    ["publish"] = () => Bool("Publish customizations after change.")
                }),

            ["manage_ui"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["form", "dashboard", "theme", "view", "chart", "app", "offline_profile"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["dry_run"] = () => Bool("Preview without writing (defaults true on destructive/high-impact UI actions)."),
                    ["form_type"] = () => Int("form: 2 (Main), 6 (Quick View), 7 (Quick Create), 11 (Card)."),
                    ["include_formxml"] = () => Bool("form/dashboard: include raw FormXML in detail response."),
                    ["formxml"] = () => Str("form/dashboard: inline FormXML or file path."),
                    ["operations"] = () => AnyJson("form/app: structured edit operations array or JSON string."),
                    ["role_ids"] = () => StrArray("form/app set_roles: desired Security Role GUIDs."),
                    ["is_fallback"] = () => Bool("form set_roles: enable fallback for everyone."),
                    ["form_ids"] = () => StrArray("form set_order / app components: Form GUID array."),
                    ["state"] = () => Str("form/view set_state: 'active' or 'inactive'."),
                    ["new_name"] = () => Str("form/view/theme copy: new artifact name."),
                    ["is_personal_view"] = () => Bool("view: true for personal userquery, false for system savedquery."),
                    ["fetchxml"] = () => Str("view: FetchXML query."),
                    ["layoutxml"] = () => Str("view: LayoutXML definition."),
                    ["cell_updates_json"] = () => AnyJson("view: column cell updates array/object or JSON string."),
                    ["publish"] = () => Bool("view/chart: publish after change."),
                    ["view_ids"] = () => StrArray("app components: View GUID array."),
                    ["dashboard_ids"] = () => StrArray("app components: Dashboard GUID array."),
                    ["chart_ids"] = () => StrArray("app components: Chart GUID array."),
                    ["setting_name"] = () => Str("app get_settings/set_setting: setting unique name."),
                    ["max_records"] = () => Int("app/offline_profile: max items to return.")
                }),

            ["manage_commanding"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["ribbon", "command"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["dry_run"] = () => Bool("Preview without mutating Dataverse."),
                    ["operations"] = () => AnyJson("ribbon update: operations array or JSON string."),
                    ["items"] = () => AnyJson("command: flyout/split items array or JSON string."),
                    ["app_unique_name"] = () => Str("command: target Model-Driven App unique name."),
                    ["location"] = () => Str("ribbon/command: command bar location (e.g. Form, MainGrid, SubGrid)."),
                    ["label"] = () => Str("Button display label."),
                    ["publish"] = () => Bool("Publish customizations after change.")
                }),

            ["manage_logic"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["custom_api", "function", "flow", "workflow", "business_rule", "bpf"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["dry_run"] = () => Bool("Preview without mutating Dataverse."),
                    ["display_name"] = () => Str("custom_api/function: display name."),
                    ["description"] = () => Str("Description text."),
                    ["request_parameters"] = () => AnyJson("custom_api: request parameters array or JSON string."),
                    ["response_properties"] = () => AnyJson("custom_api: response properties array or JSON string."),
                    ["definition_json"] = () => AnyJson("function: definition object or JSON string."),
                    ["arguments_json"] = () => AnyJson("function invoke: arguments object or JSON string.")
                }),

            ["manage_assets"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["webresource", "report"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["file_path"] = () => Str("Local file path for upload/download."),
                    ["content"] = () => Str("Inline text or base64 content."),
                    ["display_name"] = () => Str("Display name."),
                    ["description"] = () => Str("Description text."),
                    ["webresource_type"] = () => Str("webresource: type (e.g. 'js', 'html', 'css', 'xml', 'png', 'svg')."),
                    ["publish"] = () => Bool("Publish after create/update/delete."),
                    ["dry_run"] = () => Bool("Preview without mutating Dataverse.")
                }),

            ["manage_data"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["record", "bulk", "file", "deleted", "demo"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["fields_json"] = () => AnyJson("record create/update: field map JSON object (or JSON string)."),
                    ["records_json"] = () => AnyJson("bulk upsert: JSON array of records (or JSON string / .json / .csv file path)."),
                    ["columns"] = () => StrArray("record read: column logical names to retrieve."),
                    ["record_ids"] = () => StrArray("bulk delete / deleted restore: array of record GUIDs."),
                    ["preview"] = () => Bool("bulk delete / delete_job: true (default) previews without deleting."),
                    ["dry_run"] = () => Bool("record set_state: preview without mutating."),
                    ["bypass_custom_logic"] = () => Bool("Skip custom sync/async plugins/workflows (requires System Administrator)."),
                    ["fetchxml"] = () => Str("bulk delete_job: FetchXML filter for server-side async BulkDeleteRequest."),
                    ["entity_name"] = () => Str("bulk delete_job: exact table logical name."),
                    ["job_id"] = () => Str("bulk delete_job_status: async bulk delete job GUID."),
                    ["batch_size"] = () => Int("bulk delete: batch size (default 25)."),
                    ["max_parallelism"] = () => Int("bulk upsert/delete: concurrency level."),
                    ["importsequencenumber"] = () => Int("bulk delete: positive integer import sequence number."),
                    ["send_email"] = () => Bool("bulk delete_job: send completion email (default false)."),
                    ["user_id"] = () => Str("record share/unshare: target User GUID."),
                    ["team_id"] = () => Str("record share/unshare: target Team GUID."),
                    ["access_rights"] = () => StrArray("record share: access rights array (defaults to Read)."),
                    ["column_name"] = () => Str("file: file/image column logical name."),
                    ["file_path"] = () => Str("file: local file path for upload/download."),
                    ["count"] = () => Int("demo: number of demo records to generate."),
                    ["max_records"] = () => Int("deleted list: max records to return.")
                }),

            ["manage_admin"] = new(
                Required: ["resource"],
                Enums: new(StringComparer.Ordinal)
                {
                    ["resource"] = ["role", "field_security", "env_var", "org_setting", "publisher", "solution", "connection_ref", "audit", "search_index", "publish"]
                },
                ObjectParamName: "payload",
                ObjectProperties: new(StringComparer.Ordinal)
                {
                    ["dry_run"] = () => Bool("Preview without mutating Dataverse."),
                    ["value"] = () => AnyJson("env_var/org_setting: value to set."),
                    ["privileges"] = () => AnyJson("role: privileges array/object or JSON string."),
                    ["user_id"] = () => Str("role/field_security assign/unassign: User GUID."),
                    ["team_id"] = () => Str("role/field_security assign/unassign: Team GUID."),
                    ["file_path"] = () => Str("solution export/import: local .zip file path."),
                    ["managed"] = () => Bool("solution export: true for managed, false for unmanaged."),
                    ["all"] = () => Bool("publish: true to publish all customizations."),
                    ["entities"] = () => StrArray("publish: logical names of entities to publish."),
                    ["enabled"] = () => Bool("audit/search_index: enable or disable flag."),
                    ["max_records"] = () => Int("list actions: max items to return.")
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

            // 3. Enrich dynamic object parameters (payload / options) with additionalProperties + common property hints.
            if (!string.IsNullOrEmpty(spec.ObjectParamName)
                && properties[spec.ObjectParamName] is JsonObject objParam)
            {
                objParam["type"] = "object";
                objParam.Remove("default");
                objParam["additionalProperties"] = true;

                if (spec.ObjectProperties is { Count: > 0 })
                {
                    var objProps = new JsonObject();
                    foreach (var (key, factory) in spec.ObjectProperties)
                        objProps[key] = factory();
                    objParam["properties"] = objProps;
                }
            }

            // 4. Special-case execute_webapi body & headers so clients know object/array/string are supported.
            if (protocolTool.Name == "execute_webapi")
            {
                if (properties["body"] is JsonObject bodyProp)
                {
                    bodyProp["type"] = new JsonArray("object", "array", "string");
                    bodyProp.Remove("default");
                }
                if (properties["headers"] is JsonObject headersProp)
                {
                    headersProp["type"] = new JsonArray("object", "string");
                    headersProp["additionalProperties"] = new JsonObject { ["type"] = "string" };
                    headersProp.Remove("default");
                }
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
