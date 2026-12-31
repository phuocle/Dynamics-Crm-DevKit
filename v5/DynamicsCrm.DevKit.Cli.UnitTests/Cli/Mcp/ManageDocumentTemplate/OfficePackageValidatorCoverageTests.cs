#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDocumentTemplate;

[TestClass]
public sealed class OfficePackageValidatorCoverageTests
{
    private string _workspace = "";

    [TestInitialize]
    public void Setup()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "devkit-opv-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspace);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_workspace)) Directory.Delete(_workspace, recursive: true); } catch { }
    }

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

    private static bool HasIssue(PackageValidationResult r, string code)
        => r.Issues.Exists(i => i.Code == code);

    [TestMethod]
    public void ValidatePackage_RejectsMalformedAndUnsafeInputs()
    {
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage([], DocumentTemplateType.Word), "empty_file"));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage([1, 2, 3, 4], DocumentTemplateType.Word, "file.xlsx"), "extension_mismatch"));

        // OLE2 magic header
        byte[] ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(ole, DocumentTemplateType.Word), "encrypted_or_legacy_office"));

        // Non-ZIP magic header
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage("not-a-zip"u8.ToArray(), DocumentTemplateType.Word), "invalid_zip"));

        // Path traversal
        var trav = MakeZip(("../evil.xml", "<a/>"));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(trav, DocumentTemplateType.Word), "zip_path_traversal"));

        // Macro VBA entry
        var macro = MakeZip(("word/vbaProject.bin", "vba"));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(macro, DocumentTemplateType.Word), "macro_not_allowed"));

        // Missing [Content_Types].xml
        var noCt = MakeZip(("_rels/.rels", "<r/>"));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(noCt, DocumentTemplateType.Word), "missing_content_types"));

        // Missing _rels/.rels
        var noRels = MakeZip(("[Content_Types].xml", "<Types/>"));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(noRels, DocumentTemplateType.Word), "missing_root_rels"));

        // Macro MIME type in [Content_Types].xml
        var macroMime = MakeZip(
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/word/document.xml" ContentType="application/vnd.ms-word.document.macroEnabled.main+xml"/></Types>"""),
            ("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"/>"""));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(macroMime, DocumentTemplateType.Word), "macro_mime_not_allowed"));

        // Missing officeDocument relationship
        var noMainRel = MakeZip(
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"/>"""),
            ("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"/>"""));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(noMainRel, DocumentTemplateType.Word), "missing_main_relationship"));

        // External main relationship
        var extMain = MakeZip(
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"/>"""),
            ("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="https://evil.com/doc.xml" TargetMode="External"/></Relationships>"""));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(extMain, DocumentTemplateType.Word), "external_main_part"));

        // Missing main part
        var missMain = MakeZip(
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"/>"""),
            ("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>"""));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(missMain, DocumentTemplateType.Word), "missing_main_part"));

        // Wrong main content type
        var wrongCt = MakeZip(
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/word/document.xml" ContentType="text/plain"/></Types>"""),
            ("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>"""),
            ("word/document.xml", "<doc/>"));
        Assert.IsTrue(HasIssue(OfficePackageValidator.ValidatePackage(wrongCt, DocumentTemplateType.Word), "wrong_main_content_type"));

        // Embedded OLE + external link + pivot cache + connections.xml warnings on safe Excel package
        var excelFlags = MakeZip(
            ("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/></Types>"""),
            ("_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>"""),
            ("xl/workbook.xml", """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheets/></workbook>"""),
            ("xl/embeddings/obj.bin", "ole"),
            ("xl/externalLinks/link1.xml", "<ext/>"),
            ("xl/pivotCache/pc1.xml", "<pc/>"),
            ("xl/connections.xml", "<c/>"));
        var res = OfficePackageValidator.ValidatePackage(excelFlags, DocumentTemplateType.Excel);
        Assert.IsTrue(res.Safe);
        Assert.IsTrue(res.HasOleObjects);
        Assert.IsTrue(res.HasExternalLinks);
        Assert.IsTrue(res.HasPivotCache);
        Assert.IsTrue(res.HasDataConnections);
        Assert.IsTrue(HasIssue(res, "embedded_ole_blocked"));
    }

    [TestMethod]
    public void ResolveOrigin_CoversManifestMatchMismatchConflictAndUnknown()
    {
        var file = Path.Combine(_workspace, "tpl.docx");
        File.WriteAllText(file, "content");
        var sha = OfficePackageValidator.ComputeSha256Hex("content"u8.ToArray());

        // Unknown (no manifest, no source_host)
        var rUnknown = OfficePackageValidator.ResolveOrigin(
            file, _workspace, null, null, "org1.crm.dynamics.com",
            DocumentTemplateRequest.OrganizationDescriptor, DocumentTemplateType.Word, "account", sha);
        Assert.AreEqual("unknown", rUnknown.Status);

        // Declared match & mismatch
        var rDeclaredOk = OfficePackageValidator.ResolveOrigin(
            file, _workspace, null, "org1.crm.dynamics.com", "org1.crm.dynamics.com",
            DocumentTemplateRequest.OrganizationDescriptor, DocumentTemplateType.Word, "account", sha);
        Assert.AreEqual("declared_match", rDeclaredOk.Status);

        var rDeclaredBad = OfficePackageValidator.ResolveOrigin(
            file, _workspace, null, "other.crm.dynamics.com", "org1.crm.dynamics.com",
            DocumentTemplateRequest.OrganizationDescriptor, DocumentTemplateType.Word, "account", sha);
        Assert.AreEqual("mismatch", rDeclaredBad.Status);

        // Companion manifest match
        var companion = Path.Combine(_workspace, "tpl.source.json");
        File.WriteAllText(companion, $$"""
            {
                "schemaVersion": 1,
                "environmentHost": "org1.crm.dynamics.com",
                "scope": "personal",
                "documentType": "word",
                "entityName": "account",
                "sha256": "{{sha}}"
            }
            """);
        var rMatch = OfficePackageValidator.ResolveOrigin(
            file, _workspace, null, null, "org1.crm.dynamics.com",
            DocumentTemplateRequest.OrganizationDescriptor, DocumentTemplateType.Word, "account", sha);
        Assert.AreEqual("manifest_match", rMatch.Status);
        Assert.IsTrue(rMatch.Warnings.Exists(w => w.Code == "manifest_scope_differs"));

        // Source host conflict
        var rConflict = OfficePackageValidator.ResolveOrigin(
            file, _workspace, null, "other.crm.dynamics.com", "org1.crm.dynamics.com",
            DocumentTemplateRequest.OrganizationDescriptor, DocumentTemplateType.Word, "account", sha);
        Assert.AreEqual("mismatch", rConflict.Status);

        // Type mismatch & entity mismatch & cross-env
        var rTypeMismatch = OfficePackageValidator.ResolveOrigin(
            file, _workspace, null, null, "org1.crm.dynamics.com",
            DocumentTemplateRequest.OrganizationDescriptor, DocumentTemplateType.Excel, "account", sha);
        Assert.AreEqual("mismatch", rTypeMismatch.Status);

        var rEntityMismatch = OfficePackageValidator.ResolveOrigin(
            file, _workspace, null, null, "org1.crm.dynamics.com",
            DocumentTemplateRequest.OrganizationDescriptor, DocumentTemplateType.Word, "contact", sha);
        Assert.AreEqual("mismatch", rEntityMismatch.Status);

        var rCrossEnv = OfficePackageValidator.ResolveOrigin(
            file, _workspace, null, null, "org2.crm.dynamics.com",
            DocumentTemplateRequest.OrganizationDescriptor, DocumentTemplateType.Word, "account", sha);
        Assert.AreEqual("mismatch", rCrossEnv.Status);

        // Explicit manifest conflicting with companion
        var explicitPath = Path.Combine(_workspace, "other.source.json");
        File.WriteAllText(explicitPath, """
            {
                "schemaVersion": 1,
                "environmentHost": "org2.crm.dynamics.com",
                "scope": "organization"
            }
            """);
        var rExplicitConflict = OfficePackageValidator.ResolveOrigin(
            file, _workspace, explicitPath, null, "org2.crm.dynamics.com",
            DocumentTemplateRequest.OrganizationDescriptor, DocumentTemplateType.Word, "account", sha);
        Assert.AreEqual("mismatch", rExplicitConflict.Status);
    }
}
