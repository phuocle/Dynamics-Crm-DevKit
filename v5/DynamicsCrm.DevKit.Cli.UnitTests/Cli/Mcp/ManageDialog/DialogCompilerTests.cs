using System.Xml;
using System.Xml.XPath;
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
public sealed class DialogSchemaTests
{
    [TestMethod]
    public void EmbeddedProfileAcceptsGold()
    {
        Assert.IsEmpty(DialogSchema.Validate(DialogFixtures.Gold));
        Assert.ThrowsExactly<XmlException>(() => DialogXmlReader.Parse("<!DOCTYPE form><form/>"));
        Assert.ThrowsExactly<XmlException>(() => DialogXmlReader.Parse("<form xmlns='other'/>"));
        Assert.ThrowsExactly<XmlException>(() => DialogXmlReader.Parse(string.Concat(Enumerable.Repeat("<a>", 66))));
    }

    [TestMethod]
    [DataRow("/form", "rename", "Dialog")]
    [DataRow("//tabs", "remove", "")]
    [DataRow("//tabs", "double", "")]
    [DataRow("//tab", "remove", "")]
    [DataRow("//column", "remove", "")]
    [DataRow("//cell", "drop", "id")]
    [DataRow("//footer//cell", "double", "")]
    [DataRow("//querystringparameter", "double", "")]
    [DataRow("//querystringparameter", "type", "String")]
    [DataRow("//event", "name", "onClick")]
    [DataRow("//Handler", "handlerUniqueId", "bad")]
    [DataRow("//Handler", "drop", "libraryName")]
    [DataRow("//control", "classid", "123")]
    [DataRow("//control", "uniqueid", "00000000-0000-0000-0000-000000000001}")]
    [DataRow("//control", "isunbound", "yes")]
    [DataRow("//label", "languagecode", "0")]
    [DataRow("//parameters", "add", "FakeParam")]
    [DataRow("//MaxLength", "text", "0")]
    [DataRow("//customControl", "formFactor", "4")]
    [DataRow("//controlDescription", "forControl", "foo")]
    [DataRow("//EntityLogicalName", "remove", "")]
    [DataRow("//section", "add", "unknown")]
    public void RejectMutants(string path, string op, string value)
    {
        var form = DialogFixtures.Gold;
        var control = form.Descendants("control").First();
        form.Add(XElement.Parse($"<controlDescriptions><controlDescription forControl='{control.Attribute("uniqueid")!.Value}'><customControl name='Example.Pcf' formFactor='1'/></controlDescription></controlDescriptions>"));
        control.Element("parameters")!.Add(XElement.Parse("<TargetEntities><TargetEntity><EntityLogicalName>account</EntityLogicalName></TargetEntity></TargetEntities>"));
        Assert.IsEmpty(DialogSchema.Validate(form));
        var node = new XDocument(form).XPathSelectElement(path)!;
        switch (op)
        {
            case "rename": node.Name = value; break;
            case "remove": node.Remove(); break;
            case "double": node.AddAfterSelf(new XElement(node)); break;
            case "drop": node.Attribute(value)!.Remove(); break;
            case "add": node.Add(new XElement(value)); break;
            case "text": node.Value = value; break;
            default: node.SetAttributeValue(op, value); break;
        }
        Assert.IsNotEmpty(DialogSchema.Validate(form));
    }
}

[TestClass]
public sealed class DialogCompilerTests
{
    internal static JsonObject Spec => DialogFixtures.Request["payload"]!["spec"]!.AsObject();
    internal static JsonObject Field(JsonObject s) => s["tabs"]![0]!["sections"]![0]!["controls"]![0]!.AsObject();
    [TestMethod]
    public void ExactGoldenGraphAndStableRoundTrip()
    {
        int n = 0;
        var model = DialogCompiler.Parse(Spec);
        var xml = DialogCompiler.Build(model, () => Guid.Parse($"4D1134C2-40A4-4888-85B2-{++n:000000000000}"));
        Assert.IsTrue(XNode.DeepEquals(DialogFixtures.Gold, xml), xml.ToString());
        var other = DialogCompiler.Build(model);
        Assert.IsFalse(XNode.DeepEquals(xml, other));
        var row = Probe.Row(model.UniqueName);
        var parsed = DialogXmlReader.Project(row, xml);
        Assert.IsNull(parsed.Parameters![0].Direction);
        Assert.IsTrue(DialogCompiler.Equivalent(xml, DialogCompiler.Build(parsed)));
    }

