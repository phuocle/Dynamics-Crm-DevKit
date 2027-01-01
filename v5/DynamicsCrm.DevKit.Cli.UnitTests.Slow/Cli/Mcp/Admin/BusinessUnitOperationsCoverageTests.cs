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
public sealed class BusinessUnitOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static Entity MakeBu(Guid id, string name, Guid? parentId = null, bool disabled = false)
    {
        var e = new Entity("businessunit", id) { ["name"] = name, ["isdisabled"] = disabled };
        if (parentId.HasValue) e["parentbusinessunitid"] = new EntityReference("businessunit", parentId.Value);
        return e;
    }

    [TestMethod]
    public async Task RunAsync_CoversListDetailCreateUpdateSetParentEnableDisableDelete()
    {
        var fake = new FakeSdkClient();
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => id == rootId ? MakeBu(rootId, "RootBU") : MakeBu(childId, "ChildBU", rootId);
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "businessunit")
                return new EntityCollection(new List<Entity> { MakeBu(rootId, "RootBU"), MakeBu(childId, "ChildBU", rootId) });
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await BusinessUnitOperations.RunAsync(bundle, "bogus", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(bundle, "list", null, P("""{"name_filter":"Child","include_disabled":true}"""), null, CancellationToken.None));
        Assert.IsTrue((await BusinessUnitOperations.RunAsync(bundle, "detail", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(bundle, "detail", childId.ToString("D"), P("""{}"""), null, CancellationToken.None));

        Assert.IsTrue((await BusinessUnitOperations.RunAsync(bundle, "create", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(dry, "create", null, P($$"""{"name":"NewBU","parent_id":"{{rootId:D}}","description":"d","cost_center":"CC1"}"""), null, CancellationToken.None));

        Assert.IsTrue((await BusinessUnitOperations.RunAsync(bundle, "update", "", P("""{"name":"X"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(dry, "update", childId.ToString("D"), P("""{"name":"ChildBU2","division_name":"Div"}"""), null, CancellationToken.None));

        Assert.IsTrue((await BusinessUnitOperations.RunAsync(bundle, "set_parent", childId.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(dry, "set_parent", childId.ToString("D"), P($$"""{"parent_id":"{{rootId:D}}"}"""), null, CancellationToken.None));

        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(dry, "disable", childId.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(dry, "enable", childId.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(dry, "delete", childId.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await BusinessUnitOperations.RunAsync(bundle, "disable", rootId.ToString("D"), P("""{}"""), null, CancellationToken.None));
    }
}
