#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Theme;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.C;

[TestClass]
[DoNotParallelize]
public sealed class ManageThemeToolBoostTests_Step11
{
    private string _dir = "";
    private readonly Guid _defaultThemeId = Guid.NewGuid();
    private readonly Guid _overrideDefId = Guid.NewGuid();
    private readonly Guid _customDefId = Guid.NewGuid();
    private readonly Guid _appA1Id = Guid.NewGuid();
    private readonly Guid _appA2Id = Guid.NewGuid();
    private readonly Guid _sharedXmlId = Guid.NewGuid();
    private readonly Guid _svgLogoId = Guid.NewGuid();
    private readonly Guid _pngLogoId = Guid.NewGuid();
    private readonly Guid _xmlWrId = Guid.NewGuid();

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_boostC_theme_s11_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private BoostStore Seed(bool withPublicDeleteSettingValueContract = false)
    {
        var s = new BoostStore();

        // Persist created themes into store so readback verification succeeds.
        s.Fake.OnCreate = e =>
        {
            if (e.Id == Guid.Empty) e.Id = Guid.NewGuid();
            s.Created.Add(e);
            s.List(e.LogicalName).Add(e);
            return e.Id;
        };

        s.List("theme").Add(new Entity("theme", _defaultThemeId)
        {
            ["name"] = "CRM Default Theme",
            ["isdefaulttheme"] = true,
            ["type"] = false,
            ["maincolor"] = "#002050",
            ["navbarbackgroundcolor"] = "#002050"
        });

        s.List("webresource").AddRange(new[]
        {
            new Entity("webresource", _svgLogoId) { ["name"] = "new_logo_svg", ["webresourcetype"] = new OptionSetValue(11) },
            new Entity("webresource", _pngLogoId) { ["name"] = "new_logo_png", ["webresourcetype"] = new OptionSetValue(5) },
            new Entity("webresource", _xmlWrId) { ["name"] = "new_not_an_image", ["webresourcetype"] = new OptionSetValue(4) },
            new Entity("webresource", _sharedXmlId) { ["name"] = "cnt_shared_modern_theme", ["webresourcetype"] = new OptionSetValue(4) },
            new Entity("webresource", Guid.NewGuid()) { ["name"] = "cnt_env_modern_theme", ["webresourcetype"] = new OptionSetValue(4) }
        });

        s.List("settingdefinition").AddRange(new[]
        {
            new Entity("settingdefinition", _overrideDefId)
            {
                ["uniquename"] = "OverrideAppHeaderColor",
                ["displayname"] = "Override App Header Color",
                ["isoverridable"] = true,
                ["overridablelevel"] = new OptionSetValue(0)
            },
            new Entity("settingdefinition", _customDefId)
            {
                ["uniquename"] = "CustomThemeDefinition",
                ["displayname"] = "Custom Theme Definition",
                ["isoverridable"] = true,
                ["overridablelevel"] = new OptionSetValue(0)
            }
        });

        s.List("organizationsetting").Add(new Entity("organizationsetting", Guid.NewGuid())
        {
            ["settingdefinitionid"] = new EntityReference("settingdefinition", _customDefId),
            ["value"] = "cnt_env_modern_theme"
        });

        s.List("appmodule").AddRange(new[]
        {
            new Entity("appmodule", _appA1Id) { ["uniquename"] = "app_a1", ["name"] = "App A1" },
            new Entity("appmodule", _appA2Id) { ["uniquename"] = "app_a2", ["name"] = "App A2" }
        });

        // Both App A1 and App A2 share the same modern theme XML web resource.
        s.List("appsetting").AddRange(new[]
        {
            new Entity("appsetting", Guid.NewGuid())
            {
                ["parentappmoduleid"] = new EntityReference("appmodule", _appA1Id),
                ["settingdefinitionid"] = new EntityReference("settingdefinition", _customDefId),
                ["value"] = "cnt_shared_modern_theme",
                ["ismanaged"] = false
            },
            new Entity("appsetting", Guid.NewGuid())
            {
                ["parentappmoduleid"] = new EntityReference("appmodule", _appA2Id),
                ["settingdefinitionid"] = new EntityReference("settingdefinition", _customDefId),
                ["value"] = "cnt_shared_modern_theme",
                ["ismanaged"] = false
            }
        });

        if (withPublicDeleteSettingValueContract)
        {
            s.List("sdkmessage").Add(new Entity("sdkmessage", Guid.NewGuid())
            {
                ["name"] = "DeleteSettingValue",
                ["isprivate"] = false
            });

            s.ExecuteOverride = req =>
            {
                if (req.RequestName == "DeleteSettingValue")
                {
                    var settingName = (string)req["SettingName"];
                    var appUniqueName = (string)req["AppUniqueName"];
                    var defId = settingName == "CustomThemeDefinition" ? _customDefId : _overrideDefId;
                    var appId = appUniqueName == "app_a1" ? _appA1Id : _appA2Id;
                    s.List("appsetting").RemoveAll(e =>
                        e.GetAttributeValue<EntityReference>("settingdefinitionid")?.Id == defId &&
                        e.GetAttributeValue<EntityReference>("parentappmoduleid")?.Id == appId);
                    return new OrganizationResponse();
                }
                return null;
            };
        }

        return s;
    }

