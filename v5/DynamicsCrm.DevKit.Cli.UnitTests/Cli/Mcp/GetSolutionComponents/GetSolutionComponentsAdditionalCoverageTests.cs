using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetSolutionComponents;

[TestClass]
public sealed class GetSolutionComponentsAdditionalCoverageTests
{
    private static readonly Type ToolType = typeof(GetSolutionComponentsTool);

    [TestMethod]
    public void BuildSummaryText_CoversActiveLayerAndFallbackBranches()
    {
        var solution = new Entity("solution", Guid.NewGuid())
        {
            ["friendlyname"] = "Solution",
            ["uniquename"] = "contoso_core"
        };
        var components = new List<Entity>
        {
            new("solutioncomponent", Guid.NewGuid()) { ["objectid"] = Guid.NewGuid() },
            new("solutioncomponent", Guid.NewGuid()) { ["objectid"] = Guid.NewGuid() }
        };
        var active = new Dictionary<Guid, bool>
        {
            [components[0].GetAttributeValue<Guid>("objectid")] = true,
            [components[1].GetAttributeValue<Guid>("objectid")] = false
        };

        Assert.AreEqual("Solution (contoso_core): 2 components.",
            InvokeStatic<string>("BuildSummaryText", solution, components, null, false));
        StringAssert.Contains(InvokeStatic<string>("BuildSummaryText", solution, components, active, false), "1 with active layers");
        StringAssert.Contains(InvokeStatic<string>("BuildSummaryText", solution, components, active, true), "1 active-layer components");
    }

    [TestMethod]
    public void BuildStructuredResult_EmptyComponentsProducesStableResult()
    {
        var tool = new GetSolutionComponentsTool(null!);
        var solution = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "core",
            ["friendlyname"] = "Core",
            ["version"] = "1.0",
            ["ismanaged"] = false,
            ["pub.friendlyname"] = new AliasedValue("publisher", "friendlyname", "Contoso")
        };
        var result = ToolType.GetMethod("BuildStructuredResult", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(tool, new object?[] { solution, new List<Entity>(), new Dictionary<Guid, string>(), null, false, null });

        Assert.IsNotNull(result);
        Assert.AreEqual(0, result!.GetType().GetProperty("TotalComponents")!.GetValue(result));
    }

    [TestMethod]
    public void GetComponentApiNameAndStringHelper_CoverUnknownAndEscapedValues()
    {
        Assert.AreEqual("Entity", InvokeStatic<string>("GetComponentApiName", 1, null));
        Assert.AreEqual("999", InvokeStatic<string>("GetComponentApiName", 999, null));
        var entity = new Entity("x") { ["name"] = " Name " };
        Assert.AreEqual(" Name ", InvokeStatic<string>("S", entity, "name"));
        Assert.AreEqual("", InvokeStatic<string>("S", new Entity("x"), "missing"));
    }

    [TestMethod]
    public void EntityRelationshipComponentType10_ResolvesSchemaName()
    {
        var solutionId = Guid.NewGuid();
        var rel1NId = Guid.NewGuid();
        var relNNId = Guid.NewGuid();
        var stub = new RelationshipType10StubOrgService(solutionId, rel1NId, "abiz_contact_bank_account_id_abiz_bank", relNNId, "abiz_contact_abiz_tag");

        var tool = new GetSolutionComponentsTool(stub);
        var result = tool.get_solution_components("abiz_union_hub");
        Assert.IsFalse(result.IsError == true);

        var node = JsonNode.Parse(result.StructuredContent!.Value.GetRawText())!.AsObject();
        node.Remove("summary");
        var payload = node.Deserialize<GetSolutionComponentsResult>()!;
        var entry1N = payload.Components.Single(c => c.ObjectId == rel1NId.ToString());
        var entryNN = payload.Components.Single(c => c.ObjectId == relNNId.ToString());
        Assert.AreEqual(10, entry1N.TypeId);
        Assert.AreEqual("abiz_contact_bank_account_id_abiz_bank", entry1N.Name);
        Assert.AreEqual(10, entryNN.TypeId);
        Assert.AreEqual("abiz_contact_abiz_tag", entryNN.Name);
    }

    private sealed class RelationshipType10StubOrgService(
        Guid solutionId, Guid rel1NId, string rel1NSchema, Guid relNNId, string relNNSchema) : IOrganizationService
    {
        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                return new EntityCollection(new List<Entity>
                {
                    new("solution", solutionId)
                    {
                        ["uniquename"] = "abiz_union_hub",
                        ["friendlyname"] = "ABiz Union Hub",
                        ["version"] = "1.0.0.0",
                        ["ismanaged"] = false,
                        ["pub.friendlyname"] = new AliasedValue("publisher", "friendlyname", "ABiz")
                    }
                });
            }
            if (qe.EntityName == "solutioncomponent")
            {
                return new EntityCollection(new List<Entity>
                {
                    new("solutioncomponent", Guid.NewGuid()) { ["objectid"] = rel1NId, ["componenttype"] = new OptionSetValue(10) },
                    new("solutioncomponent", Guid.NewGuid()) { ["objectid"] = relNNId, ["componenttype"] = new OptionSetValue(10) }
                });
            }
            return new EntityCollection();
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is RetrieveMetadataChangesRequest)
            {
                var meta = new EntityMetadata { LogicalName = "contact" };
                typeof(EntityMetadata).GetProperty("OneToManyRelationships")!.SetValue(meta, new[]
                {
                    new OneToManyRelationshipMetadata { MetadataId = rel1NId, SchemaName = rel1NSchema }
                });
                typeof(EntityMetadata).GetProperty("ManyToManyRelationships")!.SetValue(meta, new[]
                {
                    new ManyToManyRelationshipMetadata { MetadataId = relNNId, SchemaName = relNNSchema }
                });
                var resp = new RetrieveMetadataChangesResponse();
                resp.Results["EntityMetadata"] = new EntityMetadataCollection { meta };
                return resp;
            }
            throw new NotImplementedException(request.RequestName);
        }

        public Guid Create(Entity entity) => throw new NotImplementedException();
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotImplementedException();
        public void Update(Entity entity) => throw new NotImplementedException();
        public void Delete(string entityName, Guid id) => throw new NotImplementedException();
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
    }

    private static T InvokeStatic<T>(string methodName, params object?[] args) =>
        (T)ToolType.GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args)!;
}
