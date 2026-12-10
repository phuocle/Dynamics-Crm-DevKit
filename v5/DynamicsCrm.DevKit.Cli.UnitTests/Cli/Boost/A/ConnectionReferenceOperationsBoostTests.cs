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
public sealed class ConnectionReferenceOperationsBoostTests
{
    private string _dir = "";
    private Guid _boundId;
    private Guid _unboundId;
    private Guid _managedId;
    private Guid _solId;

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_boostA_cr_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _boundId = Guid.NewGuid();
        _unboundId = Guid.NewGuid();
        _managedId = Guid.NewGuid();
        _solId = Guid.NewGuid();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private BoostStore Seed()
    {
        var s = new BoostStore();
        s.List("connectionreference").AddRange(new[]
        {
            new Entity("connectionreference", _boundId) { ["connectionreferencelogicalname"] = "dks_bound", ["connectionreferencedisplayname"] = "Bound", ["connectorid"] = "/apis/shared_dv", ["connectionid"] = "conn-1", ["ismanaged"] = false, ["statecode"] = new OptionSetValue(0), ["description"] = "desc" },
            new Entity("connectionreference", _unboundId) { ["connectionreferencelogicalname"] = "dks_unbound", ["connectionreferencedisplayname"] = "Unbound", ["connectorid"] = "/apis/shared_mail", ["ismanaged"] = false, ["statecode"] = new OptionSetValue(1) },
            new Entity("connectionreference", _managedId) { ["connectionreferencelogicalname"] = "dks_managed", ["connectorid"] = "/apis/shared_x", ["ismanaged"] = true },
        });
        s.List("solution").Add(new Entity("solution", _solId) { ["uniquename"] = "CrSol", ["friendlyname"] = "Cr Sol", ["ismanaged"] = false, ["publisherid"] = new EntityReference("publisher", _solId) });
        s.List("publisher").Add(new Entity("publisher", _solId) { ["customizationprefix"] = "dks", ["customizationoptionvalueprefix"] = 10000 });
        s.List("solutioncomponent").Add(new Entity("solutioncomponent", Guid.NewGuid()) { ["solutionid"] = _solId, ["objectid"] = _boundId });
        return s;
    }

    private Task<ModelContextProtocol.Protocol.CallToolResult> Run(BoostStore s, string action, string? target, JsonObject? payload = null,
        string? solution = null,
        Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? ask = null,
        bool dryRun = false, bool bypass = true) =>
        ConnectionReferenceOperations.RunAsync(s.Bundle(dryRun, bypass), action, target, solution, P(payload), ask, () => Task.FromResult<string?>(_dir), CancellationToken.None);

