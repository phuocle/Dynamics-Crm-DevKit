#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class RetentionPolicyExtraCoverageTests
{
    private const string ValidCriteria =
        "<fetch><entity name='account'><filter><condition attribute='createdon' operator='olderthan-x-years' value='2' /></filter></entity></fetch>";

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static EntityMetadata MakeMeta(string name, bool enabled = true) => new()
    {
        LogicalName = name,
        IsRetentionEnabled = enabled
    };

    private static Entity MakePolicy(Guid id, string name = "Policy 1", int state = 0, int status = 1, string entity = "account")
    {
        var e = new Entity("retentionconfig", id);
        e["name"] = name;
        e["entitylogicalname"] = entity;
        e["criteria"] = ValidCriteria;
        e["starttime"] = DateTime.UtcNow.AddDays(1);
        e["recurrence"] = "Daily";
        e["type"] = new OptionSetValue(1);
        e["statecode"] = new OptionSetValue(state);
        e["statuscode"] = new OptionSetValue(status);
        return e;
    }

    [TestMethod]
    public async Task RunAsync_CoversRecurrenceNormalizationAndInvalidActions()
    {
        var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { MakeMeta("account") };
                return r;
            }
            if (req is RetrieveEntityRequest)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = MakeMeta("account");
                return r;
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        var bundle = MakeBundle(fake);

        Assert.IsTrue((await RetentionPolicyOperations.RunAsync(bundle, "bogus", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Recurrence validation branches on validate action
        Assert.IsTrue((await RetentionPolicyOperations.RunAsync(bundle, "validate", null, "account",
            P($$"""{"name":"P","criteria":{{System.Text.Json.JsonSerializer.Serialize(ValidCriteria)}},"recurrence":""}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RetentionPolicyOperations.RunAsync(bundle, "validate", null, "account",
            P($$"""{"name":"P","criteria":{{System.Text.Json.JsonSerializer.Serialize(ValidCriteria)}},"recurrence":"{{new string('a', 501)}}"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RetentionPolicyOperations.RunAsync(bundle, "validate", null, "account",
            P($$"""{"name":"P","criteria":{{System.Text.Json.JsonSerializer.Serialize(ValidCriteria)}},"recurrence":"hourly"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await RetentionPolicyOperations.RunAsync(bundle, "validate", null, "account",
            P($$"""{"name":"P","criteria":{{System.Text.Json.JsonSerializer.Serialize(ValidCriteria)}},"recurrence":"{bad"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await RetentionPolicyOperations.RunAsync(bundle, "validate", null, "account",
            P($$"""{"name":"P","criteria":{{System.Text.Json.JsonSerializer.Serialize(ValidCriteria)}},"recurrence":"FREQ=DAILY;INTERVAL=1"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await RetentionPolicyOperations.RunAsync(bundle, "validate", null, "account",
            P($$"""{"name":"P","criteria":{{System.Text.Json.JsonSerializer.Serialize(ValidCriteria)}},"recurrence":"{\"freq\":\"daily\"}"}"""), null, CancellationToken.None));

        // Update/Suspend/Resume edge cases
        var pid = Guid.NewGuid();
        fake.OnRetrieve = (en, id, _) => MakePolicy(id, state: 0, status: 1);
        var rUpdDry = await RetentionPolicyOperations.RunAsync(MakeBundle(fake, dryRun: true), "update", pid.ToString("D"), null,
            P("""{"name":"Renamed","recurrence":"weekly"}"""), null, CancellationToken.None);
        Assert.IsFalse(rUpdDry.IsError == true);

        var rSuspend = await RetentionPolicyOperations.RunAsync(MakeBundle(fake, dryRun: true), "suspend", pid.ToString("D"), null, P("""{}"""), null, CancellationToken.None);
        Assert.IsFalse(rSuspend.IsError == true);

        var rResumeAlreadyActive = await RetentionPolicyOperations.RunAsync(bundle, "resume", pid.ToString("D"), null, P("""{}"""), null, CancellationToken.None);
        Assert.IsFalse(rResumeAlreadyActive.IsError == true);

        fake.OnRetrieve = (en, id, _) => MakePolicy(id, state: 1, status: 2);
        var rResumeDry = await RetentionPolicyOperations.RunAsync(MakeBundle(fake, dryRun: true), "resume", pid.ToString("D"), null, P("""{}"""), null, CancellationToken.None);
        Assert.IsFalse(rResumeDry.IsError == true);

        // List with state filter
        var rList = await RetentionPolicyOperations.RunAsync(bundle, "list", null, "account", P("""{"name":"Pol","state":"active"}"""), null, CancellationToken.None);
        Assert.IsFalse(rList.IsError == true);
    }
}
