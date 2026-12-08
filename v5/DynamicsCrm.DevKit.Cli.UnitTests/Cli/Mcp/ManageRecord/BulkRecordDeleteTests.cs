#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class BulkRecordDeleteTests
{
    [TestMethod]
    [DataRow(true, null, "not_executed")]
    [DataRow(false, null, "preview")]
    [DataRow(true, "false", "not_executed")]
    public async Task PreviewAndServerDryRunNeverAskOrWrite(bool dryRun, string? preview, string expected)
    {
        using var probe = new Probe(dryRun);
        var data = Success(await probe.Invoke(sequence: "999990", preview: preview, ask: UnexpectedConfirmation), expected);
        Assert.AreEqual(2, data.GetProperty("matched").GetInt32());
        Assert.AreEqual(0, data.GetProperty("deleted").GetInt32());
        Assert.IsTrue(data.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual("cascade_children", data.GetProperty("cascadeRelationships")[0].GetString());
        Assert.AreEqual("example.crm.dynamics.com", data.GetProperty("environmentHost").GetString());
        Assert.AreEqual(ConditionOperator.Equal, probe.Query!.Criteria.Conditions.Single().Operator);
        Assert.AreEqual(999990, probe.Query.Criteria.Conditions.Single().Values.Single());
        Assert.IsNull(probe.Transaction);
    }

    [TestMethod]
    public async Task ConfirmOnce_DeletesExactlyTheApprovedVersionsInOneTransaction()
    {
        using var probe = new Probe();
        var initial = probe.Rows;
        var calls = 0;
        var result = await probe.Invoke(ids: JsonSerializer.Serialize(initial.Select(row => row.Id)), sequence: "999990", preview: "false",
            ask: (request, _) =>
            {
                calls++;
                StringAssert.Contains(request.Message, "example.crm.dynamics.com");
                StringAssert.Contains(request.Message, "999990");
                StringAssert.Contains(request.Message, "related records");
                foreach (var row in initial)
                    StringAssert.Contains(request.Message, row.Id.ToString("D"));
                Assert.IsNull(probe.Transaction);
                Assert.IsTrue(request.RequestedSchema!.Required!.Contains("confirmDelete"));
                // A late matching record cannot enter the approved transaction.
                probe.Rows = [.. initial, Probe.MakeRow()];
                return Respond("accept", "true");
            });
        var data = Success(result, "deleted");
        Assert.AreEqual(2, data.GetProperty("deleted").GetInt32());
        Assert.IsFalse(data.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual(1, calls);
        Assert.AreEqual(LogicalOperator.And, probe.Query!.Criteria.FilterOperator);
        Assert.AreEqual(2, probe.Query.Criteria.Conditions.Count);
        Assert.AreEqual(1, probe.ReadCalls);
        var deletes = probe.Transaction!.Requests.Cast<DeleteRequest>().ToArray();
        CollectionAssert.AreEqual(initial.Select(row => row.Id).ToArray(), deletes.Select(request => request.Target.Id).ToArray());
        Assert.IsTrue(deletes.All(request => request.Target.LogicalName == "account" &&
            request.Target.RowVersion == "321" && request.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches));
    }

    [TestMethod]
    public async Task McpSessionRequestsOneConfirmationBeforeSendingDeletes()
    {
        using var probe = new Probe();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pipeName = Guid.NewGuid().ToString("N");
        using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(serverPipe.WaitForConnectionAsync(timeout.Token), clientPipe.ConnectAsync(timeout.Token));
        await using var server = McpServer.Create(new StreamServerTransport(serverPipe, serverPipe), new McpServerOptions
        {
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers
            {
                CallToolHandler = async (context, token) => await BulkRecordDelete.RunAsync(probe.Connection, context.Server,
                    "account", null, JsonSerializer.SerializeToElement(999990), JsonSerializer.SerializeToElement(false), token)
            }
        });
        var serverRun = server.RunAsync(timeout.Token);
        try
        {
            var received = 0;
            await using var client = await McpClient.CreateAsync(new StreamClientTransport(clientPipe, clientPipe), new McpClientOptions
            {
                Capabilities = new ClientCapabilities { Elicitation = new ElicitationCapability { Form = new() } },
                Handlers = new McpClientHandlers
                {
                    ElicitationHandler = async (request, _) =>
                    {
                        received++;
                        Assert.IsNull(probe.Transaction);
                        StringAssert.Contains(request!.Message, probe.Rows[0].Id.ToString("D"));
                        return await Respond("accept", "true");
                    }
                }
            }, cancellationToken: timeout.Token);
            var result = await client.CallToolAsync("manage_data", cancellationToken: timeout.Token);
            Success(result, "deleted");
            Assert.AreEqual(1, received);
            Assert.HasCount(2, probe.Transaction!.Requests);
        }
        finally
        {
            await timeout.CancelAsync();
            try { await serverRun; } catch (OperationCanceledException) { }
        }
    }

    [TestMethod]
    public async Task McpSessionWithoutElicitationReturnsUnsupportedStatusAndDoesNotDelete()
    {
        using var probe = new Probe();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pipeName = Guid.NewGuid().ToString("N");
        using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(serverPipe.WaitForConnectionAsync(timeout.Token), clientPipe.ConnectAsync(timeout.Token));
        await using var server = McpServer.Create(new StreamServerTransport(serverPipe, serverPipe), new McpServerOptions
        {
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers
            {
                CallToolHandler = async (context, token) => await BulkRecordDelete.RunAsync(probe.Connection, context.Server,
                    "account", null, JsonSerializer.SerializeToElement(999990), JsonSerializer.SerializeToElement(false), token)
            }
        });
        var serverRun = server.RunAsync(timeout.Token);
        try
        {
            await using var client = await McpClient.CreateAsync(new StreamClientTransport(clientPipe, clientPipe), new McpClientOptions
            {
                Capabilities = new ClientCapabilities()
            }, cancellationToken: timeout.Token);

            var result = await client.CallToolAsync("manage_data", cancellationToken: timeout.Token);
            var data = BlockedWithStatus(result, "elicitation_unsupported");
            Assert.IsTrue(data.GetProperty("confirmationRequired").GetBoolean());
            Assert.AreEqual(0, data.GetProperty("deleted").GetInt32());
            Assert.AreEqual("form_missing", data.GetProperty("elicitationDetail").GetProperty("clientCapability").GetString());
            Assert.AreEqual("not_called", data.GetProperty("elicitationDetail").GetProperty("rawOutcome").GetString());
            StringAssert.Contains(Text(result), "not supported by the current MCP client");
            Assert.IsNull(probe.Transaction);
        }
        finally
        {
            await timeout.CancelAsync();
            try { await serverRun; } catch (OperationCanceledException) { }
        }
    }

    [TestMethod]
    [DataRow("decline", "true", "confirmation_declined")]
    [DataRow("cancel", "true", "confirmation_declined")]
    [DataRow("accept", "false", "confirmation_unavailable")]
    [DataRow("accept", "\"true\"", "confirmation_unavailable")]
    [DataRow("accept", null, "confirmation_unavailable")]
    public async Task DeclineCancelAndUnapprovedResponsesNeverWrite(string decision, string? approved, string expectedStatus)
    {
        using var probe = new Probe();
        var result = await probe.Invoke(sequence: "1", preview: "false", ask: (_, _) => Respond(decision, approved));
        var data = BlockedWithStatus(result, expectedStatus);
        Assert.IsTrue(data.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("deleted").GetInt32());
        Assert.AreEqual(decision, data.GetProperty("elicitation").GetProperty("rawOutcome").GetString());
        Assert.IsNull(probe.Transaction);
    }

    [TestMethod]
    public async Task MethodNotFoundElicitationErrorIsUnsupportedAndRetainsDiagnostic()
    {
        using var probe = new Probe();
        var result = await probe.Invoke(sequence: "1", preview: "false",
            ask: (_, _) => throw new McpProtocolException("Elicitation method not found.", McpErrorCode.MethodNotFound));
        var data = BlockedWithStatus(result, "confirmation_unavailable");

        Assert.IsTrue(data.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("deleted").GetInt32());
        Assert.AreEqual("form_advertised", data.GetProperty("elicitation").GetProperty("clientCapability").GetString());
        Assert.AreEqual("exception", data.GetProperty("elicitation").GetProperty("rawOutcome").GetString());
        Assert.AreEqual(-32601, data.GetProperty("elicitation").GetProperty("errorCode").GetInt32());
        Assert.IsNull(probe.Transaction);
    }

    [TestMethod]
    public async Task MissingOrBrokenConfirmationNeverWrites()
    {
        using var probe = new Probe();
        var unsupported = BlockedWithStatus(await probe.Invoke(sequence: "1", preview: "false"), "elicitation_unsupported");
        Assert.IsTrue(unsupported.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual(0, unsupported.GetProperty("deleted").GetInt32());
        var timedOut = BlockedWithStatus(await probe.Invoke(sequence: "1", preview: "false",
            ask: (_, _) => throw new OperationCanceledException()), "confirmation_timeout");
        Assert.IsTrue(timedOut.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual(0, timedOut.GetProperty("deleted").GetInt32());
        Assert.IsNull(probe.Transaction);
    }

    [TestMethod]
    [DataRow(null, null, null, "unfiltered")]
    [DataRow("[]", "1", null, "non-empty array")]
    [DataRow("\"bad\"", null, null, "non-empty array")]
    [DataRow("[\"00000000-0000-0000-0000-000000000000\"]", null, null, "distinct non-empty GUIDs")]
    [DataRow(null, "\"1\"", null, "positive 32-bit integer")]
    [DataRow(null, "0", null, "positive 32-bit integer")]
    [DataRow(null, "2147483648", null, "positive 32-bit integer")]
    [DataRow(null, "1", "\"false\"", "JSON Boolean")]
    public async Task InvalidSelectorsNeverQueryRows(string? ids, string? sequence, string? preview, string expected)
    {
        using var probe = new Probe();
        Error(await probe.Invoke(ids, sequence, preview, UnexpectedConfirmation), expected);
        Assert.AreEqual(0, probe.ReadCalls);
        Assert.IsNull(probe.Transaction);
    }

    [TestMethod]
    public async Task OverLimitMissingIdsUnsupportedVersionsAndEmptyMatchesNeverAsk()
    {
        using var probe = new Probe();
        probe.Rows = Enumerable.Range(0, 101).Select(_ => Probe.MakeRow()).ToArray();
        Error(await probe.Invoke(sequence: "1", preview: "false", ask: UnexpectedConfirmation), "more than 100");
        probe.Rows = [Probe.MakeRow()];
        Error(await probe.Invoke(ids: JsonSerializer.Serialize(new[] { Guid.NewGuid() }), preview: "false", ask: UnexpectedConfirmation), "not found");
        probe.Rows[0].Attributes.Remove("versionnumber");
        Error(await probe.Invoke(sequence: "1", preview: "false", ask: UnexpectedConfirmation), "invalid row versions");
        probe.Rows = [];
        Success(await probe.Invoke(sequence: "1", preview: "false", ask: UnexpectedConfirmation), "no_matches");
        Assert.IsNull(probe.Transaction);
    }

    [TestMethod]
    public async Task UnsupportedConcurrencyOrImportSequenceMetadataFailsBeforeReadingRows()
    {
        using var probe = new Probe();
        probe.SetMetadata(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), false);
        Error(await probe.Invoke(sequence: "1", preview: "false", ask: UnexpectedConfirmation), "row-version checks");
        probe.SetMetadata(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
        probe.SetMetadata(nameof(EntityMetadata.Attributes), Array.Empty<AttributeMetadata>());
        Error(await probe.Invoke(sequence: "1", preview: "false", ask: UnexpectedConfirmation), "no readable importsequencenumber");
        Assert.AreEqual(0, probe.ReadCalls);
        Assert.IsNull(probe.Transaction);
    }

    [TestMethod]
    public async Task FailureDistinguishesRollbackFromUnacknowledgedOutcome()
    {
        using var probe = new Probe();
        var fault = new ExecuteTransactionFault { FaultedRequestIndex = 1, Message = "row changed" };
        probe.TransactionError = new FaultException<OrganizationServiceFault>(fault, new FaultReason(fault.Message));
        var failure = await probe.Invoke(sequence: "1", preview: "false", ask: (_, _) => Respond("accept", "true"));
        Error(failure, $"rolled back the bulk delete transaction. Failing record: {probe.Rows[1].Id:D}");
        probe.TransactionError = new TimeoutException();
        failure = await probe.Invoke(sequence: "1", preview: "false", ask: (_, _) => Respond("accept", "true"));
        Error(failure, "did not confirm the bulk delete outcome");
    }

    private static Task<ElicitResult> UnexpectedConfirmation(ElicitRequestParams request, CancellationToken cancellationToken)
    {
        Assert.Fail("Confirmation must not be sent for this call.");
        throw new InvalidOperationException();
    }

    [TestMethod]
    public async Task ConfirmOnce_DispatchesParallelTransactionsAndReportsOnlyCommittedBatches()
    {
        using var probe = new Probe { Rows = [Probe.MakeRow(), Probe.MakeRow(), Probe.MakeRow(), Probe.MakeRow()] };
        using var bothStarted = new CountdownEvent(2);
        var confirmationCount = 0;
        var rejectedId = probe.Rows[2].Id;
        probe.ExecuteTransaction = request =>
        {
            bothStarted.Signal();
            if (!bothStarted.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("The other transaction did not start in parallel.");
            if (((DeleteRequest)request.Requests[0]).Target.Id == rejectedId)
            {
                var fault = new ExecuteTransactionFault { FaultedRequestIndex = 0, Message = "row changed" };
                throw new FaultException<OrganizationServiceFault>(fault, new FaultReason(fault.Message));
            }
        };
        var result = await probe.Invoke(sequence: "1", preview: "false", batchSize: 2, maxParallelism: 2,
            ask: (request, _) =>
            {
                confirmationCount++;
                Assert.HasCount(0, probe.Transactions);
                StringAssert.Contains(request.Message, "2 transaction batch(es), up to 2 concurrently");
                return Respond("accept", "true");
            });

        Assert.IsTrue(result.IsError == true, Text(result));
        Assert.AreEqual(1, confirmationCount);
        Assert.HasCount(2, probe.Transactions);
        Assert.IsTrue(probe.Transactions.All(request => request.Requests.Count == 2));
        var data = result.StructuredContent!.Value;
        Assert.AreEqual("partial", data.GetProperty("status").GetString());
        Assert.AreEqual(2, data.GetProperty("deleted").GetInt32());
        Assert.AreEqual("deleted", data.GetProperty("batches")[0].GetProperty("status").GetString());
        Assert.AreEqual("rolled_back", data.GetProperty("batches")[1].GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task BypassCustomLogic_AttachesParameterAndChecksAdminAndType()
    {
        using var invalidProbe = new Probe();
        Error(await invalidProbe.Invoke(sequence: "1", preview: "false", bypassCustomLogic: "\"true\"", ask: UnexpectedConfirmation),
            "payload.bypass_custom_logic must be a JSON Boolean");

        using var nonAdminProbe = new Probe();
        nonAdminProbe.SetAdmin(false);
        Error(await nonAdminProbe.Invoke(sequence: "1", preview: "false", bypassCustomLogic: "true", ask: UnexpectedConfirmation),
            "System Administrator");

        using var adminProbe = new Probe();
        adminProbe.SetAdmin(true);
        var result = await adminProbe.Invoke(sequence: "1", preview: "false", bypassCustomLogic: "true",
            ask: (request, _) =>
            {
                StringAssert.Contains(request.Message, "BypassBusinessLogicExecution=CustomSync,CustomAsync");
                return Respond("accept", "true");
            });
        var data = Success(result, "deleted");
        Assert.IsTrue(data.GetProperty("bypassCustomLogic").GetBoolean());
        var deletes = adminProbe.Transaction!.Requests.Cast<DeleteRequest>().ToArray();
        Assert.IsTrue(deletes.All(d => (string)d.Parameters["BypassBusinessLogicExecution"] == "CustomSync,CustomAsync"));
    }

    [TestMethod]
    public async Task BulkDelete_TwoFactorWhenCascadeOrManyRows_AndOneFactorWhenSmallWithoutCascade()
    {
        // With cascade relationship (default Probe), wrong table name returns confirmation_text_mismatch without deleting
        using var cascadeProbe = new Probe();
        var mismatch = BlockedWithStatus(await cascadeProbe.Invoke(sequence: "1", preview: "false",
            ask: (req, _) =>
            {
                Assert.IsTrue(req.RequestedSchema!.Properties.ContainsKey("confirmTableName"));
                return Respond("accept", "true", confirmTableName: "wrong_table");
            }), "confirmation_text_mismatch");
        Assert.AreEqual(0, mismatch.GetProperty("deleted").GetInt32());
        Assert.IsNull(cascadeProbe.Transaction);

        // Without cascade and < 20 rows -> 1FA only (no confirmTableName field)
        using var smallProbe = new Probe();
        smallProbe.SetMetadata(nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        var ok1fa = Success(await smallProbe.Invoke(sequence: "1", preview: "false",
            ask: (req, _) =>
            {
                Assert.IsFalse(req.RequestedSchema!.Properties.ContainsKey("confirmTableName"));
                return Respond("accept", "true", confirmTableName: null);
            }), "deleted");
        Assert.AreEqual(2, ok1fa.GetProperty("deleted").GetInt32());

        // Without cascade but >= 20 rows -> 2FA required
        using var largeProbe = new Probe();
        largeProbe.SetMetadata(nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        largeProbe.Rows = Enumerable.Range(0, 20).Select(_ => Probe.MakeRow()).ToArray();
        var ok2fa = Success(await largeProbe.Invoke(sequence: "1", preview: "false",
            ask: (req, _) =>
            {
                Assert.IsTrue(req.RequestedSchema!.Properties.ContainsKey("confirmTableName"));
                return Respond("accept", "true", confirmTableName: "account");
            }), "deleted");
        Assert.AreEqual(20, ok2fa.GetProperty("deleted").GetInt32());
    }

    private static Task<ElicitResult> Respond(string decision, string? approved, string? confirmTableName = "account")
    {
        var result = new ElicitResult { Action = decision };
        if (approved != null)
        {
            result.Content = new Dictionary<string, JsonElement>
            {
                ["confirmDelete"] = JsonSerializer.Deserialize<JsonElement>(approved)
            };
            if (confirmTableName != null)
                result.Content["confirmTableName"] = JsonSerializer.SerializeToElement(confirmTableName);
        }
        return Task.FromResult(result);
    }

    private static JsonElement Success(CallToolResult result, string status)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(status, result.StructuredContent!.Value.GetProperty("status").GetString());
        return result.StructuredContent.Value;
    }

    private static JsonElement BlockedWithStatus(CallToolResult result, string status)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Blocked] ");
        var payload = result.StructuredContent!.Value;
        Assert.AreEqual(status, payload.GetProperty("status").GetString());
        Assert.IsFalse(payload.GetProperty("executed").GetBoolean());
        return payload;
    }

    private static JsonElement ErrorWithStatus(CallToolResult result, string status)
    {
        Assert.IsTrue(result.IsError == true, Text(result));
        var payload = result.StructuredContent!.Value;
        if (payload.TryGetProperty("details", out var details))
            payload = details;
        Assert.AreEqual(status, payload.GetProperty("status").GetString());
        return payload;
    }

    private static void Error(CallToolResult result, string expected)
    {
        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), expected);
    }

    private static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        internal ConnectionBundle Connection { get; }
        private readonly EntityMetadata _table = new() { LogicalName = "account" };
        internal Entity[] Rows { get; set; } = [MakeRow(), MakeRow()];
        internal QueryExpression? Query { get; private set; }
        internal ConcurrentBag<ExecuteTransactionRequest> Transactions { get; } = [];
        internal ExecuteTransactionRequest? Transaction => Transactions.SingleOrDefault();
        internal Action<ExecuteTransactionRequest>? ExecuteTransaction { get; set; }
        internal Exception? TransactionError { get; set; }
        internal int ReadCalls { get; private set; }

        internal Probe(bool dryRun = false)
        {
            _fake.CloneReturnsNull = true;
            Connection = new ConnectionBundle("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client, new TestConnectionInfo(), null, null);
            SetMetadata(nameof(EntityMetadata.PrimaryIdAttribute), "accountid");
            SetMetadata(nameof(EntityMetadata.PrimaryNameAttribute), "name");
            SetMetadata(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), true);
            var sequenceAttribute = new IntegerAttributeMetadata { LogicalName = "importsequencenumber" };
            typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.IsValidForRead))!.SetValue(sequenceAttribute, true);
            SetMetadata(nameof(EntityMetadata.Attributes), new AttributeMetadata[] { sequenceAttribute });
            SetMetadata(nameof(EntityMetadata.OneToManyRelationships), new[]
            {
                new OneToManyRelationshipMetadata { SchemaName = "cascade_children", CascadeConfiguration = new CascadeConfiguration { Delete = CascadeType.Cascade } }
            });
            _fake.OnExecute = request =>
            {
                if (request is Microsoft.Crm.Sdk.Messages.WhoAmIRequest)
                    return new Microsoft.Crm.Sdk.Messages.WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                if (request is RetrieveEntityRequest lookup)
                {
                    Assert.AreEqual("account", lookup.LogicalName);
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = _table } };
                }
                var transaction = (ExecuteTransactionRequest)request;
                Transactions.Add(transaction);
                if (TransactionError != null)
                    throw TransactionError;
                ExecuteTransaction?.Invoke(transaction);
                return new ExecuteTransactionResponse();
            };
            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return _isAdmin
                        ? new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }])
                        : new EntityCollection();
                Query = (QueryExpression)query;
                ReadCalls++;
                return new EntityCollection(Rows);
            };
        }

        private bool _isAdmin = true;
        internal void SetAdmin(bool isAdmin) => _isAdmin = isAdmin;

        internal static Entity MakeRow() => new("account", Guid.NewGuid()) { ["name"] = "Sample", ["versionnumber"] = 321L };

        internal void SetMetadata(string name, object value) => typeof(EntityMetadata).GetProperty(name)!.SetValue(_table, value);

        internal Task<CallToolResult> Invoke(string? ids = null, string? sequence = null, string? preview = null,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ask = null, int batchSize = 25, int maxParallelism = 4,
            string? bypassCustomLogic = null) =>
            BulkRecordDelete.RunAsync(Connection, "account", Parse(ids), Parse(sequence), Parse(preview), ask, CancellationToken.None,
                batchSize, maxParallelism, Parse(bypassCustomLogic));

        private static JsonElement? Parse(string? value) => value == null ? null : JsonSerializer.Deserialize<JsonElement>(value);

        public void Dispose() => _fake.Dispose();
    }

    private sealed class TestConnectionInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://example.crm.dynamics.com");
        public string ConnectedOrgFriendlyName => "Example";
        public string ConnectedOrgUniqueName => "example";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}
