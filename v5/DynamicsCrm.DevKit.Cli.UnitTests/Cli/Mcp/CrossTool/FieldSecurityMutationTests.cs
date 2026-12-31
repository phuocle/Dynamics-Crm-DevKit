#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class FieldSecurityMutationTests
{
    private const string Grants = """{"permissions":[{"entity_name":"account","attribute_name":"new_secret","can_read":true,"can_create":false,"can_update":true}]}""";

    [TestMethod]
    [DataRow("create", """{"name":"New profile","description":"Example"}""")]
    [DataRow("update", """{"name":"Updated profile","description":""}""")]
    [DataRow("set_permissions", Grants)]
    public async Task MutationsPreviewThenApplyAndVerify(string action, string payload)
    {
        using var dryProbe = new Probe(serverDryRun: true);
        var preview = Result(await dryProbe.Call(action, payload), "not_executed");
        Assert.AreEqual(1, preview.GetProperty("changes").GetArrayLength());
        Assert.HasCount(0, dryProbe.Transactions);
        using var probe = new Probe();
        var applied = Result(await probe.Call(action, payload, live: true), action == "create" ? "created" : "updated");
        Assert.AreEqual("sandbox", applied.GetProperty("env").GetString());
        Assert.HasCount(1, probe.Transactions);
        var transaction = probe.Transactions.Single();
        Assert.HasCount(1, transaction.Requests);
        if (action == "create") Assert.IsInstanceOfType<CreateRequest>(transaction.Requests[0]);
        else
        {
            var update = (UpdateRequest)transaction.Requests[0];
            Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
            Assert.AreEqual("77", update.Target.RowVersion);
        }
        if (action == "set_permissions")
        {
            var permission = applied.GetProperty("changes")[0];
            Assert.AreEqual(0, permission.GetProperty("previous").GetProperty("canRead").GetInt32());
            Assert.AreEqual(4, permission.GetProperty("requested").GetProperty("canRead").GetInt32());
        }
    }

    [TestMethod]
    public async Task ServerDryRunOverridesExplicitLiveAndNoChangesAreIdempotent()
    {
        using var probe = new Probe(serverDryRun: true);
        Result(await probe.Call("update", """{"name":"Change"}""", true), "not_executed");
        Result(await probe.Call("update", """{"name":"Existing"}""", true), "no_changes");
        Assert.HasCount(0, probe.Transactions);
    }

    [TestMethod]
    [DataRow("create", """{"name":""}""")]
    [DataRow("create", """{"name":9}""")]
    [DataRow("update", """{}""")]
    [DataRow("update", """{"name":"Test","dry_run":"false"}""")]
    [DataRow("set_permissions", """{"permissions":[]}""")]
    [DataRow("set_permissions", """{"permissions":[{"entity_name":"account","attribute_name":"secret","can_read":1,"can_create":true,"can_update":true}]}""")]
    [DataRow("set_permissions", """{"permissions":[{"entity_name":"account","attribute_name":"secret","can_read":true}]}""")]
    public async Task InvalidPayloadsDoNotConnect(string action, string json)
    {
        var tool = new ManageAdminTool(null!);
        var result = await tool.InvokeAsync(resource: "field_security", action: action,
            target: action == "create" ? null : Guid.NewGuid().ToString(), payload: JsonNode.Parse(json)!.AsObject());
        Assert.IsTrue(result.IsError);
        Assert.DoesNotContain("Connection routing", result.StructuredContent!.Value.GetProperty("error").GetString()!);
    }

    [TestMethod]
    public async Task DuplicateColumnsRejectedBeforeAnyWrite()
    {
        using var probe = new Probe();
        var data = JsonNode.Parse(Grants)!.AsObject();
        var permissions = data["permissions"]!.AsArray();
        permissions.Add(permissions[0]!.DeepClone());
        Assert.IsTrue((await probe.Call("set_permissions", data.ToJsonString(), true)).IsError);
        Assert.AreEqual(0, probe.Reads);
    }

    [TestMethod]
    public async Task ManagedAndAdministratorProfilesAreProtected()
    {
        using var probe = new Probe();
        probe.Profile["ismanaged"] = true;
        Result(await probe.Call("set_permissions", Grants, true), "blocked_protected", true);
        probe.Profile["ismanaged"] = false;
        probe.Profile["name"] = "System Administrator";
        Result(await probe.Call("update", """{"name":"Change"}""", true), "blocked_protected", true);
        Assert.HasCount(0, probe.Transactions);
    }

    [TestMethod]
    public async Task InvalidColumnInBatchPreventsAllWrites()
    {
        using var probe = new Probe();
        var data = JsonNode.Parse(Grants)!.AsObject();
        var second = data["permissions"]![0]!.DeepClone();
        second["attribute_name"] = "new_unsecured";
        data["permissions"]!.AsArray().Add(second);
        Assert.IsTrue((await probe.Call("set_permissions", data.ToJsonString(), true)).IsError);
        Assert.HasCount(0, probe.Transactions);
    }

    [TestMethod]
    public async Task ReadbackMismatchIsPartialAndTransactionFaultIsError()
    {
        using var probe = new Probe { IgnoreWrites = true };
        Result(await probe.Call("update", """{"name":"Changed"}""", true), "updated_readback_mismatch", true);
        probe.FailTransaction = true;
        Assert.IsTrue((await probe.Call("update", """{"name":"Changed"}""", true)).IsError);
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
        internal Entity Profile { get; } = new("fieldsecurityprofile", Guid.NewGuid())
        { RowVersion = "77", ["name"] = "Existing", ["description"] = "Original", ["ismanaged"] = false };
        private readonly Entity _permission = new("fieldpermission", Guid.NewGuid())
        { RowVersion = "77", ["canread"] = new OptionSetValue(0), ["cancreate"] = new OptionSetValue(0), ["canupdate"] = new OptionSetValue(0) };
        private readonly ManageAdminTool _tool;
        internal List<ExecuteTransactionRequest> Transactions { get; } = [];
        internal int Reads { get; private set; }
        internal bool IgnoreWrites { get; init; }
        internal bool FailTransaction { get; set; }

        internal Probe(bool serverDryRun = false)
        {
            var connection = new ConnectionBundle("sandbox", _fake.Client, serverDryRun, null, _fake.Client, _fake.Client, null!, null!, null!);
            _tool = new ManageAdminTool(new Resolver(connection));
            _fake.OnRetrieve = (table, id, columns) => { Reads++; return table == "fieldpermission" ? _permission : Profile; };
            _fake.OnRetrieveMultiple = query => query is FetchExpression
                ? new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }])
                : new EntityCollection([_permission]);
            _fake.OnExecute = request =>
            {
                if (request is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                if (request is RetrieveAttributeRequest attribute)
                {
                    var metadata = new StringAttributeMetadata { IsSecured = attribute.LogicalName != "new_unsecured" };
                    foreach (var property in new[] { "CanBeSecuredForRead", "CanBeSecuredForCreate", "CanBeSecuredForUpdate" })
                        typeof(AttributeMetadata).GetProperty(property)!.SetValue(metadata, true);
                    return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = metadata } };
                }
                Assert.IsInstanceOfType<ExecuteTransactionRequest>(request);
                var transaction = (ExecuteTransactionRequest)request;
                Transactions.Add(transaction);
                if (FailTransaction) throw new InvalidOperationException("Transaction failed");
                if (!IgnoreWrites)
                    foreach (var operation in transaction.Requests)
                    {
                        var target = operation is UpdateRequest update ? update.Target : ((CreateRequest)operation).Target;
                        var stored = target.LogicalName == "fieldpermission" ? _permission : Profile;
                        foreach (var pair in target.Attributes) stored[pair.Key] = pair.Value;
                    }
                return new ExecuteTransactionResponse();
            };
        }
        internal Task<CallToolResult> Call(string action, string json, bool live = false)
        {
            var payload = JsonNode.Parse(json)!.AsObject();
            return _tool.InvokeAsync(resource: "field_security", action: action,
                target: action == "create" ? null : Profile.Id.ToString(), payload: payload);
        }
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
