#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetBusinessRules;

[TestClass]
public sealed class BusinessRuleFixturesAndCompilerTests
{
    private const string FixturePrefix = "BusinessRuleFixtures.";

    private static readonly Assembly TestAssembly = typeof(BusinessRuleFixturesAndCompilerTests).Assembly;

    private static string[] GetAllFixtureNames() =>
        TestAssembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(FixturePrefix, StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string ReadFixture(string fileName)
    {
        var fullName = fileName.StartsWith(FixturePrefix, StringComparison.Ordinal)
            ? fileName
            : FixturePrefix + fileName;
        using var stream = TestAssembly.GetManifestResourceStream(fullName);
        Assert.IsNotNull(stream, $"Missing embedded fixture '{fullName}'.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [TestMethod]
    public void All38RealSampleFixtures_AreEmbeddedAndDecompileCompletely()
    {
        var allFixtures = GetAllFixtureNames();
        Assert.HasCount(38, allFixtures, "Expected all 38 DEVKITV4 real XAML fixtures (S01-S08, 27 DKBR-*, and DKBR-GEN-01..03).");

        var businessRuleFixtures = allFixtures
            .Where(n => !n.Contains("CalculatedColumn", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.HasCount(36, businessRuleFixtures);

        foreach (var resourceName in businessRuleFixtures)
        {
            var xaml = ReadFixture(resourceName);
            var entry = new BusinessRuleDetailEntry();
            BusinessRuleXamlDecompiler.Decompile(xaml, entry, null);
            var ruleText = BusinessRuleTextRenderer.Render(entry.Steps);

            Assert.AreEqual("complete", entry.XamlParseStatus,
                $"Fixture '{resourceName}' failed complete decompile: issues={string.Join("; ", entry.ParseIssues?.Select(i => $"{i.Code}:{i.Message}") ?? [])}");
            Assert.IsNull(entry.ParseIssues, $"Fixture '{resourceName}' had parse issues.");
            Assert.IsNotNull(entry.Steps, $"Fixture '{resourceName}' produced null steps.");
            Assert.IsTrue(entry.Steps.Count > 0, $"Fixture '{resourceName}' produced 0 steps.");
            Assert.IsFalse(string.IsNullOrWhiteSpace(ruleText), $"Fixture '{resourceName}' produced empty ruleText.");
        }

        // Verify calculated-column reference fixtures S07 and S08 are also embedded and valid XML
        var s07 = ReadFixture("S07-CalculatedColumn-ElseIf-AndOr-String.xml");
        var s08 = ReadFixture("S08-CalculatedColumn-RelatedEmail.xml");
        Assert.IsNotNull(XDocument.Parse(s07).Root);
        Assert.IsNotNull(XDocument.Parse(s08).Root);
        StringAssert.Contains(s08, "related_primarycontactid#contact");
    }

    [TestMethod]
    public void Compiler_Gen01ComplexAllForms_MatchesRealFixtureRuleText()
    {
        var json = JsonNode.Parse("""
        {
          "name": "DKBR-GEN-01 Complex All Forms",
          "scope": "all_forms",
          "branches": [
            {
              "name": "CreditHold + HighMoney + InvalidDate",
              "logic": "and",
              "conditions": [
                { "field": "creditonhold", "operator": "equal", "value": true },
                { "field": "v4_money", "operator": "greater_than", "value": 10000 },
                { "field": "v4_datetime", "operator": "not_null" },
                { "field": "v4_datetime", "operator": "less_than", "compare_field": "v4_dateonly" }
              ],
              "actions": [
                { "type": "set_required", "field": "v4_memo", "label": "Require v4_memo" },
                { "type": "lock", "field": "v4_money", "label": "Lock v4_money" },
                { "type": "show_error", "field": "v4_datetime", "label": "Show DateTime error", "message": "DateTime phải sau DateOnly" }
              ]
            },
            {
              "name": "CreditHold + HighMoney",
              "logic": "and",
              "conditions": [
                { "field": "creditonhold", "operator": "equal", "value": true },
                { "field": "v4_money", "operator": "greater_than", "value": 10000 }
              ],
              "actions": [
                { "type": "set_required", "field": "v4_memo", "label": "Require v4_memo" },
                { "type": "lock", "field": "v4_money", "label": "Lock v4_money" },
                { "type": "set_value", "field": "v4_integer", "label": "Set v4_integer formula", "formula": { "field": "numberofemployees", "op": "add", "value": 30 } }
              ]
            },
            {
              "name": "Category B or Preferred",
              "logic": "or",
              "conditions": [
                { "field": "v4_optionset", "operator": "equal", "value": "Category_B" },
                { "field": "accountcategorycode", "operator": "equal", "value": 1 }
              ],
              "actions": [
                { "type": "set_optional", "field": "v4_memo", "label": "Optional v4_memo" },
                { "type": "unlock", "field": "v4_money", "label": "Unlock v4_money" },
                {
                  "type": "recommendation",
                  "field": "v4_memo",
                  "label": "Recommend v4_memo",
                  "title": "Gợi ý",
                  "details": "Account phân loại chuẩn nên có ghi chú",
                  "actions": [
                    { "type": "set_value", "field": "v4_memo", "label": "Set Normal flow", "value": "Normal flow" }
                  ]
                }
              ]
            },
            {
              "name": "Default branch",
              "is_else": true,
              "actions": [
                { "type": "hide", "field": "v4_memo", "label": "Hide v4_memo" },
                { "type": "clear", "field": "v4_datetime", "label": "Clear v4_datetime" },
                { "type": "set_default", "field": "v4_string", "label": "Default v4_string", "value": "Standard account" }
              ]
            }
          ]
        }
        """);

        var (compiledXaml, compiledText) = ValidateCompileAndDecompile(json);
        var fixtureText = DecompileText(ReadFixture("DKBR-GEN-01_ComplexAllForms.xml"));

        Assert.AreEqual(NormalizeLines(fixtureText), NormalizeLines(compiledText));
        StringAssert.Contains(compiledXaml, "xmlns:mcwo=");
        Assert.IsFalse(compiledXaml.Contains("xmlns:mxsw=", StringComparison.Ordinal));
        StringAssert.Contains(compiledXaml, "ActionType\">4<");
    }

    [TestMethod]
    public void Compiler_Gen02OneFormFormulaCustomer_MatchesRealFixtureAndTargetTypes()
    {
        var json = JsonNode.Parse("""
        {
          "name": "DKBR-GEN-02 One Form Formula & Customer",
          "scope": "form",
          "form": "Account DevKitV4",
          "branches": [
            {
              "name": "Money > CreditLimit+1000 AND Customer = Abagail",
              "logic": "and",
              "conditions": [
                { "field": "v4_money", "operator": "greater_than", "formula": { "field": "creditlimit", "op": "add", "value": 1000 } },
                { "field": "devkit_brcustomer", "operator": "equal", "lookup": { "entity": "contact", "id": "ac4ba319-fd9d-f111-b8dd-6045bd05941e" } }
              ],
              "actions": [
                { "type": "set_value", "field": "lastusedincampaign", "label": "Set lastusedincampaign = v4_dateonly + 7d", "formula": { "field": "v4_dateonly", "op": "add", "days": 7 } },
                { "type": "set_value", "field": "devkit_brcustomer", "label": "Set Customer to Account", "lookup": { "entity": "account", "id": "4b4d8c4a-bda2-f111-aaac-000d3a3ae456" } }
              ]
            },
            {
              "is_else": true,
              "actions": [
                { "type": "unlock", "field": "v4_money", "label": "Unlock v4_money" }
              ]
            }
          ]
        }
        """);

        var (compiledXaml, compiledText) = ValidateCompileAndDecompile(json);
        var fixtureText = DecompileText(ReadFixture("DKBR-GEN-02_OneFormFormulaCustomer.xml"));

        Assert.AreEqual(NormalizeLines(fixtureText), NormalizeLines(compiledText));
        StringAssert.Contains(compiledXaml, "xmlns:mxsw=");
        StringAssert.Contains(compiledXaml, "<mxsw:XrmTimeSpan Days=\"7\" Hours=\"0\" Minutes=\"0\" Months=\"0\" Years=\"0\" />");
        StringAssert.Contains(compiledXaml, "Abagail&amp;#160;Keebler");
        StringAssert.Contains(compiledXaml, "Langworth&amp;#44;&amp;#160;Daniel&amp;#160;and&amp;#160;Ruecker");
        // Condition Lookup Guid uses s:Guid; Action Lookup uses mxs:EntityReference
        StringAssert.Contains(compiledXaml, "Value=\"s:Guid\"");
        StringAssert.Contains(compiledXaml, "Value=\"mxs:EntityReference\"");
    }

    [TestMethod]
    public void Compiler_Gen03EntityScopeDisjoint_MatchesRealFixtureAndXmlEscapes()
    {
        var json = JsonNode.Parse("""
        {
          "name": "DKBR-GEN-03 Entity Scope Disjoint",
          "scope": "entity",
          "branches": [
            {
              "name": "SIC contains TECH and StockExchange not TEST",
              "logic": "and",
              "conditions": [
                { "field": "sic", "operator": "contains", "value": "TECH" },
                { "field": "stockexchange", "operator": "does_not_contain", "value": "TEST" }
              ],
              "actions": [
                { "type": "set_value", "field": "address1_city", "value": "Ho Chi Minh" },
                { "type": "set_value", "field": "address1_country", "value": "Vietnam" },
                { "type": "show_error", "field": "sic", "message": "Mã SIC có \"TECH\" & <cần duyệt>" }
              ]
            },
            {
              "is_else": true,
              "actions": [
                { "type": "clear", "field": "address1_city" }
              ]
            }
          ]
        }
        """);

        var (compiledXaml, compiledText) = ValidateCompileAndDecompile(json);
        var fixtureText = DecompileText(ReadFixture("DKBR-GEN-03_EntityScopeDisjoint.xml"));

        Assert.AreEqual(NormalizeLines(fixtureText), NormalizeLines(compiledText));
        StringAssert.Contains(compiledXaml, "ConditionOperator\">DoesNotContain<");
        StringAssert.Contains(compiledXaml, "&quot;TECH&quot; &amp; &lt;cần duyệt&gt;");
    }

    [TestMethod]
    public void Compiler_All11DataTypesAndAllTextOperatorsAndImageNull_DecompileComplete()
    {
        var json = JsonNode.Parse("""
        {
          "name": "DKBR-GEN-ALL-TYPES",
          "scope": "all_forms",
          "branches": [
            {
              "logic": "and",
              "conditions": [
                { "field": "v4_string", "operator": "equal", "value": "A" },
                { "field": "v4_string", "operator": "not_equal", "value": "B" },
                { "field": "v4_string", "operator": "contains", "value": "C" },
                { "field": "v4_string", "operator": "does_not_contain", "value": "D" },
                { "field": "v4_string", "operator": "begins_with", "value": "E" },
                { "field": "v4_string", "operator": "does_not_begin_with", "value": "F" },
                { "field": "v4_string", "operator": "ends_with", "value": "G" },
                { "field": "v4_string", "operator": "does_not_end_with", "value": "H" },
                { "field": "v4_memo", "operator": "null" },
                { "field": "devkit_brimage", "operator": "not_null" }
              ],
              "actions": [
                { "type": "set_value", "field": "v4_string", "value": "URGENT" },
                { "type": "set_value", "field": "v4_memo", "source_field": "v4_string" },
                { "type": "set_value", "field": "v4_boolean", "value": true },
                { "type": "set_value", "field": "v4_integer", "value": 60 },
                { "type": "set_value", "field": "v4_decimal", "value": 12.5 },
                { "type": "set_value", "field": "v4_float", "value": 3.14 },
                { "type": "set_value", "field": "v4_money", "value": 1000 },
                { "type": "set_value", "field": "v4_dateonly", "value": "2026-12-25" },
                { "type": "set_value", "field": "v4_datetime", "value": "2026-12-25T02:30:00Z" },
                { "type": "set_value", "field": "v4_optionset", "value": "Category_C" },
                { "type": "set_value", "field": "v4_lookup", "lookup": { "entity": "contact", "id": "ac4ba319-fd9d-f111-b8dd-6045bd05941e" } },
                { "type": "set_value", "field": "v4_decimal", "formula": { "field": "v4_decimal", "op": "multiply", "value": 1.1 } },
                { "type": "set_value", "field": "v4_float", "formula": { "field": "v4_float", "op": "divide", "value": 2 } },
                { "type": "set_value", "field": "v4_integer", "formula": { "field": "v4_integer", "op": "subtract", "value_field": "numberofemployees" } }
              ]
            }
          ]
        }
        """);

        var (xaml, text) = ValidateCompileAndDecompile(json);
        StringAssert.Contains(xaml, "2026-12-25T00:00:00\""); // DateOnly without Z
        StringAssert.Contains(xaml, "2026-12-25T02:30:00Z\""); // DateTime UTC with Z
        StringAssert.Contains(xaml, "WorkflowPropertyType.OptionSetValue, \"100000002\", \"Picklist\"");
        StringAssert.Contains(xaml, "WorkflowPropertyType.Decimal, \"12.5\"");
        StringAssert.Contains(xaml, "WorkflowPropertyType.Float, \"3.14\"");
        StringAssert.Contains(text, "DOES NOT BEGIN WITH \"F\"");
        StringAssert.Contains(text, "DOES NOT END WITH \"H\"");
        StringAssert.Contains(text, "account.devkit_brimage IS NOT NULL");
    }

    private static (string Xaml, string RuleText) ValidateCompileAndDecompile(JsonNode? json)
    {
        var def = BusinessRuleDefinition.Parse(json, out var parseErrors);
        Assert.HasCount(0, parseErrors, string.Join("; ", parseErrors.Select(e => e.Message)));

        var provider = TestAccountMetadataProvider.CreateDefault();
        var validation = BusinessRuleValidator.Validate(def, "account", provider);
        Assert.IsTrue(validation.IsValid, string.Join("; ", validation.Errors.Select(e => $"{e.Code}:{e.Path}:{e.Message}")));

        var xaml = BusinessRuleXamlCompiler.Compile(validation.Rule!, Guid.Parse("714e4ca6-3559-4b3b-bef8-76f8e5b5edc4"));
        var entry = new BusinessRuleDetailEntry();
        BusinessRuleXamlDecompiler.Decompile(xaml, entry, null);
        Assert.AreEqual("complete", entry.XamlParseStatus,
            string.Join("; ", entry.ParseIssues?.Select(i => $"{i.Code}:{i.Message}") ?? []));
        Assert.IsNull(entry.ParseIssues);
        var text = BusinessRuleTextRenderer.Render(entry.Steps);
        Assert.IsFalse(string.IsNullOrWhiteSpace(text));
        return (xaml, text!);
    }

    [TestMethod]
    public void Compiler_XmlnsMxsq_ReferencesMicrosoftXrmSdkAssembly()
    {
        var json = JsonNode.Parse("""
        {
          "name": "Boolean Condition With Else",
          "description": "When v4_boolean is No, set v4_dateonly as optional and lock it. Otherwise, set v4_dateonly as required and unlock it.",
          "scope": "entity",
          "branches": [
            {
              "name": "Flag is No",
              "logic": "and",
              "conditions": [
                { "field": "v4_boolean", "operator": "equal", "value": false }
              ],
              "actions": [
                { "type": "set_optional", "field": "v4_dateonly" },
                { "type": "lock", "field": "v4_dateonly" }
              ]
            },
            {
              "is_else": true,
              "actions": [
                { "type": "set_required", "field": "v4_dateonly" },
                { "type": "unlock", "field": "v4_dateonly" }
              ]
            }
          ]
        }
        """)!;

        var (xaml, compiledText) = ValidateCompileAndDecompile(json);
        var doc = XDocument.Parse(xaml);
        var mxsq = doc.Root!.Attribute(XNamespace.Xmlns + "mxsq")?.Value;

        Assert.AreEqual(
            "clr-namespace:Microsoft.Xrm.Sdk.Query;assembly=Microsoft.Xrm.Sdk, Version=9.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35",
            mxsq);
        Assert.IsFalse(xaml.Contains("assembly=Microsoft.Xrm.Sdk.Query", StringComparison.Ordinal));
        Assert.IsFalse(string.IsNullOrWhiteSpace(compiledText));
    }

    private static string DecompileText(string xaml)
    {
        var entry = new BusinessRuleDetailEntry();
        BusinessRuleXamlDecompiler.Decompile(xaml, entry, null);
        Assert.AreEqual("complete", entry.XamlParseStatus);
        return BusinessRuleTextRenderer.Render(entry.Steps)!;
    }

    private static string NormalizeLines(string s) => s.Replace("\r\n", "\n").Trim();
}
