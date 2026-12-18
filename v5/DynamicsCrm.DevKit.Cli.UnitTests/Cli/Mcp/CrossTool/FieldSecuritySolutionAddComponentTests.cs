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
public sealed class FieldSecuritySolutionAddComponentTests
{
    [TestMethod]
    public async Task FieldSecurityCreate_WithoutSolutionName_KeepsExistingBehavior()
    {
        using var env = new TestEnv();
        var result = await env.Tool.InvokeAsync(
            resource: "field_security",
            action: "create",
            payload: new JsonObject { ["name"] = "Plain Profile", ["description"] = "No solution" });

        Assert.IsFalse(result.IsError == true, Raw(result));
        var data = Data(result);
        Assert.AreEqual("created", data.GetProperty("status").GetString());
        Assert.IsFalse(data.TryGetProperty("solutionUniqueName", out _));
        Assert.IsFalse(data.TryGetProperty("addedToSolution", out _));
        Assert.AreEqual(0, env.AddComponentRequests.Count);
    }

    [TestMethod]
    public async Task FieldSecurityCreate_WithUnmanagedSolution_AddsAndVerifiesComponent()
    {
        using var env = new TestEnv();
        var result = await env.Tool.InvokeAsync(
            resource: "field_security",
            action: "create",
            solution_name: "CoreApp",
            payload: new JsonObject { ["name"] = "Finance", ["description"] = "Scoped" });

        Assert.IsFalse(result.IsError == true, Raw(result));
        var data = Data(result);
        Assert.AreEqual("created", data.GetProperty("status").GetString());
        Assert.AreEqual("CoreApp", data.GetProperty("solutionUniqueName").GetString());
        Assert.IsTrue(data.GetProperty("addedToSolution").GetBoolean());

        Assert.AreEqual(1, env.AddComponentRequests.Count);
        var add = env.AddComponentRequests[0];
        Assert.AreEqual(70, add.ComponentType);
        Assert.AreEqual("CoreApp", add.SolutionUniqueName);
        Assert.IsFalse(add.AddRequiredComponents);
        Assert.IsTrue(add.DoNotIncludeSubcomponents);
        Assert.AreEqual(data.GetProperty("profileId").GetGuid(), add.ComponentId);
    }

    [TestMethod]
    public async Task FieldSecurityCreate_WithSolution_DryRunPreviewsWithoutWriting()
    {
        using var env = new TestEnv(serverDryRun: true);
        var result = await env.Tool.InvokeAsync(
            resource: "field_security",
            action: "create",
            solution_name: "CoreApp",
            payload: new JsonObject { ["name"] = "Finance" });

        Assert.IsFalse(result.IsError == true, Raw(result));
        var data = Data(result);
        Assert.AreEqual("not_executed", data.GetProperty("status").GetString());
        Assert.AreEqual("CoreApp", data.GetProperty("solutionUniqueName").GetString());
        Assert.IsFalse(data.GetProperty("addedToSolution").GetBoolean());
        Assert.AreEqual(0, env.Transactions.Count);
        Assert.AreEqual(0, env.AddComponentRequests.Count);
    }

    [TestMethod]
    public async Task FieldSecurityCreate_WithManagedOrMissingSolution_FailsBeforeCreate()
    {
        using var env = new TestEnv();

        var managed = await env.Tool.InvokeAsync(
            resource: "field_security",
            action: "create",
            solution_name: "ManagedSol",
            payload: new JsonObject { ["name"] = "Finance" });
        Assert.IsTrue(managed.IsError == true, Raw(managed));
        StringAssert.Contains(Raw(managed), "managed", StringComparison.OrdinalIgnoreCase);
        Assert.AreEqual(0, env.Transactions.Count);

        var missing = await env.Tool.InvokeAsync(
            resource: "field_security",
            action: "create",
            solution_name: "DoesNotExist",
            payload: new JsonObject { ["name"] = "Finance" });
        Assert.IsTrue(missing.IsError == true, Raw(missing));
        Assert.AreEqual(0, env.Transactions.Count);
    }

    [TestMethod]
    public async Task FieldSecurity_NonCreate_RejectsSolutionName()
    {
        using var env = new TestEnv();
        var result = await env.Tool.InvokeAsync(
            resource: "field_security",
            action: "list",
            solution_name: "CoreApp");
        Assert.IsTrue(result.IsError == true, Raw(result));
    }

