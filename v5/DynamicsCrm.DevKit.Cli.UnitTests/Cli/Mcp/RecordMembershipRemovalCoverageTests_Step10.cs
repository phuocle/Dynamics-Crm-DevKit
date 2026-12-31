#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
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
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp;

[TestClass]
[DoNotParallelize]
public sealed class RecordMembershipRemovalCoverageTests_Step10
{
    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static ConnectionBundle Bundle(FakeSdkClient fake, bool dryRun = false) =>
        new("DEV", fake.Client, dryRun, null, fake.Client, fake.Client, null!, null!, null!, bypassElicitation: false);

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Decline() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Accept(string field) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement> { [field] = JsonDocument.Parse("true").RootElement.Clone() }
        });

    private static EntityMetadata AccessTeamEntity(string logicalName, string displayName, int otc, bool autoCreateAccessTeams, OwnershipTypes ownership = OwnershipTypes.UserOwned)
    {
        var meta = TestMetadata.Entity(logicalName, displayName);
        meta.AutoCreateAccessTeams = autoCreateAccessTeams;
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))?.SetValue(meta, otc);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.OwnershipType))?.SetValue(meta, ownership);
        return meta;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L435.5 / L549.1 — add_to_queue, pick_from_queue/pick, release_to_queue/release, route_to_queue/route
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task AddToQueue_AddsAndMovesBetweenQueues_AndDryRunDoesZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();
        var destQueueId = Guid.NewGuid();
        var srcQueueId = Guid.NewGuid();
        var createdItemId = Guid.NewGuid();
        var writeCount = 0;
        AddToQueueRequest? captured = null;

        fake.OnExecute = request =>
        {
            if (request is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { TestMetadata.Entity("incident", "Case") } } };
            if (request is AddToQueueRequest addReq)
            {
                writeCount++;
                captured = addReq;
                return new AddToQueueResponse { Results = { ["QueueItemId"] = createdItemId } };
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (entityName, id, _) => entityName switch
        {
            "incident" => new Entity("incident", id),
            "queue" when id == destQueueId => new Entity("queue", id)
            {
                ["name"] = "Tier 2 Support",
                ["queueviewtype"] = new OptionSetValue(0),
                ["statecode"] = new OptionSetValue(0)
            },
            "queue" when id == srcQueueId => new Entity("queue", id) { ["name"] = "Tier 1 Support" },
            "queueitem" => new Entity("queueitem", id)
            {
                ["title"] = "Escalated Case",
                ["queueid"] = new EntityReference("queue", destQueueId) { Name = "Tier 2 Support" },
                ["objectid"] = new EntityReference("incident", recordId)
            },
            _ => null!
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["destination_queue_id"] = destQueueId.ToString("D"),
            ["source_queue_id"] = srcQueueId.ToString("D")
        });

        var preview = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake, dryRun: true), "add_to_queue", "incident", recordId.ToString("D"), payload, CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        Assert.AreEqual(0, writeCount);
        Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());

        var added = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "add_to_queue", "incident", recordId.ToString("D"), payload, CancellationToken.None);
        Assert.IsFalse(added.IsError == true, Text(added));
        Assert.AreEqual(1, writeCount);
        Assert.IsNotNull(captured);
        Assert.AreEqual("incident", captured!.Target.LogicalName);
        Assert.AreEqual(recordId, captured.Target.Id);
        Assert.AreEqual(destQueueId, captured.DestinationQueueId);
        Assert.AreEqual(srcQueueId, captured.SourceQueueId);
        Assert.AreEqual("added", added.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(createdItemId.ToString("D"), added.StructuredContent!.Value.GetProperty("queueItemId").GetString());
    }

    [TestMethod]
    public async Task AddToQueue_BlocksUnauthorizedPrivateQueueWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();
        var privateQueueId = Guid.NewGuid();
        var callerId = Guid.NewGuid();
        var otherOwnerId = Guid.NewGuid();
        var writeCount = 0;

        fake.OnExecute = request =>
        {
            if (request is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { TestMetadata.Entity("incident", "Case") } } };
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = callerId } };
            writeCount++;
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (entityName, id, _) => entityName switch
        {
            "incident" => new Entity("incident", id),
            "queue" => new Entity("queue", id)
            {
                ["name"] = "Restricted Private Queue",
                ["queueviewtype"] = new OptionSetValue(1),
                ["statecode"] = new OptionSetValue(0),
                ["ownerid"] = new EntityReference("systemuser", otherOwnerId)
            },
            _ => null!
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(); // caller not in queuemembership

        var payload = McpPayload.From(new JsonObject { ["destination_queue_id"] = privateQueueId.ToString("D") });
        var blocked = await RecordQueueAndAccessTeamOperations.AddToQueueAsync(
            Bundle(fake), "incident", recordId.ToString("D"), payload, CancellationToken.None);

        Assert.IsTrue(blocked.IsError == true);
        Assert.AreEqual(0, writeCount);
        StringAssert.Contains(blocked.StructuredContent!.Value.GetRawText(), "private_queue_access_denied");
    }

    [TestMethod]
    public async Task PickFromQueue_ConcurrentConflictReturnsErrorWithZeroWrites_AndNeverAutoRepicks()
    {
        using var fake = new FakeSdkClient();
        var queueItemId = Guid.NewGuid();
        var workerU1 = Guid.NewGuid();
        var workerU2 = Guid.NewGuid();
        var writeCount = 0;

        fake.OnRetrieve = (_, id, _) => new Entity("queueitem", id)
        {
            ["title"] = "Ticket Q1",
            ["statecode"] = new OptionSetValue(0),
            ["workerid"] = new EntityReference("systemuser", workerU1) { Name = "Agent U1" }
        };
        fake.OnExecute = _ =>
        {
            writeCount++;
            throw new AssertFailedException("Conflict or already-picked item must never write or auto-repick.");
        };

        // U2 attempts concurrent pick while U1 already owns Q1 -> conflict with 0 writes
        var conflict = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "pick", "queueitem", queueItemId.ToString("D"),
            McpPayload.From(new JsonObject { ["worker_id"] = workerU2.ToString("D") }), CancellationToken.None);

        Assert.IsTrue(conflict.IsError == true);
        Assert.AreEqual(0, writeCount);
        StringAssert.Contains(Text(conflict), "Concurrent pick conflict");
        StringAssert.Contains(conflict.StructuredContent!.Value.GetRawText(), "concurrent_pick_conflict");

        // U1 re-picking with remove_queue_item=false -> idempotent already_picked with 0 writes (no auto-repick)
        var alreadyPicked = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "pick_from_queue", "queueitem", queueItemId.ToString("D"),
            McpPayload.From(new JsonObject { ["worker_id"] = workerU1.ToString("D"), ["remove_queue_item"] = false }), CancellationToken.None);

        Assert.IsFalse(alreadyPicked.IsError == true, Text(alreadyPicked));
        Assert.AreEqual(0, writeCount);
        Assert.AreEqual("already_picked", alreadyPicked.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(alreadyPicked.StructuredContent!.Value.GetProperty("executed").GetBoolean());
    }

    [TestMethod]
    public async Task PickFromQueue_ExecutesWithExplicitRemoveQueueItemFlag_AndReadsBackWorker()
    {
        using var fake = new FakeSdkClient();
        var queueItemId = Guid.NewGuid();
        var workerId = Guid.NewGuid();
        var queueId = Guid.NewGuid();
        var picked = false;
        var executed = new List<PickFromQueueRequest>();

        fake.OnRetrieve = (_, id, _) => new Entity("queueitem", id)
        {
            ["title"] = "Ticket Q2",
            ["statecode"] = new OptionSetValue(0),
            ["queueid"] = new EntityReference("queue", queueId) { Name = "Support" },
            ["workerid"] = picked ? new EntityReference("systemuser", workerId) { Name = "Agent U1" } : null
        };
        fake.OnExecute = request =>
        {
            var req = (PickFromQueueRequest)request;
            executed.Add(req);
            picked = true;
            return new OrganizationResponse();
        };

        // Dry-run does 0 writes
        var preview = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake, dryRun: true), "pick_from_queue", null, queueItemId.ToString("D"),
            McpPayload.From(new JsonObject { ["worker_id"] = workerId.ToString("D") }), CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        Assert.AreEqual(0, executed.Count);
        Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());

        // Live pick with default remove_queue_item=false -> reads back workerid
        var resultKeep = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "pick_from_queue", null, queueItemId.ToString("D"),
            McpPayload.From(new JsonObject { ["worker_id"] = workerId.ToString("D") }), CancellationToken.None);
        Assert.IsFalse(resultKeep.IsError == true, Text(resultKeep));
        Assert.AreEqual(1, executed.Count);
        Assert.IsFalse(executed[0].RemoveQueueItem);
        Assert.AreEqual("picked", resultKeep.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(workerId.ToString("D"), resultKeep.StructuredContent!.Value.GetProperty("workerId").GetString());
        Assert.IsFalse(resultKeep.StructuredContent!.Value.GetProperty("itemRemoved").GetBoolean());

        // Live pick with remove_queue_item=true -> notes item removed
        var resultRemove = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "pick", null, queueItemId.ToString("D"),
            McpPayload.From(new JsonObject { ["worker_id"] = workerId.ToString("D"), ["remove_queue_item"] = true }), CancellationToken.None);
        Assert.IsFalse(resultRemove.IsError == true, Text(resultRemove));
        Assert.AreEqual(2, executed.Count);
        Assert.IsTrue(executed[1].RemoveQueueItem);
        Assert.AreEqual("picked_and_removed", resultRemove.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsTrue(resultRemove.StructuredContent!.Value.GetProperty("itemRemoved").GetBoolean());
    }

    [TestMethod]
    public async Task ReleaseToQueue_ExecutesReleaseAndReadsBackClearedWorker()
    {
        using var fake = new FakeSdkClient();
        var queueItemId = Guid.NewGuid();
        var workerId = Guid.NewGuid();
        var released = false;
        ReleaseToQueueRequest? captured = null;

        fake.OnRetrieve = (_, id, _) => new Entity("queueitem", id)
        {
            ["title"] = "Ticket Q3",
            ["statecode"] = new OptionSetValue(0),
            ["workerid"] = released ? null : new EntityReference("systemuser", workerId) { Name = "Agent U1" }
        };
        fake.OnExecute = request =>
        {
            captured = (ReleaseToQueueRequest)request;
            released = true;
            return new OrganizationResponse();
        };

        var preview = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake, dryRun: true), "release", "queueitem", queueItemId.ToString("D"), McpPayload.From(null), CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        Assert.IsNull(captured);

        var result = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "release_to_queue", "queueitem", queueItemId.ToString("D"), McpPayload.From(null), CancellationToken.None);
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsNotNull(captured);
        Assert.AreEqual(queueItemId, captured!.QueueItemId);
        Assert.AreEqual("released", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsTrue(result.StructuredContent!.Value.GetProperty("workerCleared").GetBoolean());
    }

    [TestMethod]
    public async Task RouteToQueue_RoutesQueueItemAndBlocksUnauthorizedPrivateQueueWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var queueItemId = Guid.NewGuid();
        var publicQueueId = Guid.NewGuid();
        var privateQueueId = Guid.NewGuid();
        var callerId = Guid.NewGuid();
        var writeCount = 0;
        RouteToRequest? captured = null;

        fake.OnRetrieve = (entityName, id, _) => entityName switch
        {
            "queueitem" => new Entity("queueitem", id) { ["title"] = "Ticket Q4", ["statecode"] = new OptionSetValue(0) },
            "queue" when id == publicQueueId => new Entity("queue", id)
            {
                ["name"] = "Escalation Queue",
                ["queueviewtype"] = new OptionSetValue(0),
                ["statecode"] = new OptionSetValue(0)
            },
            "queue" when id == privateQueueId => new Entity("queue", id)
            {
                ["name"] = "Executive Private Queue",
                ["queueviewtype"] = new OptionSetValue(1),
                ["statecode"] = new OptionSetValue(0),
                ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid())
            },
            _ => null!
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnExecute = request =>
        {
            if (request is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = callerId } };
            writeCount++;
            captured = (RouteToRequest)request;
            return new OrganizationResponse();
        };

        // Unauthorized private queue -> blocked with 0 writes
        var denied = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "route", "queueitem", queueItemId.ToString("D"),
            McpPayload.From(new JsonObject { ["endpoint_id"] = privateQueueId.ToString("D") }), CancellationToken.None);
        Assert.IsTrue(denied.IsError == true);
        Assert.AreEqual(0, writeCount);
        StringAssert.Contains(denied.StructuredContent!.Value.GetRawText(), "private_queue_access_denied");

        // Dry-run -> 0 writes
        var preview = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake, dryRun: true), "route_to_queue", "queueitem", queueItemId.ToString("D"),
            McpPayload.From(new JsonObject { ["endpoint_id"] = publicQueueId.ToString("D") }), CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        Assert.AreEqual(0, writeCount);

        // Authorized public queue -> executes RouteToRequest
        var routed = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "route_to_queue", "queueitem", queueItemId.ToString("D"),
            McpPayload.From(new JsonObject { ["endpoint_id"] = publicQueueId.ToString("D") }), CancellationToken.None);
        Assert.IsFalse(routed.IsError == true, Text(routed));
        Assert.AreEqual(1, writeCount);
        Assert.IsNotNull(captured);
        Assert.AreEqual(queueItemId, captured!.QueueItemId);
        Assert.AreEqual("queue", captured.Target.LogicalName);
        Assert.AreEqual(publicQueueId, captured.Target.Id);
        Assert.AreEqual("routed", routed.StructuredContent!.Value.GetProperty("status").GetString());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L435.6 / L550.1 — add_to_access_team
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task AddToAccessTeam_BlocksWhenAutoCreateDisabledOrTemplateEntityMismatch_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var wrongTemplateId = Guid.NewGuid();
        var writeCount = 0;

        var accountNoAccessTeams = AccessTeamEntity("account", "Account", 1, autoCreateAccessTeams: false);
        var opportunityWithAccessTeams = AccessTeamEntity("opportunity", "Opportunity", 3, autoCreateAccessTeams: true);

        fake.OnExecute = request =>
        {
            if (request is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountNoAccessTeams, opportunityWithAccessTeams } } };
            writeCount++;
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (entityName, id, _) => entityName switch
        {
            "opportunity" => new Entity("opportunity", id),
            "teamtemplate" => new Entity("teamtemplate", id)
            {
                ["teamtemplatename"] = "Account Access Template",
                ["objecttypecode"] = 1 // Account OTC, mismatched with Opportunity (3)
            },
            "systemuser" => new Entity("systemuser", id) { ["fullname"] = "Jane Doe", ["isdisabled"] = false },
            _ => new Entity(entityName, id)
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["user_id"] = userId.ToString("D"),
            ["team_template_id"] = wrongTemplateId.ToString("D")
        });

        // Table without AutoCreateAccessTeams -> blocked with 0 writes
        var disabledTable = await RecordQueueAndAccessTeamOperations.AddToAccessTeamAsync(
            Bundle(fake), "account", recordId.ToString("D"), payload, CancellationToken.None);
        Assert.IsTrue(disabledTable.IsError == true);
        Assert.AreEqual(0, writeCount);
        StringAssert.Contains(disabledTable.StructuredContent!.Value.GetRawText(), "access_teams_not_enabled");

        // Mismatched teamtemplate.objecttypecode -> blocked with 0 writes
        var mismatch = await RecordQueueAndAccessTeamOperations.AddToAccessTeamAsync(
            Bundle(fake), "opportunity", recordId.ToString("D"), payload, CancellationToken.None);
        Assert.IsTrue(mismatch.IsError == true);
        Assert.AreEqual(0, writeCount);
        StringAssert.Contains(mismatch.StructuredContent!.Value.GetRawText(), "template_entity_mismatch");
    }

    [TestMethod]
    public async Task AddToAccessTeam_DuplicateMemberNoRedundantLink_DryRunAndExecute()
    {
        using var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var templateId = Guid.NewGuid();
        var accessTeamId = Guid.NewGuid();
        var alreadyMember = true;
        var writeCount = 0;
        AddUserToRecordTeamRequest? captured = null;

        var oppMeta = AccessTeamEntity("opportunity", "Opportunity", 3, autoCreateAccessTeams: true);

        fake.OnExecute = request =>
        {
            if (request is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { oppMeta } } };
            if (request is AddUserToRecordTeamRequest addReq)
            {
                writeCount++;
                captured = addReq;
                return new AddUserToRecordTeamResponse { Results = { ["AccessTeamId"] = accessTeamId } };
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (entityName, id, _) => entityName switch
        {
            "opportunity" => new Entity("opportunity", id),
            "teamtemplate" => new Entity("teamtemplate", id)
            {
                ["teamtemplatename"] = "Opportunity Access",
                ["objecttypecode"] = 3
            },
            "systemuser" => new Entity("systemuser", id) { ["fullname"] = "Jane Doe", ["isdisabled"] = false },
            _ => null!
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (!alreadyMember) return new EntityCollection();
            if (qe.EntityName == "team")
                return new EntityCollection([new Entity("team", accessTeamId)]);
            if (qe.EntityName == "teammembership")
                return new EntityCollection([new Entity("teammembership", Guid.NewGuid()) { ["systemuserid"] = userId }]);
            return new EntityCollection();
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["user_id"] = userId.ToString("D"),
            ["team_template_id"] = templateId.ToString("D")
        });

        // Duplicate add -> 0 writes, no redundant link
        var dup = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "add_to_access_team", "opportunity", recordId.ToString("D"), payload, CancellationToken.None);
        Assert.IsFalse(dup.IsError == true, Text(dup));
        Assert.AreEqual(0, writeCount);
        Assert.AreEqual("already_member", dup.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(dup.StructuredContent!.Value.GetProperty("grantsOwnerTeamRights").GetBoolean());

        // Now user is not yet a member: dry-run -> 0 writes
        alreadyMember = false;
        var preview = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake, dryRun: true), "add_to_access_team", "opportunity", recordId.ToString("D"), payload, CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        Assert.AreEqual(0, writeCount);
        Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());

        // Live execution -> AddUserToRecordTeamRequest
        var added = await RecordQueueAndAccessTeamOperations.ExecuteAsync(
            Bundle(fake), "add_to_access_team", "opportunity", recordId.ToString("D"), payload, CancellationToken.None);
        Assert.IsFalse(added.IsError == true, Text(added));
        Assert.AreEqual(1, writeCount);
        Assert.IsNotNull(captured);
        Assert.AreEqual("opportunity", captured!.Record.LogicalName);
        Assert.AreEqual(recordId, captured.Record.Id);
        Assert.AreEqual(templateId, captured.TeamTemplateId);
        Assert.AreEqual(userId, captured.SystemUserId);
        Assert.AreEqual("added", added.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(added.StructuredContent!.Value.GetProperty("grantsOwnerTeamRights").GetBoolean());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L549.2 — manage_admin / queue
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Queue_CrudListDetailCreateUpdate_AndDryRunZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var queueId = Guid.NewGuid();
        var createCount = 0;
        var updateCount = 0;
        Entity? createdEntity = null;
        Entity? updatedEntity = null;

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "queue")
            {
                // Duplicate check during create returns empty; list returns one queue
                if (qe.TopCount == 1) return new EntityCollection();
                return new EntityCollection([
                    new Entity("queue", queueId)
                    {
                        ["name"] = "Support Queue",
                        ["queueviewtype"] = new OptionSetValue(1),
                        ["emailaddress"] = "support@contoso.com",
                        ["incomingemaildeliverymethod"] = new OptionSetValue(2),
                        ["statecode"] = new OptionSetValue(0)
                    }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnRetrieve = (_, id, _) => new Entity("queue", id)
        {
            ["name"] = "Support Queue",
            ["queueviewtype"] = new OptionSetValue(1),
            ["emailaddress"] = "support@contoso.com",
            ["statecode"] = new OptionSetValue(0)
        };
        fake.OnCreate = e =>
        {
            createCount++;
            createdEntity = e;
            return queueId;
        };
        fake.OnUpdate = e =>
        {
            updateCount++;
            updatedEntity = e;
        };

        var createPayload = McpPayload.From(new JsonObject
        {
            ["name"] = "Support Queue",
            ["queue_view_type"] = "private",
            ["email_address"] = "support@contoso.com",
            ["incoming_email_delivery_method"] = 2
        });

        var dryCreate = await QueueOperations.RunAsync(Bundle(fake, dryRun: true), "create", null, createPayload, null, CancellationToken.None);
        Assert.IsFalse(dryCreate.IsError == true, Text(dryCreate));
        Assert.AreEqual(0, createCount);
        Assert.AreEqual("not_executed", dryCreate.StructuredContent!.Value.GetProperty("status").GetString());

        var created = await QueueOperations.RunAsync(Bundle(fake), "create", null, createPayload, null, CancellationToken.None);
        Assert.IsFalse(created.IsError == true, Text(created));
        Assert.AreEqual(1, createCount);
        Assert.AreEqual(1, createdEntity!.GetAttributeValue<OptionSetValue>("queueviewtype").Value);
        Assert.AreEqual("support@contoso.com", createdEntity.GetAttributeValue<string>("emailaddress"));

        var listed = await QueueOperations.RunAsync(Bundle(fake), "list", null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(listed.IsError == true, Text(listed));
        Assert.AreEqual(1, listed.StructuredContent!.Value.GetProperty("totalCount").GetInt32());

        var detail = await QueueOperations.RunAsync(Bundle(fake), "detail", queueId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detail.IsError == true, Text(detail));

        var updated = await QueueOperations.RunAsync(Bundle(fake), "update", queueId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "Updated desc", ["email_address"] = "tier2@contoso.com" }), null, CancellationToken.None);
        Assert.IsFalse(updated.IsError == true, Text(updated));
        Assert.AreEqual(1, updateCount);
        Assert.AreEqual("tier2@contoso.com", updatedEntity!.GetAttributeValue<string>("emailaddress"));
    }

    [TestMethod]
    public async Task Queue_PrivateMembership_GuardsPublicQueueAndDuplicateMember_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var publicQueueId = Guid.NewGuid();
        var privateQueueId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var isMember = true;
        var executedRequests = new List<OrganizationRequest>();

        fake.OnRetrieve = (entityName, id, _) => entityName switch
        {
            "queue" when id == publicQueueId => new Entity("queue", id) { ["name"] = "Public Q", ["queueviewtype"] = new OptionSetValue(0) },
            "queue" when id == privateQueueId => new Entity("queue", id) { ["name"] = "Private Q", ["queueviewtype"] = new OptionSetValue(1) },
            "systemuser" => new Entity("systemuser", id),
            _ => null!
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "queuemembership" && isMember)
                return new EntityCollection([new Entity("queuemembership", Guid.NewGuid()) { ["systemuserid"] = userId }]);
            return new EntityCollection();
        };
        fake.OnExecute = request =>
        {
            executedRequests.Add(request);
            return new OrganizationResponse();
        };

        var memberPayload = McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") });

        // Adding member to Public queue -> blocked with 0 writes
        var publicAdd = await QueueOperations.RunAsync(Bundle(fake), "add_member", publicQueueId.ToString("D"), memberPayload, null, CancellationToken.None);
        Assert.IsTrue(publicAdd.IsError == true);
        Assert.AreEqual(0, executedRequests.Count);
        StringAssert.Contains(publicAdd.StructuredContent!.Value.GetRawText(), "public_queue_no_members");

        // Duplicate member on Private queue -> 0 writes
        var dupAdd = await QueueOperations.RunAsync(Bundle(fake), "add_member", privateQueueId.ToString("D"), memberPayload, null, CancellationToken.None);
        Assert.IsFalse(dupAdd.IsError == true, Text(dupAdd));
        Assert.AreEqual(0, executedRequests.Count);
        Assert.AreEqual("already_member", dupAdd.StructuredContent!.Value.GetProperty("status").GetString());

        // New member on Private queue -> AddPrincipalToQueueRequest
        isMember = false;
        var added = await QueueOperations.RunAsync(Bundle(fake), "add_member", privateQueueId.ToString("D"), memberPayload, null, CancellationToken.None);
        Assert.IsFalse(added.IsError == true, Text(added));
        Assert.AreEqual(1, executedRequests.Count);
        Assert.IsInstanceOfType<AddPrincipalToQueueRequest>(executedRequests[0]);
        var addReq = (AddPrincipalToQueueRequest)executedRequests[0];
        Assert.AreEqual(privateQueueId, addReq.QueueId);
        Assert.AreEqual(userId, addReq.Principal.Id);

        // Remove member: decline -> 0 writes; accept -> DisassociateRequest
        var declined = await QueueOperations.RunAsync(Bundle(fake), "remove_member", privateQueueId.ToString("D"), memberPayload, Decline(), CancellationToken.None);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        Assert.AreEqual(1, executedRequests.Count);
        StringAssert.Contains(declined.StructuredContent!.Value.GetRawText(), "confirmation_declined");

        var removed = await QueueOperations.RunAsync(Bundle(fake), "remove_member", privateQueueId.ToString("D"), memberPayload, Accept("confirmRemoveQueueMember"), CancellationToken.None);
        Assert.IsFalse(removed.IsError == true, Text(removed));
        Assert.AreEqual(2, executedRequests.Count);
        Assert.IsInstanceOfType<DisassociateRequest>(executedRequests[1]);
    }

    [TestMethod]
    public async Task Queue_Delete_BlocksWhenActiveQueueItemsExist_AndRequiresConfirmation()
    {
        using var fake = new FakeSdkClient();
        var queueId = Guid.NewGuid();
        var hasActiveItems = true;
        var deleteCount = 0;

        fake.OnRetrieve = (_, id, _) => new Entity("queue", id)
        {
            ["name"] = "Busy Queue",
            ["queueviewtype"] = new OptionSetValue(0)
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "queueitem" && hasActiveItems)
                return new EntityCollection([new Entity("queueitem", Guid.NewGuid()) { ["title"] = "Active Work" }]);
            return new EntityCollection();
        };
        fake.OnDelete = (_, _) => deleteCount++;

        // Active queueitems present -> blocked with 0 writes
        var blocked = await QueueOperations.RunAsync(Bundle(fake), "delete", queueId.ToString("D"), McpPayload.From(null), Accept("confirmDeleteQueue"), CancellationToken.None);
        Assert.IsTrue(blocked.IsError == true);
        Assert.AreEqual(0, deleteCount);
        StringAssert.Contains(blocked.StructuredContent!.Value.GetRawText(), "queue_has_active_items");

        // No active items: dry-run -> 0 writes
        hasActiveItems = false;
        var dryRun = await QueueOperations.RunAsync(Bundle(fake, dryRun: true), "delete", queueId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(dryRun.IsError == true, Text(dryRun));
        Assert.AreEqual(0, deleteCount);
        Assert.AreEqual("not_executed", dryRun.StructuredContent!.Value.GetProperty("status").GetString());

        // Declined confirmation -> 0 writes
        var declined = await QueueOperations.RunAsync(Bundle(fake), "delete", queueId.ToString("D"), McpPayload.From(null), Decline(), CancellationToken.None);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        Assert.AreEqual(0, deleteCount);
        StringAssert.Contains(declined.StructuredContent!.Value.GetRawText(), "confirmation_declined");

        // Accepted confirmation -> deletes queue
        var deleted = await QueueOperations.RunAsync(Bundle(fake), "delete", queueId.ToString("D"), McpPayload.From(null), Accept("confirmDeleteQueue"), CancellationToken.None);
        Assert.IsFalse(deleted.IsError == true, Text(deleted));
        Assert.AreEqual(1, deleteCount);
        Assert.AreEqual("deleted", deleted.StructuredContent!.Value.GetProperty("status").GetString());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L550.2 — manage_schema / team_template
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task TeamTemplate_CrudAndMaskValidation_BlocksInvalidMaskOrDisabledTable_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var templateId = Guid.NewGuid();
        var createCount = 0;
        var updateCount = 0;
        Entity? created = null;
        Entity? updated = null;

        var accountDisabled = AccessTeamEntity("account", "Account", 1, autoCreateAccessTeams: false);
        var oppEnabled = AccessTeamEntity("opportunity", "Opportunity", 3, autoCreateAccessTeams: true);

        fake.OnExecute = request => request is RetrieveAllEntitiesRequest
            ? new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountDisabled, oppEnabled } } }
            : new OrganizationResponse();
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "teamtemplate" && qe.TopCount == 1) return new EntityCollection(); // dup check
            if (qe.EntityName == "teamtemplate")
                return new EntityCollection([
                    new Entity("teamtemplate", templateId)
                    {
                        ["teamtemplatename"] = "Opp ReadWrite",
                        ["objecttypecode"] = 3,
                        ["defaultaccessrightsmask"] = 3
                    }
                ]);
            return new EntityCollection();
        };
        fake.OnRetrieve = (_, id, _) => new Entity("teamtemplate", id)
        {
            ["teamtemplatename"] = "Opp ReadWrite",
            ["objecttypecode"] = 3,
            ["defaultaccessrightsmask"] = 3
        };
        fake.OnCreate = e =>
        {
            createCount++;
            created = e;
            return templateId;
        };
        fake.OnUpdate = e =>
        {
            updateCount++;
            updated = e;
        };

        // Table without AutoCreateAccessTeams -> 0 writes
        var disabledRes = await TeamTemplateOperations.RunAsync(
            Bundle(fake), "create", "account", "Acc Template",
            McpPayload.From(new JsonObject { ["access_rights"] = new JsonArray("Read", "Write") }), null, CancellationToken.None);
        Assert.IsTrue(disabledRes.IsError == true);
        Assert.AreEqual(0, createCount);
        StringAssert.Contains(disabledRes.StructuredContent!.Value.GetRawText(), "access_teams_not_enabled");

        // Invalid mask (CreateAccess = 32 is not valid for record access team template) -> 0 writes
        var badMaskRes = await TeamTemplateOperations.RunAsync(
            Bundle(fake), "create", "opportunity", "Bad Mask",
            McpPayload.From(new JsonObject { ["default_access_rights_mask"] = 32 }), null, CancellationToken.None);
        Assert.IsTrue(badMaskRes.IsError == true);
        Assert.AreEqual(0, createCount);
        StringAssert.Contains(badMaskRes.StructuredContent!.Value.GetRawText(), "invalid_access_rights_mask");

        // Dry-run create -> 0 writes
        var validPayload = McpPayload.From(new JsonObject
        {
            ["description"] = "Sales collaboration",
            ["access_rights"] = new JsonArray("Read", "Write", "Append", "AppendTo")
        });
        var dryCreate = await TeamTemplateOperations.RunAsync(
            Bundle(fake, dryRun: true), "create", "opportunity", "Opp Collab", validPayload, null, CancellationToken.None);
        Assert.IsFalse(dryCreate.IsError == true, Text(dryCreate));
        Assert.AreEqual(0, createCount);
        Assert.AreEqual("not_executed", dryCreate.StructuredContent!.Value.GetProperty("status").GetString());

        // Live create -> creates teamtemplate with OTC=3 and mask=23 (1+2+4+16)
        var createdRes = await TeamTemplateOperations.RunAsync(
            Bundle(fake), "create", "opportunity", "Opp Collab", validPayload, null, CancellationToken.None);
        Assert.IsFalse(createdRes.IsError == true, Text(createdRes));
        Assert.AreEqual(1, createCount);
        Assert.AreEqual(3, created!.GetAttributeValue<int>("objecttypecode"));
        Assert.AreEqual(23, created.GetAttributeValue<int>("defaultaccessrightsmask"));

        // List, detail, update
        var listRes = await TeamTemplateOperations.RunAsync(Bundle(fake), "list", "opportunity", null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(listRes.IsError == true, Text(listRes));
        Assert.AreEqual(1, listRes.StructuredContent!.Value.GetProperty("totalCount").GetInt32());

        var detailRes = await TeamTemplateOperations.RunAsync(Bundle(fake), "detail", null, templateId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detailRes.IsError == true, Text(detailRes));

        var updateRes = await TeamTemplateOperations.RunAsync(Bundle(fake), "update", null, templateId.ToString("D"),
            McpPayload.From(new JsonObject { ["access_rights"] = new JsonArray("Read", "Share") }), null, CancellationToken.None);
        Assert.IsFalse(updateRes.IsError == true, Text(updateRes));
        Assert.AreEqual(1, updateCount);
        Assert.AreEqual((int)(AccessRights.ReadAccess | AccessRights.ShareAccess), updated!.GetAttributeValue<int>("defaultaccessrightsmask"));
    }

    [TestMethod]
    public async Task TeamTemplate_Delete_BlocksWhenReferencingTeamsExist_AndRequiresConfirmation()
    {
        using var fake = new FakeSdkClient();
        var templateId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        var inUse = true;
        var deleteCount = 0;

        fake.OnRetrieve = (_, id, _) => new Entity("teamtemplate", id)
        {
            ["teamtemplatename"] = "Opp Collab",
            ["objecttypecode"] = 3,
            ["defaultaccessrightsmask"] = 3
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "team" && inUse)
                return new EntityCollection([
                    new Entity("team", teamId)
                    {
                        ["name"] = "Auto Access Team #1",
                        ["regardingobjectid"] = new EntityReference("opportunity", Guid.NewGuid())
                    }
                ]);
            return new EntityCollection();
        };
        fake.OnDelete = (_, _) => deleteCount++;

        // Referencing team exists -> blocked with 0 writes
        var blocked = await TeamTemplateOperations.RunAsync(
            Bundle(fake), "delete", null, templateId.ToString("D"), McpPayload.From(null), Accept("confirmDeleteTeamTemplate"), CancellationToken.None);
        Assert.IsTrue(blocked.IsError == true);
        Assert.AreEqual(0, deleteCount);
        StringAssert.Contains(blocked.StructuredContent!.Value.GetRawText(), "team_template_in_use");

        // No referencing teams: dry-run -> 0 writes
        inUse = false;
        var dryRun = await TeamTemplateOperations.RunAsync(
            Bundle(fake, dryRun: true), "delete", null, templateId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(dryRun.IsError == true, Text(dryRun));
        Assert.AreEqual(0, deleteCount);
        Assert.AreEqual("not_executed", dryRun.StructuredContent!.Value.GetProperty("status").GetString());

        // Declined confirmation -> 0 writes
        var declined = await TeamTemplateOperations.RunAsync(
            Bundle(fake), "delete", null, templateId.ToString("D"), McpPayload.From(null), Decline(), CancellationToken.None);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        Assert.AreEqual(0, deleteCount);
        StringAssert.Contains(declined.StructuredContent!.Value.GetRawText(), "confirmation_declined");

        // Accepted confirmation -> deletes teamtemplate
        var deleted = await TeamTemplateOperations.RunAsync(
            Bundle(fake), "delete", null, templateId.ToString("D"), McpPayload.From(null), Accept("confirmDeleteTeamTemplate"), CancellationToken.None);
        Assert.IsFalse(deleted.IsError == true, Text(deleted));
        Assert.AreEqual(1, deleteCount);
        Assert.AreEqual("deleted", deleted.StructuredContent!.Value.GetProperty("status").GetString());
    }
}
