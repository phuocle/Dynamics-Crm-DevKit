#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRibbon
{
    [TestClass]
    public sealed class RibbonP2RulesTranslationsUncustomiseTests
    {
        private sealed class FakeValidation : IRibbonValidation
        {
            public HashSet<string> ValidWebResources { get; } = new(StringComparer.OrdinalIgnoreCase)
            {
                "abiz_/js/holiday.js",
                "abiz_/js/enable.js"
            };

            public string? ValidateEntityExists(string entityName) => null;

            public string? ValidateWebResourceExists(string webResourceName) =>
                ValidWebResources.Contains(webResourceName) ? null : $"Web resource '{webResourceName}' not found.";

            public bool IsOobButton(string entityName, string buttonId) =>
                buttonId.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase);
        }

        private static JsonElement ParseOp(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }

        private static XDocument EmptyDoc() => XDocument.Parse(RibbonXmlHelpers.GetEmptyRibbonDiffXml());

        [TestMethod]
        public void AddButton_WithAll7StructuredRulesAndPlatformRules_PassesXsdAndSemantics()
        {
            var ops = new RibbonButtonOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();
            var op = ParseOp("""
            {
              "action": "add_button",
              "surface": "sub_grid",
              "label": "Approve Holiday",
              "library": "abiz_/js/holiday.js",
              "function": "Abiz.Holiday.approve",
              "platform_enable_rules": ["Mscrm.ShowOnGridAndQuickAction"],
              "enable_rules": [
                { "kind": "FormStateRule", "state": "Existing" },
                { "kind": "ValueRule", "field": "statecode", "value": 0 },
                { "kind": "RecordPrivilegeRule", "privilege_type": "Write", "applies_to": "PrimaryEntity" },
                { "kind": "SelectionCountRule", "minimum": 1, "maximum": 5 },
                { "kind": "CustomRule", "library": "abiz_/js/enable.js", "function": "Abiz.canApprove", "parameters": ["SelectedControl", { "bool": true }] },
                {
                  "kind": "OrRule",
                  "or": [
                    { "kind": "ValueRule", "field": "statuscode", "value": "1" },
                    [
                      { "kind": "FormStateRule", "state": "ReadOnly", "invert": true },
                      { "kind": "SelectionCountRule", "minimum": 2 }
                    ]
                  ]
                }
              ],
              "display_rules": [
                { "kind": "EntityPrivilegeRule", "privilege_type": "Write", "privilege_depth": "Basic" },
                { "kind": "FormStateRule", "state": "Existing", "default": true }
              ]
            }
            """);

            var (error, hint, summary) = ops.ExecuteAddButton(doc, "abiz_holiday", op);
            Assert.IsNull(error, hint);
            StringAssert.Contains(summary, "enable=structured");

            var xml = doc.ToString(SaveOptions.None);
            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
            Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));

            var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
            Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));

            StringAssert.Contains(xml, "Mscrm.ShowOnGridAndQuickAction");
            StringAssert.Contains(xml, "StructuredEnableRule");
            StringAssert.Contains(xml, "StructuredDisplayRule");
            StringAssert.Contains(xml, "<EntityPrivilegeRule PrivilegeType=\"Write\" PrivilegeDepth=\"Basic\" EntityName=\"abiz_holiday\"");
        }

        [TestMethod]
        public void AddButton_InvalidStructuredRulePlacementOrOrRule_ReturnsFriendlyError()
        {
            var ops = new RibbonButtonOperations(new FakeValidation(), 1033);

            var (err1, _, _) = ops.ExecuteAddButton(EmptyDoc(), "account", ParseOp("""
            {
              "action": "add_button", "surface": "form", "label": "T1",
              "library": "abiz_/js/holiday.js", "function": "Abiz.run",
              "enable_rules": [{ "kind": "EntityPrivilegeRule", "privilege_type": "Read", "privilege_depth": "Basic" }]
            }
            """));
            StringAssert.Contains(err1, "Display-only");

            var (err2, _, _) = ops.ExecuteAddButton(EmptyDoc(), "account", ParseOp("""
            {
              "action": "add_button", "surface": "form", "label": "T2",
              "library": "abiz_/js/holiday.js", "function": "Abiz.run",
              "enable_library": "abiz_/js/enable.js", "enable_function": "Abiz.en",
              "display_rules": [{ "kind": "SelectionCountRule", "minimum": 1 }]
            }
            """));
            StringAssert.Contains(err2, "Enable-only");

            var (err3, _, _) = ops.ExecuteAddButton(EmptyDoc(), "account", ParseOp("""
            {
              "action": "add_button", "surface": "form", "label": "T3",
              "library": "abiz_/js/holiday.js", "function": "Abiz.run",
              "enable_rules": [{ "kind": "OrRule", "or": [{ "kind": "FormStateRule", "state": "Existing" }] }]
            }
            """));
            StringAssert.Contains(err3, "at least 2 alternatives");

            var (err4, _, _) = ops.ExecuteAddButton(EmptyDoc(), "account", ParseOp("""
            {
              "action": "add_button", "surface": "form", "label": "T4",
              "library": "abiz_/js/holiday.js", "function": "Abiz.run",
              "enable_rules": [{
                "kind": "OrRule",
                "or": [
                  { "kind": "FormStateRule", "state": "Existing" },
                  { "kind": "OrRule", "or": [{ "kind": "ValueRule", "field": "a", "value": "1" }, { "kind": "ValueRule", "field": "b", "value": "2" }] }
                ]
              }]
            }
            """));
            StringAssert.Contains(err4, "cannot be nested");

            var (err5, _, _) = ops.ExecuteAddButton(EmptyDoc(), "account", ParseOp("""
            {
              "action": "add_button", "surface": "main_grid", "label": "T5",
              "library": "abiz_/js/holiday.js", "function": "Abiz.run",
              "platform_enable_rules": ["Mscrm.DoesNotExist"]
            }
            """));
            StringAssert.Contains(err5, "Unknown platform_enable_rules");
        }

        [TestMethod]
        public void UpdateButton_ReplacesAndClearsStructuredAndPlatformRules()
        {
            var ops = new RibbonButtonOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            var (addErr, _, _) = ops.ExecuteAddButton(doc, "account", ParseOp("""
            {
              "action": "add_button", "surface": "sub_grid", "label": "Review",
              "library": "abiz_/js/holiday.js", "function": "Abiz.review",
              "platform_enable_rules": ["Mscrm.ShowOnGrid"],
              "enable_rules": [{ "kind": "SelectionCountRule", "minimum": 1 }]
            }
            """));
            Assert.IsNull(addErr);

            var (updErr, _, _) = ops.ExecuteUpdateButton(doc, "account", ParseOp("""
            {
              "action": "update_button",
              "button_id": "devkit.account.Review.SubGrid.Button",
              "platform_enable_rules": ["Mscrm.ShowOnQuickAction"],
              "enable_rules": [],
              "display_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
            }
            """));
            Assert.IsNull(updErr);

            var xml = doc.ToString(SaveOptions.None);
            Assert.IsFalse(xml.Contains("Mscrm.ShowOnGrid\""), "Old platform rule should be replaced.");
            StringAssert.Contains(xml, "Mscrm.ShowOnQuickAction");
            Assert.IsFalse(xml.Contains("StructuredEnableRule"), "Empty enable_rules array should clear StructuredEnableRule.");
            StringAssert.Contains(xml, "StructuredDisplayRule");
        }

        [TestMethod]
        public void MultiLcidTranslations_AddAndMergeUpdate_AndRejectInvalidLcid()
        {
            var ops = new RibbonButtonOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            var (addErr, _, _) = ops.ExecuteAddButton(doc, "abiz_holiday", ParseOp("""
            {
              "action": "add_button", "surface": "form", "label": "Approve",
              "translations": { "1033": "Approve", "1066": "Duyệt" },
              "tooltip_title_translations": { "1033": "Approve Record", "1066": "Duyệt bản ghi" },
              "library": "abiz_/js/holiday.js", "function": "Abiz.approve",
              "enable_library": "abiz_/js/enable.js", "enable_function": "Abiz.canApprove"
            }
            """));
            Assert.IsNull(addErr);

            // Merge French (1036) on update while keeping 1033 and 1066
            var (updErr, _, _) = ops.ExecuteUpdateButton(doc, "abiz_holiday", ParseOp("""
            {
              "action": "update_button",
              "button_id": "devkit.abiz_holiday.Approve.Form.Button",
              "translations": { "1036": "Approuver" }
            }
            """));
            Assert.IsNull(updErr);

            var labelLoc = doc.Root!.Element("LocLabels")!.Elements("LocLabel")
                .Single(l => (string?)l.Attribute("Id") == "devkit.abiz_holiday.Approve.Form.Button.LabelText");
            var titles = labelLoc.Element("Titles")!.Elements("Title").ToList();
            Assert.AreEqual(3, titles.Count);
            Assert.AreEqual("Approve", (string?)titles.Single(t => (string?)t.Attribute("languagecode") == "1033").Attribute("description"));
            Assert.AreEqual("Approuver", (string?)titles.Single(t => (string?)t.Attribute("languagecode") == "1036").Attribute("description"));
            Assert.AreEqual("Duyệt", (string?)titles.Single(t => (string?)t.Attribute("languagecode") == "1066").Attribute("description"));

            var (badErr, _, _) = ops.ExecuteAddButton(EmptyDoc(), "abiz_holiday", ParseOp("""
            {
              "action": "add_button", "surface": "form", "label": "Bad",
              "translations": { "en-US": "Bad" },
              "library": "abiz_/js/holiday.js", "function": "Abiz.approve",
              "enable_library": "abiz_/js/enable.js", "enable_function": "Abiz.canApprove"
            }
            """));
            StringAssert.Contains(badErr, "invalid LCID");
        }

        [TestMethod]
        public void UncustomiseButton_RemovesHideAndCustomActionsAndOrphanRules_PreservingSharedRules_IsIdempotent()
        {
            var ops = new RibbonButtonOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            // 1. Add custom button + another button sharing an EnableRule + HideCustomAction for OOB button
            Assert.IsNull(ops.ExecuteAddButton(doc, "account", ParseOp("""
            {
              "action": "add_button", "surface": "form", "label": "Solo",
              "library": "abiz_/js/holiday.js", "function": "Abiz.solo",
              "enable_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
            }
            """)).error);
            Assert.IsNull(ops.ExecuteHideButton(doc, "account", ParseOp("""
            { "action": "hide_button", "button_id": "Mscrm.Form.account.Delete" }
            """)).error);

            // Inject a shared EnableRule referenced by both Solo and KeepMe
            var soloCmd = doc.Root!.Element("CommandDefinitions")!.Elements("CommandDefinition").Single();
            soloCmd.Element("EnableRules")!.Add(new XElement("EnableRule", new XAttribute("Id", "devkit.Shared.Rule")));
            doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Add(
                new XElement("EnableRule", new XAttribute("Id", "devkit.Shared.Rule"), new XElement("FormStateRule", new XAttribute("State", "Existing"))));
            doc.Root!.Element("CustomActions")!.Add(new XElement("CustomAction",
                new XAttribute("Id", "devkit.KeepMe.CA"),
                new XElement("CommandUIDefinition", new XElement("Button", new XAttribute("Id", "devkit.KeepMe.Button"), new XAttribute("Command", "devkit.KeepMe.Cmd")))));
            doc.Root!.Element("CommandDefinitions")!.Add(new XElement("CommandDefinition",
                new XAttribute("Id", "devkit.KeepMe.Cmd"),
                new XElement("EnableRules", new XElement("EnableRule", new XAttribute("Id", "devkit.Shared.Rule")))));

            // Uncustomise OOB hide
            var (errHide, _, sumHide) = ops.ExecuteUncustomiseButton(doc, "account", ParseOp("""
            { "action": "uncustomise_button", "button_id": "Mscrm.Form.account.Delete" }
            """));
            Assert.IsNull(errHide);
            StringAssert.Contains(sumHide, "HideCustomAction=1");
            Assert.AreEqual(0, doc.Root!.Element("CustomActions")!.Elements("HideCustomAction").Count());

            // Uncustomise Solo button: removes its CustomAction, CommandDefinition, StructuredEnableRule, LocLabel, but preserves Shared.Rule
            var (errSolo, _, sumSolo) = ops.ExecuteUncustomiseButton(doc, "account", ParseOp("""
            { "action": "uncustomise_button", "button_id": "devkit.account.Solo.Form.Button" }
            """));
            Assert.IsNull(errSolo);
            StringAssert.Contains(sumSolo, "CustomAction=1, CommandDefinition=1, Rules=1, LocLabels=1");
            Assert.IsTrue(doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Elements("EnableRule")
                .Any(e => (string?)e.Attribute("Id") == "devkit.Shared.Rule"), "Shared rule must be preserved.");

            // Idempotent second call
            var (errIdem, _, sumIdem) = ops.ExecuteUncustomiseButton(doc, "account", ParseOp("""
            { "action": "uncustomise_button", "button_id": "devkit.account.Solo.Form.Button" }
            """));
            Assert.IsNull(errIdem);
            StringAssert.Contains(sumIdem, "already clean");
        }

        [TestMethod]
        public void AddAndUpdateSplitButton_SupportsStructuredRulesPlatformRulesAndMultiLcidTranslations()
        {
            var flyoutOps = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            var (addErr, _, _) = flyoutOps.ExecuteAddSplitButton(doc, "abiz_holiday", ParseOp("""
            {
              "action": "add_split_button",
              "surface": "sub_grid",
              "label": "Actions",
              "library": "abiz_/js/holiday.js",
              "function": "Abiz.Holiday.main",
              "translations": { "1033": "Actions", "1066": "Thao tác" },
              "tooltip_title_translations": { "1033": "Main Actions", "1066": "Thao tác chính" },
              "platform_enable_rules": ["Mscrm.ShowOnGridAndQuickAction"],
              "enable_rules": [{ "kind": "SelectionCountRule", "minimum": 1 }],
              "display_rules": [{ "kind": "EntityPrivilegeRule", "privilege_type": "Write", "privilege_depth": "Basic" }],
              "items": [
                {
                  "label": "Approve",
                  "library": "abiz_/js/holiday.js",
                  "function": "Abiz.Holiday.approve",
                  "translations": { "1033": "Approve", "1066": "Duyệt" },
                  "enable_rules": [{ "kind": "ValueRule", "field": "statecode", "value": "0" }]
                }
              ]
            }
            """));
            Assert.IsNull(addErr, addErr);

            var xml = doc.ToString(SaveOptions.None);
            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
            var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
            Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
            Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));

            var mainLbl = doc.Descendants("LocLabel").Single(l => (string?)l.Attribute("Id") == "devkit.abiz_holiday.Actions.SubGrid.SplitButton.LabelText");
            Assert.AreEqual("Thao tác", mainLbl.Descendants("Title").Single(t => (string?)t.Attribute("languagecode") == "1066").Attribute("description")?.Value);
            var itemLbl = doc.Descendants("LocLabel").Single(l => (string?)l.Attribute("Id") == "devkit.abiz_holiday.Actions.SubGrid.Approve.Button.LabelText");
            Assert.AreEqual("Duyệt", itemLbl.Descendants("Title").Single(t => (string?)t.Attribute("languagecode") == "1066").Attribute("description")?.Value);

            var mainCmd = doc.Descendants("CommandDefinition").Single(c => (string?)c.Attribute("Id") == "devkit.abiz_holiday.Actions.SubGrid.Command");
            Assert.IsTrue(mainCmd.Element("EnableRules")!.Elements("EnableRule").Any(e => (string?)e.Attribute("Id") == "Mscrm.ShowOnGridAndQuickAction"));
            Assert.IsTrue(mainCmd.Element("EnableRules")!.Elements("EnableRule").Any(e => (string?)e.Attribute("Id") == "devkit.abiz_holiday.Actions.SubGrid.StructuredEnableRule"));
            Assert.IsTrue(mainCmd.Element("DisplayRules")!.Elements("DisplayRule").Any(e => (string?)e.Attribute("Id") == "devkit.abiz_holiday.Actions.SubGrid.StructuredDisplayRule"));

            // Update split button: merge LCID 1036, clear main enable_rules, swap platform rule, and update item rules + translations
            var (updErr, _, _) = flyoutOps.ExecuteUpdateSplitButton(doc, "abiz_holiday", ParseOp("""
            {
              "action": "update_split_button",
              "split_button_id": "devkit.abiz_holiday.Actions.SubGrid.SplitButton",
              "translations": { "1036": "Actions FR" },
              "platform_enable_rules": ["Mscrm.ShowOnQuickAction"],
              "enable_rules": [],
              "items": [
                {
                  "item_label": "Approve",
                  "translations": { "1036": "Approuver" },
                  "enable_rules": []
                }
              ]
            }
            """));
            Assert.IsNull(updErr, updErr);

            mainLbl = doc.Descendants("LocLabel").Single(l => (string?)l.Attribute("Id") == "devkit.abiz_holiday.Actions.SubGrid.SplitButton.LabelText");
            itemLbl = doc.Descendants("LocLabel").Single(l => (string?)l.Attribute("Id") == "devkit.abiz_holiday.Actions.SubGrid.Approve.Button.LabelText");
            Assert.AreEqual(3, mainLbl.Descendants("Title").Count(), "Expected 1033, 1066, and merged 1036.");
            Assert.AreEqual(3, itemLbl.Descendants("Title").Count(), "Expected 1033, 1066, and merged 1036 on item.");
            Assert.IsFalse(mainCmd.Element("EnableRules")!.Elements("EnableRule").Any(e => (string?)e.Attribute("Id") == "devkit.abiz_holiday.Actions.SubGrid.StructuredEnableRule"));
            Assert.IsTrue(mainCmd.Element("EnableRules")!.Elements("EnableRule").Any(e => (string?)e.Attribute("Id") == "Mscrm.ShowOnQuickAction"));
            Assert.IsFalse(doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Elements("EnableRule")
                .Any(e => (string?)e.Attribute("Id") == "devkit.abiz_holiday.Actions.SubGrid.Approve.StructuredEnableRule"));
        }

        [TestMethod]
        public void AddAndUpdateFlyoutStatic_SupportsStructuredRulesPlatformRulesAndMultiLcidTranslations()
        {
            var flyoutOps = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            var (addErr, _, _) = flyoutOps.ExecuteAddFlyoutStatic(doc, "account", ParseOp("""
            {
              "action": "add_flyout_static",
              "surface": "form",
              "label": "More",
              "translations": { "1033": "More", "1066": "Thêm" },
              "display_rules": [{ "kind": "FormStateRule", "state": "Existing" }],
              "items": [
                {
                  "label": "Sync",
                  "library": "abiz_/js/holiday.js",
                  "function": "Abiz.sync",
                  "translations": { "1033": "Sync", "1066": "Đồng bộ" },
                  "enable_rules": [{ "kind": "RecordPrivilegeRule", "privilege_type": "Write" }]
                }
              ]
            }
            """));
            Assert.IsNull(addErr, addErr);

            var xml = doc.ToString(SaveOptions.None);
            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
            var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
            Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
            Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));

            var flyoutCmd = doc.Descendants("CommandDefinition").Single(c => (string?)c.Attribute("Id") == "devkit.account.More.Form.Command");
            Assert.IsTrue(flyoutCmd.Element("DisplayRules")!.Elements("DisplayRule").Any(e => (string?)e.Attribute("Id") == "devkit.account.More.Form.StructuredDisplayRule"));

            var (updErr, _, _) = flyoutOps.ExecuteUpdateFlyoutStatic(doc, "account", ParseOp("""
            {
              "action": "update_flyout_static",
              "flyout_id": "devkit.account.More.Form.FlyoutAnchor",
              "translations": { "1036": "Plus" },
              "display_rules": [],
              "items": [
                {
                  "item_label": "Sync",
                  "translations": { "1036": "Synchroniser" },
                  "enable_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
                }
              ]
            }
            """));
            Assert.IsNull(updErr, updErr);

            var flyoutLbl = doc.Descendants("LocLabel").Single(l => (string?)l.Attribute("Id") == "devkit.account.More.Form.FlyoutAnchor.LabelText");
            Assert.AreEqual(3, flyoutLbl.Descendants("Title").Count());
            Assert.IsFalse(flyoutCmd.Element("DisplayRules")!.Elements("DisplayRule").Any());
        }

        [TestMethod]
        public void FlyoutAndSplitButton_RejectsInvalidRuleContextAndUnknownPlatformRule()
        {
            var flyoutOps = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            var (err1, _, _) = flyoutOps.ExecuteAddSplitButton(doc, "account", ParseOp("""
            {
              "action": "add_split_button",
              "surface": "form",
              "label": "Bad",
              "library": "abiz_/js/holiday.js",
              "function": "Abiz.run",
              "enable_library": "abiz_/js/holiday.js",
              "enable_function": "Abiz.canRun",
              "items": [
                {
                  "label": "Item1",
                  "library": "abiz_/js/holiday.js",
                  "function": "Abiz.i1",
                  "enable_rules": [{ "kind": "EntityPrivilegeRule", "privilege_type": "Read", "privilege_depth": "Basic" }]
                }
              ]
            }
            """));
            Assert.IsNotNull(err1);
            StringAssert.Contains(err1, "Display-only");

            var (err2, _, _) = flyoutOps.ExecuteAddFlyoutStatic(doc, "account", ParseOp("""
            {
              "action": "add_flyout_static",
              "surface": "sub_grid",
              "label": "BadFlyout",
              "platform_enable_rules": ["Mscrm.UnknownRule"],
              "items": [
                {
                  "label": "Item1",
                  "library": "abiz_/js/holiday.js",
                  "function": "Abiz.i1",
                  "enable_library": "abiz_/js/holiday.js",
                  "enable_function": "Abiz.canI1"
                }
              ]
            }
            """));
            Assert.IsNotNull(err2);
            StringAssert.Contains(err2, "Unknown platform_enable_rules");
        }

        [TestMethod]
        public void UncustomiseButton_RemovesMisplacedDisplayRuleFromTabDisplayRules_AndPassesXsdValidation()
        {
            var ops = new RibbonButtonOperations(new FakeValidation(), 1033);
            var doc = XDocument.Parse("""
                <RibbonDiffXml>
                  <CustomActions>
                    <CustomAction Id="devkit.contact.UnionActions.Form.CustomAction" Location="Mscrm.Form.contact.MainTab.Save.Controls._children" Sequence="85">
                      <CommandUIDefinition>
                        <FlyoutAnchor Id="devkit.contact.UnionActions.Form.FlyoutAnchor" Command="devkit.contact.UnionActions.Form.Command" LabelText="$LocLabels:devkit.contact.UnionActions.Form.FlyoutAnchor.LabelText" Sequence="85" TemplateAlias="isv" />
                      </CommandUIDefinition>
                    </CustomAction>
                  </CustomActions>
                  <Templates>
                    <RibbonTemplates Id="Mscrm.Templates" />
                  </Templates>
                  <CommandDefinitions>
                    <CommandDefinition Id="devkit.contact.UnionActions.Form.Command">
                      <EnableRules />
                      <DisplayRules>
                        <DisplayRule Id="devkit.contact.UnionActions.Form.StructuredDisplayRule" />
                      </DisplayRules>
                      <Actions />
                    </CommandDefinition>
                  </CommandDefinitions>
                  <RuleDefinitions>
                    <TabDisplayRules>
                      <DisplayRule Id="devkit.contact.UnionActions.Form.StructuredDisplayRule">
                        <FormStateRule State="Create" InvertResult="true" />
                      </DisplayRule>
                    </TabDisplayRules>
                    <DisplayRules />
                    <EnableRules />
                  </RuleDefinitions>
                  <LocLabels>
                    <LocLabel Id="devkit.contact.UnionActions.Form.FlyoutAnchor.LabelText">
                      <Titles>
                        <Title description="Union Actions" languagecode="1033" />
                      </Titles>
                    </LocLabel>
                  </LocLabels>
                </RibbonDiffXml>
                """);

            var (error, hint, summary) = ops.ExecuteUncustomiseButton(doc, "contact", ParseOp("""
            {
              "action": "uncustomise_button",
              "button_id": "devkit.contact.UnionActions.Form.FlyoutAnchor"
            }
            """));
            Assert.IsNull(error, hint);
            StringAssert.Contains(summary, "CustomAction=1");
            StringAssert.Contains(summary, "CommandDefinition=1");
            StringAssert.Contains(summary, "Rules=1");

            Assert.AreEqual(0, doc.Root!.Element("RuleDefinitions")!.Element("TabDisplayRules")!.Elements("DisplayRule").Count());
            Assert.AreEqual(0, doc.Root!.Element("RuleDefinitions")!.Element("DisplayRules")!.Elements("DisplayRule").Count());

            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(doc.ToString(SaveOptions.None));
            Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        }

        [TestMethod]
        public void NormalizeRuleDefinitions_MovesMisplacedDisplayRuleFromTabDisplayRulesToDisplayRules_DeduplicatingById()
        {
            var doc = XDocument.Parse("""
                <RibbonDiffXml>
                  <CustomActions />
                  <Templates>
                    <RibbonTemplates Id="Mscrm.Templates" />
                  </Templates>
                  <CommandDefinitions />
                  <RuleDefinitions>
                    <TabDisplayRules>
                      <TabDisplayRule TabCommand="Mscrm.CustomTab">
                        <EntityRule EntityName="contact" />
                      </TabDisplayRule>
                      <DisplayRule Id="devkit.contact.UnionActions.Form.StructuredDisplayRule">
                        <FormStateRule State="Create" InvertResult="true" />
                      </DisplayRule>
                      <DisplayRule Id="devkit.contact.Existing.DisplayRule">
                        <FormStateRule State="Existing" />
                      </DisplayRule>
                    </TabDisplayRules>
                    <DisplayRules>
                      <DisplayRule Id="devkit.contact.Existing.DisplayRule">
                        <FormStateRule State="Existing" />
                      </DisplayRule>
                    </DisplayRules>
                    <EnableRules />
                  </RuleDefinitions>
                  <LocLabels />
                </RibbonDiffXml>
                """);

            RibbonXmlHelpers.NormalizeRuleDefinitions(doc);

            var ruleDefs = doc.Root!.Element("RuleDefinitions")!;
            var tabDisplayRules = ruleDefs.Element("TabDisplayRules")!;
            var displayRules = ruleDefs.Element("DisplayRules")!;

            Assert.AreEqual(1, tabDisplayRules.Elements("TabDisplayRule").Count());
            Assert.AreEqual(0, tabDisplayRules.Elements("DisplayRule").Count());
            Assert.AreEqual(2, displayRules.Elements("DisplayRule").Count());
            Assert.IsTrue(displayRules.Elements("DisplayRule").Any(e => (string?)e.Attribute("Id") == "devkit.contact.UnionActions.Form.StructuredDisplayRule"));

            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(doc.ToString(SaveOptions.None));
            Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        }

        [TestMethod]
        public void RibbonLayerReader_TryReadUnmanagedRibbonLayer_RoutesDisplayRuleWithRuleType2ToDisplayRules()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe)
                {
                    if (qe.EntityName is "ribbondiff" or "ribboncommand")
                        return new EntityCollection();
                    if (qe.EntityName == "ribbonrule")
                    {
                        var displayRule = new Entity("ribbonrule", Guid.NewGuid())
                        {
                            ["ruleid"] = "devkit.contact.UnionActions.Form.StructuredDisplayRule",
                            ["ruletype"] = new OptionSetValue(2),
                            ["ruledefinition"] = """<DisplayRule Id="devkit.contact.UnionActions.Form.StructuredDisplayRule"><FormStateRule State="Create" InvertResult="true" /></DisplayRule>"""
                        };
                        var enableRule = new Entity("ribbonrule", Guid.NewGuid())
                        {
                            ["ruleid"] = "devkit.contact.UnionActions.Form.EnableRule",
                            ["ruletype"] = new OptionSetValue(1),
                            ["ruledefinition"] = """<EnableRule Id="devkit.contact.UnionActions.Form.EnableRule"><FormStateRule State="Existing" /></EnableRule>"""
                        };
                        var tabDisplayRule = new Entity("ribbonrule", Guid.NewGuid())
                        {
                            ["ruleid"] = "Mscrm.CustomTab",
                            ["ruletype"] = new OptionSetValue(3),
                            ["ruledefinition"] = """<TabDisplayRule TabCommand="Mscrm.CustomTab"><EntityRule EntityName="contact" /></TabDisplayRule>"""
                        };
                        return new EntityCollection(new List<Entity> { displayRule, enableRule, tabDisplayRule });
                    }
                }
                return new EntityCollection();
            };

            var (succeeded, xml) = RibbonLayerReader.TryReadUnmanagedRibbonLayer(fake.Client, "contact");
            Assert.IsTrue(succeeded);
            Assert.IsFalse(string.IsNullOrWhiteSpace(xml));

            var doc = XDocument.Parse(xml!);
            var ruleDefs = doc.Root!.Element("RuleDefinitions")!;
            Assert.AreEqual(0, ruleDefs.Element("TabDisplayRules")!.Elements("DisplayRule").Count());
            Assert.AreEqual(1, ruleDefs.Element("TabDisplayRules")!.Elements("TabDisplayRule").Count());
            Assert.AreEqual(1, ruleDefs.Element("DisplayRules")!.Elements("DisplayRule").Count());
            Assert.AreEqual("devkit.contact.UnionActions.Form.StructuredDisplayRule",
                (string?)ruleDefs.Element("DisplayRules")!.Elements("DisplayRule").Single().Attribute("Id"));
            Assert.AreEqual(1, ruleDefs.Element("EnableRules")!.Elements("EnableRule").Count());

            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml!);
            Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        }
    }
}
