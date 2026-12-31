#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using System;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.C;

[TestClass]
[DoNotParallelize]
public sealed class FormSpecializedControlOperationsBoostTests
{
    private const string QuickViewClass = "{5C5600E0-1D6E-4205-A272-BE80DA87FD42}";
    private static readonly Guid QvId = Guid.NewGuid();
    private static readonly Guid FcId = Guid.NewGuid();

    private static XDocument Doc() => XDocument.Parse(
        "<form><tabs>" +
        "<tab name='t1'><labels><label description='Tab One' languagecode='1033'/></labels><columns><column><sections>" +
        "<section name='s1'><labels><label description='Sec One' languagecode='1033'/></labels><rows>" +
        "<row><cell id='{c0}'><control id='firstname' datafieldname='firstname' classid='{4273EDBD-AC1D-40d3-9FB2-095C621B552D}'/></cell></row>" +
        "</rows></section>" +
        "<section name='s2'><labels><label description='Sec Two' languagecode='1033'/></labels></section>" +
        "</sections></column></columns></tab>" +
        "<tab name='t2'><columns><column><sections><section name='s3'/></sections></column></columns></tab>" +
        "</tabs></form>");

    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static (BoostStore store, FormSpecializedControlOperations ops) Make()
    {
        var s = new BoostStore();
        s.List("systemform").Add(new Entity("systemform", QvId) { ["name"] = "Card", ["objecttypecode"] = "contact", ["type"] = 6 });
        s.List("systemform").Add(new Entity("systemform", FcId) { ["name"] = "Info", ["objecttypecode"] = "contact", ["type"] = 2 });
        s.List("systemform").Add(new Entity("systemform", Guid.NewGuid()) { ["name"] = "Dup", ["objecttypecode"] = "contact", ["type"] = 2 });
        s.List("systemform").Add(new Entity("systemform", Guid.NewGuid()) { ["name"] = "Dup", ["objecttypecode"] = "contact", ["type"] = 2 });
        return (s, new FormSpecializedControlOperations(s.Fake.Client));
    }

    private static void Throws(Func<string> f, string contains)
    {
        var ex = Assert.ThrowsExactly<InvalidOperationException>(() => f());
        StringAssert.Contains(ex.Message, contains);
    }

    [TestMethod]
    public void QuickView_Lifecycle()
    {
        var (s, o) = Make();
        using var _ = s;
        var d = Doc();
        Throws(() => o.ApplyQuickView(d, J("{}"), "bogus"), "Unknown manage_action");
        Throws(() => o.ApplyQuickView(d, J("{\"zzz\":1}"), "add"), "Unsupported key");
        Throws(() => o.ApplyQuickView(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"lookup_field\":\"parentcustomerid\",\"related_entity\":\"contact\",\"quick_form_id\":\"Missing\"}"), "add"), "not found");

        var msg = o.ApplyQuickView(d, J("{\"tab\":\"Tab One\",\"section\":\"Sec One\",\"control_id\":\"qv1\",\"lookup_field\":\"parentcustomerid\",\"related_entity\":\"CONTACT\",\"quick_form_id\":\"Card\",\"label\":\"QV\",\"position\":\"first\"}"), "add");
        StringAssert.Contains(msg, "add 'qv1'");
        Throws(() => o.ApplyQuickView(d, J($"{{\"tab\":\"t1\",\"section\":\"s1\",\"control_id\":\"qv1\",\"lookup_field\":\"x\",\"related_entity\":\"contact\",\"quick_form_id\":\"{QvId}\"}}"), "add"), "already exists");
        o.ApplyQuickView(d, J($"{{\"tab\":\"t1\",\"section\":\"s1\",\"lookup_field\":\"x\",\"related_entity\":\"contact\",\"quick_form_id\":\"{QvId:B}\",\"position\":\"after:qv1\"}}"), "add");

