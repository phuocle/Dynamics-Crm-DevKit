#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageRole;

[TestClass]
public sealed class ManageRoleDepthAndBatchTests
{
    [TestMethod]
    public void DepthNormalizationAndReverseMapping_MatchesPrivilegeDepthEnum()
    {
        Assert.AreEqual("User", ManageRoleTool.NormalizeDepth("User"));
        Assert.AreEqual("User", ManageRoleTool.NormalizeDepth("user"));
        Assert.AreEqual("BusinessUnit", ManageRoleTool.NormalizeDepth("BusinessUnit"));
        Assert.AreEqual("BusinessUnit", ManageRoleTool.NormalizeDepth("businessunit"));
        Assert.AreEqual("BusinessUnit", ManageRoleTool.NormalizeDepth("BU"));
        Assert.AreEqual("Parent:ChildBU", ManageRoleTool.NormalizeDepth("Parent:ChildBU"));
        Assert.AreEqual("Parent:ChildBU", ManageRoleTool.NormalizeDepth("parent:childbu"));
        Assert.AreEqual("Organization", ManageRoleTool.NormalizeDepth("Organization"));
        Assert.AreEqual("Organization", ManageRoleTool.NormalizeDepth("Org"));
        Assert.AreEqual("None", ManageRoleTool.NormalizeDepth("None"));

        Assert.AreEqual((int)PrivilegeDepth.Basic, ManageRoleTool.ReverseDepthMask("User"));
        Assert.AreEqual((int)PrivilegeDepth.Local, ManageRoleTool.ReverseDepthMask("BusinessUnit"));
        Assert.AreEqual((int)PrivilegeDepth.Local, ManageRoleTool.ReverseDepthMask("Businessunit"));
        Assert.AreEqual((int)PrivilegeDepth.Local, ManageRoleTool.ReverseDepthMask("BU"));
        Assert.AreEqual((int)PrivilegeDepth.Deep, ManageRoleTool.ReverseDepthMask("Parent:ChildBU"));
        Assert.AreEqual((int)PrivilegeDepth.Deep, ManageRoleTool.ReverseDepthMask("Parent:childbu"));
        Assert.AreEqual((int)PrivilegeDepth.Global, ManageRoleTool.ReverseDepthMask("Organization"));
        Assert.AreEqual((int)PrivilegeDepth.Global, ManageRoleTool.ReverseDepthMask("Org"));
    }

