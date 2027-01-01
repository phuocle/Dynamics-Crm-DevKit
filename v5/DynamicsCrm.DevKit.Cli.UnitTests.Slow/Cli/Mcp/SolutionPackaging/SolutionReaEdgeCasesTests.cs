#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
using DynamicsCrm.DevKit.Cli.Mcp.Resources;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Plugin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.SolutionPackaging;

[TestClass]
public sealed class SolutionReaEdgeCasesTests
{
    [TestMethod]
    public void SchemaParityExtractor_ExtractsCustomManyToManyAndOptionColorsForOobOverrides()
    {
        var solId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var positionEntityId = Guid.NewGuid();
        var benefitEntityId = Guid.NewGuid();
        var holidayEntityId = Guid.NewGuid();
        var statusCodeAttrId = Guid.NewGuid();
        var stateCodeAttrId = Guid.NewGuid();

        var customNn = new ManyToManyRelationshipMetadata
        {
            SchemaName = "abix_benefit_holiday",
            IntersectEntityName = "abix_benefit_holiday",
            Entity1LogicalName = "abix_benefit",
            Entity2LogicalName = "abix_holiday"
        };
        typeof(RelationshipMetadataBase).GetProperty("IsCustomRelationship")!.SetValue(customNn, true);

        var oobNn = new ManyToManyRelationshipMetadata
        {
            SchemaName = "system_oob_nn",
            IntersectEntityName = "system_oob_nn",
            Entity1LogicalName = "abix_benefit",
            Entity2LogicalName = "position"
        };
        typeof(RelationshipMetadataBase).GetProperty("IsCustomRelationship")!.SetValue(oobNn, false);

        var statusCodeMeta = new StatusAttributeMetadata
        {
            LogicalName = "statuscode",
            SchemaName = "StatusCode",
            MetadataId = statusCodeAttrId,
            DisplayName = new Label("Status", 1033),
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None),
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new StatusOptionMetadata(1, 0) { Label = new Label("Active", 1033), Color = "#00FF00" },
                new StatusOptionMetadata(2, 1) { Label = new Label("Inactive", 1033), Color = "#808080" }
            })
        };

        var stateCodeMeta = new StateAttributeMetadata
        {
            LogicalName = "statecode",
            SchemaName = "StateCode",
            MetadataId = stateCodeAttrId,
            DisplayName = new Label("State", 1033),
            RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.SystemRequired),
            OptionSet = new OptionSetMetadata(new OptionMetadataCollection
            {
                new StateOptionMetadata { Value = 0, Label = new Label("Active", 1033), Color = "#00FF00" },
                new StateOptionMetadata { Value = 1, Label = new Label("Inactive", 1033), Color = "#808080" }
            })
        };

        var positionMeta = new EntityMetadata { LogicalName = "position", SchemaName = "Position" };
        typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(positionMeta, false);
        typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(positionMeta, new AttributeMetadata[] { stateCodeMeta, statusCodeMeta });

        var benefitMeta = new EntityMetadata { LogicalName = "abix_benefit", SchemaName = "abix_Benefit" };
        typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(benefitMeta, true);
        typeof(EntityMetadata).GetProperty("ManyToManyRelationships")!.SetValue(benefitMeta, new[] { customNn, oobNn });

        var holidayMeta = new EntityMetadata { LogicalName = "abix_holiday", SchemaName = "abix_Holiday" };
        typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(holidayMeta, true);
        typeof(EntityMetadata).GetProperty("ManyToManyRelationships")!.SetValue(holidayMeta, new[] { customNn });

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "publisher" && id == pubId)
                return new Entity("publisher", pubId) { ["uniquename"] = "abix", ["friendlyname"] = "ABIX", ["customizationprefix"] = "abix" };
            return new Entity(entity, id);
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solutioncomponent")
            {
                return new EntityCollection(
                [
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = positionEntityId, ["componenttype"] = new OptionSetValue(1) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = benefitEntityId, ["componenttype"] = new OptionSetValue(1) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = holidayEntityId, ["componenttype"] = new OptionSetValue(1) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = stateCodeAttrId, ["componenttype"] = new OptionSetValue(2) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = statusCodeAttrId, ["componenttype"] = new OptionSetValue(2) }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest re)
            {
                Assert.IsTrue(re.EntityFilters.HasFlag(EntityFilters.Relationships), "SchemaParityExtractor must request EntityFilters.Relationships.");
                var meta = re.MetadataId == positionEntityId ? positionMeta
                    : re.MetadataId == benefitEntityId ? benefitMeta
                    : holidayMeta;
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = meta;
                return resp;
            }
            return new OrganizationResponse();
        };

        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_parity_edge_" + Guid.NewGuid().ToString("N"));
        try
        {
            var sourceSol = new Entity("solution", solId)
            {
                ["uniquename"] = "AbixManaged",
                ["publisherid"] = new EntityReference("publisher", pubId)
            };

            var summary = SchemaParityExtractor.Extract(fake.Client, sourceSol, tempDir);

            Assert.AreEqual(1, summary.CustomManyToManyRelationshipsCount, "Custom N:N must be deduplicated across both tables and exclude OOB N:N.");
            Assert.AreEqual(2, summary.ExplicitAttributeOverridesCount);
            Assert.IsNotNull(summary.ChecklistPath);
            Assert.IsTrue(File.Exists(summary.ChecklistPath!));

            var doc = JsonNode.Parse(File.ReadAllText(summary.ChecklistPath!))!.AsObject();
            var nnArr = doc["manyToManyRelationships"]!.AsArray();
            Assert.AreEqual(1, nnArr.Count);
            Assert.AreEqual("abix_benefit_holiday", nnArr[0]!["schemaName"]!.GetValue<string>());
            Assert.AreEqual("abix_benefit", nnArr[0]!["entity1LogicalName"]!.GetValue<string>());
            Assert.AreEqual("abix_holiday", nnArr[0]!["entity2LogicalName"]!.GetValue<string>());

            var positionEntry = doc["entities"]!.AsArray()
                .First(e => e!["logicalName"]!.GetValue<string>() == "position")!.AsObject();
            var statusOverride = positionEntry["explicitOobAttributeOverrides"]!.AsArray()
                .First(o => o!["logicalName"]!.GetValue<string>() == "statuscode")!.AsObject();
            Assert.AreEqual("Status", statusOverride["displayName"]!.GetValue<string>());
            var opts = statusOverride["options"]!.AsArray();
            Assert.AreEqual(2, opts.Count);
            Assert.AreEqual("#00FF00", opts[0]!["color"]!.GetValue<string>());
            Assert.AreEqual("#808080", opts[1]!["color"]!.GetValue<string>());
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void PluginReversePlan_ForPluginPackage_DocumentsExcludefilesDll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_pkg_plan_" + Guid.NewGuid().ToString("N"));
        try
        {
            var pkgExtracted = new PluginExtractResult(
                AssemblyId: Guid.NewGuid(),
                Name: "Abix.Plugins",
                Version: "1.0.0.0",
                SourceType: 1,
                IsPackage: true,
                IsolationMode: 2,
                PrimaryDllBytes: [1, 2, 3],
                PrimaryDllFileName: "Abix.Plugins.dll",
                NupkgBytes: [4, 5, 6],
                NugetDependencies: [],
                Types: []);

            var mdPath = PluginReversePipeline.SaveReverseWorkspace(
                pkgExtracted, tempDir, "Abix.slnx", targetEnv: "DEV2", targetSolutionName: "AbixUnmanaged");
            var md = File.ReadAllText(mdPath);

            StringAssert.Contains(md, "componenttype=10041");
            StringAssert.Contains(md, "excludefiles");
            StringAssert.Contains(md, "\"Abix.Plugins.dll\"");
            StringAssert.Contains(md, ".nupkg");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void SmartGuidScanner_RemapsFormXmlQuickFormId_GridControlsJson_AndWebResourceJs()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_guid_edge_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var oldFormId = Guid.Parse("11111111-1111-1111-1111-111111111111");
            var newFormId = Guid.Parse("22222222-2222-2222-2222-222222222222");
            var oldViewId = Guid.Parse("33333333-3333-3333-3333-333333333333");
            var newViewId = Guid.Parse("44444444-4444-4444-4444-444444444444");

            var idMap = new IdMapStore();
            idMap.Record(oldFormId, newFormId, "systemform", "contact.employee_simple_update");
            idMap.Record(oldViewId, newViewId, "savedquery", "abix_child.active");

            var formPath = Path.Combine(tempDir, "bank_main.xml");
            File.WriteAllText(formPath, $"<form><parameters><QuickFormId>{{{oldFormId:D}}}</QuickFormId></parameters></form>");

            var gridPath = Path.Combine(tempDir, "grid-controls.json");
            File.WriteAllText(gridPath, $"{{\"ChildItems\":[{{\"ViewId\":\"{oldViewId:D}\"}}]}}");

            var jsPath = Path.Combine(tempDir, "bank.js");
            File.WriteAllText(jsPath, $"const FORM_ID_EMPLOYEE_SIMPLE_UPDATE = \"{oldFormId:D}\";");

            var report = SmartGuidScanner.RewriteDirectory(tempDir, idMap, extensions: null, workspaceRoot: tempDir);

            Assert.AreEqual(3, report.FilesWithHits);
            Assert.AreEqual(3, report.TotalHits);
            Assert.AreEqual(3, report.FilesModified);
            StringAssert.Contains(File.ReadAllText(formPath), newFormId.ToString("D"));
            StringAssert.Contains(File.ReadAllText(gridPath), newViewId.ToString("D"));
            StringAssert.Contains(File.ReadAllText(jsPath), newFormId.ToString("D"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void SolutionReaGuideAndPrompt_DocumentAllSixEdgeCases()
    {
        var guide = InstructionResources.SolutionReaGuide();
        var prompt = DevKitPrompts.SolutionRea("PROD", "DEV2", "AbixManaged", "AbixUnmanaged");

        foreach (var expected in new[]
        {
            "Option `Color`",
            "AddSolutionComponent",
            "ManyToManyRelationships",
            "<RelationshipName>",
            "do_not_include_subcomponents=false",
            "Active MissingDependencies",
            "<QuickFormId>",
            "FormComponentControl",
            "ChildItems",
            "<NavBarByRelationshipItem>",
            "componenttype=10041",
            "excludefiles",
            "onClickEventType=None",
            "visibilityType=None"
        })
        {
            StringAssert.Contains(guide, expected, $"solution_rea_guide.md must document '{expected}'.");
        }

        foreach (var expected in new[]
        {
            "ManyToManyRelationships",
            "AddSolutionComponent",
            "<RelationshipName>",
            "<NavBarByRelationshipItem>",
            "<QuickFormId>",
            "FormComponentControl",
            "ChildItems",
            "componenttype=10041",
            "excludefiles",
            "do_not_include_subcomponents=false",
            "Active MissingDependencies",
            "onClickEventType=None",
            "visibilityType=None"
        })
        {
            StringAssert.Contains(prompt, expected, $"solution_rea prompt must document '{expected}'.");
        }
    }

    [TestMethod]
    public async Task SolutionReaGuideAndPrompt_EnforceTokenBudgetBatchingAndCompactPromptSize()
    {
        // 1. token_budget_and_batching section exists and loads cleanly via read_instruction
        var tool = new ReadInstructionTool();
        var sectionRes = await tool.read_instruction(
            JsonValue.Create("docs://solution_rea_guide"),
            JsonValue.Create("token_budget_and_batching"));
        Assert.IsFalse(sectionRes.IsError == true, sectionRes.StructuredContent?.GetRawText());
        var sectionContent = sectionRes.StructuredContent!.Value.GetProperty("content").GetString() ?? "";

        StringAssert.Contains(sectionContent, "payload.items[]");
        StringAssert.Contains(sectionContent, "manage_schema(resource='column'");
        StringAssert.Contains(sectionContent, "manage_commanding(resource='command'");
        StringAssert.Contains(sectionContent, "publish: false");
        StringAssert.Contains(sectionContent, "> 10 KB");
        StringAssert.Contains(sectionContent, "attribute_names");
        StringAssert.Contains(sectionContent, ".env");

        // 2. Both section batches referenced in prompt Step 1 load cleanly within ReadInstructionTool's 16 KB limit
        var batch1 = await tool.read_instruction(
            JsonValue.Create("docs://solution_rea_guide"),
            JsonValue.Create("preflight_gate, checkpoint_layout, token_budget_and_batching, hard_limitations"));
        Assert.IsFalse(batch1.IsError == true, batch1.StructuredContent?.GetRawText());

        var batch2 = await tool.read_instruction(
            JsonValue.Create("docs://solution_rea_guide"),
            JsonValue.Create("replay_order, final_verification_gate"));
        Assert.IsFalse(batch2.IsError == true, batch2.StructuredContent?.GetRawText());

        // 3. Rendered solution_rea prompt is <= 6,144 bytes (6 KB) and retains all mandatory gates
        var prompt = DevKitPrompts.SolutionRea("PROD", "DEV2", "ContosoManaged", "ContosoUnmanaged");
        var promptBytes = Encoding.UTF8.GetByteCount(prompt);
        Assert.IsTrue(promptBytes <= 6144, $"Rendered solution_rea prompt must be <= 6,144 bytes, got {promptBytes} bytes.");

        var promptFullOpts = DevKitPrompts.SolutionRea(
            "PROD", "DEV2", "ContosoManaged", "ContosoUnmanaged",
            decompile_pcf: "true", include_seed_data: "con_config");
        var promptFullBytes = Encoding.UTF8.GetByteCount(promptFullOpts);
        Assert.IsTrue(promptFullBytes <= 6144, $"Rendered solution_rea prompt (with optional flags) must be <= 6,144 bytes, got {promptFullBytes} bytes.");

        foreach (var gate in new[]
        {
            "token_budget_and_batching",
            "payload.items[]",
            "manage_schema(resource='column'",
            "manage_commanding(resource='command'",
            "rea_preflight",
            "SolutionPackager",
            "99-diff-and-gap-report.md",
            "Strict Evidence-Only Rule"
        })
        {
            StringAssert.Contains(prompt, gate, $"Compact solution_rea prompt must retain mandatory gate '{gate}'.");
        }
    }
}
