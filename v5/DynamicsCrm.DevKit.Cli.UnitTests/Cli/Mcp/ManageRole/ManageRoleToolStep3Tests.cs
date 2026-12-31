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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRole;

[TestClass]
[DoNotParallelize]
public sealed class ManageRoleToolStep3Tests
{
    private static readonly Guid PrivExportToExcelId = Guid.Parse("11111111-1111-1111-1111-111111111101");
    private static readonly Guid PrivBulkDeleteId = Guid.Parse("11111111-1111-1111-1111-111111111102");
    private static readonly Guid PrivPublishCustomizationId = Guid.Parse("11111111-1111-1111-1111-111111111103");
    private static readonly Guid CallerUserId = Guid.Parse("99999999-9999-9999-9999-999999999999");

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static ConnectionBundle Bundle(FakeSdkClient fake, bool dryRun = false) =>
        new("DEV", fake.Client, dryRun, null, fake.Client, fake.Client, null!, null!, null!, bypassElicitation: false);

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> ConfirmMisc(bool accepted) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = accepted ? "accept" : "decline",
            Content = accepted
                ? new Dictionary<string, JsonElement>
                {
                    ["confirmSetMiscPrivileges"] = JsonDocument.Parse("true").RootElement.Clone()
                }
                : null
        });

    private static Entity MakeRole(
        Guid roleId,
        string name,
        Guid buId,
        string buName,
        Guid? parentRoleId = null,
        Guid? parentRootRoleId = null,
        int isInherited = 1,
        bool isManaged = false,
        bool isCustomizable = true)
    {
        var entity = new Entity("role", roleId)
        {
            ["roleid"] = roleId,
            ["name"] = name,
            ["businessunitid"] = new EntityReference("businessunit", buId) { Name = buName },
            ["parentrootroleid"] = new EntityReference("role", parentRootRoleId ?? roleId),
            ["isinherited"] = new OptionSetValue(isInherited),
            ["ismanaged"] = isManaged,
            ["iscustomizable"] = new BooleanManagedProperty(isCustomizable)
        };
        if (parentRoleId.HasValue)
            entity["parentroleid"] = new EntityReference("role", parentRoleId.Value);
        return entity;
    }

    private static Entity MakeUser(Guid userId, string fullName, string email, Guid buId, string buName, bool isDisabled = false) =>
        new("systemuser", userId)
        {
            ["systemuserid"] = userId,
            ["fullname"] = fullName,
            ["internalemailaddress"] = email,
            ["domainname"] = email,
            ["businessunitid"] = new EntityReference("businessunit", buId) { Name = buName },
            ["isdisabled"] = isDisabled
        };

    private static Entity MakeTeam(Guid teamId, string name, Guid buId, string buName, int teamType = 0, bool isDefault = false) =>
        new("team", teamId)
        {
            ["teamid"] = teamId,
            ["name"] = name,
            ["teamtype"] = new OptionSetValue(teamType),
            ["isdefault"] = isDefault,
            ["businessunitid"] = new EntityReference("businessunit", buId) { Name = buName }
        };

    private static Entity MakePrivilege(Guid id, string name, bool canBasic, bool canLocal, bool canDeep, bool canGlobal) =>
        new("privilege", id)
        {
            ["privilegeid"] = id,
            ["name"] = name,
            ["canbebasic"] = canBasic,
            ["canbelocal"] = canLocal,
            ["canbedeep"] = canDeep,
            ["canbeglobal"] = canGlobal
        };

    private static Entity MakeIntersect(string entityName, string keyA, Guid valueA, string keyB, Guid valueB) =>
        new(entityName, Guid.NewGuid())
        {
            [keyA] = valueA,
            [keyB] = valueB
        };

    private static List<Entity> StandardMiscPrivileges() =>
    [
        MakePrivilege(PrivExportToExcelId, "prvExportToExcel", canBasic: false, canLocal: false, canDeep: false, canGlobal: true),
        MakePrivilege(PrivBulkDeleteId, "prvBulkDelete", canBasic: true, canLocal: true, canDeep: true, canGlobal: true),
        MakePrivilege(PrivPublishCustomizationId, "prvPublishCustomization", canBasic: false, canLocal: false, canDeep: false, canGlobal: true)
    ];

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

    private static Func<QueryBase, EntityCollection> InMemoryQueryHandler(Dictionary<string, List<Entity>> tables) =>
        query =>
        {
            if (query is not QueryExpression qe)
                return new EntityCollection();
            if (!tables.TryGetValue(qe.EntityName, out var rows))
                return new EntityCollection();
            var matched = rows.Where(e => MatchesFilter(e, qe.Criteria)).ToList();
            return new EntityCollection(matched);
        };

    // ─────────────────────────────────────────────────────────────────────────
    // L472.1 — Miscellaneous privileges (allowlist, deprecated block, escalation, targeted SDK)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L472_1_GetMiscPrivileges_ReturnsStatusDepthAndDeprecatedFlag()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(roleId, "Custom Analyst", buId, "Root BU")],
            ["privilege"] = StandardMiscPrivileges()
        };
        fake.OnRetrieveMultiple = InMemoryQueryHandler(tables);
        fake.OnExecute = req =>
        {
            if (req is RetrieveRolePrivilegesRoleRequest r && r.RoleId == roleId)
            {
                var resp = new RetrieveRolePrivilegesRoleResponse();
                resp.Results["RolePrivileges"] = new[]
                {
                    new RolePrivilege { PrivilegeId = PrivExportToExcelId, Depth = PrivilegeDepth.Global },
                    new RolePrivilege { PrivilegeId = PrivPublishCustomizationId, Depth = PrivilegeDepth.Global }
                };
                return resp;
            }
            throw new InvalidOperationException(req.RequestName);
        };

        var result = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "get_misc_privileges", roleId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var root = result.StructuredContent!.Value;
        Assert.AreEqual("get_misc_privileges", root.GetProperty("action").GetString());
        Assert.AreEqual(2, root.GetProperty("assignedCount").GetInt32());
        Assert.AreEqual(3, root.GetProperty("totalChecked").GetInt32());

        var privs = root.GetProperty("privileges").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);
        Assert.IsTrue(privs["prvExportToExcel"].GetProperty("assigned").GetBoolean());
        Assert.AreEqual("Organization", privs["prvExportToExcel"].GetProperty("depth").GetString());
        Assert.IsFalse(privs["prvExportToExcel"].GetProperty("deprecated").GetBoolean());

        Assert.IsFalse(privs["prvBulkDelete"].GetProperty("assigned").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, privs["prvBulkDelete"].GetProperty("depth").ValueKind);

        Assert.IsTrue(privs["prvPublishCustomization"].GetProperty("assigned").GetBoolean());
        Assert.IsTrue(privs["prvPublishCustomization"].GetProperty("deprecated").GetBoolean());
        Assert.IsTrue(privs["prvPublishCustomization"].GetProperty("grantBlockedByDefault").GetBoolean());
    }

    [TestMethod]
    public async Task L472_1_GetMiscPrivileges_RejectsNonAllowlistedPrivilege()
    {
        using var fake = new FakeSdkClient();
        var payload = McpPayload.From(new JsonObject
        {
            ["privilege_names"] = new JsonArray("prvReadAccount")
        });

        var result = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "get_misc_privileges", Guid.NewGuid().ToString("D"), payload, null, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "not in miscellaneous privilege allowlist");
    }

    [TestMethod]
    public async Task L472_1_SetMiscPrivileges_BlocksGrantingDeprecatedPublishCustomization_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writeCount = 0;
        fake.OnExecute = req =>
        {
            if (req is AddPrivilegesRoleRequest or RemovePrivilegeRoleRequest or ReplacePrivilegesRoleRequest)
                writeCount++;
            throw new InvalidOperationException($"Unexpected SDK call: {req.RequestName}");
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["misc_privileges"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "prvPublishCustomization",
                    ["operation"] = "grant",
                    ["depth"] = "Organization"
                })
        });

        var result = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "set_misc_privileges", Guid.NewGuid().ToString("D"), payload, ConfirmMisc(true), CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "deprecated");
        StringAssert.Contains(Text(result), "prvPublishCustomization");
        Assert.AreEqual(0, writeCount);
    }

    [TestMethod]
    public async Task L472_1_SetMiscPrivileges_AllowsRevokingDeprecatedPublishCustomization_WhenConfirmed()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var removedRequests = new List<RemovePrivilegeRoleRequest>();
        var replaceCalled = false;

        fake.OnRetrieveMultiple = InMemoryQueryHandler(new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(roleId, "Legacy Role", buId, "Root BU")],
            ["privilege"] = StandardMiscPrivileges()
        });
        fake.OnExecute = req =>
        {
            switch (req)
            {
                case RetrieveRolePrivilegesRoleRequest:
                    var rr = new RetrieveRolePrivilegesRoleResponse();
                    rr.Results["RolePrivileges"] = new[]
                    {
                        new RolePrivilege { PrivilegeId = PrivPublishCustomizationId, Depth = PrivilegeDepth.Global }
                    };
                    return rr;
                case WhoAmIRequest:
                    var w = new WhoAmIResponse();
                    w.Results["UserId"] = CallerUserId;
                    return w;
                case RetrieveUserPrivilegesRequest:
                    var up = new RetrieveUserPrivilegesResponse();
                    up.Results["RolePrivileges"] = new[]
                    {
                        new RolePrivilege { PrivilegeId = PrivPublishCustomizationId, Depth = PrivilegeDepth.Global }
                    };
                    return up;
                case RemovePrivilegeRoleRequest rem:
                    removedRequests.Add(rem);
                    return new RemovePrivilegeRoleResponse();
                case ReplacePrivilegesRoleRequest:
                    replaceCalled = true;
                    return new ReplacePrivilegesRoleResponse();
                default:
                    throw new InvalidOperationException(req.RequestName);
            }
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["misc_privileges"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "prvPublishCustomization",
                    ["operation"] = "revoke"
                })
        });

        var result = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "set_misc_privileges", roleId.ToString("D"), payload, ConfirmMisc(true), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("updated", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(1, removedRequests.Count);
        Assert.AreEqual(roleId, removedRequests[0].RoleId);
        Assert.AreEqual(PrivPublishCustomizationId, removedRequests[0].PrivilegeId);
        Assert.IsFalse(replaceCalled);
    }

    [TestMethod]
    public async Task L472_1_SetMiscPrivileges_BlocksCallerPrivilegeEscalation_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var writeCount = 0;

        fake.OnRetrieveMultiple = InMemoryQueryHandler(new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(roleId, "Sales Role", buId, "Root BU")],
            ["privilege"] = StandardMiscPrivileges()
        });
        fake.OnExecute = req =>
        {
            switch (req)
            {
                case RetrieveRolePrivilegesRoleRequest:
                    var rr = new RetrieveRolePrivilegesRoleResponse();
                    rr.Results["RolePrivileges"] = Array.Empty<RolePrivilege>();
                    return rr;
                case WhoAmIRequest:
                    var w = new WhoAmIResponse();
                    w.Results["UserId"] = CallerUserId;
                    return w;
                case RetrieveUserPrivilegesRequest:
                    // Caller has prvBulkDelete only at BusinessUnit (Local), NOT Organization (Global), and lacks prvExportToExcel.
                    var up = new RetrieveUserPrivilegesResponse();
                    up.Results["RolePrivileges"] = new[]
                    {
                        new RolePrivilege { PrivilegeId = PrivBulkDeleteId, Depth = PrivilegeDepth.Local }
                    };
                    return up;
                case AddPrivilegesRoleRequest or RemovePrivilegeRoleRequest or ReplacePrivilegesRoleRequest:
                    writeCount++;
                    return new OrganizationResponse();
                default:
                    throw new InvalidOperationException(req.RequestName);
            }
        };

        // Case 1: Caller depth (Local) lower than requested depth (Global)
        var lowerDepthPayload = McpPayload.From(new JsonObject
        {
            ["misc_privileges"] = new JsonArray(
                new JsonObject { ["name"] = "prvBulkDelete", ["operation"] = "grant", ["depth"] = "Organization" })
        });
        var lowerDepthRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "set_misc_privileges", roleId.ToString("D"), lowerDepthPayload, ConfirmMisc(true), CancellationToken.None);

        Assert.IsTrue(lowerDepthRes.IsError == true);
        StringAssert.Contains(Text(lowerDepthRes), "privilege escalation blocked");
        StringAssert.Contains(lowerDepthRes.StructuredContent!.Value.GetRawText(), "caller_depth_lower_than_requested");
        Assert.AreEqual(0, writeCount);

        // Case 2: Caller completely missing prvExportToExcel
        var missingPrivPayload = McpPayload.From(new JsonObject
        {
            ["misc_privileges"] = new JsonArray(
                new JsonObject { ["name"] = "prvExportToExcel", ["operation"] = "grant", ["depth"] = "Organization" })
        });
        var missingPrivRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "set_misc_privileges", roleId.ToString("D"), missingPrivPayload, ConfirmMisc(true), CancellationToken.None);

        Assert.IsTrue(missingPrivRes.IsError == true);
        StringAssert.Contains(Text(missingPrivRes), "privilege escalation blocked");
        StringAssert.Contains(missingPrivRes.StructuredContent!.Value.GetRawText(), "caller_missing_privilege");
        Assert.AreEqual(0, writeCount);
    }

    [TestMethod]
    public async Task L472_1_SetMiscPrivileges_DryRunAndDeclineConfirmation_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var writeCount = 0;

        fake.OnRetrieveMultiple = InMemoryQueryHandler(new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(roleId, "Sales Role", buId, "Root BU")],
            ["privilege"] = StandardMiscPrivileges()
        });
        fake.OnExecute = req =>
        {
            switch (req)
            {
                case RetrieveRolePrivilegesRoleRequest:
                    var rr = new RetrieveRolePrivilegesRoleResponse();
                    rr.Results["RolePrivileges"] = Array.Empty<RolePrivilege>();
                    return rr;
                case WhoAmIRequest:
                    var w = new WhoAmIResponse();
                    w.Results["UserId"] = CallerUserId;
                    return w;
                case RetrieveUserPrivilegesRequest:
                    var up = new RetrieveUserPrivilegesResponse();
                    up.Results["RolePrivileges"] = new[]
                    {
                        new RolePrivilege { PrivilegeId = PrivExportToExcelId, Depth = PrivilegeDepth.Global }
                    };
                    return up;
                case AddPrivilegesRoleRequest or RemovePrivilegeRoleRequest or ReplacePrivilegesRoleRequest:
                    writeCount++;
                    return new OrganizationResponse();
                default:
                    throw new InvalidOperationException(req.RequestName);
            }
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["misc_privileges"] = new JsonArray(
                new JsonObject { ["name"] = "prvExportToExcel", ["operation"] = "grant", ["depth"] = "Organization" })
        });

        // Dry-run
        var dryRunRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake, dryRun: true), "set_misc_privileges", roleId.ToString("D"), payload, null, CancellationToken.None);
        Assert.IsFalse(dryRunRes.IsError == true, Text(dryRunRes));
        Assert.AreEqual("not_executed", dryRunRes.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, writeCount);

        // Declined confirmation
        var declinedRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake, dryRun: false), "set_misc_privileges", roleId.ToString("D"), payload, ConfirmMisc(false), CancellationToken.None);
        Assert.IsFalse(declinedRes.IsError == true, Text(declinedRes));
        StringAssert.Contains(declinedRes.StructuredContent!.Value.GetRawText(), "confirmation_declined");
        Assert.AreEqual(0, writeCount);
    }

    [TestMethod]
    public async Task L472_1_SetMiscPrivileges_GrantsAndRevokesWithTargetedSdkRequests_NeverReplaces()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        AddPrivilegesRoleRequest? capturedAdd = null;
        var capturedRemovals = new List<RemovePrivilegeRoleRequest>();
        var replaceCalled = false;

        fake.OnRetrieveMultiple = InMemoryQueryHandler(new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(roleId, "Ops Role", buId, "Root BU")],
            ["privilege"] = StandardMiscPrivileges()
        });
        fake.OnExecute = req =>
        {
            switch (req)
            {
                case RetrieveRolePrivilegesRoleRequest:
                    var rr = new RetrieveRolePrivilegesRoleResponse();
                    rr.Results["RolePrivileges"] = new[]
                    {
                        new RolePrivilege { PrivilegeId = PrivBulkDeleteId, Depth = PrivilegeDepth.Local }
                    };
                    return rr;
                case WhoAmIRequest:
                    var w = new WhoAmIResponse();
                    w.Results["UserId"] = CallerUserId;
                    return w;
                case RetrieveUserPrivilegesRequest:
                    var up = new RetrieveUserPrivilegesResponse();
                    up.Results["RolePrivileges"] = new[]
                    {
                        new RolePrivilege { PrivilegeId = PrivExportToExcelId, Depth = PrivilegeDepth.Global },
                        new RolePrivilege { PrivilegeId = PrivBulkDeleteId, Depth = PrivilegeDepth.Global }
                    };
                    return up;
                case AddPrivilegesRoleRequest add:
                    capturedAdd = add;
                    return new AddPrivilegesRoleResponse();
                case RemovePrivilegeRoleRequest rem:
                    capturedRemovals.Add(rem);
                    return new RemovePrivilegeRoleResponse();
                case ReplacePrivilegesRoleRequest:
                    replaceCalled = true;
                    return new ReplacePrivilegesRoleResponse();
                default:
                    throw new InvalidOperationException(req.RequestName);
            }
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["misc_privileges"] = new JsonArray(
                new JsonObject { ["name"] = "prvExportToExcel", ["operation"] = "grant", ["depth"] = "Organization" },
                new JsonObject { ["name"] = "prvBulkDelete", ["operation"] = "revoke" })
        });

        var result = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "set_misc_privileges", roleId.ToString("D"), payload, ConfirmMisc(true), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("updated", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsNotNull(capturedAdd);
        Assert.AreEqual(roleId, capturedAdd.RoleId);
        Assert.AreEqual(1, capturedAdd.Privileges.Length);
        Assert.AreEqual(PrivExportToExcelId, capturedAdd.Privileges[0].PrivilegeId);
        Assert.AreEqual(PrivilegeDepth.Global, capturedAdd.Privileges[0].Depth);

        Assert.AreEqual(1, capturedRemovals.Count);
        Assert.AreEqual(PrivBulkDeleteId, capturedRemovals[0].PrivilegeId);
        Assert.IsFalse(replaceCalled);
    }

    [TestMethod]
    public async Task L472_1_SetMiscPrivileges_RejectsDisallowedDepthForPrivilege_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var writeCount = 0;

        fake.OnRetrieveMultiple = InMemoryQueryHandler(new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(roleId, "Ops Role", buId, "Root BU")],
            ["privilege"] = StandardMiscPrivileges() // prvExportToExcel only allows Global (Organization)
        });
        fake.OnExecute = req =>
        {
            if (req is AddPrivilegesRoleRequest or RemovePrivilegeRoleRequest) writeCount++;
            throw new InvalidOperationException($"Unexpected SDK call: {req.RequestName}");
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["misc_privileges"] = new JsonArray(
                new JsonObject { ["name"] = "prvExportToExcel", ["operation"] = "grant", ["depth"] = "User" })
        });

        var result = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "set_misc_privileges", roleId.ToString("D"), payload, ConfirmMisc(true), CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "is not valid for privilege 'prvExportToExcel'");
        Assert.AreEqual(0, writeCount);
    }

    [TestMethod]
    public async Task L472_1_SetMiscPrivileges_NoChanges_ZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var writeCount = 0;

        fake.OnRetrieveMultiple = InMemoryQueryHandler(new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(roleId, "Ops Role", buId, "Root BU")],
            ["privilege"] = StandardMiscPrivileges()
        });
        fake.OnExecute = req =>
        {
            if (req is RetrieveRolePrivilegesRoleRequest)
            {
                var rr = new RetrieveRolePrivilegesRoleResponse();
                rr.Results["RolePrivileges"] = new[]
                {
                    new RolePrivilege { PrivilegeId = PrivExportToExcelId, Depth = PrivilegeDepth.Global }
                };
                return rr;
            }
            if (req is AddPrivilegesRoleRequest or RemovePrivilegeRoleRequest or ReplacePrivilegesRoleRequest)
                writeCount++;
            throw new InvalidOperationException(req.RequestName);
        };

        var payload = McpPayload.From(new JsonObject
        {
            ["misc_privileges"] = new JsonArray(
                new JsonObject { ["name"] = "prvExportToExcel", ["operation"] = "grant", ["depth"] = "Organization" },
                new JsonObject { ["name"] = "prvBulkDelete", ["operation"] = "revoke" })
        });

        var result = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "set_misc_privileges", roleId.ToString("D"), payload, ConfirmMisc(true), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual("no_changes", result.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(2, result.StructuredContent!.Value.GetProperty("skipped").GetArrayLength());
        Assert.AreEqual(0, writeCount);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L473.1 — list_members (direct, team, both, isinherited, disabled users, BU disambiguation)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L473_1_ListMembers_UserDirectAndViaTeam_PreservesBothSourcesAndIsInherited()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var r1Id = Guid.NewGuid();
        var u1Id = Guid.NewGuid();
        var u2Id = Guid.NewGuid();
        var u3Id = Guid.NewGuid();
        var t1Id = Guid.NewGuid();

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(r1Id, "Salesperson", buId, "Root BU", isInherited: 0)],
            ["systemuserroles"] =
            [
                MakeIntersect("systemuserroles", "roleid", r1Id, "systemuserid", u1Id), // U1 direct
                MakeIntersect("systemuserroles", "roleid", r1Id, "systemuserid", u2Id)  // U2 direct only
            ],
            ["teamroles"] =
            [
                MakeIntersect("teamroles", "roleid", r1Id, "teamid", t1Id)
            ],
            ["team"] =
            [
                MakeTeam(t1Id, "Team T1", buId, "Root BU", teamType: 0)
            ],
            ["teammembership"] =
            [
                MakeIntersect("teammembership", "teamid", t1Id, "systemuserid", u1Id), // U1 also via T1
                MakeIntersect("teammembership", "teamid", t1Id, "systemuserid", u3Id)  // U3 team only
            ],
            ["systemuser"] =
            [
                MakeUser(u1Id, "User U1", "u1@contoso.com", buId, "Root BU"),
                MakeUser(u2Id, "User U2", "u2@contoso.com", buId, "Root BU"),
                MakeUser(u3Id, "User U3", "u3@contoso.com", buId, "Root BU")
            ]
        };
        fake.OnRetrieveMultiple = InMemoryQueryHandler(tables);

        var result = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_members", r1Id.ToString("D"), McpPayload.From(null), null, CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var root = result.StructuredContent!.Value;
        var counts = root.GetProperty("counts");
        Assert.AreEqual(3, counts.GetProperty("totalUsers").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("directOnlyUsers").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("teamOnlyUsers").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("bothSourceUsers").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("totalTeams").GetInt32());

        var usersByName = root.GetProperty("users").EnumerateArray().ToDictionary(u => u.GetProperty("fullName").GetString()!);

        // U1 has R1 directly AND via T1 -> single user with both sources preserved!
        var u1 = usersByName["User U1"];
        Assert.AreEqual("both", u1.GetProperty("assignmentSource").GetString());
        Assert.AreEqual(1, u1.GetProperty("directRoles").GetArrayLength());
        Assert.AreEqual(0, u1.GetProperty("directRoles")[0].GetProperty("isInherited").GetInt32());
        Assert.AreEqual("Team privileges only", u1.GetProperty("directRoles")[0].GetProperty("isInheritedLabel").GetString());
        Assert.AreEqual(1, u1.GetProperty("teamRoles").GetArrayLength());
        Assert.AreEqual("Team T1", u1.GetProperty("teamRoles")[0].GetProperty("teamName").GetString());
        Assert.AreEqual(0, u1.GetProperty("teamRoles")[0].GetProperty("isInherited").GetInt32());
        StringAssert.Contains(u1.GetProperty("teamRoles")[0].GetProperty("teamPrivilegeInheritanceNote").GetString(), "team-owned privileges");

        Assert.AreEqual("direct", usersByName["User U2"].GetProperty("assignmentSource").GetString());
        Assert.AreEqual("team", usersByName["User U3"].GetProperty("assignmentSource").GetString());

        var team = root.GetProperty("teams")[0];
        Assert.AreEqual("Team T1", team.GetProperty("name").GetString());
        Assert.AreEqual(2, team.GetProperty("memberCount").GetInt32());
        Assert.AreEqual(0, team.GetProperty("roles")[0].GetProperty("isInherited").GetInt32());
    }

    [TestMethod]
    public async Task L473_1_ListMembers_DisabledUsersExcludedByDefaultAndIncludedWhenRequested()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var activeId = Guid.NewGuid();
        var disabledId = Guid.NewGuid();

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(roleId, "Support Agent", buId, "Root BU", isInherited: 1)],
            ["systemuserroles"] =
            [
                MakeIntersect("systemuserroles", "roleid", roleId, "systemuserid", activeId),
                MakeIntersect("systemuserroles", "roleid", roleId, "systemuserid", disabledId)
            ],
            ["teamroles"] = [],
            ["team"] = [],
            ["teammembership"] = [],
            ["systemuser"] =
            [
                MakeUser(activeId, "Active Alice", "alice@contoso.com", buId, "Root BU", isDisabled: false),
                MakeUser(disabledId, "Disabled Bob", "bob@contoso.com", buId, "Root BU", isDisabled: true)
            ]
        };
        fake.OnRetrieveMultiple = InMemoryQueryHandler(tables);

        // Default: exclude disabled
        var defaultRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_members", roleId.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(defaultRes.IsError == true, Text(defaultRes));
        var dRoot = defaultRes.StructuredContent!.Value;
        Assert.AreEqual(1, dRoot.GetProperty("counts").GetProperty("totalUsers").GetInt32());
        Assert.AreEqual(1, dRoot.GetProperty("disabledUsersExcluded").GetInt32());
        Assert.AreEqual("Active Alice", dRoot.GetProperty("users")[0].GetProperty("fullName").GetString());
        Assert.AreEqual("Direct User (Basic) access level and Team privileges",
            dRoot.GetProperty("users")[0].GetProperty("directRoles")[0].GetProperty("isInheritedLabel").GetString());

        // include_disabled = true
        var includeRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_members", roleId.ToString("D"),
            McpPayload.From(new JsonObject { ["include_disabled"] = true }), null, CancellationToken.None);
        Assert.IsFalse(includeRes.IsError == true, Text(includeRes));
        var iRoot = includeRes.StructuredContent!.Value;
        Assert.AreEqual(2, iRoot.GetProperty("counts").GetProperty("totalUsers").GetInt32());
        Assert.AreEqual(0, iRoot.GetProperty("disabledUsersExcluded").GetInt32());
    }

    [TestMethod]
    public async Task L473_1_ListMembers_SameNameRoleAcrossDifferentBUs_AmbiguousWithoutBuAndResolvesWithBuId()
    {
        using var fake = new FakeSdkClient();
        var buA = Guid.NewGuid();
        var buB = Guid.NewGuid();
        var roleA = Guid.NewGuid();
        var roleB = Guid.NewGuid();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] =
            [
                MakeRole(roleA, "Regional Lead", buA, "BU North", parentRoleId: null, parentRootRoleId: roleA),
                MakeRole(roleB, "Regional Lead", buB, "BU South", parentRoleId: null, parentRootRoleId: roleB)
            ],
            ["systemuserroles"] =
            [
                MakeIntersect("systemuserroles", "roleid", roleA, "systemuserid", userA),
                MakeIntersect("systemuserroles", "roleid", roleB, "systemuserid", userB)
            ],
            ["teamroles"] = [],
            ["team"] = [],
            ["teammembership"] = [],
            ["systemuser"] =
            [
                MakeUser(userA, "North User", "north@contoso.com", buA, "BU North"),
                MakeUser(userB, "South User", "south@contoso.com", buB, "BU South")
            ]
        };
        fake.OnRetrieveMultiple = InMemoryQueryHandler(tables);

        // Without BU -> ambiguous
        var ambiguous = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_members", "Regional Lead", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(ambiguous.IsError == true);
        StringAssert.Contains(Text(ambiguous), "Ambiguous role name 'Regional Lead'");
        StringAssert.Contains(ambiguous.StructuredContent!.Value.GetRawText(), "distinctFamilyCount");

        // With BU South -> resolves strictly to BU South role
        var resolved = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_members", "Regional Lead",
            McpPayload.From(new JsonObject { ["business_unit_id"] = buB.ToString("D") }), null, CancellationToken.None);
        Assert.IsFalse(resolved.IsError == true, Text(resolved));
        var users = resolved.StructuredContent!.Value.GetProperty("users");
        Assert.AreEqual(1, users.GetArrayLength());
        Assert.AreEqual("South User", users[0].GetProperty("fullName").GetString());
    }

    [TestMethod]
    public async Task L473_1_ListMembers_Pagination_ReturnsPageAndHasMoreFlags()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var u1 = Guid.NewGuid();
        var u2 = Guid.NewGuid();
        var u3 = Guid.NewGuid();

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = [MakeRole(roleId, "Reader", buId, "Root BU")],
            ["systemuserroles"] =
            [
                MakeIntersect("systemuserroles", "roleid", roleId, "systemuserid", u1),
                MakeIntersect("systemuserroles", "roleid", roleId, "systemuserid", u2),
                MakeIntersect("systemuserroles", "roleid", roleId, "systemuserid", u3)
            ],
            ["teamroles"] = [],
            ["team"] = [],
            ["teammembership"] = [],
            ["systemuser"] =
            [
                MakeUser(u1, "Alpha", "a@contoso.com", buId, "Root BU"),
                MakeUser(u2, "Beta", "b@contoso.com", buId, "Root BU"),
                MakeUser(u3, "Gamma", "c@contoso.com", buId, "Root BU")
            ]
        };
        fake.OnRetrieveMultiple = InMemoryQueryHandler(tables);

        var page1 = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_members", roleId.ToString("D"),
            McpPayload.From(new JsonObject { ["page"] = 1, ["page_size"] = 2 }), null, CancellationToken.None);
        Assert.IsFalse(page1.IsError == true, Text(page1));
        Assert.AreEqual(2, page1.StructuredContent!.Value.GetProperty("users").GetArrayLength());
        Assert.IsTrue(page1.StructuredContent!.Value.GetProperty("hasMoreUsers").GetBoolean());

        var page2 = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_members", roleId.ToString("D"),
            McpPayload.From(new JsonObject { ["page"] = 2, ["page_size"] = 2 }), null, CancellationToken.None);
        Assert.IsFalse(page2.IsError == true, Text(page2));
        Assert.AreEqual(1, page2.StructuredContent!.Value.GetProperty("users").GetArrayLength());
        Assert.IsFalse(page2.StructuredContent!.Value.GetProperty("hasMoreUsers").GetBoolean());
        Assert.AreEqual("Gamma", page2.StructuredContent!.Value.GetProperty("users")[0].GetProperty("fullName").GetString());
    }

    [TestMethod]
    public async Task L473_1_ListMembers_ExactVsRoleFamilyScope_AggregatesOnlySameFamily()
    {
        using var fake = new FakeSdkClient();
        var rootBu = Guid.NewGuid();
        var childBu = Guid.NewGuid();
        var otherBu = Guid.NewGuid();
        var rootRoleId = Guid.NewGuid();
        var childRoleId = Guid.NewGuid();
        var otherBranchRoleId = Guid.NewGuid();
        var rootUser = Guid.NewGuid();
        var childUser = Guid.NewGuid();
        var otherBranchUser = Guid.NewGuid();

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] =
            [
                MakeRole(rootRoleId, "Salesperson", rootBu, "Root BU", parentRoleId: null, parentRootRoleId: rootRoleId, isInherited: 1),
                MakeRole(childRoleId, "Salesperson", childBu, "West BU", parentRoleId: rootRoleId, parentRootRoleId: rootRoleId, isInherited: 1),
                MakeRole(otherBranchRoleId, "Salesperson", otherBu, "External BU", parentRoleId: null, parentRootRoleId: otherBranchRoleId, isInherited: 0)
            ],
            ["systemuserroles"] =
            [
                MakeIntersect("systemuserroles", "roleid", rootRoleId, "systemuserid", rootUser),
                MakeIntersect("systemuserroles", "roleid", childRoleId, "systemuserid", childUser),
                MakeIntersect("systemuserroles", "roleid", otherBranchRoleId, "systemuserid", otherBranchUser)
            ],
            ["teamroles"] = [],
            ["team"] = [],
            ["teammembership"] = [],
            ["systemuser"] =
            [
                MakeUser(rootUser, "Root User", "root@contoso.com", rootBu, "Root BU"),
                MakeUser(childUser, "West User", "west@contoso.com", childBu, "West BU"),
                MakeUser(otherBranchUser, "External User", "ext@contoso.com", otherBu, "External BU")
            ]
        };
        fake.OnRetrieveMultiple = InMemoryQueryHandler(tables);

        // exact on rootRoleId -> only Root User
        var exactRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_members", rootRoleId.ToString("D"),
            McpPayload.From(new JsonObject { ["scope"] = "exact" }), null, CancellationToken.None);
        Assert.IsFalse(exactRes.IsError == true, Text(exactRes));
        Assert.AreEqual(1, exactRes.StructuredContent!.Value.GetProperty("counts").GetProperty("totalUsers").GetInt32());
        Assert.AreEqual("Root User", exactRes.StructuredContent!.Value.GetProperty("users")[0].GetProperty("fullName").GetString());

        // role_family on rootRoleId -> Root User + West User (NOT External User from different parentrootroleid)
        var familyRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_members", rootRoleId.ToString("D"),
            McpPayload.From(new JsonObject { ["scope"] = "role_family" }), null, CancellationToken.None);
        Assert.IsFalse(familyRes.IsError == true, Text(familyRes));
        var fRoot = familyRes.StructuredContent!.Value;
        Assert.AreEqual(2, fRoot.GetProperty("rolesInScopeCount").GetInt32());
        Assert.AreEqual(2, fRoot.GetProperty("counts").GetProperty("totalUsers").GetInt32());
        var names = fRoot.GetProperty("users").EnumerateArray().Select(u => u.GetProperty("fullName").GetString()).ToHashSet();
        Assert.IsTrue(names.Contains("Root User"));
        Assert.IsTrue(names.Contains("West User"));
        Assert.IsFalse(names.Contains("External User"));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // L473.2 — list_bu_roles (parentrootroleid tree, exact vs role_family, same-name branches)
    // ─────────────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task L473_2_ListBuRoles_RoleFamily_BuildsHierarchyTreeAndIsolatesOtherSameNameBranch()
    {
        using var fake = new FakeSdkClient();
        var rootBu = Guid.NewGuid();
        var childBu1 = Guid.NewGuid();
        var grandChildBu = Guid.NewGuid();
        var separateBu = Guid.NewGuid();

        // Branch 1: parentrootroleid = rootRole1
        var rootRole1 = Guid.NewGuid();
        var childRole1 = Guid.NewGuid();
        var grandChildRole1 = Guid.NewGuid();

        // Branch 2: same role name "Account Manager", DIFFERENT parentrootroleid
        var separateBranchRoot = Guid.NewGuid();

        var tables = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] =
            [
                MakeRole(rootRole1, "Account Manager", rootBu, "Corp Root", parentRoleId: null, parentRootRoleId: rootRole1, isInherited: 1),
                MakeRole(childRole1, "Account Manager", childBu1, "EMEA", parentRoleId: rootRole1, parentRootRoleId: rootRole1, isInherited: 1),
                MakeRole(grandChildRole1, "Account Manager", grandChildBu, "EMEA-DE", parentRoleId: childRole1, parentRootRoleId: rootRole1, isInherited: 1),
                MakeRole(separateBranchRoot, "Account Manager", separateBu, "Subsidiary X", parentRoleId: null, parentRootRoleId: separateBranchRoot, isInherited: 0)
            ]
        };
        fake.OnRetrieveMultiple = InMemoryQueryHandler(tables);

        // 1. Ambiguous when queried by name without BU/GUID across 2 different branches
        var ambiguous = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_bu_roles", "Account Manager", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(ambiguous.IsError == true);
        StringAssert.Contains(Text(ambiguous), "2 distinct role branches");

        // 2. Querying by childRole1 GUID with scope='role_family' expands ONLY Branch 1 (3 roles), never Branch 2
        var familyRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_bu_roles", childRole1.ToString("D"),
            McpPayload.From(new JsonObject { ["scope"] = "role_family" }), null, CancellationToken.None);
        Assert.IsFalse(familyRes.IsError == true, Text(familyRes));
        var fRoot = familyRes.StructuredContent!.Value;
        Assert.AreEqual("role_family", fRoot.GetProperty("scope").GetString());
        Assert.AreEqual(rootRole1.ToString("D"), fRoot.GetProperty("rootRoleId").GetString());
        Assert.AreEqual(3, fRoot.GetProperty("totalCount").GetInt32());

        var returnedIds = fRoot.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("roleId").GetString()).ToHashSet();
        Assert.IsTrue(returnedIds.Contains(rootRole1.ToString("D")));
        Assert.IsTrue(returnedIds.Contains(childRole1.ToString("D")));
        Assert.IsTrue(returnedIds.Contains(grandChildRole1.ToString("D")));
        Assert.IsFalse(returnedIds.Contains(separateBranchRoot.ToString("D")));

        // Verify nested tree structure: Corp Root -> EMEA -> EMEA-DE
        var treeRoot = fRoot.GetProperty("tree")[0];
        Assert.AreEqual("Corp Root", treeRoot.GetProperty("businessUnitName").GetString());
        Assert.AreEqual(0, treeRoot.GetProperty("depth").GetInt32());
        var level1 = treeRoot.GetProperty("children")[0];
        Assert.AreEqual("EMEA", level1.GetProperty("businessUnitName").GetString());
        Assert.AreEqual(1, level1.GetProperty("depth").GetInt32());
        var level2 = level1.GetProperty("children")[0];
        Assert.AreEqual("EMEA-DE", level2.GetProperty("businessUnitName").GetString());
        Assert.AreEqual(2, level2.GetProperty("depth").GetInt32());

        // 3. scope='exact' returns ONLY childRole1
        var exactRes = await RoleGovernanceOperations.RunAsync(
            Bundle(fake), "list_bu_roles", childRole1.ToString("D"),
            McpPayload.From(new JsonObject { ["scope"] = "exact" }), null, CancellationToken.None);
        Assert.IsFalse(exactRes.IsError == true, Text(exactRes));
        var eRoot = exactRes.StructuredContent!.Value;
        Assert.AreEqual("exact", eRoot.GetProperty("scope").GetString());
        Assert.AreEqual(1, eRoot.GetProperty("totalCount").GetInt32());
        Assert.AreEqual(childRole1.ToString("D"), eRoot.GetProperty("roles")[0].GetProperty("roleId").GetString());
    }
}
