#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Helper;

[TestClass]
public class McpProgressPhase1Tests
{
    [TestMethod]
    public void FileColumnTransferHelper_Upload_EmitsBlockProgress_AndSkipsWhenDryRun()
    {
        using var fake = new FakeSdkClient();
        var fileId = Guid.NewGuid();
        fake.OnExecute = req => req switch
        {
            InitializeFileBlocksUploadRequest => new InitializeFileBlocksUploadResponse { Results = { ["FileContinuationToken"] = "tok-up" } },
            UploadBlockRequest => new UploadBlockResponse(),
            CommitFileBlocksUploadRequest => new CommitFileBlocksUploadResponse { Results = { ["FileId"] = fileId } },
            _ => throw new NotSupportedException(req.GetType().Name)
        };

        var data = new byte[(FileColumnTransferHelper.BlockSize * 2) + 1024]; // 3 blocks
        var target = new EntityReference("account", Guid.NewGuid());

        // DryRun / MutationsBlocked must throw before emitting any progress
        var drySent = new List<ProgressNotificationParams>();
        var dryReporter = CreateReporter(drySent, "tok-up-dry");
        using (McpProgressContext.Begin(dryReporter))
        {
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                FileColumnTransferHelper.Upload(new McpExecutionContext(mutationsBlocked: true), fake.Client, target, "new_doc", "spec.pdf", data));
        }
        Assert.AreEqual(0, drySent.Count);

        // Live upload: 1 (init) + 3 (blocks) + 1 (commit) = 5 steps
        var liveSent = new List<ProgressNotificationParams>();
        var liveReporter = CreateReporter(liveSent, "tok-up-live");
        using (McpProgressContext.Begin(liveReporter))
        {
            var (returnedId, blockCount) = FileColumnTransferHelper.Upload(
                new McpExecutionContext(mutationsBlocked: false), fake.Client, target, "new_doc", "spec.pdf", data);
            Assert.AreEqual(fileId, returnedId);
            Assert.AreEqual(3, blockCount);
        }

