using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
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
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageTable;

[TestClass]
public sealed class InteractiveExperienceMetadataTests
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _entities = null!;
    private Dictionary<string, List<AttributeMetadata>> _attributes = null!;
    private Entity _solutionRow = null!;
    private CreateEntityRequest? _capturedCreateEntity;
    private UpdateEntityRequest? _capturedUpdateEntity;
    private CreateAttributeRequest? _capturedCreateAttribute;
    private List<UpdateAttributeRequest> _capturedUpdateAttributes = null!;
    private List<PublishXmlRequest> _capturedPublishes = null!;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _entities = [];
        _attributes = new(StringComparer.OrdinalIgnoreCase);
        _capturedUpdateAttributes = [];
        _capturedPublishes = [];
        _solutionRow = new Entity("solution", Guid.NewGuid())
        {
            ["friendlyname"] = "DevKit Solution",
            ["uniquename"] = "DevKitSolution",
            ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
        };
        _fake.OnExecute = ExecuteHandler;
        _fake.OnRetrieveMultiple = RetrieveMultipleHandler;
        _fake.OnRetrieve = (entityName, id, _) =>
            entityName == "publisher"
                ? new Entity("publisher", id)
                {
                    ["customizationprefix"] = "ab",
                    ["customizationoptionvalueprefix"] = 10000
                }
                : throw new InvalidOperationException($"Unexpected retrieve of '{entityName}'");
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private ManageSchemaTool NewSchemaTool() => new(new SingleConnectionResolver(_fake.Client));
    private InspectMetadataTool NewInspectTool() => new(new SingleConnectionResolver(_fake.Client));

    private OrganizationResponse ExecuteHandler(OrganizationRequest request) => request switch
    {
        RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
        {
            Results = { ["EntityMetadata"] = _entities.ToArray() }
        },
        RetrieveEntityRequest r => new RetrieveEntityResponse
        {
            Results = { ["EntityMetadata"] = BuildEntityWithAttributes(r.LogicalName) }
        },
        CreateEntityRequest c => HandleCreateEntity(c),
        UpdateEntityRequest u => HandleUpdateEntity(u),
        CreateAttributeRequest ca => HandleCreateAttribute(ca),
        RetrieveAttributeRequest ra => HandleRetrieveAttribute(ra),
        UpdateAttributeRequest ua => HandleUpdateAttribute(ua),
        PublishXmlRequest p => HandlePublish(p),
        AddSolutionComponentRequest => new AddSolutionComponentResponse(),
        _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
    };

    private EntityMetadata BuildEntityWithAttributes(string logicalName)
    {
        var entity = _entities.FirstOrDefault(e => e.LogicalName.Equals(logicalName, StringComparison.OrdinalIgnoreCase))
            ?? new EntityMetadata { LogicalName = logicalName };
        if (_attributes.TryGetValue(logicalName, out var attrs))
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(entity, attrs.ToArray());
        return entity;
    }

    private CreateEntityResponse HandleCreateEntity(CreateEntityRequest c)
    {
        _capturedCreateEntity = c;
        var entityId = Guid.NewGuid();
        var logical = c.Entity.LogicalName;
        var pkLogical = $"{logical}id";
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.MetadataId))!.SetValue(c.Entity, entityId);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(c.Entity, pkLogical);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(c.Entity, c.PrimaryAttribute.LogicalName);
        _entities.Add(c.Entity);
        _attributes[logical] =
        [
            new UniqueIdentifierAttributeMetadata
            {
                MetadataId = Guid.NewGuid(),
                LogicalName = pkLogical,
                SchemaName = $"{c.Entity.SchemaName}Id"
            },
            c.PrimaryAttribute
        ];
        var resp = new CreateEntityResponse();
        resp.Results["EntityId"] = entityId;
        return resp;
    }

    private UpdateEntityResponse HandleUpdateEntity(UpdateEntityRequest u)
    {
        _capturedUpdateEntity = u;
        return new UpdateEntityResponse();
    }

    private CreateAttributeResponse HandleCreateAttribute(CreateAttributeRequest ca)
    {
        _capturedCreateAttribute = ca;
        var id = Guid.NewGuid();
        ca.Attribute.MetadataId = id;
        if (!_attributes.TryGetValue(ca.EntityName, out var list))
            _attributes[ca.EntityName] = list = [];
        list.Add(ca.Attribute);
        var resp = new CreateAttributeResponse();
        resp.Results["AttributeId"] = id;
        return resp;
    }

    private RetrieveAttributeResponse HandleRetrieveAttribute(RetrieveAttributeRequest ra)
    {
        var attr = _attributes.TryGetValue(ra.EntityLogicalName, out var list)
            ? list.FirstOrDefault(a => a.LogicalName.Equals(ra.LogicalName, StringComparison.OrdinalIgnoreCase))
            : null;
        return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = attr! } };
    }

    private UpdateAttributeResponse HandleUpdateAttribute(UpdateAttributeRequest ua)
    {
        _capturedUpdateAttributes.Add(ua);
        return new UpdateAttributeResponse();
    }

    private PublishXmlResponse HandlePublish(PublishXmlRequest p)
    {
        _capturedPublishes.Add(p);
        return new PublishXmlResponse();
    }

    private EntityCollection RetrieveMultipleHandler(QueryBase query)
    {
        if (query is QueryExpression qe)
        {
            if (qe.EntityName == "solution")
                return new EntityCollection([_solutionRow]);
            if (qe.EntityName == "organization")
                return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);
        }
        return new EntityCollection();
    }

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    [TestMethod]
    public async Task InspectMetadata_Tables_ExposesInteractiveFlagsByDetailLevel()
    {
        var colEnabled = TestMetadata.String("ab_category", "Category");
        colEnabled.IsSortableEnabled = new BooleanManagedProperty(true);
        colEnabled.IsGlobalFilterEnabled = new BooleanManagedProperty(true);

        var colDisabled = TestMetadata.String("ab_notes", "Notes");
        colDisabled.IsSortableEnabled = new BooleanManagedProperty(false);
        colDisabled.IsGlobalFilterEnabled = new BooleanManagedProperty(false);

        var entity = TestMetadata.Entity("ab_ticket", "Ticket", colEnabled, colDisabled);
        entity.IsInteractionCentricEnabled = true;
        entity.IsSLAEnabled = true;
        entity.HasNotes = false;
        entity.IsValidForQueue = new BooleanManagedProperty(true);
        _entities.Add(entity);
        _attributes["ab_ticket"] = [colEnabled, colDisabled];

        var entityDisabled = TestMetadata.Entity("ab_plain", "Plain");
        entityDisabled.IsInteractionCentricEnabled = null;
        _entities.Add(entityDisabled);

        // compact: omits both isInteractionCentricEnabled and isGlobalFilterEnabled
        var compact = await NewInspectTool().InvokeAsync(resource: "tables", name: "ab_ticket", detail_level: "compact");
        Assert.IsFalse(compact.IsError == true, Text(compact));
        var compactTable = Structured(compact).GetProperty("table");
        Assert.IsFalse(compactTable.TryGetProperty("isInteractionCentricEnabled", out _));
        var compactCat = compactTable.GetProperty("attributes").EnumerateArray()
            .First(a => a.GetProperty("logicalName").GetString() == "ab_category");
        Assert.IsFalse(compactCat.TryGetProperty("isGlobalFilterEnabled", out _));

        // standard: includes isInteractionCentricEnabled on table, omits isGlobalFilterEnabled on attributes
        var standard = await NewInspectTool().InvokeAsync(resource: "tables", name: "ab_ticket", detail_level: "standard");
        Assert.IsFalse(standard.IsError == true, Text(standard));
        var standardTable = Structured(standard).GetProperty("table");
        Assert.IsTrue(standardTable.GetProperty("isInteractionCentricEnabled").GetBoolean());
        var capabilities = standardTable.GetProperty("capabilities");
        Assert.AreEqual(9, capabilities.EnumerateObject().Count());
        Assert.IsTrue(capabilities.GetProperty("is_sla_enabled").GetBoolean());
        Assert.IsTrue(capabilities.GetProperty("is_queues_enabled").GetBoolean());
        Assert.IsFalse(capabilities.GetProperty("has_notes").GetBoolean());
        var standardCat = standardTable.GetProperty("attributes").EnumerateArray()
            .First(a => a.GetProperty("logicalName").GetString() == "ab_category");
        Assert.IsFalse(standardCat.TryGetProperty("isGlobalFilterEnabled", out _));
        Assert.IsFalse(standardCat.TryGetProperty("isSortable", out _));

        // standard with null IsInteractionCentricEnabled emits false
        var plainStd = await NewInspectTool().InvokeAsync(resource: "tables", name: "ab_plain", detail_level: "standard");
        Assert.IsFalse(plainStd.IsError == true, Text(plainStd));
        Assert.IsFalse(Structured(plainStd).GetProperty("table").GetProperty("isInteractionCentricEnabled").GetBoolean());

        // full: includes both table.isInteractionCentricEnabled and attribute.isGlobalFilterEnabled alongside isSortable
        var full = await NewInspectTool().InvokeAsync(resource: "tables", name: "ab_ticket", detail_level: "full");
        Assert.IsFalse(full.IsError == true, Text(full));
        var fullTable = Structured(full).GetProperty("table");
        Assert.IsTrue(fullTable.GetProperty("isInteractionCentricEnabled").GetBoolean());
        var fullAttrs = fullTable.GetProperty("attributes").EnumerateArray().ToList();
        var fullCat = fullAttrs.First(a => a.GetProperty("logicalName").GetString() == "ab_category");
        Assert.IsTrue(fullCat.GetProperty("isSortable").GetBoolean());
        Assert.IsTrue(fullCat.GetProperty("isGlobalFilterEnabled").GetBoolean());
        var fullNotes = fullAttrs.First(a => a.GetProperty("logicalName").GetString() == "ab_notes");
        Assert.IsFalse(fullNotes.GetProperty("isSortable").GetBoolean());
        Assert.IsFalse(fullNotes.GetProperty("isGlobalFilterEnabled").GetBoolean());
    }

    [TestMethod]
    public async Task ManageSchema_Table_CreateUpdateUpsert_SetsIsInteractionCentricEnabledAndPublishes()
    {
        // CREATE
        var createResult = await NewSchemaTool().InvokeAsync(
            resource: "table",
            action: "create",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["display_name"] = "Support Case",
                ["display_collection_name"] = "Support Cases",
                ["is_interaction_centric_enabled"] = true
            });
        Assert.IsFalse(createResult.IsError == true, Text(createResult));
        Assert.IsNotNull(_capturedCreateEntity);
        Assert.AreEqual(true, _capturedCreateEntity.Entity.IsInteractionCentricEnabled);
        Assert.IsTrue(Structured(createResult).GetProperty("published").GetBoolean());
        Assert.IsTrue(_capturedPublishes.Count >= 1);

        var createdLogical = _capturedCreateEntity.Entity.LogicalName;

        // UPDATE (true -> true: no-op)
        _capturedUpdateEntity = null;
        var noopResult = await NewSchemaTool().InvokeAsync(
            resource: "table",
            action: "update",
            name: createdLogical,
            payload: new JsonObject
            {
                ["is_interaction_centric_enabled"] = true
            });
        Assert.IsFalse(noopResult.IsError == true, Text(noopResult));
        Assert.IsNull(_capturedUpdateEntity);
        Assert.AreEqual("not_executed", Structured(noopResult).GetProperty("status").GetString());

        // UPSERT (true -> false: reversible toggle)
        var publishCountBefore = _capturedPublishes.Count;
        var disableResult = await NewSchemaTool().InvokeAsync(
            resource: "table",
            action: "upsert",
            name: createdLogical,
            payload: new JsonObject
            {
                ["is_interaction_centric_enabled"] = false
            });
        Assert.IsFalse(disableResult.IsError == true, Text(disableResult));
        Assert.IsNotNull(_capturedUpdateEntity);
        Assert.AreEqual(false, _capturedUpdateEntity.Entity.IsInteractionCentricEnabled);
        Assert.AreEqual("updated", Structured(disableResult).GetProperty("status").GetString());
        Assert.IsTrue(Structured(disableResult).GetProperty("published").GetBoolean());
        Assert.IsTrue(_capturedPublishes.Count > publishCountBefore);
        var change = Structured(disableResult).GetProperty("changes").GetProperty("isInteractionCentricEnabled");
        Assert.AreEqual("true", change.GetProperty("oldValue").GetString());
        Assert.AreEqual("false", change.GetProperty("newValue").GetString());

        // UPDATE (false -> true)
        _entities.First(e => e.LogicalName == createdLogical).IsInteractionCentricEnabled = false;
        _capturedUpdateEntity = null;
        publishCountBefore = _capturedPublishes.Count;
        var enableResult = await NewSchemaTool().InvokeAsync(
            resource: "table",
            action: "update",
            name: createdLogical,
            payload: new JsonObject
            {
                ["is_interaction_centric_enabled"] = true
            });
        Assert.IsFalse(enableResult.IsError == true, Text(enableResult));
        Assert.IsNotNull(_capturedUpdateEntity);
        Assert.AreEqual(true, _capturedUpdateEntity.Entity.IsInteractionCentricEnabled);
        Assert.IsTrue(Structured(enableResult).GetProperty("published").GetBoolean());
        Assert.IsTrue(_capturedPublishes.Count > publishCountBefore);
    }

    [TestMethod]
    public async Task ManageSchema_Column_CreateUpdateUpsert_SetsIsGlobalFilterEnabledAndPublishes()
    {
        var entity = TestMetadata.Entity("ab_ticket", "Ticket");
        entity.MetadataId = Guid.NewGuid();
        _entities.Add(entity);
        _attributes["ab_ticket"] = [];

        // CREATE with is_global_filter_enabled and is_sortable
        var createResult = await NewSchemaTool().InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "ab_ticket",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["attribute_type"] = "string",
                ["display_name"] = "Region",
                ["is_sortable"] = true,
                ["is_global_filter_enabled"] = true
            });
        Assert.IsFalse(createResult.IsError == true, Text(createResult));
        Assert.IsNotNull(_capturedCreateAttribute);
        Assert.AreEqual(true, _capturedCreateAttribute.Attribute.IsSortableEnabled?.Value);
        Assert.AreEqual(true, _capturedCreateAttribute.Attribute.IsGlobalFilterEnabled?.Value);
        Assert.IsTrue(Structured(createResult).GetProperty("published").GetBoolean());
        Assert.IsTrue(_capturedPublishes.Count >= 1);

        var colLogical = _capturedCreateAttribute.Attribute.LogicalName;

        // UPDATE (true -> false)
        _capturedUpdateAttributes.Clear();
        var publishCountBefore = _capturedPublishes.Count;
        var disableResult = await NewSchemaTool().InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: "ab_ticket",
            name: colLogical,
            payload: new JsonObject
            {
                ["is_global_filter_enabled"] = false
            });
        Assert.IsFalse(disableResult.IsError == true, Text(disableResult));
        Assert.AreEqual(1, _capturedUpdateAttributes.Count);
        Assert.AreEqual(false, _capturedUpdateAttributes[0].Attribute.IsGlobalFilterEnabled?.Value);
        Assert.IsTrue(Structured(disableResult).GetProperty("published").GetBoolean());
        Assert.IsTrue(_capturedPublishes.Count > publishCountBefore);

        // UPSERT (false -> true)
        _capturedUpdateAttributes.Clear();
        publishCountBefore = _capturedPublishes.Count;
        var enableResult = await NewSchemaTool().InvokeAsync(
            resource: "column",
            action: "upsert",
            entity_name: "ab_ticket",
            name: colLogical,
            payload: new JsonObject
            {
                ["is_global_filter_enabled"] = true
            });
        Assert.IsFalse(enableResult.IsError == true, Text(enableResult));
        Assert.AreEqual(1, _capturedUpdateAttributes.Count);
        Assert.AreEqual(true, _capturedUpdateAttributes[0].Attribute.IsGlobalFilterEnabled?.Value);
        Assert.IsTrue(Structured(enableResult).GetProperty("published").GetBoolean());
        Assert.IsTrue(_capturedPublishes.Count > publishCountBefore);

        // UPDATE (true -> true: no-op)
        _capturedUpdateAttributes.Clear();
        var noopResult = await NewSchemaTool().InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: "ab_ticket",
            name: colLogical,
            payload: new JsonObject
            {
                ["is_global_filter_enabled"] = true
            });
        Assert.AreEqual(0, _capturedUpdateAttributes.Count);
    }

    [TestMethod]
    public void ColumnFlags_IsGlobalFilterEnabled_ApplyAndTryApplyForUpdate()
    {
        var attr = new StringAttributeMetadata { LogicalName = "ab_x" };
        var flagsNull = new ColumnFlags(AttributeRequiredLevel.None, null, null, null, null);
        flagsNull.Apply(attr);
        Assert.IsNull(attr.IsGlobalFilterEnabled);

        var flagsTrue = new ColumnFlags(AttributeRequiredLevel.None, null, null, null, null, isGlobalFilterEnabled: true);
        flagsTrue.Apply(attr);
        Assert.AreEqual(true, attr.IsGlobalFilterEnabled?.Value);

        var changes = new List<string>();
        var structured = new Dictionary<string, UpdateAttributeChange>();
        Assert.AreEqual(0, new ColumnFlags(AttributeRequiredLevel.None, null, null, null, null, requiredLevelExplicit: false, isGlobalFilterEnabled: true)
            .TryApplyForUpdate(attr, changes, structured));

        Assert.AreEqual(1, new ColumnFlags(AttributeRequiredLevel.None, null, null, null, null, requiredLevelExplicit: false, isGlobalFilterEnabled: false)
            .TryApplyForUpdate(attr, changes, structured));
        Assert.AreEqual(false, attr.IsGlobalFilterEnabled?.Value);
        Assert.AreEqual("true", structured["isGlobalFilterEnabled"].OldValue);
        Assert.AreEqual("false", structured["isGlobalFilterEnabled"].NewValue);
    }

    private sealed class SingleConnectionResolver(IOrganizationServiceAsync2 service) : IMcpConnectionResolver
    {
        private readonly ConnectionBundle _bundle = new(
            "1", null!, false, null!, service, service, new StubConnectionInfo(), null!, new MetadataService(service), null);
        public string StartupEnvId => "1";
        public Task<ConnectionBundle> ResolveAsync(string? env, System.Threading.CancellationToken cancellationToken = default) =>
            Task.FromResult(_bundle);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() =>
            [new ConnectionGroupInfo { Env = "1", Alias = "dev", IsStartupDefault = true, DryRun = false }];
        public IDisposable BeginInvocation() => new NoopLease();
        private sealed class NoopLease : IDisposable { public void Dispose() { } }
        private sealed class StubConnectionInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://test.crm.dynamics.com");
            public string ConnectedOrgFriendlyName => "Test";
            public string ConnectedOrgUniqueName => "test";
            public Version ConnectedOrgVersion => new(9, 2);
            public Guid TenantId => Guid.Empty;
            public string EnvironmentId => "test-env";
        }
    }
}
