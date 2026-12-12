#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class BulkDeleteJobTests
{
    private const string Filter = "<fetch><entity name='account'><filter><condition attribute='name' operator='not-null' /></filter></entity></fetch>";

    [TestMethod]
    public async Task Preview_UnfilteredTableUsesTotalCountAndReturnsSamplesWithoutSubmitting()
    {
        using var probe = new Probe { TotalCount = 123456 };

        var result = await probe.Preview();
        var data = Success(result, "preview");

        Assert.AreEqual(123456L, data.GetProperty("estimatedCount").GetInt64());
        Assert.IsFalse(data.GetProperty("countExceeded5000").GetBoolean());
        Assert.IsTrue(data.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual(2, data.GetProperty("sampleRecords").GetArrayLength());
        Assert.AreEqual("cascade_children", data.GetProperty("cascadeRelationships")[0].GetString());
        Assert.IsTrue(probe.CountRequestSeen);
        Assert.IsNull(probe.BulkRequest);
    }

    [TestMethod]
    public async Task Preview_FetchXmlValidatesQueryAndReportsCappedCount()
    {
        using var probe = new Probe { TotalCount = 5000, CountExceeded5000 = true };

        var result = await probe.Preview(fetchXml: Filter);
        var data = Success(result, "preview");

        Assert.AreEqual(5000, data.GetProperty("estimatedCount").GetInt32());
        Assert.IsTrue(data.GetProperty("countExceeded5000").GetBoolean());
        Assert.AreEqual(2, data.GetProperty("sampleRecords").GetArrayLength());
        Assert.IsTrue(probe.FetchConversionCount >= 2);
        Assert.IsTrue(probe.CountQuerySeen);
        Assert.IsNull(probe.BulkRequest);
    }

    [TestMethod]
    public async Task Submit_RequiresElicitationAndDistinguishesUnsupportedDeclinedAndAccepted()
    {
        using var unsupportedProbe = new Probe();
        var unsupported = BlockedWithStatus(await unsupportedProbe.Submit(), "elicitation_unsupported");
        Assert.IsTrue(unsupported.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual("form_missing", unsupported.GetProperty("elicitation").GetProperty("clientCapability").GetString());
        Assert.IsNull(unsupportedProbe.BulkRequest);

        using var declinedProbe = new Probe();
        var declined = BlockedWithStatus(await declinedProbe.Submit(ask: (_, _) => Respond("decline", null)), "confirmation_declined");
        Assert.IsTrue(declined.GetProperty("confirmationRequired").GetBoolean());
        Assert.IsNull(declinedProbe.BulkRequest);

        using var cancelledProbe = new Probe();
        var cancelled = BlockedWithStatus(await cancelledProbe.Submit(ask: (_, _) => Respond("cancel", null)), "confirmation_declined");
        Assert.IsTrue(cancelled.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual("cancel", cancelled.GetProperty("elicitation").GetProperty("rawOutcome").GetString());
        Assert.IsNull(cancelledProbe.BulkRequest);

        using var missingMethodProbe = new Probe();
        var missingMethod = BlockedWithStatus(await missingMethodProbe.Submit(ask: (_, _) =>
            throw new McpProtocolException("Elicitation method not found.", McpErrorCode.MethodNotFound)), "confirmation_unavailable");
        Assert.AreEqual(-32601, missingMethod.GetProperty("elicitation").GetProperty("errorCode").GetInt32());
        Assert.IsNull(missingMethodProbe.BulkRequest);

        using var notSupportedProbe = new Probe();
        var notSupported = BlockedWithStatus(await notSupportedProbe.Submit(ask: (_, _) => throw new NotSupportedException("Forms are unsupported.")), "confirmation_unavailable");
        Assert.AreEqual(nameof(NotSupportedException), notSupported.GetProperty("elicitation").GetProperty("errorType").GetString());
        Assert.IsNull(notSupportedProbe.BulkRequest);

        using var mcpExceptionProbe = new Probe();
        var mcpException = BlockedWithStatus(await mcpExceptionProbe.Submit(ask: (_, _) => throw new McpException("Elicitation is unavailable.")), "confirmation_unavailable");
        Assert.AreEqual(nameof(McpException), mcpException.GetProperty("elicitation").GetProperty("errorType").GetString());
        Assert.IsNull(mcpExceptionProbe.BulkRequest);

        using var acceptedProbe = new Probe();
        var submitted = Success(await acceptedProbe.Submit(jobName: "Confirmed account cleanup", sendEmail: true,
            ask: (request, _) =>
            {
                StringAssert.Contains(request.Message, "Environment: test");
                StringAssert.Contains(request.Message, "Host: example.crm.dynamics.com");
                StringAssert.Contains(request.Message, "Estimated matches: 123456");
                StringAssert.Contains(request.Message, "cascade_children");
                return Respond("accept", "true", "account");
            }), "submitted");
        Assert.IsFalse(submitted.GetProperty("confirmationRequired").GetBoolean());
        Assert.AreEqual("Confirmed account cleanup", submitted.GetProperty("jobName").GetString());
        Assert.AreEqual("account", submitted.GetProperty("entityName").GetString());
        Assert.AreEqual(acceptedProbe.JobId, submitted.GetProperty("jobId").GetGuid());
        var bulkRequest = acceptedProbe.BulkRequest!;
        Assert.AreEqual("Confirmed account cleanup", bulkRequest.JobName);
        Assert.IsTrue(bulkRequest.SendEmailNotification);
        Assert.AreEqual(string.Empty, bulkRequest.RecurrencePattern);
        Assert.AreEqual(1, bulkRequest.QuerySet.Length);
        Assert.AreEqual("account", bulkRequest.QuerySet[0].EntityName);
        Assert.AreEqual(0, bulkRequest.ToRecipients.Length);
        Assert.AreEqual(0, bulkRequest.CCRecipients.Length);
    }

    [TestMethod]
    [DataRow(2, 20, "in_progress", 0, 0)]
    [DataRow(3, 30, "succeeded", 100000, 0)]
    [DataRow(3, 31, "failed", 97500, 2500)]
    public void Status_ReturnsAsyncStateAndBulkDeleteCounts(int state, int statusReason, string expectedStatus,
        int successCount, int failureCount)
    {
        using var probe = new Probe();
        probe.StatusState = state;
        probe.StatusReason = statusReason;
        probe.SuccessCount = successCount;
        probe.FailureCount = failureCount;
        if (expectedStatus == "failed")
            probe.ErrorMessage = "A record could not be deleted.";

        var result = BulkDeleteJob.GetStatus(probe.Connection.OrgService, probe.JobId.ToString("D"));
        var data = Success(result, expectedStatus);

        Assert.AreEqual(expectedStatus, data.GetProperty("status").GetString());
        Assert.AreEqual(successCount, data.GetProperty("successCount").GetInt32());
        Assert.AreEqual(failureCount, data.GetProperty("failureCount").GetInt32());
        Assert.AreEqual(probe.StartedOn, data.GetProperty("startedOn").GetDateTime());
        if (expectedStatus == "failed")
            Assert.AreEqual(probe.ErrorMessage, data.GetProperty("errorMessage").GetString());
    }

    [TestMethod]
    public async Task Submit_ZeroMatches_FastFailsWithNoMatchesBeforeElicitation()
    {
        using var probe = new Probe { TotalCount = 0, CountExceeded5000 = false };
        var askCalled = false;
        var result = await BulkDeleteJob.SubmitAsync(probe.Connection, "account", Filter, null, false, false, (_, _) =>
        {
            askCalled = true;
            return Respond("accept", "true");
        }, CancellationToken.None);
        var data = Success(result, "no_matches");
        Assert.IsFalse(askCalled);
        Assert.IsFalse(data.GetProperty("executed").GetBoolean());
        Assert.IsNull(probe.BulkRequest);
    }

    [TestMethod]
    public async Task Submit_UnfilteredStaleZeroCount_FallsBackToLiveQueryAndSubmitsJob()
    {
        using var probe = new Probe { TotalCount = 0, LiveCountOverride = 178, CountExceeded5000 = false };
        var previewResult = await probe.Preview();
        var previewData = Success(previewResult, "preview");
        Assert.IsTrue(probe.CountRequestSeen);
        Assert.IsTrue(probe.CountQuerySeen);
        Assert.AreEqual(178L, previewData.GetProperty("estimatedCount").GetInt64());

        string? capturedPrompt = null;
        var submitResult = await probe.Submit(ask: (p, _) =>
        {
            capturedPrompt = p.Message;
            return Respond("accept", "true", "account");
        });
        var submitData = Success(submitResult, "submitted");
        StringAssert.Contains(capturedPrompt, "178");
        Assert.AreEqual(178L, submitData.GetProperty("estimatedCount").GetInt64());
        Assert.IsNotNull(probe.BulkRequest);
    }

    [TestMethod]
    public async Task Submit_UnfilteredGenuineZeroRecords_StillReturnsNoMatches()
    {
        using var probe = new Probe { TotalCount = 0, LiveCountOverride = 0, CountExceeded5000 = false };
        var askCalled = false;
        var result = await probe.Submit(ask: (_, _) =>
        {
            askCalled = true;
            return Respond("accept", "true", "account");
        });
        var data = Success(result, "no_matches");
        Assert.IsTrue(probe.CountRequestSeen);
        Assert.IsTrue(probe.CountQuerySeen);
        Assert.IsFalse(askCalled);
        Assert.AreEqual(0L, data.GetProperty("estimatedCount").GetInt64());
        Assert.IsFalse(data.GetProperty("executed").GetBoolean());
        Assert.IsNull(probe.BulkRequest);
    }

    private static Task<ElicitResult> Respond(string action, string? value, string? confirmTableName = null)
    {
        var result = new ElicitResult { Action = action };
        if (value != null)
        {
            result.Content = new Dictionary<string, System.Text.Json.JsonElement>
            {
                ["confirmDeleteJob"] = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(value)
            };
            if (confirmTableName != null)
                result.Content["confirmTableName"] = System.Text.Json.JsonSerializer.SerializeToElement(confirmTableName);
        }
        return Task.FromResult(result);
    }

    private static System.Text.Json.JsonElement Success(CallToolResult result, string status)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(status, result.StructuredContent!.Value.GetProperty("status").GetString());
        return result.StructuredContent.Value;
    }

    private static System.Text.Json.JsonElement BlockedWithStatus(CallToolResult result, string status)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Blocked] ");
        var payload = result.StructuredContent!.Value;
        Assert.AreEqual(status, payload.GetProperty("status").GetString());
        Assert.IsFalse(payload.GetProperty("executed").GetBoolean());
        return payload;
    }

    private static System.Text.Json.JsonElement ErrorWithStatus(CallToolResult result, string status)
    {
        Assert.IsTrue(result.IsError == true, Text(result));
        var payload = result.StructuredContent!.Value;
        if (payload.TryGetProperty("details", out var details))
            payload = details;
        Assert.AreEqual(status, payload.GetProperty("status").GetString());
        return payload;
    }

    private static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly Guid _row1 = Guid.NewGuid();
        private readonly Guid _row2 = Guid.NewGuid();
        private readonly EntityMetadata _metadata = new() { LogicalName = "account" };
        internal Guid JobId { get; } = Guid.NewGuid();
        internal DateTime StartedOn { get; } = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        internal string ErrorMessage { get; set; } = "";
        internal long TotalCount { get; set; } = 123456;
        internal bool CountExceeded5000 { get; set; }
        internal bool CountRequestSeen { get; private set; }
        internal bool CountQuerySeen { get; private set; }
        internal int FetchConversionCount { get; private set; }
        internal int StatusState { get; set; } = 2;
        internal int StatusReason { get; set; } = 20;
        internal long? LiveCountOverride { get; set; }
        internal int SuccessCount { get; set; }
        internal int FailureCount { get; set; }
        internal BulkDeleteRequest? BulkRequest { get; private set; }
        internal ConnectionBundle Connection { get; }

        internal Probe()
        {
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(_metadata, "accountid");
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(_metadata, "name");
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.OneToManyRelationships))!.SetValue(_metadata,
                new[] { new OneToManyRelationshipMetadata { SchemaName = "cascade_children", CascadeConfiguration = new CascadeConfiguration { Delete = CascadeType.Cascade } } });
            Connection = new ConnectionBundle("test", _fake.Client, false, null, _fake.Client, _fake.Client,
                new TestConnectionInfo(), null, null);
            _fake.OnExecute = request => request switch
            {
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = _metadata } },
                FetchXmlToQueryExpressionRequest => ConvertFetch((FetchXmlToQueryExpressionRequest)request),
                RetrieveTotalRecordCountRequest => TotalCountResponse(),
                BulkDeleteRequest bulk => SubmitBulk(bulk),
                _ => throw new AssertFailedException($"Unexpected request {request.RequestName}.")
            };
            _fake.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression { EntityName: "account" } countQuery && countQuery.PageInfo?.ReturnTotalRecordCount == true)
                {
                    CountQuerySeen = true;
                    var effectiveCount = LiveCountOverride ?? TotalCount;
                    var entities = effectiveCount == 0
                        ? new EntityCollection()
                        : new EntityCollection([MakeRow(_row1), MakeRow(_row2)]);
                    entities.TotalRecordCount = (int)effectiveCount;
                    entities.TotalRecordCountLimitExceeded = CountExceeded5000;
                    return entities;
                }
                if (query is QueryExpression { EntityName: "account" })
                    return new EntityCollection([MakeRow(_row1), MakeRow(_row2)]);
                if (query is QueryExpression { EntityName: "bulkdeleteoperation" } operationQuery)
                {
                    Assert.IsTrue(operationQuery.Criteria.Conditions.Any(condition => condition.AttributeName == "asyncoperationid" &&
                        Equals(condition.Values.Single(), JobId)));
                    var operation = new Entity("bulkdeleteoperation", Guid.NewGuid())
                    {
                        ["asyncoperationid"] = JobId,
                        ["statecode"] = new OptionSetValue(StatusState),
                        ["statuscode"] = new OptionSetValue(StatusReason),
                        ["successcount"] = SuccessCount,
                        ["failurecount"] = FailureCount
                    };
                    return new EntityCollection([operation]);
                }
                throw new AssertFailedException($"Unexpected query type {query.GetType().Name}.");
            };
            _fake.OnRetrieve = (entityName, id, _) =>
            {
                Assert.AreEqual("asyncoperation", entityName);
                Assert.AreEqual(JobId, id);
                var async = new Entity("asyncoperation", JobId)
                {
                    ["statecode"] = new OptionSetValue(StatusState),
                    ["statuscode"] = new OptionSetValue(StatusReason),
                    ["startedon"] = StartedOn,
                    ["completedon"] = StatusState == 3 ? StartedOn.AddMinutes(4) : null!,
                    ["message"] = ErrorMessage,
                    ["errorcode"] = string.IsNullOrEmpty(ErrorMessage) ? 0 : -2147220969
                };
                return async;
            };
        }

        internal Task<CallToolResult> Preview(string? fetchXml = null) =>
            BulkDeleteJob.SubmitAsync(Connection, "account", fetchXml, null, true, false, null, CancellationToken.None);

        internal Task<CallToolResult> Submit(string? jobName = null, bool sendEmail = false,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ask = null) =>
            BulkDeleteJob.SubmitAsync(Connection, "account", null, jobName, false, sendEmail, ask, CancellationToken.None);

        private OrganizationResponse ConvertFetch(FetchXmlToQueryExpressionRequest request)
        {
            FetchConversionCount++;
            StringAssert.Contains(request.FetchXml, "entity name='account'");
            return new FetchXmlToQueryExpressionResponse { Results = { ["Query"] = new QueryExpression("account") } };
        }

        private OrganizationResponse TotalCountResponse()
        {
            CountRequestSeen = true;
            var counts = new EntityRecordCountCollection { ["account"] = TotalCount };
            return new RetrieveTotalRecordCountResponse { Results = { ["EntityRecordCountCollection"] = counts } };
        }

        private OrganizationResponse SubmitBulk(BulkDeleteRequest request)
        {
            BulkRequest = request;
            return new BulkDeleteResponse { Results = { ["JobId"] = JobId } };
        }

        private static Entity MakeRow(Guid id) => new("account", id) { ["accountid"] = id, ["name"] = $"Sample {id:N}" };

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
