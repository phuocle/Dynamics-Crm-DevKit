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
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageRibbon;

[TestClass]
public sealed class RibbonOobEnableRuleTests
{
    private const string SampleOobCommandXml = """
        <CommandDefinition Id="Mscrm.RunReportReport">
          <EnableRules>
            <EnableRule Id="Mscrm.IsReportAvailable" />
          </EnableRules>
          <DisplayRules>
            <DisplayRule Id="Mscrm.CanReadReport" />
          </DisplayRules>
          <Actions>
            <JavaScriptFunction FunctionName="Mscrm.ReportActions.runReport" Library="$webresource:Main_system_library.js" />
          </Actions>
        </CommandDefinition>
        """;

    private sealed class FakeOobValidation : IRibbonValidation
    {
        public HashSet<string> ValidWebResources { get; } = new(StringComparer.OrdinalIgnoreCase)
        {
            "abiz_/lib/shared.js",
            "abiz_/lib/guard.js"
        };

        public Dictionary<string, XElement> OobCommands { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> ButtonCommands { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? ValidateWebResourceExists(string webResourceName) =>
            ValidWebResources.Contains(webResourceName) ? null : $"Web resource '{webResourceName}' not found.";

        public bool IsOobButton(string entityName, string buttonId) =>
            buttonId.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase);

        public XElement? TryGetOobCommandDefinition(string entityName, string commandId) =>
            OobCommands.TryGetValue(commandId, out var el) ? new XElement(el) : null;

        public string? TryResolveButtonCommandId(string entityName, string buttonId) =>
            ButtonCommands.TryGetValue(buttonId, out var cmd) ? cmd : null;
    }

    private static JsonElement ParseOp(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static XDocument EmptyDoc() => XDocument.Parse(RibbonXmlHelpers.GetEmptyRibbonDiffXml());

    private static byte[] ZipSingleXml(string entryName, string xml)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(xml);
        }
        return ms.ToArray();
    }

