#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class FormFillAssistanceTests
{
    [TestMethod]
    public async Task DetailReportsDefaultEnvironmentAndScope()
    {
        using var probe = new Probe();
        var data = Result(await probe.Tool.InvokeAsync(resource: "org_setting", action: "detail", target: "form_fill_assistance"), "success");
        Assert.AreEqual("environment", data.GetProperty("scope").GetString());
        Assert.IsTrue(data.GetProperty("appOverridesMayApply").GetBoolean());
        Assert.AreEqual(4, data.GetProperty("currentSettings").GetArrayLength());
        Assert.AreEqual("0", data.GetProperty("currentSettings")[0].GetProperty("defaultValue").GetString());
        Assert.AreEqual(JsonValueKind.Null, data.GetProperty("currentSettings")[0].GetProperty("environmentValue").ValueKind);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow("on", "1")]
    [DataRow("off", "2")]
    [DataRow("default", "0")]
    public async Task PreviewAndAtomicWriteVerifyAllFourOverrides(string mode, string wire)
    {
        using var probe = new Probe();
        var preview = Result(await probe.Set(mode, live: false), "not_executed");
        Assert.AreEqual(wire, preview.GetProperty("requestedStoredValue").GetString());
        Assert.HasCount(0, probe.Writes);
        var applied = Result(await probe.Set(mode, live: true), "updated");
        Assert.HasCount(1, probe.Writes);
        Assert.HasCount(4, probe.Writes[0].Requests);
        foreach (var request in probe.Writes[0].Requests)
        {
            Assert.AreEqual("SaveSettingValue", request.RequestName);
            Assert.AreEqual(wire, request["Value"]);
            Assert.IsFalse(request.Parameters.Contains("AppUniqueName"));
        }
        Assert.IsTrue(applied.GetProperty("currentSettings").EnumerateArray().All(s => s.GetProperty("environmentValue").GetString() == wire));
        Result(await probe.Set(mode, live: true), "no_changes");
        Assert.HasCount(1, probe.Writes);
    }

    [TestMethod]
    public async Task ServerDryRunAndAdministratorGateProtectWrites()
    {
        using var dry = new Probe(serverDryRun: true);
        Result(await dry.Set("off", true), "not_executed");
        Assert.HasCount(0, dry.Writes);
        using var denied = new Probe { IsAdministrator = false };
        Assert.IsTrue((await denied.Set("off", true)).IsError);
        Assert.HasCount(0, denied.Writes);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("duplicate")]
    [DataRow("scope")]
    [DataRow("datatype")]
    [DataRow("value")]
    public async Task UnusableDefinitionsFailBeforeAnyWrite(string problem)
    {
        using var probe = new Probe { Problem = problem };
        Assert.IsTrue((await probe.Set("on", true)).IsError);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    public async Task InvalidInputAndReadbackFailuresAreExplicit()
    {
        using var probe = new Probe();
        foreach (var node in new JsonNode?[] { JsonValue.Create(true), JsonValue.Create("enabled"), null })
        {
            var response = await probe.Tool.InvokeAsync(resource: "org_setting", action: "set", target: "form_fill_assistance",
                payload: new JsonObject { ["value"] = node?.DeepClone() });
            Assert.IsTrue(response.IsError);
        }
        Assert.AreEqual(0, probe.Reads);
        probe.IgnoreWrite = true;
        Result(await probe.Set("on", true), "updated_readback_mismatch", true);
        probe.FailReadback = true;
        Result(await probe.Set("off", true), "updated_readback_failed", true);
    }

    private static JsonElement Result(CallToolResult result, string status, bool error = false)
    {
        Assert.AreEqual(error, result.IsError == true, result.StructuredContent?.GetRawText());
        var data = result.StructuredContent!.Value;
        if (data.TryGetProperty("details", out var details)) data = details;
        Assert.AreEqual(status, data.GetProperty("status").GetString(), data.GetRawText());
        return data;
    }

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly Dictionary<string, Guid> _ids = [];
        private readonly Dictionary<Guid, string> _stored = [];
        internal ManageAdminTool Tool { get; }
        internal bool IsAdministrator { get; init; } = true;
        internal string? Problem { get; init; }
        internal bool IgnoreWrite { get; set; }
        internal bool FailReadback { get; set; }
        internal int Reads { get; private set; }
        internal List<ExecuteTransactionRequest> Writes { get; } = [];

        internal Probe(bool serverDryRun = false)
        {
            var connection = new ConnectionBundle("sandbox", _fake.Client, serverDryRun, null, _fake.Client, _fake.Client, null!, null!, null!);
            Tool = new ManageAdminTool(new Resolver(connection));
            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return new EntityCollection([new Entity("role") { ["name"] = IsAdministrator ? "System Administrator" : "Basic User" }]);
                Reads++;
                if (FailReadback && Writes.Count > 1) throw new InvalidOperationException("Readback failed");
                var request = (QueryExpression)query;
                Assert.IsFalse(request.ColumnSet.AllColumns);
                if (request.EntityName == "settingdefinition")
                {
                    var name = (string)request.Criteria.Conditions.Single().Values.Single();
                    if (!_ids.TryGetValue(name, out var id)) _ids[name] = id = Guid.NewGuid();
                    var definition = new Entity("settingdefinition", id)
                    {
                        ["uniquename"] = name, ["datatype"] = new OptionSetValue(Problem == "datatype" ? 2 : 0),
                        ["defaultvalue"] = Problem == "value" ? "17" : "0", ["isoverridable"] = true,
                        ["overridablelevel"] = new OptionSetValue(Problem == "scope" ? 2 : 0)
                    };
                    return Problem switch
                    {
                        "missing" => new EntityCollection(),
                        "duplicate" => new EntityCollection([definition, definition]),
                        _ => new EntityCollection([definition])
                    };
                }
                Assert.AreEqual("organizationsetting", request.EntityName);
                var definitionId = (Guid)request.Criteria.Conditions.Single().Values.Single();
                return _stored.TryGetValue(definitionId, out var stored)
                    ? new EntityCollection([new Entity("organizationsetting", Guid.NewGuid()) { ["value"] = stored }])
                    : new EntityCollection();
            };
            _fake.OnExecute = request =>
            {
                if (request is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                Assert.IsInstanceOfType<ExecuteTransactionRequest>(request);
                var transaction = (ExecuteTransactionRequest)request;
                Writes.Add(transaction);
                if (!IgnoreWrite)
                    foreach (var operation in transaction.Requests)
                        _stored[_ids[(string)operation["SettingName"]]] = (string)operation["Value"];
                return new ExecuteTransactionResponse();
            };
        }
        internal Task<CallToolResult> Set(string mode, bool live) =>
            Tool.InvokeAsync(resource: "org_setting", action: "set", target: "form_fill_assistance",
                payload: live ? new JsonObject { ["value"] = mode, ["dry_run"] = false } : new JsonObject { ["value"] = mode });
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
