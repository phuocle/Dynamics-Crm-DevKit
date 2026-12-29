#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
using DynamicsCrm.DevKit.Cli.Mcp.Resources;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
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
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.SolutionPackaging;

[TestClass]
public sealed class SolutionReaWorkspaceAndPlansTests
{
    private sealed class SimpleResolver(IReadOnlyDictionary<string, ConnectionBundle> map) : IMcpConnectionResolver
    {
        public string StartupEnvId => map.Keys.First();
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken)
        {
            var key = string.IsNullOrWhiteSpace(env) ? StartupEnvId : env.Trim();
            return Task.FromResult(map[key]);
        }
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new NoopDisposable();
        private sealed class NoopDisposable : IDisposable { public void Dispose() { } }
    }

    private sealed class StubConnInfo(string host) : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri { get; } = new("https://" + host);
        public string ConnectedOrgFriendlyName => host;
        public string ConnectedOrgUniqueName => host;
        public Version ConnectedOrgVersion => new(9, 2, 0, 0);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => host;
    }

    private static ConnectionBundle Bundle(string envId, FakeSdkClient fake, bool dryRun, string host) =>
        new(envId, fake.Client, dryRun, impersonating: null, fake.Client, fake.Client,
            connectionInfo: new StubConnInfo(host), webApi: null!, metadata: null!, dispose: null, bypassElicitation: true);

    [TestMethod]
    public void WorkspaceRootResolution_CwdInsideAgentsPlugins_ResolvesToProjectRootNotPluginDir()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_ws_agents_" + Guid.NewGuid().ToString("N"));
        var pluginCwd = Path.Combine(tempRoot, ".agents", "plugins", "devkit");
        Directory.CreateDirectory(pluginCwd);
        try
        {
            // 1. Without .env or .git, parent of .agents/ wins over .agents/plugins/devkit/
            var resolvedWithoutEnv = WorkspaceFolderHelper.ResolveProjectWorkspaceRoot(pluginCwd);
            Assert.AreEqual(Path.GetFullPath(tempRoot), resolvedWithoutEnv);

            // 2. With .env at project root, still resolves to project root
            File.WriteAllText(Path.Combine(tempRoot, ".env"), "DEVKIT_URL=https://org.crm.dynamics.com\n");
            var resolvedWithEnv = WorkspaceFolderHelper.ResolveProjectWorkspaceRoot(pluginCwd);
            Assert.AreEqual(Path.GetFullPath(tempRoot), resolvedWithEnv);

            // 3. Relative checkpoint_dir resolves under workspace root, NEVER inside .agents/plugins/devkit/
            var checkpoint = WorkspaceFolderHelper.ResolvePathUnderWorkspace(".solution-rea/abiz_union_hub", resolvedWithEnv);
            Assert.AreEqual(Path.GetFullPath(Path.Combine(tempRoot, ".solution-rea", "abiz_union_hub")), checkpoint);
            Assert.IsFalse(checkpoint.Contains(".agents", StringComparison.OrdinalIgnoreCase));

            // 4. Explicit workspace_dir overrides detected root
            var explicitDir = Path.Combine(tempRoot, "custom-ws");
            var resolvedExplicit = WorkspaceFolderHelper.ResolveProjectWorkspaceRoot(pluginCwd, explicitDir);
            Assert.AreEqual(Path.GetFullPath(explicitDir), resolvedExplicit);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaWebResource_PlanAndExtract_ClassifiesStripsPrefixRejectsTraversalAndAllowsSourceDryRun()
    {
        var solId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var wrCustomId = Guid.NewGuid();
        var wrDevkitId = Guid.NewGuid();
        var wrStaticId = Guid.NewGuid();

        using var srcFake = new FakeSdkClient();
        srcFake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "publisher" && id == pubId)
                return new Entity("publisher", pubId) { ["customizationprefix"] = "abiz" };
            throw new InvalidOperationException($"Unexpected Retrieve: {entity}");
        };
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", solId)
                {
                    ["uniquename"] = "abiz_union_hub",
                    ["ismanaged"] = true,
                    ["publisherid"] = new EntityReference("publisher", pubId)
                }]);
            if (qe.EntityName == "solutioncomponent")
                return new EntityCollection(
                [
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = wrCustomId },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = wrDevkitId },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = wrStaticId }
                ]);
            if (qe.EntityName == "webresource")
                return new EntityCollection(
                [
                    new Entity("webresource", wrCustomId)
                    {
                        ["name"] = "abiz_/entities/abiz_member.js",
                        ["displayname"] = "Member Form Script",
                        ["description"] = "Custom member logic",
                        ["webresourcetype"] = new OptionSetValue(3),
                        ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("function onLoad() { console.log('member'); }"))
                    },
                    new Entity("webresource", wrDevkitId)
                    {
                        ["name"] = "abiz_/entities/abiz_member.form.min.js",
                        ["displayname"] = "Member Form Wrapper",
                        ["webresourcetype"] = new OptionSetValue(3),
                        ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("/* devkit generated */"))
                    },
                    new Entity("webresource", wrStaticId)
                    {
                        ["name"] = "abiz_/icons/union.svg",
                        ["displayname"] = "Union Icon",
                        ["webresourcetype"] = new OptionSetValue(11),
                        ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("<svg/>"))
                    }
                ]);
            return new EntityCollection();
        };

        // source_env has dryRun=true — rea_webresource is read-only on source and MUST succeed!
        using var srcBundle = Bundle("PROD_DRY", srcFake, dryRun: true, host: "prod.crm.dynamics.com");
        var resolver = new SimpleResolver(new Dictionary<string, ConnectionBundle> { ["PROD_DRY"] = srcBundle });
        var adminTool = new ManageAdminTool(resolver);

        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_wr_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var res = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_webresource",
                solution_name: "abiz_union_hub",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD_DRY",
                    ["target_env"] = "DEV2",
                    ["target_solution"] = "abiz_union_hub_unmanaged",
                    ["workspace_dir"] = tempRoot,
                    ["checkpoint_dir"] = ".solution-rea/abiz_union_hub",
                    ["mode"] = "extract"
                });

            Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
            var sc = res.StructuredContent!.Value;
            Assert.AreEqual(3, sc.GetProperty("TotalCount").GetInt32());
            Assert.AreEqual(1, sc.GetProperty("CustomScriptsCount").GetInt32());
            Assert.AreEqual(1, sc.GetProperty("DevKitGeneratedCount").GetInt32());
            Assert.AreEqual(1, sc.GetProperty("StaticAssetsCount").GetInt32());
            Assert.AreEqual("WebResource", sc.GetProperty("RecommendedProjectType").GetString());

            var manifestPath = sc.GetProperty("ManifestPath").GetString()!;
            var planPath = sc.GetProperty("PlanMarkdownPath").GetString()!;
            var extractedDir = sc.GetProperty("ExtractedDirectory").GetString()!;

            Assert.IsTrue(File.Exists(manifestPath));
            Assert.IsTrue(File.Exists(planPath));
            Assert.IsTrue(File.Exists(Path.Combine(extractedDir, "entities", "abiz_member.js")));
            Assert.IsTrue(File.Exists(Path.Combine(extractedDir, "entities", "abiz_member.form.min.js")));
            Assert.IsTrue(File.Exists(Path.Combine(extractedDir, "icons", "union.svg")));

            var manifestJson = File.ReadAllText(manifestPath);
            StringAssert.Contains(manifestJson, "\"category\": \"custom_scripts\"");
            StringAssert.Contains(manifestJson, "\"category\": \"devkit_generated\"");
            StringAssert.Contains(manifestJson, "\"category\": \"static_assets\"");
            StringAssert.Contains(manifestJson, "\"relativePath\": \"entities/abiz_member.js\"");

            var planMd = File.ReadAllText(planPath);
            StringAssert.Contains(planMd, "devkit new-project --type WebResource --name \"Abiz.WebResource\"");
            StringAssert.Contains(planMd, "abiz_union_hub.slnx");
            StringAssert.Contains(planMd, "rea_scan_guids");
            StringAssert.Contains(planMd, "devkit webresource --json");
            StringAssert.Contains(planMd, "abiz_union_hub_unmanaged");

            // Path traversal and rooted paths must be rejected
            Assert.Throws<InvalidOperationException>(() => WebResourceReversePipeline.ValidateAndBuildRelativePath("abiz_/../evil.js", "abiz"));
            Assert.Throws<InvalidOperationException>(() => WebResourceReversePipeline.ValidateAndBuildRelativePath("/etc/passwd", "abiz"));
            Assert.Throws<InvalidOperationException>(() => WebResourceReversePipeline.ValidateAndBuildRelativePath("abiz_\\evil.js", "abiz"));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaReport_CapturesMetadataAndGeneratesPlan_And_ManageReportDownloadSucceedsWhenDryRunTrue()
    {
        var solId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var reportId = Guid.NewGuid();
        var parentReportId = Guid.NewGuid();
        const string sampleRdl = "<Report xmlns=\"http://schemas.microsoft.com/sqlserver/reporting/2016/01/reportdefinition\"><Body/></Report>";

        using var srcFake = new FakeSdkClient();
        srcFake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "publisher" && id == pubId)
                return new Entity("publisher", pubId) { ["customizationprefix"] = "abiz" };
            if (entity == "report" && id == reportId)
                return new Entity("report", reportId)
                {
                    ["name"] = "Union Summary",
                    ["filename"] = "UnionSummary.rdl",
                    ["description"] = "Monthly union summary",
                    ["languagecode"] = 1033,
                    ["bodytext"] = sampleRdl,
                    ["reporttypecode"] = new OptionSetValue(1),
                    ["parentreportid"] = new EntityReference("report", parentReportId) { Name = "Master Report" }
                };
            throw new InvalidOperationException($"Unexpected Retrieve: {entity}");
        };
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", solId)
                {
                    ["uniquename"] = "abiz_union_hub",
                    ["ismanaged"] = true,
                    ["publisherid"] = new EntityReference("publisher", pubId)
                }]);
            if (qe.EntityName == "solutioncomponent")
                return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = reportId }]);
            if (qe.EntityName == "report")
                return new EntityCollection([new Entity("report", reportId)
                {
                    ["name"] = "Union Summary",
                    ["filename"] = "UnionSummary.rdl",
                    ["description"] = "Monthly union summary",
                    ["languagecode"] = 1033,
                    ["bodytext"] = sampleRdl,
                    ["reporttypecode"] = new OptionSetValue(1),
                    ["parentreportid"] = new EntityReference("report", parentReportId) { Name = "Master Report" }
                }]);
            if (qe.EntityName == "reportcategory")
                return new EntityCollection([new Entity("reportcategory", Guid.NewGuid())
                {
                    ["reportid"] = new EntityReference("report", reportId),
                    ["categorycode"] = new OptionSetValue(1)
                }]);
            if (qe.EntityName == "reportentity")
                return new EntityCollection([new Entity("reportentity", Guid.NewGuid())
                {
                    ["reportid"] = new EntityReference("report", reportId),
                    ["objecttypecode"] = "abiz_union"
                }]);
            if (qe.EntityName == "reportvisibility")
                return new EntityCollection([new Entity("reportvisibility", Guid.NewGuid())
                {
                    ["reportid"] = new EntityReference("report", reportId),
                    ["visibilitycode"] = new OptionSetValue(1)
                }]);
            return new EntityCollection();
        };

        // 1. rea_report succeeds when source_env has dryRun=true
        using var srcBundle = Bundle("PROD_DRY", srcFake, dryRun: true, host: "prod.crm.dynamics.com");
        var resolver = new SimpleResolver(new Dictionary<string, ConnectionBundle> { ["PROD_DRY"] = srcBundle });
        var adminTool = new ManageAdminTool(resolver);

        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_rpt_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var res = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_report",
                solution_name: "abiz_union_hub",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD_DRY",
                    ["target_env"] = "DEV2",
                    ["target_solution"] = "abiz_union_hub_unmanaged",
                    ["workspace_dir"] = tempRoot,
                    ["checkpoint_dir"] = ".solution-rea/abiz_union_hub",
                    ["mode"] = "extract"
                });

            Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
            var sc = res.StructuredContent!.Value;
            Assert.AreEqual(1, sc.GetProperty("TotalCount").GetInt32());

            var manifestPath = sc.GetProperty("ManifestPath").GetString()!;
            var planPath = sc.GetProperty("PlanMarkdownPath").GetString()!;
            var extractedDir = sc.GetProperty("ExtractedDirectory").GetString()!;

            Assert.IsTrue(File.Exists(manifestPath));
            Assert.IsTrue(File.Exists(planPath));
            Assert.IsTrue(File.Exists(Path.Combine(extractedDir, "UnionSummary.rdl")));

            var manifest = File.ReadAllText(manifestPath);
            StringAssert.Contains(manifest, "\"languageCode\": 1033");
            StringAssert.Contains(manifest, "\"abiz_union\"");
            StringAssert.Contains(manifest, "\"Master Report\"");

            var planMd = File.ReadAllText(planPath);
            StringAssert.Contains(planMd, "devkit new-project --type Report --name \"Abiz.Report\"");
            StringAssert.Contains(planMd, "devkit report --type upload --create --file \"UnionSummary.rdl\" --report \"Union Summary\" --language 1033 --solution \"abiz_union_hub_unmanaged\"");
            StringAssert.Contains(planMd, "manage_assets(resource='report', action='update'");
            StringAssert.Contains(planMd, "\"related_entities\":[\"abiz_union\"]");
            StringAssert.Contains(planMd, "\"parent_report\":\"Master Report\"");

            // 2. manage_assets(report, download) MUST succeed when DryRun = true (read-only Dataverse operation)
            var reportTool = new ManageReportTool(
                srcFake.Client,
                new McpDryRunOptions { DryRun = true },
                new McpExecutionContext(true),
                new StubConnInfo("prod.crm.dynamics.com"));

            var downloadOutDir = Path.Combine(tempRoot, "downloaded-reports");
            var dlResult = await reportTool.manage_report(
                server: null!,
                action: "download",
                report_id: reportId.ToString("D"),
                output_folder: downloadOutDir);

            Assert.IsFalse(dlResult.IsError == true, dlResult.Content[0].ToString());
            var dlSc = dlResult.StructuredContent!.Value;
            Assert.AreEqual("downloaded", dlSc.GetProperty("status").GetString());
            var savedPath = dlSc.GetProperty("savedPath").GetString()!;
            Assert.IsTrue(File.Exists(savedPath), $"Expected downloaded RDL at '{savedPath}'.");
            StringAssert.Contains(File.ReadAllText(savedPath), "<Report");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void PcfReverseHelper_EmitsReaPcfPlan_And_PromptAndGuideReferenceAllFourPlans()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_pcf_plan_" + Guid.NewGuid().ToString("N"));
        try
        {
            var bundleFile = new PcfAssetFile("cc_Abiz.Union.Timeline/bundle.js", "bundle.js", 3, Encoding.UTF8.GetBytes("function __webpack_require__() {}"));
            var extracted = new PcfExtractResult(
                CustomControlId: Guid.NewGuid(),
                Name: "abiz_Union.Timeline",
                Version: "1.0.0",
                CompatibleDataTypes: null,
                IsManaged: true,
                ManifestXml: "<manifest><control namespace=\"Abiz.Union\" constructor=\"Timeline\" version=\"1.0.0\"/></manifest>",
                Namespace: "Abiz.Union",
                Constructor: "Timeline",
                Assets: [bundleFile],
                BundleJs: bundleFile);

            var ws = PcfReverseHelper.PrepareReverseWorkspace(extracted, tempDir, "D:/work/abiz_union_hub");
            Assert.AreEqual("REA-PCF-PLAN.md", Path.GetFileName(ws.PlanMarkdownPath));
            Assert.IsTrue(File.Exists(ws.PlanMarkdownPath));
            var pcfPlan = File.ReadAllText(ws.PlanMarkdownPath);
            StringAssert.Contains(pcfPlan, "npx webcrack");
            StringAssert.Contains(pcfPlan, "npm run build");
            StringAssert.Contains(pcfPlan, "D:/work/abiz_union_hub");

            var guide = InstructionResources.SolutionReaGuide();
            StringAssert.Contains(guide, "REA-WEBRESOURCE-PLAN.md");
            StringAssert.Contains(guide, "REA-REPORT-PLAN.md");
            StringAssert.Contains(guide, "REA-PLUGIN-PLAN.md");
            StringAssert.Contains(guide, "REA-PCF-PLAN.md");
            StringAssert.Contains(guide, "DevKit Source Workspace");

            var prompt = DevKitPrompts.SolutionRea("PROD", "DEV2", "abiz_union_hub");
            StringAssert.Contains(prompt, "REA-WEBRESOURCE-PLAN.md");
            StringAssert.Contains(prompt, "REA-REPORT-PLAN.md");
            StringAssert.Contains(prompt, "REA-PLUGIN-PLAN.md");
            StringAssert.Contains(prompt, "REA-PCF-PLAN.md");
            StringAssert.Contains(prompt, "DevKit Source Workspace");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
