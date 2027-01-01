#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageReport;

[TestClass]
public sealed class ReportCategorizationTests
{
    private string _root = "";

    [TestInitialize]
    public void Init()
    {
        _root = Path.Combine(Path.GetTempPath(), "devkit-rpt-cat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    // ── Helper parsing & formatting ───────────────────────────────────────

    [TestMethod]
    public void ParseVisibility_SupportsNamesNumbersDuplicatesNoneAndRejectsUnknown()
    {
        var (ok1, c1, _) = ReportCategorizationHelper.ParseVisibility("list, 1, FORM, reports_area");
        Assert.IsTrue(ok1);
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, c1!);
        CollectionAssert.AreEqual(new[] { "reports_area", "form", "list" }, ReportCategorizationHelper.FormatVisibilityCodes(c1));

        var (ok2, c2, _) = ReportCategorizationHelper.ParseVisibility("none");
        Assert.IsTrue(ok2);
        Assert.AreEqual(0, c2!.Count);

        var (ok3, c3, _) = ReportCategorizationHelper.ParseVisibility((string?)null);
        Assert.IsTrue(ok3);
        Assert.IsNull(c3);

        var (ok4, _, err4) = ReportCategorizationHelper.ParseVisibility("reports_area,bogus");
        Assert.IsFalse(ok4);
        StringAssert.Contains(err4, "Invalid visibility value");
    }

    [TestMethod]
    public void ParseRelatedEntities_NormalizesDeduplicatesAndRejectsInvalid()
    {
        var (ok1, e1, _) = ReportCategorizationHelper.ParseRelatedEntities("Contact, account , ACCOUNT");
        Assert.IsTrue(ok1);
        CollectionAssert.AreEqual(new[] { "account", "contact" }, e1!);

        var (ok2, e2, _) = ReportCategorizationHelper.ParseRelatedEntities("none");
        Assert.IsTrue(ok2);
        Assert.AreEqual(0, e2!.Count);

        var (ok3, _, err3) = ReportCategorizationHelper.ParseRelatedEntities("account,bad name!");
        Assert.IsFalse(ok3);
        StringAssert.Contains(err3, "Invalid related entity logical name");
    }

    // ── CLI validation ────────────────────────────────────────────────────

    [TestMethod]
    public void ReportCommand_ValidatesVisibilityAndEntitiesOptions()
    {
        var dsWithVis = new ReportCommandArgs { Type = "dataset", Visibility = "1" };
        Assert.ThrowsExactly<DevKitValidationException>(() => ReportCommand.ValidateOptionsForType(dsWithVis, "dataset"));

        var dlWithEnt = new ReportCommandArgs { Type = "download", Entities = "account" };
        Assert.ThrowsExactly<DevKitValidationException>(() => ReportCommand.ValidateOptionsForType(dlWithEnt, "download"));

        // Valid upload with --reportid + --visibility only (no --file)
        var uploadArgs = new ReportCommandArgs
        {
            Type = "upload",
            ReportId = Guid.NewGuid().ToString("D"),
            Visibility = "reports_area,form",
            Entities = "account,contact"
        };
        ReportCommand.ValidateOptionsForType(uploadArgs, "upload");
        ReportCommand.ValidateReportIdRules(uploadArgs, "upload");
        ReportCommand.ValidateCategorizationRules(uploadArgs, "upload");

        // Invalid visibility fails early
        var badVis = new ReportCommandArgs { Type = "upload", Visibility = "99" };
        Assert.ThrowsExactly<DevKitValidationException>(() => ReportCommand.ValidateCategorizationRules(badVis, "upload"));

        // Invalid entity fails early
        var badEnt = new ReportCommandArgs { Type = "upload", Entities = "123invalid" };
        Assert.ThrowsExactly<DevKitValidationException>(() => ReportCommand.ValidateCategorizationRules(badEnt, "upload"));
    }

    // ── CLI TaskUploadReport sync ─────────────────────────────────────────

    [TestMethod]
    public async Task TaskUploadReport_FastDeployByReportId_SyncsVisibilityAndEntitiesIdempotently()
    {
        var reportId = Guid.NewGuid();
        var oldVisId = Guid.NewGuid();
        var keepVisId = Guid.NewGuid();
        var oldEntId = Guid.NewGuid();
        var created = new List<Entity>();
        var deleted = new List<(string Name, Guid Id)>();

        var visRows = new List<Entity>
        {
            new("reportvisibility", keepVisId) { ["visibilitycode"] = new OptionSetValue(1) },
            new("reportvisibility", oldVisId) { ["visibilitycode"] = new OptionSetValue(3) }
        };
        var entRows = new List<Entity>
        {
            new("reportentity", oldEntId) { ["objecttypecode"] = "lead" }
        };

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q => q switch
            {
                QueryExpression qe when qe.EntityName == "report" => new EntityCollection([
                    new Entity("report", reportId) { ["name"] = "Test", ["filename"] = "Test.rdl", ["languagecode"] = 1033, ["ismanaged"] = false }
                ]),
                FetchExpression fe when fe.Query.Contains("report", StringComparison.OrdinalIgnoreCase) => new EntityCollection([
                    new Entity("report", reportId) { ["name"] = "Test", ["filename"] = "Test.rdl", ["languagecode"] = 1033, ["ismanaged"] = false }
                ]),
                QueryExpression qe when qe.EntityName == "reportvisibility" => new EntityCollection(visRows.ToList()),
                QueryExpression qe when qe.EntityName == "reportentity" => new EntityCollection(entRows.ToList()),
                _ => new EntityCollection()
            },
            OnRetrieve = (name, id, _) => new Entity("report", reportId)
            {
                ["bodytext"] = "<Report/>",
                ["iscustomizable"] = new BooleanManagedProperty(true),
                ["ispersonal"] = false
            },
            OnCreate = e =>
            {
                var id = Guid.NewGuid();
                e.Id = id;
                created.Add(e);
                if (e.LogicalName == "reportvisibility") visRows.Add(e);
                if (e.LogicalName == "reportentity") entRows.Add(e);
                return id;
            },
            OnDelete = (name, id) =>
            {
                deleted.Add((name, id));
                if (name == "reportvisibility") visRows.RemoveAll(r => r.Id == id);
                if (name == "reportentity") entRows.RemoveAll(r => r.Id == id);
            }
        };

        // CLI args override JsonUploadReport config
        var args = new CommandLineArgs
        {
            ReportId = reportId,
            ServiceClient = fake.Client,
            Visibility = "1,2",
            Entities = "account,contact"
        };
        var profile = new JsonUploadReport { visibility = ["3"], entities = ["opportunity"] };
        var task = new TaskUploadReport(args, profile);
        await task.RunAsync();
        Assert.IsTrue(task.IsOk, task.ErrorMessage);

        Assert.AreEqual(1, created.Count(e => e.LogicalName == "reportvisibility" && e.GetAttributeValue<OptionSetValue>("visibilitycode").Value == 2));
        Assert.AreEqual(1, deleted.Count(d => d.Name == "reportvisibility" && d.Id == oldVisId));
        Assert.IsFalse(deleted.Any(d => d.Id == keepVisId));
        CollectionAssert.AreEquivalent(new[] { "account", "contact" }, created.Where(e => e.LogicalName == "reportentity").Select(e => e.GetAttributeValue<string>("objecttypecode")).ToList());
        Assert.AreEqual(1, deleted.Count(d => d.Name == "reportentity" && d.Id == oldEntId));

        // Second run is a no-op (idempotent)
        created.Clear();
        deleted.Clear();
        await new TaskUploadReport(args, profile).RunAsync();
        Assert.AreEqual(0, created.Count);
        Assert.AreEqual(0, deleted.Count);
    }

