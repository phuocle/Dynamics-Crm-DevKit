#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRibbon;

[TestClass]
public sealed class ManageRibbonOperationsTests_P2StructureAndRules
{
    private sealed class FakeRibbonValidation : IRibbonValidation
    {
        public HashSet<string> ValidWebResources { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            "abiz_/js/main.js",
            "abiz_/js/enable.js",
            "abiz_/pages/dialog.html"
        };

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

    // ── L338.1: Tab, Group, Scaling, MaxSize ────────────────────────────

    [TestMethod]
    public void L338_1_AddTab_WithGroupsAndScaling_RoundTripsAndPassesXsdAndSemantics()
    {
        var structOps = new RibbonStructureOperations(new FakeRibbonValidation(), 1033);
        var doc = EmptyDoc();

        // 1. Add Tab T1 with custom GroupTemplate, Group G1, MaxSize + ordered Scales
        var (addTabErr, addTabHint, addTabSummary) = structOps.ExecuteAddTab(doc, "account", ParseOp("""
        {
          "action": "add_tab",
          "surface": "form",
          "tab_id": "devkit.account.T1",
          "title": "Custom Tab 1",
          "sequence": 500,
          "command": "devkit.account.T1.Command",
          "group_templates": [
            { "id": "devkit.Templates.Custom2", "layouts": ["LargeMedium", "Medium", "Small"] }
          ],
          "groups": [
            { "group_id": "devkit.account.T1.G1", "title": "Group 1", "sequence": 10, "template": "devkit.Templates.Custom2" }
          ],
          "scaling": {
            "max_sizes": [
              { "id": "devkit.account.T1.G1.MaxSize", "group_id": "devkit.account.T1.G1", "size": "LargeMedium", "sequence": 10 }
            ],
            "scales": [
              { "id": "devkit.account.T1.G1.Scale2", "group_id": "devkit.account.T1.G1", "size": "Popup", "sequence": 20, "popup_size": "Medium" },
              { "id": "devkit.account.T1.G1.Scale1", "group_id": "devkit.account.T1.G1", "size": "Medium", "sequence": 10 }
            ]
          }
        }
        """));
        Assert.IsNull(addTabErr, addTabHint);
        StringAssert.Contains(addTabSummary, "devkit.account.T1");

        var xml1 = doc.ToString(SaveOptions.None);
        var (xsd1, _) = RibbonValidation.ValidateRibbonXml(xml1);
        var (sem1, _) = RibbonValidation.ValidateRibbonSemantics(xml1);
        Assert.AreEqual(0, xsd1.Count, string.Join("\n", xsd1));
        Assert.AreEqual(0, sem1.Count, string.Join("\n", sem1));

        // Scales must be sorted by Sequence (10 then 20) and appear after MaxSize
        var scalingChildren = doc.Descendants("Scaling").Single().Elements().ToList();
        Assert.AreEqual("MaxSize", scalingChildren[0].Name.LocalName);
        Assert.AreEqual("Scale", scalingChildren[1].Name.LocalName);
        Assert.AreEqual("10", (string?)scalingChildren[1].Attribute("Sequence"));
        Assert.AreEqual("Scale", scalingChildren[2].Name.LocalName);
        Assert.AreEqual("20", (string?)scalingChildren[2].Attribute("Sequence"));

        // 2. Add Group G2 into T1 and update scaling to include both G1 and G2
        var (addGrpErr, addGrpHint, _) = structOps.ExecuteAddGroup(doc, "account", ParseOp("""
        {
          "action": "add_group",
          "tab_id": "devkit.account.T1",
          "group_id": "devkit.account.T1.G2",
          "title": "Group 2",
          "sequence": 20,
          "template": "devkit.Templates.Custom2"
        }
        """));
        Assert.IsNull(addGrpErr, addGrpHint);

        var (scaleErr, scaleHint, _) = structOps.ExecuteSetScaling(doc, "account", ParseOp("""
        {
          "action": "set_scaling",
          "tab_id": "devkit.account.T1",
          "max_sizes": [
            { "group_id": "devkit.account.T1.G1", "size": "LargeMedium", "sequence": 10 },
            { "group_id": "devkit.account.T1.G2", "size": "Medium", "sequence": 20 }
          ],
          "scales": [
            { "group_id": "devkit.account.T1.G1", "size": "Small", "sequence": 10 },
            { "group_id": "devkit.account.T1.G2", "size": "Popup", "sequence": 20 }
          ]
        }
        """));
        Assert.IsNull(scaleErr, scaleHint);

        // 3. Update tab and group metadata
        var (updTabErr, _, _) = structOps.ExecuteUpdateTab(doc, "account", ParseOp("""
        { "action": "update_tab", "tab_id": "devkit.account.T1", "title": "Updated Tab 1", "sequence": 550 }
        """));
        Assert.IsNull(updTabErr);

        var (updGrpErr, _, _) = structOps.ExecuteUpdateGroup(doc, "account", ParseOp("""
        { "action": "update_group", "group_id": "devkit.account.T1.G2", "title": "Updated Group 2" }
        """));
        Assert.IsNull(updGrpErr);

        var xml2 = doc.ToString(SaveOptions.None);
        var (xsd2, _) = RibbonValidation.ValidateRibbonXml(xml2);
        var (sem2, _) = RibbonValidation.ValidateRibbonSemantics(xml2);
        Assert.AreEqual(0, xsd2.Count, string.Join("\n", xsd2));
        Assert.AreEqual(0, sem2.Count, string.Join("\n", sem2));

        // 4. Removing G2 without cascade_scaling is blocked because MaxSize/Scale still reference G2
        var (blockedRemErr, _, _) = structOps.ExecuteRemoveGroup(doc, "account", ParseOp("""
        { "action": "remove_group", "group_id": "devkit.account.T1.G2" }
        """));
        Assert.IsNotNull(blockedRemErr);
        StringAssert.Contains(blockedRemErr, "still referenced");

        // 5. Removing G2 with cascade_scaling=true removes group and its scaling entries cleanly
        var (remGrpErr, _, _) = structOps.ExecuteRemoveGroup(doc, "account", ParseOp("""
        { "action": "remove_group", "group_id": "devkit.account.T1.G2", "cascade_scaling": true }
        """));
        Assert.IsNull(remGrpErr);
        Assert.AreEqual(1, doc.Descendants("Group").Count());

        // 6. Remove Tab T1 (and verify idempotency)
        var (remTabErr, _, _) = structOps.ExecuteRemoveTab(doc, "account", ParseOp("""
        { "action": "remove_tab", "tab_id": "devkit.account.T1" }
        """));
        Assert.IsNull(remTabErr);
        Assert.AreEqual(0, doc.Descendants("Tab").Count());

        var (remTabAgainErr, _, remTabAgainSum) = structOps.ExecuteRemoveTab(doc, "account", ParseOp("""
        { "action": "remove_tab", "tab_id": "devkit.account.T1" }
        """));
        Assert.IsNull(remTabAgainErr);
        StringAssert.Contains(remTabAgainSum, "already clean");
    }

