using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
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
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageTable;

[TestClass]
public sealed class VirtualTableSchemaTests
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _entities = null!;
    private Dictionary<string, List<AttributeMetadata>> _attributes = null!;
    private Entity _solutionRow = null!;
    private CreateEntityRequest? _capturedCreateEntity;
    private UpdateEntityRequest? _capturedUpdateEntity;
    private CreateAttributeRequest? _capturedCreateAttribute;
    private List<UpdateAttributeRequest> _capturedUpdateAttributes = null!;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _entities = [];
        _attributes = new(StringComparer.OrdinalIgnoreCase);
        _capturedUpdateAttributes = [];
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

    private ManageSchemaTool NewTool() => new(new SingleConnectionResolver(_fake.Client));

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
        PublishXmlRequest => new PublishXmlResponse(),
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

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    [TestMethod]
    public async Task ManageSchema_Table_CreateVirtualTable_SetsMetadataFlagsAndPrimaryExternalNames()
    {
        var providerId = Guid.NewGuid();
        var dataSourceId = Guid.NewGuid();
        var payload = new JsonObject
        {
            ["display_name"] = "External Order",
            ["display_collection_name"] = "External Orders",
            ["table_type"] = "Virtual",
            ["data_provider_id"] = providerId.ToString(),
            ["data_source_id"] = dataSourceId.ToString(),
            ["external_name"] = "Order",
            ["external_collection_name"] = "Orders",
            ["primary_id_external_name"] = "OrderId",
            ["primary_attribute_external_name"] = "OrderNumber"
        };

        var result = await NewTool().InvokeAsync(
            resource: "table",
            action: "create",
            solution_name: "DevKitSolution",
            payload: payload);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsNotNull(_capturedCreateEntity);
        Assert.AreEqual(OwnershipTypes.OrganizationOwned, _capturedCreateEntity.Entity.OwnershipType);
        Assert.AreEqual(providerId, _capturedCreateEntity.Entity.DataProviderId);
        Assert.AreEqual(dataSourceId, _capturedCreateEntity.Entity.DataSourceId);
        Assert.AreEqual("Order", _capturedCreateEntity.Entity.ExternalName);
        Assert.AreEqual("Orders", _capturedCreateEntity.Entity.ExternalCollectionName);
        Assert.IsFalse(_capturedCreateEntity.HasActivities);
        Assert.IsFalse(_capturedCreateEntity.HasNotes);
        Assert.IsFalse(_capturedCreateEntity.Entity.CanChangeTrackingBeEnabled?.Value);
        Assert.IsFalse(_capturedCreateEntity.Entity.CanCreateCharts?.Value);
        Assert.IsFalse(_capturedCreateEntity.Entity.CanEnableSyncToExternalSearchIndex?.Value);
        Assert.IsFalse(_capturedCreateEntity.Entity.ChangeTrackingEnabled);
        Assert.IsFalse(_capturedCreateEntity.Entity.SyncToExternalSearchIndex);
        Assert.IsFalse(_capturedCreateEntity.Entity.IsAuditEnabled?.Value);
        Assert.IsFalse(_capturedCreateEntity.Entity.IsDuplicateDetectionEnabled?.Value);
        Assert.IsFalse(_capturedCreateEntity.Entity.IsQuickCreateEnabled);
        Assert.IsFalse(_capturedCreateEntity.Entity.IsOfflineInMobileClient?.Value);
        Assert.IsFalse(_capturedCreateEntity.Entity.IsAvailableOffline);
        Assert.IsFalse(_capturedCreateEntity.Entity.IsConnectionsEnabled?.Value);
        Assert.IsFalse(_capturedCreateEntity.Entity.IsValidForQueue?.Value);
        Assert.IsFalse(_capturedCreateEntity.Entity.IsMailMergeEnabled?.Value);
        Assert.AreEqual("OrderNumber", _capturedCreateEntity.PrimaryAttribute.ExternalName);
        Assert.IsFalse(_capturedCreateEntity.PrimaryAttribute.IsAuditEnabled?.Value);

        var pkUpdate = _capturedUpdateAttributes.SingleOrDefault(u => u.Attribute.LogicalName == "ab_externalorderid");
        Assert.IsNotNull(pkUpdate);
        Assert.AreEqual("OrderId", pkUpdate.Attribute.ExternalName);

        var data = result.StructuredContent!.Value;
        Assert.AreEqual("Virtual", data.GetProperty("tableType").GetString());
        Assert.AreEqual("OrganizationOwned", data.GetProperty("ownershipType").GetString());
        Assert.AreEqual(providerId.ToString(), data.GetProperty("dataProviderId").GetString());
        Assert.AreEqual(dataSourceId.ToString(), data.GetProperty("dataSourceId").GetString());
        Assert.AreEqual("Order", data.GetProperty("externalName").GetString());
        Assert.AreEqual("Orders", data.GetProperty("externalCollectionName").GetString());
        Assert.AreEqual("OrderId", data.GetProperty("primaryIdExternalName").GetString());
        Assert.AreEqual("OrderNumber", data.GetProperty("primaryAttributeExternalName").GetString());
    }

    [TestMethod]
    public async Task ManageSchema_Table_CreateVirtualTable_RejectsUserOwnershipAndUnsupportedFlags()
    {
        var providerId = Guid.NewGuid().ToString();

        var userOwned = await NewTool().InvokeAsync(
            resource: "table",
            action: "create",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["display_name"] = "External Order",
                ["display_collection_name"] = "External Orders",
                ["table_type"] = "Virtual",
                ["ownership_type"] = "User",
                ["data_provider_id"] = providerId,
                ["external_name"] = "Order",
                ["external_collection_name"] = "Orders"
            });
        Assert.IsTrue(userOwned.IsError == true);
        StringAssert.Contains(Text(userOwned), "Virtual tables require Organization ownership");

        var auditOn = await NewTool().InvokeAsync(
            resource: "table",
            action: "create",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["display_name"] = "External Order",
                ["display_collection_name"] = "External Orders",
                ["table_type"] = "Virtual",
                ["data_provider_id"] = providerId,
                ["external_name"] = "Order",
                ["external_collection_name"] = "Orders",
                ["is_audit_enabled"] = true
            });
        Assert.IsTrue(auditOn.IsError == true);
        StringAssert.Contains(Text(auditOn), "Virtual tables do not support auditing");

        var missingProvider = await NewTool().InvokeAsync(
            resource: "table",
            action: "create",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["display_name"] = "External Order",
                ["display_collection_name"] = "External Orders",
                ["table_type"] = "Virtual",
                ["external_name"] = "Order",
                ["external_collection_name"] = "Orders"
            });
        Assert.IsTrue(missingProvider.IsError == true);
        StringAssert.Contains(Text(missingProvider), "data_provider_id is required");
    }

    [TestMethod]
    public async Task ManageSchema_Table_UpdateVirtualTable_UpdatesExternalMetadata()
    {
        var oldProvider = Guid.NewGuid();
        var newProvider = Guid.NewGuid();
        var newSource = Guid.NewGuid();
        var existing = new EntityMetadata
        {
            LogicalName = "ab_externalorder",
            SchemaName = "ab_ExternalOrder",
            MetadataId = Guid.NewGuid(),
            OwnershipType = OwnershipTypes.OrganizationOwned,
            DataProviderId = oldProvider,
            ExternalName = "Order",
            ExternalCollectionName = "Orders",
            DisplayName = new Label("External Order", 1033),
            DisplayCollectionName = new Label("External Orders", 1033)
        };
        _entities.Add(existing);

        var result = await NewTool().InvokeAsync(
            resource: "table",
            action: "update",
            name: "ab_externalorder",
            payload: new JsonObject
            {
                ["external_name"] = "SalesOrder",
                ["external_collection_name"] = "SalesOrders",
                ["data_provider_id"] = newProvider.ToString(),
                ["data_source_id"] = newSource.ToString()
            });

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsNotNull(_capturedUpdateEntity);
        Assert.AreEqual("SalesOrder", _capturedUpdateEntity.Entity.ExternalName);
        Assert.AreEqual("SalesOrders", _capturedUpdateEntity.Entity.ExternalCollectionName);
        Assert.AreEqual(newProvider, _capturedUpdateEntity.Entity.DataProviderId);
        Assert.AreEqual(newSource, _capturedUpdateEntity.Entity.DataSourceId);
    }

    [TestMethod]
    public async Task ManageSchema_Table_UpdateVirtualTable_PreservesExternalNamesWhenOmittedOrUnchanged()
    {
        var oldProvider = Guid.NewGuid();
        var newProvider = Guid.Parse("5121f893-c1f9-f111-a2d0-002248ed362e");
        var newSource = Guid.Parse("7ddbb0ac-c1f9-f111-a2d0-70a8a502fdea");
        var existing = new EntityMetadata
        {
            LogicalName = "abiz_entra_application",
            SchemaName = "abiz_Entra_Application",
            MetadataId = Guid.NewGuid(),
            OwnershipType = OwnershipTypes.OrganizationOwned,
            DataProviderId = oldProvider,
            ExternalName = "application",
            ExternalCollectionName = "applications",
            DisplayName = new Label("Entra Application", 1033),
            DisplayCollectionName = new Label("Entra Applications", 1033)
        };
        _entities.Add(existing);

        // 1. Omitted external_name / external_collection_name (and omitted table_type)
        var omittedResult = await NewTool().InvokeAsync(
            resource: "table",
            action: "update",
            name: "abiz_entra_application",
            payload: new JsonObject
            {
                ["display_name"] = "Entra App"
            });

        Assert.IsFalse(omittedResult.IsError == true, Text(omittedResult));
        Assert.IsNotNull(_capturedUpdateEntity);
        Assert.AreEqual("application", _capturedUpdateEntity.Entity.ExternalName);
        Assert.AreEqual("applications", _capturedUpdateEntity.Entity.ExternalCollectionName);
        Assert.AreEqual(oldProvider, _capturedUpdateEntity.Entity.DataProviderId);
        var omittedChanges = JsonDocument.Parse(omittedResult.StructuredContent!.Value.GetRawText()).RootElement.GetProperty("changes");
        Assert.IsTrue(omittedChanges.TryGetProperty("displayName", out _));
        Assert.IsFalse(omittedChanges.TryGetProperty("externalName", out _));

        // 2. Explicitly passed unchanged external_name / external_collection_name while updating provider/source (repro)
        _capturedUpdateEntity = null;
        var unchangedResult = await NewTool().InvokeAsync(
            resource: "table",
            action: "update",
            name: "abiz_entra_application",
            payload: new JsonObject
            {
                ["data_provider_id"] = newProvider.ToString(),
                ["data_source_id"] = newSource.ToString(),
                ["external_name"] = "application",
                ["external_collection_name"] = "applications",
                ["publish"] = true
            });

        Assert.IsFalse(unchangedResult.IsError == true, Text(unchangedResult));
        Assert.IsNotNull(_capturedUpdateEntity);
        Assert.AreEqual("application", _capturedUpdateEntity.Entity.ExternalName);
        Assert.AreEqual("applications", _capturedUpdateEntity.Entity.ExternalCollectionName);
        Assert.AreEqual(newProvider, _capturedUpdateEntity.Entity.DataProviderId);
        Assert.AreEqual(newSource, _capturedUpdateEntity.Entity.DataSourceId);
        var unchangedChanges = JsonDocument.Parse(unchangedResult.StructuredContent!.Value.GetRawText()).RootElement.GetProperty("changes");
        Assert.IsTrue(unchangedChanges.TryGetProperty("dataProviderId", out _));
        Assert.IsTrue(unchangedChanges.TryGetProperty("dataSourceId", out _));
        Assert.IsFalse(unchangedChanges.TryGetProperty("externalName", out _));
    }

    [TestMethod]
    public async Task ManageSchema_Column_VirtualTable_CreateAndUpdateExternalNameAndValidation()
    {
        var virtualEntity = new EntityMetadata
        {
            LogicalName = "ab_externalorder",
            SchemaName = "ab_ExternalOrder",
            MetadataId = Guid.NewGuid(),
            OwnershipType = OwnershipTypes.OrganizationOwned,
            DataProviderId = Guid.NewGuid(),
            ExternalName = "Order",
            ExternalCollectionName = "Orders",
            DisplayName = new Label("External Order", 1033)
        };
        var pkAttr = new UniqueIdentifierAttributeMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "ab_externalorderid",
            SchemaName = "ab_ExternalOrderId",
            ExternalName = "OldOrderId"
        };
        _entities.Add(virtualEntity);
        _attributes["ab_externalorder"] = [pkAttr];

        // Create column without external_name -> rejected
        var missingExt = await NewTool().InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "ab_externalorder",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["display_name"] = "External Code",
                ["attribute_type"] = "string"
            });
        Assert.IsTrue(missingExt.IsError == true);
        StringAssert.Contains(Text(missingExt), "external_name is required");

        // Create column with is_secured=true -> rejected
        var securedErr = await NewTool().InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "ab_externalorder",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["display_name"] = "External Code",
                ["attribute_type"] = "string",
                ["external_name"] = "OrderCode",
                ["is_secured"] = true
            });
        Assert.IsTrue(securedErr.IsError == true);
        StringAssert.Contains(Text(securedErr), "field-level security");

        // Create column with external_name -> succeeds with IsAuditEnabled=false and ExternalName set
        var created = await NewTool().InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "ab_externalorder",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["display_name"] = "External Code",
                ["attribute_type"] = "string",
                ["external_name"] = "OrderCode"
            });
        Assert.IsFalse(created.IsError == true, Text(created));
        Assert.IsNotNull(_capturedCreateAttribute);
        Assert.AreEqual("OrderCode", _capturedCreateAttribute.Attribute.ExternalName);
        Assert.IsFalse(_capturedCreateAttribute.Attribute.IsAuditEnabled?.Value);
        Assert.AreEqual("OrderCode", created.StructuredContent!.Value.GetProperty("externalName").GetString());

        // Update Primary Key external_name -> succeeds
        var updatedPk = await NewTool().InvokeAsync(
            resource: "column",
            action: "update",
            entity_name: "ab_externalorder",
            name: "ab_externalorderid",
            payload: new JsonObject { ["external_name"] = "NewOrderId" });
        Assert.IsFalse(updatedPk.IsError == true, Text(updatedPk));
        var pkUpdate = _capturedUpdateAttributes.SingleOrDefault(u => u.Attribute.LogicalName == "ab_externalorderid");
        Assert.IsNotNull(pkUpdate);
        Assert.AreEqual("NewOrderId", pkUpdate.Attribute.ExternalName);
    }

    [TestMethod]
    public async Task ElasticTable_ColumnCreateUpsertAndTableUpdate_NotMisclassifiedAsVirtual()
    {
        var elasticProviderId = new Guid("1d9bde74-9ebd-4da9-8ff5-aa74945b9f74");
        var elasticSourceId = new Guid("19897b6e-b2c2-461c-8f32-5a2413028030");

        var elasticEntity = new EntityMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "abiz_portal_log",
            SchemaName = "abiz_portal_log",
            TableType = "Elastic",
            DataProviderId = elasticProviderId,
            DataSourceId = elasticSourceId,
            DisplayName = new Label("Portal Log", 1033)
        };
        _entities.Add(elasticEntity);
        _attributes["abiz_portal_log"] = [];

        // Even if TableType is null, Microsoft's Elastic DataProviderId must resolve as Elastic (not Virtual)
        var elasticByProviderOnly = new EntityMetadata
        {
            LogicalName = "abiz_portal_log_partial",
            DataProviderId = elasticProviderId,
            DataSourceId = elasticSourceId
        };
        Assert.AreEqual("Elastic", GetTablesTool.ResolveTableType(elasticEntity));
        Assert.IsFalse(GetTablesTool.IsVirtualTable(elasticEntity));
        Assert.AreEqual("Elastic", GetTablesTool.ResolveTableType(elasticByProviderOnly));
        Assert.IsFalse(GetTablesTool.IsVirtualTable(elasticByProviderOnly));

        // Create string column on Elastic table WITHOUT external_name -> succeeds
        var created = await NewTool().InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "abiz_portal_log",
            name: "ab_employee_code",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["attribute_type"] = "string",
                ["schema_name"] = "ab_employee_code",
                ["display_name"] = "Employee Code",
                ["description"] = "Employee code (e.g., HSAPVN005).",
                ["format"] = "Text",
                ["max_length"] = 100,
                ["publish"] = false
            });
        Assert.IsFalse(created.IsError == true, Text(created));
        Assert.IsNotNull(_capturedCreateAttribute);
        Assert.IsNull(_capturedCreateAttribute.Attribute.ExternalName);

        // Upsert column on Elastic table WITHOUT external_name -> succeeds
        _capturedCreateAttribute = null;
        var upserted = await NewTool().InvokeAsync(
            resource: "column",
            action: "upsert",
            entity_name: "abiz_portal_log",
            name: "ab_retry_count",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["attribute_type"] = "integer",
                ["schema_name"] = "ab_retry_count",
                ["display_name"] = "Retry Count",
                ["publish"] = false
            });
        Assert.IsFalse(upserted.IsError == true, Text(upserted));
        Assert.IsNotNull(_capturedCreateAttribute);
        Assert.IsNull(_capturedCreateAttribute.Attribute.ExternalName);

        // Passing external_name on Elastic table is rejected (not a Virtual table)
        var withExt = await NewTool().InvokeAsync(
            resource: "column",
            action: "create",
            entity_name: "abiz_portal_log",
            solution_name: "DevKitSolution",
            payload: new JsonObject
            {
                ["attribute_type"] = "string",
                ["display_name"] = "Should Reject ExternalName",
                ["external_name"] = "ext_col"
            });
        Assert.IsTrue(withExt.IsError == true);
        StringAssert.Contains(Text(withExt), "not a Virtual table");

        // Table update on Elastic table rejects Virtual-only properties
        var tableVirtualProp = await NewTool().InvokeAsync(
            resource: "table",
            action: "update",
            entity_name: "abiz_portal_log",
            payload: new JsonObject { ["external_name"] = "ext_log" });
        Assert.IsTrue(tableVirtualProp.IsError == true);
        StringAssert.Contains(Text(tableVirtualProp), "not a Virtual table");

        // Table update on Elastic table succeeds for normal properties (display_name)
        var tableUpdated = await NewTool().InvokeAsync(
            resource: "table",
            action: "update",
            entity_name: "abiz_portal_log",
            payload: new JsonObject { ["display_name"] = "Portal Audit Log", ["publish"] = false });
        Assert.IsFalse(tableUpdated.IsError == true, Text(tableUpdated));
    }

    [TestMethod]
    public void ManageSchema_InputSchema_IncludesVirtualTableTypeAndVirtualProperties()
    {
        var tool = new Tool
        {
            Name = "manage_schema",
            InputSchema = JsonDocument.Parse("""{"type":"object","properties":{"resource":{"type":"string"},"action":{"type":"string"},"payload":{"type":"object"}}}""").RootElement
        };
        McpInputSchemaEnricher.Enrich(tool);
        var payloadProps = tool.InputSchema.GetProperty("properties").GetProperty("payload").GetProperty("properties");
        var tableTypes = payloadProps.GetProperty("table_type").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToList();
        CollectionAssert.Contains(tableTypes, "Virtual");
        Assert.IsTrue(payloadProps.TryGetProperty("data_provider_id", out _));
        Assert.IsTrue(payloadProps.TryGetProperty("data_source_id", out _));
        Assert.IsTrue(payloadProps.TryGetProperty("external_name", out _));
        Assert.IsTrue(payloadProps.TryGetProperty("external_collection_name", out _));
        Assert.IsTrue(payloadProps.TryGetProperty("primary_id_external_name", out _));
        Assert.IsTrue(payloadProps.TryGetProperty("primary_attribute_external_name", out _));
        var actions = tool.InputSchema.GetProperty("properties").GetProperty("action").GetProperty("enum");
        Assert.IsTrue(actions.EnumerateArray().Any(a => a.GetString() == "virtual_events"));
        foreach (var flag in new[] { "on_external_created", "on_external_updated", "on_external_deleted" })
            Assert.AreEqual("boolean", payloadProps.GetProperty(flag).GetProperty("type").GetString());
    }

    private sealed class SingleConnectionResolver(IOrganizationService service) : IMcpConnectionResolver
    {
        private readonly ConnectionBundle _bundle = new(
            "1", null!, false, null!, service, null!, new StubConnectionInfo(), null!, null!, null);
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
