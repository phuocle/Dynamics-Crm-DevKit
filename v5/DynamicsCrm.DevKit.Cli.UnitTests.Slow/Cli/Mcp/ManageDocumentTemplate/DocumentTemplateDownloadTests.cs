#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageDocumentTemplate;

[TestClass]
public sealed class DocumentTemplateDownloadTests
{
    private string _workspace = "";

    [TestInitialize]
    public void Setup()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "devkit-doctpl-dl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspace);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_workspace)) Directory.Delete(_workspace, recursive: true); } catch { }
    }

    private sealed class DownloadFakeOrg : IOrganizationService, Microsoft.PowerPlatform.Dataverse.Client.IOrganizationServiceAsync2
    {
        private readonly Dictionary<Guid, Entity> _map = new();
        public void Add(Entity e) => _map[e.Id] = e;

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => _map[id];
        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet) => Task.FromResult(_map[id]);
        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet, CancellationToken ct) => Task.FromResult(_map[id]);

        public Guid Create(Entity entity) => throw new NotSupportedException();
        public Task<Guid> CreateAsync(Entity entity) => throw new NotSupportedException();
        public Task<Guid> CreateAsync(Entity entity, CancellationToken ct) => throw new NotSupportedException();
        public Task<Entity> CreateAndReturnAsync(Entity entity, CancellationToken ct) => throw new NotSupportedException();
        public void Update(Entity entity) => throw new NotSupportedException();
        public Task UpdateAsync(Entity entity) => throw new NotSupportedException();
        public Task UpdateAsync(Entity entity, CancellationToken ct) => throw new NotSupportedException();
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        public Task DeleteAsync(string entityName, Guid id) => throw new NotSupportedException();
        public Task DeleteAsync(string entityName, Guid id, CancellationToken ct) => throw new NotSupportedException();
        public OrganizationResponse Execute(OrganizationRequest request) => new();
        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request) => Task.FromResult(new OrganizationResponse());
        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request, CancellationToken ct) => Task.FromResult(new OrganizationResponse());
        public EntityCollection RetrieveMultiple(QueryBase query) => new();
        public Task<EntityCollection> RetrieveMultipleAsync(QueryBase query) => Task.FromResult(new EntityCollection());
        public Task<EntityCollection> RetrieveMultipleAsync(QueryBase query, CancellationToken ct) => Task.FromResult(new EntityCollection());
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public Task AssociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public Task AssociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities, CancellationToken ct) => throw new NotSupportedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public Task DisassociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public Task DisassociateAsync(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities, CancellationToken ct) => throw new NotSupportedException();
    }

    private static byte[] MakeValidDocx()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""");
            Write(zip, "_rels/.rels", """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>""");
            Write(zip, "word/document.xml", """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Hello</w:t></w:r></w:p></w:body></w:document>""");
        }
        return ms.ToArray();
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        var e = zip.CreateEntry(name);
        using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
        sw.Write(content);
    }

    private DocumentTemplateWorker NewWorker(DownloadFakeOrg org, bool dryRun = false, string? host = "org.example.com")
        => new(org, null, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun, bypassElicitation: true), "default", host, null, () => Task.FromResult(_workspace));

    [TestMethod]
    public async Task Download_CoversUnknownTypeBadBase64UnsafePackageDryRunAndSuccess()
    {
        var org = new DownloadFakeOrg();

        var idUnknown = Guid.NewGuid();
        org.Add(new Entity("documenttemplate", idUnknown) { ["name"] = "U", ["documenttype"] = new OptionSetValue(99), ["content"] = "" });

        var idBadB64 = Guid.NewGuid();
        org.Add(new Entity("documenttemplate", idBadB64) { ["name"] = "B", ["documenttype"] = new OptionSetValue(2), ["content"] = "!!!not-base64!!!" });

        var idUnsafe = Guid.NewGuid();
        org.Add(new Entity("documenttemplate", idUnsafe) { ["name"] = "S", ["documenttype"] = new OptionSetValue(2), ["content"] = Convert.ToBase64String("not-a-zip"u8.ToArray()) });

        var idValid = Guid.NewGuid();
        var docxB64 = Convert.ToBase64String(MakeValidDocx());
        org.Add(new Entity("documenttemplate", idValid)
        {
            ["name"] = "Account Summary",
            ["documenttype"] = new OptionSetValue(2),
            ["associatedentitytypecode"] = "account",
            ["languagecode"] = 1033,
            ["content"] = docxB64
        });

        var worker = NewWorker(org);
        var dryWorker = NewWorker(org, dryRun: true);
        var noHostWorker = NewWorker(org, host: null);

        Assert.IsTrue((await worker.ExecuteAsync(DocumentTemplateRequest.Parse("download", idUnknown.ToString("D"), null, null, JsonNode.Parse("""{"scope":"organization"}""") as JsonObject).Request!, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await worker.ExecuteAsync(DocumentTemplateRequest.Parse("download", idBadB64.ToString("D"), null, null, JsonNode.Parse("""{"scope":"organization"}""") as JsonObject).Request!, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await worker.ExecuteAsync(DocumentTemplateRequest.Parse("download", idUnsafe.ToString("D"), null, null, JsonNode.Parse("""{"scope":"organization"}""") as JsonObject).Request!, CancellationToken.None)).IsError == true);

        var rDry = await dryWorker.ExecuteAsync(DocumentTemplateRequest.Parse("download", idValid.ToString("D"), null, null, JsonNode.Parse("""{"scope":"organization"}""") as JsonObject).Request!, CancellationToken.None);
        Assert.IsFalse(rDry.IsError == true);

        var rReal = await worker.ExecuteAsync(DocumentTemplateRequest.Parse("download", idValid.ToString("D"), null, null, JsonNode.Parse("""{"scope":"organization"}""") as JsonObject).Request!, CancellationToken.None);
        Assert.IsFalse(rReal.IsError == true);

        var rNoHost = await noHostWorker.ExecuteAsync(DocumentTemplateRequest.Parse("download", idValid.ToString("D"), null, null, JsonNode.Parse("""{"scope":"organization"}""") as JsonObject).Request!, CancellationToken.None);
        Assert.IsFalse(rNoHost.IsError == true);
    }
}