    [TestMethod]
    public async Task SolutionAddComponent_AddsNewAndIsIdempotent()
    {
        using var env = new TestEnv();
        var componentId = Guid.NewGuid();

        var first = await env.Tool.InvokeAsync(
            resource: "solution",
            action: "add_component",
            target: "CoreApp",
            payload: new JsonObject
            {
                ["component_id"] = componentId.ToString("D"),
                ["component_type"] = 70,
                ["included_component_settings_values"] = new JsonArray("settingA")
            });

        Assert.IsFalse(first.IsError == true, Raw(first));
        var firstData = Data(first);
        Assert.AreEqual("added", firstData.GetProperty("status").GetString());
        Assert.AreEqual("CoreApp", firstData.GetProperty("solutionUniqueName").GetString());
        Assert.IsTrue(firstData.GetProperty("addedToSolution").GetBoolean());
        Assert.AreEqual(1, env.AddComponentRequests.Count);
        Assert.AreEqual(false, env.AddComponentRequests[0].AddRequiredComponents);
        Assert.AreEqual(false, env.AddComponentRequests[0].DoNotIncludeSubcomponents);
        Assert.IsFalse(firstData.GetProperty("doNotIncludeSubcomponents").GetBoolean());
        CollectionAssert.AreEqual(new[] { "settingA" }, env.AddComponentRequests[0].IncludedComponentSettingsValues);

        // Second call using solution_name fallback is idempotent
        var second = await env.Tool.InvokeAsync(
            resource: "solution",
            action: "add_component",
            solution_name: "CoreApp",
            payload: new JsonObject
            {
                ["component_id"] = componentId.ToString("D"),
                ["component_type"] = 70
            });

        Assert.IsFalse(second.IsError == true, Raw(second));
        var secondData = Data(second);
        Assert.AreEqual("no_changes", secondData.GetProperty("status").GetString());
        Assert.IsFalse(secondData.GetProperty("addedToSolution").GetBoolean());
        Assert.AreEqual(1, env.AddComponentRequests.Count);
    }

    [TestMethod]
    public async Task SolutionAddComponent_RejectsManagedSolution()
    {
        using var env = new TestEnv();
        var result = await env.Tool.InvokeAsync(
            resource: "solution",
            action: "add_component",
            target: "ManagedSol",
            payload: new JsonObject
            {
                ["component_id"] = Guid.NewGuid().ToString("D"),
                ["component_type"] = 70
            });

        Assert.IsTrue(result.IsError == true, Raw(result));
        StringAssert.Contains(Raw(result), "managed", StringComparison.OrdinalIgnoreCase);
        Assert.AreEqual(0, env.AddComponentRequests.Count);
    }

    [TestMethod]
    public async Task SolutionAddComponent_DryRunPreviewsWithoutWriting()
    {
        using var env = new TestEnv(serverDryRun: true);
        var componentId = Guid.NewGuid();
        var result = await env.Tool.InvokeAsync(
            resource: "solution",
            action: "add_component",
            target: "CoreApp",
            payload: new JsonObject
            {
                ["component_id"] = componentId.ToString("D"),
                ["component_type"] = 70,
                ["add_required_components"] = true,
                ["do_not_include_subcomponents"] = false
            });

        Assert.IsFalse(result.IsError == true, Raw(result));
        var data = Data(result);
        Assert.AreEqual("not_executed", data.GetProperty("status").GetString());
        Assert.IsFalse(data.GetProperty("addedToSolution").GetBoolean());
        Assert.AreEqual(0, env.AddComponentRequests.Count);
    }

    [TestMethod]
    [DataRow(1, null, true)]
    [DataRow(70, null, false)]
    [DataRow(183, null, false)]
    [DataRow(1, false, false)]
    [DataRow(1, true, true)]
    [DataRow(70, true, true)]
    [DataRow(70, false, false)]
    [DataRow(183, true, true)]
    public async Task SolutionAddComponent_DefaultsDoNotIncludeSubcomponentsOnlyForEntity(
        int componentType,
        bool? explicitValue,
        bool expected)
    {
        using var env = new TestEnv();
        var payload = new JsonObject
        {
            ["component_id"] = Guid.NewGuid().ToString("D"),
            ["component_type"] = componentType
        };
        if (explicitValue.HasValue)
            payload["do_not_include_subcomponents"] = explicitValue.Value;

        var result = await env.Tool.InvokeAsync(
            resource: "solution",
            action: "add_component",
            target: "CoreApp",
            payload: payload);

        Assert.IsFalse(result.IsError == true, Raw(result));
        Assert.AreEqual(1, env.AddComponentRequests.Count);
        Assert.AreEqual(expected, env.AddComponentRequests[0].DoNotIncludeSubcomponents);
        Assert.AreEqual(expected, Data(result).GetProperty("doNotIncludeSubcomponents").GetBoolean());
    }

    private static string Raw(CallToolResult r) => r.StructuredContent?.GetRawText() ?? "";

    private static JsonElement Data(CallToolResult r)
    {
        var root = r.StructuredContent!.Value;
        return root.TryGetProperty("details", out var d) ? d : root;
    }

