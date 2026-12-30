#nullable enable
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate
{
    internal static class ExcelTemplateBuilder
    {
        private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace CtNs = "http://schemas.openxmlformats.org/package/2006/content-types";

        private const string WorksheetRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet";
        private const string TableRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/table";
        private const string StylesRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles";
        private const string DrawingRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing";
        private const string ChartRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart";
        private const string WorksheetMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
        private const string TableMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.table+xml";
        private const string StylesMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml";
        private const string DrawingMime = "application/vnd.openxmlformats-officedocument.drawing+xml";
        private const string ChartMime = "application/vnd.openxmlformats-officedocument.drawingml.chart+xml";

        internal static TemplateBuildResult BuildBlank(
            EntityMetadata entityMetadata,
            ViewDefinitionInfo view,
            string[] columns,
            byte[]? seedBytes,
            string? seedSourceKind = null)
        {
            var report = new MappingReport();
            if (seedBytes != null)
                return SanitizeSeed(seedBytes, columns, report, seedSourceKind ?? "seed_sanitized");

            // X2: experimental metadata-only Excel template (Table + veryHidden mapping sheet).
            // Dataverse rejects synthetic X2 packages on documenttemplate create (-2147087952), so ReadyForUpload is always false.
            var (bytes, _) = CreateMetadataWorkbook(entityMetadata, view, columns, includeAnalysisSheet: false, report);
            report.Warnings.Add("Generated via experimental metadata-only Excel profile (X2); Dataverse rejects synthetic X2 workbooks on upload (-2147087952). Pass a native seed_path exported from Dataverse or ensure ExportToExcel is available.");
            return new TemplateBuildResult(bytes, "unverified", ReadyForUpload: false, SourceKind: "metadata_x2_blank", MappingReport: report);
        }

        internal static TemplateBuildResult BuildCompose(
            EntityMetadata entityMetadata,
            ViewDefinitionInfo view,
            string[] columns,
            byte[]? seedBytes,
            byte[]? layoutBytes,
            DocumentTemplateMapping[]? mappings,
            string? seedSourceKind = null)
        {
            var report = new MappingReport();

            // Check layout for unsupported features (pivot caches, charts, external links).
            if (layoutBytes != null)
            {
                var layoutCheck = OfficePackageValidator.ValidatePackage(layoutBytes, DocumentTemplateType.Excel, requireCrmBinding: false);
                if (layoutCheck.HasPivotCache)
                    report.Unsupported.Add(new { feature = "pivot_cache", reason = "Complex pivot tables/caches are not auto-migrated in v1." });
                if (layoutCheck.HasExternalLinks)
                    report.Warnings.Add("Input layout contains external workbook links which were not copied.");

                if (mappings is { Length: > 0 })
                {
                    var colSet = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
                    foreach (var m in mappings)
                    {
                        if (colSet.Contains(m.Field))
                            report.Bound.Add(new { anchor = m.Anchor, field = m.Field });
                        else
                            report.Missing.Add($"field:{m.Field}");
                    }
                }
            }

            if (seedBytes != null)
            {
                var sanitized = SanitizeSeed(seedBytes, columns, report, seedSourceKind ?? "seed_compose");
                var composedBytes = AppendAnalysisSheet(sanitized.PackageBytes, entityMetadata, columns, report);
                var ready = report.Missing.Count == 0 && sanitized.ReadyForUpload;
                return new TemplateBuildResult(composedBytes, sanitized.BindingStatus, ready, seedSourceKind ?? "seed_compose", report);
            }

            var (x2Bytes, _) = CreateMetadataWorkbook(entityMetadata, view, columns, includeAnalysisSheet: true, report);
            report.Warnings.Add("Generated via experimental metadata-only Excel profile (X2); Dataverse rejects synthetic X2 workbooks on upload (-2147087952). Pass a native seed_path exported from Dataverse or ensure ExportToExcel is available.");
            return new TemplateBuildResult(x2Bytes, "unverified", ReadyForUpload: false, SourceKind: "metadata_x2_compose", MappingReport: report);
        }

        private static TemplateBuildResult SanitizeSeed(byte[] seedBytes, string[] columns, MappingReport report, string sourceKind)
        {
            var validation = OfficePackageValidator.ValidatePackage(seedBytes, DocumentTemplateType.Excel, requireCrmBinding: false);
            using var inMs = new MemoryStream(seedBytes, writable: false);
            using var inZip = new ZipArchive(inMs, ZipArchiveMode.Read, leaveOpen: false);

            using var outMs = new MemoryStream();
            using (var outZip = new ZipArchive(outMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var entry in inZip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var norm = entry.FullName.Replace('\\', '/');
                    var lower = norm.ToLowerInvariant();

                    // Strip comments and pivot caches to prevent sample data leakage.
                    if (lower.Contains("/comments", StringComparison.Ordinal) ||
                        lower.Contains("/pivotcache/", StringComparison.Ordinal))
                    {
                        report.Warnings.Add($"Removed '{norm}' during seed sanitization.");
                        continue;
                    }

                    // Preserve hidden mapping sheet, tables, workbook, styles untouched.
                    var dest = outZip.CreateEntry(norm, CompressionLevel.Optimal);
                    using var src = entry.Open();
                    using var dst = dest.Open();
                    src.CopyTo(dst);
                }
            }

            report.Preserved.Add("native_seed_structure");
            foreach (var c in columns)
                report.Bound.Add(new { field = c });

            var bindingStatus = validation.HasExcelHiddenMapping ? "matched" : "unverified";
            return new TemplateBuildResult(outMs.ToArray(), bindingStatus, ReadyForUpload: validation.Safe, SourceKind: sourceKind, MappingReport: report);
        }

        private static (byte[] Bytes, int BoundCount) CreateMetadataWorkbook(
            EntityMetadata entityMetadata,
            ViewDefinitionInfo view,
            string[] columns,
            bool includeAnalysisSheet,
            MappingReport report)
        {
            var attrMap = (entityMetadata.Attributes ?? [])
                .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                .ToDictionary(a => a.LogicalName!, a => a, StringComparer.OrdinalIgnoreCase);

            var resolvedCols = new List<(string LogicalName, string DisplayName, bool IsNumeric)>();
            foreach (var col in columns)
            {
                if (!attrMap.TryGetValue(col, out var attr))
                {
                    report.Missing.Add(col);
                    continue;
                }
                var label = attr.DisplayName?.UserLocalizedLabel?.Label ?? col;
                var isNum = attr.AttributeType is AttributeTypeCode.Money or AttributeTypeCode.Decimal or AttributeTypeCode.Double or AttributeTypeCode.Integer or AttributeTypeCode.BigInt;
                resolvedCols.Add((col, label, isNum));
                report.Bound.Add(new { field = col, header = label });
            }

            if (resolvedCols.Count == 0)
                resolvedCols.Add(("name", "Name", false));

            var tableName = SanitizeExcelIdentifier(entityMetadata.LogicalName ?? "Data");
            var lastColLetter = ColumnLetter(resolvedCols.Count);
            var tableRef = $"A1:{lastColLetter}2";

            // Sheet 1: Data sheet with headers in row 1 and empty row 2.
            var headerCells = new List<XElement>();
            var emptyCells = new List<XElement>();
            for (var i = 0; i < resolvedCols.Count; i++)
            {
                var colLet = ColumnLetter(i + 1);
                headerCells.Add(InlineStringCell($"{colLet}1", resolvedCols[i].DisplayName));
                emptyCells.Add(new XElement(MainNs + "c", new XAttribute("r", $"{colLet}2")));
            }

            var sheet1 = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(MainNs + "worksheet",
                    new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
                    new XElement(MainNs + "sheetPr", new XAttribute("codeName", "dataSheet")),
                    new XElement(MainNs + "dimension", new XAttribute("ref", tableRef)),
                    new XElement(MainNs + "sheetViews", new XElement(MainNs + "sheetView", new XAttribute("tabSelected", 1), new XAttribute("workbookViewId", 0))),
                    new XElement(MainNs + "sheetData",
                        new XElement(MainNs + "row", new XAttribute("r", 1), headerCells),
                        new XElement(MainNs + "row", new XAttribute("r", 2), emptyCells)),
                    new XElement(MainNs + "tableParts", new XAttribute("count", 1),
                        new XElement(MainNs + "tablePart", new XAttribute(R + "id", "rId1")))));

            var sheet1Rels = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(RelNs + "Relationships",
                    new XElement(RelNs + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", TableRelType),
                        new XAttribute("Target", "../tables/table1.xml"))));

            var tableColumns = new XElement(MainNs + "tableColumns", new XAttribute("count", resolvedCols.Count));
            for (var i = 0; i < resolvedCols.Count; i++)
                tableColumns.Add(new XElement(MainNs + "tableColumn", new XAttribute("id", i + 1), new XAttribute("name", resolvedCols[i].DisplayName)));

            var table1 = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(MainNs + "table",
                    new XAttribute("id", 1),
                    new XAttribute("name", tableName),
                    new XAttribute("displayName", tableName),
                    new XAttribute("ref", tableRef),
                    new XAttribute("totalsRowShown", 0),
                    new XElement(MainNs + "autoFilter", new XAttribute("ref", tableRef)),
                    tableColumns));

            // Hidden mapping sheet (veryHidden) matching Dataverse codeName="hiddenDataSheet".
            var mappingBuilder = new StringBuilder();
            foreach (var (logical, display, _) in resolvedCols)
                mappingBuilder.Append('&').Append(logical).Append('=').Append(Uri.EscapeDataString(display));

            var hiddenSheet = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(MainNs + "worksheet",
                    new XElement(MainNs + "sheetPr", new XAttribute("codeName", "hiddenDataSheet")),
                    new XElement(MainNs + "sheetData",
                        new XElement(MainNs + "row", new XAttribute("r", 1),
                            InlineStringCell("A1", mappingBuilder.ToString())))));

            var sheetsEl = new XElement(MainNs + "sheets",
                new XElement(MainNs + "sheet", new XAttribute("name", SanitizeSheetName(view.Name, "Data")), new XAttribute("sheetId", 1), new XAttribute(R + "id", "dataSheet")),
                new XElement(MainNs + "sheet", new XAttribute("name", "hiddenSheet"), new XAttribute("sheetId", 2), new XAttribute("state", "veryHidden"), new XAttribute(R + "id", "hiddenDataSheet")));

            var wbRels = new XElement(RelNs + "Relationships",
                new XElement(RelNs + "Relationship", new XAttribute("Id", "dataSheet"), new XAttribute("Type", WorksheetRelType), new XAttribute("Target", "worksheets/sheet1.xml")),
                new XElement(RelNs + "Relationship", new XAttribute("Id", "hiddenDataSheet"), new XAttribute("Type", WorksheetRelType), new XAttribute("Target", "worksheets/sheet2.xml")),
                new XElement(RelNs + "Relationship", new XAttribute("Id", "dataSheetStyle"), new XAttribute("Type", StylesRelType), new XAttribute("Target", "styles.xml")));

            var ctRoot = new XElement(CtNs + "Types",
                new XElement(CtNs + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(CtNs + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                new XElement(CtNs + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", OfficePackageValidator.ExcelMainMime)),
                new XElement(CtNs + "Override", new XAttribute("PartName", "/xl/worksheets/sheet1.xml"), new XAttribute("ContentType", WorksheetMime)),
                new XElement(CtNs + "Override", new XAttribute("PartName", "/xl/worksheets/sheet2.xml"), new XAttribute("ContentType", WorksheetMime)),
                new XElement(CtNs + "Override", new XAttribute("PartName", "/xl/tables/table1.xml"), new XAttribute("ContentType", TableMime)),
                new XElement(CtNs + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", StylesMime)));

            XDocument? analysisSheet = null;
            if (includeAnalysisSheet)
            {
                analysisSheet = BuildAnalysisSheet(tableName, resolvedCols);
                sheetsEl.Add(new XElement(MainNs + "sheet", new XAttribute("name", "Analysis"), new XAttribute("sheetId", 3), new XAttribute(R + "id", "rId4")));
                wbRels.Add(new XElement(RelNs + "Relationship", new XAttribute("Id", "rId4"), new XAttribute("Type", WorksheetRelType), new XAttribute("Target", "worksheets/sheet3.xml")));
                ctRoot.Add(new XElement(CtNs + "Override", new XAttribute("PartName", "/xl/worksheets/sheet3.xml"), new XAttribute("ContentType", WorksheetMime)));
                report.Preserved.Add("analysis_sheet_formulas");
            }

            var workbook = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(MainNs + "workbook",
                    new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
                    sheetsEl));

            var rootRels = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(RelNs + "Relationships",
                    new XElement(RelNs + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", OfficePackageValidator.OfficeDocumentRelType),
                        new XAttribute("Target", "xl/workbook.xml"))));

            var styles = new XDocument(
                new XDeclaration("1.0", "UTF-8", "yes"),
                new XElement(MainNs + "styleSheet",
                    new XElement(MainNs + "fonts", new XAttribute("count", 1), new XElement(MainNs + "font")),
                    new XElement(MainNs + "fills", new XAttribute("count", 1), new XElement(MainNs + "fill")),
                    new XElement(MainNs + "borders", new XAttribute("count", 1), new XElement(MainNs + "border")),
                    new XElement(MainNs + "cellXfs", new XAttribute("count", 1), new XElement(MainNs + "xf"))));

            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WordTemplateBuilder.WriteXmlPart(zip, "[Content_Types].xml", new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), ctRoot));
                WordTemplateBuilder.WriteXmlPart(zip, "_rels/.rels", rootRels);
                WordTemplateBuilder.WriteXmlPart(zip, "xl/workbook.xml", workbook);
                WordTemplateBuilder.WriteXmlPart(zip, "xl/_rels/workbook.xml.rels", new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), wbRels));
                WordTemplateBuilder.WriteXmlPart(zip, "xl/styles.xml", styles);
                WordTemplateBuilder.WriteXmlPart(zip, "xl/worksheets/sheet1.xml", sheet1);
                WordTemplateBuilder.WriteXmlPart(zip, "xl/worksheets/_rels/sheet1.xml.rels", sheet1Rels);
                WordTemplateBuilder.WriteXmlPart(zip, "xl/tables/table1.xml", table1);
                WordTemplateBuilder.WriteXmlPart(zip, "xl/worksheets/sheet2.xml", hiddenSheet);
                if (analysisSheet != null)
                    WordTemplateBuilder.WriteXmlPart(zip, "xl/worksheets/sheet3.xml", analysisSheet);
            }

            return (ms.ToArray(), resolvedCols.Count);
        }

        private static byte[] AppendAnalysisSheet(byte[] workbookBytes, EntityMetadata entityMetadata, string[] columns, MappingReport report)
        {
            using var inMs = new MemoryStream(workbookBytes, writable: false);
            using var inZip = new ZipArchive(inMs, ZipArchiveMode.Read, leaveOpen: false);
            var existing = inZip.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .ToDictionary(e => e.FullName.Replace('\\', '/'), e => e, StringComparer.OrdinalIgnoreCase);

            // Detect first table name and columns.
            var tableName = SanitizeExcelIdentifier(entityMetadata.LogicalName ?? "Table1");
            var cols = new List<(string LogicalName, string DisplayName, bool IsNumeric)>();
            var firstTable = existing.FirstOrDefault(k => k.Key.StartsWith("xl/tables/", StringComparison.OrdinalIgnoreCase) && k.Key.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
            if (firstTable.Value != null)
            {
                var (tdoc, _) = OfficePackageValidator.ReadXmlEntry(firstTable.Value, firstTable.Key);
                if (tdoc?.Root != null)
                {
                    tableName = tdoc.Root.Attribute("name")?.Value ?? tableName;
                    foreach (var tc in tdoc.Descendants().Where(e => e.Name.LocalName == "tableColumn"))
                    {
                        var n = tc.Attribute("name")?.Value;
                        if (!string.IsNullOrWhiteSpace(n))
                            cols.Add((n, n, n.Contains("revenue", StringComparison.OrdinalIgnoreCase) || n.Contains("amount", StringComparison.OrdinalIgnoreCase)));
                    }
                }
            }
            if (cols.Count == 0)
            {
                foreach (var c in columns)
                    cols.Add((c, c, false));
            }

            var wbDoc = OfficePackageValidator.ReadXmlEntry(existing["xl/workbook.xml"], "xl/workbook.xml").Doc!;
            var wbRelsDoc = OfficePackageValidator.ReadXmlEntry(existing["xl/_rels/workbook.xml.rels"], "xl/_rels/workbook.xml.rels").Doc!;
            var ctDoc = OfficePackageValidator.ReadXmlEntry(existing["[Content_Types].xml"], "[Content_Types].xml").Doc!;

            var sheetIdx = 1;
            while (existing.ContainsKey($"xl/worksheets/sheet{sheetIdx}.xml")) sheetIdx++;
            var newSheetPath = $"xl/worksheets/sheet{sheetIdx}.xml";

            var relIds = wbRelsDoc.Root!.Elements().Select(e => e.Attribute("Id")?.Value ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rIdx = 1;
            while (relIds.Contains($"rId{rIdx}")) rIdx++;
            var newRelId = $"rId{rIdx}";

            var maxSheetId = wbDoc.Descendants().Where(e => e.Name.LocalName == "sheet")
                .Select(s => int.TryParse(s.Attribute("sheetId")?.Value, out var id) ? id : 0)
                .DefaultIfEmpty(0).Max();

            var sheetsEl = wbDoc.Descendants().First(e => e.Name.LocalName == "sheets");
            var existingNames = sheetsEl.Elements().Select(e => e.Attribute("name")?.Value ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var analysisName = existingNames.Contains("Analysis") ? $"Analysis_{maxSheetId + 1}" : "Analysis";

            sheetsEl.Add(new XElement(sheetsEl.Name.Namespace + "sheet",
                new XAttribute("name", analysisName),
                new XAttribute("sheetId", maxSheetId + 1),
                new XAttribute(R + "id", newRelId)));

            wbRelsDoc.Root!.Add(new XElement(wbRelsDoc.Root.Name.Namespace + "Relationship",
                new XAttribute("Id", newRelId),
                new XAttribute("Type", WorksheetRelType),
                new XAttribute("Target", $"worksheets/sheet{sheetIdx}.xml")));

            ctDoc.Root!.Add(new XElement(ctDoc.Root.Name.Namespace + "Override",
                new XAttribute("PartName", "/" + newSheetPath),
                new XAttribute("ContentType", WorksheetMime)));

            var analysisDoc = BuildAnalysisSheet(tableName, cols, includeDrawing: true, out var lastRow);
            var drawingPath = "xl/drawings/drawing1.xml";
            var chartPath = "xl/charts/chart1.xml";
            var sheetRelsPath = $"xl/worksheets/_rels/sheet{sheetIdx}.xml.rels";

            ctDoc.Root!.Add(new XElement(ctDoc.Root.Name.Namespace + "Override",
                new XAttribute("PartName", "/" + drawingPath),
                new XAttribute("ContentType", DrawingMime)));
            ctDoc.Root!.Add(new XElement(ctDoc.Root.Name.Namespace + "Override",
                new XAttribute("PartName", "/" + chartPath),
                new XAttribute("ContentType", ChartMime)));

            // Remove stale calcChain.xml references so Excel builds a fresh calculation chain cleanly.
            var calcChainRel = wbRelsDoc.Root!.Elements()
                .FirstOrDefault(e => (e.Attribute("Target")?.Value ?? "").Contains("calcChain.xml", StringComparison.OrdinalIgnoreCase));
            calcChainRel?.Remove();
            var calcChainOverride = ctDoc.Root!.Elements()
                .FirstOrDefault(e => string.Equals(e.Attribute("PartName")?.Value, "/xl/calcChain.xml", StringComparison.OrdinalIgnoreCase));
            calcChainOverride?.Remove();

            report.Preserved.Add($"analysis_sheet:{analysisName}");
            report.Preserved.Add("analysis_column_chart");

            using var outMs = new MemoryStream();
            using (var outZip = new ZipArchive(outMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var kvp in existing)
                {
                    if (kvp.Key.Equals("xl/calcChain.xml", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (kvp.Key.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase))
                        WordTemplateBuilder.WriteXmlPart(outZip, kvp.Key, wbDoc);
                    else if (kvp.Key.Equals("xl/_rels/workbook.xml.rels", StringComparison.OrdinalIgnoreCase))
                        WordTemplateBuilder.WriteXmlPart(outZip, kvp.Key, wbRelsDoc);
                    else if (kvp.Key.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                        WordTemplateBuilder.WriteXmlPart(outZip, kvp.Key, ctDoc);
                    else
                    {
                        var dest = outZip.CreateEntry(kvp.Key, CompressionLevel.Optimal);
                        using var src = kvp.Value.Open();
                        using var dst = dest.Open();
                        src.CopyTo(dst);
                    }
                }
                WordTemplateBuilder.WriteXmlPart(outZip, newSheetPath, analysisDoc);
                WordTemplateBuilder.WriteXmlPart(outZip, sheetRelsPath, new XDocument(
                    new XDeclaration("1.0", "UTF-8", "yes"),
                    new XElement(RelNs + "Relationships",
                        new XElement(RelNs + "Relationship",
                            new XAttribute("Id", "rId1"),
                            new XAttribute("Type", DrawingRelType),
                            new XAttribute("Target", "../drawings/drawing1.xml")))));
                WordTemplateBuilder.WriteXmlPart(outZip, drawingPath, BuildChartDrawingXml());
                WordTemplateBuilder.WriteXmlPart(outZip, "xl/drawings/_rels/drawing1.xml.rels", new XDocument(
                    new XDeclaration("1.0", "UTF-8", "yes"),
                    new XElement(RelNs + "Relationships",
                        new XElement(RelNs + "Relationship",
                            new XAttribute("Id", "rId1"),
                            new XAttribute("Type", ChartRelType),
                            new XAttribute("Target", "../charts/chart1.xml")))));
                WordTemplateBuilder.WriteXmlPart(outZip, chartPath, BuildColumnChartXml(analysisName, lastRow));
            }
            return outMs.ToArray();
        }

        private static XDocument BuildAnalysisSheet(string tableName, List<(string LogicalName, string DisplayName, bool IsNumeric)> cols) =>
            BuildAnalysisSheet(tableName, cols, includeDrawing: false, out _);

        private static XDocument BuildAnalysisSheet(
            string tableName,
            List<(string LogicalName, string DisplayName, bool IsNumeric)> cols,
            bool includeDrawing,
            out int lastRow)
        {
            var rows = new List<XElement>
            {
                new(MainNs + "row", new XAttribute("r", 1), new XAttribute("spans", "1:2"),
                    InlineStringCell("A1", "Metric"),
                    InlineStringCell("B1", "Count"))
            };

            var rowIdx = 1;
            var metricCols = cols.Where(c => !c.DisplayName.StartsWith("(Do Not Modify)", StringComparison.OrdinalIgnoreCase)).Take(4).ToList();
            if (metricCols.Count == 0)
                metricCols = cols.Take(1).ToList();

            foreach (var (_, display, isNumeric) in metricCols)
            {
                rowIdx++;
                var formula = isNumeric ? $"SUM({tableName}[{display}])" : $"COUNTA({tableName}[{display}])";
                var label = isNumeric ? $"Total {display}" : $"With {display}";
                rows.Add(new XElement(MainNs + "row", new XAttribute("r", rowIdx), new XAttribute("spans", "1:2"),
                    InlineStringCell($"A{rowIdx}", label),
                    new XElement(MainNs + "c", new XAttribute("r", $"B{rowIdx}"),
                        new XElement(MainNs + "f", formula))));
            }

            lastRow = rowIdx;
            var ws = new XElement(MainNs + "worksheet",
                new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
                new XElement(MainNs + "dimension", new XAttribute("ref", $"A1:B{lastRow}")),
                new XElement(MainNs + "sheetViews", new XElement(MainNs + "sheetView", new XAttribute("workbookViewId", 0))),
                new XElement(MainNs + "sheetFormatPr", new XAttribute("defaultRowHeight", "14.6")),
                new XElement(MainNs + "cols",
                    new XElement(MainNs + "col", new XAttribute("min", 1), new XAttribute("max", 1), new XAttribute("width", 26), new XAttribute("customWidth", 1)),
                    new XElement(MainNs + "col", new XAttribute("min", 2), new XAttribute("max", 2), new XAttribute("width", 14), new XAttribute("customWidth", 1))),
                new XElement(MainNs + "sheetData", rows),
                new XElement(MainNs + "pageMargins",
                    new XAttribute("left", "0.7"), new XAttribute("right", "0.7"),
                    new XAttribute("top", "0.75"), new XAttribute("bottom", "0.75"),
                    new XAttribute("header", "0.3"), new XAttribute("footer", "0.3")));
            if (includeDrawing)
                ws.Add(new XElement(MainNs + "drawing", new XAttribute(R + "id", "rId1")));

            return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), ws);
        }

        private static XDocument BuildChartDrawingXml() =>
            XDocument.Parse(
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><xdr:twoCellAnchor><xdr:from><xdr:col>3</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>1</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from><xdr:to><xdr:col>12</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>18</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to><xdr:graphicFrame macro=""><xdr:nvGraphicFramePr><xdr:cNvPr id="2" name="Summary Chart"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x="0" y="0"/><a:ext cx="0" cy="0"/></xdr:xfrm><a:graphic><a:graphicData uri="http://schemas.openxmlformats.org/drawingml/2006/chart"><c:chart xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" r:id="rId1"/></a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:twoCellAnchor></xdr:wsDr>""");

        private static XDocument BuildColumnChartXml(string sheetName, int lastRow) =>
            XDocument.Parse(
                $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><c:chartSpace xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><c:date1904 val="0"/><c:lang val="en-US"/><c:roundedCorners val="0"/><c:style val="2"/><c:chart><c:title><c:tx><c:rich><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang="en-US" sz="1400" b="1"/><a:t>Summary</a:t></a:r></a:p></c:rich></c:tx><c:overlay val="0"/></c:title><c:autoTitleDeleted val="0"/><c:plotArea><c:layout/><c:barChart><c:barDir val="col"/><c:grouping val="clustered"/><c:varyColors val="0"/><c:ser><c:idx val="0"/><c:order val="0"/><c:tx><c:strRef><c:f>{sheetName}!$B$1</c:f></c:strRef></c:tx><c:invertIfNegative val="0"/><c:cat><c:strRef><c:f>{sheetName}!$A$2:$A${lastRow}</c:f></c:strRef></c:cat><c:val><c:numRef><c:f>{sheetName}!$B$2:$B${lastRow}</c:f></c:numRef></c:val></c:ser><c:dLbls><c:showLegendKey val="0"/><c:showVal val="1"/><c:showCatName val="0"/><c:showSerName val="0"/><c:showPercent val="0"/><c:showBubbleSize val="0"/></c:dLbls><c:gapWidth val="150"/><c:axId val="100001"/><c:axId val="100002"/></c:barChart><c:catAx><c:axId val="100001"/><c:scaling><c:orientation val="minMax"/></c:scaling><c:delete val="0"/><c:axPos val="b"/><c:majorTickMark val="out"/><c:minorTickMark val="none"/><c:tickLblPos val="nextTo"/><c:crossAx val="100002"/><c:crosses val="autoZero"/><c:auto val="1"/><c:lblAlgn val="ctr"/><c:lblOffset val="100"/></c:catAx><c:valAx><c:axId val="100002"/><c:scaling><c:orientation val="minMax"/></c:scaling><c:delete val="0"/><c:axPos val="l"/><c:majorGridlines/><c:numFmt formatCode="General" sourceLinked="1"/><c:majorTickMark val="out"/><c:minorTickMark val="none"/><c:tickLblPos val="nextTo"/><c:crossAx val="100001"/><c:crosses val="autoZero"/><c:crossBetween val="between"/></c:valAx></c:plotArea><c:legend><c:legendPos val="b"/><c:layout/><c:overlay val="0"/></c:legend><c:plotVisOnly val="1"/><c:dispBlanksAs val="gap"/></c:chart></c:chartSpace>""");

        /// <summary>
        /// Clears rows inside the Dataverse hidden mapping worksheet (codeName="hiddenDataSheet" or state="veryHidden")
        /// while preserving the sheet and its codeName. Dataverse parses hiddenSheet!A1 into clientdata on Create,
        /// and unconditionally appends a fresh A1 row on ExportToExcel; clearing pre-existing rows prevents duplicate
        /// A1 cells that trigger Excel's Repair dialog.
        /// </summary>
        internal static byte[]? ClearHiddenSheetDataForExport(byte[] xlsxBytes)
        {
            using var inMs = new MemoryStream(xlsxBytes, writable: false);
            using var inZip = new ZipArchive(inMs, ZipArchiveMode.Read, leaveOpen: false);
            var existing = inZip.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .ToDictionary(e => e.FullName.Replace('\\', '/'), e => e, StringComparer.OrdinalIgnoreCase);

            if (!existing.TryGetValue("xl/workbook.xml", out var wbEntry) ||
                !existing.TryGetValue("xl/_rels/workbook.xml.rels", out var relsEntry))
                return null;

            var (wbDoc, wbErr) = OfficePackageValidator.ReadXmlEntry(wbEntry, "xl/workbook.xml");
            var (relsDoc, relsErr) = OfficePackageValidator.ReadXmlEntry(relsEntry, "xl/_rels/workbook.xml.rels");
            if (wbErr != null || relsErr != null || wbDoc == null || relsDoc == null)
                return null;

            var relMap = relsDoc.Descendants()
                .Where(e => e.Name.LocalName == "Relationship")
                .ToDictionary(
                    e => e.Attribute("Id")?.Value ?? "",
                    e => OfficePackageValidator.NormalizeOpcTarget(e.Attribute("Target")?.Value, "xl/"),
                    StringComparer.Ordinal);

            string? hiddenPartPath = null;
            XDocument? hiddenDoc = null;
            foreach (var sheet in wbDoc.Descendants().Where(e => e.Name.LocalName == "sheet"))
            {
                var state = sheet.Attribute("state")?.Value;
                if (!string.Equals(state, "veryHidden", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(state, "hidden", StringComparison.OrdinalIgnoreCase))
                    continue;

                var rid = sheet.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
                if (rid == null || !relMap.TryGetValue(rid, out var target) || !existing.TryGetValue(target, out var sheetEntry))
                    continue;

                var (sdoc, serr) = OfficePackageValidator.ReadXmlEntry(sheetEntry, target);
                if (serr != null || sdoc == null) continue;

                var sheetData = sdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "sheetData");
                if (sheetData != null && sheetData.HasElements)
                {
                    sheetData.RemoveNodes();
                    hiddenPartPath = target;
                    hiddenDoc = sdoc;
                    break;
                }
            }

            if (hiddenPartPath == null || hiddenDoc == null)
                return null;

            using var outMs = new MemoryStream();
            using (var outZip = new ZipArchive(outMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var kvp in existing)
                {
                    if (kvp.Key.Equals(hiddenPartPath, StringComparison.OrdinalIgnoreCase))
                    {
                        WordTemplateBuilder.WriteXmlPart(outZip, kvp.Key, hiddenDoc);
                    }
                    else
                    {
                        var dest = outZip.CreateEntry(kvp.Key, CompressionLevel.Optimal);
                        using var src = kvp.Value.Open();
                        using var dst = dest.Open();
                        src.CopyTo(dst);
                    }
                }
            }
            return outMs.ToArray();
        }

        private static XElement InlineStringCell(string cellRef, string text) =>
            new(MainNs + "c",
                new XAttribute("r", cellRef),
                new XAttribute("t", "inlineStr"),
                new XElement(MainNs + "is", new XElement(MainNs + "t", text)));

        private static string ColumnLetter(int oneBasedIndex)
        {
            var sb = new StringBuilder();
            var n = oneBasedIndex;
            while (n > 0)
            {
                n--;
                sb.Insert(0, (char)('A' + (n % 26)));
                n /= 26;
            }
            return sb.ToString();
        }

        private static string SanitizeExcelIdentifier(string name)
        {
            var cleaned = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            if (string.IsNullOrEmpty(cleaned) || !char.IsLetter(cleaned[0]))
                cleaned = "T_" + cleaned;
            return cleaned.Length > 30 ? cleaned[..30] : cleaned;
        }

        private static string SanitizeSheetName(string? name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name)) return fallback;
            var invalid = new[] { '\\', '/', '?', '*', '[', ']', ':' };
            var cleaned = new string(name.Trim().Where(c => !invalid.Contains(c)).ToArray());
            if (string.IsNullOrWhiteSpace(cleaned)) return fallback;
            return cleaned.Length > 31 ? cleaned[..31] : cleaned;
        }
    }
}
