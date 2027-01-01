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
public sealed class QueueOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static Entity MakeQueue(Guid id, string name = "Support Queue", int viewType = 1, int state = 0)
    {
        var e = new Entity("queue", id);
        e["name"] = name;
        e["queueviewtype"] = new OptionSetValue(viewType);
        e["statecode"] = new OptionSetValue(state);
        e["statuscode"] = new OptionSetValue(state == 0 ? 1 : 2);
        return e;
    }

    [TestMethod]
    public async Task RunAsync_CoversListDetailCreateUpdateDeleteAndMemberOperations()
    {
        var fake = new FakeSdkClient();
        var qid = Guid.NewGuid();
        var uid = Guid.NewGuid();
        fake.OnRetrieve = (en, id, _) => MakeQueue(id, viewType: 1);
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName switch
            {
                "queue" => new EntityCollection(new List<Entity> { MakeQueue(qid) }),
                "queuemembership" => new EntityCollection(new List<Entity>()),
                "systemuser" => new EntityCollection(new List<Entity> { new("systemuser", uid) { ["fullname"] = "Alice" } }),
                _ => new EntityCollection()
            };
        };
        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await QueueOperations.RunAsync(bundle, "bogus", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await QueueOperations.RunAsync(bundle, "list", null, P("""{"name_filter":"Sup","include_inactive":true}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await QueueOperations.RunAsync(bundle, "detail", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await QueueOperations.RunAsync(bundle, "detail", qid.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Create validation & dry-run
        Assert.IsTrue((await QueueOperations.RunAsync(bundle, "create", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await QueueOperations.RunAsync(dry, "create", null, P("""{"name":"NewQ","queue_view_type":"private","description":"d"}"""), null, CancellationToken.None));

        // Update / Delete dry-run
        Assert.IsTrue((await QueueOperations.RunAsync(bundle, "update", "", P("""{"name":"X"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await QueueOperations.RunAsync(dry, "update", qid.ToString("D"), P("""{"name":"Renamed","description":"d"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await QueueOperations.RunAsync(bundle, "delete", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await QueueOperations.RunAsync(dry, "delete", qid.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Members: list/add/remove on Private queue
        Assert.IsNotNull(await QueueOperations.RunAsync(bundle, "list_members", qid.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsTrue((await QueueOperations.RunAsync(bundle, "add_member", qid.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await QueueOperations.RunAsync(dry, "add_member", qid.ToString("D"), P($$"""{"user_id":"{{uid:D}}"}"""), null, CancellationToken.None));
        Assert.IsTrue((await QueueOperations.RunAsync(bundle, "remove_member", qid.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await QueueOperations.RunAsync(dry, "remove_member", qid.ToString("D"), P($$"""{"user_id":"{{uid:D}}"}"""), null, CancellationToken.None));
    }
}
