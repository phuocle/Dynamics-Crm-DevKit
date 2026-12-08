#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp;

[TestClass]
[DoNotParallelize]
public sealed class McpDeleteStage2BTests
{
    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypassElicitation = false, string env = "dev")
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://stage2b-test.crm.dynamics.com"));
        return new ConnectionBundle(env, fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypassElicitation);
    }

    private static McpProgressReporter CreateReporter(List<ProgressNotificationParams> sink, string token) =>
        new((payload, _) => { sink.Add(payload); return Task.CompletedTask; }, new ProgressToken(token), minIntervalMs: 0);

    private static void SetProperty<T>(object target, string propertyName, T value)
    {
        var prop = target.GetType().GetProperty(propertyName)
            ?? throw new InvalidOperationException($"Property '{propertyName}' not found on {target.GetType().Name}.");
        prop.SetValue(target, value);
    }

    private static EntityMetadata BuildEntityMetadata(string logicalName, string tableType = "Standard", bool optimisticConcurrency = true)
    {
        var meta = new EntityMetadata { LogicalName = logicalName, SchemaName = logicalName };
        SetProperty(meta, nameof(EntityMetadata.PrimaryIdAttribute), logicalName + "id");
        SetProperty(meta, nameof(EntityMetadata.PrimaryNameAttribute), "name");
        SetProperty(meta, nameof(EntityMetadata.TableType), tableType);
        SetProperty(meta, nameof(EntityMetadata.IsOptimisticConcurrencyEnabled), optimisticConcurrency);
        SetProperty(meta, nameof(EntityMetadata.Attributes), new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "partitionid" },
            new StringAttributeMetadata { LogicalName = "name" }
        });
        SetProperty(meta, nameof(EntityMetadata.OneToManyRelationships), Array.Empty<OneToManyRelationshipMetadata>());
        return meta;
    }

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptConfirm(
        string boolField, string? textField = null, string? textValue = null) =>
        (_, _) =>
        {
            var dict = new Dictionary<string, JsonElement>
            {
                [boolField] = JsonDocument.Parse("true").RootElement.Clone()
            };
            if (!string.IsNullOrEmpty(textField) && textValue != null)
                dict[textField] = JsonDocument.Parse(JsonSerializer.Serialize(textValue)).RootElement.Clone();
            return Task.FromResult(new ElicitResult { Action = "accept", Content = dict });
        };

    private static void WireSysAdmin(FakeSdkClient fake, bool isAdmin)
    {
        var userId = Guid.NewGuid();
        var prevExecute = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
            {
                var resp = new WhoAmIResponse();
                resp.Results["UserId"] = userId;
                return resp;
            }
            return prevExecute?.Invoke(req) ?? new OrganizationResponse();
        };

        var prevQuery = fake.OnRetrieveMultiple;
        fake.OnRetrieveMultiple = query =>
        {
            if ((query is QueryExpression qe && qe.EntityName == "role")
                || (query is FetchExpression fe && fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase)))
            {
                var roles = new EntityCollection();
                if (isAdmin)
                    roles.Entities.Add(new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" });
                return roles;
            }
            return prevQuery?.Invoke(query) ?? new EntityCollection();
        };
    }

    // -----------------------------------------------------------------------
    // 2B.1a: Single-record Elastic Table delete with partition_id
    // -----------------------------------------------------------------------
    [TestMethod]
    public async Task RecordDelete_ElasticTable_PartitionId_PassedToRetrieveAndDelete_AndRejectsStandardTable()
    {
        var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();
        string? retrievedPartition = null;
        string? deletedPartition = null;
        var tableType = "Standard";

        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var resp = new RetrieveAllEntitiesResponse();
                resp.Results["EntityMetadata"] = new[] { BuildEntityMetadata("new_sensorlog", tableType, optimisticConcurrency: false) };
                return resp;
            }
            if (req is RetrieveEntityRequest re)
            {
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = BuildEntityMetadata(re.LogicalName, tableType, optimisticConcurrency: false);
                return resp;
            }
            if (req is RetrieveRequest rr)
            {
                retrievedPartition = rr.Parameters.TryGetValue("partitionId", out var p) ? p?.ToString() : null;
                var resp = new RetrieveResponse();
                resp.Results["Entity"] = new Entity(rr.Target.LogicalName, rr.Target.Id) { ["name"] = "Sensor #1" };
                return resp;
            }
            if (req is DeleteRequest dr)
            {
                deletedPartition = dr.Parameters.TryGetValue("partitionId", out var p) ? p?.ToString() : null;
                return new DeleteResponse();
            }
            return new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);
        var tool = new ManageRecordTool(fake.Client, bundle.Options, bundle.Context)
        {
            EnvironmentLabel = "dev",
            AskUser = AcceptConfirm("confirmDeleteRecord")
        };

        // Standard table rejects partition_id
        var standardReject = await tool.manage_record_async("delete", "new_sensorlog", recordId.ToString("D"), partition_id: "region-us");
        Assert.IsTrue(standardReject.IsError, "Standard table must reject partition_id");
        Assert.IsTrue(Text(standardReject).Contains("only supported for Elastic tables", StringComparison.OrdinalIgnoreCase));

        // Elastic table passes partitionId to both RetrieveRequest and DeleteRequest
        tableType = "Elastic";
        var ok = await tool.manage_record_async("delete", "new_sensorlog", recordId.ToString("D"), partition_id: "region-us");
        Assert.IsFalse(ok.IsError ?? false, $"Expected success, got: {Text(ok)}");
        Assert.AreEqual("region-us", retrievedPartition);
        Assert.AreEqual("region-us", deletedPartition);
        Assert.IsTrue(Text(ok).Contains("region-us", StringComparison.Ordinal));
    }

    // -----------------------------------------------------------------------
    // 2B.1b: Bulk Elastic Table delete uses DeleteMultiple + KeyAttributes["partitionid"]
    // -----------------------------------------------------------------------
    [TestMethod]
    public async Task BulkDelete_ElasticTable_UsesDeleteMultipleWithPartitionKey_WithoutRowVersion()
    {
        var fake = new FakeSdkClient();
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        OrganizationRequest? capturedDeleteMultiple = null;

        fake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest re)
            {
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = BuildEntityMetadata(re.LogicalName, tableType: "Elastic", optimisticConcurrency: false);
                return resp;
            }
            if (string.Equals(req.RequestName, "DeleteMultiple", StringComparison.Ordinal))
            {
                capturedDeleteMultiple = req;
                return new OrganizationResponse();
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = query =>
        {
            var ec = new EntityCollection();
            ec.Entities.Add(new Entity("new_telemetry", id1) { ["name"] = "Row 1", ["partitionid"] = "part-a" });
            ec.Entities.Add(new Entity("new_telemetry", id2) { ["name"] = "Row 2", ["partitionid"] = "part-a" });
            return ec;
        };

        var bundle = MakeBundle(fake);
        var idsJson = JsonDocument.Parse(JsonSerializer.Serialize(new[] { id1.ToString("D"), id2.ToString("D") })).RootElement;
        var previewFalse = JsonDocument.Parse("false").RootElement;
        var partitionJson = JsonDocument.Parse("\"part-a\"").RootElement;

        var res = await BulkRecordDelete.RunAsync(
            bundle, "new_telemetry", idsJson, null, previewFalse,
            AcceptConfirm("confirmDelete"),
            CancellationToken.None,
            partitionId: partitionJson);

        Assert.IsFalse(res.IsError ?? false, $"Expected Elastic bulk delete success, got: {Text(res)}");
        Assert.IsNotNull(capturedDeleteMultiple, "DeleteMultiple request must be executed for Elastic table");
        var targets = capturedDeleteMultiple.Parameters["Targets"] as EntityReferenceCollection;
        Assert.IsNotNull(targets);
        Assert.AreEqual(2, targets.Count);
        Assert.AreEqual("part-a", targets[0].KeyAttributes["partitionid"]);
        Assert.AreEqual("part-a", targets[1].KeyAttributes["partitionid"]);
    }

    // -----------------------------------------------------------------------
    // 2B.3: Empty Recycle Bin (EmptyRecycleBin + RoleGate + Strict 2FA)
    // -----------------------------------------------------------------------
    [TestMethod]
    public async Task DeletedEmpty_ChecksRecycleBinOn_RoleGate_Strict2FA_AndExecutesEmptyRecycleBin()
    {
        var fake = new FakeSdkClient();
        var binEnabled = false;
        var emptyCalled = false;

        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "recyclebinconfig")
            {
                var ec = new EntityCollection();
                var isOrgQuery = qe.Criteria.Conditions.Any(c => c.AttributeName == "name" && c.Operator == ConditionOperator.Equal);
                if (isOrgQuery)
                {
                    ec.Entities.Add(new Entity("recyclebinconfig", Guid.NewGuid())
                    {
                        ["name"] = "organization",
                        ["statecode"] = new OptionSetValue(binEnabled ? 0 : 1),
                        ["isreadyforrecyclebin"] = binEnabled
                    });
                }
                else
                {
                    ec.Entities.Add(new Entity("recyclebinconfig", Guid.NewGuid()));
                    ec.Entities.Add(new Entity("recyclebinconfig", Guid.NewGuid()));
                }
                return ec;
            }
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
            {
                emptyCalled = true;
                return new OrganizationResponse();
            }
            return new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);
        var tool = new ManageDeletedRecordsTool(fake.Client, bundle.Options, bundle.Context, null)
        {
            EnvironmentLabel = "dev"
        };

        // 1) Recycle Bin OFF -> fast-fail
        var offRes = await tool.manage_deleted_records_async(action: "empty");
        Assert.IsTrue(offRes.IsError, "Should fail when Recycle Bin is OFF");
        Assert.IsTrue(Text(offRes).Contains("OFF", StringComparison.OrdinalIgnoreCase));

        // 2) Turn ON, but caller is NOT SysAdmin -> RoleGate fail
        binEnabled = true;
        WireSysAdmin(fake, isAdmin: false);
        var noAdmin = await tool.manage_deleted_records_async(action: "empty");
        Assert.IsTrue(noAdmin.IsError, "Should fail without System Administrator role");
        Assert.IsTrue(Text(noAdmin).Contains("System Administrator", StringComparison.OrdinalIgnoreCase));

        // 3) SysAdmin + wrong 2FA phrase -> confirmation_text_mismatch
        WireSysAdmin(fake, isAdmin: true);
        // Re-attach EmptyRecycleBin capture after WireSysAdmin
        var prevExec = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (string.Equals(req.RequestName, "EmptyRecycleBin", StringComparison.Ordinal))
            {
                emptyCalled = true;
                return new OrganizationResponse();
            }
            return prevExec?.Invoke(req) ?? new OrganizationResponse();
        };
        tool.AskUser = AcceptConfirm("confirmEmptyRecycleBin", "confirmPhrase", "WRONG");
        var mismatch = await tool.manage_deleted_records_async(action: "empty");
        Assert.IsFalse(emptyCalled);
        Assert.IsTrue(Text(mismatch).Contains("mismatch", StringComparison.OrdinalIgnoreCase) || Text(mismatch).Contains("EMPTY_RECYCLE_BIN", StringComparison.Ordinal));

        // 4) SysAdmin + exact 2FA 'EMPTY_RECYCLE_BIN' -> executes EmptyRecycleBin + emits progress
        var progress = new List<ProgressNotificationParams>();
        tool.AskUser = AcceptConfirm("confirmEmptyRecycleBin", "confirmPhrase", "EMPTY_RECYCLE_BIN");
        using (McpProgressContext.Begin(CreateReporter(progress, "empty-bin")))
        {
            var ok = await tool.manage_deleted_records_async(action: "empty");
            Assert.IsFalse(ok.IsError ?? false, $"Expected success, got: {Text(ok)}");
        }
        Assert.IsTrue(emptyCalled, "EmptyRecycleBin request must be executed");
        Assert.IsTrue(progress.Count >= 2, "Expected progress notifications");
    }

    // -----------------------------------------------------------------------
    // 2B.4a: Audit delete_record_history (DeleteRecordChangeHistoryRequest)
    // -----------------------------------------------------------------------
    [TestMethod]
    public async Task AuditDeleteRecordHistory_RequiresSysAdminAnd2FA_AndExecutesDeleteRecordChangeHistory()
    {
        var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();
        DeleteRecordChangeHistoryRequest? captured = null;

        WireSysAdmin(fake, isAdmin: true);
        var prevExec = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var resp = new RetrieveAllEntitiesResponse();
                resp.Results["EntityMetadata"] = new[] { BuildEntityMetadata("contact") };
                return resp;
            }
            if (req is DeleteRecordChangeHistoryRequest drch)
            {
                captured = drch;
                var resp = new DeleteRecordChangeHistoryResponse();
                resp.Results["DeletedEntriesCount"] = 14;
                return resp;
            }
            return prevExec?.Invoke(req) ?? new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);
        var payload = McpPayload.From(new JsonObject());

        // Mismatch 2FA blocked
        var mismatch = await AuditConfigurationOperations.RunAsync(
            bundle, "delete_record_history", recordId.ToString("D"), "contact", payload,
            AcceptConfirm("confirmDeleteRecordAudit", "confirmTableName", "account"),
            CancellationToken.None);
        Assert.IsNull(captured, "Must not execute on 2FA mismatch");
        Assert.IsTrue(Text(mismatch).Contains("contact", StringComparison.OrdinalIgnoreCase));

        // Exact 2FA succeeds
        var ok = await AuditConfigurationOperations.RunAsync(
            bundle, "delete_record_history", recordId.ToString("D"), "contact", payload,
            AcceptConfirm("confirmDeleteRecordAudit", "confirmTableName", "contact"),
            CancellationToken.None);
        Assert.IsFalse(ok.IsError ?? false, $"Expected success, got: {Text(ok)}");
        Assert.IsNotNull(captured);
        Assert.AreEqual("contact", captured.Target.LogicalName);
        Assert.AreEqual(recordId, captured.Target.Id);
        Assert.IsTrue(Text(ok).Contains("14", StringComparison.Ordinal));
    }

    // -----------------------------------------------------------------------
    // 2B.4b: Audit purge_logs (BulkDeleteRequest on audit)
    // -----------------------------------------------------------------------
    [TestMethod]
    public async Task AuditPurgeLogs_RequiresCutoff_PreviewAnd2FA_AndSubmitsBulkDeleteJob()
    {
        var fake = new FakeSdkClient();
        var jobId = Guid.NewGuid();
        BulkDeleteRequest? captured = null;

        WireSysAdmin(fake, isAdmin: true);
        var prevQuery = fake.OnRetrieveMultiple;
        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "audit")
            {
                var ec = new EntityCollection();
                ec.Entities.Add(new Entity("audit", Guid.NewGuid()));
                ec.Entities.Add(new Entity("audit", Guid.NewGuid()));
                return ec;
            }
            return prevQuery?.Invoke(query) ?? new EntityCollection();
        };
        var prevExec = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (req is BulkDeleteRequest bdr)
            {
                captured = bdr;
                var resp = new BulkDeleteResponse();
                resp.Results["JobId"] = jobId;
                return resp;
            }
            return prevExec?.Invoke(req) ?? new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);

        // Missing cutoff -> fast-fail
        var noCutoff = await AuditConfigurationOperations.RunAsync(
            bundle, "purge_logs", null, null, McpPayload.From(new JsonObject()),
            AcceptConfirm("confirmPurgeAuditLogs", "confirmPhrase", "PURGE_AUDIT_LOGS"),
            CancellationToken.None);
        Assert.IsTrue(noCutoff.IsError, "Unbounded audit purge without cutoff must be blocked");

        // Preview defaults to true -> does not submit
        var preview = await AuditConfigurationOperations.RunAsync(
            bundle, "purge_logs", null, null, McpPayload.From(new JsonObject { ["older_than_days"] = 90 }),
            AcceptConfirm("confirmPurgeAuditLogs", "confirmPhrase", "PURGE_AUDIT_LOGS"),
            CancellationToken.None);
        Assert.IsFalse(preview.IsError ?? false);
        Assert.IsNull(captured, "Preview must not submit BulkDeleteRequest");

        // Live with preview=false + 2FA -> submits BulkDeleteRequest on audit
        var live = await AuditConfigurationOperations.RunAsync(
            bundle, "purge_logs", null, null, McpPayload.From(new JsonObject { ["older_than_days"] = 90, ["preview"] = false }),
            AcceptConfirm("confirmPurgeAuditLogs", "confirmPhrase", "PURGE_AUDIT_LOGS"),
            CancellationToken.None);
        Assert.IsFalse(live.IsError ?? false, $"Expected success, got: {Text(live)}");
        Assert.IsNotNull(captured);
        Assert.AreEqual("audit", captured.QuerySet[0].EntityName);
        Assert.IsTrue(Text(live).Contains(jobId.ToString("D"), StringComparison.OrdinalIgnoreCase));
    }

    // -----------------------------------------------------------------------
    // 2B.4c: Operational Logs Cleanup (diagnostics cleanup)
    // -----------------------------------------------------------------------
    [TestMethod]
    public async Task DiagnosticsCleanup_FiltersCompletedOnly_PreviewAnd1FA_AndSubmitsBulkDeleteJob()
    {
        var fake = new FakeSdkClient();
        var jobId = Guid.NewGuid();
        BulkDeleteRequest? captured = null;

        WireSysAdmin(fake, isAdmin: true);
        var prevQuery = fake.OnRetrieveMultiple;
        fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "asyncoperation")
            {
                var ec = new EntityCollection();
                ec.Entities.Add(new Entity("asyncoperation", Guid.NewGuid()));
                return ec;
            }
            return prevQuery?.Invoke(query) ?? new EntityCollection();
        };
        var prevExec = fake.OnExecute;
        fake.OnExecute = req =>
        {
            if (req is BulkDeleteRequest bdr)
            {
                captured = bdr;
                var resp = new BulkDeleteResponse();
                resp.Results["JobId"] = jobId;
                return resp;
            }
            return prevExec?.Invoke(req) ?? new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);
        var payload = McpPayload.From(new JsonObject { ["older_than_days"] = 14, ["status_filter"] = "failed", ["preview"] = false });

        var res = await OperationalLogsCleanup.RunAsync(
            bundle, "cleanup", "system_jobs", payload,
            AcceptConfirm("confirmDiagnosticsCleanup"),
            CancellationToken.None);

        Assert.IsFalse(res.IsError ?? false, $"Expected success, got: {Text(res)}");
        Assert.IsNotNull(captured);
        var submittedQuery = captured.QuerySet[0];
        Assert.AreEqual("asyncoperation", submittedQuery.EntityName);
        Assert.IsTrue(submittedQuery.Criteria.Conditions.Any(c => c.AttributeName == "statecode" && Equals(c.Values[0], 3)), "Must strictly filter statecode=3 (Completed)");
        Assert.IsTrue(submittedQuery.Criteria.Conditions.Any(c => c.AttributeName == "statuscode" && Equals(c.Values[0], 31)), "Must filter statuscode=31 (Failed)");
    }

    // -----------------------------------------------------------------------
    // 2B.4d: Team remove_members (RemoveMembersTeamRequest)
    // -----------------------------------------------------------------------
    [TestMethod]
    public async Task TeamRemoveMembers_BlocksDefaultAndAccessTeams_AndExecutesRemoveMembersTeam()
    {
        var fake = new FakeSdkClient();
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var isDefault = true;
        var teamType = 0;
        RemoveMembersTeamRequest? captured = null;

        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "team" && id == teamId)
            {
                return new Entity("team", teamId)
                {
                    ["name"] = "Sales Team",
                    ["isdefault"] = isDefault,
                    ["teamtype"] = new OptionSetValue(teamType)
                };
            }
            return new Entity(entity, id);
        };
        fake.OnExecute = req =>
        {
            if (req is RemoveMembersTeamRequest rmt)
            {
                captured = rmt;
                return new RemoveMembersTeamResponse();
            }
            return new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);
        var payload = McpPayload.From(new JsonObject { ["user_ids"] = new JsonArray(userId.ToString("D")) });

        // Default BU team -> blocked
        var defBlocked = await TeamMembershipOperations.RunAsync(bundle, "remove_members", teamId.ToString("D"), payload, AcceptConfirm("confirmRemoveTeamMembers"), CancellationToken.None);
        Assert.IsTrue(defBlocked.IsError, "Default BU team must be blocked");

        // Access team -> blocked
        isDefault = false;
        teamType = 1;
        var accessBlocked = await TeamMembershipOperations.RunAsync(bundle, "remove_members", teamId.ToString("D"), payload, AcceptConfirm("confirmRemoveTeamMembers"), CancellationToken.None);
        Assert.IsTrue(accessBlocked.IsError, "Access team must redirect to remove_from_access_team");

        // Owner team -> succeeds
        teamType = 0;
        var ok = await TeamMembershipOperations.RunAsync(bundle, "remove_members", teamId.ToString("D"), payload, AcceptConfirm("confirmRemoveTeamMembers"), CancellationToken.None);
        Assert.IsFalse(ok.IsError ?? false, $"Expected success, got: {Text(ok)}");
        Assert.IsNotNull(captured);
        Assert.AreEqual(teamId, captured.TeamId);
        CollectionAssert.AreEqual(new[] { userId }, captured.MemberIds);
    }

    // -----------------------------------------------------------------------
    // 2B.4e: Access Team (RemoveUserFromRecordTeamRequest) & Queue (RemoveFromQueueRequest)
    // -----------------------------------------------------------------------
    [TestMethod]
    public async Task RecordMembershipRemoval_RemoveFromAccessTeam_And_RemoveFromQueue()
    {
        var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var templateId = Guid.NewGuid();
        var queueItemId = Guid.NewGuid();
        RemoveUserFromRecordTeamRequest? capturedAccessTeam = null;
        RemoveFromQueueRequest? capturedQueue = null;

        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var resp = new RetrieveAllEntitiesResponse();
                resp.Results["EntityMetadata"] = new[] { BuildEntityMetadata("opportunity") };
                return resp;
            }
            if (req is RemoveUserFromRecordTeamRequest rurt)
            {
                capturedAccessTeam = rurt;
                return new RemoveUserFromRecordTeamResponse();
            }
            if (req is RemoveFromQueueRequest rfq)
            {
                capturedQueue = rfq;
                return new RemoveFromQueueResponse();
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "teamtemplate" && id == templateId)
                return new Entity("teamtemplate", templateId) { ["teamtemplatename"] = "Deal Desk Team" };
            if (entity == "queueitem" && id == queueItemId)
                return new Entity("queueitem", queueItemId) { ["title"] = "Support Case #42", ["queueid"] = new EntityReference("queue", Guid.NewGuid()) { Name = "Tier 1" } };
            return new Entity(entity, id);
        };

        var bundle = MakeBundle(fake);

        // 1) Remove from Access Team
        var atPayload = McpPayload.From(new JsonObject
        {
            ["user_id"] = userId.ToString("D"),
            ["team_template_id"] = templateId.ToString("D")
        });
        var atRes = await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
            bundle, "opportunity", recordId.ToString("D"), atPayload,
            AcceptConfirm("confirmRemoveFromAccessTeam"), CancellationToken.None);
        Assert.IsFalse(atRes.IsError ?? false, $"Expected success, got: {Text(atRes)}");
        Assert.IsNotNull(capturedAccessTeam);
        Assert.AreEqual("opportunity", capturedAccessTeam.Record.LogicalName);
        Assert.AreEqual(recordId, capturedAccessTeam.Record.Id);
        Assert.AreEqual(userId, capturedAccessTeam.SystemUserId);
        Assert.AreEqual(templateId, capturedAccessTeam.TeamTemplateId);

        // 2) Remove from Queue
        var qRes = await RecordMembershipRemoval.RemoveFromQueueAsync(
            bundle, "queueitem", queueItemId.ToString("D"),
            AcceptConfirm("confirmRemoveFromQueue"), CancellationToken.None);
        Assert.IsFalse(qRes.IsError ?? false, $"Expected success, got: {Text(qRes)}");
        Assert.IsNotNull(capturedQueue);
        Assert.AreEqual(queueItemId, capturedQueue.QueueItemId);
    }
}
