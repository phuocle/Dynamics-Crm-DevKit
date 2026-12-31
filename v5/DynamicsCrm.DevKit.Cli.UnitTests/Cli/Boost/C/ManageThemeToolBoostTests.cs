#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Theme;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A.BoostStore;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.C;

[TestClass]
[DoNotParallelize]
public sealed class ManageThemeToolBoostTests
{
    private string _dir = "";
    private readonly Guid _defId = Guid.NewGuid();
    private readonly Guid _customId = Guid.NewGuid();
    private readonly Guid _sysId = Guid.NewGuid();

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_boostC_theme_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private BoostStore Seed()
    {
        var s = new BoostStore();
        s.List("theme").AddRange(new[]
        {
            new Entity("theme", _defId) { ["name"] = "Default", ["isdefaulttheme"] = true, ["type"] = true, ["maincolor"] = "#112233", ["navbarbackgroundcolor"] = "#445566", ["logoid"] = new EntityReference("webresource", Guid.NewGuid()), ["logotooltip"] = "tip" },
            new Entity("theme", _customId) { ["name"] = "Custom", ["isdefaulttheme"] = false, ["type"] = true, ["maincolor"] = "#AABBCC", ["logotooltip"] = "t" },
            new Entity("theme", _sysId) { ["name"] = "System", ["isdefaulttheme"] = false, ["type"] = false },
        });
        var overrideDefId = Guid.NewGuid();
        var customDefId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        s.List("settingdefinition").AddRange(new[]
        {
            new Entity("settingdefinition", overrideDefId) { ["uniquename"] = "OverrideAppHeaderColor", ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(0) },
            new Entity("settingdefinition", customDefId) { ["uniquename"] = "CustomThemeDefinition", ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(0) },
        });
        s.List("appmodule").Add(new Entity("appmodule", appId) { ["uniquename"] = "myapp", ["name"] = "My App" });
        s.ExecuteOverride = req =>
        {
            if (req.RequestName == "SaveSettingValue")
            {
                var defName = (string)req["SettingName"];
                var defId = defName == "CustomThemeDefinition" ? customDefId : overrideDefId;
                var val = (string)req["Value"];
                if (req.Parameters.ContainsKey("AppUniqueName"))
                {
                    s.List("appsetting").RemoveAll(e => e.GetAttributeValue<EntityReference>("settingdefinitionid")?.Id == defId);
                    s.List("appsetting").Add(new Entity("appsetting", Guid.NewGuid())
                    {
                        ["parentappmoduleid"] = new EntityReference("appmodule", appId),
                        ["settingdefinitionid"] = new EntityReference("settingdefinition", defId),
                        ["value"] = val
                    });
                }
                else
                {
                    s.List("organizationsetting").RemoveAll(e => e.GetAttributeValue<EntityReference>("settingdefinitionid")?.Id == defId);
                    s.List("organizationsetting").Add(new Entity("organizationsetting", Guid.NewGuid())
                    {
                        ["settingdefinitionid"] = new EntityReference("settingdefinition", defId),
                        ["value"] = val
                    });
                }
                return new OrganizationResponse();
            }
            return null;
        };
        return s;
    }

    private Task<CallToolResult> Run(BoostStore s, string action, string? id = null, string? name = null, string? solution = null,
        JsonObject? payload = null, bool dryRun = false, bool bypass = true,
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ask = null) =>
        ManageThemeTool.RunAsync(s.Bundle(dryRun, bypass), action, id, name, solution, P(payload), ask, CancellationToken.None,
            () => Task.FromResult(_dir));

