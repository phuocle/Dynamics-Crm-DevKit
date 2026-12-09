#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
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
    internal static class ConnectionReferenceOperations
    {
        internal static CallToolResult Run(
            ConnectionBundle conn,
            string action,
            string? target,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken) =>
            RunAsync(conn, action, target, solutionName, payload, null, null, cancellationToken).GetAwaiter().GetResult();

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            string? solutionName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                if (effectiveAction is not ("list" or "detail" or "bind" or "delete" or "undo"))
                    return McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='connection_ref').",
                        "Valid actions: 'list' (default), 'detail', 'bind', 'delete', 'undo'.");

                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, solutionName, payload),
                    "detail" => HandleDetail(conn.OrgService, target),
                    "bind" => HandleBind(conn, target, payload),
                    "delete" => await HandleDeleteAsync(conn, target, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "undo" => await HandleUndoAsync(conn, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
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

            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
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

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? target,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("target (connection reference GUID or logical name) is required for delete.");

            var progress = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(progress, 10, $"Resolving connection reference '{target.Trim()}'...", cancellationToken).ConfigureAwait(false);

            var entity = ResolveConnectionRef(conn.OrgService, target.Trim());
            if (entity == null)
                return McpToolResults.Error($"Connection reference '{target.Trim()}' not found.",
                    "Use manage_admin(resource='connection_ref', action='list') to list available connection references.");

            var logicalName = entity.GetAttributeValue<string>("connectionreferencelogicalname") ?? entity.Id.ToString("D");
            var displayName = entity.GetAttributeValue<string>("connectionreferencedisplayname");
            var connectorId = entity.GetAttributeValue<string>("connectorid");
            var connectionId = entity.GetAttributeValue<string>("connectionid");
            var isBound = !string.IsNullOrWhiteSpace(connectionId);
            var isManaged = entity.GetAttributeValue<bool?>("ismanaged");

            if (isManaged != false)
                return McpToolResults.Error(
                    $"Connection reference '{logicalName}' ({entity.Id:D}) is managed (or ismanaged could not be verified as unmanaged) and cannot be deleted.");

            await McpDeletePipeline.ReportStageAsync(progress, 30, $"Checking deletion dependencies for connection reference '{logicalName}'...", cancellationToken).ConfigureAwait(false);

            var componentType = McpDeletePipeline.TryResolveDynamicComponentType(conn.OrgService, "connectionreference");
            if (componentType.HasValue)
            {
                var depCheck = McpDeletePipeline.CheckDependenciesForDelete(conn.OrgService, componentType.Value, entity.Id);
                if (depCheck.HasBlockers)
                    return McpDeletePipeline.BuildDependencyBlockedError(
                        $"Connection reference '{logicalName}' ({entity.Id:D})",
                        depCheck,
                        extraGuidance: "Update or delete Cloud Flows and components referencing this connection reference first.");
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE connection reference '{logicalName}' ({entity.Id:D}, {(isBound ? "bound" : "unbound")}). Dependencies: 0 blocker(s).",
                    new
                    {
                        action = "delete",
                        status = "not_executed",
                        id = entity.Id,
                        logicalName,
                        displayName,
                        connectorId,
                        connectionId,
                        isBound
                    });
            }

            await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting confirmation to delete connection reference '{logicalName}'...", cancellationToken).ConfigureAwait(false);

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var boundNote = isBound
                ? $"Currently bound to connection_id='{connectionId}' (the underlying Power Platform connection is NOT deleted, only this Dataverse reference)."
                : "Currently unbound.";
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Permanently delete connection reference '{logicalName}' (displayName: '{displayName ?? logicalName}', id: {entity.Id:D}) in '{envName}'?\n" +
                $"{boundNote}\n" +
                $"Deletion dependencies verified: 0 blocker(s). A JSON backup will be saved before deletion. This action is irreversible.",
                "confirmDeleteConnectionReference",
                $"Confirm permanent deletion of connection reference '{logicalName}'",
                $"Deleting connection reference '{logicalName}'",
                cancelledResult: new
                {
                    action = "delete",
                    status = "not_confirmed",
                    id = entity.Id,
                    logicalName,
                    displayName
                },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup of connection reference '{logicalName}'...", cancellationToken).ConfigureAwait(false);

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                conn.EnvFolderName,
                McpUndoPipeline.ResolveHost(conn.OrgService, conn.EnvironmentHost),
                tool: "manage_admin",
                resource: "connection_ref",
                action: "delete",
                objectId: entity.Id,
                objectName: logicalName,
                undoSupported: true,
                suffixWithExt: "delete.connectionref.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    connectionReference = FormatConnectionRef(entity)
                });

            await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting connection reference '{logicalName}' from Dataverse...", cancellationToken).ConfigureAwait(false);

            using (progress.StartHeartbeat($"Deleting connection reference '{logicalName}'", 85, 100))
            {
                DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, "connectionreference", entity.Id);
            }

            await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted connection reference '{logicalName}'.", cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Deleted connection reference '{logicalName}' ({entity.Id:D}). Backup: {backupPath}",
                new
                {
                    action = "delete",
                    status = "deleted",
                    id = entity.Id,
                    logicalName,
                    displayName,
                    backupPath
                });
        }

        private static async Task<CallToolResult> HandleUndoAsync(
            ConnectionBundle conn,
            string? solutionName,
            McpPayload payload,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var backupPathInput = payload.GetNullableString("backup_path");
            if (string.IsNullOrWhiteSpace(backupPathInput))
                return McpToolResults.Error("payload.backup_path is required for connection_ref undo.",
                    "Pass the .connectionref.json backup path returned by a previous delete.");

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var currentHost = McpUndoPipeline.ResolveHost(conn.OrgService, conn.EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                workspace,
                expectedResource: "connection_ref",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".connectionref.json");
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "connectionReference", out var crEl) ||
                crEl.ValueKind != System.Text.Json.JsonValueKind.Object)
                return McpToolResults.Error($"Backup file '{loaded.ResolvedPath}' is missing 'connectionReference' object.");

            var backupId = McpUndoPipeline.GetGuid(crEl, "id") ?? Guid.Empty;
            var logicalName = McpUndoPipeline.GetString(crEl, "logicalName");
            var displayName = McpUndoPipeline.GetString(crEl, "displayName") ?? logicalName;
            var connectorId = McpUndoPipeline.GetString(crEl, "connectorId");
            var connectionId = McpUndoPipeline.GetString(crEl, "connectionId");
            var description = McpUndoPipeline.GetString(crEl, "description");

            if (string.IsNullOrWhiteSpace(logicalName) || string.IsNullOrWhiteSpace(connectorId))
                return McpToolResults.Error($"Backup file '{loaded.ResolvedPath}' is missing required logicalName or connectorId.");

            string? resolvedSolution = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(conn.OrgService, solutionName.Trim(), requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return McpToolResults.Error(sol.Error.Split("\r\n")[0]);
                resolvedSolution = sol.UniqueName;
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would UNDO delete (re-create) connection reference '{logicalName}' ({backupId:D}, connector='{connectorId}') from '{loaded.ResolvedPath}'.",
                    new { action = "undo", status = "not_executed", id = backupId, logicalName, displayName, connectorId, connectionId, restoredFromBackup = loaded.ResolvedPath });

            cancellationToken.ThrowIfCancellationRequested();
            var crEntity = new Entity("connectionreference")
            {
                ["connectionreferencelogicalname"] = logicalName,
                ["connectionreferencedisplayname"] = displayName ?? logicalName,
                ["connectorid"] = connectorId
            };
            if (!string.IsNullOrWhiteSpace(connectionId)) crEntity["connectionid"] = connectionId;
            if (!string.IsNullOrEmpty(description)) crEntity["description"] = description;

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                conn.Context, conn.OrgService, crEntity, backupId,
                out var reusedOriginalGuid, out var fallbackWarning);

            bool? addedToSolution = null;
            if (!string.IsNullOrWhiteSpace(resolvedSolution))
            {
                var compType = McpDeletePipeline.TryResolveDynamicComponentType(conn.OrgService, "connectionreference");
                if (compType.HasValue)
                    addedToSolution = SolutionComponentCreateHelper.AddExistingComponent(conn.Context, conn.OrgService, createdId, compType.Value, resolvedSolution).IsAddToSolution;
            }

            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdId:D}) preserved"
                : $"assigned NEW ID ({createdId:D}; original {backupId:D} fallback)";
            return McpToolResults.Success(
                $"Undid delete — re-created connection reference '{logicalName}' ({guidSummary}) from '{loaded.ResolvedPath}'.",
                new
                {
                    action = "undo",
                    status = "undone",
                    id = createdId,
                    originalId = backupId,
                    reusedOriginalGuid,
                    fallbackWarning,
                    logicalName,
                    displayName,
                    connectorId,
                    connectionId,
                    isAddToSolution = addedToSolution,
                    restoredFromBackup = loaded.ResolvedPath
                });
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
