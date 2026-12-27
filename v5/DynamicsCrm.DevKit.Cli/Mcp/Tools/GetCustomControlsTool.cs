using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class GetCustomControlsTool : McpToolBase
    {
        private readonly IOrganizationService _orgService;
        private readonly IMcpConnectionResolver _connections;
        internal string EnvironmentLabel { get; init; } = "default";
        internal string WorkspaceFolder { get; init; }

        public GetCustomControlsTool(IOrganizationService orgService) : this(orgService, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public GetCustomControlsTool(IOrganizationService orgService, IMcpConnectionResolver connections)
        {
            _orgService = orgService;
            _connections = connections;
        }

        [Description(
            "Find installed field or dataset PCF controls and read their manifest properties, datasets, and property sets.\n\n" +
            "WHEN TO USE:\n" +
            "- Find a field PCF by compatible bound column type, or a dataset PCF for a subgrid\n" +
            "- Look up the exact registered name and required manifest mappings before binding\n\n" +
            "RELATED TOOLS:\n" +
            "- manage_ui(resource='form') → bind, update, or unbind the PCF with manage_custom_control operations\n" +
            "- inspect_metadata(resource='tables') → inspect the Dataverse columns available for property mappings")]
        public Task<CallToolResult> InvokeAsync(
            [Description("Filter by the registered PCF name.")] string name = "",
            [Description("Name match: contains (default), prefix, or exact.")] string name_match = "contains",
            [Description("Control kind: field or dataset.")] string kind = "",
            [Description("Compatible bound field type, such as SingleLine.Text or Lookup.Simple.")] string data_type = "",
            [Description(McpToolInvocation.EnvDescription)] string env = null,
            CancellationToken cancellationToken = default) =>
            McpToolInvocation.InvokeAsync(_connections, env, conn =>
                Task.FromResult(new GetCustomControlsTool(conn.OrgService).get_custom_controls(name, name_match, kind, data_type)),
                cancellationToken);

        public CallToolResult get_custom_controls(string name = "", string name_match = "contains", string kind = "", string data_type = "", int? max_records = null)
        {
            try
            {
                var match = string.IsNullOrWhiteSpace(name_match) ? "contains" : name_match.Trim().ToLowerInvariant();
                if (match is not ("contains" or "prefix" or "exact"))
                    return Error("name_match must be contains, prefix, or exact.",
                        "Pass name_match='contains', 'prefix', or 'exact'. Omit it to use contains.");
                var targetKind = kind?.Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(targetKind) && targetKind is not ("field" or "dataset"))
                    return Error("kind must be field or dataset.",
                        "Pass kind='field' for column controls or kind='dataset' for subgrid controls. Omit it to search both.");

                var controls = new CustomControlCatalog(_orgService).Find(name, match)
                    .Where(control => control.ManifestError != null ||
                        ((string.IsNullOrEmpty(targetKind) || targetKind == control.Kind) &&
                        (string.IsNullOrWhiteSpace(data_type) || (control.Kind == "field" &&
                            control.Properties.Any(property => property.Usage == "bound" && property.Accepts(data_type.Trim()))))))
                    .ToArray();

                var totalCount = controls.Length;
                if (max_records.HasValue && max_records.Value > 0 && controls.Length > max_records.Value)
                    controls = controls.Take(max_records.Value).ToArray();

                const int offloadThreshold = 50;
                const int previewCount = 25;
                if (controls.Length > offloadThreshold)
                {
                    var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(WorkspaceFolder, EnvironmentLabel, "custom_controls");
                    var fullJson = JsonSerializer.Serialize(new CustomControlsResult(totalCount, controls), new JsonSerializerOptions { WriteIndented = true });
                    var filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, Guid.NewGuid(), "custom_controls.json", fullJson);
                    var preview = controls.Take(previewCount).ToArray();
                    return Success(
                        $"Found {totalCount} PCF control(s) (full list written to '{filePath}', showing first {preview.Length} inline).",
                        new CustomControlsResult(totalCount, preview, filePath, true),
                        hint: McpFileOffloadHint.InspectFile(filePath));
                }

                return Success($"Found {totalCount} PCF control(s).", new CustomControlsResult(totalCount, controls));
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        public CallToolResult get_custom_control_bundle_info(string nameOrId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(nameOrId))
                    return Error("nameOrId is required.", "Pass a customcontrol GUID or exact registered PCF name.");

                var extracted = Guid.TryParse(nameOrId.Trim(), out var id) && id != Guid.Empty
                    ? Pcf.PcfExtractor.Extract(_orgService, id)
                    : Pcf.PcfExtractor.ExtractByName(_orgService, nameOrId.Trim());

                var analysis = Pcf.PcfReverseHelper.AnalyzeBundle(extracted);

                return Success(
                    $"Extracted PCF '{extracted.Name}' ({extracted.Assets.Count} asset(s), recommended: {analysis.RecommendedStrategy}).",
                    new
                    {
                        resource = "custom_controls",
                        mode = "bundle_info",
                        id = extracted.CustomControlId,
                        name = extracted.Name,
                        @namespace = extracted.Namespace,
                        constructor = extracted.Constructor,
                        version = extracted.Version,
                        isManaged = extracted.IsManaged,
                        assets = extracted.Assets.Select(a => new
                        {
                            webResourceName = a.WebResourceName,
                            relativePath = a.RelativePath,
                            bytes = a.Content.Length
                        }).ToArray(),
                        bundleAnalysis = new
                        {
                            hasBundleJs = analysis.HasBundleJs,
                            bundleBytes = analysis.BundleBytes,
                            hasSourceMap = analysis.HasSourceMap,
                            hasInlineSourceMap = analysis.HasInlineSourceMap,
                            isWebpackBundle = analysis.IsWebpackBundle,
                            isHeavilyObfuscated = analysis.IsHeavilyObfuscated,
                            recommendedStrategy = analysis.RecommendedStrategy,
                            obfuscationSignals = analysis.ObfuscationSignals,
                            notes = analysis.Notes
                        }
                    });
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

    internal sealed record CustomControlsResult(
        [property: JsonPropertyName("totalCount")] int TotalCount,
        [property: JsonPropertyName("customControls")] CustomControlDefinition[] CustomControls,
        [property: JsonPropertyName("filePath"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string FilePath = null,
        [property: JsonPropertyName("truncated"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Truncated = null);
    }
}
