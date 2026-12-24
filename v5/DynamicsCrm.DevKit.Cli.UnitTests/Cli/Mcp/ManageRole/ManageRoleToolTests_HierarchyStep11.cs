#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRole;

/// <summary>
/// DEVKIT-HIERARCHY-001 (L551.1): Unit tests for <see cref="HierarchyOperations"/>
/// covering position CRUD, cycle detection (P1 -> P2 & self-parent), guarded delete
/// (assigned users / child positions), user position assignment without altering manager,
/// and organization hierarchy security model inspection & configuration.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ManageRoleToolTests_HierarchyStep11
{
    private static readonly Guid OrgId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid CallerUserId = Guid.Parse("99999999-9999-9999-9999-999999999999");

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static ConnectionBundle Bundle(FakeSdkClient fake, bool dryRun = false) =>
        new("DEV", fake.Client, dryRun, null, fake.Client, fake.Client, null!, null!, null!, bypassElicitation: false);

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> ConfirmWith(string fieldName, bool accepted) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = accepted ? "accept" : "decline",
            Content = accepted
                ? new Dictionary<string, JsonElement>
                {
                    [fieldName] = JsonDocument.Parse("true").RootElement.Clone()
                }
                : null
        });

    private static Entity MakePosition(Guid id, string name, Guid? parentId = null, string? parentName = null, string? description = null)
    {
        var entity = new Entity("position", id)
        {
            ["positionid"] = id,
            ["name"] = name,
            ["statecode"] = new OptionSetValue(0)
        };
        if (parentId.HasValue)
            entity["parentpositionid"] = new EntityReference("position", parentId.Value) { Name = parentName };
        if (description != null)
            entity["description"] = description;
        return entity;
    }

    private static Entity MakeUser(Guid id, string fullName, string email, Guid? positionId = null, Guid? managerId = null)
    {
        var entity = new Entity("systemuser", id)
        {
            ["systemuserid"] = id,
            ["fullname"] = fullName,
            ["internalemailaddress"] = email,
            ["domainname"] = email,
            ["isdisabled"] = false
        };
        if (positionId.HasValue)
            entity["positionid"] = new EntityReference("position", positionId.Value);
        if (managerId.HasValue)
            entity["parentsystemuserid"] = new EntityReference("systemuser", managerId.Value);
        return entity;
    }

    private static Entity MakeOrg(bool? enabled = false, bool? usePosition = false, int? maxDepth = 3)
    {
        var entity = new Entity("organization", OrgId)
        {
            ["organizationid"] = OrgId
        };
        if (enabled.HasValue)
            entity["ishierarchicalsecuritymodelenabled"] = enabled.Value;
        if (usePosition.HasValue)
            entity["usepositionhierarchy"] = usePosition.Value;
        if (maxDepth.HasValue)
            entity["maxdepthforhierarchicalsecuritymodel"] = maxDepth.Value;
        return entity;
    }

    private static void WireInMemory(
        FakeSdkClient fake,
        Dictionary<string, List<Entity>> tables,
        bool isSystemAdmin = true)
    {
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
            {
                var resp = new WhoAmIResponse();
                resp.Results["UserId"] = CallerUserId;
                resp.Results["OrganizationId"] = OrgId;
                return resp;
            }
            throw new InvalidOperationException($"Unexpected Execute request: {req.RequestName}");
        };

        fake.OnRetrieveMultiple = query =>
        {
            if (query is FetchExpression fe && fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase))
            {
                if (!isSystemAdmin)
                    return new EntityCollection();
                return new EntityCollection(
                [
                    new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }
                ]);
            }

            if (query is QueryExpression qe && tables.TryGetValue(qe.EntityName, out var rows))
            {
                var matched = rows.Where(e => MatchesFilter(e, qe.Criteria)).ToList();
                return new EntityCollection(matched);
            }

            return new EntityCollection();
        };

        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (tables.TryGetValue(entityName, out var rows))
            {
                var found = rows.FirstOrDefault(e => e.Id == id);
                if (found != null)
                    return found;
            }
            throw new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { Message = $"{entityName} with Id = {id:D} Does Not Exist" },
                new FaultReason($"{entityName} with Id = {id:D} Does Not Exist"));
        };
    }

    private static bool MatchesFilter(Entity entity, FilterExpression? filter)
    {
        if (filter == null) return true;
        var results = new List<bool>();
        foreach (var cond in filter.Conditions)
            results.Add(MatchesCondition(entity, cond));
        foreach (var child in filter.Filters)
            results.Add(MatchesFilter(entity, child));
        if (results.Count == 0) return true;
        return filter.FilterOperator == LogicalOperator.Or
            ? results.Any(r => r)
            : results.All(r => r);
    }

    private static bool MatchesCondition(Entity entity, ConditionExpression cond)
    {
        entity.Attributes.TryGetValue(cond.AttributeName, out var rawVal);
        object? val = rawVal is EntityReference er ? er.Id : rawVal;

        return cond.Operator switch
        {
            ConditionOperator.Null => val == null,
            ConditionOperator.NotNull => val != null,
            ConditionOperator.Equal => cond.Values.Count > 0 && ValuesEqual(val, cond.Values[0]),
            ConditionOperator.In => cond.Values.Any(v => ValuesEqual(val, v)),
            _ => true
        };
    }

    private static bool ValuesEqual(object? a, object? b)
    {
        if (a == null && b == null) return true;
        if (a == null || b == null) return false;
        if (a is string sa && b is string sb)
            return string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase);
        return Equals(a, b);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 1. list_positions & detail_position (read-only, 0 writes)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L551_1_ListPositions_ReturnsParentChainAndDepth_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var p3 = Guid.NewGuid();
        var writes = 0;

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] =
            [
                MakePosition(p1, "CEO"),
                MakePosition(p2, "VP Sales", p1, "CEO"),
                MakePosition(p3, "Regional Manager", p2, "VP Sales")
            ]
        };
        WireInMemory(fake, tables);
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "", null, McpPayload.From(null), null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, writes);
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("list_positions", root.GetProperty("action").GetString());
        Assert.AreEqual(3, root.GetProperty("totalCount").GetInt32());

        var byName = root.GetProperty("positions").EnumerateArray()
            .ToDictionary(x => x.GetProperty("name").GetString()!);
        Assert.AreEqual(0, byName["CEO"].GetProperty("depth").GetInt32());
        Assert.AreEqual("CEO", byName["CEO"].GetProperty("hierarchyPath").GetString());
        Assert.AreEqual(1, byName["VP Sales"].GetProperty("depth").GetInt32());
        Assert.AreEqual("CEO > VP Sales", byName["VP Sales"].GetProperty("hierarchyPath").GetString());
        Assert.AreEqual(2, byName["Regional Manager"].GetProperty("depth").GetInt32());
        Assert.AreEqual("CEO > VP Sales > Regional Manager", byName["Regional Manager"].GetProperty("hierarchyPath").GetString());
    }

    [TestMethod]
    public async Task L551_1_DetailPosition_ReturnsAncestorsChildrenAndAssignedUsers_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var p3 = Guid.NewGuid();
        var u1 = Guid.NewGuid();
        var writes = 0;

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] =
            [
                MakePosition(p1, "CEO"),
                MakePosition(p2, "VP Sales", p1, "CEO", "Leads sales"),
                MakePosition(p3, "Sales Manager", p2, "VP Sales")
            ],
            ["systemuser"] =
            [
                MakeUser(u1, "Alice VP", "alice@contoso.com", positionId: p2)
            ]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = _ => { writes++; };
        fake.OnDelete = (_, _) => { writes++; };

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "detail", p2.ToString("D"), McpPayload.From(null), null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, writes);
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("detail_position", root.GetProperty("action").GetString());
        Assert.AreEqual("CEO > VP Sales", root.GetProperty("hierarchyPath").GetString());
        Assert.AreEqual(1, root.GetProperty("ancestors").GetArrayLength());
        Assert.AreEqual(1, root.GetProperty("childPositionCount").GetInt32());
        Assert.AreEqual(1, root.GetProperty("assignedUserCount").GetInt32());
        Assert.IsTrue(root.GetProperty("hasDependencies").GetBoolean());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 2. create_position (valid tree, missing parent, dry-run)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L551_1_CreatePosition_DryRun_ReturnsPreview_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var writes = 0;
        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] = [MakePosition(p1, "CEO")]
        };
        WireInMemory(fake, tables);
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };

        var payload = McpPayload.From(new JsonObject
        {
            ["name"] = "VP Engineering",
            ["parent_position_id"] = p1.ToString("D"),
            ["dry_run"] = true
        });

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "create_position", null, payload, null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, writes);
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("not_executed", root.GetProperty("status").GetString());
        Assert.IsTrue(root.GetProperty("dryRun").GetBoolean());
    }

    [TestMethod]
    public async Task L551_1_CreatePosition_ValidParent_CreatesRecord()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var createdId = Guid.NewGuid();
        Entity? created = null;
        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] = [MakePosition(p1, "CEO")]
        };
        WireInMemory(fake, tables);
        fake.OnCreate = e =>
        {
            created = e;
            return createdId;
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["name"] = "VP Engineering",
            ["parent_position_id"] = p1.ToString("D"),
            ["description"] = "Engineering org"
        });

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "create", null, payload, null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsNotNull(created);
        Assert.AreEqual("position", created!.LogicalName);
        Assert.AreEqual("VP Engineering", created.GetAttributeValue<string>("name"));
        Assert.AreEqual(p1, created.GetAttributeValue<EntityReference>("parentpositionid")?.Id);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 3. update_position — cycle detection (P1 -> P2 and self-parent), 0 writes
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L551_1_UpdatePosition_CycleP1UnderP2_BlockedWithCycleDetected_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var writes = 0;

        // P1 is parent of P2; attempt to move P1 under P2 -> cycle!
        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] =
            [
                MakePosition(p1, "P1"),
                MakePosition(p2, "P2", p1, "P1")
            ]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = _ => { writes++; };

        var payload = McpPayload.From(new JsonObject
        {
            ["parent_position_id"] = p2.ToString("D")
        });

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "update_position", p1.ToString("D"), payload, null, CancellationToken.None);

        Assert.IsTrue(result.IsError == true, "Expected cycle detection error.");
        Assert.AreEqual(0, writes, "Cycle detection must perform 0 writes.");
        var root = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("cycle_detected", root.GetProperty("status").GetString());
        StringAssert.Contains(Text(result), "cycle detected");
    }

    [TestMethod]
    public async Task L551_1_UpdatePosition_SelfParent_BlockedWithCycleDetected_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var writes = 0;

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] = [MakePosition(p1, "P1")]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = _ => { writes++; };

        var payload = McpPayload.From(new JsonObject
        {
            ["parent_position_id"] = p1.ToString("D")
        });

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "update", p1.ToString("D"), payload, null, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        var root = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("cycle_detected", root.GetProperty("status").GetString());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 4. delete_position — blocked by assigned user or child, dry-run, confirm
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L551_1_DeletePosition_WithAssignedUser_Blocked_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var u1 = Guid.NewGuid();
        var writes = 0;

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] = [MakePosition(p1, "Sales Rep")],
            ["systemuser"] = [MakeUser(u1, "Bob Rep", "bob@contoso.com", positionId: p1)]
        };
        WireInMemory(fake, tables);
        fake.OnDelete = (_, _) => { writes++; };

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "delete_position", p1.ToString("D"), McpPayload.From(null),
            ConfirmWith("confirmDeletePosition", true), CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        var root = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("blocked_dependencies", root.GetProperty("status").GetString());
        Assert.AreEqual(1, root.GetProperty("assignedUserCount").GetInt32());
    }

    [TestMethod]
    public async Task L551_1_DeletePosition_WithChildPosition_Blocked_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var writes = 0;

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] =
            [
                MakePosition(p1, "VP Sales"),
                MakePosition(p2, "Regional Manager", p1, "VP Sales")
            ],
            ["systemuser"] = []
        };
        WireInMemory(fake, tables);
        fake.OnDelete = (_, _) => { writes++; };

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "delete", p1.ToString("D"), McpPayload.From(null),
            ConfirmWith("confirmDeletePosition", true), CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        var root = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("blocked_dependencies", root.GetProperty("status").GetString());
        Assert.AreEqual(1, root.GetProperty("childPositionCount").GetInt32());
    }

    [TestMethod]
    public async Task L551_1_DeletePosition_DryRunAndDeclinedConfirmation_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var writes = 0;

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] = [MakePosition(p1, "Temp Position")],
            ["systemuser"] = []
        };
        WireInMemory(fake, tables);
        fake.OnDelete = (_, _) => { writes++; };

        // Dry-run preview
        var dryResult = await HierarchyOperations.RunAsync(
            Bundle(fake), "delete_position", p1.ToString("D"),
            McpPayload.From(new JsonObject { ["dry_run"] = true }),
            null, CancellationToken.None);

        Assert.IsFalse(dryResult.IsError == true, Text(dryResult));
        Assert.AreEqual(0, writes);
        Assert.AreEqual("not_executed", dryResult.StructuredContent!.Value.GetProperty("status").GetString());

        // Declined confirmation
        var declinedResult = await HierarchyOperations.RunAsync(
            Bundle(fake), "delete_position", p1.ToString("D"),
            McpPayload.From(null),
            ConfirmWith("confirmDeletePosition", false), CancellationToken.None);

        Assert.AreEqual("confirmation_declined", declinedResult.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task L551_1_DeletePosition_AcceptedConfirmation_DeletesLeafPosition()
    {
        using var fake = new FakeSdkClient();
        var p1 = Guid.NewGuid();
        var deleted = new List<(string Entity, Guid Id)>();

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] = [MakePosition(p1, "Leaf Position")],
            ["systemuser"] = []
        };
        WireInMemory(fake, tables);
        fake.OnDelete = (entityName, id) => deleted.Add((entityName, id));

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "delete_position", p1.ToString("D"),
            McpPayload.From(null),
            ConfirmWith("confirmDeletePosition", true), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(1, deleted.Count);
        Assert.AreEqual("position", deleted[0].Entity);
        Assert.AreEqual(p1, deleted[0].Id);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 5. assign_position — updates systemuser.positionid only, never manager
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L551_1_AssignPosition_UpdatesOnlyPositionId_NeverAltersManager()
    {
        using var fake = new FakeSdkClient();
        var u1 = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var p1 = Guid.NewGuid();
        Entity? updatedUser = null;

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] = [MakePosition(p1, "Account Executive")],
            ["systemuser"] = [MakeUser(u1, "Carol AE", "carol@contoso.com", positionId: null, managerId: managerId)]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = e => { updatedUser = e; };

        var payload = McpPayload.From(new JsonObject
        {
            ["user_id"] = u1.ToString("D"),
            ["position_id"] = p1.ToString("D")
        });

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "assign_position", null, payload, null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsNotNull(updatedUser);
        Assert.AreEqual("systemuser", updatedUser!.LogicalName);
        Assert.AreEqual(u1, updatedUser.Id);
        Assert.AreEqual(1, updatedUser.Attributes.Count);
        Assert.IsTrue(updatedUser.Attributes.ContainsKey("positionid"));
        Assert.IsFalse(updatedUser.Attributes.ContainsKey("parentsystemuserid"),
            "assign_position must NEVER silently modify systemuser.parentsystemuserid (manager).");
        Assert.AreEqual(p1, updatedUser.GetAttributeValue<EntityReference>("positionid")?.Id);
        Assert.IsTrue(result.StructuredContent!.Value.GetProperty("managerPreserved").GetBoolean());
    }

    [TestMethod]
    public async Task L551_1_AssignPosition_ClearAndDryRun_PreservesManager()
    {
        using var fake = new FakeSdkClient();
        var u1 = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var p1 = Guid.NewGuid();
        var updates = new List<Entity>();

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["position"] = [MakePosition(p1, "Account Executive")],
            ["systemuser"] = [MakeUser(u1, "Carol AE", "carol@contoso.com", positionId: p1, managerId: managerId)]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = e => updates.Add(e);

        // Dry-run clear -> 0 writes
        var dryResult = await HierarchyOperations.RunAsync(
            Bundle(fake), "assign_position", u1.ToString("D"),
            McpPayload.From(new JsonObject { ["position_id"] = "", ["dry_run"] = true }),
            null, CancellationToken.None);

        Assert.IsFalse(dryResult.IsError == true, Text(dryResult));
        Assert.AreEqual(0, updates.Count);

        // Actual clear -> sets positionid=null, leaves parentsystemuserid untouched
        var clearResult = await HierarchyOperations.RunAsync(
            Bundle(fake), "assign_position", u1.ToString("D"),
            McpPayload.From(new JsonObject { ["position_id"] = "" }),
            null, CancellationToken.None);

        Assert.IsFalse(clearResult.IsError == true, Text(clearResult));
        Assert.AreEqual(1, updates.Count);
        Assert.IsNull(updates[0]["positionid"]);
        Assert.IsFalse(updates[0].Attributes.ContainsKey("parentsystemuserid"));
        Assert.AreEqual("cleared", clearResult.StructuredContent!.Value.GetProperty("status").GetString());
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 6. inspect_model & configure_model (org hierarchy security)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L551_1_InspectModel_ReturnsDisabledModelAndDepth_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["organization"] = [MakeOrg(enabled: false, usePosition: false, maxDepth: 3)]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = _ => { writes++; };

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "inspect_model", null, McpPayload.From(null), null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, writes);
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("inspect_model", root.GetProperty("action").GetString());
        Assert.IsFalse(root.GetProperty("isHierarchicalSecurityModelEnabled").GetBoolean());
        Assert.IsFalse(root.GetProperty("usePositionHierarchy").GetBoolean());
        Assert.AreEqual("disabled", root.GetProperty("model").GetString());
        Assert.AreEqual(3, root.GetProperty("maxDepthForHierarchicalSecurityModel").GetInt32());
    }

    [TestMethod]
    public async Task L551_1_ConfigureModel_DryRunPreviewsOrgWideImpact_AndPreservesDepth_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["organization"] = [MakeOrg(enabled: false, usePosition: false, maxDepth: 3)]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = _ => { writes++; };

        var payload = McpPayload.From(new JsonObject
        {
            ["model"] = "position",
            ["dry_run"] = true
        });

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "configure_model", null, payload, null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, writes);
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("not_executed", root.GetProperty("status").GetString());
        Assert.AreEqual("disabled", root.GetProperty("previousModel").GetString());
        Assert.AreEqual("position", root.GetProperty("newModel").GetString());
        Assert.AreEqual(3, root.GetProperty("newMaxDepth").GetInt32());
        Assert.IsTrue(root.GetProperty("depthPreserved").GetBoolean());
        StringAssert.Contains(root.GetProperty("impactSummary").GetString()!, "org-wide");
    }

    [TestMethod]
    public async Task L551_1_ConfigureModel_DeclinedConfirmation_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["organization"] = [MakeOrg(enabled: false, usePosition: false, maxDepth: 3)]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = _ => { writes++; };

        var payload = McpPayload.From(new JsonObject
        {
            ["model"] = "manager"
        });

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "configure_model", null, payload,
            ConfirmWith("confirmConfigureHierarchyModel", false), CancellationToken.None);

        Assert.AreEqual("confirmation_declined", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task L551_1_ConfigureModel_AcceptedConfirmation_PreservesDepthWhenOmitted_AndOnlyWritesAllowedOrgColumns()
    {
        using var fake = new FakeSdkClient();
        Entity? updatedOrg = null;
        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["organization"] = [MakeOrg(enabled: false, usePosition: false, maxDepth: 3)]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = e => { updatedOrg = e; };

        var payload = McpPayload.From(new JsonObject
        {
            ["model"] = "position"
            // max_depth intentionally omitted -> must preserve existing depth (3)
        });

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "configure_model", null, payload,
            ConfirmWith("confirmConfigureHierarchyModel", true), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.IsNotNull(updatedOrg);
        Assert.AreEqual("organization", updatedOrg!.LogicalName);
        Assert.AreEqual(OrgId, updatedOrg.Id);
        Assert.AreEqual(true, updatedOrg["ishierarchicalsecuritymodelenabled"]);
        Assert.AreEqual(true, updatedOrg["usepositionhierarchy"]);
        Assert.IsFalse(updatedOrg.Attributes.ContainsKey("maxdepthforhierarchicalsecuritymodel"),
            "Omitted max_depth must preserve existing depth without overwriting the column.");

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ishierarchicalsecuritymodelenabled",
            "usepositionhierarchy",
            "maxdepthforhierarchicalsecuritymodel"
        };
        Assert.IsTrue(updatedOrg.Attributes.Keys.All(k => allowed.Contains(k)));

        var root = result.StructuredContent!.Value;
        Assert.AreEqual("updated", root.GetProperty("status").GetString());
        Assert.AreEqual("position", root.GetProperty("model").GetString());
        Assert.AreEqual(3, root.GetProperty("maxDepthForHierarchicalSecurityModel").GetInt32());
        Assert.IsTrue(root.GetProperty("depthPreserved").GetBoolean());
    }

    [TestMethod]
    public async Task L551_1_ConfigureModel_InvalidMaxDepth_Rejected_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["organization"] = [MakeOrg(enabled: true, usePosition: false, maxDepth: 3)]
        };
        WireInMemory(fake, tables);
        fake.OnUpdate = _ => { writes++; };

        var payload = McpPayload.From(new JsonObject
        {
            ["max_depth"] = 0
        });

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "configure_model", null, payload,
            ConfirmWith("confirmConfigureHierarchyModel", true), CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        StringAssert.Contains(Text(result), "max_depth");
    }

    [TestMethod]
    public async Task L551_1_ConfigureModel_UnavailableOrPermissionDeniedConfig_HandledCleanly_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;

        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
            {
                var resp = new WhoAmIResponse();
                resp.Results["UserId"] = CallerUserId;
                resp.Results["OrganizationId"] = OrgId;
                return resp;
            }
            throw new InvalidOperationException(req.RequestName);
        };
        fake.OnRetrieve = (_, _, _) => throw new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { Message = "SecLib::AccessCheckEx2 failed. Missing prvReadOrganization." },
            new FaultReason("Missing prvReadOrganization"));
        fake.OnUpdate = _ => { writes++; };

        var result = await HierarchyOperations.RunAsync(
            Bundle(fake), "configure_model", null,
            McpPayload.From(new JsonObject { ["model"] = "manager" }),
            ConfirmWith("confirmConfigureHierarchyModel", true), CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, writes);
        var root = result.StructuredContent!.Value.GetProperty("details");
        Assert.AreEqual("config_unavailable", root.GetProperty("status").GetString());
    }
}
