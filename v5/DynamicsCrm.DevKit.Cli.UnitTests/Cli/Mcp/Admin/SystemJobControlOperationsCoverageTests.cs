#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
public sealed class SystemJobControlOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static Entity MakeJob(Guid id, int state = 0, int status = 10, string name = "My Job") => new("asyncoperation", id)
    {
        ["name"] = name,
        ["operationtype"] = new OptionSetValue(13),
        ["statecode"] = new OptionSetValue(state),
        ["statuscode"] = new OptionSetValue(status)
    };

    [TestMethod]
    public async Task RunJobControlAsync_CoversInvalidIdAndStateTransitions()
    {
        var fake = new FakeSdkClient();
        var jid = Guid.NewGuid();
        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await SystemJobControlOperations.RunJobControlAsync(bundle, "pause", "bad-guid", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await SystemJobControlOperations.RunJobControlAsync(bundle, "pause", "", P("""{}"""), null, CancellationToken.None)).IsError == true);

        fake.OnRetrieve = (_, id, _) => MakeJob(id, state: 0, status: 10);
        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(dry, "pause", jid.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(dry, "cancel", jid.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(dry, "resume", jid.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(bundle, "bogus", jid.ToString("D"), P("""{}"""), null, CancellationToken.None));

        fake.OnRetrieve = (_, id, _) => MakeJob(id, state: 1, status: 10);
        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(dry, "resume", jid.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(dry, "pause", jid.ToString("D"), P("""{}"""), null, CancellationToken.None));

        fake.OnRetrieve = (_, id, _) => MakeJob(id, state: 3, status: 30);
        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(bundle, "cancel", jid.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await SystemJobControlOperations.RunJobControlAsync(bundle, "pause", jid.ToString("D"), P("""{}"""), null, CancellationToken.None));
    }
}
