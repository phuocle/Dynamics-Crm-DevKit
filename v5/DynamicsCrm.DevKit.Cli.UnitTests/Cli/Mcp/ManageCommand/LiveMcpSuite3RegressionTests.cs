using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.ServiceModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageCommand
{
    [TestClass]
    public class LiveMcpSuite3RegressionTests
    {
        private sealed class DelegateOrgService : IOrganizationService
        {
            public Func<Entity, Guid>? OnCreate { get; set; }
            public Func<string, Guid, ColumnSet, Entity>? OnRetrieve { get; set; }
            public Action<Entity>? OnUpdate { get; set; }
            public Action<string, Guid>? OnDelete { get; set; }
            public Func<OrganizationRequest, OrganizationResponse>? OnExecute { get; set; }
            public Func<QueryBase, EntityCollection>? OnRetrieveMultiple { get; set; }

            public Guid Create(Entity entity) => OnCreate != null ? OnCreate(entity) : Guid.NewGuid();
            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => OnRetrieve != null ? OnRetrieve(entityName, id, columnSet) : new Entity(entityName, id);
            public void Update(Entity entity) => OnUpdate?.Invoke(entity);
            public void Delete(string entityName, Guid id) => OnDelete?.Invoke(entityName, id);
            public OrganizationResponse Execute(OrganizationRequest request) => OnExecute != null ? OnExecute(request) : new OrganizationResponse();
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
            public EntityCollection RetrieveMultiple(QueryBase query) => OnRetrieveMultiple != null ? OnRetrieveMultiple(query) : new EntityCollection();
        }

        private static RetrieveEntityResponse BuildConnectionsEnabledMetadata(string logicalName)
        {
            var meta = new EntityMetadata { LogicalName = logicalName, IsConnectionsEnabled = new BooleanManagedProperty(true) };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(meta, "name");
            var resp = new RetrieveEntityResponse();
            resp.Results["EntityMetadata"] = meta;
            return resp;
        }

        [TestMethod]
        public async Task Connection_Create_AllowsRoleWithNoneAllRecordTypesSentinel()
        {
            var roleId = Guid.NewGuid();
            var rec1Id = Guid.NewGuid();
            var rec2Id = Guid.NewGuid();
            var createdConnId = Guid.NewGuid();

            var org = new DelegateOrgService
            {
                OnExecute = req => req is RetrieveEntityRequest rer
                    ? BuildConnectionsEnabledMetadata(rer.LogicalName)
                    : new OrganizationResponse(),
                OnRetrieve = (entity, id, _) => entity switch
                {
                    "connectionrole" when id == roleId => new Entity("connectionrole", roleId)
                    {
                        ["name"] = "Event Host",
                        ["statecode"] = new OptionSetValue(0)
                    },
                    "account" when id == rec1Id => new Entity("account", rec1Id) { ["name"] = "Branch 1" },
                    "contact" when id == rec2Id => new Entity("contact", rec2Id) { ["name"] = "Minh Anh" },
                    _ => new Entity(entity, id)
                },
                OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "connectionroleobjecttypecode"
                    ? new EntityCollection(new[]
                    {
                        new Entity("connectionroleobjecttypecode", Guid.NewGuid())
                        {
                            ["connectionroleid"] = new EntityReference("connectionrole", roleId),
                            ["associatedobjecttypecode"] = "none"
                        }
                    })
                    : new EntityCollection(),
                OnCreate = e => e.LogicalName == "connection" ? createdConnId : Guid.NewGuid()
            };

            var conn = new ConnectionBundle("live-test", null, false, null, org, null, null, null, null);
            var payload = McpPayload.From(JsonNode.Parse($$"""
                {
                  "record1_entity": "account",
                  "record1_id": "{{rec1Id:D}}",
                  "record2_entity": "contact",
                  "record2_id": "{{rec2Id:D}}",
                  "record2_role_id": "{{roleId:D}}"
                }
                """)!.AsObject());

            var result = await ConnectionOperations.RunAsync(conn, "create", null, null, payload, null, CancellationToken.None);
            Assert.IsFalse(result.IsError ?? false, "Role with 'none' (All Record Types) sentinel should allow creating connection for 'contact'.");
        }

        [TestMethod]
        public async Task ConnectionRole_Update_IgnoresAutoDeletedNoneSentinelWhenAddingSpecificObjectTypes()
        {
            var roleId = Guid.NewGuid();
            var noneRowId = Guid.NewGuid();

            var org = new DelegateOrgService
            {
                OnRetrieve = (entity, id, _) => new Entity("connectionrole", roleId)
                {
                    ["name"] = "Event Host",
                    ["category"] = new OptionSetValue(1),
                    ["ismanaged"] = false,
                    ["statecode"] = new OptionSetValue(0)
                },
                OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "connectionroleobjecttypecode"
                    ? new EntityCollection(new[]
                    {
                        new Entity("connectionroleobjecttypecode", noneRowId)
                        {
                            ["connectionroleid"] = new EntityReference("connectionrole", roleId),
                            ["associatedobjecttypecode"] = "none"
                        }
                    })
                    : new EntityCollection(),
                OnDelete = (entity, id) =>
                {
                    if (entity == "connectionroleobjecttypecode" && id == noneRowId)
                        throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) });
                }
            };

            var conn = new ConnectionBundle("live-test", null, false, null, org, null, null, null, null);
            var payload = McpPayload.From(JsonNode.Parse("""{"object_types":["contact"]}""")!.AsObject());

            var result = await ConnectionRoleOperations.RunAsync(conn, "update", roleId.ToString("D"), payload, null, CancellationToken.None);
            Assert.IsFalse(result.IsError ?? false, "Updating an All-Record-Types role to specific object_types should tolerate Dataverse auto-deleting the 'none' sentinel.");
        }
    }
}