    [TestMethod]
    [DataRow("myapp", true)]
    [DataRow("myapp", false)]
    [DataRow(null, true)]
    [DataRow(null, false)]
    public async Task ApplyModern_RouterHonorsScopeAndPublish(string? app, bool publish)
    {
        using var store = Seed();
        var tool = new DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageUiTool(DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure.DraftFixture.Resolver(store.Bundle()));
        var payload = new JsonObject
        {
            ["webresource_name"] = "cnt_theme",
            ["colors"] = new JsonObject { ["background"] = "#112233" },
            ["publish"] = publish
        };
        if (app != null) payload["app_unique_name"] = app;
        var result = await tool.InvokeAsync(resource: "theme", action: "apply_modern", payload: payload);
        Assert.IsFalse(result.IsError == true, Text(result));
        var data = Struct(result);
        Assert.AreEqual("applied", Status(result));
        Assert.AreEqual(publish, data.GetProperty("published").GetBoolean());
        Assert.AreEqual(publish, data.GetProperty("webResourcePublished").GetBoolean());
        Assert.AreEqual(app == null ? "environment" : "app", data.GetProperty("settingScope").GetString());
        Assert.AreEqual("SaveSettingValue", data.GetProperty("persistenceMethod").GetString());
        Assert.AreEqual(publish ? (app == null ? 1 : 2) : 0, store.Executed.Count(r => r.RequestName.StartsWith("Publish")));
        Assert.AreEqual(1, store.Executed.Count(r => r.RequestName == "SaveSettingValue"));
        Assert.AreEqual(1, store.Created.Count);
    }

    [TestMethod]
    [DataRow("publish")]
    [DataRow("create_classic")]
    [DataRow("get_modern")]
    public async Task OtherThemeActions_RejectPublishFlag(string action)
    {
        using var store = Seed();
        var tool = new DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageUiTool(DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure.DraftFixture.Resolver(store.Bundle()));
        var result = await tool.InvokeAsync(resource: "theme", action: action, payload: new JsonObject { ["publish"] = false });
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Unknown option/payload key");
        Assert.AreEqual(0, store.Executed.Count);
    }

    [TestMethod]
    public async Task List_Detail_Invalid()
    {
        using var s = Seed();
        Assert.AreEqual(3, Struct(await Run(s, "")).GetProperty("totalCount").GetInt32());
        Assert.AreEqual(3, Struct(await Run(s, "list", name: "x")).GetProperty("totalCount").GetInt32());
        StringAssert.Contains(Text(await Run(s, "bogus")), "Invalid theme action");

        var d = await Run(s, "detail", name: "Default");
        Assert.AreEqual("#112233", Struct(d).GetProperty("colors").GetProperty("main_color").GetString());
        Assert.AreNotEqual(true, (await Run(s, "detail", id: _customId.ToString())).IsError);
        Assert.AreEqual(true, (await Run(s, "detail", name: "Nope")).IsError);
        Assert.AreEqual(true, (await Run(s, "detail")).IsError);
        Assert.AreEqual(true, (await Run(s, "detail", id: "not-guid")).IsError);
    }

