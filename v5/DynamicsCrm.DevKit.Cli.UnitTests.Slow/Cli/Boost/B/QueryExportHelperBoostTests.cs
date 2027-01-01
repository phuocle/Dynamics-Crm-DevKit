#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Boost.B;

[TestClass]
public sealed class QueryExportHelperBoostTests
{
    private static string NewTemp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "devkit-boost-b-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, true); } catch { /* best effort */ }
    }

    private static FaultException<OrganizationServiceFault> Fault() =>
        new(new OrganizationServiceFault { Message = "nope" }, new FaultReason("nope"));

    private static EntityMetadata MetaWith(params AttributeMetadata[] attrs) =>
        TestMetadata.Entity("account", "Account", attrs);

    // ---- SupportsOverriddenCreatedOnAsync ----

    [TestMethod]
    public async Task Supports_BlankEntity_ReturnsTrue()
    {
        Assert.IsTrue(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(null, null, " "));
    }

    [TestMethod]
    public async Task Supports_NoServices_ReturnsTrue()
    {
        Assert.IsTrue(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(null, null, "account"));
    }

    [TestMethod]
    public async Task Supports_MetadataWithAttribute_ReturnsTrue()
    {
        using var fake = new FakeSdkClient
        {
            OnExecute = r => new RetrieveEntityResponse
            {
                Results = new ParameterCollection { { "EntityMetadata", MetaWith(TestMetadata.DateTime("overriddencreatedon")) } }
            }
        };
        var svc = new MetadataService(fake.Client);
        Assert.IsTrue(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(svc, null, "account"));
    }

    [TestMethod]
    public async Task Supports_MetadataWithoutAttributeOrNotValidForCreate_ReturnsFalse()
    {
        using var fake = new FakeSdkClient();
        var meta = MetaWith(TestMetadata.String("name"));
        fake.OnExecute = r => new RetrieveEntityResponse { Results = new ParameterCollection { { "EntityMetadata", meta } } };
        var svc = new MetadataService(fake.Client);
        Assert.IsFalse(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(svc, null, "account"));

        var readOnly = TestMetadata.DateTime("overriddencreatedon");
        TestMetadata.Set(readOnly, nameof(AttributeMetadata.IsValidForCreate), (bool?)false);
        meta = MetaWith(readOnly);
        Assert.IsFalse(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(svc, null, "account"));
    }

    [TestMethod]
    public async Task Supports_MetadataFault_ReturnsFalse()
    {
        using var fake = new FakeSdkClient { OnExecute = r => throw Fault() };
        var svc = new MetadataService(fake.Client);
        Assert.IsFalse(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(svc, null, "account"));
    }

    [TestMethod]
    public async Task Supports_EmptyMetadata_FallsBackToOrgService()
    {
        using var fake = new FakeSdkClient();
        var valid = TestMetadata.DateTime("overriddencreatedon");
        AttributeMetadata? attribute = valid;
        fake.OnExecute = r => r is RetrieveEntityRequest
            ? new RetrieveEntityResponse { Results = new ParameterCollection { { "EntityMetadata", MetaWith() } } }
            : new RetrieveAttributeResponse { Results = new ParameterCollection { { "AttributeMetadata", attribute! } } };
        var svc = new MetadataService(fake.Client);
        Assert.IsTrue(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(svc, fake.Client, "account"));

        TestMetadata.Set(valid, nameof(AttributeMetadata.IsValidForCreate), (bool?)false);
        Assert.IsFalse(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(svc, fake.Client, "account"));
    }

    [TestMethod]
    public async Task Supports_GenericMetadataErrorFallsThrough_ThenOrgServiceOutcomes()
    {
        using var fake = new FakeSdkClient();
        var mode = 0;
        fake.OnExecute = r =>
        {
            if (r is RetrieveEntityRequest) throw new InvalidOperationException("stub");
            if (mode == 0) throw Fault();
            if (mode == 1) throw new InvalidOperationException("stub");
            return new RetrieveAttributeResponse { Results = new ParameterCollection { { "AttributeMetadata", TestMetadata.DateTime("overriddencreatedon") } } };
        };
        var svc = new MetadataService(fake.Client);
        Assert.IsFalse(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(svc, fake.Client, "account"));
        mode = 1;
        Assert.IsTrue(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(svc, fake.Client, "account"));
        mode = 2;
        Assert.IsTrue(await QueryExportHelper.SupportsOverriddenCreatedOnAsync(null, fake.Client, "account"));
    }

    // ---- misc normalizers ----

    [TestMethod]
    public void NormalizeAndShouldExport_Cover_AllBranches()
    {
        Assert.IsTrue(QueryExportHelper.TryNormalizeExportFormat(" CSV ", out var f, out _));
        Assert.AreEqual("csv", f);
        Assert.IsFalse(QueryExportHelper.TryNormalizeExportFormat("xml", out _, out var err));
        StringAssert.Contains(err, "Invalid export_format");
        Assert.IsTrue(QueryExportHelper.ShouldExport("import_json", 0, out var eff, out var auto));
        Assert.AreEqual("import_json", eff);
        Assert.IsFalse(auto);
        Assert.IsFalse(QueryExportHelper.ShouldExport("none", 9999, out _, out _));
        Assert.IsTrue(QueryExportHelper.ShouldExport("auto", 501, out eff, out auto));
        Assert.IsTrue(auto);
        Assert.AreEqual("json", eff);
        Assert.IsFalse(QueryExportHelper.ShouldExport("auto", 5, out _, out _));
    }

    [TestMethod]
    public void TryNormalizeUtcIso8601_HandlesAllInputKinds()
    {
        Assert.IsNull(QueryExportHelper.TryNormalizeUtcIso8601(null));
        Assert.AreEqual("2024-01-02T03:04:05Z", QueryExportHelper.TryNormalizeUtcIso8601(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
        Assert.AreEqual("2024-01-02T03:04:05Z", QueryExportHelper.TryNormalizeUtcIso8601(new DateTimeOffset(2024, 1, 2, 5, 4, 5, TimeSpan.FromHours(2))));
        Assert.AreEqual("2024-01-02T03:04:05Z", QueryExportHelper.TryNormalizeUtcIso8601("2024-01-02T03:04:05Z"));
        Assert.IsNull(QueryExportHelper.TryNormalizeUtcIso8601("  "));
        Assert.AreEqual("not a date", QueryExportHelper.TryNormalizeUtcIso8601("not a date"));
        Assert.AreEqual("2024-01-02T03:04:05Z", QueryExportHelper.FormatUtcIso8601(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
        Assert.IsNotNull(QueryExportHelper.FormatUtcIso8601(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Local)));
    }

    // ---- import-ready builders ----

    [TestMethod]
    public void BuildImportReadyRecords_ConvertsEveryValueKind()
    {
        var partyId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var entity = new Entity("email", Guid.NewGuid());
        entity["subject"] = "hello";
        entity["count"] = 5;
        entity["flag"] = true;
        entity["amount"] = new Money(12.5m);
        entity["status"] = new OptionSetValue(3);
        entity["tags"] = new OptionSetValueCollection([new OptionSetValue(1), new OptionSetValue(2)]);
        entity["when"] = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        entity["ref"] = new EntityReference("contact", contactId);
        entity["emptyref"] = new EntityReference("contact", Guid.Empty);
        entity["noname"] = new EntityReference { Id = contactId };
        entity["guid"] = partyId;
        entity["other"] = new BoostOther();
        entity["nullval"] = null;
        entity["alias"] = new AliasedValue("a", "b", 1);
        entity["createdon"] = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        entity["owninguser"] = new EntityReference("systemuser", Guid.NewGuid());
        entity["amount_base"] = new Money(1m);
        entity["emailid"] = entity.Id;
        entity["to"] = new EntityCollection([
            new Entity("activityparty") { ["partyid"] = new EntityReference("contact", contactId), ["addressused"] = "a@b.c" },
            new Entity("activityparty") { ["addressused"] = "x@y.z" },
            new Entity("activityparty") { ["partyid"] = new EntityReference { Id = partyId } },
            new Entity("activityparty")
        ]);
        entity["emptyparties"] = new EntityCollection([new Entity("activityparty")]);
        entity["notparties"] = new EntityCollection([new Entity("other")]);

        var rows = QueryExportHelper.BuildImportReadyRecords([entity], includeId: true, preserveCreatedOn: true);
        var row = rows.Single();
        Assert.AreEqual(entity.Id.ToString("D"), row["emailid"]);
        Assert.AreEqual("hello", row["subject"]);
        Assert.AreEqual(12.5m, row["amount"]);
        Assert.AreEqual(3, row["status"]);
        CollectionAssert.AreEqual(new[] { 1, 2 }, (int[])row["tags"]!);
        Assert.AreEqual("2024-05-06T07:08:09Z", row["when"]);
        Assert.AreEqual(contactId.ToString("D"), row["ref@contact"]);
        Assert.AreEqual(contactId.ToString("D"), row["noname"]);
        Assert.IsTrue(row.ContainsKey("emptyref"));
        Assert.AreEqual(partyId.ToString("D"), row["guid"]);
        Assert.AreEqual("boost-other", row["other"]);
        Assert.IsFalse(row.ContainsKey("alias"));
        Assert.IsFalse(row.ContainsKey("owninguser"));
        Assert.IsFalse(row.ContainsKey("amount_base"));
        Assert.AreEqual("2020-01-01T00:00:00Z", row["overriddencreatedon"]);
        var parties = (List<Dictionary<string, object?>>)row["to"]!;
        Assert.AreEqual(3, parties.Count);
        Assert.IsFalse(row.ContainsKey("emptyparties"));
        Assert.IsTrue(row.ContainsKey("notparties"));

        var noId = QueryExportHelper.BuildImportReadyRecords([entity], includeId: false).Single();
        Assert.IsFalse(noId.ContainsKey("emailid"));
        Assert.IsFalse(noId.ContainsKey("overriddencreatedon"));
    }

    private sealed class BoostOther : IFormattable
    {
        public string ToString(string? format, IFormatProvider? formatProvider) => "boost-other";
        public override string ToString() => "boost-other";
    }

    [TestMethod]
    public void BuildImportReadyRecords_PrimaryKeyAttributeAndBlankLogicalName()
    {
        var id = Guid.NewGuid();
        var e = new Entity("account") { ["accountid"] = id, ["name"] = "x", ["overriddencreatedon"] = "2020-01-01T00:00:00Z", ["createdon"] = DateTime.UtcNow };
        var row = QueryExportHelper.BuildImportReadyRecords([e], true, true).Single();
        Assert.AreEqual(id.ToString("D"), row["accountid"]);
        Assert.AreEqual("2020-01-01T00:00:00Z", row["overriddencreatedon"]);

        var blank = new Entity { Id = Guid.NewGuid() };
        blank["name"] = "y";
        var blankRow = QueryExportHelper.BuildImportReadyRecords([blank], true).Single();
        Assert.AreEqual(1, blankRow.Count);
    }

    [TestMethod]
    public void BuildImportReadyRowsFromSql_ConvertsODataLookupsAndStripsSystemFields()
    {
        var rows = new List<Dictionary<string, object>>
        {
            new()
            {
                ["accountid"] = "1",
                ["name"] = "n",
                ["_parentaccountid_value"] = "p1",
                ["_parentaccountid_value@Microsoft.Dynamics.CRM.lookuplogicalname"] = "account",
                ["_ownerid_value"] = "o1",
                ["_createdby_value"] = "c1",
                ["_x_value"] = "x1",
                ["modifiedon"] = "skip",
                ["amount_base"] = 1,
                ["formatted@OData.Community.Display.V1.FormattedValue"] = "f",
                ["createdon"] = "2024-01-02T03:04:05Z",
                ["nothing"] = null!
            }
        };
        var noId = QueryExportHelper.BuildImportReadyRowsFromSql(rows, "account", includeId: false, preserveCreatedOn: true).Single();
        Assert.IsFalse(noId.ContainsKey("accountid"));
        Assert.AreEqual("p1", noId["parentaccountid@account"]);
        Assert.AreEqual("o1", noId["ownerid"]);
        Assert.AreEqual("x1", noId["x"]);
        Assert.IsFalse(noId.ContainsKey("createdby"));
        Assert.IsFalse(noId.ContainsKey("modifiedon"));
        Assert.IsFalse(noId.ContainsKey("amount_base"));
        Assert.AreEqual("2024-01-02T03:04:05Z", noId["overriddencreatedon"]);

        var withId = QueryExportHelper.BuildImportReadyRowsFromSql(rows, null, includeId: true).Single();
        Assert.AreEqual("1", withId["accountid"]);
        Assert.IsFalse(withId.ContainsKey("overriddencreatedon"));
    }

    [TestMethod]
    public void ApplyPreserveCreatedOn_DisplayAndObjectRows()
    {
        var display = new List<Dictionary<string, string>>
        {
            new() { ["name"] = "a", ["createdon"] = "2020-01-01" },
            new() { ["name"] = "b", ["createdon"] = "2020-01-02", ["overriddencreatedon"] = "keep" },
            new() { ["name"] = "c" }
        };
        var d = QueryExportHelper.ApplyPreserveCreatedOnToDisplayRows(display);
        Assert.AreEqual("2020-01-01", d[0]["overriddencreatedon"]);
        Assert.AreEqual("keep", d[1]["overriddencreatedon"]);
        Assert.IsFalse(d[2].ContainsKey("overriddencreatedon"));
        Assert.IsFalse(d[0].ContainsKey("createdon"));

        var objects = new List<Dictionary<string, object?>>
        {
            new() { ["name"] = "a", ["createdon"] = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), ["createdon@x"] = "skip" },
            new() { ["name"] = "b", ["createdon"] = "2020-01-02T00:00:00Z", ["overriddencreatedon"] = "keep" },
            new() { ["name"] = "c", ["createdon"] = " " },
            new() { ["name"] = "d" }
        };
        var o = QueryExportHelper.ApplyPreserveCreatedOnToObjectRows(objects);
        Assert.AreEqual("2020-01-01T00:00:00Z", o[0]["overriddencreatedon"]);
        Assert.IsFalse(o[0].ContainsKey("createdon@x"));
        Assert.AreEqual("keep", o[1]["overriddencreatedon"]);
        Assert.IsFalse(o[2].ContainsKey("overriddencreatedon"));
        Assert.IsFalse(o[3].ContainsKey("overriddencreatedon"));
    }

    // ---- WriteExportFile ----

    [TestMethod]
    public void WriteExportFile_Csv_DisplayRows_EscapesAndIncludesOrStripsId()
    {
        var root = NewTemp();
        try
        {
            var rows = new List<Dictionary<string, string>>
            {
                new() { ["_id"] = "1", ["accountid"] = "g", ["name"] = "a,b", ["note"] = "say \"hi\"" },
                new() { ["name"] = "line\nbreak", ["extra"] = "" }
            };
            var withId = QueryExportHelper.WriteExportFile(root, "dev", "Account Rows!", "csv", rows, null, true);
            StringAssert.EndsWith(withId, ".csv");
            StringAssert.Contains(Path.GetFileName(withId), "account_rows");
            var text = File.ReadAllText(withId);
            StringAssert.Contains(text, "_id,accountid,name,note,extra");
            StringAssert.Contains(text, "\"a,b\"");
            StringAssert.Contains(text, "\"say \"\"hi\"\"\"");
            Assert.IsTrue(File.ReadAllBytes(withId).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));

            var noId = QueryExportHelper.WriteExportFile(root, "dev", "account", "csv", rows, null, false);
            var header = File.ReadAllLines(noId)[0];
            Assert.AreEqual("name,note,extra", header.TrimStart('\uFEFF'));
        }
        finally { Cleanup(root); }
    }

    [TestMethod]
    public void WriteExportFile_Csv_ObjectRows_FormatsValues()
    {
        var root = NewTemp();
        try
        {
            var rows = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["name"] = "x", ["flag"] = true, ["off"] = false, ["when"] = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                    ["num"] = 1.5m, ["nothing"] = null, ["list"] = new[] { 1, 2 }, ["accountid"] = "id"
                }
            };
            var path = QueryExportHelper.WriteExportFile(root, "dev", "account", "csv", null, rows, false);
            var lines = File.ReadAllLines(path);
            Assert.IsFalse(lines[0].Contains("accountid"));
            StringAssert.Contains(lines[1], "true,false,2024-01-02T03:04:05Z,1.5,,\"[1,2]\"");

            var empty = QueryExportHelper.WriteExportFile(root, "dev", "", "csv", null, null, true);
            Assert.AreEqual(1, File.ReadAllLines(empty).Length);
            StringAssert.Contains(Path.GetFileName(empty), "query_");
        }
        finally { Cleanup(root); }
    }

    [TestMethod]
    public void WriteExportFile_ImportJson_WritesObjectRowsAsIs()
    {
        var root = NewTemp();
        try
        {
            var rows = new List<Dictionary<string, object?>> { new() { ["name"] = "x", ["n"] = 2 } };
            var path = QueryExportHelper.WriteExportFile(root, "dev", "account", "import_json", null, rows, true);
            StringAssert.EndsWith(path, "_import.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            Assert.AreEqual("x", doc.RootElement[0].GetProperty("name").GetString());
            Assert.IsFalse(File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));

            var emptyPath = QueryExportHelper.WriteExportFile(root, "dev", "account", "import_json", null, null, true);
            using var empty = JsonDocument.Parse(File.ReadAllText(emptyPath));
            Assert.AreEqual(0, empty.RootElement.GetArrayLength());
        }
        finally { Cleanup(root); }
    }

    [TestMethod]
    public void WriteExportFile_Json_DisplayAndObjectRows_StripIdWhenRequested()
    {
        var root = NewTemp();
        try
        {
            var display = new List<Dictionary<string, string>> { new() { ["_id"] = "1", ["accountid"] = "g", ["name"] = "a" } };
            var p1 = QueryExportHelper.WriteExportFile(root, "dev", "account", "json", display, null, false);
            using (var doc = JsonDocument.Parse(File.ReadAllText(p1)))
            {
                Assert.IsFalse(doc.RootElement[0].TryGetProperty("_id", out _));
                Assert.IsFalse(doc.RootElement[0].TryGetProperty("accountid", out _));
                Assert.AreEqual("a", doc.RootElement[0].GetProperty("name").GetString());
            }
            var p2 = QueryExportHelper.WriteExportFile(root, "dev", "account", "json", display, null, true);
            using (var doc = JsonDocument.Parse(File.ReadAllText(p2)))
                Assert.IsTrue(doc.RootElement[0].TryGetProperty("_id", out _));

            var objects = new List<Dictionary<string, object?>> { new() { ["_id"] = "1", ["accountid"] = "g", ["name"] = "a" } };
            var p3 = QueryExportHelper.WriteExportFile(root, "dev", "account", "json", null, objects, false);
            using (var doc = JsonDocument.Parse(File.ReadAllText(p3)))
            {
                Assert.IsFalse(doc.RootElement[0].TryGetProperty("_id", out _));
                Assert.IsFalse(doc.RootElement[0].TryGetProperty("accountid", out _));
            }
            var p4 = QueryExportHelper.WriteExportFile(root, "dev", "account", "json", null, objects, true);
            using (var doc = JsonDocument.Parse(File.ReadAllText(p4)))
                Assert.IsTrue(doc.RootElement[0].TryGetProperty("accountid", out _));
            var p5 = QueryExportHelper.WriteExportFile(root, "dev", "", "json", null, null, false);
            using (var doc = JsonDocument.Parse(File.ReadAllText(p5)))
                Assert.AreEqual(0, doc.RootElement.GetArrayLength());
        }
        finally { Cleanup(root); }
    }

    [TestMethod]
    public void BuildImportHint_UsesEntityOrPlaceholder()
    {
        StringAssert.Contains(QueryExportHelper.BuildImportHint("account", "C:\\x.json"), "entity_name='account'");
        StringAssert.Contains(QueryExportHelper.BuildImportHint(" ", "C:\\x.json"), "<entity_logical_name>");
    }
}
