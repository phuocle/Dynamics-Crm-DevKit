#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    internal static class RecordSharing
    {
        private static readonly Dictionary<string, AccessRights> Rights = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Read"] = AccessRights.ReadAccess,
            ["Write"] = AccessRights.WriteAccess,
            ["Append"] = AccessRights.AppendAccess,
            ["AppendTo"] = AccessRights.AppendToAccess,
            ["Delete"] = AccessRights.DeleteAccess,
            ["Assign"] = AccessRights.AssignAccess,
            ["Share"] = AccessRights.ShareAccess
        };

        internal static CallToolResult Apply(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context,
            string action, string? entityName, string? recordId, string? userId, string? teamId, string[]? rights)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for record sharing.");
            if (!Guid.TryParse(recordId, out var targetId) || targetId == Guid.Empty)
                return McpToolResults.Error("record_id must be a non-empty GUID for record sharing.");
            if ((userId == null) == (teamId == null))
                return McpToolResults.Error("Pass exactly one of payload.user_id or payload.team_id.");
            if (!Guid.TryParse(userId ?? teamId, out var principalId) || principalId == Guid.Empty)
                return McpToolResults.Error($"payload.{(userId != null ? "user_id" : "team_id")} must be a non-empty GUID.");

            var isShare = action == "share";
            var toAdd = AccessRights.None;
            if (isShare)
            {
                if (rights is { Length: 0 })
                    return McpToolResults.Error("payload.access_rights must contain at least one right when supplied.");
                foreach (var right in rights ?? ["Read"])
                {
                    if (!Rights.TryGetValue(right.Trim(), out var flag))
                        return McpToolResults.Error($"Unsupported access right '{right}'.",
                            "Use Read, Write, Append, AppendTo, Delete, Assign, or Share.");
                    toAdd |= flag;
                }
            }

            try
            {
                var table = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "manage_data(resource='record')");
                if (!table.IsSuccess)
                    return McpToolResults.Error(table.Error, "Use inspect_metadata(resource='tables') to discover table names.");
                var logicalName = table.Value.LogicalName;
                if (table.Value.OwnershipType is not (OwnershipTypes.UserOwned or OwnershipTypes.TeamOwned))
                    return McpToolResults.Error($"Table '{logicalName}' does not support record sharing. Pass a user- or team-owned table.");

                var target = new EntityReference(logicalName, targetId);
                var record = orgService.Retrieve(logicalName, targetId, new ColumnSet("ownerid"));
                if (record == null)
                    return McpToolResults.Error($"Record '{targetId:D}' was not found in '{logicalName}'.");

                var principal = new EntityReference(userId != null ? "systemuser" : "team", principalId);
                var label = userId != null ? "User" : "Team";
                var recipient = DataverseSharingReader.FindRecipient(orgService, principal);
                if (recipient == null)
                    return McpToolResults.Error($"{label} '{principalId:D}' was not found.");
                var owner = record.GetAttributeValue<EntityReference>("ownerid");
                if (owner?.Id == principalId && string.Equals(owner.LogicalName, principal.LogicalName, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"{label} '{principalId:D}' owns this record. Specify a different recipient.");

                var previous = DataverseSharingReader.ReadDirectAccess(orgService, target, principal);
                var requested = isShare ? previous | toAdd : AccessRights.None;
                var changed = previous != requested;
                var result = new
                {
                    action,
                    entity = logicalName,
                    recordId = targetId,
                    principalId,
                    principalType = principal.LogicalName,
                    principalName = recipient.GetAttributeValue<string>(userId != null ? "fullname" : "name"),
                    previousAccessRights = previous.ToString(),
                    requestedAccessRights = requested.ToString(),
                    status = !changed ? "no_changes" : options.DryRun ? "not_executed" : isShare ? "shared" : "unshared"
                };
                var recordLabel = $"'{logicalName}' record {targetId:D}";
                var recipientLabel = $"{label} '{result.principalName ?? principalId.ToString("D")}' ({principalId:D})";

                if (!changed)
                {
                    var message = isShare ? $"{recipientLabel} already has the requested direct rights on {recordLabel}."
                        : $"{recordLabel} has no direct share for {recipientLabel}.";
                    return options.DryRun ? McpToolResults.DryRun(message, result) : McpToolResults.Success(message, result);
                }

                if (options.DryRun)
                    return McpToolResults.DryRun(isShare ? $"Would share {recordLabel} with {recipientLabel}. Resulting direct rights: {requested}."
                        : $"Would revoke direct shared access to {recordLabel} for {recipientLabel}.", result);

                DataverseSharingWriter.SetDirectAccess(context, orgService, target, principal, previous, requested);
                return McpToolResults.Success(isShare ? $"Shared {recordLabel} with {recipientLabel}. Resulting direct rights: {requested}."
                    : $"Revoked direct shared access to {recordLabel} for {recipientLabel}.", result);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }
    }
}
