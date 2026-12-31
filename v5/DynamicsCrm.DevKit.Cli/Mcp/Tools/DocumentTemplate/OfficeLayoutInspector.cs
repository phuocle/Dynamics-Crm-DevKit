#nullable enable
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
    internal sealed record LayoutAnchor(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("part")] string Part,
        [property: JsonPropertyName("location")] string Location,
        [property: JsonPropertyName("label")] string Label,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("repeatGroup")] string? RepeatGroup = null);

    internal sealed record ExistingBinding(
        [property: JsonPropertyName("part")] string Part,
        [property: JsonPropertyName("location")] string Location,
        [property: JsonPropertyName("alias")] string? Alias,
        [property: JsonPropertyName("tag")] string? Tag,
        [property: JsonPropertyName("xpath")] string? XPath,
        [property: JsonPropertyName("column")] string? Column);

    internal sealed class LayoutInspectResult
    {
        public string FileKind { get; set; } = "ambiguous"; // plain | native_blank | native_mapped | ambiguous
        public string InputSha256 { get; set; } = "";
        public long SizeBytes { get; set; }
        public bool AnchorsTruncated { get; set; }
        public List<LayoutAnchor> Anchors { get; } = [];
        public List<ExistingBinding> Bindings { get; } = [];
        public List<PackageIssue> Warnings { get; } = [];
        public List<PackageIssue> Issues { get; } = [];
    }

    internal static class OfficeLayoutInspector
    {
        internal const int MaxAnchors = 200;
        private static readonly Regex TokenRegex = new(@"\{\{([a-zA-Z0-9_.\-]+)\}\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static LayoutInspectResult Inspect(byte[] bytes, DocumentTemplateType docType, string? fileNameForExtCheck = null)
        {
            var validation = OfficePackageValidator.ValidatePackage(bytes, docType, fileNameForExtCheck, requireCrmBinding: false);
            var result = new LayoutInspectResult
            {
                InputSha256 = validation.Sha256 ?? "",
                SizeBytes = validation.SizeBytes
            };
            result.Warnings.AddRange(validation.Warnings);
            result.Issues.AddRange(validation.Issues);

            if (!validation.Safe)
            {
                result.FileKind = "ambiguous";
                return result;
            }

            using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read, leaveOpen: false);
            var entryMap = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .ToDictionary(e => e.FullName.Replace('\\', '/'), e => e, StringComparer.OrdinalIgnoreCase);

            if (docType == DocumentTemplateType.Word)
                InspectWord(entryMap, validation, result);
            else
                InspectExcel(entryMap, validation, result);

            return result;
        }

        private static void InspectWord(
            Dictionary<string, ZipArchiveEntry> entryMap,
            PackageValidationResult validation,
            LayoutInspectResult result)
        {
            if (string.IsNullOrEmpty(validation.CrmNamespace))
                result.FileKind = "plain";
            else if (validation.DataBindingCount > 0)
                result.FileKind = "native_mapped";
            else
                result.FileKind = "native_blank";

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(validation.MainPartPath) && entryMap.ContainsKey(validation.MainPartPath))
                parts.Add(validation.MainPartPath);

            foreach (var key in entryMap.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                var lower = key.ToLowerInvariant();
                if ((lower.StartsWith("word/header", StringComparison.Ordinal) ||
                     lower.StartsWith("word/footer", StringComparison.Ordinal)) &&
                    lower.EndsWith(".xml", StringComparison.Ordinal))
                {
                    parts.Add(key);
                }
            }

            var anchorIndex = 0;
            var tableIndex = 0;

            foreach (var part in parts)
            {
                var (doc, err) = OfficePackageValidator.ReadXmlEntry(entryMap[part], part);
                if (err != null || doc?.Root == null) continue;

                // Collect existing content control bindings.
                var sdtIdx = 0;
                foreach (var sdt in doc.Descendants().Where(e => e.Name.LocalName == "sdt"))
                {
                    sdtIdx++;
                    var sdtPr = sdt.Elements().FirstOrDefault(e => e.Name.LocalName == "sdtPr");
                    var alias = sdtPr?.Elements().FirstOrDefault(e => e.Name.LocalName == "alias")?.Attributes().FirstOrDefault(a => a.Name.LocalName == "val")?.Value;
                    var tag = sdtPr?.Elements().FirstOrDefault(e => e.Name.LocalName == "tag")?.Attributes().FirstOrDefault(a => a.Name.LocalName == "val")?.Value;
                    var db = sdtPr?.Elements().FirstOrDefault(e => e.Name.LocalName == "dataBinding");
                    var xpath = db?.Attributes().FirstOrDefault(a => a.Name.LocalName == "xpath")?.Value;
                    if (xpath != null || alias != null || tag != null)
                        result.Bindings.Add(new ExistingBinding(part, $"sdt[{sdtIdx}]", alias, tag, xpath, null));
                }

                // Scan paragraphs outside tables, then table cells (with repeating row group IDs).
                var body = doc.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "body") ?? doc.Root;
                var paraIdx = 0;

                foreach (var child in body.Elements())
                {
                    if (child.Name.LocalName == "p")
                    {
                        paraIdx++;
                        ScanWordParagraph(child, part, $"p[{paraIdx}]", null, ref anchorIndex, result);
                    }
                    else if (child.Name.LocalName == "tbl")
                    {
                        tableIndex++;
                        var rows = child.Elements().Where(e => e.Name.LocalName == "tr").ToList();
                        for (var r = 0; r < rows.Count; r++)
                        {
                            var repeatGroupId = r > 0 ? $"R{tableIndex:D2}_{r:D2}" : null;
                            var cells = rows[r].Elements().Where(e => e.Name.LocalName == "tc").ToList();
                            for (var c = 0; c < cells.Count; c++)
                            {
                                var cellParas = cells[c].Elements().Where(e => e.Name.LocalName == "p").ToList();
                                for (var cp = 0; cp < cellParas.Count; cp++)
                                {
                                    ScanWordParagraph(cellParas[cp], part, $"tbl[{tableIndex}]/tr[{r + 1}]/tc[{c + 1}]/p[{cp + 1}]", repeatGroupId, ref anchorIndex, result);
                                }
                            }
                        }
                    }
                }
            }
        }

        private static void ScanWordParagraph(
            XElement p,
            string part,
            string location,
            string? repeatGroup,
            ref int anchorIndex,
            LayoutInspectResult result)
        {
            // Skip paragraphs already containing a bound sdt.
            if (p.Descendants().Any(e => e.Name.LocalName == "dataBinding"))
                return;

            var text = ExtractParagraphText(p);
            if (string.IsNullOrWhiteSpace(text))
                return;

            var tokens = TokenRegex.Matches(text);
            if (tokens.Count > 0)
            {
                for (var i = 0; i < tokens.Count; i++)
                {
                    if (result.Anchors.Count >= MaxAnchors) { result.AnchorsTruncated = true; return; }
                    anchorIndex++;
                    var tok = tokens[i].Value;
                    result.Anchors.Add(new LayoutAnchor(
                        $"W{anchorIndex:D2}",
                        part,
                        $"{location}#token[{i + 1}]",
                        SanitizeLabel(tok),
                        "token",
                        repeatGroup));
                }
                return;
            }

            // Plain paragraph or table cell candidate anchor.
            if (result.Anchors.Count >= MaxAnchors) { result.AnchorsTruncated = true; return; }
            anchorIndex++;
            result.Anchors.Add(new LayoutAnchor(
                $"W{anchorIndex:D2}",
                part,
                location,
                SanitizeLabel(text),
                repeatGroup != null ? "table_cell" : "paragraph",
                repeatGroup));
        }

        internal static string ExtractParagraphText(XElement p)
        {
            var sb = new StringBuilder();
            foreach (var t in p.Descendants().Where(e => e.Name.LocalName == "t"))
                sb.Append(t.Value);
            return sb.ToString();
        }

        private static void InspectExcel(
            Dictionary<string, ZipArchiveEntry> entryMap,
            PackageValidationResult validation,
            LayoutInspectResult result)
        {
            result.FileKind = validation.HasExcelHiddenMapping && validation.ExcelTableCount > 0
                ? "native_mapped"
                : (validation.ExcelTableCount > 0 ? "native_blank" : "plain");

            if (string.IsNullOrEmpty(validation.MainPartPath) || !entryMap.TryGetValue(validation.MainPartPath, out var wbEntry))
                return;

            var (wbDoc, wbErr) = OfficePackageValidator.ReadXmlEntry(wbEntry, validation.MainPartPath);
            if (wbErr != null || wbDoc == null) return;

            var relMap = new Dictionary<string, string>(StringComparer.Ordinal);
            if (entryMap.TryGetValue("xl/_rels/workbook.xml.rels", out var wbRelsEntry))
            {
                var (relsDoc, _) = OfficePackageValidator.ReadXmlEntry(wbRelsEntry, "xl/_rels/workbook.xml.rels");
                if (relsDoc != null)
                {
                    foreach (var rel in relsDoc.Descendants().Where(e => e.Name.LocalName == "Relationship"))
                    {
                        var id = rel.Attribute("Id")?.Value;
                        var target = rel.Attribute("Target")?.Value;
                        if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                            relMap[id] = OfficePackageValidator.NormalizeOpcTarget(target, "xl/");
                    }
                }
            }

            var sharedStrings = OfficePackageValidator.LoadSharedStrings(entryMap);
            var anchorIndex = 0;

            // Inspect Excel Tables first.
            foreach (var kvp in entryMap.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (!kvp.Key.StartsWith("xl/tables/", StringComparison.OrdinalIgnoreCase) ||
                    !kvp.Key.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                    continue;

                var (tdoc, terr) = OfficePackageValidator.ReadXmlEntry(kvp.Value, kvp.Key);
                if (terr != null || tdoc?.Root == null) continue;

                var tableName = tdoc.Root.Attribute("name")?.Value ?? tdoc.Root.Attribute("displayName")?.Value ?? "Table";
                foreach (var col in tdoc.Descendants().Where(e => e.Name.LocalName == "tableColumn"))
                {
                    var colName = col.Attribute("name")?.Value ?? "";
                    if (string.IsNullOrWhiteSpace(colName)) continue;
                    result.Bindings.Add(new ExistingBinding(kvp.Key, $"{tableName}[{colName}]", colName, null, null, colName));
                    if (result.Anchors.Count < MaxAnchors)
                    {
                        anchorIndex++;
                        result.Anchors.Add(new LayoutAnchor(
                            $"X{anchorIndex:D2}",
                            kvp.Key,
                            $"{tableName}[{colName}]",
                            SanitizeLabel(colName),
                            "table_column"));
                    }
                    else
                    {
                        result.AnchorsTruncated = true;
                    }
                }
            }

            // If no Excel Table columns were found, inspect row 1 headers of the first visible worksheet.
            if (result.Anchors.Count == 0)
            {
                foreach (var sheet in wbDoc.Descendants().Where(e => e.Name.LocalName == "sheet"))
                {
                    var state = sheet.Attribute("state")?.Value;
                    if (string.Equals(state, "hidden", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(state, "veryHidden", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var sheetName = sheet.Attribute("name")?.Value ?? "Sheet1";
                    var rid = sheet.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
                    if (rid == null || !relMap.TryGetValue(rid, out var target) || !entryMap.TryGetValue(target, out var sEntry))
                        continue;

                    var (sdoc, serr) = OfficePackageValidator.ReadXmlEntry(sEntry, target);
                    if (serr != null || sdoc == null) continue;

                    var firstRow = sdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "row" && e.Attribute("r")?.Value == "1")
                        ?? sdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "row");
                    if (firstRow != null)
                    {
                        foreach (var cell in firstRow.Elements().Where(e => e.Name.LocalName == "c"))
                        {
                            var cellRef = cell.Attribute("r")?.Value ?? "";
                            var headerText = OfficePackageValidator.ReadCellText(sdoc, cellRef, sharedStrings);
                            if (string.IsNullOrWhiteSpace(headerText)) continue;
                            if (result.Anchors.Count >= MaxAnchors) { result.AnchorsTruncated = true; break; }
                            anchorIndex++;
                            result.Anchors.Add(new LayoutAnchor(
                                $"X{anchorIndex:D2}",
                                target,
                                $"{sheetName}!{cellRef}",
                                SanitizeLabel(headerText),
                                "column_header"));
                        }
                    }
                    break;
                }
            }
        }

        private static string SanitizeLabel(string raw)
        {
            var singleLine = Regex.Replace(raw.Trim(), @"\s+", " ");
            return singleLine.Length <= 48 ? singleLine : singleLine[..45] + "...";
        }
    }
}
