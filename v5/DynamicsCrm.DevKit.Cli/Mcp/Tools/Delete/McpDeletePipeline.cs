#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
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
        /// Fail-closed JSON backup writer under <c>.devkit/{env}/{resourceFolder}/</c>.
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
            var directory = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, resourceFolder, subSegments);
            var json = JsonSerializer.Serialize(snapshot, BackupJsonOptions);
            return DevKitWorkspaceHelper.WriteUniqueBackupText(directory, objectId, suffixWithExt, json);
        }

        /// <summary>
        /// Fail-closed paired binary + metadata JSON backup under <c>.devkit/{env}/{resourceFolder}/</c>.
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
            var directory = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, resourceFolder, subSegments);
            var metaJson = JsonSerializer.Serialize(metadata, BackupJsonOptions);
            return DevKitWorkspaceHelper.CreateUniqueBackupPair(
                directory,
                objectId,
                action,
                contentExtension,
                ".meta.json",
                stream => stream.Write(contentBytes, 0, contentBytes.Length),
                stream =>
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(metaJson);
                    stream.Write(bytes, 0, bytes.Length);
                });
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
