#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageApp;

[TestClass]
public sealed class AppSettingsTests
{
    [TestMethod]
    [DataRow("set_setting", null, false)]
    [DataRow("set_setting", true, false)]
    [DataRow("set_setting", false, false)]
    [DataRow("set_setting", true, true)]
    [DataRow("set_settings", null, false)]
    [DataRow("set_settings", true, false)]
    [DataRow("set_settings", false, false)]
    [DataRow("set_settings", true, true)]
    [DataRow("reset_setting", null, false)]
    [DataRow("reset_setting", true, false)]
    [DataRow("reset_setting", false, false)]
    [DataRow("reset_setting", true, true)]
    public async Task SettingsRouter_ReportsActualPublish(string action, bool? publish, bool fail)
    {
        using var probe = new Probe { FailPublish = fail };
        if (action == "reset_setting") probe.AddOverride("appsetting", probe.Definition.Id, "true");
        var payload = new System.Text.Json.Nodes.JsonObject();
        if (publish.HasValue) payload["publish"] = publish.Value;
        if (action == "set_settings")
            payload["settings"] = new System.Text.Json.Nodes.JsonObject { ["TestSetting"] = true };
        else
        {
            payload["setting_name"] = "TestSetting";
            if (action == "set_setting") payload["value"] = true;
        }
        var server = FakeItEasy.A.Fake<ModelContextProtocol.Server.McpServer>();
        var result = await probe.Router.InvokeAsync(server, resource: "app", action: action, id: probe.App.Id.ToString(), payload: payload);
        var status = action == "reset_setting" ? "reset" : "updated";
        var data = Success(result, fail ? status + "_publish_failed" : status);
        Assert.AreEqual(publish == false ? 0 : 1, probe.Publishes);
        Assert.AreEqual(publish != false && !fail, data.GetProperty("published").GetBoolean());
        Assert.AreEqual(1, probe.Saves.Count + probe.Deletes.Count);
        if (publish == false) StringAssert.Contains(data.GetProperty("summary").GetString()!, "Publish skipped");

        var undoPayload = new System.Text.Json.Nodes.JsonObject { ["backup_path"] = data.GetProperty("backupPath").GetString() };
        if (publish.HasValue) undoPayload["publish"] = publish.Value;
        var undo = await probe.Router.InvokeAsync(resource: "app", action: "undo", payload: undoPayload);
        var restored = Success(undo, fail ? "undone_publish_failed" : "undone");
        Assert.AreEqual(publish == false ? 0 : 2, probe.Publishes);
        Assert.AreEqual(publish != false && !fail, restored.GetProperty("published").GetBoolean());
    }

    [TestMethod]
    [DataRow(0, true, true, true, "app", false)]
    [DataRow(0, true, false, true, "environment", true)]
    [DataRow(1, true, true, true, "environment", true)]
    [DataRow(2, true, false, true, "default", false)]
    [DataRow(0, false, true, true, "default", false)]
    public async Task GetSettings_ResolvesAppEnvironmentAndDefaultPrecedence(int level, bool overridable,
        bool hasApp, bool hasEnvironment, string source, bool effective)
    {
        using var probe = new Probe();
        probe.Definition["overridablelevel"] = new OptionSetValue(level);
        probe.Definition["isoverridable"] = overridable;
        if (hasApp) probe.AddOverride("appsetting", probe.Definition.Id, "false");
        if (hasEnvironment) probe.AddOverride("organizationsetting", probe.Definition.Id, "true");
        var data = Success(await probe.Invoke("get_settings"), "success").GetProperty("settings")[0];
        Assert.AreEqual(source, data.GetProperty("source").GetString());
        Assert.AreEqual(effective, data.GetProperty("effectiveValue").GetBoolean());
        Assert.AreEqual(overridable && level != 1, data.GetProperty("canOverrideForApp").GetBoolean());
        Assert.HasCount(0, probe.Saves);
        Assert.AreEqual(0, probe.Publishes);
    }

