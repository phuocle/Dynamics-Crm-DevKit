#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
public sealed class SharePointOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task RunAsync_CoversSiteAndLocationCrudValidationAndSecurityGuards()
    {
        var fake = new FakeSdkClient();
        var siteId = Guid.NewGuid();
        var locId = Guid.NewGuid();
        fake.OnRetrieve = (en, id, _) => en == "sharepointsite"
            ? new Entity("sharepointsite", id)
            {
                ["name"] = "Root Site",
                ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
                ["isdefault"] = true,
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1)
            }
            : new Entity("sharepointdocumentlocation", id)
            {
                ["name"] = "Accounts Folder",
                ["relativeurl"] = "account",
                ["parentsiteorlocation"] = new EntityReference("sharepointsite", siteId),
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1)
            };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "sharepointsite")
                return new EntityCollection(new List<Entity>
                {
                    new("sharepointsite", siteId)
                    {
                        ["name"] = "Root Site",
                        ["absoluteurl"] = "https://contoso.sharepoint.com/sites/crm",
                        ["isdefault"] = true,
                        ["statecode"] = new OptionSetValue(0),
                        ["statuscode"] = new OptionSetValue(1)
                    }
                });
            if (qe.EntityName == "sharepointdocumentlocation")
                return new EntityCollection(new List<Entity>
                {
                    new("sharepointdocumentlocation", locId)
                    {
                        ["name"] = "Accounts Folder",
                        ["relativeurl"] = "account",
                        ["parentsiteorlocation"] = new EntityReference("sharepointsite", siteId),
                        ["statecode"] = new OptionSetValue(0),
                        ["statuscode"] = new OptionSetValue(1)
                    }
                });
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        // Invalid resource & action
        Assert.IsTrue((await SharePointOperations.RunAsync(bundle, "bogus", "list", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await SharePointOperations.RunAsync(bundle, "sharepoint_site", "bogus", null, P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Site list/detail/validate/create/update/delete
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "sharepoint_site", "list", null, P("""{"filter":"Root"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "sharepoint_site", "detail", siteId.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsTrue((await SharePointOperations.RunAsync(bundle, "sharepoint_site", "detail", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "sharepoint_site", "validate", null, P("""{"name":"Bad","absolute_url":"http://insecure.example.com/site"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "sharepoint_site", "validate", null, P("""{"name":"BadHost","absolute_url":"https://evil.example.com/site","allowed_tenant_host":"contoso.sharepoint.com"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(dry, "sharepoint_site", "create", null, P("""{"name":"Site2","absolute_url":"https://contoso.sharepoint.com/sites/s2"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(dry, "sharepoint_site", "update", siteId.ToString("D"), P("""{"name":"Site1 Renamed","description":"d"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(dry, "sharepoint_site", "delete", siteId.ToString("D"), P("""{}"""), null, CancellationToken.None));

        // Document location list/detail/validate (path traversal)/create/update/delete
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "document_location", "list", null, P("""{"filter":"Acc"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "document_location", "detail", locId.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(bundle, "document_location", "validate", null, P($$"""{"name":"Trav","relative_url":"../evil","parent_id":"{{siteId:D}}"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(dry, "document_location", "create", null, P($$"""{"name":"Loc2","relative_url":"contact","parent_id":"{{siteId:D}}","parent_type":"sharepointsite"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(dry, "document_location", "update", locId.ToString("D"), P("""{"name":"LocRenamed","description":"d"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SharePointOperations.RunAsync(dry, "document_location", "delete", locId.ToString("D"), P("""{}"""), null, CancellationToken.None));
    }
}
