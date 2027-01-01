using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Automation;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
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
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class Wave3OperationsTests
{
    private static readonly Guid SysAdminTemplateId = new("627090ff-40a3-4053-8790-584edc5be201");
    private readonly List<string> _tempFiles = new();

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var f in _tempFiles)
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = false)
    {
        var info = FakeItEasy.A.Fake<IMcpConnectionInfo>();
        FakeItEasy.A.CallTo(() => info.ConnectedOrgUri).Returns(new Uri("https://test.example.invalid"));
        return new("test", fake.Client, dryRun, null, fake.Client, null, info, null, null, bypassElicitation: bypass);
    }

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    private static Entity MakeSysAdminRole() => new("role", Guid.NewGuid())
    {
        ["name"] = "System Administrator",
        ["roletemplateid"] = new EntityReference("roletemplate", SysAdminTemplateId)
    };

    private static bool IsRoleQuery(QueryBase q) =>
        (q is QueryExpression qe && qe.EntityName == "role") ||
        (q is FetchExpression fe && (fe.Query.Contains("entity name='role'", StringComparison.OrdinalIgnoreCase) ||
                                     fe.Query.Contains("entity name=\"role\"", StringComparison.OrdinalIgnoreCase)));

    private string CreateTempSolutionZip(string uniqueName, string version, bool managed)
    {
        var path = Path.Combine(Path.GetTempPath(), $"devkit_sol_{Guid.NewGuid():N}.zip");
        using (var fs = File.Create(path))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("solution.xml");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write($@"<ImportExportXml><SolutionManifest>
                <UniqueName>{uniqueName}</UniqueName>
                <LocalizedNames><LocalizedName description=""{uniqueName} Display"" languagecode=""1033"" /></LocalizedNames>
                <Version>{version}</Version>
                <Managed>{(managed ? 1 : 0)}</Managed>
                <Publisher><UniqueName>dks</UniqueName></Publisher>
            </SolutionManifest></ImportExportXml>");
        }
        _tempFiles.Add(path);
        return path;
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task SolutionImport_RequiresFormForExactPackage_EvenWithBypass(bool runAsync, bool managed)
    {
        var path = CreateTempSolutionZip("Protected", "1.0.0.0", managed);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(archive.CreateEntry("customizations.xml").Open()))
            writer.Write("<ImportExportXml><Entities><Entity><EntityInfo><entity Name='dev_Ticket'><empty/><IsSLAEnabled>1</IsSLAEnabled><ChangeTrackingEnabled>true</ChangeTrackingEnabled></entity></EntityInfo></Entity></Entities></ImportExportXml>");
        var bytes = File.ReadAllBytes(path);
        using var fake = new FakeSdkClient();
        byte[]? submitted = null;
        fake.OnRetrieveMultiple = q => IsRoleQuery(q) ? new EntityCollection([MakeSysAdminRole()]) : new EntityCollection();
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            Assert.AreEqual(runAsync ? "ImportSolutionAsync" : "ImportSolution", req.RequestName);
            submitted = (byte[])req["CustomizationFile"];
            return runAsync ? new OrganizationResponse() : new ImportSolutionResponse();
        };
        var conn = MakeBundle(fake, bypass: false);
        Task<CallToolResult> Run(Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? ask) =>
            SolutionImportOperations.HandleImportAsync(conn,
                McpPayload.From(new JsonObject { ["file_path"] = path, ["async"] = runAsync }),
                () => Task.FromResult<string?>(Path.GetTempPath()), ask, CancellationToken.None);
        Assert.AreEqual("confirmation_unavailable", Structured(await Run(null)).GetProperty("status").GetString());
        var declined = await Run((_, _) => Task.FromResult(new ElicitResult { Action = "decline" }));
        Assert.IsFalse(Structured(declined).GetProperty("executed").GetBoolean());
        Assert.Throws<InvalidOperationException>(() => DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.SolutionImportHelper.Import(conn.Context, conn.OrgService, bytes));
        Assert.IsNull(submitted);
        string? message = null;
        var accepted = await Run((form, _) =>
        {
            message = form.Message;
            File.WriteAllText(path, "changed after confirmation");
            return Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement> { ["confirm_solution_import"] = JsonSerializer.SerializeToElement(true) }
            });
        });
        Assert.IsFalse(accepted.IsError == true, accepted.GetText());
        foreach (var part in new[] { "dev_Ticket: change_tracking, is_sla_enabled", "test.example.invalid",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), managed ? "published immediately" : "require publishing" })
            StringAssert.Contains(message, part);
        CollectionAssert.AreEqual(bytes, submitted);
    }

    [TestMethod]
    public async Task SolutionImport_InvalidInventory_BlocksBeforeConfirmation()
    {
        using var fake = new FakeSdkClient();
        var path = CreateTempSolutionZip("Protected", "1.0", false);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(archive.CreateEntry("customizations.xml").Open()))
            writer.Write("<invalid>");
        var result = await SolutionImportOperations.HandleImportAsync(MakeBundle(fake, bypass: true),
            McpPayload.From(new JsonObject { ["file_path"] = path }),
            () => Task.FromResult<string?>(Path.GetTempPath()), null, CancellationToken.None);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "customizations.xml");
    }

    [TestMethod]
    public async Task SolutionImport_DryRunPreview_ElicitationGate_AndLiveSyncAsync()
    {
        var zipPath = CreateTempSolutionZip("DevKitTestSol", "1.2.0.0", managed: false);
        var syncExecuted = false;
        var asyncExecuted = false;

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q => IsRoleQuery(q)
            ? new EntityCollection(new List<Entity> { MakeSysAdminRole() })
            : new EntityCollection();
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is ImportSolutionRequest)
            {
                syncExecuted = true;
                return new ImportSolutionResponse();
            }
            if (req.RequestName == "ImportSolutionAsync")
            {
                asyncExecuted = true;
                var resp = new OrganizationResponse();
                resp.Results["AsyncOperationId"] = Guid.NewGuid();
                resp.Results["ImportJobKey"] = Guid.NewGuid();
                return resp;
            }
            throw new InvalidOperationException(req.RequestName);
        };

        var dryConn = MakeBundle(fake, dryRun: true);
        var conn = MakeBundle(fake);

        // Server-level dry-run inspects zip without executing
        var dryRes = await SolutionImportOperations.HandleImportAsync(dryConn,
            McpPayload.From(new JsonObject { ["file_path"] = zipPath }),
            () => Task.FromResult<string?>(Path.GetTempPath()), null, CancellationToken.None);
        Assert.IsFalse(dryRes.IsError == true, dryRes.GetText());
        Assert.AreEqual("not_executed", Structured(dryRes).GetProperty("status").GetString());
        Assert.AreEqual("DevKitTestSol", Structured(dryRes).GetProperty("package").GetProperty("uniqueName").GetString());
        Assert.IsFalse(syncExecuted);

        // Live declined -> blocked without executing (IsError=false per standardized Elicitation policy)
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> decline = (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });
        var decRes = await SolutionImportOperations.HandleImportAsync(conn,
            McpPayload.From(new JsonObject { ["file_path"] = zipPath }),
            () => Task.FromResult<string?>(Path.GetTempPath()), decline, CancellationToken.None);
        Assert.IsFalse(decRes.IsError == true, decRes.GetText());
        Assert.AreEqual("confirmation_declined", Structured(decRes).GetProperty("status").GetString());
        Assert.IsFalse(Structured(decRes).GetProperty("executed").GetBoolean());
        Assert.IsFalse(syncExecuted);

        // Live accepted sync
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> accept = (_, _) =>
            Task.FromResult(new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["confirm_solution_import"] = JsonDocument.Parse("true").RootElement } });
        var syncRes = await SolutionImportOperations.HandleImportAsync(conn,
            McpPayload.From(new JsonObject { ["file_path"] = zipPath }),
            () => Task.FromResult<string?>(Path.GetTempPath()), accept, CancellationToken.None);
        Assert.IsFalse(syncRes.IsError == true, syncRes.GetText());
        Assert.IsTrue(syncExecuted);

        // Live accepted async
        var asyncRes = await SolutionImportOperations.HandleImportAsync(conn,
            McpPayload.From(new JsonObject { ["file_path"] = zipPath, ["async"] = true }),
            () => Task.FromResult<string?>(Path.GetTempPath()), accept, CancellationToken.None);
        Assert.IsFalse(asyncRes.IsError == true, asyncRes.GetText());
        Assert.IsTrue(asyncExecuted);
        Assert.AreEqual("submitted_async", Structured(asyncRes).GetProperty("status").GetString());
    }

    [TestMethod]
    public void ConnectionRef_ListUnbound_Detail_AndBind()
    {
        var boundId = Guid.NewGuid();
        var unboundId = Guid.NewGuid();
        var bound = new Entity("connectionreference", boundId)
        {
            ["connectionreferencelogicalname"] = "dks_shared_dv",
            ["connectionreferencedisplayname"] = "Dataverse Conn",
            ["connectorid"] = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps",
            ["connectionid"] = "conn-123"
        };
        var unbound = new Entity("connectionreference", unboundId)
        {
            ["connectionreferencelogicalname"] = "dks_shared_mail",
            ["connectionreferencedisplayname"] = "Mail Conn",
            ["connectorid"] = "/providers/Microsoft.PowerApps/apis/shared_office365"
        };

        string? boundConnId = null;
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return new EntityCollection(new List<Entity> { MakeSysAdminRole() });
            if (q is QueryExpression qe && qe.EntityName == "connectionreference" && qe.Criteria.Conditions.Count > 0)
                return new EntityCollection(new List<Entity> { unbound });
            return new EntityCollection(new List<Entity> { bound, unbound });
        };
        fake.OnExecute = req => req is WhoAmIRequest ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } } : throw new InvalidOperationException(req.RequestName);
        fake.OnUpdate = e => boundConnId = e.GetAttributeValue<string>("connectionid");

        var conn = MakeBundle(fake);

        var listRes = ConnectionReferenceOperations.Run(conn, "list", null, null, McpPayload.From(new JsonObject { ["unbound_only"] = true }), CancellationToken.None);
        Assert.IsFalse(listRes.IsError == true, listRes.GetText());
        Assert.AreEqual(1, Structured(listRes).GetProperty("totalCount").GetInt32());

        var detRes = ConnectionReferenceOperations.Run(conn, "detail", "dks_shared_mail", null, McpPayload.From(null), CancellationToken.None);
        Assert.IsFalse(detRes.IsError == true, detRes.GetText());
        Assert.IsFalse(Structured(detRes).GetProperty("connectionReference").GetProperty("isBound").GetBoolean());

        var bindRes = ConnectionReferenceOperations.Run(conn, "bind", "dks_shared_mail", null, McpPayload.From(new JsonObject { ["connection_id"] = "conn-999", ["dry_run"] = false }), CancellationToken.None);
        Assert.IsFalse(bindRes.IsError == true, bindRes.GetText());
        Assert.AreEqual("conn-999", boundConnId);
    }

    [TestMethod]
    public void EnterpriseRulesInspector_SlasAndDuplicateRules_ListDetailAndMissingEntity()
    {
        var slaId = Guid.NewGuid();
        var dupId = Guid.NewGuid();

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "sla")
                return new EntityCollection(new List<Entity> { new Entity("sla", slaId) { ["name"] = "Gold SLA", ["objecttypecode"] = "incident", ["statecode"] = new OptionSetValue(1) } });
            if (qe.EntityName == "slaitem")
                return new EntityCollection(new List<Entity> { new Entity("slaitem", Guid.NewGuid()) { ["name"] = "First Response", ["sequencenumber"] = 1, ["failureafter"] = 60, ["warnafter"] = 30 } });
            if (qe.EntityName == "duplicaterule")
                return new EntityCollection(new List<Entity> { new Entity("duplicaterule", dupId) { ["name"] = "Account Name Match", ["baseentityname"] = "account", ["matchingentityname"] = "account", ["statecode"] = new OptionSetValue(1) } });
            if (qe.EntityName == "duplicaterulecondition")
                return new EntityCollection(new List<Entity> { new Entity("duplicaterulecondition", Guid.NewGuid()) { ["baseattributename"] = "name", ["matchingattributename"] = "name", ["operatorcode"] = new OptionSetValue(0) } });
            return new EntityCollection();
        };

        var slaDetail = EnterpriseRulesInspector.InspectSlas(fake.Client, slaId.ToString("D"), null, null, null, 50);
        Assert.IsFalse(slaDetail.IsError == true, slaDetail.GetText());
        Assert.AreEqual(1, Structured(slaDetail).GetProperty("items").GetArrayLength());

        var dupDetail = EnterpriseRulesInspector.InspectDuplicateRules(fake.Client, dupId.ToString("D"), null, null, null, 50);
        Assert.IsFalse(dupDetail.IsError == true, dupDetail.GetText());
        Assert.AreEqual("ExactMatch", Structured(dupDetail).GetProperty("conditions")[0].GetProperty("operatorCode").GetString());

        // Missing SLA entity handled gracefully
        fake.OnRetrieveMultiple = _ => throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80041102) });
        var missingSla = EnterpriseRulesInspector.InspectSlas(fake.Client, null, null, null, null, 50);
        Assert.IsFalse(missingSla.IsError == true, missingSla.GetText());
        Assert.AreEqual(0, Structured(missingSla).GetProperty("totalCount").GetInt32());
    }

    [TestMethod]
    public void EnterpriseRulesInspector_ValidatesIdsAndTruncatesLists()
    {
        using var fake = new FakeSdkClient();
        var slaId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "sla")
            {
                var slas = new List<Entity>
                {
                    new("sla", slaId) { ["name"] = "Gold", ["isdefault"] = true, ["slatype"] = new OptionSetValue(1) },
                    new("sla", Guid.NewGuid()) { ["name"] = "Silver" }
                };
                if (qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault() is Guid requestedId)
                    slas = slas.Where(entity => entity.Id == requestedId).ToList();
                return new EntityCollection(slas);
            }
            if (qe.EntityName == "duplicaterule")
            {
                var rules = new List<Entity>
                {
                    new("duplicaterule", ruleId) { ["name"] = "Account Match", ["iscasesensitive"] = true, ["statuscode"] = new OptionSetValue(2) },
                    new("duplicaterule", Guid.NewGuid()) { ["name"] = "Contact Match" }
                };
                if (qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault() is Guid requestedId)
                    rules = rules.Where(entity => entity.Id == requestedId).ToList();
                return new EntityCollection(rules);
            }
            return new EntityCollection();
        };

        Assert.IsTrue(EnterpriseRulesInspector.InspectSlas(fake.Client, "not-a-guid", null, null, null, 1).IsError == true);
        Assert.IsTrue(EnterpriseRulesInspector.InspectDuplicateRules(fake.Client, Guid.Empty.ToString("D"), null, null, null, 1).IsError == true);
        Assert.IsTrue(EnterpriseRulesInspector.InspectSlas(fake.Client, Guid.NewGuid().ToString("D"), null, null, null, 1).IsError == true);
        Assert.IsTrue(EnterpriseRulesInspector.InspectDuplicateRules(fake.Client, Guid.NewGuid().ToString("D"), null, null, null, 1).IsError == true);

        var slaList = EnterpriseRulesInspector.InspectSlas(fake.Client, null, null, null, "active", 1);
        Assert.IsFalse(slaList.IsError == true, slaList.GetText());
        Assert.IsTrue(Structured(slaList).GetProperty("truncated").GetBoolean());
        Assert.AreEqual(1, Structured(slaList).GetProperty("slas").GetArrayLength());
        Assert.AreEqual("Enhanced", Structured(slaList).GetProperty("slas")[0].GetProperty("slaType").GetString());

        var ruleList = EnterpriseRulesInspector.InspectDuplicateRules(fake.Client, null, null, null, "published", 1);
        Assert.IsFalse(ruleList.IsError == true, ruleList.GetText());
        Assert.IsTrue(Structured(ruleList).GetProperty("truncated").GetBoolean());
        Assert.IsTrue(Structured(ruleList).GetProperty("duplicateRules")[0].GetProperty("isCaseSensitive").GetBoolean());
    }

    [TestMethod]
    public void EnterpriseRulesInspector_MapsDuplicateOperatorsAndUnknownValues()
    {
        var map = typeof(EnterpriseRulesInspector).GetMethod("MapDuplicateOperator",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var expected = new[] { "ExactMatch", "SameFirstCharacters", "SameLastCharacters", "SameDate",
            "SameDateAndTime", "ExactMatchPicklistLabel", "ExactMatchPicklistValue" };
        for (var i = 0; i < expected.Length; i++)
            Assert.AreEqual(expected[i], map.Invoke(null, [i]));
        Assert.AreEqual("17", map.Invoke(null, [17]));
        Assert.AreEqual("Unknown", map.Invoke(null, [null]));
    }

    [TestMethod]
    public void MobileOfflineProfile_ListDetailAddRemovePublish()
    {
        var profileId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var profile = new Entity("mobileofflineprofile", profileId) { ["name"] = "Field Profile", ["ismanaged"] = false };
        var existingItems = new List<Entity>();

        var accMeta = TestMetadata.Entity("account", "Account");
        typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(accMeta, 1);

        var published = false;
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            if (IsRoleQuery(q)) return new EntityCollection(new List<Entity> { MakeSysAdminRole() });
            var qe = (QueryExpression)q;
            if (qe.EntityName == "mobileofflineprofile") return new EntityCollection(new List<Entity> { profile });
            if (qe.EntityName == "mobileofflineprofileitem") return new EntityCollection(existingItems);
            return new EntityCollection();
        };
        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accMeta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accMeta } },
            PublishXmlRequest => SetFlag(ref published, new PublishXmlResponse()),
            _ => throw new InvalidOperationException(req.RequestName)
        };
        fake.OnCreate = e =>
        {
            e.Id = itemId;
            existingItems.Add(e);
            return itemId;
        };
        fake.OnDelete = (_, id) => existingItems.RemoveAll(x => x.Id == id);

        var conn = MakeBundle(fake);

        Assert.IsFalse(MobileOfflineProfileOperations.Run(conn, "list", null, null, null, McpPayload.From(null), CancellationToken.None).IsError == true);
        Assert.IsFalse(MobileOfflineProfileOperations.Run(conn, "detail", null, profileId.ToString("D"), null, McpPayload.From(null), CancellationToken.None).IsError == true);

        // Add entity live
        var addRes = MobileOfflineProfileOperations.Run(conn, "add_entity", "account", profileId.ToString("D"), null, McpPayload.From(new JsonObject { ["criteria"] = "all_records", ["dry_run"] = false }), CancellationToken.None);
        Assert.IsFalse(addRes.IsError == true, addRes.GetText());
        Assert.AreEqual(1, existingItems.Count);

        // Publish live
        var pubRes = MobileOfflineProfileOperations.Run(conn, "publish", null, profileId.ToString("D"), null, McpPayload.From(new JsonObject { ["dry_run"] = false }), CancellationToken.None);
        Assert.IsFalse(pubRes.IsError == true, pubRes.GetText());
        Assert.IsTrue(published);

        // Remove entity live
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> acceptRemove = (_, _) =>
            Task.FromResult(new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["confirmRemoveOfflineProfileEntity"] = JsonDocument.Parse("true").RootElement } });
        var remRes = MobileOfflineProfileOperations.Run(conn, "remove_entity", "account", profileId.ToString("D"), null, McpPayload.From(new JsonObject { ["dry_run"] = false }), CancellationToken.None, acceptRemove);
        Assert.IsFalse(remRes.IsError == true, remRes.GetText());
        Assert.AreEqual(0, existingItems.Count);
    }

    [TestMethod]
    public void MobileOfflineProfile_CreateAndAddEntity_ValidatesNamesCriteriaAndMetadata()
    {
        var profileId = Guid.NewGuid();
        var existingProfile = new Entity("mobileofflineprofile", profileId)
        {
            ["name"] = "Existing",
            ["ismanaged"] = false
        };
        var accountMetadata = TestMetadata.Entity("account", "Account");
        typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(accountMetadata, 1);
        var createdProfiles = new List<Entity>();
        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = query => query is QueryExpression qe && qe.EntityName == "mobileofflineprofile"
                ? new EntityCollection(qe.Criteria.Conditions.Any(c =>
                    (c.AttributeName == "name" && c.Values.Contains("Existing")) ||
                    (c.AttributeName == "mobileofflineprofileid" && c.Values.Contains(profileId)))
                    ? new[] { existingProfile }
                    : Array.Empty<Entity>())
                : new EntityCollection(),
            OnExecute = request => request switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
                {
                    Results = { ["EntityMetadata"] = new[] { accountMetadata } }
                },
                RetrieveEntityRequest => new RetrieveEntityResponse
                {
                    Results = { ["EntityMetadata"] = accountMetadata }
                },
                _ => new OrganizationResponse()
            },
            OnCreate = entity =>
            {
                entity.Id = Guid.NewGuid();
                createdProfiles.Add(entity);
                return entity.Id;
            }
        };

        var missingName = MobileOfflineProfileOperations.Run(
            MakeBundle(fake), "create", null, null, " ", McpPayload.From(null), CancellationToken.None);
        Assert.IsTrue(missingName.IsError == true);
        StringAssert.Contains(missingName.GetText(), "name is required");

        var duplicate = MobileOfflineProfileOperations.Run(
            MakeBundle(fake), "create", null, null, "Existing", McpPayload.From(null), CancellationToken.None);
        Assert.IsTrue(duplicate.IsError == true);
        StringAssert.Contains(duplicate.GetText(), "already exists");

        var preview = MobileOfflineProfileOperations.Run(
            MakeBundle(fake, dryRun: true), "create", null, null, " New ",
            McpPayload.From(new JsonObject { ["description"] = " A profile " }), CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, preview.GetText());
        Assert.AreEqual(0, createdProfiles.Count);
        StringAssert.Contains(preview.GetText(), "Would create Mobile Offline Profile 'New'");

        var invalidProfile = MobileOfflineProfileOperations.Run(
            MakeBundle(fake), "add_entity", "account", Guid.NewGuid().ToString("D"), null,
            McpPayload.From(new JsonObject()), CancellationToken.None);
        Assert.IsTrue(invalidProfile.IsError == true);
        StringAssert.Contains(invalidProfile.GetText(), "not found");

        var noEntity = MobileOfflineProfileOperations.Run(
            MakeBundle(fake), "add_entity", " ", profileId.ToString("D"), null,
            McpPayload.From(new JsonObject()), CancellationToken.None);
        Assert.IsTrue(noEntity.IsError == true);
        StringAssert.Contains(noEntity.GetText(), "entity_name is required");

        var noObjectTypeCode = TestMetadata.Entity("contact", "Contact");
        typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(noObjectTypeCode, null);
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = new[] { accountMetadata, noObjectTypeCode } }
            },
            RetrieveEntityRequest retrieve => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = retrieve.LogicalName == "contact" ? noObjectTypeCode : accountMetadata }
            },
            _ => new OrganizationResponse()
        };
        var noCode = MobileOfflineProfileOperations.Run(
            MakeBundle(fake), "add_entity", "contact", profileId.ToString("D"), null,
            McpPayload.From(new JsonObject()), CancellationToken.None);
        Assert.IsTrue(noCode.IsError == true);
        StringAssert.Contains(noCode.GetText(), "does not have an ObjectTypeCode");

        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = new[] { accountMetadata } }
            },
            RetrieveEntityRequest => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = accountMetadata }
            },
            _ => new OrganizationResponse()
        };
        foreach (var (criteria, expected) in new[]
        {
            ("not-a-criteria", "Invalid payload.criteria"),
            ("custom_filter", "payload.filter_xml (FetchXML) is required")
        })
        {
            var result = MobileOfflineProfileOperations.Run(
                MakeBundle(fake), "add_entity", "account", profileId.ToString("D"), null,
                McpPayload.From(new JsonObject { ["criteria"] = criteria }), CancellationToken.None);
            Assert.IsTrue(result.IsError == true, result.GetText());
            StringAssert.Contains(result.GetText(), expected);
        }
    }

    private static T SetFlag<T>(ref bool flag, T response)
    {
        flag = true;
        return response;
    }
}
