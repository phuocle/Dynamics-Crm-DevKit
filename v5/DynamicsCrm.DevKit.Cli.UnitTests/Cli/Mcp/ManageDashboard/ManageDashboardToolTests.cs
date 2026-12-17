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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDashboard
{
    [TestClass]
    public sealed class ManageDashboardToolTests
    {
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
            using var fake = new FakeSdkClient();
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
        [DataRow("list")]
        [DataRow("create")]
        [DataRow("delete")]
        public async Task ManageDashboard_KindPowerBi_IsRejectedBeforeDataverseWithoutFallback(string action)
        {
            using var fake = new FakeSdkClient();
            var dataverseTouched = false;
            fake.OnRetrieveMultiple = _ => { dataverseTouched = true; return new EntityCollection(); };
            fake.OnCreate = _ => { dataverseTouched = true; return Guid.NewGuid(); };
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
            var kindDesc = payloadProps.GetProperty("kind").GetProperty("description").GetString() ?? "";
            Assert.IsFalse(kindDesc.Contains("powerbi", StringComparison.OrdinalIgnoreCase), $"Unexpected 'powerbi' in kind description: {kindDesc}");
        }

        [TestMethod]
        public async Task ManageDashboard_Delete_SystemCanBeDeletedFastFails()
        {
            using var fake = new FakeSdkClient();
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
            using var fake = new FakeSdkClient();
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
