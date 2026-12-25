#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal static class RegionalSettingValidation
{
    private static readonly Regex DateSeparatorTokenRegex = new(@"(?<=[dMy])[-.](?=[dMy])", RegexOptions.Compiled);
    private static readonly Regex ExtractDateSeparatorRegex = new(@"(?<=[dMy])([/\-.])(?=[dMy])", RegexOptions.Compiled);
    private static readonly ConcurrentDictionary<int, string[]> ShortDatePatternCache = new();
    private static readonly int[] SuggestionLocales = [2057, 3081, 1066, 1036, 1031, 1033, 18441, 1041, 1042, 2052];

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

    internal static string CanonicalizeDateFormat(string pattern) =>
        DateSeparatorTokenRegex.Replace((pattern ?? "").Trim(), "/");

    internal static string? ExtractDateSeparator(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return null;
        var match = ExtractDateSeparatorRegex.Match(pattern);
        return match.Success ? match.Groups[1].Value : null;
    }

    internal static bool TryValidateDateFormatSyntax(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;
        var text = pattern.Trim();
        if (text.Length > 32 || text.Any(char.IsControl))
            return false;
        if (!text.Contains('d') || !text.Contains('M') || !text.Contains('y'))
            return false;
        return text.All(c => c is 'd' or 'M' or 'y' or '/' or '-' or '.' or ' ' or ',');
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
    private delegate bool EnumDateFormatsProcExEx(
        [MarshalAs(UnmanagedType.LPWStr)] string lpDateFormatString,
        uint calendarId,
        IntPtr lpReserved);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumDateFormatsExEx(
        EnumDateFormatsProcExEx lpDateFmtEnumProcExEx,
        string lpLocaleName,
        uint dwFlags,
        IntPtr lParam);

    private static readonly Dictionary<int, string[]> WindowsNlsShortDatePatterns = new()
    {
        [1033] = ["M/d/yyyy", "M/d/yy", "MM/dd/yy", "MM/dd/yyyy", "yy/MM/dd", "yyyy-MM-dd", "dd-MMM-yy"],
        [1066] = ["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd"],
        [1041] = ["yyyy/MM/dd", "yy/MM/dd", "yyyy/M/d", "yy/M/d", "yyyy-MM-dd"],
        [2057] = ["dd/MM/yyyy", "dd/MM/yy", "d/M/yy", "yyyy-MM-dd"],
        [1031] = ["dd.MM.yyyy", "dd.MM.yy", "d.M.yy", "d.M.yyyy", "yyyy-MM-dd"],
        [1036] = ["dd/MM/yyyy", "dd/MM/yy", "d/M/yy", "d/M/yyyy", "yyyy-MM-dd"],
        [2052] = ["yyyy/M/d", "yyyy/MM/dd", "yy/M/d", "yy/MM/dd", "yyyy-MM-dd"],
        [1042] = ["yyyy-MM-dd", "yy-MM-dd", "yyyy-M-d", "yy-M-d"]
    };

    private static string[] ReadNativeShortDatePatterns(CultureInfo culture)
    {
        if (OperatingSystem.IsWindows())
        {
            const uint DateShortDate = 0x00000001;
            const uint CalGregorian = 1;
            var gregorian = new List<string>();
            var all = new List<string>();
            if (EnumDateFormatsExEx((fmt, calId, _) =>
                {
                    if (!string.IsNullOrWhiteSpace(fmt))
                    {
                        all.Add(fmt);
                        if (calId == CalGregorian) gregorian.Add(fmt);
                    }
                    return true;
                }, culture.Name, DateShortDate, IntPtr.Zero))
            {
                if (gregorian.Count > 0) return gregorian.ToArray();
                if (all.Count > 0) return all.ToArray();
            }
        }
        if (WindowsNlsShortDatePatterns.TryGetValue(culture.LCID, out var nlsPatterns))
            return nlsPatterns;
        return culture.DateTimeFormat.GetAllDateTimePatterns('d');
    }

    // Matches Dataverse Customize Regional Options -> Short Date Format dropdown ordering:
    // Windows NLS EnumDateFormatsExEx(DATE_SHORTDATE) with token separators
    // normalized to '/', deduplicated, and sorted case-insensitively.
    internal static string[] ShortDatePatternsForLocale(int lcid)
    {
        if (!TryValidateLocaleId(lcid, out _))
            return [];

        return ShortDatePatternCache.GetOrAdd(lcid, static id =>
        {
            var culture = CultureInfo.GetCultureInfo(id);
            return ReadNativeShortDatePatterns(culture)
                .Select(CanonicalizeDateFormat)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        });
    }

    internal static bool TryResolveDateFormatCode(int lcid, string dateFormat, out int code, out string[] supportedPatterns)
    {
        supportedPatterns = ShortDatePatternsForLocale(lcid);
        if (supportedPatterns.Length == 0 || string.IsNullOrWhiteSpace(dateFormat))
        {
            code = -1;
            return false;
        }
        var canonical = CanonicalizeDateFormat(dateFormat);
        for (var i = 0; i < supportedPatterns.Length; i++)
        {
            if (string.Equals(supportedPatterns[i], canonical, StringComparison.Ordinal))
            {
                code = i;
                return true;
            }
        }
        code = -1;
        return false;
    }

    internal static bool TryResolveDateFormatPattern(int lcid, int code, out string? canonicalPattern, out string[] supportedPatterns)
    {
        supportedPatterns = ShortDatePatternsForLocale(lcid);
        if (code >= 0 && code < supportedPatterns.Length)
        {
            canonicalPattern = supportedPatterns[code];
            return true;
        }
        canonicalPattern = null;
        return false;
    }

    internal static string SuggestedLocalesForDateFormat(string dateFormat)
    {
        var matches = new List<string>();
        foreach (var lcid in SuggestionLocales)
        {
            if (TryResolveDateFormatCode(lcid, dateFormat, out _, out _) && TryValidateLocaleId(lcid, out var culture) && culture != null)
                matches.Add($"{culture.Name} ({lcid})");
        }
        return string.Join(", ", matches.Take(4));
    }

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
        var dateSeparator = ExtractDateSeparator(dateFormat) ?? (DateSeparators.Contains(culture.DateTimeFormat.DateSeparator) ? culture.DateTimeFormat.DateSeparator : "/");
        var dateFormatCode = TryResolveDateFormatCode(lcid, dateFormat, out var resolvedCode, out _) ? resolvedCode : 0;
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
            ["date_format_code"] = dateFormatCode,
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
        if (!string.IsNullOrEmpty(pattern) && TryValidateDateFormatSyntax(pattern))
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
