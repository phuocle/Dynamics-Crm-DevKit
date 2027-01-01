#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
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
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class EnvSettingExpansionTests
{
    [TestMethod]
    public async Task OrgDbSetting_UpdatesSingleXmlKeyPreservesOtherTagsAndCreatesBackup()
    {
        using var probe = new Probe();
        probe.Values["orgdborgsettings"] = "<OrgSettings><IsLinkToFabricEnabled>true</IsLinkToFabricEnabled><TDSListenerInitialized>1</TDSListenerInitialized></OrgSettings>";

        var result = Result(await probe.Set("disable_empty_address_record_creation", "true"), "updated");
        Assert.AreEqual("orgdborgsettings", result.GetProperty("source").GetString());
        Assert.AreEqual("CreateOnlyNonEmptyAddressRecordsForEligibleEntities", result.GetProperty("xmlKey").GetString());
        Assert.IsFalse(result.GetProperty("previousValue").GetBoolean());
        Assert.IsTrue(result.GetProperty("currentValue").GetBoolean());

        var writtenXml = (string)probe.Updates.Single()["orgdborgsettings"];
        var doc = XDocument.Parse(writtenXml);
        Assert.AreEqual("true", doc.Root!.Element("IsLinkToFabricEnabled")!.Value);
        Assert.AreEqual("1", doc.Root.Element("TDSListenerInitialized")!.Value);
        Assert.AreEqual("true", doc.Root.Element("CreateOnlyNonEmptyAddressRecordsForEligibleEntities")!.Value);

        var backupPath = result.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));
        StringAssert.Contains(backupPath, Path.Combine(".devkit", "sandbox", "env_setting"));

        // Second call with same value returns no_changes
        Result(await probe.Set("disable_empty_address_record_creation", "true"), "no_changes");
        Assert.HasCount(1, probe.Updates);
    }

    [TestMethod]
    public async Task OrgDbSetting_UndoRestoresOriginalXmlFromBackup()
    {
        using var probe = new Probe();
        const string original = "<OrgSettings><KeepThis>1</KeepThis></OrgSettings>";
        probe.Values["orgdborgsettings"] = original;
        var changed = Result(await probe.Set("disable_empty_address_record_creation", "true"), "updated");
        var backupPath = changed.GetProperty("backupPath").GetString()!;

        using var dryRunProbe = new Probe(dryRun: true);
        Result(await dryRunProbe.Tool.InvokeAsync(resource: "env_setting", action: "undo",
            payload: new JsonObject { ["backup_path"] = backupPath }), "not_executed");
        Assert.HasCount(0, dryRunProbe.Updates);

        var undo = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "undo",
            payload: new JsonObject { ["backup_path"] = backupPath }), "undone");

        Assert.AreEqual("orgdborgsettings", undo.GetProperty("source").GetString());
        Assert.AreEqual(original, probe.Values["orgdborgsettings"]);
        Assert.HasCount(2, probe.Updates);
    }

    [TestMethod]
    [DataRow("disable_empty_address_record_creation", "CreateOnlyNonEmptyAddressRecordsForEligibleEntities", true)]
    [DataRow("enable_deletion_of_address_records", "EnableDeleteAddressRecords", true)]
    [DataRow("block_deletion_of_oob_attribute_maps", "BlockDeleteManagedAttributeMap", false)]
    [DataRow("enable_tds_endpoint", "EnableTDSEndpoint", false)]
    [DataRow("enable_attachment_security", "EnableAttachmentSecurity", true)]
    [DataRow("always_move_record_to_owner_business_unit", "AlwaysMoveRecordToOwnerBusinessUnit", false)]
    public async Task OrgDbCuratedKeys_UpdateAndReadbackSuccessfully(string key, string xmlKey, bool desired)
    {
        using var probe = new Probe();
        var result = Result(await probe.Set(key, desired ? "true" : "false"), "updated");
        Assert.AreEqual(xmlKey, result.GetProperty("xmlKey").GetString());
        Assert.AreEqual(desired, result.GetProperty("currentValue").GetBoolean());
    }

    [TestMethod]
    public async Task OrgDbRaw_AllowsDetailReadOnlyAndBlocksSet()
    {
        using var probe = new Probe();
        probe.Values["orgdborgsettings"] = "<OrgSettings><EnableDeleteAddressRecords>true</EnableDeleteAddressRecords><CustomFlag>1</CustomFlag></OrgSettings>";

        var detail = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "detail", target: "orgdb_raw"), "success");
        Assert.IsTrue(detail.GetProperty("readOnly").GetBoolean());
        Assert.AreEqual(2, detail.GetProperty("count").GetInt32());
        Assert.AreEqual("true", detail.GetProperty("entries").GetProperty("EnableDeleteAddressRecords").GetString());

        var setResult = await probe.Set("orgdb_raw", "true");
        Assert.IsTrue(setResult.IsError);
        Assert.HasCount(0, probe.Updates);
    }

    [TestMethod]
    public void OrgDbSettingsXmlHelpers_HandleEmptyMalformedAndBooleanValues()
    {
        Assert.AreEqual(0, OrgDbSettings.ParseEntries(null).Count);
        Assert.AreEqual(0, OrgDbSettings.ParseEntries("  ").Count);
        var parsed = OrgDbSettings.ParseEntries("<OrgSettings><EnableTDSEndpoint>1</EnableTDSEndpoint><ENABLETDSENDPOINT>0</ENABLETDSENDPOINT></OrgSettings>");
        Assert.AreEqual("0", parsed["enabletdsendpoint"]);
        Assert.ThrowsExactly<InvalidOperationException>(() => OrgDbSettings.ParseEntries("<Other />"));

        Assert.AreEqual("<OrgSettings><Flag>true</Flag></OrgSettings>", OrgDbSettings.UpsertBoolean(null, "Flag", true));
        var changed = XDocument.Parse(OrgDbSettings.UpsertBoolean("<OrgSettings><flag>old</flag><Other>x</Other></OrgSettings>", "FLAG", false));
        Assert.AreEqual("false", changed.Root!.Element("flag")!.Value);
        Assert.AreEqual("x", changed.Root.Element("Other")!.Value);
        Assert.ThrowsExactly<InvalidOperationException>(() => OrgDbSettings.UpsertBoolean("<Other />", "Flag", true));

        Assert.IsNull(OrgDbSettings.TryReadBoolean(parsed, "missing"));
        Assert.IsNull(OrgDbSettings.TryReadBoolean(new Dictionary<string, string> { ["Flag"] = " " }, "Flag"));
        Assert.IsTrue(OrgDbSettings.TryReadBoolean(new Dictionary<string, string> { ["Flag"] = " 1 " }, "Flag") == true);
        Assert.IsTrue(OrgDbSettings.TryReadBoolean(new Dictionary<string, string> { ["Flag"] = "0" }, "Flag") == false);
        Assert.IsNull(OrgDbSettings.TryReadBoolean(new Dictionary<string, string> { ["Flag"] = "maybe" }, "Flag"));
    }

    [TestMethod]
    [DataRow("enable_bing_maps", "true", "enablebingmapsintegration", true)]
    [DataRow("enable_power_bi_embedding", "true", "powerbifeatureenabled", true)]
    [DataRow("prevent_social_data", "true", "disablesocialcare", true)]
    [DataRow("country_code_prefixing_enabled", "false", "isdefaultcountrycodecheckenabled", false)]
    [DataRow("default_country_code", "\"+84\"", "defaultcountrycode", "+84")]
    [DataRow("enable_pcf_for_canvas_apps", "false", "iscustomcontrolsincanvasappsenabled", false)]
    [DataRow("enable_async_merge", "true", "enableasyncmergeapiforuci", true)]
    [DataRow("global_help_url_enabled", "true", "globalhelpurlenabled", true)]
    [DataRow("global_help_url", "\"https://help.contoso.com/crm\"", "globalhelpurl", "https://help.contoso.com/crm")]
    [DataRow("enable_custom_help_panes", "true", "iscontextualhelpenabled", true)]
    [DataRow("use_quick_find_view_for_grid_search", "true", "usequickfindviewforgridsearch", true)]
    [DataRow("single_table_search_enabled", "true", "tablescopeddvsearchinapps", true)]
    [DataRow("show_edit_columns_on_views", "false", "advancedcolumneditorenabled", false)]
    [DataRow("show_edit_filters_on_views", "false", "advancedcolumnfilteringenabled", false)]
    [DataRow("show_app_activities_only", "true", "activitytypefilterv2", true)]
    [DataRow("advanced_settings_redirection", "true", "enableredirectiontomodernsettings", true)]
    [DataRow("mobile_offline_conflict_detection", "true", "isconflictdetectionenabledformobileclient", true)]
    [DataRow("create_canvas_apps_in_solutions", "true", "enablecanvasappsinsolutionsbydefault", true)]
    [DataRow("create_flows_in_solutions", "true", "enableflowsinsolutionbydefault", true)]
    [DataRow("append_help_url_parameters", "true", "globalappendurlparametersenabled", true)]
    [DataRow("share_reassigned_records_with_original_owner", "true", "sharetopreviousowneronassign", true)]
    [DataRow("load_static_content_from_cdn", "true", "servestaticresourcesfromazurecdn", true)]
    [DataRow("lookup_min_chars_for_typeahead", "3", "lookupcharactercountbeforeresolve", 3)]
    [DataRow("lookup_typeahead_delay_ms", "500", "lookupresolvedelayms", 500)]
    [DataRow("modern_readonly_grid_enabled", "\"on\"", "pcfdatasetgridenabled", "on")]
    [DataRow("allow_leading_wildcards_in_grid_search", "true", "allowleadingwildcardsingridsearch", true)]
    [DataRow("enable_email_address_validation", "true", "isemailaddressvalidationenabled", true)]
    [DataRow("flow_run_ttl_seconds", "1209600", "flowruntimetoliveinseconds", 1209600)]
    public async Task NewOrganizationColumns_SetValidValuesIncludingNullableColumns(
        string key, string jsonValue, string column, object expected)
    {
        using var probe = new Probe();
        var result = Result(await probe.Set(key, jsonValue), "updated");
        var update = probe.Updates.Single();
        Assert.AreEqual(expected, update[column]);
        Assert.IsTrue(File.Exists(result.GetProperty("backupPath").GetString()!));
    }

    [TestMethod]
    public async Task GlobalHelpUrl_ValidatesSchemeAndAllowsClearingToEmpty()
    {
        using var probe = new Probe();
        var invalid = await probe.Set("global_help_url", "\"javascript:alert(1)\"");
        Assert.IsTrue(invalid.IsError);
        Assert.HasCount(0, probe.Updates);

        probe.Values["globalhelpurl"] = "https://help.contoso.com";
        var cleared = Result(await probe.Set("global_help_url", "\"\""), "updated");
        Assert.AreEqual("", cleared.GetProperty("currentValue").GetString());
    }

    [TestMethod]
    public async Task ListDefinitions_FiltersAndReturnsEnvironmentOverridableDefinitions()
    {
        using var probe = new Probe();
        var result = Result(await probe.Tool.InvokeAsync(
            resource: "env_setting",
            action: "list_definitions",
            payload: new JsonObject { ["filter"] = "Generative", ["max_records"] = 10 }), "success");

        Assert.AreEqual(1, result.GetProperty("totalCount").GetInt32());
        var def = result.GetProperty("definitions")[0];
        Assert.AreEqual("setting:EnableGenerativePages", def.GetProperty("target").GetString());
        Assert.AreEqual("EnableGenerativePages", def.GetProperty("uniqueName").GetString());
        Assert.AreEqual("Boolean", def.GetProperty("dataType").GetString());
        Assert.IsTrue(def.GetProperty("defaultValue").GetBoolean());
    }

    [TestMethod]
    public async Task CuratedSettingDefinitionAlias_SetsModeChoiceAndVerifiesReadback()
    {
        using var probe = new Probe();
        var result = Result(await probe.Set("natural_language_grid_search", "\"on\""), "updated");
        Assert.AreEqual("NLGridSearchSetting", result.GetProperty("uniqueName").GetString());
        Assert.AreEqual("2", result.GetProperty("requestedStoredValue").GetString());
        Assert.AreEqual("on", result.GetProperty("currentValue").GetString());
        Assert.HasCount(1, probe.SaveSettingRequests);
        Assert.IsFalse(probe.SaveSettingRequests[0].Parameters.Contains("AppUniqueName"));

        Result(await probe.Set("natural_language_grid_search", "\"on\""), "no_changes");
        Assert.HasCount(1, probe.SaveSettingRequests);
    }

    [TestMethod]
    public async Task GenericSettingDefinitionTarget_DetailAndSetWorkWithTypeValidation()
    {
        using var probe = new Probe();
        var detail = Result(await probe.Tool.InvokeAsync(
            resource: "env_setting", action: "detail", target: "setting:EnableGenerativePages"), "success");
        Assert.AreEqual("EnableGenerativePages", detail.GetProperty("uniqueName").GetString());
        Assert.IsTrue(detail.GetProperty("effectiveValue").GetBoolean());

        var badType = await probe.Set("setting:EnableGenerativePages", "\"not-a-bool\"");
        Assert.IsTrue(badType.IsError);
        Assert.HasCount(0, probe.SaveSettingRequests);

        var updated = Result(await probe.Set("setting:EnableGenerativePages", "false"), "updated");
        Assert.IsFalse(updated.GetProperty("currentValue").GetBoolean());
        Assert.AreEqual("false", updated.GetProperty("requestedStoredValue").GetString());
        Assert.IsTrue(File.Exists(updated.GetProperty("backupPath").GetString()!));
    }

    [TestMethod]
    public async Task SettingDefinitions_ListParsesTypesOverridesAndTruncation()
    {
        using var probe = new Probe();
        probe.AddDefinition("CustomStringSetting", "Custom string", 1, "fallback", 1);
        probe.AddDefinition("CustomUnknownSetting", "Custom unknown", 99, "raw-default", 2);
        probe.SetOverride("EnableGenerativePages", "false");

        var all = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "list_definitions",
            payload: new JsonObject { ["max_records"] = 1 }), "success");
        Assert.IsTrue(all.GetProperty("truncated").GetBoolean());
        Assert.AreEqual(1, all.GetProperty("definitions").GetArrayLength());

        var stringSetting = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "list_definitions",
            payload: new JsonObject { ["filter"] = "CustomStringSetting" }), "success");
        var textDefinition = stringSetting.GetProperty("definitions")[0];
        Assert.AreEqual("String", textDefinition.GetProperty("dataType").GetString());
        Assert.AreEqual("fallback", textDefinition.GetProperty("defaultValue").GetString());

        var boolSetting = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "list_definitions",
            payload: new JsonObject { ["filter"] = "Generative" }), "success");
        var boolDefinition = boolSetting.GetProperty("definitions")[0];
        Assert.IsFalse(boolDefinition.GetProperty("environmentValue").GetBoolean());
        Assert.IsFalse(boolDefinition.GetProperty("effectiveValue").GetBoolean());

        var unknownSetting = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "list_definitions",
            payload: new JsonObject { ["filter"] = "CustomUnknownSetting" }), "success");
        Assert.AreEqual("Unknown", unknownSetting.GetProperty("definitions")[0].GetProperty("dataType").GetString());
    }

    [TestMethod]
    public async Task GenericSettingDefinition_StringAndUnknownDataTypesValidateWrites()
    {
        using var probe = new Probe();
        probe.AddDefinition("CustomStringSetting", "Custom string", 1, "old", 1);
        probe.AddDefinition("CustomUnknownSetting", "Custom unknown", 99, "old", 1);

        var invalidString = await probe.Set("setting:CustomStringSetting", "42");
        Assert.IsTrue(invalidString.IsError);
        Assert.AreEqual(0, probe.SaveSettingRequests.Count);

        var stringResult = Result(await probe.Set("setting:CustomStringSetting", "\"new value\""), "updated");
        Assert.AreEqual("new value", stringResult.GetProperty("currentValue").GetString());
        Assert.AreEqual("new value", probe.SaveSettingRequests.Single()["Value"]);

        var unknownResult = await probe.Set("setting:CustomUnknownSetting", "\"new value\"");
        Assert.IsTrue(unknownResult.IsError);
        StringAssert.Contains(string.Join("\n", unknownResult.Content.OfType<TextContentBlock>().Select(block => block.Text)), "Unsupported setting definition data type 'Unknown'");
        Assert.AreEqual(1, probe.SaveSettingRequests.Count);
    }

    [TestMethod]
    public async Task FormFillAssistance_ReadsPreviewsAndUpdatesAllFourSettings()
    {
        using var probe = new Probe();
        probe.AddFormFillSettings();

        var detail = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "detail", target: "form_fill_assistance"), "success");
        Assert.AreEqual(4, detail.GetProperty("currentSettings").GetArrayLength());

        var invalid = await probe.Set("form_fill_assistance", "\"sometimes\"");
        Assert.IsTrue(invalid.IsError);
        Assert.AreEqual(0, probe.SaveSettingRequests.Count);

        using var dryRun = new Probe(dryRun: true);
        dryRun.AddFormFillSettings();
        var preview = Result(await dryRun.Set("form_fill_assistance", "\"on\""), "not_executed");
        Assert.AreEqual(4, preview.GetProperty("previousSettings").GetArrayLength());
        Assert.AreEqual(0, dryRun.SaveSettingRequests.Count);

        var updated = Result(await probe.Set("form_fill_assistance", "\"on\""), "updated");
        Assert.AreEqual(4, updated.GetProperty("currentSettings").GetArrayLength());
        Assert.AreEqual(4, probe.SaveSettingRequests.Count);
        var backupPath = updated.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));
        Result(await probe.Set("form_fill_assistance", "\"on\""), "no_changes");
        Assert.AreEqual(4, probe.SaveSettingRequests.Count);

        using var dryRunUndo = new Probe(dryRun: true);
        Result(await dryRunUndo.Tool.InvokeAsync(resource: "env_setting", action: "undo",
            payload: new JsonObject { ["backup_path"] = backupPath }), "not_executed");

        var undone = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "undo",
            payload: new JsonObject { ["backup_path"] = backupPath }), "undone");
        Assert.AreEqual("form_fill_assistance", undone.GetProperty("source").GetString());
        Assert.AreEqual(4, undone.GetProperty("restoredSettings").GetArrayLength());
        Assert.AreEqual(4, probe.DeletedOverrides.Count);
    }

    [TestMethod]
    public async Task P0OrganizationColumns_ReleaseChannelGridStringChoiceAndLookupValidation()
    {
        using var probe = new Probe();

        var channel = Result(await probe.Set("app_release_channel", "\"monthly\""), "updated");
        Assert.AreEqual("monthly", channel.GetProperty("currentValue").GetString());
        Assert.AreEqual(1, ((OptionSetValue)probe.Updates.Single()["releasechannel"]).Value);

        var badDelay = await probe.Set("lookup_typeahead_delay_ms", "100");
        Assert.IsTrue(badDelay.IsError);
        Assert.AreEqual(1, probe.Updates.Count);

        // modern_readonly_grid_enabled treats null and "" as equal (default)
        Result(await probe.Set("modern_readonly_grid_enabled", "\"\""), "no_changes");
        Result(await probe.Set("modern_readonly_grid_enabled", "\"off\""), "updated");
        Result(await probe.Set("modern_readonly_grid_enabled", "\"\""), "updated");
        Assert.AreEqual("", probe.Updates.Last()["pcfdatasetgridenabled"]);
    }

    [TestMethod]
    [DataRow("allow_mentions_in_rte", "MentionsInNotes", 2, "false", "true", "true")]
    [DataRow("enable_canvas_app_security_roles", "PowerAppsAppLevelSecurityRolesEnabled", 2, "false", "true", "true")]
    [DataRow("enable_plan_security_roles", "PlanShareSecurityRolesEnabled", 2, "false", "true", "true")]
    [DataRow("show_share_button", "UCIShareButton", 2, "true", "false", "false")]
    [DataRow("copilot_in_apps", "appcopilotenabled", 0, "0", "\"on\"", "2")]
    [DataRow("ai_insight_cards_forms_mode", "EnableFormInsightsAppSetting", 0, "2", "\"off\"", "1")]
    public async Task P0CuratedSettingDefinitionAliases_SetAndVerify(
        string alias, string uniqueName, int dataType, string defaultRaw, string inputJson, string expectedWire)
    {
        using var probe = new Probe();
        probe.AddDefinition(uniqueName, alias, dataType, defaultRaw);
        var updated = Result(await probe.Set(alias, inputJson), "updated");
        Assert.AreEqual(uniqueName, updated.GetProperty("uniqueName").GetString());
        Assert.AreEqual(expectedWire, updated.GetProperty("requestedStoredValue").GetString());
        Assert.IsTrue(File.Exists(updated.GetProperty("backupPath").GetString()!));
    }

    [TestMethod]
    public async Task SettingDefinitionUndo_RestoresEnvironmentOverrideOrDefault()
    {
        using (var probe = new Probe())
        {
            probe.SetOverride("EnableGenerativePages", "false");
            var path = WriteSettingBackup("EnableGenerativePages", "true", "true");
            try
            {
                var result = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "undo",
                    payload: new JsonObject { ["backup_path"] = path }), "undone");
                Assert.AreEqual("true", result.GetProperty("restoredRaw").GetString());
                Assert.AreEqual("true", probe.SaveSettingRequests.Single()["Value"]);
            }
            finally { File.Delete(path); }
        }

        using (var probe = new Probe())
        {
            probe.SetOverride("EnableGenerativePages", "false");
            var path = WriteSettingBackup("EnableGenerativePages", null, "true");
            try
            {
                var result = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "undo",
                    payload: new JsonObject { ["backup_path"] = path }), "undone");
                Assert.AreEqual("true", result.GetProperty("restoredRaw").GetString());
                Assert.AreEqual(1, probe.DeletedOverrides.Count);
                Assert.AreEqual(0, probe.SaveSettingRequests.Count);
            }
            finally { File.Delete(path); }
        }

        using (var probe = new Probe())
        {
            var path = WriteSettingBackup("EnableGenerativePages", null, "true");
            try
            {
                await probe.Tool.InvokeAsync(resource: "env_setting", action: "undo",
                    payload: new JsonObject { ["backup_path"] = path });
                Assert.AreEqual("true", probe.SaveSettingRequests.Single()["Value"]);
            }
            finally { File.Delete(path); }
        }
    }

    [TestMethod]
    public async Task OldOrgSettingResourceName_IsRejected()
    {
        using var probe = new Probe();
        var response = await probe.Tool.InvokeAsync(resource: "org_setting", action: "list");
        Assert.IsTrue(response.IsError);
    }

    [TestMethod]
    public async Task Wave2A_EnvSettingListFilter_FiltersAcrossOrgOrgDbAndCatalog()
    {
        using var probe = new Probe();
        var filtered = Result(await probe.Tool.InvokeAsync(
            resource: "env_setting", action: "list",
            payload: new JsonObject { ["filter"] = "copilot" }), "success");
        var names = filtered.GetProperty("settings").EnumerateArray()
            .Select(s => s.GetProperty("name").GetString()!)
            .ToList();
        Assert.IsTrue(names.Contains("copilot_in_apps"));
        Assert.IsTrue(names.Contains("block_copilot_studio_session_transcripts"));
        Assert.IsTrue(names.Contains("search_and_copilot_index_mode"));
        Assert.IsFalse(names.Contains("is_auto_save_enabled"));
    }

    [TestMethod]
    public async Task Wave2A_OrganizationColumnsAndOrgDbInteger_SetAndVerify()
    {
        using var probe = new Probe();

        // Wave 2A organization columns (string + booleans)
        var customName = Result(await probe.Set("default_crm_custom_name", "\"Contoso CRM\""), "updated");
        Assert.AreEqual("Contoso CRM", customName.GetProperty("currentValue").GetString());
        Result(await probe.Set("geospatial_full_azure_maps_enabled", "true"), "updated");
        Result(await probe.Set("block_copilot_studio_session_transcripts", "true"), "updated");
        Result(await probe.Set("ms_teams_enabled", "true"), "updated");

        // Wave 2A OrgDB boolean + integer (with range validation & undo)
        var bu = Result(await probe.Set("enable_ownership_across_business_units", "true"), "updated");
        Assert.IsTrue(bu.GetProperty("currentValue").GetBoolean());

        var badRange = await probe.Set("search_and_copilot_index_mode", "5");
        Assert.IsTrue(badRange.IsError == true);

        var idx = Result(await probe.Set("search_and_copilot_index_mode", "1"), "updated");
        Assert.AreEqual(1, idx.GetProperty("currentValue").GetInt32());
        var backupPath = idx.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));

        var undone = Result(await probe.Tool.InvokeAsync(resource: "env_setting", action: "undo",
            payload: new JsonObject { ["backup_path"] = backupPath }), "undone");
        Assert.AreEqual("orgdborgsettings", undone.GetProperty("source").GetString());
    }

    [TestMethod]
    public async Task ResetOverride_DemoSetting_DeletesOnlyEnvOverrideAndPreservesAppAndDefinition()
    {
        using var probe = new Probe();
        var appId = Guid.NewGuid();
        probe.AddDefinition("Demo", "Demo Setting", 2, "false", level: 0);
        var overrideId = probe.SetOverride("Demo", "true");
        probe.SetAppOverride("Demo", appId, "true");

        var reset = Result(await OrganizationSettings.ResetOverrideAsync(
            probe.Connection,
            "setting:Demo",
            AcceptResetConfirmation,
            () => Task.FromResult(probe.WorkspaceDir),
            CancellationToken.None), "reset");

        Assert.AreEqual("reset_override", reset.GetProperty("action").GetString());
        Assert.AreEqual("environment", reset.GetProperty("scope").GetString());
        Assert.AreEqual("Demo", reset.GetProperty("uniqueName").GetString());
        Assert.IsTrue(reset.GetProperty("changed").GetBoolean());
        Assert.IsTrue(reset.GetProperty("had_override").GetBoolean());
        Assert.IsTrue(reset.GetProperty("previous_override").GetBoolean());
        Assert.IsFalse(reset.GetProperty("effective_value").GetBoolean());
        Assert.IsFalse(reset.GetProperty("defaultValue").GetBoolean());
        Assert.IsTrue(reset.GetProperty("app_overrides_untouched").GetBoolean());
        Assert.IsTrue(reset.GetProperty("user_settings_untouched").GetBoolean());
        Assert.IsTrue(reset.GetProperty("definition_untouched").GetBoolean());

        var backupPath = reset.GetProperty("backup_path").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));

        // Only the organizationsetting row was deleted; app override and settingdefinition remain untouched.
        Assert.HasCount(1, probe.DeletedRecords);
        Assert.AreEqual(("organizationsetting", overrideId), probe.DeletedRecords[0]);
        Assert.IsFalse(probe.HasOverride("Demo"));
        Assert.AreEqual("true", probe.GetAppOverride("Demo", appId));
        Assert.IsTrue(probe.HasDefinition("Demo"));
        Assert.HasCount(0, probe.Updates);
        Assert.HasCount(0, probe.SaveSettingRequests);
    }

    [TestMethod]
    public async Task ResetOverride_WhenNoOverrideExists_ReportsNoChangesWithZeroWrites()
    {
        using var probe = new Probe();
        probe.AddDefinition("Demo", "Demo Setting", 2, "false", level: 0);
        probe.SetOverride("Demo", "true");

        Result(await OrganizationSettings.ResetOverrideAsync(
            probe.Connection,
            "setting:Demo",
            AcceptResetConfirmation,
            () => Task.FromResult(probe.WorkspaceDir),
            CancellationToken.None), "reset");
        Assert.HasCount(1, probe.DeletedRecords);

        // Calling reset_override again when no environment override exists reports no_changes with 0 additional writes.
        var second = Result(await OrganizationSettings.ResetOverrideAsync(
            probe.Connection,
            "setting:Demo",
            AcceptResetConfirmation,
            () => Task.FromResult(probe.WorkspaceDir),
            CancellationToken.None), "no_changes");

        Assert.IsFalse(second.GetProperty("changed").GetBoolean());
        Assert.IsFalse(second.GetProperty("had_override").GetBoolean());
        Assert.IsFalse(second.GetProperty("effective_value").GetBoolean());
        Assert.HasCount(1, probe.DeletedRecords);
        Assert.HasCount(0, probe.Updates);
        Assert.HasCount(0, probe.SaveSettingRequests);
    }

    [TestMethod]
    public async Task ResetOverride_UnknownSettingName_IsBlockedWithZeroWrites()
    {
        using var probe = new Probe();

        var response = await OrganizationSettings.ResetOverrideAsync(
            probe.Connection,
            "setting:UnknownSettingXYZ",
            AcceptResetConfirmation,
            () => Task.FromResult(probe.WorkspaceDir),
            CancellationToken.None);

        Assert.IsTrue(response.IsError == true);
        Assert.HasCount(0, probe.DeletedRecords);
        Assert.HasCount(0, probe.Updates);
        Assert.HasCount(0, probe.SaveSettingRequests);
    }

    [TestMethod]
    public async Task ResetOverride_AppOnlyReadOnlyAndInvalidTargets_AreBlockedWithZeroWrites()
    {
        using var probe = new Probe();
        probe.AddDefinition("AppOnlySetting", "App Only Setting", 2, "false", level: 2, isOverridable: true);
        probe.AddDefinition("ReadOnlySetting", "Read Only Setting", 2, "false", level: 0, isOverridable: false);

        string?[] invalidTargets =
        [
            null,
            "",
            "setting:",
            "setting:AppOnlySetting",
            "setting:ReadOnlySetting",
            "app:Demo",
            "appsetting:Demo",
            "is_auto_save_enabled",
            "orgdb_raw",
            "disable_empty_address_record_creation",
            "natural_language_grid_search"
        ];

        foreach (var target in invalidTargets)
        {
            var response = await OrganizationSettings.ResetOverrideAsync(
                probe.Connection,
                target,
                AcceptResetConfirmation,
                () => Task.FromResult(probe.WorkspaceDir),
                CancellationToken.None);
            Assert.IsTrue(response.IsError == true, $"Expected target '{target ?? "<null>"}' to be blocked.");
        }

        Assert.HasCount(0, probe.DeletedRecords);
        Assert.HasCount(0, probe.Updates);
        Assert.HasCount(0, probe.SaveSettingRequests);
    }

    [TestMethod]
    public async Task ResetOverride_MissingAdminPermission_IsBlockedWithZeroWrites()
    {
        using var probe = new Probe { IsSystemAdministrator = false };
        probe.AddDefinition("Demo", "Demo Setting", 2, "false", level: 0);
        probe.SetOverride("Demo", "true");

        var response = await OrganizationSettings.ResetOverrideAsync(
            probe.Connection,
            "setting:Demo",
            AcceptResetConfirmation,
            () => Task.FromResult(probe.WorkspaceDir),
            CancellationToken.None);

        Assert.IsTrue(response.IsError == true);
        Assert.IsTrue(probe.HasOverride("Demo"));
        Assert.HasCount(0, probe.DeletedRecords);
        Assert.HasCount(0, probe.Updates);
        Assert.HasCount(0, probe.SaveSettingRequests);
    }

    [TestMethod]
    public async Task ResetOverride_DryRun_PreviewsWithoutMutating()
    {
        using var probe = new Probe(dryRun: true);
        probe.AddDefinition("Demo", "Demo Setting", 2, "false", level: 0);
        probe.SetOverride("Demo", "true");

        var preview = Result(await OrganizationSettings.ResetOverrideAsync(
            probe.Connection,
            "setting:Demo",
            AcceptResetConfirmation,
            () => Task.FromResult(probe.WorkspaceDir),
            CancellationToken.None), "not_executed");

        Assert.IsFalse(preview.GetProperty("changed").GetBoolean());
        Assert.IsTrue(preview.GetProperty("had_override").GetBoolean());
        Assert.IsTrue(preview.GetProperty("previous_override").GetBoolean());
        Assert.IsFalse(preview.GetProperty("effective_value").GetBoolean());
        Assert.IsTrue(probe.HasOverride("Demo"));
        Assert.HasCount(0, probe.DeletedRecords);
        Assert.HasCount(0, probe.Updates);
        Assert.HasCount(0, probe.SaveSettingRequests);
    }

    [TestMethod]
    public async Task ResetOverride_ConfirmationCancelled_IsBlockedWithZeroWrites()
    {
        using var probe = new Probe();
        probe.AddDefinition("Demo", "Demo Setting", 2, "false", level: 0);
        probe.SetOverride("Demo", "true");

        var cancelled = Result(await OrganizationSettings.ResetOverrideAsync(
            probe.Connection,
            "setting:Demo",
            CancelResetConfirmation,
            () => Task.FromResult(probe.WorkspaceDir),
            CancellationToken.None), "confirmation_declined");

        Assert.IsFalse(cancelled.GetProperty("executed").GetBoolean());
        Assert.IsTrue(probe.HasOverride("Demo"));
        Assert.HasCount(0, probe.DeletedRecords);
        Assert.HasCount(0, probe.Updates);
        Assert.HasCount(0, probe.SaveSettingRequests);
    }

    [TestMethod]
    public async Task ResetOverride_UndoRestoresRemovedOverrideFromBackup()
    {
        using var probe = new Probe();
        probe.AddDefinition("Demo", "Demo Setting", 2, "false", level: 0);
        probe.SetOverride("Demo", "true");

        // Also verifies OrganizationSettings.RunAsync delegates action="reset_override" with askUser.
        var reset = Result(await OrganizationSettings.RunAsync(
            probe.Connection,
            "reset_override",
            "setting:Demo",
            value: null,
            dryRun: false,
            getWorkspace: () => Task.FromResult(probe.WorkspaceDir),
            cancellationToken: CancellationToken.None,
            askUser: AcceptResetConfirmation), "reset");

        var backupPath = reset.GetProperty("backup_path").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));
        Assert.IsFalse(probe.HasOverride("Demo"));

        var undone = Result(await OrganizationSettings.UndoAsync(
            probe.Connection,
            backupPath,
            () => Task.FromResult(probe.WorkspaceDir),
            CancellationToken.None), "undone");

        Assert.AreEqual("settingdefinition", undone.GetProperty("source").GetString());
        Assert.AreEqual("Demo", undone.GetProperty("uniqueName").GetString());
        Assert.AreEqual("true", undone.GetProperty("restoredRaw").GetString());
        Assert.IsTrue(probe.HasOverride("Demo"));
        Assert.HasCount(1, probe.SaveSettingRequests);
        Assert.AreEqual("Demo", probe.SaveSettingRequests[0]["SettingName"]);
        Assert.AreEqual("true", probe.SaveSettingRequests[0]["Value"]);
    }

    private static Task<ElicitResult> AcceptResetConfirmation(ElicitRequestParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                ["confirmResetEnvSettingOverride"] = JsonSerializer.SerializeToElement(true)
            }
        });

    private static Task<ElicitResult> CancelResetConfirmation(ElicitRequestParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new ElicitResult { Action = "cancel" });

    private static JsonElement Result(CallToolResult result, string status, bool error = false)
    {
        Assert.AreEqual(error, result.IsError == true, result.StructuredContent?.GetRawText());
        var payload = result.StructuredContent!.Value;
        if (payload.TryGetProperty("details", out var details))
            payload = details;
        Assert.AreEqual(status, payload.GetProperty("status").GetString(), payload.GetRawText());
        return payload;
    }

    private static string WriteSettingBackup(string uniqueName, string? previousEnvironmentRaw, string? previousDefaultRaw)
    {
        var path = Path.Combine(Path.GetTempPath(), $"devkit-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, TestBackupEnvelopeHelper.Wrap("env_setting", new
        {
            source = "settingdefinition",
            uniqueName,
            settingName = uniqueName,
            previousEnvironmentRaw,
            previousDefaultRaw
        }, tool: "manage_admin", action: "set"));
        return path;
    }

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly string _workspaceDir = Path.Combine(Path.GetTempPath(), $"devkit-env-setting-exp-{Guid.NewGuid():N}");
        private readonly Dictionary<string, (Guid Id, string DisplayName, int DataType, string DefaultValue, int Level, bool IsOverridable)> _defs = new(StringComparer.OrdinalIgnoreCase)
        {
            ["NLGridSearchSetting"] = (Guid.NewGuid(), "Natural Language grid and view search", 0, "0", 0, true),
            ["NLChartDataVisualizationSetting"] = (Guid.NewGuid(), "Allow AI to generate charts", 0, "1", 0, true),
            ["EnableGenerativePages"] = (Guid.NewGuid(), "Enable generative pages", 2, "true", 0, true),
            ["EnableFormInsights"] = (Guid.NewGuid(), "AI insight cards on forms", 2, "true", 0, true)
        };
        private readonly Dictionary<Guid, (Guid OverrideId, string Value)> _overrides = [];
        private readonly Dictionary<(Guid DefId, Guid AppId), string> _appOverrides = [];

        public Guid OrganizationId { get; } = Guid.NewGuid();
        public ConnectionBundle Connection { get; }
        public string WorkspaceDir => _workspaceDir;
        public bool IsSystemAdministrator { get; set; } = true;
        public ManageAdminTool Tool { get; }
        public List<Entity> Updates { get; } = [];
        public List<OrganizationRequest> SaveSettingRequests { get; } = [];
        public List<Guid> DeletedOverrides { get; } = [];
        public List<(string EntityName, Guid Id)> DeletedRecords { get; } = [];
        public Dictionary<string, object?> Values { get; } = new()
        {
            ["enablebingmapsintegration"] = false,
            ["powerbifeatureenabled"] = false,
            ["disablesocialcare"] = false,
            ["isdefaultcountrycodecheckenabled"] = true,
            ["defaultcountrycode"] = null,
            ["iscustomcontrolsincanvasappsenabled"] = true,
            ["enableasyncmergeapiforuci"] = null,
            ["globalhelpurlenabled"] = false,
            ["globalhelpurl"] = "",
            ["iscontextualhelpenabled"] = false,
            ["usequickfindviewforgridsearch"] = false,
            ["tablescopeddvsearchinapps"] = false,
            ["advancedcolumneditorenabled"] = true,
            ["advancedcolumnfilteringenabled"] = true,
            ["activitytypefilterv2"] = false,
            ["enableredirectiontomodernsettings"] = false,
            ["isconflictdetectionenabledformobileclient"] = false,
            ["enablecanvasappsinsolutionsbydefault"] = false,
            ["enableflowsinsolutionbydefault"] = false,
            ["globalappendurlparametersenabled"] = false,
            ["sharetopreviousowneronassign"] = false,
            ["releasechannel"] = new OptionSetValue(0),
            ["servestaticresourcesfromazurecdn"] = false,
            ["lookupcharactercountbeforeresolve"] = null,
            ["lookupresolvedelayms"] = null,
            ["pcfdatasetgridenabled"] = null,
            ["allowleadingwildcardsingridsearch"] = false,
            ["isemailaddressvalidationenabled"] = false,
            ["flowruntimetoliveinseconds"] = 2419200,
            ["orgdborgsettings"] = "<OrgSettings />"
        };

        public Probe(bool dryRun = false)
        {
            Directory.CreateDirectory(_workspaceDir);
            Connection = new ConnectionBundle("sandbox", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
                null!, null!, null!);
            Tool = new ManageAdminTool(new Resolver(Connection))
            {
                WorkspaceResolver = _ => Task.FromResult(_workspaceDir)
            };

            _fake.OnExecute = request =>
            {
                if (request is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["OrganizationId"] = OrganizationId, ["UserId"] = Guid.NewGuid() } };
                if (request is ExecuteTransactionRequest transaction)
                {
                    foreach (var child in transaction.Requests)
                    {
                        SaveSettingRequests.Add(child);
                        var settingName = (string)child["SettingName"];
                        SetOverride(settingName, (string)child["Value"]);
                    }
                    return new ExecuteTransactionResponse();
                }
                if (request.RequestName == "SaveSettingValue")
                {
                    SaveSettingRequests.Add(request);
                    var settingName = (string)request["SettingName"];
                    var val = (string)request["Value"];
                    SetOverride(settingName, val);
                    return new OrganizationResponse();
                }
                throw new NotSupportedException(request.RequestName);
            };

            _fake.OnRetrieve = (entity, id, columns) =>
            {
                Assert.AreEqual("organization", entity);
                var result = new Entity(entity, id);
                foreach (var col in columns.Columns)
                    if (Values.TryGetValue(col, out var val) && val != null)
                        result[col] = val;
                return result;
            };

            _fake.OnUpdate = record =>
            {
                Updates.Add(record);
                foreach (var attr in record.Attributes)
                    Values[attr.Key] = attr.Value;
            };

            _fake.OnDelete = (entityName, id) =>
            {
                DeletedRecords.Add((entityName, id));
                if (entityName == "organizationsetting")
                {
                    DeletedOverrides.Add(id);
                    var key = _overrides.FirstOrDefault(kv => kv.Value.OverrideId == id).Key;
                    if (key != Guid.Empty)
                        _overrides.Remove(key);
                }
            };

            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                {
                    return IsSystemAdministrator
                        ? new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }])
                        : new EntityCollection();
                }

                var qe = (QueryExpression)query;
                if (qe.EntityName == "settingdefinition")
                {
                    var nameCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "uniquename");
                    IEnumerable<KeyValuePair<string, (Guid Id, string DisplayName, int DataType, string DefaultValue, int Level, bool IsOverridable)>> matches =
                        nameCond != null
                            ? _defs.Where(kv => string.Equals(kv.Key, (string)nameCond.Values[0], StringComparison.OrdinalIgnoreCase))
                            : _defs;

                    return new EntityCollection(matches.Select(kv => new Entity("settingdefinition", kv.Value.Id)
                    {
                        ["uniquename"] = kv.Key,
                        ["displayname"] = kv.Value.DisplayName,
                        ["datatype"] = new OptionSetValue(kv.Value.DataType),
                        ["defaultvalue"] = kv.Value.DefaultValue,
                        ["isoverridable"] = kv.Value.IsOverridable,
                        ["overridablelevel"] = new OptionSetValue(kv.Value.Level)
                    }).ToList());
                }

                if (qe.EntityName == "organizationsetting")
                {
                    var defCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "settingdefinitionid");
                    if (defCond != null)
                    {
                        var defId = (Guid)defCond.Values[0];
                        return _overrides.TryGetValue(defId, out var entry)
                            ? new EntityCollection([new Entity("organizationsetting", entry.OverrideId)
                            {
                                ["organizationsettingid"] = entry.OverrideId,
                                ["settingdefinitionid"] = new EntityReference("settingdefinition", defId),
                                ["value"] = entry.Value
                            }])
                            : new EntityCollection();
                    }

                    return new EntityCollection(_overrides.Select(kv => new Entity("organizationsetting", kv.Value.OverrideId)
                    {
                        ["organizationsettingid"] = kv.Value.OverrideId,
                        ["settingdefinitionid"] = new EntityReference("settingdefinition", kv.Key),
                        ["value"] = kv.Value.Value
                    }).ToList());
                }

                if (qe.EntityName == "organization")
                    return new EntityCollection([new Entity("organization", OrganizationId)
                    {
                        ["orgdborgsettings"] = Values["orgdborgsettings"]
                    }]);

                throw new NotSupportedException(qe.EntityName);
            };
        }

        public Task<CallToolResult> Set(string target, string jsonValue) =>
            Tool.InvokeAsync(resource: "env_setting", action: "set", target: target,
                payload: new JsonObject { ["value"] = JsonNode.Parse(jsonValue) });

        public void AddDefinition(string uniqueName, string displayName, int dataType, string defaultValue, int level = 0, bool isOverridable = true) =>
            _defs[uniqueName] = (Guid.NewGuid(), displayName, dataType, defaultValue, level, isOverridable);

        public Guid SetOverride(string uniqueName, string value)
        {
            var defId = _defs[uniqueName].Id;
            var overrideId = _overrides.TryGetValue(defId, out var existing) ? existing.OverrideId : Guid.NewGuid();
            _overrides[defId] = (overrideId, value);
            return overrideId;
        }

        public bool HasOverride(string uniqueName) =>
            _defs.TryGetValue(uniqueName, out var def) && _overrides.ContainsKey(def.Id);

        public bool HasDefinition(string uniqueName) => _defs.ContainsKey(uniqueName);

        public void SetAppOverride(string uniqueName, Guid appId, string value) =>
            _appOverrides[(_defs[uniqueName].Id, appId)] = value;

        public string? GetAppOverride(string uniqueName, Guid appId) =>
            _defs.TryGetValue(uniqueName, out var def) && _appOverrides.TryGetValue((def.Id, appId), out var val) ? val : null;

        public void AddFormFillSettings()
        {
            AddDefinition("FormPredictEnabled", "Form predict", 0, "0");
            AddDefinition("FormPredictSmartPasteEnabledOnByDefault", "Smart paste", 0, "0");
            AddDefinition("FormFillFileUploadEnabled", "File upload", 0, "0");
            AddDefinition("FormFillBarUXEnabled", "Form fill bar", 0, "0");
        }

        public void Dispose()
        {
            _fake.Dispose();
            try
            {
                if (Directory.Exists(_workspaceDir))
                    Directory.Delete(_workspaceDir, recursive: true);
            }
            catch { }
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
