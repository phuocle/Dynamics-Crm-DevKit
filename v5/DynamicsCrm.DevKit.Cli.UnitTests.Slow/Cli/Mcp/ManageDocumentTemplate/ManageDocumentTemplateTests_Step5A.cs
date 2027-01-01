#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageDocumentTemplate;

[TestClass]
public sealed class ManageDocumentTemplateTests_Step5A
{
    private string _workspace = "";

    [TestInitialize]
    public void Setup()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "devkit-doctpl-step5a-" + Guid.NewGuid().ToString("N"));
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

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private DocumentTemplateWorker NewWorker(
        Step5AFakeOrgService service,
        bool dryRun = false,
        bool bypassElicitation = true,
        string? host = "org.example.com")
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
            askUser: null,
            () => Task.FromResult(_workspace));
    }

    // ── L423.1: Block solution_name for personal & organization templates (0 writes) ──

    [TestMethod]
    public void L423_1_SolutionNameBlocked_ForOrganizationAndPersonal_OnAllWriteActions_ZeroWrites()
    {
        var service = new Step5AFakeOrgService();
        var id = Guid.NewGuid().ToString("D");
        var teamId = Guid.NewGuid().ToString("D");

        var writeCases = new (string Action, string? Id, string? Name, JsonObject Payload)[]
        {
            ("create", null, "Test Template", new JsonObject { ["scope"] = "organization", ["document_type"] = "word", ["entity_name"] = "account", ["language_code"] = 1033, ["file_path"] = "a.docx" }),
            ("create", null, "Test Template", new JsonObject { ["scope"] = "personal", ["document_type"] = "excel", ["entity_name"] = "account", ["language_code"] = 1033, ["file_path"] = "a.xlsx" }),
            ("update", id, "Renamed", new JsonObject { ["scope"] = "organization" }),
            ("update", id, "Renamed", new JsonObject { ["scope"] = "personal" }),
            ("delete", id, null, new JsonObject { ["scope"] = "organization" }),
            ("delete", id, null, new JsonObject { ["scope"] = "personal" }),
            ("undo", null, null, new JsonObject { ["scope"] = "organization", ["backup_path"] = "backup.meta.json" }),
            ("undo", null, null, new JsonObject { ["scope"] = "personal", ["backup_path"] = "backup.meta.json" }),
            ("activate", id, null, new JsonObject { ["scope"] = "organization" }),
            ("activate", id, null, new JsonObject { ["scope"] = "personal" }),
            ("deactivate", id, null, new JsonObject { ["scope"] = "organization" }),
            ("deactivate", id, null, new JsonObject { ["scope"] = "personal" }),
            ("share", id, null, new JsonObject { ["scope"] = "personal", ["team_id"] = teamId, ["access_rights"] = new JsonArray("Read") }),
            ("unshare", id, null, new JsonObject { ["scope"] = "personal", ["team_id"] = teamId })
        };

        foreach (var (action, reqId, reqName, payload) in writeCases)
        {
            var expectedScope = payload["scope"]!.GetValue<string>();
            var expectedLogical = expectedScope == "personal" ? "personaldocumenttemplate" : "documenttemplate";

            var (req, err) = DocumentTemplateRequest.Parse(action, reqId, reqName, "CoreSolution", payload);
            Assert.IsNull(req, $"Expected null request for {action}/{expectedScope} when solution_name is supplied.");
            Assert.IsNotNull(err, $"Expected error for {action}/{expectedScope} when solution_name is supplied.");
            Assert.IsTrue(err!.IsError == true);

            var msg = Text(err);
            StringAssert.Contains(msg, "solution_name");
            StringAssert.Contains(msg, expectedLogical);
            StringAssert.Contains(msg, "solution component");
            StringAssert.Contains(msg, "Email Template");
            StringAssert.Contains(msg, "ObjectTypeCode");

            var details = Structured(err)["details"]!.AsObject();
            Assert.AreEqual("solution_name_not_supported", details["code"]!.GetValue<string>());
            Assert.AreEqual(expectedScope, details["scope"]!.GetValue<string>());
            Assert.AreEqual(expectedLogical, details["logicalName"]!.GetValue<string>());
        }

        Assert.AreEqual(0, service.WriteCount, "Blocked solution_name requests must perform 0 Dataverse writes.");
        Assert.AreEqual(0, service.ExecutedRequests.Count);
    }

    // ── L423.2: Activate / Deactivate via UpdateRequest(status only), Excel & Word, Org & Personal ──

    [TestMethod]
    [DataRow("organization", "documenttemplate", 1, "excel", "Excel")]
    [DataRow("organization", "documenttemplate", 2, "word", "Word")]
    [DataRow("personal", "personaldocumenttemplate", 1, "excel", "Excel")]
    [DataRow("personal", "personaldocumenttemplate", 2, "word", "Word")]
    public async Task L423_2_ActivateAndDeactivate_PatchesOnlyBooleanStatus_PreservesContentHash(
        string scope,
        string logicalName,
        int documentTypeCode,
        string expectedDocType,
        string expectedDocTypeLabel)
    {
        var service = new Step5AFakeOrgService();
        var templateId = Guid.NewGuid();
        var rawContent = Encoding.UTF8.GetBytes($"PK-synthetic-{scope}-{expectedDocType}-content-payload");
        var expectedSha = Sha256Hex(rawContent);

        service.SeedRecord(new Entity(logicalName, templateId)
        {
            ["name"] = $"Template {scope} {expectedDocTypeLabel}",
            ["documenttype"] = new OptionSetValue(documentTypeCode),
            ["associatedentitytypecode"] = "account",
            ["languagecode"] = 1033,
            ["status"] = true, // true = Draft
            ["content"] = Convert.ToBase64String(rawContent),
            ["versionnumber"] = 100L
        });

        var worker = NewWorker(service);

        // 1. Activate: Draft (true) -> Activated (false)
        var (actReq, actErr) = DocumentTemplateRequest.Parse("activate", templateId.ToString("D"), null, null, new JsonObject
        {
            ["scope"] = scope
        });
        Assert.IsNull(actErr);
        var actRes = await worker.ExecuteAsync(actReq!, CancellationToken.None);
        Assert.IsFalse(actRes.IsError == true, Text(actRes));

        var actJson = Structured(actRes);
        Assert.AreEqual("activate", actJson["action"]!.GetValue<string>());
        Assert.AreEqual(scope, actJson["scope"]!.GetValue<string>());
        Assert.AreEqual("activated", actJson["status"]!.GetValue<string>());
        Assert.IsFalse(actJson["templateStatusValue"]!.GetValue<bool>());
        Assert.AreEqual("Activated", actJson["templateStatusLabel"]!.GetValue<string>());
        Assert.AreEqual(documentTypeCode, actJson["documentTypeCode"]!.GetValue<int>());
        Assert.AreEqual(expectedDocType, actJson["documentType"]!.GetValue<string>());
        Assert.AreEqual(expectedDocTypeLabel, actJson["documentTypeLabel"]!.GetValue<string>());
        Assert.AreEqual(expectedSha, actJson["contentSha256Before"]!.GetValue<string>());
        Assert.AreEqual(expectedSha, actJson["contentSha256After"]!.GetValue<string>());
        Assert.IsTrue(actJson["contentUnchanged"]!.GetValue<bool>());
        Assert.IsTrue(actJson["verified"]!.GetValue<bool>());

        // Verify UpdateRequest ONLY patched Boolean 'status' = false, never statecode/SetState/content.
        Assert.AreEqual(1, service.WriteCount);
        var actUpdate = service.ExecutedRequests.OfType<UpdateRequest>().Single();
        Assert.AreEqual(logicalName, actUpdate.Target.LogicalName);
        Assert.AreEqual(templateId, actUpdate.Target.Id);
        Assert.AreEqual(1, actUpdate.Target.Attributes.Count);
        Assert.IsTrue(actUpdate.Target.Attributes.ContainsKey("status"));
        Assert.AreEqual(false, actUpdate.Target["status"]);
        Assert.IsFalse(actUpdate.Target.Attributes.ContainsKey("content"));
        Assert.IsFalse(actUpdate.Target.Attributes.ContainsKey("statecode"));
        Assert.AreEqual(0, service.ExecutedRequests.OfType<SetStateRequest>().Count());

        // 2. Idempotent activate when already Activated (status=false) -> no_changes, 0 additional writes
        var actNoOpRes = await worker.ExecuteAsync(actReq!, CancellationToken.None);
        Assert.IsFalse(actNoOpRes.IsError == true, Text(actNoOpRes));
        var actNoOpJson = Structured(actNoOpRes);
        Assert.AreEqual("no_changes", actNoOpJson["status"]!.GetValue<string>());
        Assert.IsFalse(actNoOpJson["templateStatusValue"]!.GetValue<bool>());
        Assert.AreEqual("Activated", actNoOpJson["templateStatusLabel"]!.GetValue<string>());
        Assert.IsTrue(actNoOpJson["contentUnchanged"]!.GetValue<bool>());
        Assert.AreEqual(1, service.WriteCount, "Idempotent activate must perform 0 writes.");

        // 3. Deactivate: Activated (false) -> Draft (true)
        var (deactReq, deactErr) = DocumentTemplateRequest.Parse("deactivate", templateId.ToString("D"), null, null, new JsonObject
        {
            ["scope"] = scope
        });
        Assert.IsNull(deactErr);
        var deactRes = await worker.ExecuteAsync(deactReq!, CancellationToken.None);
        Assert.IsFalse(deactRes.IsError == true, Text(deactRes));

        var deactJson = Structured(deactRes);
        Assert.AreEqual("deactivate", deactJson["action"]!.GetValue<string>());
        Assert.AreEqual("deactivated", deactJson["status"]!.GetValue<string>());
        Assert.IsTrue(deactJson["templateStatusValue"]!.GetValue<bool>());
        Assert.AreEqual("Draft", deactJson["templateStatusLabel"]!.GetValue<string>());
        Assert.AreEqual(expectedSha, deactJson["contentSha256Before"]!.GetValue<string>());
        Assert.AreEqual(expectedSha, deactJson["contentSha256After"]!.GetValue<string>());
        Assert.IsTrue(deactJson["contentUnchanged"]!.GetValue<bool>());

        Assert.AreEqual(2, service.WriteCount);
        var deactUpdate = service.ExecutedRequests.OfType<UpdateRequest>().Last();
        Assert.AreEqual(1, deactUpdate.Target.Attributes.Count);
        Assert.AreEqual(true, deactUpdate.Target["status"]);
        Assert.AreEqual(0, service.ExecutedRequests.OfType<SetStateRequest>().Count());

        // 4. Idempotent deactivate when already Draft (status=true) -> no_changes, 0 additional writes
        var deactNoOpRes = await worker.ExecuteAsync(deactReq!, CancellationToken.None);
        Assert.IsFalse(deactNoOpRes.IsError == true, Text(deactNoOpRes));
        Assert.AreEqual("no_changes", Structured(deactNoOpRes)["status"]!.GetValue<string>());
        Assert.AreEqual(2, service.WriteCount, "Idempotent deactivate must perform 0 writes.");
    }

    [TestMethod]
    public async Task L423_2_ActivateAndDeactivate_DryRun_PerformsZeroWrites()
    {
        var service = new Step5AFakeOrgService();
        var templateId = Guid.NewGuid();
        var rawContent = Encoding.UTF8.GetBytes("dryrun-word-content");

        service.SeedRecord(new Entity("documenttemplate", templateId)
        {
            ["name"] = "DryRun Word Template",
            ["documenttype"] = new OptionSetValue(2),
            ["associatedentitytypecode"] = "account",
            ["languagecode"] = 1033,
            ["status"] = true,
            ["content"] = Convert.ToBase64String(rawContent)
        });

        var dryWorker = NewWorker(service, dryRun: true);
        var (req, err) = DocumentTemplateRequest.Parse("activate", templateId.ToString("D"), null, null, new JsonObject
        {
            ["scope"] = "organization"
        });
        Assert.IsNull(err);

        var res = await dryWorker.ExecuteAsync(req!, CancellationToken.None);
        Assert.IsFalse(res.IsError == true, Text(res));
        StringAssert.StartsWith(Text(res), "[DryRun]");
        var json = Structured(res);
        Assert.IsTrue(json["dryRun"]!.GetValue<bool>());
        Assert.AreEqual("not_executed", json["status"]!.GetValue<string>());
        Assert.IsFalse(json["templateStatusValue"]!.GetValue<bool>());
        Assert.AreEqual("Activated", json["templateStatusLabel"]!.GetValue<string>());
        Assert.AreEqual(0, service.WriteCount);
    }

    // ── L423.3: Share / Unshare for personaldocumenttemplate (Grant / Modify / Revoke + Effective Access) ──

    [TestMethod]
    public async Task L423_3_PersonalTemplate_Grant_Modify_Replace_Unshare_ReadsDirectAndEffectiveAccess()
    {
        var service = new Step5AFakeOrgService();
        var ownerId = Guid.NewGuid();
        var templateId = Guid.NewGuid();
        var teamId = Guid.NewGuid();

        service.SeedRecord(new Entity("personaldocumenttemplate", templateId)
        {
            ["name"] = "T1 Personal Quote",
            ["documenttype"] = new OptionSetValue(2),
            ["associatedentitytypecode"] = "account",
            ["languagecode"] = 1033,
            ["status"] = false,
            ["ownerid"] = new EntityReference("systemuser", ownerId)
        });
        service.SeedRecord(new Entity("team", teamId)
        {
            ["name"] = "G1 Sales Team"
        });
        // Team G1 also has inherited ReadAccess via security role even without direct share.
        service.SetInheritedAccess(templateId, teamId, AccessRights.ReadAccess);

        var worker = NewWorker(service);

        // 1. GrantAccessRequest: scope=personal, template=T1, team=G1, rights=Read
        var (grantReq, grantErr) = DocumentTemplateRequest.Parse("share", templateId.ToString("D"), null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["team_id"] = teamId.ToString("D"),
            ["access_rights"] = new JsonArray("Read")
        });
        Assert.IsNull(grantErr);
        var grantRes = await worker.ExecuteAsync(grantReq!, CancellationToken.None);
        Assert.IsFalse(grantRes.IsError == true, Text(grantRes));
        var grantJson = Structured(grantRes);
        Assert.AreEqual("grant", grantJson["operation"]!.GetValue<string>());
        Assert.AreEqual("shared", grantJson["status"]!.GetValue<string>());
        Assert.AreEqual("ReadAccess", grantJson["directAccessRights"]!.GetValue<string>());
        Assert.AreEqual("ReadAccess", grantJson["effectiveAccessRights"]!.GetValue<string>());
        Assert.AreEqual("team", grantJson["principalType"]!.GetValue<string>());
        Assert.AreEqual("G1 Sales Team", grantJson["principalName"]!.GetValue<string>());
        Assert.AreEqual(1, service.WriteCount);
        Assert.IsInstanceOfType(service.ExecutedRequests.Last(r => r is GrantAccessRequest or ModifyAccessRequest or RevokeAccessRequest), typeof(GrantAccessRequest));

        // 2. Idempotent share with same Read mask -> no_changes, 0 additional writes
        var noOpShareRes = await worker.ExecuteAsync(grantReq!, CancellationToken.None);
        Assert.IsFalse(noOpShareRes.IsError == true, Text(noOpShareRes));
        Assert.AreEqual("no_changes", Structured(noOpShareRes)["status"]!.GetValue<string>());
        Assert.AreEqual("none", Structured(noOpShareRes)["operation"]!.GetValue<string>());
        Assert.AreEqual(1, service.WriteCount);

        // 3. ModifyAccessRequest (merge mode default): add Write -> ReadAccess | WriteAccess
        var (mergeReq, mergeErr) = DocumentTemplateRequest.Parse("share", templateId.ToString("D"), null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["team_id"] = teamId.ToString("D"),
            ["access_rights"] = new JsonArray("Write")
        });
        Assert.IsNull(mergeErr);
        var mergeRes = await worker.ExecuteAsync(mergeReq!, CancellationToken.None);
        Assert.IsFalse(mergeRes.IsError == true, Text(mergeRes));
        var mergeJson = Structured(mergeRes);
        Assert.AreEqual("modify", mergeJson["operation"]!.GetValue<string>());
        Assert.AreEqual("merge", mergeJson["mode"]!.GetValue<string>());
        Assert.AreEqual("updated", mergeJson["status"]!.GetValue<string>());
        StringAssert.Contains(mergeJson["directAccessRights"]!.GetValue<string>(), "ReadAccess");
        StringAssert.Contains(mergeJson["directAccessRights"]!.GetValue<string>(), "WriteAccess");
        StringAssert.Contains(mergeJson["effectiveAccessRights"]!.GetValue<string>(), "WriteAccess");
        Assert.AreEqual(2, service.WriteCount);
        Assert.IsInstanceOfType(service.ExecutedRequests.Last(r => r is GrantAccessRequest or ModifyAccessRequest or RevokeAccessRequest), typeof(ModifyAccessRequest));

        // 4. ModifyAccessRequest (replace=true): replace mask with Read only
        var (replaceReq, replaceErr) = DocumentTemplateRequest.Parse("share", templateId.ToString("D"), null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["team_id"] = teamId.ToString("D"),
            ["access_rights"] = new JsonArray("Read"),
            ["replace"] = true
        });
        Assert.IsNull(replaceErr);
        var replaceRes = await worker.ExecuteAsync(replaceReq!, CancellationToken.None);
        Assert.IsFalse(replaceRes.IsError == true, Text(replaceRes));
        var replaceJson = Structured(replaceRes);
        Assert.AreEqual("modify", replaceJson["operation"]!.GetValue<string>());
        Assert.AreEqual("replace", replaceJson["mode"]!.GetValue<string>());
        Assert.AreEqual("ReadAccess", replaceJson["directAccessRights"]!.GetValue<string>());
        Assert.AreEqual(3, service.WriteCount);

        // 5. RevokeAccessRequest (unshare): direct becomes None, effective still shows inherited ReadAccess via role/team
        var (unshareReq, unshareErr) = DocumentTemplateRequest.Parse("unshare", templateId.ToString("D"), null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["team_id"] = teamId.ToString("D")
        });
        Assert.IsNull(unshareErr);
        var unshareRes = await worker.ExecuteAsync(unshareReq!, CancellationToken.None);
        Assert.IsFalse(unshareRes.IsError == true, Text(unshareRes));
        var unshareJson = Structured(unshareRes);
        Assert.AreEqual("revoke", unshareJson["operation"]!.GetValue<string>());
        Assert.AreEqual("unshared", unshareJson["status"]!.GetValue<string>());
        Assert.AreEqual("None", unshareJson["directAccessRights"]!.GetValue<string>());
        Assert.AreEqual("ReadAccess", unshareJson["effectiveAccessRights"]!.GetValue<string>());
        StringAssert.Contains(unshareJson["effectiveAccessNote"]!.GetValue<string>(), "role");
        Assert.AreEqual(4, service.WriteCount);
        Assert.IsInstanceOfType(service.ExecutedRequests.Last(r => r is GrantAccessRequest or ModifyAccessRequest or RevokeAccessRequest), typeof(RevokeAccessRequest));
        Assert.IsTrue(service.ExecutedRequests.OfType<RetrievePrincipalAccessRequest>().Any());

        // 6. Idempotent unshare when no direct share remains -> no_changes, 0 additional writes
        var unshareNoOpRes = await worker.ExecuteAsync(unshareReq!, CancellationToken.None);
        Assert.IsFalse(unshareNoOpRes.IsError == true, Text(unshareNoOpRes));
        Assert.AreEqual("no_changes", Structured(unshareNoOpRes)["status"]!.GetValue<string>());
        Assert.AreEqual("None", Structured(unshareNoOpRes)["directAccessRights"]!.GetValue<string>());
        Assert.AreEqual("ReadAccess", Structured(unshareNoOpRes)["effectiveAccessRights"]!.GetValue<string>());
        Assert.AreEqual(4, service.WriteCount);
    }

    [TestMethod]
    public void L423_3_ShareAndUnshare_BlockedForOrganizationScope_AndInvalidPrincipals_ZeroWrites()
    {
        var templateId = Guid.NewGuid().ToString("D");
        var userId = Guid.NewGuid().ToString("D");
        var teamId = Guid.NewGuid().ToString("D");

        // Organization scope blocked on share
        var (orgShareReq, orgShareErr) = DocumentTemplateRequest.Parse("share", templateId, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["team_id"] = teamId,
            ["access_rights"] = new JsonArray("Read")
        });
        Assert.IsNull(orgShareReq);
        Assert.IsNotNull(orgShareErr);
        Assert.IsTrue(orgShareErr!.IsError == true);
        Assert.AreEqual("organization_template_share_not_supported", Structured(orgShareErr)["details"]!["code"]!.GetValue<string>());

        // Organization scope blocked on unshare
        var (orgUnshareReq, orgUnshareErr) = DocumentTemplateRequest.Parse("unshare", templateId, null, null, new JsonObject
        {
            ["scope"] = "organization",
            ["user_id"] = userId
        });
        Assert.IsNull(orgUnshareReq);
        Assert.IsNotNull(orgUnshareErr);
        Assert.IsTrue(orgUnshareErr!.IsError == true);
        Assert.AreEqual("organization_template_share_not_supported", Structured(orgUnshareErr)["details"]!["code"]!.GetValue<string>());

        // Both user_id and team_id rejected
        var (_, bothErr) = DocumentTemplateRequest.Parse("share", templateId, null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["user_id"] = userId,
            ["team_id"] = teamId
        });
        Assert.IsNotNull(bothErr);
        Assert.AreEqual("invalid_principal", Structured(bothErr!)["details"]!["code"]!.GetValue<string>());

        // Neither user_id nor team_id rejected
        var (_, neitherErr) = DocumentTemplateRequest.Parse("unshare", templateId, null, null, new JsonObject
        {
            ["scope"] = "personal"
        });
        Assert.IsNotNull(neitherErr);
        Assert.AreEqual("invalid_principal", Structured(neitherErr!)["details"]!["code"]!.GetValue<string>());

        // Invalid access right rejected
        var (_, badRightErr) = DocumentTemplateRequest.Parse("share", templateId, null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["user_id"] = userId,
            ["access_rights"] = new JsonArray("SuperAdmin")
        });
        Assert.IsNotNull(badRightErr);
        Assert.AreEqual("invalid_access_right", Structured(badRightErr!)["details"]!["code"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task L423_3_ShareAndUnshare_DryRun_AndOwnerRecipient_PerformZeroWrites()
    {
        var service = new Step5AFakeOrgService();
        var ownerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var templateId = Guid.NewGuid();

        service.SeedRecord(new Entity("personaldocumenttemplate", templateId)
        {
            ["name"] = "T2 Personal Excel",
            ["documenttype"] = new OptionSetValue(1),
            ["associatedentitytypecode"] = "account",
            ["languagecode"] = 1033,
            ["status"] = false,
            ["ownerid"] = new EntityReference("systemuser", ownerId)
        });
        service.SeedRecord(new Entity("systemuser", ownerId) { ["fullname"] = "Owner User" });
        service.SeedRecord(new Entity("systemuser", userId) { ["fullname"] = "Colleague User" });

        // DryRun share (default access_rights = ["Read"]) -> 0 writes
        var dryWorker = NewWorker(service, dryRun: true);
        var (shareReq, shareErr) = DocumentTemplateRequest.Parse("share", templateId.ToString("D"), null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["user_id"] = userId.ToString("D")
        });
        Assert.IsNull(shareErr);
        var dryRes = await dryWorker.ExecuteAsync(shareReq!, CancellationToken.None);
        Assert.IsFalse(dryRes.IsError == true, Text(dryRes));
        StringAssert.StartsWith(Text(dryRes), "[DryRun]");
        var dryJson = Structured(dryRes);
        Assert.IsTrue(dryJson["dryRun"]!.GetValue<bool>());
        Assert.AreEqual("grant", dryJson["operation"]!.GetValue<string>());
        Assert.AreEqual("ReadAccess", dryJson["requestedAccessRights"]!.GetValue<string>());
        Assert.AreEqual("not_executed", dryJson["status"]!.GetValue<string>());
        Assert.AreEqual(0, service.WriteCount);

        // Sharing with the template owner is rejected with 0 writes
        var liveWorker = NewWorker(service, dryRun: false);
        var (ownerReq, ownerErr) = DocumentTemplateRequest.Parse("share", templateId.ToString("D"), null, null, new JsonObject
        {
            ["scope"] = "personal",
            ["user_id"] = ownerId.ToString("D"),
            ["access_rights"] = new JsonArray("Read")
        });
        Assert.IsNull(ownerErr);
        var ownerRes = await liveWorker.ExecuteAsync(ownerReq!, CancellationToken.None);
        Assert.IsTrue(ownerRes.IsError == true);
        Assert.AreEqual("recipient_is_owner", Structured(ownerRes)["details"]!["code"]!.GetValue<string>());
        Assert.AreEqual(0, service.WriteCount);
    }

    // ── Fake IOrganizationServiceAsync2 supporting UpdateRequest & Sharing SDK messages ──

    private sealed class Step5AFakeOrgService : IOrganizationServiceAsync2
    {
        private readonly Dictionary<(string LogicalName, Guid Id), Entity> _records = new();
        private readonly Dictionary<(Guid TargetId, string PrincipalLogicalName, Guid PrincipalId), AccessRights> _directShares = new();
        private readonly Dictionary<(Guid TargetId, Guid PrincipalId), AccessRights> _inheritedAccess = new();

        public List<OrganizationRequest> ExecutedRequests { get; } = new();
        public int WriteCount { get; private set; }

        public void SeedRecord(Entity entity)
        {
            if (entity.Id == Guid.Empty) entity.Id = Guid.NewGuid();
            _records[(entity.LogicalName.ToLowerInvariant(), entity.Id)] = entity;
        }

        public void SetInheritedAccess(Guid targetId, Guid principalId, AccessRights rights)
        {
            _inheritedAccess[(targetId, principalId)] = rights;
        }

        public Guid Create(Entity entity) => throw new NotSupportedException();
        public Task<Guid> CreateAsync(Entity entity) => Task.FromResult(Create(entity));
        public Task<Guid> CreateAsync(Entity entity, CancellationToken cancellationToken) => Task.FromResult(Create(entity));
        public Task<Entity> CreateAndReturnAsync(Entity entity, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            if (!_records.TryGetValue((entityName.ToLowerInvariant(), id), out var e))
                throw new InvalidOperationException($"Record '{entityName}' ({id:D}) not found.");
            var clone = new Entity(e.LogicalName, e.Id);
            foreach (var kvp in e.Attributes)
            {
                if (columnSet.AllColumns || columnSet.Columns.Contains(kvp.Key))
                    clone[kvp.Key] = kvp.Value;
            }
            return clone;
        }

        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet) => Task.FromResult(Retrieve(entityName, id, columnSet));
        public Task<Entity> RetrieveAsync(string entityName, Guid id, ColumnSet columnSet, CancellationToken cancellationToken) => Task.FromResult(Retrieve(entityName, id, columnSet));

        public void Update(Entity entity)
        {
            WriteCount++;
            var key = (entity.LogicalName.ToLowerInvariant(), entity.Id);
            if (!_records.TryGetValue(key, out var existing))
                throw new InvalidOperationException($"Record '{entity.LogicalName}' ({entity.Id:D}) not found.");
            foreach (var kvp in entity.Attributes)
                existing[kvp.Key] = kvp.Value;
            existing["versionnumber"] = 1000L + WriteCount;
            existing["modifiedon"] = DateTime.UtcNow;
        }

        public Task UpdateAsync(Entity entity) { Update(entity); return Task.CompletedTask; }
        public Task UpdateAsync(Entity entity, CancellationToken cancellationToken) { Update(entity); return Task.CompletedTask; }

        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        public Task DeleteAsync(string entityName, Guid id) => throw new NotSupportedException();
        public Task DeleteAsync(string entityName, Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            ExecutedRequests.Add(request);

            if (request is UpdateRequest ur)
            {
                Update(ur.Target);
                return new UpdateResponse();
            }

            if (request is RetrieveSharedPrincipalsAndAccessRequest sharedReq)
            {
                var targetId = sharedReq.Target.Id;
                var list = _directShares
                    .Where(kvp => kvp.Key.TargetId == targetId && kvp.Value != AccessRights.None)
                    .Select(kvp => new PrincipalAccess
                    {
                        Principal = new EntityReference(kvp.Key.PrincipalLogicalName, kvp.Key.PrincipalId),
                        AccessMask = kvp.Value
                    })
                    .ToArray();
                var resp = new RetrieveSharedPrincipalsAndAccessResponse();
                resp.Results["PrincipalAccesses"] = list;
                return resp;
            }

            if (request is RetrievePrincipalAccessRequest effReq)
            {
                var direct = _directShares.TryGetValue((effReq.Target.Id, effReq.Principal.LogicalName.ToLowerInvariant(), effReq.Principal.Id), out var d)
                    ? d
                    : AccessRights.None;
                var inherited = _inheritedAccess.TryGetValue((effReq.Target.Id, effReq.Principal.Id), out var inh)
                    ? inh
                    : AccessRights.None;
                var resp = new RetrievePrincipalAccessResponse();
                resp.Results["AccessRights"] = direct | inherited;
                return resp;
            }

            if (request is GrantAccessRequest grantReq)
            {
                WriteCount++;
                var key = (grantReq.Target.Id, grantReq.PrincipalAccess.Principal.LogicalName.ToLowerInvariant(), grantReq.PrincipalAccess.Principal.Id);
                _directShares[key] = grantReq.PrincipalAccess.AccessMask;
                return new GrantAccessResponse();
            }

            if (request is ModifyAccessRequest modReq)
            {
                WriteCount++;
                var key = (modReq.Target.Id, modReq.PrincipalAccess.Principal.LogicalName.ToLowerInvariant(), modReq.PrincipalAccess.Principal.Id);
                _directShares[key] = modReq.PrincipalAccess.AccessMask;
                return new ModifyAccessResponse();
            }

            if (request is RevokeAccessRequest revReq)
            {
                WriteCount++;
                var key = (revReq.Target.Id, revReq.Revokee.LogicalName.ToLowerInvariant(), revReq.Revokee.Id);
                _directShares.Remove(key);
                return new RevokeAccessResponse();
            }

            throw new NotSupportedException($"Request '{request.RequestName}' not supported in Step5AFakeOrgService.");
        }

        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request) => Task.FromResult(Execute(request));
        public Task<OrganizationResponse> ExecuteAsync(OrganizationRequest request, CancellationToken cancellationToken) => Task.FromResult(Execute(request));

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is QueryExpression qe)
            {
                var list = _records.Values
                    .Where(e => string.Equals(e.LogicalName, qe.EntityName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var cond in qe.Criteria.Conditions)
                {
                    if (cond.Operator == ConditionOperator.Equal && cond.Values.Count > 0)
                    {
                        var val = cond.Values[0];
                        list = list.Where(e =>
                            (cond.AttributeName is "systemuserid" or "teamid" && e.Id.Equals(val)) ||
                            (e.Contains(cond.AttributeName) && Equals(e[cond.AttributeName], val)))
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
