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
public sealed class TeamMembershipOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static Entity MakeTeam(Guid id, string name = "Sales Team", int teamType = 0) => new("team", id)
    {
        ["name"] = name,
        ["teamtype"] = new OptionSetValue(teamType),
        ["isdefault"] = false
    };

    [TestMethod]
    public async Task RunAsync_CoversListDetailCreateUpdateDeleteAndMembers()
    {
        var fake = new FakeSdkClient();
        var tid = Guid.NewGuid();
        var uid = Guid.NewGuid();
        var buid = Guid.NewGuid();
        fake.OnRetrieve = (en, id, _) => en == "team" ? MakeTeam(id) : new Entity(en, id) { ["fullname"] = "Bob" };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName switch
            {
                "team" => new EntityCollection(new List<Entity> { MakeTeam(tid) }),
                "systemuser" => new EntityCollection(new List<Entity> { new("systemuser", uid) { ["fullname"] = "Bob" } }),
                "businessunit" => new EntityCollection(new List<Entity> { new("businessunit", buid) { ["name"] = "Root" } }),
                _ => new EntityCollection()
            };
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await TeamMembershipOperations.RunAsync(bundle, "bogus", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "list", null, P("""{"name_filter":"Sales","team_type":"owner"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "list", null, P("""{"team_type":"invalid"}"""), null, CancellationToken.None));
        Assert.IsTrue((await TeamMembershipOperations.RunAsync(bundle, "detail", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "detail", tid.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(bundle, "list_members", tid.ToString("D"), P("""{}"""), null, CancellationToken.None));

        Assert.IsTrue((await TeamMembershipOperations.RunAsync(bundle, "create", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(dry, "create", null, P($$"""{"name":"NewTeam","business_unit_id":"{{buid:D}}","administrator_id":"{{uid:D}}","team_type":"owner"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(dry, "update", tid.ToString("D"), P("""{"name":"Sales2","description":"d"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(dry, "delete", tid.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(dry, "add_members", tid.ToString("D"), P($$"""{"user_ids":["{{uid:D}}"]}"""), null, CancellationToken.None));
        Assert.IsNotNull(await TeamMembershipOperations.RunAsync(dry, "remove_members", tid.ToString("D"), P($$"""{"user_ids":["{{uid:D}}"]}"""), null, CancellationToken.None));
    }
}
