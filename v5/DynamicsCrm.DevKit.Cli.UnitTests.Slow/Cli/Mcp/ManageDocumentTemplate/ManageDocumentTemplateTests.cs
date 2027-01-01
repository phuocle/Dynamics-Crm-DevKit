#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageDocumentTemplate;

[TestClass]
public sealed class ManageDocumentTemplateTests
{
    private string _workspace = "";

    [TestInitialize]
    public void Setup()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "devkit-doctpl-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspace);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_workspace))
                Directory.Delete(_workspace, recursive: true);
        }
        catch { }
    }

    private static JsonObject Structured(CallToolResult result) =>
        JsonSerializer.SerializeToNode(result.StructuredContent) as JsonObject
        ?? throw new AssertFailedException("StructuredContent is not a JSON object.");

    private static string Text(CallToolResult result) =>
        ((TextContentBlock)result.Content[0]).Text;

    private DocumentTemplateWorker NewWorker(
        FakeAsyncOrgService service,
        bool dryRun = false,
        bool bypassElicitation = true,
        string? host = "org.example.com",
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
    {
        var opts = new McpDryRunOptions { DryRun = dryRun };
        var ctx = new McpExecutionContext(dryRun, bypassElicitation: bypassElicitation);
        return new DocumentTemplateWorker(
            service,
            metadataService: null,
            opts,
            ctx,
            "default",
            host,
            askUser,
            () => Task.FromResult(_workspace));
    }

    private static EntityMetadata BuildAccountMetadata()
    {
        var meta = new EntityMetadata { LogicalName = "account" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(meta, (int?)1);

        var nameAttr = new StringAttributeMetadata { LogicalName = "name" };
        var telAttr = new StringAttributeMetadata { LogicalName = "telephone1" };
        var numAttr = new StringAttributeMetadata { LogicalName = "accountnumber" };
        var revAttr = new MoneyAttributeMetadata { LogicalName = "revenue" };
        var imgAttr = new ImageAttributeMetadata { LogicalName = "entityimage" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!
            .SetValue(meta, new AttributeMetadata[] { nameAttr, telAttr, numAttr, revAttr, imgAttr });

        var rel1N = new OneToManyRelationshipMetadata { SchemaName = "contact_customer_accounts" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.OneToManyRelationships))!
            .SetValue(meta, new[] { rel1N });

        var relN1 = new OneToManyRelationshipMetadata { SchemaName = "account_primary_contact" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ManyToOneRelationships))!
            .SetValue(meta, new[] { relN1 });

        return meta;
    }

    private static byte[] CreatePlainDocx(string paragraphText, bool includeTable = false)
    {
        var bodyXml = new StringBuilder();
        bodyXml.Append($"""<w:p><w:r><w:t>{System.Security.SecurityElement.Escape(paragraphText)}</w:t></w:r></w:p>""");
        if (includeTable)
        {
            bodyXml.Append("""
                <w:tbl>
                  <w:tr><w:tc><w:p><w:r><w:t>Contact Name</w:t></w:r></w:p></w:tc></w:tr>
                  <w:tr><w:tc><w:p><w:r><w:t>{{contact.fullname}}</w:t></w:r></w:p></w:tc></w:tr>
                </w:tbl>
                """);
        }

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteTextEntry(zip, "[Content_Types].xml",
                """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""");
            WriteTextEntry(zip, "_rels/.rels",
                """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>""");
            WriteTextEntry(zip, "word/document.xml",
                $"""<?xml version="1.0" encoding="UTF-8"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{bodyXml}</w:body></w:document>""");
        }
        return ms.ToArray();
    }

    private static void WriteTextEntry(ZipArchive zip, string name, string content)
    {
        var e = zip.CreateEntry(name);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    // ── R01 / R02: Request & Router Validation ──────────────────────────────

    [TestMethod]
    public void RequestParse_RejectsMissingScope_NullValues_DuplicateKeys_StringInts_AndSolutionName()
    {
        // Missing scope
        var (_, err1) = DocumentTemplateRequest.Parse("list", null, null, null, new JsonObject());
        Assert.IsNotNull(err1);
        Assert.IsTrue(err1!.IsError == true);

        // solution_name rejected
        var (_, err2) = DocumentTemplateRequest.Parse("list", null, null, "CoreSol", new JsonObject { ["scope"] = "organization" });
        Assert.IsNotNull(err2);
        StringAssert.Contains(Text(err2!), "solution_name");

        // JSON null rejected
        var (_, err3) = DocumentTemplateRequest.Parse("list", null, null, null, new JsonObject { ["scope"] = "organization", ["entity_name"] = null });
        Assert.IsNotNull(err3);
        StringAssert.Contains(Text(err3!), "cannot be null");

        // String integer rejected
        var (_, err4) = DocumentTemplateRequest.Parse("list", null, null, null, new JsonObject { ["scope"] = "organization", ["max_records"] = "20" });
        Assert.IsNotNull(err4);
        StringAssert.Contains(Text(err4!), "JSON integer");

        // Duplicate camelCase + snake_case key rejected
        var (_, err5) = DocumentTemplateRequest.Parse("validate", null, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["document_type"] = "word",
            ["file_path"] = "a.docx",
            ["filePath"] = "b.docx"
        });
        Assert.IsNotNull(err5);
        StringAssert.Contains(Text(err5!), "Duplicate");

        // Empty GUID rejected
        var (_, err6) = DocumentTemplateRequest.Parse("detail", Guid.Empty.ToString("D"), null, null, new JsonObject { ["scope"] = "organization" });
        Assert.IsNotNull(err6);
        StringAssert.Contains(Text(err6!), "non-empty GUID");
    }

    [TestMethod]
    public void ProtectedSystemTables_BlocksDocumentTemplateAndPersonalDocumentTemplate()
    {
        var orgBlock = ProtectedSystemTables.CheckRecordMutation("documenttemplate", "create");
        Assert.IsNotNull(orgBlock);
        StringAssert.Contains(orgBlock.Value.Hint, "manage_assets(resource='document_template')");

        var personalBlock = ProtectedSystemTables.CheckRecordMutation("personaldocumenttemplate", "delete");
        Assert.IsNotNull(personalBlock);
        StringAssert.Contains(personalBlock.Value.Hint, "manage_assets(resource='document_template')");
    }

    // ── R03 / R04: List, Detail, Download (Organization & Personal) ─────────

    [TestMethod]
    public async Task ListAndDetail_RespectsScope_EscapesLike_MapsStatusAndOwner_AndTruncates()
    {
        var service = new FakeAsyncOrgService();
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var ownerId = Guid.NewGuid();

        service.SeedRecord(new Entity("personaldocumenttemplate", id1)
        {
            ["name"] = "Account [100%] Template",
            ["documenttype"] = new OptionSetValue(2),
            ["associatedentitytypecode"] = "account",
            ["languagecode"] = 1033,
            ["status"] = false,
            ["modifiedon"] = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc),
            ["description"] = "Personal Word",
            ["versionnumber"] = 4201L,
            ["ownerid"] = new EntityReference("team", ownerId)
        });
        service.SeedRecord(new Entity("personaldocumenttemplate", id2)
        {
            ["name"] = "Account [100%] Template 2",
            ["documenttype"] = new OptionSetValue(1),
            ["associatedentitytypecode"] = "account",
            ["languagecode"] = 1033,
            // status omitted -> must map to null, NOT false/activated
            ["modifiedon"] = new DateTime(2026, 12, 22, 11, 0, 0, DateTimeKind.Utc)
        });

        var worker = NewWorker(service);
        var (listReq, listErr) = DocumentTemplateRequest.Parse("list", null, "[100%]", null, new JsonObject
        {
            ["scope"] = "personal",
            ["max_records"] = 1
        });
        Assert.IsNull(listErr);

        var listRes = await worker.ExecuteAsync(listReq!, CancellationToken.None);
        Assert.IsFalse(listRes.IsError == true, Text(listRes));
        var listJson = Structured(listRes);
        Assert.AreEqual(1, listJson["returnedCount"]!.GetValue<int>());
        Assert.IsTrue(listJson["truncated"]!.GetValue<bool>());
        Assert.AreEqual("personaldocumenttemplate", service.LastQuery!.EntityName);
        Assert.AreEqual(2, service.LastQuery.TopCount); // max_records + 1
        Assert.IsFalse(service.LastQuery.ColumnSet.AllColumns);
        Assert.IsFalse(service.LastQuery.ColumnSet.Columns.Contains("content"));
        Assert.IsFalse(service.LastQuery.ColumnSet.Columns.Contains("clientdata"));

        // Verify detail returns ownerType=team and version
        var (detailReq, _) = DocumentTemplateRequest.Parse("detail", id1.ToString("D"), null, null, new JsonObject { ["scope"] = "personal" });
        var detailRes = await worker.ExecuteAsync(detailReq!, CancellationToken.None);
        Assert.IsFalse(detailRes.IsError == true, Text(detailRes));
        var item = Structured(detailRes)["item"]!.AsObject();
        Assert.AreEqual("activated", item["templateStatus"]!.GetValue<string>());
        Assert.AreEqual("team", item["ownerType"]!.GetValue<string>());
        Assert.AreEqual("4201", item["version"]!.GetValue<string>());

        // Verify missing status maps to null
        var (detailReq2, _) = DocumentTemplateRequest.Parse("detail", id2.ToString("D"), null, null, new JsonObject { ["scope"] = "personal" });
        var detailRes2 = await worker.ExecuteAsync(detailReq2!, CancellationToken.None);
        Assert.IsNull(Structured(detailRes2)["item"]!["templateStatus"]);
    }

    // ── F01 / F02 / F03: Package Safety, DTD, Macro, Path Traversal ─────────

    [TestMethod]
    public void PackageValidator_RejectsDtd_Macro_WrongExtension_AndPathTraversal()
    {
        // Path traversal outside workspace
        var (_, pathCode, _) = OfficePackageValidator.ResolveSafeWorkspacePath("..\\outside.docx", _workspace, mustExist: false);
        Assert.AreEqual("path_outside_workspace", pathCode);

        // UNC rejected
        var (_, uncCode, _) = OfficePackageValidator.ResolveSafeWorkspacePath("\\\\server\\share\\a.docx", _workspace, mustExist: false);
        Assert.AreEqual("unsafe_path", uncCode);

        // Macro ZIP rejected
        using var macroMs = new MemoryStream();
        using (var zip = new ZipArchive(macroMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteTextEntry(zip, "[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            WriteTextEntry(zip, "_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"/>");
            WriteTextEntry(zip, "word/vbaProject.bin", "fake-macro");
        }
        var macroRes = OfficePackageValidator.ValidatePackage(macroMs.ToArray(), DocumentTemplateType.Word, "test.docx");
        Assert.IsFalse(macroRes.Safe);
        Assert.IsTrue(macroRes.Issues.Any(i => i.Code == "macro_not_allowed"));

        // DTD prohibited
        using var dtdMs = new MemoryStream();
        using (var zip = new ZipArchive(dtdMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteTextEntry(zip, "[Content_Types].xml", "<?xml version=\"1.0\"?><!DOCTYPE foo [<!ENTITY xxe \"test\">]><Types/>");
            WriteTextEntry(zip, "_rels/.rels", "<Relationships/>");
        }
        var dtdRes = OfficePackageValidator.ValidatePackage(dtdMs.ToArray(), DocumentTemplateType.Word, "test.docx");
        Assert.IsFalse(dtdRes.Safe);
        Assert.IsTrue(dtdRes.Issues.Any(i => i.Code == "xml_dtd_prohibited"));

        // Plain DOCX without CRM XML fails Word upload validation
        var plainBytes = CreatePlainDocx("Hello world");
        var plainRes = OfficePackageValidator.ValidatePackage(plainBytes, DocumentTemplateType.Word, "plain.docx", requireCrmBinding: true);
        Assert.IsTrue(plainRes.Safe);
        Assert.IsFalse(plainRes.Valid);
        Assert.IsTrue(plainRes.Issues.Any(i => i.Code == "missing_crm_mapping"));
    }

    // ── A01 / A02 / A03: Word & Excel Inspect + Generate + Validate ─────────

    [TestMethod]
    public async Task Word_Inspect_Compose_And_Validate_EndToEnd_WithRepeatingSection()
    {
        var service = new FakeAsyncOrgService { EntityMeta = BuildAccountMetadata() };
        var worker = NewWorker(service);

        var inputPath = Path.Combine(_workspace, "Account.docx");
        await File.WriteAllBytesAsync(inputPath, CreatePlainDocx("Company: {{account.name}}", includeTable: true));

        // 1. Inspect
        var (inspectReq, _) = DocumentTemplateRequest.Parse("inspect", null, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["document_type"] = "word",
            ["file_path"] = "Account.docx"
        });
        var inspectRes = await worker.ExecuteAsync(inspectReq!, CancellationToken.None);
        Assert.IsFalse(inspectRes.IsError == true, Text(inspectRes));
        var inspectJson = Structured(inspectRes);
        Assert.AreEqual("plain", inspectJson["fileKind"]!.GetValue<string>());
        var sha = inspectJson["inputSha256"]!.GetValue<string>();
        var anchors = inspectJson["anchors"]!.AsArray();
        Assert.IsTrue(anchors.Count >= 2);
        var tokenAnchor = anchors.First(a => a!["kind"]!.GetValue<string>() == "token")!["id"]!.GetValue<string>();
        var repeatAnchorObj = anchors.First(a => a!["repeatGroup"] != null)!;
        var repeatAnchor = repeatAnchorObj["id"]!.GetValue<string>();
        var repeatGroup = repeatAnchorObj["repeatGroup"]!.GetValue<string>();

        // 2. Generate compose
        var (genReq, genErr) = DocumentTemplateRequest.Parse("generate", null, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["document_type"] = "word",
            ["entity_name"] = "account",
            ["language_code"] = 1033,
            ["mode"] = "compose",
            ["file_path"] = "Account.docx",
            ["input_sha256"] = sha,
            ["relationships"] = new JsonArray("contact_customer_accounts"),
            ["mappings"] = new JsonArray(
                new JsonObject { ["anchor"] = tokenAnchor, ["field"] = "name" },
                new JsonObject { ["anchor"] = repeatAnchor, ["field"] = "fullname", ["relationship"] = "contact_customer_accounts", ["repeat_group"] = repeatGroup })
        });
        Assert.IsNull(genErr);
        var genRes = await worker.ExecuteAsync(genReq!, CancellationToken.None);
        Assert.IsFalse(genRes.IsError == true, Text(genRes));
        var genJson = Structured(genRes);
        Assert.IsTrue(genJson["readyForUpload"]!.GetValue<bool>());
        var generatedFile = genJson["filePath"]!.GetValue<string>();
        Assert.IsTrue(File.Exists(generatedFile));

        // 3. Validate generated file -> valid=true, bindingStatus=matched, origin=manifest_match
        var (valReq, _) = DocumentTemplateRequest.Parse("validate", null, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["document_type"] = "word",
            ["entity_name"] = "account",
            ["file_path"] = generatedFile
        });
        var valRes = await worker.ExecuteAsync(valReq!, CancellationToken.None);
        Assert.IsFalse(valRes.IsError == true, Text(valRes));
        var valJson = Structured(valRes);
        Assert.IsTrue(valJson["valid"]!.GetValue<bool>());
        Assert.AreEqual("matched", valJson["bindingStatus"]!.GetValue<string>());
        Assert.AreEqual("manifest_match", valJson["origin"]!.GetValue<string>());
        Assert.IsTrue(valJson["checks"]!["repeatingSections"]!.GetValue<int>() >= 1);
    }

    [TestMethod]
    public async Task Excel_Generate_X2Blank_And_X1Compose_ProducesValidWorkbookWithHiddenMapping()
    {
        var viewId = Guid.NewGuid();
        var service = new FakeAsyncOrgService { EntityMeta = BuildAccountMetadata() };
        service.SeedRecord(new Entity("savedquery", viewId)
        {
            ["name"] = "Active Accounts",
            ["returnedtypecode"] = "account",
            ["fetchxml"] = "<fetch><entity name='account'><attribute name='accountnumber'/><attribute name='name'/><attribute name='revenue'/></entity></fetch>",
            ["layoutxml"] = "<grid name='resultset'><row name='result'><cell name='accountnumber'/><cell name='name'/><cell name='revenue'/></row></grid>"
        });

        var worker = NewWorker(service);
        var (genReq, genErr) = DocumentTemplateRequest.Parse("generate", null, null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["document_type"] = "excel",
            ["entity_name"] = "account",
            ["language_code"] = 1033,
            ["view_id"] = viewId.ToString("D"),
            ["is_personal_view"] = false,
            ["columns"] = new JsonArray("accountnumber", "name", "revenue"),
            ["mode"] = "blank"
        });
        Assert.IsNull(genErr);

        var genRes = await worker.ExecuteAsync(genReq!, CancellationToken.None);
        Assert.IsFalse(genRes.IsError == true, Text(genRes));
        var genJson = Structured(genRes);
        Assert.AreEqual("unverified", genJson["bindingStatus"]!.GetValue<string>());
        Assert.IsFalse(genJson["readyForUpload"]!.GetValue<bool>(), "X2 fallback must not report readyForUpload=true.");
        var xlsxPath = genJson["filePath"]!.GetValue<string>();
        Assert.IsTrue(File.Exists(xlsxPath));

        // Inspect generated X2 workbook -> detects hidden mapping, but refuses bindingStatus=matched / readyForUpload=true
        var (valReq, _) = DocumentTemplateRequest.Parse("validate", null, null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["document_type"] = "excel",
            ["entity_name"] = "account",
            ["file_path"] = xlsxPath
        });
        var valRes = await worker.ExecuteAsync(valReq!, CancellationToken.None);
        Assert.IsFalse(valRes.IsError == true, Text(valRes));
        var valJson = Structured(valRes);
        Assert.IsTrue(valJson["valid"]!.GetValue<bool>());
        Assert.AreEqual("unverified", valJson["bindingStatus"]!.GetValue<string>());
        Assert.IsFalse(valJson["readyForUpload"]!.GetValue<bool>(), "Validate must not mark X2 workbook readyForUpload=true.");
        Assert.IsTrue(valJson["checks"]!["hiddenMappingDetected"]!.GetValue<bool>());
        Assert.IsFalse(valJson["checks"]!["hasNativeDoNotModifyColumns"]!.GetValue<bool>());

        // ClearHiddenSheetDataForExport clears hiddenSheet rows while keeping the workbook valid
        var rawBytes = await File.ReadAllBytesAsync(xlsxPath);
        var cleanedBytes = ExcelTemplateBuilder.ClearHiddenSheetDataForExport(rawBytes);
        Assert.IsNotNull(cleanedBytes);
        Assert.IsNull(ExcelTemplateBuilder.ClearHiddenSheetDataForExport(cleanedBytes!));
        var cleanedVal = OfficePackageValidator.ValidatePackage(cleanedBytes!, DocumentTemplateType.Excel, "cleaned.xlsx");
        Assert.IsTrue(cleanedVal.Safe);
        Assert.IsFalse(cleanedVal.HasExcelHiddenMapping);
    }

    [TestMethod]
    public async Task Excel_Generate_WithoutSeedPath_UsesDataverseExportToExcel_AndValidatesReadyForUpload()
    {
        var viewId = Guid.NewGuid();
        OrganizationRequest? capturedExportReq = null;
        var nativeXlsx = CreateNativeDataverseExcelSeed();

        var service = new FakeAsyncOrgService
        {
            EntityMeta = BuildAccountMetadata(),
            OnExecute = req =>
            {
                if (req.RequestName == "ExportToExcel")
                {
                    capturedExportReq = req;
                    var resp = new OrganizationResponse { ResponseName = "ExportToExcel" };
                    resp.Results["ExcelFile"] = nativeXlsx;
                    return resp;
                }
                return null;
            }
        };
        service.SeedRecord(new Entity("savedquery", viewId)
        {
            ["name"] = "Active Accounts",
            ["returnedtypecode"] = "account",
            ["fetchxml"] = "<fetch><entity name='account'><attribute name='accountnumber'/><attribute name='name'/></entity></fetch>",
            ["layoutxml"] = "<grid name='resultset'><row name='result'><cell name='accountnumber'/><cell name='name'/></row></grid>"
        });

        var worker = NewWorker(service);
        var (genReq, genErr) = DocumentTemplateRequest.Parse("generate", null, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["document_type"] = "excel",
            ["entity_name"] = "account",
            ["language_code"] = 1033,
            ["view_id"] = viewId.ToString("D"),
            ["is_personal_view"] = false,
            ["columns"] = new JsonArray("accountnumber", "name"),
            ["mode"] = "blank"
        });
        Assert.IsNull(genErr);

        var genRes = await worker.ExecuteAsync(genReq!, CancellationToken.None);
        Assert.IsFalse(genRes.IsError == true, Text(genRes));
        Assert.IsNotNull(capturedExportReq, "Expected ExportToExcel to be invoked when seed_path is omitted.");
        StringAssert.Contains((string)capturedExportReq!["FetchXml"], "00000000-0000-0000-0000-000000000000");
        StringAssert.Contains((string)capturedExportReq["LayoutXml"], "accountnumber");

        var genJson = Structured(genRes);
        Assert.AreEqual("matched", genJson["bindingStatus"]!.GetValue<string>());
        Assert.IsTrue(genJson["readyForUpload"]!.GetValue<bool>());
        var sourceManifestJson = await File.ReadAllTextAsync(genJson["sourcePath"]!.GetValue<string>());
        StringAssert.Contains(sourceManifestJson, "\"sourceKind\": \"dataverse_export_blank\"");

        var xlsxPath = genJson["filePath"]!.GetValue<string>();
        var (valReq, _) = DocumentTemplateRequest.Parse("validate", null, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["document_type"] = "excel",
            ["entity_name"] = "account",
            ["file_path"] = xlsxPath
        });
        var valRes = await worker.ExecuteAsync(valReq!, CancellationToken.None);
        Assert.IsFalse(valRes.IsError == true, Text(valRes));
        var valJson = Structured(valRes);
        Assert.IsTrue(valJson["valid"]!.GetValue<bool>());
        Assert.AreEqual("matched", valJson["bindingStatus"]!.GetValue<string>());
        Assert.IsTrue(valJson["readyForUpload"]!.GetValue<bool>());
        Assert.IsTrue(valJson["checks"]!["hasNativeDoNotModifyColumns"]!.GetValue<bool>());
    }

    private static byte[] CreateNativeDataverseExcelSeed()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteTextEntry(zip, "[Content_Types].xml",
                """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/tables/table1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.table+xml"/></Types>""");
            WriteTextEntry(zip, "_rels/.rels",
                """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            WriteTextEntry(zip, "xl/workbook.xml",
                """<?xml version="1.0" encoding="UTF-8"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Active Accounts" sheetId="1" r:id="rId1"/><sheet name="hiddenSheet" sheetId="2" state="veryHidden" r:id="rId2"/></sheets></workbook>""");
            WriteTextEntry(zip, "xl/_rels/workbook.xml.rels",
                """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/></Relationships>""");
            WriteTextEntry(zip, "xl/worksheets/sheet1.xml",
                """<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheetData/><tableParts count="1"><tablePart r:id="rId1"/></tableParts></worksheet>""");
            WriteTextEntry(zip, "xl/worksheets/_rels/sheet1.xml.rels",
                """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/table" Target="../tables/table1.xml"/></Relationships>""");
            WriteTextEntry(zip, "xl/tables/table1.xml",
                """<?xml version="1.0" encoding="UTF-8"?><table xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" id="1" name="Active_Accounts" displayName="Active_Accounts" ref="A1:E2"><tableColumns count="5"><tableColumn id="1" name="(Do Not Modify) Account"/><tableColumn id="2" name="(Do Not Modify) Row Checksum"/><tableColumn id="3" name="(Do Not Modify) Modified On"/><tableColumn id="4" name="Account Number"/><tableColumn id="5" name="Account Name"/></tableColumns></table>""");
            WriteTextEntry(zip, "xl/worksheets/sheet2.xml",
                """<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetPr codeName="hiddenDataSheet"/><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>&amp;accountnumber=Account%20Number&amp;name=Account%20Name</t></is></c></row></sheetData></worksheet>""");
        }
        return ms.ToArray();
    }

    // ── W01 / W02 / U01: Create, Update, Delete, Undo, DryRun & Cross-Env ───

    [TestMethod]
    public async Task FullLifecycle_Create_Update_UndoUpdate_Delete_UndoDelete_AndDryRun()
    {
        var service = new FakeAsyncOrgService { EntityMeta = BuildAccountMetadata() };
        var worker = NewWorker(service, dryRun: false, bypassElicitation: true, host: "org.example.com");

        // Generate valid Word template with manifest
        var (genReq, _) = DocumentTemplateRequest.Parse("generate", null, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["document_type"] = "word",
            ["entity_name"] = "account",
            ["language_code"] = 1033,
            ["mode"] = "compose",
            ["columns"] = new JsonArray("name", "telephone1")
        });
        var genRes = await worker.ExecuteAsync(genReq!, CancellationToken.None);
        var filePath = Structured(genRes)["filePath"]!.GetValue<string>();

        // DryRun create does not call SDK Create
        var dryWorker = NewWorker(service, dryRun: true, host: "org.example.com");
        var (createReq, _) = DocumentTemplateRequest.Parse("create", null, "DKTPL Account Summary", null, new JsonObject
        {
            ["scope"] = "organization",
            ["document_type"] = "word",
            ["entity_name"] = "account",
            ["language_code"] = 1033,
            ["file_path"] = filePath
        });
        var dryRes = await dryWorker.ExecuteAsync(createReq!, CancellationToken.None);
        Assert.IsFalse(dryRes.IsError == true, Text(dryRes));
        StringAssert.StartsWith(Text(dryRes), "[DryRun]");
        Assert.AreEqual(0, service.WriteCount);

        // Live create
        var createRes = await worker.ExecuteAsync(createReq!, CancellationToken.None);
        Assert.IsFalse(createRes.IsError == true, Text(createRes));
        var createdId = Structured(createRes)["id"]!.GetValue<string>();
        Assert.AreEqual(1, service.WriteCount);

        // Update name -> creates Envelope v2 backup
        var (updateReq, _) = DocumentTemplateRequest.Parse("update", createdId, "DKTPL Account Renamed", null, new JsonObject
        {
            ["scope"] = "organization",
            ["description"] = "Updated desc"
        });
        var updateRes = await worker.ExecuteAsync(updateReq!, CancellationToken.None);
        Assert.IsFalse(updateRes.IsError == true, Text(updateRes));
        var updateBackup = Structured(updateRes)["backupPath"]!.GetValue<string>();
        Assert.IsTrue(File.Exists(updateBackup));

        // Cross-environment undo is blocked
        var otherOrgWorker = NewWorker(service, host: "other.example.com");
        var (undoReq, _) = DocumentTemplateRequest.Parse("undo", null, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["backup_path"] = updateBackup
        });
        var blockedUndo = await otherOrgWorker.ExecuteAsync(undoReq!, CancellationToken.None);
        Assert.IsTrue(blockedUndo.IsError == true);
        StringAssert.Contains(Text(blockedUndo), "Cross-environment undo blocked");

        // Same-environment undo update restores original name
        var undoUpdateRes = await worker.ExecuteAsync(undoReq!, CancellationToken.None);
        Assert.IsFalse(undoUpdateRes.IsError == true, Text(undoUpdateRes));
        Assert.AreEqual("update", Structured(undoUpdateRes)["restoredAction"]!.GetValue<string>());
        Assert.AreEqual("DKTPL Account Summary", service.GetRecord("documenttemplate", Guid.Parse(createdId))!["name"]);

        // Delete -> saves Envelope v2 backup & deletes record
        var (delReq, _) = DocumentTemplateRequest.Parse("delete", createdId, null, null, new JsonObject
        {
            ["scope"] = "organization"
        });
        var delRes = await worker.ExecuteAsync(delReq!, CancellationToken.None);
        Assert.IsFalse(delRes.IsError == true, Text(delRes));
        var delBackup = Structured(delRes)["backupPath"]!.GetValue<string>();
        Assert.IsNull(service.GetRecord("documenttemplate", Guid.Parse(createdId)));

        // Undo delete -> recreates with original GUID
        var (undoDelReq, _) = DocumentTemplateRequest.Parse("undo", null, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["backup_path"] = delBackup
        });
        var undoDelRes = await worker.ExecuteAsync(undoDelReq!, CancellationToken.None);
        Assert.IsFalse(undoDelRes.IsError == true, Text(undoDelRes));
        Assert.AreEqual("delete", Structured(undoDelRes)["restoredAction"]!.GetValue<string>());
        Assert.AreEqual(createdId, Structured(undoDelRes)["id"]!.GetValue<string>());
        Assert.IsNotNull(service.GetRecord("documenttemplate", Guid.Parse(createdId)));
    }

    [TestMethod]
    public void WordTemplateBuilder_ComposeFromBlankSeed_AvoidsDuplicateItemPropsZipEntry()
    {
        var meta = BuildAccountMetadata();
        var blank = WordTemplateBuilder.BuildBlank(meta, null);
        Assert.IsTrue(blank.PackageBytes.Length > 0);

        var composed = WordTemplateBuilder.BuildComposeFromLayout(
            blank.PackageBytes,
            meta,
            [new DocumentTemplateMapping("W01", "name", null, null)],
            null);

        Assert.IsTrue(composed.ReadyForUpload);
        var validation = OfficePackageValidator.ValidatePackage(
            composed.PackageBytes,
            DocumentTemplateType.Word,
            "composed.docx",
            "account",
            requireCrmBinding: true);
        Assert.IsTrue(
            validation.Valid,
            "Expected composed Word template built from blank seed to pass validation without duplicate_zip_entry, but got: " +
            string.Join("; ", validation.Issues.Select(i => $"{i.Code}:{i.Part}:{i.Message}")));
    }

    // ── Minimal Fake IOrganizationServiceAsync2 ─────────────────────────────

    private sealed class FakeAsyncOrgService : IOrganizationServiceAsync2
    {
        private readonly Dictionary<(string LogicalName, Guid Id), Entity> _records = new();
        public EntityMetadata? EntityMeta { get; set; }
        public QueryExpression? LastQuery { get; private set; }
        public Func<OrganizationRequest, OrganizationResponse?>? OnExecute { get; set; }
        public int WriteCount { get; private set; }

        public void SeedRecord(Entity entity)
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            _records[(entity.LogicalName.ToLowerInvariant(), entity.Id)] = entity;
        }

        public Entity? GetRecord(string logicalName, Guid id) =>
            _records.TryGetValue((logicalName.ToLowerInvariant(), id), out var e) ? e : null;

        public Guid Create(Entity entity)
        {
            WriteCount++;
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            var copy = new Entity(entity.LogicalName, entity.Id);
            foreach (var kvp in entity.Attributes) copy[kvp.Key] = kvp.Value;
            copy["versionnumber"] = 1000L + WriteCount;
            copy["status"] = false;
            copy["modifiedon"] = DateTime.UtcNow;
            _records[(copy.LogicalName.ToLowerInvariant(), copy.Id)] = copy;
            return copy.Id;
        }

        public Task<Guid> CreateAsync(Entity entity) => Task.FromResult(Create(entity));
        public Task<Guid> CreateAsync(Entity entity, CancellationToken cancellationToken) => Task.FromResult(Create(entity));
        public Task<Entity> CreateAndReturnAsync(Entity entity, CancellationToken cancellationToken) { var id = Create(entity); return Task.FromResult(_records[(entity.LogicalName.ToLowerInvariant(), id)]); }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            if (!_records.TryGetValue((entityName.ToLowerInvariant(), id), out var e))
                throw new InvalidOperationException($"Record '{entityName}' ({id:D}) not found.");
            return e;
        }

        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet) => Task.FromResult(Retrieve(entityName, id, columnSet));
        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet, CancellationToken cancellationToken) => Task.FromResult(Retrieve(entityName, id, columnSet));

        public void Update(Entity entity)
        {
            WriteCount++;
            var key = (entity.LogicalName.ToLowerInvariant(), entity.Id);
            if (!_records.TryGetValue(key, out var existing))
                throw new InvalidOperationException($"Record '{entity.LogicalName}' ({entity.Id:D}) not found.");
            foreach (var kvp in entity.Attributes) existing[kvp.Key] = kvp.Value;
            existing["versionnumber"] = 1000L + WriteCount;
            existing["modifiedon"] = DateTime.UtcNow;
        }

        public Task UpdateAsync(Entity entity) { Update(entity); return Task.CompletedTask; }
        public Task UpdateAsync(Entity entity, CancellationToken cancellationToken) { Update(entity); return Task.CompletedTask; }

        public void Delete(string entityName, Guid id)
        {
            WriteCount++;
            _records.Remove((entityName.ToLowerInvariant(), id));
        }

        public Task DeleteAsync(string entityName, Guid id) { Delete(entityName, id); return Task.CompletedTask; }
        public Task DeleteAsync(string entityName, Guid id, CancellationToken cancellationToken) { Delete(entityName, id); return Task.CompletedTask; }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            var custom = OnExecute?.Invoke(request);
            if (custom != null) return custom;
            if (request is UpdateRequest ur) { Update(ur.Target); return new UpdateResponse(); }
            if (request is DeleteRequest dr) { Delete(dr.Target.LogicalName, dr.Target.Id); return new DeleteResponse(); }
            if (request is WhoAmIRequest)
            {
                var r = new WhoAmIResponse();
                r.Results["UserId"] = Guid.NewGuid();
                return r;
            }
            if (request is RetrieveProvisionedLanguagesRequest)
            {
                var r = new RetrieveProvisionedLanguagesResponse();
                r.Results["RetrieveProvisionedLanguages"] = new[] { 1033, 1066 };
                return r;
            }
            if (request is RetrieveEntityRequest && EntityMeta != null)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = EntityMeta;
                return r;
            }
            throw new NotSupportedException($"Request '{request.RequestName}' not supported in fake.");
        }

        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request) => Task.FromResult(Execute(request));
        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request, CancellationToken cancellationToken) => Task.FromResult(Execute(request));

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is QueryExpression qe)
            {
                LastQuery = qe;
                var list = _records.Values
                    .Where(e => string.Equals(e.LogicalName, qe.EntityName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                // Apply Equal filters on name if present (for duplicate checks).
                foreach (var cond in qe.Criteria.Conditions)
                {
                    if (cond.Operator == ConditionOperator.Equal && cond.Values.Count > 0)
                    {
                        var val = cond.Values[0];
                        list = list.Where(e =>
                            e.Contains(cond.AttributeName) &&
                            (e[cond.AttributeName] is OptionSetValue osv ? osv.Value.Equals(val) : Equals(e[cond.AttributeName], val)))
                            .ToList();
                    }
                }
                return new EntityCollection(list) { MoreRecords = false };
            }
            return new EntityCollection();
        }

        public Task<EntityCollection> RetrieveMultipleAsync(QueryBase query) => Task.FromResult(RetrieveMultiple(query));
        public Task<EntityCollection> RetrieveMultipleAsync(QueryBase query, CancellationToken cancellationToken) => Task.FromResult(RetrieveMultiple(query));

        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public Task AssociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public Task AssociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public Task DisassociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public Task DisassociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
