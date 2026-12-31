#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.App
{
    internal static class AppSecurityRoles
    {
        private const string RelationshipName = "appmoduleroles_association";
        private static readonly HashSet<Guid> SystemRoleTemplates =
        [
            new("627090ff-40a3-4053-8790-584edc5be201"),
            new("119f245c-3cc8-4b62-b31c-d1a046ced15d")
        ];

        internal static CallToolResult Apply(IOrganizationService orgService, McpDryRunOptions options,
            McpExecutionContext context, string action, Entity app, string[]? roleIds)
        {
            var desiredIds = new HashSet<Guid>();
            if (action == "set_roles")
            {
                if (roleIds == null)
                    return McpToolResults.Error("payload.role_ids is required for set_roles. Pass an array of role GUIDs. [] clears configurable associations and preserves system roles.");
                foreach (var value in roleIds)
                {
                    if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
                        return McpToolResults.Error($"Invalid role GUID '{value}' in payload.role_ids.");
                    if (!desiredIds.Add(id))
                        return McpToolResults.Error($"Duplicate role GUID '{id:D}' in payload.role_ids.");
                }
            }

            var current = ReadAppRoles(orgService, app.Id);
            var systemRoles = current.Where(role => SystemRoleTemplates.Contains(
                role.GetAttributeValue<EntityReference>("roletemplateid")?.Id ?? Guid.Empty)).ToArray();
            var desired = current;
            if (action == "set_roles")
            {
                desired = [];
                if (desiredIds.Count > 0)
                {
                    var query = RoleQuery();
                    query.Criteria.AddCondition("roleid", ConditionOperator.In, desiredIds.Select(id => (object)id).ToArray());
                    desired = ReadAll(orgService, query);
                    var missing = desiredIds.Except(desired.Select(role => role.Id)).ToArray();
                    if (missing.Length > 0)
                        return McpToolResults.Error($"Security role(s) not found: {string.Join(", ", missing)}.",
                            "Use manage_admin(resource='role', action='list') to discover role GUIDs.");
                }
                desired.AddRange(systemRoles.Where(role => !desiredIds.Contains(role.Id)));
                desiredIds.UnionWith(systemRoles.Select(role => role.Id));
            }

            var currentIds = current.Select(role => role.Id).ToHashSet();
            var added = desired.Where(role => !currentIds.Contains(role.Id)).ToArray();
            var removed = action == "set_roles" ? current.Where(role => !desiredIds.Contains(role.Id)).ToArray() : [];
            var kept = desired.Where(role => currentIds.Contains(role.Id)).ToArray();
            var changed = added.Length > 0 || removed.Length > 0;
            var status = action == "get_roles" ? "success" : changed ? "updated" : "no_changes";

            if (changed && options.DryRun)
                status = "not_executed";
            else if (changed)
            {
                var requests = new OrganizationRequestCollection();
                if (added.Length > 0)
                    requests.Add(new AssociateRequest
                    {
                        Target = app.ToEntityReference(),
                        Relationship = new Relationship(RelationshipName),
                        RelatedEntities = new EntityReferenceCollection(added.Select(role => role.ToEntityReference()).ToList())
                    });
                if (removed.Length > 0)
                    requests.Add(new DisassociateRequest
                    {
                        Target = app.ToEntityReference(),
                        Relationship = new Relationship(RelationshipName),
                        RelatedEntities = new EntityReferenceCollection(removed.Select(role => role.ToEntityReference()).ToList())
                    });
                DataverseMutationExecutor.Execute(context, orgService,
                    new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false });

                try
                {
                    current = ReadAppRoles(orgService, app.Id);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Error($"App role changes were saved, but verification failed: {ex.Message}",
                        "Call manage_ui(resource='app', action='get_roles') to inspect current assignments before retrying.");
                }
                if (!desiredIds.SetEquals(current.Select(role => role.Id)))
                    return McpToolResults.Error("App role changes were saved, but the current roles differ from payload.role_ids.",
                        "Another update may have changed the assignments. Call get_roles before retrying.",
                        new { appModuleId = app.Id, roles = Describe(current), requestedRoles = Describe(desired) });
            }

            var result = new
            {
                action,
                appModuleId = app.Id,
                appName = app.GetAttributeValue<string>("name"),
                status,
                roles = Describe(current),
                requestedRoles = Describe(desired),
                rolesAdded = Describe(added),
                rolesRemoved = Describe(removed),
                rolesKept = Describe(kept),
                systemRolesPreserved = Describe(systemRoles)
            };
            var summary = action == "get_roles"
                ? $"App '{result.appName}' has {current.Count} explicit security role association(s)."
                : $"App '{result.appName}': add {added.Length} role(s), remove {removed.Length}, keep {kept.Length}. System roles preserved: {systemRoles.Length}.";
            return action == "set_roles" && options.DryRun
                ? McpToolResults.DryRun(summary, result)
                : McpToolResults.Success(summary, result);
        }

        private static RoleEntry[] Describe(IEnumerable<Entity> roles) => roles
            .OrderBy(role => role.GetAttributeValue<string>("name"), StringComparer.OrdinalIgnoreCase)
            .ThenBy(role => role.Id)
            .Select(role => new RoleEntry(role.Id, role.GetAttributeValue<string>("name"),
                role.GetAttributeValue<EntityReference>("businessunitid")?.Id))
            .ToArray();

        private static List<Entity> ReadAppRoles(IOrganizationService orgService, Guid appId)
        {
            var query = RoleQuery();
            var membership = query.AddLink("appmoduleroles", "roleid", "roleid");
            membership.LinkCriteria.AddCondition("appmoduleid", ConditionOperator.Equal, appId);
            return ReadAll(orgService, query);
        }

        private static QueryExpression RoleQuery() => new("role")
        {
            ColumnSet = new ColumnSet("roleid", "name", "businessunitid", "roletemplateid"),
            Orders = { new OrderExpression("roleid", OrderType.Ascending) },
            PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 }
        };

        private static List<Entity> ReadAll(IOrganizationService orgService, QueryExpression query)
        {
            var roles = new List<Entity>();
            EntityCollection page;
            do
            {
                page = orgService.RetrieveMultiple(query);
                roles.AddRange(page.Entities);
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            } while (page.MoreRecords);
            return roles;
        }

        private sealed record RoleEntry(Guid roleId, string? name, Guid? businessUnitId);
    }
}
