#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.View;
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
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave29WorkflowAndViewBlocksTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task ClassicWorkflow_ValidateFromTemplate_CoversInvalidAndValidTemplate()
    {
        var tplId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { new EntityMetadata { LogicalName = "account" } } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = "account" } } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["name"] = "Account Template",
            ["primaryentity"] = "account",
            ["category"] = new OptionSetValue(0),
            ["type"] = new OptionSetValue(3), // Template
            ["statecode"] = new OptionSetValue(1),
            ["statuscode"] = new OptionSetValue(2),
            ["xaml"] = "<Activity/>"
        };
        var bundle = MakeBundle(fake);

        Assert.IsTrue((await ClassicWorkflowOperations.RunAsync(bundle, "validate", null, null, "account", null,
            P("""{"template_id":"not-a-guid"}"""), CancellationToken.None)).IsError == true);

        Assert.IsFalse((await ClassicWorkflowOperations.RunAsync(bundle, "validate", null, "My WF", "account", null,
            P($$"""{"template_id":"{{tplId:D}}"}"""), CancellationToken.None)).IsError == true);
    }

    [TestMethod]
    public async Task CloudFlowAuthoring_ValidateDefinition_CoversInvalidIdVersionMismatchAndCompressed()
    {
        var flowId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["name"] = "My Flow",
            ["category"] = new OptionSetValue(5),
            ["type"] = new OptionSetValue(1),
            ["statecode"] = new OptionSetValue(0),
            ["versionnumber"] = 42L,
            ["clientdataiscompressed"] = true,
            ["clientdata"] = ""
        };
        var bundle = MakeBundle(fake);

        Assert.IsTrue((await CloudFlowAuthoringOperations.RunAsync(bundle, "validate_definition", "bad-guid", null, null, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await CloudFlowAuthoringOperations.RunAsync(bundle, "validate_definition", flowId.ToString("D"), null, null,
            P("""{"expected_version":"99"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsNotNull(await CloudFlowAuthoringOperations.RunAsync(bundle, "validate_definition", flowId.ToString("D"), null, null,
            P("""{"expected_version":"42"}"""), null, CancellationToken.None));
    }

    [TestMethod]
    public void ViewPersonalSharing_ListShares_FallsBackToPoaQuery()
    {
        var fake = new FakeSdkClient();
        var vid = Guid.NewGuid();
        var uid = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => new Entity("userquery", id)
        {
            ["name"] = "Shared View",
            ["returnedtypecode"] = "account",
            ["ownerid"] = new EntityReference("systemuser", uid)
        };
        fake.OnExecute = req => req is RetrieveSharedPrincipalsAndAccessRequest
            ? throw new InvalidOperationException("fallback to poa")
            : new OrganizationResponse();
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "principalobjectaccess")
                return new EntityCollection(new List<Entity>
                {
                    new("principalobjectaccess", Guid.NewGuid())
                    {
                        ["principalid"] = uid,
                        ["principaltypecode"] = "systemuser",
                        ["accessrightsmask"] = 1
                    },
                    new("principalobjectaccess", Guid.NewGuid())
                    {
                        ["principalid"] = uid,
                        ["principaltypecode"] = "systemuser",
                        ["accessrightsmask"] = 2
                    },
                    new("principalobjectaccess", Guid.NewGuid())
                    {
                        ["principalid"] = Guid.Empty,
                        ["accessrightsmask"] = 0
                    }
                });
            return new EntityCollection();
        };

        var res = ViewPersonalSharingOperations.ListShares(MakeBundle(fake), vid, "account", P("""{}"""), CancellationToken.None);
        Assert.IsNotNull(res);
    }
}
