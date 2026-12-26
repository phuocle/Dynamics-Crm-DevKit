#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging;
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
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.SolutionPackaging;

[TestClass]
public sealed class MiniSolutionZipBuilderTests
{
    private static MiniSolutionMetadata CreateMetadata(string uniqueName = "devkit_rea_tmp_test01") =>
        new(
            UniqueName: uniqueName,
            DisplayName: "DevKit & REA <Temp>",
            Version: "1.0.0.0",
            Publisher: new MiniSolutionPublisher("contosopub", "Contoso & Co", "con", 10000));

    [TestMethod]
    public void BuildCanvasAppZip_ProducesValidUnmanagedZipWithForwardSlashes()
    {
        var msappBytes = Encoding.UTF8.GetBytes("FAKE_MSAPP_ZIP_PAYLOAD");
        var zipBytes = MiniSolutionZipBuilder.BuildCanvasAppZip(
            CreateMetadata(),
            canvasAppName: "con_orderdialog_a1b2c",
            displayName: "Order & Approval Page",
            canvasAppType: 2,
            msappBytes: msappBytes,
            databaseReferencesJson: "{\"default.cds\":{}}",
            connectionReferencesJson: "{}",
            description: "Custom page for order approval");

        using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var names = archive.Entries.Select(e => e.FullName).ToList();

        CollectionAssert.Contains(names, "[Content_Types].xml");
        CollectionAssert.Contains(names, "solution.xml");
        CollectionAssert.Contains(names, "customizations.xml");
        CollectionAssert.Contains(names, "CanvasApps/con_orderdialog_a1b2c_DocumentUri.msapp");
        Assert.IsTrue(names.All(n => !n.Contains('\\')));

        var contentTypesDoc = ReadXml(archive, "[Content_Types].xml");
        var extensions = contentTypesDoc.Descendants().Select(e => e.Attribute("Extension")?.Value).Where(v => v != null).ToList();
        CollectionAssert.Contains(extensions, "xml");
        CollectionAssert.Contains(extensions, "msapp");

        var solutionDoc = ReadXml(archive, "solution.xml");
        Assert.AreEqual("0", solutionDoc.Descendants("Managed").Single().Value);
        Assert.AreEqual("devkit_rea_tmp_test01", solutionDoc.Descendants("UniqueName").First().Value);
        Assert.AreEqual("con", solutionDoc.Descendants("CustomizationPrefix").Single().Value);
        var rootComp = solutionDoc.Descendants("RootComponent").Single();
        Assert.AreEqual("300", rootComp.Attribute("type")?.Value);
        Assert.AreEqual("con_orderdialog_a1b2c", rootComp.Attribute("schemaName")?.Value);

        var custDoc = ReadXml(archive, "customizations.xml");
        var canvasApp = custDoc.Descendants("CanvasApp").Single();
        Assert.AreEqual("con_orderdialog_a1b2c", canvasApp.Element("Name")?.Value);
        Assert.AreEqual("2", canvasApp.Element("CanvasAppType")?.Value);
    }

    [TestMethod]
    public void BuildPcfControlZip_PackagesManifestAndAssetsCleanly()
    {
        var manifestXml = "<manifest><control namespace=\"Contoso\" constructor=\"TagPicker\" version=\"1.0.0\" /></manifest>";
        var zipBytes = MiniSolutionZipBuilder.BuildPcfControlZip(
            CreateMetadata(),
            controlUniqueName: "con_Contoso.TagPicker",
            manifestXml: manifestXml,
            controlAssets:
            [
                new MiniSolutionPayloadFile("bundle.js", Encoding.UTF8.GetBytes("console.log('pcf');")),
                new MiniSolutionPayloadFile("css\\styles.css", Encoding.UTF8.GetBytes(".tag { color: red; }"))
            ]);

        using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var names = archive.Entries.Select(e => e.FullName).ToList();

        CollectionAssert.Contains(names, "Controls/con_Contoso.TagPicker/ControlManifest.xml");
        CollectionAssert.Contains(names, "Controls/con_Contoso.TagPicker/bundle.js");
        CollectionAssert.Contains(names, "Controls/con_Contoso.TagPicker/css/styles.css");

        var contentTypesDoc = ReadXml(archive, "[Content_Types].xml");
        var extensions = contentTypesDoc.Descendants().Select(e => e.Attribute("Extension")?.Value).Where(v => v != null).ToList();
        CollectionAssert.Contains(extensions, "js");
        CollectionAssert.Contains(extensions, "css");

        var solutionDoc = ReadXml(archive, "solution.xml");
        Assert.AreEqual("66", solutionDoc.Descendants("RootComponent").Single().Attribute("type")?.Value);

        var custDoc = ReadXml(archive, "customizations.xml");
        Assert.AreEqual("con_Contoso.TagPicker", custDoc.Descendants("CustomControl").Single().Element("Name")?.Value);
    }

