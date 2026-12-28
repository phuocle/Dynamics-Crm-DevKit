using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Linq;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageCommand
{
    [TestClass]
    public class LiveMcpSuite5RegressionTests
    {
        private sealed class MissingColumnOrgService : IOrganizationService
        {
            private readonly Guid _orgId = Guid.NewGuid();
            public int RetrieveCount { get; private set; }

            public Guid Create(Entity entity) => Guid.NewGuid();
            public void Update(Entity entity) { }
            public void Delete(string entityName, Guid id) { }
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
            public EntityCollection RetrieveMultiple(QueryBase query) => new();

            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
            {
                RetrieveCount++;
                if (columnSet.Columns.Contains("enableredirectiontomodernsettings", StringComparer.OrdinalIgnoreCase))
                {
                    throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault
                    {
                        ErrorCode = unchecked((int)0x80041103),
                        Message = "'Organization' entity doesn't contain attribute with Name = 'enableredirectiontomodernsettings'"
                    });
                }

                return new Entity("organization", _orgId)
                {
                    ["orgdborgsettings"] = "<OrgSettings></OrgSettings>"
                };
            }

            public OrganizationResponse Execute(OrganizationRequest request)
            {
                if (request is WhoAmIRequest)
                {
                    var resp = new WhoAmIResponse();
                    resp.Results["OrganizationId"] = _orgId;
                    return resp;
                }
                if (request is RetrieveEntityRequest)
                {
                    var meta = new EntityMetadata { LogicalName = "organization" };
                    var attr = new StringAttributeMetadata { LogicalName = "orgdborgsettings" };
                    typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, new AttributeMetadata[] { attr });
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = meta;
                    return resp;
                }
                return new OrganizationResponse();
            }
        }

        [TestMethod]
        public async Task OrganizationSettings_List_RecoversWhenVersionSpecificOrganizationColumnIsMissing()
        {
            var org = new MissingColumnOrgService();
            var conn = new ConnectionBundle("live-test", null, false, null, org, null, null, null, null);

            var result = await OrganizationSettings.RunAsync(conn, "list", null, null, false, null, CancellationToken.None, null);

            Assert.IsFalse(result.IsError ?? false, "env_setting list should filter missing organization attributes via metadata instead of failing with 0x80041103.");
            Assert.AreEqual(2, org.RetrieveCount);
        }
    }
}