        Assert.AreEqual(5, liveSent.Count);
        CollectionAssert.AreEqual(new[] { 1f, 2f, 3f, 4f, 5f }, liveSent.Select(p => p.Progress.Progress).ToList());
        Assert.IsTrue(liveSent.All(p => p.Progress.Total == 5f));
        StringAssert.Contains(liveSent[1].Progress.Message, "block 1/3");
        StringAssert.Contains(liveSent[3].Progress.Message, "block 3/3");
        StringAssert.Contains(liveSent[4].Progress.Message, "Committed upload");
    }

    [TestMethod]
    public void FileColumnTransferHelper_Download_EmitsBlockProgress()
    {
        using var fake = new FakeSdkClient();
        var totalSize = (FileColumnTransferHelper.BlockSize * 2) + 512; // 3 blocks
        fake.OnExecute = req => req switch
        {
            InitializeFileBlocksDownloadRequest => new InitializeFileBlocksDownloadResponse
            {
                Results =
                {
                    ["FileContinuationToken"] = "tok-down",
                    ["FileSizeInBytes"] = (long)totalSize,
                    ["FileName"] = "plugin.nupkg"
                }
            },
            DownloadBlockRequest d => new DownloadBlockResponse
            {
                Results = { ["Data"] = new byte[d.BlockLength] }
            },
            _ => throw new NotSupportedException(req.GetType().Name)
        };

        var sent = new List<ProgressNotificationParams>();
        var reporter = CreateReporter(sent, "tok-down");
        using (McpProgressContext.Begin(reporter))
        {
            var (bytes, name) = FileColumnTransferHelper.Download(fake.Client, new EntityReference("pluginpackage", Guid.NewGuid()), "package");
            Assert.AreEqual(totalSize, bytes.Length);
            Assert.AreEqual("plugin.nupkg", name);
        }

        Assert.AreEqual(4, sent.Count);
        CollectionAssert.AreEqual(new[] { 1f, 2f, 3f, 4f }, sent.Select(p => p.Progress.Progress).ToList());
        Assert.IsTrue(sent.All(p => p.Progress.Total == 4f));
        StringAssert.Contains(sent[0].Progress.Message, "Initialized download");
        StringAssert.Contains(sent[3].Progress.Message, "Downloaded block 3/3");
    }

    [TestMethod]
    public async Task SolutionImportOperations_EmitsProgressOnlyAfterConfirmation_AndZeroOnDryRunOrDecline()
    {
        var tempZip = CreateMinimalSolutionZip("DemoSol", "1.2.0.0", isManaged: false);
        try
        {
            using var fake = CreateAdminFake();
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
                ImportSolutionRequest => new ImportSolutionResponse(),
                OrganizationRequest r when r.RequestName == "ImportSolutionAsync" => new OrganizationResponse
                {
                    Results =
                    {
                        ["AsyncOperationId"] = Guid.NewGuid(),
                        ["ImportJobKey"] = Guid.NewGuid()
                    }
                },
                _ => new OrganizationResponse()
            };

            var payload = McpPayload.From(new JsonObject { ["file_path"] = tempZip });

            // 1. DryRun -> 0 notifications
            var drySent = new List<ProgressNotificationParams>();
            using (McpProgressContext.Begin(CreateReporter(drySent, "imp-dry")))
            {
                var res = await SolutionImportOperations.HandleImportAsync(
                    CreateBundle(fake, dryRun: true), payload, () => Task.FromResult<string?>(null), null, CancellationToken.None);
                Assert.IsFalse(res.IsError == true);
            }
            Assert.AreEqual(0, drySent.Count);

            // 2. Elicitation Declined -> 0 notifications
            var declinedSent = new List<ProgressNotificationParams>();
            using (McpProgressContext.Begin(CreateReporter(declinedSent, "imp-dec")))
            {
                var res = await SolutionImportOperations.HandleImportAsync(
                    CreateBundle(fake), payload, () => Task.FromResult<string?>(null),
                    (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }),
                    CancellationToken.None);
                Assert.IsFalse(res.IsError == true);
            }
            Assert.AreEqual(0, declinedSent.Count);

            // 3. Elicitation Accepted (sync import) -> 1/3 -> 3/3
            var syncSent = new List<ProgressNotificationParams>();
            using (McpProgressContext.Begin(CreateReporter(syncSent, "imp-sync")))
            {
                var res = await SolutionImportOperations.HandleImportAsync(
                    CreateBundle(fake), payload, () => Task.FromResult<string?>(null),
                    AcceptField("confirm_solution_import"),
                    CancellationToken.None);
                Assert.IsFalse(res.IsError == true);
            }
            Assert.AreEqual(2, syncSent.Count);
            Assert.AreEqual(1f, syncSent[0].Progress.Progress);
            Assert.AreEqual(3f, syncSent[0].Progress.Total);
            Assert.AreEqual(3f, syncSent[1].Progress.Progress);
            StringAssert.Contains(syncSent[0].Progress.Message, "Uploading & importing");

            // 4. Elicitation Accepted (async import) -> 1/2 -> 2/2
            var asyncPayload = McpPayload.From(new JsonObject { ["file_path"] = tempZip, ["async"] = true });
            var asyncSent = new List<ProgressNotificationParams>();
            using (McpProgressContext.Begin(CreateReporter(asyncSent, "imp-async")))
            {
                var res = await SolutionImportOperations.HandleImportAsync(
                    CreateBundle(fake), asyncPayload, () => Task.FromResult<string?>(null),
                    AcceptField("confirm_solution_import"),
                    CancellationToken.None);
                Assert.IsFalse(res.IsError == true);
            }
            Assert.AreEqual(2, asyncSent.Count);
            CollectionAssert.AreEqual(new[] { 1f, 2f }, asyncSent.Select(p => p.Progress.Progress).ToList());
            Assert.IsTrue(asyncSent.All(p => p.Progress.Total == 2f));
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
        }
    }

    [TestMethod]
    public async Task SolutionManagement_ExportAndClone_EmitProgressAppropriately()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dk_p1_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using var fake = CreateAdminFake(withSolution: true);
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
                ExportSolutionRequest => new ExportSolutionResponse { Results = { ["ExportSolutionFile"] = Encoding.UTF8.GetBytes("PK-fake-zip") } },
                CloneAsPatchRequest => new CloneAsPatchResponse { Results = { ["SolutionId"] = Guid.NewGuid() } },
                _ => new OrganizationResponse()
            };

            // Export DryRun -> 0 notifications
            var exportDrySent = new List<ProgressNotificationParams>();
            using (McpProgressContext.Begin(CreateReporter(exportDrySent, "exp-dry")))
            {
                var res = await SolutionManagement.RunAsync(
                    CreateBundle(fake, dryRun: true), "export", "DemoSol", McpPayload.From(null),
                    () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
                Assert.IsFalse(res.IsError == true);
            }
            Assert.AreEqual(0, exportDrySent.Count);

            // Export Live -> 1/3 -> 2/3 -> 3/3
            var exportLiveSent = new List<ProgressNotificationParams>();
            using (McpProgressContext.Begin(CreateReporter(exportLiveSent, "exp-live")))
            {
                var res = await SolutionManagement.RunAsync(
                    CreateBundle(fake), "export", "DemoSol", McpPayload.From(null),
                    () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
                Assert.IsFalse(res.IsError == true);
            }
            Assert.AreEqual(3, exportLiveSent.Count);
            CollectionAssert.AreEqual(new[] { 1f, 2f, 3f }, exportLiveSent.Select(p => p.Progress.Progress).ToList());
            Assert.IsTrue(exportLiveSent.All(p => p.Progress.Total == 3f));

            // ClonePatch Declined -> 0 notifications
            var cloneDeclinedSent = new List<ProgressNotificationParams>();
            using (McpProgressContext.Begin(CreateReporter(cloneDeclinedSent, "cln-dec")))
            {
                var res = await SolutionManagement.RunAsync(
                    CreateBundle(fake), "clone_patch", "DemoSol", McpPayload.From(null),
                    () => Task.FromResult<string?>(tempDir),
                    (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }),
                    CancellationToken.None);
                Assert.IsFalse(res.IsError == true);
            }
            Assert.AreEqual(0, cloneDeclinedSent.Count);

            // ClonePatch Accepted -> 1/2 -> 2/2
            var cloneLiveSent = new List<ProgressNotificationParams>();
            using (McpProgressContext.Begin(CreateReporter(cloneLiveSent, "cln-live")))
            {
                var res = await SolutionManagement.RunAsync(
                    CreateBundle(fake), "clone_patch", "DemoSol", McpPayload.From(null),
                    () => Task.FromResult<string?>(tempDir),
                    AcceptField("confirmClonePatch"),
                    CancellationToken.None);
                Assert.IsFalse(res.IsError == true);
            }
            Assert.AreEqual(2, cloneLiveSent.Count);
            CollectionAssert.AreEqual(new[] { 1f, 2f }, cloneLiveSent.Select(p => p.Progress.Progress).ToList());
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void PublishCustomizationsTool_PublishAllAsync_EmitsProgressAndSkipsDryRun()
    {
        using var fake = CreateAdminFake();
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveAllEntitiesRequest => TestMetadata.PublishedCatalog(),
            PublishAllXmlAsyncRequest => new PublishAllXmlAsyncResponse { Results = { ["AsyncOperationId"] = Guid.NewGuid() } },
            _ => new OrganizationResponse()
        };

        var drySent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(drySent, "pub-dry")))
        {
            var tool = new PublishCustomizationsTool(fake.Client, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(true));
            var res = tool.publish_customizations();
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(0, drySent.Count);

        var liveSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(liveSent, "pub-live")))
        {
            var tool = new PublishCustomizationsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false));
            var res = tool.publish_customizations();
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(2, liveSent.Count);
        CollectionAssert.AreEqual(new[] { 1f, 2f }, liveSent.Select(p => p.Progress.Progress).ToList());
    }

    private static McpProgressReporter CreateReporter(List<ProgressNotificationParams> sink, string token) =>
        new((p, _) => { sink.Add(p); return Task.CompletedTask; }, new ProgressToken(token), minIntervalMs: 0);

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptField(string field) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [field] = JsonSerializer.Deserialize<JsonElement>("true")
            }
        });

    private static FakeSdkClient CreateAdminFake(bool withSolution = false)
    {
        var fake = new FakeSdkClient();
        var solEntity = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "DemoSol",
            ["friendlyname"] = "Demo Solution",
            ["version"] = "1.0.0.0",
            ["ismanaged"] = false,
            ["isvisible"] = true
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression fe && fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "role")
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (qe.EntityName == "solution" && withSolution)
                    return new EntityCollection([solEntity]);
            }
            return new EntityCollection();
        };
        return fake;
    }

    private static string CreateMinimalSolutionZip(string uniqueName, string version, bool isManaged)
    {
        var path = Path.Combine(Path.GetTempPath(), $"dk_sol_{Guid.NewGuid():N}.zip");
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("solution.xml");
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write($"""
            <ImportExportXml>
              <SolutionManifest>
                <UniqueName>{uniqueName}</UniqueName>
                <LocalizedNames><LocalizedName description="{uniqueName}" languagecode="1033" /></LocalizedNames>
                <Version>{version}</Version>
                <Managed>{(isManaged ? 1 : 0)}</Managed>
                <Publisher><UniqueName>DefaultPublisher</UniqueName></Publisher>
              </SolutionManifest>
            </ImportExportXml>
            """);
        return path;
    }

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://wu01-test.example.invalid");
        public string ConnectedOrgFriendlyName => "WU01 Test";
        public string ConnectedOrgUniqueName => "wu01test";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}