    [TestMethod]
    public async Task ApplyModern_Paths()
    {
        using var s = Seed();
        Assert.AreEqual(true, (await Run(s, "apply_modern")).IsError);
        Assert.AreEqual(true, (await Run(s, "apply_modern", payload: new JsonObject { ["webresource_name"] = "cnt_x" })).IsError);
        Assert.AreEqual(true, (await Run(s, "apply_modern", payload: new JsonObject { ["webresource_name"] = "cnt_x", ["colors"] = new JsonObject { ["background"] = "red" } })).IsError);
        Assert.AreEqual(true, (await Run(s, "apply_modern", payload: new JsonObject { ["webresource_name"] = "cnt_x", ["colors"] = new JsonObject { ["base_palette_color"] = "red" } })).IsError);
        Assert.AreEqual(true, (await Run(s, "apply_modern", payload: new JsonObject { ["webresource_name"] = "cnt_x", ["colors"] = new JsonObject { ["not_a_theme_color"] = "#112233" } })).IsError);

        var dry = await Run(s, "apply_modern", payload: new JsonObject { ["webresource_name"] = "cnt_x", ["colors"] = new JsonObject { ["background"] = "#112233" }, ["app_unique_name"] = "app" }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        var created = await Run(s, "apply_modern", payload: new JsonObject { ["webresource_name"] = "cnt_x", ["colors"] = new JsonObject { ["background"] = "#112233", ["foreground"] = "#FFFFFF" } });
        Assert.AreEqual("applied", Status(created));
        Assert.IsTrue(s.Created.Any(e => e.LogicalName == "webresource"));

        s.List("webresource").Add(new Entity("webresource", Guid.NewGuid()) { ["name"] = "cnt_y" });
        var full = await Run(s, "apply_modern", payload: new JsonObject
        {
            ["webresource_name"] = "cnt_y", ["colors"] = new JsonObject { ["base_palette_color"] = "#112233", ["background_hover"] = "#000000" }, ["font"] = "Segoe", ["app_unique_name"] = "myapp"
        });
        Assert.AreEqual("applied", Status(full));
        Assert.IsTrue(s.Updated.Any(e => e.LogicalName == "webresource"));

        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "apply_modern", payload: new JsonObject { ["webresource_name"] = "cnt_x", ["font"] = "F" })).IsError);
    }

    [TestMethod]
    public void ReadColorMap_RejectsNonObjectAndNonStringValuesAndSkipsNulls()
    {
        var method = typeof(ManageThemeTool).GetMethod("ReadColorMap", BindingFlags.NonPublic | BindingFlags.Static)!;
        object?[] args = [P(new JsonObject { ["colors"] = "bad" }), null];
        var invalidObject = (System.Collections.Generic.Dictionary<string, string>)method.Invoke(null, args)!;
        Assert.HasCount(0, invalidObject);
        StringAssert.Contains((string)args[1]!, "must be a JSON object");

        args = [P(new JsonObject { ["colors"] = new JsonObject { ["background"] = 1 } }), null];
        method.Invoke(null, args);
        StringAssert.Contains((string)args[1]!, "must be a #RRGGBB hex string");

        args = [P(new JsonObject { ["colors"] = new JsonObject { ["background"] = "  #112233  ", ["foreground"] = null } }), null];
        var map = (System.Collections.Generic.Dictionary<string, string>)method.Invoke(null, args)!;
        Assert.AreEqual("#112233", map["background"]);
        Assert.IsFalse(map.ContainsKey("foreground"));
        Assert.IsNull(args[1]);
    }

    [TestMethod]
    public async Task Clone_Paths()
    {
        using var s = Seed();
        Assert.AreEqual(true, (await Run(s, "clone")).IsError);
        Assert.AreEqual(true, (await Run(s, "clone", name: "Nope", payload: new JsonObject { ["new_name"] = "N" })).IsError);
        Assert.AreEqual("not_executed", Status(await Run(s, "clone", payload: new JsonObject { ["new_name"] = "N" }, dryRun: true)));

        var fromDefault = await Run(s, "clone", payload: new JsonObject { ["new_name"] = "N1" });
        Assert.AreEqual("created", Status(fromDefault));
        var created = s.Created.Last();
        Assert.AreEqual("#112233", created.GetAttributeValue<string>("maincolor"));
        Assert.IsNotNull(created.GetAttributeValue<EntityReference>("logoid"));

        Assert.AreEqual("created", Status(await Run(s, "clone", name: "Custom", payload: new JsonObject { ["new_name"] = "N2" })));

        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "clone", payload: new JsonObject { ["new_name"] = "N3" })).IsError);

        using var empty = new BoostStore();
        StringAssert.Contains(Text(await Run(empty, "clone", payload: new JsonObject { ["new_name"] = "N" })), "not found");
    }

    [TestMethod]
    public async Task Update_Paths()
    {
        using var s = Seed();
        Assert.AreEqual(true, (await Run(s, "update", name: "Nope")).IsError);
        StringAssert.Contains(Text(await Run(s, "update", name: "Default", payload: new JsonObject { ["new_name"] = "Z" })), "default theme");
        StringAssert.Contains(Text(await Run(s, "update", name: "Custom")), "No updatable");
        Assert.AreEqual(true, (await Run(s, "update", name: "Custom", payload: new JsonObject { ["colors"] = new JsonObject { ["main_color"] = "bad" } })).IsError);
        Assert.AreEqual(true, (await Run(s, "update", name: "Custom", payload: new JsonObject { ["colors"] = new JsonObject { ["not_a_theme_color"] = "#112233" } })).IsError);
        StringAssert.Contains(Text(await Run(s, "update", name: "Custom", payload: new JsonObject { ["logo_webresource"] = "missing_logo" })), "not found");

        var logoId = Guid.NewGuid();
        s.List("webresource").Add(new Entity("webresource", logoId) { ["name"] = "logo_wr" });

        var dry = await Run(s, "update", name: "Custom", payload: new JsonObject { ["colors"] = new JsonObject { ["main_color"] = "#123456" } }, dryRun: true);
        Assert.AreEqual("not_executed", Status(dry));

        var ok = await Run(s, "update", id: _customId.ToString(), payload: new JsonObject
        {
            ["new_name"] = "Renamed", ["colors"] = new JsonObject { ["main_color"] = "#123456", ["accent_color"] = "#654321" }, ["logo_webresource"] = "logo_wr", ["logo_tooltip"] = "tt"
        });
        Assert.AreEqual("updated", Status(ok));
        Assert.AreEqual(1, s.Updated.Count);

        var byGuid = await Run(s, "update", name: "Custom", payload: new JsonObject { ["logo_webresource"] = logoId.ToString() });
        Assert.AreEqual("updated", Status(byGuid));

        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "update", name: "Custom", payload: new JsonObject { ["colors"] = new JsonObject { ["main_color"] = "#123456" } })).IsError);
    }

    [TestMethod]
    public async Task Publish_Paths()
    {
        using var s = Seed();
        Assert.AreEqual(true, (await Run(s, "publish", name: "Nope")).IsError);
        Assert.AreEqual("not_executed", Status(await Run(s, "publish", name: "Custom", dryRun: true)));
        Assert.AreEqual("published", Status(await Run(s, "publish", name: "Custom")));
        Assert.IsTrue(s.Executed.Any(r => r.RequestName == "PublishTheme"));
        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "publish", name: "Custom")).IsError);
    }

    [TestMethod]
    public async Task Delete_And_Undo_RoundTrip()
    {
        using var s = Seed();
        Assert.AreEqual(true, (await Run(s, "delete", name: "Nope")).IsError);
        StringAssert.Contains(Text(await Run(s, "delete", name: "Default")), "cannot be deleted");
        StringAssert.Contains(Text(await Run(s, "delete", name: "System")), "cannot be deleted");
        Assert.AreEqual("not_executed", Status(await Run(s, "delete", name: "Custom", dryRun: true)));

        var unavailable = await Run(s, "delete", name: "Custom", bypass: false, ask: null);
        Assert.AreEqual("confirmation_unavailable", Status(unavailable));

        var declined = await Run(s, "delete", name: "Custom", bypass: false, ask: Decline());
        Assert.AreNotEqual("deleted", Status(declined));

        var del = await Run(s, "delete", name: "Custom");
        Assert.AreEqual("deleted", Status(del));
        var backup = Struct(del).GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backup));
        Assert.AreEqual(1, s.Deleted.Count);

        Assert.AreEqual(true, (await Run(s, "undo")).IsError);
        Assert.AreEqual(true, (await Run(s, "undo", payload: new JsonObject { ["backup_path"] = Path.Combine(_dir, "missing.theme.json") })).IsError);

        Assert.AreEqual("not_executed", Status(await Run(s, "undo", payload: new JsonObject { ["backup_path"] = backup }, dryRun: true)));

        var undo = await Run(s, "undo", payload: new JsonObject { ["backup_path"] = backup });
        Assert.AreEqual("undone", Status(undo));
        Assert.IsTrue(s.Created.Any(e => e.LogicalName == "theme"));

        s.IsAdmin = false;
        Assert.AreEqual(true, (await Run(s, "undo", payload: new JsonObject { ["backup_path"] = backup })).IsError);
        Assert.AreEqual(true, (await Run(s, "delete", name: "Custom")).IsError);
    }
}
