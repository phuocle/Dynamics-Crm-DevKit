#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn
{
    [TestClass]
    public sealed class RollupColumnFixturesAndCompilerTests
    {
        private static readonly string[] ExpectedFixtures =
        [
            "devkit_active_contact_count_rollup.xml",
            "devkit_ru_a01_sum_money.xml",
            "devkit_ru_a02_avg_dec.xml",
            "devkit_ru_a03_min_dt.xml",
            "devkit_ru_a04_max_dtonly.xml",
            "devkit_ru_b01_hier_self.xml",
            "devkit_ru_b02_hier_rel.xml",
            "devkit_ru_c01_filters_or.xml",
            "devkit_ru_c02_rel_or_null.xml",
            "devkit_ru_gen_01_complex.xml",
            "devkit_ru_gen_02_selfavg.xml",
            "devkit_ru_gen_03_mindt.xml"
        ];

        private static string LoadFixture(string fileName)
        {
            var asm = typeof(RollupColumnFixturesAndCompilerTests).Assembly;
            var resName = $"RollupColumnFixtures.{fileName}";
            using var stream = asm.GetManifestResourceStream(resName);
            Assert.IsNotNull(stream, $"Missing embedded fixture '{resName}'.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private static int CountAtoms(DecompiledCondNode? node) => node switch
        {
            null => 0,
            DecompiledCondAtom => 1,
            DecompiledCondLogical l => CountAtoms(l.Left) + CountAtoms(l.Right),
            _ => 0
        };

        [TestMethod]
        public void AllTwelveRealDataverseRollupFixtures_DecompileCompletely()
        {
            foreach (var file in ExpectedFixtures)
            {
                var xaml = LoadFixture(file);
                var result = RollupColumnXamlDecompiler.Decompile(xaml);

                Assert.AreEqual("complete", result.ParseStatus,
                    $"Fixture '{file}' failed to decompile completely: {string.Join("; ", result.ParseIssues)}");
                Assert.AreEqual(0, result.ParseIssues.Count,
                    $"Fixture '{file}' had parse issues: {string.Join("; ", result.ParseIssues)}");
                Assert.IsFalse(string.IsNullOrWhiteSpace(result.FormulaText),
                    $"Fixture '{file}' produced empty FormulaText.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(result.AggregateOperator),
                    $"Fixture '{file}' produced empty AggregateOperator.");
                Assert.IsFalse(string.IsNullOrWhiteSpace(result.AggregateAttribute),
                    $"Fixture '{file}' produced empty AggregateAttribute.");
            }
        }

        [TestMethod]
        public void RealFixtures_DecompileExpectedSemanticsAndDsl()
        {
            // R00: Count + statecode=0
            var r00 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_active_contact_count_rollup.xml"));
            Assert.IsNull(r00.HierarchicalRelationshipName);
            Assert.AreEqual("contact", r00.RelatedEntity);
            Assert.AreEqual("contact_customer_accounts", r00.RelationshipSchemaName);
            Assert.AreEqual("parentcustomerid", r00.RelatedLookupAttribute);
            Assert.AreEqual("Count", r00.AggregateOperator);
            Assert.AreEqual("contactid", r00.AggregateAttribute);
            Assert.AreEqual(1, CountAtoms(r00.TargetFilter));
            StringAssert.Contains(r00.FormulaText, "COUNT(contact.contactid via contact_customer_accounts");
            StringAssert.Contains(r00.FormulaText, " WHERE statecode = 0");
            Assert.IsFalse(r00.FormulaText.Contains("TARGET WHERE ", StringComparison.Ordinal),
                "Target-only filter should stay concise 'WHERE ...' without 'TARGET WHERE'.");

            // A01: Sum Money, no filter
            var a01 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_a01_sum_money.xml"));
            Assert.AreEqual("Sum", a01.AggregateOperator);
            Assert.AreEqual("creditlimit", a01.AggregateAttribute);
            Assert.IsNull(a01.SourceFilter);
            Assert.IsNull(a01.TargetFilter);
            StringAssert.Contains(a01.FormulaText, "SUM(contact.creditlimit via contact_customer_accounts)");

            // A02: Average Decimal
            var a02 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_a02_avg_dec.xml"));
            Assert.AreEqual("Average", a02.AggregateOperator);
            StringAssert.Contains(a02.FormulaText, "AVERAGE(contact.");

            // A03: Minimum DateTime UserLocal
            var a03 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_a03_min_dt.xml"));
            Assert.AreEqual("Minimum", a03.AggregateOperator);
            StringAssert.Contains(a03.FormulaText, "MINIMUM(contact.");

            // A04: Maximum DateTime DateOnly (Self-Hierarchy, empty Target)
            var a04 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_a04_max_dtonly.xml"));
            Assert.AreEqual("account_parent_account", a04.HierarchicalRelationshipName);
            Assert.IsNull(a04.RelatedEntity);
            Assert.AreEqual("Maximum", a04.AggregateOperator);
            Assert.AreEqual("account", a04.AggregateEntity);
            StringAssert.Contains(a04.FormulaText, "[HIERARCHY account_parent_account]");
            StringAssert.Contains(a04.FormulaText, "MAXIMUM(account.");

            // B01: Self-Hierarchy + Source Filter AND
            var b01 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_b01_hier_self.xml"));
            Assert.AreEqual("account_parent_account", b01.HierarchicalRelationshipName);
            Assert.IsNull(b01.RelatedEntity);
            Assert.AreEqual("Sum", b01.AggregateOperator);
            Assert.IsInstanceOfType(b01.SourceFilter, typeof(DecompiledCondLogical));
            Assert.AreEqual("And", ((DecompiledCondLogical)b01.SourceFilter!).LogicalOperator);
            Assert.IsTrue(CountAtoms(b01.SourceFilter) >= 2);
            StringAssert.Contains(b01.FormulaText, "SOURCE WHERE ");

            // B02: Hierarchy + Related 1:N, no filter
            var b02 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_b02_hier_rel.xml"));
            Assert.AreEqual("account_parent_account", b02.HierarchicalRelationshipName);
            Assert.AreEqual("contact", b02.RelatedEntity);
            Assert.AreEqual("Sum", b02.AggregateOperator);

            // C01: Hierarchy + Source OR + Target 3-way AND
            var c01 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_c01_filters_or.xml"));
            Assert.AreEqual("account_parent_account", c01.HierarchicalRelationshipName);
            Assert.AreEqual("Or", ((DecompiledCondLogical)c01.SourceFilter!).LogicalOperator);
            Assert.AreEqual("And", ((DecompiledCondLogical)c01.TargetFilter!).LogicalOperator);
            Assert.AreEqual(3, CountAtoms(c01.TargetFilter));
            Assert.AreEqual("Sum", c01.AggregateOperator);
            StringAssert.Contains(c01.FormulaText, "SOURCE WHERE ");
            StringAssert.Contains(c01.FormulaText, "TARGET WHERE ");

            // C02: Target 4-way OR + NotNull/Money/Status/BeginsWith
            var c02 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_c02_rel_or_null.xml"));
            Assert.IsNull(c02.HierarchicalRelationshipName);
            Assert.AreEqual("Or", ((DecompiledCondLogical)c02.TargetFilter!).LogicalOperator);
            Assert.AreEqual(4, CountAtoms(c02.TargetFilter));
            Assert.AreEqual("Count", c02.AggregateOperator);
            StringAssert.Contains(c02.FormulaText, "CONTAINS DATA");

            // GEN-01 / GEN-02 / GEN-03: Proof-of-Generation fixtures
            var g1 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_gen_01_complex.xml"));
            Assert.AreEqual("account_parent_account", g1.HierarchicalRelationshipName);
            Assert.AreEqual("Or", ((DecompiledCondLogical)g1.SourceFilter!).LogicalOperator);
            Assert.AreEqual("And", ((DecompiledCondLogical)g1.TargetFilter!).LogicalOperator);
            Assert.AreEqual("Sum", g1.AggregateOperator);
            StringAssert.Contains(g1.FormulaText, "SOURCE WHERE ");
            StringAssert.Contains(g1.FormulaText, "TARGET WHERE ");

            var g2 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_gen_02_selfavg.xml"));
            Assert.AreEqual("account_parent_account", g2.HierarchicalRelationshipName);
            Assert.IsNull(g2.RelatedEntity);
            Assert.AreEqual("Average", g2.AggregateOperator);

            var g3 = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_gen_03_mindt.xml"));
            Assert.IsNull(g3.HierarchicalRelationshipName);
            Assert.AreEqual("contact", g3.RelatedEntity);
            Assert.AreEqual("Or", ((DecompiledCondLogical)g3.TargetFilter!).LogicalOperator);
            Assert.AreEqual("Minimum", g3.AggregateOperator);
        }

        [TestMethod]
        public void Compiler_MinimalNamespaces_NoFilterAndSelfHierarchy()
        {
            var provider = CreateAccountLabMetadata();

            // 1. Related 1:N with NO filters -> includes xmlns:mcwc, OMITS xmlns:mxsq, omits <Sequence.Variables> in Target
            var relNoFilterJson = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "sum", "field": "creditlimit" }
            }
            """;
            var xaml1 = CompileAndAssertComplete(relNoFilterJson, "money", provider, out var decomp1);
            Assert.IsTrue(xaml1.Contains("xmlns:mcwc="), "Related 1:N must declare xmlns:mcwc.");
            Assert.IsFalse(xaml1.Contains("xmlns:mxsq="), "No-filter rollup must omit xmlns:mxsq.");
            Assert.IsFalse(xaml1.Contains("xmlns:sco="), "Rollup XAML must omit xmlns:sco.");
            Assert.IsTrue(xaml1.Contains("x:Class=\"XrmWorkflow00000000000000000000000000000000\""));
            Assert.AreEqual("Sum", decomp1.AggregateOperator);
            Assert.AreEqual("creditlimit", decomp1.AggregateAttribute);

            var doc1 = XDocument.Parse(xaml1);
            var targetSeq1 = doc1.Descendants().First(e => e.Name.LocalName == "Sequence" && e.Attribute("DisplayName")?.Value == "Target");
            Assert.IsFalse(targetSeq1.Elements().Any(e => e.Name.LocalName == "Sequence.Variables"),
                "Target sequence with no filters must omit Sequence.Variables.");

            // Verify Aggregate TargetTypes are ALWAYS <x:Null />
            var aggSeq1 = doc1.Descendants().First(e => e.Name.LocalName == "Sequence" && e.Attribute("DisplayName")?.Value == "Aggregate");
            var aggGet = aggSeq1.Descendants().First(e => e.Name.LocalName == "GetEntityProperty");
            var aggEval = aggSeq1.Descendants().First(e => e.Name.LocalName == "ActivityReference" && e.Attribute("DisplayName")?.Value == "EvaluateExpression");
            Assert.IsTrue(aggGet.Descendants().Any(e => e.Name.LocalName == "Null"), "Aggregate GetEntityProperty.TargetType must be <x:Null />.");
            Assert.IsTrue(aggEval.Descendants().Any(e => e.Name.LocalName == "Null"), "Aggregate EvaluateExpression.TargetType must be <x:Null />.");

            // 2. Self-Hierarchy with NO filters -> OMITS BOTH xmlns:mcwc and xmlns:mxsq, empty <Sequence DisplayName="Target" />
            var selfHierJson = """
            {
              "use_hierarchy": true,
              "aggregate": { "function": "max", "field": "devkit_src_dateonly" }
            }
            """;
            var xaml2 = CompileAndAssertComplete(selfHierJson, "datetime", provider, out var decomp2, behavior: "DateOnly");
            Assert.IsFalse(xaml2.Contains("xmlns:mcwc="), "Self-hierarchy rollup must omit xmlns:mcwc.");
            Assert.IsFalse(xaml2.Contains("xmlns:mxsq="), "No-filter self-hierarchy rollup must omit xmlns:mxsq.");
            Assert.IsTrue(xaml2.Contains("Default=\"account_parent_account\""));
            Assert.AreEqual("Maximum", decomp2.AggregateOperator);
            Assert.AreEqual("account", decomp2.AggregateEntity);
            Assert.IsNull(decomp2.RelatedEntity);

            var doc2 = XDocument.Parse(xaml2);
            var targetSeq2 = doc2.Descendants().First(e => e.Name.LocalName == "Sequence" && e.Attribute("DisplayName")?.Value == "Target");
            Assert.AreEqual(0, targetSeq2.Elements().Count(), "Self-hierarchy Target Sequence must be empty.");
        }

        [TestMethod]
        public void Compiler_AllFiveAggregateFunctions_And_Aliases_RoundTrip()
        {
            var provider = CreateAccountLabMetadata();

            // Count (default field -> primary ID contactid)
            var countJson = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "related_filter": {
                "logic": "and",
                "conditions": [{ "field": "statecode", "operator": "equal", "value": "Active" }]
              },
              "aggregate": { "function": "count" }
            }
            """;
            var countXaml = CompileAndAssertComplete(countJson, "integer", provider, out var countDecomp);
            Assert.AreEqual("Count", countDecomp.AggregateOperator);
            Assert.AreEqual("contactid", countDecomp.AggregateAttribute);
            StringAssert.Contains(countXaml, "\"State\"");

            // Average via alias "avg" on Self-Hierarchy + Source AND filter
            var avgJson = """
            {
              "use_hierarchy": true,
              "source_filter": {
                "logic": "and",
                "conditions": [
                  { "field": "statecode", "operator": "equal", "value": 0 },
                  { "field": "v4_decimal", "operator": "not_null" }
                ]
              },
              "aggregate": { "function": "avg", "field": "v4_decimal" }
            }
            """;
            var avgXaml = CompileAndAssertComplete(avgJson, "decimal", provider, out var avgDecomp);
            Assert.AreEqual("Average", avgDecomp.AggregateOperator);
            Assert.IsTrue(avgXaml.Contains("x:Key=\"ExpressionOperator\">Average<"), "Must emit exact ExpressionOperator='Average', not 'Avg'.");
            Assert.IsTrue(avgXaml.Contains("<x:Null x:Key=\"Parameters\" />"), "NotNull filter must emit <x:Null x:Key=\"Parameters\" />.");

            // Minimum via alias "min" on DateTime UserLocal
            var minJson = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "related_filter": {
                "logic": "or",
                "conditions": [
                  { "field": "statuscode", "operator": "equal", "value": 1 },
                  { "field": "emailaddress1", "operator": "not_null" },
                  { "field": "firstname", "operator": "begins_with", "value": "A" }
                ]
              },
              "aggregate": { "function": "min", "field": "createdon" }
            }
            """;
            var minXaml = CompileAndAssertComplete(minJson, "datetime", provider, out var minDecomp, behavior: "UserLocal");
            Assert.AreEqual("Minimum", minDecomp.AggregateOperator);
            Assert.IsTrue(minXaml.Contains("x:Key=\"ExpressionOperator\">Minimum<"), "Must emit exact ExpressionOperator='Minimum', not 'Min'.");
            Assert.IsTrue(minXaml.Contains("\"Status\""), "statuscode literal must use 'Status' subtype.");
            Assert.AreEqual("Or", ((DecompiledCondLogical)minDecomp.TargetFilter!).LogicalOperator);
            Assert.AreEqual(3, CountAtoms(minDecomp.TargetFilter));

            // Complex: Hierarchy + Source OR + Target 3-way AND + Sum + Picklist/Boolean/String Contains
            var complexJson = """
            {
              "use_hierarchy": true,
              "source_filter": {
                "logic": "or",
                "conditions": [
                  { "field": "statecode", "operator": "equal", "value": 0 },
                  { "field": "accountcategorycode", "operator": "equal", "value": "Preferred Customer" }
                ]
              },
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "related_filter": {
                "logic": "and",
                "conditions": [
                  { "field": "statecode", "operator": "equal", "value": 0 },
                  { "field": "donotemail", "operator": "equal", "value": false },
                  { "field": "emailaddress1", "operator": "contains", "value": "@" }
                ]
              },
              "aggregate": { "function": "sum", "field": "numberofchildren" }
            }
            """;
            var complexXaml = CompileAndAssertComplete(complexJson, "integer", provider, out var complexDecomp);
            Assert.AreEqual("account_parent_account", complexDecomp.HierarchicalRelationshipName);
            Assert.AreEqual("Or", ((DecompiledCondLogical)complexDecomp.SourceFilter!).LogicalOperator);
            Assert.AreEqual(2, CountAtoms(complexDecomp.SourceFilter));
            Assert.AreEqual("And", ((DecompiledCondLogical)complexDecomp.TargetFilter!).LogicalOperator);
            Assert.AreEqual(3, CountAtoms(complexDecomp.TargetFilter));
            Assert.AreEqual("Sum", complexDecomp.AggregateOperator);
            Assert.IsTrue(complexXaml.Contains("\"Picklist\""), "Picklist literal must use 'Picklist' subtype.");
            Assert.IsTrue(complexXaml.Contains("\"State\""));
            Assert.IsTrue(complexXaml.Contains("\"String\""));
            Assert.IsTrue(complexXaml.Contains("x:Key=\"ConditionOperator\">Contains<"));
        }

        [TestMethod]
        public void Compiler_AutoSelectsSingleMatchingOneToManyRelationship()
        {
            var provider = CreateAccountLabMetadata();
            // account -> opportunity has only 1 relationship in our lab metadata ("opportunity_parent_account")
            var json = """
            {
              "related_entity": "opportunity",
              "aggregate": { "function": "sum", "field": "estimatedvalue" }
            }
            """;
            CompileAndAssertComplete(json, "money", provider, out var decomp);
            Assert.AreEqual("opportunity", decomp.RelatedEntity);
            Assert.AreEqual("opportunity_parent_account", decomp.RelationshipSchemaName);
            Assert.AreEqual("parentaccountid", decomp.RelatedLookupAttribute);
        }

        [TestMethod]
        public void Compiler_MatchesRealFixtureDsl_ForProofOfGenerationCases()
        {
            var provider = CreateAccountLabMetadata();

            // Match R00: devkit_active_contact_count_rollup.xml
            var r00Fixture = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_active_contact_count_rollup.xml"));
            var r00Json = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "related_filter": {
                "logic": "and",
                "conditions": [{ "field": "statecode", "operator": "equal", "value": 0 }]
              },
              "aggregate": { "function": "count", "field": "contactid" }
            }
            """;
            CompileAndAssertComplete(r00Json, "integer", provider, out var r00Compiled);
            Assert.AreEqual(r00Fixture.FormulaText, r00Compiled.FormulaText);

            // Match A01: devkit_ru_a01_sum_money.xml
            var a01Fixture = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_a01_sum_money.xml"));
            var a01Json = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "sum", "field": "creditlimit" }
            }
            """;
            CompileAndAssertComplete(a01Json, "money", provider, out var a01Compiled);
            Assert.AreEqual(a01Fixture.FormulaText, a01Compiled.FormulaText);

            // Match GEN-02: devkit_ru_gen_02_selfavg.xml
            var gen02Fixture = RollupColumnXamlDecompiler.Decompile(LoadFixture("devkit_ru_gen_02_selfavg.xml"));
            var gen02Json = """
            {
              "use_hierarchy": true,
              "source_filter": {
                "logic": "and",
                "conditions": [
                  { "field": "statecode", "operator": "equal", "value": 0 },
                  { "field": "v4_decimal", "operator": "not_equal", "value": 0 }
                ]
              },
              "aggregate": { "function": "average", "field": "v4_decimal" }
            }
            """;
            CompileAndAssertComplete(gen02Json, "decimal", provider, out var gen02Compiled);
            Assert.AreEqual(gen02Fixture.FormulaText, gen02Compiled.FormulaText);
        }

        private static string CompileAndAssertComplete(
            string json,
            string attributeType,
            IRollupColumnMetadataProvider provider,
            out RollupDecompileResult decompiled,
            string? behavior = null,
            string attributeName = "devkit_ru_test")
        {
            var def = RollupColumnDefinition.Parse(JsonNode.Parse(json), out var parseErrors);
            Assert.AreEqual(0, parseErrors.Count, string.Join("; ", parseErrors.Select(e => $"{e.Path}: {e.Message}")));

            var val = RollupColumnValidator.Validate(def, new RollupTargetColumnSpec
            {
                EntityLogicalName = "account",
                AttributeLogicalName = attributeName,
                AttributeType = attributeType,
                DateTimeBehavior = behavior
            }, provider, parseErrors);
            Assert.IsTrue(val.IsValid, string.Join("; ", val.Errors.Select(e => $"{e.Path}: {e.Message}")));

            var xaml = RollupColumnXamlCompiler.Compile(val.Formula!);
            decompiled = RollupColumnXamlDecompiler.Decompile(xaml);
            Assert.AreEqual("complete", decompiled.ParseStatus, string.Join("; ", decompiled.ParseIssues));
            return xaml;
        }

        internal static InMemoryRollupMetadataProvider CreateAccountLabMetadata()
        {
            var account = new RollupEntityMetadata { LogicalName = "account", PrimaryIdAttribute = "accountid" };
            AddCol(account, "accountid", "Uniqueidentifier");
            AddCol(account, "name", "String");
            AddCol(account, "statecode", "State", options: new Dictionary<int, string> { [0] = "Active", [1] = "Inactive" });
            AddCol(account, "statuscode", "Status", options: new Dictionary<int, string> { [1] = "Active", [2] = "Inactive" });
            AddCol(account, "accountcategorycode", "Picklist", options: new Dictionary<int, string> { [1] = "Preferred Customer", [2] = "Standard" });
            AddCol(account, "creditonhold", "Boolean");
            AddCol(account, "revenue", "Money");
            AddCol(account, "creditlimit", "Money");
            AddCol(account, "numberofemployees", "Integer");
            AddCol(account, "v4_decimal", "Decimal");
            AddCol(account, "v4_money", "Money");
            AddCol(account, "v4_integer", "Integer");
            AddCol(account, "v4_string", "String");
            AddCol(account, "v4_memo", "Memo");
            AddCol(account, "v4_dateonly", "DateTime", dateTimeBehavior: "TimeZoneIndependent");
            AddCol(account, "devkit_src_dateonly", "DateTime", dateTimeBehavior: "DateOnly");
            AddCol(account, "createdon", "DateTime", dateTimeBehavior: "UserLocal");
            AddCol(account, "devkit_brcustomer", "Customer", lookupTargets: ["account", "contact"]);
            AddCol(account, "devkit_brfile", "File");
            AddCol(account, "devkit_brimage", "Image");
            AddCol(account, "devkit_brmulti", "MultiSelectPicklist");
            AddCol(account, "devkit_existing_rollup", "Money", sourceType: 2);
            AddCol(account, "devkit_calc_simple", "Decimal", sourceType: 1,
                formulaDef: "<Activity xmlns:mxswa=\"clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow\"><mxswa:GetEntityProperty Attribute=\"v4_decimal\" Entity=\"[InputEntities(&quot;primaryEntity&quot;)]\" EntityName=\"account\" Value=\"[v1]\" /></Activity>");
            AddCol(account, "devkit_calc_now", "DateTime", sourceType: 1, dateTimeBehavior: "UserLocal",
                formulaDef: "<Activity xmlns:mxswa=\"clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow\"><mxswa:ActivityReference AssemblyQualifiedName=\"Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow\"><mxswa:ActivityReference.Properties><InArgument x:TypeArguments=\"x:String\" x:Key=\"ExpressionOperator\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">Now</InArgument></mxswa:ActivityReference.Properties></mxswa:ActivityReference></Activity>");
            AddCol(account, "devkit_calc_cross", "Money", sourceType: 1,
                formulaDef: "<Activity xmlns:mxswa=\"clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow\"><mxswa:GetEntityProperty Attribute=\"creditlimit\" Entity=\"[InputEntities(&quot;related_primarycontactid#contact&quot;)]\" EntityName=\"contact\" Value=\"[v1]\" /></Activity>");

            account.OneToManyRelationships.Add(new RollupOneToManyMetadata("account_parent_account", "account", "account", "parentaccountid", IsHierarchical: true));
            account.OneToManyRelationships.Add(new RollupOneToManyMetadata("contact_customer_accounts", "account", "contact", "parentcustomerid", IsHierarchical: false));
            account.OneToManyRelationships.Add(new RollupOneToManyMetadata("msa_contact_managingpartner", "account", "contact", "msa_managingpartnerid", IsHierarchical: false));
            account.OneToManyRelationships.Add(new RollupOneToManyMetadata("opportunity_parent_account", "account", "opportunity", "parentaccountid", IsHierarchical: false));

            var contact = new RollupEntityMetadata { LogicalName = "contact", PrimaryIdAttribute = "contactid" };
            AddCol(contact, "contactid", "Uniqueidentifier");
            AddCol(contact, "fullname", "String");
            AddCol(contact, "firstname", "String");
            AddCol(contact, "emailaddress1", "String");
            AddCol(contact, "description", "Memo");
            AddCol(contact, "statecode", "State", options: new Dictionary<int, string> { [0] = "Active", [1] = "Inactive" });
            AddCol(contact, "statuscode", "Status", options: new Dictionary<int, string> { [1] = "Active", [2] = "Inactive" });
            AddCol(contact, "donotemail", "Boolean");
            AddCol(contact, "creditlimit", "Money");
            AddCol(contact, "numberofchildren", "Integer");
            AddCol(contact, "annualincome", "Money");
            AddCol(contact, "createdon", "DateTime", dateTimeBehavior: "UserLocal");
            AddCol(contact, "birthdate", "DateTime", dateTimeBehavior: "DateOnly");
            AddCol(contact, "devkit_contact_dec", "Decimal");
            AddCol(contact, "devkit_contact_rollup", "Money", sourceType: 2);
            AddCol(contact, "devkit_contact_calc_simple", "Money", sourceType: 1,
                formulaDef: "<Activity xmlns:mxswa=\"clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow\"><mxswa:GetEntityProperty Attribute=\"creditlimit\" Entity=\"[InputEntities(&quot;primaryEntity&quot;)]\" EntityName=\"contact\" Value=\"[v1]\" /></Activity>");
            AddCol(contact, "devkit_contact_calc_now", "DateTime", sourceType: 1, dateTimeBehavior: "UserLocal",
                formulaDef: "<Activity xmlns:mxswa=\"clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow\"><mxswa:ActivityReference AssemblyQualifiedName=\"Microsoft.Crm.Workflow.Activities.EvaluateExpression, Microsoft.Crm.Workflow\"><mxswa:ActivityReference.Properties><InArgument x:TypeArguments=\"x:String\" x:Key=\"ExpressionOperator\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">Now</InArgument></mxswa:ActivityReference.Properties></mxswa:ActivityReference></Activity>");
            AddCol(contact, "devkit_contact_calc_cross", "Money", sourceType: 1,
                formulaDef: "<Activity xmlns:mxswa=\"clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities;assembly=Microsoft.Xrm.Sdk.Workflow\"><mxswa:GetEntityProperty Attribute=\"revenue\" Entity=\"[InputEntities(&quot;related_parentcustomerid#account&quot;)]\" EntityName=\"account\" Value=\"[v1]\" /></Activity>");

            var opportunity = new RollupEntityMetadata { LogicalName = "opportunity", PrimaryIdAttribute = "opportunityid" };
            AddCol(opportunity, "opportunityid", "Uniqueidentifier");
            AddCol(opportunity, "estimatedvalue", "Money");
            AddCol(opportunity, "statecode", "State", options: new Dictionary<int, string> { [0] = "Open", [1] = "Won", [2] = "Lost" });

            var noHierEntity = new RollupEntityMetadata { LogicalName = "devkit_flat", PrimaryIdAttribute = "devkit_flatid" };
            AddCol(noHierEntity, "devkit_flatid", "Uniqueidentifier");
            AddCol(noHierEntity, "devkit_amount", "Money");

            return new InMemoryRollupMetadataProvider(account, contact, opportunity, noHierEntity);
        }

        private static void AddCol(
            RollupEntityMetadata entity,
            string logicalName,
            string attributeType,
            int sourceType = 0,
            string? dateTimeBehavior = null,
            string[]? lookupTargets = null,
            Dictionary<int, string>? options = null,
            string? formulaDef = null)
        {
            var col = new CalcColumnMetadata
            {
                LogicalName = logicalName,
                AttributeType = attributeType,
                SourceType = sourceType,
                DateTimeBehavior = dateTimeBehavior,
                LookupTargets = lookupTargets ?? [],
                FormulaDefinition = formulaDef
            };
            if (options != null)
            {
                foreach (var kv in options)
                    col.Options[kv.Key] = kv.Value;
            }
            entity.Columns[logicalName] = col;
        }

        internal sealed class InMemoryRollupMetadataProvider : IRollupColumnMetadataProvider
        {
            private readonly Dictionary<string, RollupEntityMetadata> _entities = new(StringComparer.OrdinalIgnoreCase);

            public InMemoryRollupMetadataProvider(params RollupEntityMetadata[] entities)
            {
                foreach (var e in entities)
                    _entities[e.LogicalName] = e;
            }

            public RollupEntityMetadata? GetEntity(string entityLogicalName) =>
                _entities.TryGetValue(entityLogicalName, out var e) ? e : null;
        }
    }
}
