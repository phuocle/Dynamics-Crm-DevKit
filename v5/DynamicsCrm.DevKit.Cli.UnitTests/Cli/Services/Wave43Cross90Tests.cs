#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave43Cross90Tests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void BusinessRuleValidator_ValidateAction_CoversGuardBranches()
    {
        var mi = typeof(BusinessRuleValidator).GetMethod("ValidateAction", BindingFlags.Static | BindingFlags.NonPublic)!;
        var provider = new DataverseBusinessRuleMetadataProvider(new FakeSdkClient().Client);
        var attrs = new Dictionary<string, AttributeMetadata>(StringComparer.OrdinalIgnoreCase);
        var readFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var writeFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var refFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clientOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<BusinessRuleValidationIssue>();

        // 1. BPF stage property blocked
        var bpfAct = new BusinessRuleActionDefinition { Type = "lock", Field = "name" };
        bpfAct.BpfStageProperties.Add(new("activestageid", "1"));
        Assert.IsNull(mi.Invoke(null, [bpfAct, "a[0]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));

        // 2. Related entity property blocked
        var relAct = new BusinessRuleActionDefinition { Type = "lock", Field = "name" };
        relAct.RelatedEntityProperties.Add(new("parentaccountid.name", "x"));
        Assert.IsNull(mi.Invoke(null, [relAct, "a[1]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));

        // 3. Invalid action type
        var badTypeAct = new BusinessRuleActionDefinition { Type = "teleport", Field = "name" };
        Assert.IsNull(mi.Invoke(null, [badTypeAct, "a[2]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));

        // 4. Unsupported recommendation action
        var badRecAct = new BusinessRuleActionDefinition { Type = "lock", Field = "name" };
        Assert.IsNull(mi.Invoke(null, [badRecAct, "a[3]", true, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));

        // 5. Missing field
        var missingFieldAct = new BusinessRuleActionDefinition { Type = "lock", Field = "nonexistent" };
        Assert.IsNull(mi.Invoke(null, [missingFieldAct, "a[4]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));

        Assert.AreEqual(5, errors.Count);
    }

    [TestMethod]
    public async Task QueueOperations_Members_CoverPublicAndPrivateBranches()
    {
        var queueId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var isPrivate = false;

        var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("queue", id)
        {
            ["queueid"] = id,
            ["name"] = isPrivate ? "PrivQ" : "PubQ",
            ["queueviewtype"] = new OptionSetValue(isPrivate ? 1 : 0)
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "queue")
                return new EntityCollection(new List<Entity>
                {
                    new("queue", queueId)
                    {
                        ["queueid"] = queueId,
                        ["name"] = isPrivate ? "PrivQ" : "PubQ",
                        ["queueviewtype"] = new OptionSetValue(isPrivate ? 1 : 0)
                    }
                });
            if (qe.EntityName == "queuemembership")
                return new EntityCollection(new List<Entity>
                {
                    new("queuemembership", Guid.NewGuid()) { ["systemuserid"] = userId }
                });
            return new EntityCollection();
        };

        var dry = MakeBundle(fake, dryRun: true);

        // Public queue list_members + remove_member error
        isPrivate = false;
        Assert.IsNotNull(await QueueOperations.RunAsync(dry, "list_members", queueId.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsTrue((await QueueOperations.RunAsync(dry, "remove_member", queueId.ToString("D"), P($$"""{"user_id":"{{userId:D}}"}"""), null, CancellationToken.None)).IsError == true);

        // Private queue list_members + remove_member dry-run + add_member dry-run
        isPrivate = true;
        Assert.IsNotNull(await QueueOperations.RunAsync(dry, "list_members", queueId.ToString("D"), P("""{}"""), null, CancellationToken.None));
        Assert.IsNotNull(await QueueOperations.RunAsync(dry, "remove_member", queueId.ToString("D"), P($$"""{"user_id":"{{userId:D}}"}"""), null, CancellationToken.None));
        Assert.IsNotNull(await QueueOperations.RunAsync(dry, "add_member", queueId.ToString("D"), P($$"""{"user_id":"{{userId:D}}"}"""), null, CancellationToken.None));
    }
}
