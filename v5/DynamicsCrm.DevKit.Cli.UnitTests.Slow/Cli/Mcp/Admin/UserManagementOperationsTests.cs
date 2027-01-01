#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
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
/// DEVKIT-USERS-001 (L546.1, L546.2) unit tests for <see cref="UserManagementOperations"/>.
/// </summary>
[TestClass]
public sealed class UserManagementOperationsTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = true)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    private static JsonElement Struct(CallToolResult r) =>
        JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> DeclineHandler() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptHandler(string field) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [field] = JsonDocument.Parse("true").RootElement
            }
        });

    [TestMethod]
    public async Task List_And_Detail_FiltersUsersAndReturnsDirectRoles()
    {
        using var fake = new FakeSdkClient();
        var u1 = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();

        fake.OnRetrieve = (entity, id, _) =>
        {
            Assert.AreEqual("systemuser", entity);
            return new Entity("systemuser", id)
            {
                ["fullname"] = "App Integration",
                ["applicationid"] = appId,
                ["isdisabled"] = false,
                ["businessunitid"] = new EntityReference("businessunit", buId) { Name = "Root BU" }
            };
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "systemuser")
                return new EntityCollection([new Entity("systemuser", u1)
                {
                    ["fullname"] = "App Integration",
                    ["applicationid"] = appId,
                    ["isdisabled"] = false,
                    ["businessunitid"] = new EntityReference("businessunit", buId) { Name = "Root BU" }
                }]);
            if (qe.EntityName == "role")
                return new EntityCollection([new Entity("role", roleId)
                {
                    ["name"] = "Basic User",
                    ["businessunitid"] = new EntityReference("businessunit", buId) { Name = "Root BU" }
                }]);
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var list = await UserManagementOperations.RunAsync(bundle, "list", null,
            McpPayload.From(new JsonObject { ["application_users_only"] = true }), null, CancellationToken.None);
        Assert.IsFalse(list.IsError == true, Text(list));
        var listJson = Struct(list);
        Assert.AreEqual(1, listJson.GetProperty("totalCount").GetInt32());
        Assert.IsTrue(listJson.GetProperty("users")[0].GetProperty("isApplicationUser").GetBoolean());

        var detail = await UserManagementOperations.RunAsync(bundle, "detail", u1.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detail.IsError == true, Text(detail));
        var detailJson = Struct(detail);
        Assert.AreEqual(1, detailJson.GetProperty("directRoleCount").GetInt32());
        Assert.AreEqual("Basic User", detailJson.GetProperty("directRoles")[0].GetProperty("name").GetString());
    }

    [TestMethod]
    public async Task ProvisionAppUser_RejectsDuplicateAppId_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var appId = Guid.NewGuid();
        var buId = Guid.NewGuid();
        var existingUserId = Guid.NewGuid();
        var writes = 0;

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "systemuser")
                return new EntityCollection([new Entity("systemuser", existingUserId)
                {
                    ["fullname"] = "Existing App",
                    ["applicationid"] = appId,
                    ["isdisabled"] = false,
                    ["businessunitid"] = new EntityReference("businessunit", buId) { Name = "Root BU" }
                }]);
            return new EntityCollection();
        };
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        var res = await UserManagementOperations.RunAsync(MakeBundle(fake), "provision_app_user", null,
            McpPayload.From(new JsonObject
            {
                ["application_id"] = appId.ToString("D"),
                ["business_unit_id"] = buId.ToString("D")
            }), null, CancellationToken.None);

        Assert.IsTrue(res.IsError == true);
        StringAssert.Contains(Text(res), "already exists");
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task ProvisionAppUser_RejectsDisabledBu_RespectsDryRunAndConfirmation_AndCreatesAppUser()
    {
        using var fake = new FakeSdkClient();
        var appId = Guid.NewGuid();
        var disabledBuId = Guid.NewGuid();
        var activeBuId = Guid.NewGuid();
        var callerId = Guid.NewGuid();
        var created = new List<Entity>();

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = callerId } }
            : new OrganizationResponse();
        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "businessunit" && id == disabledBuId)
                return new Entity("businessunit", id) { ["name"] = "Old BU", ["isdisabled"] = true };
            if (entity == "businessunit" && id == activeBuId)
                return new Entity("businessunit", id) { ["name"] = "Sales BU", ["isdisabled"] = false };
            throw new InvalidOperationException($"Unexpected Retrieve {entity}/{id}");
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
        fake.OnCreate = e => { created.Add(e); return Guid.NewGuid(); };

        // 1. Disabled BU blocked -> 0 writes
        var disabledRes = await UserManagementOperations.RunAsync(MakeBundle(fake), "provision_app_user", null,
            McpPayload.From(new JsonObject { ["application_id"] = appId.ToString("D"), ["business_unit_id"] = disabledBuId.ToString("D") }),
            null, CancellationToken.None);
        Assert.IsTrue(disabledRes.IsError == true);
        StringAssert.Contains(Text(disabledRes), "disabled");
        Assert.AreEqual(0, created.Count);

        // 2. Dry-run -> 0 writes
        var dryRes = await UserManagementOperations.RunAsync(MakeBundle(fake, dryRun: true), "provision_app_user", null,
            McpPayload.From(new JsonObject { ["application_id"] = appId.ToString("D"), ["business_unit_id"] = activeBuId.ToString("D") }),
            null, CancellationToken.None);
        Assert.IsFalse(dryRes.IsError == true, Text(dryRes));
        Assert.AreEqual("not_executed", Struct(dryRes).GetProperty("status").GetString());
        Assert.AreEqual(0, created.Count);

        // 3. Confirmation declined -> 0 writes
        var declinedRes = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "provision_app_user", null,
            McpPayload.From(new JsonObject { ["application_id"] = appId.ToString("D"), ["business_unit_id"] = activeBuId.ToString("D") }),
            DeclineHandler(), CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(declinedRes).GetProperty("status").GetString());
        Assert.AreEqual(0, created.Count);

        // 4. Confirmation accepted -> creates Application User
        var okRes = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "provision_app_user", null,
            McpPayload.From(new JsonObject
            {
                ["application_id"] = appId.ToString("D"),
                ["business_unit_id"] = activeBuId.ToString("D"),
                ["first_name"] = "DevKit",
                ["last_name"] = "Bot",
                ["email"] = "bot@contoso.com"
            }),
            AcceptHandler("confirmProvisionAppUser"), CancellationToken.None);
        Assert.IsFalse(okRes.IsError == true, Text(okRes));
        Assert.AreEqual("created", Struct(okRes).GetProperty("status").GetString());
        StringAssert.Contains(Struct(okRes).GetProperty("boundaryNote").GetString()!, "pac admin assign-user");
        Assert.AreEqual(1, created.Count);
        Assert.AreEqual(appId, created[0]["applicationid"]);
        Assert.AreEqual(activeBuId, ((EntityReference)created[0]["businessunitid"]).Id);
    }

    [TestMethod]
    public async Task DisableUser_BlocksCallerSelfDisable_AndLastSystemAdministrator_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var callerId = Guid.NewGuid();
        var soleAdminId = Guid.NewGuid();
        var updates = 0;

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = callerId } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) => new Entity("systemuser", id)
        {
            ["fullname"] = id == callerId ? "Caller Admin" : "Sole Admin",
            ["isdisabled"] = false
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "role")
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (qe.EntityName == "systemuser")
                    return new EntityCollection([new Entity("systemuser", soleAdminId)]);
            }
            return new EntityCollection();
        };
        fake.OnUpdate = _ => updates++;

        var bundle = MakeBundle(fake);

        // 1. Self-disable blocked
        var selfRes = await UserManagementOperations.RunAsync(bundle, "disable", callerId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(selfRes.IsError == true);
        StringAssert.Contains(Text(selfRes), "calling user");
        Assert.AreEqual(0, updates);

        // 2. Last active System Administrator blocked
        var lastAdminRes = await UserManagementOperations.RunAsync(bundle, "disable", soleAdminId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(lastAdminRes.IsError == true);
        StringAssert.Contains(Text(lastAdminRes), "last active");
        Assert.AreEqual(0, updates);
    }

    [TestMethod]
    public async Task DisableAndEnableUser_SucceedsWhenAnotherAdminExists_AndRespectsDryRunAndConfirmation()
    {
        using var fake = new FakeSdkClient();
        var callerId = Guid.NewGuid();
        var targetUserId = Guid.NewGuid();
        var isDisabled = false;
        var updatedEntities = new List<Entity>();

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = callerId } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) => new Entity("systemuser", id)
        {
            ["fullname"] = "Alice Admin",
            ["isdisabled"] = isDisabled
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "role")
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (qe.EntityName == "systemuser")
                    return new EntityCollection([new Entity("systemuser", targetUserId), new Entity("systemuser", callerId)]);
            }
            return new EntityCollection();
        };
        fake.OnUpdate = e => { updatedEntities.Add(e); isDisabled = e.GetAttributeValue<bool>("isdisabled"); };

        // Dry-run -> 0 writes
        var dry = await UserManagementOperations.RunAsync(MakeBundle(fake, dryRun: true), "disable", targetUserId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.AreEqual("not_executed", Struct(dry).GetProperty("status").GetString());
        Assert.AreEqual(0, updatedEntities.Count);

        // Declined confirmation -> 0 writes
        var declined = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "disable", targetUserId.ToString("D"),
            McpPayload.From(null), DeclineHandler(), CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(declined).GetProperty("status").GetString());
        Assert.AreEqual(0, updatedEntities.Count);

        // Accepted disable -> 1 write
        var disabledRes = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "disable", targetUserId.ToString("D"),
            McpPayload.From(null), AcceptHandler("confirmDisableUser"), CancellationToken.None);
        Assert.IsFalse(disabledRes.IsError == true, Text(disabledRes));
        Assert.AreEqual(true, isDisabled);
        Assert.AreEqual(1, updatedEntities.Count);

        // Re-disable -> no_changes (0 additional writes)
        var noopRes = await UserManagementOperations.RunAsync(MakeBundle(fake), "disable", targetUserId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.AreEqual("no_changes", Struct(noopRes).GetProperty("status").GetString());
        Assert.AreEqual(1, updatedEntities.Count);

        // Enable -> 2nd write
        var enabledRes = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "enable", targetUserId.ToString("D"),
            McpPayload.From(null), AcceptHandler("confirmEnableUser"), CancellationToken.None);
        Assert.IsFalse(enabledRes.IsError == true, Text(enabledRes));
        Assert.AreEqual(false, isDisabled);
        Assert.AreEqual(2, updatedEntities.Count);
    }

    [TestMethod]
    public async Task MoveUser_PreviewAndExecute_UsesSetBusinessSystemUserOnly_NeverCallsReassign()
    {
        using var fake = new FakeSdkClient();
        var callerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var sourceBuId = Guid.NewGuid();
        var targetBuId = Guid.NewGuid();
        var disabledBuId = Guid.NewGuid();
        var roleId = Guid.NewGuid();

        SetBusinessSystemUserRequest? sentMove = null;
        var reassignCalled = false;

        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = callerId } };
            if (req is SetBusinessSystemUserRequest m) { sentMove = m; return new SetBusinessSystemUserResponse(); }
            if (req is ReassignObjectsSystemUserRequest) { reassignCalled = true; return new ReassignObjectsSystemUserResponse(); }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (entity, id, _) =>
        {
            if (entity == "systemuser")
                return new Entity("systemuser", id)
                {
                    ["fullname"] = "Bob Sales",
                    ["isdisabled"] = false,
                    ["businessunitid"] = new EntityReference("businessunit", sourceBuId) { Name = "Branch A" }
                };
            if (entity == "businessunit" && id == targetBuId)
                return new Entity("businessunit", id) { ["name"] = "Branch B", ["isdisabled"] = false };
            if (entity == "businessunit" && id == disabledBuId)
                return new Entity("businessunit", id) { ["name"] = "Retired BU", ["isdisabled"] = true };
            throw new InvalidOperationException($"Unexpected Retrieve {entity}/{id}");
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (q is QueryExpression qe && qe.EntityName == "role")
                return new EntityCollection([new Entity("role", roleId)
                {
                    ["name"] = "Salesperson",
                    ["businessunitid"] = new EntityReference("businessunit", sourceBuId) { Name = "Branch A" }
                }]);
            return new EntityCollection();
        };

        // 1. Same BU rejected -> 0 writes
        var sameBu = await UserManagementOperations.RunAsync(MakeBundle(fake), "move", userId.ToString("D"),
            McpPayload.From(new JsonObject { ["business_unit_id"] = sourceBuId.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(sameBu.IsError == true);
        Assert.IsNull(sentMove);

        // 2. Disabled target BU rejected -> 0 writes
        var disabledBu = await UserManagementOperations.RunAsync(MakeBundle(fake), "move", userId.ToString("D"),
            McpPayload.From(new JsonObject { ["business_unit_id"] = disabledBuId.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(disabledBu.IsError == true);
        Assert.IsNull(sentMove);

        // 3. Preview returns role impact plan -> 0 writes
        var preview = await UserManagementOperations.RunAsync(MakeBundle(fake), "move", userId.ToString("D"),
            McpPayload.From(new JsonObject { ["business_unit_id"] = targetBuId.ToString("D"), ["preview"] = true, ["do_not_move_all_records"] = true }),
            null, CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        var previewJson = Struct(preview);
        Assert.AreEqual("preview", previewJson.GetProperty("status").GetString());
        Assert.AreEqual(1, previewJson.GetProperty("affectedRoleCount").GetInt32());
        Assert.IsFalse(previewJson.GetProperty("reassignedObjectsAutomatically").GetBoolean());
        Assert.IsNull(sentMove);

        // 4. Declined confirmation -> 0 writes
        var declined = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "move", userId.ToString("D"),
            McpPayload.From(new JsonObject { ["business_unit_id"] = targetBuId.ToString("D") }),
            DeclineHandler(), CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(declined).GetProperty("status").GetString());
        Assert.IsNull(sentMove);

        // 5. Accepted move -> executes ONLY SetBusinessSystemUserRequest, NEVER ReassignObjectsSystemUserRequest
        var moved = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "move", userId.ToString("D"),
            McpPayload.From(new JsonObject { ["business_unit_id"] = targetBuId.ToString("D"), ["do_not_move_all_records"] = true }),
            AcceptHandler("confirmMoveUserBusinessUnit"), CancellationToken.None);
        Assert.IsFalse(moved.IsError == true, Text(moved));
        Assert.IsNotNull(sentMove);
        Assert.AreEqual(userId, sentMove.UserId);
        Assert.AreEqual(targetBuId, sentMove.BusinessId);
        Assert.AreEqual(userId, sentMove.ReassignPrincipal.Id);
        Assert.IsTrue(sentMove.DoNotMoveAllRecords);
        Assert.IsFalse(reassignCalled, "move must NEVER automatically invoke ReassignObjectsSystemUserRequest.");
    }

    [TestMethod]
    public async Task ReassignUser_GuardsInvalidTargets_SupportsDryRun_AndSurfacesMidFlightFault()
    {
        using var fake = new FakeSdkClient();
        var callerId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var disabledTargetId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var throwFault = false;
        ReassignObjectsSystemUserRequest? sentReassign = null;

        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = callerId } };
            if (req is ReassignObjectsSystemUserRequest r)
            {
                if (throwFault)
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220), Message = "SecLib::AccessCheckEx failed mid-reassign" },
                        new FaultReason("SecLib::AccessCheckEx failed mid-reassign"));
                sentReassign = r;
                return new ReassignObjectsSystemUserResponse();
            }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (_, id, _) => new Entity("systemuser", id)
        {
            ["fullname"] = id == sourceId ? "Source User" : (id == disabledTargetId ? "Disabled Target" : "Target User"),
            ["isdisabled"] = id == disabledTargetId
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };

        // 1. Same user rejected -> 0 writes
        var same = await UserManagementOperations.RunAsync(MakeBundle(fake), "reassign", sourceId.ToString("D"),
            McpPayload.From(new JsonObject { ["target_owner_id"] = sourceId.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(same.IsError == true);
        Assert.IsNull(sentReassign);

        // 2. Disabled target owner rejected -> 0 writes
        var disabled = await UserManagementOperations.RunAsync(MakeBundle(fake), "reassign", sourceId.ToString("D"),
            McpPayload.From(new JsonObject { ["target_owner_id"] = disabledTargetId.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(disabled.IsError == true);
        Assert.IsNull(sentReassign);

        // 3. Dry-run -> 0 writes
        var dry = await UserManagementOperations.RunAsync(MakeBundle(fake, dryRun: true), "reassign", sourceId.ToString("D"),
            McpPayload.From(new JsonObject { ["target_owner_id"] = targetId.ToString("D") }), null, CancellationToken.None);
        Assert.AreEqual("not_executed", Struct(dry).GetProperty("status").GetString());
        Assert.AreEqual("all_applicable_records_unfiltered", Struct(dry).GetProperty("scope").GetString());
        Assert.IsNull(sentReassign);

        // 4. Declined confirmation -> 0 writes
        var declined = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "reassign", sourceId.ToString("D"),
            McpPayload.From(new JsonObject { ["target_owner_id"] = targetId.ToString("D") }),
            DeclineHandler(), CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(declined).GetProperty("status").GetString());
        Assert.IsNull(sentReassign);

        // 5. Mid-flight Dataverse fault is surfaced clearly without hiding error
        throwFault = true;
        var midFlight = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "reassign", sourceId.ToString("D"),
            McpPayload.From(new JsonObject { ["target_owner_id"] = targetId.ToString("D") }),
            AcceptHandler("confirmReassignUserObjects"), CancellationToken.None);
        Assert.IsTrue(midFlight.IsError == true);
        StringAssert.Contains(Text(midFlight), "mid-flight");
        StringAssert.Contains(Text(midFlight), "0x80040220");
        Assert.AreEqual("failed_mid_flight", Struct(midFlight).GetProperty("details").GetProperty("status").GetString());

        // 6. Successful reassign
        throwFault = false;
        var ok = await UserManagementOperations.RunAsync(MakeBundle(fake, bypass: false), "reassign", sourceId.ToString("D"),
            McpPayload.From(new JsonObject { ["target_owner_id"] = targetId.ToString("D") }),
            AcceptHandler("confirmReassignUserObjects"), CancellationToken.None);
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.IsNotNull(sentReassign);
        Assert.AreEqual(sourceId, sentReassign.UserId);
        Assert.AreEqual(targetId, sentReassign.ReassignPrincipal.Id);
        Assert.AreEqual("systemuser", sentReassign.ReassignPrincipal.LogicalName);
    }
}
