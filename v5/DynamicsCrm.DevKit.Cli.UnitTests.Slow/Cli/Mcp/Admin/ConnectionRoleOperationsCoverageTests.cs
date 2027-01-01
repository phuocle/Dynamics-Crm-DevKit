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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class ConnectionRoleOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static Entity MakeRole(Guid id, string name = "Decision Maker") => new("connectionrole", id)
    {
        ["name"] = name,
        ["category"] = new OptionSetValue(1),
        ["statecode"] = new OptionSetValue(0),
        ["statuscode"] = new OptionSetValue(1),
        ["ismanaged"] = false
    };

    [TestMethod]
    public async Task RunAsync_CoversListDetailCreateUpdateDeleteAndAssociations()
    {
        var fake = new FakeSdkClient();
        var r1 = Guid.NewGuid();
        var r2 = Guid.NewGuid();
        fake.OnRetrieve = (en, id, _) => MakeRole(id);
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName switch
            {
                "connectionrole" => new EntityCollection(new List<Entity> { MakeRole(r1), MakeRole(r2, "Influencer") }),
                _ => new EntityCollection()
            };
        };
        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await ConnectionRoleOperations.RunAsync(bundle, "bogus", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(bundle, "list", null, P("""{"filter":"Dec","category":"business","include_inactive":true}"""), null, CancellationToken.None));
        Assert.IsTrue((await ConnectionRoleOperations.RunAsync(bundle, "detail", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(bundle, "detail", r1.ToString("D"), P("""{}"""), null, CancellationToken.None));

        Assert.IsTrue((await ConnectionRoleOperations.RunAsync(bundle, "create", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await ConnectionRoleOperations.RunAsync(bundle, "create", null, P("""{"name":"RoleA","category":"bogus"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(dry, "create", null, P("""{"name":"NewRole","category":"sales","description":"d"}"""), null, CancellationToken.None));

        Assert.IsTrue((await ConnectionRoleOperations.RunAsync(bundle, "update", "", P("""{"name":"X"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(dry, "update", r1.ToString("D"), P("""{"name":"Renamed","description":"d"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(dry, "delete", r1.ToString("D"), P("""{}"""), null, CancellationToken.None));

        Assert.IsTrue((await ConnectionRoleOperations.RunAsync(bundle, "associate_roles", r1.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(dry, "associate_roles", r1.ToString("D"), P($$"""{"associated_role_id":"{{r2:D}}"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await ConnectionRoleOperations.RunAsync(dry, "disassociate_roles", r1.ToString("D"), P($$"""{"associated_role_ids":["{{r2:D}}"]}"""), null, CancellationToken.None));
    }
}