    [TestMethod]
    public async Task RoleUpdate_BusinessUnitAndParentChildBu_SendsLocalAndDeepPrivilegeDepth()
    {
        using var fake = new FakeSdkClient();
        var roleId = Guid.NewGuid();
        var buId = Guid.NewGuid();
        var privReadBuId = Guid.NewGuid();
        var privReadAccountId = Guid.NewGuid();
        var privWriteAccountId = Guid.NewGuid();
        var privReadContactId = Guid.NewGuid();
        ReplacePrivilegesRoleRequest? capturedReplace = null;

        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results =
                {
                    ["EntityMetadata"] = new[]
                    {
                        new EntityMetadata { LogicalName = "businessunit", SchemaName = "BusinessUnit" },
                        new EntityMetadata { LogicalName = "account", SchemaName = "Account" },
                        new EntityMetadata { LogicalName = "contact", SchemaName = "Contact" }
                    }
                }
            },
            ReplacePrivilegesRoleRequest r => HandleReplace(r),
            _ => new OrganizationResponse()
        };

        OrganizationResponse HandleReplace(ReplacePrivilegesRoleRequest r)
        {
            capturedReplace = r;
            return new ReplacePrivilegesRoleResponse();
        }

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression fe)
            {
                if (fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase) && !fe.Query.Contains("roleprivileges", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                return new EntityCollection();
            }
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "role")
                    return new EntityCollection([new Entity("role", roleId)
                    {
                        ["roleid"] = roleId,
                        ["name"] = "Union Member",
                        ["businessunitid"] = new EntityReference("businessunit", buId),
                        ["ismanaged"] = false
                    }]);
                if (qe.EntityName == "privilege")
                {
                    var name = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "name")?.Values.FirstOrDefault()?.ToString();
                    var pid = name?.ToLowerInvariant() switch
                    {
                        "prvreadbusinessunit" => privReadBuId,
                        "prvreadaccount" => privReadAccountId,
                        "prvwriteaccount" => privWriteAccountId,
                        "prvreadcontact" => privReadContactId,
                        _ => Guid.Empty
                    };
                    if (pid != Guid.Empty)
                        return new EntityCollection([new Entity("privilege", pid) { ["privilegeid"] = pid }]);
                }
                if (qe.EntityName == "role")
                    return new EntityCollection();
            }
            return new EntityCollection();
        };

        var admin = new ManageAdminTool(new SingleResolver(fake.Client));
        var res = await admin.InvokeAsync(
            resource: "role",
            action: "update",
            target: roleId.ToString("D"),
            payload: new JsonObject
            {
                ["privileges"] = new JsonArray(
                    new JsonObject { ["entity"] = "businessunit", ["right"] = "Read", ["depth"] = "BusinessUnit" },
                    new JsonObject { ["entity"] = "account", ["right"] = "Read", ["depth"] = "Parent:ChildBU" },
                    new JsonObject { ["entity"] = "account", ["right"] = "Write", ["depth"] = "Organization" },
                    new JsonObject { ["entity"] = "contact", ["right"] = "Read", ["depth"] = "User" })
            });

        Assert.IsFalse(res.IsError == true, Text(res));
        Assert.IsNotNull(capturedReplace);
        var byId = capturedReplace.Privileges.ToDictionary(p => p.PrivilegeId, p => p.Depth);
        Assert.AreEqual(PrivilegeDepth.Local, byId[privReadBuId]);
        Assert.AreEqual(PrivilegeDepth.Deep, byId[privReadAccountId]);
        Assert.AreEqual(PrivilegeDepth.Global, byId[privWriteAccountId]);
        Assert.AreEqual(PrivilegeDepth.Basic, byId[privReadContactId]);
    }

    [TestMethod]
    public async Task RoleBatchAssignUnassign_ValidationDeduplicationIdempotencyAndPartialFailure()
    {
        using var fake = new FakeSdkClient();
        var roleId = Guid.NewGuid();
        var user1 = Guid.NewGuid();
        var user2 = Guid.NewGuid(); // already has role
        var team1 = Guid.NewGuid();
        var roleQueryCount = 0;
        var associated = new List<(string Logical, Guid Id)>();
        var disassociated = new List<(string Logical, Guid Id)>();
        var assignedUsers = new HashSet<Guid> { user2 };
        var assignedTeams = new HashSet<Guid>();

        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            AssociateRequest ar => HandleAssoc(ar),
            DisassociateRequest dr => HandleDisassoc(dr),
            _ => new OrganizationResponse()
        };

        OrganizationResponse HandleAssoc(AssociateRequest ar)
        {
            associated.Add((ar.Target.LogicalName, ar.Target.Id));
            if (ar.Target.LogicalName == "systemuser") assignedUsers.Add(ar.Target.Id);
            else assignedTeams.Add(ar.Target.Id);
            return new AssociateResponse();
        }

        OrganizationResponse HandleDisassoc(DisassociateRequest dr)
        {
            disassociated.Add((dr.Target.LogicalName, dr.Target.Id));
            if (dr.Target.LogicalName == "systemuser") assignedUsers.Remove(dr.Target.Id);
            else assignedTeams.Remove(dr.Target.Id);
            return new DisassociateResponse();
        }
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression fe && fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "role")
                {
                    roleQueryCount++;
                    return new EntityCollection([new Entity("role", roleId)
                    {
                        ["roleid"] = roleId,
                        ["name"] = "Union Member",
                        ["ismanaged"] = false
                    }]);
                }
                if (qe.EntityName == "systemuser")
                {
                    var condVal = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()
                        ?? qe.Criteria.Filters.SelectMany(f => f.Conditions).FirstOrDefault()?.Values.FirstOrDefault();
                    if ((condVal is Guid g && g == user1) || string.Equals(condVal?.ToString(), "alice@contoso.com", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("systemuser", user1) { ["systemuserid"] = user1, ["fullname"] = "Alice", ["internalemailaddress"] = "alice@contoso.com" }]);
                    if (condVal is Guid g2 && g2 == user2)
                        return new EntityCollection([new Entity("systemuser", user2) { ["systemuserid"] = user2, ["fullname"] = "Bob" }]);
                    return new EntityCollection();
                }
                if (qe.EntityName == "team")
                {
                    var condVal = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault();
                    if ((condVal is Guid g && g == team1) || string.Equals(condVal?.ToString(), "Union Team", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("team", team1) { ["teamid"] = team1, ["name"] = "Union Team" }]);
                    return new EntityCollection();
                }
                if (qe.EntityName == "systemuserroles")
                    return new EntityCollection(assignedUsers.Select(id => new Entity("systemuserroles") { ["systemuserid"] = id, ["roleid"] = roleId }).ToList());
                if (qe.EntityName == "teamroles")
                    return new EntityCollection(assignedTeams.Select(id => new Entity("teamroles") { ["teamid"] = id, ["roleid"] = roleId }).ToList());
            }
            return new EntityCollection();
        };

        var admin = new ManageAdminTool(new SingleResolver(fake.Client));

        // 1. Validation: singular + plural rejected
        var bothUsers = await admin.InvokeAsync(resource: "role", action: "assign", target: roleId.ToString("D"),
            payload: new JsonObject { ["user_id"] = user1.ToString("D"), ["user_ids"] = new JsonArray(user2.ToString("D")) });
        Assert.IsTrue(bothUsers.IsError == true);
        StringAssert.Contains(Text(bothUsers), "Cannot specify both 'user_id' and 'user_ids'");

        var bothTeams = await admin.InvokeAsync(resource: "role", action: "unassign", target: roleId.ToString("D"),
            payload: new JsonObject { ["team_id"] = team1.ToString("D"), ["team_ids"] = new JsonArray("Union Team") });
        Assert.IsTrue(bothTeams.IsError == true);
        StringAssert.Contains(Text(bothTeams), "Cannot specify both 'team_id' and 'team_ids'");

        var badParallel = await admin.InvokeAsync(resource: "role", action: "assign", target: roleId.ToString("D"),
            payload: new JsonObject { ["user_ids"] = new JsonArray(user1.ToString("D")), ["max_parallelism"] = 99 });
        Assert.IsTrue(badParallel.IsError == true);

        // 2. Batch assign: duplicate string + email/GUID alias for user1, user2 already assigned (skipped), missing user (failed), team1 (succeeded)
        roleQueryCount = 0;
        var assignRes = await admin.InvokeAsync(resource: "role", action: "assign", target: roleId.ToString("D"),
            payload: new JsonObject
            {
                ["user_ids"] = new JsonArray(user1.ToString("D"), "alice@contoso.com", user2.ToString("D"), user2.ToString("D"), "missing@contoso.com"),
                ["team_ids"] = new JsonArray("Union Team", "union team")
            });
        Assert.IsFalse(assignRes.IsError == true, Text(assignRes));
        Assert.AreEqual(1, roleQueryCount, "Role should be resolved once per batch.");
        var data = JsonDocument.Parse(assignRes.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual(roleId.ToString("D"), data.GetProperty("roleId").GetString());
        Assert.AreEqual("Union Member", data.GetProperty("roleName").GetString());
        Assert.AreEqual(4, data.GetProperty("total").GetInt32());
        Assert.AreEqual(2, data.GetProperty("succeeded").GetInt32());
        Assert.AreEqual(1, data.GetProperty("skipped").GetInt32());
        Assert.AreEqual(1, data.GetProperty("failed").GetInt32());
        Assert.AreEqual(2, associated.Count);

        // 3. Batch unassign: team1 not yet assigned after clearing -> skipped; user1 -> succeeded
        assignedTeams.Clear();
        var unassignRes = await admin.InvokeAsync(resource: "role", action: "unassign", target: roleId.ToString("D"),
            payload: new JsonObject
            {
                ["user_ids"] = new JsonArray(user1.ToString("D")),
                ["team_ids"] = new JsonArray(team1.ToString("D"))
            });
        Assert.IsFalse(unassignRes.IsError == true, Text(unassignRes));
        var uData = JsonDocument.Parse(unassignRes.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual(1, uData.GetProperty("succeeded").GetInt32());
        Assert.AreEqual(1, uData.GetProperty("skipped").GetInt32());
        Assert.AreEqual(0, uData.GetProperty("failed").GetInt32());
        Assert.AreEqual(1, disassociated.Count);

        // 4. continue_on_error = false stops on first failure
        var stopRes = await admin.InvokeAsync(resource: "role", action: "assign", target: roleId.ToString("D"),
            payload: new JsonObject
            {
                ["user_ids"] = new JsonArray("missing@contoso.com", user1.ToString("D")),
                ["continue_on_error"] = false
            });
        var sData = JsonDocument.Parse(stopRes.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual(1, sData.GetProperty("total").GetInt32());
        Assert.AreEqual(1, sData.GetProperty("failed").GetInt32());
        Assert.AreEqual(0, sData.GetProperty("succeeded").GetInt32());
    }

    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    [TestMethod]
    public async Task RoleUpdateAndDetail_ResolvesSystemUserAndPrivilegeObjectTypeCodes()
    {
        Assert.AreEqual("User", ManageRoleTool.GetPrivilegeEntityName("systemuser"));
        Assert.AreEqual("Note", ManageRoleTool.GetPrivilegeEntityName("annotation"));
        Assert.AreEqual("Query", ManageRoleTool.GetPrivilegeEntityName("savedquery"));
        Assert.AreEqual("Activity", ManageRoleTool.GetPrivilegeEntityName("activitypointer"));

        using var fake = new FakeSdkClient();
        var roleId = Guid.NewGuid();
        var buId = Guid.NewGuid();
        var privReadUserId = Guid.NewGuid();
        var privReadCustomAliasId = Guid.NewGuid();
        ReplacePrivilegesRoleRequest? capturedReplace = null;

        fake.OnExecute = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results =
                {
                    ["EntityMetadata"] = new[]
                    {
                        new EntityMetadata { LogicalName = "systemuser", SchemaName = "SystemUser", DisplayName = new Label("User", 1033) },
                        new EntityMetadata { LogicalName = "exotic_table", SchemaName = "Exotic_Table", DisplayName = new Label("Exotic", 1033) }
                    }
                }
            },
            ReplacePrivilegesRoleRequest r => HandleReplace(r),
            _ => new OrganizationResponse()
        };
        OrganizationResponse HandleReplace(ReplacePrivilegesRoleRequest r) { capturedReplace = r; return new ReplacePrivilegesRoleResponse(); }

        var rolePrivRow = new Entity("roleprivileges")
        {
            ["privilegedepthmask"] = 8,
            ["priv.name"] = new AliasedValue("privilege", "name", "prvReadUser"),
            ["priv.privilegeid"] = new AliasedValue("privilege", "privilegeid", privReadUserId)
        };
        var exoticPrivRow = new Entity("roleprivileges")
        {
            ["privilegedepthmask"] = 4,
            ["priv.name"] = new AliasedValue("privilege", "name", "prvReadLegacyExotic"),
            ["priv.privilegeid"] = new AliasedValue("privilege", "privilegeid", privReadCustomAliasId)
        };

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression fe)
            {
                if (fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (fe.Query.Contains("roleprivileges", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([rolePrivRow, exoticPrivRow]);
            }
            if (q is QueryExpression qe)
            {
                if (qe.EntityName == "role")
                    return new EntityCollection([new Entity("role", roleId)
                    {
                        ["roleid"] = roleId,
                        ["name"] = "Union Member",
                        ["businessunitid"] = new EntityReference("businessunit", buId),
                        ["ismanaged"] = false
                    }]);
                if (qe.EntityName == "privilege")
                {
                    var name = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "name")?.Values.FirstOrDefault()?.ToString();
                    if (string.Equals(name, "prvReadUser", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("privilege", privReadUserId) { ["privilegeid"] = privReadUserId, ["name"] = "prvReadUser" }]);
                    var otcLink = qe.LinkEntities.FirstOrDefault(l => l.LinkToEntityName == "privilegeobjecttypecodes");
                    var otc = otcLink?.LinkCriteria.Conditions.FirstOrDefault(c => c.AttributeName == "objecttypecode")?.Values.FirstOrDefault()?.ToString();
                    if (string.Equals(otc, "exotic_table", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("privilege", privReadCustomAliasId) { ["privilegeid"] = privReadCustomAliasId, ["name"] = "prvReadLegacyExotic" }]);
                }
                if (qe.EntityName == "privilegeobjecttypecodes")
                {
                    var otc = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "objecttypecode")?.Values.FirstOrDefault()?.ToString();
                    if (string.Equals(otc, "exotic_table", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("privilegeobjecttypecodes") { ["privilegeid"] = new EntityReference("privilege", privReadCustomAliasId) }]);
                }
            }
            return new EntityCollection();
        };

        var admin = new ManageAdminTool(new SingleResolver(fake.Client));

        // 1. detail with entity_name="user" resolves to systemuser and finds prvReadUser
        var detailUser = await admin.InvokeAsync(resource: "role", action: "detail", target: roleId.ToString("D"), entity_name: "user");
        Assert.IsFalse(detailUser.IsError == true, Text(detailUser));
        StringAssert.Contains(Text(detailUser), "1 privilege");
        StringAssert.Contains(detailUser.StructuredContent!.Value.GetRawText(), "Organization");

        // 2. detail with entity_name="exotic_table" finds prvReadLegacyExotic via privilegeobjecttypecodes
        var detailExotic = await admin.InvokeAsync(resource: "role", action: "detail", target: roleId.ToString("D"), entity_name: "exotic_table");
        Assert.IsFalse(detailExotic.IsError == true, Text(detailExotic));
        StringAssert.Contains(Text(detailExotic), "1 privilege");

        // 3. update systemuser Read to BusinessUnit -> updates existing prvReadUser to Local (no duplicate!)
        var updateRes = await admin.InvokeAsync(resource: "role", action: "update", target: roleId.ToString("D"),
            payload: new JsonObject
            {
                ["privileges"] = new JsonArray(
                    new JsonObject { ["entity"] = "systemuser", ["right"] = "Read", ["depth"] = "BusinessUnit" },
                    new JsonObject { ["entity"] = "exotic_table", ["right"] = "Read", ["depth"] = "Organization" })
            });
        Assert.IsFalse(updateRes.IsError == true, Text(updateRes));
        Assert.IsNotNull(capturedReplace);
        Assert.AreEqual(2, capturedReplace.Privileges.Length);
        var byId = capturedReplace.Privileges.ToDictionary(p => p.PrivilegeId, p => p.Depth);
        Assert.AreEqual(PrivilegeDepth.Local, byId[privReadUserId]);
        Assert.AreEqual(PrivilegeDepth.Global, byId[privReadCustomAliasId]);
    }

    private sealed class SingleResolver(IOrganizationServiceAsync2 service) : IMcpConnectionResolver
    {
        private readonly ConnectionBundle _bundle = new(
            "1", null!, false, null!, service, service, new StubConnInfo(), null!, null!, null);
        public string StartupEnvId => "1";
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken = default) => Task.FromResult(_bundle);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
        private sealed class StubConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://test.crm.dynamics.com");
            public string ConnectedOrgFriendlyName => "Test";
            public string ConnectedOrgUniqueName => "test";
            public Version ConnectedOrgVersion => new(9, 2);
            public Guid TenantId => Guid.Empty;
            public string EnvironmentId => "test";
        }
    }
}
