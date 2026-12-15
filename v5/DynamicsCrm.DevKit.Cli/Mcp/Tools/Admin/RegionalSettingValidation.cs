#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal static class RegionalSettingValidation
{
    internal static readonly string[] DateFormats =
        ["dd/MM/yyyy", "MM/dd/yyyy", "yyyy-MM-dd", "d/M/yyyy", "M/d/yyyy", "dd-MM-yyyy", "MM-dd-yyyy", "dd.MM.yyyy", "yyyy/MM/dd"];
    internal static readonly string[] DateSeparators = ["/", "-", "."];
    internal static readonly string[] TimeFormats = ["HH:mm", "H:mm", "h:mm tt", "hh:mm tt", "HH:mm:ss", "h:mm:ss tt"];
    internal static readonly string[] TimeSeparators = [":", "."];
    internal static readonly string[] RegionalResetKeys =
    [
        "date_format_string", "date_format_code", "date_separator", "long_date_format_code", "show_week_number",
        "time_format_string", "time_separator", "am_symbol", "pm_symbol",
        "number_separator", "decimal_symbol", "number_group_format", "negative_format_code",
        "currency_format_code", "negative_currency_format_code"
    ];

    // Dataverse usersettings.dateformatcode order: 0 = YMD, 1 = DMY, 2 = MDY.
    internal static int DateFormatCodeForPattern(string pattern)
    {
        var text = pattern ?? "";
        var y = text.IndexOf('y');
        var m = text.IndexOf('M');
        var d = text.IndexOf('d');
        if (y >= 0 && (m < 0 || y < m) && (d < 0 || y < d))
            return 0;
        if (m >= 0 && d >= 0 && m < d)
            return 2;
        return 1;
    }

    internal static bool IsDateFormatCompatibleWithLocale(string dateFormat, int lcid)
    {
        if (string.IsNullOrWhiteSpace(dateFormat) || !TryValidateLocaleId(lcid, out var culture) || culture == null)
            return true;

        var patterns = culture.DateTimeFormat.GetAllDateTimePatterns('d');
        if (patterns.Any(p => string.Equals(p, dateFormat, StringComparison.Ordinal)))
            return true;

        var targetCode = DateFormatCodeForPattern(dateFormat);
        var targetSep = DateSeparators.FirstOrDefault(dateFormat.Contains);
        if (targetSep == null)
            return false;

        foreach (var candidate in patterns)
        {
            if (!candidate.Contains("yyyy", StringComparison.Ordinal) || candidate.Contains("MMM", StringComparison.Ordinal))
                continue;
            var candidateSep = DateSeparators.FirstOrDefault(candidate.Contains);
            if (candidateSep == targetSep && DateFormatCodeForPattern(candidate) == targetCode)
                return true;
        }
        return false;
    }

    internal static string SuggestedLocalesForDateFormat(string dateFormat) => DateFormatCodeForPattern(dateFormat) switch
    {
        0 => "ja-JP (1041), ko-KR (1042), or zh-CN (2052)",
        2 => "en-US (1033)",
        _ => dateFormat.Contains('.') ? "de-DE (1031)" : "en-GB (2057), en-AU (3081), en-SG (18441), or vi-VN (1066)"
    };

    internal static bool TryValidateLocaleId(int lcid, out CultureInfo? culture)
    {
        culture = null;
        if (lcid <= 0 || lcid == 127 || lcid == 0x1000)
            return false;
        try
        {
            var candidate = CultureInfo.GetCultureInfo(lcid);
            if (candidate.LCID != lcid || string.IsNullOrEmpty(candidate.Name) || candidate.IsNeutralCulture)
                return false;
            culture = candidate;
            return true;
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }

    internal static bool TryValidateNumberGroupFormat(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        var parts = text.Split(',');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length != 1)
                return false;
            var c = part[0];
            var isLast = i == parts.Length - 1;
            if (isLast ? c is < '0' or > '9' : c is < '1' or > '9')
                return false;
        }
        return true;
    }

    internal static Dictionary<string, object?> RegionalDefaultsForLocale(int lcid, bool includeLocaleId)
    {
        if (!TryValidateLocaleId(lcid, out var culture) || culture == null)
            throw new ArgumentException($"Invalid Windows LCID '{lcid}'.");

        var dateFormat = NormalizeDateFormat(culture.DateTimeFormat.ShortDatePattern, culture.DateTimeFormat.DateSeparator);
        var dateSeparator = DateSeparators.Single(dateFormat.Contains);
        var timeFormat = NormalizeTimeFormat(culture.DateTimeFormat.ShortTimePattern);
        var timeSeparator = TimeSeparators.Contains(culture.DateTimeFormat.TimeSeparator)
            ? culture.DateTimeFormat.TimeSeparator
            : ":";
        var decimalSymbol = NormalizeNumberSymbol(culture.NumberFormat.NumberDecimalSeparator, ".");
        var numberSeparator = NormalizeNumberSymbol(culture.NumberFormat.NumberGroupSeparator, ",");
        if (numberSeparator == decimalSymbol)
            numberSeparator = decimalSymbol == "," ? "." : ",";
        var groupFormat = string.Join(",", culture.NumberFormat.NumberGroupSizes);
        if (!TryValidateNumberGroupFormat(groupFormat))
            groupFormat = "3";

        var values = new Dictionary<string, object?>
        {
            ["date_format_string"] = dateFormat,
            ["date_format_code"] = DateFormatCodeForPattern(dateFormat),
            ["date_separator"] = dateSeparator,
            ["long_date_format_code"] = 0,
            ["show_week_number"] = false,
            ["time_format_string"] = timeFormat,
            ["time_separator"] = timeSeparator,
            ["am_symbol"] = culture.DateTimeFormat.AMDesignator ?? "",
            ["pm_symbol"] = culture.DateTimeFormat.PMDesignator ?? "",
            ["number_separator"] = numberSeparator,
            ["decimal_symbol"] = decimalSymbol,
            ["number_group_format"] = groupFormat,
            ["negative_format_code"] = culture.NumberFormat.NumberNegativePattern is >= 0 and <= 4
                ? culture.NumberFormat.NumberNegativePattern
                : 1,
            ["currency_format_code"] = culture.NumberFormat.CurrencyPositivePattern is >= 0 and <= 3
                ? culture.NumberFormat.CurrencyPositivePattern
                : 0,
            ["negative_currency_format_code"] = culture.NumberFormat.CurrencyNegativePattern is >= 0 and <= 15
                ? culture.NumberFormat.CurrencyNegativePattern
                : 0
        };
        if (includeLocaleId)
            values["locale_id"] = lcid;
        return values;
    }

    private static string NormalizeDateFormat(string? pattern, string? separator)
    {
        if (!string.IsNullOrEmpty(pattern) && DateFormats.Contains(pattern))
            return pattern;

        var sep = DateSeparators.Contains(separator) ? separator! : "/";
        var text = pattern ?? "";
        var y = text.IndexOf('y');
        var m = text.IndexOf('M');
        var d = text.IndexOf('d');
        if (y >= 0 && (m < 0 || y < m) && (d < 0 || y < d))
            return sep == "-" ? "yyyy-MM-dd" : "yyyy/MM/dd";
        if (m >= 0 && d >= 0 && m < d)
            return sep == "-" ? "MM-dd-yyyy" : "MM/dd/yyyy";
        return sep switch
        {
            "-" => "dd-MM-yyyy",
            "." => "dd.MM.yyyy",
            _ => "dd/MM/yyyy"
        };
    }

    private static string NormalizeTimeFormat(string? pattern)
    {
        if (!string.IsNullOrEmpty(pattern) && TimeFormats.Contains(pattern))
            return pattern;

        var text = pattern ?? "";
        if (text.Contains('H'))
            return text.Contains("HH", StringComparison.Ordinal) ? "HH:mm" : "H:mm";
        return text.Contains("hh", StringComparison.Ordinal) ? "hh:mm tt" : "h:mm tt";
    }

    private static string NormalizeNumberSymbol(string? symbol, string fallback)
    {
        if (string.IsNullOrEmpty(symbol))
            return fallback;
        var normalized = symbol is "\u00A0" or "\u202F" ? " " : symbol;
        return UserSettingsInput.NumberSeparators.Contains(normalized) ? normalized : fallback;
    }
}
