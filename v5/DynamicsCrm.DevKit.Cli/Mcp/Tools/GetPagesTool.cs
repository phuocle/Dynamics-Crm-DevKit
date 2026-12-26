#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    internal sealed class GetPagesTool(IOrganizationService orgService) : McpToolBase
    {
        private const int CanvasAppComponentType = 300;

        public CallToolResult get_pages(string name = "", string kind = "all", string solutionName = "", int maxRecords = 100)
        {
            try
            {
                var normalizedKind = string.IsNullOrWhiteSpace(kind) ? "all" : kind.Trim().ToLowerInvariant();
                if (normalizedKind is not ("all" or "custom_page" or "generative_page" or "canvas_app"))
                    return Error($"Invalid options.kind '{kind}'.",
                        "Valid values: 'all' (default), 'custom_page', 'generative_page', 'canvas_app'.");

                var limit = Math.Clamp(maxRecords, 1, 500);
                var query = new QueryExpression("canvasapp")
                {
                    ColumnSet = new ColumnSet("canvasappid", "name", "displayname", "canvasapptype", "ismanaged", "lastmodifiedtime", "description"),
                    TopCount = limit
                };
                query.AddOrder("displayname", OrderType.Ascending);

                if (normalizedKind == "custom_page")
                    query.Criteria.AddCondition("canvasapptype", ConditionOperator.Equal, 2);
                else if (normalizedKind == "generative_page")
                    query.Criteria.AddCondition("canvasapptype", ConditionOperator.Equal, 3);
                else if (normalizedKind == "canvas_app")
                    query.Criteria.AddCondition("canvasapptype", ConditionOperator.Equal, 0);

                if (!string.IsNullOrWhiteSpace(name))
                {
                    var filter = query.Criteria.AddFilter(LogicalOperator.Or);
                    filter.AddCondition("name", ConditionOperator.Like, $"%{name.Trim()}%");
                    filter.AddCondition("displayname", ConditionOperator.Like, $"%{name.Trim()}%");
                }

                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var solQuery = new QueryExpression("solution")
                    {
                        ColumnSet = new ColumnSet("solutionid"),
                        TopCount = 1
                    };
                    var solFilter = solQuery.Criteria.AddFilter(LogicalOperator.Or);
                    solFilter.AddCondition("uniquename", ConditionOperator.Equal, solutionName.Trim());
                    solFilter.AddCondition("friendlyname", ConditionOperator.Equal, solutionName.Trim());
                    var sol = orgService.RetrieveMultiple(solQuery)?.Entities?.FirstOrDefault();
                    if (sol == null)
                        return Error($"Solution '{solutionName.Trim()}' not found.");

                    var link = query.AddLink("solutioncomponent", "canvasappid", "objectid", JoinOperator.Inner);
                    link.LinkCriteria.AddCondition("solutionid", ConditionOperator.Equal, sol.Id);
                    link.LinkCriteria.AddCondition("componenttype", ConditionOperator.Equal, CanvasAppComponentType);
                }

                var entities = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
                var pages = entities.Select(e =>
                {
                    var typeVal = e.GetAttributeValue<OptionSetValue>("canvasapptype")?.Value ?? -1;
                    return new
                    {
                        id = e.Id,
                        name = e.GetAttributeValue<string>("name"),
                        displayName = e.GetAttributeValue<string>("displayname"),
                        canvasAppType = typeVal,
                        kind = typeVal switch
                        {
                            0 => "canvas_app",
                            1 => "component_library",
                            2 => "custom_page",
                            3 => "generative_page",
                            _ => $"unknown({typeVal})"
                        },
                        isManaged = e.GetAttributeValue<bool?>("ismanaged") ?? false,
                        description = e.GetAttributeValue<string>("description"),
                        modifiedOn = e.GetAttributeValue<DateTime?>("lastmodifiedtime")
                    };
                }).ToList();

                return Success(
                    $"Found {pages.Count} page(s)/canvas app(s) (kind='{normalizedKind}').",
                    new { resource = "pages", kind = normalizedKind, totalCount = pages.Count, pages });
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        public CallToolResult get_page_detail(string idOrName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(idOrName))
                    return Error("idOrName is required.", "Pass a canvasapp GUID or exact logical name (e.g. 'con_mypage_a1b2c').");

                var extracted = Guid.TryParse(idOrName.Trim(), out var id) && id != Guid.Empty
                    ? CanvasApp.CanvasAppExtractor.Extract(orgService, id)
                    : CanvasApp.CanvasAppExtractor.ExtractByName(orgService, idOrName.Trim());

                var inspection = CanvasApp.MsappInspector.Inspect(extracted.MsappBytes);

                return Success(
                    $"Inspected {extracted.Kind} '{extracted.DisplayName}' ({extracted.Name}): {inspection.Screens.Count} screen(s), {inspection.DataverseTables.Count} Dataverse table(s), {inspection.NonDataverseConnectors.Count} external connector(s), {inspection.ReferencedFlowIds.Count} flow(s).",
                    new
                    {
                        resource = "pages",
                        mode = "detail",
                        id = extracted.CanvasAppId,
                        name = extracted.Name,
                        displayName = extracted.DisplayName,
                        canvasAppType = extracted.CanvasAppType,
                        kind = extracted.Kind,
                        isManaged = extracted.IsManaged,
                        description = extracted.Description,
                        msappBytes = extracted.MsappBytes.Length,
                        fileName = extracted.FileName,
                        inspection = new
                        {
                            docVersion = inspection.DocVersion,
                            appName = inspection.AppName,
                            documentAppType = inspection.DocumentAppType,
                            totalEntries = inspection.TotalEntries,
                            assetCount = inspection.AssetCount,
                            screens = inspection.Screens,
                            dataverseTables = inspection.DataverseTables,
                            nonDataverseConnectors = inspection.NonDataverseConnectors,
                            referencedFlowIds = inspection.ReferencedFlowIds,
                            codeComponents = inspection.CodeComponents
                        }
                    });
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }
    }
}