    private Task<CallToolResult> Run(
        BoostStore s,
        string action,
        string? id = null,
        string? name = null,
        JsonObject? payload = null,
        bool dryRun = false,
        bool bypass = true,
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ask = null) =>
        ManageThemeTool.RunAsync(s.Bundle(dryRun, bypass), action, id, name, null, P(payload), ask, CancellationToken.None,
            () => Task.FromResult(_dir));

    private static void AssertZeroWrites(BoostStore s)
    {
        Assert.AreEqual(0, s.Created.Count, "Expected 0 creates.");
        Assert.AreEqual(0, s.Updated.Count, "Expected 0 updates.");
        Assert.AreEqual(0, s.Deleted.Count, "Expected 0 deletes.");
        Assert.AreEqual(0, s.Executed.Count, "Expected 0 executed requests.");
    }

    // ═════════════════════════════════════════════════════════════════════════
    // L320.1: create_classic
    // ═════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task ResetModern_Deferred_VerifiesOnlyRequestedAppWithoutPublishing()
    {
        using var store = Seed(withPublicDeleteSettingValueContract: true);
        var tool = new DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageUiTool(DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure.DraftFixture.Resolver(store.Bundle()));
        var result = await tool.InvokeAsync(resource: "theme", action: "reset_modern",
            payload: new JsonObject { ["app_unique_name"] = "app_a1", ["publish"] = false });
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("reset", Status(result));
        Assert.IsFalse(Struct(result).GetProperty("published").GetBoolean());
        Assert.IsTrue(Struct(result).GetProperty("pendingPublish").GetBoolean());
        Assert.AreEqual(1, store.Executed.Count(r => r.RequestName == "DeleteSettingValue"));
        Assert.IsFalse(store.Executed.Any(r => r.RequestName.StartsWith("Publish")));
        Assert.AreEqual(1, store.List("appsetting").Count);
    }

