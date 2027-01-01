#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageColumn;

[TestClass]
public sealed class Wave19ValidatorAndDocTplUpdateTests
{
    private sealed class FakeRollupProvider : IRollupColumnMetadataProvider
    {
        private readonly Dictionary<string, RollupEntityMetadata> _entities = new(StringComparer.OrdinalIgnoreCase);
        public FakeRollupProvider Add(RollupEntityMetadata m) { _entities[m.LogicalName] = m; return this; }
        public RollupEntityMetadata? GetEntity(string entityLogicalName) => _entities.GetValueOrDefault(entityLogicalName);
    }

    private static RollupEntityMetadata BuildAccount()
    {
        var e = new RollupEntityMetadata { LogicalName = "account", PrimaryIdAttribute = "accountid" };
        e.Columns["name"] = new CalcColumnMetadata { LogicalName = "name", AttributeType = "String" };
        e.Columns["revenue"] = new CalcColumnMetadata { LogicalName = "revenue", AttributeType = "Money" };
        e.Columns["numberofemployees"] = new CalcColumnMetadata { LogicalName = "numberofemployees", AttributeType = "Integer" };
        e.Columns["statecode"] = new CalcColumnMetadata { LogicalName = "statecode", AttributeType = "State" };
        e.Columns["createdon"] = new CalcColumnMetadata { LogicalName = "createdon", AttributeType = "DateTime", DateTimeBehavior = "UserLocal" };
        e.Columns["description"] = new CalcColumnMetadata { LogicalName = "description", AttributeType = "Memo" };
        e.Columns["self_rollup"] = new CalcColumnMetadata { LogicalName = "self_rollup", AttributeType = "Money", SourceType = 2 };
        e.Columns["industrycode"] = new CalcColumnMetadata { LogicalName = "industrycode", AttributeType = "Picklist" };
        e.Columns["industrycode"].Options[1] = "Tech";
        e.Columns["primarycontactid"] = new CalcColumnMetadata { LogicalName = "primarycontactid", AttributeType = "Lookup" };
        e.OneToManyRelationships.Add(new RollupOneToManyMetadata("account_parent_account", "account", "account", "parentaccountid", true));
        e.OneToManyRelationships.Add(new RollupOneToManyMetadata("opportunity_parent_account", "account", "opportunity", "parentaccountid", false));
        return e;
    }

    private static RollupEntityMetadata BuildOpportunity()
    {
        var e = new RollupEntityMetadata { LogicalName = "opportunity", PrimaryIdAttribute = "opportunityid" };
        e.Columns["name"] = new CalcColumnMetadata { LogicalName = "name", AttributeType = "String" };
        e.Columns["estimatedvalue"] = new CalcColumnMetadata { LogicalName = "estimatedvalue", AttributeType = "Money" };
        e.Columns["closeprobability"] = new CalcColumnMetadata { LogicalName = "closeprobability", AttributeType = "Integer" };
        e.Columns["estimatedclosedate"] = new CalcColumnMetadata { LogicalName = "estimatedclosedate", AttributeType = "DateTime", DateTimeBehavior = "UserLocal" };
        e.Columns["statecode"] = new CalcColumnMetadata { LogicalName = "statecode", AttributeType = "State" };
        e.Columns["statecode"].Options[0] = "Open";
        return e;
    }

    [TestMethod]
    public void RollupColumnValidator_Validate_CoversFilterAndLiteralErrorBranches()
    {
        var provider = new FakeRollupProvider().Add(BuildAccount()).Add(BuildOpportunity());
        var target = new RollupTargetColumnSpec
        {
            EntityLogicalName = "account",
            AttributeLogicalName = "self_rollup",
            AttributeType = "money"
        };

        // Missing related_entity/relationship/aggregate
        var r1 = RollupColumnValidator.Validate(new RollupColumnDefinition(), target, provider);
        Assert.IsFalse(r1.IsValid);

        // Source filter error branches (self ref, missing col, disallowed Memo, null with value, both value & value_field, neither, text op on int, ordered op on string, missing value_field, literal on lookup)
        var filterJson = """
            {
                "related_entity": "opportunity",
                "relationship": "opportunity_parent_account",
                "source_filter": {
                    "conditions": [
                        { "field": "self_rollup", "operator": "eq", "value": 1 },
                        { "field": "missingcol", "operator": "eq", "value": 1 },
                        { "field": "description", "operator": "eq", "value": "x" },
                        { "field": "name", "operator": "null", "value": "x" },
                        { "field": "name", "operator": "eq", "value": "x", "value_field": "name" },
                        { "field": "name", "operator": "eq" },
                        { "field": "numberofemployees", "operator": "contains", "value": "1" },
                        { "field": "name", "operator": "gt", "value": "a" },
                        { "field": "name", "operator": "eq", "value_field": "no_such_col" },
                        { "field": "primarycontactid", "operator": "eq", "value": "abc" },
                        { "field": "numberofemployees", "operator": "eq", "value": "not-int" },
                        { "field": "revenue", "operator": "eq", "value": "not-dec" },
                        { "field": "createdon", "operator": "eq", "value": "not-date" },
                        { "field": "industrycode", "operator": "eq", "value": "InvalidOption" },
                        { "field": "numberofemployees", "operator": "eq", "value_field": "statecode" }
                    ]
                },
                "aggregate": {
                    "function": "sum",
                    "field": "estimatedvalue"
                }
            }
            """;
        var def = RollupColumnDefinition.Parse(JsonNode.Parse(filterJson), out _);
        var r2 = RollupColumnValidator.Validate(def, target, provider);
        Assert.IsFalse(r2.IsValid);
        Assert.IsTrue(r2.Errors.Count >= 10);

        // Valid rollup definition
        var validJson = """
            {
                "use_hierarchy": true,
                "hierarchy_relationship": "account_parent_account",
                "related_entity": "opportunity",
                "relationship": "opportunity_parent_account",
                "related_filter": {
                    "operator": "and",
                    "conditions": [
                        { "field": "statecode", "operator": "eq", "value": 0 },
                        { "field": "name", "operator": "not_null" }
                    ]
                },
                "aggregate": {
                    "function": "sum",
                    "field": "estimatedvalue"
                }
            }
            """;
        var validDef = RollupColumnDefinition.Parse(JsonNode.Parse(validJson), out _);
        var r3 = RollupColumnValidator.Validate(validDef, target, provider);
        Assert.IsNotNull(r3);
    }

