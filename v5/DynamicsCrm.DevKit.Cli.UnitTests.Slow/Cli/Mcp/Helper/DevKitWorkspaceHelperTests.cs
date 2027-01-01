using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Helper;

[TestClass]
public class DevKitWorkspaceHelperTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"dk_ws_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Ignore cleanup lock
        }
    }

    [TestMethod]
    public void EnvFolderName_PrioritizesAliasOverNumericIdAndDefault()
    {
        var withAlias = new ConnectionBundle("99", null, false, null, null, null, null, null, null)
        {
            EnvAlias = "mcp-dev"
        };
        Assert.AreEqual("mcp-dev", withAlias.EnvFolderName);

        var numericOnly = new ConnectionBundle("99", null, false, null, null, null, null, null, null);
        Assert.AreEqual("99", numericOnly.EnvFolderName);

        var defaultEnv = new ConnectionBundle(null, null, false, null, null, null, null, null, null);
        Assert.AreEqual("default", defaultEnv.EnvFolderName);
    }

    [TestMethod]
    public async Task McpConnectionRegistry_SetsEnvAliasForStartupAndResolvedGroups()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DEVKIT_99_ALIAS"] = "mcp-dev",
            ["DEVKIT_99_URL"] = "https://dev.crm.dynamics.com",
            ["DEVKIT_99_AUTH_TYPE"] = "ClientSecret",
            ["DEVKIT_100_URL"] = "https://uat.crm.dynamics.com",
            ["DEVKIT_100_AUTH_TYPE"] = "ClientSecret"
        };
        var snapshot = new McpConnectionSnapshot(values, selector: "mcp-dev");
        var startupBundle = new ConnectionBundle("99", null, false, null, null, null, null, null, null);
        await using var registry = new McpConnectionRegistry(
            snapshot,
            new McpCommandArgs(),
            false,
            startupBundle,
            (id, _, _) => Task.FromResult(new ConnectionBundle(id, null, false, null, null, null, null, null, null)));

        Assert.AreEqual("mcp-dev", startupBundle.EnvFolderName);
        var uatBundle = await registry.ResolveAsync("100", CancellationToken.None);
        Assert.AreEqual("100", uatBundle.EnvFolderName);
    }

    [TestMethod]
    public void WorkspaceFolderHelper_ResolveFallbackDirectory_ResolvesGitRootFromPluginSubfolder()
    {
        var repoRoot = CreateTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(repoRoot, ".git"));
            var pluginSubfolder = Path.Combine(repoRoot, ".agents", "plugins", "devkit");
            Directory.CreateDirectory(pluginSubfolder);

            var resolved = WorkspaceFolderHelper.ResolveFallbackDirectory(pluginSubfolder);
            Assert.AreEqual(Path.GetFullPath(repoRoot), Path.GetFullPath(resolved));
        }
        finally
        {
            DeleteTempDir(repoRoot);
        }
    }

    [TestMethod]
    public void WorkspaceFolderHelper_ResolveFallbackDirectory_SupportsGitFileWorktree()
    {
        var repoRoot = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(repoRoot, ".git"), "gitdir: ../main/.git/worktrees/wt1");
            var pluginSubfolder = Path.Combine(repoRoot, ".agents", "plugins", "devkit");
            Directory.CreateDirectory(pluginSubfolder);

            var resolved = WorkspaceFolderHelper.ResolveFallbackDirectory(pluginSubfolder);
            Assert.AreEqual(Path.GetFullPath(repoRoot), Path.GetFullPath(resolved));
        }
        finally
        {
            DeleteTempDir(repoRoot);
        }
    }

    [TestMethod]
    public void WorkspaceFolderHelper_ResolveFallbackDirectory_FallsBackToStartDirWithoutGit()
    {
        var tempDir = CreateTempDir();
        try
        {
            var nested = Path.Combine(tempDir, "sub", "dir");
            Directory.CreateDirectory(nested);

            var resolved = WorkspaceFolderHelper.ResolveFallbackDirectory(nested);
            Assert.AreEqual(Path.GetFullPath(nested), Path.GetFullPath(resolved));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void EnsureEnvironmentReadme_CreatesAndAppendsDistinctEnvSectionsWithoutDuplication()
    {
        var tempDir = CreateTempDir();
        try
        {
            DevKitWorkspaceHelper.EnsureEnvironmentReadme(
                tempDir,
                "mcp-dev",
                orgUrl: "https://dev.crm.dynamics.com",
                orgFriendlyName: "Dev Org",
                orgUniqueName: "devorg",
                orgVersion: "9.2.0.1",
                userName: "Dev User",
                userId: Guid.Empty.ToString());

            DevKitWorkspaceHelper.EnsureEnvironmentReadme(
                tempDir,
                "mcp-dev",
                orgUrl: "https://dev.crm.dynamics.com",
                orgFriendlyName: "Dev Org",
                orgUniqueName: "devorg");

            DevKitWorkspaceHelper.EnsureEnvironmentReadme(
                tempDir,
                "mcp-uat",
                orgUrl: "https://uat.crm.dynamics.com",
                orgFriendlyName: "Uat Org",
                orgUniqueName: "uatorg",
                orgVersion: "9.2.0.2",
                userName: "Uat User");

            var readmePath = Path.Combine(tempDir, ".devkit", "README.md");
            Assert.IsTrue(File.Exists(readmePath));
            var content = File.ReadAllText(readmePath);
            StringAssert.Contains(content, "[mcp-dev]");
            StringAssert.Contains(content, "https://dev.crm.dynamics.com");
            StringAssert.Contains(content, "[mcp-uat]");
            StringAssert.Contains(content, "https://uat.crm.dynamics.com");
            Assert.AreEqual(1, Regex.Matches(content, @"^\[mcp-dev\]\r?$", RegexOptions.Multiline).Count);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void WhoAmITool_WritesEnvironmentReadmeInWorkspace()
    {
        var tempDir = CreateTempDir();
        try
        {
            var userId = Guid.NewGuid();
            var orgService = new FakeWhoAmIOrgService(userId);
            var connInfo = new FakeConnectionInfo(
                new Uri("https://mcpdev.crm.dynamics.com"),
                "MCP Dev",
                "mcpdevorg");
            var tool = new WhoAmITool(orgService, new McpExecutionContext(false), connInfo)
            {
                RoutingEnvId = "99",
                EnvFolderName = "mcp-dev",
                _workspaceFolder = tempDir
            };

            var result = tool.whoami();
            Assert.IsFalse(result.IsError == true);

            var readmePath = Path.Combine(tempDir, ".devkit", "README.md");
            Assert.IsTrue(File.Exists(readmePath));
            var content = File.ReadAllText(readmePath);
            StringAssert.Contains(content, "[mcp-dev]");
            StringAssert.Contains(content, "https://mcpdev.crm.dynamics.com");
            StringAssert.Contains(content, "MCP Dev");

            // Repeated whoami calls for the same env must not rewrite or duplicate README.md
            var firstWriteUtc = File.GetLastWriteTimeUtc(readmePath);
            var second = tool.whoami();
            Assert.IsFalse(second.IsError == true);
            Assert.AreEqual(content, File.ReadAllText(readmePath));
            Assert.AreEqual(firstWriteUtc, File.GetLastWriteTimeUtc(readmePath));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void WriteUniqueBackupText_And_Pair_UseGuidTimestampPrefixAndCollisionSuffix()
    {
        var tempDir = CreateTempDir();
        try
        {
            var id = Guid.NewGuid();
            var dir = DevKitWorkspaceHelper.GetResourceDirectory(tempDir, "mcp-dev", "form", "account");
            var p1 = DevKitWorkspaceHelper.WriteUniqueBackupText(dir, id, "update.formxml.json", "{\"v\":1}");
            var now = DateTime.Now;
            foreach (var candidate in new[] { now, now.AddSeconds(1) })
            {
                var seedPath = Path.Combine(dir, $"{id:N}-{candidate:yyyyMMddHHmmss}-update.formxml.json");
                if (!File.Exists(seedPath))
                    File.WriteAllText(seedPath, "{}");
            }
            var p2 = DevKitWorkspaceHelper.WriteUniqueBackupText(dir, id, "update.formxml.json", "{\"v\":2}");

            Assert.AreNotEqual(p1, p2);
            Assert.IsTrue(File.Exists(p1));
            Assert.IsTrue(File.Exists(p2));
            StringAssert.Matches(Path.GetFileName(p1), new Regex($@"^{id:N}-\d{{14}}-update\.formxml\.json$"));
            StringAssert.Matches(Path.GetFileName(p2), new Regex($@"^{id:N}-\d{{14}}-2-update\.formxml\.json$"));

            var viewDir = DevKitWorkspaceHelper.GetResourceDirectory(tempDir, "mcp-dev", "view", "account");
            var (f1, l1) = DevKitWorkspaceHelper.CreateUniqueBackupPair(
                viewDir, id, "update", ".fetchxml.xml", ".layoutxml.xml",
                s => s.Write("<fetch/>"u8), s => s.Write("<grid/>"u8));
            var (f2, l2) = DevKitWorkspaceHelper.CreateUniqueBackupPair(
                viewDir, id, "update", ".fetchxml.xml", ".layoutxml.xml",
                s => s.Write("<fetch/>"u8), s => s.Write("<grid/>"u8));

            Assert.AreNotEqual(f1, f2);
            Assert.AreEqual(
                Path.GetFileName(f1).Replace(".fetchxml.xml", ""),
                Path.GetFileName(l1).Replace(".layoutxml.xml", ""));
            Assert.AreEqual(
                Path.GetFileName(f2).Replace(".fetchxml.xml", ""),
                Path.GetFileName(l2).Replace(".layoutxml.xml", ""));
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void ResolveBackupPath_ResolvesRelativeAgainstWorkspaceNotCwd()
    {
        var tempDir = CreateTempDir();
        try
        {
            var rel = Path.Combine(".devkit", "mcp-dev", "form", "account", "abc.formxml.json");
            var resolved = DevKitWorkspaceHelper.ResolveBackupPath(rel, tempDir);
            Assert.AreEqual(Path.GetFullPath(Path.Combine(tempDir, rel)), resolved);
        }
        finally
        {
            DeleteTempDir(tempDir);
        }
    }

    [TestMethod]
    public void TryCreateWithOriginalGuid_ReusesOriginalOrFallsBackToNewGuid()
    {
        var originalId = Guid.NewGuid();
        var ctx = new McpExecutionContext(false);

        var allowService = new GuidEchoCreateOrgService(rejectExplicitGuid: false);
        var reusedId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
            ctx, allowService, new Entity("savedquery"), originalId, out var reused, out var warn1);
        Assert.AreEqual(originalId, reusedId);
        Assert.IsTrue(reused);
        Assert.IsNull(warn1);

        var rejectService = new GuidEchoCreateOrgService(rejectExplicitGuid: true);
        var fallbackId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
            ctx, rejectService, new Entity("savedquery"), originalId, out var reusedFallback, out var warn2);
        Assert.AreNotEqual(originalId, fallbackId);
        Assert.AreNotEqual(Guid.Empty, fallbackId);
        Assert.IsFalse(reusedFallback);
        StringAssert.Contains(warn2!, originalId.ToString("D"));
    }

    private sealed class GuidEchoCreateOrgService(bool rejectExplicitGuid) : IOrganizationService
    {
        public Guid Create(Entity entity)
        {
            if (entity.Id != Guid.Empty)
            {
                if (rejectExplicitGuid)
                    throw new InvalidOperationException("Duplicate or disallowed explicit GUID");
                return entity.Id;
            }
            return Guid.NewGuid();
        }
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => throw new NotImplementedException();
        public void Update(Entity entity) => throw new NotImplementedException();
        public void Delete(string entityName, Guid id) => throw new NotImplementedException();
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
        public EntityCollection RetrieveMultiple(QueryBase query) => throw new NotImplementedException();
        public OrganizationResponse Execute(OrganizationRequest request) => throw new NotImplementedException();
    }

    private sealed class FakeWhoAmIOrgService(Guid userId) : IOrganizationService
    {
        public OrganizationResponse Execute(OrganizationRequest request)
        {
            if (request is WhoAmIRequest)
            {
                var r = new WhoAmIResponse();
                r.Results["UserId"] = userId;
                r.Results["BusinessUnitId"] = Guid.NewGuid();
                r.Results["OrganizationId"] = Guid.NewGuid();
                return r;
            }
            if (request is RetrieveVersionRequest)
            {
                var r = new RetrieveVersionResponse();
                r.Results["Version"] = "9.2.2401.1";
                return r;
            }
            throw new NotImplementedException();
        }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) =>
            new("systemuser", id) { ["fullname"] = "Test User", ["domainname"] = "test@contoso.com" };

        public EntityCollection RetrieveMultiple(QueryBase query) => new();
        public Guid Create(Entity entity) => throw new NotImplementedException();
        public void Update(Entity entity) => throw new NotImplementedException();
        public void Delete(string entityName, Guid id) => throw new NotImplementedException();
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotImplementedException();
    }

    private sealed class FakeConnectionInfo(Uri uri, string friendlyName, string uniqueName) : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => uri;
        public string ConnectedOrgFriendlyName => friendlyName;
        public string ConnectedOrgUniqueName => uniqueName;
        public Version ConnectedOrgVersion => new(9, 2, 2401, 1);
        public Guid TenantId => Guid.Parse("11111111-1111-1111-1111-111111111111");
        public string EnvironmentId => "22222222-2222-2222-2222-222222222222";
    }
}
