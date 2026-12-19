#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete
{
    /// <summary>
    /// Shared internal safety primitives for all Dataverse MCP delete operations:
    /// dependency fast-fail checks, fail-closed backups, 404 detection, and MCP progress helpers.
    /// </summary>
    internal static class McpDeletePipeline
    {
        private static readonly JsonSerializerOptions BackupJsonOptions = new()
        {
            WriteIndented = true
        };

        internal sealed record DependencyCheckResult(
            int ComponentType,
            Guid ObjectId,
            IReadOnlyList<Entity> Dependencies,
            bool HasMore,
            object Structured)
        {
            public bool HasBlockers => Dependencies.Count > 0 || HasMore;
        }

        internal static DependencyCheckResult CheckDependenciesForDelete(
            IOrganizationService orgService,
            int componentType,
            Guid objectId,
            Func<Entity, bool>? includeFilter = null)
        {
            var collection = DependencyInspector.RetrieveForDelete(orgService, componentType, objectId);
            var filtered = includeFilter == null
                ? collection.Entities.ToList()
                : collection.Entities.Where(includeFilter).ToList();
            var described = filtered.Select(DependencyInspector.Describe).ToArray();
            var structured = new
            {
                componentType,
                objectId,
                count = filtered.Count,
                hasMore = collection.MoreRecords,
                dependencies = described
            };
            return new DependencyCheckResult(componentType, objectId, filtered, collection.MoreRecords, structured);
        }

        internal static int? TryResolveDynamicComponentType(IOrganizationService orgService, string entityLogicalName)
        {
            try
            {
                var resolved = SolutionComponentDefinitions.ResolveType(orgService, entityLogicalName);
                return resolved.TypeId > 0 ? resolved.TypeId : null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        internal static string FormatDependencySummary(
            IReadOnlyList<Entity> dependencies,
            bool hasMore,
            params string[] extraBlockers)
        {
            var parts = new List<string>();
            if (dependencies.Count > 0)
            {
                var groups = dependencies
                    .GroupBy(ResolveDependentTypeName)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(g => $"{g.Key}: {g.Count()}");
                parts.Add($"{dependencies.Count} SDK dependency(ies): {string.Join(", ", groups)}");
            }
            if (hasMore)
                parts.Add("additional dependencies truncated (hasMore=true)");
            foreach (var extra in extraBlockers)
            {
                if (!string.IsNullOrWhiteSpace(extra))
                    parts.Add(extra);
            }
            return string.Join("; ", parts);
        }

        internal static CallToolResult BuildDependencyBlockedError(
            string targetLabel,
            DependencyCheckResult check,
            object? details = null,
            string? extraGuidance = null)
        {
            var summary = FormatDependencySummary(check.Dependencies, check.HasMore);
            var inspectHint =
                $"Use inspect_metadata(resource='dependencies', options={{\"component_type\":{check.ComponentType},\"object_id\":\"{check.ObjectId:D}\",\"mode\":\"for_delete\"}}) to review blockers.";
            var hint = string.IsNullOrWhiteSpace(extraGuidance)
                ? $"Remove all dependencies first, publish affected components with manage_admin(resource='publish'), then retry. {inspectHint}"
                : $"{extraGuidance} {inspectHint}";
            return McpToolResults.Error(
                $"{targetLabel} cannot be deleted because deletion dependencies exist ({summary}).",
                hint,
                details ?? check.Structured);
        }

        /// <summary>
        /// Fail-closed Envelope v2 JSON backup writer under <c>.devkit/{env}/{resourceFolder}/</c>.
        /// Throws on I/O error so callers abort deletion instead of proceeding without a backup.
        /// </summary>
        internal static string SaveJsonBackup(
            string? workspaceFolder,
            string? envFolder,
            string resourceFolder,
            Guid objectId,
            string suffixWithExt,
            object snapshot,
            params string[] subSegments)
        {
            return SaveJsonBackup(
                workspaceFolder,
                envFolder,
                environmentHost: TryExtractHostFromSnapshot(snapshot),
                tool: ResolveToolForResource(resourceFolder),
                resourceFolder: resourceFolder,
                action: InferActionFromSuffix(suffixWithExt),
                objectId: objectId,
                objectName: TryExtractNameFromSnapshot(snapshot),
                undoSupported: IsUndoSupportedResource(resourceFolder),
                suffixWithExt: suffixWithExt,
                snapshot: snapshot,
                subSegments: subSegments);
        }

        internal static string SaveJsonBackup(
            string? workspaceFolder,
            string? envFolder,
            string? environmentHost,
            string tool,
            string resourceFolder,
            string action,
            Guid objectId,
            string? objectName,
            bool undoSupported,
            string suffixWithExt,
            object snapshot,
            params string[] subSegments)
        {
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder,
                envFolder,
                environmentHost ?? TryExtractHostFromSnapshot(snapshot),
                tool,
                resourceFolder,
                action,
                objectId,
                objectName ?? TryExtractNameFromSnapshot(snapshot),
                undoSupported,
                suffixWithExt,
                snapshot,
                subSegments);
        }

        /// <summary>
        /// Fail-closed paired binary + Envelope v2 metadata JSON backup under <c>.devkit/{env}/{resourceFolder}/</c>.
        /// </summary>
        internal static (string ContentPath, string MetaPath) SaveBinaryBackup(
            string? workspaceFolder,
            string? envFolder,
            string resourceFolder,
            Guid objectId,
            string action,
            string contentExtension,
            byte[] contentBytes,
            object metadata,
            params string[] subSegments)
        {
            return SaveBinaryBackup(
                workspaceFolder,
                envFolder,
                environmentHost: TryExtractHostFromSnapshot(metadata),
                tool: ResolveToolForResource(resourceFolder),
                resourceFolder: resourceFolder,
                action: action,
                objectId: objectId,
                objectName: TryExtractNameFromSnapshot(metadata),
                undoSupported: IsUndoSupportedResource(resourceFolder),
                contentExtension: contentExtension,
                contentBytes: contentBytes,
                metadata: metadata,
                subSegments: subSegments);
        }

        internal static (string ContentPath, string MetaPath) SaveBinaryBackup(
            string? workspaceFolder,
            string? envFolder,
            string? environmentHost,
            string tool,
            string resourceFolder,
            string action,
            Guid objectId,
            string? objectName,
            bool undoSupported,
            string contentExtension,
            byte[] contentBytes,
            object metadata,
            params string[] subSegments)
        {
            return McpUndoPipeline.SaveEnvelopeBinaryBackup(
                workspaceFolder,
                envFolder,
                environmentHost ?? TryExtractHostFromSnapshot(metadata),
                tool,
                resourceFolder,
                action,
                objectId,
                objectName ?? TryExtractNameFromSnapshot(metadata),
                undoSupported,
                contentExtension,
                contentBytes,
                metadata,
                subSegments);
        }

        private static string ResolveToolForResource(string resourceFolder) =>
            resourceFolder?.Trim().ToLowerInvariant() switch
            {
                "table" or "column" or "relationship" or "key" or "choice" => "manage_schema",
                "form" or "dashboard" or "view" or "chart" or "app" or "theme" or "sitemap" or "offline_profile" => "manage_ui",
                "role" or "field_security" or "env_var" or "solution" or "active_layer" or "connection_ref" or "publisher" => "manage_admin",
                "webresource" or "report" => "manage_assets",
                "ribbon" or "command" => "manage_commanding",
                "custom_api" or "flow" or "workflow" or "business_rule" or "bpf" => "manage_logic",
                _ => "manage_admin"
            };

        private static bool IsUndoSupportedResource(string resourceFolder) =>
            resourceFolder?.Trim().ToLowerInvariant() switch
            {
                "table" or "relationship" or "bpf" or "active_layer" => false,
                _ => true
            };

        private static string InferActionFromSuffix(string suffixWithExt)
        {
            if (string.IsNullOrWhiteSpace(suffixWithExt))
                return "delete";
            var dot = suffixWithExt.IndexOf('.');
            var token = dot > 0 ? suffixWithExt.Substring(0, dot) : suffixWithExt;
            return token.Replace('-', '_').Trim().ToLowerInvariant();
        }

        private static string? TryExtractHostFromSnapshot(object snapshot)
        {
            if (snapshot == null) return null;
            var prop = snapshot.GetType().GetProperty("environmentHost")
                ?? snapshot.GetType().GetProperty("EnvironmentHost");
            return prop?.GetValue(snapshot) as string;
        }

        private static string? TryExtractNameFromSnapshot(object snapshot)
        {
            if (snapshot == null) return null;
            var type = snapshot.GetType();
            foreach (var name in new[] { "name", "Name", "uniqueName", "UniqueName", "logicalName", "LogicalName", "schemaName", "SchemaName", "displayName", "DisplayName", "optionSetName", "profileName", "componentName" })
            {
                var val = type.GetProperty(name)?.GetValue(snapshot) as string;
                if (!string.IsNullOrWhiteSpace(val))
                    return val;
            }
            return null;
        }

        internal const int OptimisticConcurrencyNotEnabledErrorCode = unchecked((int)0x8006088D);

        internal static bool IsOptimisticConcurrencyNotEnabledException(Exception ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                if (current is FaultException<OrganizationServiceFault> faultEx)
                {
                    for (var fault = faultEx.Detail; fault != null; fault = fault.InnerFault)
                    {
                        if (fault.ErrorCode == OptimisticConcurrencyNotEnabledErrorCode ||
                            MatchesOptimisticConcurrencyNotEnabledMessage(fault.Message))
                        {
                            return true;
                        }
                    }
                }
                if (MatchesOptimisticConcurrencyNotEnabledMessage(current.Message))
                    return true;
            }
            return false;
        }

        private static bool MatchesOptimisticConcurrencyNotEnabledMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message))
                return false;
            return message.Contains("0x8006088D", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("Optimistic concurrency isn't enabled", StringComparison.OrdinalIgnoreCase) ||
                   (message.Contains("IfVersionMatches", StringComparison.OrdinalIgnoreCase) &&
                    message.Contains("optimistic concurrency", StringComparison.OrdinalIgnoreCase));
        }

        internal static bool IsNotFoundException(Exception ex)
        {
            for (var current = ex; current != null; current = current.InnerException)
            {
                var msg = current.Message ?? "";
                if (msg.Contains("0x80040217", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("Does Not Exist", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("Could not find", StringComparison.OrdinalIgnoreCase) ||
                    (msg.Contains("with Id =", StringComparison.OrdinalIgnoreCase) &&
                     msg.Contains("does not exist", StringComparison.OrdinalIgnoreCase)) ||
                    (msg.Contains("with a Name =", StringComparison.OrdinalIgnoreCase) &&
                     msg.Contains("was not found", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            return false;
        }

        internal static Task ReportStageAsync(
            McpProgressReporter reporter,
            double progress,
            string message,
            CancellationToken cancellationToken = default) =>
            reporter.ReportAsync(progress, 100, message, force: true, cancellationToken: cancellationToken);

        private static string ResolveDependentTypeName(Entity row)
        {
            const string attr = "dependentcomponenttype";
            if (row.FormattedValues.TryGetValue(attr, out var formatted) && !string.IsNullOrWhiteSpace(formatted))
                return formatted;
            var code = row.GetAttributeValue<OptionSetValue>(attr)?.Value;
            if (code is int typeCode)
                return SolutionComponentDefinitions.FixedTypeNames.GetValueOrDefault(typeCode) ?? $"Type {typeCode}";
            return "Unknown";
        }
    }
}
