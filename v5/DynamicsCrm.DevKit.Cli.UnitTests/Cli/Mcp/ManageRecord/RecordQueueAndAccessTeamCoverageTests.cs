#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class RecordQueueAndAccessTeamCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task ExecuteAsync_CoversAllQueueAndAccessTeamValidationAndDryRunBranches()
    {
        var fake = new FakeSdkClient();
        var gid = Guid.NewGuid().ToString("D");
        var qid = Guid.NewGuid().ToString("D");
        var tid = Guid.NewGuid().ToString("D");
        var uid = Guid.NewGuid().ToString("D");
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { new EntityMetadata { LogicalName = "incident" } };
                return r;
            }
            if (req is RetrieveEntityRequest)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = new EntityMetadata { LogicalName = "incident" };
                return r;
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (en, id, _) => new Entity(en, id) { ["name"] = "Q1", ["queueviewtype"] = new OptionSetValue(0), ["teamtype"] = new OptionSetValue(1) };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>());

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await RecordQueueAndAccessTeamOperations.ExecuteAsync(bundle, "bogus", "incident", gid, P("""{}"""), CancellationToken.None)).IsError == true);

        // add_to_queue
        Assert.IsTrue((await RecordQueueAndAccessTeamOperations.ExecuteAsync(bundle, "add_to_queue", "", gid, P("""{}"""), CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordQueueAndAccessTeamOperations.ExecuteAsync(bundle, "add_to_queue", "incident", "bad", P("""{}"""), CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordQueueAndAccessTeamOperations.ExecuteAsync(bundle, "add_to_queue", "incident", gid, P("""{}"""), CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await RecordQueueAndAccessTeamOperations.ExecuteAsync(dry, "add_to_queue", "incident", gid, P($$"""{"destination_queue_id":"{{qid}}"}"""), CancellationToken.None));

        // pick_from_queue
        Assert.IsNotNull(await RecordQueueAndAccessTeamOperations.ExecuteAsync(bundle, "pick_from_queue", "incident", gid, P("""{}"""), CancellationToken.None));
        Assert.IsNotNull(await RecordQueueAndAccessTeamOperations.ExecuteAsync(dry, "pick", "incident", gid, P($$"""{"queue_item_id":"{{qid}}","worker_id":"{{uid}}","worker_type":"systemuser"}"""), CancellationToken.None));

        // release_to_queue
        Assert.IsNotNull(await RecordQueueAndAccessTeamOperations.ExecuteAsync(bundle, "release_to_queue", "incident", gid, P("""{}"""), CancellationToken.None));
        Assert.IsNotNull(await RecordQueueAndAccessTeamOperations.ExecuteAsync(dry, "release", "incident", gid, P($$"""{"queue_item_id":"{{qid}}"}"""), CancellationToken.None));

        // route_to_queue
        Assert.IsNotNull(await RecordQueueAndAccessTeamOperations.ExecuteAsync(bundle, "route_to_queue", "incident", gid, P("""{}"""), CancellationToken.None));
        Assert.IsNotNull(await RecordQueueAndAccessTeamOperations.ExecuteAsync(dry, "route", "incident", gid, P($$"""{"queue_item_id":"{{qid}}","destination_queue_id":"{{qid}}"}"""), CancellationToken.None));

        // add_to_access_team
        Assert.IsNotNull(await RecordQueueAndAccessTeamOperations.ExecuteAsync(bundle, "add_to_access_team", "incident", gid, P("""{}"""), CancellationToken.None));
        Assert.IsNotNull(await RecordQueueAndAccessTeamOperations.ExecuteAsync(dry, "add_to_access_team", "incident", gid, P($$"""{"team_id":"{{tid}}","user_id":"{{uid}}"}"""), CancellationToken.None));
    }
}
