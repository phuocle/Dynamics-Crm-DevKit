#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class ConnectionReferenceOperations
    {
        internal static CallToolResult Run(
            ConnectionBundle conn,
            string action,
            string? target,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                if (effectiveAction is not ("list" or "detail" or "bind"))
                    return McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='connection_ref').",
                        "Valid actions: 'list' (default), 'detail', 'bind'.");

                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, solutionName, payload),
                    "detail" => HandleDetail(conn.OrgService, target),
                    "bind" => HandleBind(conn, target, payload),
                    _ => McpToolResults.Error($"Unsupported connection_ref action '{effectiveAction}'.")
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(IOrganizationService orgService, string? solutionName, McpPayload payload)
        {
            var unboundOnly = payload.GetBool("unbound_only", false);
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);

            HashSet<Guid>? solutionObjectIds = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                solutionObjectIds = ResolveSolutionComponentIds(orgService, solutionName.Trim());
                if (solutionObjectIds == null)
                    return McpToolResults.Error($"Solution '{solutionName.Trim()}' not found.");
            }

            var query = new QueryExpression("connectionreference")
            {
                ColumnSet = new ColumnSet(
                    "connectionreferenceid", "connectionreferencelogicalname", "connectionreferencedisplayname",
                    "connectorid", "connectionid", "description", "ismanaged", "statecode")
            };
            query.AddOrder("connectionreferencelogicalname", OrderType.Ascending);

            var all = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            var filtered = all.AsEnumerable();
            if (solutionObjectIds != null)
                filtered = filtered.Where(e => solutionObjectIds.Contains(e.Id));
            if (unboundOnly)
                filtered = filtered.Where(e => string.IsNullOrWhiteSpace(e.GetAttributeValue<string>("connectionid")));

            var matched = filtered.ToList();
            var items = matched.Take(maxRecords).Select(FormatConnectionRef).ToArray();
            var unboundCount = matched.Count(e => string.IsNullOrWhiteSpace(e.GetAttributeValue<string>("connectionid")));

            var summary = $"Found {matched.Count} connection reference(s) (unbound={unboundCount})" +
                          (matched.Count > items.Length ? $" — showing {items.Length}." : ".");
            return McpToolResults.Success(summary, new
            {
                action = "list",
                solution = string.IsNullOrWhiteSpace(solutionName) ? null : solutionName.Trim(),
                unboundOnly,
                totalCount = matched.Count,
                unboundCount,
                truncated = matched.Count > items.Length,
                connectionReferences = items
            });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? target)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("target (connection reference GUID or logical name) is required for detail.");

            var entity = ResolveConnectionRef(orgService, target.Trim());
            if (entity == null)
                return McpToolResults.Error($"Connection reference '{target.Trim()}' not found.");

            var formatted = FormatConnectionRef(entity);
            var logicalName = entity.GetAttributeValue<string>("connectionreferencelogicalname") ?? entity.Id.ToString("D");
            var isBound = !string.IsNullOrWhiteSpace(entity.GetAttributeValue<string>("connectionid"));

            return McpToolResults.Success(
                $"Connection reference '{logicalName}' ({(isBound ? "bound" : "UNBOUND")}).",
                new { action = "detail", connectionReference = formatted });
        }

        private static CallToolResult HandleBind(ConnectionBundle conn, string? target, McpPayload payload)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("target (connection reference GUID or logical name) is required for bind.");

            var connectionId = payload.GetNullableString("connection_id")?.Trim();
            if (string.IsNullOrWhiteSpace(connectionId))
                return McpToolResults.Error("payload.connection_id is required for connection_ref bind.");

            var dryRun = payload.GetBool("dry_run", true) || conn.Options.DryRun || conn.Context.MutationsBlocked;
            var entity = ResolveConnectionRef(conn.OrgService, target.Trim());
            if (entity == null)
                return McpToolResults.Error($"Connection reference '{target.Trim()}' not found.");

            var logicalName = entity.GetAttributeValue<string>("connectionreferencelogicalname") ?? entity.Id.ToString("D");
            var previous = entity.GetAttributeValue<string>("connectionid");

            if (string.Equals(previous, connectionId, StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Success(
                    $"Connection reference '{logicalName}' is already bound to '{connectionId}' (no changes).",
                    new { action = "bind", status = "no_changes", id = entity.Id, logicalName, connectionId });
            }

            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would bind connection reference '{logicalName}' to connection_id='{connectionId}' (previous='{previous ?? "(none)"}').",
                    new { action = "bind", status = "not_executed", id = entity.Id, logicalName, previousConnectionId = previous, requestedConnectionId = connectionId });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var update = new Entity("connectionreference", entity.Id)
            {
                ["connectionid"] = connectionId
            };
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            return McpToolResults.Success(
                $"Bound connection reference '{logicalName}' to connection_id='{connectionId}'.",
                new { action = "bind", status = "updated", id = entity.Id, logicalName, previousConnectionId = previous, connectionId });
        }

        private static Entity? ResolveConnectionRef(IOrganizationService orgService, string selector)
        {
            var cols = new ColumnSet(
                "connectionreferenceid", "connectionreferencelogicalname", "connectionreferencedisplayname",
                "connectorid", "connectionid", "description", "ismanaged", "statecode");

            if (Guid.TryParse(selector, out var guid) && guid != Guid.Empty)
            {
                var qById = new QueryExpression("connectionreference") { ColumnSet = cols, TopCount = 1 };
                qById.Criteria.AddCondition("connectionreferenceid", ConditionOperator.Equal, guid);
                return orgService.RetrieveMultiple(qById)?.Entities?.FirstOrDefault();
            }

            var qByName = new QueryExpression("connectionreference") { ColumnSet = cols, TopCount = 1 };
            qByName.Criteria.AddCondition("connectionreferencelogicalname", ConditionOperator.Equal, selector);
            return orgService.RetrieveMultiple(qByName)?.Entities?.FirstOrDefault();
        }

        private static HashSet<Guid>? ResolveSolutionComponentIds(IOrganizationService orgService, string solutionSelector)
        {
            var solQuery = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid"),
                TopCount = 1
            };
            solQuery.Criteria.FilterOperator = LogicalOperator.Or;
            solQuery.Criteria.AddCondition("uniquename", ConditionOperator.Equal, solutionSelector);
            solQuery.Criteria.AddCondition("friendlyname", ConditionOperator.Equal, solutionSelector);

            var sol = orgService.RetrieveMultiple(solQuery)?.Entities?.FirstOrDefault();
            if (sol == null)
                return null;

            var compQuery = new QueryExpression("solutioncomponent")
            {
                ColumnSet = new ColumnSet("objectid")
            };
            compQuery.Criteria.AddCondition("solutionid", ConditionOperator.Equal, sol.Id);
            var comps = orgService.RetrieveMultiple(compQuery)?.Entities?.ToList() ?? [];
            return comps
                .Select(c => c.GetAttributeValue<Guid>("objectid"))
                .Where(id => id != Guid.Empty)
                .ToHashSet();
        }

        private static object FormatConnectionRef(Entity e)
        {
            var connId = e.GetAttributeValue<string>("connectionid");
            return new
            {
                id = e.Id,
                logicalName = e.GetAttributeValue<string>("connectionreferencelogicalname"),
                displayName = e.GetAttributeValue<string>("connectionreferencedisplayname"),
                connectorId = e.GetAttributeValue<string>("connectorid"),
                connectionId = connId,
                isBound = !string.IsNullOrWhiteSpace(connId),
                isManaged = e.GetAttributeValue<bool?>("ismanaged") ?? false,
                state = e.GetAttributeValue<OptionSetValue>("statecode")?.Value == 0 ? "Active" : "Inactive",
                description = e.GetAttributeValue<string>("description")
            };
        }
    }
}
