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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

/// <summary>
/// DEVKIT-TEAM-001 tests: list, detail, list_members, create (Owner &amp; Entra group),
/// update (immutability of team_type / aad_object_id / membership_type), delete guards,
/// and add_members (dedup, already-member skip, Entra team block).
/// </summary>
[TestClass]
public sealed class TeamMembershipOperationsCoverageTests_Step2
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

    [TestMethod]
    public async Task List_Detail_And_ListMembers_PaginatesAndIncludesDisabledUsers()
    {
        using var fake = new FakeSdkClient();
        var t1 = Guid.NewGuid();
        var u1 = Guid.NewGuid();
        var u2 = Guid.NewGuid();
        var buId = Guid.NewGuid();

        fake.OnRetrieve = (_, id, _) => new Entity("team", id)
        {
            ["name"] = "Sales Team",
            ["teamtype"] = new OptionSetValue(0),
            ["isdefault"] = false,
            ["businessunitid"] = new EntityReference("businessunit", buId) { Name = "Root BU" }
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "team")
                return new EntityCollection([new Entity("team", t1) { ["name"] = "Sales Team", ["teamtype"] = new OptionSetValue(0), ["isdefault"] = false }]);
            if (qe.EntityName == "systemuser")
            {
                if (qe.PageInfo.PageNumber == 1)
                    return new EntityCollection([new Entity("systemuser", u1) { ["fullname"] = "Alice", ["isdisabled"] = false }]) { MoreRecords = true, PagingCookie = "<c/>" };
                return new EntityCollection([new Entity("systemuser", u2) { ["fullname"] = "Bob (Disabled)", ["isdisabled"] = true }]) { MoreRecords = false };
            }
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        var list = await TeamMembershipOperations.RunAsync(bundle, "list", null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(list.IsError == true, Text(list));
        Assert.AreEqual(1, Struct(list).GetProperty("totalCount").GetInt32());

        var detail = await TeamMembershipOperations.RunAsync(bundle, "detail", t1.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detail.IsError == true, Text(detail));
        Assert.AreEqual("Sales Team", Struct(detail).GetProperty("team").GetProperty("name").GetString());

        var members = await TeamMembershipOperations.RunAsync(bundle, "list_members", t1.ToString("D"), McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(members.IsError == true, Text(members));
        var mJson = Struct(members);
        Assert.AreEqual(2, mJson.GetProperty("totalCount").GetInt32());
        Assert.IsTrue(mJson.GetProperty("members")[1].GetProperty("isDisabled").GetBoolean());
    }

    [TestMethod]
    public async Task Create_Update_Delete_EnforcesEntraRulesImmutabilityAndDefaultProtection()
    {
        using var fake = new FakeSdkClient();
        var buId = Guid.NewGuid();
        var aadId = Guid.NewGuid();
        var defaultTeamId = Guid.NewGuid();
        var ownerTeamId = Guid.NewGuid();
        var created = new List<Entity>();
        var updated = new List<Entity>();
        var deleted = new List<Guid>();

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieve = (_, id, _) => id == defaultTeamId
            ? new Entity("team", id) { ["name"] = "Default BU", ["teamtype"] = new OptionSetValue(0), ["isdefault"] = true }
            : new Entity("team", id) { ["name"] = "Ops Team", ["teamtype"] = new OptionSetValue(0), ["isdefault"] = false };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression || (q is QueryExpression qe && qe.EntityName == "role"))
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            return new EntityCollection();
        };
        fake.OnCreate = e => { created.Add(e); return Guid.NewGuid(); };
        fake.OnUpdate = e => updated.Add(e);
        fake.OnDelete = (_, id) => deleted.Add(id);

        var bundle = MakeBundle(fake);

        // Entra team without aad_object_id rejected
        var missingAad = await TeamMembershipOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject { ["name"] = "Sec Group", ["business_unit_id"] = buId.ToString("D"), ["team_type"] = "aad_security_group" }),
            null, CancellationToken.None);
        Assert.IsTrue(missingAad.IsError == true);
        StringAssert.Contains(Text(missingAad), "aad_object_id");

        // Valid Entra team creation
        var createAad = await TeamMembershipOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["name"] = "Sec Group",
                ["business_unit_id"] = buId.ToString("D"),
                ["team_type"] = "aad_security_group",
                ["aad_object_id"] = aadId.ToString("D"),
                ["membership_type"] = "members"
            }), null, CancellationToken.None);
        Assert.IsFalse(createAad.IsError == true, Text(createAad));
        Assert.AreEqual(aadId, created.Single()["azureactivedirectoryobjectid"]);

        // Immutable team_type and aad_object_id blocked on update
        var badType = await TeamMembershipOperations.RunAsync(bundle, "update", ownerTeamId.ToString("D"),
            McpPayload.From(new JsonObject { ["team_type"] = "access" }), null, CancellationToken.None);
        Assert.IsTrue(badType.IsError == true);
        var badAad = await TeamMembershipOperations.RunAsync(bundle, "update", ownerTeamId.ToString("D"),
            McpPayload.From(new JsonObject { ["aad_object_id"] = Guid.NewGuid().ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(badAad.IsError == true);

        // Default team protected from update & delete
        Assert.IsTrue((await TeamMembershipOperations.RunAsync(bundle, "update", defaultTeamId.ToString("D"),
            McpPayload.From(new JsonObject { ["name"] = "Hack" }), null, CancellationToken.None)).IsError == true);
        Assert.IsTrue((await TeamMembershipOperations.RunAsync(bundle, "delete", defaultTeamId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None)).IsError == true);

        // Valid update & delete on owner team
        var okUpdate = await TeamMembershipOperations.RunAsync(bundle, "update", ownerTeamId.ToString("D"),
            McpPayload.From(new JsonObject { ["description"] = "New desc" }), null, CancellationToken.None);
        Assert.IsFalse(okUpdate.IsError == true, Text(okUpdate));
        Assert.AreEqual(1, updated.Count);

        var okDelete = await TeamMembershipOperations.RunAsync(bundle, "delete", ownerTeamId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(okDelete.IsError == true, Text(okDelete));
        Assert.AreEqual(ownerTeamId, deleted.Single());
    }

    [TestMethod]
    public async Task AddMembers_DeduplicatesSkipsExistingAndBlocksEntraTeams()
    {
        using var fake = new FakeSdkClient();
        var t1 = Guid.NewGuid();
        var entraTeam = Guid.NewGuid();
        var u1 = Guid.NewGuid();
        var u2 = Guid.NewGuid();
        AddMembersTeamRequest? sent = null;

        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is AddMembersTeamRequest add) { sent = add; return new AddMembersTeamResponse(); }
            return new OrganizationResponse();
        };
        fake.OnRetrieve = (_, id, _) => id == entraTeam
            ? new Entity("team", id) { ["name"] = "Entra Team", ["teamtype"] = new OptionSetValue(2), ["isdefault"] = false }
            : new Entity("team", id) { ["name"] = "Owner Team", ["teamtype"] = new OptionSetValue(0), ["isdefault"] = false };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            var qe = (QueryExpression)q;
            if (qe.EntityName == "role")
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (qe.EntityName == "teammembership")
                return new EntityCollection([new Entity("teammembership", Guid.NewGuid()) { ["systemuserid"] = u2 }]);
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);

        // Entra group team rejects manual add_members
        var entraErr = await TeamMembershipOperations.RunAsync(bundle, "add_members", entraTeam.ToString("D"),
            McpPayload.From(new JsonObject { ["user_id"] = u1.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(entraErr.IsError == true);
        StringAssert.Contains(Text(entraErr), "Entra");

        // T1 with [U1, U1, U2] where U2 is already a member -> adds only U1 once
        var res = await TeamMembershipOperations.RunAsync(bundle, "add_members", t1.ToString("D"),
            McpPayload.From(new JsonObject { ["user_ids"] = new JsonArray(u1.ToString("D"), u1.ToString("D"), u2.ToString("D")) }),
            null, CancellationToken.None);
        Assert.IsFalse(res.IsError == true, Text(res));
        Assert.IsNotNull(sent);
        CollectionAssert.AreEqual(new[] { u1 }, sent.MemberIds);
        var json = Struct(res);
        Assert.AreEqual(1, json.GetProperty("addedCount").GetInt32());
        Assert.AreEqual(1, json.GetProperty("alreadyMemberIds").GetArrayLength());
        Assert.AreEqual(1, json.GetProperty("duplicateInputCount").GetInt32());
    }
}
