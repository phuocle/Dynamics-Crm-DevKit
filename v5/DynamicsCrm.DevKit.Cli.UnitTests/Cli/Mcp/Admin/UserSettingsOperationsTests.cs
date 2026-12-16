#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
public sealed partial class UserSettingsOperationsTests
{
    [TestMethod]
    public async Task DefaultAndListReadEffectiveCallerAndApplicationIdentity()
    {
        using var p = new Probe();
        foreach (var action in new[] { null, "list", "detail" })
        {
            var result = Ok(await p.Call(action));
            var user = result.GetProperty("targetUser");
            Assert.IsTrue(user.GetProperty("isSelf").GetBoolean());
            Assert.IsTrue(user.GetProperty("isApplicationUser").GetBoolean());
            Assert.AreEqual(p.Caller, user.GetProperty("userId").GetGuid());
            Assert.AreEqual("detail", result.GetProperty("action").GetString());
            Assert.AreEqual(1, result.GetProperty("settings").GetProperty("date_format_code").GetInt32());
            StringAssert.Contains(result.GetProperty("warning").GetString(), "Application User");
            StringAssert.Contains(result.GetProperty("localeLabel").GetString(), "en-US");
        }
        p.Impersonating = "john@contoso.com";
        var john = Ok(await p.Call());
        Assert.AreEqual(p.Other, john.GetProperty("targetUser").GetProperty("userId").GetGuid());
        Assert.AreEqual(p.Impersonating, john.GetProperty("impersonatedUser").GetString());
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("get", "{}")]
    [DataRow("copy", "{}")]
    [DataRow("undo", "{}")]
    [DataRow("undo", "{\"user_id\":\"x\",\"backup_path\":\"a.json\"}")]
    [DataRow("detail", "{\"user_id\":null}")]
    [DataRow("detail", "{\"user_id\":\"x\",\"userId\":\"y\"}")]
    [DataRow("detail", "{\"user_id\":\" \"}")]
    [DataRow("detail", "{\"value\":1}")]
    [DataRow("list_timezones", "{\"user_id\":\"x\"}")]
    [DataRow("list_timezones", "{\"max_records\":0}")]
    [DataRow("set", "{\"settings\":{}}")]
    [DataRow("set", "{\"settings\":{\"date_format_code\":-1}}")]
    [DataRow("set", "{\"settings\":{\"paging_limit\":99}}")]
    [DataRow("set", "{\"settings\":{\"currency_decimal_precision\":5}}")]
    [DataRow("set", "{\"settings\":{\"currency_format_code\":4}}")]
    [DataRow("set", "{\"settings\":{\"transaction_currency_id\":\"US\"}}")]
    [DataRow("set", "{\"settings\":{\"workday_start_time\":\"8:00\"}}")]
    [DataRow("set", "{\"settings\":{\"workday_stop_time\":\"24:00\"}}")]
    [DataRow("set", "{\"settings\":{\"show_week_number\":1}}")]
    [DataRow("set", "{\"settings\":{\"number_separator\":\"\"}}")]
    [DataRow("set", "{\"settings\":{\"number_group_format\":\"\"}}")]
    [DataRow("set", "{\"settings\":{\"number_group_format\":\"0,3\"}}")]
    [DataRow("set", "{\"settings\":{\"number_group_format\":\"10\"}}")]
    [DataRow("set", "{\"settings\":{\"negative_format_code\":5}}")]
    [DataRow("set", "{\"settings\":{\"negative_format_code\":-1}}")]
    [DataRow("set", "{\"settings\":{\"negative_currency_format_code\":16}}")]
    [DataRow("set", "{\"settings\":{\"long_date_format_code\":-1}}")]
    [DataRow("set", "{\"settings\":{\"am_symbol\":\"A\\nM\"}}")]
    [DataRow("set", "{\"settings\":{\"pm_symbol\":123}}")]
    [DataRow("set", "{\"settings\":{\"advanced_find_mode\":3}}")]
    [DataRow("set", "{\"settings\":{\"default_search_experience\":4}}")]
    [DataRow("set", "{\"settings\":{\"report_script_errors\":0}}")]
    [DataRow("set", "{\"settings\":{\"default_calendar_view\":3}}")]
    [DataRow("set", "{\"settings\":{\"enable_high_contrast\":\"true\"}}")]
    [DataRow("set", "{\"settings\":{\"country_code_prefixing_enabled\":1}}")]
    [DataRow("set", "{\"settings\":{\"default_country_code\":\"+12345678901\"}}")]
    [DataRow("set", "{\"settings\":{\"default_pane\":\"Sales\\n\"}}")]
    [DataRow("reset_regional", "{\"locale_id\":-1}")]
    [DataRow("reset_regional", "{\"locale_id\":\"1066\"}")]
    [DataRow("reset_regional", "{\"groups\":[\"display\"]}")]
    [DataRow("set", "{\"settings\":{\"is_send_as_allowed\":\"true\"}}")]
    [DataRow("set", "{\"settings\":{\"locale_id\":-1}}")]
    [DataRow("set", "{\"settings\":{\"locale_id\":1066,\"unknown\":1}}")]
    [DataRow("set", "{\"settings\":{\"date_format_string\":\"DD/MM/YYYY\"}}")]
    [DataRow("set", "{\"settings\":{\"date_format_string\":\"dd/MM/yyyy\",\"date_separator\":\"-\"}}")]
    [DataRow("set", "{\"setting\":\"time_zone\",\"value\":true}")]
    [DataRow("set", "{\"setting\":\"time_zone\"}")]
    [DataRow("set", "{\"settings\":{\"time_zone\":205},\"value\":205}")]
    [DataRow("set", "{\"setting\":\"time_zone\",\"value\":205,\"sync_date_separator\":false}")]
    [DataRow("set", "{\"setting\":\"time_zone\",\"value\":205,\"dry_run\":true}")]
    public async Task RejectsInvalidInputBeforeConnection(string action, string payload)
    {
        using var p = new Probe();
        Assert.IsTrue((await p.Call(action, payload)).IsError);
        Assert.AreEqual(0, p.Connections);
    }

    [TestMethod]
    public async Task RejectsUnsupportedSelectorsAndExtraArguments()
    {
        using var p = new Probe();
        foreach (var target in new[] { "", "  ", Guid.Empty.ToString() })
            Assert.IsTrue((await p.Call(target: target)).IsError);
        Assert.IsTrue((await p.Call("undo", target: "x")).IsError);
        Assert.IsTrue((await p.Call("list_timezones", target: "x")).IsError);
        Assert.IsTrue((await p.Tool.InvokeAsync(resource: "user_setting", entity_name: "account")).IsError);
        Assert.IsTrue((await p.Tool.InvokeAsync(resource: "user_setting", solution_name: "DevKit")).IsError);
        Assert.AreEqual(0, p.Connections);
    }

    [TestMethod]
    public void UndoWithoutActiveHostIsRejectedBeforeOpeningAnyFile()
    {
        var result = UserSettingsBackup.Load("not-a-backup.json", "", null, Guid.NewGuid(), out var backup);
        Assert.IsNull(backup);
        StringAssert.Contains(Error(result!), "environment host");
    }

