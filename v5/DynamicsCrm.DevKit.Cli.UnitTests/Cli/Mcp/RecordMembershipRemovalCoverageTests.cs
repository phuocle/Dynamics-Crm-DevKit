#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp;

[TestClass]
[DoNotParallelize]
public sealed class RecordMembershipRemovalCoverageTests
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

    [TestMethod]
    public async Task RemoveFromAccessTeam_RejectsMissingInputsAndObjects()
    {
        using var fake = new FakeSdkClient();
        var bundle = Bundle(fake);
        var recordId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var templateId = Guid.NewGuid();

        var missingEntity = await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
            bundle, " ", recordId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(missingEntity.IsError == true);
        StringAssert.Contains(Text(missingEntity), "entity_name is required");

        var invalidRecord = await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
            bundle, "opportunity", "bad-guid", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(invalidRecord.IsError == true);
        StringAssert.Contains(Text(invalidRecord), "record_id must be a non-empty GUID");

        var missingUser = await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
            bundle, "opportunity", recordId.ToString("D"), McpPayload.From(new JsonObject
            {
                ["team_template_id"] = templateId.ToString("D")
            }), null, CancellationToken.None);
        Assert.IsTrue(missingUser.IsError == true);
        StringAssert.Contains(Text(missingUser), "payload.user_id must be a non-empty SystemUser GUID");

        var missingTemplateId = await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
            bundle, "opportunity", recordId.ToString("D"), McpPayload.From(new JsonObject
            {
                ["user_id"] = userId.ToString("D")
            }), null, CancellationToken.None);
        Assert.IsTrue(missingTemplateId.IsError == true);
        StringAssert.Contains(Text(missingTemplateId), "payload.team_template_id must be a non-empty TeamTemplate GUID");

        fake.OnExecute = request => request is RetrieveAllEntitiesRequest
            ? new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { TestMetadata.Entity("opportunity", "Opportunity") } } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, _, _) => null!;

        var missingRecord = await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
            bundle, "opportunity", recordId.ToString("D"), McpPayload.From(new JsonObject
            {
                ["user_id"] = userId.ToString("D"),
                ["team_template_id"] = templateId.ToString("D")
            }), null, CancellationToken.None);
        Assert.IsTrue(missingRecord.IsError == true);
        StringAssert.Contains(Text(missingRecord), "No 'opportunity' record found");

        fake.OnRetrieve = (entityName, id, _) => entityName == "teamtemplate"
            ? new Entity("teamtemplate", id) { ["teamtemplatename"] = "Opportunity Access" }
            : new Entity(entityName, id);
        var payload = McpPayload.From(new JsonObject
        {
            ["user_id"] = userId.ToString("D"),
            ["team_template_id"] = templateId.ToString("D")
        });
        var preview = await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
            Bundle(fake, dryRun: true), "opportunity", recordId.ToString("D"), payload, null, CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        StringAssert.Contains(Text(preview), "Would remove user");
        Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());

        var declined = await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
            bundle, "opportunity", recordId.ToString("D"), payload, Decline(), CancellationToken.None);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        StringAssert.Contains(declined.StructuredContent!.Value.GetRawText(), "confirmation_declined");
    }

    [TestMethod]
    public async Task RemoveFromQueue_ValidatesSelectorAndHandlesMissingItem()
    {
        using var fake = new FakeSdkClient();
        var bundle = Bundle(fake);
        var id = Guid.NewGuid();

        var wrongEntity = await RecordMembershipRemoval.RemoveFromQueueAsync(
            bundle, "account", id.ToString("D"), null, CancellationToken.None);
        Assert.IsTrue(wrongEntity.IsError == true);
        StringAssert.Contains(Text(wrongEntity), "operates on 'queueitem'");

        var invalidId = await RecordMembershipRemoval.RemoveFromQueueAsync(
            bundle, "queueitem", "not-a-guid", null, CancellationToken.None);
        Assert.IsTrue(invalidId.IsError == true);
        StringAssert.Contains(Text(invalidId), "record_id must be a non-empty queueitem GUID");

        fake.OnRetrieve = (_, _, _) => null!;
        var missing = await RecordMembershipRemoval.RemoveFromQueueAsync(
            bundle, "queueitem", id.ToString("D"), null, CancellationToken.None);
        Assert.IsTrue(missing.IsError == true);
        StringAssert.Contains(Text(missing), "was not found");
    }

    [TestMethod]
    public async Task RemoveFromQueue_DryRunAndDeclineDoNotMutate()
    {
        using var fake = new FakeSdkClient();
        var queueItemId = Guid.NewGuid();
        var queueId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => new Entity("queueitem", id)
        {
            ["title"] = "Support Case #42",
            ["queueid"] = new EntityReference("queue", queueId) { Name = "Tier 1" },
            ["objectid"] = new EntityReference("incident", Guid.NewGuid())
        };
        fake.OnExecute = _ => throw new AssertFailedException("Dry-run and decline must not execute the removal request.");

        var preview = await RecordMembershipRemoval.RemoveFromQueueAsync(
            Bundle(fake, dryRun: true), "queueitem", queueItemId.ToString("D"), null, CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        StringAssert.Contains(Text(preview), "Would remove queue item 'Support Case #42'");
        Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());

        var declined = await RecordMembershipRemoval.RemoveFromQueueAsync(
            Bundle(fake), "queueitem", queueItemId.ToString("D"), Decline(), CancellationToken.None);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        StringAssert.Contains(declined.StructuredContent!.Value.GetRawText(), "confirmation_declined");
    }

    [TestMethod]
    public async Task RemoveFromQueue_AcceptedConfirmationExecutesRemoval()
    {
        using var fake = new FakeSdkClient();
        var queueItemId = Guid.NewGuid();
        var queueId = Guid.NewGuid();
        OrganizationRequest? executed = null;
        fake.OnRetrieve = (_, id, _) => new Entity("queueitem", id)
        {
            ["queueid"] = new EntityReference("queue", queueId),
            ["objectid"] = new EntityReference("account", Guid.NewGuid())
        };
        fake.OnExecute = request =>
        {
            executed = request;
            return new OrganizationResponse();
        };

        var result = await RecordMembershipRemoval.RemoveFromQueueAsync(
            Bundle(fake), null, queueItemId.ToString("D"), Accept("confirmRemoveFromQueue"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsInstanceOfType<RemoveFromQueueRequest>(executed);
        Assert.AreEqual(queueItemId, ((RemoveFromQueueRequest)executed!).QueueItemId);
        Assert.AreEqual("removed", result.StructuredContent!.Value.GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task RemoveFromAccessTeam_AcceptedConfirmationExecutesRemoval()
    {
        using var fake = new FakeSdkClient();
        var recordId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var templateId = Guid.NewGuid();
        OrganizationRequest? executed = null;
        fake.OnExecute = request =>
        {
            if (request is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { TestMetadata.Entity("opportunity", "Opportunity") } } };
            executed = request;
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (entityName, id, _) => entityName == "teamtemplate"
            ? new Entity("teamtemplate", id) { ["teamtemplatename"] = "Opportunity Access" }
            : new Entity(entityName, id);
        var payload = McpPayload.From(new JsonObject
        {
            ["user_id"] = userId.ToString("D"),
            ["team_template_id"] = templateId.ToString("D")
        });

        var result = await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
            Bundle(fake), "Opportunity", recordId.ToString("D"), payload,
            Accept("confirmRemoveFromAccessTeam"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsInstanceOfType<RemoveUserFromRecordTeamRequest>(executed);
        var request = (RemoveUserFromRecordTeamRequest)executed!;
        Assert.AreEqual("opportunity", request.Record.LogicalName);
        Assert.AreEqual(recordId, request.Record.Id);
        Assert.AreEqual(userId, request.SystemUserId);
        Assert.AreEqual(templateId, request.TeamTemplateId);
        Assert.AreEqual("removed", result.StructuredContent!.Value.GetProperty("status").GetString());
    }
}
