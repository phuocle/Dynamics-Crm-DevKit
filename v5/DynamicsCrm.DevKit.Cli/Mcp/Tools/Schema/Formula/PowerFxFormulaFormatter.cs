#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using System.Globalization;
using System.Text.RegularExpressions;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula
{
    /// <summary>
    /// Formats Dataverse Power Fx FormulaDefinition (SourceType = 3) for read-only human/AI DSL display:
    /// - OptionSet numeric literals (e.g. global_v4_v4_category.'100000000') are resolved to display names
    ///   (e.g. global_v4_v4_category.'Category_A', or global_v4_v4_category.'Category_A [100000099]' when duplicated).
    /// - Boolean comparisons (e.g. creditonhold = true, primarycontactid.donotemail = false) are resolved
    ///   to their BooleanOptionSet display names (e.g. creditonhold = Yes, v4_gender = Female).
    /// Comments and double-quoted string literals are left untouched.
    /// </summary>
    internal static class PowerFxFormulaFormatter
    {
        private static readonly Regex TokenRegex = new(
            """(?<skip>//[^\r\n]*|/\*[\s\S]*?\*/|"(?:""|[^"])*")|(?<os>(?:'[^']+'|[\p{L}_][\p{L}\p{Nd}_]*))\s*\.\s*'(?<osval>-?\d+)'|(?<lhs>(?:(?<lookup>[\p{L}_][\p{L}\p{Nd}_]*)\s*\.\s*)?(?<attr>[\p{L}_][\p{L}\p{Nd}_]*))(?<op>\s*(?:=|<>)\s*)(?<bool>true|false)\b""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string Format(string? rawFormula, DslOptionLabelResolver? labelResolver, string? primaryEntityName)
        {
            if (string.IsNullOrWhiteSpace(rawFormula))
                return "";

            var trimmed = rawFormula.Trim();
            if (labelResolver == null || string.IsNullOrWhiteSpace(primaryEntityName))
                return trimmed;

            return TokenRegex.Replace(trimmed, match =>
            {
                if (match.Groups["skip"].Success)
                    return match.Value;

                if (match.Groups["os"].Success)
                {
                    var osToken = match.Groups["os"].Value;
                    var rawVal = match.Groups["osval"].Value;
                    if (int.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var optionValue))
                    {
                        var label = labelResolver.TryFormatOptionSetValue(primaryEntityName, osToken, optionValue);
                        if (!string.IsNullOrWhiteSpace(label))
                        {
                            var escaped = label.Replace("'", "''");
                            return $"{osToken}.'{escaped}'";
                        }
                    }
                    return match.Value;
                }

                if (match.Groups["bool"].Success)
                {
                    var lookup = match.Groups["lookup"].Success ? match.Groups["lookup"].Value : null;
                    var attr = match.Groups["attr"].Value;
                    var boolToken = match.Groups["bool"].Value;
                    var formatted = string.IsNullOrWhiteSpace(lookup)
                        ? labelResolver.TryFormatAttributeValue(primaryEntityName, attr, boolToken)
                        : labelResolver.TryFormatRelatedAttributeValue(primaryEntityName, lookup, null, attr, boolToken);

                    if (!string.IsNullOrWhiteSpace(formatted))
                        return $"{match.Groups["lhs"].Value}{match.Groups["op"].Value}{formatted}";
                }

                return match.Value;
            });
        }
    }
}
