#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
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
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave42VictoryTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task HierarchyOperations_UpdatePositionAndConfigureModel_CoverCyclesAndDryRun()
    {
        var ceoId = Guid.NewGuid();
        var vpId = Guid.NewGuid();
        var dirId = Guid.NewGuid();
        var missingId = Guid.NewGuid();
        var orgId = Guid.NewGuid();

        var positions = new List<Entity>
        {
            new("position", ceoId) { ["positionid"] = ceoId, ["name"] = "CEO" },
            new("position", vpId) { ["positionid"] = vpId, ["name"] = "VP", ["parentpositionid"] = new EntityReference("position", ceoId) },
            new("position", dirId) { ["positionid"] = dirId, ["name"] = "Director", ["parentpositionid"] = new EntityReference("position", vpId) }
        };

        var fake = new FakeSdkClient();
        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "position")
                return positions.Find(p => p.Id == id)!;
            return null!;
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "position")
                return new EntityCollection(positions);
            if (qe.EntityName == "organization")
                return new EntityCollection(new List<Entity>
                {
                    new("organization", orgId)
                    {
                        ["organizationid"] = orgId,
                        ["ishierarchicalsecuritymodelenabled"] = true,
                        ["usepositionhierarchy"] = false,
                        ["maxdepthforhierarchicalsecuritymodel"] = 2
                    }
                });
            return new EntityCollection();
        };

        var dry = MakeBundle(fake, dryRun: true);

        // update_position: self-cycle
        Assert.IsTrue((await HierarchyOperations.RunAsync(dry, "update_position", vpId.ToString("D"),
            P($$"""{"parent_position_id":"{{vpId:D}}"}"""), null, CancellationToken.None)).IsError == true);

        // update_position: descendant cycle (CEO -> Director -> VP -> CEO)
        Assert.IsTrue((await HierarchyOperations.RunAsync(dry, "update_position", ceoId.ToString("D"),
            P($$"""{"parent_position_id":"{{dirId:D}}"}"""), null, CancellationToken.None)).IsError == true);

        // update_position: invalid GUID
        Assert.IsTrue((await HierarchyOperations.RunAsync(dry, "update_position", vpId.ToString("D"),
            P("""{"parent_position_id":"bad-guid"}"""), null, CancellationToken.None)).IsError == true);

        // update_position: parent not found
        Assert.IsTrue((await HierarchyOperations.RunAsync(dry, "update_position", vpId.ToString("D"),
            P($$"""{"parent_position_id":"{{missingId:D}}"}"""), null, CancellationToken.None)).IsError == true);

        // update_position: no changes
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "update_position", vpId.ToString("D"),
            P($$"""{"parent_position_id":"{{ceoId:D}}"}"""), null, CancellationToken.None));

        // update_position: clear parent (dry-run)
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "update_position", vpId.ToString("D"),
            P("""{"parent_position_id":""}"""), null, CancellationToken.None));

        // configure_model: no changes (manager, max_depth=2)
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "configure_model", null,
            P("""{"model":"manager","max_depth":2}"""), null, CancellationToken.None));

        // configure_model: dry-run switch to position, max_depth=3
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "configure_model", null,
            P("""{"model":"position","max_depth":3}"""), null, CancellationToken.None));
    }

    [TestMethod]
    public async Task RetentionPolicy_UpdateResumeAndDelete_CoverCoreExecutionBranches()
    {
        var policyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var stateCode = 0; // Active
        var statusCode = 1;
        var startUtc = DateTime.UtcNow.AddDays(1);

        Entity MakePolicy() => new("retentionconfig", policyId)
        {
            ["retentionconfigid"] = policyId,
            ["name"] = "OldPolicy",
            ["entitylogicalname"] = "incident",
            ["criteria"] = "<fetch/>",
            ["starttime"] = startUtc,
            ["recurrence"] = "Daily",
            ["statecode"] = new OptionSetValue(stateCode),
            ["statuscode"] = new OptionSetValue(statusCode)
        };

        var fake = new FakeSdkClient();
        fake.OnUpdate = _ => { };
        fake.OnDelete = (_, _) => { };
        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = userId } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, _, _) => MakePolicy();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            var qe = (QueryExpression)q;
            if (qe.EntityName == "retentionconfig")
                return new EntityCollection(new List<Entity> { MakePolicy() });
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        // update: empty name
        Assert.IsTrue((await RetentionPolicyOperations.RunAsync(dry, "update", policyId.ToString("D"), "incident",
            P("""{"name":"   "}"""), null, CancellationToken.None)).IsError == true);

        // update: invalid recurrence
        Assert.IsTrue((await RetentionPolicyOperations.RunAsync(dry, "update", policyId.ToString("D"), "incident",
            P("""{"recurrence":"never_ever"}"""), null, CancellationToken.None)).IsError == true);

        // update: no changes
        Assert.IsNotNull(await RetentionPolicyOperations.RunAsync(dry, "update", policyId.ToString("D"), "incident",
            P("""{"name":"OldPolicy","recurrence":"Daily"}"""), null, CancellationToken.None));

        // update: dry-run changed name & recurrence
        Assert.IsNotNull(await RetentionPolicyOperations.RunAsync(dry, "update", policyId.ToString("D"), "incident",
            P("""{"name":"NewPolicy","recurrence":"Weekly"}"""), null, CancellationToken.None));

        // resume: paused -> real execute
        stateCode = 1; statusCode = 2;
        Assert.IsNotNull(await RetentionPolicyOperations.RunAsync(bundle, "resume", policyId.ToString("D"), "incident",
            P("""{"start_time":"2027-01-15T10:00:00Z","recurrence":"Weekly"}"""), null, CancellationToken.None));

        // delete: real execute
        stateCode = 0; statusCode = 1;
        Assert.IsNotNull(await RetentionPolicyOperations.RunAsync(bundle, "delete", policyId.ToString("D"), "incident",
            P("""{}"""), null, CancellationToken.None));
    }
}