    [TestMethod]
    public async Task CreateClassic_FromScratch_ValidColorsAndSvgLogo_UnpublishedAndDefaultUnchanged()
    {
        using var s = Seed();
        var payload = new JsonObject
        {
            ["navbarbackgroundcolor"] = "#102030",
            ["navbarshelfcolor"] = "#112233",
            ["headercolor"] = "#223344",
            ["globallinkcolor"] = "#334455",
            ["selectedlinkeffect"] = "#445566",
            ["hoverlinkeffect"] = "#556677",
            ["processcontrolcolor"] = "#667788",
            ["defaultentitycolor"] = "#778899",
            ["defaultcustomentitycolor"] = "#8899AA",
            ["controlshade"] = "#99AABB",
            ["controlborder"] = "#AABBCC",
            ["backgroundcolor"] = "#BBCCDD",
            ["accentcolor"] = "#CCDDEE",
            ["maincolor"] = "#DDEEFF",
            ["pageheaderbackgroundcolor"] = "#010203",
            ["panelheaderbackgroundcolor"] = "#040506",
            ["logo_webresource"] = "new_logo_svg",
            ["logo_tooltip"] = "Brand Logo"
        };

        var res = await Run(s, "create_classic", name: "Brand Classic", payload: payload);
        Assert.AreNotEqual(true, res.IsError, Text(res));
        Assert.AreEqual("created", Status(res));

        var st = Struct(res);
        var createdId = st.GetProperty("themeId").GetGuid();
        Assert.AreNotEqual(Guid.Empty, createdId);
        Assert.AreNotEqual(_defaultThemeId, createdId);
        Assert.IsFalse(st.GetProperty("isDefaultTheme").GetBoolean());
        Assert.IsFalse(st.GetProperty("isPublished").GetBoolean());
        Assert.IsTrue(st.GetProperty("readbackVerified").GetBoolean());
        Assert.IsTrue(st.GetProperty("defaultThemeUnchanged").GetBoolean());
        Assert.AreEqual(_defaultThemeId, st.GetProperty("defaultThemeBefore").GetProperty("themeId").GetGuid());
        Assert.AreEqual(_defaultThemeId, st.GetProperty("defaultThemeAfter").GetProperty("themeId").GetGuid());
        Assert.AreEqual(_svgLogoId, st.GetProperty("logoId").GetGuid());
        Assert.AreEqual("SVG", st.GetProperty("logoWebResourceType").GetString());
        Assert.AreEqual("Brand Logo", st.GetProperty("logoToolTip").GetString());

        Assert.AreEqual(1, s.Created.Count);
        var createdEntity = s.Created.Single();
        Assert.AreEqual("theme", createdEntity.LogicalName);
        Assert.AreEqual("Brand Classic", createdEntity.GetAttributeValue<string>("name"));
        Assert.AreEqual(false, createdEntity.GetAttributeValue<bool>("isdefaulttheme"));
        Assert.AreEqual(true, createdEntity.GetAttributeValue<bool>("type"));
        Assert.AreEqual("#102030", createdEntity.GetAttributeValue<string>("navbarbackgroundcolor"));
        Assert.AreEqual("#040506", createdEntity.GetAttributeValue<string>("panelheaderbackgroundcolor"));
        Assert.AreEqual(_svgLogoId, createdEntity.GetAttributeValue<EntityReference>("logoid").Id);
        Assert.AreEqual(0, s.Executed.Count, "PublishTheme must NOT be called during create_classic.");
    }

    [TestMethod]
    public async Task CreateClassic_SupportsColorsObjectAndLogoId()
    {
        using var s = Seed();
        var payload = new JsonObject
        {
            ["colors"] = new JsonObject
            {
                ["main_color"] = "#123456",
                ["accentcolor"] = "#654321"
            },
            ["logo_id"] = _pngLogoId.ToString("D")
        };

        var res = await Run(s, "create_classic", name: "Colors Object Theme", payload: payload);
        Assert.AreNotEqual(true, res.IsError, Text(res));
        Assert.AreEqual("created", Status(res));
        Assert.AreEqual("PNG", Struct(res).GetProperty("logoWebResourceType").GetString());
        Assert.AreEqual("#123456", s.Created.Single().GetAttributeValue<string>("maincolor"));
        Assert.AreEqual("#654321", s.Created.Single().GetAttributeValue<string>("accentcolor"));
    }

    [TestMethod]
    public async Task CreateClassic_DryRun_ZeroWrites()
    {
        using var s = Seed();
        var res = await Run(s, "create_classic", name: "Dry Theme",
            payload: new JsonObject { ["maincolor"] = "#112233", ["logo_webresource"] = "new_logo_svg" },
            dryRun: true);

        Assert.AreNotEqual(true, res.IsError);
        Assert.AreEqual("not_executed", Status(res));
        Assert.AreEqual(0, Struct(res).GetProperty("writesPerformed").GetInt32());
        Assert.AreEqual(_defaultThemeId, Struct(res).GetProperty("defaultThemeBefore").GetProperty("themeId").GetGuid());
        AssertZeroWrites(s);
    }