    [TestMethod]
    [DataRow(0, "12", "12")]
    [DataRow(1, "\"text\"", "text")]
    [DataRow(2, "true", "true")]
    public async Task SetSetting_SendsCanonicalAppScopeAndTypedValueAndPublishes(int type, string json, string wireValue)
    {
        using var probe = new Probe();
        probe.Definition["datatype"] = new OptionSetValue(type);
        probe.Definition["defaultvalue"] = type == 0 ? "0" : type == 1 ? "" : "false";
        var data = Success(await probe.Invoke("set_setting", json), "updated");
        Assert.AreEqual(JsonSerializer.Deserialize<JsonElement>(json).ValueKind, data.GetProperty("value").ValueKind);
        Assert.IsTrue(data.GetProperty("published").GetBoolean());
        var save = probe.Saves.Single();
        Assert.AreEqual("SaveSettingValue", save.RequestName);
        Assert.AreEqual("test_app", save["AppUniqueName"]);
        Assert.AreEqual("TestSetting", save["SettingName"]);
        Assert.AreEqual(wireValue, save["Value"]);
        Assert.AreEqual(1, probe.Publishes);
        Assert.AreEqual("app", data.GetProperty("setting").GetProperty("source").GetString());
    }

    [TestMethod]
    public async Task DryRun_ReportsPreviousAndRequestedValuesWithoutCreatingOverride()
    {
        using var probe = new Probe();
        probe.AddOverride("organizationsetting", probe.Definition.Id, "true");
        var data = Success(await probe.Invoke("set_setting", "false", dryRun: true), "not_executed");
        Assert.IsTrue(data.GetProperty("previousValue").GetBoolean());
        Assert.IsFalse(data.GetProperty("value").GetBoolean());
        Assert.AreEqual("environment", data.GetProperty("setting").GetProperty("source").GetString());
        Assert.HasCount(0, probe.Saves);
        Assert.AreEqual(0, probe.Publishes);
        Assert.HasCount(0, probe.AppValues);
    }

    [TestMethod]
    public async Task RepeatingExistingOverrideSkipsSaveAndPublish()
    {
        using var probe = new Probe();
        Success(await probe.Invoke("set_setting", "true"), "updated");
        Success(await probe.Invoke("set_setting", "true"), "no_changes");
        Success(await probe.Invoke("set_setting", "true", dryRun: true), "no_changes");
        Assert.HasCount(1, probe.Saves);
        Assert.AreEqual(1, probe.Publishes);
    }

    [TestMethod]
    [DataRow(2, "\"true\"")]
    [DataRow(2, "1")]
    [DataRow(2, "null")]
    [DataRow(2, "{}")]
    [DataRow(2, "[]")]
    [DataRow(0, "\"1\"")]
    [DataRow(0, "true")]
    [DataRow(0, "0.5")]
    [DataRow(0, "2147483648")]
    [DataRow(1, "5")]
    [DataRow(1, "false")]
    public async Task InvalidValueTypesNeverSaveOrPublish(int type, string json)
    {
        using var probe = new Probe();
        probe.Definition["datatype"] = new OptionSetValue(type);
        probe.Definition["defaultvalue"] = type == 0 ? "0" : type == 1 ? "" : "false";
        Error(await probe.Invoke("set_setting", json), "payload.value");
        Assert.HasCount(0, probe.Saves);
        Assert.AreEqual(0, probe.Publishes);
    }

    [TestMethod]
    public async Task RejectsMissingValueSettingAndNonOverridableScopes()
    {
        using var probe = new Probe();
        Error(await probe.Invoke("set_setting"), "payload.value");
        Error(await probe.Invoke("set_setting", "true", settingName: ""), "setting_name is required");
        Error(await probe.Invoke("set_setting", "true", settingName: "Unknown"), "was not found");
        probe.Definition["overridablelevel"] = new OptionSetValue(1);
        Error(await probe.Invoke("set_setting", "true", dryRun: true), "cannot be overridden");
        probe.Definition["overridablelevel"] = new OptionSetValue(0);
        probe.Definition["isoverridable"] = false;
        Error(await probe.Invoke("set_setting", "true"), "cannot be overridden");
        Assert.HasCount(0, probe.Saves);
    }

    [TestMethod]
    public async Task ExecutionGuardAndSaveFailurePreventWritesOrPublish()
    {
        using var probe = new Probe();
        Assert.IsTrue((await probe.Invoke("set_setting", "true", blockWrites: true)).IsError == true);
        Assert.HasCount(0, probe.Saves);
        probe.FailSave = true;
        Error(await probe.Invoke("set_setting", "true"), "save rejected");
        Assert.HasCount(0, probe.AppValues);
        Assert.AreEqual(0, probe.Publishes);
    }

