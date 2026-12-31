#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetTables;

/// <summary>
/// DEVKIT-PROMPT-001 (L225.1 / L565.1) unit tests for AI Prompt column read-only inspection
/// and explicit write-block with strictly 0 writes and 0 AI service calls.
/// </summary>
[TestClass]
public sealed class GetTablesVirtualElasticAndPromptTests_Step8A
{
    private FakeSdkClient _fake = null!;
    private List<OrganizationRequest> _executedRequests = null!;
    private int _writeCount;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _executedRequests = new List<OrganizationRequest>();
        _writeCount = 0;

        _fake.OnCreate = _ => { _writeCount++; throw new AssertFailedException("Unexpected Create during AI Prompt operation."); };
        _fake.OnUpdate = _ => { _writeCount++; throw new AssertFailedException("Unexpected Update during AI Prompt operation."); };
        _fake.OnDelete = (_, _) => { _writeCount++; throw new AssertFailedException("Unexpected Delete during AI Prompt operation."); };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private ConnectionBundle NewConnection(bool dryRun = false) =>
        new("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client, null!, null, null, bypassElicitation: false);

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static StringAttributeMetadata MakePromptColumn(string logicalName, string schemaName, string displayName, string? formulaDefinition = null)
    {
        var col = TestMetadata.String(logicalName, displayName);
        col.SchemaName = schemaName;
        col.SourceType = 4;
        if (formulaDefinition != null)
        {
            new FormulaColumnSpec(4, formulaDefinition, "prompt").Apply(col);
        }
        return col;
    }

    [TestMethod]
    public async Task InspectPromptAsync_SourceType4WithFormula_ReturnsReadOnlyMetadataAndZeroWrites()
    {
        var promptCol = MakePromptColumn("new_summary", "new_Summary", "AI Summary", "Summarize {description} in 2 sentences.");

        _fake.OnExecute = request =>
        {
            _executedRequests.Add(request);
            if (request is RetrieveAttributeRequest r &&
                r.EntityLogicalName == "account" &&
                r.LogicalName == "new_summary")
            {
                return new RetrieveAttributeResponse
                {
                    Results = { ["AttributeMetadata"] = promptCol }
                };
            }
            throw new AssertFailedException($"Unexpected request '{request.RequestName}'");
        };

        var result = await PromptColumnOperations.InspectPromptAsync(NewConnection(), "account", "new_summary", CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, _writeCount, "inspect_prompt must perform strictly 0 writes.");
        Assert.AreEqual(1, _executedRequests.Count);
        Assert.IsInstanceOfType<RetrieveAttributeRequest>(_executedRequests[0]);

        var json = Structured(result);
        Assert.AreEqual("inspect_prompt", json.GetProperty("action").GetString());
        Assert.AreEqual("read_only", json.GetProperty("status").GetString());
        Assert.AreEqual("account", json.GetProperty("entityName").GetString());
        Assert.AreEqual("new_summary", json.GetProperty("logicalName").GetString());
        Assert.AreEqual("new_Summary", json.GetProperty("schemaName").GetString());
        Assert.AreEqual("String", json.GetProperty("attributeType").GetString());
        Assert.AreEqual(4, json.GetProperty("sourceType").GetInt32());
        Assert.AreEqual("AI Prompt", json.GetProperty("sourceTypeName").GetString());
        Assert.IsTrue(json.GetProperty("isPromptColumn").GetBoolean());
        Assert.AreEqual("Summarize {description} in 2 sentences.", json.GetProperty("formulaDefinition").GetString());
        Assert.IsTrue(json.GetProperty("readSupported").GetBoolean());
        Assert.IsFalse(json.GetProperty("writeSupported").GetBoolean());
        StringAssert.Contains(json.GetProperty("makerGuidance").GetString(), "Power Apps maker portal");
        StringAssert.Contains(json.GetProperty("scopeNote").GetString(), "AI Builder");
    }

    [TestMethod]
    public async Task InspectPromptAsync_SourceType4WithoutFormula_OmitsFormulaDefinitionAndWorksInDryRun()
    {
        var promptCol = MakePromptColumn("new_summary", "new_Summary", "AI Summary", formulaDefinition: null);

        _fake.OnExecute = request =>
        {
            _executedRequests.Add(request);
            if (request is RetrieveAttributeRequest)
                return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = promptCol } };
            throw new AssertFailedException($"Unexpected request '{request.RequestName}'");
        };

