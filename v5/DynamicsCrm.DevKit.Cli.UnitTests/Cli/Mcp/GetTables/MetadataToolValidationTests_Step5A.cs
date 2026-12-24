#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetTables;

[TestClass]
public sealed class MetadataToolValidationTests_Step5A
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _entities = null!;
    private List<Entity> _providers = null!;
    private List<Entity> _systemDataSources = null!;
    private Dictionary<string, List<Entity>> _customDataSourceTables = null!;
    private HashSet<string> _accessDeniedTables = null!;
    private List<QueryExpression> _observedQueries = null!;
    private List<string> _writeCalls = null!;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _entities = new List<EntityMetadata>();
        _providers = new List<Entity>();
        _systemDataSources = new List<Entity>();
        _customDataSourceTables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase);
        _accessDeniedTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _observedQueries = new List<QueryExpression>();
        _writeCalls = new List<string>();

        _fake.OnCreate = e => { _writeCalls.Add($"Create:{e.LogicalName}"); return Guid.NewGuid(); };
        _fake.OnUpdate = e => _writeCalls.Add($"Update:{e.LogicalName}");
        _fake.OnDelete = (name, id) => _writeCalls.Add($"Delete:{name}:{id}");

        _fake.OnExecute = request =>
        {
            if (request is RetrieveAllEntitiesRequest)
            {
                return new RetrieveAllEntitiesResponse
                {
                    Results = { ["EntityMetadata"] = _entities.ToArray() }
                };
            }
            _writeCalls.Add($"Execute:{request.RequestName}");
            throw new InvalidOperationException($"Unexpected execute request '{request.RequestName}'");
        };

        _fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            _observedQueries.Add(qe);

            if (_accessDeniedTables.Contains(qe.EntityName))
            {
                throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault
                    {
                        ErrorCode = unchecked((int)0x80040220),
                        Message = $"SecLib::AccessCheckEx2 failed. Principal user is missing prvRead{qe.EntityName} privilege."
                    },
                    new FaultReason($"Access is denied on {qe.EntityName}"));
            }

            if (string.Equals(qe.EntityName, "entitydataprovider", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection(_providers);

            if (string.Equals(qe.EntityName, "entitydatasource", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection(_systemDataSources);

            if (_customDataSourceTables.TryGetValue(qe.EntityName, out var rows))
                return new EntityCollection(rows);

            return new EntityCollection();
        };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static void SetProp(EntityMetadata meta, string propertyName, object? value) =>
        typeof(EntityMetadata).GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(meta, value);

    private static EntityMetadata MakeDataSourceTableMeta(string logicalName, string displayName, Guid metadataId, string primaryId, string primaryName)
    {
        var meta = TestMetadata.Entity(logicalName, displayName);
        meta.MetadataId = metadataId;
        SetProp(meta, nameof(EntityMetadata.PrimaryIdAttribute), primaryId);
        SetProp(meta, nameof(EntityMetadata.PrimaryNameAttribute), primaryName);
        return meta;
    }

    private static EntityMetadata MakeVirtualTableMeta(string logicalName, string displayName, Guid metadataId, Guid? providerId, Guid? dataSourceId)
    {
        var meta = TestMetadata.Entity(logicalName, displayName);
        meta.MetadataId = metadataId;
        meta.TableType = "Virtual";
        meta.DataProviderId = providerId;
        meta.DataSourceId = dataSourceId;
        return meta;
    }

    // ── L256.3: Provider P1 with 2 sources S1 & S2, 4-part separation, zero secrets, zero writes ──

    [TestMethod]
    public void VirtualProviders_ProviderWithTwoSources_SeparatesAllFourComponentsAndNeverLeaksSecrets()
    {
        var p1Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var dsTableMetaId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var s1Id = Guid.Parse("33333333-3333-3333-3333-333333333331");
        var s2Id = Guid.Parse("33333333-3333-3333-3333-333333333332");
        var retrievePluginId = Guid.Parse("44444444-4444-4444-4444-444444444401");
        var retrieveMultiplePluginId = Guid.Parse("44444444-4444-4444-4444-444444444402");
        var createPluginId = Guid.Parse("44444444-4444-4444-4444-444444444403");
        var vt1MetaId = Guid.Parse("55555555-5555-5555-5555-555555555501");
        var vt2MetaId = Guid.Parse("55555555-5555-5555-5555-555555555502");

        _entities.Add(MakeDataSourceTableMeta("msdyn_odata4datasource", "OData v4 Data Source", dsTableMetaId, "msdyn_odata4datasourceid", "msdyn_name"));
        _entities.Add(MakeVirtualTableMeta("dev_extorder", "External Order", vt1MetaId, p1Id, s1Id));
        _entities.Add(MakeVirtualTableMeta("dev_extinvoice", "External Invoice", vt2MetaId, p1Id, s2Id));

        _providers.Add(new Entity("entitydataprovider", p1Id)
        {
            ["entitydataproviderid"] = p1Id,
            ["name"] = "OData v4 Data Provider (P1)",
            ["description"] = "Built-in OData v4 provider",
            ["datasourcelogicalname"] = "msdyn_odata4datasource",
            ["retrieveplugin"] = retrievePluginId,
            ["retrievemultipleplugin"] = retrieveMultiplePluginId,
            ["createplugin"] = createPluginId,
            ["ismanaged"] = true
        });

        // Simulate data source rows containing sensitive fields that MUST NEVER leak.
        _customDataSourceTables["msdyn_odata4datasource"] =
        [
            new Entity("msdyn_odata4datasource", s1Id)
            {
                ["msdyn_odata4datasourceid"] = s1Id,
                ["msdyn_name"] = "ERP OData Source S1 https://svcuser:SuperSecretPass!@erp.internal/odata",
                ["connectionstring"] = "Server=erp.internal;Password=TOP_SECRET_CONN_1;",
                ["clientsecret"] = "SUPER_SECRET_CLIENT_1",
                ["apikey"] = "API_KEY_LEAK_TEST_1",
                ["token"] = "BEARER_TOKEN_1"
            },
            new Entity("msdyn_odata4datasource", s2Id)
            {
                ["msdyn_odata4datasourceid"] = s2Id,
                ["msdyn_name"] = "Billing OData Source S2",
                ["password"] = "TOP_SECRET_PASS_2",
                ["connectiondefinitionsecrets"] = "{\"secret\":\"DO_NOT_LEAK\"}"
            }
        ];

        var result = VirtualProviderInspector.Inspect(
            _fake.Client,
            name: null,
            filter: null,
            maxRecords: null,
            options: McpPayload.From(new JsonObject { ["action"] = "list_providers", ["provider_id"] = p1Id.ToString("D") }),
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, _writeCalls.Count, "VirtualProviderInspector must never issue write requests.");

        var rawJson = result.StructuredContent!.Value.GetRawText();
        // Verify zero secret leakage
        Assert.IsFalse(rawJson.Contains("TOP_SECRET", StringComparison.OrdinalIgnoreCase), rawJson);
        Assert.IsFalse(rawJson.Contains("SUPER_SECRET", StringComparison.OrdinalIgnoreCase), rawJson);
        Assert.IsFalse(rawJson.Contains("API_KEY_LEAK", StringComparison.OrdinalIgnoreCase), rawJson);
        Assert.IsFalse(rawJson.Contains("BEARER_TOKEN", StringComparison.OrdinalIgnoreCase), rawJson);
        Assert.IsFalse(rawJson.Contains("DO_NOT_LEAK", StringComparison.OrdinalIgnoreCase), rawJson);
        Assert.IsFalse(rawJson.Contains("SuperSecretPass!", StringComparison.OrdinalIgnoreCase), rawJson);
        StringAssert.Contains(rawJson, "[REDACTED]@erp.internal/odata");

        // Verify ColumnSets never requested AllColumns or secret columns
        foreach (var q in _observedQueries)
        {
            Assert.IsFalse(q.ColumnSet.AllColumns, $"Query on {q.EntityName} must not use ColumnSet(true).");
            foreach (var col in q.ColumnSet.Columns)
            {
                Assert.IsFalse(col.Contains("secret", StringComparison.OrdinalIgnoreCase), $"Query requested secret column {col}");
                Assert.IsFalse(col.Contains("password", StringComparison.OrdinalIgnoreCase), $"Query requested password column {col}");
                Assert.IsFalse(col.Contains("connectionstring", StringComparison.OrdinalIgnoreCase), $"Query requested connectionstring column {col}");
            }
        }

        var root = Structured(result);
        Assert.AreEqual("list_providers", root.GetProperty("action").GetString());
        Assert.AreEqual(1, root.GetProperty("count").GetInt32());

        var provider = root.GetProperty("providers")[0];
        // 1. Provider identity
        Assert.AreEqual(p1Id, provider.GetProperty("providerId").GetGuid());
        Assert.AreEqual("OData v4 Data Provider (P1)", provider.GetProperty("name").GetString());

        // 2. Data source table identity (distinct from provider & records)
        Assert.AreEqual("msdyn_odata4datasource", provider.GetProperty("dataSourceTableLogicalName").GetString());
        Assert.AreEqual(dsTableMetaId, provider.GetProperty("dataSourceTableMetadataId").GetGuid());
        var dsTable = provider.GetProperty("dataSourceTable");
        Assert.AreEqual("msdyn_odata4datasource", dsTable.GetProperty("logicalName").GetString());
        Assert.AreEqual(dsTableMetaId, dsTable.GetProperty("metadataId").GetGuid());

        // 3. Registered plugin handlers (separated from data source table & records)
        var handlers = provider.GetProperty("pluginHandlers");
        Assert.AreEqual(retrievePluginId, handlers.GetProperty("retrievePluginId").GetGuid());
        Assert.AreEqual(retrieveMultiplePluginId, handlers.GetProperty("retrieveMultiplePluginId").GetGuid());
        Assert.AreEqual(createPluginId, handlers.GetProperty("createPluginId").GetGuid());
        Assert.AreEqual(3, handlers.GetProperty("registeredCount").GetInt32());
        Assert.IsFalse(handlers.TryGetProperty("deletePluginId", out _));

        // 4. Data source records S1 & S2 + linked virtual tables
        Assert.AreEqual(2, provider.GetProperty("sourceCount").GetInt32());
        var sources = provider.GetProperty("sources").EnumerateArray().ToList();
        var s1 = sources.Single(s => s.GetProperty("dataSourceRecordId").GetGuid() == s1Id);
        var s2 = sources.Single(s => s.GetProperty("dataSourceRecordId").GetGuid() == s2Id);

        Assert.AreEqual("dev_extorder", s1.GetProperty("virtualTables")[0].GetProperty("logicalName").GetString());
        Assert.AreEqual("dev_extinvoice", s2.GetProperty("virtualTables")[0].GetProperty("logicalName").GetString());
        Assert.AreEqual(2, provider.GetProperty("virtualTableCount").GetInt32());
    }

    // ── L256.3: Custom provider + detail + list_sources ──

    [TestMethod]
    public void VirtualProviders_CustomProvider_DetailAndListSourcesWorkCleanly()
    {
        var customProviderId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
        var customTableMetaId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
        var customSourceId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
        var vtMetaId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000004");

        _entities.Add(MakeDataSourceTableMeta("dev_erpdatasource", "ERP Data Source", customTableMetaId, "dev_erpdatasourceid", "dev_name"));
        _entities.Add(MakeVirtualTableMeta("dev_erpproduct", "ERP Product", vtMetaId, customProviderId, customSourceId));

        _providers.Add(new Entity("entitydataprovider", customProviderId)
        {
            ["entitydataproviderid"] = customProviderId,
            ["name"] = "Custom ERP Provider",
            ["datasourcelogicalname"] = "dev_erpdatasource",
            ["ismanaged"] = false
        });

        _customDataSourceTables["dev_erpdatasource"] =
        [
            new Entity("dev_erpdatasource", customSourceId)
            {
                ["dev_erpdatasourceid"] = customSourceId,
                ["dev_name"] = "Production ERP Source"
            }
        ];

        // detail by name
        var detailRes = VirtualProviderInspector.Inspect(
            _fake.Client,
            name: "Custom ERP Provider",
            filter: null,
            maxRecords: null,
            options: McpPayload.From(new JsonObject { ["action"] = "detail" }));

        Assert.IsFalse(detailRes.IsError == true, detailRes.GetText());
        var detailRoot = Structured(detailRes);
        Assert.AreEqual("detail", detailRoot.GetProperty("action").GetString());
        var prov = detailRoot.GetProperty("provider");
        Assert.IsTrue(prov.GetProperty("isCustomProvider").GetBoolean());
        Assert.AreEqual("dev_erpdatasource", prov.GetProperty("dataSourceTableLogicalName").GetString());
        Assert.AreEqual(customTableMetaId, prov.GetProperty("dataSourceTableMetadataId").GetGuid());
        Assert.AreEqual(customSourceId, prov.GetProperty("sources")[0].GetProperty("dataSourceRecordId").GetGuid());

        // list_sources by data_source_id
        var sourcesRes = VirtualProviderInspector.Inspect(
            _fake.Client,
            name: null,
            filter: null,
            maxRecords: null,
            options: McpPayload.From(new JsonObject { ["action"] = "list_sources", ["data_source_id"] = customSourceId.ToString("D") }));

        Assert.IsFalse(sourcesRes.IsError == true, sourcesRes.GetText());
        var sourcesRoot = Structured(sourcesRes);
        Assert.AreEqual("list_sources", sourcesRoot.GetProperty("action").GetString());
        Assert.AreEqual(1, sourcesRoot.GetProperty("count").GetInt32());
        Assert.AreEqual("Production ERP Source", sourcesRoot.GetProperty("sources")[0].GetProperty("name").GetString());
        Assert.AreEqual(0, _writeCalls.Count);
    }

    // ── L256.3: Missing data source referenced by virtual table ──

    [TestMethod]
    public void VirtualProviders_MissingSourceReferencedByVirtualTable_ReportedClearly()
    {
        var providerId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
        var missingSourceId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000099");

        _entities.Add(MakeVirtualTableMeta("dev_orphanvt", "Orphan Virtual Table", Guid.NewGuid(), providerId, missingSourceId));
        _providers.Add(new Entity("entitydataprovider", providerId)
        {
            ["entitydataproviderid"] = providerId,
            ["name"] = "Provider With Missing Source",
            ["datasourcelogicalname"] = "entitydatasource"
        });

        var result = VirtualProviderInspector.Inspect(
            _fake.Client,
            name: null,
            filter: null,
            maxRecords: null,
            options: McpPayload.From(new JsonObject { ["action"] = "list_providers" }));

        Assert.IsFalse(result.IsError == true, result.GetText());
        var root = Structured(result);
        var missing = root.GetProperty("missingSources").EnumerateArray().ToList();
        Assert.AreEqual(1, missing.Count);
        Assert.AreEqual(missingSourceId, missing[0].GetProperty("dataSourceRecordId").GetGuid());
        Assert.AreEqual("dev_orphanvt", missing[0].GetProperty("referencedByVirtualTables")[0].GetString());
        Assert.IsTrue(root.GetProperty("warnings").GetArrayLength() >= 1);
        Assert.AreEqual(0, _writeCalls.Count);
    }

    // ── L256.3: Access denied on custom data source table degrades gracefully ──

    [TestMethod]
    public void VirtualProviders_AccessDeniedOnCustomSourceTable_ReturnsWarningWithoutCrashing()
    {
        var restrictedProviderId = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
        var okProviderId = Guid.Parse("cccccccc-0000-0000-0000-000000000002");
        var okSourceId = Guid.Parse("cccccccc-0000-0000-0000-000000000003");

        _entities.Add(MakeDataSourceTableMeta("dev_restricted_ds", "Restricted DS", Guid.NewGuid(), "dev_restricted_dsid", "dev_name"));
        _accessDeniedTables.Add("dev_restricted_ds");

        _providers.Add(new Entity("entitydataprovider", restrictedProviderId)
        {
            ["entitydataproviderid"] = restrictedProviderId,
            ["name"] = "Restricted Provider",
            ["datasourcelogicalname"] = "dev_restricted_ds"
        });
        _providers.Add(new Entity("entitydataprovider", okProviderId)
        {
            ["entitydataproviderid"] = okProviderId,
            ["name"] = "Accessible Provider",
            ["datasourcelogicalname"] = "entitydatasource"
        });
        _systemDataSources.Add(new Entity("entitydatasource", okSourceId)
        {
            ["entitydatasourceid"] = okSourceId,
            ["name"] = "Accessible Source",
            ["entitydataproviderid"] = new EntityReference("entitydataprovider", okProviderId)
        });

        var result = VirtualProviderInspector.Inspect(
            _fake.Client,
            name: null,
            filter: null,
            maxRecords: null,
            options: McpPayload.From(new JsonObject { ["action"] = "list_providers" }));

        Assert.IsFalse(result.IsError == true, result.GetText());
        var root = Structured(result);
        Assert.AreEqual(2, root.GetProperty("count").GetInt32());

        var restricted = root.GetProperty("providers").EnumerateArray()
            .Single(p => p.GetProperty("providerId").GetGuid() == restrictedProviderId);
        Assert.IsTrue(restricted.GetProperty("dataSourceTable").GetProperty("accessDenied").GetBoolean());
        StringAssert.Contains(restricted.GetProperty("dataSourceTable").GetProperty("warning").GetString()!, "Access denied");

        var accessible = root.GetProperty("providers").EnumerateArray()
            .Single(p => p.GetProperty("providerId").GetGuid() == okProviderId);
        Assert.AreEqual(1, accessible.GetProperty("sourceCount").GetInt32());
        Assert.AreEqual(0, _writeCalls.Count);
    }

    // ── L256.3: Pagination (max_records) and input validation ──

    [TestMethod]
    public void VirtualProviders_PaginationAndValidation_WorkCorrectly()
    {
        for (var i = 1; i <= 5; i++)
        {
            var pid = Guid.Parse($"dddddddd-0000-0000-0000-00000000000{i}");
            _providers.Add(new Entity("entitydataprovider", pid)
            {
                ["entitydataproviderid"] = pid,
                ["name"] = $"Provider {i:D2}",
                ["datasourcelogicalname"] = "entitydatasource"
            });
            _systemDataSources.Add(new Entity("entitydatasource", Guid.Parse($"eeeeeeee-0000-0000-0000-00000000000{i}"))
            {
                ["entitydatasourceid"] = Guid.Parse($"eeeeeeee-0000-0000-0000-00000000000{i}"),
                ["name"] = $"Source {i:D2}",
                ["entitydataproviderid"] = new EntityReference("entitydataprovider", pid)
            });
        }

        // Paginate providers to max_records = 2
        var provPage = VirtualProviderInspector.Inspect(
            _fake.Client,
            name: null,
            filter: null,
            maxRecords: 2,
            options: McpPayload.From(new JsonObject { ["action"] = "list_providers" }));

        Assert.IsFalse(provPage.IsError == true, provPage.GetText());
        var provRoot = Structured(provPage);
        Assert.AreEqual(2, provRoot.GetProperty("count").GetInt32());
        Assert.AreEqual(5, provRoot.GetProperty("totalMatched").GetInt32());
        Assert.IsTrue(provRoot.GetProperty("truncated").GetBoolean());

        // Paginate sources to max_records = 3
        var srcPage = VirtualProviderInspector.Inspect(
            _fake.Client,
            name: null,
            filter: null,
            maxRecords: 3,
            options: McpPayload.From(new JsonObject { ["action"] = "list_sources" }));

        Assert.IsFalse(srcPage.IsError == true, srcPage.GetText());
        var srcRoot = Structured(srcPage);
        Assert.AreEqual(3, srcRoot.GetProperty("count").GetInt32());
        Assert.AreEqual(5, srcRoot.GetProperty("totalMatched").GetInt32());
        Assert.IsTrue(srcRoot.GetProperty("truncated").GetBoolean());

        // Validation errors
        var badAction = VirtualProviderInspector.Inspect(_fake.Client, null, null, null, McpPayload.From(new JsonObject { ["action"] = "delete_provider" }));
        Assert.IsTrue(badAction.IsError == true);

        var badGuid = VirtualProviderInspector.Inspect(_fake.Client, null, null, null, McpPayload.From(new JsonObject { ["provider_id"] = "not-a-guid" }));
        Assert.IsTrue(badGuid.IsError == true);

        var detailNoSelector = VirtualProviderInspector.Inspect(_fake.Client, null, null, null, McpPayload.From(new JsonObject { ["action"] = "detail" }));
        Assert.IsTrue(detailNoSelector.IsError == true);

        Assert.AreEqual(0, _writeCalls.Count);
    }
}
