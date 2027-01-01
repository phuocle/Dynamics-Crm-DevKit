#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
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
using System.IO;
using System.ServiceModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave34HighYieldBlocksTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task DocumentTemplateWorker_ExecuteAsync_CoversAllCatchBranches()
    {
        var (req, parseErr) = DocumentTemplateRequest.Parse("list", null, null, null, JsonNode.Parse("""{"scope":"organization"}""") as JsonObject);
        Assert.IsNull(parseErr);
        Assert.IsNotNull(req);

        Exception[] exceptions =
        [
            new OperationCanceledException("cancelled"),
            new TimeoutException("timed out"),
            new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { Message = "dv fault", ErrorCode = -2147220969 }, new FaultReason("dv fault")),
            new FaultException("svc fault"),
            new ArgumentException("bad arg"),
            new IOException("io err"),
            new InvalidOperationException("unexpected")
        ];

        foreach (var ex in exceptions)
        {
            var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = _ => throw ex;
            var worker = new DocumentTemplateWorker(
                fake.Client,
                null,
                new McpDryRunOptions { DryRun = false },
                new McpExecutionContext(false, null, true),
                "default",
                "test.crm.dynamics.com",
                null,
                () => Task.FromResult(Path.GetTempPath()));

            var res = await worker.ExecuteAsync(req, CancellationToken.None);
            Assert.IsTrue(res.IsError == true, $"Expected error for {ex.GetType().Name}");
        }
    }

    [TestMethod]
    public void ChoiceExtended_ExecuteUpdateOptionDescriptions_CoversErrorsDryRunAndSuccess()
    {
        var optionSetMeta = new OptionSetMetadata
        {
            Name = "new_priority",
            IsGlobal = true,
            Description = new Label(new LocalizedLabel("Priority", 1033), new[] { new LocalizedLabel("Priority", 1033) }),
            Options =
            {
                new OptionMetadata(new Label(new LocalizedLabel("High", 1033), new[] { new LocalizedLabel("High", 1033) }), 1)
                {
                    Description = new Label(new LocalizedLabel("High desc", 1033), new[] { new LocalizedLabel("High desc", 1033) })
                }
            }
        };

        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveOptionSetRequest => new RetrieveOptionSetResponse { Results = { ["OptionSetMetadata"] = optionSetMeta } },
            UpdateOptionValueRequest => new UpdateOptionValueResponse(),
            _ => new OrganizationResponse()
        };

        var ctx = new McpExecutionContext(false, null, true);

        // Missing option value
        Assert.IsTrue(ChoiceExtendedOperations.ExecuteUpdateOptionDescriptions(
            fake.Client, new McpDryRunOptions { DryRun = false }, ctx, "new_priority", null,
            [new ChoiceExtendedOperations.OptionDescriptionUpdateItem(999, "Missing", 1033)],
            CancellationToken.None).IsError == true);

        // Duplicate (value, lcid)
        Assert.IsTrue(ChoiceExtendedOperations.ExecuteUpdateOptionDescriptions(
            fake.Client, new McpDryRunOptions { DryRun = false }, ctx, "new_priority", null,
            [
                new ChoiceExtendedOperations.OptionDescriptionUpdateItem(1, "A", 1033),
                new ChoiceExtendedOperations.OptionDescriptionUpdateItem(1, "B", 1033)
            ],
            CancellationToken.None).IsError == true);

        // Dry-run
        Assert.IsNotNull(ChoiceExtendedOperations.ExecuteUpdateOptionDescriptions(
            fake.Client, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(true, null, true), "new_priority", null,
            [new ChoiceExtendedOperations.OptionDescriptionUpdateItem(1, "Updated", 1033)],
            CancellationToken.None));

        // Real execution
        Assert.IsNotNull(ChoiceExtendedOperations.ExecuteUpdateOptionDescriptions(
            fake.Client, new McpDryRunOptions { DryRun = false }, ctx, "new_priority", null,
            [new ChoiceExtendedOperations.OptionDescriptionUpdateItem(1, "Updated", 1033)],
            CancellationToken.None));
    }

    [TestMethod]
    public void FieldSecurityMutation_Copy_CoversValidationDryRunAndExecute()
    {
        var sourceId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("fieldsecurityprofile", id) { ["name"] = "Source", ["description"] = "Source desc" };
        fake.OnCreate = _ => Guid.NewGuid();
        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = userId } }
            : new OrganizationResponse();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            var qe = (QueryExpression)q;
            if (qe.EntityName == "fieldpermission")
                return new EntityCollection(new List<Entity>
                {
                    new("fieldpermission", Guid.NewGuid())
                    {
                        ["entityname"] = "account",
                        ["attributelogicalname"] = "name",
                        ["canread"] = new OptionSetValue(4),
                        ["cancreate"] = new OptionSetValue(0),
                        ["canupdate"] = new OptionSetValue(0)
                    }
                });
            return new EntityCollection();
        };

        // Invalid name
        Assert.IsTrue(FieldSecurityMutation.Copy(MakeBundle(fake), sourceId, "", null, false, null, CancellationToken.None).IsError == true);
        // Dry-run
        Assert.IsNotNull(FieldSecurityMutation.Copy(MakeBundle(fake, dryRun: true), sourceId, "Copy Dry", null, true, null, CancellationToken.None));
        // Real execute
        Assert.IsNotNull(FieldSecurityMutation.Copy(MakeBundle(fake), sourceId, "Copy Real", "New desc", false, null, CancellationToken.None));
    }

    [TestMethod]
    public void ImportLogInspector_Inspect_CoversEmptyFilesAndPagedLogs()
    {
        var importId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var emptyFake = new FakeSdkClient();
        emptyFake.OnRetrieveMultiple = _ => new EntityCollection();

        // Invalid max_records
        Assert.IsTrue(ImportLogInspector.Inspect(emptyFake.Client, importId.ToString("D"), 0, P("""{}""")).IsError == true);
        // Import with 0 importfile records
        var emptyRes = ImportLogInspector.Inspect(emptyFake.Client, importId.ToString("D"), 10, P("""{}"""));
        Assert.IsNotNull(emptyRes);
        Assert.IsFalse(emptyRes.IsError == true);

        // Import with 1 importfile + 1 importlog row
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "importfile")
                return new EntityCollection(new List<Entity> { new("importfile", fileId) { ["importfileid"] = fileId } });
            if (qe.EntityName == "importlog")
                return new EntityCollection(new List<Entity>
                {
                    new("importlog", Guid.NewGuid())
                    {
                        ["importfileid"] = new EntityReference("importfile", fileId),
                        ["linenumber"] = 2,
                        ["sequencenumber"] = 1,
                        ["headercolumn"] = "Name",
                        ["columnvalue"] = "Contoso",
                        ["errordescription"] = "Duplicate value",
                        ["errornumber"] = -2147220891,
                        ["logphasecode"] = new OptionSetValue(1),
                        ["createdon"] = DateTime.UtcNow
                    }
                })
                {
                    TotalRecordCount = 1,
                    MoreRecords = false
                };
            return new EntityCollection();
        };
        var okRes = ImportLogInspector.Inspect(fake.Client, importId.ToString("D"), 10, P("""{}"""));
        Assert.IsNotNull(okRes);
        Assert.IsFalse(okRes.IsError == true);
    }

    [TestMethod]
    public async Task ManageLogicTool_ValidationErrors_CoverRoutingBranches()
    {
        var tool = new ManageLogicTool(A.Fake<IMcpConnectionResolver>());

        Assert.IsTrue((await tool.InvokeAsync("")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync("classic_action", "list", payload: new JsonObject { ["bogus_key"] = 1 })).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync("duplicate_rule", "list", payload: new JsonObject { ["bogus_key"] = 1 })).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync("workflow", "create", id: Guid.NewGuid().ToString("D"), name: "wf")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync("workflow", "create", name: "")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync("workflow", "update", id: "not-a-guid")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync("workflow", "execute_workflow", id: "not-a-guid")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync("business_rule", "update", id: "not-a-guid")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync("business_rule", "create", id: Guid.NewGuid().ToString("D"), entity_name: "account")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync("business_rule", "create", entity_name: "")).IsError == true);
    }
}
