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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave44Cross90FinalTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task QueueOperations_Delete_CoversActiveItemsGuardAndDryRun()
    {
        var queueId = Guid.NewGuid();
        var hasItems = true;

        var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("queue", id) { ["queueid"] = id, ["name"] = "SalesQ", ["queueviewtype"] = new OptionSetValue(0) };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "queue")
                return new EntityCollection(new List<Entity> { new("queue", queueId) { ["queueid"] = queueId, ["name"] = "SalesQ", ["queueviewtype"] = new OptionSetValue(0) } });
            if (qe.EntityName == "queueitem")
                return hasItems
                    ? new EntityCollection(new List<Entity> { new("queueitem", Guid.NewGuid()), new("queueitem", Guid.NewGuid()) })
                    : new EntityCollection();
            return new EntityCollection();
        };

        var dry = MakeBundle(fake, dryRun: true);
        Assert.IsTrue((await QueueOperations.RunAsync(dry, "delete", queueId.ToString("D"), P("""{}"""), null, CancellationToken.None)).IsError == true);

        hasItems = false;
        Assert.IsNotNull(await QueueOperations.RunAsync(dry, "delete", queueId.ToString("D"), P("""{}"""), null, CancellationToken.None));
    }

    [TestMethod]
    public void BusinessRuleValidator_ValidateAction_SetValue_CoversSourceFieldAndAmbiguity()
    {
        var mi = typeof(BusinessRuleValidator).GetMethod("ValidateAction", BindingFlags.Static | BindingFlags.NonPublic)!;
        var provider = new DataverseBusinessRuleMetadataProvider(new FakeSdkClient().Client);
        var attrs = new Dictionary<string, AttributeMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = new StringAttributeMetadata { LogicalName = "name" },
            ["accountnumber"] = new StringAttributeMetadata { LogicalName = "accountnumber" },
            ["revenue"] = new MoneyAttributeMetadata { LogicalName = "revenue" }
        };
        var readFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var writeFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var refFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clientOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<BusinessRuleValidationIssue>();

        // 1. Ambiguous: lookup + source_field
        var ambig = new BusinessRuleActionDefinition { Type = "set_value", Field = "name", SourceField = "accountnumber", Lookup = new BusinessRuleLookupDefinition() };
        Assert.IsNull(mi.Invoke(null, [ambig, "a[0]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));

        // 2. Incompatible source field type (money -> string)
        var incompat = new BusinessRuleActionDefinition { Type = "set_value", Field = "name", SourceField = "revenue" };
        Assert.IsNull(mi.Invoke(null, [incompat, "a[1]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));

        // 3. Valid source field (string -> string)
        var ok = new BusinessRuleActionDefinition { Type = "set_value", Field = "name", SourceField = "accountnumber" };
        Assert.IsNotNull(mi.Invoke(null, [ok, "a[2]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));

        // 4. Nested branch guard
        var nested = new BusinessRuleActionDefinition { Type = "lock", Field = "name", IsNestedBranch = true };
        Assert.IsNull(mi.Invoke(null, [nested, "a[3]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));

        // 5. Missing queue error on delete
        Assert.IsTrue(QueueOperations.RunAsync(MakeBundle(new FakeSdkClient(), dryRun: true), "delete", "", P("""{}"""), null, CancellationToken.None).GetAwaiter().GetResult().IsError == true);

        // 6. ShowError (missing message + valid) & Recommendation (missing title, missing actions, valid child)
        Assert.IsNull(mi.Invoke(null, [new BusinessRuleActionDefinition { Type = "show_error", Field = "name", Message = " " }, "a[4]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));
        Assert.IsNotNull(mi.Invoke(null, [new BusinessRuleActionDefinition { Type = "show_error", Field = "name", Message = "Required!" }, "a[5]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));
        Assert.IsNull(mi.Invoke(null, [new BusinessRuleActionDefinition { Type = "recommendation", Field = "name", Title = "" }, "a[6]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));
        Assert.IsNull(mi.Invoke(null, [new BusinessRuleActionDefinition { Type = "recommendation", Field = "name", Title = "Tip" }, "a[7]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));
        var recOk = new BusinessRuleActionDefinition
        {
            Type = "recommendation",
            Field = "name",
            Title = "Tip",
            Actions = [new BusinessRuleActionDefinition { Type = "clear", Field = "accountnumber" }]
        };
        Assert.IsNotNull(mi.Invoke(null, [recOk, "a[8]", false, attrs, provider, readFields, writeFields, refFields, clientOnly, errors]));
    }
}
