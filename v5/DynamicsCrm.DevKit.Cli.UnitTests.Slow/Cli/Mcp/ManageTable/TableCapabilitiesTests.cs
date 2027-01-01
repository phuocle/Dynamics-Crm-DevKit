#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageTable;

[TestClass]
public sealed class TableCapabilitiesTests
{
    private const string Table = "dev_ticket";
    private const string Field = "confirmEnableTableCapabilities";
    private const string Action = "enable_capabilities";
    private static readonly string[] Keys =
    [
        "has_notes", "has_activities", "has_feedback", "change_tracking", "is_bpf_enabled",
        "is_connections_enabled", "is_queues_enabled", "is_sending_email_enabled", "is_sla_enabled"
    ];

    private readonly FakeSdkClient _fake = new();
    private readonly List<string> _calls = [];
    private readonly List<ElicitRequestParams> _forms = [];
    private readonly EntityMetadata _draft = TestMetadata.Entity(Table, "Ticket");
    private readonly EntityMetadata _other = TestMetadata.Entity("dev_other", "Other");
    private readonly EntityMetadata _published = TestMetadata.Entity(Table, "Ticket");
    private UpdateEntityRequest? _update;
    private bool _failPublish;
    private Exception? _readFailure;
    private Action? _afterUpdate;
    private Action? _duringForm;
    private Action<EntityMetadata>? _afterCreate;
    private bool _afterPublishOnly;
    private bool _differentCreatedTable;
    private readonly Guid _createdId = Guid.NewGuid();
    private CreateEntityRequest? _create;
    private string? _publishXml;
    private bool _skipPendingPublish;
    private bool _ignoreWrite;
    private bool _admin = true;
    private int _catalogReads;

