#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Diagnostics;

[TestClass]
public sealed class Wave15DialogAndWorkflowLogTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void DialogCopy_Run_CoversValidationErrorsAndDryRun()
    {
        var fake = new FakeSdkClient();
        var srcId = Guid.NewGuid();
        var solId = Guid.NewGuid();
        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        // Blank name
        Assert.IsTrue(DialogCopy.Run(bundle, srcId, "   ", null, null, false, CancellationToken.None).IsError == true);

        // Not found
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        Assert.IsTrue(DialogCopy.Run(bundle, srcId, "Copy 1", null, null, false, CancellationToken.None).IsError == true);

        // Wrong form type (2 = Main instead of 8 = Dialog)
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("systemform", srcId) { ["type"] = new OptionSetValue(2), ["name"] = "Main" }
        });
        Assert.IsTrue(DialogCopy.Run(bundle, srcId, "Copy 1", null, null, false, CancellationToken.None).IsError == true);

        // Empty FormXML
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("systemform", srcId) { ["type"] = new OptionSetValue(8), ["name"] = "Dlg", ["formxml"] = "" }
        });
        Assert.IsTrue(DialogCopy.Run(bundle, srcId, "Copy 1", null, null, false, CancellationToken.None).IsError == true);

        // Invalid FormXML
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("systemform", srcId) { ["type"] = new OptionSetValue(8), ["name"] = "Dlg", ["formxml"] = "<broken" }
        });
        Assert.IsTrue(DialogCopy.Run(bundle, srcId, "Copy 1", null, null, false, CancellationToken.None).IsError == true);

        // Valid Dialog + managed solution blocked + valid dry-run
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "solution")
                return new EntityCollection(new List<Entity>
                {
                    new("solution", solId) { ["uniquename"] = "MySol", ["ismanaged"] = false }
                });
            return new EntityCollection(new List<Entity>
            {
                new("systemform", srcId)
                {
                    ["type"] = new OptionSetValue(8),
                    ["name"] = "My Dialog",
                    ["objecttypecode"] = "account",
                    ["formxml"] = "<form><tabs/></form>"
                }
            });
        };

        var rDry = DialogCopy.Run(dry, srcId, "My Dialog Copy", "desc", "MySol", true, CancellationToken.None);
        Assert.IsFalse(rDry.IsError == true);
    }

    [TestMethod]
    public void WorkflowLogInspector_Inspect_CoversValidationActionsAndRedaction()
    {
        var fake = new FakeSdkClient();
        var logId = Guid.NewGuid();
        var instId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => new Entity("workflowlog", id)
        {
            ["stepname"] = "Step 1",
            ["status"] = new OptionSetValue(3),
            ["message"] = "Authorization: Bearer secret123 token=abc password=pw",
            ["errorcode"] = -1,
            ["asyncoperationid"] = new EntityReference("asyncoperation", instId)
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("workflowlog", logId)
            {
                ["stepname"] = "Step 1",
                ["status"] = new OptionSetValue(3),
                ["message"] = "{\"client_secret\":\"shhh\",\"ok\":\"yes\"}",
                ["startedon"] = DateTime.UtcNow.AddMinutes(-10),
                ["completedon"] = DateTime.UtcNow
            }
        });

        // Conflicting instance_id and asyncoperation_id
        Assert.IsTrue(WorkflowLogInspector.Inspect(fake.Client, null, null, null, null, null,
            P($$"""{"instance_id":"{{Guid.NewGuid():D}}","asyncoperation_id":"{{Guid.NewGuid():D}}"}""")).IsError == true);

        // Invalid action
        Assert.IsTrue(WorkflowLogInspector.Inspect(fake.Client, null, null, null, null, null,
            P("""{"action":"bogus"}""")).IsError == true);

        // Detail invalid GUID & valid GUID
        Assert.IsTrue(WorkflowLogInspector.Inspect(fake.Client, "not-a-guid", null, null, null, null,
            P("""{"action":"detail"}""")).IsError == true);
        Assert.IsNotNull(WorkflowLogInspector.Inspect(fake.Client, logId.ToString("D"), null, null, null, null,
            P("""{"action":"detail"}""")));

        // Invalid max_records
        Assert.IsTrue(WorkflowLogInspector.Inspect(fake.Client, null, null, null, 999, null,
            P("""{"action":"list"}""")).IsError == true);

        // List & Steps
        Assert.IsNotNull(WorkflowLogInspector.Inspect(fake.Client, null, null, 60, 10, null,
            P("""{"action":"list","status":"failed"}""")));
        Assert.IsNotNull(WorkflowLogInspector.Inspect(fake.Client, null, null, null, 10, null,
            P($$"""{"instance_id":"{{instId:D}}"}""")));
    }
}
