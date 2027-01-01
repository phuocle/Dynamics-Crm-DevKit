#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.App;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SiteMap;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageApp
{
    [TestClass]
    public sealed class ManageAppPagesAndBpfTests_Step7B
    {
        // =====================================================================
        // L300.1 — SiteMap <Privilege> rules (add_privilege / remove_privilege)
        // =====================================================================

        [TestMethod]
        public void L300_1_AddThenRemovePrivilege_RestoresExactXmlAndPreservesSiblingsAndExtensions()
        {
            const string originalXml = """
                <SiteMap xmlns="urn:crm:sitemap:custom">
                  <Area Id="A1">
                    <Titles>
                      <Title LCID="1033" Title="Sales" />
                    </Titles>
                    <Group Id="G1">
                      <Titles>
                        <Title LCID="1033" Title="Customers" />
                      </Titles>
                      <SubArea Id="sa_account" Entity="account">
                        <Titles>
                          <Title LCID="1033" Title="Accounts" />
                        </Titles>
                        <Privilege Entity="contact" Privilege="Write" />
                        <CustomExtension attr="keep-me" />
                      </SubArea>
                      <SubArea Id="sa_contact" Entity="contact" />
                    </Group>
                  </Area>
                </SiteMap>
                """;

            var doc = XDocument.Parse(originalXml);
            var beforeNormalized = doc.ToString(SaveOptions.None);

            var addOps = ParseOps("""
                [
                  { "action": "add_privilege", "subarea_id": "sa_account", "entity": "account", "privilege": "appendto" }
                ]
                """);
            var addResult = AppNavigationOperationsHelper.ApplyOperations(doc, addOps, 1033);
            Assert.AreEqual(1, addResult.ChangedOperations);

            var ns = doc.Root!.Name.Namespace;
            var saAccount = doc.Descendants(ns + "SubArea").Single(e => e.Attribute("Id")?.Value == "sa_account");
            var privileges = saAccount.Elements(ns + "Privilege").ToList();
            Assert.AreEqual(2, privileges.Count);
            Assert.AreEqual("contact", privileges[0].Attribute("Entity")?.Value);
            Assert.AreEqual("Write", privileges[0].Attribute("Privilege")?.Value);
            Assert.AreEqual("account", privileges[1].Attribute("Entity")?.Value);
            Assert.AreEqual("AppendTo", privileges[1].Attribute("Privilege")?.Value);
            Assert.AreEqual("keep-me", saAccount.Element(ns + "CustomExtension")?.Attribute("attr")?.Value);
            Assert.IsNotNull(doc.Descendants(ns + "SubArea").SingleOrDefault(e => e.Attribute("Id")?.Value == "sa_contact"));

            var removeOps = ParseOps("""
                [
                  { "action": "remove_privilege", "subarea_id": "sa_account", "entity": "account", "privilege": "AppendTo" }
                ]
                """);
            var removeResult = AppNavigationOperationsHelper.ApplyOperations(doc, removeOps, 1033);
            Assert.AreEqual(1, removeResult.ChangedOperations);
            Assert.AreEqual(beforeNormalized, doc.ToString(SaveOptions.None));
        }

        [TestMethod]
        public async Task L300_1_InvalidOrDuplicatePrivilege_BlockedWithZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var appId = Guid.NewGuid();
            var appUniqueId = Guid.NewGuid();
            var siteMapId = Guid.NewGuid();
            var writeCount = 0;

            const string siteMapXml = """
                <SiteMap>
                  <Area Id="A1">
                    <Titles><Title LCID="1033" Title="Sales" /></Titles>
                    <Group Id="G1">
                      <Titles><Title LCID="1033" Title="Main" /></Titles>
                      <SubArea Id="sa_account" Entity="account">
                        <Privilege Entity="account" Privilege="Read" />
                      </SubArea>
                    </Group>
                  </Area>
                </SiteMap>
                """;

            ConfigureAppNavigationFake(fake, appId, appUniqueId, siteMapId, siteMapXml, () => writeCount++);

            var tool = new ManageAppTool(fake.Client, new McpDryRunOptions { DryRun = false }, CreateContext());

            // 1. Unknown privilege -> blocked, 0 writes
            var invalidRes = await tool.manage_app(null!, action: "update_navigation", app: appId.ToString("D"),
                operations: """[{"action":"add_privilege","subarea_id":"sa_account","entity":"account","privilege":"SuperAdmin"}]""");
            Assert.IsTrue(invalidRes.IsError == true);
            Assert.AreEqual(0, writeCount);

            // 2. Empty entity -> blocked, 0 writes
            var emptyEntityRes = await tool.manage_app(null!, action: "update_navigation", app: appId.ToString("D"),
                operations: """[{"action":"add_privilege","subarea_id":"sa_account","entity":"","privilege":"Read"}]""");
            Assert.IsTrue(emptyEntityRes.IsError == true);
            Assert.AreEqual(0, writeCount);

            // 3. Duplicate (Entity, Privilege) -> blocked, 0 writes
            var dupRes = await tool.manage_app(null!, action: "update_navigation", app: appId.ToString("D"),
                operations: """[{"action":"add_privilege","subarea_id":"sa_account","entity":"account","privilege":"read"}]""");
            Assert.IsTrue(dupRes.IsError == true);
            Assert.AreEqual(0, writeCount);

            // 4. Missing SubArea ID -> blocked, 0 writes
            var missingRes = await tool.manage_app(null!, action: "update_navigation", app: appId.ToString("D"),
                operations: """[{"action":"add_privilege","subarea_id":"sa_missing","entity":"account","privilege":"Write"}]""");
            Assert.IsTrue(missingRes.IsError == true);
            Assert.AreEqual(0, writeCount);
        }

        // =====================================================================
        // L300.2 — rename_area / update_area and rename_group / update_group
        // =====================================================================

        [TestMethod]
        public void L300_2_RenameArea_A1_LCID1066_Preserves1033AndGroupSubAreaOrder()
        {
            var doc = XDocument.Parse("""
                <SiteMap>
                  <Area Id="A1" ShowGroups="true">
                    <Titles>
                      <Title LCID="1033" Title="Sales" />
                    </Titles>
                    <Group Id="G1">
                      <Titles><Title LCID="1033" Title="Customers" /></Titles>
                      <SubArea Id="sa_account" Entity="account" />
                      <SubArea Id="sa_contact" Entity="contact" />
                    </Group>
                    <Group Id="G2">
                      <Titles><Title LCID="1033" Title="Pipeline" /></Titles>
                      <SubArea Id="sa_opportunity" Entity="opportunity" />
                    </Group>
                  </Area>
                </SiteMap>
                """);

            var ops = ParseOps("""
                [
                  { "action": "rename_area", "area": "A1", "LCID": 1066, "label": "Bán hàng" }
                ]
                """);

            var result = AppNavigationOperationsHelper.ApplyOperations(doc, ops, 1033);
            Assert.AreEqual(1, result.ChangedOperations);

            var area = doc.Root!.Element("Area")!;
            var titles = area.Element("Titles")!.Elements("Title").ToList();
            Assert.AreEqual(2, titles.Count);
            Assert.AreEqual("1033", titles[0].Attribute("LCID")?.Value);
            Assert.AreEqual("Sales", titles[0].Attribute("Title")?.Value);
            Assert.AreEqual("1066", titles[1].Attribute("LCID")?.Value);
            Assert.AreEqual("Bán hàng", titles[1].Attribute("Title")?.Value);

            var groups = area.Elements("Group").Select(g => g.Attribute("Id")?.Value).ToList();
            CollectionAssert.AreEqual(new[] { "G1", "G2" }, groups);

            var g1SubAreas = area.Elements("Group").First().Elements("SubArea").Select(s => s.Attribute("Id")?.Value).ToList();
            CollectionAssert.AreEqual(new[] { "sa_account", "sa_contact" }, g1SubAreas);

            var g2SubAreas = area.Elements("Group").Last().Elements("SubArea").Select(s => s.Attribute("Id")?.Value).ToList();
            CollectionAssert.AreEqual(new[] { "sa_opportunity" }, g2SubAreas);
        }

        [TestMethod]
        public void L300_2_UpdateGroup_LocalizedTitleDescriptionAndIsProfile_AndMissingDuplicateBlocked()
        {
            var doc = XDocument.Parse("""
                <SiteMap>
                  <Area Id="A1">
                    <Titles><Title LCID="1033" Title="Sales" /></Titles>
                    <Group Id="G1" IsProfile="false">
                      <Titles><Title LCID="1033" Title="Customers" /></Titles>
                      <SubArea Id="sa_1" Entity="account" />
                      <SubArea Id="sa_2" Entity="contact" />
                    </Group>
                  </Area>
                </SiteMap>
                """);

            var ops = ParseOps("""
                [
                  {
                    "action": "update_group",
                    "group_id": "G1",
                    "title": "Khách hàng",
                    "lcid": 1066,
                    "description": "Nhóm khách hàng",
                    "description_lcid": 1066,
                    "is_profile": true
                  }
                ]
                """);

            var result = AppNavigationOperationsHelper.ApplyOperations(doc, ops, 1033);
            Assert.AreEqual(1, result.ChangedOperations);

            var group = doc.Descendants("Group").Single();
            Assert.AreEqual("true", group.Attribute("IsProfile")?.Value);
            var titles = group.Element("Titles")!.Elements("Title").ToDictionary(t => (int)t.Attribute("LCID")!, t => t.Attribute("Title")!.Value);
            Assert.AreEqual("Customers", titles[1033]);
            Assert.AreEqual("Khách hàng", titles[1066]);

            var desc = group.Element("Descriptions")!.Elements("Description").Single();
            Assert.AreEqual("1066", desc.Attribute("LCID")?.Value);
            Assert.AreEqual("Nhóm khách hàng", desc.Attribute("Description")?.Value);

            CollectionAssert.AreEqual(new[] { "sa_1", "sa_2" },
                group.Elements("SubArea").Select(s => s.Attribute("Id")?.Value).ToList());

            // Missing ID throws
            Assert.ThrowsExactly<AppNavigationOperationException>(() =>
                AppNavigationOperationsHelper.ApplyOperations(doc, ParseOps("""[{"action":"rename_area","area_id":"MISSING","title":"X"}]"""), 1033));

            // Duplicate Area ID throws
            var dupDoc = XDocument.Parse("""<SiteMap><Area Id="A1" /><Area Id="A1" /></SiteMap>""");
            Assert.ThrowsExactly<AppNavigationOperationException>(() =>
                AppNavigationOperationsHelper.ApplyOperations(dupDoc, ParseOps("""[{"action":"rename_area","area_id":"A1","title":"X"}]"""), 1033));
        }

        [TestMethod]
        public async Task L300_2_UpdateNavigation_DryRun_PerformsZeroWrites()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var appId = Guid.NewGuid();
            var appUniqueId = Guid.NewGuid();
            var siteMapId = Guid.NewGuid();
            var writeCount = 0;

            const string siteMapXml = """
                <SiteMap>
                  <Area Id="A1">
                    <Titles><Title LCID="1033" Title="Sales" /></Titles>
                    <Group Id="G1">
                      <Titles><Title LCID="1033" Title="Main" /></Titles>
                      <SubArea Id="sa_account" Entity="account" />
                    </Group>
                  </Area>
                </SiteMap>
                """;

            ConfigureAppNavigationFake(fake, appId, appUniqueId, siteMapId, siteMapXml, () => writeCount++);

            var tool = new ManageAppTool(fake.Client, new McpDryRunOptions { DryRun = true }, CreateContext());
            var res = await tool.manage_app(null!, action: "update_navigation", app: appId.ToString("D"),
                operations: """[{"action":"rename_area","area_id":"A1","lcid":1066,"label":"Bán hàng"}]""");

            Assert.IsFalse(res.IsError == true);
            Assert.AreEqual("not_executed", res.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(0, writeCount);
        }

        // =====================================================================
        // L301.1 — resource='sitemap' list, detail, update (with guards)
        // =====================================================================

        [TestMethod]
        public async Task L301_1_SiteMapListAndDetail_ReadOnlyZeroWrites()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var appAwareId = Guid.NewGuid();
            var standaloneId = Guid.NewGuid();
            var writeCount = 0;

            const string xml = """
                <SiteMap>
                  <Area Id="A1">
                    <Titles>
                      <Title LCID="1033" Title="Sales" />
                      <Title LCID="1066" Title="Bán hàng" />
                    </Titles>
                    <Group Id="G1">
                      <Titles><Title LCID="1033" Title="Customers" /></Titles>
                      <SubArea Id="sa_account" Entity="account">
                        <Privilege Entity="account" Privilege="Read" />
                      </SubArea>
                    </Group>
                  </Area>
                </SiteMap>
                """;

            var rows = new List<Entity>
            {
                new("sitemap", appAwareId)
                {
                    ["sitemapname"] = "Sales Hub SiteMap",
                    ["sitemapnameunique"] = "SalesHubSiteMap",
                    ["isappaware"] = true,
                    ["ismanaged"] = false,
                    ["sitemapxml"] = xml
                },
                new("sitemap", standaloneId)
                {
                    ["sitemapname"] = "Legacy SiteMap",
                    ["sitemapnameunique"] = "SiteMap",
                    ["isappaware"] = false,
                    ["ismanaged"] = true,
                    ["sitemapxml"] = "<SiteMap />"
                }
            };

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "sitemap")
                {
                    var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "sitemapid");
                    if (idCond != null && idCond.Values.Count > 0 && idCond.Values[0] is Guid targetId)
                        return new EntityCollection(rows.Where(r => r.Id == targetId).ToList());
                    return new EntityCollection(rows);
                }
                return new EntityCollection();
            };
            fake.OnUpdate = _ => writeCount++;
            fake.OnCreate = _ => { writeCount++; return Guid.NewGuid(); };
            fake.OnDelete = (_, _) => writeCount++;
            fake.OnExecute = req =>
            {
                if (req is RetrieveUnpublishedMultipleRequest)
                    return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                writeCount++;
                return new OrganizationResponse();
            };

            var bundle = CreateBundle(fake);

            // List
            var listRes = await SiteMapOperations.RunAsync(bundle, "list", null, null, McpPayload.From(null), null, CancellationToken.None, null);
            Assert.IsFalse(listRes.IsError == true);
            Assert.AreEqual(2, listRes.StructuredContent!.Value.GetProperty("totalCount").GetInt32());
            var sitemaps = listRes.StructuredContent.Value.GetProperty("sitemaps");
            Assert.AreEqual("app_aware", sitemaps[0].GetProperty("kind").GetString());
            Assert.AreEqual("standalone", sitemaps[1].GetProperty("kind").GetString());
            Assert.AreEqual(0, writeCount);

            // Detail without XML
            var detailNoXml = await SiteMapOperations.RunAsync(bundle, "detail", appAwareId.ToString("D"), null,
                McpPayload.From(new JsonObject { ["include_xml"] = false }), null, CancellationToken.None, null);
            Assert.IsFalse(detailNoXml.IsError == true);
            Assert.AreEqual("SalesHubSiteMap", detailNoXml.StructuredContent!.Value.GetProperty("uniqueName").GetString());
            Assert.IsTrue(!detailNoXml.StructuredContent.Value.TryGetProperty("sitemapXml", out var xmlProp) || xmlProp.ValueKind == JsonValueKind.Null);
            Assert.AreEqual(1, detailNoXml.StructuredContent.Value.GetProperty("areas").GetArrayLength());
            Assert.AreEqual(0, writeCount);

            // Detail with XML
            var detailWithXml = await SiteMapOperations.RunAsync(bundle, "detail", appAwareId.ToString("D"), null,
                McpPayload.From(new JsonObject { ["include_xml"] = true }), null, CancellationToken.None, null);
            Assert.IsFalse(detailWithXml.IsError == true);
            StringAssert.Contains(detailWithXml.StructuredContent!.Value.GetProperty("sitemapXml").GetString(), "sa_account");
            Assert.AreEqual(0, writeCount);
        }

        [TestMethod]
        public async Task L301_1_SiteMapUpdate_AppSpecificAndConfirmedStandaloneSucceed_PreservesExtensionNodes()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var siteMapId = Guid.NewGuid();
            var standaloneId = Guid.NewGuid();
            string? capturedXml = null;
            var updateCount = 0;

            const string initialXml = """
                <SiteMap>
                  <Area Id="A1">
                    <Titles><Title LCID="1033" Title="Sales" /></Titles>
                    <Group Id="G1">
                      <Titles><Title LCID="1033" Title="Main" /></Titles>
                      <SubArea Id="sa_account" Entity="account">
                        <CustomExtension flag="preserved" />
                      </SubArea>
                    </Group>
                  </Area>
                </SiteMap>
                """;

            var appSpecificRow = new Entity("sitemap", siteMapId)
            {
                ["sitemapname"] = "Sales App SiteMap",
                ["sitemapnameunique"] = "all_SalesAppSiteMap",
                ["isappaware"] = true,
                ["ismanaged"] = false,
                ["sitemapxml"] = initialXml
            };
            var standaloneRow = new Entity("sitemap", standaloneId)
            {
                ["sitemapname"] = "Custom Standalone SiteMap",
                ["sitemapnameunique"] = "all_StandaloneSiteMap",
                ["isappaware"] = false,
                ["ismanaged"] = false,
                ["sitemapxml"] = initialXml
            };

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "sitemap")
                {
                    var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "sitemapid");
                    if (idCond != null && idCond.Values.Count > 0 && idCond.Values[0] is Guid targetId)
                    {
                        if (targetId == siteMapId) return new EntityCollection([appSpecificRow]);
                        if (targetId == standaloneId) return new EntityCollection([standaloneRow]);
                    }
                }
                return new EntityCollection();
            };
            fake.OnUpdate = entity =>
            {
                updateCount++;
                capturedXml = entity.GetAttributeValue<string>("sitemapxml");
            };
            fake.OnExecute = req =>
            {
                if (req is RetrieveUnpublishedMultipleRequest)
                    return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                if (req is PublishXmlRequest)
                    return new PublishXmlResponse();
                return new OrganizationResponse();
            };

            var tempDir = Path.Combine(Path.GetTempPath(), "devkit-step7b-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var bundle = CreateBundle(fake);

                // 1. App-specific SiteMap update succeeds directly & preserves extension node
                var updatePayload = McpPayload.From(new JsonObject
                {
                    ["operations"] = """
                        [
                          { "action": "rename_area", "area_id": "A1", "lcid": 1066, "label": "Bán hàng" },
                          { "action": "add_privilege", "subarea_id": "sa_account", "entity": "account", "privilege": "Read" }
                        ]
                        """
                });

                var res = await SiteMapOperations.RunAsync(bundle, "update", siteMapId.ToString("D"), null, updatePayload,
                    () => Task.FromResult(tempDir), CancellationToken.None, null);
                Assert.IsFalse(res.IsError == true);
                Assert.AreEqual(1, updateCount);
                Assert.IsNotNull(capturedXml);
                StringAssert.Contains(capturedXml!, "Bán hàng");
                StringAssert.Contains(capturedXml!, "Title=\"Sales\"");
                StringAssert.Contains(capturedXml!, "Privilege=\"Read\"");
                StringAssert.Contains(capturedXml!, "CustomExtension flag=\"preserved\"");
                var backupPath = res.StructuredContent!.Value.GetProperty("backupPath").GetString();
                Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
                Assert.IsTrue(File.Exists(backupPath));

                // 2. Standalone SiteMap (isappaware=false) with confirm_default_sitemap=true succeeds
                var standalonePayload = McpPayload.From(new JsonObject
                {
                    ["confirm_default_sitemap"] = true,
                    ["operations"] = """[{"action":"rename_area","area_id":"A1","lcid":1066,"label":"Bán hàng"}]"""
                });
                var res2 = await SiteMapOperations.RunAsync(bundle, "update", standaloneId.ToString("D"), null, standalonePayload,
                    () => Task.FromResult(tempDir), CancellationToken.None, null);
                Assert.IsFalse(res2.IsError == true);
                Assert.AreEqual(2, updateCount);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        }

        [TestMethod]
        public async Task L301_1_SiteMapUpdate_BlocksManaged_SuspectedOrgDefault_UnsafeXml_AndDryRunWithZeroWrites()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var managedId = Guid.NewGuid();
            var suspectedDefaultId = Guid.NewGuid();
            var appSpecificId = Guid.NewGuid();
            var writeCount = 0;

            const string validXml = """
                <SiteMap>
                  <Area Id="A1">
                    <Titles><Title LCID="1033" Title="Sales" /></Titles>
                    <Group Id="G1">
                      <Titles><Title LCID="1033" Title="Main" /></Titles>
                      <SubArea Id="sa_account" Entity="account" />
                    </Group>
                  </Area>
                </SiteMap>
                """;

            var rows = new Dictionary<Guid, Entity>
            {
                [managedId] = new("sitemap", managedId)
                {
                    ["sitemapname"] = "Managed SiteMap",
                    ["sitemapnameunique"] = "msdyn_ManagedSiteMap",
                    ["isappaware"] = true,
                    ["ismanaged"] = true,
                    ["sitemapxml"] = validXml
                },
                [suspectedDefaultId] = new("sitemap", suspectedDefaultId)
                {
                    ["sitemapname"] = "Org SiteMap",
                    ["sitemapnameunique"] = "CustomNamedDefaultCandidate",
                    ["isappaware"] = false,
                    ["ismanaged"] = false,
                    ["sitemapxml"] = validXml
                },
                [appSpecificId] = new("sitemap", appSpecificId)
                {
                    ["sitemapname"] = "App SiteMap",
                    ["sitemapnameunique"] = "all_AppSiteMap",
                    ["isappaware"] = true,
                    ["ismanaged"] = false,
                    ["sitemapxml"] = validXml
                }
            };

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "sitemap")
                {
                    var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "sitemapid");
                    if (idCond != null && idCond.Values.Count > 0 && idCond.Values[0] is Guid targetId && rows.TryGetValue(targetId, out var row))
                        return new EntityCollection([row]);
                }
                return new EntityCollection();
            };
            fake.OnUpdate = _ => writeCount++;
            fake.OnCreate = _ => { writeCount++; return Guid.NewGuid(); };
            fake.OnDelete = (_, _) => writeCount++;
            fake.OnExecute = req =>
            {
                if (req is RetrieveUnpublishedMultipleRequest)
                    return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                writeCount++;
                return new OrganizationResponse();
            };

            var bundle = CreateBundle(fake);

            // 1. Managed SiteMap -> blocked, 0 writes
            var managedRes = await SiteMapOperations.RunAsync(bundle, "update", managedId.ToString("D"), null,
                McpPayload.From(new JsonObject { ["operations"] = """[{"action":"rename_area","area_id":"A1","label":"X"}]""" }),
                null, CancellationToken.None, null);
            Assert.IsTrue(managedRes.IsError == true);
            Assert.AreEqual(0, writeCount);

            // 2. Suspected org default (isappaware=false without confirm_default_sitemap=true) -> blocked, 0 writes
            var defaultRes = await SiteMapOperations.RunAsync(bundle, "update", suspectedDefaultId.ToString("D"), null,
                McpPayload.From(new JsonObject { ["operations"] = """[{"action":"rename_area","area_id":"A1","label":"X"}]""" }),
                null, CancellationToken.None, null);
            Assert.IsTrue(defaultRes.IsError == true);
            Assert.AreEqual(0, writeCount);

            // 3. DTD / XXE payload -> blocked, 0 writes
            var xxeRes = await SiteMapOperations.RunAsync(bundle, "update", appSpecificId.ToString("D"), null,
                McpPayload.From(new JsonObject { ["sitemap_xml"] = "<!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><SiteMap />" }),
                null, CancellationToken.None, null);
            Assert.IsTrue(xxeRes.IsError == true);
            Assert.AreEqual(0, writeCount);

            // 4. Dry-run -> not_executed, 0 writes
            var dryRunRes = await SiteMapOperations.RunAsync(bundle, "update", appSpecificId.ToString("D"), null,
                McpPayload.From(new JsonObject
                {
                    ["dry_run"] = true,
                    ["operations"] = """[{"action":"rename_area","area_id":"A1","lcid":1066,"label":"Bán hàng"}]"""
                }),
                null, CancellationToken.None, null);
            Assert.IsFalse(dryRunRes.IsError == true);
            Assert.AreEqual("not_executed", dryRunRes.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(0, writeCount);
        }

        // =====================================================================
        // L301.2 — Block webresource_ids (type 61) on add_components + dedup + update_navigation webresource
        // =====================================================================

        [TestMethod]
        public async Task L301_2_AddComponents_BlocksWebResourceIdsAndType61_WithZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var writeCount = 0;

            fake.OnRetrieveMultiple = _ => new EntityCollection();
            fake.OnUpdate = _ => writeCount++;
            fake.OnCreate = _ => { writeCount++; return Guid.NewGuid(); };
            fake.OnDelete = (_, _) => writeCount++;
            fake.OnExecute = _ => { writeCount++; return new OrganizationResponse(); };

            var tool = new ManageAppTool(fake.Client, new McpDryRunOptions { DryRun = false }, CreateContext());

            // 1. webresource_ids passed -> blocked, 0 writes
            var resByIds = await tool.manage_app(null!,
                action: "add_components",
                app: Guid.NewGuid().ToString("D"),
                webresource_ids: ["new_page.html"]);
            Assert.IsTrue(resByIds.IsError == true);
            Assert.AreEqual(0, writeCount);
            StringAssert.Contains(resByIds.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString(), "blocked_unsupported_component");

            // 2. component_types contains 61 -> blocked, 0 writes
            var resByType = await tool.manage_app(null!,
                action: "add_components",
                app: Guid.NewGuid().ToString("D"),
                component_types: [61]);
            Assert.IsTrue(resByType.IsError == true);
            Assert.AreEqual(0, writeCount);
        }

        [TestMethod]
        public async Task L301_2_AddComponents_RepeatedCall_PreventsDuplicatesWithZeroAddRequests()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var appId = Guid.NewGuid();
            var appUniqueId = Guid.NewGuid();
            var pageId = Guid.NewGuid();
            var addRequests = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "appmodule" => new EntityCollection([new Entity("appmodule", appId)
                        {
                            ["appmoduleidunique"] = appUniqueId,
                            ["name"] = "Sales Hub",
                            ["uniquename"] = "SalesHub"
                        }]),
                        "canvasapp" => new EntityCollection([new Entity("canvasapp", pageId) { ["name"] = "cnt_orderwizard" }]),
                        "appmodulecomponent" => new EntityCollection([new Entity("appmodulecomponent", Guid.NewGuid())
                        {
                            ["componenttype"] = new OptionSetValue(300),
                            ["objectid"] = pageId
                        }]),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is AddAppComponentsRequest)
                {
                    addRequests++;
                    return new AddAppComponentsResponse();
                }
                return new OrganizationResponse();
            };

            var tool = new ManageAppTool(fake.Client, new McpDryRunOptions { DryRun = false }, CreateContext());
            var res = await tool.manage_app(null!,
                action: "add_components",
                app: appId.ToString("D"),
                page_ids: ["cnt_orderwizard"]);

            Assert.IsFalse(res.IsError == true);
            Assert.AreEqual("no_changes", res.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(0, addRequests);
        }

        [TestMethod]
        public async Task L301_2_UpdateNavigation_WithWebResource_StillWorks()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var appId = Guid.NewGuid();
            var appUniqueId = Guid.NewGuid();
            var siteMapId = Guid.NewGuid();
            var webResourceId = Guid.NewGuid();
            string? updatedXml = null;

            const string siteMapXml = """
                <SiteMap>
                  <Area Id="A1">
                    <Titles><Title LCID="1033" Title="Sales" /></Titles>
                    <Group Id="G1">
                      <Titles><Title LCID="1033" Title="Main" /></Titles>
                      <SubArea Id="sa_account" Entity="account" />
                    </Group>
                  </Area>
                </SiteMap>
                """;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "appmodule" => new EntityCollection([new Entity("appmodule", appId)
                        {
                            ["appmoduleidunique"] = appUniqueId,
                            ["name"] = "Sales Hub",
                            ["uniquename"] = "SalesHub"
                        }]),
                        "appmodulecomponent" => new EntityCollection([new Entity("appmodulecomponent", Guid.NewGuid())
                        {
                            ["componenttype"] = new OptionSetValue(62),
                            ["objectid"] = siteMapId
                        }]),
                        "sitemap" => new EntityCollection([new Entity("sitemap", siteMapId)
                        {
                            ["sitemapxml"] = siteMapXml
                        }]),
                        "webresource" => new EntityCollection([new Entity("webresource", webResourceId)
                        {
                            ["name"] = "new_custom.html"
                        }]),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnUpdate = entity =>
            {
                if (entity.LogicalName == "sitemap")
                    updatedXml = entity.GetAttributeValue<string>("sitemapxml");
            };
            fake.OnExecute = req =>
            {
                if (req is RetrieveAttributeRequest)
                {
                    return new RetrieveAttributeResponse
                    {
                        Results = { ["AttributeMetadata"] = new PicklistAttributeMetadata { OptionSet = new OptionSetMetadata() } }
                    };
                }
                if (req is PublishXmlRequest)
                    return new PublishXmlResponse();
                if (req is ValidateAppRequest || string.Equals(req.RequestName, "ValidateApp", StringComparison.Ordinal))
                    return new ValidateAppResponse();
                return new OrganizationResponse();
            };

            var tempDir = Path.Combine(Path.GetTempPath(), "devkit-step7b-wr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var tool = new ManageAppTool(fake.Client, new McpDryRunOptions { DryRun = false }, CreateContext())
                {
                    _workspaceFolder = tempDir
                };
                var res = await tool.manage_app(null!,
                    action: "update_navigation",
                    app: appId.ToString("D"),
                    operations: """[{"action":"add_item","area":"A1","group":"G1","webresource":"new_custom.html","label":"Custom Page"}]""");

                Assert.IsFalse(res.IsError == true);
                Assert.IsNotNull(updatedXml);
                StringAssert.Contains(updatedXml!, "$webresource:new_custom.html");
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
        }

        // =====================================================================
        // Helpers
        // =====================================================================

        private static List<JsonElement> ParseOps(string json) =>
            JsonDocument.Parse(json).RootElement.EnumerateArray().ToList();

        private static McpExecutionContext CreateContext(bool dryRun = false) => new(dryRun);

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

        private static void ConfigureAppNavigationFake(
            FakeSdkClient fake,
            Guid appId,
            Guid appUniqueId,
            Guid siteMapId,
            string siteMapXml,
            Action onWrite)
        {
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "appmodule" => new EntityCollection([new Entity("appmodule", appId)
                        {
                            ["appmoduleidunique"] = appUniqueId,
                            ["name"] = "Sales Hub",
                            ["uniquename"] = "SalesHub"
                        }]),
                        "appmodulecomponent" => new EntityCollection([new Entity("appmodulecomponent", Guid.NewGuid())
                        {
                            ["componenttype"] = new OptionSetValue(62),
                            ["objectid"] = siteMapId
                        }]),
                        "sitemap" => new EntityCollection([new Entity("sitemap", siteMapId)
                        {
                            ["sitemapxml"] = siteMapXml
                        }]),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnUpdate = _ => onWrite();
            fake.OnCreate = _ => { onWrite(); return Guid.NewGuid(); };
            fake.OnDelete = (_, _) => onWrite();
            fake.OnExecute = req =>
            {
                if (req is RetrieveUnpublishedMultipleRequest)
                    return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                onWrite();
                return new OrganizationResponse();
            };
        }

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://step7b-test.example.invalid");
            public string ConnectedOrgFriendlyName => "Step7B Test";
            public string ConnectedOrgUniqueName => "step7btest";
            public Version ConnectedOrgVersion => new(9, 2);
            public Guid TenantId => Guid.Empty;
            public string EnvironmentId => "test";
        }
    }
}
