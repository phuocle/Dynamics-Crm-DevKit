#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Diagnostics;

[TestClass]
public sealed class WorkflowLogInspectorTests
{
    [TestMethod]
    public void Inspect_Steps_MultipleInstancesSameWorkflowAndStepName_FiltersToRequestedInstanceOnly()
    {
        var workflowId = Guid.NewGuid();
        var instance1 = Guid.NewGuid();
        var instance2 = Guid.NewGuid();
        var t0 = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);

        using var fake = new FakeSdkClient();
        var writes = TrackWrites(fake);
        XElement? workflowLogFetch = null;

        fake.OnRetrieveMultiple = query =>
        {
            var fetch = Parse(query);
            var entity = (string?)fetch.Element("entity")!.Attribute("name");
            if (entity == "workflow")
                return new EntityCollection([WorkflowEntity(workflowId, "Order Approval", category: 0)]);
            if (entity == "asyncoperation")
                return new EntityCollection([AsyncOpEntity(instance1, "Order Approval Run #1", operationType: 10, workflowId)]);

            workflowLogFetch = fetch;
            // Even if a stray row from instance2 were present, defensive filtering must exclude it.
            return new EntityCollection([
                LogRow(Guid.NewGuid(), instance1, "Send Notification", status: 3, t0.AddSeconds(5), t0.AddSeconds(7), errorCode: -2147220891, message: "SMTP timeout on I1"),
                LogRow(Guid.NewGuid(), instance1, "Validate Order", status: 2, t0, t0.AddSeconds(2)),
                LogRow(Guid.NewGuid(), instance2, "Send Notification", status: 2, t0.AddSeconds(1), t0.AddSeconds(2), message: "I2 should never appear")
            ]);
        };

        var options = McpPayload.From(new JsonObject
        {
            ["action"] = "steps",
            ["workflow_id"] = workflowId.ToString("D"),
            ["instance_id"] = instance1.ToString("D")
        });

        var result = WorkflowLogInspector.Inspect(fake.Client, null, null, null, 50, null, options, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual("steps", output.GetProperty("action").GetString());
        Assert.AreEqual(instance1.ToString("D"), output.GetProperty("instanceId").GetString());
        Assert.AreEqual(2, output.GetProperty("count").GetInt32());
        Assert.AreEqual(1, output.GetProperty("failedCount").GetInt32());
        Assert.AreEqual(1, output.GetProperty("distinctInstanceCount").GetInt32());

        var entries = output.GetProperty("entries");
        Assert.AreEqual("Validate Order", entries[0].GetProperty("stepName").GetString());
        Assert.AreEqual(2000L, entries[0].GetProperty("durationMs").GetInt64());
        Assert.AreEqual("Succeeded", entries[0].GetProperty("status").GetString());

        Assert.AreEqual("Send Notification", entries[1].GetProperty("stepName").GetString());
        Assert.AreEqual(2000L, entries[1].GetProperty("durationMs").GetInt64());
        Assert.AreEqual("Failed", entries[1].GetProperty("status").GetString());
        Assert.AreEqual(-2147220891, entries[1].GetProperty("errorCode").GetInt32());
        Assert.AreEqual("SMTP timeout on I1", entries[1].GetProperty("message").GetString());
        Assert.IsTrue(entries.EnumerateArray().All(e => e.GetProperty("instanceId").GetString() == instance1.ToString("D")));

        Assert.IsNotNull(workflowLogFetch);
        var instCond = workflowLogFetch!.Descendants("condition")
            .First(c => (string?)c.Attribute("attribute") == "asyncoperationid");
        Assert.AreEqual(instance1.ToString("D"), (string?)instCond.Attribute("value"));
        Assert.AreEqual(0, writes());
    }

    [TestMethod]
    public void Inspect_Steps_RedactsSensitiveTokensAndSecretsInErrorMessages()
    {
        var instanceId = Guid.NewGuid();
        var t0 = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        var secretMessage =
            "HTTP 401 failed. Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.secretpayload.sig123; " +
            "ClientSecret=SuperSecret99; Password=MyP@ssw0rd!; " +
            "Url=https://contoso.blob.core.windows.net/c/b?sv=2024&sig=abc123%3D; " +
            "Payload={\"api_key\": \"sk-live-secret-key\"}";

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var entity = (string?)Parse(query).Element("entity")!.Attribute("name");
            if (entity == "asyncoperation")
                return new EntityCollection([AsyncOpEntity(instanceId, "Call Webhook", operationType: 10)]);
            return new EntityCollection([
                LogRow(Guid.NewGuid(), instanceId, "Invoke External API", status: 3, t0, t0.AddMilliseconds(350), errorCode: 401, message: secretMessage)
            ]);
        };