    [TestMethod]
    public async Task CreateClassic_ValidationErrors_ZeroWrites()
    {
        using var s = Seed();

        // Missing name
        Assert.AreEqual(true, (await Run(s, "create_classic", payload: new JsonObject { ["maincolor"] = "#112233" })).IsError);

        // Passing an existing id is rejected (never copies ID)
        Assert.AreEqual(true, (await Run(s, "create_classic", id: _defaultThemeId.ToString("D"), name: "Bad")).IsError);

        // Attempting to set is_default_theme = true is rejected
        Assert.AreEqual(true, (await Run(s, "create_classic", name: "Bad", payload: new JsonObject { ["is_default_theme"] = true })).IsError);

        // Invalid hex color (direct key)
        var badHexDirect = await Run(s, "create_classic", name: "BadHex", payload: new JsonObject { ["navbarbackgroundcolor"] = "blue" });
        Assert.AreEqual(true, badHexDirect.IsError);

        // Invalid hex color (3-digit hex in colors map)
        var badHexShort = await Run(s, "create_classic", name: "BadHex2", payload: new JsonObject { ["colors"] = new JsonObject { ["main_color"] = "#FFF" } });
        Assert.AreEqual(true, badHexShort.IsError);

        // Unknown color key
        var unknownColor = await Run(s, "create_classic", name: "BadKey", payload: new JsonObject { ["colors"] = new JsonObject { ["bogus_color"] = "#112233" } });
        Assert.AreEqual(true, unknownColor.IsError);

        // Missing logo web resource
        var missingLogo = await Run(s, "create_classic", name: "MissingLogo", payload: new JsonObject { ["logo_webresource"] = "does_not_exist" });
        Assert.AreEqual(true, missingLogo.IsError);
        StringAssert.Contains(Text(missingLogo), "not found");

        // Wrong-type logo web resource (XML type=4 is NOT an image/SVG)
        var wrongTypeLogo = await Run(s, "create_classic", name: "WrongLogo", payload: new JsonObject { ["logo_webresource"] = "new_not_an_image" });
        Assert.AreEqual(true, wrongTypeLogo.IsError);
        StringAssert.Contains(Text(wrongTypeLogo), "unsupported webresourcetype=4");

        // Invalid logo_id GUID
        var badLogoGuid = await Run(s, "create_classic", name: "BadGuid", payload: new JsonObject { ["logo_id"] = "not-a-guid" });
        Assert.AreEqual(true, badLogoGuid.IsError);

        // Non-admin blocked
        s.IsAdmin = false;
        var nonAdmin = await Run(s, "create_classic", name: "NoAdmin", payload: new JsonObject { ["maincolor"] = "#112233" });
        Assert.AreEqual(true, nonAdmin.IsError);

        AssertZeroWrites(s);
    }

    // ═════════════════════════════════════════════════════════════════════════
    // L320.2: get_modern (read-only, 0 writes)
    // ═════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task GetModern_AppOverride_And_EnvironmentScope_ZeroWrites()
    {
        using var s = Seed();

        // App A1 has app-level override over environment-level setting
        var appRes = await Run(s, "get_modern", payload: new JsonObject { ["app_unique_name"] = "app_a1" });
        Assert.AreNotEqual(true, appRes.IsError, Text(appRes));
        var st = Struct(appRes);
        Assert.AreEqual("ok", st.GetProperty("status").GetString());
        Assert.AreEqual("app", st.GetProperty("scope").GetString());
        Assert.IsTrue(st.GetProperty("hasAppOverride").GetBoolean());
        var eff = st.GetProperty("effectiveTheme");
        Assert.AreEqual("CustomThemeDefinition", eff.GetProperty("settingName").GetString());
        Assert.AreEqual("cnt_shared_modern_theme", eff.GetProperty("webResourceName").GetString());
        Assert.AreEqual("app", eff.GetProperty("source").GetString());
        Assert.AreEqual("cnt_env_modern_theme", eff.GetProperty("inheritedValue").GetString());
        Assert.AreEqual("environment", eff.GetProperty("inheritedSource").GetString());
        Assert.IsTrue(eff.GetProperty("webResourceExists").GetBoolean());

        // Environment-wide read (no app_unique_name)
        var orgRes = await Run(s, "get_modern");
        Assert.AreNotEqual(true, orgRes.IsError, Text(orgRes));
        var orgSt = Struct(orgRes);
        Assert.AreEqual("environment", orgSt.GetProperty("scope").GetString());
        Assert.IsFalse(orgSt.GetProperty("hasAppOverride").GetBoolean());
        Assert.AreEqual("cnt_env_modern_theme", orgSt.GetProperty("effectiveTheme").GetProperty("webResourceName").GetString());

        // Invalid setting_name and missing app
        Assert.AreEqual(true, (await Run(s, "get_modern", payload: new JsonObject { ["setting_name"] = "BogusSetting" })).IsError);
        Assert.AreEqual(true, (await Run(s, "get_modern", payload: new JsonObject { ["app_unique_name"] = "missing_app" })).IsError);

        AssertZeroWrites(s);
    }

