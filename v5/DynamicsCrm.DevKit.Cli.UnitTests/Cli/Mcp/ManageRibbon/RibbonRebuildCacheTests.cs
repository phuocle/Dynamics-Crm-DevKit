#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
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
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRibbon;

[TestClass]
[DoNotParallelize]
public sealed class RibbonRebuildCacheTests
{
    private const string ExistingCustomRibbonXml = """
        <RibbonDiffXml>
          <CustomActions>
            <CustomAction Id="abiz.account.CustomBtn.CustomAction" Location="Mscrm.Form.account.MainTab.Save.Controls._children" Sequence="85">
              <CommandUIDefinition>
                <Button Id="abiz.account.CustomBtn" Command="abiz.account.CustomBtn.Command" LabelText="$LocLabels:abiz.account.CustomBtn.LabelText" TemplateAlias="isv" Sequence="85" />
              </CommandUIDefinition>
            </CustomAction>
          </CustomActions>
          <Templates>
            <RibbonTemplates Id="Mscrm.Templates" />
          </Templates>
          <CommandDefinitions>
            <CommandDefinition Id="abiz.account.CustomBtn.Command">
              <EnableRules>
                <EnableRule Id="abiz.account.CustomBtn.EnableRule" />
              </EnableRules>
              <DisplayRules />
              <Actions>
                <JavaScriptFunction FunctionName="Abiz.run" Library="$webresource:abiz_/app.js" />
              </Actions>
            </CommandDefinition>
          </CommandDefinitions>
          <RuleDefinitions>
            <TabDisplayRules />
            <DisplayRules />
            <EnableRules>
              <EnableRule Id="abiz.account.CustomBtn.EnableRule">
                <FormStateRule State="Existing" />
              </EnableRule>
            </EnableRules>
          </RuleDefinitions>
          <LocLabels>
            <LocLabel Id="abiz.account.CustomBtn.LabelText">
              <Titles>
                <Title description="Custom Button" languagecode="1033" />
              </Titles>
            </LocLabel>
          </LocLabels>
        </RibbonDiffXml>
        """;

    [TestMethod]
    public void InjectCacheRebuildMarker_PassesXsdAndSemanticValidation_WithoutMutatingOriginal()
    {
        var original = XDocument.Parse(RibbonXmlHelpers.GetEmptyRibbonDiffXml());
        var originalSnapshot = original.ToString(SaveOptions.DisableFormatting);

        var marked = ManageRibbonTool.InjectCacheRebuildMarker(original, 1033, out var markerId);

        Assert.AreEqual(originalSnapshot, original.ToString(SaveOptions.DisableFormatting), "Original document must not be mutated.");
        StringAssert.StartsWith(markerId, "devkit.cache.rebuild.");

        var markedXml = marked.ToString(SaveOptions.None);
        var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(markedXml);
        Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        var (semErrors, _) = RibbonValidation.ValidateRibbonSemantics(markedXml);
        Assert.AreEqual(0, semErrors.Count, string.Join("\n", semErrors));

        Assert.AreEqual(0, marked.Descendants("CustomAction").Count());
        Assert.AreEqual(0, marked.Descendants("CommandDefinition").Count());
        Assert.AreEqual(0, marked.Descendants("EnableRule").Count());
        Assert.AreEqual(1, marked.Descendants("LocLabel").Count());
        Assert.AreEqual(markerId, (string?)marked.Descendants("LocLabel").Single().Attribute("Id"));
    }

