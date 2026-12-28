#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Ribbon;

[TestClass]
public sealed class RibbonStructureOperationsCoverageTests
{
    private static XDocument EmptyRibbon() => XDocument.Parse("""
        <RibbonDiffXml>
          <CustomActions />
          <Templates>
            <RibbonTemplates Id="Mscrm.Templates">
              <GroupTemplate Id="Mscrm.Templates.Flexible2">
                <Layout Title="LargeLarge" LayoutStyle="LargeLarge" />
                <Layout Title="LargeMedium" LayoutStyle="LargeMedium" />
              </GroupTemplate>
            </RibbonTemplates>
          </Templates>
          <CommandDefinitions />
          <RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions>
          <LocLabels />
        </RibbonDiffXml>
        """);

    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static RibbonStructureOperations MakeOps() => new(null!, 1033);

    [TestMethod]
    public void ExecuteTabAndGroupLifecycle_CoversAddUpdateScalingAndErrors()
    {
        var ops = MakeOps();
        var doc = EmptyRibbon();

        // Add tab
        var addTab = ops.ExecuteAddTab(doc, "account", J("""{"tab_id":"new.account.Tab1","title":"Custom Tab","surface":"form"}"""));
        Assert.IsNull(addTab.error, addTab.error);

        // Update tab errors
        Assert.IsNotNull(ops.ExecuteUpdateTab(doc, "account", J("""{}""")).error);
        Assert.IsNotNull(ops.ExecuteUpdateTab(doc, "account", J("""{"tab_id":"missing"}""")).error);
        Assert.IsNotNull(ops.ExecuteUpdateTab(doc, "account", J("""{"tab_id":"new.account.Tab1","sequence":-1}""")).error);
        Assert.IsNotNull(ops.ExecuteUpdateTab(doc, "account", J("""{"tab_id":"new.account.Tab1","scaling":"bad"}""")).error);
        Assert.IsNotNull(ops.ExecuteUpdateTab(doc, "account", J("""{"tab_id":"new.account.Tab1"}""")).error);

        // Update tab with all fields
        var updTab = ops.ExecuteUpdateTab(doc, "account", J("""
            {
                "tab_id": "new.account.Tab1",
                "title": "Updated Tab",
                "description": "Tab description",
                "command": "new.TabCmd",
                "css_class": "my-css",
                "sequence": 50
            }
            """));
        Assert.IsNull(updTab.error, updTab.error);

        // Add group validation errors
        Assert.IsNotNull(ops.ExecuteAddGroup(doc, "account", J("""{}""")).error);
        Assert.IsNotNull(ops.ExecuteAddGroup(doc, "account", J("""{"tab_id":"missing.Tab","group_id":"g1","title":"G1"}""")).error);
        Assert.IsNotNull(ops.ExecuteAddGroup(doc, "account", J("""{"tab_id":"new.account.Tab1","group_id":"g1","title":"G1","max_size":"bad"}""")).error);
        Assert.IsNotNull(ops.ExecuteAddGroup(doc, "account", J("""{"tab_id":"new.account.Tab1","group_id":"g1","title":"G1","max_size":{}}""")).error);
        Assert.IsNotNull(ops.ExecuteAddGroup(doc, "account", J("""{"tab_id":"new.account.Tab1","group_id":"g1","title":"G1","template":"Mscrm.Templates.Flexible2","max_size":{"size":"InvalidSize"}}""")).error);

        // Add group to custom tab with valid inline max_size
        var addGrp = ops.ExecuteAddGroup(doc, "account", J("""
            {
                "tab_id": "new.account.Tab1",
                "group_id": "new.account.Tab1.Grp1",
                "title": "Group 1",
                "description": "Group desc",
                "template": "Mscrm.Templates.Flexible2",
                "max_size": { "size": "LargeMedium", "sequence": 20 }
            }
            """));
        Assert.IsNull(addGrp.error, addGrp.error);

        // Add group to OOB tab via surface
        var addOobGrp = ops.ExecuteAddGroup(doc, "account", J("""
            {
                "tab_id": "Mscrm.Form.account.MainTab",
                "surface": "form",
                "group_id": "new.account.OobGrp1",
                "title": "OOB Group",
                "max_size": { "size": "LargeMedium" }
            }
            """));
        Assert.IsNull(addOobGrp.error, addOobGrp.error);

        // Update group validation errors
        Assert.IsNotNull(ops.ExecuteUpdateGroup(doc, "account", J("""{}""")).error);
        Assert.IsNotNull(ops.ExecuteUpdateGroup(doc, "account", J("""{"group_id":"missing.Grp"}""")).error);
        Assert.IsNotNull(ops.ExecuteUpdateGroup(doc, "account", J("""{"group_id":"new.account.Tab1.Grp1","sequence":-5}""")).error);
        Assert.IsNotNull(ops.ExecuteUpdateGroup(doc, "account", J("""{"group_id":"new.account.Tab1.Grp1"}""")).error);

        // Update group valid
        var updGrp = ops.ExecuteUpdateGroup(doc, "account", J("""
            {
                "group_id": "new.account.Tab1.Grp1",
                "title": "Updated Group",
                "description": "Updated desc",
                "template": "Mscrm.Templates.Flexible2",
                "command": "new.GrpCmd",
                "sequence": 30
            }
            """));
        Assert.IsNull(updGrp.error, updGrp.error);
    }
}