    [TestMethod]
    public async Task PublishAndReadbackFailuresReportSavedStateAndRecovery()
    {
        using var probe = new Probe { FailPublish = true };
        var unpublished = Success(await probe.Invoke("set_setting", "true"), "updated_publish_failed");
        Assert.IsFalse(unpublished.GetProperty("published").GetBoolean());
        StringAssert.Contains(unpublished.GetProperty("nextStep").GetString()!, "manage_admin");
        probe.FailPublish = false;
        probe.FailReadback = true;
        Error(await probe.Invoke("set_setting", "false"), "saved and published, but verification failed");
    }

    [TestMethod]
    public async Task ReadFailureUnknownDatatypeAndDuplicateOverrideFailClosed()
    {
        using var probe = new Probe { FailRead = true };
        Error(await probe.Invoke("set_setting", "true"), "read failed");
        probe.FailRead = false;
        probe.Definition["datatype"] = new OptionSetValue(99);
        Error(await probe.Invoke("set_setting", "true"), "Unknown data type");
        probe.Definition["datatype"] = new OptionSetValue(2);
        probe.AddOverride("appsetting", probe.Definition.Id, "true");
        probe.AddOverride("appsetting", probe.Definition.Id, "false");
        Assert.IsTrue((await probe.Invoke("set_setting", "true")).IsError == true);
        Assert.HasCount(0, probe.Saves);
    }

    [TestMethod]
    public async Task SolutionIsValidatedDuringDryRunAndForwardedWhenSaving()
    {
        using var probe = new Probe { SolutionManaged = true };
        Assert.IsTrue((await probe.Invoke("set_setting", "true", dryRun: true, solutionName: "Test Solution")).IsError == true);
        Assert.HasCount(0, probe.Saves);
        probe.SolutionManaged = false;
        Success(await probe.Invoke("set_setting", "true", solutionName: "Test Solution"), "updated");
        Assert.AreEqual("test_solution", probe.Saves.Single()["SolutionUniqueName"]);
    }

    [TestMethod]
    public async Task GetSettings_PagesBeyondFiveThousandAndReportsOutputCap()
    {
        using var probe = new Probe();
        for (var index = 0; index < 5001; index++)
            probe.Definitions.Add(new Entity("settingdefinition", Guid.NewGuid())
            {
                ["uniquename"] = "Test_" + index, ["datatype"] = new OptionSetValue(1),
                ["defaultvalue"] = "", ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(0)
            });
        var data = Success(await probe.Invoke("get_settings", settingName: "", maxRecords: 5), "success");
        Assert.AreEqual(5002, data.GetProperty("totalCount").GetInt32());
        Assert.AreEqual(5, data.GetProperty("settings").GetArrayLength());
        Assert.IsTrue(data.GetProperty("truncated").GetBoolean());
        Assert.AreEqual(2, probe.DefinitionPages);
    }

