#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    internal sealed record UiFullEntityInfo(Guid MetadataId, string LogicalName, int ObjectTypeCode);

    internal sealed record UiFormSummary(
        Guid FormId,
        string Name,
        string Entity,
        int FormType,
        string FormTypeName,
        bool IsDefault,
        string? RelativeFilePath,
        IReadOnlyList<string> JsLibraries,
        int EventHandlerCount,
        int SubgridCount,
        IReadOnlyList<string> PcfControls);

    internal sealed record UiViewSummary(
        Guid SavedQueryId,
        string Name,
        string Entity,
        int QueryType,
        string QueryTypeName,
        bool IsDefault,
        int StateCode,
        string? RelativeFilePath);

    internal sealed record UiChartSummary(
        Guid ChartId,
        string Name,
        string Entity,
        bool IsDefault);

    internal sealed record UiTableGridBinding(
        int FormFactor,
        string ControlName,
        string? GridCustomizerControlFullName,
        Dictionary<string, string> Parameters);

    internal sealed record UiTableGridSummary(
        Guid ConfigId,
        string Entity,
        IReadOnlyList<string> PcfControls,
        IReadOnlyList<UiTableGridBinding> Bindings);

    internal sealed record UiAppModuleSummary(
        Guid AppModuleId,
        string UniqueName,
        string Name,
        int ComponentCount,
        Dictionary<int, int> ComponentsByType,
        Dictionary<string, string> NavigationOptions);

    internal sealed record UiAppActionSummary(
        Guid AppActionId,
        string Name,
        string? UniqueName,
        string? ContextEntity,
        int? Location,
        string LocationName,
        int? ActionType,
        bool Hidden,
        int? OnClickEventType,
        string? JsFunctionName,
        Guid? JsWebResourceId,
        Guid? AppModuleId);

    internal sealed record UiRibbonSummary(
        string Entity,
        string? RelativeFilePath,
        int CustomActionCount,
        int HideActionCount,
        int CommandDefinitionCount,
        int RuleCount,
        int LocLabelCount,
        IReadOnlyList<string> ReferencedJsWebResources);

    internal sealed record UiEntityCounts(
        string Entity,
        int? ObjectTypeCode,
        bool IsFullEntity,
        int FormsTotal,
        Dictionary<string, int> FormsByType,
        int ViewsTotal,
        Dictionary<string, int> ViewsByQueryType,
        int ChartsCount,
        int TableGridPcfCount,
        int AppActionsCount);

    internal sealed record UiReverseResult(
        string SolutionName,
        string Mode,
        string OutputDirectory,
        string ManifestPath,
        string PlanMarkdownPath,
        string? CommandsFilePath,
        string? GridControlsFilePath,
        string? AppModulesFilePath,
        int FullEntitiesCount,
        int FormsCount,
        int ViewsCount,
        int ChartsCount,
        int DashboardsCount,
        int DialogsCount,
        int TableGridPcfCount,
        int AppActionsCount,
        int RibbonsCount,
        int AppModulesCount,
        int SiteMapsCount,
        IReadOnlyList<UiRibbonSummary> Ribbons,
        IReadOnlyList<UiEntityCounts> PerEntitySummary);

    /// <summary>
    /// Extracts Dataverse UI blueprints (Forms, Views, Charts, Dashboards, Dialogs, Table Grid PCF bindings,
    /// AppModules, Classic Ribbons, and Modern Commands / appaction) across BOTH <c>fullEntities</c>
    /// (<c>rootcomponentbehavior = 0</c>, resolving each entity's integer <c>ObjectTypeCode</c>) AND explicit
    /// <c>solutioncomponent</c> rows (types 26, 59, 60, 62, 80, 10358). Writes all XML/JSON payloads to disk
    /// under <c>&lt;checkpoint_dir&gt;/03-ui/</c> so inline MCP responses stay compact (well under 128 KB).
    /// </summary>
    internal static class UiReversePipeline
    {
        public const int EntityComponentType = 1;
        public const int SavedQueryComponentType = 26;
        public const int ChartComponentType = 59;
        public const int SystemFormComponentType = 60;
        public const int SystemFormLegacyComponentType = 24;
        public const int SiteMapComponentType = 62;
        public const int AppModuleComponentType = 80;
        public const int AppActionComponentType = 10358;

        private const string SubgridClassId = "{E7A81278-8635-4D9E-8D4D-59480B391C5B}";

        public static UiReverseResult Run(
            IOrganizationService orgService,
            Guid solutionId,
            string solutionName,
            string checkpointDir,
            string mode,
            string? targetEnv = null,
            string? targetSolutionName = null)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (solutionId == Guid.Empty)
                throw new ArgumentException("solutionId cannot be empty.", nameof(solutionId));
            if (string.IsNullOrWhiteSpace(checkpointDir))
                throw new ArgumentException("checkpointDir is required.", nameof(checkpointDir));

            var normalizedMode = (mode ?? "extract").Trim().ToLowerInvariant();
            if (normalizedMode is not ("plan" or "extract"))
                throw new ArgumentException($"Invalid mode '{mode}'. Use 'plan' or 'extract'.", nameof(mode));

            var components = LoadSolutionComponents(orgService, solutionId);
            var fullEntityIds = components
                .Where(c => c.ComponentType == EntityComponentType && c.RootComponentBehavior == 0)
                .Select(c => c.ObjectId)
                .Distinct()
                .ToList();
            var allSolutionEntityIds = components
                .Where(c => c.ComponentType == EntityComponentType)
                .Select(c => c.ObjectId)
                .Distinct()
                .ToList();

            var explicitViewIds = components.Where(c => c.ComponentType == SavedQueryComponentType).Select(c => c.ObjectId).Distinct().ToList();
            var explicitChartIds = components.Where(c => c.ComponentType == ChartComponentType).Select(c => c.ObjectId).Distinct().ToList();
            var explicitFormIds = components
                .Where(c => c.ComponentType is SystemFormComponentType or SystemFormLegacyComponentType)
                .Select(c => c.ObjectId)
                .Distinct()
                .ToList();
            var explicitSiteMapIds = components.Where(c => c.ComponentType == SiteMapComponentType).Select(c => c.ObjectId).Distinct().ToList();
            var explicitAppModuleIds = components.Where(c => c.ComponentType == AppModuleComponentType).Select(c => c.ObjectId).Distinct().ToList();
            var appActionComponentTypes = ResolveAppActionComponentTypes(orgService);
            var explicitAppActionIds = components
                .Where(c => appActionComponentTypes.Contains(c.ComponentType))
                .Select(c => c.ObjectId)
                .Distinct()
                .ToList();

            var allSolutionEntities = ResolveFullEntities(orgService, allSolutionEntityIds);
            var fullEntityIdSet = fullEntityIds.ToHashSet();
            var fullEntities = allSolutionEntities.Where(e => fullEntityIdSet.Contains(e.MetadataId)).ToList();
            var otcToLogical = allSolutionEntities.ToDictionary(e => e.ObjectTypeCode, e => e.LogicalName);
            var fullEntitySet = fullEntities.Select(e => e.LogicalName).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var formEntities = QuerySystemForms(orgService, fullEntities, explicitFormIds);
            var viewEntities = QuerySavedQueries(orgService, fullEntities, explicitViewIds);
            var chartEntities = QueryCharts(orgService, fullEntities, explicitChartIds);
            var gridEntities = QueryTableGridConfigs(orgService, allSolutionEntities);
            var appActionEntities = QueryAppActions(orgService, explicitAppActionIds);
            var (appModules, appModulesPayload) = QueryAppModules(orgService, explicitAppModuleIds);

            var stageDir = Path.Combine(Path.GetFullPath(checkpointDir), "03-ui");
            Directory.CreateDirectory(stageDir);

            var forms = new List<UiFormSummary>();
            var dashboards = new List<UiFormSummary>();
            var dialogs = new List<UiFormSummary>();
            var usedFormFiles = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in formEntities.OrderBy(e => ResolveEntityKey(e, "objecttypecode", otcToLogical), StringComparer.OrdinalIgnoreCase)
                                            .ThenBy(e => e.GetAttributeValue<string>("name") ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var entity = ResolveEntityKey(row, "objecttypecode", otcToLogical);
                var name = row.GetAttributeValue<string>("name")?.Trim() ?? row.Id.ToString("D");
                var formType = row.GetAttributeValue<OptionSetValue>("type")?.Value ?? 2;
                var formTypeName = MapFormTypeName(formType);
                var isDefault = row.GetAttributeValue<bool>("isdefault");
                var formXml = row.GetAttributeValue<string>("formxml") ?? "";
                var parsed = ParseFormXml(formXml);

                var isDashboard = formType is 0 or 10 or 13;
                var isDialog = formType == 8;
                string? relPath = null;

                if (normalizedMode == "extract")
                {
                    if (isDashboard)
                    {
                        var dir = Path.Combine(stageDir, "dashboards");
                        Directory.CreateDirectory(dir);
                        var fileName = MakeUniqueFileName("dashboards", SanitizeFileName(name) + ".xml", usedFormFiles);
                        File.WriteAllText(ResolveSafeChildPath(dir, fileName), formXml, new UTF8Encoding(false));
                        relPath = $"dashboards/{fileName}";
                    }
                    else if (isDialog)
                    {
                        var dir = Path.Combine(stageDir, "dialogs");
                        Directory.CreateDirectory(dir);
                        var fileName = MakeUniqueFileName("dialogs", SanitizeFileName(name) + ".xml", usedFormFiles);
                        File.WriteAllText(ResolveSafeChildPath(dir, fileName), formXml, new UTF8Encoding(false));
                        relPath = $"dialogs/{fileName}";
                    }
                    else
                    {
                        var entityFolder = SanitizeFileName(entity);
                        var dir = Path.Combine(stageDir, "forms", entityFolder);
                        Directory.CreateDirectory(dir);
                        var fileName = MakeUniqueFileName($"forms/{entityFolder}", SanitizeFileName(name) + ".xml", usedFormFiles);
                        File.WriteAllText(ResolveSafeChildPath(dir, fileName), formXml, new UTF8Encoding(false));
                        relPath = $"forms/{entityFolder}/{fileName}";
                    }
                }

                var summary = new UiFormSummary(
                    FormId: row.Id,
                    Name: name,
                    Entity: entity,
                    FormType: formType,
                    FormTypeName: formTypeName,
                    IsDefault: isDefault,
                    RelativeFilePath: relPath,
                    JsLibraries: parsed.JsLibraries,
                    EventHandlerCount: parsed.EventHandlerCount,
                    SubgridCount: parsed.SubgridCount,
                    PcfControls: parsed.PcfControls);

                if (isDashboard)
                    dashboards.Add(summary);
                else if (isDialog)
                    dialogs.Add(summary);
                else
                    forms.Add(summary);
            }

            var views = new List<UiViewSummary>();
            var usedViewFiles = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var jsonOpts = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

            foreach (var row in viewEntities.OrderBy(e => ResolveEntityKey(e, "returnedtypecode", otcToLogical), StringComparer.OrdinalIgnoreCase)
                                            .ThenBy(e => e.GetAttributeValue<string>("name") ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var entity = ResolveEntityKey(row, "returnedtypecode", otcToLogical);
                var name = row.GetAttributeValue<string>("name")?.Trim() ?? row.Id.ToString("D");
                var queryType = row.GetAttributeValue<int?>("querytype") ?? 0;
                var queryTypeName = MapQueryTypeName(queryType);
                var isDefault = row.GetAttributeValue<bool>("isdefault");
                var stateCode = row.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0;
                string? relPath = null;

                if (normalizedMode == "extract")
                {
                    var entityFolder = SanitizeFileName(entity);
                    var dir = Path.Combine(stageDir, "views", entityFolder);
                    Directory.CreateDirectory(dir);
                    var fileName = MakeUniqueFileName($"views/{entityFolder}", SanitizeFileName(name) + ".json", usedViewFiles);
                    File.WriteAllText(ResolveSafeChildPath(dir, fileName), JsonSerializer.Serialize(new
                    {
                        savedQueryId = row.Id,
                        name,
                        entity,
                        queryType,
                        queryTypeName,
                        isDefault,
                        stateCode,
                        description = row.GetAttributeValue<string>("description"),
                        fetchXml = row.GetAttributeValue<string>("fetchxml"),
                        layoutXml = row.GetAttributeValue<string>("layoutxml")
                    }, jsonOpts), new UTF8Encoding(false));
                    relPath = $"views/{entityFolder}/{fileName}";
                }

                views.Add(new UiViewSummary(row.Id, name, entity, queryType, queryTypeName, isDefault, stateCode, relPath));
            }

            var charts = chartEntities
                .Select(c => new UiChartSummary(
                    ChartId: c.Id,
                    Name: c.GetAttributeValue<string>("name")?.Trim() ?? c.Id.ToString("D"),
                    Entity: ResolveEntityKey(c, "primaryentitytypecode", otcToLogical),
                    IsDefault: c.GetAttributeValue<bool>("isdefault")))
                .OrderBy(c => c.Entity, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var tableGrids = new List<UiTableGridSummary>();
            var gridControlRecords = new List<object>();
            foreach (var g in gridEntities.OrderBy(e => ResolveEntityKey(e, "primaryentitytypecode", otcToLogical), StringComparer.OrdinalIgnoreCase))
            {
                var entity = ResolveEntityKey(g, "primaryentitytypecode", otcToLogical);
                var xml = g.GetAttributeValue<string>("controldescriptionxml") ?? "";
                var bindings = ParseTableGridBindings(xml);
                var pcfControls = bindings
                    .Select(b => b.ControlName)
                    .Concat(bindings.Where(b => !string.IsNullOrWhiteSpace(b.GridCustomizerControlFullName)).Select(b => b.GridCustomizerControlFullName!))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (pcfControls.Count == 0)
                    pcfControls = ExtractPcfControlNames(xml).ToList();

                tableGrids.Add(new UiTableGridSummary(
                    ConfigId: g.Id,
                    Entity: entity,
                    PcfControls: pcfControls,
                    Bindings: bindings));
                gridControlRecords.Add(new
                {
                    customControlDefaultConfigId = g.Id,
                    entity,
                    pcfControls,
                    bindings,
                    controlDescriptionXml = xml
                });
            }

            string? gridControlsFilePath = null;
            if (normalizedMode == "extract" && gridControlRecords.Count > 0)
            {
                gridControlsFilePath = Path.Combine(stageDir, "grid-controls.json");
                File.WriteAllText(gridControlsFilePath, JsonSerializer.Serialize(gridControlRecords, jsonOpts), new UTF8Encoding(false));
            }

            string? appModulesFilePath = null;
            if (normalizedMode == "extract" && appModulesPayload.Count > 0)
            {
                appModulesFilePath = Path.Combine(stageDir, "appmodules.json");
                File.WriteAllText(appModulesFilePath, JsonSerializer.Serialize(appModulesPayload, jsonOpts), new UTF8Encoding(false));
            }

            var appActions = appActionEntities
                .Select(a =>
                {
                    var loc = a.GetAttributeValue<OptionSetValue>("location")?.Value;
                    var contextEntity = ResolveAppActionContextEntity(a);
                    var appModId = ResolveAppActionAppModuleId(a);
                    return new UiAppActionSummary(
                        AppActionId: a.Id,
                        Name: a.GetAttributeValue<string>("name")?.Trim() ?? a.Id.ToString("D"),
                        UniqueName: a.GetAttributeValue<string>("uniquename"),
                        ContextEntity: contextEntity,
                        Location: loc,
                        LocationName: MapAppActionLocationName(loc),
                        ActionType: a.GetAttributeValue<OptionSetValue>("type")?.Value,
                        Hidden: a.GetAttributeValue<bool>("hidden"),
                        OnClickEventType: a.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value,
                        JsFunctionName: a.GetAttributeValue<string>("onclickeventjavascriptfunctionname"),
                        JsWebResourceId: a.GetAttributeValue<EntityReference>("onclickeventjavascriptwebresourceid")?.Id,
                        AppModuleId: appModId);
                })
                .OrderBy(a => a.ContextEntity ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(a => a.Location ?? -1)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            string? commandsFilePath = null;
            if (normalizedMode == "extract" && appActionEntities.Count > 0)
            {
                var cmdDir = Path.Combine(stageDir, "commands");
                Directory.CreateDirectory(cmdDir);
                commandsFilePath = Path.Combine(cmdDir, "appactions.json");
                var serializedActions = appActionEntities.Select(a =>
                {
                    var loc = a.GetAttributeValue<OptionSetValue>("location")?.Value;
                    return new
                    {
                        appActionId = a.Id,
                        name = a.GetAttributeValue<string>("name"),
                        uniqueName = a.GetAttributeValue<string>("uniquename"),
                        buttonLabelText = a.GetAttributeValue<string>("buttonlabeltext"),
                        contextEntity = ResolveAppActionContextEntity(a),
                        context = a.GetAttributeValue<OptionSetValue>("context")?.Value,
                        contextValue = a.GetAttributeValue<string>("contextvalue"),
                        location = loc,
                        locationName = MapAppActionLocationName(loc),
                        type = a.GetAttributeValue<OptionSetValue>("type")?.Value,
                        hidden = a.GetAttributeValue<bool>("hidden"),
                        isDisabled = a.GetAttributeValue<bool>("isdisabled"),
                        origin = a.GetAttributeValue<OptionSetValue>("origin")?.Value,
                        sequence = a.GetAttributeValue<decimal?>("sequence"),
                        buttonSequencePriority = a.GetAttributeValue<decimal?>("buttonsequencepriority"),
                        fontIcon = a.GetAttributeValue<string>("fonticon"),
                        iconWebResourceId = a.GetAttributeValue<EntityReference>("iconwebresourceid")?.Id,
                        tooltipTitle = a.GetAttributeValue<string>("buttontooltiptitle"),
                        tooltipDescription = a.GetAttributeValue<string>("buttontooltipdescription"),
                        onClickEventType = a.GetAttributeValue<OptionSetValue>("onclickeventtype")?.Value,
                        onClickEventJavaScriptFunctionName = a.GetAttributeValue<string>("onclickeventjavascriptfunctionname"),
                        onClickEventJavaScriptWebResourceId = a.GetAttributeValue<EntityReference>("onclickeventjavascriptwebresourceid")?.Id,
                        onClickEventJavaScriptParameters = a.GetAttributeValue<string>("onclickeventjavascriptparameters"),
                        onClickEventFormulaComponentName = a.GetAttributeValue<string>("onclickeventformulacomponentname"),
                        onClickEventFormulaFunctionName = a.GetAttributeValue<string>("onclickeventformulafunctionname"),
                        visibilityType = a.GetAttributeValue<OptionSetValue>("visibilitytype")?.Value,
                        visibilityFormulaComponentName = a.GetAttributeValue<string>("visibilityformulacomponentname"),
                        visibilityFormulaFunctionName = a.GetAttributeValue<string>("visibilityformulafunctionname"),
                        appModuleId = ResolveAppActionAppModuleId(a),
                        parentAppActionId = a.GetAttributeValue<EntityReference>("parentappactionid")?.Id
                    };
                }).ToList();
                File.WriteAllText(commandsFilePath, JsonSerializer.Serialize(serializedActions, jsonOpts), new UTF8Encoding(false));
            }

            // Extract Classic Ribbon (RibbonDiffXml) for all solution entities (including fullEntities) + applicationribbon
            var candidateRibbonEntities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fe in fullEntities) candidateRibbonEntities.Add(fe.LogicalName);
            foreach (var f in forms) if (!string.Equals(f.Entity, "none", StringComparison.OrdinalIgnoreCase)) candidateRibbonEntities.Add(f.Entity);
            foreach (var v in views) if (!string.Equals(v.Entity, "none", StringComparison.OrdinalIgnoreCase)) candidateRibbonEntities.Add(v.Entity);

            var rawRibbons = RibbonLayerReader.ExtractSolutionRibbons(
                orgService, solutionId, candidateRibbonEntities, includeApplicationRibbon: true);

            var ribbons = new List<UiRibbonSummary>(rawRibbons.Count);
            foreach (var r in rawRibbons)
            {
                string? relPath = null;
                if (normalizedMode == "extract")
                {
                    var ribbonDir = Path.Combine(stageDir, "ribbon");
                    Directory.CreateDirectory(ribbonDir);
                    var fileName = $"{SanitizeFileName(r.Entity)}.ribbondiff.xml";
                    File.WriteAllText(ResolveSafeChildPath(ribbonDir, fileName), r.RibbonDiffXml, new UTF8Encoding(false));
                    relPath = $"ribbon/{fileName}";
                }
                ribbons.Add(new UiRibbonSummary(
                    Entity: r.Entity,
                    RelativeFilePath: relPath,
                    CustomActionCount: r.CustomActionCount,
                    HideActionCount: r.HideActionCount,
                    CommandDefinitionCount: r.CommandDefinitionCount,
                    RuleCount: r.RuleCount,
                    LocLabelCount: r.LocLabelCount,
                    ReferencedJsWebResources: r.ReferencedJsWebResources));
            }

            // Build per-entity counts across all discovered entities
            var allEntities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fe in fullEntities) allEntities.Add(fe.LogicalName);
            foreach (var f in forms) allEntities.Add(f.Entity);
            foreach (var v in views) allEntities.Add(v.Entity);
            foreach (var c in charts) allEntities.Add(c.Entity);
            foreach (var g in tableGrids) allEntities.Add(g.Entity);
            foreach (var a in appActions)
            {
                if (!string.IsNullOrWhiteSpace(a.ContextEntity))
                    allEntities.Add(a.ContextEntity!);
            }

            var otcByLogical = fullEntities.ToDictionary(e => e.LogicalName, e => (int?)e.ObjectTypeCode, StringComparer.OrdinalIgnoreCase);
            var perEntity = allEntities
                .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
                .Select(entity =>
                {
                    var eForms = forms.Where(f => string.Equals(f.Entity, entity, StringComparison.OrdinalIgnoreCase)).ToList();
                    var eViews = views.Where(v => string.Equals(v.Entity, entity, StringComparison.OrdinalIgnoreCase)).ToList();
                    var eCharts = charts.Count(c => string.Equals(c.Entity, entity, StringComparison.OrdinalIgnoreCase));
                    var eGrids = tableGrids.Count(g => string.Equals(g.Entity, entity, StringComparison.OrdinalIgnoreCase));
                    var eCmds = appActions.Count(a => string.Equals(a.ContextEntity, entity, StringComparison.OrdinalIgnoreCase));

                    return new UiEntityCounts(
                        Entity: entity,
                        ObjectTypeCode: otcByLogical.TryGetValue(entity, out var otc) ? otc : null,
                        IsFullEntity: fullEntitySet.Contains(entity),
                        FormsTotal: eForms.Count,
                        FormsByType: eForms.GroupBy(f => f.FormTypeName).ToDictionary(g => g.Key, g => g.Count()),
                        ViewsTotal: eViews.Count,
                        ViewsByQueryType: eViews.GroupBy(v => v.QueryTypeName).ToDictionary(g => g.Key, g => g.Count()),
                        ChartsCount: eCharts,
                        TableGridPcfCount: eGrids,
                        AppActionsCount: eCmds);
                })
                .ToList();

            var manifestPath = Path.Combine(stageDir, "ui-manifest.json");
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
            {
                solutionName,
                mode = normalizedMode,
                totals = new
                {
                    fullEntities = fullEntities.Count,
                    forms = forms.Count,
                    views = views.Count,
                    charts = charts.Count,
                    dashboards = dashboards.Count,
                    dialogs = dialogs.Count,
                    tableGridPcfs = tableGrids.Count,
                    appActions = appActions.Count,
                    ribbons = ribbons.Count,
                    appModules = appModules.Count,
                    siteMaps = explicitSiteMapIds.Count
                },
                fullEntities,
                perEntity,
                dashboards,
                dialogs,
                tableGrids,
                ribbons,
                appModules,
                appActions
            }, jsonOpts), new UTF8Encoding(false));

            var planPath = Path.Combine(stageDir, "REA-UI-PLAN.md");
            var md = BuildPlanMarkdown(
                solutionName,
                checkpointDir,
                targetEnv,
                targetSolutionName,
                perEntity,
                forms,
                views,
                charts,
                dashboards,
                dialogs,
                tableGrids,
                ribbons,
                appModules,
                appActions,
                explicitSiteMapIds.Count);
            File.WriteAllText(planPath, md, new UTF8Encoding(false));

            return new UiReverseResult(
                SolutionName: solutionName,
                Mode: normalizedMode,
                OutputDirectory: stageDir,
                ManifestPath: manifestPath,
                PlanMarkdownPath: planPath,
                CommandsFilePath: commandsFilePath,
                GridControlsFilePath: gridControlsFilePath,
                AppModulesFilePath: appModulesFilePath,
                FullEntitiesCount: fullEntities.Count,
                FormsCount: forms.Count,
                ViewsCount: views.Count,
                ChartsCount: charts.Count,
                DashboardsCount: dashboards.Count,
                DialogsCount: dialogs.Count,
                TableGridPcfCount: tableGrids.Count,
                AppActionsCount: appActions.Count,
                RibbonsCount: ribbons.Count,
                AppModulesCount: appModules.Count,
                SiteMapsCount: explicitSiteMapIds.Count,
                Ribbons: ribbons,
                PerEntitySummary: perEntity);
        }

        private static string BuildPlanMarkdown(
            string solutionName,
            string checkpointDir,
            string? targetEnv,
            string? targetSolutionName,
            IReadOnlyList<UiEntityCounts> perEntity,
            IReadOnlyList<UiFormSummary> forms,
            IReadOnlyList<UiViewSummary> views,
            IReadOnlyList<UiChartSummary> charts,
            IReadOnlyList<UiFormSummary> dashboards,
            IReadOnlyList<UiFormSummary> dialogs,
            IReadOnlyList<UiTableGridSummary> tableGrids,
            IReadOnlyList<UiRibbonSummary> ribbons,
            IReadOnlyList<UiAppModuleSummary> appModules,
            IReadOnlyList<UiAppActionSummary> appActions,
            int siteMapsCount)
        {
            var effectiveTargetEnv = string.IsNullOrWhiteSpace(targetEnv) ? "<target_env>" : targetEnv.Trim();
            var effectiveTargetSol = string.IsNullOrWhiteSpace(targetSolutionName) ? "<target_solution_name>" : targetSolutionName.Trim();
            var checkpointNormalized = Path.GetFullPath(checkpointDir).Replace('\\', '/');

            var sb = new StringBuilder();
            sb.AppendLine($"# UI Parity Reverse Plan — `{solutionName}`");
            sb.AppendLine();
            sb.AppendLine($"- **Full Entities (`isFullEntity=true`):** {perEntity.Count(e => e.IsFullEntity)}");
            sb.AppendLine($"- **Entity Forms:** {forms.Count} | **Views:** {views.Count} | **Charts:** {charts.Count} | **Table Grid PCFs:** {tableGrids.Count}");
            sb.AppendLine($"- **Dashboards:** {dashboards.Count} | **Dialogs (`type=8`):** {dialogs.Count} | **Classic Ribbons:** {ribbons.Count} | **AppModules:** {appModules.Count} | **Modern Commands (`appaction`):** {appActions.Count} | **SiteMaps:** {siteMapsCount}");
            sb.AppendLine();

            sb.AppendLine("## Per-Entity Checklist");
            foreach (var ec in perEntity)
            {
                var tag = ec.IsFullEntity ? $"fullEntity, OTC={ec.ObjectTypeCode}" : "explicit";
                sb.AppendLine($"### `{ec.Entity}` ({tag})");

                var eForms = forms.Where(f => string.Equals(f.Entity, ec.Entity, StringComparison.OrdinalIgnoreCase)).ToList();
                if (eForms.Count > 0)
                {
                    sb.AppendLine("- **Forms (Main, QuickCreate, QuickView, Card — sync display name + FormXML, never leave Card/QuickView as default `Information`):**");
                    foreach (var f in eForms)
                    {
                        var extras = new List<string>();
                        if (f.JsLibraries.Count > 0) extras.Add($"JS libs=[{string.Join(", ", f.JsLibraries)}]");
                        if (f.EventHandlerCount > 0) extras.Add($"events={f.EventHandlerCount}");
                        if (f.SubgridCount > 0) extras.Add($"subgrids={f.SubgridCount}");
                        if (f.PcfControls.Count > 0) extras.Add($"PCF=[{string.Join(", ", f.PcfControls)}]");
                        var extraText = extras.Count > 0 ? $" — {string.Join(", ", extras)}" : "";
                        var fileRef = !string.IsNullOrWhiteSpace(f.RelativeFilePath) ? $" (`{f.RelativeFilePath}`)" : "";
                        sb.AppendLine($"  - [ ] `{f.Name}` (`{f.FormTypeName}`, default={f.IsDefault}){extraText}{fileRef}");
                    }
                }

                var eViews = views.Where(v => string.Equals(v.Entity, ec.Entity, StringComparison.OrdinalIgnoreCase)).ToList();
                if (eViews.Count > 0)
                {
                    sb.AppendLine("- **Views (replay ALL custom & system-override views, deactivate/rename OOB Active/Inactive to match, and set exact `isDefault`):**");
                    foreach (var v in eViews)
                    {
                        var stateLabel = v.StateCode == 0 ? "Active" : "Inactive";
                        var fileRef = !string.IsNullOrWhiteSpace(v.RelativeFilePath) ? $" (`{v.RelativeFilePath}`)" : "";
                        sb.AppendLine($"  - [ ] `{v.Name}` (`{v.QueryTypeName}`, default={v.IsDefault}, state={stateLabel}){fileRef}");
                    }
                }

                var eCharts = charts.Where(c => string.Equals(c.Entity, ec.Entity, StringComparison.OrdinalIgnoreCase)).ToList();
                if (eCharts.Count > 0)
                {
                    sb.AppendLine("- **Charts:**");
                    foreach (var c in eCharts)
                        sb.AppendLine($"  - [ ] `{c.Name}` (default={c.IsDefault})");
                }

                var eGrids = tableGrids.Where(g => string.Equals(g.Entity, ec.Entity, StringComparison.OrdinalIgnoreCase)).ToList();
                if (eGrids.Count > 0)
                {
                    sb.AppendLine("- **Table Grid PCFs (see `03-ui/grid-controls.json`):**");
                    foreach (var g in eGrids)
                    {
                        var bindingSummary = g.Bindings.Count > 0
                            ? string.Join("; ", g.Bindings.Select(b =>
                                $"ff={b.FormFactor}:{b.ControlName}" +
                                (!string.IsNullOrWhiteSpace(b.GridCustomizerControlFullName) ? $" (Customizer={b.GridCustomizerControlFullName})" : "")))
                            : string.Join(", ", g.PcfControls);
                        sb.AppendLine($"  - [ ] Grid PCF: `{bindingSummary}`");
                    }
                }

                var eCmds = appActions.Where(a => string.Equals(a.ContextEntity, ec.Entity, StringComparison.OrdinalIgnoreCase)).ToList();
                if (eCmds.Count > 0)
                    sb.AppendLine($"- **Modern Commands (`appaction`):** {eCmds.Count} command(s) (see `commands/appactions.json`)");
                sb.AppendLine();
            }

            sb.AppendLine("## Table Grid PCF Replay Plan (`03-ui/grid-controls.json`)");
            if (tableGrids.Count == 0)
            {
                sb.AppendLine("- No Table-level Grid PCF (`CustomControlDefaultConfig`) bindings detected in source solution.");
            }
            else
            {
                sb.AppendLine("Replay AFTER PCF controls are deployed to target. Preserve all 3 `formFactor` bindings (`0=Web`, `1=Phone`, `2=Tablet`) and parameters such as `GridCustomizerControlFullName`:");
                foreach (var g in tableGrids)
                {
                    var bindingSummary = g.Bindings.Count > 0
                        ? string.Join(", ", g.Bindings.Select(b =>
                            $"ff={b.FormFactor}:{b.ControlName}" +
                            (!string.IsNullOrWhiteSpace(b.GridCustomizerControlFullName) ? $"[GridCustomizerControlFullName={b.GridCustomizerControlFullName}]" : "")))
                        : string.Join(", ", g.PcfControls);
                    sb.AppendLine($"- [ ] **`{g.Entity}`** — {bindingSummary}");
                    sb.AppendLine($"  - `manage_ui(resource='table_grid', action='bind_control', env='{effectiveTargetEnv}', entity_name='{g.Entity}', solution_name='{effectiveTargetSol}', ...)` (full XML & parameters in `{checkpointNormalized}/03-ui/grid-controls.json`)");
                }
            }
            sb.AppendLine();

            if (appModules.Count > 0)
            {
                sb.AppendLine("## AppModule Replay Plan (`03-ui/appmodules.json`)");
                sb.AppendLine("Ensure EVERY `appmodulecomponent` (Tables, Forms, Dashboards, **and ALL Views**) AND `navigationOptions` (`showHome`, `showRecents`, `showPinned`, `enableCollapsibleGroups`) are synced on target:");
                foreach (var app in appModules)
                {
                    var typeBreakdown = app.ComponentsByType.Count > 0
                        ? string.Join(", ", app.ComponentsByType.OrderBy(kv => kv.Key).Select(kv => $"type {kv.Key}={kv.Value}"))
                        : "none";
                    var navBreakdown = app.NavigationOptions.Count > 0
                        ? string.Join(", ", app.NavigationOptions.Select(kv => $"{kv.Key}={kv.Value}"))
                        : "default";
                    sb.AppendLine($"- [ ] **`{app.UniqueName}`** (`{app.Name}`) — {app.ComponentCount} component(s) [{typeBreakdown}]; navigationOptions: [{navBreakdown}]");
                }
                sb.AppendLine();
            }

            if (dashboards.Count > 0)
            {
                sb.AppendLine("## Dashboards");
                foreach (var d in dashboards)
                {
                    var fileRef = !string.IsNullOrWhiteSpace(d.RelativeFilePath) ? $" (`{d.RelativeFilePath}`)" : "";
                    sb.AppendLine($"- [ ] `{d.Name}` (`{d.FormTypeName}`){fileRef}");
                }
                sb.AppendLine();
            }

            if (dialogs.Count > 0)
            {
                sb.AppendLine("## Dialogs (`formtype=8`)");
                foreach (var d in dialogs)
                {
                    var fileRef = !string.IsNullOrWhiteSpace(d.RelativeFilePath) ? $" (`{d.RelativeFilePath}`)" : "";
                    sb.AppendLine($"- [ ] `{d.Name}`{fileRef}");
                }
                sb.AppendLine();
            }

            sb.AppendLine("## Classic Ribbon Replay Plan");
            if (ribbons.Count == 0)
            {
                sb.AppendLine("- No custom Classic Ribbon (`RibbonDiffXml`) detected in source solution.");
            }
            else
            {
                sb.AppendLine("Replay AFTER Web Resources are deployed to target:");
                foreach (var r in ribbons)
                {
                    var xmlPath = $"{checkpointNormalized}/03-ui/{r.RelativeFilePath ?? $"ribbon/{SanitizeFileName(r.Entity)}.ribbondiff.xml"}";
                    var jsInfo = r.ReferencedJsWebResources.Count > 0
                        ? $" | JS deps: [{string.Join(", ", r.ReferencedJsWebResources)}]"
                        : "";
                    sb.AppendLine($"- [ ] **`{r.Entity}`** (customActions={r.CustomActionCount}, hideActions={r.HideActionCount}, commands={r.CommandDefinitionCount}, rules={r.RuleCount}{jsInfo})");
                    sb.AppendLine($"  - `manage_commanding(resource='ribbon', action='update', env='{effectiveTargetEnv}', entity_name='{r.Entity}', solution_name='{effectiveTargetSol}', payload={{\"ribbonxml\":\"{xmlPath}\",\"publish\":false}})`");
                }
            }
            sb.AppendLine();

            sb.AppendLine("## Modern Commands (`appaction`) Replay Plan");
            if (appActions.Count == 0)
            {
                sb.AppendLine("- No Modern Commands (`appaction`) detected in source solution.");
            }
            else
            {
                var hideCommands = appActions.Where(a => a.Hidden).ToList();
                var customCommands = appActions.Where(a => !a.Hidden).ToList();
                sb.AppendLine("Replay AFTER Web Resources & Model-Driven App exist on target. Always remap `app_id` to the target Model-Driven App GUID from `id-map.json`, verify JS webresource dependencies, and preserve exact `name` + `location` pairs (e.g. `New` vs `NewRecord` vs `AddNewStandard` per `Form`/`MainGrid`/`SubGrid`/`AssociatedGrid`):");
                sb.AppendLine($"- **Hide OOB Commands (`action='hide'`):** {hideCommands.Count} command(s)");
                foreach (var h in hideCommands)
                    sb.AppendLine($"  - [ ] `{h.Name}` [location=`{h.LocationName}` ({h.Location?.ToString() ?? "?"})] on `{h.ContextEntity ?? "(global)"}` -> `manage_commanding(resource='command', action='hide', env='{effectiveTargetEnv}', entity_name='{h.ContextEntity ?? ""}', solution_name='{effectiveTargetSol}', payload={{\"name\":\"{h.Name}\",\"location\":\"{h.LocationName}\",\"app_id\":\"<remapped_target_app_id>\"}})`");
                sb.AppendLine($"- **Custom Button / Flyout / Split (`action='create'|'add_flyout'|'add_split_button'`):** {customCommands.Count} command(s)");
                foreach (var c in customCommands)
                {
                    var cmdAction = c.ActionType switch { 1 => "add_flyout", 2 => "add_split_button", _ => "create" };
                    var jsNote = !string.IsNullOrWhiteSpace(c.JsFunctionName) ? $" (JS fn=`{c.JsFunctionName}`)" : "";
                    sb.AppendLine($"  - [ ] `{c.Name}` (`{c.UniqueName ?? ""}`) [location=`{c.LocationName}` ({c.Location?.ToString() ?? "?"})] on `{c.ContextEntity ?? "(global)"}`{jsNote} -> `manage_commanding(resource='command', action='{cmdAction}', env='{effectiveTargetEnv}', entity_name='{c.ContextEntity ?? ""}', solution_name='{effectiveTargetSol}', payload={{\"location\":\"{c.LocationName}\",\"app_id\":\"<remapped_target_app_id>\", ...}})` (full spec in `commands/appactions.json`)");
                }
            }
            sb.AppendLine();

            sb.AppendLine("## Replay Order & MCP Routes");
            sb.AppendLine($"1. **Views first** (`manage_ui(resource='view', action='create'|'update', env='{effectiveTargetEnv}', solution_name='{effectiveTargetSol}', ...)`): replay Public, QuickFind, Lookup, and Associated views, recording every `oldViewId -> newViewId` into `{checkpointNormalized}/id-map.json`.");
            sb.AppendLine($"2. **Charts** (`manage_ui(resource='chart', action='create'|'update', env='{effectiveTargetEnv}', solution_name='{effectiveTargetSol}', ...)`): record `oldChartId -> newChartId` into `{checkpointNormalized}/id-map.json`.");
            sb.AppendLine($"3. **Table Grid PCFs** (`manage_ui(resource='table_grid', ...)`): bind read-only / editable grid PCF controls after PCF controls are deployed.");
            sb.AppendLine($"4. **Forms & Dialogs** (`manage_ui(resource='form'|'dialog', action='create'|'update', env='{effectiveTargetEnv}', solution_name='{effectiveTargetSol}', ...)`): remap all subgrid `<ViewId>` / `<ViewIds>` and lookup `<DefaultViewId>` / `<AvailableViewIds>` GUIDs via `{checkpointNormalized}/id-map.json`, preserving JS libraries, form events, and PCF control bindings.");
            sb.AppendLine($"5. **Dashboards** (`manage_ui(resource='dashboard', action='create'|'update', env='{effectiveTargetEnv}', solution_name='{effectiveTargetSol}', ...)`): remap every `<ViewId>` and `<VisualizationId>` via `{checkpointNormalized}/id-map.json`.");
            sb.AppendLine($"6. **Classic Ribbon & Modern Commands (`appaction`)**: replay all {ribbons.Count} Classic Ribbon entity diff(s) from `03-ui/ribbon/*.ribbondiff.xml` (`manage_commanding(resource='ribbon', action='update')`) and all {appActions.Count} `appaction` command(s) from `03-ui/commands/appactions.json` (`manage_commanding(resource='command')`) after Web Resources & Model-Driven App exist.");
            return sb.ToString();
        }

        private sealed record ComponentRow(Guid ObjectId, int ComponentType, int RootComponentBehavior);

        private static List<ComponentRow> LoadSolutionComponents(IOrganizationService orgService, Guid solutionId)
        {
            var query = new QueryExpression("solutioncomponent")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("objectid", "componenttype", "rootcomponentbehavior"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("solutionid", ConditionOperator.Equal, solutionId) }
                }
            };

            var rows = new List<ComponentRow>();
            while (true)
            {
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                {
                    foreach (var row in page.Entities)
                    {
                        var objId = row.GetAttributeValue<Guid>("objectid");
                        var compType = row.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0;
                        var behavior = row.GetAttributeValue<OptionSetValue>("rootcomponentbehavior")?.Value ?? 0;
                        if (objId != Guid.Empty)
                            rows.Add(new ComponentRow(objId, compType, behavior));
                    }
                }
                if (page == null || !page.MoreRecords) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return rows;
        }

        private static List<UiFullEntityInfo> ResolveFullEntities(IOrganizationService orgService, List<Guid> entityMetadataIds)
        {
            var resolved = new List<UiFullEntityInfo>();
            foreach (var id in entityMetadataIds)
            {
                try
                {
                    var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                    {
                        MetadataId = id,
                        EntityFilters = EntityFilters.Entity
                    });
                    var meta = resp?.EntityMetadata;
                    if (meta != null && !string.IsNullOrWhiteSpace(meta.LogicalName) && meta.ObjectTypeCode.HasValue)
                        resolved.Add(new UiFullEntityInfo(id, meta.LogicalName, meta.ObjectTypeCode.Value));
                }
                catch
                {
                    // Skip unresolvable entity metadata IDs gracefully.
                }
            }
            return resolved.OrderBy(e => e.LogicalName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<Entity> QuerySystemForms(
            IOrganizationService orgService,
            List<UiFullEntityInfo> fullEntities,
            List<Guid> explicitFormIds)
        {
            var cols = new ColumnSet("formid", "name", "objecttypecode", "type", "formxml", "description", "isdefault", "uniquename", "formactivationstate");
            var byId = new Dictionary<Guid, Entity>();

            if (fullEntities.Count > 0)
            {
                var otcs = fullEntities.Select(e => (object)e.ObjectTypeCode).ToArray();
                foreach (var row in RetrieveAllPagesSafe(orgService, "systemform", cols, "objecttypecode", otcs))
                    byId[row.Id] = row;
            }

            if (explicitFormIds.Count > 0)
            {
                foreach (var row in RetrieveInBatchesSafe(orgService, "systemform", cols, "formid", explicitFormIds))
                    byId[row.Id] = row;
            }

            return byId.Values.ToList();
        }

        private static List<Entity> QuerySavedQueries(
            IOrganizationService orgService,
            List<UiFullEntityInfo> fullEntities,
            List<Guid> explicitViewIds)
        {
            var cols = new ColumnSet("savedqueryid", "name", "returnedtypecode", "querytype", "fetchxml", "layoutxml", "isdefault", "isquickfindquery", "statecode", "description");
            var byId = new Dictionary<Guid, Entity>();

            if (fullEntities.Count > 0)
            {
                var otcs = fullEntities.Select(e => (object)e.ObjectTypeCode).ToArray();
                foreach (var row in RetrieveAllPagesSafe(orgService, "savedquery", cols, "returnedtypecode", otcs))
                    byId[row.Id] = row;
            }

            if (explicitViewIds.Count > 0)
            {
                foreach (var row in RetrieveInBatchesSafe(orgService, "savedquery", cols, "savedqueryid", explicitViewIds))
                    byId[row.Id] = row;
            }

            return byId.Values.ToList();
        }

        private static List<Entity> QueryCharts(
            IOrganizationService orgService,
            List<UiFullEntityInfo> fullEntities,
            List<Guid> explicitChartIds)
        {
            var cols = new ColumnSet("savedqueryvisualizationid", "name", "primaryentitytypecode", "isdefault", "description");
            var byId = new Dictionary<Guid, Entity>();

            if (fullEntities.Count > 0)
            {
                var otcs = fullEntities.Select(e => (object)e.ObjectTypeCode).ToArray();
                foreach (var row in RetrieveAllPagesSafe(orgService, "savedqueryvisualization", cols, "primaryentitytypecode", otcs))
                    byId[row.Id] = row;
            }

            if (explicitChartIds.Count > 0)
            {
                foreach (var row in RetrieveInBatchesSafe(orgService, "savedqueryvisualization", cols, "savedqueryvisualizationid", explicitChartIds))
                    byId[row.Id] = row;
            }

            return byId.Values.ToList();
        }

        private static List<Entity> QueryTableGridConfigs(IOrganizationService orgService, List<UiFullEntityInfo> allSolutionEntities)
        {
            if (allSolutionEntities.Count == 0) return [];
            var cols = new ColumnSet("customcontroldefaultconfigid", "primaryentitytypecode", "controldescriptionxml");
            var byId = new Dictionary<Guid, Entity>();

            var otcs = allSolutionEntities.Select(e => (object)e.ObjectTypeCode).Distinct().ToArray();
            foreach (var row in RetrieveAllPagesSafe(orgService, "customcontroldefaultconfig", cols, "primaryentitytypecode", otcs))
                byId[row.Id] = row;

            // Also query by logical name string in case the org/SDK expects entity logical name for primaryentitytypecode
            if (byId.Count == 0)
            {
                var logicalNames = allSolutionEntities.Select(e => (object)e.LogicalName).Distinct().ToArray();
                foreach (var row in RetrieveAllPagesSafe(orgService, "customcontroldefaultconfig", cols, "primaryentitytypecode", logicalNames))
                    byId[row.Id] = row;
            }

            return byId.Values.ToList();
        }

        private static (List<UiAppModuleSummary> Summaries, List<object> Payload) QueryAppModules(
            IOrganizationService orgService,
            List<Guid> appModuleIds)
        {
            if (appModuleIds.Count == 0)
                return ([], []);

            var appCols = new ColumnSet("appmoduleid", "appmoduleidunique", "uniquename", "name", "description", "configxml", "navigationtype", "clienttype");
            var appEntities = RetrieveInBatchesSafe(orgService, "appmodule", appCols, "appmoduleid", appModuleIds);
            if (appEntities.Count == 0)
                return ([], []);

            var appIds = appEntities.Select(a => (object)a.Id).ToArray();
            var compCols = new ColumnSet("appmodulecomponentid", "appmoduleidunique", "objectid", "componenttype", "rootappmodulecomponentid");
            var uniqueIds = appEntities
                .Select(a => a.GetAttributeValue<Guid>("appmoduleidunique"))
                .Where(g => g != Guid.Empty)
                .Select(g => (object)g)
                .ToArray();
            var compRows = uniqueIds.Length > 0
                ? RetrieveAllPagesSafe(orgService, "appmodulecomponent", compCols, "appmoduleidunique", uniqueIds)
                : RetrieveAllPagesSafe(orgService, "appmodulecomponent", compCols, "appmoduleidunique", appIds);

            var settingCols = new ColumnSet("appsettingid", "parentappmoduleid", "uniquename", "value");
            var settingRows = RetrieveAllPagesSafe(orgService, "appsetting", settingCols, "parentappmoduleid", appIds);

            var summaries = new List<UiAppModuleSummary>();
            var payload = new List<object>();

            foreach (var app in appEntities.OrderBy(a => a.GetAttributeValue<string>("uniquename") ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var uniqueId = app.GetAttributeValue<Guid>("appmoduleidunique");
                var effectiveKey = uniqueId != Guid.Empty ? uniqueId : app.Id;
                var comps = compRows.Where(c =>
                {
                    var refId = c.Attributes.TryGetValue("appmoduleidunique", out var raw)
                        ? (raw is EntityReference er ? er.Id : raw is Guid g ? g : Guid.Empty)
                        : Guid.Empty;
                    return refId == effectiveKey || refId == app.Id;
                }).ToList();

                var byType = comps
                    .GroupBy(c => c.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0)
                    .ToDictionary(g => g.Key, g => g.Count());

                var navOpts = ParseAppModuleNavigationOptions(app.GetAttributeValue<string>("configxml"));
                foreach (var s in settingRows.Where(r => r.GetAttributeValue<EntityReference>("parentappmoduleid")?.Id == app.Id))
                {
                    var sName = s.GetAttributeValue<string>("uniquename")?.Trim();
                    var sVal = s.GetAttributeValue<string>("value")?.Trim();
                    if (!string.IsNullOrWhiteSpace(sName) && sVal != null)
                        navOpts[sName] = sVal;
                }

                var uniqueName = app.GetAttributeValue<string>("uniquename")?.Trim() ?? app.Id.ToString("D");
                var displayName = app.GetAttributeValue<string>("name")?.Trim() ?? uniqueName;

                summaries.Add(new UiAppModuleSummary(app.Id, uniqueName, displayName, comps.Count, byType, navOpts));
                payload.Add(new
                {
                    appModuleId = app.Id,
                    appModuleIdUnique = effectiveKey,
                    uniqueName,
                    name = displayName,
                    navigationOptions = navOpts,
                    componentsByType = byType,
                    components = comps.Select(c => new
                    {
                        objectId = c.GetAttributeValue<Guid>("objectid"),
                        componentType = c.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0
                    }).ToList()
                });
            }

            return (summaries, payload);
        }

        private static Dictionary<string, string> ParseAppModuleNavigationOptions(string? configXml)
        {
            var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(configXml)) return opts;
            try
            {
                var doc = XDocument.Parse(configXml);
                foreach (var key in new[] { "showHome", "showRecents", "showPinned", "enableCollapsibleGroups" })
                {
                    var el = doc.Descendants().FirstOrDefault(e => string.Equals(e.Name.LocalName, key, StringComparison.OrdinalIgnoreCase));
                    if (el != null && !string.IsNullOrWhiteSpace(el.Value))
                        opts[key] = el.Value.Trim();
                }
            }
            catch
            {
                // Ignore malformed configxml
            }
            return opts;
        }

        internal static List<UiTableGridBinding> ParseTableGridBindings(string xml)
        {
            var bindings = new List<UiTableGridBinding>();
            if (string.IsNullOrWhiteSpace(xml)) return bindings;
            try
            {
                var doc = XDocument.Parse(xml);
                foreach (var cc in doc.Descendants("customControl"))
                {
                    var name = cc.Attribute("name")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    if (!int.TryParse(cc.Attribute("formFactor")?.Value?.Trim(), out var ff))
                        ff = -1;

                    var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    string? customizer = null;
                    var paramsEl = cc.Element("parameters");
                    if (paramsEl != null)
                    {
                        foreach (var p in paramsEl.Elements())
                        {
                            var val = p.Value?.Trim() ?? "";
                            if (!string.IsNullOrWhiteSpace(val))
                                parameters[p.Name.LocalName] = val;
                            if (string.Equals(p.Name.LocalName, "GridCustomizerControlFullName", StringComparison.OrdinalIgnoreCase) &&
                                !string.IsNullOrWhiteSpace(val))
                            {
                                customizer = val;
                            }
                        }
                    }
                    bindings.Add(new UiTableGridBinding(ff, name, customizer, parameters));
                }
            }
            catch
            {
                // Ignore malformed controldescriptionxml
            }
            return bindings;
        }

        private static string MapAppActionLocationName(int? location) => location switch
        {
            0 => "Form",
            1 => "MainGrid",
            2 => "SubGrid",
            3 => "AssociatedGrid",
            4 => "QuickForm",
            5 => "Global",
            _ => location.HasValue ? $"Location_{location.Value}" : "Unknown"
        };

        private static HashSet<int> ResolveAppActionComponentTypes(IOrganizationService orgService)
        {
            var types = new HashSet<int>();
            // 1. Dynamic resolution via solutioncomponentdefinition (primaryentityname = 'appaction')
            try
            {
                var defs = SolutionComponentDefinitions.Get(orgService);
                foreach (var kv in defs)
                {
                    if (string.Equals(kv.Value.PrimaryEntityName, "appaction", StringComparison.OrdinalIgnoreCase))
                        types.Add(kv.Key);
                }
            }
            catch
            {
                // Fallback below when solutioncomponentdefinition is unavailable.
            }

            // 2. Dynamic resolution via EntityMetadata.ObjectTypeCode for 'appaction'
            if (types.Count == 0)
            {
                try
                {
                    var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                    {
                        LogicalName = "appaction",
                        EntityFilters = EntityFilters.Entity
                    });
                    if (resp?.EntityMetadata?.ObjectTypeCode is int otc && otc > 0)
                        types.Add(otc);
                }
                catch
                {
                    // Fallback below.
                }
            }

            // 3. Fallback constant (10358) when running against minimal mocks that don't seed solutioncomponentdefinition
            if (types.Count == 0)
                types.Add(AppActionComponentType);

            return types;
        }

        private static List<Entity> QueryAppActions(IOrganizationService orgService, List<Guid> explicitAppActionIds)
        {
            if (explicitAppActionIds.Count == 0) return [];
            var cols = new ColumnSet(
                "appactionid", "name", "uniquename", "buttonlabeltext",
                "context", "contextvalue", "contextentity",
                "location", "type", "hidden", "isdisabled", "origin",
                "sequence", "buttonsequencepriority",
                "fonticon", "iconwebresourceid", "buttontooltiptitle", "buttontooltipdescription",
                "onclickeventtype", "onclickeventjavascriptfunctionname", "onclickeventjavascriptwebresourceid", "onclickeventjavascriptparameters",
                "onclickeventformulacomponentlibrary", "onclickeventformulacomponentlibraryid", "onclickeventformulacomponentname", "onclickeventformulafunctionname",
                "visibilitytype", "visibilityformulacomponentlibrary", "visibilityformulacomponentlibraryid", "visibilityformulacomponentname", "visibilityformulafunctionname",
                "appmoduleid", "parentappactionid");
            return RetrieveInBatchesSafe(orgService, "appaction", cols, "appactionid", explicitAppActionIds);
        }

        private static string? ResolveAppActionContextEntity(Entity a)
        {
            var cv = a.GetAttributeValue<string>("contextvalue")?.Trim();
            if (!string.IsNullOrWhiteSpace(cv))
                return cv;
            if (a.Attributes.TryGetValue("contextentity", out var raw) && raw != null)
            {
                if (raw is string s && !string.IsNullOrWhiteSpace(s))
                    return s.Trim();
                if (raw is EntityReference er && !string.IsNullOrWhiteSpace(er.Name))
                    return er.Name.Trim();
            }
            return null;
        }

        private static Guid? ResolveAppActionAppModuleId(Entity a)
        {
            if (a.Attributes.TryGetValue("appmoduleid", out var raw) && raw != null)
            {
                if (raw is EntityReference er && er.Id != Guid.Empty) return er.Id;
                if (raw is Guid g && g != Guid.Empty) return g;
            }
            if (a.Attributes.TryGetValue("appmoduleuniqueid", out var legacy) && legacy != null)
            {
                if (legacy is EntityReference er && er.Id != Guid.Empty) return er.Id;
                if (legacy is Guid g && g != Guid.Empty) return g;
            }
            return null;
        }

        private static List<Entity> RetrieveInBatchesSafe(
            IOrganizationService orgService,
            string entityName,
            ColumnSet columns,
            string idAttribute,
            List<Guid> ids)
        {
            var all = new List<Entity>();
            var seen = new HashSet<Guid>();
            const int batchSize = 500;
            for (var i = 0; i < ids.Count; i += batchSize)
            {
                var batch = ids.Skip(i).Take(batchSize).Cast<object>().ToArray();
                foreach (var row in RetrieveAllPagesSafe(orgService, entityName, columns, idAttribute, batch))
                {
                    if (row.Id == Guid.Empty || seen.Add(row.Id))
                        all.Add(row);
                }
            }
            return all;
        }

        private static List<Entity> RetrieveAllPagesSafe(
            IOrganizationService orgService,
            string entityName,
            ColumnSet columns,
            string filterAttribute,
            object[] filterValues)
        {
            if (filterValues.Length == 0) return [];
            var results = new List<Entity>();
            var seen = new HashSet<Guid>();
            try
            {
                var query = new QueryExpression(entityName)
                {
                    NoLock = true,
                    ColumnSet = columns,
                    PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression(filterAttribute, ConditionOperator.In, filterValues) }
                    }
                };
                while (true)
                {
                    var page = orgService.RetrieveMultiple(query);
                    if (page?.Entities != null)
                    {
                        foreach (var row in page.Entities)
                        {
                            if (row.Id == Guid.Empty || seen.Add(row.Id))
                                results.Add(row);
                        }
                    }
                    if (page == null || !page.MoreRecords) break;
                    query.PageInfo.PageNumber++;
                    query.PageInfo.PagingCookie = page.PagingCookie;
                }
            }
            catch
            {
                // Degrade gracefully when an org lacks a UI table or specific attribute.
            }
            return results;
        }

        private static string ResolveEntityKey(Entity row, string attrName, Dictionary<int, string> otcToLogical)
        {
            if (row.Attributes.TryGetValue(attrName, out var raw) && raw != null)
            {
                if (raw is int otc && otcToLogical.TryGetValue(otc, out var mapped))
                    return mapped;
                if (raw is string s && !string.IsNullOrWhiteSpace(s))
                {
                    if (int.TryParse(s.Trim(), out var parsedOtc) && otcToLogical.TryGetValue(parsedOtc, out var mappedFromStr))
                        return mappedFromStr;
                    return s.Trim().ToLowerInvariant();
                }
            }
            return "none";
        }

        private sealed record ParsedFormInfo(
            IReadOnlyList<string> JsLibraries,
            int EventHandlerCount,
            int SubgridCount,
            IReadOnlyList<string> PcfControls);

        private static ParsedFormInfo ParseFormXml(string formXml)
        {
            if (string.IsNullOrWhiteSpace(formXml))
                return new ParsedFormInfo([], 0, 0, []);
            try
            {
                var doc = XDocument.Parse(formXml);
                var libs = doc.Descendants("Library")
                    .Select(e => e.Attribute("name")?.Value?.Trim())
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Cast<string>()
                    .ToList();

                var handlers = doc.Descendants("Handler").Count();

                var subgrids = doc.Descendants("control")
                    .Count(c => string.Equals(c.Attribute("classid")?.Value?.Trim(), SubgridClassId, StringComparison.OrdinalIgnoreCase));

                var pcfs = ExtractPcfControlNames(doc);
                return new ParsedFormInfo(libs, handlers, subgrids, pcfs);
            }
            catch
            {
                return new ParsedFormInfo([], 0, 0, []);
            }
        }

        private static IReadOnlyList<string> ExtractPcfControlNames(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return [];
            try { return ExtractPcfControlNames(XDocument.Parse(xml)); }
            catch { return []; }
        }

        private static IReadOnlyList<string> ExtractPcfControlNames(XDocument doc) =>
            doc.Descendants("customControl")
                .Select(e => e.Attribute("name")?.Value?.Trim())
                .Where(n => !string.IsNullOrWhiteSpace(n) && !n.StartsWith("MscrmControls.", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();

        private static string SanitizeFileName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "item";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            foreach (var ch in raw.Trim())
                sb.Append(Array.IndexOf(invalid, ch) >= 0 || ch is '/' or '\\' ? '_' : ch);
            var cleaned = sb.ToString().Trim('.', ' ');
            return string.IsNullOrWhiteSpace(cleaned) ? "item" : cleaned;
        }

        private static string MakeUniqueFileName(string scopeKey, string fileName, Dictionary<string, HashSet<string>> usedByScope)
        {
            if (!usedByScope.TryGetValue(scopeKey, out var used))
            {
                used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                usedByScope[scopeKey] = used;
            }
            if (used.Add(fileName)) return fileName;
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var ext = Path.GetExtension(fileName);
            var n = 2;
            while (true)
            {
                var candidate = $"{stem}_{n}{ext}";
                if (used.Add(candidate)) return candidate;
                n++;
            }
        }

        private static string ResolveSafeChildPath(string canonicalRoot, string fileName)
        {
            var root = Path.GetFullPath(canonicalRoot);
            var combined = Path.GetFullPath(Path.Combine(root, fileName));
            var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"UI artifact path '{combined}' escapes root '{root}'.");
            return combined;
        }

        private static string MapFormTypeName(int typeCode) => typeCode switch
        {
            0 => "Dashboard",
            2 => "Main",
            5 => "MobileExpress",
            6 => "QuickView",
            7 => "QuickCreate",
            8 => "Dialog",
            10 => "InteractionCentricDashboard",
            11 => "Card",
            12 => "MainInteractionCentric",
            13 => "PowerBIDashboard",
            _ => $"FormType_{typeCode}"
        };

        private static string MapQueryTypeName(int queryType) => queryType switch
        {
            0 => "Public",
            1 => "AdvancedFind",
            2 => "Associated",
            4 => "QuickFind",
            16 => "SubGrid",
            64 => "Lookup",
            1024 => "Offline",
            _ => $"QueryType_{queryType}"
        };
    }
}
