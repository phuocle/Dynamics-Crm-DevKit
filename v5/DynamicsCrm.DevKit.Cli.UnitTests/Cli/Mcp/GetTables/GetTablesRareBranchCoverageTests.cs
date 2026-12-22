using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetTables;

/// <summary>
/// Rare-branch coverage for <see cref="GetTablesTool"/> attribute building:
/// SourceType 0 and unmapped values, the formula-reference guard for
/// attributes without a logical name, Status/State option-set attributes,
/// and Customer lookups identified via AttributeTypeName.
/// </summary>
[TestClass]
public sealed class GetTablesRareBranchCoverageTests
{
    [TestMethod]
    public async Task Detail_Full_MapsSourceTypeZeroAndUnknownValues()
    {
        using var harness = new MetadataHarness();
        var simple = TestMetadata.String("gt_simple", "Simple");
        TestMetadata.Set(simple, nameof(AttributeMetadata.SourceType), (int?)0);
        var unknown = TestMetadata.String("gt_unknown", "Unknown");
        TestMetadata.Set(unknown, nameof(AttributeMetadata.SourceType), (int?)99);
        var noNameFormula = NoNameFormulaAttribute();
        harness.Entities.Add(TestMetadata.Entity("gt_probe", "Probe", simple, unknown, noNameFormula));

        var attrs = await GetAttributesAsync(harness, "gt_probe", "full");

        Assert.AreEqual("Simple", Attr(attrs, "gt_simple").GetProperty("sourceType").GetString());
        Assert.IsFalse(Attr(attrs, "gt_simple").TryGetProperty("rawFormulaDefinition", out _));
        Assert.AreEqual("SourceType99", Attr(attrs, "gt_unknown").GetProperty("sourceType").GetString());
        Assert.IsFalse(Attr(attrs, "").TryGetProperty("formulaDefinition", out _),
            "an attribute without a logical name cannot get a formula reference");
    }

    [TestMethod]
    [DataRow(3, "  =Text(New_Date, \"yyyy-mm-dd\") \r\n", "=Text(New_Date, \"yyyy-mm-dd\")")]
    [DataRow(4, "  Summarize the account notes.  ", "Summarize the account notes.")]
    [DataRow(3, " \r\n\t", null)]
    [DataRow(3, null, null)]
    public async Task Detail_Full_EmitsUnifiedFormulaTextAndNeverReturnsRawXaml(int sourceType, string? rawFormula, string? expectedFormulaText)
    {
        using var harness = new MetadataHarness();
        var formula = TestMetadata.String("gt_formula", "Formula");
        formula.SourceType = sourceType;
        formula.FormulaDefinition = rawFormula;
        harness.Entities.Add(TestMetadata.Entity("gt_probe", "Probe", formula));

        var entry = Attr(await GetAttributesAsync(harness, "gt_probe", "full"), "gt_formula");

        Assert.IsFalse(entry.TryGetProperty("formulaDefinition", out _), "Legacy clone reference must not be emitted.");
        Assert.IsFalse(entry.TryGetProperty("rawFormulaDefinition", out _), "Raw XAML/formula must never be emitted.");
        Assert.IsFalse(entry.TryGetProperty("formulaExpression", out _), "Legacy formulaExpression must be unified into formulaText.");
        if (expectedFormulaText != null)
            Assert.AreEqual(expectedFormulaText, entry.GetProperty("formulaText").GetString());
        else
            Assert.IsFalse(entry.TryGetProperty("formulaText", out _));
    }