    [TestMethod]
    public async Task RebuildCache_EmptyEntityRibbon_ImportsMarker_Publishes_RestoresCleanEmptyXml_AndStartsPublishAllAsync()
    {
        using var env = new RebuildTestEnv(RibbonXmlHelpers.GetEmptyRibbonDiffXml());
        var result = await env.Tool.InvokeAsync(resource: "ribbon", action: "rebuild_cache", entity_name: "account");

        Assert.IsFalse(result.IsError == true, Raw(result));
        var data = Data(result);
        Assert.AreEqual("rebuild_cache", data.GetProperty("action").GetString());
        Assert.AreEqual("account", data.GetProperty("entityName").GetString());
        Assert.AreEqual("publish_in_progress", data.GetProperty("status").GetString());
        Assert.IsTrue(data.GetProperty("published").GetBoolean());
        Assert.IsTrue(data.GetProperty("needsWait").GetBoolean());
        Assert.AreEqual(env.PublishAllAsyncJobId.ToString(), data.GetProperty("asyncOperationId").GetString());
        Assert.IsTrue(data.GetProperty("pollScheduleSeconds").GetArrayLength() > 0);

        var backupPath = data.GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
        Assert.IsTrue(File.Exists(backupPath), $"Expected backup file at {backupPath}");

        // Sequence: Import(marker) -> PublishXml(account + ribbons) -> Import(restore) -> PublishAllXmlAsync
        CollectionAssert.AreEqual(
            new[] { "ImportSolution", "PublishXml", "ImportSolution", "PublishAllXmlAsync" },
            env.MutationSequence);

        Assert.AreEqual(1, env.PublishXmlParameters.Count);
        StringAssert.Contains(env.PublishXmlParameters[0], "<entity>account</entity>");
        StringAssert.Contains(env.PublishXmlParameters[0], "<ribbons><ribbon></ribbon></ribbons>");

        // First import has the temporary LocLabel marker and passes XSD
        Assert.AreEqual(2, env.ImportedRibbonXmls.Count);
        var markerDoc = XDocument.Parse(env.ImportedRibbonXmls[0]);
        var markerLabel = markerDoc.Descendants("LocLabel").Single();
        StringAssert.StartsWith((string?)markerLabel.Attribute("Id"), "devkit.cache.rebuild.");
        Assert.AreEqual(0, RibbonValidation.ValidateRibbonXml(env.ImportedRibbonXmls[0]).Errors.Count);

        // Second import restores the clean empty RibbonDiffXml (0 CustomActions/Commands/Rules/LocLabels)
        var restoredDoc = XDocument.Parse(env.ImportedRibbonXmls[1]);
        Assert.AreEqual(0, restoredDoc.Descendants("CustomAction").Count());
        Assert.AreEqual(0, restoredDoc.Descendants("CommandDefinition").Count());
        Assert.AreEqual(0, restoredDoc.Descendants("EnableRule").Count());
        Assert.AreEqual(0, restoredDoc.Descendants("DisplayRule").Count());
        Assert.AreEqual(0, restoredDoc.Descendants("LocLabel").Count());
    }