    [TestMethod]
    public async Task InvalidAction_And_List_Variants()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "nope", null)), "Invalid action");

        var def = await Run(s, "", null);
        Assert.AreEqual(3, Struct(def).GetProperty("totalCount").GetInt32());
        Assert.AreEqual(2, Struct(def).GetProperty("unboundCount").GetInt32());

        var trunc = await Run(s, "list", null, new JsonObject { ["max_records"] = 1 });
        Assert.IsTrue(Struct(trunc).GetProperty("truncated").GetBoolean());

        var inSol = await Run(s, "list", null, solution: "CrSol");
        Assert.AreEqual(1, Struct(inSol).GetProperty("totalCount").GetInt32());

        var byFriendly = await Run(s, "list", null, solution: "Cr Sol");
        Assert.AreEqual(1, Struct(byFriendly).GetProperty("totalCount").GetInt32());

        var noSol = await Run(s, "list", null, solution: "Nope");
        StringAssert.Contains(Text(noSol), "not found");
    }

    [TestMethod]
    public async Task Detail_Branches()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "detail", null)), "required");
        StringAssert.Contains(Text(await Run(s, "detail", "missing")), "not found");

        var byName = await Run(s, "detail", "dks_bound");
        Assert.IsFalse(byName.IsError == true, Text(byName));
        Assert.IsTrue(Struct(byName).GetProperty("connectionReference").GetProperty("isBound").GetBoolean());

        var byGuid = await Run(s, "detail", _unboundId.ToString("D"));
        Assert.AreEqual("Inactive", Struct(byGuid).GetProperty("connectionReference").GetProperty("state").GetString());
        StringAssert.Contains(Text(byGuid), "UNBOUND");
    }

    [TestMethod]
    public async Task Bind_Branches()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "bind", null)), "required");
        StringAssert.Contains(Text(await Run(s, "bind", "dks_unbound")), "connection_id is required");
        StringAssert.Contains(Text(await Run(s, "bind", "missing", new JsonObject { ["connection_id"] = "c" })), "not found");

        var same = await Run(s, "bind", "dks_bound", new JsonObject { ["connection_id"] = "CONN-1" });
        Assert.AreEqual("no_changes", Status(same));

        var dry = await Run(s, "bind", "dks_unbound", new JsonObject { ["connection_id"] = "c2" }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        s.IsAdmin = false;
        Assert.IsTrue((await Run(s, "bind", "dks_unbound", new JsonObject { ["connection_id"] = "c2" })).IsError == true);
        s.IsAdmin = true;

        var ok = await Run(s, "bind", "dks_bound", new JsonObject { ["connection_id"] = "c3" });
        Assert.AreEqual("updated", Status(ok));
        Assert.AreEqual("c3", s.Updated.Single()["connectionid"]);
    }

    [TestMethod]
    public async Task Delete_Branches_AndUndoRoundTrip()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "delete", null)), "required");
        StringAssert.Contains(Text(await Run(s, "delete", "missing")), "not found");
        StringAssert.Contains(Text(await Run(s, "delete", "dks_managed")), "managed");

        var dry = await Run(s, "delete", "dks_bound", dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));
        Assert.IsTrue(Struct(dry).GetProperty("isBound").GetBoolean());

        var declined = await Run(s, "delete", "dks_unbound", ask: Accept(("confirmDeleteConnectionReference", false)), bypass: false);
        Assert.AreEqual(0, s.Deleted.Count);
        Assert.IsFalse(declined.IsError == true, Text(declined));

        var ok = await Run(s, "delete", "dks_bound");
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.AreEqual("deleted", Status(ok));
        var backup = Struct(ok).GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backup));

        var undoDry = await Run(s, "undo", null, new JsonObject { ["backup_path"] = backup }, dryRun: true);
        Assert.AreEqual("not_executed", Status(undoDry));

        var undo = await Run(s, "undo", null, new JsonObject { ["backup_path"] = backup });
        Assert.IsFalse(undo.IsError == true, Text(undo));
        Assert.AreEqual("undone", Status(undo));
        var created = s.Created.Single(c => c.LogicalName == "connectionreference");
        Assert.AreEqual("conn-1", created["connectionid"]);
        Assert.AreEqual("desc", created["description"]);
    }

    private string Backup(string name, object data)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, TestBackupEnvelopeHelper.Wrap("connection_ref", data, action: "delete", tool: "manage_admin", environmentHost: BoostConnInfo.Host));
        return path;
    }

    [TestMethod]
    public async Task Undo_ErrorBranches_AndSolutionAttach()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "undo", null)), "backup_path is required");
        Assert.IsTrue((await Run(s, "undo", null, new JsonObject { ["backup_path"] = Path.Combine(_dir, "x.connectionref.json") })).IsError == true);

        var noObj = Backup("noobj.connectionref.json", new { other = 1 });
        StringAssert.Contains(Text(await Run(s, "undo", null, new JsonObject { ["backup_path"] = noObj })), "missing 'connectionReference'");

        var noName = Backup("noname.connectionref.json", new { connectionReference = new { id = Guid.NewGuid() } });
        StringAssert.Contains(Text(await Run(s, "undo", null, new JsonObject { ["backup_path"] = noName })), "missing required");

        var good = Backup("good.connectionref.json", new { connectionReference = new { id = Guid.NewGuid(), logicalName = "dks_new", connectorId = "/apis/x" } });

        var badSol = await Run(s, "undo", null, new JsonObject { ["backup_path"] = good }, solution: "NoSuchSolution");
        Assert.IsTrue(badSol.IsError == true);

        var withSol = await Run(s, "undo", null, new JsonObject { ["backup_path"] = good }, solution: "CrSol");
        Assert.IsFalse(withSol.IsError == true, Text(withSol));
        Assert.AreEqual("undone", Status(withSol));
        Assert.AreEqual("dks_new", s.Created.Single()["connectionreferencedisplayname"]);
    }
}
