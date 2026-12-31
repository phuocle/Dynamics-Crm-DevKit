#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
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
public sealed class Wave40DuplicateRuleSweepTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static EntityMetadata MakeAccountMeta()
    {
        var meta = new EntityMetadata
        {
            LogicalName = "account",
            SchemaName = "Account",
            IsDuplicateDetectionEnabled = new BooleanManagedProperty(true)
        };
        typeof(EntityMetadata).GetProperty("PrimaryIdAttribute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(meta, "accountid");
        typeof(EntityMetadata).GetProperty("PrimaryNameAttribute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(meta, "name");
        return meta;
    }

    [TestMethod]
    public async Task DuplicateRuleOperations_UpdateAndPublish_CoverCoreBranches()
    {
        var ruleId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var stateCode = 0;
        var statusCode = 0;
        var condCount = 1;
        var refreshedState = 0;
        var refreshedStatus = 1;
        var retrieveCalls = 0;

        var fake = new FakeSdkClient();
        fake.OnUpdate = _ => { };
        fake.OnCreate = _ => Guid.NewGuid();
        fake.OnDelete = (_, _) => { };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeAccountMeta() } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { MakeAccountMeta() } } },
            PublishDuplicateRuleRequest => new PublishDuplicateRuleResponse { Results = { ["JobId"] = Guid.NewGuid() } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieve = (_, id, _) =>
        {
            retrieveCalls++;
            var useRefreshed = retrieveCalls > 1;
            return new Entity("duplicaterule", id)
            {
                ["duplicateruleid"] = id,
                ["name"] = "Account Dup Rule",
                ["description"] = "Old",
                ["baseentityname"] = "account",
                ["matchingentityname"] = "account",
                ["excludeinactiverecords"] = true,
                ["iscasesensitive"] = false,
                ["statecode"] = new OptionSetValue(useRefreshed ? refreshedState : stateCode),
                ["statuscode"] = new OptionSetValue(useRefreshed ? refreshedStatus : statusCode)
            };
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            var qe = (QueryExpression)q;
            if (qe.EntityName == "duplicaterule")
                return new EntityCollection(new List<Entity>
                {
                    new("duplicaterule", ruleId)
                    {
                        ["duplicateruleid"] = ruleId,
                        ["name"] = "Account Dup Rule",
                        ["description"] = "Old",
                        ["baseentityname"] = "account",
                        ["matchingentityname"] = "account",
                        ["excludeinactiverecords"] = true,
                        ["iscasesensitive"] = false,
                        ["statecode"] = new OptionSetValue(stateCode),
                        ["statuscode"] = new OptionSetValue(statusCode)
                    }
                });
            if (qe.EntityName == "duplicaterulecondition")
            {
                if (condCount == 0) return new EntityCollection();
                return new EntityCollection(new List<Entity>
                {
                    new("duplicaterulecondition", Guid.NewGuid())
                    {
                        ["baseattributename"] = "name",
                        ["matchingattributename"] = "name",
                        ["operatorcode"] = new OptionSetValue(0),
                        ["ignoreblankvalues"] = true
                    }
                });
            }
            if (qe.EntityName == "organization")
                return new EntityCollection(new List<Entity>
                {
                    new("organization", Guid.NewGuid()) { ["isduplicatedetectionenabled"] = true }
                });
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        // Update dry-run
        Assert.IsNotNull(await DuplicateRuleOperations.RunAsync(dry, "update", ruleId.ToString("D"), "Renamed Rule", "account",
            P("""{"description":"New desc","exclude_inactive_records":false,"is_case_sensitive":true}"""), null, CancellationToken.None));

        // Publish already published
        stateCode = 1; statusCode = 2;
        Assert.IsNotNull(await DuplicateRuleOperations.RunAsync(bundle, "publish", ruleId.ToString("D"), null, "account",
            P("""{}"""), null, CancellationToken.None));

        // Publish 0 conditions -> error
        stateCode = 0; statusCode = 0; condCount = 0;
        Assert.IsTrue((await DuplicateRuleOperations.RunAsync(bundle, "publish", ruleId.ToString("D"), null, "account",
            P("""{}"""), null, CancellationToken.None)).IsError == true);

        // Publish dry-run
        condCount = 1;
        Assert.IsNotNull(await DuplicateRuleOperations.RunAsync(dry, "publish", ruleId.ToString("D"), null, "account",
            P("""{}"""), null, CancellationToken.None));

        // Publish execute -> publishing (wait_for_completion=false)
        retrieveCalls = 0; refreshedState = 0; refreshedStatus = 1;
        Assert.IsNotNull(await DuplicateRuleOperations.RunAsync(bundle, "publish", ruleId.ToString("D"), null, "account",
            P("""{"wait_for_completion":false}"""), null, CancellationToken.None));

        // Publish execute -> published
        retrieveCalls = 0; refreshedState = 1; refreshedStatus = 2;
        Assert.IsNotNull(await DuplicateRuleOperations.RunAsync(bundle, "publish", ruleId.ToString("D"), null, "account",
            P("""{"wait_for_completion":false}"""), null, CancellationToken.None));
    }
}
