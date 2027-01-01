#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageForm;

[TestClass]
public sealed class ManageTimelineFormXmlTests
{
    private const string BaseFormXml = """
        <form>
          <tabs>
            <tab name="tab_general" id="{11111111-1111-1111-1111-111111111111}" showlabel="true">
              <labels><label description="General" languagecode="1033" /></labels>
              <columns>
                <column width="100%">
                  <sections>
                    <section name="sec_timeline" id="{22222222-2222-2222-2222-222222222222}" showlabel="true" columns="1">
                      <labels><label description="Timeline" languagecode="1033" /></labels>
                      <rows>
                        <row>
                          <cell id="{33333333-3333-3333-3333-333333333333}">
                            <labels><label description="Name" languagecode="1033" /></labels>
                            <control id="fullname" classid="{4273EDBD-AC1D-40d3-9FB2-095C621B552D}" datafieldname="fullname" />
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

    private static List<JsonElement> ParseOps(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    [TestMethod]
    public void ManageTimeline_AddWithShowActivitiesAndShowNotes_EmitsUClientModulesAndPassesXsdValidation()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);

        // Exact payload from bug report
        var ops = ParseOps("""
        [
          {
            "action": "manage_timeline",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_timeline",
            "control_id": "notescontrol",
            "label": "Timeline",
            "rowspan": 15,
            "default_tab": "Activities",
            "show_activities": true,
            "show_notes": true
          }
        ]
        """);

        var (modifiedXml, summaries, _) = runner.Run(BaseFormXml, "contact", ops);
        Assert.AreEqual(1, summaries.Count);

        var doc = XDocument.Parse(modifiedXml);
        var control = doc.Descendants("control").Single(c => (string?)c.Attribute("id") == "notescontrol");
        var parameters = control.Element("parameters");
        Assert.IsNotNull(parameters);
        Assert.IsNull(parameters.Element("ShowActivities"), "Must not emit XSD-invalid <ShowActivities>.");
        Assert.IsNull(parameters.Element("ShowNotes"), "Must not emit XSD-invalid <ShowNotes>.");
        Assert.AreEqual("ActivitiesTab", parameters.Element("DefaultTabId")?.Value);
        Assert.AreEqual("Activities,Notes", parameters.Element("UClientModules")?.Value);

        var validation = ManageFormTool.ValidateFormXml(modifiedXml);
        Assert.AreEqual(0, validation.Errors.Count, "FormXML XSD validation errors: " + string.Join("; ", validation.Errors));
    }

    [TestMethod]
    public void ManageTimeline_AddAndUpdate_SupportsShowPostsActivitiesRecordSourcesAndCustomConnectors()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);

        var addOps = ParseOps("""
        [
          {
            "action": "manage_timeline",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_timeline",
            "default_tab": "Notes",
            "show_activities": true,
            "show_notes": true,
            "show_posts": true,
            "activities": ["email", "phonecall", "task"],
            "record_sources": { "RecordSources": [{ "Name": "CustomSource", "Enabled": true }] },
            "custom_connectors": ["dev_connector_a", "dev_connector_b"]
          }
        ]
        """);

        var (afterAdd, _, _) = runner.Run(BaseFormXml, "contact", addOps);
        var addDoc = XDocument.Parse(afterAdd);
        var addParams = addDoc.Descendants("control").Single(c => (string?)c.Attribute("id") == "notescontrol").Element("parameters")!;
        Assert.AreEqual("NotesTab", addParams.Element("DefaultTabId")?.Value);
        Assert.AreEqual("Activities,Notes,Posts", addParams.Element("UClientModules")?.Value);
        Assert.AreEqual("email,phonecall,task", addParams.Element("UClientActivities")?.Value);
        StringAssert.Contains(addParams.Element("UClientRecordSourcesJSON")?.Value, "CustomSource");
        Assert.AreEqual("dev_connector_a,dev_connector_b", addParams.Element("UClientCustomConnectors")?.Value);

        var addValidation = ManageFormTool.ValidateFormXml(afterAdd);
        Assert.AreEqual(0, addValidation.Errors.Count, "Add FormXML XSD validation errors: " + string.Join("; ", addValidation.Errors));

        // Update: disable Notes, update activities CSV, clear custom_connectors
        var updateOps = ParseOps("""
        [
          {
            "action": "manage_timeline",
            "manage_action": "update",
            "control_id": "notescontrol",
            "show_notes": false,
            "activities": "email,appointment",
            "custom_connectors": null
          }
        ]
        """);

        var (afterUpdate, _, _) = runner.Run(afterAdd, "contact", updateOps);
        var updateDoc = XDocument.Parse(afterUpdate);
        var updateParams = updateDoc.Descendants("control").Single(c => (string?)c.Attribute("id") == "notescontrol").Element("parameters")!;
        Assert.AreEqual("Activities,Posts", updateParams.Element("UClientModules")?.Value);
        Assert.AreEqual("email,appointment", updateParams.Element("UClientActivities")?.Value);
        Assert.IsNull(updateParams.Element("UClientCustomConnectors"));
        StringAssert.Contains(updateParams.Element("UClientRecordSourcesJSON")?.Value, "CustomSource");

        var updateValidation = ManageFormTool.ValidateFormXml(afterUpdate);
        Assert.AreEqual(0, updateValidation.Errors.Count, "Update FormXML XSD validation errors: " + string.Join("; ", updateValidation.Errors));
    }

    [TestMethod]
    public void ManageTimeline_UpdateStripsLegacyShowActivitiesAndShowNotes()
    {
        var legacyFormXml = """
            <form>
              <tabs>
                <tab name="tab_general" id="{11111111-1111-1111-1111-111111111111}" showlabel="true">
                  <labels><label description="General" languagecode="1033" /></labels>
                  <columns>
                    <column width="100%">
                      <sections>
                        <section name="sec_timeline" id="{22222222-2222-2222-2222-222222222222}" showlabel="true" columns="1">
                          <labels><label description="Timeline" languagecode="1033" /></labels>
                          <rows>
                            <row>
                              <cell id="{33333333-3333-3333-3333-333333333333}" rowspan="15">
                                <labels><label description="Timeline" languagecode="1033" /></labels>
                                <control id="notescontrol" classid="{06375649-C143-495E-A496-C962E5B4488E}" disabled="false">
                                  <parameters>
                                    <ShowActivities>true</ShowActivities>
                                    <ShowNotes>true</ShowNotes>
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

        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);
        var ops = ParseOps("""[{"action":"manage_timeline","manage_action":"update","show_posts":false}]""");
        var (modifiedXml, _, _) = runner.Run(legacyFormXml, "contact", ops);

        var doc = XDocument.Parse(modifiedXml);
        var parameters = doc.Descendants("control").Single(c => (string?)c.Attribute("id") == "notescontrol").Element("parameters")!;
        Assert.IsNull(parameters.Element("ShowActivities"));
        Assert.IsNull(parameters.Element("ShowNotes"));
        Assert.AreEqual("Activities,Notes", parameters.Element("UClientModules")?.Value);

        var validation = ManageFormTool.ValidateFormXml(modifiedXml);
        Assert.AreEqual(0, validation.Errors.Count, "FormXML XSD validation errors: " + string.Join("; ", validation.Errors));
    }

    [TestMethod]
    public void FormXmlXsd_AcceptsUClientRecordSourcesJsonAndOtherUciTimelineParameters()
    {
        var xml = """
            <form>
              <tabs>
                <tab name="tab_general" id="{11111111-1111-1111-1111-111111111111}" showlabel="true">
                  <labels><label description="General" languagecode="1033" /></labels>
                  <columns>
                    <column width="100%">
                      <sections>
                        <section name="sec_timeline" id="{22222222-2222-2222-2222-222222222222}" showlabel="true" columns="1">
                          <labels><label description="Timeline" languagecode="1033" /></labels>
                          <rows>
                            <row>
                              <cell id="{33333333-3333-3333-3333-333333333333}" rowspan="15">
                                <labels><label description="Timeline" languagecode="1033" /></labels>
                                <control id="notescontrol" classid="{06375649-C143-495E-A496-C962E5B4488E}" disabled="false">
                                  <parameters>
                                    <UClientUniqueName>Timeline</UClientUniqueName>
                                    <UClientModules>Activities,Notes,Posts</UClientModules>
                                    <UClientRecordSourcesJSON>{"RecordSources":[]}</UClientRecordSourcesJSON>
                                    <UClientCustomConnectors>conn_1</UClientCustomConnectors>
                                    <UClientDefaultFilterJSON>{}</UClientDefaultFilterJSON>
                                    <UClientActivitiesConfigurationJSON>{}</UClientActivitiesConfigurationJSON>
                                    <UClientEnableSearchBar>true</UClientEnableSearchBar>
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

        var validation = ManageFormTool.ValidateFormXml(xml);
        Assert.AreEqual(0, validation.Errors.Count, "FormXML XSD validation errors: " + string.Join("; ", validation.Errors));
    }
}
