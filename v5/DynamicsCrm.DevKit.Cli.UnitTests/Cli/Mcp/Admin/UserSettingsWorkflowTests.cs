#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

public sealed partial class UserSettingsOperationsTests
{
    [TestMethod]
    public async Task BatchRejectsIrreversiblePreviousValues()
    {
        using var p = Batch();
        p.Rows.Values.Last()["paginglimit"] = 99;
        StringAssert.Contains(Error(await p.Call("bulk_set", Bulk(p))), "cannot be restored");
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task SavedSourcePresetsUseOnlySelectedFieldsAndCanBeReused()
    {
        using var p = new Probe();
        p.Source = new() { ["paginglimit"] = 250, ["issendasallowed"] = true };
        Ok(await p.Call("save_preset", Json(new { preset = "sales", source_user = "abc@gmail.com", groups = new[] { "display" } })));
        Ok(await p.Call("apply_preset", Json(new { preset = "sales" })));
        Assert.AreEqual(250, p.Values["paginglimit"]);
        Assert.AreEqual(false, p.Values["issendasallowed"]);
        Assert.AreEqual(1, p.Writes.Single().Attributes.Count);
    }

    [TestMethod]
    public async Task ApplyPresetToOtherNeedsAdminAndConfirmation()
    {
        using var p = new Probe(true);
        var payload = Json(new { preset = "vi-VN", groups = new[] { "currency" } });
        Error(await p.Call("apply_preset", payload, "abc@gmail.com"));
        p.Admin = true;
        p.Decline = true;
        Assert.AreEqual("confirmation_declined", Status(Ok(await p.Call("apply_preset", payload, "abc@gmail.com"))));
        p.AssertUntouched();
        p.Decline = false;
        var applied = Ok(await p.Call("apply_preset", payload, "abc@gmail.com"));
        Assert.AreEqual(p.Vnd, ((EntityReference)p.Values["transactioncurrencyid"]).Id);
        Assert.AreEqual(0, p.Values["currencydecimalprecision"]);
        Assert.AreEqual(1033, p.Values["localeid"]);
        Ok(await p.Undo(Backup(applied)));
    }

    [TestMethod]
    public async Task OverrideReplacesUnavailableBuiltInZoneBeforeResolution()
    {
        using var p = new Probe();
        var payload = Json(new { preset = "ja-JP", overrides = new { time_zone = "Hanoi" } });
        Ok(await p.Call("apply_preset", payload));
        Assert.AreEqual(205, p.Values["timezonecode"]);
        Assert.AreEqual(1041, p.Values["localeid"]);
        Assert.AreEqual(1033, p.Values["uilanguageid"]);
    }

    private static string Json(object data) => JsonSerializer.Serialize(data);
    private static string Backup(JsonElement data) => data.GetProperty("backupPath").GetString()!;
    private static JsonElement Counts(JsonElement data) => data.GetProperty("counts");
    private static string PathOf(JsonElement data) => data.GetProperty("filePath").GetString()!;
    private static string Bulk(Probe p, bool proceed = false) => Json(new { targets = p.Rows.Keys, settings = new { paging_limit = 100 }, continue_on_error = proceed });
    private static Probe Batch(int n = 3)
    {
        var p = new Probe(true) { Admin = true };
        p.AddUsers(n);
        return p;
    }

    [TestMethod]
    [DataRow("vi-VN", 1066, "dd/MM/yyyy", "VND", true)]
    [DataRow("en-US", 1033, "MM/dd/yyyy", "USD", false)]
    [DataRow("en-GB", 2057, "dd/MM/yyyy", "GBP", true)]
    [DataRow("ja-JP", 1041, "yyyy/MM/dd", "JPY", true)]
    [DataRow("ko-KR", 1042, "yyyy-MM-dd", "KRW", true)]
    [DataRow("zh-CN", 2052, "yyyy/MM/dd", "CNY", true)]
    [DataRow("fr-FR", 1036, "dd/MM/yyyy", "EUR", true)]
    [DataRow("de-DE", 1031, "dd.MM.yyyy", "EUR", true)]
    [DataRow("en-AU", 3081, "dd/MM/yyyy", "AUD", false)]
    [DataRow("en-SG", 18441, "dd/MM/yyyy", "SGD", true)]
    public async Task BuiltinCatalogContainsValidatedProfiles(string id, int locale, string format, string iso, bool zone)
    {
        using var p = new Probe();
        var profile = UserSettingsWorkflow.Builtin(id);
        var fields = UserSettingsFiles.Values(profile.Settings);
        Assert.AreEqual(locale, fields["locale_id"]);
        Assert.AreEqual(format, fields["date_format_string"]);
        Assert.AreEqual(iso, fields["transaction_currency_id"]);
        Assert.AreEqual(zone, fields.ContainsKey("time_zone"));
        Assert.IsFalse(profile.DefaultGroups!.Contains("currency"));
        Assert.IsFalse(profile.DefaultGroups!.Contains("language"));
        var list = Ok(await p.Call("list_presets", Json(new { filter = id.ToLowerInvariant() })));
        Assert.AreEqual(1, list.GetProperty("total").GetInt32());
        Assert.AreEqual("builtin", list.GetProperty("presets")[0].GetProperty("type").GetString());
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task ApplyVietnamKeepsLanguageAndCurrencyAndRestores()
    {
        using var p = new Probe();
        Assert.AreEqual(10, Ok(await p.Call("list_presets")).GetProperty("total").GetInt32());
        var payload = Json(new { preset = "vi-VN", overrides = new { paging_limit = 100 } });
        var r = Ok(await p.Call("apply_preset", payload));
        Assert.AreEqual(1066, p.Values["localeid"]);
        Assert.AreEqual(205, p.Values["timezonecode"]);
        Assert.AreEqual(100, p.Values["paginglimit"]);
        Assert.AreEqual(1033, p.Values["uilanguageid"]);
        Assert.AreEqual(p.Usd, ((EntityReference)p.Values["transactioncurrencyid"]).Id);
        Assert.AreEqual("no_changes", Status(Ok(await p.Call("apply_preset", payload))));
        Assert.AreEqual(0, p.Confirmations);
        Assert.AreEqual("restored", Status(Ok(await p.Undo(Backup(r)))));
        Assert.AreEqual(25, p.Values["paginglimit"]);
    }

    [TestMethod]
    public async Task CustomPresetLifecycleProtectsOverwritesAndRestoresPreviousFile()
    {
        using var p = new Probe(true);
        var original = Json(new { preset = "staff", settings = new { paging_limit = 100, time_zone = "Hanoi" } });
        var saved = Ok(await p.Call("save_preset", original));
        var path = saved.GetProperty("path").GetString()!;
        var content = File.ReadAllText(path);
        StringAssert.Contains(content, "SE Asia Standard Time");
        Assert.AreEqual(11, Ok(await p.Call("list_presets")).GetProperty("total").GetInt32());
        Error(await p.Call("save_preset", original));
        var replacement = Json(new { preset = "staff", settings = new { paging_limit = 50 }, overwrite = true });
        p.Decline = true;
        Assert.AreEqual("confirmation_declined", Status(Ok(await p.Call("save_preset", replacement))));
        Assert.AreEqual("confirmation_declined", Status(Ok(await p.Call("delete_preset", Json(new { preset = "staff" })))));
        Assert.AreEqual(content, File.ReadAllText(path));
        p.Decline = false;
        var changed = Ok(await p.Call("save_preset", replacement));
        Assert.AreEqual(content, File.ReadAllText(Backup(changed)));
        Ok(await p.Call("apply_preset", Json(new { preset = "staff" })));
        Assert.AreEqual(50, p.Values["paginglimit"]);
        var deleted = Ok(await p.Call("delete_preset", Json(new { preset = "staff" })));
        Assert.IsFalse(File.Exists(path));
        Assert.IsTrue(File.Exists(Backup(deleted)));
        Assert.AreEqual(4, p.Confirmations);
    }

    [TestMethod]
    [DataRow("save_preset", "vi-VN")]
    [DataRow("delete_preset", "EN-us")]
    [DataRow("save_preset", "../staff")]
    [DataRow("save_preset", "x.json")]
    [DataRow("save_preset", "CON")]
    [DataRow("delete_preset", "com1")]
    [DataRow("apply_preset", "a:b")]
    [DataRow("apply_preset", "missing")]
    [DataRow("delete_preset", "not-found")]
    [DataRow("delete_preset", "")]
    public async Task PresetNamesAndBuiltinsAreProtected(string action, string preset)
    {
        using var p = new Probe(true);
        Error(await p.Call(action, Json(new { preset })));
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("bulk_set", "{}")]
    [DataRow("bulk_set", """{"targets":["a"]}""")]
    [DataRow("bulk_set", """{"targets":["a"],"settings":{"is_send_as_allowed":true} }""")]
    [DataRow("bulk_set", """{"settings":{"paging_limit":50} }""")]
    [DataRow("bulk_set", """{"targets":[],"settings":{"paging_limit":50} }""")]
    [DataRow("bulk_set", """{"targets":["a",null],"settings":{"paging_limit":50} }""")]
    [DataRow("bulk_set", """{"targets":[" "],"settings":{"paging_limit":50} }""")]
    [DataRow("bulk_set", """{"targets":["a"],"continue_on_error":1}""")]
    [DataRow("bulk_set", """{"all_users":true}""")]
    [DataRow("bulk_set", """{"team_id":"bad"}""")]
    [DataRow("bulk_set", """{"business_unit_id":"00000000-0000-0000-0000-000000000000"}""")]
    [DataRow("bulk_copy", """{"targets":["a"]}""")]
    [DataRow("bulk_copy", """{"source_user":"a","targets":["b"],"groups":["email"]}""")]
    [DataRow("bulk_copy", """{"source_user":"a","targets":["b"],"setting_names":["is_send_as_allowed"]}""")]
    [DataRow("apply_preset", """{"preset":"vi-VN","overrides":{"is_send_as_allowed":true} }""")]
    [DataRow("apply_preset", """{"preset":"vi-VN","overrides":{"date_format_code":1} }""")]
    [DataRow("apply_preset", """{"preset":"vi-VN","overrides":null}""")]
    [DataRow("save_preset", """{"preset":"staff","source_user":"a","settings":{"paging_limit":100} }""")]
    [DataRow("save_preset", """{"preset":"staff","settings":{"is_send_as_allowed":false} }""")]
    [DataRow("save_preset", """{"preset":"staff","overwrite":1}""")]
    [DataRow("list_presets", """{"max_records":0}""")]
    [DataRow("list_presets", """{"filter":true}""")]
    [DataRow("import", """{"file_path":"x.json"}""")]
    [DataRow("import", """{"user_mapping":[]}""")]
    [DataRow("import", """{"targets":["a"],"user_mapping":[{"profile":"p","target":"a"}],"file_path":"x.json"}""")]
    [DataRow("import", """{"file_path":"x.json","user_mapping":[{"profile":"a"}]}""")]
    [DataRow("import", """{"file_path":"x.json","profile":"a","user_mapping":[{"profile":"a","target":"a"}]}""")]
    [DataRow("export", """{"include_identity":"yes"}""")]
    [DataRow("export", """{"groups":["unknown"]}""")]
    [DataRow("export", """{"setting_names":["date_format_code"]}""")]
    [DataRow("preview", """{"operation":"export"}""")]
    [DataRow("preview", """{"operation":"preview"}""")]
    [DataRow("preview", """{"operation":"delete_preset"}""")]
    [DataRow("preview", """{"operation":"set","setting":"is_send_as_allowed","value":true}""")]
    [DataRow("preview", """{"operation":"bulk_copy","source_user":"a"}""")]
    [DataRow("preview", """{"operation":"undo","force_undo":true}""")]
    [DataRow("undo", """{"targets":[],"backup_path":"manifest.json"}""")]
    public async Task P3InvalidPayloadDoesNotConnect(string action, string payload)
    {
        using var p = new Probe();
        Error(await p.Call(action, payload));
        Assert.AreEqual(0, p.Connections);
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(20)]
    [DataRow(21)]
    [DataRow(100)]
    public async Task BulkRoundtripWithOneConfirmationAndReversibleManifest(int count)
    {
        using var p = Batch(count);
        if (count > 20) p.TypedCount = count.ToString();
        var data = Ok(await p.Call("bulk_set", Bulk(p)));
        Assert.AreEqual(count, Counts(data).GetProperty("updated").GetInt32());
        Assert.AreEqual(Math.Min(20, count), data.GetProperty("items").GetArrayLength());
        Assert.AreEqual(count, p.Writes.Count);
        var path = Backup(data);
        Assert.IsTrue(File.Exists(path));
        Assert.AreEqual(count + 2, p.Backups.Length);
        Assert.AreEqual("no_changes", Status(Ok(await p.Call("bulk_set", Bulk(p)))));
        var peek = Ok(await p.Call("preview", Json(new { operation = "undo", backup_path = path })));
        Assert.AreEqual(count, Counts(peek).GetProperty("totalChanges").GetInt32());
        Assert.AreEqual(1, p.Confirmations);
        var undo = Ok(await p.Undo(path));
        Assert.AreEqual(count, Counts(undo).GetProperty("restored").GetInt32());
        Assert.IsTrue(p.Rows.Values.All(v => Equals(v["paginglimit"], 25)));
        Assert.AreEqual("no_changes", Status(Ok(await p.Undo(path))));
        Assert.AreEqual(2, p.Confirmations);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BulkStopsOrContinuesOnTimeoutAndUndoReconciles(bool proceed)
    {
        using var p = Batch();
        p.FailAt = 2;
        var r = await p.Call("bulk_set", Bulk(p, proceed));
        Assert.IsTrue(r.IsError);
        var data = r.StructuredContent!.Value;
        Assert.AreEqual("partial_success", Status(data));
        Assert.AreEqual(1, Counts(data).GetProperty("failed").GetInt32());
        Assert.AreEqual(proceed ? 3 : 2, p.UpdateAttempts);
        Assert.AreEqual(proceed ? 0 : 1, Counts(data).GetProperty("pending").GetInt32());
        Assert.AreEqual(proceed ? 2 : 1, Counts(Ok(await p.Undo(Backup(data)))).GetProperty("restored").GetInt32());
        Assert.IsTrue(p.Rows.Values.All(v => Equals(v["paginglimit"], 25)));
    }

    [TestMethod]
    [DataRow("team_id")]
    [DataRow("business_unit_id")]
    public async Task GroupFiltersRespectBoundariesAndLimit(string selector)
    {
        using var p = Batch();
        p.IncludeDisabled = true;
        var data = new JsonObject { [selector] = Guid.NewGuid(), ["preset"] = "vi-VN" };
        var applied = Ok(await p.Call("apply_preset", data.ToJsonString()));
        Assert.AreEqual(3, Counts(applied).GetProperty("updated").GetInt32());
        p.AddUsers(98);
        Error(await p.Call("apply_preset", data.ToJsonString()));
        Assert.AreEqual(3, p.Writes.Count);
    }

    [TestMethod]
    [DataRow("decline")]
    [DataRow("missing")]
    [DataRow("bad_count")]
    [DataRow("revoked")]
    [DataRow("team_only")]
    [DataRow("too_many")]
    [DataRow("mixed")]
    [DataRow("read_only")]
    [DataRow("missing_row")]
    public async Task BulkBlockedBeforeBackup(string reason)
    {
        using var p = new Probe(reason != "missing") { Admin = reason != "team_only", TeamOnlyAdmin = true,
            Decline = reason == "decline", Revoke = reason == "revoked", ReadOnly = reason == "read_only", Missing = reason == "missing_row" };
        p.AddUsers(reason == "too_many" ? 101 : reason == "bad_count" ? 21 : 2);
        if (reason == "bad_count") p.TypedCount = "20";
        var result = await p.Call("bulk_set", Bulk(p), reason == "mixed" ? "abc@gmail.com" : null);
        if (reason is "decline" or "missing" or "bad_count")
        {
            var blocked = Ok(result);
            Assert.IsFalse(blocked.GetProperty("executed").GetBoolean());
            Assert.AreEqual(reason switch { "decline" => "confirmation_declined", "missing" => "confirmation_unavailable",
                _ => "confirmation_text_mismatch" }, Status(blocked));
        }
        else if (reason == "revoked") StringAssert.Contains(Error(result), "System Administrator");
        else Error(result);
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task InvalidUserInHundredStopsAllWritesBeforeConfirmation()
    {
        using var p = Batch(99);
        var payload = Json(new { targets = p.Rows.Keys.Select(id => id.ToString()).Append("unknown"), settings = new { paging_limit = 50 } });
        Error(await p.Call("bulk_set", payload));
        p.AssertUntouched();
        Assert.AreEqual(0, p.Confirmations);
    }

    [TestMethod]
    public async Task BulkCopyReadsOnceDeduplicatesAndSkipsSource()
    {
        using var p = Batch();
        p.Source = new() { ["paginglimit"] = 75 };
        var payload = Json(new { targets = p.Rows.Keys.Append(p.Other).Append(p.Rows.Keys.First()), source_user = "abc@gmail.com", groups = new[] { "display" } });
        var data = Ok(await p.Call("bulk_copy", payload));
        Assert.AreEqual(1, p.SourceReads);
        Assert.AreEqual(1, Counts(data).GetProperty("duplicates").GetInt32());
        Assert.AreEqual(1, Counts(data).GetProperty("skipped").GetInt32());
        Assert.AreEqual(3, p.Writes.Count);
        Assert.IsTrue(p.Rows.Values.All(v => Equals(v["paginglimit"], 75)));
        Ok(await p.Undo(Backup(data)));
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("tampered")]
    [DataRow("manifest")]
    [DataRow("revoked")]
    [DataRow("conflict")]
    [DataRow("outsider")]
    [DataRow("another_org")]
    public async Task BulkUndoRejectsInvalidBackupBeforeWriting(string reason)
    {
        using var p = Batch();
        var path = Backup(Ok(await p.Call("bulk_set", Bulk(p))));
        var child = p.Backups.Last(f => f.EndsWith("-bulk_set.json", StringComparison.Ordinal));
        if (reason == "missing") File.Delete(child);
        if (reason == "tampered") File.AppendAllText(child, " ");
        if (reason == "manifest") File.WriteAllText(path, File.ReadAllText(path).Replace("updated", "pending"));
        if (reason == "revoked") p.Admin = false;
        if (reason == "conflict") p.Rows.Values.Last()["paginglimit"] = 75;
        if (reason == "another_org")
        {
            using var other = Batch();
            var copy = Path.Combine(other.Workspace, "manifest.json");
            File.Copy(path, copy);
            Error(await other.Undo(copy));
            Assert.AreEqual(0, other.Writes.Count);
        }
        else if (reason == "outsider") Error(await p.Call("undo", Json(new { backup_path = path, targets = new[] { p.Caller } })));
        else Error(await p.Undo(path));
        Assert.AreEqual(3, p.Writes.Count);
    }

    [TestMethod]
    public async Task PartialUndoRestoresSelectedUserOnly()
    {
        using var p = Batch();
        var path = Backup(Ok(await p.Call("bulk_set", Bulk(p))));
        var user = p.Rows.Keys.First();
        Ok(await p.Call("undo", Json(new { backup_path = path, targets = new[] { user } })));
        Assert.AreEqual(25, p.Rows[user]["paginglimit"]);
        Assert.AreEqual(2, Counts(Ok(await p.Undo(path))).GetProperty("restored").GetInt32());
    }

    [TestMethod]
    public async Task PortableExportAndImportResolveCurrencyAndTimeZoneAtDestination()
    {
        using var source = new Probe();
        source.Values["timezonecode"] = 205;
        source.Values["transactioncurrencyid"] = new EntityReference("transactioncurrency", source.Vnd);
        var path = PathOf(Ok(await source.Call("export", Json(new { groups = new[] { "timezone", "currency" } }), "abc@gmail.com")));
        var content = File.ReadAllText(path);
        StringAssert.Contains(content, "SE Asia Standard Time");
        StringAssert.Contains(content, "VND");
        Assert.IsFalse(content.Contains(source.Vnd.ToString()));
        Assert.IsFalse(content.Contains("abc@gmail.com"));
        using var dest = new Probe(true);
        var local = Path.Combine(dest.Workspace, "template.json");
        File.Copy(path, local);
        var args = Json(new { file_path = local });
        var data = Ok(await dest.Call("import", args, dest.Caller.ToString()));
        Assert.AreEqual(205, dest.Values["timezonecode"]);
        Assert.AreEqual(dest.Vnd, ((EntityReference)dest.Values["transactioncurrencyid"]).Id);
        Assert.AreEqual(1, dest.Confirmations);
        Ok(await dest.Undo(Backup(data)));
        Assert.AreEqual(dest.Usd, ((EntityReference)dest.Values["transactioncurrencyid"]).Id);
        Assert.AreEqual(85, dest.Values["timezonecode"]);
        Error(await dest.Call("import", Json(new { file_path = Backup(data) }), dest.Caller.ToString()));
        Error(await dest.Undo(local));
    }

    [TestMethod]
    public async Task ExportIdentityRequiresConfirmationAndNoOverwrite()
    {
        using var p = new Probe(true) { Admin = true, Decline = true };
        var json = Json(new { targets = new[] { "abc@gmail.com" }, include_identity = true, output_path = "team.json" });
        Assert.AreEqual("confirmation_declined", Status(Ok(await p.Call("export", json))));
        p.AssertUntouched();
        p.Decline = false;
        var path = PathOf(Ok(await p.Call("export", json)));
        StringAssert.Contains(File.ReadAllText(path), "abc@gmail.com");
        Error(await p.Call("export", json));
        Assert.AreEqual(2, p.Confirmations);
    }

    [TestMethod]
    public async Task ImportMappingExplicitTargetsAndSelectedFields()
    {
        using var p = Batch(2);
        var first = p.Rows.First();
        var last = p.Rows.Last();
        first.Value["paginglimit"] = 75;
        first.Value["showweeknumber"] = true;
        var file_path = PathOf(Ok(await p.Call("export", Json(new { targets = p.Rows.Keys, groups = new[] { "display", "calendar" } }))));
        var mapping = new[] { new { profile = "user-001", target = last.Key }, new { profile = "user-002", target = first.Key } };
        Error(await p.Call("import", Json(new { file_path, user_mapping = new[] { mapping[0], mapping[0] } })));
        Error(await p.Call("import", Json(new { file_path }), first.Key.ToString()));
        Assert.AreEqual(0, p.Writes.Count);
        var imported = Ok(await p.Call("import", Json(new { file_path, user_mapping = mapping, groups = new[] { "display" } })));
        Assert.AreEqual(2, Counts(imported).GetProperty("updated").GetInt32());
        Assert.AreEqual(75, last.Value["paginglimit"]);
        Assert.AreEqual(25, first.Value["paginglimit"]);
        Assert.AreEqual(false, last.Value["showweeknumber"]);
        Ok(await p.Undo(Backup(imported)));
        Assert.AreEqual(75, first.Value["paginglimit"]);
    }

    [TestMethod]
    [DataRow("version")]
    [DataRow("kind")]
    [DataRow("unknown")]
    [DataRow("send_as")]
    [DataRow("legacy")]
    [DataRow("bad_number")]
    [DataRow("currency_guid")]
    [DataRow("currency_missing")]
    [DataRow("currency_duplicate")]
    [DataRow("language")]
    [DataRow("timezone")]
    [DataRow("timezone_partial")]
    [DataRow("timezone_numeric")]
    [DataRow("empty")]
    [DataRow("size")]
    [DataRow("duplicated")]
    [DataRow("too_many")]
    [DataRow("no_profile")]
    [DataRow("invalid_json")]
    [DataRow("duplicate_property")]
    public async Task InvalidImportFilesNeverMutate(string reason)
    {
        using var p = new Probe(true);
        var file_path = PathOf(Ok(await p.Call("export")));
        var json = JsonNode.Parse(File.ReadAllText(file_path))!;
        var profiles = json["profiles"]!.AsArray();
        profiles[0]!["settings"] = new JsonObject { ["paging_limit"] = 100 };
        var settings = profiles[0]!["settings"]!.AsObject();
        switch (reason)
        {
            case "version": json["schemaVersion"] = 2; break;
            case "kind": json["kind"] = "user_settings_preset"; break;
            case "unknown": settings["unknown"] = true; break;
            case "send_as": settings["is_send_as_allowed"] = true; break;
            case "legacy": settings["date_format_code"] = 1; break;
            case "bad_number": settings["paging_limit"] = 99; break;
            case "currency_guid": settings["transaction_currency_id"] = p.Usd; break;
            case "currency_missing": settings["transaction_currency_id"] = "ZZZ"; break;
            case "currency_duplicate": p.DuplicateCurrency = true; settings["transaction_currency_id"] = "VND"; break;
            case "language": settings["ui_language_id"] = 9999; break;
            case "timezone": settings["time_zone"] = "missing"; break;
            case "timezone_partial": settings["time_zone"] = "Hanoi"; break;
            case "timezone_numeric": settings["time_zone"] = 205; break;
            case "empty": settings.Clear(); break;
            case "duplicated": profiles.Add(profiles[0]!.DeepClone()); break;
            case "too_many":
                for (var i = 0; i < 100; i++) profiles.Add(new JsonObject { ["key"] = i.ToString(), ["settings"] = settings.DeepClone() });
                break;
            case "no_profile": profiles.Clear(); break;
        }
        var text = reason switch
        {
            "invalid_json" => "{",
            "size" => new string(' ', 5 * 1024 * 1024 + 1),
            "duplicate_property" => json.ToJsonString().Replace("\"paging_limit\":100", "\"paging_limit\":50,\"paging_limit\":100"),
            _ => json.ToJsonString()
        };
        File.WriteAllText(file_path, text);
        Error(await p.Call("import", Json(new { file_path, profile = "user-001" }), p.Caller.ToString()));
        Assert.AreEqual(0, p.Confirmations);
        Assert.AreEqual(0, p.UpdateAttempts);
        Assert.AreEqual(1, p.Backups.Length);
    }

    [TestMethod]
    [DataRow("set")]
    [DataRow("copy")]
    [DataRow("bulk_set")]
    [DataRow("bulk_copy")]
    [DataRow("apply_preset")]
    [DataRow("import")]
    [DataRow("undo")]
    public async Task PreviewNeverWritesOrConfirms(string operation)
    {
        using var p = Batch(2);
        p.Source = new() { ["paginglimit"] = 75 };
        var args = new JsonObject { ["operation"] = operation };
        string? target = null;
        if (operation is "set" or "bulk_set") args["settings"] = new JsonObject { ["paging_limit"] = 100 };
        if (operation is "bulk_set" or "bulk_copy") args["targets"] = JsonSerializer.SerializeToNode(p.Rows.Keys);
        if (operation is "copy" or "bulk_copy")
        {
            args["source_user"] = p.Other;
            args["groups"] = new JsonArray("display");
            if (operation == "copy") target = p.Caller.ToString();
        }
        if (operation == "apply_preset") args["preset"] = "vi-VN";
        if (operation == "import")
        {
            args["file_path"] = PathOf(Ok(await p.Call("export", """{"groups":["display"]}""", "abc@gmail.com")));
            target = p.Caller.ToString();
        }
        if (operation == "undo")
            args["backup_path"] = Backup(Ok(await p.Call("set", """{"setting":"paging_limit","value":50}""")));
        var writes = p.UpdateAttempts;
        var files = p.Backups.Length;
        var preview = Ok(await p.Call("preview", args.ToJsonString(), target));
        Assert.AreEqual("preview", Status(preview));
        Assert.IsTrue(Counts(preview).GetProperty("totalChanges").GetInt32() > 0);
        Assert.AreEqual(files, p.Backups.Length);
        Assert.AreEqual(writes, p.UpdateAttempts);
        Assert.AreEqual(0, p.Confirmations);
    }

    [TestMethod]
    [DataRow("export")]
    [DataRow("save_preset")]
    [DataRow("apply_preset")]
    [DataRow("bulk_set")]
    public async Task DryRunSuppressesFileAndDataMutations(string action)
    {
        using var p = Batch();
        p.DryRun = true;
        var payload = action switch
        {
            "save_preset" => """{"preset":"sample"}""",
            "apply_preset" => """{"preset":"vi-VN"}""",
            "bulk_set" => Bulk(p),
            _ => "{}"
        };
        Assert.AreEqual("not_executed", Status(Ok(await p.Call(action, payload))));
        Assert.AreEqual(0, p.Confirmations);
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("../file.json")]
    [DataRow("file.xml")]
    [DataRow("folder/../../outside.json")]
    public async Task OnlyJsonPathsInsideTheWorkspaceAreAccepted(string path)
    {
        using var p = new Probe();
        Error(await p.Call("export", Json(new { output_path = path })));
        Error(await p.Call("import", Json(new { file_path = path }), p.Caller.ToString()));
        p.AssertUntouched();
    }

    [TestMethod]
    public async Task InterruptedBatchReconcilesUnconfirmedWritesFromManifest()
    {
        using var p = Batch();
        p.CancelAfterWrite = 2;
        var run = await p.Call("bulk_set", Bulk(p));
        Assert.IsTrue(run.IsError);
        var data = run.StructuredContent!.Value;
        Assert.AreEqual("partial_success", Status(data));
        var path = Backup(data);
        StringAssert.Contains(File.ReadAllText(path), "in_progress");
        Assert.AreEqual(1, Counts(data).GetProperty("uncertain").GetInt32());
        Assert.AreEqual(2, Counts(Ok(await p.Undo(path))).GetProperty("restored").GetInt32());
        Assert.IsTrue(p.Rows.Values.All(v => Equals(v["paginglimit"], 25)));
    }

    [TestMethod]
    public async Task ConcurrentEditsAfterConfirmationAreNeverOverwritten()
    {
        using var p = Batch();
        p.DuringConfirmation = () => p.Rows.Values.First()["paginglimit"] = 250;
        var result = await p.Call("bulk_set", Bulk(p));
        Assert.IsTrue(result.IsError);
        Assert.AreEqual(250, p.Rows.Values.First()["paginglimit"]);
        Assert.AreEqual(0, p.UpdateAttempts);
        Assert.AreEqual(1, Counts(result.StructuredContent!.Value).GetProperty("blockedUsers").GetInt32());
    }

    [TestMethod]
    public async Task ContinueAfterInvalidIdentityAndRestoreValidUsers()
    {
        using var p = Batch();
        var targets = p.Rows.Keys.Select(id => id.ToString()).Append("missing");
        var result = await p.Call("bulk_set", Json(new { targets, continue_on_error = true, settings = new { paging_limit = 50 } }));
        Assert.IsTrue(result.IsError);
        var data = result.StructuredContent!.Value;
        Assert.AreEqual(3, Counts(data).GetProperty("updated").GetInt32());
        Assert.AreEqual(1, Counts(data).GetProperty("blockedUsers").GetInt32());
        Ok(await p.Undo(Backup(data)));
    }
}
