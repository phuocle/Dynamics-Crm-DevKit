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
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.SolutionPackaging;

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
                        ["content"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("function onLoad() { console.log('member'); }")),
                        ["dependencyxml"] = "<Dependencies><Dependency componentType=\"WebResource\"><Library name=\"abiz_/entities/abiz_member.form.min.js\" displayName=\"Member Form Wrapper\" languagecode=\"\" description=\"\" libraryUniqueId=\"{11111111-1111-1111-1111-111111111111}\" /></Dependency></Dependencies>"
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
            StringAssert.Contains(manifestJson, "\"dependencies\": [");
            StringAssert.Contains(manifestJson, "abiz_/entities/abiz_member.form.min.js");

            var planMd = File.ReadAllText(planPath);
            StringAssert.Contains(planMd, "Web Resource Dependencies");
            StringAssert.Contains(planMd, "`abiz_/entities/abiz_member.js` -> `abiz_/entities/abiz_member.form.min.js`");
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
            StringAssert.Contains(prompt, "REA-UI-PLAN.md");
            StringAssert.Contains(prompt, "REA-WEBRESOURCE-PLAN.md");
            StringAssert.Contains(prompt, "REA-REPORT-PLAN.md");
            StringAssert.Contains(prompt, "REA-PLUGIN-PLAN.md");
            StringAssert.Contains(prompt, "REA-PCF-PLAN.md");
            StringAssert.Contains(prompt, "DevKit Source Workspace");
            StringAssert.Contains(prompt, "Pre-Publish Verification Gate");
            StringAssert.Contains(prompt, "INCOMPLETE");
            StringAssert.Contains(guide, "isFullEntity");
            StringAssert.Contains(guide, "REA-UI-PLAN.md");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaUi_DiscoversFullEntitiesByObjectTypeCode_AndExplicitComponents_StaysUnder128Kb_AndAllowsSourceDryRun()
    {
        var solId = Guid.NewGuid();
        var fullEntityMetaId = Guid.NewGuid();
        var memberFormId = Guid.NewGuid();
        var memberViewId = Guid.NewGuid();
        var dashboardId = Guid.NewGuid();
        var explicitContactViewId = Guid.NewGuid();
        var chartId = Guid.NewGuid();
        var gridConfigId = Guid.NewGuid();
        var appActionId = Guid.NewGuid();
        var siteMapId = Guid.NewGuid();

        var largeComment = new string('x', 200_000); // > 128 KB raw formxml — must NOT leak inline!
        var memberFormXml = $$"""
            <form>
              <!-- {{largeComment}} -->
              <formLibraries>
                <Library name="abiz_/entities/abiz_member.js" />
              </formLibraries>
              <events>
                <event name="onload">
                  <Handlers>
                    <Handler functionName="onLoad" libraryName="abiz_/entities/abiz_member.js" />
                  </Handlers>
                </event>
              </events>
              <tabs>
                <tab name="general">
                  <columns><column><sections><section name="sec1"><rows><row><cell>
                    <control id="subgrid_orders" classid="{E7A81278-8635-4D9E-8D4D-59480B391C5B}" />
                  </cell></row></rows></section></sections></column></columns>
                </tab>
              </tabs>
              <controlDescriptions>
                <controlDescription>
                  <customControl name="abiz_Union.Timeline" />
                </controlDescription>
              </controlDescriptions>
            </form>
            """;

        var queriedFormWithIntOtc = false;
        var queriedViewWithIntOtc = false;

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest rer && rer.MetadataId == fullEntityMetaId)
            {
                var meta = new EntityMetadata { LogicalName = "abiz_member" };
                typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(meta, 10456);
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } };
            }
            throw new InvalidOperationException($"Unexpected Execute: {req.GetType().Name}");
        };
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "abiz_union_hub", ["ismanaged"] = true }]);

            if (qe.EntityName == "solutioncomponent")
                return new EntityCollection(
                [
                    // Full custom table (rootcomponentbehavior = 0) — NO explicit systemform/savedquery rows for abiz_member!
                    new Entity("solutioncomponent", Guid.NewGuid())
                    {
                        ["objectid"] = fullEntityMetaId,
                        ["componenttype"] = new OptionSetValue(UiReversePipeline.EntityComponentType),
                        ["rootcomponentbehavior"] = new OptionSetValue(0)
                    },
                    // Explicit Dashboard (type 60), Contact View (type 26), SiteMap (type 62), Modern Command (type 10358)
                    new Entity("solutioncomponent", Guid.NewGuid())
                    {
                        ["objectid"] = dashboardId,
                        ["componenttype"] = new OptionSetValue(UiReversePipeline.SystemFormComponentType),
                        ["rootcomponentbehavior"] = new OptionSetValue(0)
                    },
                    new Entity("solutioncomponent", Guid.NewGuid())
                    {
                        ["objectid"] = explicitContactViewId,
                        ["componenttype"] = new OptionSetValue(UiReversePipeline.SavedQueryComponentType),
                        ["rootcomponentbehavior"] = new OptionSetValue(0)
                    },
                    new Entity("solutioncomponent", Guid.NewGuid())
                    {
                        ["objectid"] = siteMapId,
                        ["componenttype"] = new OptionSetValue(UiReversePipeline.SiteMapComponentType),
                        ["rootcomponentbehavior"] = new OptionSetValue(0)
                    },
                    new Entity("solutioncomponent", Guid.NewGuid())
                    {
                        ["objectid"] = appActionId,
                        ["componenttype"] = new OptionSetValue(UiReversePipeline.AppActionComponentType),
                        ["rootcomponentbehavior"] = new OptionSetValue(0)
                    }
                ]);

            if (qe.EntityName == "systemform")
            {
                var cond = qe.Criteria.Conditions.First();
                if (cond.AttributeName == "objecttypecode" && cond.Values.Contains(10456))
                {
                    queriedFormWithIntOtc = true;
                    return new EntityCollection([new Entity("systemform", memberFormId)
                    {
                        ["name"] = "Member Main Form",
                        ["objecttypecode"] = "abiz_member",
                        ["type"] = new OptionSetValue(2),
                        ["isdefault"] = true,
                        ["formxml"] = memberFormXml
                    }]);
                }
                if (cond.AttributeName == "formid" && cond.Values.Contains(dashboardId))
                {
                    return new EntityCollection([new Entity("systemform", dashboardId)
                    {
                        ["name"] = "Union Hub Dashboard",
                        ["objecttypecode"] = "none",
                        ["type"] = new OptionSetValue(0),
                        ["isdefault"] = false,
                        ["formxml"] = "<form><tabs/></form>"
                    }]);
                }
            }

            if (qe.EntityName == "savedquery")
            {
                var cond = qe.Criteria.Conditions.First();
                if (cond.AttributeName == "returnedtypecode" && cond.Values.Contains(10456))
                {
                    queriedViewWithIntOtc = true;
                    return new EntityCollection([new Entity("savedquery", memberViewId)
                    {
                        ["name"] = "Active Members",
                        ["returnedtypecode"] = "abiz_member",
                        ["querytype"] = 0,
                        ["isdefault"] = true,
                        ["fetchxml"] = "<fetch><entity name='abiz_member'/></fetch>",
                        ["layoutxml"] = "<grid name='resultset'/>"
                    }]);
                }
                if (cond.AttributeName == "savedqueryid" && cond.Values.Contains(explicitContactViewId))
                {
                    return new EntityCollection([new Entity("savedquery", explicitContactViewId)
                    {
                        ["name"] = "Union Contacts",
                        ["returnedtypecode"] = "contact",
                        ["querytype"] = 0,
                        ["isdefault"] = false,
                        ["fetchxml"] = "<fetch><entity name='contact'/></fetch>",
                        ["layoutxml"] = "<grid name='resultset'/>"
                    }]);
                }
            }

            if (qe.EntityName == "savedqueryvisualization")
            {
                return new EntityCollection([new Entity("savedqueryvisualization", chartId)
                {
                    ["name"] = "Members by Status",
                    ["primaryentitytypecode"] = "abiz_member",
                    ["isdefault"] = true
                }]);
            }

            if (qe.EntityName == "customcontroldefaultconfig")
            {
                return new EntityCollection([new Entity("customcontroldefaultconfig", gridConfigId)
                {
                    ["primaryentitytypecode"] = "abiz_member",
                    ["controldescriptionxml"] = "<controlDescriptions><controlDescription><customControl name='abiz_Union.Grid'/></controlDescription></controlDescriptions>"
                }]);
            }

            if (qe.EntityName == "appaction")
            {
                return new EntityCollection(
                [
                    new Entity("appaction", appActionId)
                    {
                        ["name"] = "Approve Member",
                        ["uniquename"] = "abiz_ApproveMember",
                        ["contextentity"] = "abiz_member",
                        ["location"] = new OptionSetValue(0),
                        ["type"] = new OptionSetValue(0),
                        ["hidden"] = false,
                        ["onclickeventtype"] = new OptionSetValue(2),
                        ["onclickeventjavascriptfunctionname"] = "approveMember"
                    },
                    new Entity("appaction", Guid.NewGuid())
                    {
                        ["name"] = "Delete",
                        ["uniquename"] = "abiz_HideDelete",
                        ["contextentity"] = "abiz_member",
                        ["location"] = new OptionSetValue(0),
                        ["type"] = new OptionSetValue(0),
                        ["hidden"] = true
                    }
                ]);
            }

            if (qe.EntityName == "ribbondiffs")
            {
                return new EntityCollection(
                [
                    new Entity("ribbondiffs", Guid.NewGuid())
                    {
                        ["entity"] = "abiz_member",
                        ["difftype"] = new OptionSetValue(0),
                        ["rdx"] = "<CustomAction Id=\"abiz.member.Approve.CA\" Location=\"Mscrm.Form.abiz_member.MainTab.Save.Controls._children\"><CommandUIDefinition><Button Id=\"abiz.member.Approve\" Command=\"abiz.member.Approve.Cmd\" /></CommandUIDefinition></CustomAction>"
                    },
                    new Entity("ribbondiffs", Guid.NewGuid())
                    {
                        ["entity"] = "abiz_member",
                        ["difftype"] = new OptionSetValue(1),
                        ["rdx"] = "<HideCustomAction HideActionId=\"abiz.member.HideDelete\" Location=\"Mscrm.Form.abiz_member.Delete\" />"
                    },
                    new Entity("ribbondiffs", Guid.NewGuid())
                    {
                        ["entity"] = null, // global applicationribbon
                        ["difftype"] = new OptionSetValue(0),
                        ["rdx"] = "<CustomAction Id=\"abiz.global.Help.CA\" Location=\"Mscrm.GlobalTab.Actions.Controls._children\"><CommandUIDefinition><Button Id=\"abiz.global.Help\" /></CommandUIDefinition></CustomAction>"
                    }
                ]);
            }

            if (qe.EntityName == "ribboncommands")
            {
                return new EntityCollection(
                [
                    new Entity("ribboncommands", Guid.NewGuid())
                    {
                        ["entity"] = "abiz_member",
                        ["command"] = "abiz.member.Approve.Cmd",
                        ["commanddefinition"] = "<CommandDefinition Id=\"abiz.member.Approve.Cmd\"><Actions><JavaScriptFunction FunctionName=\"approveMember\" Library=\"$webresource:abiz_/entities/abiz_member.js\" /></Actions></CommandDefinition>"
                    }
                ]);
            }

            return new EntityCollection();
        };

        // source_env has dryRun=true — rea_ui is read-only and MUST succeed!
        using var srcBundle = Bundle("PROD_DRY", srcFake, dryRun: true, host: "prod.crm.dynamics.com");
        var resolver = new SimpleResolver(new Dictionary<string, ConnectionBundle> { ["PROD_DRY"] = srcBundle });
        var adminTool = new ManageAdminTool(resolver);

        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_ui_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var res = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_ui",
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
            Assert.IsTrue(queriedFormWithIntOtc, "Expected systemform query to use integer ObjectTypeCode 10456 for fullEntity.");
            Assert.IsTrue(queriedViewWithIntOtc, "Expected savedquery query to use integer ObjectTypeCode 10456 for fullEntity.");

            // Inline MCP response MUST stay well under 128 KB even when formxml is > 200 KB!
            var inlineJson = res.StructuredContent!.Value.GetRawText();
            Assert.IsTrue(Encoding.UTF8.GetByteCount(inlineJson) < 128 * 1024,
                $"Inline rea_ui response exceeded 128 KB ({Encoding.UTF8.GetByteCount(inlineJson)} bytes).");

            var totals = res.StructuredContent.Value.GetProperty("totals");
            Assert.AreEqual(1, totals.GetProperty("fullEntities").GetInt32());
            Assert.AreEqual(1, totals.GetProperty("forms").GetInt32());
            Assert.AreEqual(2, totals.GetProperty("views").GetInt32()); // 1 from fullEntity + 1 explicit contact view
            Assert.AreEqual(1, totals.GetProperty("charts").GetInt32());
            Assert.AreEqual(1, totals.GetProperty("dashboards").GetInt32());
            Assert.AreEqual(1, totals.GetProperty("tableGridPcfs").GetInt32());
            Assert.AreEqual(2, totals.GetProperty("ribbons").GetInt32()); // abiz_member + applicationribbon
            Assert.AreEqual(2, totals.GetProperty("appActions").GetInt32());
            Assert.AreEqual(1, totals.GetProperty("siteMaps").GetInt32());

            var manifestPath = res.StructuredContent.Value.GetProperty("ManifestPath").GetString()!;
            var planPath = res.StructuredContent.Value.GetProperty("PlanMarkdownPath").GetString()!;
            var commandsPath = res.StructuredContent.Value.GetProperty("CommandsFilePath").GetString()!;
            var outDir = res.StructuredContent.Value.GetProperty("OutputDirectory").GetString()!;

            Assert.IsTrue(File.Exists(manifestPath));
            Assert.IsTrue(File.Exists(planPath));
            Assert.IsTrue(File.Exists(commandsPath));
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "forms", "abiz_member", "Member Main Form.xml")));
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "views", "abiz_member", "Active Members.json")));
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "views", "contact", "Union Contacts.json")));
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "dashboards", "Union Hub Dashboard.xml")));
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "ribbon", "abiz_member.ribbondiff.xml")));
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "ribbon", "applicationribbon.ribbondiff.xml")));

            var manifestJson = File.ReadAllText(manifestPath);
            StringAssert.Contains(manifestJson, "\"ribbons\":");
            StringAssert.Contains(manifestJson, "abiz_/entities/abiz_member.js");

            var planMd = File.ReadAllText(planPath);
            StringAssert.Contains(planMd, "`abiz_member` (fullEntity, OTC=10456)");
            StringAssert.Contains(planMd, "abiz_/entities/abiz_member.js");
            StringAssert.Contains(planMd, "subgrids=1");
            StringAssert.Contains(planMd, "abiz_Union.Timeline");
            StringAssert.Contains(planMd, "Union Hub Dashboard");
            StringAssert.Contains(planMd, "## Classic Ribbon Replay Plan");
            StringAssert.Contains(planMd, "manage_commanding(resource='ribbon', action='update', env='DEV2', entity_name='abiz_member', solution_name='abiz_union_hub_unmanaged'");
            StringAssert.Contains(planMd, "\"publish\":false");
            StringAssert.Contains(planMd, "## Modern Commands (`appaction`) Replay Plan");
            StringAssert.Contains(planMd, "Hide OOB Commands (`action='hide'`)");
            StringAssert.Contains(planMd, "Custom Button / Flyout / Split");
            StringAssert.Contains(planMd, "manage_ui(resource='view'");
            StringAssert.Contains(planMd, "id-map.json");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ManageCommanding_RibbonList_SupportsSolutionNameAndAllRibbonsWithoutHardcodingDevkitRibbon()
    {
        var solId = Guid.NewGuid();
        var queriedSolutionId = Guid.Empty;
        var queriedAllWithoutIsManagedFilter = false;

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "abiz_union_hub", ["ismanaged"] = true }]);

            if (qe.EntityName == "ribbondiffs")
            {
                var solCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "solutionid");
                if (solCond != null)
                {
                    queriedSolutionId = (Guid)solCond.Values[0];
                    return new EntityCollection([new Entity("ribbondiffs", Guid.NewGuid())
                    {
                        ["entity"] = "abiz_member",
                        ["difftype"] = new OptionSetValue(0),
                        ["rdx"] = "<CustomAction Id=\"abiz.CA\" />"
                    }]);
                }

                if (!qe.Criteria.Conditions.Any(c => c.AttributeName == "ismanaged"))
                    queriedAllWithoutIsManagedFilter = true;

                return new EntityCollection(
                [
                    new Entity("ribbondiffs", Guid.NewGuid()) { ["entity"] = "abiz_member", ["difftype"] = new OptionSetValue(0), ["rdx"] = "<CustomAction Id=\"abiz.CA\" />" },
                    new Entity("ribbondiffs", Guid.NewGuid()) { ["entity"] = null, ["difftype"] = new OptionSetValue(0), ["rdx"] = "<CustomAction Id=\"global.CA\" />" }
                ]);
            }

            return new EntityCollection();
        };

        using var bundle = Bundle("PROD_DRY", fake, dryRun: true, host: "prod.crm.dynamics.com");
        var resolver = new SimpleResolver(new Dictionary<string, ConnectionBundle> { ["PROD_DRY"] = bundle });
        var commandingTool = new ManageCommandingTool(resolver);

        // 1. With solution_name='abiz_union_hub' -> scopes to that solution (even if managed!)
        var bySol = await commandingTool.InvokeAsync(
            server: null!,
            resource: "ribbon",
            action: "list",
            solution_name: "abiz_union_hub",
            env: "PROD_DRY");
        Assert.IsFalse(bySol.IsError == true, bySol.Content[0].ToString());
        Assert.AreEqual(solId, queriedSolutionId);
        var bySolEntities = bySol.StructuredContent!.Value.GetProperty("entities").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.AreEqual(new[] { "abiz_member" }, bySolEntities);

        // 2. Without solution_name -> returns ALL entities with ribbondiffs (including managed + applicationribbon)
        var all = await commandingTool.InvokeAsync(
            server: null!,
            resource: "ribbon",
            action: "list",
            env: "PROD_DRY");
        Assert.IsFalse(all.IsError == true, all.Content[0].ToString());
        Assert.IsTrue(queriedAllWithoutIsManagedFilter);
        var allEntities = all.StructuredContent!.Value.GetProperty("entities").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.AreEquivalent(new[] { "abiz_member", "applicationribbon" }, allEntities);
    }

    [TestMethod]
    public async Task ReaUi_ExtractsTableGridControlsJson_AppModulesJson_AndAppActionLocations()
    {
        var solId = Guid.NewGuid();
        var customEntityMetaId = Guid.NewGuid();
        var gridConfigId = Guid.NewGuid();
        var appModuleId = Guid.NewGuid();
        var appModuleUniqueId = Guid.NewGuid();
        var hideActionId = Guid.NewGuid();

        const string gridXml = """
            <controlDescriptions>
              <controlDescription forControl="{00000000-0000-0000-0000-000000000001}">
                <customControl formFactor="0" name="Microsoft.PowerApps.PowerAppsOneGrid">
                  <parameters><GridCustomizerControlFullName type="SingleLine.Text">abiz_Abiz.UnionGridCustomizer</GridCustomizerControlFullName></parameters>
                </customControl>
                <customControl formFactor="1" name="Microsoft.PowerApps.PowerAppsOneGrid">
                  <parameters><GridCustomizerControlFullName type="SingleLine.Text">abiz_Abiz.UnionGridCustomizer</GridCustomizerControlFullName></parameters>
                </customControl>
                <customControl formFactor="2" name="Microsoft.PowerApps.PowerAppsOneGrid">
                  <parameters><GridCustomizerControlFullName type="SingleLine.Text">abiz_Abiz.UnionGridCustomizer</GridCustomizerControlFullName></parameters>
                </customControl>
              </controlDescription>
            </controlDescriptions>
            """;

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest re && re.MetadataId == customEntityMetaId)
            {
                var meta = new EntityMetadata { LogicalName = "abiz_member" };
                typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(meta, 10910);
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = meta;
                return resp;
            }
            return new OrganizationResponse();
        };
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "abiz_union_hub", ["ismanaged"] = true }]);
            if (qe.EntityName == "solutioncomponent")
                return new EntityCollection(
                [
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = customEntityMetaId, ["componenttype"] = new OptionSetValue(1), ["rootcomponentbehavior"] = new OptionSetValue(0) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = appModuleId, ["componenttype"] = new OptionSetValue(80), ["rootcomponentbehavior"] = new OptionSetValue(0) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = hideActionId, ["componenttype"] = new OptionSetValue(10358), ["rootcomponentbehavior"] = new OptionSetValue(0) }
                ]);
            if (qe.EntityName == "customcontroldefaultconfig")
                return new EntityCollection([new Entity("customcontroldefaultconfig", gridConfigId)
                {
                    ["primaryentitytypecode"] = 10910,
                    ["controldescriptionxml"] = gridXml
                }]);
            if (qe.EntityName == "appmodule")
                return new EntityCollection([new Entity("appmodule", appModuleId)
                {
                    ["appmoduleidunique"] = appModuleUniqueId,
                    ["uniquename"] = "abiz_UnionHub",
                    ["name"] = "Union Hub",
                    ["configxml"] = "<AppModuleConfig><navigationOptions><showHome>false</showHome><showRecents>false</showRecents><showPinned>true</showPinned><enableCollapsibleGroups>true</enableCollapsibleGroups></navigationOptions></AppModuleConfig>"
                }]);
            if (qe.EntityName == "appmodulecomponent")
                return new EntityCollection(
                [
                    new Entity("appmodulecomponent", Guid.NewGuid()) { ["appmoduleidunique"] = appModuleUniqueId, ["objectid"] = customEntityMetaId, ["componenttype"] = new OptionSetValue(1) },
                    new Entity("appmodulecomponent", Guid.NewGuid()) { ["appmoduleidunique"] = appModuleUniqueId, ["objectid"] = Guid.NewGuid(), ["componenttype"] = new OptionSetValue(26) }
                ]);
            if (qe.EntityName == "appaction")
                return new EntityCollection([new Entity("appaction", hideActionId)
                {
                    ["name"] = "NewRecord",
                    ["uniquename"] = "abiz_HideNewRecord",
                    ["contextentity"] = "abiz_member",
                    ["location"] = new OptionSetValue(2),
                    ["hidden"] = true
                }]);
            return new EntityCollection();
        };

        using var srcBundle = Bundle("PROD_DRY", srcFake, dryRun: true, host: "prod.crm.dynamics.com");
        var resolver = new SimpleResolver(new Dictionary<string, ConnectionBundle> { ["PROD_DRY"] = srcBundle });
        var adminTool = new ManageAdminTool(resolver);

        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_ui_grid_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var res = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_ui",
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
            Assert.AreEqual(1, sc.GetProperty("totals").GetProperty("tableGridPcfs").GetInt32());
            Assert.AreEqual(1, sc.GetProperty("totals").GetProperty("appModules").GetInt32());

            var gridPath = sc.GetProperty("GridControlsFilePath").GetString()!;
            Assert.IsTrue(File.Exists(gridPath));
            var gridJson = File.ReadAllText(gridPath);
            StringAssert.Contains(gridJson, "Microsoft.PowerApps.PowerAppsOneGrid");
            StringAssert.Contains(gridJson, "abiz_Abiz.UnionGridCustomizer");
            StringAssert.Contains(gridJson, "\"formFactor\": 0");
            StringAssert.Contains(gridJson, "\"formFactor\": 1");
            StringAssert.Contains(gridJson, "\"formFactor\": 2");

            var appPath = sc.GetProperty("AppModulesFilePath").GetString()!;
            Assert.IsTrue(File.Exists(appPath));
            var appJson = File.ReadAllText(appPath);
            StringAssert.Contains(appJson, "\"showHome\": \"false\"");
            StringAssert.Contains(appJson, "\"enableCollapsibleGroups\": \"true\"");

            var planMd = File.ReadAllText(sc.GetProperty("PlanMarkdownPath").GetString()!);
            StringAssert.Contains(planMd, "## Table Grid PCF Replay Plan (`03-ui/grid-controls.json`)");
            StringAssert.Contains(planMd, "GridCustomizerControlFullName=abiz_Abiz.UnionGridCustomizer");
            StringAssert.Contains(planMd, "## AppModule Replay Plan (`03-ui/appmodules.json`)");
            StringAssert.Contains(planMd, "[location=`SubGrid` (2)]");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaPreflight_ExtractsSchemaParityChecklist_WithPublisherCasingCustomKeysStatusLabelsAndOobOverrides()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var solId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var customEntityId = Guid.NewGuid();
        var contactEntityId = Guid.NewGuid();
        var emailAttrId = Guid.NewGuid();

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
            {
                var r = new WhoAmIResponse();
                r.Results["OrganizationId"] = srcOrgId;
                return r;
            }
            if (req is RetrieveEntityRequest re && re.MetadataId == customEntityId)
            {
                var meta = new EntityMetadata { LogicalName = "abiz_bank", SchemaName = "abiz_bank", ChangeTrackingEnabled = true, SyncToExternalSearchIndex = true };
                typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(meta, true);
                typeof(EntityMetadata).GetProperty("PrimaryNameAttribute")!.SetValue(meta, "abiz_name");
                typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(meta, 10911);
                var primary = new StringAttributeMetadata { LogicalName = "abiz_name", SchemaName = "abiz_name", RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired), IsAuditEnabled = new BooleanManagedProperty(true) };
                var status = new StatusAttributeMetadata
                {
                    LogicalName = "statuscode",
                    OptionSet = new OptionSetMetadata(new OptionMetadataCollection
                    {
                        new StatusOptionMetadata { Value = 1, State = 0, Label = new Label("Draft", 1033) },
                        new StatusOptionMetadata { Value = 2, State = 1, Label = new Label("Posted", 1033) }
                    })
                };
                typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(meta, new AttributeMetadata[] { primary, status });
                var key = new EntityKeyMetadata { SchemaName = "abiz_employee_account_key", LogicalName = "abiz_employee_account_key", KeyAttributes = ["abiz_employeeid", "abiz_accountno"] };
                typeof(EntityMetadata).GetProperty("Keys")!.SetValue(meta, new[] { key });
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = meta;
                return resp;
            }
            if (req is RetrieveEntityRequest re2 && re2.MetadataId == contactEntityId)
            {
                var meta = new EntityMetadata
                {
                    LogicalName = "contact",
                    SchemaName = "Contact",
                    DisplayName = new Label("Employee", 1033),
                    DisplayCollectionName = new Label("Employees", 1033)
                };
                typeof(EntityMetadata).GetProperty("IsCustomEntity")!.SetValue(meta, false);
                typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(meta, 2);
                var email = new StringAttributeMetadata { MetadataId = emailAttrId, LogicalName = "emailaddress1", SchemaName = "EMailAddress1", RequiredLevel = new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired), IsAuditEnabled = new BooleanManagedProperty(true) };
                typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(meta, new AttributeMetadata[] { email });
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = meta;
                return resp;
            }
            return new OrganizationResponse();
        };
        srcFake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "publisher" && id == pubId)
                return new Entity("publisher", pubId)
                {
                    ["uniquename"] = "abiz",
                    ["friendlyname"] = "ABIZ",
                    ["customizationprefix"] = "abiz",
                    ["customizationoptionvalueprefix"] = 10000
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
                    ["version"] = "1.0.0.0",
                    ["publisherid"] = new EntityReference("publisher", pubId)
                }]);
            if (qe.EntityName == "solutioncomponent")
                return new EntityCollection(
                [
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = customEntityId, ["componenttype"] = new OptionSetValue(1) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = contactEntityId, ["componenttype"] = new OptionSetValue(1) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = emailAttrId, ["componenttype"] = new OptionSetValue(2) }
                ]);
            return new EntityCollection();
        };

        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
            {
                var r = new WhoAmIResponse();
                r.Results["OrganizationId"] = dstOrgId;
                return r;
            }
            return new OrganizationResponse();
        };
        dstFake.OnRetrieveMultiple = _ => new EntityCollection();

        using var srcBundle = Bundle("PROD_DRY", srcFake, dryRun: true, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, dryRun: false, host: "dev2.crm.dynamics.com");
        var resolver = new SimpleResolver(new Dictionary<string, ConnectionBundle> { ["PROD_DRY"] = srcBundle, ["DEV2"] = dstBundle });
        var adminTool = new ManageAdminTool(resolver);

        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_preflight_schema_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var res = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_preflight",
                target: "abiz_union_hub",
                solution_name: "abiz_union_hub_unmanaged",
                payload: new JsonObject
                {
                    ["source_env"] = "PROD_DRY",
                    ["target_env"] = "DEV2",
                    ["workspace_dir"] = tempRoot,
                    ["checkpoint_dir"] = ".solution-rea/abiz_union_hub"
                });

            Assert.IsFalse(res.IsError == true, res.Content[0].ToString());
            var sc = res.StructuredContent!.Value;
            Assert.AreEqual("ABIZ", sc.GetProperty("sourcePublisher").GetProperty("DisplayName").GetString());
            var sp = sc.GetProperty("schemaParity");
            Assert.AreEqual(1, sp.GetProperty("customTablesCount").GetInt32());
            Assert.AreEqual(1, sp.GetProperty("customTableAlternateKeysCount").GetInt32());
            Assert.AreEqual(1, sp.GetProperty("systemEntitiesCount").GetInt32());
            Assert.AreEqual(1, sp.GetProperty("explicitAttributeOverridesCount").GetInt32());

            var checklistPath = sp.GetProperty("checklistPath").GetString()!;
            Assert.IsTrue(File.Exists(checklistPath));
            var checklistJson = File.ReadAllText(checklistPath);
            StringAssert.Contains(checklistJson, "\"displayName\": \"ABIZ\"");
            StringAssert.Contains(checklistJson, "\"abiz_employee_account_key\"");
            StringAssert.Contains(checklistJson, "\"primaryNameRequiredLevel\": \"ApplicationRequired\"");
            StringAssert.Contains(checklistJson, "\"label\": \"Draft\"");
            StringAssert.Contains(checklistJson, "\"label\": \"Posted\"");
            StringAssert.Contains(checklistJson, "\"displayName\": \"Employee\"");
            StringAssert.Contains(checklistJson, "\"logicalName\": \"emailaddress1\"");
            StringAssert.Contains(checklistJson, "\"changeTrackingEnabled\": true");
            StringAssert.Contains(checklistJson, "\"syncToExternalSearchIndex\": true");
            StringAssert.Contains(checklistJson, "\"changeTrackingEnabled\": false");
            StringAssert.Contains(checklistJson, "\"syncToExternalSearchIndex\": false");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void SolutionReaGuideAndPrompt_IncludeGridControlsSecurityRolesAndFinalVerificationGate()
    {
        var guide = InstructionResources.SolutionReaGuide();
        StringAssert.Contains(guide, "## `final_verification_gate`");
        StringAssert.Contains(guide, "devkit new-project --type SolutionPackager");
        StringAssert.Contains(guide, "Extract-Unmanaged");
        StringAssert.Contains(guide, "inspect_metadata(resource='env_diff'");
        StringAssert.Contains(guide, "(A) Real Missed / Mismatch");
        StringAssert.Contains(guide, "(B) Hard Platform Limitations / Env-specific");
        StringAssert.Contains(guide, "(C) Expected Diffs");
        StringAssert.Contains(guide, "03-ui/grid-controls.json");
        StringAssert.Contains(guide, "componenttype=183");
        StringAssert.Contains(guide, "Basic User");
        StringAssert.Contains(guide, "prvExportToExcel");
        StringAssert.Contains(guide, "syncToExternalSearchIndex");
        StringAssert.Contains(guide, "manage_admin(resource='search_index', action='set_table'");
        StringAssert.Contains(guide, "manage_admin(resource='search_index', action='set_find_columns'");
        StringAssert.Contains(guide, "manage_admin(resource='search_index', action='status')");
        StringAssert.Contains(guide, "isquickfindfields=\"1\"");
        StringAssert.Contains(guide, "Strict Evidence-Only Rule");
        StringAssert.Contains(guide, "AttributeMaskingRule");
        StringAssert.Contains(guide, "explicitly write `None`");
        StringAssert.Contains(guide, "componenttype=10034");
        StringAssert.Contains(guide, "devkit server --type managedidentity --action detail");
        StringAssert.Contains(guide, "devkit new-item --type BatFile --name Plugin-Managed-Identity.ps1");
        StringAssert.Contains(guide, "Plugin-Managed-Identity-Config.json");

        var prompt = DevKitPrompts.SolutionRea("abiz_union_hub", "PROD", "DEV2", "abiz_union_hub_unmanaged");
        StringAssert.Contains(prompt, "final_verification_gate");
        StringAssert.Contains(prompt, "devkit new-project --type SolutionPackager");
        StringAssert.Contains(prompt, "03-ui/grid-controls.json");
        StringAssert.Contains(prompt, "componenttype=183");
        StringAssert.Contains(prompt, "Basic User");
        StringAssert.Contains(prompt, "syncToExternalSearchIndex");
        StringAssert.Contains(prompt, "manage_admin(resource='search_index', action='set_table'");
        StringAssert.Contains(prompt, "manage_admin(resource='search_index', action='set_find_columns'");
        StringAssert.Contains(prompt, "manage_admin(resource='search_index', action='status')");
        StringAssert.Contains(prompt, "isquickfindfields=\"1\"");
        StringAssert.Contains(prompt, "Strict Evidence-Only Rule");
        StringAssert.Contains(prompt, "AttributeMaskingRule");
        StringAssert.Contains(prompt, "write `None`");
        StringAssert.Contains(prompt, "componenttype=10034");
        StringAssert.Contains(prompt, "devkit server --type managedidentity --action detail");
        StringAssert.Contains(prompt, "devkit new-item --type BatFile --name Plugin-Managed-Identity.ps1");
        StringAssert.Contains(prompt, "Plugin-Managed-Identity-Config.json");
    }

    [TestMethod]
    public async Task ReaUi_ResolvesDynamicAppActionComponentType_AndExtractsRibbonsWhenSolutionIdQueryFails()
    {
        var solId = Guid.NewGuid();
        var docMetaId = Guid.NewGuid();
        var feeMetaId = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var appModId = Guid.NewGuid();
        const int dynamicAppActionType = 10421; // Non-10358 org-specific dynamic componenttype

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest re)
            {
                if (re.MetadataId == docMetaId)
                {
                    var m = new EntityMetadata { LogicalName = "abiz_document" };
                    typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(m, 10920);
                    var r = new RetrieveEntityResponse(); r.Results["EntityMetadata"] = m; return r;
                }
                if (re.MetadataId == feeMetaId)
                {
                    var m = new EntityMetadata { LogicalName = "abiz_union_fee" };
                    typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(m, 10921);
                    var r = new RetrieveEntityResponse(); r.Results["EntityMetadata"] = m; return r;
                }
            }
            if (req is RetrieveAllEntitiesRequest)
            {
                var doc = new EntityMetadata { LogicalName = "abiz_document", SchemaName = "abiz_document" };
                var fee = new EntityMetadata { LogicalName = "abiz_union_fee", SchemaName = "abiz_union_fee" };
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { doc, fee };
                return r;
            }
            return new OrganizationResponse();
        };
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "abiz_union_hub", ["ismanaged"] = true }]);
            if (qe.EntityName == "solutioncomponentdefinition")
                return new EntityCollection([new Entity("solutioncomponentdefinition", Guid.NewGuid())
                {
                    ["solutioncomponenttype"] = dynamicAppActionType,
                    ["primaryentityname"] = "appaction",
                    ["name"] = "App Action"
                }]);
            if (qe.EntityName == "solutioncomponent")
                return new EntityCollection(
                [
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = docMetaId, ["componenttype"] = new OptionSetValue(1), ["rootcomponentbehavior"] = new OptionSetValue(0) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = feeMetaId, ["componenttype"] = new OptionSetValue(1), ["rootcomponentbehavior"] = new OptionSetValue(0) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = actionId, ["componenttype"] = new OptionSetValue(dynamicAppActionType), ["rootcomponentbehavior"] = new OptionSetValue(0) }
                ]);
            if (qe.EntityName == "appaction")
            {
                // Verify we only request real Dataverse appaction columns (never non-existent appmoduleuniqueid/sequencenumber)
                Assert.IsFalse(qe.ColumnSet.Columns.Contains("appmoduleuniqueid"));
                Assert.IsFalse(qe.ColumnSet.Columns.Contains("sequencenumber"));
                Assert.IsFalse(qe.ColumnSet.Columns.Contains("onclickeventformuladefinition"));
                return new EntityCollection([new Entity("appaction", actionId)
                {
                    ["name"] = "NewRecord",
                    ["uniquename"] = "abiz_HideNew",
                    ["contextvalue"] = "abiz_document",
                    ["location"] = new OptionSetValue(1),
                    ["hidden"] = true,
                    ["appmoduleid"] = new EntityReference("appmodule", appModId)
                }]);
            }
            if (qe.EntityName == "ribbondiffs")
            {
                // Simulate Dataverse rejecting solutionid-only query without entity filter
                var hasEntityCond = qe.Criteria.Conditions.Any(c => c.AttributeName == "entity");
                if (!hasEntityCond)
                    throw new InvalidOperationException("ribbondiffs requires entity filter");

                var entityCond = qe.Criteria.Conditions.First(c => c.AttributeName == "entity");
                if (entityCond.Operator == ConditionOperator.Equal && entityCond.Values[0]?.ToString() == "abiz_document")
                {
                    return new EntityCollection([new Entity("ribbondiffs", Guid.NewGuid())
                    {
                        ["entity"] = "abiz_document",
                        ["difftype"] = new OptionSetValue(0),
                        ["solutionid"] = solId,
                        ["rdx"] = "<CustomAction Id=\"abiz.doc.Btn\" Location=\"Mscrm.Form.abiz_document.MainTab.Save.Controls._children\" Sequence=\"10\" />"
                    }]);
                }
                if (entityCond.Operator == ConditionOperator.Equal && entityCond.Values[0]?.ToString() == "abiz_union_fee")
                {
                    return new EntityCollection([new Entity("ribbondiffs", Guid.NewGuid())
                    {
                        ["entity"] = "abiz_union_fee",
                        ["difftype"] = new OptionSetValue(0),
                        ["solutionid"] = solId,
                        ["rdx"] = "<HideCustomAction HideActionId=\"abiz.fee.Hide\" Location=\"Mscrm.Form.abiz_union_fee.Delete\" />"
                    }]);
                }
            }
            return new EntityCollection();
        };

        using var srcBundle = Bundle("PROD_DRY", srcFake, dryRun: true, host: "prod.crm.dynamics.com");
        var resolver = new SimpleResolver(new Dictionary<string, ConnectionBundle> { ["PROD_DRY"] = srcBundle });
        var adminTool = new ManageAdminTool(resolver);
        var commandingTool = new ManageCommandingTool(resolver);

        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_ui_dyn_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1. rea_ui extracts 2 ribbons + 1 dynamic-type appaction
            var res = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_ui",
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
            Assert.AreEqual(2, sc.GetProperty("totals").GetProperty("ribbons").GetInt32());
            Assert.AreEqual(1, sc.GetProperty("totals").GetProperty("appActions").GetInt32());
            var cmdsPath = sc.GetProperty("CommandsFilePath").GetString();
            Assert.IsFalse(string.IsNullOrWhiteSpace(cmdsPath));
            Assert.IsTrue(File.Exists(cmdsPath!));
            StringAssert.Contains(File.ReadAllText(cmdsPath!), "abiz_HideNew");

            // 2. manage_commanding(ribbon, list, entity_name='abiz_document', solution_name='abiz_union_hub')
            //    respects both solution_name and entity_name and never falls back to devkit_ribbon
            var listRes = await commandingTool.InvokeAsync(
                server: null!,
                resource: "ribbon",
                action: "list",
                entity_name: "abiz_document",
                solution_name: "abiz_union_hub",
                env: "PROD_DRY");
            Assert.IsFalse(listRes.IsError == true, listRes.Content[0].ToString());
            var listed = listRes.StructuredContent!.Value.GetProperty("entities").EnumerateArray().Select(e => e.GetString()).ToArray();
            CollectionAssert.AreEqual(new[] { "abiz_document" }, listed);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaUiAndRibbonList_ManagedSolution_QueriesSingularRibbonDiffCommandRuleWithoutIsManagedFalse()
    {
        var solId = Guid.NewGuid();
        var docMetaId = Guid.NewGuid();
        var feeMetaId = Guid.NewGuid();

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest re)
            {
                if (re.MetadataId == docMetaId)
                {
                    var m = new EntityMetadata { LogicalName = "abiz_document" };
                    typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(m, 10920);
                    var r = new RetrieveEntityResponse(); r.Results["EntityMetadata"] = m; return r;
                }
                if (re.MetadataId == feeMetaId)
                {
                    var m = new EntityMetadata { LogicalName = "abiz_union_fee" };
                    typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(m, 10921);
                    var r = new RetrieveEntityResponse(); r.Results["EntityMetadata"] = m; return r;
                }
            }
            return new OrganizationResponse();
        };
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "solution")
                return new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "abiz_union_hub", ["ismanaged"] = true }]);
            if (qe.EntityName == "solutioncomponent")
                return new EntityCollection(
                [
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = docMetaId, ["componenttype"] = new OptionSetValue(1), ["rootcomponentbehavior"] = new OptionSetValue(0) },
                    new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = feeMetaId, ["componenttype"] = new OptionSetValue(1), ["rootcomponentbehavior"] = new OptionSetValue(0) }
                ]);
            // Simulate live Dataverse where ONLY singular ribbondiff/ribboncommand/ribbonrule exist
            if (qe.EntityName is "ribbondiffs" or "ribboncommands" or "ribbonrules")
                throw new InvalidOperationException($"The entity with a name = '{qe.EntityName}' was not found in the MetadataCache.");

            if (qe.EntityName == "ribbondiff")
            {
                Assert.IsFalse(qe.Criteria.Conditions.Any(c => c.AttributeName == "ismanaged" && Equals(c.Values[0], false)),
                    "Must NOT filter ismanaged=false when inspecting a Managed Solution.");
                return new EntityCollection(
                [
                    new Entity("ribbondiff", Guid.NewGuid())
                    {
                        ["entity"] = "abiz_document",
                        ["difftype"] = new OptionSetValue(0),
                        ["solutionid"] = solId,
                        ["componentstate"] = new OptionSetValue(0),
                        ["ismanaged"] = true,
                        ["rdx"] = "<CustomAction Id=\"abiz.doc.Approve\" Location=\"Mscrm.Form.abiz_document.MainTab.Save.Controls._children\" Sequence=\"10\" />"
                    },
                    new Entity("ribbondiff", Guid.NewGuid())
                    {
                        ["entity"] = "abiz_document",
                        ["difftype"] = new OptionSetValue(3),
                        ["solutionid"] = solId,
                        ["componentstate"] = new OptionSetValue(0),
                        ["ismanaged"] = true,
                        ["rdx"] = "<LocLabel Id=\"abiz.doc.Approve.Label\"><Titles><Title description=\"Approve\" languagecode=\"1033\" /></Titles></LocLabel>"
                    },
                    new Entity("ribbondiff", Guid.NewGuid())
                    {
                        ["entity"] = "abiz_union_fee",
                        ["difftype"] = new OptionSetValue(0),
                        ["solutionid"] = solId,
                        ["componentstate"] = new OptionSetValue(0),
                        ["ismanaged"] = true,
                        ["rdx"] = "<HideCustomAction HideActionId=\"abiz.fee.HideDelete\" Location=\"Mscrm.Form.abiz_union_fee.Delete\" />"
                    }
                ]);
            }
            if (qe.EntityName == "ribboncommand")
            {
                return new EntityCollection([new Entity("ribboncommand", Guid.NewGuid())
                {
                    ["entity"] = "abiz_document",
                    ["solutionid"] = solId,
                    ["ismanaged"] = true,
                    ["command"] = "abiz.doc.Approve.Cmd",
                    ["commanddefinition"] = "<CommandDefinition Id=\"abiz.doc.Approve.Cmd\"><Actions><JavaScriptFunction FunctionName=\"approve\" Library=\"$webresource:abiz_/entities/abiz_document.js\" /></Actions></CommandDefinition>"
                }]);
            }
            if (qe.EntityName == "ribbonrule")
            {
                return new EntityCollection([new Entity("ribbonrule", Guid.NewGuid())
                {
                    ["entity"] = "abiz_document",
                    ["solutionid"] = solId,
                    ["ismanaged"] = true,
                    ["ruletype"] = new OptionSetValue(1),
                    ["ruledefinition"] = "<EnableRule Id=\"abiz.doc.Approve.Enable\"><CustomRule FunctionName=\"canApprove\" Library=\"$webresource:abiz_/entities/abiz_document.js\" /></EnableRule>"
                }]);
            }
            return new EntityCollection();
        };

        using var srcBundle = Bundle("PROD_DRY", srcFake, dryRun: true, host: "prod.crm.dynamics.com");
        var resolver = new SimpleResolver(new Dictionary<string, ConnectionBundle> { ["PROD_DRY"] = srcBundle });
        var adminTool = new ManageAdminTool(resolver);
        var commandingTool = new ManageCommandingTool(resolver);

        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit_rea_ui_singular_rib_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var res = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_ui",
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
            Assert.AreEqual(2, sc.GetProperty("totals").GetProperty("ribbons").GetInt32());

            var docRibbonPath = Path.Combine(tempRoot, ".solution-rea", "abiz_union_hub", "03-ui", "ribbon", "abiz_document.ribbondiff.xml");
            var feeRibbonPath = Path.Combine(tempRoot, ".solution-rea", "abiz_union_hub", "03-ui", "ribbon", "abiz_union_fee.ribbondiff.xml");
            Assert.IsTrue(File.Exists(docRibbonPath));
            Assert.IsTrue(File.Exists(feeRibbonPath));

            var docXml = File.ReadAllText(docRibbonPath);
            StringAssert.Contains(docXml, "abiz.doc.Approve");
            StringAssert.Contains(docXml, "abiz.doc.Approve.Cmd");
            StringAssert.Contains(docXml, "abiz.doc.Approve.Enable");
            StringAssert.Contains(docXml, "abiz.doc.Approve.Label");

            var listRes = await commandingTool.InvokeAsync(
                server: null!,
                resource: "ribbon",
                action: "list",
                solution_name: "abiz_union_hub",
                env: "PROD_DRY");
            Assert.IsFalse(listRes.IsError == true, listRes.Content[0].ToString());
            var entities = listRes.StructuredContent!.Value.GetProperty("entities").EnumerateArray().Select(e => e.GetString()).ToArray();
            CollectionAssert.AreEquivalent(new[] { "abiz_document", "abiz_union_fee" }, entities);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
