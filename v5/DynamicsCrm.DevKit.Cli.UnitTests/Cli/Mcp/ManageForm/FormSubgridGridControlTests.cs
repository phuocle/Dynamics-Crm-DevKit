#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageForm
{
    [TestClass]
    public sealed class FormSubgridGridControlTests
    {
        private const string SampleSubgridFormXml = """
            <form>
              <tabs>
                <tab name="tab_general">
                  <columns>
                    <column width="100%">
                      <sections>
                        <section name="sec_subgrid">
                          <rows>
                            <row>
                              <cell id="{11111111-1111-1111-1111-111111111111}" rowspan="6" colspan="1">
                                <labels><label description="Contacts" languagecode="1033" /></labels>
                                <control id="Contacts_Subgrid" classid="{E7A81278-8635-4D9E-8D4D-59480B391C5B}" indicationOfSubgrid="true">
                                  <parameters>
                                    <TargetEntityType>contact</TargetEntityType>
                                    <ViewId>{22222222-2222-2222-2222-222222222222}</ViewId>
                                    <ViewIds>{22222222-2222-2222-2222-222222222222}</ViewIds>
                                    <RelationshipName>contact_customer_accounts</RelationshipName>
                                    <EnableViewPicker>false</EnableViewPicker>
                                    <EnableQuickFind>true</EnableQuickFind>
                                    <RecordsPerPage>10</RecordsPerPage>
                                  </parameters>
                                </control>
                              </cell>
                            </row>
                          </rows>
                        </section>
                      </sections>
                    </column>
                  </columns>
                </tab>
              </tabs>
            </form>
            """;

        [TestMethod]
        public void ManageSubgrid_BindUpdateUnbindControl_PreservesSubgridParamsAndFallback()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = _ => new Microsoft.Xrm.Sdk.EntityCollection();
            var runner = new FormXmlOperationsRunner(fake.Client);
            var nestedViewId = Guid.NewGuid();

            // 1. bind_control
            var bindOp = JsonDocument.Parse($$"""
                [{
                  "action": "manage_subgrid",
                  "manage_action": "bind_control",
                  "control_id": "Contacts_Subgrid",
                  "enable_dropdown_color": true,
                  "enable_editing": true,
                  "reflow_behavior": "Reflow",
                  "grid_customizer_control_full_name": "Contoso.ContactGridCustomizer",
                  "nested_grid": {
                    "target_entity": "task",
                    "view_id": "{{nestedViewId:D}}",
                    "relationship_name": "Contact_Tasks"
                  }
                }]
                """).RootElement.EnumerateArray().ToList();

            var (boundXml, bindSummaries, _) = runner.Run(SampleSubgridFormXml, "account", bindOp);
            Assert.HasCount(1, bindSummaries);
            StringAssert.Contains(bindSummaries[0], PowerAppsGridControlBuilder.PowerAppsOneGridName);

            var boundDoc = XDocument.Parse(boundXml);
            var control = boundDoc.Descendants("control").Single(c => (string?)c.Attribute("id") == "Contacts_Subgrid");
            Assert.AreEqual("{F9A8A302-114E-466A-B582-6771B2AE0D92}", control.Attribute("classid")!.Value);

            // Native subgrid parameters are preserved
            var nativeParams = control.Element("parameters")!;
            Assert.AreEqual("contact_customer_accounts", nativeParams.Element("RelationshipName")!.Value);
            Assert.AreEqual("contact", nativeParams.Element("TargetEntityType")!.Value);
            Assert.AreEqual("10", nativeParams.Element("RecordsPerPage")!.Value);
            Assert.AreEqual("true", nativeParams.Element("EnableQuickFind")!.Value);

            // OOB fallback and 3 client formFactors exist
            var uniqueId = control.Attribute("uniqueid")!.Value;
            var desc = boundDoc.Root!.Element("controlDescriptions")!.Elements("controlDescription")
                .Single(d => (string?)d.Attribute("forControl") == uniqueId);
            Assert.IsNotNull(desc.Elements("customControl").SingleOrDefault(c =>
                string.Equals((string?)c.Attribute("id"), "{E7A81278-8635-4D9E-8D4D-59480B391C5B}", StringComparison.OrdinalIgnoreCase)));

            var webCtrl = desc.Elements("customControl").Single(c => (string?)c.Attribute("formFactor") == "2");
            Assert.AreEqual(PowerAppsGridControlBuilder.PowerAppsOneGridName, webCtrl.Attribute("name")!.Value);
            var webParams = webCtrl.Element("parameters")!;
            Assert.AreEqual("yes", webParams.Element("EnableDropdownColor")!.Value);
            Assert.AreEqual("yes", webParams.Element("EnableEditing")!.Value);
            Assert.AreEqual("Reflow", webParams.Element("ReflowBehavior")!.Value);
            Assert.AreEqual("Contoso.ContactGridCustomizer", webParams.Element("GridCustomizerControlFullName")!.Value);
            Assert.IsNotNull(webParams.Elements("data-set").SingleOrDefault(ds => (string?)ds.Attribute("name") == "Items"));
            Assert.IsNotNull(webParams.Elements("data-set").SingleOrDefault(ds => (string?)ds.Attribute("name") == "ChildItems"));

            // 2. update_control on Web (2) only
            var updateOp = JsonDocument.Parse("""
                [{
                  "action": "manage_subgrid",
                  "manage_action": "update_control",
                  "control_id": "Contacts_Subgrid",
                  "enable_grouping": true,
                  "form_factors": [2]
                }]
                """).RootElement.EnumerateArray().ToList();

            var (updatedXml, _, _) = runner.Run(boundXml, "account", updateOp);
            var updatedDoc = XDocument.Parse(updatedXml);
            var updatedWebParams = updatedDoc.Root!.Element("controlDescriptions")!
                .Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "2")
                .Element("parameters")!;
            Assert.AreEqual("yes", updatedWebParams.Element("EnableGrouping")!.Value);
            Assert.AreEqual("yes", updatedWebParams.Element("EnableDropdownColor")!.Value);
            Assert.AreEqual("Contoso.ContactGridCustomizer", updatedWebParams.Element("GridCustomizerControlFullName")!.Value);
            Assert.IsNotNull(updatedWebParams.Elements("data-set").SingleOrDefault(ds => (string?)ds.Attribute("name") == "ChildItems"));

            // 3. Partial unbind (Phone=0)
            var partialUnbindOp = JsonDocument.Parse("""
                [{
                  "action": "manage_subgrid",
                  "manage_action": "unbind_control",
                  "control_id": "Contacts_Subgrid",
                  "form_factors": [0]
                }]
                """).RootElement.EnumerateArray().ToList();

            var (partialXml, _, _) = runner.Run(updatedXml, "account", partialUnbindOp);
            var partialDoc = XDocument.Parse(partialXml);
            var phoneCtrl = partialDoc.Root!.Element("controlDescriptions")!
                .Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "0");
            Assert.IsNull(phoneCtrl.Attribute("name"));
            Assert.AreEqual("{E7A81278-8635-4D9E-8D4D-59480B391C5B}", phoneCtrl.Attribute("id")!.Value);

            // 4. Full unbind restores OOB classid and removes controlDescriptions
            var fullUnbindOp = JsonDocument.Parse("""
                [{
                  "action": "manage_subgrid",
                  "manage_action": "unbind_control",
                  "control_id": "Contacts_Subgrid"
                }]
                """).RootElement.EnumerateArray().ToList();

            var (unboundXml, _, _) = runner.Run(partialXml, "account", fullUnbindOp);
            var unboundDoc = XDocument.Parse(unboundXml);
            var unboundControl = unboundDoc.Descendants("control").Single(c => (string?)c.Attribute("id") == "Contacts_Subgrid");
            Assert.AreEqual("{E7A81278-8635-4D9E-8D4D-59480B391C5B}", unboundControl.Attribute("classid")!.Value);
            Assert.IsNull(unboundDoc.Root!.Element("controlDescriptions"));
        }
    }
}