    // ── MCP detail, update, schema ────────────────────────────────────────

    [TestMethod]
    public void ManageAssets_Schema_ExposesVisibilityAndRelatedEntities()
    {
        var tool = new Tool
        {
            Name = "manage_assets",
            InputSchema = JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = new { resource = new { type = "string" }, action = new { type = "string" }, payload = new { type = "object" } }
            })
        };
        McpInputSchemaEnricher.Enrich(tool);
        var props = JsonNode.Parse(tool.InputSchema.GetRawText())!["properties"]!["payload"]!["properties"]!.AsObject();
        Assert.IsTrue(props.ContainsKey("visibility"));
        Assert.IsTrue(props.ContainsKey("related_entities"));
    }

    [TestMethod]
    public async Task ManageReport_Detail_ReturnsVisibilityAndRelatedEntities_AndUpdateSyncsOnlyWhenProvided()
    {
        var reportId = Guid.NewGuid();
        var visRows = new List<Entity>
        {
            new("reportvisibility", Guid.NewGuid()) { ["visibilitycode"] = new OptionSetValue(1) }
        };
        var entRows = new List<Entity>
        {
            new("reportentity", Guid.NewGuid()) { ["objecttypecode"] = "Account" }
        };
        var reportUpdates = 0;
        var childWrites = 0;

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q => q switch
            {
                QueryExpression qe when qe.EntityName == "report" => new EntityCollection([
                    new Entity("report", reportId)
                    {
                        ["name"] = "Sales",
                        ["filename"] = "Sales.rdl",
                        ["languagecode"] = 1033,
                        ["ismanaged"] = false,
                        ["iscustomizable"] = new BooleanManagedProperty(true),
                        ["bodytext"] = "<Report/>"
                    }
                ]),
                QueryExpression qe when qe.EntityName == "reportvisibility" => new EntityCollection(visRows.ToList()),
                QueryExpression qe when qe.EntityName == "reportentity" => new EntityCollection(entRows.ToList()),
                FetchExpression fe when fe.Query.Contains("languagelocale", StringComparison.OrdinalIgnoreCase) =>
                    new EntityCollection([new Entity("languagelocale", Guid.NewGuid()) { ["language"] = "English" }]),
                _ => new EntityCollection()
            },
            OnUpdate = _ => reportUpdates++,
            OnCreate = e =>
            {
                e.Id = Guid.NewGuid();
                childWrites++;
                if (e.LogicalName == "reportvisibility") visRows.Add(e);
                if (e.LogicalName == "reportentity") entRows.Add(e);
                return e.Id;
            },
            OnDelete = (name, id) =>
            {
                childWrites++;
                if (name == "reportvisibility") visRows.RemoveAll(r => r.Id == id);
                if (name == "reportentity") entRows.RemoveAll(r => r.Id == id);
            }
        };

        var tool = new ManageReportTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false), new StubConnInfo())
        {
            _workspaceFolder = _root
        };

        // 1. detail returns visibility + relatedEntities
        var detail = await tool.manage_report(null!, "detail", report_id: reportId.ToString("D"));
        Assert.IsFalse(detail.IsError == true, Text(detail));
        var reportJson = Data(detail).GetProperty("reports")[0];
        CollectionAssert.AreEqual(new[] { "reports_area" }, reportJson.GetProperty("visibility").EnumerateArray().Select(e => e.GetString()).ToList());
        CollectionAssert.AreEqual(new[] { "account" }, reportJson.GetProperty("relatedEntities").EnumerateArray().Select(e => e.GetString()).ToList());

        // 2. update description only -> does NOT mutate visibility or related_entities
        var descOnly = await tool.manage_report(null!, "update", report_id: reportId.ToString("D"), description: "Updated");
        Assert.IsFalse(descOnly.IsError == true, Text(descOnly));
        Assert.AreEqual(1, reportUpdates);
        Assert.AreEqual(0, childWrites);

        // 3. update visibility + related_entities only -> does NOT call Update on report
        reportUpdates = 0;
        var catOnly = await tool.manage_report(null!, "update", report_id: reportId.ToString("D"),
            visibility: ["reports_area", "form"], related_entities: ["contact"]);
        Assert.IsFalse(catOnly.IsError == true, Text(catOnly));
        Assert.AreEqual(0, reportUpdates);
        Assert.IsTrue(childWrites > 0);
        CollectionAssert.AreEquivalent(new[] { 1, 2 }, visRows.Select(r => r.GetAttributeValue<OptionSetValue>("visibilitycode").Value).ToList());
        CollectionAssert.AreEquivalent(new[] { "contact" }, entRows.Select(r => r.GetAttributeValue<string>("objecttypecode")).ToList());

        // 4. dry_run does not mutate
        childWrites = 0;
        var dryTool = new ManageReportTool(fake.Client, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(true), new StubConnInfo())
        {
            _workspaceFolder = _root
        };
        var dryRes = await dryTool.manage_report(null!, "update", report_id: reportId.ToString("D"), visibility: []);
        Assert.IsFalse(dryRes.IsError == true, Text(dryRes));
        Assert.AreEqual("not_executed", Data(dryRes).GetProperty("status").GetString());
        Assert.AreEqual(0, childWrites);

        // 5. explicit empty array clears rows
        var clearRes = await tool.manage_report(null!, "update", report_id: reportId.ToString("D"), visibility: [], related_entities: []);
        Assert.IsFalse(clearRes.IsError == true, Text(clearRes));
        Assert.AreEqual(0, visRows.Count);
        Assert.AreEqual(0, entRows.Count);

        // 6. invalid visibility fails before any write
        childWrites = 0;
        var invalidRes = await tool.manage_report(null!, "update", report_id: reportId.ToString("D"), visibility: ["invalid"]);
        Assert.IsTrue(invalidRes.IsError == true);
        Assert.AreEqual(0, childWrites);
    }

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static JsonElement Data(CallToolResult r)
    {
        var root = r.StructuredContent!.Value;
        return root.TryGetProperty("details", out var d) ? d : root;
    }

    private sealed class StubConnInfo : IMcpConnectionInfo
    {
        public Uri? ConnectedOrgUri => new("https://org.crm.dynamics.com");
        public string? ConnectedOrgFriendlyName => "Test Org";
        public string? ConnectedOrgUniqueName => "testorg";
        public Version? ConnectedOrgVersion => new(9, 2, 0, 0);
        public Guid TenantId => Guid.Empty;
        public string? EnvironmentId => null;
    }
}