        o.ApplyQuickView(d, J($"{{\"control_id\":\"qv1\",\"quick_form_id\":\"{QvId}\",\"label\":\"New\",\"rowspan\":3,\"colspan\":2,\"visible\":false,\"show_label\":true}}"), "update");
        o.ApplyQuickView(d, J("{\"control_id\":\"qv1\",\"quick_form_id\":\"Card\"}"), "update");
        Throws(() => o.ApplyQuickView(d, J("{\"control_id\":\"firstname\",\"label\":\"x\"}"), "update"), "not a Quick View");
        Throws(() => o.ApplyQuickView(d, J("{\"control_id\":\"nope\"}"), "update"), "not found");
        StringAssert.Contains(o.ApplyQuickView(d, J("{\"control_id\":\"qv1\",\"target_tab\":\"t2\",\"target_section\":\"s3\"}"), "move"), "move");
        StringAssert.Contains(o.ApplyQuickView(d, J("{\"control_id\":\"qv1\"}"), "remove"), "remove");
    }

    [TestMethod]
    public void FormComponent_Lifecycle()
    {
        var (s, o) = Make();
        using var _ = s;
        var d = Doc();
        Throws(() => o.ApplyFormComponent(d, J("{}"), "bogus"), "Unknown manage_action");
        Throws(() => o.ApplyFormComponent(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"lookup_field\":\"a\",\"related_entity\":\"contact\",\"related_form_id\":\"Dup\"}"), "add"), "Multiple");
        Throws(() => o.ApplyFormComponent(d, J($"{{\"tab\":\"t1\",\"section\":\"s1\",\"lookup_field\":\"a\",\"related_entity\":\"contact\",\"related_form_id\":\"{FcId}\",\"form_factors\":[]}}"), "add"), "form_factors");
        Throws(() => o.ApplyFormComponent(d, J($"{{\"tab\":\"t1\",\"section\":\"s1\",\"lookup_field\":\"a\",\"related_entity\":\"contact\",\"related_form_id\":\"{FcId}\",\"form_factors\":[9]}}"), "add"), "form_factors");

        o.ApplyFormComponent(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"control_id\":\"fc1\",\"lookup_field\":\"A\",\"related_entity\":\"contact\",\"related_form_id\":\"Info\",\"position\":\"before:firstname\"}"), "add");
        Assert.AreEqual(1, d.Root!.Element("controlDescriptions")!.Elements().Count());
        Throws(() => o.ApplyFormComponent(d, J($"{{\"tab\":\"t1\",\"section\":\"s1\",\"control_id\":\"fc1\",\"lookup_field\":\"a\",\"related_entity\":\"contact\",\"related_form_id\":\"{FcId}\"}}"), "add"), "already exists");
        o.ApplyFormComponent(d, J($"{{\"tab\":\"t1\",\"section\":\"s1\",\"lookup_field\":\"b\",\"related_entity\":\"contact\",\"related_form_id\":\"{FcId}\",\"form_factors\":[2,2,0]}}"), "add");

        o.ApplyFormComponent(d, J("{\"control_id\":\"fc1\",\"label\":\"L\"}"), "update");
        o.ApplyFormComponent(d, J($"{{\"control_id\":\"fc1\",\"related_form_id\":\"{FcId}\"}}"), "update");
        o.ApplyFormComponent(d, J("{\"control_id\":\"fc1\",\"form_factors\":[2]}"), "update");
        StringAssert.Contains(o.ApplyFormComponent(d, J("{\"control_id\":\"fc1\",\"target_tab\":\"t2\",\"target_section\":\"s3\"}"), "move"), "move");
        Assert.IsNotNull(d.Descendants("tab").First(t => (string?)t.Attribute("name") == "t2").Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "fc1"));
        Assert.AreEqual(2, d.Root!.Element("controlDescriptions")!.Elements().Count());
        Throws(() => o.ApplyFormComponent(d, J("{\"control_id\":\"firstname\"}"), "update"), "not a Form Component");
        StringAssert.Contains(o.ApplyFormComponent(d, J("{\"control_id\":\"fc1\"}"), "remove"), "remove");
    }

    [TestMethod]
    public void Timeline_Lifecycle()
    {
        var (s, o) = Make();
        using var _ = s;
        var d = Doc();
        Throws(() => o.ApplyTimeline(d, J("{}"), "update"), "No Timeline");
        Throws(() => o.ApplyTimeline(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"default_tab\":\"bad\"}"), "add"), "default_tab");
        o.ApplyTimeline(d, J("{\"tab\":\"t1\",\"section\":\"s2\",\"default_tab\":\"notes\",\"show_activities\":true,\"show_notes\":false}"), "add");
        Throws(() => o.ApplyTimeline(d, J("{\"tab\":\"t1\",\"section\":\"s1\"}"), "add"), "already exists");
        o.ApplyTimeline(d, J("{\"default_tab\":\"Posts\",\"label\":\"TL\"}"), "update");
        o.ApplyTimeline(d, J("{\"control_id\":\"notescontrol\",\"show_notes\":true}"), "update");
        o.ApplyTimeline(d, J("{\"target_tab\":\"t2\",\"target_section\":\"s3\",\"position\":\"first\"}"), "move");
        o.ApplyTimeline(d, J("{}"), "remove");

        o.ApplyTimeline(d, J("{\"tab\":\"t1\",\"section\":\"s1\"}"), "add");
        o.ApplyTimeline(d, J("{\"control_id\":\"notescontrol\"}"), "update");
    }

    [TestMethod]
    public void IFrame_Lifecycle()
    {
        var (s, o) = Make();
        using var _ = s;
        var d = Doc();
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"ftp://x\"}"), "add"), "Invalid IFRAME");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"scrolling\":\"bad\"}"), "add"), "scrolling");
        o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"pass_parameters\":true,\"security\":false,\"border\":false,\"scrolling\":\"YES\"}"), "add");
        o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"control_id\":\"IFRAME_a\"}"), "add");
        o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"control_id\":\"b\",\"position\":\"last\"}"), "add");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"control_id\":\"b\"}"), "add"), "already exists");
        o.ApplyIFrame(d, J("{\"control_id\":\"IFRAME_b\",\"url\":\"http://y.io\",\"pass_parameters\":false,\"security\":true,\"border\":true,\"scrolling\":\"no\",\"label\":\"X\"}"), "update");
        Throws(() => o.ApplyIFrame(d, J("{\"control_id\":\"IFRAME_b\",\"url\":\"nope\"}"), "update"), "Invalid IFRAME");
        o.ApplyIFrame(d, J("{\"control_id\":\"IFRAME_b\",\"target_tab\":\"t2\",\"target_section\":\"s3\"}"), "move");
        o.ApplyIFrame(d, J("{\"control_id\":\"IFRAME_b\"}"), "remove");
        Throws(() => o.ApplyIFrame(d, J("{\"control_id\":\"IFRAME_b\"}"), "move"), "not found");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"zz\",\"section\":\"s1\",\"url\":\"https://x.io\"}"), "add"), "Tab");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"zz\",\"url\":\"https://x.io\"}"), "add"), "Section");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"position\":\"weird\"}"), "add"), "Invalid position");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"position\":\"after:zzz\"}"), "add"), "anchor");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"rowspan\":0}"), "add"), "positive");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":1}"), "add"), "must be a string");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"border\":\"x\"}"), "add"), "boolean");
        Throws(() => o.ApplyIFrame(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"url\":\"https://x.io\",\"rowspan\":\"x\"}"), "add"), "integer");
    }

    [TestMethod]
    public void Lookup_Paths()
    {
        var (s, o) = Make();
        using var _ = s;
        var d = Doc();
        var g1 = Guid.NewGuid();
        var g2 = Guid.NewGuid();
        Throws(() => o.ApplyLookup(d, J("{}"), "add"), "Unknown manage_action");
        Throws(() => o.ApplyLookup(d, J("{}"), "update"), "requires");
        Throws(() => o.ApplyLookup(d, J("{\"field\":\"zzz\"}"), "update"), "not found");
        Throws(() => o.ApplyLookup(d, J("{\"field\":\"firstname\",\"default_view_id\":\"bad\"}"), "update"), "GUID");
        Throws(() => o.ApplyLookup(d, J("{\"field\":\"firstname\",\"available_view_ids\":[\"bad\"]}"), "update"), "GUID");
        Throws(() => o.ApplyLookup(d, J("{\"field\":\"firstname\",\"available_view_ids\":\"x\"}"), "update"), "array");

        var msg = o.ApplyLookup(d, J($"{{\"control_id\":\"firstname\",\"default_view_id\":\"{g1:B}\",\"available_view_ids\":[\"{g1}\",\"{g2:B}\"],\"disable_view_picker\":true,\"disable_mru\":false,\"disable_quick_find\":true,\"filter_relationship_name\":\"r\",\"dependent_attribute_name\":\"a\",\"dependent_attribute_type\":\"lookup\",\"allow_filter_off\":true}}"), "update");
        StringAssert.Contains(msg, "firstname");
        Assert.IsNotNull(d.Descendants("FilterRelationshipName").FirstOrDefault());
        o.ApplyLookup(d, J("{\"field\":\"firstname\",\"clear_filter\":true,\"available_view_ids\":null}"), "update");
        Assert.IsNull(d.Descendants("FilterRelationshipName").FirstOrDefault());

        var dup = Doc();
        dup.Descendants("section").First().Element("rows")!.Add(new XElement("row", new XElement("cell", new XElement("control", new XAttribute("id", "other"), new XAttribute("datafieldname", "firstname")))));
        Throws(() => o.ApplyLookup(dup, J("{\"field\":\"firstname\"}"), "update"), "Multiple");
    }

    [TestMethod]
    public void FormProperties_Paths()
    {
        var (s, o) = Make();
        using var _ = s;
        var d = Doc();
        Throws(() => o.ApplyFormProperties(d, J("{}"), "add"), "Unknown manage_action");
        Throws(() => o.ApplyFormProperties(d, J("{}"), "update"), "at least one");
        Throws(() => o.ApplyFormProperties(d, J("{\"header_density\":\"Low\",\"show_header_flyout\":true}"), "update"), "not both");
        Throws(() => o.ApplyFormProperties(d, J("{\"header_density\":\"zzz\"}"), "update"), "header_density");
        Throws(() => o.ApplyFormProperties(d, J("{\"max_width\":100}"), "update"), "320");
        Throws(() => o.ApplyFormProperties(d, J("{\"max_width\":\"x\"}"), "update"), "integer");

        foreach (var den in new[] { "HighWithControls", "highreadonly", "HighReadOnlyValues", "low" })
            o.ApplyFormProperties(d, J($"{{\"header_density\":\"{den}\"}}"), "update");
        o.ApplyFormProperties(d, J("{\"show_header_flyout\":false}"), "update");
        o.ApplyFormProperties(d, J("{\"show_header_flyout\":true}"), "update");
        var msg = o.ApplyFormProperties(d, J("{\"show_image\":true,\"show_navigation_items\":false,\"max_width\":800}"), "update");
        StringAssert.Contains(msg, "maxWidth=800");
        StringAssert.Contains(o.ApplyFormProperties(d, J("{\"max_width\":0}"), "update"), "cleared");
        StringAssert.Contains(o.ApplyFormProperties(d, J("{\"max_width\":null}"), "update"), "cleared");
        Assert.IsNull(d.Root!.Attribute("maxWidth"));
    }

    [TestMethod]
    public void Spacer_Paths()
    {
        var (s, o) = Make();
        using var _ = s;
        var d = Doc();
        Throws(() => o.ApplySpacer(d, J("{}"), "move"), "Unknown manage_action");
        Throws(() => o.ApplySpacer(d, J("{}"), "update"), "Unknown manage_action");
        Throws(() => o.ApplySpacer(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"colspan\":0}"), "add"), "positive");
        o.ApplySpacer(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"cell_id\":\"sp1\",\"colspan\":2,\"rowspan\":2}"), "add");
        o.ApplySpacer(d, J("{\"tab\":\"t1\",\"section\":\"s1\"}"), "add");
        StringAssert.Contains(o.ApplySpacer(d, J("{\"cell_id\":\"sp1\"}"), "remove"), "sp1");
        StringAssert.Contains(o.ApplySpacer(d, J("{\"tab\":\"t1\",\"section\":\"s1\"}"), "remove"), "remove");
        Throws(() => o.ApplySpacer(d, J("{\"cell_id\":\"gone\"}"), "remove"), "not found");
    }

    [TestMethod]
    public void Timer_And_KbSearch_Lifecycle()
    {
        var (s, o) = Make();
        using var _ = s;
        var d = Doc();
        Throws(() => o.ApplyTimer(d, J("{\"tab\":\"t1\",\"section\":\"s1\"}"), "add"), "failure_time_field");
        o.ApplyTimer(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"failure_time_field\":\"SLA_Time\",\"success_condition_name\":\"a\",\"success_condition_value\":1,\"warning_condition_name\":\"  \",\"cancel_condition_value\":null,\"failure_condition_name\":\"f\"}"), "add");
        Throws(() => o.ApplyTimer(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"failure_time_field\":\"x\",\"control_id\":\"SLA_Timer\"}"), "add"), "already exists");
        o.ApplyTimer(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"failure_time_field\":\"x\"}"), "add");
        o.ApplyTimer(d, J("{\"control_id\":\"SLA_Timer\",\"failure_time_field\":\"Y\",\"pause_condition_name\":\"p\",\"label\":\"L\"}"), "update");
        o.ApplyTimer(d, J("{\"control_id\":\"SLA_Timer\",\"target_section\":\"s2\"}"), "move");
        o.ApplyTimer(d, J("{\"control_id\":\"SLA_Timer\"}"), "remove");
        Throws(() => o.ApplyTimer(d, J("{\"control_id\":\"SLA_Timer\"}"), "remove"), "not found");

        o.ApplyKbSearch(d, J("{\"tab\":\"t1\",\"section\":\"s1\"}"), "add");
        Throws(() => o.ApplyKbSearch(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"control_id\":\"kbsearch\"}"), "add"), "already exists");
        Throws(() => o.ApplyKbSearch(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"number_of_results\":99}"), "add"), "between 1 and 50");
        o.ApplyKbSearch(d, J("{\"tab\":\"t1\",\"section\":\"s1\",\"control_id\":\"kb2\",\"search_for_auto_suggestions_using\":\"title\",\"auto_suggestion_source\":1,\"filter_results\":2,\"allow_changing_filters_on_search\":true,\"show_contextual_actions\":0,\"number_of_results\":5}"), "add");
        o.ApplyKbSearch(d, J("{\"control_id\":\"kb2\",\"number_of_results\":7,\"label\":\"K\"}"), "update");
        o.ApplyKbSearch(d, J("{\"control_id\":\"kb2\",\"target_tab\":\"t2\",\"target_section\":\"s3\"}"), "move");
        o.ApplyKbSearch(d, J("{\"control_id\":\"kb2\"}"), "remove");
    }
}