    [TestMethod]
    public void L338_1_SetScaling_MaxSizeReferencesMissingGroupG2_ReportsG2AndDoesNotMutateXml()
    {
        var structOps = new RibbonStructureOperations(new FakeRibbonValidation(), 1033);
        var doc = EmptyDoc();

        // Setup: tab=T1, group=G1
        var (addErr, addHint, _) = structOps.ExecuteAddTab(doc, "account", ParseOp("""
        {
          "action": "add_tab",
          "surface": "form",
          "tab_id": "T1",
          "title": "Tab 1",
          "groups": [
            { "group_id": "G1", "title": "Group 1" }
          ],
          "scaling": {
            "max_sizes": [
              { "id": "T1.G1.MaxSize", "group_id": "G1", "size": "LargeMedium" }
            ]
          }
        }
        """));
        Assert.IsNull(addErr, addHint);
        var xmlBefore = doc.ToString(SaveOptions.DisableFormatting);

        // Act: MaxSize references G2 which does not exist
        var (err, _, _) = structOps.ExecuteSetScaling(doc, "account", ParseOp("""
        {
          "action": "set_scaling",
          "tab_id": "T1",
          "max_sizes": [
            { "id": "T1.G1.MaxSize", "group_id": "G1", "size": "LargeMedium" },
            { "id": "T1.G2.MaxSize", "group_id": "G2", "size": "LargeMedium" }
          ]
        }
        """));

        // Assert: error points specifically to G2 and source XML is completely untouched
        Assert.IsNotNull(err);
        StringAssert.Contains(err, "G2");
        Assert.AreEqual(xmlBefore, doc.ToString(SaveOptions.DisableFormatting), "Failed set_scaling must not mutate source XML.");

        // Also verify add_tab with missing G2 fails naming G2 and does not mutate doc
        var doc2 = EmptyDoc();
        var xmlBefore2 = doc2.ToString(SaveOptions.DisableFormatting);
        var (err2, _, _) = structOps.ExecuteAddTab(doc2, "account", ParseOp("""
        {
          "action": "add_tab",
          "surface": "form",
          "tab_id": "T1",
          "title": "Tab 1",
          "groups": [{ "group_id": "G1", "title": "Group 1" }],
          "scaling": { "max_sizes": [{ "group_id": "G2", "size": "LargeMedium" }] }
        }
        """));
        Assert.IsNotNull(err2);
        StringAssert.Contains(err2, "G2");
        Assert.AreEqual(xmlBefore2, doc2.ToString(SaveOptions.DisableFormatting));

        // Also verify ValidateRibbonSemantics catches missing GroupId G2 in raw XML
        const string invalidRawXml = """
            <RibbonDiffXml>
              <CustomActions>
                <CustomAction Id="T1.CA" Location="Mscrm.Form.account.Tabs._children" Sequence="100">
                  <CommandUIDefinition>
                    <Tab Id="T1" Title="T1">
                      <Scaling Id="T1.Scaling">
                        <MaxSize Id="T1.G2.MaxSize" GroupId="G2" Size="LargeMedium" Sequence="10" />
                      </Scaling>
                      <Groups Id="T1.Groups">
                        <Group Id="G1" Title="G1" Template="Mscrm.Templates.Flexible2">
                          <Controls Id="G1.Controls" />
                        </Group>
                      </Groups>
                    </Tab>
                  </CommandUIDefinition>
                </CustomAction>
              </CustomActions>
            </RibbonDiffXml>
            """;
        var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(invalidRawXml);
        Assert.IsTrue(semErrors.Any(e => e.Contains("G2") && e.Contains("T1")), string.Join("\n", semErrors));
    }

