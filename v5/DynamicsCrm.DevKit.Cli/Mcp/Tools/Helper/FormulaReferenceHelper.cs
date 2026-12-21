using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>Rewrites raw SDK formula references while cloning a formula column.</summary>
    internal static class FormulaReferenceHelper
    {
        // Match strings and comments as whole tokens so identifier rewrites leave them intact.
        private static readonly Regex PowerFxTokens = new(
            """//[^\r\n]*|/\*[\s\S]*?\*/|"(?:""|[^"])*"|'(?:''|[^'])*'|[\p{L}_][\p{L}\p{Nd}_]*""");

        public static string RewritePowerFxReferences(string formula, string sourceEntity, string targetEntity,
            string sourceAttribute, string targetAttribute, string sourcePrefix, string targetPrefix)
        {
            var remapPrefix = !string.IsNullOrEmpty(sourcePrefix) && !string.IsNullOrEmpty(targetPrefix) &&
                !sourcePrefix.Equals(targetPrefix, StringComparison.OrdinalIgnoreCase);
            return PowerFxTokens.Replace(formula, match =>
            {
                var token = match.Value;
                if (token[0] is '"' or '/')
                    return token;

                var quoted = token[0] == '\'';
                var identifier = quoted ? token[1..^1] : token;
                string replacement;
                if (identifier.Equals(sourceAttribute, StringComparison.OrdinalIgnoreCase))
                    replacement = targetAttribute;
                else if (identifier.Equals(sourceEntity, StringComparison.OrdinalIgnoreCase))
                    replacement = targetEntity;
                else if (remapPrefix && identifier.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
                    replacement = targetPrefix + identifier[sourcePrefix.Length..];
                else
                    return token;

                return quoted ? $"'{replacement}'" : replacement;
            });
        }

        public static string RewriteFormulaReferences(string formulaDefinition, string sourceEntityName,
            string targetEntityName, string sourceAttributeName, string targetAttributeName,
            Models.FormulaRelationshipMapping relationshipMapping = null)
        {
            if (string.IsNullOrWhiteSpace(formulaDefinition)) return formulaDefinition;

            var result = formulaDefinition;
            var detectedSource = sourceEntityName;

            if (string.IsNullOrWhiteSpace(detectedSource))
            {
                const string marker = "EntityName=\"";
                var start = result.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (start >= 0)
                {
                    start += marker.Length;
                    var end = result.IndexOf('"', start);
                    if (end > start) detectedSource = result.Substring(start, end - start);
                }
            }

            if (!string.IsNullOrWhiteSpace(detectedSource) &&
                !string.IsNullOrWhiteSpace(targetEntityName) &&
                !detectedSource.Equals(targetEntityName, StringComparison.OrdinalIgnoreCase))
            {
                result = ReplaceOrdinalIgnoreCase(result, $"relatedlinked_{detectedSource}_", $"relatedlinked_{targetEntityName}_");
                result = ReplaceOrdinalIgnoreCase(result, $".{detectedSource}_", $".{targetEntityName}_");
                result = ReplaceOrdinalIgnoreCase(result, $"EntityName=\"{detectedSource}\"", $"EntityName=\"{targetEntityName}\"");
                result = ReplaceOrdinalIgnoreCase(result, $"New Entity(&quot;{detectedSource}&quot;)", $"New Entity(&quot;{targetEntityName}&quot;)");
                result = ReplaceOrdinalIgnoreCase(result, $"New Entity(\"{detectedSource}\")", $"New Entity(\"{targetEntityName}\")");
            }

            if (!string.IsNullOrWhiteSpace(sourceAttributeName) &&
                !string.IsNullOrWhiteSpace(targetAttributeName) &&
                !sourceAttributeName.Equals(targetAttributeName, StringComparison.OrdinalIgnoreCase))
            {
                result = ReplaceOrdinalIgnoreCase(result, $"Attribute=\"{sourceAttributeName}\"", $"Attribute=\"{targetAttributeName}\"");
            }

            if (relationshipMapping != null)
            {
                result = ReplaceOrdinalIgnoreCase(result, relationshipMapping.SourceRelationshipName, relationshipMapping.TargetRelationshipName);
                result = ReplaceOrdinalIgnoreCase(result, relationshipMapping.SourceLookupAttribute, relationshipMapping.TargetLookupAttribute);
            }

            return result;
        }

        private static readonly Regex TimeFunctionRegex = new(
            @"\b(?:NOW|UtcNow|UTCNow|Today|UTCToday|CurrentDateTime)\s*\(",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RelatedLookupRegex = new(
            @"related_([a-zA-Z0-9_]+)#",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PowerFxDotAccessRegex = new(
            @"(?:(?:'([^']+)')|([\p{L}_][\p{L}\p{Nd}_]*))\s*\.\s*(?:(?:'([^']+)')|([\p{L}_][\p{L}\p{Nd}_]*))",
            RegexOptions.Compiled);

        public static Models.FormulaDependenciesInfo ExtractDependencies(
            string entityLogicalName,
            AttributeMetadata attribute,
            IReadOnlyList<AttributeMetadata> entityAttributes = null)
        {
            if (attribute == null || attribute.SourceType is not (1 or 2 or 3))
                return null;

            var rawFormula = FormulaColumnSpec.ReadDefinition(attribute);
            if (string.IsNullOrWhiteSpace(rawFormula))
                return null;

            var tableMap = new Dictionary<(string Table, string ViaLookup), HashSet<string>>(TableKeyComparer.Instance);
            var attrByName = new Dictionary<string, AttributeMetadata>(StringComparer.OrdinalIgnoreCase);
            if (entityAttributes != null)
            {
                foreach (var a in entityAttributes)
                {
                    if (!string.IsNullOrWhiteSpace(a.LogicalName))
                        attrByName[a.LogicalName] = a;
                    if (!string.IsNullOrWhiteSpace(a.SchemaName) && !attrByName.ContainsKey(a.SchemaName))
                        attrByName[a.SchemaName] = a;
                }
            }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var timeDependent = false;

            void Collect(AttributeMetadata currentAttr, string currentRaw)
            {
                if (currentAttr == null || string.IsNullOrWhiteSpace(currentRaw))
                    return;
                if (!string.IsNullOrWhiteSpace(currentAttr.LogicalName) && !visited.Add(currentAttr.LogicalName))
                    return;

                var localNewColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (TimeFunctionRegex.IsMatch(currentRaw))
                    timeDependent = true;

                if (currentAttr.SourceType is 1 or 2)
                {
                    ExtractFromXaml(entityLogicalName, currentAttr.LogicalName, currentRaw, tableMap, localNewColumns, ref timeDependent);
                }
                else if (currentAttr.SourceType == 3)
                {
                    ExtractFromPowerFx(entityLogicalName, currentAttr.LogicalName, currentRaw, attrByName, tableMap, localNewColumns);
                }

                // Recursively expand any nested calculated/rollup/formula columns on the same table
                foreach (var col in localNewColumns)
                {
                    if (attrByName.TryGetValue(col, out var nested) && nested.SourceType is 1 or 2 or 3)
                    {
                        var nestedRaw = FormulaColumnSpec.ReadDefinition(nested);
                        if (!string.IsNullOrWhiteSpace(nestedRaw))
                            Collect(nested, nestedRaw);
                    }
                }
            }

            Collect(attribute, rawFormula);

            // Remove self-reference on primary entity if present
            if (!string.IsNullOrWhiteSpace(entityLogicalName) && !string.IsNullOrWhiteSpace(attribute.LogicalName))
            {
                var selfKey = (entityLogicalName, (string)null);
                if (tableMap.TryGetValue(selfKey, out var selfCols))
                {
                    selfCols.Remove(attribute.LogicalName);
                    if (selfCols.Count == 0)
                        tableMap.Remove(selfKey);
                }
            }

            var ordered = tableMap
                .OrderByDescending(kv => string.Equals(kv.Key.Table, entityLogicalName, StringComparison.OrdinalIgnoreCase) && kv.Key.ViaLookup == null)
                .ThenBy(kv => kv.Key.Table, StringComparer.OrdinalIgnoreCase)
                .ThenBy(kv => kv.Key.ViaLookup ?? "", StringComparer.OrdinalIgnoreCase)
                .Select(kv => new Models.FormulaTableDependency
                {
                    Table = kv.Key.Table,
                    ViaLookup = kv.Key.ViaLookup,
                    Columns = kv.Value.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList()
                })
                .ToList();

            var hasCrossTable = ordered.Any(t => !string.Equals(t.Table, entityLogicalName, StringComparison.OrdinalIgnoreCase));

            return new Models.FormulaDependenciesInfo
            {
                ByTable = ordered,
                TimeDependent = timeDependent,
                HasCrossTableDependencies = hasCrossTable
            };
        }

        private static void ExtractFromXaml(
            string primaryEntity,
            string selfAttribute,
            string xaml,
            Dictionary<(string Table, string ViaLookup), HashSet<string>> tableMap,
            HashSet<string> localColumns,
            ref bool timeDependent)
        {
            try
            {
                var doc = XDocument.Parse(xaml);
                foreach (var el in doc.Descendants())
                {
                    var localName = el.Name.LocalName;
                    if (string.Equals(localName, "SetEntityProperty", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (string.Equals(localName, "ActivityReference", StringComparison.OrdinalIgnoreCase))
                    {
                        var displayName = el.Attribute("DisplayName")?.Value ?? "";
                        if (displayName.Contains("Now", StringComparison.OrdinalIgnoreCase))
                            timeDependent = true;
                    }
                    else if (string.Equals(localName, "InArgument", StringComparison.OrdinalIgnoreCase) &&
                             string.Equals(el.Value?.Trim(), "Now", StringComparison.OrdinalIgnoreCase) &&
                             el.Attributes().Any(a => a.Name.LocalName == "Key" && string.Equals(a.Value, "ExpressionOperator", StringComparison.OrdinalIgnoreCase)))
                    {
                        timeDependent = true;
                    }

                    var attr = el.Attribute("Attribute")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(attr))
                        continue;

                    var entity = el.Attribute("EntityName")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(entity))
                        entity = primaryEntity;

                    string viaLookup = null;
                    var entityExpr = el.Attribute("Entity")?.Value ?? "";
                    var relMatch = RelatedLookupRegex.Match(entityExpr);
                    if (relMatch.Success)
                        viaLookup = relMatch.Groups[1].Value;

                    if (string.Equals(entity, primaryEntity, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(attr, selfAttribute, StringComparison.OrdinalIgnoreCase))
                        continue;

                    AddColumn(tableMap, entity, viaLookup, attr);
                    if (string.Equals(entity, primaryEntity, StringComparison.OrdinalIgnoreCase) && viaLookup == null)
                        localColumns.Add(attr);
                }
            }
            catch
            {
                // Non-XML or malformed XAML: skip gracefully (rawFormulaDefinition is still returned)
            }
        }

        private static void ExtractFromPowerFx(
            string primaryEntity,
            string selfAttribute,
            string formula,
            Dictionary<string, AttributeMetadata> attrByName,
            Dictionary<(string Table, string ViaLookup), HashSet<string>> tableMap,
            HashSet<string> localColumns)
        {
            // Strip string literals and comments first so we never false-match text inside quotes
            var stripped = PowerFxTokens.Replace(formula, m => m.Value[0] is '"' or '/' ? " " : m.Value);

            var dotRightPositions = new HashSet<int>();
            foreach (Match m in PowerFxDotAccessRegex.Matches(stripped))
            {
                var left = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim();
                var right = (m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value).Trim();
                dotRightPositions.Add(m.Groups[3].Success ? m.Groups[3].Index : m.Groups[4].Index);

                if (string.Equals(left, "ThisRecord", StringComparison.OrdinalIgnoreCase))
                {
                    var resolved = ResolveLocalLogicalName(right, attrByName);
                    if (resolved != null && !string.Equals(resolved, selfAttribute, StringComparison.OrdinalIgnoreCase))
                    {
                        AddColumn(tableMap, primaryEntity, null, resolved);
                        localColumns.Add(resolved);
                    }
                    continue;
                }

                if (attrByName.TryGetValue(left, out var leftAttr) && leftAttr is LookupAttributeMetadata lookup)
                {
                    AddColumn(tableMap, primaryEntity, null, lookup.LogicalName);
                    localColumns.Add(lookup.LogicalName);

                    var targets = lookup.Targets ?? Array.Empty<string>();
                    foreach (var target in targets.Where(t => !string.IsNullOrWhiteSpace(t)))
                        AddColumn(tableMap, target, lookup.LogicalName, right.ToLowerInvariant());
                }
            }

            foreach (Match m in PowerFxTokens.Matches(stripped))
            {
                var token = m.Value;
                if (token.Length == 0 || token[0] is '"' or '/')
                    continue;

                var startIdx = token[0] == '\'' ? m.Index + 1 : m.Index;
                if (dotRightPositions.Contains(startIdx))
                    continue;

                var ident = token[0] == '\'' ? token[1..^1] : token;
                var resolved = ResolveLocalLogicalName(ident, attrByName);
                if (resolved != null && !string.Equals(resolved, selfAttribute, StringComparison.OrdinalIgnoreCase))
                {
                    AddColumn(tableMap, primaryEntity, null, resolved);
                    localColumns.Add(resolved);
                }
            }
        }

        private static string ResolveLocalLogicalName(string ident, Dictionary<string, AttributeMetadata> attrByName)
        {
            if (string.IsNullOrWhiteSpace(ident)) return null;
            return attrByName.TryGetValue(ident, out var meta) ? meta.LogicalName : null;
        }

        private static void AddColumn(Dictionary<(string Table, string ViaLookup), HashSet<string>> tableMap,
            string table, string viaLookup, string column)
        {
            if (string.IsNullOrWhiteSpace(table) || string.IsNullOrWhiteSpace(column))
                return;
            var key = (table.ToLowerInvariant(), string.IsNullOrWhiteSpace(viaLookup) ? null : viaLookup.ToLowerInvariant());
            if (!tableMap.TryGetValue(key, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                tableMap[key] = set;
            }
            set.Add(column.ToLowerInvariant());
        }

        private sealed class TableKeyComparer : IEqualityComparer<(string Table, string ViaLookup)>
        {
            public static readonly TableKeyComparer Instance = new();
            public bool Equals((string Table, string ViaLookup) x, (string Table, string ViaLookup) y) =>
                string.Equals(x.Table, y.Table, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.ViaLookup, y.ViaLookup, StringComparison.OrdinalIgnoreCase);
            public int GetHashCode((string Table, string ViaLookup) obj) =>
                HashCode.Combine(
                    obj.Table?.ToLowerInvariant() ?? "",
                    obj.ViaLookup?.ToLowerInvariant() ?? "");
        }

        private static string ReplaceOrdinalIgnoreCase(string input, string oldValue, string newValue)
        {
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(oldValue) || newValue == null) return input;

            var startIndex = 0;
            while (true)
            {
                var index = input.IndexOf(oldValue, startIndex, StringComparison.OrdinalIgnoreCase);
                if (index < 0) return input;
                input = input.Substring(0, index) + newValue + input.Substring(index + oldValue.Length);
                startIndex = index + newValue.Length;
            }
        }
    }
}
