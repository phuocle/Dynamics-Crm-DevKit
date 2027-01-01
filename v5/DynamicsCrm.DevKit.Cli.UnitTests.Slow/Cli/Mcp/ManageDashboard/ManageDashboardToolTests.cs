#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.Schema;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageDashboard
{
    [TestClass]
    public sealed class ManageDashboardToolTests
    {
        [TestMethod]
        [DataRow("update", null, false)]
        [DataRow("update", true, false)]
        [DataRow("update", false, false)]
        [DataRow("update", true, true)]
        [DataRow("rename", null, false)]
        [DataRow("rename", true, false)]
        [DataRow("rename", false, false)]
        [DataRow("rename", true, true)]
        [DataRow("set_default", null, false)]
        [DataRow("set_default", true, false)]
        [DataRow("set_default", false, false)]
        [DataRow("set_default", true, true)]
        public async Task DashboardRouter_UsesCurrentDraftAndActualPublish(string action, bool? publish, bool fail)
        {
            using var fake = new FakeSdkClient();
            var id = Guid.NewGuid();
            var calls = 0;
            var writes = 0;
            var draft = new Entity("systemform", id)
            {
                ["name"] = "Draft", ["type"] = new OptionSetValue(0), ["isdefault"] = false,
                ["ismanaged"] = false, ["formxml"] = "<form><tabs /></form>"
            };
            fake.OnRetrieveMultiple = q => q is FetchExpression
                ? new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }])
                : new EntityCollection();
            fake.OnExecute = request =>
            {
                if (request is RetrieveUnpublishedMultipleRequest)
                    return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection([draft]) } };
                if (request is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                if (request is PublishXmlRequest)
                {
                    calls++;
                    if (fail) throw new InvalidOperationException("Publish fault");
                }
                return new OrganizationResponse();
            };
            fake.OnUpdate = row => { Assert.AreEqual(id, row.Id); writes++; };
            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var payload = new JsonObject();
            if (publish.HasValue) payload["publish"] = publish.Value;
            if (action == "update") payload["formxml"] = "<form><tabs><tab name='test' /></tabs></form>";
            var result = await tool.InvokeAsync(resource: "dashboard", action: action, id: id.ToString(),
                name: action == "rename" ? "New name" : null, payload: payload);
            var data = result.StructuredContent!.Value;
            Assert.IsFalse(result.IsError == true, data.ToString());
            Assert.AreEqual(1, writes);
            Assert.AreEqual(publish == false ? 0 : 1, calls);
            Assert.AreEqual(publish != false && !fail, data.GetProperty("published").GetBoolean());
            Assert.AreEqual(fail, data.GetProperty("status").GetString()!.EndsWith("_publish_failed"));

            if (action != "update") return;
            var undoPayload = new JsonObject { ["backup_path"] = data.GetProperty("backupPath").GetString() };
            if (publish.HasValue) undoPayload["publish"] = publish.Value;
            var undo = await tool.InvokeAsync(resource: "dashboard", action: "undo", payload: undoPayload);
            Assert.IsFalse(undo.IsError == true, undo.StructuredContent.ToString());
            Assert.AreEqual(2, writes);
            Assert.AreEqual(publish == false ? 0 : 2, calls);
            var restored = undo.StructuredContent!.Value;
            Assert.AreEqual(fail ? "undone_publish_failed" : "undone", restored.GetProperty("status").GetString());
            Assert.AreEqual(publish != false && !fail, restored.GetProperty("published").GetBoolean());
        }

        [TestMethod]
        public void DashboardXmlBuilder_GeneratesValidChartViewWebResourceAndIframeTiles()
        {
            var viewId = Guid.NewGuid();
            var chartId = Guid.NewGuid();
            var tiles = JsonDocument.Parse($$"""
            [
              { "kind": "chart", "label": "Accounts by Owner", "entity": "account", "view_id": "{{viewId}}", "chart_id": "{{chartId}}", "column": 1 },
              { "kind": "view", "label": "Active Accounts", "entity": "account", "view_id": "{{viewId}}", "column": 2 },
              { "kind": "webresource", "label": "KPI Banner", "webresource": "cnt_/html/kpi.html", "column": 1 },
              { "kind": "iframe", "label": "External Docs", "url": "https://learn.microsoft.com", "column": 2 }
            ]
            """).RootElement;

            var xml = DashboardXmlBuilder.Build("focal_left", tiles, "standard");
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var columns = doc.Descendants("column").ToList();
            Assert.AreEqual(1, columns.Count);
            Assert.AreEqual("100%", columns[0].Attribute("width")?.Value);
            var section = columns[0].Descendants("section").Single();
            Assert.AreEqual("111", section.Attribute("columns")?.Value);

            var rows = section.Element("rows")!.Elements("row").ToList();
            Assert.AreEqual(24, rows.Count);
            var band0Cells = rows[0].Elements("cell").ToList();
            Assert.AreEqual(2, band0Cells.Count);
            Assert.AreEqual("2", band0Cells[0].Attribute("colspan")?.Value);
            Assert.AreEqual("1", band0Cells[1].Attribute("colspan")?.Value);
            Assert.AreEqual("true", band0Cells[0].Element("control")?.Attribute("indicationOfSubgrid")?.Value);
            Assert.AreEqual("true", band0Cells[1].Element("control")?.Attribute("indicationOfSubgrid")?.Value);
            Assert.IsTrue(rows.Skip(1).Take(11).All(r => !r.HasElements));
            Assert.AreEqual(2, rows[12].Elements("cell").Count());
            Assert.IsTrue(rows.Skip(13).Take(11).All(r => !r.HasElements));

            StringAssert.Contains(xml, "<ChartGridMode>Chart</ChartGridMode>");
            StringAssert.Contains(xml, "<ChartGridMode>Grid</ChartGridMode>");
            StringAssert.Contains(xml, "cnt_/html/kpi.html");
            StringAssert.Contains(xml, "https://learn.microsoft.com");
        }

        [TestMethod]
        public void DashboardXmlBuilder_ThreeColumnRegular_GeneratesNativeGridWithRowspanSpacers()
        {
            var viewId = Guid.NewGuid();
            var chartId = Guid.NewGuid();
            var tiles = JsonDocument.Parse($$"""
            [
              { "kind": "chart", "label": "C1", "entity": "account", "view_id": "{{viewId}}", "chart_id": "{{chartId}}", "column": 1, "rowspan": 8 },
              { "kind": "chart", "label": "C2", "entity": "account", "view_id": "{{viewId}}", "chart_id": "{{chartId}}", "column": 2, "rowspan": 8 },
              { "kind": "chart", "label": "C3", "entity": "account", "view_id": "{{viewId}}", "chart_id": "{{chartId}}", "column": 3, "rowspan": 8 },
              { "kind": "view",  "label": "V1", "entity": "account", "view_id": "{{viewId}}", "column": 1 },
              { "kind": "view",  "label": "V2", "entity": "account", "view_id": "{{viewId}}", "column": 2 },
              { "kind": "view",  "label": "V3", "entity": "account", "view_id": "{{viewId}}", "column": 3 }
            ]
            """).RootElement;

            var xml = DashboardXmlBuilder.Build("3_column_regular", tiles, "standard");
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var columns = doc.Descendants("column").ToList();
            Assert.AreEqual(1, columns.Count);
            Assert.AreEqual("100%", columns[0].Attribute("width")?.Value);

            var section = columns[0].Descendants("section").Single();
            Assert.AreEqual("111", section.Attribute("columns")?.Value);

            var rows = section.Element("rows")!.Elements("row").ToList();
            Assert.AreEqual(20, rows.Count);
            Assert.AreEqual(3, rows[0].Elements("cell").Count());
            Assert.IsTrue(rows[0].Elements("cell").All(c => c.Attribute("colspan")?.Value == "1" && c.Attribute("rowspan")?.Value == "8"));
            Assert.IsTrue(rows[0].Descendants("control").All(c => c.Attribute("indicationOfSubgrid")?.Value == "true"));
            Assert.IsTrue(rows.Skip(1).Take(7).All(r => !r.HasElements));

            Assert.AreEqual(3, rows[8].Elements("cell").Count());
            Assert.IsTrue(rows[8].Elements("cell").All(c => c.Attribute("colspan")?.Value == "1" && c.Attribute("rowspan")?.Value == "12"));
            Assert.IsTrue(rows[8].Descendants("control").All(c => c.Attribute("indicationOfSubgrid")?.Value == "true"));
            Assert.IsTrue(rows.Skip(9).Take(11).All(r => !r.HasElements));
        }

        [TestMethod]
        public async Task DashboardXmlBuilder_OutOfRangeColumn_RejectsInsteadOfClamping()
        {
            var viewId = Guid.NewGuid();
            foreach (var badCol in new[] { 0, 4, -1 })
            {
                var tiles = JsonDocument.Parse($$"""
                [
                  { "kind": "view", "label": "Bad Col", "entity": "account", "view_id": "{{viewId}}", "column": {{badCol}} }
                ]
                """).RootElement;

                var ex = Assert.Throws<InvalidOperationException>(() =>
                    DashboardXmlBuilder.Build("3_column_regular", tiles, "standard"));
                StringAssert.Contains(ex.Message, "1-based");
                StringAssert.Contains(ex.Message, "1 and 3");
            }

            using var fake = new FakeSdkClient();
            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "dashboard",
                action: "create",
                name: "Bad Column Dashboard",
                payload: new JsonObject
                {
                    ["layout"] = "3_column_regular",
                    ["tiles"] = new JsonArray(
                        new JsonObject { ["kind"] = "view", ["entity"] = "account", ["view_id"] = viewId.ToString("D"), ["column"] = 0 })
                });

            Assert.IsTrue(res.IsError == true);
            StringAssert.Contains(GetText(res), "1-based");
        }

        [TestMethod]
        public async Task ManageUi_FormWithFormTypeZero_RedirectsToDashboardResource()
        {
            using var fake = new FakeSdkClient();
            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));

            var res = await tool.InvokeAsync(
                resource: "form",
                action: "list",
                payload: new JsonObject { ["form_type"] = 0 });

            Assert.IsTrue(res.IsError == true);
            StringAssert.Contains(GetText(res), "manage_ui(resource='dashboard')");
        }

        [TestMethod]
        public async Task ManageDashboard_StandardAndInteractive_LifecycleWorks()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var createdId = Guid.NewGuid();
            var viewId = Guid.NewGuid();
            var chartId = Guid.NewGuid();
            var createdEntities = new List<Entity>();
            var updatedEntities = new List<Entity>();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe && qe.EntityName == "systemform")
                {
                    return new EntityCollection([new Entity("systemform", createdId)
                    {
                        ["name"] = "Sales Overview",
                        ["type"] = new OptionSetValue(0),
                        ["isdefault"] = false,
                        ["ismanaged"] = false,
                        ["formxml"] = "<form><tabs /></form>"
                    }]);
                }
                return new EntityCollection();
            };

            fake.OnCreate = e => { createdEntities.Add(e); return createdId; };
            fake.OnUpdate = e => updatedEntities.Add(e);
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
                PublishXmlRequest => new PublishXmlResponse(),
                RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() } },
                _ => new OrganizationResponse()
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));

            // 1. Create Standard Dashboard with declarative tiles
            var createRes = await tool.InvokeAsync(
                resource: "dashboard",
                action: "create",
                name: "Sales Overview",
                payload: new JsonObject
                {
                    ["layout"] = "2_column_regular",
                    ["tiles"] = new JsonArray(
                        new JsonObject { ["kind"] = "chart", ["entity"] = "account", ["view_id"] = viewId.ToString("D"), ["chart_id"] = chartId.ToString("D") })
                });
            Assert.IsFalse(createRes.IsError == true);
            Assert.AreEqual(1, createdEntities.Count);
            Assert.AreEqual(0, ((OptionSetValue)createdEntities[0]["type"]).Value);

            // 2. Create Interactive Single-Stream Dashboard
            var interRes = await tool.InvokeAsync(
                resource: "dashboard",
                action: "create",
                entity_name: "incident",
                name: "Case Queue Stream",
                payload: new JsonObject { ["kind"] = "interactive_single", ["layout"] = "3_column_overview" });
            Assert.IsFalse(interRes.IsError == true);
            Assert.AreEqual(10, ((OptionSetValue)createdEntities[1]["type"]).Value);
            Assert.AreEqual("incident", createdEntities[1]["objecttypecode"]);

            // 3. Rename & Set Default
            var renameRes = await tool.InvokeAsync(resource: "dashboard", action: "rename", id: createdId.ToString("D"), name: "Sales Overview v2");
            Assert.IsFalse(renameRes.IsError == true);
            var defRes = await tool.InvokeAsync(resource: "dashboard", action: "set_default", id: createdId.ToString("D"));
            Assert.IsFalse(defRes.IsError == true);
            Assert.IsTrue(updatedEntities.Any(u => u.Contains("isdefault") && (bool)u["isdefault"]));

            // 4. Delete server-level dry-run
            var dryTool = new ManageUiTool(new SingleResolver(CreateBundle(fake, dryRun: true)));
            var delDry = await dryTool.InvokeAsync(resource: "dashboard", action: "delete", id: createdId.ToString("D"));
            Assert.IsFalse(delDry.IsError == true);
            StringAssert.Contains(GetText(delDry), "Would back up and delete dashboard");

            // 5. List all supported dashboard kinds
            var listAll = await tool.InvokeAsync(resource: "dashboard", action: "list", payload: new JsonObject { ["kind"] = "all" });
            Assert.IsFalse(listAll.IsError == true);
            Assert.AreEqual(1, listAll.StructuredContent!.Value.GetProperty("totalCount").GetInt32());
        }

        [TestMethod]
        [DataRow("create")]
        [DataRow("update")]
        [DataRow("delete")]
        public async Task ManageDashboard_KindPowerBi_IsRejectedBeforeDataverseWithoutFallback(string action)
        {
            using var fake = new FakeSdkClient();
            var dataverseTouched = false;
            fake.OnRetrieveMultiple = _ => { dataverseTouched = true; return new EntityCollection(); };
            fake.OnCreate = _ => { dataverseTouched = true; return Guid.NewGuid(); };
            fake.OnUpdate = _ => { dataverseTouched = true; };
            fake.OnDelete = (_, _) => { dataverseTouched = true; };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "dashboard",
                action: action,
                id: Guid.NewGuid().ToString("D"),
                name: "Exec Power BI",
                payload: new JsonObject { ["kind"] = "powerbi" });

            Assert.IsTrue(res.IsError == true, "Expected kind='powerbi' to be rejected.");
            Assert.IsFalse(dataverseTouched, "Dataverse must not be accessed when kind='powerbi' is supplied.");
            StringAssert.Contains(GetText(res), "powerbi");
            StringAssert.Contains(GetText(res), "make.powerapps.com");
        }

        [TestMethod]
        [DataRow("powerbi_group_id")]
        [DataRow("powerbi_dashboard_id")]
        [DataRow("embed_url")]
        public async Task ManageUi_DashboardPayload_RejectsRemovedPowerBiKeys(string removedKey)
        {
            using var fake = new FakeSdkClient();
            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "dashboard",
                action: "create",
                name: "Sales Overview",
                payload: new JsonObject { [removedKey] = "value" });

            Assert.IsTrue(res.IsError == true, $"Expected removed key '{removedKey}' to be rejected.");
            StringAssert.Contains(GetText(res), removedKey);
        }

        [TestMethod]
        public void McpInputSchemaEnricher_ManageUi_ExcludesPowerBiDashboardKeysAndKind()
        {
            var protocolTool = new Tool
            {
                Name = "manage_ui",
                InputSchema = JsonDocument.Parse("""
                {
                  "type": "object",
                  "properties": {
                    "resource": { "type": "string" },
                    "action": { "type": "string" },
                    "payload": { "type": "object" }
                  }
                }
                """).RootElement
            };

            McpInputSchemaEnricher.Enrich(protocolTool);

            var payloadProps = protocolTool.InputSchema.GetProperty("properties").GetProperty("payload").GetProperty("properties");
            Assert.IsFalse(payloadProps.TryGetProperty("powerbi_group_id", out _));
            Assert.IsFalse(payloadProps.TryGetProperty("powerbi_dashboard_id", out _));
            Assert.IsFalse(payloadProps.TryGetProperty("embed_url", out _));
            var kindProp = payloadProps.GetProperty("kind");
            var kindDesc = kindProp.GetProperty("description").GetString() ?? "";
            StringAssert.Contains(kindDesc, "read-only");
            var kindEnum = kindProp.GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToList();
            CollectionAssert.Contains(kindEnum, "powerbi");
        }

        [TestMethod]
        public async Task ManageDashboard_Delete_SystemCanBeDeletedFastFails()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var sysDashId = Guid.NewGuid();
            var deleted = new List<(string Entity, Guid Id)>();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe && qe.EntityName == "systemform")
                {
                    return new EntityCollection([new Entity("systemform", sysDashId)
                    {
                        ["name"] = "Protected Dashboard",
                        ["type"] = new OptionSetValue(0),
                        ["isdefault"] = false,
                        ["ismanaged"] = false,
                        ["canbedeleted"] = new BooleanManagedProperty(false),
                        ["formxml"] = "<form><tabs /></form>"
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnDelete = (entity, id) => deleted.Add((entity, id));
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
                _ => new OrganizationResponse()
            };

            var bundle = CreateBundle(fake);
            var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"devkit-dash-del-{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(tempDir);
            try
            {
                // System dashboard with canbedeleted=false fast-fails
                var blockedSys = await ManageDashboardTool.RunAsync(bundle, "delete", null, sysDashId.ToString("D"), null, null,
                    McpPayload.From(null), () => Task.FromResult(tempDir), CancellationToken.None, askUser: null);
                Assert.IsTrue(blockedSys.IsError == true);
                StringAssert.Contains(GetText(blockedSys), "canbedeleted=false");
                Assert.AreEqual(0, deleted.Count);
            }
            finally
            {
                if (System.IO.Directory.Exists(tempDir)) System.IO.Directory.Delete(tempDir, true);
            }
        }

        [TestMethod]
        public async Task ManageDashboard_Create_PublishFalse_SkipsPublishAndReturnsCreatedStatus()
        {
            using var fake = new FakeSdkClient();
            var createdId = Guid.NewGuid();
            var publishCalls = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                return new EntityCollection();
            };
            fake.OnCreate = _ => createdId;
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
                PublishXmlRequest => IncrementAndReturn(),
                _ => new OrganizationResponse()
            };

            OrganizationResponse IncrementAndReturn()
            {
                publishCalls++;
                return new PublishXmlResponse();
            }

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "dashboard",
                action: "create",
                name: "Unpublished Dashboard",
                payload: new JsonObject
                {
                    ["layout"] = "2_column_regular",
                    ["publish"] = false
                });

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.AreEqual(0, publishCalls);
            var data = res.StructuredContent!.Value;
            Assert.AreEqual("created", data.GetProperty("status").GetString());
            Assert.IsFalse(data.GetProperty("published").GetBoolean());
            Assert.IsFalse(GetText(res).Contains("and published", StringComparison.OrdinalIgnoreCase), GetText(res));
        }

        [TestMethod]
        public async Task ManageDashboard_Create_PublishFailure_ReturnsCreatedPublishFailedStatus()
        {
            using var fake = new FakeSdkClient();
            var createdId = Guid.NewGuid();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                return new EntityCollection();
            };
            fake.OnCreate = _ => createdId;
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
                PublishXmlRequest => throw new InvalidOperationException("Simulated publish failure"),
                _ => new OrganizationResponse()
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "dashboard",
                action: "create",
                name: "Publish Fail Dashboard",
                payload: new JsonObject
                {
                    ["layout"] = "2_column_regular"
                });

            Assert.IsFalse(res.IsError == true, GetText(res));
            var data = res.StructuredContent!.Value;
            Assert.AreEqual("created_publish_failed", data.GetProperty("status").GetString());
            Assert.IsFalse(data.GetProperty("published").GetBoolean());
        }

        [TestMethod]
        public void DashboardXmlBuilder_EnableChartPickerAndEnableViewPicker_RespectFlagsAndDefaults()
        {
            var viewId = Guid.NewGuid();
            var chartId = Guid.NewGuid();
            var tiles = JsonDocument.Parse($$"""
            [
              { "kind": "chart", "label": "Chart Pickers Off", "entity": "account", "view_id": "{{viewId}}", "chart_id": "{{chartId}}", "column": 1, "enable_chart_picker": false, "enable_view_picker": false },
              { "kind": "chart", "label": "Chart Defaults", "entity": "account", "view_id": "{{viewId}}", "chart_id": "{{chartId}}", "column": 2 },
              { "kind": "view",  "label": "View Defaults", "entity": "account", "view_id": "{{viewId}}", "column": 1 },
              { "kind": "view",  "label": "View Chart Picker On", "entity": "account", "view_id": "{{viewId}}", "column": 2, "enable_chart_picker": true, "enable_view_picker": false }
            ]
            """).RootElement;

            var xml = DashboardXmlBuilder.Build("2_column_regular", tiles, "standard");
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var controls = doc.Descendants("control").ToList();
            Assert.AreEqual(4, controls.Count);

            // Tile 0: chart with enable_chart_picker=false, enable_view_picker=false
            Assert.AreEqual("false", controls[0].Element("parameters")!.Element("EnableChartPicker")!.Value);
            Assert.AreEqual("false", controls[0].Element("parameters")!.Element("EnableViewPicker")!.Value);

            // Tile 1: chart defaults (chart picker true, view picker false)
            Assert.AreEqual("true", controls[1].Element("parameters")!.Element("EnableChartPicker")!.Value);
            Assert.AreEqual("false", controls[1].Element("parameters")!.Element("EnableViewPicker")!.Value);

            // Tile 2: view defaults (chart picker false, view picker true)
            Assert.AreEqual("false", controls[2].Element("parameters")!.Element("EnableChartPicker")!.Value);
            Assert.AreEqual("true", controls[2].Element("parameters")!.Element("EnableViewPicker")!.Value);

            // Tile 3: view with enable_chart_picker=true, enable_view_picker=false
            Assert.AreEqual("true", controls[3].Element("parameters")!.Element("EnableChartPicker")!.Value);
            Assert.AreEqual("false", controls[3].Element("parameters")!.Element("EnableViewPicker")!.Value);
        }

        [TestMethod]
        public async Task ManageDashboard_Update_AcceptsLayoutAndTilesWithPickerFlags()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var dashboardId = Guid.NewGuid();
            var viewId = Guid.NewGuid();
            var chartId = Guid.NewGuid();
            var updatedEntities = new List<Entity>();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe && qe.EntityName == "systemform")
                {
                    return new EntityCollection([new Entity("systemform", dashboardId)
                    {
                        ["name"] = "Sales Overview",
                        ["type"] = new OptionSetValue(0),
                        ["isdefault"] = false,
                        ["ismanaged"] = false,
                        ["formxml"] = "<form><tabs /></form>"
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnUpdate = e => updatedEntities.Add(e);
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
                PublishXmlRequest => new PublishXmlResponse(),
                _ => new OrganizationResponse()
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "dashboard",
                action: "update",
                id: dashboardId.ToString("D"),
                payload: new JsonObject
                {
                    ["layout"] = "2_column_regular",
                    ["tiles"] = new JsonArray(
                        new JsonObject
                        {
                            ["kind"] = "chart",
                            ["label"] = "Locked Chart",
                            ["entity"] = "account",
                            ["view_id"] = viewId.ToString("D"),
                            ["chart_id"] = chartId.ToString("D"),
                            ["column"] = 1,
                            ["enable_chart_picker"] = false,
                            ["enable_view_picker"] = false
                        })
                });

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.AreEqual(1, updatedEntities.Count);
            var updatedXml = updatedEntities[0].GetAttributeValue<string>("formxml") ?? "";
            StringAssert.Contains(updatedXml, "<EnableChartPicker>false</EnableChartPicker>");
            StringAssert.Contains(updatedXml, "<EnableViewPicker>false</EnableViewPicker>");
            AssertValidFormXml(updatedXml);
        }

        [TestMethod]
        public async Task ManageDashboard_InteractiveMulti_ReproPayload_ConformsToFormXmlXsd()
        {
            using var fake = new FakeSdkClient();
            var createdEntities = new List<Entity>();
            var viewId = Guid.NewGuid();
            var chartId = Guid.NewGuid();

            fake.OnRetrieveMultiple = q =>
                q is FetchExpression
                    ? new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }])
                    : new EntityCollection();
            fake.OnCreate = e => { createdEntities.Add(e); return Guid.NewGuid(); };
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
                PublishXmlRequest => new PublishXmlResponse(),
                _ => new OrganizationResponse()
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "dashboard",
                action: "create",
                name: "Union Hub Dashboard 3",
                solution_name: "abiz_union_hub",
                payload: new JsonObject
                {
                    ["kind"] = "interactive_multi",
                    ["layout"] = "3_column_overview",
                    ["filter_by_column"] = "abiz_date",
                    ["timeframe"] = "ThisQuarter",
                    ["tiles"] = new JsonArray(
                        new JsonObject
                        {
                            ["kind"] = "chart",
                            ["column"] = 1,
                            ["entity"] = "abiz_document",
                            ["view_id"] = viewId.ToString("D"),
                            ["chart_id"] = chartId.ToString("D"),
                            ["label"] = "Documents Value by Category",
                            ["enable_view_picker"] = false,
                            ["enable_chart_picker"] = false
                        },
                        new JsonObject
                        {
                            ["kind"] = "view",
                            ["column"] = 1,
                            ["entity"] = "abiz_document",
                            ["view_id"] = viewId.ToString("D"),
                            ["label"] = "Draft Documents",
                            ["enable_view_picker"] = false,
                            ["enable_chart_picker"] = false
                        }),
                    ["publish"] = true
                });

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.AreEqual(1, createdEntities.Count);
            Assert.AreEqual(10, ((OptionSetValue)createdEntities[0]["type"]).Value);

            var xml = createdEntities[0].GetAttributeValue<string>("formxml")!;
            AssertValidFormXml(xml);

            var doc = XDocument.Parse(xml);
            var form = doc.Root!;
            Assert.AreEqual("form", form.Name.LocalName);
            Assert.IsFalse(doc.Descendants().Any(e => e.Attribute("filterbycolumn") != null), "Undeclared filterbycolumn must not appear anywhere.");
            Assert.IsNull(form.Attribute("filterby"));
            Assert.IsNull(form.Attribute("timeframe"));

            var tabs = form.Element("tabs")!;
            Assert.AreEqual("abiz_date", tabs.Attribute("filterby")?.Value);
            Assert.AreEqual("7", tabs.Attribute("timeframe")?.Value);
            Assert.AreEqual("abiz_document", tabs.Attribute("primaryentitylogicalname")?.Value);
            Assert.AreEqual(viewId.ToString("B").ToUpperInvariant(), tabs.Attribute("entityview")?.Value);
            Assert.AreEqual("1_0", tabs.Attribute("dashboardCategory")?.Value);
            Assert.AreEqual("false", tabs.Attribute("tilespresent")?.Value);
            Assert.IsNull(tabs.Attribute("showlabels"));

            var tabList = tabs.Elements("tab").ToList();
            Assert.AreEqual(2, tabList.Count);
            Assert.IsTrue(tabList.All(t => t.Attribute("filterby") == null && t.Attribute("timeframe") == null));

            // Tab 1: VisualFilters
            var visualTab = tabList[0];
            Assert.AreEqual("true", visualTab.Attribute("showlabel")?.Value);
            Assert.AreEqual("true", visualTab.Attribute("verticallayout")?.Value);
            Assert.AreEqual("true", visualTab.Attribute("collapsible")?.Value);
            var visualSection = visualTab.Descendants("section").Single();
            Assert.AreEqual("VisualFilters", visualSection.Attribute("name")?.Value);
            Assert.IsNull(visualSection.Attribute("filterby"));
            Assert.IsNull(visualSection.Attribute("timeframe"));

            var chartControl = visualSection.Descendants("control").Single();
            Assert.AreEqual("{E7A81278-8635-4d9e-8D4D-59480B391C5B}", chartControl.Attribute("classid")?.Value);
            Assert.AreEqual("true", chartControl.Attribute("indicationOfSubgrid")?.Value);
            Assert.AreEqual("true", chartControl.Parent!.Attribute("ischartcell")?.Value);
            Assert.AreEqual("false", chartControl.Parent!.Attribute("showlabel")?.Value);
            var chartParams = chartControl.Element("parameters")!;
            Assert.AreEqual("Chart", chartParams.Element("ChartGridMode")?.Value);
            Assert.AreEqual("", chartParams.Element("ViewIds")?.Value);
            Assert.AreEqual("false", chartParams.Element("EnableViewPicker")?.Value);
            Assert.AreEqual("false", chartParams.Element("EnableChartPicker")?.Value);
            Assert.AreEqual("false", chartParams.Element("IsUserView")?.Value);
            Assert.AreEqual("false", chartParams.Element("IsUserChart")?.Value);
            Assert.AreEqual(12, visualSection.Element("rows")!.Elements("row").Count());

            // Tab 2: StreamsContainer with native Interactive Stream Control
            var streamsTab = tabList[1];
            Assert.AreEqual("StreamsContainer", streamsTab.Attribute("name")?.Value);
            Assert.AreEqual("true", streamsTab.Attribute("showlabel")?.Value);
            Assert.AreEqual("true", streamsTab.Attribute("verticallayout")?.Value);
            var streamsSection = streamsTab.Descendants("section").Single();
            Assert.AreEqual("Streams", streamsSection.Attribute("name")?.Value);
            Assert.AreEqual(12, streamsSection.Element("rows")!.Elements("row").Count());

            var streamCell = streamsSection.Descendants("cell").Single();
            Assert.AreEqual("3", streamCell.Attribute("colspan")?.Value);
            Assert.AreEqual("12", streamCell.Attribute("rowspan")?.Value);
            Assert.AreEqual("false", streamCell.Attribute("showlabel")?.Value);
            Assert.AreEqual("true", streamCell.Attribute("isstreamcell")?.Value);

            var streamControl = streamCell.Element("control")!;
            Assert.AreEqual("{EE9078C8-6946-4E2C-B8F8-35E65F4BE6A8}", streamControl.Attribute("classid")?.Value);
            StringAssert.StartsWith(streamControl.Attribute("id")?.Value, "Component{");
            var streamObjects = streamControl.Element("parameters")!.Element("StreamObjects")!;
            Assert.AreEqual("false", streamObjects.Element("ShowAsTiles")?.Value);
            var streamObj = streamObjects.Elements("StreamObject").Single();
            Assert.AreEqual("1", streamObj.Attribute("type")?.Value);
            Assert.IsNotNull(streamObj.Attribute("id")?.Value);
            Assert.AreEqual("abiz_document", streamObj.Element("LogicalEntityName")?.Value);
            Assert.AreEqual(viewId.ToString("B").ToUpperInvariant(), streamObj.Element("EntityViewId")?.Value);

            var displayCond = form.Element("DisplayConditions");
            Assert.IsNotNull(displayCond);
            Assert.AreEqual("true", displayCond.Attribute("FallbackForm")?.Value);
            Assert.IsNotNull(displayCond.Element("Everyone"));
        }

        [TestMethod]
        public async Task ManageDashboard_InteractiveSingle_CreateAndUpdate_ConformsToFormXmlXsd()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var dashboardId = Guid.NewGuid();
            var viewId = Guid.NewGuid();
            var createdEntities = new List<Entity>();
            var updatedEntities = new List<Entity>();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe && qe.EntityName == "systemform")
                {
                    return new EntityCollection([new Entity("systemform", dashboardId)
                    {
                        ["name"] = "Document Stream",
                        ["type"] = new OptionSetValue(10),
                        ["objecttypecode"] = "abiz_document",
                        ["isdefault"] = false,
                        ["ismanaged"] = false,
                        ["formxml"] = "<form><tabs /></form>"
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnCreate = e => { createdEntities.Add(e); return dashboardId; };
            fake.OnUpdate = e => updatedEntities.Add(e);
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
                PublishXmlRequest => new PublishXmlResponse(),
                _ => new OrganizationResponse()
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var chartId = Guid.NewGuid();
            var createRes = await tool.InvokeAsync(
                resource: "dashboard",
                action: "create",
                name: "Document Stream",
                payload: new JsonObject
                {
                    ["kind"] = "interactive_single",
                    ["layout"] = "3_column_overview",
                    ["filter_by_column"] = "createdon",
                    ["timeframe"] = "ThisMonth",
                    ["tiles"] = new JsonArray(
                        new JsonObject { ["kind"] = "chart", ["entity"] = "abiz_document", ["view_id"] = viewId.ToString("D"), ["chart_id"] = chartId.ToString("D"), ["label"] = "C1" },
                        new JsonObject { ["kind"] = "chart", ["entity"] = "abiz_document", ["view_id"] = viewId.ToString("D"), ["chart_id"] = chartId.ToString("D"), ["label"] = "C2" },
                        new JsonObject { ["kind"] = "chart", ["entity"] = "abiz_document", ["view_id"] = viewId.ToString("D"), ["chart_id"] = chartId.ToString("D"), ["label"] = "C3" },
                        new JsonObject { ["kind"] = "view", ["entity"] = "abiz_document", ["view_id"] = viewId.ToString("D"), ["label"] = "My Documents" })
                });

            Assert.IsFalse(createRes.IsError == true, GetText(createRes));
            Assert.AreEqual(10, ((OptionSetValue)createdEntities[0]["type"]).Value);
            Assert.AreEqual("none", createdEntities[0]["objecttypecode"]);
            Assert.AreEqual(true, createdEntities[0]["isdesktopenabled"]);
            var createXml = createdEntities[0].GetAttributeValue<string>("formxml")!;
            AssertValidFormXml(createXml);
            var createTabs = XDocument.Parse(createXml).Root!.Element("tabs")!;
            Assert.AreEqual("abiz_document", createTabs.Attribute("primaryentitylogicalname")?.Value);
            Assert.AreEqual("createdon", createTabs.Attribute("filterby")?.Value);
            Assert.AreEqual("4", createTabs.Attribute("timeframe")?.Value);
            Assert.AreEqual("2_0", createTabs.Attribute("dashboardCategory")?.Value);
            Assert.AreEqual("false", createTabs.Attribute("tilespresent")?.Value);
            var createTab = createTabs.Elements("tab").Single();
            Assert.AreEqual("StreamsContainer", createTab.Attribute("name")?.Value);
            var createCols = createTab.Element("columns")!.Elements("column").ToList();
            Assert.AreEqual(2, createCols.Count);
            Assert.AreEqual("25%", createCols[0].Attribute("width")?.Value);
            Assert.AreEqual("75%", createCols[1].Attribute("width")?.Value);
            Assert.AreEqual("Streams", createCols[0].Descendants("section").Single().Attribute("name")?.Value);
            var vfSection = createCols[1].Descendants("section").Single();
            Assert.AreEqual("VisualFilters", vfSection.Attribute("name")?.Value);
            Assert.AreEqual("1111", vfSection.Attribute("columns")?.Value);
            var chartRows = vfSection.Element("rows")!.Elements("row").Where(r => r.HasElements).ToList();
            Assert.AreEqual(2, chartRows.Count);
            Assert.AreEqual("2", chartRows[0].Elements("cell").ElementAt(0).Attribute("colspan")?.Value);
            Assert.AreEqual("2", chartRows[0].Elements("cell").ElementAt(1).Attribute("colspan")?.Value);
            Assert.AreEqual("4", chartRows[1].Elements("cell").Single().Attribute("colspan")?.Value);

            // Update without repeating kind: preserves interactive_single and adds counter tiles (both show_as_tile and kind='tile')
            var tileViewId1 = Guid.NewGuid();
            var tileViewId2 = Guid.NewGuid();
            var updateRes = await tool.InvokeAsync(
                resource: "dashboard",
                action: "update",
                id: dashboardId.ToString("D"),
                payload: new JsonObject
                {
                    ["layout"] = "4_column_overview",
                    ["filter_by_column"] = "modifiedon",
                    ["timeframe"] = "LastQuarter",
                    ["tiles"] = new JsonArray(
                        new JsonObject { ["kind"] = "view", ["entity"] = "abiz_document", ["view_id"] = viewId.ToString("D"), ["label"] = "Updated Documents" },
                        new JsonObject { ["kind"] = "view", ["entity"] = "abiz_document", ["view_id"] = tileViewId1.ToString("D"), ["show_as_tile"] = true },
                        new JsonObject { ["kind"] = "tile", ["entity"] = "abiz_document", ["view_id"] = tileViewId2.ToString("D") })
                });

            Assert.IsFalse(updateRes.IsError == true, GetText(updateRes));
            var updateXml = updatedEntities[0].GetAttributeValue<string>("formxml")!;
            AssertValidFormXml(updateXml);
            var updateDoc = XDocument.Parse(updateXml);
            var updateTabs = updateDoc.Root!.Element("tabs")!;
            Assert.AreEqual("abiz_document", updateTabs.Attribute("primaryentitylogicalname")?.Value);
            Assert.AreEqual("modifiedon", updateTabs.Attribute("filterby")?.Value);
            Assert.AreEqual("8", updateTabs.Attribute("timeframe")?.Value);
            Assert.AreEqual("2_0", updateTabs.Attribute("dashboardCategory")?.Value);
            Assert.AreEqual("true", updateTabs.Attribute("tilespresent")?.Value);

            var updateTab = updateTabs.Elements("tab").Single();
            Assert.AreEqual("StreamsContainer", updateTab.Attribute("name")?.Value);
            var updateCols = updateTab.Element("columns")!.Elements("column").ToList();
            Assert.AreEqual(3, updateCols.Count);
            Assert.AreEqual("25%", updateCols[0].Attribute("width")?.Value);
            Assert.AreEqual("50%", updateCols[1].Attribute("width")?.Value);
            Assert.AreEqual("25%", updateCols[2].Attribute("width")?.Value);

            var streamCell = updateCols[0].Descendants("cell").Single(c => c.Attribute("isstreamcell")?.Value == "true");
            Assert.AreEqual("1", streamCell.Attribute("colspan")?.Value);
            Assert.AreEqual("false", streamCell.Element("control")!.Element("parameters")!.Element("StreamObjects")!.Element("ShowAsTiles")?.Value);

            var tilesSection = updateCols[2].Descendants("section").Single();
            Assert.AreEqual("Tiles", tilesSection.Attribute("name")?.Value);
            Assert.AreEqual("11", tilesSection.Attribute("columns")?.Value);
            var allTileRows = tilesSection.Element("rows")!.Elements("row").ToList();
            Assert.AreEqual(16, allTileRows.Count); // 2 tiles * 8 rows each
            var populatedTileRows = allTileRows.Where(r => r.HasElements).ToList();
            Assert.AreEqual(2, populatedTileRows.Count);
            var expectedTileIds = new[] { tileViewId1.ToString("B").ToUpperInvariant(), tileViewId2.ToString("B").ToUpperInvariant() };
            for (var i = 0; i < 2; i++)
            {
                var rowCells = populatedTileRows[i].Elements("cell").ToList();
                Assert.AreEqual(2, rowCells.Count);
                Assert.AreEqual("1", rowCells[0].Attribute("colspan")?.Value);
                Assert.AreEqual("8", rowCells[0].Attribute("rowspan")?.Value);
                Assert.AreEqual("true", rowCells[0].Attribute("istilecell")?.Value);
                var tileControl = rowCells[0].Element("control")!;
                Assert.AreEqual("{EE9078C8-6946-4E2C-B8F8-35E65F4BE6A8}", tileControl.Attribute("classid")?.Value);
                var tileStreamObjects = tileControl.Element("parameters")!.Element("StreamObjects")!;
                Assert.AreEqual("true", tileStreamObjects.Element("ShowAsTiles")?.Value);
                Assert.AreEqual(expectedTileIds[i], tileStreamObjects.Elements("StreamObject").Single().Element("EntityViewId")?.Value);

                Assert.AreEqual("1", rowCells[1].Attribute("colspan")?.Value);
                Assert.AreEqual("8", rowCells[1].Attribute("rowspan")?.Value);
                Assert.AreEqual("true", rowCells[1].Attribute("istilecell")?.Value);
                Assert.AreEqual("true", rowCells[1].Attribute("ispreviewcell")?.Value);
                Assert.IsFalse(rowCells[1].HasElements);
            }
        }

        [TestMethod]
        [DataRow("2_column_regular", "interactive_multi")]
        [DataRow("3_column_regular", "interactive_multi")]
        [DataRow("3_column_overview", "interactive_multi")]
        [DataRow("4_column_overview", "interactive_multi")]
        [DataRow("focal_left", "interactive_multi")]
        [DataRow("3_column_overview", "interactive_single")]
        [DataRow("4_column_overview", "interactive_single")]
        public void DashboardXmlBuilder_InteractiveLayouts_PassFormXmlXsd(string layout, string kind)
        {
            var viewId = Guid.NewGuid();
            var chartId = Guid.NewGuid();
            var tiles = JsonDocument.Parse($$"""
            [
              { "kind": "chart", "label": "Chart 1", "entity": "account", "view_id": "{{viewId}}", "chart_id": "{{chartId}}" },
              { "kind": "view", "label": "Stream 1", "entity": "account", "view_id": "{{viewId}}" }
            ]
            """).RootElement;

            var withTiles = DashboardXmlBuilder.Build(layout, tiles, kind, "createdon", "ThisQuarter", kind == "interactive_single" ? "account" : null);
            AssertValidFormXml(withTiles);

            var empty = DashboardXmlBuilder.Build(layout, null, kind, null, null, kind == "interactive_single" ? "account" : null);
            AssertValidFormXml(empty);
        }

        [TestMethod]
        public void DashboardXmlBuilder_TimeFrame_MapsAllNinePresetsAndRejectsUnsupported()
        {
            var expected = new[]
            {
                ("Today", "0"), ("Yesterday", "1"), ("ThisWeek", "2"), ("LastWeek", "3"),
                ("ThisMonth", "4"), ("LastMonth", "5"), ("MonthToDate", "6"),
                ("ThisQuarter", "7"), ("LastQuarter", "8")
            };
            foreach (var (name, code) in expected)
                Assert.AreEqual(code, DashboardXmlBuilder.MapTimeFrame(name));

            foreach (var invalid in new[] { "ThisYear", "LastYear", "AllTime", "Last7Days", "7", "9", "Custom" })
            {
                var ex = Assert.Throws<InvalidOperationException>(() => DashboardXmlBuilder.MapTimeFrame(invalid));
                StringAssert.Contains(ex.Message, "ThisQuarter");
                StringAssert.Contains(ex.Message, "MonthToDate");
            }

            var tileOnMulti = JsonDocument.Parse($$"""[{ "kind": "tile", "entity": "account", "view_id": "{{Guid.NewGuid()}}" }]""").RootElement;
            Assert.Throws<InvalidOperationException>(() => DashboardXmlBuilder.Build("3_column_overview", tileOnMulti, "interactive_multi"));
        }

        [TestMethod]
        public async Task ManageDashboard_KindDetection_UsesDashboardCategoryWithEntityFallback()
        {
            Assert.AreEqual("standard", ManageDashboardTool.DetectDashboardKind(0, "none", null));
            Assert.AreEqual("interactive_single", ManageDashboardTool.DetectDashboardKind(10, "none", "<form><tabs dashboardCategory=\"2_0\" /></form>"));
            Assert.AreEqual("interactive_multi", ManageDashboardTool.DetectDashboardKind(10, "none", "<form><tabs dashboardCategory=\"1_0\" /></form>"));
            Assert.AreEqual("interactive_single", ManageDashboardTool.DetectDashboardKind(10, "abiz_document", null));
            Assert.AreEqual("interactive_multi", ManageDashboardTool.DetectDashboardKind(10, "none", null));

            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var globalSingleId = Guid.NewGuid();
            var globalSingle = new Entity("systemform", globalSingleId)
            {
                ["name"] = "My Knowledge Dashboard",
                ["type"] = new OptionSetValue(10),
                ["objecttypecode"] = "none",
                ["formxml"] = "<form><tabs dashboardCategory=\"2_0\" tilespresent=\"true\" /></form>"
            };
            fake.OnRetrieveMultiple = q =>
                q is QueryExpression qe && qe.EntityName == "systemform"
                    ? new EntityCollection([globalSingle])
                    : new EntityCollection();

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var listRes = await tool.InvokeAsync(resource: "dashboard", action: "list", payload: new JsonObject { ["kind"] = "all" });
            Assert.IsFalse(listRes.IsError == true, GetText(listRes));
            Assert.AreEqual("interactive_single", listRes.StructuredContent!.Value.GetProperty("dashboards")[0].GetProperty("kind").GetString());

            var detailRes = await tool.InvokeAsync(resource: "dashboard", action: "detail", id: globalSingleId.ToString("D"));
            Assert.IsFalse(detailRes.IsError == true, GetText(detailRes));
            Assert.AreEqual("interactive_single", detailRes.StructuredContent!.Value.GetProperty("dashboard").GetProperty("kind").GetString());
        }

        [TestMethod]
        public async Task ManageApp_AddComponents_RejectsTableScopedDashboardButAllowsRemove()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var appId = Guid.NewGuid();
            var appUniqueId = Guid.NewGuid();
            var tableDashId = Guid.NewGuid();
            var globalDashId = Guid.NewGuid();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "appmodule")
                        return new EntityCollection([new Entity("appmodule", appId) { ["name"] = "Union Hub", ["uniquename"] = "abiz_union_hub", ["appmoduleidunique"] = appUniqueId }]);
                    if (qe.EntityName == "systemform")
                    {
                        var requestedId = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "formid")?.Values.FirstOrDefault();
                        if (requestedId is Guid g && g == globalDashId)
                            return new EntityCollection([new Entity("systemform", globalDashId) { ["name"] = "Global Dash", ["objecttypecode"] = "none", ["type"] = new OptionSetValue(10) }]);
                        return new EntityCollection([new Entity("systemform", tableDashId) { ["name"] = "Doc Dash", ["objecttypecode"] = "abiz_document", ["type"] = new OptionSetValue(10) }]);
                    }
                    if (qe.EntityName == "appmodulecomponent")
                        return new EntityCollection([new Entity("appmodulecomponent", Guid.NewGuid()) { ["objectid"] = tableDashId, ["componenttype"] = new OptionSetValue(60) }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = _ => new OrganizationResponse();

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake, dryRun: true)));
            var addTableRes = await tool.InvokeAsync(
                resource: "app",
                action: "add_components",
                name: "Union Hub",
                payload: new JsonObject { ["dashboard_ids"] = new JsonArray(tableDashId.ToString("D")) });
            Assert.IsTrue(addTableRes.IsError == true, "Expected table-scoped dashboard to be rejected on add_components.");
            StringAssert.Contains(GetText(addTableRes), "abiz_document");
            StringAssert.Contains(GetText(addTableRes), "objecttypecode='none'");

            var addGlobalRes = await tool.InvokeAsync(
                resource: "app",
                action: "add_components",
                name: "Union Hub",
                payload: new JsonObject { ["dashboard_ids"] = new JsonArray(globalDashId.ToString("D")) });
            Assert.IsFalse(addGlobalRes.IsError == true, GetText(addGlobalRes));

            var removeTableRes = await tool.InvokeAsync(
                resource: "app",
                action: "remove_components",
                name: "Union Hub",
                payload: new JsonObject { ["dashboard_ids"] = new JsonArray(tableDashId.ToString("D")) });
            Assert.IsFalse(removeTableRes.IsError == true, GetText(removeTableRes));
        }

        private static void AssertValidFormXml(string xml)
        {
            var getSchemaSet = typeof(ManageFormTool).GetMethod("GetSchemaSet", BindingFlags.NonPublic | BindingFlags.Static)!;
            var schemas = (XmlSchemaSet)getSchemaSet.Invoke(null, null)!;
            Assert.IsNotNull(schemas, "FormXml.xsd schema set must load.");

            var errors = new List<string>();
            var doc = XDocument.Parse(xml);
            doc.Validate(schemas, (_, e) => errors.Add($"{e.Severity}: {e.Message}"));
            Assert.AreEqual(0, errors.Count, $"FormXML failed FormXml.xsd validation:\n{string.Join("\n", errors)}\n\nXML:\n{xml}");
        }

        private static string GetText(CallToolResult result) =>
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://wu06-test.example.invalid");
            public string ConnectedOrgFriendlyName => "WU06 Test";
            public string ConnectedOrgUniqueName => "wu06test";
            public Version ConnectedOrgVersion => new(9, 2);
            public Guid TenantId => Guid.Empty;
            public string EnvironmentId => "test";
        }

        private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
        {
            public string StartupEnvId => connection.EnvId;
            public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
            public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
            public IDisposable BeginInvocation() => new Lease();
            private sealed class Lease : IDisposable { public void Dispose() { } }
        }
    }
}