    [TestMethod]
    public void BuildCustomConnectorZip_PackagesOpenApiConnectionParamsAndPolicy()
    {
        var zipBytes = MiniSolutionZipBuilder.BuildCustomConnectorZip(
            CreateMetadata(),
            connectorName: "con_erp_api",
            displayName: "Contoso ERP API",
            openApiDefinitionJson: "{\"swagger\":\"2.0\"}",
            connectionParametersJson: "{\"token\":{}}",
            policyTemplateInstancesJson: "[]");

        using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var names = archive.Entries.Select(e => e.FullName).ToList();

        CollectionAssert.Contains(names, "Connectors/con_erp_api_openapidefinition.json");
        CollectionAssert.Contains(names, "Connectors/con_erp_api_connectionparameters.json");
        CollectionAssert.Contains(names, "Connectors/con_erp_api_policytemplateinstances.json");

        var solutionDoc = ReadXml(archive, "solution.xml");
        Assert.AreEqual("372", solutionDoc.Descendants("RootComponent").Single().Attribute("type")?.Value);

        var custDoc = ReadXml(archive, "customizations.xml");
        Assert.AreEqual("con_erp_api", custDoc.Descendants("Connector").Single().Element("name")?.Value);
    }

    [TestMethod]
    [DataRow("../evil.xml")]
    [DataRow("Controls/../../secret.txt")]
    [DataRow("/etc/passwd")]
    [DataRow("C:\\Windows\\system.ini")]
    [DataRow("solution.xml")]
    [DataRow("customizations.xml")]
    [DataRow("[Content_Types].xml")]
    [DataRow("")]
    public void NormalizeAndValidateEntryPath_RejectsTraversalRootedAndReservedPaths(string badPath)
    {
        Assert.Throws<ArgumentException>(() => MiniSolutionZipBuilder.NormalizeAndValidateEntryPath(badPath));
    }

    [TestMethod]
    public void NormalizeAndValidateEntryPath_NormalizesBackslashesToForwardSlashes()
    {
        var normalized = MiniSolutionZipBuilder.NormalizeAndValidateEntryPath("Controls\\con_MyControl\\css\\app.css");
        Assert.AreEqual("Controls/con_MyControl/css/app.css", normalized);
    }

    [TestMethod]
    public async Task ImportAsync_WithTempSolution_AttachesComponentsAndAutoDeletesTempSolution()
    {
        var tempSolName = MiniSolutionZipBuilder.GenerateTempSolutionUniqueName();
        var tempSolId = Guid.NewGuid();
        var importedAppId = Guid.NewGuid();
        var tempSolutionExists = false;
        ImportSolutionRequest? capturedImport = null;
        var addedComponents = new List<AddSolutionComponentRequest>();
        var deletedRecords = new List<(string EntityName, Guid Id)>();

        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is ImportSolutionRequest importReq)
            {
                capturedImport = importReq;
                tempSolutionExists = true;
                return new ImportSolutionResponse();
            }

            if (req is AddSolutionComponentRequest addReq)
            {
                addedComponents.Add(addReq);
                return new AddSolutionComponentResponse();
            }

