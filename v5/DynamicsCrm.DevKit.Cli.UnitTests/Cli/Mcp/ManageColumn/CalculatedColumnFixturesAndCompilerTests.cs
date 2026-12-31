#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn
{
    [TestClass]
    public sealed class CalculatedColumnFixturesAndCompilerTests
    {
        private const string FixturePrefix = "CalculatedColumnFixtures.";

        private static IReadOnlyList<string> GetAllFixtureNames()
        {
            var asm = Assembly.GetExecutingAssembly();
            return asm.GetManifestResourceNames()
                .Where(n => n.StartsWith(FixturePrefix, StringComparison.Ordinal) && n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string LoadFixture(string fileName)
        {
            var asm = Assembly.GetExecutingAssembly();
            var fullName = fileName.StartsWith(FixturePrefix, StringComparison.Ordinal)
                ? fileName
                : FixturePrefix + fileName;
            using var stream = asm.GetManifestResourceStream(fullName);
            Assert.IsNotNull(stream, $"Missing embedded fixture '{fullName}'.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        internal static InMemoryCalculatedMetadataProvider CreateAccountLabMetadata()
        {
            var account = new CalcEntityMetadata { LogicalName = "account" };
            account.Columns["name"] = new CalcColumnMetadata { LogicalName = "name", AttributeType = "String" };
            account.Columns["sic"] = new CalcColumnMetadata { LogicalName = "sic", AttributeType = "String" };
            account.Columns["v4_string"] = new CalcColumnMetadata { LogicalName = "v4_string", AttributeType = "String" };
            account.Columns["v4_memo"] = new CalcColumnMetadata { LogicalName = "v4_memo", AttributeType = "Memo" };
            account.Columns["v4_integer"] = new CalcColumnMetadata { LogicalName = "v4_integer", AttributeType = "Integer" };
            account.Columns["v4_decimal"] = new CalcColumnMetadata { LogicalName = "v4_decimal", AttributeType = "Decimal" };
            account.Columns["v4_money"] = new CalcColumnMetadata { LogicalName = "v4_money", AttributeType = "Money" };
            account.Columns["creditlimit"] = new CalcColumnMetadata { LogicalName = "creditlimit", AttributeType = "Money" };
            account.Columns["revenue"] = new CalcColumnMetadata { LogicalName = "revenue", AttributeType = "Money" };
            account.Columns["numberofemployees"] = new CalcColumnMetadata { LogicalName = "numberofemployees", AttributeType = "Integer" };
            account.Columns["creditonhold"] = new CalcColumnMetadata { LogicalName = "creditonhold", AttributeType = "Boolean" };
            account.Columns["v4_datetime"] = new CalcColumnMetadata
            {
                LogicalName = "v4_datetime",
                AttributeType = "DateTime",
                DateTimeBehavior = "UserLocal",
                DateTimeFormat = "DateAndTime"
            };
            account.Columns["v4_dateonly"] = new CalcColumnMetadata
            {
                LogicalName = "v4_dateonly",
                AttributeType = "DateTime",
                DateTimeBehavior = "TimeZoneIndependent",
                DateTimeFormat = "DateOnly"
            };
            account.Columns["lastusedincampaign"] = new CalcColumnMetadata
            {
                LogicalName = "lastusedincampaign",
                AttributeType = "DateTime",
                DateTimeBehavior = "UserLocal",
                DateTimeFormat = "DateOnly"
            };
            account.Columns["devkit_src_dateonly"] = new CalcColumnMetadata
            {
                LogicalName = "devkit_src_dateonly",
                AttributeType = "DateTime",
                DateTimeBehavior = "DateOnly",
                DateTimeFormat = "DateOnly"
            };
            account.Columns["primarycontactid"] = new CalcColumnMetadata
            {
                LogicalName = "primarycontactid",
                AttributeType = "Lookup",
                LookupTargets = new[] { "contact" }
            };
            account.Columns["devkit_brcustomer"] = new CalcColumnMetadata
            {
                LogicalName = "devkit_brcustomer",
                AttributeType = "Customer",
                LookupTargets = new[] { "account", "contact" }
            };
            account.Columns["ownerid"] = new CalcColumnMetadata
            {
                LogicalName = "ownerid",
                AttributeType = "Owner",
                LookupTargets = new[] { "systemuser", "team" }
            };
            account.Columns["devkit_brfile"] = new CalcColumnMetadata { LogicalName = "devkit_brfile", AttributeType = "File" };
            account.Columns["devkit_brimage"] = new CalcColumnMetadata { LogicalName = "devkit_brimage", AttributeType = "Image" };
            account.Columns["v4_multipicklist"] = new CalcColumnMetadata { LogicalName = "v4_multipicklist", AttributeType = "MultiSelectPicklist" };

            var optCol = new CalcColumnMetadata { LogicalName = "v4_optionset", AttributeType = "Picklist" };
            optCol.Options[100000000] = "Category A";
            optCol.Options[100000001] = "Category B";
            optCol.Options[100000002] = "Category C";
            optCol.Options[100000003] = "Category D";
            account.Columns["v4_optionset"] = optCol;

            var contact = new CalcEntityMetadata { LogicalName = "contact" };
            contact.Columns["fullname"] = new CalcColumnMetadata { LogicalName = "fullname", AttributeType = "String" };
            contact.Columns["emailaddress1"] = new CalcColumnMetadata { LogicalName = "emailaddress1", AttributeType = "String" };
            contact.Columns["donotemail"] = new CalcColumnMetadata { LogicalName = "donotemail", AttributeType = "Boolean" };
            contact.Columns["creditlimit"] = new CalcColumnMetadata { LogicalName = "creditlimit", AttributeType = "Money" };
            contact.Columns["description"] = new CalcColumnMetadata { LogicalName = "description", AttributeType = "Memo" };
            contact.Columns["birthdate"] = new CalcColumnMetadata
            {
                LogicalName = "birthdate",
                AttributeType = "DateTime",
                DateTimeBehavior = "DateOnly",
                DateTimeFormat = "DateOnly"
            };

            return new InMemoryCalculatedMetadataProvider(account, contact);
        }

        [TestMethod]
        public void All19RealDataverseFixtures_EmbeddedAndDecompileCompletelyWithZeroIssues()
        {
            var fixtures = GetAllFixtureNames();
            Assert.AreEqual(19, fixtures.Count, $"Expected 19 embedded Calculated Column XAML fixtures, found {fixtures.Count}.");

            foreach (var name in fixtures)
            {
                var xaml = LoadFixture(name);
                var result = CalculatedColumnXamlDecompiler.Decompile(xaml);
                Assert.AreEqual("complete", result.ParseStatus,
                    $"Fixture '{name}' failed complete decompilation: {string.Join("; ", result.ParseIssues)}");
                Assert.AreEqual(0, result.ParseIssues.Count, $"Fixture '{name}' reported parse issues.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(result.FormulaText), $"Fixture '{name}' produced empty FormulaText.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(result.TargetAttribute), $"Fixture '{name}' missing TargetAttribute.");
                Assert.IsTrue(result.Branches.Count >= 1, $"Fixture '{name}' expected >= 1 branch.");
            }
        }

        [TestMethod]
        public void RealFixtures_SpecificDecompiledFormulaTextMatchesDataverseDefinitions()
        {
            // S08: Unconditional related N:1 email
            var s08 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_primarycontactemailcalc.xml"));
            Assert.AreEqual("primarycontactid.emailaddress1", s08.FormulaText);

            // A01: Concat(5 args) + TrimLeft + TrimRight + related N:1
            var a01 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_a01_strfuncs.xml"));
            Assert.AreEqual("CONCAT(TRIMLEFT(v4_string, 2), \" | \", TRIMRIGHT(name, 3), \" | \", primarycontactid.fullname)", a01.FormulaText);

            // B01: Nested arithmetic + negative literal -1.25
            var b01 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_b01_decmath.xml"));
            StringAssert.Contains(b01.FormulaText, "((v4_decimal + 10.5) * 2 - v4_integer) / 3");
            StringAssert.Contains(b01.FormulaText, "ELSE -1.25");

            // B02: Money math + OR
            var b02 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_b02_money.xml"));
            StringAssert.Contains(b02.FormulaText, "v4_money >= 1000 OR creditlimit > 5000");
            StringAssert.Contains(b02.FormulaText, "v4_money * 0.9 + creditlimit");

            // C01, C02, C03: All 16 DateTime functions + NOW()
            var c01 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_c01_dt_add.xml"));
            foreach (var fn in new[] { "ADDHOURS(3, NOW())", "ADDDAYS(5, v4_datetime)", "ADDWEEKS(2, v4_datetime)", "ADDMONTHS(1, v4_datetime)", "ADDYEARS(1, v4_datetime)" })
                StringAssert.Contains(c01.FormulaText, fn);

            var c02 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_c02_dt_sub.xml"));
            foreach (var fn in new[] { "SUBTRACTHOURS(2, v4_datetime)", "SUBTRACTDAYS(7, v4_datetime)", "SUBTRACTWEEKS(1, v4_datetime)", "SUBTRACTMONTHS(3, v4_datetime)", "SUBTRACTYEARS(1, v4_datetime)" })
                StringAssert.Contains(c02.FormulaText, fn);

            var c03 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_c03_dt_diff.xml"));
            foreach (var fn in new[] { "DIFFINMINUTES(v4_datetime, NOW())", "DIFFINHOURS(v4_datetime, NOW())", "DIFFINDAYS(v4_datetime, NOW())", "DIFFINMONTHS(v4_datetime, NOW())", "DIFFINYEARS(v4_datetime, NOW())" })
                StringAssert.Contains(c03.FormulaText, fn);

            // D01: All text operators + Null + Boolean output
            var d01 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_d01_bool.xml"));
            foreach (var token in new[] { "CONTAINS \"VIP\"", "DOES NOT CONTAIN \"TEST\"", "BEGINS WITH \"A\"", "DOES NOT BEGIN WITH \"Z\"", "ENDS WITH \"9\"", "DOES NOT END WITH \"0\"", "sic DOES NOT CONTAIN DATA", "THEN true", "ELSE false" })
                StringAssert.Contains(d01.FormulaText, token);

            // D03: DateOnly ADDDAYS with omitted ELSE
            var d03 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_d03_dateonly.xml"));
            Assert.AreEqual(1, d03.Branches.Count);
            Assert.AreEqual("IF devkit_src_dateonly CONTAINS DATA THEN ADDDAYS(14, devkit_src_dateonly)", d03.FormulaText);

            // E03: Lookup NotNull + Field-vs-Field LessThan
            var e03 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_e03_lookup_cmp.xml"));
            StringAssert.Contains(e03.FormulaText, "primarycontactid CONTAINS DATA AND v4_dateonly < lastusedincampaign");

            // E04: Omitted ELSE
            var e04 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_e04_noelse.xml"));
            Assert.AreEqual("IF v4_integer > 100 THEN \"Over 100\"", e04.FormulaText);

            // GEN-01..03: All 3 Proof-of-Generation fixtures
            var gen1 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_gen_01_str.xml"));
            StringAssert.Contains(gen1.FormulaText, "CONCAT(TRIMLEFT(name, 2), \" | \", TRIMRIGHT(v4_string, 2), \" <\", primarycontactid.emailaddress1, \">\")");
            StringAssert.Contains(gen1.FormulaText, "ELSE \"No Profile\"");

            var gen2 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_gen_02_math.xml"));
            StringAssert.Contains(gen2.FormulaText, "ELSE -50.25");

            var gen3 = CalculatedColumnXamlDecompiler.Decompile(LoadFixture("devkit_calc_gen_03_diff.xml"));
            StringAssert.Contains(gen3.FormulaText, "DIFFINDAYS(v4_datetime, NOW())");
            StringAssert.Contains(gen3.FormulaText, "ELSE -1");
        }

        [TestMethod]
        public void FormulaReferenceHelper_DetectsTimeDependentNowOperatorInRealCalculatedFixtures()
        {
            foreach (var timeFixture in new[] { "devkit_calc_c01_dt_add.xml", "devkit_calc_c03_dt_diff.xml", "devkit_calc_gen_03_diff.xml" })
            {
                var attr = new IntegerAttributeMetadata { LogicalName = "devkit_test_now", SourceType = 1 };
                attr.FormulaDefinition = LoadFixture(timeFixture);
                var deps = FormulaReferenceHelper.ExtractDependencies("account", attr);
                Assert.IsNotNull(deps);
                Assert.IsTrue(deps.TimeDependent, $"Expected TimeDependent=true for '{timeFixture}' (contains ExpressionOperator=Now).");
            }

            foreach (var nonTimeFixture in new[] { "devkit_calc_a01_strfuncs.xml", "devkit_calc_b01_decmath.xml", "devkit_calc_d03_dateonly.xml" })
            {
                var attr = new StringAttributeMetadata { LogicalName = "devkit_test_static", SourceType = 1 };
                attr.FormulaDefinition = LoadFixture(nonTimeFixture);
                var deps = FormulaReferenceHelper.ExtractDependencies("account", attr);
                Assert.IsNotNull(deps);
                Assert.IsFalse(deps.TimeDependent, $"Expected TimeDependent=false for '{nonTimeFixture}'.");
            }
        }

        [TestMethod]
        public void Compiler_UnconditionalShorthandStringFunctions_OmitsMxsqAndEnforcesOutputTargetType()
        {
            var json = """
            {
              "value": {
                "fn": "Concat",
                "args": [
                  { "fn": "trim_left", "args": [ { "field": "v4_string" }, { "literal": 2 } ] },
                  { "literal": " | " },
                  { "fn": "trim_right", "args": [ { "field": "name" }, { "literal": 3 } ] },
                  { "literal": " | " },
                  { "field": "primarycontactid.fullname" }
                ]
              }
            }
            """;

            var xaml = ValidateAndCompile(json, "account", "devkit_calc_test_a01", "string");
            var doc = XDocument.Parse(xaml);

            // Unconditional formula must NOT include xmlns:mxsq
            Assert.IsNull(doc.Root!.Attribute(XNamespace.Xmlns + "mxsq"), "Unconditional XAML should omit xmlns:mxsq.");
            Assert.AreEqual("XrmWorkflow00000000000000000000000000000000", doc.Root.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Class")?.Value);

            // Every ReferenceLiteral inside SetAttributeValueStep must have Value="x:String" (even integer count literals 2 and 3!)
            var seq = doc.Descendants().Single(e => e.Name.LocalName == "Sequence");
            var targetTypes = seq.Descendants().Where(e => e.Name.LocalName == "ReferenceLiteral")
                .Select(e => e.Attribute("Value")?.Value).ToList();
            Assert.IsTrue(targetTypes.Count > 5);
            Assert.IsTrue(targetTypes.All(t => t == "x:String"), $"All Action TargetTypes must match output x:String, got: {string.Join(", ", targetTypes)}");

            // Round-trip decompile matches A01 verbatim!
            var decompiled = CalculatedColumnXamlDecompiler.Decompile(xaml);
            Assert.AreEqual("complete", decompiled.ParseStatus);
            Assert.AreEqual("CONCAT(TRIMLEFT(v4_string, 2), \" | \", TRIMRIGHT(name, 3), \" | \", primarycontactid.fullname)", decompiled.FormulaText);
        }

        [TestMethod]
        public void Compiler_NestedDecimalArithmeticAndNegativeLiteral_EncodesNegativeAsSubtractZero()
        {
            var json = """
            {
              "branches": [
                {
                  "logic": "and",
                  "conditions": [
                    { "field": "v4_integer", "operator": "greater_than", "value": 0 },
                    { "field": "v4_decimal", "operator": "not_equal", "value": 0 }
                  ],
                  "value": {
                    "op": "/",
                    "left": {
                      "op": "-",
                      "left": {
                        "op": "*",
                        "left": {
                          "op": "+",
                          "left": { "field": "v4_decimal" },
                          "right": { "literal": 10.5 }
                        },
                        "right": { "literal": 2 }
                      },
                      "right": { "field": "v4_integer" }
                    },
                    "right": { "literal": 3 }
                  }
                },
                {
                  "is_else": true,
                  "value": { "literal": -1.25 }
                }
              ]
            }
            """;

            var xaml = ValidateAndCompile(json, "account", "devkit_calc_test_b01", "decimal");
            var doc = XDocument.Parse(xaml);

            // Must include xmlns:mxsq since conditions exist
            Assert.IsNotNull(doc.Root!.Attribute(XNamespace.Xmlns + "mxsq"));

            // ELSE sequence must encode -1.25 as Subtract(SelectFirstNonNull(Integer "0"), SelectFirstNonNull(Decimal "1.25"))
            var elseSeq = doc.Descendants().Where(e => e.Name.LocalName == "Sequence").Last();
            var ops = elseSeq.Descendants()
                .Where(e => e.Name.LocalName == "InArgument" && e.Attribute("{http://schemas.microsoft.com/winfx/2006/xaml}Key")?.Value == "ExpressionOperator")
                .Select(e => e.Value)
                .ToList();
            CollectionAssert.AreEqual(new[] { "CreateCrmType", "SelectFirstNonNull", "CreateCrmType", "SelectFirstNonNull", "Subtract" }, ops);
            StringAssert.Contains(elseSeq.ToString(), "WorkflowPropertyType.Integer, \"0\"");
            StringAssert.Contains(elseSeq.ToString(), "WorkflowPropertyType.Decimal, \"1.25\"");

            // Round-trip decompile collapses 0 - 1.25 cleanly back to -1.25
            var decompiled = CalculatedColumnXamlDecompiler.Decompile(xaml);
            Assert.AreEqual("complete", decompiled.ParseStatus);
            Assert.AreEqual(
                "IF v4_integer > 0 AND v4_decimal != 0 THEN ((v4_decimal + 10.5) * 2 - v4_integer) / 3\nELSE -1.25",
                decompiled.FormulaText);
        }

        [TestMethod]
        public void Compiler_All16DateTimeFunctionsAndNow_RoundTripCleanlyWithExactParameterOrder()
        {
            // Add* + Now -> DateTime
            var addJson = """
            {
              "branches": [
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": "Category A" }], "value": { "fn": "add_hours", "args": [{ "literal": 3 }, { "fn": "now" }] } },
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000001 }], "value": { "fn": "AddDays", "args": [{ "literal": 5 }, { "field": "v4_datetime" }] } },
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000002 }], "value": { "fn": "AddWeeks", "args": [{ "literal": 2 }, { "field": "v4_datetime" }] } },
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000003 }], "value": { "fn": "AddMonths", "args": [{ "literal": 1 }, { "field": "v4_datetime" }] } },
                { "is_else": true, "value": { "fn": "AddYears", "args": [{ "literal": 1 }, { "field": "v4_datetime" }] } }
              ]
            }
            """;
            var addXaml = ValidateAndCompile(addJson, "account", "devkit_calc_test_c01", "datetime", behavior: "UserLocal");
            var addDecomp = CalculatedColumnXamlDecompiler.Decompile(addXaml);
            Assert.AreEqual("complete", addDecomp.ParseStatus);
            StringAssert.Contains(addDecomp.FormulaText, "ADDHOURS(3, NOW())");
            StringAssert.Contains(addDecomp.FormulaText, "ADDDAYS(5, v4_datetime)");
            StringAssert.Contains(addDecomp.FormulaText, "ADDWEEKS(2, v4_datetime)");
            StringAssert.Contains(addDecomp.FormulaText, "ADDMONTHS(1, v4_datetime)");
            StringAssert.Contains(addDecomp.FormulaText, "ADDYEARS(1, v4_datetime)");

            // Subtract* -> DateTime
            var subJson = """
            {
              "branches": [
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000000 }], "value": { "fn": "subtract_hours", "args": [{ "literal": 2 }, { "field": "v4_datetime" }] } },
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000001 }], "value": { "fn": "SubtractDays", "args": [{ "literal": 7 }, { "field": "v4_datetime" }] } },
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000002 }], "value": { "fn": "SubtractWeeks", "args": [{ "literal": 1 }, { "field": "v4_datetime" }] } },
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000003 }], "value": { "fn": "SubtractMonths", "args": [{ "literal": 3 }, { "field": "v4_datetime" }] } },
                { "is_else": true, "value": { "fn": "SubtractYears", "args": [{ "literal": 1 }, { "field": "v4_datetime" }] } }
              ]
            }
            """;
            var subXaml = ValidateAndCompile(subJson, "account", "devkit_calc_test_c02", "datetime", behavior: "UserLocal");
            var subDecomp = CalculatedColumnXamlDecompiler.Decompile(subXaml);
            Assert.AreEqual("complete", subDecomp.ParseStatus);
            StringAssert.Contains(subDecomp.FormulaText, "SUBTRACTHOURS(2, v4_datetime)");
            StringAssert.Contains(subDecomp.FormulaText, "SUBTRACTYEARS(1, v4_datetime)");

            // DiffIn* -> Integer (every TargetType inside Action must be x:Int32!)
            var diffJson = """
            {
              "branches": [
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000000 }], "value": { "fn": "diff_in_minutes", "args": [{ "field": "v4_datetime" }, { "fn": "now" }] } },
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000001 }], "value": { "fn": "DiffInHours", "args": [{ "field": "v4_datetime" }, { "fn": "now" }] } },
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000002 }], "value": { "fn": "DiffInDays", "args": [{ "field": "v4_datetime" }, { "fn": "now" }] } },
                { "conditions": [{ "field": "v4_optionset", "operator": "=", "value": 100000003 }], "value": { "fn": "DiffInMonths", "args": [{ "field": "v4_datetime" }, { "fn": "now" }] } },
                { "is_else": true, "value": { "fn": "DiffInYears", "args": [{ "field": "v4_datetime" }, { "fn": "now" }] } }
              ]
            }
            """;
            var diffXaml = ValidateAndCompile(diffJson, "account", "devkit_calc_test_c03", "integer");
            var diffDoc = XDocument.Parse(diffXaml);
            foreach (var seq in diffDoc.Descendants().Where(e => e.Name.LocalName == "Sequence"))
            {
                var tts = seq.Descendants().Where(e => e.Name.LocalName == "ReferenceLiteral")
                    .Select(e => e.Attribute("Value")?.Value).ToList();
                Assert.IsTrue(tts.All(t => t == "x:Int32"), "DiffIn* action TargetTypes must all be x:Int32.");
            }
            var diffDecomp = CalculatedColumnXamlDecompiler.Decompile(diffXaml);
            Assert.AreEqual("complete", diffDecomp.ParseStatus);
            StringAssert.Contains(diffDecomp.FormulaText, "DIFFINMINUTES(v4_datetime, NOW())");
            StringAssert.Contains(diffDecomp.FormulaText, "DIFFINYEARS(v4_datetime, NOW())");
        }

        [TestMethod]
        public void Compiler_ChoicePicklistByLabel_MoneyRelated_OmittedElse_And_FieldVsField()
        {
            // Picklist by label
            var choiceJson = """
            {
              "branches": [
                { "conditions": [{ "field": "v4_integer", "operator": ">=", "value": 100 }], "value": { "literal": "High" } },
                { "conditions": [{ "field": "v4_integer", "operator": ">=", "value": 50 }], "value": { "literal": 100000001 } },
                { "is_else": true, "value": { "literal": "Low" } }
              ]
            }
            """;
            var opts = new Dictionary<int, string>
            {
                [100000000] = "Low",
                [100000001] = "Medium",
                [100000002] = "High"
            };
            var choiceXaml = ValidateAndCompile(choiceJson, "account", "devkit_calc_d02", "picklist", options: opts);
            StringAssert.Contains(choiceXaml, "WorkflowPropertyType.OptionSetValue, \"100000002\", \"Picklist\"");
            StringAssert.Contains(choiceXaml, "WorkflowPropertyType.OptionSetValue, \"100000000\", \"Picklist\"");
            Assert.AreEqual("complete", CalculatedColumnXamlDecompiler.Decompile(choiceXaml).ParseStatus);

            // Money related + OR
            var moneyJson = """
            {
              "branches": [
                {
                  "logic": "or",
                  "conditions": [
                    { "field": "primarycontactid.creditlimit", "operator": ">", "value": 0 },
                    { "field": "v4_money", "operator": ">=", "value": 1000 }
                  ],
                  "value": { "op": "*", "left": { "field": "primarycontactid.creditlimit" }, "right": { "literal": 1.1 } }
                },
                { "is_else": true, "value": { "field": "creditlimit" } }
              ]
            }
            """;
            var moneyXaml = ValidateAndCompile(moneyJson, "account", "devkit_calc_e05", "money");
            StringAssert.Contains(moneyXaml, "related_primarycontactid#contact");
            var moneyDecomp = CalculatedColumnXamlDecompiler.Decompile(moneyXaml);
            Assert.AreEqual("complete", moneyDecomp.ParseStatus);
            StringAssert.Contains(moneyDecomp.FormulaText, "primarycontactid.creditlimit > 0 OR v4_money >= 1000");

            // Omitted ELSE + Field-vs-Field different DateBehavior in Condition (verified allowed in E03!)
            var fvfJson = """
            {
              "branches": [
                {
                  "logic": "and",
                  "conditions": [
                    { "field": "primarycontactid", "operator": "not_null" },
                    { "field": "v4_dateonly", "operator": "<", "value_field": "lastusedincampaign" }
                  ],
                  "value": { "literal": true }
                }
              ]
            }
            """;
            var fvfXaml = ValidateAndCompile(fvfJson, "account", "devkit_calc_e03_noelse", "boolean");
            var fvfDecomp = CalculatedColumnXamlDecompiler.Decompile(fvfXaml);
            Assert.AreEqual("complete", fvfDecomp.ParseStatus);
            Assert.AreEqual(1, fvfDecomp.Branches.Count);
            Assert.AreEqual("IF primarycontactid CONTAINS DATA AND v4_dateonly < lastusedincampaign THEN true", fvfDecomp.FormulaText);
        }

        private static string ValidateAndCompile(
            string json,
            string entity,
            string attribute,
            string attributeType,
            string? behavior = null,
            IReadOnlyDictionary<int, string>? options = null)
        {
            var def = CalculatedColumnDefinition.Parse(JsonNode.Parse(json), out var parseErrors);
            Assert.AreEqual(0, parseErrors.Count, string.Join("; ", parseErrors.Select(e => $"{e.Path}: {e.Message}")));

            var provider = CreateAccountLabMetadata();
            var res = CalculatedColumnValidator.Validate(def, new CalculatedTargetColumnSpec
            {
                EntityLogicalName = entity,
                AttributeLogicalName = attribute,
                AttributeType = attributeType,
                DateTimeBehavior = behavior,
                TargetOptions = options
            }, provider, parseErrors);

            Assert.IsTrue(res.IsValid, string.Join("; ", res.Errors.Select(e => $"{e.Path}: {e.Message}")));
            return CalculatedColumnXamlCompiler.Compile(res.Formula!);
        }
    }

    internal sealed class InMemoryCalculatedMetadataProvider : ICalculatedColumnMetadataProvider
    {
        private readonly Dictionary<string, CalcEntityMetadata> _entities = new(StringComparer.OrdinalIgnoreCase);

        public InMemoryCalculatedMetadataProvider(params CalcEntityMetadata[] entities)
        {
            foreach (var e in entities)
                _entities[e.LogicalName] = e;
        }

        public CalcEntityMetadata? GetEntity(string entityLogicalName) =>
            _entities.TryGetValue(entityLogicalName, out var meta) ? meta : null;
    }
}
