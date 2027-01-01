#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Helper;

[TestClass]
[DoNotParallelize]
public class McpProgressReporterTests
{
    [TestMethod]
    public async Task None_IsDisabled_AndNoOps()
    {
        var reporter = McpProgressReporter.None;
        Assert.IsFalse(reporter.IsEnabled);

        await reporter.ReportAsync(1, 5, "step 1", force: true);
        reporter.Report(2, 5, "step 2", force: true);
        using var hb = reporter.StartHeartbeat("working", 1, 5, TimeSpan.FromMilliseconds(10));
        var sub = reporter.CreateSubScope(0, 50);
        await sub.ReportStepAsync(1, 2, "half");
        sub.ReportStep(2, 2, "done");
    }

    [TestMethod]
    public void Context_Begin_NullServerOrToken_UsesNoOpAndRestoresPrevious()
    {
        Assert.IsFalse(McpProgressContext.Current.IsEnabled);

        var received = new List<ProgressNotificationParams>();
        var active = new McpProgressReporter(
            (p, _) => { received.Add(p); return Task.CompletedTask; },
            new ProgressToken("tok-outer"),
            minIntervalMs: 0);

        using (McpProgressContext.Begin(active))
        {
            Assert.IsTrue(McpProgressContext.Current.IsEnabled);
            using (McpProgressContext.Begin(null, null))
            {
                Assert.IsFalse(McpProgressContext.Current.IsEnabled);
                McpProgressContext.Current.Report(1, 2, "ignored", force: true);
            }
            Assert.IsTrue(McpProgressContext.Current.IsEnabled);
            McpProgressContext.Current.Report(1, 2, "outer", force: true);
        }

        Assert.IsFalse(McpProgressContext.Current.IsEnabled);
        Assert.AreEqual(1, received.Count);
        Assert.AreEqual("outer", received[0].Progress.Message);
    }

    [TestMethod]
    public async Task Context_AsyncLocalIsolation_IsolatesConcurrentFlows()
    {
        var listA = new ConcurrentBag<string>();
        var listB = new ConcurrentBag<string>();

        var taskA = Task.Run(async () =>
        {
            var reporterA = new McpProgressReporter(
                (p, _) => { listA.Add($"{p.ProgressToken}:{p.Progress.Message}"); return Task.CompletedTask; },
                new ProgressToken("A"),
                minIntervalMs: 0);
            using var scope = McpProgressContext.Begin(reporterA);
            await McpProgressContext.Current.ReportAsync(1, 2, "a1", force: true);
            await Task.Delay(25);
            await McpProgressContext.Current.ReportAsync(2, 2, "a2", force: true);
        });

        var taskB = Task.Run(async () =>
        {
            var reporterB = new McpProgressReporter(
                (p, _) => { listB.Add($"{p.ProgressToken}:{p.Progress.Message}"); return Task.CompletedTask; },
                new ProgressToken("B"),
                minIntervalMs: 0);
            using var scope = McpProgressContext.Begin(reporterB);
            await McpProgressContext.Current.ReportAsync(1, 2, "b1", force: true);
            await Task.Delay(15);
            await McpProgressContext.Current.ReportAsync(2, 2, "b2", force: true);
        });

        await Task.WhenAll(taskA, taskB);

        CollectionAssert.AreEquivalent(new[] { "A:a1", "A:a2" }, listA.ToList());
        CollectionAssert.AreEquivalent(new[] { "B:b1", "B:b2" }, listB.ToList());
    }

    [TestMethod]
    public async Task ReportAsync_ThrottlesIntermediate_AllowsFirstForcedAndFinal()
    {
        long nowMs = 1000;
        var sent = new List<ProgressNotificationParams>();
        var reporter = new McpProgressReporter(
            (p, _) => { sent.Add(p); return Task.CompletedTask; },
            new ProgressToken("tok-1"),
            minIntervalMs: 500,
            clockMs: () => nowMs);

        await reporter.ReportAsync(1, 10, "first"); // sent (first)
        nowMs += 100;
        await reporter.ReportAsync(2, 10, "throttled"); // skipped
        nowMs += 100;
        await reporter.ReportAsync(3, 10, "forced", force: true); // sent (forced)
        nowMs += 200;
        await reporter.ReportAsync(4, 10, "throttled-2"); // skipped
        nowMs += 350; // 550ms since forced
        await reporter.ReportAsync(5, 10, "after-interval"); // sent
        nowMs += 50;
        await reporter.ReportAsync(10, 10, "final"); // sent (complete bypasses throttle)

        CollectionAssert.AreEqual(
            new[] { "first", "forced", "after-interval", "final" },
            sent.Select(s => s.Progress.Message).ToList());
    }