    // ═════════════════════════════════════════════════════════════════════════
    // L320.2: reset_modern — DEVKITV4 limit & idempotency & A1/A2 isolation
    // ═════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task ResetModern_WithoutDeleteSettingValueContract_BlocksWithZeroWrites()
    {
        using var s = Seed(withPublicDeleteSettingValueContract: false);

        // Dry-run previews the contract block with 0 writes
        var dry = await Run(s, "reset_modern", payload: new JsonObject { ["app_unique_name"] = "app_a1" }, dryRun: true);
        Assert.AreNotEqual(true, dry.IsError);
        Assert.AreEqual("not_executed", Status(dry));
        Assert.IsFalse(Struct(dry).GetProperty("contractSupported").GetBoolean());
        AssertZeroWrites(s);

        // Live call fails closed with status="unsupported" and 0 writes (no private table delete, no empty-string SaveSettingValue)
        var blocked = await Run(s, "reset_modern", payload: new JsonObject { ["app_unique_name"] = "app_a1" });
        var st = Struct(blocked);
        Assert.AreEqual("unsupported", st.GetProperty("status").GetString());
        Assert.IsFalse(st.GetProperty("contractSupported").GetBoolean());
        Assert.AreEqual(0, st.GetProperty("writesPerformed").GetInt32());
        Assert.IsTrue(st.GetProperty("environmentSettingsUntouched").GetBoolean());
        Assert.IsTrue(st.GetProperty("settingDefinitionsUntouched").GetBoolean());
        Assert.IsTrue(st.GetProperty("sharedWebResourcesUntouched").GetBoolean());
        AssertZeroWrites(s);

        // Private DeleteSettingValue message is also blocked with 0 writes
        s.List("sdkmessage").Add(new Entity("sdkmessage", Guid.NewGuid()) { ["name"] = "DeleteSettingValue", ["isprivate"] = true });
        var privateBlocked = await Run(s, "reset_modern", payload: new JsonObject { ["app_unique_name"] = "app_a1" });
        Assert.AreEqual("unsupported", Struct(privateBlocked).GetProperty("status").GetString());
        AssertZeroWrites(s);
    }

    [TestMethod]
    public async Task ResetModern_WhenNoAppOverride_IsIdempotentNoOpWithZeroWrites()
    {
        using var s = Seed(withPublicDeleteSettingValueContract: false);
        var appA3Id = Guid.NewGuid();
        s.List("appmodule").Add(new Entity("appmodule", appA3Id) { ["uniquename"] = "app_a3", ["name"] = "App A3" });

        // App A3 has no app override -> idempotent already_default with 0 writes (even without DeleteSettingValue)
        var res = await Run(s, "reset_modern", payload: new JsonObject { ["app_unique_name"] = "app_a3" });
        Assert.AreNotEqual(true, res.IsError, Text(res));
        var st = Struct(res);
        Assert.AreEqual("already_default", st.GetProperty("status").GetString());
        Assert.IsTrue(st.GetProperty("unchanged").GetBoolean());
        Assert.IsFalse(st.GetProperty("changed").GetBoolean());
        Assert.AreEqual("cnt_env_modern_theme", st.GetProperty("effectiveTheme").GetProperty("webResourceName").GetString());
        AssertZeroWrites(s);
    }

