using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ExecuteFetchXml;

[TestClass]
public sealed class QueryExportTests
{
    private readonly List<string> _filesToClean = new();

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var path in _filesToClean)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    private static JsonElement Structured(ModelContextProtocol.Protocol.CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    [TestMethod]
    public async Task FetchXml_ImportJson_PreservesGuidAndUpsertSyntax_AndStripsReadOnly()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var parentId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var entity = new Entity("account", id)
        {
            ["accountid"] = id,
            ["name"] = "Contoso, Inc.",
            ["revenue"] = new Money(125000.50m),
            ["industrycode"] = new OptionSetValue(100000001),
            ["dks_tags"] = new OptionSetValueCollection([new OptionSetValue(1), new OptionSetValue(2)]),
            ["parentaccountid"] = new EntityReference("account", parentId) { Name = "Parent" },
            ["donotemail"] = true,
            ["createdon"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ["revenue_base"] = new Money(125000.50m),
            ["alias.name"] = new AliasedValue("contact", "fullname", "John")
        };

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { entity });

        var tool = new ExecuteFetchXmlTool(fake.Client) { _envFolder = "test_export" };
        var res = await tool.ExecuteWithExportAsync(null, "<fetch><entity name='account'><attribute name='name'/></entity></fetch>", 100, false, "import_json", true);

        Assert.IsFalse(res.IsError == true, res.GetText());
        var sc = Structured(res);
        var exportPath = sc.GetProperty("exportPath").GetString()!;
        _filesToClean.Add(exportPath);

        Assert.IsTrue(File.Exists(exportPath));
        Assert.AreEqual("import_json", sc.GetProperty("exportFormat").GetString());
        Assert.AreEqual(1, sc.GetProperty("exportedRows").GetInt32());
        Assert.IsTrue(sc.GetProperty("importHint").GetString()!.Contains("manage_data(resource='bulk', action='upsert'"));

        var exported = JsonDocument.Parse(File.ReadAllText(exportPath)).RootElement;
        Assert.AreEqual(JsonValueKind.Array, exported.ValueKind);
        var row = exported[0];
        Assert.AreEqual(id.ToString("D"), row.GetProperty("accountid").GetString());
        Assert.AreEqual("Contoso, Inc.", row.GetProperty("name").GetString());
        Assert.AreEqual(125000.50m, row.GetProperty("revenue").GetDecimal());
        Assert.AreEqual(100000001, row.GetProperty("industrycode").GetInt32());
        Assert.AreEqual(parentId.ToString("D"), row.GetProperty("parentaccountid@account").GetString());
        Assert.IsTrue(row.GetProperty("donotemail").GetBoolean());
        CollectionAssert.AreEqual(new[] { 1, 2 }, row.GetProperty("dks_tags").EnumerateArray().Select(x => x.GetInt32()).ToArray());
        Assert.IsFalse(row.TryGetProperty("createdon", out _));
        Assert.IsFalse(row.TryGetProperty("revenue_base", out _));
        Assert.IsFalse(row.TryGetProperty("alias.name", out _));
    }

    [TestMethod]
    public async Task FetchXml_ImportJson_IncludeIdFalse_OmitsPrimaryKey()
    {
        var id = Guid.Parse("22222222-3333-4444-5555-666666666666");
        var entity = new Entity("account", id) { ["accountid"] = id, ["name"] = "NoGuid Corp" };

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { entity });

        var tool = new ExecuteFetchXmlTool(fake.Client) { _envFolder = "test_export" };
        var res = await tool.ExecuteWithExportAsync(null, "<fetch><entity name='account'><attribute name='name'/></entity></fetch>", 100, false, "import_json", false);

        Assert.IsFalse(res.IsError == true, res.GetText());
        var exportPath = Structured(res).GetProperty("exportPath").GetString()!;
        _filesToClean.Add(exportPath);

        var row = JsonDocument.Parse(File.ReadAllText(exportPath)).RootElement[0];
        Assert.IsFalse(row.TryGetProperty("accountid", out _));
        Assert.AreEqual("NoGuid Corp", row.GetProperty("name").GetString());
    }

    [TestMethod]
    public async Task FetchXml_CsvExport_EscapesCommasAndQuotes_AndRespectsIncludeId()
    {
        var id = Guid.Parse("33333333-4444-5555-6666-777777777777");
        var entity = new Entity("account", id) { ["accountid"] = id, ["name"] = "Acme, \"Quoted\"" };

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { entity });

        var tool = new ExecuteFetchXmlTool(fake.Client) { _envFolder = "test_export" };
        var res = await tool.ExecuteWithExportAsync(null, "<fetch><entity name='account'><attribute name='name'/></entity></fetch>", 100, false, "csv", false);

        Assert.IsFalse(res.IsError == true, res.GetText());
        var exportPath = Structured(res).GetProperty("exportPath").GetString()!;
        _filesToClean.Add(exportPath);

        var csv = File.ReadAllText(exportPath);
        Assert.IsFalse(csv.Contains("_id"));
        Assert.IsFalse(csv.Contains("accountid"));
        Assert.IsTrue(csv.Contains("\"Acme, \"\"Quoted\"\"\""));
    }

    [TestMethod]
    public async Task FetchXml_AutoExport_TriggersAbove500Rows_AndCapsInlinePreview()
    {
        var entities = Enumerable.Range(1, 505)
            .Select(i => new Entity("account", Guid.NewGuid()) { ["name"] = $"Acc {i}" })
            .ToList();

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection(entities);

        var tool = new ExecuteFetchXmlTool(fake.Client) { _envFolder = "test_export" };
        var res = await tool.ExecuteWithExportAsync(null, "<fetch><entity name='account'><attribute name='name'/></entity></fetch>", 5000, false, "auto", true);

        Assert.IsFalse(res.IsError == true, res.GetText());
        var sc = Structured(res);
        var exportPath = sc.GetProperty("exportPath").GetString()!;
        _filesToClean.Add(exportPath);

        Assert.IsTrue(sc.GetProperty("autoExported").GetBoolean());
        Assert.AreEqual("json", sc.GetProperty("exportFormat").GetString());
        Assert.AreEqual(505, sc.GetProperty("exportedRows").GetInt32());
        Assert.AreEqual(QueryExportHelper.InlinePreviewLimit, sc.GetProperty("records").GetArrayLength());

        var full = JsonDocument.Parse(File.ReadAllText(exportPath)).RootElement;
        Assert.AreEqual(505, full.GetArrayLength());
    }

    [TestMethod]
    public async Task FetchXml_InvalidExportFormat_ReturnsError()
    {
        using var fake = new FakeSdkClient();
        var tool = new ExecuteFetchXmlTool(fake.Client);
        var res = await tool.ExecuteWithExportAsync(null, "<fetch><entity name='account'/></fetch>", 10, false, "xlsx", true);
        Assert.IsTrue(res.IsError == true);
    }

    [TestMethod]
    public void SqlImportReadyRows_ConvertsODataLookupsAndStripsAnnotations()
    {
        var rows = new List<Dictionary<string, object>>
        {
            new()
            {
                ["accountid"] = "11111111-2222-3333-4444-555555555555",
                ["name"] = "Contoso",
                ["_parentaccountid_value"] = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
                ["_parentaccountid_value@Microsoft.Dynamics.CRM.lookuplogicalname"] = "account",
                ["@odata.etag"] = "W/\"123\"",
                ["createdon"] = "2026-01-01T00:00:00Z"
            }
        };

        var withId = QueryExportHelper.BuildImportReadyRowsFromSql(rows, "account", includeId: true);
        Assert.AreEqual("11111111-2222-3333-4444-555555555555", withId[0]["accountid"]);
        Assert.AreEqual("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", withId[0]["parentaccountid@account"]);
        Assert.IsFalse(withId[0].ContainsKey("@odata.etag"));
        Assert.IsFalse(withId[0].ContainsKey("createdon"));

        var withoutId = QueryExportHelper.BuildImportReadyRowsFromSql(rows, "account", includeId: false);
        Assert.IsFalse(withoutId[0].ContainsKey("accountid"));
    }
}
