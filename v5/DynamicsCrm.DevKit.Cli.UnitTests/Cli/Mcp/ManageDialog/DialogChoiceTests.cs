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

    [TestMethod]
    public void DynamicChoice_RoundTripsInDetailAndPublish()
    {
        var s = Spec;
        var c = Field(s);
        c["id"] = "abiz_employee_scope";
        c["kind"] = "choice";
        c["label"] = "Employees";
        c["required"] = true;
        c.Remove("max_length");
        c["source"] = JsonNode.Parse("""
        {
          "mode": "dynamic",
          "options": [
            {"value": 1, "label": "Active Employees"},
            {"value": 2, "label": "Inactive Employees"},
            {"value": 3, "label": "All Employees"}
          ],
          "initializer": "dialogDocumentNewWithEmployees.OnLoad"
        }
        """);
        s["events"]!.AsArray().Add(JsonNode.Parse("""
        {"name":"onload","function":"dialogDocumentNewWithEmployees.OnLoad","library":"abiz_/js/dialog.js"}
        """));

        var xml = DialogCompiler.Build(DialogCompiler.Parse(s));
        var row = Probe.Row();
        row["uniquename"] = s["unique_name"]!.GetValue<string>();
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        row["iscustomizable"] = new BooleanManagedProperty(true);

        var output = new JsonObject();
        DialogXmlReader.Describe(row, output, includeXml: false, includeSpec: true);
        Assert.IsTrue(output["roundTripSafe"]!.GetValue<bool>(), output.ToJsonString());
        Assert.AreEqual(0, output["diagnostics"]!.AsArray().Count, output.ToJsonString());

        // Publish also succeeds on the same dynamic choice draft
        var f = new AuthoringFixture();
        row.Id = f.Id;
        f.Org.Draft = row;
        f.Linked = true;
        var pub = f.Writer.Publish(row.Id, DialogRecords.Version(row)!, DialogRecords.Digest(row));
        Assert.IsFalse(pub.IsError == true, pub.StructuredContent?.GetRawText());
        Assert.AreEqual("published", AuthoringFixture.Status(pub), pub.StructuredContent?.GetRawText());
    }

    [TestMethod]
    public void LookupAndSpecializedControls_RoundTripInDetailAndPublish()
    {
        var benefitViewId = Guid.Parse("17A3F000-037B-437A-978D-56B10B40C663");
        var chartId = Guid.NewGuid();
        var globalChoices = new OptionSetMetadata { Name = "abiz_category", IsGlobal = true, OptionSetType = OptionSetType.Picklist };
        globalChoices.Options.Add(new OptionMetadata(new Label("Standard", 1033), 1));

        var f = new AuthoringFixture();
        var prevQuery = f.Service.Query;
        f.Service.Query = q =>
        {
            if (q.EntityName == "savedquery")
                return new([new Entity("savedquery", benefitViewId)
                {
                    ["statecode"] = new OptionSetValue(0),
                    ["returnedtypecode"] = "abiz_benefit",
                    ["querytype"] = 0
                }]);
            if (q.EntityName == "savedqueryvisualization")
                return new([new Entity("savedqueryvisualization", chartId)
                {
                    ["name"] = "Benefits Chart",
                    ["primaryentitytypecode"] = "abiz_benefit"
                }]);
            if (q.EntityName == "webresource")
                return new([new Entity("webresource", Guid.NewGuid())
                {
                    ["name"] = "abiz_/pages/help.html",
                    ["webresourcetype"] = new OptionSetValue(1)
                }]);
            return prevQuery(q);
        };
        var prevMessage = f.Service.Message;
        f.Service.Message = req => req switch
        {
            RetrieveOptionSetRequest { Name: "abiz_category" } => new RetrieveOptionSetResponse { Results = { ["OptionSetMetadata"] = globalChoices } },
            _ => prevMessage(req)
        };

        var records = new DialogRecords(f.Service.Bundle, default);
        var s = Spec;
        var controls = s["tabs"]![0]!["sections"]![0]!["controls"]!.AsArray();
        controls.Clear();
        controls.Add(JsonNode.Parse("""
        {
          "id": "abiz_employee_scope",
          "kind": "choice",
          "label": "Employees",
          "required": true,
          "source": {
            "mode": "dynamic",
            "options": [
              {"value": 1, "label": "Active Employees"},
              {"value": 2, "label": "Inactive Employees"}
            ],
            "initializer": "dialogDocumentNewWithEmployees.OnLoad"
          }
        }
        """));
        controls.Add(JsonNode.Parse("""
        {
          "id": "abiz_benefit_id",
          "kind": "lookup",
          "label": "Benefit",
          "required": true,
          "targets": [{ "entity": "abiz_benefit", "default_view": "Active Benefits" }],
          "disable_view_picker": true,
          "use_main_form_dialog_for_create": false,
          "use_main_form_dialog_for_edit": false
        }
        """));
        controls.Add(JsonNode.Parse("""
        {
          "id": "abiz_category_id",
          "kind": "choice",
          "label": "Category",
          "default_value": 1,
          "source": { "mode": "global", "name": "abiz_category" }
        }
        """));
        controls.Add(JsonNode.Parse("""
        {
          "id": "abiz_date",
          "kind": "datetime",
          "label": "Date",
          "format": "Date"
        }
        """));
        controls.Add(JsonNode.Parse("""
        {
          "id": "abiz_notes",
          "kind": "textarea",
          "label": "Notes",
          "max_length": 2000,
          "rows": 4
        }
        """));
        controls.Add(JsonNode.Parse("""
        {
          "id": "abiz_benefits_grid",
          "kind": "grid",
          "label": "Benefits",
          "view": { "entity": "abiz_benefit", "default_view": "Active Benefits" }
        }
        """));
        controls.Add(JsonNode.Parse("""
        {
          "id": "abiz_benefits_chart",
          "kind": "chart",
          "label": "Benefits Chart",
          "view": { "entity": "abiz_benefit", "default_view": "Active Benefits" },
          "visualization": "Benefits Chart"
        }
        """));
        controls.Add(JsonNode.Parse("""
        {
          "id": "abiz_help_iframe",
          "kind": "iframe",
          "label": "Help",
          "resource": "abiz_/pages/help.html"
        }
        """));
        s["events"]!.AsArray().Add(JsonNode.Parse("""
        {"name":"onload","function":"dialogDocumentNewWithEmployees.OnLoad","library":"abiz_/js/dialog.js"}
        """));

        var xml = DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(s), records);
        var row = Probe.Row();
        row.Id = f.Id;
        row["uniquename"] = s["unique_name"]!.GetValue<string>();
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        row["iscustomizable"] = new BooleanManagedProperty(true);

        var output = new JsonObject();
        DialogXmlReader.Describe(row, output, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(output["roundTripSafe"]!.GetValue<bool>(), output.ToJsonString());
        Assert.AreEqual(0, output["diagnostics"]!.AsArray().Count, output.ToJsonString());

        f.Org.Draft = row;
        f.Linked = true;
        var pub = f.Writer.Publish(row.Id, DialogRecords.Version(row)!, DialogRecords.Digest(row));
        Assert.IsFalse(pub.IsError == true, pub.StructuredContent?.GetRawText());
        Assert.AreEqual("published", AuthoringFixture.Status(pub), pub.StructuredContent?.GetRawText());
    }
}