    [TestMethod]
    public void L338_1_ScalingValidation_RejectsInvalidTemplateSize_DuplicateIds_AndDuplicateScaleSequence()
    {
        var structOps = new RibbonStructureOperations(new FakeRibbonValidation(), 1033);
        var doc = EmptyDoc();

        // 1. Invalid Size not in GroupTemplate layouts
        var (badSizeErr, _, _) = structOps.ExecuteAddTab(doc, "account", ParseOp("""
        {
          "action": "add_tab",
          "surface": "form",
          "tab_id": "T1",
          "title": "Tab 1",
          "group_templates": [{ "id": "Custom.Tmpl", "layouts": ["Large", "Medium"] }],
          "groups": [{ "group_id": "G1", "title": "Group 1", "template": "Custom.Tmpl" }],
          "scaling": { "max_sizes": [{ "group_id": "G1", "size": "NonExistentLayout" }] }
        }
        """));
        Assert.IsNotNull(badSizeErr);
        StringAssert.Contains(badSizeErr, "NonExistentLayout");
        Assert.AreEqual(0, doc.Descendants("Tab").Count(), "XML must remain unchanged on layout size error.");

        // 2. Duplicate Scale Sequence
        var (dupSeqErr, _, _) = structOps.ExecuteAddTab(doc, "account", ParseOp("""
        {
          "action": "add_tab",
          "surface": "form",
          "tab_id": "T1",
          "title": "Tab 1",
          "groups": [{ "group_id": "G1", "title": "Group 1" }],
          "scaling": {
            "scales": [
              { "id": "S1", "group_id": "G1", "size": "Medium", "sequence": 10 },
              { "id": "S2", "group_id": "G1", "size": "Popup", "sequence": 10 }
            ]
          }
        }
        """));
        Assert.IsNotNull(dupSeqErr);
        StringAssert.Contains(dupSeqErr, "duplicate Scale Sequence 10");

        // 3. Duplicate MaxSize/Scale Id
        var (dupIdErr, _, _) = structOps.ExecuteAddTab(doc, "account", ParseOp("""
        {
          "action": "add_tab",
          "surface": "form",
          "tab_id": "T1",
          "title": "Tab 1",
          "groups": [{ "group_id": "G1", "title": "Group 1" }],
          "scaling": {
            "max_sizes": [{ "id": "DUP.ID", "group_id": "G1", "size": "LargeMedium" }],
            "scales": [{ "id": "DUP.ID", "group_id": "G1", "size": "Popup", "sequence": 10 }]
          }
        }
        """));
        Assert.IsNotNull(dupIdErr);
        StringAssert.Contains(dupIdErr, "duplicate scaling Id 'DUP.ID'");
    }

    // ── L338.2: TabDisplayRules and Action <Url> ────────────────────────