        var options = McpPayload.From(new JsonObject { ["action"] = "steps", ["instance_id"] = instanceId.ToString("D") });
        var result = WorkflowLogInspector.Inspect(fake.Client, null, null, null, 50, null, options, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(1, output.GetProperty("redactedCount").GetInt32());
        var step = output.GetProperty("entries")[0];
        Assert.IsTrue(step.GetProperty("messageRedacted").GetBoolean());

        var serialized = output.GetRawText() + "\n" + result.GetText();
        Assert.IsFalse(serialized.Contains("eyJhbGciOiJIUzI1NiJ9", StringComparison.Ordinal));
        Assert.IsFalse(serialized.Contains("SuperSecret99", StringComparison.Ordinal));
        Assert.IsFalse(serialized.Contains("MyP@ssw0rd!", StringComparison.Ordinal));
        Assert.IsFalse(serialized.Contains("abc123%3D", StringComparison.Ordinal));
        Assert.IsFalse(serialized.Contains("sk-live-secret-key", StringComparison.Ordinal));

        var redactedMsg = step.GetProperty("message").GetString()!;
        StringAssert.Contains(redactedMsg, "[REDACTED]");
        StringAssert.Contains(redactedMsg, "HTTP 401 failed");
    }

    [TestMethod]
    public void Inspect_Steps_IdenticalTimestamps_ProducesDeterministicStableOrder()
    {
        var instanceId = Guid.NewGuid();
        var sameTime = new DateTime(2026, 5, 1, 14, 0, 0, DateTimeKind.Utc);
        var idA = new Guid("00000000-0000-0000-0000-000000000001");
        var idB = new Guid("00000000-0000-0000-0000-000000000002");
        var idC = new Guid("00000000-0000-0000-0000-000000000003");

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var entity = (string?)Parse(query).Element("entity")!.Attribute("name");
            if (entity == "asyncoperation")
                return new EntityCollection([AsyncOpEntity(instanceId, "Fast Workflow", operationType: 10)]);
            // Return deliberately unsorted rows with identical start/end timestamps
            return new EntityCollection([
                LogRow(idC, instanceId, "Step B", status: 2, sameTime, sameTime),
                LogRow(idB, instanceId, "Step A", status: 2, sameTime, sameTime),
                LogRow(idA, instanceId, "Step A", status: 2, sameTime, sameTime)
            ]);
        };

        var options = McpPayload.From(new JsonObject { ["action"] = "steps", ["instance_id"] = instanceId.ToString("D") });
        var result = WorkflowLogInspector.Inspect(fake.Client, null, null, null, 50, null, options, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var entries = result.StructuredContent!.Value.GetProperty("entries");
        Assert.AreEqual(3, entries.GetArrayLength());
        Assert.AreEqual(idA.ToString("D"), entries[0].GetProperty("workflowLogId").GetString());
        Assert.AreEqual(idB.ToString("D"), entries[1].GetProperty("workflowLogId").GetString());
        Assert.AreEqual(idC.ToString("D"), entries[2].GetProperty("workflowLogId").GetString());
    }

    [TestMethod]
    public void Inspect_Steps_PaginationWithCursor_DoesNotMixInstancesAndRejectsCrossInstanceCursor()
    {
        var instance1 = Guid.NewGuid();
        var instance2 = Guid.NewGuid();
        var cookie1 = "<cookie page=\"1\"><workflowlogid last=\"00000000-0000-0000-0000-000000000010\" /></cookie>";
        var t0 = new DateTime(2026, 5, 1, 15, 0, 0, DateTimeKind.Utc);
        var logQueries = new List<XElement>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var fetch = Parse(query);
            var entity = (string?)fetch.Element("entity")!.Attribute("name");
            if (entity == "asyncoperation")
            {
                var queriedId = (string?)fetch.Descendants("condition").First().Attribute("value");
                var guid = Guid.Parse(queriedId!);
                return new EntityCollection([AsyncOpEntity(guid, "Workflow Run", operationType: 10)]);
            }

            logQueries.Add(fetch);
            var page = (int?)fetch.Attribute("page") ?? 1;
            return page == 1
                ? new EntityCollection([LogRow(Guid.NewGuid(), instance1, "Step 1", status: 2, t0, t0.AddSeconds(1))])
                    { MoreRecords = true, PagingCookie = cookie1 }
                : new EntityCollection([LogRow(Guid.NewGuid(), instance1, "Step 2", status: 2, t0.AddSeconds(2), t0.AddSeconds(3))])
                    { MoreRecords = false };
        };