    [TestMethod]
    public async Task Detail_IncludeRelationshipsFalse_OmitsRelationshipsInStandardAndFull()
    {
        using var harness = new MetadataHarness();
        var entity = TestMetadata.Entity("gt_rel", "Rel Entity", TestMetadata.String("name", "Name"));
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.OneToManyRelationships))!
            .SetValue(entity, new[] { new OneToManyRelationshipMetadata { SchemaName = "gt_rel_child", ReferencedEntity = "gt_rel", ReferencingEntity = "contact", ReferencingAttribute = "gt_relid" } });
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ManyToOneRelationships))!
            .SetValue(entity, new[] { new OneToManyRelationshipMetadata { SchemaName = "gt_parent_rel", ReferencedEntity = "account", ReferencingEntity = "gt_rel", ReferencingAttribute = "gt_parentid" } });
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ManyToManyRelationships))!
            .SetValue(entity, new[] { new ManyToManyRelationshipMetadata { SchemaName = "gt_rel_nn", Entity1LogicalName = "gt_rel", Entity2LogicalName = "contact", IntersectEntityName = "gt_rel_contact" } });
        harness.Entities.Add(entity);

        var tool = harness.NewTool();
        foreach (var level in new[] { "standard", "full" })
        {
            var withRel = await tool.get_tables(entity_name: "gt_rel", detail_level: level, include_relationships: true);
            var tableWithRel = withRel.StructuredContent!.Value.GetProperty("table");
            Assert.IsTrue(tableWithRel.TryGetProperty("oneToManyRelationships", out _), level);
            Assert.IsTrue(tableWithRel.TryGetProperty("manyToOneRelationships", out _), level);
            Assert.IsTrue(tableWithRel.TryGetProperty("manyToManyRelationships", out _), level);

            var withoutRel = await tool.get_tables(entity_name: "gt_rel", detail_level: level, include_relationships: false);
            var tableWithoutRel = withoutRel.StructuredContent!.Value.GetProperty("table");
            Assert.IsFalse(tableWithoutRel.TryGetProperty("oneToManyRelationships", out _), level);
            Assert.IsFalse(tableWithoutRel.TryGetProperty("manyToOneRelationships", out _), level);
            Assert.IsFalse(tableWithoutRel.TryGetProperty("manyToManyRelationships", out _), level);
        }
    }

    [TestMethod]
    public async Task Detail_Full_CalculatedAndPowerFx_EmitFormulaTextOnlyWithoutRawXaml()
    {
        using var harness = new MetadataHarness();
        var calc = TestMetadata.String("gt_calc", "Calc");
        calc.SourceType = 1;
        calc.FormulaDefinition = "<Activity><SetValue /></Activity>";
        var fx = TestMetadata.String("gt_fx", "PowerFx");
        fx.SourceType = 3;
        fx.FormulaDefinition = "Concatenate(name, \"!\")";
        harness.Entities.Add(TestMetadata.Entity("gt_probe", "Probe", TestMetadata.String("name", "Name"), calc, fx));

        var tool = harness.NewTool();
        var res = await tool.get_tables(entity_name: "gt_probe", detail_level: "full");
        Assert.IsFalse(res.IsError == true);
        var rawJson = res.StructuredContent!.Value.GetRawText();
        Assert.IsFalse(rawJson.Contains("<Activity", StringComparison.OrdinalIgnoreCase), "get_tables must never return raw XAML.");
        var attrs = res.StructuredContent!.Value.GetProperty("table").GetProperty("attributes").EnumerateArray().ToList();

        var calcEntry = Attr(attrs, "gt_calc");
        Assert.IsFalse(calcEntry.TryGetProperty("rawFormulaDefinition", out _));
        Assert.IsFalse(calcEntry.TryGetProperty("formulaExpression", out _));
        Assert.IsFalse(calcEntry.TryGetProperty("formulaDefinition", out _));

        var fxEntry = Attr(attrs, "gt_fx");
        Assert.IsFalse(fxEntry.TryGetProperty("rawFormulaDefinition", out _));
        Assert.IsFalse(fxEntry.TryGetProperty("formulaDefinition", out _));
        Assert.IsFalse(fxEntry.TryGetProperty("formulaExpression", out _));
        Assert.AreEqual("Concatenate(name, \"!\")", fxEntry.GetProperty("formulaText").GetString());
    }

    [TestMethod]
    public async Task Detail_SingleTokenFilter_FallsBackToSubstringWhenNoPrefixMatches()
    {
        using var harness = new MetadataHarness();
        harness.Entities.Add(TestMetadata.Entity("gt_probe", "Probe",
            TestMetadata.String("abiz_total_rollup", "Total Rollup"),
            TestMetadata.String("abiz_name", "Name")));

        var tool = harness.NewTool();
        var res = await tool.get_tables(entity_name: "gt_probe", filter: "rollup", detail_level: "compact");
        Assert.IsFalse(res.IsError == true);
        var root = res.StructuredContent!.Value;
        var attrs = root.GetProperty("table").GetProperty("attributes").EnumerateArray().ToList();
        Assert.HasCount(1, attrs);
        Assert.AreEqual("abiz_total_rollup", attrs[0].GetProperty("logicalName").GetString());
        StringAssert.Contains(root.GetProperty("hint").GetString()!, "substring");
    }

    [TestMethod]
    [DataRow("compact")]
    [DataRow("standard")]
    public async Task Detail_OmitsFormulaFieldsOutsideFull(string detailLevel)
    {
        using var harness = new MetadataHarness();
        var formula = TestMetadata.String("gt_formula", "Formula");
        formula.SourceType = 3;
        formula.FormulaDefinition = "Text(name)";
        harness.Entities.Add(TestMetadata.Entity("gt_probe", "Probe", formula));

        var entry = Attr(await GetAttributesAsync(harness, "gt_probe", detailLevel), "gt_formula");

        Assert.IsFalse(entry.TryGetProperty("formulaText", out _));
        Assert.IsFalse(entry.TryGetProperty("formulaDependencies", out _));
    }

    [TestMethod]
    public async Task Detail_Full_FormatsStatusAndStateOptionSets()
    {
        using var harness = new MetadataHarness();
        var status = TypedOptionSetAttribute<StatusAttributeMetadata>("gt_statuscode", "Status Reason", "Status",
            (1, "Active"), (2, "Done"));
        var state = TypedOptionSetAttribute<StateAttributeMetadata>("gt_statecode", "Status", "State",
            (0, "Open"), (1, "Closed"));
        harness.Entities.Add(TestMetadata.Entity("gt_probe2", "Probe Two", status, state));

        var attrs = await GetAttributesAsync(harness, "gt_probe2", "full");

        var statusEntry = Attr(attrs, "gt_statuscode");
        Assert.AreEqual("Status", statusEntry.GetProperty("type").GetString());
        Assert.AreEqual(2, statusEntry.GetProperty("options").GetArrayLength());

        var stateEntry = Attr(attrs, "gt_statecode");
        Assert.AreEqual("State", stateEntry.GetProperty("type").GetString());
        Assert.AreEqual(2, stateEntry.GetProperty("options").GetArrayLength());
    }

    [TestMethod]
    public async Task Detail_Full_IdentifiesCustomerLookupByAttributeTypeName()
    {
        using var harness = new MetadataHarness();
        var customer = TestMetadata.Lookup("gt_customerid", "Customer", "account", "contact");
        var typeName = new AttributeTypeDisplayName();
        TestMetadata.Set(typeName, "Value", "CustomerType");
        TestMetadata.Set(customer, nameof(AttributeMetadata.AttributeTypeName), typeName);
        harness.Entities.Add(TestMetadata.Entity("gt_probe3", "Probe Three", customer));

        var attrs = await GetAttributesAsync(harness, "gt_probe3", "full");

        Assert.AreEqual("Customer", Attr(attrs, "gt_customerid").GetProperty("type").GetString());
    }

    // ──────────────────────────────────────────────
    // helpers
    // ──────────────────────────────────────────────

    private static StringAttributeMetadata NoNameFormulaAttribute()
    {
        var attr = new StringAttributeMetadata { LogicalName = "", SchemaName = "" };
        TestMetadata.Set(attr, nameof(AttributeMetadata.AttributeType), (AttributeTypeCode?)AttributeTypeCode.String);
        TestMetadata.Set(attr, nameof(AttributeMetadata.SourceType), (int?)1);
        TestMetadata.Set(attr, nameof(AttributeMetadata.IsLogical), (bool?)false);
        TestMetadata.Set(attr, nameof(AttributeMetadata.IsValidForCreate), (bool?)true);
        TestMetadata.Set(attr, nameof(AttributeMetadata.IsValidForUpdate), (bool?)true);
        TestMetadata.Set(attr, nameof(AttributeMetadata.MetadataId), Guid.NewGuid());
        return attr;
    }

    private static T TypedOptionSetAttribute<T>(string logicalName, string displayName, string typeCodeName,
        params (int value, string label)[] options)
        where T : EnumAttributeMetadata, new()
    {
        var attr = new T { OptionSet = BuildOptionSet(options) };
        TestMetadata.Set(attr, nameof(AttributeMetadata.LogicalName), logicalName);
        TestMetadata.Set(attr, nameof(AttributeMetadata.SchemaName),
            char.ToUpperInvariant(logicalName[0]) + logicalName[1..]);
        TestMetadata.Set(attr, nameof(AttributeMetadata.AttributeType),
            (AttributeTypeCode?)Enum.Parse(typeof(AttributeTypeCode), typeCodeName));
        TestMetadata.Set(attr, nameof(AttributeMetadata.IsLogical), (bool?)false);
        TestMetadata.Set(attr, nameof(AttributeMetadata.IsValidForCreate), (bool?)true);
        TestMetadata.Set(attr, nameof(AttributeMetadata.IsValidForUpdate), (bool?)true);
        TestMetadata.Set(attr, nameof(AttributeMetadata.MetadataId), Guid.NewGuid());
        TestMetadata.Set(attr, nameof(AttributeMetadata.DisplayName), TestMetadata.Lbl(displayName));
        return attr;
    }

    private static OptionSetMetadata BuildOptionSet((int value, string label)[] options)
    {
        var optionSet = new OptionSetMetadata { IsGlobal = false, OptionSetType = OptionSetType.Status };
        foreach (var (value, label) in options)
            optionSet.Options.Add(new OptionMetadata(TestMetadata.Lbl(label), value));
        return optionSet;
    }

    private static async Task<List<JsonElement>> GetAttributesAsync(MetadataHarness harness, string entityName, string detailLevel)
    {
        var result = await harness.NewTool().get_tables(entity_name: entityName, detail_level: detailLevel);
        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = harness.Structured(result);
        return json.GetProperty("table").GetProperty("attributes").EnumerateArray().ToList();
    }

    private static JsonElement Attr(List<JsonElement> attrs, string logicalName) =>
        attrs.Single(a => a.GetProperty("logicalName").GetString() == logicalName);

    /// <summary>FakeSdkClient serving entity metadata to a real MetadataService.</summary>
    private sealed class MetadataHarness : IDisposable
    {
        public FakeSdkClient Fake { get; } = new();
        public List<EntityMetadata> Entities { get; } = new();

        public MetadataHarness()
        {
            Fake.OnExecute = request => request switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
                {
                    Results = { ["EntityMetadata"] = Entities.ToArray() }
                },
                RetrieveEntityRequest r => new RetrieveEntityResponse
                {
                    Results = { ["EntityMetadata"] = Entities.FirstOrDefault(e =>
                            string.Equals(e.LogicalName, r.LogicalName, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"Unknown entity '{r.LogicalName}'") }
                },
                _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
            };
        }

        public GetTablesTool NewTool() => new(new MetadataService(Fake.Client));

        public JsonElement Structured(CallToolResult result) =>
            JsonSerializer.Deserialize<JsonElement>(result.StructuredContent!.Value.GetRawText());

        public void Dispose() => Fake.Dispose();
    }
}
