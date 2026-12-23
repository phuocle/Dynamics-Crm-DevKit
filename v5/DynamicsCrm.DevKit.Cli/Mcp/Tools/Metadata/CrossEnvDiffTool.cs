#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata
{
    internal static class CrossEnvDiffTool
    {
        private const int EnvVarSecretType = 100000005;

        internal static async Task<CallToolResult> InspectAsync(
            IMcpConnectionResolver connections,
            string? sourceEnv,
            string? name,
            McpPayload options,
            CancellationToken cancellationToken)
        {
            try
            {
                var compareEnv = options.GetString("compare_env").Trim();
                var scope = options.GetString("scope", "solution").Trim().ToLowerInvariant();
                var target = !string.IsNullOrWhiteSpace(options.GetString("target"))
                    ? options.GetString("target").Trim()
                    : (name ?? "").Trim();
                var includeActiveLayers = options.GetBool("include_active_layers", false);

                if (scope is not ("solution" or "table" or "env_vars" or "roles"))
                    return McpToolResults.Error(
                        $"Invalid options.scope '{scope}' for env_diff.",
                        "Valid scopes: 'solution', 'table', 'env_vars', 'roles'.");

                var groups = connections.ListGroups();
                if (string.IsNullOrWhiteSpace(compareEnv))
                {
                    var available = string.Join(", ", groups.Select(g => string.IsNullOrEmpty(g.Alias) ? g.Env : $"{g.Env} ({g.Alias})"));
                    return McpToolResults.Error(
                        "options.compare_env is required for inspect_metadata(resource='env_diff').",
                        groups.Count >= 2
                            ? $"Configured environments: {available}."
                            : "Configure multiple environments in .env (e.g. DEVKIT_1_*, DEVKIT_2_*) to use cross-environment diff.");
                }

                if (scope is "solution" or "table" && string.IsNullOrWhiteSpace(target))
                    return McpToolResults.Error(
                        $"A target {scope} name is required (pass name or options.target).",
                        scope == "solution"
                            ? "Example: resource='env_diff', name='MySolution', options={compare_env:'UAT', scope:'solution'}."
                            : "Example: resource='env_diff', name='account', options={compare_env:'UAT', scope:'table'}.");

                var reporter = McpProgressContext.Current;
                await reporter.ReportAsync(5, 100, $"Connecting to source and compare environment '{compareEnv}'...", force: true, cancellationToken).ConfigureAwait(false);
                using var lease = connections.BeginInvocation();
                var sourceConn = await connections.ResolveAsync(sourceEnv, cancellationToken).ConfigureAwait(false);
                var targetConn = await connections.ResolveAsync(compareEnv, cancellationToken).ConfigureAwait(false);

                if (string.Equals(sourceConn.EnvId, targetConn.EnvId, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error(
                        $"Source environment '{sourceConn.EnvFolderName}' and compare_env '{targetConn.EnvFolderName}' resolve to the same connection ({sourceConn.EnvId}).",
                        "Pass a different environment ID or alias in options.compare_env.");

                await reporter.ReportAsync(15, 100, $"Connected to '{sourceConn.EnvFolderName}' and '{targetConn.EnvFolderName}'. Running {scope} diff...", force: true, cancellationToken).ConfigureAwait(false);
                return scope switch
                {
                    "solution" => DiffSolution(sourceConn, targetConn, target, includeActiveLayers, cancellationToken),
                    "table" => DiffTable(sourceConn, targetConn, target),
                    "env_vars" => DiffEnvVars(sourceConn, targetConn, target),
                    "roles" => DiffRoles(sourceConn, targetConn, target),
                    _ => McpToolResults.Error($"Unsupported scope '{scope}'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (McpConnectionSelectionException ex)
            {
                return McpToolResults.Error(ex.Message, ex.Hint, ex.Details);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult DiffSolution(
            ConnectionBundle src,
            ConnectionBundle dst,
            string solutionName,
            bool includeActiveLayers,
            CancellationToken cancellationToken)
        {
            var srcSol = FindSolution(src.OrgService, solutionName);
            var dstSol = FindSolution(dst.OrgService, solutionName);

            if (srcSol == null && dstSol == null)
                return McpToolResults.Error($"Solution '{solutionName}' was not found in either '{src.EnvFolderName}' or '{dst.EnvFolderName}'.");

            var reporter = McpProgressContext.Current;
            reporter.Report(20, 100, $"Reading solution '{solutionName}' components from '{src.EnvFolderName}' and '{dst.EnvFolderName}'...", force: true);
            var srcComps = srcSol != null ? ReadSolutionComponents(src.OrgService, srcSol.Id) : new Dictionary<(int Type, Guid ObjectId), Entity>();
            var dstComps = dstSol != null ? ReadSolutionComponents(dst.OrgService, dstSol.Id) : new Dictionary<(int Type, Guid ObjectId), Entity>();

            var onlyInSource = srcComps.Keys.Except(dstComps.Keys)
                .OrderBy(k => k.Type).ThenBy(k => k.ObjectId)
                .Select(FormatComponentKey).ToArray();
            var onlyInTarget = dstComps.Keys.Except(srcComps.Keys)
                .OrderBy(k => k.Type).ThenBy(k => k.ObjectId)
                .Select(FormatComponentKey).ToArray();

            var targetActiveLayers = new List<object>();
            var activeLayerWarnings = new List<string>();
            if (includeActiveLayers && dstSol != null && dstComps.Count > 0)
            {
                var keysToCheck = dstComps.Keys.Take(100).ToArray();
                var layerScope = reporter.CreateSubScope(35, 95, 100);
                layerScope.ReportStep(0, keysToCheck.Length, $"Checking active layers on {keysToCheck.Length} component(s) in '{dst.EnvFolderName}'...", force: true);
                var checkedCount = 0;
                foreach (var key in keysToCheck)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var layerName = SolutionLayerInspector.GetLayerComponentName(dst.OrgService, key.Type);
                        var layers = SolutionLayerInspector.ReadLayers(dst.OrgService, layerName, key.ObjectId, cancellationToken);
                        if (layers.Any(l => string.Equals(l.GetAttributeValue<string>("msdyn_solutionname"), "Active", StringComparison.OrdinalIgnoreCase)))
                        {
                            targetActiveLayers.Add(FormatComponentKey(key));
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        activeLayerWarnings.Add($"Layer check skipped for type {key.Type} ({key.ObjectId:D}): {ex.Message}");
                        if (activeLayerWarnings.Count >= 5) break;
                    }
                    checkedCount++;
                    layerScope.ReportStep(checkedCount, keysToCheck.Length, $"Checked active layers {checkedCount}/{keysToCheck.Length} in '{dst.EnvFolderName}'...");
                }
            }

            reporter.Report(100, 100, $"Completed solution diff for '{solutionName}'.", force: true);

            var srcVersion = srcSol?.GetAttributeValue<string>("version");
            var dstVersion = dstSol?.GetAttributeValue<string>("version");
            var versionMatches = string.Equals(srcVersion, dstVersion, StringComparison.OrdinalIgnoreCase);

            var inlineOnlyInSource = onlyInSource;
            var inlineOnlyInTarget = onlyInTarget;
            string? filePath = null;
            bool? truncated = null;
            if (onlyInSource.Length + onlyInTarget.Length > 200)
            {
                var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(null, src.EnvFolderName, "env_diff");
                var fullJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    scope = "solution",
                    target = solutionName,
                    sourceEnv = src.EnvFolderName,
                    compareEnv = dst.EnvFolderName,
                    versionMatches,
                    onlyInSourceCount = onlyInSource.Length,
                    onlyInTargetCount = onlyInTarget.Length,
                    onlyInSource,
                    onlyInTarget,
                    targetActiveLayersCount = targetActiveLayers.Count,
                    targetActiveLayers
                }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, Guid.NewGuid(), "solution_diff.json", fullJson);
                truncated = true;
                inlineOnlyInSource = onlyInSource.Take(50).ToArray();
                inlineOnlyInTarget = onlyInTarget.Take(50).ToArray();
            }

            var summary = $"Solution diff '{solutionName}' ({src.EnvFolderName} -> {dst.EnvFolderName}): " +
                          $"source={srcComps.Count} (v{srcVersion ?? "missing"}), target={dstComps.Count} (v{dstVersion ?? "missing"}), " +
                          $"onlyInSource={onlyInSource.Length}, onlyInTarget={onlyInTarget.Length}, targetActiveLayers={targetActiveLayers.Count}" +
                          (filePath != null ? $" (full diff written to '{filePath}', showing up to 50 per bucket)." : ".");

            return McpToolResults.Success(summary, new
            {
                scope = "solution",
                target = solutionName,
                sourceEnv = src.EnvFolderName,
                compareEnv = dst.EnvFolderName,
                source = srcSol == null ? null : new
                {
                    solutionId = srcSol.Id,
                    uniqueName = srcSol.GetAttributeValue<string>("uniquename"),
                    version = srcVersion,
                    isManaged = srcSol.GetAttributeValue<bool?>("ismanaged") ?? false,
                    componentCount = srcComps.Count
                },
                compare = dstSol == null ? null : new
                {
                    solutionId = dstSol.Id,
                    uniqueName = dstSol.GetAttributeValue<string>("uniquename"),
                    version = dstVersion,
                    isManaged = dstSol.GetAttributeValue<bool?>("ismanaged") ?? false,
                    componentCount = dstComps.Count
                },
                versionMatches,
                onlyInSourceCount = onlyInSource.Length,
                onlyInTargetCount = onlyInTarget.Length,
                onlyInSource = inlineOnlyInSource,
                onlyInTarget = inlineOnlyInTarget,
                targetActiveLayersCount = targetActiveLayers.Count,
                targetActiveLayers,
                filePath,
                truncated,
                warnings = activeLayerWarnings.Count > 0 ? activeLayerWarnings : null
            }, filePath != null ? McpFileOffloadHint.InspectFile(filePath) : null);
        }

        private static CallToolResult DiffTable(ConnectionBundle src, ConnectionBundle dst, string tableName)
        {
            var srcMeta = TryRetrieveEntity(src.OrgService, tableName);
            var dstMeta = TryRetrieveEntity(dst.OrgService, tableName);

            if (srcMeta == null && dstMeta == null)
                return McpToolResults.Error($"Table '{tableName}' was not found in either '{src.EnvFolderName}' or '{dst.EnvFolderName}'.");

            if (srcMeta == null || dstMeta == null)
            {
                var presentIn = srcMeta != null ? src.EnvFolderName : dst.EnvFolderName;
                var missingIn = srcMeta == null ? src.EnvFolderName : dst.EnvFolderName;
                return McpToolResults.Success(
                    $"Table '{tableName}' exists in '{presentIn}' but is missing in '{missingIn}'.",
                    new
                    {
                        scope = "table",
                        target = tableName,
                        sourceEnv = src.EnvFolderName,
                        compareEnv = dst.EnvFolderName,
                        existsInSource = srcMeta != null,
                        existsInCompare = dstMeta != null
                    });
            }

            var srcAttrs = (srcMeta.Attributes ?? Array.Empty<AttributeMetadata>())
                .ToDictionary(a => a.LogicalName, StringComparer.OrdinalIgnoreCase);
            var dstAttrs = (dstMeta.Attributes ?? Array.Empty<AttributeMetadata>())
                .ToDictionary(a => a.LogicalName, StringComparer.OrdinalIgnoreCase);

            var colsOnlyInSource = srcAttrs.Keys.Except(dstAttrs.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => new { logicalName = k, type = srcAttrs[k].AttributeTypeName?.Value ?? srcAttrs[k].AttributeType?.ToString() })
                .ToArray();
            var colsOnlyInTarget = dstAttrs.Keys.Except(srcAttrs.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => new { logicalName = k, type = dstAttrs[k].AttributeTypeName?.Value ?? dstAttrs[k].AttributeType?.ToString() })
                .ToArray();

            var colsChanged = new List<object>();
            foreach (var colName in srcAttrs.Keys.Intersect(dstAttrs.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                var a = srcAttrs[colName];
                var b = dstAttrs[colName];
                var diffs = new Dictionary<string, object>();

                var typeA = a.AttributeTypeName?.Value ?? a.AttributeType?.ToString() ?? "";
                var typeB = b.AttributeTypeName?.Value ?? b.AttributeType?.ToString() ?? "";
                if (!string.Equals(typeA, typeB, StringComparison.OrdinalIgnoreCase))
                    diffs["type"] = new { source = typeA, compare = typeB };

                var reqA = a.RequiredLevel?.Value.ToString() ?? "";
                var reqB = b.RequiredLevel?.Value.ToString() ?? "";
                if (!string.Equals(reqA, reqB, StringComparison.OrdinalIgnoreCase))
                    diffs["requiredLevel"] = new { source = reqA, compare = reqB };

                var audA = a.IsAuditEnabled?.Value ?? false;
                var audB = b.IsAuditEnabled?.Value ?? false;
                if (audA != audB)
                    diffs["isAuditEnabled"] = new { source = audA, compare = audB };

                if (a.SourceType != b.SourceType)
                    diffs["sourceType"] = new { source = a.SourceType, compare = b.SourceType };

                if (a is StringAttributeMetadata sa && b is StringAttributeMetadata sb && sa.MaxLength != sb.MaxLength)
                    diffs["maxLength"] = new { source = sa.MaxLength, compare = sb.MaxLength };

                if (a is EnumAttributeMetadata ea && b is EnumAttributeMetadata eb)
                {
                    var optA = (ea.OptionSet?.Options ?? new OptionMetadataCollection())
                        .Where(o => o.Value.HasValue)
                        .ToDictionary(o => o.Value!.Value, o => o.Label?.UserLocalizedLabel?.Label ?? "");
                    var optB = (eb.OptionSet?.Options ?? new OptionMetadataCollection())
                        .Where(o => o.Value.HasValue)
                        .ToDictionary(o => o.Value!.Value, o => o.Label?.UserLocalizedLabel?.Label ?? "");

                    var optOnlySrc = optA.Keys.Except(optB.Keys).OrderBy(v => v).Select(v => new { value = v, label = optA[v] }).ToArray();
                    var optOnlyDst = optB.Keys.Except(optA.Keys).OrderBy(v => v).Select(v => new { value = v, label = optB[v] }).ToArray();
                    var optRenamed = optA.Keys.Intersect(optB.Keys)
                        .Where(v => !string.Equals(optA[v], optB[v], StringComparison.Ordinal))
                        .OrderBy(v => v)
                        .Select(v => new { value = v, sourceLabel = optA[v], compareLabel = optB[v] }).ToArray();

                    if (optOnlySrc.Length > 0 || optOnlyDst.Length > 0 || optRenamed.Length > 0)
                        diffs["options"] = new { onlyInSource = optOnlySrc, onlyInCompare = optOnlyDst, labelChanged = optRenamed };
                }

                if (diffs.Count > 0)
                    colsChanged.Add(new { logicalName = colName, differences = diffs });
            }

            var srcRels = ReadRelationshipNames(srcMeta);
            var dstRels = ReadRelationshipNames(dstMeta);
            var relsOnlyInSource = srcRels.Except(dstRels, StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToArray();
            var relsOnlyInTarget = dstRels.Except(srcRels, StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToArray();

            var srcKeys = (srcMeta.Keys ?? Array.Empty<EntityKeyMetadata>()).ToDictionary(k => k.LogicalName, StringComparer.OrdinalIgnoreCase);
            var dstKeys = (dstMeta.Keys ?? Array.Empty<EntityKeyMetadata>()).ToDictionary(k => k.LogicalName, StringComparer.OrdinalIgnoreCase);
            var keysOnlyInSource = srcKeys.Keys.Except(dstKeys.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();
            var keysOnlyInTarget = dstKeys.Keys.Except(srcKeys.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();

            var summary = $"Table diff '{srcMeta.LogicalName}' ({src.EnvFolderName} -> {dst.EnvFolderName}): " +
                          $"columns (+{colsOnlyInSource.Length} source / +{colsOnlyInTarget.Length} compare / {colsChanged.Count} changed), " +
                          $"relationships (+{relsOnlyInSource.Length} / +{relsOnlyInTarget.Length}), " +
                          $"keys (+{keysOnlyInSource.Length} / +{keysOnlyInTarget.Length}).";

            return McpToolResults.Success(summary, new
            {
                scope = "table",
                target = srcMeta.LogicalName,
                sourceEnv = src.EnvFolderName,
                compareEnv = dst.EnvFolderName,
                columns = new
                {
                    onlyInSource = colsOnlyInSource,
                    onlyInCompare = colsOnlyInTarget,
                    changed = colsChanged
                },
                relationships = new
                {
                    onlyInSource = relsOnlyInSource,
                    onlyInCompare = relsOnlyInTarget
                },
                alternateKeys = new
                {
                    onlyInSource = keysOnlyInSource,
                    onlyInCompare = keysOnlyInTarget
                }
            });
        }

        private static CallToolResult DiffEnvVars(ConnectionBundle src, ConnectionBundle dst, string prefixOrFilter)
        {
            var srcVars = ReadEnvVars(src.OrgService, prefixOrFilter);
            var dstVars = ReadEnvVars(dst.OrgService, prefixOrFilter);

            var onlyInSource = srcVars.Keys.Except(dstVars.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => srcVars[k]).ToArray();
            var onlyInTarget = dstVars.Keys.Except(srcVars.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => dstVars[k]).ToArray();

            var missingCurrentInCompare = new List<object>();
            var differentValues = new List<object>();
            var differentConfig = new List<object>();

            foreach (var key in srcVars.Keys.Intersect(dstVars.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                var a = srcVars[key];
                var b = dstVars[key];
                if (string.IsNullOrEmpty(b.CurrentValue) && string.IsNullOrEmpty(b.DefaultValue))
                    missingCurrentInCompare.Add(new { schemaName = key, displayName = b.DisplayName, type = b.Type, isRequired = b.IsRequired });
                if (!string.Equals(a.CurrentValue ?? "", b.CurrentValue ?? "", StringComparison.Ordinal) ||
                    !string.Equals(a.DefaultValue ?? "", b.DefaultValue ?? "", StringComparison.Ordinal))
                {
                    differentValues.Add(new
                    {
                        schemaName = key,
                        displayName = a.DisplayName,
                        type = a.Type,
                        sourceDefault = a.DefaultValue,
                        compareDefault = b.DefaultValue,
                        sourceCurrent = a.CurrentValue,
                        compareCurrent = b.CurrentValue
                    });
                }

                if ((a.IsRequired ?? false) != (b.IsRequired ?? false) ||
                    !string.Equals(a.Hint ?? "", b.Hint ?? "", StringComparison.Ordinal) ||
                    !string.Equals(a.LearnMoreUrl ?? "", b.LearnMoreUrl ?? "", StringComparison.Ordinal) ||
                    !string.Equals(a.InputControlConfig ?? "", b.InputControlConfig ?? "", StringComparison.Ordinal))
                {
                    differentConfig.Add(new
                    {
                        schemaName = key,
                        displayName = a.DisplayName,
                        type = a.Type,
                        sourceIsRequired = a.IsRequired,
                        compareIsRequired = b.IsRequired,
                        sourceHint = a.Hint,
                        compareHint = b.Hint,
                        sourceLearnMoreUrl = a.LearnMoreUrl,
                        compareLearnMoreUrl = b.LearnMoreUrl,
                        sourceInputControlConfig = a.InputControlConfig,
                        compareInputControlConfig = b.InputControlConfig
                    });
                }
            }

            var summary = $"Environment variables diff ({src.EnvFolderName} -> {dst.EnvFolderName}): " +
                          $"onlyInSource={onlyInSource.Length}, onlyInCompare={onlyInTarget.Length}, " +
                          $"differentValues={differentValues.Count}, differentConfig={differentConfig.Count}, missingValueInCompare={missingCurrentInCompare.Count}.";

            return McpToolResults.Success(summary, new
            {
                scope = "env_vars",
                filter = string.IsNullOrEmpty(prefixOrFilter) ? null : prefixOrFilter,
                sourceEnv = src.EnvFolderName,
                compareEnv = dst.EnvFolderName,
                onlyInSource,
                onlyInCompare = onlyInTarget,
                missingValueInCompare = missingCurrentInCompare,
                differentValues,
                differentConfig
            });
        }

        private static CallToolResult DiffRoles(ConnectionBundle src, ConnectionBundle dst, string roleName)
        {
            if (string.IsNullOrWhiteSpace(roleName))
            {
                var srcRoles = ReadRootRoleNames(src.OrgService);
                var dstRoles = ReadRootRoleNames(dst.OrgService);
                var onlyInSource = srcRoles.Except(dstRoles, StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToArray();
                var onlyInTarget = dstRoles.Except(srcRoles, StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToArray();

                var summary = $"Security roles catalog diff ({src.EnvFolderName} -> {dst.EnvFolderName}): " +
                              $"source={srcRoles.Count}, compare={dstRoles.Count}, onlyInSource={onlyInSource.Length}, onlyInCompare={onlyInTarget.Length}.";
                return McpToolResults.Success(summary, new
                {
                    scope = "roles",
                    sourceEnv = src.EnvFolderName,
                    compareEnv = dst.EnvFolderName,
                    onlyInSource,
                    onlyInCompare = onlyInTarget
                });
            }

            var srcRole = FindRootRole(src.OrgService, roleName);
            var dstRole = FindRootRole(dst.OrgService, roleName);
            if (srcRole == null || dstRole == null)
                return McpToolResults.Error(
                    $"Root security role '{roleName}' was not found in {(srcRole == null ? src.EnvFolderName : dst.EnvFolderName)}.",
                    "Omit target to list role catalog differences across both environments.");

            var srcPrivs = ReadRolePrivilegeMap(src.OrgService, srcRole.Id);
            var dstPrivs = ReadRolePrivilegeMap(dst.OrgService, dstRole.Id);

            var onlyInSrc = srcPrivs.Keys.Except(dstPrivs.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => new { privilege = k, sourceDepth = srcPrivs[k] }).ToArray();
            var onlyInDst = dstPrivs.Keys.Except(srcPrivs.Keys, StringComparer.OrdinalIgnoreCase)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => new { privilege = k, compareDepth = dstPrivs[k] }).ToArray();
            var depthChanged = srcPrivs.Keys.Intersect(dstPrivs.Keys, StringComparer.OrdinalIgnoreCase)
                .Where(k => !string.Equals(srcPrivs[k], dstPrivs[k], StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(k => new { privilege = k, sourceDepth = srcPrivs[k], compareDepth = dstPrivs[k] }).ToArray();

            var roleSummary = $"Role privilege diff '{roleName}' ({src.EnvFolderName} -> {dst.EnvFolderName}): " +
                              $"onlyInSource={onlyInSrc.Length}, onlyInCompare={onlyInDst.Length}, depthChanged={depthChanged.Length}.";

            return McpToolResults.Success(roleSummary, new
            {
                scope = "roles",
                target = roleName,
                sourceEnv = src.EnvFolderName,
                compareEnv = dst.EnvFolderName,
                onlyInSource = onlyInSrc,
                onlyInCompare = onlyInDst,
                depthChanged
            });
        }

        private static Entity? FindSolution(IOrganizationService orgService, string name)
        {
            var query = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "version", "ismanaged"),
                TopCount = 5
            };
            var orFilter = new FilterExpression(LogicalOperator.Or);
            orFilter.AddCondition("uniquename", ConditionOperator.Equal, name);
            orFilter.AddCondition("friendlyname", ConditionOperator.Equal, name);
            query.Criteria.AddFilter(orFilter);
            var entities = orgService.RetrieveMultiple(query)?.Entities;
            return entities?.FirstOrDefault(e => string.Equals(e.GetAttributeValue<string>("uniquename"), name, StringComparison.OrdinalIgnoreCase))
                   ?? entities?.FirstOrDefault();
        }

        private static Dictionary<(int Type, Guid ObjectId), Entity> ReadSolutionComponents(IOrganizationService orgService, Guid solutionId)
        {
            var result = new Dictionary<(int, Guid), Entity>();
            var query = new QueryExpression("solutioncomponent")
            {
                ColumnSet = new ColumnSet("componenttype", "objectid", "rootcomponentbehavior"),
                PageInfo = new PagingInfo { Count = 500, PageNumber = 1 }
            };
            query.Criteria.AddCondition("solutionid", ConditionOperator.Equal, solutionId);
            EntityCollection page;
            do
            {
                page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                {
                    foreach (var row in page.Entities)
                    {
                        var type = row.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0;
                        var objId = row.GetAttributeValue<Guid?>("objectid") ?? Guid.Empty;
                        if (type > 0 && objId != Guid.Empty)
                            result[(type, objId)] = row;
                    }
                }
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page?.PagingCookie;
            } while (page?.MoreRecords == true);
            return result;
        }

        private static object FormatComponentKey((int Type, Guid ObjectId) key) => new
        {
            componentType = key.Type,
            componentTypeName = SolutionComponentDefinitions.FixedTypeNames.GetValueOrDefault(key.Type),
            objectId = key.ObjectId
        };

        private static EntityMetadata? TryRetrieveEntity(IOrganizationService orgService, string tableName)
        {
            var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, tableName, "inspect_metadata(env_diff)");
            var logicalName = resolved.IsSuccess ? resolved.Value.LogicalName : tableName.ToLowerInvariant();
            try
            {
                var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = logicalName,
                    EntityFilters = EntityFilters.All,
                    RetrieveAsIfPublished = true
                });
                return resp.EntityMetadata;
            }
            catch
            {
                return null;
            }
        }

        private static HashSet<string> ReadRelationshipNames(EntityMetadata meta)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (meta.OneToManyRelationships != null) foreach (var r in meta.OneToManyRelationships) if (!string.IsNullOrEmpty(r.SchemaName)) set.Add(r.SchemaName);
            if (meta.ManyToOneRelationships != null) foreach (var r in meta.ManyToOneRelationships) if (!string.IsNullOrEmpty(r.SchemaName)) set.Add(r.SchemaName);
            if (meta.ManyToManyRelationships != null) foreach (var r in meta.ManyToManyRelationships) if (!string.IsNullOrEmpty(r.SchemaName)) set.Add(r.SchemaName);
            return set;
        }

        private sealed record EnvVarSnapshot(
            string SchemaName,
            string? DisplayName,
            string Type,
            string? DefaultValue,
            string? CurrentValue,
            bool? IsRequired = null,
            string? Hint = null,
            string? LearnMoreUrl = null,
            string? InputControlConfig = null);

        private static Dictionary<string, EnvVarSnapshot> ReadEnvVars(IOrganizationService orgService, string filter)
        {
            var defQuery = new QueryExpression("environmentvariabledefinition")
            {
                ColumnSet = new ColumnSet("environmentvariabledefinitionid", "schemaname", "displayname", "type", "defaultvalue", "secretstore", "isrequired", "hint", "learnmoreurl", "inputcontrolconfig"),
                TopCount = 500
            };
            var defs = (IEnumerable<Entity>?)orgService.RetrieveMultiple(defQuery)?.Entities ?? Array.Empty<Entity>();

            var valQuery = new QueryExpression("environmentvariablevalue")
            {
                ColumnSet = new ColumnSet("environmentvariabledefinitionid", "value"),
                TopCount = 500
            };
            var vals = (IEnumerable<Entity>?)orgService.RetrieveMultiple(valQuery)?.Entities ?? Array.Empty<Entity>();
            var valByDefId = new Dictionary<Guid, string?>();
            foreach (var v in vals)
            {
                var defRef = v.GetAttributeValue<EntityReference>("environmentvariabledefinitionid");
                if (defRef != null)
                    valByDefId[defRef.Id] = v.GetAttributeValue<string>("value");
            }

            var result = new Dictionary<string, EnvVarSnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in defs)
            {
                var schema = d.GetAttributeValue<string>("schemaname") ?? "";
                if (string.IsNullOrEmpty(schema)) continue;
                if (!string.IsNullOrEmpty(filter) &&
                    !schema.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                    !(d.GetAttributeValue<string>("displayname") ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;

                var typeCode = d.GetAttributeValue<OptionSetValue>("type")?.Value ?? 0;
                var isSecret = typeCode == EnvVarSecretType || d.GetAttributeValue<OptionSetValue>("secretstore") != null;
                var defVal = d.GetAttributeValue<string>("defaultvalue");
                valByDefId.TryGetValue(d.Id, out var curVal);

                result[schema] = new EnvVarSnapshot(
                    schema,
                    d.GetAttributeValue<string>("displayname"),
                    typeCode.ToString(),
                    isSecret && !string.IsNullOrEmpty(defVal) ? "***" : defVal,
                    isSecret && !string.IsNullOrEmpty(curVal) ? "***" : curVal,
                    d.Contains("isrequired") ? d.GetAttributeValue<bool?>("isrequired") : null,
                    d.GetAttributeValue<string>("hint"),
                    d.GetAttributeValue<string>("learnmoreurl"),
                    d.GetAttributeValue<string>("inputcontrolconfig"));
            }
            return result;
        }

        private static HashSet<string> ReadRootRoleNames(IOrganizationService orgService)
        {
            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet("name"),
                TopCount = 500
            };
            query.Criteria.AddCondition("parentroleid", ConditionOperator.Null);
            var entities = (IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? Array.Empty<Entity>();
            return entities
                .Select(e => e.GetAttributeValue<string>("name"))
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private static Entity? FindRootRole(IOrganizationService orgService, string roleName)
        {
            var query = new QueryExpression("role")
            {
                ColumnSet = new ColumnSet("roleid", "name"),
                TopCount = 5
            };
            query.Criteria.AddCondition("parentroleid", ConditionOperator.Null);
            query.Criteria.AddCondition("name", ConditionOperator.Equal, roleName);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        internal static Dictionary<string, string> ReadRolePrivilegeMap(IOrganizationService orgService, Guid roleId)
        {
            var query = new QueryExpression("roleprivileges")
            {
                ColumnSet = new ColumnSet("privilegedepthmask", "privilegeid"),
                PageInfo = new PagingInfo { Count = 500, PageNumber = 1 }
            };
            query.Criteria.AddCondition("roleid", ConditionOperator.Equal, roleId);
            var privLink = query.AddLink("privilege", "privilegeid", "privilegeid");
            privLink.EntityAlias = "p";
            privLink.Columns = new ColumnSet("name");

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            EntityCollection page;
            do
            {
                page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                {
                    foreach (var row in page.Entities)
                    {
                        var privName = row.GetAttributeValue<AliasedValue>("p.name")?.Value?.ToString();
                        if (string.IsNullOrEmpty(privName)) continue;
                        var mask = row.GetAttributeValue<int?>("privilegedepthmask") ?? 0;
                        map[privName] = DepthMaskToLabel(mask);
                    }
                }
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page?.PagingCookie;
            } while (page?.MoreRecords == true);
            return map;
        }

        internal static string DepthMaskToLabel(int mask) => mask switch
        {
            1 => "User",
            2 => "BusinessUnit",
            4 => "Parent:ChildBU",
            8 => "Organization",
            _ => $"Unknown({mask})"
        };
    }
}
