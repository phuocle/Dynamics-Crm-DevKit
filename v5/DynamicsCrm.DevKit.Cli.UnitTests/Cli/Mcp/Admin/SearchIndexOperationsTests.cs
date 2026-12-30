using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
public sealed class SearchIndexOperationsTests
{
    private static readonly Guid OrgId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid QuickFindId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SysAdminTemplateId = new("627090ff-40a3-4053-8790-584edc5be201");

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("test", fake.Client, dryRun, null, fake.Client, null, null, null, null, null);

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static Entity MakeOrg(bool searchEnabled) => new("organization", OrgId)
    {
        ["organizationid"] = OrgId,
        ["isexternalsearchindexenabled"] = searchEnabled
    };

    private static Entity MakeQuickFindView(string fetchXml) => new("savedquery", QuickFindId)
    {
        ["savedqueryid"] = QuickFindId,
        ["name"] = "Quick Find Active Accounts",
        ["querytype"] = 4,
        ["isdefault"] = true,
        ["statecode"] = new OptionSetValue(0),
        ["fetchxml"] = fetchXml
    };

    private static void SetupSysAdmin(FakeSdkClient fake)
    {
        var prevExec = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            return prevExec != null ? prevExec(req) : throw new InvalidOperationException($"Unexpected {req.RequestName}");
        };
    }

    private static Entity MakeSysAdminRole() => new("role", Guid.NewGuid())
    {
        ["name"] = "System Administrator",
        ["roletemplateid"] = new EntityReference("roletemplate", SysAdminTemplateId)
    };

    private static bool IsRoleQuery(QueryBase q) =>
        (q is QueryExpression qe && qe.EntityName == "role") ||
        (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase) ||
         q is FetchExpression fe2 && fe2.Query.Contains("entity name=\"role\"", StringComparison.OrdinalIgnoreCase));

    [TestMethod]
    public async Task QuickFind_TwoDeferredEditsPreserveColumnsFromDraft()
    {
        var table = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"),
            TestMetadata.String("telephone1", "Phone"), TestMetadata.String("emailaddress1", "Email"));
        const string original = "<fetch><entity name='account'><filter type='or' isquickfindfields='1'><condition attribute='name' operator='like' value='{0}'/></filter></entity></fetch>";
        string draft = original;
        int reads = 0, writes = 0, publishes = 0;
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query => IsRoleQuery(query) ? new EntityCollection([MakeSysAdminRole()])
            : new EntityCollection([MakeQuickFindView(original)]);
        fake.OnExecute = req =>
        {
            if (req is RetrieveUnpublishedMultipleRequest { Query: QueryExpression { EntityName: "savedquery" } })
            {
                reads++;
                return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection([MakeQuickFindView(draft)]) } };
            }
            if (req is PublishXmlRequest or PublishAllXmlRequest or PublishAllXmlAsyncRequest) publishes++;
            return req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { table } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = table } },
                _ => throw new InvalidOperationException(req.RequestName)
            };
        };
        fake.OnUpdate = row => { writes++; draft = row.GetAttributeValue<string>("fetchxml"); };
        var tool = new DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageAdminTool(DraftFixture.Resolver(MakeBundle(fake)));
        foreach (var column in new[] { "emailaddress1", "telephone1" })
        {
            var result = await tool.InvokeAsync(resource: "search_index", action: "set_find_columns", entity_name: "account",
                payload: new JsonObject { ["add_columns"] = new JsonArray(column), ["publish"] = false });
            Assert.IsFalse(result.IsError == true, result.GetText());
            Assert.IsFalse(result.StructuredContent!.Value.GetProperty("published").GetBoolean());
        }
        Assert.AreEqual(2, reads);
        Assert.AreEqual(2, writes);
        Assert.AreEqual(0, publishes);
        CollectionAssert.AreEquivalent(new[] { "name", "emailaddress1", "telephone1" }, SearchIndexOperations.ExtractQuickFindColumns(draft));
    }

    [TestMethod]
    public async Task Status_OrgAndTable_ReturnsIndexedTablesAndQuickFindColumns()
    {
        var acc = TestMetadata.Entity("account", "Account");
        typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(acc, false);
        acc.SyncToExternalSearchIndex = true;
        var custom = TestMetadata.Entity("dks_item", "Item");
        typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(custom, true);
        custom.SyncToExternalSearchIndex = true;
        var unindexed = TestMetadata.Entity("contact", "Contact");
        typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(unindexed, false);
        unindexed.SyncToExternalSearchIndex = false;

        var qfFetch = "<fetch><entity name='account'><attribute name='name'/><filter type='and'><condition attribute='statecode' operator='eq' value='0'/></filter><filter type='or' isquickfindfields='1'><condition attribute='name' operator='like' value='{0}'/><condition attribute='telephone1' operator='like' value='{0}'/></filter></entity></fetch>";

        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        fake.OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "organization"
            ? new EntityCollection(new List<Entity> { MakeOrg(true) })
            : new EntityCollection(new List<Entity> { MakeQuickFindView(qfFetch) });
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { acc, custom, unindexed } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = acc } },
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var conn = MakeBundle(fake);

        // Org status
        var orgRes = await SearchIndexOperations.RunAsync(conn, "status", null, null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(orgRes.IsError == true, orgRes.GetText());
        var orgSc = Structured(orgRes);
        Assert.IsTrue(orgSc.GetProperty("organization").GetProperty("isExternalSearchIndexEnabled").GetBoolean());
        Assert.AreEqual(2, orgSc.GetProperty("indexedTableCount").GetInt32());

        // Custom only
        var customRes = await SearchIndexOperations.RunAsync(conn, "status", null, null, McpPayload.From(new JsonObject { ["custom_only"] = true }), null, CancellationToken.None);
        Assert.AreEqual(1, Structured(customRes).GetProperty("indexedTableCount").GetInt32());

        // Table status
        var tblRes = await SearchIndexOperations.RunAsync(conn, "status", null, "account", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(tblRes.IsError == true, tblRes.GetText());
        var tbl = Structured(tblRes).GetProperty("table");
        Assert.IsTrue(tbl.GetProperty("syncToExternalSearchIndex").GetBoolean());
        CollectionAssert.AreEqual(new[] { "name", "telephone1" }, tbl.GetProperty("findColumns").EnumerateArray().Select(x => x.GetString()).ToArray());
    }

    [TestMethod]
    public async Task SetOrg_DryRunDefault_EnableLive_AndDisableRequiresElicitation()
    {
        var orgEnabled = false;
        var updatedCount = 0;

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe && qe.EntityName == "organization")
                return new EntityCollection(new List<Entity> { MakeOrg(orgEnabled) });
            if (IsRoleQuery(q))
                return new EntityCollection(new List<Entity> { MakeSysAdminRole() });
            return new EntityCollection();
        };
        fake.OnUpdate = e =>
        {
            updatedCount++;
            orgEnabled = e.GetAttributeValue<bool>("isexternalsearchindexenabled");
        };
        SetupSysAdmin(fake);

        var dryConn = MakeBundle(fake, dryRun: true);
        var conn = MakeBundle(fake);

        // Server-level dry-run previews without writing
        var dryRes = await SearchIndexOperations.RunAsync(dryConn, "set_org", null, null, McpPayload.From(new JsonObject { ["enabled"] = true }), null, CancellationToken.None);
        Assert.IsFalse(dryRes.IsError == true, dryRes.GetText());
        Assert.AreEqual("not_executed", Structured(dryRes).GetProperty("status").GetString());
        Assert.AreEqual(0, updatedCount);

        // Live enable (no elicitation needed)
        var enableRes = await SearchIndexOperations.RunAsync(conn, "set_org", null, null, McpPayload.From(new JsonObject { ["enabled"] = true }), null, CancellationToken.None);
        Assert.IsFalse(enableRes.IsError == true, enableRes.GetText());
        Assert.AreEqual("updated", Structured(enableRes).GetProperty("status").GetString());
        Assert.IsTrue(orgEnabled);

        // Live disable declined by user -> blocked without writing (IsError=false per standardized Elicitation policy)
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> decline = (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });
        var declinedRes = await SearchIndexOperations.RunAsync(conn, "set_org", null, null, McpPayload.From(new JsonObject { ["enabled"] = false }), decline, CancellationToken.None);
        Assert.IsFalse(declinedRes.IsError == true, declinedRes.GetText());
        Assert.AreEqual("confirmation_declined", Structured(declinedRes).GetProperty("status").GetString());
        Assert.IsFalse(Structured(declinedRes).GetProperty("executed").GetBoolean());
        Assert.IsTrue(orgEnabled);

        // Live disable with elicitation accepted -> succeeds
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> accept = (_, _) =>
            Task.FromResult(new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["confirm_disable_org_search"] = JsonDocument.Parse("true").RootElement } });
        var disableRes = await SearchIndexOperations.RunAsync(conn, "set_org", null, null, McpPayload.From(new JsonObject { ["enabled"] = false }), accept, CancellationToken.None);
        Assert.IsFalse(disableRes.IsError == true, disableRes.GetText());
        Assert.IsFalse(orgEnabled);
    }

    [TestMethod]
    public async Task SetTable_BlocksNonIndexable_AndUpdatesWithPublish()
    {
        var acc = TestMetadata.Entity("account", "Account");
        acc.ChangeTrackingEnabled = true;
        acc.SyncToExternalSearchIndex = false;
        acc.CanEnableSyncToExternalSearchIndex = new BooleanManagedProperty(true);

        var blocked = TestMetadata.Entity("dks_no_index", "No Index");
        blocked.SyncToExternalSearchIndex = false;
        blocked.CanEnableSyncToExternalSearchIndex = new BooleanManagedProperty(false);

        var updatedEntity = false;
        var published = false;

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q => IsRoleQuery(q)
            ? new EntityCollection(new List<Entity> { MakeSysAdminRole() })
            : new EntityCollection();
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { acc, blocked } } },
            RetrieveEntityRequest r => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = r.LogicalName == "account" ? acc : blocked } },
            UpdateEntityRequest => SetFlag(ref updatedEntity, new UpdateEntityResponse()),
            PublishXmlRequest => SetFlag(ref published, new PublishXmlResponse()),
            _ => throw new InvalidOperationException(req.RequestName)
        };

        var conn = MakeBundle(fake);

        var blockedRes = await SearchIndexOperations.RunAsync(conn, "set_table", null, "dks_no_index", McpPayload.From(new JsonObject { ["enabled"] = true, ["dry_run"] = false }), null, CancellationToken.None);
        Assert.IsTrue(blockedRes.IsError == true);

        var okRes = await SearchIndexOperations.RunAsync(conn, "set_table", null, "account", McpPayload.From(new JsonObject { ["enabled"] = true, ["dry_run"] = false }), null, CancellationToken.None);
        Assert.IsFalse(okRes.IsError == true, okRes.GetText());
        Assert.IsTrue(updatedEntity);
        Assert.IsTrue(published);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task SetTable_RequiresPublishedTrackingOnSameTable(bool draftTracking, bool wrongId)
    {
        var draft = TestMetadata.Entity("account", "Account");
        draft.ChangeTrackingEnabled = draftTracking;
        draft.IsSLAEnabled = true;
        var live = TestMetadata.Entity("account", "Account");
        if (!wrongId) live.MetadataId = draft.MetadataId;
        live.ChangeTrackingEnabled = wrongId;
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q => IsRoleQuery(q) ? new EntityCollection([MakeSysAdminRole()]) : new EntityCollection();
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { draft } } },
            RetrieveEntityRequest r => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = r.RetrieveAsIfPublished ? draft : live } },
            _ => throw new InvalidOperationException(req.RequestName)
        };
        var result = await SearchIndexOperations.RunAsync(MakeBundle(fake), "set_table", null, "account",
            McpPayload.From(new JsonObject { ["enabled"] = true }), null, CancellationToken.None);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Change Tracking");
    }

    [TestMethod]
    public async Task SetTableAndFindColumns_ReturnNoChangeAndDryRunPreviews()
    {
        var account = TestMetadata.Entity("account", "Account",
            TestMetadata.String("name", "Name"),
            TestMetadata.String("telephone1", "Phone"));
        account.SyncToExternalSearchIndex = true;
        account.CanEnableSyncToExternalSearchIndex = new BooleanManagedProperty(true);
        const string fetchXml = "<fetch><entity name='account'><filter type='or' isquickfindfields='1'><condition attribute='name' operator='like' value='{0}'/></filter></entity></fetch>";

        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { account } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = account } },
            _ => throw new InvalidOperationException(request.RequestName)
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { MakeQuickFindView(fetchXml) });

        var tableNoChange = await SearchIndexOperations.RunAsync(MakeBundle(fake), "set_table", null, "account",
            McpPayload.From(new JsonObject { ["enabled"] = true }), null, CancellationToken.None);
        Assert.IsFalse(tableNoChange.IsError == true, tableNoChange.GetText());
        Assert.AreEqual("no_changes", Structured(tableNoChange).GetProperty("status").GetString());

        var tablePreview = await SearchIndexOperations.RunAsync(MakeBundle(fake, dryRun: true), "set_table", null, "account",
            McpPayload.From(new JsonObject { ["enabled"] = false, ["publish"] = false }), null, CancellationToken.None);
        Assert.IsFalse(tablePreview.IsError == true, tablePreview.GetText());
        Assert.AreEqual("not_executed", Structured(tablePreview).GetProperty("status").GetString());

        var findNoChange = await SearchIndexOperations.RunAsync(MakeBundle(fake), "set_find_columns", null, "account",
            McpPayload.From(new JsonObject { ["columns"] = new JsonArray(" NAME ") }), null, CancellationToken.None);
        Assert.IsFalse(findNoChange.IsError == true, findNoChange.GetText());
        Assert.AreEqual("no_changes", Structured(findNoChange).GetProperty("status").GetString());

        var findPreview = await SearchIndexOperations.RunAsync(MakeBundle(fake, dryRun: true), "set_find_columns", null, "account",
            McpPayload.From(new JsonObject { ["add_columns"] = new JsonArray("telephone1"), ["publish"] = false }), null, CancellationToken.None);
        Assert.IsFalse(findPreview.IsError == true, findPreview.GetText());
        Assert.AreEqual("not_executed", Structured(findPreview).GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task SetFindColumns_AddRemoveAndGuardrails()
    {
        var acc = TestMetadata.Entity("account", "Account",
            TestMetadata.String("name", "Name"),
            TestMetadata.String("telephone1", "Phone"),
            TestMetadata.String("emailaddress1", "Email"));

        var qfFetch = "<fetch><entity name='account'><attribute name='name'/><filter type='and'><condition attribute='statecode' operator='eq' value='0'/></filter><filter type='or' isquickfindfields='1'><condition attribute='name' operator='like' value='{0}'/></filter></entity></fetch>";
        string? savedFetch = null;
        string? savedReturnedTypeCode = null;
        var published = false;

        using var fake = new FakeSdkClient { MirrorDraftReads = true };
        fake.OnRetrieveMultiple = q => IsRoleQuery(q)
            ? new EntityCollection(new List<Entity> { MakeSysAdminRole() })
            : new EntityCollection(new List<Entity> { MakeQuickFindView(qfFetch) });
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { acc } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = acc } },
            PublishXmlRequest => SetFlag(ref published, new PublishXmlResponse()),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnUpdate = e =>
        {
            savedFetch = e.GetAttributeValue<string>("fetchxml");
            savedReturnedTypeCode = e.GetAttributeValue<string>("returnedtypecode");
        };

        var conn = MakeBundle(fake);

        // Unknown column rejected
        var badCol = await SearchIndexOperations.RunAsync(conn, "set_find_columns", null, "account",
            McpPayload.From(new JsonObject { ["add_columns"] = new JsonArray("does_not_exist"), ["dry_run"] = false }), null, CancellationToken.None);
        Assert.IsTrue(badCol.IsError == true);

        // Removing all columns rejected
        var emptyCol = await SearchIndexOperations.RunAsync(conn, "set_find_columns", null, "account",
            McpPayload.From(new JsonObject { ["remove_columns"] = new JsonArray("name"), ["dry_run"] = false }), null, CancellationToken.None);
        Assert.IsTrue(emptyCol.IsError == true);

        // Add emailaddress1 + telephone1 live
        var okRes = await SearchIndexOperations.RunAsync(conn, "set_find_columns", null, "account",
            McpPayload.From(new JsonObject { ["add_columns"] = new JsonArray("emailaddress1", "telephone1"), ["dry_run"] = false }), null, CancellationToken.None);
        Assert.IsFalse(okRes.IsError == true, okRes.GetText());
        Assert.IsNotNull(savedFetch);
        Assert.AreEqual("account", savedReturnedTypeCode);
        Assert.IsTrue(savedFetch!.Contains("statecode")); // Preserved existing filter
        CollectionAssert.AreEqual(new[] { "name", "emailaddress1", "telephone1" }, SearchIndexOperations.ExtractQuickFindColumns(savedFetch));
        Assert.IsTrue(published);
    }

    [TestMethod]
    public async Task SearchIndexMutationActions_RejectMissingAndConflictingInputs()
    {
        using var fake = new FakeSdkClient();
        var conn = MakeBundle(fake);

        var invalidAction = await SearchIndexOperations.RunAsync(conn, "unsupported", null, null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(invalidAction.IsError == true);
        StringAssert.Contains(invalidAction.GetText(), "Invalid action 'unsupported'");

        var missingTable = await SearchIndexOperations.RunAsync(conn, "set_table", null, null,
            McpPayload.From(new JsonObject { ["enabled"] = true }), null, CancellationToken.None);
        Assert.IsTrue(missingTable.IsError == true);
        StringAssert.Contains(missingTable.GetText(), "entity_name (or target) is required");

        var missingEnabled = await SearchIndexOperations.RunAsync(conn, "set_table", null, "account",
            McpPayload.From(new JsonObject()), null, CancellationToken.None);
        Assert.IsTrue(missingEnabled.IsError == true);
        StringAssert.Contains(missingEnabled.GetText(), "payload.enabled (Boolean) is required");

        var missingFindTable = await SearchIndexOperations.RunAsync(conn, "set_find_columns", null, null,
            McpPayload.From(new JsonObject { ["columns"] = new JsonArray("name") }), null, CancellationToken.None);
        Assert.IsTrue(missingFindTable.IsError == true);
        StringAssert.Contains(missingFindTable.GetText(), "entity_name (or target) is required");

        var missingFindColumns = await SearchIndexOperations.RunAsync(conn, "set_find_columns", null, "account",
            McpPayload.From(new JsonObject()), null, CancellationToken.None);
        Assert.IsTrue(missingFindColumns.IsError == true);
        StringAssert.Contains(missingFindColumns.GetText(), "Provide payload.columns");

        var conflictingFindColumns = await SearchIndexOperations.RunAsync(conn, "set_find_columns", null, "account",
            McpPayload.From(new JsonObject { ["columns"] = new JsonArray("name"), ["add_columns"] = new JsonArray("telephone1") }), null, CancellationToken.None);
        Assert.IsTrue(conflictingFindColumns.IsError == true);
        StringAssert.Contains(conflictingFindColumns.GetText(), "Do not combine payload.columns");
    }

    [TestMethod]
    public void QuickFindFetchXmlHelpers_HandleEmptyMalformedAndMissingQuickFindFilters()
    {
        CollectionAssert.AreEqual(Array.Empty<string>(), SearchIndexOperations.ExtractQuickFindColumns(null));
        CollectionAssert.AreEqual(Array.Empty<string>(), SearchIndexOperations.ExtractQuickFindColumns("not xml"));
        CollectionAssert.AreEqual(Array.Empty<string>(), SearchIndexOperations.ExtractQuickFindColumns(
            "<fetch><entity name='account'><filter type='or'><condition attribute='name' /></filter></entity></fetch>"));

        var rewritten = SearchIndexOperations.RewriteQuickFindFetchXml(
            "<fetch><entity name='account'><filter type='and'><condition attribute='statecode' operator='eq' value='0' /></filter></entity></fetch>",
            new[] { "name", "telephone1" });
        CollectionAssert.AreEqual(new[] { "name", "telephone1" }, SearchIndexOperations.ExtractQuickFindColumns(rewritten));
        StringAssert.Contains(rewritten, "statecode");

        Assert.Throws<InvalidOperationException>(() => SearchIndexOperations.RewriteQuickFindFetchXml(
            "<fetch></fetch>", new[] { "name" }));
    }

    private static T SetFlag<T>(ref bool flag, T response)
    {
        flag = true;
        return response;
    }
}
