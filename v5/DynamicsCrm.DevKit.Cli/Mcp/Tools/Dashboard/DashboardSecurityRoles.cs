#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard
{
    internal static class DashboardSecurityRoles
    {
        internal static CallToolResult BuildPersonalUnsupportedResult(string action) =>
            McpToolResults.Error(
                $"Dashboard security role action '{action}' is unsupported for personal dashboards (payload.scope='personal'). Personal dashboards (userform) use record sharing rather than security role assignments, and DevKit MCP does not substitute GrantAccess for security roles.",
                "Use payload.scope='system' for system dashboards. Personal dashboard sharing is separate from systemform security roles.",
                details: new
                {
                    action,
                    scope = "personal",
                    status = "unsupported",
                    reason = "personal_dashboard_uses_sharing"
                });

        internal static CallToolResult HandleGetRoles(
            IOrganizationService orgService,
            string? id,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty dashboard GUID) is required for dashboard get_roles.");

            var existing = ManageDashboardTool.RetrieveSystemDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Dashboard '{dashboardId:D}' not found.");

            var formType = existing.GetAttributeValue<OptionSetValue>("type")?.Value ?? ManageDashboardTool.StandardDashboardType;
            var existingName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            var existingKind = ManageDashboardTool.DetectDashboardKind(formType, existing.GetAttributeValue<string>("objecttypecode"), existing.GetAttributeValue<string>("formxml"));

            if (formType == ManageDashboardTool.PowerBiDashboardType)
                return BuildPowerBiRolesUnsupportedResult("get_roles", dashboardId, existingName);

            var roleRel = FindPublicRoleRelationship(orgService);
            if (roleRel == null)
                return BuildNoPublicRelationshipUnsupportedResult("get_roles", dashboardId, existingName, formType, existingKind);

            var roleIds = ReadAssignedRoleIds(orgService, roleRel, dashboardId, cancellationToken);
            var roleNames = ReadRoleNames(orgService, roleIds, cancellationToken);
            var roles = DescribeRoles(roleIds, roleNames);

            return McpToolResults.Success(
                $"Dashboard '{existingName}' ({dashboardId:D}) has {roles.Length} assigned security role(s).",
                new
                {
                    action = "get_roles",
                    scope = "system",
                    status = "success",
                    dashboardId,
                    name = existingName,
                    formType,
                    kind = existingKind,
                    relationship = roleRel.SchemaName,
                    intersectEntity = roleRel.IntersectEntityName,
                    totalCount = roles.Length,
                    roles
                });
        }

        internal static CallToolResult HandleSetRoles(
            ConnectionBundle connection,
            string? id,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParse(id, out var dashboardId) || dashboardId == Guid.Empty)
                return McpToolResults.Error("id (non-empty dashboard GUID) is required for dashboard set_roles.");

            var (desiredIds, parseError) = ParseRoleIds(payload);
            if (parseError != null)
                return parseError;

            var existing = ManageDashboardTool.RetrieveSystemDashboardById(orgService, dashboardId);
            if (existing == null)
                return McpToolResults.Error($"Dashboard '{dashboardId:D}' not found.");

            var formType = existing.GetAttributeValue<OptionSetValue>("type")?.Value ?? ManageDashboardTool.StandardDashboardType;
            var existingName = existing.GetAttributeValue<string>("name") ?? dashboardId.ToString("D");
            var existingEntity = existing.GetAttributeValue<string>("objecttypecode");
            var existingKind = ManageDashboardTool.DetectDashboardKind(formType, existingEntity, existing.GetAttributeValue<string>("formxml"));

            if (formType == ManageDashboardTool.PowerBiDashboardType)
                return BuildPowerBiRolesUnsupportedResult("set_roles", dashboardId, existingName);

            var roleRel = FindPublicRoleRelationship(orgService);
            if (roleRel == null)
                return BuildNoPublicRelationshipUnsupportedResult("set_roles", dashboardId, existingName, formType, existingKind);

            var currentIds = ReadAssignedRoleIds(orgService, roleRel, dashboardId, cancellationToken);
            var roleNames = ReadRoleNames(orgService, currentIds.Union(desiredIds!), cancellationToken);
            var missing = desiredIds!.Where(r => !roleNames.ContainsKey(r)).Order().ToArray();
            if (missing.Length > 0)
                return McpToolResults.Error(
                    $"Security role(s) not found: {string.Join(", ", missing.Select(g => g.ToString("D")))}.",
                    "Use manage_admin(resource='role', action='list') to find available security role GUIDs.");

            var toAdd = desiredIds!.Where(r => !currentIds.Contains(r)).Order().ToList();
            var toRemove = currentIds.Where(r => !desiredIds!.Contains(r)).Order().ToList();
            var preserved = currentIds.Where(r => desiredIds!.Contains(r)).Order().ToList();

            var rolesBefore = DescribeRoles(currentIds, roleNames);
            var rolesDesired = DescribeRoles(desiredIds!, roleNames);
            var rolesAdded = DescribeRoles(toAdd, roleNames);
            var rolesRemoved = DescribeRoles(toRemove, roleNames);
            var rolesPreserved = DescribeRoles(preserved, roleNames);

            object Details(string status, bool published = false, RoleEntry[]? rolesAfter = null) => new
            {
                action = "set_roles",
                scope = "system",
                status,
                dashboardId,
                name = existingName,
                formType,
                kind = existingKind,
                relationship = roleRel.SchemaName,
                intersectEntity = roleRel.IntersectEntityName,
                formXmlPreserved = true,
                rolesBefore,
                rolesDesired,
                rolesAdded,
                rolesRemoved,
                rolesPreserved,
                rolesAfter,
                published
            };

            if (toAdd.Count == 0 && toRemove.Count == 0)
                return McpToolResults.Success(
                    $"No security role changes needed for dashboard '{existingName}' ({dashboardId:D}).",
                    Details("no_changes", rolesAfter: rolesBefore));

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would update security roles for dashboard '{existingName}' ({dashboardId:D}): +{toAdd.Count} added, -{toRemove.Count} removed, {preserved.Count} preserved. Dashboard FormXML layout will not be modified.",
                    Details("not_executed"));

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            var relationship = new Relationship(roleRel.SchemaName);
            if (toAdd.Count > 0)
            {
                DataverseMutationExecutor.Associate(
                    connection.Context,
                    orgService,
                    "systemform",
                    dashboardId,
                    relationship,
                    new EntityReferenceCollection(toAdd.Select(r => new EntityReference("role", r)).ToList()));
            }

            if (toRemove.Count > 0)
            {
                DataverseMutationExecutor.Disassociate(
                    connection.Context,
                    orgService,
                    "systemform",
                    dashboardId,
                    relationship,
                    new EntityReferenceCollection(toRemove.Select(r => new EntityReference("role", r)).ToList()));
            }

            var publishSuppressed = PublishHelper.IsPublishSuppressed;
            var published = !publishSuppressed && ManageDashboardTool.PublishDashboard(connection, dashboardId, existingEntity);

            var afterIds = ReadAssignedRoleIds(orgService, roleRel, dashboardId, cancellationToken);
            var afterNames = ReadRoleNames(orgService, afterIds.Union(desiredIds!), cancellationToken);
            var rolesAfter = DescribeRoles(afterIds, afterNames);

            if (!afterIds.SetEquals(desiredIds!))
                return McpToolResults.Partial(
                    $"Updated security roles for dashboard '{existingName}' ({dashboardId:D}), but read-back verification did not match desired roles.",
                    Details("updated_readback_mismatch", published, rolesAfter));

            var status = published || publishSuppressed ? "updated" : "updated_publish_failed";
            return McpToolResults.Success(
                $"Updated and verified security roles for dashboard '{existingName}' ({dashboardId:D}): +{toAdd.Count} added, -{toRemove.Count} removed, {preserved.Count} preserved.",
                Details(status, published, rolesAfter));
        }

        private static (HashSet<Guid>? RoleIds, CallToolResult? Error) ParseRoleIds(McpPayload payload)
        {
            if (!payload.HasKey("role_ids"))
                return (null, McpToolResults.Error(
                    "payload.role_ids is required for dashboard set_roles.",
                    "Pass an array of distinct non-empty security role GUIDs in payload.role_ids (or [] to clear explicit role associations)."));

            if (payload.GetJsonElement("role_ids") is not { ValueKind: JsonValueKind.Array } arr)
                return (null, McpToolResults.Error(
                    "payload.role_ids must be an array of security role GUIDs.",
                    "Pass an array of distinct non-empty security role GUIDs in payload.role_ids."));

            var desired = new HashSet<Guid>();
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var guid) || guid == Guid.Empty)
                    return (null, McpToolResults.Error(
                        "payload.role_ids must contain only valid non-empty security role GUIDs.",
                        "Remove empty or malformed GUIDs from payload.role_ids."));

                if (!desired.Add(guid))
                    return (null, McpToolResults.Error(
                        $"Duplicate security role GUID '{guid:D}' in payload.role_ids.",
                        "Pass distinct non-empty security role GUIDs in payload.role_ids."));
            }

            return (desired, null);
        }

        private static PublicRoleRelationship? FindPublicRoleRelationship(IOrganizationService orgService)
        {
            try
            {
                var response = DataverseMutationExecutor.ExecuteReadOnly(orgService, new RetrieveEntityRequest
                {
                    LogicalName = "systemform",
                    EntityFilters = EntityFilters.Relationships
                }) as RetrieveEntityResponse;

                var m2m = response?.EntityMetadata?.ManyToManyRelationships;
                if (m2m == null || m2m.Length == 0)
                    return null;

                foreach (var rel in m2m)
                {
                    if (string.IsNullOrWhiteSpace(rel.SchemaName) || string.IsNullOrWhiteSpace(rel.IntersectEntityName))
                        continue;

                    var e1 = rel.Entity1LogicalName ?? "";
                    var e2 = rel.Entity2LogicalName ?? "";
                    if (e1.Equals("systemform", StringComparison.OrdinalIgnoreCase) && e2.Equals("role", StringComparison.OrdinalIgnoreCase))
                    {
                        return new PublicRoleRelationship(
                            rel.SchemaName,
                            rel.IntersectEntityName,
                            string.IsNullOrWhiteSpace(rel.Entity1IntersectAttribute) ? "formid" : rel.Entity1IntersectAttribute,
                            string.IsNullOrWhiteSpace(rel.Entity2IntersectAttribute) ? "roleid" : rel.Entity2IntersectAttribute);
                    }

                    if (e1.Equals("role", StringComparison.OrdinalIgnoreCase) && e2.Equals("systemform", StringComparison.OrdinalIgnoreCase))
                    {
                        return new PublicRoleRelationship(
                            rel.SchemaName,
                            rel.IntersectEntityName,
                            string.IsNullOrWhiteSpace(rel.Entity2IntersectAttribute) ? "formid" : rel.Entity2IntersectAttribute,
                            string.IsNullOrWhiteSpace(rel.Entity1IntersectAttribute) ? "roleid" : rel.Entity1IntersectAttribute);
                    }
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        private static HashSet<Guid> ReadAssignedRoleIds(
            IOrganizationService orgService,
            PublicRoleRelationship roleRel,
            Guid dashboardId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = new QueryExpression(roleRel.IntersectEntityName)
            {
                ColumnSet = new ColumnSet(roleRel.RoleIntersectAttribute)
            };
            query.Criteria.AddCondition(roleRel.FormIntersectAttribute, ConditionOperator.Equal, dashboardId);

            var result = new HashSet<Guid>();
            var entities = orgService.RetrieveMultiple(query)?.Entities;
            if (entities != null)
            {
                foreach (var row in entities)
                {
                    var roleId = row.GetAttributeValue<Guid?>(roleRel.RoleIntersectAttribute)
                        ?? row.GetAttributeValue<EntityReference>(roleRel.RoleIntersectAttribute)?.Id
                        ?? Guid.Empty;
                    if (roleId != Guid.Empty)
                        result.Add(roleId);
                }
            }

            return result;
        }

        private static Dictionary<Guid, string?> ReadRoleNames(
            IOrganizationService orgService,
            IEnumerable<Guid> roleIds,
            CancellationToken cancellationToken)
        {
            var names = new Dictionary<Guid, string?>();
            foreach (var batch in roleIds.Distinct().Chunk(500))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var query = new QueryExpression("role") { ColumnSet = new ColumnSet("name") };
                query.Criteria.AddCondition("roleid", ConditionOperator.In, batch.Cast<object>().ToArray());
                var entities = orgService.RetrieveMultiple(query)?.Entities;
                if (entities == null) continue;
                foreach (var role in entities)
                    names[role.Id] = role.GetAttributeValue<string>("name");
            }

            return names;
        }

        private static RoleEntry[] DescribeRoles(IEnumerable<Guid> ids, Dictionary<Guid, string?> names) =>
            ids.Order().Select(id => new RoleEntry(id, names.GetValueOrDefault(id))).ToArray();

        private static CallToolResult BuildNoPublicRelationshipUnsupportedResult(
            string action,
            Guid dashboardId,
            string dashboardName,
            int formType,
            string kind) =>
            McpToolResults.Error(
                $"Dashboard security role action '{action}' is unsupported on this environment because 'systemform' does not expose a public security role relationship in Dataverse metadata. DevKit MCP does not fall back to GrantAccess sharing or the private RetrieveDashboardForms message.",
                "Manage dashboard security roles in Power Apps maker portal (Enable Security Roles) or verify environment metadata for a public systemform-role relationship.",
                details: new
                {
                    action,
                    scope = "system",
                    status = "unsupported",
                    dashboardId,
                    name = dashboardName,
                    formType,
                    kind,
                    reason = "no_public_systemform_role_relationship"
                });

        private static CallToolResult BuildPowerBiRolesUnsupportedResult(string action, Guid dashboardId, string dashboardName) =>
            McpToolResults.Error(
                $"Dashboard security role action '{action}' is unsupported for Power BI dashboard '{dashboardName}' ({dashboardId:D}, type={ManageDashboardTool.PowerBiDashboardType}).",
                "Manage Power BI dashboard visibility and workspace permissions in Power Apps maker portal and Power BI.",
                details: new
                {
                    action,
                    scope = "system",
                    status = "unsupported",
                    dashboardId,
                    name = dashboardName,
                    formType = ManageDashboardTool.PowerBiDashboardType,
                    kind = "powerbi",
                    reason = "powerbi_dashboard_roles_unsupported"
                });

        private sealed record PublicRoleRelationship(
            string SchemaName,
            string IntersectEntityName,
            string FormIntersectAttribute,
            string RoleIntersectAttribute);

        private sealed record RoleEntry(Guid roleId, string? name);
    }
}
