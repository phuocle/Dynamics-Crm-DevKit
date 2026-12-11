#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class InspectMetadataTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] TableOptionKeys = ["custom_only", "include_intersect", "names", "table_type"];
        private static readonly string[] SolutionComponentOptionKeys = ["include_active_layers", "active_layers_only"];
        private static readonly string[] CustomControlOptionKeys = ["name_match", "kind", "data_type"];
        private static readonly string[] DependencyOptionKeys = ["component_type", "object_id", "mode"];
        private static readonly string[] ComponentLayerOptionKeys = ["component_type", "object_id"];
        private static readonly string[] PageOptionKeys = ["kind", "solution_name"];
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
            "Inspect Dataverse static metadata catalogs. Always use resource='tables' for entity/attribute metadata (do NOT call execute_webapi with EntityDefinitions).\n\n" +
            "RESOURCES:\n" +
            "- 'tables' (default): list tables (name empty) or inspect attributes, relationships, keys, and formulas (detail_level='full')\n" +
            "- 'solution_components': list solution components with optional ActiveLayer checks\n" +
            "- 'component_layers': list solution layers for one component and identify unmanaged Active layer\n" +
            "- 'custom_controls': discover installed field/dataset PCF controls\n" +
            "- 'dependencies': inspect component dependencies (for_delete, dependent, required)\n" +
            "- 'pages': discover Custom/Generative Pages and Canvas Apps (canvasapp)\n" +
            "- 'impact': where-used blast radius for a table (name) or column (name + filter) across forms, views, formulas, plugins, workflows, keys, dependencies\n" +
            "- 'env_diff': compare two .env orgs (options.compare_env, scope='solution'|'table'|'env_vars'|'roles')\n\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://schema_tools_guide | sections: dependencies, component_layers, table, column\n" +
            "Cross-refs: Global Choices/Alternate Keys -> manage_schema(resource='choice'|'key', action='list'|'detail'); Solutions list/detail -> manage_admin(resource='solution', action='list'|'detail').")]
        public Task<CallToolResult> InvokeAsync(
            [Description("'tables' (default), 'solution_components', 'component_layers', 'custom_controls', 'dependencies', 'pages', 'impact', or 'env_diff'.")] string? resource = "tables",
            [Description("Entity/solution/PCF/role name depending on resource.")] string? name = null,
            [Description("tables: list/attribute filter. impact: optional column logical/display name.")] string? filter = null,
            [Description("tables detail only: 'compact' (default), 'standard' (includes picklist options, lookupTargets, maxLength, relationships), or 'full'.")] string? detail_level = null,
            [Description("tables/pages list cap: 1-500 (default 100).")] int? max_records = null,
            [Description("Resource options. tables: {custom_only, include_intersect, names, table_type ('standard'|'virtual'|'elastic'|'activity')}. solution_components: {include_active_layers, active_layers_only}. component_layers: {component_type, object_id}. custom_controls: {name_match, kind, data_type}. dependencies: {component_type, object_id, mode}. pages: {kind, solution_name}. impact: {include_sdk_dependencies, include_forms, include_views, include_formulas, include_plugins, include_workflows, max_items_per_category}. env_diff: {compare_env, scope, target, include_active_layers}.")] JsonObject? options = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            var normalizedResource = string.IsNullOrWhiteSpace(resource)
                ? "tables"
                : resource.Trim().ToLowerInvariant();

            if (normalizedResource is not ("tables" or "solution_components" or "component_layers" or "custom_controls" or "dependencies" or "pages" or "impact" or "env_diff"))
                return Task.FromResult(Error(
                    $"Invalid resource '{resource?.Trim()}'.",
                    "Valid values: 'tables', 'solution_components', 'component_layers', 'custom_controls', 'dependencies', 'pages', 'impact', 'env_diff'."));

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
                _ => CustomControlOptionKeys
            };
            var docUri = normalizedResource is "tables" or "dependencies" or "component_layers" ? "docs://schema_tools_guide" : null;
            var keyError = payload.ValidateAllowedKeys(allowedKeys, $"inspect_metadata({normalizedResource})", docUri);
            if (keyError != null)
                return Task.FromResult(keyError);

            if (normalizedResource is "dependencies" or "component_layers")
                return InspectComponentAsync(normalizedResource, payload, env, cancellationToken);

            if (normalizedResource == "env_diff")
                return CrossEnvDiffTool.InspectAsync(connections, env, name, payload, cancellationToken);

            return McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    return normalizedResource switch
                    {
                        "tables" => await new GetTablesTool(conn.Metadata).get_tables(
                            name ?? "",
                            filter ?? "",
                            payload.GetBool("custom_only", false),
                            payload.GetBool("include_intersect", false),
                            payload.GetString("names", ""),
                            detail_level ?? "compact",
                            max_records ?? 100,
                            payload.GetString("table_type", "")).ConfigureAwait(false),

                        "solution_components" => new GetSolutionComponentsTool(conn.OrgService).get_solution_components(
                            name ?? "",
                            payload.GetBool("include_active_layers", false),
                            payload.GetBool("active_layers_only", false)),

                        "pages" => new GetPagesTool(conn.OrgService).get_pages(
                            name ?? "",
                            payload.GetString("kind", "all"),
                            payload.GetString("solution_name", ""),
                            max_records ?? 100),

                        "impact" => ImpactAnalysisTool.Inspect(conn, name, filter, payload, cancellationToken),

                        _ => new GetCustomControlsTool(conn.OrgService).get_custom_controls(
                            name ?? "",
                            payload.GetString("name_match", "contains"),
                            payload.GetString("kind", ""),
                            payload.GetString("data_type", ""))
                    };
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check options types and retry.");
                }
            }, cancellationToken);
        }

        private Task<CallToolResult> InspectComponentAsync(string resource, McpPayload options, string? env, CancellationToken cancellationToken)
        {
            long? componentType;
            try
            {
                componentType = options.GetNullableLong("component_type");
            }
            catch (ArgumentException)
            {
                componentType = null;
            }

            if (componentType is not (>= 1 and <= int.MaxValue))
                return Task.FromResult(Error("options.component_type must be a positive 32-bit integer.",
                    "Use the Dataverse solution component type, e.g. 1 for a table or 61 for a web resource."));

            if (!Guid.TryParse(options.GetString("object_id"), out var objectId) || objectId == Guid.Empty)
                return Task.FromResult(Error("options.object_id must be a non-empty GUID.",
                    "Use the component's object ID from inspect_metadata(resource='solution_components')."));

            if (resource == "component_layers")
                return McpToolInvocation.InvokeAsync(connections, env, conn =>
                    Task.FromResult(SolutionLayerInspector.Inspect(conn.OrgService, (int)componentType.Value, objectId, cancellationToken)),
                    cancellationToken);

            var mode = options.GetString("mode", "for_delete").Trim().ToLowerInvariant();
            if (mode is not ("for_delete" or "dependent" or "required"))
                return Task.FromResult(Error($"Invalid dependency mode '{mode}'.",
                    "Valid options.mode values: 'for_delete' (default), 'dependent', 'required'."));

            return McpToolInvocation.InvokeAsync(connections, env, conn =>
                Task.FromResult(DependencyInspector.Inspect(conn.OrgService, (int)componentType.Value, objectId, mode)),
                cancellationToken);
        }
    }
}
