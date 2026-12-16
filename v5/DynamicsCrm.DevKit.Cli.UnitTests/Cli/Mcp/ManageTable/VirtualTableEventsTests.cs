#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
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
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageTable;

[TestClass, DoNotParallelize]
public sealed class VirtualTableEventsTests
{
    private const string Table = "abiz_entra_application";
    private const string Solution = "abiz_union_hub";
    private const int ComponentType = 12345; // Synthetic per-environment value.
    private const string Updated = "isonexternalupdatedenabled";
    private readonly FakeSdkClient _fake = new();
    private readonly EntityMetadata _table = TestMetadata.Entity(Table, "Entra Application");
    private readonly List<AddSolutionComponentRequest> _adds = [];
    private readonly List<PublishXmlRequest> _publishes = [];
    private readonly List<Entity> _updates = [];
    private readonly List<QueryExpression> _reads = [];
    private Entity? _row;
    private int _creates;
    private int _waitScale;
    private bool _hasDefinition = true;
    private bool _failAdd;

    [TestInitialize]
    public void Setup()
    {
        _waitScale = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _table.MetadataId = Guid.NewGuid();
        _table.DataProviderId = Guid.NewGuid();
        _table.TableType = "Virtual";
        _fake.OnExecute = request =>
        {
            switch (request)
            {
                case RetrieveAllEntitiesRequest:
                    return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { _table } } };
                case RetrieveEntityRequest:
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = _table } };
                case AddSolutionComponentRequest add:
                    if (_failAdd) throw new InvalidOperationException("Association denied");
                    _adds.Add(add);
                    return new AddSolutionComponentResponse();
                case PublishXmlRequest publish:
                    _publishes.Add(publish);
                    return new PublishXmlResponse();
                default:
                    throw new InvalidOperationException(request.RequestName);
            }
        };
        _fake.OnRetrieve = (_, id, _) => new Entity("publisher", id) { ["customizationprefix"] = "abiz" };
        _fake.OnRetrieveMultiple = query =>
        {
            var q = (QueryExpression)query;
            _reads.Add(q);
            return q.EntityName switch
            {
                "solution" => new EntityCollection([new Entity("solution", Guid.NewGuid())
                {
                    ["uniquename"] = Solution, ["friendlyname"] = "Union Hub",
                    ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
                }]),
                "solutioncomponentdefinition" => _hasDefinition
                    ? new EntityCollection([new Entity("solutioncomponentdefinition")
                        { ["primaryentityname"] = "virtualentitymetadata", ["solutioncomponenttype"] = ComponentType }])
                    : new EntityCollection(),
                "solutioncomponent" => _adds.Count > 0
                    ? new EntityCollection([new Entity("solutioncomponent")]) : new EntityCollection(),
                "virtualentitymetadata" => _row == null ? new EntityCollection() : new EntityCollection([_row]),
                _ => throw new InvalidOperationException(q.EntityName)
            };
        };
        _fake.OnCreate = entity =>
        {
            _creates++;
            _row = entity;
            return Guid.NewGuid();
        };
        _fake.OnUpdate = entity =>
        {
            _updates.Add(entity);
            foreach (var field in entity.Attributes)
                _row![field.Key] = field.Value;
        };
    }

    [TestCleanup]
    public void Cleanup()
    {
        MetadataOperationWaitHelper.WaitScalePercent = _waitScale;
        _fake.Dispose();
    }

    private Resolver Connection(bool dryRun = false) => new(new ConnectionBundle("default", _fake.Client,
        dryRun, null, _fake.Client, _fake.Client, null, null, new MetadataService(_fake.Client)));

    private sealed class Resolver(ConnectionBundle bundle) : IMcpConnectionResolver
    {
        public string StartupEnvId => bundle.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(bundle);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => bundle;
    }

    private Task<CallToolResult> Set(JsonObject? payload = null, string? solution = Solution, bool dryRun = false) =>
        new ManageSchemaTool(Connection(dryRun)).InvokeAsync(resource: "table", action: "virtual_events",
            entity_name: Table, solution_name: solution, payload: payload ?? new JsonObject { ["on_external_updated"] = true });

    [TestMethod]
    public async Task CreateThenInspectAndRepeat_UsesTableLookupAndDynamicComponentTypeOnce()
    {
        var result = await Set(solution: "Union Hub");
        Assert.IsFalse(result.IsError == true, result.GetText());
        var data = result.StructuredContent!.Value;
        Assert.AreEqual("created", data.GetProperty("status").GetString());
        Assert.AreEqual("virtualentitymetadata", _row!.LogicalName);
        Assert.AreEqual(_row.Id, data.GetProperty("virtual_entity_metadata_id").GetGuid());
        var lookup = _row.GetAttributeValue<EntityReference>("extensionofrecordid");
        Assert.AreEqual("entity", lookup.LogicalName);
        Assert.AreEqual(_table.MetadataId, lookup.Id);
        Assert.AreEqual(true, _row[Updated]);
        Assert.IsTrue(data.GetProperty("published").GetBoolean());
        StringAssert.Contains(_publishes.Single().ParameterXml, $"<entity>{Table}</entity>");
        var add = _adds.Single();
        Assert.AreEqual(_row.Id, add.ComponentId);
        Assert.AreEqual(ComponentType, add.ComponentType);
        Assert.AreEqual(Solution, add.SolutionUniqueName);

        var inspect = await new InspectMetadataTool(Connection()).InvokeAsync(resource: "tables", name: Table);
        Assert.IsFalse(inspect.IsError == true, inspect.GetText());
        var events = inspect.StructuredContent!.Value.GetProperty("table").GetProperty("virtual_events");
        Assert.IsTrue(events.GetProperty("on_external_updated").GetBoolean());
        Assert.IsFalse(events.GetProperty("on_external_created").GetBoolean());
        Assert.IsFalse(events.GetProperty("on_external_deleted").GetBoolean());
        Assert.AreEqual(_row.Id, events.GetProperty("virtual_entity_metadata_id").GetGuid());
        var reads = _reads.Where(q => q.EntityName == "virtualentitymetadata").ToList();
        Assert.AreEqual(3, reads.Count);
        foreach (var read in reads)
        {
            var filter = read.Criteria.Conditions.Single();
            Assert.AreEqual("extensionofrecordid", filter.AttributeName);
            Assert.AreEqual(_table.MetadataId, filter.Values.Single());
            CollectionAssert.AreEquivalent(new[] { Updated, "isonexternalcreatedenabled", "isonexternaldeletedenabled" }, read.ColumnSet.Columns.ToArray());
        }

        var repeat = await Set(new JsonObject { ["on_external_updated"] = true, ["publish"] = false });
        Assert.AreEqual("no_changes", repeat.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(1, _creates);
        Assert.AreEqual(0, _updates.Count);
        Assert.AreEqual(1, _adds.Count);
        Assert.AreEqual(1, _publishes.Count);
        var memberships = _reads.Where(q => q.EntityName == "solutioncomponent").ToList();
        Assert.AreEqual(2, memberships.Count); // Verify the add, then check before retry.
        var membership = memberships.Last();
        Assert.AreEqual(_row.Id, membership.Criteria.Conditions.Single(c => c.AttributeName == "objectid").Values.Single());
        Assert.AreEqual(ComponentType, membership.Criteria.Conditions.Single(c => c.AttributeName == "componenttype").Values.Single());
        Assert.AreEqual(Solution, membership.LinkEntities.Single().LinkCriteria.Conditions.Single().Values.Single());
    }

    [TestMethod]
    public async Task PartialUpdate_CanDisableOneFlagWithoutSolutionOrPublish()
    {
        _row = new Entity("virtualentitymetadata", Guid.NewGuid())
            { [Updated] = true, ["isonexternalcreatedenabled"] = true, ["isonexternaldeletedenabled"] = true };
        var result = await Set(new JsonObject { ["on_external_updated"] = false, ["publish"] = false }, solution: null);
        Assert.IsFalse(result.IsError == true, result.GetText());
        var data = result.StructuredContent!.Value;
        Assert.IsFalse(data.GetProperty("published").GetBoolean());
        Assert.IsTrue(data.GetProperty("on_external_created").GetBoolean());
        Assert.IsTrue(data.GetProperty("on_external_deleted").GetBoolean());
        Assert.IsFalse(data.GetProperty("on_external_updated").GetBoolean());
        Assert.AreEqual(_row.Id, _updates.Single().Id);
        Assert.AreEqual(Updated, _updates.Single().Attributes.Keys.Single());
        Assert.AreEqual(false, _updates.Single()[Updated]);
        Assert.AreEqual(0, _publishes.Count + _adds.Count + _creates);
    }

    [TestMethod]
    public async Task EnableCreatedAndDeleted_PreservesUpdatedAndAddsExistingRow()
    {
        _row = new Entity("virtualentitymetadata", Guid.NewGuid()) { [Updated] = true };
        var result = await Set(new JsonObject { ["on_external_created"] = true, ["on_external_deleted"] = true });
        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual("updated", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsTrue(result.StructuredContent.Value.GetProperty("on_external_updated").GetBoolean());
        var change = _updates.Single();
        Assert.AreEqual(2, change.Attributes.Count);
        Assert.AreEqual(true, change["isonexternalcreatedenabled"]);
        Assert.AreEqual(true, change["isonexternaldeletedenabled"]);
        Assert.AreEqual(_row.Id, _adds.Single().ComponentId);
        Assert.AreEqual(0, _creates);
    }

    [TestMethod]
    public async Task FailedAdd_RetryRepairsMembershipWithoutWritingFlagsAgain()
    {
        _failAdd = true;
        var failed = await Set();
        Assert.IsTrue(failed.IsError == true);
        StringAssert.Contains(failed.GetText(), "Association denied");
        _failAdd = false;
        var retry = await Set();
        Assert.IsFalse(retry.IsError == true, retry.GetText());
        Assert.AreEqual(_row!.Id, _adds.Single().ComponentId);
        Assert.AreEqual(1, _creates);
        Assert.AreEqual(0, _updates.Count);
    }

    [TestMethod]
    public async Task ReadbackMismatch_ReportsActualFlags()
    {
        _row = new Entity("virtualentitymetadata", Guid.NewGuid()) { [Updated] = false };
        _fake.OnUpdate = _ => { };
        var result = await Set(solution: null);
        Assert.IsTrue(result.IsError == true);
        Assert.IsFalse(result.StructuredContent!.Value.GetProperty("on_external_updated").GetBoolean());
        StringAssert.Contains(result.GetText(), "Readback mismatch");
    }

    [TestMethod]
    [DataRow("Standard")]
    [DataRow("Activity")]
    [DataRow("Elastic")]
    [DataRow("Virtual")]
    public async Task RequiresVirtualTableWithProvider(string type)
    {
        _table.TableType = type;
        if (type is "Standard" or "Virtual") _table.DataProviderId = null;
        var result = await Set();
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Virtual table with a DataProviderId");
        Assert.AreEqual(0, _reads.Count + _creates + _updates.Count + _adds.Count + _publishes.Count);
    }

    [TestMethod]
    public async Task MissingSolutionOrDefinition_FailsBeforeCreation()
    {
        StringAssert.Contains((await Set(solution: null)).GetText(), "solution_name is required");
        _hasDefinition = false;
        StringAssert.Contains((await Set()).GetText(), "solutioncomponentdefinition");
        Assert.AreEqual(0, _creates + _adds.Count + _publishes.Count);
    }

    [TestMethod]
    public async Task DryRunAndInvalidPayloads_DoNotWrite()
    {
        var preview = await Set(dryRun: true);
        Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsTrue((await Set(new JsonObject { ["publish"] = true })).IsError == true);
        Assert.IsTrue((await Set(new JsonObject { ["on_external_created"] = "true" })).IsError == true);
        Assert.IsTrue((await Set(new JsonObject { ["on_external_deleted"] = null })).IsError == true);
        Assert.IsTrue((await Set(new JsonObject { ["has_notes"] = true })).IsError == true);
        Assert.AreEqual(0, _creates + _updates.Count + _adds.Count + _publishes.Count);
    }

    [TestMethod]
    public async Task Inspect_ReportsUnavailableSettingsWithoutLosingTableDetail()
    {
        _fake.OnRetrieveMultiple = _ => throw new InvalidOperationException("Read denied");
        var detail = await new InspectMetadataTool(Connection()).InvokeAsync(resource: "tables", name: Table);
        Assert.IsFalse(detail.IsError == true, detail.GetText());
        var data = detail.StructuredContent!.Value;
        Assert.AreEqual(Table, data.GetProperty("table").GetProperty("logicalName").GetString());
        StringAssert.Contains(data.GetProperty("hint").GetString(), "Could not read virtual_events");
    }

    [TestMethod]
    public async Task Inspect_OnlyQueriesVirtualDetailAndOmitsAbsentMetadata()
    {
        var inspect = new InspectMetadataTool(Connection());
        var detail = await inspect.InvokeAsync(resource: "tables", name: Table);
        Assert.IsFalse(detail.StructuredContent!.Value.GetProperty("table").TryGetProperty("virtual_events", out _));
        var list = await inspect.InvokeAsync(resource: "tables");
        Assert.IsFalse(list.IsError == true, list.GetText());
        _table.TableType = "Standard";
        _table.DataProviderId = null;
        var standard = await inspect.InvokeAsync(resource: "tables", name: Table);
        Assert.IsFalse(standard.StructuredContent!.Value.GetProperty("table").TryGetProperty("virtual_events", out _));
        Assert.AreEqual(1, _reads.Count);
    }
}
