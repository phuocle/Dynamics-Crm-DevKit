using DynamicsCrm.DevKit.Shared.Models;
using System.Reflection;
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
public sealed class DialogBaselineTests
{
    [TestMethod]
    public async Task CatalogAndLegacyRoutes()
    {
        Assert.AreEqual(14, McpServerHost.GetToolCatalog().Count());
        var ui = new ManageUiTool(null!);
        var invalid = await ui.InvokeAsync(resource: "not_a_resource");
        foreach (var key in new[] { "form", "dashboard", "theme", "view", "table_grid", "chart", "app", "sitemap", "offline_profile" })
            StringAssert.Contains(invalid.StructuredContent!.Value.GetProperty("hint").GetString(), $"'{key}'");
        var result = await ui.InvokeAsync(resource: "form", action: "create", payload: new() { ["form_type"] = 0 });
        StringAssert.Contains(result.StructuredContent.ToString(), "dashboard");
    }

    [TestMethod]
    public void ClassIdsMatchPinnedBuilder()
    {
        var fields = typeof(ControlDialogClassId).GetFields(BindingFlags.Static | BindingFlags.Public);
        var pinned = DialogFixtures.Read("classes.txt").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(25, fields);
        CollectionAssert.AreEquivalent(pinned, fields.Select(f => $"{f.Name}={f.GetRawConstantValue()}").ToArray());
    }
}

internal static class DialogFixtures
{
    public static string Read(string name)
    {
        var assembly = typeof(DialogFixtures).Assembly;
        using var stream = assembly.GetManifestResourceStream("DialogFixtures." + name);
        Assert.IsNotNull(stream, name);
        return new StreamReader(stream).ReadToEnd();
    }

    public static XElement Gold => XElement.Parse(Read("reason.xml"));
    public static JsonObject Request => JsonNode.Parse(Read("request.json"))!.AsObject();
}

[TestClass]
public sealed class DialogCorpusTests
{
    [TestMethod]
    public void SyntheticProfiles()
    {
        // Minimal graphs following Builder v1.2 (9663dc3). No exported org content.
        foreach (var profile in new[] { "Assign", "Open", "Preview", "Demo", "FindUser", "AnotherAssign", "Spacer", "Opaque", "BadHandler" })
        {
            var xml = DialogFixtures.Gold;
            var field = xml.Descendants("control").Single(c => (string)c.Attribute("id") == "all_reason");
            switch (profile)
            {
                case "Open":
                case "AnotherAssign":
                    field.SetAttributeValue("classid", "{" + ControlDialogClassId.LOOKUP + "}");
                    field.Element("parameters")!.ReplaceWith(XElement.Parse("<parameters><TargetEntities><TargetEntity><EntityLogicalName>systemuser</EntityLogicalName></TargetEntity></TargetEntities><DisableViewPicker>true</DisableViewPicker></parameters>"));
                    if (profile == "AnotherAssign")
                    {
                        xml.Element("tabs")!.Add(new XElement("tab", new XAttribute("name", "next"), new XElement("tabfooter", xml.Element("footer")!.Elements())));
                    }
                    Assert.IsTrue(ManageFormTool.ValidateFormXml(xml.ToString(), true).Errors.Any(e => e.Contains("DisableViewPicker")));
                    break;
                case "Assign":
                    field.Attribute("uniqueid")!.Remove();
                    xml.AddFirst(XElement.Parse("<hiddencontrols><data id='owner' classid='{5546E6CD-394C-4BEE-94A8-4425E17EF6C6}'/></hiddencontrols>"));
                    break;
                case "Preview": field.SetAttributeValue("classid", "{" + ControlDialogClassId.NUMBER_WHOLE_NUMBER + "}"); break;
                case "Demo": xml.Add(new XElement("controlDescriptions", new XElement("controlDescription", new XAttribute("forControl", field.Attribute("uniqueid")!.Value), new XElement("customControl", new XAttribute("name", "Sample.Toggle"))))); break;
                case "FindUser": xml.Element("formparameters")!.AddFirst(XElement.Parse("<querystringparameter name='all_user' type='SafeString'/>")); break;
                case "Spacer": field.Parent!.SetAttributeValue("userspacer", true); field.Remove(); break;
                case "BadHandler": xml.Descendants("Handler").First().SetAttributeValue("handlerUniqueId", "bad"); break;
                case "Opaque": field.SetAttributeValue("classid", "{D873DC38-D40B-4CF1-AA71-99B2C4C5157D}"); xml.Add(new XElement("extension")); break;
            }
            var envelope = new XElement("Dialog", new XElement("FormXml", new XElement("forms", new XAttribute("type", "dialog"), xml)));
            var inner = envelope.Element("FormXml")!.Element("forms")!.Element("form")!;
            Assert.AreEqual(profile == "Spacer" ? 3 : 4, inner.Descendants("control").Count(c => (string)c.Attribute("id") != "all_cancel" && (string)c.Attribute("id") != "all_confirm") + 2, profile);
            Assert.AreEqual(profile == "AnotherAssign" ? 2 : 1, inner.Descendants("tab").Count());
        }
    }

    [TestMethod]
    public void ReasonGraph()
    {
        var gold = DialogFixtures.Gold;
        Assert.AreEqual("all_reject_reason", DialogFixtures.Request["payload"]!["spec"]!["unique_name"]!.GetValue<string>());
        CollectionAssert.AreEqual(new[] { "all_title", "all_reason", "all_confirm", "all_cancel" }, gold.Descendants("control").Select(c => (string)c.Attribute("id")!).ToArray());
        Assert.AreEqual(2, gold.Descendants("Handler").Count());
        Assert.AreEqual(1, gold.Descendants("querystringparameter").Count());
        Assert.IsEmpty(ManageFormTool.ValidateFormXml(gold.ToString(), true).Errors);
    }
}
