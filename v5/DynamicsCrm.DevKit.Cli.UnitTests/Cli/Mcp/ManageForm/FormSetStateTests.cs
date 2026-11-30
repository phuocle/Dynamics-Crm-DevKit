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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageForm;

[TestClass]
public sealed class FormSetStateTests
{
    private const string Table = "all_form_state_fixture";
    private const string OriginalXml = """
        <form><DisplayConditions FallbackForm="true" Order="2"><Role Id="{22222222-2222-2222-2222-222222222222}" /></DisplayConditions></form>
        """;

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PreviewsStateWithNoUpdateOrPublish(bool serverDryRun)
    {
        using var probe = new Probe(serverDryRun);
        var result = Output(await probe.Apply(" INACTIVE ", serverDryRun ? false : null), "not_executed");
        Assert.AreEqual(probe.FormId, result.GetProperty("formId").GetGuid());
        Assert.AreEqual("active", result.GetProperty("previousState").GetString());
        Assert.AreEqual("inactive", result.GetProperty("requestedState").GetString());
        Assert.IsTrue(result.GetProperty("isFallback").GetBoolean());
        Assert.IsFalse(result.GetProperty("published").GetBoolean());
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow("active", 0, 1)]
    [DataRow("inactive", 1, 0)]
    public async Task ChangesOnlyActivationStateWithRowVersionAndVerifiesPublishedForm(string state, int before, int after)
    {
        using var probe = new Probe() { PublishedState = before, DraftState = before };
        var result = Output(await probe.Apply(state, false), "updated");
        Assert.HasCount(2, probe.Writes);
        var update = (UpdateRequest)probe.Writes[0];
        Assert.AreEqual("systemform", update.Target.LogicalName);
        Assert.AreEqual(probe.FormId, update.Target.Id);
        Assert.AreEqual("813", update.Target.RowVersion);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.HasCount(1, update.Target.Attributes);
        Assert.AreEqual(after, update.Target.GetAttributeValue<OptionSetValue>("formactivationstate").Value);
        var publish = (PublishXmlRequest)probe.Writes[1];
        StringAssert.Contains(publish.ParameterXml, $"<entity>{Table}</entity>");
        Assert.AreEqual(after, probe.PublishedState);
        Assert.AreEqual(OriginalXml, probe.PublishedXml);
        Assert.IsTrue(result.GetProperty("published").GetBoolean());
        Assert.AreEqual(state, result.GetProperty("requestedState").GetString());
    }

