using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRecordFile;

[TestClass]
[DoNotParallelize]
public sealed class ManageDataFileBackupTests
{
    private const string Host = "source.example.invalid";
    private const string Table = "account";
    private const string EnvironmentFolder = "file-backup-tests";
    private string _previousDirectory = null!;
    private string _workspace = null!;

    [TestInitialize]
    public void SetUp()
    {
        _previousDirectory = Environment.CurrentDirectory;
        _workspace = Directory.CreateTempSubdirectory("devkit-file-backup-").FullName;
        Environment.CurrentDirectory = _workspace;
    }

    [TestCleanup]
    public void CleanUp()
    {
        Environment.CurrentDirectory = _previousDirectory;
        Directory.Delete(_workspace, recursive: true);
    }

    private string BackupDirectory => Path.Combine(_workspace, ".devkit", EnvironmentFolder, "file", Table);

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task DeleteAndUndo_RoundTripTheOriginalBytes(bool isImage, bool useMetaPath)
    {
        using var fixture = new Fixture(isImage);
        string[]? filesAtDelete = null;
        fixture.OnDelete = () => filesAtDelete = Directory.GetFiles(BackupDirectory);

        var deleted = Details(await fixture.DeleteAsync());
        Assert.AreEqual("deleted", deleted.GetProperty("status").GetString());
        Assert.IsFalse(fixture.HasValue);
        var contentPath = deleted.GetProperty("backupPath").GetString()!;
        var metaPath = deleted.GetProperty("metaBackupPath").GetString()!;
        CollectionAssert.AreEquivalent(new[] { contentPath, metaPath }, filesAtDelete);
        Assert.AreEqual(BackupDirectory, Path.GetDirectoryName(contentPath));
        Assert.AreEqual(contentPath + ".meta.json", metaPath);
        StringAssert.StartsWith(Path.GetFileName(contentPath), $"{fixture.RecordId:D}-");
        StringAssert.EndsWith(Path.GetFileName(contentPath), $"-{fixture.Column}-{fixture.FileName}");
        CollectionAssert.AreEqual(fixture.OriginalBytes, File.ReadAllBytes(contentPath));

        using var meta = JsonDocument.Parse(File.ReadAllText(metaPath));
        var envelope = meta.RootElement;
        Assert.AreEqual(2, envelope.GetProperty("schemaVersion").GetInt32());
        Assert.AreEqual("manage_data", envelope.GetProperty("tool").GetString());
        Assert.AreEqual("file", envelope.GetProperty("resource").GetString());
        Assert.AreEqual("delete", envelope.GetProperty("action").GetString());
        Assert.AreEqual(EnvironmentFolder, envelope.GetProperty("environment").GetString());
        Assert.AreEqual(Host, envelope.GetProperty("environmentHost").GetString());
        Assert.AreEqual(fixture.RecordId, envelope.GetProperty("objectId").GetGuid());
        Assert.IsTrue(envelope.GetProperty("undoSupported").GetBoolean());
        var snapshot = envelope.GetProperty("data");
        AssertTarget(snapshot, fixture);
        Assert.AreEqual(isImage, snapshot.GetProperty("isImage").GetBoolean());
        Assert.AreEqual(contentPath, snapshot.GetProperty("contentBackupPath").GetString());
        Assert.AreEqual(fixture.OriginalBytes.LongLength, snapshot.GetProperty("sizeBytes").GetInt64());
        Assert.AreEqual(isImage ? "image/png" : "application/json", snapshot.GetProperty("mimeType").GetString());
        Assert.AreEqual(fixture.Sha256, snapshot.GetProperty("sha256").GetString());
        if (isImage)
            Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, fixture.Requests.OfType<UpdateRequest>().Single().ConcurrencyBehavior);
        else
            Assert.AreEqual(fixture.FileId, fixture.Requests.OfType<DeleteFileRequest>().Single().FileId);

