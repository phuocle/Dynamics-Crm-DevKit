#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave38PureSweepTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static object MakeWaitResult(string status, bool timedOut = false, bool cancelled = false, string? err = null)
    {
        var t = typeof(ManageEntityKeyTool).GetNestedType("WaitForIndexResult", BindingFlags.NonPublic)!;
        var obj = Activator.CreateInstance(t)!;
        t.GetProperty("MetadataId")!.SetValue(obj, Guid.NewGuid());
        t.GetProperty("IndexStatus")!.SetValue(obj, status);
        t.GetProperty("TimedOut")!.SetValue(obj, timedOut);
        t.GetProperty("Cancelled")!.SetValue(obj, cancelled);
        t.GetProperty("Polls")!.SetValue(obj, 3);
        t.GetProperty("AsyncJobId")!.SetValue(obj, Guid.NewGuid());
        t.GetProperty("IndexingError")!.SetValue(obj, err);
        return obj;
    }

    [TestMethod]
    public void ManageEntityKeyTool_BuildCreateAndReactivateWaitResults_CoverAllStates()
    {
        var reactivateMi = typeof(ManageEntityKeyTool).GetMethod("BuildReactivateWaitResult", BindingFlags.Static | BindingFlags.NonPublic)!;
        var createMi = typeof(ManageEntityKeyTool).GetMethod("BuildCreateWaitResult", BindingFlags.Static | BindingFlags.NonPublic)!;

        object[] states =
        [
            MakeWaitResult("Active"),
            MakeWaitResult("Failed", err: "Duplicate key values"),
            MakeWaitResult("Pending", cancelled: true),
            MakeWaitResult("Pending", timedOut: true)
        ];

        foreach (var st in states)
        {
            var r1 = reactivateMi.Invoke(null, ["account", "new_acct_key", st]);
            Assert.IsNotNull(r1);

            var r2 = createMi.Invoke(null, [
                "account",
                Guid.NewGuid(),
                "new_AcctKey",
                "new_acct_key",
                "Account Key",
                1033,
                new[] { "accountnumber" },
                "MySol",
                st
            ]);
            Assert.IsNotNull(r2);
        }
    }

    [TestMethod]
    public async Task ServiceEndpointOperations_Update_CoversNoChangesDryRunAndExecute()
    {
        var id = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnUpdate = _ => { };
        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = userId } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, eid, _) => new Entity("serviceendpoint", eid)
        {
            ["serviceendpointid"] = eid,
            ["name"] = "MyEndpoint",
            ["description"] = "OldDesc",
            ["contract"] = new OptionSetValue(8), // Webhook
            ["authtype"] = new OptionSetValue(5), // HttpHeader
            ["url"] = "https://example.com/hook",
            ["userclaim"] = new OptionSetValue(1),
            ["ismanaged"] = false
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            return new EntityCollection(new List<Entity>
            {
                new("serviceendpoint", id)
                {
                    ["serviceendpointid"] = id,
                    ["name"] = "MyEndpoint",
                    ["description"] = "OldDesc",
                    ["contract"] = new OptionSetValue(8),
                    ["authtype"] = new OptionSetValue(5),
                    ["url"] = "https://example.com/hook",
                    ["userclaim"] = new OptionSetValue(1),
                    ["ismanaged"] = false
                }
            });
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        // No changes
        Assert.IsNotNull(await ServiceEndpointOperations.RunAsync(bundle, "update", id.ToString("D"), P("""{"name":"MyEndpoint","description":"OldDesc"}"""), null, CancellationToken.None));

        // Dry-run update with multiple fields including user_claim
        Assert.IsNotNull(await ServiceEndpointOperations.RunAsync(dry, "update", id.ToString("D"), P("""{"name":"MyEndpoint2","description":"NewDesc","user_claim":"none"}"""), null, CancellationToken.None));

        // Real update
        Assert.IsNotNull(await ServiceEndpointOperations.RunAsync(bundle, "update", id.ToString("D"), P("""{"name":"MyEndpoint2","description":"NewDesc","user_claim":"none"}"""), null, CancellationToken.None));
    }
}
