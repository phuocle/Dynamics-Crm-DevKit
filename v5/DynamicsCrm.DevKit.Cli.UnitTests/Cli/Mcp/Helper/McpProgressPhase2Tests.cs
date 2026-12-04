#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;

[TestClass]
public class McpProgressPhase2Tests
{
    [TestMethod]
    public async Task BulkRecordDelete_EmitsProgressOnlyAfterConfirmation()
    {
        using var fake = new FakeSdkClient();
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var id3 = Guid.NewGuid();
        var meta = MakeEntityMeta("account", "accountid", "name", optimisticConcurrency: true);

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            ExecuteTransactionRequest => new ExecuteTransactionResponse { Results = { ["Responses"] = new OrganizationResponseCollection() } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(
        [
            new Entity("account", id1) { ["name"] = "A1", ["versionnumber"] = 10L, RowVersion = "10" },
            new Entity("account", id2) { ["name"] = "A2", ["versionnumber"] = 11L, RowVersion = "11" },
            new Entity("account", id3) { ["name"] = "A3", ["versionnumber"] = 12L, RowVersion = "12" }
        ]);

        var idsElem = JsonSerializer.Deserialize<JsonElement>($"[\"{id1:D}\",\"{id2:D}\",\"{id3:D}\"]");
        var previewTrue = JsonSerializer.Deserialize<JsonElement>("true");
        var previewFalse = JsonSerializer.Deserialize<JsonElement>("false");

        // 1. Preview -> 0 notifications
        var previewSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(previewSent, "bd-prev")))
        {
            var res = await BulkRecordDelete.RunAsync(CreateBundle(fake), "account", idsElem, null, previewTrue, null, CancellationToken.None, batchSize: 2, maxParallelism: 1);
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(0, previewSent.Count);

        // 2. Declined -> 0 notifications
        var declinedSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(declinedSent, "bd-dec")))
        {
            var res = await BulkRecordDelete.RunAsync(CreateBundle(fake), "account", idsElem, null, previewFalse,
                (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }), CancellationToken.None, batchSize: 2, maxParallelism: 1);
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(0, declinedSent.Count);

        // 3. Accepted -> 2 batches (0/2 -> 1/2 -> 2/2)
        var liveSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(liveSent, "bd-live")))
        {
            var res = await BulkRecordDelete.RunAsync(CreateBundle(fake), "account", idsElem, null, previewFalse,
                (_, _) => Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        ["confirmDelete"] = JsonSerializer.Deserialize<JsonElement>("true")
                    }
                }),
                CancellationToken.None, batchSize: 2, maxParallelism: 1);
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(3, liveSent.Count);
        CollectionAssert.AreEqual(new[] { 0f, 1f, 2f }, liveSent.Select(p => p.Progress.Progress).ToList());
        Assert.IsTrue(liveSent.All(p => p.Progress.Total == 2f));
    }

    [TestMethod]
    public void HealthCheckInspector_EmitsProgressAcrossChecksAndActiveLayers()
    {
        using var fake = new FakeSdkClient();
        var solId = Guid.NewGuid();
        var comp1 = Guid.NewGuid();
        var comp2 = Guid.NewGuid();

        fake.OnExecute = _ => new RetrieveMissingDependenciesResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe)
            {
                return qe.EntityName switch
                {
                    "solution" => new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "DemoSol", ["ismanaged"] = false }]),
                    "solutioncomponent" => new EntityCollection(
                    [
                        new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(1), ["objectid"] = comp1 },
                        new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(1), ["objectid"] = comp2 }
                    ]),
                    "msdyn_componentlayer" => new EntityCollection([new Entity("msdyn_componentlayer", Guid.NewGuid()) { ["msdyn_solutionname"] = "Active" }]),
                    _ => new EntityCollection()
                };
            }
            return new EntityCollection();
        };

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "hc-1")))
        {
            var res = HealthCheckInspector.Inspect(
                fake.Client,
                McpPayload.From(new JsonObject { ["solution_name"] = "DemoSol" }),
                CancellationToken.None);
            Assert.IsFalse(res.IsError == true);
        }

        Assert.IsTrue(sent.Count >= 6, $"Expected >= 6 progress notifications, got {sent.Count}.");
        Assert.AreEqual(100f, sent[^1].Progress.Progress);
        Assert.IsTrue(sent.Any(p => (p.Progress.Message ?? "").Contains("active layers", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void ImpactAnalysisTool_Emits8StepScanProgress()
    {
        using var fake = new FakeSdkClient();
        var meta = MakeEntityMeta("account", "accountid", "name", optimisticConcurrency: true);

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { meta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "imp-8")))
        {
            var res = ImpactAnalysisTool.Inspect(CreateBundle(fake), "account", null, McpPayload.From(null), CancellationToken.None);
            Assert.IsFalse(res.IsError == true);
        }

        Assert.AreEqual(8, sent.Count);
        CollectionAssert.AreEqual(new[] { 1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f }, sent.Select(p => p.Progress.Progress).ToList());
        Assert.IsTrue(sent.All(p => p.Progress.Total == 8f));
    }

    [TestMethod]
    public async Task CrossEnvDiffTool_SolutionScope_EmitsProgressAcrossTwoOrgsAndActiveLayers()
    {
        using var srcFake = new FakeSdkClient();
        using var dstFake = new FakeSdkClient();
        var srcSolId = Guid.NewGuid();
        var dstSolId = Guid.NewGuid();
        var compId = Guid.NewGuid();

        srcFake.OnRetrieveMultiple = q => q is QueryExpression qe
            ? qe.EntityName switch
            {
                "solution" => new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "DemoSol", ["version"] = "1.0.0.0", ["ismanaged"] = false }]),
                "solutioncomponent" => new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(1), ["objectid"] = compId }]),
                _ => new EntityCollection()
            }
            : new EntityCollection();

        dstFake.OnRetrieveMultiple = q => q is QueryExpression qe
            ? qe.EntityName switch
            {
                "solution" => new EntityCollection([new Entity("solution", dstSolId) { ["uniquename"] = "DemoSol", ["version"] = "1.0.0.0", ["ismanaged"] = true }]),
                "solutioncomponent" => new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(1), ["objectid"] = compId }]),
                "msdyn_componentlayer" => new EntityCollection([new Entity("msdyn_componentlayer", Guid.NewGuid()) { ["msdyn_solutionname"] = "Active" }]),
                _ => new EntityCollection()
            }
            : new EntityCollection();

        var resolver = new MultiResolver(
            CreateBundle(srcFake, envId: "1"),
            CreateBundle(dstFake, envId: "2"));

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "diff-1")))
        {
            var res = await CrossEnvDiffTool.InspectAsync(
                resolver, "1", "DemoSol",
                McpPayload.From(new JsonObject { ["compare_env"] = "2", ["scope"] = "solution", ["include_active_layers"] = true }),
                CancellationToken.None);
            Assert.IsFalse(res.IsError == true);
        }

        Assert.IsTrue(sent.Count >= 5, $"Expected >= 5 progress notifications, got {sent.Count}.");
        Assert.AreEqual(100f, sent[^1].Progress.Progress);
        Assert.IsTrue(sent.Any(p => (p.Progress.Message ?? "").Contains("active layers", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void ManageDeletedRecordsTool_MultiRestore_EmitsProgress()
    {
        using var fake = new FakeSdkClient();
        var meta = MakeEntityMeta("account", "accountid", "name", optimisticConcurrency: true);
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { meta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "del-res")))
        {
            var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null);
            var res = tool.manage_deleted_records(
                action: "restore",
                entity_name: "account",
                record_ids: [Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D")],
                name_prefix: "");
            Assert.IsFalse(res.IsError == true);
        }

        Assert.AreEqual(3, sent.Count);
        CollectionAssert.AreEqual(new[] { 0f, 1f, 2f }, sent.Select(p => p.Progress.Progress).ToList());
        Assert.IsTrue(sent.All(p => p.Progress.Total == 2f));
    }

    private static McpProgressReporter CreateReporter(List<ProgressNotificationParams> sink, string token) =>
        new((p, _) => { sink.Add(p); return Task.CompletedTask; }, new ProgressToken(token), minIntervalMs: 0);

    private static EntityMetadata MakeEntityMeta(string logicalName, string primaryId, string primaryName, bool optimisticConcurrency)
    {
        var meta = new EntityMetadata { LogicalName = logicalName, SchemaName = logicalName, MetadataId = Guid.NewGuid() };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(meta, primaryId);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(meta, primaryName);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(meta, optimisticConcurrency);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, Array.Empty<AttributeMetadata>());
        return meta;
    }

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false, string envId = "default") =>
        new(envId, fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://wu01-test.example.invalid");
        public string ConnectedOrgFriendlyName => "WU01 Test";
        public string ConnectedOrgUniqueName => "wu01test";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }

    private sealed class MultiResolver(ConnectionBundle first, ConnectionBundle second) : IMcpConnectionResolver
    {
        public string StartupEnvId => first.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) =>
            Task.FromResult(string.Equals(env, second.EnvId, StringComparison.OrdinalIgnoreCase) ? second : first);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
