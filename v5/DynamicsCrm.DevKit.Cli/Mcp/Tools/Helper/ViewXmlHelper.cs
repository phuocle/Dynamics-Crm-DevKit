using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class ViewXmlHelper
    {
        private static XmlSchemaSet _cachedLayoutSchemaSet;
        private static XmlSchemaSet _cachedFetchSchemaSet;
        private static readonly object _layoutSchemaLock = new();
        private static readonly object _fetchSchemaLock = new();

        // ── XML Utilities ─────────────────────────────────────────────────

        public static string StripXmlDeclaration(string xml)
        {
            if (xml.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            {
                var endIndex = xml.IndexOf("?>", StringComparison.Ordinal);
                if (endIndex >= 0)
                    return xml.Substring(endIndex + 2).TrimStart();
            }
            return xml;
        }

        public static string StripXmlComments(string content)
        {
            var sb = new StringBuilder(content.Length);
            foreach (var line in content.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("<!--") && trimmed.EndsWith("-->"))
                    continue;
                if (!string.IsNullOrWhiteSpace(trimmed))
                    sb.AppendLine(line.TrimEnd('\r'));
            }
            return sb.ToString().Trim();
        }

        public static string PrettyPrintXml(string xml)
        {
            try
            {
                var doc = XDocument.Parse(xml);
                var settings = new XmlWriterSettings
                {
                    Indent = true,
                    IndentChars = "  ",
                    OmitXmlDeclaration = true
                };
                var sb = new StringBuilder(xml.Length + 256);
                using (var writer = XmlWriter.Create(sb, settings))
                {
                    doc.WriteTo(writer);
                }
                return sb.ToString();
            }
            catch
            {
                return xml;
            }
        }

        // ── XSD Validation ────────────────────────────────────────────────

        public static (List<string> Errors, List<string> Warnings) ValidateLayoutXml(string layoutXml)
        {
            var xmlToValidate = StripControlDescriptionsForXsd(layoutXml);
            return ValidateXml(xmlToValidate, GetLayoutSchemaSet(), "LayoutXML");
        }

        private static string StripControlDescriptionsForXsd(string layoutXml)
        {
            if (string.IsNullOrWhiteSpace(layoutXml) ||
                layoutXml.IndexOf("controlDescriptions", StringComparison.OrdinalIgnoreCase) < 0)
                return layoutXml;
            try
            {
                var doc = XDocument.Parse(layoutXml);
                var root = doc.Root;
                if (root == null || !string.Equals(root.Name.LocalName, "grid", StringComparison.OrdinalIgnoreCase))
                    return layoutXml;
                var removed = false;
                foreach (var el in root.Elements()
                    .Where(e => string.Equals(e.Name.LocalName, "controlDescriptions", StringComparison.OrdinalIgnoreCase))
                    .ToList())
                {
                    el.Remove();
                    removed = true;
                }
                return removed ? doc.ToString(SaveOptions.DisableFormatting) : layoutXml;
            }
            catch
            {
                return layoutXml;
            }
        }

        public static (List<string> Errors, List<string> Warnings) ValidateFetchXml(string fetchXml)
        {
            return ValidateXml(fetchXml, GetFetchSchemaSet(), "FetchXML");
        }

        private static (List<string> Errors, List<string> Warnings) ValidateXml(
            string xml, XmlSchemaSet schemaSet, string xmlType)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            try
            {
                if (schemaSet == null || schemaSet.Count == 0)
                    return (errors, warnings);

                var settings = new XmlReaderSettings
                {
                    ValidationType = ValidationType.Schema,
                    Schemas = schemaSet
                };

                settings.ValidationEventHandler += (sender, e) =>
                {
                    var location = "";
                    if (e.Exception?.LineNumber > 0)
                        location = $"Line {e.Exception.LineNumber}, Col {e.Exception.LinePosition}: ";

                    var message = e.Message;

                    if (IsSchemaEvolutionError(message))
                    {
                        warnings.Add($"{xmlType} Warning: {location}{message}");
                    }
                    else if (e.Severity == XmlSeverityType.Warning)
                    {
                        warnings.Add($"{xmlType} Warning: {location}{message}");
                    }
                    else
                    {
                        errors.Add($"{xmlType} Error: {location}{message}");
                    }
                };

                using var stringReader = new StringReader(xml);
                using var xmlReader = XmlReader.Create(stringReader, settings);
                while (xmlReader.Read()) { }
            }
            catch (XmlException xmlEx)
            {
                errors.Add($"{xmlType} Error: XML Parsing Error at Line {xmlEx.LineNumber}, Col {xmlEx.LinePosition}: {xmlEx.Message}");
            }
            catch (Exception ex)
            {
                errors.Add($"{xmlType} Error: Validation failed: {ex.Message}");
            }

            return (errors, warnings);
        }

        private static bool IsSchemaEvolutionError(string message)
        {
            return message.Contains("attribute is not declared") ||
                   message.Contains("is not declared");
        }

        // ── Sync Validation ───────────────────────────────────────────────

        public static List<string> ValidateSync(string fetchXml, string layoutXml) =>
            ValidateSyncWithWarnings(fetchXml, layoutXml, queryType: null).Errors;

        public static (List<string> Errors, List<string> Warnings) ValidateSyncWithWarnings(
            string fetchXml, string layoutXml, int? queryType = null)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            try
            {
                var fetchDoc = XDocument.Parse(fetchXml);
                var layoutDoc = XDocument.Parse(layoutXml);

                var mainEntity = fetchDoc.Root?.Element("entity");
                var fetchAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (mainEntity != null)
                {
                    foreach (var attr in mainEntity.Elements("attribute"))
                    {
                        var name = attr.Attribute("name")?.Value;
                        if (name != null)
                            fetchAttributes.Add(name);
                    }
                }

                var layoutCells = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cell in layoutDoc.Descendants("cell"))
                {
                    var name = cell.Attribute("name")?.Value;
                    if (name != null)
                        layoutCells.Add(name);
                }

                var rowId = layoutDoc.Descendants("row")
                    .Select(r => r.Attribute("id")?.Value)
                    .FirstOrDefault();

                var allowQueryOnlyColumns = SupportsQueryOnlyFetchColumns(queryType, rowId, fetchAttributes);

                foreach (var attr in fetchAttributes)
                {
                    if (string.Equals(attr, rowId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!layoutCells.Contains(attr))
                    {
                        if (allowQueryOnlyColumns)
                            warnings.Add($"Sync: '{attr}' in FetchXML is a query-only column (no matching <cell> in LayoutXML) — allowed for this view type.");
                        else
                            errors.Add($"Sync: '{attr}' in FetchXML has no matching <cell> in LayoutXML — column will be fetched but not displayed");
                    }
                }

                var linkAliases = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                if (mainEntity != null)
                {
                    foreach (var link in mainEntity.Descendants("link-entity"))
                    {
                        var alias = link.Attribute("alias")?.Value;
                        if (alias != null)
                        {
                            if (!linkAliases.TryGetValue(alias, out var attrs))
                            {
                                attrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                linkAliases[alias] = attrs;
                            }
                            foreach (var attr in link.Elements("attribute"))
                            {
                                var attrName = attr.Attribute("name")?.Value;
                                if (!string.IsNullOrWhiteSpace(attrName))
                                    attrs.Add(attrName);
                            }
                        }
                    }
                }

                foreach (var cell in layoutCells)
                {
                    if (string.Equals(cell, rowId, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (cell.Contains("."))
                    {
                        var dotIndex = cell.IndexOf('.');
                        var alias = cell.Substring(0, dotIndex);
                        var linkedField = cell.Substring(dotIndex + 1);
                        if (!linkAliases.TryGetValue(alias, out var linkedAttrs))
                            errors.Add($"Sync: '{cell}' in LayoutXML references alias '{alias}' but no <link-entity alias=\"{alias}\"> exists in FetchXML");
                        else if (linkedAttrs.Count > 0 && !string.IsNullOrWhiteSpace(linkedField) && !linkedAttrs.Contains(linkedField))
                            errors.Add($"Sync: '{cell}' in LayoutXML references attribute '{linkedField}' on alias '{alias}', which is missing from <link-entity alias=\"{alias}\"> in FetchXML");
                        continue;
                    }
                    if (!fetchAttributes.Contains(cell))
                        errors.Add($"Sync: '{cell}' in LayoutXML has no matching <attribute> in FetchXML — column header shows but data is empty");
                }

                if (mainEntity != null)
                {
                    foreach (var order in mainEntity.Elements("order"))
                    {
                        var orderAttr = order.Attribute("attribute")?.Value;
                        if (orderAttr != null && !layoutCells.Contains(orderAttr) &&
                            !string.Equals(orderAttr, rowId, StringComparison.OrdinalIgnoreCase))
                        {
                            if (allowQueryOnlyColumns && fetchAttributes.Contains(orderAttr))
                                warnings.Add($"Sync: <order attribute=\"{orderAttr}\"> sorts on a query-only FetchXML column without a visible <cell> — allowed for this view type.");
                            else
                                errors.Add($"Sync: <order attribute=\"{orderAttr}\"> in FetchXML but '{orderAttr}' has no <cell> in LayoutXML — sort column must be visible");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                errors.Add($"Sync: Failed to parse XMLs for sync check — {ex.Message}");
            }

            return (errors, warnings);
        }

        internal static bool SupportsQueryOnlyFetchColumns(
            int? queryType,
            string rowId,
            HashSet<string> fetchAttributes)
        {
            // Lookup (64), Associated (2), QuickFind (4), and AdvancedFind (1) views routinely
            // select query-only columns (e.g. parentpositionid in Position Lookup View) without
            // rendering a <cell> in LayoutXML.
            if (queryType is 64 or 4 or 2 or 1)
                return true;

            // Business Process Flow backing-entity views (including querytype=0 Public views)
            // use businessprocessflowinstanceid as primary key and routinely fetch BPF runtime
            // columns (activestageid, traversedpath, processid, bpf_*id) without visible cells.
            if (string.Equals(rowId, "businessprocessflowinstanceid", StringComparison.OrdinalIgnoreCase))
                return true;

            if (fetchAttributes != null)
            {
                if (fetchAttributes.Contains("businessprocessflowinstanceid"))
                    return true;

                if (fetchAttributes.Contains("activestageid") &&
                    (fetchAttributes.Contains("processid") ||
                     fetchAttributes.Contains("traversedpath") ||
                     fetchAttributes.Any(a => a.StartsWith("bpf_", StringComparison.OrdinalIgnoreCase))))
                    return true;
            }

            return false;
        }

        // ── Quick Find Validation ─────────────────────────────────────────

        public static List<string> ValidateQuickFindPreservation(string currentFetchXml, string newFetchXml)
        {
            var errors = new List<string>();
            try
            {
                var currentHasQF = currentFetchXml.Contains("isquickfindfields");
                var newHasQF = newFetchXml.Contains("isquickfindfields");

                if (currentHasQF && !newHasQF)
                {
                    errors.Add(
                        "QuickFind: The isquickfindfields filter was REMOVED from FetchXML. " +
                        "This will BREAK the search bar for all users. Quick Find views MUST have a " +
                        "<filter type=\"or\" isquickfindfields=\"1\"> block. " +
                        "Restore the filter and retry.");
                }
            }
            catch (Exception ex)
            {
                errors.Add($"QuickFind: Failed to check isquickfindfields preservation — {ex.Message}");
            }
            return errors;
        }

        // ── Cell Attribute Patching ───────────────────────────────────────

        public static (string PatchedXml, List<string> Errors, List<string> Warnings) ApplyCellAttributeUpdates(
            string layoutXml, IReadOnlyList<CellUpdateInstruction> updates)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            XDocument doc;
            try
            {
                doc = XDocument.Parse(layoutXml);
            }
            catch (Exception ex)
            {
                errors.Add($"Failed to parse LayoutXML: {ex.Message}");
                return (null, errors, warnings);
            }

            var cells = doc.Descendants("cell").ToList();

            foreach (var update in updates)
            {
                var cell = cells.FirstOrDefault(c =>
                    string.Equals(c.Attribute("name")?.Value, update.CellName, StringComparison.OrdinalIgnoreCase));

                if (cell == null)
                {
                    errors.Add($"Cell '{update.CellName}' not found in LayoutXML");
                    continue;
                }

                if (update.SetAttributes != null)
                {
                    foreach (var kvp in update.SetAttributes)
                        cell.SetAttributeValue(kvp.Key, kvp.Value);
                }

                if (update.RemoveAttributes != null)
                {
                    foreach (var attrName in update.RemoveAttributes)
                        cell.Attribute(attrName)?.Remove();
                }
            }

            if (errors.Count > 0)
                return (null, errors, warnings);

            foreach (var cell in cells)
            {
                var hasIconWr = cell.Attribute("imageproviderwebresource") != null;
                var hasIconFn = cell.Attribute("imageproviderfunctionname") != null;
                var cellName = cell.Attribute("name")?.Value ?? "";

                if (hasIconWr && !hasIconFn)
                    warnings.Add($"Warning: cell '{cellName}' has imageproviderwebresource without imageproviderfunctionname");
                else if (hasIconFn && !hasIconWr)
                    warnings.Add($"Warning: cell '{cellName}' has imageproviderfunctionname without imageproviderwebresource");
            }

            var patchedXml = doc.Root.ToString(SaveOptions.DisableFormatting);
            return (patchedXml, errors, warnings);
        }

        // ── Schema Loading ────────────────────────────────────────────────

        private static readonly HashSet<string> NotableCustomCellAttrs = new(StringComparer.OrdinalIgnoreCase)
        {
            "ishidden",
            "imageproviderwebresource",
            "imageproviderfunctionname",
            "disableSorting",
            "cellpreview",
            "cellType",
            "disableMetaDataBinding",
            "label",
            "desc"
        };

        /// <summary>
        /// Carry over all cell attributes (except name — the match key), custom &lt;grid&gt;/&lt;row&gt;
        /// attributes, and grid-level child elements such as &lt;controlDescriptions&gt; from the current
        /// LayoutXML onto a regenerated LayoutXML, matching cells by name (case-insensitive, incl. alias.field).
        /// </summary>
        public static string MergeCellAttributes(string regeneratedLayoutXml, string currentLayoutXml)
            => MergeLayoutCustomizations(regeneratedLayoutXml, currentLayoutXml).Xml;

        /// <summary>
        /// Carry over user-set &lt;cell&gt; attributes (width, ishidden, imageproviderwebresource, ...),
        /// custom &lt;grid&gt;/&lt;row&gt; attributes, and grid-level child elements (&lt;controlDescriptions&gt;)
        /// from <paramref name="currentLayoutXml"/> onto <paramref name="regeneratedLayoutXml"/>.
        /// Returns warnings when a removed or renamed cell carried notable custom attributes.
        /// </summary>
        public static (string Xml, List<string> DroppedAttributeWarnings) MergeLayoutCustomizations(
            string regeneratedLayoutXml,
            string currentLayoutXml)
        {
            var droppedWarnings = new List<string>();
            if (string.IsNullOrWhiteSpace(regeneratedLayoutXml) || string.IsNullOrWhiteSpace(currentLayoutXml))
                return (regeneratedLayoutXml, droppedWarnings);
            try
            {
                var regenDoc = XDocument.Parse(regeneratedLayoutXml);
                var currentDoc = XDocument.Parse(currentLayoutXml);
                var regenRoot = regenDoc.Root;
                var currentRoot = currentDoc.Root;
                if (regenRoot == null || currentRoot == null)
                    return (regeneratedLayoutXml, droppedWarnings);

                var modified = false;

                // 1. Preserve custom <grid> attributes (keep regen's non-zero object type code if current omitted it)
                foreach (var attr in currentRoot.Attributes())
                {
                    if (string.Equals(attr.Name.LocalName, "object", StringComparison.OrdinalIgnoreCase))
                    {
                        var regenObj = regenRoot.Attribute("object")?.Value;
                        if (!string.IsNullOrWhiteSpace(regenObj) && regenObj != "0" &&
                            (string.IsNullOrWhiteSpace(attr.Value) || attr.Value == "0"))
                            continue;
                    }
                    regenRoot.SetAttributeValue(attr.Name.LocalName, attr.Value);
                    modified = true;
                }

                // 2. Preserve custom <row> attributes (e.g., multiobjectidfield)
                var regenRow = regenRoot.Elements().FirstOrDefault(e =>
                    string.Equals(e.Name.LocalName, "row", StringComparison.OrdinalIgnoreCase));
                var currentRow = currentRoot.Elements().FirstOrDefault(e =>
                    string.Equals(e.Name.LocalName, "row", StringComparison.OrdinalIgnoreCase));
                if (regenRow != null && currentRow != null)
                {
                    foreach (var attr in currentRow.Attributes())
                    {
                        regenRow.SetAttributeValue(attr.Name.LocalName, attr.Value);
                        modified = true;
                    }
                }

                // 3. Preserve <cell> attributes on matching cells & track dropped custom cell attributes
                var oldCells = currentDoc.Descendants("cell")
                    .Where(c => !string.IsNullOrWhiteSpace(c.Attribute("name")?.Value))
                    .GroupBy(c => c.Attribute("name").Value, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var regenCellNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var cell in regenDoc.Descendants("cell"))
                {
                    var name = cell.Attribute("name")?.Value;
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    regenCellNames.Add(name);
                    if (!oldCells.TryGetValue(name, out var oldCell))
                        continue;
                    foreach (var attr in oldCell.Attributes())
                    {
                        if (string.Equals(attr.Name.LocalName, "name", StringComparison.OrdinalIgnoreCase))
                            continue;
                        cell.SetAttributeValue(attr.Name.LocalName, attr.Value);
                        modified = true;
                    }
                }

                foreach (var kv in oldCells)
                {
                    if (regenCellNames.Contains(kv.Key))
                        continue;
                    var droppedAttrs = kv.Value.Attributes()
                        .Where(a => NotableCustomCellAttrs.Contains(a.Name.LocalName) &&
                            (!string.Equals(a.Name.LocalName, "ishidden", StringComparison.OrdinalIgnoreCase) || a.Value == "1"))
                        .Select(a => a.Name.LocalName)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (droppedAttrs.Count > 0)
                    {
                        droppedWarnings.Add(
                            $"Cell '{kv.Key}' was removed or renamed by the new FetchXML; custom attribute(s) [{string.Join(", ", droppedAttrs)}] were not carried over. Pass payload.layoutxml or cell_updates_json if you need to re-apply them.");
                    }
                }

                // 4. Preserve non-<row> grid child elements (e.g., <controlDescriptions> for PCF/Grid controls)
                foreach (var child in currentRoot.Elements())
                {
                    if (string.Equals(child.Name.LocalName, "row", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var existsInRegen = regenRoot.Elements().Any(e =>
                        string.Equals(e.Name.LocalName, child.Name.LocalName, StringComparison.OrdinalIgnoreCase));
                    if (!existsInRegen)
                    {
                        regenRoot.Add(new XElement(child));
                        modified = true;
                    }
                }

                return (modified ? regenDoc.ToString(SaveOptions.DisableFormatting) : regeneratedLayoutXml, droppedWarnings);
            }
            catch
            {
                return (regeneratedLayoutXml, droppedWarnings);
            }
        }

        private static XmlSchemaSet GetLayoutSchemaSet()
        {
            if (_cachedLayoutSchemaSet != null) return _cachedLayoutSchemaSet;

            lock (_layoutSchemaLock)
            {
                if (_cachedLayoutSchemaSet != null) return _cachedLayoutSchemaSet;

                var schemas = LoadSchema("LayoutXml.xsd");
                if (schemas != null && schemas.Count > 0)
                {
                    schemas.Compile();
                    _cachedLayoutSchemaSet = schemas;
                }

                return _cachedLayoutSchemaSet;
            }
        }

        private static XmlSchemaSet GetFetchSchemaSet()
        {
            if (_cachedFetchSchemaSet != null) return _cachedFetchSchemaSet;

            lock (_fetchSchemaLock)
            {
                if (_cachedFetchSchemaSet != null) return _cachedFetchSchemaSet;

                var schemas = LoadSchema("Fetch.xsd");
                if (schemas != null && schemas.Count > 0)
                {
                    schemas.Compile();
                    _cachedFetchSchemaSet = schemas;
                }

                return _cachedFetchSchemaSet;
            }
        }

        private static XmlSchemaSet LoadSchema(string schemaFileName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourceNames = assembly.GetManifestResourceNames();
            var resourceName = resourceNames.FirstOrDefault(n => n.EndsWith(schemaFileName));

            if (resourceName == null) return null;

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return null;

            var schema = XmlSchema.Read(stream, null);
            if (schema == null) return null;

            var schemas = new XmlSchemaSet();
            schemas.Add(schema);
            return schemas;
        }
    }
}
