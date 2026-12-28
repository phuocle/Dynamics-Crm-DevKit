#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDocumentTemplate;

[TestClass]
public sealed class OfficeLayoutInspectorTests
{
    private static byte[] MakeZip(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var e = zip.CreateEntry(name);
                using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
                sw.Write(content);
            }
        }
        return ms.ToArray();
    }

    [TestMethod]
    public void Inspect_UnsafePackage_ReturnsAmbiguous()
    {
        var r = OfficeLayoutInspector.Inspect([], DocumentTemplateType.Word);
        Assert.AreEqual("ambiguous", r.FileKind);
        Assert.IsTrue(r.Issues.Count > 0);
    }

    [TestMethod]
    public void Inspect_Word_CoversPlainHeaderFooterTokensTableAndSdtBindings()
    {
        var docx = MakeZip(
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>"""),
            ("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>"""),
            ("word/document.xml", """
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                  <w:body>
                    <w:p><w:r><w:t>Hello {{account.name}} and {{account.revenue}}</w:t></w:r></w:p>
                    <w:p><w:r><w:t>Plain paragraph text</w:t></w:r></w:p>
                    <w:p><w:r><w:t>   </w:t></w:r></w:p>
                    <w:p><w:sdt><w:sdtPr><w:alias w:val="Name"/><w:tag w:val="name"/><w:dataBinding w:xpath="/ns/name"/></w:sdtPr><w:sdtContent><w:r><w:t>bound</w:t></w:r></w:sdtContent></w:sdt></w:p>
                    <w:tbl>
                      <w:tr><w:tc><w:p><w:r><w:t>Header</w:t></w:r></w:p></w:tc></w:tr>
                      <w:tr><w:tc><w:p><w:r><w:t>Cell Value</w:t></w:r></w:p></w:tc></w:tr>
                    </w:tbl>
                  </w:body>
                </w:document>
                """),
            ("word/header1.xml", """<w:hdr xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:p><w:r><w:t>Header Title</w:t></w:r></w:p></w:hdr>"""),
            ("word/footer1.xml", """<w:ftr xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:p><w:r><w:t>This is a very long footer label exceeding forty eight characters easily for sanitize coverage</w:t></w:r></w:p></w:ftr>"""));

        var res = OfficeLayoutInspector.Inspect(docx, DocumentTemplateType.Word);
        Assert.AreEqual("plain", res.FileKind);
        Assert.IsTrue(res.Bindings.Count >= 1);
        Assert.IsTrue(res.Anchors.Exists(a => a.Kind == "token"));
        Assert.IsTrue(res.Anchors.Exists(a => a.Kind == "paragraph"));
        Assert.IsTrue(res.Anchors.Exists(a => a.Kind == "table_cell" && a.RepeatGroup == "R01_01"));
    }

    [TestMethod]
    public void Inspect_Excel_WithTable_ReturnsNativeBlankAndTableColumns()
    {
        var xlsx = MakeZip(
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/></Types>"""),
            ("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>"""),
            ("xl/workbook.xml", """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheets><sheet name="Data" sheetId="1"/></sheets></workbook>"""),
            ("xl/tables/table1.xml", """<table xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" name="Accounts"><tableColumns count="2"><tableColumn id="1" name="Name"/><tableColumn id="2" name=""/></tableColumns></table>"""));

        var res = OfficeLayoutInspector.Inspect(xlsx, DocumentTemplateType.Excel);
        Assert.AreEqual("native_blank", res.FileKind);
        Assert.AreEqual(1, res.Bindings.Count);
        Assert.AreEqual(1, res.Anchors.Count);
        Assert.AreEqual("table_column", res.Anchors[0].Kind);
    }

    [TestMethod]
    public void Inspect_Excel_WithoutTable_InspectsFirstVisibleSheetHeaders()
    {
        var xlsx = MakeZip(
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/></Types>"""),
            ("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>"""),
            ("xl/workbook.xml", """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Hidden" sheetId="1" state="veryHidden" r:id="rId1"/><sheet name="Visible" sheetId="2" r:id="rId2"/></sheets></workbook>"""),
            ("xl/_rels/workbook.xml.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Target="worksheets/sheet2.xml"/></Relationships>"""),
            ("xl/worksheets/sheet2.xml", """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>Account Name</t></is></c><c r="B1" t="inlineStr"><is><t>Revenue</t></is></c><c r="C1" t="inlineStr"><is><t>  </t></is></c></row></sheetData></worksheet>"""));

        var res = OfficeLayoutInspector.Inspect(xlsx, DocumentTemplateType.Excel);
        Assert.AreEqual("plain", res.FileKind);
        Assert.AreEqual(2, res.Anchors.Count);
        Assert.AreEqual("column_header", res.Anchors[0].Kind);
        Assert.AreEqual("Visible!A1", res.Anchors[0].Location);
    }
}
