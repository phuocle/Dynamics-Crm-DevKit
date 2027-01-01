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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

/// <summary>
/// DEVKIT-USERS-001 (L548.1) unit tests for <see cref="BusinessUnitOperations"/>.
/// </summary>
[TestClass]
public sealed class BusinessUnitOperationsTests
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
    public async Task List_And_Detail_IdentifiesRootAndReportsDependencies()
    {
        using var fake = new FakeSdkClient();
        var rootId = Guid.NewGuid();
        var childId = Guid.NewGuid();

        fake.OnRetrieve = (_, id, _) => new Entity("businessunit", id)
        {
            ["name"] = "Contoso Root",
            ["isdisabled"] = false
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "businessunit")
            {
                if (qe.Criteria.Conditions.Any(c => c.AttributeName == "parentbusinessunitid"))
                    return new EntityCollection([new Entity("businessunit", childId) { ["name"] = "Sales", ["isdisabled"] = false }]);
                return new EntityCollection([
                    new Entity("businessunit", rootId) { ["name"] = "Contoso Root", ["isdisabled"] = false },
                    new Entity("businessunit", childId) { ["name"] = "Sales", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId) { Name = "Contoso Root" }, ["isdisabled"] = false }
                ]);
            }
            if (qe.EntityName == "systemuser")
                return new EntityCollection([new Entity("systemuser", Guid.NewGuid()) { ["fullname"] = "Admin", ["isdisabled"] = false }]);
            if (qe.EntityName == "team")
                return new EntityCollection([new Entity("team", Guid.NewGuid()) { ["name"] = "Default Team", ["isdefault"] = true }]);
            if (qe.EntityName == "role")
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var list = await BusinessUnitOperations.RunAsync(bundle, "list", null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(list.IsError == true, Text(list));
        var listJson = Struct(list);
        Assert.AreEqual(2, listJson.GetProperty("totalCount").GetInt32());
        Assert.IsTrue(listJson.GetProperty("businessUnits")[0].GetProperty("isRoot").GetBoolean());
        Assert.IsFalse(listJson.GetProperty("businessUnits")[1].GetProperty("isRoot").GetBoolean());

        var detail = await BusinessUnitOperations.RunAsync(bundle, "detail", rootId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detail.IsError == true, Text(detail));
        var deps = Struct(detail).GetProperty("dependencies");
        Assert.AreEqual(1, deps.GetProperty("activeChildBuCount").GetInt32());
        Assert.AreEqual(1, deps.GetProperty("activeUserCount").GetInt32());
        Assert.AreEqual(0, deps.GetProperty("nonDefaultTeamCount").GetInt32());
        Assert.AreEqual(1, deps.GetProperty("roleCount").GetInt32());
    }

    [TestMethod]
    public async Task Create_And_Update_ValidatesParentAndRedirectsParentChangeToSetParent()
    {
        using var fake = new FakeSdkClient();
        var rootId = Guid.NewGuid();
        var disabledParentId = Guid.NewGuid();
        var buId = Guid.NewGuid();
        var created = new List<Entity>();
        var updated = new List<Entity>();

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) =>
        {
            if (id == rootId) return new Entity("businessunit", id) { ["name"] = "Root", ["isdisabled"] = false };
            if (id == disabledParentId) return new Entity("businessunit", id) { ["name"] = "Disabled Parent", ["isdisabled"] = true };
            return new Entity("businessunit", id) { ["name"] = "Ops", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId), ["isdisabled"] = false };
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
        fake.OnCreate = e => { created.Add(e); return Guid.NewGuid(); };
        fake.OnUpdate = e => updated.Add(e);

        var bundle = MakeBundle(fake);

        // Disabled parent rejected
        var badParent = await BusinessUnitOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject { ["name"] = "Child", ["parent_id"] = disabledParentId.ToString("D") }),
            null, CancellationToken.None);
        Assert.IsTrue(badParent.IsError == true);
        Assert.AreEqual(0, created.Count);

        // Valid create
        var okCreate = await BusinessUnitOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject { ["name"] = "North", ["parent_id"] = rootId.ToString("D"), ["cost_center"] = "CC-01" }),
            null, CancellationToken.None);
        Assert.IsFalse(okCreate.IsError == true, Text(okCreate));
        Assert.AreEqual(1, created.Count);
        Assert.AreEqual("CC-01", created[0]["costcenter"]);

        // Update rejects parent_id so cycle check cannot be bypassed
        var badUpdate = await BusinessUnitOperations.RunAsync(bundle, "update", buId.ToString("D"),
            McpPayload.From(new JsonObject { ["parent_id"] = rootId.ToString("D") }),
            null, CancellationToken.None);
        Assert.IsTrue(badUpdate.IsError == true);
        StringAssert.Contains(Text(badUpdate), "set_parent");
        Assert.AreEqual(0, updated.Count);

        // Valid metadata update
        var okUpdate = await BusinessUnitOperations.RunAsync(bundle, "update", buId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "Updated desc" }),
            null, CancellationToken.None);
        Assert.IsFalse(okUpdate.IsError == true, Text(okUpdate));
        Assert.AreEqual(1, updated.Count);
    }

    [TestMethod]
    public async Task SetParent_BlocksRootBu_SelfCycle_AndDescendantCycleB1ToB2_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var rootId = Guid.NewGuid();
        var b1Id = Guid.NewGuid();
        var b2Id = Guid.NewGuid();
        var b3Id = Guid.NewGuid();
        var executedSetParent = 0;

        fake.OnExecute = req =>
        {
            if (req is SetParentBusinessUnitRequest) { executedSetParent++; return new SetParentBusinessUnitResponse(); }
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection([
            new Entity("businessunit", rootId) { ["name"] = "Root", ["isdisabled"] = false },
            new Entity("businessunit", b1Id) { ["name"] = "B1", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId) { Name = "Root" }, ["isdisabled"] = false },
            new Entity("businessunit", b2Id) { ["name"] = "B2", ["parentbusinessunitid"] = new EntityReference("businessunit", b1Id) { Name = "B1" }, ["isdisabled"] = false },
            new Entity("businessunit", b3Id) { ["name"] = "B3", ["parentbusinessunitid"] = new EntityReference("businessunit", b2Id) { Name = "B2" }, ["isdisabled"] = false }
        ]);

        var bundle = MakeBundle(fake);

        // 1. Self-cycle B1 -> B1 blocked
        var selfCycle = await BusinessUnitOperations.RunAsync(bundle, "set_parent", b1Id.ToString("D"),
            McpPayload.From(new JsonObject { ["parent_id"] = b1Id.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(selfCycle.IsError == true);
        StringAssert.Contains(Text(selfCycle), "own parent");

        // 2. Root BU reparent blocked
        var rootMove = await BusinessUnitOperations.RunAsync(bundle, "set_parent", rootId.ToString("D"),
            McpPayload.From(new JsonObject { ["parent_id"] = b1Id.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(rootMove.IsError == true);
        StringAssert.Contains(Text(rootMove), "Root Business Unit");

        // 3. Direct descendant cycle: B1 contains B2, set parent of B1 = B2 -> rejected!
        var cycleB1B2 = await BusinessUnitOperations.RunAsync(bundle, "set_parent", b1Id.ToString("D"),
            McpPayload.From(new JsonObject { ["parent_id"] = b2Id.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(cycleB1B2.IsError == true);
        StringAssert.Contains(Text(cycleB1B2), "cycle");
        Assert.AreEqual("blocked_cycle", Struct(cycleB1B2).GetProperty("details").GetProperty("status").GetString());

        // 4. Deep descendant cycle: B1 -> B2 -> B3, set parent of B1 = B3 -> rejected!
        var cycleB1B3 = await BusinessUnitOperations.RunAsync(bundle, "set_parent", b1Id.ToString("D"),
            McpPayload.From(new JsonObject { ["parent_id"] = b3Id.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(cycleB1B3.IsError == true);
        StringAssert.Contains(Text(cycleB1B3), "cycle");

        Assert.AreEqual(0, executedSetParent);
    }

    [TestMethod]
    public async Task SetParent_RejectsDisabledParent_RespectsDryRunAndConfirmation_AndExecutesRequest()
    {
        using var fake = new FakeSdkClient();
        var rootId = Guid.NewGuid();
        var branchAId = Guid.NewGuid();
        var branchBId = Guid.NewGuid();
        var disabledBranchId = Guid.NewGuid();
        SetParentBusinessUnitRequest? sent = null;

        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is SetParentBusinessUnitRequest sp) { sent = sp; return new SetParentBusinessUnitResponse(); }
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection([
                new Entity("businessunit", rootId) { ["name"] = "Root", ["isdisabled"] = false },
                new Entity("businessunit", branchAId) { ["name"] = "Branch A", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId), ["isdisabled"] = false },
                new Entity("businessunit", branchBId) { ["name"] = "Branch B", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId), ["isdisabled"] = false },
                new Entity("businessunit", disabledBranchId) { ["name"] = "Disabled Branch", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId), ["isdisabled"] = true }
            ]);
        };

        // Disabled parent rejected -> 0 writes
        var disabledParent = await BusinessUnitOperations.RunAsync(MakeBundle(fake), "set_parent", branchAId.ToString("D"),
            McpPayload.From(new JsonObject { ["parent_id"] = disabledBranchId.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(disabledParent.IsError == true);
        Assert.IsNull(sent);

        // Dry-run -> 0 writes
        var dry = await BusinessUnitOperations.RunAsync(MakeBundle(fake, dryRun: true), "set_parent", branchAId.ToString("D"),
            McpPayload.From(new JsonObject { ["parent_id"] = branchBId.ToString("D") }), null, CancellationToken.None);
        Assert.AreEqual("not_executed", Struct(dry).GetProperty("status").GetString());
        Assert.IsNull(sent);

        // Declined confirmation -> 0 writes
        var declined = await BusinessUnitOperations.RunAsync(MakeBundle(fake, bypass: false), "set_parent", branchAId.ToString("D"),
            McpPayload.From(new JsonObject { ["parent_id"] = branchBId.ToString("D") }), DeclineHandler(), CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(declined).GetProperty("status").GetString());
        Assert.IsNull(sent);

        // Accepted -> sends SetParentBusinessUnitRequest
        var ok = await BusinessUnitOperations.RunAsync(MakeBundle(fake, bypass: false), "set_parent", branchAId.ToString("D"),
            McpPayload.From(new JsonObject { ["parent_id"] = branchBId.ToString("D") }), AcceptHandler("confirmSetParentBusinessUnit"), CancellationToken.None);
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.IsNotNull(sent);
        Assert.AreEqual(branchAId, sent.BusinessUnitId);
        Assert.AreEqual(branchBId, sent.ParentId);
    }

    [TestMethod]
    public async Task Disable_BlocksRootBu_ActiveChildBu_AndActiveUsers_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var rootId = Guid.NewGuid();
        var buWithChildId = Guid.NewGuid();
        var buWithUserId = Guid.NewGuid();
        var updates = 0;

        fake.OnRetrieve = (_, id, _) =>
        {
            if (id == rootId)
                return new Entity("businessunit", id) { ["name"] = "Root", ["isdisabled"] = false };
            return new Entity("businessunit", id)
            {
                ["name"] = id == buWithChildId ? "Parent BU" : "Populated BU",
                ["parentbusinessunitid"] = new EntityReference("businessunit", rootId),
                ["isdisabled"] = false
            };
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            var parentCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "parentbusinessunitid")?.Values.FirstOrDefault();
            var buCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "businessunitid")?.Values.FirstOrDefault();

            if (qe.EntityName == "businessunit" && parentCond is Guid pid && pid == buWithChildId)
                return new EntityCollection([new Entity("businessunit", Guid.NewGuid()) { ["name"] = "Active Child", ["isdisabled"] = false }]);
            if (qe.EntityName == "systemuser" && buCond is Guid uid && uid == buWithUserId)
                return new EntityCollection([new Entity("systemuser", Guid.NewGuid()) { ["fullname"] = "Active User", ["isdisabled"] = false }]);
            return new EntityCollection();
        };
        fake.OnUpdate = _ => updates++;

        var bundle = MakeBundle(fake);

        // 1. Root BU cannot be disabled
        var rootRes = await BusinessUnitOperations.RunAsync(bundle, "disable", rootId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(rootRes.IsError == true);
        StringAssert.Contains(Text(rootRes), "Root Business Unit");

        // 2. BU with active child BU blocked
        var childRes = await BusinessUnitOperations.RunAsync(bundle, "disable", buWithChildId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(childRes.IsError == true);
        StringAssert.Contains(Text(childRes), "active child Business Unit");

        // 3. BU with active user blocked
        var userRes = await BusinessUnitOperations.RunAsync(bundle, "disable", buWithUserId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(userRes.IsError == true);
        StringAssert.Contains(Text(userRes), "active user");

        Assert.AreEqual(0, updates);
    }

    [TestMethod]
    public async Task Disable_And_Enable_RespectsDryRunConfirmationAndParentDisabledGuard()
    {
        using var fake = new FakeSdkClient();
        var rootId = Guid.NewGuid();
        var disabledParentId = Guid.NewGuid();
        var buId = Guid.NewGuid();
        var childUnderDisabledParentId = Guid.NewGuid();
        var isDisabled = false;
        var updated = new List<Entity>();

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) =>
        {
            if (id == rootId)
                return new Entity("businessunit", id) { ["name"] = "Root", ["isdisabled"] = false };
            if (id == disabledParentId)
                return new Entity("businessunit", id) { ["name"] = "Disabled Parent", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId), ["isdisabled"] = true };
            if (id == childUnderDisabledParentId)
                return new Entity("businessunit", id) { ["name"] = "Child BU", ["parentbusinessunitid"] = new EntityReference("businessunit", disabledParentId), ["isdisabled"] = true };
            return new Entity("businessunit", id)
            {
                ["name"] = "Leaf BU",
                ["parentbusinessunitid"] = new EntityReference("businessunit", rootId),
                ["isdisabled"] = isDisabled
            };
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
        fake.OnUpdate = e => { updated.Add(e); isDisabled = e.GetAttributeValue<bool>("isdisabled"); };

        // Dry-run disable -> 0 writes
        var dry = await BusinessUnitOperations.RunAsync(MakeBundle(fake, dryRun: true), "disable", buId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.AreEqual("not_executed", Struct(dry).GetProperty("status").GetString());
        Assert.AreEqual(0, updated.Count);

        // Declined confirmation disable -> 0 writes
        var declined = await BusinessUnitOperations.RunAsync(MakeBundle(fake, bypass: false), "disable", buId.ToString("D"), McpPayload.From(null), DeclineHandler(), CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(declined).GetProperty("status").GetString());
        Assert.AreEqual(0, updated.Count);

        // Accepted disable -> 1 write
        var disabledRes = await BusinessUnitOperations.RunAsync(MakeBundle(fake, bypass: false), "disable", buId.ToString("D"), McpPayload.From(null), AcceptHandler("confirmDisableBusinessUnit"), CancellationToken.None);
        Assert.IsFalse(disabledRes.IsError == true, Text(disabledRes));
        Assert.AreEqual("disabled", Struct(disabledRes).GetProperty("status").GetString());
        Assert.IsTrue(isDisabled);
        Assert.AreEqual(1, updated.Count);

        // Enable under disabled parent -> blocked, 0 additional writes
        var blockedEnable = await BusinessUnitOperations.RunAsync(MakeBundle(fake), "enable", childUnderDisabledParentId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(blockedEnable.IsError == true);
        StringAssert.Contains(Text(blockedEnable), "parent Business Unit");
        Assert.AreEqual(1, updated.Count);

        // Accepted enable -> 2nd write
        var enabledRes = await BusinessUnitOperations.RunAsync(MakeBundle(fake, bypass: false), "enable", buId.ToString("D"), McpPayload.From(null), AcceptHandler("confirmEnableBusinessUnit"), CancellationToken.None);
        Assert.IsFalse(enabledRes.IsError == true, Text(enabledRes));
        Assert.AreEqual("enabled", Struct(enabledRes).GetProperty("status").GetString());
        Assert.IsFalse(isDisabled);
        Assert.AreEqual(2, updated.Count);
    }

    [TestMethod]
    public async Task Delete_EnforcesRootGuard_DisabledBeforeDelete_AndZeroDependencies()
    {
        using var fake = new FakeSdkClient();
        var rootId = Guid.NewGuid();
        var activeBuId = Guid.NewGuid();
        var disabledWithDepsId = Guid.NewGuid();
        var disabledEmptyId = Guid.NewGuid();
        var deleted = new List<Guid>();

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) =>
        {
            if (id == rootId)
                return new Entity("businessunit", id) { ["name"] = "Root", ["isdisabled"] = false };
            if (id == activeBuId)
                return new Entity("businessunit", id) { ["name"] = "Active BU", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId), ["isdisabled"] = false };
            if (id == disabledWithDepsId)
                return new Entity("businessunit", id) { ["name"] = "Disabled With User", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId), ["isdisabled"] = true };
            return new Entity("businessunit", id) { ["name"] = "Disabled Empty", ["parentbusinessunitid"] = new EntityReference("businessunit", rootId), ["isdisabled"] = true };
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            var qe = (QueryExpression)q;
            var buCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "businessunitid")?.Values.FirstOrDefault();
            if (qe.EntityName == "systemuser" && buCond is Guid uid && uid == disabledWithDepsId)
                return new EntityCollection([new Entity("systemuser", Guid.NewGuid()) { ["fullname"] = "Disabled User", ["isdisabled"] = true }]);
            return new EntityCollection();
        };
        fake.OnDelete = (_, id) => deleted.Add(id);

        // 1. Root BU cannot be deleted -> 0 writes
        var rootRes = await BusinessUnitOperations.RunAsync(MakeBundle(fake), "delete", rootId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(rootRes.IsError == true);
        StringAssert.Contains(Text(rootRes), "Root Business Unit");

        // 2. Active BU cannot be deleted before disable -> 0 writes
        var activeRes = await BusinessUnitOperations.RunAsync(MakeBundle(fake), "delete", activeBuId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(activeRes.IsError == true);
        Assert.AreEqual("blocked_not_disabled", Struct(activeRes).GetProperty("details").GetProperty("status").GetString());

        // 3. Disabled BU with remaining user cannot be deleted -> 0 writes
        var depsRes = await BusinessUnitOperations.RunAsync(MakeBundle(fake), "delete", disabledWithDepsId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(depsRes.IsError == true);
        Assert.AreEqual("blocked_dependencies", Struct(depsRes).GetProperty("details").GetProperty("status").GetString());

        // 4. Dry-run on disabled empty BU -> 0 writes
        var dryRes = await BusinessUnitOperations.RunAsync(MakeBundle(fake, dryRun: true), "delete", disabledEmptyId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.AreEqual("not_executed", Struct(dryRes).GetProperty("status").GetString());

        // 5. Declined confirmation -> 0 writes
        var declinedRes = await BusinessUnitOperations.RunAsync(MakeBundle(fake, bypass: false), "delete", disabledEmptyId.ToString("D"), McpPayload.From(null), DeclineHandler(), CancellationToken.None);
        Assert.AreEqual("confirmation_declined", Struct(declinedRes).GetProperty("status").GetString());
        Assert.AreEqual(0, deleted.Count);

        // 6. Accepted delete on disabled empty BU -> deletes BU
        var okRes = await BusinessUnitOperations.RunAsync(MakeBundle(fake, bypass: false), "delete", disabledEmptyId.ToString("D"), McpPayload.From(null), AcceptHandler("confirmDeleteBusinessUnit"), CancellationToken.None);
        Assert.IsFalse(okRes.IsError == true, Text(okRes));
        Assert.AreEqual(disabledEmptyId, deleted.Single());
    }
}
