#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

/// <summary>
/// DEVKIT-AUDIT-001 (L508.1, L508.2, L515.1, L515.2) unit tests covering
/// <see cref="AuditConfigurationOperations"/> and <see cref="GetAuditHistoryTool"/>.
/// </summary>
[TestClass]
public sealed class AuditExpansionOperationsTests
{
    private sealed class AuditOrgStore
    {
        public Guid OrgId { get; } = Guid.NewGuid();
        public bool IsAdmin { get; set; } = true;
        public Entity Org { get; }
        public List<Entity> Updated { get; } = [];
        public List<OrganizationRequest> Executed { get; } = [];
        public Func<OrganizationRequest, OrganizationResponse?>? OnExecuteOverride { get; set; }

        public AuditOrgStore(
            bool isAuditEnabled = true,
            bool isUserAccessAuditEnabled = false,
            bool isReadAuditEnabled = false,
            int? retentionDays = 90)
        {
            Org = new Entity("organization", OrgId)
            {
                ["organizationid"] = OrgId,
                ["name"] = "Contoso",
                ["isauditenabled"] = isAuditEnabled,
                ["isuseraccessauditenabled"] = isUserAccessAuditEnabled,
                ["isreadauditenabled"] = isReadAuditEnabled
            };
            if (retentionDays.HasValue)
                Org["auditretentionperiodv2"] = retentionDays.Value;
        }

