#nullable enable
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate
{
    internal sealed class MappingReport
    {
        [JsonPropertyName("bound")] public List<object> Bound { get; } = [];
        [JsonPropertyName("missing")] public List<string> Missing { get; } = [];
        [JsonPropertyName("ambiguous")] public List<string> Ambiguous { get; } = [];
        [JsonPropertyName("unsupported")] public List<object> Unsupported { get; } = [];
        [JsonPropertyName("preserved")] public List<string> Preserved { get; } = [];
        [JsonPropertyName("warnings")] public List<string> Warnings { get; } = [];
    }

    internal sealed record TemplateBuildResult(
        byte[] PackageBytes,
        string BindingStatus,
        bool ReadyForUpload,
        string SourceKind,
        MappingReport MappingReport);

    internal static class WordTemplateBuilder
    {
        private static readonly XNamespace Wpc = "http://schemas.microsoft.com/office/word/2010/wordprocessingCanvas";
        private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
        private static readonly XNamespace O = "urn:schemas-microsoft-com:office:office";
        private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";
        private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
        private static readonly XNamespace Wp14 = "http://schemas.microsoft.com/office/word/2010/wordprocessingDrawing";
        private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        private static readonly XNamespace W10 = "urn:schemas-microsoft-com:office:word";
        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XNamespace W14 = "http://schemas.microsoft.com/office/word/2010/wordml";
        private static readonly XNamespace W15 = "http://schemas.microsoft.com/office/word/2012/wordml";
        private static readonly XNamespace Wpg = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";
        private static readonly XNamespace Wpi = "http://schemas.microsoft.com/office/word/2010/wordprocessingInk";
        private static readonly XNamespace Wne = "http://schemas.microsoft.com/office/word/2006/wordml";
        private static readonly XNamespace Wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace CtNs = "http://schemas.openxmlformats.org/package/2006/content-types";
        private static readonly XNamespace Ds = "http://schemas.openxmlformats.org/officeDocument/2006/customXml";
        private static readonly XNamespace AppPropsNs = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";

        private const string CustomXmlRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXml";
        private const string CustomXmlPropsRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXmlProps";
        private const string CustomXmlPropsContentType = "application/vnd.openxmlformats-officedocument.customXmlProperties+xml";
        private const string ExtendedPropsRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties";
        private const string ExtendedPropsContentType = "application/vnd.openxmlformats-officedocument.extended-properties+xml";

        private static readonly Regex TokenRegex = new(@"\{\{([a-zA-Z0-9_.\-]+)\}\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static XElement BuildWordDocumentRoot(XElement body) =>
            new(W + "document",
                new XAttribute(XNamespace.Xmlns + "wpc", Wpc.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "mc", Mc.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "o", O.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "m", M.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "v", V.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "wp14", Wp14.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "wp", Wp.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "w10", W10.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "w14", W14.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "w15", W15.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "wpg", Wpg.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "wpi", Wpi.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "wne", Wne.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "wps", Wps.NamespaceName),
                new XAttribute(Mc + "Ignorable", "w14 w15 wp14"),
                body);

        private static XElement BuildDefaultSectPr() =>
            new(W + "sectPr",
                new XElement(W + "pgSz", new XAttribute(W + "w", "11906"), new XAttribute(W + "h", "16838")),
                new XElement(W + "pgMar",
                    new XAttribute(W + "top", "1440"), new XAttribute(W + "right", "1440"),
                    new XAttribute(W + "bottom", "1440"), new XAttribute(W + "left", "1440"),
                    new XAttribute(W + "header", "708"), new XAttribute(W + "footer", "708"),
                    new XAttribute(W + "gutter", "0")),
                new XElement(W + "cols", new XAttribute(W + "space", "708")),
                new XElement(W + "docGrid", new XAttribute(W + "linePitch", "360")));

        internal static TemplateBuildResult BuildBlank(
            EntityMetadata entityMetadata,
            string[]? relationships)
        {
            var report = new MappingReport();
            var (crmNs, customXmlDoc, storeItemId, validRelationships) = BuildCustomXmlModel(entityMetadata, relationships, report);

            var docXml = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                BuildWordDocumentRoot(
                    new XElement(W + "body",
                        new XElement(W + "p",
                            new XElement(W + "r",
                                new XElement(W + "t", $"{entityMetadata.LogicalName} template (XML Mapping Pane ready)"))),
                        BuildDefaultSectPr())));

            var bytes = CreateMinimalDocx(docXml, customXmlDoc, crmNs, storeItemId);
            report.Preserved.Add("customXml");
            if (validRelationships.Count > 0)
                report.Preserved.Add($"relationships:{string.Join(",", validRelationships)}");

            return new TemplateBuildResult(bytes, "blank", ReadyForUpload: false, SourceKind: "metadata_blank", MappingReport: report);
        }

        internal static TemplateBuildResult BuildComposeFromColumns(
            EntityMetadata entityMetadata,
            string[] columns,
            string[]? relationships)
        {
            var report = new MappingReport();
            var (crmNs, customXmlDoc, storeItemId, _) = BuildCustomXmlModel(entityMetadata, relationships, report, onlyColumns: columns);
            var attrMap = (entityMetadata.Attributes ?? [])
                .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                .ToDictionary(a => a.LogicalName!, a => a, StringComparer.OrdinalIgnoreCase);

            var body = new XElement(W + "body",
                new XElement(W + "p",
                    new XElement(W + "r",
                        new XElement(W + "rPr", new XElement(W + "b")),
                        new XElement(W + "t", entityMetadata.DisplayName?.UserLocalizedLabel?.Label ?? entityMetadata.LogicalName))));

            var tbl = new XElement(W + "tbl",
                new XElement(W + "tblPr",
                    new XElement(W + "tblW", new XAttribute(W + "w", "0"), new XAttribute(W + "type", "auto")),
                    new XElement(W + "tblBorders",
                        new XElement(W + "top", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "D9D9D9")),
                        new XElement(W + "left", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "D9D9D9")),
                        new XElement(W + "bottom", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "D9D9D9")),
                        new XElement(W + "right", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "D9D9D9")),
                        new XElement(W + "insideH", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "D9D9D9")),
                        new XElement(W + "insideV", new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"), new XAttribute(W + "space", "0"), new XAttribute(W + "color", "D9D9D9")))),
                new XElement(W + "tblGrid",
                    new XElement(W + "gridCol", new XAttribute(W + "w", "3200")),
                    new XElement(W + "gridCol", new XAttribute(W + "w", "6000"))));
            var nextSdtId = 1000;
            foreach (var col in columns)
            {
                if (!attrMap.TryGetValue(col, out var attr))
                {
                    report.Missing.Add(col);
                    continue;
                }
                if (attr is ImageAttributeMetadata)
                {
                    report.Unsupported.Add(new { field = col, reason = "image_control_not_supported_in_v1" });
                    continue;
                }

                var label = attr.DisplayName?.UserLocalizedLabel?.Label ?? col;
                var xpath = $"/ns0:DocumentTemplate[1]/{entityMetadata.LogicalName}[1]/{col}[1]";
                var sdt = BuildPlainTextSdt(++nextSdtId, col, col, storeItemId, crmNs, xpath, $"[{label}]");
                tbl.Add(new XElement(W + "tr",
                    new XElement(W + "tc", new XElement(W + "p", new XElement(W + "r", new XElement(W + "t", label)))),
                    new XElement(W + "tc", new XElement(W + "p", sdt))));
                report.Bound.Add(new { field = col, xpath });
            }

            body.Add(tbl);
            body.Add(BuildDefaultSectPr());
            var docXml = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                BuildWordDocumentRoot(body));

            var bytes = CreateMinimalDocx(docXml, customXmlDoc, crmNs, storeItemId);
            var ready = report.Bound.Count > 0 && report.Missing.Count == 0;
            return new TemplateBuildResult(bytes, report.Bound.Count > 0 ? "matched" : "blank", ready, "metadata_compose", report);
        }

        internal static TemplateBuildResult BuildComposeFromLayout(
            byte[] layoutBytes,
            EntityMetadata entityMetadata,
            DocumentTemplateMapping[] mappings,
            string[]? relationships)
        {
            var report = new MappingReport();
            var inspect = OfficeLayoutInspector.Inspect(layoutBytes, DocumentTemplateType.Word);
            var anchorMap = inspect.Anchors.ToDictionary(a => a.Id, a => a, StringComparer.OrdinalIgnoreCase);

            var allRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (relationships != null) foreach (var r in relationships) allRels.Add(r);
            foreach (var m in mappings)
                if (!string.IsNullOrWhiteSpace(m.Relationship)) allRels.Add(m.Relationship);

            var (crmNs, customXmlDoc, storeItemId, _) = BuildCustomXmlModel(entityMetadata, allRels.ToArray(), report);

            var attrMap = (entityMetadata.Attributes ?? [])
                .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                .ToDictionary(a => a.LogicalName!, a => a, StringComparer.OrdinalIgnoreCase);

            var oneToManyMap = (entityMetadata.OneToManyRelationships ?? [])
                .Where(r => !string.IsNullOrWhiteSpace(r.SchemaName))
                .ToDictionary(r => r.SchemaName!, r => r, StringComparer.OrdinalIgnoreCase);
            var manyToOneMap = (entityMetadata.ManyToOneRelationships ?? [])
                .Where(r => !string.IsNullOrWhiteSpace(r.SchemaName))
                .ToDictionary(r => r.SchemaName!, r => r, StringComparer.OrdinalIgnoreCase);

            // Validate mappings against anchors and metadata.
            var mappingsByPart = new Dictionary<string, List<(LayoutAnchor Anchor, DocumentTemplateMapping Mapping, string XPath)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in mappings)
            {
                if (!anchorMap.TryGetValue(m.Anchor, out var anchor))
                {
                    report.Missing.Add($"anchor:{m.Anchor}");
                    continue;
                }

                string xpath;
                if (string.IsNullOrWhiteSpace(m.Relationship))
                {
                    if (!attrMap.TryGetValue(m.Field, out var attr))
                    {
                        report.Missing.Add($"field:{m.Field}");
                        continue;
                    }
                    if (attr is ImageAttributeMetadata)
                    {
                        report.Unsupported.Add(new { anchor = m.Anchor, field = m.Field, reason = "image_control_not_supported_in_v1" });
                        continue;
                    }
                    xpath = $"/ns0:DocumentTemplate[1]/{entityMetadata.LogicalName}[1]/{m.Field}[1]";
                }
                else if (oneToManyMap.ContainsKey(m.Relationship))
                {
                    xpath = string.IsNullOrWhiteSpace(m.RepeatGroup)
                        ? $"/ns0:DocumentTemplate[1]/{entityMetadata.LogicalName}[1]/{m.Relationship}[1]/{m.Field}[1]"
                        : $"./{m.Field}[1]";
                }
                else if (manyToOneMap.ContainsKey(m.Relationship))
                {
                    if (!string.IsNullOrWhiteSpace(m.RepeatGroup))
                    {
                        report.Unsupported.Add(new { anchor = m.Anchor, relationship = m.Relationship, reason = "repeat_group_requires_1_to_N" });
                        continue;
                    }
                    xpath = $"/ns0:DocumentTemplate[1]/{entityMetadata.LogicalName}[1]/{m.Relationship}[1]/{m.Field}[1]";
                }
                else
                {
                    report.Missing.Add($"relationship:{m.Relationship}");
                    continue;
                }

                if (!mappingsByPart.TryGetValue(anchor.Part, out var list))
                {
                    list = [];
                    mappingsByPart[anchor.Part] = list;
                }
                list.Add((anchor, m, xpath));
            }

            // Copy all entries from layoutBytes, modifying only targeted XML parts and injecting customXml.
            using var inMs = new MemoryStream(layoutBytes, writable: false);
            using var inZip = new ZipArchive(inMs, ZipArchiveMode.Read, leaveOpen: false);
            var existingEntries = inZip.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .ToDictionary(e => e.FullName.Replace('\\', '/'), e => e, StringComparer.OrdinalIgnoreCase);

            // Pick a free customXml index so non-CRM / existing Dataverse customXML parts (e.g. customXML/item.xml + customXML/itemProps1.xml) are never collided with.
            var nextCustomXmlIdx = 1;
            while (existingEntries.ContainsKey($"customXml/item{nextCustomXmlIdx}.xml")
                   || existingEntries.ContainsKey($"customXml/itemProps{nextCustomXmlIdx}.xml")
                   || existingEntries.ContainsKey($"customXml/_rels/item{nextCustomXmlIdx}.xml.rels"))
                nextCustomXmlIdx++;
            var customXmlPart = $"customXml/item{nextCustomXmlIdx}.xml";
            var customXmlPropsPart = $"customXml/itemProps{nextCustomXmlIdx}.xml";
            var customXmlRelsPart = $"customXml/_rels/item{nextCustomXmlIdx}.xml.rels";

            var modifiedParts = new Dictionary<string, XDocument>(StringComparer.OrdinalIgnoreCase);
            var nextSdtId = 2000;

            foreach (var (part, items) in mappingsByPart)
            {
                if (!existingEntries.TryGetValue(part, out var entry)) continue;
                var (doc, err) = OfficePackageValidator.ReadXmlEntry(entry, part);
                if (err != null || doc?.Root == null) continue;

                // Ensure w15 namespace declaration on root for repeating sections.
                if (doc.Root.GetPrefixOfNamespace(W15) == null)
                    doc.Root.SetAttributeValue(XNamespace.Xmlns + "w15", W15.NamespaceName);

                var repeatRows = new Dictionary<XElement, string>();

                foreach (var (anchor, mapping, xpath) in items)
                {
                    var targetP = LocateWordParagraph(doc.Root, anchor.Location);
                    if (targetP == null)
                    {
                        report.Missing.Add($"location:{anchor.Location}");
                        continue;
                    }

                    var sdt = BuildPlainTextSdt(++nextSdtId, mapping.Field, mapping.Anchor, storeItemId, crmNs, xpath, $"[{mapping.Field}]");
                    ReplaceParagraphContentWithSdt(targetP, anchor, sdt);
                    report.Bound.Add(new { anchor = mapping.Anchor, field = mapping.Field, relationship = mapping.Relationship, repeatGroup = mapping.RepeatGroup, xpath });

                    if (!string.IsNullOrWhiteSpace(mapping.RepeatGroup) && !string.IsNullOrWhiteSpace(mapping.Relationship))
                    {
                        var tr = targetP.Ancestors().FirstOrDefault(e => e.Name.LocalName == "tr");
                        if (tr != null)
                            repeatRows[tr] = mapping.Relationship;
                    }
                }

                // Wrap 1:N repeating rows in w15:repeatingSection / w15:repeatingSectionItem.
                foreach (var (tr, relSchema) in repeatRows)
                {
                    var relXPath = $"/ns0:DocumentTemplate[1]/{entityMetadata.LogicalName}[1]/{relSchema}";
                    var repeatingSdt = new XElement(W + "sdt",
                        new XElement(W + "sdtPr",
                            new XElement(W + "alias", new XAttribute(W + "val", relSchema)),
                            new XElement(W + "tag", new XAttribute(W + "val", relSchema)),
                            new XElement(W + "id", new XAttribute(W + "val", ++nextSdtId)),
                            new XElement(W + "dataBinding",
                                new XAttribute(W + "prefixMappings", $"xmlns:ns0='{crmNs}'"),
                                new XAttribute(W + "xpath", relXPath),
                                new XAttribute(W + "storeItemID", storeItemId)),
                            new XElement(W15 + "repeatingSection")),
                        new XElement(W + "sdtContent",
                            new XElement(W + "sdt",
                                new XElement(W + "sdtPr",
                                    new XElement(W + "id", new XAttribute(W + "val", ++nextSdtId)),
                                    new XElement(W15 + "repeatingSectionItem")),
                                new XElement(W + "sdtContent", new XElement(tr)))));
                    tr.ReplaceWith(repeatingSdt);
                }

                modifiedParts[part] = doc;
            }

            // Update [Content_Types].xml and word/_rels/document.xml.rels.
            var ctDoc = existingEntries.TryGetValue("[Content_Types].xml", out var ctEntry)
                ? OfficePackageValidator.ReadXmlEntry(ctEntry, "[Content_Types].xml").Doc!
                : new XDocument(new XElement(CtNs + "Types"));
            EnsureContentTypeOverride(ctDoc, "/" + customXmlPropsPart, CustomXmlPropsContentType);
            modifiedParts["[Content_Types].xml"] = ctDoc;

            var docRelsPath = "word/_rels/document.xml.rels";
            var docRels = existingEntries.TryGetValue(docRelsPath, out var drEntry)
                ? OfficePackageValidator.ReadXmlEntry(drEntry, docRelsPath).Doc!
                : new XDocument(new XElement(RelNs + "Relationships"));
            AddRelationship(docRels, CustomXmlRelType, "../" + customXmlPart);
            modifiedParts[docRelsPath] = docRels;

            using var outMs = new MemoryStream();
            using (var outZip = new ZipArchive(outMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var kvp in existingEntries)
                {
                    if (modifiedParts.TryGetValue(kvp.Key, out var modDoc))
                    {
                        WriteXmlPart(outZip, kvp.Key, modDoc);
                    }
                    else
                    {
                        var dest = outZip.CreateEntry(kvp.Key, CompressionLevel.Optimal);
                        using var srcStream = kvp.Value.Open();
                        using var dstStream = dest.Open();
                        srcStream.CopyTo(dstStream);
                        if (kvp.Key.StartsWith("word/styles", StringComparison.OrdinalIgnoreCase) ||
                            kvp.Key.StartsWith("word/media/", StringComparison.OrdinalIgnoreCase) ||
                            kvp.Key.StartsWith("word/header", StringComparison.OrdinalIgnoreCase) ||
                            kvp.Key.StartsWith("word/footer", StringComparison.OrdinalIgnoreCase))
                        {
                            report.Preserved.Add(kvp.Key);
                        }
                    }
                }

                foreach (var (part, doc) in modifiedParts)
                {
                    if (!existingEntries.ContainsKey(part))
                        WriteXmlPart(outZip, part, doc);
                }

                WriteXmlPart(outZip, customXmlPart, customXmlDoc);
                WriteXmlPart(outZip, customXmlPropsPart, BuildCustomXmlProps(storeItemId, crmNs));
                WriteXmlPart(outZip, customXmlRelsPart, BuildCustomXmlRels($"itemProps{nextCustomXmlIdx}.xml"));
            }

            var bytes = outMs.ToArray();
            var ready = report.Bound.Count > 0 && report.Missing.Count == 0 && report.Unsupported.Count == 0;
            return new TemplateBuildResult(bytes, report.Bound.Count > 0 ? "matched" : "blank", ready, "layout_compose", report);
        }

        private static (string CrmNs, XDocument CustomXmlDoc, string StoreItemId, List<string> ValidRelationships) BuildCustomXmlModel(
            EntityMetadata entityMetadata,
            string[]? relationships,
            MappingReport report,
            string[]? onlyColumns = null)
        {
            var otc = entityMetadata.ObjectTypeCode ?? 0;
            var crmNs = $"{OfficePackageValidator.CrmNamespacePrefix}{entityMetadata.LogicalName}/{otc}/";
            XNamespace rootNs = crmNs;
            var columnFilter = onlyColumns is { Length: > 0 }
                ? new HashSet<string>(onlyColumns, StringComparer.OrdinalIgnoreCase)
                : null;

            var entityEl = new XElement(entityMetadata.LogicalName!);
            foreach (var attr in (entityMetadata.Attributes ?? []).OrderBy(a => a.LogicalName, StringComparer.Ordinal))
            {
                if (!IsSupportedWordAttribute(attr))
                    continue;
                if (columnFilter != null && !columnFilter.Contains(attr.LogicalName!))
                    continue;
                entityEl.Add(new XElement(attr.LogicalName!, attr.LogicalName!));
            }

            var validRelationships = new List<string>();
            if (relationships is { Length: > 0 })
            {
                var relLookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in entityMetadata.OneToManyRelationships ?? [])
                    if (!string.IsNullOrWhiteSpace(r.SchemaName)) relLookup.Add(r.SchemaName);
                foreach (var r in entityMetadata.ManyToOneRelationships ?? [])
                    if (!string.IsNullOrWhiteSpace(r.SchemaName)) relLookup.Add(r.SchemaName);

                foreach (var rel in relationships)
                {
                    if (relLookup.Contains(rel))
                    {
                        entityEl.Add(new XElement(rel, new XElement("name", "name"), new XElement("fullname", "fullname")));
                        validRelationships.Add(rel);
                    }
                    else
                    {
                        report.Warnings.Add($"Relationship '{rel}' not found in metadata for '{entityMetadata.LogicalName}'.");
                    }
                }
            }

            var doc = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(rootNs + "DocumentTemplate", entityEl));

            var storeItemId = "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}";
            return (crmNs, doc, storeItemId, validRelationships);
        }

        private static XElement BuildPlainTextSdt(
            int id,
            string alias,
            string tag,
            string storeItemId,
            string crmNs,
            string xpath,
            string placeholder)
        {
            return new XElement(W + "sdt",
                new XElement(W + "sdtPr",
                    new XElement(W + "alias", new XAttribute(W + "val", alias)),
                    new XElement(W + "tag", new XAttribute(W + "val", tag)),
                    new XElement(W + "id", new XAttribute(W + "val", id)),
                    new XElement(W + "dataBinding",
                        new XAttribute(W + "prefixMappings", $"xmlns:ns0='{crmNs}'"),
                        new XAttribute(W + "xpath", xpath),
                        new XAttribute(W + "storeItemID", storeItemId)),
                    new XElement(W + "text")),
                new XElement(W + "sdtContent",
                    new XElement(W + "r",
                        new XElement(W + "t", placeholder))));
        }

        private static XElement? LocateWordParagraph(XElement root, string location)
        {
            var loc = location.Split('#')[0];
            var body = root.Elements().FirstOrDefault(e => e.Name.LocalName == "body") ?? root;

            if (loc.StartsWith("p[", StringComparison.Ordinal))
            {
                if (int.TryParse(loc[2..^1], out var idx))
                    return body.Elements().Where(e => e.Name.LocalName == "p").ElementAtOrDefault(idx - 1);
                return null;
            }

            // tbl[t]/tr[r]/tc[c]/p[p]
            var match = Regex.Match(loc, @"^tbl\[(\d+)\]/tr\[(\d+)\]/tc\[(\d+)\]/p\[(\d+)\]$");
            if (!match.Success) return null;
            var t = int.Parse(match.Groups[1].Value);
            var r = int.Parse(match.Groups[2].Value);
            var c = int.Parse(match.Groups[3].Value);
            var p = int.Parse(match.Groups[4].Value);

            var tbl = body.Elements().Where(e => e.Name.LocalName == "tbl").ElementAtOrDefault(t - 1);
            var tr = tbl?.Elements().Where(e => e.Name.LocalName == "tr").ElementAtOrDefault(r - 1);
            var tc = tr?.Elements().Where(e => e.Name.LocalName == "tc").ElementAtOrDefault(c - 1);
            return tc?.Elements().Where(e => e.Name.LocalName == "p").ElementAtOrDefault(p - 1);
        }

        private static void ReplaceParagraphContentWithSdt(XElement p, LayoutAnchor anchor, XElement sdt)
        {
            var pPr = p.Elements().FirstOrDefault(e => e.Name.LocalName == "pPr");
            var firstRunPr = p.Elements().FirstOrDefault(e => e.Name.LocalName == "r")
                ?.Elements().FirstOrDefault(e => e.Name.LocalName == "rPr");

            if (firstRunPr != null)
            {
                var sdtRun = sdt.Descendants().FirstOrDefault(e => e.Name.LocalName == "r");
                sdtRun?.AddFirst(new XElement(firstRunPr));
            }

            if (anchor.Kind == "token")
            {
                var fullText = OfficeLayoutInspector.ExtractParagraphText(p);
                var m = TokenRegex.Match(fullText);
                if (m.Success)
                {
                    var before = fullText[..m.Index];
                    var after = fullText[(m.Index + m.Length)..];
                    p.RemoveNodes();
                    if (pPr != null) p.Add(pPr);
                    if (before.Length > 0)
                        p.Add(BuildRun(before, firstRunPr));
                    p.Add(sdt);
                    if (after.Length > 0)
                        p.Add(BuildRun(after, firstRunPr));
                    return;
                }
            }

            p.RemoveNodes();
            if (pPr != null) p.Add(pPr);
            p.Add(sdt);
        }

        private static XElement BuildRun(string text, XElement? rPr)
        {
            var r = new XElement(W + "r");
            if (rPr != null) r.Add(new XElement(rPr));
            r.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text));
            return r;
        }

        private static bool IsSupportedWordAttribute(AttributeMetadata attr)
        {
            if (string.IsNullOrWhiteSpace(attr.LogicalName)) return false;
            if (attr.AttributeOf != null) return false;
            if (attr.IsLogical == true) return false;
            if (attr.IsValidForRead == false) return false;
            if (attr is FileAttributeMetadata or ImageAttributeMetadata) return false;
            if (string.Equals(attr.LogicalName, "versionnumber", StringComparison.OrdinalIgnoreCase)) return false;
            if (attr.AttributeType is AttributeTypeCode.Virtual
                or AttributeTypeCode.PartyList
                or AttributeTypeCode.CalendarRules
                or AttributeTypeCode.ManagedProperty
                or AttributeTypeCode.EntityName)
                return false;
            return true;
        }

        private static byte[] CreateMinimalDocx(XDocument documentXml, XDocument customXml, string crmNs, string storeItemId)
        {
            // Ensure <w:sectPr> exists at the end of <w:body>.
            var body = documentXml.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "body");
            if (body != null && !body.Elements().Any(e => e.Name.LocalName == "sectPr"))
                body.Add(BuildDefaultSectPr());

            // Match Dataverse Online native Word template OPC paths (/customXML/item.xml, /docProps/app.xml).
            var contentTypes = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(CtNs + "Types",
                    new XElement(CtNs + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                    new XElement(CtNs + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", OfficePackageValidator.WordMainMime)),
                    new XElement(CtNs + "Override", new XAttribute("PartName", "/docProps/app.xml"), new XAttribute("ContentType", ExtendedPropsContentType)),
                    new XElement(CtNs + "Override", new XAttribute("PartName", "/word/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml")),
                    new XElement(CtNs + "Override", new XAttribute("PartName", "/word/settings.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml")),
                    new XElement(CtNs + "Override", new XAttribute("PartName", "/customXML/item.xml"), new XAttribute("ContentType", "application/xml")),
                    new XElement(CtNs + "Override", new XAttribute("PartName", "/customXML/itemProps1.xml"), new XAttribute("ContentType", CustomXmlPropsContentType))));

            var rootRels = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(RelNs + "Relationships",
                    new XElement(RelNs + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", OfficePackageValidator.OfficeDocumentRelType),
                        new XAttribute("Target", "/word/document.xml")),
                    new XElement(RelNs + "Relationship",
                        new XAttribute("Id", "rId2"),
                        new XAttribute("Type", ExtendedPropsRelType),
                        new XAttribute("Target", "/docProps/app.xml"))));

            var docRels = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(RelNs + "Relationships",
                    new XElement(RelNs + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", CustomXmlRelType),
                        new XAttribute("Target", "/customXML/item.xml")),
                    new XElement(RelNs + "Relationship",
                        new XAttribute("Id", "rId2"),
                        new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
                        new XAttribute("Target", "/word/styles.xml")),
                    new XElement(RelNs + "Relationship",
                        new XAttribute("Id", "rId3"),
                        new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings"),
                        new XAttribute("Target", "/word/settings.xml"))));

            var appPropsXml = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(AppPropsNs + "Properties",
                    new XElement(AppPropsNs + "Application", "Microsoft Office Word")));

            var stylesXml = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(W + "styles",
                    new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName),
                    new XElement(W + "style",
                        new XAttribute(W + "type", "paragraph"),
                        new XAttribute(W + "default", "1"),
                        new XAttribute(W + "styleId", "Normal"),
                        new XElement(W + "name", new XAttribute(W + "val", "Normal")))));

            var settingsXml = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(W + "settings",
                    new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName)));

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteXmlPart(zip, "[Content_Types].xml", contentTypes);
                WriteXmlPart(zip, "_rels/.rels", rootRels);
                WriteXmlPart(zip, "docProps/app.xml", appPropsXml);
                WriteXmlPart(zip, "word/document.xml", documentXml);
                WriteXmlPart(zip, "word/styles.xml", stylesXml);
                WriteXmlPart(zip, "word/settings.xml", settingsXml);
                WriteXmlPart(zip, "word/_rels/document.xml.rels", docRels);
                WriteXmlPart(zip, "customXML/item.xml", customXml);
                WriteXmlPart(zip, "customXML/itemProps1.xml", BuildCustomXmlProps(storeItemId, crmNs));
                WriteXmlPart(zip, "customXML/_rels/item.xml.rels", BuildCustomXmlRels("itemProps1.xml"));
            }
            return ms.ToArray();
        }

        private static XDocument BuildCustomXmlProps(string storeItemId, string crmNs) =>
            new(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(Ds + "datastoreItem",
                    new XAttribute(XNamespace.Xmlns + "ds", Ds.NamespaceName),
                    new XAttribute(Ds + "itemID", storeItemId),
                    new XElement(Ds + "schemaRefs",
                        new XElement(Ds + "schemaRef", new XAttribute(Ds + "uri", crmNs)))));

        private static XDocument BuildCustomXmlRels(string propsFileName) =>
            new(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(RelNs + "Relationships",
                    new XElement(RelNs + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", CustomXmlPropsRelType),
                        new XAttribute("Target", propsFileName))));

        private static void EnsureContentTypeOverride(XDocument ctDoc, string partName, string contentType)
        {
            var root = ctDoc.Root!;
            var exists = root.Elements().Any(e =>
                e.Name.LocalName == "Override" &&
                string.Equals(e.Attribute("PartName")?.Value, partName, StringComparison.OrdinalIgnoreCase));
            if (!exists)
                root.Add(new XElement(root.Name.Namespace + "Override",
                    new XAttribute("PartName", partName),
                    new XAttribute("ContentType", contentType)));
        }

        private static void AddRelationship(XDocument relsDoc, string type, string target)
        {
            var root = relsDoc.Root!;
            var existingIds = root.Elements()
                .Select(e => e.Attribute("Id")?.Value ?? "")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var n = 1;
            while (existingIds.Contains($"rId{n}")) n++;
            root.Add(new XElement(root.Name.Namespace + "Relationship",
                new XAttribute("Id", $"rId{n}"),
                new XAttribute("Type", type),
                new XAttribute("Target", target)));
        }

        internal static void WriteXmlPart(ZipArchive zip, string path, XDocument doc)
        {
            var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
            using var stream = entry.Open();
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            doc.Save(writer, SaveOptions.DisableFormatting);
        }
    }
}
