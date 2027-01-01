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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Boost.A;

[TestClass]
[DoNotParallelize]
public sealed class PublisherManagementBoostTests
{
    private string _dir = "";
    private Guid _pubId;

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_boostA_pub_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _pubId = Guid.NewGuid();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private BoostStore Seed()
    {
        var s = new BoostStore();
        s.List("publisher").AddRange(new[]
        {
            new Entity("publisher", _pubId) { ["uniquename"] = "contosopub", ["friendlyname"] = "Contoso", ["description"] = "old", ["customizationprefix"] = "cnt", ["customizationoptionvalueprefix"] = 10000, ["isreadonly"] = false },
            new Entity("publisher", Guid.NewGuid()) { ["uniquename"] = "MicrosoftCorporation", ["friendlyname"] = "Microsoft", ["customizationprefix"] = "ms", ["customizationoptionvalueprefix"] = 10100, ["isreadonly"] = true },
            new Entity("publisher", Guid.NewGuid()) { ["uniquename"] = "DefaultPublisherorg", ["friendlyname"] = "Default Publisher", ["customizationprefix"] = "new", ["customizationoptionvalueprefix"] = 10200, ["isreadonly"] = false },
            new Entity("publisher", Guid.NewGuid()) { ["uniquename"] = "twin1", ["friendlyname"] = "Twin", ["customizationprefix"] = "tw1", ["customizationoptionvalueprefix"] = 10300 },
            new Entity("publisher", Guid.NewGuid()) { ["uniquename"] = "twin2", ["friendlyname"] = "Twin", ["customizationprefix"] = "tw2", ["customizationoptionvalueprefix"] = 10400 },
            new Entity("publisher", Guid.NewGuid()) { ["uniquename"] = "pfx1", ["friendlyname"] = "P1", ["customizationprefix"] = "same", ["customizationoptionvalueprefix"] = 10500 },
            new Entity("publisher", Guid.NewGuid()) { ["uniquename"] = "pfx2", ["friendlyname"] = "P2", ["customizationprefix"] = "same", ["customizationoptionvalueprefix"] = 10600 },
        });
        return s;
    }

    private Task<ModelContextProtocol.Protocol.CallToolResult> Run(BoostStore s, string action, string? target, JsonObject? payload = null,
        Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? ask = null,
        bool dryRun = false, bool bypass = true) =>
        PublisherManagement.RunAsync(s.Bundle(dryRun, bypass), action, target, P(payload), ask, () => Task.FromResult<string?>(_dir), CancellationToken.None);

