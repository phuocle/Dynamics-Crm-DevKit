using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRibbon;

[TestClass]
public class ManageRibbonOperationsTests
{
    private readonly FakeRibbonValidation _validation = new();

    [TestMethod]
    public void ExecuteAddButton_Form_BuildsButtonCommandRulesAndLabels()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);

        var (error, _, summary) = ops.ExecuteAddButton(doc, "account", Json("""
{
  "surface": "form",
  "label": "Open Dialog",
  "library": "devkit_/account.js",
  "function": "Account.openDialog",
  "enable_library": "devkit_/account.enable.js",
  "enable_function": "Account.canOpen",
  "modern_image": "devkit_/icons/open.svg",
  "tooltip_title": "Open",
  "tooltip_description": "Open dialog",
  "sequence": 42
}
"""));

        Assert.IsNull(error);
        StringAssert.Contains(summary!, "add_button");
        AssertElement(doc, "Button", "devkit.account.OpenDialog.Form.Button");
        AssertElement(doc, "CommandDefinition", "devkit.account.OpenDialog.Form.Command");
        AssertElement(doc, "EnableRule", "devkit.account.OpenDialog.Form.EnableRule");
        StringAssert.Contains(doc.ToString(), "PrimaryControl");
        StringAssert.Contains(doc.ToString(), "$webresource:devkit_/icons/open.svg");
        Assert.AreEqual(1, doc.Descendants("CustomAction").Count());
    }

    [TestMethod]
    public void ExecuteAddButton_SubGrid_AddsSelectionCountRuleAndGridParameters()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);

        var (error, _, _) = ops.ExecuteAddButton(doc, "account", Json("""
{
  "surface": "sub_grid",
  "label": "Bulk Approve",
  "library": "devkit_/bulk.js",
  "function": "Bulk.approve",
  "enable_library": "devkit_/bulk.enable.js",
  "enable_function": "Bulk.canApprove",
  "selection_min": 1
}
"""));

        Assert.IsNull(error);
        AssertSelectionCountRule(doc, "devkit.account.BulkApprove.SubGrid.EnableRuleSelectCount", "1", null);
        AssertCommandEnableRuleOrder(
            doc,
            "devkit.account.BulkApprove.SubGrid.Command",
            "devkit.account.BulkApprove.SubGrid.EnableRuleSelectCount",
            "devkit.account.BulkApprove.SubGrid.EnableRule");
        StringAssert.Contains(doc.ToString(), "SelectedControlSelectedItemIds");
    }

    [TestMethod]
    public void ExecuteAddButton_MainGrid_AddsSelectionCountRuleBeforeJavascriptEnableRule()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);

        var (error, _, _) = ops.ExecuteAddButton(doc, "ab_shipment", Json("""
{
  "surface": "main_grid",
  "label": "Check Invent Sum",
  "library": "devkit_/shipment.js",
  "function": "Shipment.checkInventSum",
  "enable_library": "devkit_/shipment.enable.js",
  "enable_function": "Shipment.canCheckInventSum",
  "selection_min": 1,
  "selection_max": 1
}
"""));

        Assert.IsNull(error);
        AssertSelectionCountRule(doc, "devkit.ab_shipment.CheckInventSum.HomepageGrid.EnableRuleSelectCount", "1", "1");
        AssertCommandEnableRuleOrder(
            doc,
            "devkit.ab_shipment.CheckInventSum.HomepageGrid.Command",
            "devkit.ab_shipment.CheckInventSum.HomepageGrid.EnableRuleSelectCount",
            "devkit.ab_shipment.CheckInventSum.HomepageGrid.EnableRule");
    }

    [TestMethod]
    public void ExecuteAddButton_MainGrid_DefaultDoesNotAddSelectionCountRule()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);

        var (setupError, _, _) = ops.ExecuteAddButton(doc, "account", Json("""
{
  "surface": "main_grid",
  "label": "Open Dialog",
  "library": "devkit_/account.js",
  "function": "Account.open",
  "enable_library": "devkit_/account.enable.js",
  "enable_function": "Account.canOpen",
  "selection_min": 1
}
"""));
        Assert.IsNull(setupError);
        AssertSelectionCountRule(doc, "devkit.account.OpenDialog.HomepageGrid.EnableRuleSelectCount", "1", null);

        var (error, _, _) = ops.ExecuteAddButton(doc, "account", AddButtonJson("main_grid", "Open Dialog"));

        Assert.IsNull(error);
        AssertNoRuleDefinition(doc, "devkit.account.OpenDialog.HomepageGrid.EnableRuleSelectCount");
        var enableRules = GetElement(doc, "CommandDefinition", "devkit.account.OpenDialog.HomepageGrid.Command")
            .Element("EnableRules")!
            .Elements("EnableRule")
            .ToList();
        Assert.AreEqual(1, enableRules.Count);
        Assert.AreEqual("devkit.account.OpenDialog.HomepageGrid.EnableRule", enableRules[0].Attribute("Id")?.Value);
    }

    [TestMethod]
    public void ExecuteUpdateButton_CustomButton_UpdatesCommandAndVisualFields()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);
        ops.ExecuteAddButton(doc, "account", AddButtonJson("form", "Open Dialog"));

        var buttonId = "devkit.account.OpenDialog.Form.Button";
        var (error, _, summary) = ops.ExecuteUpdateButton(doc, "account", Json($$"""
{
  "button_id": "{{buttonId}}",
  "label": "Open Now",
  "library": "devkit_/account.v2.js",
  "function": "Account.openNow",
  "enable_library": "devkit_/account.enable.v2.js",
  "enable_function": "Account.canOpenNow",
  "modern_image": "devkit_/icons/open-now.svg",
  "tooltip_title": "Open now",
  "tooltip_description": "Open immediately",
  "sequence": 7
}
"""));

        Assert.IsNull(error);
        StringAssert.Contains(summary!, "update_button");
        var button = GetElement(doc, "Button", buttonId);
        Assert.AreEqual("7", button.Attribute("Sequence")?.Value);
        StringAssert.Contains(doc.ToString(), "Account.openNow");
        StringAssert.Contains(doc.ToString(), "$webresource:devkit_/account.enable.v2.js");
        StringAssert.Contains(doc.ToString(), "Open Now");
    }

    [TestMethod]
    public void ExecuteButtonOperations_SynchronizeDependenciesAndPreserveHandlers()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);
        const string prefix = "devkit.account.OpenDialog.HomepageGrid";
        var (addError, _, _) = ops.ExecuteAddButton(doc, "account", Json("""
{
  "surface": "main_grid", "label": "Open Dialog",
  "library": "devkit_/account.js", "function": "Account.open",
  "enable_library": "devkit_/account.enable.js", "enable_function": "Account.canOpen",
  "dependency_libraries": ["devkit_/shared.js", "$webresource:devkit_/webapi.js", "DEVKIT_/SHARED.js"],
  "selection_min": 1
}
"""));
        Assert.IsNull(addError);
        AssertDependencies(doc, prefix, "Account.open", "Account.canOpen", "devkit_/shared.js", "devkit_/webapi.js");
        AssertSelectionCountRule(doc, $"{prefix}.EnableRuleSelectCount", "1", null);

        var otherAction = new XElement("JavaScriptFunction", new XAttribute("FunctionName", "Account.log"),
            new XAttribute("Library", "$webresource:devkit_/audit.js"));
        GetElement(doc, "CommandDefinition", $"{prefix}.Command").Element("Actions")!.Add(otherAction);

        var update = Json($$"""
{
  "button_id": "{{prefix}}.Button", "dependency_libraries": ["devkit_/webapi.js", "devkit_/new.js"],
  "library": "devkit_/account.v2.js", "function": "Account.openV2",
  "enable_library": "devkit_/account.enable.v2.js", "enable_function": "Account.canOpenV2"
}
""");
        Assert.IsNull(ops.ExecuteUpdateButton(doc, "account", update).error);
        var updated = doc.ToString();
        Assert.IsNull(ops.ExecuteUpdateButton(doc, "account", update).error);
        Assert.AreEqual(updated, doc.ToString());
        AssertDependencies(doc, prefix, "Account.openV2", "Account.canOpenV2", "devkit_/webapi.js", "devkit_/new.js");
        Assert.AreEqual("$webresource:devkit_/account.v2.js", doc.Descendants("JavaScriptFunction")
            .Single(e => (string?)e.Attribute("FunctionName") == "Account.openV2").Attribute("Library")?.Value);
        Assert.AreEqual("$webresource:devkit_/account.enable.v2.js", doc.Descendants("CustomRule")
            .Single(e => (string?)e.Attribute("FunctionName") == "Account.canOpenV2").Attribute("Library")?.Value);

        Assert.IsNull(ops.ExecuteUpdateButton(doc, "account", Json($$"""
{ "button_id": "{{prefix}}.Button", "function": "Account.openV3", "enable_function": "Account.canOpenV3" }
""")).error);
        AssertDependencies(doc, prefix, "Account.openV3", "Account.canOpenV3", "devkit_/webapi.js", "devkit_/new.js");

        Assert.IsNull(ops.ExecuteUpdateButton(doc, "account", Json($$"""
{ "button_id": "{{prefix}}.Button", "dependency_libraries": [] }
""")).error);
        AssertDependencies(doc, prefix, "Account.openV3", "Account.canOpenV3");
        Assert.IsNotNull(otherAction.Parent);
        AssertSelectionCountRule(doc, $"{prefix}.EnableRuleSelectCount", "1", null);
    }

    [TestMethod]
    [DataRow("null", "must be an array")]
    [DataRow("\"devkit_/shared.js\"", "must be an array")]
    [DataRow("[42]", "non-empty web resource name")]
    [DataRow("[\"  $webresource:  \" ]", "non-empty web resource name")]
    [DataRow("[\"devkit_/missing.js\"]", "not found in Dataverse")]
    public void ExecuteUpdateButton_InvalidDependencies_ReturnsError(string dependenciesJson, string expectedError)
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);
        Assert.IsNull(ops.ExecuteAddButton(doc, "account", AddButtonJson("sub_grid", "Open Dialog")).error);
        var before = doc.ToString();

        var result = ops.ExecuteUpdateButton(doc, "account", Json($$"""
{ "label": "Open Dialog", "dependency_libraries": {{dependenciesJson}} }
"""));

        StringAssert.Contains(result.error, expectedError);
        Assert.AreEqual(before, doc.ToString());
    }

    [TestMethod]
    public void ExecuteHideShowButton_CustomButton_TogglesAlwaysDisabledRule()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);
        ops.ExecuteAddButton(doc, "account", AddButtonJson("form", "Open Dialog"));

        var buttonId = "devkit.account.OpenDialog.Form.Button";
        var (hideError, _, _) = ops.ExecuteHideButton(doc, "account", Json($$"""{ "button_id": "{{buttonId}}" }"""));

        Assert.IsNull(hideError);
        AssertElement(doc, "EnableRule", "devkit.account.AlwaysDisabled.EnableRule");

        var (showError, _, _) = ops.ExecuteShowButton(doc, "account", Json($$"""{ "button_id": "{{buttonId}}" }"""));

        Assert.IsNull(showError);
        Assert.IsFalse(doc.Descendants("EnableRule").Any(e => e.Attribute("Id")?.Value == "devkit.account.AlwaysDisabled.EnableRule"));
    }

    [TestMethod]
    public void ExecuteHideShowButton_OobButton_TogglesHideCustomAction()
    {
        var doc = EmptyRibbon();
        var validation = new FakeRibbonValidation { TreatAsOob = true };
        var ops = new RibbonButtonOperations(validation, 1033);

        var (hideError, _, _) = ops.ExecuteHideButton(doc, "account", Json("""{ "button_id": "Mscrm.Form.account.Activate" }"""));

        Assert.IsNull(hideError);
        Assert.AreEqual("Mscrm.Form.account.Activate", doc.Descendants("HideCustomAction").Single().Attribute("Location")?.Value);

        var (showError, _, _) = ops.ExecuteShowButton(doc, "account", Json("""{ "button_id": "Mscrm.Form.account.Activate" }"""));

        Assert.IsNull(showError);
        Assert.AreEqual(0, doc.Descendants("HideCustomAction").Count());
    }

    [TestMethod]
    public void ExecuteAddSplitButton_MainGrid_BuildsSplitButtonItemsCommandsAndRules()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonFlyoutOperations(_validation, 1033);

        var (error, _, summary) = ops.ExecuteAddSplitButton(doc, "account", Json("""
{
  "surface": "main_grid",
  "label": "Actions",
  "library": "devkit_/actions.js",
  "function": "Actions.run",
  "enable_library": "devkit_/actions.enable.js",
  "enable_function": "Actions.canRun",
  "items": [
    { "label": "Print", "library": "devkit_/print.js", "function": "Print.run", "enable_library": "devkit_/print.enable.js", "enable_function": "Print.canRun", "sequence": 20 },
    { "label": "Email", "library": "devkit_/email.js", "function": "Email.run", "enable_library": "devkit_/email.enable.js", "enable_function": "Email.canRun" }
  ]
}
"""));

        Assert.IsNull(error);
        StringAssert.Contains(summary!, "add_split_button");
        AssertElement(doc, "SplitButton", "devkit.account.Actions.HomepageGrid.SplitButton");
        AssertElement(doc, "Button", "devkit.account.Actions.HomepageGrid.Print.Button");
        AssertElement(doc, "Button", "devkit.account.Actions.HomepageGrid.Email.Button");
        AssertElement(doc, "CommandDefinition", "devkit.account.Actions.HomepageGrid.Print.Command");
        AssertElement(doc, "EnableRule", "devkit.account.Actions.HomepageGrid.Email.EnableRule");
        StringAssert.Contains(doc.ToString(), "SelectedControlSelectedItemIds");
    }

    [TestMethod]
    public void ExecuteUpdateSplitButton_UpdatesMainAndItemFields()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonFlyoutOperations(_validation, 1033);
        ops.ExecuteAddSplitButton(doc, "account", AddSplitJson("form", "Actions"));

        var splitId = "devkit.account.Actions.Form.SplitButton";
        var (error, _, summary) = ops.ExecuteUpdateSplitButton(doc, "account", Json($$"""
{
  "split_button_id": "{{splitId}}",
  "label": "Actions Updated",
  "library": "devkit_/actions.v2.js",
  "function": "Actions.runV2",
  "enable_library": "devkit_/actions.enable.v2.js",
  "enable_function": "Actions.canRunV2",
  "modern_image": "devkit_/icons/actions.svg",
  "sequence": 55,
  "items": [
    { "item_label": "Print", "label": "Print Now", "library": "devkit_/print.v2.js", "function": "Print.runV2", "enable_library": "devkit_/print.enable.v2.js", "enable_function": "Print.canRunV2", "sequence": 5 }
  ]
}
"""));

        Assert.IsNull(error);
        StringAssert.Contains(summary!, "update_split_button");
        Assert.AreEqual("55", GetElement(doc, "SplitButton", splitId).Attribute("Sequence")?.Value);
        StringAssert.Contains(doc.ToString(), "Actions.runV2");
        StringAssert.Contains(doc.ToString(), "Print.runV2");
        StringAssert.Contains(doc.ToString(), "Print Now");
    }

    [TestMethod]
    public void ExecuteAddFlyoutStatic_SubGrid_BuildsFlyoutAnchorItemsCommandsAndRules()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonFlyoutOperations(_validation, 1033);

        var (error, _, summary) = ops.ExecuteAddFlyoutStatic(doc, "account", AddFlyoutJson("sub_grid", "More Actions"));

        Assert.IsNull(error);
        StringAssert.Contains(summary!, "add_flyout_static");
        AssertElement(doc, "FlyoutAnchor", "devkit.account.MoreActions.SubGrid.FlyoutAnchor");
        AssertElement(doc, "Button", "devkit.account.MoreActions.SubGrid.Print.Button");
        AssertElement(doc, "Button", "devkit.account.MoreActions.SubGrid.Email.Button");
        StringAssert.Contains(doc.ToString(), "SelectedControlSelectedItemIds");
    }

    [TestMethod]
    public void ExecuteUpdateFlyoutStatic_UpdatesFlyoutAndItemFields()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonFlyoutOperations(_validation, 1033);
        ops.ExecuteAddFlyoutStatic(doc, "account", AddFlyoutJson("form", "More Actions"));

        var flyoutId = "devkit.account.MoreActions.Form.FlyoutAnchor";
        var (error, _, summary) = ops.ExecuteUpdateFlyoutStatic(doc, "account", Json($$"""
{
  "flyout_id": "{{flyoutId}}",
  "label": "More Updated",
  "tooltip_title": "Updated",
  "tooltip_description": "Updated description",
  "modern_image": "devkit_/icons/more.svg",
  "sequence": 33,
  "items": [
    { "item_label": "Print", "label": "Print Updated", "library": "devkit_/print.v2.js", "function": "Print.runV2", "enable_library": "devkit_/print.enable.v2.js", "enable_function": "Print.canRunV2", "sequence": 11 }
  ]
}
"""));

        Assert.IsNull(error);
        StringAssert.Contains(summary!, "update_flyout_static");
        Assert.AreEqual("33", GetElement(doc, "FlyoutAnchor", flyoutId).Attribute("Sequence")?.Value);
        StringAssert.Contains(doc.ToString(), "Print Updated");
        StringAssert.Contains(doc.ToString(), "Print.runV2");
    }

    [TestMethod]
    [DataRow(true, "split_button_id", "SplitButton")]
    [DataRow(false, "flyout_id", "FlyoutAnchor")]
    public void ExecuteMenuOperations_KeepDependenciesScopedToEachCommand(bool split, string idField, string controlType)
    {
        var doc = EmptyRibbon();
        var ops = new RibbonFlyoutOperations(_validation, 1033);
        var parentDependencies = split ? "\"dependency_libraries\": [\"devkit_/main.js\"]," : "";
        var add = Json($$"""
{
  "surface": "sub_grid", "label": "Actions", {{parentDependencies}}
  "library": "devkit_/actions.js", "function": "Actions.run",
  "enable_library": "devkit_/actions.enable.js", "enable_function": "Actions.canRun",
  "items": [
    { "label": "Print", "library": "devkit_/print.js", "function": "Print.run", "enable_library": "devkit_/print.js", "enable_function": "Print.canRun", "dependency_libraries": ["devkit_/shared.js"] },
    { "label": "Email", "library": "devkit_/email.js", "function": "Email.run", "enable_library": "devkit_/email.js", "enable_function": "Email.canRun" }
  ]
}
""");
        Assert.IsNull((split ? ops.ExecuteAddSplitButton(doc, "account", add) : ops.ExecuteAddFlyoutStatic(doc, "account", add)).error);
        const string prefix = "devkit.account.Actions.SubGrid";
        if (split)
            AssertDependencies(doc, prefix, "Actions.run", "Actions.canRun", "devkit_/main.js");
        else
            Assert.IsFalse(GetElement(doc, "CommandDefinition", $"{prefix}.Command").Element("Actions")!.HasElements);
        AssertDependencies(doc, $"{prefix}.Print", "Print.run", "Print.canRun", "devkit_/shared.js");

        var parentUpdate = split ? "\"dependency_libraries\": []," : "";
        var update = Json($$"""
{
  "{{idField}}": "{{prefix}}.{{controlType}}", {{parentUpdate}}
  "items": [{ "item_label": "Print", "dependency_libraries": ["devkit_/webapi.js"], "function": "Print.runV2" }]
}
""");
        Assert.IsNull((split ? ops.ExecuteUpdateSplitButton(doc, "account", update) : ops.ExecuteUpdateFlyoutStatic(doc, "account", update)).error);
        if (split)
            AssertDependencies(doc, prefix, "Actions.run", "Actions.canRun");
        AssertDependencies(doc, $"{prefix}.Print", "Print.runV2", "Print.canRun", "devkit_/webapi.js");
        AssertDependencies(doc, $"{prefix}.Email", "Email.run", "Email.canRun");
    }

    [TestMethod]
    public void ExecuteUpdateFlyoutStatic_DisplayRulesOnlyItem_AddsCustomEnableRuleAndDependenciesInSingleOp()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonFlyoutOperations(_validation, 1033);
        var add = Json("""
{
  "surface": "form",
  "label": "Action",
  "items": [
    {
      "label": "Ready for Posting",
      "library": "abiz_/entities/abiz_document.js",
      "function": "formDocument_Ribbon.Click_ReadyForPosting",
      "display_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
    },
    {
      "label": "Post",
      "library": "abiz_/entities/abiz_document.js",
      "function": "formDocument_Ribbon.Click_Post",
      "display_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
    }
  ]
}
""");
        var addResult = ops.ExecuteAddFlyoutStatic(doc, "abiz_document", add);
        Assert.IsNull(addResult.error, addResult.error);

        const string flyoutPrefix = "devkit.abiz_document.Action.Form";
        const string itemPrefix = $"{flyoutPrefix}.ReadyForPosting";
        var itemCmdBefore = GetElement(doc, "CommandDefinition", $"{itemPrefix}.Command");
        Assert.IsFalse(itemCmdBefore.Element("EnableRules")!.HasElements, "Item should start with empty <EnableRules />.");

        var update = Json($$"""
{
  "flyout_id": "{{flyoutPrefix}}.FlyoutAnchor",
  "items": [{
    "item_label": "Ready for Posting",
    "library": "abiz_/entities/abiz_document.js",
    "function": "formDocument_Ribbon.Click_ReadyForPosting",
    "parameters": ["PrimaryControl", "PrimaryEntityTypeName", "PrimaryItemIds"],
    "enable_library": "abiz_/entities/abiz_document.js",
    "enable_function": "formDocument_Ribbon.Can_ReadyForPosting",
    "enable_parameters": ["PrimaryControl", "PrimaryEntityTypeName", "PrimaryItemIds"],
    "dependency_libraries": [
      "abiz_/lib/shared.js",
      "abiz_/lib/devkit.js"
    ]
  }]
}
""");
        var updateResult = ops.ExecuteUpdateFlyoutStatic(doc, "abiz_document", update);
        Assert.IsNull(updateResult.error, updateResult.error);

        var itemCmdAfter = GetElement(doc, "CommandDefinition", $"{itemPrefix}.Command");
        CollectionAssert.Contains(
            itemCmdAfter.Element("EnableRules")!.Elements("EnableRule").Select(e => (string)e.Attribute("Id")!).ToList(),
            $"{itemPrefix}.EnableRule");

        AssertDependencies(doc, itemPrefix,
            "formDocument_Ribbon.Click_ReadyForPosting",
            "formDocument_Ribbon.Can_ReadyForPosting",
            "abiz_/lib/shared.js", "abiz_/lib/devkit.js");

        var enableCustomRule = doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Elements("EnableRule")
            .Single(e => (string?)e.Attribute("Id") == $"{itemPrefix}.EnableRule")
            .Elements("CustomRule").Last();
        CollectionAssert.AreEqual(
            new[] { "PrimaryControl", "PrimaryEntityTypeName", "PrimaryItemIds" },
            enableCustomRule.Elements("CrmParameter").Select(e => (string)e.Attribute("Value")!).ToList());

        var xml = doc.ToString(System.Xml.Linq.SaveOptions.None);
        var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
        Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
        Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));
    }

    [TestMethod]
    public void ExecuteUpdateButton_DisplayRulesOnly_AddsCustomEnableRuleAndDependenciesInSingleOp()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);
        var addResult = ops.ExecuteAddButton(doc, "account", Json("""
{
  "surface": "form",
  "label": "Approve",
  "library": "devkit_/account.js",
  "function": "Account.approve",
  "display_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
}
"""));
        Assert.IsNull(addResult.error, addResult.error);

        const string prefix = "devkit.account.Approve.Form";
        Assert.IsFalse(GetElement(doc, "CommandDefinition", $"{prefix}.Command").Element("EnableRules")!.HasElements);

        var updateResult = ops.ExecuteUpdateButton(doc, "account", Json($$"""
{
  "button_id": "{{prefix}}.Button",
  "enable_library": "devkit_/account.js",
  "enable_function": "Account.canApprove",
  "enable_parameters": ["PrimaryControl"],
  "dependency_libraries": ["devkit_/shared.js"]
}
"""));
        Assert.IsNull(updateResult.error, updateResult.error);

        AssertDependencies(doc, prefix, "Account.approve", "Account.canApprove", "devkit_/shared.js");
        CollectionAssert.Contains(
            GetElement(doc, "CommandDefinition", $"{prefix}.Command").Element("EnableRules")!.Elements("EnableRule").Select(e => (string)e.Attribute("Id")!).ToList(),
            $"{prefix}.EnableRule");

        var xml = doc.ToString(System.Xml.Linq.SaveOptions.None);
        var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
        Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
        Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));
    }

    [TestMethod]
    public void ExecuteUpdateSplitButton_DisplayRulesOnly_AddsCustomEnableRuleAndDependenciesOnMainAndItem()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonFlyoutOperations(_validation, 1033);
        var addResult = ops.ExecuteAddSplitButton(doc, "account", Json("""
{
  "surface": "form",
  "label": "Process",
  "library": "devkit_/process.js",
  "function": "Process.main",
  "display_rules": [{ "kind": "FormStateRule", "state": "Existing" }],
  "items": [
    {
      "label": "Submit",
      "library": "devkit_/process.js",
      "function": "Process.submit",
      "display_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
    }
  ]
}
"""));
        Assert.IsNull(addResult.error, addResult.error);

        const string prefix = "devkit.account.Process.Form";
        var updateResult = ops.ExecuteUpdateSplitButton(doc, "account", Json($$"""
{
  "split_button_id": "{{prefix}}.SplitButton",
  "enable_library": "devkit_/process.js",
  "enable_function": "Process.canMain",
  "dependency_libraries": ["devkit_/main.js"],
  "items": [{
    "item_label": "Submit",
    "enable_library": "devkit_/process.js",
    "enable_function": "Process.canSubmit",
    "dependency_libraries": ["devkit_/shared.js"]
  }]
}
"""));
        Assert.IsNull(updateResult.error, updateResult.error);

        AssertDependencies(doc, prefix, "Process.main", "Process.canMain", "devkit_/main.js");
        AssertDependencies(doc, $"{prefix}.Submit", "Process.submit", "Process.canSubmit", "devkit_/shared.js");

        var xml = doc.ToString(System.Xml.Linq.SaveOptions.None);
        var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
        Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
        Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));
    }

    [TestMethod]
    public void ExecuteUpdateButton_DisplayRulesOnly_AddsAndClearsDependenciesWithoutCustomEnableRule()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);
        Assert.IsNull(ops.ExecuteAddButton(doc, "account", Json("""
{
  "surface": "form",
  "label": "Post",
  "library": "devkit_/account.js",
  "function": "Account.post",
  "display_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
}
""")).error);

        const string prefix = "devkit.account.Post.Form";
        Assert.IsNull(ops.ExecuteUpdateButton(doc, "account", Json($$"""
{
  "button_id": "{{prefix}}.Button",
  "dependency_libraries": ["devkit_/shared.js"]
}
""")).error);

        var actions = GetElement(doc, "CommandDefinition", $"{prefix}.Command").Element("Actions")!.Elements("JavaScriptFunction").ToList();
        Assert.AreEqual(2, actions.Count);
        Assert.AreEqual("isNaN", (string)actions[0].Attribute("FunctionName")!);
        Assert.AreEqual("$webresource:devkit_/shared.js", (string)actions[0].Attribute("Library")!);
        Assert.AreEqual("Account.post", (string)actions[1].Attribute("FunctionName")!);

        var enableRule = doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Elements("EnableRule")
            .Single(e => (string?)e.Attribute("Id") == $"{prefix}.EnableRule");
        var customRules = enableRule.Elements("CustomRule").ToList();
        Assert.AreEqual(1, customRules.Count);
        Assert.AreEqual("isNaN", (string)customRules[0].Attribute("FunctionName")!);

        var xmlWithDeps = doc.ToString(System.Xml.Linq.SaveOptions.None);
        Assert.AreEqual(0, RibbonValidation.ValidateRibbonXml(xmlWithDeps).Errors.Count);
        Assert.AreEqual(0, RibbonValidation.ValidateRibbonSemantics(xmlWithDeps).Errors.Count);

        // Clearing dependencies on a dependency-only EnableRule should remove the empty EnableRule and its command reference.
        Assert.IsNull(ops.ExecuteUpdateButton(doc, "account", Json($$"""
{
  "button_id": "{{prefix}}.Button",
  "dependency_libraries": []
}
""")).error);

        Assert.IsFalse(doc.Descendants("EnableRule").Any(e => (string?)e.Attribute("Id") == $"{prefix}.EnableRule"));
        var xmlCleared = doc.ToString(System.Xml.Linq.SaveOptions.None);
        Assert.AreEqual(0, RibbonValidation.ValidateRibbonXml(xmlCleared).Errors.Count);
        Assert.AreEqual(0, RibbonValidation.ValidateRibbonSemantics(xmlCleared).Errors.Count);
    }

    [TestMethod]
    public void ExecuteUpdateButton_DisplayRulesOnly_PartialEnableRuleReturnsErrorWithoutMutating()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonButtonOperations(_validation, 1033);
        Assert.IsNull(ops.ExecuteAddButton(doc, "account", Json("""
{
  "surface": "form",
  "label": "Post",
  "library": "devkit_/account.js",
  "function": "Account.post",
  "display_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
}
""")).error);
        var before = doc.ToString();

        var result = ops.ExecuteUpdateButton(doc, "account", Json("""
{
  "button_id": "devkit.account.Post.Form.Button",
  "enable_library": "devkit_/account.js"
}
"""));
        Assert.IsNotNull(result.error);
        StringAssert.Contains(result.error!, "without both 'enable_library' and 'enable_function'");
        Assert.AreEqual(before, doc.ToString());
    }

    [TestMethod]
    public void ExecuteHideShowFlyoutItem_TogglesAlwaysDisabledRule()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonFlyoutOperations(_validation, 1033);
        ops.ExecuteAddFlyoutStatic(doc, "account", AddFlyoutJson("form", "More Actions"));

        var identifyPrint = Json("""{ "flyout_label": "More Actions", "item_label": "Print" }""");
        var (hideError, _, _) = ops.ExecuteHideFlyoutItem(doc, "account", identifyPrint);

        Assert.IsNull(hideError);
        AssertElement(doc, "EnableRule", "devkit.account.AlwaysDisabled.EnableRule");

        var (showError, _, _) = ops.ExecuteShowFlyoutItem(doc, "account", identifyPrint);

        Assert.IsNull(showError);
        Assert.IsFalse(doc.Descendants("EnableRule").Any(e => e.Attribute("Id")?.Value == "devkit.account.AlwaysDisabled.EnableRule"));
    }

    [TestMethod]
    public void ExecuteAddSplitButton_DuplicateItemSlug_ReturnsValidationError()
    {
        var doc = EmptyRibbon();
        var ops = new RibbonFlyoutOperations(_validation, 1033);

        var (error, _, summary) = ops.ExecuteAddSplitButton(doc, "account", Json("""
{
  "surface": "form",
  "label": "Actions",
  "library": "devkit_/actions.js",
  "function": "Actions.run",
  "enable_library": "devkit_/actions.enable.js",
  "enable_function": "Actions.canRun",
  "items": [
    { "label": "Print", "library": "devkit_/print.js", "function": "Print.run", "enable_library": "devkit_/print.enable.js", "enable_function": "Print.canRun" },
    { "label": "Print", "library": "devkit_/print2.js", "function": "Print2.run", "enable_library": "devkit_/print2.enable.js", "enable_function": "Print2.canRun" }
  ]
}
"""));

        Assert.IsNotNull(error);
        Assert.IsNull(summary);
        StringAssert.Contains(error!, "Duplicate item slug");
    }

    private static XDocument EmptyRibbon() => XDocument.Parse(RibbonXmlHelpers.GetEmptyRibbonDiffXml());

    private static JsonElement AddButtonJson(string surface, string label) => Json($$"""
{
  "surface": "{{surface}}",
  "label": "{{label}}",
  "library": "devkit_/account.js",
  "function": "Account.open",
  "enable_library": "devkit_/account.enable.js",
  "enable_function": "Account.canOpen"
}
""");

    private static JsonElement AddSplitJson(string surface, string label) => Json($$"""
{
  "surface": "{{surface}}",
  "label": "{{label}}",
  "library": "devkit_/actions.js",
  "function": "Actions.run",
  "enable_library": "devkit_/actions.enable.js",
  "enable_function": "Actions.canRun",
  "items": [
    { "label": "Print", "library": "devkit_/print.js", "function": "Print.run", "enable_library": "devkit_/print.enable.js", "enable_function": "Print.canRun" }
  ]
}
""");

    private static JsonElement AddFlyoutJson(string surface, string label) => Json($$"""
{
  "surface": "{{surface}}",
  "label": "{{label}}",
  "library": "devkit_/ignored.js",
  "function": "Ignored.run",
  "enable_library": "devkit_/ignored.enable.js",
  "enable_function": "Ignored.canRun",
  "items": [
    { "label": "Print", "library": "devkit_/print.js", "function": "Print.run", "enable_library": "devkit_/print.enable.js", "enable_function": "Print.canRun" },
    { "label": "Email", "library": "devkit_/email.js", "function": "Email.run", "enable_library": "devkit_/email.enable.js", "enable_function": "Email.canRun" }
  ]
}
""");

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static XElement GetElement(XDocument doc, string elementName, string id)
    {
        return doc.Descendants(elementName)
            .Single(e => string.Equals(e.Attribute("Id")?.Value, id, StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertElement(XDocument doc, string elementName, string id)
    {
        Assert.IsTrue(doc.Descendants(elementName).Any(e =>
            string.Equals(e.Attribute("Id")?.Value, id, StringComparison.OrdinalIgnoreCase)), $"{elementName} '{id}' not found.");
    }

    private static void AssertSelectionCountRule(XDocument doc, string ruleId, string? min, string? max)
    {
        var rule = GetRuleDefinition(doc, ruleId);
        var countRule = rule.Element("SelectionCountRule");

        Assert.IsNotNull(countRule);
        Assert.AreEqual(min, countRule.Attribute("Minimum")?.Value);
        Assert.AreEqual(max, countRule.Attribute("Maximum")?.Value);
    }

    private static void AssertDependencies(XDocument doc, string idPrefix, string clickHandler, string enableHandler, params string[] libraries)
    {
        var actions = GetElement(doc, "CommandDefinition", $"{idPrefix}.Command").Element("Actions")!
            .Elements("JavaScriptFunction").ToArray();
        var rules = GetRuleDefinition(doc, $"{idPrefix}.EnableRule").Elements("CustomRule").ToArray();
        Assert.AreEqual(libraries.Length, actions.Count(e => (string?)e.Attribute("FunctionName") == "isNaN"));
        Assert.AreEqual(libraries.Length, rules.Count(e => (string?)e.Attribute("FunctionName") == "isNaN"));
        for (var i = 0; i < libraries.Length; i++)
        {
            var library = $"$webresource:{libraries[i]}";
            Assert.IsTrue(XNode.DeepEquals(new XElement("JavaScriptFunction",
                new XAttribute("FunctionName", "isNaN"), new XAttribute("Library", library)), actions[i]));
            Assert.IsTrue(XNode.DeepEquals(new XElement("CustomRule",
                new XAttribute("FunctionName", "isNaN"), new XAttribute("Library", library), new XAttribute("Default", "true")), rules[i]));
        }
        Assert.AreEqual(clickHandler, actions[libraries.Length].Attribute("FunctionName")?.Value);
        Assert.AreEqual(enableHandler, rules[libraries.Length].Attribute("FunctionName")?.Value);
    }

    private static void AssertCommandEnableRuleOrder(XDocument doc, string commandId, string selectRuleId, string jsRuleId)
    {
        var enableRules = GetElement(doc, "CommandDefinition", commandId)
            .Element("EnableRules")!
            .Elements("EnableRule")
            .ToList();

        Assert.AreEqual(2, enableRules.Count);
        Assert.AreEqual(selectRuleId, enableRules[0].Attribute("Id")?.Value);
        Assert.AreEqual("1", enableRules[0].Attribute("Order")?.Value);
        Assert.AreEqual(jsRuleId, enableRules[1].Attribute("Id")?.Value);
        Assert.AreEqual("2", enableRules[1].Attribute("Order")?.Value);
    }

    private static XElement GetRuleDefinition(XDocument doc, string ruleId)
    {
        return doc.Root!
            .Element("RuleDefinitions")!
            .Element("EnableRules")!
            .Elements("EnableRule")
            .Single(e => string.Equals(e.Attribute("Id")?.Value, ruleId, StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertNoRuleDefinition(XDocument doc, string ruleId)
    {
        Assert.IsFalse(doc.Root!
            .Element("RuleDefinitions")!
            .Element("EnableRules")!
            .Elements("EnableRule")
            .Any(e => string.Equals(e.Attribute("Id")?.Value, ruleId, StringComparison.OrdinalIgnoreCase)));
    }

    private sealed class FakeRibbonValidation : IRibbonValidation
    {
        public bool TreatAsOob { get; set; }

        public string ValidateWebResourceExists(string webResourceName)
        {
            return webResourceName?.Contains("missing", StringComparison.OrdinalIgnoreCase) == true
                ? $"Error: Web resource '{webResourceName}' not found in Dataverse."
                : null!;
        }

        public bool IsOobButton(string entityName, string buttonId) => TreatAsOob;
    }
}
