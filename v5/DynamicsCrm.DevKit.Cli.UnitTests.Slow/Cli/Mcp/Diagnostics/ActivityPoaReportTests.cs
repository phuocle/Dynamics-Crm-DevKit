#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Diagnostics;

[TestClass]
public sealed class ActivityPoaReportTests
{
    [TestMethod]
    public void Inspect_CombinesConcreteAndActivityPointerCountsIntoDisjointBuckets()
    {
        using var fake = CreateClient();
        var queries = new List<XElement>();
        fake.OnRetrieveMultiple = request =>
        {
            var fetch = Parse(request);
            queries.Add(fetch);
            return fetch.Descendants("link-entity").Any()
                ? new EntityCollection([
                    Row(new OptionSetValue(4202), 0, 1, 400),
                    Row(4202, unchecked((int)0x80000000), 1, 7)])
                : new EntityCollection([
                    Row("email", 1, 0, 5501),
                    Row("4202", null, 0, 5),
                    Row("task", 0, 1, 3)]);
        };

        var result = ActivityPoaReport.Inspect(fake.Client, null, null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(5916L, output.GetProperty("totalPoaRows").GetInt64());
        var email = output.GetProperty("rows")[0];
        Assert.AreEqual("email", email.GetProperty("activityType").GetString());
        Assert.AreEqual(4202, email.GetProperty("objectTypeCode").GetInt32());
        AssertCounts(email, 5913, 5501, 400, 7, 5);
        var task = output.GetProperty("rows")[1];
        Assert.AreEqual("task", task.GetProperty("activityType").GetString());
        AssertCounts(task, 3, 0, 3, 0, 0);
        Assert.AreEqual(2, queries.Count);
        Assert.IsTrue(queries.All(query => (string?)query.Attribute("aggregate") == "true"));
        CollectionAssert.AreEqual(new[] { "4202", "4212" }, queries[0].Descendants("condition").Single()
            .Elements("value").Select(value => value.Value).ToArray());
        var join = queries[1].Descendants("link-entity").Single();
        Assert.AreEqual("activitypointer", (string?)join.Attribute("name"));
        Assert.AreEqual("activityid", (string?)join.Attribute("from"));
        Assert.AreEqual("objectid", (string?)join.Attribute("to"));
        Assert.AreEqual("4200", (string?)queries[1].Element("entity")!.Element("filter")!.Element("condition")!.Attribute("value"));
    }

    [TestMethod]
    public void Inspect_ScopesBothBranchesToOneActivityAndReportsZeroForExplicitType()
    {
        using var fake = CreateClient();
        var recordId = Guid.NewGuid();
        var queries = new List<XElement>();
        fake.OnRetrieveMultiple = request =>
        {
            queries.Add(Parse(request));
            return new EntityCollection();
        };

        var result = ActivityPoaReport.Inspect(fake.Client, "Email Messages", recordId.ToString(), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(recordId, output.GetProperty("recordId").GetGuid());
        Assert.AreEqual(0L, output.GetProperty("totalPoaRows").GetInt64());
        Assert.AreEqual("email", output.GetProperty("rows")[0].GetProperty("activityType").GetString());
        AssertCounts(output.GetProperty("rows")[0], 0, 0, 0, 0, 0);
        Assert.AreEqual(2, queries.Count);
        foreach (var query in queries)
        {
            var objectId = query.Descendants("condition").Single(condition => (string?)condition.Attribute("attribute") == "objectid");
            Assert.AreEqual(recordId.ToString(), (string?)objectId.Attribute("value"));
        }
        Assert.AreEqual("4202", (string?)queries[0].Descendants("condition").First().Attribute("value"));
        Assert.AreEqual("4202", (string?)queries[1].Descendants("link-entity").Single().Descendants("condition").Single().Attribute("value"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Inspect_FallsBackToPagingAndCountsMoreThanFiveThousandRows(bool returnsIncompleteAggregate)
    {
        using var fake = CreateClient();
        var cookie = "<cookie page=\"1\"><principalobjectaccessid last=\"00000000-0000-0000-0000-000000000001\" /></cookie>";
        var pages = new List<XElement>();
        fake.OnRetrieveMultiple = request =>
        {
            var fetch = Parse(request);
            if (!fetch.Descendants("link-entity").Any())
                return new EntityCollection([Row(4202, 1, 0, 3)]);
            if ((string?)fetch.Attribute("aggregate") == "true")
            {
                if (returnsIncompleteAggregate)
                    return new EntityCollection([Row(4202, 0, 1, 9000)]) { MoreRecords = true };
                throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = unchecked((int)0x8004E023) });
            }
            pages.Add(fetch);
            return (int?)fetch.Attribute("page") == 1
                ? new EntityCollection(Enumerable.Range(0, 5000).Select(_ => Row(4202, 0, 1)).ToList())
                    { MoreRecords = true, PagingCookie = cookie }
                : new EntityCollection(Enumerable.Range(0, 4).Select(_ => Row(new OptionSetValue(4202), 1, 1)).ToList());
        };

        var result = ActivityPoaReport.Inspect(fake.Client, "email", null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(5007L, output.GetProperty("totalPoaRows").GetInt64());
        AssertCounts(output.GetProperty("rows")[0], 5007, 3, 5000, 4, 0);
        Assert.AreEqual(2, pages.Count);
        Assert.AreEqual(5000, (int?)pages[0].Attribute("count"));
        Assert.IsNull(pages[0].Attribute("paging-cookie"));
        Assert.AreEqual(2, (int?)pages[1].Attribute("page"));
        Assert.AreEqual(cookie, (string?)pages[1].Attribute("paging-cookie"));
        Assert.AreEqual("principalobjectaccessid", (string?)pages[1].Descendants("order").Single().Attribute("attribute"));
    }

    [TestMethod]
    public void Inspect_DoesNotReturnAPartialCountIfAPageCannotBeContinued()
    {
        using var fake = CreateClient();
        fake.OnRetrieveMultiple = request =>
        {
            var fetch = Parse(request);
            return (string?)fetch.Attribute("aggregate") == "true"
                ? new EntityCollection() { MoreRecords = true }
                : new EntityCollection([Row(4202, 1, 0)]) { MoreRecords = true };
        };

        var result = ActivityPoaReport.Inspect(fake.Client, "email", null, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "usable POA paging cookie");
        Assert.IsFalse(result.StructuredContent!.Value.TryGetProperty("totalPoaRows", out _));
    }

    [TestMethod]
    [DataRow("account")]
    [DataRow("activitypointer")]
    public void Inspect_RejectsNonConcreteActivityTables(string table)
    {
        using var fake = CreateClient();
        fake.OnRetrieveMultiple = _ => throw new AssertFailedException("Validation should happen before reading POA.");

        var result = ActivityPoaReport.Inspect(fake.Client, table, null, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "is not a concrete Activity table");
    }

    [TestMethod]
    public void Inspect_RejectsEmptyRecordGuidBeforeReadingMetadata()
    {
        using var fake = new FakeSdkClient();
        var requests = 0;
        fake.OnExecute = _ => { requests++; return new OrganizationResponse(); };
        var result = ActivityPoaReport.Inspect(fake.Client, "email", Guid.Empty.ToString(), CancellationToken.None);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "non-empty activity GUID");
        Assert.AreEqual(0, requests);
    }

    private static FakeSdkClient CreateClient()
    {
        var fake = new FakeSdkClient();
        fake.OnExecute = request => request is RetrieveAllEntitiesRequest
            ? new RetrieveAllEntitiesResponse
            {
                Results =
                {
                    ["EntityMetadata"] = new[]
                    {
                        Metadata("email", "Email Messages", 4202, true),
                        Metadata("task", "Tasks", 4212, true),
                        Metadata("activitypointer", "Activities", 4200, true),
                        Metadata("account", "Accounts", 1, false)
                    }
                }
            }
            : throw new InvalidOperationException($"Unexpected SDK request '{request.RequestName}'.");
        return fake;
    }

    private static EntityMetadata Metadata(string logicalName, string displayName, int code, bool isActivity)
    {
        var table = new EntityMetadata
        {
            LogicalName = logicalName,
            DisplayName = new Label(displayName, 1033) { UserLocalizedLabel = new LocalizedLabel(displayName, 1033) }
        };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(table, code);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsActivity))!.SetValue(table, isActivity);
        return table;
    }

    private static XElement Parse(QueryBase query) => XElement.Parse(((FetchExpression)query).Query);

    private static Entity Row(object activityType, int? direct, int? inherited, int? count = null)
    {
        var row = new Entity("principalobjectaccess", Guid.NewGuid())
        {
            ["activity_type"] = new AliasedValue("principalobjectaccess", "objecttypecode", activityType)
        };
        if (direct.HasValue)
            row["direct_mask"] = new AliasedValue("principalobjectaccess", "accessrightsmask", direct.Value);
        if (inherited.HasValue)
            row["inherited_mask"] = new AliasedValue("principalobjectaccess", "inheritedaccessrightsmask", inherited.Value);
        if (count.HasValue)
            row["poa_count"] = new AliasedValue("principalobjectaccess", "principalobjectaccessid", count.Value);
        return row;
    }

    private static void AssertCounts(JsonElement row, long total, long directOnly, long inheritedOnly, long both, long noRights)
    {
        Assert.AreEqual(total, row.GetProperty("poaRows").GetInt64());
        Assert.AreEqual(directOnly, row.GetProperty("directOnlyRows").GetInt64());
        Assert.AreEqual(inheritedOnly, row.GetProperty("inheritedOnlyRows").GetInt64());
        Assert.AreEqual(both, row.GetProperty("bothRows").GetInt64());
        Assert.AreEqual(noRights, row.GetProperty("noRightsRows").GetInt64());
    }

    [TestMethod]
    public void Inspect_TableScope_CountsRegularTableAndDistinguishesFromActivity()
    {
        using var fake = CreateExtendedClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;
        fake.OnDelete = (_, _) => writes++;
        XElement? capturedFetch = null;
        fake.OnRetrieveMultiple = request =>
        {
            capturedFetch = Parse(request);
            return new EntityCollection([
                PoaRow(1, 1, 0),
                PoaRow(1, 0, 1),
                PoaRow(1, 1, 1),
                PoaRow(1, 0, 0)
            ]);
        };

        var options = McpPayload.From(new JsonObject { ["scope"] = "table" });
        var result = ActivityPoaReport.Inspect(fake.Client, "account", null, options, maxRecords: 100, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual("table", output.GetProperty("scope").GetString());
        Assert.AreEqual("account", output.GetProperty("entity").GetString());
        Assert.AreEqual("table", output.GetProperty("tableKind").GetString());
        Assert.AreEqual(1, output.GetProperty("objectTypeCode").GetInt32());
        Assert.AreEqual("complete", output.GetProperty("completeness").GetString());
        Assert.IsFalse(output.GetProperty("isTruncated").GetBoolean());
        Assert.AreEqual(4L, output.GetProperty("totalPoaRows").GetInt64());
        Assert.AreEqual(1L, output.GetProperty("directOnlyRows").GetInt64());
        Assert.AreEqual(1L, output.GetProperty("inheritedOnlyRows").GetInt64());
        Assert.AreEqual(1L, output.GetProperty("bothRows").GetInt64());
        Assert.AreEqual(1L, output.GetProperty("noRightsRows").GetInt64());
        Assert.IsNotNull(capturedFetch);
        Assert.AreEqual(100, (int?)capturedFetch!.Attribute("count"));
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public void Inspect_OrganizationScope_MixedRegularAndActivityTables_WithStableTieBreakingAndTopN()
    {
        using var fake = CreateExtendedClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;
        fake.OnDelete = (_, _) => writes++;
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            // Three tables tied at 2 POA rows each: zebra (10001), account (1), contact (2)
            // Plus email (4202, activity) with 1 POA row
            PoaRow(10001, 1, 0), PoaRow(10001, 0, 1),
            PoaRow(2, 1, 0), PoaRow(2, 1, 1),
            PoaRow(1, 0, 1), PoaRow(1, 0, 1),
            PoaRow(4202, 1, 0)
        ]);

        var options = McpPayload.From(new JsonObject { ["scope"] = "organization", ["top_n"] = 2 });
        var result = ActivityPoaReport.Inspect(fake.Client, null, null, options, maxRecords: 500, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual("organization", output.GetProperty("scope").GetString());
        Assert.AreEqual(2, output.GetProperty("topN").GetInt32());
        Assert.AreEqual(500, output.GetProperty("scanLimit").GetInt32());
        Assert.AreEqual(4, output.GetProperty("totalTablesObserved").GetInt32());
        Assert.AreEqual(3, output.GetProperty("regularTablesObserved").GetInt32());
        Assert.AreEqual(1, output.GetProperty("activityTablesObserved").GetInt32());
        Assert.AreEqual(7L, output.GetProperty("totalPoaRows").GetInt64());
        Assert.AreEqual("complete", output.GetProperty("completeness").GetString());
        Assert.IsFalse(output.GetProperty("isTruncated").GetBoolean());

        var rows = output.GetProperty("rows");
        Assert.AreEqual(2, rows.GetArrayLength());
        // Stable secondary tie-break: account < contact < zebra (OrdinalIgnoreCase)
        Assert.AreEqual(1, rows[0].GetProperty("rank").GetInt32());
        Assert.AreEqual("account", rows[0].GetProperty("entity").GetString());
        Assert.AreEqual("table", rows[0].GetProperty("tableKind").GetString());
        Assert.AreEqual(2L, rows[0].GetProperty("poaRows").GetInt64());

        Assert.AreEqual(2, rows[1].GetProperty("rank").GetInt32());
        Assert.AreEqual("contact", rows[1].GetProperty("entity").GetString());
        Assert.AreEqual("table", rows[1].GetProperty("tableKind").GetString());
        Assert.AreEqual(2L, rows[1].GetProperty("poaRows").GetInt64());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public void Inspect_OrganizationScope_TruncatesAtScanLimitAndContinuesWithCursor()
    {
        using var fake = CreateExtendedClient();
        var cookie1 = "<cookie page=\"1\"><principalobjectaccessid last=\"00000000-0000-0000-0000-000000000010\" /></cookie>";
        var pages = new List<XElement>();
        fake.OnRetrieveMultiple = request =>
        {
            var fetch = Parse(request);
            pages.Add(fetch);
            var page = (int?)fetch.Attribute("page") ?? 1;
            return page == 1
                ? new EntityCollection([PoaRow(1, 1, 0), PoaRow(4202, 0, 1)]) { MoreRecords = true, PagingCookie = cookie1 }
                : new EntityCollection([PoaRow(4202, 1, 1)]) { MoreRecords = false };
        };

        // Page 1: bounded to max_records=2 -> truncated with cursor + completeness warning
        var firstOptions = McpPayload.From(new JsonObject { ["scope"] = "organization", ["top_n"] = 10 });
        var first = ActivityPoaReport.Inspect(fake.Client, null, null, firstOptions, maxRecords: 2, CancellationToken.None);

        Assert.IsFalse(first.IsError == true, first.GetText());
        var firstOut = first.StructuredContent!.Value;
        Assert.AreEqual("partial", firstOut.GetProperty("completeness").GetString());
        Assert.IsTrue(firstOut.GetProperty("isTruncated").GetBoolean());
        var nextCursor = firstOut.GetProperty("nextCursor").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(nextCursor));
        Assert.IsTrue(firstOut.GetProperty("warnings").EnumerateArray().Any(w => w.GetString()!.Contains("partial", StringComparison.OrdinalIgnoreCase)));

        // Page 2: resume with cursor -> complete
        var secondOptions = McpPayload.From(new JsonObject { ["scope"] = "organization", ["top_n"] = 10, ["cursor"] = nextCursor });
        var second = ActivityPoaReport.Inspect(fake.Client, null, null, secondOptions, maxRecords: 2, CancellationToken.None);

        Assert.IsFalse(second.IsError == true, second.GetText());
        var secondOut = second.StructuredContent!.Value;
        Assert.AreEqual("complete", secondOut.GetProperty("completeness").GetString());
        Assert.IsFalse(secondOut.GetProperty("isTruncated").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, secondOut.GetProperty("nextCursor").ValueKind);
        Assert.AreEqual("email", secondOut.GetProperty("rows")[0].GetProperty("entity").GetString());
        Assert.AreEqual("activity", secondOut.GetProperty("rows")[0].GetProperty("tableKind").GetString());
        Assert.AreEqual(2, pages.Count);
        Assert.AreEqual(2, (int?)pages[1].Attribute("page"));
        Assert.AreEqual(cookie1, (string?)pages[1].Attribute("paging-cookie"));
    }

    [TestMethod]
    [DataRow("virtual_item", "virtual tables")]
    [DataRow("organization", "OrganizationOwned")]
    [DataRow("account_contact_assoc", "intersect")]
    [DataRow("principalobjectaccess", "POA system table")]
    [DataRow("activitypointer", "abstract base Activity")]
    public void Inspect_TableScope_RejectsUnsupportedTablesBeforeQueryingPoa(string tableName, string expectedReason)
    {
        using var fake = CreateExtendedClient();
        fake.OnRetrieveMultiple = _ => throw new AssertFailedException("POA should not be queried for unsupported tables.");

        var options = McpPayload.From(new JsonObject { ["scope"] = "table" });
        var result = ActivityPoaReport.Inspect(fake.Client, tableName, null, options, maxRecords: 50, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), expectedReason);
    }

    [TestMethod]
    public void Inspect_TableScope_DistinguishesPermissionDeniedFromZeroRows()
    {
        // 1. Permission denied -> IsError=true with errorKind=permission_denied
        using (var denied = CreateExtendedClient())
        {
            denied.OnRetrieveMultiple = _ => throw new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault
                {
                    ErrorCode = unchecked((int)0x80040220),
                    Message = "Principal user is missing prvReadPrincipalObjectAccess privilege."
                });

            var options = McpPayload.From(new JsonObject { ["scope"] = "table" });
            var deniedResult = ActivityPoaReport.Inspect(denied.Client, "account", null, options, maxRecords: 50, CancellationToken.None);

            Assert.IsTrue(deniedResult.IsError == true);
            StringAssert.Contains(deniedResult.GetText(), "Permission denied");
            Assert.AreEqual("permission_denied", deniedResult.StructuredContent!.Value
                .GetProperty("details").GetProperty("errorKind").GetString());
        }

        // 2. Legitimate zero rows -> IsError=false with totalPoaRows=0
        using (var zero = CreateExtendedClient())
        {
            zero.OnRetrieveMultiple = _ => new EntityCollection();

            var options = McpPayload.From(new JsonObject { ["scope"] = "table" });
            var zeroResult = ActivityPoaReport.Inspect(zero.Client, "account", null, options, maxRecords: 50, CancellationToken.None);

            Assert.IsFalse(zeroResult.IsError == true, zeroResult.GetText());
            Assert.AreEqual(0L, zeroResult.StructuredContent!.Value.GetProperty("totalPoaRows").GetInt64());
            Assert.AreEqual("complete", zeroResult.StructuredContent!.Value.GetProperty("completeness").GetString());
        }
    }

