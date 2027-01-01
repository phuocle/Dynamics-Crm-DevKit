#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.ServiceModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetWorkflows;

[TestClass]
public sealed class ClassicActionOperationsCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static Entity MakeWorkflow(Guid id, string uniqueName, string name, int category = 3, int state = 0, string primary = "none")
    {
        var e = new Entity("workflow", id);
        e["uniquename"] = uniqueName;
        e["name"] = name;
        e["category"] = new OptionSetValue(category);
        e["type"] = new OptionSetValue(1);
        e["statecode"] = new OptionSetValue(state);
        e["statuscode"] = new OptionSetValue(state == 1 ? 2 : 1);
        e["primaryentity"] = primary;
        e["ismanaged"] = false;
        return e;
    }

    [TestMethod]
    public async Task ResolveClassicAction_CoversInvalidGuidNotFoundWrongCategoryExactUniqueAndAmbiguous()
    {
        var fake = new FakeSdkClient();
        var bundle = MakeBundle(fake);

        // Invalid GUID in id
        var rBadId = await ClassicActionOperations.RunAsync(bundle, "detail", "not-a-guid", null, null, null, McpPayload.From(null), null, null, CancellationToken.None);
        Assert.IsTrue(rBadId.IsError == true);

        // Missing id and name
        var rMissing = await ClassicActionOperations.RunAsync(bundle, "detail", null, null, null, null, McpPayload.From(null), null, null, CancellationToken.None);
        Assert.IsTrue(rMissing.IsError == true);

        // GUID not found on Retrieve
        fake.OnRetrieve = (_, _, _) => throw new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217), Message = "Does not exist" },
            new FaultReason("Does not exist"));
        var rNotFoundId = await ClassicActionOperations.RunAsync(bundle, "detail", Guid.NewGuid().ToString("D"), null, null, null, McpPayload.From(null), null, null, CancellationToken.None);
        Assert.IsTrue(rNotFoundId.IsError == true);

        // GUID passed via name not found
        var rNotFoundNameGuid = await ClassicActionOperations.RunAsync(bundle, "detail", null, Guid.NewGuid().ToString("D"), null, null, McpPayload.From(null), null, null, CancellationToken.None);
        Assert.IsTrue(rNotFoundNameGuid.IsError == true);

        // Name lookup returns 0 matches
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        var rNoMatch = await ClassicActionOperations.RunAsync(bundle, "detail", null, "new_Missing", null, null, McpPayload.From(null), null, null, CancellationToken.None);
        Assert.IsTrue(rNoMatch.IsError == true);

        // Name lookup returns wrong category (0=Workflow instead of 3=Action)
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { MakeWorkflow(Guid.NewGuid(), "new_Wf", "My WF", category: 0) });
        var rWrongCat = await ClassicActionOperations.RunAsync(bundle, "detail", null, "new_Wf", null, null, McpPayload.From(null), null, null, CancellationToken.None);
        Assert.IsTrue(rWrongCat.IsError == true);

        // Name lookup returns 2 Actions, 1 exact unique name match
        var exactId = Guid.NewGuid();
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            MakeWorkflow(exactId, "new_Approve", "Approve 1", category: 3),
            MakeWorkflow(Guid.NewGuid(), "new_ApproveOther", "new_Approve", category: 3)
        });
        var rExact = await ClassicActionOperations.RunAsync(bundle, "detail", null, "new_Approve", null, null, McpPayload.From(null), null, null, CancellationToken.None);
        Assert.IsFalse(rExact.IsError == true);

        // Name lookup returns 2 Actions with ambiguous display names
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            MakeWorkflow(Guid.NewGuid(), "new_Act1", "Shared Name", category: 3),
            MakeWorkflow(Guid.NewGuid(), "new_Act2", "Shared Name", category: 3)
        });
        var rAmbig = await ClassicActionOperations.RunAsync(bundle, "detail", null, "Shared Name", null, null, McpPayload.From(null), null, null, CancellationToken.None);
        Assert.IsTrue(rAmbig.IsError == true);

        // Authoring blocked on create with explicit payload
        var rValidate = await ClassicActionOperations.RunAsync(bundle, "validate", null, "new_Test", "account", null,
            McpPayload.From(JsonNode.Parse("""{"input_parameters":[{"name":"Bad-Name","type":"invalid"}]}""") as JsonObject),
            null, null, CancellationToken.None);
        Assert.IsTrue(rValidate.IsError == true);
    }
}
