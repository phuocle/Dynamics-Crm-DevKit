#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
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