    [TestMethod]
    public void AddOobEnableRule_EntityRibbon_PreservesOobRulesActions_PreloadAndIdempotency()
    {
        var validation = new FakeOobValidation();
        validation.OobCommands["Mscrm.RunReportReport"] = XElement.Parse(SampleOobCommandXml);
        var ops = new RibbonButtonOperations(validation, 1033);
        var doc = EmptyDoc();

        // Add a sibling custom button first to verify existing customizations stay untouched
        var addCustomOp = ParseOp("""
        {
          "action": "add_button",
          "surface": "form",
          "label": "Custom Btn",
          "library": "abiz_/lib/shared.js",
          "function": "Shared.click",
          "enable_library": "abiz_/lib/shared.js",
          "enable_function": "Shared.canClick"
        }
        """);
        Assert.IsNull(ops.ExecuteAddButton(doc, "account", addCustomOp).error);

        var op = ParseOp("""
        {
          "action": "add_oob_enable_rule",
          "command_id": "Mscrm.RunReportReport",
          "enable_library": "abiz_/lib/guard.js",
          "enable_function": "Guard.shouldShowOobReport",
          "enable_parameters": ["PrimaryControl"],
          "enable_rule_id": "abiz.account.HideOobReport.EnableRule",
          "default": true,
          "preload": true
        }
        """);

        var (err1, hint1, sum1) = ops.ExecuteAddOobEnableRule(doc, "account", op);
        Assert.IsNull(err1, hint1);
        StringAssert.Contains(sum1, "Mscrm.RunReportReport");
        StringAssert.Contains(sum1, "abiz.account.HideOobReport.EnableRule");

        // Call again with same enable_rule_id -> idempotent (no duplicate EnableRule ref or definition)
        var (err2, hint2, _) = ops.ExecuteAddOobEnableRule(doc, "account", op);
        Assert.IsNull(err2, hint2);

        var xml = doc.ToString(SaveOptions.None);
        var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
        Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
        Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));

        // OOB CommandDefinition preserved original EnableRules, DisplayRules, Actions + appended new EnableRule once
        var oobCmd = doc.Descendants("CommandDefinition")
            .Single(c => (string?)c.Attribute("Id") == "Mscrm.RunReportReport");
        var enableRuleIds = oobCmd.Element("EnableRules")!.Elements("EnableRule")
            .Select(e => (string?)e.Attribute("Id")).ToList();
        CollectionAssert.AreEqual(new[] { "Mscrm.IsReportAvailable", "abiz.account.HideOobReport.EnableRule" }, enableRuleIds);
        Assert.AreEqual("Mscrm.CanReadReport", (string?)oobCmd.Element("DisplayRules")!.Element("DisplayRule")!.Attribute("Id"));
        Assert.AreEqual("Mscrm.ReportActions.runReport", (string?)oobCmd.Element("Actions")!.Element("JavaScriptFunction")!.Attribute("FunctionName"));

        // EnableRule definition has preload isNaN CustomRule followed by main CustomRule with Default="true" and CrmParameter
        var ruleDefs = doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Elements("EnableRule")
            .Where(r => (string?)r.Attribute("Id") == "abiz.account.HideOobReport.EnableRule").ToList();
        Assert.AreEqual(1, ruleDefs.Count);
        var customRules = ruleDefs[0].Elements("CustomRule").ToList();
        Assert.AreEqual(2, customRules.Count);
        Assert.AreEqual("isNaN", (string?)customRules[0].Attribute("FunctionName"));
        Assert.AreEqual("$webresource:abiz_/lib/guard.js", (string?)customRules[0].Attribute("Library"));
        Assert.AreEqual("true", (string?)customRules[0].Attribute("Default"));
        Assert.AreEqual("Guard.shouldShowOobReport", (string?)customRules[1].Attribute("FunctionName"));
        Assert.AreEqual("true", (string?)customRules[1].Attribute("Default"));
        Assert.AreEqual("PrimaryControl", (string?)customRules[1].Element("CrmParameter")!.Attribute("Value"));

        // Sibling custom button untouched
        Assert.AreEqual(1, doc.Descendants("CustomAction").Count());
        Assert.AreEqual(2, doc.Descendants("CommandDefinition").Count());
    }

    [TestMethod]
    public void AddAndRemoveOobEnableRule_ApplicationRibbon_ResolvesByButtonId_AndCleansUp()
    {
        var validation = new FakeOobValidation();
        validation.ButtonCommands["Mscrm.Form.{!EntityLogicalName}.ReportsMenu"] = "Mscrm.ReportMenu.Form";
        validation.OobCommands["Mscrm.ReportMenu.Form"] = XElement.Parse("""
            <CommandDefinition Id="Mscrm.ReportMenu.Form">
              <EnableRules>
                <EnableRule Id="Mscrm.FormStateNotNew" />
              </EnableRules>
              <DisplayRules />
              <Actions />
            </CommandDefinition>
            """);
        var ops = new RibbonButtonOperations(validation, 1033);
        var doc = EmptyDoc();

        var addOp = ParseOp("""
        {
          "action": "add_oob_enable_rule",
          "button_id": "Mscrm.Form.{!EntityLogicalName}.ReportsMenu",
          "enable_library": "abiz_/lib/guard.js",
          "enable_function": "Guard.isNotCustomApp",
          "default": false
        }
        """);
        var (addErr, addHint, addSum) = ops.ExecuteAddOobEnableRule(doc, RibbonXmlHelpers.ApplicationRibbonTarget, addOp);
        Assert.IsNull(addErr, addHint);
        StringAssert.Contains(addSum, "Mscrm.ReportMenu.Form");
        StringAssert.Contains(addSum, "devkit.App.Mscrm.ReportMenu.Form.OobEnableRule");

        var ruleDef = doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Elements("EnableRule")
            .Single(r => (string?)r.Attribute("Id") == "devkit.App.Mscrm.ReportMenu.Form.OobEnableRule");
        Assert.AreEqual("false", (string?)ruleDef.Element("CustomRule")!.Attribute("Default"));

        // Remove by button_id -> removes unmanaged CommandDefinition override and unreferenced EnableRule
        var removeOp = ParseOp("""
        {
          "action": "remove_oob_enable_rule",
          "button_id": "Mscrm.Form.{!EntityLogicalName}.ReportsMenu"
        }
        """);
        var (remErr, remHint, remSum) = ops.ExecuteRemoveOobEnableRule(doc, RibbonXmlHelpers.ApplicationRibbonTarget, removeOp);
        Assert.IsNull(remErr, remHint);
        StringAssert.Contains(remSum, "removed CommandDefinition override");
        Assert.AreEqual(0, doc.Descendants("CommandDefinition").Count());
        Assert.AreEqual(0, doc.Descendants("EnableRule").Count());

        // Second remove is idempotent
        var (rem2Err, _, rem2Sum) = ops.ExecuteRemoveOobEnableRule(doc, RibbonXmlHelpers.ApplicationRibbonTarget, removeOp);
        Assert.IsNull(rem2Err);
        StringAssert.Contains(rem2Sum, "already clean");
    }

    [TestMethod]
    public void UncustomiseButton_RemovesOobCommandOverride_AndPartialRemoveKeepsOverrideUntilLastCustomRule()
    {
        var validation = new FakeOobValidation();
        validation.ButtonCommands["Mscrm.HomepageGrid.account.RunReport"] = "Mscrm.RunReportReport";
        validation.OobCommands["Mscrm.RunReportReport"] = XElement.Parse(SampleOobCommandXml);
        var ops = new RibbonButtonOperations(validation, 1033);
        var doc = EmptyDoc();

        // Add two distinct custom rules on the same OOB command
        Assert.IsNull(ops.ExecuteAddOobEnableRule(doc, "account", ParseOp("""
        {
          "action": "add_oob_enable_rule",
          "command_id": "Mscrm.RunReportReport",
          "enable_library": "abiz_/lib/guard.js",
          "enable_function": "Guard.rule1",
          "enable_rule_id": "abiz.Rule1"
        }
        """)).error);
        Assert.IsNull(ops.ExecuteAddOobEnableRule(doc, "account", ParseOp("""
        {
          "action": "add_oob_enable_rule",
          "command_id": "Mscrm.RunReportReport",
          "enable_library": "abiz_/lib/guard.js",
          "enable_function": "Guard.rule2",
          "enable_rule_id": "abiz.Rule2"
        }
        """)).error);

        // Removing only abiz.Rule1 keeps the CommandDefinition override and abiz.Rule2
        var (rem1Err, _, _) = ops.ExecuteRemoveOobEnableRule(doc, "account", ParseOp("""
        { "action": "remove_oob_enable_rule", "command_id": "Mscrm.RunReportReport", "enable_rule_id": "abiz.Rule1" }
        """));
        Assert.IsNull(rem1Err);
        Assert.AreEqual(1, doc.Descendants("CommandDefinition").Count());
        Assert.AreEqual(1, doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Elements("EnableRule").Count());
        Assert.AreEqual("abiz.Rule2", (string?)doc.Root!.Element("RuleDefinitions")!.Element("EnableRules")!.Element("EnableRule")!.Attribute("Id"));

        // Now uncustomise_button by button_id removes the remaining OOB CommandDefinition override + abiz.Rule2
        var (uncustErr, uncustHint, uncustSum) = ops.ExecuteUncustomiseButton(doc, "account", ParseOp("""
        { "action": "uncustomise_button", "button_id": "Mscrm.HomepageGrid.account.RunReport" }
        """));
        Assert.IsNull(uncustErr, uncustHint);
        StringAssert.Contains(uncustSum, "CommandDefinition=1");
        StringAssert.Contains(uncustSum, "Rules=1");
        Assert.AreEqual(0, doc.Descendants("CommandDefinition").Count());
        Assert.AreEqual(0, doc.Descendants("EnableRule").Count());
    }

    [TestMethod]
    public async Task RibbonButtons_ExposeCommandId_AndLayerReaderResolvesOobCommandFromRibbonCommands()
    {
        const string formRibbonXml = """
            <RibbonDefinitions>
              <Tabs>
                <Tab Id="Mscrm.Form.account.MainTab">
                  <Groups>
                    <Group Id="Mscrm.Form.account.MainTab.Save">
                      <Controls>
                        <Button Id="Mscrm.Form.account.Save" Command="Mscrm.SavePrimary" Sequence="10" LabelText="Save" SolutionUniqueName="System" />
                        <FlyoutAnchor Id="Mscrm.Form.account.ReportsMenu" Command="Mscrm.ReportMenu.Form" Sequence="20" LabelText="Run Report" SolutionUniqueName="System" />
                      </Controls>
                    </Group>
                  </Groups>
                </Tab>
              </Tabs>
            </RibbonDefinitions>
            """;

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "ribboncommands")
                {
                    var isNullEntity = qe.Criteria.Conditions.Any(c => c.AttributeName == "entity" && c.Operator == ConditionOperator.Null);
                    var requestedCmd = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "command")?.Values.FirstOrDefault()?.ToString();
                    if (isNullEntity && string.Equals(requestedCmd, "Mscrm.RunReportReport", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([
                            new Entity("ribboncommands", Guid.NewGuid())
                            {
                                ["command"] = "Mscrm.RunReportReport",
                                ["ismanaged"] = true,
                                ["commanddefinition"] = SampleOobCommandXml
                            }
                        ]);
                    }
                }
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
                if (req is RetrieveEntityRibbonRequest rer && rer.RibbonLocationFilter == RibbonLocationFilters.Form)
                {
                    return new RetrieveEntityRibbonResponse
                    {
                        Results = { ["CompressedEntityXml"] = ZipSingleXml("RibbonXml.xml", formRibbonXml) }
                    };
                }
                if (req is RetrieveEntityRibbonRequest)
                {
                    return new RetrieveEntityRibbonResponse
                    {
                        Results = { ["CompressedEntityXml"] = ZipSingleXml("RibbonXml.xml", "<RibbonDefinitions/>") }
                    };
                }
                return new OrganizationResponse();
            }
        };

        // 1. RibbonLayerReader falls back to global (entity eq null) ribboncommands when entity-specific row is absent
        var fetched = RibbonLayerReader.TryReadOobCommandDefinition(fake.Client, "account", "Mscrm.RunReportReport");
        Assert.IsNotNull(fetched);
        Assert.AreEqual("Mscrm.RunReportReport", (string?)fetched.Attribute("Id"));

        // 2. RibbonLayerReader resolves button_id -> Command ID
        var resolvedCmd = RibbonLayerReader.TryResolveButtonCommandId(fake.Client, "account", "Mscrm.Form.account.ReportsMenu");
        Assert.AreEqual("Mscrm.ReportMenu.Form", resolvedCmd);

        // 3. manage_commanding(resource="ribbon", action="buttons") exposes 'command' field
        var bundle = new ConnectionBundle("dev", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);
        var tool = new ManageCommandingTool(new SingleResolver(bundle));
        var res = await tool.InvokeAsync(resource: "ribbon", action: "buttons", entity_name: "account");
        Assert.IsFalse(res.IsError == true);

        var buttons = res.StructuredContent!.Value.GetProperty("buttons");
        var formItems = buttons.EnumerateArray()
            .Single(s => s.GetProperty("surface").GetString() == "form")
            .GetProperty("items")
            .EnumerateArray()
            .ToList();
        var saveBtn = formItems.Single(i => i.GetProperty("id").GetString() == "Mscrm.Form.account.Save");
        Assert.AreEqual("Mscrm.SavePrimary", saveBtn.GetProperty("command").GetString());
        var reportBtn = formItems.Single(i => i.GetProperty("id").GetString() == "Mscrm.Form.account.ReportsMenu");
        Assert.AreEqual("Mscrm.ReportMenu.Form", reportBtn.GetProperty("command").GetString());
    }

    [TestMethod]
    public void AddOobEnableRule_ValidationErrors_ReturnClearMessages()
    {
        var validation = new FakeOobValidation();
        var ops = new RibbonButtonOperations(validation, 1033);
        var doc = EmptyDoc();

        var (e1, _, _) = ops.ExecuteAddOobEnableRule(doc, "account", ParseOp("""{"action":"add_oob_enable_rule"}"""));
        StringAssert.Contains(e1, "requires 'command_id' or 'button_id'");

        var (e2, _, _) = ops.ExecuteAddOobEnableRule(doc, "account", ParseOp("""{"action":"add_oob_enable_rule","command_id":"Mscrm.RunReportReport"}"""));
        StringAssert.Contains(e2, "requires 'enable_library' + 'enable_function'");

        var (e3, _, _) = ops.ExecuteAddOobEnableRule(doc, "account", ParseOp("""{"action":"add_oob_enable_rule","command_id":"Mscrm.Unknown","enable_library":"abiz_/lib/guard.js","enable_function":"Guard.fn"}"""));
        StringAssert.Contains(e3, "was not found in Dataverse ribboncommands");
    }

    [TestMethod]
    [DataRow("account")]
    [DataRow("contact")]
    public void AddOobEnableRule_ReportMenuForm_EmptyActions_ResolvesEntityRibbonCommandsRow(string entityName)
    {
        const string reportMenuXml = """
            <?xml version="1.0" encoding="utf-16"?>
            <CommandDefinition Id="Mscrm.ReportMenu.Form">
              <EnableRules>
                <EnableRule Id="Mscrm.FormStateNotNew" />
              </EnableRules>
              <DisplayRules>
                <DisplayRule Id="Mscrm.CanReadReport" />
              </DisplayRules>
              <Actions />
            </CommandDefinition>
            """;

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("webresource", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("webresource", Guid.NewGuid()) { ["name"] = "abiz_/lib/guard.js" }]);

                if (q is QueryExpression qe && qe.EntityName == "ribboncommands")
                {
                    var reqEntity = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "entity")?.Values.FirstOrDefault()?.ToString();
                    var reqCmd = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "command")?.Values.FirstOrDefault()?.ToString();
                    if (string.Equals(reqEntity, entityName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(reqCmd, "Mscrm.ReportMenu.Form", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([
                            new Entity("ribboncommands", Guid.NewGuid())
                            {
                                ["command"] = "Mscrm.ReportMenu.Form",
                                ["ismanaged"] = true,
                                ["commanddefinition"] = "\uFEFF" + reportMenuXml
                            }
                        ]);
                    }
                }
                return new EntityCollection();
            }
        };

        var validation = new RibbonValidation(fake.Client);
        var ops = new RibbonButtonOperations(validation, 1033);
        var doc = EmptyDoc();

        var op = ParseOp("""
        {
          "action": "add_oob_enable_rule",
          "command_id": "Mscrm.ReportMenu.Form",
          "enable_library": "abiz_/lib/guard.js",
          "enable_function": "Guard.shouldShowReportMenu",
          "default": true,
          "preload": true
        }
        """);

        var (err, hint, summary) = ops.ExecuteAddOobEnableRule(doc, entityName, op);
        Assert.IsNull(err, hint);
        StringAssert.Contains(summary, "Mscrm.ReportMenu.Form");

        var xml = doc.ToString(SaveOptions.None);
        var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
        Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
        Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));

        var cmdDef = doc.Descendants("CommandDefinition")
            .Single(c => (string?)c.Attribute("Id") == "Mscrm.ReportMenu.Form");
        Assert.IsNotNull(cmdDef.Element("Actions"));
        Assert.AreEqual(0, cmdDef.Element("Actions")!.Elements().Count());
        var ruleIds = cmdDef.Element("EnableRules")!.Elements("EnableRule")
            .Select(e => (string?)e.Attribute("Id")).ToList();
        Assert.IsTrue(ruleIds.Contains("Mscrm.FormStateNotNew"));
        Assert.AreEqual(2, ruleIds.Count);
    }

    [TestMethod]
    public void TryReadOobCommandDefinition_FallsBackToMinimalColumns_SingularEntity_AndSurfacesDiagnostics()
    {
        const string wrappedXml = """
            <CommandDefinitions>
              <CommandDefinition Id="Mscrm.ReportMenu.Form">
                <EnableRules><EnableRule Id="Mscrm.FormStateNotNew" /></EnableRules>
                <DisplayRules />
                <Actions />
              </CommandDefinition>
            </CommandDefinitions>
            """;

        // 1. If ribboncommands rejects ismanaged column, retries minimal ColumnSet("command", "commanddefinition")
        using var fakeMinimal = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "ribboncommands")
                {
                    if (qe.ColumnSet.Columns.Contains("ismanaged"))
                        throw new InvalidOperationException("Attribute 'ismanaged' not readable");
                    var reqEntity = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "entity")?.Values.FirstOrDefault()?.ToString();
                    if (string.Equals(reqEntity, "account", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([
                            new Entity("ribboncommands", Guid.NewGuid())
                            {
                                ["command"] = "Mscrm.ReportMenu.Form",
                                ["commanddefinition"] = wrappedXml
                            }
                        ]);
                    }
                }
                return new EntityCollection();
            }
        };

        var fromMinimal = RibbonLayerReader.TryReadOobCommandDefinition(fakeMinimal.Client, "account", "Mscrm.ReportMenu.Form", out var minimalDiag);
        Assert.IsNotNull(fromMinimal);
        Assert.IsNull(minimalDiag);
        Assert.AreEqual("Mscrm.ReportMenu.Form", (string?)fromMinimal.Attribute("Id"));

        // 2. If plural ribboncommands faults, falls back to singular ribboncommand
        using var fakeSingular = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "ribboncommands")
                    throw new InvalidOperationException("Entity 'ribboncommands' not found");
                if (q is QueryExpression qe2 && qe2.EntityName == "ribboncommand")
                {
                    var reqEntity = qe2.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "entity")?.Values.FirstOrDefault()?.ToString();
                    if (string.Equals(reqEntity, "contact", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([
                            new Entity("ribboncommand", Guid.NewGuid())
                            {
                                ["command"] = "Mscrm.ReportMenu.Form",
                                ["ismanaged"] = true,
                                ["commanddefinition"] = wrappedXml
                            }
                        ]);
                    }
                }
                return new EntityCollection();
            }
        };

        var fromSingular = RibbonLayerReader.TryReadOobCommandDefinition(fakeSingular.Client, "contact", "Mscrm.ReportMenu.Form", out var singularDiag);
        Assert.IsNotNull(fromSingular);
        Assert.IsNull(singularDiag);
        Assert.AreEqual("Mscrm.ReportMenu.Form", (string?)fromSingular.Attribute("Id"));

        // 3. If all queries fault, diagnosticError is surfaced instead of silently swallowed
        using var fakeFault = new FakeSdkClient
        {
            OnRetrieveMultiple = _ => throw new InvalidOperationException("Simulated Dataverse fault")
        };
        var none = RibbonLayerReader.TryReadOobCommandDefinition(fakeFault.Client, "account", "Mscrm.ReportMenu.Form", out var faultDiag);
        Assert.IsNull(none);
        Assert.IsNotNull(faultDiag);
        StringAssert.Contains(faultDiag, "Simulated Dataverse fault");
    }

    [TestMethod]
    public async Task RibbonButtons_AndCommandList_IncludeOobMainGridAndSubGrid_WithGroupLocationAndAppName()
    {
        const string mainGridXml = """
            <RibbonDefinitions>
              <Tabs>
                <Tab Id="Mscrm.HomepageGrid.abiz_document.MainTab">
                  <Groups>
                    <Group Id="Mscrm.HomepageGrid.abiz_document.MainTab.Management">
                      <Controls>
                        <Button Id="Mscrm.HomepageGrid.abiz_document.NewRecord" Command="Mscrm.NewRecordFromGrid" Sequence="10" LabelText="New" SolutionUniqueName="System" />
                        <Button Id="Mscrm.HomepageGrid.abiz_document.DeleteMenu" Command="Mscrm.DeleteSelectedRecord" Sequence="20" LabelText="Delete" SolutionUniqueName="System" />
                      </Controls>
                    </Group>
                    <Group Id="Mscrm.HomepageGrid.abiz_document.MainTab.ExportData">
                      <Controls>
                        <FlyoutAnchor Id="Mscrm.HomepageGrid.abiz_document.ReportsMenu" Command="Mscrm.ReportMenu.Grid" Sequence="30" LabelText="Run Report" SolutionUniqueName="System" />
                      </Controls>
                    </Group>
                  </Groups>
                </Tab>
              </Tabs>
            </RibbonDefinitions>
            """;

        const string subGridXml = """
            <RibbonDefinitions>
              <Tabs>
                <Tab Id="Mscrm.SubGrid.abiz_document.MainTab">
                  <Groups>
                    <Group Id="Mscrm.SubGrid.abiz_document.MainTab.Management">
                      <Controls>
                        <Button Id="Mscrm.SubGrid.abiz_document.AddNewStandard" Command="Mscrm.AddNewRecordFromSubGridStandard" Sequence="10" LabelText="New Document" SolutionUniqueName="System" />
                      </Controls>
                    </Group>
                  </Groups>
                </Tab>
              </Tabs>
            </RibbonDefinitions>
            """;

        var appId = Guid.NewGuid();
        var hideOverrideId = Guid.NewGuid();

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "appmodule")
                    return new EntityCollection([new Entity("appmodule", appId) { ["appmoduleid"] = appId, ["name"] = "Union Hub", ["uniquename"] = "abiz_union_hub" }]);
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("name='appmodule'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("appmodule", appId) { ["appmoduleid"] = appId, ["name"] = "Union Hub", ["uniquename"] = "abiz_union_hub" }]);
                    if (fe.Query.Contains("name='appaction'", StringComparison.OrdinalIgnoreCase))
                    {
                        var hasAppFilter = fe.Query.Contains(appId.ToString(), StringComparison.OrdinalIgnoreCase);
                        if (hasAppFilter)
                        {
                            return new EntityCollection([
                                new Entity("appaction", hideOverrideId)
                                {
                                    ["name"] = "Mscrm.SubGrid.{!EntityLogicalName}.AddNewStandard",
                                    ["buttonlabeltext"] = "New Document",
                                    ["location"] = new OptionSetValue(2), // sub_grid
                                    ["sequence"] = 10m,
                                    ["hidden"] = true,
                                    ["type"] = new OptionSetValue(0),
                                    ["origin"] = new OptionSetValue(2)
                                }
                            ]);
                        }
                        return new EntityCollection();
                    }
                }
                return new EntityCollection();
            },
            OnExecute = req =>
            {
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesRequest)
                {
                    var resp = new Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[]
                    {
                        new Microsoft.Xrm.Sdk.Metadata.EntityMetadata { LogicalName = "abiz_document", SchemaName = "abiz_document" }
                    };
                    return resp;
                }
                if (req is RetrieveEntityRibbonRequest rer)
                {
                    var xml = rer.RibbonLocationFilter switch
                    {
                        RibbonLocationFilters.HomepageGrid => mainGridXml,
                        RibbonLocationFilters.SubGrid => subGridXml,
                        _ => "<RibbonDefinitions/>"
                    };
                    return new RetrieveEntityRibbonResponse
                    {
                        Results = { ["CompressedEntityXml"] = ZipSingleXml("RibbonXml.xml", xml) }
                    };
                }
                return new OrganizationResponse();
            }
        };

        var bundle = new ConnectionBundle("dev", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);
        var tool = new ManageCommandingTool(new SingleResolver(bundle));

        // 1. ribbon buttons includes OOB buttons for main_grid and sub_grid with group & location
        var ribbonRes = await tool.InvokeAsync(resource: "ribbon", action: "buttons", entity_name: "abiz_document");
        Assert.IsFalse(ribbonRes.IsError == true, ribbonRes.StructuredContent?.GetRawText());
        var surfaces = ribbonRes.StructuredContent!.Value.GetProperty("buttons").EnumerateArray().ToList();

        var mainGridItems = surfaces.Single(s => s.GetProperty("surface").GetString() == "main_grid").GetProperty("items").EnumerateArray().ToList();
        Assert.AreEqual(3, mainGridItems.Count);
        var newRec = mainGridItems.Single(i => i.GetProperty("id").GetString() == "Mscrm.HomepageGrid.abiz_document.NewRecord");
        Assert.AreEqual("Mscrm.NewRecordFromGrid", newRec.GetProperty("command").GetString());
        Assert.AreEqual("Management", newRec.GetProperty("group").GetString());
        Assert.AreEqual("Mscrm.HomepageGrid.abiz_document.MainTab.Management.Controls._children", newRec.GetProperty("location").GetString());

        var subGridItems = surfaces.Single(s => s.GetProperty("surface").GetString() == "sub_grid").GetProperty("items").EnumerateArray().ToList();
        Assert.AreEqual(1, subGridItems.Count);
        Assert.AreEqual("Mscrm.SubGrid.abiz_document.AddNewStandard", subGridItems[0].GetProperty("id").GetString());
        Assert.AreEqual("Management", subGridItems[0].GetProperty("group").GetString());

        // 2. command list for main_grid without app_name returns OOB commands from MainTab.Management & MainTab.ExportData
        var cmdMainGrid = await tool.InvokeAsync(
            resource: "command",
            action: "list",
            entity_name: "abiz_document",
            payload: new System.Text.Json.Nodes.JsonObject { ["location"] = "main_grid" });
        Assert.IsFalse(cmdMainGrid.IsError == true, cmdMainGrid.StructuredContent?.GetRawText());
        Assert.AreEqual(3, cmdMainGrid.StructuredContent!.Value.GetProperty("totalCount").GetInt32());

        // 3. command list for sub_grid WITH app_name returns OOB commands merged with the app's appaction override
        var cmdSubGridWithApp = await tool.InvokeAsync(
            resource: "command",
            action: "list",
            entity_name: "abiz_document",
            payload: new System.Text.Json.Nodes.JsonObject { ["location"] = "sub_grid", ["app_name"] = "Union Hub" });
        Assert.IsFalse(cmdSubGridWithApp.IsError == true, cmdSubGridWithApp.StructuredContent?.GetRawText());
        var subCommands = cmdSubGridWithApp.StructuredContent!.Value.GetProperty("commands").EnumerateArray().ToList();
        Assert.AreEqual(1, subCommands.Count);
        Assert.AreEqual("Mscrm.SubGrid.abiz_document.AddNewStandard", subCommands[0].GetProperty("name").GetString());
        Assert.AreEqual(hideOverrideId.ToString(), subCommands[0].GetProperty("commandId").GetString());
        Assert.IsTrue(subCommands[0].GetProperty("hidden").GetBoolean());
    }

    [TestMethod]
    public async Task CommandList_JoinsAppActionsStrictlyByNormalizedName_NotByLabel()
    {
        var appId = Guid.NewGuid();
        var strayWrongNameId = Guid.Parse("a07dea11-24fc-f111-a2d0-002248ed362e");
        var realOverrideId = Guid.NewGuid();

        const string mainGridXml = """
<RibbonDefinitions>
  <Tab Id="Mscrm.HomepageGrid.abiz_document.MainTab">
    <Groups>
      <Group Id="Mscrm.HomepageGrid.abiz_document.MainTab.Management">
        <Controls>
          <Button Id="Mscrm.HomepageGrid.abiz_document.NewRecord" Command="Mscrm.NewRecordFromGrid" LabelText="New" Sequence="10" SolutionUniqueName="System" />
          <Button Id="Mscrm.HomepageGrid.abiz_document.NewRecordForBPFEntity" Command="Mscrm.NewRecordFromGridForBPF" LabelText="New" Sequence="20" SolutionUniqueName="System" />
          <SplitButton Id="devkit.abiz_document.New.HomepageGrid.SplitButton" Command="devkit.abiz_document.New.Command" LabelText="New" Sequence="15" />
        </Controls>
      </Group>
    </Groups>
  </Tab>
</RibbonDefinitions>
""";

        var appActions = new List<Entity>
        {
            new Entity("appaction", strayWrongNameId)
            {
                ["name"] = "Mscrm.HomepageGrid.{!EntityLogicalName}.New",
                ["buttonlabeltext"] = "New",
                ["location"] = new OptionSetValue(1),
                ["sequence"] = 100m,
                ["hidden"] = true,
                ["type"] = new OptionSetValue(0),
                ["origin"] = new OptionSetValue(2),
                ["appmoduleid"] = new EntityReference("appmodule", appId)
            }
        };

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "appmodule")
                    return new EntityCollection([new Entity("appmodule", appId) { ["appmoduleid"] = appId, ["name"] = "Union Hub", ["uniquename"] = "abiz_union_hub" }]);
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("name='appmodule'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("appmodule", appId) { ["appmoduleid"] = appId, ["name"] = "Union Hub", ["uniquename"] = "abiz_union_hub" }]);
                    if (fe.Query.Contains("name='appaction'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection(appActions);
                }
                return new EntityCollection();
            },
            OnExecute = req =>
            {
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesRequest)
                {
                    var resp = new Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[]
                    {
                        new Microsoft.Xrm.Sdk.Metadata.EntityMetadata { LogicalName = "abiz_document", SchemaName = "abiz_document" }
                    };
                    return resp;
                }
                if (req is RetrieveEntityRibbonRequest)
                {
                    return new RetrieveEntityRibbonResponse
                    {
                        Results = { ["CompressedEntityXml"] = ZipSingleXml("RibbonXml.xml", mainGridXml) }
                    };
                }
                return new OrganizationResponse();
            }
        };

        var bundle = new ConnectionBundle("dev", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);
        var tool = new ManageCommandingTool(new SingleResolver(bundle));

        // Phase 1: only stray wrong-name appaction exists -> none of the 3 ribbon buttons should inherit it
        var res1 = await tool.InvokeAsync(
            resource: "command",
            action: "list",
            entity_name: "abiz_document",
            payload: new System.Text.Json.Nodes.JsonObject { ["location"] = "main_grid", ["app_name"] = "abiz_union_hub" });
        Assert.IsFalse(res1.IsError == true, res1.StructuredContent?.GetRawText());

        var cmds1 = res1.StructuredContent!.Value.GetProperty("commands").EnumerateArray().ToList();
        Assert.AreEqual(4, cmds1.Count, "3 ribbon buttons + 1 unmatched standalone appaction");

        foreach (var ribbonName in new[]
        {
            "Mscrm.HomepageGrid.abiz_document.NewRecord",
            "Mscrm.HomepageGrid.abiz_document.NewRecordForBPFEntity",
            "devkit.abiz_document.New.HomepageGrid.SplitButton"
        })
        {
            var entry = cmds1.Single(c => c.GetProperty("name").GetString() == ribbonName);
            Assert.IsFalse(entry.TryGetProperty("commandId", out var cid) && cid.ValueKind == System.Text.Json.JsonValueKind.String,
                $"Button '{ribbonName}' must not be falsely joined to stray wrong-name appaction.");
            Assert.IsFalse(entry.GetProperty("hidden").GetBoolean(), $"Button '{ribbonName}' must not be marked hidden.");
        }

        var strayEntry = cmds1.Single(c => c.GetProperty("name").GetString() == "Mscrm.HomepageGrid.{!EntityLogicalName}.New");
        Assert.AreEqual(strayWrongNameId.ToString(), strayEntry.GetProperty("commandId").GetString());
        Assert.IsTrue(strayEntry.GetProperty("hidden").GetBoolean());

        // Phase 2: add real NewRecord override -> ONLY NewRecord joins to it
        appActions.Add(new Entity("appaction", realOverrideId)
        {
            ["name"] = "Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord",
            ["buttonlabeltext"] = "New",
            ["location"] = new OptionSetValue(1),
            ["sequence"] = 10m,
            ["hidden"] = true,
            ["type"] = new OptionSetValue(0),
            ["origin"] = new OptionSetValue(2),
            ["appmoduleid"] = new EntityReference("appmodule", appId)
        });

        var res2 = await tool.InvokeAsync(
            resource: "command",
            action: "list",
            entity_name: "abiz_document",
            payload: new System.Text.Json.Nodes.JsonObject { ["location"] = "main_grid", ["app_name"] = "abiz_union_hub" });
        Assert.IsFalse(res2.IsError == true, res2.StructuredContent?.GetRawText());

        var cmds2 = res2.StructuredContent!.Value.GetProperty("commands").EnumerateArray().ToList();
        var newRecord = cmds2.Single(c => c.GetProperty("name").GetString() == "Mscrm.HomepageGrid.abiz_document.NewRecord");
        Assert.AreEqual(realOverrideId.ToString(), newRecord.GetProperty("commandId").GetString());
        Assert.IsTrue(newRecord.GetProperty("hidden").GetBoolean());

        var bpf = cmds2.Single(c => c.GetProperty("name").GetString() == "Mscrm.HomepageGrid.abiz_document.NewRecordForBPFEntity");
        Assert.IsFalse(bpf.TryGetProperty("commandId", out var bpfCid) && bpfCid.ValueKind == System.Text.Json.JsonValueKind.String);
        Assert.IsFalse(bpf.GetProperty("hidden").GetBoolean());

        var customSplit = cmds2.Single(c => c.GetProperty("name").GetString() == "devkit.abiz_document.New.HomepageGrid.SplitButton");
        Assert.IsFalse(customSplit.TryGetProperty("commandId", out var splitCid) && splitCid.ValueKind == System.Text.Json.JsonValueKind.String);
        Assert.IsFalse(customSplit.GetProperty("hidden").GetBoolean());
    }

    [TestMethod]
    public async Task CommandHide_ResolvesCanonicalOobName_IgnoresWrongNameAppActionMatchedByLabel()
    {
        var appId = Guid.NewGuid();
        var entityId = Guid.NewGuid();
        var prevWait = DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.MetadataOperationWaitHelper.WaitScalePercent;
        DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.MetadataOperationWaitHelper.WaitScalePercent = 0;

        try
        {
            const string mainGridXml = """
<RibbonDefinitions>
  <Tab Id="Mscrm.HomepageGrid.abiz_document.MainTab">
    <Groups>
      <Group Id="Mscrm.HomepageGrid.abiz_document.MainTab.Management">
        <Controls>
          <Button Id="Mscrm.HomepageGrid.abiz_document.NewRecord" Command="Mscrm.NewRecordFromGrid" LabelText="New" Sequence="10" SolutionUniqueName="System" />
          <Button Id="Mscrm.HomepageGrid.abiz_document.NewRecordForBPFEntity" Command="Mscrm.NewRecordFromGridForBPF" LabelText="New" Sequence="20" SolutionUniqueName="System" />
          <SplitButton Id="devkit.abiz_document.New.HomepageGrid.SplitButton" Command="devkit.abiz_document.New.Command" LabelText="New" Sequence="15" />
        </Controls>
      </Group>
    </Groups>
  </Tab>
</RibbonDefinitions>
""";
            const string formXml = """
<RibbonDefinitions>
  <Tab Id="Mscrm.Form.abiz_document.MainTab">
    <Groups>
      <Group Id="Mscrm.Form.abiz_document.MainTab.Management">
        <Controls>
          <Button Id="Mscrm.Form.abiz_document.NewRecord" Command="Mscrm.NewRecordFromForm" LabelText="New" Sequence="10" SolutionUniqueName="System" />
        </Controls>
      </Group>
    </Groups>
  </Tab>
</RibbonDefinitions>
""";
            const string subGridXml = """
<RibbonDefinitions>
  <Tab Id="Mscrm.SubGrid.abiz_document.MainTab">
    <Groups>
      <Group Id="Mscrm.SubGrid.abiz_document.MainTab.Management">
        <Controls>
          <Button Id="Mscrm.SubGrid.abiz_document.AddNewStandard" Command="Mscrm.AddNewRecordFromSubGridStandard" LabelText="New Document" Sequence="10" SolutionUniqueName="System" />
        </Controls>
      </Group>
    </Groups>
  </Tab>
</RibbonDefinitions>
""";

            // Seed the 3 stray wrong-name appactions that previously caused false "already hidden"
            var appActions = new List<Entity>
            {
                new Entity("appaction", Guid.Parse("a07dea11-24fc-f111-a2d0-002248ed362e"))
                {
                    ["name"] = "Mscrm.HomepageGrid.{!EntityLogicalName}.New",
                    ["buttonlabeltext"] = "New",
                    ["context"] = new OptionSetValue(1),
                    ["contextvalue"] = "abiz_document",
                    ["location"] = new OptionSetValue(1),
                    ["hidden"] = true,
                    ["origin"] = new OptionSetValue(2),
                    ["appmoduleid"] = new EntityReference("appmodule", appId)
                },
                new Entity("appaction", Guid.Parse("8199c81d-24fc-f111-a2d0-002248ed362e"))
                {
                    ["name"] = "Mscrm.Form.{!EntityLogicalName}.New",
                    ["buttonlabeltext"] = "New",
                    ["context"] = new OptionSetValue(1),
                    ["contextvalue"] = "abiz_document",
                    ["location"] = new OptionSetValue(0),
                    ["hidden"] = true,
                    ["origin"] = new OptionSetValue(2),
                    ["appmoduleid"] = new EntityReference("appmodule", appId)
                },
                new Entity("appaction", Guid.Parse("d403b724-24fc-f111-a2d0-002248ed362e"))
                {
                    ["name"] = "Mscrm.SubGrid.{!EntityLogicalName}.New",
                    ["buttonlabeltext"] = "New",
                    ["context"] = new OptionSetValue(1),
                    ["contextvalue"] = "abiz_document",
                    ["location"] = new OptionSetValue(2),
                    ["hidden"] = true,
                    ["origin"] = new OptionSetValue(2),
                    ["appmoduleid"] = new EntityReference("appmodule", appId)
                }
            };

            var created = new List<Entity>();

            using var fake = new FakeSdkClient
            {
                OnRetrieve = (entityName, id, _) => entityName == "appmodule"
                    ? new Entity("appmodule", id) { ["name"] = "Union Hub", ["uniquename"] = "abiz_union_hub" }
                    : new Entity(entityName, id),
                OnCreate = e =>
                {
                    var newId = Guid.NewGuid();
                    e.Id = newId;
                    created.Add(e);
                    appActions.Add(e);
                    return newId;
                },
                OnRetrieveMultiple = q =>
                {
                    if (q is QueryExpression qe && qe.EntityName == "appmodule")
                        return new EntityCollection([new Entity("appmodule", appId) { ["appmoduleid"] = appId, ["name"] = "Union Hub", ["uniquename"] = "abiz_union_hub" }]);
                    if (q is FetchExpression fe)
                    {
                        if (fe.Query.Contains("name='appmodule'", StringComparison.OrdinalIgnoreCase))
                            return new EntityCollection([new Entity("appmodule", appId) { ["appmoduleid"] = appId, ["name"] = "Union Hub", ["uniquename"] = "abiz_union_hub" }]);
                        if (fe.Query.Contains("name='entity'", StringComparison.OrdinalIgnoreCase))
                            return new EntityCollection([new Entity("entity", entityId) { ["logicalname"] = "abiz_document" }]);
                        if (fe.Query.Contains("name='appaction'", StringComparison.OrdinalIgnoreCase))
                        {
                            // Filter by location so each surface sees its own appactions
                            var filtered = appActions.Where(a =>
                            {
                                var loc = a.GetAttributeValue<OptionSetValue>("location")?.Value ?? -1;
                                return fe.Query.Contains($"attribute='location' operator='eq' value='{loc}'", StringComparison.OrdinalIgnoreCase);
                            }).ToList();
                            return new EntityCollection(filtered);
                        }
                    }
                    return new EntityCollection();
                },
                OnExecute = req =>
                {
                    if (req is Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesRequest)
                    {
                        var resp = new Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesResponse();
                        resp.Results["EntityMetadata"] = new[]
                        {
                            new Microsoft.Xrm.Sdk.Metadata.EntityMetadata { LogicalName = "abiz_document", SchemaName = "abiz_document" }
                        };
                        return resp;
                    }
                    if (req is Microsoft.Xrm.Sdk.Messages.RetrieveEntityRequest)
                    {
                        var resp = new Microsoft.Xrm.Sdk.Messages.RetrieveEntityResponse();
                        resp.Results["EntityMetadata"] = new Microsoft.Xrm.Sdk.Metadata.EntityMetadata { LogicalName = "abiz_document", SchemaName = "abiz_document" };
                        return resp;
                    }
                    if (req is RetrieveEntityRibbonRequest rer)
                    {
                        var xml = rer.RibbonLocationFilter switch
                        {
                            RibbonLocationFilters.HomepageGrid => mainGridXml,
                            RibbonLocationFilters.Form => formXml,
                            RibbonLocationFilters.SubGrid => subGridXml,
                            _ => "<RibbonDefinitions/>"
                        };
                        return new RetrieveEntityRibbonResponse
                        {
                            Results = { ["CompressedEntityXml"] = ZipSingleXml("RibbonXml.xml", xml) }
                        };
                    }
                    if (req is ExportSolutionRequest)
                    {
                        // Also include a custom classic ribbon button with label "New" to verify OOB hide is not falsely blocked
                        const string customRibbon = """
<RibbonDefinitions><Entity><Name>abiz_document</Name><RibbonDiffXml><LocLabels><LocLabel Id="devkit.new"><Titles><Title description="New" languagecode="1033"/></Titles></LocLabel></LocLabels></RibbonDiffXml></Entity></RibbonDefinitions>
""";
                        return new ExportSolutionResponse
                        {
                            Results = { ["ExportSolutionFile"] = ZipSingleXml("customizations.xml", customRibbon) }
                        };
                    }
                    return new OrganizationResponse();
                }
            };

            var bundle = new ConnectionBundle("dev", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);
            var tool = new ManageCommandingTool(new SingleResolver(bundle));

            // 1. Hide on main_grid -> creates Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord
            var hideMain = await tool.InvokeAsync(
                resource: "command",
                action: "hide",
                entity_name: "abiz_document",
                payload: new System.Text.Json.Nodes.JsonObject { ["app_name"] = "abiz_union_hub", ["location"] = "main_grid", ["label"] = "New" });
            Assert.IsFalse(hideMain.IsError == true, hideMain.StructuredContent?.GetRawText());
            StringAssert.Contains(hideMain.StructuredContent!.Value.GetProperty("message").GetString(), "Created appaction override");

            // 2. Hide on form -> creates Mscrm.Form.{!EntityLogicalName}.NewRecord
            var hideForm = await tool.InvokeAsync(
                resource: "command",
                action: "hide",
                entity_name: "abiz_document",
                payload: new System.Text.Json.Nodes.JsonObject { ["app_name"] = "abiz_union_hub", ["location"] = "form", ["label"] = "New" });
            Assert.IsFalse(hideForm.IsError == true, hideForm.StructuredContent?.GetRawText());
            StringAssert.Contains(hideForm.StructuredContent!.Value.GetProperty("message").GetString(), "Created appaction override");

            // 3. Hide on sub_grid -> creates Mscrm.SubGrid.{!EntityLogicalName}.AddNewStandard
            var hideSub = await tool.InvokeAsync(
                resource: "command",
                action: "hide",
                entity_name: "abiz_document",
                payload: new System.Text.Json.Nodes.JsonObject { ["app_name"] = "abiz_union_hub", ["location"] = "sub_grid", ["label"] = "New" });
            Assert.IsFalse(hideSub.IsError == true, hideSub.StructuredContent?.GetRawText());
            StringAssert.Contains(hideSub.StructuredContent!.Value.GetProperty("message").GetString(), "Created appaction override");

            Assert.AreEqual(3, created.Count);
            Assert.AreEqual("Mscrm.HomepageGrid.{!EntityLogicalName}.NewRecord", created[0].GetAttributeValue<string>("name"));
            Assert.AreEqual("Mscrm.Form.{!EntityLogicalName}.NewRecord", created[1].GetAttributeValue<string>("name"));
            Assert.AreEqual("Mscrm.SubGrid.{!EntityLogicalName}.AddNewStandard", created[2].GetAttributeValue<string>("name"));

            // 4. Calling hide again on main_grid now legitimately returns "already hidden" with the REAL override ID
            var hideMainAgain = await tool.InvokeAsync(
                resource: "command",
                action: "hide",
                entity_name: "abiz_document",
                payload: new System.Text.Json.Nodes.JsonObject { ["app_name"] = "abiz_union_hub", ["location"] = "main_grid", ["label"] = "New" });
            Assert.IsFalse(hideMainAgain.IsError == true, hideMainAgain.StructuredContent?.GetRawText());
            StringAssert.Contains(hideMainAgain.StructuredContent!.Value.GetProperty("message").GetString(), "already hidden");
            Assert.AreEqual(created[0].Id.ToString(), hideMainAgain.StructuredContent!.Value.GetProperty("commandId").GetString());
        }
        finally
        {
            DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.MetadataOperationWaitHelper.WaitScalePercent = prevWait;
        }
    }

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://oob-ribbon-test.example.invalid");
        public string ConnectedOrgFriendlyName => "OOB Ribbon Test";
        public string ConnectedOrgUniqueName => "oobribbontest";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "dev";
    }

    private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