    [TestMethod]
    public async Task RebuildCache_ExistingUnmanagedRibbon_PreservesOriginalCustomizationsByteForByte()
    {
        var expectedOriginal = XDocument.Parse(ExistingCustomRibbonXml).Root!;
        using var env = new RebuildTestEnv(ExistingCustomRibbonXml);

        var result = await env.Tool.InvokeAsync(resource: "ribbon", action: "rebuild_cache", entity_name: "account");

        Assert.IsFalse(result.IsError == true, Raw(result));
        Assert.AreEqual(2, env.ImportedRibbonXmls.Count);

        // Step 2 import preserves existing customizations alongside the temporary marker
        var markerDoc = XDocument.Parse(env.ImportedRibbonXmls[0]);
        Assert.AreEqual(1, markerDoc.Descendants("CustomAction").Count());
        Assert.AreEqual(2, markerDoc.Descendants("LocLabel").Count());
        Assert.IsTrue(markerDoc.Descendants("LocLabel").Any(l => ((string?)l.Attribute("Id") ?? "").StartsWith("devkit.cache.rebuild.", StringComparison.Ordinal)));

        // Step 3 import restores the exact original RibbonDiffXml without any leftover marker
        var restoredRoot = XDocument.Parse(env.ImportedRibbonXmls[1]).Root!;
        Assert.IsFalse(restoredRoot.Descendants("LocLabel").Any(l => ((string?)l.Attribute("Id") ?? "").StartsWith("devkit.cache.rebuild.", StringComparison.Ordinal)));
        Assert.IsTrue(XNode.DeepEquals(expectedOriginal, restoredRoot), "Restored RibbonDiffXml must match original customizations exactly.");
        Assert.AreEqual(
            expectedOriginal.ToString(SaveOptions.DisableFormatting),
            restoredRoot.ToString(SaveOptions.DisableFormatting));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RebuildCache_RejectsDeferredPublishBeforeMarkerImport(bool dryRun)
    {
        using var env = new RebuildTestEnv(ExistingCustomRibbonXml, serverDryRun: dryRun);
        var result = await env.Tool.InvokeAsync(resource: "ribbon", action: "rebuild_cache", entity_name: "account",
            payload: new System.Text.Json.Nodes.JsonObject { ["publish"] = false });
        Assert.IsTrue(result.IsError == true, Raw(result));
        StringAssert.Contains(Raw(result), "requires publishing");
        Assert.AreEqual(0, env.MutationSequence.Count);
        Assert.AreEqual(0, env.ImportedRibbonXmls.Count);
        Assert.AreEqual(0, env.PublishXmlParameters.Count);
    }

    [TestMethod]
    public async Task RebuildCache_DryRun_PreviewsWithoutMutating()
    {
        using var env = new RebuildTestEnv(ExistingCustomRibbonXml, serverDryRun: true);
        var result = await env.Tool.InvokeAsync(resource: "ribbon", action: "rebuild_cache", entity_name: "account");

        Assert.IsFalse(result.IsError == true, Raw(result));
        var data = Data(result);
        Assert.AreEqual("rebuild_cache", data.GetProperty("action").GetString());
        Assert.AreEqual("not_executed", data.GetProperty("status").GetString());
        Assert.IsFalse(data.GetProperty("published").GetBoolean());
        Assert.AreEqual(0, env.MutationSequence.Count);
        Assert.AreEqual(0, env.ImportedRibbonXmls.Count);
    }

    [TestMethod]
    public async Task RebuildCache_RestoreFailure_ReturnsBackupPathAndUndoInstructions()
    {
        using var env = new RebuildTestEnv(RibbonXmlHelpers.GetEmptyRibbonDiffXml()) { FailOnSecondImport = true };
        var result = await env.Tool.InvokeAsync(resource: "ribbon", action: "rebuild_cache", entity_name: "account");

        Assert.IsTrue(result.IsError == true, Raw(result));
        var root = result.StructuredContent!.Value;
        StringAssert.Contains(root.GetProperty("hint").GetString()!, "action='undo'");
        var details = Data(result);
        Assert.AreEqual("restore_failed", details.GetProperty("status").GetString());
        var backupPath = details.GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
        Assert.IsTrue(File.Exists(backupPath), $"Expected backup file at {backupPath} for undo recovery.");
    }

    [TestMethod]
    public async Task RebuildCache_MissingEntityName_ReturnsError()
    {
        using var env = new RebuildTestEnv(RibbonXmlHelpers.GetEmptyRibbonDiffXml());
        var result = await env.Tool.InvokeAsync(resource: "ribbon", action: "rebuild_cache");

        Assert.IsTrue(result.IsError == true, Raw(result));
        StringAssert.Contains(Raw(result), "entity_name is required");
        Assert.AreEqual(0, env.MutationSequence.Count);
    }

    [TestMethod]
    public async Task RebuildCache_MisplacedDisplayRuleInTabDisplayRules_NormalizesAndPassesXsdValidation()
    {
        const string legacyMisplacedXml = """
            <RibbonDiffXml>
              <CustomActions />
              <Templates>
                <RibbonTemplates Id="Mscrm.Templates" />
              </Templates>
              <CommandDefinitions />
              <RuleDefinitions>
                <TabDisplayRules>
                  <DisplayRule Id="devkit.account.UnionActions.Form.StructuredDisplayRule">
                    <FormStateRule State="Create" InvertResult="true" />
                  </DisplayRule>
                </TabDisplayRules>
                <DisplayRules />
                <EnableRules />
              </RuleDefinitions>
              <LocLabels />
            </RibbonDiffXml>
            """;

        using var env = new RebuildTestEnv(legacyMisplacedXml);
        var result = await env.Tool.InvokeAsync(resource: "ribbon", action: "rebuild_cache", entity_name: "account");

        Assert.IsFalse(result.IsError == true, Raw(result));
        Assert.AreEqual(2, env.ImportedRibbonXmls.Count);

        foreach (var importedXml in env.ImportedRibbonXmls)
        {
            var doc = XDocument.Parse(importedXml);
            var ruleDefs = doc.Root!.Element("RuleDefinitions")!;
            Assert.AreEqual(0, ruleDefs.Element("TabDisplayRules")!.Elements("DisplayRule").Count());
            Assert.AreEqual(1, ruleDefs.Element("DisplayRules")!.Elements("DisplayRule").Count());
            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(importedXml);
            Assert.AreEqual(0, xsdErrors.Count, string.Join("\n", xsdErrors));
        }
    }

    private static string Raw(ModelContextProtocol.Protocol.CallToolResult r) => r.StructuredContent?.GetRawText() ?? "";

    private static JsonElement Data(ModelContextProtocol.Protocol.CallToolResult r)
    {
        var root = r.StructuredContent!.Value;
        return root.TryGetProperty("details", out var d) ? d : root;
    }

    private sealed class RebuildTestEnv : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly string _tempDir;
        private readonly string _prevCwd;
        private readonly string _initialRibbonXml;
        private int _importCount;

        internal ManageCommandingTool Tool { get; }
        internal Guid PublishAllAsyncJobId { get; } = Guid.NewGuid();
        private Guid AccountMetadataId { get; } = Guid.NewGuid();
        internal List<string> MutationSequence { get; } = [];
        internal List<string> ImportedRibbonXmls { get; } = [];
        internal List<string> PublishXmlParameters { get; } = [];
        internal bool FailOnSecondImport { get; set; }

        internal RebuildTestEnv(string initialRibbonXml, bool serverDryRun = false)
        {
            _initialRibbonXml = initialRibbonXml;
            _tempDir = Path.Combine(Path.GetTempPath(), "devkit-ribbon-rebuild-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _prevCwd = Environment.CurrentDirectory;
            Environment.CurrentDirectory = _tempDir;

            var bundle = new ConnectionBundle("dev", _fake.Client, serverDryRun, null, _fake.Client, _fake.Client, new FakeConnInfo(), null, null);
            Tool = new ManageCommandingTool(new SingleResolver(bundle));

            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression fe)
                {
                    if (fe.Query.Contains("name='entity'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("entity", Guid.NewGuid()) { ["logicalname"] = "account" }]);
                    if (fe.Query.Contains("role", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);
                    if (fe.Query.Contains("organization", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 }]);
                    if (fe.Query.Contains("solution", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "devkit_ribbon" }]);
                }
                if (query is QueryExpression qe)
                {
                    if (qe.EntityName == "asyncoperation")
                        return new EntityCollection();
                    if (qe.EntityName is "ribbondiffs" or "ribboncommands" or "ribbonrules")
                        return new EntityCollection();
                }
                return new EntityCollection();
            };

            _fake.OnExecute = request =>
            {
                if (request is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };

                if (request is RetrieveAllEntitiesRequest)
                {
                    var resp = new RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[]
                    {
                        new EntityMetadata { LogicalName = "account", SchemaName = "Account", MetadataId = AccountMetadataId }
                    };
                    return resp;
                }

                if (request is RetrieveEntityRequest)
                {
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = new EntityMetadata
                    {
                        LogicalName = "account",
                        SchemaName = "Account",
                        MetadataId = Guid.NewGuid()
                    };
                    return resp;
                }

                if (request is AddSolutionComponentRequest)
                    return new AddSolutionComponentResponse { Results = { ["id"] = Guid.NewGuid() } };

                if (request is RemoveSolutionComponentRequest)
                    return new RemoveSolutionComponentResponse();

                if (request is ExportSolutionRequest)
                    return new ExportSolutionResponse { Results = { ["ExportSolutionFile"] = BuildExportZip("account", _initialRibbonXml) } };

                if (request is ImportSolutionRequest importReq)
                {
                    _importCount++;
                    if (FailOnSecondImport && _importCount == 2)
                        throw new InvalidOperationException("Simulated restore import failure");
                    MutationSequence.Add("ImportSolution");
                    ImportedRibbonXmls.Add(ExtractRibbonDiffXmlFromZip(importReq.CustomizationFile));
                    return new ImportSolutionResponse();
                }

                if (request is PublishXmlRequest pubXml)
                {
                    MutationSequence.Add("PublishXml");
                    PublishXmlParameters.Add(pubXml.ParameterXml);
                    return new PublishXmlResponse();
                }

                if (request is PublishAllXmlAsyncRequest)
                {
                    MutationSequence.Add("PublishAllXmlAsync");
                    return new PublishAllXmlAsyncResponse { Results = { ["AsyncOperationId"] = PublishAllAsyncJobId } };
                }

                return new OrganizationResponse();
            };
        }

        public void Dispose()
        {
            Environment.CurrentDirectory = _prevCwd;
            _fake.Dispose();
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        private static byte[] BuildExportZip(string entityName, string ribbonDiffXml)
        {
            var customizationsXml =
                $"<ImportExportXml><Entities><Entity><Name>{entityName}</Name>{ribbonDiffXml}</Entity></Entities></ImportExportXml>";
            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("customizations.xml");
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(customizationsXml);
            }
            return ms.ToArray();
        }

        private static string ExtractRibbonDiffXmlFromZip(byte[] zipBytes)
        {
            using var ms = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
            var entry = archive.GetEntry("customizations.xml")!;
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var doc = XDocument.Parse(reader.ReadToEnd());
            return doc.Descendants("RibbonDiffXml").Single().ToString(SaveOptions.DisableFormatting);
        }
    }

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://rebuild-cache-test.example.invalid");
        public string ConnectedOrgFriendlyName => "Rebuild Cache Test";
        public string ConnectedOrgUniqueName => "rebuildcachetest";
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
