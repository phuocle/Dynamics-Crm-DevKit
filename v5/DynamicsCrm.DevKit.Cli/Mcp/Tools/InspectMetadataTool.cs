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
        private static readonly string[] TableOptionKeys = ["custom_only", "include_intersect", "names"];
        private static readonly string[] SolutionComponentOptionKeys = ["include_active_layers", "active_layers_only"];
        private static readonly string[] CustomControlOptionKeys = ["name_match", "kind", "data_type"];
        private static readonly string[] DependencyOptionKeys = ["component_type", "object_id", "mode"];
        private static readonly string[] ComponentLayerOptionKeys = ["component_type", "object_id"];
        private static readonly string[] PageOptionKeys = ["kind", "solution_name"];

        [McpServerTool(
            Name = "inspect_metadata",
            Title = "Inspect tables, solution components, layers, dependencies, or installed PCF controls",
            ReadOnly = true,
            Idempotent = true,
            Destructive = false,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Inspect Dataverse static metadata catalogs. Always use resource='tables' for entity/attribute metadata (do NOT call execute_webapi with EntityDefinitions).\n\n" +
            "RESOURCES:\n" +
            "- 'tables' (default): list tables (name empty) or inspect entity attributes, relationships, alternate keys, and formula clone metadata (name set; detail_level='full' for formulas/cascades)\n" +
            "- 'solution_components': list components in a named solution with optional ActiveLayer (unmanaged) checks\n" +
            "- 'component_layers': list the solution layers for one component from top to base and identify the unmanaged Active layer\n" +
            "- 'custom_controls': discover installed field or dataset PCF controls and manifest properties\n" +
            "- 'dependencies': inspect solution component dependencies (for_delete, dependent, required)\n" +
            "- 'pages': discover Custom Pages, Generative Pages, and Canvas Apps (canvasapp) for MDA SiteMap/App wiring (options: kind='all'|'custom_page'|'generative_page'|'canvas_app', solution_name)\n\n" +
            "Read docs://schema_tools_guide (sections: dependencies, component_layers, table, column) for schema rules before modifying metadata.")]
        public Task<CallToolResult> InvokeAsync(
            [Description("'tables' (default), 'solution_components', 'component_layers', 'custom_controls', or 'dependencies'.")] string? resource = "tables",
            [Description("tables: entity logical/display name (empty = list). solution_components: required solution unique/display name. custom_controls: optional PCF name filter.")] string? name = null,
            [Description("tables only: list keyword filter, or detail attribute prefix/word-boundary filter.")] string? filter = null,
            [Description("tables detail only: 'compact' (default), 'standard', or 'full'.")] string? detail_level = null,
            [Description("tables list only: 1-500 (default 100).")] int? max_records = null,
            [Description("Resource-specific options. tables: {custom_only, include_intersect, names}. solution_components: {include_active_layers, active_layers_only}. component_layers: {component_type (integer), object_id (component GUID)}. custom_controls: {name_match ('contains'|'prefix'|'exact'), kind ('field'|'dataset'), data_type}. dependencies: {component_type (integer), object_id (component GUID), mode ('for_delete' default|'dependent'|'required')}.")] JsonObject? options = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            var normalizedResource = string.IsNullOrWhiteSpace(resource)
                ? "tables"
                : resource.Trim().ToLowerInvariant();

            if (normalizedResource is not ("tables" or "solution_components" or "component_layers" or "custom_controls" or "dependencies" or "pages"))
                return Task.FromResult(Error(
                    $"Invalid resource '{resource?.Trim()}'.",
                    "Valid values: 'tables', 'solution_components', 'component_layers', 'custom_controls', 'dependencies', 'pages'."));

            var payload = McpPayload.From(options);
            var allowedKeys = normalizedResource switch
            {
                "tables" => TableOptionKeys,
                "solution_components" => SolutionComponentOptionKeys,
                "component_layers" => ComponentLayerOptionKeys,
                "dependencies" => DependencyOptionKeys,
                "pages" => PageOptionKeys,
                _ => CustomControlOptionKeys
            };
            var docUri = normalizedResource is "tables" or "dependencies" or "component_layers" ? "docs://schema_tools_guide" : null;
            var keyError = payload.ValidateAllowedKeys(allowedKeys, $"inspect_metadata({normalizedResource})", docUri);
            if (keyError != null)
                return Task.FromResult(keyError);

            if (normalizedResource is "dependencies" or "component_layers")
                return InspectComponentAsync(normalizedResource, payload, env, cancellationToken);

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
                            max_records ?? 100).ConfigureAwait(false),

                        "solution_components" => new GetSolutionComponentsTool(conn.OrgService).get_solution_components(
                            name ?? "",
                            payload.GetBool("include_active_layers", false),
                            payload.GetBool("active_layers_only", false)),

                        "pages" => new GetPagesTool(conn.OrgService).get_pages(
                            name ?? "",
                            payload.GetString("kind", "all"),
                            payload.GetString("solution_name", ""),
                            max_records ?? 100),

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
