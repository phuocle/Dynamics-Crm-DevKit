using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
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
public class DialogChoiceTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ChoiceNameFromMetadata(bool local)
    {
        var choices = new OptionSetMetadata { Name = "publisher_specific", IsGlobal = !local, OptionSetType = OptionSetType.Picklist };
        choices.Options.Add(new OptionMetadata(new Label("A", 1033), 0));
        var probe = new Probe
        {
            Message = r => r switch
        {
            RetrieveOptionSetRequest { Name: "publisher_specific" } => new RetrieveOptionSetResponse { Results = { ["OptionSetMetadata"] = choices } },
            RetrieveAttributeRequest { EntityLogicalName: "contact", LogicalName: "grade" } => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = new PicklistAttributeMetadata { LogicalName = "grade", OptionSet = choices } } },
            _ => throw new InvalidOperationException()
        }
        };
        var records = new DialogRecords(probe.Bundle, default);
        var s = Spec;
        var c = Field(s);
        c["kind"] = "choice"; c.Remove("max_length"); c["default_value"] = 0;
        c["source"] = JsonNode.Parse(local ? """{"mode":"local","entity":"contact","column":"grade"}""" : """{"mode":"global","name":"publisher_specific"}""");
        XElement Compile() => DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(s), records);
        var xml = Compile();
        Assert.AreEqual(choices.Name, xml.Descendants("OptionSetName").Single().Value);
        Assert.AreEqual("0", xml.Descendants("DefaultValue").Single().Value);
        c["default_value"] = 7;
        Assert.ThrowsExactly<DialogException>(() => Compile());
        c["default_value"] = 0;
        choices.IsGlobal = local;
        Assert.ThrowsExactly<DialogException>(() => Compile());
    }

    [TestMethod]
    public void FalseIsNotMissing()
    {
        var s = Spec; var c = Field(s);
        c["kind"] = "checkbox"; c.Remove("max_length"); c["default_value"] = false;
        c["source"] = JsonNode.Parse("""{"mode":"dynamic","initializer":"App.load","options":[{"value":0,"label":"No"},{"value":1,"label":"Yes"}]}""");
        s["events"]!.AsArray().Add(JsonNode.Parse("""{"name":"onload","function":"App.load","library":"all_/test.js"}"""));
        var xml = DialogCompiler.Build(DialogCompiler.Parse(s));
        Assert.AreEqual("false", xml.Descendants("DefaultValue").Single().Value);
    }

    [TestMethod]
    public void FirstTargetSuppliesPicker()
    {
        var views = new Dictionary<string, Guid> { { "Users", Guid.NewGuid() }, { "Managers", Guid.NewGuid() }, { "Teams", Guid.NewGuid() } };
        var probe = new Probe
        {
            Query = q =>
            {
                var name = (string)q.Criteria.Conditions.Single(c => c.AttributeName == "name").Values[0];
                return new([new Entity("savedquery", views[name]) { ["statecode"] = new OptionSetValue(0), ["returnedtypecode"] = name == "Teams" ? "team" : "systemuser", ["querytype"] = 64 }]);
            }
        };
        var s = Spec; var c = Field(s);
        c.Remove("max_length"); c["kind"] = "lookup"; c["disable_mru"] = true;
        c["targets"] = JsonNode.Parse("""[{"entity":"systemuser","default_view":"Users","available_views":["Managers","Users"]},{"entity":"team","default_view":"Teams"}]""");
        var xml = DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(s), new DialogRecords(probe.Bundle, default));
        Assert.AreEqual(2, xml.Descendants("TargetEntity").Count());
        Assert.AreEqual("true", xml.Descendants("DisableMru").Single().Value);
        Assert.AreEqual(string.Join(",", views.Values.Take(2).Select(x => x.ToString("B").ToUpperInvariant())), xml.Descendants("AvailableViewIds").Single().Value);
    }
}
