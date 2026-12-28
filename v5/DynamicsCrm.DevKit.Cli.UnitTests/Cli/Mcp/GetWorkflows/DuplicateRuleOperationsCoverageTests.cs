#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetWorkflows;

[TestClass]
public sealed class DuplicateRuleOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static Entity MakeRule(Guid id, int state = 0, int status = 0)
    {
        var e = new Entity("duplicaterule", id);
        e["name"] = "Rule 1";
        e["baseentityname"] = "account";
        e["matchingentityname"] = "account";
        e["statecode"] = new OptionSetValue(state);
        e["statuscode"] = new OptionSetValue(status);
        return e;
    }

    [TestMethod]
    public async Task RunAsync_CoversListDetailCreateUpdatePublishUnpublishDeleteGuards()
    {
        var fake = new FakeSdkClient();
        var ruleId = Guid.NewGuid();
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { new EntityMetadata { LogicalName = "account" } };
                return r;
            }
            if (req is RetrieveEntityRequest)
            {
                var meta = new EntityMetadata { LogicalName = "account" };
                typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!
                    .SetValue(meta, new AttributeMetadata[] { new StringAttributeMetadata { LogicalName = "name" } });
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = meta;
                return r;
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (en, id, _) => MakeRule(id, state: 1, status: 2);
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { MakeRule(ruleId) });
        var bundle = MakeBundle(fake);

        Assert.IsTrue((await DuplicateRuleOperations.RunAsync(bundle, "bogus", null, null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await DuplicateRuleOperations.RunAsync(bundle, "list", null, null, null, P("""{"status":"bogus"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await DuplicateRuleOperations.RunAsync(bundle, "list", null, "Rule", "account", P("""{"status":"published"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await DuplicateRuleOperations.RunAsync(bundle, "list", null, null, null, P("""{"status":"draft"}"""), null, CancellationToken.None)).IsError == true);

        Assert.IsTrue((await DuplicateRuleOperations.RunAsync(bundle, "detail", "", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsFalse((await DuplicateRuleOperations.RunAsync(bundle, "detail", ruleId.ToString("D"), null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Update/Delete blocked when published
        Assert.IsTrue((await DuplicateRuleOperations.RunAsync(bundle, "update", ruleId.ToString("D"), "New Name", null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await DuplicateRuleOperations.RunAsync(bundle, "delete", ruleId.ToString("D"), null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Publish already published
        Assert.IsNotNull(await DuplicateRuleOperations.RunAsync(bundle, "publish", ruleId.ToString("D"), null, null, P("""{}"""), null, CancellationToken.None));

        // Unpublish dry-run
        Assert.IsFalse((await DuplicateRuleOperations.RunAsync(MakeBundle(fake, dryRun: true), "unpublish", ruleId.ToString("D"), null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Create missing name / entity / conditions
        Assert.IsTrue((await DuplicateRuleOperations.RunAsync(bundle, "create", null, "", "account", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await DuplicateRuleOperations.RunAsync(bundle, "create", null, "My Rule", "", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await DuplicateRuleOperations.RunAsync(bundle, "create", null, "My Rule", "account", P("""{"conditions":[]}"""), null, CancellationToken.None)).IsError == true);
    }
}
