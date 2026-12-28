#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
public sealed class TracesAndDiagnosticsOperationsTests
{
    private static readonly Guid SysAdminTemplateId = new("627090ff-40a3-4053-8790-584edc5be201");

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = false)
    {
        var info = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => info.ConnectedOrgUri).Returns(new Uri("https://test.example.invalid"));
        return new("test", fake.Client, dryRun, null, fake.Client, null, info, null, null, bypassElicitation: bypass);
    }

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static Entity MakeSysAdminRole() => new("role", Guid.NewGuid())
    {
        ["name"] = "System Administrator",
        ["roletemplateid"] = new EntityReference("roletemplate", SysAdminTemplateId)
    };

    private static bool IsRoleQuery(QueryBase q) =>
        (q is QueryExpression qe && qe.EntityName == "role") ||
        (q is FetchExpression fe && (fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase) ||
                                     fe.Query.Contains("entity name=\"role\"", StringComparison.OrdinalIgnoreCase)));

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptConfirm(string key) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement> { [key] = JsonSerializer.SerializeToElement(true) }
        });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> DeclineConfirm() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static Entity MakeAsyncOp(Guid id, string name, int operationType, int stateCode, int statusCode,
        string? recurrencePattern = null, bool? isSystemManaged = null, string? primaryEntity = null, DateTime? postponeUntil = null)
    {
        var e = new Entity("asyncoperation", id)
        {
            ["asyncoperationid"] = id,
            ["name"] = name,
            ["operationtype"] = new OptionSetValue(operationType),
            ["statecode"] = new OptionSetValue(stateCode),
            ["statuscode"] = new OptionSetValue(statusCode),
            ["createdon"] = DateTime.UtcNow.AddHours(-1)
        };
        if (recurrencePattern != null) e["recurrencepattern"] = recurrencePattern;
        if (isSystemManaged.HasValue) e["issystemmanaged"] = isSystemManaged.Value;
        if (primaryEntity != null) e["primaryentitytype"] = primaryEntity;
        if (postponeUntil.HasValue) e["postponeuntil"] = postponeUntil.Value;
        return e;
    }

    // ════════════════════════════════════════════════════════════════════════
    // L516.1: plugin_traces filters (errors_only, min_duration_ms, pluginstepid)
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void L516_1_PluginTraces_CombinedFilters_PushedIntoQueryBeforeTopCount_AndMatchesMockExample()
    {
        var stepS1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var stepS2 = Guid.Parse("22222222-2222-2222-2222-222222222222");

        Entity MakeTrace(Guid stepId, int durationMs, string? exceptionDetails) => new("plugintracelog", Guid.NewGuid())
        {
            ["typename"] = "Contoso.OrderPlugin",
            ["messagename"] = "Create",
            ["primaryentity"] = "salesorder",
            ["pluginstepid"] = stepId,
            ["performanceexecutionduration"] = durationMs,
            ["exceptiondetails"] = exceptionDetails,
            ["createdon"] = DateTime.UtcNow.AddMinutes(-5)
        };

        var targetMatch = MakeTrace(stepS1, 200, "InvalidPluginExecutionException: failed");
        var excludedStepS2 = MakeTrace(stepS2, 250, "InvalidPluginExecutionException: other step");
        var excluded199Ms = MakeTrace(stepS1, 199, "InvalidPluginExecutionException: too fast");
        var excludedSuccess = MakeTrace(stepS1, 300, null);
        var excludedEmptyException = MakeTrace(stepS1, 300, "");
        var allTraces = new[] { targetMatch, excludedStepS2, excluded199Ms, excludedSuccess, excludedEmptyException };

        QueryExpression? capturedQuery = null;
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            capturedQuery = q as QueryExpression;
            Assert.IsNotNull(capturedQuery, "Expected QueryExpression so filters execute before TopCount.");

            IEnumerable<Entity> filtered = allTraces;
            foreach (var c in capturedQuery.Criteria.Conditions)
            {
                if (c.AttributeName == "exceptiondetails" && c.Operator == ConditionOperator.NotNull)
                    filtered = filtered.Where(e => e.GetAttributeValue<string>("exceptiondetails") != null);
                else if (c.AttributeName == "exceptiondetails" && c.Operator == ConditionOperator.NotEqual)
                    filtered = filtered.Where(e => e.GetAttributeValue<string>("exceptiondetails") != (string)c.Values[0]);
                else if (c.AttributeName == "performanceexecutionduration" && c.Operator == ConditionOperator.GreaterEqual)
                    filtered = filtered.Where(e => e.GetAttributeValue<int>("performanceexecutionduration") >= (int)c.Values[0]);
                else if (c.AttributeName == "pluginstepid" && c.Operator == ConditionOperator.Equal)
                    filtered = filtered.Where(e => e.GetAttributeValue<Guid>("pluginstepid") == (Guid)c.Values[0]);
            }

            if (capturedQuery.TopCount.HasValue)
                filtered = filtered.Take(capturedQuery.TopCount.Value);

            return new EntityCollection(filtered.ToList());
        };

        var tool = new GetPluginTraceLogsTool(fake.Client);
        var result = tool.get_plugin_trace_logs(
            max_records: 25,
            errorsOnly: true,
            minDurationMs: 200,
            pluginStepId: stepS1.ToString());

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsNotNull(capturedQuery);
        Assert.AreEqual(25, capturedQuery!.TopCount);
        Assert.IsTrue(capturedQuery.Criteria.Conditions.Any(c => c.AttributeName == "exceptiondetails" && c.Operator == ConditionOperator.NotNull));
        Assert.IsTrue(capturedQuery.Criteria.Conditions.Any(c => c.AttributeName == "exceptiondetails" && c.Operator == ConditionOperator.NotEqual && Equals(c.Values[0], "")));
        Assert.IsTrue(capturedQuery.Criteria.Conditions.Any(c => c.AttributeName == "performanceexecutionduration" && c.Operator == ConditionOperator.GreaterEqual && Equals(c.Values[0], 200)));
        Assert.IsTrue(capturedQuery.Criteria.Conditions.Any(c => c.AttributeName == "pluginstepid" && c.Operator == ConditionOperator.Equal && Equals(c.Values[0], stepS1)));

        var json = Structured(result);
        Assert.AreEqual(1, json.GetProperty("totalCount").GetInt32());
        var returnedId = json.GetProperty("traces")[0].GetProperty("id").GetString();
        Assert.AreEqual(targetMatch.Id.ToString(), returnedId);
    }

    [TestMethod]
    public void L516_1_PluginTraces_BoundaryMinDurationAndInvalidStepGuid_Validation()
    {
        var queryCount = 0;
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            queryCount++;
            return new EntityCollection();
        };

        var tool = new GetPluginTraceLogsTool(fake.Client);

        // Negative duration -> error, 0 queries
        var negRes = tool.get_plugin_trace_logs(minDurationMs: -1);
        Assert.IsTrue(negRes.IsError == true);
        StringAssert.Contains(negRes.GetText(), "min_duration_ms");
        Assert.AreEqual(0, queryCount);

        // Invalid GUID -> error, 0 queries
        var badGuidRes = tool.get_plugin_trace_logs(pluginStepId: "not-a-guid");
        Assert.IsTrue(badGuidRes.IsError == true);
        StringAssert.Contains(badGuidRes.GetText(), "pluginstepid");
        Assert.AreEqual(0, queryCount);

        // Empty GUID -> error, 0 queries
        var emptyGuidRes = tool.get_plugin_trace_logs(pluginStepId: Guid.Empty.ToString());
        Assert.IsTrue(emptyGuidRes.IsError == true);
        Assert.AreEqual(0, queryCount);

        // Boundary 0 ms -> allowed
        var zeroRes = tool.get_plugin_trace_logs(minDurationMs: 0);
        Assert.IsFalse(zeroRes.IsError == true, zeroRes.GetText());
        Assert.AreEqual(1, queryCount);
    }

    // ════════════════════════════════════════════════════════════════════════
    // L517.1: system_jobs operation_type filters + raw operationTypeCode
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void L517_1_SystemJobs_OperationTypeFilters_DistinguishDuplicateDetectionRollupAndGoalRollup_AndPreserveRawCode()
    {
        string? lastFetch = null;
        var currentEntities = new List<Entity>();
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            lastFetch = (q as FetchExpression)?.Query;
            return new EntityCollection(currentEntities);
        };

        var tool = new GetSystemJobsTool(fake.Client);

        // duplicate_detection -> operationtype=8 (NOT 7)
        var dupJob = MakeAsyncOp(Guid.NewGuid(), "Bulk Dup Job", 8, 3, 30);
        dupJob.FormattedValues["operationtype"] = "Bulk Duplicate Detection";
        currentEntities = [dupJob];
        var dupRes = tool.get_system_jobs(status: "all", operation_type: "duplicate_detection");
        Assert.IsFalse(dupRes.IsError == true, dupRes.GetText());
        StringAssert.Contains(lastFetch!, "attribute='operationtype' operator='eq' value='8'");
        Assert.IsFalse(lastFetch!.Contains("value='7'"), "duplicate_detection must not match publish rule code 7");
        Assert.AreEqual(8, Structured(dupRes).GetProperty("jobs")[0].GetProperty("operationTypeCode").GetInt32());

        // rollup_calculate -> 57 OR 58, NOT 40
        var calcJob = MakeAsyncOp(Guid.NewGuid(), "Calc Rollup", 57, 3, 30);
        calcJob.FormattedValues["operationtype"] = "Calculate Rollup Field";
        var massCalcJob = MakeAsyncOp(Guid.NewGuid(), "Mass Calc Rollup", 58, 3, 30);
        massCalcJob.FormattedValues["operationtype"] = "Mass Calculate Rollup Field";
        currentEntities = [calcJob, massCalcJob];
        var rollupRes = tool.get_system_jobs(status: "all", operation_type: "rollup_calculate");
        Assert.IsFalse(rollupRes.IsError == true, rollupRes.GetText());
        StringAssert.Contains(lastFetch!, "value='57'");
        StringAssert.Contains(lastFetch!, "value='58'");
        Assert.IsFalse(lastFetch!.Contains("value='40'"), "rollup_calculate must stay distinct from goal_rollup (40)");
        var rollupJobs = Structured(rollupRes).GetProperty("jobs");
        Assert.AreEqual(57, rollupJobs[0].GetProperty("operationTypeCode").GetInt32());
        Assert.AreEqual("calculate", rollupJobs[0].GetProperty("operationSubtype").GetString());
        Assert.AreEqual(58, rollupJobs[1].GetProperty("operationTypeCode").GetInt32());
        Assert.AreEqual("mass_calculate", rollupJobs[1].GetProperty("operationSubtype").GetString());

        // rollup_calculate_single -> 57 only; rollup_mass_calculate -> 58 only
        var singleRes = tool.get_system_jobs(status: "all", operation_type: "rollup_calculate_single");
        Assert.IsFalse(singleRes.IsError == true, singleRes.GetText());
        StringAssert.Contains(lastFetch!, "value='57'");
        Assert.IsFalse(lastFetch!.Contains("value='58'"));

        var massRes = tool.get_system_jobs(status: "all", operation_type: "rollup_mass_calculate");
        Assert.IsFalse(massRes.IsError == true, massRes.GetText());
        StringAssert.Contains(lastFetch!, "value='58'");
        Assert.IsFalse(lastFetch!.Contains("value='57'"));

        // goal_rollup -> 40 only
        var goalJob = MakeAsyncOp(Guid.NewGuid(), "Goal Rollup", 40, 3, 30);
        currentEntities = [goalJob];
        var goalRes = tool.get_system_jobs(status: "all", operation_type: "goal_rollup");
        Assert.IsFalse(goalRes.IsError == true, goalRes.GetText());
        StringAssert.Contains(lastFetch!, "value='40'");
        Assert.IsFalse(lastFetch!.Contains("value='57'"));
        Assert.AreEqual(40, Structured(goalRes).GetProperty("jobs")[0].GetProperty("operationTypeCode").GetInt32());

        // all mode unaffected (no operationtype filter)
        var allRes = tool.get_system_jobs(status: "all", operation_type: "all");
        Assert.IsFalse(allRes.IsError == true, allRes.GetText());
        Assert.IsFalse(lastFetch!.Contains("attribute='operationtype'"));
    }

    // ════════════════════════════════════════════════════════════════════════
    // L517.2 / L582.1: System job control (cancel, pause, resume, retry)
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task L517_2_CancelJob_ActiveAllowed_CompletedBlocked_ZeroWritesOnBlocked()
    {
        var activeId = Guid.NewGuid();
        var completedId = Guid.NewGuid();
        var jobs = new Dictionary<Guid, Entity>
        {
            [activeId] = MakeAsyncOp(activeId, "Active Job", 13, stateCode: 1, statusCode: 10),
            [completedId] = MakeAsyncOp(completedId, "Done Job", 13, stateCode: 3, statusCode: 30)
        };
        var writeCount = 0;

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return new EntityCollection([MakeSysAdminRole()]);
            if (q is QueryExpression qe && qe.EntityName == "asyncoperation")
            {
                var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "asyncoperationid");
                if (idCond != null && jobs.TryGetValue((Guid)idCond.Values[0], out var found))
                    return new EntityCollection([found]);
            }
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is UpdateRequest upd)
            {
                writeCount++;
                var target = upd.Target;
                var existing = jobs[target.Id];
                existing["statecode"] = target["statecode"];
                existing["statuscode"] = target["statuscode"];
                return new UpdateResponse();
            }
            throw new InvalidOperationException(req.RequestName);
        };

        var conn = MakeBundle(fake);

        // Completed job -> error, 0 writes
        var completedRes = await OperationalLogsCleanup.RunAsync(conn, "cancel_job", completedId.ToString(), McpPayload.From(null), AcceptConfirm("confirm_cancel_job"), CancellationToken.None);
        Assert.IsTrue(completedRes.IsError == true);
        StringAssert.Contains(completedRes.GetText(), "already Completed");
        Assert.AreEqual(0, writeCount);

        // Active job -> updated to Completed/Canceled (3/32)
        var activeRes = await OperationalLogsCleanup.RunAsync(conn, "cancel_job", activeId.ToString(), McpPayload.From(null), AcceptConfirm("confirm_cancel_job"), CancellationToken.None);
        Assert.IsFalse(activeRes.IsError == true, activeRes.GetText());
        Assert.AreEqual(1, writeCount);
        var json = Structured(activeRes);
        Assert.AreEqual("updated", json.GetProperty("status").GetString());
        Assert.AreEqual(1, json.GetProperty("before").GetProperty("stateCode").GetInt32());
        Assert.AreEqual(3, json.GetProperty("after").GetProperty("stateCode").GetInt32());
        Assert.AreEqual(32, json.GetProperty("after").GetProperty("statusCode").GetInt32());
        Assert.IsFalse(json.GetProperty("raceDetected").GetBoolean());
    }

    [TestMethod]
    public async Task L517_2_PauseThenResumeJob_TransitionsAndSafetyGates()
    {
        var jobId = Guid.NewGuid();
        var job = MakeAsyncOp(jobId, "Ready Job", 10, stateCode: 0, statusCode: 0);
        var isAdmin = true;
        var writeCount = 0;

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return isAdmin ? new EntityCollection([MakeSysAdminRole()]) : new EntityCollection();
            return new EntityCollection([job]);
        };
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is UpdateRequest upd)
            {
                writeCount++;
                job["statecode"] = upd.Target["statecode"];
                job["statuscode"] = upd.Target["statuscode"];
                if (upd.Target.Contains("postponeuntil"))
                    job["postponeuntil"] = upd.Target["postponeuntil"];
                return new UpdateResponse();
            }
            throw new InvalidOperationException(req.RequestName);
        };

        // Dry-run -> 0 writes
        var dryRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake, dryRun: true), "pause_job", jobId.ToString(), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(dryRes.IsError == true, dryRes.GetText());
        Assert.AreEqual("not_executed", Structured(dryRes).GetProperty("status").GetString());
        Assert.AreEqual(0, writeCount);

        // Non-SysAdmin -> error, 0 writes
        isAdmin = false;
        var noPermRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "pause_job", jobId.ToString(), McpPayload.From(null), AcceptConfirm("confirm_pause_job"), CancellationToken.None);
        Assert.IsTrue(noPermRes.IsError == true);
        StringAssert.Contains(noPermRes.GetText(), "System Administrator");
        Assert.AreEqual(0, writeCount);
        isAdmin = true;

        // Confirmation declined -> blocked, 0 writes
        var declinedRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "pause_job", jobId.ToString(), McpPayload.From(null), DeclineConfirm(), CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Structured(declinedRes).GetProperty("status").GetString());
        Assert.AreEqual(0, writeCount);

        // Live pause with postpone_until
        var pausePayload = McpPayload.From(new JsonObject { ["postpone_until"] = "2026-12-30T12:00:00Z" });
        var pauseRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "pause_job", jobId.ToString(), pausePayload, AcceptConfirm("confirm_pause_job"), CancellationToken.None);
        Assert.IsFalse(pauseRes.IsError == true, pauseRes.GetText());
        Assert.AreEqual(1, writeCount);
        Assert.AreEqual(1, Structured(pauseRes).GetProperty("after").GetProperty("stateCode").GetInt32());
        Assert.AreEqual(10, Structured(pauseRes).GetProperty("after").GetProperty("statusCode").GetInt32());

        // Live resume -> back to Ready (0/0)
        var resumeRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "resume_job", jobId.ToString(), McpPayload.From(null), AcceptConfirm("confirm_resume_job"), CancellationToken.None);
        Assert.IsFalse(resumeRes.IsError == true, resumeRes.GetText());
        Assert.AreEqual(2, writeCount);
        Assert.AreEqual(0, Structured(resumeRes).GetProperty("after").GetProperty("stateCode").GetInt32());
        Assert.AreEqual(0, Structured(resumeRes).GetProperty("after").GetProperty("statusCode").GetInt32());
    }

    [TestMethod]
    public async Task L517_2_RetryJob_AlwaysRejectedWithUnsupportedRetryAndZeroWrites()
    {
        var failedId = Guid.NewGuid();
        var failedJob = MakeAsyncOp(failedId, "Failed Plugin Job", 1, stateCode: 3, statusCode: 31);
        var writeCount = 0;

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection([failedJob]);
        fake.OnExecute = req =>
        {
            writeCount++;
            throw new InvalidOperationException($"No writes expected for retry_job, got {req.RequestName}");
        };

        var res = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "retry_job", failedId.ToString(), McpPayload.From(null), AcceptConfirm("confirm_retry_job"), CancellationToken.None);
        Assert.IsFalse(res.IsError == true, res.GetText());
        var json = Structured(res);
        Assert.AreEqual("unsupported_retry", json.GetProperty("status").GetString());
        Assert.IsFalse(json.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, writeCount);
    }

    // ════════════════════════════════════════════════════════════════════════
    // L518.2: Cleanup schedules (list, create, duplicate check, cancel)
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task L518_2_ListSchedules_DistinguishesSystemDefaultAndUserSchedules()
    {
        var sysDefault = MakeAsyncOp(Guid.NewGuid(), "Plug-in Trace Log Cleanup", 13, 1, 10, "FREQ=DAILY;INTERVAL=1;", isSystemManaged: true, primaryEntity: "plugintracelog");
        var userSched = MakeAsyncOp(Guid.NewGuid(), "Team Weekly Trace Cleanup", 13, 1, 10, "FREQ=WEEKLY;INTERVAL=1;", isSystemManaged: false, primaryEntity: "plugintracelog");

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection([sysDefault, userSched]);

        var res = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "list_schedules", null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(res.IsError == true, res.GetText());
        var json = Structured(res);
        Assert.AreEqual(2, json.GetProperty("totalCount").GetInt32());
        Assert.AreEqual(1, json.GetProperty("systemDefaultCount").GetInt32());
        Assert.AreEqual(1, json.GetProperty("userScheduleCount").GetInt32());
        Assert.IsTrue(json.GetProperty("schedules")[0].GetProperty("isSystemDefault").GetBoolean());
        Assert.IsFalse(json.GetProperty("schedules")[1].GetProperty("isSystemDefault").GetBoolean());
    }

    [TestMethod]
    public async Task L518_2_CreateSchedule_PreviewDryRunDuplicateBlocked_AndLiveBulkDeleteWithUtcAndRrule()
    {
        var existingSchedules = new List<Entity>();
        var traceRows = new List<Entity> { new("plugintracelog", Guid.NewGuid()), new("plugintracelog", Guid.NewGuid()) };
        BulkDeleteRequest? submittedBulkDelete = null;
        var createdJobId = Guid.NewGuid();

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return new EntityCollection([MakeSysAdminRole()]);
            if (q is QueryExpression qe && qe.EntityName == "asyncoperation") return new EntityCollection(existingSchedules);
            if (q is QueryExpression qe2 && qe2.EntityName == "plugintracelog") return new EntityCollection(traceRows);
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is BulkDeleteRequest bdr)
            {
                submittedBulkDelete = bdr;
                var resp = new BulkDeleteResponse();
                resp.Results["JobId"] = createdJobId;
                return resp;
            }
            throw new InvalidOperationException(req.RequestName);
        };

        var payloadObj = new JsonObject
        {
            ["older_than_days"] = 14,
            ["start_time"] = "2026-12-25T10:00:00",
            ["timezone"] = "Asia/Ho_Chi_Minh",
            ["recurrence"] = "daily",
            ["job_name"] = "Nightly Trace Cleanup"
        };

        // Default preview=true -> 0 writes, UTC normalized (+07:00 -> 03:00:00Z)
        var previewRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "create_schedule", "plugin_traces", McpPayload.From(payloadObj), null, CancellationToken.None);
        Assert.IsFalse(previewRes.IsError == true, previewRes.GetText());
        Assert.AreEqual("preview", Structured(previewRes).GetProperty("status").GetString());
        Assert.AreEqual("2026-12-25T03:00:00Z", Structured(previewRes).GetProperty("startTimeUtc").GetString());
        Assert.AreEqual(2, Structured(previewRes).GetProperty("estimatedCount").GetInt32());
        Assert.IsNull(submittedBulkDelete);

        // Dry-run with preview=false -> 0 writes
        var livePayloadObj = (JsonObject)payloadObj.DeepClone();
        livePayloadObj["preview"] = false;
        var dryRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake, dryRun: true), "create_schedule", "plugin_traces", McpPayload.From(livePayloadObj), null, CancellationToken.None);
        Assert.AreEqual("not_executed", Structured(dryRes).GetProperty("status").GetString());
        Assert.IsNull(submittedBulkDelete);

        // Duplicate active schedule -> blocked, 0 writes
        existingSchedules.Add(MakeAsyncOp(Guid.NewGuid(), "Nightly Trace Cleanup", 13, 1, 10, "FREQ=DAILY;INTERVAL=1;", isSystemManaged: false, primaryEntity: "plugintracelog"));
        var dupRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "create_schedule", "plugin_traces", McpPayload.From(livePayloadObj), AcceptConfirm("confirmCreateCleanupSchedule"), CancellationToken.None);
        Assert.AreEqual("duplicate_schedule", Structured(dupRes).GetProperty("status").GetString());
        Assert.IsFalse(Structured(dupRes).GetProperty("executed").GetBoolean());
        Assert.IsNull(submittedBulkDelete);

        // Remove duplicate -> live create submits BulkDeleteRequest with UTC StartDateTime + RecurrencePattern + OlderThanXDays
        existingSchedules.Clear();
        var liveRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "create_schedule", "plugin_traces", McpPayload.From(livePayloadObj), AcceptConfirm("confirmCreateCleanupSchedule"), CancellationToken.None);
        Assert.IsFalse(liveRes.IsError == true, liveRes.GetText());
        Assert.IsNotNull(submittedBulkDelete);
        Assert.AreEqual("Nightly Trace Cleanup", submittedBulkDelete!.JobName);
        Assert.AreEqual("FREQ=DAILY;INTERVAL=1;", submittedBulkDelete.RecurrencePattern);
        Assert.AreEqual(DateTimeKind.Utc, submittedBulkDelete.StartDateTime.Kind);
        Assert.AreEqual(new DateTime(2026, 12, 25, 3, 0, 0, DateTimeKind.Utc), submittedBulkDelete.StartDateTime);
        Assert.AreEqual(1, submittedBulkDelete.QuerySet.Length);
        Assert.AreEqual("plugintracelog", submittedBulkDelete.QuerySet[0].EntityName);
        Assert.IsTrue(submittedBulkDelete.QuerySet[0].Criteria.Conditions.Any(c =>
            c.AttributeName == "createdon" && c.Operator == ConditionOperator.OlderThanXDays && Equals(c.Values[0], 14)));
        Assert.AreEqual(createdJobId.ToString("D"), Structured(liveRes).GetProperty("jobId").GetString());
    }

    [TestMethod]
    public async Task L518_2_CancelSchedule_BlocksSystemDefault_AndCancelsUserSchedule()
    {
        var defaultId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var jobs = new Dictionary<Guid, Entity>
        {
            [defaultId] = MakeAsyncOp(defaultId, "Plug-in Trace Log Cleanup", 13, 1, 10, "FREQ=DAILY;INTERVAL=1;", isSystemManaged: true, primaryEntity: "plugintracelog"),
            [userId] = MakeAsyncOp(userId, "Custom Trace Cleanup", 13, 1, 10, "FREQ=WEEKLY;INTERVAL=1;", isSystemManaged: false, primaryEntity: "plugintracelog")
        };
        var writeCount = 0;

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return new EntityCollection([MakeSysAdminRole()]);
            if (q is QueryExpression qe && qe.EntityName == "asyncoperation")
            {
                var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "asyncoperationid");
                if (idCond != null && jobs.TryGetValue((Guid)idCond.Values[0], out var found))
                    return new EntityCollection([found]);
            }
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is UpdateRequest upd)
            {
                writeCount++;
                jobs[upd.Target.Id]["statecode"] = upd.Target["statecode"];
                jobs[upd.Target.Id]["statuscode"] = upd.Target["statuscode"];
                return new UpdateResponse();
            }
            throw new InvalidOperationException(req.RequestName);
        };

        // System default cleanup job -> protected, 0 writes
        var sysRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "cancel_schedule", defaultId.ToString(), McpPayload.From(null), AcceptConfirm("confirmCancelCleanupSchedule"), CancellationToken.None);
        Assert.AreEqual("system_default_protected", Structured(sysRes).GetProperty("status").GetString());
        Assert.IsFalse(Structured(sysRes).GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, writeCount);

        // User-selected schedule -> canceled via UpdateRequest (state=3, status=32)
        var userRes = await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "cancel_schedule", userId.ToString(), McpPayload.From(null), AcceptConfirm("confirmCancelCleanupSchedule"), CancellationToken.None);
        Assert.IsFalse(userRes.IsError == true, userRes.GetText());
        Assert.AreEqual(1, writeCount);
        Assert.AreEqual("canceled", Structured(userRes).GetProperty("status").GetString());
        Assert.AreEqual(3, Structured(userRes).GetProperty("after").GetProperty("stateCode").GetInt32());
        Assert.AreEqual(32, Structured(userRes).GetProperty("after").GetProperty("statusCode").GetInt32());
    }

    [TestMethod]
    public void AllowedPayloadKeys_IncludesCleanupScheduleAndJobControlKeys()
    {
        foreach (var key in new[] { "target_type", "older_than_days", "status_filter", "preview", "job_name", "start_time", "timezone", "recurrence", "max_records", "postpone_until" })
            CollectionAssert.Contains(OperationalLogsCleanup.AllowedPayloadKeys, key);
    }

    [TestMethod]
    public async Task AsyncOperationQueries_DoNotSelectNonExistentIsSystemManagedColumn()
    {
        var capturedColumns = new List<string>();
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return new EntityCollection([MakeSysAdminRole()]);
            if (q is QueryExpression qe && qe.EntityName == "asyncoperation")
                capturedColumns.AddRange(qe.ColumnSet.Columns);
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            throw new InvalidOperationException(req.RequestName);
        };

        await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "cancel_job", Guid.NewGuid().ToString("D"), McpPayload.From(null), AcceptConfirm("confirmCancelJob"), CancellationToken.None);
        await OperationalLogsCleanup.RunAsync(MakeBundle(fake), "list_schedules", null, McpPayload.From(null), null, CancellationToken.None);

        Assert.IsTrue(capturedColumns.Count > 0, "Expected at least one asyncoperation query.");
        Assert.IsFalse(
            capturedColumns.Any(c => string.Equals(c, "issystemmanaged", StringComparison.OrdinalIgnoreCase)),
            "asyncoperation queries must not select non-existent 'issystemmanaged' attribute (Dataverse 0x80041103).");
    }
}
