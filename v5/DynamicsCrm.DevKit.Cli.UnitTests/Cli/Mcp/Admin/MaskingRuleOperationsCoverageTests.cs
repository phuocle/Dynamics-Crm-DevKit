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
public sealed class MaskingRuleOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static Entity MakeRule(Guid id, string name = "new_ssn") => new("maskingrule", id)
    {
        ["name"] = name,
        ["displayname"] = "SSN Mask",
        ["regularexpression"] = @"\d{3}-\d{2}-(\d{4})",
        ["maskedcharacter"] = "*",
        ["ismanaged"] = false
    };

    [TestMethod]
    public async Task RunAsync_CoversListDetailCreateUpdateDeleteTestAndBindings()
    {
        var fake = new FakeSdkClient();
        var rid = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => MakeRule(id);
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "maskingrule")
                return new EntityCollection(new List<Entity> { MakeRule(rid) });
            return new EntityCollection();
        };
        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        Assert.IsTrue((await MaskingRuleOperations.RunAsync(bundle, "bogus", null, null, null, P("""{}"""), null, null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "list", null, null, null, P("""{"filter":"ssn"}"""), null, null, CancellationToken.None));
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "detail", rid.ToString("D"), null, null, P("""{}"""), null, null, CancellationToken.None));
        Assert.IsTrue((await MaskingRuleOperations.RunAsync(bundle, "detail", "", null, null, P("""{}"""), null, null, CancellationToken.None)).IsError == true);

        // Create validation & dry-run
        Assert.IsTrue((await MaskingRuleOperations.RunAsync(bundle, "create", null, null, null, P("""{}"""), null, null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await MaskingRuleOperations.RunAsync(bundle, "create", null, null, null, P("""{"unique_name":"Bad-Name","regular_expression":"[unclosed","masked_character":"*"}"""), null, null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(dry, "create", null, null, null, P("""{"unique_name":"new_phone","display_name":"Phone","regular_expression":"\\d+","masked_character":"X"}"""), null, null, CancellationToken.None));

        // Update / Delete dry-run
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(dry, "update", rid.ToString("D"), null, null, P("""{"display_name":"SSN v2","description":"updated"}"""), null, null, CancellationToken.None));
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(dry, "delete", rid.ToString("D"), null, null, P("""{}"""), null, null, CancellationToken.None));

        // Test regex action (pure!)
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "test", rid.ToString("D"), null, null, P("""{"sample_input":"123-45-6789"}"""), null, null, CancellationToken.None));
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "test", null, null, null, P("""{"regular_expression":"\\d+","masked_character":"*","sample_inputs":["123","abc"]}"""), null, null, CancellationToken.None));

        // Bindings list
        Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "list_bindings", null, null, null, P("""{"entity_name":"account"}"""), null, null, CancellationToken.None));
    }
}
