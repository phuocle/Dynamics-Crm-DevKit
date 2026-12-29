#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Isolates the msdyn_componentlayer entry belonging to a specific target solution
    /// from stacked Dataverse solution layers so REA extracts only the target solution's delta.
    /// </summary>
    internal sealed record SolutionLayerDelta(
        Guid ObjectId,
        int ComponentType,
        string LayerComponentName,
        string SolutionUniqueName,
        int? TargetLayerOrder,
        string? TargetLayerVersion,
        bool FoundInTargetSolution,
        bool HasHigherStackedLayers,
        bool HasActiveLayer,
        string[] OtherSolutionLayers,
        string? ChangesJson,
        string? ComponentJson);

    internal static class SolutionLayerDeltaHelper
    {
        internal static SolutionLayerDelta ExtractTargetLayer(
            IOrganizationService orgService,
            string solutionUniqueName,
            int componentType,
            Guid objectId,
            CancellationToken cancellationToken = default,
            bool includeChanges = true,
            bool includeComponentJson = false)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (string.IsNullOrWhiteSpace(solutionUniqueName))
                throw new ArgumentException("solutionUniqueName is required.", nameof(solutionUniqueName));

            var layerComponentName = SolutionLayerInspector.GetLayerComponentName(orgService, componentType);
            var rows = SolutionLayerInspector.ReadLayers(
                orgService,
                layerComponentName,
                objectId,
                cancellationToken,
                includeDetails: false,
                includeChanges: includeChanges,
                includeComponentJson: includeComponentJson);

            return FilterByTargetSolution(rows, solutionUniqueName, componentType, objectId, layerComponentName);
        }

        /// <summary>
        /// Pure layer-isolation logic over msdyn_componentlayer rows (ordered by msdyn_order ascending).
        /// </summary>
        internal static SolutionLayerDelta FilterByTargetSolution(
            IEnumerable<Entity> layerRows,
            string solutionUniqueName,
            int componentType,
            Guid objectId,
            string layerComponentName)
        {
            ArgumentNullException.ThrowIfNull(layerRows);
            if (string.IsNullOrWhiteSpace(solutionUniqueName))
                throw new ArgumentException("solutionUniqueName is required.", nameof(solutionUniqueName));

            var normalizedTarget = solutionUniqueName.Trim();
            var ordered = layerRows
                .OrderBy(r => r.GetAttributeValue<int?>("msdyn_order") ?? int.MaxValue)
                .ToList();

            Entity? targetRow = null;
            var hasActiveLayer = false;
            var otherSolutions = new List<string>();
            var seenOthers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in ordered)
            {
                var solName = row.GetAttributeValue<string>("msdyn_solutionname")?.Trim() ?? "";
                if (string.Equals(solName, "Active", StringComparison.OrdinalIgnoreCase))
                    hasActiveLayer = true;

                if (string.Equals(solName, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                {
                    targetRow ??= row;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(solName) && seenOthers.Add(solName))
                    otherSolutions.Add(solName);
            }

            var targetOrder = targetRow?.GetAttributeValue<int?>("msdyn_order");
            var hasHigherStackedLayers = false;
            if (targetRow != null)
            {
                if (targetOrder.HasValue)
                {
                    hasHigherStackedLayers = ordered.Any(r =>
                        !ReferenceEquals(r, targetRow) &&
                        (r.GetAttributeValue<int?>("msdyn_order") ?? int.MinValue) > targetOrder.Value);
                }
                else
                {
                    // Fallback when msdyn_order is absent: check if any layer appears after targetRow
                    var idx = ordered.IndexOf(targetRow);
                    hasHigherStackedLayers = idx >= 0 && idx < ordered.Count - 1;
                }
            }

            var changesJson = targetRow?.GetAttributeValue<string>("msdyn_changes");
            var componentJson = targetRow?.GetAttributeValue<string>("msdyn_componentjson");
            if (!string.IsNullOrEmpty(componentJson) &&
                string.Equals(componentJson, changesJson, StringComparison.Ordinal))
            {
                componentJson = null;
            }

            return new SolutionLayerDelta(
                ObjectId: objectId,
                ComponentType: componentType,
                LayerComponentName: layerComponentName,
                SolutionUniqueName: normalizedTarget,
                TargetLayerOrder: targetOrder,
                TargetLayerVersion: targetRow?.GetAttributeValue<string>("msdyn_solutionversion"),
                FoundInTargetSolution: targetRow != null,
                HasHigherStackedLayers: hasHigherStackedLayers,
                HasActiveLayer: hasActiveLayer,
                OtherSolutionLayers: otherSolutions.ToArray(),
                ChangesJson: changesJson,
                ComponentJson: componentJson);
        }
    }
}
