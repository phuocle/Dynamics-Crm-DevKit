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
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class ManageRecordToolTests_Step3A
{
    // ─────────────────────────────────────────────────────────────────────────
    // L436.3 — read_by_key
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task ReadByKey_CompositeKey_AccountCountryVnCode001_PreservesStringLeadingZeros_ReturnsExactGuid()
    {
        var expectedId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var writeCount = 0;
        KeyAttributeCollection? capturedKeys = null;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request =>
        {
            switch (request)
            {
                case RetrieveAllEntitiesRequest:
                    return AllEntitiesResponse(BuildAccountMetadataWithCompositeKey());

                case RetrieveEntityRequest req when string.Equals(req.LogicalName, "account", StringComparison.OrdinalIgnoreCase):
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = BuildAccountMetadataWithCompositeKey() } };

                case RetrieveRequest retrieve:
                    Assert.AreEqual("account", retrieve.Target.LogicalName);
                    capturedKeys = retrieve.Target.KeyAttributes;
                    return new RetrieveResponse
                    {
                        Results =
                        {
                            ["Entity"] = new Entity("account", expectedId)
                            {
                                ["name"] = "Contoso VN",
                                ["country"] = "VN",
                                ["code"] = "001"
                            }
                        }
                    };

                default:
                    writeCount++;
                    return new OrganizationResponse();
            }
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["keys"] = new JsonObject
            {
                ["country"] = "VN",
                ["code"] = "001"
            }
        });

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.ReadByKeyAsync(conn, "account", null, payload, CancellationToken.None);

        var data = AssertSuccess(result, "read");
        Assert.AreEqual(expectedId.ToString("D"), data.GetProperty("id").GetString());
        Assert.AreEqual("account", data.GetProperty("entity").GetString());
        Assert.AreEqual("001", data.GetProperty("keys").GetProperty("code").GetString());
        Assert.AreEqual("VN", data.GetProperty("keys").GetProperty("country").GetString());
        Assert.IsNotNull(capturedKeys);
        Assert.AreEqual(2, capturedKeys!.Count);
        Assert.IsInstanceOfType<string>(capturedKeys["country"]);
        Assert.AreEqual("VN", capturedKeys["country"]);
        // CRITICAL: "001" MUST remain string "001", NEVER coerced to integer 1.
        Assert.IsInstanceOfType<string>(capturedKeys["code"]);
        Assert.AreEqual("001", capturedKeys["code"]);
        Assert.AreEqual(0, writeCount);
    }

    [TestMethod]
    public async Task ReadByKey_RejectsSimultaneousGuidAndKeys()
    {
        using var fake = new FakeSdkClient();
        var sdkCalls = 0;
        fake.OnExecute = _ => { sdkCalls++; return new OrganizationResponse(); };

        var payload = McpPayload.From(new JsonObject
        {
            ["keys"] = new JsonObject { ["country"] = "VN", ["code"] = "001" }
        });

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.ReadByKeyAsync(
            conn, "account", Guid.NewGuid().ToString("D"), payload, CancellationToken.None);

        AssertError(result, "not both");
        Assert.AreEqual("conflicting_selector", result.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());
        Assert.AreEqual(0, sdkCalls);
    }

    [TestMethod]
    public async Task ReadByKey_DistinguishesRecordNotFoundFromInvalidKey()
    {
        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => AllEntitiesResponse(BuildAccountMetadataWithCompositeKey()),
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = BuildAccountMetadataWithCompositeKey() } },
            RetrieveRequest => throw new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217), Message = "Account with key does not exist." },
                new FaultReason("Record not found")),
            _ => throw new AssertFailedException($"Unexpected request: {request.RequestName}")
        };

        using var conn = CreateBundle(fake);

        // 1) Valid composite key -> Dataverse returns 0x80040217 -> record_not_found
        var notFoundPayload = McpPayload.From(new JsonObject
        {
            ["key_values"] = new JsonObject { ["country"] = "VN", ["code"] = "999" }
        });
        var notFoundResult = await RecordExtendedOperations.ReadByKeyAsync(conn, "account", null, notFoundPayload, CancellationToken.None);
        AssertError(notFoundResult, "No 'account' record found");
        Assert.AreEqual("record_not_found", notFoundResult.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        // 2) Unknown attribute -> invalid_key
        var unknownAttrPayload = McpPayload.From(new JsonObject
        {
            ["keys"] = new JsonObject { ["nonexistent_attr"] = "abc" }
        });
        var unknownAttrResult = await RecordExtendedOperations.ReadByKeyAsync(conn, "account", null, unknownAttrPayload, CancellationToken.None);
        AssertError(unknownAttrResult, "Invalid alternate key attribute");
        Assert.AreEqual("invalid_key", unknownAttrResult.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        // 3) Partial key not matching composite EntityKeyMetadata -> invalid_key
        var partialKeyPayload = McpPayload.From(new JsonObject
        {
            ["keys"] = new JsonObject { ["country"] = "VN" }
        });
        var partialKeyResult = await RecordExtendedOperations.ReadByKeyAsync(conn, "account", null, partialKeyPayload, CancellationToken.None);
        AssertError(partialKeyResult, "do not match any alternate key");
        Assert.AreEqual("invalid_key", partialKeyResult.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        // 4) Wrong JSON value type (numeric 1 instead of string "001" for String attribute) -> invalid_key
        var wrongTypePayload = McpPayload.From(new JsonObject
        {
            ["keys"] = new JsonObject { ["country"] = "VN", ["code"] = 1 }
        });
        var wrongTypeResult = await RecordExtendedOperations.ReadByKeyAsync(conn, "account", null, wrongTypePayload, CancellationToken.None);
        AssertError(wrongTypeResult, "Expected a JSON string");
        Assert.AreEqual("invalid_key", wrongTypeResult.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L435.2 — assign
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    [DataRow("systemuser", "fullname", "Ada Lovelace")]
    [DataRow("team", "name", "Sales East Team")]
    public async Task Assign_Success_UpdatesOwnerIdAndReadsBackConfirmedOwner(string ownerType, string nameCol, string ownerName)
    {
        var recordId = Guid.NewGuid();
        var oldOwnerId = Guid.NewGuid();
        var newOwnerId = Guid.NewGuid();
        var assigned = false;
        UpdateRequest? capturedUpdate = null;
        var retrieveCount = 0;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request =>
        {
            switch (request)
            {
                case RetrieveAllEntitiesRequest:
                    return AllEntitiesResponse(new EntityMetadata { LogicalName = "account", SchemaName = "Account" });
                case UpdateRequest update:
                    capturedUpdate = update;
                    assigned = true;
                    return new UpdateResponse();
                default:
                    throw new AssertFailedException($"Unexpected request: {request.RequestName}");
            }
        };
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "account" && id == recordId)
            {
                retrieveCount++;
                return new Entity("account", recordId)
                {
                    ["ownerid"] = assigned
                        ? new EntityReference(ownerType, newOwnerId) { Name = ownerName }
                        : new EntityReference("systemuser", oldOwnerId) { Name = "Previous Owner" }
                };
            }
            if (entityName == ownerType && id == newOwnerId)
            {
                return new Entity(ownerType, newOwnerId) { [nameCol] = ownerName };
            }
            throw new AssertFailedException($"Unexpected retrieve: {entityName} {id}");
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["owner_id"] = newOwnerId.ToString("D"),
            ["owner_type"] = ownerType
        });

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.AssignAsync(conn, "account", recordId.ToString("D"), payload, CancellationToken.None);

        var data = AssertSuccess(result, "assigned");
        Assert.IsNotNull(capturedUpdate);
        var targetOwnerRef = capturedUpdate!.Target.GetAttributeValue<EntityReference>("ownerid");
        Assert.AreEqual(ownerType, targetOwnerRef.LogicalName);
        Assert.AreEqual(newOwnerId, targetOwnerRef.Id);
        Assert.IsTrue(data.GetProperty("verified").GetBoolean());
        Assert.AreEqual(newOwnerId.ToString("D"), data.GetProperty("owner").GetProperty("id").GetString());
        Assert.AreEqual(ownerType, data.GetProperty("owner").GetProperty("logicalName").GetString());
        Assert.AreEqual(2, retrieveCount, "Should read current owner before assign and read back ownerid after assign.");
    }

    [TestMethod]
    public async Task Assign_RejectsInvalidOwnerTypeMissingOwnerAndProtectedTable()
    {
        var recordId = Guid.NewGuid();
        var missingOwnerId = Guid.NewGuid();
        var writes = 0;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request =>
        {
            if (request is RetrieveAllEntitiesRequest)
                return AllEntitiesResponse(
                    new EntityMetadata { LogicalName = "account", SchemaName = "Account" },
                    new EntityMetadata { LogicalName = "solution", SchemaName = "Solution" });
            writes++;
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "account" && id == recordId)
                return new Entity("account", recordId) { ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) };
            if (entityName == "systemuser" && id == missingOwnerId)
                throw new FaultException<OrganizationServiceFault>(
                    new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217), Message = "User not found." },
                    new FaultReason("Not found"));
            throw new AssertFailedException($"Unexpected retrieve: {entityName} {id}");
        };

        using var conn = CreateBundle(fake);

        // 1) Invalid owner_type
        var badType = await RecordExtendedOperations.AssignAsync(conn, "account", recordId.ToString("D"),
            McpPayload.From(new JsonObject { ["owner_id"] = missingOwnerId.ToString("D"), ["owner_type"] = "account" }),
            CancellationToken.None);
        AssertError(badType, "owner_type must be 'systemuser' or 'team'");

        // 2) Missing owner in Dataverse
        var missingOwner = await RecordExtendedOperations.AssignAsync(conn, "account", recordId.ToString("D"),
            McpPayload.From(new JsonObject { ["owner_id"] = missingOwnerId.ToString("D"), ["owner_type"] = "systemuser" }),
            CancellationToken.None);
        AssertError(missingOwner, "was not found");

        // 3) Protected system table
        var protectedTable = await RecordExtendedOperations.AssignAsync(conn, "solution", recordId.ToString("D"),
            McpPayload.From(new JsonObject { ["owner_id"] = missingOwnerId.ToString("D"), ["owner_type"] = "systemuser" }),
            CancellationToken.None);
        AssertError(protectedTable, "Direct 'assign' on system table 'solution' is not allowed");

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Assign_DryRun_PreviewsWithoutWrites()
    {
        var recordId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var writes = 0;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request =>
        {
            if (request is RetrieveAllEntitiesRequest)
                return AllEntitiesResponse(new EntityMetadata { LogicalName = "account", SchemaName = "Account" });
            writes++;
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (entityName, id, _) => entityName switch
        {
            "account" => new Entity("account", recordId) { ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) },
            "team" => new Entity("team", ownerId) { ["name"] = "Support Team" },
            _ => throw new AssertFailedException($"Unexpected retrieve: {entityName}")
        };

        using var conn = CreateBundle(fake, dryRun: true);
        var result = await RecordExtendedOperations.AssignAsync(conn, "account", recordId.ToString("D"),
            McpPayload.From(new JsonObject { ["owner_id"] = ownerId.ToString("D"), ["owner_type"] = "team" }),
            CancellationToken.None);

        AssertDryRun(result);
        Assert.AreEqual(0, writes);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L435.3 — merge
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Merge_Account_Success_ReadsBackBothStatusesAndDoesNotDeleteSubordinate()
    {
        var targetId = Guid.NewGuid();
        var subordinateId = Guid.NewGuid();
        MergeRequest? capturedMerge = null;
        var deleteCount = 0;

        using var fake = new FakeSdkClient();
        fake.OnDelete = (_, _) => deleteCount++;
        fake.OnExecute = request =>
        {
            if (request is MergeRequest merge)
            {
                capturedMerge = merge;
                return new MergeResponse();
            }
            throw new AssertFailedException($"Unexpected request: {request.RequestName}");
        };
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("account", entityName);
            if (id == targetId)
            {
                var target = new Entity("account", targetId)
                {
                    ["statecode"] = new OptionSetValue(0),
                    ["statuscode"] = new OptionSetValue(1)
                };
                target.FormattedValues["statecode"] = "Active";
                target.FormattedValues["statuscode"] = "Active";
                return target;
            }
            if (id == subordinateId)
            {
                var sub = new Entity("account", subordinateId)
                {
                    ["statecode"] = new OptionSetValue(1),
                    ["statuscode"] = new OptionSetValue(2)
                };
                sub.FormattedValues["statecode"] = "Inactive";
                sub.FormattedValues["statuscode"] = "Inactive";
                return sub;
            }
            throw new AssertFailedException($"Unexpected retrieve id: {id}");
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["subordinate_id"] = subordinateId.ToString("D"),
            ["perform_parenting_checks"] = true
        });

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.MergeAsync(
            conn, "account", targetId.ToString("D"), payload,
            AcceptConfirmation("confirmMergeRecord"), CancellationToken.None);

        var data = AssertSuccess(result, "merged");
        Assert.IsNotNull(capturedMerge);
        Assert.AreEqual("account", capturedMerge!.Target.LogicalName);
        Assert.AreEqual(targetId, capturedMerge.Target.Id);
        Assert.AreEqual(subordinateId, capturedMerge.SubordinateId);
        Assert.IsTrue(capturedMerge.PerformParentingChecks);
        Assert.IsFalse(data.GetProperty("subordinateDeleted").GetBoolean());
        Assert.AreEqual(0, data.GetProperty("targetState").GetProperty("state").GetInt32());
        Assert.AreEqual(1, data.GetProperty("subordinateState").GetProperty("state").GetInt32());
        Assert.AreEqual(0, deleteCount);
    }

    [TestMethod]
    public async Task Merge_Incident_IgnoresUpdateContentAndNotesCallerPrivileges()
    {
        var targetId = Guid.NewGuid();
        var subordinateId = Guid.NewGuid();
        MergeRequest? capturedMerge = null;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request =>
        {
            if (request is MergeRequest merge)
            {
                capturedMerge = merge;
                return new MergeResponse();
            }
            throw new AssertFailedException($"Unexpected request: {request.RequestName}");
        };
        fake.OnRetrieve = (_, id, _) => new Entity("incident", id)
        {
            ["statecode"] = new OptionSetValue(id == targetId ? 0 : 2),
            ["statuscode"] = new OptionSetValue(id == targetId ? 1 : 6)
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["subordinate_id"] = subordinateId.ToString("D"),
            ["update_content"] = new JsonObject { ["title"] = "Should be ignored" }
        });

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.MergeAsync(
            conn, "incident", targetId.ToString("D"), payload,
            AcceptConfirmation("confirmMergeRecord"), CancellationToken.None);

        var data = AssertSuccess(result, "merged");
        Assert.IsNotNull(capturedMerge);
        Assert.IsNull(capturedMerge!.UpdateContent, "Incident merge must ignore UpdateContent.");
        Assert.IsTrue(data.GetProperty("updateContentIgnored").GetBoolean());
        StringAssert.Contains(data.GetProperty("callerPrivilegesNote").GetString(), "caller's privileges");
    }

    [TestMethod]
    public async Task Merge_RejectsUnsupportedTableSameIdDryRunAndCancelConfirmation()
    {
        var idA = Guid.NewGuid();
        var idB = Guid.NewGuid();
        var writes = 0;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request =>
        {
            if (request is RetrieveAllEntitiesRequest)
                return AllEntitiesResponse(new EntityMetadata { LogicalName = "opportunity", SchemaName = "Opportunity" });
            writes++;
            return new OrganizationResponse();
        };

        using var conn = CreateBundle(fake);

        // 1) Unsupported table
        var unsupported = await RecordExtendedOperations.MergeAsync(
            conn, "opportunity", idA.ToString("D"),
            McpPayload.From(new JsonObject { ["subordinate_id"] = idB.ToString("D") }),
            AcceptConfirmation("confirmMergeRecord"), CancellationToken.None);
        AssertError(unsupported, "only supported for 'account', 'contact', 'lead', and 'incident'");

        // 2) Same target_id == subordinate_id
        var sameId = await RecordExtendedOperations.MergeAsync(
            conn, "account", idA.ToString("D"),
            McpPayload.From(new JsonObject { ["subordinate_id"] = idA.ToString("D") }),
            AcceptConfirmation("confirmMergeRecord"), CancellationToken.None);
        AssertError(sameId, "into itself");

        // 3) Cancel confirmation -> blocked, 0 writes
        var cancelled = await RecordExtendedOperations.MergeAsync(
            conn, "account", idA.ToString("D"),
            McpPayload.From(new JsonObject { ["subordinate_id"] = idB.ToString("D") }),
            CancelConfirmation(), CancellationToken.None);
        AssertBlocked(cancelled, "confirmation_declined");

        // 4) Dry-run -> not_executed, 0 writes
        using var dryConn = CreateBundle(fake, dryRun: true);
        var dryRun = await RecordExtendedOperations.MergeAsync(
            dryConn, "account", idA.ToString("D"),
            McpPayload.From(new JsonObject { ["subordinate_id"] = idB.ToString("D") }),
            null, CancellationToken.None);
        AssertDryRun(dryRun);

        Assert.AreEqual(0, writes);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L436.4 — qualify_lead
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task QualifyLead_Success_ReturnsCreatedEntities()
    {
        var leadId = Guid.NewGuid();
        var createdAccountId = Guid.NewGuid();
        var createdContactId = Guid.NewGuid();
        QualifyLeadRequest? captured = null;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveEntityRequest req when req.LogicalName == "lead" =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = "lead" } } },
            QualifyLeadRequest qualify => HandleQualify(qualify),
            _ => throw new AssertFailedException($"Unexpected request: {request.RequestName}")
        };
        fake.OnRetrieveMultiple = query => SdkMessageFound("QualifyLead", query);
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("lead", entityName);
            Assert.AreEqual(leadId, id);
            return new Entity("lead", leadId)
            {
                ["statecode"] = new OptionSetValue(0),
                ["statuscode"] = new OptionSetValue(1),
                ["fullname"] = "Jane Lead"
            };
        };

        OrganizationResponse HandleQualify(QualifyLeadRequest req)
        {
            captured = req;
            return new QualifyLeadResponse
            {
                Results =
                {
                    ["CreatedEntities"] = new EntityReferenceCollection
                    {
                        new EntityReference("account", createdAccountId) { Name = "New Account" },
                        new EntityReference("contact", createdContactId) { Name = "Jane Lead" }
                    }
                }
            };
        }

        var payload = McpPayload.From(new JsonObject
        {
            ["status"] = 3,
            ["create_account"] = true,
            ["create_contact"] = true,
            ["create_opportunity"] = false
        });

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.QualifyLeadAsync(
            conn, "lead", leadId.ToString("D"), payload,
            AcceptConfirmation("confirmQualifyLead"), CancellationToken.None);

        var data = AssertSuccess(result, "qualified");
        Assert.IsNotNull(captured);
        Assert.AreEqual(leadId, captured!.LeadId.Id);
        Assert.AreEqual(3, captured.Status.Value);
        Assert.IsTrue(captured.CreateAccount);
        Assert.IsTrue(captured.CreateContact);
        Assert.IsFalse(captured.CreateOpportunity);
        Assert.AreEqual(2, data.GetProperty("createdEntities").GetArrayLength());
    }

    [TestMethod]
    public async Task QualifyLead_BlocksWhenTableOrMessageMissing_InvalidState_DryRun_AndCancel()
    {
        var leadId = Guid.NewGuid();
        var writes = 0;

        // 1) DEVKITV4 simulation: missing table 'lead' and missing message 'QualifyLead'
        using (var fakeMissing = new FakeSdkClient())
        {
            fakeMissing.OnExecute = request =>
            {
                if (request is RetrieveEntityRequest)
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217), Message = "Entity lead does not exist." },
                        new FaultReason("Not found"));
                writes++;
                return new OrganizationResponse();
            };
            fakeMissing.OnRetrieveMultiple = _ => new EntityCollection();

            using var connMissing = CreateBundle(fakeMissing);
            var blocked = await RecordExtendedOperations.QualifyLeadAsync(
                connMissing, "lead", leadId.ToString("D"), McpPayload.From(null),
                AcceptConfirmation("confirmQualifyLead"), CancellationToken.None);

            AssertError(blocked, "missing table(s): lead");
            AssertError(blocked, "missing SDK message: QualifyLead");
            Assert.AreEqual("missing_table_or_message", blocked.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());
        }

        // 2) Invalid source state (already Qualified: statecode=1), dry-run, and cancel confirmation
        using (var fake = new FakeSdkClient())
        {
            var currentState = 1;
            fake.OnExecute = request =>
            {
                if (request is RetrieveEntityRequest req && req.LogicalName == "lead")
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = "lead" } } };
                writes++;
                return new OrganizationResponse();
            };
            fake.OnRetrieveMultiple = query => SdkMessageFound("QualifyLead", query);
            fake.OnRetrieve = (_, _, _) => new Entity("lead", leadId)
            {
                ["statecode"] = new OptionSetValue(currentState),
                ["statuscode"] = new OptionSetValue(3)
            };

            using var conn = CreateBundle(fake);
            var badState = await RecordExtendedOperations.QualifyLeadAsync(
                conn, "lead", leadId.ToString("D"), McpPayload.From(null),
                AcceptConfirmation("confirmQualifyLead"), CancellationToken.None);
            AssertError(badState, "not Open");
            Assert.AreEqual("invalid_state", badState.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

            currentState = 0;
            using var dryConn = CreateBundle(fake, dryRun: true);
            var dryRun = await RecordExtendedOperations.QualifyLeadAsync(
                dryConn, "lead", leadId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
            AssertDryRun(dryRun);

            var cancelled = await RecordExtendedOperations.QualifyLeadAsync(
                conn, "lead", leadId.ToString("D"), McpPayload.From(null), CancelConfirmation(), CancellationToken.None);
            AssertBlocked(cancelled, "confirmation_declined");
        }

        Assert.AreEqual(0, writes);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L436.4 — win_opportunity
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task WinOpportunity_Success_ReQueriesOpportunityAndCloseActivity()
    {
        var oppId = Guid.NewGuid();
        var closeActivityId = Guid.NewGuid();
        var won = false;
        WinOpportunityRequest? captured = null;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveEntityRequest req when req.LogicalName is "opportunity" or "opportunityclose" =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = req.LogicalName } } },
            WinOpportunityRequest win => HandleWin(win),
            _ => throw new AssertFailedException($"Unexpected request: {request.RequestName}")
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "sdkmessage")
                return SdkMessageFound("WinOpportunity", query);
            if (qe.EntityName == "opportunityclose")
            {
                return new EntityCollection([
                    new Entity("opportunityclose", closeActivityId)
                    {
                        ["subject"] = "Closed Won Q4",
                        ["actualrevenue"] = new Money(50000m)
                    }
                ]);
            }
            throw new AssertFailedException($"Unexpected query: {qe.EntityName}");
        };
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("opportunity", entityName);
            Assert.AreEqual(oppId, id);
            return new Entity("opportunity", oppId)
            {
                ["name"] = "Enterprise Deal",
                ["statecode"] = new OptionSetValue(won ? 1 : 0),
                ["statuscode"] = new OptionSetValue(won ? 3 : 1)
            };
        };

        OrganizationResponse HandleWin(WinOpportunityRequest req)
        {
            captured = req;
            won = true;
            return new WinOpportunityResponse();
        }

        var payload = McpPayload.From(new JsonObject
        {
            ["status"] = 3,
            ["subject"] = "Closed Won Q4",
            ["actual_revenue"] = 50000
        });

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.WinOpportunityAsync(
            conn, "opportunity", oppId.ToString("D"), payload,
            AcceptConfirmation("confirmWinOpportunity"), CancellationToken.None);

        var data = AssertSuccess(result, "won");
        Assert.IsNotNull(captured);
        Assert.AreEqual(oppId, captured!.OpportunityClose.GetAttributeValue<EntityReference>("opportunityid").Id);
        Assert.AreEqual(50000m, captured.OpportunityClose.GetAttributeValue<Money>("actualrevenue").Value);
        Assert.AreEqual(1, data.GetProperty("opportunityState").GetProperty("state").GetInt32());
        Assert.AreEqual(closeActivityId.ToString("D"), data.GetProperty("opportunityClose").GetProperty("id").GetString());
    }

    [TestMethod]
    public async Task WinOpportunity_BlocksWhenTableOrMessageMissing_InvalidState_DryRun_AndCancel()
    {
        var oppId = Guid.NewGuid();
        var writes = 0;

        // 1) DEVKITV4 simulation: missing opportunity & opportunityclose & WinOpportunity
        using (var fakeMissing = new FakeSdkClient())
        {
            fakeMissing.OnExecute = request =>
            {
                if (request is RetrieveEntityRequest)
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217), Message = "Entity not found." },
                        new FaultReason("Not found"));
                writes++;
                return new OrganizationResponse();
            };
            fakeMissing.OnRetrieveMultiple = _ => new EntityCollection();

            using var connMissing = CreateBundle(fakeMissing);
            var blocked = await RecordExtendedOperations.WinOpportunityAsync(
                connMissing, "opportunity", oppId.ToString("D"), McpPayload.From(null),
                AcceptConfirmation("confirmWinOpportunity"), CancellationToken.None);

            AssertError(blocked, "opportunity, opportunityclose");
            AssertError(blocked, "WinOpportunity");
            Assert.AreEqual("missing_table_or_message", blocked.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());
        }

        // 2) Non-Open opportunity, dry-run, cancel confirmation
        using (var fake = new FakeSdkClient())
        {
            var currentState = 2; // Lost
            fake.OnExecute = request =>
            {
                if (request is RetrieveEntityRequest req && req.LogicalName is "opportunity" or "opportunityclose")
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = req.LogicalName } } };
                writes++;
                return new OrganizationResponse();
            };
            fake.OnRetrieveMultiple = query => SdkMessageFound("WinOpportunity", query);
            fake.OnRetrieve = (_, _, _) => new Entity("opportunity", oppId)
            {
                ["statecode"] = new OptionSetValue(currentState),
                ["statuscode"] = new OptionSetValue(4)
            };

            using var conn = CreateBundle(fake);
            var badState = await RecordExtendedOperations.WinOpportunityAsync(
                conn, "opportunity", oppId.ToString("D"), McpPayload.From(null),
                AcceptConfirmation("confirmWinOpportunity"), CancellationToken.None);
            AssertError(badState, "not Open");

            currentState = 0;
            using var dryConn = CreateBundle(fake, dryRun: true);
            AssertDryRun(await RecordExtendedOperations.WinOpportunityAsync(
                dryConn, "opportunity", oppId.ToString("D"), McpPayload.From(null), null, CancellationToken.None));

            AssertBlocked(await RecordExtendedOperations.WinOpportunityAsync(
                conn, "opportunity", oppId.ToString("D"), McpPayload.From(null), CancelConfirmation(), CancellationToken.None),
                "confirmation_declined");
        }

        Assert.AreEqual(0, writes);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L436.4 — close_incident
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task CloseIncident_Success_ReQueriesIncidentAndResolutionActivity()
    {
        var incidentId = Guid.NewGuid();
        var resolutionId = Guid.NewGuid();
        var closed = false;
        CloseIncidentRequest? captured = null;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request switch
        {
            RetrieveEntityRequest req when req.LogicalName is "incident" or "incidentresolution" =>
                new RetrieveEntityResponse { Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = req.LogicalName } } },
            CloseIncidentRequest close => HandleClose(close),
            _ => throw new AssertFailedException($"Unexpected request: {request.RequestName}")
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "sdkmessage")
                return SdkMessageFound("CloseIncident", query);
            if (qe.EntityName == "incidentresolution")
            {
                return new EntityCollection([
                    new Entity("incidentresolution", resolutionId)
                    {
                        ["subject"] = "Issue Fixed",
                        ["timespent"] = 30
                    }
                ]);
            }
            throw new AssertFailedException($"Unexpected query: {qe.EntityName}");
        };
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("incident", entityName);
            Assert.AreEqual(incidentId, id);
            return new Entity("incident", incidentId)
            {
                ["title"] = "Login Issue",
                ["statecode"] = new OptionSetValue(closed ? 1 : 0),
                ["statuscode"] = new OptionSetValue(closed ? 5 : 1)
            };
        };

        OrganizationResponse HandleClose(CloseIncidentRequest req)
        {
            captured = req;
            closed = true;
            return new CloseIncidentResponse();
        }

        var payload = McpPayload.From(new JsonObject
        {
            ["status"] = 5,
            ["subject"] = "Issue Fixed",
            ["time_spent"] = 30
        });

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.CloseIncidentAsync(
            conn, "incident", incidentId.ToString("D"), payload,
            AcceptConfirmation("confirmCloseIncident"), CancellationToken.None);

        var data = AssertSuccess(result, "closed");
        Assert.IsNotNull(captured);
        Assert.AreEqual(incidentId, captured!.IncidentResolution.GetAttributeValue<EntityReference>("incidentid").Id);
        Assert.AreEqual(30, captured.IncidentResolution.GetAttributeValue<int>("timespent"));
        Assert.AreEqual(1, data.GetProperty("incidentState").GetProperty("state").GetInt32());
        Assert.AreEqual(resolutionId.ToString("D"), data.GetProperty("incidentResolution").GetProperty("id").GetString());
    }

    [TestMethod]
    public async Task CloseIncident_BlocksWhenTableOrMessageMissing_InvalidState_DryRun_AndCancel()
    {
        var incidentId = Guid.NewGuid();
        var writes = 0;

        // 1) DEVKITV4 simulation: missing incident, incidentresolution, CloseIncident
        // Also ensures fuzzy-matched entity names are NOT accepted (exact logical name check).
        using (var fakeMissing = new FakeSdkClient())
        {
            fakeMissing.OnExecute = request =>
            {
                if (request is RetrieveEntityRequest)
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217), Message = "Entity not found." },
                        new FaultReason("Not found"));
                writes++;
                return new OrganizationResponse();
            };
            fakeMissing.OnRetrieveMultiple = _ => new EntityCollection();

            using var connMissing = CreateBundle(fakeMissing);
            var blocked = await RecordExtendedOperations.CloseIncidentAsync(
                connMissing, "incident", incidentId.ToString("D"), McpPayload.From(null),
                AcceptConfirmation("confirmCloseIncident"), CancellationToken.None);

            AssertError(blocked, "incident, incidentresolution");
            AssertError(blocked, "CloseIncident");
            Assert.AreEqual("missing_table_or_message", blocked.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());
        }

        // 2) Non-Active incident, dry-run, cancel confirmation
        using (var fake = new FakeSdkClient())
        {
            var currentState = 1; // Resolved
            fake.OnExecute = request =>
            {
                if (request is RetrieveEntityRequest req && req.LogicalName is "incident" or "incidentresolution")
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = new EntityMetadata { LogicalName = req.LogicalName } } };
                writes++;
                return new OrganizationResponse();
            };
            fake.OnRetrieveMultiple = query => SdkMessageFound("CloseIncident", query);
            fake.OnRetrieve = (_, _, _) => new Entity("incident", incidentId)
            {
                ["statecode"] = new OptionSetValue(currentState),
                ["statuscode"] = new OptionSetValue(5)
            };

            using var conn = CreateBundle(fake);
            var badState = await RecordExtendedOperations.CloseIncidentAsync(
                conn, "incident", incidentId.ToString("D"), McpPayload.From(null),
                AcceptConfirmation("confirmCloseIncident"), CancellationToken.None);
            AssertError(badState, "not Active");

            currentState = 0;
            using var dryConn = CreateBundle(fake, dryRun: true);
            AssertDryRun(await RecordExtendedOperations.CloseIncidentAsync(
                dryConn, "incident", incidentId.ToString("D"), McpPayload.From(null), null, CancellationToken.None));

            AssertBlocked(await RecordExtendedOperations.CloseIncidentAsync(
                conn, "incident", incidentId.ToString("D"), McpPayload.From(null), CancelConfirmation(), CancellationToken.None),
                "confirmation_declined");
        }

        Assert.AreEqual(0, writes);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L436.5 — send_email
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    [DataRow(0, 6, "accepted", "pending")] // PendingSend
    [DataRow(0, 7, "accepted", "pending")] // Sending
    [DataRow(1, 3, "sent", "sent")]        // Sent / Completed
    public async Task SendEmail_Success_DistinguishesPendingVsSent(int afterState, int afterStatus, string expectedStatus, string expectedDelivery)
    {
        var emailId = Guid.NewGuid();
        var sent = false;
        SendEmailRequest? captured = null;

        using var fake = new FakeSdkClient();
        fake.OnExecute = request =>
        {
            if (request is SendEmailRequest send)
            {
                captured = send;
                sent = true;
                return new SendEmailResponse { Results = { ["Subject"] = "Monthly Invoice" } };
            }
            throw new AssertFailedException($"Unexpected request: {request.RequestName}");
        };
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("email", entityName);
            Assert.AreEqual(emailId, id);
            return sent
                ? new Entity("email", emailId)
                {
                    ["subject"] = "Monthly Invoice",
                    ["statecode"] = new OptionSetValue(afterState),
                    ["statuscode"] = new OptionSetValue(afterStatus)
                }
                : BuildDraftEmail(emailId, hasFrom: true, hasTo: true);
        };

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.SendEmailAsync(
            conn, "email", emailId.ToString("D"), McpPayload.From(new JsonObject { ["tracking_token"] = "CRM:0001" }),
            AcceptConfirmation("confirmSendEmail"), CancellationToken.None);

        var data = AssertSuccess(result, expectedStatus);
        Assert.IsNotNull(captured);
        Assert.AreEqual(emailId, captured!.EmailId);
        Assert.IsTrue(captured.IssueSend);
        Assert.AreEqual("CRM:0001", captured.TrackingToken);
        Assert.AreEqual(expectedDelivery, data.GetProperty("deliveryStatus").GetString());
    }

    [TestMethod]
    [DataRow(0, 6)] // PendingSend
    [DataRow(1, 3)] // Sent
    [DataRow(2, 5)] // Canceled
    public async Task SendEmail_BlocksNonDraftAndDuplicateSend(int stateCode, int statusCode)
    {
        var emailId = Guid.NewGuid();
        var writes = 0;

        using var fake = new FakeSdkClient();
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieve = (_, _, _) => BuildDraftEmail(emailId, hasFrom: true, hasTo: true, stateCode: stateCode, statusCode: statusCode);

        using var conn = CreateBundle(fake);
        var result = await RecordExtendedOperations.SendEmailAsync(
            conn, "email", emailId.ToString("D"), McpPayload.From(null),
            AcceptConfirmation("confirmSendEmail"), CancellationToken.None);

        AssertError(result, "not in Draft status");
        Assert.AreEqual("invalid_state", result.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task SendEmail_BlocksMissingFromOrTo_DryRun_AndCancelConfirmation()
    {
        var emailId = Guid.NewGuid();
        var writes = 0;
        var hasFrom = false;
        var hasTo = true;

        using var fake = new FakeSdkClient();
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieve = (_, _, _) => BuildDraftEmail(emailId, hasFrom: hasFrom, hasTo: hasTo);

        using var conn = CreateBundle(fake);

        // 1) Missing 'from'
        var noFrom = await RecordExtendedOperations.SendEmailAsync(
            conn, "email", emailId.ToString("D"), McpPayload.From(null),
            AcceptConfirmation("confirmSendEmail"), CancellationToken.None);
        AssertError(noFrom, "missing a 'from' sender");
        Assert.AreEqual("missing_party", noFrom.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        // 2) Missing 'to'
        hasFrom = true;
        hasTo = false;
        var noTo = await RecordExtendedOperations.SendEmailAsync(
            conn, "email", emailId.ToString("D"), McpPayload.From(null),
            AcceptConfirmation("confirmSendEmail"), CancellationToken.None);
        AssertError(noTo, "missing 'to' recipient");
        Assert.AreEqual("missing_party", noTo.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        // 3) Valid draft + dry-run -> 0 writes
        hasTo = true;
        using var dryConn = CreateBundle(fake, dryRun: true);
        AssertDryRun(await RecordExtendedOperations.SendEmailAsync(
            dryConn, "email", emailId.ToString("D"), McpPayload.From(null), null, CancellationToken.None));

        // 4) Valid draft + cancel confirmation -> 0 writes
        AssertBlocked(await RecordExtendedOperations.SendEmailAsync(
            conn, "email", emailId.ToString("D"), McpPayload.From(null), CancelConfirmation(), CancellationToken.None),
            "confirmation_declined");

        Assert.AreEqual(0, writes);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Test Fixture Helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("test-env", fake.Client, dryRun, null, fake.Client, fake.Client, null, null, null, null, bypassElicitation: false);

    private static RetrieveAllEntitiesResponse AllEntitiesResponse(params EntityMetadata[] entities) =>
        new() { Results = { ["EntityMetadata"] = entities } };

    private static EntityMetadata BuildAccountMetadataWithCompositeKey()
    {
        var meta = new EntityMetadata { LogicalName = "account", SchemaName = "Account" };
        var attrs = new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "country", SchemaName = "country" },
            new StringAttributeMetadata { LogicalName = "code", SchemaName = "code" },
            new StringAttributeMetadata { LogicalName = "name", SchemaName = "name" }
        };
        var key = new EntityKeyMetadata
        {
            LogicalName = "devkit_country_code_key",
            KeyAttributes = ["country", "code"]
        };
        SetProperty(meta, nameof(EntityMetadata.Attributes), attrs);
        SetProperty(meta, nameof(EntityMetadata.Keys), new[] { key });
        return meta;
    }

    private static void SetProperty(object target, string propertyName, object value)
    {
        var prop = target.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"Property '{propertyName}' not found on {target.GetType().Name}.");
        prop.SetValue(target, value);
    }

    private static EntityCollection SdkMessageFound(string expectedName, QueryBase query)
    {
        var qe = (QueryExpression)query;
        Assert.AreEqual("sdkmessage", qe.EntityName);
        var queriedName = qe.Criteria.Conditions.Single().Values.Single()?.ToString();
        if (string.Equals(queriedName, expectedName, StringComparison.Ordinal))
            return new EntityCollection([new Entity("sdkmessage", Guid.NewGuid()) { ["name"] = expectedName }]);
        return new EntityCollection();
    }

    private static Entity BuildDraftEmail(Guid emailId, bool hasFrom, bool hasTo, int stateCode = 0, int statusCode = 1)
    {
        var email = new Entity("email", emailId)
        {
            ["subject"] = "Monthly Invoice",
            ["statecode"] = new OptionSetValue(stateCode),
            ["statuscode"] = new OptionSetValue(statusCode)
        };
        if (hasFrom)
        {
            email["from"] = new EntityCollection([
                new Entity("activityparty") { ["partyid"] = new EntityReference("systemuser", Guid.NewGuid()) }
            ]);
        }
        if (hasTo)
        {
            email["to"] = new EntityCollection([
                new Entity("activityparty") { ["partyid"] = new EntityReference("contact", Guid.NewGuid()) }
            ]);
        }
        return email;
    }

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptConfirmation(string fieldName) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [fieldName] = JsonSerializer.SerializeToElement(true)
            }
        });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> CancelConfirmation() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "cancel" });

    private static JsonElement AssertSuccess(CallToolResult result, string expectedStatus)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        var data = result.StructuredContent!.Value;
        Assert.AreEqual(expectedStatus, data.GetProperty("status").GetString());
        return data;
    }

    private static void AssertDryRun(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[DryRun] ");
        Assert.AreEqual("not_executed", result.StructuredContent!.Value.GetProperty("status").GetString());
    }

    private static void AssertBlocked(CallToolResult result, string expectedStatus)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.StartsWith(Text(result), "[Blocked] ");
        var data = result.StructuredContent!.Value;
        Assert.AreEqual(expectedStatus, data.GetProperty("status").GetString());
        Assert.IsFalse(data.GetProperty("executed").GetBoolean());
    }

    private static void AssertError(CallToolResult result, string expectedSubstring)
    {
        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), expectedSubstring);
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
}
