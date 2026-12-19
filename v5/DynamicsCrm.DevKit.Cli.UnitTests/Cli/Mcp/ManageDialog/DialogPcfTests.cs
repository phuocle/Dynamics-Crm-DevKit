using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog.DialogCompilerTests;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog;


[TestClass]
public class DialogPcfTests
{
    private static XElement Adapter(string suffix, string kind, string signature, string fault = "")
    {
        var spec = Spec; var c = Field(spec);
        var name = "MscrmControls." + suffix;
        c["kind"] = kind;
        if (kind != "text") c.Remove("max_length");
        if (kind == "datetime") c["format"] = "DateAndTime";
        if (kind == "checkbox")
        {
            c["source"] = JsonNode.Parse("""{"mode":"dynamic","initializer":"App.load","options":[{"value":0,"label":"No"},{"value":1,"label":"Yes"}]}""");
            spec["events"]!.AsArray().Add(JsonNode.Parse("""{"name":"onload","function":"App.load","library":"all_/test.js"}"""));
        }
        var props = new JsonArray();
        c["pcf"] = new JsonObject { ["name"] = name, ["factors"] = new JsonArray(0, 1, fault == "factor" ? 1 : 2), ["bindings"] = props };
        var manifest = new XElement("control");
        foreach (var entry in signature.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var part = entry.Split(':'); var prop = part[0]; var type = part[1];
            manifest.Add(new XElement("property", new XAttribute("name", prop), new XAttribute("usage", "bound"), new XAttribute("required", "true"),
                new XAttribute("of-type", fault == "type" ? "Other" : type)));
            var target = "all_param_" + props.Count;
            spec["parameters"]!.AsArray().Add(new JsonObject { ["name"] = target, ["type"] = type switch { "Boolean" => "Boolean", "Whole.None" => "Integer", _ => "SafeString" }, ["direction"] = "inout" });
            if (fault != "missing") props.Add(new JsonObject { ["property"] = prop, ["target"] = fault == "target" ? "unknown" : prop == "value" && suffix != "FieldControls.EntityOptionSetControl" ? "all_reason" : target });
        }
        if (fault == "dataset") manifest.Add(new XElement("data-set", new XAttribute("name", "records")));
        var row = new Entity("customcontrol", Guid.NewGuid()) { ["name"] = name, ["manifest"] = fault == "xml" ? "<invalid" : manifest.ToString() };
        var probe = new Probe { Query = q => q.EntityName == "customcontrol" && fault != "absent" ? new([row]) : new() };
        return DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(spec), new DialogRecords(probe.Bundle, default));
    }

    [TestMethod]
    [DataRow("FieldControls.PhoneNumberControl", "text", "value:SingleLine.Phone")]
    [DataRow("FieldControls.ToggleControl", "checkbox", "value:TwoOptions")]
    [DataRow("FieldControls.TimeControl", "datetime", "value:DateAndTime.DateAndTime")]
    [DataRow("FieldControls.EntityOptionSetControl", "placeholder", "value:SingleLine.Text")]
    [DataRow("RichTextEditor.RichTextEditorControl", "placeholder", "")]
    [DataRow("FieldControls.FileUploaderControl", "placeholder", "value:SingleLine.Text filename:SingleLine.Text size:Whole.None")]
    [DataRow("AppCommon.PartyListWrapper", "placeholder", "targetEntities:SingleLine.Text selectedEntities:SingleLine.Text isDisabled:SingleLine.Text disableMru:SingleLine.Text")]
    [DataRow("ConditionBuilder.ConditionBuilderControl", "placeholder", "entitylogicalname:SingleLine.Text fetchxml:SingleLine.Text isvalid:Boolean validationerrormessage:SingleLine.Text")]
    [DataRow("RollupQuery.RollupQueryEditorControl", "placeholder", "entitylogicalname:SingleLine.Text fetchxml:SingleLine.Text")]
    [DataRow("Grid.FetchXmlResultsViewer", "placeholder", "entitylogicalname:SingleLine.Text fetchxml:SingleLine.Text layoutxml:SingleLine.Text selectedrecords:Multiple")]
    public void VerifiedAdapter(string suffix, string kind, string signature)
    {
        var xml = Adapter(suffix, kind, signature);
        var reference = xml.Descendants("controlDescription").Single();
        var c = xml.Descendants("control").Single(c => (string)c.Attribute("id")! == "all_reason");
        Assert.AreEqual((string)c.Attribute("uniqueid")!, (string)reference.Attribute("forControl")!);
        Assert.AreEqual(3, reference.Elements().Count());
        var split = new XElement(reference);
        split.Elements().Skip(1).Remove();
        reference.AddAfterSelf(split);
        Assert.IsNotEmpty(DialogSchema.Semantics(xml));
        reference.Elements().First().Remove();
        Assert.IsEmpty(DialogSchema.Semantics(xml));
    }

    [TestMethod]
    [DataRow("factor")]
    [DataRow("xml")]
    [DataRow("type")]
    [DataRow("target")]
    [DataRow("absent")]
    [DataRow("missing")]
    [DataRow("dataset")]
    [DataRow("unknown")]
    public void InvalidBindings(string fault)
    {
        var e = Assert.ThrowsExactly<DialogException>(() => Adapter(fault == "unknown" ? "Arbitrary.Code" : "FieldControls.PhoneNumberControl", "text", "value:SingleLine.Phone", fault));
        Assert.AreEqual("D8_PCF", e.Issue.Code);
    }

    [TestMethod]
    [DataRow("grid")]
    [DataRow("chart")]
    [DataRow("iframe")]
    [DataRow("regarding")]
    public void SpecializedControls(string kind)
    {
        var spec = Spec; var c = Field(spec); c["kind"] = kind; c.Remove("max_length"); c.Remove("required");
        var id = Guid.NewGuid();
        var probe = new Probe
        {
            Query = q => new([new Entity(q.EntityName,id){["name"]=q.EntityName=="webresource"?"all_/test.html":"Summary",
            ["webresourcetype"]=new OptionSetValue(1),["returnedtypecode"]="contact",["primaryentitytypecode"]="contact",["statecode"]=new OptionSetValue(0),["querytype"]=0}])
        };
        if (kind is "grid" or "chart") c["view"] = JsonNode.Parse("""{"entity":"contact","default_view":"Public"}""");
        if (kind == "chart") c["visualization"] = "Summary";
        if (kind == "iframe") c["resource"] = "all_/test.html";
        XElement Check() => DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(spec), new DialogRecords(probe.Bundle, default));
        var xml = Check();
        if (kind == "iframe")
        {
            Assert.AreEqual("true", xml.Descendants("Security").Single().Value);
            Assert.AreEqual("false", xml.Descendants("PassParameters").Single().Value);
            foreach (var bad in new[] { "https://example.org", "javascript:x", "all_/../test.html" })
            { c["resource"] = bad; Assert.ThrowsExactly<DialogException>(() => Check()); }
        }
        if (kind is "chart" or "grid")
        {
            Assert.AreEqual(kind, xml.Descendants("ChartGridMode").Single().Value.ToLowerInvariant());
            Assert.AreEqual(kind == "chart", xml.Descendants("VisualizationId").Any());
            Assert.AreEqual(id, Guid.Parse(xml.Descendants("ViewId").Single().Value));
            c["view"]!["entity"] = "account";
            Assert.ThrowsExactly<DialogException>(() => Check());
        }
    }
}
