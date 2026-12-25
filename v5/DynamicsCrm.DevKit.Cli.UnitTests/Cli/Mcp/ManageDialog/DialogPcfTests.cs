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
        var e = Assert.ThrowsExactly<DialogException>(() => Adapter(
            fault == "unknown" ? "Arbitrary.Code" : "FieldControls.PhoneNumberControl",
            "text",
            fault == "unknown" ? "value:Whole.None" : "value:SingleLine.Phone",
            fault));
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

    [TestMethod]
    public void EmptyLabelOnConditionBuilderPcfControl_RoundTripsSafely()
    {
        var spec = Spec;
        var c = Field(spec);
        c["kind"] = "placeholder";
        c["label"] = "";
        c.Remove("max_length");
        c.Remove("required");

        const string pcfName = "MscrmControls.ConditionBuilder.ConditionBuilderControl";
        var props = new JsonArray();
        c["pcf"] = new JsonObject { ["name"] = pcfName, ["factors"] = new JsonArray(0, 1, 2), ["bindings"] = props };

        var manifest = new XElement("control");
        var signature = new[]
        {
            ("entitylogicalname", "SingleLine.Text", "SafeString"),
            ("fetchxml", "SingleLine.Text", "SafeString"),
            ("isvalid", "Boolean", "Boolean"),
            ("validationerrormessage", "SingleLine.Text", "SafeString")
        };
        foreach (var (prop, ofType, paramType) in signature)
        {
            manifest.Add(new XElement("property",
                new XAttribute("name", prop),
                new XAttribute("usage", "bound"),
                new XAttribute("required", "true"),
                new XAttribute("of-type", ofType)));
            var target = "all_cb_" + prop;
            spec["parameters"]!.AsArray().Add(new JsonObject { ["name"] = target, ["type"] = paramType, ["direction"] = "inout" });
            props.Add(new JsonObject { ["property"] = prop, ["target"] = target });
        }

        var ccRow = new Entity("customcontrol", Guid.NewGuid()) { ["name"] = pcfName, ["manifest"] = manifest.ToString() };
        var probe = new Probe { Query = q => q.EntityName == "customcontrol" ? new([ccRow]) : new() };
        var records = new DialogRecords(probe.Bundle, default);

        var built = DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(spec), records);
        var pcfCell = built.Descendants("cell").Single(cell => (string?)cell.Element("control")?.Attribute("id") == "all_reason");
        Assert.AreEqual("", (string?)pcfCell.Element("labels")?.Element("label")?.Attribute("description"));

        var formRow = Probe.Row("all_reason");
        formRow["formxml"] = built.ToString(SaveOptions.DisableFormatting);
        var output = new JsonObject();
        DialogXmlReader.Describe(formRow, output, includeXml: false, includeSpec: true, records);

        Assert.IsTrue(output["roundTripSafe"]!.GetValue<bool>(), output.ToJsonString());
        Assert.AreEqual(0, output["diagnostics"]!.AsArray().Count, output.ToJsonString());
        Assert.AreEqual(0, output["unsupportedPaths"]!.AsArray().Count, output.ToJsonString());

        var projected = DialogXmlReader.Project(formRow, built);
        Assert.AreEqual("", projected.Tabs[0].Sections[0].Controls[0].Label);
        Assert.AreEqual(pcfName, projected.Tabs[0].Sections[0].Controls[0].Pcf?.Name);

        // Button / label controls still require non-empty label
        var badButtonSpec = Spec;
        badButtonSpec["footer"]![0]!["label"] = "";
        var ex = Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Validate(DialogCompiler.Parse(badButtonSpec)));
        Assert.AreEqual("D8_SPEC", ex.Issue.Code);
        Assert.AreEqual("/spec/footer/0/label", ex.Issue.Path);
    }

    [TestMethod]
    public void FullDialogBuilderConditionBuilderDialog_With8MbMaxLengthAndFormFactors0To3_RoundTripsAndUpdates()
    {
        const string pcfName = "MscrmControls.ConditionBuilder.ConditionBuilderControl";
        const string fullDialogXml = """
            <form>
              <formparameters>
                <querystringparameter name="pl_entity" type="SafeString" />
                <querystringparameter name="pl_fetchxml" type="SafeString" />
                <querystringparameter name="pl_isvalid" type="Boolean" />
                <querystringparameter name="pl_err" type="SafeString" />
              </formparameters>
              <events>
                <event name="onload" application="false" active="false">
                  <Handlers>
                    <Handler functionName="ModernReport.onLoad" libraryName="$webresource:pl_/dialogs/filter.js" handlerUniqueId="{10000000-0000-0000-0000-000000000001}" enabled="true" parameters="" passExecutionContext="true" />
                  </Handlers>
                </event>
                <event name="onclick" application="false" active="false" attribute="pl_btn_run">
                  <Handlers>
                    <Handler functionName="ModernReport.onRun" libraryName="$webresource:pl_/dialogs/filter.js" handlerUniqueId="{10000000-0000-0000-0000-000000000002}" enabled="true" parameters="" passExecutionContext="true" />
                  </Handlers>
                </event>
                <event name="onclick" application="false" active="false" attribute="pl_btn_cancel">
                  <Handlers>
                    <Handler functionName="ModernReport.onCancel" libraryName="$webresource:pl_/dialogs/filter.js" handlerUniqueId="{10000000-0000-0000-0000-000000000003}" enabled="true" parameters="" passExecutionContext="true" />
                  </Handlers>
                </event>
              </events>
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
              <tabs>
                <tab id="{10000000-0000-0000-0000-000000000010}" name="pl_tab_filter" visible="true" expanded="true" verticallayout="true" locklevel="0">
                  <labels>
                    <label description="" languagecode="1033" />
                  </labels>
                  <columns>
                    <column width="100%">
                      <sections>
                        <section id="{10000000-0000-0000-0000-000000000011}" name="pl_sec_filter" labelwidth="115" showlabel="true" visible="true" celllabelalignment="Left" celllabelposition="Top">
                          <labels>
                            <label description="Filter" languagecode="1033" />
                          </labels>
                          <rows>
                            <row>
                              <cell id="{10000000-0000-0000-0000-000000000012}" visible="true" rowspan="1">
                                <labels>
                                  <label description="Conditions" languagecode="1033" />
                                </labels>
                                <control uniqueid="{10000000-0000-0000-0000-000000000013}" id="pl_lbl_conditions" classid="{39354E4A-5015-4D74-8031-EA9EB73A1322}" isunbound="true">
                                  <parameters>
                                    <IsTitle>false</IsTitle>
                                  </parameters>
                                </control>
                              </cell>
                            </row>
                            <row>
                              <cell id="{10000000-0000-0000-0000-000000000014}" visible="true" rowspan="1">
                                <labels>
                                  <label description="" languagecode="1033" />
                                </labels>
                                <control uniqueid="{10000000-0000-0000-0000-000000000015}" id="pl_condition_builder" classid="{F9A8A302-114E-466A-B582-6771B2AE0D92}" isunbound="true" disabled="false" isrequired="false">
                                  <parameters>
                                    <MaxLength>8388608</MaxLength>
                                    <Format>SingleLineOfText</Format>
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
              <footer id="{10000000-0000-0000-0000-000000000020}">
                <rows>
                  <row>
                    <cell id="{10000000-0000-0000-0000-000000000021}" visible="true" rowspan="1">
                      <labels>
                        <label description="Run" languagecode="1033" />
                      </labels>
                      <control uniqueid="{10000000-0000-0000-0000-000000000022}" id="pl_btn_run" classid="{00AD73DA-BD4D-49C6-88A8-2F4F4CAD4A20}" isunbound="true" disabled="false" />
                    </cell>
                    <cell id="{10000000-0000-0000-0000-000000000023}" visible="true" rowspan="1">
                      <labels>
                        <label description="Cancel" languagecode="1033" />
                      </labels>
                      <control uniqueid="{10000000-0000-0000-0000-000000000024}" id="pl_btn_cancel" classid="{00AD73DA-BD4D-49C6-88A8-2F4F4CAD4A20}" isunbound="true" disabled="false" />
                    </cell>
                  </row>
                </rows>
              </footer>
              <controlDescriptions>
                <controlDescription forControl="{10000000-0000-0000-0000-000000000015}">
                  <customControl name="MscrmControls.ConditionBuilder.ConditionBuilderControl" formFactor="0">
                    <parameters>
                      <entitylogicalname type="SingleLine.Text">pl_entity</entitylogicalname>
                      <fetchxml type="SingleLine.Text">pl_fetchxml</fetchxml>
                      <isvalid type="Boolean">pl_isvalid</isvalid>
                      <validationerrormessage type="SingleLine.Text">pl_err</validationerrormessage>
                    </parameters>
                  </customControl>
                  <customControl name="MscrmControls.ConditionBuilder.ConditionBuilderControl" formFactor="1">
                    <parameters>
                      <entitylogicalname type="SingleLine.Text">pl_entity</entitylogicalname>
                      <fetchxml type="SingleLine.Text">pl_fetchxml</fetchxml>
                      <isvalid type="Boolean">pl_isvalid</isvalid>
                      <validationerrormessage type="SingleLine.Text">pl_err</validationerrormessage>
                    </parameters>
                  </customControl>
                  <customControl name="MscrmControls.ConditionBuilder.ConditionBuilderControl" formFactor="2">
                    <parameters>
                      <entitylogicalname type="SingleLine.Text">pl_entity</entitylogicalname>
                      <fetchxml type="SingleLine.Text">pl_fetchxml</fetchxml>
                      <isvalid type="Boolean">pl_isvalid</isvalid>
                      <validationerrormessage type="SingleLine.Text">pl_err</validationerrormessage>
                    </parameters>
                  </customControl>
                  <customControl name="MscrmControls.ConditionBuilder.ConditionBuilderControl" formFactor="3">
                    <parameters>
                      <entitylogicalname type="SingleLine.Text">pl_entity</entitylogicalname>
                      <fetchxml type="SingleLine.Text">pl_fetchxml</fetchxml>
                      <isvalid type="Boolean">pl_isvalid</isvalid>
                      <validationerrormessage type="SingleLine.Text">pl_err</validationerrormessage>
                    </parameters>
                  </customControl>
                </controlDescription>
              </controlDescriptions>
            </form>
            """;

        var manifest = new XElement("control",
            new XElement("property", new XAttribute("name", "entitylogicalname"), new XAttribute("usage", "bound"), new XAttribute("required", "true"), new XAttribute("of-type", "SingleLine.Text")),
            new XElement("property", new XAttribute("name", "fetchxml"), new XAttribute("usage", "bound"), new XAttribute("required", "true"), new XAttribute("of-type", "SingleLine.Text")),
            new XElement("property", new XAttribute("name", "isvalid"), new XAttribute("usage", "bound"), new XAttribute("required", "true"), new XAttribute("of-type", "Boolean")),
            new XElement("property", new XAttribute("name", "validationerrormessage"), new XAttribute("usage", "bound"), new XAttribute("required", "true"), new XAttribute("of-type", "SingleLine.Text")));

        var ccRow = new Entity("customcontrol", Guid.NewGuid()) { ["name"] = pcfName, ["manifest"] = manifest.ToString() };
        var probe = new Probe { Query = q => q.EntityName == "customcontrol" ? new([ccRow]) : new() };
        var records = new DialogRecords(probe.Bundle, default);

        var row = Probe.Row("pl_modern_report_filter");
        row["formxml"] = fullDialogXml;

        var output = new JsonObject();
        DialogXmlReader.Describe(row, output, includeXml: false, includeSpec: true, records);

        Assert.IsTrue(output["roundTripSafe"]!.GetValue<bool>(), output.ToJsonString());
        Assert.AreEqual(0, output["diagnostics"]!.AsArray().Count, output.ToJsonString());
        Assert.AreEqual(0, output["unsupportedPaths"]!.AsArray().Count, output.ToJsonString());

        var projected = DialogXmlReader.Project(row, DialogXmlReader.Parse(fullDialogXml));
        var cb = projected.Tabs[0].Sections[0].Controls[1];
        Assert.AreEqual("placeholder", cb.Kind);
        Assert.AreEqual("", cb.Label);
        Assert.AreEqual(8388608, cb.MaxLength);
        Assert.AreEqual("SingleLineOfText", cb.Format);
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, cb.Pcf!.Factors);

        // Verify safe update of section showlabel="false" retains 8MB MaxLength, Format, empty label, and all GUIDs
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
        var replaced = DialogCompiler.Replacement(row, updatedSpec, records);
        Assert.AreEqual("false", (string?)replaced.Descendants("section").Single().Attribute("showlabel"));
        var cbNode = replaced.Descendants("control").Single(n => (string?)n.Attribute("id") == "pl_condition_builder");
        Assert.AreEqual("8388608", cbNode.Element("parameters")!.Element("MaxLength")!.Value);
        Assert.AreEqual("SingleLineOfText", cbNode.Element("parameters")!.Element("Format")!.Value);
        Assert.AreEqual(4, replaced.Descendants("customControl").Count());
    }

    [TestMethod]
    public void ConditionBuilderControl_RealMicrosoftManifestUsageInputAndTwoOptions_RoundTripsSafely()
    {
        const string pcfName = "MscrmControls.ConditionBuilder.ConditionBuilderControl";
        // Mirrors Microsoft's real ConditionBuilderControl manifest:
        // usage="input" on entityLogicalName (mixed case), Multiple on fetchxml, TwoOptions on isvalid.
        var manifest = new XElement("control",
            new XElement("property", new XAttribute("name", "entityLogicalName"), new XAttribute("usage", "input"), new XAttribute("required", "true"), new XAttribute("of-type", "SingleLine.Text")),
            new XElement("property", new XAttribute("name", "fetchxml"), new XAttribute("usage", "bound"), new XAttribute("required", "true"), new XAttribute("of-type", "Multiple")),
            new XElement("property", new XAttribute("name", "isvalid"), new XAttribute("usage", "bound"), new XAttribute("required", "false"), new XAttribute("of-type", "TwoOptions")),
            new XElement("property", new XAttribute("name", "validationerrormessage"), new XAttribute("usage", "bound"), new XAttribute("required", "false"), new XAttribute("of-type", "SingleLine.Text")));

        var ccRow = new Entity("customcontrol", Guid.NewGuid()) { ["name"] = pcfName, ["manifest"] = manifest.ToString() };
        var probe = new Probe { Query = q => q.EntityName == "customcontrol" ? new([ccRow]) : new() };
        var records = new DialogRecords(probe.Bundle, default);

        var spec = Spec;
        var c = Field(spec);
        c["kind"] = "placeholder";
        c["label"] = "";
        c["max_length"] = 8388608;
        c["format"] = "SingleLineOfText";
        c.Remove("required");
        spec["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "pl_entity_1", ["type"] = "SafeString", ["direction"] = "in" });
        spec["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "pl_fetchxml_1", ["type"] = "SafeString", ["direction"] = "inout" });
        spec["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "pl_isvalid_1", ["type"] = "Boolean", ["direction"] = "out" });
        spec["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "pl_errmsg_1", ["type"] = "SafeString", ["direction"] = "out" });
        c["pcf"] = JsonNode.Parse("""
        {
          "name": "MscrmControls.ConditionBuilder.ConditionBuilderControl",
          "factors": [0, 1, 2],
          "bindings": [
            { "property": "entitylogicalname", "target": "pl_entity_1" },
            { "property": "fetchxml", "target": "pl_fetchxml_1" },
            { "property": "isvalid", "target": "pl_isvalid_1" },
            { "property": "validationerrormessage", "target": "pl_errmsg_1" }
          ]
        }
        """);

        var built = DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(spec), records);
        var row = Probe.Row("all_reason");
        row["formxml"] = built.ToString(SaveOptions.DisableFormatting);

        var output = new JsonObject();
        DialogXmlReader.Describe(row, output, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(output["roundTripSafe"]!.GetValue<bool>(), output.ToJsonString());
        Assert.AreEqual(0, output["diagnostics"]!.AsArray().Count, output.ToJsonString());
    }
}