    [TestMethod]
    public async Task ReportAsync_MonotonicGuard_NeverRegressesDeterminateProgress()
    {
        var sent = new List<float>();
        var reporter = new McpProgressReporter(
            (p, _) => { sent.Add(p.Progress.Progress); return Task.CompletedTask; },
            new ProgressToken("tok-mono"),
            minIntervalMs: 0);

        await reporter.ReportAsync(50, 100, "half", force: true);
        await reporter.ReportAsync(30, 100, "out-of-order", force: true);
        await reporter.ReportAsync(120, 100, "over-clamped", force: true);

        CollectionAssert.AreEqual(new[] { 50f, 50f, 100f }, sent);
    }

    [TestMethod]
    public async Task ReportAsync_ParallelCalls_AreThreadSafeAndMonotonic()
    {
        var sent = new List<float>();
        var listLock = new object();
        var reporter = new McpProgressReporter(
            async (p, _) =>
            {
                await Task.Yield();
                lock (listLock) sent.Add(p.Progress.Progress);
            },
            new ProgressToken("tok-par"),
            minIntervalMs: 0);

        var tasks = Enumerable.Range(1, 16)
            .Select(i => Task.Run(() => reporter.ReportAsync(i, 16, $"item {i}", force: true)))
            .ToArray();
        await Task.WhenAll(tasks);

        Assert.AreEqual(16, sent.Count);
        for (var i = 1; i < sent.Count; i++)
            Assert.IsTrue(sent[i] >= sent[i - 1], $"Progress regressed at index {i}: {sent[i]} < {sent[i - 1]}");
    }

    [TestMethod]
    public async Task ReportAsync_AndReport_SwallowTransportExceptions()
    {
        var reporter = new McpProgressReporter(
            (_, _) => Task.FromException(new IOException("broken pipe")),
            new ProgressToken("tok-err"),
            minIntervalMs: 0);

        await reporter.ReportAsync(1, 2, "async", force: true);
        reporter.Report(2, 2, "sync", force: true);
    }

    [TestMethod]
    public async Task StartHeartbeat_EmitsUpdatesAndStopsOnDispose()
    {
        var messages = new ConcurrentQueue<string>();
        var reporter = new McpProgressReporter(
            (p, _) =>
            {
                messages.Enqueue(p.Progress.Message ?? "");
                return Task.CompletedTask;
            },
            new ProgressToken("tok-hb"),
            minIntervalMs: 0);

        using (reporter.StartHeartbeat("Importing solution", 25, 100, TimeSpan.FromMilliseconds(40)))
        {
            await Task.Delay(140);
        }

        var countAtDispose = messages.Count;
        Assert.IsTrue(countAtDispose >= 1, "Expected at least one heartbeat notification.");
        Assert.IsTrue(messages.All(m => m.Contains("Importing solution", StringComparison.Ordinal) && m.Contains("elapsed", StringComparison.Ordinal)));

        await Task.Delay(120);
        Assert.AreEqual(countAtDispose, messages.Count, "Heartbeat must not emit after Dispose.");
    }

    [TestMethod]
    public void SubScope_MapsStepsIntoSlice()
    {
        var sent = new List<(float progress, float? total, string? msg)>();
        var reporter = new McpProgressReporter(
            (p, _) =>
            {
                sent.Add((p.Progress.Progress, p.Progress.Total, p.Progress.Message));
                return Task.CompletedTask;
            },
            new ProgressToken("tok-sub"),
            minIntervalMs: 0);

        var sub = reporter.CreateSubScope(50, 95, 100);
        sub.ReportStep(0, 4, "s0", force: true);
        sub.ReportStep(2, 4, "s2", force: true);
        sub.ReportStep(4, 4, "s4", force: true);

        Assert.AreEqual(3, sent.Count);
        Assert.AreEqual(50f, sent[0].progress);
        Assert.AreEqual(100f, sent[0].total);
        Assert.AreEqual(72.5f, sent[1].progress);
        Assert.AreEqual(95f, sent[2].progress);
    }
}

[TestClass]
public class McpProgressSharedHelpersTests
{
    [TestMethod]
    public void MetadataOperationWaitHelper_WaitScaleZero_IsInstantAndEmitsNothing()
    {
        Assert.AreEqual(0, MetadataOperationWaitHelper.WaitScalePercent, "Test assembly initializer sets WaitScalePercent to 0.");
        var sent = new List<ProgressNotificationParams>();
        var reporter = new McpProgressReporter(
            (p, _) => { sent.Add(p); return Task.CompletedTask; },
            new ProgressToken("tok-wait-0"),
            minIntervalMs: 0);

        using (McpProgressContext.Begin(reporter))
        {
            MetadataOperationWaitHelper.WaitAfterMutation(20);
        }

        Assert.AreEqual(0, sent.Count);
    }