    [TestMethod]
    public void L338_2_TabDisplayRules_DistinguishesEntityVsGlobalScope_AndPassesXsd()
    {
        var structOps = new RibbonStructureOperations(new FakeRibbonValidation(), 1033);

        // Entity scope: EntityRule succeeds, PageRule is rejected
        var entityDoc = EmptyDoc();
        var (entOkErr, entOkHint, _) = structOps.ExecuteSetTabDisplayRule(entityDoc, "account", ParseOp("""
        {
          "action": "set_tab_display_rule",
          "tab_command": "devkit.account.T1.Command",
          "rules": [
            { "kind": "EntityRule", "entity_name": "account", "applies_to": "PrimaryEntity", "context": "Form" }
          ]
        }
        """));
        Assert.IsNull(entOkErr, entOkHint);

        var entityXml = entityDoc.ToString(SaveOptions.None);
        var (entXsd, _) = RibbonValidation.ValidateRibbonXml(entityXml);
        var (entSem, _) = RibbonValidation.ValidateRibbonSemantics(entityXml, null, isApplicationRibbon: false);
        Assert.AreEqual(0, entXsd.Count, string.Join("\n", entXsd));
        Assert.AreEqual(0, entSem.Count, string.Join("\n", entSem));

        var beforeFail = entityDoc.ToString(SaveOptions.DisableFormatting);
        var (entPageErr, _, _) = structOps.ExecuteSetTabDisplayRule(entityDoc, "account", ParseOp("""
        {
          "action": "set_tab_display_rule",
          "tab_command": "devkit.account.T2.Command",
          "rules": [
            { "kind": "PageRule", "address": "/userdefined/edit.aspx" }
          ]
        }
        """));
        Assert.IsNotNull(entPageErr);
        StringAssert.Contains(entPageErr, "PageRule is not allowed in entity TabDisplayRules");
        Assert.AreEqual(beforeFail, entityDoc.ToString(SaveOptions.DisableFormatting));

        // Global ApplicationRibbon scope: both EntityRule and PageRule succeed
        var globalDoc = EmptyDoc();
        var (globErr, globHint, _) = structOps.ExecuteSetTabDisplayRule(globalDoc, RibbonXmlHelpers.ApplicationRibbonTarget, ParseOp("""
        {
          "action": "set_tab_display_rule",
          "tab_command": "devkit.App.GlobalTab.Command",
          "rules": [
            { "kind": "EntityRule", "applies_to": "PrimaryEntity", "context": "HomePageGrid" },
            { "kind": "PageRule", "address": "/_root/homepage.aspx" }
          ]
        }
        """));
        Assert.IsNull(globErr, globHint);

        var globalXml = globalDoc.ToString(SaveOptions.None);
        var (globXsd, _) = RibbonValidation.ValidateRibbonXml(globalXml);
        var (globSem, _) = RibbonValidation.ValidateRibbonSemantics(globalXml, null, isApplicationRibbon: true);
        Assert.AreEqual(0, globXsd.Count, string.Join("\n", globXsd));
        Assert.AreEqual(0, globSem.Count, string.Join("\n", globSem));

        // PreserveMissingRibbonDiffElements preserves TabDisplayRule keyed by TabCommand
        var patchDoc = EmptyDoc();
        RibbonXmlHelpers.PreserveMissingRibbonDiffElements(patchDoc, globalDoc);
        Assert.AreEqual(1, patchDoc.Root!.Element("RuleDefinitions")!.Element("TabDisplayRules")!.Elements("TabDisplayRule").Count());

        // Remove TabDisplayRule is idempotent
        var (remErr, _, _) = structOps.ExecuteRemoveTabDisplayRule(globalDoc, RibbonXmlHelpers.ApplicationRibbonTarget, ParseOp("""
        { "action": "remove_tab_display_rule", "tab_command": "devkit.App.GlobalTab.Command" }
        """));
        Assert.IsNull(remErr);
        Assert.AreEqual(0, globalDoc.Descendants("TabDisplayRule").Count());
    }

    [TestMethod]
    public void L338_2_UrlAction_AddAndUpdateButton_PreservesExistingActions_AndRejectsDangerousSchemes()
    {
        var btnOps = new RibbonButtonOperations(new FakeRibbonValidation(), 1033);
        var doc = EmptyDoc();

        // 1. Add button with <Url> action + named parameters
        var (addUrlErr, addUrlHint, addUrlSum) = btnOps.ExecuteAddButton(doc, "account", ParseOp("""
        {
          "action": "add_button",
          "surface": "form",
          "label": "Open Portal",
          "url": {
            "address": "https://portal.contoso.com/accounts",
            "pass_params": true,
            "win_mode": 1,
            "win_params": "width=900,height=600",
            "parameters": [
              { "name": "recordId", "crm": "FirstPrimaryItemId" },
              { "name": "mode", "string": "readonly" },
              { "name": "version", "int": 2 }
            ]
          }
        }
        """));
        Assert.IsNull(addUrlErr, addUrlHint);
        StringAssert.Contains(addUrlSum, "url(https://portal.contoso.com/accounts)");

        var xml1 = doc.ToString(SaveOptions.None);
        var (xsd1, _) = RibbonValidation.ValidateRibbonXml(xml1);
        var (sem1, _) = RibbonValidation.ValidateRibbonSemantics(xml1);
        Assert.AreEqual(0, xsd1.Count, string.Join("\n", xsd1));
        Assert.AreEqual(0, sem1.Count, string.Join("\n", sem1));

        // 2. Add JS button then update_button with url -> preserves existing <JavaScriptFunction>
        var (addJsErr, addJsHint, _) = btnOps.ExecuteAddButton(doc, "account", ParseOp("""
        {
          "action": "add_button",
          "surface": "form",
          "label": "Hybrid Action",
          "library": "abiz_/js/main.js",
          "function": "Abiz.onClick",
          "enable_library": "abiz_/js/enable.js",
          "enable_function": "Abiz.canClick"
        }
        """));
        Assert.IsNull(addJsErr, addJsHint);

        var (updUrlErr, updUrlHint, _) = btnOps.ExecuteUpdateButton(doc, "account", ParseOp("""
        {
          "action": "update_button",
          "button_id": "devkit.account.HybridAction.Form.Button",
          "url": {
            "address": "$webresource:abiz_/pages/dialog.html",
            "win_mode": 2
          }
        }
        """));
        Assert.IsNull(updUrlErr, updUrlHint);

        var hybridCmd = doc.Descendants("CommandDefinition")
            .Single(c => (string?)c.Attribute("Id") == "devkit.account.HybridAction.Form.Command");
        Assert.IsNotNull(hybridCmd.Element("Actions")!.Element("JavaScriptFunction"), "Existing JavaScriptFunction must be preserved.");
        Assert.AreEqual("$webresource:abiz_/pages/dialog.html", (string?)hybridCmd.Element("Actions")!.Element("Url")!.Attribute("Address"));

        // 3. Reject dangerous schemes without mutating XML
        var snapshot = doc.ToString(SaveOptions.DisableFormatting);
        foreach (var dangerousUrl in new[]
        {
            "javascript:alert(1)",
            "  JaVaScRiPt:alert(document.cookie)",
            "vbscript:msgbox(1)",
            "data:text/html,<script>alert(1)</script>",
            "file:///C:/Windows/win.ini"
        })
        {
            var (badErr, _, _) = btnOps.ExecuteUpdateButton(doc, "account", ParseOp($$"""
            {
              "action": "update_button",
              "button_id": "devkit.account.OpenPortal.Form.Button",
              "label": "Should Not Change",
              "url": { "address": "{{dangerousUrl}}" }
            }
            """));
            Assert.IsNotNull(badErr, $"Expected dangerous URL '{dangerousUrl}' to be rejected.");
            StringAssert.Contains(badErr, "disallowed URL scheme");
        }
        Assert.AreEqual(snapshot, doc.ToString(SaveOptions.DisableFormatting), "Failed URL validation must not mutate XML.");
    }

