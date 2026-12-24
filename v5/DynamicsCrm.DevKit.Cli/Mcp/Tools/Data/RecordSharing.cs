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
            string action, string? entityName, string? recordId, string? userId, string? teamId, string[]? rights, bool replace = false)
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
            var isSetShare = action == "set_share";
            var isReplace = isSetShare || (isShare && replace);
            var desiredRights = AccessRights.None;
            if (isSetShare)
            {
                if (rights == null)
                    return McpToolResults.Error("payload.access_rights is required for set_share.",
                        "Pass an array of rights (Read, Write, Append, AppendTo, Delete, Assign, Share), or [] / ['None'] to revoke direct access.");
                var hasNone = false;
                foreach (var right in rights)
                {
                    var trimmed = right?.Trim() ?? "";
                    if (string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase))
                    {
                        hasNone = true;
                        continue;
                    }
                    if (!Rights.TryGetValue(trimmed, out var flag))
                        return McpToolResults.Error($"Unsupported access right '{right}'.",
                            "Use Read, Write, Append, AppendTo, Delete, Assign, Share, or None.");
                    desiredRights |= flag;
                }
                if (hasNone && desiredRights != AccessRights.None)
                    return McpToolResults.Error("Cannot combine 'None' with other access_rights in set_share.",
                        "Pass [] or ['None'] alone to revoke direct access, or pass only the desired rights.");
            }
            else if (isShare)
            {
                if (rights is { Length: 0 })
                    return McpToolResults.Error("payload.access_rights must contain at least one right when supplied.");
                foreach (var right in rights ?? ["Read"])
                {
                    if (!Rights.TryGetValue(right.Trim(), out var flag))
                        return McpToolResults.Error($"Unsupported access right '{right}'.",
                            "Use Read, Write, Append, AppendTo, Delete, Assign, or Share.");
                    desiredRights |= flag;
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
                var requested = isReplace ? desiredRights : (isShare ? previous | desiredRights : AccessRights.None);
                var changed = previous != requested;
                var principalName = recipient.GetAttributeValue<string>(userId != null ? "fullname" : "name");
                var recordLabel = $"'{logicalName}' record {targetId:D}";
                var recipientLabel = $"{label} '{principalName ?? principalId.ToString("D")}' ({principalId:D})";

                if (!changed)
                {
                    var effectiveUnchanged = isReplace ? TryReadEffectiveAccess(orgService, target, principal) : null;
                    var unchangedResult = BuildResult(action, isReplace, logicalName, targetId, principalId, principal.LogicalName,
                        principalName, previous, requested, "no_changes", effectiveUnchanged);
                    var message = isReplace
                        ? $"{recipientLabel} already has the exact requested direct rights ({requested}) on {recordLabel}."
                        : isShare
                            ? $"{recipientLabel} already has the requested direct rights on {recordLabel}."
                            : $"{recordLabel} has no direct share for {recipientLabel}.";
                    return options.DryRun ? McpToolResults.DryRun(message, unchangedResult) : McpToolResults.Success(message, unchangedResult);
                }

                if (options.DryRun)
                {
                    var effectivePreview = isReplace ? TryReadEffectiveAccess(orgService, target, principal) : null;
                    var dryResult = BuildResult(action, isReplace, logicalName, targetId, principalId, principal.LogicalName,
                        principalName, previous, requested, "not_executed", effectivePreview);
                    var dryMessage = requested == AccessRights.None
                        ? $"Would revoke direct shared access to {recordLabel} for {recipientLabel}."
                        : isReplace
                            ? $"Would replace direct shared access on {recordLabel} for {recipientLabel}: {previous} -> {requested}."
                            : $"Would share {recordLabel} with {recipientLabel}. Resulting direct rights: {requested}.";
                    return McpToolResults.DryRun(dryMessage, dryResult);
                }

                DataverseSharingWriter.SetDirectAccess(context, orgService, target, principal, previous, requested);
                var effectiveAfter = isReplace ? TryReadEffectiveAccess(orgService, target, principal) : null;
                var status = requested == AccessRights.None ? "unshared" : (isReplace ? "updated" : "shared");
                var appliedResult = BuildResult(action, isReplace, logicalName, targetId, principalId, principal.LogicalName,
                    principalName, previous, requested, status, effectiveAfter);
                var doneMessage = requested == AccessRights.None
                    ? $"Revoked direct shared access to {recordLabel} for {recipientLabel}."
                    : isReplace
                        ? $"Replaced direct shared access on {recordLabel} for {recipientLabel}: {previous} -> {requested}."
                        : $"Shared {recordLabel} with {recipientLabel}. Resulting direct rights: {requested}.";
                return McpToolResults.Success(doneMessage, appliedResult);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static string? TryReadEffectiveAccess(IOrganizationService orgService, EntityReference target, EntityReference principal)
        {
            try
            {
                if (orgService.Execute(new RetrievePrincipalAccessRequest { Target = target, Principal = principal })
                    is RetrievePrincipalAccessResponse response)
                    return response.AccessRights.ToString();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Effective access lookup is advisory; direct share outcome still stands.
            }
            return null;
        }

        private static object BuildResult(
            string action, bool replace, string logicalName, Guid targetId, Guid principalId,
            string principalType, string? principalName, AccessRights previous, AccessRights requested,
            string status, string? effectiveAccessRights)
        {
            if (!replace)
            {
                return new
                {
                    action,
                    entity = logicalName,
                    recordId = targetId,
                    principalId,
                    principalType,
                    principalName,
                    previousAccessRights = previous.ToString(),
                    requestedAccessRights = requested.ToString(),
                    status
                };
            }
            return new
            {
                action,
                mode = "replace",
                entity = logicalName,
                recordId = targetId,
                principalId,
                principalType,
                principalName,
                previousAccessRights = previous.ToString(),
                requestedAccessRights = requested.ToString(),
                directAccessRights = requested.ToString(),
                effectiveAccessRights,
                effectiveAccessNote = "Direct share changes do not remove rights inherited from security roles or team memberships.",
                status
            };
        }
    }
}