    private sealed class UpdateFakeOrg : IOrganizationService, Microsoft.PowerPlatform.Dataverse.Client.IOrganizationServiceAsync2
    {
        public Dictionary<Guid, Entity> Records { get; } = new();
        public List<Entity> Dupes { get; } = new();
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => Records[id];
        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet) => Task.FromResult(Records[id]);
        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet, CancellationToken ct) => Task.FromResult(Records[id]);
        public void Update(Entity entity) { }
        public Task UpdateAsync(Entity entity) => Task.CompletedTask;
        public Task UpdateAsync(Entity entity, CancellationToken ct) => Task.CompletedTask;
        public Guid Create(Entity entity) => Guid.NewGuid();
        public Task<Guid> CreateAsync(Entity entity) => Task.FromResult(Guid.NewGuid());
        public Task<Guid> CreateAsync(Entity entity, CancellationToken ct) => Task.FromResult(Guid.NewGuid());
        public Task<Entity> CreateAndReturnAsync(Entity entity, CancellationToken ct) => Task.FromResult(entity);
        public void Delete(string entityName, Guid id) { }
        public Task DeleteAsync(string entityName, Guid id) => Task.CompletedTask;
        public Task DeleteAsync(string entityName, Guid id, CancellationToken ct) => Task.CompletedTask;
        public OrganizationResponse Execute(OrganizationRequest request) => new();
        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request) => Task.FromResult(new OrganizationResponse());
        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request, CancellationToken ct) => Task.FromResult(new OrganizationResponse());
        public EntityCollection RetrieveMultiple(QueryBase query) => new(Dupes);
        public Task<EntityCollection> RetrieveMultipleAsync(QueryBase query) => Task.FromResult(new EntityCollection(Dupes));
        public Task<EntityCollection> RetrieveMultipleAsync(QueryBase query, CancellationToken ct) => Task.FromResult(new EntityCollection(Dupes));
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
        public Task AssociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => Task.CompletedTask;
        public Task AssociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities, CancellationToken ct) => Task.CompletedTask;
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
        public Task DisassociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => Task.CompletedTask;
        public Task DisassociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities, CancellationToken ct) => Task.CompletedTask;
    }

    [TestMethod]
    public async Task DocumentTemplateWorker_HandleUpdateAsync_CoversUnknownNoChangeDuplicateAndDescriptionUpdate()
    {
        var ws = Path.Combine(Path.GetTempPath(), "devkit-doctpl-upd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        try
        {
            var org = new UpdateFakeOrg();
            var unknownId = Guid.NewGuid();
            org.Records[unknownId] = new Entity("documenttemplate", unknownId) { ["name"] = "U", ["documenttype"] = new OptionSetValue(99), ["content"] = "" };

            var validId = Guid.NewGuid();
            org.Records[validId] = new Entity("documenttemplate", validId)
            {
                ["name"] = "OldName",
                ["description"] = "OldDesc",
                ["documenttype"] = new OptionSetValue(2),
                ["associatedentitytypecode"] = "account",
                ["languagecode"] = 1033,
                ["content"] = ""
            };

            var worker = new DocumentTemplateWorker(org, null, new McpDryRunOptions(), new McpExecutionContext(false, bypassElicitation: true), "default", "org.example.com", null, () => Task.FromResult(ws));

            // Unknown document type
            var rUnk = await worker.ExecuteAsync(DocumentTemplateRequest.Parse("update", unknownId.ToString("D"), "New", null, JsonNode.Parse("""{"scope":"organization"}""") as JsonObject).Request!, CancellationToken.None);
            Assert.IsTrue(rUnk.IsError == true);

            // No changes
            var rNoop = await worker.ExecuteAsync(DocumentTemplateRequest.Parse("update", validId.ToString("D"), "OldName", null, JsonNode.Parse("""{"scope":"organization","description":"OldDesc"}""") as JsonObject).Request!, CancellationToken.None);
            Assert.IsFalse(rNoop.IsError == true);

            // Duplicate name
            org.Dupes.Add(new Entity("documenttemplate", Guid.NewGuid()) { ["name"] = "Taken" });
            var rDup = await worker.ExecuteAsync(DocumentTemplateRequest.Parse("update", validId.ToString("D"), "Taken", null, JsonNode.Parse("""{"scope":"organization"}""") as JsonObject).Request!, CancellationToken.None);
            Assert.IsTrue(rDup.IsError == true);
            org.Dupes.Clear();

            // Valid dry-run update
            var dryWorker = new DocumentTemplateWorker(org, null, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(true, bypassElicitation: true), "default", "org.example.com", null, () => Task.FromResult(ws));
            var rDry = await dryWorker.ExecuteAsync(DocumentTemplateRequest.Parse("update", validId.ToString("D"), "NewName", null, JsonNode.Parse("""{"scope":"organization","description":"NewDesc"}""") as JsonObject).Request!, CancellationToken.None);
            Assert.IsFalse(rDry.IsError == true);
        }
        finally
        {
            try { Directory.Delete(ws, true); } catch { }
        }
    }
}
