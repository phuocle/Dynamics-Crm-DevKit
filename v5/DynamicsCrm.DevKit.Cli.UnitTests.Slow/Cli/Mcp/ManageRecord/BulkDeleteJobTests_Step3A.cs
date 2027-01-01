#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageRecord;

/// <summary>
/// Unit tests for DEVKIT-DELETE-001 (Step 3A):
/// L454.3 (bulk count), L581.2 (schedule_delete / list_schedules / cancel_schedule), L442.4 (bounded atomic transaction).
/// </summary>
[TestClass]
public sealed class BulkDeleteJobTests_Step3A
{
    private const string ValidFetchFilter =
        "<fetch><entity name='account'><filter><condition attribute='statecode' operator='eq' value='1' /></filter></entity></fetch>";

    // ── L454.3: count ───────────────────────────────────────────────────────

    [TestMethod]
    public void Count_MultipleTables_ReturnsSnapshotCountsWithFreshnessNoteAndZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        probe.TotalCounts["account"] = 1200;
        probe.TotalCounts["contact"] = 4500;

        var payload = Payload("""{ "entities": ["account", "contact"] }""");
        var result = BulkScheduleAndTransactionOperations.Count(probe.Connection, null, payload);

        Assert.IsFalse(result.IsError == true, Text(result));
        var data = Structured(result);
        Assert.AreEqual("succeeded", data.GetProperty("status").GetString());
        Assert.IsTrue(data.GetProperty("readOnly").GetBoolean());
        Assert.AreEqual(nameof(RetrieveTotalRecordCountRequest), data.GetProperty("source").GetString());
        Assert.AreEqual(1200L, data.GetProperty("byEntity").GetProperty("account").GetInt64());
        Assert.AreEqual(4500L, data.GetProperty("byEntity").GetProperty("contact").GetInt64());
        StringAssert.Contains(data.GetProperty("freshnessNote").GetString()!, "cached/snapshot");
        Assert.HasCount(1, probe.CountRequests);
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public void Count_EmptyEntityList_RejectedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        var result = BulkScheduleAndTransactionOperations.Count(probe.Connection, null, Payload("""{ "entities": [] }"""));

        Assert.IsTrue(result.IsError == true, Text(result));
        Assert.HasCount(0, probe.CountRequests);
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    // ── L581.2: schedule_delete ─────────────────────────────────────────────

