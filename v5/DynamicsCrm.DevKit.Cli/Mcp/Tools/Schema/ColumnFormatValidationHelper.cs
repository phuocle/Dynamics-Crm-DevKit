#nullable enable
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    /// <summary>
    /// Validation and metadata helpers for DEVKIT-COLUMNS-001 (L224.1, L224.2, L226.1, L226.2, L226.3, L226.4).
    /// Pure/deterministic helpers with zero Dataverse writes.
    /// </summary>
    internal static class ColumnFormatValidationHelper
    {
        internal const string SqlProvider = "SQL";
        internal const string ElasticProvider = "Elastic";
        internal const string VirtualProvider = "Virtual";
        internal const string UnknownProvider = "Unknown";

        private static readonly HashSet<string> ImeModeSupportedTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "string", "memo", "datetime", "decimal", "double", "float", "money"
        };

        /// <summary>
        /// Resolves the storage provider class for an entity from its metadata.
        /// Returns "Elastic", "Virtual", "SQL", or "Unknown" (when metadata is null).
        /// </summary>
        internal static string ResolveStorageProvider(EntityMetadata? entityMetadata)
        {
            if (entityMetadata == null)
                return UnknownProvider;

            var tableType = GetTablesTool.ResolveTableType(entityMetadata);
            if (string.Equals(tableType, "Elastic", StringComparison.OrdinalIgnoreCase))
                return ElasticProvider;
            if (string.Equals(tableType, "Virtual", StringComparison.OrdinalIgnoreCase))
                return VirtualProvider;
            if (string.Equals(tableType, "Standard", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tableType, "Activity", StringComparison.OrdinalIgnoreCase))
                return SqlProvider;

            return UnknownProvider;
        }

        // =========================================================================
        // L224.1: String formats (Json, PhoneticGuide, VersionNumber)
        // =========================================================================

        internal static StringFormatName ResolveStringFormat(string? format, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(format))
                return StringFormatName.Text;

            var result = format.Trim().ToLowerInvariant() switch
            {
                "text" => StringFormatName.Text,
                "email" => StringFormatName.Email,
                "url" => StringFormatName.Url,
                "phone" => StringFormatName.Phone,
                "textarea" => StringFormatName.TextArea,
                "tickersymbol" => StringFormatName.TickerSymbol,
                "richtext" => StringFormatName.RichText,
                "json" => StringFormatName.Json,
                "phoneticguide" => StringFormatName.PhoneticGuide,
                "versionnumber" => StringFormatName.VersionNumber,
                _ => null
            };

            if (result == null)
                error = $"Invalid format '{format}'.";
            return result ?? StringFormatName.Text;
        }

        /// <summary>
        /// Validates StringFormatName against the table's storage provider and operation (create vs update).
        /// Prevents silently downgrading unsupported formats to Text.
        /// </summary>
        internal static (string? Error, string? Warning) ValidateStringFormatForOperation(
            StringFormatName resolvedFormat,
            EntityMetadata? entityMetadata,
            bool isUpdate,
            string? existingFormatName = null)
        {
            var provider = ResolveStorageProvider(entityMetadata);
            var formatValue = resolvedFormat?.Value ?? "Text";

            if (string.Equals(formatValue, StringFormatName.PhoneticGuide.Value, StringComparison.OrdinalIgnoreCase))
            {
                // Live proof (L224.1): PhoneticGuide is verified on system columns (e.g. account.yominame)
                // and has SDK enum evidence only — do not promise custom column creation or conversion.
                if (isUpdate && string.Equals(existingFormatName, StringFormatName.PhoneticGuide.Value, StringComparison.OrdinalIgnoreCase))
                    return (null, null);

                return (
                    isUpdate
                        ? "Changing a String column's format to 'PhoneticGuide' is not supported for custom columns (PhoneticGuide is only proven on system columns such as account.yominame). Refusing without downgrading to Text."
                        : "Creating a custom String column with format 'PhoneticGuide' is not supported (PhoneticGuide is only proven on system columns such as account.yominame). Refusing without downgrading to Text.",
                    null);
            }

            if (string.Equals(formatValue, StringFormatName.Json.Value, StringComparison.OrdinalIgnoreCase))
            {
                if (provider == UnknownProvider)
                {
                    return (
                        "String format 'Json' requires a verified table provider (SQL or Elastic), but the table provider could not be determined. Refusing without downgrading to Text.",
                        null);
                }
                if (provider == VirtualProvider)
                {
                    return (
                        "String format 'Json' is not supported on Virtual tables. Refusing without downgrading to Text.",
                        null);
                }
                return (null, null);
            }

            if (string.Equals(formatValue, StringFormatName.VersionNumber.Value, StringComparison.OrdinalIgnoreCase))
            {
                if (provider == UnknownProvider)
                {
                    return (
                        "String format 'VersionNumber' requires a verified table provider, but the table provider could not be determined. Refusing without downgrading to Text.",
                        null);
                }
                if (provider == VirtualProvider)
                {
                    return (
                        "String format 'VersionNumber' is not supported on Virtual tables. Refusing without downgrading to Text.",
                        null);
                }

                return (
                    null,
                    "String format 'VersionNumber' is a text display format only and does NOT auto-provision a Dataverse row version number (system versionnumber is a read-only BigInt).");
            }

            return (null, null);
        }

        /// <summary>
        /// Reads the effective format name from a StringAttributeMetadata, preferring FormatName over Format
        /// because Dataverse returns Format=Text for newer formats like Json.
        /// </summary>
        internal static string GetEffectiveStringFormatName(StringAttributeMetadata? metadata)
        {
            if (metadata == null)
                return "Text";
            if (!string.IsNullOrWhiteSpace(metadata.FormatName?.Value))
                return metadata.FormatName.Value;
            return metadata.Format?.ToString() ?? "Text";
        }

        // =========================================================================
        // L224.2: Memo formats (Json, Email)
        // =========================================================================

        internal static MemoFormatName ResolveMemoFormat(string? format, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(format))
                return MemoFormatName.Text;

            var result = format.Trim().ToLowerInvariant() switch
            {
                "text" => MemoFormatName.Text,
                "textarea" => MemoFormatName.TextArea,
                "richtext" => MemoFormatName.RichText,
                "email" => MemoFormatName.Email,
                "json" => MemoFormatName.Json,
                _ => null
            };

            if (result == null)
                error = $"Invalid format for memo '{format}'.";
            return result ?? MemoFormatName.Text;
        }

        /// <summary>
        /// Validates MemoFormatName against the table's storage provider.
        /// Memo Json is ONLY allowed on Elastic (non-SQL) tables — rejected on SQL, Virtual, or Unknown providers
        /// without silently downgrading to Text.
        /// </summary>
        internal static string? ValidateMemoFormatForProvider(MemoFormatName resolvedFormat, EntityMetadata? entityMetadata)
        {
            var formatValue = resolvedFormat?.Value ?? "Text";
            if (string.Equals(formatValue, MemoFormatName.Json.Value, StringComparison.OrdinalIgnoreCase))
            {
                var provider = ResolveStorageProvider(entityMetadata);
                if (provider != ElasticProvider)
                {
                    return provider == UnknownProvider
                        ? "Memo format 'Json' is only supported on Elastic (non-SQL) tables, and the target table's storage provider could not be verified. Refusing without downgrading to Text."
                        : $"Memo format 'Json' is only supported on Elastic (non-SQL) tables, not {provider} tables. Refusing without downgrading to Text.";
                }
            }

            return null;
        }

        /// <summary>
        /// Reads the effective format name from a MemoAttributeMetadata, preferring FormatName over Format.
        /// </summary>
        internal static string GetEffectiveMemoFormatName(MemoAttributeMetadata? metadata)
        {
            if (metadata == null)
                return "Text";
            if (!string.IsNullOrWhiteSpace(metadata.FormatName?.Value))
                return metadata.FormatName.Value;
            return metadata.Format?.ToString() ?? "Text";
        }

        // =========================================================================
        // L226.1: ImeMode (Auto, Inactive, Active, Disabled)
        // =========================================================================

        internal static bool ParseImeMode(string? input, out ImeMode? parsed, out string? error)
        {
            parsed = null;
            error = null;
            if (string.IsNullOrWhiteSpace(input))
                return true; // omitted = null/unchanged (distinct from Auto)

            switch (input.Trim().ToLowerInvariant())
            {
                case "auto":
                    parsed = ImeMode.Auto;
                    return true;
                case "inactive":
                    parsed = ImeMode.Inactive;
                    return true;
                case "active":
                    parsed = ImeMode.Active;
                    return true;
                case "disabled":
                    parsed = ImeMode.Disabled;
                    return true;
                default:
                    error = $"Invalid ime_mode '{input.Trim()}'. Valid values: 'Auto', 'Inactive', 'Active', 'Disabled'.";
                    return false;
            }
        }

        internal static bool IsImeModeSupportedType(string? normalizedAttributeType) =>
            !string.IsNullOrWhiteSpace(normalizedAttributeType) &&
            ImeModeSupportedTypes.Contains(normalizedAttributeType.Trim());

        internal static bool IsImeModeSupportedMetadata(AttributeMetadata? metadata) =>
            metadata is StringAttributeMetadata
                or MemoAttributeMetadata
                or DateTimeAttributeMetadata
                or DecimalAttributeMetadata
                or DoubleAttributeMetadata
                or MoneyAttributeMetadata;

        internal static ImeMode? GetImeMode(AttributeMetadata? metadata) => metadata switch
        {
            StringAttributeMetadata s => s.ImeMode,
            MemoAttributeMetadata m => m.ImeMode,
            DateTimeAttributeMetadata dt => dt.ImeMode,
            DecimalAttributeMetadata dec => dec.ImeMode,
            DoubleAttributeMetadata dbl => dbl.ImeMode,
            MoneyAttributeMetadata mon => mon.ImeMode,
            _ => null
        };

        internal static bool TrySetImeMode(AttributeMetadata? metadata, ImeMode value)
        {
            switch (metadata)
            {
                case StringAttributeMetadata s:
                    s.ImeMode = value;
                    return true;
                case MemoAttributeMetadata m:
                    m.ImeMode = value;
                    return true;
                case DateTimeAttributeMetadata dt:
                    dt.ImeMode = value;
                    return true;
                case DecimalAttributeMetadata dec:
                    dec.ImeMode = value;
                    return true;
                case DoubleAttributeMetadata dbl:
                    dbl.ImeMode = value;
                    return true;
                case MoneyAttributeMetadata mon:
                    mon.ImeMode = value;
                    return true;
                default:
                    return false;
            }
        }

        // =========================================================================
        // L226.2: Boolean TrueOption / FalseOption Color & Description validation
        // =========================================================================

        internal static string? ValidateBooleanOptionExtras(
            string? trueColor,
            string? falseColor,
            out string? normalizedTrueColor,
            out string? normalizedFalseColor)
        {
            normalizedTrueColor = null;
            normalizedFalseColor = null;

            if (!string.IsNullOrWhiteSpace(trueColor))
            {
                if (!ManageChoiceTool.TryNormalizeHexColor(trueColor, out var norm))
                    return $"Invalid true_color '{trueColor.Trim()}'. Expected 6-digit hex color (e.g. '#336699').";
                normalizedTrueColor = norm;
            }

            if (!string.IsNullOrWhiteSpace(falseColor))
            {
                if (!ManageChoiceTool.TryNormalizeHexColor(falseColor, out var norm))
                    return $"Invalid false_color '{falseColor.Trim()}'. Expected 6-digit hex color (e.g. '#CC0000').";
                normalizedFalseColor = norm;
            }

            return null;
        }

        // =========================================================================
        // L226.3: BigInt exact Int64 parsing & read-only MinValue/MaxValue guard
        // =========================================================================

        /// <summary>
        /// Parses an Int64 value from a raw string without passing through IEEE-754 double
        /// (which loses precision beyond 2^53).
        /// </summary>
        internal static bool TryParseExactInt64(string? rawValue, out long parsed, out string? error)
        {
            parsed = 0;
            error = null;
            if (string.IsNullOrWhiteSpace(rawValue))
            {
                error = "Int64 value cannot be empty.";
                return false;
            }

            var trimmed = rawValue.Trim();
            if (long.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed))
                return true;

            // Distinguish overflow from non-integer syntax
            var digitsOnly = trimmed.StartsWith('-') || trimmed.StartsWith('+') ? trimmed.Substring(1) : trimmed;
            if (digitsOnly.Length > 0 && digitsOnly.All(char.IsDigit))
            {
                error = $"Value '{trimmed}' is outside the Int64 range ({long.MinValue} to {long.MaxValue}).";
                return false;
            }

            error = $"Invalid Int64 value '{trimmed}'. Provide an exact base-10 64-bit integer string without decimals or scientific notation.";
            return false;
        }

        /// <summary>
        /// Validates exact Int64 min/max strings (overflow, syntax, and min &lt;= max).
        /// </summary>
        internal static string? ValidateInt64Bounds(
            string? rawMin,
            string? rawMax,
            out long? parsedMin,
            out long? parsedMax)
        {
            parsedMin = null;
            parsedMax = null;

            if (!string.IsNullOrWhiteSpace(rawMin))
            {
                if (!TryParseExactInt64(rawMin, out var minVal, out var minErr))
                    return $"Invalid min_value: {minErr}";
                parsedMin = minVal;
            }

            if (!string.IsNullOrWhiteSpace(rawMax))
            {
                if (!TryParseExactInt64(rawMax, out var maxVal, out var maxErr))
                    return $"Invalid max_value: {maxErr}";
                parsedMax = maxVal;
            }

            if (parsedMin.HasValue && parsedMax.HasValue && parsedMin.Value > parsedMax.Value)
                return $"min_value ({parsedMin.Value}) cannot be greater than max_value ({parsedMax.Value}).";

            return null;
        }

        /// <summary>
        /// Validates BigInt min/max requests: rejects arbitrary metadata min/max setters because
        /// BigIntAttributeMetadata.MinValue and MaxValue have no public setter in the Dataverse .NET SDK.
        /// Also validates exact Int64 bounds first so overflow/inverted bounds report precise diagnostics.
        /// </summary>
        internal static string? ValidateBigIntMinMaxRequest(
            double? minValue,
            double? maxValue,
            string? rawMinValue,
            string? rawMaxValue)
        {
            var hasRawMin = !string.IsNullOrWhiteSpace(rawMinValue);
            var hasRawMax = !string.IsNullOrWhiteSpace(rawMaxValue);
            if (!minValue.HasValue && !maxValue.HasValue && !hasRawMin && !hasRawMax)
                return null;

            if (hasRawMin || hasRawMax)
            {
                var exactErr = ValidateInt64Bounds(rawMinValue, rawMaxValue, out _, out _);
                if (exactErr != null)
                    return exactErr;
            }
            else
            {
                if (minValue.HasValue && (double.IsNaN(minValue.Value) || double.IsInfinity(minValue.Value)))
                    return "Invalid min_value: must be a finite integer.";
                if (maxValue.HasValue && (double.IsNaN(maxValue.Value) || double.IsInfinity(maxValue.Value)))
                    return "Invalid max_value: must be a finite integer.";
                if (minValue.HasValue && maxValue.HasValue && minValue.Value > maxValue.Value)
                    return $"min_value ({minValue.Value}) cannot be greater than max_value ({maxValue.Value}).";
            }

            return $"min_value and max_value cannot be set on bigint columns: BigIntAttributeMetadata.MinValue and MaxValue have no public setter in the Dataverse .NET SDK (fixed to SDK Int64 bounds {long.MinValue} to {long.MaxValue}).";
        }

        internal static (string MinValue, string MaxValue) GetBigIntSdkBoundsStrings(BigIntAttributeMetadata? metadata = null) =>
        (
            (metadata?.MinValue ?? long.MinValue).ToString(CultureInfo.InvariantCulture),
            (metadata?.MaxValue ?? long.MaxValue).ToString(CultureInfo.InvariantCulture)
        );

        // =========================================================================
        // L226.4: Picklist default_value = -1 guard
        // =========================================================================

        /// <summary>
        /// Validates default_value for Picklist / MultiSelectPicklist columns.
        /// - Omitted/empty: valid (returns null, parsedDefault = null) — does NOT send -1 sentinel.
        /// - MultiSelectPicklist: always rejected.
        /// - default_value == -1: ALWAYS rejected (no proven clear-default write contract).
        /// - 0 (or any other integer): allowed ONLY if present in knownOptionValues when knownOptionValues is non-empty.
        /// </summary>
        internal static string? ValidatePicklistDefaultValue(
            string? defaultValue,
            bool isMultiSelect,
            IReadOnlyCollection<int>? knownOptionValues,
            out int? parsedDefault)
        {
            parsedDefault = null;
            if (string.IsNullOrWhiteSpace(defaultValue))
                return null;

            if (isMultiSelect)
            {
                return
                    "default_value is not supported for multipicklist columns. " +
                    "Multi-select option sets do not support a default value in Dataverse. " +
                    "Omit default_value for multipicklist.";
            }

            var trimmed = defaultValue.Trim();
            if (!int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var dv))
                return $"Invalid default_value '{trimmed}'. Expected an integer option value (e.g. 100000002).";

            if (dv == -1)
            {
                return
                    "default_value='-1' is rejected: -1 is a Dataverse read-back sentinel meaning 'no default', " +
                    "not a proven clear-default write contract for Picklist columns. " +
                    "Omit default_value to keep the existing default, or pass a valid existing option value.";
            }

            if (knownOptionValues != null && knownOptionValues.Count > 0 && !knownOptionValues.Contains(dv))
            {
                return
                    $"default_value '{dv}' does not match any existing option in the picklist. " +
                    "default_value must equal one of the option values (including 0 only when option 0 exists).";
            }

            parsedDefault = dv;
            return null;
        }
    }
}
