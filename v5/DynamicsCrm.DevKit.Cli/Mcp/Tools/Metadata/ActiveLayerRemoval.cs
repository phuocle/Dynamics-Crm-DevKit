#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata
{
    internal static class ActiveLayerRemoval
    {
        private const string ConfirmationHint = InteractiveConfirmation.AntiWorkaroundHint;

        internal static async Task<CallToolResult> RunAsync(ConnectionBundle connection, int componentType, Guid objectId,
            bool dryRun, Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser, CancellationToken cancellationToken,
            Func<Task<string?>>? resolveWorkspace = null)
        {
            var orgService = connection.OrgService;
            var environment = connection.EnvFolderName;
            var environmentHost = connection.ConnectionInfo.ConnectedOrgUri?.Host;
            var preview = dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked;
            try
            {
                var layerComponentName = SolutionLayerInspector.GetLayerComponentName(orgService, componentType);
                var rows = SolutionLayerInspector.ReadLayers(orgService, layerComponentName, objectId, cancellationToken, includeDetails: true);
                var layers = rows.Select(SolutionLayerInspector.DescribeLayer).ToArray();
                var componentName = rows.FirstOrDefault()?.GetAttributeValue<string>("msdyn_name");
                var activeLayer = layers.FirstOrDefault(layer => layer.isActiveLayer);
                var nextLayer = layers.ElementAtOrDefault(1);
                object Details(string status) => new
                {
                    status, environment, environmentHost, componentType, objectId, componentName, activeLayer, nextLayer, layers
                };

                if (activeLayer == null)
                    return McpToolResults.Success("Dataverse returned no unmanaged Active layer for this component.",
                        Details("no_active_layer"));
                if (layers.Length == 1)
                    return McpToolResults.Error("The unmanaged Active layer is the component's only layer and cannot be removed.",
                        details: Details("active_is_base"));
                if (layers[0] != activeLayer || layers.Count(layer => layer.isActiveLayer) != 1 ||
                    activeLayer.order is not int activeOrder || nextLayer?.order is not int nextOrder || activeOrder <= nextOrder ||
                    string.IsNullOrWhiteSpace(nextLayer.solutionName))
                    return McpToolResults.Error("Dataverse did not return an unambiguous Active layer above a lower solution layer.",
                        details: Details("ambiguous_layers"));

                var component = $"{layerComponentName} '{componentName ?? objectId.ToString("D")}' ({objectId:D}, type {componentType})";
                var removal = $"remove unmanaged solution layer '{activeLayer.solutionName}' (order {activeOrder}) from {component} in " +
                    $"'{environment}' ({environmentHost}). Next layer: '{nextLayer.solutionName}' (order {nextOrder}).";
                if (preview)
                    return McpToolResults.DryRun($"Would {removal}", Details("not_executed"));
                if ((askUser == null && !connection.Context.ElicitationPolicy.AllowsWhenUnsupported) ||
                    (!connection.Context.ElicitationPolicy.BypassAll && string.IsNullOrWhiteSpace(environmentHost)))
                    return InteractiveConfirmation.BuildUnavailableResult($"Removing Active layer from {component}", Details("confirmation_unavailable"));
                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } roleError)
                    return roleError;

                var confirmation = await InteractiveConfirmation.RequestAsync(askUser,
                    $"Remove unmanaged Active layer from {layerComponentName} \"{componentName ?? objectId.ToString("D")}\" in {environment}?\n" +
                    $"• Reverts to layer \"{nextLayer.solutionName}\". Unmanaged changes will be discarded. Backup saved automatically.",
                    "confirmRemoveActiveLayer", "Yes, remove Active layer", cancellationToken,
                    connection.Context.ElicitationPolicy).ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(confirmation, $"Removing Active layer from {component}", Details("confirmation_unavailable"));

                var currentRows = SolutionLayerInspector.ReadLayers(orgService, layerComponentName, objectId, cancellationToken, includeDetails: true);
                if (!rows.Select(GetSnapshot).SequenceEqual(currentRows.Select(GetSnapshot)))
                    return McpToolResults.Error("The solution layer stack changed during confirmation. No removal request was sent. Preview it again.",
                        details: Details("layers_changed"));

                cancellationToken.ThrowIfCancellationRequested();
                var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
                var activeRow = rows.FirstOrDefault();
                var backupPath = McpDeletePipeline.SaveJsonBackup(
                    workspace,
                    environment,
                    "active_layer",
                    objectId,
                    "remove.activelayer.json",
                    new
                    {
                        action = "remove_active_layer",
                        savedAtUtc = DateTimeOffset.UtcNow,
                        environment,
                        environmentHost,
                        componentType,
                        layerComponentName,
                        objectId,
                        componentName,
                        activeLayer,
                        nextLayer,
                        changes = activeRow?.GetAttributeValue<string>("msdyn_changes"),
                        componentJson = activeRow?.GetAttributeValue<string>("msdyn_componentjson")
                    });

                var reporter = McpProgressContext.Current;
                await McpDeletePipeline.ReportStageAsync(reporter, 25, $"Removing Active layer from {component}...", cancellationToken).ConfigureAwait(false);
                var request = new OrganizationRequest("RemoveActiveCustomizations")
                {
                    ["SolutionComponentName"] = layerComponentName,
                    ["ComponentId"] = objectId
                };
                OrganizationResponse response;
                using (reporter.StartHeartbeat($"Removing Active layer from {component}", 55, 100))
                {
                    response = DataverseMutationExecutor.Execute(connection.Context, orgService, request);
                }
                if (!response.Results.TryGetValue("Result", out var result) || result is not true)
                    return McpToolResults.Failed("Dataverse did not report successful removal. Inspect the current layer stack before retrying.",
                        Details("removal_not_confirmed"));

                await McpDeletePipeline.ReportStageAsync(reporter, 85, $"Verifying remaining layers for {component}...", cancellationToken).ConfigureAwait(false);
                var remaining = SolutionLayerInspector.ReadLayers(orgService, layerComponentName, objectId, CancellationToken.None)
                    .Select(SolutionLayerInspector.DescribeLayer).ToArray();
                if (remaining.Length == 0 || remaining.Any(layer => layer.isActiveLayer))
                    return McpToolResults.Failed("Dataverse reported removal, but readback did not confirm a remaining stack without an Active layer.",
                        new { status = "readback_not_confirmed", objectId, componentType, remainingLayers = remaining, backupPath });

                await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Removed Active layer from {component}.", cancellationToken).ConfigureAwait(false);
                return McpToolResults.Success($"Removed the unmanaged Active layer from {component}. Backup saved to '{backupPath}'.", new
                {
                    status = "removed", environment, environmentHost, objectId, componentType, componentName,
                    removedLayer = activeLayer, remainingLayers = remaining, backupPath
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static LayerSnapshot GetSnapshot(Entity row) => new(row.Id, SolutionLayerInspector.DescribeLayer(row),
            row.GetAttributeValue<string>("msdyn_name"), row.GetAttributeValue<DateTime?>("msdyn_overwritetime"),
            row.GetAttributeValue<string>("msdyn_solutionversion"), row.GetAttributeValue<string>("msdyn_changes"),
            row.GetAttributeValue<string>("msdyn_componentjson"));

        private sealed record LayerSnapshot(Guid Id, SolutionLayerInspector.SolutionLayer Layer, string? Name,
            DateTime? OverwriteTime, string? Version, string? Changes, string? ComponentJson);
    }
}
