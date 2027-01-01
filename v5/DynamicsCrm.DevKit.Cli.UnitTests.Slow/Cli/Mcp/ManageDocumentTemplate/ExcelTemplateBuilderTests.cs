#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageDocumentTemplate;

[TestClass]
public sealed class ExcelTemplateBuilderTests
{
    private static EntityMetadata CreateMetadata(string? logicalName = "account", bool includeAttributes = true)
    {
        var meta = new EntityMetadata { LogicalName = logicalName };
        if (includeAttributes)
        {
            var name = new StringAttributeMetadata { LogicalName = "name" };
            name.DisplayName = new Label("Account Name", 1033);
            var rev = new MoneyAttributeMetadata { LogicalName = "revenue" };
            rev.DisplayName = new Label("Annual Revenue", 1033);
            var dnm = new StringAttributeMetadata { LogicalName = "donotmodify" };
            dnm.DisplayName = new Label("(Do Not Modify) Account", 1033);
            var noLabel = new IntegerAttributeMetadata { LogicalName = "numberofemployees" };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!
                .SetValue(meta, new AttributeMetadata[] { name, rev, dnm, noLabel });
        }
        return meta;
    }

    private static ViewDefinitionInfo CreateView(string? name = "Active Accounts") =>
        new(Guid.NewGuid(), name ?? "", "account", false, null, null);

    private static byte[] CreateMinimalXlsx(
        bool includeHiddenSheet = false,
        string hiddenState = "veryHidden",
        bool hiddenHasRows = true,
        bool includeComments = false,
        bool includePivotCache = false,
        bool includeExternalLink = false,
        bool includeTable = true,
        bool includeCalcChain = false,
        bool includeExistingAnalysis = false,
        bool includeEmptyTableCol = false,
        bool corruptWorkbook = false,
        bool includeWorkbook = true,
        bool includeRels = true,
        bool includeDirEntry = false)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (includeDirEntry)
                zip.CreateEntry("xl/emptyDir/");

            var ct = new StringBuilder();
            ct.Append("""<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/>""");
            ct.Append("""<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>""");
            if (includeCalcChain)
                ct.Append("""<Override PartName="/xl/calcChain.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.calcChain+xml"/>""");
            if (includePivotCache)
                ct.Append("""<Override PartName="/xl/pivotCache/pivotCacheDefinition1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.pivotCacheDefinition+xml"/>""");
            if (includeExternalLink)
                ct.Append("""<Override PartName="/xl/externalLinks/externalLink1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.externalLink+xml"/>""");
            ct.Append("</Types>");
            Write(zip, "[Content_Types].xml", ct.ToString());

