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
    internal static class FieldSecurityInspection
    {
        internal static CallToolResult Read(ConnectionBundle connection, string action, Guid profileId,
            CancellationToken cancellationToken)
        {
            try
            {
                var profilesQuery = new QueryExpression("fieldsecurityprofile")
                {
                    ColumnSet = new ColumnSet("name", "description", "ismanaged")
                };
                profilesQuery.AddOrder("fieldsecurityprofileid", OrderType.Ascending);
                if (action == "detail")
                    profilesQuery.Criteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, profileId);
                var profiles = ReadPages(connection.OrgService, profilesQuery, cancellationToken);
                if (action == "list")
                    return McpToolResults.Success($"Read {profiles.Count} Field Security Profile(s).", new
                    {
                        resource = "field_security", action, env = connection.EnvFolderName,
                        profiles = profiles.Select(Profile).ToArray(), totalCount = profiles.Count
                    });
                var profile = profiles.SingleOrDefault();
                if (profile == null)
                    return McpToolResults.Error($"Field Security Profile '{profileId:D}' was not found.");

                var permissionsQuery = new QueryExpression("fieldpermission")
                {
                    ColumnSet = new ColumnSet("entityname", "attributelogicalname", "canread", "cancreate", "canupdate", "canreadunmasked")
                };
                permissionsQuery.Criteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, profileId);
                permissionsQuery.AddOrder("fieldpermissionid", OrderType.Ascending);
                var permissions = ReadPages(connection.OrgService, permissionsQuery, cancellationToken)
                    .Select(row => new
                    {
                        id = row.Id, entityName = row.GetAttributeValue<string>("entityname"),
                        attributeLogicalName = row.GetAttributeValue<string>("attributelogicalname"),
                        canRead = Permission(row, "canread"), canCreate = Permission(row, "cancreate"),
                        canUpdate = Permission(row, "canupdate"),
                        canReadUnmasked = ReadUnmaskedPermission(row)
                    }).ToArray();
                var users = Members(connection.OrgService, "systemuser", "systemuserprofiles", "systemuserid", "fullname",
                    profileId, cancellationToken);
                var teams = Members(connection.OrgService, "team", "teamprofiles", "teamid", "name",
                    profileId, cancellationToken);
                const int inlineSectionLimit = 50;
                const int offloadTotalLimit = 150;
                var totalDetailItems = permissions.Length + users.Length + teams.Length;
                string? filePath = null;
                bool? truncated = null;
                var inlinePermissions = permissions;
                var inlineUsers = users;
                var inlineTeams = teams;
                if (totalDetailItems > offloadTotalLimit)
                {
                    var fullJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        resource = "field_security", action, env = connection.EnvFolderName, profile = Profile(profile),
                        permissions, permissionCount = permissions.Length, users, userCount = users.Length, teams, teamCount = teams.Length
                    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(null, connection.EnvFolderName, "field_security");
                    filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, profileId, "detail.json", fullJson);
                    truncated = true;
                    inlinePermissions = permissions.Take(inlineSectionLimit).ToArray();
                    inlineUsers = users.Take(inlineSectionLimit).ToArray();
                    inlineTeams = teams.Take(inlineSectionLimit).ToArray();
                }

                var summary = $"Read profile '{profile.GetAttributeValue<string>("name")}' with {permissions.Length} column permission(s), {users.Length} directly assigned user(s), and {teams.Length} team(s)" +
                    (filePath != null ? $" (full detail written to '{filePath}', showing first {inlineSectionLimit} per section)." : ".");
                return McpToolResults.Success(summary,
                    new
                    {
                        resource = "field_security", action, env = connection.EnvFolderName, profile = Profile(profile),
                        permissions = inlinePermissions, permissionCount = permissions.Length,
                        users = inlineUsers, userCount = users.Length,
                        teams = inlineTeams, teamCount = teams.Length,
                        filePath, truncated
                    },
                    filePath != null ? McpFileOffloadHint.InspectFile(filePath) : null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not inspect Field Security Profiles: {ex.Message}");
            }
        }

        private static object Profile(Entity row) => new
        {
            id = row.Id, name = row.GetAttributeValue<string>("name"),
            description = row.GetAttributeValue<string>("description"), isManaged = row.GetAttributeValue<bool?>("ismanaged")
        };

        private static object Permission(Entity row, string column)
        {
            var code = row.GetAttributeValue<OptionSetValue>(column)?.Value;
            return new { value = code, label = code switch { 0 => "Not Allowed", 4 => "Allowed", _ => "Unknown" } };
        }

        private static object ReadUnmaskedPermission(Entity row)
        {
            var code = row.GetAttributeValue<OptionSetValue>("canreadunmasked")?.Value;
            return new
            {
                value = code,
                label = code switch
                {
                    0 => "Not Allowed",
                    1 => "One Record",
                    3 => "All Records",
                    _ => "Unknown"
                }
            };
        }

        private static object[] Members(IOrganizationService orgService, string table, string intersect,
            string primaryId, string name, Guid profileId, CancellationToken cancellationToken)
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(name) };
            query.AddOrder(primaryId, OrderType.Ascending);
            var membership = query.AddLink(intersect, primaryId, primaryId);
            membership.LinkCriteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, profileId);
            return ReadPages(orgService, query, cancellationToken)
                .Select(row => (object)new { id = row.Id, name = row.GetAttributeValue<string>(name) }).ToArray();
        }

        private static List<Entity> ReadPages(IOrganizationService orgService, QueryExpression query,
            CancellationToken cancellationToken)
        {
            query.PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 };
            var rows = new List<Entity>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                rows.AddRange(page.Entities);
                if (!page.MoreRecords)
                    return rows;
                if (page.Entities.Count == 0)
                    throw new InvalidOperationException("Dataverse returned an empty page with more records. Inspection is incomplete.");
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }
    }
}
