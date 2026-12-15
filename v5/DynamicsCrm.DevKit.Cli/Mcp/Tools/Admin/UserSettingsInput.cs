#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed class UserSettingsInput(string action)
{
    internal static readonly Dictionary<string, string> Columns = new()
    {
        ["time_zone"] = "timezonecode",
        ["date_format_string"] = "dateformatstring",
        ["date_format_code"] = "dateformatcode",
        ["date_separator"] = "dateseparator",
        ["long_date_format_code"] = "longdateformatcode",
        ["time_format_string"] = "timeformatstring",
        ["time_separator"] = "timeseparator",
        ["am_symbol"] = "amdesignator",
        ["pm_symbol"] = "pmdesignator",
        ["locale_id"] = "localeid",
        ["ui_language_id"] = "uilanguageid",
        ["help_language_id"] = "helplanguageid",
        ["paging_limit"] = "paginglimit",
        ["default_pane"] = "homepagearea",
        ["default_tab"] = "homepagesubarea",
        ["advanced_find_mode"] = "advancedfindstartupmode",
        ["default_search_experience"] = "defaultsearchexperience",
        ["enable_high_contrast"] = "useimagestrips",
        ["country_code_prefixing_enabled"] = "isdefaultcountrycodecheckenabled",
        ["default_country_code"] = "defaultcountrycode",
        ["report_script_errors"] = "reportscripterrors",
        ["currency_format_code"] = "currencyformatcode",
        ["currency_decimal_precision"] = "currencydecimalprecision",
        ["negative_currency_format_code"] = "negativecurrencyformatcode",
        ["number_separator"] = "numberseparator",
        ["decimal_symbol"] = "decimalsymbol",
        ["number_group_format"] = "numbergroupformat",
        ["negative_format_code"] = "negativeformatcode",
        ["transaction_currency_id"] = "transactioncurrencyid",
        ["workday_start_time"] = "workdaystarttime",
        ["workday_stop_time"] = "workdaystoptime",
        ["show_week_number"] = "showweeknumber",
        ["default_calendar_view"] = "defaultcalendarview",
        ["is_send_as_allowed"] = "issendasallowed"
    };
    internal static readonly int[] PageSizes = [25, 50, 75, 100, 250];
    internal static readonly string[] NumberSeparators = [",", ".", " "];
    internal static readonly string[] WritableKeys = Columns.Keys.ToArray();
    internal static bool IsLookup(string action) =>
        action is "list_timezones" or "list_currencies" or "list_languages" or "list_locales";
    internal UserSettingsSelection? Selection { get; private set; }
    internal string Action { get; } = action;
    internal string? Target { get; private init; }
    internal string? UserId { get; private init; }
    internal string? BackupPath { get; private init; }
    internal string? Filter { get; private init; }
    internal int MaxRecords { get; private set; } = 50;
    internal Dictionary<string, object?> Values { get; } = new();
    internal bool AutoSynced { get; private set; }
    internal bool AutoSyncedDateFormatCode { get; private set; }

    internal static CallToolResult? Parse(string action, string? target, McpPayload payload, out UserSettingsInput input)
    {
        string? Text(string key) => payload.GetJsonElement(key) is { ValueKind: JsonValueKind.String } value
            ? value.GetString()!.Trim() : null;

        input = new(action)
        {
            Target = target?.Trim(),
            UserId = Text("user_id"),
            BackupPath = Text("backup_path"),
            Filter = Text("filter")
        };
        if (action == "undo")
            return string.IsNullOrEmpty(input.BackupPath) ? McpToolResults.Error("payload.backup_path is required for user_setting undo.") : null;
        if (IsLookup(action))
        {
            if (payload.HasKey("filter") && input.Filter == null)
                return McpToolResults.Error("payload.filter must be a string.");
            if (payload.HasKey("max_records"))
            {
                if (payload.GetJsonElement("max_records") is not { ValueKind: JsonValueKind.Number } max ||
                    !max.TryGetInt32(out var limit) || limit < 1)
                    return McpToolResults.Error("payload.max_records must be a positive integer.");
                input.MaxRecords = limit;
            }
            return null;
        }

        if (input.Target == "" || (payload.HasKey("user_id") && string.IsNullOrEmpty(input.UserId)) ||
            new[] { input.Target, input.UserId }.Any(s => Guid.TryParse(s, out var id) && id == Guid.Empty))
            return McpToolResults.Error("Supply a non-empty user GUID, email or domain name. Omit both selectors for the current user.");
        if (action == "detail") return null;
        if (action is "copy" or "compare")
        {
            if (input.Target == null) return McpToolResults.Error($"An explicit target is required for user_setting {action}.");
            var error = UserSettingsSelection.Parse(payload, Text("source_user"), out var selection);
            input.Selection = selection;
            return error;
        }

        if (payload.HasKey("settings"))
        {
            if (payload.HasKey("setting") || payload.HasKey("value") ||
                payload.GetJsonElement("settings") is not { ValueKind: JsonValueKind.Object } settings || !settings.EnumerateObject().Any())
                return McpToolResults.Error("Supply a non-empty payload.settings object without setting or value.");
            foreach (var property in settings.EnumerateObject())
                if (input.Add(property.Name, property.Value) is { } error) return error;
        }
        else
        {
            if (Text("setting") is not { Length: > 0 } key || payload.GetJsonElement("value") is not { } value)
                return McpToolResults.Error("Supply payload.settings or both payload.setting and payload.value.");
            if (input.Add(key, value) is { } error) return error;
        }

        var sync = payload.GetJsonElement("sync_date_separator");
        if (payload.HasKey("sync_date_separator") &&
            (sync is not { ValueKind: JsonValueKind.True or JsonValueKind.False } || !input.Values.ContainsKey("date_format_string")))
            return McpToolResults.Error("sync_date_separator requires a Boolean and date_format_string.");
        if (input.Values.TryGetValue("date_format_string", out var pattern))
        {
            var expectedCode = RegionalSettingValidation.DateFormatCodeForPattern((string)pattern!);
            input.AutoSyncedDateFormatCode = input.Values.TryAdd("date_format_code", expectedCode);
            if (!Equals(input.Values["date_format_code"], expectedCode))
                return McpToolResults.Error("date_format_code conflicts with date_format_string.",
                    $"Omit date_format_code to auto-sync it, or pass {expectedCode} (0=YMD, 1=DMY, 2=MDY).");
            if (sync?.ValueKind != JsonValueKind.False)
            {
                var separator = RegionalSettingValidation.DateSeparators.Single(((string)pattern!).Contains);
                input.AutoSynced = input.Values.TryAdd("date_separator", separator);
                if (!Equals(input.Values["date_separator"], separator))
                    return McpToolResults.Error("date_separator conflicts with date_format_string.", "Use a matching separator or explicitly disable sync_date_separator.");
            }
        }
        return null;
    }

    private CallToolResult? Add(string key, JsonElement value)
    {
        if (!Columns.ContainsKey(key))
            return McpToolResults.Error($"Unknown or read-only user setting '{key}'.", $"Writable keys: {string.Join(", ", WritableKeys)}.");
        var parsed = ReadValue(key, value);
        if (parsed == null || !Values.TryAdd(key, parsed))
            return McpToolResults.Error($"Invalid or duplicate value for '{key}'.", "Check the type and case-sensitive formats in instructions_for_manage_admin, section user_setting.");
        return null;
    }

    internal static object? ReadValue(string key, JsonElement value)
    {
        if (key is "show_week_number" or "is_send_as_allowed" or "enable_high_contrast" or "country_code_prefixing_enabled"
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return value.GetBoolean();
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return key switch
            {
                "time_zone" => number,
                "paging_limit" when PageSizes.Contains(number) => number,
                "advanced_find_mode" when number is 1 or 2 => number,
                "default_search_experience" when number is >= 0 and <= 3 => number,
                "report_script_errors" when number is >= 1 and <= 3 => number,
                "default_calendar_view" when number is >= 0 and <= 2 => number,
                "currency_format_code" when number is >= 0 and <= 3 => number,
                "currency_decimal_precision" when number is >= 0 and <= 4 => number,
                "negative_format_code" when number is >= 0 and <= 4 => number,
                "negative_currency_format_code" when number is >= 0 and <= 15 => number,
                "date_format_code" when number >= 0 => number,
                "long_date_format_code" when number >= 0 => number,
                "locale_id" when RegionalSettingValidation.TryValidateLocaleId(number, out _) => number,
                "ui_language_id" or "help_language_id" when number > 0 => number,
                _ => null
            };
        if (value.ValueKind != JsonValueKind.String) return null;
        var text = value.GetString()!;
        if (key == "transaction_currency_id")
        {
            text = text.Trim();
            if (Guid.TryParse(text, out var id)) return id == Guid.Empty ? null : id;
            return text.Length == 3 && text.All(char.IsAsciiLetter) ? text.ToUpperInvariant() : null;
        }
        return key switch
        {
            "number_separator" or "decimal_symbol" when NumberSeparators.Contains(text) => text,
            "number_group_format" when RegionalSettingValidation.TryValidateNumberGroupFormat(text) => text,
            "am_symbol" or "pm_symbol" or "default_pane" or "default_tab" when !text.Any(char.IsControl) => text,
            "default_country_code" when !text.Any(char.IsControl) && text.Trim().Length <= 10 => text.Trim(),
            "workday_start_time" or "workday_stop_time" when TryWorkdayTime(text, out _) => text,
            "time_zone" when !string.IsNullOrWhiteSpace(text) => text.Trim(),
            "date_format_string" when RegionalSettingValidation.DateFormats.Contains(text) => text,
            "date_separator" when RegionalSettingValidation.DateSeparators.Contains(text) => text,
            "time_format_string" when RegionalSettingValidation.TimeFormats.Contains(text) => text,
            "time_separator" when RegionalSettingValidation.TimeSeparators.Contains(text) => text,
            _ => null
        };
    }

    internal static bool TryWorkdayTime(string? text, out TimeOnly time) =>
        TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
}
