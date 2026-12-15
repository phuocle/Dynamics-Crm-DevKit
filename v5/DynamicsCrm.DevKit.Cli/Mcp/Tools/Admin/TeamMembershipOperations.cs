#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class TeamMembershipOperations
    {
        private const int AccessTeamType = 1;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "remove_members" : action.Trim().ToLowerInvariant();
                if (effectiveAction != "remove_members")
                    return McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='team').",
                        "Valid action: 'remove_members'.");

                var rawTeamId = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("team_id").Trim();
                if (!Guid.TryParse(rawTeamId, out var teamId) || teamId == Guid.Empty)
                    return McpToolResults.Error("target (or payload.team_id) must be a non-empty Team GUID.");

                var userIds = new List<Guid>();
                var seen = new HashSet<Guid>();
                var singleUser = payload.GetString("user_id").Trim();
                if (!string.IsNullOrWhiteSpace(singleUser))
                {
                    if (!Guid.TryParse(singleUser, out var parsed) || parsed == Guid.Empty)
                        return McpToolResults.Error("payload.user_id must be a non-empty User GUID.");
                    if (seen.Add(parsed))
                        userIds.Add(parsed);
                }
                var multiUsers = payload.GetStringArray("user_ids");
                if (multiUsers != null)
                {
                    foreach (var raw in multiUsers)
                    {
                        if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw.Trim(), out var parsed) || parsed == Guid.Empty)
                            return McpToolResults.Error($"payload.user_ids contains an invalid GUID '{raw}'.");
                        if (seen.Add(parsed))
                            userIds.Add(parsed);
                    }
                }
                if (userIds.Count == 0)
                    return McpToolResults.Error("Provide payload.user_id or a non-empty payload.user_ids array of User GUIDs.");

                cancellationToken.ThrowIfCancellationRequested();

                Entity? team;
                try
                {
                    team = conn.OrgService.Retrieve("team", teamId, new ColumnSet("name", "teamtype", "isdefault"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    team = null;
                }
                if (team == null)
                    return McpToolResults.Error($"Team '{teamId:D}' was not found.");

                var teamName = team.GetAttributeValue<string>("name") ?? teamId.ToString("D");
                if (team.GetAttributeValue<bool?>("isdefault") == true)
                    return McpToolResults.Error(
                        $"Team '{teamName}' ({teamId:D}) is a default Business Unit team. Members cannot be removed manually from a default team.",
                        "Change the user's Business Unit instead of removing them from the default team.");

                var teamType = team.GetAttributeValue<OptionSetValue>("teamtype")?.Value ?? 0;
                if (teamType == AccessTeamType)
                    return McpToolResults.Error(
                        $"Team '{teamName}' ({teamId:D}) is an Access Team (teamtype=1). Use manage_data(resource='record', action='remove_from_access_team') for record-scoped access teams.",
                        "RemoveMembersTeamRequest applies to Owner / AAD teams rather than auto-created record Access Teams.");

                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;
                var memberIdStrings = userIds.Select(id => id.ToString("D")).ToArray();

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would remove {userIds.Count} member(s) from team '{teamName}' ({teamId:D}) in '{envName}'.",
                        new
                        {
                            action = "remove_members",
                            status = "not_executed",
                            dryRun = true,
                            teamId = teamId.ToString("D"),
                            teamName,
                            memberIds = memberIdStrings,
                            memberCount = userIds.Count
                        });
                }

                var previewUsers = memberIdStrings.Length <= 5
                    ? string.Join(", ", memberIdStrings)
                    : $"{string.Join(", ", memberIdStrings.Take(5))} (+{memberIdStrings.Length - 5} more)";
                var confirmMessage =
                    $"Remove {userIds.Count} user(s) from team \"{teamName}\" in {envName}?\n" +
                    $"• Users: {previewUsers}\n" +
                    "They will lose roles and record access inherited from this team.";
                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmRemoveTeamMembers",
                    "Yes, remove members",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Removing {userIds.Count} member(s) from team '{teamName}'",
                        new
                        {
                            action = "remove_members",
                            teamId = teamId.ToString("D"),
                            teamName,
                            memberIds = memberIdStrings
                        });

                cancellationToken.ThrowIfCancellationRequested();
                var reporter = McpProgressContext.Current;
                await McpDeletePipeline.ReportStageAsync(reporter, 30, $"Removing {userIds.Count} member(s) from team '{teamName}'...", cancellationToken).ConfigureAwait(false);

                using (reporter.StartHeartbeat($"Executing RemoveMembersTeam on '{teamName}'...", 70, 100))
                {
                    DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new RemoveMembersTeamRequest
                    {
                        TeamId = teamId,
                        MemberIds = userIds.ToArray()
                    });
                }

                await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Removed {userIds.Count} member(s) from team '{teamName}'.", cancellationToken).ConfigureAwait(false);

                return McpToolResults.Success(
                    $"Removed {userIds.Count} member(s) from team '{teamName}' ({teamId:D}).",
                    new
                    {
                        action = "remove_members",
                        status = "removed",
                        teamId = teamId.ToString("D"),
                        teamName,
                        memberIds = memberIdStrings,
                        memberCount = userIds.Count
                    });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }
    }
}
