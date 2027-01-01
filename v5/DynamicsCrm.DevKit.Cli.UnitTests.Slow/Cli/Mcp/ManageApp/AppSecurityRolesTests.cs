#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageApp;

[TestClass]
public sealed class AppSecurityRolesTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GetRoles_ReturnsAssignedNamesIdsAndBusinessUnitsWithoutMutation(bool dryRun)
    {
        using var probe = new Probe();
        var result = await probe.Invoke("get_roles", dryRun: dryRun);
        var data = Success(result, "success");
        Assert.AreEqual(probe.App.Id, data.GetProperty("appModuleId").GetGuid());
        Assert.AreEqual("Test App", data.GetProperty("appName").GetString());
        AssertIds(data, "roles", probe.First.Id, probe.Kept.Id);
        var role = data.GetProperty("roles").EnumerateArray().First(item => item.GetProperty("roleId").GetGuid() == probe.First.Id);
        Assert.AreEqual("First", role.GetProperty("name").GetString());
        Assert.AreEqual(probe.First.GetAttributeValue<EntityReference>("businessunitid").Id, role.GetProperty("businessUnitId").GetGuid());
        Assert.HasCount(0, probe.Transactions);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SetRoles_ReportsExactDeltaAndExecutesAtomicallyUnlessDryRun(bool dryRun)
    {
        using var probe = new Probe();
        var data = Success(await probe.Invoke("set_roles", [probe.Kept.Id.ToString(), probe.Added.Id.ToString()], dryRun),
            dryRun ? "not_executed" : "updated");
        AssertIds(data, "rolesAdded", probe.Added.Id);
        AssertIds(data, "rolesRemoved", probe.First.Id);
        AssertIds(data, "rolesKept", probe.Kept.Id);
        AssertIds(data, "requestedRoles", probe.Kept.Id, probe.Added.Id);
        AssertIds(data, "roles", dryRun ? [probe.First.Id, probe.Kept.Id] : [probe.Kept.Id, probe.Added.Id]);
        if (dryRun)
            Assert.HasCount(0, probe.Transactions);
        else
        {
            var transaction = probe.Transactions.Single();
            Assert.HasCount(2, transaction.Requests);
            var add = (AssociateRequest)transaction.Requests[0];
            var remove = (DisassociateRequest)transaction.Requests[1];
            Assert.AreEqual(probe.App.Id, add.Target.Id);
            Assert.AreEqual(probe.App.Id, remove.Target.Id);
            Assert.AreEqual("appmoduleroles_association", add.Relationship.SchemaName);
            Assert.AreEqual("appmoduleroles_association", remove.Relationship.SchemaName);
            Assert.AreEqual(probe.Added.Id, add.RelatedEntities.Single().Id);
            Assert.AreEqual(probe.First.Id, remove.RelatedEntities.Single().Id);
        }
    }

    [TestMethod]
    public async Task SetRoles_RepeatReturnsNoChangesAndExplicitEmptyClears()
    {
        using var probe = new Probe();
        Success(await probe.Invoke("set_roles", [probe.First.Id.ToString(), probe.Kept.Id.ToString()]), "no_changes");
        Assert.HasCount(0, probe.Transactions);
        var cleared = Success(await probe.Invoke("set_roles", []), "updated");
        AssertIds(cleared, "roles");
        AssertIds(cleared, "rolesRemoved", probe.First.Id, probe.Kept.Id);
        AssertIds(cleared, "rolesAdded");
        Success(await probe.Invoke("set_roles", []), "no_changes");
        Assert.HasCount(1, probe.Transactions);
    }

    [TestMethod]
    public async Task SetRoles_MissingInvalidDuplicateAndUnknownGuidsNeverMutate()
    {
        using var probe = new Probe();
        Error(await probe.Invoke("set_roles"), "payload.role_ids is required");
        Error(await probe.Invoke("set_roles", ["invalid"]), "Invalid role GUID");
        Error(await probe.Invoke("set_roles", [Guid.Empty.ToString()]), "Invalid role GUID");
        Error(await probe.Invoke("set_roles", [probe.First.Id.ToString(), probe.First.Id.ToString()]), "Duplicate role GUID");
        Error(await probe.Invoke("set_roles", [Guid.NewGuid().ToString()]), "not found");
        Assert.HasCount(0, probe.Transactions);
    }

    [TestMethod]
    public async Task SetRoles_TransactionFailureLeavesAssignmentsIntactAndExecutionGuardBlocksWrites()
    {
        using var probe = new Probe { FailTransaction = true };
        Error(await probe.Invoke("set_roles", [probe.Added.Id.ToString()]), "transaction rejected");
        CollectionAssert.AreEquivalent(new[] { probe.First.Id, probe.Kept.Id }, probe.Assigned.ToArray());
        probe.FailTransaction = false;
        var attempts = probe.Transactions.Count;
        var blocked = await probe.Invoke("set_roles", [probe.Added.Id.ToString()], blockWrites: true);
        Assert.IsTrue(blocked.IsError == true);
        Assert.AreEqual(attempts, probe.Transactions.Count);
        CollectionAssert.AreEquivalent(new[] { probe.First.Id, probe.Kept.Id }, probe.Assigned.ToArray());
    }

    [TestMethod]
    public async Task ReadFailuresFailClosedOrReportSavedButUnverified()
    {
        using var probe = new Probe { FailReads = true };
        Error(await probe.Invoke("set_roles", []), "read failed");
        Assert.HasCount(0, probe.Transactions);
        probe.FailReads = false;
        probe.FailVerification = true;
        Error(await probe.Invoke("set_roles", []), "changes were saved, but verification failed");
        Assert.HasCount(0, probe.Assigned);
    }

    [TestMethod]
    public async Task ConcurrentAssignmentIsReportedAfterSuccessfulTransaction()
    {
        using var probe = new Probe { SimulateConcurrentAddition = true };
        Error(await probe.Invoke("set_roles", []), "current roles differ");
        Assert.HasCount(1, probe.Transactions);
    }

    [TestMethod]
    public async Task SetRoles_PreservesPlatformSystemRolesByTemplateAcrossLocales()
    {
        using var probe = new Probe();
        probe.First["name"] = "Administrateur système";
        probe.First["roletemplateid"] = new EntityReference("roletemplate", new Guid("627090ff-40a3-4053-8790-584edc5be201"));
        probe.Kept["name"] = "Personnalisateur système";
        probe.Kept["roletemplateid"] = new EntityReference("roletemplate", new Guid("119f245c-3cc8-4b62-b31c-d1a046ced15d"));
        var set = Success(await probe.Invoke("set_roles", [probe.Added.Id.ToString()]), "updated");
        AssertIds(set, "rolesAdded", probe.Added.Id);
        AssertIds(set, "rolesRemoved");
        AssertIds(set, "systemRolesPreserved", probe.First.Id, probe.Kept.Id);
        AssertIds(set, "requestedRoles", probe.First.Id, probe.Kept.Id, probe.Added.Id);
        var clear = Success(await probe.Invoke("set_roles", []), "updated");
        AssertIds(clear, "rolesRemoved", probe.Added.Id);
        AssertIds(clear, "roles", probe.First.Id, probe.Kept.Id);
        Success(await probe.Invoke("set_roles", []), "no_changes");
    }

    [TestMethod]
    public async Task GetRoles_FollowsPagingCookieBeyondFiveThousandRoles()
    {
        using var probe = new Probe { PageSize = 5000 };
        for (var index = 0; index < 5001; index++)
        {
            var role = probe.AddRole("Paged " + index);
            probe.Assigned.Add(role.Id);
        }
        var data = Success(await probe.Invoke("get_roles"), "success");
        Assert.AreEqual(5003, data.GetProperty("roles").GetArrayLength());
        Assert.AreEqual(2, probe.AssignmentReads);
        Assert.HasCount(0, probe.Transactions);
    }

    [TestMethod]
    public async Task AppSelectorUsesGuidAndDisplayNameAndReportsMissingOrAmbiguousApp()
    {
        using var probe = new Probe();
        Success(await probe.Invoke("get_roles", selector: "Test App"), "success");
        Error(await probe.Invoke("get_roles", selector: ""), "app is required");
        probe.AppExists = false;
        Error(await probe.Invoke("get_roles"), "No model-driven app found");
        probe.AppExists = true;
        probe.AmbiguousApp = true;
        Error(await probe.Invoke("get_roles", selector: "Test App"), "Multiple candidates match");
    }

    private static JsonElement Success(CallToolResult result, string status)
    {
        Assert.IsFalse(result.IsError == true, Text(result));
        var data = result.StructuredContent!.Value;
        Assert.AreEqual(status, data.GetProperty("status").GetString());
        return data;
    }

    private static void Error(CallToolResult result, string expected)
    {
        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), expected);
    }

    private static void AssertIds(JsonElement data, string property, params Guid[] ids) =>
        CollectionAssert.AreEquivalent(ids, data.GetProperty(property).EnumerateArray().Select(role => role.GetProperty("roleId").GetGuid()).ToArray());

    private static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly Dictionary<Guid, Entity> _roles = [];
        internal Entity App { get; } = new("appmodule", Guid.NewGuid()) { ["name"] = "Test App", ["uniquename"] = "test_app" };
        internal Entity First { get; }
        internal Entity Kept { get; }
        internal Entity Added { get; }
        internal HashSet<Guid> Assigned { get; } = [];
        internal List<ExecuteTransactionRequest> Transactions { get; } = [];
        internal bool FailTransaction { get; set; }
        internal bool FailReads { get; set; }
        internal bool FailVerification { get; set; }
        internal bool SimulateConcurrentAddition { get; set; }
        internal bool AppExists { get; set; } = true;
        internal bool AmbiguousApp { get; set; }
        internal int PageSize { get; set; } = 5000;
        internal int AssignmentReads { get; private set; }

        internal Probe()
        {
            First = AddRole("First");
            Kept = AddRole("Kept");
            Added = AddRole("Added");
            Assigned.UnionWith([First.Id, Kept.Id]);
            _fake.OnRetrieveMultiple = query =>
            {
                var request = (QueryExpression)query;
                if (request.EntityName == "appmodule")
                {
                    if (!AppExists)
                        return new EntityCollection();
                    return new EntityCollection(AmbiguousApp
                        ? [App, new Entity("appmodule", Guid.NewGuid()) { ["name"] = "Test App", ["uniquename"] = "other_app" }]
                        : [App]);
                }
                Assert.AreEqual("role", request.EntityName);
                if (FailReads || (FailVerification && Transactions.Count > 0))
                    throw new InvalidOperationException("role read failed");
                IEnumerable<Entity> rows;
                if (request.LinkEntities.Count > 0)
                {
                    var link = request.LinkEntities.Single();
                    Assert.AreEqual("appmoduleroles", link.LinkToEntityName);
                    Assert.AreEqual(App.Id, link.LinkCriteria.Conditions.Single().Values.Single());
                    AssignmentReads++;
                    rows = Assigned.Select(id => _roles[id]);
                }
                else
                {
                    var ids = request.Criteria.Conditions.Single().Values.Cast<Guid>().ToHashSet();
                    rows = _roles.Values.Where(role => ids.Contains(role.Id));
                }
                var ordered = rows.OrderBy(role => role.Id).ToList();
                var page = request.PageInfo.PageNumber;
                if (page > 1)
                    Assert.AreEqual("cookie-" + (page - 1), request.PageInfo.PagingCookie);
                return new EntityCollection(ordered.Skip((page - 1) * PageSize).Take(PageSize).ToList())
                {
                    MoreRecords = ordered.Count > page * PageSize,
                    PagingCookie = "cookie-" + page
                };
            };
            _fake.OnExecute = request =>
            {
                if (request is RetrieveUnpublishedMultipleRequest)
                    return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                var transaction = (ExecuteTransactionRequest)request;
                Transactions.Add(transaction);
                if (FailTransaction)
                    throw new InvalidOperationException("transaction rejected");
                foreach (var mutation in transaction.Requests)
                {
                    if (mutation is AssociateRequest add)
                        Assigned.UnionWith(add.RelatedEntities.Select(role => role.Id));
                    else
                        Assigned.ExceptWith(((DisassociateRequest)mutation).RelatedEntities.Select(role => role.Id));
                }
                if (SimulateConcurrentAddition)
                    Assigned.Add(First.Id);
                return new ExecuteTransactionResponse();
            };
        }

        internal Entity AddRole(string name)
        {
            var role = new Entity("role", Guid.NewGuid())
            {
                ["name"] = name,
                ["businessunitid"] = new EntityReference("businessunit", Guid.NewGuid())
            };
            _roles.Add(role.Id, role);
            return role;
        }

        internal Task<CallToolResult> Invoke(string action, string[]? ids = null, bool dryRun = false, bool blockWrites = false, string? selector = null) =>
            new ManageAppTool(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun || blockWrites))
                .manage_app(null!, action: action, app: selector ?? App.Id.ToString(), role_ids: ids!);

        public void Dispose() => _fake.Dispose();
    }
}
