#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata
{
    internal static class SolutionLayerInspector
    {
        internal static CallToolResult Inspect(IOrganizationService orgService, int componentType, Guid objectId,
            CancellationToken cancellationToken)
        {
            try
            {
                var definitions = componentType >= SolutionComponentDefinitions.FirstDynamicComponentType
                    ? SolutionComponentDefinitions.Get(orgService)
                    : null;
                // The layer provider expects AppModule for model-driven apps (component type 80).
                var layerComponentName = componentType == 80
                    ? "AppModule"
                    : GetSolutionComponentsTool.GetComponentApiName(componentType, definitions);

                var query = new QueryExpression("msdyn_componentlayer")
                {
                    ColumnSet = new ColumnSet("msdyn_order", "msdyn_solutionname"),
                    PageInfo = new PagingInfo { Count = 500, PageNumber = 1 }
                };
                query.Criteria.AddCondition("msdyn_solutioncomponentname", ConditionOperator.Equal, layerComponentName);
                query.Criteria.AddCondition("msdyn_componentid", ConditionOperator.Equal, objectId.ToString("D"));

                var layers = new List<SolutionLayer>();
                EntityCollection page;
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    page = orgService.RetrieveMultiple(query);
                    foreach (var row in page.Entities)
                    {
                        var solutionName = row.GetAttributeValue<string>("msdyn_solutionname");
                        layers.Add(new SolutionLayer(row.GetAttributeValue<int?>("msdyn_order"), solutionName,
                            string.Equals(solutionName, "Active", StringComparison.OrdinalIgnoreCase)));
                    }

                    query.PageInfo.PageNumber++;
                    query.PageInfo.PagingCookie = page.PagingCookie;
                } while (page.MoreRecords);

                var stack = layers.OrderByDescending(layer => layer.order).ToArray();
                var hasActiveLayer = stack.Any(layer => layer.isActiveLayer);
                return McpToolResults.Success(
                    $"Found {stack.Length} solution layer(s) for component {objectId:D} (type {componentType}).",
                    new { componentType, objectId, count = stack.Length, hasActiveLayer, layers = stack });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private sealed record SolutionLayer(int? order, string? solutionName, bool isActiveLayer);
    }
}