    [TestMethod]
    public void DirectionDefaultsOnlyForOmittedInputAndStaysOutOfXml()
    {
        var input = Spec;
        var parameters = input["parameters"]!.AsArray();
        parameters.Add(new JsonObject { ["name"] = "all_unknown", ["type"] = "SafeString" });
        parameters.Add(new JsonObject { ["name"] = "all_input", ["type"] = "Integer", ["direction"] = "in" });
        parameters.Add(new JsonObject { ["name"] = "all_flag", ["type"] = "Boolean", ["direction"] = "inout" });
        var parsed = DialogCompiler.Parse(input);
        CollectionAssert.AreEqual(new[] { "out", "inout", "in", "inout" }, parsed.Parameters!.Select(p => p.Direction).ToArray());
        Assert.IsFalse(parameters[1]!.AsObject().ContainsKey("direction"));
        var xml = DialogCompiler.Build(parsed);
        Assert.AreEqual(4, xml.Descendants("querystringparameter").Count());
        Assert.IsEmpty(xml.Descendants("querystringparameter").Attributes("direction"));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("OUT")]
    [DataRow("unknown")]
    public void ExplicitInvalidDirectionIsRejectedAtItsParameter(string? direction)
    {
        var input = Spec;
        input["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "all_other", ["type"] = "SafeString", ["direction"] = direction });
        var ex = Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Parse(input));
        Assert.AreEqual("D8_SPEC", ex.Issue.Code);
        Assert.AreEqual("/spec/parameters/1/direction", ex.Issue.Path);
    }

    [TestMethod]
    public void RoundTripSafeRequiresAnImportableJsonSpec()
    {
        var row = Probe.Row("all_reject_reason");
        row["description"] = new string('x', 1048576);
        var output = new JsonObject();
        DialogXmlReader.Describe(row, output, false, true);
        Assert.IsFalse(output["roundTripSafe"]!.GetValue<bool>());
        Assert.IsFalse(output.ContainsKey("spec"));
        Assert.AreEqual("D8_SPEC", output["diagnostics"]![0]!["code"]!.GetValue<string>());
    }

    [TestMethod]
    [DataRow("integer")]
    [DataRow("text")]
    [DataRow("textarea")]
    public void PreservesEscapingAndBoundaries(string kind)
    {
        var s = Spec;
        var f = Field(s);
        f["label"] = "Lý do <test> & 😃";
        f["kind"] = kind;
        if (kind == "integer") { f.Remove("max_length"); f["min"] = 0; f["max"] = 1; }
        var xml = DialogCompiler.Build(DialogCompiler.Parse(s));
        Assert.IsEmpty(DialogSchema.Validate(xml));
        StringAssert.Contains(xml.ToString(), "&lt;test&gt; &amp; 😃");
        if (kind == "integer") Assert.AreEqual("0", xml.Descendants("MinValue").Single().Value);
    }

