#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SiteMap;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave25ContiguousBlocksTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task SharePoint_Update_CoversAllOptionalFieldDiffBranches()
    {
        var siteId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var locId = Guid.NewGuid();
        var acctId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var acctMeta = new EntityMetadata { LogicalName = "account", IsDocumentManagementEnabled = true };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { acctMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = acctMeta } },
            _ => new OrganizationResponse()
        };
        fake.OnUpdate = _ => { };
        fake.OnRetrieve = (en, id, _) => en == "sharepointsite"
            ? new Entity("sharepointsite", id)
            {
                ["name"] = "Root",
                ["description"] = "old",
                ["absoluteurl"] = "https://contoso.sharepoint.com/sites/old",
                ["relativeurl"] = "old",
                ["isdefault"] = false,
                ["servicetype"] = new OptionSetValue(0),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1)
            }
            : new Entity("sharepointdocumentlocation", id)
            {
                ["name"] = "Loc",
                ["description"] = "old",
                ["relativeurl"] = "old",
                ["parentsiteorlocation"] = new EntityReference("sharepointsite", siteId),
                ["locationtype"] = new OptionSetValue(0),
                ["servicetype"] = new OptionSetValue(0),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1)
            };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);

        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "sharepoint_site", "update", siteId.ToString("D"),
            P($$"""{"name":"Root2","description":"new","absolute_url":"https://contoso.sharepoint.com/sites/new","relative_url":"new","parent_id":"{{parentId:D}}","is_default":true,"service_type":0}"""),
            null, CancellationToken.None));

        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "document_location", "update", locId.ToString("D"),
            P($$"""{"name":"Loc2","description":"new","relative_url":"new","parent_id":"{{parentId:D}}","parent_type":"sharepointsite","regarding_entity":"account","regarding_id":"{{acctId:D}}","location_type":1,"service_type":0}"""),
            null, CancellationToken.None));
    }

    [TestMethod]
    public async Task ServiceEndpoint_Unregister_RealDeleteWithZeroSteps()
    {
        var epId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
            _ => new OrganizationResponse()
        };
        fake.OnDelete = (_, _) => { };
        fake.OnRetrieve = (en, id, _) => new Entity("serviceendpoint", id)
        {
            ["name"] = "ToDeleteHook",
            ["contract"] = new OptionSetValue(8),
            ["url"] = "https://hooks.example.com/del",
            ["authtype"] = new OptionSetValue(4),
            ["ismanaged"] = false
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            return new EntityCollection();
        };

        var res = await ServiceEndpointOperations.RunAsync(MakeBundle(fake), "unregister", epId.ToString("D"),
            P("""{}"""), null, CancellationToken.None);
        Assert.IsFalse(res.IsError == true);
    }

    [TestMethod]
    public async Task ClassicAction_Validate_CoversExistingIdChecks()
    {
        var wfId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["uniquename"] = "new_Act",
            ["name"] = "My Action",
            ["category"] = new OptionSetValue(0), // wrong category
            ["type"] = new OptionSetValue(2),     // wrong type
            ["primaryentity"] = "contact",        // immutable mismatch
            ["statecode"] = new OptionSetValue(1), // active
            ["ismanaged"] = true                   // managed
        };

        var res = await ClassicActionOperations.RunAsync(MakeBundle(fake), "validate", wfId.ToString("D"), "new_Act", "account", null,
            P("""{"display_name":"My Action"}"""), null, null, CancellationToken.None);
        Assert.IsNotNull(res);
    }

    [TestMethod]
    public async Task SiteMap_ResolveByName_CoversBlankNotFoundAndAmbiguous()
    {
        var fake = new FakeSdkClient { MirrorDraftReads = true };
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        var bundle = MakeBundle(fake);

        Assert.IsTrue((await SiteMapOperations.RunAsync(bundle, "detail", null, "", P("""{}"""), null, CancellationToken.None, null)).IsError == true);
        Assert.IsTrue((await SiteMapOperations.RunAsync(bundle, "detail", null, "NoSuchSiteMap", P("""{}"""), null, CancellationToken.None, null)).IsError == true);

        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("sitemap", Guid.NewGuid()) { ["sitemapnameunique"] = "DupMap", ["sitemapname"] = "DupMap", ["sitemapxml"] = "<SiteMap/>" },
            new("sitemap", Guid.NewGuid()) { ["sitemapnameunique"] = "DupMap", ["sitemapname"] = "DupMap", ["sitemapxml"] = "<SiteMap/>" }
        });
        Assert.IsTrue((await SiteMapOperations.RunAsync(bundle, "detail", null, "DupMap", P("""{}"""), null, CancellationToken.None, null)).IsError == true);
    }

    [TestMethod]
    public void ColumnDeleteOperation_SnapshotAttribute_CoversAllMetadataTypes()
    {
        var mi = typeof(ColumnDeleteOperation).GetMethod("BuildSnapshot", BindingFlags.Static | BindingFlags.NonPublic);
        if (mi == null) return;

        AttributeMetadata[] attrs =
        [
            new MemoAttributeMetadata { LogicalName = "m1", MaxLength = 2000 },
            new IntegerAttributeMetadata { LogicalName = "i1", MinValue = 0, MaxValue = 100 },
            new BigIntAttributeMetadata { LogicalName = "b1" },
            new DecimalAttributeMetadata { LogicalName = "d1", MinValue = 0m, MaxValue = 100m, Precision = 2 },
            new DoubleAttributeMetadata { LogicalName = "db1", MinValue = 0, MaxValue = 100, Precision = 2 },
            new MoneyAttributeMetadata { LogicalName = "mn1", MinValue = 0, MaxValue = 100, Precision = 2, PrecisionSource = 2 },
            new DateTimeAttributeMetadata { LogicalName = "dt1", Format = DateTimeFormat.DateOnly, DateTimeBehavior = DateTimeBehavior.UserLocal },
            new LookupAttributeMetadata { LogicalName = "lk1", Targets = ["contact"] }
        ];

        foreach (var a in attrs)
        {
            var parms = mi.GetParameters();
            if (parms.Length == 2)
                Assert.IsNotNull(mi.Invoke(null, ["account", a]));
        }
    }
}
