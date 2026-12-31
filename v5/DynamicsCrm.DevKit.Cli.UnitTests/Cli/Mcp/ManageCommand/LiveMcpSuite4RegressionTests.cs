using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageCommand
{
    [TestClass]
    public class LiveMcpSuite4RegressionTests
    {
        private sealed class CapturingOrgService : IOrganizationService
        {
            public List<string> CapturedFetchXml { get; } = new();
            public Func<OrganizationRequest, OrganizationResponse>? OnExecute { get; set; }
            public Func<QueryBase, EntityCollection>? OnRetrieveMultiple { get; set; }

            public Guid Create(Entity entity) => Guid.NewGuid();
            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => new Entity(entityName, id);
            public void Update(Entity entity) { }
            public void Delete(string entityName, Guid id) { }
            public OrganizationResponse Execute(OrganizationRequest request) => OnExecute != null ? OnExecute(request) : new OrganizationResponse();
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
            public EntityCollection RetrieveMultiple(QueryBase query)
            {
                if (query is FetchExpression fe)
                    CapturedFetchXml.Add(fe.Query);
                return OnRetrieveMultiple != null ? OnRetrieveMultiple(query) : new EntityCollection();
            }
        }

        [TestMethod]
        public async Task GetPlugins_EntityFilter_UsesInnerJoinOnSdkMessageFilterSoTopDoesNotDropTargetEntitySteps()
        {
            var meta = new EntityMetadata { LogicalName = "pll_family_event" };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(meta, 10786);

            var org = new CapturingOrgService
            {
                OnExecute = req =>
                {
                    if (req is RetrieveAllEntitiesRequest)
                    {
                        var resp = new RetrieveAllEntitiesResponse();
                        resp.Results["EntityMetadata"] = new[] { meta };
                        return resp;
                    }
                    if (req is RetrieveEntityRequest)
                    {
                        var resp = new RetrieveEntityResponse();
                        resp.Results["EntityMetadata"] = meta;
                        return resp;
                    }
                    return new OrganizationResponse();
                },
                OnRetrieveMultiple = q =>
                {
                    if (q is FetchExpression fe && fe.Query.Contains("sdkmessageprocessingstep", StringComparison.Ordinal))
                    {
                        var step = new Entity("sdkmessageprocessingstep", Guid.NewGuid())
                        {
                            ["name"] = "Pll.LiveMcpTest.Server.PreFamilyEventUpdate",
                            ["stage"] = new OptionSetValue(20),
                            ["mode"] = new OptionSetValue(0),
                            ["rank"] = 1,
                            ["statecode"] = new OptionSetValue(0),
                            ["pt.typename"] = new AliasedValue("plugintype", "typename", "Pll.LiveMcpTest.Server.PreFamilyEventUpdate"),
                            ["pa.name"] = new AliasedValue("pluginassembly", "name", "Pll.LiveMcpTest.Server"),
                            ["m.name"] = new AliasedValue("sdkmessage", "name", "Update"),
                            ["mf.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "pll_family_event")
                        };
                        return new EntityCollection(new[] { step });
                    }
                    return new EntityCollection();
                }
            };

            var tool = new GetPluginsTool(org);
            var result = await tool.get_plugins(entity_name: "pll_family_event", max_records: 10);

            Assert.IsFalse(result.IsError ?? false);
            var stepFetch = org.CapturedFetchXml.Find(f => f.Contains("sdkmessageprocessingstep", StringComparison.Ordinal));
            Assert.IsNotNull(stepFetch, "Expected sdkmessageprocessingstep FetchXML query.");
            StringAssert.Contains(stepFetch, "name='sdkmessagefilter' from='sdkmessagefilterid' to='sdkmessagefilterid' link-type='inner'");
            StringAssert.Contains(stepFetch, "attribute='primaryobjecttypecode' operator='eq' value='10786'");
        }
    }
}
