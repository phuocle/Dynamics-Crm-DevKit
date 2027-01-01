#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

/// <summary>
/// DEVKIT-RETENTION-001 (L581.1) unit tests for <see cref="RetentionPolicyOperations"/>:
/// table retention gate, empty/unfiltered criteria rejection, archival-only separation,
/// duplicate policy &amp; schedule conflict detection, UTC timezone normalization,
/// ValidateRetentionConfig read-only check, create/update/suspend/resume idempotency,
/// delete safety (no record deletion / no BulkDelete), status with retentionoperation + asyncoperation,
/// dry-run, preview, and elicitation cancellation.
/// </summary>
[TestClass]
public sealed class RetentionPolicyOperationsTests
{
    private const string ValidCriteria =
        "<fetch><entity name='account'><filter><condition attribute='createdon' operator='olderthan-x-years' value='2' /></filter></entity></fetch>";

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = true)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    private static EntityMetadata MakeTableMetadata(string logicalName, bool? isRetentionEnabled, bool withCascade = false)
    {
        var meta = new EntityMetadata { LogicalName = logicalName, IsRetentionEnabled = isRetentionEnabled };
        if (withCascade)
        {
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.OneToManyRelationships))!.SetValue(
                meta,
                new[]
                {
                    new OneToManyRelationshipMetadata
                    {
                        SchemaName = "account_child_cascade",
                        CascadeConfiguration = new CascadeConfiguration { Delete = CascadeType.Cascade }
                    }
                });
        }
        return meta;
    }

    private static JsonElement Struct(CallToolResult r) =>
        JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static Task<ElicitResult> Respond(string action, string? confirmKey = null, bool accepted = false)
    {
        var result = new ElicitResult { Action = action };
        if (confirmKey != null)
        {
            result.Content = new Dictionary<string, JsonElement>
            {
                [confirmKey] = JsonSerializer.SerializeToElement(accepted)
            };
        }
        return Task.FromResult(result);
    }

    [TestMethod]
    public async Task Create_And_Validate_TableWithoutRetentionEnabled_BlockedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        var validateExecuted = false;

        fake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest)
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeTableMetadata("account", isRetentionEnabled: false) } };
            if (req.RequestName == "ValidateRetentionConfig")
                validateExecuted = true;
            return new OrganizationResponse();
        };
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };

        var bundle = MakeBundle(fake);
        var payload = McpPayload.From(new JsonObject
        {
            ["name"] = "Archive Old Accounts",
            ["criteria"] = ValidCriteria,
            ["start_time"] = "2027-01-15T02:00:00Z",
            ["recurrence"] = "monthly"
        });

        var validateResult = await RetentionPolicyOperations.RunAsync(bundle, "validate", null, "account", payload, null, CancellationToken.None);
        Assert.IsTrue(validateResult.IsError == true);
        StringAssert.Contains(Text(validateResult), "IsRetentionEnabled");
        Assert.IsFalse(validateExecuted);

        var createResult = await RetentionPolicyOperations.RunAsync(bundle, "create", null, "account", payload, null, CancellationToken.None);
        Assert.IsTrue(createResult.IsError == true);
        StringAssert.Contains(Text(createResult), "IsRetentionEnabled");
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Create_And_Validate_EmptyOrUnfilteredCriteria_BlockedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;

        fake.OnExecute = req => req is RetrieveEntityRequest
            ? new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeTableMetadata("account", isRetentionEnabled: true) } }
            : new OrganizationResponse();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        var bundle = MakeBundle(fake);

        // Empty criteria
        var emptyPayload = McpPayload.From(new JsonObject
        {
            ["name"] = "Empty Criteria Policy",
            ["criteria"] = "   ",
            ["start_time"] = "2027-01-15T02:00:00Z",
            ["recurrence"] = "monthly"
        });
        var emptyRes = await RetentionPolicyOperations.RunAsync(bundle, "create", null, "account", emptyPayload, null, CancellationToken.None);
        Assert.IsTrue(emptyRes.IsError == true);
        StringAssert.Contains(Text(emptyRes), "criteria");

        // Unfiltered FetchXML (no <condition>)
        var unfilteredPayload = McpPayload.From(new JsonObject
        {
            ["name"] = "Unfiltered Policy",
            ["criteria"] = "<fetch><entity name='account'></entity></fetch>",
            ["start_time"] = "2027-01-15T02:00:00Z",
            ["recurrence"] = "monthly"
        });
        var unfilteredRes = await RetentionPolicyOperations.RunAsync(bundle, "create", null, "account", unfilteredPayload, null, CancellationToken.None);
        Assert.IsTrue(unfilteredRes.IsError == true);
        StringAssert.Contains(Text(unfilteredRes), "condition");

        // Wrong table in FetchXML
        var wrongTablePayload = McpPayload.From(new JsonObject
        {
            ["name"] = "Wrong Table Policy",
            ["criteria"] = "<fetch><entity name='contact'><filter><condition attribute='statecode' operator='eq' value='1' /></filter></entity></fetch>",
            ["start_time"] = "2027-01-15T02:00:00Z",
            ["recurrence"] = "monthly"
        });
        var wrongTableRes = await RetentionPolicyOperations.RunAsync(bundle, "validate", null, "account", wrongTablePayload, null, CancellationToken.None);
        Assert.IsTrue(wrongTableRes.IsError == true);
        StringAssert.Contains(Text(wrongTableRes), "does not match");

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Create_And_Validate_DeletionTypeBlocked_SeparatedFromArchivalRetention()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        var bundle = MakeBundle(fake);
        var payload = McpPayload.From(new JsonObject
        {
            ["name"] = "Attempt Deletion Policy",
            ["criteria"] = ValidCriteria,
            ["start_time"] = "2027-01-15T02:00:00Z",
            ["recurrence"] = "monthly",
            ["type"] = "deletion"
        });

        var res = await RetentionPolicyOperations.RunAsync(bundle, "create", null, "account", payload, null, CancellationToken.None);
        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(Text(res), "Archival");
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Create_DuplicatePolicyNameOrActiveScheduleConflict_BlockedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        var existingId = Guid.NewGuid();
        var existingStart = new DateTime(2027, 2, 1, 3, 0, 0, DateTimeKind.Utc);

        fake.OnExecute = req => req is RetrieveEntityRequest
            ? new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeTableMetadata("account", isRetentionEnabled: true) } }
            : new OrganizationResponse();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression { EntityName: "retentionconfig" })
            {
                return new EntityCollection([
                    new Entity("retentionconfig", existingId)
                    {
                        ["name"] = "P1",
                        ["entitylogicalname"] = "account",
                        ["starttime"] = existingStart,
                        ["recurrence"] = "Monthly",
                        ["statecode"] = new OptionSetValue(0)
                    }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        var bundle = MakeBundle(fake);

        // Duplicate name
        var dupName = await RetentionPolicyOperations.RunAsync(bundle, "create", null, "account",
            McpPayload.From(new JsonObject
            {
                ["name"] = "P1",
                ["criteria"] = ValidCriteria,
                ["start_time"] = "2027-03-01T03:00:00Z",
                ["recurrence"] = "monthly"
            }), null, CancellationToken.None);
        Assert.IsTrue(dupName.IsError == true);
        StringAssert.Contains(Text(dupName), "already exists");

        // Overlapping active schedule (different name, same UTC start time via +07:00 offset & same recurrence)
        var dupSchedule = await RetentionPolicyOperations.RunAsync(bundle, "create", null, "account",
            McpPayload.From(new JsonObject
            {
                ["name"] = "P2",
                ["criteria"] = ValidCriteria,
                ["start_time"] = "2027-02-01T10:00:00+07:00",
                ["recurrence"] = "monthly"
            }), null, CancellationToken.None);
        Assert.IsTrue(dupSchedule.IsError == true);
        StringAssert.Contains(Text(dupSchedule), "Schedule conflict");
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Create_And_Update_TimezoneOffsetAndNamedTimezone_NormalizedToUtc()
    {
        using var fake = new FakeSdkClient();
        Entity? createdEntity = null;
        Entity? updatedEntity = null;
        var createdId = Guid.NewGuid();

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeTableMetadata("account", isRetentionEnabled: true) } },
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression || (q is QueryExpression qe && qe.EntityName == "role"))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
        fake.OnCreate = e => { createdEntity = e; return createdId; };
        fake.OnRetrieve = (_, id, _) => new Entity("retentionconfig", id)
        {
            ["name"] = "TZ Policy",
            ["entitylogicalname"] = "account",
            ["criteria"] = ValidCriteria,
            ["starttime"] = new DateTime(2027, 6, 1, 2, 0, 0, DateTimeKind.Utc),
            ["recurrence"] = "Monthly",
            ["type"] = new OptionSetValue(0),
            ["statecode"] = new OptionSetValue(0)
        };
        fake.OnUpdate = e => { updatedEntity = e; };

        var bundle = MakeBundle(fake);

        // Create with explicit +07:00 offset -> 09:00+07:00 == 02:00:00Z
        var createRes = await RetentionPolicyOperations.RunAsync(bundle, "create", null, "account",
            McpPayload.From(new JsonObject
            {
                ["name"] = "TZ Policy",
                ["criteria"] = ValidCriteria,
                ["start_time"] = "2027-06-01T09:00:00+07:00",
                ["recurrence"] = "monthly"
            }), null, CancellationToken.None);
        Assert.IsFalse(createRes.IsError == true, Text(createRes));
        Assert.IsNotNull(createdEntity);
        Assert.AreEqual(new DateTime(2027, 6, 1, 2, 0, 0, DateTimeKind.Utc), createdEntity!["starttime"]);
        Assert.AreEqual(0, ((OptionSetValue)createdEntity["type"]).Value);
        Assert.AreEqual("2027-06-01T02:00:00Z", Struct(createRes).GetProperty("startTimeUtc").GetString());

        // Update with naive local wall-clock time + named timezone (SE Asia Standard Time = UTC+7) -> 14:30 == 07:30:00Z
        var updateRes = await RetentionPolicyOperations.RunAsync(bundle, "update", createdId.ToString("D"), null,
            McpPayload.From(new JsonObject
            {
                ["start_time"] = "2027-06-02T14:30:00",
                ["timezone"] = "SE Asia Standard Time"
            }), null, CancellationToken.None);
        Assert.IsFalse(updateRes.IsError == true, Text(updateRes));
        Assert.IsNotNull(updatedEntity);
        Assert.AreEqual(new DateTime(2027, 6, 2, 7, 30, 0, DateTimeKind.Utc), updatedEntity!["starttime"]);
        Assert.AreEqual("2027-06-02T07:30:00Z", Struct(updateRes).GetProperty("startTimeUtc").GetString());
    }

    [TestMethod]
    public async Task Validate_ValidPolicy_CallsValidateRetentionConfigWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        OrganizationRequest? validateReq = null;

        fake.OnExecute = req =>
        {
            if (req is RetrieveEntityRequest)
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeTableMetadata("account", isRetentionEnabled: true, withCascade: true) } };
            if (req.RequestName == "ValidateRetentionConfig")
            {
                validateReq = req;
                return new OrganizationResponse();
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };

        var bundle = MakeBundle(fake, dryRun: true);
        var res = await RetentionPolicyOperations.RunAsync(bundle, "validate", null, "account",
            McpPayload.From(new JsonObject
            {
                ["name"] = "Validated Archival Policy",
                ["criteria"] = ValidCriteria,
                ["start_time"] = "2027-07-01T02:00:00Z",
                ["recurrence"] = "monthly"
            }), null, CancellationToken.None);

        Assert.IsFalse(res.IsError == true, Text(res));
        Assert.IsNotNull(validateReq);
        var json = Struct(res);
        Assert.AreEqual("valid", json.GetProperty("status").GetString());
        Assert.IsTrue(json.GetProperty("isValid").GetBoolean());
        Assert.IsFalse(json.GetProperty("executed").GetBoolean());
        Assert.AreEqual("Archival", json.GetProperty("policyType").GetString());
        Assert.AreEqual("account_child_cascade", json.GetProperty("cascadeRelationships")[0].GetString());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Create_Preview_DryRun_And_CancelConfirmation_PerformZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeTableMetadata("account", isRetentionEnabled: true) } },
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression || (q is QueryExpression qe && qe.EntityName == "role"))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        // 1. Preview mode -> 0 writes
        var previewRes = await RetentionPolicyOperations.RunAsync(MakeBundle(fake, dryRun: false, bypass: false), "create", null, "account",
            McpPayload.From(new JsonObject
            {
                ["name"] = "Preview Policy",
                ["criteria"] = ValidCriteria,
                ["start_time"] = "2027-08-01T02:00:00Z",
                ["recurrence"] = "monthly",
                ["preview"] = true
            }), null, CancellationToken.None);
        Assert.IsFalse(previewRes.IsError == true, Text(previewRes));
        Assert.AreEqual("preview", Struct(previewRes).GetProperty("status").GetString());
        Assert.IsFalse(Struct(previewRes).GetProperty("executed").GetBoolean());

        // 2. DryRun mode -> 0 writes
        var dryRunRes = await RetentionPolicyOperations.RunAsync(MakeBundle(fake, dryRun: true, bypass: true), "create", null, "account",
            McpPayload.From(new JsonObject
            {
                ["name"] = "DryRun Policy",
                ["criteria"] = ValidCriteria,
                ["start_time"] = "2027-08-01T02:00:00Z",
                ["recurrence"] = "monthly"
            }), null, CancellationToken.None);
        Assert.IsFalse(dryRunRes.IsError == true, Text(dryRunRes));
        StringAssert.StartsWith(Text(dryRunRes), "[DryRun]");

        // 3. Declined confirmation -> 0 writes
        var cancelRes = await RetentionPolicyOperations.RunAsync(MakeBundle(fake, dryRun: false, bypass: false), "create", null, "account",
            McpPayload.From(new JsonObject
            {
                ["name"] = "Canceled Policy",
                ["criteria"] = ValidCriteria,
                ["start_time"] = "2027-08-01T02:00:00Z",
                ["recurrence"] = "monthly"
            }), (_, _) => Respond("cancel"), CancellationToken.None);
        Assert.IsFalse(cancelRes.IsError == true, Text(cancelRes));
        StringAssert.StartsWith(Text(cancelRes), "[Blocked]");

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Resume_SuspendedPolicyTwice_ResumesOnceAndSecondCallIsIdempotentWithNoDuplicatePolicy()
    {
        using var fake = new FakeSdkClient();
        var policyId = Guid.NewGuid();
        var currentState = RetentionPolicyOperations.StateInactive; // policy=P1 starts suspended
        var currentStart = DateTime.UtcNow.AddDays(-5);
        var createCount = 0;
        var updateCount = 0;

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression || (q is QueryExpression qe && qe.EntityName == "role"))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (q is QueryExpression { EntityName: "retentionconfig" })
            {
                return new EntityCollection([
                    new Entity("retentionconfig", policyId)
                    {
                        ["name"] = "P1",
                        ["entitylogicalname"] = "account",
                        ["criteria"] = ValidCriteria,
                        ["starttime"] = currentStart,
                        ["recurrence"] = "Monthly",
                        ["type"] = new OptionSetValue(0),
                        ["statecode"] = new OptionSetValue(currentState)
                    }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnCreate = _ => { createCount++; return Guid.NewGuid(); };
        fake.OnUpdate = e =>
        {
            updateCount++;
            Assert.AreEqual(policyId, e.Id);
            if (e.Contains("statecode"))
                currentState = ((OptionSetValue)e["statecode"]).Value;
            if (e.Contains("starttime"))
                currentStart = (DateTime)e["starttime"];
        };

        var bundle = MakeBundle(fake);
        var futureStart = DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-ddTHH:mm:ssZ");

        // 1st resume: reactivates P1 via Update (NOT Create)
        var first = await RetentionPolicyOperations.RunAsync(bundle, "resume", "P1", null,
            McpPayload.From(new JsonObject { ["start_time"] = futureStart }), null, CancellationToken.None);
        Assert.IsFalse(first.IsError == true, Text(first));
        var firstJson = Struct(first);
        Assert.AreEqual("resumed", firstJson.GetProperty("status").GetString());
        Assert.IsFalse(firstJson.GetProperty("alreadyActive").GetBoolean());
        Assert.AreEqual(policyId.ToString("D"), firstJson.GetProperty("policyId").GetString());
        Assert.AreEqual(1, updateCount);
        Assert.AreEqual(0, createCount);

        // 2nd resume on same P1: idempotent, 0 additional writes, no duplicate policy or schedule
        var second = await RetentionPolicyOperations.RunAsync(bundle, "resume", "P1", null,
            McpPayload.From(new JsonObject { ["start_time"] = futureStart }), null, CancellationToken.None);
        Assert.IsFalse(second.IsError == true, Text(second));
        var secondJson = Struct(second);
        Assert.AreEqual("already_active", secondJson.GetProperty("status").GetString());
        Assert.IsTrue(secondJson.GetProperty("alreadyActive").GetBoolean());
        Assert.IsFalse(secondJson.GetProperty("executed").GetBoolean());
        Assert.AreEqual(1, updateCount);
        Assert.AreEqual(0, createCount);
    }

    [TestMethod]
    public async Task Resume_SuspendedPolicyWithPastScheduleAndNoNewStartTime_BlockedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var policyId = Guid.NewGuid();
        var writes = 0;

        fake.OnRetrieve = (_, id, _) => new Entity("retentionconfig", id)
        {
            ["name"] = "P1",
            ["entitylogicalname"] = "account",
            ["starttime"] = DateTime.UtcNow.AddDays(-10),
            ["recurrence"] = "Monthly",
            ["statecode"] = new OptionSetValue(RetentionPolicyOperations.StateInactive)
        };
        fake.OnUpdate = _ => { writes++; };
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        var res = await RetentionPolicyOperations.RunAsync(MakeBundle(fake), "resume", policyId.ToString("D"), null,
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(Text(res), "future schedule");
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Suspend_ActivePolicyThenSuspendAgain_IsIdempotentAndNotesRunningJobs()
    {
        using var fake = new FakeSdkClient();
        var policyId = Guid.NewGuid();
        var currentState = RetentionPolicyOperations.StateActive;
        var updateCount = 0;

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression || (q is QueryExpression qe && qe.EntityName == "role"))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
        fake.OnRetrieve = (_, id, _) => new Entity("retentionconfig", id)
        {
            ["name"] = "P1",
            ["entitylogicalname"] = "account",
            ["statecode"] = new OptionSetValue(currentState)
        };
        fake.OnUpdate = e =>
        {
            updateCount++;
            currentState = ((OptionSetValue)e["statecode"]).Value;
        };

        var bundle = MakeBundle(fake);
        var first = await RetentionPolicyOperations.RunAsync(bundle, "suspend", policyId.ToString("D"), null,
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(first.IsError == true, Text(first));
        Assert.AreEqual("suspended", Struct(first).GetProperty("status").GetString());
        StringAssert.Contains(Struct(first).GetProperty("note").GetString(), "in-progress");
        Assert.AreEqual(1, updateCount);

        var second = await RetentionPolicyOperations.RunAsync(bundle, "suspend", policyId.ToString("D"), null,
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(second.IsError == true, Text(second));
        Assert.AreEqual("already_suspended", Struct(second).GetProperty("status").GetString());
        Assert.IsTrue(Struct(second).GetProperty("alreadySuspended").GetBoolean());
        Assert.AreEqual(1, updateCount);
    }

    [TestMethod]
    public async Task Delete_OnlyDeletesRetentionConfig_NeverDeletesRecordsOrSubmitsBulkDelete()
    {
        using var fake = new FakeSdkClient();
        var policyId = Guid.NewGuid();
        var deletedTargets = new List<(string Entity, Guid Id)>();
        var bulkDeleteSent = false;

        fake.OnExecute = req =>
        {
            if (req is BulkDeleteRequest) bulkDeleteSent = true;
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression || (q is QueryExpression qe && qe.EntityName == "role"))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
        fake.OnRetrieve = (_, id, _) => new Entity("retentionconfig", id)
        {
            ["name"] = "Archive Policy To Remove",
            ["entitylogicalname"] = "account",
            ["statecode"] = new OptionSetValue(0)
        };
        fake.OnDelete = (entity, id) => deletedTargets.Add((entity, id));

        // Preview delete -> 0 deletes
        var previewRes = await RetentionPolicyOperations.RunAsync(MakeBundle(fake), "delete", policyId.ToString("D"), null,
            McpPayload.From(new JsonObject { ["preview"] = true }), null, CancellationToken.None);
        Assert.IsFalse(previewRes.IsError == true, Text(previewRes));
        Assert.AreEqual("preview", Struct(previewRes).GetProperty("status").GetString());
        Assert.AreEqual(0, deletedTargets.Count);

        // Confirmed delete -> deletes ONLY retentionconfig, never target table rows or BulkDelete
        var deleteRes = await RetentionPolicyOperations.RunAsync(MakeBundle(fake), "delete", policyId.ToString("D"), null,
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(deleteRes.IsError == true, Text(deleteRes));
        Assert.IsFalse(bulkDeleteSent);
        Assert.AreEqual(1, deletedTargets.Count);
        Assert.AreEqual(("retentionconfig", policyId), deletedTargets[0]);
        Assert.IsFalse(Struct(deleteRes).GetProperty("recordsDeleted").GetBoolean());
        StringAssert.Contains(Struct(deleteRes).GetProperty("note").GetString(), "does not issue record deletion");
    }

    [TestMethod]
    public async Task List_Detail_And_Status_ReadsRetentionOperationsAndAsyncOperations()
    {
        using var fake = new FakeSdkClient();
        var policyId = Guid.NewGuid();
        var opId = Guid.NewGuid();
        var asyncId = Guid.NewGuid();

        var policyEntity = new Entity("retentionconfig", policyId)
        {
            ["name"] = "Monthly Account Archive",
            ["entitylogicalname"] = "account",
            ["criteria"] = ValidCriteria,
            ["starttime"] = new DateTime(2027, 1, 1, 2, 0, 0, DateTimeKind.Utc),
            ["recurrence"] = "Monthly",
            ["type"] = new OptionSetValue(0),
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(20)
        };

        var opEntity = new Entity("retentionoperation", opId)
        {
            ["name"] = "Run #1",
            ["entitylogicalname"] = "account",
            ["retentionconfigid"] = new EntityReference("retentionconfig", policyId),
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(30),
            ["starttime"] = new DateTime(2027, 1, 1, 2, 0, 0, DateTimeKind.Utc),
            ["endtime"] = new DateTime(2027, 1, 1, 2, 15, 0, DateTimeKind.Utc),
            ["rootentityretentioncount"] = 420L,
            ["asyncoperationid"] = new EntityReference("asyncoperation", asyncId)
        };
        opEntity.FormattedValues["statuscode"] = "Succeeded";

        var asyncEntity = new Entity("asyncoperation", asyncId)
        {
            ["name"] = "Retention Async Job",
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(30),
            ["startedon"] = new DateTime(2027, 1, 1, 2, 0, 1, DateTimeKind.Utc),
            ["completedon"] = new DateTime(2027, 1, 1, 2, 15, 0, DateTimeKind.Utc)
        };
        asyncEntity.FormattedValues["statuscode"] = "Succeeded";

        fake.OnExecute = req => req is RetrieveEntityRequest
            ? new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeTableMetadata("account", isRetentionEnabled: true) } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) => id == policyId ? policyEntity : throw new InvalidOperationException("Not found");
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName switch
            {
                "retentionconfig" => new EntityCollection([policyEntity]),
                "retentionoperation" => new EntityCollection([opEntity]),
                "asyncoperation" => new EntityCollection([asyncEntity]),
                _ => new EntityCollection()
            };
        };

        var bundle = MakeBundle(fake);

        // List
        var listRes = await RetentionPolicyOperations.RunAsync(bundle, "list", null, "account", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(listRes.IsError == true, Text(listRes));
        Assert.AreEqual(1, Struct(listRes).GetProperty("totalCount").GetInt32());

        // Detail
        var detailRes = await RetentionPolicyOperations.RunAsync(bundle, "detail", policyId.ToString("D"), null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detailRes.IsError == true, Text(detailRes));
        Assert.IsTrue(Struct(detailRes).GetProperty("tableRetentionEnabled").GetBoolean());
        Assert.AreEqual(1, Struct(detailRes).GetProperty("recentOperations").GetArrayLength());

        // Status
        var statusRes = await RetentionPolicyOperations.RunAsync(bundle, "status", policyId.ToString("D"), null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(statusRes.IsError == true, Text(statusRes));
        var statusJson = Struct(statusRes);
        Assert.AreEqual(1, statusJson.GetProperty("operationCount").GetInt32());
        var firstOp = statusJson.GetProperty("operations")[0];
        Assert.AreEqual(420L, firstOp.GetProperty("retainedRecordCount").GetInt64());
        Assert.AreEqual(asyncId.ToString("D"), firstOp.GetProperty("asyncOperation").GetProperty("asyncOperationId").GetString());
        Assert.AreEqual("Succeeded", firstOp.GetProperty("asyncOperation").GetProperty("statusReason").GetString());
    }
}