    private sealed class TestEnv : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly Guid _pubId = Guid.NewGuid();
        private readonly Guid _unmanagedSolId = Guid.NewGuid();
        private readonly Guid _managedSolId = Guid.NewGuid();
        private readonly Dictionary<Guid, Entity> _profiles = new();
        private readonly HashSet<(Guid SolutionId, Guid ObjectId, int ComponentType)> _components = new();
        internal ManageAdminTool Tool { get; }
        internal List<ExecuteTransactionRequest> Transactions { get; } = [];
        internal List<AddSolutionComponentRequest> AddComponentRequests { get; } = [];

        internal TestEnv(bool serverDryRun = false)
        {
            var conn = new ConnectionBundle("dev", _fake.Client, serverDryRun, null, _fake.Client, _fake.Client, null!, null!, null!);
            Tool = new ManageAdminTool(new SingleResolver(conn));

            var unmanagedSol = new Entity("solution", _unmanagedSolId)
            {
                ["solutionid"] = _unmanagedSolId,
                ["uniquename"] = "CoreApp",
                ["friendlyname"] = "Core App",
                ["ismanaged"] = false,
                ["isvisible"] = true,
                ["publisherid"] = new EntityReference("publisher", _pubId)
            };
            var managedSol = new Entity("solution", _managedSolId)
            {
                ["solutionid"] = _managedSolId,
                ["uniquename"] = "ManagedSol",
                ["friendlyname"] = "Managed Solution",
                ["ismanaged"] = true,
                ["isvisible"] = true,
                ["publisherid"] = new EntityReference("publisher", _pubId)
            };

            _fake.OnRetrieve = (table, id, cols) =>
            {
                if (table == "publisher" && id == _pubId)
                    return new Entity("publisher", _pubId)
                    {
                        ["customizationprefix"] = "core",
                        ["customizationoptionvalueprefix"] = 10000
                    };
                if (table == "fieldsecurityprofile" && _profiles.TryGetValue(id, out var p))
                    return p;
                if (table == "solution" && id == _unmanagedSolId) return unmanagedSol;
                if (table == "solution" && id == _managedSolId) return managedSol;
                throw new InvalidOperationException($"Unexpected Retrieve({table}, {id})");
            };

            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);

                var qe = (QueryExpression)query;
                if (qe.EntityName == "solution")
                {
                    var all = new[] { unmanagedSol, managedSol };
                    var nameConds = qe.Criteria.Conditions
                        .Concat(qe.Criteria.Filters.SelectMany(f => f.Conditions))
                        .Where(c => c.AttributeName is "uniquename" or "friendlyname" && c.Values.Count > 0)
                        .ToList();
                    if (nameConds.Count > 0)
                    {
                        var matched = all.Where(s => nameConds.Any(c =>
                        {
                            var val = (c.Values[0]?.ToString() ?? "").Trim('%');
                            return (s.GetAttributeValue<string>(c.AttributeName) ?? "")
                                .Contains(val, StringComparison.OrdinalIgnoreCase);
                        })).ToList();
                        return new EntityCollection(matched);
                    }
                    return new EntityCollection(all);
                }

                if (qe.EntityName == "solutioncomponent")
                {
                    var solId = (Guid)qe.Criteria.Conditions.Single(c => c.AttributeName == "solutionid").Values[0];
                    var objId = (Guid)qe.Criteria.Conditions.Single(c => c.AttributeName == "objectid").Values[0];
                    var compType = (int)qe.Criteria.Conditions.Single(c => c.AttributeName == "componenttype").Values[0];
                    if (_components.Contains((solId, objId, compType)))
                        return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid())]);
                    return new EntityCollection();
                }

                return new EntityCollection();
            };

            _fake.OnExecute = request =>
            {
                if (request is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };

                if (request is ExecuteTransactionRequest tx)
                {
                    Transactions.Add(tx);
                    foreach (var op in tx.Requests)
                    {
                        if (op is CreateRequest create && create.Target.LogicalName == "fieldsecurityprofile")
                        {
                            var copy = new Entity("fieldsecurityprofile", create.Target.Id);
                            foreach (var attr in create.Target.Attributes)
                                copy[attr.Key] = attr.Value;
                            _profiles[copy.Id] = copy;
                        }
                    }
                    return new ExecuteTransactionResponse();
                }

                if (request is AddSolutionComponentRequest add)
                {
                    AddComponentRequests.Add(add);
                    var solId = string.Equals(add.SolutionUniqueName, "CoreApp", StringComparison.OrdinalIgnoreCase)
                        ? _unmanagedSolId
                        : _managedSolId;
                    _components.Add((solId, add.ComponentId, add.ComponentType));
                    return new AddSolutionComponentResponse { Results = { ["id"] = Guid.NewGuid() } };
                }

                throw new InvalidOperationException($"Unexpected Execute({request.RequestName})");
            };
        }

        public void Dispose() => _fake.Dispose();
    }

    private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