        // Page 1 for instance1
        var page1 = WorkflowLogInspector.Inspect(fake.Client, null, null, null, 1, null,
            McpPayload.From(new JsonObject { ["action"] = "steps", ["instance_id"] = instance1.ToString("D") }),
            CancellationToken.None);

        Assert.IsFalse(page1.IsError == true, page1.GetText());
        var p1Out = page1.StructuredContent!.Value;
        Assert.IsTrue(p1Out.GetProperty("hasMore").GetBoolean());
        var nextCursor = p1Out.GetProperty("nextCursor").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(nextCursor));

        // Attempting to reuse instance1's cursor for instance2 must fail before querying workflowlog
        var crossInstance = WorkflowLogInspector.Inspect(fake.Client, null, null, null, 1, null,
            McpPayload.From(new JsonObject
            {
                ["action"] = "steps",
                ["instance_id"] = instance2.ToString("D"),
                ["cursor"] = nextCursor
            }),
            CancellationToken.None);

        Assert.IsTrue(crossInstance.IsError == true);
        StringAssert.Contains(crossInstance.GetText(), "cannot be reused across different workflow instances");

        // Page 2 for instance1 succeeds cleanly
        var page2 = WorkflowLogInspector.Inspect(fake.Client, null, null, null, 1, null,
            McpPayload.From(new JsonObject
            {
                ["action"] = "steps",
                ["instance_id"] = instance1.ToString("D"),
                ["cursor"] = nextCursor
            }),
            CancellationToken.None);

        Assert.IsFalse(page2.IsError == true, page2.GetText());
        var p2Out = page2.StructuredContent!.Value;
        Assert.AreEqual(2, p2Out.GetProperty("page").GetInt32());
        Assert.IsFalse(p2Out.GetProperty("hasMore").GetBoolean());
        Assert.AreEqual("Step 2", p2Out.GetProperty("entries")[0].GetProperty("stepName").GetString());
        Assert.AreEqual(2, logQueries.Count);
        Assert.AreEqual(2, (int?)logQueries[1].Attribute("page"));
        Assert.AreEqual(cookie1, (string?)logQueries[1].Attribute("paging-cookie"));
    }

    [TestMethod]
    public void Inspect_List_EmptyLog_ReturnsZeroEntriesWithoutError()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        var result = WorkflowLogInspector.Inspect(fake.Client, null, null, 60, 50, null,
            McpPayload.From(new JsonObject { ["action"] = "list" }), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual("list", output.GetProperty("action").GetString());
        Assert.AreEqual(0, output.GetProperty("count").GetInt32());
        Assert.AreEqual(0, output.GetProperty("entries").GetArrayLength());
        Assert.IsFalse(output.GetProperty("hasMore").GetBoolean());
    }

    [TestMethod]
    public void Inspect_PermissionDenied_ReturnsAccessErrorDistinctFromEmptyLog()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => throw new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault
            {
                ErrorCode = unchecked((int)0x80040220),
                Message = "Principal user is missing prvReadWorkflowSession privilege."
            });

        var result = WorkflowLogInspector.Inspect(fake.Client, null, null, 60, 50, null,
            McpPayload.From(new JsonObject { ["action"] = "list" }), CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Permission denied");
        Assert.AreEqual("permission_denied", result.StructuredContent!.Value
            .GetProperty("details").GetProperty("errorKind").GetString());
    }

    [TestMethod]
    public void Inspect_RejectsCloudFlowAndNonWorkflowSystemJob()
    {
        var cloudFlowId = Guid.NewGuid();
        var pluginJobId = Guid.NewGuid();

        using (var fake = new FakeSdkClient())
        {
            fake.OnRetrieveMultiple = query =>
            {
                var entity = (string?)Parse(query).Element("entity")!.Attribute("name");
                if (entity == "workflow")
                    return new EntityCollection([WorkflowEntity(cloudFlowId, "My Cloud Flow", category: 5)]);
                throw new AssertFailedException("workflowlog should not be queried for a Cloud Flow.");
            };

            var cloudResult = WorkflowLogInspector.Inspect(fake.Client, null, null, null, 50, null,
                McpPayload.From(new JsonObject { ["action"] = "list", ["workflow_id"] = cloudFlowId.ToString("D") }),
                CancellationToken.None);

            Assert.IsTrue(cloudResult.IsError == true);
            StringAssert.Contains(cloudResult.GetText(), "Cloud Flow");
            Assert.AreEqual("cloud_flow_not_supported", cloudResult.StructuredContent!.Value
                .GetProperty("details").GetProperty("errorKind").GetString());
        }

        using (var fake = new FakeSdkClient())
        {
            fake.OnRetrieveMultiple = query =>
            {
                var entity = (string?)Parse(query).Element("entity")!.Attribute("name");
                if (entity == "asyncoperation")
                    return new EntityCollection([AsyncOpEntity(pluginJobId, "Async Plugin Step", operationType: 1)]);
                throw new AssertFailedException("workflowlog should not be queried for a non-workflow system job.");
            };

            var jobResult = WorkflowLogInspector.Inspect(fake.Client, null, null, null, 50, null,
                McpPayload.From(new JsonObject { ["action"] = "steps", ["instance_id"] = pluginJobId.ToString("D") }),
                CancellationToken.None);

            Assert.IsTrue(jobResult.IsError == true);
            StringAssert.Contains(jobResult.GetText(), "not a Classic Workflow instance");
            Assert.AreEqual("non_workflow_system_job", jobResult.StructuredContent!.Value
                .GetProperty("details").GetProperty("errorKind").GetString());
        }
    }

    [TestMethod]
    public void Inspect_Detail_ReturnsSingleLogEntryWithDurationAndRedactedMessage()
    {
        var logId = Guid.NewGuid();
        var instanceId = Guid.NewGuid();
        var t0 = new DateTime(2026, 5, 1, 16, 0, 0, DateTimeKind.Utc);

        using var fake = new FakeSdkClient();
        var writes = TrackWrites(fake);
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            LogRow(logId, instanceId, "Call Custom Action", status: 3, t0, t0.AddMilliseconds(1250),
                errorCode: -2147220970, message: "Failure with AccessToken=topsecret_xyz")
        ]);

        var result = WorkflowLogInspector.Inspect(fake.Client, logId.ToString("D"), null, null, null, null,
            McpPayload.From(new JsonObject { ["action"] = "detail" }), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual("detail", output.GetProperty("action").GetString());
        Assert.AreEqual(logId.ToString("D"), output.GetProperty("workflowLogId").GetString());
        var step = output.GetProperty("step");
        Assert.AreEqual("Call Custom Action", step.GetProperty("stepName").GetString());
        Assert.AreEqual(1250L, step.GetProperty("durationMs").GetInt64());
        Assert.IsTrue(step.GetProperty("messageRedacted").GetBoolean());
        Assert.IsFalse(step.GetProperty("message").GetString()!.Contains("topsecret_xyz", StringComparison.Ordinal));
        StringAssert.Contains(step.GetProperty("message").GetString()!, "[REDACTED]");
        Assert.AreEqual(0, writes());
    }

    private static Func<int> TrackWrites(FakeSdkClient fake)
    {
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;
        fake.OnDelete = (_, _) => writes++;
        return () => writes;
    }

    private static XElement Parse(QueryBase query) => XElement.Parse(((FetchExpression)query).Query);

    private static Entity WorkflowEntity(Guid id, string name, int category) =>
        new("workflow", id)
        {
            ["workflowid"] = id,
            ["name"] = name,
            ["category"] = new OptionSetValue(category),
            ["primaryentity"] = "account"
        };

    private static Entity AsyncOpEntity(Guid id, string name, int operationType, Guid? workflowId = null)
    {
        var e = new Entity("asyncoperation", id)
        {
            ["asyncoperationid"] = id,
            ["name"] = name,
            ["operationtype"] = new OptionSetValue(operationType)
        };
        if (workflowId.HasValue)
        {
            e["workflowactivationid"] = new EntityReference("workflow", workflowId.Value) { Name = name };
            e["wf.workflowid"] = new AliasedValue("workflow", "workflowid", workflowId.Value);
            e["wf.category"] = new AliasedValue("workflow", "category", new OptionSetValue(0));
            e["wf.name"] = new AliasedValue("workflow", "name", name);
        }
        return e;
    }

    private static Entity LogRow(
        Guid logId,
        Guid instanceId,
        string stepName,
        int status,
        DateTime startedOn,
        DateTime completedOn,
        int? errorCode = null,
        string? message = null)
    {
        var row = new Entity("workflowlog", logId)
        {
            ["workflowlogid"] = logId,
            ["asyncoperationid"] = new EntityReference("asyncoperation", instanceId) { Name = $"Run {instanceId:N}" },
            ["stepname"] = stepName,
            ["status"] = new OptionSetValue(status),
            ["startedon"] = startedOn,
            ["completedon"] = completedOn,
            ["createdon"] = startedOn,
            ["job.operationtype"] = new AliasedValue("asyncoperation", "operationtype", new OptionSetValue(10))
        };
        if (errorCode.HasValue)
            row["errorcode"] = errorCode.Value;
        if (message != null)
            row["message"] = message;
        return row;
    }
}
