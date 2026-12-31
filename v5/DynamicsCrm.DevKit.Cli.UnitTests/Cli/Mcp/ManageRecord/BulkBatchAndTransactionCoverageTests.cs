#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class BulkBatchAndTransactionCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task BulkBatch_TryReadItemsArrayAndKeyFields_CoversAllValidationBranches()
    {
        var bundle = MakeBundle(new FakeSdkClient());

        // Missing entity_name
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "", P("""{"records":[{"id":"x"}]}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.SetStateAsync(bundle, "", P("""{"records":[{"id":"x"}]}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.AssignAsync(bundle, "", P("""{"records":[{"id":"x"}]}"""), null, CancellationToken.None)).IsError == true);

        // TryReadItemsArray branches
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records":[],"records_json":"[]"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records":null}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records_json":"   "}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records_json":"{}"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records_json":"{bad"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records":123}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records":[]}"""), null, CancellationToken.None)).IsError == true);

        // Oversized (> 500)
        var bigArr = new JsonArray();
        for (var i = 0; i < 501; i++) bigArr.Add(new JsonObject());
        var bigObj = new JsonObject { ["records"] = bigArr };
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", McpPayload.From(bigObj), null, CancellationToken.None)).IsError == true);

        // TryParseKeyFields invalid branches
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records":[{"name":"a"}],"key_fields":[""]}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records":[{"name":"a"}],"key_fields":"[bad"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records":[{"name":"a"}],"key_fields":"[\"\"]"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records":[{"name":"a"}],"key_fields":",,,"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.UpdateOnlyAsync(bundle, "account", P("""{"records":[{"name":"a"}],"key_fields":123}"""), null, CancellationToken.None)).IsError == true);

        // Associate/Disassociate TryReadItemsArray (allowItemsKey = true)
        Assert.IsTrue((await BulkBatchOperations.AssociateAsync(bundle, "account", P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.DisassociateAsync(bundle, "account", P("""{"items":[]}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkBatchOperations.AssociateAsync(bundle, "account", P("""{"items":[],"records":[]}"""), null, CancellationToken.None)).IsError == true);
    }

    [TestMethod]
    public async Task BulkTransaction_TryReadOperationsArray_CoversAllValidationBranches()
    {
        var bundle = MakeBundle(new FakeSdkClient());

        Assert.IsTrue((await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, P("""{}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, P("""{"operations":[],"operations_json":"[]"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, P("""{"operations":null}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, P("""{"operations_json":"  "}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, P("""{"operations_json":"{}"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, P("""{"operations_json":"{bad"}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, P("""{"operations":42}"""), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, P("""{"operations":[]}"""), null, CancellationToken.None)).IsError == true);

        var tooMany = new JsonArray();
        for (var i = 0; i < 51; i++) tooMany.Add(new JsonObject { ["operation"] = "create" });
        Assert.IsTrue((await BulkScheduleAndTransactionOperations.TransactionAsync(bundle, McpPayload.From(new JsonObject { ["operations"] = tooMany }), null, CancellationToken.None)).IsError == true);
    }
}