    [TestMethod]
    [DataRow("last-active", "blocked_last_active")]
    [DataRow("last-fallback", "blocked_last_fallback")]
    [DataRow("protected", "blocked_protected")]
    [DataRow("unpublished-xml", "blocked_unpublished")]
    [DataRow("unpublished-peer-state", "blocked_unpublished")]
    [DataRow("row-version", "row_version_missing")]
    public async Task RefusesUnsafeChangesBeforeAnyWrite(string scenario, string status)
    {
        using var probe = new Probe();
        switch (scenario)
        {
            case "last-active": probe.PeerState = probe.PeerDraftState = 0; break;
            case "last-fallback": probe.PeerFallback = false; break;
            case "protected": probe.Customizable = false; break;
            case "unpublished-xml": probe.DraftXml = "<form/>"; break;
            case "unpublished-peer-state": probe.PeerDraftState = 0; break;
            case "row-version": probe.RowVersion = null; break;
        }
        Output(await probe.Apply("inactive", true), status, isError: true);
        Output(await probe.Apply("inactive", false), status, isError: true);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    public async Task AlreadyInRequestedStateDoesNotPublishPendingDraft()
    {
        using var probe = new Probe() { DraftState = 0 };
        var result = Output(await probe.Apply("active", false), "no_changes");
        Assert.IsFalse(result.GetProperty("published").GetBoolean());
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow("publish", "updated_publish_failed", false)]
    [DataRow("state", "updated_readback_mismatch", true)]
    [DataRow("xml", "updated_readback_mismatch", true)]
    public async Task ReportsPartialFailureWhenPublishOrReadbackFails(string failure, string status, bool published)
    {
        using var probe = new Probe() { Failure = failure };
        var result = Output(await probe.Apply("inactive", false), status, isError: true);
        Assert.AreEqual(published, result.GetProperty("published").GetBoolean());
        Assert.HasCount(2, probe.Writes);
    }

    [TestMethod]
    public async Task RowVersionConflictNeverPublishes()
    {
        using var probe = new Probe() { Failure = "update" };
        var result = await probe.Apply("inactive", false);
        Assert.IsTrue(result.IsError == true);
        Assert.HasCount(1, probe.Writes);
        Assert.IsInstanceOfType<UpdateRequest>(probe.Writes[0]);
    }

    [TestMethod]
    public async Task RejectsOtherFormTypesAndInvalidSelectorsOrPayload()
    {
        using var probe = new Probe() { FormType = 7 };
        var result = await probe.Apply("inactive", false);
        StringAssert.Contains(ErrorText(result), "not a Main Form");
        Assert.IsTrue(result.IsError == true);
        var badInputs = new (string Id, string Json, string Message)[]
        {
            ("not-a-guid", """{"state":"active"}""", "Main Form GUID"),
            (Guid.Empty.ToString(), """{"state":"active"}""", "Main Form GUID"),
            (probe.FormId.ToString(), "{}", "payload.state"),
            (probe.FormId.ToString(), """{"state":1}""", "payload.state"),
            (probe.FormId.ToString(), """{"state":"disabled"}""", "payload.state"),
            (probe.FormId.ToString(), """{"state":"active","dry_run":"false"}""", "JSON Boolean"),
            (probe.FormId.ToString(), """{"state":"active","dry_run":null}""", "JSON Boolean")
        };
        foreach (var (id, json, message) in badInputs)
        {
            result = await probe.Tool.InvokeAsync(resource: "form", action: "set_state", id: id,
                payload: JsonNode.Parse(json)!.AsObject());
            Assert.IsTrue(result.IsError == true);
            StringAssert.Contains(ErrorText(result), message);
        }
        Assert.AreEqual(1, probe.Lookups);
        Assert.HasCount(0, probe.Writes);
    }

    private static JsonElement Output(CallToolResult result, string status, bool isError = false)
    {
        Assert.AreEqual(isError, result.IsError == true, ErrorText(result));
        var output = result.StructuredContent!.Value;
        if (output.TryGetProperty("details", out var details))
            output = details;
        Assert.AreEqual(status, output.GetProperty("status").GetString());
        return output;
    }

    private static string ErrorText(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly Guid _peerId = Guid.NewGuid();
        public ManageUiTool Tool { get; }
        public Guid FormId { get; } = Guid.NewGuid();
        public int FormType { get; init; } = 2;
        public int PublishedState { get; set; } = 1;
        public int DraftState { get; set; } = 1;
        public int PeerState { get; set; } = 1;
        public int PeerDraftState { get; set; } = 1;
        public bool PeerFallback { get; set; } = true;
        public bool Customizable { get; set; } = true;
        public string PublishedXml { get; private set; } = OriginalXml;
        public string DraftXml { get; set; } = OriginalXml;
        public string? RowVersion { get; set; } = "813";
        public string? Failure { get; init; }
        public int Lookups { get; private set; }
        public List<OrganizationRequest> Writes { get; } = [];

        public Probe(bool serverDryRun = false)
        {
            var connection = new ConnectionBundle("default", _fake.Client, serverDryRun, null, _fake.Client, _fake.Client,
                null!, null!, null!);
            Tool = new ManageUiTool(new Resolver(connection));
            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);
                var filter = (QueryExpression)query;
                Assert.AreEqual("systemform", filter.EntityName);
                if (filter.TopCount == 1)
                {
                    Lookups++;
                    Assert.AreEqual("formid", filter.Criteria.Conditions.Single().AttributeName);
                    Assert.AreEqual(FormId, filter.Criteria.Conditions.Single().Values[0]);
                    return new EntityCollection([new Entity("systemform", FormId)
                    {
                        ["objecttypecode"] = Table,
                        ["type"] = new OptionSetValue(FormType)
                    }]);
                }
                return ReadTable(filter, unpublished: false);
            };
            _fake.OnExecute = request =>
            {
                switch (request)
                {
                    case WhoAmIRequest:
                        return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                    case RetrieveUnpublishedMultipleRequest drafts:
                        return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = ReadTable((QueryExpression)drafts.Query, unpublished: true) } };
                    case UpdateRequest update:
                        Writes.Add(update);
                        if (Failure == "update")
                            throw new InvalidOperationException("Simulated row version conflict.");
                        DraftState = update.Target.GetAttributeValue<OptionSetValue>("formactivationstate").Value;
                        return new UpdateResponse();
                    case PublishXmlRequest publish:
                        Writes.Add(publish);
                        if (Failure == "publish")
                            throw new InvalidOperationException("Simulated publish error.");
                        if (Failure != "state")
                            PublishedState = DraftState;
                        if (Failure == "xml")
                            PublishedXml = "<form/>";
                        return new PublishXmlResponse();
                    default:
                        throw new AssertFailedException($"Unexpected SDK request {request.RequestName}.");
                }
            };
        }

        public Task<CallToolResult> Apply(string state, bool? dryRun)
        {
            var payload = new JsonObject { ["state"] = state };
            if (dryRun.HasValue)
                payload["dry_run"] = dryRun.Value;
            return Tool.InvokeAsync(resource: "form", action: "set_state", id: FormId.ToString("D"), payload: payload);
        }

        private EntityCollection ReadTable(QueryExpression query, bool unpublished)
        {
            Assert.AreEqual(Table, query.Criteria.Conditions.Single(c => c.AttributeName == "objecttypecode").Values[0]);
            Assert.AreEqual(2, query.Criteria.Conditions.Single(c => c.AttributeName == "type").Values[0]);
            return new EntityCollection([
                new Entity("systemform", FormId)
                {
                    RowVersion = RowVersion,
                    ["name"] = "Target",
                    ["type"] = new OptionSetValue(2),
                    ["formactivationstate"] = new OptionSetValue(unpublished ? DraftState : PublishedState),
                    ["formxml"] = unpublished ? DraftXml : PublishedXml,
                    ["iscustomizable"] = new BooleanManagedProperty(Customizable)
                },
                new Entity("systemform", _peerId)
                {
                    ["type"] = new OptionSetValue(2),
                    ["formactivationstate"] = new OptionSetValue(unpublished ? PeerDraftState : PeerState),
                    ["formxml"] = PeerFallback ? OriginalXml : "<form/>"
                }
            ]);
        }

        public void Dispose() => _fake.Dispose();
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
