using DynamicsCrm.DevKit.Shared.Logic;
using DynamicsCrm.DevKit.Shared.Models;
using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog.DialogSpecHelper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageDialog;

[TestClass]
public sealed class DialogAdvancedTests
{
    [TestMethod]
    public async Task GeneratorParity()
    {
        var xml = DialogFixtures.Gold;
        var tab = xml.Descendants("tab").Single();
        foreach (string band in new[] { "header", "footer" })
        {
            var e = xml.Element(band)!;
            e.Remove(); e.Name = "tab" + band; tab.Add(e);
        }
        var model = new SystemForm { Name = "Test", UniqueName = "all_test", FormXml = xml.ToString() };
        var (js, dts) = await JsDialog.GetJsDialogCodeAsync(null!, model);
        var ts = await TsDialog.GetTsDialogCodeAsync(null!, model);
        foreach (var id in new[] { "all_title", "all_reason", "all_confirm", "all_cancel" })
        {
            Assert.AreEqual(2, js.Split(id).Length, id);
            Assert.AreEqual(2, dts.Split(id + ":").Length, id);
            StringAssert.Contains(ts, id);
        }
    }

    [TestMethod]
    [DataRow("email")]
    [DataRow("url")]
    [DataRow("ticker")]
    [DataRow("decimal")]
    [DataRow("currency")]
    [DataRow("float")]
    [DataRow("datetime")]
    [DataRow("language")]
    [DataRow("timezone")]
    [DataRow("duration")]
    [DataRow("checkbox")]
    [DataRow("boolean_select")]
    [DataRow("choice")]
    [DataRow("multi_choice")]
    public void TypesAndDynamicOptions(string kind)
    {
        var s = Spec; var c = Field(s);
        c["kind"] = kind;
        if (kind is not ("email" or "url" or "ticker")) c.Remove("max_length");
        if (kind is "decimal" or "float" or "currency") { c["min"] = -0.25m; c["max"] = 10; c["precision"] = 2; }
        if (kind == "datetime") c["format"] = "Date";
        if (kind is "choice" or "multi_choice" or "checkbox" or "boolean_select")
        {
            c["source"] = JsonNode.Parse("""{"mode":"dynamic","initializer":"App.load","options":[{"value":0,"label":"No"},{"value":1,"label":"Yes"}]}""");
            Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(s)));
            s["events"]!.AsArray().Add(new JsonObject { ["name"] = "onload", ["function"] = "App.load", ["library"] = "all_/dialogs/reject.js" });
            if (kind != "multi_choice") c["default_value"] = 0;
        }
        var xml = DialogCompiler.Build(DialogCompiler.Parse(s));
        Assert.IsEmpty(DialogSchema.Validate(xml));
        if (c.ContainsKey("source")) Assert.AreEqual(Guid.Empty, Guid.Parse(xml.Descendants("OptionSetId").Single().Value));
        if (c.ContainsKey("precision")) Assert.AreEqual("-0.25", xml.Descendants("MinValue").Single().Value);
    }

    [TestMethod]
    [DataRow("ok")]
    [DataRow("missing")]
    [DataRow("ambiguous")]
    [DataRow("wrong_table")]
    [DataRow("inactive")]
    public async Task LookupMetadataIsPerConnection(string scenario)
    {
        foreach (var id in new[] { Guid.NewGuid(), Guid.NewGuid() })
        {
            var f = new Sandbox(); var query = f.Probe.Query;
            var view = new Entity("savedquery", id) { ["returnedtypecode"] = scenario == "wrong_table" ? "team" : "systemuser", ["statecode"] = new OptionSetValue(scenario == "inactive" ? 1 : 0), ["querytype"] = 0 };
            f.Probe.Query = q => q.EntityName == "savedquery" ? scenario switch { "missing" => new(), "ambiguous" => new([view, view]), _ => new([view]) } : query(q);
            var s = Spec; var c = Field(s); c.Remove("max_length"); c["kind"] = "lookup";
            c["targets"] = JsonNode.Parse("""[{"entity":"systemuser","default_view":"Users"}]""");
            var result = await f.Probe.Run("validate", new() { ["spec"] = s.DeepClone(), ["include_formxml"] = true }, name: "Test", solution: "all_in_one");
            string json = result.StructuredContent.ToString();
            if (scenario == "ok") StringAssert.Contains(json, id.ToString("B").ToUpperInvariant());
            else { StringAssert.Contains(json, "D8_VIEW"); Assert.IsFalse(json.Contains("formXml")); }
            Assert.IsEmpty(f.Probe.Writes);
        }
    }

    [TestMethod]
    public void WizardRequiresConnectedSteps()
    {
        var s = Spec;
        var tabs = s["tabs"]!.AsArray();
        var next = tabs[0]!.DeepClone();
        next["name"] = "tab_finish";
        next["sections"]![0]!["name"] = "section_end";
        next["sections"]![0]!["controls"]![0]!["id"] = "all_second";
        next["footer"] = s["footer"]!.DeepClone();
        s.Remove("footer"); tabs.Add(next);
        tabs[0]!["footer"] = JsonNode.Parse("""[{"kind":"button","id":"all_next","label":"Next"}]""");
        s["events"]!.AsArray().Add(JsonNode.Parse("""{"name":"onclick","target":"all_next","function":"App.move","library":"all_/test.js","args":["tab_finish"]}"""));
        var xml = DialogCompiler.Build(DialogCompiler.Parse(s));
        Assert.AreEqual(2, xml.Descendants("tabfooter").Count());
        Assert.IsTrue(xml.Descendants("Handler").Any(h => (string)h.Attribute("parameters") == "'tab_finish'"));
        s["events"]![2]!["args"]![0] = "tab_unknown";
        Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(s)));
    }
}
