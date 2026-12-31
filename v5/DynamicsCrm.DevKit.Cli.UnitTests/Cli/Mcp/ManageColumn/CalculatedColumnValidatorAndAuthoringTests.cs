#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn
{
    [TestClass]
    public sealed class CalculatedColumnValidatorAndAuthoringTests
    {
        [TestMethod]
        public void Validator_RejectsMemoInConditionAndAction()
        {
            var condJson = """
            {
              "branches": [
                { "conditions": [{ "field": "v4_memo", "operator": "not_null" }], "value": { "literal": true } },
                { "is_else": true, "value": { "literal": false } }
              ]
            }
            """;
            var condRes = ValidateJson(condJson, "boolean");
            Assert.IsFalse(condRes.IsValid);
            Assert.IsTrue(condRes.Errors.Any(e => e.Message.Contains("Memo", StringComparison.OrdinalIgnoreCase)),
                "Must reject Memo column in condition (verified DKCC-D01).");

            var actJson = """{ "value": { "field": "primarycontactid.description" } }""";
            var actRes = ValidateJson(actJson, "string");
            Assert.IsFalse(actRes.IsValid);
            Assert.IsTrue(actRes.Errors.Any(e => e.Message.Contains("Memo", StringComparison.OrdinalIgnoreCase)),
                "Must reject related Memo column in action.");
        }

        [TestMethod]
        public void Validator_RejectsPolymorphicCustomerAndOwnerTraversal()
        {
            var custJson = """
            {
              "branches": [
                { "conditions": [{ "field": "devkit_brcustomer", "operator": "not_null" }], "value": { "literal": true } }
              ]
            }
            """;
            var custRes = ValidateJson(custJson, "boolean");
            Assert.IsFalse(custRes.IsValid);
            Assert.IsTrue(custRes.Errors.Any(e => e.Message.Contains("Customer", StringComparison.OrdinalIgnoreCase)),
                "Must reject polymorphic Customer column (verified DKCC-E03).");

            var custTraverseJson = """{ "value": { "field": "devkit_brcustomer.name" } }""";
            var custTraverseRes = ValidateJson(custTraverseJson, "string");
            Assert.IsFalse(custTraverseRes.IsValid);
            Assert.IsTrue(custTraverseRes.Errors.Any(e => e.Message.Contains("Customer", StringComparison.OrdinalIgnoreCase)));

            var ownerTraverseJson = """{ "value": { "field": "ownerid.fullname" } }""";
            var ownerRes = ValidateJson(ownerTraverseJson, "string");
            Assert.IsFalse(ownerRes.IsValid);
            Assert.IsTrue(ownerRes.Errors.Any(e => e.Message.Contains("Owner", StringComparison.OrdinalIgnoreCase)));
        }

        [TestMethod]
        public void Validator_EnforcesDateTimeBehaviorMatch_NotJustFormat()
        {
            // DKCC-D03 real-world trap: v4_dateonly has Format=DateOnly but Behavior=TimeZoneIndependent!
            var badDateOnly = """
            {
              "branches": [
                { "conditions": [{ "field": "v4_dateonly", "operator": "not_null" }],
                  "value": { "fn": "AddDays", "args": [{ "literal": 14 }, { "field": "v4_dateonly" }] } }
              ]
            }
            """;
            var badRes = ValidateJson(badDateOnly, "datetime", behavior: "DateOnly");
            Assert.IsFalse(badRes.IsValid);
            Assert.IsTrue(badRes.Errors.Any(e => e.Message.Contains("DateTimeBehavior", StringComparison.OrdinalIgnoreCase)),
                "Must reject TimeZoneIndependent source on DateOnly target.");

            // Same formula with true Behavior=DateOnly column (devkit_src_dateonly) PASSES!
            var goodDateOnly = """
            {
              "branches": [
                { "conditions": [{ "field": "devkit_src_dateonly", "operator": "not_null" }],
                  "value": { "fn": "AddDays", "args": [{ "literal": 14 }, { "field": "devkit_src_dateonly" }] } }
              ]
            }
            """;
            var goodRes = ValidateJson(goodDateOnly, "datetime", behavior: "DateOnly");
            Assert.IsTrue(goodRes.IsValid, string.Join("; ", goodRes.Errors.Select(e => e.Message)));

            // DateOnly target must reject NOW() and ADDHOURS()
            var nowOnDateOnly = """{ "value": { "fn": "Now" } }""";
            Assert.IsFalse(ValidateJson(nowOnDateOnly, "datetime", behavior: "DateOnly").IsValid);

            var addHoursOnDateOnly = """{ "value": { "fn": "AddHours", "args": [{ "literal": 2 }, { "field": "devkit_src_dateonly" }] } }""";
            Assert.IsFalse(ValidateJson(addHoursOnDateOnly, "datetime", behavior: "DateOnly").IsValid);

            // DiffInMinutes/DiffInHours rejected on DateOnly; mixing DateOnly + UserLocal in DiffInDays rejected
            var diffHoursDateOnly = """{ "value": { "fn": "DiffInHours", "args": [{ "field": "devkit_src_dateonly" }, { "field": "primarycontactid.birthdate" }] } }""";
            Assert.IsFalse(ValidateJson(diffHoursDateOnly, "integer").IsValid);

            var diffMixedBehavior = """{ "value": { "fn": "DiffInDays", "args": [{ "field": "devkit_src_dateonly" }, { "fn": "Now" }] } }""";
            Assert.IsFalse(ValidateJson(diffMixedBehavior, "integer").IsValid);
        }

        [TestMethod]
        public void Validator_RejectsTwoLevelLookup_SelfCycle_IndirectCycle_And_DepthExceeding5()
        {
            // 2-level N:1 lookup
            var twoLevel = """{ "value": { "field": "primarycontactid.parentcustomerid.name" } }""";
            var twoLevelRes = ValidateJson(twoLevel, "string");
            Assert.IsFalse(twoLevelRes.IsValid);
            Assert.IsTrue(twoLevelRes.Errors.Any(e => e.Message.Contains("1-level", StringComparison.OrdinalIgnoreCase)));

            // Self-reference
            var selfRef = """{ "value": { "field": "devkit_self_col" } }""";
            var selfRes = ValidateJson(selfRef, "string", attributeName: "devkit_self_col");
            Assert.IsFalse(selfRes.IsValid);
            Assert.IsTrue(selfRes.Errors.Any(e => e.Message.Contains("cyclical", StringComparison.OrdinalIgnoreCase)));

            // Indirect cycle: col_a -> col_b -> col_a
            var provider = CalculatedColumnFixturesAndCompilerTests.CreateAccountLabMetadata();
            var acct = provider.GetEntity("account")!;
            var colBDef = CalculatedColumnDefinition.Parse(JsonNode.Parse("""{ "value": { "field": "devkit_col_a" } }"""), out _);
            acct.Columns["devkit_col_a"] = new CalcColumnMetadata { LogicalName = "devkit_col_a", AttributeType = "String", SourceType = 1 };
            var colBVal = CalculatedColumnValidator.Validate(colBDef, new CalculatedTargetColumnSpec
            {
                EntityLogicalName = "account",
                AttributeLogicalName = "devkit_col_b",
                AttributeType = "string"
            }, provider);
            Assert.IsTrue(colBVal.IsValid);
            acct.Columns["devkit_col_b"] = new CalcColumnMetadata
            {
                LogicalName = "devkit_col_b",
                AttributeType = "String",
                SourceType = 1,
                FormulaDefinition = CalculatedColumnXamlCompiler.Compile(colBVal.Formula!)
            };

            var colADef = CalculatedColumnDefinition.Parse(JsonNode.Parse("""{ "value": { "field": "devkit_col_b" } }"""), out _);
            var cycleRes = CalculatedColumnValidator.Validate(colADef, new CalculatedTargetColumnSpec
            {
                EntityLogicalName = "account",
                AttributeLogicalName = "devkit_col_a",
                AttributeType = "string"
            }, provider);
            Assert.IsFalse(cycleRes.IsValid);
            Assert.IsTrue(cycleRes.Errors.Any(e => e.Message.Contains("Cyclical", StringComparison.OrdinalIgnoreCase)));

            // Chain depth > 5: c1 -> c2 -> c3 -> c4 -> c5 -> c6
            string prev = "v4_string";
            for (var level = 1; level <= 5; level++)
            {
                var name = $"devkit_chain_{level}";
                var d = CalculatedColumnDefinition.Parse(JsonNode.Parse($$"""{ "value": { "field": "{{prev}}" } }"""), out _);
                var v = CalculatedColumnValidator.Validate(d, new CalculatedTargetColumnSpec
                {
                    EntityLogicalName = "account",
                    AttributeLogicalName = name,
                    AttributeType = "string"
                }, provider);
                Assert.IsTrue(v.IsValid, $"Level {level} should be valid.");
                acct.Columns[name] = new CalcColumnMetadata
                {
                    LogicalName = name,
                    AttributeType = "String",
                    SourceType = 1,
                    FormulaDefinition = CalculatedColumnXamlCompiler.Compile(v.Formula!)
                };
                prev = name;
            }

            var level6Def = CalculatedColumnDefinition.Parse(JsonNode.Parse("""{ "value": { "field": "devkit_chain_5" } }"""), out _);
            var level6Res = CalculatedColumnValidator.Validate(level6Def, new CalculatedTargetColumnSpec
            {
                EntityLogicalName = "account",
                AttributeLogicalName = "devkit_chain_6",
                AttributeType = "string"
            }, provider);
            Assert.IsFalse(level6Res.IsValid);
            Assert.IsTrue(level6Res.Errors.Any(e => e.Message.Contains("depth", StringComparison.OrdinalIgnoreCase)));
        }

        [TestMethod]
        public void Validator_RejectsStructuralErrors_UnsupportedTypes_DivisionByZero_And_InvalidOptions()
        {
            // Unsupported output types
            foreach (var badType in new[] { "memo", "float", "lookup", "customer", "multipicklist", "image", "file" })
            {
                var res = ValidateJson("""{ "value": { "literal": "x" } }""", badType);
                Assert.IsFalse(res.IsValid, $"Output type '{badType}' must be rejected.");
            }

            // is_else not last
            var badElsePos = """
            {
              "branches": [
                { "is_else": true, "value": { "literal": "a" } },
                { "conditions": [{ "field": "v4_integer", "operator": ">", "value": 1 }], "value": { "literal": "b" } }
              ]
            }
            """;
            Assert.IsFalse(ValidateJson(badElsePos, "string").IsValid);

            // Division by zero literal
            var divZero = """{ "value": { "op": "/", "left": { "field": "v4_decimal" }, "right": { "literal": 0 } } }""";
            Assert.IsFalse(ValidateJson(divZero, "decimal").IsValid);

            // Negative TrimLeft count
            var negTrim = """{ "value": { "fn": "TrimLeft", "args": [{ "field": "v4_string" }, { "literal": -2 }] } }""";
            Assert.IsFalse(ValidateJson(negTrim, "string").IsValid);

            // Unknown picklist option code
            var badChoice = """{ "value": { "literal": 999999 } }""";
            var opts = new Dictionary<int, string> { [100000000] = "Low", [100000001] = "High" };
            Assert.IsFalse(ValidateJson(badChoice, "picklist", options: opts).IsValid);

            // Null operator with value
            var nullWithVal = """
            {
              "branches": [
                { "conditions": [{ "field": "v4_string", "operator": "null", "value": "x" }], "value": { "literal": "a" } }
              ]
            }
            """;
            Assert.IsFalse(ValidateJson(nullWithVal, "string").IsValid);
        }

        [TestMethod]
        public void ManageColumnTool_CalculatedDefinition_MutualExclusivityAndDryRunCreate()
        {
            var fakeOrg = new StubCalculatedOrgService();
            var tool = new ManageColumnTool(fakeOrg, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(mutationsBlocked: true), null)
            {
                CalculatedDefinitionNode = JsonNode.Parse("""
                {
                  "branches": [
                    { "conditions": [{ "field": "primarycontactid.emailaddress1", "operator": "not_null" }],
                      "value": { "fn": "Concat", "args": [{ "literal": "Email: " }, { "field": "primarycontactid.emailaddress1" }] } },
                    { "is_else": true, "value": { "literal": "None" } }
                  ]
                }
                """),
                CalculatedMetadataProvider = CalculatedColumnFixturesAndCompilerTests.CreateAccountLabMetadata()
            };

            // Mutual exclusivity with formula_expression
            var conflict = tool.manage_column(
                entity_name: "account",
                attribute_type: "string",
                display_name: "Conflict Test",
                solution_name: "devkitv4",
                formula_expression: "=\"x\"");
            Assert.IsTrue(conflict.IsError == true);
            StringAssert.Contains(GetText(conflict), "cannot be combined");

            // Mutual exclusivity with rollup_definition
            tool.RollupDefinitionNode = JsonNode.Parse("""{ "related_entity": "contact", "aggregate": { "function": "count" } }""");
            var conflictRollup = tool.manage_column(
                entity_name: "account",
                attribute_type: "string",
                display_name: "Conflict Rollup",
                solution_name: "devkitv4");
            Assert.IsTrue(conflictRollup.IsError == true);
            StringAssert.Contains(GetText(conflictRollup), "cannot be combined");
            tool.RollupDefinitionNode = null;

            // Valid DryRun CREATE succeeds and validates + compiles without calling Dataverse CreateAttribute
            var createRes = tool.manage_column(
                entity_name: "account",
                attribute_type: "string",
                display_name: "Contact Banner",
                schema_name: "devkit_contactbanner",
                solution_name: "devkitv4");
            Assert.IsFalse(createRes.IsError == true, GetText(createRes));
            Assert.IsFalse(fakeOrg.CreateAttributeCalled, "DryRun must not execute CreateAttributeRequest.");
        }

        [TestMethod]
        public void ManageColumnTool_CalculatedDefinition_CreateExecutesCompiledXamlOnAttributeMetadata()
        {
            var fakeOrg = new StubCalculatedOrgService();
            var tool = new ManageColumnTool(fakeOrg, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(mutationsBlocked: false), null)
            {
                CalculatedDefinitionNode = JsonNode.Parse("""
                {
                  "value": {
                    "fn": "Concat",
                    "args": [
                      { "literal": "Acct: " },
                      { "field": "name" }
                    ]
                  }
                }
                """),
                CalculatedMetadataProvider = CalculatedColumnFixturesAndCompilerTests.CreateAccountLabMetadata()
            };

            var res = tool.manage_column(
                entity_name: "account",
                attribute_type: "string",
                display_name: "Account Banner",
                schema_name: "devkit_accountbanner",
                solution_name: "devkitv4");

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.IsTrue(fakeOrg.CreateAttributeCalled, "Expected CreateAttributeRequest to be executed.");
            Assert.IsNotNull(fakeOrg.CapturedCreatedAttribute);
            Assert.AreEqual(1, fakeOrg.CapturedCreatedAttribute.SourceType);

            var savedFormula = ((StringAttributeMetadata)fakeOrg.CapturedCreatedAttribute).FormulaDefinition;
            Assert.IsFalse(string.IsNullOrWhiteSpace(savedFormula));
            var decomp = CalculatedColumnXamlDecompiler.Decompile(savedFormula);
            Assert.AreEqual("complete", decomp.ParseStatus);
            Assert.AreEqual("CONCAT(\"Acct: \", name)", decomp.FormulaText);
        }

        [TestMethod]
        public void ManageColumnTool_CalculatedDefinition_UpdateExistingCalculatedColumn()
        {
            var fakeOrg = new StubCalculatedOrgService(existingCalculatedAttrOnRetrieveAttribute: true);
            var tool = new ManageColumnTool(fakeOrg, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(mutationsBlocked: false), null)
            {
                CalculatedDefinitionNode = JsonNode.Parse("""
                {
                  "branches": [
                    { "conditions": [{ "field": "v4_integer", "operator": ">", "value": 10 }],
                      "value": { "literal": "Big" } },
                    { "is_else": true, "value": { "literal": "Small" } }
                  ]
                }
                """),
                CalculatedMetadataProvider = CalculatedColumnFixturesAndCompilerTests.CreateAccountLabMetadata()
            };

            var res = tool.manage_column(
                entity_name: "account",
                logical_name: "devkit_existing_calc");

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.IsTrue(fakeOrg.UpdateAttributeCalled, "Expected UpdateAttributeRequest to be executed.");
            Assert.IsNotNull(fakeOrg.CapturedUpdatedAttribute);
            var updatedFormula = ((StringAttributeMetadata)fakeOrg.CapturedUpdatedAttribute).FormulaDefinition;
            var decomp = CalculatedColumnXamlDecompiler.Decompile(updatedFormula);
            Assert.AreEqual("complete", decomp.ParseStatus);
            Assert.AreEqual("IF v4_integer > 10 THEN \"Big\"\nELSE \"Small\"", decomp.FormulaText);
        }

        [TestMethod]
        public async System.Threading.Tasks.Task GetTablesTool_FullDetail_EmitsFormulaTextForCalculatedColumn()
        {
            using var fake = new FakeSdkClient();
            var asm = typeof(CalculatedColumnFixturesAndCompilerTests).Assembly;
            using var s = asm.GetManifestResourceStream("CalculatedColumnFixtures.devkit_primarycontactemailcalc.xml")!;
            using var sr = new System.IO.StreamReader(s);
            var calcAttr = new StringAttributeMetadata
            {
                LogicalName = "devkit_primarycontactemailcalc",
                SchemaName = "devkit_primarycontactemailcalc",
                SourceType = 1,
                FormulaDefinition = sr.ReadToEnd()
            };
            var em = new EntityMetadata { LogicalName = "account", SchemaName = "Account" };
            typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(em, new AttributeMetadata[]
            {
                new StringAttributeMetadata { LogicalName = "name", SchemaName = "Name" },
                calcAttr
            });
            fake.OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { em } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = em } },
                _ => new OrganizationResponse()
            };

            var tool = new GetTablesTool(new MetadataService(fake.Client));
            var res = await tool.get_tables(entity_name: "account", detail_level: "full");
            Assert.IsFalse(res.IsError == true, GetText(res));

            var structuredJson = res.StructuredContent?.GetRawText() ?? "";
            StringAssert.Contains(structuredJson, "\"formulaText\"");
            StringAssert.Contains(structuredJson, "primarycontactid.emailaddress1");
        }

        private static CalculatedValidationResult ValidateJson(
            string json,
            string attributeType,
            string attributeName = "devkit_calc_test",
            string? behavior = null,
            IReadOnlyDictionary<int, string>? options = null)
        {
            var def = CalculatedColumnDefinition.Parse(JsonNode.Parse(json), out var parseErrors);
            var provider = CalculatedColumnFixturesAndCompilerTests.CreateAccountLabMetadata();
            return CalculatedColumnValidator.Validate(def, new CalculatedTargetColumnSpec
            {
                EntityLogicalName = "account",
                AttributeLogicalName = attributeName,
                AttributeType = attributeType,
                DateTimeBehavior = behavior,
                TargetOptions = options
            }, provider, parseErrors);
        }

        private static string GetText(ModelContextProtocol.Protocol.CallToolResult result) =>
            string.Join("\n", result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));

        private sealed class StubCalculatedOrgService(bool existingCalculatedAttrOnRetrieveAttribute = false) : IOrganizationService
        {
            public bool CreateAttributeCalled { get; private set; }
            public AttributeMetadata? CapturedCreatedAttribute { get; private set; }
            public bool UpdateAttributeCalled { get; private set; }
            public AttributeMetadata? CapturedUpdatedAttribute { get; private set; }

            public OrganizationResponse Execute(OrganizationRequest request)
            {
                switch (request)
                {
                    case RetrieveAttributeRequest rar:
                        if (existingCalculatedAttrOnRetrieveAttribute &&
                            string.Equals(rar.LogicalName, "devkit_existing_calc", StringComparison.OrdinalIgnoreCase))
                        {
                            var existing = new StringAttributeMetadata
                            {
                                MetadataId = Guid.NewGuid(),
                                LogicalName = "devkit_existing_calc",
                                SchemaName = "devkit_existing_calc",
                                SourceType = 1,
                                FormulaDefinition = ""
                            };
                            var rResp = new RetrieveAttributeResponse();
                            rResp.Results["AttributeMetadata"] = existing;
                            return rResp;
                        }
                        throw new Exception("Attribute not found");

                    case UpdateAttributeRequest uar:
                        UpdateAttributeCalled = true;
                        CapturedUpdatedAttribute = uar.Attribute;
                        return new UpdateAttributeResponse();

                    case RetrieveAllEntitiesRequest:
                    {
                        var em = new EntityMetadata { LogicalName = "account", SchemaName = "Account" };
                        typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(em, new AttributeMetadata[]
                        {
                            new StringAttributeMetadata { LogicalName = "name", SchemaName = "Name" }
                        });
                        var resp = new RetrieveAllEntitiesResponse();
                        resp.Results["EntityMetadata"] = new[] { em };
                        return resp;
                    }

                    case RetrieveEntityRequest rer:
                    {
                        var em = new EntityMetadata { LogicalName = rer.LogicalName ?? "account", SchemaName = "Account" };
                        var attrs = new List<AttributeMetadata>
                        {
                            new StringAttributeMetadata { LogicalName = "name", SchemaName = "Name" }
                        };
                        if (existingCalculatedAttrOnRetrieveAttribute)
                        {
                            attrs.Add(new StringAttributeMetadata
                            {
                                MetadataId = Guid.NewGuid(),
                                LogicalName = "devkit_existing_calc",
                                SchemaName = "devkit_existing_calc",
                                SourceType = 1,
                                FormulaDefinition = ""
                            });
                        }
                        typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(em, attrs.ToArray());
                        var resp = new RetrieveEntityResponse();
                        resp.Results["EntityMetadata"] = em;
                        return resp;
                    }

                    case CreateAttributeRequest car:
                    {
                        CreateAttributeCalled = true;
                        CapturedCreatedAttribute = car.Attribute;
                        var resp = new CreateAttributeResponse();
                        resp.Results["AttributeId"] = Guid.NewGuid();
                        return resp;
                    }

                    case PublishXmlRequest:
                        return new PublishXmlResponse();

                    default:
                        return new OrganizationResponse();
                }
            }

            public EntityCollection RetrieveMultiple(Microsoft.Xrm.Sdk.Query.QueryBase query)
            {
                if (query is Microsoft.Xrm.Sdk.Query.QueryExpression qe)
                {
                    if (qe.EntityName == "organization")
                    {
                        var org = new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 };
                        return new EntityCollection(new[] { org });
                    }
                    if (qe.EntityName == "solution")
                    {
                        var sol = new Entity("solution", Guid.NewGuid())
                        {
                            ["uniquename"] = "devkitv4",
                            ["friendlyname"] = "devkitv4",
                            ["ismanaged"] = false,
                            ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
                        };
                        sol["pub.customizationprefix"] = new AliasedValue("publisher", "customizationprefix", "devkit");
                        sol["pub.customizationoptionvalueprefix"] = new AliasedValue("publisher", "customizationoptionvalueprefix", 10000);
                        return new EntityCollection(new[] { sol });
                    }
                    if (qe.EntityName == "publisher")
                    {
                        var pub = new Entity("publisher", Guid.NewGuid())
                        {
                            ["customizationprefix"] = "devkit",
                            ["customizationoptionvalueprefix"] = 10000
                        };
                        return new EntityCollection(new[] { pub });
                    }
                }
                return new EntityCollection();
            }

            public Guid Create(Entity entity) => Guid.NewGuid();
            public Entity Retrieve(string entityName, Guid id, Microsoft.Xrm.Sdk.Query.ColumnSet columnSet)
            {
                if (string.Equals(entityName, "publisher", StringComparison.OrdinalIgnoreCase))
                {
                    return new Entity("publisher", id)
                    {
                        ["customizationprefix"] = "devkit",
                        ["customizationoptionvalueprefix"] = 10000
                    };
                }
                return new Entity(entityName, id);
            }
            public void Update(Entity entity) { }
            public void Delete(string entityName, Guid id) { }
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
        }
    }
}
