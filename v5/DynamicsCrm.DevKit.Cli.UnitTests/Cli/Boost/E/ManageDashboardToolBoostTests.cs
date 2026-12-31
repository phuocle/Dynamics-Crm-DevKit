#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A.BoostStore;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.E;

[TestClass]
[DoNotParallelize]
public sealed class ManageDashboardToolBoostTests
{
    private string _dir = "";
    private readonly Guid _id = Guid.NewGuid();
    private const string Xml = "<form><tabs/></form>";

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_boostE_dash_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private BoostStore Seed(bool managed = false, bool isDefault = false)
    {
        var s = new BoostStore();
        s.ExecuteOverride = req => req is Microsoft.Crm.Sdk.Messages.RetrieveDependenciesForDeleteRequest
            ? new Microsoft.Crm.Sdk.Messages.RetrieveDependenciesForDeleteResponse { Results = new ParameterCollection { ["EntityCollection"] = new EntityCollection() } }
            : null;
        s.List("systemform").Add(new Entity("systemform", _id)
        {
            ["formid"] = _id,
            ["name"] = "Dash",
            ["type"] = new OptionSetValue(0),
            ["objecttypecode"] = "account",
            ["formxml"] = Xml,
            ["ismanaged"] = managed,
            ["isdefault"] = isDefault,
        });
        return s;
    }

    private Task<CallToolResult> Run(BoostStore s, string action, string? entity = null, string? id = null, string? name = null,
        string? solution = null, JsonObject? payload = null, bool dryRun = false,
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ask = null, bool bypass = true) =>
        ManageDashboardTool.RunAsync(s.Bundle(dryRun, bypass), action, entity, id, name, solution, P(payload),
            () => Task.FromResult(_dir), CancellationToken.None, ask);

    [TestMethod]
    public async Task Validation_Paths()
    {
        using var s = Seed();
        Assert.AreEqual(true, (await Run(s, "create", name: "Pbi", payload: new JsonObject { ["kind"] = "powerbi" })).IsError);
        Assert.AreEqual(true, (await Run(s, "update", id: _id.ToString(), payload: new JsonObject { ["kind"] = "powerbi" })).IsError);
        Assert.AreEqual(true, (await Run(s, "list", payload: new JsonObject { ["kind"] = "zzz" })).IsError);
        Assert.AreEqual(true, (await Run(s, "bogus")).IsError);
        Assert.AreEqual(true, (await Run(s, "detail")).IsError);
        Assert.AreEqual(true, (await Run(s, "detail", id: "nope")).IsError);
        Assert.AreEqual(true, (await Run(s, "detail", name: "Missing")).IsError);
        Assert.AreEqual(true, (await Run(s, "create")).IsError);
        Assert.AreEqual(true, (await Run(s, "update", id: "bad")).IsError);
        Assert.AreEqual(true, (await Run(s, "update", id: Guid.NewGuid().ToString())).IsError);
        Assert.AreEqual(true, (await Run(s, "update", id: _id.ToString())).IsError);
        Assert.AreEqual(true, (await Run(s, "rename", id: "bad")).IsError);
        Assert.AreEqual(true, (await Run(s, "rename", id: _id.ToString())).IsError);
        Assert.AreEqual(true, (await Run(s, "rename", id: Guid.NewGuid().ToString(), name: "n")).IsError);
        Assert.AreEqual(true, (await Run(s, "set_default", id: "bad")).IsError);
        Assert.AreEqual(true, (await Run(s, "set_default", id: Guid.NewGuid().ToString())).IsError);
        Assert.AreEqual(true, (await Run(s, "delete", id: "bad")).IsError);
        Assert.AreEqual(true, (await Run(s, "delete", id: Guid.NewGuid().ToString())).IsError);
        Assert.AreEqual(true, (await Run(s, "undo", id: "bad")).IsError);
    }

    [TestMethod]
    public async Task List_Detail_Filters()
    {
        using var s = Seed();
        foreach (var kind in new[] { "standard", "interactive_multi", "all" })
        {
            var r = await Run(s, "list", entity: "Account", name: "Da", payload: new JsonObject { ["kind"] = kind, ["include_formxml"] = true });
            Assert.AreNotEqual(true, r.IsError);
        }
        Assert.AreNotEqual(true, (await Run(s, "detail", id: _id.ToString())).IsError);
        Assert.AreNotEqual(true, (await Run(s, "detail", name: "Dash")).IsError);
        s.List("systemform").Add(new Entity("systemform", Guid.NewGuid()) { ["name"] = "Dash" });
        Assert.AreEqual(true, (await Run(s, "detail", name: "Dash")).IsError);
    }

