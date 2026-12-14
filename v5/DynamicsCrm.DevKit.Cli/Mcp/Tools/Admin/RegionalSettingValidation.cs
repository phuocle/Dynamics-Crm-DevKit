#nullable enable
using System.Globalization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal static class RegionalSettingValidation
{
    internal static readonly string[] DateFormats =
        ["dd/MM/yyyy", "MM/dd/yyyy", "yyyy-MM-dd", "d/M/yyyy", "M/d/yyyy", "dd-MM-yyyy", "MM-dd-yyyy", "dd.MM.yyyy", "yyyy/MM/dd"];
    internal static readonly string[] DateSeparators = ["/", "-", "."];
    internal static readonly string[] TimeFormats = ["HH:mm", "H:mm", "h:mm tt", "hh:mm tt", "HH:mm:ss", "h:mm:ss tt"];
    internal static readonly string[] TimeSeparators = [":", "."];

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
}
