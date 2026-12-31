#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics
{
    internal static class RecordAccessInspector
    {
        private static readonly AccessRights[] KnownRights = Enum.GetValues<AccessRights>()
            .Where(right => right != AccessRights.None).ToArray();

        internal static CallToolResult Inspect(IOrganizationService orgService, string? entityName, string? recordId,
            string? userId, string? teamId, int maxShares)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for resource='record_access'.");
            if (!Guid.TryParse(recordId, out var targetId) || targetId == Guid.Empty)
                return McpToolResults.Error("record_id must be a non-empty GUID for resource='record_access'.");
            if (userId != null && teamId != null)
                return McpToolResults.Error("Pass at most one of options.user_id or options.team_id.");
            if (maxShares is < 1 or > 500)
                return McpToolResults.Error("max_records must be between 1 and 500 for resource='record_access'.");

            EntityReference? principal = null;
            var principalInput = userId ?? teamId;
            if (principalInput != null)
            {
                if (!Guid.TryParse(principalInput, out var principalId) || principalId == Guid.Empty)
                    return McpToolResults.Error($"options.{(userId != null ? "user_id" : "team_id")} must be a non-empty GUID.");
                principal = new EntityReference(userId != null ? "systemuser" : "team", principalId);
            }

            try
            {
                var table = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "inspect_diagnostics(resource='record_access')");
                if (!table.IsSuccess)
                    return McpToolResults.Error(table.Error, "Pass the table's logical name or use inspect_metadata(resource='tables').");

                var logicalName = table.Value.LogicalName;
                var target = new EntityReference(logicalName, targetId);
                if (orgService.Retrieve(logicalName, targetId, new ColumnSet()) == null)
                    return McpToolResults.Error($"Record '{targetId:D}' was not found in '{logicalName}'.");

                var effectiveAccess = principal == null ? null : Describe(principal, ReadEffectiveAccess(orgService, target, principal));
                var shares = DataverseSharingReader.ReadDirectShares(orgService, target);
                var directShares = shares.OrderBy(share => share.Principal.LogicalName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(share => share.Principal.Id)
                    .Take(maxShares)
                    .Select(share => Describe(share.Principal, share.AccessMask))
                    .ToArray();

                return McpToolResults.Success($"Found {shares.Length} direct shares for '{logicalName}' record {targetId:D}." +
                    (effectiveAccess == null ? "" : $" Effective rights for {principal!.LogicalName} {principal.Id:D}: " +
                        $"{(effectiveAccess.rights.Length == 0 ? "None" : string.Join(", ", effectiveAccess.rights))}."),
                    new
                    {
                        entity = logicalName,
                        recordId = targetId,
                        effectiveAccess,
                        directShareCount = shares.Length,
                        sharesTruncated = shares.Length > maxShares,
                        directShares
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

        private static AccessRights ReadEffectiveAccess(IOrganizationService orgService, EntityReference target, EntityReference principal)
        {
            var response = (RetrievePrincipalAccessResponse)orgService.Execute(
                new RetrievePrincipalAccessRequest { Target = target, Principal = principal });
            return response.AccessRights;
        }

        private static AccessEntry Describe(EntityReference principal, AccessRights mask) =>
            new(principal.LogicalName, principal.Id, principal.Name, (int)mask,
                KnownRights.Where(right => (mask & right) == right)
                    .Select(right => right.ToString()).ToArray());

        private sealed record AccessEntry(string principalType, Guid principalId, string? principalName, int accessMask, string[] rights);
    }
}