    [TestMethod]
    public void MetadataOperationWaitHelper_WaitWithProgress_EmitsProgressTicks()
    {
        var sent = new List<ProgressNotificationParams>();
        var reporter = new McpProgressReporter(
            (p, _) => { sent.Add(p); return Task.CompletedTask; },
            new ProgressToken("tok-wait-1"),
            minIntervalMs: 0);

        using (McpProgressContext.Begin(reporter))
        {
            MetadataOperationWaitHelper.WaitWithProgress(1, "Waiting for test propagation");
        }

        Assert.AreEqual(2, sent.Count);
        Assert.AreEqual(0f, sent[0].Progress.Progress);
        Assert.AreEqual(1f, sent[0].Progress.Total);
        Assert.AreEqual(1f, sent[1].Progress.Progress);
        StringAssert.Contains(sent[1].Progress.Message, "1/1s");
    }

    [TestMethod]
    public void MetadataRetryHelper_LockContention_ReportsRetryAttempt()
    {
        var sent = new List<ProgressNotificationParams>();
        var reporter = new McpProgressReporter(
            (p, _) => { sent.Add(p); return Task.CompletedTask; },
            new ProgressToken("tok-retry"),
            minIntervalMs: 0);

        var attempts = 0;
        using (McpProgressContext.Begin(reporter))
        {
            var ok = MetadataRetryHelper.RetryOnLockContention(() =>
            {
                attempts++;
                if (attempts < 2)
                    throw new InvalidOperationException("Another metadata operation is running (lock)");
            }, "create column new_code");
            Assert.IsTrue(ok);
        }

        Assert.AreEqual(2, attempts);
        Assert.AreEqual(1, sent.Count);
        StringAssert.Contains(sent[0].Progress.Message, "Lock contention on 'create column new_code'");
        StringAssert.Contains(sent[0].Progress.Message, "attempt 2/5");
    }

    [TestMethod]
    public void PublishHelper_ReportsPublishLifecycle_AndSkipsWhenMutationsBlocked()
    {
        var fakeOrg = new StubOrgService();

        var blockedSent = new List<ProgressNotificationParams>();
        var blockedReporter = new McpProgressReporter(
            (p, _) => { blockedSent.Add(p); return Task.CompletedTask; },
            new ProgressToken("tok-dry"),
            minIntervalMs: 0);

        using (McpProgressContext.Begin(blockedReporter))
        {
            var blockedResult = PublishHelper.PublishEntity(new McpExecutionContext(mutationsBlocked: true), fakeOrg, "account");
            Assert.IsFalse(blockedResult);
        }
        Assert.AreEqual(0, blockedSent.Count, "DryRun / MutationsBlocked must not emit progress notifications.");
        Assert.AreEqual(0, fakeOrg.ExecuteCount);

        var liveSent = new List<ProgressNotificationParams>();
        var liveReporter = new McpProgressReporter(
            (p, _) => { liveSent.Add(p); return Task.CompletedTask; },
            new ProgressToken("tok-live"),
            minIntervalMs: 0);

        using (McpProgressContext.Begin(liveReporter))
        {
            var ok = PublishHelper.PublishEntity(new McpExecutionContext(mutationsBlocked: false), fakeOrg, "account", waitSeconds: 5);
            Assert.IsTrue(ok);
        }

        Assert.AreEqual(1, fakeOrg.ExecuteCount);
        Assert.IsTrue(liveSent.Count >= 2);
        Assert.AreEqual(10f, liveSent[0].Progress.Progress);
        StringAssert.Contains(liveSent[0].Progress.Message, "Publishing table 'account'");
        Assert.AreEqual(100f, liveSent[^1].Progress.Progress);
        StringAssert.Contains(liveSent[^1].Progress.Message, "Published table 'account'");
    }

    private sealed class StubOrgService : IOrganizationService
    {
        public int ExecuteCount { get; private set; }
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveEntityRequest read) return TestMetadata.PublishedTable(read);
            ExecuteCount++;
            return new PublishXmlResponse();
        }
        public Guid Create(Entity entity) => throw new NotImplementedException();
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotImplementedException();
        public void Update(Entity entity) => throw new NotImplementedException();
        public void Delete(string entityName, Guid id) => throw new NotImplementedException();
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
        public EntityCollection RetrieveMultiple(QueryBase query) => throw new NotImplementedException();
    }
}
