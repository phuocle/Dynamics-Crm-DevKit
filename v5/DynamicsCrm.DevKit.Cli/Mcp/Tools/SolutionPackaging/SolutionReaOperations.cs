#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.CanvasApp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Pcf;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Plugin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    /// <summary>
    /// End-to-end MCP tool router for Solution REA (Managed -> Unmanaged) operations exposed via
    /// <c>manage_admin(resource='solution', action='rea_*', ...)</c>.
    /// Wires all Phase 2–9 engines into live MCP calls with server-side preflight validation,
    /// checkpoint manifest binding, interactive confirmation, and dry-run protection (P0-01, P1-09).
    /// </summary>
    internal static class SolutionReaOperations
    {
        private static readonly HashSet<string> SystemSolutions = new(StringComparer.OrdinalIgnoreCase)
        {
            "Default", "Active", "Basic", "System"
        };

        private static readonly HashSet<string> SupportedActions = new(StringComparer.OrdinalIgnoreCase)
        {
            "rea_preflight",
            "rea_layer_delta",
            "rea_canvas_app",
            "rea_pcf",
            "rea_plugin",
            "rea_scan_guids",
            "rea_connector",
            "rea_replay_config"
        };

        public static bool Handles(string? normalizedAction) =>
            !string.IsNullOrWhiteSpace(normalizedAction) && SupportedActions.Contains(normalizedAction);

        public static bool LooksLikeRawConnectionString(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;
            var v = value.Trim();
            return v.Contains(';') ||
                   v.Contains("://", StringComparison.Ordinal) ||
                   v.Contains("AuthType=", StringComparison.OrdinalIgnoreCase) ||
                   v.Contains("ClientSecret=", StringComparison.OrdinalIgnoreCase) ||
                   v.Contains("Password=", StringComparison.OrdinalIgnoreCase) ||
                   v.Contains("Url=", StringComparison.OrdinalIgnoreCase);
        }

        public static async Task<CallToolResult> RunAsync(
            IMcpConnectionResolver connections,
            string action,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(connections);
            ArgumentNullException.ThrowIfNull(payload);

            var normalized = action.Trim().ToLowerInvariant();
            try
            {
                return normalized switch
                {
                    "rea_preflight" => await RunPreflightAsync(connections, target, solutionName, payload, cancellationToken).ConfigureAwait(false),
                    "rea_layer_delta" => await RunLayerDeltaAsync(connections, target, solutionName, payload, defaultEnv, cancellationToken).ConfigureAwait(false),
                    "rea_canvas_app" => await RunCanvasAppAsync(connections, target, solutionName, payload, defaultEnv, askUser, cancellationToken).ConfigureAwait(false),
                    "rea_pcf" => await RunPcfAsync(connections, target, solutionName, payload, defaultEnv, askUser, cancellationToken).ConfigureAwait(false),
                    "rea_plugin" => await RunPluginAsync(connections, target, solutionName, payload, defaultEnv, cancellationToken).ConfigureAwait(false),
                    "rea_scan_guids" => RunScanGuids(payload),
                    "rea_connector" => await RunConnectorAsync(connections, target, solutionName, payload, defaultEnv, askUser, cancellationToken).ConfigureAwait(false),
                    "rea_replay_config" => await RunReplayConfigAsync(connections, solutionName, payload, defaultEnv, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error($"Unsupported Solution REA action '{action}'.")
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Solution REA '{normalized}' failed: {ex.Message}");
            }
        }

        // ── 1. Mandatory Server-Side Pre-Flight Fast-Fail Gate (P1-09) ────────
        private static async Task<CallToolResult> RunPreflightAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var sourceEnv = payload.GetNullableString("source_env")?.Trim();
            var targetEnv = payload.GetNullableString("target_env")?.Trim();
            var srcSolutionName = (payload.GetNullableString("source_solution") ?? target ?? solutionName)?.Trim();
            var targetSolutionName = (payload.GetNullableString("target_solution") ?? solutionName ?? srcSolutionName)?.Trim();
            var checkpointRoot = payload.GetNullableString("checkpoint_dir")?.Trim();
            var allowReuseUnmanaged = payload.GetBool("allow_reuse_unmanaged", false);

            if (string.IsNullOrWhiteSpace(sourceEnv) || string.IsNullOrWhiteSpace(targetEnv))
                return McpToolResults.Error("payload.source_env and payload.target_env (.env aliases) are required for 'rea_preflight'.");

            if (LooksLikeRawConnectionString(sourceEnv) || LooksLikeRawConnectionString(targetEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden. Pass configured .env aliases from get_context(action='connections').");

            if (string.IsNullOrWhiteSpace(srcSolutionName))
                return McpToolResults.Error("Source Managed Solution unique name is required (target or payload.source_solution).");

            if (SystemSolutions.Contains(srcSolutionName))
                return McpToolResults.Error($"System solution '{srcSolutionName}' cannot be converted via Solution REA.");

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
            var dstConn = await connections.ResolveAsync(targetEnv, cancellationToken).ConfigureAwait(false);

            // Fail-closed: target must not be dry-run / mutation-blocked
            if (dstConn.Options.DryRun || dstConn.Context.MutationsBlocked)
                return McpToolResults.Error($"Target environment '{targetEnv}' is in dry-run / mutations-blocked mode. Cannot run Solution REA writes.");

            // Resolve actual Organization IDs (prevents distinct aliases pointing to the SAME org!)
            var srcOrgId = ResolveOrganizationId(srcConn.OrgService);
            var dstOrgId = ResolveOrganizationId(dstConn.OrgService);
            if (srcOrgId != Guid.Empty && dstOrgId != Guid.Empty && srcOrgId == dstOrgId)
                return McpToolResults.Error(
                    $"source_env '{sourceEnv}' and target_env '{targetEnv}' resolve to the SAME Dataverse organization ({srcOrgId:D}). Refusing REA to prevent mutating the source org.");

            if (!string.IsNullOrWhiteSpace(srcConn.EnvironmentHost) &&
                !string.IsNullOrWhiteSpace(dstConn.EnvironmentHost) &&
                string.Equals(srcConn.EnvironmentHost, dstConn.EnvironmentHost, StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error(
                    $"source_env '{sourceEnv}' and target_env '{targetEnv}' share the same host '{srcConn.EnvironmentHost}'.");

            // Verify source solution exists & is Managed
            var srcSol = FindSolution(srcConn.OrgService, srcSolutionName);
            if (srcSol == null)
                return McpToolResults.Error($"Managed Solution '{srcSolutionName}' was not found on '{sourceEnv}'.");

            var srcIsManaged = srcSol.GetAttributeValue<bool>("ismanaged");
            if (!srcIsManaged)
                return McpToolResults.Error(
                    $"Solution '{srcSolutionName}' on '{sourceEnv}' is already UNMANAGED (ismanaged=false). Use manage_admin(resource='solution', action='export') directly instead of Solution REA.");

            var srcVersion = srcSol.GetAttributeValue<string>("version") ?? "1.0.0.0";

            // Verify target solution collision rules
            var dstSol = FindSolution(dstConn.OrgService, targetSolutionName!);
            if (dstSol != null && dstSol.GetAttributeValue<bool>("ismanaged"))
                return McpToolResults.Error(
                    $"Target solution '{targetSolutionName}' already exists as a MANAGED solution on '{targetEnv}'. Refusing REA.");

            // Checkpoint manifest binding (P1-09)
            var checkpointDir = string.IsNullOrWhiteSpace(checkpointRoot)
                ? null
                : Path.GetFullPath(checkpointRoot);
            var resumedFromCheckpoint = false;

            if (!string.IsNullOrWhiteSpace(checkpointDir))
            {
                var manifestPath = Path.Combine(checkpointDir, "manifest.json");
                if (File.Exists(manifestPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                    var root = doc.RootElement;
                    var boundSrcOrg = root.TryGetProperty("sourceOrgId", out var p1) ? p1.GetString() : null;
                    var boundDstOrg = root.TryGetProperty("targetOrgId", out var p2) ? p2.GetString() : null;
                    var boundSrcSolId = root.TryGetProperty("sourceSolutionId", out var p3) ? p3.GetString() : null;
                    var boundDstName = root.TryGetProperty("targetSolutionName", out var p4) ? p4.GetString() : null;

                    if (!string.Equals(boundSrcOrg, srcOrgId.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(boundDstOrg, dstOrgId.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(boundSrcSolId, srcSol.Id.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(boundDstName, targetSolutionName, StringComparison.OrdinalIgnoreCase))
                    {
                        return McpToolResults.Error(
                            $"Checkpoint manifest at '{manifestPath}' is bound to a different source/target org or solution. Refusing cross-environment resume.");
                    }
                    resumedFromCheckpoint = true;
                }
                else
                {
                    if (dstSol != null && !allowReuseUnmanaged)
                        return McpToolResults.Error(
                            $"Unmanaged solution '{targetSolutionName}' already exists on '{targetEnv}' with no existing checkpoint manifest. Pass payload.allow_reuse_unmanaged=true to reuse it explicitly.");

                    Directory.CreateDirectory(checkpointDir);
                    File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
                    {
                        sourceEnv,
                        targetEnv,
                        sourceOrgId = srcOrgId.ToString("D"),
                        targetOrgId = dstOrgId.ToString("D"),
                        sourceSolutionId = srcSol.Id.ToString("D"),
                        sourceSolutionName = srcSolutionName,
                        sourceVersion = srcVersion,
                        targetSolutionName,
                        createdAtUtc = DateTimeOffset.UtcNow
                    }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

                    var idMapPath = Path.Combine(checkpointDir, "id-map.json");
                    if (!File.Exists(idMapPath))
                        new IdMapStore().SaveToFile(idMapPath);

                    var progressPath = Path.Combine(checkpointDir, "progress.json");
                    if (!File.Exists(progressPath))
                        File.WriteAllText(progressPath, "{\"preflight\":\"done\"}", new UTF8Encoding(false));
                }
            }
            else if (dstSol != null && !allowReuseUnmanaged)
            {
                return McpToolResults.Error(
                    $"Unmanaged solution '{targetSolutionName}' already exists on '{targetEnv}'. Pass payload.allow_reuse_unmanaged=true or a valid checkpoint_dir to resume.");
            }

            return McpToolResults.Success(
                $"Pre-flight PASSED for Managed Solution '{srcSolutionName}' ({srcVersion}) from '{sourceEnv}' -> Unmanaged '{targetSolutionName}' on '{targetEnv}'.",
                new
                {
                    action = "rea_preflight",
                    passed = true,
                    sourceEnv,
                    targetEnv,
                    sourceOrgId = srcOrgId.ToString("D"),
                    targetOrgId = dstOrgId.ToString("D"),
                    sourceSolutionId = srcSol.Id.ToString("D"),
                    sourceSolutionName = srcSolutionName,
                    sourceVersion = srcVersion,
                    targetSolutionName,
                    targetSolutionExistsUnmanaged = dstSol != null,
                    resumedFromCheckpoint,
                    checkpointDir
                });
        }

        // ── 2. Layer Delta Extraction (Phase 2) ───────────────────────────────
        private static async Task<CallToolResult> RunLayerDeltaAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            CancellationToken cancellationToken)
        {
            var srcEnv = payload.GetNullableString("source_env") ?? defaultEnv;
            var solName = (payload.GetNullableString("source_solution") ?? solutionName)?.Trim();
            var componentType = payload.GetInt("component_type", 0);
            var objectIdRaw = payload.GetNullableString("object_id") ?? target;

            if (string.IsNullOrWhiteSpace(solName))
                return McpToolResults.Error("solution_name (or payload.source_solution) is required for 'rea_layer_delta'.");
            if (componentType <= 0)
                return McpToolResults.Error("payload.component_type (int > 0) is required for 'rea_layer_delta'.");
            if (!Guid.TryParse(objectIdRaw?.Trim(), out var objectId) || objectId == Guid.Empty)
                return McpToolResults.Error("target or payload.object_id must be a valid GUID for 'rea_layer_delta'.");

            var conn = await connections.ResolveAsync(srcEnv, cancellationToken).ConfigureAwait(false);
            var delta = SolutionLayerDeltaHelper.ExtractTargetLayer(
                conn.OrgService,
                solName,
                componentType,
                objectId,
                cancellationToken,
                includeChanges: payload.GetBool("include_changes", true),
                includeComponentJson: payload.GetBool("include_component_json", false));

            return McpToolResults.Success(
                $"Extracted solution layer delta for {delta.LayerComponentName} ({objectId:D}) in '{solName}'.",
                delta);
        }

        // ── 3. Canvas App / Custom Page / Component Library (Phase 3 + 4) ─────
        private static async Task<CallToolResult> RunCanvasAppAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var mode = (payload.GetNullableString("mode") ?? "extract").Trim().ToLowerInvariant();
            var sourceEnv = payload.GetNullableString("source_env") ?? defaultEnv;
            var appTarget = (payload.GetNullableString("canvas_app") ?? target)?.Trim();
            if (string.IsNullOrWhiteSpace(appTarget))
                return McpToolResults.Error("target (Canvas App name or GUID) is required for 'rea_canvas_app'.");

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
            var extracted = Guid.TryParse(appTarget, out var appId)
                ? CanvasAppExtractor.Extract(srcConn.OrgService, appId)
                : CanvasAppExtractor.ExtractByName(srcConn.OrgService, appTarget);

            var inspection = extracted.MsappBytes.Length > 0 ? MsappInspector.Inspect(extracted.MsappBytes) : null;
            var outputDir = payload.GetNullableString("output_dir");
            string? savedPath = null;
            if (!string.IsNullOrWhiteSpace(outputDir))
                savedPath = CanvasAppExtractor.SaveToDirectory(extracted, outputDir);

            if (mode == "extract")
            {
                return McpToolResults.Success(
                    $"Extracted {extracted.Kind} '{extracted.Name}' ({extracted.MsappBytes.Length} bytes).",
                    new
                    {
                        action = "rea_canvas_app",
                        mode = "extract",
                        extracted.CanvasAppId,
                        extracted.Name,
                        extracted.DisplayName,
                        extracted.Kind,
                        msappBytes = extracted.MsappBytes.Length,
                        savedPath,
                        inspection
                    });
            }

            if (mode != "deploy")
                return McpToolResults.Error($"Invalid mode '{mode}' for 'rea_canvas_app'. Use 'extract' or 'deploy'.");

            var targetEnv = payload.GetNullableString("target_env");
            var targetSol = (payload.GetNullableString("target_solution") ?? solutionName)?.Trim();
            if (string.IsNullOrWhiteSpace(targetEnv) || string.IsNullOrWhiteSpace(targetSol))
                return McpToolResults.Error("payload.target_env and solution_name (or payload.target_solution) are required for 'rea_canvas_app' deploy.");

            var dstConn = await connections.ResolveAsync(targetEnv, cancellationToken).ConfigureAwait(false);
            var publisher = ResolveTargetPublisher(dstConn.OrgService, targetSol, payload);
            var idMapPath = payload.GetNullableString("id_map_path");
            var idMap = !string.IsNullOrWhiteSpace(idMapPath) ? IdMapStore.LoadFromFile(idMapPath) : null;

            var rewriteOpts = new MsappRewriteOptions(
                SourceEnvironmentId: payload.GetNullableString("source_environment_id"),
                TargetEnvironmentId: payload.GetNullableString("target_environment_id"),
                SourceInstanceUrl: payload.GetNullableString("source_instance_url"),
                TargetInstanceUrl: payload.GetNullableString("target_instance_url"),
                IdMap: idMap);

            var deployRes = await CanvasAppDeployer.DeployAsync(
                dstConn.Context, dstConn.OrgService, extracted, publisher, targetSol,
                rewriteOpts, cancellationToken).ConfigureAwait(false);

            if (!deployRes.Success)
                return McpToolResults.Error(deployRes.ImportResult.ErrorMessage ?? $"Failed to deploy CanvasApp '{extracted.Name}'.");

            return McpToolResults.Success(
                $"Deployed {extracted.Kind} '{extracted.Name}' as Unmanaged into '{targetSol}' (tempDeleted={deployRes.ImportResult.TempSolutionDeleted}).",
                deployRes);
        }

        // ── 4. PCF Control Extract / Mode 1 Deploy / Mode 2 Reverse (Phase 3+5) ─
        private static async Task<CallToolResult> RunPcfAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var mode = (payload.GetNullableString("mode") ?? "extract").Trim().ToLowerInvariant();
            var sourceEnv = payload.GetNullableString("source_env") ?? defaultEnv;
            var controlTarget = (payload.GetNullableString("control_name") ?? target)?.Trim();
            if (string.IsNullOrWhiteSpace(controlTarget))
                return McpToolResults.Error("target (PCF control name or GUID) is required for 'rea_pcf'.");

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
            var extracted = Guid.TryParse(controlTarget, out var controlId)
                ? PcfExtractor.Extract(srcConn.OrgService, controlId)
                : PcfExtractor.ExtractByName(srcConn.OrgService, controlTarget);

            var missingAssets = PcfExtractor.ValidateManifestAssets(extracted.ManifestXml, extracted.Assets);

            if (mode == "extract")
            {
                var outputDir = payload.GetNullableString("output_dir");
                string? savedManifest = !string.IsNullOrWhiteSpace(outputDir)
                    ? PcfExtractor.SaveToDirectory(extracted, outputDir)
                    : null;

                return McpToolResults.Success(
                    $"Extracted PCF '{extracted.Name}' ({extracted.Assets.Count} asset(s), missing={missingAssets.Count}).",
                    new
                    {
                        action = "rea_pcf",
                        mode = "extract",
                        extracted.CustomControlId,
                        extracted.Name,
                        extracted.Version,
                        assetCount = extracted.Assets.Count,
                        hasBundleJs = extracted.BundleJs != null,
                        missingAssets,
                        savedManifest
                    });
            }

            if (mode == "reverse")
            {
                var outputDir = payload.GetNullableString("output_dir");
                if (string.IsNullOrWhiteSpace(outputDir))
                    return McpToolResults.Error("payload.output_dir is required for 'rea_pcf' mode='reverse'.");
                var ws = PcfReverseHelper.PrepareReverseWorkspace(extracted, outputDir);
                return McpToolResults.Success($"Prepared PCF Mode 2 reverse workspace for '{extracted.Name}'.", ws);
            }

            if (mode != "deploy")
                return McpToolResults.Error($"Invalid mode '{mode}' for 'rea_pcf'. Use 'extract', 'deploy', or 'reverse'.");

            var targetEnv = payload.GetNullableString("target_env");
            var targetSol = (payload.GetNullableString("target_solution") ?? solutionName)?.Trim();
            if (string.IsNullOrWhiteSpace(targetEnv) || string.IsNullOrWhiteSpace(targetSol))
                return McpToolResults.Error("payload.target_env and solution_name (or payload.target_solution) are required for 'rea_pcf' deploy.");

            var dstConn = await connections.ResolveAsync(targetEnv, cancellationToken).ConfigureAwait(false);
            var publisher = ResolveTargetPublisher(dstConn.OrgService, targetSol, payload);
            var deployRes = await PcfRepackager.DeployUnmanagedAsync(
                dstConn.Context, dstConn.OrgService, extracted, publisher, targetSol, cancellationToken).ConfigureAwait(false);

            if (!deployRes.Success)
                return McpToolResults.Error(deployRes.ImportResult.ErrorMessage ?? $"Failed to deploy PCF '{extracted.Name}'.");

            return McpToolResults.Success(
                $"Deployed PCF '{extracted.Name}' as Unmanaged into '{targetSol}' (tempDeleted={deployRes.ImportResult.TempSolutionDeleted}).",
                deployRes);
        }

        // ── 5. Plugin Reverse Pipeline (Phase 7) ──────────────────────────────
        private static async Task<CallToolResult> RunPluginAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            CancellationToken cancellationToken)
        {
            var sourceEnv = payload.GetNullableString("source_env") ?? defaultEnv;
            var asmIdRaw = payload.GetNullableString("assembly_id") ?? target;
            if (!Guid.TryParse(asmIdRaw?.Trim(), out var assemblyId) || assemblyId == Guid.Empty)
                return McpToolResults.Error("target or payload.assembly_id must be a valid pluginassembly GUID for 'rea_plugin'.");

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);

            // P1-05: Scope steps strictly to solutioncomponent type=92 when solution_name is provided
            HashSet<Guid>? allowedStepIds = null;
            var solName = (payload.GetNullableString("source_solution") ?? solutionName)?.Trim();
            if (!string.IsNullOrWhiteSpace(solName))
            {
                var srcSol = FindSolution(srcConn.OrgService, solName);
                if (srcSol == null)
                    return McpToolResults.Error($"Solution '{solName}' not found on '{sourceEnv}'.");
                allowedStepIds = PluginReversePipeline.LoadSolutionStepIds(srcConn.OrgService, srcSol.Id);
            }

            var extracted = PluginReversePipeline.ExtractAssembly(srcConn.OrgService, assemblyId, allowedStepIds);
            var outputDir = payload.GetNullableString("output_dir");
            var slnPath = payload.GetNullableString("solution_path") ?? $"{extracted.Name}.sln";
            string? planMarkdownPath = null;
            if (!string.IsNullOrWhiteSpace(outputDir))
                planMarkdownPath = PluginReversePipeline.SaveReverseWorkspace(extracted, outputDir, slnPath);

            var plan = PluginReversePipeline.GenerateScaffoldPlan(extracted, slnPath, outputDir ?? ".");

            return McpToolResults.Success(
                $"Extracted plugin '{extracted.Name}' (isPackage={extracted.IsPackage}, types={extracted.Types.Count}, scopedSteps={allowedStepIds != null}).",
                new
                {
                    action = "rea_plugin",
                    extracted.AssemblyId,
                    extracted.Name,
                    extracted.Version,
                    extracted.SourceType,
                    extracted.IsPackage,
                    extracted.PrimaryDllFileName,
                    dllBytes = extracted.PrimaryDllBytes.Length,
                    extracted.NugetDependencies,
                    extracted.Types,
                    plan,
                    planMarkdownPath
                });
        }

        // ── 6. SmartGuidScanner (Phase 2 + 7) ─────────────────────────────────
        private static CallToolResult RunScanGuids(McpPayload payload)
        {
            var directory = payload.GetNullableString("directory")?.Trim();
            var idMapPath = payload.GetNullableString("id_map_path")?.Trim();
            var rewrite = payload.GetBool("rewrite", false);

            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return McpToolResults.Error("payload.directory must point to an existing local directory for 'rea_scan_guids'.");
            if (string.IsNullOrWhiteSpace(idMapPath) || !File.Exists(idMapPath))
                return McpToolResults.Error("payload.id_map_path must point to an existing id-map.json file for 'rea_scan_guids'.");

            var idMap = IdMapStore.LoadFromFile(idMapPath);
            var report = rewrite
                ? SmartGuidScanner.RewriteDirectory(directory, idMap)
                : SmartGuidScanner.ScanDirectory(directory, idMap);

            return McpToolResults.Success(
                $"SmartGuidScanner ({(rewrite ? "rewrite" : "scan")}): {report.TotalHits} hit(s) across {report.FilesWithHits}/{report.FilesScanned} file(s), modified={report.FilesModified}.",
                report);
        }

        // ── 7. Custom Connector Extract / Deploy (Phase 3 + 8) ────────────────
        private static async Task<CallToolResult> RunConnectorAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var mode = (payload.GetNullableString("mode") ?? "extract").Trim().ToLowerInvariant();
            var sourceEnv = payload.GetNullableString("source_env") ?? defaultEnv;
            var connIdRaw = payload.GetNullableString("connector_id") ?? target;
            if (!Guid.TryParse(connIdRaw?.Trim(), out var connectorId) || connectorId == Guid.Empty)
                return McpToolResults.Error("target or payload.connector_id must be a valid connector GUID for 'rea_connector'.");

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
            var extracted = EnterpriseConfigReplayHelper.ExtractCustomConnector(srcConn.OrgService, connectorId);

            if (mode == "extract")
                return McpToolResults.Success($"Extracted Custom Connector '{extracted.Name}'.", extracted);

            if (mode != "deploy")
                return McpToolResults.Error($"Invalid mode '{mode}' for 'rea_connector'. Use 'extract' or 'deploy'.");

            var targetEnv = payload.GetNullableString("target_env");
            var targetSol = (payload.GetNullableString("target_solution") ?? solutionName)?.Trim();
            if (string.IsNullOrWhiteSpace(targetEnv) || string.IsNullOrWhiteSpace(targetSol))
                return McpToolResults.Error("payload.target_env and solution_name (or payload.target_solution) are required for 'rea_connector' deploy.");

            var dstConn = await connections.ResolveAsync(targetEnv, cancellationToken).ConfigureAwait(false);
            var publisher = ResolveTargetPublisher(dstConn.OrgService, targetSol, payload);
            var deployRes = await EnterpriseConfigReplayHelper.DeployCustomConnectorAsync(
                dstConn.Context, dstConn.OrgService, extracted, publisher, targetSol, cancellationToken, askUser).ConfigureAwait(false);

            if (!deployRes.Success)
                return McpToolResults.Error(deployRes.ImportResult.ErrorMessage ?? $"Failed to deploy Custom Connector '{extracted.Name}'.");

            return McpToolResults.Success(
                $"Deployed Custom Connector '{extracted.Name}' into '{targetSol}' (tempDeleted={deployRes.ImportResult.TempSolutionDeleted}).",
                deployRes);
        }

        // ── 8. Enterprise Config & Seed Data Replay (Phase 8) ─────────────────
        private static async Task<CallToolResult> RunReplayConfigAsync(
            IMcpConnectionResolver connections,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            CancellationToken cancellationToken)
        {
            var sourceEnv = payload.GetNullableString("source_env") ?? defaultEnv;
            var targetEnv = payload.GetNullableString("target_env");
            if (string.IsNullOrWhiteSpace(targetEnv))
                return McpToolResults.Error("payload.target_env is required for 'rea_replay_config'.");

            var requestedTables = payload.GetStringArray("tables") ?? EnterpriseConfigReplayHelper.CanonicalEnterpriseConfigOrder;
            var seedTables = payload.GetStringArray("seed_tables") ?? [];
            var allTables = requestedTables.Concat(seedTables)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
            var dstConn = await connections.ResolveAsync(targetEnv, cancellationToken).ConfigureAwait(false);

            var idMapPath = payload.GetNullableString("id_map_path");
            var idMap = !string.IsNullOrWhiteSpace(idMapPath) && File.Exists(idMapPath)
                ? IdMapStore.LoadFromFile(idMapPath)
                : new IdMapStore();

            var recordsByTable = new Dictionary<string, IReadOnlyList<Entity>>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in allTables)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var query = new QueryExpression(table) { NoLock = true, ColumnSet = new ColumnSet(true) };
                var rows = srcConn.OrgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
                if (rows.Count > 0)
                    recordsByTable[table] = rows;
            }

            var results = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(
                dstConn.Context, dstConn.OrgService, recordsByTable, idMap,
                activateParentsAfterChildren: payload.GetBool("activate_parents", true),
                cancellationToken: cancellationToken);

            if (!string.IsNullOrWhiteSpace(idMapPath))
                idMap.SaveToFile(idMapPath);

            return McpToolResults.Success(
                $"Replayed {results.Sum(r => r.CreatedCount)} record(s) across {results.Count} table(s) (skippedExisting={results.Sum(r => r.SkippedExistingCount)}).",
                new { action = "rea_replay_config", tables = results });
        }

        private static Guid ResolveOrganizationId(IOrganizationService orgService)
        {
            try
            {
                var resp = orgService.Execute(new WhoAmIRequest()) as WhoAmIResponse;
                return resp?.OrganizationId ?? Guid.Empty;
            }
            catch
            {
                return Guid.Empty;
            }
        }

        private static Entity? FindSolution(IOrganizationService orgService, string uniqueName)
        {
            var query = new QueryExpression("solution")
            {
                NoLock = true,
                TopCount = 1,
                ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "ismanaged", "version", "publisherid"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("uniquename", ConditionOperator.Equal, uniqueName) }
                }
            };
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static MiniSolutionPublisher ResolveTargetPublisher(
            IOrganizationService targetOrgService,
            string targetSolutionUniqueName,
            McpPayload payload)
        {
            var solRes = SolutionResolverHelper.Resolve(targetOrgService, targetSolutionUniqueName, requireUnmanaged: true);
            if (solRes.IsSuccess && !string.IsNullOrWhiteSpace(solRes.Prefix))
            {
                var pfx = solRes.Prefix.Trim().TrimEnd('_');
                return new MiniSolutionPublisher(
                    payload.GetNullableString("publisher_unique_name") ?? pfx,
                    payload.GetNullableString("publisher_display_name") ?? pfx,
                    pfx,
                    solRes.OptionValuePrefix > 0 ? solRes.OptionValuePrefix : 10000);
            }

            var fallbackPrefix = payload.GetNullableString("publisher_prefix") ?? "devkit";
            return new MiniSolutionPublisher(
                payload.GetNullableString("publisher_unique_name") ?? fallbackPrefix,
                payload.GetNullableString("publisher_display_name") ?? fallbackPrefix,
                fallbackPrefix,
                10000);
        }
    }
}
