#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageRibbon
{
    [TestClass]
    public sealed class RibbonApplicationAndDynamicFlyoutTests
    {
        private sealed class FakeValidation : IRibbonValidation
        {
            public HashSet<string> ValidWebResources { get; } = new(StringComparer.OrdinalIgnoreCase)
            {
                "abiz_/lib/shared.js",
                "abiz_/lib/reports.js",
                "abiz_/images/ribbon/report.svg",
                "abiz_/images/ribbon/report_v2.svg"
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

        [TestMethod]
        public void AddFlyoutDynamic_ApplicationRibbon_FormAndGrid_PassesXsdAndSemantics()
        {
            var ops = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            var formOp = ParseOp("""
            {
              "action": "add_flyout_dynamic",
              "surface": "form",
              "label": "Reports",
              "group": "ExportData",
              "template_alias": "o1",
              "sequence": 35,
              "modern_image": "abiz_/images/ribbon/report.svg",
              "tooltip_title": "Reports",
              "tooltip_description": "Run reports configured for this table.",
              "dependency_libraries": ["abiz_/lib/shared.js"],
              "enable_library": "abiz_/lib/shared.js",
              "enable_function": "Shared.CanShowDynamicReports",
              "enable_default": false,
              "enable_parameters": ["PrimaryControl", "PrimaryEntityTypeName", { "string": "form" }],
              "display_rules": [
                { "kind": "FormStateRule", "state": "Create", "invert": true }
              ],
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.PopulateDynamicReports",
              "populate_parameters": ["CommandProperties", "PrimaryControl", "PrimaryEntityTypeName", { "string": "form" }],
              "library": "abiz_/lib/shared.js",
              "function": "Shared.ClickDynamicReport",
              "parameters": ["CommandProperties", "PrimaryControl", "PrimaryEntityTypeName", "PrimaryItemIds", { "string": "form" }]
            }
            """);

            var (formErr, formHint, formSummary) = ops.ExecuteAddFlyoutDynamic(doc, RibbonXmlHelpers.ApplicationRibbonTarget, formOp);
            Assert.IsNull(formErr, formHint);
            StringAssert.Contains(formSummary, "add_flyout_dynamic");
            StringAssert.Contains(formSummary, "run_command_id=devkit.App.Reports.Form.Run.Command");

            var gridOp = ParseOp("""
            {
              "action": "add_flyout_dynamic",
              "surface": "main_grid",
              "label": "Reports",
              "group": "Management",
              "template_alias": "o1",
              "sequence": 86,
              "modern_image": "abiz_/images/ribbon/report.svg",
              "dependency_libraries": ["abiz_/lib/shared.js"],
              "enable_library": "abiz_/lib/shared.js",
              "enable_function": "Shared.CanShowDynamicReports",
              "enable_default": false,
              "enable_parameters": ["SelectedControl", "SelectedEntityTypeName", { "string": "main_grid" }],
              "enable_rules": [
                { "kind": "SelectionCountRule", "applies_to": "SelectedEntity", "minimum": 1, "maximum": 1 }
              ],
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.PopulateDynamicReports",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.ClickDynamicReport"
            }
            """);

            var (gridErr, gridHint, gridSummary) = ops.ExecuteAddFlyoutDynamic(doc, RibbonXmlHelpers.ApplicationRibbonTarget, gridOp);
            Assert.IsNull(gridErr, gridHint);
            StringAssert.Contains(gridSummary, "run_command_id=devkit.App.Reports.HomepageGrid.Run.Command");

            var xml = doc.ToString(SaveOptions.None);
            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
            Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));

            var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
            Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));

            StringAssert.Contains(xml, "Location=\"Mscrm.Form.{!EntityLogicalName}.MainTab.ExportData.Controls._children\"");
            StringAssert.Contains(xml, "Location=\"Mscrm.HomepageGrid.{!EntityLogicalName}.MainTab.Management.Controls._children\"");
            StringAssert.Contains(xml, "PopulateDynamically=\"true\"");
            StringAssert.Contains(xml, "PopulateQueryCommand=\"devkit.App.Reports.Form.Populate.Command\"");
            StringAssert.Contains(xml, "TemplateAlias=\"o1\"");
            StringAssert.Contains(xml, "Command=\"devkit.App.Reports.Form.Run.Command\"");
            StringAssert.Contains(xml, "<FormStateRule State=\"Create\" InvertResult=\"true\" />");
            StringAssert.Contains(xml, "<SelectionCountRule AppliesTo=\"SelectedEntity\" Minimum=\"1\" Maximum=\"1\" />");

            // StructuredEnableRule (SelectionCountRule) must precede async JS EnableRule on HomepageGrid
            var gridCmd = doc.Descendants("CommandDefinition")
                .Single(c => (string?)c.Attribute("Id") == "devkit.App.Reports.HomepageGrid.Command");
            var gridEnableRuleIds = gridCmd.Element("EnableRules")!.Elements("EnableRule")
                .Select(e => (string?)e.Attribute("Id")).ToList();
            Assert.AreEqual("devkit.App.Reports.HomepageGrid.StructuredEnableRule", gridEnableRuleIds[0]);
            Assert.AreEqual("devkit.App.Reports.HomepageGrid.EnableRule", gridEnableRuleIds[1]);

            // HomepageGrid Run.Command must also reference StructuredEnableRule so UCI does not hide dynamic child items on row selection
            var gridRunCmd = doc.Descendants("CommandDefinition")
                .Single(c => (string?)c.Attribute("Id") == "devkit.App.Reports.HomepageGrid.Run.Command");
            var gridRunEnableRuleIds = gridRunCmd.Element("EnableRules")!.Elements("EnableRule")
                .Select(e => (string?)e.Attribute("Id")).ToList();
            CollectionAssert.AreEqual(new[] { "devkit.App.Reports.HomepageGrid.StructuredEnableRule" }, gridRunEnableRuleIds);

            // Form Run.Command keeps empty EnableRules
            var formRunCmd = doc.Descendants("CommandDefinition")
                .Single(c => (string?)c.Attribute("Id") == "devkit.App.Reports.Form.Run.Command");
            Assert.AreEqual(0, formRunCmd.Element("EnableRules")!.Elements("EnableRule").Count());
        }

        [TestMethod]
        public void AddFlyoutDynamic_EntityScope_AndSmartTemplateAliasDefaults_WorkCleanly()
        {
            var ops = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            // 1. Entity scope with default group -> TemplateAlias="isv", entity location
            var defaultGroupOp = ParseOp("""
            {
              "action": "add_flyout_dynamic",
              "surface": "form",
              "label": "Quick Actions",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.populateQuick",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.clickQuick"
            }
            """);
            var (err1, hint1, sum1) = ops.ExecuteAddFlyoutDynamic(doc, "account", defaultGroupOp);
            Assert.IsNull(err1, hint1);
            StringAssert.Contains(sum1, "run_command_id=devkit.account.QuickActions.Form.Run.Command");

            // 2. Entity scope with OOB ExportData group and omitted template_alias -> auto-defaults to "o1"
            var exportGroupOp = ParseOp("""
            {
              "action": "add_flyout_dynamic",
              "surface": "form",
              "label": "Entity Reports",
              "group": "ExportData",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.PopulateDynamicReports",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.ClickDynamicReport"
            }
            """);
            var (err2, hint2, _) = ops.ExecuteAddFlyoutDynamic(doc, "account", exportGroupOp);
            Assert.IsNull(err2, hint2);

            var xml = doc.ToString(SaveOptions.None);
            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(xml);
            Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
            var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(xml);
            Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));

            var quickFlyout = doc.Descendants("FlyoutAnchor").Single(f => (string?)f.Attribute("Id") == "devkit.account.QuickActions.Form.FlyoutAnchor");
            Assert.AreEqual("isv", (string?)quickFlyout.Attribute("TemplateAlias"));
            Assert.AreEqual("Mscrm.Form.account.MainTab.Save.Controls._children", (string?)quickFlyout.Parent!.Parent!.Attribute("Location"));

            var reportFlyout = doc.Descendants("FlyoutAnchor").Single(f => (string?)f.Attribute("Id") == "devkit.account.EntityReports.Form.FlyoutAnchor");
            Assert.AreEqual("o1", (string?)reportFlyout.Attribute("TemplateAlias"));
            Assert.AreEqual("Mscrm.Form.account.MainTab.ExportData.Controls._children", (string?)reportFlyout.Parent!.Parent!.Attribute("Location"));
        }

        [TestMethod]
        public async Task ReadInstruction_RibbonDynamicFlyoutSection_ReturnsEntityAndAppRibbonGuidance()
        {
            var reader = new ReadInstructionTool();
            var res = await reader.read_instruction(
                JsonValue.Create("docs://instructions_for_manage_ribbon"),
                JsonValue.Create("dynamic_flyout"));
            Assert.IsFalse(res.IsError == true);
            var content = res.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
            StringAssert.Contains(content, "add_flyout_dynamic");
            StringAssert.Contains(content, "SourceControlId");
            StringAssert.Contains(content, "CommandValueId");
            StringAssert.Contains(content, "applicationribbon");
            StringAssert.Contains(content, "any single entity");
        }

        [TestMethod]
        public void UpdateFlyoutDynamic_AndUncustomise_UpdatesAndCleansUpCompletely()
        {
            var validation = new FakeValidation();
            var flyoutOps = new RibbonFlyoutOperations(validation, 1033);
            var buttonOps = new RibbonButtonOperations(validation, 1033);
            var doc = EmptyDoc();

            var addOp = ParseOp("""
            {
              "action": "add_flyout_dynamic",
              "surface": "form",
              "label": "Reports",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.PopulateDynamicReports",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.ClickDynamicReport",
              "enable_library": "abiz_/lib/shared.js",
              "enable_function": "Shared.CanShowDynamicReports"
            }
            """);
            Assert.IsNull(flyoutOps.ExecuteAddFlyoutDynamic(doc, "applicationribbon", addOp).error);

            var updateOp = ParseOp("""
            {
              "action": "update_flyout_dynamic",
              "flyout_id": "devkit.App.Reports.Form.FlyoutAnchor",
              "label": "Union Reports",
              "translations": { "1066": "Báo cáo" },
              "populate_only_once": true,
              "populate_library": "abiz_/lib/reports.js",
              "populate_function": "Reports.populateV2",
              "library": "abiz_/lib/reports.js",
              "function": "Reports.runV2",
              "dependency_libraries": ["abiz_/lib/shared.js"],
              "modern_image": "abiz_/images/ribbon/report_v2.svg",
              "sequence": 40
            }
            """);
            var (updErr, updHint, updSummary) = flyoutOps.ExecuteUpdateFlyoutDynamic(doc, "applicationribbon", updateOp);
            Assert.IsNull(updErr, updHint);
            StringAssert.Contains(updSummary, "update_flyout_dynamic");

            var updatedXml = doc.ToString(SaveOptions.None);
            StringAssert.Contains(updatedXml, "PopulateOnlyOnce=\"true\"");
            StringAssert.Contains(updatedXml, "Reports.populateV2");
            StringAssert.Contains(updatedXml, "Reports.runV2");
            StringAssert.Contains(updatedXml, "Báo cáo");
            StringAssert.Contains(updatedXml, "report_v2.svg");

            var (uncustErr, uncustHint, _) = buttonOps.ExecuteUncustomiseButton(doc, "applicationribbon", ParseOp("""
            { "action": "uncustomise_button", "button_id": "devkit.App.Reports.Form.FlyoutAnchor" }
            """));
            Assert.IsNull(uncustErr, uncustHint);
            Assert.AreEqual(0, doc.Descendants("CustomAction").Count());
            Assert.AreEqual(0, doc.Descendants("CommandDefinition").Count());
            Assert.AreEqual(0, doc.Descendants("EnableRule").Count());
            Assert.AreEqual(0, doc.Descendants("LocLabel").Count());
        }

        [TestMethod]
        public void RibbonLayerReader_ApplicationRibbon_QueriesNullEntityAndListsApplicationRibbon()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "ribbondiffs")
                {
                    var hasNullEntityFilter = qe.Criteria.Conditions.Any(c =>
                        c.AttributeName == "entity" && c.Operator == ConditionOperator.Null);
                    if (hasNullEntityFilter)
                    {
                        return new EntityCollection([
                            new Entity("ribbondiffs", Guid.NewGuid())
                            {
                                ["difftype"] = new OptionSetValue(0),
                                ["rdx"] = "<CustomAction Id=\"devkit.App.Reports.Form.CustomAction\" Location=\"Mscrm.Form.{!EntityLogicalName}.MainTab.ExportData.Controls._children\" Sequence=\"35\"><CommandUIDefinition><FlyoutAnchor Id=\"devkit.App.Reports.Form.FlyoutAnchor\" Command=\"devkit.App.Reports.Form.Command\" PopulateDynamically=\"true\" PopulateQueryCommand=\"devkit.App.Reports.Form.Populate.Command\" /></CommandUIDefinition></CustomAction>"
                            }
                        ]);
                    }

                    // List query (no entity filter -> includes both null entity and named entity)
                    return new EntityCollection([
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["entity"] = null,
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<CustomAction Id=\"caApp\" Location=\"Mscrm.Form.{!EntityLogicalName}.MainTab.ExportData.Controls._children\" Sequence=\"35\" />"
                        },
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["entity"] = "account",
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<CustomAction Id=\"caAcc\" Location=\"Mscrm.Form.account.MainTab.Save.Controls._children\" Sequence=\"85\" />"
                        }
                    ]);
                }
                return new EntityCollection();
            };

            var (listOk, listEntities) = RibbonLayerReader.TryListEntitiesWithUnmanagedRibbon(fake.Client);
            Assert.IsTrue(listOk);
            Assert.IsTrue(listEntities.Any(e => e.Name == "applicationribbon" && e.ButtonCount == 1));
            Assert.IsTrue(listEntities.Any(e => e.Name == "account" && e.ButtonCount == 1));

            var (layerOk, layerXml) = RibbonLayerReader.TryReadUnmanagedRibbonLayer(fake.Client, "applicationribbon");
            Assert.IsTrue(layerOk);
            Assert.IsNotNull(layerXml);
            StringAssert.Contains(layerXml, "devkit.App.Reports.Form.FlyoutAnchor");
        }

        [TestMethod]
        public async Task ApplicationRibbon_UpdateEndToEnd_BuildsType50SolutionZipWithRootRibbonDiffXml()
        {
            using var fake = new FakeSdkClient();
            byte[]? importedZip = null;
            var expectedJobId = Guid.NewGuid();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("entity name='webresource'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("webresource", Guid.NewGuid()) { ["name"] = "abiz_/lib/shared.js" }]);
                    if (fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase) || fe.Query.Contains("role", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                    if (fe.Query.Contains("entity name='organization'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);
                }
                if (q is QueryExpression qe && qe.EntityName == "webresource")
                {
                    return new EntityCollection([new Entity("webresource", Guid.NewGuid())
                    {
                        ["name"] = "abiz_/lib/shared.js",
                        ["displayname"] = "abiz_/lib/shared.js"
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                if (req is ImportSolutionRequest importReq)
                {
                    importedZip = importReq.CustomizationFile;
                    return new ImportSolutionResponse();
                }
                if (req is RetrieveAllEntitiesRequest) return TestMetadata.PublishedCatalog();
                if (req is PublishAllXmlAsyncRequest)
                    return new PublishAllXmlAsyncResponse { Results = { ["AsyncOperationId"] = expectedJobId } };
                if (req is RetrieveOrganizationInfoRequest)
                    return new RetrieveOrganizationInfoResponse();
                return new OrganizationResponse();
            };

            var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);
            var tool = new ManageCommandingTool(new SingleResolver(bundle));

            var res = await tool.InvokeAsync(
                resource: "ribbon",
                action: "update",
                entity_name: "applicationribbon",
                payload: new JsonObject
                {
                    ["operations"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["action"] = "add_flyout_dynamic",
                            ["surface"] = "form",
                            ["label"] = "Reports",
                            ["group"] = "ExportData",
                            ["template_alias"] = "o1",
                            ["populate_library"] = "abiz_/lib/shared.js",
                            ["populate_function"] = "Shared.PopulateDynamicReports",
                            ["library"] = "abiz_/lib/shared.js",
                            ["function"] = "Shared.ClickDynamicReport"
                        }
                    }
                });

            var text = string.Join("\n", res.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
            Assert.IsFalse(res.IsError == true, text);
            Assert.IsNotNull(importedZip, "Expected ImportSolutionRequest to be invoked with ApplicationRibbon zip.");

            using var ms = new MemoryStream(importedZip);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

            using var solReader = new StreamReader(archive.GetEntry("solution.xml")!.Open());
            var solXml = solReader.ReadToEnd();
            StringAssert.Contains(solXml, "type=\"50\"");
            StringAssert.Contains(solXml, "schemaName=\":RibbonDiffXml\"");
            StringAssert.Contains(solXml, "behavior=\"0\"");

            using var custReader = new StreamReader(archive.GetEntry("customizations.xml")!.Open());
            var custDoc = XDocument.Parse(custReader.ReadToEnd());
            Assert.AreEqual(0, custDoc.Root!.Element("Entities")!.Elements("Entity").Count(), "Entities element must be empty for ApplicationRibbon.");
            var rootRibbon = custDoc.Root.Element("RibbonDiffXml");
            Assert.IsNotNull(rootRibbon, "RibbonDiffXml must be a direct child of ImportExportXml for ApplicationRibbon.");
            StringAssert.Contains(rootRibbon.ToString(), "Mscrm.Form.{!EntityLogicalName}.MainTab.ExportData.Controls._children");
            StringAssert.Contains(rootRibbon.ToString(), "devkit.App.Reports.Form.Run.Command");
        }

        private static byte[] CreateZip(params (string Name, string Content)[] entries)
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, content) in entries)
                {
                    var entry = zip.CreateEntry(name);
                    using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                    writer.Write(content);
                }
            }
            return ms.ToArray();
        }

        [TestMethod]
        public void AddFlyoutDynamic_ValidationErrors_AndMissingResources()
        {
            var ops = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            static void AssertFails(RibbonFlyoutOperations ops, XDocument doc, string json, string expectedFragment)
            {
                var (err, _, summary) = ops.ExecuteAddFlyoutDynamic(doc, "account", ParseOp(json));
                Assert.IsNotNull(err, $"Expected failure containing '{expectedFragment}'.");
                Assert.IsNull(summary);
                StringAssert.Contains(err, expectedFragment);
            }

            AssertFails(ops, doc, """{"action":"add_flyout_dynamic"}""", "'surface'");
            AssertFails(ops, doc, """{"action":"add_flyout_dynamic","surface":"form"}""", "'label'");
            AssertFails(ops, doc, """{"action":"add_flyout_dynamic","surface":"form","label":"X"}""", "'populate_library'");
            AssertFails(ops, doc, """{"action":"add_flyout_dynamic","surface":"form","label":"X","populate_library":"abiz_/lib/shared.js"}""", "'populate_function'");
            AssertFails(ops, doc, """{"action":"add_flyout_dynamic","surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"fn"}""", "'library'");
            AssertFails(ops, doc, """{"action":"add_flyout_dynamic","surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"fn","library":"abiz_/lib/shared.js"}""", "'function'");

            // Unpaired enable_library / enable_function
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c","enable_library":"abiz_/lib/shared.js"}""", "both 'enable_library' and 'enable_function'");
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c","enable_function":"e"}""", "both 'enable_library' and 'enable_function'");

            // Invalid surface
            AssertFails(ops, doc, """{"surface":"dashboard","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c"}""", "Invalid surface");

            // Missing web resources
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"missing.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c"}""", "missing.js");
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"missing.js","function":"c"}""", "missing.js");
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c","enable_library":"missing.js","enable_function":"e"}""", "missing.js");
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c","modern_image":"missing.svg"}""", "missing.svg");
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c","dependency_libraries":["missing.js"]}""", "missing.js");

            // Invalid parameter arrays
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c","populate_parameters":"not-array"}""", "");
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c","parameters":123}""", "");
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c","enable_parameters":{}}""", "");

            // Invalid rules/translations
            AssertFails(ops, doc, """{"surface":"form","label":"X","populate_library":"abiz_/lib/shared.js","populate_function":"p","library":"abiz_/lib/shared.js","function":"c","display_rules":"bad"}""", "");
        }

        [TestMethod]
        public void AddFlyoutDynamic_SubGrid_DepsOnly_CustomRunId_EnableDefaultTrue_AndOverwrite()
        {
            var ops = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            // 1. SubGrid with dependencies ONLY (no enable_library/enable_function), populate_only_once=true, custom run_command_id, tooltip translations, EntityPrivilegeRule on applicationribbon
            var op1 = ParseOp("""
            {
              "surface": "sub_grid",
              "label": "Docs",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.Pop",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.Run",
              "dependency_libraries": ["abiz_/lib/reports.js"],
              "populate_only_once": true,
              "run_command_id": "custom.App.Docs.Run",
              "tooltip_title_translations": { "1033": "Docs Title" },
              "tooltip_description_translations": { "1033": "Docs Desc" },
              "display_rules": [
                { "kind": "EntityPrivilegeRule", "privilege_type": "Read", "privilege_depth": "Basic" }
              ]
            }
            """);
            var (err1, hint1, sum1) = ops.ExecuteAddFlyoutDynamic(doc, RibbonXmlHelpers.ApplicationRibbonTarget, op1);
            Assert.IsNull(err1, hint1);
            StringAssert.Contains(sum1, "enable=structured");
            StringAssert.Contains(sum1, "run_command_id=custom.App.Docs.Run");

            var xml1 = doc.ToString(SaveOptions.None);
            StringAssert.Contains(xml1, "PopulateOnlyOnce=\"true\"");
            StringAssert.Contains(xml1, "SelectedControlSelectedItemIds");
            StringAssert.Contains(xml1, "SelectedEntityTypeName");
            StringAssert.Contains(xml1, "ToolTipTitle=");
            StringAssert.Contains(xml1, "ToolTipDescription=");

            // EntityPrivilegeRule on applicationribbon without entity_name must NOT emit EntityName="applicationribbon"
            var privRule = doc.Descendants("EntityPrivilegeRule").Single();
            Assert.IsNull(privRule.Attribute("EntityName"));

            // Dependency-only EnableRule exists with a single dependency CustomRule
            var enRule = doc.Descendants("RuleDefinitions").Descendants("EnableRule")
                .Single(e => (string?)e.Attribute("Id") == "devkit.App.Docs.SubGrid.EnableRule");
            Assert.AreEqual(1, enRule.Elements("CustomRule").Count());
            Assert.IsTrue(RibbonJavaScript.IsDependency(enRule.Elements("CustomRule").Single()));

            // 2. Overwrite same flyout with enable_default=true (and verify no duplicate CustomAction/CommandDefinition/EnableRule)
            var op2 = ParseOp("""
            {
              "surface": "sub_grid",
              "label": "Docs",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.PopV2",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.RunV2",
              "enable_library": "abiz_/lib/shared.js",
              "enable_function": "Shared.CanShow",
              "enable_default": true,
              "run_command_id": "custom.App.Docs.Run"
            }
            """);
            var (err2, hint2, _) = ops.ExecuteAddFlyoutDynamic(doc, RibbonXmlHelpers.ApplicationRibbonTarget, op2);
            Assert.IsNull(err2, hint2);
            Assert.AreEqual(1, doc.Descendants("CustomAction").Count());
            Assert.AreEqual(1, doc.Descendants("RuleDefinitions").Descendants("EnableRule").Count(e => (string?)e.Attribute("Id") == "devkit.App.Docs.SubGrid.EnableRule"));
            var customRule = doc.Descendants("RuleDefinitions").Descendants("CustomRule").Single();
            Assert.AreEqual("true", (string?)customRule.Attribute("Default"));
        }

        [TestMethod]
        public void UpdateFlyoutDynamic_ValidationAndNegativeCases()
        {
            var ops = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            // Add a static flyout and a minimal dynamic flyout (without enable rule)
            var staticOp = ParseOp("""
            {
              "surface": "form",
              "label": "Static Menu",
              "items": [{ "label": "Item 1", "library": "abiz_/lib/shared.js", "function": "f", "enable_library": "abiz_/lib/shared.js", "enable_function": "e" }]
            }
            """);
            Assert.IsNull(ops.ExecuteAddFlyoutStatic(doc, "account", staticOp).error);

            var dynOp = ParseOp("""
            {
              "surface": "form",
              "label": "Dyn Menu",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.Pop",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.Run"
            }
            """);
            Assert.IsNull(ops.ExecuteAddFlyoutDynamic(doc, "account", dynOp).error);

            static void AssertUpdFails(RibbonFlyoutOperations ops, XDocument doc, string json, string expectedFragment)
            {
                var (err, _, summary) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp(json));
                Assert.IsNotNull(err, $"Expected failure containing '{expectedFragment}'.");
                Assert.IsNull(summary);
                StringAssert.Contains(err, expectedFragment);
            }

            AssertUpdFails(ops, doc, """{}""", "'flyout_id' or 'label'");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.Missing.Form.FlyoutAnchor"}""", "not found");
            AssertUpdFails(ops, doc, """{"label":"Does Not Exist"}""", "not found");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.StaticMenu.Form.FlyoutAnchor","label":"New"}""", "not a dynamic flyout");

            // Invalid inputs on existing dynamic flyout
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","enable_rules":"bad"}""", "");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","modern_image":"missing.svg"}""", "missing.svg");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","populate_library":"missing.js"}""", "missing.js");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","populate_parameters":"bad"}""", "");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","library":"missing.js"}""", "missing.js");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","parameters":"bad"}""", "");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","enable_library":"missing.js"}""", "missing.js");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","enable_parameters":"bad"}""", "");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","dependency_libraries":["missing.js"]}""", "missing.js");

            // Unpaired enable_library when no CustomRule exists
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","enable_library":"abiz_/lib/shared.js"}""", "without both 'enable_library' and 'enable_function'");
            // Unpaired enable_library/enable_function must not partially mutate earlier fields
            var beforeUnpaired = doc.ToString(SaveOptions.None);
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","label":"ShouldNotMutate","sequence":99,"enable_library":"abiz_/lib/shared.js"}""", "without both 'enable_library' and 'enable_function'");
            Assert.AreEqual(beforeUnpaired, doc.ToString(SaveOptions.None), "Failed update must not mutate RibbonDiffXml.");
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","enable_function":"Shared.Can"}""", "without both 'enable_library' and 'enable_function'");

            // No fields to update
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor"}""", "No fields to update");

            // Missing CommandDefinition when updating enable_rules
            doc.Descendants("CommandDefinition").Where(c => (string?)c.Attribute("Id") == "devkit.account.DynMenu.Form.Command").Remove();
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","enable_rules":[{"kind":"SelectionCountRule","minimum":1}]}""", "not found");

            // Missing populate/run CommandDefinitions -> no fields updated
            doc.Descendants("CommandDefinition").Remove();
            AssertUpdFails(ops, doc, """{"flyout_id":"devkit.account.DynMenu.Form.FlyoutAnchor","populate_library":"abiz_/lib/reports.js","library":"abiz_/lib/reports.js"}""", "No fields to update");
        }

        [TestMethod]
        public void UpdateFlyoutDynamic_AppendsEnableRuleAfterExistingStructuredRule()
        {
            var ops = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            Assert.IsNull(ops.ExecuteAddFlyoutDynamic(doc, "account", ParseOp("""
            {
              "surface": "main_grid",
              "label": "GridReports",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.Pop",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.Run",
              "enable_rules": [{ "kind": "SelectionCountRule", "applies_to": "SelectedEntity", "minimum": 1 }]
            }
            """)).error);

            // Adding custom JS enable rule must stay after StructuredEnableRule
            var (e1, h1, _) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp("""
            {
              "flyout_id": "devkit.account.GridReports.HomepageGrid.FlyoutAnchor",
              "enable_library": "abiz_/lib/shared.js",
              "enable_function": "Shared.CanShow"
            }
            """));
            Assert.IsNull(e1, h1);
            var cmd = doc.Descendants("CommandDefinition").Single(c => (string?)c.Attribute("Id") == "devkit.account.GridReports.HomepageGrid.Command");
            var ids = cmd.Element("EnableRules")!.Elements("EnableRule").Select(e => (string?)e.Attribute("Id")).ToList();
            CollectionAssert.AreEqual(
                new[] { "devkit.account.GridReports.HomepageGrid.StructuredEnableRule", "devkit.account.GridReports.HomepageGrid.EnableRule" },
                ids);

            // Adding dependency_libraries to a flyout with only StructuredEnableRule must also stay after it
            var doc2 = EmptyDoc();
            Assert.IsNull(ops.ExecuteAddFlyoutDynamic(doc2, "account", ParseOp("""
            {
              "surface": "main_grid",
              "label": "GridDeps",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.Pop",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.Run",
              "enable_rules": [{ "kind": "SelectionCountRule", "applies_to": "SelectedEntity", "minimum": 1 }]
            }
            """)).error);
            var (e2, h2, _) = ops.ExecuteUpdateFlyoutDynamic(doc2, "account", ParseOp("""
            {
              "flyout_id": "devkit.account.GridDeps.HomepageGrid.FlyoutAnchor",
              "dependency_libraries": ["abiz_/lib/reports.js"]
            }
            """));
            Assert.IsNull(e2, h2);
            var cmd2 = doc2.Descendants("CommandDefinition").Single(c => (string?)c.Attribute("Id") == "devkit.account.GridDeps.HomepageGrid.Command");
            var ids2 = cmd2.Element("EnableRules")!.Elements("EnableRule").Select(e => (string?)e.Attribute("Id")).ToList();
            CollectionAssert.AreEqual(
                new[] { "devkit.account.GridDeps.HomepageGrid.StructuredEnableRule", "devkit.account.GridDeps.HomepageGrid.EnableRule" },
                ids2);
        }

        [TestMethod]
        public void UpdateFlyoutDynamic_ByLabel_EnableRule_AndDependenciesLifecycle()
        {
            var ops = new RibbonFlyoutOperations(new FakeValidation(), 1033);
            var doc = EmptyDoc();

            // Create minimal dynamic flyout without enable rule or dependencies
            Assert.IsNull(ops.ExecuteAddFlyoutDynamic(doc, "account", ParseOp("""
            {
              "surface": "form",
              "label": "Actions",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.Pop",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.Run"
            }
            """)).error);

            // 1. Update by label + new_label + template_alias + populate_only_once=true + populate_parameters + parameters
            var (e1, h1, s1) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp("""
            {
              "label": "Actions",
              "new_label": "Renamed Actions",
              "template_alias": "o2",
              "populate_only_once": true,
              "populate_parameters": ["CommandProperties", { "string": "p" }],
              "parameters": ["CommandProperties", { "string": "r" }]
            }
            """));
            Assert.IsNull(e1, h1);
            StringAssert.Contains(s1, "template_alias");
            StringAssert.Contains(s1, "populate_only_once");
            StringAssert.Contains(s1, "populate_parameters");
            StringAssert.Contains(s1, "parameters");
            var flyoutEl = doc.Descendants("FlyoutAnchor").Single();
            Assert.AreEqual("o2", (string?)flyoutEl.Attribute("TemplateAlias"));
            Assert.AreEqual("true", (string?)flyoutEl.Attribute("PopulateOnlyOnce"));

            // 2. Toggle populate_only_once=false -> removes attribute
            var (e2, h2, _) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp("""
            { "flyout_id": "devkit.account.Actions.Form.FlyoutAnchor", "populate_only_once": false }
            """));
            Assert.IsNull(e2, h2);
            Assert.IsNull(flyoutEl.Attribute("PopulateOnlyOnce"));

            // 3. Add dependency_libraries when no EnableRule exists -> creates EnableRule and attaches to command
            var (e3, h3, _) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp("""
            { "flyout_id": "devkit.account.Actions.Form.FlyoutAnchor", "dependency_libraries": ["abiz_/lib/reports.js"] }
            """));
            Assert.IsNull(e3, h3);
            Assert.AreEqual(1, doc.Descendants("RuleDefinitions").Descendants("EnableRule").Count(e => (string?)e.Attribute("Id") == "devkit.account.Actions.Form.EnableRule"));

            // 4. Clear dependency_libraries=[] when no custom CustomRule exists -> removes EnableRule entirely
            var (e4, h4, _) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp("""
            { "flyout_id": "devkit.account.Actions.Form.FlyoutAnchor", "dependency_libraries": [] }
            """));
            Assert.IsNull(e4, h4);
            Assert.AreEqual(0, doc.Descendants("RuleDefinitions").Descendants("EnableRule").Count(e => (string?)e.Attribute("Id") == "devkit.account.Actions.Form.EnableRule"));

            // 5. Add custom enable rule (pair + enable_parameters) when none exists
            var (e5, h5, s5) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp("""
            {
              "flyout_id": "devkit.account.Actions.Form.FlyoutAnchor",
              "enable_library": "abiz_/lib/shared.js",
              "enable_function": "Shared.CanShow",
              "enable_parameters": ["PrimaryControl"]
            }
            """));
            Assert.IsNull(e5, h5);
            StringAssert.Contains(s5, "enable_library");
            StringAssert.Contains(s5, "enable_function");
            StringAssert.Contains(s5, "enable_parameters");

            // 6. Update existing custom enable rule fields + add dependency + then clear dependency while keeping CustomRule
            var (e6, h6, _) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp("""
            {
              "flyout_id": "devkit.account.Actions.Form.FlyoutAnchor",
              "enable_library": "abiz_/lib/reports.js",
              "enable_function": "Reports.CanShowV2",
              "enable_parameters": ["PrimaryControl", "PrimaryEntityTypeName"],
              "dependency_libraries": ["abiz_/lib/shared.js"],
              "display_rules": [{ "kind": "FormStateRule", "state": "Create", "invert": true }]
            }
            """));
            Assert.IsNull(e6, h6);

            var (e7, h7, _) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp("""
            { "flyout_id": "devkit.account.Actions.Form.FlyoutAnchor", "dependency_libraries": [] }
            """));
            Assert.IsNull(e7, h7);
            var keptRule = doc.Descendants("RuleDefinitions").Descendants("EnableRule")
                .Single(e => (string?)e.Attribute("Id") == "devkit.account.Actions.Form.EnableRule");
            Assert.AreEqual(1, keptRule.Elements("CustomRule").Count());
            Assert.AreEqual("Reports.CanShowV2", (string?)keptRule.Elements("CustomRule").Single().Attribute("FunctionName"));

            // 7. Flyout with legacy ".Flyout" suffix and PopulateQueryCommand (no PopulateDynamically attr)
            flyoutEl.SetAttributeValue("Id", "custom.Legacy.Flyout");
            flyoutEl.Attribute("PopulateDynamically")?.Remove();
            var (e8, h8, _) = ops.ExecuteUpdateFlyoutDynamic(doc, "account", ParseOp("""
            { "flyout_id": "custom.Legacy.Flyout", "template_alias": "o1" }
            """));
            Assert.IsNull(e8, h8);
            Assert.AreEqual("o1", (string?)flyoutEl.Attribute("TemplateAlias"));
        }

        [TestMethod]
        public void RibbonSolutionFetcher_ApplicationRibbon_FetchAndReadWithoutMutation()
        {
            var solutionId = Guid.NewGuid();
            var managedId = Guid.NewGuid();
            var unmanagedId = Guid.NewGuid();
            AddSolutionComponentRequest? addedReq = null;
            var ribbonRows = new List<Entity>
            {
                new("ribboncustomization", managedId) { ["ismanaged"] = true },
                new("ribboncustomization", unmanagedId) { ["ismanaged"] = false }
            };
            byte[] exportedZip = CreateZip(("customizations.xml", "<ImportExportXml><RibbonDiffXml><CustomActions><CustomAction Id=\"ca1\" /></CustomActions></RibbonDiffXml></ImportExportXml>"));

            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("solution", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", solutionId)]);
                if (q is QueryExpression qe && qe.EntityName == "ribboncustomization")
                    return new EntityCollection(ribbonRows);
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is AddSolutionComponentRequest add)
                {
                    addedReq = add;
                    return new AddSolutionComponentResponse();
                }
                if (req is ExportSolutionRequest)
                    return new ExportSolutionResponse { Results = { ["ExportSolutionFile"] = exportedZip } };
                if (req is RetrieveApplicationRibbonRequest)
                    return new RetrieveApplicationRibbonResponse { Results = { ["CompressedApplicationRibbonXml"] = exportedZip } };
                return new OrganizationResponse();
            };

            var fetcher = new RibbonSolutionFetcher(fake.Client, new McpExecutionContext(false));

            // 1. Prefers unmanaged ribboncustomization, adds type 50 with DoNotIncludeSubcomponents=false
            var diff1 = fetcher.FetchExistingRibbonDiffXml("applicationribbon");
            StringAssert.Contains(diff1, "ca1");
            Assert.IsNotNull(addedReq);
            Assert.AreEqual(unmanagedId, addedReq.ComponentId);
            Assert.AreEqual(50, addedReq.ComponentType);
            Assert.IsFalse(addedReq.DoNotIncludeSubcomponents);

            // 2. Falls back to managed record when no unmanaged exists
            ribbonRows = [new("ribboncustomization", managedId) { ["ismanaged"] = true }];
            addedReq = null;
            var diff2 = fetcher.FetchExistingRibbonDiffXml("applicationribbon");
            StringAssert.Contains(diff2, "ca1");
            Assert.AreEqual(managedId, addedReq!.ComponentId);

            // 3. Returns empty RibbonDiffXml when exported customizations.xml has no root RibbonDiffXml
            exportedZip = CreateZip(("customizations.xml", "<ImportExportXml><Entities /></ImportExportXml>"));
            var diff3 = fetcher.FetchExistingRibbonDiffXml("applicationribbon");
            StringAssert.Contains(diff3, "<RibbonDiffXml>");

            // 4. Throws InvalidOperationException when no ribboncustomization record exists
            ribbonRows = [];
            var ex = Assert.ThrowsExactly<InvalidOperationException>(() => fetcher.FetchExistingRibbonDiffXml("applicationribbon"));
            StringAssert.Contains(ex.InnerException?.Message ?? ex.Message, "ribboncustomization");

            // 5. ReadRibbonWithoutMutation: RibbonXml.xml, fallback *.xml, no xml, and null/empty
            exportedZip = CreateZip(("RibbonXml.xml", "<RibbonDefinitions>primary</RibbonDefinitions>"));
            Assert.AreEqual("<RibbonDefinitions>primary</RibbonDefinitions>", fetcher.ReadRibbonWithoutMutation("applicationribbon"));

            exportedZip = CreateZip(("ApplicationRibbon.xml", "<RibbonDefinitions>fallback</RibbonDefinitions>"));
            Assert.AreEqual("<RibbonDefinitions>fallback</RibbonDefinitions>", fetcher.ReadRibbonWithoutMutation("applicationribbon"));

            exportedZip = CreateZip(("readme.txt", "no xml"));
            StringAssert.Contains(fetcher.ReadRibbonWithoutMutation("applicationribbon"), "<RibbonDiffXml>");

            exportedZip = [];
            StringAssert.Contains(fetcher.ReadRibbonWithoutMutation("applicationribbon"), "<RibbonDiffXml>");
        }

        [TestMethod]
        public void RibbonValidation_ApplicationRibbon_ValidateEntityAndIsOobButton()
        {
            byte[]? appZip = null;
            var throwOnExec = false;
            using var fake = new FakeSdkClient();
            fake.OnExecute = req =>
            {
                if (throwOnExec) throw new InvalidOperationException("boom");
                if (req is RetrieveApplicationRibbonRequest)
                    return new RetrieveApplicationRibbonResponse { Results = { ["CompressedApplicationRibbonXml"] = appZip } };
                return new OrganizationResponse();
            };

            var validation = new RibbonValidation(fake.Client);
            Assert.IsNull(validation.ValidateEntityExists("applicationribbon"));
            Assert.IsNull(validation.ValidateEntityExists("global"));

            // Null / empty zip -> true (safe default)
            appZip = null;
            Assert.IsTrue(validation.IsOobButton("applicationribbon", "Mscrm.Any"));
            appZip = [];
            Assert.IsTrue(validation.IsOobButton("applicationribbon", "Mscrm.Any"));

            // No xml entry -> true
            appZip = CreateZip(("notes.txt", "hi"));
            Assert.IsTrue(validation.IsOobButton("applicationribbon", "Mscrm.Any"));

            // Fallback *.xml entry with System and Active buttons
            appZip = CreateZip(("AppRibbon.xml", "<RibbonDefinitions><Button Id=\"Mscrm.Sys\" SolutionUniqueName=\"System\" /><FlyoutAnchor Id=\"devkit.App.Custom\" SolutionUniqueName=\"Active\" /></RibbonDefinitions>"));
            Assert.IsTrue(validation.IsOobButton("applicationribbon", "Mscrm.Sys"));
            Assert.IsFalse(validation.IsOobButton("applicationribbon", "devkit.App.Custom"));
            Assert.IsTrue(validation.IsOobButton("applicationribbon", "devkit.App.Missing"));

            // Exception -> true
            throwOnExec = true;
            Assert.IsTrue(validation.IsOobButton("applicationribbon", "devkit.App.Custom"));
        }

        [TestMethod]
        public void RibbonLayerReader_ApplicationRibbon_ManagedLocLabelsAndProvenance()
        {
            var solId = Guid.NewGuid();
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "ribbondiffs")
                {
                    Assert.IsTrue(qe.Criteria.Conditions.Any(c => c.AttributeName == "entity" && c.Operator == ConditionOperator.Null));
                    Assert.AreEqual(0, qe.Criteria.Filters.Count, "ApplicationRibbon query must not add an OR entity filter.");
                    var isLabel = qe.Criteria.Conditions.Any(c => c.AttributeName == "difftype" && c.Operator == ConditionOperator.Equal && Equals(c.Values[0], 3));
                    if (isLabel)
                    {
                        return new EntityCollection([
                            new Entity("ribbondiffs", Guid.NewGuid())
                            {
                                ["rdx"] = "<LocLabel Id=\"Mscrm.Form.{!EntityLogicalName}.Save.LabelText\"><Titles><Title description=\"Save\" languagecode=\"1033\" /></Titles></LocLabel>"
                            }
                        ]);
                    }
                    return new EntityCollection([
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["solutionid"] = solId,
                            ["rdx"] = "<CustomAction Id=\"ca1\"><CommandUIDefinition><Button Id=\"Mscrm.Form.{!EntityLogicalName}.Save\" /></CommandUIDefinition></CustomAction>"
                        }
                    ]);
                }
                if (q is QueryExpression sqe && sqe.EntityName == "solution")
                    return new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "msdynce_AppCommon" }]);
                return new EntityCollection();
            };

            var labels = RibbonLayerReader.ReadManagedLocLabels(fake.Client, "applicationribbon");
            Assert.IsTrue(labels.ContainsKey("Mscrm.Form.{!EntityLogicalName}.Save.LabelText"));
            Assert.IsFalse(labels.ContainsKey("Mscrm.Form.applicationribbon.Save.LabelText"));

            var provenance = RibbonLayerReader.ReadManagedProvenance(fake.Client, "applicationribbon");
            Assert.IsTrue(provenance.ContainsKey("Mscrm.Form.{!EntityLogicalName}.Save"));
            Assert.IsFalse(provenance.ContainsKey("Mscrm.Form.applicationribbon.Save"));
        }

        [TestMethod]
        public async Task RibbonReadActions_ApplicationRibbon_ListButtons_AndSolutionFallbackList()
        {
            var appRibbonCalls = 0;
            byte[] appZip = CreateZip(("ApplicationRibbon.xml", """
                <RibbonDefinitions>
                  <UI><Ribbon><Tabs>
                    <Tab Id="Mscrm.Form.{!EntityLogicalName}.MainTab">
                      <Groups>
                        <Group Id="Mscrm.Form.{!EntityLogicalName}.MainTab.Save">
                          <Controls Id="Mscrm.Form.{!EntityLogicalName}.MainTab.Save.Controls">
                            <Button Id="devkit.App.Dup.Form.Button" Sequence="10" LabelText="DupFromMerged" />
                          </Controls>
                        </Group>
                      </Groups>
                    </Tab>
                  </Tabs></Ribbon></UI>
                </RibbonDefinitions>
                """));
            var solutionFallback = false;
            var solutionZip = CreateZip(("customizations.xml", """
                <ImportExportXml>
                  <RibbonDiffXml>
                    <CustomActions>
                      <CustomAction Id="caApp1" />
                      <HideCustomAction HideActionId="haApp1" Location="Mscrm.Form.{!EntityLogicalName}.HideMe" />
                    </CustomActions>
                  </RibbonDiffXml>
                  <Entities />
                </ImportExportXml>
                """));

            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("solution", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", Guid.NewGuid())]);
                if (q is QueryExpression qe && qe.EntityName == "ribbondiffs")
                {
                    if (solutionFallback)
                        return new EntityCollection();
                    var isManaged = qe.Criteria.Conditions.Any(c => c.AttributeName == "ismanaged" && Equals(c.Values[0], true));
                    if (isManaged) return new EntityCollection();
                    return new EntityCollection([
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["difftype"] = new OptionSetValue(3),
                            ["rdx"] = "<LocLabel Id=\"devkit.App.Reports.Form.FlyoutAnchor.LabelText\"><Titles><Title description=\"Reports\" languagecode=\"1033\" /></Titles></LocLabel>"
                        },
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<CustomAction Id=\"ca1\" Location=\"Mscrm.Form.{!EntityLogicalName}.MainTab.ExportData.Controls._children\" Sequence=\"35\"><CommandUIDefinition><FlyoutAnchor Id=\"devkit.App.Reports.Form.FlyoutAnchor\" LabelText=\"$LocLabels:devkit.App.Reports.Form.FlyoutAnchor.LabelText\" Sequence=\"35\" /></CommandUIDefinition></CustomAction>"
                        },
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<CustomAction Id=\"ca2\" Location=\"custom.SubGrid.Controls._children\"><CommandUIDefinition><Button Id=\"devkit.App.Sub.SubGrid.Button\" LabelText=\"Sub\" Sequence=\"bad\" /><SplitButton Id=\"devkit.App.Dup.Form.Button\" /><Group Id=\"skip.group\" /><Button Id=\"\" /></CommandUIDefinition></CustomAction>"
                        },
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<CustomAction Id=\"ca3\" Location=\"Mscrm.HomepageGrid.{!EntityLogicalName}.MainTab.Management.Controls._children\"><CommandUIDefinition><SplitButton Id=\"devkit.App.GridSplit.HomepageGrid.SplitButton\" LabelText=\"GridSplit\" Sequence=\"50\" /></CommandUIDefinition></CustomAction>"
                        },
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<CustomAction Id=\"caUnknown\" Location=\"Mscrm.Unknown.Location\" />"
                        },
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<CustomAction Id=\"caNoUi\" Location=\"custom.Form.Location\" />"
                        }
                    ]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is RetrieveApplicationRibbonRequest)
                {
                    appRibbonCalls++;
                    return new RetrieveApplicationRibbonResponse { Results = { ["CompressedApplicationRibbonXml"] = appZip } };
                }
                if (req is ExportSolutionRequest)
                    return new ExportSolutionResponse { Results = { ["ExportSolutionFile"] = solutionZip } };
                return new OrganizationResponse();
            };

            var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);
            var tool = new ManageCommandingTool(new SingleResolver(bundle));

            // 1. buttons on applicationribbon
            var res = await tool.InvokeAsync(resource: "ribbon", action: "buttons", entity_name: "applicationribbon");
            Assert.IsFalse(res.IsError == true);
            Assert.AreEqual(1, appRibbonCalls, "RetrieveApplicationRibbonRequest should be called once across all surfaces.");
            var json = res.StructuredContent!.Value.GetRawText();
            StringAssert.Contains(json, "devkit.App.Reports.Form.FlyoutAnchor");
            StringAssert.Contains(json, "devkit.App.GridSplit.HomepageGrid.SplitButton");
            StringAssert.Contains(json, "devkit.App.Sub.SubGrid.Button");

            // 2. Empty zip and zip without xml
            appZip = [];
            var resEmpty = await tool.InvokeAsync(resource: "ribbon", action: "buttons", entity_name: "applicationribbon");
            Assert.IsFalse(resEmpty.IsError == true);

            appZip = CreateZip(("readme.txt", "none"));
            var resNoXml = await tool.InvokeAsync(resource: "ribbon", action: "buttons", entity_name: "applicationribbon");
            Assert.IsFalse(resNoXml.IsError == true);

            // 3. list fallback via ExportSolution includes applicationribbon from root RibbonDiffXml
            solutionFallback = true;
            var listRes = await tool.InvokeAsync(resource: "ribbon", action: "list");
            Assert.IsFalse(listRes.IsError == true);
            var listText = string.Join("\n", listRes.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
            StringAssert.Contains(listText, "applicationribbon");
        }

        [TestMethod]
        public void RibbonXmlHelpers_ApplicationRibbon_AliasesLocationsAndTemplateAlias()
        {
            Assert.IsFalse(RibbonXmlHelpers.IsApplicationRibbon(null!));
            Assert.IsFalse(RibbonXmlHelpers.IsApplicationRibbon(""));
            Assert.IsFalse(RibbonXmlHelpers.IsApplicationRibbon("   "));
            Assert.IsFalse(RibbonXmlHelpers.IsApplicationRibbon("account"));
            Assert.IsTrue(RibbonXmlHelpers.IsApplicationRibbon("applicationribbon"));
            Assert.IsTrue(RibbonXmlHelpers.IsApplicationRibbon("application_ribbon"));
            Assert.IsTrue(RibbonXmlHelpers.IsApplicationRibbon("Application Ribbon"));
            Assert.IsTrue(RibbonXmlHelpers.IsApplicationRibbon("GLOBAL"));

            // ResolveLocation branches
            Assert.AreEqual("Mscrm.Form.{!EntityLogicalName}.Custom.Loc",
                RibbonXmlHelpers.ResolveLocation("applicationribbon", "form", ParseOp("""{"location":"Mscrm.Form.{entity}.Custom.Loc"}""")));
            Assert.AreEqual("Mscrm.SubGrid.account.MainTab.ExportData.Controls._children",
                RibbonXmlHelpers.ResolveLocation("account", "sub_grid", ParseOp("""{"group":"ExportData"}""")));
            Assert.AreEqual("Mscrm.Form.account.MainTab.ExportData.Controls._children",
                RibbonXmlHelpers.ResolveLocation("account", "other", ParseOp("""{"group":"ExportData"}""")));
            Assert.AreEqual("Mscrm.Form.account.MainTab.ExportData.Controls._children",
                RibbonXmlHelpers.ResolveLocation("account", "form", ParseOp("""{"group":"Mscrm.Form.{entity}.MainTab.ExportData.Controls._children"}""")));
            Assert.AreEqual("Mscrm.Form.account.MainTab.ExportData.Controls._children",
                RibbonXmlHelpers.ResolveLocation("account", "form", ParseOp("""{"group":"MainTab.ExportData.Controls._children"}""")));
            Assert.AreEqual("Mscrm.Form.account.CustomTab.ExportData.Controls._children",
                RibbonXmlHelpers.ResolveLocation("account", "form", ParseOp("""{"group":"CustomTab.ExportData"}""")));

            // ResolveTemplateAlias branches
            Assert.AreEqual("mru", RibbonXmlHelpers.ResolveTemplateAlias(ParseOp("""{"template_alias":"mru","group":"ExportData"}""")));
            Assert.AreEqual("isv", RibbonXmlHelpers.ResolveTemplateAlias(ParseOp("""{"group":"Save"}""")));
            Assert.AreEqual("isv", RibbonXmlHelpers.ResolveTemplateAlias(ParseOp("""{"group":"Actions"}""")));
            Assert.AreEqual("isv", RibbonXmlHelpers.ResolveTemplateAlias(ParseOp("""{"group":"MainTab.Save"}""")));
            Assert.AreEqual("isv", RibbonXmlHelpers.ResolveTemplateAlias(ParseOp("""{"group":"MainTab.Actions"}""")));
            Assert.AreEqual("isv", RibbonXmlHelpers.ResolveTemplateAlias(ParseOp("""{"group":"MainTab.Save.Controls._children"}""")));
            Assert.AreEqual("isv", RibbonXmlHelpers.ResolveTemplateAlias(ParseOp("""{"group":"MainTab.Actions.Controls._children"}""")));
            Assert.AreEqual("o1", RibbonXmlHelpers.ResolveTemplateAlias(ParseOp("""{"group":"ExportData"}""")));
            Assert.AreEqual("o1", RibbonXmlHelpers.ResolveTemplateAlias(ParseOp("""{"group":"MainTab.Management"}""")));
        }

        [TestMethod]
        public void DevKitPrompts_DynamicRibbonFlyout_WithoutAppScope_OmitsAppScopeSentence()
        {
            var prompt = DevKitPrompts.DynamicRibbonFlyout("account", "abiz_/lib/shared.js", null);
            StringAssert.Contains(prompt, "add_flyout_dynamic");
            Assert.IsFalse(prompt.Contains("getCurrentAppProperties", StringComparison.Ordinal));
        }

        [TestMethod]
        public void DynamicFlyout_GridSelectionCountRule_SyncsOnAddUpdateClearAndUncustomise()
        {
            var validation = new FakeValidation();
            var flyoutOps = new RibbonFlyoutOperations(validation, 1033);
            var buttonOps = new RibbonButtonOperations(validation, 1033);
            var doc = EmptyDoc();

            // 1. Add on sub_grid WITHOUT enable_rules -> Run.Command has empty EnableRules
            var addSubGridOp = ParseOp("""
            {
              "action": "add_flyout_dynamic",
              "surface": "sub_grid",
              "label": "Run Flow",
              "populate_library": "abiz_/lib/shared.js",
              "populate_function": "Shared.populate",
              "library": "abiz_/lib/shared.js",
              "function": "Shared.run"
            }
            """);
            var (addErr, addHint, _) = flyoutOps.ExecuteAddFlyoutDynamic(doc, "account", addSubGridOp);
            Assert.IsNull(addErr, addHint);

            var runCmdId = "devkit.account.RunFlow.SubGrid.Run.Command";
            var structuredRuleId = "devkit.account.RunFlow.SubGrid.StructuredEnableRule";
            var runCmd = doc.Descendants("CommandDefinition").Single(c => (string?)c.Attribute("Id") == runCmdId);
            Assert.AreEqual(0, runCmd.Element("EnableRules")!.Elements("EnableRule").Count());

            // 2. Update sub_grid dynamic flyout to ADD SelectionCountRule -> attaches StructuredEnableRule to Run.Command
            var addSelectionOp = ParseOp("""
            {
              "action": "update_flyout_dynamic",
              "flyout_id": "devkit.account.RunFlow.SubGrid.FlyoutAnchor",
              "enable_rules": [
                { "kind": "SelectionCountRule", "applies_to": "SelectedEntity", "minimum": 1, "maximum": 1 }
              ]
            }
            """);
            var (upd1Err, upd1Hint, _) = flyoutOps.ExecuteUpdateFlyoutDynamic(doc, "account", addSelectionOp);
            Assert.IsNull(upd1Err, upd1Hint);

            var runRuleIdsAfterAdd = runCmd.Element("EnableRules")!.Elements("EnableRule")
                .Select(e => (string?)e.Attribute("Id")).ToList();
            CollectionAssert.AreEqual(new[] { structuredRuleId }, runRuleIdsAfterAdd);

            var xmlAfterAdd = doc.ToString(SaveOptions.None);
            Assert.AreEqual(0, RibbonValidation.ValidateRibbonXml(xmlAfterAdd).Errors.Count);
            Assert.AreEqual(0, RibbonValidation.ValidateRibbonSemantics(xmlAfterAdd).Errors.Count);

            // 3. Update unrelated field (sequence) -> preserves StructuredEnableRule on Run.Command
            var updateSeqOp = ParseOp("""
            {
              "action": "update_flyout_dynamic",
              "flyout_id": "devkit.account.RunFlow.SubGrid.FlyoutAnchor",
              "sequence": 90
            }
            """);
            var (updSeqErr, updSeqHint, _) = flyoutOps.ExecuteUpdateFlyoutDynamic(doc, "account", updateSeqOp);
            Assert.IsNull(updSeqErr, updSeqHint);
            CollectionAssert.AreEqual(new[] { structuredRuleId },
                runCmd.Element("EnableRules")!.Elements("EnableRule").Select(e => (string?)e.Attribute("Id")).ToList());

            // 4. Update with enable_rules: [] -> clears StructuredEnableRule from both parent Command and Run.Command
            var clearRulesOp = ParseOp("""
            {
              "action": "update_flyout_dynamic",
              "flyout_id": "devkit.account.RunFlow.SubGrid.FlyoutAnchor",
              "enable_rules": []
            }
            """);
            var (upd2Err, upd2Hint, _) = flyoutOps.ExecuteUpdateFlyoutDynamic(doc, "account", clearRulesOp);
            Assert.IsNull(upd2Err, upd2Hint);
            Assert.AreEqual(0, runCmd.Element("EnableRules")!.Elements("EnableRule").Count());

            var xmlAfterClear = doc.ToString(SaveOptions.None);
            Assert.AreEqual(0, RibbonValidation.ValidateRibbonXml(xmlAfterClear).Errors.Count);
            Assert.AreEqual(0, RibbonValidation.ValidateRibbonSemantics(xmlAfterClear).Errors.Count);

            // 5. Re-add SelectionCountRule, then uncustomise_button -> removes all commands and rules cleanly
            Assert.IsNull(flyoutOps.ExecuteUpdateFlyoutDynamic(doc, "account", addSelectionOp).error);
            CollectionAssert.AreEqual(new[] { structuredRuleId },
                runCmd.Element("EnableRules")!.Elements("EnableRule").Select(e => (string?)e.Attribute("Id")).ToList());

            var (uncustErr, uncustHint, _) = buttonOps.ExecuteUncustomiseButton(doc, "account", ParseOp("""
            { "action": "uncustomise_button", "button_id": "devkit.account.RunFlow.SubGrid.FlyoutAnchor" }
            """));
            Assert.IsNull(uncustErr, uncustHint);
            Assert.AreEqual(0, doc.Descendants("CommandDefinition").Count());
            Assert.AreEqual(0, doc.Descendants("EnableRule").Count());
        }

        [TestMethod]
        public async Task ApplicationRibbon_SingularDataverseTables_DetailAndUncustomiseButton_PreservesSiblingCustomizations()
        {
            using var fake = new FakeSdkClient();
            byte[]? importedZip = null;

            const string unionHelpCustomAction =
                "<CustomAction Id=\"devkit.App.UnionHubHelp.HomepageGrid.CustomAction\" Location=\"Mscrm.HomepageGrid.{!EntityLogicalName}.MainTab.Actions.Controls._children\" Sequence=\"85\">" +
                "<CommandUIDefinition><Button Id=\"devkit.App.UnionHubHelp.HomepageGrid.Button\" Command=\"devkit.App.UnionHubHelp.HomepageGrid.Command\" LabelText=\"$LocLabels:devkit.App.UnionHubHelp.HomepageGrid.Button.LabelText\" ToolTipTitle=\"$LocLabels:devkit.App.UnionHubHelp.HomepageGrid.Button.ToolTipTitle\" ToolTipDescription=\"$LocLabels:devkit.App.UnionHubHelp.HomepageGrid.Button.ToolTipDescription\" Sequence=\"85\" TemplateAlias=\"isv\" /></CommandUIDefinition></CustomAction>";
            const string reportsCustomAction =
                "<CustomAction Id=\"devkit.App.Reports.Form.CustomAction\" Location=\"Mscrm.Form.{!EntityLogicalName}.MainTab.ExportData.Controls._children\" Sequence=\"35\">" +
                "<CommandUIDefinition><Button Id=\"devkit.App.Reports.Form.Button\" Command=\"devkit.App.Reports.Form.Command\" LabelText=\"$LocLabels:devkit.App.Reports.Form.Button.LabelText\" Sequence=\"35\" TemplateAlias=\"o1\" /></CommandUIDefinition></CustomAction>";

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    // Simulate real Dataverse where plural names are EntitySetNames (invalid as QueryExpression logical names)
                    if (qe.EntityName is "ribbondiffs" or "ribboncommands" or "ribbonrules")
                        throw new InvalidOperationException($"The entity with a name = '{qe.EntityName}' was not found in the MetadataCache.");

                    var isNullEntity = qe.Criteria.Conditions.Any(c => c.AttributeName == "entity" && c.Operator == ConditionOperator.Null);
                    var isUnmanaged = qe.Criteria.Conditions.Any(c => c.AttributeName == "ismanaged" && Equals(c.Values[0], false));

                    if (qe.EntityName == "ribbondiff" && isNullEntity && isUnmanaged)
                    {
                        Assert.AreEqual(0, qe.Orders.Count, "TryReadUnmanagedRibbonLayer must avoid server-side OrderBy on ribbondiff.");
                        return new EntityCollection([
                            new Entity("ribbondiff", Guid.NewGuid())
                            {
                                ["diffid"] = "devkit.App.UnionHubHelp.HomepageGrid.CustomAction",
                                ["difftype"] = new OptionSetValue(0),
                                ["sequence"] = 85,
                                ["rdx"] = unionHelpCustomAction
                            },
                            new Entity("ribbondiff", Guid.NewGuid())
                            {
                                ["diffid"] = "devkit.App.UnionHubHelp.HomepageGrid.Button.LabelText",
                                ["difftype"] = new OptionSetValue(3),
                                ["rdx"] = "<LocLabel Id=\"devkit.App.UnionHubHelp.HomepageGrid.Button.LabelText\"><Titles><Title description=\"Union Hub Help\" languagecode=\"1033\" /></Titles></LocLabel>"
                            },
                            new Entity("ribbondiff", Guid.NewGuid())
                            {
                                ["diffid"] = "devkit.App.UnionHubHelp.HomepageGrid.Button.ToolTipTitle",
                                ["difftype"] = new OptionSetValue(3),
                                ["rdx"] = "<LocLabel Id=\"devkit.App.UnionHubHelp.HomepageGrid.Button.ToolTipTitle\"><Titles><Title description=\"Help\" languagecode=\"1033\" /></Titles></LocLabel>"
                            },
                            new Entity("ribbondiff", Guid.NewGuid())
                            {
                                ["diffid"] = "devkit.App.UnionHubHelp.HomepageGrid.Button.ToolTipDescription",
                                ["difftype"] = new OptionSetValue(3),
                                ["rdx"] = "<LocLabel Id=\"devkit.App.UnionHubHelp.HomepageGrid.Button.ToolTipDescription\"><Titles><Title description=\"Open help\" languagecode=\"1033\" /></Titles></LocLabel>"
                            },
                            new Entity("ribbondiff", Guid.NewGuid())
                            {
                                ["diffid"] = "devkit.App.Reports.Form.CustomAction",
                                ["difftype"] = new OptionSetValue(0),
                                ["sequence"] = 35,
                                ["rdx"] = reportsCustomAction
                            },
                            new Entity("ribbondiff", Guid.NewGuid())
                            {
                                ["diffid"] = "devkit.App.Reports.Form.Button.LabelText",
                                ["difftype"] = new OptionSetValue(3),
                                ["rdx"] = "<LocLabel Id=\"devkit.App.Reports.Form.Button.LabelText\"><Titles><Title description=\"Reports\" languagecode=\"1033\" /></Titles></LocLabel>"
                            }
                        ]);
                    }

                    if (qe.EntityName == "ribboncommand" && isNullEntity && isUnmanaged)
                    {
                        return new EntityCollection([
                            new Entity("ribboncommand", Guid.NewGuid())
                            {
                                ["command"] = "devkit.App.UnionHubHelp.HomepageGrid.Command",
                                ["commanddefinition"] = "<CommandDefinition Id=\"devkit.App.UnionHubHelp.HomepageGrid.Command\"><EnableRules><EnableRule Id=\"devkit.App.UnionHubHelp.HomepageGrid.EnableRule\" /></EnableRules><DisplayRules /><Actions><JavaScriptFunction FunctionName=\"Union.openHelp\" Library=\"$webresource:abiz_/lib/shared.js\" /></Actions></CommandDefinition>"
                            },
                            new Entity("ribboncommand", Guid.NewGuid())
                            {
                                ["command"] = "devkit.App.Reports.Form.Command",
                                ["commanddefinition"] = "<CommandDefinition Id=\"devkit.App.Reports.Form.Command\"><EnableRules><EnableRule Id=\"devkit.App.Reports.Form.EnableRule\" /></EnableRules><DisplayRules /><Actions><JavaScriptFunction FunctionName=\"Union.openReports\" Library=\"$webresource:abiz_/lib/shared.js\" /></Actions></CommandDefinition>"
                            }
                        ]);
                    }

                    if (qe.EntityName == "ribbonrule" && isNullEntity && isUnmanaged)
                    {
                        return new EntityCollection([
                            new Entity("ribbonrule", Guid.NewGuid())
                            {
                                ["ruleid"] = "devkit.App.UnionHubHelp.HomepageGrid.EnableRule",
                                ["ruletype"] = new OptionSetValue(1),
                                ["ruledefinition"] = "<EnableRule Id=\"devkit.App.UnionHubHelp.HomepageGrid.EnableRule\"><CustomRule FunctionName=\"Union.canShowHelp\" Library=\"$webresource:abiz_/lib/shared.js\" Default=\"false\" /></EnableRule>"
                            },
                            new Entity("ribbonrule", Guid.NewGuid())
                            {
                                ["ruleid"] = "devkit.App.Reports.Form.EnableRule",
                                ["ruletype"] = new OptionSetValue(1),
                                ["ruledefinition"] = "<EnableRule Id=\"devkit.App.Reports.Form.EnableRule\"><CustomRule FunctionName=\"Union.canShowReports\" Library=\"$webresource:abiz_/lib/shared.js\" Default=\"false\" /></EnableRule>"
                            }
                        ]);
                    }
                }

                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase) || fe.Query.Contains("role", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                    if (fe.Query.Contains("entity name='organization'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);
                }

                return new EntityCollection();
            };

            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                if (req is ImportSolutionRequest importReq)
                {
                    importedZip = importReq.CustomizationFile;
                    return new ImportSolutionResponse();
                }
                if (req is RetrieveAllEntitiesRequest)
                    return TestMetadata.PublishedCatalog();
                if (req is RetrieveOrganizationInfoRequest)
                    return new RetrieveOrganizationInfoResponse();
                return new OrganizationResponse();
            };

            var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);
            var tool = new ManageCommandingTool(new SingleResolver(bundle));

            // 1. detail returns ALL existing unmanaged ApplicationRibbon elements (not empty)
            var detailRes = await tool.InvokeAsync(resource: "ribbon", action: "detail", entity_name: "applicationribbon");
            var detailText = string.Join("\n", detailRes.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
            Assert.IsFalse(detailRes.IsError == true, detailText);
            StringAssert.Contains(detailText, "2 CustomAction, 2 CommandDefinition, 4 EnableRule, 4 LocLabel");
            var detailXml = detailRes.StructuredContent!.Value.GetProperty("ribbonDiffXml").GetString() ?? "";
            StringAssert.Contains(detailXml, "devkit.App.UnionHubHelp.HomepageGrid.CustomAction");
            StringAssert.Contains(detailXml, "devkit.App.Reports.Form.CustomAction");

            // 2. update with uncustomise_button removes ONLY UnionHubHelp and preserves Reports
            var updateRes = await tool.InvokeAsync(
                resource: "ribbon",
                action: "update",
                entity_name: "applicationribbon",
                payload: new JsonObject
                {
                    ["operations"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["action"] = "uncustomise_button",
                            ["button_id"] = "devkit.App.UnionHubHelp.HomepageGrid.Button"
                        }
                    },
                    ["publish"] = false
                });

            var updateText = string.Join("\n", updateRes.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
            Assert.IsFalse(updateRes.IsError == true, updateText);
            StringAssert.Contains(updateText, "CustomAction=1, CommandDefinition=1, Rules=1, LocLabels=3");
            Assert.IsNotNull(importedZip, "Expected ImportSolutionRequest to be invoked.");

            // Verify backup captured the full pre-update RibbonDiffXml (not empty)
            var backupPath = updateRes.StructuredContent!.Value.GetProperty("backupPath").GetString();
            Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
            Assert.IsTrue(File.Exists(backupPath), $"Expected backup file at '{backupPath}'.");
            var backupJson = await File.ReadAllTextAsync(backupPath!);
            StringAssert.Contains(backupJson, "devkit.App.UnionHubHelp.HomepageGrid.CustomAction");
            StringAssert.Contains(backupJson, "devkit.App.Reports.Form.CustomAction");

            // Verify imported ZIP root RibbonDiffXml dropped ONLY UnionHubHelp and kept Reports
            using var ms = new MemoryStream(importedZip);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
            using var custReader = new StreamReader(archive.GetEntry("customizations.xml")!.Open());
            var custDoc = XDocument.Parse(custReader.ReadToEnd());
            var rootRibbon = custDoc.Root!.Element("RibbonDiffXml");
            Assert.IsNotNull(rootRibbon);
            var rootRibbonXml = rootRibbon.ToString();
            Assert.IsFalse(rootRibbonXml.Contains("UnionHubHelp", StringComparison.OrdinalIgnoreCase), "UnionHubHelp elements must be removed.");
            StringAssert.Contains(rootRibbonXml, "devkit.App.Reports.Form.CustomAction");
            StringAssert.Contains(rootRibbonXml, "devkit.App.Reports.Form.Command");
            StringAssert.Contains(rootRibbonXml, "devkit.App.Reports.Form.EnableRule");
            StringAssert.Contains(rootRibbonXml, "devkit.App.Reports.Form.Button.LabelText");
        }

        [TestMethod]
        public void RibbonSolutionFetcher_WhenSolutionMissingAndLayerReadFails_ThrowsToBlockOverwrite()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName is "ribbondiff" or "ribbondiffs" or "ribboncommand" or "ribboncommands" or "ribbonrule" or "ribbonrules")
                    throw new InvalidOperationException("Transient Dataverse metadata failure");
                return new EntityCollection();
            };

            var fetcher = new RibbonSolutionFetcher(fake.Client, new McpExecutionContext(false));
            var ex = Assert.ThrowsExactly<InvalidOperationException>(() => fetcher.FetchExistingRibbonDiffXml("applicationribbon"));
            StringAssert.Contains(ex.Message, "Update is blocked");
        }

        [TestMethod]
        public void RibbonLayerReader_ApplicationRibbon_EmptyStringEntityFallback_ReadsUnmanagedLayer()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    var isEmptyEntity = qe.Criteria.Conditions.Any(c =>
                        c.AttributeName == "entity" && c.Operator == ConditionOperator.Equal && Equals(c.Values[0], string.Empty));
                    if (qe.EntityName == "ribbondiff" && isEmptyEntity)
                    {
                        return new EntityCollection([
                            new Entity("ribbondiff", Guid.NewGuid())
                            {
                                ["difftype"] = new OptionSetValue(0),
                                ["rdx"] = "<CustomAction Id=\"devkit.App.EmptyEntity.CustomAction\" Location=\"Mscrm.Form.{!EntityLogicalName}.MainTab.Save.Controls._children\" Sequence=\"85\" />"
                            }
                        ]);
                    }
                }
                return new EntityCollection();
            };

            var (ok, xml) = RibbonLayerReader.TryReadUnmanagedRibbonLayer(fake.Client, "applicationribbon");
            Assert.IsTrue(ok);
            Assert.IsNotNull(xml);
            StringAssert.Contains(xml, "devkit.App.EmptyEntity.CustomAction");
        }

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://app-ribbon-test.example.invalid");
            public string ConnectedOrgFriendlyName => "AppRibbon Test";
            public string ConnectedOrgUniqueName => "appribbontest";
            public Version ConnectedOrgVersion => new(9, 2);
            public Guid TenantId => Guid.Empty;
            public string EnvironmentId => "test";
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
}