    [TestMethod]
    public async Task GetSettings_FiltersByOverridableOverriddenHiddenAndSearchTerm()
    {
        using var probe = new Probe();
        probe.Definition["description"] = "Primary test setting";
        probe.Definition["releaselevel"] = new OptionSetValue(0);
        probe.Definition["ishidden"] = false;
        probe.AddOverride("appsetting", probe.Definition.Id, "true");

        var envOnly = new Entity("settingdefinition", Guid.NewGuid())
        {
            ["uniquename"] = "EnvOnlySetting", ["displayname"] = "Env only", ["datatype"] = new OptionSetValue(2),
            ["defaultvalue"] = "false", ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(1),
            ["releaselevel"] = new OptionSetValue(1), ["ishidden"] = false
        };
        var hiddenApp = new Entity("settingdefinition", Guid.NewGuid())
        {
            ["uniquename"] = "HiddenAppSetting", ["displayname"] = "Hidden toggle", ["datatype"] = new OptionSetValue(2),
            ["defaultvalue"] = "false", ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(0),
            ["releaselevel"] = new OptionSetValue(2), ["ishidden"] = true
        };
        probe.Definitions.Add(envOnly);
        probe.Definitions.Add(hiddenApp);

        // Default overridable_only=true excludes EnvOnlySetting
        var defaultList = Success(await probe.Invoke("get_settings", settingName: ""), "success");
        Assert.AreEqual(2, defaultList.GetProperty("totalCount").GetInt32());
        var first = defaultList.GetProperty("settings").EnumerateArray().Single(s => s.GetProperty("settingName").GetString() == "TestSetting");
        Assert.AreEqual("Primary test setting", first.GetProperty("description").GetString());
        Assert.AreEqual("GA", first.GetProperty("releaseLevel").GetString());

        // overridable_only=false returns all 3
        var allList = Success(await probe.Invoke("get_settings", settingName: "", overridableOnly: false), "success");
        Assert.AreEqual(3, allList.GetProperty("totalCount").GetInt32());

        // overridden_only=true returns only TestSetting
        var overriddenList = Success(await probe.Invoke("get_settings", settingName: "", overriddenOnly: true), "success");
        Assert.AreEqual(1, overriddenList.GetProperty("totalCount").GetInt32());
        Assert.AreEqual("TestSetting", overriddenList.GetProperty("settings")[0].GetProperty("settingName").GetString());

        // include_hidden=false excludes HiddenAppSetting
        var visibleList = Success(await probe.Invoke("get_settings", settingName: "", includeHidden: false), "success");
        Assert.AreEqual(1, visibleList.GetProperty("totalCount").GetInt32());

        // filter matches unique or display name case-insensitively
        var filteredList = Success(await probe.Invoke("get_settings", settingName: "", filter: "toggle"), "success");
        Assert.AreEqual(1, filteredList.GetProperty("totalCount").GetInt32());
        Assert.AreEqual("HiddenAppSetting", filteredList.GetProperty("settings")[0].GetProperty("settingName").GetString());
        Assert.AreEqual("Early Access", filteredList.GetProperty("settings")[0].GetProperty("releaseLevel").GetString());
    }

    [TestMethod]
    public async Task ResetSetting_DeletesUnmanagedOverrideBlocksManagedAndSupportsUndo()
    {
        var tempWorkspace = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "devkit-appsettings-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tempWorkspace);
        try
        {
            using var probe = new Probe { WorkspaceFolder = tempWorkspace };
            // No override -> no_changes
            Success(await probe.Invoke("reset_setting"), "no_changes");
            Assert.HasCount(0, probe.Deletes);

            // Managed override -> blocked
            probe.AddOverride("appsetting", probe.Definition.Id, "true", isManaged: true);
            Error(await probe.Invoke("reset_setting"), "managed");
            Assert.HasCount(0, probe.Deletes);

            // Unmanaged override -> dry-run then real reset + undo
            probe.AppValues.Clear();
            probe.AddOverride("appsetting", probe.Definition.Id, "true", isManaged: false);
            Success(await probe.Invoke("reset_setting", dryRun: true), "not_executed");
            Assert.HasCount(0, probe.Deletes);

            var resetData = Success(await probe.Invoke("reset_setting"), "reset");
            Assert.IsTrue(resetData.GetProperty("published").GetBoolean());
            Assert.HasCount(1, probe.Deletes);
            Assert.HasCount(0, probe.AppValues);
            var backupPath = resetData.GetProperty("backupPath").GetString();
            Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
            Assert.IsTrue(System.IO.File.Exists(backupPath));

            // Undo restores previous app override via SaveSettingValue
            var undoData = Success(await probe.Invoke("undo", backupPath: backupPath!), "undone");
            Assert.IsTrue(undoData.GetProperty("published").GetBoolean());
            Assert.HasCount(1, probe.Saves);
            Assert.AreEqual("true", probe.Saves.Single()["Value"]);
        }
        finally
        {
            if (System.IO.Directory.Exists(tempWorkspace))
                System.IO.Directory.Delete(tempWorkspace, true);
        }
    }

