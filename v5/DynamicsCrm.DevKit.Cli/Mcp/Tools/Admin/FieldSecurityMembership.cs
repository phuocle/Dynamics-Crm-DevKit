#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class FieldSecurityMembership
    {
        internal static CallToolResult Set(ConnectionBundle connection, Guid profileId, string principalType,
            Guid principalId, bool assign, bool dryRun, CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            var action = assign ? "assign" : "unassign";
            var relationship = new Relationship(principalType == "systemuser" ? "systemuserprofiles_association" : "teamprofiles_association");
            var nameColumn = principalType == "systemuser" ? "fullname" : "name";
            var profileName = "";
            var principalName = "";
            bool? previous = null;
            object Details(string status, bool? current) => new
            {
                resource = "field_security", action, status, env = connection.EnvFolderName,
                profileId, profileName, principalType, principalId, principalName,
                previousAssigned = previous, requestedAssigned = assign, currentAssigned = current
            };
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var profile = orgService.Retrieve("fieldsecurityprofile", profileId, new ColumnSet("name", "ismanaged"));
                profileName = profile.GetAttributeValue<string>("name") ?? profileId.ToString("D");
                if (FieldSecurityMutation.IsProtected(profile))
                    return McpToolResults.Error("The Field Security Profile is managed or protected.", details: Details("blocked_protected", null));
                var principal = orgService.Retrieve(principalType, principalId, new ColumnSet(nameColumn));
                principalName = principal.GetAttributeValue<string>(nameColumn) ?? principalId.ToString("D");
                previous = IsAssigned(orgService, profileId, principalType, principalId);
                if (previous == assign)
                    return McpToolResults.Success("The direct profile assignment already matches the request.", Details("no_changes", previous));
                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would {action} '{principalName}' {(assign ? "to" : "from")} profile '{profileName}'.",
                        Details("not_executed", previous));
                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate) return gate;
                cancellationToken.ThrowIfCancellationRequested();
                var related = new EntityReferenceCollection { principal.ToEntityReference() };
                if (assign)
                    DataverseMutationExecutor.Associate(connection.Context, orgService, "fieldsecurityprofile", profileId, relationship, related);
                else
                    DataverseMutationExecutor.Disassociate(connection.Context, orgService, "fieldsecurityprofile", profileId, relationship, related);
                try
                {
                    var current = IsAssigned(orgService, profileId, principalType, principalId);
                    if (current != assign)
                        return McpToolResults.Partial("Dataverse accepted the membership change but readback differed from the request.",
                            Details("updated_readback_mismatch", current));
                    return McpToolResults.Success("Updated and verified the direct profile assignment.", Details("updated", current));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial($"Dataverse accepted the membership change but readback failed: {ex.Message}",
                        Details("updated_readback_failed", null));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not {action} the profile membership: {ex.Message}");
            }
        }

        internal static CallToolResult SetBatch(ConnectionBundle connection, Guid profileId,
            string[]? rawUserIds, string[]? rawTeamIds, bool assign, bool dryRun, CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            var action = assign ? "assign" : "unassign";
            var effectiveDryRun = dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var profile = orgService.Retrieve("fieldsecurityprofile", profileId, new ColumnSet("name", "ismanaged"));
                var profileName = profile.GetAttributeValue<string>("name") ?? profileId.ToString("D");
                if (FieldSecurityMutation.IsProtected(profile))
                    return McpToolResults.Error("The Field Security Profile is managed or protected.",
                        details: new { resource = "field_security", action, status = "blocked_protected", profileId, profileName });

                if (!effectiveDryRun && RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                var inputs = new List<(string PrincipalType, string RawId)>();
                if (rawUserIds != null) inputs.AddRange(rawUserIds.Select(id => ("systemuser", id)));
                if (rawTeamIds != null) inputs.AddRange(rawTeamIds.Select(id => ("team", id)));
                if (inputs.Count == 0)
                    return McpToolResults.Error("Provide at least one GUID in payload.user_ids or payload.team_ids.");

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var results = new List<object>();
                var succeeded = 0;
                var noChanges = 0;
                var duplicates = 0;
                var failed = 0;

                foreach (var (principalType, rawId) in inputs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!Guid.TryParse(rawId?.Trim(), out var principalId) || principalId == Guid.Empty)
                    {
                        failed++;
                        results.Add(new { principalType, rawId, status = "error", error = "Invalid GUID." });
                        continue;
                    }
                    var key = $"{principalType}:{principalId:D}";
                    if (!seen.Add(key))
                    {
                        duplicates++;
                        results.Add(new { principalType, principalId, status = "duplicate" });
                        continue;
                    }

                    var nameColumn = principalType == "systemuser" ? "fullname" : "name";
                    var relationship = new Relationship(principalType == "systemuser" ? "systemuserprofiles_association" : "teamprofiles_association");
                    try
                    {
                        var principal = orgService.Retrieve(principalType, principalId, new ColumnSet(nameColumn));
                        var principalName = principal.GetAttributeValue<string>(nameColumn) ?? principalId.ToString("D");
                        var previous = IsAssigned(orgService, profileId, principalType, principalId);
                        if (previous == assign)
                        {
                            noChanges++;
                            results.Add(new { principalType, principalId, principalName, status = "no_changes" });
                            continue;
                        }
                        if (effectiveDryRun)
                        {
                            succeeded++;
                            results.Add(new { principalType, principalId, principalName, status = "not_executed" });
                            continue;
                        }
                        var related = new EntityReferenceCollection { principal.ToEntityReference() };
                        if (assign)
                            DataverseMutationExecutor.Associate(connection.Context, orgService, "fieldsecurityprofile", profileId, relationship, related);
                        else
                            DataverseMutationExecutor.Disassociate(connection.Context, orgService, "fieldsecurityprofile", profileId, relationship, related);
                        succeeded++;
                        results.Add(new { principalType, principalId, principalName, status = "updated" });
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed++;
                        results.Add(new { principalType, principalId, status = "error", error = ex.Message });
                    }
                }

                var payload = new
                {
                    resource = "field_security",
                    action,
                    mode = "batch",
                    env = connection.EnvFolderName,
                    profileId,
                    profileName,
                    total = inputs.Count,
                    succeeded,
                    noChanges,
                    duplicates,
                    failed,
                    results = results.ToArray()
                };
                var summary = $"Batch {action} on profile '{profileName}': {succeeded} {(effectiveDryRun ? "planned" : "updated")}, {noChanges} unchanged, {duplicates} duplicate(s), {failed} failed.";
                if (effectiveDryRun)
                    return McpToolResults.DryRun(summary, payload);
                if (failed > 0 && (succeeded > 0 || noChanges > 0))
                    return McpToolResults.Partial(summary, payload);
                if (failed > 0)
                    return McpToolResults.Error(summary, details: payload);
                return McpToolResults.Success(summary, payload);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not batch {action} profile memberships: {ex.Message}");
            }
        }

        private static bool IsAssigned(IOrganizationService orgService, Guid profileId, string principalType, Guid principalId)
        {
            var query = new QueryExpression(principalType) { ColumnSet = new ColumnSet(false), TopCount = 1 };
            var primaryId = principalType + "id";
            query.Criteria.AddCondition(primaryId, ConditionOperator.Equal, principalId);
            var link = query.AddLink(principalType == "systemuser" ? "systemuserprofiles" : "teamprofiles", primaryId, primaryId);
            link.LinkCriteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, profileId);
            return orgService.RetrieveMultiple(query).Entities.Count > 0;
        }
    }
}
