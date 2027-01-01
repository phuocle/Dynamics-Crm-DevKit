using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog.DialogSpecHelper;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageDialog;

[TestClass]
public sealed class DialogEnhancementsTests
{
    private static DialogRecords MakeMetadataRecords(
        Guid? accountViewId = null,
        Guid? contactViewId = null,
        Guid? chartId = null,
        string? htmlResource = null,
        string? pcfName = null,
        string? pcfManifest = null)
    {
        var accView = accountViewId ?? Guid.NewGuid();
        var conView = contactViewId ?? Guid.NewGuid();
        var vizId = chartId ?? Guid.NewGuid();
        var probe = new Probe
        {
            Query = q =>
            {
                if (q.EntityName == "savedquery")
                {
                    var entity = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "returnedtypecode")?.Values.FirstOrDefault()?.ToString();
                    var idCond = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "savedqueryid")?.Values.FirstOrDefault();
                    if (entity == "account" || (idCond is Guid g1 && g1 == accView))
                    {
                        var v = new Entity("savedquery", accView)
                        {
                            ["returnedtypecode"] = "account",
                            ["statecode"] = new OptionSetValue(0),
                            ["querytype"] = 0,
                            ["name"] = "Active Accounts"
                        };
                        return new EntityCollection([v]);
                    }
                    if (entity == "contact" || (idCond is Guid g2 && g2 == conView))
                    {
                        var v = new Entity("savedquery", conView)
                        {
                            ["returnedtypecode"] = "contact",
                            ["statecode"] = new OptionSetValue(0),
                            ["querytype"] = 0,
                            ["name"] = "Active Contacts"
                        };
                        return new EntityCollection([v]);
                    }
                }
                if (q.EntityName == "savedqueryvisualization")
                {
                    var c = new Entity("savedqueryvisualization", vizId)
                    {
                        ["primaryentitytypecode"] = "account",
                        ["name"] = "Accounts by Industry"
                    };
                    return new EntityCollection([c]);
                }
                if (q.EntityName == "webresource" && htmlResource != null)
                {
                    var wr = new Entity("webresource", Guid.NewGuid())
                    {
                        ["name"] = htmlResource,
                        ["webresourcetype"] = new OptionSetValue(1)
                    };
                    return new EntityCollection([wr]);
                }
                if (q.EntityName == "customcontrol" && pcfName != null)
                {
                    var cc = new Entity("customcontrol", Guid.NewGuid())
                    {
                        ["name"] = pcfName,
                        ["manifest"] = pcfManifest ?? "<manifest><control namespace='MscrmControls' constructor='RichTextEditorControl' version='1.0.0'/></manifest>"
                    };
                    return new EntityCollection([cc]);
                }
                return new EntityCollection();
            }
        };
        return new DialogRecords(probe.Bundle, default);
    }

    [TestMethod]
    public void Rows_SupportedOnMultiRowControls_RoundTripsLosslessly()
    {
        var accView = Guid.NewGuid();
        var chartId = Guid.NewGuid();
        var records = MakeMetadataRecords(
            accountViewId: accView,
            chartId: chartId,
            htmlResource: "all_/dialogs/embed.html",
            pcfName: "MscrmControls.RichTextEditor.RichTextEditorControl");

        var s = Spec;
        var controls = s["tabs"]![0]!["sections"]![0]!["controls"]!.AsArray();
        controls.Clear();
        controls.Add(JsonNode.Parse("""{"kind":"textarea","id":"all_notes","label":"Notes","max_length":500,"rows":3}"""));
        controls.Add(JsonNode.Parse("""{"kind":"label","id":"all_info","label":"Multi-line info","rows":2}"""));
        controls.Add(JsonNode.Parse("""{"kind":"grid","id":"all_grid","label":"Accounts","rows":6,"view":{"entity":"account","default_view":"Active Accounts"}}"""));
        controls.Add(JsonNode.Parse("""{"kind":"chart","id":"all_chart","label":"Chart","rows":5,"view":{"entity":"account","default_view":"Active Accounts"},"visualization":"Accounts by Industry"}"""));
        controls.Add(JsonNode.Parse("""{"kind":"iframe","id":"all_frame","label":"Embed","rows":4,"resource":"all_/dialogs/embed.html"}"""));
        controls.Add(JsonNode.Parse("""{"kind":"placeholder","id":"all_rte","label":"Editor","rows":4,"pcf":{"name":"MscrmControls.RichTextEditor.RichTextEditorControl","factors":[0],"bindings":[]}}"""));

        var model = DialogCompiler.Parse(s);
        var xml = DialogCompiler.ResolveAndBuild(model, records);
        Assert.IsEmpty(DialogSchema.Validate(xml));
        Assert.IsEmpty(DialogSchema.Semantics(xml));

        // Verify rowspan and trailing empty <row/> count: 3 + 2 + 6 + 5 + 4 + 4 = 24 total <row> elements
        var sectionRows = xml.Descendants("section").Single().Element("rows")!.Elements("row").ToList();
        Assert.AreEqual(24, sectionRows.Count);
        Assert.AreEqual("2", (string?)xml.Descendants("cell").Single(c => (string?)c.Element("control")?.Attribute("id") == "all_info").Attribute("rowspan"));
        Assert.AreEqual("6", (string?)xml.Descendants("cell").Single(c => (string?)c.Element("control")?.Attribute("id") == "all_grid").Attribute("rowspan"));

        var row = Probe.Row(model.UniqueName);
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        var projected = DialogXmlReader.Project(row, xml, records);
        var rebuilt = DialogCompiler.ResolveAndBuild(projected, records);
        Assert.IsTrue(DialogCompiler.Equivalent(xml, rebuilt), DialogCompiler.FindFirstDiff(xml, rebuilt)?.Message);

        var describeOut = new JsonObject();
        DialogXmlReader.Describe(row, describeOut, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(describeOut["roundTripSafe"]!.GetValue<bool>(), describeOut.ToJsonString());

        // Single-line text still rejects rows
        var bad = Spec;
        Field(bad)["kind"] = "text";
        Field(bad)["rows"] = 2;
        var ex = Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(bad)));
        Assert.AreEqual("D8_SPEC", ex.Issue.Code);
        StringAssert.EndsWith(ex.Issue.Path, "/rows");
    }

    [TestMethod]
    public void TabVisible_AndSectionStyling_RoundTripsLosslessly()
    {
        var s = Spec;
        var tab = s["tabs"]![0]!.AsObject();
        tab["visible"] = false;
        var section = tab["sections"]![0]!.AsObject();
        section["show_label"] = true;
        section["visible"] = false;
        section["cell_label_position"] = "Left";
        section["cell_label_alignment"] = "Right";
        section["label_width"] = 180;

        var model = DialogCompiler.Parse(s);
        var xml = DialogCompiler.Build(model);
        Assert.IsEmpty(DialogSchema.Validate(xml));

        var tabEl = xml.Descendants("tab").Single();
        Assert.AreEqual("false", (string?)tabEl.Attribute("visible"));
        var secEl = xml.Descendants("section").Single();
        Assert.AreEqual("false", (string?)secEl.Attribute("visible"));
        Assert.AreEqual("Left", (string?)secEl.Attribute("celllabelposition"));
        Assert.AreEqual("Right", (string?)secEl.Attribute("celllabelalignment"));
        Assert.AreEqual("180", (string?)secEl.Attribute("labelwidth"));

        var row = Probe.Row(model.UniqueName);
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        var describeOut = new JsonObject();
        DialogXmlReader.Describe(row, describeOut, includeXml: false, includeSpec: true);
        Assert.IsTrue(describeOut["roundTripSafe"]!.GetValue<bool>(), describeOut.ToJsonString());

        var projected = DialogXmlReader.Project(row, xml);
        Assert.AreEqual(false, projected.Tabs[0].Visible);
        Assert.AreEqual("Left", projected.Tabs[0].Sections[0].CellLabelPosition);
        Assert.AreEqual("Right", projected.Tabs[0].Sections[0].CellLabelAlignment);
        Assert.AreEqual(180, projected.Tabs[0].Sections[0].LabelWidth);
        Assert.AreEqual(false, projected.Tabs[0].Sections[0].Visible);

        // Validation rejects invalid styling values
        var badPos = Spec;
        badPos["tabs"]![0]!["sections"]![0]!["cell_label_position"] = "Bottom";
        Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(badPos)));

        var badAlign = Spec;
        badAlign["tabs"]![0]!["sections"]![0]!["cell_label_alignment"] = "Justify";
        Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(badAlign)));

        var badWidth = Spec;
        badWidth["tabs"]![0]!["sections"]![0]!["label_width"] = 0;
        Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(badWidth)));
    }

    [TestMethod]
    public void MultiColumnLayout_WidthOnlyAndColumnGrouped_RoundTripsLosslessly()
    {
        // Case A: 2 columns via width only (50% + 50%)
        var s2 = Spec;
        var sections2 = s2["tabs"]![0]!["sections"]!.AsArray();
        sections2[0]!["width"] = "50%";
        sections2.Add(JsonNode.Parse("""
            {
              "name": "section_right",
              "width": "50%",
              "cell_label_position": "Left",
              "controls": [{"kind":"text","id":"all_right_field","label":"Right","max_length":100}]
            }
            """));

        var model2 = DialogCompiler.Parse(s2);
        var xml2 = DialogCompiler.Build(model2);
        Assert.IsEmpty(DialogSchema.Validate(xml2));
        var cols2 = xml2.Descendants("column").ToList();
        Assert.AreEqual(2, cols2.Count);
        Assert.AreEqual("50%", (string?)cols2[0].Attribute("width"));
        Assert.AreEqual("50%", (string?)cols2[1].Attribute("width"));

        var row2 = Probe.Row(model2.UniqueName);
        row2["formxml"] = xml2.ToString(SaveOptions.DisableFormatting);
        var out2 = new JsonObject();
        DialogXmlReader.Describe(row2, out2, includeXml: false, includeSpec: true);
        Assert.IsTrue(out2["roundTripSafe"]!.GetValue<bool>(), out2.ToJsonString());

        // Case B: 3 columns with multiple sections in column 0 (33% + 34% + 33%)
        var s3 = Spec;
        var sections3 = s3["tabs"]![0]!["sections"]!.AsArray();
        sections3[0]!["width"] = "33%";
        sections3[0]!["column"] = 0;
        sections3.Add(JsonNode.Parse("""{"name":"section_c0_b","width":"33%","column":0,"controls":[{"kind":"text","id":"all_c0_b","label":"C0B","max_length":50}]}"""));
        sections3.Add(JsonNode.Parse("""{"name":"section_c1","width":"34%","column":1,"controls":[{"kind":"text","id":"all_c1","label":"C1","max_length":50}]}"""));
        sections3.Add(JsonNode.Parse("""{"name":"section_c2","width":"33%","column":2,"controls":[{"kind":"text","id":"all_c2","label":"C2","max_length":50}]}"""));

        var model3 = DialogCompiler.Parse(s3);
        var xml3 = DialogCompiler.Build(model3);
        Assert.IsEmpty(DialogSchema.Validate(xml3));
        var cols3 = xml3.Descendants("column").ToList();
        Assert.AreEqual(3, cols3.Count);
        Assert.AreEqual(2, cols3[0].Elements("sections").Elements("section").Count());
        Assert.AreEqual("34%", (string?)cols3[1].Attribute("width"));

        var row3 = Probe.Row(model3.UniqueName);
        row3["formxml"] = xml3.ToString(SaveOptions.DisableFormatting);
        var out3 = new JsonObject();
        DialogXmlReader.Describe(row3, out3, includeXml: false, includeSpec: true);
        Assert.IsTrue(out3["roundTripSafe"]!.GetValue<bool>(), out3.ToJsonString());

        // Case C: Invalid width sum rejected
        var badSum = Spec;
        var badSections = badSum["tabs"]![0]!["sections"]!.AsArray();
        badSections[0]!["width"] = "40%";
        badSections.Add(JsonNode.Parse("""{"name":"section_b","width":"40%","controls":[{"kind":"text","id":"all_b","label":"B","max_length":50}]}"""));
        Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(badSum)));
    }

    [TestMethod]
    public void Events_PassExecutionContextParametersInternalHandlersAndRelaxedButtonOnclick()
    {
        var s = Spec;
        // Remove onclick for all_cancel (single-tab dialog allows buttons without static onclick)
        var events = s["events"]!.AsArray();
        events.RemoveAt(1);
        // Set pass_execution_context=false and custom parameters on all_confirm
        events[0]!["pass_execution_context"] = false;
        events[0]!["parameters"] = "true, 'confirm'";
        // Add an InternalHandlers onload handler + regular onload handler
        events.Add(JsonNode.Parse("""{"name":"onload","library":"all_/dialogs/reject.js","function":"AllReject.initInternal","internal":true,"parameters":"'v1'"}"""));
        events.Add(JsonNode.Parse("""{"name":"onload","library":"all_/dialogs/reject.js","function":"AllReject.initPublic"}"""));

        var model = DialogCompiler.Parse(s);
        var xml = DialogCompiler.Build(model);
        Assert.IsEmpty(DialogSchema.Validate(xml));
        Assert.IsEmpty(DialogSchema.Semantics(xml));

        var clickHandler = xml.Descendants("event").Single(e => (string?)e.Attribute("name") == "onclick").Descendants("Handler").Single();
        Assert.AreEqual("false", (string?)clickHandler.Attribute("passExecutionContext"));
        Assert.AreEqual("true, 'confirm'", (string?)clickHandler.Attribute("parameters"));

        var onloadEvent = xml.Descendants("event").Single(e => (string?)e.Attribute("name") == "onload");
        Assert.AreEqual(1, onloadEvent.Elements("Handlers").Elements("Handler").Count());
        Assert.AreEqual(1, onloadEvent.Elements("InternalHandlers").Elements("Handler").Count());

        var row = Probe.Row(model.UniqueName);
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        var describeOut = new JsonObject();
        DialogXmlReader.Describe(row, describeOut, includeXml: false, includeSpec: true);
        Assert.IsTrue(describeOut["roundTripSafe"]!.GetValue<bool>(), describeOut.ToJsonString());

        // Replacement preserves both Handlers and InternalHandlers GUIDs
        var projected = DialogXmlReader.Project(row, xml);
        var replaced = DialogCompiler.Replacement(row, projected, new DialogRecords(new Probe().Bundle, default));
        Assert.IsTrue(DialogCompiler.Equivalent(xml, replaced, ignoreIds: false));

        // Mutually exclusive args + parameters rejected
        var badEvent = Spec;
        badEvent["events"]![0]!["parameters"] = "'x'";
        badEvent["events"]![0]!["args"] = new JsonArray("tab_main");
        Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(badEvent)));
    }

    [TestMethod]
    public void Regarding_OptionalTargetsAndFlags_RoundTripsLosslessly()
    {
        var records = MakeMetadataRecords();

        // Backward compatible: regarding without targets or flags
        var simple = Spec;
        var fSimple = Field(simple);
        fSimple["kind"] = "regarding";
        fSimple.Remove("max_length");
        var simpleXml = DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(simple), records);
        Assert.IsEmpty(DialogSchema.Validate(simpleXml));
        Assert.IsNull(simpleXml.Descendants("control").Single(c => (string?)c.Attribute("id") == "all_reason").Element("parameters"));

        // Enhanced: regarding with targets + lookup flags
        var rich = Spec;
        var fRich = Field(rich);
        fRich["kind"] = "regarding";
        fRich.Remove("max_length");
        fRich["targets"] = JsonNode.Parse("""[{"entity":"account","default_view":"Active Accounts"},{"entity":"contact","default_view":"Active Contacts"}]""");
        fRich["disable_view_picker"] = true;
        fRich["disable_mru"] = true;
        fRich["auto_resolve"] = true;
        fRich["use_main_form_dialog_for_create"] = true;
        fRich["use_main_form_dialog_for_edit"] = false;

        var model = DialogCompiler.Parse(rich);
        var xml = DialogCompiler.ResolveAndBuild(model, records);
        Assert.IsEmpty(DialogSchema.Validate(xml));
        Assert.AreEqual(2, xml.Descendants("TargetEntity").Count());
        Assert.AreEqual("true", xml.Descendants("DisableViewPicker").Single().Value);
        Assert.AreEqual("true", xml.Descendants("DisableMru").Single().Value);

        var row = Probe.Row(model.UniqueName);
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        var describeOut = new JsonObject();
        DialogXmlReader.Describe(row, describeOut, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(describeOut["roundTripSafe"]!.GetValue<bool>(), describeOut.ToJsonString());
    }

    [TestMethod]
    public void Grid_OptionalParameters_RoundTripsLosslessly()
    {
        var records = MakeMetadataRecords();
        var s = Spec;
        var f = Field(s);
        f["kind"] = "grid";
        f.Remove("max_length");
        f["rows"] = 6;
        f["view"] = JsonNode.Parse("""{"entity":"account","default_view":"Active Accounts"}""");
        f["records_per_page"] = 25;
        f["enable_quick_find"] = true;
        f["enable_view_picker"] = true;
        f["enable_jump_bar"] = false;
        f["enable_chart_picker"] = true;
        f["relationship_name"] = "contact_customer_accounts";
        f["auto_expand"] = "Auto";

        var model = DialogCompiler.Parse(s);
        var xml = DialogCompiler.ResolveAndBuild(model, records);
        Assert.IsEmpty(DialogSchema.Validate(xml));
        Assert.AreEqual("25", xml.Descendants("RecordsPerPage").Single().Value);
        Assert.AreEqual("true", xml.Descendants("EnableQuickFind").Single().Value);
        Assert.AreEqual("true", xml.Descendants("EnableViewPicker").Single().Value);
        Assert.AreEqual("false", xml.Descendants("EnableJumpBar").Single().Value);
        Assert.AreEqual("true", xml.Descendants("EnableChartPicker").Single().Value);
        Assert.AreEqual("contact_customer_accounts", xml.Descendants("RelationshipName").Single().Value);
        Assert.AreEqual("Auto", xml.Descendants("AutoExpand").Single().Value);

        var row = Probe.Row(model.UniqueName);
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        var describeOut = new JsonObject();
        DialogXmlReader.Describe(row, describeOut, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(describeOut["roundTripSafe"]!.GetValue<bool>(), describeOut.ToJsonString());

        // Invalid grid params rejected
        var badGrid = Spec;
        Field(badGrid)["records_per_page"] = 10; // on textarea -> invalid
        Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(badGrid)));
    }

    [TestMethod]
    public void Iframe_OptionalParameters_RoundTripsLosslessly()
    {
        var records = MakeMetadataRecords(htmlResource: "all_/dialogs/panel.html");
        var s = Spec;
        var f = Field(s);
        f["kind"] = "iframe";
        f.Remove("max_length");
        f["rows"] = 5;
        f["resource"] = "all_/dialogs/panel.html";
        f["pass_parameters"] = true;
        f["security"] = false;
        f["border"] = true;
        f["scrolling"] = "yes";

        var model = DialogCompiler.Parse(s);
        var xml = DialogCompiler.ResolveAndBuild(model, records);
        Assert.IsEmpty(DialogSchema.Validate(xml));
        Assert.AreEqual("/WebResources/all_/dialogs/panel.html", xml.Descendants("Url").Single().Value);
        Assert.AreEqual("true", xml.Descendants("PassParameters").Single().Value);
        Assert.AreEqual("false", xml.Descendants("Security").Single().Value);
        Assert.AreEqual("true", xml.Descendants("Border").Single().Value);
        Assert.AreEqual("yes", xml.Descendants("Scrolling").Single().Value);

        var row = Probe.Row(model.UniqueName);
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        var describeOut = new JsonObject();
        DialogXmlReader.Describe(row, describeOut, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(describeOut["roundTripSafe"]!.GetValue<bool>(), describeOut.ToJsonString());

        // External URL still rejected, invalid scrolling rejected
        var badUrl = Spec;
        var fu = Field(badUrl);
        fu["kind"] = "iframe";
        fu.Remove("max_length");
        fu["resource"] = "https://example.com/page.html";
        Assert.ThrowsExactly<DialogException>(() => DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(badUrl), records));

        var badScroll = Spec;
        var fs = Field(badScroll);
        fs["kind"] = "iframe";
        fs.Remove("max_length");
        fs["resource"] = "all_/dialogs/panel.html";
        fs["scrolling"] = "always";
        Assert.ThrowsExactly<DialogException>(() => DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(badScroll), records));
    }

    [TestMethod]
    public void CustomPcf_MixedBoundAndStaticInputParameters_RoundTripsLosslessly()
    {
        const string pcfName = "Contoso.Controls.SignaturePad";
        var manifest = """
            <manifest>
              <control namespace="Contoso.Controls" constructor="SignaturePad" version="1.0.0">
                <property name="signatureData" usage="bound" required="true" of-type="SingleLine.Text" />
                <property name="maxStrokeWidth" usage="input" required="true" of-type="Whole.None" />
                <property name="allowClear" usage="input" required="false" of-type="TwoOptions" />
                <property name="themeMode" usage="input" required="true" of-type="Enum">
                  <value name="Light">light</value>
                  <value name="Dark">dark</value>
                </property>
                <property name="placeholderText" usage="input" required="false" of-type="SingleLine.Text" />
              </control>
            </manifest>
            """;
        var records = MakeMetadataRecords(pcfName: pcfName, pcfManifest: manifest);

        var s = Spec;
        s["parameters"]!.AsArray().Add(new JsonObject { ["name"] = "all_sig_data", ["type"] = "SafeString", ["direction"] = "inout" });
        var f = Field(s);
        f["kind"] = "placeholder";
        f.Remove("max_length");
        f.Remove("required");
        f["rows"] = 4;
        f["pcf"] = JsonNode.Parse("""
            {
              "name": "Contoso.Controls.SignaturePad",
              "factors": [0, 1],
              "bindings": [
                { "property": "signatureData", "target": "all_sig_data" },
                { "property": "maxStrokeWidth", "target": "4", "static": true },
                { "property": "allowClear", "target": "true", "static": true, "type": "TwoOptions" },
                { "property": "themeMode", "target": "dark", "static": true },
                { "property": "placeholderText", "target": "Sign here", "static": true, "type": "SingleLine.Text" }
              ]
            }
            """);

        var model = DialogCompiler.Parse(s);
        var xml = DialogCompiler.ResolveAndBuild(model, records);
        Assert.IsEmpty(DialogSchema.Validate(xml));
        Assert.IsEmpty(DialogSchema.Semantics(xml));

        var ccParams = xml.Descendants("customControl").First().Element("parameters")!;
        Assert.AreEqual("all_sig_data", ccParams.Element("signatureData")!.Value);
        Assert.IsNull(ccParams.Element("signatureData")!.Attribute("static"));
        Assert.AreEqual("SingleLine.Text", (string?)ccParams.Element("signatureData")!.Attribute("type"));

        Assert.AreEqual("4", ccParams.Element("maxStrokeWidth")!.Value);
        Assert.AreEqual("true", (string?)ccParams.Element("maxStrokeWidth")!.Attribute("static"));
        Assert.AreEqual("Whole.None", (string?)ccParams.Element("maxStrokeWidth")!.Attribute("type"));

        Assert.AreEqual("true", ccParams.Element("allowClear")!.Value);
        Assert.AreEqual("TwoOptions", (string?)ccParams.Element("allowClear")!.Attribute("type"));

        Assert.AreEqual("dark", ccParams.Element("themeMode")!.Value);
        Assert.AreEqual("true", (string?)ccParams.Element("themeMode")!.Attribute("static"));
        Assert.AreEqual("Enum", (string?)ccParams.Element("themeMode")!.Attribute("type"));

        Assert.AreEqual("Sign here", ccParams.Element("placeholderText")!.Value);

        var row = Probe.Row(model.UniqueName);
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        var projected = DialogXmlReader.Project(row, xml, records);
        var rebuilt = DialogCompiler.ResolveAndBuild(projected, records);
        Assert.IsTrue(DialogCompiler.Equivalent(xml, rebuilt), DialogCompiler.FindFirstDiff(xml, rebuilt)?.Message);

        var describeOut = new JsonObject();
        DialogXmlReader.Describe(row, describeOut, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(describeOut["roundTripSafe"]!.GetValue<bool>(), describeOut.ToJsonString());
    }

    [TestMethod]
    [DataRow("unknown_prop")]
    [DataRow("missing_required")]
    [DataRow("invalid_enum")]
    [DataRow("incompatible_type")]
    [DataRow("invalid_int")]
    [DataRow("dataset")]
    public void CustomPcf_RejectsInvalidManifestBindingsAndDatasets(string scenario)
    {
        const string pcfName = "Contoso.Controls.Slider";
        var datasetXml = scenario == "dataset" ? "<data-set name=\"items\" />" : "";
        var manifest = $"""
            <manifest>
              <control namespace="Contoso.Controls" constructor="Slider" version="1.0.0">
                <property name="value" usage="bound" required="true" of-type="Whole.None" />
                <property name="orientation" usage="input" required="true" of-type="Enum">
                  <value name="Horizontal">horizontal</value>
                  <value name="Vertical">vertical</value>
                </property>
                {datasetXml}
              </control>
            </manifest>
            """;
        var records = MakeMetadataRecords(pcfName: pcfName, pcfManifest: manifest);

        var s = Spec;
        var f = Field(s);
        f["kind"] = "integer";
        f.Remove("max_length");
        f["min"] = 0;
        f["max"] = 100;

        var bindings = scenario switch
        {
            "unknown_prop" => """[{"property":"value","target":"all_reason"},{"property":"orientation","target":"horizontal","static":true},{"property":"notInManifest","target":"x","static":true}]""",
            "missing_required" => """[{"property":"value","target":"all_reason"}]""",
            "invalid_enum" => """[{"property":"value","target":"all_reason"},{"property":"orientation","target":"diagonal","static":true}]""",
            "incompatible_type" => """[{"property":"value","target":"all_reason","type":"SingleLine.Text"},{"property":"orientation","target":"horizontal","static":true}]""",
            "invalid_int" => """[{"property":"value","target":"not_a_number","static":true},{"property":"orientation","target":"horizontal","static":true}]""",
            _ => """[{"property":"value","target":"all_reason"},{"property":"orientation","target":"horizontal","static":true}]"""
        };
        f["pcf"] = JsonNode.Parse($$"""{"name":"{{pcfName}}","factors":[0],"bindings":{{bindings}}}""");

        var ex = Assert.ThrowsExactly<DialogException>(() => DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(s), records));
        Assert.AreEqual("D8_PCF", ex.Issue.Code);
    }

    [TestMethod]
    public void BuiltInAdapter_ValidatesExplicitBindingType_AcceptsOmittedOrMatchingAndRejectsMismatch()
    {
        const string pcfName = "MscrmControls.FieldControls.PhoneNumberControl";
        var manifest = """
            <manifest>
              <control namespace="MscrmControls.FieldControls" constructor="PhoneNumberControl" version="1.0.0">
                <property name="value" usage="bound" required="true" of-type="SingleLine.Phone" />
              </control>
            </manifest>
            """;
        var records = MakeMetadataRecords(pcfName: pcfName, pcfManifest: manifest);

        // Omitted binding.Type -> valid
        var sOmitted = Spec;
        var fOmitted = Field(sOmitted);
        fOmitted["kind"] = "text";
        fOmitted["pcf"] = JsonNode.Parse("""{"name":"MscrmControls.FieldControls.PhoneNumberControl","factors":[0],"bindings":[{"property":"value","target":"all_reason"}]}""");
        var xmlOmitted = DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(sOmitted), records);
        Assert.IsEmpty(DialogSchema.Validate(xmlOmitted));

        // Matching binding.Type -> valid
        var sMatch = Spec;
        var fMatch = Field(sMatch);
        fMatch["kind"] = "text";
        fMatch["pcf"] = JsonNode.Parse("""{"name":"MscrmControls.FieldControls.PhoneNumberControl","factors":[0],"bindings":[{"property":"value","target":"all_reason","type":"SingleLine.Phone"}]}""");
        var xmlMatch = DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(sMatch), records);
        Assert.IsEmpty(DialogSchema.Validate(xmlMatch));

        // Mismatched explicit binding.Type -> rejected with D8_PCF
        var sMismatch = Spec;
        var fMismatch = Field(sMismatch);
        fMismatch["kind"] = "text";
        fMismatch["pcf"] = JsonNode.Parse("""{"name":"MscrmControls.FieldControls.PhoneNumberControl","factors":[0],"bindings":[{"property":"value","target":"all_reason","type":"Whole.None"}]}""");
        var ex = Assert.ThrowsExactly<DialogException>(() => DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(sMismatch), records));
        Assert.AreEqual("D8_PCF", ex.Issue.Code);
        StringAssert.Contains(ex.Message, "Incompatible property type");
    }

    [TestMethod]
    public void CustomPcf_SingleLinePhoneOnTextControl_RoundTripsLosslessly()
    {
        const string pcfName = "Contoso.Controls.InternationalPhoneInput";
        var manifest = """
            <manifest>
              <control namespace="Contoso.Controls" constructor="InternationalPhoneInput" version="1.0.0">
                <property name="phoneNumber" usage="bound" required="true" of-type="SingleLine.Phone" />
                <property name="defaultCountry" usage="input" required="false" of-type="SingleLine.Text" />
              </control>
            </manifest>
            """;
        var records = MakeMetadataRecords(pcfName: pcfName, pcfManifest: manifest);

        var s = Spec;
        var f = Field(s);
        f["kind"] = "text";
        f["pcf"] = JsonNode.Parse("""
            {
              "name": "Contoso.Controls.InternationalPhoneInput",
              "factors": [0, 1],
              "bindings": [
                { "property": "phoneNumber", "target": "all_reason" },
                { "property": "defaultCountry", "target": "VN", "static": true }
              ]
            }
            """);

        var model = DialogCompiler.Parse(s);
        var xml = DialogCompiler.ResolveAndBuild(model, records);
        Assert.IsEmpty(DialogSchema.Validate(xml));
        Assert.IsEmpty(DialogSchema.Semantics(xml));

        var ccParams = xml.Descendants("customControl").First().Element("parameters")!;
        Assert.AreEqual("all_reason", ccParams.Element("phoneNumber")!.Value);
        Assert.AreEqual("SingleLine.Phone", (string?)ccParams.Element("phoneNumber")!.Attribute("type"));
        Assert.AreEqual("VN", ccParams.Element("defaultCountry")!.Value);
        Assert.AreEqual("true", (string?)ccParams.Element("defaultCountry")!.Attribute("static"));

        var row = Probe.Row(model.UniqueName);
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        var projected = DialogXmlReader.Project(row, xml, records);
        var rebuilt = DialogCompiler.ResolveAndBuild(projected, records);
        Assert.IsTrue(DialogCompiler.Equivalent(xml, rebuilt), DialogCompiler.FindFirstDiff(xml, rebuilt)?.Message);

        var describeOut = new JsonObject();
        DialogXmlReader.Describe(row, describeOut, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(describeOut["roundTripSafe"]!.GetValue<bool>(), describeOut.ToJsonString());
    }
}