    [TestMethod]
    public async Task Create_Paths()
    {
        using var s = Seed();
        var dry = await Run(s, "create", name: "N", payload: new JsonObject { ["formxml"] = Xml }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));
        var ok = await Run(s, "create", entity: "account", name: "N", solution: "sol", payload: new JsonObject { ["formxml"] = Xml });
        Assert.AreNotEqual(true, ok.IsError, Text(ok));
        Assert.IsTrue(s.Created.Any(e => e.LogicalName == "systemform"));
        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "create", name: "N", payload: new JsonObject { ["formxml"] = Xml })).IsError);
    }

    [TestMethod]
    public async Task Update_Rename_SetDefault_Paths()
    {
        using var s = Seed();
        var idStr = _id.ToString();
        var dryU = await Run(s, "update", id: idStr, payload: new JsonObject { ["formxml"] = Xml }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dryU));
        Assert.AreEqual("not_executed", Status(await Run(s, "rename", id: idStr, name: "R", dryRun: true)));
        Assert.AreEqual("not_executed", Status(await Run(s, "set_default", id: idStr, dryRun: true)));

        var upd = await Run(s, "update", id: idStr, solution: "sol", payload: new JsonObject { ["formxml"] = Xml + " " });
        Assert.AreNotEqual(true, upd.IsError, Text(upd));
        Assert.IsTrue(File.Exists(Struct(upd).GetProperty("backupPath").GetString()!));
        Assert.AreNotEqual(true, (await Run(s, "rename", id: idStr, name: "R2")).IsError);
        Assert.AreNotEqual(true, (await Run(s, "set_default", id: idStr)).IsError);

        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "update", id: idStr, payload: new JsonObject { ["formxml"] = Xml })).IsError);
        Assert.AreEqual(true, (await Run(s, "rename", id: idStr, name: "R3")).IsError);
        Assert.AreEqual(true, (await Run(s, "set_default", id: idStr)).IsError);
        Assert.AreEqual(true, (await Run(s, "delete", id: idStr)).IsError);
    }

    [TestMethod]
    public async Task Delete_Guards_And_Success()
    {
        var idStr = _id.ToString();
        using (var s = Seed(managed: true))
            Assert.AreEqual(true, (await Run(s, "delete", id: idStr)).IsError);
        using (var s = Seed())
        {
            s.List("systemform")[0].Attributes.Remove("ismanaged");
            Assert.AreEqual(true, (await Run(s, "delete", id: idStr)).IsError);
        }
        using (var s = Seed(isDefault: true))
            Assert.AreEqual(true, (await Run(s, "delete", id: idStr)).IsError);
        using (var s = Seed())
        {
            s.List("systemform")[0]["canbedeleted"] = new BooleanManagedProperty(false);
            Assert.AreEqual(true, (await Run(s, "delete", id: idStr)).IsError);
        }
        using (var s = Seed())
        {
            Assert.AreEqual("not_executed", Status(await Run(s, "delete", id: idStr, dryRun: true)));
            var declined = await Run(s, "delete", id: idStr, bypass: false, ask: Decline());
            Assert.AreEqual(0, s.Deleted.Count, Text(declined));
            var del = await Run(s, "delete", id: idStr);
            Assert.AreNotEqual(true, del.IsError, Text(del));
            Assert.AreEqual(1, s.Deleted.Count);
        }
    }

    [TestMethod]
    public async Task Undo_Paths()
    {
        using var s = Seed();
        var idStr = _id.ToString();
        var upd = await Run(s, "update", id: idStr, payload: new JsonObject { ["formxml"] = Xml });
        var backup = Struct(upd).GetProperty("backupPath").GetString()!;

        Assert.AreEqual(true, (await Run(s, "undo", id: Guid.NewGuid().ToString(), payload: new JsonObject { ["backup_path"] = backup })).IsError);
        Assert.AreEqual("not_executed", Status(await Run(s, "undo", id: idStr, payload: new JsonObject { ["backup_path"] = backup }, dryRun: true)));
        var undo = await Run(s, "undo", id: idStr, solution: "sol", payload: new JsonObject { ["backup_path"] = backup });
        Assert.AreNotEqual(true, undo.IsError, Text(undo));
        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "undo", payload: new JsonObject { ["backup_path"] = backup })).IsError);
        s.IsAdmin = true;

        // deleted dashboard -> recreate
        s.List("systemform").Clear();
        Assert.AreEqual("not_executed", Status(await Run(s, "undo", payload: new JsonObject { ["backup_path"] = backup }, dryRun: true)));
        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "undo", payload: new JsonObject { ["backup_path"] = backup })).IsError);
        s.IsAdmin = true;
        var re = await Run(s, "undo", solution: "sol", payload: new JsonObject { ["backup_path"] = backup });
        Assert.AreNotEqual(true, re.IsError, Text(re));
        Assert.IsTrue(s.Created.Any(e => e.LogicalName == "systemform"));

        Assert.AreEqual(true, (await Run(s, "undo", payload: new JsonObject { ["backup_path"] = Path.Combine(_dir, "missing.json") })).IsError);
    }
}
