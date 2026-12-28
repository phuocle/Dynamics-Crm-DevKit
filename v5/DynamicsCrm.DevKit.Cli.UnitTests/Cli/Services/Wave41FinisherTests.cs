#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave41FinisherTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void RetentionPolicy_TryNormalizeRecurrence_CoversAllFormatsAndErrors()
    {
        var mi = typeof(RetentionPolicyOperations).GetMethod("TryNormalizeRecurrence", BindingFlags.Static | BindingFlags.NonPublic)!;

        // > 500 chars
        object?[] argsLong = [new string('a', 501), null, null];
        Assert.IsFalse((bool)mi.Invoke(null, argsLong)!);

        // Known frequency
        object?[] argsDaily = ["daily", null, null];
        Assert.IsTrue((bool)mi.Invoke(null, argsDaily)!);
        Assert.AreEqual("Daily", argsDaily[1]);

        // Valid JSON object
        object?[] argsJsonOk = ["""{"type":"Daily","interval":1}""", null, null];
        Assert.IsTrue((bool)mi.Invoke(null, argsJsonOk)!);

        // JSON array (rejected)
        object?[] argsJsonArr = ["[1,2,3]", null, null];
        Assert.IsFalse((bool)mi.Invoke(null, argsJsonArr)!);

        // Invalid JSON
        object?[] argsJsonBad = ["{broken", null, null];
        Assert.IsFalse((bool)mi.Invoke(null, argsJsonBad)!);

        // FREQ= rule
        object?[] argsFreq = ["FREQ=WEEKLY;INTERVAL=2", null, null];
        Assert.IsTrue((bool)mi.Invoke(null, argsFreq)!);

        // Unsupported
        object?[] argsBad = ["every_full_moon", null, null];
        Assert.IsFalse((bool)mi.Invoke(null, argsBad)!);
    }

    [TestMethod]
    public void QueueOperations_TryResolveQueue_CoversGuidNameNotFoundAndAmbiguous()
    {
        var mi = typeof(QueueOperations).GetMethod("TryResolveQueue", BindingFlags.Static | BindingFlags.NonPublic)!;
        var qid = Guid.NewGuid();
        var mode = "found";

        var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => mode == "missing" ? null! : new Entity("queue", id) { ["name"] = "Support" };
        fake.OnRetrieveMultiple = _ => mode switch
        {
            "missing" => new EntityCollection(),
            "ambiguous" => new EntityCollection(new List<Entity>
            {
                new("queue", qid) { ["name"] = "Support" },
                new("queue", Guid.NewGuid()) { ["name"] = "Support" }
            }),
            _ => new EntityCollection(new List<Entity> { new("queue", qid) { ["name"] = "Support" } })
        };

        // GUID found / not found
        object?[] a1 = [fake.Client, qid.ToString("D"), P("""{}"""), null, null];
        Assert.IsTrue((bool)mi.Invoke(null, a1)!);

        mode = "missing";
        object?[] a2 = [fake.Client, qid.ToString("D"), P("""{}"""), null, null];
        Assert.IsFalse((bool)mi.Invoke(null, a2)!);

        // Name not found / ambiguous / found
        object?[] a3 = [fake.Client, "Support", P("""{}"""), null, null];
        Assert.IsFalse((bool)mi.Invoke(null, a3)!);

        mode = "ambiguous";
        object?[] a4 = [fake.Client, "Support", P("""{}"""), null, null];
        Assert.IsFalse((bool)mi.Invoke(null, a4)!);

        mode = "found";
        object?[] a5 = [fake.Client, "Support", P("""{}"""), null, null];
        Assert.IsTrue((bool)mi.Invoke(null, a5)!);
    }

    [TestMethod]
    public async Task HierarchyOperations_AssignPosition_CoversNotFoundNoChangesDryRunAndClear()
    {
        var userId = Guid.NewGuid();
        var posId = Guid.NewGuid();
        var otherPosId = Guid.NewGuid();
        var posMissing = false;

        var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "systemuser")
                return new Entity("systemuser", id)
                {
                    ["fullname"] = "Alice Smith",
                    ["positionid"] = new EntityReference("position", posId),
                    ["parentsystemuserid"] = new EntityReference("systemuser", Guid.NewGuid())
                };
            if (entityName == "position")
                return posMissing ? null! : new Entity("position", id) { ["name"] = "VP Sales" };
            return null!;
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "systemuser")
                return new EntityCollection(new List<Entity>
                {
                    new("systemuser", userId)
                    {
                        ["fullname"] = "Alice Smith",
                        ["positionid"] = new EntityReference("position", posId),
                        ["parentsystemuserid"] = new EntityReference("systemuser", Guid.NewGuid())
                    }
                });
            if (qe.EntityName == "position")
                return posMissing
                    ? new EntityCollection()
                    : new EntityCollection(new List<Entity> { new("position", otherPosId) { ["name"] = "VP Sales" } });
            return new EntityCollection();
        };

        var dry = MakeBundle(fake, dryRun: true);

        // No changes (same position)
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "assign_position", userId.ToString("D"),
            P($$"""{"position_id":"{{posId:D}}"}"""), null, CancellationToken.None));

        // Dry-run assign new position
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "assign_position", userId.ToString("D"),
            P($$"""{"position_id":"{{otherPosId:D}}"}"""), null, CancellationToken.None));

        // Dry-run clear position
        Assert.IsNotNull(await HierarchyOperations.RunAsync(dry, "assign_position", userId.ToString("D"),
            P("""{"clear":true}"""), null, CancellationToken.None));

        // Position not found
        posMissing = true;
        Assert.IsTrue((await HierarchyOperations.RunAsync(dry, "assign_position", userId.ToString("D"),
            P($$"""{"position_id":"{{otherPosId:D}}"}"""), null, CancellationToken.None)).IsError == true);
    }

    [TestMethod]
    public async Task SystemJobControl_CancelAndCreateSchedule_CoverDryRunAndExecute()
    {
        var schedId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        var readCount = 0;

        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
            UpdateRequest => new UpdateResponse(),
            BulkDeleteRequest => new BulkDeleteResponse { Results = { ["JobId"] = Guid.NewGuid() } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieve = (_, id, _) =>
        {
            readCount++;
            return new Entity("asyncoperation", id)
            {
                ["asyncoperationid"] = id,
                ["name"] = "Custom Trace Cleanup",
                ["operationtype"] = new OptionSetValue(13),
                ["statecode"] = new OptionSetValue(readCount > 1 ? 3 : 1),
                ["statuscode"] = new OptionSetValue(readCount > 1 ? 32 : 10),
                ["recurrencepattern"] = "FREQ=DAILY;INTERVAL=1",
                ["createdon"] = DateTime.UtcNow
            };
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            var qe = (QueryExpression)q;
            if (qe.EntityName == "asyncoperation")
                return new EntityCollection(new List<Entity>
                {
                    new("asyncoperation", schedId)
                    {
                        ["asyncoperationid"] = schedId,
                        ["name"] = "Custom Trace Cleanup",
                        ["operationtype"] = new OptionSetValue(13),
                        ["statecode"] = new OptionSetValue(1),
                        ["statuscode"] = new OptionSetValue(10),
                        ["recurrencepattern"] = "FREQ=DAILY;INTERVAL=1",
                        ["createdon"] = DateTime.UtcNow
                    }
                });
            if (qe.EntityName == "plugintracelog")
                return new EntityCollection(new List<Entity> { new("plugintracelog", Guid.NewGuid()) });
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var dry = MakeBundle(fake, dryRun: true);

        // Cancel schedule dry-run + execute
        Assert.IsNotNull(await SystemJobControlOperations.CancelCleanupScheduleAsync(dry, schedId.ToString("D"), null, CancellationToken.None));
        readCount = 0;
        Assert.IsNotNull(await SystemJobControlOperations.CancelCleanupScheduleAsync(bundle, schedId.ToString("D"), null, CancellationToken.None));

        // Create schedule execute
        Assert.IsNotNull(await SystemJobControlOperations.CreateCleanupScheduleAsync(bundle, "plugintracelog",
            P("""{"job_name":"My Cleanup","older_than_days":30,"recurrence_pattern":"FREQ=DAILY;INTERVAL=1"}"""),
            null, CancellationToken.None));
    }
}
