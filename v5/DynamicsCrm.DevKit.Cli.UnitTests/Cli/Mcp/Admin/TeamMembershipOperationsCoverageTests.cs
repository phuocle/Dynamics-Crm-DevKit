#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
[DoNotParallelize]
public sealed class TeamMembershipOperationsCoverageTests
{
    private static string Text(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static ConnectionBundle Bundle(FakeSdkClient fake, bool dryRun = false) =>
        new("DEV", fake.Client, dryRun, null, fake.Client, fake.Client, null!, null!, null!, bypassElicitation: false);

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Confirm(bool accepted) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = accepted ? "accept" : "decline",
            Content = accepted
                ? new Dictionary<string, JsonElement>
                {
                    ["confirmRemoveTeamMembers"] = JsonDocument.Parse("true").RootElement.Clone()
                }
                : null
        });

    [TestMethod]
    public async Task RemoveMembers_ValidatesActionTeamAndMemberIds()
    {
        using var fake = new FakeSdkClient();
        var conn = Bundle(fake);

        var badAction = await TeamMembershipOperations.RunAsync(conn, "delete", null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(badAction.IsError == true);
        StringAssert.Contains(Text(badAction), "Invalid action 'delete'");

        var missingTeam = await TeamMembershipOperations.RunAsync(conn, "remove_members", null,
            McpPayload.From(new JsonObject { ["user_id"] = Guid.NewGuid().ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(missingTeam.IsError == true);
        StringAssert.Contains(Text(missingTeam), "target (or payload.team_id) must be a non-empty Team GUID");

        var badUser = await TeamMembershipOperations.RunAsync(conn, "remove_members", Guid.NewGuid().ToString("D"),
            McpPayload.From(new JsonObject { ["user_id"] = "not-a-user-guid" }), null, CancellationToken.None);
        Assert.IsTrue(badUser.IsError == true);
        StringAssert.Contains(Text(badUser), "payload.user_id must be a non-empty User GUID");

        var badUserList = await TeamMembershipOperations.RunAsync(conn, "remove_members", Guid.NewGuid().ToString("D"),
            McpPayload.From(new JsonObject { ["user_ids"] = new JsonArray(Guid.NewGuid().ToString("D"), "bad-guid") }), null, CancellationToken.None);
        Assert.IsTrue(badUserList.IsError == true);
        StringAssert.Contains(Text(badUserList), "payload.user_ids contains an invalid GUID");

        var noUsers = await TeamMembershipOperations.RunAsync(conn, "remove_members", Guid.NewGuid().ToString("D"),
            McpPayload.From(new JsonObject()), null, CancellationToken.None);
        Assert.IsTrue(noUsers.IsError == true);
        StringAssert.Contains(Text(noUsers), "Provide payload.user_id or a non-empty payload.user_ids array");

        fake.OnRetrieve = (_, _, _) => null!;
        var noTeamRow = await TeamMembershipOperations.RunAsync(conn, "remove_members", Guid.NewGuid().ToString("D"),
            McpPayload.From(new JsonObject { ["user_id"] = Guid.NewGuid().ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(noTeamRow.IsError == true);
        StringAssert.Contains(Text(noTeamRow), "was not found");
    }

    [TestMethod]
    public async Task RemoveMembers_BlocksProtectedTeamsAndDeduplicatesDryRunUsers()
    {
        using var fake = new FakeSdkClient();
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => new Entity("team", id) { ["name"] = "Sales", ["teamtype"] = new OptionSetValue(0) };

        var defaultFake = new FakeSdkClient();
        defaultFake.OnRetrieve = (_, id, _) => new Entity("team", id) { ["name"] = "Default Sales", ["isdefault"] = true };
        var defaultTeam = await TeamMembershipOperations.RunAsync(Bundle(defaultFake), "remove_members", teamId.ToString("D"),
            McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(defaultTeam.IsError == true);
        StringAssert.Contains(Text(defaultTeam), "default Business Unit team");
        defaultFake.Dispose();

        var accessFake = new FakeSdkClient();
        accessFake.OnRetrieve = (_, id, _) => new Entity("team", id) { ["name"] = "Record Team", ["teamtype"] = new OptionSetValue(1) };
        var accessTeam = await TeamMembershipOperations.RunAsync(Bundle(accessFake), "remove_members", teamId.ToString("D"),
            McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") }), null, CancellationToken.None);
        Assert.IsTrue(accessTeam.IsError == true);
        StringAssert.Contains(Text(accessTeam), "is an Access Team");
        accessFake.Dispose();

        var preview = await TeamMembershipOperations.RunAsync(Bundle(fake, dryRun: true), "remove_members", teamId.ToString("D"),
            McpPayload.From(new JsonObject
            {
                ["user_ids"] = new JsonArray(userId.ToString("D"), userId.ToString("D"))
            }), null, CancellationToken.None);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        Assert.AreEqual(1, preview.StructuredContent!.Value.GetProperty("memberCount").GetInt32());
        Assert.AreEqual("not_executed", preview.StructuredContent.Value.GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task RemoveMembers_DeclineBlocksAndAcceptedRequestRemovesMembers()
    {
        using var fake = new FakeSdkClient();
        var teamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        RemoveMembersTeamRequest? captured = null;
        fake.OnRetrieve = (_, id, _) => new Entity("team", id) { ["name"] = "Sales", ["teamtype"] = new OptionSetValue(0) };
        fake.OnExecute = request =>
        {
            if (request is RemoveMembersTeamRequest remove)
            {
                captured = remove;
                return new RemoveMembersTeamResponse();
            }
            throw new InvalidOperationException(request.RequestName);
        };
        var payload = McpPayload.From(new JsonObject { ["user_id"] = userId.ToString("D") });

        var declined = await TeamMembershipOperations.RunAsync(Bundle(fake), "remove_members", teamId.ToString("D"), payload,
            Confirm(accepted: false), CancellationToken.None);
        Assert.IsFalse(declined.IsError == true, Text(declined));
        StringAssert.Contains(declined.StructuredContent!.Value.GetRawText(), "confirmation_declined");
        Assert.IsNull(captured);

        var removed = await TeamMembershipOperations.RunAsync(Bundle(fake), "remove_members", teamId.ToString("D"), payload,
            Confirm(accepted: true), CancellationToken.None);
        Assert.IsFalse(removed.IsError == true, Text(removed));
        Assert.AreEqual("removed", removed.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsNotNull(captured);
        Assert.AreEqual(teamId, captured.TeamId);
        CollectionAssert.AreEqual(new[] { userId }, captured.MemberIds);
    }
}
