#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class ManageRecordToolTests_ConnectionsStep10
{
    // ─────────────────────────────────────────────────────────────────────────
    // manage_admin / connection_role (L552.1)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task ConnectionRole_ListAndDetail_ReturnsObjectTypesAndReciprocalRoles_ZeroWrites()
    {
        var roleId = Guid.NewGuid();
        var partnerRoleId = Guid.NewGuid();
        var writes = 0;

        using var fake = new FakeSdkClient();
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };
        fake.OnExecute = _ => { writes++; return new OrganizationResponse(); };
        fake.OnRetrieve = (entity, id, _) =>
        {
            Assert.AreEqual("connectionrole", entity);
            if (id == roleId)
                return BuildRole(roleId, "Partner", 1, "External partner");
            if (id == partnerRoleId)
                return BuildRole(partnerRoleId, "Customer", 1, "Customer side");
            throw new InvalidOperationException($"Unexpected retrieve {entity} {id}");
        };
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            Assert.AreNotEqual("connectionreference", qe.EntityName);
            return qe.EntityName switch
            {
                "connectionrole" => new EntityCollection([BuildRole(roleId, "Partner", 1, "External partner")]),
                "connectionroleobjecttypecode" => new EntityCollection([
                    new Entity("connectionroleobjecttypecode", Guid.NewGuid())
                    {
                        ["connectionroleid"] = new EntityReference("connectionrole", roleId),
                        ["associatedobjecttypecode"] = "account"
                    },
                    new Entity("connectionroleobjecttypecode", Guid.NewGuid())
                    {
                        ["connectionroleid"] = new EntityReference("connectionrole", roleId),
                        ["associatedobjecttypecode"] = "contact"
                    }
                ]),
                "connectionroleassociation" => new EntityCollection([
                    new Entity("connectionroleassociation", Guid.NewGuid())
                    {
                        ["connectionroleid"] = roleId,
                        ["associatedconnectionroleid"] = partnerRoleId
                    }
                ]),
                _ => new EntityCollection()
            };
        };

        using var conn = CreateBundle(fake);

        var listResult = await ConnectionRoleOperations.RunAsync(conn, "list", null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(listResult.IsError == true, Text(listResult));
        var listData = listResult.StructuredContent!.Value;
        Assert.AreEqual(1, listData.GetProperty("total_count").GetInt32());

        var detailResult = await ConnectionRoleOperations.RunAsync(conn, "detail", roleId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detailResult.IsError == true, Text(detailResult));
        var detailData = detailResult.StructuredContent!.Value;
        var objectTypes = detailData.GetProperty("object_types").EnumerateArray().Select(e => e.GetString()).ToArray();
        CollectionAssert.AreEquivalent(new[] { "account", "contact" }, objectTypes);
        Assert.IsFalse(detailData.GetProperty("applies_to_all_types").GetBoolean());
        Assert.AreEqual(1, detailData.GetProperty("associated_roles").GetArrayLength());
        Assert.AreEqual(partnerRoleId.ToString("D"), detailData.GetProperty("associated_roles")[0].GetProperty("connectionrole_id").GetString());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task ConnectionRole_Create_CreatesRoleAndObjectTypeCodes_AndSupportsDryRun()
    {
        var createdRoleId = Guid.NewGuid();
        var createdEntities = new List<Entity>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnCreate = entity =>
        {
            Assert.AreNotEqual("connectionreference", entity.LogicalName);
            createdEntities.Add(entity);
            return entity.LogicalName == "connectionrole" ? createdRoleId : Guid.NewGuid();
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["name"] = "Advisor",
            ["category"] = "stakeholder",
            ["description"] = "Strategic advisor role",
            ["object_types"] = new JsonArray("account", "contact")
        });

        // 1) Dry-run -> 0 writes
        using (var dryConn = CreateBundle(fake, dryRun: true))
        {
            var dryResult = await ConnectionRoleOperations.RunAsync(dryConn, "create", null, payload, null, CancellationToken.None);
            AssertDryRun(dryResult);
            Assert.AreEqual(0, createdEntities.Count);
        }

        // 2) Live create -> creates connectionrole + 2 connectionroleobjecttypecode rows
        using (var conn = CreateBundle(fake))
        {
            var result = await ConnectionRoleOperations.RunAsync(conn, "create", null, payload, null, CancellationToken.None);
            var data = AssertSuccess(result, "created");
            Assert.AreEqual(createdRoleId.ToString("D"), data.GetProperty("connectionrole_id").GetString());
            Assert.AreEqual(1000, data.GetProperty("category").GetInt32());
            Assert.AreEqual(3, createdEntities.Count);
            Assert.AreEqual("connectionrole", createdEntities[0].LogicalName);
            Assert.AreEqual(2, createdEntities.Count(e => e.LogicalName == "connectionroleobjecttypecode"));
        }
    }

    [TestMethod]
    public async Task ConnectionRole_Update_DiffsObjectTypeCodesAndFields()
    {
        var roleId = Guid.NewGuid();
        var existingAccountOtcId = Guid.NewGuid();
        var existingLeadOtcId = Guid.NewGuid();
        var updated = new List<Entity>();
        var created = new List<Entity>();
        var deleted = new List<(string Entity, Guid Id)>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => BuildRole(id, "Advisor", 1, "Old");
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "connectionroleobjecttypecode")
            {
                return new EntityCollection([
                    new Entity("connectionroleobjecttypecode", existingAccountOtcId) { ["associatedobjecttypecode"] = "account" },
                    new Entity("connectionroleobjecttypecode", existingLeadOtcId) { ["associatedobjecttypecode"] = "lead" }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnUpdate = e => updated.Add(e);
        fake.OnCreate = e => { created.Add(e); return Guid.NewGuid(); };
        fake.OnDelete = (ent, id) => deleted.Add((ent, id));

        var payload = McpPayload.From(new JsonObject
        {
            ["description"] = "Updated description",
            ["object_types"] = new JsonArray("account", "contact")
        });

        using var conn = CreateBundle(fake);
        var result = await ConnectionRoleOperations.RunAsync(conn, "update", roleId.ToString("D"), payload, null, CancellationToken.None);

        AssertSuccess(result, "updated");
        Assert.AreEqual(1, updated.Count);
        Assert.AreEqual("Updated description", updated[0].GetAttributeValue<string>("description"));
        Assert.AreEqual(1, created.Count);
        Assert.AreEqual("contact", created[0].GetAttributeValue<string>("associatedobjecttypecode"));
        Assert.AreEqual(1, deleted.Count);
        Assert.AreEqual(("connectionroleobjecttypecode", existingLeadOtcId), deleted[0]);
    }

    [TestMethod]
    public async Task ConnectionRole_AssociateAndDisassociateRoles_UsesRelationshipAndBlocksDuplicate()
    {
        var roleA = Guid.NewGuid();
        var roleB = Guid.NewGuid();
        var alreadyAssociated = false;
        var executedRequests = new List<OrganizationRequest>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => id == roleA ? BuildRole(roleA, "Mentor", 1) : BuildRole(roleB, "Mentee", 1);
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "connectionroleassociation" && alreadyAssociated)
            {
                return new EntityCollection([
                    new Entity("connectionroleassociation", Guid.NewGuid())
                    {
                        ["connectionroleid"] = roleA,
                        ["associatedconnectionroleid"] = roleB
                    }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            executedRequests.Add(req);
            return new OrganizationResponse();
        };

        var payload = McpPayload.From(new JsonObject { ["associated_role_id"] = roleB.ToString("D") });

        using var conn = CreateBundle(fake);

        // 1) Associate succeeds via AssociateRequest with connectionroleassociation_association
        var assocResult = await ConnectionRoleOperations.RunAsync(conn, "associate_roles", roleA.ToString("D"), payload, null, CancellationToken.None);
        AssertSuccess(assocResult, "associated");
        Assert.AreEqual(1, executedRequests.Count);
        var assocReq = (AssociateRequest)executedRequests[0];
        Assert.AreEqual("connectionroleassociation_association", assocReq.Relationship.SchemaName);
        Assert.AreEqual(roleA, assocReq.Target.Id);
        Assert.AreEqual(roleB, assocReq.RelatedEntities[0].Id);

        // 2) Duplicate association blocked with 0 additional writes
        alreadyAssociated = true;
        var dupResult = await ConnectionRoleOperations.RunAsync(conn, "associate_roles", roleA.ToString("D"), payload, null, CancellationToken.None);
        AssertError(dupResult, "already associated");
        Assert.AreEqual("duplicate_association", dupResult.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual(1, executedRequests.Count);

        // 3) Disassociate succeeds via DisassociateRequest
        var disassocResult = await ConnectionRoleOperations.RunAsync(conn, "disassociate_roles", roleA.ToString("D"), payload, null, CancellationToken.None);
        AssertSuccess(disassocResult, "disassociated");
        Assert.AreEqual(2, executedRequests.Count);
        var disassocReq = (DisassociateRequest)executedRequests[1];
        Assert.AreEqual("connectionroleassociation_association", disassocReq.Relationship.SchemaName);
    }

    [TestMethod]
    public async Task ConnectionRole_Delete_BlockedWhenInUse_ZeroWrites()
    {
        var roleId = Guid.NewGuid();
        var referencingConnectionId = Guid.NewGuid();
        var deleteCount = 0;

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => BuildRole(id, "InUseRole", 1);
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "connection")
            {
                return new EntityCollection([
                    new Entity("connection", referencingConnectionId)
                    {
                        ["record1roleid"] = new EntityReference("connectionrole", roleId)
                    }
                ]);
            }
            return new EntityCollection();
        };
        fake.OnDelete = (_, _) => { deleteCount++; };

        using var conn = CreateBundle(fake);
        var result = await ConnectionRoleOperations.RunAsync(
            conn, "delete", roleId.ToString("D"), McpPayload.From(null),
            AcceptConfirmation("confirmDeleteConnectionRole"), CancellationToken.None);

        AssertError(result, "still referenced");
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("blocked_in_use", details.GetProperty("status").GetString());
        Assert.AreEqual(1, details.GetProperty("referencing_connection_count").GetInt32());
        Assert.AreEqual(0, deleteCount);
    }

    [TestMethod]
    public async Task ConnectionRole_Delete_DryRun_Declined_AndAcceptedConfirmation()
    {
        var roleId = Guid.NewGuid();
        var deletedIds = new List<Guid>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => BuildRole(id, "UnusedRole", 1);
        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnDelete = (entity, id) =>
        {
            Assert.AreEqual("connectionrole", entity);
            deletedIds.Add(id);
        };

        // 1) Dry-run -> 0 writes
        using (var dryConn = CreateBundle(fake, dryRun: true))
        {
            var dryResult = await ConnectionRoleOperations.RunAsync(
                dryConn, "delete", roleId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
            AssertDryRun(dryResult);
            Assert.AreEqual(0, deletedIds.Count);
        }

        using var conn = CreateBundle(fake);

        // 2) Declined confirmation -> 0 writes
        var declined = await ConnectionRoleOperations.RunAsync(
            conn, "delete", roleId.ToString("D"), McpPayload.From(null),
            CancelConfirmation(), CancellationToken.None);
        AssertBlocked(declined, "confirmation_declined");
        Assert.AreEqual(0, deletedIds.Count);

        // 3) Accepted confirmation -> deletes role
        var accepted = await ConnectionRoleOperations.RunAsync(
            conn, "delete", roleId.ToString("D"), McpPayload.From(null),
            AcceptConfirmation("confirmDeleteConnectionRole"), CancellationToken.None);
        AssertSuccess(accepted, "deleted");
        CollectionAssert.AreEqual(new[] { roleId }, deletedIds);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // manage_data / connection (L552.1)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Connection_Create_Success_AndDryRun_ValidatesMetadataRolesAndDates()
    {
        var a1 = Guid.NewGuid();
        var b1 = Guid.NewGuid();
        var role1 = Guid.NewGuid();
        var role2 = Guid.NewGuid();
        var createdId = Guid.NewGuid();
        var createdEntities = new List<Entity>();

        using var fake = BuildConnectionFake(
            connectionsEnabledByTable: new Dictionary<string, bool> { ["account"] = true, ["contact"] = true },
            roles: [BuildRole(role1, "Employer", 1), BuildRole(role2, "Employee", 1)],
            roleObjectTypes: new Dictionary<Guid, string[]> { [role1] = ["account"], [role2] = ["contact"] },
            rolePairs: [(role1, role2)],
            existingConnections: []);
        fake.OnCreate = e =>
        {
            Assert.AreEqual("connection", e.LogicalName);
            createdEntities.Add(e);
            return createdId;
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["record1_entity"] = "account",
            ["record1_id"] = a1.ToString("D"),
            ["record1_role_id"] = role1.ToString("D"),
            ["record2_entity"] = "contact",
            ["record2_id"] = b1.ToString("D"),
            ["record2_role_id"] = role2.ToString("D"),
            ["effective_start"] = "2026-01-01T00:00:00Z",
            ["effective_end"] = "2026-12-31T00:00:00Z",
            ["description"] = "Active employment"
        });

        // 1) Dry-run -> 0 writes
        using (var dryConn = CreateBundle(fake, dryRun: true))
        {
            var dryResult = await ConnectionOperations.RunAsync(dryConn, "create", null, null, payload, null, CancellationToken.None);
            AssertDryRun(dryResult);
            Assert.AreEqual(0, createdEntities.Count);
        }

        // 2) Live create -> 1 write
        using var conn = CreateBundle(fake);
        var result = await ConnectionOperations.RunAsync(conn, "create", null, null, payload, null, CancellationToken.None);
        var data = AssertSuccess(result, "created");
        Assert.AreEqual(createdId.ToString("D"), data.GetProperty("connection_id").GetString());
        Assert.AreEqual(1, createdEntities.Count);
        Assert.AreEqual(a1, createdEntities[0].GetAttributeValue<EntityReference>("record1id").Id);
        Assert.AreEqual(b1, createdEntities[0].GetAttributeValue<EntityReference>("record2id").Id);
    }

    [TestMethod]
    public async Task Connection_Create_BlocksReverseDuplicate_ZeroWrites()
    {
        // L552.1 test case: A1 and B1 already have reciprocal roles (R1, R2);
        // attempting reverse B1 -> A1 with (R2, R1) must detect duplicate and block with 0 writes.
        var a1 = Guid.NewGuid();
        var b1 = Guid.NewGuid();
        var role1 = Guid.NewGuid();
        var role2 = Guid.NewGuid();
        var existingConnId = Guid.NewGuid();
        var writes = 0;

        var existingConnection = BuildConnection(existingConnId, "account", a1, role1, "contact", b1, role2);

        using var fake = BuildConnectionFake(
            connectionsEnabledByTable: new Dictionary<string, bool> { ["account"] = true, ["contact"] = true },
            roles: [BuildRole(role1, "Employer", 1), BuildRole(role2, "Employee", 1)],
            roleObjectTypes: new Dictionary<Guid, string[]> { [role1] = ["account"], [role2] = ["contact"] },
            rolePairs: [(role1, role2)],
            existingConnections: [existingConnection]);
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        // Attempt reverse direction: B1 (contact, role2) -> A1 (account, role1)
        var reversePayload = McpPayload.From(new JsonObject
        {
            ["record1_entity"] = "contact",
            ["record1_id"] = b1.ToString("D"),
            ["record1_role_id"] = role2.ToString("D"),
            ["record2_entity"] = "account",
            ["record2_id"] = a1.ToString("D"),
            ["record2_role_id"] = role1.ToString("D")
        });

        using var conn = CreateBundle(fake);
        var result = await ConnectionOperations.RunAsync(conn, "create", null, null, reversePayload, null, CancellationToken.None);

        AssertError(result, "reverse connection already exists");
        var details = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("duplicate_reverse_connection", details.GetProperty("errorKind").GetString());
        Assert.AreEqual("reverse", details.GetProperty("direction").GetString());
        Assert.AreEqual(existingConnId.ToString("D"), details.GetProperty("existing_connection_id").GetString());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Connection_Create_BlocksIncompatibleRoleEntity_AndUnassociatedRolePair_ZeroWrites()
    {
        var a1 = Guid.NewGuid();
        var b1 = Guid.NewGuid();
        var accountOnlyRole = Guid.NewGuid();
        var contactOnlyRole = Guid.NewGuid();
        var unrelatedRole = Guid.NewGuid();
        var writes = 0;

        using var fake = BuildConnectionFake(
            connectionsEnabledByTable: new Dictionary<string, bool> { ["account"] = true, ["contact"] = true },
            roles:
            [
                BuildRole(accountOnlyRole, "AccountRole", 1),
                BuildRole(contactOnlyRole, "ContactRole", 1),
                BuildRole(unrelatedRole, "UnrelatedRole", 1)
            ],
            roleObjectTypes: new Dictionary<Guid, string[]>
            {
                [accountOnlyRole] = ["account"],
                [contactOnlyRole] = ["contact"],
                [unrelatedRole] = ["contact"]
            },
            rolePairs: [(accountOnlyRole, contactOnlyRole)],
            existingConnections: []);
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        using var conn = CreateBundle(fake);

        // 1) Role restricted to 'account' applied to 'contact' -> incompatible_role_entity
        var wrongEntityPayload = McpPayload.From(new JsonObject
        {
            ["record1_entity"] = "contact",
            ["record1_id"] = b1.ToString("D"),
            ["record1_role_id"] = accountOnlyRole.ToString("D"),
            ["record2_entity"] = "account",
            ["record2_id"] = a1.ToString("D"),
            ["record2_role_id"] = contactOnlyRole.ToString("D")
        });
        var wrongEntityResult = await ConnectionOperations.RunAsync(conn, "create", null, null, wrongEntityPayload, null, CancellationToken.None);
        AssertError(wrongEntityResult, "not allowed for table 'contact'");
        Assert.AreEqual("incompatible_role_entity", wrongEntityResult.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        // 2) Two roles valid for their entities, but NOT reciprocally associated -> incompatible_role_pair
        var unassociatedPairPayload = McpPayload.From(new JsonObject
        {
            ["record1_entity"] = "account",
            ["record1_id"] = a1.ToString("D"),
            ["record1_role_id"] = accountOnlyRole.ToString("D"),
            ["record2_entity"] = "contact",
            ["record2_id"] = b1.ToString("D"),
            ["record2_role_id"] = unrelatedRole.ToString("D")
        });
        var unassociatedResult = await ConnectionOperations.RunAsync(conn, "create", null, null, unassociatedPairPayload, null, CancellationToken.None);
        AssertError(unassociatedResult, "not associated as matching reciprocal roles");
        Assert.AreEqual("incompatible_role_pair", unassociatedResult.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Connection_Create_BlocksTableWithoutConnectionsEnabled_ReversedDates_AndSelfConnection_ZeroWrites()
    {
        var a1 = Guid.NewGuid();
        var b1 = Guid.NewGuid();
        var writes = 0;

        using var fake = BuildConnectionFake(
            connectionsEnabledByTable: new Dictionary<string, bool> { ["account"] = true, ["custom_disabled"] = false },
            roles: [],
            roleObjectTypes: new Dictionary<Guid, string[]>(),
            rolePairs: [],
            existingConnections: []);
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        using var conn = CreateBundle(fake);

        // 1) Reversed effective dates -> invalid_date_range
        var reversedDatesPayload = McpPayload.From(new JsonObject
        {
            ["record1_entity"] = "account",
            ["record1_id"] = a1.ToString("D"),
            ["record2_entity"] = "account",
            ["record2_id"] = b1.ToString("D"),
            ["effective_start"] = "2026-12-31T00:00:00Z",
            ["effective_end"] = "2026-01-01T00:00:00Z"
        });
        var reversedResult = await ConnectionOperations.RunAsync(conn, "create", null, null, reversedDatesPayload, null, CancellationToken.None);
        AssertError(reversedResult, "cannot be later than effective_end");
        Assert.AreEqual("invalid_date_range", reversedResult.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        // 2) Self-connection -> same_record
        var selfPayload = McpPayload.From(new JsonObject
        {
            ["record1_entity"] = "account",
            ["record1_id"] = a1.ToString("D"),
            ["record2_entity"] = "account",
            ["record2_id"] = a1.ToString("D")
        });
        var selfResult = await ConnectionOperations.RunAsync(conn, "create", null, null, selfPayload, null, CancellationToken.None);
        AssertError(selfResult, "to itself");
        Assert.AreEqual("same_record", selfResult.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        // 3) Table with IsConnectionsEnabled = false -> connections_not_enabled
        var disabledTablePayload = McpPayload.From(new JsonObject
        {
            ["record1_entity"] = "account",
            ["record1_id"] = a1.ToString("D"),
            ["record2_entity"] = "custom_disabled",
            ["record2_id"] = b1.ToString("D")
        });
        var disabledResult = await ConnectionOperations.RunAsync(conn, "create", null, null, disabledTablePayload, null, CancellationToken.None);
        AssertError(disabledResult, "IsConnectionsEnabled = false");
        Assert.AreEqual("connections_not_enabled", disabledResult.StructuredContent!.Value.GetProperty("details").GetProperty("errorKind").GetString());

        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task Connection_List_BidirectionalQuery_DeduplicatesReciprocalMirrorRows()
    {
        var a1 = Guid.NewGuid();
        var b1 = Guid.NewGuid();
        var c1 = Guid.NewGuid();
        var role1 = Guid.NewGuid();
        var role2 = Guid.NewGuid();

        var forwardId = Guid.NewGuid();
        var mirrorId = Guid.NewGuid();
        var noLinkForwardId = Guid.NewGuid();
        var noLinkMirrorId = Guid.NewGuid();

        // Pair 1: linked via relatedconnectionid
        var forwardRow = BuildConnection(forwardId, "account", a1, role1, "contact", b1, role2, relatedConnectionId: mirrorId);
        var mirrorRow = BuildConnection(mirrorId, "contact", b1, role2, "account", a1, role1, relatedConnectionId: forwardId);

        // Pair 2: reciprocal mirror WITHOUT relatedconnectionid populated (deduplicated via normalized pair key)
        var noLinkForward = BuildConnection(noLinkForwardId, "account", a1, role1, "contact", c1, role2);
        var noLinkMirror = BuildConnection(noLinkMirrorId, "contact", c1, role2, "account", a1, role1);

        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            Assert.AreEqual("connection", qe.EntityName);
            // Verify bidirectional OR filter on record1id / record2id
            var orFilter = qe.Criteria.Filters.Single(f => f.FilterOperator == LogicalOperator.Or);
            Assert.IsTrue(orFilter.Conditions.Any(c => c.AttributeName == "record1id" && (Guid)c.Values[0] == a1));
            Assert.IsTrue(orFilter.Conditions.Any(c => c.AttributeName == "record2id" && (Guid)c.Values[0] == a1));
            return new EntityCollection([mirrorRow, forwardRow, noLinkMirror, noLinkForward]);
        };

        using var conn = CreateBundle(fake);
        var result = await ConnectionOperations.RunAsync(conn, "list", "account", a1.ToString("D"), McpPayload.From(null), null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var data = result.StructuredContent!.Value;
        Assert.AreEqual(4, data.GetProperty("raw_count").GetInt32());
        Assert.AreEqual(2, data.GetProperty("total_count").GetInt32());
        Assert.AreEqual(2, data.GetProperty("duplicates_removed").GetInt32());

        // Forward-oriented rows (record1 == a1) are preferred
        var items = data.GetProperty("connections").EnumerateArray().ToArray();
        Assert.IsTrue(items.All(item => item.GetProperty("record1").GetProperty("id").GetString() == a1.ToString("D")));
    }

    [TestMethod]
    public async Task Connection_Update_RejectsReversedDates_SupportsDryRun_AndUpdatesValid()
    {
        var connId = Guid.NewGuid();
        var a1 = Guid.NewGuid();
        var b1 = Guid.NewGuid();
        var role1 = Guid.NewGuid();
        var role2 = Guid.NewGuid();
        var updatedEntities = new List<Entity>();

        var existing = BuildConnection(connId, "account", a1, role1, "contact", b1, role2);
        existing["effectivestart"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        existing["effectiveend"] = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, _, _) => existing;
        fake.OnUpdate = e => updatedEntities.Add(e);

        // 1) Reversed date update -> 0 writes
        using var conn = CreateBundle(fake);
        var badUpdate = McpPayload.From(new JsonObject { ["effective_end"] = "2025-12-01T00:00:00Z" });
        var badResult = await ConnectionOperations.RunAsync(conn, "update", null, connId.ToString("D"), badUpdate, null, CancellationToken.None);
        AssertError(badResult, "cannot be later than effective_end");
        Assert.AreEqual(0, updatedEntities.Count);

        // 2) Dry-run valid update -> 0 writes
        var goodUpdate = McpPayload.From(new JsonObject
        {
            ["effective_end"] = "2026-12-31T00:00:00Z",
            ["description"] = "Extended contract"
        });
        using (var dryConn = CreateBundle(fake, dryRun: true))
        {
            var dryResult = await ConnectionOperations.RunAsync(dryConn, "update", null, connId.ToString("D"), goodUpdate, null, CancellationToken.None);
            AssertDryRun(dryResult);
            Assert.AreEqual(0, updatedEntities.Count);
        }

        // 3) Live valid update -> 1 write
        var okResult = await ConnectionOperations.RunAsync(conn, "update", null, connId.ToString("D"), goodUpdate, null, CancellationToken.None);
        AssertSuccess(okResult, "updated");
        Assert.AreEqual(1, updatedEntities.Count);
        Assert.AreEqual("Extended contract", updatedEntities[0].GetAttributeValue<string>("description"));
    }

    [TestMethod]
    public async Task Connection_Delete_DryRun_Declined_AndAcceptedConfirmation()
    {
        var connId = Guid.NewGuid();
        var existing = BuildConnection(connId, "account", Guid.NewGuid(), Guid.NewGuid(), "contact", Guid.NewGuid(), Guid.NewGuid());
        var deletedIds = new List<Guid>();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, _, _) => existing;
        fake.OnDelete = (entity, id) =>
        {
            Assert.AreEqual("connection", entity);
            deletedIds.Add(id);
        };

        // 1) Dry-run -> 0 writes
        using (var dryConn = CreateBundle(fake, dryRun: true))
        {
            var dryResult = await ConnectionOperations.RunAsync(dryConn, "delete", null, connId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
            AssertDryRun(dryResult);
            Assert.AreEqual(0, deletedIds.Count);
        }

        using var conn = CreateBundle(fake);

        // 2) Declined confirmation -> 0 writes
        var declined = await ConnectionOperations.RunAsync(
            conn, "delete", null, connId.ToString("D"), McpPayload.From(null),
            CancelConfirmation(), CancellationToken.None);
        AssertBlocked(declined, "confirmation_declined");
        Assert.AreEqual(0, deletedIds.Count);

        // 3) Accepted confirmation -> deletes connection
        var accepted = await ConnectionOperations.RunAsync(
            conn, "delete", null, connId.ToString("D"), McpPayload.From(null),
            AcceptConfirmation("confirmDeleteConnection"), CancellationToken.None);
        AssertSuccess(accepted, "deleted");
        CollectionAssert.AreEqual(new[] { connId }, deletedIds);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Fixture Helpers
    // ─────────────────────────────────────────────────────────────────────────

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("test-env", fake.Client, dryRun, null, fake.Client, fake.Client, null, null, null, null, bypassElicitation: false);

    private static Entity BuildRole(Guid id, string name, int category, string? description = null, int stateCode = 0)
    {
        var e = new Entity("connectionrole", id)
        {
            ["connectionroleid"] = id,
            ["name"] = name,
            ["category"] = new OptionSetValue(category),
            ["statecode"] = new OptionSetValue(stateCode)
        };
        if (description != null)
            e["description"] = description;
        return e;
    }

    private static Entity BuildConnection(
        Guid id,
        string r1Entity,
        Guid r1Id,
        Guid r1RoleId,
        string r2Entity,
        Guid r2Id,
        Guid r2RoleId,
        Guid? relatedConnectionId = null)
    {
        var e = new Entity("connection", id)
        {
            ["connectionid"] = id,
            ["record1id"] = new EntityReference(r1Entity, r1Id),
            ["record2id"] = new EntityReference(r2Entity, r2Id),
            ["record1roleid"] = new EntityReference("connectionrole", r1RoleId),
            ["record2roleid"] = new EntityReference("connectionrole", r2RoleId),
            ["statecode"] = new OptionSetValue(0)
        };
        if (relatedConnectionId.HasValue)
            e["relatedconnectionid"] = new EntityReference("connection", relatedConnectionId.Value);
        return e;
    }

    private static FakeSdkClient BuildConnectionFake(
        Dictionary<string, bool> connectionsEnabledByTable,
        Entity[] roles,
        Dictionary<Guid, string[]> roleObjectTypes,
        (Guid Left, Guid Right)[] rolePairs,
        Entity[] existingConnections)
    {
        var roleMap = roles.ToDictionary(r => r.Id);
        var fake = new FakeSdkClient();

        fake.OnExecute = request =>
        {
            if (request is RetrieveEntityRequest metaReq)
            {
                var enabled = connectionsEnabledByTable.TryGetValue(metaReq.LogicalName, out var flag) && flag;
                var metadata = new EntityMetadata
                {
                    LogicalName = metaReq.LogicalName,
                    IsConnectionsEnabled = new BooleanManagedProperty(enabled)
                };
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } };
            }
            return new OrganizationResponse();
        };

        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "connectionrole" && roleMap.TryGetValue(id, out var role))
                return role;
            throw new InvalidOperationException($"Unexpected retrieve {entity} {id}");
        };

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            switch (qe.EntityName)
            {
                case "connectionroleobjecttypecode":
                {
                    var roleId = (Guid)qe.Criteria.Conditions.First(c => c.AttributeName == "connectionroleid").Values[0];
                    if (!roleObjectTypes.TryGetValue(roleId, out var types))
                        return new EntityCollection();
                    return new EntityCollection(types.Select(t => new Entity("connectionroleobjecttypecode", Guid.NewGuid())
                    {
                        ["connectionroleid"] = new EntityReference("connectionrole", roleId),
                        ["associatedobjecttypecode"] = t
                    }).ToList());
                }
                case "connectionroleassociation":
                {
                    var orCond = qe.Criteria.Filters.First().Conditions.First();
                    var roleId = (Guid)orCond.Values[0];
                    var matching = rolePairs
                        .Where(p => p.Left == roleId || p.Right == roleId)
                        .Select(p => new Entity("connectionroleassociation", Guid.NewGuid())
                        {
                            ["connectionroleid"] = p.Left,
                            ["associatedconnectionroleid"] = p.Right
                        }).ToList();
                    return new EntityCollection(matching);
                }
                case "connection":
                    return new EntityCollection(existingConnections.ToList());
                default:
                    return new EntityCollection();
            }
        };

        return fake;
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