            Write(zip, "_rels/.rels",
                """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");

            if (includeWorkbook)
            {
                if (corruptWorkbook)
                {
                    Write(zip, "xl/workbook.xml", "<not-closed");
                }
                else
                {
                    var sheets = new StringBuilder();
                    sheets.Append("""<sheet name="Data" sheetId="1" r:id="rId1"/>""");
                    if (includeHiddenSheet)
                        sheets.Append($"""<sheet name="hiddenSheet" sheetId="2" state="{hiddenState}" r:id="rId2"/>""");
                    if (includeExistingAnalysis)
                        sheets.Append("""<sheet name="Analysis" sheetId="3" r:id="rId3"/>""");
                    Write(zip, "xl/workbook.xml",
                        $"""<?xml version="1.0" encoding="UTF-8"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets>{sheets}</sheets></workbook>""");
                }
            }

            if (includeRels)
            {
                var rels = new StringBuilder();
                rels.Append("""<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>""");
                if (includeHiddenSheet)
                    rels.Append("""<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>""");
                if (includeExistingAnalysis)
                    rels.Append("""<Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet3.xml"/>""");
                if (includeCalcChain)
                    rels.Append("""<Relationship Id="rId4" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/calcChain" Target="calcChain.xml"/>""");
                Write(zip, "xl/_rels/workbook.xml.rels",
                    $"""<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">{rels}</Relationships>""");
            }

            Write(zip, "xl/worksheets/sheet1.xml",
                """<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData/></worksheet>""");

            if (includeHiddenSheet)
            {
                var rows = hiddenHasRows
                    ? """<row r="1"><c r="A1" t="inlineStr"><is><t>&amp;name=Name</t></is></c></row>"""
                    : "";
                Write(zip, "xl/worksheets/sheet2.xml",
                    $"""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetPr codeName="hiddenDataSheet"/><sheetData>{rows}</sheetData></worksheet>""");
            }

            if (includeExistingAnalysis)
                Write(zip, "xl/worksheets/sheet3.xml",
                    """<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData/></worksheet>""");

            if (includeTable)
            {
                var cols = includeEmptyTableCol
                    ? """<tableColumn id="1" name=""/><tableColumn id="2" name="(Do Not Modify) Account"/>"""
                    : """<tableColumn id="1" name="Account Name"/><tableColumn id="2" name="Annual Revenue"/><tableColumn id="3" name="Amount"/>""";
                Write(zip, "xl/tables/table1.xml",
                    $"""<?xml version="1.0" encoding="UTF-8"?><table xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" id="1" name="Accounts" displayName="Accounts" ref="A1:C2"><tableColumns count="3">{cols}</tableColumns></table>""");
            }

            if (includeComments)
                Write(zip, "xl/comments1.xml", "<comments/>");
            if (includePivotCache)
                Write(zip, "xl/pivotCache/pivotCacheDefinition1.xml", "<pivotCacheDefinition/>");
            if (includeExternalLink)
                Write(zip, "xl/externalLinks/externalLink1.xml", "<externalLink/>");
            if (includeCalcChain)
                Write(zip, "xl/calcChain.xml", "<calcChain/>");
        }
        return ms.ToArray();
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
    }

    private static string[] EntryNames(byte[] xlsx)
    {
        using var ms = new MemoryStream(xlsx);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        return zip.Entries.Select(e => e.FullName).ToArray();
    }

    [TestMethod]
    public void BuildBlank_WithoutSeed_BuildsMetadataWorkbook_WithMissingAndNumericCols()
    {
        var meta = CreateMetadata("123_very_long_entity_logical_name_exceeding_30_chars");
        var view = CreateView("Bad/Name:*?[test]123456789012345678901234567890");
        var result = ExcelTemplateBuilder.BuildBlank(meta, view, new[] { "name", "revenue", "numberofemployees", "missingcol" }, seedBytes: null);

        Assert.AreEqual("metadata_x2_blank", result.SourceKind);
        Assert.AreEqual("unverified", result.BindingStatus);
        Assert.IsFalse(result.ReadyForUpload);
        CollectionAssert.Contains(result.MappingReport.Missing, "missingcol");
        Assert.IsTrue(result.MappingReport.Warnings.Any(w => w.Contains("X2", StringComparison.Ordinal)));

        var entries = EntryNames(result.PackageBytes);
        CollectionAssert.Contains(entries, "xl/tables/table1.xml");
        CollectionAssert.Contains(entries, "xl/worksheets/sheet2.xml");
    }

    [TestMethod]
    public void BuildBlank_WithoutSeed_FallbackWhenNoColumnsResolve_UsesDefaultName()
    {
        var meta = CreateMetadata(logicalName: null, includeAttributes: false);
        var view = CreateView("///???");
        var result = ExcelTemplateBuilder.BuildBlank(meta, view, new[] { "nonexistent" }, seedBytes: null);

        Assert.AreEqual("metadata_x2_blank", result.SourceKind);
        CollectionAssert.Contains(result.MappingReport.Missing, "nonexistent");
        Assert.IsTrue(result.PackageBytes.Length > 0);
    }

    [TestMethod]
    public void BuildBlank_WithSeed_SanitizesCommentsAndPivotCache_AndDetectsHiddenMapping()
    {
        var seed = CreateMinimalXlsx(includeHiddenSheet: true, includeComments: true, includePivotCache: true, includeDirEntry: true);
        var result = ExcelTemplateBuilder.BuildBlank(CreateMetadata(), CreateView(), new[] { "name", "revenue" }, seed);

        Assert.AreEqual("seed_sanitized", result.SourceKind);
        Assert.AreEqual("matched", result.BindingStatus);
        Assert.IsTrue(result.MappingReport.Warnings.Any(w => w.Contains("comments1.xml", StringComparison.Ordinal)));
        Assert.IsTrue(result.MappingReport.Warnings.Any(w => w.Contains("pivotCache", StringComparison.OrdinalIgnoreCase)));
        var entries = EntryNames(result.PackageBytes);
        Assert.IsFalse(entries.Any(e => e.Contains("comments1.xml", StringComparison.OrdinalIgnoreCase)));
        Assert.IsFalse(entries.Any(e => e.Contains("pivotCache", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void BuildBlank_WithSeed_WithoutHiddenSheet_ReturnsUnverified()
    {
        var seed = CreateMinimalXlsx(includeHiddenSheet: false);
        var result = ExcelTemplateBuilder.BuildBlank(CreateMetadata(), CreateView(), new[] { "name" }, seed);

        Assert.AreEqual("seed_sanitized", result.SourceKind);
        Assert.AreEqual("unverified", result.BindingStatus);
    }

    [TestMethod]
    public void BuildCompose_WithoutSeed_WithLayoutPivotAndExternalLinks_AndMappings()
    {
        var layout = CreateMinimalXlsx(includePivotCache: true, includeExternalLink: true);
        var mappings = new[]
        {
            new DocumentTemplateMapping("A1", "name", null, null),
            new DocumentTemplateMapping("B1", "missing_field", null, null)
        };

        var result = ExcelTemplateBuilder.BuildCompose(
            CreateMetadata(), CreateView(""), new[] { "name", "revenue" },
            seedBytes: null, layoutBytes: layout, mappings: mappings);

        Assert.AreEqual("metadata_x2_compose", result.SourceKind);
        Assert.IsFalse(result.ReadyForUpload);
        Assert.IsTrue(result.MappingReport.Unsupported.Count > 0);
        Assert.IsTrue(result.MappingReport.Warnings.Any(w => w.Contains("external", StringComparison.OrdinalIgnoreCase)));
        CollectionAssert.Contains(result.MappingReport.Missing, "field:missing_field");
        CollectionAssert.Contains(EntryNames(result.PackageBytes), "xl/worksheets/sheet3.xml");
    }

    [TestMethod]
    public void BuildCompose_WithSeed_AppendsAnalysisSheetAndChart_RemovesCalcChain_HandlesNameCollision()
    {
        var seed = CreateMinimalXlsx(
            includeHiddenSheet: true,
            includeTable: true,
            includeCalcChain: true,
            includeExistingAnalysis: true);

        var result = ExcelTemplateBuilder.BuildCompose(
            CreateMetadata(), CreateView(), new[] { "name", "revenue" },
            seedBytes: seed, layoutBytes: null, mappings: null);

        Assert.AreEqual("seed_compose", result.SourceKind);
        Assert.IsTrue(result.ReadyForUpload);
        Assert.IsTrue(result.MappingReport.Preserved.Any(p => p.StartsWith("analysis_sheet:Analysis_", StringComparison.Ordinal)));
        CollectionAssert.Contains(result.MappingReport.Preserved, "analysis_column_chart");

        var entries = EntryNames(result.PackageBytes);
        CollectionAssert.Contains(entries, "xl/drawings/drawing1.xml");
        CollectionAssert.Contains(entries, "xl/charts/chart1.xml");
        Assert.IsFalse(entries.Contains("xl/calcChain.xml"));
    }

    [TestMethod]
    public void BuildCompose_WithSeed_NoTable_FallsBackToProvidedColumns()
    {
        var seed = CreateMinimalXlsx(includeHiddenSheet: true, includeTable: false);
        var result = ExcelTemplateBuilder.BuildCompose(
            CreateMetadata(), CreateView(), new[] { "name", "revenue" },
            seedBytes: seed, layoutBytes: null, mappings: null);

        Assert.AreEqual("seed_compose", result.SourceKind);
        Assert.IsTrue(result.MappingReport.Preserved.Contains("analysis_sheet:Analysis"));
    }

    [TestMethod]
    public void BuildCompose_WithSeed_OnlyDoNotModifyColumn_KeepsOneMetricRow()
    {
        var seed = CreateMinimalXlsx(includeHiddenSheet: true, includeTable: true, includeEmptyTableCol: true);
        var result = ExcelTemplateBuilder.BuildCompose(
            CreateMetadata(), CreateView(), new[] { "name" },
            seedBytes: seed, layoutBytes: null, mappings: null);

        Assert.AreEqual("seed_compose", result.SourceKind);
        CollectionAssert.Contains(EntryNames(result.PackageBytes), "xl/worksheets/sheet3.xml");
    }

    [TestMethod]
    public void ClearHiddenSheetDataForExport_ClearsVeryHiddenSheetRows()
    {
        var xlsx = CreateMinimalXlsx(includeHiddenSheet: true, hiddenState: "veryHidden", hiddenHasRows: true);
        var cleared = ExcelTemplateBuilder.ClearHiddenSheetDataForExport(xlsx);

        Assert.IsNotNull(cleared);
        using var ms = new MemoryStream(cleared!);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        using var sr = new StreamReader(zip.GetEntry("xl/worksheets/sheet2.xml")!.Open());
        var doc = XDocument.Parse(sr.ReadToEnd());
        var sheetData = doc.Descendants().First(e => e.Name.LocalName == "sheetData");
        Assert.IsFalse(sheetData.HasElements);
    }

    [TestMethod]
    public void ClearHiddenSheetDataForExport_ReturnsNull_WhenNoRowsOrMissingPartsOrCorrupt()
    {
        Assert.IsNull(ExcelTemplateBuilder.ClearHiddenSheetDataForExport(
            CreateMinimalXlsx(includeHiddenSheet: true, hiddenState: "hidden", hiddenHasRows: false)));
        Assert.IsNull(ExcelTemplateBuilder.ClearHiddenSheetDataForExport(
            CreateMinimalXlsx(includeHiddenSheet: false)));
        Assert.IsNull(ExcelTemplateBuilder.ClearHiddenSheetDataForExport(
            CreateMinimalXlsx(includeWorkbook: false)));
        Assert.IsNull(ExcelTemplateBuilder.ClearHiddenSheetDataForExport(
            CreateMinimalXlsx(includeRels: false)));
        Assert.IsNull(ExcelTemplateBuilder.ClearHiddenSheetDataForExport(
            CreateMinimalXlsx(corruptWorkbook: true)));
    }
}
