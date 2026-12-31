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
using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class RecordExtendedOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task ExecuteAsync_CoversValidationBranchesAcrossAllExtendedActions()
    {
        var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[]
                {
                    new EntityMetadata { LogicalName = "account" },
                    new EntityMetadata { LogicalName = "lead" },
                    new EntityMetadata { LogicalName = "opportunity" },
                    new EntityMetadata { LogicalName = "incident" },
                    new EntityMetadata { LogicalName = "email" }
                };
                return r;
            }
            if (req is RetrieveEntityRequest re)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = new EntityMetadata { LogicalName = re.LogicalName };
                return r;
            }
            return new OrganizationResponse();
        };
        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);
        var gid = Guid.NewGuid().ToString("D");

        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "bogus", "account", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);

        // read_by_key
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "read_by_key", "", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "read_by_key", "account", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);

        // assign
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "assign", "", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "assign", "account", "bad", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "assign", "account", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await RecordExtendedOperations.ExecuteAsync(dry, "assign", "account", gid, P($$"""{"owner_id":"{{gid}}","owner_type":"systemuser"}"""), null, CancellationToken.None));

        // merge
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "merge", "custom_entity", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "merge", "account", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "merge", "account", gid, P($$"""{"subordinate_id":"{{gid}}"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await RecordExtendedOperations.ExecuteAsync(dry, "merge", "account", gid, P($$"""{"subordinate_id":"{{Guid.NewGuid():D}}"}"""), null, CancellationToken.None));

        // qualify_lead
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "qualify_lead", "account", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "qualify_lead", "lead", "bad", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await RecordExtendedOperations.ExecuteAsync(dry, "qualify_lead", "lead", gid, P("""{"create_account":true,"create_contact":true,"create_opportunity":true}"""), null, CancellationToken.None));

        // win_opportunity
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "win_opportunity", "account", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "win_opportunity", "opportunity", "bad", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await RecordExtendedOperations.ExecuteAsync(dry, "win_opportunity", "opportunity", gid, P("""{"subject":"Won!","actual_revenue":1000}"""), null, CancellationToken.None));

        // close_incident
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "close_incident", "account", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "close_incident", "incident", "bad", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await RecordExtendedOperations.ExecuteAsync(dry, "close_incident", "incident", gid, P("""{"subject":"Closed","time_spent":30}"""), null, CancellationToken.None));

        // send_email
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "send_email", "account", gid, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RecordExtendedOperations.ExecuteAsync(bundle, "send_email", "email", "bad", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await RecordExtendedOperations.ExecuteAsync(dry, "send_email", "email", gid, P("""{}"""), null, CancellationToken.None));
    }
}
