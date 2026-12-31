using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Chart;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageChartTool : McpToolBase
    {
        private static readonly HashSet<string> SupportedChartTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "Column", "Bar", "Line", "Pie", "Doughnut", "Donut", "Funnel", "Area", "Bubble", "Radar",
            "StackedColumn", "StackedColumn100", "StackedBar", "StackedBar100", "StackedArea", "StackedArea100"
        };

        private static readonly Dictionary<string, string> StackedChartBaseTemplates = new(StringComparer.OrdinalIgnoreCase)
        {
            ["StackedColumn"] = "Column",
            ["StackedColumn100"] = "Column",
            ["StackedBar"] = "Bar",
            ["StackedBar100"] = "Bar",
            ["StackedArea"] = "Area",
            ["StackedArea100"] = "Area"
        };

        private static readonly HashSet<string> ValidDateGroupings = new(StringComparer.OrdinalIgnoreCase)
        {
            "day", "week", "month", "quarter", "year"
        };

        private const string SupportedChartTypesList =
            "Column, Bar, Line, Pie, Doughnut (Donut), Funnel, Area, Bubble, Radar, StackedColumn, StackedColumn100, StackedBar, StackedBar100, StackedArea, StackedArea100";

        private const string DefaultChartType = "Pie";
        private const string MultiMeasureDefaultChartType = "Column";
        private const string DefaultPieCategoryColumn = "statecode";
        private const string DefaultPieLegendColumn = "importsequencenumber";
        private const string DefaultPieAggregateType = "count";
        private const int ChartComponentType = 59;

        private static readonly HashSet<string> ValidAggregateTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "count", "countcolumn", "sum", "avg", "min", "max"
        };

        private static readonly HashSet<string> SingleMeasureChartTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "Pie", "Doughnut", "Donut", "Funnel"
        };

        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;
        private string _workspaceFolder;
        internal string _envFolder = "default";
        internal string _environmentHost;
        internal Func<ModelContextProtocol.Protocol.ElicitRequestParams, System.Threading.CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>> AskUser { get; set; }

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public ManageChartTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageChartTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Manage Dataverse system charts: list/detail/create/update/rename/set_default/delete/undo. Chart FetchXML is built from entity metadata, without a view binding.\n\n" +
            "Create defaults to Pie with statecode and importsequencenumber/count unless measures alter the default. Pie or any create with measures/filter requires confirmation; inspect the plan and call again with confirmed=true only after user approval. A description-only update preserves the chart XML. Undo takes the update result backupPath in presentationdescription and checks chart_id against the backup when supplied.\n\n" +
            "Read docs://schema_tools_guide for chart defaults, multi-series and confirmation workflow.\n\n" +
            "WHEN TO USE:\n" +
            "- List or inspect system charts of an entity\n" +
            "- Create a chart from group-by/aggregate columns, update chart type or columns, rename, set the entity default chart\n" +
            "- Delete an unmanaged system chart by GUID after checking protection and dependencies and saving a .chart.json backup\n" +
            "- Restore an existing chart's definition from a .chart.json backup written by update (undo)\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata(resource='tables') → column logical names for group_by_column/aggregate_column\n" +
            "- manage_admin(resource='publish') → batch publish after multiple metadata changes\n" +
            "- manage_ui(resource='view') → views; execute_webapi → raw savedqueryvisualization access")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            McpServer server,
            [Description("'list', 'detail', 'create', 'update', 'rename', 'set_default', 'delete', 'undo'.")] string action = "",
            [Description("Entity Display Name or logical name (e.g. 'Account' or 'account'). Required for list/create.")] string entity_name = "",
            [Description("Chart GUID. detail/update/set_default also accept a uniquely identifying chart_name. rename/delete require chart_id. For undo, chart_id must match the backup when supplied.")] string chart_id = "",
            [Description("create: new chart name. detail/update/set_default: lookup by name when chart_id is omitted. rename: new name; chart_id identifies the chart.")] string chart_name = "",
            [Description("Chart type: Column, Bar, Line, Pie, Doughnut, Funnel, Area, Bubble, Radar. Create default: Column for multiple measures, otherwise Pie.")] string chart_type = "",
            [Description("Category / group-by attribute logical name or display name. Pie default: statecode.")] string group_by_column = "",
            [Description("Legend / measure attribute logical name or display name. Pie default: importsequencenumber.")] string aggregate_column = "",
            [Description("Aggregation type: 'count', 'countcolumn', 'sum', 'avg', 'min', 'max'. Defaults to count when building chart data. Omit it for a description-only update.")] string aggregate_type = "",
            [Description("Multi-measure series: 'column:aggregate_type[:label]; ...' (e.g. 'estimatedvalue:sum:Revenue; importsequencenumber:count'). Mutually exclusive with aggregate_column/aggregate_type. Optional label becomes the series legend name.")] string measures = "",
            [Description("Structured datadescription filter: 'field op value; ...'. Operators: =, !=, >, >=, <, <=, like, in (comma-separated list), null, not-null. Example: 'statecode=0; estimatedvalue>1000000'.")] string filter = "",
            [Description("Custom presentation Chart XML override (create/update). For undo: path to the .chart.json backup file from {workspace}/.devkit/{envId}/chart/{entity}/.")] string presentationdescription = "",
            [Description("Chart description text.")] string description = "",
            [Description("Optional solution unique/display name. When provided and non-empty, chart is added to the solution after create/update.")] string solution_name = "",
            [Description("Validate XML syntax and chart types before saving.")] bool validate = true,
            [Description("Publish entity after create/update/rename/set_default/delete/undo so changes become visible. Default: true. Set false to batch-publish later via manage_admin(resource='publish').")] bool publish = true,
            [Description("create: Pie charts and charts with measures or filter return needs_confirmation when false. Set true after the user approves the returned plan, with the same inputs.")] bool confirmed = false,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageChartTool(conn.OrgService, conn.Options, conn.Context) { _envFolder = conn.EnvFolderName, _environmentHost = conn.EnvironmentHost };
                return worker.manage_chart(server, action, entity_name, chart_id, chart_name, chart_type, group_by_column, aggregate_column, aggregate_type, measures, filter, presentationdescription, description, solution_name, validate, publish, confirmed);
            }, cancellationToken);
        }

        public async Task<CallToolResult> manage_chart(
            McpServer server,
            [Description("'list', 'detail', 'create', 'update', 'rename', 'set_default', 'delete', 'undo'.")] string action = "",
            [Description("Entity Display Name or logical name (e.g. 'Account' or 'account'). Required for list/create.")] string entity_name = "",
            [Description("Chart GUID. detail/update/set_default also accept a uniquely identifying chart_name. rename/delete require chart_id. For undo, chart_id must match the backup when supplied.")] string chart_id = "",
            [Description("create: new chart name. detail/update/set_default: lookup by name when chart_id is omitted. rename: new name; chart_id identifies the chart.")] string chart_name = "",
            [Description("Chart type: Column, Bar, Line, Pie, Doughnut, Funnel, Area, Bubble, Radar. Create default: Column for multiple measures, otherwise Pie.")] string chart_type = "",
            [Description("Category / group-by attribute logical name or display name. Pie default: statecode.")] string group_by_column = "",
            [Description("Legend / measure attribute logical name or display name. Pie default: importsequencenumber.")] string aggregate_column = "",
            [Description("Aggregation type: 'count', 'countcolumn', 'sum', 'avg', 'min', 'max'. Defaults to count when building chart data. Omit it for a description-only update.")] string aggregate_type = "",
            [Description("Multi-measure series: 'column:aggregate_type[:label]; ...' (e.g. 'estimatedvalue:sum:Revenue; importsequencenumber:count'). Mutually exclusive with aggregate_column/aggregate_type. Optional label becomes the series legend name.")] string measures = "",
            [Description("Structured datadescription filter: 'field op value; ...'. Operators: =, !=, >, >=, <, <=, like, in (comma-separated list), null, not-null. Example: 'statecode=0; estimatedvalue>1000000'.")] string filter = "",
            [Description("Custom presentation Chart XML override (create/update). For undo: path to the .chart.json backup file from {workspace}/.devkit/{envId}/chart/{entity}/.")] string presentationdescription = "",
            [Description("Chart description text.")] string description = "",
            [Description("Optional solution unique/display name. When provided and non-empty, chart is added to the solution after create/update.")] string solution_name = "",
            [Description("Validate XML syntax and chart types before saving.")] bool validate = true,
            [Description("Publish entity after create/update/rename/set_default/delete/undo so changes become visible. Default: true. Set false to batch-publish later via manage_admin(resource='publish').")] bool publish = true,
            [Description("create: Pie charts and charts with measures or filter return needs_confirmation when false. Set true after the user approves the returned plan, with the same inputs.")] bool confirmed = false,
            [Description("undo only: .chart.json backup file path returned by a previous update/rename/delete.")] string backup_path = "",
            [Description("Optional secondary grouping column logical name for stacked/multi-category charts.")] string secondary_group_by_column = "",
            [Description("Optional DateTime grouping granularity: day, week, month, quarter, year.")] string date_grouping = "",
            [Description("Optional Top N count (> 0) ordered descending by the primary aggregate.")] int? top_count = null,
            [Description("Optional Bottom N count (> 0) ordered ascending by the primary aggregate.")] int? bottom_count = null,
            [Description("Optional custom series colors as semicolon-separated #RRGGBB hex values.")] string series_colors = "",
            [Description("Chart scope: 'system' (default, savedqueryvisualization) or 'personal' (userqueryvisualization).")] string scope = "system",
            [Description("Optional owner GUID (systemuser or team) for personal charts (scope='personal'). Filters list and validates ownership on detail/create/update/rename/delete/undo.")] string owner_id = "",
            [Description("Raw datadescription XML (or file path) for create/update. Mutually exclusive with group_by_column, aggregate_column, aggregate_type, measures, filter, secondary_group_by_column, date_grouping, top_count, bottom_count.")] string datadescription = "")
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.", "Valid values: 'list', 'detail', 'create', 'update', 'rename', 'set_default', 'delete', 'undo'.");

                var normalizedScope = string.IsNullOrWhiteSpace(scope) ? "system" : scope.Trim().ToLowerInvariant();
                if (normalizedScope is not ("system" or "personal"))
                    return Error($"Invalid scope '{scope}'.", "Valid values for scope: 'system' (default, savedqueryvisualization) or 'personal' (userqueryvisualization).");
                var isPersonal = normalizedScope == "personal";

                Guid? ownerGuid = null;
                if (!string.IsNullOrWhiteSpace(owner_id))
                {
                    if (!isPersonal)
                        return Error("owner_id is only supported when scope='personal'.",
                            "Pass scope='personal' to filter or validate personal chart ownership, or omit owner_id for system charts.");
                    if (!Guid.TryParse(owner_id.Trim(), out var parsedOwner) || parsedOwner == Guid.Empty)
                        return Error($"'{owner_id}' is not a valid owner_id GUID.",
                            "Pass a valid non-empty systemuser or team GUID for owner_id.");
                    ownerGuid = parsedOwner;
                }

                var normalizedAction = action.Trim().ToLowerInvariant();
                if (isPersonal && normalizedAction == "set_default")
                    return Error("Action 'set_default' is not supported for personal charts (scope='personal').",
                        "Personal charts (userqueryvisualization) do not support isdefault. Use scope='system' to set a default system chart.");

                if (isPersonal && !string.IsNullOrWhiteSpace(solution_name))
                    return Error("solution_name is not supported for personal charts (userqueryvisualization).",
                        "Omit solution_name when managing personal charts (scope='personal').");

                if (normalizedAction == "delete")
                    return await HandleDeleteAsync(server, entity_name, chart_id, publish, isPersonal, ownerGuid).ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(chart_id) && !Guid.TryParse(chart_id.Trim(), out _))
                    return Error($"'{chart_id}' is not a valid GUID.", "Pass a chart GUID (e.g. from manage_ui(resource='chart', action='list')), or use chart_name instead.");

                if (normalizedAction is "update" or "rename" or "undo")
                    _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server);

                return normalizedAction switch
                {
                    "list" => HandleList(entity_name, isPersonal, ownerGuid),
                    "detail" => HandleDetail(entity_name, chart_id, chart_name, isPersonal, ownerGuid),
                    "create" => HandleCreate(entity_name, chart_name, chart_type, group_by_column, aggregate_column, aggregate_type, measures, filter, presentationdescription, description, solution_name, validate, publish, confirmed, secondary_group_by_column, date_grouping, top_count, bottom_count, series_colors, isPersonal, ownerGuid, datadescription),
                    "update" => HandleUpdate(entity_name, chart_id, chart_name, chart_type, group_by_column, aggregate_column, aggregate_type, measures, filter, presentationdescription, description, solution_name, validate, publish, secondary_group_by_column, date_grouping, top_count, bottom_count, series_colors, isPersonal, ownerGuid, datadescription),
                    "rename" => HandleRename(entity_name, chart_id, chart_name, solution_name, publish, isPersonal, ownerGuid),
                    "set_default" => HandleSetDefault(entity_name, chart_id, chart_name, publish),
                    "undo" => HandleUndo(chart_id, backup_path, solution_name, publish, isPersonal, ownerGuid),
                    _ => Error($"Invalid action '{action}'.", "Valid values: 'list', 'detail', 'create', 'update', 'rename', 'set_default', 'delete', 'undo'.")
                };
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleList(string entityNameInput, bool isPersonal = false, Guid? ownerGuid = null)
        {
            var entityName = ResolveEntityLogicalName(entityNameInput);
            var table = isPersonal ? "userqueryvisualization" : "savedqueryvisualization";
            var idCol = isPersonal ? "userqueryvisualizationid" : "savedqueryvisualizationid";

            var query = new QueryExpression(table)
            {
                ColumnSet = isPersonal
                    ? new ColumnSet(idCol, "name", "description", "primaryentitytypecode", "ownerid")
                    : new ColumnSet(idCol, "name", "description", "isdefault", "primaryentitytypecode")
            };

            if (!string.IsNullOrWhiteSpace(entityName))
                query.Criteria.AddCondition("primaryentitytypecode", ConditionOperator.Equal, entityName);
            if (isPersonal && ownerGuid.HasValue)
                query.Criteria.AddCondition("ownerid", ConditionOperator.Equal, ownerGuid.Value);

            var result = DraftReader.Read(_orgService, query);
            IEnumerable<Entity> entities = result.Entities;
            if (isPersonal && ownerGuid.HasValue)
            {
                entities = entities.Where(e =>
                {
                    var rowOwner = e.GetAttributeValue<EntityReference>("ownerid");
                    return rowOwner == null || rowOwner.Id == ownerGuid.Value;
                });
            }

            var charts = entities.Select(entity => new ChartListEntry
            {
                ChartId = (entity.GetAttributeValue<Guid>(idCol) != Guid.Empty ? entity.GetAttributeValue<Guid>(idCol) : entity.Id).ToString(),
                ChartName = entity.GetAttributeValue<string>("name"),
                Entity = entity.GetAttributeValue<string>("primaryentitytypecode"),
                Scope = isPersonal ? "personal" : null,
                OwnerId = isPersonal ? entity.GetAttributeValue<EntityReference>("ownerid")?.Id.ToString() : null,
                IsDefault = isPersonal ? false : (entity.GetAttributeValue<bool?>("isdefault") ?? false),
                Description = entity.GetAttributeValue<string>("description")
            }).ToList();

            var scopeLabel = isPersonal ? "personal" : "system";
            var text = string.IsNullOrEmpty(entityName)
                ? $"Found {charts.Count} {scopeLabel} chart(s) across all entities."
                : $"Found {charts.Count} {scopeLabel} chart(s) for '{entityName}'.";

            return Success(text, new UpsertChartResult
            {
                Action = "list",
                Entity = string.IsNullOrEmpty(entityName) ? null : entityName,
                Scope = isPersonal ? "personal" : null,
                OwnerId = ownerGuid?.ToString(),
                TotalCount = charts.Count,
                Charts = charts.Count > 0 ? charts : null,
                Status = "success"
            });
        }

        private CallToolResult HandleDetail(string entityNameInput, string chartIdInput, string chartNameInput, bool isPersonal = false, Guid? ownerGuid = null)
        {
            var entity = FindChart(entityNameInput, chartIdInput, chartNameInput, isPersonal, ownerGuid, out var error, out var errorHint);
            if (error != null) return Error(error, errorHint);

            var idCol = isPersonal ? "userqueryvisualizationid" : "savedqueryvisualizationid";
            var id = entity.GetAttributeValue<Guid>(idCol);
            if (id == Guid.Empty) id = entity.Id;
            var name = entity.GetAttributeValue<string>("name");
            var desc = entity.GetAttributeValue<string>("description");
            var primaryEntity = entity.GetAttributeValue<string>("primaryentitytypecode");
            var dataXml = entity.GetAttributeValue<string>("datadescription");
            var presXml = entity.GetAttributeValue<string>("presentationdescription");
            var isDefault = isPersonal ? (bool?)null : (entity.GetAttributeValue<bool?>("isdefault") ?? false);
            var ownerId = isPersonal ? (entity.GetAttributeValue<EntityReference>("ownerid")?.Id.ToString() ?? ownerGuid?.ToString()) : null;

            var text = isPersonal
                ? $"Personal chart '{name}' ({id}) on '{primaryEntity}'. datadescription/presentationdescription in structuredContent."
                : $"'{name}' ({id}) on '{primaryEntity}'{(isDefault == true ? " — default" : "")}. datadescription/presentationdescription in structuredContent.";

            return Success(text, new UpsertChartResult
            {
                Action = "detail",
                Entity = primaryEntity,
                Scope = isPersonal ? "personal" : null,
                OwnerId = ownerId,
                ChartId = id.ToString(),
                ChartName = name,
                Description = string.IsNullOrWhiteSpace(desc) ? null : desc,
                IsDefault = isDefault,
                DataDescription = dataXml,
                PresentationDescription = presXml,
                Status = "success"
            });
        }

        private CallToolResult HandleCreate(
            string entityNameInput, string chartName, string chartTypeInput,
            string groupByColInput, string aggregateColInput, string aggregateTypeInput,
            string measuresInput, string filterInput,
            string presXmlInput, string description, string solutionName, bool validate, bool publish, bool confirmed,
            string secondaryGroupByColInput = "", string dateGroupingInput = "",
            int? topCount = null, int? bottomCount = null, string seriesColorsInput = "",
            bool isPersonal = false, Guid? ownerGuid = null, string dataXmlInput = "")
        {
            if (string.IsNullOrWhiteSpace(entityNameInput))
                return Error("entity_name is required when action='create'.", "Pass entity_name (Display Name or logical name, e.g. 'Account' or 'account').");

            if (string.IsNullOrWhiteSpace(chartName))
                return Error("chart_name is required when action='create'.", "Pass chart_name for the new chart.");

            var hasRawDataDescription = !string.IsNullOrWhiteSpace(dataXmlInput);
            if (hasRawDataDescription)
            {
                var (conflictErr, conflictHint) = ChartDataDescriptionValidator.CheckConflictWithSpecParameters(
                    dataXmlInput, groupByColInput, aggregateColInput, aggregateTypeInput, measuresInput, filterInput,
                    secondaryGroupByColInput, dateGroupingInput, topCount, bottomCount);
                if (conflictErr != null) return Error(conflictErr, conflictHint);
            }

            var entityResolve = DisplayNameFirstResolver.ResolveEntity(_orgService, entityNameInput.Trim(), "manage_ui(resource='chart')");
            if (!entityResolve.IsSuccess)
                return Error(entityResolve.Error.Split("\r\n")[0], "Use inspect_metadata(resource='tables') to list entities before calling manage_ui(resource='chart').");

            var entityName = entityResolve.Value.LogicalName;

            var optionsResult = ParseChartOptions(secondaryGroupByColInput, dateGroupingInput, topCount, bottomCount, seriesColorsInput);
            if (optionsResult.Error != null) return Error(optionsResult.Error, optionsResult.Hint);
            var chartOptions = optionsResult.Options;

            List<ChartMeasure> measures = null;
            List<ChartFilterCondition> conditions = null;
            ValidatedDataDescription validatedRawData = null;

            if (hasRawDataDescription)
            {
                var resolvedRawDataXml = ResolveXmlInput(dataXmlInput);
                var (validatedData, rawDataErr, rawDataHint) = ChartDataDescriptionValidator.Validate(_orgService, resolvedRawDataXml, entityName);
                if (rawDataErr != null) return Error(rawDataErr, rawDataHint);
                validatedRawData = validatedData;
            }
            else
            {
                var measuresResult = ParseMeasuresInput(measuresInput, aggregateColInput, aggregateTypeInput);
                if (measuresResult.Error != null) return Error(measuresResult.Error, measuresResult.Hint);
                measures = measuresResult.Measures;

                var filterResult = ParseFilter(filterInput);
                if (filterResult.Error != null) return Error(filterResult.Error, filterResult.Hint);
                conditions = filterResult.Conditions;
            }

            var effectiveMeasureCount = validatedRawData != null
                ? validatedRawData.MeasureAliases.Count
                : (measures?.Count ?? 1);

            // Multi-measure charts default to Column — Pie/Doughnut/Funnel are single-measure.
            string chartType;
            bool chartTypeDefaulted;
            if (effectiveMeasureCount > 1 && string.IsNullOrWhiteSpace(chartTypeInput))
            {
                chartType = MultiMeasureDefaultChartType;
                chartTypeDefaulted = true;
            }
            else
            {
                chartType = ResolveChartType(chartTypeInput, out chartTypeDefaulted);
            }

            if (effectiveMeasureCount > 1 && SingleMeasureChartTypes.Contains(chartType))
                return Error(
                    $"Chart type '{chartType}' supports a single measure; chart data has {effectiveMeasureCount} measure entries.",
                    "Use Column, Bar, Line, Area, Bubble or Radar for multi-series charts.");

            var isPie = chartType.Equals("Pie", StringComparison.OrdinalIgnoreCase);

            string groupByCol = null;
            string aggregateCol = null;
            string aggregateType = null;
            var defaultsApplied = new List<string>();

            if (hasRawDataDescription)
            {
                if (chartTypeDefaulted)
                    defaultsApplied.Add($"chart_type={chartType}");
            }
            else if (measures != null)
            {
                if (chartTypeDefaulted)
                    defaultsApplied.Add($"chart_type={chartType}");

                groupByCol = string.IsNullOrWhiteSpace(groupByColInput)
                    ? DefaultPieCategoryColumn
                    : groupByColInput.Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(groupByColInput))
                    defaultsApplied.Add($"category/group_by_column={DefaultPieCategoryColumn}");
            }
            else if (isPie)
            {
                if (chartTypeDefaulted)
                    defaultsApplied.Add("chart_type=Pie");

                groupByCol = string.IsNullOrWhiteSpace(groupByColInput)
                    ? DefaultPieCategoryColumn
                    : groupByColInput.Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(groupByColInput))
                    defaultsApplied.Add($"category/group_by_column={DefaultPieCategoryColumn}");

                aggregateCol = string.IsNullOrWhiteSpace(aggregateColInput)
                    ? DefaultPieLegendColumn
                    : aggregateColInput.Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(aggregateColInput))
                    defaultsApplied.Add($"legend/aggregate_column={DefaultPieLegendColumn}");

                aggregateType = string.IsNullOrWhiteSpace(aggregateTypeInput)
                    ? DefaultPieAggregateType
                    : aggregateTypeInput.Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(aggregateTypeInput) ||
                    aggregateType.Equals(DefaultPieAggregateType, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(aggregateTypeInput))
                        defaultsApplied.Add($"aggregate_type={DefaultPieAggregateType}");
                }

            }
            else
            {
                // Non-pie rules will be tightened later; keep entity-based defaults for now.
                groupByCol = string.IsNullOrWhiteSpace(groupByColInput)
                    ? DefaultPieCategoryColumn
                    : groupByColInput.Trim().ToLowerInvariant();
                aggregateCol = string.IsNullOrWhiteSpace(aggregateColInput)
                    ? DefaultPieLegendColumn
                    : aggregateColInput.Trim().ToLowerInvariant();
                aggregateType = string.IsNullOrWhiteSpace(aggregateTypeInput)
                    ? DefaultPieAggregateType
                    : aggregateTypeInput.Trim().ToLowerInvariant();
            }

            // Confirmation gate: Pie always; any create with measures or filter also requires approval.
            var requiresConfirmation = isPie || measures != null || conditions != null;
            if (requiresConfirmation && !confirmed)
            {
                string confirmText;
                if (hasRawDataDescription)
                {
                    confirmText = $"Chart '{chartName.Trim()}' not created — confirmation required. " +
                        $"Plan: type={chartType}{(chartTypeDefaulted ? " (default)" : "")}, entity={entityName}, custom datadescription ({validatedRawData.MeasureAliases.Count} measure(s))" +
                        (isPersonal ? ", scope=personal" : "") +
                        (string.IsNullOrWhiteSpace(solutionName) ? "" : $", solution={solutionName.Trim()}") +
                        ". Show the plan to the user; after approval re-call with confirmed=true and the same values.";
                }
                else if (isPie && measures == null && conditions == null)
                {
                    confirmText = $"Pie chart '{chartName.Trim()}' not created — confirmation required. " +
                        $"Plan: type={chartType}{(chartTypeDefaulted ? " (default)" : "")}, entity={entityName}, " +
                        $"category={groupByCol}{(string.IsNullOrWhiteSpace(groupByColInput) ? " (default)" : "")}, " +
                        $"legend={aggregateCol}/{aggregateType}{(string.IsNullOrWhiteSpace(aggregateColInput) ? " (default)" : "")}" +
                        (string.IsNullOrWhiteSpace(solutionName) ? "" : $", solution={solutionName.Trim()}") +
                        ". Show the plan to the user; after approval re-call with confirmed=true and the same values.";
                }
                else
                {
                    confirmText = $"Chart '{chartName.Trim()}' not created — confirmation required. " +
                        $"Plan: type={chartType}{(chartTypeDefaulted ? " (default)" : "")}, entity={entityName}, category={groupByCol}" +
                        (measures != null
                            ? $", measures=[{FormatMeasures(measures)}]"
                            : $", legend={aggregateCol}/{aggregateType}{(string.IsNullOrWhiteSpace(aggregateColInput) ? " (default)" : "")}") +
                        (conditions != null ? $", filter=[{FormatConditions(conditions)}]" : "") +
                        (string.IsNullOrWhiteSpace(solutionName) ? "" : $", solution={solutionName.Trim()}") +
                        ". Show the plan to the user; after approval re-call with confirmed=true and the same values.";
                }

                return Success(confirmText, new UpsertChartResult
                {
                    Action = "create",
                    Entity = entityName,
                    Scope = isPersonal ? "personal" : null,
                    OwnerId = ownerGuid?.ToString(),
                    ChartName = chartName.Trim(),
                    ChartType = chartType,
                    Category = groupByCol,
                    Legend = measures == null ? aggregateCol : null,
                    AggregateType = measures == null ? aggregateType : null,
                    Measures = measures?.Select(m => m.ToResult()).ToList(),
                    Filter = conditions != null ? filterInput.Trim() : null,
                    SolutionName = string.IsNullOrWhiteSpace(solutionName) ? null : solutionName.Trim(),
                    Status = "needs_confirmation",
                    NeedsConfirmation = true,
                    DefaultsApplied = defaultsApplied.Count > 0 ? defaultsApplied : null
                });
            }

            string dataXml;
            List<string> measureAliases;
            if (hasRawDataDescription)
            {
                dataXml = validatedRawData.Xml;
                measureAliases = validatedRawData.MeasureAliases;
            }
            else if (measures != null)
            {
                var (multiXml, aliases, multiError, multiHint) = BuildDataDescriptionMultiWithOptions(entityName, groupByCol, measures, conditions, chartOptions);
                if (multiError != null) return Error(multiError, multiHint);
                dataXml = multiXml;
                measureAliases = aliases;
            }
            else
            {
                var (singleXml, singleAlias, dataError, dataHint) = BuildDataDescriptionFromEntityWithOptions(
                    entityName, groupByCol, aggregateCol, aggregateType, conditions, chartOptions);
                if (dataError != null) return Error(dataError, dataHint);
                dataXml = singleXml;
                measureAliases = new List<string> { singleAlias };
            }

            string presXml;
            if (!string.IsNullOrWhiteSpace(presXmlInput))
            {
                presXml = ResolveXmlInput(presXmlInput);
            }
            else if (measures != null)
            {
                presXml = BuildPresentationDescriptionMultiWithOptions(chartType, measures, chartOptions.PaletteCustomColors);
            }
            else if (hasRawDataDescription && measureAliases.Count > 1)
            {
                var syntheticMeasures = measureAliases.Select(a => new ChartMeasure { Alias = a }).ToList();
                presXml = BuildPresentationDescriptionMultiWithOptions(chartType, syntheticMeasures, chartOptions.PaletteCustomColors);
            }
            else
            {
                presXml = BuildPresentationDescriptionWithOptions(chartType, chartName, measureAliases[0], chartOptions.PaletteCustomColors);
            }

            var (valErrors, valWarnings) = validate
                ? ValidateChartXmls(dataXml, presXml)
                : (new List<string>(), new List<string>());

            if (valErrors.Count > 0)
                return Error(
                    $"Validation failed for new chart '{chartName}' ({valErrors.Count} error(s)). First: {valErrors[0]}",
                    $"Fix the chart_type/presentationdescription input — supported OOB chart types: {SupportedChartTypesList}. Set validate=false to skip checks.",
                    details: new { validationErrors = valErrors });

            string resolvedSolutionUniqueName = null;
            if (!isPersonal && !string.IsNullOrWhiteSpace(solutionName))
            {
                var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim());
                if (!solResult.IsSuccess)
                    return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                if (string.IsNullOrWhiteSpace(solResult.UniqueName))
                    return Error($"Solution '{solutionName}' resolved but unique name is null/empty. Chart was not created.", "Pick another solution via inspect_metadata(resource='solution_components'), or omit solution_name.");
                resolvedSolutionUniqueName = solResult.UniqueName;
            }

            if (_options.DryRun)
            {
                var scopeLabel = isPersonal ? "personal" : "system";
                var dryMsg = $"Would CREATE {scopeLabel} chart '{chartName}' ({chartType}) for entity '{entityName}' " +
                             (hasRawDataDescription
                                 ? $"(custom datadescription, {measureAliases.Count} measure(s)"
                                 : $"(category={groupByCol}" +
                                   (measures != null
                                       ? $", measures=[{FormatMeasures(measures)}]"
                                       : $", legend={aggregateCol}/{aggregateType}")) +
                             (conditions != null ? $", filter=[{FormatConditions(conditions)}]" : "") +
                             (ownerGuid.HasValue ? $", owner_id={ownerGuid.Value:D}" : "") +
                             (resolvedSolutionUniqueName != null ? $", solution={resolvedSolutionUniqueName}" : "") +
                             ").";
                return DryRun(dryMsg, new UpsertChartResult
                {
                    Action = "create",
                    Entity = entityName,
                    Scope = isPersonal ? "personal" : null,
                    OwnerId = ownerGuid?.ToString(),
                    ChartName = chartName,
                    ChartType = chartType,
                    Category = groupByCol,
                    Legend = measures == null ? aggregateCol : null,
                    AggregateType = measures == null ? aggregateType : null,
                    Measures = measures?.Select(m => m.ToResult()).ToList(),
                    Filter = conditions != null ? filterInput.Trim() : null,
                    DataDescription = hasRawDataDescription ? dataXml : null,
                    SolutionName = resolvedSolutionUniqueName,
                    Status = "not_executed",
                    NeedsConfirmation = false,
                    Validated = validate,
                    Published = false
                });
            }

            var table = isPersonal ? "userqueryvisualization" : "savedqueryvisualization";
            var idCol = isPersonal ? "userqueryvisualizationid" : "savedqueryvisualizationid";
            var chartRecord = new Entity(table)
            {
                ["name"] = chartName.Trim(),
                ["primaryentitytypecode"] = entityName,
                ["datadescription"] = dataXml,
                ["presentationdescription"] = presXml
            };
            if (!string.IsNullOrWhiteSpace(description)) chartRecord["description"] = description;
            if (isPersonal && ownerGuid.HasValue) chartRecord["ownerid"] = new EntityReference("systemuser", ownerGuid.Value);

            var newId = DataverseMutationExecutor.Create(_context, _orgService, chartRecord);

            string readBackDataXml = null;
            if (hasRawDataDescription)
                readBackDataXml = VerifyDataDescriptionReadBack(table, idCol, newId, dataXml, valWarnings);

            string solutionWarning = null;
            if (!isPersonal && !string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                solutionWarning = AddToSolution(newId, resolvedSolutionUniqueName);

            var published = !isPersonal && publish && PublishHelper.PublishEntity(_context, _orgService, entityName);

            var createdLabel = isPersonal ? "personal chart" : "chart";
            var text = $"Created {createdLabel} '{chartName.Trim()}' ({newId}) on '{entityName}': type={chartType}" +
                (hasRawDataDescription
                    ? $", custom datadescription ({measureAliases.Count} measure(s))"
                    : $", category={groupByCol}" +
                      (measures != null
                          ? $", measures=[{FormatMeasures(measures)}]"
                          : $", legend={aggregateCol}/{aggregateType}")) +
                (conditions != null ? $", filter=[{FormatConditions(conditions)}]" : "") +
                ".";
            if (!isPersonal && !string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                text += solutionWarning == null
                    ? $" Added to solution '{resolvedSolutionUniqueName}'."
                    : $" Not added to solution '{resolvedSolutionUniqueName}' (see solutionWarning).";
            if (!isPersonal && !published) text += PublishNote(publish);

            return Success(text, new UpsertChartResult
            {
                Action = "create",
                Entity = entityName,
                Scope = isPersonal ? "personal" : null,
                OwnerId = ownerGuid?.ToString(),
                ChartId = newId.ToString(),
                ChartName = chartName.Trim(),
                ChartType = chartType,
                Category = groupByCol,
                Legend = measures == null ? aggregateCol : null,
                AggregateType = measures == null ? aggregateType : null,
                Measures = measures?.Select(m => m.ToResult()).ToList(),
                Filter = conditions != null ? filterInput.Trim() : null,
                DataDescription = hasRawDataDescription ? readBackDataXml : null,
                SolutionName = resolvedSolutionUniqueName,
                SolutionWarning = solutionWarning,
                Status = !isPersonal && publish ? PublishHelper.Status(published, "created") : "created",
                NeedsConfirmation = false,
                DefaultsApplied = defaultsApplied.Count > 0 ? defaultsApplied : null,
                Validated = validate,
                ValidationWarnings = valWarnings.Count > 0 ? valWarnings : null,
                Published = published
            });
        }

        private CallToolResult HandleUpdate(
            string entityNameInput, string chartIdInput, string chartNameInput,
            string chartTypeInput, string groupByColInput, string aggregateColInput, string aggregateTypeInput,
            string measuresInput, string filterInput,
            string presXmlInput, string description, string solutionName,
            bool validate, bool publish,
            string secondaryGroupByColInput = "", string dateGroupingInput = "",
            int? topCount = null, int? bottomCount = null, string seriesColorsInput = "",
            bool isPersonal = false, Guid? ownerGuid = null, string dataXmlInput = "")
        {
            var hasRawDataDescription = !string.IsNullOrWhiteSpace(dataXmlInput);
            if (hasRawDataDescription)
            {
                var (conflictErr, conflictHint) = ChartDataDescriptionValidator.CheckConflictWithSpecParameters(
                    dataXmlInput, groupByColInput, aggregateColInput, aggregateTypeInput, measuresInput, filterInput,
                    secondaryGroupByColInput, dateGroupingInput, topCount, bottomCount);
                if (conflictErr != null) return Error(conflictErr, conflictHint);
            }

            var chartRecord = FindChart(entityNameInput, chartIdInput, chartNameInput, isPersonal, ownerGuid, out var error, out var errorHint);
            if (error != null) return Error(error, errorHint);

            var table = isPersonal ? "userqueryvisualization" : "savedqueryvisualization";
            var idCol = isPersonal ? "userqueryvisualizationid" : "savedqueryvisualizationid";
            var chartId = chartRecord.GetAttributeValue<Guid>(idCol);
            if (chartId == Guid.Empty) chartId = chartRecord.Id;
            var chartName = chartRecord.GetAttributeValue<string>("name");
            var primaryEntity = chartRecord.GetAttributeValue<string>("primaryentitytypecode");
            var ownerId = isPersonal ? (chartRecord.GetAttributeValue<EntityReference>("ownerid")?.Id.ToString() ?? ownerGuid?.ToString()) : null;

            var optionsResult = ParseChartOptions(secondaryGroupByColInput, dateGroupingInput, topCount, bottomCount, seriesColorsInput);
            if (optionsResult.Error != null) return Error(optionsResult.Error, optionsResult.Hint);
            var chartOptions = optionsResult.Options;

            List<ChartMeasure> measures = null;
            List<ChartFilterCondition> conditions = null;
            ValidatedDataDescription validatedRawData = null;

            if (hasRawDataDescription)
            {
                var resolvedRawDataXml = ResolveXmlInput(dataXmlInput);
                var (validatedData, rawDataErr, rawDataHint) = ChartDataDescriptionValidator.Validate(_orgService, resolvedRawDataXml, primaryEntity);
                if (rawDataErr != null) return Error(rawDataErr, rawDataHint);
                validatedRawData = validatedData;
            }
            else
            {
                var measuresResult = ParseMeasuresInput(measuresInput, aggregateColInput, aggregateTypeInput);
                if (measuresResult.Error != null) return Error(measuresResult.Error, measuresResult.Hint);
                measures = measuresResult.Measures;

                var filterResult = ParseFilter(filterInput);
                if (filterResult.Error != null) return Error(filterResult.Error, filterResult.Hint);
                conditions = filterResult.Conditions;
            }

            var currentDataXml = chartRecord.GetAttributeValue<string>("datadescription");
            var currentPresXml = chartRecord.GetAttributeValue<string>("presentationdescription");
            var currentDescription = chartRecord.GetAttributeValue<string>("description");

            var effectiveMeasureCount = validatedRawData != null
                ? validatedRawData.MeasureAliases.Count
                : (measures?.Count ?? 1);

            // Guard single-measure chart types: explicit chart_type wins; otherwise use the chart's current type.
            if (effectiveMeasureCount > 1)
            {
                var effectiveChartType = !string.IsNullOrWhiteSpace(chartTypeInput)
                    ? chartTypeInput.Trim()
                    : GetCurrentChartType(currentPresXml);
                if (effectiveChartType != null && SingleMeasureChartTypes.Contains(effectiveChartType))
                    return Error(
                        $"Chart type '{effectiveChartType}' supports a single measure; chart data has {effectiveMeasureCount} measure entries.",
                        "Use Column, Bar, Line, Area, Bubble, Radar or a Stacked* type for multi-series charts.");
            }

            var newDataXml = currentDataXml;
            string aggregateAlias = null;
            var shouldRebuildData =
                hasRawDataDescription ||
                !string.IsNullOrWhiteSpace(groupByColInput) ||
                !string.IsNullOrWhiteSpace(secondaryGroupByColInput) ||
                !string.IsNullOrWhiteSpace(dateGroupingInput) ||
                topCount.HasValue ||
                bottomCount.HasValue ||
                !string.IsNullOrWhiteSpace(aggregateColInput) ||
                !string.IsNullOrWhiteSpace(aggregateTypeInput) ||
                measures != null ||
                conditions != null;

            if (hasRawDataDescription)
            {
                newDataXml = validatedRawData.Xml;
                aggregateAlias = validatedRawData.MeasureAliases[0];
            }
            else if (shouldRebuildData)
            {
                var groupByCol = string.IsNullOrWhiteSpace(groupByColInput)
                    ? DefaultPieCategoryColumn
                    : groupByColInput.Trim().ToLowerInvariant();

                if (measures != null)
                {
                    var (multiXml, aliases, multiErr, multiErrHint) = BuildDataDescriptionMultiWithOptions(primaryEntity, groupByCol, measures, conditions, chartOptions);
                    if (multiErr != null) return Error(multiErr, multiErrHint);
                    newDataXml = multiXml;
                    aggregateAlias = aliases[0];
                }
                else
                {
                    var aggregateCol = string.IsNullOrWhiteSpace(aggregateColInput)
                        ? DefaultPieLegendColumn
                        : aggregateColInput.Trim().ToLowerInvariant();
                    var aggregateType = string.IsNullOrWhiteSpace(aggregateTypeInput)
                        ? DefaultPieAggregateType
                        : aggregateTypeInput.Trim().ToLowerInvariant();

                    var (derivedDataXml, alias, dataErr, dataErrHint) = BuildDataDescriptionFromEntityWithOptions(
                        primaryEntity, groupByCol, aggregateCol, aggregateType, conditions, chartOptions);
                    if (dataErr != null) return Error(dataErr, dataErrHint);
                    newDataXml = derivedDataXml;
                    aggregateAlias = alias;
                }
            }

            var newPresXml = currentPresXml;
            var hasSeriesColors = !string.IsNullOrWhiteSpace(chartOptions.PaletteCustomColors);
            var shouldUpdatePresentation = !string.IsNullOrWhiteSpace(chartTypeInput) || measures != null || !string.IsNullOrWhiteSpace(presXmlInput) || hasSeriesColors;
            if (!string.IsNullOrWhiteSpace(presXmlInput))
            {
                newPresXml = ResolveXmlInput(presXmlInput);
            }
            else if (!string.IsNullOrWhiteSpace(chartTypeInput))
            {
                if (measures != null)
                {
                    newPresXml = BuildPresentationDescriptionMultiWithOptions(chartTypeInput.Trim(), measures, chartOptions.PaletteCustomColors);
                }
                else if (validatedRawData != null && validatedRawData.MeasureAliases.Count > 1)
                {
                    var syntheticMeasures = validatedRawData.MeasureAliases.Select(a => new ChartMeasure { Alias = a }).ToList();
                    newPresXml = BuildPresentationDescriptionMultiWithOptions(chartTypeInput.Trim(), syntheticMeasures, chartOptions.PaletteCustomColors);
                }
                else
                {
                    newPresXml = BuildPresentationDescriptionWithOptions(chartTypeInput.Trim(), chartName, aggregateAlias, chartOptions.PaletteCustomColors);
                }
            }
            else if (measures != null)
            {
                // measures rebuilds datadescription with N series; rebuild presentation to match.
                // Keep the chart's current type when chart_type is omitted; fall back to Column.
                newPresXml = BuildPresentationDescriptionMultiWithOptions(
                    GetCurrentChartType(currentPresXml) ?? MultiMeasureDefaultChartType, measures, chartOptions.PaletteCustomColors);
            }
            else if (hasSeriesColors)
            {
                newPresXml = ApplyPaletteCustomColors(currentPresXml, chartOptions.PaletteCustomColors)
                    ?? BuildPresentationDescriptionWithOptions(GetCurrentChartType(currentPresXml) ?? MultiMeasureDefaultChartType, chartName, aggregateAlias, chartOptions.PaletteCustomColors);
            }

            var validateXml = validate && (shouldRebuildData || shouldUpdatePresentation);
            var (valErrors, valWarnings) = validateXml
                ? ValidateChartXmls(newDataXml, newPresXml)
                : (new List<string>(), new List<string>());

            if (valErrors.Count > 0)
                return Error(
                    $"Validation failed for chart '{chartName}' ({chartId}) ({valErrors.Count} error(s)). First: {valErrors[0]}",
                    $"Fix the chart_type/presentationdescription input — supported OOB chart types: {SupportedChartTypesList}. Set validate=false to skip checks.",
                    details: new { validationErrors = valErrors });

            string resolvedSolutionUniqueName = null;
            if (!isPersonal && !string.IsNullOrWhiteSpace(solutionName))
            {
                var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim());
                if (!solResult.IsSuccess)
                    return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                if (string.IsNullOrWhiteSpace(solResult.UniqueName))
                    return Error($"Solution '{solutionName}' resolved but unique name is null/empty.", "Pick another solution via inspect_metadata(resource='solution_components'), or omit solution_name.");
                resolvedSolutionUniqueName = solResult.UniqueName;
            }

            if (_options.DryRun)
                return DryRun($"Would UPDATE {(isPersonal ? "personal " : "")}chart '{chartName}' ({chartId}).", new UpsertChartResult
                {
                    Action = "update",
                    Entity = primaryEntity,
                    Scope = isPersonal ? "personal" : null,
                    OwnerId = ownerId,
                    ChartId = chartId.ToString(),
                    ChartName = chartName,
                    Measures = measures?.Select(m => m.ToResult()).ToList(),
                    Filter = conditions != null ? filterInput.Trim() : null,
                    DataDescription = hasRawDataDescription ? newDataXml : null,
                    SolutionName = resolvedSolutionUniqueName,
                    Status = "not_executed",
                    Validated = validateXml,
                    Published = false
                });

            // Backup only when actually mutating
            var backupPath = SaveBackup(primaryEntity, chartId, chartName, currentDataXml, currentPresXml, currentDescription,
                action: "update", scope: isPersonal ? "personal" : null, ownerId: ownerId);

            var updateRecord = new Entity(table, chartId);
            if (shouldRebuildData) updateRecord["datadescription"] = newDataXml;
            if (shouldUpdatePresentation) updateRecord["presentationdescription"] = newPresXml;
            if (!string.IsNullOrEmpty(description)) updateRecord["description"] = description;

            if (updateRecord.Attributes.Count > 0)
                DataverseMutationExecutor.Update(_context, _orgService, updateRecord);

            string readBackDataXml = null;
            if (hasRawDataDescription)
                readBackDataXml = VerifyDataDescriptionReadBack(table, idCol, chartId, newDataXml, valWarnings);

            string solutionWarning = null;
            if (!isPersonal && !string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                solutionWarning = AddToSolution(chartId, resolvedSolutionUniqueName);

            bool published = !isPersonal && publish && PublishHelper.PublishEntity(_context, _orgService, primaryEntity);

            var text = $"Updated {(isPersonal ? "personal " : "")}chart '{chartName}' ({chartId}) on '{primaryEntity}'. Backup saved.";
            if (!isPersonal && !string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                text += solutionWarning == null
                    ? $" Added to solution '{resolvedSolutionUniqueName}'."
                    : $" Not added to solution '{resolvedSolutionUniqueName}' (see solutionWarning).";
            if (!isPersonal && !published) text += PublishNote(publish);

            return Success(text, new UpsertChartResult
            {
                Action = "update",
                Entity = primaryEntity,
                Scope = isPersonal ? "personal" : null,
                OwnerId = ownerId,
                ChartId = chartId.ToString(),
                ChartName = chartName,
                Measures = measures?.Select(m => m.ToResult()).ToList(),
                Filter = conditions != null ? filterInput.Trim() : null,
                DataDescription = hasRawDataDescription ? readBackDataXml : null,
                SolutionName = resolvedSolutionUniqueName,
                SolutionWarning = solutionWarning,
                Status = !isPersonal && publish ? PublishHelper.Status(published, "updated") : "updated",
                Validated = validateXml,
                ValidationWarnings = valWarnings.Count > 0 ? valWarnings : null,
                BackupPath = backupPath,
                Published = published
            });
        }

        private CallToolResult HandleRename(string entityNameInput, string chartIdInput, string chartNameInput, string solutionName, bool publish, bool isPersonal = false, Guid? ownerGuid = null)
        {
            if (string.IsNullOrWhiteSpace(chartNameInput))
                return Error("chart_name is required when action='rename'.", "Pass chart_name with the new name to set.");

            var chartRecord = FindChart(entityNameInput, chartIdInput, null, isPersonal, ownerGuid, out var error, out var errorHint);
            if (error != null) return Error(error, errorHint);

            var table = isPersonal ? "userqueryvisualization" : "savedqueryvisualization";
            var idCol = isPersonal ? "userqueryvisualizationid" : "savedqueryvisualizationid";
            var chartId = chartRecord.GetAttributeValue<Guid>(idCol);
            if (chartId == Guid.Empty) chartId = chartRecord.Id;
            var primaryEntity = chartRecord.GetAttributeValue<string>("primaryentitytypecode");
            var oldName = chartRecord.GetAttributeValue<string>("name") ?? "";
            var ownerId = isPersonal ? (chartRecord.GetAttributeValue<EntityReference>("ownerid")?.Id.ToString() ?? ownerGuid?.ToString()) : null;

            if (_options.DryRun)
                return DryRun($"Would RENAME {(isPersonal ? "personal " : "")}chart {chartId} to '{chartNameInput}'.", new UpsertChartResult
                {
                    Action = "rename",
                    Entity = primaryEntity,
                    Scope = isPersonal ? "personal" : null,
                    OwnerId = ownerId,
                    ChartId = chartId.ToString(),
                    ChartName = chartNameInput.Trim(),
                    Status = "not_executed",
                    Published = false
                });

            var backupPath = SaveBackup(
                primaryEntity,
                chartId,
                oldName,
                chartRecord.GetAttributeValue<string>("datadescription"),
                chartRecord.GetAttributeValue<string>("presentationdescription"),
                chartRecord.GetAttributeValue<string>("description"),
                action: "rename",
                scope: isPersonal ? "personal" : null,
                ownerId: ownerId);

            var updateRecord = new Entity(table, chartId)
            {
                ["name"] = chartNameInput.Trim()
            };
            DataverseMutationExecutor.Update(_context, _orgService, updateRecord);

            string solutionWarning = null;
            if (!isPersonal && !string.IsNullOrWhiteSpace(solutionName))
                solutionWarning = AddToSolution(chartId, solutionName.Trim());

            bool published = !isPersonal && publish && PublishHelper.PublishEntity(_context, _orgService, primaryEntity);

            var text = $"Renamed {(isPersonal ? "personal " : "")}chart {chartId} to '{chartNameInput.Trim()}'. Backup saved.";
            if (!isPersonal && solutionWarning != null)
                text += $" Not added to solution '{solutionName.Trim()}' (see solutionWarning).";
            if (!isPersonal && !published) text += PublishNote(publish);

            return Success(text, new UpsertChartResult
            {
                Action = "rename",
                Entity = primaryEntity,
                Scope = isPersonal ? "personal" : null,
                OwnerId = ownerId,
                ChartId = chartId.ToString(),
                ChartName = chartNameInput.Trim(),
                SolutionName = !isPersonal && !string.IsNullOrWhiteSpace(solutionName) ? solutionName.Trim() : null,
                SolutionWarning = solutionWarning,
                Status = !isPersonal && publish ? PublishHelper.Status(published, "renamed") : "renamed",
                BackupPath = backupPath,
                Published = published
            });
        }

        private CallToolResult HandleSetDefault(string entityNameInput, string chartIdInput, string chartNameInput, bool publish)
        {
            var chartRecord = FindChart(entityNameInput, chartIdInput, chartNameInput, isPersonal: false, ownerGuid: null, out var error, out var errorHint);
            if (error != null) return Error(error, errorHint);

            var chartId = chartRecord.GetAttributeValue<Guid>("savedqueryvisualizationid");
            var chartName = chartRecord.GetAttributeValue<string>("name");
            var primaryEntity = chartRecord.GetAttributeValue<string>("primaryentitytypecode");

            if (_options.DryRun)
                return DryRun($"Would SET chart '{chartName}' ({chartId}) as DEFAULT for entity '{primaryEntity}'.", new UpsertChartResult
                {
                    Action = "set_default",
                    Entity = primaryEntity,
                    ChartId = chartId.ToString(),
                    ChartName = chartName,
                    Status = "not_executed",
                    Published = false
                });

            var query = new QueryExpression("savedqueryvisualization")
            {
                ColumnSet = new ColumnSet("savedqueryvisualizationid", "isdefault")
            };
            query.Criteria.AddCondition("primaryentitytypecode", ConditionOperator.Equal, primaryEntity);
            query.Criteria.AddCondition("isdefault", ConditionOperator.Equal, true);

            var existingDefaults = DraftReader.Read(_orgService, query);
            foreach (var existing in existingDefaults.Entities)
            {
                if (existing.Id == chartId) continue;
                DataverseMutationExecutor.Update(_context, _orgService, new Entity("savedqueryvisualization", existing.Id) { ["isdefault"] = false });
            }

            DataverseMutationExecutor.Update(_context, _orgService, new Entity("savedqueryvisualization", chartId) { ["isdefault"] = true });

            bool published = publish && PublishHelper.PublishEntity(_context, _orgService, primaryEntity);

            var text = $"Set chart '{chartName}' ({chartId}) as default for '{primaryEntity}'.";
            if (!published) text += PublishNote(publish);

            return Success(text, new UpsertChartResult
            {
                Action = "set_default",
                Entity = primaryEntity,
                ChartId = chartId.ToString(),
                ChartName = chartName,
                Status = publish ? PublishHelper.Status(published, "default_set") : "default_set",
                Published = published
            });
        }

        private async Task<CallToolResult> HandleDeleteAsync(McpServer server, string entityNameInput, string chartIdInput, bool publish, bool isPersonal = false, Guid? ownerGuid = null)
        {
            if (isPersonal)
                return await HandlePersonalDeleteAsync(server, entityNameInput, chartIdInput, ownerGuid).ConfigureAwait(false);

            if (!Guid.TryParse(chartIdInput, out var chartId) || chartId == Guid.Empty)
                return Error("A valid System Chart GUID is required for action='delete'.",
                    "Use manage_ui(resource='chart', action='list') to find the chart, then pass its GUID as id.");

            const string table = "savedqueryvisualization";
            var chart = DraftReader.ReadChart(_orgService, table, chartId, new ColumnSet("name", "primaryentitytypecode", "ismanaged",
                "isdefault", "canbedeleted", "description", "datadescription", "presentationdescription",
                "charttype", "type", "webresourceid", "enablecrosspartition", "introducedversion"));
            if (chart == null)
                return Error($"System Chart '{chartId:D}' was not found.");

            var isManaged = chart.GetAttributeValue<bool?>("ismanaged");
            if (isManaged == true)
                return Error($"Managed System Chart '{chartId:D}' cannot be deleted.");
            if (isManaged == null)
                return Error($"Could not verify that System Chart '{chartId:D}' is unmanaged. Deletion blocked.");

            var isDefault = chart.GetAttributeValue<bool?>("isdefault");
            if (isDefault == true)
                return Error($"The default System Chart '{chartId:D}' cannot be deleted.",
                    "Use manage_ui(resource='chart', action='set_default') to choose another default chart first.");
            if (isDefault == null || chart.GetAttributeValue<BooleanManagedProperty>("canbedeleted")?.Value != true)
                return Error($"System Chart '{chartId:D}' is protected or could not be verified as deletable.");

            var entityName = chart.GetAttributeValue<string>("primaryentitytypecode");
            if (string.IsNullOrWhiteSpace(entityName) || !Regex.IsMatch(entityName, @"\A[a-zA-Z0-9_]+\z"))
                return Error($"Could not verify the table for System Chart '{chartId:D}'. Deletion blocked.");
            if (!string.IsNullOrWhiteSpace(entityNameInput) &&
                !string.Equals(ResolveEntityLogicalName(entityNameInput), entityName, StringComparison.OrdinalIgnoreCase))
                return Error($"System Chart '{chartId:D}' belongs to table '{entityName}'.",
                    "Pass the chart's table in entity_name or omit it to select by GUID.");

            var dependencies = DependencyInspector.RetrieveForDelete(_orgService, ChartComponentType, chartId);
            if (dependencies.Entities.Count != 0 || dependencies.MoreRecords)
                return Error($"System Chart '{chartId:D}' has deletion dependencies or the dependency result is incomplete.",
                    "Use inspect_metadata(resource='dependencies') with component_type=59 and mode='for_delete' to review blockers.",
                    new
                    {
                        chartId,
                        count = dependencies.Entities.Count,
                        hasMore = dependencies.MoreRecords,
                        dependencies = dependencies.Entities.Select(DependencyInspector.Describe).ToArray()
                    });

            var result = new UpsertChartResult
            {
                Action = "delete",
                Entity = entityName,
                ChartId = chartId.ToString(),
                ChartName = chart.GetAttributeValue<string>("name"),
                IsDefault = false
            };
            var label = $"System Chart '{result.ChartName ?? result.ChartId}' ({chartId:D})";
            if (_options.DryRun)
            {
                result.Status = "not_executed";
                var publishPlan = publish ? $" and publish table '{entityName}'" : "";
                return DryRun($"Would back up and delete {label}{publishPlan}. No deletion blockers found.", result);
            }

            _context.AssertMutationAllowed($"Delete {table} {chartId:D}");
            var askUser = AskUser ?? InteractiveConfirmation.FormHandler(server);
            var envName = string.IsNullOrWhiteSpace(_envFolder) ? "default" : _envFolder;
            result.Status = "not_confirmed";
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser, _context.ElicitationPolicy,
                $"Delete System Chart \"{result.ChartName ?? result.ChartId}\" on \"{entityName}\" in {envName}?\n" +
                "Affects all users. Backup saved automatically.",
                "confirmDeleteSystemChart",
                "Yes, delete System Chart",
                $"Deleting {label}",
                cancelledResult: result).ConfigureAwait(false);
            if (blocked != null) return blocked;

            var reporter = McpProgressContext.Current;
            await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 20, $"Backing up {label}...").ConfigureAwait(false);
            _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server).ConfigureAwait(false);
            result.BackupPath = SaveBackup(entityName, chartId, result.ChartName, chart.GetAttributeValue<string>("datadescription"),
                chart.GetAttributeValue<string>("presentationdescription"), chart.GetAttributeValue<string>("description"), chart, "delete");

            await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 50, $"Deleting {label}...").ConfigureAwait(false);
            try
            {
                using (reporter.StartHeartbeat($"Deleting {label}", 55, 100))
                {
                    DataverseMutationExecutor.Delete(_context, _orgService, table, chartId);
                }
            }
            catch (Exception)
            {
                result.Status = "delete_unconfirmed";
                return Error($"Dataverse did not confirm deletion of {label}.",
                    "The backup was saved. Check whether the chart still exists before retrying.", result);
            }

            if (publish)
                await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 80, $"Publishing table '{entityName}'...").ConfigureAwait(false);
            result.Published = publish && PublishHelper.PublishEntity(_context, _orgService, entityName);
            result.Status = publish && !result.Published ? "deleted_publish_failed" : "deleted";
            await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted {label}.").ConfigureAwait(false);
            var message = $"Deleted {label}. Backup saved to '{result.BackupPath}'.";
            if (result.Status == "deleted_publish_failed")
                return Partial($"{message} Publishing failed. Retry with manage_admin(resource='publish', target='{entityName}').", result);
            return Success(result.Published ? $"{message} Published table '{entityName}'." : message, result);
        }

        private async Task<CallToolResult> HandlePersonalDeleteAsync(McpServer server, string entityNameInput, string chartIdInput, Guid? ownerGuid)
        {
            if (!Guid.TryParse(chartIdInput, out var chartId) || chartId == Guid.Empty)
                return Error("A valid Personal Chart GUID is required for action='delete' with scope='personal'.",
                    "Use manage_ui(resource='chart', action='list', payload={'scope':'personal'}) to find the chart, then pass its GUID as id.");

            const string table = "userqueryvisualization";
            var chart = DraftReader.ReadChart(_orgService, table, chartId, new ColumnSet(
                "userqueryvisualizationid", "name", "primaryentitytypecode", "description", "datadescription", "presentationdescription", "ownerid"));
            if (chart == null)
                return Error($"Personal Chart '{chartId:D}' was not found in userqueryvisualization.",
                    "Verify the chart GUID with manage_ui(resource='chart', action='list', payload={'scope':'personal'}).");

            var actualOwnerRef = chart.GetAttributeValue<EntityReference>("ownerid");
            if (ownerGuid.HasValue && (actualOwnerRef == null || actualOwnerRef.Id != ownerGuid.Value))
                return Error($"Personal Chart '{chartId:D}' is owned by '{actualOwnerRef?.Id.ToString("D") ?? "unknown"}', which does not match owner_id '{ownerGuid.Value:D}'.",
                    "Pass the matching owner_id or omit owner_id.");

            var entityName = chart.GetAttributeValue<string>("primaryentitytypecode");
            if (string.IsNullOrWhiteSpace(entityName) || !Regex.IsMatch(entityName, @"\A[a-zA-Z0-9_]+\z"))
                return Error($"Could not verify the table for Personal Chart '{chartId:D}'. Deletion blocked.");
            if (!string.IsNullOrWhiteSpace(entityNameInput) &&
                !string.Equals(ResolveEntityLogicalName(entityNameInput), entityName, StringComparison.OrdinalIgnoreCase))
                return Error($"Personal Chart '{chartId:D}' belongs to table '{entityName}'.",
                    "Pass the chart's table in entity_name or omit it to select by GUID.");

            var ownerIdStr = actualOwnerRef?.Id.ToString() ?? ownerGuid?.ToString();
            var result = new UpsertChartResult
            {
                Action = "delete",
                Entity = entityName,
                Scope = "personal",
                OwnerId = ownerIdStr,
                ChartId = chartId.ToString(),
                ChartName = chart.GetAttributeValue<string>("name")
            };
            var label = $"Personal Chart '{result.ChartName ?? result.ChartId}' ({chartId:D})";
            if (_options.DryRun)
            {
                result.Status = "not_executed";
                return DryRun($"Would back up and delete {label} from userqueryvisualization.", result);
            }

            _context.AssertMutationAllowed($"Delete {table} {chartId:D}");
            var askUser = AskUser ?? InteractiveConfirmation.FormHandler(server);
            var envName = string.IsNullOrWhiteSpace(_envFolder) ? "default" : _envFolder;
            result.Status = "not_confirmed";
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser, _context.ElicitationPolicy,
                $"Delete Personal Chart \"{result.ChartName ?? result.ChartId}\" on \"{entityName}\" in {envName}?\n" +
                "Backup saved automatically.",
                "confirmDeletePersonalChart",
                "Yes, delete Personal Chart",
                $"Deleting {label}",
                cancelledResult: result).ConfigureAwait(false);
            if (blocked != null) return blocked;

            var reporter = McpProgressContext.Current;
            await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 25, $"Backing up {label}...").ConfigureAwait(false);
            _workspaceFolder = await WorkspaceFolderHelper.GetAsync(server).ConfigureAwait(false);
            result.BackupPath = SaveBackup(entityName, chartId, result.ChartName,
                chart.GetAttributeValue<string>("datadescription"),
                chart.GetAttributeValue<string>("presentationdescription"),
                chart.GetAttributeValue<string>("description"),
                chartForDeletion: null,
                action: "delete",
                scope: "personal",
                ownerId: ownerIdStr);

            await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 60, $"Deleting {label}...").ConfigureAwait(false);
            try
            {
                using (reporter.StartHeartbeat($"Deleting {label}", 65, 100))
                {
                    DataverseMutationExecutor.Delete(_context, _orgService, table, chartId);
                }
            }
            catch (Exception)
            {
                result.Status = "delete_unconfirmed";
                return Error($"Dataverse did not confirm deletion of {label}.",
                    "The backup was saved. Check whether the personal chart still exists before retrying.", result);
            }

            result.Published = false;
            result.Status = "deleted";
            await DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted {label}.").ConfigureAwait(false);
            return Success($"Deleted {label}. Backup saved to '{result.BackupPath}'.", result);
        }

        private CallToolResult HandleUndo(string chartIdInput, string backupPathInput, string solutionName, bool publish, bool isPersonal = false, Guid? ownerGuid = null)
        {
            if (string.IsNullOrWhiteSpace(backupPathInput))
                return Error("payload.backup_path is required when action='undo'.", "Pass the .chart.json backup path via payload.backup_path.");

            var currentHost = McpUndoPipeline.ResolveHost(_orgService, _environmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                _workspaceFolder,
                expectedResource: "chart",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".chart.json");
            if (loadError != null)
                return loadError;

            var resolvedBackupPath = loaded.ResolvedPath;
            var backupData = loaded.Envelope.Data.Deserialize<ChartBackup>(McpUndoPipeline.EnvelopeJsonOptions);

            if (backupData == null || !Guid.TryParse(backupData.ChartId, out var chartId) || chartId == Guid.Empty)
                return Error("Backup file does not contain valid chart data.", "Use a .chart.json backup file written by manage_ui(resource='chart').");

            var backupIsPersonal = string.Equals(backupData.Scope, "personal", StringComparison.OrdinalIgnoreCase);
            if (isPersonal && !backupIsPersonal)
                return Error("Backup file is for a system chart (savedqueryvisualization), not a personal chart (userqueryvisualization).",
                    "Omit scope or pass scope='system' to restore a system chart backup.");
            if (!isPersonal && backupIsPersonal)
                return Error("Backup file is for a personal chart (userqueryvisualization). Pass scope='personal' to restore it.",
                    "Call undo with scope='personal' to restore a personal chart backup.");

            if (isPersonal && ownerGuid.HasValue && !string.IsNullOrWhiteSpace(backupData.OwnerId))
            {
                if (!Guid.TryParse(backupData.OwnerId, out var backupOwnerGuid) || backupOwnerGuid != ownerGuid.Value)
                    return Error($"Backup owner '{backupData.OwnerId}' does not match owner_id '{ownerGuid.Value:D}'.",
                        "Pass the matching owner_id or omit owner_id.");
            }

            if (!string.IsNullOrWhiteSpace(chartIdInput))
            {
                if (!Guid.TryParse(chartIdInput.Trim(), out var parsedChartId) || parsedChartId != chartId)
                    return Error($"Backup chart ID '{chartId}' does not match chart_id '{chartIdInput.Trim()}'.",
                        "Use the backupPath for the chart you want to restore.");
            }

            if (backupData.Description.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
                return Error("Backup file does not contain valid chart data.", "Use a .chart.json backup file written by manage_ui(resource='chart').");

            var table = isPersonal ? "userqueryvisualization" : "savedqueryvisualization";
            var idCol = isPersonal ? "userqueryvisualizationid" : "savedqueryvisualizationid";
            var existingQuery = new QueryExpression(table)
            {
                ColumnSet = isPersonal
                    ? new ColumnSet(idCol, "name", "primaryentitytypecode", "datadescription", "presentationdescription", "description", "ownerid")
                    : new ColumnSet(idCol, "name", "primaryentitytypecode", "datadescription", "presentationdescription", "description"),
                TopCount = 1
            };
            existingQuery.Criteria.AddCondition(idCol, ConditionOperator.Equal, chartId);
            var existingChart = DraftReader.Read(_orgService, existingQuery).Entities.FirstOrDefault();

            if (isPersonal && existingChart != null && ownerGuid.HasValue)
            {
                var existingOwner = existingChart.GetAttributeValue<EntityReference>("ownerid");
                if (existingOwner == null || existingOwner.Id != ownerGuid.Value)
                    return Error($"Personal chart '{chartId:D}' is owned by '{existingOwner?.Id.ToString("D") ?? "unknown"}', which does not match owner_id '{ownerGuid.Value:D}'.",
                        "Pass the matching owner_id or omit owner_id.");
            }

            var resolvedOwnerId = isPersonal
                ? (existingChart?.GetAttributeValue<EntityReference>("ownerid")?.Id.ToString()
                   ?? (!string.IsNullOrWhiteSpace(backupData.OwnerId) ? backupData.OwnerId : ownerGuid?.ToString()))
                : null;

            if (_options.DryRun)
                return DryRun($"Would UNDO {(isPersonal ? "personal " : "")}chart {chartId} using backup from '{resolvedBackupPath}'.", new UpsertChartResult
                {
                    Action = "undo",
                    Entity = backupData.Entity,
                    Scope = isPersonal ? "personal" : null,
                    OwnerId = resolvedOwnerId,
                    ChartId = chartId.ToString(),
                    ChartName = backupData.ChartName,
                    Status = "not_executed",
                    RestoredFromBackup = resolvedBackupPath,
                    Published = false
                });

            string preUndoBackupPath = null;
            Guid effectiveChartId = chartId;
            List<string> warnings = null;

            if (existingChart != null)
            {
                var currentEntity = existingChart.GetAttributeValue<string>("primaryentitytypecode") ?? backupData.Entity;
                preUndoBackupPath = SaveBackup(
                    currentEntity,
                    chartId,
                    existingChart.GetAttributeValue<string>("name"),
                    existingChart.GetAttributeValue<string>("datadescription"),
                    existingChart.GetAttributeValue<string>("presentationdescription"),
                    existingChart.GetAttributeValue<string>("description"),
                    action: "pre_undo",
                    scope: isPersonal ? "personal" : null,
                    ownerId: resolvedOwnerId);

                var updateRecord = new Entity(table, chartId);
                if (!string.IsNullOrWhiteSpace(backupData.ChartName)) updateRecord["name"] = backupData.ChartName;
                if (backupData.DataDescription != null) updateRecord["datadescription"] = backupData.DataDescription;
                if (backupData.PresentationDescription != null) updateRecord["presentationdescription"] = backupData.PresentationDescription;
                if (backupData.Description.ValueKind != JsonValueKind.Undefined) updateRecord["description"] = backupData.Description.GetString();

                DataverseMutationExecutor.Update(_context, _orgService, updateRecord);
            }
            else
            {
                var createRecord = new Entity(table)
                {
                    ["name"] = string.IsNullOrWhiteSpace(backupData.ChartName) ? "Restored Chart" : backupData.ChartName
                };
                if (!string.IsNullOrWhiteSpace(backupData.Entity)) createRecord["primaryentitytypecode"] = backupData.Entity;
                if (backupData.DataDescription != null) createRecord["datadescription"] = backupData.DataDescription;
                if (backupData.PresentationDescription != null) createRecord["presentationdescription"] = backupData.PresentationDescription;
                if (backupData.Description.ValueKind != JsonValueKind.Undefined) createRecord["description"] = backupData.Description.GetString();

                if (isPersonal)
                {
                    if (Guid.TryParse(resolvedOwnerId, out var ownerToRestore) && ownerToRestore != Guid.Empty)
                        createRecord["ownerid"] = new EntityReference("systemuser", ownerToRestore);
                }
                else
                {
                    if (backupData.ChartTypeCode.HasValue) createRecord["charttype"] = new OptionSetValue(backupData.ChartTypeCode.Value);
                    if (backupData.VisualizationTypeCode.HasValue) createRecord["type"] = new OptionSetValue(backupData.VisualizationTypeCode.Value);
                    if (backupData.WebResourceId.HasValue) createRecord["webresourceid"] = new EntityReference("webresource", backupData.WebResourceId.Value);
                    if (backupData.EnableCrossPartition.HasValue) createRecord["enablecrosspartition"] = backupData.EnableCrossPartition.Value;
                    if (!string.IsNullOrWhiteSpace(backupData.IntroducedVersion)) createRecord["introducedversion"] = backupData.IntroducedVersion;
                }

                effectiveChartId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                    _context, _orgService, createRecord, chartId, out _, out var fallbackWarning);
                if (fallbackWarning != null)
                    warnings = new List<string> { fallbackWarning };
            }

            string solutionWarning = null;
            if (!isPersonal && !string.IsNullOrWhiteSpace(solutionName))
                solutionWarning = AddToSolution(effectiveChartId, solutionName.Trim());

            bool published = !isPersonal && publish && !string.IsNullOrEmpty(backupData.Entity)
                && PublishHelper.PublishEntity(_context, _orgService, backupData.Entity);

            var chartKindLabel = isPersonal ? "personal chart" : "chart";
            var text = existingChart != null
                ? $"Restored {chartKindLabel} {effectiveChartId} from backup '{resolvedBackupPath}'."
                : $"Restored {chartKindLabel} {effectiveChartId} (re-created deleted {chartKindLabel}) from backup '{resolvedBackupPath}'.";
            if (!isPersonal && solutionWarning != null)
                text += $" Not added to solution '{solutionName.Trim()}' (see solutionWarning).";
            if (!isPersonal && !published) text += " Not published.";

            return Success(text, new UpsertChartResult
            {
                Action = "undo",
                Entity = string.IsNullOrWhiteSpace(backupData.Entity) ? null : backupData.Entity,
                Scope = isPersonal ? "personal" : null,
                OwnerId = resolvedOwnerId,
                ChartId = effectiveChartId.ToString(),
                ChartName = backupData.ChartName,
                SolutionName = !isPersonal && !string.IsNullOrWhiteSpace(solutionName) ? solutionName.Trim() : null,
                SolutionWarning = solutionWarning,
                Status = "restored",
                BackupPath = preUndoBackupPath,
                RestoredFromBackup = resolvedBackupPath,
                ValidationWarnings = warnings,
                Published = published
            });
        }

        // ── Entity-Based DataDescription Builder ───────────────────────────

        private sealed class ChartBuildOptions
        {
            public string SecondaryGroupByColumn;
            public string DateGrouping;
            public int? TopCount;
            public int? BottomCount;
            public string PaletteCustomColors;
        }

        private static (ChartBuildOptions Options, string Error, string Hint) ParseChartOptions(
            string secondaryGroupByColInput, string dateGroupingInput,
            int? topCount, int? bottomCount, string seriesColorsInput)
        {
            var opts = new ChartBuildOptions();

            if (!string.IsNullOrWhiteSpace(secondaryGroupByColInput))
            {
                var sec = secondaryGroupByColInput.Trim().ToLowerInvariant();
                if (!Regex.IsMatch(sec, @"^[a-z_][a-z0-9_]*$"))
                    return (null, $"secondary_group_by_column '{secondaryGroupByColInput}' is not a valid column logical name.",
                        "Use a lowercase column logical name (letters, digits, underscore).");
                opts.SecondaryGroupByColumn = sec;
            }

            if (!string.IsNullOrWhiteSpace(dateGroupingInput))
            {
                var dg = dateGroupingInput.Trim().ToLowerInvariant();
                if (!ValidDateGroupings.Contains(dg))
                    return (null, $"date_grouping '{dateGroupingInput}' is invalid.",
                        "Valid values: day, week, month, quarter, year.");
                opts.DateGrouping = dg;
            }

            if (topCount.HasValue && bottomCount.HasValue)
                return (null, "top_count and bottom_count are mutually exclusive.",
                    "Specify either top_count (descending) or bottom_count (ascending), not both.");
            if (topCount.HasValue && topCount.Value <= 0)
                return (null, "top_count must be an integer greater than 0.", "Pass a positive integer, e.g. top_count=10.");
            if (bottomCount.HasValue && bottomCount.Value <= 0)
                return (null, "bottom_count must be an integer greater than 0.", "Pass a positive integer, e.g. bottom_count=5.");
            opts.TopCount = topCount;
            opts.BottomCount = bottomCount;

            if (!string.IsNullOrWhiteSpace(seriesColorsInput))
            {
                var rgbList = new List<string>();
                foreach (var rawColor in seriesColorsInput.Split(';'))
                {
                    var token = rawColor.Trim();
                    if (token.Length == 0) continue;
                    var hex = token.StartsWith("#", StringComparison.Ordinal) ? token[1..] : token;
                    if (!Regex.IsMatch(hex, @"^[0-9A-Fa-f]{6}$"))
                        return (null, $"series_colors entry '{token}' is not a valid #RRGGBB hex color.",
                            "Pass #RRGGBB hex colors as an array or semicolon-separated string, e.g. [\"#1F77B4\", \"#FF7F0E\"].");
                    var r = Convert.ToInt32(hex.Substring(0, 2), 16);
                    var g = Convert.ToInt32(hex.Substring(2, 2), 16);
                    var b = Convert.ToInt32(hex.Substring(4, 2), 16);
                    rgbList.Add($"{r}, {g}, {b}");
                }
                if (rgbList.Count == 0)
                    return (null, "series_colors did not contain any valid #RRGGBB hex color.",
                        "Pass #RRGGBB hex colors as an array or semicolon-separated string, e.g. [\"#1F77B4\", \"#FF7F0E\"].");
                opts.PaletteCustomColors = string.Join("; ", rgbList);
            }

            return (opts, null, null);
        }

        private static (string Xml, string AggregateAlias, string Error, string Hint) BuildDataDescriptionFromEntity(
            string entityName, string groupByCol, string aggregateCol, string aggregateType,
            List<ChartFilterCondition> conditions = null) =>
            BuildDataDescriptionFromEntityWithOptions(entityName, groupByCol, aggregateCol, aggregateType, conditions, null);

        private static (string Xml, string AggregateAlias, string Error, string Hint) BuildDataDescriptionFromEntityWithOptions(
            string entityName, string groupByCol, string aggregateCol, string aggregateType,
            List<ChartFilterCondition> conditions, ChartBuildOptions options)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return (null, null, "entity logical name is required to build chart data specification.", "Pass entity_name (Display Name or logical name, e.g. 'Account' or 'account').");
            if (string.IsNullOrWhiteSpace(groupByCol))
                return (null, null, "category/group_by_column is required to build chart data specification.", "Pass group_by_column (see inspect_metadata(resource='tables') for column logical names).");
            if (string.IsNullOrWhiteSpace(aggregateCol))
                return (null, null, "legend/aggregate_column is required to build chart data specification.", "Pass aggregate_column (see inspect_metadata(resource='tables') for column logical names).");

            var targetEntity = entityName.Trim().ToLowerInvariant();
            var resolvedGroupBy = groupByCol.Trim().ToLowerInvariant();
            var resolvedAggregate = aggregateCol.Trim().ToLowerInvariant();
            var aggType = string.IsNullOrWhiteSpace(aggregateType)
                ? DefaultPieAggregateType
                : aggregateType.Trim().ToLowerInvariant();

            var hasSecondary = !string.IsNullOrWhiteSpace(options?.SecondaryGroupByColumn);
            if (hasSecondary && string.Equals(resolvedGroupBy, options.SecondaryGroupByColumn, StringComparison.OrdinalIgnoreCase))
                return (null, null, $"secondary_group_by_column '{options.SecondaryGroupByColumn}' must be different from group_by_column '{resolvedGroupBy}'.",
                    "Specify two distinct column logical names for primary and secondary grouping.");

            var aggregateAlias = hasSecondary ? "_CRMAutoGen_aggregate_column_Num_0" : "aggregate_column";
            var primaryGroupAlias = hasSecondary ? "_CRMAutoGen_groupby_column_Num_0" : "groupby_column";
            const string secondaryGroupAlias = "_CRMAutoGen_groupby_column_Num_13";
            var dateGroupingAttr = !string.IsNullOrWhiteSpace(options?.DateGrouping)
                ? $" dategrouping=\"{options.DateGrouping}\""
                : "";
            var countValue = options?.TopCount ?? options?.BottomCount;
            var countAttr = countValue.HasValue ? $" count=\"{countValue.Value}\"" : "";

            var sb = new StringBuilder();
            sb.Append("<datadefinition>");
            sb.Append("<fetchcollection>");
            sb.Append($"<fetch mapping=\"logical\" aggregate=\"true\"{countAttr}>");
            sb.Append($"<entity name=\"{targetEntity}\">");
            if (hasSecondary)
            {
                sb.Append($"<attribute groupby=\"true\" alias=\"{primaryGroupAlias}\" name=\"{resolvedGroupBy}\"{dateGroupingAttr} />");
                sb.Append($"<attribute groupby=\"true\" alias=\"{secondaryGroupAlias}\" name=\"{options.SecondaryGroupByColumn}\" />");
                sb.Append($"<attribute alias=\"{aggregateAlias}\" name=\"{resolvedAggregate}\" aggregate=\"{aggType}\" />");
            }
            else
            {
                sb.Append($"<attribute alias=\"{aggregateAlias}\" name=\"{resolvedAggregate}\" aggregate=\"{aggType}\" />");
                sb.Append($"<attribute groupby=\"true\" alias=\"{primaryGroupAlias}\" name=\"{resolvedGroupBy}\"{dateGroupingAttr} />");
            }
            var filterFragment = BuildFilterFragment(conditions);
            if (filterFragment != null) sb.Append(filterFragment);
            if (countValue.HasValue)
            {
                var descending = options.TopCount.HasValue ? "true" : "false";
                sb.Append($"<order alias=\"{aggregateAlias}\" descending=\"{descending}\" />");
            }
            sb.Append("</entity>");
            sb.Append("</fetch>");
            sb.Append("</fetchcollection>");
            sb.Append("<categorycollection>");
            sb.Append(hasSecondary ? $"<category alias=\"{primaryGroupAlias}\">" : "<category>");
            sb.Append("<measurecollection>");
            sb.Append($"<measure alias=\"{aggregateAlias}\" />");
            sb.Append("</measurecollection>");
            sb.Append("</category>");
            sb.Append("</categorycollection>");
            sb.Append("</datadefinition>");

            return (sb.ToString(), aggregateAlias, null, null);
        }

        /// <summary>
        /// Multi-measure variant: N aggregate attributes (aliases aggregate_column_1..N) +
        /// one (or two) groupby attributes, and N &lt;measurecollection&gt; siblings like OOB multi-measure charts
        /// (series binding is positional).
        /// </summary>
        private static (string Xml, List<string> Aliases, string Error, string Hint) BuildDataDescriptionMulti(
            string entityName, string groupByCol, List<ChartMeasure> measures, List<ChartFilterCondition> conditions) =>
            BuildDataDescriptionMultiWithOptions(entityName, groupByCol, measures, conditions, null);

        private static (string Xml, List<string> Aliases, string Error, string Hint) BuildDataDescriptionMultiWithOptions(
            string entityName, string groupByCol, List<ChartMeasure> measures, List<ChartFilterCondition> conditions,
            ChartBuildOptions options)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return (null, null, "entity logical name is required to build chart data specification.", "Pass entity_name (Display Name or logical name, e.g. 'Account' or 'account').");
            if (string.IsNullOrWhiteSpace(groupByCol))
                return (null, null, "category/group_by_column is required to build chart data specification.", "Pass group_by_column (see inspect_metadata(resource='tables') for column logical names).");

            var targetEntity = entityName.Trim().ToLowerInvariant();
            var resolvedGroupBy = groupByCol.Trim().ToLowerInvariant();
            var aliases = measures.Select(m => m.Alias).ToList();
            var hasSecondary = !string.IsNullOrWhiteSpace(options?.SecondaryGroupByColumn);
            if (hasSecondary && string.Equals(resolvedGroupBy, options.SecondaryGroupByColumn, StringComparison.OrdinalIgnoreCase))
                return (null, null, $"secondary_group_by_column '{options.SecondaryGroupByColumn}' must be different from group_by_column '{resolvedGroupBy}'.",
                    "Specify two distinct column logical names for primary and secondary grouping.");

            var primaryGroupAlias = hasSecondary ? "_CRMAutoGen_groupby_column_Num_0" : "groupby_column";
            const string secondaryGroupAlias = "_CRMAutoGen_groupby_column_Num_13";
            var dateGroupingAttr = !string.IsNullOrWhiteSpace(options?.DateGrouping)
                ? $" dategrouping=\"{options.DateGrouping}\""
                : "";
            var countValue = options?.TopCount ?? options?.BottomCount;
            var countAttr = countValue.HasValue ? $" count=\"{countValue.Value}\"" : "";

            var sb = new StringBuilder();
            sb.Append("<datadefinition>");
            sb.Append("<fetchcollection>");
            sb.Append($"<fetch mapping=\"logical\" aggregate=\"true\"{countAttr}>");
            sb.Append($"<entity name=\"{targetEntity}\">");
            foreach (var m in measures)
                sb.Append($"<attribute alias=\"{m.Alias}\" name=\"{m.Column}\" aggregate=\"{m.AggregateType}\" />");
            sb.Append($"<attribute groupby=\"true\" alias=\"{primaryGroupAlias}\" name=\"{resolvedGroupBy}\"{dateGroupingAttr} />");
            if (hasSecondary)
                sb.Append($"<attribute groupby=\"true\" alias=\"{secondaryGroupAlias}\" name=\"{options.SecondaryGroupByColumn}\" />");
            var filterFragment = BuildFilterFragment(conditions);
            if (filterFragment != null) sb.Append(filterFragment);
            if (countValue.HasValue && aliases.Count > 0)
            {
                var descending = options.TopCount.HasValue ? "true" : "false";
                sb.Append($"<order alias=\"{aliases[0]}\" descending=\"{descending}\" />");
            }
            sb.Append("</entity>");
            sb.Append("</fetch>");
            sb.Append("</fetchcollection>");
            sb.Append("<categorycollection>");
            sb.Append(hasSecondary ? $"<category alias=\"{primaryGroupAlias}\">" : "<category>");
            foreach (var alias in aliases)
            {
                sb.Append("<measurecollection>");
                sb.Append($"<measure alias=\"{alias}\" />");
                sb.Append("</measurecollection>");
            }
            sb.Append("</category>");
            sb.Append("</categorycollection>");
            sb.Append("</datadefinition>");

            return (sb.ToString(), aliases, null, null);
        }

        // ── measures / filter parsing ──────────────────────────────────────

        private sealed class ChartMeasure
        {
            public string Column;
            public string AggregateType;
            public string Label;
            public string ChartType;
            public string Alias;

            public ChartMeasureResult ToResult() => new ChartMeasureResult
            {
                Column = Column,
                AggregateType = AggregateType,
                Label = Label
            };
        }

        private sealed class ChartFilterCondition
        {
            public string Field;
            public string Operator;
            public string Value;
            public List<string> Values;

            public string ToDisplay()
            {
                if (Operator == "null" || Operator == "not-null") return $"{Field} {Operator}";
                if (Operator == "in") return $"{Field} in ({string.Join(",", Values)})";
                var symbol = Operator switch
                {
                    "eq" => "=",
                    "ne" => "!=",
                    "gt" => ">",
                    "ge" => ">=",
                    "lt" => "<",
                    "le" => "<=",
                    _ => Operator
                };
                return $"{Field}{symbol}{Value}";
            }
        }

        private static (List<ChartMeasure> Measures, string Error, string Hint) ParseMeasuresInput(
            string measuresInput, string aggregateColInput, string aggregateTypeInput)
        {
            if (string.IsNullOrWhiteSpace(measuresInput)) return (null, null, null);

            if (!string.IsNullOrWhiteSpace(aggregateColInput))
                return (null, "measures cannot be combined with aggregate_column — ambiguous.", "Use either measures (multi-series) or aggregate_column/aggregate_type (single-series).");
            if (!string.IsNullOrWhiteSpace(aggregateTypeInput) &&
                !aggregateTypeInput.Trim().Equals(DefaultPieAggregateType, StringComparison.OrdinalIgnoreCase))
                return (null, "measures cannot be combined with aggregate_type — ambiguous.", "Put the aggregate type inside each measures segment instead.");

            return ParseMeasures(measuresInput);
        }

        private static (List<ChartMeasure> Measures, string Error, string Hint) ParseMeasures(string input)
        {
            var measures = new List<ChartMeasure>();
            foreach (var rawSeg in input.Split(';'))
            {
                var seg = rawSeg.Trim();
                if (seg.Length == 0) continue;

                var parts = seg.Split(':');
                if (parts.Length < 2)
                    return (null, $"measures segment '{seg}' is invalid.", "Expected format: column:aggregate_type[:label]; e.g. 'estimatedvalue:sum:Revenue; importsequencenumber:count'.");

                var column = parts[0].Trim().ToLowerInvariant();
                var aggType = parts[1].Trim().ToLowerInvariant();
                string label = null;
                string seriesChartType = null;

                if (parts.Length == 3)
                {
                    label = parts[2].Trim();
                }
                else if (parts.Length == 4)
                {
                    label = parts[2].Trim();
                    var rawType = parts[3].Trim();
                    if (!string.IsNullOrEmpty(rawType))
                    {
                        var matchedType = SupportedChartTypes.FirstOrDefault(t => t.Equals(rawType, StringComparison.OrdinalIgnoreCase));
                        if (matchedType == null)
                            return (null, $"measures series chart type '{rawType}' is invalid.",
                                $"Supported OOB chart types: {SupportedChartTypesList}.");
                        seriesChartType = matchedType.Equals("Donut", StringComparison.OrdinalIgnoreCase) ? "Doughnut" : matchedType;
                    }
                }
                else if (parts.Length > 4)
                {
                    var candidateType = parts[^1].Trim();
                    var matchedType = SupportedChartTypes.FirstOrDefault(t => t.Equals(candidateType, StringComparison.OrdinalIgnoreCase));
                    if (matchedType != null)
                    {
                        seriesChartType = matchedType.Equals("Donut", StringComparison.OrdinalIgnoreCase) ? "Doughnut" : matchedType;
                        label = string.Join(":", parts.Skip(2).Take(parts.Length - 3)).Trim();
                    }
                    else
                    {
                        label = string.Join(":", parts.Skip(2)).Trim();
                    }
                }
                if (string.IsNullOrEmpty(label)) label = null;

                if (!Regex.IsMatch(column, @"^[a-z_][a-z0-9_]*$"))
                    return (null, $"measures column '{column}' is not a valid column logical name.", "Use a lowercase logical name (letters, digits, underscore). Use inspect_metadata(resource='tables') to list column names.");
                if (!ValidAggregateTypes.Contains(aggType))
                    return (null, $"measures aggregate type '{aggType}' is invalid.", "Valid values: count, countcolumn, sum, avg, min, max.");

                measures.Add(new ChartMeasure
                {
                    Column = column,
                    AggregateType = aggType,
                    Label = label,
                    ChartType = seriesChartType,
                    Alias = $"aggregate_column_{measures.Count + 1}"
                });
            }

            if (measures.Count == 0)
                return (null, "measures did not contain any valid segment.", "Expected format: column:aggregate_type[:label]; e.g. 'estimatedvalue:sum:Revenue; importsequencenumber:count'.");
            return (measures, null, null);
        }

        private static readonly (string Symbol, string Op)[] SymbolOperators =
        {
            (">=", "ge"), ("<=", "le"), ("!=", "ne"), ("=", "eq"), (">", "gt"), ("<", "lt")
        };

        private static (List<ChartFilterCondition> Conditions, string Error, string Hint) ParseFilter(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return (null, null, null);

            var conditions = new List<ChartFilterCondition>();
            foreach (var rawSeg in input.Split(';'))
            {
                var seg = rawSeg.Trim();
                if (seg.Length == 0) continue;

                var wordMatch = Regex.Match(seg, @"^([A-Za-z_][A-Za-z0-9_]*)\s+(not-null|null)\s*$", RegexOptions.IgnoreCase);
                if (wordMatch.Success)
                {
                    conditions.Add(new ChartFilterCondition
                    {
                        Field = wordMatch.Groups[1].Value.ToLowerInvariant(),
                        Operator = wordMatch.Groups[2].Value.ToLowerInvariant()
                    });
                    continue;
                }

                wordMatch = Regex.Match(seg, @"^([A-Za-z_][A-Za-z0-9_]*)\s+(like|in)\s+(.+?)\s*$", RegexOptions.IgnoreCase);
                if (wordMatch.Success)
                {
                    var field = wordMatch.Groups[1].Value.ToLowerInvariant();
                    var op = wordMatch.Groups[2].Value.ToLowerInvariant();
                    var value = wordMatch.Groups[3].Value.Trim();
                    if (op == "in")
                    {
                        if (value.StartsWith("(") && value.EndsWith(")"))
                            value = value.Substring(1, value.Length - 2);
                        var values = value.Split(',').Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
                        if (values.Count == 0)
                            return (null, $"filter segment '{seg}' has an empty value list for 'in'.", "Provide comma-separated values, e.g. 'industrycode in (1,2,3)'.");
                        conditions.Add(new ChartFilterCondition { Field = field, Operator = "in", Values = values });
                    }
                    else
                    {
                        conditions.Add(new ChartFilterCondition { Field = field, Operator = "like", Value = value });
                    }
                    continue;
                }

                var matched = false;
                foreach (var (symbol, op) in SymbolOperators)
                {
                    var idx = seg.IndexOf(symbol, StringComparison.Ordinal);
                    if (idx <= 0) continue;
                    var field = seg.Substring(0, idx).Trim().ToLowerInvariant();
                    var value = seg.Substring(idx + symbol.Length).Trim();
                    if (!Regex.IsMatch(field, @"^[a-z_][a-z0-9_]*$"))
                        return (null, $"filter field '{field}' is not a valid column logical name.", "Use a lowercase logical name (letters, digits, underscore). Use inspect_metadata(resource='tables') to list column names.");
                    if (value.Length == 0)
                        return (null, $"filter segment '{seg}' has an empty value.", "Expected format: field<op>value. Operators: =, !=, >, >=, <, <=, like, in, null, not-null.");
                    conditions.Add(new ChartFilterCondition { Field = field, Operator = op, Value = value });
                    matched = true;
                    break;
                }

                if (!matched)
                    return (null, $"filter segment '{seg}' is invalid.", "Expected format: field<op>value. Operators: =, !=, >, >=, <, <=, like, in, null, not-null. Example: 'statecode=0; estimatedvalue>1000000'.");
            }

            if (conditions.Count == 0)
                return (null, "filter did not contain any valid condition.", "Expected format: field<op>value; ... Operators: =, !=, >, >=, <, <=, like, in, null, not-null.");
            return (conditions, null, null);
        }

        private static string BuildFilterFragment(List<ChartFilterCondition> conditions)
        {
            if (conditions == null || conditions.Count == 0) return null;

            var sb = new StringBuilder();
            sb.Append("<filter type=\"and\">");
            foreach (var c in conditions)
            {
                var attr = SecurityElement.Escape(c.Field);
                if (c.Operator == "null" || c.Operator == "not-null")
                {
                    sb.Append($"<condition attribute=\"{attr}\" operator=\"{c.Operator}\" />");
                }
                else if (c.Operator == "in")
                {
                    sb.Append($"<condition attribute=\"{attr}\" operator=\"in\">");
                    foreach (var v in c.Values)
                        sb.Append($"<value>{SecurityElement.Escape(v)}</value>");
                    sb.Append("</condition>");
                }
                else
                {
                    sb.Append($"<condition attribute=\"{attr}\" operator=\"{c.Operator}\" value=\"{SecurityElement.Escape(c.Value)}\" />");
                }
            }
            sb.Append("</filter>");
            return sb.ToString();
        }

        private static string FormatMeasures(List<ChartMeasure> measures) =>
            string.Join("; ", measures.Select(m => m.Label != null
                ? $"{m.Column}:{m.AggregateType}:{m.Label}"
                : $"{m.Column}:{m.AggregateType}"));

        private static string FormatConditions(List<ChartFilterCondition> conditions) =>
            string.Join("; ", conditions.Select(c => c.ToDisplay()));

        private static string ResolveChartType(string chartTypeInput, out bool defaulted)
        {
            if (string.IsNullOrWhiteSpace(chartTypeInput))
            {
                defaulted = true;
                return DefaultChartType;
            }

            defaulted = false;
            var match = SupportedChartTypes.FirstOrDefault(t => t.Equals(chartTypeInput.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match == null)
                return chartTypeInput.Trim();

            // Normalize Donut -> Doughnut for template lookup, keep Pie casing from supported set.
            return match.Equals("Donut", StringComparison.OrdinalIgnoreCase) ? "Doughnut" : match;
        }

        /// <summary>
        /// Reads the chart type from an existing presentationdescription XML.
        /// The Dataverse OOB template wraps the actual series in an outer
        /// <c>&lt;Series&gt;</c> container, so <c>Descendants("Series").First()</c>
        /// always returns the wrapper and its missing <c>ChartType</c> would
        /// incorrectly report "Column". Search every <c>&lt;Series&gt;</c> for the
        /// first one that carries a <c>ChartType</c> attribute. When no Series
        /// declares a type, fall back to "Column" (OOB behavior: charts with no
        /// explicit ChartType are treated as Column). Returns null when the XML
        /// cannot be parsed (validation reports it later).
        /// </summary>
        private static string GetCurrentChartType(string presXml)
        {
            if (string.IsNullOrWhiteSpace(presXml)) return null;
            try
            {
                var doc = XDocument.Parse(presXml);
                var seriesWithType = doc.Descendants("Series")
                    .FirstOrDefault(s => s.Attribute("ChartType") != null);
                return seriesWithType?.Attribute("ChartType")?.Value ?? "Column";
            }
            catch
            {
                return null;
            }
        }

        // ── Automatic PresentationDescription Builder ──────────────────────

        private static string BuildPresentationDescription(string chartType, string chartName, string aggregateAlias = null) =>
            BuildPresentationDescriptionWithOptions(chartType, chartName, aggregateAlias, null);

        private static string BuildPresentationDescriptionWithOptions(string chartType, string chartName, string aggregateAlias, string paletteCustomColors)
        {
            var resolvedType = ResolveChartType(chartType, out _);
            var chartXml = LoadChartTemplateXml(resolvedType);

            try
            {
                var doc = XDocument.Parse(chartXml);
                var modified = false;

                var seriesElem = doc.Descendants("Series")
                    .FirstOrDefault(s => s.Parent != null && s.Parent.Name.LocalName == "Series")
                    ?? doc.Descendants("Series")
                        .FirstOrDefault(s => s.Attribute("ChartType") != null || s.Attribute("Name") != null || s.Attribute("IsValueShownAsLabel") != null);

                if (seriesElem != null)
                {
                    if (!string.IsNullOrWhiteSpace(aggregateAlias) && seriesElem.Attribute("Name") != null)
                    {
                        seriesElem.SetAttributeValue("Name", aggregateAlias);
                        modified = true;
                    }
                    if (StackedChartBaseTemplates.ContainsKey(resolvedType))
                    {
                        seriesElem.SetAttributeValue("ChartType", resolvedType);
                        modified = true;
                    }
                }

                if (!string.IsNullOrWhiteSpace(paletteCustomColors) && doc.Root != null)
                {
                    doc.Root.SetAttributeValue("Palette", "None");
                    doc.Root.SetAttributeValue("PaletteCustomColors", paletteCustomColors);
                    modified = true;
                }

                if (modified)
                    chartXml = doc.ToString(SaveOptions.DisableFormatting);
            }
            catch
            {
                // Fallback to raw XML if parsing fails
            }

            // Dataverse stores presentationdescription as raw <Chart>...</Chart> (no wrapper).
            return chartXml.Trim();
        }

        /// <summary>
        /// Builds a multi-series presentationdescription: clones the template Series node
        /// per measure (positional binding, like OOB multi-measure charts), applies per-series
        /// ChartType for Combo charts and stacked ChartType overrides, sets each Series Name
        /// to the measure label (or alias when no label), applies optional PaletteCustomColors,
        /// and injects a bottom legend when the template has none and there is more than one series.
        /// </summary>
        private static string BuildPresentationDescriptionMulti(string chartType, List<ChartMeasure> measures) =>
            BuildPresentationDescriptionMultiWithOptions(chartType, measures, null);

        private static string BuildPresentationDescriptionMultiWithOptions(string chartType, List<ChartMeasure> measures, string paletteCustomColors)
        {
            var resolvedType = ResolveChartType(chartType, out _);
            var isStacked = StackedChartBaseTemplates.ContainsKey(resolvedType);
            var hasPerSeriesType = measures.Any(m => !string.IsNullOrWhiteSpace(m.ChartType));
            var chartXml = LoadChartTemplateXml(resolvedType);
            try
            {
                var doc = XDocument.Parse(chartXml);
                var seriesContainer = doc.Descendants("Series")
                    .FirstOrDefault(e => e.Parent != null && e.Parent.Name.LocalName == "Chart");
                var firstSeries = seriesContainer?.Elements("Series").FirstOrDefault();
                if (firstSeries != null)
                {
                    firstSeries.SetAttributeValue("Name", measures[0].Label ?? measures[0].Alias);
                    if (!string.IsNullOrWhiteSpace(measures[0].ChartType))
                        firstSeries.SetAttributeValue("ChartType", measures[0].ChartType);
                    else if (isStacked || hasPerSeriesType)
                        firstSeries.SetAttributeValue("ChartType", resolvedType);

                    var anchor = firstSeries;
                    for (var i = 1; i < measures.Count; i++)
                    {
                        var clone = new XElement(firstSeries);
                        clone.SetAttributeValue("Name", measures[i].Label ?? measures[i].Alias);
                        if (!string.IsNullOrWhiteSpace(measures[i].ChartType))
                            clone.SetAttributeValue("ChartType", measures[i].ChartType);
                        else if (isStacked || hasPerSeriesType)
                            clone.SetAttributeValue("ChartType", resolvedType);
                        anchor.AddAfterSelf(clone);
                        anchor = clone;
                    }

                    if (measures.Count > 1 && doc.Descendants("Legend").FirstOrDefault() == null && doc.Root != null)
                    {
                        doc.Root.Add(new XElement("Legends",
                            new XElement("Legend",
                                new XAttribute("Alignment", "Center"),
                                new XAttribute("LegendStyle", "Table"),
                                new XAttribute("Docking", "Bottom"),
                                new XAttribute("Font", "{0}, 11px"),
                                new XAttribute("ForeColor", "59, 59, 59"))));
                    }

                    if (!string.IsNullOrWhiteSpace(paletteCustomColors) && doc.Root != null)
                    {
                        doc.Root.SetAttributeValue("Palette", "None");
                        doc.Root.SetAttributeValue("PaletteCustomColors", paletteCustomColors);
                    }

                    chartXml = doc.ToString(SaveOptions.DisableFormatting);
                }
            }
            catch
            {
                // Fallback to raw XML if parsing fails
            }

            return chartXml.Trim();
        }

        private static string ApplyPaletteCustomColors(string presXml, string paletteCustomColors)
        {
            if (string.IsNullOrWhiteSpace(presXml) || string.IsNullOrWhiteSpace(paletteCustomColors))
                return null;
            try
            {
                var doc = XDocument.Parse(presXml);
                if (doc.Root == null) return null;
                doc.Root.SetAttributeValue("Palette", "None");
                doc.Root.SetAttributeValue("PaletteCustomColors", paletteCustomColors);
                return doc.ToString(SaveOptions.DisableFormatting);
            }
            catch
            {
                return null;
            }
        }

        private static string LoadChartTemplateXml(string chartType)
        {
            var validChartType = SupportedChartTypes.FirstOrDefault(t => t.Equals(chartType, StringComparison.OrdinalIgnoreCase)) ?? "Column";
            var resourceName = StackedChartBaseTemplates.TryGetValue(validChartType, out var baseTemplate)
                ? baseTemplate
                : validChartType.Equals("Donut", StringComparison.OrdinalIgnoreCase) ? "Doughnut" : validChartType;

            // Shared project embeds as DynamicsCrm.DevKit.Cli.Resources.charts.<Type>.xml
            // because CLI imports Shared.projitems and uses CLI root namespace.
            var chartXml = ReadChartTemplateXml(resourceName);

            if (string.IsNullOrWhiteSpace(chartXml))
            {
                throw new InvalidOperationException(
                    $"Chart XML resource template for '{validChartType}' could not be found in embedded resources. Expected resource ending with 'Resources.charts.{resourceName}.xml'.");
            }

            return chartXml;
        }

        private static string ReadChartTemplateXml(string resourceName)
        {
            var assembly = typeof(ManageChartTool).Assembly;
            var suffix = $"Resources.charts.{resourceName}.xml";
            var resourcePath = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (resourcePath == null) return null;

            using var stream = assembly.GetManifestResourceStream(resourcePath);
            if (stream == null) return null;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        // ── Solution Component Helper (SDK Request) ─────────────────────────

        /// <summary>
        /// Adds the chart to a solution. Returns the failure reason when the add
        /// fails (reported via solutionWarning), or null on success. Callers must
        /// null-check the solution name before calling.
        /// </summary>
        private string AddToSolution(Guid chartId, string solutionUniqueName)
        {
            var result = SolutionComponentCreateHelper.AddExistingComponent(
                _context,
                _orgService,
                chartId,
                ChartComponentType,
                solutionUniqueName,
                addRequiredComponents: false);
            return string.IsNullOrWhiteSpace(result.AddToSolutionWarning) ? null : result.AddToSolutionWarning;
        }

        // ── Shared Helpers ──────────────────────────────────────────────────

        private Entity FindChart(string entityNameInput, string chartIdInput, string chartNameInput, bool isPersonal, Guid? ownerGuid, out string error, out string hint)
        {
            error = null;
            hint = null;
            var table = isPersonal ? "userqueryvisualization" : "savedqueryvisualization";
            var idCol = isPersonal ? "userqueryvisualizationid" : "savedqueryvisualizationid";
            var columns = isPersonal
                ? new ColumnSet(idCol, "name", "description", "datadescription", "presentationdescription", "primaryentitytypecode", "ownerid")
                : new ColumnSet(idCol, "name", "description", "datadescription", "presentationdescription", "isdefault", "primaryentitytypecode");

            if (!string.IsNullOrWhiteSpace(chartIdInput))
            {
                if (!Guid.TryParse(chartIdInput.Trim(), out var guid))
                {
                    error = $"'{chartIdInput}' is not a valid GUID.";
                    hint = "Pass a chart GUID (e.g. from manage_ui(resource='chart', action='list')), or use chart_name instead.";
                    return null;
                }
                var entity = DraftReader.ReadChart(_orgService, table, guid, columns);
                if (entity == null)
                {
                    error = isPersonal
                        ? $"Personal chart with ID '{chartIdInput}' not found in userqueryvisualization."
                        : $"Chart with ID '{chartIdInput}' not found.";
                    hint = isPersonal
                        ? "Use manage_ui(resource='chart', action='list', payload={'scope':'personal'}) to find existing personal chart ids."
                        : "Use manage_ui(resource='chart', action='list') to find existing chart ids.";
                    return null;
                }
                if (isPersonal && ownerGuid.HasValue)
                {
                    var actualOwner = entity.GetAttributeValue<EntityReference>("ownerid");
                    if (actualOwner == null || actualOwner.Id != ownerGuid.Value)
                    {
                        error = $"Personal chart '{guid:D}' is owned by '{actualOwner?.Id.ToString("D") ?? "unknown"}', which does not match owner_id '{ownerGuid.Value:D}'.";
                        hint = "Pass the matching owner_id or omit owner_id.";
                        return null;
                    }
                }
                return entity;
            }

            if (!string.IsNullOrWhiteSpace(chartNameInput))
            {
                var query = new QueryExpression(table)
                {
                    ColumnSet = columns,
                    TopCount = 2
                };
                query.Criteria.AddCondition("name", ConditionOperator.Equal, chartNameInput.Trim());

                if (!string.IsNullOrWhiteSpace(entityNameInput))
                {
                    var logicalName = ResolveEntityLogicalName(entityNameInput);
                    if (!string.IsNullOrEmpty(logicalName))
                        query.Criteria.AddCondition("primaryentitytypecode", ConditionOperator.Equal, logicalName);
                }

                if (isPersonal && ownerGuid.HasValue)
                    query.Criteria.AddCondition("ownerid", ConditionOperator.Equal, ownerGuid.Value);

                var res = DraftReader.Read(_orgService, query);
                var matches = res.Entities.ToList();
                if (isPersonal && ownerGuid.HasValue)
                {
                    matches = matches.Where(e =>
                    {
                        var actualOwner = e.GetAttributeValue<EntityReference>("ownerid");
                        return actualOwner != null && actualOwner.Id == ownerGuid.Value;
                    }).ToList();
                }

                if (matches.Count == 0)
                {
                    error = isPersonal
                        ? $"No personal chart found matching name '{chartNameInput}' in userqueryvisualization."
                        : $"No chart found matching name '{chartNameInput}'.";
                    hint = isPersonal
                        ? "Use manage_ui(resource='chart', action='list', entity_name=..., payload={'scope':'personal'}) to find existing personal chart names."
                        : "Use manage_ui(resource='chart', action='list', entity_name=...) to find existing chart names.";
                    return null;
                }
                if (matches.Count > 1)
                {
                    error = $"Chart name '{chartNameInput.Trim()}' is ambiguous.";
                    hint = "Use manage_ui(resource='chart', action='list', entity_name=...) to find the correct chart, then pass chart_id.";
                    return null;
                }
                return matches[0];
            }

            error = "Either chart_id or chart_name must be provided.";
            hint = "Pass chart_id (GUID) or chart_name to identify the chart.";
            return null;
        }

        private static string PublishNote(bool requested) =>
            requested && !PublishHelper.IsPublishSuppressed ? " Publishing failed." : " Not published (publish=false).";

        private string VerifyDataDescriptionReadBack(string table, string idCol, Guid chartId, string writtenDataXml, List<string> warnings)
        {
            try
            {
                var readBack = DraftReader.ReadChart(_orgService, table, chartId, new ColumnSet(idCol, "datadescription"));
                var storedXml = readBack?.GetAttributeValue<string>("datadescription");
                if (string.IsNullOrWhiteSpace(storedXml))
                {
                    warnings?.Add("No chart XML was returned for verification. The returned dataDescription is the submitted value.");
                    return writtenDataXml;
                }

                if (!ChartDataDescriptionValidator.AreXmlEquivalent(writtenDataXml, storedXml))
                    warnings?.Add("Read-back datadescription XML differs from the submitted XML; inspect dataDescription in structuredContent.");

                return storedXml;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings?.Add("Could not verify the stored chart XML. The returned dataDescription is the submitted value.");
                return writtenDataXml;
            }
        }

        private string ResolveEntityLogicalName(string entityNameInput)
        {
            if (string.IsNullOrWhiteSpace(entityNameInput)) return "";
            var resolved = DisplayNameFirstResolver.ResolveEntity(_orgService, entityNameInput.Trim(), "manage_ui(resource='chart')");
            return resolved.IsSuccess ? resolved.Value.LogicalName : entityNameInput.Trim().ToLowerInvariant();
        }

        private string SaveBackup(string entityName, Guid chartId, string chartName, string dataXml, string presXml, string description,
            Entity chartForDeletion = null, string action = "update", string scope = null, string ownerId = null)
        {
            var backupDir = DevKitWorkspaceHelper.GetResourceDirectory(_workspaceFolder, _envFolder, "chart", entityName);
            var safeAction = string.IsNullOrWhiteSpace(action)
                ? (chartForDeletion == null ? "update" : "delete")
                : action.Trim().ToLowerInvariant();

            var backupData = new ChartBackup
            {
                Entity = entityName,
                Scope = scope,
                OwnerId = ownerId,
                ChartId = chartId.ToString(),
                ChartName = chartName,
                Timestamp = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                DataDescription = dataXml,
                PresentationDescription = presXml,
                Description = JsonSerializer.SerializeToElement(description),
                ChartTypeCode = chartForDeletion?.GetAttributeValue<OptionSetValue>("charttype")?.Value,
                VisualizationTypeCode = chartForDeletion?.GetAttributeValue<OptionSetValue>("type")?.Value,
                WebResourceId = chartForDeletion?.GetAttributeValue<EntityReference>("webresourceid")?.Id,
                EnableCrossPartition = chartForDeletion?.GetAttributeValue<bool?>("enablecrosspartition"),
                IntroducedVersion = chartForDeletion?.GetAttributeValue<string>("introducedversion")
            };

            return McpUndoPipeline.SaveEnvelopeBackup(
                _workspaceFolder,
                _envFolder,
                McpUndoPipeline.ResolveHost(_orgService, _environmentHost),
                tool: "manage_ui",
                resource: "chart",
                action: safeAction,
                objectId: chartId,
                objectName: chartName,
                undoSupported: true,
                suffixWithExt: $"{safeAction}.chart.json",
                data: backupData,
                subSegments: entityName);
        }

        private static (List<string> Errors, List<string> Warnings) ValidateChartXmls(string dataXml, string presXml)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            if (!string.IsNullOrWhiteSpace(dataXml))
            {
                try
                {
                    var dataDoc = ChartDataDescriptionValidator.ParseXmlSafe(dataXml);
                    var groupByCount = dataDoc.Descendants("attribute")
                        .Count(a => string.Equals(a.Attribute("groupby")?.Value, "true", StringComparison.OrdinalIgnoreCase));
                    if (groupByCount > 2)
                        errors.Add($"datadescription cannot contain more than two groupby='true' attributes (found {groupByCount}).");
                    var categoryCount = dataDoc.Descendants("categorycollection").Elements("category").Count();
                    if (categoryCount > 1)
                        errors.Add($"datadescription categorycollection must contain at most one <category> element (found {categoryCount}).");
                }
                catch (XmlException ex) { errors.Add($"datadescription XML Syntax Error: {ex.Message}"); }
            }

            if (!string.IsNullOrWhiteSpace(presXml))
            {
                try
                {
                    var doc = ChartDataDescriptionValidator.ParseXmlSafe(presXml);
                    var seriesElements = doc.Descendants("Series");
                    foreach (var series in seriesElements)
                    {
                        var chartTypeAttr = series.Attribute("ChartType")?.Value;
                        if (!string.IsNullOrWhiteSpace(chartTypeAttr) && !SupportedChartTypes.Contains(chartTypeAttr))
                        {
                            errors.Add($"Unsupported ChartType '{chartTypeAttr}'. Supported OOB chart types: {SupportedChartTypesList}.");
                        }
                    }
                }
                catch (XmlException ex) { errors.Add($"presentationdescription XML Syntax Error: {ex.Message}"); }
            }

            return (errors, warnings);
        }

        private static string ResolveXmlInput(string xmlOrPath)
        {
            if (string.IsNullOrWhiteSpace(xmlOrPath)) return xmlOrPath;
            if (!xmlOrPath.TrimStart().StartsWith("<") && File.Exists(xmlOrPath))
                return File.ReadAllText(xmlOrPath, Encoding.UTF8).Trim();
            return xmlOrPath;
        }

        private sealed class ChartBackup
        {
            [JsonPropertyName("entity")]
            public string Entity { get; set; }

            [JsonPropertyName("scope")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Scope { get; set; }

            [JsonPropertyName("ownerId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string OwnerId { get; set; }

            [JsonPropertyName("chartId")]
            public string ChartId { get; set; }

            [JsonPropertyName("chartName")]
            public string ChartName { get; set; }

            [JsonPropertyName("timestamp")]
            public string Timestamp { get; set; }

            [JsonPropertyName("timestampUtc")]
            public string TimestampUtc { get; set; }

            [JsonPropertyName("dataDescription")]
            public string DataDescription { get; set; }

            [JsonPropertyName("presentationDescription")]
            public string PresentationDescription { get; set; }

            // An absent field in a legacy backup leaves the description in Dataverse intact.
            [JsonPropertyName("description")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public JsonElement Description { get; set; }

            [JsonPropertyName("chartTypeCode")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? ChartTypeCode { get; set; }

            [JsonPropertyName("visualizationTypeCode")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? VisualizationTypeCode { get; set; }

            [JsonPropertyName("webResourceId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? WebResourceId { get; set; }

            [JsonPropertyName("enableCrossPartition")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public bool? EnableCrossPartition { get; set; }

            [JsonPropertyName("introducedVersion")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string IntroducedVersion { get; set; }
        }
    }
}
