#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

/// <summary>
/// End-to-end Golden DSL proof across all 80 real DEVKITV4 fixtures:
/// 36 Business Rules + 19 Calculated Columns + 12 Rollup Columns + 13 Power Fx Columns.
/// Proves that reading each embedded fixture through the real MCP tool/serializer pipeline
/// returns exact, lossless DSL (ruleText / formulaText), accurate formulaDependencies, and
/// strictly Zero-XAML payloads.
/// </summary>
[TestClass]
public sealed class FormulaAndRuleGoldenDslProofTests
{
    private static readonly Assembly TestAssembly = typeof(FormulaAndRuleGoldenDslProofTests).Assembly;

    private static readonly JsonSerializerOptions McpJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static string[] GetFixtures(string prefix, Func<string, bool>? filter = null) =>
        TestAssembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
            .Select(n => n[prefix.Length..])
            .Where(n => filter == null || filter(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string ReadResource(string fullName)
    {
        using var stream = TestAssembly.GetManifestResourceStream(fullName);
        Assert.IsNotNull(stream, $"Missing embedded resource '{fullName}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n").Trim();

    private static Dictionary<string, string> LoadGoldenSection(string section)
    {
        var json = ReadResource("GoldenDslSnapshots.json");
        using var doc = JsonDocument.Parse(json);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in doc.RootElement.GetProperty(section).EnumerateObject())
            map[prop.Name] = NormalizeNewlines(prop.Value.GetString() ?? "");
        return map;
    }

    private static void AssertZeroXamlInJson(string json, string context)
    {
        Assert.IsFalse(json.Contains("<Activity", StringComparison.OrdinalIgnoreCase), $"{context}: raw XAML '<Activity' leaked.");
        Assert.IsFalse(json.Contains("</Activity>", StringComparison.OrdinalIgnoreCase), $"{context}: raw XAML '</Activity>' leaked.");
        Assert.IsFalse(json.Contains("<mxswa:", StringComparison.OrdinalIgnoreCase), $"{context}: raw XAML '<mxswa:' leaked.");
        Assert.IsFalse(json.Contains("\"rawFormulaDefinition\"", StringComparison.Ordinal), $"{context}: legacy rawFormulaDefinition leaked.");
        Assert.IsFalse(json.Contains("\"formulaDefinition\"", StringComparison.Ordinal), $"{context}: legacy formulaDefinition leaked.");
        Assert.IsFalse(json.Contains("\"formulaExpression\"", StringComparison.Ordinal), $"{context}: legacy formulaExpression leaked.");
    }

    private static AttributeMetadata CreateFormulaAttribute(string logicalName, int sourceType, string rawFormula, string typeName = "String")
    {
        AttributeMetadata attr = typeName switch
        {
            "Integer" => new IntegerAttributeMetadata(),
            "Decimal" => new DecimalAttributeMetadata(),
            "Double" => new DoubleAttributeMetadata(),
            "Money" => new MoneyAttributeMetadata(),
            "Boolean" => new BooleanAttributeMetadata(),
            "DateTime" => new DateTimeAttributeMetadata(),
            "Picklist" => new PicklistAttributeMetadata(),
            _ => new StringAttributeMetadata { MaxLength = 4000 }
        };
        attr.LogicalName = logicalName;
        attr.SchemaName = logicalName;
        attr.DisplayName = new Microsoft.Xrm.Sdk.Label(logicalName, 1033);
        new FormulaColumnSpec(sourceType, rawFormula, sourceType switch { 1 => "calculated", 2 => "rollup", _ => "powerfx" }).Apply(attr);
        return attr;
    }

    private static EntityMetadata CreateAccountEntityWithAttributes(IEnumerable<AttributeMetadata> extraAttributes)
    {
        var baseCols = new AttributeMetadata[]
        {
            TestMetadata.String("name", "Account Name"),
            TestMetadata.String("sic", "SIC"),
            TestMetadata.String("v4_string", "String"),
            TestMetadata.Memo("v4_memo", "Memo"),
            TestMetadata.Integer("v4_integer", "Integer"),
            TestMetadata.Integer("numberofemployees", "Employees"),
            TestMetadata.Decimal("v4_decimal", "Decimal"),
            TestMetadata.Money("v4_money", "Money"),
            TestMetadata.Money("creditlimit", "Credit Limit"),
            TestMetadata.Money("revenue", "Revenue"),
            TestMetadata.Boolean("creditonhold", "Credit Hold"),
            TestMetadata.DateTime("createdon", "Created On"),
            TestMetadata.DateTime("v4_datetime", "DateTime"),
            TestMetadata.DateTime("v4_dateonly", "DateOnly"),
            TestMetadata.Picklist("v4_optionset", "OptionSet"),
            TestMetadata.Lookup("primarycontactid", "Primary Contact", "contact"),
            TestMetadata.Lookup("parentaccountid", "Parent Account", "account")
        };
        return TestMetadata.Entity("account", "Account", baseCols.Concat(extraAttributes).ToArray());
    }

    private static async Task<CallToolResult> RunGetTablesFullAsync(EntityMetadata account)
    {
        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { account } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = account } },
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };
        var tool = new GetTablesTool(new MetadataService(fake.Client));
        var result = await tool.get_tables(entity_name: "account", detail_level: "full", include_relationships: false);
        Assert.IsFalse(result.IsError == true, result.GetText());
        return result;
    }

    [TestMethod]
    public void All36BusinessRuleFixtures_ReturnExactGoldenDsl_AndZeroXaml()
    {
        var fixtures = GetFixtures("BusinessRuleFixtures.", n => !n.Contains("CalculatedColumn", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(36, fixtures.Length, "Expected 36 real DEVKITV4 Business Rule XAML fixtures.");

        var golden = LoadGoldenSection("businessRules");
        CollectionAssert.AreEquivalent(golden.Keys.ToArray(), fixtures, "Business Rule golden snapshot keys must match embedded fixtures 1:1.");

        foreach (var file in fixtures)
        {
            var xaml = ReadResource("BusinessRuleFixtures." + file);
            var entry = new BusinessRuleDetailEntry
            {
                RuleId = Guid.NewGuid().ToString(),
                Name = Path.GetFileNameWithoutExtension(file),
                EntityName = "account",
                TriggerScope = "all_forms"
            };
            BusinessRuleXamlDecompiler.Decompile(xaml, entry, null);
            entry.RuleText = BusinessRuleTextRenderer.Render(entry.Steps);

            Assert.AreEqual("complete", entry.XamlParseStatus, $"BR '{file}' must decompile completely.");
            Assert.IsNull(entry.ParseIssues, $"BR '{file}' must have no parse issues.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(entry.RuleText), $"BR '{file}' produced empty ruleText.");

            var serialized = JsonSerializer.Serialize(entry, McpJsonOptions);
            AssertZeroXamlInJson(serialized, $"BR '{file}'");
            using var doc = JsonDocument.Parse(serialized);
            Assert.IsFalse(doc.RootElement.TryGetProperty("steps", out _), $"BR '{file}': serialized JSON must omit steps AST.");

            var actualDsl = NormalizeNewlines(doc.RootElement.GetProperty("ruleText").GetString() ?? "");
            Assert.AreEqual(golden[file], actualDsl, $"BR '{file}' DSL mismatch.");
        }
    }

    [TestMethod]
    public async Task All19CalculatedFixtures_ViaGetTablesTool_ReturnExactGoldenDsl_AndZeroXaml()
    {
        var fixtures = GetFixtures("CalculatedColumnFixtures.", n => n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(19, fixtures.Length, "Expected 19 real DEVKITV4 Calculated Column XAML fixtures.");

        var golden = LoadGoldenSection("calculated");
        CollectionAssert.AreEquivalent(golden.Keys.ToArray(), fixtures, "Calculated golden snapshot keys must match embedded fixtures 1:1.");

        var attrs = fixtures.Select(f =>
            CreateFormulaAttribute(Path.GetFileNameWithoutExtension(f), 1, ReadResource("CalculatedColumnFixtures." + f))).ToList();
        var result = await RunGetTablesFullAsync(CreateAccountEntityWithAttributes(attrs));

        var rawJson = result.StructuredContent!.Value.GetRawText();
        AssertZeroXamlInJson(rawJson, "Calculated GetTablesTool StructuredContent");
        AssertZeroXamlInJson(result.GetText(), "Calculated GetTablesTool Text");

        using var doc = JsonDocument.Parse(rawJson);
        var byName = doc.RootElement.GetProperty("table").GetProperty("attributes").EnumerateArray()
            .ToDictionary(a => a.GetProperty("logicalName").GetString()!, StringComparer.OrdinalIgnoreCase);

        foreach (var file in fixtures)
        {
            var colName = Path.GetFileNameWithoutExtension(file);
            var attr = byName[colName];
            Assert.AreEqual("Calculated", attr.GetProperty("sourceType").GetString(), $"Calculated '{file}' sourceType.");
            Assert.IsTrue(attr.TryGetProperty("formulaDependencies", out _), $"Calculated '{file}' must include formulaDependencies.");
            var actualDsl = NormalizeNewlines(attr.GetProperty("formulaText").GetString() ?? "");
            Assert.AreEqual(golden[file], actualDsl, $"Calculated '{file}' DSL mismatch.");
        }
    }

    [TestMethod]
    public async Task All12RollupFixtures_ViaGetTablesTool_ReturnExactGoldenDsl_AndZeroXaml()
    {
        var fixtures = GetFixtures("RollupColumnFixtures.", n => n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(12, fixtures.Length, "Expected 12 real DEVKITV4 Rollup Column XAML fixtures.");

        var golden = LoadGoldenSection("rollup");
        CollectionAssert.AreEquivalent(golden.Keys.ToArray(), fixtures, "Rollup golden snapshot keys must match embedded fixtures 1:1.");

        var attrs = fixtures.Select(f =>
            CreateFormulaAttribute(Path.GetFileNameWithoutExtension(f), 2, ReadResource("RollupColumnFixtures." + f), "Decimal")).ToList();
        var result = await RunGetTablesFullAsync(CreateAccountEntityWithAttributes(attrs));

        var rawJson = result.StructuredContent!.Value.GetRawText();
        AssertZeroXamlInJson(rawJson, "Rollup GetTablesTool StructuredContent");
        AssertZeroXamlInJson(result.GetText(), "Rollup GetTablesTool Text");

        using var doc = JsonDocument.Parse(rawJson);
        var byName = doc.RootElement.GetProperty("table").GetProperty("attributes").EnumerateArray()
            .ToDictionary(a => a.GetProperty("logicalName").GetString()!, StringComparer.OrdinalIgnoreCase);

        foreach (var file in fixtures)
        {
            var colName = Path.GetFileNameWithoutExtension(file);
            var attr = byName[colName];
            Assert.AreEqual("Rollup", attr.GetProperty("sourceType").GetString(), $"Rollup '{file}' sourceType.");
            Assert.IsTrue(attr.TryGetProperty("formulaDependencies", out _), $"Rollup '{file}' must include formulaDependencies.");
            var actualDsl = NormalizeNewlines(attr.GetProperty("formulaText").GetString() ?? "");
            Assert.AreEqual(golden[file], actualDsl, $"Rollup '{file}' DSL mismatch.");
        }
    }

    [TestMethod]
    public async Task All13PowerFxFixtures_ViaGetTablesTool_ReturnExactGoldenDsl_Dependencies_AndZeroXaml()
    {
        var fixtures = GetFixtures("PowerFxColumnFixtures.", n => n.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(13, fixtures.Length, "Expected 13 real DEVKITV4 Power Fx Column fixtures.");

        var golden = LoadGoldenSection("powerFx");
        CollectionAssert.AreEquivalent(golden.Keys.ToArray(), fixtures, "Power Fx golden snapshot keys must match embedded fixtures 1:1.");

        // Include the referenced Calculated and Rollup columns so recursive chaining expansion (DKFX-E02) is proven end-to-end.
        var chainedCalc = CreateFormulaAttribute("devkit_calc_a01_strfuncs", 1, ReadResource("CalculatedColumnFixtures.devkit_calc_a01_strfuncs.xml"), "String");
        var chainedRollup = CreateFormulaAttribute("devkit_ru_a01_sum_money", 2, ReadResource("RollupColumnFixtures.devkit_ru_a01_sum_money.xml"), "Money");

        var parsedFixtures = new List<(string File, string LogicalName, JsonElement Root)>();
        var attrs = new List<AttributeMetadata> { chainedCalc, chainedRollup };
        foreach (var file in fixtures)
        {
            var root = JsonDocument.Parse(ReadResource("PowerFxColumnFixtures." + file)).RootElement.Clone();
            var logicalName = root.GetProperty("logicalName").GetString()!;
            var typeName = root.GetProperty("type").GetString()!;
            var formulaText = root.GetProperty("formulaText").GetString()!;
            parsedFixtures.Add((file, logicalName, root));
            attrs.Add(CreateFormulaAttribute(logicalName, 3, formulaText, typeName));
        }

        var result = await RunGetTablesFullAsync(CreateAccountEntityWithAttributes(attrs));

        var rawJson = result.StructuredContent!.Value.GetRawText();
        AssertZeroXamlInJson(rawJson, "PowerFx GetTablesTool StructuredContent");
        AssertZeroXamlInJson(result.GetText(), "PowerFx GetTablesTool Text");

        using var doc = JsonDocument.Parse(rawJson);
        var byName = doc.RootElement.GetProperty("table").GetProperty("attributes").EnumerateArray()
            .ToDictionary(a => a.GetProperty("logicalName").GetString()!, StringComparer.OrdinalIgnoreCase);

        foreach (var (file, logicalName, expectedRoot) in parsedFixtures)
        {
            var attr = byName[logicalName];
            Assert.AreEqual("PowerFx", attr.GetProperty("sourceType").GetString(), $"PowerFx '{file}' sourceType.");
            var actualDsl = NormalizeNewlines(attr.GetProperty("formulaText").GetString() ?? "");
            Assert.AreEqual(golden[file], actualDsl, $"PowerFx '{file}' formulaText mismatch.");

            // Prove formulaDependencies match the live DEVKITV4 metadata snapshot 1:1.
            var expectedDeps = expectedRoot.GetProperty("formulaDependencies");
            var actualDeps = attr.GetProperty("formulaDependencies");
            Assert.AreEqual(expectedDeps.GetProperty("timeDependent").GetBoolean(),
                actualDeps.GetProperty("timeDependent").GetBoolean(), $"PowerFx '{file}' timeDependent mismatch.");
            Assert.AreEqual(expectedDeps.GetProperty("hasCrossTableDependencies").GetBoolean(),
                actualDeps.GetProperty("hasCrossTableDependencies").GetBoolean(), $"PowerFx '{file}' hasCrossTableDependencies mismatch.");
            Assert.AreEqual(JsonSerializer.Serialize(expectedDeps.GetProperty("byTable")),
                JsonSerializer.Serialize(actualDeps.GetProperty("byTable")), $"PowerFx '{file}' byTable dependencies mismatch.");
        }
    }

    [TestMethod]
    public async Task RollupFixtures_FormulaDependencies_IncludeChildParentLookupAndHierarchySelfParent()
    {
        var fixtureFiles = new[]
        {
            "devkit_ru_a01_sum_money.xml",
            "devkit_active_contact_count_rollup.xml",
            "devkit_ru_c01_filters_or.xml",
            "devkit_ru_b01_hier_self.xml"
        };

        var attrs = fixtureFiles.Select(f =>
            CreateFormulaAttribute(Path.GetFileNameWithoutExtension(f), 2, ReadResource("RollupColumnFixtures." + f), "Decimal")).ToList();
        var result = await RunGetTablesFullAsync(CreateAccountEntityWithAttributes(attrs));

        using var doc = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
        var byName = doc.RootElement.GetProperty("table").GetProperty("attributes").EnumerateArray()
            .ToDictionary(a => a.GetProperty("logicalName").GetString()!, StringComparer.OrdinalIgnoreCase);

        static Dictionary<string, string[]> DepsByTable(JsonElement attr) =>
            attr.GetProperty("formulaDependencies").GetProperty("byTable").EnumerateArray()
                .ToDictionary(
                    t => t.GetProperty("table").GetString()!,
                    t => t.GetProperty("columns").EnumerateArray().Select(c => c.GetString()!).ToArray(),
                    StringComparer.OrdinalIgnoreCase);

        // 1. devkit_ru_a01_sum_money: SUM(contact.creditlimit via contact_customer_accounts)
        var a01 = byName["devkit_ru_a01_sum_money"];
        var a01Deps = DepsByTable(a01);
        CollectionAssert.AreEquivalent(new[] { "creditlimit", "parentcustomerid" }, a01Deps["contact"]);
        Assert.IsTrue(a01.GetProperty("formulaDependencies").GetProperty("hasCrossTableDependencies").GetBoolean());

        // 2. devkit_active_contact_count_rollup: COUNT(contact.contactid via contact_customer_accounts WHERE statecode = 0)
        var r00 = byName["devkit_active_contact_count_rollup"];
        var r00Deps = DepsByTable(r00);
        CollectionAssert.AreEquivalent(new[] { "contactid", "parentcustomerid", "statecode" }, r00Deps["contact"]);

        // 3. devkit_ru_c01_filters_or: Hierarchy (account_parent_account) + SourceFilter + Related contact filter + Sum
        var c01 = byName["devkit_ru_c01_filters_or"];
        var c01Deps = DepsByTable(c01);
        CollectionAssert.AreEquivalent(new[] { "creditonhold", "parentaccountid", "v4_integer" }, c01Deps["account"]);
        CollectionAssert.AreEquivalent(
            new[] { "donotemail", "emailaddress1", "numberofchildren", "parentcustomerid", "statecode" },
            c01Deps["contact"]);

        // 4. devkit_ru_b01_hier_self: Self-Hierarchy on account (no child entity)
        var b01 = byName["devkit_ru_b01_hier_self"];
        var b01Deps = DepsByTable(b01);
        CollectionAssert.AreEquivalent(new[] { "parentaccountid", "statecode", "v4_money" }, b01Deps["account"]);
        Assert.IsFalse(b01.GetProperty("formulaDependencies").GetProperty("hasCrossTableDependencies").GetBoolean());
    }
}