    [TestMethod]
    public void Inspect_OptionsOverload_PreservesLegacyActivityBehaviorWhenScopeOmitted()
    {
        using var fake = CreateClient();
        fake.OnRetrieveMultiple = request =>
        {
            var fetch = Parse(request);
            return fetch.Descendants("link-entity").Any()
                ? new EntityCollection([Row(4202, 0, 1, 10)])
                : new EntityCollection([Row(4202, 1, 0, 5)]);
        };

        var result = ActivityPoaReport.Inspect(fake.Client, null, null, McpPayload.From(null), maxRecords: null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(15L, output.GetProperty("totalPoaRows").GetInt64());
        Assert.AreEqual("email", output.GetProperty("rows")[0].GetProperty("activityType").GetString());
    }

    private static FakeSdkClient CreateExtendedClient()
    {
        var fake = new FakeSdkClient();
        var virtualTable = Metadata("virtual_item", "Virtual Items", 10050, false);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.DataProviderId))!.SetValue(virtualTable, Guid.NewGuid());

        var orgOwned = Metadata("organization", "Organizations", 1019, false);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.OwnershipType))!.SetValue(orgOwned, OwnershipTypes.OrganizationOwned);

        var intersect = Metadata("account_contact_assoc", "Account Contacts", 10051, false);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsIntersect))!.SetValue(intersect, true);

        var poaTable = Metadata("principalobjectaccess", "Principal Object Access", 10052, false);

        fake.OnExecute = request => request is RetrieveAllEntitiesRequest
            ? new RetrieveAllEntitiesResponse
            {
                Results =
                {
                    ["EntityMetadata"] = new[]
                    {
                        Metadata("email", "Email Messages", 4202, true),
                        Metadata("task", "Tasks", 4212, true),
                        Metadata("activitypointer", "Activities", 4200, true),
                        Metadata("account", "Accounts", 1, false),
                        Metadata("contact", "Contacts", 2, false),
                        Metadata("zebra", "Zebras", 10001, false),
                        virtualTable,
                        orgOwned,
                        intersect,
                        poaTable
                    }
                }
            }
            : throw new InvalidOperationException($"Unexpected SDK request '{request.RequestName}'.");
        return fake;
    }

    private static Entity PoaRow(int objectTypeCode, int? direct, int? inherited)
    {
        var row = new Entity("principalobjectaccess", Guid.NewGuid())
        {
            ["object_type"] = new AliasedValue("principalobjectaccess", "objecttypecode", objectTypeCode)
        };
        if (direct.HasValue)
            row["direct_mask"] = new AliasedValue("principalobjectaccess", "accessrightsmask", direct.Value);
        if (inherited.HasValue)
            row["inherited_mask"] = new AliasedValue("principalobjectaccess", "inheritedaccessrightsmask", inherited.Value);
        return row;
    }
}