    [TestMethod]
    public async Task ScheduleDelete_ValidRecurringWithTimezoneConversion_PreviewsAndSubmitsUtcBulkDeleteRequest()
    {
        using var probe = new DeleteStep3AProbe { PreviewCount = 42 };
        var payload = Payload($$"""
        {
          "fetchxml": "{{ValidFetchFilter}}",
          "recurrence_pattern": "freq=daily;interval=1",
          "start_date_time": "2026-06-15T09:00:00",
          "time_zone": "Asia/Ho_Chi_Minh",
          "job_name": "Nightly Inactive Account Cleanup",
          "send_email": false
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
            probe.Connection, "account", payload, AcceptConfirmation("confirmScheduleDelete"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var data = Structured(result);
        Assert.AreEqual("scheduled", data.GetProperty("status").GetString());
        Assert.AreEqual(probe.ScheduledJobId, data.GetProperty("jobId").GetGuid());
        Assert.AreEqual("FREQ=DAILY;INTERVAL=1;", data.GetProperty("recurrencePattern").GetString());
        Assert.AreEqual(42, data.GetProperty("estimatedCount").GetInt32());

        Assert.HasCount(1, probe.BulkDeleteRequests);
        var req = probe.BulkDeleteRequests[0];
        Assert.AreEqual("FREQ=DAILY;INTERVAL=1;", req.RecurrencePattern);
        Assert.AreEqual("Nightly Inactive Account Cleanup", req.JobName);
        Assert.IsFalse(req.SendEmailNotification);
        // 09:00 Asia/Ho_Chi_Minh (UTC+7) == 02:00 UTC
        Assert.AreEqual(new DateTime(2026, 6, 15, 2, 0, 0, DateTimeKind.Utc), req.StartDateTime);
        Assert.AreEqual(DateTimeKind.Utc, req.StartDateTime.Kind);
    }

    [TestMethod]
    public async Task ScheduleDelete_EmptyOrUnfilteredQuery_RejectedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();

        var missingFilter = await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
            probe.Connection, "account",
            Payload("""{ "recurrence_pattern": "FREQ=DAILY;INTERVAL=1;" }"""),
            UnexpectedConfirmation, CancellationToken.None);
        Assert.IsTrue(missingFilter.IsError == true, Text(missingFilter));

        var unfilteredFetch = await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
            probe.Connection, "account",
            Payload("""{ "fetchxml": "<fetch><entity name='account'></entity></fetch>", "recurrence_pattern": "FREQ=DAILY;INTERVAL=1;" }"""),
            UnexpectedConfirmation, CancellationToken.None);
        Assert.IsTrue(unfilteredFetch.IsError == true, Text(unfilteredFetch));
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task ScheduleDelete_InvalidRecurrenceOrTimezone_RejectedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();

        var badFreq = await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
            probe.Connection, "account",
            Payload($$"""{ "fetchxml": "{{ValidFetchFilter}}", "recurrence_pattern": "FREQ=MINUTELY;INTERVAL=1;" }"""),
            UnexpectedConfirmation, CancellationToken.None);
        Assert.IsTrue(badFreq.IsError == true, Text(badFreq));

        var badTz = await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
            probe.Connection, "account",
            Payload($$"""{ "fetchxml": "{{ValidFetchFilter}}", "recurrence_pattern": "FREQ=DAILY;INTERVAL=1;", "start_date_time": "2026-06-15T09:00:00", "time_zone": "Not/A_Real_Zone" }"""),
            UnexpectedConfirmation, CancellationToken.None);
        Assert.IsTrue(badTz.IsError == true, Text(badTz));
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task ScheduleDelete_DuplicateActiveSchedule_BlockedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        var existingJobId = Guid.NewGuid();
        probe.ExistingBulkDeleteRows.Add(new Entity("bulkdeleteoperation", Guid.NewGuid())
        {
            ["asyncoperationid"] = new EntityReference("asyncoperation", existingJobId),
            ["name"] = "Existing Inactive Cleanup",
            ["isrecurring"] = true,
            ["statecode"] = new OptionSetValue(0),
            ["orderedquerysetxml"] = ValidFetchFilter
        });
        probe.ExistingAsyncOpRows.Add(new Entity("asyncoperation", existingJobId)
        {
            ["name"] = "Existing Inactive Cleanup",
            ["recurrencepattern"] = "FREQ=DAILY;INTERVAL=1;",
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(10)
        });

        var payload = Payload($$"""
        {
          "fetchxml": "{{ValidFetchFilter}}",
          "recurrence_pattern": "FREQ=WEEKLY;INTERVAL=1;",
          "job_name": "Different Name Same Filter"
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
            probe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "already exists");
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task ScheduleDelete_ProtectedSystemTable_BlockedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        var payload = Payload("""
        {
          "fetchxml": "<fetch><entity name='solution'><filter><condition attribute='ismanaged' operator='eq' value='0' /></filter></entity></fetch>",
          "recurrence_pattern": "FREQ=DAILY;INTERVAL=1;"
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
            probe.Connection, "solution", payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "solution");
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task ScheduleDelete_DryRunAndConfirmationDeclined_ZeroWrites()
    {
        var payload = Payload($$"""
        {
          "fetchxml": "{{ValidFetchFilter}}",
          "recurrence_pattern": "FREQ=DAILY;INTERVAL=1;",
          "start_date_time": "2026-06-15T02:00:00Z"
        }
        """);

        using var dryProbe = new DeleteStep3AProbe(dryRun: true);
        var dryResult = await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
            dryProbe.Connection, "account", payload, UnexpectedConfirmation, CancellationToken.None);
        Assert.IsFalse(dryResult.IsError == true, Text(dryResult));
        StringAssert.StartsWith(Text(dryResult), "[DryRun] ");
        Assert.AreEqual(0, dryProbe.WriteRequestCount);

        using var declineProbe = new DeleteStep3AProbe();
        var blocked = await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
            declineProbe.Connection, "account", payload, DeclineConfirmation(), CancellationToken.None);
        Assert.IsFalse(blocked.IsError == true, Text(blocked));
        StringAssert.StartsWith(Text(blocked), "[Blocked] ");
        Assert.AreEqual(0, declineProbe.WriteRequestCount);
    }

    // ── L581.2: list_schedules ──────────────────────────────────────────────

    [TestMethod]
    public void ListSchedules_ReadsBulkDeleteAndAsyncOperation_ReturnsRecurringOnlyWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        var recurringId = Guid.NewGuid();
        var oneTimeId = Guid.NewGuid();

        probe.ExistingBulkDeleteRows.Add(new Entity("bulkdeleteoperation", Guid.NewGuid())
        {
            ["asyncoperationid"] = new EntityReference("asyncoperation", recurringId),
            ["name"] = "Weekly Account Purge",
            ["isrecurring"] = true,
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(10),
            ["orderedquerysetxml"] = ValidFetchFilter,
            ["nextrun"] = new DateTime(2026, 6, 20, 2, 0, 0, DateTimeKind.Utc)
        });
        probe.ExistingBulkDeleteRows.Add(new Entity("bulkdeleteoperation", Guid.NewGuid())
        {
            ["asyncoperationid"] = new EntityReference("asyncoperation", oneTimeId),
            ["name"] = "One-Time Delete",
            ["isrecurring"] = false,
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(10)
        });
        probe.ExistingAsyncOpRows.Add(new Entity("asyncoperation", recurringId)
        {
            ["name"] = "Weekly Account Purge",
            ["recurrencepattern"] = "FREQ=WEEKLY;INTERVAL=1;",
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(10)
        });

        var result = BulkScheduleAndTransactionOperations.ListSchedules(probe.Connection, "account", Payload("{}"));

        Assert.IsFalse(result.IsError == true, Text(result));
        var data = Structured(result);
        Assert.IsTrue(data.GetProperty("readOnly").GetBoolean());
        Assert.AreEqual(1, data.GetProperty("count").GetInt32());
        var first = data.GetProperty("schedules")[0];
        Assert.AreEqual(recurringId, first.GetProperty("jobId").GetGuid());
        Assert.AreEqual("FREQ=WEEKLY;INTERVAL=1;", first.GetProperty("recurrencePattern").GetString());
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    // ── L581.2: cancel_schedule ─────────────────────────────────────────────

    [TestMethod]
    public async Task CancelSchedule_OpenJob_CancelsViaUpdateRequestNeverDeleteAndNotesNoRecovery()
    {
        using var probe = new DeleteStep3AProbe();
        var jobId = Guid.NewGuid();
        probe.AsyncOpsById[jobId] = new Entity("asyncoperation", jobId)
        {
            ["name"] = "Weekly Account Purge",
            ["operationtype"] = new OptionSetValue(13),
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(10),
            ["recurrencepattern"] = "FREQ=WEEKLY;INTERVAL=1;"
        };

        var result = await BulkScheduleAndTransactionOperations.CancelScheduleAsync(
            probe.Connection, null, Payload($$"""{ "job_id": "{{jobId:D}}" }"""),
            AcceptConfirmation("confirmCancelSchedule"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var data = Structured(result);
        Assert.AreEqual("canceled", data.GetProperty("status").GetString());
        Assert.AreEqual(3, data.GetProperty("stateCode").GetInt32());
        Assert.AreEqual(32, data.GetProperty("statusCode").GetInt32());
        StringAssert.Contains(data.GetProperty("dataRecoveryNote").GetString()!, "NOT restore");

        // Strictly UpdateRequest on asyncoperation; NEVER DeleteRequest.
        Assert.HasCount(0, probe.DeleteRequests);
        var update = probe.UpdateRequests.Single();
        Assert.AreEqual("asyncoperation", update.Target.LogicalName);
        Assert.AreEqual(jobId, update.Target.Id);
        Assert.AreEqual(3, ((OptionSetValue)update.Target["statecode"]).Value);
        Assert.AreEqual(32, ((OptionSetValue)update.Target["statuscode"]).Value);
    }

    [TestMethod]
    public async Task CancelSchedule_AlreadyCompletedOrCanceled_RejectedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        var jobId = Guid.NewGuid();
        probe.AsyncOpsById[jobId] = new Entity("asyncoperation", jobId)
        {
            ["name"] = "Already Done",
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(32)
        };

        var result = await BulkScheduleAndTransactionOperations.CancelScheduleAsync(
            probe.Connection, jobId.ToString("D"), Payload("{}"),
            UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "cannot be canceled");
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task CancelSchedule_DryRunAndConfirmationDeclined_ZeroWrites()
    {
        var jobId = Guid.NewGuid();
        var asyncOp = new Entity("asyncoperation", jobId)
        {
            ["name"] = "Open Schedule",
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(10)
        };

        using var dryProbe = new DeleteStep3AProbe(dryRun: true);
        dryProbe.AsyncOpsById[jobId] = asyncOp;
        var dry = await BulkScheduleAndTransactionOperations.CancelScheduleAsync(
            dryProbe.Connection, jobId.ToString("D"), Payload("{}"), UnexpectedConfirmation, CancellationToken.None);
        Assert.IsFalse(dry.IsError == true, Text(dry));
        StringAssert.StartsWith(Text(dry), "[DryRun] ");
        Assert.AreEqual(0, dryProbe.WriteRequestCount);

        using var declineProbe = new DeleteStep3AProbe();
        declineProbe.AsyncOpsById[jobId] = asyncOp;
        var blocked = await BulkScheduleAndTransactionOperations.CancelScheduleAsync(
            declineProbe.Connection, jobId.ToString("D"), Payload("{}"), DeclineConfirmation(), CancellationToken.None);
        Assert.IsFalse(blocked.IsError == true, Text(blocked));
        StringAssert.StartsWith(Text(blocked), "[Blocked] ");
        Assert.AreEqual(0, declineProbe.WriteRequestCount);
    }

    // ── L442.4: transaction ─────────────────────────────────────────────────

    [TestMethod]
    public async Task Transaction_SecondOperationOnProtectedTable_RejectsEntireBatchBeforeFirstWrite()
    {
        using var probe = new DeleteStep3AProbe();
        var solId = Guid.NewGuid();

        var payload = Payload($$"""
        {
          "operations": [
            { "operation": "create", "entity": "account", "fields": { "name": "Valid First Op" } },
            { "operation": "update", "entity": "solution", "id": "{{solId:D}}", "fields": { "friendlyname": "Blocked Second Op" } }
          ]
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.TransactionAsync(
            probe.Connection, payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "0 writes");
        Assert.HasCount(0, probe.TransactionRequests);
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task Transaction_MultiTableCreateUpdateAssociate_CommitsInSingleExecuteTransactionRequest()
    {
        using var probe = new DeleteStep3AProbe();
        var existingAccountId = Guid.NewGuid();
        var contactId = Guid.NewGuid();

        var payload = Payload($$"""
        {
          "operations": [
            { "operation": "create", "entity": "account", "fields": { "name": "New Co" } },
            { "operation": "update", "entity": "account", "id": "{{existingAccountId:D}}", "fields": { "name": "Updated Co" } },
            {
              "operation": "associate",
              "entity": "account",
              "id": "{{existingAccountId:D}}",
              "relationship": "contact_customer_accounts",
              "related_entity": "contact",
              "related_id": "{{contactId:D}}"
            }
          ]
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.TransactionAsync(
            probe.Connection, payload, AcceptConfirmation("confirmTransaction"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var data = Structured(result);
        Assert.AreEqual("committed", data.GetProperty("status").GetString());
        Assert.AreEqual(3, data.GetProperty("operationCount").GetInt32());
        Assert.IsFalse(data.GetProperty("rolledBack").GetBoolean());

        Assert.HasCount(1, probe.TransactionRequests);
        var tx = probe.TransactionRequests[0];
        Assert.IsTrue(tx.ReturnResponses);
        Assert.AreEqual(3, tx.Requests.Count);
        Assert.IsInstanceOfType<CreateRequest>(tx.Requests[0]);
        Assert.IsInstanceOfType<UpdateRequest>(tx.Requests[1]);
        Assert.IsInstanceOfType<AssociateRequest>(tx.Requests[2]);
    }

    [TestMethod]
    public async Task Transaction_ElasticTableByMetadataOrKnownName_RejectedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        var id = Guid.NewGuid();

        // 1) Known Elastic table 'flowrun'
        var knownElastic = await BulkScheduleAndTransactionOperations.TransactionAsync(
            probe.Connection,
            Payload($$"""{ "operations": [ { "operation": "delete", "entity": "flowrun", "id": "{{id:D}}" } ] }"""),
            UnexpectedConfirmation, CancellationToken.None);
        Assert.IsTrue(knownElastic.IsError == true, Text(knownElastic));

        // 2) Custom Elastic table detected via metadata TableType="Elastic" / ElasticDataProviderId
        var customElastic = await BulkScheduleAndTransactionOperations.TransactionAsync(
            probe.Connection,
            Payload($$"""{ "operations": [ { "operation": "create", "entity": "new_elasticevent", "fields": { "name": "E1" } } ] }"""),
            UnexpectedConfirmation, CancellationToken.None);
        Assert.IsTrue(customElastic.IsError == true, Text(customElastic));
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task Transaction_VirtualExternalProviderTable_RejectedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        var payload = Payload("""
        {
          "operations": [
            { "operation": "create", "entity": "new_virtualorder", "fields": { "name": "V1" } }
          ]
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.TransactionAsync(
            probe.Connection, payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task Transaction_DisallowedOperationOrNestedBatch_RejectedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        var payload = Payload("""
        {
          "operations": [
            { "operation": "execute_multiple", "entity": "account" },
            { "operation": "bulk_delete", "entity": "account" }
          ]
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.TransactionAsync(
            probe.Connection, payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task Transaction_DuplicateAssociateLink_RejectedWithZeroWrites()
    {
        using var probe = new DeleteStep3AProbe();
        var accountId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var payload = Payload($$"""
        {
          "operations": [
            { "operation": "associate", "entity": "account", "id": "{{accountId:D}}", "relationship": "new_acct_contact", "related_entity": "contact", "related_id": "{{contactId:D}}" },
            { "operation": "associate", "entity": "account", "id": "{{accountId:D}}", "relationship": "new_acct_contact", "related_entity": "contact", "related_id": "{{contactId:D}}" }
          ]
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.TransactionAsync(
            probe.Connection, payload, UnexpectedConfirmation, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        Assert.AreEqual(0, probe.WriteRequestCount);
    }

    [TestMethod]
    public async Task Transaction_FaultedRequestIndex_ReportsRollbackAndExternalSideEffectsWarning()
    {
        using var probe = new DeleteStep3AProbe();
        var accountId = Guid.NewGuid();

        probe.OnExecuteTransaction = _ =>
        {
            var fault = new ExecuteTransactionFault
            {
                FaultedRequestIndex = 1,
                ErrorCode = unchecked((int)0x80040217),
                Message = $"account With Id = {accountId:D} Does Not Exist"
            };
            throw new FaultException<OrganizationServiceFault>(fault, new FaultReason(fault.Message));
        };

        var payload = Payload($$"""
        {
          "operations": [
            { "operation": "create", "entity": "account", "fields": { "name": "Will Rollback" } },
            { "operation": "update", "entity": "account", "id": "{{accountId:D}}", "fields": { "name": "Fails Here" } }
          ]
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.TransactionAsync(
            probe.Connection, payload, AcceptConfirmation("confirmTransaction"), CancellationToken.None);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Failed] ");
        var data = Structured(result);
        Assert.AreEqual("rolled_back", data.GetProperty("status").GetString());
        Assert.IsTrue(data.GetProperty("rolledBack").GetBoolean());
        Assert.AreEqual(1, data.GetProperty("faultedRequestIndex").GetInt32());
        Assert.AreEqual("update", data.GetProperty("faultedOperation").GetProperty("operation").GetString());
        StringAssert.Contains(data.GetProperty("externalSideEffectsWarning").GetString()!, "external side effects");
    }

    [TestMethod]
    public async Task Transaction_WithRowVersion_SetsIfRowVersionMatchesOnUpdateAndDelete()
    {
        using var probe = new DeleteStep3AProbe();
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();

        var payload = Payload($$"""
        {
          "operations": [
            { "operation": "update", "entity": "account", "id": "{{id1:D}}", "row_version": "111", "fields": { "name": "Versioned" } },
            { "operation": "delete", "entity": "account", "id": "{{id2:D}}", "row_version": "222" }
          ]
        }
        """);

        var result = await BulkScheduleAndTransactionOperations.TransactionAsync(
            probe.Connection, payload, AcceptConfirmation("confirmTransaction"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var tx = probe.TransactionRequests.Single();
        var upd = (UpdateRequest)tx.Requests[0];
        var del = (DeleteRequest)tx.Requests[1];
        Assert.AreEqual("111", upd.Target.RowVersion);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, upd.ConcurrencyBehavior);
        Assert.AreEqual("222", del.Target.RowVersion);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, del.ConcurrencyBehavior);
    }

    [TestMethod]
    public async Task Transaction_DryRunAndConfirmationDeclined_ZeroWrites()
    {
        var payload = Payload("""
        {
          "operations": [
            { "operation": "create", "entity": "account", "fields": { "name": "Dry" } }
          ]
        }
        """);

        using var dryProbe = new DeleteStep3AProbe(dryRun: true);
        var dry = await BulkScheduleAndTransactionOperations.TransactionAsync(
            dryProbe.Connection, payload, UnexpectedConfirmation, CancellationToken.None);
        Assert.IsFalse(dry.IsError == true, Text(dry));
        StringAssert.StartsWith(Text(dry), "[DryRun] ");
        Assert.AreEqual(0, dryProbe.WriteRequestCount);

        using var declineProbe = new DeleteStep3AProbe();
        var blocked = await BulkScheduleAndTransactionOperations.TransactionAsync(
            declineProbe.Connection, payload, DeclineConfirmation(), CancellationToken.None);
        Assert.IsFalse(blocked.IsError == true, Text(blocked));
        StringAssert.StartsWith(Text(blocked), "[Blocked] ");
        Assert.AreEqual(0, declineProbe.WriteRequestCount);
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

    private sealed class DeleteStep3AProbe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly Dictionary<string, EntityMetadata> _entities;

        internal ConnectionBundle Connection { get; }
        internal Dictionary<string, long> TotalCounts { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal List<RetrieveTotalRecordCountRequest> CountRequests { get; } = [];
        internal List<BulkDeleteRequest> BulkDeleteRequests { get; } = [];
        internal List<UpdateRequest> UpdateRequests { get; } = [];
        internal List<DeleteRequest> DeleteRequests { get; } = [];
        internal List<ExecuteTransactionRequest> TransactionRequests { get; } = [];
        internal List<Entity> ExistingBulkDeleteRows { get; } = [];
        internal List<Entity> ExistingAsyncOpRows { get; } = [];
        internal Dictionary<Guid, Entity> AsyncOpsById { get; } = [];
        internal Guid ScheduledJobId { get; } = Guid.NewGuid();
        internal int PreviewCount { get; set; } = 10;
        internal Func<ExecuteTransactionRequest, ExecuteTransactionResponse>? OnExecuteTransaction { get; set; }

        internal int WriteRequestCount =>
            BulkDeleteRequests.Count + UpdateRequests.Count + DeleteRequests.Count + TransactionRequests.Count;

        internal DeleteStep3AProbe(bool dryRun = false)
        {
            _fake.CloneReturnsNull = true;
            Connection = new ConnectionBundle("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client, new TestConnectionInfo(), null, null);

            var accountMeta = TestMetadata.Entity("account", "Account",
                TestMetadata.String("name", "Account Name"));
            var contactMeta = TestMetadata.Entity("contact", "Contact",
                TestMetadata.String("fullname", "Full Name"));
            var solutionMeta = TestMetadata.Entity("solution", "Solution",
                TestMetadata.String("friendlyname", "Friendly Name"));

            var elasticMeta = TestMetadata.Entity("new_elasticevent", "Elastic Event",
                TestMetadata.String("name", "Name"));
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.TableType))!.SetValue(elasticMeta, "Elastic");
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.DataProviderId))!.SetValue(elasticMeta, GetTablesTool.ElasticDataProviderId);

            var virtualMeta = TestMetadata.Entity("new_virtualorder", "Virtual Order",
                TestMetadata.String("name", "Name"));
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.TableType))!.SetValue(virtualMeta, "Virtual");
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.DataProviderId))!.SetValue(virtualMeta, Guid.NewGuid());

            _entities = new Dictionary<string, EntityMetadata>(StringComparer.OrdinalIgnoreCase)
            {
                ["account"] = accountMeta,
                ["contact"] = contactMeta,
                ["solution"] = solutionMeta,
                ["new_elasticevent"] = elasticMeta,
                ["new_virtualorder"] = virtualMeta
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
                RetrieveTotalRecordCountRequest countReq => HandleCount(countReq),
                FetchXmlToQueryExpressionRequest f => new FetchXmlToQueryExpressionResponse
                {
                    Results = { ["Query"] = new QueryExpression(ExtractEntityFromFetch(f.FetchXml)) }
                },
                BulkDeleteRequest bd => HandleBulkDelete(bd),
                UpdateRequest upd => HandleUpdate(upd),
                DeleteRequest del => HandleDelete(del),
                ExecuteTransactionRequest tx => HandleTransaction(tx),
                _ => throw new InvalidOperationException($"Unexpected SDK request '{request.RequestName}'.")
            };

            _fake.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe)
                {
                    if (string.Equals(qe.EntityName, "bulkdeleteoperation", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection(ExistingBulkDeleteRows);
                    if (string.Equals(qe.EntityName, "asyncoperation", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection(ExistingAsyncOpRows);
                    return new EntityCollection
                    {
                        TotalRecordCount = PreviewCount,
                        TotalRecordCountLimitExceeded = false
                    };
                }
                return new EntityCollection();
            };

            _fake.OnRetrieve = (entityName, id, _) =>
            {
                if (string.Equals(entityName, "asyncoperation", StringComparison.OrdinalIgnoreCase) &&
                    AsyncOpsById.TryGetValue(id, out var found))
                    return found;
                throw new InvalidOperationException($"Record {entityName}({id:D}) not found.");
            };
        }

        private RetrieveTotalRecordCountResponse HandleCount(RetrieveTotalRecordCountRequest req)
        {
            CountRequests.Add(req);
            var col = new EntityRecordCountCollection();
            foreach (var name in req.EntityNames)
            {
                if (TotalCounts.TryGetValue(name, out var val))
                    col[name] = val;
            }
            return new RetrieveTotalRecordCountResponse { Results = { ["EntityRecordCountCollection"] = col } };
        }

        private BulkDeleteResponse HandleBulkDelete(BulkDeleteRequest req)
        {
            BulkDeleteRequests.Add(req);
            return new BulkDeleteResponse { Results = { ["JobId"] = ScheduledJobId } };
        }

        private UpdateResponse HandleUpdate(UpdateRequest req)
        {
            UpdateRequests.Add(req);
            return new UpdateResponse();
        }

        private DeleteResponse HandleDelete(DeleteRequest req)
        {
            DeleteRequests.Add(req);
            return new DeleteResponse();
        }

        private ExecuteTransactionResponse HandleTransaction(ExecuteTransactionRequest req)
        {
            TransactionRequests.Add(req);
            if (OnExecuteTransaction != null)
                return OnExecuteTransaction(req);

            var responses = new OrganizationResponseCollection();
            foreach (var child in req.Requests)
            {
                responses.Add(child switch
                {
                    CreateRequest cr => new CreateResponse { Results = { ["id"] = cr.Target.Id == Guid.Empty ? Guid.NewGuid() : cr.Target.Id } },
                    UpdateRequest => new UpdateResponse(),
                    DeleteRequest => new DeleteResponse(),
                    AssociateRequest => new AssociateResponse(),
                    DisassociateRequest => new DisassociateResponse(),
                    _ => new OrganizationResponse()
                });
            }
            return new ExecuteTransactionResponse { Results = { ["Responses"] = responses } };
        }

        private static string ExtractEntityFromFetch(string fetchXml)
        {
            var doc = System.Xml.Linq.XDocument.Parse(fetchXml);
            return doc.Descendants().First(e => string.Equals(e.Name.LocalName, "entity", StringComparison.OrdinalIgnoreCase))
                .Attribute("name")!.Value;
        }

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
