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
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    /// <summary>
    /// End-to-end MCP tool router for Solution REA (Managed -> Unmanaged) operations exposed via
    /// <c>manage_admin(resource='solution', action='rea_*', ...)</c>.
    /// Wires all Phase 2–9 engines into live MCP calls with invocation lease, per-action payload allowlists,
    /// mandatory server-side preflight validation before every mutation, checkpoint manifest/version/progress binding,
    /// interactive confirmation forwarding, workspace-scoped bulk rewrite protection, and dry-run protection.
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
            "rea_webresource",
            "rea_report",
            "rea_ui",
            "rea_scan_guids",
            "rea_connector",
            "rea_replay_config"
        };

        private static readonly string[] PreflightKeys =
        [
            "source_env", "target_env", "source_solution", "target_solution",
            "checkpoint_dir", "workspace_dir", "allow_reuse_unmanaged"
        ];

        private static readonly string[] LayerDeltaKeys =
        [
            "source_env", "source_solution", "component_type", "object_id",
            "include_changes", "include_component_json", "output_path", "workspace_dir"
        ];

        private static readonly string[] CanvasAppKeys =
        [
            "mode", "source_env", "target_env", "source_solution", "target_solution",
            "canvas_app", "output_dir", "id_map_path",
            "source_environment_id", "target_environment_id",
            "source_instance_url", "target_instance_url",
            "connection_reference_map",
            "publisher_unique_name", "publisher_display_name", "publisher_prefix",
            "checkpoint_dir", "workspace_dir"
        ];

        private static readonly string[] PcfKeys =
        [
            "mode", "source_env", "target_env", "source_solution", "target_solution",
            "control_name", "output_dir",
            "publisher_unique_name", "publisher_display_name", "publisher_prefix",
            "checkpoint_dir", "workspace_dir", "inline_detail"
        ];

        private static readonly string[] PluginKeys =
        [
            "source_env", "source_solution", "target_env", "target_solution",
            "assembly_id", "output_dir", "solution_path", "include_unsecure_config",
            "workspace_dir", "inline_detail"
        ];

        private static readonly string[] WebResourceKeys =
        [
            "source_env", "source_solution", "target_env", "target_solution",
            "checkpoint_dir", "workspace_dir", "project_dir", "mode", "inline_detail"
        ];

        private static readonly string[] ReportKeys =
        [
            "source_env", "source_solution", "target_env", "target_solution",
            "checkpoint_dir", "workspace_dir", "project_dir", "mode", "inline_detail"
        ];

        private static readonly string[] UiKeys =
        [
            "source_env", "source_solution", "target_env", "target_solution",
            "checkpoint_dir", "workspace_dir", "mode", "inline_detail"
        ];

        private static readonly string[] ScanGuidsKeys =
        [
            "directory", "id_map_path", "rewrite", "extensions", "workspace_dir"
        ];

        private static readonly string[] ConnectorKeys =
        [
            "mode", "source_env", "target_env", "source_solution", "target_solution",
            "connector_id",
            "publisher_unique_name", "publisher_display_name", "publisher_prefix",
            "checkpoint_dir", "workspace_dir"
        ];

        private static readonly string[] ReplayConfigKeys =
        [
            "source_env", "target_env", "source_solution", "target_solution",
            "tables", "seed_tables", "record_ids", "id_map_path",
            "activate_parents", "checkpoint_dir", "workspace_dir"
        ];

        public static bool Handles(string? normalizedAction) =>
            !string.IsNullOrWhiteSpace(normalizedAction) && SupportedActions.Contains(normalizedAction);

        public static string[] AllowedPayloadKeys(string? normalizedAction) =>
            (normalizedAction?.Trim().ToLowerInvariant() ?? "") switch
            {
                "rea_preflight" => PreflightKeys,
                "rea_layer_delta" => LayerDeltaKeys,
                "rea_canvas_app" => CanvasAppKeys,
                "rea_pcf" => PcfKeys,
                "rea_plugin" => PluginKeys,
                "rea_webresource" => WebResourceKeys,
                "rea_report" => ReportKeys,
                "rea_ui" => UiKeys,
                "rea_scan_guids" => ScanGuidsKeys,
                "rea_connector" => ConnectorKeys,
                "rea_replay_config" => ReplayConfigKeys,
                _ => []
            };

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
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(connections);
            ArgumentNullException.ThrowIfNull(payload);

            var normalized = action.Trim().ToLowerInvariant();
            try
            {
                // R2-12: Always open InteractiveConfirmationContext and acquire connection registry invocation lease
                using var confirmationScope = InteractiveConfirmationContext.Begin();
                using var lease = connections.BeginInvocation();
                cancellationToken.ThrowIfCancellationRequested();

                return normalized switch
                {
                    "rea_preflight" => await RunPreflightAsync(connections, target, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "rea_layer_delta" => await RunLayerDeltaAsync(connections, target, solutionName, payload, defaultEnv, cancellationToken).ConfigureAwait(false),
                    "rea_canvas_app" => await RunCanvasAppAsync(connections, target, solutionName, payload, defaultEnv, askUser, cancellationToken).ConfigureAwait(false),
                    "rea_pcf" => await RunPcfAsync(connections, target, solutionName, payload, defaultEnv, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "rea_plugin" => await RunPluginAsync(connections, target, solutionName, payload, defaultEnv, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "rea_webresource" => await RunWebResourceAsync(connections, target, solutionName, payload, defaultEnv, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "rea_report" => await RunReportAsync(connections, target, solutionName, payload, defaultEnv, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "rea_ui" => await RunUiAsync(connections, target, solutionName, payload, defaultEnv, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "rea_scan_guids" => await RunScanGuidsAsync(connections, payload, defaultEnv, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "rea_connector" => await RunConnectorAsync(connections, target, solutionName, payload, defaultEnv, askUser, cancellationToken).ConfigureAwait(false),
                    "rea_replay_config" => await RunReplayConfigAsync(connections, solutionName, payload, defaultEnv, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error($"Unsupported Solution REA action '{action}'.")
                };
            }
            catch (McpConnectionSelectionException ex)
            {
                return McpToolResults.Error(ex.Message, ex.Hint, ex.Details);
            }
            catch (OperationCanceledException)
            {
                return McpToolResults.Error("Solution REA invocation cancelled.", "Retry if you still need the result.");
            }
            catch (Exception ex)
            {
                return McpToolResults.Error($"Solution REA '{normalized}' failed: {ex.Message}");
            }
        }

        private static async Task<string> ResolveReaWorkspaceRootAsync(
            McpPayload payload,
            Func<Task<string>>? resolveWorkspace)
        {
            var explicitWs = payload.GetNullableString("workspace_dir")?.Trim();
            if (!string.IsNullOrWhiteSpace(explicitWs))
                return Path.GetFullPath(explicitWs);

            string? hostWs = null;
            if (resolveWorkspace != null)
            {
                try { hostWs = await resolveWorkspace().ConfigureAwait(false); }
                catch { hostWs = null; }
            }

            return WorkspaceFolderHelper.ResolveProjectWorkspaceRoot(hostWs ?? WorkspaceFolderHelper.GetCurrentDirectory());
        }

        private static string? ResolveOptionalWorkspacePath(string? rawPath, string workspaceRoot) =>
            string.IsNullOrWhiteSpace(rawPath) ? null : WorkspaceFolderHelper.ResolvePathUnderWorkspace(rawPath, workspaceRoot);

        // ── 1. Mandatory Server-Side Pre-Flight Fast-Fail Gate (P1-09, R2-07) ──
        private static async Task<CallToolResult> RunPreflightAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            Func<Task<string>>? resolveWorkspace,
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

            // R2-07: Fail-closed OrganizationId verification (never allow Guid.Empty / failed WhoAmI)
            if (!TryResolveOrganizationId(srcConn.OrgService, out var srcOrgId, out var srcOrgErr))
                return McpToolResults.Error($"Cannot verify source OrganizationId for '{sourceEnv}' via WhoAmI: {srcOrgErr}");
            if (!TryResolveOrganizationId(dstConn.OrgService, out var dstOrgId, out var dstOrgErr))
                return McpToolResults.Error($"Cannot verify target OrganizationId for '{targetEnv}' via WhoAmI: {dstOrgErr}");

            if (srcOrgId == dstOrgId)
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

            // Checkpoint manifest & progress binding (P1-09, R2-07)
            var workspaceRoot = await ResolveReaWorkspaceRootAsync(payload, resolveWorkspace).ConfigureAwait(false);
            var checkpointDir = ResolveOptionalWorkspacePath(checkpointRoot, workspaceRoot);
            var resumedFromCheckpoint = false;
            var completedBatches = new List<string>();

            if (!string.IsNullOrWhiteSpace(checkpointDir))
            {
                var manifestPath = Path.Combine(checkpointDir, "manifest.json");
                var progressPath = Path.Combine(checkpointDir, "progress.json");

                if (File.Exists(manifestPath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                    var root = doc.RootElement;
                    var boundSrcOrg = root.TryGetProperty("sourceOrgId", out var p1) ? p1.GetString() : null;
                    var boundDstOrg = root.TryGetProperty("targetOrgId", out var p2) ? p2.GetString() : null;
                    var boundSrcSolId = root.TryGetProperty("sourceSolutionId", out var p3) ? p3.GetString() : null;
                    var boundDstName = root.TryGetProperty("targetSolutionName", out var p4) ? p4.GetString() : null;
                    var boundSrcVersion = root.TryGetProperty("sourceVersion", out var p5) ? p5.GetString() : null;

                    if (!string.Equals(boundSrcOrg, srcOrgId.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(boundDstOrg, dstOrgId.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(boundSrcSolId, srcSol.Id.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(boundDstName, targetSolutionName, StringComparison.OrdinalIgnoreCase))
                    {
                        return McpToolResults.Error(
                            $"Checkpoint manifest at '{manifestPath}' is bound to a different source/target org or solution. Refusing cross-environment resume.");
                    }

                    // R2-07: Fail closed if source solution version drifted since checkpoint was created
                    if (!string.Equals(boundSrcVersion, srcVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        return McpToolResults.Error(
                            $"Checkpoint manifest at '{manifestPath}' was created for sourceVersion '{boundSrcVersion ?? "(missing)"}', " +
                            $"but live source solution '{srcSolutionName}' is now version '{srcVersion}'. Start a fresh checkpoint_dir to avoid mixed-version replay.");
                    }

                    // R2-07: Validate progress.json structure on resume
                    if (File.Exists(progressPath))
                    {
                        try
                        {
                            using var pDoc = JsonDocument.Parse(File.ReadAllText(progressPath));
                            if (pDoc.RootElement.ValueKind != JsonValueKind.Object)
                                return McpToolResults.Error($"Checkpoint progress file '{progressPath}' is malformed (expected JSON object).");
                            if (pDoc.RootElement.TryGetProperty("batches", out var batchesEl) && batchesEl.ValueKind == JsonValueKind.Object)
                            {
                                foreach (var prop in batchesEl.EnumerateObject())
                                {
                                    if (prop.Value.ValueKind == JsonValueKind.Object &&
                                        prop.Value.TryGetProperty("status", out var st) &&
                                        string.Equals(st.GetString(), "done", StringComparison.OrdinalIgnoreCase))
                                    {
                                        completedBatches.Add(prop.Name);
                                    }
                                }
                            }
                        }
                        catch (JsonException jex)
                        {
                            return McpToolResults.Error($"Checkpoint progress file '{progressPath}' is corrupt JSON: {jex.Message}");
                        }
                    }

                    resumedFromCheckpoint = true;
                }
                else
                {
                    if (dstSol != null && !allowReuseUnmanaged)
                        return McpToolResults.Error(
                            $"Unmanaged solution '{targetSolutionName}' already exists on '{targetEnv}' with no existing checkpoint manifest. Pass payload.allow_reuse_unmanaged=true to reuse it explicitly.");

                    Directory.CreateDirectory(checkpointDir);
                    WriteFileAtomic(manifestPath, JsonSerializer.Serialize(new
                    {
                        sourceEnv,
                        targetEnv,
                        sourceOrgId = srcOrgId.ToString("D"),
                        targetOrgId = dstOrgId.ToString("D"),
                        sourceSolutionId = srcSol.Id.ToString("D"),
                        sourceSolutionName = srcSolutionName,
                        sourceVersion = srcVersion,
                        targetSolutionName,
                        targetExistedAtPreflight = dstSol != null,
                        allowReuseUnmanaged,
                        createdAtUtc = DateTimeOffset.UtcNow
                    }, new JsonSerializerOptions { WriteIndented = true }));

                    var idMapPath = Path.Combine(checkpointDir, "id-map.json");
                    if (!File.Exists(idMapPath))
                        new IdMapStore().SaveToFile(idMapPath);

                    if (!File.Exists(progressPath))
                    {
                        WriteFileAtomic(progressPath, JsonSerializer.Serialize(new
                        {
                            preflight = new
                            {
                                status = "done",
                                sourceVersion = srcVersion,
                                updatedAtUtc = DateTimeOffset.UtcNow
                            },
                            batches = new Dictionary<string, object>()
                        }, new JsonSerializerOptions { WriteIndented = true }));
                    }
                }
            }
            else if (dstSol != null && !allowReuseUnmanaged)
            {
                return McpToolResults.Error(
                    $"Unmanaged solution '{targetSolutionName}' already exists on '{targetEnv}'. Pass payload.allow_reuse_unmanaged=true or a valid checkpoint_dir to resume.");
            }

            var schemaParity = SchemaParityExtractor.Extract(srcConn.OrgService, srcSol, checkpointDir);

            return McpToolResults.Success(
                $"Pre-flight PASSED for Managed Solution '{srcSolutionName}' ({srcVersion}) from '{sourceEnv}' -> Unmanaged '{targetSolutionName}' on '{targetEnv}'.",
                new
                {
                    action = "rea_preflight",
                    passed = true,
                    workspaceRoot,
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
                    completedBatches,
                    checkpointDir,
                    sourcePublisher = schemaParity.SourcePublisher,
                    schemaParity = new
                    {
                        customTablesCount = schemaParity.CustomTablesCount,
                        customTableAlternateKeysCount = schemaParity.CustomTableAlternateKeysCount,
                        customManyToManyRelationshipsCount = schemaParity.CustomManyToManyRelationshipsCount,
                        systemEntitiesCount = schemaParity.SystemEntitiesCount,
                        explicitAttributeOverridesCount = schemaParity.ExplicitAttributeOverridesCount,
                        checklistPath = schemaParity.ChecklistPath
                    }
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
            var srcEnv = payload.GetNullableString("source_env")?.Trim() ?? defaultEnv;
            var solName = (payload.GetNullableString("source_solution") ?? solutionName)?.Trim();
            var componentType = payload.GetInt("component_type", 0);
            var objectIdRaw = payload.GetNullableString("object_id") ?? target;

            if (LooksLikeRawConnectionString(srcEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden in source_env.");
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

            var summary = $"Extracted solution layer delta for {delta.LayerComponentName} ({objectId:D}) in '{solName}'.";
            var outputPath = payload.GetNullableString("output_path")?.Trim();
            var candidate = McpToolResults.Success(summary, delta);
            var exceedsBudget = McpResponseSizeGuard.ExceedsBudget(candidate, McpResponseSizeGuard.DefaultMaxCombinedPayloadBytes);
            if (!exceedsBudget && string.IsNullOrWhiteSpace(outputPath))
                return candidate;

            var deltaNode = JsonSerializer.SerializeToNode(delta) as JsonObject ?? new JsonObject();
            McpResponseSizeGuard.UnwrapAndDeduplicateJsonPair(deltaNode, "ChangesJson", "ComponentJson");
            var fullJson = deltaNode.ToJsonString(McpResponseSizeGuard.RelaxedIndentedJsonOptions);

            var filePath = !string.IsNullOrWhiteSpace(outputPath)
                ? DevKitWorkspaceHelper.ResolveBackupPath(outputPath, null)
                : McpResponseSizeGuard.BuildUniqueMetadataOverflowPath(
                    null,
                    conn.EnvFolderName,
                    "rea_layer_delta",
                    $"{solName}_{objectId:N}");
            var fileSizeBytes = McpResponseSizeGuard.WriteJsonFile(filePath, fullJson);

            if (!exceedsBudget)
            {
                var inlineNode = JsonSerializer.SerializeToNode(delta) as JsonObject ?? new JsonObject();
                inlineNode["savedToFile"] = filePath;
                inlineNode["fileSizeBytes"] = fileSizeBytes;
                var savedInline = McpToolResults.Success(summary, inlineNode);
                if (!McpResponseSizeGuard.ExceedsBudget(savedInline, McpResponseSizeGuard.DefaultMaxCombinedPayloadBytes))
                    return savedInline;
            }

            var compact = new
            {
                objectId = delta.ObjectId,
                componentType = delta.ComponentType,
                layerComponentName = delta.LayerComponentName,
                solutionUniqueName = delta.SolutionUniqueName,
                targetLayerOrder = delta.TargetLayerOrder,
                targetLayerVersion = delta.TargetLayerVersion,
                foundInTargetSolution = delta.FoundInTargetSolution,
                hasHigherStackedLayers = delta.HasHigherStackedLayers,
                hasActiveLayer = delta.HasActiveLayer,
                otherSolutionLayers = delta.OtherSolutionLayers,
                truncated = true,
                savedToFile = filePath,
                fileSizeBytes
            };
            var hint =
                $"Full layer delta saved to '{filePath}' ({fileSizeBytes:N0} bytes). " +
                "Read or query the saved JSON file directly (e.g. grep or targeted line-range read — do NOT load the whole file at once).";
            return McpToolResults.Success(
                $"{summary} Response exceeded the {McpResponseSizeGuard.DefaultMaxCombinedPayloadBytes / 1024} KB inline limit; full JSON ({fileSizeBytes:N0} bytes) saved to '{filePath}'.",
                compact,
                hint: hint);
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
            // R2-02: Validate mode & required parameters BEFORE any Dataverse or filesystem I/O
            var mode = (payload.GetNullableString("mode") ?? "extract").Trim().ToLowerInvariant();
            if (mode is not ("extract" or "deploy"))
                return McpToolResults.Error($"Invalid mode '{mode}' for 'rea_canvas_app'. Use 'extract' or 'deploy'.");

            var sourceEnv = payload.GetNullableString("source_env")?.Trim() ?? defaultEnv;
            var appTarget = (payload.GetNullableString("canvas_app") ?? target)?.Trim();
            if (LooksLikeRawConnectionString(sourceEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden in source_env.");
            if (string.IsNullOrWhiteSpace(appTarget))
                return McpToolResults.Error("target (Canvas App name or GUID) is required for 'rea_canvas_app'.");

            var targetEnv = payload.GetNullableString("target_env")?.Trim();
            var sourceSol = payload.GetNullableString("source_solution")?.Trim();
            var targetSol = (payload.GetNullableString("target_solution") ?? solutionName)?.Trim();
            var checkpointDir = payload.GetNullableString("checkpoint_dir")?.Trim();
            var idMapPath = payload.GetNullableString("id_map_path")?.Trim();
            IReadOnlyDictionary<string, string>? connRefMap = null;
            IdMapStore? preloadedIdMap = null;
            if (mode == "deploy")
            {
                if (string.IsNullOrWhiteSpace(targetEnv) || string.IsNullOrWhiteSpace(targetSol))
                    return McpToolResults.Error("payload.target_env and solution_name (or payload.target_solution) are required for 'rea_canvas_app' deploy.");
                if (string.IsNullOrWhiteSpace(checkpointDir))
                    return McpToolResults.Error("A verified payload.checkpoint_dir (created by 'rea_preflight') is required for 'rea_canvas_app' deploy.");
                if (LooksLikeRawConnectionString(targetEnv))
                    return McpToolResults.Error("Raw connection strings or URLs are forbidden in target_env.");
                if (!TryReadStringDictionary(payload, "connection_reference_map", out connRefMap, out var connRefErr))
                    return McpToolResults.Error(connRefErr!);
                if (payload.TryGetNode("id_map_path", out var idMapNode))
                {
                    if (idMapNode == null || idMapNode is not JsonValue jv || !jv.TryGetValue<string>(out var rawIdMap) || string.IsNullOrWhiteSpace(rawIdMap))
                        return McpToolResults.Error("payload.id_map_path must be a non-empty file path string pointing to an existing id-map.json file.");
                    idMapPath = rawIdMap.Trim();
                    if (!File.Exists(idMapPath))
                        return McpToolResults.Error($"payload.id_map_path '{idMapPath}' must point to an existing id-map.json file.");
                    try
                    {
                        preloadedIdMap = IdMapStore.LoadFromFileStrict(idMapPath);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        return McpToolResults.Error($"Invalid payload.id_map_path '{idMapPath}': {ex.Message}");
                    }
                }
            }

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);

            // R2-03 / R3-03: Enforce unified preflight guardrails before extracting/deploying when mode == "deploy"
            ConnectionBundle? dstConn = null;
            if (mode == "deploy")
            {
                dstConn = await connections.ResolveAsync(targetEnv!, cancellationToken).ConfigureAwait(false);
                var guardError = ValidateMutationPreflightGuard(
                    srcConn, dstConn, sourceEnv ?? connections.StartupEnvId, targetEnv!, sourceSol, targetSol!, checkpointDir);
                if (guardError != null)
                    return guardError;
            }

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

            var publisher = ResolveTargetPublisher(dstConn!.OrgService, targetSol!, payload);

            var rewriteOpts = new MsappRewriteOptions(
                SourceEnvironmentId: payload.GetNullableString("source_environment_id"),
                TargetEnvironmentId: payload.GetNullableString("target_environment_id"),
                SourceInstanceUrl: payload.GetNullableString("source_instance_url"),
                TargetInstanceUrl: payload.GetNullableString("target_instance_url"),
                ConnectionReferenceNameMap: connRefMap,
                IdMap: preloadedIdMap);

            // R2-01: Forward askUser confirmation handler
            var deployRes = await CanvasAppDeployer.DeployAsync(
                dstConn.Context, dstConn.OrgService, extracted, publisher, targetSol!,
                rewriteOpts, cancellationToken, askUser).ConfigureAwait(false);

            if (!deployRes.Success)
                return McpToolResults.Error(deployRes.ImportResult.ErrorMessage ?? $"Failed to deploy CanvasApp '{extracted.Name}'.");

            if (!TryRecordProgressBatch(checkpointDir, $"canvas_app:{extracted.Name}", "done", out var cpErr))
            {
                return McpToolResults.Partial(
                    $"Deployed {extracted.Kind} '{extracted.Name}' into '{targetSol}', but failed to persist checkpoint progress: {cpErr}",
                    new { status = "checkpoint_write_failed", action = "rea_canvas_app", deployRes, checkpointError = cpErr });
            }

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
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            // R2-02: Validate mode & required parameters BEFORE any Dataverse or filesystem I/O
            var mode = (payload.GetNullableString("mode") ?? "extract").Trim().ToLowerInvariant();
            if (mode is not ("extract" or "deploy" or "reverse"))
                return McpToolResults.Error($"Invalid mode '{mode}' for 'rea_pcf'. Use 'extract', 'deploy', or 'reverse'.");

            var sourceEnv = payload.GetNullableString("source_env")?.Trim() ?? defaultEnv;
            var controlTarget = (payload.GetNullableString("control_name") ?? target)?.Trim();
            if (LooksLikeRawConnectionString(sourceEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden in source_env.");
            if (string.IsNullOrWhiteSpace(controlTarget))
                return McpToolResults.Error("target (PCF control name or GUID) is required for 'rea_pcf'.");

            var outputDir = payload.GetNullableString("output_dir");
            if (mode == "reverse" && string.IsNullOrWhiteSpace(outputDir))
                return McpToolResults.Error("payload.output_dir is required for 'rea_pcf' mode='reverse'.");

            var targetEnv = payload.GetNullableString("target_env")?.Trim();
            var sourceSol = payload.GetNullableString("source_solution")?.Trim();
            var targetSol = (payload.GetNullableString("target_solution") ?? solutionName)?.Trim();
            var checkpointDir = payload.GetNullableString("checkpoint_dir")?.Trim();
            if (mode == "deploy")
            {
                if (string.IsNullOrWhiteSpace(targetEnv) || string.IsNullOrWhiteSpace(targetSol))
                    return McpToolResults.Error("payload.target_env and solution_name (or payload.target_solution) are required for 'rea_pcf' deploy.");
                if (string.IsNullOrWhiteSpace(checkpointDir))
                    return McpToolResults.Error("A verified payload.checkpoint_dir (created by 'rea_preflight') is required for 'rea_pcf' deploy.");
                if (LooksLikeRawConnectionString(targetEnv))
                    return McpToolResults.Error("Raw connection strings or URLs are forbidden in target_env.");
            }

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);

            // R2-03 / R3-03: Enforce unified preflight guardrails before deploying
            ConnectionBundle? dstConn = null;
            if (mode == "deploy")
            {
                dstConn = await connections.ResolveAsync(targetEnv!, cancellationToken).ConfigureAwait(false);
                var guardError = ValidateMutationPreflightGuard(
                    srcConn, dstConn, sourceEnv ?? connections.StartupEnvId, targetEnv!, sourceSol, targetSol!, checkpointDir);
                if (guardError != null)
                    return guardError;
            }

            var extracted = Guid.TryParse(controlTarget, out var controlId)
                ? PcfExtractor.Extract(srcConn.OrgService, controlId)
                : PcfExtractor.ExtractByName(srcConn.OrgService, controlTarget);

            var missingAssets = PcfExtractor.ValidateManifestAssets(extracted.ManifestXml, extracted.Assets);

            var inlineDetail = payload.GetBool("inline_detail", false);

            if (mode == "extract")
            {
                string? savedManifest = !string.IsNullOrWhiteSpace(outputDir)
                    ? PcfExtractor.SaveToDirectory(extracted, outputDir)
                    : null;

                var savedToFiles = CollectExistingPaths(savedManifest);
                var warnings = missingAssets.Count > 0
                    ? CapWarnings(missingAssets.Select(m => $"Missing manifest asset: {m}"), "Check extracted ControlManifest.Input.xml.")
                    : Array.Empty<string>();

                if (!inlineDetail && !string.IsNullOrWhiteSpace(savedManifest))
                {
                    return McpToolResults.Success(
                        $"Extracted PCF '{extracted.Name}' ({extracted.Assets.Count} asset(s), missing={missingAssets.Count}).",
                        new
                        {
                            status = "ok",
                            action = "rea_pcf",
                            mode = "extract",
                            extracted.CustomControlId,
                            extracted.Name,
                            extracted.Version,
                            assetCount = extracted.Assets.Count,
                            hasBundleJs = extracted.BundleJs != null,
                            missingAssetsCount = missingAssets.Count,
                            savedManifest,
                            savedToFiles,
                            warnings,
                            errors = Array.Empty<string>()
                        });
                }

                return McpToolResults.Success(
                    $"Extracted PCF '{extracted.Name}' ({extracted.Assets.Count} asset(s), missing={missingAssets.Count}).",
                    new
                    {
                        status = "ok",
                        action = "rea_pcf",
                        mode = "extract",
                        extracted.CustomControlId,
                        extracted.Name,
                        extracted.Version,
                        assetCount = extracted.Assets.Count,
                        hasBundleJs = extracted.BundleJs != null,
                        missingAssets,
                        savedManifest,
                        savedToFiles,
                        warnings,
                        errors = Array.Empty<string>()
                    });
            }

            if (mode == "reverse")
            {
                var workspaceRoot = await ResolveReaWorkspaceRootAsync(payload, resolveWorkspace).ConfigureAwait(false);
                var resolvedOutputDir = ResolveOptionalWorkspacePath(outputDir, workspaceRoot)!;
                var devkitSolName = sourceSol ?? targetSol;
                var devkitWorkspaceDir = !string.IsNullOrWhiteSpace(devkitSolName)
                    ? Path.Combine(workspaceRoot, devkitSolName)
                    : workspaceRoot;
                var ws = PcfReverseHelper.PrepareReverseWorkspace(extracted, resolvedOutputDir, devkitWorkspaceDir);
                var savedToFiles = CollectExistingPaths(ws.ManifestInputPath, ws.IndexTsSkeletonPath, ws.PlanMarkdownPath);
                if (!inlineDetail)
                {
                    return McpToolResults.Success(
                        $"Prepared PCF Mode 2 reverse workspace for '{extracted.Name}'.",
                        new
                        {
                            status = "ok",
                            action = "rea_pcf",
                            mode = "reverse",
                            extracted.CustomControlId,
                            extracted.Name,
                            extracted.Version,
                            assetCount = extracted.Assets.Count,
                            ws.WorkspaceDirectory,
                            ws.ManifestInputPath,
                            ws.IndexTsSkeletonPath,
                            ws.PlanMarkdownPath,
                            recommendedStrategy = ws.Analysis.RecommendedStrategy,
                            hasSourceMap = ws.Analysis.HasSourceMap,
                            isHeavilyObfuscated = ws.Analysis.IsHeavilyObfuscated,
                            savedToFiles,
                            warnings = CapWarnings(ws.Analysis.Notes, $"See {ws.PlanMarkdownPath}."),
                            errors = Array.Empty<string>()
                        });
                }

                return McpToolResults.Success(
                    $"Prepared PCF Mode 2 reverse workspace for '{extracted.Name}'.",
                    new
                    {
                        status = "ok",
                        action = "rea_pcf",
                        mode = "reverse",
                        ws.WorkspaceDirectory,
                        ws.ManifestInputPath,
                        ws.IndexTsSkeletonPath,
                        ws.PlanMarkdownPath,
                        ws.Analysis,
                        savedToFiles
                    });
            }

            var publisher = ResolveTargetPublisher(dstConn!.OrgService, targetSol!, payload);
            // R2-01: Forward askUser confirmation handler
            var deployRes = await PcfRepackager.DeployUnmanagedAsync(
                dstConn.Context, dstConn.OrgService, extracted, publisher, targetSol!, cancellationToken, askUser).ConfigureAwait(false);

            if (!deployRes.Success)
                return McpToolResults.Error(deployRes.ImportResult.ErrorMessage ?? $"Failed to deploy PCF '{extracted.Name}'.");

            if (!TryRecordProgressBatch(checkpointDir, $"pcf:{extracted.Name}", "done", out var cpErr))
            {
                return McpToolResults.Partial(
                    $"Deployed PCF '{extracted.Name}' into '{targetSol}', but failed to persist checkpoint progress: {cpErr}",
                    new { status = "checkpoint_write_failed", action = "rea_pcf", deployRes, checkpointError = cpErr });
            }

            return McpToolResults.Success(
                $"Deployed PCF '{extracted.Name}' as Unmanaged into '{targetSol}' (tempDeleted={deployRes.ImportResult.TempSolutionDeleted}).",
                deployRes);
        }

        // ── 5. Plugin Reverse Pipeline (Phase 7, R2-09) ───────────────────────
        private static async Task<CallToolResult> RunPluginAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var sourceEnv = payload.GetNullableString("source_env")?.Trim() ?? defaultEnv;
            var targetEnv = payload.GetNullableString("target_env")?.Trim();
            var targetSol = payload.GetNullableString("target_solution")?.Trim();
            var asmIdRaw = payload.GetNullableString("assembly_id") ?? target;
            var solName = (payload.GetNullableString("source_solution") ?? solutionName)?.Trim();

            if (LooksLikeRawConnectionString(sourceEnv) || LooksLikeRawConnectionString(targetEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden in source_env/target_env.");
            if (!Guid.TryParse(asmIdRaw?.Trim(), out var assemblyId) || assemblyId == Guid.Empty)
                return McpToolResults.Error("target or payload.assembly_id must be a valid pluginassembly GUID for 'rea_plugin'.");
            // R2-09: Require solution scope (solutioncomponent type=92) for REA plugin extraction
            if (string.IsNullOrWhiteSpace(solName))
                return McpToolResults.Error("solution_name or payload.source_solution is required for 'rea_plugin' to scope steps strictly to solutioncomponent type=92.");

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);

            var srcSol = FindSolution(srcConn.OrgService, solName);
            if (srcSol == null)
                return McpToolResults.Error($"Solution '{solName}' not found on '{sourceEnv}'.");
            var allowedStepIds = PluginReversePipeline.LoadSolutionStepIds(srcConn.OrgService, srcSol.Id);

            var includeUnsecureConfig = payload.GetBool("include_unsecure_config", false);
            var inlineDetail = payload.GetBool("inline_detail", false);
            var extracted = PluginReversePipeline.ExtractAssembly(srcConn.OrgService, assemblyId, allowedStepIds);
            if (!includeUnsecureConfig)
                extracted = RedactUnsecureConfig(extracted);

            var workspaceRoot = await ResolveReaWorkspaceRootAsync(payload, resolveWorkspace).ConfigureAwait(false);
            var outputDir = ResolveOptionalWorkspacePath(payload.GetNullableString("output_dir"), workspaceRoot);
            var slnPath = payload.GetNullableString("solution_path") ?? $"{extracted.Name}.sln";
            string? planMarkdownPath = null;
            if (!string.IsNullOrWhiteSpace(outputDir))
                planMarkdownPath = PluginReversePipeline.SaveReverseWorkspace(extracted, outputDir, slnPath, targetEnv, targetSol);

            var plan = PluginReversePipeline.GenerateScaffoldPlan(extracted, slnPath, outputDir ?? ".");
            var managedIdentityDto = extracted.ManagedIdentity == null
                ? null
                : new
                {
                    id = extracted.ManagedIdentity.Id,
                    name = extracted.ManagedIdentity.Name,
                    tenantId = extracted.ManagedIdentity.TenantId,
                    applicationId = extracted.ManagedIdentity.ApplicationId,
                    targetType = extracted.ManagedIdentity.TargetType
                };

            var regPlanPath = !string.IsNullOrWhiteSpace(outputDir) ? Path.Combine(outputDir, "registration-plan.json") : null;
            var primaryDllPath = !string.IsNullOrWhiteSpace(outputDir) && !string.IsNullOrWhiteSpace(extracted.PrimaryDllFileName)
                ? Path.Combine(outputDir, Path.GetFileName(extracted.PrimaryDllFileName))
                : null;
            var nupkgPath = !string.IsNullOrWhiteSpace(outputDir) && extracted.NupkgBytes is { Length: > 0 }
                ? Directory.EnumerateFiles(outputDir, "*.nupkg", SearchOption.TopDirectoryOnly).FirstOrDefault()
                : null;
            var savedToFiles = CollectExistingPaths(regPlanPath, planMarkdownPath, primaryDllPath, nupkgPath);

            var stepsCount = extracted.Types.Sum(t => t.Steps.Count);
            var customApisCount = extracted.Types.Sum(t => t.CustomApis?.Count ?? 0);
            var workflowActivitiesCount = extracted.Types.Count(t => t.IsWorkflowActivity);

            if (!string.IsNullOrWhiteSpace(outputDir) && !inlineDetail)
            {
                return McpToolResults.Success(
                    $"Extracted plugin '{extracted.Name}' (isPackage={extracted.IsPackage}, types={extracted.Types.Count}, steps={stepsCount}, scopedSteps={allowedStepIds.Count}). Full details saved to '{outputDir}'.",
                    new
                    {
                        status = "ok",
                        action = "rea_plugin",
                        extracted.AssemblyId,
                        extracted.Name,
                        extracted.Version,
                        extracted.SourceType,
                        extracted.IsPackage,
                        extracted.PrimaryDllFileName,
                        dllBytes = extracted.PrimaryDllBytes.Length,
                        typesCount = extracted.Types.Count,
                        stepsCount,
                        scopedStepsCount = allowedStepIds.Count,
                        customApisCount,
                        workflowActivitiesCount,
                        nugetDependenciesCount = extracted.NugetDependencies.Count,
                        managedIdentity = managedIdentityDto,
                        planMarkdownPath,
                        registrationPlanPath = File.Exists(regPlanPath) ? regPlanPath : null,
                        savedToFiles,
                        warnings = CapWarnings(
                            extracted.Types.SelectMany(t => t.Steps).SelectMany(s => s.ManualReviewNotes ?? []),
                            "See registration-plan.json for full details."),
                        errors = Array.Empty<string>(),
                        unsecureConfigIncluded = includeUnsecureConfig
                    });
            }

            return McpToolResults.Success(
                $"Extracted plugin '{extracted.Name}' (isPackage={extracted.IsPackage}, types={extracted.Types.Count}, scopedSteps={allowedStepIds.Count}).",
                new
                {
                    status = "ok",
                    action = "rea_plugin",
                    extracted.AssemblyId,
                    extracted.Name,
                    extracted.Version,
                    extracted.SourceType,
                    extracted.IsPackage,
                    extracted.PrimaryDllFileName,
                    dllBytes = extracted.PrimaryDllBytes.Length,
                    typesCount = extracted.Types.Count,
                    stepsCount,
                    scopedStepsCount = allowedStepIds.Count,
                    extracted.NugetDependencies,
                    managedIdentity = managedIdentityDto,
                    extracted.Types,
                    plan,
                    planMarkdownPath,
                    savedToFiles,
                    unsecureConfigIncluded = includeUnsecureConfig
                });
        }

        // ── 5b. WebResource Reverse Pipeline (REA-WEBRESOURCE-PLAN.md) ────────
        private static async Task<CallToolResult> RunWebResourceAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var mode = (payload.GetNullableString("mode") ?? "extract").Trim().ToLowerInvariant();
            if (mode is not ("plan" or "extract"))
                return McpToolResults.Error($"Invalid mode '{mode}' for 'rea_webresource'. Use 'plan' or 'extract'.");

            var sourceEnv = payload.GetNullableString("source_env")?.Trim() ?? defaultEnv;
            var targetEnv = payload.GetNullableString("target_env")?.Trim();
            var solName = (payload.GetNullableString("source_solution") ?? solutionName ?? target)?.Trim();
            var targetSol = payload.GetNullableString("target_solution")?.Trim();
            var rawCheckpointDir = payload.GetNullableString("checkpoint_dir")?.Trim();

            if (LooksLikeRawConnectionString(sourceEnv) || LooksLikeRawConnectionString(targetEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden in source_env/target_env.");
            if (string.IsNullOrWhiteSpace(solName))
                return McpToolResults.Error("solution_name or payload.source_solution is required for 'rea_webresource'.");
            if (string.IsNullOrWhiteSpace(rawCheckpointDir))
                return McpToolResults.Error("payload.checkpoint_dir is required for 'rea_webresource'.");

            // Reading from source_env is strictly read-only — allowed even when source_env has dryRun=true.
            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
            var srcSol = FindSolution(srcConn.OrgService, solName);
            if (srcSol == null)
                return McpToolResults.Error($"Solution '{solName}' not found on '{sourceEnv}'.");

            var publisherPrefix = TryResolvePublisherPrefix(srcConn.OrgService, srcSol);
            var workspaceRoot = await ResolveReaWorkspaceRootAsync(payload, resolveWorkspace).ConfigureAwait(false);
            var checkpointDir = ResolveOptionalWorkspacePath(rawCheckpointDir, workspaceRoot)!;
            var projectDir = ResolveOptionalWorkspacePath(payload.GetNullableString("project_dir"), workspaceRoot);

            var result = WebResourceReversePipeline.Run(
                srcConn.OrgService,
                srcSol.Id,
                solName,
                publisherPrefix,
                checkpointDir,
                workspaceRoot,
                projectDir,
                mode,
                targetEnv,
                targetSol);

            var inlineDetail = payload.GetBool("inline_detail", false);
            var savedToFiles = CollectExistingPaths(result.ManifestPath, result.PlanMarkdownPath, result.ExtractedDirectory);

            if (!inlineDetail)
            {
                return McpToolResults.Success(
                    $"Processed {result.TotalCount} Web Resource(s) for '{solName}' (mode={result.Mode}, custom={result.CustomScriptsCount}, devkit={result.DevKitGeneratedCount}, static={result.StaticAssetsCount}).",
                    new
                    {
                        status = "ok",
                        action = "rea_webresource",
                        workspaceRoot,
                        checkpointDir,
                        result.SolutionName,
                        result.PublisherPrefix,
                        result.Mode,
                        result.HasTypeScriptOrSourceMaps,
                        result.RecommendedProjectType,
                        result.ManifestPath,
                        result.PlanMarkdownPath,
                        result.ExtractedDirectory,
                        result.TotalCount,
                        result.CustomScriptsCount,
                        result.DevKitGeneratedCount,
                        result.StaticAssetsCount,
                        savedToFiles,
                        warnings = Array.Empty<string>(),
                        errors = Array.Empty<string>()
                    });
            }

            return McpToolResults.Success(
                $"Processed {result.TotalCount} Web Resource(s) for '{solName}' (mode={result.Mode}, custom={result.CustomScriptsCount}, devkit={result.DevKitGeneratedCount}, static={result.StaticAssetsCount}).",
                new
                {
                    status = "ok",
                    action = "rea_webresource",
                    workspaceRoot,
                    checkpointDir,
                    result.SolutionName,
                    result.PublisherPrefix,
                    result.Mode,
                    result.HasTypeScriptOrSourceMaps,
                    result.RecommendedProjectType,
                    result.ManifestPath,
                    result.PlanMarkdownPath,
                    result.ExtractedDirectory,
                    result.TotalCount,
                    result.CustomScriptsCount,
                    result.DevKitGeneratedCount,
                    result.StaticAssetsCount,
                    savedToFiles,
                    result.Items
                });
        }

        // ── 5c. SSRS Report Reverse Pipeline (REA-REPORT-PLAN.md) ─────────────
        private static async Task<CallToolResult> RunReportAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var mode = (payload.GetNullableString("mode") ?? "extract").Trim().ToLowerInvariant();
            if (mode is not ("plan" or "extract"))
                return McpToolResults.Error($"Invalid mode '{mode}' for 'rea_report'. Use 'plan' or 'extract'.");

            var sourceEnv = payload.GetNullableString("source_env")?.Trim() ?? defaultEnv;
            var targetEnv = payload.GetNullableString("target_env")?.Trim();
            var solName = (payload.GetNullableString("source_solution") ?? solutionName ?? target)?.Trim();
            var targetSol = payload.GetNullableString("target_solution")?.Trim();
            var rawCheckpointDir = payload.GetNullableString("checkpoint_dir")?.Trim();

            if (LooksLikeRawConnectionString(sourceEnv) || LooksLikeRawConnectionString(targetEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden in source_env/target_env.");
            if (string.IsNullOrWhiteSpace(solName))
                return McpToolResults.Error("solution_name or payload.source_solution is required for 'rea_report'.");
            if (string.IsNullOrWhiteSpace(rawCheckpointDir))
                return McpToolResults.Error("payload.checkpoint_dir is required for 'rea_report'.");

            // Reading from source_env is strictly read-only — allowed even when source_env has dryRun=true.
            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
            var srcSol = FindSolution(srcConn.OrgService, solName);
            if (srcSol == null)
                return McpToolResults.Error($"Solution '{solName}' not found on '{sourceEnv}'.");

            var publisherPrefix = TryResolvePublisherPrefix(srcConn.OrgService, srcSol);
            var workspaceRoot = await ResolveReaWorkspaceRootAsync(payload, resolveWorkspace).ConfigureAwait(false);
            var checkpointDir = ResolveOptionalWorkspacePath(rawCheckpointDir, workspaceRoot)!;
            var projectDir = ResolveOptionalWorkspacePath(payload.GetNullableString("project_dir"), workspaceRoot);

            var result = ReportReversePipeline.Run(
                srcConn.OrgService,
                srcSol.Id,
                solName,
                publisherPrefix,
                checkpointDir,
                workspaceRoot,
                projectDir,
                mode,
                targetEnv,
                targetSol);

            var inlineDetail = payload.GetBool("inline_detail", false);
            var savedToFiles = CollectExistingPaths(result.ManifestPath, result.PlanMarkdownPath, result.ExtractedDirectory);

            if (!inlineDetail)
            {
                return McpToolResults.Success(
                    $"Processed {result.TotalCount} SSRS Report(s) for '{solName}' (mode={result.Mode}).",
                    new
                    {
                        status = "ok",
                        action = "rea_report",
                        workspaceRoot,
                        checkpointDir,
                        result.SolutionName,
                        result.PublisherPrefix,
                        result.Mode,
                        result.ManifestPath,
                        result.PlanMarkdownPath,
                        result.ExtractedDirectory,
                        result.TotalCount,
                        savedToFiles,
                        warnings = Array.Empty<string>(),
                        errors = Array.Empty<string>()
                    });
            }

            return McpToolResults.Success(
                $"Processed {result.TotalCount} SSRS Report(s) for '{solName}' (mode={result.Mode}).",
                new
                {
                    status = "ok",
                    action = "rea_report",
                    workspaceRoot,
                    checkpointDir,
                    result.SolutionName,
                    result.PublisherPrefix,
                    result.Mode,
                    result.ManifestPath,
                    result.PlanMarkdownPath,
                    result.ExtractedDirectory,
                    result.TotalCount,
                    savedToFiles,
                    result.Items
                });
        }

        // ── 5d. UI Parity Reverse Pipeline (REA-UI-PLAN.md) ───────────────────
        private static async Task<CallToolResult> RunUiAsync(
            IMcpConnectionResolver connections,
            string? target,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var mode = (payload.GetNullableString("mode") ?? "extract").Trim().ToLowerInvariant();
            if (mode is not ("plan" or "extract"))
                return McpToolResults.Error($"Invalid mode '{mode}' for 'rea_ui'. Use 'plan' or 'extract'.");

            var sourceEnv = payload.GetNullableString("source_env")?.Trim() ?? defaultEnv;
            var targetEnv = payload.GetNullableString("target_env")?.Trim();
            var solName = (payload.GetNullableString("source_solution") ?? solutionName ?? target)?.Trim();
            var targetSol = payload.GetNullableString("target_solution")?.Trim();
            var rawCheckpointDir = payload.GetNullableString("checkpoint_dir")?.Trim();

            if (LooksLikeRawConnectionString(sourceEnv) || LooksLikeRawConnectionString(targetEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden in source_env/target_env.");
            if (string.IsNullOrWhiteSpace(solName))
                return McpToolResults.Error("solution_name or payload.source_solution is required for 'rea_ui'.");
            if (string.IsNullOrWhiteSpace(rawCheckpointDir))
                return McpToolResults.Error("payload.checkpoint_dir is required for 'rea_ui'.");

            // Reading from source_env is strictly read-only — allowed even when source_env has dryRun=true.
            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
            var srcSol = FindSolution(srcConn.OrgService, solName);
            if (srcSol == null)
                return McpToolResults.Error($"Solution '{solName}' not found on '{sourceEnv}'.");

            var workspaceRoot = await ResolveReaWorkspaceRootAsync(payload, resolveWorkspace).ConfigureAwait(false);
            var checkpointDir = ResolveOptionalWorkspacePath(rawCheckpointDir, workspaceRoot)!;

            var result = UiReversePipeline.Run(
                srcConn.OrgService,
                srcSol.Id,
                solName,
                checkpointDir,
                mode,
                targetEnv,
                targetSol);

            var inlineDetail = payload.GetBool("inline_detail", false);
            var savedToFiles = CollectExistingPaths(
                result.ManifestPath,
                result.PlanMarkdownPath,
                result.CommandsFilePath,
                result.GridControlsFilePath,
                result.AppModulesFilePath);
            var totals = new
            {
                fullEntities = result.FullEntitiesCount,
                forms = result.FormsCount,
                views = result.ViewsCount,
                charts = result.ChartsCount,
                dashboards = result.DashboardsCount,
                dialogs = result.DialogsCount,
                tableGridPcfs = result.TableGridPcfCount,
                ribbons = result.RibbonsCount,
                appModules = result.AppModulesCount,
                appActions = result.AppActionsCount,
                siteMaps = result.SiteMapsCount
            };

            if (!inlineDetail)
            {
                return McpToolResults.Success(
                    $"Extracted UI parity blueprint for '{solName}' (fullEntities={result.FullEntitiesCount}, forms={result.FormsCount}, views={result.ViewsCount}, charts={result.ChartsCount}, dashboards={result.DashboardsCount}, dialogs={result.DialogsCount}, tableGridPcfs={result.TableGridPcfCount}, ribbons={result.RibbonsCount}, appModules={result.AppModulesCount}, appActions={result.AppActionsCount}).",
                    new
                    {
                        status = "ok",
                        action = "rea_ui",
                        workspaceRoot,
                        checkpointDir,
                        result.SolutionName,
                        result.Mode,
                        result.OutputDirectory,
                        result.ManifestPath,
                        result.PlanMarkdownPath,
                        result.CommandsFilePath,
                        result.GridControlsFilePath,
                        result.AppModulesFilePath,
                        totals,
                        savedToFiles,
                        warnings = Array.Empty<string>(),
                        errors = Array.Empty<string>()
                    });
            }

            return McpToolResults.Success(
                $"Extracted UI parity blueprint for '{solName}' (fullEntities={result.FullEntitiesCount}, forms={result.FormsCount}, views={result.ViewsCount}, charts={result.ChartsCount}, dashboards={result.DashboardsCount}, dialogs={result.DialogsCount}, tableGridPcfs={result.TableGridPcfCount}, ribbons={result.RibbonsCount}, appModules={result.AppModulesCount}, appActions={result.AppActionsCount}).",
                new
                {
                    status = "ok",
                    action = "rea_ui",
                    workspaceRoot,
                    checkpointDir,
                    result.SolutionName,
                    result.Mode,
                    result.OutputDirectory,
                    result.ManifestPath,
                    result.PlanMarkdownPath,
                    result.CommandsFilePath,
                    result.GridControlsFilePath,
                    result.AppModulesFilePath,
                    totals,
                    savedToFiles,
                    ribbons = result.Ribbons,
                    perEntitySummary = result.PerEntitySummary
                });
        }

        private static string[] CollectExistingPaths(params string?[] candidates)
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in candidates)
            {
                if (string.IsNullOrWhiteSpace(c)) continue;
                if ((File.Exists(c) || Directory.Exists(c)) && seen.Add(c))
                    list.Add(c);
            }
            return list.ToArray();
        }

        private static string[] CapWarnings(IEnumerable<string>? warnings, string overflowHint, int maxItems = 8, int maxItemChars = 180)
        {
            if (warnings == null) return [];
            var all = warnings.Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim()).ToList();
            if (all.Count == 0) return [];
            var capped = all.Take(maxItems)
                .Select(w => w.Length > maxItemChars ? w[..(maxItemChars - 3)] + "..." : w)
                .ToList();
            if (all.Count > maxItems)
                capped.Add($"(+{all.Count - maxItems} more — {overflowHint})");
            return capped.ToArray();
        }

        private static string? TryResolvePublisherPrefix(IOrganizationService orgService, Entity solutionEntity)
        {
            var pubRef = solutionEntity.GetAttributeValue<EntityReference>("publisherid");
            if (pubRef == null || pubRef.Id == Guid.Empty)
                return null;
            try
            {
                var pub = orgService.Retrieve("publisher", pubRef.Id, new ColumnSet("customizationprefix"));
                return pub?.GetAttributeValue<string>("customizationprefix")?.Trim();
            }
            catch
            {
                return null;
            }
        }

        // ── 6. SmartGuidScanner (Phase 2 + 7, R2-11) ──────────────────────────
        private static async Task<CallToolResult> RunScanGuidsAsync(
            IMcpConnectionResolver connections,
            McpPayload payload,
            string? defaultEnv,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            // R3-13: Validate all required parameters BEFORE any filesystem existence checks or scanning
            var directory = payload.GetNullableString("directory")?.Trim();
            var idMapPath = payload.GetNullableString("id_map_path")?.Trim();
            var rewrite = payload.GetBool("rewrite", false);
            var extensions = payload.GetStringArray("extensions");

            if (string.IsNullOrWhiteSpace(directory))
                return McpToolResults.Error("payload.directory is required for 'rea_scan_guids'.");
            if (string.IsNullOrWhiteSpace(idMapPath))
                return McpToolResults.Error("payload.id_map_path is required for 'rea_scan_guids'.");
            if (!Directory.Exists(directory))
                return McpToolResults.Error($"payload.directory '{directory}' does not exist.");
            if (!File.Exists(idMapPath))
                return McpToolResults.Error($"payload.id_map_path '{idMapPath}' does not exist.");

            IdMapStore idMap;
            try
            {
                idMap = IdMapStore.LoadFromFileStrict(idMapPath);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Invalid payload.id_map_path '{idMapPath}': {ex.Message}");
            }

            if (!SmartGuidScanner.TryResolvePhysicalPath(directory, out var canonicalDir, out var dirResolveErr))
                return McpToolResults.Error($"Cannot verify physical path for payload.directory '{directory}': {dirResolveErr}");
            if (!SmartGuidScanner.TryResolvePhysicalPath(idMapPath, out var canonicalIdMapPath, out var idMapResolveErr))
                return McpToolResults.Error($"Cannot verify physical path for payload.id_map_path '{idMapPath}': {idMapResolveErr}");

            string? verifiedWorkspaceRoot = null;

            // R2-11 / R3-06 / R4-06: Enforce fail-closed physical workspace boundary & confirmation before bulk rewrite
            if (rewrite)
            {
                var rootPath = Path.GetPathRoot(canonicalDir);
                if (!string.IsNullOrWhiteSpace(rootPath) &&
                    string.Equals(canonicalDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                                  rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                                  SmartGuidScanner.PathComparison))
                {
                    return McpToolResults.Error("Refusing to run bulk GUID rewrite on filesystem root directory.");
                }

                if (resolveWorkspace == null)
                {
                    return McpToolResults.Error(
                        "Refusing bulk GUID rewrite because workspace root cannot be verified (no workspace resolver configured).");
                }

                var workspace = await resolveWorkspace().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
                {
                    return McpToolResults.Error(
                        "Refusing bulk GUID rewrite because workspace root could not be resolved to an existing directory.");
                }

                if (!SmartGuidScanner.TryResolvePhysicalPath(workspace, out verifiedWorkspaceRoot, out var wsResolveErr))
                {
                    return McpToolResults.Error(
                        $"Refusing bulk GUID rewrite because workspace physical path could not be verified: {wsResolveErr}");
                }

                if (!SmartGuidScanner.IsPathInsideDirectory(canonicalDir, verifiedWorkspaceRoot))
                {
                    return McpToolResults.Error(
                        $"Refusing bulk GUID rewrite outside workspace boundary. Target '{canonicalDir}' is not inside workspace '{verifiedWorkspaceRoot}'.");
                }

                // R3-06 / R4-06: Pre-check that no candidate file/directory under directory is a broken/looping/escaping symlink BEFORE confirmation
                var allowedExtsCheck = extensions != null
                    ? new HashSet<string>(extensions.Select(e => e.StartsWith('.') ? e : "." + e), StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".cs", ".js", ".ts", ".xml", ".json", ".xaml" };
                try
                {
                    foreach (var candidateFile in Directory.EnumerateFiles(canonicalDir, "*", SearchOption.AllDirectories))
                    {
                        if (!allowedExtsCheck.Contains(Path.GetExtension(candidateFile)))
                            continue;
                        if (!SmartGuidScanner.TryResolvePhysicalPath(candidateFile, out var physicalFile, out var fileResolveErr))
                        {
                            return McpToolResults.Error(
                                $"Refusing bulk GUID rewrite: cannot verify physical path for '{candidateFile}': {fileResolveErr}");
                        }
                        if (!SmartGuidScanner.IsPathInsideDirectory(physicalFile, canonicalDir) ||
                            !SmartGuidScanner.IsPathInsideDirectory(physicalFile, verifiedWorkspaceRoot))
                        {
                            return McpToolResults.Error(
                                $"Refusing bulk GUID rewrite: symlink/reparse target '{physicalFile}' for '{candidateFile}' resolves outside workspace boundary '{verifiedWorkspaceRoot}'.");
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Error(
                        $"Refusing bulk GUID rewrite: failed to enumerate/verify physical workspace files under '{canonicalDir}': {ex.Message}");
                }
            }

            var preview = SmartGuidScanner.ScanDirectory(canonicalDir, idMap, extensions, verifiedWorkspaceRoot, canonicalIdMapPath);

            if (!rewrite)
            {
                return McpToolResults.Success(
                    $"SmartGuidScanner (scan): {preview.TotalHits} hit(s) across {preview.FilesWithHits}/{preview.FilesScanned} file(s), modified=0.",
                    preview);
            }

            // Preview has 0 hits -> nothing to rewrite
            if (preview.TotalHits == 0)
            {
                return McpToolResults.Success(
                    $"SmartGuidScanner (rewrite): 0 hit(s) across {preview.FilesScanned} file(s), modified=0.",
                    preview);
            }

            // Check bypass policy from active connection if available (default None)
            var bypass = ElicitationBypassPolicy.None;
            try
            {
                var activeConn = await connections.ResolveAsync(defaultEnv, cancellationToken).ConfigureAwait(false);
                bypass = activeConn.Context.ElicitationPolicy;
            }
            catch
            {
                bypass = ElicitationBypassPolicy.None;
            }

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                bypass,
                $"Rewrite {preview.TotalHits} stale GUID reference(s) across {preview.FilesWithHits} file(s) under '{canonicalDir}'?",
                "confirmBulkGuidRewrite",
                "Yes, rewrite matched GUIDs in workspace files",
                $"Bulk GUID rewrite in '{canonicalDir}' ({preview.FilesWithHits} file(s), {preview.TotalHits} hit(s))",
                cancelledResult: new { status = "not_confirmed", directory = canonicalDir, preview.FilesWithHits, preview.TotalHits },
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (blocked != null)
                return blocked;

            var report = SmartGuidScanner.RewriteDirectory(canonicalDir, idMap, extensions, verifiedWorkspaceRoot, canonicalIdMapPath);
            return McpToolResults.Success(
                $"SmartGuidScanner (rewrite): {report.TotalHits} hit(s) across {report.FilesWithHits}/{report.FilesScanned} file(s), modified={report.FilesModified}.",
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
            // R2-02: Validate mode & required parameters BEFORE any I/O
            var mode = (payload.GetNullableString("mode") ?? "extract").Trim().ToLowerInvariant();
            if (mode is not ("extract" or "deploy"))
                return McpToolResults.Error($"Invalid mode '{mode}' for 'rea_connector'. Use 'extract' or 'deploy'.");

            var sourceEnv = payload.GetNullableString("source_env")?.Trim() ?? defaultEnv;
            var connIdRaw = payload.GetNullableString("connector_id") ?? target;
            if (LooksLikeRawConnectionString(sourceEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden in source_env.");
            if (!Guid.TryParse(connIdRaw?.Trim(), out var connectorId) || connectorId == Guid.Empty)
                return McpToolResults.Error("target or payload.connector_id must be a valid connector GUID for 'rea_connector'.");

            var targetEnv = payload.GetNullableString("target_env")?.Trim();
            var sourceSol = payload.GetNullableString("source_solution")?.Trim();
            var targetSol = (payload.GetNullableString("target_solution") ?? solutionName)?.Trim();
            var checkpointDir = payload.GetNullableString("checkpoint_dir")?.Trim();
            if (mode == "deploy")
            {
                if (string.IsNullOrWhiteSpace(targetEnv) || string.IsNullOrWhiteSpace(targetSol))
                    return McpToolResults.Error("payload.target_env and solution_name (or payload.target_solution) are required for 'rea_connector' deploy.");
                if (string.IsNullOrWhiteSpace(checkpointDir))
                    return McpToolResults.Error("A verified payload.checkpoint_dir (created by 'rea_preflight') is required for 'rea_connector' deploy.");
                if (LooksLikeRawConnectionString(targetEnv))
                    return McpToolResults.Error("Raw connection strings or URLs are forbidden in target_env.");
            }

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);

            // R2-03 / R3-03: Enforce unified preflight guardrails before deploying
            ConnectionBundle? dstConn = null;
            if (mode == "deploy")
            {
                dstConn = await connections.ResolveAsync(targetEnv!, cancellationToken).ConfigureAwait(false);
                var guardError = ValidateMutationPreflightGuard(
                    srcConn, dstConn, sourceEnv ?? connections.StartupEnvId, targetEnv!, sourceSol, targetSol!, checkpointDir);
                if (guardError != null)
                    return guardError;
            }

            var extracted = EnterpriseConfigReplayHelper.ExtractCustomConnector(srcConn.OrgService, connectorId);

            if (mode == "extract")
                return McpToolResults.Success($"Extracted Custom Connector '{extracted.Name}'.", extracted);

            var publisher = ResolveTargetPublisher(dstConn!.OrgService, targetSol!, payload);
            var deployRes = await EnterpriseConfigReplayHelper.DeployCustomConnectorAsync(
                dstConn.Context, dstConn.OrgService, extracted, publisher, targetSol!, cancellationToken, askUser).ConfigureAwait(false);

            if (!deployRes.Success)
                return McpToolResults.Error(deployRes.ImportResult.ErrorMessage ?? $"Failed to deploy Custom Connector '{extracted.Name}'.");

            if (!TryRecordProgressBatch(checkpointDir, $"connector:{extracted.Name}", "done", out var cpErr))
            {
                return McpToolResults.Partial(
                    $"Deployed Custom Connector '{extracted.Name}' into '{targetSol}', but failed to persist checkpoint progress: {cpErr}",
                    new { status = "checkpoint_write_failed", action = "rea_connector", deployRes, checkpointError = cpErr });
            }

            return McpToolResults.Success(
                $"Deployed Custom Connector '{extracted.Name}' into '{targetSol}' (tempDeleted={deployRes.ImportResult.TempSolutionDeleted}).",
                deployRes);
        }

        // ── 8. Enterprise Config & Seed Data Replay (Phase 8, R2-03, R2-10, R3-01, R3-03) ───
        private static async Task<CallToolResult> RunReplayConfigAsync(
            IMcpConnectionResolver connections,
            string? solutionName,
            McpPayload payload,
            string? defaultEnv,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var sourceEnv = payload.GetNullableString("source_env")?.Trim() ?? defaultEnv;
            var targetEnv = payload.GetNullableString("target_env")?.Trim();
            var checkpointDir = payload.GetNullableString("checkpoint_dir")?.Trim();
            var sourceSol = payload.GetNullableString("source_solution")?.Trim();
            var targetSol = (payload.GetNullableString("target_solution") ?? solutionName)?.Trim();

            if (LooksLikeRawConnectionString(sourceEnv) || LooksLikeRawConnectionString(targetEnv))
                return McpToolResults.Error("Raw connection strings or URLs are forbidden in source_env/target_env.");
            if (string.IsNullOrWhiteSpace(targetEnv))
                return McpToolResults.Error("payload.target_env is required for 'rea_replay_config'.");
            if (string.IsNullOrWhiteSpace(targetSol))
                return McpToolResults.Error("solution_name (or payload.target_solution) is required for 'rea_replay_config'.");
            if (string.IsNullOrWhiteSpace(checkpointDir))
                return McpToolResults.Error("A verified payload.checkpoint_dir (created by 'rea_preflight') is required for 'rea_replay_config'.");

            // R3-01 / R4-02: Distinguish omitted vs null vs empty [] vs non-empty record_ids BEFORE any Dataverse/filesystem I/O
            var filterIds = new HashSet<Guid>();
            var hasExplicitRecordFilter = false;
            if (payload.TryGetNode("record_ids", out var recordIdsNode))
            {
                if (recordIdsNode == null)
                    return McpToolResults.Error(
                        "payload.record_ids cannot be null. Supply a non-empty JSON array of valid GUIDs, or omit payload.record_ids to request a confirmed full-table replay.");
                if (recordIdsNode is not JsonArray recordIdsArr)
                    return McpToolResults.Error("payload.record_ids must be a non-empty JSON array of record GUIDs.");
                if (recordIdsArr.Count == 0)
                    return McpToolResults.Error(
                        "payload.record_ids cannot be empty ([]). Supply one or more valid record GUIDs, or omit payload.record_ids to request a confirmed full-table replay.");

                hasExplicitRecordFilter = true;
                foreach (var item in recordIdsArr)
                {
                    if (item is not JsonValue jv || !jv.TryGetValue<string>(out var raw) ||
                        !Guid.TryParse(raw?.Trim(), out var gid) || gid == Guid.Empty)
                    {
                        return McpToolResults.Error($"Invalid GUID '{item?.ToJsonString() ?? "null"}' in payload.record_ids.");
                    }
                    filterIds.Add(gid);
                }
            }

            // R3-12 / R4-07: Strictly distinguish omitted vs null vs empty [] vs non-empty string arrays.
            // Reject null, empty [], non-string elements (numbers/booleans/objects/null), whitespace, and invalid logical names.
            // Only default to CanonicalEnterpriseConfigOrder when BOTH tables and seed_tables are omitted.
            if (!TryReadStrictTableArray(payload, "tables", out var hasTablesKey, out var explicitTables, out var tablesErr))
                return McpToolResults.Error(tablesErr!);
            if (!TryReadStrictTableArray(payload, "seed_tables", out var hasSeedTablesKey, out var seedTables, out var seedTablesErr))
                return McpToolResults.Error(seedTablesErr!);

            IReadOnlyList<string> requestedTables;
            if (hasTablesKey)
            {
                requestedTables = explicitTables;
            }
            else if (hasSeedTablesKey)
            {
                // Seed-only mode: do NOT implicitly pull in CanonicalEnterpriseConfigOrder
                requestedTables = [];
            }
            else
            {
                requestedTables = EnterpriseConfigReplayHelper.CanonicalEnterpriseConfigOrder;
            }

            var allTables = requestedTables.Concat(seedTables)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (allTables.Length == 0)
                return McpToolResults.Error("At least one table must be specified via payload.tables or payload.seed_tables.");

            // R4-04: Inspect existing progress.json and id-map.json BEFORE any Dataverse I/O or confirmation
            if (!TryInspectProgressBatch(checkpointDir, "replay_config", out var existingBatchStatus, out var progressInspectErr))
                return McpToolResults.Error($"Cannot proceed with 'rea_replay_config': {progressInspectErr}");

            if (string.Equals(existingBatchStatus, "recovery_required", StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error(
                    $"Batch 'replay_config' in checkpoint '{checkpointDir}' is in 'recovery_required' state because target Dataverse records were created with remapped/platform-generated GUIDs while id-map.json failed to persist. Blind retry is blocked to prevent duplicates. Reconcile target records and id-map.json manually, then update progress.json before resuming.",
                    details: new { status = "recovery_required", action = "rea_replay_config", batchStatus = "recovery_required", checkpointDir });

            var idMapPath = payload.GetNullableString("id_map_path")?.Trim();
            var effectiveIdMapPath = !string.IsNullOrWhiteSpace(idMapPath)
                ? idMapPath
                : Path.Combine(Path.GetFullPath(checkpointDir), "id-map.json");

            // R5-01: Reject directory path for id-map.json BEFORE any Dataverse mutation
            if (Directory.Exists(effectiveIdMapPath))
                return McpToolResults.Error(
                    $"Cannot proceed with 'rea_replay_config': IdMap path '{effectiveIdMapPath}' points to a directory, not a file.",
                    details: new { status = "invalid_id_map", action = "rea_replay_config", idMapPath = effectiveIdMapPath });

            // R5-04: If progress.json indicates replay already ran, a missing id-map.json must fail closed instead of treating it as a brand-new run
            if (!File.Exists(effectiveIdMapPath) &&
                existingBatchStatus is "done" or "partial" or "checkpoint_failed")
            {
                return McpToolResults.Error(
                    $"Cannot proceed with 'rea_replay_config': progress.json records batch status '{existingBatchStatus}', but IdMap file '{effectiveIdMapPath}' is missing. Restore id-map.json or reconcile target records and start a fresh checkpoint_dir.",
                    details: new { status = "missing_id_map", action = "rea_replay_config", batchStatus = existingBatchStatus, idMapPath = effectiveIdMapPath });
            }

            IdMapStore idMap;
            if (File.Exists(effectiveIdMapPath))
            {
                try
                {
                    idMap = IdMapStore.LoadFromFileStrict(effectiveIdMapPath);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Error(
                        $"Cannot proceed with 'rea_replay_config': IdMap file '{effectiveIdMapPath}' is invalid or corrupted: {ex.Message}",
                        details: new { status = "invalid_id_map", action = "rea_replay_config", idMapPath = effectiveIdMapPath });
                }
            }
            else
            {
                idMap = new IdMapStore();
            }

            var srcConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
            var dstConn = await connections.ResolveAsync(targetEnv, cancellationToken).ConfigureAwait(false);

            // R2-03 / R3-03 / R4-03: Enforce unified mandatory preflight guardrails
            var guardError = ValidateMutationPreflightGuard(
                srcConn, dstConn, sourceEnv ?? connections.StartupEnvId, targetEnv, sourceSol, targetSol, checkpointDir);
            if (guardError != null)
                return guardError;

            // Full-table replay (omitted record_ids) follows the configured ElicitationPolicy.
            if (!hasExplicitRecordFilter)
            {
                var confirmBlocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser,
                    dstConn.Context.ElicitationPolicy,
                    $"FULL-TABLE REPLAY: Replay ALL records across table(s) [{string.Join(", ", allTables)}] from '{sourceEnv ?? connections.StartupEnvId}' to '{targetEnv}' (target solution '{targetSol}', no payload.record_ids filter supplied)?",
                    "confirmFullTableReplay",
                    "Yes, explicitly approve full-table replay for all selected table(s)",
                    $"Full-table config replay from '{sourceEnv ?? connections.StartupEnvId}' to '{targetEnv}' ({targetSol}: {string.Join(", ", allTables)})",
                    cancelledResult: new { status = "not_confirmed", action = "rea_replay_config", sourceEnv = sourceEnv ?? connections.StartupEnvId, targetEnv, targetSolution = targetSol, tables = allTables },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (confirmBlocked != null)
                    return confirmBlocked;
            }

            // R2-10: Retrieve all pages with PagingInfo loop and explicit record_ids scope filter
            var recordsByTable = new Dictionary<string, IReadOnlyList<Entity>>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in allTables)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rows = RetrieveAllPages(srcConn.OrgService, table, cancellationToken);
                if (hasExplicitRecordFilter)
                    rows = rows.Where(r => filterIds.Contains(r.Id)).ToList();
                if (rows.Count > 0)
                    recordsByTable[table] = rows;
            }

            var results = EnterpriseConfigReplayHelper.ReplayEnterpriseConfigBundle(
                dstConn.Context, dstConn.OrgService, recordsByTable, idMap,
                activateParentsAfterChildren: payload.GetBool("activate_parents", true),
                cancellationToken: cancellationToken);

            var totalCreated = results.Sum(r => r.CreatedCount);
            var totalRemapped = results.Sum(r => r.RemappedGuidCount);
            var totalFailures = results.Sum(r => r.FailedCount);
            var totalCollisions = results.Sum(r => r.CollisionCount);

            // R4-04: Persist id-map.json FIRST before recording any progress.json batch status
            string? idMapSaveError = null;
            if (totalCreated > 0 || idMap.Count > 0 || !string.IsNullOrWhiteSpace(idMapPath))
            {
                try
                {
                    idMap.SaveToFile(effectiveIdMapPath);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    idMapSaveError = $"Failed to save id-map.json at '{effectiveIdMapPath}': {ex.Message}";
                }
            }

            // R4-04: NEVER mark progress 'done' when IdMap persistence failed
            if (idMapSaveError != null)
            {
                var failedBatchStatus = totalRemapped > 0 ? "recovery_required" : "checkpoint_failed";
                TryRecordProgressBatch(checkpointDir, "replay_config", failedBatchStatus, out var progressErrOnIdMapFail);
                var combinedErr = string.Join("; ", new[] { idMapSaveError, progressErrOnIdMapFail }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var recoveryInstructions = totalRemapped > 0
                    ? "Target records were created with remapped/platform-generated GUIDs, but id-map.json failed to save. Do NOT retry blindly (would create duplicates). Query target Dataverse records, reconstruct id-map.json, and clear 'recovery_required' in progress.json before resuming."
                    : "Target records used preserved GUIDs, but id-map.json failed to save. Fix the filesystem/path issue and re-run to complete checkpoint persistence idempotently with 0 duplicates.";

                return McpToolResults.Partial(
                    $"Replayed {totalCreated} record(s) across {results.Count} table(s) on target, but failed to persist id-map.json ({failedBatchStatus}): {combinedErr}",
                    new
                    {
                        status = "checkpoint_write_failed",
                        batchStatus = failedBatchStatus,
                        action = "rea_replay_config",
                        tables = results,
                        idMapPersisted = false,
                        checkpointError = combinedErr,
                        idMapSaveError,
                        progressSaveError = progressErrOnIdMapFail,
                        recoveryInstructions
                    });
            }

            // R2-10 / R3-02 / R4-04: Never return MCP Success or mark progress 'done' when any table had failures or unresolved collisions
            if (totalFailures > 0 || totalCollisions > 0)
            {
                TryRecordProgressBatch(checkpointDir, "replay_config", "partial", out var progressErrOnPartial);
                return McpToolResults.Error(
                    $"Config replay completed with {totalFailures} error(s) and {totalCollisions} unresolved GUID collision(s) across {results.Count} table(s) (created={totalCreated}, skippedExisting={results.Sum(r => r.SkippedExistingCount)}).",
                    details: new { action = "rea_replay_config", batchStatus = "partial", tables = results, idMapPersisted = true, progressSaveError = progressErrOnPartial });
            }

            if (!TryRecordProgressBatch(checkpointDir, "replay_config", "done", out var cpErr))
            {
                return McpToolResults.Partial(
                    $"Replayed {totalCreated} record(s) across {results.Count} table(s) on target and persisted id-map.json, but failed to update progress.json: {cpErr}",
                    new
                    {
                        status = "checkpoint_write_failed",
                        batchStatus = "checkpoint_failed",
                        action = "rea_replay_config",
                        tables = results,
                        idMapPersisted = true,
                        checkpointError = cpErr,
                        progressSaveError = cpErr,
                        recoveryInstructions = "id-map.json was persisted safely. Fix checkpoint progress.json writability and re-run to verify idempotently with 0 duplicates."
                    });
            }

            return McpToolResults.Success(
                $"Replayed {totalCreated} record(s) across {results.Count} table(s) (skippedExisting={results.Sum(r => r.SkippedExistingCount)}).",
                new { action = "rea_replay_config", batchStatus = "done", idMapPath = effectiveIdMapPath, tables = results });
        }

        // ── Guardrail & Helper Methods ────────────────────────────────────────

        /// <summary>
        /// R3-03: Unified mandatory preflight verification executed before EVERY Solution REA mutation
        /// (rea_canvas_app deploy, rea_pcf deploy, rea_connector deploy, rea_replay_config).
        /// Verifies distinct live OrganizationIds via WhoAmI, distinct hosts, non-dry-run target,
        /// live source Managed solution (and ID/version binding against manifest.json when checkpoint_dir is supplied),
        /// and live target Unmanaged solution.
        /// </summary>
        private static CallToolResult? ValidateMutationPreflightGuard(
            ConnectionBundle srcConn,
            ConnectionBundle dstConn,
            string sourceEnv,
            string targetEnv,
            string? sourceSolutionName,
            string targetSolutionName,
            string? checkpointDir)
        {
            if (dstConn.Options.DryRun || dstConn.Context.MutationsBlocked)
                return McpToolResults.Error(
                    $"Target environment '{targetEnv}' is in dry-run / mutations-blocked mode. Refusing Solution REA mutation.");

            if (!TryResolveOrganizationId(srcConn.OrgService, out var srcOrgId, out var srcErr))
                return McpToolResults.Error($"Cannot verify source OrganizationId for '{sourceEnv}' via WhoAmI: {srcErr}");
            if (!TryResolveOrganizationId(dstConn.OrgService, out var dstOrgId, out var dstErr))
                return McpToolResults.Error($"Cannot verify target OrganizationId for '{targetEnv}' via WhoAmI: {dstErr}");

            if (srcOrgId == dstOrgId)
                return McpToolResults.Error(
                    $"source_env '{sourceEnv}' and target_env '{targetEnv}' resolve to the SAME Dataverse organization ({srcOrgId:D}). Refusing mutation.");

            if (!string.IsNullOrWhiteSpace(srcConn.EnvironmentHost) &&
                !string.IsNullOrWhiteSpace(dstConn.EnvironmentHost) &&
                string.Equals(srcConn.EnvironmentHost, dstConn.EnvironmentHost, StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error(
                    $"source_env '{sourceEnv}' and target_env '{targetEnv}' share the same host '{srcConn.EnvironmentHost}'. Refusing mutation.");

            // R4-03: Mandatory verified checkpoint manifest binding (cannot bypass preflight with only source_solution)
            if (string.IsNullOrWhiteSpace(checkpointDir))
                return McpToolResults.Error(
                    "A verified payload.checkpoint_dir (created by 'rea_preflight') is required before any Solution REA mutation.");

            var manifestPath = Path.Combine(Path.GetFullPath(checkpointDir), "manifest.json");
            if (!File.Exists(manifestPath))
                return McpToolResults.Error(
                    $"Checkpoint manifest '{manifestPath}' was not found. Run 'rea_preflight' with this checkpoint_dir before mutating.");

            string manifestJson;
            JsonDocument doc;
            try
            {
                manifestJson = File.ReadAllText(manifestPath);
                if (IdMapStore.HasDuplicateJsonProperties(manifestJson, out var dupManifestKey))
                    return McpToolResults.Error($"Checkpoint manifest '{manifestPath}' contains duplicate JSON property '{dupManifestKey}'. Re-run 'rea_preflight' to regenerate a clean manifest.");
                doc = JsonDocument.Parse(manifestJson);
            }
            catch (Exception ex)
            {
                return McpToolResults.Error($"Checkpoint manifest '{manifestPath}' is invalid JSON: {ex.Message}");
            }

            // R5-04: Validate progress.json structure before mutating on all 4 mutating routes
            if (!TryInspectProgressBatch(checkpointDir, batchKey: null, out _, out var progressGuardErr))
                return McpToolResults.Error($"Invalid checkpoint progress file in '{checkpointDir}': {progressGuardErr}");

            string? boundSrcSolId;
            string? boundSrcSolName;
            string? boundSrcVersion;
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return McpToolResults.Error($"Checkpoint manifest '{manifestPath}' must be a JSON object.");

                var boundSrcOrg = root.TryGetProperty("sourceOrgId", out var p1) && p1.ValueKind == JsonValueKind.String ? p1.GetString() : null;
                var boundDstOrg = root.TryGetProperty("targetOrgId", out var p2) && p2.ValueKind == JsonValueKind.String ? p2.GetString() : null;
                var boundDstName = root.TryGetProperty("targetSolutionName", out var p3) && p3.ValueKind == JsonValueKind.String ? p3.GetString() : null;
                boundSrcSolId = root.TryGetProperty("sourceSolutionId", out var p4) && p4.ValueKind == JsonValueKind.String ? p4.GetString() : null;
                boundSrcSolName = root.TryGetProperty("sourceSolutionName", out var p5) && p5.ValueKind == JsonValueKind.String ? p5.GetString() : null;
                boundSrcVersion = root.TryGetProperty("sourceVersion", out var p6) && p6.ValueKind == JsonValueKind.String ? p6.GetString() : null;

                if (string.IsNullOrWhiteSpace(boundSrcOrg) || string.IsNullOrWhiteSpace(boundDstOrg) ||
                    string.IsNullOrWhiteSpace(boundSrcSolId) || string.IsNullOrWhiteSpace(boundSrcSolName) ||
                    string.IsNullOrWhiteSpace(boundSrcVersion) || string.IsNullOrWhiteSpace(boundDstName))
                {
                    return McpToolResults.Error(
                        $"Checkpoint manifest '{manifestPath}' is missing required identity/solution/version binding fields.");
                }

                // R4-03 / R5-03: Strictly require JSON boolean values for targetExistedAtPreflight and allowReuseUnmanaged
                if (!root.TryGetProperty("targetExistedAtPreflight", out var p7) ||
                    (p7.ValueKind != JsonValueKind.True && p7.ValueKind != JsonValueKind.False) ||
                    !root.TryGetProperty("allowReuseUnmanaged", out var p8) ||
                    (p8.ValueKind != JsonValueKind.True && p8.ValueKind != JsonValueKind.False))
                {
                    return McpToolResults.Error(
                        $"Checkpoint manifest '{manifestPath}' is missing or has non-boolean 'targetExistedAtPreflight'/'allowReuseUnmanaged' policy fields. Re-run 'rea_preflight' to regenerate manifest.json.");
                }

                var targetExistedAtPreflight = p7.GetBoolean();
                var allowReuseUnmanaged = p8.GetBoolean();
                if (targetExistedAtPreflight && !allowReuseUnmanaged)
                {
                    return McpToolResults.Error(
                        $"Checkpoint manifest '{manifestPath}' indicates unmanaged target solution '{boundDstName}' already existed at preflight without explicit allow_reuse_unmanaged=true. Re-run 'rea_preflight' with allow_reuse_unmanaged=true.");
                }

                if (!string.Equals(boundSrcOrg, srcOrgId.ToString("D"), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(boundDstOrg, dstOrgId.ToString("D"), StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        $"Checkpoint manifest '{manifestPath}' org binding does not match live source/target OrganizationId. Refusing mutation.");
                }

                if (!string.Equals(boundDstName, targetSolutionName, StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        $"Checkpoint manifest '{manifestPath}' is bound to targetSolutionName '{boundDstName}', not '{targetSolutionName}'.");
                }

                if (!string.IsNullOrWhiteSpace(sourceSolutionName) &&
                    !string.Equals(boundSrcSolName, sourceSolutionName, StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        $"Checkpoint manifest '{manifestPath}' is bound to sourceSolutionName '{boundSrcSolName}', not '{sourceSolutionName}'.");
                }
            }

            // R3-03 / R4-03: Verify live source Managed Solution (existence, non-system, ismanaged=true, and manifest ID/version parity)
            var effectiveSourceSol = boundSrcSolName!.Trim();

            if (SystemSolutions.Contains(effectiveSourceSol))
                return McpToolResults.Error($"System solution '{effectiveSourceSol}' cannot be used as a Solution REA source.");

            var srcSol = FindSolution(srcConn.OrgService, effectiveSourceSol);
            if (srcSol == null)
                return McpToolResults.Error($"Source Managed Solution '{effectiveSourceSol}' was not found on '{sourceEnv}'.");
            if (!srcSol.GetAttributeValue<bool>("ismanaged"))
                return McpToolResults.Error(
                    $"Source solution '{effectiveSourceSol}' on '{sourceEnv}' is UNMANAGED (ismanaged=false). Refusing Solution REA mutation.");

            var liveSrcVersion = srcSol.GetAttributeValue<string>("version") ?? "1.0.0.0";
            if (!string.IsNullOrWhiteSpace(boundSrcSolId) &&
                !string.Equals(boundSrcSolId, srcSol.Id.ToString("D"), StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error(
                    $"Checkpoint manifest '{manifestPath}' sourceSolutionId '{boundSrcSolId}' does not match live source solution ID '{srcSol.Id:D}'.");
            }
            if (!string.IsNullOrWhiteSpace(boundSrcVersion) &&
                !string.Equals(boundSrcVersion, liveSrcVersion, StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error(
                    $"Checkpoint manifest '{manifestPath}' sourceVersion '{boundSrcVersion}' drifted from live source solution version '{liveSrcVersion}'.");
            }

            // R3-03: Target Unmanaged Solution is mandatory and must exist with ismanaged=false
            if (string.IsNullOrWhiteSpace(targetSolutionName))
                return McpToolResults.Error("Target unmanaged solution name is required before any Solution REA mutation.");

            var dstSol = FindSolution(dstConn.OrgService, targetSolutionName);
            if (dstSol == null)
                return McpToolResults.Error(
                    $"Target unmanaged solution '{targetSolutionName}' was not found on '{targetEnv}'. Create it or run rea_preflight first.");
            if (dstSol.GetAttributeValue<bool>("ismanaged"))
                return McpToolResults.Error(
                    $"Target solution '{targetSolutionName}' on '{targetEnv}' is MANAGED (ismanaged=true). Refusing mutation.");

            return null;
        }

        private static bool TryResolveOrganizationId(IOrganizationService orgService, out Guid orgId, out string? error)
        {
            orgId = Guid.Empty;
            error = null;
            try
            {
                var resp = orgService.Execute(new WhoAmIRequest()) as WhoAmIResponse;
                if (resp == null || resp.OrganizationId == Guid.Empty)
                {
                    error = "WhoAmI returned an empty OrganizationId.";
                    return false;
                }
                orgId = resp.OrganizationId;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static List<Entity> RetrieveAllPages(IOrganizationService orgService, string entityLogicalName, CancellationToken cancellationToken)
        {
            var all = new List<Entity>();
            var query = new QueryExpression(entityLogicalName)
            {
                NoLock = true,
                ColumnSet = new ColumnSet(true),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 }
            };

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities is { Count: > 0 })
                    all.AddRange(page.Entities);
                if (page == null || !page.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            return all;
        }

        private static readonly HashSet<string> ValidProgressBatchStatuses = new(StringComparer.OrdinalIgnoreCase)
        {
            "pending", "running", "done", "partial", "checkpoint_failed", "recovery_required"
        };

        private static bool TryInspectProgressBatch(
            string? checkpointDir,
            string? batchKey,
            out string? existingStatus,
            out string? error)
        {
            existingStatus = null;
            error = null;
            if (string.IsNullOrWhiteSpace(checkpointDir))
                return true;

            try
            {
                var fullDir = Path.GetFullPath(checkpointDir);
                var progressPath = Path.Combine(fullDir, "progress.json");
                if (Directory.Exists(progressPath))
                {
                    error = $"Checkpoint progress path '{progressPath}' points to a directory, not a file.";
                    return false;
                }
                if (!File.Exists(progressPath))
                    return true;

                var rawJson = File.ReadAllText(progressPath);
                if (IdMapStore.HasDuplicateJsonProperties(rawJson, out var dupKey))
                {
                    error = $"Checkpoint progress file '{progressPath}' contains duplicate JSON property '{dupKey}'.";
                    return false;
                }

                var node = JsonNode.Parse(rawJson) as JsonObject;
                if (node == null)
                {
                    error = $"Checkpoint progress file '{progressPath}' is not a valid JSON object.";
                    return false;
                }

                if (node.TryGetPropertyValue("batches", out var batchesNode))
                {
                    if (batchesNode is not JsonObject batches)
                    {
                        error = $"Checkpoint progress file '{progressPath}' has invalid 'batches' (expected a JSON object).";
                        return false;
                    }

                    foreach (var kv in batches)
                    {
                        if (kv.Value is not JsonObject batchObj ||
                            !batchObj.TryGetPropertyValue("status", out var statusNode) ||
                            statusNode is not JsonValue statusVal ||
                            !statusVal.TryGetValue<string>(out var statusStr) ||
                            string.IsNullOrWhiteSpace(statusStr) ||
                            !ValidProgressBatchStatuses.Contains(statusStr))
                        {
                            error = $"Checkpoint progress file '{progressPath}' has invalid status for batch '{kv.Key}'.";
                            return false;
                        }

                        if (!string.IsNullOrWhiteSpace(batchKey) &&
                            string.Equals(kv.Key, batchKey, StringComparison.OrdinalIgnoreCase))
                        {
                            existingStatus = statusStr;
                        }
                    }
                }

                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = $"Checkpoint progress file is corrupted or unreadable: {ex.Message}";
                return false;
            }
        }

        private static bool TryRecordProgressBatch(string? checkpointDir, string batchKey, string status, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(checkpointDir))
                return true;

            try
            {
                var fullDir = Path.GetFullPath(checkpointDir);
                var progressPath = Path.Combine(fullDir, "progress.json");
                JsonObject node;
                if (File.Exists(progressPath))
                {
                    node = JsonNode.Parse(File.ReadAllText(progressPath)) as JsonObject
                        ?? throw new InvalidOperationException($"Checkpoint progress file '{progressPath}' is not a valid JSON object.");
                }
                else
                {
                    Directory.CreateDirectory(fullDir);
                    node = new JsonObject();
                }

                if (node["batches"] is not JsonObject batches)
                {
                    batches = new JsonObject();
                    node["batches"] = batches;
                }
                batches[batchKey] = new JsonObject
                {
                    ["status"] = status,
                    ["updatedAtUtc"] = DateTimeOffset.UtcNow.ToString("O")
                };

                WriteFileAtomic(progressPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void WriteFileAtomic(string filePath, string content)
        {
            var fullPath = Path.GetFullPath(filePath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            var tmpPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmpPath, content, new UTF8Encoding(false));
                File.Move(tmpPath, fullPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }

        private static bool TryReadStringDictionary(
            McpPayload payload,
            string key,
            out IReadOnlyDictionary<string, string>? map,
            out string? error)
        {
            map = null;
            error = null;
            if (!payload.TryGetNode(key, out var node) || node == null)
                return true;

            if (node is not JsonObject obj)
            {
                error = $"payload.{key} must be a JSON object mapping source strings to target strings.";
                return false;
            }

            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in obj)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) ||
                    kv.Value is not JsonValue val ||
                    !val.TryGetValue<string>(out var strVal) ||
                    string.IsNullOrWhiteSpace(strVal))
                {
                    error = $"payload.{key}['{kv.Key}'] must be a non-empty string value.";
                    return false;
                }
                dict[kv.Key] = strVal;
            }
            map = dict.Count > 0 ? dict : null;
            return true;
        }

        private static PluginExtractResult RedactUnsecureConfig(PluginExtractResult extracted)
        {
            var sanitizedTypes = extracted.Types.Select(t => t with
            {
                Steps = t.Steps.Select(s => string.IsNullOrWhiteSpace(s.UnsecureConfiguration)
                    ? s
                    : s with
                    {
                        UnsecureConfiguration = null,
                        ManualReviewNotes = (s.ManualReviewNotes ?? [])
                            .Append("UnsecureConfiguration was omitted by default (pass payload.include_unsecure_config=true to include after reviewing for embedded secrets).")
                            .ToArray()
                    }).ToList()
            }).ToList();

            return extracted with { Types = sanitizedTypes };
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

        /// <summary>
        /// R4-07: Dedicated strict REA table array validator. Distinguishes omitted vs explicit null vs empty [],
        /// rejects non-string elements (numbers/booleans/objects/null), whitespace, and invalid Dataverse logical names.
        /// Does not alter McpPayload.GetStringArray for unrelated tools.
        /// </summary>
        private static bool TryReadStrictTableArray(
            McpPayload payload,
            string key,
            out bool wasPresent,
            out string[] tables,
            out string? error)
        {
            wasPresent = false;
            tables = [];
            error = null;

            if (!payload.TryGetNode(key, out var node))
                return true;

            wasPresent = true;
            if (node == null)
            {
                error = $"payload.{key} cannot be null. Supply a non-empty JSON array of valid Dataverse table logical names, or omit payload.{key}.";
                return false;
            }
            if (node is not JsonArray arr)
            {
                error = $"payload.{key} must be a non-empty JSON array of table logical names.";
                return false;
            }
            if (arr.Count == 0)
            {
                error = $"payload.{key} cannot be empty ([]). Supply one or more valid Dataverse table logical names, or omit payload.{key}.";
                return false;
            }

            var list = new List<string>(arr.Count);
            foreach (var item in arr)
            {
                if (item is not JsonValue jv || !jv.TryGetValue<string>(out var raw))
                {
                    error = $"Invalid element '{item?.ToJsonString() ?? "null"}' in payload.{key}: every table name must be a string.";
                    return false;
                }
                var trimmed = raw?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(trimmed) || !IsValidDataverseLogicalName(trimmed))
                {
                    error = $"Invalid Dataverse logical table name '{raw ?? ""}' in payload.{key}.";
                    return false;
                }
                list.Add(trimmed.ToLowerInvariant());
            }

            tables = list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return true;
        }

        private static bool IsValidDataverseLogicalName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 128)
                return false;
            if (!char.IsLetter(name[0]) && name[0] != '_')
                return false;
            for (var i = 1; i < name.Length; i++)
            {
                var c = name[i];
                if (!char.IsLetterOrDigit(c) && c != '_')
                    return false;
            }
            return true;
        }
    }
}