        // Exercise a workspace-relative path as well as an absolute path. The file fixture itself ends in .meta.json.
        var undone = Structured(await fixture.UndoAsync(useMetaPath ? metaPath : Path.GetRelativePath(_workspace, contentPath)));
        Assert.AreEqual("undone", undone.GetProperty("status").GetString());
        AssertTarget(undone, fixture);
        Assert.AreEqual(fixture.Sha256, undone.GetProperty("sha256").GetString());
        Assert.AreEqual(metaPath, undone.GetProperty("restoredFromBackup").GetString());
        Assert.IsTrue(fixture.HasValue);
        CollectionAssert.AreEqual(fixture.OriginalBytes, fixture.UploadedBytes.ToArray());
        var upload = fixture.Requests.OfType<InitializeFileBlocksUploadRequest>().Single();
        Assert.AreEqual(Table, upload.Target.LogicalName);
        Assert.AreEqual(fixture.RecordId, upload.Target.Id);
        Assert.AreEqual(fixture.Column, upload.FileAttributeName);
        Assert.AreEqual(fixture.FileName, fixture.Requests.OfType<CommitFileBlocksUploadRequest>().Single().FileName);
    }

    [TestMethod]
    [DataRow(false, "read")]
    [DataRow(true, "read")]
    [DataRow(false, "download")]
    [DataRow(true, "download")]
    [DataRow(false, "disk")]
    [DataRow(true, "disk")]
    public async Task Delete_BackupFailureLeavesOriginalValue(bool isImage, string failure)
    {
        using var fixture = new Fixture(isImage)
        {
            FailRead = failure == "read",
            ReturnEmptyBlock = failure == "download"
        };
        if (failure == "disk")
            File.WriteAllText(Path.Combine(_workspace, ".devkit"), "blocks creating the backup directory");

        var result = await fixture.DeleteAsync();
        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), failure == "read" ? "Could not read fixture record" : "Could not back up");
        Assert.IsTrue(fixture.HasValue);
        Assert.IsFalse(fixture.Requests.Any(request => request is DeleteFileRequest or UpdateRequest));
        Assert.IsFalse(Directory.Exists(BackupDirectory));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Undo_RejectsWrongHostAndTamperedContent(bool isImage)
    {
        using var fixture = new Fixture(isImage);
        var deleted = Details(await fixture.DeleteAsync());
        var contentPath = deleted.GetProperty("backupPath").GetString()!;
        var savedBytes = File.ReadAllBytes(contentPath);
        savedBytes[^1] ^= 1;
        File.WriteAllBytes(contentPath, savedBytes);

        var wrongEnvironment = await fixture.UndoAsync(contentPath, host: "different.example.invalid");
        Assert.IsTrue(wrongEnvironment.IsError == true, wrongEnvironment.GetText());
        StringAssert.Contains(wrongEnvironment.GetText(), "blocked_cross_environment");

        var wrongHash = await fixture.UndoAsync(contentPath);
        Assert.IsTrue(wrongHash.IsError == true, wrongHash.GetText());
        StringAssert.Contains(wrongHash.GetText(), "SHA-256 mismatch");
        Assert.IsFalse(fixture.HasValue);
        Assert.IsFalse(fixture.Requests.OfType<InitializeFileBlocksUploadRequest>().Any());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Delete_DryRunAndEmptyColumnDoNotWriteBackup(bool isImage)
    {
        using var fixture = new Fixture(isImage);
        Assert.AreEqual("not_executed", Structured(await fixture.DeleteAsync(dryRun: true)).GetProperty("status").GetString());
        Assert.IsTrue(fixture.HasValue);
        Assert.IsFalse(fixture.Requests.Any(request => request is InitializeFileBlocksDownloadRequest or DeleteFileRequest or UpdateRequest));

        fixture.HasValue = false;
        var empty = await fixture.DeleteAsync();
        Assert.IsTrue(empty.IsError == true, empty.GetText());
        StringAssert.Contains(empty.GetText(), "is empty");
        Assert.IsFalse(Directory.Exists(BackupDirectory));
    }

    [TestMethod]
    public async Task Delete_ImageWithoutFullSizeStorageIsBlocked()
    {
        using var fixture = new Fixture(isImage: true, fullSize: false);
        var result = await fixture.DeleteAsync();
        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "does not store the full-sized image");
        Assert.IsTrue(fixture.HasValue);
        Assert.IsFalse(fixture.Requests.Any(request => request is InitializeFileBlocksDownloadRequest or UpdateRequest));
    }

    private static JsonElement Details(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, result.GetText());
        const string marker = "[Detail] ";
        var text = result.GetText();
        var index = text.IndexOf(marker, StringComparison.Ordinal);
        Assert.IsTrue(index >= 0, text);
        using var parsed = JsonDocument.Parse(text[(index + marker.Length)..]);
        return parsed.RootElement.Clone();
    }

    private static JsonElement Structured(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, result.GetText());
        return result.StructuredContent!.Value;
    }

    private static void AssertTarget(JsonElement data, Fixture fixture)
    {
        Assert.AreEqual(Table, data.GetProperty("entityName").GetString());
        Assert.AreEqual(fixture.RecordId, data.GetProperty("recordId").GetGuid());
        Assert.AreEqual(fixture.Column, data.GetProperty("columnName").GetString());
        Assert.AreEqual(fixture.FileName, data.GetProperty("fileName").GetString());
    }

    private sealed class Fixture : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly EntityMetadata _metadata;
        private readonly AttributeMetadata _attribute;

        public Fixture(bool isImage, bool fullSize = true)
        {
            Column = isImage ? "entityimage" : "new_document";
            FileName = isImage ? "sample.png" : "sample.meta.json";
            OriginalBytes = isImage ? [137, 80, 78, 71, 13, 10, 26, 10, 8, 9] : [1, 3, 5, 7, 9];
            _attribute = isImage ? new ImageAttributeMetadata { LogicalName = Column, CanStoreFullImage = fullSize }
                : new FileAttributeMetadata { LogicalName = Column };
            TestMetadata.WithType(_attribute, AttributeTypeCode.String);
            _metadata = TestMetadata.Entity(Table, "Account", TestMetadata.String("name", "Name"), _attribute);
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(_metadata, true);
            _fake.OnExecute = Execute;
            _fake.OnRetrieve = (table, id, _) =>
            {
                if (FailRead)
                    throw new InvalidOperationException("Could not read fixture record.");
                var record = new Entity(table, id) { ["name"] = "File fixture", ["versionnumber"] = 42L };
                if (HasValue)
                {
                    if (isImage)
                    {
                        record[Column] = new byte[] { 137, 80, 78, 71 }; // Thumbnail differs from the original.
                        record[Column + "_timestamp"] = 17L;
                    }
                    else
                    {
                        record[Column] = FileId;
                        record[Column + "_name"] = FileName;
                    }
                }
                return record;
            };
            _fake.OnUpdate = _ => ClearValue();
        }

        public string Column { get; }
        public string FileName { get; }
        public byte[] OriginalBytes { get; }
        public Guid FileId { get; } = Guid.NewGuid();
        public Guid RecordId { get; } = Guid.NewGuid();
        public string Sha256 => Convert.ToHexStringLower(SHA256.HashData(OriginalBytes));
        public bool HasValue { get; set; } = true;
        public bool FailRead { get; init; }
        public bool ReturnEmptyBlock { get; init; }
        public Action? OnDelete { get; set; }
        public List<OrganizationRequest> Requests { get; } = [];
        public List<byte> UploadedBytes { get; } = [];

        public Task<CallToolResult> DeleteAsync(bool dryRun = false) => Tool(Host, dryRun).InvokeAsync(resource: "file", action: "delete",
            entity_name: Table, record_id: RecordId.ToString(), payload: new JsonObject { ["column_name"] = Column });

        public Task<CallToolResult> UndoAsync(string path, string host = Host) => Tool(host, false).InvokeAsync(resource: "file", action: "undo",
            payload: new JsonObject { ["backup_path"] = path });

        private ManageDataTool Tool(string host, bool dryRun) => new(new Resolver(new ConnectionBundle("1", null!, dryRun, null!,
            _fake.Client, null!, new ConnectionInfo(host), null!, null!, bypassElicitation: true) { EnvAlias = EnvironmentFolder }));

        private OrganizationResponse Execute(OrganizationRequest request)
        {
            Requests.Add(request);
            switch (request)
            {
                case RetrieveAllEntitiesRequest:
                    return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { _metadata } } };
                case RetrieveEntityRequest:
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = _metadata } };
                case RetrieveAttributeRequest attribute:
                    Assert.AreEqual(Table, attribute.EntityLogicalName);
                    Assert.AreEqual(Column, attribute.LogicalName);
                    return new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = _attribute } };
                case InitializeFileBlocksDownloadRequest download:
                    Assert.AreEqual(Table, download.Target.LogicalName);
                    Assert.AreEqual(RecordId, download.Target.Id);
                    Assert.AreEqual(Column, download.FileAttributeName);
                    return new InitializeFileBlocksDownloadResponse { Results = {
                        ["FileContinuationToken"] = "download", ["FileSizeInBytes"] = OriginalBytes.LongLength, ["FileName"] = FileName } };
                case DownloadBlockRequest:
                    return new DownloadBlockResponse { Results = { ["Data"] = ReturnEmptyBlock ? Array.Empty<byte>() : OriginalBytes } };
                case DeleteFileRequest:
                    ClearValue();
                    return new DeleteFileResponse();
                case UpdateRequest update:
                    Assert.AreEqual("42", update.Target.RowVersion);
                    Assert.AreEqual(RecordId, update.Target.Id);
                    Assert.IsTrue(update.Target.Contains(Column));
                    Assert.IsNull(update.Target[Column]);
                    ClearValue();
                    return new UpdateResponse();
                case InitializeFileBlocksUploadRequest:
                    return new InitializeFileBlocksUploadResponse { Results = { ["FileContinuationToken"] = "upload" } };
                case UploadBlockRequest block:
                    UploadedBytes.AddRange(block.BlockData);
                    return new UploadBlockResponse();
                case CommitFileBlocksUploadRequest:
                    HasValue = true;
                    return new CommitFileBlocksUploadResponse { Results = { ["FileId"] = Guid.NewGuid() } };
                default:
                    throw new InvalidOperationException($"Unexpected request {request.RequestName}");
            }
        }

        private void ClearValue()
        {
            OnDelete?.Invoke();
            HasValue = false;
        }

        public void Dispose() => _fake.Dispose();
    }

    private sealed class Resolver(ConnectionBundle bundle) : IMcpConnectionResolver
    {
        public string StartupEnvId => bundle.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(bundle);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new MemoryStream();
    }

    private sealed class ConnectionInfo(string host) : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new($"https://{host}");
        public string ConnectedOrgFriendlyName => "File backup fixture";
        public string ConnectedOrgUniqueName => "filebackup";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "file-backup";
    }
}
