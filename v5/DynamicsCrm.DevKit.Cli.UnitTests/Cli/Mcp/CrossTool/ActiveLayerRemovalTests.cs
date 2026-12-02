#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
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
public sealed class ActiveLayerRemovalTests
{
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task RequestedOrServerDryRunShowsBothLayersWithoutConfirmation(bool dryRun, bool serverDryRun)
    {
        using var probe = new Probe(serverDryRun);
        var result = await probe.Invoke(dryRun, UnexpectedConfirmation);
        var data = Output(result, "not_executed");
        Assert.AreEqual("Active", data.GetProperty("activeLayer").GetProperty("solutionName").GetString());
        Assert.AreEqual("ManagedBase", data.GetProperty("nextLayer").GetProperty("solutionName").GetString());
        Assert.AreEqual(2, data.GetProperty("activeLayer").GetProperty("order").GetInt32());
        Assert.AreEqual(probe.ObjectId, data.GetProperty("objectId").GetGuid());
        Assert.AreEqual(0, probe.Writes.Count);
        Assert.AreEqual(0, probe.AdminReads);
    }

    [TestMethod]
    [DataRow("no_active_layer", false)]
    [DataRow("active_is_base", true)]
    [DataRow("ambiguous_layers", true)]
    public async Task IneligibleLayerStacksNeverAskOrWrite(string status, bool isError)
    {
        using var probe = new Probe();
        probe.Rows = status switch
        {
            "no_active_layer" => [Layer("ManagedBase", 1)],
            "active_is_base" => [Layer("Active", 1)],
            _ => [Layer("Active", 1), Layer("ManagedBase", 1)]
        };
        Output(await probe.Invoke(false, UnexpectedConfirmation), status, isError);
        Assert.AreEqual(0, probe.Writes.Count);
    }

    [TestMethod]
    public async Task AcceptedFormSendsOneSdkRequestAndVerifiesRemainingLayers()
    {
        using var probe = new Probe();
        var confirmations = 0;
        var result = await probe.Invoke(false, (form, _) =>
        {
            confirmations++;
            Assert.AreEqual(0, probe.Writes.Count);
            CollectionAssert.AreEqual(new[] { "confirmRemoveActiveLayer" }, form.RequestedSchema!.Required!.ToArray());
            StringAssert.Contains(form.Message, "layer-probe.example.invalid");
            StringAssert.Contains(form.Message, probe.ObjectId.ToString("D"));
            StringAssert.Contains(form.Message, "ManagedBase");
            StringAssert.Contains(form.Message, "Active");
            return Respond("accept", "true");
        });
        var data = Output(result, "removed");
        Assert.AreEqual(1, confirmations);
        Assert.AreEqual(3, probe.LayerReads);
        var request = probe.Writes.Single();
        Assert.AreEqual("RemoveActiveCustomizations", request.RequestName);
        Assert.AreEqual("WebResource", request["SolutionComponentName"]);
        Assert.AreEqual(probe.ObjectId, request["ComponentId"]);
        Assert.AreEqual("Active", data.GetProperty("removedLayer").GetProperty("solutionName").GetString());
        Assert.AreEqual("ManagedBase", data.GetProperty("remainingLayers")[0].GetProperty("solutionName").GetString());
    }

    [TestMethod]
    [DataRow("decline", "true", "not_confirmed", false)]
    [DataRow("cancel", "true", "not_confirmed", false)]
    [DataRow("accept", "false", "confirmation_unavailable", true)]
    [DataRow("accept", "\"true\"", "confirmation_unavailable", true)]
    [DataRow("accept", null, "confirmation_unavailable", true)]
    public async Task ApprovalRequiresAcceptAndExplicitBooleanTrue(string decision, string? value, string expectedStatus, bool isError)
    {
        using var probe = new Probe();
        Output(await probe.Invoke(false, (_, _) => Respond(decision, value)), expectedStatus, isError);
        Assert.AreEqual(0, probe.Writes.Count);
        Assert.AreEqual(1, probe.LayerReads);
    }

    [TestMethod]
    public async Task MissingConfirmationOrMissingAdminStopsBeforeMutation()
    {
        using var probe = new Probe();
        Output(await probe.Invoke(false), "confirmation_unavailable", true);
        Output(await probe.Invoke(false, (_, _) => throw new OperationCanceledException()), "confirmation_unavailable", true);
        probe.IsAdmin = false;
        var unauthorized = await probe.Invoke(false, UnexpectedConfirmation);
        Assert.IsTrue(unauthorized.IsError == true);
        StringAssert.Contains(Text(unauthorized), "requires the 'System Administrator' role");
        Assert.AreEqual(0, probe.Writes.Count);
    }

    [TestMethod]
    public async Task SameLayerOrderWithChangedCustomizationInvalidatesApproval()
    {
        using var probe = new Probe();
        var result = await probe.Invoke(false, (_, _) =>
        {
            probe.Rows[0]["msdyn_changes"] = "[changed-after-confirmation]";
            return Respond("accept", "true");
        });
        Output(result, "layers_changed", true);
        Assert.AreEqual(0, probe.Writes.Count);
    }

