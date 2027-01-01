#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave32PureBlocksTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void SolutionHistoryInspector_ImportLog_MissingImportJobFallsBackToAsyncOp()
    {
        var fake = new FakeSdkClient();
        var jobId = Guid.NewGuid();
        var asyncId = Guid.NewGuid();
        fake.OnRetrieve = (en, id, _) => en == "asyncoperation"
            ? new Entity("asyncoperation", id)
            {
                ["name"] = "Solution Import",
                ["statecode"] = new OptionSetValue(3),
                ["statuscode"] = new OptionSetValue(30)
            }
            : throw new InvalidOperationException("not found");
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "importjob") return new EntityCollection();
            if (qe.EntityName == "asyncoperation")
                return new EntityCollection(new List<Entity>
                {
                    new("asyncoperation", asyncId)
                    {
                        ["name"] = "Solution Import",
                        ["statecode"] = new OptionSetValue(3),
                        ["statuscode"] = new OptionSetValue(30)
                    }
                });
            return new EntityCollection();
        };

        var r1 = SolutionHistoryInspector.Inspect(fake.Client, null, null,
            P($$"""{"action":"import_log","import_job_id":"{{jobId:D}}","async_operation_id":"{{asyncId:D}}"}"""));
        Assert.IsFalse(r1.IsError == true);

        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnRetrieve = (_, _, _) => throw new InvalidOperationException("not found");
        var r2 = SolutionHistoryInspector.Inspect(fake.Client, null, null,
            P($$"""{"action":"import_log","import_job_id":"{{jobId:D}}","async_operation_id":"{{asyncId:D}}"}"""));
        Assert.IsTrue(r2.IsError == true);
    }

    [TestMethod]
    public async Task Currency_TryParsePrecision_CoversAllJsonTypes()
    {
        var fake = new FakeSdkClient();
        var baseId = Guid.NewGuid();
        fake.OnRetrieveMultiple = q => ((QueryExpression)q).EntityName == "organization"
            ? new EntityCollection(new List<Entity> { new("organization") { ["basecurrencyid"] = new EntityReference("transactioncurrency", baseId) } })
            : new EntityCollection();
        var dry = MakeBundle(fake, dryRun: true);

        string[] precisions =
        [
            """{"iso_code":"JPY","name":"Yen","symbol":"¥","precision":0,"exchange_rate":150}""",
            """{"iso_code":"JPY","name":"Yen","symbol":"¥","precision":2,"exchange_rate":150}""",
            """{"iso_code":"JPY","name":"Yen","symbol":"¥","precision":"3","exchange_rate":150}""",
            """{"iso_code":"JPY","name":"Yen","symbol":"¥","precision":"bad","exchange_rate":150}""",
            """{"iso_code":"JPY","name":"Yen","symbol":"¥","precision":9999999999,"exchange_rate":150}""",
            """{"iso_code":"JPY","name":"Yen","symbol":"¥","precision":true,"exchange_rate":150}""",
            """{"iso_code":"JPY","name":"Yen","symbol":"¥","precision":null,"exchange_rate":150}""",
            """{"iso_code":"JPY","name":"Yen","symbol":"¥","precision":-1,"exchange_rate":150}""",
            """{"iso_code":"JPY","name":"Yen","symbol":"¥","precision":5,"exchange_rate":150}"""
        ];
        foreach (var p in precisions)
            Assert.IsNotNull(await CurrencyOperations.RunAsync(dry, "create", null, P(p), null, CancellationToken.None));
    }

    [TestMethod]
    public async Task FieldSecurityDelete_Undo_DryRunWithLegacyBackup()
    {
        var ws = Path.Combine(Path.GetTempPath(), "devkit-fsp-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        try
        {
            var bakPath = Path.Combine(ws, "fsp-backup.json");
            await File.WriteAllTextAsync(bakPath, $$"""
                {
                    "schemaVersion": 2,
                    "tool": "manage_admin",
                    "resource": "field_security_profile",
                    "action": "delete",
                    "data": {
                        "profileId": "{{Guid.NewGuid():D}}",
                        "name": "Legacy FSP",
                        "description": "Old profile",
                        "permissions": [
                            { "entityName": "account", "attributeName": "revenue", "canRead": 4, "canCreate": 0, "canUpdate": 0 }
                        ],
                        "users": ["{{Guid.NewGuid():D}}"],
                        "teams": []
                    }
                }
                """);
            var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = _ => new EntityCollection();
            var res = await FieldSecurityDelete.UndoAsync(MakeBundle(fake, dryRun: true), bakPath, () => Task.FromResult<string?>(ws), CancellationToken.None);
            Assert.IsNotNull(res);
        }
        finally
        {
            try { Directory.Delete(ws, true); } catch { }
        }
    }

    private sealed class ThrowingFlowClient(Exception ex) : ICloudFlowManagementClient
    {
        public Task<CloudFlowTriggerResponse> TriggerFlowAsync(CloudFlowTriggerRequest request, CancellationToken ct) => Task.FromException<CloudFlowTriggerResponse>(ex);
        public Task<CloudFlowResubmitResponse> ResubmitRunAsync(CloudFlowResubmitRequest request, CancellationToken ct) => Task.FromException<CloudFlowResubmitResponse>(ex);
        public Task<CloudFlowCancelResponse> CancelRunAsync(CloudFlowCancelRequest request, CancellationToken ct) => Task.FromException<CloudFlowCancelResponse>(ex);
        public Task<CloudFlowActionIoResponse> GetActionIoAsync(CloudFlowActionIoRequest request, CancellationToken ct) => Task.FromException<CloudFlowActionIoResponse>(ex);
    }

    [TestMethod]
    public async Task CloudFlowRunControl_Run_CoversTimeoutAndFailure()
    {
        var flowId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("workflow", id)
        {
            ["name"] = "Manual Flow",
            ["category"] = new OptionSetValue(5),
            ["type"] = new OptionSetValue(1),
            ["statecode"] = new OptionSetValue(1),
            ["statuscode"] = new OptionSetValue(2),
            ["clientdata"] = """{"properties":{"definition":{"triggers":{"manual":{"type":"Request","kind":"Button"}}}}}"""
        };
        var bundle = MakeBundle(fake);

        Assert.IsTrue((await CloudFlowRunControlOperations.RunControlAsync(bundle, "run", flowId.ToString("D"),
            P("""{}"""), null, new ThrowingFlowClient(new TimeoutException("timed out")), CancellationToken.None)).IsError == true);
        Assert.IsTrue((await CloudFlowRunControlOperations.RunControlAsync(bundle, "run", flowId.ToString("D"),
            P("""{}"""), null, new ThrowingFlowClient(new InvalidOperationException("bad gateway")), CancellationToken.None)).IsError == true);
    }
}
