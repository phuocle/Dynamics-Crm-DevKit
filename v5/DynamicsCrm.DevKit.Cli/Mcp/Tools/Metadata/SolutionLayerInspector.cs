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
                var layerComponentName = GetLayerComponentName(orgService, componentType);
                var stack = ReadLayers(orgService, layerComponentName, objectId, cancellationToken).Select(DescribeLayer).ToArray();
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

        internal static string GetLayerComponentName(IOrganizationService orgService, int componentType)
        {
            var definitions = componentType >= SolutionComponentDefinitions.FirstDynamicComponentType
                ? SolutionComponentDefinitions.Get(orgService)
                : null;
            // The layer provider expects AppModule for model-driven apps (component type 80).
            return componentType == 80 ? "AppModule" : GetSolutionComponentsTool.GetComponentApiName(componentType, definitions);
        }

        internal static Entity[] ReadLayers(IOrganizationService orgService, string layerComponentName, Guid objectId,
            CancellationToken cancellationToken, bool includeDetails = false)
        {
            var query = new QueryExpression("msdyn_componentlayer")
            {
                ColumnSet = new ColumnSet("msdyn_order", "msdyn_solutionname"),
                PageInfo = new PagingInfo { Count = 500, PageNumber = 1 }
            };
            if (includeDetails)
                query.ColumnSet.AddColumns("msdyn_name", "msdyn_overwritetime", "msdyn_solutionversion", "msdyn_changes", "msdyn_componentjson");
            query.Criteria.AddCondition("msdyn_solutioncomponentname", ConditionOperator.Equal, layerComponentName);
            query.Criteria.AddCondition("msdyn_componentid", ConditionOperator.Equal, objectId.ToString("D"));

            var layers = new List<Entity>();
            EntityCollection page;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                page = orgService.RetrieveMultiple(query);
                layers.AddRange(page.Entities);
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            } while (page.MoreRecords);
            return layers.OrderByDescending(layer => layer.GetAttributeValue<int?>("msdyn_order")).ToArray();
        }

        internal static SolutionLayer DescribeLayer(Entity row)
        {
            var solutionName = row.GetAttributeValue<string>("msdyn_solutionname");
            return new(row.GetAttributeValue<int?>("msdyn_order"), solutionName,
                string.Equals(solutionName, "Active", StringComparison.OrdinalIgnoreCase));
        }

        internal sealed record SolutionLayer(int? order, string? solutionName, bool isActiveLayer);
    }
}
