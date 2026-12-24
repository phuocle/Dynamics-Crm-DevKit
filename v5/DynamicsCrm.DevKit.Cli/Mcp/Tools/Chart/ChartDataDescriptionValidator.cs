using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Chart
{
    internal sealed class ValidatedDataDescription
    {
        public string Xml { get; init; }
        public string EntityName { get; init; }
        public List<string> MeasureAliases { get; init; }
        public List<string> ReferencedColumns { get; init; }
        public int GroupByCount { get; init; }
    }

    internal static class ChartDataDescriptionValidator
    {
        internal static readonly XmlReaderSettings SafeXmlReaderSettings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 0,
            IgnoreComments = false,
            IgnoreWhitespace = false
        };

        internal static (string Error, string Hint) CheckConflictWithSpecParameters(
            string datadescription,
            string groupByColInput,
            string aggregateColInput,
            string aggregateTypeInput,
            string measuresInput,
            string filterInput,
            string secondaryGroupByColInput,
            string dateGroupingInput,
            int? topCount,
            int? bottomCount)
        {
            if (string.IsNullOrWhiteSpace(datadescription))
                return (null, null);

            var conflicts = new List<string>();
            if (!string.IsNullOrWhiteSpace(groupByColInput)) conflicts.Add("group_by_column");
            if (!string.IsNullOrWhiteSpace(aggregateColInput)) conflicts.Add("aggregate_column");
            if (!string.IsNullOrWhiteSpace(aggregateTypeInput)) conflicts.Add("aggregate_type");
            if (!string.IsNullOrWhiteSpace(measuresInput)) conflicts.Add("measures");
            if (!string.IsNullOrWhiteSpace(filterInput)) conflicts.Add("filter");
            if (!string.IsNullOrWhiteSpace(secondaryGroupByColInput)) conflicts.Add("secondary_group_by_column");
            if (!string.IsNullOrWhiteSpace(dateGroupingInput)) conflicts.Add("date_grouping");
            if (topCount.HasValue) conflicts.Add("top_count");
            if (bottomCount.HasValue) conflicts.Add("bottom_count");

            if (conflicts.Count == 0)
                return (null, null);

            return (
                $"datadescription cannot be combined with XML-generating spec parameter(s): {string.Join(", ", conflicts)}.",
                "Pass either raw datadescription XML OR the structured spec parameters (group_by_column, aggregate_column, aggregate_type, measures, filter), not both."
            );
        }

        internal static XDocument ParseXmlSafe(string xml)
        {
            using var stringReader = new StringReader(xml);
            using var xmlReader = XmlReader.Create(stringReader, SafeXmlReaderSettings);
            return XDocument.Load(xmlReader);
        }

        internal static (ValidatedDataDescription Result, string Error, string Hint) Validate(
            IOrganizationService orgService,
            string rawXml,
            string expectedEntityLogicalName)
        {
            if (string.IsNullOrWhiteSpace(rawXml))
                return (null, "datadescription XML cannot be empty.", "Provide a valid <datadefinition> or <datadescription> XML payload.");

            var trimmed = rawXml.Trim();
            XDocument doc;
            try
            {
                doc = ParseXmlSafe(trimmed);
            }
            catch (XmlException ex)
            {
                if (ex.Message.Contains("DTD", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Contains("<!ENTITY", StringComparison.OrdinalIgnoreCase))
                {
                    return (null,
                        $"datadescription XML rejected: DTD/XXE processing is prohibited ({ex.Message}).",
                        "Remove any <!DOCTYPE> or <!ENTITY> declarations from datadescription XML.");
                }

                return (null,
                    $"datadescription XML syntax error: {ex.Message}",
                    "Fix the malformed XML in datadescription and retry.");
            }

            var root = doc.Root;
            if (root == null ||
                (!root.Name.LocalName.Equals("datadefinition", StringComparison.OrdinalIgnoreCase) &&
                 !root.Name.LocalName.Equals("datadescription", StringComparison.OrdinalIgnoreCase)))
            {
                return (null,
                    $"datadescription root element must be <datadefinition> or <datadescription>, found '<{root?.Name.LocalName ?? "null"}>'.",
                    "Wrap <fetchcollection> and <categorycollection> inside <datadefinition> (or <datadescription>).");
            }

            var fetchCollection = root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("fetchcollection", StringComparison.OrdinalIgnoreCase));
            var fetchElem = fetchCollection?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("fetch", StringComparison.OrdinalIgnoreCase));
            var entityElem = fetchElem?.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase));
            if (fetchCollection == null || fetchElem == null || entityElem == null)
            {
                return (null,
                    "datadescription must contain <fetchcollection><fetch><entity name=\"...\">.",
                    "Include a valid FetchXML <fetchcollection><fetch aggregate=\"true\"><entity name=\"<table>\"> section.");
            }

            var entityName = entityElem.Attribute("name")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(entityName))
            {
                return (null,
                    "datadescription <entity> element must specify a non-empty 'name' attribute.",
                    "Set <entity name=\"<table_logical_name>\"> matching the target table.");
            }

            if (!string.IsNullOrWhiteSpace(expectedEntityLogicalName) &&
                !string.Equals(entityName, expectedEntityLogicalName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return (null,
                    $"datadescription <entity name=\"{entityName}\"> does not match target table '{expectedEntityLogicalName.Trim()}'.",
                    $"Update <entity name=\"{expectedEntityLogicalName.Trim()}\"> or select a chart belonging to '{entityName}'.");
            }

            var directAttributes = entityElem.Elements()
                .Where(e => e.Name.LocalName.Equals("attribute", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var groupByCount = directAttributes.Count(a =>
                string.Equals(a.Attribute("groupby")?.Value, "true", StringComparison.OrdinalIgnoreCase));
            if (groupByCount < 1)
            {
                return (null,
                    "datadescription must contain at least one <attribute groupby=\"true\" ...> element.",
                    "Add a category grouping attribute with groupby=\"true\" and an alias.");
            }
            if (groupByCount > 2)
            {
                return (null,
                    $"datadescription cannot contain more than two groupby='true' attributes (found {groupByCount}).",
                    "Dataverse charts support at most one primary and one secondary groupby attribute.");
            }

            var definedAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var referencedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var attr in directAttributes)
            {
                var alias = attr.Attribute("alias")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(alias))
                    definedAliases.Add(alias);

                var colName = attr.Attribute("name")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(colName))
                    referencedColumns.Add(colName);
            }

            CollectDirectFilterColumns(entityElem, referencedColumns);

            var categoryCollection = root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("categorycollection", StringComparison.OrdinalIgnoreCase));
            if (categoryCollection == null)
            {
                return (null,
                    "datadescription must contain a <categorycollection> element.",
                    "Add <categorycollection><category><measurecollection><measure alias=\"...\" /></measurecollection></category></categorycollection>.");
            }

            var categories = categoryCollection.Elements()
                .Where(e => e.Name.LocalName.Equals("category", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (categories.Count == 0)
            {
                return (null,
                    "datadescription <categorycollection> must contain a <category> element.",
                    "Add a <category> element with one or more <measurecollection> entries.");
            }
            if (categories.Count > 1)
            {
                return (null,
                    $"datadescription categorycollection must contain at most one <category> element (found {categories.Count}).",
                    "Combine all <measurecollection> entries inside a single <category> element.");
            }

            var measureCollections = categories[0].Elements()
                .Where(e => e.Name.LocalName.Equals("measurecollection", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (measureCollections.Count == 0)
            {
                return (null,
                    "datadescription <category> must contain at least one <measurecollection> element.",
                    "Add <measurecollection><measure alias=\"...\" /></measurecollection> referencing your aggregate attribute alias.");
            }

            var measureAliases = new List<string>();
            foreach (var mc in measureCollections)
            {
                var measures = mc.Elements()
                    .Where(e => e.Name.LocalName.Equals("measure", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (measures.Count == 0)
                {
                    return (null,
                        "datadescription <measurecollection> must contain at least one <measure alias=\"...\" /> element.",
                        "Add <measure alias=\"<aggregate_alias>\" /> inside each <measurecollection>.");
                }

                foreach (var measure in measures)
                {
                    var alias = measure.Attribute("alias")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(alias))
                    {
                        return (null,
                            "datadescription <measure> element must specify a non-empty 'alias' attribute.",
                            "Set alias=\"<aggregate_alias>\" matching an <attribute alias=\"...\"> in <entity>.");
                    }

                    if (!definedAliases.Contains(alias))
                    {
                        return (null,
                            $"datadescription <measure alias=\"{alias}\"> does not match any <attribute alias=\"...\"> in <entity name=\"{entityName}\">.",
                            "Ensure every <measure alias=\"...\"> references an aggregate <attribute alias=\"...\"> defined in <fetch><entity>.");
                    }

                    measureAliases.Add(alias);
                }
            }

            if (orgService != null && referencedColumns.Count > 0)
            {
                var (metaErr, metaHint) = ValidateColumnsAgainstMetadata(orgService, entityName.ToLowerInvariant(), referencedColumns);
                if (metaErr != null)
                    return (null, metaErr, metaHint);
            }

            return (new ValidatedDataDescription
            {
                Xml = trimmed,
                EntityName = entityName.ToLowerInvariant(),
                MeasureAliases = measureAliases,
                ReferencedColumns = referencedColumns.ToList(),
                GroupByCount = groupByCount
            }, null, null);
        }

        internal static bool AreXmlEquivalent(string expectedXml, string actualXml)
        {
            if (string.Equals(expectedXml?.Trim(), actualXml?.Trim(), StringComparison.Ordinal))
                return true;

            if (string.IsNullOrWhiteSpace(expectedXml) || string.IsNullOrWhiteSpace(actualXml))
                return false;

            try
            {
                var expectedDoc = ParseXmlSafe(expectedXml.Trim());
                var actualDoc = ParseXmlSafe(actualXml.Trim());
                return XNode.DeepEquals(expectedDoc, actualDoc);
            }
            catch
            {
                return false;
            }
        }

        private static void CollectDirectFilterColumns(XElement parent, HashSet<string> columns)
        {
            foreach (var child in parent.Elements())
            {
                if (child.Name.LocalName.Equals("link-entity", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (child.Name.LocalName.Equals("condition", StringComparison.OrdinalIgnoreCase))
                {
                    var attrName = child.Attribute("attribute")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(attrName))
                        columns.Add(attrName);
                }
                else if (child.Name.LocalName.Equals("filter", StringComparison.OrdinalIgnoreCase))
                {
                    CollectDirectFilterColumns(child, columns);
                }
            }
        }

        private static (string Error, string Hint) ValidateColumnsAgainstMetadata(
            IOrganizationService orgService,
            string entityLogicalName,
            HashSet<string> referencedColumns)
        {
            try
            {
                var response = orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityLogicalName,
                    EntityFilters = EntityFilters.Attributes,
                    RetrieveAsIfPublished = true
                }) as RetrieveEntityResponse;

                var attributes = response?.EntityMetadata?.Attributes;
                if (attributes == null || attributes.Length == 0)
                    return (null, null);

                var validColumns = new HashSet<string>(
                    attributes.Where(a => !string.IsNullOrWhiteSpace(a.LogicalName)).Select(a => a.LogicalName),
                    StringComparer.OrdinalIgnoreCase);

                var missing = referencedColumns
                    .Where(c => !validColumns.Contains(c))
                    .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (missing.Count > 0)
                {
                    return (
                        $"datadescription references unknown column(s) on table '{entityLogicalName}': {string.Join(", ", missing)}.",
                        "Use inspect_metadata(resource='tables') to verify column logical names before saving."
                    );
                }

                return (null, null);
            }
            catch (FaultException ex)
            {
                if (ex.Message.Contains("Could not find", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
                {
                    return (
                        $"Table '{entityLogicalName}' referenced in datadescription was not found in Dataverse metadata: {ex.Message}",
                        "Use inspect_metadata(resource='tables') to verify the table logical name."
                    );
                }

                return (null, null);
            }
            catch
            {
                return (null, null);
            }
        }
    }
}
