#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Resolves Dataverse Boolean and OptionSet (Picklist / State / Status / MultiSelectPicklist)
    /// raw values to human-readable display names for read-only DSL output (Business Rules,
    /// Calculated Columns, Rollup Columns, Power Fx Columns).
    ///
    /// Rules:
    /// - Unique display name: returns the display name only (e.g. "Yes", "Male", "Category_A").
    /// - Duplicate display name within the same option set: disambiguates with "[value]"
    ///   (e.g. "Category_A [100000099]").
    /// - Missing metadata or unknown option: returns null so callers gracefully keep raw values.
    /// </summary>
    internal sealed class DslOptionLabelResolver
    {
        private readonly Dictionary<string, EntityMetadata?> _entities = new(StringComparer.OrdinalIgnoreCase);
        private readonly Func<string, EntityMetadata?>? _entityLoader;

        public DslOptionLabelResolver(EntityMetadata? primaryEntity = null, Func<string, EntityMetadata?>? entityLoader = null)
        {
            _entityLoader = entityLoader;
            if (primaryEntity != null && !string.IsNullOrWhiteSpace(primaryEntity.LogicalName))
                _entities[primaryEntity.LogicalName] = primaryEntity;
        }

        public static DslOptionLabelResolver? FromOrgService(IOrganizationService? orgService, EntityMetadata? primaryEntity = null)
        {
            if (orgService == null && primaryEntity == null)
                return null;

            Func<string, EntityMetadata?>? loader = orgService == null
                ? null
                : entityName =>
                {
                    var response = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                    {
                        LogicalName = entityName,
                        EntityFilters = EntityFilters.Attributes,
                        RetrieveAsIfPublished = true
                    });
                    return response?.EntityMetadata;
                };

            return new DslOptionLabelResolver(primaryEntity, loader);
        }

        public static DslOptionLabelResolver FromEntity(EntityMetadata primaryEntity, Func<string, EntityMetadata?>? entityLoader = null) =>
            new(primaryEntity, entityLoader);

        public string? TryFormatAttributeValue(string? entityName, string? attributeName, string? rawValue)
        {
            if (string.IsNullOrWhiteSpace(entityName) || string.IsNullOrWhiteSpace(attributeName) || string.IsNullOrWhiteSpace(rawValue))
                return null;

            var attr = FindAttribute(entityName, attributeName);
            if (attr == null)
                return null;

            return FormatAttributeMetadataValue(attr, rawValue);
        }

        public string? TryFormatRelatedAttributeValue(
            string? primaryEntityName,
            string? lookupAttributeName,
            string? relatedEntityName,
            string? attributeName,
            string? rawValue)
        {
            if (string.IsNullOrWhiteSpace(attributeName) || string.IsNullOrWhiteSpace(rawValue))
                return null;

            var targetEntity = relatedEntityName;
            if (string.IsNullOrWhiteSpace(targetEntity) &&
                !string.IsNullOrWhiteSpace(primaryEntityName) &&
                !string.IsNullOrWhiteSpace(lookupAttributeName))
            {
                var lookupAttr = FindAttribute(primaryEntityName, lookupAttributeName) as LookupAttributeMetadata;
                targetEntity = lookupAttr?.Targets?.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            }

            if (string.IsNullOrWhiteSpace(targetEntity))
                return null;

            return TryFormatAttributeValue(targetEntity, attributeName, rawValue);
        }

        public string? TryFormatOptionSetValue(string? primaryEntityName, string? optionSetToken, int optionValue)
        {
            if (string.IsNullOrWhiteSpace(primaryEntityName) || string.IsNullOrWhiteSpace(optionSetToken))
                return null;

            var entity = GetEntity(primaryEntityName);
            if (entity?.Attributes == null)
                return null;

            var token = optionSetToken.Trim().Trim('\'');
            var strippedGlobal = token.StartsWith("global_", StringComparison.OrdinalIgnoreCase)
                ? token["global_".Length..]
                : null;

            EnumAttributeMetadata? matched = null;
            foreach (var attr in entity.Attributes)
            {
                if (attr is not EnumAttributeMetadata enumAttr || enumAttr.OptionSet == null)
                    continue;

                var osName = enumAttr.OptionSet.Name;
                if (!string.IsNullOrWhiteSpace(osName) &&
                    (string.Equals(osName, token, StringComparison.OrdinalIgnoreCase) ||
                     (strippedGlobal != null && string.Equals(osName, strippedGlobal, StringComparison.OrdinalIgnoreCase))))
                {
                    matched = enumAttr;
                    break;
                }
            }

            if (matched == null)
            {
                foreach (var attr in entity.Attributes)
                {
                    if (attr is not EnumAttributeMetadata enumAttr || enumAttr.OptionSet == null)
                        continue;

                    if (string.Equals(enumAttr.LogicalName, token, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(enumAttr.SchemaName, token, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = enumAttr;
                        break;
                    }
                }
            }

            return matched == null ? null : FormatOption(matched.OptionSet, optionValue);
        }

        public static string? FormatAttributeMetadataValue(AttributeMetadata? attr, string? rawValue)
        {
            if (attr == null || string.IsNullOrWhiteSpace(rawValue))
                return null;

            if (attr is BooleanAttributeMetadata boolAttr)
                return FormatBoolean(boolAttr, rawValue);

            if (attr is EnumAttributeMetadata enumAttr)
            {
                var cleaned = rawValue.Trim().Trim('"', '\'', '[', ']');
                if (int.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out var optionValue))
                    return FormatOption(enumAttr.OptionSet, optionValue);
            }

            return null;
        }

        public static string? FormatOption(OptionSetMetadata? optionSet, int optionValue)
        {
            var options = optionSet?.Options;
            if (options == null || options.Count == 0)
                return null;

            var option = options.FirstOrDefault(o => o.Value == optionValue);
            var label = GetOptionLabel(option);
            if (label == null)
                return null;

            var duplicateCount = 0;
            foreach (var candidate in options)
            {
                if (string.Equals(GetOptionLabel(candidate), label, StringComparison.OrdinalIgnoreCase))
                {
                    duplicateCount++;
                    if (duplicateCount > 1)
                        return $"{label} [{optionValue.ToString(CultureInfo.InvariantCulture)}]";
                }
            }

            return label;
        }

        public static string? FormatBoolean(BooleanAttributeMetadata? boolAttr, string? rawValue)
        {
            if (boolAttr?.OptionSet == null || !TryParseBoolean(rawValue, out var boolValue))
                return null;

            var selected = boolValue ? boolAttr.OptionSet.TrueOption : boolAttr.OptionSet.FalseOption;
            var other = boolValue ? boolAttr.OptionSet.FalseOption : boolAttr.OptionSet.TrueOption;
            var label = GetOptionLabel(selected);
            if (label == null)
                return null;

            var otherLabel = GetOptionLabel(other);
            if (string.Equals(label, otherLabel, StringComparison.OrdinalIgnoreCase))
            {
                var intValue = selected?.Value ?? (boolValue ? 1 : 0);
                return $"{label} [{intValue.ToString(CultureInfo.InvariantCulture)}]";
            }

            return label;
        }

        public static bool TryParseBoolean(string? rawValue, out bool result)
        {
            result = false;
            if (string.IsNullOrWhiteSpace(rawValue))
                return false;

            var cleaned = rawValue.Trim().Trim('"', '\'', '[', ']');
            if (string.Equals(cleaned, "true", StringComparison.OrdinalIgnoreCase) || cleaned == "1")
            {
                result = true;
                return true;
            }
            if (string.Equals(cleaned, "false", StringComparison.OrdinalIgnoreCase) || cleaned == "0")
            {
                result = false;
                return true;
            }
            return false;
        }

        private static string? GetOptionLabel(OptionMetadata? option)
        {
            var label = option?.Label?.UserLocalizedLabel?.Label
                ?? option?.Label?.LocalizedLabels?.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l?.Label))?.Label;
            return string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        }

        private AttributeMetadata? FindAttribute(string entityName, string attributeName)
        {
            var entity = GetEntity(entityName);
            return entity?.Attributes?.FirstOrDefault(a =>
                string.Equals(a.LogicalName, attributeName, StringComparison.OrdinalIgnoreCase));
        }

        private EntityMetadata? GetEntity(string entityName)
        {
            if (_entities.TryGetValue(entityName, out var cached))
                return cached;

            if (_entityLoader == null)
            {
                _entities[entityName] = null;
                return null;
            }

            try
            {
                var loaded = _entityLoader(entityName);
                // Guard against simplified test mocks that always return a different entity regardless of request.
                if (loaded != null &&
                    !string.IsNullOrWhiteSpace(loaded.LogicalName) &&
                    !string.Equals(loaded.LogicalName, entityName, StringComparison.OrdinalIgnoreCase))
                {
                    loaded = null;
                }
                _entities[entityName] = loaded;
                return loaded;
            }
            catch
            {
                _entities[entityName] = null;
                return null;
            }
        }
    }
}
