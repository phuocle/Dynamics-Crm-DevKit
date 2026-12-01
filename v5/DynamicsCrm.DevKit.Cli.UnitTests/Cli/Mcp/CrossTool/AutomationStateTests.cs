#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class AutomationStateTests
{
    [TestMethod]
    [DataRow("flow", 5)]
    [DataRow("workflow", 0)]
    [DataRow("business_rule", 2)]
    [DataRow("bpf", 4)]
    public async Task ActivateAndDeactivateRequireConcurrencyAndVerifyBothFields(string resource, int category)
    {
        using var probe = new Probe { Category = category, RowVersion = null, VersionNumber = 42 };

        var on = Result(await probe.Call(resource, "activate", false), "updated");
        Assert.AreEqual(resource, on.GetProperty("resource").GetString());
        Assert.AreEqual("sandbox", on.GetProperty("env").GetString());
        Assert.AreEqual(probe.Id, on.GetProperty("id").GetGuid());
        Assert.AreEqual("draft", on.GetProperty("previousState").GetString());
        Assert.AreEqual("active", on.GetProperty("currentState").GetString());
        Assert.AreEqual(2, on.GetProperty("currentStatusCode").GetInt32());
        Assert.IsTrue(on.GetProperty("isManaged").GetBoolean());

        Result(await probe.Call(resource, "activate", false), "no_changes");
        Assert.HasCount(1, probe.Writes);

        var off = Result(await probe.Call(resource, "deactivate", false), "updated");
        Assert.AreEqual("active", off.GetProperty("previousState").GetString());
        Assert.AreEqual("draft", off.GetProperty("currentState").GetString());
        Assert.AreEqual(1, off.GetProperty("currentStatusCode").GetInt32());
        Assert.HasCount(2, probe.Writes);
        Assert.AreEqual(5, probe.Reads);
        foreach (var write in probe.Writes)
        {
            Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, write.ConcurrencyBehavior);
            Assert.AreEqual("workflow", write.Target.LogicalName);
            Assert.AreEqual(probe.Id, write.Target.Id);
            CollectionAssert.AreEquivalent(new[] { "statecode", "statuscode" }, new List<string>(write.Target.Attributes.Keys));
        }
        Assert.AreEqual("42", probe.Writes[0].Target.RowVersion);
        Assert.AreEqual("43", probe.Writes[1].Target.RowVersion);
    }

    [TestMethod]
    [DataRow(false, null)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public async Task DryRunShowsStateAndStatusWithoutWrites(bool serverDryRun, bool? dryRun)
    {
        using var probe = new Probe(serverDryRun) { State = 1, Status = 2 };
        var preview = Result(await probe.Call(" FLOW ", " DEACTIVATE ", dryRun), "not_executed");
        Assert.AreEqual("draft", preview.GetProperty("requestedState").GetString());
        Assert.AreEqual(1, preview.GetProperty("requestedStatusCode").GetInt32());
        Assert.AreEqual("active", preview.GetProperty("currentState").GetString());
        Assert.AreEqual(2, preview.GetProperty("currentStatusCode").GetInt32());
        Assert.HasCount(0, probe.Writes);
        Assert.AreEqual(1, probe.Reads);
    }

    [TestMethod]
    [DataRow("flow", 0, 1)]
    [DataRow("workflow", 3, 1)]
    [DataRow("flow", 5, 2)]
    [DataRow("bpf", 4, 3)]
    public async Task RejectsWrongCategoryAndNonDefinitions(string resource, int category, int type)
    {
        using var probe = new Probe { Category = category, Type = type };
        var result = await probe.Call(resource, "activate", false);
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.StructuredContent!.Value.GetProperty("error").GetString(),
            type == 1 ? "requires category" : "must be a definition");
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow(2, 3, "blocked_suspended")]
    [DataRow(0, 2, "unexpected_state")]
    [DataRow(7, 5, "unexpected_state")]
    public async Task SuspendedAndUnexpectedStatesArePreserved(int state, int status, string error)
    {
        using var probe = new Probe { State = state, Status = status };
        Result(await probe.Call("flow", "activate", false), error, true);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    public async Task MissingVersionBlocksLiveWriteAndAllowsPreview()
    {
        using var probe = new Probe { RowVersion = null };
        Result(await probe.Call("flow", "activate", null), "not_executed");
        Result(await probe.Call("flow", "activate", false), "row_version_missing", true);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    public async Task ConflictSurfacesFaultWithoutRetry()
    {
        using var probe = new Probe { WriteFailure = true };
        var result = await probe.Call("flow", "activate", false);
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.StructuredContent!.Value.GetProperty("error").GetString(), "Version mismatch");
        Assert.HasCount(1, probe.Writes);
        Assert.AreEqual(1, probe.Reads);
    }

    [TestMethod]
    [DataRow(false, "updated_readback_mismatch")]
    [DataRow(true, "updated_readback_failed")]
    public async Task WriteWithoutVerifiedStateReturnsPartial(bool readFailure, string status)
    {
        using var probe = new Probe { ReadbackFailure = readFailure, IgnoreStatusUpdate = !readFailure };
        var result = Result(await probe.Call("flow", "activate", false), status, true);
        Assert.AreEqual("active", result.GetProperty("requestedState").GetString());
        if (!readFailure)
            Assert.AreEqual(1, result.GetProperty("currentStatusCode").GetInt32());
        Assert.HasCount(1, probe.Writes);
    }

    [TestMethod]
    public async Task RejectsNonGuidAmbiguousTargetsAndInvalidPayloadBeforeResolving()
    {
        var tool = new ManageLogicTool(null!);
        var id = Guid.NewGuid().ToString("D");
        var badRequests = new[]
        {
            tool.InvokeAsync(resource: "flow", action: "create", id: id),
            tool.InvokeAsync(resource: "flow", action: "activate", id: "a display name"),
            tool.InvokeAsync(resource: "flow", action: "activate", id: Guid.Empty.ToString("D")),
            tool.InvokeAsync(resource: "flow", action: "activate", id: id, name: "a competing target"),
            tool.InvokeAsync(resource: "flow", action: "activate", id: id, solution_name: "a solution"),
            tool.InvokeAsync(resource: "flow", action: "activate", id: id, payload: new JsonObject { ["dry_run"] = "false" }),
            tool.InvokeAsync(resource: "flow", action: "activate", id: id, payload: new JsonObject { ["dry_run"] = null }),
            tool.InvokeAsync(resource: "flow", action: "activate", id: id, payload: new JsonObject { ["state"] = "active" })
        };
        foreach (var request in badRequests)
        {
            var result = await request;
            Assert.IsTrue(result.IsError);
            Assert.DoesNotContain("Connection routing", result.StructuredContent!.Value.GetProperty("error").GetString()!);
        }
    }

    private static JsonElement Result(CallToolResult result, string status, bool error = false)
    {
        Assert.AreEqual(error, result.IsError == true, result.StructuredContent?.GetRawText());
        var details = result.StructuredContent!.Value;
        if (details.TryGetProperty("details", out var wrapped))
            details = wrapped;
        Assert.AreEqual(status, details.GetProperty("status").GetString());
        return details;
    }

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly ManageLogicTool _tool;
        internal Guid Id { get; } = Guid.NewGuid();
        internal int Category { get; init; } = 5;
        internal int Type { get; init; } = 1;
        internal int State { get; init; }
        internal int Status { get; init; } = 1;
        internal string? RowVersion { get; init; } = "72";
        internal long? VersionNumber { get; init; }
        internal bool WriteFailure { get; init; }
        internal bool ReadbackFailure { get; init; }
        internal bool IgnoreStatusUpdate { get; init; }
        internal int Reads { get; private set; }
        internal List<UpdateRequest> Writes { get; } = [];

        internal Probe(bool dryRun = false)
        {
            var connection = new ConnectionBundle("sandbox", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
                null!, null!, null!);
            _tool = new ManageLogicTool(new Resolver(connection));
            int? writtenState = null;
            int? writtenStatus = null;
            _fake.OnRetrieve = (table, id, columns) =>
            {
                Assert.AreEqual("workflow", table);
                Assert.AreEqual(Id, id);
                Reads++;
                if (ReadbackFailure && Writes.Count > 0)
                    throw new InvalidOperationException("Readback failed.");
                Assert.IsFalse(columns.AllColumns);
                var row = new Entity(table, id)
                {
                    RowVersion = RowVersion,
                    ["name"] = "Automation test",
                    ["category"] = new OptionSetValue(Category),
                    ["type"] = new OptionSetValue(Type),
                    ["ismanaged"] = true,
                    ["statecode"] = new OptionSetValue(writtenState ?? State),
                    ["statuscode"] = new OptionSetValue(writtenStatus ?? Status)
                };
                if (VersionNumber.HasValue)
                    row["versionnumber"] = VersionNumber.Value + Writes.Count;
                return row;
            };
            _fake.OnExecute = request =>
            {
                Assert.IsInstanceOfType<UpdateRequest>(request);
                var update = (UpdateRequest)request;
                Writes.Add(update);
                if (WriteFailure)
                    throw new InvalidOperationException("Version mismatch.");
                writtenState = update.Target.GetAttributeValue<OptionSetValue>("statecode").Value;
                if (!IgnoreStatusUpdate)
                    writtenStatus = update.Target.GetAttributeValue<OptionSetValue>("statuscode").Value;
                return new UpdateResponse();
            };
        }

        internal Task<CallToolResult> Call(string resource, string action, bool? dryRun) =>
            _tool.InvokeAsync(resource: resource, action: action, id: Id.ToString("D"),
                payload: dryRun.HasValue ? new JsonObject { ["dry_run"] = dryRun.Value } : null);

        public void Dispose() => _fake.Dispose();
    }

    private sealed class Resolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