    [TestMethod]
    public async Task ConcurrentSelfAndExplicitReadsKeepIndependentTargets()
    {
        using var p = new Probe();
        var reads = Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
        {
            var self = i % 2 == 0;
            var result = Ok(await p.Call(target: self ? null : "abc@gmail.com"));
            var user = result.GetProperty("targetUser");
            Assert.AreEqual(self ? p.Caller : p.Other, user.GetProperty("userId").GetGuid());
            Assert.AreEqual(self, user.GetProperty("isSelf").GetBoolean());
        }));
        await Task.WhenAll(reads);
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task AtomicChangeAndUndoPreserveNullsSeparatorsAndIdentity()
    {
        using var p = new Probe { Admin = true };
        p.Values["timeseparator"] = null!;
        var result = Ok(await p.Call("set", $$"""
            {"user_id":"{{p.Other}}","settings":{"date_format_string":"dd/MM/yyyy","time_zone":"Hanoi",
            "locale_id":1066,"ui_language_id":1066,"help_language_id":1033,"time_format_string":"HH:mm","time_separator":"."} }
            """, "abc@gmail.com"));
        Assert.AreEqual("updated", Status(result));
        Assert.AreEqual(p.Other, p.Writes.Single().Id);
        Assert.AreEqual(8, p.Writes.Single().Attributes.Count);
        Assert.AreEqual("/", p.Values["dateseparator"]);
        Assert.AreEqual(1, p.LanguageChecks);
        Assert.AreEqual(1, p.RoleChecks);
        var changes = result.GetProperty("changes").EnumerateArray().ToArray();
        Assert.IsTrue(changes.Single(c => c.GetProperty("name").GetString() == "date_separator").GetProperty("autoSynced").GetBoolean());
        Assert.AreEqual(-420, changes.Single(c => c.GetProperty("name").GetString() == "time_zone").GetProperty("verifiedBiasMinutes").GetInt32());
        var path = result.GetProperty("backupPath").GetString()!;
        var file = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.AreEqual(2, file["schemaVersion"]!.GetValue<int>());
        Assert.AreEqual(p.Other, file["objectId"]!.GetValue<Guid>());
        Assert.AreEqual("-", file["data"]!["previousValues"]!["date_separator"]!.GetValue<string>());
        p.DryRun = true;
        Assert.AreEqual("not_executed", Status(Ok(await p.Undo(path))));
        p.DryRun = false;
        p.Admin = false;
        StringAssert.Contains(Error(await p.Undo(path)), "System Administrator");
        Assert.AreEqual(1, p.Writes.Count);
        p.Admin = true;
        Assert.AreEqual("restored", Status(Ok(await p.Undo(path))));
        Assert.AreEqual("-", p.Values["dateseparator"]);
        Assert.AreEqual("M/d/yyyy", p.Values["dateformatstring"]);
        Assert.AreEqual(85, p.Values["timezonecode"]);
        Assert.IsNull(p.Values["timeseparator"]);
        Assert.AreEqual("no_changes", Status(Ok(await p.Undo(path))));
        Assert.AreEqual(2, p.Writes.Count);
        Assert.AreEqual(1, p.Backups.Length);
    }

    [TestMethod]
    public async Task SelfSetUsesNoRoleGateAndCanDisableAutoSync()
    {
        using var p = new Probe { Versioned = true };
        p.Values["localeid"] = 1066;
        var result = Ok(await p.Call("set", """{"setting":"date_format_string","value":"dd/MM/yyyy","sync_date_separator":false}"""));
        Assert.AreEqual("updated", Status(result));
        Assert.AreEqual(0, p.RoleChecks);
        Assert.AreEqual("123", p.Writes.Single().RowVersion);
        Assert.AreEqual(1, p.Writes.Single().Attributes.Count);
        Assert.AreEqual("-", p.Values["dateseparator"]);
        Assert.AreEqual("no_changes", Status(Ok(await p.Call("set", """{"setting":"date_format_string","value":"dd/MM/yyyy","sync_date_separator":false}"""))));
        Assert.AreEqual(1, p.Writes.Count);
        Assert.AreEqual(1, p.Backups.Length);
    }

    [TestMethod]
    public async Task SetDateFormatStringResolvesLocaleSpecificCodeFailsFastOnIncompatibleLocaleAndUndoesCleanly()
    {
        using var p = new Probe { Admin = true };
        p.Values["localeid"] = 1033;
        p.Values["dateformatcode"] = 2;
        p.Values["dateformatstring"] = "M/d/yyyy";
        p.Values["dateseparator"] = "/";

        // 1. en-US (1033) + dd/MM/yyyy without changing locale_id must fail fast and never mutate.
        var incompatibleRaw = await p.Call("set", """{"setting":"date_format_string","value":"dd/MM/yyyy","sync_date_separator":true}""");
        var incompatibleErr = Error(incompatibleRaw);
        StringAssert.Contains(incompatibleErr, "not supported by locale_id 1033 (en-US)");
        StringAssert.Contains(incompatibleErr, "dd/MMM/yy");
        StringAssert.Contains(incompatibleErr, "M/d/yyyy");
        StringAssert.Contains(incompatibleRaw.StructuredContent!.Value.GetProperty("hint").GetString()!, "en-GB (2057)");
        Assert.AreEqual(0, p.Writes.Count);
        Assert.AreEqual("M/d/yyyy", p.Values["dateformatstring"]);
        Assert.AreEqual(2, p.Values["dateformatcode"]);

        // 2. en-US (1033) + dd/MMM/yy succeeds, auto-syncs date_format_code=0, and undo restores M/d/yyyy + code 2.
        var enUsNative = Ok(await p.Call("set", """{"setting":"date_format_string","value":"dd/MMM/yy"}"""));
        Assert.AreEqual("updated", Status(enUsNative));
        Assert.AreEqual("dd/MMM/yy", p.Values["dateformatstring"]);
        Assert.AreEqual(0, p.Values["dateformatcode"]);
        var changes = enUsNative.GetProperty("changes").EnumerateArray().ToArray();
        var codeChange = changes.Single(c => c.GetProperty("name").GetString() == "date_format_code");
        Assert.AreEqual(2, codeChange.GetProperty("previousValue").GetInt32());
        Assert.AreEqual(0, codeChange.GetProperty("currentValue").GetInt32());
        Assert.IsTrue(codeChange.GetProperty("autoSynced").GetBoolean());

        var backupPath = enUsNative.GetProperty("backupPath").GetString()!;
        Assert.AreEqual("restored", Status(Ok(await p.Undo(backupPath))));
        Assert.AreEqual("M/d/yyyy", p.Values["dateformatstring"]);
        Assert.AreEqual(2, p.Values["dateformatcode"]);

        // 3. en-GB (2057) + dd/MM/yyyy succeeds with exact en-GB date_format_code=2.
        var enGb = Ok(await p.Call("set", """{"settings":{"locale_id":2057,"date_format_string":"dd/MM/yyyy"}}"""));
        Assert.AreEqual("updated", Status(enGb));
        Assert.AreEqual(2057, p.Values["localeid"]);
        Assert.AreEqual("dd/MM/yyyy", p.Values["dateformatstring"]);
        Assert.AreEqual(2, p.Values["dateformatcode"]);

        // 4. Explicit conflicting date_format_code or out-of-range date_format_code fails fast without mutating.
        var writesBefore = p.Writes.Count;
        StringAssert.Contains(Error(await p.Call("set", """{"settings":{"locale_id":2057,"date_format_string":"dd/MM/yyyy","date_format_code":1}}""")), "conflicts");
        StringAssert.Contains(Error(await p.Call("set", """{"setting":"date_format_code","value":99}""")), "out of range");
        Assert.AreEqual(writesBefore, p.Writes.Count);

        // 5. Setting valid date_format_code directly is supported.
        var direct = Ok(await p.Call("set", """{"setting":"date_format_code","value":0}"""));
        Assert.AreEqual("updated", Status(direct));
        Assert.AreEqual(0, p.Values["dateformatcode"]);
    }

    [TestMethod]
    public async Task ExplicitTargetMustBeUniqueEnabledAndAuthorized()
    {
        using var p = new Probe();
        const string change = """{"setting":"locale_id","value":1066}""";
        StringAssert.Contains(Error(await p.Call("set", change, "unknown")), "not found");
        StringAssert.Contains(Error(await p.Call("set", change, "duplicate")), "Multiple systemusers");
        StringAssert.Contains(Error(await p.Call("set", """{"user_id":"abc@gmail.com","setting":"locale_id","value":1066}""", p.Caller.ToString())), "different users");
        StringAssert.Contains(Error(await p.Call("set", change, "abc@gmail.com")), "System Administrator");
        p.Disabled = true;
        Assert.IsTrue(Ok(await p.Call(target: p.Other.ToString())).GetProperty("targetUser").GetProperty("isDisabled").GetBoolean());
        StringAssert.Contains(Error(await p.Call("set", change, p.Other.ToString())), "disabled");
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task ServerDryRunNoOpAndFailuresNeverMutate()
    {
        using var p = new Probe { DryRun = true };
        p.Values["dateformatcode"] = 4;
        const string change = """{"settings":{"date_format_string":"MM/dd/yyyy"}}""";
        var preview = Ok(await p.Call("set", change));
        Assert.AreEqual("not_executed", Status(preview));
        Assert.AreEqual(2, preview.GetProperty("changes").GetArrayLength());
        Assert.AreEqual("no_changes", Status(Ok(await p.Call("set", """{"setting":"locale_id","value":1033}"""))));
        p.DryRun = false;
        StringAssert.Contains(Error(await p.Call("set", """{"setting":"ui_language_id","value":2057}""")), "not provisioned");
        p.ReadOnly = true;
        StringAssert.Contains(Error(await p.Call("set", change)), "read-only");
        p.ReadOnly = false;
        p.Missing = true;
        StringAssert.Contains(Error(await p.Call("set", change)), "No usersettings");
        p.Missing = false;
        p.FailBackup = true;
        Assert.IsTrue((await p.Call("set", change)).IsError);
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("+7")]
    [DataRow("+7GMT")]
    [DataRow("UTC+07:00")]
    [DataRow("GMT+7")]
    public async Task AmbiguousOffsetsCannotBeTruncatedIntoASelection(string offset)
    {
        using var p = new Probe();
        var list = Ok(await p.Call("list_timezones", $$"""{"filter":"{{offset}}","max_records":1}"""));
        Assert.AreEqual(2, list.GetProperty("total").GetInt32());
        Assert.AreEqual(1, list.GetProperty("timezones").GetArrayLength());
        var result = await p.Call("set", $$"""{"setting":"time_zone","value":"{{offset}}"}""");
        StringAssert.Contains(Error(result), "ambiguous_timezone");
        Assert.AreEqual(2, result.StructuredContent!.Value.GetProperty("details").GetProperty("candidates").GetArrayLength());
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("205")]
    [DataRow("\"205\"")]
    [DataRow("\"SE Asia Standard Time\"")]
    [DataRow("\"hanoi\"")]
    [DataRow("\"+7 GMT\"")]
    public async Task UnambiguousTimeZoneWritesOnlyCode(string value)
    {
        using var p = new Probe { OneZone = true };
        var result = Ok(await p.Call("set", $$"""{"setting":"time_zone","value":{{value}}}"""));
        Assert.AreEqual(205, p.Writes.Single().Attributes.Single().Value);
        Assert.AreEqual("timezonecode", p.Writes.Single().Attributes.Single().Key);
        Assert.AreEqual(-420, result.GetProperty("changes")[0].GetProperty("verifiedBiasMinutes").GetInt32());
        Assert.AreEqual(p.Caller, p.Writes.Single().Id);
        Assert.AreEqual(0, p.RoleChecks);
    }

    [TestMethod]
    public async Task InvalidZoneAndUnmatchedCodeCannotFallBackToCallerDefaults()
    {
        using var p = new Probe();
        foreach (var value in new[] { "UTC+07:99", "9999", "No such city" })
            StringAssert.Contains(Error(await p.Call("set", $$"""{"setting":"time_zone","value":"{{value}}"}""")), "timezone_not_found");
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow(true, "updated_readback_failed")]
    [DataRow(false, "updated_readback_mismatch")]
    public async Task PartialReadbackReportsTheRecoveryFile(bool fail, string expected)
    {
        using var p = new Probe { FailReadback = fail, IgnoreUpdate = !fail };
        var response = await p.Call("set", """{"setting":"locale_id","value":1066}""");
        Assert.IsTrue(response.IsError);
        var detail = response.StructuredContent!.Value;
        Assert.AreEqual(expected, Status(detail));
        Assert.IsTrue(File.Exists(detail.GetProperty("backupPath").GetString()));
        Assert.AreEqual(1, p.Writes.Count);
    }

    [TestMethod]
    public async Task ReadbackChecksCalculatedBiasAndVersionNumberFallback()
    {
        using var p = new Probe { Versioned = true, KeepOldBias = true };
        p.Values["versionnumber"] = 456L;
        var result = await p.Call("set", """{"setting":"time_zone","value":205}""");
        Assert.IsTrue(result.IsError);
        Assert.AreEqual("updated_readback_mismatch", Status(result.StructuredContent!.Value));
        Assert.AreEqual("456", p.Writes.Single().RowVersion);
        Assert.AreEqual(1, p.Backups.Length);
    }

    [TestMethod]
    public async Task UndoRejectsTamperingAndConcurrentEdits()
    {
        using var p = new Probe();
        var set = Ok(await p.Call("set", """{"setting":"locale_id","value":1066}"""));
        var path = set.GetProperty("backupPath").GetString()!;
        var original = File.ReadAllText(path);
        foreach (var tamper in new Action<JsonNode>[]
        {
            file => file["environmentHost"] = "elsewhere.invalid",
            file => file["environmentHost"] = null,
            file => file["data"]!["organizationId"] = Guid.NewGuid(),
            file => file["objectId"] = Guid.NewGuid(),
            file => file["tool"] = "manage_data",
            file => file["resource"] = "env_setting",
            file => file["action"] = "undo",
            file => file["undoSupported"] = false,
            file => file["data"]!["previousValues"]!["locale_id"] = "bad",
            file => file["data"]!["previousValues"]!["timezonebias"] = 0,
            file => file["data"]!["requestedValues"] = new JsonObject()
        })
        {
            var file = JsonNode.Parse(original)!;
            tamper(file);
            File.WriteAllText(path, file.ToJsonString());
            Assert.IsTrue((await p.Undo(path)).IsError, file.ToJsonString());
        }
        File.WriteAllText(path, original);
        p.Disabled = true;
        StringAssert.Contains(Error(await p.Undo(path)), "disabled");
        p.Disabled = false;
        p.Values["localeid"] = 2057;
        StringAssert.Contains(Error(await p.Undo(path)), "changed since");
        Assert.AreEqual(1, p.Writes.Count);
        Assert.AreEqual(2057, p.Values["localeid"]);
    }

    [TestMethod]
    public async Task PersonalOptionsRoundTripIncludingLookupAndPairedChanges()
    {
        using var p = new Probe();
        var original = Ok(await p.Call()).GetProperty("settings");
        Assert.AreEqual(p.Usd, original.GetProperty("transaction_currency_id").GetGuid());
        Assert.AreEqual(34, original.EnumerateObject().Count());
        const string request = """
            {"settings":{"paging_limit":250,"currency_format_code":3,"currency_decimal_precision":0,
             "number_separator":".","decimal_symbol":",","transaction_currency_id":"vnd",
             "workday_start_time":"18:00","workday_stop_time":"23:59","show_week_number":true}}
            """;
        p.DryRun = true;
        var preview = Ok(await p.Call("set", request));
        Assert.AreEqual(9, preview.GetProperty("changes").GetArrayLength());
        p.AssertUntouched();
        p.DryRun = false;
        var changed = Ok(await p.Call("set", request));
        Assert.AreEqual(9, p.Writes.Single().Attributes.Count);
        Assert.AreEqual(p.Vnd, p.Writes.Single().GetAttributeValue<EntityReference>("transactioncurrencyid").Id);
        Assert.AreEqual("no_changes", Status(Ok(await p.Call("set",
            JsonSerializer.Serialize(new { setting = "transaction_currency_id", value = p.Vnd })))));
        var path = changed.GetProperty("backupPath").GetString()!;
        var data = JsonNode.Parse(File.ReadAllText(path))!["data"]!;
        Assert.AreEqual(p.Usd, data["previousValues"]!["transaction_currency_id"]!.GetValue<Guid>());
        Assert.AreEqual(p.Vnd, data["requestedValues"]!["transaction_currency_id"]!.GetValue<Guid>());
        Assert.AreEqual("restored", Status(Ok(await p.Undo(path))));
        Assert.IsTrue(JsonElement.DeepEquals(original, Ok(await p.Call()).GetProperty("settings")));
        Assert.AreEqual(2, p.Writes.Count);
    }

    [TestMethod]
    [DataRow("workday_start_time", "17:00")]
    [DataRow("workday_stop_time", "07:59")]
    [DataRow("number_separator", ".")]
    [DataRow("decimal_symbol", ",")]
    [DataRow("transaction_currency_id", "XYZ")]
    public async Task InvalidSingleUpdateDoesNotChangeTheOtherColumns(string key, string value)
    {
        using var p = new Probe();
        var settings = new JsonObject { [key] = value, ["paging_limit"] = 50 };
        var response = await p.Call("set", new JsonObject { ["settings"] = settings }.ToJsonString());
        Assert.IsTrue(response.IsError);
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task UndoRevalidatesCounterpartAndRestoresEmptyCurrency()
    {
        using var p = new Probe();
        p.Values["transactioncurrencyid"] = null!;
        var change = Ok(await p.Call("set", """{"settings":{"number_separator":" ","transaction_currency_id":"VND"}}"""));
        var path = change.GetProperty("backupPath").GetString()!;
        Assert.AreEqual(" ", p.Values["numberseparator"]);
        p.Values["decimalsymbol"] = ",";
        StringAssert.Contains(Error(await p.Undo(path)), "must be different");
        Assert.AreEqual(1, p.Writes.Count);
        p.Values["decimalsymbol"] = ".";
        Assert.AreEqual("restored", Status(Ok(await p.Undo(path))));
        Assert.IsNull(p.Values["transactioncurrencyid"]);
    }

    [TestMethod]
    public async Task CurrencyMustResolveUniquelyAndTeamRoleDoesNotOverrideDirectGate()
    {
        using var p = new Probe { DuplicateCurrency = true, TeamOnlyAdmin = true };
        StringAssert.Contains(Error(await p.Call("set", """{"setting":"transaction_currency_id","value":"USD"}""")), "exactly one");
        StringAssert.Contains(Error(await p.Call("set", """{"setting":"paging_limit","value":50}""", "abc@gmail.com")), "System Administrator");
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task UpdateFailureRetainsBackupAndDoesNotRetry()
    {
        using var p = new Probe { FailUpdate = true };
        var response = await p.Call("set", """{"setting":"paging_limit","value":100}""");
        StringAssert.Contains(Error(response), "could not be confirmed");
        var details = response.StructuredContent!.Value.GetProperty("details");
        var path = details.GetProperty("backupPath").GetString()!;
        Assert.AreEqual("update_failed", Status(details));
        Assert.AreEqual(p.Backups.Single(), path);
        Assert.AreEqual(0, p.Writes.Count);
        Assert.AreEqual(1, p.UpdateAttempts);
        Assert.AreEqual("no_changes", Status(Ok(await p.Undo(path))));
    }

    [TestMethod]
    public async Task SendAsRequiresAdminAndConfirmationEvenForSelfAndUndo()
    {
        using var p = new Probe();
        const string payload = """{"settings":{"is_send_as_allowed":true,"paging_limit":50}}""";
        p.DryRun = true;
        Assert.AreEqual("not_executed", Status(Ok(await p.Call("set", payload))));
        p.DryRun = false;
        StringAssert.Contains(Error(await p.Call("set", payload)), "System Administrator");
        p.Admin = true;
        Assert.AreEqual("confirmation_unavailable", Status(Ok(await p.Call("set", payload))));
        Assert.AreEqual("confirmation_declined", Status(Ok(await p.Confirm("set", payload, false))));
        p.AssertUntouched();
        var result = Ok(await p.Confirm("set", payload, true));
        Assert.AreEqual("updated", Status(result));
        Assert.AreEqual(true, p.Values["issendasallowed"]);
        Assert.AreEqual(50, p.Values["paginglimit"]);
        Assert.AreEqual("no_changes", Status(Ok(await p.Call("set", payload))));
        var path = result.GetProperty("backupPath").GetString()!;
        Assert.AreEqual("confirmation_unavailable", Status(Ok(await p.Undo(path))));
        Assert.AreEqual(1, p.Writes.Count);
        p.Admin = false;
        StringAssert.Contains(Error(await p.Undo(path)), "System Administrator");
        p.Admin = true;
        var undo = await p.Confirm("undo", JsonSerializer.Serialize(new { backup_path = path }), true);
        Assert.AreEqual("restored", Status(Ok(undo)));
        Assert.AreEqual(false, p.Values["issendasallowed"]);
        Assert.AreEqual(25, p.Values["paginglimit"]);
    }

    [TestMethod]
    public async Task EffectiveValuesKeepFalseZeroAndUnknownDistinct()
    {
        using var p = new Probe();
        p.Values.Remove("currencydecimalprecision");
        var detail = Ok(await p.Call());
        var values = detail.GetProperty("effectiveValues").EnumerateArray().ToDictionary(v => v.GetProperty("setting").GetString()!);
        Assert.AreEqual(34, values.Count);
        Assert.AreEqual("unknown", values["currency_decimal_precision"].GetProperty("source").GetString());
        Assert.AreEqual(JsonValueKind.Null, values["currency_decimal_precision"].GetProperty("effectiveValue").ValueKind);
        Assert.AreEqual("user", values["currency_format_code"].GetProperty("source").GetString());
        Assert.AreEqual(0, values["currency_format_code"].GetProperty("effectiveValue").GetInt32());
        Assert.IsFalse(values["is_send_as_allowed"].GetProperty("userValue").GetBoolean());
        Assert.AreEqual(p.Usd, values["transaction_currency_id"].GetProperty("effectiveValue").GetGuid());
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task NewRegionalOptionsRoundTripAndUndo()
    {
        using var p = new Probe();
        var original = Ok(await p.Call()).GetProperty("settings");
        const string request = """
            {"settings":{"number_group_format":"3,2","negative_format_code":0,
             "negative_currency_format_code":8,"am_symbol":"","pm_symbol":"CH","long_date_format_code":2}}
            """;
        var changed = Ok(await p.Call("set", request));
        Assert.AreEqual("updated", Status(changed));
        var write = p.Writes.Single();
        Assert.AreEqual(6, write.Attributes.Count);
        Assert.AreEqual("3,2", write["numbergroupformat"]);
        Assert.AreEqual(0, write["negativeformatcode"]);
        Assert.AreEqual(8, write["negativecurrencyformatcode"]);
        Assert.AreEqual("", write["amdesignator"]);
        Assert.AreEqual("CH", write["pmdesignator"]);
        Assert.AreEqual(2, write["longdateformatcode"]);

        var after = Ok(await p.Call()).GetProperty("settings");
        Assert.AreEqual("3,2", after.GetProperty("number_group_format").GetString());
        Assert.AreEqual(0, after.GetProperty("negative_format_code").GetInt32());
        Assert.AreEqual(8, after.GetProperty("negative_currency_format_code").GetInt32());
        Assert.AreEqual("", after.GetProperty("am_symbol").GetString());
        Assert.AreEqual("CH", after.GetProperty("pm_symbol").GetString());
        Assert.AreEqual(2, after.GetProperty("long_date_format_code").GetInt32());

        var path = changed.GetProperty("backupPath").GetString()!;
        Assert.AreEqual("restored", Status(Ok(await p.Undo(path))));
        Assert.IsTrue(JsonElement.DeepEquals(original, Ok(await p.Call()).GetProperty("settings")));
    }

    [TestMethod]
    public async Task ResetRegionalResetsToCurrentOrExplicitLocaleWithUndo()
    {
        using var p = new Probe();
        // Customize self (locale_id = 1033 en-US) away from en-US defaults.
        p.Values["dateseparator"] = "-";
        p.Values["numbergroupformat"] = "3,2";
        p.Values["negativeformatcode"] = 4;
        p.Values["negativecurrencyformatcode"] = 12;
        p.Values["amdesignator"] = "SA";
        p.Values["pmdesignator"] = "CH";
        p.Values["longdateformatcode"] = 3;
        p.Values["showweeknumber"] = true;

        var preview = Ok(await p.Call("preview", """{"operation":"reset_regional"}"""));
        Assert.AreEqual("preview", Status(preview));
        Assert.IsTrue(preview.GetProperty("counts").GetProperty("totalChanges").GetInt32() > 0);
        p.AssertUntouched();

        var reset = Ok(await p.Call("reset_regional"));
        Assert.AreEqual("updated", Status(reset));
        Assert.AreEqual("/", p.Values["dateseparator"]);
        Assert.AreEqual("3", p.Values["numbergroupformat"]);
        Assert.AreEqual(1, p.Values["negativeformatcode"]);
        Assert.AreEqual(System.Globalization.CultureInfo.GetCultureInfo(1033).NumberFormat.CurrencyNegativePattern,
            p.Values["negativecurrencyformatcode"]);
        Assert.AreEqual("AM", p.Values["amdesignator"]);
        Assert.AreEqual("PM", p.Values["pmdesignator"]);
        Assert.AreEqual(0, p.Values["longdateformatcode"]);
        Assert.AreEqual(false, p.Values["showweeknumber"]);

        // Switch locale and reset to vi-VN (1066)
        var resetVi = Ok(await p.Call("reset_regional", """{"locale_id":1066}"""));
        Assert.AreEqual("updated", Status(resetVi));
        Assert.AreEqual(1066, p.Values["localeid"]);
        Assert.AreEqual(",", p.Values["decimalsymbol"]);
        Assert.AreEqual(".", p.Values["numberseparator"]);
        Assert.AreEqual("SA", p.Values["amdesignator"]);
        Assert.AreEqual("CH", p.Values["pmdesignator"]);

        // Narrow reset to number group only for en-US (1033)
        var numberOnly = Ok(await p.Call("reset_regional", """{"locale_id":1033,"groups":["number"]}"""));
        Assert.AreEqual("updated", Status(numberOnly));
        Assert.AreEqual(".", p.Values["decimalsymbol"]);
        Assert.AreEqual(",", p.Values["numberseparator"]);
        Assert.AreEqual(1066, p.Values["localeid"]);

        var path = resetVi.GetProperty("backupPath").GetString()!;
        Assert.AreEqual("restored", Status(Ok(await p.Undo(numberOnly.GetProperty("backupPath").GetString()!))));
        Assert.AreEqual(",", p.Values["decimalsymbol"]);
        Assert.AreEqual("restored", Status(Ok(await p.Undo(path))));
        Assert.AreEqual(1033, p.Values["localeid"]);
    }

    [TestMethod]
    public async Task ResetRegionalBulkUsesEachUsersOwnLocale()
    {
        using var p = new Probe(interactive: true) { Admin = true };
        var usUser = Guid.NewGuid();
        var vnUser = Guid.NewGuid();
        p.Rows[usUser] = new(p.Values) { ["localeid"] = 1033, ["numbergroupformat"] = "3,2", ["amdesignator"] = "X" };
        p.Rows[vnUser] = new(p.Values) { ["localeid"] = 1066, ["decimalsymbol"] = ".", ["numberseparator"] = ",", ["amdesignator"] = "AM" };

        var bulk = Ok(await p.Call("reset_regional", JsonSerializer.Serialize(new
        {
            targets = new[] { usUser.ToString(), vnUser.ToString() }
        })));
        Assert.AreEqual("completed", Status(bulk));
        Assert.AreEqual("3", p.Rows[usUser]["numbergroupformat"]);
        Assert.AreEqual("AM", p.Rows[usUser]["amdesignator"]);
        Assert.AreEqual(",", p.Rows[vnUser]["decimalsymbol"]);
        Assert.AreEqual(".", p.Rows[vnUser]["numberseparator"]);
        Assert.AreEqual("SA", p.Rows[vnUser]["amdesignator"]);
    }

    [TestMethod]
    public async Task GeneralPrivacyAndCalendarOptionsRoundTripAndUndo()
    {
        using var p = new Probe();
        var original = Ok(await p.Call()).GetProperty("settings");
        Assert.IsFalse(original.GetProperty("enable_high_contrast").GetBoolean());
        const string request = """
            {"settings":{"default_pane":"Service","default_tab":"Cases","advanced_find_mode":2,
             "default_search_experience":0,"enable_high_contrast":true,"country_code_prefixing_enabled":true,
             "default_country_code":"+84","report_script_errors":3,"default_calendar_view":2}}
            """;
        var changed = Ok(await p.Call("set", request));
        Assert.AreEqual("updated", Status(changed));
        var write = p.Writes.Single();
        Assert.AreEqual(9, write.Attributes.Count);
        Assert.AreEqual("Service", write["homepagearea"]);
        Assert.AreEqual("Cases", write["homepagesubarea"]);
        Assert.AreEqual(2, write["advancedfindstartupmode"]);
        Assert.AreEqual(0, ((OptionSetValue)write["defaultsearchexperience"]).Value);
        Assert.AreEqual(false, write["useimagestrips"]);
        Assert.AreEqual(true, write["isdefaultcountrycodecheckenabled"]);
        Assert.AreEqual("+84", write["defaultcountrycode"]);
        Assert.AreEqual(3, ((OptionSetValue)write["reportscripterrors"]).Value);
        Assert.AreEqual(2, write["defaultcalendarview"]);

        var after = Ok(await p.Call()).GetProperty("settings");
        Assert.IsTrue(after.GetProperty("enable_high_contrast").GetBoolean());
        Assert.AreEqual(0, after.GetProperty("default_search_experience").GetInt32());
        Assert.AreEqual(3, after.GetProperty("report_script_errors").GetInt32());
        Assert.AreEqual(2, after.GetProperty("default_calendar_view").GetInt32());
        Assert.AreEqual("+84", after.GetProperty("default_country_code").GetString());

        var path = changed.GetProperty("backupPath").GetString()!;
        Assert.AreEqual("restored", Status(Ok(await p.Undo(path))));
        Assert.IsTrue(JsonElement.DeepEquals(original, Ok(await p.Call()).GetProperty("settings")));
        Assert.AreEqual(true, p.Values["useimagestrips"]);
    }

    [TestMethod]
    [DataRow("copy", "{}")]
    [DataRow("copy", """{"source_user":null}""")]
    [DataRow("copy", """{"source_user":" "}""")]
    [DataRow("copy", """{"source_user":"00000000-0000-0000-0000-000000000000"}""")]
    [DataRow("compare", """{"source_user":"abc","only_differences":0}""")]
    [DataRow("copy", """{"source_user":"abc","only_differences":true}""")]
    [DataRow("copy", """{"source_user":"abc","groups":"number"}""")]
    [DataRow("copy", """{"source_user":"abc","groups":["email"]}""")]
    [DataRow("copy", """{"source_user":"abc","groups":["timezone"],"setting_names":["is_send_as_allowed"]}""")]
    [DataRow("copy", """{"source_user":"abc","setting_names":["unknown_setting"]}""")]
    [DataRow("compare", """{"source_user":"abc","setting_names":[]}""")]
    [DataRow("copy", """{"source_user":"abc","groups":[null]}""")]
    [DataRow("copy", """{"source_user":"abc","settings":{"paging_limit":50} }""")]
    public async Task InvalidTransferFailsBeforeConnection(string action, string payload)
    {
        using var p = new Probe();
        Error(await p.Call(action, payload, p.Caller.ToString()));
        Error(await p.Call(action, """{"source_user":"abc"}"""));
        Assert.AreEqual(0, p.Connections);
    }

    [TestMethod]
    public async Task CopyDefaultSelectionDryRunSingleWriteAndUndo()
    {
        using var p = new Probe { DryRun = true, Admin = true, Versioned = true, SourceIsCaller = true };
        p.Source = new(p.Values)
        {
            ["timezonecode"] = 205, ["uilanguageid"] = 1066, ["dateformatstring"] = "M/d/yy",
            ["dateseparator"] = "/", ["numberseparator"] = ".", ["decimalsymbol"] = ",",
            ["issendasallowed"] = true, ["paginglimit"] = 250, ["showweeknumber"] = true,
            ["currencydecimalprecision"] = 3
        };
        var payload = JsonSerializer.Serialize(new { source_user = p.Caller });
        var preview = Ok(await p.Call("copy", payload, "abc@gmail.com"));
        Assert.AreEqual("not_executed", Status(preview));
        Assert.AreEqual(p.Caller, preview.GetProperty("sourceUserId").GetGuid());
        Assert.AreEqual(6, preview.GetProperty("changes").GetArrayLength());
        p.AssertUntouched();
        p.DryRun = false;
        var result = Ok(await p.Call("copy", payload, "abc@gmail.com"));
        Assert.AreEqual("updated", Status(result));
        Assert.AreEqual("copy", result.GetProperty("action").GetString());
        var write = p.Writes.Single();
        Assert.AreEqual(p.Other, write.Id);
        Assert.AreEqual("123", write.RowVersion);
        CollectionAssert.AreEquivalent(new[] { "timezonecode", "uilanguageid", "dateformatstring", "dateseparator",
            "numberseparator", "decimalsymbol" }, write.Attributes.Keys.ToArray());
        var path = result.GetProperty("backupPath").GetString()!;
        Assert.AreEqual("copy", JsonNode.Parse(File.ReadAllText(path))!["action"]!.GetValue<string>());
        Assert.AreEqual("no_changes", Status(Ok(await p.Call("copy", payload, "abc@gmail.com"))));
        Assert.AreEqual(1, p.Backups.Length);
        Assert.AreEqual("restored", Status(Ok(await p.Undo(path))));
        Assert.AreEqual(85, p.Values["timezonecode"]);
        Assert.AreEqual(",", p.Values["numberseparator"]);
        Assert.AreEqual(2, p.Writes.Count);
    }

    [TestMethod]
    public async Task CompareAndCopyCombineSelectionsAndSkipMissingValues()
    {
        using var p = new Probe();
        p.Source = new()
        {
            ["transactioncurrencyid"] = new EntityReference("transactioncurrency", p.Vnd),
            ["currencyformatcode"] = 0, ["negativecurrencyformatcode"] = 0, ["paginglimit"] = 100,
            ["homepagearea"] = "Sales", ["homepagesubarea"] = "Dashboards", ["advancedfindstartupmode"] = 1,
            ["defaultsearchexperience"] = new OptionSetValue(2), ["useimagestrips"] = true,
            ["isdefaultcountrycodecheckenabled"] = false, ["defaultcountrycode"] = "+1",
            ["reportscripterrors"] = new OptionSetValue(1), ["showweeknumber"] = true
        };
        const string json = """{"source_user":"abc@gmail.com","groups":["currency","display"],"setting_names":["paging_limit","show_week_number"]}""";
        var self = p.Caller.ToString();
        var diff = Ok(await p.Call("compare", json, self));
        Assert.AreEqual(14, diff.GetProperty("total").GetInt32());
        Assert.AreEqual(4, diff.GetProperty("differences").GetInt32());
        var rows = diff.GetProperty("settings").EnumerateArray().ToArray();
        Assert.AreEqual(4, rows.Length);
        Assert.AreEqual("currency_decimal_precision", rows.Single(r => r.GetProperty("skipped").GetBoolean()).GetProperty("name").GetString());
        var currency = rows.Single(r => r.GetProperty("name").GetString() == "transaction_currency_id");
        Assert.AreEqual(p.Vnd, currency.GetProperty("sourceValue").GetGuid());
        Assert.AreEqual(p.Usd, currency.GetProperty("targetValue").GetGuid());
        var all = Ok(await p.Call("compare", """{"source_user":"abc@gmail.com","only_differences":false}""", self));
        Assert.AreEqual(16, all.GetProperty("settings").GetArrayLength());
        p.AssertUntouched();
        var copied = Ok(await p.Call("copy", json, self));
        Assert.AreEqual("currency_decimal_precision", copied.GetProperty("skipped")[0].GetString());
        Assert.AreEqual(2, p.Values["currencydecimalprecision"]);
        Assert.AreEqual(3, p.Writes.Single().Attributes.Count);
        Assert.AreEqual(p.Vnd, ((EntityReference)p.Values["transactioncurrencyid"]).Id);
        Assert.AreEqual(0, p.RoleChecks);
        Assert.AreEqual("restored", Status(Ok(await p.Undo(copied.GetProperty("backupPath").GetString()!))));
        Assert.AreEqual(p.Usd, ((EntityReference)p.Values["transactioncurrencyid"]).Id);
    }

    [TestMethod]
    public async Task CopyRespectsAccessAndNeverClearsAnEmptySource()
    {
        using var p = new Probe { TeamOnlyAdmin = true, SourceIsCaller = true };
        var payload = JsonSerializer.Serialize(new { source_user = p.Caller, groups = new[] { "display" } });
        const string target = "abc@gmail.com";
        Error(await p.Call("copy", """{"source_user":"duplicate"}""", target));
        Error(await p.Call("compare", """{"source_user":"missing"}""", target));
        StringAssert.Contains(Error(await p.Call("copy", JsonSerializer.Serialize(new { source_user = p.Other }), target)), "different users");
        p.Source = new();
        var result = Ok(await p.Call("copy", payload, target));
        Assert.AreEqual("no_changes", Status(result));
        Assert.AreEqual("paging_limit", result.GetProperty("skipped")[0].GetString());
        p.Source["paginglimit"] = 50;
        StringAssert.Contains(Error(await p.Call("copy", payload, target)), "System Administrator");
        p.Admin = true;
        p.Disabled = true;
        StringAssert.Contains(Error(await p.Call("copy", payload, target)), "disabled");
        p.Disabled = false;
        p.DenySource = true;
        Error(await p.Call("copy", payload, target));
        Error(await p.Call("compare", payload, target));
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task CopyValidatesSelectedFieldsAndTargetCounterpartsBeforeBackup()
    {
        using var p = new Probe();
        var target = p.Caller.ToString();
        p.Source = new() { ["workdaystarttime"] = "18:00", ["uilanguageid"] = 9999, ["paginglimit"] = 99, ["numberseparator"] = "." };
        foreach (var key in new[] { "workday_start_time", "ui_language_id", "paging_limit", "number_separator" })
            Error(await p.Call("copy", JsonSerializer.Serialize(new { source_user = p.Other, setting_names = new[] { key } }), target));
        p.AssertUntouched();
        p.Source["workdaystarttime"] = "09:00";
        var result = Ok(await p.Call("copy", """{"source_user":"abc@gmail.com","setting_names":["workday_start_time"]}""", target));
        Assert.AreEqual(1, result.GetProperty("changes").GetArrayLength());
        Assert.AreEqual("09:00", p.Writes.Single()["workdaystarttime"]);
    }

    [TestMethod]
    public async Task LookupFiltersBeforeLimitAcrossActiveCurrencyPagesAndLocaleCatalogs()
    {
        using var p = new Probe();
        var currencies = Ok(await p.Call("list_currencies", """{"max_records":1}"""));
        Assert.AreEqual(2, currencies.GetProperty("total").GetInt32());
        Assert.AreEqual(1, currencies.GetProperty("currencies").GetArrayLength());
        var dong = Ok(await p.Call("list_currencies", """{"filter":"vnd","max_records":1}"""));
        Assert.AreEqual(p.Vnd, dong.GetProperty("currencies")[0].GetProperty("id").GetGuid());
        var languages = Ok(await p.Call("list_languages", """{"filter":"Vietnamese"}"""));
        Assert.AreEqual(1066, languages.GetProperty("languages")[0].GetProperty("lcid").GetInt32());
        Assert.AreEqual(0, Ok(await p.Call("list_languages", """{"filter":"ja-JP"}""")).GetProperty("total").GetInt32());
        var locales = Ok(await p.Call("list_locales", """{"filter":"1041"}"""));
        Assert.AreEqual("ja-JP", locales.GetProperty("locales")[0].GetProperty("name").GetString());
        var all = Ok(await p.Call("list_locales", """{"max_records":10000}""")).GetProperty("locales").EnumerateArray().ToArray();
        Assert.IsTrue(all.Length > 20);
        Assert.IsTrue(all.All(row => RegionalSettingValidation.TryValidateLocaleId(row.GetProperty("lcid").GetInt32(), out _)));
        Assert.AreEqual(2, p.LanguageChecks);
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("list_currencies")]
    [DataRow("list_languages")]
    [DataRow("list_locales")]
    public async Task LookupsRejectTargetAndMalformedFilters(string action)
    {
        using var p = new Probe();
        Error(await p.Call(action, target: "abc@gmail.com"));
        Error(await p.Call(action, """{"user_id":"abc@gmail.com"}"""));
        Error(await p.Call(action, """{"filter":12}"""));
        Error(await p.Call(action, """{"max_records":0}"""));
        Assert.AreEqual(0, p.Connections);
    }

    [TestMethod]
    public async Task CopyReadbackFailurePreservesBackupAndUndoRejectsSendAsInCopy()
    {
        using var p = new Probe { Source = new() { ["paginglimit"] = 100 }, FailReadback = true };
        var result = await p.Call("copy", """{"source_user":"abc@gmail.com","groups":["display"]}""", p.Caller.ToString());
        var path = p.Backups.Single();
        StringAssert.Contains(result.StructuredContent.ToString(), "updated_readback_failed");
        Assert.AreEqual(1, p.UpdateAttempts);
        p.FailReadback = false;
        var original = File.ReadAllText(path);
        var backup = JsonNode.Parse(original)!;
        backup["data"]!["previousValues"]!["is_send_as_allowed"] = true;
        backup["data"]!["requestedValues"]!["is_send_as_allowed"] = false;
        File.WriteAllText(path, backup.ToJsonString());
        StringAssert.Contains(Error(await p.Undo(path)), "copy backup");
        File.WriteAllText(path, original);
        p.Values["paginglimit"] = 75;
        StringAssert.Contains(Error(await p.Undo(path)), "changed since");
        Assert.AreEqual(1, p.UpdateAttempts);
    }

    private static JsonElement Ok(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, result.StructuredContent.ToString());
        return result.StructuredContent!.Value;
    }

    private static string Error(CallToolResult result)
    {
        Assert.IsTrue(result.IsError, result.StructuredContent.ToString());
        return result.StructuredContent!.Value.GetProperty("error").GetString()!;
    }

    private static string Status(JsonElement result) => result.GetProperty("status").GetString()!;

    private sealed class Probe : IDisposable, IMcpConnectionResolver, IMcpConnectionInfo
    {
        public string Workspace => _workspace;
        public string? TypedCount;
        public int Confirmations, FailAt, SourceReads, CancelAfterWrite;
        public Action? DuringConfirmation;
        public bool Decline, Revoke, IncludeDisabled;
        public Dictionary<Guid, Dictionary<string, object>> Rows { get; } = [];
        public void AddUsers(int count)
        {
            for (var i = 0; i < count; i++) Rows[Guid.NewGuid()] = new(Values);
        }

        private Task<ElicitResult> ConfirmBatch(ElicitRequestParams request, CancellationToken token)
        {
            Confirmations++;
            DuringConfirmation?.Invoke();
            if (Revoke) Admin = false;
            var answer = new Dictionary<string, JsonElement> { ["confirmUserSettings"] = JsonSerializer.SerializeToElement(true) };
            if (TypedCount != null) answer["confirmCount"] = JsonSerializer.SerializeToElement(TypedCount);
            return Task.FromResult(new ElicitResult { Action = Decline ? "decline" : "accept", Content = answer });
        }

        private readonly FakeSdkClient _fake = new();
        private readonly string _workspace = Directory.CreateTempSubdirectory("devkit-user-settings-").FullName;
        private readonly Guid _org = Guid.NewGuid();
        public readonly Guid Caller = Guid.NewGuid();
        public readonly Guid Other = Guid.NewGuid();
        public readonly Guid Vnd = Guid.NewGuid();
        public readonly Guid Usd = Guid.NewGuid();
        public Dictionary<string, object>? Source;
        public bool DenySource;
        public bool FailUpdate, DuplicateCurrency, TeamOnlyAdmin;
        public ManageAdminTool Tool { get; }
        public bool Admin, DryRun, Disabled, Missing, Versioned, ReadOnly, IgnoreUpdate, FailReadback, FailBackup, OneZone, KeepOldBias;
        public int RoleChecks, LanguageChecks, Connections, UpdateAttempts;
        public string? Impersonating;
        public List<Entity> Writes { get; } = [];
        public string[] Backups => Directory.GetFiles(_workspace, "*.json", SearchOption.AllDirectories);
        public Dictionary<string, object> Values { get; } = new()
        {
            ["dateformatstring"] = "M/d/yyyy", ["dateseparator"] = "-", ["dateformatcode"] = 1,
            ["longdateformatcode"] = 0, ["timeformatstring"] = "h:mm tt", ["timeseparator"] = ":",
            ["amdesignator"] = "AM", ["pmdesignator"] = "PM", ["localeid"] = 1033,
            ["timezonecode"] = 85, ["timezonebias"] = 0, ["uilanguageid"] = 1033, ["helplanguageid"] = 1066,
            ["currencyformatcode"] = 0, ["currencydecimalprecision"] = 2, ["negativecurrencyformatcode"] = 0,
            ["paginglimit"] = 25, ["homepagearea"] = "Sales", ["homepagesubarea"] = "Dashboards",
            ["advancedfindstartupmode"] = 1, ["defaultsearchexperience"] = new OptionSetValue(2),
            ["useimagestrips"] = true, ["isdefaultcountrycodecheckenabled"] = false, ["defaultcountrycode"] = "+1",
            ["reportscripterrors"] = new OptionSetValue(1), ["numberseparator"] = ",", ["decimalsymbol"] = ".",
            ["numbergroupformat"] = "3", ["negativeformatcode"] = 1, ["workdaystarttime"] = "08:00",
            ["workdaystoptime"] = "17:00", ["showweeknumber"] = false, ["defaultcalendarview"] = 0, ["issendasallowed"] = false
        };

        public Probe(bool interactive = false)
        {
            Values["transactioncurrencyid"] = new EntityReference("transactioncurrency", Usd);
            Tool = new ManageAdminTool(this)
            {
                UserSettingsConfirmation = interactive ? ConfirmBatch : null,
                WorkspaceResolver = _ => FailBackup ? throw new IOException("Backup unavailable") : Task.FromResult(_workspace)
            };
            _fake.OnExecute = request =>
            {
                switch (request)
                {
                    case WhoAmIRequest:
                        return new WhoAmIResponse { Results = { ["OrganizationId"] = _org, ["UserId"] = Impersonating == null ? Caller : Other } };
                    case RetrieveProvisionedLanguagesRequest:
                        LanguageChecks++;
                        return new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033, 1066 } } };
                    case RetrieveEntityRequest:
                        var meta = new EntityMetadata { LogicalName = "usersettings" };
                        var attributes = Values.Select(pair =>
                        {
                            AttributeMetadata column = pair.Key == "transactioncurrencyid"
                                ? new LookupAttributeMetadata { Targets = ["transactioncurrency"] }
                                : pair.Value switch
                                {
                                    int => new IntegerAttributeMetadata(),
                                    OptionSetValue => new PicklistAttributeMetadata(),
                                    bool => new BooleanAttributeMetadata(),
                                    _ => new StringAttributeMetadata()
                                };
                            column.LogicalName = pair.Key;
                            typeof(AttributeMetadata).GetProperty("IsValidForUpdate")!.SetValue(column, !ReadOnly);
                            return column;
                        }).ToArray();
                        typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(meta, attributes);
                        typeof(EntityMetadata).GetProperty("IsOptimisticConcurrencyEnabled")!.SetValue(meta, Versioned);
                        return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } };
                    case UpdateRequest update when update.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches:
                        Update(update.Target);
                        return new UpdateResponse();
                    default: throw new InvalidOperationException(request.RequestName);
                }
            };
            _fake.OnRetrieveMultiple = Query;
            _fake.OnRetrieve = (entity, id, columns) =>
            {
                if (entity == "transactioncurrency")
                    return new Entity(entity, id) { ["isocurrencycode"] = id == Usd ? "USD" : "VND" };
                if (Missing) return null!;
                if (FailReadback && Writes.Count > 0) throw new IOException("Readback failed");
                var record = new Entity(entity, id) { RowVersion = Values.ContainsKey("versionnumber") ? null : "123" };
                var isSource = Source != null && id == SourceId;
                if (isSource && DenySource) throw new UnauthorizedAccessException("Cannot read source settings.");
                if (isSource) SourceReads++;
                var values = isSource ? Source! : Rows.GetValueOrDefault(id, Values);
                foreach (var column in columns.Columns)
                    if (values.TryGetValue(column, out var value) && value != null) record[column] = value;
                return record;
            };
            _fake.OnUpdate = Update;
        }

        private void Update(Entity update)
        {
            UpdateAttempts++;
            if (FailUpdate || FailAt == UpdateAttempts) throw new TimeoutException("Simulated timeout");
            Writes.Add(update);
            if (IgnoreUpdate) return;
            var values = Rows.GetValueOrDefault(update.Id, Values);
            foreach (var field in update.Attributes) values[field.Key] = field.Value;
            if (UpdateAttempts == CancelAfterWrite) throw new OperationCanceledException();
            if (!KeepOldBias && update.Contains("timezonecode")) values["timezonebias"] = (int)update["timezonecode"] == 205 ? -420 : 0;
        }

        public Func<QueryBase, EntityCollection?>? ExtraQuery;
        public int SettingsQueries;
        private EntityCollection Query(QueryBase source)
        {
            if (ExtraQuery?.Invoke(source) is { } result) return result;
            if (source is FetchExpression fetch)
            {
                RoleChecks++;
                var admin = Admin || (TeamOnlyAdmin && fetch.Query.Contains("teamroles"));
                return new EntityCollection([new Entity("role") { ["name"] = admin ? "System Administrator" : "Basic User" }]);
            }
            var query = (QueryExpression)source;
            if (query.EntityName == "usersettings")
            {
                SettingsQueries++;
                var ids = query.Criteria.Conditions.Single().Values.Cast<Guid>().ToArray();
                Assert.IsTrue(ids.Length <= 100);
                var records = new EntityCollection();
                if (!Missing)
                    foreach (var id in ids)
                    {
                        var row = new Entity("usersettings", id) { RowVersion = "123" };
                        foreach (var column in query.ColumnSet.Columns)
                            if (Rows.GetValueOrDefault(id, Values).TryGetValue(column, out var value) && value != null) row[column] = value;
                        records.Entities.Add(row);
                    }
                return records;
            }
            if (query.EntityName == "systemuser" && query.Distinct)
            {
                if (query.LinkEntities.Count > 0 && query.ColumnSet.Columns.Count == 1) return new EntityCollection();
                var page = query.PageInfo;
                return new EntityCollection(Rows.Keys.Skip((page.PageNumber - 1) * page.Count).Take(page.Count).Select(Human).ToList())
                    { MoreRecords = Rows.Count > page.PageNumber * page.Count, PagingCookie = "next" };
            }
            if (query.EntityName == "transactioncurrency")
            {
                var state = query.Criteria.Conditions.Single(c => c.AttributeName == "statecode");
                if (query.TopCount == null && Equals(state.Values.Single(), 0))
                {
                    if (query.PageInfo.PageNumber == 1)
                        return new EntityCollection([new Entity("transactioncurrency", Usd) { ["isocurrencycode"] = "USD" }])
                            { MoreRecords = true, PagingCookie = "next" };
                    if (query.PageInfo.PageNumber == 2 && query.PageInfo.PagingCookie == "next")
                        return new EntityCollection([new Entity("transactioncurrency", Vnd) { ["isocurrencycode"] = "VND" }]);
                    throw new InvalidOperationException("Invalid currency page");
                }
                if (!Equals(state.Values.Single(), 0) || query.TopCount != 2) throw new InvalidOperationException("Currency filter");
                var currencySelector = query.Criteria.Conditions.Single(c => c.AttributeName != "statecode").Values.Single();
                if (DuplicateCurrency)
                    return new EntityCollection([new Entity("transactioncurrency", Vnd), new Entity("transactioncurrency", Usd)]);
                var id = Equals(currencySelector, "VND") || Equals(currencySelector, Vnd) ? Vnd :
                    Equals(currencySelector, "USD") || Equals(currencySelector, Usd) ? Usd : Guid.Empty;
                return id == Guid.Empty ? new EntityCollection() : new EntityCollection([new Entity("transactioncurrency", id)]);
            }
            if (query.EntityName == "timezonedefinition")
            {
                var condition = query.Criteria.Conditions.Single();
                if (condition.AttributeName != "retiredorder" || !Equals(condition.Values.Single(), 0))
                    throw new InvalidOperationException("Expected active time zones only.");
                static Entity Zone(int code, string standard, string name, int bias) => new("timezonedefinition")
                {
                    ["timezonecode"] = code, ["standardname"] = standard, ["userinterfacename"] = name, ["bias"] = bias
                };
                var rows = new EntityCollection([Zone(85, "GMT Standard Time", "London", 0),
                    Zone(205, "SE Asia Standard Time", "Bangkok, Hanoi, Jakarta", -420)]);
                if (!OneZone) rows.Entities.Add(Zone(207, "North Asia Standard Time", "Krasnoyarsk", -420));
                return rows;
            }
            if (query.EntityName == "systemuser" && query.TopCount == 101)
            {
                Assert.IsTrue(query.Criteria.Conditions.Any(c => c.AttributeName == "applicationid" && c.Operator == ConditionOperator.Null));
                Assert.IsTrue(query.Criteria.Conditions.Any(c => c.AttributeName == "isdisabled" && Equals(c.Values.Single(), false)));
                Assert.IsTrue(query.LinkEntities.Any(link => link.LinkToEntityName == "teammembership") ||
                    query.Criteria.Conditions.Any(c => c.AttributeName == "businessunitid"));
                var rows = new EntityCollection(Rows.Keys.Select(id => new Entity("systemuser", id)).ToList());
                if (IncludeDisabled)
                {
                    rows.Entities.Add(new Entity("systemuser", Caller) { ["applicationid"] = Guid.NewGuid() });
                    rows.Entities.Add(new Entity("systemuser", Other) { ["isdisabled"] = true });
                }
                return rows;
            }
            if (query.EntityName != "systemuser" || query.TopCount != 2) throw new InvalidOperationException("Invalid identity query");
            var user = new Entity("systemuser", Other) { ["isdisabled"] = Disabled, ["fullname"] = "John", ["internalemailaddress"] = "abc@gmail.com" };
            var app = new Entity("systemuser", Caller) { ["applicationid"] = Guid.NewGuid(), ["isdisabled"] = Disabled, ["fullname"] = "App" };
            var selector = query.Criteria.Conditions.FirstOrDefault()?.Values.Single() ??
                query.Criteria.Filters.Single().Conditions.First().Values.Single();
            if (selector is Guid key && Rows.ContainsKey(key)) return new EntityCollection([new Entity("systemuser", key)]);
            if (Equals(selector, Caller)) return new EntityCollection([app]);
            if (Equals(selector, Other) || Equals(selector, "abc@gmail.com")) return new EntityCollection([user]);
            if (Equals(selector, "duplicate")) return new EntityCollection([app, user]);
            return new EntityCollection();
        }

        private Guid SourceId => SourceIsCaller ? Caller : Other;
        public bool SourceIsCaller;

        public Task<CallToolResult> Call(string? action = null, string payload = "{}", string? target = null) =>
            Tool.InvokeAsync(resource: "user_setting", action: action, target: target, payload: JsonNode.Parse(payload)!.AsObject());

        public Task<CallToolResult> Undo(string path) => Call("undo", JsonSerializer.Serialize(new { backup_path = path }));

        public async Task<CallToolResult> Confirm(string action, string json, bool accept)
        {
            var payload = McpPayload.From(JsonNode.Parse(json)!.AsObject());
            Assert.IsNull(UserSettingsInput.Parse(action, null, payload, out var input));
            return await McpToolInvocation.InvokeAsync(this, null, connection => UserSettingsOperations.RunAsync(
                connection, input, () => Task.FromResult(_workspace), CancellationToken.None, (request, _) =>
                {
                    StringAssert.Contains(request.Message, "sending email on behalf of");
                    return Task.FromResult(new ElicitResult
                    {
                        Action = accept ? "accept" : "decline",
                        Content = accept ? new Dictionary<string, JsonElement>
                        {
                            ["confirmUserSendAs"] = JsonSerializer.SerializeToElement(true)
                        } : null
                    });
                }), CancellationToken.None);
        }

        public void AssertUntouched()
        {
            Assert.AreEqual(0, Writes.Count);
            Assert.AreEqual(0, Backups.Length);
        }

        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Connections);
            return Task.FromResult(new ConnectionBundle(StartupEnvId, _fake.Client, DryRun, Impersonating,
                _fake.Client, _fake.Client, this, null!, null!));
        }

        public string StartupEnvId => "sandbox";
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
        public Uri ConnectedOrgUri => new("https://test.example.invalid");
        public string ConnectedOrgFriendlyName => "Test";
        public string ConnectedOrgUniqueName => "test";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => _org.ToString();
        public void Dispose()
        {
            _fake.Dispose();
            Directory.Delete(_workspace, recursive: true);
        }
    }
}