    [TestMethod]
    public async Task SetSetting_SavesBackupAndUndoDeletesNewOverride()
    {
        var tempWorkspace = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "devkit-appsettings-undo-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tempWorkspace);
        try
        {
            using var probe = new Probe { WorkspaceFolder = tempWorkspace };
            var setData = Success(await probe.Invoke("set_setting", "true"), "updated");
            var backupPath = setData.GetProperty("backupPath").GetString();
            Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
            Assert.IsTrue(System.IO.File.Exists(backupPath));
            Assert.HasCount(1, probe.AppValues);

            var undoData = Success(await probe.Invoke("undo", backupPath: backupPath!), "undone");
            Assert.IsTrue(undoData.GetProperty("published").GetBoolean());
            Assert.HasCount(1, probe.Deletes);
            Assert.HasCount(0, probe.AppValues);
        }
        finally
        {
            if (System.IO.Directory.Exists(tempWorkspace))
                System.IO.Directory.Delete(tempWorkspace, true);
        }
    }

    [TestMethod]
    public void ProtectedSystemTables_BlocksDirectAppSettingWrite()
    {
        var blocked = DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.ProtectedSystemTables.CheckRecordMutation("appsetting", "delete");
        Assert.IsNotNull(blocked);
        StringAssert.Contains(blocked.Value.Hint, "set_setting");
        StringAssert.Contains(blocked.Value.Hint, "reset_setting");
    }

    [TestMethod]
    public async Task GetSettings_IncludesCuratedAllowedValuesForDropdownSettings()
    {
        using var probe = new Probe();
        probe.Definitions.Add(new Entity("settingdefinition", Guid.NewGuid())
        {
            ["uniquename"] = "AppChannel", ["displayname"] = "App release channel",
            ["datatype"] = new OptionSetValue(0), ["defaultvalue"] = "0",
            ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(0)
        });
        probe.Definitions.Add(new Entity("settingdefinition", Guid.NewGuid())
        {
            ["uniquename"] = "DisplayDensity", ["displayname"] = "Display density",
            ["datatype"] = new OptionSetValue(0), ["defaultvalue"] = "1",
            ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(0)
        });

        var list = Success(await probe.Invoke("get_settings", settingName: ""), "success");
        var appChannel = list.GetProperty("settings").EnumerateArray()
            .Single(s => s.GetProperty("settingName").GetString() == "AppChannel");
        Assert.AreEqual(3, appChannel.GetProperty("allowedValues").GetArrayLength());
        Assert.AreEqual("Monthly channel", appChannel.GetProperty("allowedValues")[1].GetProperty("label").GetString());

        var density = list.GetProperty("settings").EnumerateArray()
            .Single(s => s.GetProperty("settingName").GetString() == "DisplayDensity");
        Assert.AreEqual(2, density.GetProperty("allowedValues").GetArrayLength());
        Assert.AreEqual("Comfortable", density.GetProperty("allowedValues")[1].GetProperty("label").GetString());
    }

    [TestMethod]
    public async Task SetSettingsBatch_ValidatesAllBeforeWritingPublishesOnceAndSupportsUndo()
    {
        var tempWorkspace = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "devkit-appsettings-batch-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tempWorkspace);
        try
        {
            using var probe = new Probe { WorkspaceFolder = tempWorkspace };
            var appChannelDef = new Entity("settingdefinition", Guid.NewGuid())
            {
                ["uniquename"] = "AppChannel", ["displayname"] = "App release channel",
                ["datatype"] = new OptionSetValue(0), ["defaultvalue"] = "0",
                ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(0)
            };
            probe.Definitions.Add(appChannelDef);
            // Pre-existing override for TestSetting = false (will be updated to true); AppChannel has no override yet
            probe.AddOverride("appsetting", probe.Definition.Id, "false");

            // Validation fail-fast: one bad type blocks ALL writes
            Error(await probe.InvokeBatch("""{"TestSetting":true,"AppChannel":"not_a_number"}"""), "validation failed");
            Assert.HasCount(0, probe.Saves);
            Assert.AreEqual(0, probe.Publishes);

            // Dry-run previews changes without saving
            var dry = Success(await probe.InvokeBatch("""{"TestSetting":true,"AppChannel":1}""", dryRun: true), "not_executed");
            Assert.AreEqual(2, dry.GetProperty("updatedCount").GetInt32());
            Assert.HasCount(0, probe.Saves);

            // Real batch write: 2 SaveSettingValue calls, 1 PublishXml call, 1 backup
            var batch = Success(await probe.InvokeBatch("""{"TestSetting":true,"AppChannel":1}"""), "updated");
            Assert.AreEqual(2, batch.GetProperty("updatedCount").GetInt32());
            Assert.AreEqual(0, batch.GetProperty("unchangedCount").GetInt32());
            Assert.IsTrue(batch.GetProperty("published").GetBoolean());
            Assert.HasCount(2, probe.Saves);
            Assert.AreEqual(1, probe.Publishes);
            var backupPath = batch.GetProperty("backupPath").GetString();
            Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
            Assert.IsTrue(System.IO.File.Exists(backupPath));

            // Repeating identical batch -> no_changes, 0 extra saves/publishes
            var noOp = Success(await probe.InvokeBatch("""{"TestSetting":true,"AppChannel":1}"""), "no_changes");
            Assert.AreEqual(0, noOp.GetProperty("updatedCount").GetInt32());
            Assert.AreEqual(2, noOp.GetProperty("unchangedCount").GetInt32());
            Assert.HasCount(2, probe.Saves);
            Assert.AreEqual(1, probe.Publishes);

            // Undo restores TestSetting -> "false" via SaveSettingValue AND deletes new AppChannel override in 1 publish
            var undone = Success(await probe.Invoke("undo", backupPath: backupPath!), "undone");
            Assert.AreEqual(2, undone.GetProperty("restoredCount").GetInt32());
            Assert.IsTrue(undone.GetProperty("published").GetBoolean());
            Assert.HasCount(3, probe.Saves); // +1 restore for TestSetting
            Assert.HasCount(1, probe.Deletes); // +1 delete for AppChannel
            Assert.AreEqual(2, probe.Publishes);
        }
        finally
        {
            if (System.IO.Directory.Exists(tempWorkspace))
                System.IO.Directory.Delete(tempWorkspace, true);
        }
    }

