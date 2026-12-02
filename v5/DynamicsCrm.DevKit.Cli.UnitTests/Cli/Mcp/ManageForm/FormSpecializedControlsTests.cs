#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageForm;

[TestClass]
public sealed class FormSpecializedControlsTests
{
    private const string BaseFormXml = """
        <form>
          <tabs>
            <tab name="tab_general" id="{11111111-1111-1111-1111-111111111111}" showlabel="true">
              <labels><label description="General" languagecode="1033" /></labels>
              <columns>
                <column width="100%">
                  <sections>
                    <section name="sec_info" id="{22222222-2222-2222-2222-222222222222}" showlabel="true" columns="1">
                      <labels><label description="Info" languagecode="1033" /></labels>
                      <rows>
                        <row>
                          <cell id="{33333333-3333-3333-3333-333333333333}">
                            <labels><label description="Name" languagecode="1033" /></labels>
                            <control id="name" classid="{4273EDBD-AC1D-40d3-9FB2-095C621B552D}" datafieldname="name" />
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
    public void AddUpdateRemoveQuickViewFormComponentTimelineAndIFrame()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);
        var qvGuid = Guid.NewGuid();
        var fcGuid = Guid.NewGuid();

        var opsJson = $$"""
        [
          {
            "action": "manage_quick_view",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "control_id": "qv_contact",
            "lookup_field": "primarycontactid",
            "related_entity": "contact",
            "quick_form_id": "{{qvGuid:D}}",
            "label": "Primary Contact"
          },
          {
            "action": "manage_form_component",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "control_id": "fc_contact",
            "lookup_field": "primarycontactid",
            "related_entity": "contact",
            "related_form_id": "{{fcGuid:D}}",
            "form_factors": [2]
          },
          {
            "action": "manage_timeline",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "default_tab": "Activities",
            "show_notes": true
          },
          {
            "action": "manage_iframe",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "control_id": "portal",
            "url": "https://portal.example.com/embed",
            "pass_parameters": true,
            "scrolling": "yes"
          }
        ]
        """;

        var ops = ParseOps(opsJson);
        var (modifiedXml, summaries, _) = runner.Run(BaseFormXml, "account", ops);
        Assert.AreEqual(4, summaries.Count);

        var doc = XDocument.Parse(modifiedXml);
        Assert.IsNotNull(doc.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "qv_contact"));
        Assert.IsNotNull(doc.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "fc_contact"));
        Assert.IsNotNull(doc.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "notescontrol"));
        Assert.IsNotNull(doc.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "IFRAME_portal"));
        Assert.IsTrue(doc.Descendants("customControl").Any(c => (string?)c.Attribute("name") == "MscrmControls.Form.FormControl"));

        // Duplicate timeline rejected
        var dupTimeline = ParseOps("""[{"action":"manage_timeline","manage_action":"add","tab":"tab_general","section":"sec_info"}]""");
        Assert.ThrowsExactly<InvalidOperationException>(() => runner.Run(modifiedXml, "account", dupTimeline));

        // Remove form component cleans up controlDescription
        var removeFc = ParseOps("""[{"action":"manage_form_component","manage_action":"remove","control_id":"fc_contact"}]""");
        var (afterRemove, _, _) = runner.Run(modifiedXml, "account", removeFc);
        var docAfter = XDocument.Parse(afterRemove);
        Assert.IsNull(docAfter.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "fc_contact"));
        Assert.IsFalse(docAfter.Descendants("customControl").Any(c => (string?)c.Attribute("name") == "MscrmControls.Form.FormControl"));
    }

    private static List<JsonElement> ParseOps(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }
}