    [TestMethod]
    public async Task ResetModern_SharedXmlAcrossAppsA1AndA2_ResetsOnlyA1_DoubleResetSafe_AndConfirmationGuards()
    {
        using var s = Seed(withPublicDeleteSettingValueContract: true);

        // Missing app_unique_name rejected (never deletes env settings or definitions)
        Assert.AreEqual(true, (await Run(s, "reset_modern")).IsError);
        AssertZeroWrites(s);

        // Confirmation unavailable -> 0 writes
        var unavail = await Run(s, "reset_modern", payload: new JsonObject { ["app_unique_name"] = "app_a1" }, bypass: false, ask: null);
        Assert.AreEqual("confirmation_unavailable", Status(unavail));
        AssertZeroWrites(s);

        // Confirmation declined -> 0 writes
        var declined = await Run(s, "reset_modern", payload: new JsonObject { ["app_unique_name"] = "app_a1" }, bypass: false, ask: Decline());
        Assert.AreNotEqual("reset", Status(declined));
        AssertZeroWrites(s);

        // First reset of App A1 (confirmed)
        var reset1 = await Run(s, "reset_modern", payload: new JsonObject { ["app_unique_name"] = "app_a1" });
        Assert.AreNotEqual(true, reset1.IsError, Text(reset1));
        var st1 = Struct(reset1);
        Assert.AreEqual("reset", st1.GetProperty("status").GetString());
        Assert.IsTrue(st1.GetProperty("changed").GetBoolean());
        Assert.AreEqual("cnt_env_modern_theme", st1.GetProperty("effectiveTheme").GetProperty("webResourceName").GetString());
        Assert.AreEqual("environment", st1.GetProperty("effectiveTheme").GetProperty("source").GetString());
        Assert.IsTrue(st1.GetProperty("environmentSettingsUntouched").GetBoolean());
        Assert.IsTrue(st1.GetProperty("settingDefinitionsUntouched").GetBoolean());
        Assert.IsTrue(st1.GetProperty("sharedWebResourcesUntouched").GetBoolean());

        // Verify ONLY DeleteSettingValue + PublishXml executed; NEVER SaveSettingValue("") and NEVER Delete on webresource/settingdefinition/organizationsetting
        Assert.IsTrue(s.Executed.Any(r => r.RequestName == "DeleteSettingValue"));
        Assert.IsFalse(s.Executed.Any(r => r.RequestName == "SaveSettingValue"), "Must never fake reset with SaveSettingValue.");
        Assert.AreEqual(0, s.Deleted.Count, "Must never delete webresource, settingdefinition, or organizationsetting.");
        Assert.IsTrue(s.List("webresource").Any(w => w.Id == _sharedXmlId), "Shared XML web resource must remain intact.");
        Assert.AreEqual(2, s.List("settingdefinition").Count, "Setting definitions must remain intact.");
        Assert.AreEqual(1, s.List("organizationsetting").Count, "Environment setting must remain intact.");

        // App A2 sharing the same XML is completely unaffected!
        var a2Read = await Run(s, "get_modern", payload: new JsonObject { ["app_unique_name"] = "app_a2" });
        Assert.AreNotEqual(true, a2Read.IsError);
        Assert.IsTrue(Struct(a2Read).GetProperty("hasAppOverride").GetBoolean());
        Assert.AreEqual("cnt_shared_modern_theme", Struct(a2Read).GetProperty("effectiveTheme").GetProperty("webResourceName").GetString());

        // Second reset of App A1 -> idempotent already_default with 0 additional writes!
        var execCountAfterFirst = s.Executed.Count;
        var reset2 = await Run(s, "reset_modern", payload: new JsonObject { ["app_unique_name"] = "app_a1" });
        Assert.AreNotEqual(true, reset2.IsError, Text(reset2));
        Assert.AreEqual("already_default", Status(reset2));
        Assert.IsTrue(Struct(reset2).GetProperty("unchanged").GetBoolean());
        Assert.AreEqual(execCountAfterFirst, s.Executed.Count, "Second reset must perform 0 additional writes.");
    }
}
