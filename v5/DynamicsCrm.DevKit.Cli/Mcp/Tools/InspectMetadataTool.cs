#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class InspectMetadataTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] TopLevelKeys = ["resource", "name", "filter", "detail_level", "max_records", "env"];
        private static readonly string[] TableOptionKeys = ["custom_only", "include_intersect", "names", "table_type", "include_relationships", "action", "attribute_name", "attribute_names", "option_value", "lcids"];
        private static readonly string[] SolutionComponentOptionKeys = ["include_active_layers", "active_layers_only", "component_type", "include_layer_delta", "output_path"];
        private static readonly string[] CustomControlOptionKeys = ["name_match", "kind", "data_type", "action"];
        private static readonly string[] DependencyOptionKeys = ["component_type", "object_id", "mode"];
        private static readonly string[] ComponentLayerOptionKeys = SolutionLayerInspector.OptionKeys;
        private static readonly string[] VirtualProviderOptionKeys = VirtualProviderInspector.OptionKeys;
        private static readonly string[] PageOptionKeys = ["kind", "solution_name", "action"];
        private static readonly string[] ImpactOptionKeys = ["include_sdk_dependencies", "include_forms", "include_views", "include_formulas", "include_plugins", "include_workflows", "max_items_per_category"];
        private static readonly string[] EnvDiffOptionKeys = ["compare_env", "scope", "target", "include_active_layers"];

        [McpServerTool(
            Name = "inspect_metadata",
            Title = "Inspect tables, solution components, layers, dependencies, PCF controls, pages, impact, or env diff",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Inspect Dataverse metadata. For entities/attributes use resource='tables', never execute_webapi EntityDefinitions.\n" +
            "- 'tables' (default): list or detail by top-level name, filter, detail_level (compact|standard|full), max_records. Table detail includes published capabilities, draftCapabilities and pendingPublish for one-way flags. Full includes formulas. Virtual detail includes table.virtual_events when configured. Pass options.action='get_auto_number_seed' with name and options.attribute_name to read an autonumber column's environment seed, or options.action='get_labels' (with optional attribute_name, option_value, lcids) to read localized labels per LCID.\n" +
            "- 'solution_components': filter by options.component_type, check ActiveLayer\n" +
            "- 'component_layers': layer order and unmanaged Active layer (opt-in options.include_changes / include_component_json / max_json_chars)\n" +
            "- 'virtual_providers': read-only entitydataprovider, entitydatasource, and virtual table catalog (list_providers | list_sources | detail; never exposes connection secrets)\n" +
            "- 'custom_controls': field/dataset PCF\n" +
            "- 'dependencies': component dependencies\n" +
            "- 'pages': Custom/Generative Pages and Canvas Apps\n" +
            "- 'impact': table (name) or column (name + filter) references\n" +
            "- 'env_diff': compare two .env orgs via options.compare_env and scope\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://schema_tools_guide | sections: dependencies, component_layers; table; column\n" +
            "Choices/keys: manage_schema. Solutions: manage_admin.")]
        public Task<CallToolResult> InvokeAsync(
            string? resource = "tables",
            [Description("Table/solution/PCF/role")] string? name = null,
            [Description("tables: limit attributes by prefix or comma-separated names. impact: column display/logical name")] string? filter = null,
            [Description("tables: default compact. standard adds options, lookup targets, maxLength, relationships")] string? detail_level = null,
            [Description("tables/pages: 1-500 (default 100)")] int? max_records = null,
            JsonObject? options = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            var normalizedResource = string.IsNullOrWhiteSpace(resource)
                ? "tables"
                : resource.Trim().ToLowerInvariant();

            if (normalizedResource is not ("tables" or "solution_components" or "component_layers" or "custom_controls" or "dependencies" or "pages" or "impact" or "env_diff" or "virtual_providers"))
                return Task.FromResult(Error(
                    $"Invalid resource '{resource?.Trim()}'.",
                    "Valid values: 'tables', 'solution_components', 'component_layers', 'custom_controls', 'dependencies', 'pages', 'impact', 'env_diff', 'virtual_providers'."));

            var payload = McpPayload.From(options);
            var allowedKeys = normalizedResource switch
            {
                "tables" => TableOptionKeys,
                "solution_components" => SolutionComponentOptionKeys,
                "component_layers" => ComponentLayerOptionKeys,
                "dependencies" => DependencyOptionKeys,
                "pages" => PageOptionKeys,
                "impact" => ImpactOptionKeys,
                "env_diff" => EnvDiffOptionKeys,
                "virtual_providers" => VirtualProviderOptionKeys,
                _ => CustomControlOptionKeys
            };
            var docUri = normalizedResource is "tables" or "dependencies" or "component_layers" ? "docs://schema_tools_guide" : null;
            var keyError = payload.ValidateAllowedKeys(allowedKeys, $"inspect_metadata({normalizedResource})", docUri, TopLevelKeys);
            if (keyError != null)
                return Task.FromResult(keyError);

            if (normalizedResource is "dependencies" or "component_layers")
                return InspectComponentAsync(normalizedResource, payload, env, cancellationToken);

            if (normalizedResource == "env_diff")
                return CrossEnvDiffTool.InspectAsync(connections, env, name, payload, cancellationToken);

            int[]? solutionComponentTypes = null;
            if (normalizedResource == "solution_components")
            {
                var (parsedTypes, typeError) = ParseComponentTypeFilter(payload);
                if (typeError != null)
                    return Task.FromResult(typeError);
                solutionComponentTypes = parsedTypes;
            }

            string? tablesAction = null;
            int? labelOptionValue = null;
            int[]? labelLcids = null;
            if (normalizedResource == "tables")
            {
                var rawAction = payload.GetString("action", "").Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(rawAction))
                {
                    if (rawAction is not ("get_auto_number_seed" or "get_labels"))
                        return Task.FromResult(Error(
                            $"Invalid tables action '{rawAction}'.",
                            "Omit options.action for list/detail, or pass 'get_auto_number_seed' or 'get_labels'."));

                    var disallowed = new List<string>();
                    if (!string.IsNullOrWhiteSpace(filter)) disallowed.Add("filter");
                    if (!string.IsNullOrWhiteSpace(detail_level)) disallowed.Add("detail_level");
                    if (max_records.HasValue) disallowed.Add("max_records");
                    foreach (var optKey in new[] { "custom_only", "include_intersect", "names", "table_type", "include_relationships", "attribute_names" })
                    {
                        if (payload.HasKey(optKey)) disallowed.Add($"options.{optKey}");
                    }
                    if (rawAction == "get_auto_number_seed")
                    {
                        if (payload.HasKey("option_value")) disallowed.Add("options.option_value");
                        if (payload.HasKey("lcids")) disallowed.Add("options.lcids");
                    }
                    if (disallowed.Count > 0)
                        return Task.FromResult(Error(
                            $"options.action='{rawAction}' cannot be combined with list/detail parameter(s): {string.Join(", ", disallowed)}.",
                            rawAction == "get_auto_number_seed"
                                ? "Pass only top-level name and options.attribute_name (plus optional env) for get_auto_number_seed."
                                : "Pass only top-level name and optional options.attribute_name, options.option_value, options.lcids (plus optional env) for get_labels."));

                    if (rawAction == "get_labels")
                    {
                        if (payload.TryGetNode("option_value", out var optValNode) && optValNode != null)
                        {
                            if (optValNode is not JsonValue optJsonVal || !optJsonVal.TryGetValue<int>(out var parsedOptVal))
                                return Task.FromResult(Error("options.option_value must be an integer."));
                            labelOptionValue = parsedOptVal;
                        }
                        if (payload.TryGetNode("lcids", out var lcidsNode) && lcidsNode != null)
                        {
                            if (lcidsNode is not JsonArray arr)
                                return Task.FromResult(Error("options.lcids must be an array of positive integer LCIDs."));
                            var list = new List<int>(arr.Count);
                            foreach (var item in arr)
                            {
                                if (item is not JsonValue iv || !iv.TryGetValue<int>(out var lcid) || lcid <= 0)
                                    return Task.FromResult(Error("options.lcids must contain only positive integers."));
                                list.Add(lcid);
                            }
                            labelLcids = [.. list];
                        }
                    }

                    tablesAction = rawAction;
                }
            }

            return McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    return normalizedResource switch
                    {
                        "tables" when tablesAction == "get_auto_number_seed" => await GetTablesTool.ForConnection(conn).get_auto_number_seed(
                            name ?? "",
                            payload.GetString("attribute_name", ""),
                            conn.EnvFolderName,
                            conn.EnvironmentHost).ConfigureAwait(false),

                        "tables" when tablesAction == "get_labels" => await GetTablesTool.ForConnection(conn).get_labels(
                            name ?? "",
                            payload.GetString("attribute_name", ""),
                            labelOptionValue,
                            labelLcids).ConfigureAwait(false),

                        "tables" => await RunGetTablesAsync(conn, name, filter, detail_level, max_records, payload).ConfigureAwait(false),

                        "solution_components" => new GetSolutionComponentsTool(conn.OrgService)
                        {
                            EnvironmentLabel = conn.EnvFolderName
                        }.get_solution_components(
                            name ?? "",
                            payload.GetBool("include_active_layers", false),
                            payload.GetBool("active_layers_only", false),
                            solutionComponentTypes,
                            payload.GetBool("include_layer_delta", false),
                            payload.GetString("output_path", "")),

                        "pages" => string.Equals(payload.GetString("action", ""), "detail", StringComparison.OrdinalIgnoreCase)
                            ? new GetPagesTool(conn.OrgService).get_page_detail(name ?? "")
                            : new GetPagesTool(conn.OrgService).get_pages(
                                name ?? "",
                                payload.GetString("kind", "all"),
                                payload.GetString("solution_name", ""),
                                max_records ?? 100),

                        "impact" => ImpactAnalysisTool.Inspect(conn, name, filter, payload, cancellationToken),

                        "virtual_providers" => await VirtualProviderInspector.InspectAsync(
                            conn, name, filter, max_records, payload, cancellationToken).ConfigureAwait(false),

                        _ => string.Equals(payload.GetString("action", ""), "bundle_info", StringComparison.OrdinalIgnoreCase)
                            ? new GetCustomControlsTool(conn.OrgService) { EnvironmentLabel = conn.EnvFolderName }.get_custom_control_bundle_info(name ?? "")
                            : new GetCustomControlsTool(conn.OrgService) { EnvironmentLabel = conn.EnvFolderName }.get_custom_controls(
                                name ?? "",
                                payload.GetString("name_match", "contains"),
                                payload.GetString("kind", ""),
                                payload.GetString("data_type", ""),
                                max_records)
                    };
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check options types and retry.");
                }
            }, cancellationToken);
        }

        private static Task<CallToolResult> RunGetTablesAsync(
            ConnectionBundle conn,
            string? name,
            string? filter,
            string? detailLevel,
            int? maxRecords,
            McpPayload payload)
        {
            var customOnly = payload.GetBool("custom_only", false);
            var attrNames = new List<string>();
            var singleAttr = payload.GetString("attribute_name", "").Trim();
            if (!string.IsNullOrWhiteSpace(singleAttr))
                attrNames.Add(singleAttr);
            var multiAttr = payload.GetStringArray("attribute_names");
            if (multiAttr is { Length: > 0 })
            {
                foreach (var n in multiAttr)
                {
                    if (!string.IsNullOrWhiteSpace(n))
                        attrNames.Add(n.Trim());
                }
            }

            var hasAttrFilter = attrNames.Count > 0 || customOnly;
            var includeRelationships = payload.HasKey("include_relationships")
                ? payload.GetBool("include_relationships", true)
                : !hasAttrFilter;
            var effectiveDetailLevel = !string.IsNullOrWhiteSpace(detailLevel)
                ? detailLevel!
                : (attrNames.Count > 0 ? "standard" : "compact");

            return GetTablesTool.ForConnection(conn).GetTablesAsync(
                name ?? "",
                filter ?? "",
                customOnly,
                payload.GetBool("include_intersect", false),
                payload.GetString("names", ""),
                effectiveDetailLevel,
                maxRecords ?? 100,
                payload.GetString("table_type", ""),
                includeRelationships,
                attrNames.Count > 0 ? attrNames : null);
        }

        private Task<CallToolResult> InspectComponentAsync(string resource, McpPayload options, string? env, CancellationToken cancellationToken)
        {
            if (!options.TryGetNode("component_type", out var node) || !TryReadComponentCode(node, out var componentType))
                return Task.FromResult(Error("options.component_type must be a positive 32-bit integer.",
                    "Use the Dataverse solution component type, e.g. 1 for a table or 61 for a web resource."));

            if (!Guid.TryParse(options.GetString("object_id"), out var objectId) || objectId == Guid.Empty)
                return Task.FromResult(Error("options.object_id must be a non-empty GUID.",
                    "Use the component's object ID from inspect_metadata(resource='solution_components')."));

            if (resource == "component_layers")
            {
                bool includeChanges;
                bool includeComponentJson;
                int maxJsonChars;
                try
                {
                    includeChanges = options.GetBool("include_changes", false);
                    includeComponentJson = options.GetBool("include_component_json", false);
                    maxJsonChars = options.GetInt("max_json_chars", SolutionLayerInspector.DefaultMaxJsonChars);
                }
                catch (ArgumentException ex)
                {
                    return Task.FromResult(Error(ex.Message, "Check component_layers option types and retry."));
                }

                return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    Task.FromResult(SolutionLayerInspector.Inspect(
                        conn.OrgService, componentType, objectId, cancellationToken,
                        includeChanges, includeComponentJson, maxJsonChars)),
                    cancellationToken);
            }

            var mode = options.GetString("mode", "for_delete").Trim().ToLowerInvariant();
            if (mode is not ("for_delete" or "dependent" or "required"))
                return Task.FromResult(Error($"Invalid dependency mode '{mode}'.",
                    "Valid options.mode values: 'for_delete' (default), 'dependent', 'required'."));

            return McpToolInvocation.InvokeAsync(connections, env, conn =>
                Task.FromResult(DependencyInspector.Inspect(conn.OrgService, componentType, objectId, mode)),
                cancellationToken);
        }

        private static bool TryParseComponentText(string text, out int code)
        {
            var digits = text.AsSpan().Trim();
            if (digits.StartsWith("+")) digits = digits[1..];
            code = 0;
            return !digits.ContainsAnyExceptInRange('0', '9') &&
                int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out code) && code > 0;
        }

        private static bool TryReadComponentCode(JsonNode? node, out int code)
        {
            code = 0;
            if (node is not JsonValue value) return false;
            if (value.TryGetValue<string>(out var text)) return TryParseComponentText(text, out code);
            if (value.TryGetValue<int>(out code)) return code > 0;
            // JSON Schema integers include 1.0 and 1e0. Parse the original number directly
            // so fractional values cannot round to a valid code through double conversion.
            return value.GetValueKind() == JsonValueKind.Number &&
                int.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out code) && code > 0;
        }

        private (int[]? Types, CallToolResult? Error) ParseComponentTypeFilter(McpPayload options)
        {
            if (!options.TryGetNode("component_type", out var node) || node == null)
                return (null, null);

            CallToolResult Invalid() => Error(
                "options.component_type must be a positive 32-bit integer (or comma-separated list / array of positive integers).",
                "Use Dataverse solution component type codes, e.g. 1 for Entity, 60 for SystemForm, or 61 for WebResource.");

            var distinct = new SortedSet<int>();
            if (node is JsonArray items)
            {
                if (items.Count == 0) return (null, Invalid());
                foreach (var item in items)
                {
                    if (!TryReadComponentCode(item, out var code)) return (null, Invalid());
                    distinct.Add(code);
                }
            }
            else if (node is JsonValue value && value.TryGetValue<string>(out var csv))
            {
                foreach (var part in csv.Split(','))
                {
                    if (!TryParseComponentText(part, out var code)) return (null, Invalid());
                    distinct.Add(code);
                }
            }
            else
            {
                if (!TryReadComponentCode(node, out var code)) return (null, Invalid());
                distinct.Add(code);
            }

            var result = new int[distinct.Count];
            distinct.CopyTo(result);
            return (result, null);
        }
    }
}
