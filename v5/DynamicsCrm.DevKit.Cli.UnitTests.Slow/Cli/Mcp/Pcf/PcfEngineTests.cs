#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Pcf;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Pcf;

[TestClass]
public sealed class PcfEngineTests
{
    private const string SampleManifestXml = """
        <manifest>
          <control namespace="Contoso" constructor="TagPicker" version="1.2.3" display-name-key="TagPicker" control-type="standard">
            <property name="tags" display-name-key="Tags" of-type="SingleLine.Text" usage="bound" required="true" />
            <resources>
              <code path="index.ts" order="1" />
              <css path="css/styles.css" order="1" />
            </resources>
          </control>
        </manifest>
        """;

    [TestMethod]
    public void PcfExtractor_And_GetCustomControlsBundleInfo_ExtractsManifestAndAssets()
    {
        var ccId = Guid.NewGuid();
        var bundleBytes = Encoding.UTF8.GetBytes("/* webpack */ function __webpack_require__(id){return id;}");
        var cssBytes = Encoding.UTF8.GetBytes(".tag-picker { display: flex; }");

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("customcontrol", entityName);
            return new Entity("customcontrol", ccId)
            {
                ["name"] = "con_Contoso.TagPicker",
                ["version"] = "1.2.3",
                ["ismanaged"] = true,
                ["manifest"] = SampleManifestXml
            };
        };

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "webresource")
            {
                return new EntityCollection(
                [
                    new Entity("webresource", Guid.NewGuid())
                    {
                        ["name"] = "/cc_con_Contoso.TagPicker/bundle.js",
                        ["webresourcetype"] = new OptionSetValue(3),
                        ["content"] = Convert.ToBase64String(bundleBytes)
                    },
                    new Entity("webresource", Guid.NewGuid())
                    {
                        ["name"] = "cc_con_Contoso.TagPicker/css/styles.css",
                        ["webresourcetype"] = new OptionSetValue(2),
                        ["content"] = Convert.ToBase64String(cssBytes)
                    }
                ]);
            }
            return new EntityCollection();
        };

        var extracted = PcfExtractor.Extract(fake.Client, ccId);
        Assert.AreEqual("con_Contoso.TagPicker", extracted.Name);
        Assert.AreEqual("Contoso", extracted.Namespace);
        Assert.AreEqual("TagPicker", extracted.Constructor);
        Assert.AreEqual("1.2.3", extracted.Version);
        Assert.HasCount(2, extracted.Assets);
        Assert.IsNotNull(extracted.BundleJs);
        Assert.AreEqual("bundle.js", extracted.BundleJs!.RelativePath);

        var tool = new GetCustomControlsTool(fake.Client);
        var infoResult = tool.get_custom_control_bundle_info(ccId.ToString("D"));
        Assert.IsFalse(infoResult.IsError == true, infoResult.StructuredContent?.GetRawText());
        var root = infoResult.StructuredContent!.Value;
        Assert.AreEqual("con_Contoso.TagPicker", root.GetProperty("name").GetString());
        Assert.AreEqual("mode2_unbundle_and_reconstruct", root.GetProperty("bundleAnalysis").GetProperty("recommendedStrategy").GetString());
        Assert.IsTrue(root.GetProperty("bundleAnalysis").GetProperty("isWebpackBundle").GetBoolean());
    }

    [TestMethod]
    public async Task PcfRepackager_Mode1_PackagesUnmanagedZipAndAutoDeletesTempSolution()
    {
        var extracted = new PcfExtractResult(
            CustomControlId: Guid.NewGuid(),
            Name: "con_Contoso.TagPicker",
            CompatibleDataTypes: "SingleLine.Text",
            Version: "1.2.3",
            IsManaged: true,
            ManifestXml: SampleManifestXml,
            Namespace: "Contoso",
            Constructor: "TagPicker",
            Assets:
            [
                new PcfAssetFile("/cc_con_Contoso.TagPicker/bundle.js", "bundle.js", 3, Encoding.UTF8.GetBytes("console.log('tag');")),
                new PcfAssetFile("/cc_con_Contoso.TagPicker/css/styles.css", "css/styles.css", 2, Encoding.UTF8.GetBytes(".tag{}"))
            ],
            BundleJs: new PcfAssetFile("/cc_con_Contoso.TagPicker/bundle.js", "bundle.js", 3, Encoding.UTF8.GetBytes("console.log('tag');")));

        var tempSolId = Guid.NewGuid();
        var importedControlId = Guid.NewGuid();
        string? capturedTempName = null;
        var tempExists = true;
        var deletedIds = new List<Guid>();

        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is ImportSolutionRequest importReq)
            {
                using var archive = new ZipArchive(new MemoryStream(importReq.CustomizationFile), ZipArchiveMode.Read);
                using var solStream = archive.GetEntry("solution.xml")!.Open();
                capturedTempName = XDocument.Load(solStream).Descendants("UniqueName").First().Value;
                Assert.IsNotNull(archive.GetEntry("Controls/con_Contoso.TagPicker/ControlManifest.xml"));
                Assert.IsNotNull(archive.GetEntry("Controls/con_Contoso.TagPicker/bundle.js"));
                Assert.IsNotNull(archive.GetEntry("Controls/con_Contoso.TagPicker/css/styles.css"));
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
                        ["componenttype"] = new OptionSetValue(66),
                        ["objectid"] = importedControlId
                    }
                ]);
            }
            return new EntityCollection();
        };

        fake.OnDelete = (entityName, id) =>
        {
            if (entityName == "solution" && id == tempSolId)
            {
                deletedIds.Add(id);
                tempExists = false;
            }
        };

        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var publisher = new MiniSolutionPublisher("contoso", "Contoso", "con", 10000);
        var result = await PcfRepackager.DeployUnmanagedAsync(
            ctx, fake.Client, extracted, publisher, "ContosoUnmanaged");

        Assert.IsTrue(result.Success, result.ImportResult.ErrorMessage);
        Assert.AreEqual(2, result.AssetCount);
        Assert.IsTrue(result.HasBundleJs);
        Assert.IsTrue(result.ImportResult.TempSolutionDeleted);
        CollectionAssert.AreEqual(new[] { tempSolId }, deletedIds);
    }

    [TestMethod]
    public void PcfReverseHelper_DetectsInlineSourceMapAndRecommendsRecovery()
    {
        var code = "console.log('dev');\n//# sourceMappingURL=data:application/json;base64,e30=";
        var bundle = new PcfAssetFile("/cc_x/bundle.js", "bundle.js", 3, Encoding.UTF8.GetBytes(code));
        var extracted = new PcfExtractResult(Guid.NewGuid(), "con_Dev.Ctrl", null, "1.0.0", true, SampleManifestXml, "Dev", "Ctrl", [bundle], bundle);

        var analysis = PcfReverseHelper.AnalyzeBundle(extracted);

        Assert.IsTrue(analysis.HasSourceMap);
        Assert.IsTrue(analysis.HasInlineSourceMap);
        Assert.IsFalse(analysis.IsHeavilyObfuscated);
        Assert.AreEqual("sourcemap_recovery", analysis.RecommendedStrategy);
    }

    [TestMethod]
    public void PcfReverseHelper_DetectsHeavyObfuscationAndRecommendsMode1Repackage()
    {
        var sb = new StringBuilder();
        sb.Append("while(!![]){");
        for (var i = 0; i < 15; i++)
            sb.Append($"var _0x{1000 + i:x4} = '\\x61\\x62\\x63';");
        sb.Append('}');
        var bundle = new PcfAssetFile("/cc_x/bundle.js", "bundle.js", 3, Encoding.UTF8.GetBytes(sb.ToString()));
        var extracted = new PcfExtractResult(Guid.NewGuid(), "con_Obf.Ctrl", null, "1.0.0", true, SampleManifestXml, "Obf", "Ctrl", [bundle], bundle);

        var analysis = PcfReverseHelper.AnalyzeBundle(extracted);

        Assert.IsTrue(analysis.IsHeavilyObfuscated);
        Assert.AreEqual("mode1_repackage", analysis.RecommendedStrategy);
        Assert.IsTrue(analysis.ObfuscationSignals.Length >= 2);
    }

    [TestMethod]
    public void PcfReverseHelper_WebpackBundle_PreparesCleanTypeScriptSkeletonWorkspace()
    {
        var bundle = new PcfAssetFile("/cc_x/bundle.js", "bundle.js", 3, Encoding.UTF8.GetBytes("function __webpack_require__(m){return m;}"));
        var css = new PcfAssetFile("/cc_x/css/styles.css", "css/styles.css", 2, Encoding.UTF8.GetBytes(".tag{}"));
        var extracted = new PcfExtractResult(Guid.NewGuid(), "con_Contoso.TagPicker", null, "1.2.3", true, SampleManifestXml, "Contoso", "TagPicker", [bundle, css], bundle);

        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_pcf_rev_" + Guid.NewGuid().ToString("N"));
        try
        {
            var ws = PcfReverseHelper.PrepareReverseWorkspace(extracted, tempDir);

            Assert.IsTrue(File.Exists(ws.ManifestInputPath));
            Assert.IsTrue(File.Exists(ws.IndexTsSkeletonPath));
            Assert.IsTrue(File.Exists(ws.PlanMarkdownPath));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "extracted", "bundle.js")));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "extracted", "css", "styles.css")));

            var indexTs = File.ReadAllText(ws.IndexTsSkeletonPath);
            StringAssert.Contains(indexTs, "export class TagPicker implements ComponentFramework.StandardControl<IInputs, IOutputs>");
            StringAssert.Contains(indexTs, "public init(");
            StringAssert.Contains(indexTs, "public updateView(");
            StringAssert.Contains(indexTs, "public getOutputs()");
            StringAssert.Contains(indexTs, "public destroy()");

            var plan = File.ReadAllText(ws.PlanMarkdownPath);
            StringAssert.Contains(plan, "npx webcrack extracted/bundle.js -o unbundled");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task Phase5Audit_MissingManifestAssetBlocksRepackaging_And_SaveToDirectoryRejectsTraversal()
    {
        var manifest = """
            <manifest>
              <control namespace="Contoso" constructor="TagPicker" version="1.0.0">
                <resources>
                  <code path="bundle.js" order="1" />
                  <css path="css/styles.css" order="1" />
                </resources>
              </control>
            </manifest>
            """;

        // P2-05: Missing css/styles.css declared in manifest blocks Mode 1 packaging with zero writes
        var bundleAsset = new PcfAssetFile("cc_Contoso.TagPicker/bundle.js", "bundle.js", 3, Encoding.UTF8.GetBytes("console.log(1);"));
        var incomplete = new PcfExtractResult(
            CustomControlId: Guid.NewGuid(),
            Name: "con_Contoso.TagPicker",
            CompatibleDataTypes: null,
            Version: "1.0.0",
            IsManaged: true,
            ManifestXml: manifest,
            Namespace: "Contoso",
            Constructor: "TagPicker",
            Assets: [bundleAsset],
            BundleJs: bundleAsset);

        var missing = PcfExtractor.ValidateManifestAssets(manifest, incomplete.Assets);
        CollectionAssert.AreEqual(new[] { "css/styles.css" }, missing.ToArray());

        var executeCalls = 0;
        using var fake = new FakeSdkClient();
        fake.OnExecute = _ => { executeCalls++; return new Microsoft.Crm.Sdk.Messages.ImportSolutionResponse(); };
        var ctx = new McpExecutionContext(false, bypassElicitation: true);
        var res = await PcfRepackager.DeployUnmanagedAsync(
            ctx, fake.Client, incomplete, new MiniSolutionPublisher("contoso", "Contoso", "con", 10000), "ContosoUnmanaged");
        Assert.IsFalse(res.Success);
        StringAssert.Contains(res.ImportResult.ErrorMessage, "css/styles.css");
        Assert.AreEqual(0, executeCalls);

        // P2-07: Traversal path in asset throws InvalidOperationException
        var malicious = new PcfExtractResult(
            CustomControlId: Guid.NewGuid(),
            Name: "con_Contoso.Evil",
            CompatibleDataTypes: null,
            Version: "1.0.0",
            IsManaged: true,
            ManifestXml: "<manifest/>",
            Namespace: "Contoso",
            Constructor: "Evil",
            Assets: [new PcfAssetFile("evil", "../escape.js", 3, Encoding.UTF8.GetBytes("x"))],
            BundleJs: null);
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_pcf_trav_" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Throws<InvalidOperationException>(() => PcfExtractor.SaveToDirectory(malicious, tempDir));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }

        // P2-05 (Re-Audit): Malformed XML returns non-empty error list (never empty!)
        var malformedResult = PcfExtractor.ValidateManifestAssets("<manifest><unclosed>", [bundleAsset]);
        Assert.HasCount(1, malformedResult);
        StringAssert.Contains(malformedResult[0], "malformed ControlManifest.xml");

        // P2-05 (Re-Audit): Same basename in wrong folder (other/styles.css) does NOT satisfy css/styles.css
        var wrongFolderAsset = new PcfAssetFile("cc_Contoso.TagPicker/other/styles.css", "other/styles.css", 2, Encoding.UTF8.GetBytes("body{}"));
        var missingWrongDir = PcfExtractor.ValidateManifestAssets(manifest, [bundleAsset, wrongFolderAsset]);
        CollectionAssert.AreEqual(new[] { "css/styles.css" }, missingWrongDir.ToArray());
    }

    [TestMethod]
    public void Phase5Round3_R3_11_ExactRelativePathMatching_RejectsDuplicateBasenameInSubfolder_And_AcceptsExactNestedAsset()
    {
        var manifest = """
            <manifest>
              <control namespace="Contoso" constructor="TagPicker" version="1.0.0">
                <resources>
                  <code path="./index.ts" order="1" />
                  <css path="styles.css" order="1" />
                  <resx path="strings/TagPicker.1033.resx" version="1.0.0" />
                </resources>
              </control>
            </manifest>
            """;

        var bundle = new PcfAssetFile("cc_Contoso.TagPicker/bundle.js", "bundle.js", 3, Encoding.UTF8.GetBytes("console.log(1);"));
        var nestedStylesOnly = new PcfAssetFile("cc_Contoso.TagPicker/sub/styles.css", "sub/styles.css", 2, Encoding.UTF8.GetBytes("body{}"));
        var exactResx = new PcfAssetFile("cc_Contoso.TagPicker/strings/TagPicker.1033.resx", "strings/TagPicker.1033.resx", 12, Encoding.UTF8.GetBytes("<root/>"));

        // Duplicate basename in subfolder (sub/styles.css) MUST NOT satisfy root-level styles.css
        var missing = PcfExtractor.ValidateManifestAssets(manifest, [bundle, nestedStylesOnly, exactResx]);
        CollectionAssert.AreEqual(new[] { "styles.css" }, missing.ToArray());

        // Exact root styles.css + exact nested strings/TagPicker.1033.resx -> 0 missing
        var exactStyles = new PcfAssetFile("cc_Contoso.TagPicker/styles.css", "./styles.css", 2, Encoding.UTF8.GetBytes("body{}"));
        var valid = PcfExtractor.ValidateManifestAssets(manifest, [bundle, exactStyles, exactResx]);
        Assert.HasCount(0, valid);

        // Nested other/bundle.js MUST NOT satisfy root bundle.js for index.ts
        var nestedBundle = new PcfAssetFile("cc_Contoso.TagPicker/other/bundle.js", "other/bundle.js", 3, Encoding.UTF8.GetBytes("x"));
        var missingBundle = PcfExtractor.ValidateManifestAssets(manifest, [nestedBundle, exactStyles, exactResx]);
        CollectionAssert.AreEqual(new[] { "index.ts" }, missingBundle.ToArray());
    }
}