    [TestMethod]
    [DataRow(false, true, "removal_not_confirmed")]
    [DataRow(true, false, "readback_not_confirmed")]
    public async Task SdkResultAndReadbackAreRequiredForSuccess(bool sdkResult, bool updateLayers, string status)
    {
        using var probe = new Probe { SdkResult = sdkResult, UpdateLayers = updateLayers };
        Output(await probe.Invoke(false, (_, _) => Respond("accept", "true")), status, true);
        Assert.AreEqual(1, probe.Writes.Count);
    }

    [TestMethod]
    [DataRow("component_type", "0", "payload.component_type")]
    [DataRow("component_type", "2147483648", "payload.component_type")]
    [DataRow("component_type", "\"61\"", "payload.component_type")]
    [DataRow("dry_run", "null", "payload.dry_run")]
    [DataRow("dry_run", "\"false\"", "payload.dry_run")]
    [DataRow("confirm", "true", "instructions_for_manage_admin")]
    public async Task RouterRejectsInvalidPayloadAndApprovalKeyBeforeConnecting(string key, string value, string expected)
    {
        var input = new JsonObject { ["component_type"] = 61, [key] = JsonNode.Parse(value) };
        var result = await new ManageAdminTool(null!).InvokeAsync(resource: "solution", action: "remove_active_layer",
            target: Guid.NewGuid().ToString(), payload: input);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), expected);
    }

    [TestMethod]
    public async Task RouterUsesDryRunByDefaultAndRejectsEmptyTarget()
    {
        using var probe = new Probe();
        var tool = new ManageAdminTool(new Resolver(probe.Connection));
        var input = new JsonObject { ["component_type"] = 61 };
        Output(await tool.InvokeAsync(resource: " solution ", action: " REMOVE_ACTIVE_LAYER ",
            target: probe.ObjectId.ToString(), payload: input), "not_executed");
        var missingTarget = await tool.InvokeAsync(resource: "solution", action: "remove_active_layer", payload: input);
        Assert.IsTrue(missingTarget.IsError == true);
        StringAssert.Contains(Text(missingTarget), "target must be a non-empty component object GUID");
        Assert.AreEqual(0, probe.Writes.Count);
    }

    private static JsonElement Output(CallToolResult result, string status, bool isError = false)
    {
        Assert.AreEqual(isError, result.IsError == true, Text(result));
        var data = result.StructuredContent!.Value;
        if (data.TryGetProperty("details", out var details))
            data = details;
        Assert.AreEqual(status, data.GetProperty("status").GetString());
        return data;
    }

    private static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static Task<ElicitResult> Respond(string decision, string? value) => Task.FromResult(new ElicitResult
    {
        Action = decision,
        Content = value == null ? null : new Dictionary<string, JsonElement>
        {
            ["confirmRemoveActiveLayer"] = JsonSerializer.Deserialize<JsonElement>(value)
        }
    });

    private static Task<ElicitResult> UnexpectedConfirmation(ElicitRequestParams request, CancellationToken token) =>
        throw new AssertFailedException("The tool must not request confirmation.");

    private static Entity Layer(string solutionName, int order) => new("msdyn_componentlayer", Guid.NewGuid())
    {
        ["msdyn_order"] = order, ["msdyn_solutionname"] = solutionName, ["msdyn_name"] = "Fixture",
        ["msdyn_changes"] = "[]"
    };

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        public Guid ObjectId { get; } = Guid.NewGuid();
        public ConnectionBundle Connection { get; }
        public Entity[] Rows { get; set; } = [Layer("Active", 2), Layer("ManagedBase", 1)];
        public bool IsAdmin { get; set; } = true;
        public bool SdkResult { get; set; } = true;
        public bool UpdateLayers { get; set; } = true;
        public int LayerReads { get; private set; }
        public int AdminReads { get; private set; }
        public List<OrganizationRequest> Writes { get; } = [];

        public Probe(bool dryRun = false)
        {
            Connection = new ConnectionBundle("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
                new ConnectionInfo(), null, null);
            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                {
                    AdminReads++;
                    return IsAdmin ? new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]) : new EntityCollection();
                }

                var layers = (QueryExpression)query;
                Assert.AreEqual("msdyn_componentlayer", layers.EntityName);
                Assert.AreEqual(ObjectId.ToString("D"), layers.Criteria.Conditions.Single(condition =>
                    condition.AttributeName == "msdyn_componentid").Values.Single());
                LayerReads++;
                // Dataverse returns a detached snapshot for each retrieval.
                return new EntityCollection(Rows.Select(row =>
                {
                    var copy = new Entity(row.LogicalName, row.Id);
                    foreach (var attribute in row.Attributes)
                        copy[attribute.Key] = attribute.Value;
                    return copy;
                }).ToList());
            };
            _fake.OnExecute = request =>
            {
                if (request is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                Writes.Add(request);
                if (SdkResult && UpdateLayers)
                    Rows = [Rows[1]];
                return new OrganizationResponse { Results = { ["Result"] = SdkResult } };
            };
        }

        public Task<CallToolResult> Invoke(bool dryRun, Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ask = null) =>
            ActiveLayerRemoval.RunAsync(Connection, 61, ObjectId, dryRun, ask, CancellationToken.None);

        public void Dispose() => _fake.Dispose();
    }

    private sealed class ConnectionInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://layer-probe.example.invalid");
        public string ConnectedOrgFriendlyName => "Layer Probe";
        public string ConnectedOrgUniqueName => "layerprobe";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }

    private sealed class Resolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