    // ── L338.3: OrRule Nesting & Legacy 1-Branch Preservation ───────────

    [TestMethod]
    public void L338_3_OrRule_FlatMultiBranch_PassesXsdAndSemantics_AndNestedOrRuleReportsExactPath()
    {
        var btnOps = new RibbonButtonOperations(new FakeRibbonValidation(), 1033);
        var doc = EmptyDoc();

        // 1. Flat 3-branch OrRule passes XSD and semantics
        var (okErr, okHint, _) = btnOps.ExecuteAddButton(doc, "account", ParseOp("""
        {
          "action": "add_button",
          "surface": "form",
          "label": "Flat Or",
          "library": "abiz_/js/main.js",
          "function": "Abiz.run",
          "enable_rules": [
            {
              "kind": "OrRule",
              "or": [
                { "kind": "FormStateRule", "state": "Existing" },
                { "kind": "CrmClientTypeRule", "type": "Web" },
                [
                  { "kind": "PageRule", "address": "/userdefined/edit.aspx" },
                  { "kind": "ValueRule", "field": "statecode", "value": "0" }
                ]
              ]
            }
          ]
        }
        """));
        Assert.IsNull(okErr, okHint);
        var xml = doc.ToString(SaveOptions.None);
        var (xsd, _) = RibbonValidation.ValidateRibbonXml(xml);
        var (sem, _) = RibbonValidation.ValidateRibbonSemantics(xml);
        Assert.AreEqual(0, xsd.Count, string.Join("\n", xsd));
        Assert.AreEqual(0, sem.Count, string.Join("\n", sem));

        // 2. Nested OrRule rejected in builder with exact JSON violation path
        var beforeNested = doc.ToString(SaveOptions.DisableFormatting);
        var (nestedErr, _, _) = btnOps.ExecuteAddButton(doc, "account", ParseOp("""
        {
          "action": "add_button",
          "surface": "form",
          "label": "Nested Or",
          "library": "abiz_/js/main.js",
          "function": "Abiz.run",
          "enable_rules": [
            {
              "kind": "OrRule",
              "or": [
                { "kind": "FormStateRule", "state": "Existing" },
                {
                  "kind": "OrRule",
                  "or": [
                    { "kind": "ValueRule", "field": "a", "value": "1" },
                    { "kind": "ValueRule", "field": "b", "value": "2" }
                  ]
                }
              ]
            }
          ]
        }
        """));
        Assert.IsNotNull(nestedErr);
        StringAssert.Contains(nestedErr, "enable_rules[0].or[1]");
        StringAssert.Contains(nestedErr, "cannot be nested");
        Assert.AreEqual(beforeNested, doc.ToString(SaveOptions.DisableFormatting));

        // 3. Nested OrRule rejected in ValidateRibbonSemantics with exact XML violation path
        const string nestedXml = """
            <RibbonDiffXml>
              <RuleDefinitions>
                <TabDisplayRules />
                <DisplayRules />
                <EnableRules>
                  <EnableRule Id="Rule.Nested">
                    <OrRule>
                      <Or><FormStateRule State="Existing" /></Or>
                      <Or>
                        <OrRule>
                          <Or><ValueRule Field="a" Value="1" /></Or>
                          <Or><ValueRule Field="b" Value="2" /></Or>
                        </OrRule>
                      </Or>
                    </OrRule>
                  </EnableRule>
                </EnableRules>
              </RuleDefinitions>
            </RibbonDiffXml>
            """;
        var (nestedSemErrors, _) = RibbonValidation.ValidateRibbonSemantics(nestedXml);
        Assert.IsTrue(
            nestedSemErrors.Any(e => e.Contains("EnableRule[@Id='Rule.Nested']/OrRule[0]/Or[1]/OrRule[0]") && e.Contains("cannot contain another OrRule")),
            string.Join("\n", nestedSemErrors));
    }

