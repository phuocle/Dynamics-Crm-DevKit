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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRibbon;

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
