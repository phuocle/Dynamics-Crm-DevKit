#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A.BoostStore;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A;

[TestClass]
[DoNotParallelize]
public sealed class SolutionManagementBoostTests
{
    private string _dir = "";
    private string _origCwd = "";
    private Guid _pubId;
    private Guid _solId;

    [TestInitialize]
    public void Init()
    {
        _origCwd = Environment.CurrentDirectory;
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_boostA_sol_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        Environment.CurrentDirectory = _dir;
        _pubId = Guid.NewGuid();
        _solId = Guid.NewGuid();
    }

    [TestCleanup]
    public void Cleanup()
    {
        Environment.CurrentDirectory = _origCwd;
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private Task<string?> Ws() => Task.FromResult<string?>(_dir);

    private BoostStore Seed()
    {
        var s = new BoostStore();
        s.List("publisher").Add(new Entity("publisher", _pubId)
        {
            ["uniquename"] = "contosopub",
            ["friendlyname"] = "Contoso",
            ["customizationprefix"] = "cnt",
            ["customizationoptionvalueprefix"] = 10100
        });
        s.List("solution").AddRange(new[]
        {
            new Entity("solution", _solId)
            {
                ["uniquename"] = "AppCore", ["friendlyname"] = "App Core", ["version"] = "1.2.3.4", ["ismanaged"] = false,
                ["description"] = "d", ["installedon"] = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc),
                ["publisherid"] = new EntityReference("publisher", _pubId) { Name = "Contoso" },
                ["pub.uniquename"] = new AliasedValue("publisher", "uniquename", "contosopub"),
                ["pub.friendlyname"] = new AliasedValue("publisher", "friendlyname", "Contoso"),
                ["pub.customizationprefix"] = new AliasedValue("publisher", "customizationprefix", "cnt")
            },
            new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ManagedSol", ["friendlyname"] = "Managed Sol", ["version"] = "2.0.0.0", ["ismanaged"] = true },
            new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "Default", ["friendlyname"] = "Default Solution", ["version"] = "1.0.0.0", ["ismanaged"] = false },
            new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "TwinA", ["friendlyname"] = "Twin", ["version"] = "1.0.0.0", ["ismanaged"] = false },
            new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "TwinB", ["friendlyname"] = "Twin", ["version"] = "1.0.0.0", ["ismanaged"] = false },
            new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "Dup", ["friendlyname"] = "Dup1", ["version"] = "1.0.0.0", ["ismanaged"] = false },
            new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "dup", ["friendlyname"] = "Dup2", ["version"] = "1.0.0.0", ["ismanaged"] = false },
        });
        return s;
    }

    private Task<ModelContextProtocol.Protocol.CallToolResult> Run(BoostStore s, string action, string? target, JsonObject? payload = null,
        Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? ask = null,
        bool dryRun = false, bool bypass = true, Func<Task<string?>>? ws = null) =>
        SolutionManagement.RunAsync(s.Bundle(dryRun, bypass), action, target, P(payload), ws ?? Ws, ask, CancellationToken.None);

    [TestMethod]
    public async Task InvalidAction_ReturnsError()
    {
        using var s = Seed();
        var r = await Run(s, "bogus", null);
        Assert.IsTrue(r.IsError == true);
        StringAssert.Contains(Text(r), "Invalid action");
    }

    [TestMethod]
    public async Task List_DefaultAndTruncated_FormatsSolutions()
    {
        using var s = Seed();
        var r = await Run(s, "", null);
        Assert.IsFalse(r.IsError == true, Text(r));
        Assert.AreEqual("list", Struct(r).GetProperty("action").GetString());
        Assert.IsFalse(Struct(r).GetProperty("truncated").GetBoolean());

        var r2 = await Run(s, "list", null, new JsonObject { ["max_records"] = 1, ["include_managed"] = true });
        Assert.IsTrue(Struct(r2).GetProperty("truncated").GetBoolean());
        Assert.AreEqual(1, Struct(r2).GetProperty("solutions").GetArrayLength());
        var first = Struct(r2).GetProperty("solutions")[0];
        Assert.IsTrue(first.TryGetProperty("uniqueName", out _));
    }

    [TestMethod]
    public async Task Detail_ResolutionBranches()
    {
        using var s = Seed();
        s.List("solutioncomponent").AddRange(new[]
        {
            new Entity("solutioncomponent", Guid.NewGuid()) { ["solutionid"] = _solId, ["componenttype"] = new OptionSetValue(1) },
            new Entity("solutioncomponent", Guid.NewGuid()) { ["solutionid"] = _solId, ["componenttype"] = new OptionSetValue(1) },
            new Entity("solutioncomponent", Guid.NewGuid()) { ["solutionid"] = _solId, ["componenttype"] = new OptionSetValue(60) },
            new Entity("solutioncomponent", Guid.NewGuid()) { ["solutionid"] = _solId },
        });

        var missing = await Run(s, "detail", null);
        Assert.IsTrue(missing.IsError == true);

        var byUnique = await Run(s, "detail", null, new JsonObject { ["unique_name"] = "appcore" });
        Assert.IsFalse(byUnique.IsError == true, Text(byUnique));
        Assert.AreEqual(4, Struct(byUnique).GetProperty("componentCount").GetInt32());
        Assert.AreEqual(3, Struct(byUnique).GetProperty("componentsByType").GetArrayLength());

        var byGuid = await Run(s, "detail", _solId.ToString("D"));
        Assert.IsFalse(byGuid.IsError == true, Text(byGuid));

        var byFriendly = await Run(s, "detail", "App Core");
        Assert.IsFalse(byFriendly.IsError == true, Text(byFriendly));

        var badGuid = await Run(s, "detail", Guid.NewGuid().ToString("D"));
        Assert.IsTrue(badGuid.IsError == true);
        StringAssert.Contains(Text(badGuid), "was not found");

        var ambFriendly = await Run(s, "detail", "Twin");
        Assert.IsTrue(ambFriendly.IsError == true);
        StringAssert.Contains(Text(ambFriendly), "Multiple solutions");

        var ambUnique = await Run(s, "detail", "dup");
        Assert.IsTrue(ambUnique.IsError == true);
        StringAssert.Contains(Text(ambUnique), "Multiple solutions");

        var none = await Run(s, "detail", "Nope");
        Assert.IsTrue(none.IsError == true);
        StringAssert.Contains(Text(none), "was not found");
    }

    [TestMethod]
    public async Task Create_ValidationDryRunDuplicateAndSuccess()
    {
        using var s = Seed();
        Assert.IsTrue((await Run(s, "create", null, new JsonObject())).IsError == true);
        Assert.IsTrue((await Run(s, "create", null, new JsonObject { ["display_name"] = "X" })).IsError == true);
        Assert.IsTrue((await Run(s, "create", null, new JsonObject { ["display_name"] = "X", ["publisher"] = "nope" })).IsError == true);

        var badName = await Run(s, "create", null, new JsonObject { ["display_name"] = "X", ["publisher"] = "cnt", ["unique_name"] = "1bad" });
        StringAssert.Contains(Text(badName), "Invalid payload.unique_name");

        var badVer = await Run(s, "create", null, new JsonObject { ["display_name"] = "X", ["publisher"] = "cnt", ["version"] = "1.0" });
        StringAssert.Contains(Text(badVer), "Invalid payload.version");

        var dup = await Run(s, "create", null, new JsonObject { ["display_name"] = "X", ["publisher"] = "cnt", ["unique_name"] = "AppCore" });
        StringAssert.Contains(Text(dup), "already exists");

        var dry = await Run(s, "create", null, new JsonObject { ["display_name"] = "My App", ["publisher"] = "contosopub", ["description"] = "desc" }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));
        Assert.AreEqual("MyApp", Struct(dry).GetProperty("uniqueName").GetString());
        Assert.AreEqual(0, s.Created.Count);

        var ok = await Run(s, "create", null, new JsonObject { ["display_name"] = "9 Lives!", ["publisher"] = "cnt", ["description"] = "hello", ["version"] = "2.1.0.0" });
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.AreEqual("created", Status(ok));
        Assert.AreEqual("Solution_9Lives", Struct(ok).GetProperty("uniqueName").GetString());
        Assert.AreEqual("hello", s.Created.Single()["description"]);
    }

    [TestMethod]
    public async Task Update_AllBranches()
    {
        using var s = Seed();
        Assert.IsTrue((await Run(s, "update", null)).IsError == true);
        Assert.IsTrue((await Run(s, "update", "Nope")).IsError == true);
        StringAssert.Contains(Text(await Run(s, "update", "Default", new JsonObject { ["display_name"] = "z" })), "System solution");
        StringAssert.Contains(Text(await Run(s, "update", "ManagedSol", new JsonObject { ["display_name"] = "z" })), "Managed solution");
        StringAssert.Contains(Text(await Run(s, "update", "AppCore", new JsonObject { ["display_name"] = " " })), "cannot be empty");
        StringAssert.Contains(Text(await Run(s, "update", "AppCore", new JsonObject { ["version"] = "bad" })), "Invalid payload.version");

        var same = await Run(s, "update", "AppCore", new JsonObject { ["display_name"] = "App Core", ["description"] = "d", ["version"] = "1.2.3.4" });
        Assert.AreEqual("no_changes", Status(same));

        var dry = await Run(s, "update", "AppCore", new JsonObject { ["display_name"] = "New" }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));
        Assert.AreEqual(0, s.Updated.Count);

        var ok = await Run(s, "update", null, new JsonObject { ["unique_name"] = "AppCore", ["display_name"] = "New Name", ["description"] = null, ["version"] = "1.2.4.0" });
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.AreEqual("updated", Status(ok));
        var upd = s.Updated.Single();
        Assert.AreEqual("New Name", upd["friendlyname"]);
        Assert.AreEqual("", upd["description"]);
        Assert.AreEqual("1.2.4.0", upd["version"]);
    }

    [TestMethod]
    public async Task Export_Branches()
    {
        using var s = Seed();
        Assert.IsTrue((await Run(s, "export", null)).IsError == true);
        Assert.IsTrue((await Run(s, "export", "Nope")).IsError == true);
        StringAssert.Contains(Text(await Run(s, "export", "Default")), "cannot be exported");
        StringAssert.Contains(Text(await Run(s, "export", "ManagedSol")), "managed");

        var dry = await Run(s, "export", "AppCore", new JsonObject { ["managed"] = true }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        var outside = await Run(s, "export", "AppCore", new JsonObject { ["output_path"] = Path.Combine(Path.GetTempPath(), "..", "outside_boost.zip") });
        StringAssert.Contains(Text(outside), "inside the active workspace");

        var rel = await Run(s, "export", "AppCore", new JsonObject { ["output_path"] = Path.Combine("out", "a.zip") });
        Assert.IsFalse(rel.IsError == true, Text(rel));
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "out", "a.zip")));

        var abs = await Run(s, "export", "AppCore", new JsonObject { ["output_path"] = Path.Combine(_dir, "b.zip") });
        Assert.IsFalse(abs.IsError == true, Text(abs));
        Assert.IsTrue(File.Exists(Path.Combine(_dir, "b.zip")));

        var def = await Run(s, "export", "AppCore");
        Assert.IsFalse(def.IsError == true, Text(def));
        Assert.IsTrue(File.Exists(Struct(def).GetProperty("savedPath").GetString()));

        // null workspace falls back to current directory (temp dir in this test)
        var fallback = await Run(s, "export", "AppCore", ws: () => Task.FromResult<string?>(null));
        Assert.IsFalse(fallback.IsError == true, Text(fallback));

        s.ExportBytes = Array.Empty<byte>();
        var empty = await Run(s, "export", "AppCore");
        StringAssert.Contains(Text(empty), "empty archive");
    }

    [TestMethod]
    public async Task Clone_Branches()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "clone_patch", null)), "target is required");
        Assert.IsTrue((await Run(s, "clone_patch", "Nope")).IsError == true);
        Assert.IsTrue((await Run(s, "clone_patch", "Default")).IsError == true);
        Assert.IsTrue((await Run(s, "clone_solution", "ManagedSol")).IsError == true);
        StringAssert.Contains(Text(await Run(s, "clone_patch", "AppCore", new JsonObject { ["target_version"] = "x" })), "Invalid payload.target_version");

        var dry = await Run(s, "clone_solution", "AppCore", dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));
        Assert.AreEqual("1.3.0.0", Struct(dry).GetProperty("targetVersion").GetString());

        s.IsAdmin = false;
        StringAssert.Contains(Text(await Run(s, "clone_patch", "AppCore")), "System Administrator");
        s.IsAdmin = true;

        var declined = await Run(s, "clone_patch", "AppCore", ask: Decline(), bypass: false);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        Assert.AreNotEqual("cloned", Status(declined));

        var patch = await Run(s, "clone_patch", "AppCore", new JsonObject { ["display_name"] = "P1" });
        Assert.AreEqual("cloned", Status(patch));
        Assert.AreEqual("1.2.4.0", Struct(patch).GetProperty("version").GetString());

        var sol = await Run(s, "clone_solution", "AppCore", ask: Accept(("confirmCloneSolution", true)), bypass: false);
        Assert.AreEqual("cloned", Status(sol));
        Assert.AreEqual("1.3.0.0", Struct(sol).GetProperty("version").GetString());
        Assert.IsTrue(s.Executed.Any(r => r is Microsoft.Crm.Sdk.Messages.CloneAsSolutionRequest));
    }

    [TestMethod]
    public async Task Delete_Branches_AndBackup()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "delete", null)), "target is required");
        Assert.IsTrue((await Run(s, "delete", "Nope")).IsError == true);
        Assert.IsTrue((await Run(s, "delete", "Default")).IsError == true);

        // child patch blocks
        var patchId = Guid.NewGuid();
        s.List("solution").Add(new Entity("solution", patchId) { ["uniquename"] = "AppCore_Patch", ["friendlyname"] = "Patch", ["parentsolutionid"] = new EntityReference("solution", _solId), ["ismanaged"] = false, ["version"] = "1.0.0.0" });
        var blocked = await Run(s, "delete", "AppCore");
        StringAssert.Contains(Text(blocked), "child patch");
        s.List("solution").RemoveAll(e => e.Id == patchId);

        s.List("solutioncomponent").Add(new Entity("solutioncomponent", Guid.NewGuid())
        {
            ["solutionid"] = _solId, ["componenttype"] = new OptionSetValue(60), ["objectid"] = Guid.NewGuid(), ["rootcomponentbehavior"] = new OptionSetValue(1)
        });

        var dry = await Run(s, "delete", "AppCore", dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        var unavailable = await Run(s, "delete", "AppCore", bypass: false);
        Assert.AreEqual("confirmation_unavailable", Status(unavailable));

        s.IsAdmin = false;
        Assert.IsTrue((await Run(s, "delete", "AppCore")).IsError == true);
        s.IsAdmin = true;

        var declined = await Run(s, "delete", "AppCore", ask: Decline(), bypass: false);
        Assert.AreEqual(0, s.Deleted.Count);
        Assert.IsFalse(declined.IsError == true, Text(declined));

        var ok = await Run(s, "delete", "AppCore");
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.AreEqual("deleted", Status(ok));
        Assert.AreEqual(1, s.Deleted.Count);
        Assert.IsTrue(File.Exists(Struct(ok).GetProperty("backupPath").GetString()));
    }

    private string WriteBackup(string name, object data)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, TestBackupEnvelopeHelper.Wrap("solution", data, action: "delete", tool: "manage_admin", environmentHost: BoostConnInfo.Host));
        return path;
    }

    [TestMethod]
    public async Task Undo_Branches()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "undo", null)), "backup_path is required");

        var missingFile = await Run(s, "undo", null, new JsonObject { ["backup_path"] = Path.Combine(_dir, "missing.solution-manifest.json") });
        Assert.IsTrue(missingFile.IsError == true);

        var incomplete = WriteBackup("inc.solution-manifest.json", new { solutionId = Guid.NewGuid(), displayName = "x" });
        StringAssert.Contains(Text(await Run(s, "undo", null, new JsonObject { ["backup_path"] = incomplete })), "missing required");

        var compId = Guid.NewGuid();
        var good = WriteBackup("good.solution-manifest.json", new
        {
            solutionId = Guid.NewGuid(),
            uniqueName = "Restored",
            displayName = "Restored Sol",
            version = "3.0.0.0",
            description = "desc",
            publisherId = _pubId,
            components = new object[]
            {
                new { componentType = 60, objectId = compId, rootComponentBehavior = 1 },
                new { componentType = 61, objectId = Guid.NewGuid(), rootComponentBehavior = 0 },
                new { componentType = 62, objectId = Guid.Empty, rootComponentBehavior = 0 },
            }
        });

        var dry = await Run(s, "undo", null, new JsonObject { ["backup_path"] = good }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        s.IsAdmin = false;
        Assert.IsTrue((await Run(s, "undo", null, new JsonObject { ["backup_path"] = good })).IsError == true);
        s.IsAdmin = true;

        s.ExecuteOverride = req => req is Microsoft.Crm.Sdk.Messages.AddSolutionComponentRequest a && a.ComponentType == 61
            ? throw new InvalidOperationException("boom")
            : null;
        var ok = await Run(s, "undo", null, new JsonObject { ["backup_path"] = good });
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.AreEqual("undone", Status(ok));
        Assert.AreEqual(1, Struct(ok).GetProperty("componentsAdded").GetInt32());
        Assert.AreEqual(3, Struct(ok).GetProperty("totalComponents").GetInt32());
        Assert.IsTrue(Struct(ok).TryGetProperty("warnings", out var w) && w.GetArrayLength() >= 1);
        Assert.AreEqual("desc", s.Created.Single(e => e.LogicalName == "solution")["description"]);
    }

    [TestMethod]
    public async Task Import_ActionIsRoutedToImportOperations()
    {
        using var s = Seed();
        var r = await Run(s, "import", null, new JsonObject());
        Assert.IsTrue(r.IsError == true);
    }
}
