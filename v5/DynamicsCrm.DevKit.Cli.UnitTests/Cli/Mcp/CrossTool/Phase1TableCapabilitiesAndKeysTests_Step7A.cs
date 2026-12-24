#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
[DoNotParallelize]
public sealed class Phase1TableCapabilitiesAndKeysTests_Step7A
{
    private string _workspaceDir = "";

    [TestInitialize]
    public void Init()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        ManageEntityKeyTool.WaitScalePercent = 0;
        _workspaceDir = Path.Combine(Path.GetTempPath(), $"devkit_keys_step7a_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspaceDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        ManageEntityKeyTool.ResetWaitScalePercent();
        try { if (Directory.Exists(_workspaceDir)) Directory.Delete(_workspaceDir, true); } catch { }
    }

    [TestMethod]
    public async Task Create_WithEnabledNon1033Lcid_UsesVerifiedLcid()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        var createdId = Guid.NewGuid();
        var entityMeta = BuildEntityMetadata();

        fake.OnExecute = req =>
        {
            executed.Add(req);
            return req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                RetrieveProvisionedLanguagesRequest => new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033, 1066 } } },
                CreateEntityKeyRequest => new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = createdId } },
                _ => new OrganizationResponse()
            };
        };

        var result = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake),
            action: "create",
            entityName: "ctr_contract",
            keyName: "ctr_code_vn_key",
            solutionName: null,
            payload: McpPayload.From(new JsonObject
            {
                ["display_name"] = "Khóa mã hợp đồng",
                ["key_attributes"] = new JsonArray("ctr_code"),
                ["lcid"] = 1066
            }),
            cancellationToken: CancellationToken.None);

        Assert.IsFalse(result.IsError == true);
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual("created", sc.GetProperty("status").GetString());
        Assert.AreEqual(1066, sc.GetProperty("lcid").GetInt32());
        Assert.AreEqual(createdId, sc.GetProperty("entityKeyId").GetGuid());

        var createReq = executed.OfType<CreateEntityKeyRequest>().Single();
        var createdLabel = createReq.EntityKey.DisplayName.UserLocalizedLabel
            ?? createReq.EntityKey.DisplayName.LocalizedLabels.Single();
        Assert.AreEqual(1066, createdLabel.LanguageCode);
        Assert.AreEqual("Khóa mã hợp đồng", createdLabel.Label);
    }

    [TestMethod]
    public async Task Create_WithUnprovisionedOrInvalidLcid_BlocksWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        var entityMeta = BuildEntityMetadata();

        fake.OnExecute = req =>
        {
            executed.Add(req);
            return req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                RetrieveProvisionedLanguagesRequest => new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033, 1066 } } },
                _ => new OrganizationResponse()
            };
        };

        var unprovisioned = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake),
            action: "create",
            entityName: "ctr_contract",
            keyName: "ctr_jp_key",
            solutionName: null,
            payload: McpPayload.From(new JsonObject
            {
                ["display_name"] = "Japanese Key",
                ["key_attributes"] = new JsonArray("ctr_code"),
                ["lcid"] = 1041
            }),
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(unprovisioned.IsError == true);
        StringAssert.Contains(unprovisioned.StructuredContent!.Value.GetProperty("error").GetString(), "1041");
        Assert.AreEqual(0, executed.OfType<CreateEntityKeyRequest>().Count());

        var nonPositive = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake),
            action: "create",
            entityName: "ctr_contract",
            keyName: "ctr_zero_key",
            solutionName: null,
            payload: McpPayload.From(new JsonObject
            {
                ["display_name"] = "Zero Key",
                ["key_attributes"] = new JsonArray("ctr_code"),
                ["lcid"] = 0
            }),
            cancellationToken: CancellationToken.None);

        Assert.IsTrue(nonPositive.IsError == true);
        Assert.AreEqual(0, executed.OfType<CreateEntityKeyRequest>().Count());
    }

    [TestMethod]
    public async Task Create_OmittedLcid_UsesProvisionedDefaultOrFallsBackTo1033()
    {
        // Case 1: Org provisioned languages returns [1066] -> uses 1066
        using (var fake = new FakeSdkClient())
        {
            var executed = new List<OrganizationRequest>();
            var entityMeta = BuildEntityMetadata();
            fake.OnExecute = req =>
            {
                executed.Add(req);
                return req switch
                {
                    RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                    RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                    RetrieveProvisionedLanguagesRequest => new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1066 } } },
                    CreateEntityKeyRequest => new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = Guid.NewGuid() } },
                    _ => new OrganizationResponse()
                };
            };

            var res = await ManageEntityKeyTool.RunAsync(
                CreateBundle(fake), "create", "ctr_contract", "ctr_default_vn_key", null,
                McpPayload.From(new JsonObject
                {
                    ["display_name"] = "Default VN Key",
                    ["key_attributes"] = new JsonArray("ctr_code")
                }),
                CancellationToken.None);

            Assert.IsFalse(res.IsError == true);
            Assert.AreEqual(1066, res.StructuredContent!.Value.GetProperty("lcid").GetInt32());
            var defaultReq = executed.OfType<CreateEntityKeyRequest>().Single();
            var defaultLabel = defaultReq.EntityKey.DisplayName.UserLocalizedLabel
                ?? defaultReq.EntityKey.DisplayName.LocalizedLabels.Single();
            Assert.AreEqual(1066, defaultLabel.LanguageCode);
        }

        // Case 2: RetrieveProvisionedLanguagesRequest unsupported -> falls back to 1033
        using (var fake = new FakeSdkClient())
        {
            var executed = new List<OrganizationRequest>();
            var entityMeta = BuildEntityMetadata();
            fake.OnExecute = req =>
            {
                executed.Add(req);
                return req switch
                {
                    RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                    RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                    RetrieveProvisionedLanguagesRequest => throw new NotSupportedException("Not implemented in fake"),
                    CreateEntityKeyRequest => new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = Guid.NewGuid() } },
                    _ => new OrganizationResponse()
                };
            };

            var res = await ManageEntityKeyTool.RunAsync(
                CreateBundle(fake), "create", "ctr_contract", "ctr_fallback_key", null,
                McpPayload.From(new JsonObject
                {
                    ["display_name"] = "Fallback Key",
                    ["key_attributes"] = new JsonArray("ctr_code")
                }),
                CancellationToken.None);

            Assert.IsFalse(res.IsError == true);
            Assert.AreEqual(1033, res.StructuredContent!.Value.GetProperty("lcid").GetInt32());
            var fallbackReq = executed.OfType<CreateEntityKeyRequest>().Single();
            var fallbackLabel = fallbackReq.EntityKey.DisplayName.UserLocalizedLabel
                ?? fallbackReq.EntityKey.DisplayName.LocalizedLabels.Single();
            Assert.AreEqual(1033, fallbackLabel.LanguageCode);
        }
    }

    [TestMethod]
    public async Task DeleteAndUndo_PreservesMultilingualBackupLabelsUnchanged()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        var multilingualLabel = new Label();
        multilingualLabel.LocalizedLabels.Add(new LocalizedLabel("Contract Code Key", 1033));
        multilingualLabel.LocalizedLabels.Add(new LocalizedLabel("Khóa mã hợp đồng", 1066));
        multilingualLabel.UserLocalizedLabel = new LocalizedLabel("Khóa mã hợp đồng", 1066);

        var existingKey = new EntityKeyMetadata
        {
            MetadataId = Guid.NewGuid(),
            LogicalName = "ctr_multi_key",
            SchemaName = "ctr_Multi_Key",
            DisplayName = multilingualLabel,
            KeyAttributes = ["ctr_code"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
            .SetValue(existingKey, EntityKeyIndexStatus.Active);

        var entityMeta = BuildEntityMetadata(existingKey);

        fake.OnExecute = req =>
        {
            executed.Add(req);
            return req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
                RetrieveProvisionedLanguagesRequest => new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033, 1066 } } },
                CreateEntityKeyRequest => new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = Guid.NewGuid() } },
                _ => new OrganizationResponse()
            };
        };

        var bundle = CreateBundle(fake, bypassElicitation: true);
        var delRes = await ManageEntityKeyTool.RunAsync(
            bundle, "delete", "ctr_contract", "ctr_multi_key", null,
            McpPayload.From(null), CancellationToken.None,
            resolveWorkspace: () => Task.FromResult(_workspaceDir));

        Assert.IsFalse(delRes.IsError == true);
        var backupPath = delRes.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath));

        var undoRes = await ManageEntityKeyTool.RunAsync(
            bundle, "undo", "ctr_contract", null, null,
            McpPayload.From(new JsonObject { ["backup_path"] = backupPath }),
            CancellationToken.None,
            resolveWorkspace: () => Task.FromResult(_workspaceDir));

        Assert.IsFalse(undoRes.IsError == true);
        Assert.AreEqual("undone", undoRes.StructuredContent!.Value.GetProperty("status").GetString());

        var restoredReq = executed.OfType<CreateEntityKeyRequest>().Single();
        var restoredLabels = restoredReq.EntityKey.DisplayName.LocalizedLabels
            .ToDictionary(l => l.LanguageCode, l => l.Label);
        Assert.AreEqual(2, restoredLabels.Count);
        Assert.AreEqual("Contract Code Key", restoredLabels[1033]);
        Assert.AreEqual("Khóa mã hợp đồng", restoredLabels[1066]);
        Assert.AreEqual(1066, restoredReq.EntityKey.DisplayName.UserLocalizedLabel.LanguageCode);
        Assert.AreEqual("Khóa mã hợp đồng", restoredReq.EntityKey.DisplayName.UserLocalizedLabel.Label);

        // Undo with unprovisioned explicit lcid must fail with 0 additional writes
        var badUndo = await ManageEntityKeyTool.RunAsync(
            bundle, "undo", "ctr_contract", null, null,
            McpPayload.From(new JsonObject { ["backup_path"] = backupPath, ["lcid"] = 1041 }),
            CancellationToken.None,
            resolveWorkspace: () => Task.FromResult(_workspaceDir));
        Assert.IsTrue(badUndo.IsError == true);
        Assert.AreEqual(1, executed.OfType<CreateEntityKeyRequest>().Count());
    }

    [TestMethod]
    public async Task Undo_LegacyBackupWithoutLocalizedLabels_UsesVerifiedProvisionedLanguage()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        var entityMeta = BuildEntityMetadata();

        fake.OnExecute = req =>
        {
            executed.Add(req);
            return req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                RetrieveProvisionedLanguagesRequest => new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1066 } } },
                CreateEntityKeyRequest => new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = Guid.NewGuid() } },
                _ => new OrganizationResponse()
            };
        };

        var bundle = CreateBundle(fake, bypassElicitation: true);
        var legacyBackupPath = DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpUndoPipeline.SaveEnvelopeBackup(
            _workspaceDir,
            "default",
            DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete.McpUndoPipeline.ResolveHost(bundle.OrgService, bundle.EnvironmentHost),
            tool: "manage_schema",
            resource: "key",
            action: "delete",
            objectId: Guid.NewGuid(),
            objectName: "ctr_legacy_key",
            undoSupported: true,
            suffixWithExt: "delete.key.json",
            data: new
            {
                entityName = "ctr_contract",
                logicalName = "ctr_legacy_key",
                schemaName = "ctr_Legacy_Key",
                displayName = "Khóa cũ",
                keyAttributes = new[] { "ctr_code" }
            },
            "ctr_contract");

        var undoRes = await ManageEntityKeyTool.RunAsync(
            bundle, "undo", "ctr_contract", null, null,
            McpPayload.From(new JsonObject { ["backup_path"] = legacyBackupPath }),
            CancellationToken.None,
            resolveWorkspace: () => Task.FromResult(_workspaceDir));

        Assert.IsFalse(undoRes.IsError == true);
        Assert.AreEqual(1066, undoRes.StructuredContent!.Value.GetProperty("lcid").GetInt32());
        var restoredReq = executed.OfType<CreateEntityKeyRequest>().Single();
        var restoredLabel = restoredReq.EntityKey.DisplayName.UserLocalizedLabel
            ?? restoredReq.EntityKey.DisplayName.LocalizedLabels.Single();
        Assert.AreEqual(1066, restoredLabel.LanguageCode);
        Assert.AreEqual("Khóa cũ", restoredLabel.Label);
    }

    [TestMethod]
    public async Task Create_WaitForIndex_PendingToActiveAfterTwoPolls_ReturnsActiveAndOriginalIdWithoutRecreating()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        var createdId = Guid.NewGuid();
        var entityMeta = BuildEntityMetadata();
        var pollCount = 0;

        fake.OnExecute = req =>
        {
            executed.Add(req);
            if (req is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } };
            if (req is RetrieveEntityRequest)
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } };
            if (req is RetrieveProvisionedLanguagesRequest)
                return new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033 } } };
            if (req is CreateEntityKeyRequest)
                return new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = createdId } };
            if (req is RetrieveEntityKeyRequest r)
            {
                Assert.AreEqual(createdId, r.MetadataId);
                pollCount++;
                var status = pollCount < 2 ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active;
                var key = BuildKeyMetadata(createdId, "ctr_wait_key", status);
                return new RetrieveEntityKeyResponse { Results = { ["EntityKeyMetadata"] = key } };
            }
            return new OrganizationResponse();
        };

        var result = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake), "create", "ctr_contract", "ctr_wait_key", null,
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "Wait Key",
                ["key_attributes"] = new JsonArray("ctr_code"),
                ["wait_for_index"] = true,
                ["timeout_seconds"] = 10,
                ["poll_interval_ms"] = 2000
            }),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true);
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual("created", sc.GetProperty("status").GetString());
        Assert.AreEqual("Active", sc.GetProperty("indexStatus").GetString());
        Assert.IsFalse(sc.GetProperty("timedOut").GetBoolean());
        Assert.IsFalse(sc.GetProperty("cancelled").GetBoolean());
        Assert.AreEqual(2, sc.GetProperty("polls").GetInt32());
        Assert.AreEqual(createdId, sc.GetProperty("entityKeyId").GetGuid());
        Assert.AreEqual(createdId, sc.GetProperty("metadataId").GetGuid());
        Assert.AreEqual(1, executed.OfType<CreateEntityKeyRequest>().Count());
        Assert.AreEqual(2, executed.OfType<RetrieveEntityKeyRequest>().Count());
    }

    [TestMethod]
    public async Task Create_WaitForIndex_FailedStatus_ReturnsIndexingErrorAndAsyncJobId()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        var createdId = Guid.NewGuid();
        var asyncJobId = Guid.NewGuid();
        var entityMeta = BuildEntityMetadata();

        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "asyncoperation" && id == asyncJobId)
                return new Entity("asyncoperation", asyncJobId)
                {
                    ["friendlymessage"] = "Duplicate values found in column ctr_code."
                };
            return new Entity(entityName, id);
        };

        fake.OnExecute = req =>
        {
            executed.Add(req);
            return req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                RetrieveProvisionedLanguagesRequest => new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033 } } },
                CreateEntityKeyRequest => new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = createdId } },
                RetrieveEntityKeyRequest => new RetrieveEntityKeyResponse
                {
                    Results = { ["EntityKeyMetadata"] = BuildKeyMetadata(createdId, "ctr_fail_key", EntityKeyIndexStatus.Failed, asyncJobId) }
                },
                _ => new OrganizationResponse()
            };
        };

        var result = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake), "create", "ctr_contract", "ctr_fail_key", null,
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "Fail Key",
                ["key_attributes"] = new JsonArray("ctr_code"),
                ["wait_for_index"] = true,
                ["timeout_seconds"] = 10
            }),
            CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual("index_failed", sc.GetProperty("status").GetString());
        Assert.AreEqual("Failed", sc.GetProperty("indexStatus").GetString());
        Assert.IsFalse(sc.GetProperty("timedOut").GetBoolean());
        Assert.AreEqual(createdId, sc.GetProperty("metadataId").GetGuid());
        Assert.AreEqual(asyncJobId, sc.GetProperty("asyncJobId").GetGuid());
        Assert.AreEqual("Duplicate values found in column ctr_code.", sc.GetProperty("indexingError").GetString());
        Assert.AreEqual(1, executed.OfType<CreateEntityKeyRequest>().Count());
    }

    [TestMethod]
    public async Task Create_WaitForIndex_TimeoutWhilePending_ReturnsTimedOutTrueAndDoesNotRecreateKey()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        var createdId = Guid.NewGuid();
        var entityMeta = BuildEntityMetadata();

        fake.OnExecute = req =>
        {
            executed.Add(req);
            return req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                RetrieveProvisionedLanguagesRequest => new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033 } } },
                CreateEntityKeyRequest => new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = createdId } },
                RetrieveEntityKeyRequest => new RetrieveEntityKeyResponse
                {
                    Results = { ["EntityKeyMetadata"] = BuildKeyMetadata(createdId, "ctr_timeout_key", EntityKeyIndexStatus.Pending) }
                },
                _ => new OrganizationResponse()
            };
        };

        var result = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake), "create", "ctr_contract", "ctr_timeout_key", null,
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "Timeout Key",
                ["key_attributes"] = new JsonArray("ctr_code"),
                ["wait_for_index"] = true,
                ["timeout_seconds"] = 6,
                ["poll_interval_ms"] = 2000
            }),
            CancellationToken.None);

        Assert.IsFalse(result.IsError == true);
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual("timed_out", sc.GetProperty("status").GetString());
        Assert.AreEqual("Pending", sc.GetProperty("indexStatus").GetString());
        Assert.IsTrue(sc.GetProperty("timedOut").GetBoolean());
        Assert.IsFalse(sc.GetProperty("cancelled").GetBoolean());
        Assert.AreEqual(3, sc.GetProperty("polls").GetInt32());
        Assert.AreEqual(createdId, sc.GetProperty("entityKeyId").GetGuid());
        Assert.AreEqual(createdId, sc.GetProperty("metadataId").GetGuid());
        Assert.AreEqual(1, executed.OfType<CreateEntityKeyRequest>().Count());
        Assert.AreEqual(3, executed.OfType<RetrieveEntityKeyRequest>().Count());
    }

    [TestMethod]
    public async Task Create_WaitForIndex_CancelledDuringPolling_StopsCleanlyWithoutRecreating()
    {
        using var fake = new FakeSdkClient();
        using var cts = new CancellationTokenSource();
        var executed = new List<OrganizationRequest>();
        var createdId = Guid.NewGuid();
        var entityMeta = BuildEntityMetadata();

        fake.OnExecute = req =>
        {
            executed.Add(req);
            if (req is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } };
            if (req is RetrieveEntityRequest)
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } };
            if (req is RetrieveProvisionedLanguagesRequest)
                return new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033 } } };
            if (req is CreateEntityKeyRequest)
                return new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = createdId } };
            if (req is RetrieveEntityKeyRequest)
            {
                cts.Cancel();
                return new RetrieveEntityKeyResponse
                {
                    Results = { ["EntityKeyMetadata"] = BuildKeyMetadata(createdId, "ctr_cancel_key", EntityKeyIndexStatus.InProgress) }
                };
            }
            return new OrganizationResponse();
        };

        var result = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake), "create", "ctr_contract", "ctr_cancel_key", null,
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "Cancel Key",
                ["key_attributes"] = new JsonArray("ctr_code"),
                ["wait_for_index"] = true,
                ["timeout_seconds"] = 20,
                ["poll_interval_ms"] = 2000
            }),
            cts.Token);

        Assert.IsFalse(result.IsError == true);
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual("wait_cancelled", sc.GetProperty("status").GetString());
        Assert.IsTrue(sc.GetProperty("cancelled").GetBoolean());
        Assert.IsFalse(sc.GetProperty("timedOut").GetBoolean());
        Assert.AreEqual(1, sc.GetProperty("polls").GetInt32());
        Assert.AreEqual(createdId, sc.GetProperty("entityKeyId").GetGuid());
        StringAssert.Contains(sc.GetProperty("hint").GetString(), "detail");
        Assert.AreEqual(1, executed.OfType<CreateEntityKeyRequest>().Count());
        Assert.AreEqual(1, executed.OfType<RetrieveEntityKeyRequest>().Count());
    }

    [TestMethod]
    public async Task Reactivate_WithWaitForIndex_PendingToActive_AndDryRunZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();
        var keyId = Guid.NewGuid();
        var entityMeta = BuildEntityMetadata();
        var pollCount = 0;

        fake.OnExecute = req =>
        {
            executed.Add(req);
            if (req is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } };
            if (req is RetrieveEntityRequest)
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } };
            if (req is RetrieveProvisionedLanguagesRequest)
                return new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033, 1066 } } };
            if (req is ReactivateEntityKeyRequest)
                return new ReactivateEntityKeyResponse();
            if (req is RetrieveEntityKeyRequest)
            {
                pollCount++;
                var status = pollCount == 1 ? EntityKeyIndexStatus.Pending : EntityKeyIndexStatus.Active;
                return new RetrieveEntityKeyResponse
                {
                    Results = { ["EntityKeyMetadata"] = BuildKeyMetadata(keyId, "ctr_react_key", status) }
                };
            }
            return new OrganizationResponse();
        };

        // Dry-run create with lcid & wait_for_index: 0 writes, 0 polls
        var dryCreate = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake, dryRun: true), "create", "ctr_contract", "ctr_dry_key", null,
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "Dry Key",
                ["key_attributes"] = new JsonArray("ctr_code"),
                ["lcid"] = 1066,
                ["wait_for_index"] = true,
                ["timeout_seconds"] = 30
            }),
            CancellationToken.None);
        Assert.IsFalse(dryCreate.IsError == true);
        Assert.AreEqual("not_executed", dryCreate.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, executed.OfType<CreateEntityKeyRequest>().Count());
        Assert.AreEqual(0, executed.OfType<RetrieveEntityKeyRequest>().Count());

        // Dry-run reactivate with wait_for_index: 0 writes, 0 polls
        var dryReact = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake, dryRun: true), "reactivate", "ctr_contract", "ctr_react_key", null,
            McpPayload.From(new JsonObject
            {
                ["wait_for_index"] = true,
                ["timeout_seconds"] = 30
            }),
            CancellationToken.None);
        Assert.IsFalse(dryReact.IsError == true);
        Assert.AreEqual("not_executed", dryReact.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, executed.OfType<ReactivateEntityKeyRequest>().Count());
        Assert.AreEqual(0, executed.OfType<RetrieveEntityKeyRequest>().Count());

        // Invalid timeout_seconds rejected with 0 writes
        var badTimeout = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake), "reactivate", "ctr_contract", "ctr_react_key", null,
            McpPayload.From(new JsonObject
            {
                ["wait_for_index"] = true,
                ["timeout_seconds"] = 601
            }),
            CancellationToken.None);
        Assert.IsTrue(badTimeout.IsError == true);
        Assert.AreEqual(0, executed.OfType<ReactivateEntityKeyRequest>().Count());

        // Live reactivate with wait_for_index: Pending -> Active in 2 polls
        var liveReact = await ManageEntityKeyTool.RunAsync(
            CreateBundle(fake), "reactivate", "ctr_contract", "ctr_react_key", null,
            McpPayload.From(new JsonObject
            {
                ["wait_for_index"] = true,
                ["timeout_seconds"] = 10,
                ["poll_interval_ms"] = 2000
            }),
            CancellationToken.None);
        Assert.IsFalse(liveReact.IsError == true);
        var sc = liveReact.StructuredContent!.Value;
        Assert.AreEqual("reactivated", sc.GetProperty("status").GetString());
        Assert.AreEqual("Active", sc.GetProperty("indexStatus").GetString());
        Assert.IsFalse(sc.GetProperty("timedOut").GetBoolean());
        Assert.AreEqual(2, sc.GetProperty("polls").GetInt32());
        Assert.AreEqual(keyId, sc.GetProperty("metadataId").GetGuid());
        Assert.AreEqual(1, executed.OfType<ReactivateEntityKeyRequest>().Count());
        Assert.AreEqual(2, executed.OfType<RetrieveEntityKeyRequest>().Count());
    }

    private static EntityMetadata BuildEntityMetadata(params EntityKeyMetadata[] keys)
    {
        var entityMeta = new EntityMetadata
        {
            LogicalName = "ctr_contract",
            MetadataId = Guid.NewGuid()
        };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!
            .SetValue(entityMeta, keys);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!
            .SetValue(entityMeta, new AttributeMetadata[]
            {
                new StringAttributeMetadata { LogicalName = "ctr_code" },
                new IntegerAttributeMetadata { LogicalName = "ctr_year" }
            });
        return entityMeta;
    }

    private static EntityKeyMetadata BuildKeyMetadata(Guid id, string logicalName, EntityKeyIndexStatus status, Guid? asyncJobId = null)
    {
        var key = new EntityKeyMetadata
        {
            MetadataId = id,
            LogicalName = logicalName,
            SchemaName = logicalName,
            KeyAttributes = ["ctr_code"]
        };
        typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.EntityKeyIndexStatus))!
            .SetValue(key, status);
        if (asyncJobId.HasValue)
        {
            typeof(EntityKeyMetadata).GetProperty(nameof(EntityKeyMetadata.AsyncJob))!
                .SetValue(key, new EntityReference("asyncoperation", asyncJobId.Value));
        }
        return key;
    }

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false, bool bypassElicitation = false) =>
        new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null, dispose: null, bypassElicitation: bypassElicitation);

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://wu02-test.example.invalid");
        public string ConnectedOrgFriendlyName => "WU02 Test";
        public string ConnectedOrgUniqueName => "wu02test";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}
