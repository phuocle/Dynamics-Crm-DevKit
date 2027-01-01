#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using DynamicsCrm.DevKit.Shared.Services;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class SolutionTranslationOperationsTests
{
    private static readonly int[] DefaultProvisionedLcids = [1033, 1066];

    // ── L226.7 / L256.1 / L580.1: Read labels (GetTablesTool.get_labels) ────

    [TestMethod]
    public async Task GetLabels_TableAttributeAndOption_ReturnsLocalizedLabelsAndFiltersByLcid_ReadOnly()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        var entity = BuildSampleAccountMetadata();

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest r when r.LogicalName == "account" => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = entity }
            },
            _ => throw new InvalidOperationException($"Unexpected request: {req.RequestName}")
        };
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;
        fake.OnDelete = (_, _) => writes++;

        var tool = new GetTablesTool(new MetadataService(fake.Client)).WithOrgService(fake.Client);

        // 1. Table-level labels (all LCIDs)
        var tableRes = await tool.get_labels("account");
        Assert.IsFalse(tableRes.IsError == true);
        var tableJson = tableRes.StructuredContent!.Value;
        Assert.AreEqual("table", tableJson.GetProperty("scope").GetString());
        Assert.IsTrue(tableJson.GetProperty("readOnly").GetBoolean());
        var tableLabels = tableJson.GetProperty("displayName").GetProperty("localizedLabels");
        Assert.AreEqual("Account", tableLabels.GetProperty("1033").GetString());
        Assert.AreEqual("Tài khoản", tableLabels.GetProperty("1066").GetString());

        // 2. Attribute-level labels filtered to LCID 1066 only
        var attrRes = await tool.get_labels("account", attributeName: "name", lcids: [1066]);
        Assert.IsFalse(attrRes.IsError == true);
        var attrJson = attrRes.StructuredContent!.Value;
        Assert.AreEqual("attribute", attrJson.GetProperty("scope").GetString());
        var attrLabels = attrJson.GetProperty("displayName").GetProperty("localizedLabels");
        Assert.IsFalse(attrLabels.TryGetProperty("1033", out _));
        Assert.AreEqual("Tên tài khoản", attrLabels.GetProperty("1066").GetString());

        // 3. Option-level labels (picklist option 100000001)
        var optRes = await tool.get_labels("account", attributeName: "devkit_tier", optionValue: 100000001);
        Assert.IsFalse(optRes.IsError == true);
        var optJson = optRes.StructuredContent!.Value;
        Assert.AreEqual("option", optJson.GetProperty("scope").GetString());
        Assert.AreEqual(100000001, optJson.GetProperty("optionValue").GetInt32());
        var optLabels = optJson.GetProperty("displayName").GetProperty("localizedLabels");
        Assert.AreEqual("Gold", optLabels.GetProperty("1033").GetString());
        Assert.AreEqual("Vàng", optLabels.GetProperty("1066").GetString());

        Assert.AreEqual(0, writes);
    }

    // ── L226.7 / L256.1 / L580.1: Update labels (mock example + safety) ─────

    [TestMethod]
    public async Task UpdateLabels_PatchOnly1066WithUnicode_Preserves1033AndOtherComponents_NeverAutoPublishes()
    {
        using var fake = new FakeSdkClient();
        var entity = BuildSampleAccountMetadata();
        var executed = new List<OrganizationRequest>();

        ConfigureSdk(fake, entity, DefaultProvisionedLcids, isAdmin: true, onMutation: req => executed.Add(req));

        var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject
        {
            ["entity_name"] = "account",
            ["labels"] = new JsonObject
            {
                ["1066"] = new JsonObject
                {
                    ["display_name"] = "Tài khoản khách hàng",
                    ["description"] = "Hồ sơ đối tác và khách hàng doanh nghiệp"
                }
            }
        });

        var res = await SolutionTranslationOperations.RunAsync(
            conn, "update_labels", target: "ContosoSolution", entityName: "account",
            payload, () => Task.FromResult(Path.GetTempPath()),
            AcceptConfirmation("confirmUpdateLabels"), CancellationToken.None);

        Assert.IsFalse(res.IsError == true);
        var json = res.StructuredContent!.Value;
        Assert.AreEqual("updated", json.GetProperty("status").GetString());
        Assert.IsFalse(json.GetProperty("published").GetBoolean());

        // Exactly one UpdateEntityRequest and zero publish requests
        Assert.AreEqual(1, executed.Count);
        Assert.IsInstanceOfType(executed[0], typeof(UpdateEntityRequest));
        Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest));

        var updateReq = (UpdateEntityRequest)executed[0];
        Assert.IsTrue(updateReq.MergeLabels);
        Assert.AreEqual("ContosoSolution", updateReq.SolutionUniqueName);

        // LCID 1033 untouched, LCID 1066 updated with Unicode Vietnamese text
        var dispLabels = updateReq.Entity.DisplayName.LocalizedLabels.ToDictionary(l => l.LanguageCode, l => l.Label);
        Assert.AreEqual("Account", dispLabels[1033]);
        Assert.AreEqual("Tài khoản khách hàng", dispLabels[1066]);

        var descLabels = updateReq.Entity.Description.LocalizedLabels.ToDictionary(l => l.LanguageCode, l => l.Label);
        Assert.AreEqual("Customer account record", descLabels[1033]);
        Assert.AreEqual("Hồ sơ đối tác và khách hàng doanh nghiệp", descLabels[1066]);

        // Unrelated attribute & option metadata on entity remain untouched
        var nameAttr = entity.Attributes.First(a => a.LogicalName == "name");
        Assert.AreEqual("Account Name", nameAttr.DisplayName.LocalizedLabels.First(l => l.LanguageCode == 1033).Label);
        Assert.AreEqual("Tên tài khoản", nameAttr.DisplayName.LocalizedLabels.First(l => l.LanguageCode == 1066).Label);
    }

    [TestMethod]
    public async Task UpdateLabels_OptionLevel_UsesUpdateOptionValueRequestAndPreservesBaseLanguage()
    {
        using var fake = new FakeSdkClient();
        var entity = BuildSampleAccountMetadata();
        var executed = new List<OrganizationRequest>();

        ConfigureSdk(fake, entity, DefaultProvisionedLcids, isAdmin: true, onMutation: req => executed.Add(req));

        var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject
        {
            ["attribute_name"] = "devkit_tier",
            ["option_value"] = 100000001,
            ["labels"] = new JsonObject
            {
                ["1066"] = "Hạng Vàng"
            }
        });

        var res = await SolutionTranslationOperations.RunAsync(
            conn, "update_labels", target: null, entityName: "account",
            payload, () => Task.FromResult(Path.GetTempPath()),
            AcceptConfirmation("confirmUpdateLabels"), CancellationToken.None);

        Assert.IsFalse(res.IsError == true);
        Assert.AreEqual(1, executed.Count);
        var optReq = (UpdateOptionValueRequest)executed[0];
        Assert.AreEqual("account", optReq.EntityLogicalName);
        Assert.AreEqual("devkit_tier", optReq.AttributeLogicalName);
        Assert.AreEqual(100000001, optReq.Value);
        Assert.IsTrue(optReq.MergeLabels);
        var optLabels = optReq.Label.LocalizedLabels.ToDictionary(l => l.LanguageCode, l => l.Label);
        Assert.AreEqual("Gold", optLabels[1033]);
        Assert.AreEqual("Hạng Vàng", optLabels[1066]);
    }

    [TestMethod]
    public async Task UpdateLabels_DisabledLcid_BlockedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var entity = BuildSampleAccountMetadata();
        var mutations = 0;

        ConfigureSdk(fake, entity, [1033], isAdmin: true, onMutation: _ => mutations++);

        var conn = CreateBundle(fake);
        var payload = McpPayload.From(new JsonObject
        {
            ["labels"] = new JsonObject { ["1066"] = "Tài khoản" }
        });

        var res = await SolutionTranslationOperations.RunAsync(
            conn, "update_labels", target: null, entityName: "account",
            payload, () => Task.FromResult(Path.GetTempPath()),
            AcceptConfirmation("confirmUpdateLabels"), CancellationToken.None);

        Assert.IsTrue(res.IsError == true);
        Assert.AreEqual(0, mutations);
        Assert.AreEqual("invalid_lcid", res.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task UpdateLabels_DryRun_Cancel_And_NoPermission_ProduceZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var entity = BuildSampleAccountMetadata();
        var mutations = 0;

        ConfigureSdk(fake, entity, DefaultProvisionedLcids, isAdmin: true, onMutation: _ => mutations++);

        var payload = McpPayload.From(new JsonObject
        {
            ["labels"] = new JsonObject { ["1066"] = "Tài khoản mới" }
        });

        // 1. Dry-run
        var dryConn = CreateBundle(fake, dryRun: true);
        var dryRes = await SolutionTranslationOperations.RunAsync(
            dryConn, "update_labels", target: null, entityName: "account",
            payload, () => Task.FromResult(Path.GetTempPath()), null, CancellationToken.None);
        Assert.IsFalse(dryRes.IsError == true);
        Assert.AreEqual("not_executed", dryRes.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(dryRes.StructuredContent!.Value.GetProperty("published").GetBoolean());
        Assert.AreEqual(0, mutations);

        // 2. Cancelled confirmation
        var liveConn = CreateBundle(fake, dryRun: false);
        var cancelRes = await SolutionTranslationOperations.RunAsync(
            liveConn, "update_labels", target: null, entityName: "account",
            payload, () => Task.FromResult(Path.GetTempPath()),
            DeclineConfirmation(), CancellationToken.None);
        Assert.IsFalse(cancelRes.IsError == true);
        Assert.AreEqual("confirmation_declined", cancelRes.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, mutations);

        // 3. Non-admin (no permission)
        ConfigureSdk(fake, entity, DefaultProvisionedLcids, isAdmin: false, onMutation: _ => mutations++);
        var noPermRes = await SolutionTranslationOperations.RunAsync(
            liveConn, "update_labels", target: null, entityName: "account",
            payload, () => Task.FromResult(Path.GetTempPath()),
            AcceptConfirmation("confirmUpdateLabels"), CancellationToken.None);
        Assert.IsTrue(noPermRes.IsError == true);
        Assert.AreEqual(0, mutations);
    }

    // ── L580.2: Round-trip Export -> Validate -> Import ─────────────────────

    [TestMethod]
    public async Task TranslationRoundTrip_ExportValidateImport_TwoLcidsWithUnicode_NeverAutoPublishes()
    {
        var tempDir = CreateTempWorkspace();
        try
        {
            using var fake = new FakeSdkClient();
            var executed = new List<OrganizationRequest>();
            var sampleZip = BuildTranslationZip(
                solutionUniqueName: "ContosoSolution",
                rows:
                [
                    ("account", "DisplayName", "Account", "Tài khoản"),
                    ("account", "Description", "Customer record", "Hồ sơ khách hàng")
                ]);

            ConfigureSdk(fake, BuildSampleAccountMetadata(), DefaultProvisionedLcids, isAdmin: true,
                exportZipBytes: sampleZip, onMutation: req => executed.Add(req));

            var conn = CreateBundle(fake);

            // 1. Export
            var exportPath = Path.Combine(tempDir, "out", "contoso_tr.zip");
            var exportRes = await SolutionTranslationOperations.RunAsync(
                conn, "export_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["output_path"] = exportPath }),
                () => Task.FromResult(tempDir), null, CancellationToken.None);

            Assert.IsFalse(exportRes.IsError == true);
            var exportJson = exportRes.StructuredContent!.Value;
            Assert.AreEqual("exported", exportJson.GetProperty("status").GetString());
            Assert.IsTrue(File.Exists(exportPath));
            Assert.IsTrue(exportJson.GetProperty("hasUnicode").GetBoolean());
            Assert.IsFalse(exportJson.GetProperty("published").GetBoolean());
            CollectionAssert.AreEquivalent(new[] { 1033, 1066 },
                exportJson.GetProperty("lcids").EnumerateArray().Select(e => e.GetInt32()).ToArray());

            // 2. Validate
            var validateRes = await SolutionTranslationOperations.RunAsync(
                conn, "validate_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = exportPath }),
                () => Task.FromResult(tempDir), null, CancellationToken.None);

            Assert.IsFalse(validateRes.IsError == true);
            var valJson = validateRes.StructuredContent!.Value;
            Assert.IsTrue(valJson.GetProperty("isValid").GetBoolean());
            Assert.IsTrue(valJson.GetProperty("hasUnicode").GetBoolean());
            Assert.AreEqual(2, valJson.GetProperty("componentCount").GetInt32());
            Assert.AreEqual(4, valJson.GetProperty("labelCount").GetInt32());

            // 3. Import
            var importRes = await SolutionTranslationOperations.RunAsync(
                conn, "import_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = exportPath }),
                () => Task.FromResult(tempDir),
                AcceptConfirmation("confirmImportTranslation"), CancellationToken.None);

            Assert.IsFalse(importRes.IsError == true);
            var importJson = importRes.StructuredContent!.Value;
            Assert.AreEqual("imported", importJson.GetProperty("status").GetString());
            Assert.IsFalse(importJson.GetProperty("published").GetBoolean());

            Assert.AreEqual(1, executed.Count(r => r is ImportTranslationRequest));
            Assert.IsFalse(executed.Any(r => r is PublishXmlRequest or PublishAllXmlRequest));
        }
        finally
        {
            CleanupTempWorkspace(tempDir);
        }
    }

    [TestMethod]
    public async Task TranslationSafety_CorruptZip_PathTraversal_DisabledLcid_WrongSolution_BlockedWithZeroWrites()
    {
        var tempDir = CreateTempWorkspace();
        try
        {
            using var fake = new FakeSdkClient();
            var mutations = 0;
            ConfigureSdk(fake, BuildSampleAccountMetadata(), [1033], isAdmin: true, onMutation: _ => mutations++);
            var conn = CreateBundle(fake);

            // 1. Corrupt ZIP
            var corruptPath = Path.Combine(tempDir, "corrupt.zip");
            File.WriteAllBytes(corruptPath, Encoding.UTF8.GetBytes("not-a-valid-zip-archive"));
            var corruptRes = await SolutionTranslationOperations.RunAsync(
                conn, "import_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = corruptPath }),
                () => Task.FromResult(tempDir),
                AcceptConfirmation("confirmImportTranslation"), CancellationToken.None);
            Assert.IsTrue(corruptRes.IsError == true);

            // 2. Path traversal on export_translation & import_translation
            var traversalExport = await SolutionTranslationOperations.RunAsync(
                conn, "export_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["output_path"] = @"..\escape.zip" }),
                () => Task.FromResult(tempDir), null, CancellationToken.None);
            Assert.IsTrue(traversalExport.IsError == true);

            var traversalImport = await SolutionTranslationOperations.RunAsync(
                conn, "import_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = @"..\escape.zip" }),
                () => Task.FromResult(tempDir),
                AcceptConfirmation("confirmImportTranslation"), CancellationToken.None);
            Assert.IsTrue(traversalImport.IsError == true);

            // 3. Disabled LCID (ZIP has 1033 + 1066, org only has 1033)
            var disabledLcidPath = Path.Combine(tempDir, "disabled_lcid.zip");
            File.WriteAllBytes(disabledLcidPath, BuildTranslationZip("ContosoSolution",
                [("account", "DisplayName", "Account", "Tài khoản")]));
            var disabledRes = await SolutionTranslationOperations.RunAsync(
                conn, "import_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = disabledLcidPath }),
                () => Task.FromResult(tempDir),
                AcceptConfirmation("confirmImportTranslation"), CancellationToken.None);
            Assert.IsTrue(disabledRes.IsError == true);
            CollectionAssert.Contains(
                disabledRes.StructuredContent!.Value.GetProperty("details").GetProperty("disabledLcids").EnumerateArray().Select(e => e.GetInt32()).ToArray(),
                1066);

            // 4. Wrong/missing solution (package is for OtherSolution, target is ContosoSolution)
            ConfigureSdk(fake, BuildSampleAccountMetadata(), DefaultProvisionedLcids, isAdmin: true, onMutation: _ => mutations++);
            var wrongSolPath = Path.Combine(tempDir, "wrong_solution.zip");
            File.WriteAllBytes(wrongSolPath, BuildTranslationZip("OtherSolution",
                [("account", "DisplayName", "Account", "Tài khoản")]));
            var wrongSolRes = await SolutionTranslationOperations.RunAsync(
                conn, "import_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = wrongSolPath }),
                () => Task.FromResult(tempDir),
                AcceptConfirmation("confirmImportTranslation"), CancellationToken.None);
            Assert.IsTrue(wrongSolRes.IsError == true);

            // 5. Non-existent target solution
            var missingSolRes = await SolutionTranslationOperations.RunAsync(
                conn, "validate_translation", target: "DoesNotExistSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = disabledLcidPath }),
                () => Task.FromResult(tempDir), null, CancellationToken.None);
            Assert.IsTrue(missingSolRes.IsError == true);

            Assert.AreEqual(0, mutations);
        }
        finally
        {
            CleanupTempWorkspace(tempDir);
        }
    }

    [TestMethod]
    public async Task ImportAndExportTranslation_DryRun_Cancel_NoPermission_ZeroWrites()
    {
        var tempDir = CreateTempWorkspace();
        try
        {
            using var fake = new FakeSdkClient();
            var mutations = 0;
            var exportCalls = 0;
            var validZip = BuildTranslationZip("ContosoSolution",
                [("account", "DisplayName", "Account", "Tài khoản")]);
            var zipPath = Path.Combine(tempDir, "valid.zip");
            File.WriteAllBytes(zipPath, validZip);

            ConfigureSdk(fake, BuildSampleAccountMetadata(), DefaultProvisionedLcids, isAdmin: true,
                exportZipBytes: validZip,
                onExport: () => exportCalls++,
                onMutation: _ => mutations++);

            // 1. Export dry-run
            var dryConn = CreateBundle(fake, dryRun: true);
            var exportDry = await SolutionTranslationOperations.RunAsync(
                dryConn, "export_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["output_path"] = Path.Combine(tempDir, "dry.zip") }),
                () => Task.FromResult(tempDir), null, CancellationToken.None);
            Assert.IsFalse(exportDry.IsError == true);
            Assert.AreEqual("not_executed", exportDry.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(0, exportCalls);
            Assert.IsFalse(File.Exists(Path.Combine(tempDir, "dry.zip")));

            // 2. Import dry-run
            var importDry = await SolutionTranslationOperations.RunAsync(
                dryConn, "import_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = zipPath }),
                () => Task.FromResult(tempDir), null, CancellationToken.None);
            Assert.IsFalse(importDry.IsError == true);
            Assert.AreEqual("not_executed", importDry.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsFalse(importDry.StructuredContent!.Value.GetProperty("published").GetBoolean());
            Assert.AreEqual(0, mutations);

            // 3. Import cancelled
            var liveConn = CreateBundle(fake, dryRun: false);
            var importCancel = await SolutionTranslationOperations.RunAsync(
                liveConn, "import_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = zipPath }),
                () => Task.FromResult(tempDir),
                DeclineConfirmation(), CancellationToken.None);
            Assert.IsFalse(importCancel.IsError == true);
            Assert.AreEqual("confirmation_declined", importCancel.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(0, mutations);

            // 4. Import non-admin
            ConfigureSdk(fake, BuildSampleAccountMetadata(), DefaultProvisionedLcids, isAdmin: false,
                onMutation: _ => mutations++);
            var importNoPerm = await SolutionTranslationOperations.RunAsync(
                liveConn, "import_translation", target: "ContosoSolution", entityName: null,
                McpPayload.From(new JsonObject { ["file_path"] = zipPath }),
                () => Task.FromResult(tempDir),
                AcceptConfirmation("confirmImportTranslation"), CancellationToken.None);
            Assert.IsTrue(importNoPerm.IsError == true);
            Assert.AreEqual(0, mutations);
        }
        finally
        {
            CleanupTempWorkspace(tempDir);
        }
    }

    // ── L411.1: Regression test for CLI TaskWebResource RESX & dependencyxml ──

    [TestMethod]
    public async Task TaskWebResource_L411_1_Regression_ResxLanguageCodeAndDependencyXmlPreserved()
    {
        var tempDir = CreateTempWorkspace();
        try
        {
            var resxPath = Path.Combine(tempDir, "Labels.1066.resx");
            File.WriteAllText(resxPath, "<root><data name=\"Greeting\"><value>Xin chào</value></data></root>", Encoding.UTF8);

            var orgAsync = A.Fake<IOrganizationServiceAsync2>();
            Entity? createdWebResource = null;
            var resxUniqueId = Guid.NewGuid();

            A.CallTo(() => orgAsync.ExecuteAsync(A<OrganizationRequest>.That.Matches(r => r is RetrieveProvisionedLanguagesRequest)))
                .Returns(Task.FromResult<OrganizationResponse>(new RetrieveProvisionedLanguagesResponse
                {
                    Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033, 1066 } }
                }));

            A.CallTo(() => orgAsync.CreateAsync(A<Entity>._))
                .Invokes((Entity e) => createdWebResource = e)
                .Returns(Task.FromResult(Guid.NewGuid()));

            A.CallTo(() => orgAsync.RetrieveMultipleAsync(A<QueryBase>._))
                .Returns(Task.FromResult(new EntityCollection([
                    new Entity("webresource", Guid.NewGuid())
                    {
                        ["name"] = "devkit_/strings/Labels.1066.resx",
                        ["displayname"] = "Labels Vietnamese",
                        ["description"] = "Localized strings",
                        ["languagecode"] = 1066,
                        ["webresourceidunique"] = resxUniqueId
                    }
                ])));

            var task = new TaskWebResource(new CommandLineArgs { Version = "1.0.0.0" }, new JsonWebResource { solution = "ContosoSolution" })
            {
                CurrentDirectory = tempDir,
                OrgServiceAsync = orgAsync
            };

            // 1. Verify RESX filename languagecode parsing (Labels.1066.resx -> languagecode = 1066)
            var deployMethod = typeof(TaskWebResource).GetMethod("DeployResolvedWebResourceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var wrFile = new WebResourceFile
            {
                file = resxPath,
                uniquename = "devkit_/strings/Labels.1066.resx",
                displayname = "Labels Vietnamese",
                version = "1.0.0.0"
            };
            await (Task)deployMethod.Invoke(task, [wrFile, Guid.Empty, string.Empty, false])!;

            Assert.IsNotNull(createdWebResource);
            Assert.AreEqual(1066, createdWebResource.GetAttributeValue<int>("languagecode"));
            Assert.AreEqual((int)WebResourceWebResourceType.StringResx, createdWebResource.GetAttributeValue<OptionSetValue>("webresourcetype").Value);

            // 2. Verify dependencyxml generation includes languagecode and libraryUniqueId
            var depXmlMethod = typeof(TaskWebResource).GetMethod("GetDependencyXmlAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var depResult = await (Task<(string dependencyXml, List<string> foundDependencies)>)
                depXmlMethod.Invoke(task, [new List<string> { "devkit_/strings/Labels.1066.resx" }])!;

            StringAssert.Contains(depResult.dependencyXml, "componentType=\"WebResource\"");
            StringAssert.Contains(depResult.dependencyXml, "name=\"devkit_/strings/Labels.1066.resx\"");
            StringAssert.Contains(depResult.dependencyXml, "languagecode=\"1066\"");
            StringAssert.Contains(depResult.dependencyXml, resxUniqueId.ToString());
            CollectionAssert.Contains(depResult.foundDependencies, "devkit_/strings/Labels.1066.resx");
        }
        finally
        {
            CleanupTempWorkspace(tempDir);
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static void ConfigureSdk(
        FakeSdkClient fake,
        EntityMetadata entity,
        int[] provisionedLcids,
        bool isAdmin,
        byte[]? exportZipBytes = null,
        Action? onExport = null,
        Action<OrganizationRequest>? onMutation = null)
    {
        var sol = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "ContosoSolution",
            ["friendlyname"] = "Contoso Solution",
            ["version"] = "1.0.0.0",
            ["ismanaged"] = false
        };

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
            {
                return isAdmin
                    ? new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }])
                    : new EntityCollection([new Entity("role") { ["name"] = "Basic User" }]);
            }
            if (q is QueryExpression qe && qe.EntityName == "solution")
                return new EntityCollection([sol]);
            return new EntityCollection();
        };

        fake.OnExecute = req =>
        {
            switch (req)
            {
                case WhoAmIRequest:
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                case RetrieveProvisionedLanguagesRequest:
                    return new RetrieveProvisionedLanguagesResponse
                    {
                        Results = { ["RetrieveProvisionedLanguages"] = provisionedLcids }
                    };
                case RetrieveEntityRequest r when string.Equals(r.LogicalName, entity.LogicalName, StringComparison.OrdinalIgnoreCase):
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entity } };
                case ExportTranslationRequest:
                    onExport?.Invoke();
                    return new ExportTranslationResponse
                    {
                        Results = { ["ExportTranslationFile"] = exportZipBytes ?? Array.Empty<byte>() }
                    };
                case ImportTranslationRequest:
                case UpdateEntityRequest:
                case UpdateAttributeRequest:
                case UpdateOptionValueRequest:
                case PublishXmlRequest:
                case PublishAllXmlRequest:
                    onMutation?.Invoke(req);
                    return new OrganizationResponse();
                default:
                    throw new InvalidOperationException($"Unexpected SDK request: {req.RequestName}");
            }
        };
    }

    private static EntityMetadata BuildSampleAccountMetadata()
    {
        var entity = new EntityMetadata { LogicalName = "account", SchemaName = "Account", MetadataId = Guid.NewGuid() };
        entity.DisplayName = MakeLabel((1033, "Account"), (1066, "Tài khoản"));
        entity.DisplayCollectionName = MakeLabel((1033, "Accounts"), (1066, "Các tài khoản"));
        entity.Description = MakeLabel((1033, "Customer account record"), (1066, "Bản ghi tài khoản"));

        var nameAttr = new StringAttributeMetadata
        {
            LogicalName = "name",
            SchemaName = "Name",
            MetadataId = Guid.NewGuid(),
            DisplayName = MakeLabel((1033, "Account Name"), (1066, "Tên tài khoản")),
            Description = MakeLabel((1033, "Primary name"), (1066, "Tên chính"))
        };

        var tierAttr = new PicklistAttributeMetadata
        {
            LogicalName = "devkit_tier",
            SchemaName = "devkit_Tier",
            MetadataId = Guid.NewGuid(),
            DisplayName = MakeLabel((1033, "Tier"), (1066, "Hạng")),
            OptionSet = new OptionSetMetadata
            {
                IsGlobal = false,
                Options =
                {
                    new OptionMetadata(MakeLabel((1033, "Gold"), (1066, "Vàng")), 100000001)
                    {
                        Description = MakeLabel((1033, "Top tier"), (1066, "Hạng cao nhất"))
                    },
                    new OptionMetadata(MakeLabel((1033, "Silver"), (1066, "Bạc")), 100000002)
                }
            }
        };

        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!
            .SetValue(entity, new AttributeMetadata[] { nameAttr, tierAttr });
        return entity;
    }

    private static Label MakeLabel(params (int Lcid, string Text)[] entries)
    {
        var label = new Label();
        foreach (var (lcid, text) in entries)
            label.LocalizedLabels.Add(new LocalizedLabel(text, lcid));
        if (entries.Length > 0)
            label.UserLocalizedLabel = new LocalizedLabel(entries[0].Text, entries[0].Lcid);
        return label;
    }

    private static byte[] BuildTranslationZip(
        string solutionUniqueName,
        IEnumerable<(string Entity, string LabelType, string En1033, string Vi1066)> rows)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var ctEntry = archive.CreateEntry("[Content_Types].xml");
            using (var w = new StreamWriter(ctEntry.Open(), new UTF8Encoding(false)))
            {
                w.Write("<?xml version=\"1.0\" encoding=\"utf-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/octet-stream\" /></Types>");
            }

            var trEntry = archive.CreateEntry("CrmTranslations.xml");
            using (var w = new StreamWriter(trEntry.Open(), new UTF8Encoding(false)))
            {
                var sb = new StringBuilder();
                sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
                sb.Append("<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\" xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\">");
                sb.Append("<Worksheet ss:Name=\"Information\"><Table>");
                sb.Append($"<Row><Cell><Data ss:Type=\"String\">UniqueName</Data></Cell><Cell><Data ss:Type=\"String\">{solutionUniqueName}</Data></Cell></Row>");
                sb.Append("</Table></Worksheet>");
                sb.Append("<Worksheet ss:Name=\"Localized Labels\"><Table>");
                sb.Append("<Row><Cell><Data ss:Type=\"String\">Entity</Data></Cell><Cell><Data ss:Type=\"String\">Object Id</Data></Cell><Cell><Data ss:Type=\"String\">Label</Data></Cell><Cell><Data ss:Type=\"String\">1033</Data></Cell><Cell><Data ss:Type=\"String\">1066</Data></Cell></Row>");
                foreach (var r in rows)
                {
                    sb.Append($"<Row><Cell><Data ss:Type=\"String\">{r.Entity}</Data></Cell><Cell><Data ss:Type=\"String\">{Guid.NewGuid():D}</Data></Cell><Cell><Data ss:Type=\"String\">{r.LabelType}</Data></Cell><Cell><Data ss:Type=\"String\">{r.En1033}</Data></Cell><Cell><Data ss:Type=\"String\">{r.Vi1066}</Data></Cell></Row>");
                }
                sb.Append("</Table></Worksheet></Workbook>");
                w.Write(sb.ToString());
            }
        }
        return ms.ToArray();
    }

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptConfirmation(string field) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [field] = JsonDocument.Parse("true").RootElement
            }
        });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> DeclineConfirmation() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

    private static string CreateTempWorkspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"devkit-tr-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempWorkspace(string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://tr-test.example.invalid");
        public string ConnectedOrgFriendlyName => "TR Test";
        public string ConnectedOrgUniqueName => "trtest";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}
