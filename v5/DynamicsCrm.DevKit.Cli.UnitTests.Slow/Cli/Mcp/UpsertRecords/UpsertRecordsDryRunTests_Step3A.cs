#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.UpsertRecords;

/// <summary>
/// Unit tests for DEVKIT-UPSERT-001 (Step 3A):
/// L442.1 (bulk update_only), L442.2 (bulk associate / disassociate), L442.3 (bulk set_state / assign).
/// </summary>
[TestClass]
public sealed class UpsertRecordsDryRunTests_Step3A
{
    // ── L442.1: update_only ─────────────────────────────────────────────────

    [TestMethod]
    public async Task UpdateOnly_ExistingAndMissingRecord_UpdatesOnlySpecifiedFieldAndNeverCallsUpsert()
    {
        using var probe = new BulkBatchProbe();
        var idA1 = Guid.NewGuid();
        var idA2 = Guid.NewGuid();

        probe.OnExecuteMultiple = req =>
        {
            var responses = new ExecuteMultipleResponseItemCollection
            {
                new ExecuteMultipleResponseItem { RequestIndex = 0, Response = new UpdateResponse() },
                new ExecuteMultipleResponseItem
                {
                    RequestIndex = 1,
                    Fault = new OrganizationServiceFault
                    {
                        ErrorCode = unchecked((int)0x80040217),
                        Message = $"account With Id = {idA2:D} Does Not Exist"
                    }
                }
            };
            return new ExecuteMultipleResponse { Results = { ["Responses"] = responses } };
        };

        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{idA1:D}}", "fields": { "name": "Updated A1" } },
            { "id": "{{idA2:D}}", "fields": { "name": "Missing A2" } }
          ]
        }
        """);

        var result = await BulkBatchOperations.UpdateOnlyAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkUpdate"), CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Partial] ");

        // Must NEVER send UpsertRequest or CreateRequest; strictly UpdateRequest with only specified fields.
        Assert.HasCount(1, probe.ExecuteMultipleRequests);
        var batch = probe.ExecuteMultipleRequests[0];
        Assert.IsTrue(batch.Settings.ContinueOnError);
        Assert.IsTrue(batch.Settings.ReturnResponses);
        Assert.AreEqual(0, batch.Requests.OfType<UpsertRequest>().Count());
        Assert.AreEqual(0, batch.Requests.OfType<CreateRequest>().Count());

        var updates = batch.Requests.OfType<UpdateRequest>().ToArray();
        Assert.HasCount(2, updates);

        Assert.AreEqual("account", updates[0].Target.LogicalName);
        Assert.AreEqual(idA1, updates[0].Target.Id);
        Assert.AreEqual(1, updates[0].Target.Attributes.Count);
        Assert.AreEqual("Updated A1", updates[0].Target["name"]);

        Assert.AreEqual(idA2, updates[1].Target.Id);
        Assert.AreEqual(1, updates[1].Target.Attributes.Count);
        Assert.AreEqual("Missing A2", updates[1].Target["name"]);

        var data = Structured(result);
        Assert.AreEqual("partial", data.GetProperty("status").GetString());
        Assert.AreEqual(1, data.GetProperty("succeeded").GetInt32());
        Assert.AreEqual(1, data.GetProperty("failed").GetInt32());
        Assert.IsFalse(data.GetProperty("atomicRollback").GetBoolean());

        var items = data.GetProperty("items");
        Assert.AreEqual(0, items[0].GetProperty("index").GetInt32());
        Assert.AreEqual("updated", items[0].GetProperty("status").GetString());
        Assert.AreEqual(idA1.ToString("D"), items[0].GetProperty("id").GetString());

        Assert.AreEqual(1, items[1].GetProperty("index").GetInt32());
        Assert.AreEqual("error", items[1].GetProperty("status").GetString());
        Assert.AreEqual(idA2.ToString("D"), items[1].GetProperty("id").GetString());
        StringAssert.Contains(items[1].GetProperty("error").GetString()!, "Does Not Exist");
    }

    [TestMethod]
    public async Task UpdateOnly_WithRowVersion_SetsIfRowVersionMatchesConcurrency()
    {
        using var probe = new BulkBatchProbe();
        var id = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{id:D}}", "row_version": "987654", "telephone1": "555-0100" }
          ]
        }
        """);

        var result = await BulkBatchOperations.UpdateOnlyAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkUpdate"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var update = probe.ExecuteMultipleRequests.Single().Requests.Cast<UpdateRequest>().Single();
        Assert.AreEqual(id, update.Target.Id);
        Assert.AreEqual("987654", update.Target.RowVersion);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        Assert.AreEqual(1, update.Target.Attributes.Count);
        Assert.AreEqual("555-0100", update.Target["telephone1"]);
    }

    [TestMethod]
    public async Task UpdateOnly_WithAlternateKey_UsesUpdateRequestWithKeyAttributes()
    {
        using var probe = new BulkBatchProbe();
        var payload = Payload("""
        {
          "records": [
            { "keys": { "accountnumber": "ACC-100" }, "fields": { "name": "Key Updated" } }
          ]
        }
        """);

        var result = await BulkBatchOperations.UpdateOnlyAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkUpdate"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var batch = probe.ExecuteMultipleRequests.Single();
        Assert.AreEqual(0, batch.Requests.OfType<UpsertRequest>().Count());
        var update = batch.Requests.Cast<UpdateRequest>().Single();
        Assert.AreEqual(Guid.Empty, update.Target.Id);
        Assert.AreEqual("ACC-100", update.Target.KeyAttributes["accountnumber"]);
        Assert.AreEqual("Key Updated", update.Target["name"]);
    }

    [TestMethod]
    public async Task UpdateOnly_ProtectedSystemTable_BlockedWithZeroWrites()
    {
        using var probe = new BulkBatchProbe();
        var id = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{id:D}}", "fields": { "friendlyname": "Hacked" } }
          ]
        }
        """);

        var result = await BulkBatchOperations.UpdateOnlyAsync(
            probe.Connection, "solution", payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "solution");
        Assert.HasCount(0, probe.ExecuteMultipleRequests);
    }

    [TestMethod]
    public async Task UpdateOnly_DuplicateTargetsInBatch_RejectedWithZeroWrites()
    {
        using var probe = new BulkBatchProbe();
        var dupId = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{dupId:D}}", "fields": { "name": "First" } },
            { "id": "{{dupId:D}}", "fields": { "name": "Second" } }
          ]
        }
        """);

        var result = await BulkBatchOperations.UpdateOnlyAsync(
            probe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "validation failed");
        Assert.HasCount(0, probe.ExecuteMultipleRequests);
    }

    [TestMethod]
    public async Task UpdateOnly_DryRun_ReturnsPreviewWithZeroWrites()
    {
        using var probe = new BulkBatchProbe(dryRun: true);
        var id = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{id:D}}", "row_version": "42", "fields": { "name": "Dry Run Name" } }
          ]
        }
        """);

        var result = await BulkBatchOperations.UpdateOnlyAsync(
            probe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[DryRun] ");
        var data = Structured(result);
        Assert.AreEqual("not_executed", data.GetProperty("status").GetString());
        Assert.IsFalse(data.GetProperty("executed").GetBoolean());
        Assert.HasCount(0, probe.ExecuteMultipleRequests);
    }

    [TestMethod]
    public async Task UpdateOnly_ConfirmationDeclined_BlockedWithZeroWrites()
    {
        using var probe = new BulkBatchProbe();
        var id = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{id:D}}", "fields": { "name": "Declined" } }
          ]
        }
        """);

        var result = await BulkBatchOperations.UpdateOnlyAsync(
            probe.Connection, "account", payload, DeclineConfirmation(), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Blocked] ");
        Assert.HasCount(0, probe.ExecuteMultipleRequests);
    }

    // ── L442.3: assign ──────────────────────────────────────────────────────

    [TestMethod]
    public async Task Assign_ValidSystemUserAndTeam_SendsOnlyOwnerIdViaUpdateRequest()
    {
        using var probe = new BulkBatchProbe();
        var rec1 = Guid.NewGuid();
        var rec2 = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var teamId = Guid.NewGuid();

        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{rec1:D}}", "owner_id": "{{userId:D}}", "owner_type": "systemuser" },
            { "id": "{{rec2:D}}", "owner_id": "{{teamId:D}}", "owner_type": "team" }
          ]
        }
        """);

        var result = await BulkBatchOperations.AssignAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkAssign"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var updates = probe.ExecuteMultipleRequests.Single().Requests.Cast<UpdateRequest>().ToArray();
        Assert.HasCount(2, updates);

        Assert.AreEqual(1, updates[0].Target.Attributes.Count);
        var owner0 = (EntityReference)updates[0].Target["ownerid"];
        Assert.AreEqual("systemuser", owner0.LogicalName);
        Assert.AreEqual(userId, owner0.Id);

        Assert.AreEqual(1, updates[1].Target.Attributes.Count);
        var owner1 = (EntityReference)updates[1].Target["ownerid"];
        Assert.AreEqual("team", owner1.LogicalName);
        Assert.AreEqual(teamId, owner1.Id);

        var data = Structured(result);
        Assert.AreEqual("succeeded", data.GetProperty("status").GetString());
        Assert.AreEqual(2, data.GetProperty("succeeded").GetInt32());
        Assert.IsFalse(data.GetProperty("atomicRollback").GetBoolean());
    }

    [TestMethod]
    public async Task Assign_InvalidOwnerTypeOrEmptyGuid_RejectedWithZeroWrites()
    {
        using var probe = new BulkBatchProbe();
        var rec1 = Guid.NewGuid();
        var rec2 = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{rec1:D}}", "owner_id": "{{Guid.NewGuid():D}}", "owner_type": "account" },
            { "id": "{{rec2:D}}", "owner_id": "00000000-0000-0000-0000-000000000000", "owner_type": "systemuser" }
          ]
        }
        """);

        var result = await BulkBatchOperations.AssignAsync(
            probe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "validation failed");
        Assert.HasCount(0, probe.ExecuteMultipleRequests);
    }

    [TestMethod]
    public async Task Assign_PartialFailure_ReportsByRequestIndexAndNonAtomicNotice()
    {
        using var probe = new BulkBatchProbe();
        var rec1 = Guid.NewGuid();
        var rec2 = Guid.NewGuid();
        var userId = Guid.NewGuid();

        probe.OnExecuteMultiple = _ => new ExecuteMultipleResponse
        {
            Results =
            {
                ["Responses"] = new ExecuteMultipleResponseItemCollection
                {
                    new ExecuteMultipleResponseItem { RequestIndex = 0, Response = new UpdateResponse() },
                    new ExecuteMultipleResponseItem
                    {
                        RequestIndex = 1,
                        Fault = new OrganizationServiceFault { Message = "Principal user is missing prvAssignAccount privilege." }
                    }
                }
            }
        };

        var payload = Payload($$"""
        {
          "owner_id": "{{userId:D}}",
          "owner_type": "systemuser",
          "records": [
            { "id": "{{rec1:D}}" },
            { "id": "{{rec2:D}}" }
          ]
        }
        """);

        var result = await BulkBatchOperations.AssignAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkAssign"), CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Partial] ");
        var data = Structured(result);
        Assert.AreEqual(1, data.GetProperty("succeeded").GetInt32());
        Assert.AreEqual(1, data.GetProperty("failed").GetInt32());
        Assert.IsFalse(data.GetProperty("atomicRollback").GetBoolean());
        StringAssert.Contains(data.GetProperty("nonAtomicNotice").GetString()!, "Non-atomic");

        var items = data.GetProperty("items");
        Assert.AreEqual("assigned", items[0].GetProperty("status").GetString());
        Assert.AreEqual(0, items[0].GetProperty("requestIndex").GetInt32());
        Assert.AreEqual("error", items[1].GetProperty("status").GetString());
        Assert.AreEqual(1, items[1].GetProperty("requestIndex").GetInt32());
        StringAssert.Contains(items[1].GetProperty("error").GetString()!, "prvAssignAccount");
    }

    [TestMethod]
    public async Task Assign_DryRunAndConfirmationDeclined_NeverWrite()
    {
        var rec = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "dry_run": true,
          "records": [
            { "id": "{{rec:D}}", "owner_id": "{{owner:D}}", "owner_type": "team" }
          ]
        }
        """);

        using var dryProbe = new BulkBatchProbe();
        var dryResult = await BulkBatchOperations.AssignAsync(
            dryProbe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);
        Assert.IsFalse(dryResult.IsError == true, Text(dryResult));
        StringAssert.StartsWith(Text(dryResult), "[DryRun] ");
        Assert.HasCount(0, dryProbe.ExecuteMultipleRequests);

        var livePayload = Payload($$"""
        {
          "records": [
            { "id": "{{rec:D}}", "owner_id": "{{owner:D}}", "owner_type": "team" }
          ]
        }
        """);
        using var declineProbe = new BulkBatchProbe();
        var blocked = await BulkBatchOperations.AssignAsync(
            declineProbe.Connection, "account", livePayload, DeclineConfirmation(), CancellationToken.None);
        Assert.IsFalse(blocked.IsError == true, Text(blocked));
        StringAssert.StartsWith(Text(blocked), "[Blocked] ");
        Assert.HasCount(0, declineProbe.ExecuteMultipleRequests);
    }

    // ── L442.3: set_state ───────────────────────────────────────────────────

    [TestMethod]
    public async Task SetState_ValidTransitions_SendsOnlyStateAndStatusViaUpdateRequest()
    {
        using var probe = new BulkBatchProbe();
        var rec1 = Guid.NewGuid();
        var rec2 = Guid.NewGuid();

        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{rec1:D}}", "statecode": 1, "statuscode": 2 },
            { "id": "{{rec2:D}}", "statecode": 0 }
          ]
        }
        """);

        var result = await BulkBatchOperations.SetStateAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkSetState"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var updates = probe.ExecuteMultipleRequests.Single().Requests.Cast<UpdateRequest>().ToArray();
        Assert.HasCount(2, updates);

        Assert.AreEqual(2, updates[0].Target.Attributes.Count);
        Assert.AreEqual(1, ((OptionSetValue)updates[0].Target["statecode"]).Value);
        Assert.AreEqual(2, ((OptionSetValue)updates[0].Target["statuscode"]).Value);

        Assert.AreEqual(1, updates[1].Target.Attributes.Count);
        Assert.AreEqual(0, ((OptionSetValue)updates[1].Target["statecode"]).Value);

        var data = Structured(result);
        Assert.AreEqual("succeeded", data.GetProperty("status").GetString());
        Assert.IsTrue(data.GetProperty("distinctFromUpsertStateUpdate").GetBoolean());
        Assert.IsFalse(data.GetProperty("atomicRollback").GetBoolean());
    }

    [TestMethod]
    public async Task SetState_InvalidStateOrMismatchedStatus_RejectedWithZeroWrites()
    {
        using var probe = new BulkBatchProbe();
        var rec1 = Guid.NewGuid();
        var rec2 = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{rec1:D}}", "statecode": -1 },
            { "id": "{{rec2:D}}", "statecode": 0, "statuscode": 2 }
          ]
        }
        """);

        var result = await BulkBatchOperations.SetStateAsync(
            probe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "validation failed");
        Assert.HasCount(0, probe.ExecuteMultipleRequests);
    }

    [TestMethod]
    public async Task SetState_PartialFailure_ReportsByRequestIndexWithoutRollbackPromise()
    {
        using var probe = new BulkBatchProbe();
        var rec1 = Guid.NewGuid();
        var rec2 = Guid.NewGuid();

        probe.OnExecuteMultiple = _ => new ExecuteMultipleResponse
        {
            Results =
            {
                ["Responses"] = new ExecuteMultipleResponseItemCollection
                {
                    new ExecuteMultipleResponseItem { RequestIndex = 0, Response = new UpdateResponse() },
                    new ExecuteMultipleResponseItem
                    {
                        RequestIndex = 1,
                        Fault = new OrganizationServiceFault { Message = "State transition is not valid for current status." }
                    }
                }
            }
        };

        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{rec1:D}}", "statecode": 1, "statuscode": 2 },
            { "id": "{{rec2:D}}", "statecode": 1, "statuscode": 2 }
          ]
        }
        """);

        var result = await BulkBatchOperations.SetStateAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkSetState"), CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Partial] ");
        StringAssert.Contains(Text(result), "no rollback");
        var data = Structured(result);
        Assert.AreEqual(1, data.GetProperty("succeeded").GetInt32());
        Assert.AreEqual(1, data.GetProperty("failed").GetInt32());
        Assert.IsFalse(data.GetProperty("atomicRollback").GetBoolean());
        Assert.AreEqual("updated", data.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.AreEqual("error", data.GetProperty("items")[1].GetProperty("status").GetString());
        Assert.AreEqual(1, data.GetProperty("items")[1].GetProperty("requestIndex").GetInt32());
    }

    [TestMethod]
    public async Task SetState_DryRunAndProtectedTable_ZeroWrites()
    {
        var rec = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "records": [
            { "id": "{{rec:D}}", "statecode": 1, "statuscode": 2 }
          ]
        }
        """);

        using var dryProbe = new BulkBatchProbe(dryRun: true);
        var dryResult = await BulkBatchOperations.SetStateAsync(
            dryProbe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);
        Assert.IsFalse(dryResult.IsError == true, Text(dryResult));
        StringAssert.StartsWith(Text(dryResult), "[DryRun] ");
        Assert.HasCount(0, dryProbe.ExecuteMultipleRequests);

        using var protectedProbe = new BulkBatchProbe();
        var protectedResult = await BulkBatchOperations.SetStateAsync(
            protectedProbe.Connection, "solution", payload, UnexpectedConfirmation, CancellationToken.None);
        Assert.IsTrue(protectedResult.IsError == true, Text(protectedResult));
        Assert.HasCount(0, protectedProbe.ExecuteMultipleRequests);
    }

    // ── L442.2: associate & disassociate ────────────────────────────────────

    [TestMethod]
    public async Task Associate_BidirectionalSelfReferencingWithPrimaryEntityRole_SendsAssociateRequests()
    {
        using var probe = new BulkBatchProbe();
        var a1 = Guid.NewGuid();
        var a2 = Guid.NewGuid();

        var payload = Payload($$"""
        {
          "items": [
            {
              "entity": "account",
              "id": "{{a1:D}}",
              "relationship": "new_account_account_partners",
              "related_entity": "account",
              "related_id": "{{a2:D}}",
              "primary_entity_role": "Referencing"
            },
            {
              "entity": "account",
              "id": "{{a2:D}}",
              "relationship": "new_account_account_partners",
              "related_entity": "account",
              "related_id": "{{a1:D}}",
              "primary_entity_role": "Referenced"
            }
          ]
        }
        """);

        var result = await BulkBatchOperations.AssociateAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkAssociate"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var reqs = probe.ExecuteMultipleRequests.Single().Requests.Cast<AssociateRequest>().ToArray();
        Assert.HasCount(2, reqs);

        Assert.AreEqual(a1, reqs[0].Target.Id);
        Assert.AreEqual("new_account_account_partners", reqs[0].Relationship.SchemaName);
        Assert.AreEqual(EntityRole.Referencing, reqs[0].Relationship.PrimaryEntityRole);
        Assert.AreEqual(a2, reqs[0].RelatedEntities.Single().Id);

        Assert.AreEqual(a2, reqs[1].Target.Id);
        Assert.AreEqual(EntityRole.Referenced, reqs[1].Relationship.PrimaryEntityRole);
        Assert.AreEqual(a1, reqs[1].RelatedEntities.Single().Id);
    }

    [TestMethod]
    public async Task Disassociate_MultipleRelatedIds_SendsDisassociateRequest()
    {
        using var probe = new BulkBatchProbe();
        var accountId = Guid.NewGuid();
        var contact1 = Guid.NewGuid();
        var contact2 = Guid.NewGuid();

        var payload = Payload($$"""
        {
          "relationship": "contact_customer_accounts",
          "related_entity": "contact",
          "items": [
            { "id": "{{accountId:D}}", "related_ids": ["{{contact1:D}}", "{{contact2:D}}"] }
          ]
        }
        """);

        var result = await BulkBatchOperations.DisassociateAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkDisassociate"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var req = probe.ExecuteMultipleRequests.Single().Requests.Cast<DisassociateRequest>().Single();
        Assert.AreEqual("account", req.Target.LogicalName);
        Assert.AreEqual(accountId, req.Target.Id);
        Assert.AreEqual("contact_customer_accounts", req.Relationship.SchemaName);
        Assert.AreEqual(2, req.RelatedEntities.Count);
        Assert.AreEqual(contact1, req.RelatedEntities[0].Id);
        Assert.AreEqual(contact2, req.RelatedEntities[1].Id);
    }

    [TestMethod]
    public async Task Associate_DuplicateLinkOnOneRow_IsolatesErrorAndPreservesOtherRows()
    {
        using var probe = new BulkBatchProbe();
        var a1 = Guid.NewGuid();
        var a2 = Guid.NewGuid();
        var a3 = Guid.NewGuid();
        var c1 = Guid.NewGuid();

        probe.OnExecuteMultiple = _ => new ExecuteMultipleResponse
        {
            Results =
            {
                ["Responses"] = new ExecuteMultipleResponseItemCollection
                {
                    new ExecuteMultipleResponseItem { RequestIndex = 0, Response = new AssociateResponse() },
                    new ExecuteMultipleResponseItem
                    {
                        RequestIndex = 1,
                        Fault = new OrganizationServiceFault { Message = "Cannot insert duplicate key." }
                    },
                    new ExecuteMultipleResponseItem { RequestIndex = 2, Response = new AssociateResponse() }
                }
            }
        };

        var payload = Payload($$"""
        {
          "relationship": "new_account_contact",
          "related_entity": "contact",
          "items": [
            { "id": "{{a1:D}}", "related_id": "{{c1:D}}" },
            { "id": "{{a2:D}}", "related_id": "{{c1:D}}" },
            { "id": "{{a3:D}}", "related_id": "{{c1:D}}" }
          ]
        }
        """);

        var result = await BulkBatchOperations.AssociateAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmBulkAssociate"), CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Partial] ");
        var data = Structured(result);
        Assert.AreEqual(2, data.GetProperty("succeeded").GetInt32());
        Assert.AreEqual(1, data.GetProperty("failed").GetInt32());

        var items = data.GetProperty("items");
        Assert.AreEqual("associated", items[0].GetProperty("status").GetString());
        Assert.AreEqual("error", items[1].GetProperty("status").GetString());
        StringAssert.Contains(items[1].GetProperty("error").GetString()!, "duplicate key");
        Assert.AreEqual("associated", items[2].GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task Associate_ProtectedTableOnRelatedSide_BlockedWithZeroWrites()
    {
        using var probe = new BulkBatchProbe();
        var payload = Payload($$"""
        {
          "items": [
            {
              "entity": "account",
              "id": "{{Guid.NewGuid():D}}",
              "relationship": "account_role_rel",
              "related_entity": "role",
              "related_id": "{{Guid.NewGuid():D}}"
            }
          ]
        }
        """);

        var result = await BulkBatchOperations.AssociateAsync(
            probe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "role");
        Assert.HasCount(0, probe.ExecuteMultipleRequests);
    }

    [TestMethod]
    public async Task AssociateAndDisassociate_DryRun_ZeroWrites()
    {
        using var probe = new BulkBatchProbe(dryRun: true);
        var payload = Payload($$"""
        {
          "relationship": "new_account_contact",
          "related_entity": "contact",
          "items": [
            { "id": "{{Guid.NewGuid():D}}", "related_id": "{{Guid.NewGuid():D}}" }
          ]
        }
        """);

        var assoc = await BulkBatchOperations.AssociateAsync(
            probe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);
        Assert.IsFalse(assoc.IsError == true, Text(assoc));
        StringAssert.StartsWith(Text(assoc), "[DryRun] ");

        var disassoc = await BulkBatchOperations.DisassociateAsync(
            probe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);
        Assert.IsFalse(disassoc.IsError == true, Text(disassoc));
        StringAssert.StartsWith(Text(disassoc), "[DryRun] ");

        Assert.HasCount(0, probe.ExecuteMultipleRequests);
    }

    // ── Helpers & Probe ─────────────────────────────────────────────────────

    private static McpPayload Payload(string json) =>
        McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static JsonElement Structured(CallToolResult result) =>
        result.StructuredContent!.Value;

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(item => item.Text));

    private static Task<ElicitResult> UnexpectedConfirmation(ElicitRequestParams _, CancellationToken __) =>
        throw new AssertFailedException("Confirmation should not be requested in this path.");

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptConfirmation(string field) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [field] = JsonSerializer.SerializeToElement(true)
            }
        });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> DeclineConfirmation() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private sealed class BulkBatchProbe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly Dictionary<string, EntityMetadata> _entities;

        internal ConnectionBundle Connection { get; }
        internal List<ExecuteMultipleRequest> ExecuteMultipleRequests { get; } = [];
        internal Func<ExecuteMultipleRequest, ExecuteMultipleResponse>? OnExecuteMultiple { get; set; }

        internal BulkBatchProbe(bool dryRun = false)
        {
            _fake.CloneReturnsNull = true;
            Connection = new ConnectionBundle("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client, new TestConnectionInfo(), null, null);

            var stateAttr = new StateAttributeMetadata
            {
                OptionSet = new OptionSetMetadata(new OptionMetadataCollection
                {
                    MakeStateOption(0, "Active", defaultStatus: 1),
                    MakeStateOption(1, "Inactive", defaultStatus: 2)
                })
            };
            SetAttrProp(stateAttr, nameof(AttributeMetadata.LogicalName), "statecode");
            SetAttrProp(stateAttr, nameof(AttributeMetadata.SchemaName), "StateCode");
            SetAttrProp(stateAttr, nameof(AttributeMetadata.AttributeType), (AttributeTypeCode?)AttributeTypeCode.State);

            var statusAttr = new StatusAttributeMetadata
            {
                OptionSet = new OptionSetMetadata(new OptionMetadataCollection
                {
                    MakeStatusOption(1, "Active", state: 0),
                    MakeStatusOption(2, "Inactive", state: 1)
                })
            };
            SetAttrProp(statusAttr, nameof(AttributeMetadata.LogicalName), "statuscode");
            SetAttrProp(statusAttr, nameof(AttributeMetadata.SchemaName), "StatusCode");
            SetAttrProp(statusAttr, nameof(AttributeMetadata.AttributeType), (AttributeTypeCode?)AttributeTypeCode.Status);

            var accountMeta = TestMetadata.Entity("account", "Account",
                TestMetadata.String("name", "Account Name"),
                TestMetadata.String("telephone1", "Main Phone"),
                TestMetadata.String("accountnumber", "Account Number"),
                stateAttr,
                statusAttr);

            var contactMeta = TestMetadata.Entity("contact", "Contact",
                TestMetadata.String("fullname", "Full Name"));

            var solutionMeta = TestMetadata.Entity("solution", "Solution",
                TestMetadata.String("friendlyname", "Friendly Name"));

            var roleMeta = TestMetadata.Entity("role", "Security Role",
                TestMetadata.String("name", "Name"));

            _entities = new Dictionary<string, EntityMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["account"] = accountMeta,
                ["contact"] = contactMeta,
                ["solution"] = solutionMeta,
                ["role"] = roleMeta
            };

            _fake.OnExecute = request => request switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
                {
                    Results = { ["EntityMetadata"] = _entities.Values.ToArray() }
                },
                RetrieveEntityRequest r => new RetrieveEntityResponse
                {
                    Results = { ["EntityMetadata"] = _entities[r.LogicalName] }
                },
                ExecuteMultipleRequest em => HandleExecuteMultiple(em),
                _ => throw new InvalidOperationException($"Unexpected SDK request '{request.RequestName}'.")
            };
        }

        private ExecuteMultipleResponse HandleExecuteMultiple(ExecuteMultipleRequest req)
        {
            ExecuteMultipleRequests.Add(req);
            if (OnExecuteMultiple != null)
                return OnExecuteMultiple(req);

            var responses = new ExecuteMultipleResponseItemCollection();
            for (var i = 0; i < req.Requests.Count; i++)
            {
                OrganizationResponse childResp = req.Requests[i] switch
                {
                    AssociateRequest => new AssociateResponse(),
                    DisassociateRequest => new DisassociateResponse(),
                    _ => new UpdateResponse()
                };
                responses.Add(new ExecuteMultipleResponseItem
                {
                    RequestIndex = i,
                    Response = childResp
                });
            }
            return new ExecuteMultipleResponse { Results = { ["Responses"] = responses } };
        }

        private static StateOptionMetadata MakeStateOption(int value, string label, int defaultStatus)
        {
            var opt = new StateOptionMetadata
            {
                Value = value,
                Label = new Label(new LocalizedLabel(label, 1033), new[] { new LocalizedLabel(label, 1033) }),
                DefaultStatus = defaultStatus
            };
            return opt;
        }

        private static StatusOptionMetadata MakeStatusOption(int value, string label, int state)
        {
            var opt = new StatusOptionMetadata
            {
                Value = value,
                Label = new Label(new LocalizedLabel(label, 1033), new[] { new LocalizedLabel(label, 1033) }),
                State = state
            };
            return opt;
        }

        private static void SetAttrProp(AttributeMetadata attr, string name, object? value) =>
            typeof(AttributeMetadata).GetProperty(name, BindingFlags.Public | BindingFlags.Instance)!.SetValue(attr, value);

        public void Dispose() => _fake.Dispose();
    }

    private sealed class TestConnectionInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://example.crm.dynamics.com");
        public string ConnectedOrgFriendlyName => "Example";
        public string ConnectedOrgUniqueName => "example";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}
