using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetTables;

[TestClass]
public sealed class GetTablesVirtualElasticAndPromptTests
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _entities = null!;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _entities = new List<EntityMetadata>();
        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = _entities.ToArray() }
            },
            RetrieveEntityRequest r => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = _entities.FirstOrDefault(e => e.LogicalName == r.LogicalName)
                    ?? throw new InvalidOperationException($"Unknown entity '{r.LogicalName}'") }
            },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private GetTablesTool NewTool() => new(new MetadataService(_fake.Client));

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static JsonElement AttributeEntry(JsonElement structured, string logicalName) =>
        structured.GetProperty("table").GetProperty("attributes").EnumerateArray()
            .First(a => a.GetProperty("logicalName").GetString() == logicalName);

    [TestMethod]
    public async Task List_ExposesTableTypeAndDataSourceId_AndFiltersByTableType()
    {
        var std = TestMetadata.Entity("account", "Account");
        var elastic = TestMetadata.Entity("dks_telemetry", "Telemetry");
        elastic.TableType = "Elastic";

        var dsId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var virt = TestMetadata.Entity("dks_extorder", "External Order");
        virt.DataSourceId = dsId; // Legacy virtual entity without explicit TableType string

        var act = TestMetadata.Entity("task", "Task");
        typeof(EntityMetadata).GetProperty("IsActivity")!.SetValue(act, true);

        _entities.AddRange([std, elastic, virt, act]);

        // Unfiltered list exposes tableType on every item and dataSourceId only on virtual
        var allRes = await NewTool().get_tables();
        Assert.IsFalse(allRes.IsError == true, allRes.GetText());
        var tables = Structured(allRes).GetProperty("tables").EnumerateArray().ToList();
        Assert.AreEqual(4, tables.Count);

        var stdJson = tables.First(t => t.GetProperty("logicalName").GetString() == "account");
        Assert.AreEqual("Standard", stdJson.GetProperty("tableType").GetString());
        Assert.IsFalse(stdJson.TryGetProperty("dataSourceId", out _));

        var elasticJson = tables.First(t => t.GetProperty("logicalName").GetString() == "dks_telemetry");
        Assert.AreEqual("Elastic", elasticJson.GetProperty("tableType").GetString());

        var virtJson = tables.First(t => t.GetProperty("logicalName").GetString() == "dks_extorder");
        Assert.AreEqual("Virtual", virtJson.GetProperty("tableType").GetString());
        Assert.AreEqual(dsId.ToString(), virtJson.GetProperty("dataSourceId").GetString());

        var actJson = tables.First(t => t.GetProperty("logicalName").GetString() == "task");
        Assert.AreEqual("Activity", actJson.GetProperty("tableType").GetString());

        // Filter by table_type='virtual'
        var virtOnly = await NewTool().get_tables(table_type: "virtual");
        Assert.IsFalse(virtOnly.IsError == true, virtOnly.GetText());
        Assert.AreEqual(1, Structured(virtOnly).GetProperty("count").GetInt32());
        Assert.AreEqual("dks_extorder", Structured(virtOnly).GetProperty("tables")[0].GetProperty("logicalName").GetString());

        // Filter by table_type='elastic'
        var elasticOnly = await NewTool().get_tables(table_type: "elastic");
        Assert.IsFalse(elasticOnly.IsError == true, elasticOnly.GetText());
        Assert.AreEqual(1, Structured(elasticOnly).GetProperty("count").GetInt32());
        Assert.AreEqual("dks_telemetry", Structured(elasticOnly).GetProperty("tables")[0].GetProperty("logicalName").GetString());

        // Invalid table_type rejected cleanly
        var bad = await NewTool().get_tables(table_type: "bogus");
        Assert.IsTrue(bad.IsError == true);
    }

    [TestMethod]
    public async Task Detail_VirtualTable_ExposesExternalNamesAndProviderIds_StandardOmitsThem()
    {
        var dsId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var dpId = Guid.Parse("99999999-8888-7777-6666-555555555555");

        var extCol = TestMetadata.String("dks_sku", "SKU");
        extCol.ExternalName = "product_sku";
        var virt = TestMetadata.Entity("dks_extproduct", "External Product", extCol);
        virt.TableType = "Virtual";
        virt.DataSourceId = dsId;
        virt.DataProviderId = dpId;
        virt.ExternalName = "dbo.Products";
        virt.ExternalCollectionName = "dbo.ProductsSet";

        var plainCol = TestMetadata.String("name", "Name");
        var std = TestMetadata.Entity("account", "Account", plainCol);

        _entities.AddRange([virt, std]);

        var virtRes = await NewTool().get_tables(entity_name: "dks_extproduct", detail_level: "compact");
        Assert.IsFalse(virtRes.IsError == true, virtRes.GetText());
        var virtTable = Structured(virtRes).GetProperty("table");
        Assert.AreEqual("Virtual", virtTable.GetProperty("tableType").GetString());
        Assert.AreEqual(dsId.ToString(), virtTable.GetProperty("dataSourceId").GetString());
        Assert.AreEqual(dpId.ToString(), virtTable.GetProperty("dataProviderId").GetString());
        Assert.AreEqual("dbo.Products", virtTable.GetProperty("externalName").GetString());
        Assert.AreEqual("dbo.ProductsSet", virtTable.GetProperty("externalCollectionName").GetString());
        Assert.AreEqual("product_sku", AttributeEntry(Structured(virtRes), "dks_sku").GetProperty("externalName").GetString());

        var stdRes = await NewTool().get_tables(entity_name: "account", detail_level: "full");
        Assert.IsFalse(stdRes.IsError == true, stdRes.GetText());
        var stdTable = Structured(stdRes).GetProperty("table");
        Assert.AreEqual("Standard", stdTable.GetProperty("tableType").GetString());
        Assert.IsFalse(stdTable.TryGetProperty("dataSourceId", out _));
        Assert.IsFalse(stdTable.TryGetProperty("dataProviderId", out _));
        Assert.IsFalse(stdTable.TryGetProperty("externalName", out _));
        Assert.IsFalse(stdTable.TryGetProperty("externalCollectionName", out _));
        Assert.IsFalse(AttributeEntry(Structured(stdRes), "name").TryGetProperty("externalName", out _));
    }

    [TestMethod]
    public async Task Detail_AiPromptColumn_ExposedInCompactStandardAndFull()
    {
        var promptCol = TestMetadata.String("dks_aisummary", "AI Summary");
        promptCol.SourceType = 4;
        var spec = new FormulaColumnSpec(4, "Summarize the customer sentiment from {description}", "prompt");
        spec.Apply(promptCol);

        var simpleCol = TestMetadata.String("name", "Name");
        simpleCol.SourceType = 0;

        _entities.Add(TestMetadata.Entity("dks_ticket", "Ticket", promptCol, simpleCol));

        // Compact: flags isPromptColumn=true, omits for simple
        var compactRes = await NewTool().get_tables(entity_name: "dks_ticket", detail_level: "compact");
        Assert.IsFalse(compactRes.IsError == true, compactRes.GetText());
        Assert.IsTrue(AttributeEntry(Structured(compactRes), "dks_aisummary").GetProperty("isPromptColumn").GetBoolean());
        Assert.IsFalse(AttributeEntry(Structured(compactRes), "name").TryGetProperty("isPromptColumn", out _));

        // Standard: still flags isPromptColumn=true
        var stdRes = await NewTool().get_tables(entity_name: "dks_ticket", detail_level: "standard");
        Assert.IsFalse(stdRes.IsError == true, stdRes.GetText());
        Assert.IsTrue(AttributeEntry(Structured(stdRes), "dks_aisummary").GetProperty("isPromptColumn").GetBoolean());

        // Full: sourceType="Prompt", isPromptColumn=true, unified formulaText populated, no legacy raw/clone fields
        var fullRes = await NewTool().get_tables(entity_name: "dks_ticket", detail_level: "full");
        Assert.IsFalse(fullRes.IsError == true, fullRes.GetText());
        var fullPrompt = AttributeEntry(Structured(fullRes), "dks_aisummary");
        Assert.AreEqual("Prompt", fullPrompt.GetProperty("sourceType").GetString());
        Assert.IsTrue(fullPrompt.GetProperty("isPromptColumn").GetBoolean());
        Assert.AreEqual("Summarize the customer sentiment from {description}", fullPrompt.GetProperty("formulaText").GetString());
        Assert.IsFalse(fullPrompt.TryGetProperty("rawFormulaDefinition", out _));
        Assert.IsFalse(fullPrompt.TryGetProperty("formulaDefinition", out _));
        Assert.IsFalse(fullPrompt.TryGetProperty("formulaExpression", out _));
    }

    [TestMethod]
    public async Task Detail_RelationshipPrefixFilter_MatchesSchemaNameReferencingAttributeReferencedAndReferencingEntity()
    {
        var bankLookup = TestMetadata.Lookup("abiz_bank_account_id", "Bank Account", "abiz_bank");
        var posLookup = TestMetadata.Lookup("abiz_position_id", "Position", "position");
        var contact = TestMetadata.Entity("contact", "Contact", bankLookup, posLookup);

        var relBank = new OneToManyRelationshipMetadata();
        typeof(OneToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(relBank, "abiz_contact_bank_account_id_abiz_bank");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingEntity")!.SetValue(relBank, "contact");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingAttribute")!.SetValue(relBank, "abiz_bank_account_id");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencedEntity")!.SetValue(relBank, "abiz_bank");

        var relPosition = new OneToManyRelationshipMetadata();
        typeof(OneToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(relPosition, "abiz_contact_position_id_position");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingEntity")!.SetValue(relPosition, "contact");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingAttribute")!.SetValue(relPosition, "abiz_position_id");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencedEntity")!.SetValue(relPosition, "position");

        var relSystem = new OneToManyRelationshipMetadata();
        typeof(OneToManyRelationshipMetadata).GetProperty("SchemaName")!.SetValue(relSystem, "contact_owning_user");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingEntity")!.SetValue(relSystem, "contact");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencingAttribute")!.SetValue(relSystem, "owninguser");
        typeof(OneToManyRelationshipMetadata).GetProperty("ReferencedEntity")!.SetValue(relSystem, "systemuser");

        typeof(EntityMetadata).GetProperty("ManyToOneRelationships")!.SetValue(contact, new[] { relBank, relPosition, relSystem });
        _entities.Add(contact);

        var res = await NewTool().get_tables(entity_name: "contact", filter: "abiz_", detail_level: "full");
        Assert.IsFalse(res.IsError == true, res.GetText());

        var m2o = Structured(res).GetProperty("table").GetProperty("manyToOneRelationships").EnumerateArray()
            .Select(r => r.GetProperty("schemaName").GetString())
            .ToList();

        CollectionAssert.Contains(m2o, "abiz_contact_bank_account_id_abiz_bank");
        CollectionAssert.Contains(m2o, "abiz_contact_position_id_position");
        CollectionAssert.DoesNotContain(m2o, "contact_owning_user");
    }

    [TestMethod]
    public async Task Detail_StandardTableLookup_OmitsAutoMirroredExternalName()
    {
        var stdLookup = TestMetadata.Lookup("abiz_bank_account_id", "Bank Account", "abiz_bank");
        stdLookup.ExternalName = "abiz_bank_account_id"; // Dataverse auto-mirrors ExternalName on standard lookups
        var std = TestMetadata.Entity("contact", "Contact", stdLookup);

        var virtLookup = TestMetadata.Lookup("dks_ext_customer_id", "External Customer", "account");
        virtLookup.ExternalName = "customer_fk";
        var virt = TestMetadata.Entity("dks_extinvoice", "External Invoice", virtLookup);
        virt.TableType = "Virtual";

        _entities.AddRange([std, virt]);

        foreach (var level in new[] { "compact", "standard", "full" })
        {
            var stdRes = await NewTool().get_tables(entity_name: "contact", detail_level: level);
            Assert.IsFalse(stdRes.IsError == true, stdRes.GetText());
            Assert.IsFalse(
                AttributeEntry(Structured(stdRes), "abiz_bank_account_id").TryGetProperty("externalName", out _),
                $"Standard lookup should omit externalName at detail_level={level}");
        }

        var virtRes = await NewTool().get_tables(entity_name: "dks_extinvoice", detail_level: "full");
        Assert.IsFalse(virtRes.IsError == true, virtRes.GetText());
        Assert.AreEqual("customer_fk", AttributeEntry(Structured(virtRes), "dks_ext_customer_id").GetProperty("externalName").GetString());
    }

    [TestMethod]
    public async Task Detail_CustomOnly_ReturnsOnlyCustomAttributesAndCombinesWithFilter()
    {
        var sysCol = TestMetadata.String("createdby", "Created By");
        typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.IsCustomAttribute))!.SetValue(sysCol, (bool?)false);
        var customV4 = TestMetadata.String("v4_code", "V4 Code");
        typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.IsCustomAttribute))!.SetValue(customV4, (bool?)true);
        var customDevkit = TestMetadata.String("devkit_code", "DevKit Code");
        typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.IsCustomAttribute))!.SetValue(customDevkit, (bool?)true);

        _entities.Add(TestMetadata.Entity("account", "Account", sysCol, customV4, customDevkit));

        // custom_only=false returns all 3
        var allRes = await NewTool().get_tables(entity_name: "account", detail_level: "full", custom_only: false, include_relationships: false);
        Assert.IsFalse(allRes.IsError == true, allRes.GetText());
        var allNames = Structured(allRes).GetProperty("table").GetProperty("attributes").EnumerateArray()
            .Select(a => a.GetProperty("logicalName").GetString()!).ToArray();
        CollectionAssert.AreEquivalent(new[] { "createdby", "v4_code", "devkit_code" }, allNames);

        // custom_only=true returns only IsCustomAttribute==true across all prefixes
        var customRes = await NewTool().get_tables(entity_name: "account", detail_level: "full", custom_only: true, include_relationships: false);
        Assert.IsFalse(customRes.IsError == true, customRes.GetText());
        StringAssert.Contains(customRes.GetText(), "custom_only=true");
        var customNames = Structured(customRes).GetProperty("table").GetProperty("attributes").EnumerateArray()
            .Select(a => a.GetProperty("logicalName").GetString()!).ToArray();
        CollectionAssert.AreEquivalent(new[] { "v4_code", "devkit_code" }, customNames);

        // custom_only=true combines with filter
        var filteredRes = await NewTool().get_tables(entity_name: "account", filter: "devkit_", detail_level: "full", custom_only: true, include_relationships: false);
        Assert.IsFalse(filteredRes.IsError == true, filteredRes.GetText());
        var filteredNames = Structured(filteredRes).GetProperty("table").GetProperty("attributes").EnumerateArray()
            .Select(a => a.GetProperty("logicalName").GetString()!).ToArray();
        CollectionAssert.AreEquivalent(new[] { "devkit_code" }, filteredNames);
    }
}
