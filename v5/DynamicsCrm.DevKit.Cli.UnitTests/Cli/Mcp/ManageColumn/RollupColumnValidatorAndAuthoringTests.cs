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
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn
{
    [TestClass]
    public sealed class RollupColumnValidatorAndAuthoringTests
    {
        [TestMethod]
        public void Validator_RejectsUnsupportedOutputTypes_And_AggregateMismatches()
        {
            var sumMoneyJson = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "sum", "field": "creditlimit" }
            }
            """;

            foreach (var badType in new[] { "string", "memo", "boolean", "float", "picklist", "lookup", "customer" })
            {
                var res = ValidateJson(sumMoneyJson, badType);
                Assert.IsFalse(res.IsValid, $"Output type '{badType}' must be rejected for Rollup.");
            }

            // DateTime only supports Minimum / Maximum (rejects Count, Sum, Average)
            foreach (var badFn in new[] { "count", "sum", "average" })
            {
                var dtJson = $$"""
                {
                  "related_entity": "contact",
                  "relationship": "contact_customer_accounts",
                  "aggregate": { "function": "{{badFn}}", "field": "createdon" }
                }
                """;
                var res = ValidateJson(dtJson, "datetime", behavior: "UserLocal");
                Assert.IsFalse(res.IsValid, $"DateTime Rollup must reject '{badFn}'.");
            }

            // Count requires integer output (rejects decimal & money)
            var countJson = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "count" }
            }
            """;
            Assert.IsFalse(ValidateJson(countJson, "decimal").IsValid);
            Assert.IsFalse(ValidateJson(countJson, "money").IsValid);
            Assert.IsTrue(ValidateJson(countJson, "integer").IsValid);
        }

        [TestMethod]
        public void Validator_EnforcesHierarchyAndRelationshipRules()
        {
            // Self-rollup without use_hierarchy=true -> rejected
            var selfNoHier = """
            {
              "aggregate": { "function": "sum", "field": "revenue" }
            }
            """;
            var r1 = ValidateJson(selfNoHier, "money");
            Assert.IsFalse(r1.IsValid);
            Assert.IsTrue(r1.Errors.Any(e => e.Message.Contains("use_hierarchy", StringComparison.OrdinalIgnoreCase)));

            // use_hierarchy=true on entity with no IsHierarchical=true relationship -> rejected
            var flatHier = """
            {
              "use_hierarchy": true,
              "aggregate": { "function": "sum", "field": "devkit_amount" }
            }
            """;
            var r2 = ValidateJson(flatHier, "money", entityName: "devkit_flat");
            Assert.IsFalse(r2.IsValid);
            Assert.IsTrue(r2.Errors.Any(e => e.Message.Contains("IsHierarchical", StringComparison.OrdinalIgnoreCase)));

            // Ambiguous 1:N (account -> contact has 2 relationships in lab metadata) -> lists candidates
            var ambigRel = """
            {
              "related_entity": "contact",
              "aggregate": { "function": "count" }
            }
            """;
            var r3 = ValidateJson(ambigRel, "integer");
            Assert.IsFalse(r3.IsValid);
            Assert.IsTrue(r3.Errors.Any(e =>
                e.Message.Contains("contact_customer_accounts", StringComparison.OrdinalIgnoreCase) &&
                e.Message.Contains("msa_contact_managingpartner", StringComparison.OrdinalIgnoreCase)),
                "Ambiguous 1:N error must list matching candidate relationship schema names.");

            // related_filter without related_entity -> rejected
            var orphanFilter = """
            {
              "use_hierarchy": true,
              "related_filter": {
                "logic": "and",
                "conditions": [{ "field": "statecode", "operator": "equal", "value": 0 }]
              },
              "aggregate": { "function": "sum", "field": "revenue" }
            }
            """;
            Assert.IsFalse(ValidateJson(orphanFilter, "money").IsValid);
        }

        [TestMethod]
        public void Validator_EnforcesDateTimeBehaviorMatch_OnMinimumMaximum()
        {
            // DateOnly target aggregating UserLocal createdon -> rejected
            var mismatch = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "minimum", "field": "createdon" }
            }
            """;
            var badRes = ValidateJson(mismatch, "datetime", behavior: "DateOnly");
            Assert.IsFalse(badRes.IsValid);
            Assert.IsTrue(badRes.Errors.Any(e => e.Message.Contains("DateTimeBehavior", StringComparison.OrdinalIgnoreCase)));

            // DateOnly target aggregating DateOnly birthdate -> passes
            var match = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "maximum", "field": "birthdate" }
            }
            """;
            var okRes = ValidateJson(match, "datetime", behavior: "DateOnly");
            Assert.IsTrue(okRes.IsValid, string.Join("; ", okRes.Errors.Select(e => e.Message)));
        }

        [TestMethod]
        public void Validator_RejectsRollupOverRollup_And_UnsafeRollupOverCalculated_AllowsSimpleCalculated()
        {
            // 1. Rollup-over-Rollup (SourceType = 2) -> rejected (both self & related)
            var overSelfRollup = """
            {
              "use_hierarchy": true,
              "aggregate": { "function": "sum", "field": "devkit_existing_rollup" }
            }
            """;
            var r1 = ValidateJson(overSelfRollup, "money");
            Assert.IsFalse(r1.IsValid);
            Assert.IsTrue(r1.Errors.Any(e => e.Message.Contains("Rollup", StringComparison.OrdinalIgnoreCase)));

            var overRelRollup = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "sum", "field": "devkit_contact_rollup" }
            }
            """;
            Assert.IsFalse(ValidateJson(overRelRollup, "money").IsValid);

            // 2. Rollup-over-Calculated using NOW() (TimeDependent) -> rejected
            var overNowCalc = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "minimum", "field": "devkit_contact_calc_now" }
            }
            """;
            var r2 = ValidateJson(overNowCalc, "datetime", behavior: "UserLocal");
            Assert.IsFalse(r2.IsValid);
            Assert.IsTrue(r2.Errors.Any(e => e.Message.Contains("NOW()", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("time-dependent", StringComparison.OrdinalIgnoreCase)));

            // 3. Rollup-over-Calculated using cross-table lookup -> rejected
            var overCrossCalc = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "sum", "field": "devkit_contact_calc_cross" }
            }
            """;
            var r3 = ValidateJson(overCrossCalc, "money");
            Assert.IsFalse(r3.IsValid);
            Assert.IsTrue(r3.Errors.Any(e => e.Message.Contains("related tables", StringComparison.OrdinalIgnoreCase)));

            // 4. Rollup-over-Calculated that is simple single-table & non-time-dependent -> PASSES!
            var overSimpleCalc = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "aggregate": { "function": "sum", "field": "devkit_contact_calc_simple" }
            }
            """;
            var r4 = ValidateJson(overSimpleCalc, "money");
            Assert.IsTrue(r4.IsValid, string.Join("; ", r4.Errors.Select(e => e.Message)));
        }

        [TestMethod]
        public void Validator_RejectsDisallowedFilterTypes_SelfReferences_And_BadOptions()
        {
            foreach (var badField in new[] { "v4_memo", "devkit_brcustomer", "devkit_brfile", "devkit_brimage", "devkit_brmulti" })
            {
                var json = $$"""
                {
                  "use_hierarchy": true,
                  "source_filter": {
                    "logic": "and",
                    "conditions": [{ "field": "{{badField}}", "operator": "not_null" }]
                  },
                  "aggregate": { "function": "sum", "field": "revenue" }
                }
                """;
                Assert.IsFalse(ValidateJson(json, "money").IsValid, $"Disallowed filter column '{badField}' must be rejected.");
            }

            // Self-aggregation rejection
            var selfAgg = """
            {
              "use_hierarchy": true,
              "aggregate": { "function": "sum", "field": "devkit_ru_self" }
            }
            """;
            var rSelf = ValidateJson(selfAgg, "money", attributeName: "devkit_ru_self");
            Assert.IsFalse(rSelf.IsValid);
            Assert.IsTrue(rSelf.Errors.Any(e => e.Message.Contains("itself", StringComparison.OrdinalIgnoreCase)));

            // Null / NotNull must not supply value
            var nullWithVal = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "related_filter": {
                "logic": "and",
                "conditions": [{ "field": "emailaddress1", "operator": "not_null", "value": "x" }]
              },
              "aggregate": { "function": "count" }
            }
            """;
            Assert.IsFalse(ValidateJson(nullWithVal, "integer").IsValid);

            // Unknown picklist/state option
            var badOpt = """
            {
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "related_filter": {
                "logic": "and",
                "conditions": [{ "field": "statecode", "operator": "equal", "value": "DoesNotExist" }]
              },
              "aggregate": { "function": "count" }
            }
            """;
            Assert.IsFalse(ValidateJson(badOpt, "integer").IsValid);
        }

        [TestMethod]
        public void ManageColumnTool_RollupDefinition_MutualExclusivity_And_SourceTypeCheck()
        {
            var fakeOrg = new StubRollupOrgService();
            var tool = new ManageColumnTool(fakeOrg, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(mutationsBlocked: false), webApi: null)
            {
                RollupMetadataProvider = RollupColumnFixturesAndCompilerTests.CreateAccountLabMetadata(),
                RollupDefinitionNode = JsonNode.Parse("""
                {
                  "related_entity": "contact",
                  "relationship": "contact_customer_accounts",
                  "aggregate": { "function": "count" }
                }
                """)
            };

            // Combined with raw_formula_definition
            var r1 = tool.manage_column(entity_name: "account", attribute_type: "integer", display_name: "Test", solution_name: "devkitv4",
                raw_formula_definition: "<Activity />");
            Assert.IsTrue(r1.IsError == true);
            StringAssert.Contains(GetText(r1), "cannot be combined");

            // Combined with wrong formula_source_type
            var r2 = tool.manage_column(entity_name: "account", attribute_type: "integer", display_name: "Test", solution_name: "devkitv4",
                formula_source_type: "calculated");
            Assert.IsTrue(r2.IsError == true);
            StringAssert.Contains(GetText(r2), "formula_source_type='rollup'");

            // Combined with calculated_definition
            tool.CalculatedDefinitionNode = JsonNode.Parse("""{ "value": { "literal": 1 } }""");
            var r3 = tool.manage_column(entity_name: "account", attribute_type: "integer", display_name: "Test", solution_name: "devkitv4");
            Assert.IsTrue(r3.IsError == true);
            StringAssert.Contains(GetText(r3), "cannot be combined");
        }

        [TestMethod]
        public void ManageColumnTool_RollupDefinition_CreateAndDryRun()
        {
            var rollupJson = JsonNode.Parse("""
            {
              "use_hierarchy": true,
              "source_filter": {
                "logic": "or",
                "conditions": [{ "field": "statecode", "operator": "equal", "value": 0 }]
              },
              "related_entity": "contact",
              "relationship": "contact_customer_accounts",
              "related_filter": {
                "logic": "and",
                "conditions": [
                  { "field": "statecode", "operator": "equal", "value": 0 },
                  { "field": "emailaddress1", "operator": "not_null" }
                ]
              },
              "aggregate": { "function": "sum", "field": "creditlimit" }
            }
            """);

            // 1. DryRun -> compiles & validates, does NOT call CreateAttributeRequest
            var dryOrg = new StubRollupOrgService();
            var dryTool = new ManageColumnTool(dryOrg, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(mutationsBlocked: true), webApi: null)
            {
                RollupMetadataProvider = RollupColumnFixturesAndCompilerTests.CreateAccountLabMetadata(),
                RollupDefinitionNode = rollupJson?.DeepClone()
            };
            var dryRes = dryTool.manage_column(
                entity_name: "account",
                attribute_type: "money",
                display_name: "RU DryRun Money",
                schema_name: "devkit_ru_dryrun_money",
                solution_name: "devkitv4");
            Assert.IsFalse(dryRes.IsError == true, GetText(dryRes));
            Assert.IsFalse(dryOrg.CreateAttributeCalled, "DryRun must not execute CreateAttributeRequest.");

            // 2. Live CREATE -> calls CreateAttributeRequest with SourceType=2 & valid compiled XAML
            var liveOrg = new StubRollupOrgService();
            var liveTool = new ManageColumnTool(liveOrg, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(mutationsBlocked: false), webApi: null)
            {
                RollupMetadataProvider = RollupColumnFixturesAndCompilerTests.CreateAccountLabMetadata(),
                RollupDefinitionNode = rollupJson?.DeepClone()
            };
            var createRes = liveTool.manage_column(
                entity_name: "account",
                attribute_type: "money",
                display_name: "RU Created Money",
                schema_name: "devkit_ru_created_money",
                solution_name: "devkitv4");
            Assert.IsFalse(createRes.IsError == true, GetText(createRes));
            Assert.IsTrue(liveOrg.CreateAttributeCalled, "Expected CreateAttributeRequest to be executed.");
            Assert.IsInstanceOfType(liveOrg.CapturedCreatedAttribute, typeof(MoneyAttributeMetadata));
            var createdMoney = (MoneyAttributeMetadata)liveOrg.CapturedCreatedAttribute!;
            Assert.AreEqual(2, createdMoney.SourceType);
            Assert.IsFalse(string.IsNullOrWhiteSpace(createdMoney.FormulaDefinition));
            var decomp = RollupColumnXamlDecompiler.Decompile(createdMoney.FormulaDefinition);
            Assert.AreEqual("complete", decomp.ParseStatus);
            Assert.AreEqual("Sum", decomp.AggregateOperator);
            Assert.AreEqual("creditlimit", decomp.AggregateAttribute);
            Assert.AreEqual("account_parent_account", decomp.HierarchicalRelationshipName);
        }

        [TestMethod]
        public void ManageColumnTool_RollupDefinition_UpdateExistingRollup_And_RejectNonRollup()
        {
            var fakeOrg = new StubRollupOrgService(existingRollupAttr: true);
            var tool = new ManageColumnTool(fakeOrg, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(mutationsBlocked: false), webApi: null)
            {
                RollupMetadataProvider = RollupColumnFixturesAndCompilerTests.CreateAccountLabMetadata(),
                RollupDefinitionNode = JsonNode.Parse("""
                {
                  "related_entity": "contact",
                  "relationship": "contact_customer_accounts",
                  "related_filter": {
                    "logic": "and",
                    "conditions": [{ "field": "statecode", "operator": "equal", "value": 0 }]
                  },
                  "aggregate": { "function": "sum", "field": "creditlimit" }
                }
                """)
            };

            var res = tool.manage_column(entity_name: "account", logical_name: "devkit_existing_rollup");
            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.IsTrue(fakeOrg.UpdateAttributeCalled, "Expected UpdateAttributeRequest to be executed.");
            Assert.IsNotNull(fakeOrg.CapturedUpdatedAttribute);
            var updatedFormula = ((MoneyAttributeMetadata)fakeOrg.CapturedUpdatedAttribute).FormulaDefinition;
            var decomp = RollupColumnXamlDecompiler.Decompile(updatedFormula);
            Assert.AreEqual("complete", decomp.ParseStatus);
            StringAssert.Contains(decomp.FormulaText, "SUM(contact.creditlimit via contact_customer_accounts WHERE statecode = 0)");

            // Reject updating a non-rollup column (e.g. plain string 'name')
            var nonRollupTool = new ManageColumnTool(fakeOrg, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(mutationsBlocked: false), webApi: null)
            {
                RollupMetadataProvider = RollupColumnFixturesAndCompilerTests.CreateAccountLabMetadata(),
                RollupDefinitionNode = JsonNode.Parse("""
                {
                  "related_entity": "contact",
                  "relationship": "contact_customer_accounts",
                  "aggregate": { "function": "count" }
                }
                """)
            };
            var nonRollupRes = nonRollupTool.manage_column(entity_name: "account", logical_name: "name");
            Assert.IsTrue(nonRollupRes.IsError == true);
            StringAssert.Contains(GetText(nonRollupRes), "existing Rollup column");
        }

        [TestMethod]
        public async System.Threading.Tasks.Task GetTablesTool_FullDetail_EmitsFormulaTextForRollupColumn()
        {
            using var fake = new FakeSdkClient();
            var asm = typeof(RollupColumnFixturesAndCompilerTests).Assembly;
            using var s = asm.GetManifestResourceStream("RollupColumnFixtures.devkit_active_contact_count_rollup.xml")!;
            using var sr = new System.IO.StreamReader(s);
            var rollupAttr = new IntegerAttributeMetadata
            {
                LogicalName = "devkit_active_contact_count_rollup",
                SchemaName = "devkit_active_contact_count_rollup",
                SourceType = 2,
                FormulaDefinition = sr.ReadToEnd()
            };
            var em = new EntityMetadata { LogicalName = "account", SchemaName = "Account" };
            typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(em, new AttributeMetadata[]
            {
                new StringAttributeMetadata { LogicalName = "name", SchemaName = "Name" },
                rollupAttr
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
            StringAssert.Contains(structuredJson, "COUNT(contact.contactid via contact_customer_accounts WHERE statecode = 0)");
        }

        private static RollupValidationResult ValidateJson(
            string json,
            string attributeType,
            string entityName = "account",
            string attributeName = "devkit_ru_test",
            string? behavior = null)
        {
            var def = RollupColumnDefinition.Parse(JsonNode.Parse(json), out var parseErrors);
            var provider = RollupColumnFixturesAndCompilerTests.CreateAccountLabMetadata();
            return RollupColumnValidator.Validate(def, new RollupTargetColumnSpec
            {
                EntityLogicalName = entityName,
                AttributeLogicalName = attributeName,
                AttributeType = attributeType,
                DateTimeBehavior = behavior
            }, provider, parseErrors);
        }

        private static string GetText(ModelContextProtocol.Protocol.CallToolResult result) =>
            string.Join("\n", result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));

        private sealed class StubRollupOrgService(bool existingRollupAttr = false) : IOrganizationService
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
                        if (existingRollupAttr &&
                            string.Equals(rar.LogicalName, "devkit_existing_rollup", StringComparison.OrdinalIgnoreCase))
                        {
                            var existing = new MoneyAttributeMetadata
                            {
                                MetadataId = Guid.NewGuid(),
                                LogicalName = "devkit_existing_rollup",
                                SchemaName = "devkit_existing_rollup",
                                SourceType = 2,
                                FormulaDefinition = ""
                            };
                            var rResp = new RetrieveAttributeResponse();
                            rResp.Results["AttributeMetadata"] = existing;
                            return rResp;
                        }
                        if (string.Equals(rar.LogicalName, "name", StringComparison.OrdinalIgnoreCase))
                        {
                            var nameAttr = new StringAttributeMetadata
                            {
                                MetadataId = Guid.NewGuid(),
                                LogicalName = "name",
                                SchemaName = "Name",
                                SourceType = 0
                            };
                            var rResp = new RetrieveAttributeResponse();
                            rResp.Results["AttributeMetadata"] = nameAttr;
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
                            new StringAttributeMetadata { LogicalName = "name", SchemaName = "Name", SourceType = 0 }
                        };
                        if (existingRollupAttr)
                        {
                            attrs.Add(new MoneyAttributeMetadata
                            {
                                MetadataId = Guid.NewGuid(),
                                LogicalName = "devkit_existing_rollup",
                                SchemaName = "devkit_existing_rollup",
                                SourceType = 2,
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