        public void Wire(FakeSdkClient fake)
        {
            fake.OnExecute = req =>
            {
                Executed.Add(req);
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                if (OnExecuteOverride != null)
                {
                    var custom = OnExecuteOverride(req);
                    if (custom != null) return custom;
                }
                if (req is RetrieveAllEntitiesRequest)
                {
                    var account = new EntityMetadata
                    {
                        LogicalName = "account",
                        SchemaName = "Account",
                        IsAuditEnabled = new BooleanManagedProperty(true)
                    };
                    return new RetrieveAllEntitiesResponse
                    {
                        Results = { ["EntityMetadata"] = new[] { account } }
                    };
                }
                return new OrganizationResponse();
            };

            fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                {
                    return IsAdmin
                        ? new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }])
                        : new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "Basic User" }]);
                }

                if (query is QueryExpression qe && qe.EntityName == "organization")
                {
                    return new EntityCollection([CloneEntity(Org)]);
                }

                return new EntityCollection();
            };

            fake.OnUpdate = entity =>
            {
                Updated.Add(CloneEntity(entity));
                if (entity.LogicalName == "organization" && entity.Id == OrgId)
                {
                    foreach (var kv in entity.Attributes)
                        Org[kv.Key] = kv.Value;
                }
            };
        }

        private static Entity CloneEntity(Entity src)
        {
            var copy = new Entity(src.LogicalName, src.Id);
            foreach (var kv in src.Attributes)
                copy[kv.Key] = kv.Value;
            return copy;
        }
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = true)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    private static McpPayload Payload(JsonObject? obj) => McpPayload.From(obj);

    private static JsonElement Struct(CallToolResult r) =>
        JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> DeclineHandler() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> CancelHandler() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "cancel" });

    private static FaultException<OrganizationServiceFault> MakeFault(int errorCode, string message) =>
        new(new OrganizationServiceFault { ErrorCode = errorCode, Message = message }, new FaultReason(message));

    // ════════════════════════════════════════════════════════════════════════
    // L508.1: set_retention
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task SetRetention_ValidValues_UpdatesOnlyRetentionAndNeverPurges()
    {
        using var fake = new FakeSdkClient();
        var store = new AuditOrgStore(retentionDays: 90);
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        // Shorten 90 -> 30: emits shortening warning, never calls DeleteAuditDataRequest
        var r30 = await AuditConfigurationOperations.RunAsync(
            bundle, "set_retention", null, null,
            Payload(new JsonObject { ["retention_days"] = 30 }), null, CancellationToken.None);
        Assert.AreNotEqual(true, r30.IsError, Text(r30));
        var j30 = Struct(r30);
        Assert.AreEqual("updated", j30.GetProperty("status").GetString());
        Assert.AreEqual(30, j30.GetProperty("retentionDays").GetInt32());
        Assert.AreEqual("days", j30.GetProperty("unit").GetString());
        Assert.IsTrue(j30.GetProperty("isShortening").GetBoolean());
        Assert.IsFalse(string.IsNullOrWhiteSpace(j30.GetProperty("warning").GetString()));
        Assert.IsFalse(j30.GetProperty("purgeTriggered").GetBoolean());

        Assert.AreEqual(1, store.Updated.Count);
        Assert.AreEqual(1, store.Updated[0].Attributes.Count);
        Assert.AreEqual(30, store.Updated[0]["auditretentionperiodv2"]);
        Assert.IsFalse(store.Executed.Any(r => r is DeleteAuditDataRequest));

        // Max boundary: 365000 (not shortening)
        var rMax = await AuditConfigurationOperations.RunAsync(
            bundle, "set_retention", null, null,
            Payload(new JsonObject { ["retention_days"] = 365000 }), null, CancellationToken.None);
        Assert.AreNotEqual(true, rMax.IsError, Text(rMax));
        var jMax = Struct(rMax);
        Assert.AreEqual("updated", jMax.GetProperty("status").GetString());
        Assert.AreEqual(365000, jMax.GetProperty("retentionDays").GetInt32());
        Assert.IsFalse(jMax.GetProperty("isShortening").GetBoolean());

        // Retain forever: -1 (not shortening)
        var rForever = await AuditConfigurationOperations.RunAsync(
            bundle, "set_retention", null, null,
            Payload(new JsonObject { ["retention_days"] = -1 }), null, CancellationToken.None);
        Assert.AreNotEqual(true, rForever.IsError, Text(rForever));
        var jForever = Struct(rForever);
        Assert.AreEqual("updated", jForever.GetProperty("status").GetString());
        Assert.AreEqual(-1, jForever.GetProperty("retentionDays").GetInt32());
        Assert.IsFalse(jForever.GetProperty("isShortening").GetBoolean());

        // Shortening from forever (-1) to finite (180) triggers warning
        var rFromForever = await AuditConfigurationOperations.RunAsync(
            bundle, "set_retention", null, null,
            Payload(new JsonObject { ["retention_days"] = 180 }), null, CancellationToken.None);
        Assert.AreNotEqual(true, rFromForever.IsError, Text(rFromForever));
        Assert.IsTrue(Struct(rFromForever).GetProperty("isShortening").GetBoolean());

        Assert.IsFalse(store.Executed.Any(r => r is DeleteAuditDataRequest));
    }

    [TestMethod]
    public async Task SetRetention_InvalidValues_RejectedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var store = new AuditOrgStore(retentionDays: 90);
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        JsonObject?[] invalidPayloads =
        [
            null,
            new JsonObject(),
            new JsonObject { ["retention_days"] = 0 },
            new JsonObject { ["retention_days"] = -2 },
            new JsonObject { ["retention_days"] = 365001 },
            new JsonObject { ["retention_days"] = "30" },
            new JsonObject { ["retention_days"] = 30.5 }
        ];

        foreach (var invalid in invalidPayloads)
        {
            var res = await AuditConfigurationOperations.RunAsync(
                bundle, "set_retention", null, null, Payload(invalid), null, CancellationToken.None);
            Assert.AreEqual(true, res.IsError, $"Expected error for payload {invalid?.ToJsonString() ?? "null"}");
        }

        Assert.AreEqual(0, store.Updated.Count);
        Assert.IsFalse(store.Executed.Any(r => r is DeleteAuditDataRequest));
    }

    [TestMethod]
    public async Task SetRetention_DryRun_Cancel_And_NoPermission_ProduceZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var store = new AuditOrgStore(retentionDays: 90);
        store.Wire(fake);

        // Dry-run
        var dry = await AuditConfigurationOperations.RunAsync(
            MakeBundle(fake, dryRun: true), "set_retention", null, null,
            Payload(new JsonObject { ["retention_days"] = 30 }), null, CancellationToken.None);
        Assert.AreNotEqual(true, dry.IsError, Text(dry));
        Assert.AreEqual("not_executed", Struct(dry).GetProperty("status").GetString());
        Assert.IsTrue(Struct(dry).GetProperty("isShortening").GetBoolean());
        Assert.AreEqual(0, store.Updated.Count);

        // Cancelled confirmation
        var cancelled = await AuditConfigurationOperations.RunAsync(
            MakeBundle(fake, dryRun: false, bypass: false), "set_retention", null, null,
            Payload(new JsonObject { ["retention_days"] = 30 }), CancelHandler(), CancellationToken.None);
        Assert.AreNotEqual("updated", Struct(cancelled).TryGetProperty("status", out var st) ? st.GetString() : null);
        Assert.AreEqual(0, store.Updated.Count);

        // Non-admin blocked
        store.IsAdmin = false;
        var denied = await AuditConfigurationOperations.RunAsync(
            MakeBundle(fake), "set_retention", null, null,
            Payload(new JsonObject { ["retention_days"] = 30 }), null, CancellationToken.None);
        Assert.AreEqual(true, denied.IsError);
        Assert.AreEqual(0, store.Updated.Count);
    }

    // ════════════════════════════════════════════════════════════════════════
    // L508.1: list_partitions
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task ListPartitions_Populated_Empty_Unsupported_And_PermissionDenied()
    {
        // (a) Populated
        using (var fake = new FakeSdkClient())
        {
            var store = new AuditOrgStore();
            var collection = new AuditPartitionDetailCollection
            {
                new AuditPartitionDetail
                {
                    PartitionNumber = 1,
                    StartDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    EndDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
                    Size = 1048576
                },
                new AuditPartitionDetail
                {
                    PartitionNumber = 2,
                    StartDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
                    EndDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                    Size = 2097152
                }
            };
            store.OnExecuteOverride = req => req is RetrieveAuditPartitionListRequest
                ? new RetrieveAuditPartitionListResponse { Results = { ["AuditPartitionDetailCollection"] = collection } }
                : null;
            store.Wire(fake);

            var res = await AuditConfigurationOperations.RunAsync(
                MakeBundle(fake), "list_partitions", null, null, Payload(null), null, CancellationToken.None);
            Assert.AreNotEqual(true, res.IsError, Text(res));
            var json = Struct(res);
            Assert.AreEqual("ok", json.GetProperty("status").GetString());
            Assert.IsTrue(json.GetProperty("supported").GetBoolean());
            Assert.AreEqual(2, json.GetProperty("partitionCount").GetInt32());
            Assert.AreEqual(1, json.GetProperty("partitions")[0].GetProperty("partitionNumber").GetInt32());
            Assert.AreEqual(1048576, json.GetProperty("partitions")[0].GetProperty("sizeBytes").GetInt64());
        }

        // (b) Empty
        using (var fake = new FakeSdkClient())
        {
            var store = new AuditOrgStore();
            store.OnExecuteOverride = req => req is RetrieveAuditPartitionListRequest
                ? new RetrieveAuditPartitionListResponse { Results = { ["AuditPartitionDetailCollection"] = new AuditPartitionDetailCollection() } }
                : null;
            store.Wire(fake);

            var res = await AuditConfigurationOperations.RunAsync(
                MakeBundle(fake), "list_partitions", null, null, Payload(null), null, CancellationToken.None);
            Assert.AreNotEqual(true, res.IsError, Text(res));
            var json = Struct(res);
            Assert.AreEqual("empty", json.GetProperty("status").GetString());
            Assert.IsTrue(json.GetProperty("supported").GetBoolean());
            Assert.AreEqual(0, json.GetProperty("partitionCount").GetInt32());
            Assert.AreEqual(0, json.GetProperty("partitions").GetArrayLength());
        }

        // (c) Unsupported
        using (var fake = new FakeSdkClient())
        {
            var store = new AuditOrgStore();
            store.OnExecuteOverride = req => req is RetrieveAuditPartitionListRequest
                ? throw MakeFault(-2147220715, "RetrieveAuditPartitionList is not supported on this database edition.")
                : null;
            store.Wire(fake);

            var res = await AuditConfigurationOperations.RunAsync(
                MakeBundle(fake), "list_partitions", null, null, Payload(null), null, CancellationToken.None);
            Assert.AreEqual(true, res.IsError);
            var json = Struct(res);
            Assert.AreEqual("unsupported", json.GetProperty("status").GetString());
            Assert.IsFalse(json.GetProperty("supported").GetBoolean());
        }

        // (d) Permission denied
        using (var fake = new FakeSdkClient())
        {
            var store = new AuditOrgStore();
            store.OnExecuteOverride = req => req is RetrieveAuditPartitionListRequest
                ? throw MakeFault(-2147220960, "Principal user is missing prvReadAuditPartitions privilege.")
                : null;
            store.Wire(fake);

            var res = await AuditConfigurationOperations.RunAsync(
                MakeBundle(fake), "list_partitions", null, null, Payload(null), null, CancellationToken.None);
            Assert.AreEqual(true, res.IsError);
            var json = Struct(res);
            Assert.AreEqual("permission_denied", json.GetProperty("status").GetString());
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // L508.2: isreadauditenabled independent of isuseraccessauditenabled
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public async Task SetOrg_ReadAuditOnly_PatchesSingleAttributeAndPreservesUserAccessFlag()
    {
        using var fake = new FakeSdkClient();
        // Spec mock example: isuseraccessauditenabled=true, isreadauditenabled=false
        var store = new AuditOrgStore(isAuditEnabled: true, isUserAccessAuditEnabled: true, isReadAuditEnabled: false);
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        // Status reads all three flags
        var statusRes = await AuditConfigurationOperations.RunAsync(
            bundle, "status", null, null, Payload(null), null, CancellationToken.None);
        Assert.AreNotEqual(true, statusRes.IsError, Text(statusRes));
        var orgStatus = Struct(statusRes).GetProperty("organization");
        Assert.IsTrue(orgStatus.GetProperty("isAuditEnabled").GetBoolean());
        Assert.IsTrue(orgStatus.GetProperty("isUserAccessAuditEnabled").GetBoolean());
        Assert.IsFalse(orgStatus.GetProperty("isReadAuditEnabled").GetBoolean());

        // Update ONLY is_read_audit_enabled = true
        var updateRes = await AuditConfigurationOperations.RunAsync(
            bundle, "set_org", null, null,
            Payload(new JsonObject { ["is_read_audit_enabled"] = true }), null, CancellationToken.None);
        Assert.AreNotEqual(true, updateRes.IsError, Text(updateRes));

        // Verify diff contains ONLY isreadauditenabled
        Assert.AreEqual(1, store.Updated.Count);
        var patched = store.Updated[0];
        Assert.AreEqual(1, patched.Attributes.Count);
        Assert.IsTrue(patched.Contains("isreadauditenabled"));
        Assert.AreEqual(true, patched["isreadauditenabled"]);
        Assert.IsFalse(patched.Contains("isuseraccessauditenabled"));
        Assert.IsFalse(patched.Contains("isauditenabled"));

        // Verify re-read returns all 3 flags with isUserAccessAuditEnabled preserved as true
        var json = Struct(updateRes);
        Assert.AreEqual("updated", json.GetProperty("status").GetString());
        Assert.IsTrue(json.GetProperty("isAuditEnabled").GetBoolean());
        Assert.IsTrue(json.GetProperty("isUserAccessAuditEnabled").GetBoolean());
        Assert.IsTrue(json.GetProperty("isReadAuditEnabled").GetBoolean());
        StringAssert.Contains(json.GetProperty("note").GetString(), "licensing");
    }

    [TestMethod]
    public async Task SetOrg_DisableReadAudit_DryRun_Decline_And_NoPermission_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var store = new AuditOrgStore(isAuditEnabled: true, isUserAccessAuditEnabled: true, isReadAuditEnabled: true);
        store.Wire(fake);

        // Dry-run
        var dry = await AuditConfigurationOperations.RunAsync(
            MakeBundle(fake, dryRun: true), "set_org", null, null,
            Payload(new JsonObject { ["is_read_audit_enabled"] = false }), null, CancellationToken.None);
        Assert.AreNotEqual(true, dry.IsError, Text(dry));
        Assert.AreEqual("not_executed", Struct(dry).GetProperty("status").GetString());
        Assert.IsTrue(Struct(dry).GetProperty("requiresConfirmation").GetBoolean());
        Assert.AreEqual(0, store.Updated.Count);

        // Declined confirmation
        var declined = await AuditConfigurationOperations.RunAsync(
            MakeBundle(fake, dryRun: false, bypass: false), "set_org", null, null,
            Payload(new JsonObject { ["is_read_audit_enabled"] = false }), DeclineHandler(), CancellationToken.None);
        Assert.AreNotEqual("updated", Struct(declined).TryGetProperty("status", out var st) ? st.GetString() : null);
        Assert.AreEqual(0, store.Updated.Count);

        // Non-admin blocked
        store.IsAdmin = false;
        var denied = await AuditConfigurationOperations.RunAsync(
            MakeBundle(fake), "set_org", null, null,
            Payload(new JsonObject { ["is_read_audit_enabled"] = false }), null, CancellationToken.None);
        Assert.AreEqual(true, denied.IsError);
        Assert.AreEqual(0, store.Updated.Count);
    }

    // ════════════════════════════════════════════════════════════════════════
    // L515.1: Extended filters, unknown Action(n), and permission fault
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void BrowseAudit_SupportsUserAccess_Login_Share_Unshare_And_NumericFilters()
    {
        var capturedFetchXml = new List<string>();
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            if (query is FetchExpression fe)
                capturedFetchXml.Add(fe.Query);

            var id1 = Guid.NewGuid();
            var id2 = Guid.NewGuid();
            return new EntityCollection([
                new Entity("audit", id1)
                {
                    ["auditid"] = id1,
                    ["createdon"] = DateTime.UtcNow,
                    ["action"] = new OptionSetValue(64),
                    ["operation"] = new OptionSetValue(4),
                    ["userid"] = new EntityReference("systemuser", Guid.NewGuid()) { Name = "Alice" }
                },
                new Entity("audit", id2)
                {
                    ["auditid"] = id2,
                    ["createdon"] = DateTime.UtcNow,
                    ["action"] = new OptionSetValue(777),
                    ["operation"] = new OptionSetValue(2),
                    ["userid"] = new EntityReference("systemuser", Guid.NewGuid()) { Name = "Bob" }
                }
            ]);
        };

        var tool = new GetAuditHistoryTool(fake.Client);

        // user_access -> action in (64, 65)
        var rUserAccess = tool.get_audit_history(operation: "user_access");
        Assert.AreNotEqual(true, rUserAccess.IsError, Text(rUserAccess));
        StringAssert.Contains(capturedFetchXml.Last(), "operator='in'");
        StringAssert.Contains(capturedFetchXml.Last(), "<value>64</value>");
        StringAssert.Contains(capturedFetchXml.Last(), "<value>65</value>");
        var entries = Struct(rUserAccess).GetProperty("entries");
        Assert.AreEqual("User Access via Web", entries[0].GetProperty("action").GetString());
        Assert.AreEqual("Action(777)", entries[1].GetProperty("action").GetString());
        Assert.IsFalse(string.IsNullOrWhiteSpace(entries[0].GetProperty("auditId").GetString()));

        // login -> action in (64, 65)
        var rLogin = tool.get_audit_history(operation: "login");
        Assert.AreNotEqual(true, rLogin.IsError, Text(rLogin));
        StringAssert.Contains(capturedFetchXml.Last(), "<value>64</value>");
        StringAssert.Contains(capturedFetchXml.Last(), "<value>65</value>");

        // share -> action in (14, 48)
        var rShare = tool.get_audit_history(operation: "share");
        Assert.AreNotEqual(true, rShare.IsError, Text(rShare));
        StringAssert.Contains(capturedFetchXml.Last(), "<value>14</value>");
        StringAssert.Contains(capturedFetchXml.Last(), "<value>48</value>");

        // unshare -> action eq 49
        var rUnshare = tool.get_audit_history(operation: "unshare");
        Assert.AreNotEqual(true, rUnshare.IsError, Text(rUnshare));
        StringAssert.Contains(capturedFetchXml.Last(), "attribute='action' operator='eq' value='49'");

        // numeric code filter -> action eq 777
        var rNumeric = tool.get_audit_history(operation: "777");
        Assert.AreNotEqual(true, rNumeric.IsError, Text(rNumeric));
        StringAssert.Contains(capturedFetchXml.Last(), "attribute='action' operator='eq' value='777'");
    }

    [TestMethod]
    public void BrowseAudit_PermissionFault_ReturnsErrorInsteadOfEmptyList()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ =>
            throw MakeFault(-2147220960, "Principal user is missing prvReadAuditSummary privilege.");

        var tool = new GetAuditHistoryTool(fake.Client);
        var res = tool.get_audit_history(operation: "login");

        Assert.AreEqual(true, res.IsError);
        StringAssert.Contains(Text(res), "Permission denied");
    }

    // ════════════════════════════════════════════════════════════════════════
    // L515.2: get_audit_detail (RetrieveAuditDetailsRequest)
    // ════════════════════════════════════════════════════════════════════════

    [TestMethod]
    public void GetAuditDetail_SeparatesBeforeAfter_AndRedactsSensitiveFields()
    {
        var auditId = Guid.NewGuid();
        var recordId = Guid.NewGuid();
        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is RetrieveAuditDetailsRequest detailReq && detailReq.AuditId == auditId)
            {
                var oldEntity = new Entity("account", recordId)
                {
                    ["name"] = "Old Name",
                    ["new_clientsecret"] = "old-super-secret-value",
                    ["description"] = "Header Bearer eyJhbGciOiJIUzI1NiJ9.abc.def"
                };
                var newEntity = new Entity("account", recordId)
                {
                    ["name"] = "New Name",
                    ["new_clientsecret"] = "new-super-secret-value",
                    ["description"] = "Conn Password=MySecret123;User=sa"
                };
                var auditRecord = new Entity("audit", auditId)
                {
                    ["auditid"] = auditId,
                    ["createdon"] = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc),
                    ["action"] = new OptionSetValue(2),
                    ["operation"] = new OptionSetValue(2),
                    ["objecttypecode"] = "account",
                    ["objectid"] = new EntityReference("account", recordId) { Name = "New Name" },
                    ["userid"] = new EntityReference("systemuser", Guid.NewGuid()) { Name = "Alice" }
                };
                var detail = new AttributeAuditDetail
                {
                    AuditRecord = auditRecord,
                    OldValue = oldEntity,
                    NewValue = newEntity
                };
                return new RetrieveAuditDetailsResponse { Results = { ["AuditDetail"] = detail } };
            }
            return new OrganizationResponse();
        };

        var tool = new GetAuditHistoryTool(fake.Client);
        var res = tool.get_audit_detail(auditId.ToString("D"));
        Assert.AreNotEqual(true, res.IsError, Text(res));

        var json = Struct(res);
        Assert.AreEqual("audit_detail", json.GetProperty("mode").GetString());
        Assert.AreEqual(auditId.ToString("D"), json.GetProperty("auditId").GetString());
        Assert.AreEqual("Update", json.GetProperty("action").GetString());

        var before = json.GetProperty("before");
        var after = json.GetProperty("after");
        Assert.AreEqual("Old Name", before.GetProperty("name").GetString());
        Assert.AreEqual("New Name", after.GetProperty("name").GetString());
        Assert.AreEqual("[REDACTED]", before.GetProperty("new_clientsecret").GetString());
        Assert.AreEqual("[REDACTED]", after.GetProperty("new_clientsecret").GetString());
        StringAssert.Contains(before.GetProperty("description").GetString(), "Bearer [REDACTED]");
        StringAssert.Contains(after.GetProperty("description").GetString(), "Password=[REDACTED]");

        var rawJson = res.StructuredContent!.Value.GetRawText();
        Assert.IsFalse(rawJson.Contains("old-super-secret-value", StringComparison.Ordinal));
        Assert.IsFalse(rawJson.Contains("new-super-secret-value", StringComparison.Ordinal));
        Assert.IsFalse(rawJson.Contains("MySecret123", StringComparison.Ordinal));

        var redacted = json.GetProperty("redactedFields").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.Contains(redacted, "new_clientsecret");
        CollectionAssert.Contains(redacted, "description");
    }

    [TestMethod]
    public void GetAuditDetail_InvalidOrMissingAuditId_ReturnsError()
    {
        var missingId = Guid.NewGuid();
        using var fake = new FakeSdkClient();
        fake.OnExecute = req =>
        {
            if (req is RetrieveAuditDetailsRequest)
                throw MakeFault(-2147220969, $"audit With Id = {missingId:D} Does Not Exist");
            return new OrganizationResponse();
        };

        var tool = new GetAuditHistoryTool(fake.Client);

        Assert.AreEqual(true, tool.get_audit_detail("").IsError);
        Assert.AreEqual(true, tool.get_audit_detail("not-a-guid").IsError);
        Assert.AreEqual(true, tool.get_audit_detail(Guid.Empty.ToString("D")).IsError);

        var notFound = tool.get_audit_detail(missingId.ToString("D"));
        Assert.AreEqual(true, notFound.IsError);
        StringAssert.Contains(Text(notFound), "was not found");
    }
}
