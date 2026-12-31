using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageCommand
{
    [TestClass]
    public class RibbonTempSolutionCleanupTests
    {
        private sealed class FakeRibbonOrgService : IOrganizationService
        {
            public Guid TempSolutionId { get; } = Guid.NewGuid();
            public Guid TempPublisherId { get; } = Guid.NewGuid();
            public bool TempSolutionExists { get; set; }
            public bool TempPublisherExists { get; set; }
            public List<(string Entity, Guid Id)> Deleted { get; } = new();
            public bool Imported { get; private set; }

            public Guid Create(Entity entity) => Guid.NewGuid();
            public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => new Entity(entityName, id);
            public void Update(Entity entity) { }
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }

            public void Delete(string entityName, Guid id)
            {
                Deleted.Add((entityName, id));
                if (entityName == "solution" && id == TempSolutionId)
                    TempSolutionExists = false;
                if (entityName == "publisher" && id == TempPublisherId)
                    TempPublisherExists = false;
            }

            public OrganizationResponse Execute(OrganizationRequest request)
            {
                if (request is ImportSolutionRequest)
                {
                    Imported = true;
                    TempSolutionExists = true;
                    return new ImportSolutionResponse();
                }
                if (request is PublishAllXmlRequest)
                    return new PublishAllXmlResponse();
                return new OrganizationResponse();
            }

            public EntityCollection RetrieveMultiple(QueryBase query)
            {
                if (query is FetchExpression fe && fe.Query.Contains("devkit_ribbon", StringComparison.OrdinalIgnoreCase))
                {
                    return TempSolutionExists
                        ? new EntityCollection(new[] { new Entity("solution", TempSolutionId) })
                        : new EntityCollection();
                }

                if (query is FetchExpression fePub && fePub.Query.Contains("entity name='publisher'", StringComparison.OrdinalIgnoreCase))
                {
                    return TempPublisherExists
                        ? new EntityCollection(new[] { new Entity("publisher", TempPublisherId) })
                        : new EntityCollection();
                }

                if (query is QueryExpression qe && qe.EntityName == "ribbondiffs")
                {
                    return new EntityCollection(new[]
                    {
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["entity"] = "account",
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<CustomAction Id=\"pll.existing.btn\" Location=\"Mscrm.Form.account.MainTab.Collaborate.Controls._children\" Sequence=\"10\"><CommandUIDefinition><Button Id=\"pll.existing.btn\" Command=\"pll.existing.cmd\" LabelText=\"Existing\" /></CommandUIDefinition></CustomAction>"
                        }
                    });
                }

                return new EntityCollection();
            }
        }

        [TestMethod]
        public void RibbonSolutionFetcher_WhenDevKitRibbonSolutionMissing_ReadsExistingUnmanagedRibbonLayer()
        {
            var org = new FakeRibbonOrgService { TempSolutionExists = false };
            var fetcher = new RibbonSolutionFetcher(org, new McpExecutionContext(false));

            var xml = fetcher.FetchExistingRibbonDiffXml("account");

            var doc = XDocument.Parse(xml);
            Assert.AreEqual("RibbonDiffXml", doc.Root?.Name.LocalName);
            StringAssert.Contains(xml, "pll.existing.btn", "When DEVKIT_RIBBON is deleted after import, subsequent fetches must read unmanaged ribbondiffs instead of returning empty XML.");
        }

        [TestMethod]
        public void RibbonMutateActions_CleanupTempRibbonSolution_DeletesDevKitRibbonSolutionAndPublisher()
        {
            var org = new FakeRibbonOrgService { TempSolutionExists = true, TempPublisherExists = true };
            var tool = new ManageRibbonTool(org, new McpDryRunOptions(), new McpExecutionContext(false));

            tool.CleanupTempRibbonSolution();

            Assert.IsFalse(org.TempSolutionExists);
            Assert.IsFalse(org.TempPublisherExists);
            Assert.AreEqual(2, org.Deleted.Count);
            Assert.AreEqual(("solution", org.TempSolutionId), org.Deleted[0]);
            Assert.AreEqual(("publisher", org.TempPublisherId), org.Deleted[1]);
        }
    }
}