    private static JsonElement Success(CallToolResult result, string status)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(status, result.StructuredContent!.Value.GetProperty("status").GetString());
        return result.StructuredContent.Value;
    }

    private static void Error(CallToolResult result, string text)
    {
        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), text);
    }

    private static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new() { MirrorDraftReads = true };
        internal ManageUiTool Router => new(DraftFixture.Resolver(_fake.Client));
        internal Entity App { get; } = new("appmodule", Guid.NewGuid()) { ["name"] = "Test App", ["uniquename"] = "test_app" };
        internal Entity Definition { get; } = new("settingdefinition", Guid.NewGuid())
        {
            ["uniquename"] = "TestSetting", ["displayname"] = "Test setting", ["datatype"] = new OptionSetValue(2),
            ["defaultvalue"] = "false", ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(0)
        };
        internal List<Entity> Definitions { get; } = [];
        internal List<Entity> AppValues { get; } = [];
        private List<Entity> EnvironmentValues { get; } = [];
        internal List<OrganizationRequest> Saves { get; } = [];
        internal List<(string Entity, Guid Id)> Deletes { get; } = [];
        internal int Publishes { get; private set; }
        internal int DefinitionPages { get; private set; }
        internal bool FailSave { get; set; }
        internal bool FailPublish { get; set; }
        internal bool FailRead { get; set; }
        internal bool FailReadback { get; set; }
        internal bool SolutionManaged { get; set; }
        internal string? WorkspaceFolder { get; set; }

        internal Probe()
        {
            Definitions.Add(Definition);
            _fake.OnRetrieve = (table, id, columns) =>
            {
                Assert.AreEqual("publisher", table);
                return new Entity(table, id) { ["customizationprefix"] = "test", ["customizationoptionvalueprefix"] = 10000 };
            };
            _fake.OnRetrieveMultiple = query =>
            {
                var request = (QueryExpression)query;
                if (request.EntityName == "appmodule")
                    return new EntityCollection([App]);
                if (request.EntityName == "solution")
                    return new EntityCollection([new Entity("solution", Guid.NewGuid())
                    {
                        ["friendlyname"] = "Test Solution", ["uniquename"] = "test_solution", ["ismanaged"] = SolutionManaged,
                        ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
                    }]);
                if (FailRead || (FailReadback && Publishes > 1))
                    throw new InvalidOperationException("read failed");
                IEnumerable<Entity> rows = request.EntityName switch
                {
                    "settingdefinition" => Definitions,
                    "appsetting" => AppValues,
                    "organizationsetting" => EnvironmentValues,
                    _ => throw new InvalidOperationException("Unexpected table " + request.EntityName)
                };
                foreach (var condition in request.Criteria.Conditions)
                {
                    var attribute = condition.AttributeName;
                    var expected = condition.Values.Single();
                    rows = rows.Where(row => Equals(row[attribute] is EntityReference reference ? reference.Id : row[attribute], expected));
                }
                if (request.EntityName == "settingdefinition")
                    DefinitionPages++;
                var ordered = rows.OrderBy(row => row.Id).ToList();
                var page = request.PageInfo.PageNumber;
                if (page > 1) Assert.AreEqual("cookie-" + (page - 1), request.PageInfo.PagingCookie);
                return new EntityCollection(ordered.Skip((page - 1) * 5000).Take(5000).ToList())
                {
                    MoreRecords = ordered.Count > page * 5000, PagingCookie = "cookie-" + page
                };
            };
            _fake.OnDelete = (table, id) =>
            {
                Deletes.Add((table, id));
                if (table == "appsetting")
                    AppValues.RemoveAll(row => row.Id == id);
            };
            _fake.OnExecute = request =>
            {
                if (request is RetrieveUnpublishedMultipleRequest)
                    return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                if (request is PublishXmlRequest publish)
                {
                    Publishes++;
                    StringAssert.Contains(publish.ParameterXml, App.Id.ToString());
                    if (FailPublish) throw new InvalidOperationException("publish failed");
                    return new PublishXmlResponse();
                }
                Assert.AreEqual("SaveSettingValue", request.RequestName);
                Saves.Add(request);
                if (FailSave) throw new InvalidOperationException("save rejected");
                var targetName = (string)request["SettingName"];
                var targetDef = Definitions.Single(d => string.Equals(d.GetAttributeValue<string>("uniquename"), targetName, StringComparison.OrdinalIgnoreCase));
                var existing = AppValues.SingleOrDefault(a => a.GetAttributeValue<EntityReference>("settingdefinitionid").Id == targetDef.Id);
                if (existing == null) AddOverride("appsetting", targetDef.Id, (string)request["Value"]);
                else existing["value"] = (string)request["Value"];
                return new OrganizationResponse();
            };
        }

        internal void AddOverride(string table, Guid definitionId, string value, bool isManaged = false)
        {
            var row = new Entity(table, Guid.NewGuid())
            {
                ["settingdefinitionid"] = new EntityReference("settingdefinition", definitionId), ["value"] = value
            };
            if (table == "appsetting")
            {
                row["parentappmoduleid"] = App.ToEntityReference();
                row["ismanaged"] = isManaged;
                AppValues.Add(row);
            }
            else EnvironmentValues.Add(row);
        }

        internal Task<CallToolResult> Invoke(string action, string? json = null, bool dryRun = false, bool blockWrites = false,
            string settingName = "TestSetting", int maxRecords = 100, string solutionName = "",
            string? filter = null, bool? overridableOnly = null, bool overriddenOnly = false, bool includeHidden = true,
            string backupPath = "")
        {
            var tool = new ManageAppTool(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun || blockWrites));
            if (!string.IsNullOrWhiteSpace(WorkspaceFolder))
            {
                typeof(ManageAppTool).GetField("_workspaceFolder", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .SetValue(tool, WorkspaceFolder);
            }
            return tool.manage_app(null!, action: action, app: App.Id.ToString(), setting_name: settingName,
                value: json == null ? null : JsonSerializer.Deserialize<JsonElement>(json), max_records: maxRecords,
                solution_name: solutionName, backup_path: backupPath,
                setting_filter: filter, overridable_only: overridableOnly, overridden_only: overriddenOnly, include_hidden: includeHidden);
        }

        internal Task<CallToolResult> InvokeBatch(string settingsJson, bool dryRun = false, bool blockWrites = false, string solutionName = "")
        {
            var tool = new ManageAppTool(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun || blockWrites));
            if (!string.IsNullOrWhiteSpace(WorkspaceFolder))
            {
                typeof(ManageAppTool).GetField("_workspaceFolder", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .SetValue(tool, WorkspaceFolder);
            }
            return tool.manage_app(null!, action: "set_settings", app: App.Id.ToString(), solution_name: solutionName,
                settings: JsonSerializer.Deserialize<JsonElement>(settingsJson));
        }

        public void Dispose() => _fake.Dispose();
    }
}
