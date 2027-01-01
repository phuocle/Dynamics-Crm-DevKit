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
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class OrganizationSettingsTests
{
    [TestMethod]
    public async Task ListReadsOnlyKnownColumnsAndReturnsTypedSettings()
    {
        using var probe = new Probe();
        var list = Result(await probe.Tool.InvokeAsync(resource: "ENV_SETTING"), "success");
        Assert.AreEqual(probe.OrganizationId, list.GetProperty("organizationId").GetGuid());
        Assert.AreEqual("sandbox", list.GetProperty("env").GetString());
        var settings = list.GetProperty("settings").EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!);
        Assert.IsFalse(settings.ContainsKey("is_audit_enabled"));
        Assert.IsFalse(settings.ContainsKey("is_user_access_audit_enabled"));
        Assert.IsTrue(settings["quick_find_record_limit_enabled"].GetProperty("value").GetBoolean());
        Assert.AreEqual(5_242_880, settings["max_upload_file_size_bytes"].GetProperty("value").GetInt32());
        Assert.AreEqual("bytes", settings["max_upload_file_size_bytes"].GetProperty("unit").GetString());
        Assert.AreEqual(131_072_000, settings["max_upload_file_size_bytes"].GetProperty("max").GetInt32());
        Assert.AreEqual("off", settings["plugin_trace_log"].GetProperty("value").GetString());
        CollectionAssert.AreEqual(new[] { "off", "exception", "all" }, settings["plugin_trace_log"]
            .GetProperty("allowedValues").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.AreEqual("M/d/yyyy", settings["date_format_string"].GetProperty("value").GetString());
        Assert.AreEqual("/", settings["date_separator"].GetProperty("value").GetString());
        Assert.AreEqual("h:mm tt", settings["time_format_string"].GetProperty("value").GetString());
        Assert.AreEqual(1033, settings["locale_id"].GetProperty("value").GetInt32());
        StringAssert.Contains(settings["locale_id"].GetProperty("valueLabel").GetString(), "en-US");
        Assert.AreEqual(2, settings["pricing_decimal_precision"].GetProperty("value").GetInt32());
        Assert.AreEqual(0, settings["pricing_decimal_precision"].GetProperty("min").GetInt32());
        Assert.AreEqual(4, settings["pricing_decimal_precision"].GetProperty("max").GetInt32());
        Assert.AreEqual(1, settings["full_name_convention"].GetProperty("value").GetInt32());
        Assert.AreEqual("First Name Last Name", settings["full_name_convention"].GetProperty("valueLabel").GetString());
        Assert.AreEqual(8, settings["full_name_convention"].GetProperty("options").GetArrayLength());
        Assert.AreEqual("currency_symbol", settings["currency_display_option"].GetProperty("value").GetString());
        CollectionAssert.AreEqual(new[] { "currency_symbol", "currency_code" }, settings["currency_display_option"]
            .GetProperty("allowedValues").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.AreEqual(0, settings["currency_format_code"].GetProperty("value").GetInt32());
        Assert.AreEqual("$123", settings["currency_format_code"].GetProperty("valueLabel").GetString());
        Assert.AreEqual(4, settings["currency_format_code"].GetProperty("options").GetArrayLength());
        CollectionAssert.AreEquivalent(new[] { "quickfindrecordlimitenabled",
            "isautosaveenabled", "modernadvancedfindfiltering", "allowusershidingsystemviews", "isduplicatedetectionenabled",
            "isduplicatedetectionenabledforonlinecreateupdate", "maxrecordsforexporttoexcel",
            "plugintracelogsetting", "maxuploadfilesize",
            "maxrollupfieldsperentity", "maxrollupfieldsperorg",
            "dateformatstring", "dateseparator", "timeformatstring", "localeid",
            "pricingdecimalprecision", "fullnameconventioncode", "currencydisplayoption", "currencyformatcode",
            "enablebingmapsintegration", "powerbifeatureenabled", "disablesocialcare",
            "isdefaultcountrycodecheckenabled", "defaultcountrycode", "iscustomcontrolsincanvasappsenabled",
            "enableasyncmergeapiforuci", "globalhelpurlenabled", "globalhelpurl", "iscontextualhelpenabled",
            "usequickfindviewforgridsearch", "tablescopeddvsearchinapps",
            "advancedcolumneditorenabled", "advancedcolumnfilteringenabled", "activitytypefilterv2",
            "enableredirectiontomodernsettings", "isconflictdetectionenabledformobileclient",
            "enablecanvasappsinsolutionsbydefault", "enableflowsinsolutionbydefault",
            "globalappendurlparametersenabled", "sharetopreviousowneronassign", "releasechannel",
            "servestaticresourcesfromazurecdn", "lookupcharactercountbeforeresolve", "lookupresolvedelayms",
            "pcfdatasetgridenabled", "allowleadingwildcardsingridsearch", "isemailaddressvalidationenabled",
            "flowruntimetoliveinseconds",
            "allowredirectadminsettingstomodernui", "enablemakerswitchtoclassic", "allowusersseeappdownloadmessage",
            "allowlegacyclientexperience", "legacyapptoggle", "defaultcrmcustomname", "displaynavigationtour",
            "isappmode", "bounddashboarddefaultcardexpanded", "enablemicrosoftflowintegration",
            "iscollaborationexperienceenabled", "ispresenceenabled", "issharinginorgallowed",
            "appointmentwithteamsmeetingv2", "isautoinstallappford365inteamsenabled",
            "isnotificationford365inteamsenabled", "ismsteamsenabled", "ismsteamscollaborationenabled",
            "isbasicgeospatialintegrationenabled", "isgeospatialazuremapsintegrationenabled",
            "powerappsmakerbotenabled", "aipromptsenabled", "blockaccesstosessiontranscriptsforcopilotstudio",
            "blocktranscriptrecordingforcopilotstudio", "enablecopilotstudiosharedatawithvivainsights",
            "enablecopilotstudiocrossgeosharedatawithvivainsights", "blockcopilotauthorauthentication",
            "orgdborgsettings" }, probe.ReadColumns.Single());
        Assert.IsTrue(settings["form_fill_assistance"].GetProperty("detailRequired").GetBoolean());
        Assert.HasCount(0, probe.Updates);
        Assert.AreEqual(0, probe.RoleReads);
    }

    [TestMethod]
    public async Task DetailReadsOneColumnAndSurfacesUnknownChoiceAsNull()
    {
        using var probe = new Probe();
        probe.Values["plugintracelogsetting"] = new OptionSetValue(13);
        var result = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "detail", target: " PLUGIN_TRACE_LOG "), "success");
        var items = result.GetProperty("settings").EnumerateArray().ToArray();
        Assert.HasCount(1, items);
        Assert.AreEqual("plugin_trace_log", items[0].GetProperty("name").GetString());
        Assert.AreEqual(JsonValueKind.Null, items[0].GetProperty("value").ValueKind);
        CollectionAssert.AreEqual(new[] { "plugintracelogsetting" }, probe.ReadColumns.Single());
    }

    [TestMethod]
    public async Task ServerDryRunShowsBothValuesWithoutWriting()
    {
        using var probe = new Probe(true);
        var output = Result(await probe.Set("is_auto_save_enabled", "true", null), "not_executed");
        Assert.IsFalse(output.GetProperty("previousValue").GetBoolean());
        Assert.IsTrue(output.GetProperty("requestedValue").GetBoolean());
        Assert.IsFalse(output.GetProperty("currentValue").GetBoolean());
        StringAssert.Contains(output.GetProperty("summary").GetString(), "from false to true");
        Assert.HasCount(0, probe.Updates);
        Assert.AreEqual(0, probe.RoleReads);
        Assert.AreEqual(0, probe.BackupFiles().Length);
    }

    [TestMethod]
    [DataRow("quick_find_record_limit_enabled", "false", "quickfindrecordlimitenabled", false)]
    [DataRow("plugin_trace_log", "\"exception\"", "plugintracelogsetting", 1)]
    [DataRow("plugin_trace_log", "\"ALL\"", "plugintracelogsetting", 2)]
    [DataRow("plugin_trace_log", "\"off\"", "plugintracelogsetting", 0)]
    [DataRow("max_upload_file_size_bytes", "131072000", "maxuploadfilesize", 131072000)]
    [DataRow("is_auto_save_enabled", "true", "isautosaveenabled", true)]
    [DataRow("modern_advanced_find_enabled", "true", "modernadvancedfindfiltering", true)]
    [DataRow("allow_users_hiding_system_views", "true", "allowusershidingsystemviews", true)]
    [DataRow("is_duplicate_detection_enabled", "true", "isduplicatedetectionenabled", true)]
    [DataRow("duplicate_detection_on_create_update", "true", "isduplicatedetectionenabledforonlinecreateupdate", true)]
    [DataRow("max_records_for_export_to_excel", "0", "maxrecordsforexporttoexcel", 0)]
    [DataRow("max_records_for_export_to_excel", "2147483647", "maxrecordsforexporttoexcel", 2147483647)]
    public async Task ApplyingChangesOneColumnAndVerifiesItsReadback(string key, string value, string column, object expected)
    {
        using var probe = new Probe();
        if (key == "duplicate_detection_on_create_update")
            probe.Values["isduplicatedetectionenabled"] = true;
        if (key == "plugin_trace_log" && value == "\"off\"")
            probe.Values[column] = new OptionSetValue(2);
        var result = Result(await probe.Set(key, value, false), "updated");
        var change = probe.Updates.Single();
        Assert.AreEqual(probe.OrganizationId, change.Id);
        Assert.AreEqual("organization", change.LogicalName);
        Assert.HasCount(1, change.Attributes);
        var written = change[column] is OptionSetValue option ? option.Value : change[column];
        Assert.AreEqual(expected, written);
        Assert.AreEqual(2, probe.ReadColumns.Count);
        Assert.AreEqual(1, probe.RoleReads);
        Assert.AreEqual(result.GetProperty("requestedValue").ToString(), result.GetProperty("currentValue").ToString());
        var backupPath = result.GetProperty("backupPath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(backupPath));
        Assert.IsTrue(File.Exists(backupPath), $"Expected backup file at '{backupPath}'.");
        Assert.AreEqual(1, probe.BackupFiles().Length);
        Result(await probe.Set(key, value, false), "no_changes");
        Assert.HasCount(1, probe.Updates);
        Assert.AreEqual(1, probe.BackupFiles().Length);
    }

    [TestMethod]
    [DataRow("date_format_string", "\"dd/MM/yyyy\"", "dateformatstring", "dd/MM/yyyy", "usersettings")]
    [DataRow("date_separator", "\"-\"", "dateseparator", "-", "usersettings")]
    [DataRow("time_format_string", "\"HH:mm\"", "timeformatstring", "HH:mm", "usersettings")]
    [DataRow("locale_id", "1066", "localeid", 1066, "usersettings")]
    [DataRow("pricing_decimal_precision", "0", "pricingdecimalprecision", 0, "rounds values")]
    [DataRow("full_name_convention", "6", "fullnameconventioncode", 6, "newly created or updated")]
    [DataRow("currency_display_option", "\"currency_code\"", "currencydisplayoption", 1, null)]
    [DataRow("currency_format_code", "3", "currencyformatcode", 3, null)]
    public async Task FormattingSettings_SetValidValues_CreatesBackupVerifiesReadbackAndEmitsHint(
        string key, string jsonValue, string column, object expectedWire, string? expectedHintSubstring)
    {
        using var probe = new Probe();
        var raw = await probe.Set(key, jsonValue, false);
        var result = Result(raw, "updated");

        var change = probe.Updates.Single();
        var written = change[column] is OptionSetValue option ? option.Value : change[column];
        Assert.AreEqual(expectedWire, written);

        if (column is "fullnameconventioncode" or "currencydisplayoption" or "currencyformatcode")
            Assert.IsInstanceOfType<OptionSetValue>(change[column]);

        var backupPath = result.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));
        StringAssert.Contains(backupPath, Path.Combine(".devkit", "sandbox", "env_setting"));
        StringAssert.EndsWith(backupPath, $"-{key}.json");

        using var backupDoc = JsonDocument.Parse(await File.ReadAllTextAsync(backupPath));
        var envelope = backupDoc.RootElement;
        Assert.AreEqual(2, envelope.GetProperty("schemaVersion").GetInt32());
        Assert.AreEqual("env_setting", envelope.GetProperty("resource").GetString());
        Assert.IsTrue(envelope.GetProperty("undoSupported").GetBoolean());
        Assert.IsFalse(string.IsNullOrWhiteSpace(envelope.GetProperty("backedUpAtUtc").GetString()));
        var backup = envelope.GetProperty("data");
        Assert.AreEqual(probe.OrganizationId, backup.GetProperty("organizationId").GetGuid());
        Assert.AreEqual("sandbox", backup.GetProperty("env").GetString());
        Assert.AreEqual(key, backup.GetProperty("settingName").GetString());
        Assert.AreEqual(column, backup.GetProperty("columnName").GetString());
        Assert.IsTrue(backup.TryGetProperty("previousValue", out _));
        Assert.IsTrue(backup.TryGetProperty("requestedValue", out _));

        if (expectedHintSubstring != null)
        {
            var text = raw.Content!.OfType<TextContentBlock>().First().Text;
            StringAssert.Contains(text, "[Hint]");
            StringAssert.Contains(text, expectedHintSubstring);
        }

        // Second call with same value -> no_changes, no additional write or backup
        var noop = Result(await probe.Set(key, jsonValue, false), "no_changes");
        Assert.AreEqual(JsonValueKind.Null, noop.GetProperty("backupPath").ValueKind);
        Assert.HasCount(1, probe.Updates);
        Assert.AreEqual(1, probe.BackupFiles().Length);
    }

    [TestMethod]
    public async Task EnvSetting_Undo_RestoresPreviousOrganizationValue()
    {
        using var probe = new Probe(dryRun: false);
        var setResult = Result(await probe.Set("date_format_string", "\"dd/MM/yyyy\"", false), "updated");
        var backupPath = setResult.GetProperty("backupPath").GetString()!;

        var undoRaw = await probe.Tool.InvokeAsync(
            resource: "env_setting",
            action: "undo",
            payload: new System.Text.Json.Nodes.JsonObject { ["backup_path"] = backupPath });
        var undoResult = Result(undoRaw, "undone");
        Assert.AreEqual("date_format_string", undoResult.GetProperty("name").GetString());
        Assert.AreEqual("M/d/yyyy", undoResult.GetProperty("restoredValue").GetString());
        Assert.HasCount(2, probe.Updates);
        Assert.AreEqual("M/d/yyyy", probe.Updates[1]["dateformatstring"]);
    }

    [TestMethod]
    [DataRow("date_format_string", "\"DD/mm/YYYY\"")]
    [DataRow("date_format_string", "\"dd/mm/yyyy\"")]
    [DataRow("date_format_string", "123")]
    [DataRow("date_separator", "\"|\"")]
    [DataRow("date_separator", "\"\"")]
    [DataRow("time_format_string", "\"HH:MM\"")]
    [DataRow("time_format_string", "\"24h\"")]
    [DataRow("locale_id", "0")]
    [DataRow("locale_id", "-1")]
    [DataRow("locale_id", "999999")]
    [DataRow("locale_id", "127")]
    [DataRow("locale_id", "4096")]
    [DataRow("locale_id", "\"1033\"")]
    [DataRow("pricing_decimal_precision", "-1")]
    [DataRow("pricing_decimal_precision", "5")]
    [DataRow("pricing_decimal_precision", "9")]
    [DataRow("full_name_convention", "-1")]
    [DataRow("full_name_convention", "8")]
    [DataRow("full_name_convention", "\"First Name Last Name\"")]
    [DataRow("currency_display_option", "\"symbol\"")]
    [DataRow("currency_display_option", "0")]
    [DataRow("currency_format_code", "-1")]
    [DataRow("currency_format_code", "4")]
    public async Task FormattingSettings_InvalidValuesRejectedBeforeDataverseCall(string key, string value)
    {
        using var probe = new Probe();
        var response = await probe.Set(key, value, false);
        Assert.IsTrue(response.IsError);
        Assert.AreEqual(0, probe.IdentityReads);
        Assert.HasCount(0, probe.ReadColumns);
        Assert.HasCount(0, probe.Updates);
        Assert.AreEqual(0, probe.BackupFiles().Length);
    }

    [TestMethod]
    public async Task DetailForFormattingSettingReturnsLabelOptionsAndHint()
    {
        using var probe = new Probe();
        var raw = await probe.Tool.InvokeAsync(resource: "env_setting", action: "detail", target: "full_name_convention");
        var data = Result(raw, "success");
        var item = data.GetProperty("settings")[0];
        Assert.AreEqual("full_name_convention", item.GetProperty("name").GetString());
        Assert.AreEqual(1, item.GetProperty("value").GetInt32());
        Assert.AreEqual("First Name Last Name", item.GetProperty("valueLabel").GetString());
        Assert.AreEqual(8, item.GetProperty("options").GetArrayLength());
        StringAssert.Contains(raw.Content!.OfType<TextContentBlock>().First().Text, "newly created or updated");
    }

    [TestMethod]
    [DataRow("is_audit_enabled", "\"true\"")]
    [DataRow("is_audit_enabled", "null")]
    [DataRow("is_audit_enabled", "1")]
    [DataRow("plugin_trace_log", "true")]
    [DataRow("plugin_trace_log", "\"on\"")]
    [DataRow("max_upload_file_size_bytes", "0")]
    [DataRow("max_upload_file_size_bytes", "131072001")]
    [DataRow("max_upload_file_size_bytes", "3.5")]
    [DataRow("max_upload_file_size_bytes", "\"5242880\"")]
    [DataRow("max_records_for_export_to_excel", "-1")]
    [DataRow("max_records_for_export_to_excel", "2147483648")]
    [DataRow("max_records_for_export_to_excel", "2.5")]
    [DataRow("max_rollup_fields_per_entity", "-1")]
    [DataRow("max_rollup_fields_per_entity", "51")]
    [DataRow("max_rollup_fields_per_org", "-1")]
    [DataRow("max_rollup_fields_per_org", "501")]
    [DataRow("is_auto_save_enabled", "\"true\"")]
    [DataRow("orgdborgsettings", "\"ignored\"")]
    public async Task InvalidValuesAndUnlistedColumnsCannotReachDataverse(string key, string value)
    {
        using var probe = new Probe();
        Assert.IsTrue((await probe.Set(key, value, false)).IsError);
        Assert.AreEqual(0, probe.IdentityReads);
        Assert.HasCount(0, probe.ReadColumns);
        Assert.HasCount(0, probe.Updates);
    }

    [TestMethod]
    [DataRow("is_audit_enabled")]
    [DataRow("is_user_access_audit_enabled")]
    public async Task AuditSettings_RedirectToManageAdminAudit(string key)
    {
        using var probe = new Probe();
        var setResult = await probe.Set(key, "true", false);
        Assert.IsTrue(setResult.IsError);
        StringAssert.Contains(setResult.Content!.OfType<TextContentBlock>().First().Text, "manage_admin(resource='audit'");
        var detailResult = await probe.Tool.InvokeAsync(resource: "env_setting", action: "detail", target: key);
        Assert.IsTrue(detailResult.IsError);
        StringAssert.Contains(detailResult.Content!.OfType<TextContentBlock>().First().Text, "manage_admin(resource='audit'");
        Assert.HasCount(0, probe.Updates);
    }

    [TestMethod]
    public async Task LiveUpdateRequiresSystemAdministrator()
    {
        using var probe = new Probe { IsAdministrator = false };
        var result = await probe.Set("is_auto_save_enabled", "true", false);
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.StructuredContent!.Value.GetProperty("error").GetString(), "System Administrator");
        Assert.HasCount(0, probe.Updates);
    }

    [TestMethod]
    public async Task OnlineDuplicateDetectionRequiresGlobalSwitchWhenEnabling()
    {
        using var probe = new Probe();
        Result(await probe.Set("duplicate_detection_on_create_update", "true", false), "prerequisite_disabled", error: true);
        Assert.HasCount(0, probe.Updates);
        probe.Values["isduplicatedetectionenabledforonlinecreateupdate"] = true;
        Result(await probe.Set("duplicate_detection_on_create_update", "false", false), "updated");
    }

    [TestMethod]
    [DataRow(false, "updated_readback_mismatch")]
    [DataRow(true, "updated_readback_failed")]
    public async Task UpdateNotVerifiedReturnsPartialResult(bool failReadback, string status)
    {
        using var probe = new Probe { IgnoreUpdate = true, FailReadback = failReadback };
        var result = Result(await probe.Set("is_auto_save_enabled", "true", false), status, error: true);
        Assert.HasCount(1, probe.Updates);
        Assert.IsFalse(result.GetProperty("previousValue").GetBoolean());
        Assert.IsTrue(result.GetProperty("requestedValue").GetBoolean());
        if (!failReadback)
            Assert.IsFalse(result.GetProperty("currentValue").GetBoolean());
    }

    [TestMethod]
    public async Task RollupFieldLimits_ListAndDetailSupportNullValuesAndMetadata()
    {
        using var probe = new Probe();
        var list = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "list",
            payload: new JsonObject { ["filter"] = "rollup" }), "success");
        var settings = list.GetProperty("settings").EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!);

        Assert.IsTrue(settings.ContainsKey("max_rollup_fields_per_entity"));
        Assert.IsTrue(settings.ContainsKey("max_rollup_fields_per_org"));

        var perEntity = settings["max_rollup_fields_per_entity"];
        Assert.AreEqual("integer", perEntity.GetProperty("type").GetString());
        Assert.AreEqual(JsonValueKind.Null, perEntity.GetProperty("value").ValueKind);
        Assert.AreEqual(0, perEntity.GetProperty("min").GetInt32());
        Assert.AreEqual(50, perEntity.GetProperty("max").GetInt32());
        Assert.AreEqual("columns", perEntity.GetProperty("unit").GetString());

        var perOrg = settings["max_rollup_fields_per_org"];
        Assert.AreEqual("integer", perOrg.GetProperty("type").GetString());
        Assert.AreEqual(JsonValueKind.Null, perOrg.GetProperty("value").ValueKind);
        Assert.AreEqual(0, perOrg.GetProperty("min").GetInt32());
        Assert.AreEqual(500, perOrg.GetProperty("max").GetInt32());
        Assert.AreEqual("columns", perOrg.GetProperty("unit").GetString());

        var detailPerEntityRaw = await probe.Tool.InvokeAsync(resource: "env_setting", action: "detail", target: "max_rollup_fields_per_entity");
        var detailPerEntity = Result(detailPerEntityRaw, "success").GetProperty("settings")[0];
        Assert.AreEqual(JsonValueKind.Null, detailPerEntity.GetProperty("value").ValueKind);
        StringAssert.Contains(detailPerEntityRaw.Content!.OfType<TextContentBlock>().First().Text, "50");

        var detailPerOrgRaw = await probe.Tool.InvokeAsync(resource: "env_setting", action: "detail", target: "max_rollup_fields_per_org");
        var detailPerOrg = Result(detailPerOrgRaw, "success").GetProperty("settings")[0];
        Assert.AreEqual(JsonValueKind.Null, detailPerOrg.GetProperty("value").ValueKind);
        StringAssert.Contains(detailPerOrgRaw.Content!.OfType<TextContentBlock>().First().Text, "200");
    }

    [TestMethod]
    [DataRow("max_rollup_fields_per_entity", "maxrollupfieldsperentity", 20)]
    [DataRow("max_rollup_fields_per_org", "maxrollupfieldsperorg", 200)]
    public async Task RollupFieldLimits_SetFromNullCreatesBackupAndUndoRestoresNull(string key, string column, int desired)
    {
        using var probe = new Probe();
        var setRaw = await probe.Set(key, desired.ToString(), false);
        var setResult = Result(setRaw, "updated");

        Assert.AreEqual(JsonValueKind.Null, setResult.GetProperty("previousValue").ValueKind);
        Assert.AreEqual(desired, setResult.GetProperty("requestedValue").GetInt32());
        Assert.AreEqual(desired, setResult.GetProperty("currentValue").GetInt32());
        var update = probe.Updates.Single();
        Assert.AreEqual(desired, update[column]);

        var backupPath = setResult.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));

        var undoRaw = await probe.Tool.InvokeAsync(
            resource: "env_setting",
            action: "undo",
            payload: new JsonObject { ["backup_path"] = backupPath });
        var undoResult = Result(undoRaw, "undone");
        Assert.AreEqual(key, undoResult.GetProperty("name").GetString());
        Assert.AreEqual(JsonValueKind.Null, undoResult.GetProperty("restoredValue").ValueKind);
        Assert.HasCount(2, probe.Updates);
        Assert.IsNull(probe.Updates[1][column]);
    }

    [TestMethod]
    [DataRow("max_rollup_fields_per_entity", "20")]
    [DataRow("max_rollup_fields_per_org", "200")]
    public async Task RollupFieldLimits_DryRunDoesNotWriteOrCreateBackup(string key, string value)
    {
        using var probe = new Probe(dryRun: true);
        var output = Result(await probe.Set(key, value, null), "not_executed");
        Assert.AreEqual(JsonValueKind.Null, output.GetProperty("previousValue").ValueKind);
        Assert.AreEqual(int.Parse(value), output.GetProperty("requestedValue").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, output.GetProperty("currentValue").ValueKind);
        Assert.HasCount(0, probe.Updates);
        Assert.AreEqual(0, probe.RoleReads);
        Assert.AreEqual(0, probe.BackupFiles().Length);
    }

    [TestMethod]
    public async Task RouterRejectsUnknownActionAndPayloadWithoutPublishing()
    {
        using var probe = new Probe();
        var result = await probe.Tool.InvokeAsync(resource: "env_setting", action: "publish");
        Assert.IsTrue(result.IsError);
        result = await probe.Tool.InvokeAsync(resource: "env_setting", action: "detail", target: "is_audit_enabled",
            payload: new JsonObject { ["value"] = true });
        Assert.IsTrue(result.IsError);
        result = await probe.Tool.InvokeAsync(resource: "env_setting", action: "set", target: "is_audit_enabled",
            payload: new JsonObject { ["value"] = true, ["dry_run"] = "false" });
        Assert.IsTrue(result.IsError);
        Assert.AreEqual(0, probe.IdentityReads);
        Assert.HasCount(0, probe.Updates);
    }

    private static JsonElement Result(CallToolResult result, string status, bool error = false)
    {
        Assert.AreEqual(error, result.IsError == true);
        var payload = result.StructuredContent!.Value;
        if (payload.TryGetProperty("details", out var details))
            payload = details;
        Assert.AreEqual(status, payload.GetProperty("status").GetString());
        return payload;
    }

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly string _workspaceDir = Path.Combine(Path.GetTempPath(), $"devkit-org-setting-test-{Guid.NewGuid():N}");
        public Guid OrganizationId { get; } = Guid.NewGuid();
        public ManageAdminTool Tool { get; }
        public bool IsAdministrator { get; init; } = true;
        public bool IgnoreUpdate { get; init; }
        public bool FailReadback { get; init; }
        public int RoleReads { get; private set; }
        public int IdentityReads { get; private set; }
        public List<Entity> Updates { get; } = [];
        public List<string[]> ReadColumns { get; } = [];
        public Dictionary<string, object> Values { get; } = new()
        {
            ["isauditenabled"] = false,
            ["isuseraccessauditenabled"] = false,
            ["quickfindrecordlimitenabled"] = true,
            ["isautosaveenabled"] = false,
            ["modernadvancedfindfiltering"] = false,
            ["allowusershidingsystemviews"] = false,
            ["isduplicatedetectionenabled"] = false,
            ["isduplicatedetectionenabledforonlinecreateupdate"] = false,
            ["maxrecordsforexporttoexcel"] = 100000,
            ["plugintracelogsetting"] = new OptionSetValue(0),
            ["maxuploadfilesize"] = 5_242_880,
            ["dateformatstring"] = "M/d/yyyy",
            ["dateseparator"] = "/",
            ["timeformatstring"] = "h:mm tt",
            ["localeid"] = 1033,
            ["pricingdecimalprecision"] = 2,
            ["fullnameconventioncode"] = new OptionSetValue(1),
            ["currencydisplayoption"] = new OptionSetValue(0),
            ["currencyformatcode"] = new OptionSetValue(0),
            ["name"] = "Test only"
        };

        public Probe(bool dryRun = false)
        {
            Directory.CreateDirectory(_workspaceDir);
            var connection = new ConnectionBundle("sandbox", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
                null!, null!, null!);
            Tool = new ManageAdminTool(new Resolver(connection))
            {
                WorkspaceResolver = _ => Task.FromResult(_workspaceDir)
            };
            _fake.OnExecute = request =>
            {
                Assert.IsInstanceOfType<WhoAmIRequest>(request);
                IdentityReads++;
                return new WhoAmIResponse { Results = { ["OrganizationId"] = OrganizationId, ["UserId"] = Guid.NewGuid() } };
            };
            _fake.OnRetrieveMultiple = query =>
            {
                Assert.IsInstanceOfType<FetchExpression>(query);
                RoleReads++;
                return new EntityCollection([new Entity("role") { ["name"] = IsAdministrator ? "System Administrator" : "Basic User" }]);
            };
            _fake.OnRetrieve = (entity, id, columns) =>
            {
                Assert.AreEqual("organization", entity);
                Assert.AreEqual(OrganizationId, id);
                if (FailReadback && Updates.Count != 0)
                    throw new InvalidOperationException("Simulated readback failure.");
                ReadColumns.Add(columns.Columns.ToArray());
                var result = new Entity(entity, id);
                foreach (var name in columns.Columns)
                    if (Values.TryGetValue(name, out var value))
                        result[name] = value;
                return result;
            };
            _fake.OnUpdate = record =>
            {
                Updates.Add(record);
                if (!IgnoreUpdate)
                    foreach (var attribute in record.Attributes)
                        Values[attribute.Key] = attribute.Value;
            };
        }

        public Task<CallToolResult> Set(string name, string value, bool? dryRun)
        {
            var payload = new JsonObject { ["value"] = JsonNode.Parse(value) };
            return Tool.InvokeAsync(resource: "env_setting", action: "set", target: name, payload: payload);
        }

        public string[] BackupFiles()
        {
            var dir = Path.Combine(_workspaceDir, ".devkit", "sandbox", "env_setting");
            return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : [];
        }

        public void Dispose()
        {
            _fake.Dispose();
            try
            {
                if (Directory.Exists(_workspaceDir))
                    Directory.Delete(_workspaceDir, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private sealed class Resolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
