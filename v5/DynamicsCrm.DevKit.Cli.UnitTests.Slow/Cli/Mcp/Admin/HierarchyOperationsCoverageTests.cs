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
public sealed class HierarchyOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task RunAsync_CoversPositionsAndOrgHierarchyModelOperations()
    {
        var fake = new FakeSdkClient();
        var posId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var orgId = Guid.NewGuid();
        fake.OnRetrieve = (en, id, _) => new Entity(en, id) { ["name"] = "CEO", ["fullname"] = "Alice" };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName switch
            {
                "position" => new EntityCollection(new List<Entity> { new("position", posId) { ["name"] = "CEO" } }),
                "organization" => new EntityCollection(new List<Entity>
                {
                    new("organization", orgId)
                    {
                        ["ishierarchicalsecuritymodelenabled"] = true,
                        ["usepositionhierarchy"] = false,
                        ["maxdepthforhierarchicalsecuritymodel"] = 3
                    }
                }),
                "systemuser" => new EntityCollection(new List<Entity> { new("systemuser", userId) { ["fullname"] = "Alice" } }),
                _ => new EntityCollection()
            };
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await HierarchyOperations.RunAsync(bundle, "bogus", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await HierarchyOperations.RunAsync(bundle, "list_positions", null, P("""{"name_filter":"C"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await HierarchyOperations.RunAsync(bundle, "detail_position", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await HierarchyOperations.RunAsync(bundle, "detail_position", posId.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await HierarchyOperations.RunAsync(bundle, "create_position", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await HierarchyOperations.RunAsync(dry, "create_position", null, P("""{"name":"VP","description":"d"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await HierarchyOperations.RunAsync(bundle, "update_position", "", P("""{"name":"VP2"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await HierarchyOperations.RunAsync(dry, "update_position", posId.ToString("D"), P("""{"name":"VP2"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "delete_position", posId.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await HierarchyOperations.RunAsync(bundle, "get_model", null, P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "set_model", null, P("""{"enabled":true,"model":"position","max_depth":4}"""), null, CancellationToken.None));
        Assert.IsTrue((await HierarchyOperations.RunAsync(bundle, "assign_position", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "assign_position", posId.ToString("D"), P($$"""{"user_id":"{{userId:D}}"}"""), null, CancellationToken.None));
    }
}