    [TestMethod]
    [DataRow("bad_id")]
    [DataRow("wrong_key")]
    [DataRow("overflow")]
    [DataRow("case")]
    [DataRow("zero")]
    [DataRow("dangling")]
    [DataRow("injection")]
    public void InvalidSpecHasPaths(string scenario)
    {
        var s = Spec;
        var f = Field(s);
        switch (scenario)
        {
            case "bad_id": f["id"] = "0"; break;
            case "case": f["id"] = "ALL_CONFIRM"; break;
            case "wrong_key": f["classid"] = "fake"; break;
            case "overflow": f["max_length"] = long.MaxValue; break;
            case "zero": f["max_length"] = 0; break;
            case "dangling": s["events"]![0]!["target"] = "all_missing"; break;
            case "injection": s["events"]![0]!["function"] = "alert(1)"; break;
        }
        var ex = Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(s)));
        StringAssert.StartsWith(ex.Issue.Path, "/spec");
    }

    [TestMethod]
    [DataRow("class")]
    [DataRow("uid")]
    [DataRow("event")]
    [DataRow("ref")]
    [DataRow("dynamic")]
    public void SchemaAloneCannotAuthorizeWrites(string scenario)
    {
        var form = DialogFixtures.Gold;
        var c = form.Descendants("control").First();
        switch (scenario)
        {
            case "class": c.SetAttributeValue("classid", Guid.NewGuid()); break;
            case "uid": c.SetAttributeValue("uniqueid", form.Descendants("control").Last().Attribute("uniqueid")!.Value); break;
            case "event": form.Descendants("event").First().SetAttributeValue("attribute", "all_bad"); break;
            case "ref": form.Add(XElement.Parse($"<controlDescriptions><controlDescription forControl='{Guid.NewGuid()}'><customControl name='example'/></controlDescription></controlDescriptions>")); break;
            case "dynamic": c.Element("parameters")!.Add(new XElement("OptionSetId", Guid.Empty)); break;
        }
        Assert.IsEmpty(DialogSchema.Validate(form));
        Assert.IsNotEmpty(DialogSchema.Semantics(form));
    }

    [TestMethod]
    public void DialogBuilderHeaderWithRowspan1_SingleAndMultiRow_RoundTripsSafely()
    {
        // Exact <header> XML saved by Dataverse Dialog Builder (single-row title with rowspan="1")
        var form = DialogFixtures.Gold;
        form.Element("header")!.ReplaceWith(XElement.Parse("""
            <header id="{40BC769A-7299-45BF-983A-159FA54579E5}">
              <rows>
                <row>
                  <cell id="{19AEEE8D-4DA3-4516-870E-B800155905C9}" visible="true" rowspan="1">
                    <labels>
                      <label description="Modern Report Filter" languagecode="1033" />
                    </labels>
                    <control uniqueid="{97A505C8-0794-4F2D-B3C5-03E09D24F266}" id="pl_header_title" classid="{39354E4A-5015-4D74-8031-EA9EB73A1322}" isunbound="true">
                      <parameters>
                        <IsTitle>true</IsTitle>
                      </parameters>
                    </control>
                  </cell>
                </row>
              </rows>
            </header>
            """));
        var section = form.Descendants("section").Single();
        section.SetAttributeValue("showlabel", "true");

        var row = Probe.Row("all_reason");
        row["formxml"] = form.ToString(SaveOptions.DisableFormatting);

        var output = new JsonObject();
        DialogXmlReader.Describe(row, output, includeXml: false, includeSpec: true);

        Assert.IsTrue(output["roundTripSafe"]!.GetValue<bool>(), output.ToJsonString());
        Assert.AreEqual(0, output["diagnostics"]!.AsArray().Count, output.ToJsonString());
        Assert.AreEqual(0, output["unsupportedPaths"]!.AsArray().Count, output.ToJsonString());

        var projected = DialogXmlReader.Project(row, form);
        Assert.IsNull(projected.Header![0].Rows);
        Assert.AreEqual(true, projected.Header[0].Title);
        Assert.AreEqual("pl_header_title", projected.Header[0].Id);
        Assert.AreEqual(true, projected.Tabs[0].Sections[0].ShowLabel);

        // Verify updating section show_label to false succeeds via Replacement (preserving GUIDs)
        var updatedSpec = projected with
        {
            Tabs =
            [
                projected.Tabs[0] with
                {
                    Sections = [projected.Tabs[0].Sections[0] with { ShowLabel = false }]
                }
            ]
        };
        var replaced = DialogCompiler.Replacement(row, updatedSpec, new DialogRecords(new Probe().Bundle, default));
        Assert.AreEqual("false", (string?)replaced.Descendants("section").Single().Attribute("showlabel"));
        Assert.AreEqual("{40BC769A-7299-45BF-983A-159FA54579E5}", (string?)replaced.Element("header")!.Attribute("id"));

        // Multi-row header (title + subtitle, both with rowspan="1") also round-trips cleanly
        form.Element("header")!.Element("rows")!.Add(XElement.Parse("""
            <row>
              <cell id="{29AEEE8D-4DA3-4516-870E-B800155905C9}" visible="true" rowspan="1">
                <labels>
                  <label description="Select parameters to run the report." languagecode="1033" />
                </labels>
                <control uniqueid="{A7A505C8-0794-4F2D-B3C5-03E09D24F266}" id="pl_header_subtitle" classid="{39354E4A-5015-4D74-8031-EA9EB73A1322}" isunbound="true">
                  <parameters>
                    <IsTitle>false</IsTitle>
                  </parameters>
                </control>
              </cell>
            </row>
            """));
        row["formxml"] = form.ToString(SaveOptions.DisableFormatting);
        var multiOut = new JsonObject();
        DialogXmlReader.Describe(row, multiOut, includeXml: false, includeSpec: true);
        Assert.IsTrue(multiOut["roundTripSafe"]!.GetValue<bool>(), multiOut.ToJsonString());
        Assert.AreEqual(0, multiOut["diagnostics"]!.AsArray().Count, multiOut.ToJsonString());

        // Non-textarea rowspan="2" is still flagged as D8_SPEC (not silently dropped)
        form.Element("header")!.Descendants("cell").First().SetAttributeValue("rowspan", "2");
        row["formxml"] = form.ToString(SaveOptions.DisableFormatting);
        var badOut = new JsonObject();
        DialogXmlReader.Describe(row, badOut, includeXml: false, includeSpec: false);
        Assert.IsFalse(badOut["roundTripSafe"]!.GetValue<bool>());
        Assert.AreEqual("D8_SPEC", badOut["diagnostics"]![0]!["code"]!.GetValue<string>());
    }

    [TestMethod]
    public void ReorderedFormBlocksAndDefaultAttributes_RoundTripSafely_AndUnmodeledReportsExactPath()
    {
        var form = DialogFixtures.Gold;
        // Reorder top-level <form> blocks to match Dataverse Dialog Builder order: header, tabs, footer, events, formparameters
        var blocks = form.Elements().ToList();
        form.Elements().Remove();
        form.Add(blocks.Single(e => e.Name == "header"),
            blocks.Single(e => e.Name == "tabs"),
            blocks.Single(e => e.Name == "footer"),
            blocks.Single(e => e.Name == "events"),
            blocks.Single(e => e.Name == "formparameters"));

        // Add standard Dataverse Dialog Builder default attributes & empty <dependencies />
        form.Descendants("section").Single().SetAttributeValue("showbar", "false");
        form.Descendants("section").Single().SetAttributeValue("locklevel", "0");
        form.Descendants("section").Single().SetAttributeValue("IsUserDefined", "0");
        form.Descendants("tab").Single().SetAttributeValue("showlabel", "false");
        form.Descendants("cell").First().SetAttributeValue("colspan", "1");
        form.Descendants("Handler").First().Attribute("parameters")?.Remove();
        form.Descendants("event").First().Add(new XElement("dependencies"));

        var row = Probe.Row("all_reason");
        row["formxml"] = form.ToString(SaveOptions.DisableFormatting);

        var okOut = new JsonObject();
        DialogXmlReader.Describe(row, okOut, includeXml: false, includeSpec: true);
        Assert.IsTrue(okOut["roundTripSafe"]!.GetValue<bool>(), okOut.ToJsonString());
        Assert.AreEqual(0, okOut["diagnostics"]!.AsArray().Count, okOut.ToJsonString());

        // Non-default unmodeled attribute reports exact path instead of generic /form
        form.Descendants("section").Single().SetAttributeValue("showbar", "true");
        row["formxml"] = form.ToString(SaveOptions.DisableFormatting);
        var diffOut = new JsonObject();
        DialogXmlReader.Describe(row, diffOut, includeXml: false, includeSpec: false);
        Assert.IsFalse(diffOut["roundTripSafe"]!.GetValue<bool>());
        Assert.AreEqual("D8_UNSUPPORTED", diffOut["diagnostics"]![0]!["code"]!.GetValue<string>());
        var diffPath = diffOut["diagnostics"]![0]!["path"]!.GetValue<string>();
        StringAssert.Contains(diffPath, "section[1]/@showbar");
    }
}