    [TestMethod]
    public void L338_3_OrRule_LegacySingleBranch_PreservedUntouchedWhenUnmodified_WhileNewSingleBranchRejected()
    {
        // Live DEVKITV4 evidence: existing XML can contain a 1-branch OrRule
        const string existingWithLegacySingleOr = """
            <RibbonDiffXml>
              <CustomActions />
              <Templates>
                <RibbonTemplates Id="Mscrm.Templates" />
              </Templates>
              <CommandDefinitions />
              <RuleDefinitions>
                <TabDisplayRules />
                <DisplayRules />
                <EnableRules>
                  <EnableRule Id="Mscrm.Legacy.SingleBranchOr">
                    <OrRule>
                      <Or>
                        <ValueRule Field="statecode" Value="0" />
                      </Or>
                    </OrRule>
                  </EnableRule>
                </EnableRules>
              </RuleDefinitions>
              <LocLabels />
            </RibbonDiffXml>
            """;

        var doc = XDocument.Parse(existingWithLegacySingleOr);
        var legacyKeys = RibbonValidation.CollectLegacySingleBranchOrRuleKeys(doc);
        var legacySnapshots = RibbonValidation.SnapshotRuleElementsByKey(doc, legacyKeys);
        Assert.IsTrue(legacyKeys.Contains("EnableRule:Mscrm.Legacy.SingleBranchOr"));

        // Perform an unrelated operation (add a button)
        var btnOps = new RibbonButtonOperations(new FakeRibbonValidation(), 1033);
        var (addErr, addHint, _) = btnOps.ExecuteAddButton(doc, "account", ParseOp("""
        {
          "action": "add_button",
          "surface": "form",
          "label": "Safe Button",
          "library": "abiz_/js/main.js",
          "function": "Abiz.run",
          "enable_rules": [{ "kind": "FormStateRule", "state": "Existing" }]
        }
        """));
        Assert.IsNull(addErr, addHint);

        // Legacy 1-branch OrRule node is preserved verbatim (not rewritten)
        var preservedRule = doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Elements("EnableRule")
            .Single(e => (string?)e.Attribute("Id") == "Mscrm.Legacy.SingleBranchOr");
        Assert.AreEqual(1, preservedRule.Element("OrRule")!.Elements("Or").Count());

        var unchangedLegacyKeys = RibbonValidation.FilterUnchangedLegacyRuleKeys(doc, legacySnapshots);
        var xml = doc.ToString(SaveOptions.None);

        var (xsdErrors, xsdWarnings) = RibbonValidation.ValidateRibbonXml(xml, unchangedLegacyKeys);
        var (semErrors, semWarnings) = RibbonValidation.ValidateRibbonSemantics(xml, unchangedLegacyKeys, isApplicationRibbon: false);
        Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));
        Assert.IsTrue(semWarnings.Any(w => w.Contains("Mscrm.Legacy.SingleBranchOr") && w.Contains("preserved legacy")));
        Assert.IsTrue(xsdWarnings.Any(w => w.Contains("preserved legacy")));