    [TestMethod]
    public async Task InvalidAction_And_List()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "weird", null)), "Invalid action");

        var def = await Run(s, "", null);
        Assert.IsFalse(def.IsError == true, Text(def));
        Assert.AreEqual(6, Struct(def).GetProperty("totalCount").GetInt32());

        var all = await Run(s, "list", null, new JsonObject { ["include_microsoft"] = true, ["max_records"] = 2 });
        Assert.IsTrue(Struct(all).GetProperty("truncated").GetBoolean());
        Assert.AreEqual(2, Struct(all).GetProperty("publishers").GetArrayLength());
    }

    [TestMethod]
    public async Task Detail_Branches()
    {
        using var s = Seed();
        s.List("solution").Add(new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "S1", ["friendlyname"] = "S1", ["version"] = "1.0.0.0", ["publisherid"] = new EntityReference("publisher", _pubId) });

        Assert.IsTrue((await Run(s, "detail", null)).IsError == true);

        var byPrefix = await Run(s, "detail", "cnt");
        Assert.IsFalse(byPrefix.IsError == true, Text(byPrefix));
        Assert.AreEqual(1, Struct(byPrefix).GetProperty("solutionCount").GetInt32());

        var byUniquePayload = await Run(s, "detail", null, new JsonObject { ["unique_name"] = "contosopub" });
        Assert.IsFalse(byUniquePayload.IsError == true, Text(byUniquePayload));

        var byFriendly = await Run(s, "detail", "Contoso");
        Assert.IsFalse(byFriendly.IsError == true, Text(byFriendly));

        var byGuid = await Run(s, "detail", _pubId.ToString("D"));
        Assert.IsFalse(byGuid.IsError == true, Text(byGuid));

        var missGuid = await Run(s, "detail", Guid.NewGuid().ToString("D"));
        StringAssert.Contains(Text(missGuid), "was not found");

        StringAssert.Contains(Text(await Run(s, "detail", "Twin")), "Multiple publishers");
        StringAssert.Contains(Text(await Run(s, "detail", "same")), "Multiple publishers");
        StringAssert.Contains(Text(await Run(s, "detail", "nothing")), "was not found");
    }

    [TestMethod]
    public async Task Create_Branches()
    {
        using var s = Seed();
        Assert.IsTrue((await Run(s, "create", null, new JsonObject())).IsError == true);
        StringAssert.Contains(Text(await Run(s, "create", null, new JsonObject { ["display_name"] = "A" })), "prefix is required");
        StringAssert.Contains(Text(await Run(s, "create", null, new JsonObject { ["display_name"] = "A", ["prefix"] = "1x" })), "Invalid publisher prefix");
        StringAssert.Contains(Text(await Run(s, "create", null, new JsonObject { ["display_name"] = "A", ["prefix"] = "MSCRM" })), "reserved");
        StringAssert.Contains(Text(await Run(s, "create", null, new JsonObject { ["display_name"] = "A", ["prefix"] = "abc", ["unique_name"] = "9bad" })), "Invalid payload.unique_name");
        StringAssert.Contains(Text(await Run(s, "create", null, new JsonObject { ["display_name"] = "A", ["prefix"] = "abc", ["unique_name"] = "CONTOSOPUB" })), "already exists");
        StringAssert.Contains(Text(await Run(s, "create", null, new JsonObject { ["display_name"] = "A", ["prefix"] = "CNT" })), "prefix 'cnt' already exists");
        StringAssert.Contains(Text(await Run(s, "create", null, new JsonObject { ["display_name"] = "A", ["prefix"] = "abc", ["option_value_prefix"] = 5 })), "between 10000 and 99999");

        var dry = await Run(s, "create", null, new JsonObject { ["display_name"] = "Acme Corp", ["prefix"] = "acme", ["option_value_prefix"] = 50000 }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));
        Assert.AreEqual("AcmeCorp", Struct(dry).GetProperty("uniqueName").GetString());

        var ok = await Run(s, "create", null, new JsonObject { ["display_name"] = "!!!", ["prefix"] = "zed", ["description"] = "desc" });
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.AreEqual("zed_publisher", Struct(ok).GetProperty("uniqueName").GetString());
        Assert.AreEqual(10700, Struct(ok).GetProperty("optionValuePrefix").GetInt32());
        Assert.AreEqual("desc", s.Created.Single()["description"]);
    }

    [TestMethod]
    public async Task Update_Branches()
    {
        using var s = Seed();
        Assert.IsTrue((await Run(s, "update", null)).IsError == true);
        StringAssert.Contains(Text(await Run(s, "update", "cnt", new JsonObject { ["prefix"] = "xyz" })), "cannot be changed");
        StringAssert.Contains(Text(await Run(s, "update", "cnt", new JsonObject { ["unique_name"] = "x" })), "immutable");
        Assert.IsTrue((await Run(s, "update", "nope", new JsonObject { ["display_name"] = "x" })).IsError == true);
        StringAssert.Contains(Text(await Run(s, "update", "MicrosoftCorporation", new JsonObject { ["display_name"] = "x" })), "read-only");
        StringAssert.Contains(Text(await Run(s, "update", "cnt", new JsonObject { ["display_name"] = "" })), "cannot be empty");
        StringAssert.Contains(Text(await Run(s, "update", "cnt", new JsonObject { ["option_value_prefix"] = 1 })), "between 10000 and 99999");

        var same = await Run(s, "update", "cnt", new JsonObject { ["display_name"] = "Contoso", ["description"] = "old", ["option_value_prefix"] = 10000 });
        Assert.AreEqual("no_changes", Status(same));

        var dry = await Run(s, "update", "cnt", new JsonObject { ["display_name"] = "New" }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        var viaPayload = await Run(s, "update", null, new JsonObject { ["unique_name"] = "contosopub", ["display_name"] = "Via" });
        Assert.AreEqual("updated", Status(viaPayload));
        s.Updated.Clear();
        var upd = await Run(s, "update", "cnt", new JsonObject { ["display_name"] = "New", ["description"] = "newer", ["option_value_prefix"] = 20000 });
        Assert.AreEqual("updated", Status(upd));
        var e = s.Updated.Single();
        Assert.AreEqual("New", e["friendlyname"]);
        Assert.AreEqual(20000, e["customizationoptionvalueprefix"]);
    }

    [TestMethod]
    public async Task Delete_Branches_AndUndoRoundTrip()
    {
        using var s = Seed();
        Assert.IsTrue((await Run(s, "delete", null)).IsError == true);
        Assert.IsTrue((await Run(s, "delete", "nope")).IsError == true);
        StringAssert.Contains(Text(await Run(s, "delete", "MicrosoftCorporation")), "protected");
        StringAssert.Contains(Text(await Run(s, "delete", "DefaultPublisherorg")), "protected");

        s.List("solution").Add(new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "Dep", ["friendlyname"] = "Dep", ["version"] = "1.0.0.0", ["publisherid"] = new EntityReference("publisher", _pubId) });
        var dep = await Run(s, "delete", "cnt");
        StringAssert.Contains(Text(dep), "still reference it");
        s.List("solution").Clear();

        var dry = await Run(s, "delete", "cnt", dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        s.IsAdmin = false;
        Assert.IsTrue((await Run(s, "delete", "cnt")).IsError == true);
        s.IsAdmin = true;

        var declined = await Run(s, "delete", "cnt", ask: Accept(("confirmDeletePublisher", false)), bypass: false);
        Assert.AreEqual(0, s.Deleted.Count);
        Assert.IsFalse(declined.IsError == true, Text(declined));

        var ok = await Run(s, "delete", "cnt");
        Assert.AreEqual("deleted", Status(ok));
        var backup = Struct(ok).GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backup));

        // Undo of the freshly written backup.
        var undoDry = await Run(s, "undo", null, new JsonObject { ["backup_path"] = backup }, dryRun: true);
        Assert.AreEqual("not_executed", Status(undoDry));

        s.IsAdmin = false;
        Assert.IsTrue((await Run(s, "undo", null, new JsonObject { ["backup_path"] = backup })).IsError == true);
        s.IsAdmin = true;

        var undo = await Run(s, "undo", null, new JsonObject { ["backup_path"] = backup });
        Assert.IsFalse(undo.IsError == true, Text(undo));
        Assert.AreEqual("undone", Status(undo));
        Assert.IsTrue(s.Created.Any(c => c.LogicalName == "publisher" && (string)c["customizationprefix"] == "cnt"));
    }

    [TestMethod]
    public async Task Undo_ErrorBranches()
    {
        using var s = Seed();
        StringAssert.Contains(Text(await Run(s, "undo", null)), "backup_path is required");
        Assert.IsTrue((await Run(s, "undo", null, new JsonObject { ["backup_path"] = Path.Combine(_dir, "nope.publisher.json") })).IsError == true);

        var noPub = Path.Combine(_dir, "nopub.publisher.json");
        File.WriteAllText(noPub, TestBackupEnvelopeHelper.Wrap("publisher", new { other = 1 }, action: "delete", tool: "manage_admin", environmentHost: BoostConnInfo.Host));
        StringAssert.Contains(Text(await Run(s, "undo", null, new JsonObject { ["backup_path"] = noPub })), "missing 'publisher'");

        var noPrefix = Path.Combine(_dir, "noprefix.publisher.json");
        File.WriteAllText(noPrefix, TestBackupEnvelopeHelper.Wrap("publisher", new { publisher = new { publisherId = Guid.NewGuid(), uniqueName = "x" } }, action: "delete", tool: "manage_admin", environmentHost: BoostConnInfo.Host));
        StringAssert.Contains(Text(await Run(s, "undo", null, new JsonObject { ["backup_path"] = noPrefix })), "missing required");

        var withDesc = Path.Combine(_dir, "desc.publisher.json");
        File.WriteAllText(withDesc, TestBackupEnvelopeHelper.Wrap("publisher", new { publisher = new { publisherId = Guid.NewGuid(), uniqueName = "x", prefix = "xx", description = "dd" } }, action: "delete", tool: "manage_admin", environmentHost: BoostConnInfo.Host));
        var ok = await Run(s, "undo", null, new JsonObject { ["backup_path"] = withDesc });
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.AreEqual("dd", s.Created.Single()["description"]);
        Assert.AreEqual(10000, s.Created.Single()["customizationoptionvalueprefix"]);
    }
}
