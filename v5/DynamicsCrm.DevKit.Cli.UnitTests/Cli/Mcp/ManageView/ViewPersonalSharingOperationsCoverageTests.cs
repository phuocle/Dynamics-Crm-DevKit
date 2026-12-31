#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.View;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageView;

[TestClass]
public sealed class ViewPersonalSharingOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void ListShares_CoversValidationAndPagination()
    {
        var fake = new FakeSdkClient();
        var vid = Guid.NewGuid();
        var uid = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => new Entity("userquery", id)
        {
            ["name"] = "My View",
            ["returnedtypecode"] = "account",
            ["ownerid"] = new EntityReference("systemuser", uid)
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>());
        fake.OnExecute = req => req is RetrieveSharedPrincipalsAndAccessRequest
            ? new RetrieveSharedPrincipalsAndAccessResponse
            {
                Results = { ["PrincipalAccesses"] = new[] { new PrincipalAccess { Principal = new EntityReference("systemuser", uid), AccessMask = AccessRights.ReadAccess } } }
            }
            : new OrganizationResponse();

        var bundle = MakeBundle(fake);

        Assert.IsTrue(ViewPersonalSharingOperations.ListShares(bundle, vid, "account", P("""{"max_records":999}"""), CancellationToken.None).IsError == true);
        Assert.IsTrue(ViewPersonalSharingOperations.ListShares(bundle, vid, "account", P("""{"max_records":0}"""), CancellationToken.None).IsError == true);
        Assert.IsTrue(ViewPersonalSharingOperations.ListShares(bundle, vid, "account", P("""{"page":0}"""), CancellationToken.None).IsError == true);
        Assert.IsTrue(ViewPersonalSharingOperations.ListShares(bundle, vid, "contact", P("""{}"""), CancellationToken.None).IsError == true);
        Assert.IsNotNull(ViewPersonalSharingOperations.ListShares(bundle, vid, "account", P("""{"max_records":10,"page":1}"""), CancellationToken.None));
    }
}
