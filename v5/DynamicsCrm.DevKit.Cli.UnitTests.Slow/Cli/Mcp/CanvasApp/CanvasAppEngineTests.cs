#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.CanvasApp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CanvasApp;

[TestClass]
public sealed class CanvasAppEngineTests
{
    private static byte[] BuildSampleMsapp(Guid flowId, string envId = "11111111-1111-1111-1111-111111111111", string orgUrl = "https://src-org.crm.dynamics.com")
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "Header.json", "{\"DocVersion\":\"1.340\"}");
            WriteEntry(archive, "Properties.json", $"{{\"Name\":\"Order Dialog\",\"DocumentAppType\":\"DesktopOrTablet\",\"EnvironmentId\":\"{envId}\",\"InstanceUrl\":\"{orgUrl}\"}}");
            WriteEntry(archive, "References/DataSources.json", $$"""
                {
                  "DataSources": [
                    { "Name": "Accounts", "Type": "NativeCDSDataSourceInfo", "LogicalName": "account" },
                    { "Name": "ApproveOrderFlow", "Type": "ServiceInfo", "ApiId": "/providers/microsoft.powerapps/apis/shared_logicflows", "WorkflowEntityId": "{{flowId:D}}" },
                    { "Name": "SharePointDocs", "Type": "ConnectedDataSourceInfo", "ApiId": "/providers/microsoft.powerapps/apis/shared_sharepointonline" }
                  ]
                }
                """);
            WriteEntry(archive, "Controls/1.json", """
                {
                  "TopParent": {
                    "Name": "HomeScreen",
                    "Template": { "Name": "screen" },
                    "Children": [
                      { "Name": "lblTitle", "Template": { "Name": "label" } },
                      { "Name": "pcfTagPicker", "Template": { "Name": "con_Contoso.TagPicker", "IsCustomGroupControlTemplate": true } }
                    ]
                  }
                }
                """);
            var assetEntry = archive.CreateEntry("Assets/logo.png");
            using var s = assetEntry.Open();
            s.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        }
        return ms.ToArray();
    }

    private static void WriteEntry(ZipArchive archive, string path, string text)
    {
        var entry = archive.CreateEntry(path);
        using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }

    [TestMethod]
    public void MsappInspector_InspectsScreensDataSourcesFlowsConnectorsPcfAndAssets()
    {
        var flowId = Guid.NewGuid();
        var msapp = BuildSampleMsapp(flowId);

        var result = MsappInspector.Inspect(msapp);

        Assert.AreEqual("1.340", result.DocVersion);
        Assert.AreEqual("Order Dialog", result.AppName);
        Assert.AreEqual("DesktopOrTablet", result.DocumentAppType);
        Assert.AreEqual(1, result.AssetCount);
        Assert.HasCount(1, result.Screens);
        Assert.AreEqual("HomeScreen", result.Screens[0].Name);
        Assert.AreEqual(3, result.Screens[0].ControlCount);

        CollectionAssert.AreEqual(new[] { "account" }, result.DataverseTables.ToArray());
        CollectionAssert.AreEqual(new[] { flowId.ToString("D") }, result.ReferencedFlowIds.ToArray());
        CollectionAssert.AreEqual(new[] { "/providers/microsoft.powerapps/apis/shared_sharepointonline" }, result.NonDataverseConnectors.ToArray());
        CollectionAssert.AreEqual(new[] { "con_Contoso.TagPicker" }, result.CodeComponents.ToArray());
    }

    [TestMethod]
    public void MsappRewriter_RewritesEnvironmentUrlConnectionRefAndIdMapGuids_WhilePreservingBinaryAssets()
    {
        var oldFlowId = Guid.NewGuid();
        var newFlowId = Guid.NewGuid();
        var msapp = BuildSampleMsapp(oldFlowId, "11111111-1111-1111-1111-111111111111", "https://src-org.crm.dynamics.com");

        var idMap = new IdMapStore();
        idMap.Record(oldFlowId, newFlowId, "workflow", "ApproveOrderFlow");

        var rewritten = MsappRewriter.Rewrite(
            msapp,
            databaseReferencesJson: "{\"default.cds\":{\"instanceUrl\":\"https://src-org.crm.dynamics.com\"}}",
            connectionReferencesJson: "{\"con_sp_old\":{\"id\":\"11111111-1111-1111-1111-111111111111\"}}",
            new MsappRewriteOptions(
                SourceEnvironmentId: "11111111-1111-1111-1111-111111111111",
                TargetEnvironmentId: "22222222-2222-2222-2222-222222222222",
                SourceInstanceUrl: "https://src-org.crm.dynamics.com",
                TargetInstanceUrl: "https://dst-org.crm.dynamics.com",
                IdMap: idMap,
                ConnectionReferenceNameMap: new Dictionary<string, string> { ["con_sp_old"] = "con_sp_new" }));

        Assert.IsTrue(rewritten.TotalReplacements >= 5);
        StringAssert.Contains(rewritten.RewrittenDatabaseReferencesJson, "https://dst-org.crm.dynamics.com");
        StringAssert.Contains(rewritten.RewrittenConnectionReferencesJson, "con_sp_new");
        StringAssert.Contains(rewritten.RewrittenConnectionReferencesJson, "22222222-2222-2222-2222-222222222222");

        var inspectedAfter = MsappInspector.Inspect(rewritten.RewrittenMsappBytes);
        CollectionAssert.AreEqual(new[] { newFlowId.ToString("D") }, inspectedAfter.ReferencedFlowIds.ToArray());

        // Verify binary asset bytes are preserved verbatim
        using var archive = new ZipArchive(new MemoryStream(rewritten.RewrittenMsappBytes), ZipArchiveMode.Read);
        using var logoStream = archive.GetEntry("Assets/logo.png")!.Open();
        using var logoMs = new MemoryStream();
        logoStream.CopyTo(logoMs);
        CollectionAssert.AreEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, logoMs.ToArray());
    }

    [TestMethod]
    public void CanvasAppExtractor_And_GetPagesToolDetail_DownloadAndInspectMsapp()
    {
        var appId = Guid.NewGuid();
        var flowId = Guid.NewGuid();
        var msappBytes = BuildSampleMsapp(flowId);

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("canvasapp", entityName);
            Assert.AreEqual(appId, id);
            return new Entity("canvasapp", appId)
            {
                ["name"] = "con_orderdialog_a1b2c",
                ["displayname"] = "Order Dialog",
                ["canvasapptype"] = new OptionSetValue(2),
                ["ismanaged"] = true,
                ["description"] = "Custom page",
                ["databasereferences"] = "{\"default.cds\":{}}",
                ["connectionreferences"] = "{}"
            };
        };

        fake.OnExecute = req =>
        {
            if (req is InitializeFileBlocksDownloadRequest)
            {
                return new InitializeFileBlocksDownloadResponse
                {
                    Results =
                    {
                        ["FileContinuationToken"] = "tok-1",
                        ["FileSizeInBytes"] = (long)msappBytes.Length,
                        ["FileName"] = "con_orderdialog_a1b2c.msapp"
                    }
                };
            }
            if (req is DownloadBlockRequest)
            {
                return new DownloadBlockResponse
                {
                    Results = { ["Data"] = msappBytes }
                };
            }
            throw new InvalidOperationException($"Unexpected request: {req.GetType().Name}");
        };

        var extracted = CanvasAppExtractor.Extract(fake.Client, appId);
        Assert.AreEqual("con_orderdialog_a1b2c", extracted.Name);
        Assert.AreEqual("custom_page", extracted.Kind);
        Assert.IsTrue(extracted.IsManaged);
        CollectionAssert.AreEqual(msappBytes, extracted.MsappBytes);

        // SaveToDirectory round-trip
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_msapp_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var savedPath = CanvasAppExtractor.SaveToDirectory(extracted, tempDir);
            Assert.IsTrue(File.Exists(savedPath));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "con_orderdialog_a1b2c.meta.json")));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        // GetPagesTool.get_page_detail integration
        var tool = new GetPagesTool(fake.Client);
        var detailResult = tool.get_page_detail(appId.ToString("D"));
        Assert.IsFalse(detailResult.IsError == true, detailResult.StructuredContent?.GetRawText());
        var root = detailResult.StructuredContent!.Value;
        Assert.AreEqual("con_orderdialog_a1b2c", root.GetProperty("name").GetString());
        Assert.AreEqual("custom_page", root.GetProperty("kind").GetString());
        Assert.AreEqual("HomeScreen", root.GetProperty("inspection").GetProperty("screens")[0].GetProperty("name").GetString());
    }

    [TestMethod]
    public async Task CanvasAppDeployer_CustomPage_PreservesNameImportsViaMiniZipAndAutoDeletesTempSolution()
    {
        var flowId = Guid.NewGuid();
        var msappBytes = BuildSampleMsapp(flowId);
        var extracted = new CanvasAppExtractResult(
            CanvasAppId: Guid.NewGuid(),
            Name: "con_orderdialog_a1b2c",
            DisplayName: "Order Dialog",
            CanvasAppType: 2,
            Kind: "custom_page",
            IsManaged: true,
            Description: "Approval custom page",
            DatabaseReferencesJson: "{\"default.cds\":{\"instanceUrl\":\"https://src-org.crm.dynamics.com\"}}",
            ConnectionReferencesJson: "{}",
            CdsDependenciesJson: null,
            MsappBytes: msappBytes,
            FileName: "con_orderdialog_a1b2c.msapp");

        var tempSolId = Guid.NewGuid();
        var importedAppId = Guid.NewGuid();
        string? capturedTempName = null;
        byte[]? capturedZip = null;
        var tempExists = true;
        var deletedSolutionIds = new List<Guid>();

        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is ImportSolutionRequest importReq)
            {
                capturedZip = importReq.CustomizationFile;
                using var archive = new ZipArchive(new MemoryStream(capturedZip), ZipArchiveMode.Read);
                using var solStream = archive.GetEntry("solution.xml")!.Open();
                capturedTempName = XDocument.Load(solStream).Descendants("UniqueName").First().Value;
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
                if (!tempExists || string.IsNullOrWhiteSpace(capturedTempName))
                    return new EntityCollection();
                return new EntityCollection(
                [
                    new Entity("solution", tempSolId)
                    {
                        ["uniquename"] = capturedTempName,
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
                        ["componenttype"] = new OptionSetValue(300),
                        ["objectid"] = importedAppId
                    }
                ]);
            }
            return new EntityCollection();
        };

        fake.OnDelete = (entityName, id) =>
        {
            if (entityName == "solution" && id == tempSolId)
            {
                deletedSolutionIds.Add(id);
                tempExists = false;
            }
        };

        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var publisher = new MiniSolutionPublisher("contoso", "Contoso", "con", 10000);
        var deployResult = await CanvasAppDeployer.DeployAsync(
            ctx,
            fake.Client,
            extracted,
            publisher,
            targetSolutionUniqueName: "ContosoUnmanaged",
            rewriteOptions: new MsappRewriteOptions(
                SourceInstanceUrl: "https://src-org.crm.dynamics.com",
                TargetInstanceUrl: "https://dst-org.crm.dynamics.com"));

        Assert.IsTrue(deployResult.Success, deployResult.ImportResult.ErrorMessage);
        Assert.AreEqual("con_orderdialog_a1b2c", deployResult.PreservedCanvasAppName);
        Assert.IsTrue(deployResult.ImportResult.TempSolutionDeleted);
        Assert.AreEqual(1, deployResult.ImportResult.ComponentsAttachedToTarget);
        CollectionAssert.AreEqual(new[] { tempSolId }, deletedSolutionIds);
        Assert.IsTrue(deployResult.PostDeployChecklist.Any(i => i.Contains("con_orderdialog_a1b2c")));
        Assert.IsTrue(deployResult.PostDeployChecklist.Any(i => i.Contains("shared_sharepointonline")));
        Assert.IsTrue(deployResult.PostDeployChecklist.Any(i => i.Contains("con_Contoso.TagPicker")));
    }

    [TestMethod]
    public void CanvasAppDeployer_StandaloneCanvasApp_ProducesSharingAndConnectorChecklist()
    {
        var flowId = Guid.NewGuid();
        var msapp = BuildSampleMsapp(flowId);
        var inspection = MsappInspector.Inspect(msapp);
        var extracted = new CanvasAppExtractResult(
            Guid.NewGuid(), "con_salesapp_99999", "Sales App", 0, "canvas_app", true, null, null, null, null, msapp, null);

        var checklist = CanvasAppDeployer.BuildPostDeployChecklist(extracted, inspection);

        Assert.IsTrue(checklist.Any(i => i.Contains("Re-share", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(checklist.Any(i => i.Contains("canvasappid", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(checklist.Any(i => i.Contains("Authorize non-Dataverse connector", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(checklist.Any(i => i.Contains("Cloud Flow", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(checklist.Any(i => i.Contains("PCF code component", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void Phase4Audit_JsonAwareRewriterPreservesUiLabelsAndEscaping_And_MapKindHandlesUnifiedApp()
    {
        // P2-04: canvasapptype 3 = unified_app
        Assert.AreEqual("canvas_app", CanvasAppExtractor.MapKind(0));
        Assert.AreEqual("component_library", CanvasAppExtractor.MapKind(1));
        Assert.AreEqual("custom_page", CanvasAppExtractor.MapKind(2));
        Assert.AreEqual("unified_app", CanvasAppExtractor.MapKind(3));
        Assert.AreEqual("unknown(99)", CanvasAppExtractor.MapKind(99));

        // P1-07: Controls JSON rewriter does NOT corrupt UI Label/Text/InvariantScript, and keeps valid JSON escaping
        var controlJson = """
            {
              "Text": "Visit https://src-org.crm.dynamics.com for help",
              "InvariantScript": "Launch(\"https://src-org.crm.dynamics.com\")",
              "instanceUrl": "https://src-org.crm.dynamics.com",
              "connectionReferenceLogicalName": "con_src_conn"
            }
            """;
        var opts = new MsappRewriteOptions(
            SourceInstanceUrl: "https://src-org.crm.dynamics.com",
            TargetInstanceUrl: "https://dst-org.crm.dynamics.com",
            ConnectionReferenceNameMap: new Dictionary<string, string> { ["con_src_conn"] = "con_dst_\"quoted\"" });

        var rewritten = MsappRewriter.RewriteJsonDocument(controlJson, opts, isMetadataJson: false, out var count);
        Assert.AreEqual(2, count);
        using var doc = System.Text.Json.JsonDocument.Parse(rewritten!);
        Assert.AreEqual("Visit https://src-org.crm.dynamics.com for help", doc.RootElement.GetProperty("Text").GetString());
        Assert.AreEqual("Launch(\"https://src-org.crm.dynamics.com\")", doc.RootElement.GetProperty("InvariantScript").GetString());
        Assert.AreEqual("https://dst-org.crm.dynamics.com", doc.RootElement.GetProperty("instanceUrl").GetString());
        Assert.AreEqual("con_dst_\"quoted\"", doc.RootElement.GetProperty("connectionReferenceLogicalName").GetString());

        // P1-07 (Re-Audit): Nested Rules & metadata Label/Text remain protected, arbitrary GUID outside allowlist untouched, key rename collision throws
        var oldGuid = Guid.NewGuid();
        var newGuid = Guid.NewGuid();
        var idMap = new IdMapStore();
        idMap.Record(oldGuid, newGuid, "workflow", "FlowA");

        var nestedJson = $$"""
            {
              "Rules": [
                { "Property": "Text", "InvariantScript": "\"https://src-org.crm.dynamics.com\"", "url": "https://src-org.crm.dynamics.com", "workflowId": "{{oldGuid:D}}" }
              ],
              "Label": "https://src-org.crm.dynamics.com",
              "customNote": "Unrelated GUID {{oldGuid:D}}",
              "workflowId": "{{oldGuid:D}}"
            }
            """;
        var optsWithMap = new MsappRewriteOptions(
            SourceInstanceUrl: "https://src-org.crm.dynamics.com",
            TargetInstanceUrl: "https://dst-org.crm.dynamics.com",
            IdMap: idMap);
        var rewrittenNested = MsappRewriter.RewriteJsonDocument(nestedJson, optsWithMap, isMetadataJson: false, out var nestedCount);
        Assert.AreEqual(1, nestedCount, "Only allowlisted top-level workflowId should be rewritten.");
        using var nestedDoc = System.Text.Json.JsonDocument.Parse(rewrittenNested!);
        Assert.AreEqual("https://src-org.crm.dynamics.com", nestedDoc.RootElement.GetProperty("Rules")[0].GetProperty("url").GetString());
        Assert.AreEqual(oldGuid.ToString("D"), nestedDoc.RootElement.GetProperty("Rules")[0].GetProperty("workflowId").GetString());
        Assert.AreEqual("https://src-org.crm.dynamics.com", nestedDoc.RootElement.GetProperty("Label").GetString());
        Assert.AreEqual($"Unrelated GUID {oldGuid:D}", nestedDoc.RootElement.GetProperty("customNote").GetString());
        Assert.AreEqual(newGuid.ToString("D"), nestedDoc.RootElement.GetProperty("workflowId").GetString());

        // Metadata JSON must STILL protect Label/DisplayName
        var metaWithLabel = "{\"Label\":\"https://src-org.crm.dynamics.com\",\"instanceUrl\":\"https://src-org.crm.dynamics.com\"}";
        var rewrittenMeta = MsappRewriter.RewriteJsonDocument(metaWithLabel, optsWithMap, isMetadataJson: true, out var metaCount);
        Assert.AreEqual(1, metaCount);
        using var metaDoc = System.Text.Json.JsonDocument.Parse(rewrittenMeta!);
        Assert.AreEqual("https://src-org.crm.dynamics.com", metaDoc.RootElement.GetProperty("Label").GetString());
        Assert.AreEqual("https://dst-org.crm.dynamics.com", metaDoc.RootElement.GetProperty("instanceUrl").GetString());

        // Key rename collision throws InvalidOperationException instead of silently overwriting
        var collidingMeta = "{\"con_old\":{\"a\":1},\"con_new\":{\"b\":2}}";
        var collideOpts = new MsappRewriteOptions(
            ConnectionReferenceNameMap: new Dictionary<string, string> { ["con_old"] = "con_new" });
        Assert.Throws<InvalidOperationException>(() =>
            MsappRewriter.RewriteJsonDocument(collidingMeta, collideOpts, isMetadataJson: true, out _));
    }

    [TestMethod]
    public void Phase4Round3_R3_07_R3_08_MsappInspectorEnforcesDecompressionLimits_And_MetadataGuidAllowlistProtectsArbitraryStrings()
    {
        // 1. R3-07: Single oversized entry (> 50 MB decompressed) is rejected by MsappInspector
        var singleBomb = BuildOversizedMsapp(entryCount: 1, bytesPerEntry: 51 * 1024 * 1024);
        var exSingle = Assert.Throws<InvalidOperationException>(() => MsappInspector.Inspect(singleBomb));
        StringAssert.Contains(exSingle.Message, "exceeds maximum allowed size");

        // 2. R3-07: Cumulative multiple entries (3 x 20 MB = 60 MB > 50 MB) are rejected by MsappInspector
        var cumulativeBomb = BuildOversizedMsapp(entryCount: 3, bytesPerEntry: 20 * 1024 * 1024);
        var exCum = Assert.Throws<InvalidOperationException>(() => MsappInspector.Inspect(cumulativeBomb));
        StringAssert.Contains(exCum.Message, "exceeds maximum allowed size");

        // 3. R3-08: Metadata JSON must NOT rewrite arbitrary properties (customNote, authorComment) even when they contain mapped GUIDs or URLs
        var oldGuid = Guid.NewGuid();
        var newGuid = Guid.NewGuid();
        var idMap = new IdMapStore();
        idMap.Record(oldGuid, newGuid, "workflow", "FlowA");

        var metadataJson = $$"""
            {
              "customNote": "See {{oldGuid:D}} at https://src-org.crm.dynamics.com",
              "authorComment": "{{oldGuid:D}}",
              "Label": "https://src-org.crm.dynamics.com",
              "Text": "{{oldGuid:D}}",
              "Rules": [{ "InvariantScript": "\"{{oldGuid:D}}\"", "workflowId": "{{oldGuid:D}}" }],
              "workflowEntityId": "{{oldGuid:D}}",
              "workflowId": "{{oldGuid:D}}",
              "instanceUrl": "https://src-org.crm.dynamics.com",
              "environmentId": "11111111-1111-1111-1111-111111111111"
            }
            """;
        var opts = new MsappRewriteOptions(
            SourceEnvironmentId: "11111111-1111-1111-1111-111111111111",
            TargetEnvironmentId: "22222222-2222-2222-2222-222222222222",
            SourceInstanceUrl: "https://src-org.crm.dynamics.com",
            TargetInstanceUrl: "https://dst-org.crm.dynamics.com",
            IdMap: idMap);

        var rewritten = MsappRewriter.RewriteJsonDocument(metadataJson, opts, isMetadataJson: true, out var count);
        Assert.AreEqual(4, count, "Only the 4 allowlisted reference keys should be rewritten.");
        using var doc = System.Text.Json.JsonDocument.Parse(rewritten!);
        Assert.AreEqual($"See {oldGuid:D} at https://src-org.crm.dynamics.com", doc.RootElement.GetProperty("customNote").GetString());
        Assert.AreEqual(oldGuid.ToString("D"), doc.RootElement.GetProperty("authorComment").GetString());
        Assert.AreEqual("https://src-org.crm.dynamics.com", doc.RootElement.GetProperty("Label").GetString());
        Assert.AreEqual(oldGuid.ToString("D"), doc.RootElement.GetProperty("Text").GetString());
        Assert.AreEqual(oldGuid.ToString("D"), doc.RootElement.GetProperty("Rules")[0].GetProperty("workflowId").GetString());
        Assert.AreEqual(newGuid.ToString("D"), doc.RootElement.GetProperty("workflowEntityId").GetString());
        Assert.AreEqual(newGuid.ToString("D"), doc.RootElement.GetProperty("workflowId").GetString());
        Assert.AreEqual("https://dst-org.crm.dynamics.com", doc.RootElement.GetProperty("instanceUrl").GetString());
        Assert.AreEqual("22222222-2222-2222-2222-222222222222", doc.RootElement.GetProperty("environmentId").GetString());
    }

    private static byte[] BuildOversizedMsapp(int entryCount, int bytesPerEntry)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "Header.json", "{\"DocVersion\":\"1.340\"}");
            var chunk = new byte[64 * 1024];
            Array.Fill(chunk, (byte)' ');
            for (var i = 0; i < entryCount; i++)
            {
                var entry = archive.CreateEntry($"Controls/screen_{i}.json", CompressionLevel.Optimal);
                using var s = entry.Open();
                var prefix = Encoding.UTF8.GetBytes("{\"pad\":\"");
                var suffix = Encoding.UTF8.GetBytes("\"}");
                s.Write(prefix, 0, prefix.Length);
                var remaining = bytesPerEntry - prefix.Length - suffix.Length;
                while (remaining > 0)
                {
                    var toWrite = Math.Min(remaining, chunk.Length);
                    s.Write(chunk, 0, toWrite);
                    remaining -= toWrite;
                }
                s.Write(suffix, 0, suffix.Length);
            }
        }
        return ms.ToArray();
    }
}
