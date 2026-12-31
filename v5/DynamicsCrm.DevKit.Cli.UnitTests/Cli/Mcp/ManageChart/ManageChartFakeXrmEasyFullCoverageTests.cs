using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using ModelContextProtocol.Protocol;
using FakeXrmEasy.Abstractions;
using FakeXrmEasy.Middleware;
using FakeXrmEasy.Middleware.Crud;
using FakeXrmEasy.Middleware.Messages;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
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
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageChart;

/// <summary>
/// FakeXrmEasy-driven coverage for ManageChartTool (HandleList/Detail/Create/Update/
/// Rename/SetDefault/Delete/Undo plus measures/filter parsing and builders). Metadata and
/// publish requests go through the ChartOrgService decorator; mutations hit FakeXrmEasy.
/// </summary>
[TestClass]
public sealed class ManageChartFakeXrmEasyFullCoverageTests
{
    private IDisposable _cwdScope = null!;
    private string _tempDir = null!;

    private IXrmFakedContext _ctx = null!;
    private ChartOrgService _service = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-chart-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _cwdScope = DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.WorkspaceFolderHelper.OverrideCurrentDirectory(_tempDir);

        _ctx = MiddlewareBuilder.New()
            .AddCrud()
            .AddFakeMessageExecutors()
            .UseCrud()
            .UseMessages()
            .SetLicense(FakeXrmEasy.Abstractions.Enums.FakeXrmEasyLicense.RPL_1_5)
            .Build();
        _ctx.GetOrganizationService().Create(new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 });

        _service = new ChartOrgService(_ctx.GetOrganizationService());
        _service.Entities.Add(MakeEntityMetadata("account", "Account", "accountid", "name", 1));
    }

    [TestCleanup]
    public void Cleanup()
    {
        _cwdScope?.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private ManageChartTool NewTool(bool dryRun = false) =>
        new(_service, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(false, bypassElicitation: true));

    private static void Set(object target, string property, object value) =>
        target.GetType().GetProperty(property)!.SetValue(target, value);

    private static EntityMetadata MakeEntityMetadata(string logical, string display, string idAttr, string nameAttr, int otc)
    {
        var name = new StringAttributeMetadata { LogicalName = nameAttr, SchemaName = nameAttr, DisplayName = MakeLabel("Name") };
        var meta = new EntityMetadata { MetadataId = Guid.NewGuid(), LogicalName = logical, SchemaName = display, DisplayName = MakeLabel(display) };
        Set(meta, "PrimaryIdAttribute", idAttr);
        Set(meta, "PrimaryNameAttribute", nameAttr);
        Set(meta, "ObjectTypeCode", otc);
        Set(meta, "Attributes", new AttributeMetadata[] { name });
        return meta;
    }

    private static Label MakeLabel(string text) =>
        new(text, 1033) { UserLocalizedLabel = new LocalizedLabel(text, 1033) };

    private const string DataXml =
        "<datadefinition><fetchcollection><fetch mapping=\"logical\" aggregate=\"true\"><entity name=\"account\">" +
        "<attribute alias=\"aggregate_column\" name=\"importsequencenumber\" aggregate=\"count\" />" +
        "<attribute groupby=\"true\" alias=\"groupby_column\" name=\"statecode\" />" +
        "</entity></fetch></fetchcollection><categorycollection><category><measurecollection>" +
        "<measure alias=\"aggregate_column\" /></measurecollection></category></categorycollection></datadefinition>";

    private const string PieXml = "<Chart><Series><Series ChartType=\"Pie\" Name=\"aggregate_column\"/></Series></Chart>";

    private Guid SeedChart(string name, bool isDefault = false, string entity = "account",
        string? description = "seeded chart", string dataXml = DataXml, string presentationXml = PieXml,
        bool? isManaged = false, bool? canBeDeleted = true)
    {
        var id = Guid.NewGuid();
        var chart = new Entity("savedqueryvisualization", id)
        {
            ["savedqueryvisualizationid"] = id,
            ["name"] = name,
            ["primaryentitytypecode"] = entity,
            ["isdefault"] = isDefault,
            ["description"] = description,
            ["datadescription"] = dataXml,
            ["presentationdescription"] = presentationXml
        };
        if (isManaged.HasValue)
            chart["ismanaged"] = isManaged.Value;
        if (canBeDeleted.HasValue)
            chart["canbedeleted"] = new BooleanManagedProperty(canBeDeleted.Value);
        _ctx.GetOrganizationService().Create(chart);
        return id;
    }

    private static string Text(CallToolResult r) => r.GetText();

    // ──────────────────────────────────────────────
    // list
    // ──────────────────────────────────────────────

    [TestMethod]
    [DataRow("create", null, false)]
    [DataRow("create", true, false)]
    [DataRow("create", false, false)]
    [DataRow("create", true, true)]
    [DataRow("update", null, false)]
    [DataRow("update", true, false)]
    [DataRow("update", false, false)]
    [DataRow("update", true, true)]
    [DataRow("rename", null, false)]
    [DataRow("rename", true, false)]
    [DataRow("rename", false, false)]
    [DataRow("rename", true, true)]
    [DataRow("set_default", null, false)]
    [DataRow("set_default", true, false)]
    [DataRow("set_default", false, false)]
    [DataRow("set_default", true, true)]
    public async Task ChartRouter_DistinguishesFailureFromSkip(string action, bool? publish, bool fail)
    {
        var id = SeedChart("Original");
        if (fail) _service.PublishError = new InvalidOperationException("Publish fault");
        var tool = new ManageUiTool(Infrastructure.DraftFixture.Resolver(_service));
        var payload = new System.Text.Json.Nodes.JsonObject();
        if (publish.HasValue) payload["publish"] = publish.Value;
        if (action == "create") payload["confirmed"] = true;
        if (action == "update") payload["description"] = "Edited draft";
        var result = await tool.InvokeAsync(resource: "chart", action: action, entity_name: "account",
            id: action == "create" ? null : id.ToString(),
            name: action is "rename" or "create" ? "New name" : null, payload: payload);
        Assert.IsFalse(result.IsError == true, Text(result));
        var data = result.StructuredContent!.Value;
        Assert.AreEqual(publish != false && !fail, data.GetProperty("published").GetBoolean(), Text(result));
        Assert.AreEqual(publish == false ? 0 : 1, _service.Publishes);
        Assert.AreEqual(fail, data.GetProperty("status").GetString()!.EndsWith("_publish_failed"));
        Assert.AreEqual(publish == false, Text(result).Contains("publish=false"));
    }

    [TestMethod]
    public async Task List_NoCharts_ReturnsZero()
    {
        var result = await NewTool().manage_chart(null!, "list", "account");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Found 0 system chart(s) for 'account'");
    }

    [TestMethod]
    public async Task List_AllEntities_NoFilter()
    {
        SeedChart("Any Chart");
        var result = await NewTool().manage_chart(null!, "list", "");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "across all entities");
    }

    [TestMethod]
    public async Task List_WithCharts_ReturnsEntries()
    {
        SeedChart("Leads By Source");
        SeedChart("Revenue Chart");
        var result = await NewTool().manage_chart(null!, "list", "account");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Found 2 system chart(s) for 'account'");
    }

    [TestMethod]
    public async Task List_DisplayNameEntity_Resolves()
    {
        SeedChart("Disp Chart");
        var result = await NewTool().manage_chart(null!, "list", "Account");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Found 1 system chart(s) for 'account'");
    }

    // ──────────────────────────────────────────────
    // detail
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Detail_ById_Found()
    {
        var id = SeedChart("Detail Chart");
        var result = await NewTool().manage_chart(null!, "detail", "account", chart_id: id.ToString());
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "'Detail Chart'");
        StringAssert.Contains(Text(result), "datadescription/presentationdescription in structuredContent");
    }

    [TestMethod]
    public async Task Detail_ByName_NotFound_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "detail", "account", chart_name: "nope");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "No chart found matching name 'nope'");
    }

    [TestMethod]
    public async Task Detail_NoIdNoName_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "detail", "account");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Either chart_id or chart_name must be provided");
    }

    [TestMethod]
    public async Task Detail_ByName_Found()
    {
        SeedChart("Name Detail Chart", entity: "contact");
        var accountChart = SeedChart("Name Detail Chart");
        var result = await NewTool().manage_chart(null!, "detail", "account", chart_name: "Name Detail Chart");
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(accountChart.ToString(), result.StructuredContent!.Value.GetProperty("chartId").GetString());
        StringAssert.Contains(Text(result), "'Name Detail Chart'");
    }

    // ──────────────────────────────────────────────
    // create
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Create_MissingEntity_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "", chart_name: "X");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "entity_name is required when action='create'");
    }

    [TestMethod]
    public async Task Create_MissingChartName_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "chart_name is required when action='create'");
    }

    [TestMethod]
    public async Task Create_UnknownEntity_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "nosuchentity", chart_name: "X");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Use inspect_metadata(resource='tables') to list entities");
    }

    [TestMethod]
    public async Task Create_PieDefault_NeedsConfirmation()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "My Pie");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "not created — confirmation required");
        StringAssert.Contains(Text(result), "type=Pie (default)");
        StringAssert.Contains(Text(result), "category=statecode (default)");
        StringAssert.Contains(Text(result), "legend=importsequencenumber/count (default)");
        Assert.AreEqual(0, _service.Creates);
    }

    [TestMethod]
    public async Task Create_PieConfirmed_CreatesChart()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "My Pie 2", confirmed: true);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Created chart 'My Pie 2'");
        StringAssert.Contains(Text(result), "type=Pie");
        Assert.AreEqual(1, _service.Creates);
        Assert.IsTrue(_service.Publishes >= 1);
    }

    [TestMethod]
    public async Task Create_ExplicitChartType_NoConfirmationNeeded()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "My Column",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "importsequencenumber", aggregate_type: "count");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Created chart 'My Column'");
    }

    [TestMethod]
    public async Task Create_MultiMeasure_NeedsConfirmation_DefaultsToColumn()
    {
        const string measures = "importsequencenumber:count; name:countcolumn:Names";
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Multi", measures: measures);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "not created — confirmation required");
        StringAssert.Contains(Text(result), "type=Column (default)");
        StringAssert.Contains(Text(result), "measures=[importsequencenumber:count; name:countcolumn:Names]");
    }

    [TestMethod]
    public async Task Create_MultiMeasureConfirmed_Creates()
    {
        const string measures = "importsequencenumber:count; name:countcolumn:Names";
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Multi 2", measures: measures, confirmed: true);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Created chart 'Multi 2'");
        Assert.AreEqual(1, _service.Creates);
    }

    [TestMethod]
    public async Task Create_MultiMeasureSingleMeasureType_ReturnsError()
    {
        const string measures = "importsequencenumber:count; name:count";
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Bad Multi", measures: measures, chart_type: "Pie", confirmed: true);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "supports a single measure");
    }

    [TestMethod]
    public async Task Create_MeasuresWithAggregateColumn_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Amb", measures: "name:count", aggregate_column: "name");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "measures cannot be combined with aggregate_column");
    }

    [TestMethod]
    public async Task Create_MeasuresWithNonCountAggregateType_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Amb2", measures: "name:count", aggregate_type: "sum");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "measures cannot be combined with aggregate_type");
    }

    [TestMethod]
    public async Task Create_MeasuresSegmentMissingColon_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Bad Seg", measures: "namecount", confirmed: true);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "measures segment 'namecount' is invalid");
    }

    [TestMethod]
    public async Task Create_MeasuresInvalidColumn_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Bad Col", measures: "Bad Column:count", confirmed: true);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "not a valid column logical name");
    }

    [TestMethod]
    public async Task Create_MeasuresInvalidAggregateType_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Bad Agg", measures: "name:median", confirmed: true);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "measures aggregate type 'median' is invalid");
    }

    [TestMethod]
    public async Task Create_MeasuresEmptyAfterTrim_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Empty Seg", measures: " ; ; ", confirmed: true);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "measures did not contain any valid segment");
    }

    [TestMethod]
    public async Task Create_FilterInvalidSegment_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Bad Filter", filter: "statecode ??? 0");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "filter segment 'statecode ??? 0' is invalid");
    }

    [TestMethod]
    public async Task Create_FilterEmptyInList_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Bad In", filter: "industrycode in ()");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "empty value list for 'in'");
    }

    [TestMethod]
    public async Task Create_WithFilter_NeedsConfirmation_ThenCreates()
    {
        var first = await NewTool().manage_chart(null!, "create", "account", chart_name: "Filtered",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "name", aggregate_type: "count",
            filter: "statecode=0; industrycode in (1,2); name like (A%); description not-null; createdon null");
        Assert.IsFalse(first.IsError == true);
        StringAssert.Contains(Text(first), "not created — confirmation required");
        StringAssert.Contains(Text(first), "filter=[statecode=0; industrycode in (1,2); namelike(A%); description not-null; createdon null]");

        var second = await NewTool().manage_chart(null!, "create", "account", chart_name: "Filtered 2",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "name", aggregate_type: "count",
            filter: "statecode=0", confirmed: true);
        Assert.IsFalse(second.IsError == true);
        StringAssert.Contains(Text(second), "Created chart 'Filtered 2'");
        StringAssert.Contains(Text(second), "filter=[statecode=0]");
        Assert.AreEqual(1, _service.Creates);
    }

    [TestMethod]
    public async Task Create_FilterInvalidField_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Bad Field", chart_type: "Column", filter: "Bad Field=1", confirmed: true);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "filter field 'bad field' is not a valid column logical name");
    }

    [TestMethod]
    public async Task Create_FilterEmptyValue_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Empty Val", chart_type: "Column", filter: "statecode=", confirmed: true);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "has an empty value");
    }

    [TestMethod]
    public async Task Create_CustomPresentationInvalidChartType_ReturnsValidationError()
    {
        const string badPres = "<Chart><Series><Series ChartType=\"Circular\"/></Series></Chart>";
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Bad Type",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "name",
            presentationdescription: badPres);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Unsupported ChartType 'Circular'");
    }

    [TestMethod]
    public async Task Create_ValidateFalse_SkipsValidation()
    {
        const string badPres = "<Chart><Series><Series ChartType=\"Circular\"/></Series></Chart>";
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "No Valid",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "name",
            presentationdescription: badPres, validate: false);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Created chart 'No Valid'");
    }

    [TestMethod]
    public async Task Create_UnknownChartType_LoadsColumnTemplateFallback()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Custom Type",
            chart_type: "Hypercube", group_by_column: "statecode", aggregate_column: "name", confirmed: true);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "type=Hypercube");
    }

    [TestMethod]
    public async Task Create_PresentationFromFile_Resolves()
    {
        var presPath = Path.Combine(_tempDir, "custom.chart.xml");
        await File.WriteAllTextAsync(presPath, "<Chart><Series><Series ChartType=\"Column\" Name=\"aggregate_column\"/></Series></Chart>");
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "File Pres",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "name",
            presentationdescription: presPath, confirmed: true);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Created chart 'File Pres'");
    }

    [TestMethod]
    public async Task Create_UnknownSolution_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Sol Chart",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "name",
            solution_name: "nosuchsolution", confirmed: true);
        Assert.IsTrue(result.IsError == true);
    }

    [TestMethod]
    public async Task Create_DryRun_NoMutation()
    {
        var result = await NewTool(dryRun: true).manage_chart(null!, "create", "account", chart_name: "Dry Pie", confirmed: true);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "[DryRun]");
        StringAssert.Contains(Text(result), "Would CREATE system chart 'Dry Pie' (Pie)");
        Assert.AreEqual(0, _service.Creates);
    }

    [TestMethod]
    public async Task Create_NoPublish_SkipsPublish()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "No Pub",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "name", publish: false, confirmed: true);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Not published (publish=false)");
        Assert.AreEqual(0, _service.Publishes);
    }

    [TestMethod]
    public async Task Create_DonutType_NormalizesTemplate()
    {
        var result = await NewTool().manage_chart(null!, "create", "account", chart_name: "Donut Chart",
            chart_type: "Donut", group_by_column: "statecode", aggregate_column: "name", confirmed: true);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "type=Doughnut"); // Donut normalized
    }

    // ──────────────────────────────────────────────
    // update
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Update_ByChartName_RebuildData_CreatesBackup()
    {
        var id = SeedChart("Upd Chart");
        var result = await NewTool().manage_chart(null!, "update", "account", chart_name: "Upd Chart",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "name", aggregate_type: "count");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Updated chart 'Upd Chart'");
        StringAssert.Contains(Text(result), "Backup saved");
        Assert.AreEqual(1, _service.Updates);
        Assert.IsTrue(Directory.Exists(Path.Combine(_tempDir, ".devkit", "default", "chart", "account")));
    }

    [TestMethod]
    public async Task Update_NotFound_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "update", "account", chart_name: "ghost");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "No chart found matching name 'ghost'");
    }

    [TestMethod]
    public async Task Update_DryRun_NoMutation()
    {
        SeedChart("Dry Upd");
        var result = await NewTool(dryRun: true).manage_chart(null!, "update", "account", chart_name: "Dry Upd",
            chart_type: "Column", group_by_column: "statecode", aggregate_column: "name");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "[DryRun]");
        Assert.AreEqual(0, _service.Updates);
    }

    [TestMethod]
    public async Task Update_MultiMeasure_SingleMeasureCurrentType_ReturnsError()
    {
        SeedChart("Pie Multi"); // seeded pres has ChartType="Pie"
        var result = await NewTool().manage_chart(null!, "update", "account", chart_name: "Pie Multi", measures: "name:count; importsequencenumber:count");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Chart type 'Pie' supports a single measure");
    }

    [TestMethod]
    public async Task Update_MultiMeasure_ExplicitColumn_Succeeds()
    {
        SeedChart("Multi Upd");
        var result = await NewTool().manage_chart(null!, "update", "account", chart_name: "Multi Upd",
            chart_type: "Column", measures: "name:count:Names; importsequencenumber:count:Seq");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Updated chart 'Multi Upd'");
        Assert.AreEqual(1, _service.Updates);
    }

    [TestMethod]
    public async Task Update_MeasuresWithoutType_RebuildsPresentationKeepingCurrentType()
    {
        SeedChart("Keep Type");
        var result = await NewTool().manage_chart(null!, "update", "account", chart_name: "Keep Type", measures: "name:count; importsequencenumber:countcolumn");
        Assert.IsTrue(result.IsError == true); // current type is Pie — single measure guard fires
    }

    [TestMethod]
    public async Task Update_PresXmlOverride_Updates()
    {
        SeedChart("Pres Override");
        var presPath = Path.Combine(_tempDir, "upd.chart.xml");
        await File.WriteAllTextAsync(presPath, "<Chart><Series><Series ChartType=\"Bar\" Name=\"aggregate_column\"/></Series></Chart>");
        var result = await NewTool().manage_chart(null!, "update", "account", chart_name: "Pres Override", presentationdescription: presPath);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Updated chart 'Pres Override'");
    }

    [TestMethod]
    public async Task Update_WithSolution_UnknownSolution_ReturnsError()
    {
        SeedChart("Upd Sol");
        var result = await NewTool().manage_chart(null!, "update", "account", chart_name: "Upd Sol", solution_name: "nosuchsolution");
        Assert.IsTrue(result.IsError == true);
    }

    [TestMethod]
    public async Task Update_InvalidCustomPres_ReturnsValidationError()
    {
        SeedChart("Bad Pres Upd");
        var result = await NewTool().manage_chart(null!, "update", "account", chart_name: "Bad Pres Upd",
            presentationdescription: "<Chart><Series><Series ChartType=\"Nope\"/></Series></Chart>");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Unsupported ChartType 'Nope'");
    }

    [TestMethod]
    [DataRow("Pie")]
    [DataRow("StackedColumn")]
    public async Task Update_DescriptionOnly_PreservesExistingChartXml(string chartType)
    {
        var dataXml = DataXml.Replace("name=\"importsequencenumber\" aggregate=\"count\"", "name=\"revenue\" aggregate=\"sum\"")
            .Replace("</entity>", "<filter><condition attribute=\"statecode\" operator=\"eq\" value=\"0\" /></filter></entity>");
        var presentationXml = PieXml.Replace("ChartType=\"Pie\"", $"ChartType=\"{chartType}\"");
        var id = SeedChart("Revenue Chart", dataXml: dataXml, presentationXml: presentationXml);

        var result = await NewTool().manage_chart(null!, "update", chart_id: id.ToString(), description: "Updated description");

        Assert.IsFalse(result.IsError == true, Text(result));
        var saved = _service.Retrieve("savedqueryvisualization", id, new ColumnSet("description", "datadescription", "presentationdescription"));
        Assert.AreEqual(dataXml, saved.GetAttributeValue<string>("datadescription"));
        Assert.AreEqual(presentationXml, saved.GetAttributeValue<string>("presentationdescription"));
        Assert.AreEqual("Updated description", saved.GetAttributeValue<string>("description"));
        CollectionAssert.AreEqual(new[] { "description" }, _service.LastUpdate!.Attributes.Keys.ToArray());
    }

    [TestMethod]
    [DataRow("detail", "")]
    [DataRow("update", "account")]
    [DataRow("set_default", "account")]
    public async Task ChartLookup_DuplicateName_ReturnsErrorWithoutMutating(string action, string entityName)
    {
        SeedChart("Duplicate Chart");
        SeedChart("Duplicate Chart", entity: entityName == "" ? "contact" : "account");

        var result = await NewTool().manage_chart(null!, action, entityName, chart_name: "Duplicate Chart", description: "Updated");

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "Chart name 'Duplicate Chart' is ambiguous");
        StringAssert.Contains(Text(result), "chart_id");
        Assert.AreEqual(0, _service.Updates);
        Assert.AreEqual(0, _service.Publishes);
        Assert.IsFalse(Directory.Exists(Path.Combine(_tempDir, ".devkit")));
    }

    // ──────────────────────────────────────────────
    // rename
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Rename_MissingName_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "rename", "account");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "chart_name is required when action='rename'");
    }

    [TestMethod]
    public async Task Rename_ChartNotFound_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "rename", "account", chart_id: Guid.NewGuid().ToString(), chart_name: "New Name");
        Assert.IsTrue(result.IsError == true);
    }

    [TestMethod]
    public async Task Rename_Success_UpdatesRecord()
    {
        var id = SeedChart("Rename Me");
        var result = await NewTool().manage_chart(null!, "rename", "account", chart_id: id.ToString(), chart_name: "Renamed Chart");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), $"Renamed chart {id} to 'Renamed Chart'");
        Assert.AreEqual(1, _service.Updates);
    }

    [TestMethod]
    public async Task Rename_NoPublish()
    {
        var id = SeedChart("Rename No Pub");
        var result = await NewTool().manage_chart(null!, "rename", "account", chart_id: id.ToString(), chart_name: "X", publish: false);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Not published (publish=false)");
        Assert.AreEqual(0, _service.Publishes);
    }

    // ──────────────────────────────────────────────
    // set_default
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task SetDefault_NotFound_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "set_default", "account", chart_name: "ghost");
        Assert.IsTrue(result.IsError == true);
    }

    [TestMethod]
    public async Task SetDefault_DryRun_NoMutation()
    {
        SeedChart("Dry Def");
        var result = await NewTool(dryRun: true).manage_chart(null!, "set_default", "account", chart_name: "Dry Def");
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "[DryRun]");
        Assert.AreEqual(0, _service.Updates);
    }

    [TestMethod]
    public async Task SetDefault_ClearsOtherDefaults()
    {
        var id1 = SeedChart("Def One", isDefault: true);
        var id2 = SeedChart("Def Two");
        var result = await NewTool().manage_chart(null!, "set_default", "account", chart_id: id2.ToString());
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), $"Set chart 'Def Two' ({id2}) as default for 'account'");
        Assert.AreEqual(2, _service.Updates);
        Assert.AreNotEqual(id1, id2);
    }

    [TestMethod]
    public async Task SetDefault_NoPublish()
    {
        var id = SeedChart("Def No Pub");
        var result = await NewTool().manage_chart(null!, "set_default", "account", chart_id: id.ToString(), publish: false);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Not published (publish=false)");
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Chart name")]
    [DataRow("00000000-0000-0000-0000-000000000000")]
    public async Task Delete_RequiresNonEmptyGuid(string chartId)
    {
        var result = await NewTool().manage_chart(null!, "delete", chart_id: chartId, chart_name: "Chart name");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "System Chart GUID is required");
        Assert.AreEqual(0, _service.ChartReads);
        AssertNoDeleteSideEffects();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Delete_ManagedFailsBeforeOtherChecks(bool dryRun)
    {
        var id = SeedChart("Managed default", isDefault: true, isManaged: true, canBeDeleted: false);
        var result = await NewTool(dryRun).manage_chart(null!, "delete", "wrong_table", id.ToString());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), $"Managed System Chart '{id:D}' cannot be deleted");
        Assert.AreEqual(1, _service.ChartReads);
        Assert.AreEqual(0, _service.EntityMetadataReads);
        AssertNoDeleteSideEffects();
    }

    [TestMethod]
    [DataRow(true, false, true, "default System Chart")]
    [DataRow(false, false, false, "protected")]
    [DataRow(false, false, null, "could not be verified as deletable")]
    [DataRow(false, null, true, "Could not verify that System Chart")]
    public async Task Delete_RejectsDefaultProtectedOrMissingMetadata(bool isDefault, bool? isManaged, bool? canBeDeleted, string reason)
    {
        var id = SeedChart("Blocked", isDefault: isDefault, isManaged: isManaged, canBeDeleted: canBeDeleted);
        var result = await NewTool().manage_chart(null!, "delete", chart_id: id.ToString());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), reason);
        AssertNoDeleteSideEffects();
    }

    [TestMethod]
    public async Task Delete_RejectsMismatchedTable()
    {
        var id = SeedChart("Account chart");
        var result = await NewTool().manage_chart(null!, "delete", "contact", id.ToString());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "belongs to table 'account'");
        AssertNoDeleteSideEffects();
    }

    [TestMethod]
    public async Task Delete_DryRunChecksDependenciesWithoutBackupOrMutation()
    {
        var id = SeedChart("Dry delete");
        var result = await NewTool(dryRun: true).manage_chart(null!, "delete", "Account", id.ToString());

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "Would back up and delete");
        Assert.AreEqual("not_executed", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(id, _service.DependencyRequests.Single().ObjectId);
        Assert.AreEqual(59, _service.DependencyRequests.Single().ComponentType);
        AssertNoDeleteSideEffects(dependencyChecks: 1);
        Assert.IsTrue(ChartExists(id));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task Delete_BlocksDependenciesOrIncompleteResults(bool moreRecords, bool dryRun)
    {
        var id = SeedChart("Dependency chart");
        var dependentId = Guid.NewGuid();
        _service.DeletionDependencies.MoreRecords = moreRecords;
        if (!moreRecords)
            _service.DeletionDependencies.Entities.Add(new Entity("dependency", Guid.NewGuid())
            {
                ["dependentcomponentobjectid"] = dependentId,
                ["dependentcomponenttype"] = new OptionSetValue(60),
                ["requiredcomponentobjectid"] = id,
                ["requiredcomponenttype"] = new OptionSetValue(59)
            });

        var result = await NewTool(dryRun).manage_chart(null!, "delete", chart_id: id.ToString());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "mode='for_delete'");
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual(moreRecords, details.GetProperty("hasMore").GetBoolean());
        Assert.AreEqual(moreRecords ? 0 : 1, details.GetProperty("count").GetInt32());
        if (!moreRecords)
            Assert.AreEqual(dependentId, details.GetProperty("dependencies")[0].GetProperty("dependent").GetProperty("objectId").GetGuid());
        AssertNoDeleteSideEffects(dependencyChecks: 1);
        Assert.IsTrue(ChartExists(id));
    }

    [TestMethod]
    public async Task Delete_DependencyFaultPreventsBackupAndDelete()
    {
        var id = SeedChart("Dependency fault");
        _service.DependencyError = new InvalidOperationException("Dependency service unavailable.");
        var result = await NewTool().manage_chart(null!, "delete", chart_id: id.ToString());

        Assert.IsTrue(result.IsError == true);
        AssertNoDeleteSideEffects(dependencyChecks: 1);
        Assert.IsTrue(ChartExists(id));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Delete_WritesBackupBeforeDeletingAndHonorsPublish(bool publish)
    {
        var id = SeedChart("Backup chart", description: "Original description");
        var orgService = _ctx.GetOrganizationService();
        orgService.Update(new Entity("savedqueryvisualization", id) { ["charttype"] = new OptionSetValue(0) });
        string? backupAtDelete = null;
        _service.BeforeDelete = () => backupAtDelete = File.ReadAllText(Directory.GetFiles(_tempDir, "*.chart.json", SearchOption.AllDirectories).Single());

        var result = await NewTool().manage_chart(null!, "delete", chart_id: id.ToString(), publish: publish);

        Assert.IsFalse(result.IsError == true, Text(result));
        var json = result.StructuredContent!.Value;
        Assert.AreEqual("deleted", json.GetProperty("status").GetString());
        Assert.AreEqual(publish, json.GetProperty("published").GetBoolean());
        var path = json.GetProperty("backupPath").GetString()!;
        StringAssert.EndsWith(path, ".chart.json");
        Assert.AreEqual(backupAtDelete, File.ReadAllText(path));
        using var backup = JsonDocument.Parse(backupAtDelete!);
        Assert.AreEqual(2, backup.RootElement.GetProperty("schemaVersion").GetInt32());
        var data = backup.RootElement.GetProperty("data");
        Assert.AreEqual(id, data.GetProperty("chartId").GetGuid());
        Assert.AreEqual("account", data.GetProperty("entity").GetString());
        Assert.AreEqual("Backup chart", data.GetProperty("chartName").GetString());
        Assert.AreEqual("Original description", data.GetProperty("description").GetString());
        Assert.AreEqual(DataXml, data.GetProperty("dataDescription").GetString());
        Assert.AreEqual(PieXml, data.GetProperty("presentationDescription").GetString());
        Assert.AreEqual(0, data.GetProperty("chartTypeCode").GetInt32());
        Assert.AreEqual(("savedqueryvisualization", id), _service.DeleteRequests.Single());
        Assert.AreEqual(publish ? 1 : 0, _service.Publishes);
        Assert.IsFalse(ChartExists(id));
    }

    [TestMethod]
    public async Task Delete_BackupFailureLeavesChartIntact()
    {
        var id = SeedChart("Cannot back up");
        File.WriteAllText(Path.Combine(_tempDir, ".devkit"), "Blocks backup directory creation");
        var result = await NewTool().manage_chart(null!, "delete", chart_id: id.ToString());

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(1, _service.DependencyRequests.Count);
        Assert.AreEqual(0, _service.DeleteRequests.Count);
        Assert.AreEqual(0, _service.Publishes);
        Assert.IsTrue(ChartExists(id));
    }

    [TestMethod]
    public async Task Delete_DataverseFaultKeepsBackupAndSkipsPublish()
    {
        var id = SeedChart("Unconfirmed delete");
        _service.DeleteError = new InvalidOperationException("Delete fault.");
        var result = await NewTool().manage_chart(null!, "delete", chart_id: id.ToString());

        Assert.IsTrue(result.IsError == true);
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("delete_unconfirmed", details.GetProperty("status").GetString());
        Assert.IsTrue(File.Exists(details.GetProperty("backupPath").GetString()));
        Assert.AreEqual(1, _service.DeleteRequests.Count);
        Assert.AreEqual(0, _service.Publishes);
        Assert.IsTrue(ChartExists(id));
    }

    [TestMethod]
    public async Task Delete_PublishFailureReportsCompletedDeletion()
    {
        var id = SeedChart("Publish fault");
        _service.PublishError = new InvalidOperationException("Publish fault.");
        var result = await NewTool().manage_chart(null!, "delete", chart_id: id.ToString());

        Assert.IsTrue(result.IsError == true);
        var json = result.StructuredContent!.Value;
        Assert.AreEqual("deleted_publish_failed", json.GetProperty("status").GetString());
        Assert.IsTrue(File.Exists(json.GetProperty("backupPath").GetString()));
        Assert.AreEqual(1, _service.Publishes);
        Assert.IsFalse(ChartExists(id));
    }

    private void AssertNoDeleteSideEffects(int dependencyChecks = 0)
    {
        Assert.AreEqual(dependencyChecks, _service.DependencyRequests.Count);
        Assert.AreEqual(0, _service.DeleteRequests.Count);
        Assert.AreEqual(0, _service.Publishes);
        Assert.IsFalse(Directory.Exists(Path.Combine(_tempDir, ".devkit")));
    }

    private bool ChartExists(Guid id)
    {
        var query = new QueryExpression("savedqueryvisualization");
        query.Criteria.AddCondition("savedqueryvisualizationid", ConditionOperator.Equal, id);
        return _ctx.GetOrganizationService().RetrieveMultiple(query).Entities.Count == 1;
    }

    // ──────────────────────────────────────────────
    // undo
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Undo_MissingPath_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "undo", "account", chart_id: Guid.NewGuid().ToString());
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "payload.backup_path is required when action='undo'");
    }

    [TestMethod]
    public async Task Undo_FileNotFound_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "undo", "account", chart_id: Guid.NewGuid().ToString(),
            backup_path: Path.Combine(_tempDir, "missing.chart.json"));
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Backup file not found");
    }

    [TestMethod]
    public async Task Undo_EmptyJson_ReturnsError()
    {
        var path = Path.Combine(_tempDir, "empty.chart.json");
        await File.WriteAllTextAsync(path, "null");
        var result = await NewTool().manage_chart(null!, "undo", "account", chart_id: Guid.NewGuid().ToString(), backup_path: path);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Envelope v2");
    }

    [TestMethod]
    public async Task Undo_DryRun_NoMutation()
    {
        var id = SeedChart("Undo Dry");
        var path = Path.Combine(_tempDir, "dry.chart.json");
        await File.WriteAllTextAsync(path, MakeBackupJson(id, "account", "Undo Dry", DataXml, "<Chart/>"));
        var result = await NewTool(dryRun: true).manage_chart(null!, "undo", "account", chart_id: id.ToString(), backup_path: path);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "[DryRun]");
        Assert.AreEqual(0, _service.Updates);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Undo_LegacyBackup_PreservesDescription(bool supplyChartId)
    {
        var id = SeedChart("Undo Real");
        var path = Path.Combine(_tempDir, "real.chart.json");
        await File.WriteAllTextAsync(path, MakeBackupJson(id, "account", "Undo Real", DataXml, "<Chart><Series><Series ChartType=\"Pie\"/></Series></Chart>"));
        var result = await NewTool().manage_chart(null!, "undo", "account",
            chart_id: supplyChartId ? id.ToString() : "", backup_path: path);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), $"Restored chart {id} from backup");
        Assert.AreEqual(1, _service.Updates);
        Assert.IsTrue(_service.Publishes >= 1);
        var saved = _service.Retrieve("savedqueryvisualization", id, new ColumnSet("description"));
        Assert.AreEqual("seeded chart", saved.GetAttributeValue<string>("description"), "Backups without description must preserve the current description.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Undo_ChartIdDoesNotMatchBackup_ReturnsErrorWithoutMutating(bool dryRun)
    {
        var backupId = SeedChart("Backup Chart");
        var selectedId = SeedChart("Selected Chart");
        var path = Path.Combine(_tempDir, "wrong-chart.chart.json");
        await File.WriteAllTextAsync(path, MakeBackupJson(backupId, "account", "Backup Chart", DataXml, PieXml));

        var result = await NewTool(dryRun).manage_chart(null!, "undo", chart_id: selectedId.ToString(), backup_path: path);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "does not match chart_id");
        StringAssert.Contains(Text(result), backupId.ToString());
        StringAssert.Contains(Text(result), selectedId.ToString());
        Assert.AreEqual(0, _service.Updates);
        Assert.AreEqual(0, _service.Publishes);
    }

    [TestMethod]
    [DataRow("Original description")]
    [DataRow(null)]
    public async Task Undo_UpdateBackup_RestoresDescriptionAndChartXml(string? originalDescription)
    {
        var id = SeedChart("Restore Chart", description: originalDescription);
        var tool = NewTool();
        var update = await tool.manage_chart(null!, "update", chart_id: id.ToString(), description: "Changed description",
            chart_type: "Column", aggregate_column: "name", publish: false);
        Assert.IsFalse(update.IsError == true, Text(update));
        var backupPath = update.StructuredContent!.Value.GetProperty("backupPath").GetString()!;

        var undo = await tool.manage_chart(null!, "undo", chart_id: id.ToString(), backup_path: backupPath, publish: false);

        Assert.IsFalse(undo.IsError == true, Text(undo));
        var restored = _service.Retrieve("savedqueryvisualization", id, new ColumnSet("description", "datadescription", "presentationdescription"));
        Assert.AreEqual(originalDescription, restored.GetAttributeValue<string>("description"));
        Assert.AreEqual(DataXml, restored.GetAttributeValue<string>("datadescription"));
        Assert.AreEqual(PieXml, restored.GetAttributeValue<string>("presentationdescription"));
    }

    [TestMethod]
    public async Task Undo_NoEntity_SkipsPublish()
    {
        var id = SeedChart("Undo NoEnt");
        var path = Path.Combine(_tempDir, "noent.chart.json");
        await File.WriteAllTextAsync(path, MakeBackupJson(id, "", "Undo NoEnt", DataXml, "<Chart/>"));
        var result = await NewTool().manage_chart(null!, "undo", "account", chart_id: id.ToString(), backup_path: path);
        Assert.IsFalse(result.IsError == true);
        StringAssert.Contains(Text(result), "Not published.");
        Assert.AreEqual(0, _service.Publishes);
    }

    // ──────────────────────────────────────────────
    // misc
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task InvalidAction_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "frobnicate", "account");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Invalid action 'frobnicate'");
    }

    [TestMethod]
    public async Task BadChartIdGuid_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "detail", "account", chart_id: "not-a-guid");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "'not-a-guid' is not a valid GUID");
    }

    [TestMethod]
    public async Task MissingAction_ReturnsError()
    {
        var result = await NewTool().manage_chart(null!, "", "account");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "action is required");
    }

    [TestMethod]
    [DataRow("StackedColumn")]
    [DataRow("StackedColumn100")]
    [DataRow("StackedBar")]
    [DataRow("StackedBar100")]
    [DataRow("StackedArea")]
    [DataRow("StackedArea100")]
    public async Task Create_StackedChartTypes_EmitsExpectedChartType(string chartType)
    {
        var result = await NewTool().manage_chart(null!, "create", "account",
            chart_name: $"Chart {chartType}", chart_type: chartType,
            group_by_column: "statecode", aggregate_column: "revenue", aggregate_type: "sum",
            confirmed: true);

        Assert.IsFalse(result.IsError == true, Text(result));
        var created = _ctx.GetOrganizationService().RetrieveMultiple(new QueryExpression("savedqueryvisualization")
        {
            ColumnSet = new ColumnSet("presentationdescription")
        }).Entities.Single();
        var presXml = created.GetAttributeValue<string>("presentationdescription")!;
        StringAssert.Contains(presXml, $"ChartType=\"{chartType}\"");
    }

    [TestMethod]
    public async Task Create_SecondaryGroupByAndDateGrouping_EmitsMultiCategoryAndDateGrouping()
    {
        var result = await NewTool().manage_chart(null!, "create", "account",
            chart_name: "Monthly By Category", chart_type: "StackedColumn",
            group_by_column: "createdon", aggregate_column: "revenue", aggregate_type: "sum",
            confirmed: true,
            secondary_group_by_column: "industrycode", date_grouping: "month",
            series_colors: "#0078D4; #D13438; #107C10; #FFB900");

        Assert.IsFalse(result.IsError == true, Text(result));
        var created = _ctx.GetOrganizationService().RetrieveMultiple(new QueryExpression("savedqueryvisualization")
        {
            ColumnSet = new ColumnSet("datadescription", "presentationdescription")
        }).Entities.Single();
        var dataXml = created.GetAttributeValue<string>("datadescription")!;
        var presXml = created.GetAttributeValue<string>("presentationdescription")!;

        var dataDoc = System.Xml.Linq.XDocument.Parse(dataXml);
        var groupByAttrs = dataDoc.Descendants("attribute")
            .Where(a => string.Equals(a.Attribute("groupby")?.Value, "true", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.AreEqual(2, groupByAttrs.Count, dataXml);
        Assert.AreEqual("_CRMAutoGen_groupby_column_Num_0", groupByAttrs[0].Attribute("alias")?.Value);
        Assert.AreEqual("createdon", groupByAttrs[0].Attribute("name")?.Value);
        Assert.AreEqual("month", groupByAttrs[0].Attribute("dategrouping")?.Value);
        Assert.AreEqual("_CRMAutoGen_groupby_column_Num_13", groupByAttrs[1].Attribute("alias")?.Value);
        Assert.AreEqual("industrycode", groupByAttrs[1].Attribute("name")?.Value);

        var categories = dataDoc.Descendants("categorycollection").SelectMany(c => c.Elements("category")).ToList();
        Assert.AreEqual(1, categories.Count, $"Expected 1 <category> in <categorycollection>, got: {dataXml}");
        Assert.AreEqual("_CRMAutoGen_groupby_column_Num_0", categories[0].Attribute("alias")?.Value);
        Assert.AreEqual("_CRMAutoGen_aggregate_column_Num_0", categories[0].Descendants("measure").Single().Attribute("alias")?.Value);

        StringAssert.Contains(presXml, "ChartType=\"StackedColumn\"");
        StringAssert.Contains(presXml, "Name=\"_CRMAutoGen_aggregate_column_Num_0\"");
        StringAssert.Contains(presXml, "Palette=\"None\"");
        StringAssert.Contains(presXml, "PaletteCustomColors=\"0, 120, 212; 209, 52, 56; 16, 124, 16; 255, 185, 0\"");

        var sameColRes = await NewTool().manage_chart(null!, "create", "account",
            chart_name: "Same Col", chart_type: "StackedColumn",
            group_by_column: "statecode", secondary_group_by_column: "statecode",
            aggregate_column: "revenue", aggregate_type: "sum", confirmed: true);
        Assert.IsTrue(sameColRes.IsError == true);
        StringAssert.Contains(Text(sameColRes), "must be different from group_by_column");
    }

    [TestMethod]
    public async Task Create_TopCountAndBottomCount_EmitFetchCountAndOrder()
    {
        var topRes = await NewTool().manage_chart(null!, "create", "account",
            chart_name: "Top 10 Revenue", chart_type: "Column",
            group_by_column: "name", aggregate_column: "revenue", aggregate_type: "sum",
            confirmed: true, top_count: 10);
        Assert.IsFalse(topRes.IsError == true, Text(topRes));

        var bottomRes = await NewTool().manage_chart(null!, "create", "account",
            chart_name: "Bottom 5 Revenue", chart_type: "Bar",
            group_by_column: "name", aggregate_column: "revenue", aggregate_type: "sum",
            confirmed: true, bottom_count: 5);
        Assert.IsFalse(bottomRes.IsError == true, Text(bottomRes));

        var charts = _ctx.GetOrganizationService().RetrieveMultiple(new QueryExpression("savedqueryvisualization")
        {
            ColumnSet = new ColumnSet("name", "datadescription")
        }).Entities;

        var topData = charts.Single(c => c.GetAttributeValue<string>("name") == "Top 10 Revenue").GetAttributeValue<string>("datadescription")!;
        StringAssert.Contains(topData, "count=\"10\"");
        StringAssert.Contains(topData, "<order alias=\"aggregate_column\" descending=\"true\" />");

        var bottomData = charts.Single(c => c.GetAttributeValue<string>("name") == "Bottom 5 Revenue").GetAttributeValue<string>("datadescription")!;
        StringAssert.Contains(bottomData, "count=\"5\"");
        StringAssert.Contains(bottomData, "<order alias=\"aggregate_column\" descending=\"false\" />");
    }

    [TestMethod]
    public async Task Create_ComboMeasuresAndSeriesColors_EmitsPerSeriesChartTypeAndPalette()
    {
        var result = await NewTool().manage_chart(null!, "create", "account",
            chart_name: "Fee Combo", chart_type: "Column",
            group_by_column: "createdon",
            measures: "abiz_company_fee:sum:Company:Column;abiz_employee_fee:sum:Employee:Line",
            confirmed: true, date_grouping: "quarter", series_colors: "#1F77B4; #FF7F0E");

        Assert.IsFalse(result.IsError == true, Text(result));
        var created = _ctx.GetOrganizationService().RetrieveMultiple(new QueryExpression("savedqueryvisualization")
        {
            ColumnSet = new ColumnSet("datadescription", "presentationdescription")
        }).Entities.Single();
        var dataXml = created.GetAttributeValue<string>("datadescription")!;
        var presXml = created.GetAttributeValue<string>("presentationdescription")!;

        StringAssert.Contains(dataXml, "dategrouping=\"quarter\"");
        StringAssert.Contains(presXml, "Palette=\"None\"");
        StringAssert.Contains(presXml, "PaletteCustomColors=\"31, 119, 180; 255, 127, 14\"");
        StringAssert.Contains(presXml, "Name=\"Company\"");
        StringAssert.Contains(presXml, "ChartType=\"Column\"");
        StringAssert.Contains(presXml, "Name=\"Employee\"");
        StringAssert.Contains(presXml, "ChartType=\"Line\"");
    }

    [TestMethod]
    public async Task Update_PresentationDescriptionOverrideAndOptionsValidation_WorkAsExpected()
    {
        var chartId = SeedChart("Existing Chart");
        const string customPres = "<Chart Palette=\"None\" PaletteCustomColors=\"10, 20, 30\"><Series><Series ChartType=\"StackedBar100\" Name=\"aggregate_column\" /></Series></Chart>";

        var overrideRes = await NewTool().manage_chart(null!, "update", "account",
            chart_id: chartId.ToString("D"), chart_type: "Column",
            presentationdescription: customPres);
        Assert.IsFalse(overrideRes.IsError == true, Text(overrideRes));
        var updated = _ctx.GetOrganizationService().Retrieve("savedqueryvisualization", chartId, new ColumnSet("presentationdescription"));
        StringAssert.Contains(updated.GetAttributeValue<string>("presentationdescription")!, "ChartType=\"StackedBar100\"");

        // Validation errors for new options
        var badDate = await NewTool().manage_chart(null!, "create", "account",
            chart_name: "Bad Date", chart_type: "Column", confirmed: true, date_grouping: "century");
        Assert.IsTrue(badDate.IsError == true);
        StringAssert.Contains(Text(badDate), "date_grouping");

        var bothTopBottom = await NewTool().manage_chart(null!, "create", "account",
            chart_name: "Both", chart_type: "Column", confirmed: true, top_count: 5, bottom_count: 5);
        Assert.IsTrue(bothTopBottom.IsError == true);
        StringAssert.Contains(Text(bothTopBottom), "mutually exclusive");

        var badColor = await NewTool().manage_chart(null!, "create", "account",
            chart_name: "Bad Color", chart_type: "Column", confirmed: true, series_colors: "not-a-hex");
        Assert.IsTrue(badColor.IsError == true);
        StringAssert.Contains(Text(badColor), "series_colors");

        var badMeasureType = await NewTool().manage_chart(null!, "create", "account",
            chart_name: "Bad Combo", chart_type: "Column",
            measures: "revenue:sum:Rev:NotAChartType", confirmed: true);
        Assert.IsTrue(badMeasureType.IsError == true);
        StringAssert.Contains(Text(badMeasureType), "series chart type");
    }

    // ──────────────────────────────────────────────
    // fakes
    // ──────────────────────────────────────────────

    private static string MakeBackupJson(Guid chartId, string entity, string chartName, string dataXml, string presXml) =>
        TestBackupEnvelopeHelper.Wrap("chart", new Dictionary<string, string>
        {
            ["entity"] = entity,
            ["chartId"] = chartId.ToString(),
            ["chartName"] = chartName,
            ["timestamp"] = "2026-09-06T00:00:00",
            ["dataDescription"] = dataXml,
            ["presentationDescription"] = presXml
        });

    private sealed class ChartOrgService : IOrganizationService
    {
        private readonly IOrganizationService _inner;
        public readonly List<EntityMetadata> Entities = new();

        public int Creates;
        public int Updates;
        public int Publishes;
        public int ChartReads;
        public int EntityMetadataReads;
        public readonly List<RetrieveDependenciesForDeleteRequest> DependencyRequests = new();
        public readonly List<(string EntityName, Guid Id)> DeleteRequests = new();
        public EntityCollection DeletionDependencies { get; } = new();
        public Exception? DependencyError { get; set; }
        public Exception? DeleteError { get; set; }
        public Exception? PublishError { get; set; }
        public Action? BeforeDelete { get; set; }

        public ChartOrgService(IOrganizationService inner) => _inner = inner;

        public Guid Create(Entity entity)
        {
            Creates++;
            return _inner.Create(entity);
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            if (entityName == "savedqueryvisualization") ChartReads++;
            return _inner.Retrieve(entityName, id, columnSet);
        }

        public void Update(Entity entity)
        {
            Updates++;
            LastUpdate = entity;
            _inner.Update(entity);
        }

        public Entity? LastUpdate { get; private set; }

        public void Delete(string entityName, Guid id)
        {
            DeleteRequests.Add((entityName, id));
            BeforeDelete?.Invoke();
            if (DeleteError != null) throw DeleteError;
            _inner.Delete(entityName, id);
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (Infrastructure.DraftFixture.TryRead(this, request) is { } draft) return draft;
            if (request is PublishXmlRequest)
            {
                Publishes++;
                if (PublishError != null) throw PublishError;
                return new OrganizationResponse();
            }
            if (request is RetrieveDependenciesForDeleteRequest dependencyRequest)
            {
                DependencyRequests.Add(dependencyRequest);
                if (DependencyError != null) throw DependencyError;
                return new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = DeletionDependencies } };
            }
            if (request is RetrieveAllEntitiesRequest)
            {
                EntityMetadataReads++;
                var resp = new RetrieveAllEntitiesResponse();
                resp.Results["EntityMetadata"] = Entities.ToArray();
                return resp;
            }
            if (request is RetrieveEntityRequest retrieveEntity)
            {
                EntityMetadataReads++;
                var meta = Entities.FirstOrDefault(e => string.Equals(e.LogicalName, retrieveEntity.LogicalName, StringComparison.OrdinalIgnoreCase));
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = meta ?? new EntityMetadata { MetadataId = Guid.NewGuid(), LogicalName = retrieveEntity.LogicalName, SchemaName = retrieveEntity.LogicalName };
                return resp;
            }
            return _inner.Execute(request);
        }

        public EntityCollection RetrieveMultiple(QueryBase query) => _inner.RetrieveMultiple(query);

        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            _inner.Associate(entityName, entityId, relationship, relatedEntities);

        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) =>
            _inner.Disassociate(entityName, entityId, relationship, relatedEntities);
    }
}
