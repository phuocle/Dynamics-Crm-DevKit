#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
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
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool
{
    [TestClass]
    public sealed class Phase1FormEnhancementsTests
    {
        private static XDocument SampleFormDoc() => XDocument.Parse("""
            <form shownavigationitems="true" showImage="false">
              <tabs>
                <tab name="tab_general" id="{11111111-1111-1111-1111-111111111111}" expanded="true" showlabel="true">
                  <labels><label description="General" languagecode="1033" /></labels>
                  <columns>
                    <column width="100%">
                      <sections>
                        <section name="sec_main" id="{22222222-2222-2222-2222-222222222222}" showlabel="true" columns="1">
                          <labels><label description="Main" languagecode="1033" /></labels>
                          <rows>
                            <row>
                              <cell id="{33333333-3333-3333-3333-333333333333}" showlabel="true">
                                <labels><label description="Primary Contact" languagecode="1033" /></labels>
                                <control id="primarycontactid" classid="{270BD3DB-D9AF-4782-9025-509E298DEC0A}" datafieldname="primarycontactid" />
                              </cell>
                            </row>
                          </rows>
                        </section>
                        <section name="sec_other" id="{44444444-4444-4444-4444-444444444444}" showlabel="true" columns="1">
                          <labels><label description="Other" languagecode="1033" /></labels>
                          <rows />
                        </section>
                      </sections>
                    </column>
                  </columns>
                </tab>
              </tabs>
              <header id="{55555555-5555-5555-5555-555555555555}" celllabelposition="Top" columns="111" labelwidth="115" celllabelalignment="Left">
                <rows />
              </header>
            </form>
            """);

        private static JsonElement ParseOp(string json) => JsonDocument.Parse(json).RootElement.Clone();

        [TestMethod]
        public void ManageLookup_SetsViewFilteringAndDependentLookup_AndClearsFilter()
        {
            var doc = SampleFormDoc();
            var ops = new FormSpecializedControlOperations(null!);
            var defaultView = Guid.NewGuid();
            var secondView = Guid.NewGuid();

            var op = ParseOp($$"""
            {
              "action": "manage_lookup",
              "manage_action": "update",
              "field": "primarycontactid",
              "default_view_id": "{{defaultView}}",
              "available_view_ids": ["{{defaultView}}", "{{secondView}}"],
              "disable_view_picker": true,
              "disable_mru": true,
              "disable_quick_find": true,
              "filter_relationship_name": "contact_customer_accounts",
              "dependent_attribute_name": "parentaccountid",
              "dependent_attribute_type": "account",
              "allow_filter_off": false
            }
            """);

            var summary = ops.ApplyLookup(doc, op, "update");
            StringAssert.Contains(summary, "primarycontactid");

            var parameters = doc.Descendants("control").First(c => c.Attribute("id")?.Value == "primarycontactid").Element("parameters")!;
            Assert.AreEqual($"{{{defaultView.ToString().ToUpperInvariant()}}}", parameters.Element("DefaultViewId")?.Value);
            StringAssert.Contains(parameters.Element("AvailableViewIds")?.Value ?? "", secondView.ToString().ToUpperInvariant());
            Assert.AreEqual("true", parameters.Element("DisableViewPicker")?.Value);
            Assert.AreEqual("true", parameters.Element("DisableMru")?.Value);
            Assert.AreEqual("true", parameters.Element("DisableQuickFind")?.Value);
            Assert.AreEqual("contact_customer_accounts", parameters.Element("FilterRelationshipName")?.Value);
            Assert.AreEqual("parentaccountid", parameters.Element("DependentAttributeName")?.Value);
            Assert.AreEqual("account", parameters.Element("DependentAttributeType")?.Value);
            Assert.AreEqual("false", parameters.Element("AllowFilterOff")?.Value);

            var clearOp = ParseOp("""{"action":"manage_lookup","manage_action":"update","field":"primarycontactid","clear_filter":true}""");
            ops.ApplyLookup(doc, clearOp, "update");
            Assert.IsNull(parameters.Element("FilterRelationshipName"));
            Assert.IsNull(parameters.Element("DependentAttributeName"));
            Assert.IsNull(parameters.Element("DependentAttributeType"));
            Assert.IsNull(parameters.Element("AllowFilterOff"));
        }

        [TestMethod]
        public void ManageFormProperties_UpdatesHeaderDensityImageNavAndMaxWidth()
        {
            var doc = SampleFormDoc();
            var ops = new FormSpecializedControlOperations(null!);

            var op = ParseOp("""
            {
              "action": "manage_form_properties",
              "manage_action": "update",
              "header_density": "HighWithControls",
              "show_image": true,
              "show_navigation_items": false,
              "max_width": 1600
            }
            """);

            ops.ApplyFormProperties(doc, op, "update");
            Assert.AreEqual("HighWithControls", doc.Root!.Attribute("headerdensity")?.Value);
            Assert.AreEqual("true", doc.Root.Attribute("showImage")?.Value);
            Assert.AreEqual("false", doc.Root.Attribute("shownavigationbar")?.Value);
            Assert.AreEqual("1600", doc.Root.Attribute("maxWidth")?.Value);

            // Clearing max_width with 0
            ops.ApplyFormProperties(doc, ParseOp("""{"action":"manage_form_properties","manage_action":"update","max_width":0}"""), "update");
            Assert.IsNull(doc.Root.Attribute("maxWidth"));
            Assert.IsNull(doc.Root.Attribute("maxwidth"));

            // Invalid header_density throws
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                ops.ApplyFormProperties(doc, ParseOp("""{"action":"manage_form_properties","manage_action":"update","header_density":"Invalid"}"""), "update"));

            // Canonical HighReadOnlyValues + alias HighReadOnly
            ops.ApplyFormProperties(doc, ParseOp("""{"action":"manage_form_properties","manage_action":"update","header_density":"HighReadOnlyValues"}"""), "update");
            Assert.AreEqual("HighReadOnlyValues", doc.Root.Attribute("headerdensity")?.Value);

            ops.ApplyFormProperties(doc, ParseOp("""{"action":"manage_form_properties","manage_action":"update","header_density":"Low"}"""), "update");
            Assert.AreEqual("Low", doc.Root.Attribute("headerdensity")?.Value);

            ops.ApplyFormProperties(doc, ParseOp("""{"action":"manage_form_properties","manage_action":"update","header_density":"HighReadOnly"}"""), "update");
            Assert.AreEqual("HighReadOnlyValues", doc.Root.Attribute("headerdensity")?.Value);

            // show_header_flyout convenience flag
            ops.ApplyFormProperties(doc, ParseOp("""{"action":"manage_form_properties","manage_action":"update","show_header_flyout":true}"""), "update");
            Assert.AreEqual("HighWithControls", doc.Root.Attribute("headerdensity")?.Value);

            ops.ApplyFormProperties(doc, ParseOp("""{"action":"manage_form_properties","manage_action":"update","show_header_flyout":false}"""), "update");
            Assert.AreEqual("HighReadOnlyValues", doc.Root.Attribute("headerdensity")?.Value);

            // Combining both header_density and show_header_flyout throws
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                ops.ApplyFormProperties(doc, ParseOp("""{"action":"manage_form_properties","manage_action":"update","header_density":"Low","show_header_flyout":false}"""), "update"));
        }

        [TestMethod]
        public void ManageFields_HeaderOperations_SupportHeaderDensityAndFlyout()
        {
            var doc = SampleFormDoc();
            var builder = new FormXmlBuilder(null!);
            var fieldOps = new FormFieldEventOperations(null!, builder);
            var attrMap = new Dictionary<string, Microsoft.Xrm.Sdk.Metadata.AttributeMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["name"] = new Microsoft.Xrm.Sdk.Metadata.StringAttributeMetadata { LogicalName = "name" }
            };
            var classIdMap = new Dictionary<string, string>();

            // add_header with inline header_density
            var addSummary = fieldOps.ExecuteAddHeaderFields(
                doc,
                ParseOp("""{"action":"manage_fields","manage_action":"add_header","fields":["name"],"header_density":"HighReadOnlyValues"}"""),
                attrMap,
                classIdMap);
            Assert.AreEqual("HighReadOnlyValues", doc.Root!.Attribute("headerdensity")?.Value);
            StringAssert.Contains(addSummary, "headerdensity=HighReadOnlyValues");

            // update_header with show_header_flyout only (no fields array)
            var updSummary = fieldOps.ExecuteUpdateHeaderFields(
                doc,
                ParseOp("""{"action":"manage_fields","manage_action":"update_header","show_header_flyout":true}"""),
                attrMap,
                classIdMap);
            Assert.AreEqual("HighWithControls", doc.Root.Attribute("headerdensity")?.Value);
            StringAssert.Contains(updSummary, "headerdensity=HighWithControls");
        }

        [TestMethod]
        public void ManageSpacer_AddAndRemove_WorksCleanly()
        {
            var doc = SampleFormDoc();
            var ops = new FormSpecializedControlOperations(null!);

            ops.ApplySpacer(doc, ParseOp("""{"action":"manage_spacer","manage_action":"add","tab":"tab_general","section":"sec_main","rowspan":2,"colspan":2}"""), "add");
            var spacerCell = doc.Descendants("cell").FirstOrDefault(c => c.Element("control") == null);
            Assert.IsNotNull(spacerCell);
            Assert.AreEqual("2", spacerCell!.Attribute("rowspan")?.Value);
            Assert.AreEqual("2", spacerCell.Attribute("colspan")?.Value);

            ops.ApplySpacer(doc, ParseOp("""{"action":"manage_spacer","manage_action":"remove","tab":"tab_general","section":"sec_main"}"""), "remove");
            Assert.IsNull(doc.Descendants("cell").FirstOrDefault(c => c.Element("control") == null));
        }

        [TestMethod]
        public void ManageTimer_And_ManageKbSearch_AddUpdateMoveRemove()
        {
            var doc = SampleFormDoc();
            var ops = new FormSpecializedControlOperations(null!);

            // Timer
            ops.ApplyTimer(doc, ParseOp("""
            {
              "action": "manage_timer",
              "manage_action": "add",
              "tab": "tab_general",
              "section": "sec_main",
              "control_id": "sla_timer",
              "label": "SLA Timer",
              "failure_time_field": "resolveby",
              "success_condition_name": "statecode",
              "success_condition_value": "1"
            }
            """), "add");
            var timerCtrl = doc.Descendants("control").FirstOrDefault(c => c.Attribute("id")?.Value == "sla_timer");
            Assert.IsNotNull(timerCtrl);
            Assert.AreEqual("{9C5CA0A1-AB4D-4781-BE7E-89DF86AF5F51}", timerCtrl!.Attribute("classid")?.Value);
            Assert.AreEqual("resolveby", timerCtrl.Element("parameters")?.Element("FailureTimeField")?.Value);

            ops.ApplyTimer(doc, ParseOp("""{"action":"manage_timer","manage_action":"move","control_id":"sla_timer","target_tab":"tab_general","target_section":"sec_other"}"""), "move");
            Assert.IsTrue(doc.Descendants("section").First(s => s.Attribute("name")?.Value == "sec_other")
                .Descendants("control").Any(c => c.Attribute("id")?.Value == "sla_timer"));

            ops.ApplyTimer(doc, ParseOp("""{"action":"manage_timer","manage_action":"remove","control_id":"sla_timer"}"""), "remove");
            Assert.IsNull(doc.Descendants("control").FirstOrDefault(c => c.Attribute("id")?.Value == "sla_timer"));

            // KB Search
            ops.ApplyKbSearch(doc, ParseOp("""
            {
              "action": "manage_kb_search",
              "manage_action": "add",
              "tab": "tab_general",
              "section": "sec_main",
              "control_id": "kb_search",
              "search_for_auto_suggestions_using": "title",
              "number_of_results": 15
            }
            """), "add");
            var kbCtrl = doc.Descendants("control").FirstOrDefault(c => c.Attribute("id")?.Value == "kb_search");
            Assert.IsNotNull(kbCtrl);
            Assert.AreEqual("{F093D5E1-76C1-43D9-82A1-493860514454}", kbCtrl!.Attribute("classid")?.Value);
            Assert.AreEqual("15", kbCtrl.Element("parameters")?.Element("NumberOfResults")?.Value);

            ops.ApplyKbSearch(doc, ParseOp("""{"action":"manage_kb_search","manage_action":"remove","control_id":"kb_search"}"""), "remove");
            Assert.IsNull(doc.Descendants("control").FirstOrDefault(c => c.Attribute("id")?.Value == "kb_search"));
        }

        [TestMethod]
        public void TabContentType_And_SectionAlignmentAndReferencePanel_ApplyCorrectly()
        {
            var doc = SampleFormDoc();
            var tabSec = new FormTabSectionOperations(null!, null!);

            tabSec.ExecuteUpdateTab(doc, ParseOp("""{"action":"manage_tab","manage_action":"update","tab":"tab_general","content_type":"singleComponent"}"""));
            var tab = doc.Descendants("tab").First();
            Assert.AreEqual("singleComponent", tab.Attribute("contenttype")?.Value);

            tabSec.ExecuteUpdateTab(doc, ParseOp("""{"action":"manage_tab","manage_action":"update","tab":"tab_general","content_type":"default"}"""));
            Assert.IsNull(tab.Attribute("contenttype"));

            tabSec.ExecuteUpdateSection(doc, ParseOp("""{"action":"manage_section","manage_action":"update","tab":"tab_general","section":"sec_main","cell_label_alignment":"Right","is_reference_panel":true}"""));
            var sec = doc.Descendants("section").First(s => s.Attribute("name")?.Value == "sec_main");
            Assert.AreEqual("Right", sec.Attribute("celllabelalignment")?.Value);
            Assert.AreEqual("true", sec.Attribute("IsReferencePanel")?.Value);
            Assert.AreEqual("varwidth", sec.Attribute("layout")?.Value);
        }

        [TestMethod]
        public void Subgrid_AllRecordTypes_ChartAndMove_WorksCleanly()
        {
            var doc = SampleFormDoc();
            var subgridOps = new FormSubgridOperations(null!);
            var viewId = Guid.NewGuid();
            var vizId = Guid.NewGuid();

            subgridOps.ExecuteAddSubgrid(doc, ParseOp($$"""
            {
              "action": "manage_subgrid",
              "manage_action": "add",
              "tab": "tab_general",
              "section": "sec_main",
              "label": "All Contacts",
              "control_id": "sg_all_contacts",
              "target_entity": "contact",
              "view_id": "{{viewId}}",
              "auto_expand": "Auto",
              "chart_grid_mode": "All",
              "enable_chart_picker": true,
              "visualization_id": "{{vizId}}",
              "show_label": false,
              "colspan": 2
            }
            """));

            var ctrl = doc.Descendants("control").First(c => c.Attribute("id")?.Value == "sg_all_contacts");
            var cell = ctrl.Ancestors("cell").First();
            var parameters = ctrl.Element("parameters")!;
            Assert.IsNull(parameters.Element("RelationshipName")); // All Record Types
            Assert.AreEqual("Auto", parameters.Element("AutoExpand")?.Value);
            Assert.AreEqual("All", parameters.Element("ChartGridMode")?.Value);
            Assert.AreEqual("true", parameters.Element("EnableChartPicker")?.Value);
            Assert.AreEqual($"{{{vizId.ToString().ToUpperInvariant()}}}", parameters.Element("VisualizationId")?.Value);
            Assert.AreEqual("false", cell.Attribute("showlabel")?.Value);
            Assert.AreEqual("2", cell.Attribute("colspan")?.Value);

            FormSubgridOperations.ExecuteMoveSubgrid(doc, ParseOp("""
            {
              "action": "manage_subgrid",
              "manage_action": "move",
              "control_id": "sg_all_contacts",
              "target_tab": "tab_general",
              "target_section": "sec_other",
              "position": "first"
            }
            """));

            Assert.IsTrue(doc.Descendants("section").First(s => s.Attribute("name")?.Value == "sec_other")
                .Descendants("control").Any(c => c.Attribute("id")?.Value == "sg_all_contacts"));
        }

        [TestMethod]
        public async Task FormSetRoles_IsFallback_BlocksDisablingLastActiveFallback()
        {
            using var fake = new FakeSdkClient();
            var formId = Guid.NewGuid();
            var formEntity = new Entity("systemform", formId)
            {
                ["name"] = "Account Main",
                ["objecttypecode"] = "account",
                ["type"] = new OptionSetValue(2),
                ["formactivationstate"] = new OptionSetValue(1),
                ["iscustomizable"] = new BooleanManagedProperty(true),
                ["formxml"] = """<form><tabs /><DisplayConditions FallbackForm="true" Order="0"><Everyone /></DisplayConditions></form>"""
            };

            fake.OnRetrieveMultiple = _ => new EntityCollection([formEntity]);

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake, dryRun: true)));
            var result = await tool.InvokeAsync(
                resource: "form",
                action: "set_roles",
                id: formId.ToString("D"),
                payload: new JsonObject { ["is_fallback"] = false });

            Assert.IsTrue(result.IsError == true);
            var text = GetText(result);
            StringAssert.Contains(text, "last active fallback");
        }

        [TestMethod]
        public async Task FormCopy_DryRunAndLiveCreate_WorksCleanly()
        {
            using var fake = new FakeSdkClient();
            var sourceId = Guid.NewGuid();
            var createdId = Guid.NewGuid();
            var createdEntities = new List<Entity>();
            var sourceForm = new Entity("systemform", sourceId)
            {
                ["name"] = "Account Main",
                ["description"] = "Primary form",
                ["objecttypecode"] = "account",
                ["type"] = new OptionSetValue(2),
                ["formxml"] = """<form><tabs /></form>"""
            };

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                {
                    return new EntityCollection([new Entity("role", Guid.NewGuid())
                    {
                        ["name"] = "System Administrator"
                    }]);
                }
                if (q is QueryExpression qe && qe.EntityName == "systemform")
                {
                    var isById = qe.Criteria.Conditions.Any(c => c.AttributeName == "formid");
                    return isById ? new EntityCollection([sourceForm]) : new EntityCollection();
                }
                return new EntityCollection();
            };

            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } },
                PublishXmlRequest => new PublishXmlResponse(),
                _ => new OrganizationResponse()
            };

            fake.OnCreate = e =>
            {
                createdEntities.Add(e);
                return createdId;
            };

            var dryTool = new ManageUiTool(new SingleResolver(CreateBundle(fake, dryRun: true)));
            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));

            // 1. Server-level dry-run
            var dryResult = await dryTool.InvokeAsync(
                resource: "form",
                action: "copy",
                id: sourceId.ToString("D"),
                payload: new JsonObject { ["new_name"] = "Account Copy" });
            Assert.IsFalse(dryResult.IsError == true);
            StringAssert.Contains(GetText(dryResult), "Would copy Main Form");

            // 2. Live copy
            var liveResult = await tool.InvokeAsync(
                resource: "form",
                action: "copy",
                id: sourceId.ToString("D"),
                payload: new JsonObject { ["new_name"] = "Account Copy" });
            Assert.IsFalse(liveResult.IsError == true);
            StringAssert.Contains(GetText(liveResult), createdId.ToString("D"));
            Assert.AreEqual(1, createdEntities.Count);
            Assert.AreEqual("Account Copy", createdEntities[0]["name"]);
            Assert.AreEqual("account", createdEntities[0]["objecttypecode"]);
        }

        private static string GetText(CallToolResult result) =>
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://wu03-test.example.invalid");
            public string ConnectedOrgFriendlyName => "WU03 Test";
            public string ConnectedOrgUniqueName => "wu03test";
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