    [TestInitialize]
    public void Setup()
    {
        _published.MetadataId = _draft.MetadataId = Guid.NewGuid();
        _other.MetadataId = Guid.NewGuid();
        _fake.OnExecute = request =>
        {
            switch (request)
            {
                case RetrieveAllEntitiesRequest list:
                    _catalogReads++;
                    return new RetrieveAllEntitiesResponse
                    {
                        Results = { ["EntityMetadata"] = new[] { list.RetrieveAsIfPublished ? _draft : _published, _other } }
                    };
                case RetrieveEntityRequest read:
                    _calls.Add(read.RetrieveAsIfPublished ? "draft" : "published");
                    if (_readFailure != null && (_update != null || _create != null) && (!_afterPublishOnly || _publishXml != null)) throw _readFailure;
                    if (_create != null)
                    {
                        var created = new EntityMetadata
                        {
                            LogicalName = _create.Entity.LogicalName, IsActivity = true, HasNotes = _create.HasNotes,
                            HasActivities = false, HasFeedback = false, IsConnectionsEnabled = new BooleanManagedProperty(true),
                            IsValidForQueue = new BooleanManagedProperty(true), IsAvailableOffline = true
                        };
                        created.MetadataId = _differentCreatedTable ? Guid.NewGuid() : _createdId;
                        _afterCreate?.Invoke(created);
                        return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = created } };
                    }
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = read.RetrieveAsIfPublished ? _draft : _published } };
                case WhoAmIRequest:
                    _calls.Add("role");
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                case CreateEntityRequest create:
                    _calls.Add("CreateEntity");
                    _create = create;
                    return new CreateEntityResponse { Results = { ["EntityId"] = _createdId } };
                case RetrieveAttributeRequest when _create != null:
                    _calls.Add("attribute");
                    return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = _create.PrimaryAttribute } };
                case UpdateEntityRequest write:
                    _calls.Add("update");
                    _update = write;
                    if (!_ignoreWrite) Apply(_draft, write);
                    _afterUpdate?.Invoke();
                    return new UpdateEntityResponse();
                case PublishAllXmlAsyncRequest:
                    _calls.Add("publishAll");
                    return new PublishAllXmlAsyncResponse { Results = { ["AsyncOperationId"] = Guid.NewGuid() } };
                case PublishXmlRequest publish:
                    _calls.Add("publish");
                    _publishXml = publish.ParameterXml;
                    if (_failPublish) throw new InvalidOperationException("Publish failed");
                    if (!_ignoreWrite && _update != null) Apply(_published, _update);
                    if (!_skipPendingPublish && _draft.IsSLAEnabled == true) _published.IsSLAEnabled = true;
                    return new PublishXmlResponse();
                default:
                    _calls.Add(request.RequestName);
                    throw new InvalidOperationException(request.RequestName);
            }
        };
        _fake.OnRetrieveMultiple = query => query switch
        {
            FetchExpression fetch when fetch.Query.Contains("systemuserroles") => _admin
                ? new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }])
                : new EntityCollection(),
            QueryExpression { EntityName: "organization" } => new EntityCollection([new Entity("organization") { ["languagecode"] = 1033 }]),
            _ => new EntityCollection([new Entity("solution", Guid.NewGuid())
            {
                ["uniquename"] = "DevKitSolution", ["friendlyname"] = "DevKit Solution",
                ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
            }])
        };
        _fake.OnRetrieve = (_, id, _) => new Entity("publisher", id) { ["customizationprefix"] = "dev" };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private static void Apply(EntityMetadata data, UpdateEntityRequest update)
    {
        if (update.HasNotes == true) data.HasNotes = true;
        if (update.HasActivities == true) data.HasActivities = true;
        if (update.HasFeedback == true) data.HasFeedback = true;
        if (update.Entity.ChangeTrackingEnabled == true) data.ChangeTrackingEnabled = true;
        if (update.Entity.IsBusinessProcessEnabled == true) data.IsBusinessProcessEnabled = true;
        if (update.Entity.IsConnectionsEnabled?.Value == true) data.IsConnectionsEnabled = new BooleanManagedProperty(true);
        if (update.Entity.IsValidForQueue?.Value == true) data.IsValidForQueue = new BooleanManagedProperty(true);
        if (update.Entity.IsActivityParty == true) data.IsActivityParty = true;
        if (update.Entity.IsSLAEnabled == true) data.IsSLAEnabled = true;
    }

    private sealed class Resolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => connection;
    }

    private Resolver Connections(bool bypass = false, bool dryRun = false, bool host = true, bool bypassUnsupported = false)
    {
        var info = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => info.ConnectedOrgUri).Returns(host ? new Uri("https://review.example.invalid") : null!);
        var bundle = new ConnectionBundle("qa07", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
            info, null, new MetadataService(_fake.Client), bypassElicitation: bypass, bypassUnsupportedElicitation: bypassUnsupported) { EnvAlias = "sandbox" };
        return new Resolver(bundle);
    }

    private ManageSchemaTool Router(bool bypass = false, bool dryRun = false, bool host = true, bool bypassUnsupported = false) =>
        new(Connections(bypass, dryRun, host, bypassUnsupported));

    private static JsonElement Details(CallToolResult result) => result.StructuredContent!.Value;
    private static string Status(CallToolResult result) => Details(result).GetProperty("status").GetString()!;

    private void AssertNoWrite()
    {
        Assert.IsNull(_update);
        Assert.IsFalse(_calls.Any(call => call is "CreateEntity" or "update" or "publish"), string.Join(", ", _calls));
    }

    private async Task<CallToolResult> CallAsync(JsonObject payload, string? answer = "accept",
        string action = Action, string? solution = null, bool bypass = false, bool dryRun = false, bool host = true, bool bypassUnsupported = false)
    {
        var router = Router(bypass, dryRun, host, bypassUnsupported);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pipe = Guid.NewGuid().ToString("N");
        using var serverPipe = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var clientPipe = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(serverPipe.WaitForConnectionAsync(timeout.Token), clientPipe.ConnectAsync(timeout.Token));
        await using var server = McpServer.Create(new StreamServerTransport(serverPipe, serverPipe), new McpServerOptions
        {
            ToolCollection = new() { McpServerTool.Create(typeof(ManageSchemaTool).GetMethod(nameof(ManageSchemaTool.InvokeAsync))!, router) }
        });
        var run = server.RunAsync(timeout.Token);
        try
        {
            var options = new McpClientOptions { Capabilities = new ClientCapabilities() };
            if (answer != null)
            {
                options.Capabilities.Elicitation = new ElicitationCapability { Form = new() };
                options.Handlers = new McpClientHandlers
                {
                    ElicitationHandler = (form, _) =>
                    {
                        _calls.Add("form");
                        _forms.Add(form!);
                        _duringForm?.Invoke();
                        var result = new ElicitResult { Action = answer is "decline" or "cancel" ? answer : "accept" };
                        if (result.Action == "accept" && answer != "empty")
                        {
                            var content = new Dictionary<string, JsonElement>
                            {
                                [form!.RequestedSchema!.Required!.Single()] = JsonSerializer.SerializeToElement(answer != "false")
                            };
                            if (answer == "foreign") content["unexpected"] = JsonSerializer.SerializeToElement(true);
                            result.Content = content;
                        }
                        return ValueTask.FromResult(result);
                    }
                };
            }

            await using var client = await McpClient.CreateAsync(new StreamClientTransport(clientPipe, clientPipe),
                options, cancellationToken: timeout.Token);
            var arguments = new Dictionary<string, object?> { ["resource"] = "table", ["action"] = action, ["payload"] = payload };
            if (action == Action) arguments["entity_name"] = _draft.LogicalName;
            if (solution != null) arguments["solution_name"] = solution;
            return await client.CallToolAsync("manage_schema", arguments, cancellationToken: timeout.Token);
        }
        finally
        {
            await timeout.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    [TestMethod]
    public async Task NineFlags_OneMandatoryFormBeforeWrite_VerifiesPublishedState()
    {
        var payload = new JsonObject();
        foreach (var key in Keys) payload[key] = true;
        var result = await CallAsync(payload, solution: "DevKit Solution");

        Assert.AreEqual("enabled", Status(result));
        CollectionAssert.AreEqual(new[] { "draft", "role", "form", "draft", "update", "draft", "publish", "published" }, _calls);
        var form = _forms.Single();
        Assert.AreEqual("form", form.Mode);
        Assert.AreEqual(Field, form.RequestedSchema!.Required!.Single());
        foreach (var label in new[] { Table, "sandbox", "review.example.invalid", "DevKitSolution", "publish: yes",
            "HasNotes", "HasActivities", "HasFeedback", "ChangeTrackingEnabled", "IsBusinessProcessEnabled",
            "IsConnectionsEnabled", "IsValidForQueue", "IsActivityParty", "IsSLAEnabled", "SLAId", "SLAInvokedId" })
            StringAssert.Contains(form.Message, label);
        Assert.IsTrue(_update!.Entity.IsSLAEnabled);
        Assert.AreEqual(_draft.MetadataId, _update.Entity.MetadataId);
        Assert.AreEqual("DevKitSolution", _update.SolutionUniqueName);
        var details = Details(result);
        Assert.AreEqual(9, details.GetProperty("capabilitiesToEnable").GetArrayLength());
        Assert.AreEqual(0, details.GetProperty("unverified").GetArrayLength());
        var audit = details.GetProperty("elicitation");
        Assert.IsFalse(audit.GetProperty("bypassPolicyActive").GetBoolean());
        Assert.AreEqual("accept", audit.GetProperty("rawOutcome").GetString());
        StringAssert.Contains(audit.GetProperty("target").GetString(), "review.example.invalid");
    }

    [TestMethod]
    public async Task ClientWithoutForm_BlockedWhenBypassOff_AllowedWhenBypassOn()
    {
        foreach (var key in Keys)
        {
            var result = await Router(bypass: false).InvokeAsync(resource: "table", action: Action, name: Table,
                payload: new JsonObject { [key] = true });
            Assert.AreEqual("confirmation_unavailable", Status(result), key);
            Assert.IsFalse(Details(result).GetProperty("executed").GetBoolean());
        }
        AssertNoWrite();

        // With bypass=true (DEVKIT_BYPASS_ELICITATION=true), client without form is bypassed
        var bypassed = await Router(bypass: true).InvokeAsync(resource: "table", action: Action, name: Table,
            payload: new JsonObject { ["is_sla_enabled"] = true });
        Assert.AreEqual("enabled", Status(bypassed));
    }

    [TestMethod]
    [DataRow(null, "confirmation_unavailable")]
    [DataRow("false", "confirmation_declined")]
    [DataRow("cancel", "confirmation_declined")]
    [DataRow("decline", "confirmation_declined")]
    [DataRow("empty", "confirmation_unavailable")]
    [DataRow("foreign", "confirmation_response_mismatch")]
    public async Task BypassCannotReplaceApproval(string? answer, string expected)
    {
        var result = await CallAsync(new JsonObject { ["is_sla_enabled"] = true }, answer);
        Assert.AreEqual(expected, Status(result));
        Assert.AreEqual(answer == null ? 0 : 1, _forms.Count);
        Assert.IsFalse(Details(result).GetProperty("executed").GetBoolean());
        AssertNoWrite();
    }

    [TestMethod]
    [DataRow("create", null, "confirmation_unavailable")]
    [DataRow("upsert", null, "confirmation_unavailable")]
    [DataRow("upsert", "false", "confirmation_declined")]
    public async Task ActivityCreate_AlsoRequiresFormWithBypass(string action, string? answer, string expected)
    {
        var result = await CallAsync(new JsonObject
        {
            ["display_name"] = "Visit", ["display_collection_name"] = "Visits", ["table_type"] = "Activity"
        }, answer, action, "DevKit Solution");
        Assert.AreEqual(expected, Status(result));
        if (answer != null)
        {
            var form = _forms.Single();
            Assert.AreEqual("confirmCreateActivityTable", form.RequestedSchema!.Required!.Single());
            StringAssert.Contains(form.Message, "dev_visit");
            StringAssert.Contains(form.Message, "Notes");
        }
        AssertNoWrite();
    }

    [TestMethod]
    public async Task DraftSla_SkipsFormAndPublish()
    {
        _draft.IsSLAEnabled = true;
        var result = await CallAsync(new JsonObject { ["is_sla_enabled"] = true });
        Assert.AreEqual("no_changes", Status(result));
        Assert.AreEqual("is_sla_enabled", Details(result).GetProperty("pendingPublishBefore")[0].GetString());
        CollectionAssert.AreEqual(new[] { "draft", "published" }, _calls);
    }

    [TestMethod]
    public async Task AlreadyEnabledFlags_AreNotWrittenOrRequestedAgain()
    {
        _draft.HasNotes = _published.HasNotes = true;
        var result = await CallAsync(new JsonObject { ["has_notes"] = true, ["is_sla_enabled"] = true });
        Assert.AreEqual("enabled", Status(result));
        Assert.IsFalse(_forms.Single().Message.Contains("HasNotes"));
        Assert.AreEqual("has_notes", Details(result).GetProperty("alreadyEnabled")[0].GetString());
        Assert.IsFalse(_update!.Parameters.Contains("HasNotes"));
        Assert.IsTrue(_update.Entity.IsSLAEnabled);
    }

    [TestMethod]
    [DataRow(false, "enabled_unpublished")]
    [DataRow(true, "enabled_publish_failed")]
    public async Task PublishSkippedAndFailed_VerifyDraftAndReportDistinctStatus(bool publish, string expected)
    {
        _failPublish = true;
        var result = await CallAsync(new JsonObject { ["is_sla_enabled"] = true, ["publish"] = publish });
        Assert.AreEqual(expected, Status(result));
        Assert.AreEqual(publish, _calls.Contains("publish"));
        Assert.AreEqual("draft", _calls.Last());
        Assert.IsFalse(Details(result).GetProperty("published").GetBoolean());
        var summary = Details(result).GetProperty("summary").GetString()!;
        Assert.AreEqual(publish, summary.Contains("manage_admin"));
        if (publish) StringAssert.Contains(summary, "manage_admin(resource='publish', target='dev_ticket', env='qa07')");
        StringAssert.Contains(_forms.Single().Message, publish ? "publish: yes" : "publish: no");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task MissingOrUnreadableReadback_ReportsPartialWithoutRepeatingUpdate(bool throwOnRead)
    {
        if (throwOnRead) _readFailure = new InvalidOperationException("Read unavailable");
        _ignoreWrite = !throwOnRead;
        var result = await CallAsync(new JsonObject { ["is_sla_enabled"] = true });
        Assert.IsTrue(result.IsError);
        Assert.AreEqual("verification_failed", Status(result));
        Assert.AreEqual("is_sla_enabled", Details(result).GetProperty("unverified")[0].GetString());
        Assert.AreEqual(1, _calls.Count(c => c == "update"));
    }

    [TestMethod]
    [DataRow("change_tracking", "Standard")]
    [DataRow("is_bpf_enabled", "Virtual")]
    [DataRow("is_queues_enabled", "Virtual")]
    [DataRow("has_activities", "Activity")]
    [DataRow("is_sending_email_enabled", "Activity")]
    [DataRow("is_sla_enabled", "Virtual")]
    [DataRow("is_sending_email_enabled", "Virtual")]
    [DataRow("is_bpf_enabled", "Elastic")]
    [DataRow("is_connections_enabled", "Elastic")]
    [DataRow("is_queues_enabled", "Elastic")]
    [DataRow("is_queues_enabled", "Standard", "queue")]
    [DataRow("is_queues_enabled", "Standard", "queueitem")]
    [DataRow("is_sla_enabled", "Activity", "recurringappointmentmaster")]
    [DataRow("is_sla_enabled", "Standard", "systemuser")]
    public async Task UnsupportedCapability_BlocksEntireBatchBeforeForm(string key, string type, string logicalName = Table)
    {
        _draft.TableType = type;
        _draft.LogicalName = logicalName;
        if (logicalName != Table)
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsCustomEntity))!.SetValue(_draft, false);
        _draft.CanChangeTrackingBeEnabled = new BooleanManagedProperty(false);
        var result = await CallAsync(new JsonObject { ["has_notes"] = true, [key] = true });
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(Details(result).GetProperty("error").GetString(), key);
        Assert.AreEqual(0, _forms.Count);
        AssertNoWrite();
    }

    [TestMethod]
    [DataRow("has_notes", "hasNotes")]
    [DataRow("hasNotes", "has_notes")]
    [DataRow("is_sla_enabled", "isSlaEnabled")]
    [DataRow("publish", "PUBLISH")]
    public async Task DuplicateNormalizedKeys_AreRejectedInEitherOrder(string first, string second)
    {
        var result = await Router().InvokeAsync(resource: "table", action: Action, name: Table,
            payload: new JsonObject { ["change_tracking"] = true, [first] = false, [second] = true });
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(Details(result).GetProperty("error").GetString(), "Duplicate");
        Assert.AreEqual(0, _calls.Count);
    }

    [TestMethod]
    [DataRow("create")]
    [DataRow("update")]
    [DataRow("upsert")]
    public async Task RegularTableWrites_RejectExplicitSla(string action)
    {
        var result = await Router().InvokeAsync(resource: "table", action: action, name: Table,
            payload: new JsonObject { ["is_sla_enabled"] = true });
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(Details(result).GetProperty("error").GetString(), "is_sla_enabled");
        Assert.AreEqual(0, _calls.Count);
    }

    [TestMethod]
    public async Task TwoSelectors_MustResolveToSameTable()
    {
        var payload = new JsonObject { ["is_sla_enabled"] = true };
        var router = Router(dryRun: true);
        var conflict = await router.InvokeAsync(resource: "table", action: Action, name: "dev_other", entity_name: Table, payload: payload);
        Assert.IsTrue(conflict.IsError);
        StringAssert.Contains(Details(conflict).GetProperty("error").GetString(), "same table");
        var same = await router.InvokeAsync(resource: "table", action: Action, name: Table, entity_name: "Ticket", payload: payload);
        Assert.AreEqual("not_executed", Status(same));
        Assert.AreEqual(2, _catalogReads);
        AssertNoWrite();
    }

    [TestMethod]
    [DataRow("create")]
    [DataRow("upsert")]
    [DataRow("update")]
    public async Task ConflictingTableSelectors_DoNotRedirectWritesByPartialName(string action)
    {
        var result = await Router().InvokeAsync(resource: "table", action: action, name: "Tick", entity_name: Table,
            solution_name: "DevKit Solution", payload: new JsonObject
            {
                ["display_name"] = "Ticket", ["display_collection_name"] = "Tickets"
            });
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(Details(result).GetProperty("error").GetString(), "same table");
        Assert.AreEqual(1, _catalogReads);
        AssertNoWrite();
    }

    [TestMethod]
    [DataRow("false")]
    [DataRow("null")]
    [DataRow("\"true\"")]
    public async Task SlaRequiresBooleanTrue(string value)
    {
        var result = await Router().InvokeAsync(resource: "table", action: Action, name: Table,
            payload: new JsonObject { ["is_sla_enabled"] = JsonNode.Parse(value) });
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(Details(result).GetProperty("error").GetString(), "is_sla_enabled");
        Assert.AreEqual(0, _catalogReads);
        AssertNoWrite();
    }

    [TestMethod]
    public async Task SlaDryRun_WithFormSupport_OnlyPreviewsEligibleSystemTable()
    {
        _draft.LogicalName = "account";
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsCustomEntity))!.SetValue(_draft, false);
        var result = await CallAsync(new JsonObject { ["is_sla_enabled"] = true }, dryRun: true);
        Assert.AreEqual("not_executed", Status(result));
        StringAssert.Contains(Details(result).GetProperty("summary").GetString(), "SLAInvokedId");
        CollectionAssert.AreEqual(new[] { "draft" }, _calls);
        AssertNoWrite();
    }

    [TestMethod]
    public async Task MissingHostOrAdmin_DoesNotAskOrWrite()
    {
        var payload = new JsonObject { ["is_sla_enabled"] = true };
        var missingHost = await CallAsync(payload, host: false);
        Assert.AreEqual("confirmation_unavailable", Status(missingHost));
        _admin = false;
        var missingRole = await CallAsync(payload);
        Assert.IsTrue(missingRole.IsError);
        StringAssert.Contains(Details(missingRole).GetProperty("error").GetString(), "System Administrator");
        Assert.AreEqual(0, _forms.Count);
        AssertNoWrite();
    }

    [TestMethod]
    public async Task FailedPublish_HintTargetsOneTableInResolvedEnvironment_EvenOnPartialResult()
    {
        _failPublish = true;
        _afterPublishOnly = true;
        _readFailure = new InvalidOperationException("Read unavailable");
        var result = await CallAsync(new JsonObject { ["is_sla_enabled"] = true });
        Assert.AreEqual("verification_failed", Status(result));
        StringAssert.Contains(result.Content.OfType<TextContentBlock>().Single().Text,
            "manage_admin(resource='publish', target='dev_ticket', env='qa07')");
        Assert.AreEqual(1, _calls.Count(c => c == "publish"));

        _failPublish = false;
        _publishXml = null;
        var retry = await new ManageAdminTool(Connections()).InvokeAsync(resource: "publish", target: Table, env: "qa07");
        Assert.AreEqual("confirmation_unavailable", Status(retry));
        Assert.IsNull(_publishXml);
        _readFailure = null;
        retry = await PublishAsync(false, "accept");
        Assert.AreEqual("published", Status(retry));
        StringAssert.Contains(_publishXml, "<entity>dev_ticket</entity>");
        Assert.IsFalse(_calls.Contains("PublishAllXmlAsync"));
        Assert.AreEqual(1, _calls.Count(c => c == "update"));
    }

    [TestMethod]
    [DataRow("has_notes")]
    [DataRow("has_activities")]
    [DataRow("has_feedback")]
    [DataRow("change_tracking")]
    [DataRow("is_bpf_enabled")]
    [DataRow("is_connections_enabled")]
    [DataRow("is_queues_enabled")]
    [DataRow("is_sending_email_enabled")]
    [DataRow("is_sla_enabled")]
    public async Task EachPendingFlag_BlocksImplicitPublishAndUnapprovedSdkWrites_EvenWithBypass(string key)
    {
        var conn = await Connections().ResolveAsync(null, CancellationToken.None);
        var write = new UpdateEntityRequest { Entity = new EntityMetadata { LogicalName = Table, MetadataId = _draft.MetadataId } };
        switch (key)
        {
            case "has_notes": write.HasNotes = true; break;
            case "has_activities": write.HasActivities = true; break;
            case "has_feedback": write.HasFeedback = true; break;
            case "change_tracking": write.Entity.ChangeTrackingEnabled = true; break;
            case "is_bpf_enabled": write.Entity.IsBusinessProcessEnabled = true; break;
            case "is_connections_enabled": write.Entity.IsConnectionsEnabled = new BooleanManagedProperty(true); break;
            case "is_queues_enabled": write.Entity.IsValidForQueue = new BooleanManagedProperty(true); break;
            case "is_sending_email_enabled": write.Entity.IsActivityParty = true; break;
            case "is_sla_enabled": write.Entity.IsSLAEnabled = true; break;
        }
        Assert.Throws<InvalidOperationException>(() => DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, write));
        Assert.Throws<InvalidOperationException>(() => DataverseMutationExecutor.Execute(conn.Context, conn.OrgService,
            new ExecuteTransactionRequest { Requests = new OrganizationRequestCollection { write } }));
        Apply(_draft, write);
        CollectionAssert.AreEqual(new[] { key }, TableCapabilitiesOperation.Enabled(_draft));
        Assert.IsFalse(PublishHelper.PublishEntity(conn.Context, conn.OrgService, Table, 0));
        Assert.IsFalse(PublishHelper.PublishAllXml(conn.Context, conn.OrgService, 0));
        Assert.Throws<TablePublishGuard.BlockedException>(() => PublishHelper.PublishAllAsync(conn.Context, conn.OrgService));
        Assert.Throws<TablePublishGuard.BlockedException>(() => DataverseMutationExecutor.Execute(conn.Context, conn.OrgService,
            new PublishXmlRequest { ParameterXml = $"<importexportxml><entities><entity>{Table}</entity></entities></importexportxml>" }));
        foreach (var all in new[] { false, true })
            Assert.AreEqual("confirmation_unavailable", Status(await PublishAsync(all, null)));
        AssertNoWrite();
        Assert.IsFalse(_calls.Contains("publishAll") || _calls.Contains("PublishAllXml") || _calls.Contains("ExecuteTransaction"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AdminUpdate_DoesNotResendOrPublishDraftFlags(bool audit)
    {
        _draft.IsSLAEnabled = true;
        _draft.ChangeTrackingEnabled = _published.ChangeTrackingEnabled = true;
        var conn = await Connections().ResolveAsync(null, CancellationToken.None);
        var payload = McpPayload.From(new JsonObject { [audit ? "is_audit_enabled" : "enabled"] = true, ["publish"] = true });
        var result = audit
            ? await AuditConfigurationOperations.RunAsync(conn, "set_table", Table, null, payload, null, CancellationToken.None)
            : await SearchIndexOperations.RunAsync(conn, "set_table", Table, null, payload, null, CancellationToken.None);
        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().First().Text);
        Assert.IsFalse(Details(result).GetProperty("published").GetBoolean());
        Assert.IsNotNull(_update);
        Assert.IsNull(_update.Entity.IsSLAEnabled);
        Assert.IsNull(_update.Entity.ChangeTrackingEnabled);
        Assert.AreEqual(true, audit ? _update.Entity.IsAuditEnabled?.Value : _update.Entity.SyncToExternalSearchIndex);
        Assert.IsFalse(_calls.Contains("publish"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CleanPublish_StopsIfPendingFlagAppearsAtDispatch(bool all)
    {
        var conn = await Connections().ResolveAsync(null, CancellationToken.None);
        var (approval, blocked) = await TablePublishGuard.ConfirmAsync(conn, [Table], all, null, CancellationToken.None);
        Assert.IsNull(blocked);
        _draft.IsSLAEnabled = true;
        OrganizationRequest request = all ? new PublishAllXmlRequest() :
            new PublishXmlRequest { ParameterXml = $"<importexportxml><entities><entity>{Table}</entity></entities></importexportxml>" };
        Assert.Throws<TablePublishGuard.BlockedException>(() => TablePublishGuard.Validate(conn.OrgService, request, approval));
        AssertNoWrite();
    }

    [TestMethod]
    [DataRow("missing_id")]
    [DataRow("duplicate_name")]
    [DataRow("duplicate_id")]
    [DataRow("wrong_live_id")]
    public async Task PublishAll_UnverifiableCatalog_FailsClosed(string problem)
    {
        _draft.ChangeTrackingEnabled = true;
        switch (problem)
        {
            case "missing_id": _draft.MetadataId = null; break;
            case "duplicate_name": _other.LogicalName = Table; break;
            case "duplicate_id": _other.MetadataId = _draft.MetadataId; break;
            case "wrong_live_id": _published.MetadataId = Guid.NewGuid(); break;
        }
        var result = await PublishAsync(true, "accept");
        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, _forms.Count);
        Assert.IsFalse(_calls.Contains("publishAll"));
    }

    [TestMethod]
    public async Task PublishApproval_OnlyCoversOneDispatch()
    {
        _draft.HasActivities = true;
        var conn = await Connections().ResolveAsync(null, CancellationToken.None);
        var (approval, blocked) = await TablePublishGuard.ConfirmAsync(conn, [Table], false,
            (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement> { ["confirmPublishTableCapabilities"] = JsonSerializer.SerializeToElement(true) }
            }), CancellationToken.None);
        Assert.IsNull(blocked);
        var request = new PublishXmlRequest { ParameterXml = $"<importexportxml><entities><entity>{Table}</entity></entities></importexportxml>" };
        TablePublishGuard.Validate(conn.OrgService, request, approval);
        Assert.Throws<TablePublishGuard.BlockedException>(() => TablePublishGuard.Validate(conn.OrgService, request, approval));
    }

    [TestMethod]
    [DataRow("CreateEntity")]
    [DataRow("UpdateEntity")]
    [DataRow("PublishXml")]
    [DataRow("PublishAllXml")]
    [DataRow("PublishAllXmlAsync")]
    [DataRow("ImportSolution")]
    [DataRow("ImportSolutionAsync")]
    public async Task LateBoundProtectedRequests_AreRejectedBeforeDispatch(string message)
    {
        var conn = await Connections().ResolveAsync(null, CancellationToken.None);
        Assert.Throws<InvalidOperationException>(() => DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new OrganizationRequest(message)));
        Assert.AreEqual(0, _calls.Count);
    }

    private async Task<CallToolResult> PublishAsync(bool all, string? answer, bool bypass = false)
    {
        var conn = await Connections(bypass).ResolveAsync(null, CancellationToken.None);
        Task<ElicitResult> Respond(ElicitRequestParams request, CancellationToken token)
        {
            _forms.Add(request);
            _calls.Add("form");
            _duringForm?.Invoke();
            return Task.FromResult(new ElicitResult
            {
                Action = answer == "decline" ? "decline" : "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    [answer == "foreign" ? Field : "confirmPublishTableCapabilities"] = JsonSerializer.SerializeToElement(answer != "false")
                }
            });
        }
        return await new PublishCustomizationsTool(conn.OrgService, conn.Options, conn.Context).PublishAsync(
            conn, answer == null ? null : Respond, CancellationToken.None, all ? "" : Table,
            "", false, "", "", false, false, "");
    }

    [TestMethod]
    [DataRow(false, null, "confirmation_unavailable")]
    [DataRow(true, null, "confirmation_unavailable")]
    [DataRow(true, "decline", "confirmation_declined")]
    [DataRow(false, "false", "confirmation_declined")]
    [DataRow(true, "foreign", "confirmation_response_mismatch")]
    [DataRow(true, "accept", "in_progress")]
    [DataRow(false, "accept", "published")]
    public async Task PublishPending_WithBypass_RequiresSpecificApproval(bool all, string? answer, string status)
    {
        _draft.IsSLAEnabled = true;
        _draft.HasNotes = true;
        var result = await PublishAsync(all, answer);
        Assert.AreEqual(status, Status(result), result.Content.OfType<TextContentBlock>().First().Text);
        Assert.AreEqual(answer == "accept", _calls.Contains(all ? "publishAll" : "publish"));
        Assert.AreEqual(answer == null ? 0 : 1, _forms.Count);
        if (answer != null)
        {
            Assert.AreEqual("confirmPublishTableCapabilities", _forms.Single().RequestedSchema!.Required!.Single());
            foreach (var text in new[] { Table, "is_sla_enabled", "has_notes", "review.example.invalid" })
                StringAssert.Contains(_forms.Single().Message, text);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Publish_WhenNewFlagAppearsDuringForm_StopsBeforeDispatch(bool all)
    {
        _draft.IsSLAEnabled = true;
        _duringForm = () => _draft.HasFeedback = true;
        var result = await PublishAsync(all, "accept");
        Assert.AreEqual("confirmation_stale", Status(result));
        Assert.IsFalse(_calls.Any(c => c is "publishAll" or "publish"));
    }

    [TestMethod]
    [DataRow("flag")]
    [DataRow("id")]
    [DataRow("lock")]
    public async Task StateChangedWhileConfirming_DoesNotWrite(string change)
    {
        _draft.IsValidForQueue = new BooleanManagedProperty(false) { CanBeChanged = true };
        _duringForm = () =>
        {
            if (change == "flag") _draft.IsSLAEnabled = true;
            if (change == "id") _draft.MetadataId = Guid.NewGuid();
            if (change == "lock") _draft.IsValidForQueue.CanBeChanged = false;
        };
        var result = await CallAsync(new JsonObject { ["is_queues_enabled"] = true });
        Assert.AreEqual("confirmation_stale", Status(result));
        Assert.IsFalse(Details(result).GetProperty("executed").GetBoolean());
        AssertNoWrite();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DraftChangedAfterUpdate_DoesNotPublishAndReportsCommit(bool changedId)
    {
        var originalId = _draft.MetadataId!.Value;
        _afterUpdate = () =>
        {
            if (changedId) _draft.MetadataId = Guid.NewGuid();
            else _draft.IsSLAEnabled = true;
        };
        var result = await CallAsync(new JsonObject { ["has_notes"] = true });
        Assert.AreEqual("verification_failed", Status(result));
        Assert.IsTrue(Details(result).GetProperty("executed").GetBoolean());
        Assert.IsFalse(Details(result).GetProperty("published").GetBoolean());
        Assert.IsFalse(_calls.Contains("publish"));
        Assert.AreEqual(1, _calls.Count(c => c == "update"));
        Assert.AreEqual(originalId, Details(result).GetProperty("metadataId").GetGuid());
        StringAssert.Contains(result.Content.OfType<TextContentBlock>().First().Text, originalId.ToString());
    }

    [TestMethod]
    [DataRow("notes")]
    [DataRow("queue")]
    [DataRow("connections")]
    [DataRow("id")]
    public async Task ActivityIncompleteReadback_ReportsPartialWithoutPublish(string missing)
    {
        _afterCreate = metadata =>
        {
            switch (missing)
            {
                case "notes": metadata.HasNotes = false; break;
                case "queue": metadata.IsValidForQueue = null; break;
                case "connections": metadata.IsConnectionsEnabled = null; break;
                case "id": metadata.MetadataId = null; break;
            }
        };
        var result = await CreateActivityAsync();
        Assert.AreEqual("post_create_failed", Status(result));
        Assert.AreEqual(missing == "id" ? "metadata_id_missing" : "activity_defaults_mismatch", Details(result).GetProperty("failureReason").GetString());
        Assert.IsFalse(_calls.Contains("publish"));
        Assert.AreEqual(_createdId, Details(result).GetProperty("metadataId").GetGuid());
    }

    [TestMethod]
    public async Task ActivityCreate_WithHasFeedbackFalse_SucceedsAndPublishes()
    {
        _afterCreate = metadata =>
        {
            metadata.HasNotes = true;
            metadata.HasActivities = false;
            metadata.HasFeedback = false;
            metadata.IsConnectionsEnabled = new BooleanManagedProperty(true);
            metadata.IsValidForQueue = new BooleanManagedProperty(true);
            metadata.IsAvailableOffline = true;
        };
        var result = await CreateActivityAsync(publish: true);
        Assert.IsFalse(result.IsError == true, result.Content.OfType<TextContentBlock>().First().Text);
        Assert.AreEqual("created", Status(result));
        Assert.IsTrue(Details(result).GetProperty("published").GetBoolean());
        Assert.IsTrue(_calls.Contains("publish"));
    }

    [TestMethod]
    public async Task MissingPublishedId_DoesNotReportVerified()
    {
        _published.MetadataId = null;
        var result = await CallAsync(new JsonObject { ["has_feedback"] = true });
        Assert.AreEqual("verification_failed", Status(result));
        Assert.AreEqual("metadata_id_missing", Details(result).GetProperty("failureReason").GetString());
        Assert.IsTrue(Details(result).GetProperty("executed").GetBoolean());
    }

    private Task<CallToolResult> CreateActivityAsync(bool publish = true) =>
        CallAsync(new JsonObject
        {
            ["display_name"] = "Visit", ["display_collection_name"] = "Visits",
            ["table_type"] = "Activity", ["publish"] = publish
        }, action: "create", solution: "DevKit Solution");

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ActivityPublishFailure_OnlySuggestsTargetedPublishIfRequested(bool publish)
    {
        _failPublish = true;
        var result = await CreateActivityAsync(publish);
        Assert.AreEqual("created", Status(result));
        var detail = Details(result);
        Assert.IsFalse(detail.GetProperty("published").GetBoolean());
        Assert.AreEqual(publish, detail.GetProperty("publishRequested").GetBoolean());
        var summary = detail.GetProperty("summary").GetString()!;
        Assert.AreEqual(publish, summary.Contains("manage_admin"));
        if (publish) StringAssert.Contains(summary, "manage_admin(resource='publish', target='dev_visit', env='qa07')");
        Assert.AreEqual(publish, _calls.Contains("publish"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ActivityReadFailure_AfterCreate_PreservesIdAndApproval(bool cancelled)
    {
        _readFailure = cancelled ? new OperationCanceledException() : new InvalidOperationException("No metadata");
        var result = await CreateActivityAsync();
        Assert.IsTrue(result.IsError);
        Assert.AreEqual("post_create_failed", Status(result));
        var detail = Details(result);
        Assert.AreEqual(_createdId, detail.GetProperty("metadataId").GetGuid());
        Assert.AreEqual("dev_visit", detail.GetProperty("logicalName").GetString());
        Assert.AreEqual(cancelled ? "sdk_cancelled" : "post_write_error", detail.GetProperty("failureReason").GetString());
        Assert.IsTrue(detail.GetProperty("executed").GetBoolean());
        Assert.IsTrue(detail.GetProperty("publishRequested").GetBoolean());
        Assert.IsFalse(detail.GetProperty("published").GetBoolean());
        Assert.AreEqual("accept", detail.GetProperty("elicitation").GetProperty("rawOutcome").GetString());
        CollectionAssert.AreEqual(new[] { "form", "CreateEntity", "draft" }, _calls);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ReadCancellation_AfterUpdate_PreservesWriteAndPublishState(bool publish)
    {
        _afterPublishOnly = publish;
        _readFailure = new OperationCanceledException("SDK read cancelled");
        var result = await CallAsync(new JsonObject { ["is_sla_enabled"] = true, ["publish"] = publish });
        var detail = Details(result);
        Assert.IsTrue(result.IsError);
        Assert.AreEqual("verification_failed", Status(result));
        Assert.IsTrue(detail.GetProperty("executed").GetBoolean());
        Assert.AreEqual("sdk_cancelled", detail.GetProperty("failureReason").GetString());
        Assert.AreEqual(_draft.MetadataId, detail.GetProperty("metadataId").GetGuid());
        Assert.AreEqual(publish, detail.GetProperty("published").GetBoolean());
        Assert.AreEqual("accept", detail.GetProperty("elicitation").GetProperty("rawOutcome").GetString());
        Assert.AreEqual("is_sla_enabled", detail.GetProperty("unverified")[0].GetString());
        Assert.AreEqual(1, _calls.Count(c => c == "update"));
        Assert.IsFalse(result.Content.OfType<TextContentBlock>().Single().Text.Contains("Retry"));
    }

    [TestMethod]
    public async Task CallerCancelledAfterCommit_StopsBeforePublishAndKeepsWriteResult()
    {
        using var stop = new CancellationTokenSource();
        _afterUpdate = stop.Cancel;
        var connection = await Connections().ResolveAsync(null, stop.Token);
        var result = await TableCapabilitiesOperation.RunAsync(connection, Table, null,
            McpPayload.From(new JsonObject { ["is_sla_enabled"] = true }),
            (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement> { [Field] = JsonSerializer.SerializeToElement(true) }
            }), stop.Token);
        var detail = Details(result);
        Assert.AreEqual("verification_failed", Status(result));
        Assert.AreEqual("caller_cancelled", detail.GetProperty("failureReason").GetString());
        Assert.IsTrue(detail.GetProperty("executed").GetBoolean());
        Assert.IsFalse(detail.GetProperty("published").GetBoolean());
        CollectionAssert.AreEqual(new[] { "draft", "role", "draft", "update" }, _calls);
    }

    [TestMethod]
    public async Task CreatedTableIdentityMismatch_StopsBeforeFurtherChanges()
    {
        _differentCreatedTable = true;
        var result = await CreateActivityAsync();
        var detail = Details(result);
        Assert.AreEqual("post_create_failed", Status(result));
        Assert.AreEqual("metadata_id_mismatch", detail.GetProperty("failureReason").GetString());
        Assert.AreEqual(_createdId, detail.GetProperty("metadataId").GetGuid());
        CollectionAssert.AreEqual(new[] { "form", "CreateEntity", "draft" }, _calls);
    }

    [TestMethod]
    public async Task ReadbackDifferentIdentity_CannotConfirmUpdate()
    {
        _published.MetadataId = Guid.NewGuid();
        var result = await CallAsync(new JsonObject { ["is_sla_enabled"] = true });
        Assert.AreEqual("verification_failed", Status(result));
        Assert.AreEqual("metadata_id_mismatch", Details(result).GetProperty("failureReason").GetString());
        Assert.AreEqual(1, _calls.Count(c => c == "update"));
    }

    [TestMethod]
    [DataRow("is_queues_enabled", false)]
    [DataRow("is_connections_enabled", false)]
    [DataRow("is_queues_enabled", true)]
    [DataRow("is_connections_enabled", true)]
    public async Task ManagedFlags_BlockEntireBatchWhenLocked_BeforeForm(string key, bool allowed)
    {
        _draft.IsCustomizable = new BooleanManagedProperty(true);
        var property = new BooleanManagedProperty(false) { CanBeChanged = allowed };
        if (key == "is_queues_enabled") _draft.IsValidForQueue = property;
        else _draft.IsConnectionsEnabled = property;
        var result = await CallAsync(new JsonObject { ["has_notes"] = true, [key] = true });
        if (allowed)
        {
            Assert.AreEqual("enabled", Status(result));
            Assert.AreEqual(1, _forms.Count);
            Assert.IsTrue(_update!.HasNotes);
        }
        else
        {
            var error = Details(result).GetProperty("error").GetString();
            StringAssert.Contains(error, key);
            StringAssert.Contains(error, "CanBeChanged=false");
            CollectionAssert.AreEqual(new[] { "draft" }, _calls);
            AssertNoWrite();
        }
    }

    [TestMethod]
    public async Task AlreadyEnabledLockedFlag_DoesNotBlockOtherChanges()
    {
        _draft.IsValidForQueue = _published.IsValidForQueue = new BooleanManagedProperty(true) { CanBeChanged = false };
        var result = await CallAsync(new JsonObject { ["is_queues_enabled"] = true, ["has_notes"] = true });
        Assert.AreEqual("enabled", Status(result));
        Assert.IsNull(_update!.Entity.IsValidForQueue);
        Assert.IsTrue(_update.HasNotes);
    }

    [TestMethod]
    [DataRow("valid")]
    [DataRow("optional_source")]
    [DataRow("missing_provider")]
    [DataRow("missing_name")]
    [DataRow("missing_collection")]
    public async Task VirtualConnections_PreservesBindingOrBlocksBeforeForm(string scenario)
    {
        _draft.TableType = "Virtual";
        _draft.ExternalName = scenario == "missing_name" ? " " : "Ticket";
        _draft.ExternalCollectionName = scenario == "missing_collection" ? null : "Tickets";
        _draft.DataProviderId = scenario == "missing_provider" ? Guid.Empty : Guid.NewGuid();
        _draft.DataSourceId = scenario == "optional_source" ? null : Guid.NewGuid();
        _draft.IsConnectionsEnabled = new BooleanManagedProperty(false) { CanBeChanged = true };
        var result = await CallAsync(new JsonObject { ["is_connections_enabled"] = true });
        if (scenario.StartsWith("missing", StringComparison.Ordinal))
        {
            StringAssert.Contains(Details(result).GetProperty("error").GetString(), "ExternalName");
            Assert.AreEqual(0, _forms.Count);
            AssertNoWrite();
            return;
        }
        Assert.AreEqual("enabled", Status(result));
        var request = _update!.Entity;
        Assert.AreEqual(_draft.ExternalName, request.ExternalName);
        Assert.AreEqual(_draft.ExternalCollectionName, request.ExternalCollectionName);
        Assert.AreEqual(_draft.DataProviderId, request.DataProviderId);
        Assert.AreEqual(_draft.DataSourceId, request.DataSourceId);
        Assert.IsTrue(request.IsConnectionsEnabled.Value);
        Assert.AreEqual(1, _forms.Count);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public async Task PendingOutsidePayload_IsDisclosedAndVerifiedOnlyWhenPublishing(bool publish, bool skipPending)
    {
        _draft.IsSLAEnabled = true;
        _published.IsSLAEnabled = false;
        _skipPendingPublish = skipPending;
        var result = await CallAsync(new JsonObject { ["has_notes"] = true, ["publish"] = publish });
        var detail = Details(result);
        var form = _forms.Single();
        Assert.AreEqual(publish, form.Message.Contains("entire table"));
        Assert.AreEqual(publish, form.Message.Contains("is_sla_enabled"));
        Assert.AreEqual(0, detail.GetProperty("pendingPublishBefore").GetArrayLength());
        Assert.AreEqual(publish ? 1 : 0, detail.GetProperty("otherPendingPublish").GetArrayLength());
        Assert.IsNull(_update!.Entity.IsSLAEnabled);
        Assert.AreEqual(publish, _calls.Contains("publish"));
        if (skipPending)
        {
            Assert.AreEqual("verification_failed", Status(result));
            Assert.AreEqual("is_sla_enabled", detail.GetProperty("unverified")[0].GetString());
        }
        else
            Assert.AreEqual(publish ? "enabled" : "enabled_unpublished", Status(result));
    }

    [TestMethod]
    public async Task PendingOutsidePayload_DecliningFormDoesNotPublishOrUpdate()
    {
        _draft.IsSLAEnabled = true;
        _published.IsSLAEnabled = false;
        var result = await CallAsync(new JsonObject { ["has_notes"] = true }, "decline");
        Assert.AreEqual("confirmation_declined", Status(result));
        StringAssert.Contains(_forms.Single().Message, "is_sla_enabled");
        AssertNoWrite();
    }

    [TestMethod]
    [DataRow("compact")]
    [DataRow("standard")]
    [DataRow("full")]
    public async Task InspectAfterDeferredUpdate_ShowsPublishedAndDraftFromExistingReads(string level)
    {
        _draft.IsSLAEnabled = _published.IsSLAEnabled = false;
        _draft.HasNotes = _published.HasNotes = true;
        var result = await CallAsync(new JsonObject { ["is_sla_enabled"] = true, ["publish"] = false });
        Assert.AreEqual("enabled_unpublished", Status(result));
        _calls.Clear();
        _catalogReads = 0;
        var inspect = await new InspectMetadataTool(Connections()).InvokeAsync(resource: "tables", name: Table, detail_level: level);
        StringAssert.Contains(Details(inspect).GetProperty("summary").GetString(), "is_sla_enabled");
        var table = Details(inspect).GetProperty("table");
        Assert.AreEqual("published", table.GetProperty("capabilitiesSource").GetString());
        Assert.IsFalse(table.GetProperty("capabilities").GetProperty("is_sla_enabled").GetBoolean());
        Assert.IsTrue(table.GetProperty("draftCapabilities").GetProperty("is_sla_enabled").GetBoolean());
        Assert.AreEqual(9, table.GetProperty("draftCapabilities").EnumerateObject().Count());
        Assert.AreEqual(1, table.GetProperty("pendingPublish").GetArrayLength());
        Assert.AreEqual("is_sla_enabled", table.GetProperty("pendingPublish")[0].GetString());
        Assert.AreEqual(1, _catalogReads);
        CollectionAssert.AreEqual(new[] { "published" }, _calls);
    }
}