        // Meanwhile, creating a NEW 1-branch OrRule is still rejected by builder
        var (newSingleErr, _, _) = btnOps.ExecuteAddButton(doc, "account", ParseOp("""
        {
          "action": "add_button",
          "surface": "form",
          "label": "New Bad Or",
          "library": "abiz_/js/main.js",
          "function": "Abiz.run",
          "enable_rules": [{ "kind": "OrRule", "or": [{ "kind": "FormStateRule", "state": "Existing" }] }]
        }
        """));
        Assert.IsNotNull(newSingleErr);
        StringAssert.Contains(newSingleErr, "at least 2 alternatives");
    }

    // ── L338.4: PageRule, CrmClientTypeRule, EntityPropertyRule, MiscellaneousPrivilegeRule & Schema Catalog ──

    [TestMethod]
    public void L338_4_NewRuleKinds_PageRule_CrmClientTypeRule_EntityPropertyRule_MiscellaneousPrivilegeRule_PassXsdAndScopeChecks()
    {
        var btnOps = new RibbonButtonOperations(new FakeRibbonValidation(), 1033);
        var doc = EmptyDoc();

        var (err, hint, _) = btnOps.ExecuteAddButton(doc, "account", ParseOp("""
        {
          "action": "add_button",
          "surface": "form",
          "label": "All 4 New Rules",
          "library": "abiz_/js/main.js",
          "function": "Abiz.run",
          "enable_rules": [
            { "kind": "PageRule", "address": "/userdefined/edit.aspx", "default": true, "invert": false },
            { "kind": "CrmClientTypeRule", "type": "Web", "default": false, "invert": false }
          ],
          "display_rules": [
            { "kind": "PageRule", "address": "https://org.crm.dynamics.com/main.aspx" },
            { "kind": "CrmClientTypeRule", "type": "Outlook", "invert": true },
            { "kind": "EntityPropertyRule", "property_name": "HasActivities", "property_value": true, "applies_to": "PrimaryEntity", "entity_name": "account", "default": false, "invert": false },
            { "kind": "MiscellaneousPrivilegeRule", "privilege_name": "ExportToExcel", "privilege_depth": "Global", "default": true, "invert": false }
          ]
        }
        """));
        Assert.IsNull(err, hint);

        var xml = doc.ToString(SaveOptions.None);
        var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
        var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
        Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));

        StringAssert.Contains(xml, "<PageRule Address=\"/userdefined/edit.aspx\" Default=\"true\" InvertResult=\"false\" />");
        StringAssert.Contains(xml, "<CrmClientTypeRule Type=\"Web\" Default=\"false\" InvertResult=\"false\" />");
        StringAssert.Contains(xml, "<EntityPropertyRule PropertyName=\"HasActivities\" PropertyValue=\"true\" EntityName=\"account\" AppliesTo=\"PrimaryEntity\" Default=\"false\" InvertResult=\"false\" />");
        StringAssert.Contains(xml, "<MiscellaneousPrivilegeRule PrivilegeName=\"ExportToExcel\" PrivilegeDepth=\"Global\" Default=\"true\" InvertResult=\"false\" />");

        // Scope enforcement: EntityPropertyRule and MiscellaneousPrivilegeRule are Display-only
        var (epEnableErr, _, _) = btnOps.ExecuteAddButton(EmptyDoc(), "account", ParseOp("""
        {
          "action": "add_button", "surface": "form", "label": "Bad EP",
          "library": "abiz_/js/main.js", "function": "Abiz.run",
          "enable_rules": [{ "kind": "EntityPropertyRule", "property_name": "HasActivities", "property_value": true }]
        }
        """));
        Assert.IsNotNull(epEnableErr);
        StringAssert.Contains(epEnableErr, "Display-only");

        var (mpEnableErr, _, _) = btnOps.ExecuteAddButton(EmptyDoc(), "account", ParseOp("""
        {
          "action": "add_button", "surface": "form", "label": "Bad MP",
          "library": "abiz_/js/main.js", "function": "Abiz.run",
          "enable_rules": [{ "kind": "MiscellaneousPrivilegeRule", "privilege_name": "ExportToExcel" }]
        }
        """));
        Assert.IsNotNull(mpEnableErr);
        StringAssert.Contains(mpEnableErr, "Display-only");

        // Semantic validator also rejects Display-only rules placed inside <EnableRule> in raw XML
        const string wrongScopeRawXml = """
            <RibbonDiffXml>
              <RuleDefinitions>
                <TabDisplayRules />
                <DisplayRules />
                <EnableRules>
                  <EnableRule Id="Bad.Scope">
                    <EntityPropertyRule PropertyName="HasActivities" PropertyValue="true" />
                    <MiscellaneousPrivilegeRule PrivilegeName="ExportToExcel" />
                  </EnableRule>
                </EnableRules>
              </RuleDefinitions>
            </RibbonDiffXml>
            """;
        var (scopeErrors, _) = RibbonValidation.ValidateRibbonSemantics(wrongScopeRawXml);
        Assert.IsTrue(scopeErrors.Any(e => e.Contains("EntityPropertyRule is Display-only")));
        Assert.IsTrue(scopeErrors.Any(e => e.Contains("MiscellaneousPrivilegeRule is Display-only")));
    }

    [TestMethod]
    public void L338_4_SchemaVsBuilderRuleCatalog_ExtractsRibbonTypesXsdGroups_AndPreservesInternalRules()
    {
        var catalog = RibbonRuleBuilder.CompareWithSchema();

        Assert.IsTrue(catalog.SchemaEnableRules.Count > 0, "Expected EnableRulesGroup extracted from RibbonTypes.xsd.");
        Assert.IsTrue(catalog.SchemaDisplayRules.Count > 0, "Expected DisplayRulesGroup extracted from RibbonTypes.xsd.");

        // PageRule & CrmClientTypeRule belong to BOTH Enable and Display
        Assert.IsTrue(catalog.SchemaEnableRules.Contains("PageRule"));
        Assert.IsTrue(catalog.SchemaDisplayRules.Contains("PageRule"));
        Assert.IsTrue(catalog.SupportedEnableRules.Contains("PageRule"));
        Assert.IsTrue(catalog.SupportedDisplayRules.Contains("PageRule"));

        Assert.IsTrue(catalog.SchemaEnableRules.Contains("CrmClientTypeRule"));
        Assert.IsTrue(catalog.SchemaDisplayRules.Contains("CrmClientTypeRule"));
        Assert.IsTrue(catalog.SupportedEnableRules.Contains("CrmClientTypeRule"));
        Assert.IsTrue(catalog.SupportedDisplayRules.Contains("CrmClientTypeRule"));

        // EntityPropertyRule & MiscellaneousPrivilegeRule belong ONLY to Display
        Assert.IsFalse(catalog.SchemaEnableRules.Contains("EntityPropertyRule"));
        Assert.IsTrue(catalog.SchemaDisplayRules.Contains("EntityPropertyRule"));
        Assert.IsFalse(catalog.SupportedEnableRules.Contains("EntityPropertyRule"));
        Assert.IsTrue(catalog.SupportedDisplayRules.Contains("EntityPropertyRule"));

        Assert.IsFalse(catalog.SchemaEnableRules.Contains("MiscellaneousPrivilegeRule"));
        Assert.IsTrue(catalog.SchemaDisplayRules.Contains("MiscellaneousPrivilegeRule"));
        Assert.IsFalse(catalog.SupportedEnableRules.Contains("MiscellaneousPrivilegeRule"));
        Assert.IsTrue(catalog.SupportedDisplayRules.Contains("MiscellaneousPrivilegeRule"));

        // Remaining unsupported rules are explicitly categorized (internal MSCRM, legacy Outlook/On-Prem, versioned standard)
        Assert.IsTrue(catalog.UnsupportedDisplayRulesByCategory.TryGetValue("HideForTabletExperienceRule", out var internalCat));
        StringAssert.Contains(internalCat, "InternalMscrm");
        Assert.IsTrue(catalog.UnsupportedEnableRulesByCategory.TryGetValue("CrmOutlookClientTypeRule", out var legacyCat));
        StringAssert.Contains(legacyCat, "LegacyOutlookOrOnPrem");

        // Internal unsupported rules in existing XML remain valid and preserved untouched
        const string xmlWithInternalRule = """
            <RibbonDiffXml>
              <CustomActions />
              <Templates><RibbonTemplates Id="Mscrm.Templates" /></Templates>
              <CommandDefinitions />
              <RuleDefinitions>
                <TabDisplayRules />
                <DisplayRules>
                  <DisplayRule Id="Mscrm.HideOnTablet">
                    <HideForTabletExperienceRule />
                  </DisplayRule>
                </DisplayRules>
                <EnableRules />
              </RuleDefinitions>
              <LocLabels />
            </RibbonDiffXml>
            """;
        var (xsdErr, _) = RibbonValidation.ValidateRibbonXml(xmlWithInternalRule);
        var (semErr, _) = RibbonValidation.ValidateRibbonSemantics(xmlWithInternalRule);
        Assert.AreEqual(0, xsdErr.Count, string.Join("\n", xsdErr));
        Assert.AreEqual(0, semErr.Count, string.Join("\n", semErr));
    }

    // ── Dry-run / Zero-Write Guarantee ──────────────────────────────────

    [TestMethod]
    public async Task DryRun_UpdateWithStructuralOperations_ExecutesZeroWriteRequests()
    {
        var writeCount = 0;
        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                return new EntityCollection();
            },
            OnExecute = req =>
            {
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesRequest)
                {
                    var resp = new Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[]
                    {
                        new Microsoft.Xrm.Sdk.Metadata.EntityMetadata { LogicalName = "account", SchemaName = "Account" }
                    };
                    return resp;
                }
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                if (req is ImportSolutionRequest or PublishXmlRequest or PublishAllXmlRequest ||
                    req.RequestName is "PublishAllXmlAsync")
                {
                    writeCount++;
                }
                return new OrganizationResponse();
            }
        };

        var tool = new ManageRibbonTool(fake.Client, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(mutationsBlocked: true));
        var opsJson = """
        [
          {
            "action": "add_tab",
            "surface": "form",
            "tab_id": "T1",
            "title": "Tab 1",
            "groups": [{ "group_id": "G1", "title": "Group 1" }],
            "scaling": { "max_sizes": [{ "group_id": "G1", "size": "LargeMedium" }] }
          }
        ]
        """;

        var result = await tool.manage_ribbon(server: null, action: "update", entity_name: "account", operations: opsJson);
        Assert.IsFalse(result.IsError == true);
        Assert.AreEqual(0, writeCount, "Dry-run must execute 0 write requests.");
    }
}