        // Even in dryRun=true, read-only inspection succeeds with 0 writes
        var result = await PromptColumnOperations.InspectPromptAsync(NewConnection(dryRun: true), "Account", "New_Summary", CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, _writeCount);
        Assert.AreEqual(1, _executedRequests.Count);

        var json = Structured(result);
        Assert.AreEqual(4, json.GetProperty("sourceType").GetInt32());
        Assert.AreEqual("AI Prompt", json.GetProperty("sourceTypeName").GetString());
        Assert.IsFalse(json.TryGetProperty("formulaDefinition", out _), "formulaDefinition should be omitted when absent.");
        Assert.IsTrue(json.GetProperty("readSupported").GetBoolean());
        Assert.IsFalse(json.GetProperty("writeSupported").GetBoolean());
    }

    [TestMethod]
    public async Task InspectPromptAsync_NonPromptBinding_ReturnsErrorWithReadWriteFlagsAndZeroWrites()
    {
        var simpleCol = TestMetadata.String("name", "Name");
        simpleCol.SchemaName = "Name";
        simpleCol.SourceType = 0;

        var fxCol = TestMetadata.String("new_fx", "Formula");
        fxCol.SchemaName = "new_Fx";
        fxCol.SourceType = 3;

        _fake.OnExecute = request =>
        {
            _executedRequests.Add(request);
            if (request is RetrieveAttributeRequest r)
            {
                var meta = r.LogicalName == "name" ? simpleCol : fxCol;
                return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = meta } };
            }
            throw new AssertFailedException($"Unexpected request '{request.RequestName}'");
        };

        var simpleRes = await PromptColumnOperations.InspectPromptAsync(NewConnection(), "account", "name", CancellationToken.None);
        Assert.IsTrue(simpleRes.IsError == true);
        var simpleDetails = Structured(simpleRes).GetProperty("details");
        Assert.AreEqual(0, simpleDetails.GetProperty("sourceType").GetInt32());
        Assert.AreEqual("Simple", simpleDetails.GetProperty("sourceTypeName").GetString());
        Assert.IsFalse(simpleDetails.GetProperty("isPromptColumn").GetBoolean());
        Assert.IsFalse(simpleDetails.GetProperty("readSupported").GetBoolean());
        Assert.IsFalse(simpleDetails.GetProperty("writeSupported").GetBoolean());

        var fxRes = await PromptColumnOperations.InspectPromptAsync(NewConnection(), "account", "new_fx", CancellationToken.None);
        Assert.IsTrue(fxRes.IsError == true);
        var fxDetails = Structured(fxRes).GetProperty("details");
        Assert.AreEqual(3, fxDetails.GetProperty("sourceType").GetInt32());
        Assert.AreEqual("Power Fx", fxDetails.GetProperty("sourceTypeName").GetString());
        Assert.IsFalse(fxDetails.GetProperty("writeSupported").GetBoolean());

        Assert.AreEqual(0, _writeCount);
        Assert.AreEqual(2, _executedRequests.Count);
    }

    [TestMethod]
    public async Task InspectPromptAsync_MissingInputs_ReturnsErrorWithZeroSdkCalls()
    {
        _fake.OnExecute = _ => throw new AssertFailedException("No SDK call expected on missing inputs.");

        var noEntity = await PromptColumnOperations.InspectPromptAsync(NewConnection(), "", "new_summary", CancellationToken.None);
        Assert.IsTrue(noEntity.IsError == true);

        var noAttr = await PromptColumnOperations.InspectPromptAsync(NewConnection(), "account", "   ", CancellationToken.None);
        Assert.IsTrue(noAttr.IsError == true);

        Assert.AreEqual(0, _writeCount);
        Assert.AreEqual(0, _executedRequests.Count);
    }

    [TestMethod]
    public async Task InspectPromptAsync_SimulatedPostWriteReadback_ReflectsUpdatedDefinitionWithZeroWrites()
    {
        var currentCol = MakePromptColumn("new_summary", "new_Summary", "AI Summary", "Draft prompt v1 for {name}");

        _fake.OnExecute = request =>
        {
            _executedRequests.Add(request);
            if (request is RetrieveAttributeRequest)
                return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = currentCol } };
            throw new AssertFailedException($"Unexpected request '{request.RequestName}'");
        };

        // 1. Initial read
        var beforeRes = await PromptColumnOperations.InspectPromptAsync(NewConnection(), "account", "new_summary", CancellationToken.None);
        Assert.IsFalse(beforeRes.IsError == true, beforeRes.GetText());
        Assert.AreEqual("Draft prompt v1 for {name}", Structured(beforeRes).GetProperty("formulaDefinition").GetString());

        // 2. Attempted MCP write is blocked with 0 writes
        var blocked = PromptColumnOperations.BlockPromptMutation("update_prompt", "account", "new_summary");
        Assert.IsTrue(blocked.IsError == true);
        Assert.AreEqual(0, _writeCount);

        // 3. Simulated external edit in maker portal, then readback succeeds
        currentCol = MakePromptColumn("new_summary", "new_Summary", "AI Summary", "Updated prompt v2 for {name}");
        var afterRes = await PromptColumnOperations.InspectPromptAsync(NewConnection(), "account", "new_summary", CancellationToken.None);
        Assert.IsFalse(afterRes.IsError == true, afterRes.GetText());
        Assert.AreEqual("Updated prompt v2 for {name}", Structured(afterRes).GetProperty("formulaDefinition").GetString());
        Assert.IsTrue(Structured(afterRes).GetProperty("readSupported").GetBoolean());
        Assert.IsFalse(Structured(afterRes).GetProperty("writeSupported").GetBoolean());
        Assert.AreEqual(0, _writeCount);
        Assert.AreEqual(2, _executedRequests.Count);
    }

    [TestMethod]
    public void BlockPromptMutation_AndMutationDetection_EnforceReadOnlyAndZeroWrites()
    {
        // Detection covers create_prompt, update_prompt, source_type=4 (int/string), and prompt_definition
        Assert.IsTrue(PromptColumnOperations.IsPromptMutationRequest("create_prompt", null));
        Assert.IsTrue(PromptColumnOperations.IsPromptMutationRequest("UPDATE_PROMPT", null));
        Assert.IsTrue(PromptColumnOperations.IsPromptMutationRequest("create", McpPayload.From(new JsonObject { ["source_type"] = 4 })));
        Assert.IsTrue(PromptColumnOperations.IsPromptMutationRequest("update", McpPayload.From(new JsonObject { ["source_type"] = "4" })));
        Assert.IsTrue(PromptColumnOperations.IsPromptMutationRequest("upsert", McpPayload.From(new JsonObject { ["source_type"] = "AI Prompt" })));
        Assert.IsTrue(PromptColumnOperations.IsPromptMutationRequest("create", McpPayload.From(new JsonObject { ["prompt_definition"] = "Summarize {name}" })));

        // Non-prompt column mutations are not intercepted
        Assert.IsFalse(PromptColumnOperations.IsPromptMutationRequest("create", McpPayload.From(new JsonObject { ["source_type"] = 3 })));
        Assert.IsFalse(PromptColumnOperations.IsPromptMutationRequest("inspect_prompt", null));

        // BlockPromptMutation returns explicit unsupported error with maker portal guidance and 0 writes
        _fake.OnExecute = _ => throw new AssertFailedException("BlockPromptMutation must execute 0 SDK requests.");

        foreach (var action in new[] { "create_prompt", "update_prompt" })
        {
            var res = PromptColumnOperations.BlockPromptMutation(action, "account", "new_summary");
            Assert.IsTrue(res.IsError == true, $"Expected error for {action}.");
            StringAssert.Contains(res.GetText(), "unsupported");
            StringAssert.Contains(res.GetText(), "Power Apps maker portal");

            var details = Structured(res).GetProperty("details");
            Assert.AreEqual(action, details.GetProperty("action").GetString());
            Assert.AreEqual("unsupported", details.GetProperty("status").GetString());
            Assert.AreEqual("account", details.GetProperty("entityName").GetString());
            Assert.AreEqual("new_summary", details.GetProperty("logicalName").GetString());
            Assert.AreEqual(4, details.GetProperty("sourceType").GetInt32());
            Assert.AreEqual("AI Prompt", details.GetProperty("sourceTypeName").GetString());
            Assert.IsTrue(details.GetProperty("readSupported").GetBoolean());
            Assert.IsFalse(details.GetProperty("writeSupported").GetBoolean());
            Assert.IsFalse(details.GetProperty("executed").GetBoolean());
            StringAssert.Contains(details.GetProperty("makerGuidance").GetString(), "Power Apps maker portal");
            StringAssert.Contains(details.GetProperty("scopeNote").GetString(), "AI Builder");
        }

        Assert.AreEqual(0, _writeCount);
        Assert.AreEqual(0, _executedRequests.Count);
    }
}