            throw new InvalidOperationException($"Unexpected request: {req.GetType().Name}");
        };

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                var requestedName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString();
                if (string.Equals(requestedName, "ContosoUnmanaged", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
                if (!tempSolutionExists || !string.Equals(requestedName, tempSolName, StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection();

                return new EntityCollection(
                [
                    new Entity("solution", tempSolId)
                    {
                        ["uniquename"] = tempSolName,
                        ["ismanaged"] = false
                    }
                ]);
            }

            if (qe.EntityName == "solutioncomponent")
            {
                return new EntityCollection(
                [
                    new Entity("solutioncomponent", Guid.NewGuid())
                    {
                        ["componenttype"] = new OptionSetValue(MiniSolutionZipBuilder.CanvasAppComponentType),
                        ["objectid"] = importedAppId
                    }
                ]);
            }

            return new EntityCollection();
        };

        fake.OnDelete = (entityName, id) =>
        {
            deletedRecords.Add((entityName, id));
            if (entityName == "solution" && id == tempSolId)
                tempSolutionExists = false;
        };

        var zipBytes = MiniSolutionZipBuilder.BuildCanvasAppZip(
            CreateMetadata(tempSolName), "con_page_12345", "My Page", 2, Encoding.UTF8.GetBytes("MSAPP"));

        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var result = await MiniSolutionImporter.ImportAsync(
            ctx, fake.Client, zipBytes, tempSolutionUniqueName: tempSolName, targetSolutionUniqueName: "ContosoUnmanaged");

        Assert.IsTrue(result.Success, result.ErrorMessage);
        Assert.IsNotNull(capturedImport);
        Assert.IsTrue(capturedImport!.OverwriteUnmanagedCustomizations);
        Assert.IsFalse(capturedImport.HoldingSolution);
        Assert.IsFalse(capturedImport.ConvertToManaged);

        Assert.AreEqual(1, result.ComponentsAttachedToTarget);
        Assert.HasCount(1, addedComponents);
        Assert.AreEqual(importedAppId, addedComponents[0].ComponentId);
        Assert.AreEqual(MiniSolutionZipBuilder.CanvasAppComponentType, addedComponents[0].ComponentType);
        Assert.AreEqual("ContosoUnmanaged", addedComponents[0].SolutionUniqueName);

        Assert.IsTrue(result.TempSolutionDeleted);
        Assert.HasCount(1, deletedRecords);
        Assert.AreEqual(("solution", tempSolId), deletedRecords[0]);
        Assert.IsEmpty(result.Warnings);
    }

    [TestMethod]
    public async Task ImportAsync_TempSolutionIsManaged_RefusesDeleteAndReturnsPartialFailure()
    {
        var tempSolId = Guid.NewGuid();
        var deleteCalled = false;
        var imported = false;

        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is ImportSolutionRequest)
            {
                imported = true;
                return new ImportSolutionResponse();
            }
            if (req is AddSolutionComponentRequest)
                return new AddSolutionComponentResponse();
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                var requestedName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString();
                if (string.Equals(requestedName, "ContosoUnmanaged", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
                if (imported)
                    return new EntityCollection(
                    [
                        new Entity("solution", tempSolId)
                        {
                            ["uniquename"] = "devkit_rea_tmp_managed",
                            ["ismanaged"] = true
                        }
                    ]);
            }
            if (qe.EntityName == "solutioncomponent")
            {
                return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid())
                {
                    ["componenttype"] = new OptionSetValue(300),
                    ["objectid"] = new Guid("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")
                }]);
            }
            return new EntityCollection();
        };

        fake.OnDelete = (_, _) => deleteCalled = true;

        var zipBytes = MiniSolutionZipBuilder.BuildCanvasAppZip(
            CreateMetadata("devkit_rea_tmp_managed"), "con_page_12345", "My Page", 2, Encoding.UTF8.GetBytes("MSAPP"));

        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var result = await MiniSolutionImporter.ImportAsync(
            ctx, fake.Client, zipBytes, tempSolutionUniqueName: "devkit_rea_tmp_managed", targetSolutionUniqueName: "ContosoUnmanaged");

        Assert.IsFalse(result.Success);
        Assert.IsFalse(deleteCalled);
        Assert.IsFalse(result.TempSolutionDeleted);
        Assert.IsTrue(result.Warnings.Any(w => w.Contains("ismanaged=true", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task ImportAsync_ImportFailure_ReturnsErrorAndReadsImportJobData()
    {
        using var fake = new FakeSdkClient();
        fake.OnExecute = _ => throw new InvalidOperationException("Simulated Dataverse import failure.");
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("importjob", entityName);
            return new Entity("importjob", id) { ["data"] = "<importexportxml><error>Missing dependency</error></importexportxml>" };
        };

        var zipBytes = MiniSolutionZipBuilder.BuildCanvasAppZip(
            CreateMetadata(), "con_page_12345", "My Page", 2, Encoding.UTF8.GetBytes("MSAPP"));

        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var result = await MiniSolutionImporter.ImportAsync(ctx, fake.Client, zipBytes);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.ErrorMessage, "Simulated Dataverse import failure");
        StringAssert.Contains(result.ImportJobData, "Missing dependency");
    }

    [TestMethod]
    public async Task ImportAsync_AttachFailure_PreservesTempContainerAndReportsPartialFailureWithJobId()
    {
        var tempSolName = "devkit_rea_tmp_attachfail";
        var tempSolId = Guid.NewGuid();
        var importedAppId = Guid.NewGuid();
        var imported = false;
        var deleteCalled = false;

        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is ImportSolutionRequest)
            {
                imported = true;
                return new ImportSolutionResponse();
            }
            if (req is AddSolutionComponentRequest)
                throw new InvalidOperationException("Simulated AddExistingComponent failure");
            throw new InvalidOperationException($"Unexpected: {req.GetType().Name}");
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                var requestedName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString();
                if (string.Equals(requestedName, "ContosoUnmanaged", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
                if (imported && string.Equals(requestedName, tempSolName, StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", tempSolId) { ["uniquename"] = tempSolName, ["ismanaged"] = false }]);
            }
            if (qe.EntityName == "solutioncomponent")
            {
                return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid())
                {
                    ["componenttype"] = new OptionSetValue(300),
                    ["objectid"] = importedAppId
                }]);
            }
            return new EntityCollection();
        };
        fake.OnDelete = (_, _) => deleteCalled = true;

        var zipBytes = MiniSolutionZipBuilder.BuildCanvasAppZip(
            CreateMetadata(tempSolName), "con_page_fail", "My Page", 2, Encoding.UTF8.GetBytes("MSAPP"));

        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var result = await MiniSolutionImporter.ImportAsync(
            ctx, fake.Client, zipBytes, tempSolutionUniqueName: tempSolName, targetSolutionUniqueName: "ContosoUnmanaged");

        Assert.IsFalse(result.Success, "Attach failure must return Success=false (partial failure).");
        Assert.IsFalse(deleteCalled, "Temp container MUST be preserved for recovery when attach fails.");
        Assert.IsFalse(result.TempSolutionDeleted);
        Assert.AreEqual(0, result.ComponentsAttachedToTarget);
        StringAssert.Contains(result.ErrorMessage, result.ImportJobId.ToString("D"));
    }

    [TestMethod]
    public async Task ImportAsync_BlocksPreExistingTemp_SameTargetName_DeclinedApproval_And_InvalidZip_ZeroExecutes()
    {
        var executeCalls = 0;
        var deleteCalls = 0;
        var tempSolName = "devkit_rea_tmp_guard";

        using var fake = new FakeSdkClient();
        fake.OnExecute = _ => { executeCalls++; return new ImportSolutionResponse(); };
        fake.OnDelete = (_, _) => deleteCalls++;
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = tempSolName, ["ismanaged"] = false }]);
            return new EntityCollection();
        };

        var validZip = MiniSolutionZipBuilder.BuildCanvasAppZip(
            CreateMetadata(tempSolName), "con_page_guard", "My Page", 2, Encoding.UTF8.GetBytes("MSAPP"));

        // 1. Temp name == Target name
        var ctxBypass = new McpExecutionContext(false, bypassElicitation: true);
        var r1 = await MiniSolutionImporter.ImportAsync(ctxBypass, fake.Client, validZip, tempSolName, tempSolName);
        Assert.IsFalse(r1.Success);

        // 2. Pre-existing temp solution
        var r2 = await MiniSolutionImporter.ImportAsync(ctxBypass, fake.Client, validZip, tempSolName, "ContosoUnmanaged");
        Assert.IsFalse(r2.Success);
        StringAssert.Contains(r2.ErrorMessage, "already exists before import");

        // 3. Declined interactive approval (P1-02)
        var ctxStrict = new McpExecutionContext(false, bypassElicitation: false);
        Task<ModelContextProtocol.Protocol.ElicitResult> Decline(ModelContextProtocol.Protocol.ElicitRequestParams _, CancellationToken __)
            => Task.FromResult(new ModelContextProtocol.Protocol.ElicitResult { Action = "decline" });
        var r3 = await MiniSolutionImporter.ImportAsync(ctxStrict, fake.Client, validZip, tempSolName, "ContosoUnmanaged", askUser: Decline);
        Assert.IsFalse(r3.Success);
        StringAssert.Contains(r3.ErrorMessage, "not approved");

        // 4. Invalid/corrupt ZIP (P1-02 / P2-06)
        var r4 = await MiniSolutionImporter.ImportAsync(ctxBypass, fake.Client, Encoding.UTF8.GetBytes("NOT_A_ZIP"), tempSolName, "ContosoUnmanaged");
        Assert.IsFalse(r4.Success);

        Assert.AreEqual(0, executeCalls, "All guarded/declined/invalid cases must perform ZERO Execute calls.");
        Assert.AreEqual(0, deleteCalls, "All guarded/declined/invalid cases must perform ZERO Delete calls.");
    }

    [TestMethod]
    public async Task ImportAsync_R2_05_TargetMembershipReadbackMissing_PreservesTempAndFails_And_MissingTargetBlocked()
    {
        var tempSolName = "devkit_rea_tmp_r205";
        var tempSolId = Guid.NewGuid();
        var targetSolId = Guid.NewGuid();
        var importedAppId = Guid.NewGuid();
        var imported = false;
        var deleteCalled = false;

        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is ImportSolutionRequest) { imported = true; return new ImportSolutionResponse(); }
            if (req is AddSolutionComponentRequest) return new AddSolutionComponentResponse();
            throw new InvalidOperationException();
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                var requestedName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString();
                if (string.Equals(requestedName, "ContosoUnmanaged", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", targetSolId) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
                if (imported && string.Equals(requestedName, tempSolName, StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", tempSolId) { ["uniquename"] = tempSolName, ["ismanaged"] = false }]);
            }
            if (qe.EntityName == "solutioncomponent")
            {
                var queriedSolId = (Guid)qe.Criteria.Conditions.First().Values[0];
                // Temp solution has the component, but target solution readback returns EMPTY (not attached!)
                if (queriedSolId == tempSolId)
                    return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(300), ["objectid"] = importedAppId }]);
                return new EntityCollection();
            }
            return new EntityCollection();
        };
        fake.OnDelete = (_, _) => deleteCalled = true;

        var zipBytes = MiniSolutionZipBuilder.BuildCanvasAppZip(
            CreateMetadata(tempSolName), "con_page_r205", "My Page", 2, Encoding.UTF8.GetBytes("MSAPP"));
        var ctx = new McpExecutionContext(false, bypassElicitation: true);

        // 1. Missing target solution blocked before import
        var rMissingTarget = await MiniSolutionImporter.ImportAsync(ctx, fake.Client, zipBytes, tempSolName, "DoesNotExistSolution");
        Assert.IsFalse(rMissingTarget.Success);
        StringAssert.Contains(rMissingTarget.ErrorMessage, "was not found");

        // 2. Target readback missing component -> temp preserved, Success=false with ImportJobId
        var rReadback = await MiniSolutionImporter.ImportAsync(ctx, fake.Client, zipBytes, tempSolName, "ContosoUnmanaged");
        Assert.IsFalse(rReadback.Success);
        Assert.IsFalse(deleteCalled, "Temp container MUST NOT be deleted when target membership readback fails.");
        Assert.IsFalse(rReadback.TempSolutionDeleted);
        StringAssert.Contains(rReadback.ErrorMessage, rReadback.ImportJobId.ToString("D"));
        StringAssert.Contains(rReadback.ErrorMessage, "readback");

        // 3. P2-06: Invalid customizations.xml rejected
        using var badMs = new MemoryStream();
        using (var arc = new ZipArchive(badMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var s = arc.CreateEntry("[Content_Types].xml").Open()) s.Write(Encoding.UTF8.GetBytes("<Types/>"));
            using (var s = arc.CreateEntry("solution.xml").Open()) s.Write(Encoding.UTF8.GetBytes("<ImportExportXml><SolutionManifest><UniqueName>x</UniqueName><Managed>0</Managed><RootComponents><RootComponent type=\"300\" schemaName=\"a\"/></RootComponents></SolutionManifest></ImportExportXml>"));
            using (var s = arc.CreateEntry("customizations.xml").Open()) s.Write(Encoding.UTF8.GetBytes("NOT_XML"));
        }
        Assert.IsFalse(MiniSolutionImportApproval.TryValidateZipManifest(badMs.ToArray(), "x", out _, out _, out var xmlErr));
        StringAssert.Contains(xmlErr, "Failed to parse mini solution ZIP manifest");

        // 4. P2-06: Duplicate ZIP entry rejected
        using var dupMs = new MemoryStream();
        using (var arc = new ZipArchive(dupMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var s = arc.CreateEntry("[Content_Types].xml").Open()) s.Write(Encoding.UTF8.GetBytes("<Types/>"));
            using (var s = arc.CreateEntry("solution.xml").Open()) s.Write(Encoding.UTF8.GetBytes("<ImportExportXml><SolutionManifest><UniqueName>x</UniqueName><Managed>0</Managed><RootComponents><RootComponent type=\"300\" schemaName=\"a\"/></RootComponents></SolutionManifest></ImportExportXml>"));
            using (var s = arc.CreateEntry("customizations.xml").Open()) s.Write(Encoding.UTF8.GetBytes("<ImportExportXml/>"));
            using (var s = arc.CreateEntry("solution.xml").Open()) s.Write(Encoding.UTF8.GetBytes("<ImportExportXml/>"));
        }
        Assert.IsFalse(MiniSolutionImportApproval.TryValidateZipManifest(dupMs.ToArray(), "x", out _, out _, out var dupErr));
        StringAssert.Contains(dupErr, "duplicate entry");

        // 5. P2-06: Empty RootComponents and out-of-scope component type (e.g. type=1 Entity) rejected
        using var emptyRootMs = new MemoryStream();
        using (var arc = new ZipArchive(emptyRootMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var s = arc.CreateEntry("[Content_Types].xml").Open()) s.Write(Encoding.UTF8.GetBytes("<Types/>"));
            using (var s = arc.CreateEntry("solution.xml").Open()) s.Write(Encoding.UTF8.GetBytes("<ImportExportXml><SolutionManifest><UniqueName>x</UniqueName><Managed>0</Managed><RootComponents/></SolutionManifest></ImportExportXml>"));
            using (var s = arc.CreateEntry("customizations.xml").Open()) s.Write(Encoding.UTF8.GetBytes("<ImportExportXml/>"));
        }
        Assert.IsFalse(MiniSolutionImportApproval.TryValidateZipManifest(emptyRootMs.ToArray(), "x", out _, out _, out var emptyErr));
        StringAssert.Contains(emptyErr, "RootComponents");

        using var badTypeMs = new MemoryStream();
        using (var arc = new ZipArchive(badTypeMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var s = arc.CreateEntry("[Content_Types].xml").Open()) s.Write(Encoding.UTF8.GetBytes("<Types/>"));
            using (var s = arc.CreateEntry("solution.xml").Open()) s.Write(Encoding.UTF8.GetBytes("<ImportExportXml><SolutionManifest><UniqueName>x</UniqueName><Managed>0</Managed><RootComponents><RootComponent type=\"1\" schemaName=\"account\"/></RootComponents></SolutionManifest></ImportExportXml>"));
            using (var s = arc.CreateEntry("customizations.xml").Open()) s.Write(Encoding.UTF8.GetBytes("<ImportExportXml/>"));
        }
        Assert.IsFalse(MiniSolutionImportApproval.TryValidateZipManifest(badTypeMs.ToArray(), "x", out _, out _, out var typeErr));
        StringAssert.Contains(typeErr, "unsupported RootComponent type");

        // 6. P1-02: Target solution mismatch after approval is rejected by VerifyMatches
        var (approval, approvalErr) = await MiniSolutionImportApproval.CreateAndVerifyAsync(
            ctx, zipBytes, tempSolName, "ContosoUnmanaged", askUser: null, CancellationToken.None);
        Assert.IsNull(approvalErr);
        Assert.IsNotNull(approval);
        approval!.VerifyMatches(zipBytes, "ContosoUnmanaged");
        Assert.ThrowsExactly<InvalidOperationException>(() => approval.VerifyMatches(zipBytes, "DifferentTargetSolution"));
    }

    [TestMethod]
    public async Task ImportAsync_R3_10_PagedMembershipReadback_DetectsMissingPage2Component_And_PreservesTempSolution()
    {
        var tempSolName = "devkit_rea_tmp_r310";
        var tempSolId = Guid.NewGuid();
        var targetSolId = Guid.NewGuid();
        var compPage1 = Guid.NewGuid();
        var compPage2 = Guid.NewGuid();
        var imported = false;
        var deleteCalled = false;
        var attachedIds = new List<Guid>();

        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is ImportSolutionRequest) { imported = true; return new ImportSolutionResponse(); }
            if (req is AddSolutionComponentRequest add) { attachedIds.Add(add.ComponentId); return new AddSolutionComponentResponse(); }
            throw new InvalidOperationException();
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
            {
                var requestedName = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString();
                if (string.Equals(requestedName, "ContosoUnmanaged", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", targetSolId) { ["uniquename"] = "ContosoUnmanaged", ["ismanaged"] = false }]);
                if (imported && string.Equals(requestedName, tempSolName, StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("solution", tempSolId) { ["uniquename"] = tempSolName, ["ismanaged"] = false }]);
            }
            if (qe.EntityName == "solutioncomponent")
            {
                var queriedSolId = (Guid)qe.Criteria.Conditions.First().Values[0];
                if (queriedSolId == tempSolId)
                {
                    if (qe.PageInfo.PageNumber == 1)
                        return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(300), ["objectid"] = compPage1 }])
                        { MoreRecords = true, PagingCookie = "tmp-p1" };
                    return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(300), ["objectid"] = compPage2 }])
                    { MoreRecords = false };
                }
                if (queriedSolId == targetSolId)
                {
                    // Target has page 1 (unrelated) + page 2 (only compPage1 — compPage2 is MISSING!)
                    if (qe.PageInfo.PageNumber == 1)
                        return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(300), ["objectid"] = Guid.NewGuid() }])
                        { MoreRecords = true, PagingCookie = "tgt-p1" };
                    return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(300), ["objectid"] = compPage1 }])
                    { MoreRecords = false };
                }
            }
            return new EntityCollection();
        };
        fake.OnDelete = (_, _) => deleteCalled = true;

        var zipBytes = MiniSolutionZipBuilder.BuildCanvasAppZip(
            CreateMetadata(tempSolName), "con_page_r310", "Paged Page", 2, Encoding.UTF8.GetBytes("MSAPP"));
        var ctx = new McpExecutionContext(false, bypassElicitation: true);

        var res = await MiniSolutionImporter.ImportAsync(ctx, fake.Client, zipBytes, tempSolName, "ContosoUnmanaged");
        Assert.IsFalse(res.Success, "Missing page-2 component on target readback MUST fail import.");
        Assert.AreNotEqual(Guid.Empty, res.ImportJobId);
        Assert.IsFalse(deleteCalled, "Temp solution MUST NOT be deleted when page-2 component is missing on target.");
        Assert.IsFalse(res.TempSolutionDeleted);
        CollectionAssert.Contains(attachedIds, compPage1);
        CollectionAssert.Contains(attachedIds, compPage2);
        StringAssert.Contains(res.ErrorMessage, compPage2.ToString("D"));
    }

    private static XDocument ReadXml(ZipArchive archive, string entryName)
    {
        var entry = archive.GetEntry(entryName);
        Assert.IsNotNull(entry, $"Missing ZIP entry '{entryName}'.");
        using var stream = entry!.Open();
        return XDocument.Load(stream);
    }
}
