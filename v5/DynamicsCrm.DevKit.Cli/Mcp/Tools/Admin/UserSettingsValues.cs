#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal static class UserSettingsValues
{
    internal static AttributeTypeCode ExpectedType(string key) => key switch
    {
        "time_zone" or "locale_id" or "ui_language_id" or "help_language_id" or "paging_limit"
            or "currency_format_code" or "currency_decimal_precision"
            or "negative_format_code" or "negative_currency_format_code" or "date_format_code" or "long_date_format_code"
            or "advanced_find_mode" or "default_calendar_view" => AttributeTypeCode.Integer,
        "report_script_errors" or "default_search_experience" => AttributeTypeCode.Picklist,
        "show_week_number" or "is_send_as_allowed" or "enable_high_contrast"
            or "country_code_prefixing_enabled" => AttributeTypeCode.Boolean,
        "transaction_currency_id" => AttributeTypeCode.Lookup,
        _ => AttributeTypeCode.String
    };

    // Compare and back up lookup IDs only. EntityReference.Name is optional and may change.
    internal static object? Read(Entity? row, string key)
    {
        var value = row?.GetAttributeValue<object>(UserSettingsInput.Columns[key]);
        if (value == null) return null;
        if (key == "enable_high_contrast" && value is bool useImageStrips)
            return !useImageStrips;
        if (value is OptionSetValue option)
            return option.Value;
        if (key != "transaction_currency_id") return value;
        if (value is EntityReference currency && currency.LogicalName == "transactioncurrency" && currency.Id != Guid.Empty)
            return currency.Id;
        throw new InvalidOperationException("Unexpected transactioncurrencyid lookup on usersettings.");
    }

    internal static object? ToDataverse(string key, object? value) => (key, value) switch
    {
        ("transaction_currency_id", Guid id) => new EntityReference("transactioncurrency", id),
        ("report_script_errors" or "default_search_experience", int code) => new OptionSetValue(code),
        ("enable_high_contrast", bool highContrast) => !highContrast,
        _ => value
    };

    internal static CallToolResult? ResolveCurrency(IOrganizationService orgService, Dictionary<string, object?> desired)
    {
        if (!desired.TryGetValue("transaction_currency_id", out var selector) || selector == null) return null;
        var query = new QueryExpression("transactioncurrency")
        {
            ColumnSet = new ColumnSet("transactioncurrencyid"),
            TopCount = 2
        };
        query.Criteria.AddCondition(selector is Guid ? "transactioncurrencyid" : "isocurrencycode",
            ConditionOperator.Equal, selector);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        var rows = orgService.RetrieveMultiple(query).Entities;
        if (rows.Count != 1 || rows[0].Id == Guid.Empty || (selector is Guid expected && expected != rows[0].Id))
            return McpToolResults.Error($"Expected exactly one active transaction currency for '{selector}'.",
                "Supply an active transactioncurrency GUID or a unique three-letter ISO code.");
        desired["transaction_currency_id"] = rows[0].Id;
        return null;
    }

    internal static void IncludePairedColumns(ColumnSet columns)
    {
        void IncludePair(string first, string second)
        {
            if (columns.Columns.Contains(first) && !columns.Columns.Contains(second)) columns.AddColumn(second);
            else if (columns.Columns.Contains(second) && !columns.Columns.Contains(first)) columns.AddColumn(first);
        }
        IncludePair("numberseparator", "decimalsymbol");
        IncludePair("workdaystarttime", "workdaystoptime");
        if (columns.Columns.Contains("dateformatstring") || columns.Columns.Contains("dateformatcode") || columns.Columns.Contains("localeid"))
        {
            if (!columns.Columns.Contains("dateformatstring")) columns.AddColumn("dateformatstring");
            if (!columns.Columns.Contains("dateformatcode")) columns.AddColumn("dateformatcode");
            if (!columns.Columns.Contains("localeid")) columns.AddColumn("localeid");
        }
    }

    internal static CallToolResult? ResolveAndValidateDateFormat(Entity before, Dictionary<string, object?> desired, out bool autoSyncedDateFormatCode)
    {
        autoSyncedDateFormatCode = false;
        var hasPattern = desired.TryGetValue("date_format_string", out var patternObj) && patternObj is string dateFormat && !string.IsNullOrWhiteSpace(dateFormat);
        var hasCode = desired.TryGetValue("date_format_code", out var codeObj) && codeObj is int;
        if (!hasPattern && !hasCode)
            return null;

        var lcidObj = desired.TryGetValue("locale_id", out var l) ? l : Read(before, "locale_id");
        if (lcidObj is not int lcid || !RegionalSettingValidation.TryValidateLocaleId(lcid, out var culture) || culture == null)
            return null;

        if (hasPattern)
        {
            var requestedFormat = (string)patternObj!;
            if (!RegionalSettingValidation.TryResolveDateFormatCode(lcid, requestedFormat, out var expectedCode, out var supported))
            {
                var supportedList = string.Join(", ", supported.Select((p, idx) => $"'{p}' (code {idx})"));
                var suggested = RegionalSettingValidation.SuggestedLocalesForDateFormat(requestedFormat);
                var hint = string.IsNullOrEmpty(suggested)
                    ? $"Choose one of the supported formats for locale_id {lcid} ({culture.Name}): {supportedList}."
                    : $"Choose a supported format for locale_id {lcid} ({culture.Name}) [{supportedList}], or also set a compatible locale_id in the same call (e.g. {suggested}) / use apply_preset.";
                return McpToolResults.Error(
                    $"date_format_string '{requestedFormat}' is not supported by locale_id {lcid} ({culture.Name}). Supported formats: {supportedList}.",
                    hint);
            }

            if (hasCode)
            {
                if (!Equals(codeObj, expectedCode))
                    return McpToolResults.Error(
                        $"date_format_code {codeObj} conflicts with date_format_string '{requestedFormat}' for locale_id {lcid} ({culture.Name}).",
                        $"Omit date_format_code to auto-sync it, or pass date_format_code={expectedCode}.");
            }
            else
            {
                desired["date_format_code"] = expectedCode;
                autoSyncedDateFormatCode = true;
            }
            return null;
        }

        var requestedCode = (int)codeObj!;
        if (!RegionalSettingValidation.TryResolveDateFormatPattern(lcid, requestedCode, out _, out var allPatterns))
        {
            var supportedList = string.Join(", ", allPatterns.Select((p, idx) => $"{idx}='{p}'"));
            return McpToolResults.Error(
                $"date_format_code {requestedCode} is out of range for locale_id {lcid} ({culture.Name}).",
                $"Valid codes for {culture.Name} ({lcid}): {supportedList}.");
        }
        return null;
    }

    internal static CallToolResult? ValidatePairs(Entity before, Dictionary<string, object?> desired, bool undo)
    {
        object? Merged(string key) => desired.TryGetValue(key, out var value) ? value : Read(before, key);

        if ((desired.ContainsKey("number_separator") || desired.ContainsKey("decimal_symbol")) &&
            Equals(Merged("number_separator"), Merged("decimal_symbol")))
            return McpToolResults.Error("number_separator and decimal_symbol must be different.",
                "Supply both settings together to swap them.");

        if (!desired.ContainsKey("workday_start_time") && !desired.ContainsKey("workday_stop_time")) return null;
        var start = Merged("workday_start_time") as string;
        var stop = Merged("workday_stop_time") as string;
        // Both columns are optional in Dataverse. Undo must be able to restore an unset boundary.
        if (undo && (start == null || stop == null)) return null;
        if (!UserSettingsInput.TryWorkdayTime(start, out var from) ||
            !UserSettingsInput.TryWorkdayTime(stop, out var to) || from >= to)
            return McpToolResults.Error("workday_start_time must precede workday_stop_time on the same day.",
                "Supply both times in HH:mm, for example 08:00 and 17:00.");
        return null;
    }
}
