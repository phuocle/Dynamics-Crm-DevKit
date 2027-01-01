#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

/// <summary>
/// DEVKIT-SHAREPOINT-001 (L578.1) unit tests for <see cref="SharePointOperations"/>:
/// root site CRUD/validate, nested document_location hierarchy &amp; regardingobjectid readback,
/// path traversal &amp; encoded traversal rejection, cross-tenant URL blocking,
/// parent cycle detection, guarded delete with children check (metadata-only, never deleting SharePoint files),
/// dry-run, interactive confirmation cancellation, and missing System Administrator permission.
/// </summary>
[TestClass]
public sealed class SharePointOperationsTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = true)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    private static JsonElement Struct(CallToolResult r) =>
        JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> DeclineHandler() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static void SetupSysAdmin(FakeSdkClient fake, Func<OrganizationRequest, OrganizationResponse>? extraExecute = null, Func<QueryBase, EntityCollection>? extraQuery = null)
    {
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (extraExecute != null)
                return extraExecute(req);
            return new OrganizationResponse();
        };

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (extraQuery != null)
                return extraQuery(q);
            return new EntityCollection();
        };
    }

    [TestMethod]
    public async Task RootSharePointSite_Validate_Create_Detail_List_Update_ResolvesUrl()
    {
        using var fake = new FakeSdkClient();
        var siteId = Guid.NewGuid();
        var store = new Dictionary<Guid, Entity>();

        SetupSysAdmin(fake, extraQuery: q =>
        {
            if (q is QueryExpression { EntityName: "sharepointsite" })
                return new EntityCollection(store.Values.ToList());
            return new EntityCollection();
        });
        fake.OnCreate = e =>
        {
            var copy = new Entity(e.LogicalName, siteId);
            foreach (var kv in e.Attributes) copy[kv.Key] = kv.Value;
            store[siteId] = copy;
            return siteId;
        };
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "sharepointsite" && store.TryGetValue(id, out var found))
                return found;
            throw new InvalidOperationException($"Not found: {entityName} {id}");
        };
        fake.OnUpdate = e =>
        {
            if (store.TryGetValue(e.Id, out var existing))
            {
                foreach (var kv in e.Attributes) existing[kv.Key] = kv.Value;
            }
        };

        var bundle = MakeBundle(fake);

        // 1. Validate proposed root site (0 writes)
        var validateRes = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "validate", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Contoso Default Site",
                ["absolute_url"] = "https://contoso.sharepoint.com/sites/crm/",
                ["is_default"] = true,
                ["service_type"] = "sharepoint"
            }), null, CancellationToken.None);
        Assert.IsFalse(validateRes.IsError == true, Text(validateRes));
        Assert.IsTrue(Struct(validateRes).GetProperty("isValid").GetBoolean());
        Assert.AreEqual("https://contoso.sharepoint.com/sites/crm", Struct(validateRes).GetProperty("resolvedUrl").GetString());
        Assert.AreEqual(0, store.Count);

        // 2. Create root site
        var createRes = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "create", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Contoso Default Site",
                ["description"] = "Primary CRM SharePoint site",
                ["absolute_url"] = "https://contoso.sharepoint.com/sites/crm",
                ["is_default"] = true,
                ["service_type"] = "sharepoint"
            }), null, CancellationToken.None);
        Assert.IsFalse(createRes.IsError == true, Text(createRes));
        Assert.AreEqual("created", Struct(createRes).GetProperty("status").GetString());
        Assert.AreEqual("https://contoso.sharepoint.com/sites/crm", Struct(createRes).GetProperty("resolvedUrl").GetString());
        Assert.AreEqual(1, store.Count);

        // 3. Detail
        var detailRes = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "detail", siteId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detailRes.IsError == true, Text(detailRes));
        Assert.AreEqual("https://contoso.sharepoint.com/sites/crm", Struct(detailRes).GetProperty("resolvedUrl").GetString());

        // 4. List
        var listRes = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "list", null,
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(listRes.IsError == true, Text(listRes));
        Assert.AreEqual(1, Struct(listRes).GetProperty("totalCount").GetInt32());

        // 5. Update description
        var updateRes = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "update", siteId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "Updated CRM site" }), null, CancellationToken.None);
        Assert.IsFalse(updateRes.IsError == true, Text(updateRes));
        Assert.AreEqual("updated", Struct(updateRes).GetProperty("status").GetString());
        Assert.AreEqual("Updated CRM site", store[siteId]["description"]);
    }

    [TestMethod]
    public async Task NestedDocumentLocation_ResolvesParentChain_AndReadsBackRegardingLink()
    {
        using var fake = new FakeSdkClient();
        var rootSiteId = Guid.NewGuid();
        var entityFolderId = Guid.NewGuid();
        var recordFolderId = Guid.NewGuid();
        var accountId = Guid.NewGuid();

        var rootSite = new Entity("sharepointsite", rootSiteId)
        {
            ["name"] = "Default Site",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
            ["isdefault"] = true
        };
        var entityFolder = new Entity("sharepointdocumentlocation", entityFolderId)
        {
            ["name"] = "account",
            ["relativeurl"] = "account",
            ["parentsiteorlocation"] = new EntityReference("sharepointsite", rootSiteId) { Name = "Default Site" }
        };

        Entity? createdLocation = null;

        SetupSysAdmin(
            fake,
            extraExecute: req =>
            {
                if (req is RetrieveEntityRequest re && re.LogicalName == "account")
                {
                    return new RetrieveEntityResponse
                    {
                        Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = "account", IsDocumentManagementEnabled = true } }
                    };
                }
                return new OrganizationResponse();
            },
            extraQuery: q =>
            {
                if (q is QueryExpression { EntityName: "sharepointsite" })
                    return new EntityCollection([rootSite]);
                return new EntityCollection();
            });

        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "sharepointsite" && id == rootSiteId) return rootSite;
            if (entityName == "sharepointdocumentlocation" && id == entityFolderId) return entityFolder;
            if (entityName == "sharepointdocumentlocation" && id == recordFolderId && createdLocation != null) return createdLocation;
            if (entityName == "account" && id == accountId) return new Entity("account", accountId);
            throw new InvalidOperationException($"Not found: {entityName} {id}");
        };
        fake.OnCreate = e =>
        {
            createdLocation = new Entity(e.LogicalName, recordFolderId);
            foreach (var kv in e.Attributes) createdLocation[kv.Key] = kv.Value;
            return recordFolderId;
        };

        var bundle = MakeBundle(fake);
        var createRes = await SharePointOperations.RunAsync(bundle, "document_location", "create", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Contoso Ltd Documents",
                ["parent_id"] = entityFolderId.ToString("D"),
                ["parent_type"] = "sharepointdocumentlocation",
                ["relative_url"] = "Contoso_Ltd_001",
                ["regarding_entity"] = "account",
                ["regarding_id"] = accountId.ToString("D"),
                ["location_type"] = "general"
            }), null, CancellationToken.None);

        Assert.IsFalse(createRes.IsError == true, Text(createRes));
        var json = Struct(createRes);
        Assert.AreEqual("created", json.GetProperty("status").GetString());
        Assert.AreEqual(
            "https://contoso.sharepoint.com/sites/crm/account/Contoso_Ltd_001",
            json.GetProperty("resolvedUrl").GetString());

        var chain = json.GetProperty("parentChain");
        Assert.AreEqual(2, chain.GetArrayLength());
        Assert.AreEqual("sharepointsite", chain[0].GetProperty("entity").GetString());
        Assert.AreEqual("sharepointdocumentlocation", chain[1].GetProperty("entity").GetString());

        // Verify readback of regardingobjectid link
        var regarding = json.GetProperty("regarding");
        Assert.AreEqual("account", regarding.GetProperty("entity").GetString());
        Assert.AreEqual(accountId.ToString("D"), regarding.GetProperty("id").GetString());
    }

    [TestMethod]
    public async Task DocumentLocation_RegardingTableWithDocumentManagementDisabled_BlockedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var rootSiteId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var writes = 0;

        var rootSite = new Entity("sharepointsite", rootSiteId)
        {
            ["name"] = "Default Site",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
            ["isdefault"] = true
        };

        SetupSysAdmin(
            fake,
            extraExecute: req =>
            {
                if (req is RetrieveEntityRequest)
                {
                    return new RetrieveEntityResponse
                    {
                        Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = "contact", IsDocumentManagementEnabled = false } }
                    };
                }
                return new OrganizationResponse();
            },
            extraQuery: q => q is QueryExpression { EntityName: "sharepointsite" }
                ? new EntityCollection([rootSite])
                : new EntityCollection());

        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "sharepointsite" && id == rootSiteId) return rootSite;
            if (entityName == "contact" && id == contactId) return new Entity("contact", contactId);
            throw new InvalidOperationException($"Not found: {entityName} {id}");
        };
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        var res = await SharePointOperations.RunAsync(MakeBundle(fake), "document_location", "create", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Contact Docs",
                ["parent_id"] = rootSiteId.ToString("D"),
                ["parent_type"] = "sharepointsite",
                ["relative_url"] = "contact",
                ["regarding_entity"] = "contact",
                ["regarding_id"] = contactId.ToString("D")
            }), null, CancellationToken.None);

        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(Text(res), "IsDocumentManagementEnabled=false");
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task MockExample_LocationL1_RelativeUrlDotDotOtherSite_RejectedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var siteId = Guid.NewGuid();
        var l1Id = Guid.NewGuid();
        var writes = 0;

        var site = new Entity("sharepointsite", siteId)
        {
            ["name"] = "Root Site",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
            ["isdefault"] = true
        };
        var l1 = new Entity("sharepointdocumentlocation", l1Id)
        {
            ["name"] = "L1",
            ["relativeurl"] = "account",
            ["parentsiteorlocation"] = new EntityReference("sharepointsite", siteId) { Name = "Root Site" }
        };

        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "sharepointsite" && id == siteId) return site;
            if (entityName == "sharepointdocumentlocation" && id == l1Id) return l1;
            throw new InvalidOperationException($"Not found: {entityName} {id}");
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression { EntityName: "sharepointdocumentlocation" })
                return new EntityCollection([l1]);
            if (q is QueryExpression { EntityName: "sharepointsite" } qe &&
                !qe.Criteria.Conditions.Any(c => c.AttributeName == "parentsite"))
                return new EntityCollection([site]);
            return new EntityCollection();
        };
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };

        var bundle = MakeBundle(fake);
        var badPayload = McpPayload.From(new JsonObject { ["relative_url"] = "../OtherSite" });

        // Reject on validate
        var valRes = await SharePointOperations.RunAsync(bundle, "document_location", "validate", "L1", badPayload, null, CancellationToken.None);
        Assert.IsTrue(valRes.IsError == true);
        Assert.AreEqual("blocked_path_traversal", Struct(valRes).GetProperty("details").GetProperty("status").GetString());

        // Reject on update
        var updRes = await SharePointOperations.RunAsync(bundle, "document_location", "update", "L1", badPayload, null, CancellationToken.None);
        Assert.IsTrue(updRes.IsError == true);
        Assert.AreEqual("blocked_path_traversal", Struct(updRes).GetProperty("details").GetProperty("status").GetString());

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    [DataRow("%2e%2e/OtherSite")]
    [DataRow("%2E%2E/OtherSite")]
    [DataRow("%252e%252e/OtherSite")]
    [DataRow(@"a\..\b")]
    [DataRow(@"folder\sub")]
    [DataRow("https://evil.sharepoint.com/sites/other")]
    [DataRow("/OtherSite")]
    public async Task EncodedAndUnsafeRelativeUrlTraversal_RejectedWithZeroWrites(string badRelativeUrl)
    {
        using var fake = new FakeSdkClient();
        var siteId = Guid.NewGuid();
        var writes = 0;

        var site = new Entity("sharepointsite", siteId)
        {
            ["name"] = "Root Site",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
            ["isdefault"] = true
        };

        fake.OnRetrieve = (entityName, id, _) =>
            entityName == "sharepointsite" && id == siteId
                ? site
                : throw new InvalidOperationException("Not found");
        fake.OnRetrieveMultiple = q => q is QueryExpression { EntityName: "sharepointsite" } qe &&
            !qe.Criteria.Conditions.Any(c => c.AttributeName == "parentsite")
            ? new EntityCollection([site])
            : new EntityCollection();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        var res = await SharePointOperations.RunAsync(MakeBundle(fake), "document_location", "create", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Malicious Location",
                ["parent_id"] = siteId.ToString("D"),
                ["parent_type"] = "sharepointsite",
                ["relative_url"] = badRelativeUrl
            }), null, CancellationToken.None);

        Assert.IsTrue(res.IsError == true, $"Expected rejection for relative_url='{badRelativeUrl}'");
        Assert.AreEqual("blocked_path_traversal", Struct(res).GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task CrossTenantSiteUrl_BlockedAgainstExistingDefaultSiteAndExplicitTenantHost_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        var existingSite = new Entity("sharepointsite", Guid.NewGuid())
        {
            ["name"] = "Contoso Default",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
            ["isdefault"] = true
        };

        fake.OnRetrieveMultiple = q => q is QueryExpression { EntityName: "sharepointsite" }
            ? new EntityCollection([existingSite])
            : new EntityCollection();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        var bundle = MakeBundle(fake);

        // 1. Blocked against discovered default tenant host (contoso.sharepoint.com)
        var crossTenantRes = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "create", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "External Tenant Site",
                ["absolute_url"] = "https://fabrikam.sharepoint.com/sites/crm"
            }), null, CancellationToken.None);

        Assert.IsTrue(crossTenantRes.IsError == true);
        StringAssert.Contains(Text(crossTenantRes), "Cross-tenant");
        Assert.AreEqual("blocked_cross_tenant", Struct(crossTenantRes).GetProperty("details").GetProperty("status").GetString());

        // 2. Blocked against explicit allowed_tenant_host
        var explicitMismatch = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "validate", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Other Tenant Site",
                ["absolute_url"] = "https://evil.sharepoint.com/sites/steal",
                ["allowed_tenant_host"] = "contoso.sharepoint.com"
            }), null, CancellationToken.None);

        Assert.IsTrue(explicitMismatch.IsError == true);
        Assert.AreEqual("blocked_cross_tenant", Struct(explicitMismatch).GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task ParentCycleDetection_BlocksSelfParentAndIndirectCycle_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var siteId = Guid.NewGuid();
        var locAId = Guid.NewGuid();
        var locBId = Guid.NewGuid();
        var writes = 0;

        var site = new Entity("sharepointsite", siteId)
        {
            ["name"] = "Root Site",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
            ["isdefault"] = true
        };
        var locA = new Entity("sharepointdocumentlocation", locAId)
        {
            ["name"] = "Folder A",
            ["relativeurl"] = "FolderA",
            ["parentsiteorlocation"] = new EntityReference("sharepointsite", siteId)
        };
        var locB = new Entity("sharepointdocumentlocation", locBId)
        {
            ["name"] = "Folder B",
            ["relativeurl"] = "FolderB",
            ["parentsiteorlocation"] = new EntityReference("sharepointdocumentlocation", locAId)
        };

        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "sharepointsite" && id == siteId) return site;
            if (entityName == "sharepointdocumentlocation" && id == locAId) return locA;
            if (entityName == "sharepointdocumentlocation" && id == locBId) return locB;
            throw new InvalidOperationException($"Not found: {entityName} {id}");
        };
        fake.OnRetrieveMultiple = q => q is QueryExpression { EntityName: "sharepointsite" } qe &&
            !qe.Criteria.Conditions.Any(c => c.AttributeName == "parentsite")
            ? new EntityCollection([site])
            : new EntityCollection();
        fake.OnUpdate = _ => { writes++; };

        var bundle = MakeBundle(fake);

        // 1. Self-parent: A -> A
        var selfCycle = await SharePointOperations.RunAsync(bundle, "document_location", "update", locAId.ToString("D"),
            McpPayload.From(new JsonObject
            {
                ["parent_id"] = locAId.ToString("D"),
                ["parent_type"] = "sharepointdocumentlocation"
            }), null, CancellationToken.None);

        Assert.IsTrue(selfCycle.IsError == true);
        StringAssert.Contains(Text(selfCycle), "cycle");
        Assert.AreEqual("blocked_cycle", Struct(selfCycle).GetProperty("details").GetProperty("status").GetString());

        // 2. Indirect cycle: A -> B where B already has parent A
        var indirectCycle = await SharePointOperations.RunAsync(bundle, "document_location", "update", locAId.ToString("D"),
            McpPayload.From(new JsonObject
            {
                ["parent_id"] = locBId.ToString("D"),
                ["parent_type"] = "sharepointdocumentlocation"
            }), null, CancellationToken.None);

        Assert.IsTrue(indirectCycle.IsError == true);
        StringAssert.Contains(Text(indirectCycle), "cycle");
        Assert.AreEqual("blocked_cycle", Struct(indirectCycle).GetProperty("details").GetProperty("status").GetString());

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Delete_LocationOrSiteWithChildren_BlockedAndReportsChildIds_WithZeroDeletes()
    {
        using var fake = new FakeSdkClient();
        var siteId = Guid.NewGuid();
        var parentLocId = Guid.NewGuid();
        var childLocId = Guid.NewGuid();
        var deletes = 0;

        var site = new Entity("sharepointsite", siteId)
        {
            ["name"] = "Root Site",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm"
        };
        var parentLoc = new Entity("sharepointdocumentlocation", parentLocId)
        {
            ["name"] = "Parent Folder",
            ["relativeurl"] = "account",
            ["parentsiteorlocation"] = new EntityReference("sharepointsite", siteId)
        };
        var childLoc = new Entity("sharepointdocumentlocation", childLocId)
        {
            ["name"] = "Child Folder",
            ["relativeurl"] = "Contoso",
            ["parentsiteorlocation"] = new EntityReference("sharepointdocumentlocation", parentLocId)
        };

        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "sharepointsite" && id == siteId) return site;
            if (entityName == "sharepointdocumentlocation" && id == parentLocId) return parentLoc;
            throw new InvalidOperationException("Not found");
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe && qe.EntityName == "sharepointdocumentlocation")
            {
                var parentCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "parentsiteorlocation");
                if (parentCond?.Values?.FirstOrDefault() is Guid pid)
                {
                    if (pid == siteId) return new EntityCollection([parentLoc]);
                    if (pid == parentLocId) return new EntityCollection([childLoc]);
                }
            }
            return new EntityCollection();
        };
        fake.OnDelete = (_, _) => { deletes++; };

        var bundle = MakeBundle(fake);

        // 1. Delete site with child location -> blocked
        var siteDel = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "delete", siteId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(siteDel.IsError == true);
        var siteDetails = Struct(siteDel).GetProperty("details");
        Assert.AreEqual("blocked_has_children", siteDetails.GetProperty("status").GetString());
        Assert.AreEqual(parentLocId.ToString("D"), siteDetails.GetProperty("childLocationIds")[0].GetString());

        // 2. Delete location with child location -> blocked
        var locDel = await SharePointOperations.RunAsync(bundle, "document_location", "delete", parentLocId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(locDel.IsError == true);
        var locDetails = Struct(locDel).GetProperty("details");
        Assert.AreEqual("blocked_has_children", locDetails.GetProperty("status").GetString());
        Assert.AreEqual(childLocId.ToString("D"), locDetails.GetProperty("childLocationIds")[0].GetString());
        Assert.IsFalse(locDetails.GetProperty("sharepointContentDeleted").GetBoolean());

        Assert.AreEqual(0, deletes);
    }

    [TestMethod]
    public async Task Delete_LeafDocumentLocation_DeletesOnlyDataverseMetadata_NeverSharePointFiles()
    {
        using var fake = new FakeSdkClient();
        var leafId = Guid.NewGuid();
        var deletedRecords = new List<(string Entity, Guid Id)>();

        var leaf = new Entity("sharepointdocumentlocation", leafId)
        {
            ["name"] = "Leaf Folder",
            ["relativeurl"] = "Leaf_001"
        };

        SetupSysAdmin(fake);
        fake.OnRetrieve = (entityName, id, _) =>
            entityName == "sharepointdocumentlocation" && id == leafId
                ? leaf
                : throw new InvalidOperationException("Not found");
        fake.OnDelete = (entityName, id) => deletedRecords.Add((entityName, id));

        var res = await SharePointOperations.RunAsync(MakeBundle(fake), "document_location", "delete", leafId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);

        Assert.IsFalse(res.IsError == true, Text(res));
        Assert.AreEqual(1, deletedRecords.Count);
        Assert.AreEqual(("sharepointdocumentlocation", leafId), deletedRecords[0]);

        var json = Struct(res);
        Assert.AreEqual("deleted", json.GetProperty("status").GetString());
        Assert.IsFalse(json.GetProperty("sharepointContentDeleted").GetBoolean());
        StringAssert.Contains(Text(res), "NEVER deletes files or folders in SharePoint");
    }

    [TestMethod]
    public async Task DryRun_CreateUpdateDelete_ReturnsPreviewWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var siteId = Guid.NewGuid();
        var writes = 0;

        var site = new Entity("sharepointsite", siteId)
        {
            ["name"] = "Contoso Site",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
            ["isdefault"] = true
        };

        fake.OnRetrieve = (entityName, id, _) =>
            entityName == "sharepointsite" && id == siteId
                ? site
                : throw new InvalidOperationException("Not found");
        fake.OnRetrieveMultiple = q => q is QueryExpression { EntityName: "sharepointsite" } qe &&
            !qe.Criteria.Conditions.Any(c => c.AttributeName == "parentsite")
            ? new EntityCollection([site])
            : new EntityCollection();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };

        var dryBundle = MakeBundle(fake, dryRun: true);

        var dryCreate = await SharePointOperations.RunAsync(dryBundle, "sharepoint_site", "create", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Sales Subsite",
                ["parent_id"] = siteId.ToString("D"),
                ["relative_url"] = "sales"
            }), null, CancellationToken.None);
        Assert.IsFalse(dryCreate.IsError == true, Text(dryCreate));
        Assert.AreEqual("not_executed", Struct(dryCreate).GetProperty("status").GetString());

        var dryUpdate = await SharePointOperations.RunAsync(dryBundle, "sharepoint_site", "update", siteId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "Dry-run desc" }), null, CancellationToken.None);
        Assert.IsFalse(dryUpdate.IsError == true, Text(dryUpdate));
        Assert.AreEqual("not_executed", Struct(dryUpdate).GetProperty("status").GetString());

        var dryDelete = await SharePointOperations.RunAsync(dryBundle, "sharepoint_site", "delete", siteId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(dryDelete.IsError == true, Text(dryDelete));
        Assert.AreEqual("not_executed", Struct(dryDelete).GetProperty("status").GetString());

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task ConfirmationCancelled_CreateUpdateDelete_AbortsWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var siteId = Guid.NewGuid();
        var writes = 0;

        var site = new Entity("sharepointsite", siteId)
        {
            ["name"] = "Contoso Site",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
            ["isdefault"] = true
        };

        SetupSysAdmin(fake, extraQuery: q => q is QueryExpression { EntityName: "sharepointsite" } qe &&
            !qe.Criteria.Conditions.Any(c => c.AttributeName == "parentsite")
            ? new EntityCollection([site])
            : new EntityCollection());
        fake.OnRetrieve = (entityName, id, _) =>
            entityName == "sharepointsite" && id == siteId
                ? site
                : throw new InvalidOperationException("Not found");
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };

        var bundle = MakeBundle(fake, dryRun: false, bypass: false);
        var decline = DeclineHandler();

        var cancelCreate = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "create", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Subsite",
                ["parent_id"] = siteId.ToString("D"),
                ["relative_url"] = "sub"
            }), decline, CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(cancelCreate).GetProperty("status").GetString());

        var cancelUpdate = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "update", siteId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "New desc" }), decline, CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(cancelUpdate).GetProperty("status").GetString());

        var cancelDelete = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "delete", siteId.ToString("D"),
            McpPayload.From(null), decline, CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(cancelDelete).GetProperty("status").GetString());

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task MissingSystemAdministratorPermission_BlocksCreateUpdateDelete_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var siteId = Guid.NewGuid();
        var writes = 0;

        var site = new Entity("sharepointsite", siteId)
        {
            ["name"] = "Contoso Site",
            ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
            ["isdefault"] = true
        };

        // User only has Basic User role (not System Administrator)
        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "Basic User" }]);
            if (q is QueryExpression { EntityName: "sharepointsite" } qe &&
                !qe.Criteria.Conditions.Any(c => c.AttributeName == "parentsite"))
                return new EntityCollection([site]);
            return new EntityCollection();
        };
        fake.OnRetrieve = (entityName, id, _) =>
            entityName == "sharepointsite" && id == siteId
                ? site
                : throw new InvalidOperationException("Not found");
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };

        var bundle = MakeBundle(fake);

        var createRes = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "create", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Subsite",
                ["parent_id"] = siteId.ToString("D"),
                ["relative_url"] = "sub"
            }), null, CancellationToken.None);
        Assert.IsTrue(createRes.IsError == true);
        StringAssert.Contains(Text(createRes), "System Administrator");

        var updateRes = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "update", siteId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "Attempt" }), null, CancellationToken.None);
        Assert.IsTrue(updateRes.IsError == true);
        StringAssert.Contains(Text(updateRes), "System Administrator");

        var deleteRes = await SharePointOperations.RunAsync(bundle, "sharepoint_site", "delete", siteId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(deleteRes.IsError == true);
        StringAssert.Contains(Text(deleteRes), "System Administrator");

        Assert.AreEqual(0, writes);
    }
}
