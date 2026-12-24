#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    /// <summary>
    /// DEVKIT-QUEUE-001 (L435.5 / L549.1 &amp; L435.6 / L550.1):
    /// Queue item lifecycle (<c>add_to_queue</c>, <c>pick_from_queue</c>/<c>pick</c>,
    /// <c>release_to_queue</c>/<c>release</c>, <c>route_to_queue</c>/<c>route</c>) and
    /// record-level Access Team membership (<c>add_to_access_team</c>) for
    /// <c>manage_data(resource='record')</c>.
    /// Preserves existing <see cref="RecordMembershipRemoval"/> removal flows untouched.
    /// </summary>
    internal static class RecordQueueAndAccessTeamOperations
    {
        private const int QueueViewTypePrivate = 1;
        private const int TeamTypeAccess = 1;
        private const int StateInactive = 1;

        internal static readonly string[] AddToQueuePayloadKeys =
        [
            "destination_queue_id",
            "queue_id",
            "source_queue_id"
        ];

        internal static readonly string[] PickFromQueuePayloadKeys =
        [
            "queue_item_id",
            "worker_id",
            "worker_type",
            "remove_queue_item"
        ];

        internal static readonly string[] ReleaseToQueuePayloadKeys =
        [
            "queue_item_id"
        ];

        internal static readonly string[] RouteToQueuePayloadKeys =
        [
            "queue_item_id",
            "endpoint_id",
            "endpoint_type",
            "destination_queue_id",
            "queue_id",
            "user_id",
            "team_id"
        ];

        internal static readonly string[] AddToAccessTeamPayloadKeys =
        [
            "user_id",
            "team_template_id"
        ];

        internal static Task<CallToolResult> ExecuteAsync(
            ConnectionBundle conn,
            string action,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var normalized = action?.Trim().ToLowerInvariant() ?? "";
            return normalized switch
            {
                "add_to_queue" => AddToQueueAsync(conn, entityName, recordId, payload, cancellationToken),
                "pick_from_queue" or "pick" => PickFromQueueAsync(conn, entityName, recordId, payload, cancellationToken),
                "release_to_queue" or "release" => ReleaseToQueueAsync(conn, entityName, recordId, payload, cancellationToken),
                "route_to_queue" or "route" => RouteToQueueAsync(conn, entityName, recordId, payload, cancellationToken),
                "add_to_access_team" => AddToAccessTeamAsync(conn, entityName, recordId, payload, cancellationToken),
                _ => Task.FromResult(McpToolResults.Error(
                    $"Unsupported queue/access-team record action '{action}'.",
                    "Valid actions: 'add_to_queue', 'pick_from_queue' (alias 'pick'), 'release_to_queue' (alias 'release'), 'route_to_queue' (alias 'route'), 'add_to_access_team'."))
            };
        }

        // ─────────────────────────────────────────────────────────────────────────
        // L435.5 / L549.1 — add_to_queue (AddToQueueRequest)
        // ─────────────────────────────────────────────────────────────────────────
        internal static Task<CallToolResult> AddToQueueAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(entityName))
                    return Task.FromResult(McpToolResults.Error("entity_name is required for add_to_queue."));
                if (!Guid.TryParse(recordId?.Trim(), out var targetId) || targetId == Guid.Empty)
                    return Task.FromResult(McpToolResults.Error("record_id must be a non-empty GUID for add_to_queue."));

                if (!TryResolveDestinationQueueId(payload, out var destQueueId, out var destErr))
                    return Task.FromResult(destErr!);

                Guid? sourceQueueId = null;
                var rawSource = payload.GetNullableString("source_queue_id")?.Trim();
                if (!string.IsNullOrEmpty(rawSource))
                {
                    if (!Guid.TryParse(rawSource, out var parsedSource) || parsedSource == Guid.Empty)
                        return Task.FromResult(McpToolResults.Error("payload.source_queue_id must be a non-empty Queue GUID when provided."));
                    if (parsedSource == destQueueId)
                        return Task.FromResult(McpToolResults.Error("payload.source_queue_id and destination_queue_id must differ when moving between queues."));
                    sourceQueueId = parsedSource;
                }

                var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_data(resource='record')");
                if (!resolved.IsSuccess)
                    return Task.FromResult(McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found."));
                var logicalName = resolved.Value.LogicalName;

                var record = TryRetrieve(conn.OrgService, logicalName, targetId, new ColumnSet(false));
                if (record == null)
                    return Task.FromResult(McpToolResults.Error($"No '{logicalName}' record found with ID '{targetId:D}'."));

                var destQueue = TryRetrieve(conn.OrgService, "queue", destQueueId, new ColumnSet("name", "queueviewtype", "statecode", "ownerid"));
                if (destQueue == null)
                    return Task.FromResult(McpToolResults.Error($"Destination queue '{destQueueId:D}' was not found."));

                var destQueueName = destQueue.GetAttributeValue<string>("name") ?? destQueueId.ToString("D");
                var destState = destQueue.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0;
                if (destState == StateInactive)
                    return Task.FromResult(McpToolResults.Error(
                        $"Destination queue '{destQueueName}' ({destQueueId:D}) is inactive.",
                        "Activate the destination queue or choose an active queue.",
                        new { errorKind = "inactive_queue", destinationQueueId = destQueueId.ToString("D") }));

                var queueViewType = destQueue.GetAttributeValue<OptionSetValue>("queueviewtype")?.Value ?? 0;
                if (queueViewType == QueueViewTypePrivate)
                {
                    var accessError = VerifyPrivateQueueAccess(conn.OrgService, destQueue, destQueueName);
                    if (accessError != null)
                        return Task.FromResult(accessError);
                }

                string? sourceQueueName = null;
                if (sourceQueueId.HasValue)
                {
                    var srcQueue = TryRetrieve(conn.OrgService, "queue", sourceQueueId.Value, new ColumnSet("name"));
                    if (srcQueue == null)
                        return Task.FromResult(McpToolResults.Error($"Source queue '{sourceQueueId.Value:D}' was not found."));
                    sourceQueueName = srcQueue.GetAttributeValue<string>("name") ?? sourceQueueId.Value.ToString("D");
                }

                var viewLabel = queueViewType == QueueViewTypePrivate ? "Private" : "Public";
                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    var moveText = sourceQueueId.HasValue
                        ? $" (moving from queue '{sourceQueueName}' {sourceQueueId.Value:D})"
                        : "";
                    return Task.FromResult(McpToolResults.DryRun(
                        $"Would add '{logicalName}' record {targetId:D} to {viewLabel} queue '{destQueueName}' ({destQueueId:D}){moveText} in '{conn.EnvFolderName}'.",
                        new
                        {
                            action = "add_to_queue",
                            status = "not_executed",
                            dryRun = true,
                            entity = logicalName,
                            recordId = targetId.ToString("D"),
                            destinationQueueId = destQueueId.ToString("D"),
                            destinationQueueName = destQueueName,
                            queueViewType = viewLabel,
                            sourceQueueId = sourceQueueId?.ToString("D"),
                            sourceQueueName
                        }));
                }

                cancellationToken.ThrowIfCancellationRequested();
                var request = new AddToQueueRequest
                {
                    Target = new EntityReference(logicalName, targetId),
                    DestinationQueueId = destQueueId
                };
                if (sourceQueueId.HasValue)
                    request.SourceQueueId = sourceQueueId.Value;

                var response = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, request);
                var queueItemId = ExtractGuidResult(response, "QueueItemId");

                Entity? readBack = queueItemId != Guid.Empty
                    ? TryRetrieve(conn.OrgService, "queueitem", queueItemId, new ColumnSet("title", "queueid", "objectid", "workerid", "enteredon"))
                    : null;
                var workerRef = readBack?.GetAttributeValue<EntityReference>("workerid");
                var title = readBack?.GetAttributeValue<string>("title");

                return Task.FromResult(McpToolResults.Success(
                    $"Added '{logicalName}' record {targetId:D} to queue '{destQueueName}' ({destQueueId:D}){(queueItemId != Guid.Empty ? $" as queueitem {queueItemId:D}" : "")}.",
                    new
                    {
                        action = "add_to_queue",
                        status = "added",
                        queueItemId = queueItemId != Guid.Empty ? queueItemId.ToString("D") : null,
                        title,
                        entity = logicalName,
                        recordId = targetId.ToString("D"),
                        destinationQueueId = destQueueId.ToString("D"),
                        destinationQueueName = destQueueName,
                        queueViewType = viewLabel,
                        sourceQueueId = sourceQueueId?.ToString("D"),
                        sourceQueueName,
                        workerId = workerRef?.Id.ToString("D"),
                        workerName = workerRef?.Name
                    }));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Task.FromResult(McpToolResults.ThrowExceptionFriendly(ex));
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // L435.5 / L549.1 — pick_from_queue / pick (PickFromQueueRequest)
        // ─────────────────────────────────────────────────────────────────────────
        internal static Task<CallToolResult> PickFromQueueAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(entityName) && !string.Equals(entityName.Trim(), "queueitem", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(McpToolResults.Error(
                        $"pick_from_queue operates on 'queueitem' records (got entity_name='{entityName.Trim()}').",
                        "Pass the queueitem GUID in record_id (or payload.queue_item_id) and omit entity_name or set entity_name='queueitem'."));

                if (!TryResolveQueueItemId(recordId, payload, "pick_from_queue", out var queueItemId, out var idError))
                    return Task.FromResult(idError!);

                var rawWorkerId = payload.GetNullableString("worker_id")?.Trim();
                if (!Guid.TryParse(rawWorkerId, out var workerId) || workerId == Guid.Empty)
                    return Task.FromResult(McpToolResults.Error("payload.worker_id must be a non-empty SystemUser or Team GUID for pick_from_queue."));

                var workerType = (payload.GetNullableString("worker_type")?.Trim() ?? "systemuser").ToLowerInvariant();
                if (workerType is not ("systemuser" or "team"))
                    return Task.FromResult(McpToolResults.Error("payload.worker_type must be 'systemuser' (default) or 'team'."));

                bool removeQueueItem;
                try
                {
                    removeQueueItem = payload.GetBool("remove_queue_item", false);
                }
                catch (ArgumentException ex)
                {
                    return Task.FromResult(McpToolResults.Error(ex.Message, "payload.remove_queue_item must be a boolean (default false)."));
                }

                var item = TryRetrieve(conn.OrgService, "queueitem", queueItemId, new ColumnSet("title", "queueid", "objectid", "workerid", "statecode"));
                if (item == null)
                    return Task.FromResult(McpToolResults.Error($"Queue item '{queueItemId:D}' was not found."));

                var itemState = item.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0;
                if (itemState == StateInactive)
                    return Task.FromResult(McpToolResults.Error(
                        $"Queue item '{queueItemId:D}' is inactive and cannot be picked.",
                        details: new { errorKind = "inactive_queue_item", queueItemId = queueItemId.ToString("D") }));

                var title = item.GetAttributeValue<string>("title");
                var queueRef = item.GetAttributeValue<EntityReference>("queueid");
                var objRef = item.GetAttributeValue<EntityReference>("objectid");
                var existingWorker = item.GetAttributeValue<EntityReference>("workerid");

                // Concurrent pick conflict guard: if another worker already holds this item, fail with 0 writes.
                if (existingWorker != null && existingWorker.Id != Guid.Empty)
                {
                    if (existingWorker.Id != workerId)
                    {
                        var holderLabel = string.IsNullOrWhiteSpace(existingWorker.Name)
                            ? $"{existingWorker.LogicalName} '{existingWorker.Id:D}'"
                            : $"'{existingWorker.Name}' ({existingWorker.LogicalName} {existingWorker.Id:D})";
                        return Task.FromResult(McpToolResults.Error(
                            $"Concurrent pick conflict: queue item '{queueItemId:D}' is already worked by {holderLabel}.",
                            "Release the queue item first with action='release_to_queue' before another worker picks it.",
                            new
                            {
                                errorKind = "concurrent_pick_conflict",
                                queueItemId = queueItemId.ToString("D"),
                                currentWorkerId = existingWorker.Id.ToString("D"),
                                currentWorkerType = existingWorker.LogicalName,
                                currentWorkerName = existingWorker.Name,
                                requestedWorkerId = workerId.ToString("D"),
                                requestedWorkerType = workerType
                            }));
                    }

                    if (!removeQueueItem)
                    {
                        return Task.FromResult(McpToolResults.Success(
                            $"Queue item '{queueItemId:D}' is already picked by worker {workerId:D}; no changes made.",
                            new
                            {
                                action = "pick_from_queue",
                                status = "already_picked",
                                executed = false,
                                queueItemId = queueItemId.ToString("D"),
                                title,
                                queueId = queueRef?.Id.ToString("D"),
                                queueName = queueRef?.Name,
                                objectLogicalName = objRef?.LogicalName,
                                objectId = objRef?.Id.ToString("D"),
                                workerId = existingWorker.Id.ToString("D"),
                                workerType = existingWorker.LogicalName,
                                workerName = existingWorker.Name,
                                removeQueueItem = false,
                                itemRemoved = false
                            }));
                    }
                }

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return Task.FromResult(McpToolResults.DryRun(
                        $"Would pick queue item '{queueItemId:D}' for {workerType} {workerId:D} (RemoveQueueItem={removeQueueItem}) in '{conn.EnvFolderName}'.",
                        new
                        {
                            action = "pick_from_queue",
                            status = "not_executed",
                            dryRun = true,
                            queueItemId = queueItemId.ToString("D"),
                            title,
                            queueId = queueRef?.Id.ToString("D"),
                            queueName = queueRef?.Name,
                            objectLogicalName = objRef?.LogicalName,
                            objectId = objRef?.Id.ToString("D"),
                            workerId = workerId.ToString("D"),
                            workerType,
                            removeQueueItem
                        }));
                }

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new PickFromQueueRequest
                {
                    QueueItemId = queueItemId,
                    WorkerId = workerId,
                    RemoveQueueItem = removeQueueItem
                });

                // Post-readback: record removed status when RemoveQueueItem=true; otherwise read back workerid. Never auto-repick.
                if (removeQueueItem)
                {
                    return Task.FromResult(McpToolResults.Success(
                        $"Picked queue item '{queueItemId:D}' for {workerType} {workerId:D} and removed it from the queue.",
                        new
                        {
                            action = "pick_from_queue",
                            status = "picked_and_removed",
                            queueItemId = queueItemId.ToString("D"),
                            title,
                            queueId = queueRef?.Id.ToString("D"),
                            queueName = queueRef?.Name,
                            objectLogicalName = objRef?.LogicalName,
                            objectId = objRef?.Id.ToString("D"),
                            workerId = workerId.ToString("D"),
                            workerType,
                            removeQueueItem = true,
                            itemRemoved = true
                        }));
                }

                var afterPick = TryRetrieve(conn.OrgService, "queueitem", queueItemId, new ColumnSet("title", "queueid", "objectid", "workerid"));
                var observedWorker = afterPick?.GetAttributeValue<EntityReference>("workerid");
                var observedWorkerId = observedWorker?.Id ?? workerId;
                var observedWorkerType = observedWorker?.LogicalName ?? workerType;

                return Task.FromResult(McpToolResults.Success(
                    $"Picked queue item '{queueItemId:D}' for {observedWorkerType} {observedWorkerId:D}.",
                    new
                    {
                        action = "pick_from_queue",
                        status = "picked",
                        queueItemId = queueItemId.ToString("D"),
                        title = afterPick?.GetAttributeValue<string>("title") ?? title,
                        queueId = (afterPick?.GetAttributeValue<EntityReference>("queueid") ?? queueRef)?.Id.ToString("D"),
                        queueName = (afterPick?.GetAttributeValue<EntityReference>("queueid") ?? queueRef)?.Name,
                        objectLogicalName = (afterPick?.GetAttributeValue<EntityReference>("objectid") ?? objRef)?.LogicalName,
                        objectId = (afterPick?.GetAttributeValue<EntityReference>("objectid") ?? objRef)?.Id.ToString("D"),
                        workerId = observedWorkerId.ToString("D"),
                        workerType = observedWorkerType,
                        workerName = observedWorker?.Name,
                        removeQueueItem = false,
                        itemRemoved = false
                    }));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Task.FromResult(McpToolResults.ThrowExceptionFriendly(ex));
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // L435.5 / L549.1 — release_to_queue / release (ReleaseToQueueRequest)
        // ─────────────────────────────────────────────────────────────────────────
        internal static Task<CallToolResult> ReleaseToQueueAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(entityName) && !string.Equals(entityName.Trim(), "queueitem", StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(McpToolResults.Error(
                        $"release_to_queue operates on 'queueitem' records (got entity_name='{entityName.Trim()}').",
                        "Pass the queueitem GUID in record_id (or payload.queue_item_id) and omit entity_name or set entity_name='queueitem'."));

                if (!TryResolveQueueItemId(recordId, payload, "release_to_queue", out var queueItemId, out var idError))
                    return Task.FromResult(idError!);

                var item = TryRetrieve(conn.OrgService, "queueitem", queueItemId, new ColumnSet("title", "queueid", "objectid", "workerid", "statecode"));
                if (item == null)
                    return Task.FromResult(McpToolResults.Error($"Queue item '{queueItemId:D}' was not found."));

                var title = item.GetAttributeValue<string>("title");
                var queueRef = item.GetAttributeValue<EntityReference>("queueid");
                var objRef = item.GetAttributeValue<EntityReference>("objectid");
                var previousWorker = item.GetAttributeValue<EntityReference>("workerid");

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return Task.FromResult(McpToolResults.DryRun(
                        $"Would release queue item '{queueItemId:D}' back to queue '{queueRef?.Name ?? queueRef?.Id.ToString("D") ?? "unknown"}' in '{conn.EnvFolderName}'.",
                        new
                        {
                            action = "release_to_queue",
                            status = "not_executed",
                            dryRun = true,
                            queueItemId = queueItemId.ToString("D"),
                            title,
                            queueId = queueRef?.Id.ToString("D"),
                            queueName = queueRef?.Name,
                            previousWorkerId = previousWorker?.Id.ToString("D"),
                            previousWorkerName = previousWorker?.Name
                        }));
                }

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new ReleaseToQueueRequest
                {
                    QueueItemId = queueItemId
                });

                var afterRelease = TryRetrieve(conn.OrgService, "queueitem", queueItemId, new ColumnSet("title", "queueid", "objectid", "workerid"));
                var currentWorker = afterRelease?.GetAttributeValue<EntityReference>("workerid");
                var workerCleared = currentWorker == null || currentWorker.Id == Guid.Empty;

                return Task.FromResult(McpToolResults.Success(
                    $"Released queue item '{queueItemId:D}' back to queue (workerCleared={workerCleared}).",
                    new
                    {
                        action = "release_to_queue",
                        status = "released",
                        queueItemId = queueItemId.ToString("D"),
                        title = afterRelease?.GetAttributeValue<string>("title") ?? title,
                        queueId = (afterRelease?.GetAttributeValue<EntityReference>("queueid") ?? queueRef)?.Id.ToString("D"),
                        queueName = (afterRelease?.GetAttributeValue<EntityReference>("queueid") ?? queueRef)?.Name,
                        objectLogicalName = (afterRelease?.GetAttributeValue<EntityReference>("objectid") ?? objRef)?.LogicalName,
                        objectId = (afterRelease?.GetAttributeValue<EntityReference>("objectid") ?? objRef)?.Id.ToString("D"),
                        previousWorkerId = previousWorker?.Id.ToString("D"),
                        previousWorkerName = previousWorker?.Name,
                        workerId = workerCleared ? null : currentWorker!.Id.ToString("D"),
                        workerCleared
                    }));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Task.FromResult(McpToolResults.ThrowExceptionFriendly(ex));
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // L435.5 / L549.1 — route_to_queue / route (RouteToRequest)
        // ─────────────────────────────────────────────────────────────────────────
        internal static Task<CallToolResult> RouteToQueueAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!TryResolveRouteEndpoint(payload, out var endpointId, out var endpointType, out var endpointErr))
                    return Task.FromResult(endpointErr!);

                Guid queueItemId;
                string targetLogicalName;
                Guid targetId;
                if (string.IsNullOrWhiteSpace(entityName) || string.Equals(entityName.Trim(), "queueitem", StringComparison.OrdinalIgnoreCase))
                {
                    targetLogicalName = "queueitem";
                    if (!TryResolveQueueItemId(recordId, payload, "route_to_queue", out queueItemId, out var qidErr))
                        return Task.FromResult(qidErr!);
                    targetId = queueItemId;

                    var queueItem = TryRetrieve(conn.OrgService, "queueitem", queueItemId, new ColumnSet("title", "queueid", "objectid", "statecode"));
                    if (queueItem == null)
                        return Task.FromResult(McpToolResults.Error($"Queue item '{queueItemId:D}' was not found."));
                    if ((queueItem.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == StateInactive)
                        return Task.FromResult(McpToolResults.Error(
                            $"Queue item '{queueItemId:D}' is inactive and cannot be routed.",
                            details: new { errorKind = "inactive_queue_item", queueItemId = queueItemId.ToString("D") }));
                }
                else
                {
                    if (!Guid.TryParse(recordId?.Trim(), out targetId) || targetId == Guid.Empty)
                        return Task.FromResult(McpToolResults.Error("record_id must be a non-empty GUID for route_to_queue."));

                    var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_data(resource='record')");
                    if (!resolved.IsSuccess)
                        return Task.FromResult(McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found."));
                    targetLogicalName = resolved.Value.LogicalName;

                    var targetRecord = TryRetrieve(conn.OrgService, targetLogicalName, targetId, new ColumnSet(false));
                    if (targetRecord == null)
                        return Task.FromResult(McpToolResults.Error($"No '{targetLogicalName}' record found with ID '{targetId:D}'."));

                    var rawExplicitItemId = payload.GetNullableString("queue_item_id")?.Trim();
                    if (!string.IsNullOrEmpty(rawExplicitItemId))
                    {
                        if (!Guid.TryParse(rawExplicitItemId, out queueItemId) || queueItemId == Guid.Empty)
                            return Task.FromResult(McpToolResults.Error("payload.queue_item_id must be a non-empty GUID when provided."));
                    }
                    else
                    {
                        var qiQuery = new QueryExpression("queueitem")
                        {
                            ColumnSet = new ColumnSet("queueitemid"),
                            TopCount = 1
                        };
                        qiQuery.Criteria.AddCondition("objectid", ConditionOperator.Equal, targetId);
                        qiQuery.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
                        var qi = conn.OrgService.RetrieveMultiple(qiQuery)?.Entities?.FirstOrDefault();
                        if (qi == null || qi.Id == Guid.Empty)
                            return Task.FromResult(McpToolResults.Error(
                                $"No active queueitem found for '{targetLogicalName}' record '{targetId:D}'.",
                                "Add the record to a queue first with action='add_to_queue', or pass the queueitem GUID directly."));
                        queueItemId = qi.Id;
                    }
                }

                var endpointCols = endpointType == "queue"
                    ? new ColumnSet("name", "queueviewtype", "statecode", "ownerid")
                    : endpointType == "systemuser"
                        ? new ColumnSet("fullname", "isdisabled")
                        : new ColumnSet("name");
                var endpoint = TryRetrieve(conn.OrgService, endpointType, endpointId, endpointCols);
                if (endpoint == null)
                    return Task.FromResult(McpToolResults.Error($"Destination {endpointType} '{endpointId:D}' was not found."));

                var endpointName = endpointType == "systemuser"
                    ? (endpoint.GetAttributeValue<string>("fullname") ?? endpointId.ToString("D"))
                    : (endpoint.GetAttributeValue<string>("name") ?? endpointId.ToString("D"));

                if (endpointType == "queue")
                {
                    var state = endpoint.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0;
                    if (state == StateInactive)
                        return Task.FromResult(McpToolResults.Error(
                            $"Destination queue '{endpointName}' ({endpointId:D}) is inactive.",
                            details: new { errorKind = "inactive_queue", endpointId = endpointId.ToString("D") }));

                    var viewType = endpoint.GetAttributeValue<OptionSetValue>("queueviewtype")?.Value ?? 0;
                    if (viewType == QueueViewTypePrivate)
                    {
                        var accessErr = VerifyPrivateQueueAccess(conn.OrgService, endpoint, endpointName);
                        if (accessErr != null)
                            return Task.FromResult(accessErr);
                    }
                }
                else if (endpointType == "systemuser" && endpoint.GetAttributeValue<bool?>("isdisabled") == true)
                {
                    return Task.FromResult(McpToolResults.Error(
                        $"Destination user '{endpointName}' ({endpointId:D}) is disabled.",
                        details: new { errorKind = "disabled_user", endpointId = endpointId.ToString("D") }));
                }

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return Task.FromResult(McpToolResults.DryRun(
                        $"Would route queueitem {queueItemId:D} to {endpointType} '{endpointName}' ({endpointId:D}) in '{conn.EnvFolderName}'.",
                        new
                        {
                            action = "route_to_queue",
                            status = "not_executed",
                            dryRun = true,
                            queueItemId = queueItemId.ToString("D"),
                            entity = targetLogicalName,
                            recordId = targetId.ToString("D"),
                            endpointId = endpointId.ToString("D"),
                            endpointType,
                            endpointName
                        }));
                }

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new RouteToRequest
                {
                    QueueItemId = queueItemId,
                    Target = new EntityReference(endpointType, endpointId)
                });

                return Task.FromResult(McpToolResults.Success(
                    $"Routed queueitem {queueItemId:D} to {endpointType} '{endpointName}' ({endpointId:D}).",
                    new
                    {
                        action = "route_to_queue",
                        status = "routed",
                        queueItemId = queueItemId.ToString("D"),
                        entity = targetLogicalName,
                        recordId = targetId.ToString("D"),
                        endpointId = endpointId.ToString("D"),
                        endpointType,
                        endpointName
                    }));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Task.FromResult(McpToolResults.ThrowExceptionFriendly(ex));
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // L435.6 / L550.1 — add_to_access_team (AddUserToRecordTeamRequest)
        // ─────────────────────────────────────────────────────────────────────────
        internal static Task<CallToolResult> AddToAccessTeamAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(entityName))
                    return Task.FromResult(McpToolResults.Error("entity_name is required for add_to_access_team."));
                if (!Guid.TryParse(recordId?.Trim(), out var targetId) || targetId == Guid.Empty)
                    return Task.FromResult(McpToolResults.Error("record_id must be a non-empty GUID for add_to_access_team."));

                var rawUserId = payload.GetNullableString("user_id")?.Trim();
                if (!Guid.TryParse(rawUserId, out var userId) || userId == Guid.Empty)
                    return Task.FromResult(McpToolResults.Error("payload.user_id must be a non-empty SystemUser GUID for add_to_access_team."));

                var rawTemplateId = payload.GetNullableString("team_template_id")?.Trim();
                if (!Guid.TryParse(rawTemplateId, out var templateId) || templateId == Guid.Empty)
                    return Task.FromResult(McpToolResults.Error("payload.team_template_id must be a non-empty TeamTemplate GUID for add_to_access_team."));

                var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_data(resource='record')");
                if (!resolved.IsSuccess)
                    return Task.FromResult(McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found."));
                var entityMeta = EnsureAccessTeamMetadata(conn.OrgService, resolved.Value);
                var logicalName = entityMeta.LogicalName;

                if (entityMeta.AutoCreateAccessTeams != true)
                {
                    return Task.FromResult(McpToolResults.Error(
                        $"Table '{logicalName}' does not have AutoCreateAccessTeams enabled.",
                        "Enable Access Teams on the table schema before adding users to record-level access teams.",
                        new { errorKind = "access_teams_not_enabled", entity = logicalName }));
                }

                if (!entityMeta.ObjectTypeCode.HasValue || entityMeta.ObjectTypeCode.Value <= 0)
                {
                    return Task.FromResult(McpToolResults.Error(
                        $"Could not determine ObjectTypeCode for table '{logicalName}'.",
                        details: new { errorKind = "missing_object_type_code", entity = logicalName }));
                }

                var record = TryRetrieve(conn.OrgService, logicalName, targetId, new ColumnSet(false));
                if (record == null)
                    return Task.FromResult(McpToolResults.Error($"No '{logicalName}' record found with ID '{targetId:D}'."));

                var template = TryRetrieve(conn.OrgService, "teamtemplate", templateId, new ColumnSet("teamtemplatename", "objecttypecode", "defaultaccessrightsmask"));
                if (template == null)
                    return Task.FromResult(McpToolResults.Error($"TeamTemplate '{templateId:D}' was not found."));

                var templateName = template.GetAttributeValue<string>("teamtemplatename") ?? templateId.ToString("D");
                var templateOtc = template.GetAttributeValue<int?>("objecttypecode");
                if (!templateOtc.HasValue || templateOtc.Value != entityMeta.ObjectTypeCode.Value)
                {
                    return Task.FromResult(McpToolResults.Error(
                        $"TeamTemplate '{templateName}' ({templateId:D}) targets ObjectTypeCode {templateOtc?.ToString() ?? "(unknown)"}, which does not match table '{logicalName}' (ObjectTypeCode {entityMeta.ObjectTypeCode.Value}).",
                        "Use a TeamTemplate whose objecttypecode matches the target table.",
                        new
                        {
                            errorKind = "template_entity_mismatch",
                            entity = logicalName,
                            entityObjectTypeCode = entityMeta.ObjectTypeCode.Value,
                            teamTemplateId = templateId.ToString("D"),
                            templateObjectTypeCode = templateOtc
                        }));
                }

                var user = TryRetrieve(conn.OrgService, "systemuser", userId, new ColumnSet("fullname", "isdisabled"));
                if (user == null)
                    return Task.FromResult(McpToolResults.Error($"SystemUser '{userId:D}' was not found."));
                if (user.GetAttributeValue<bool?>("isdisabled") == true)
                    return Task.FromResult(McpToolResults.Error(
                        $"SystemUser '{userId:D}' is disabled and cannot be added to an access team.",
                        details: new { errorKind = "disabled_user", userId = userId.ToString("D") }));

                var existingTeamId = FindRecordAccessTeamId(conn.OrgService, targetId, templateId);
                if (existingTeamId.HasValue && IsUserInTeam(conn.OrgService, existingTeamId.Value, userId))
                {
                    return Task.FromResult(McpToolResults.Success(
                        $"User {userId:D} is already a member of Access Team '{templateName}' ({templateId:D}) on '{logicalName}' record {targetId:D}; no redundant link created.",
                        new
                        {
                            action = "add_to_access_team",
                            status = "already_member",
                            executed = false,
                            alreadyMember = true,
                            entity = logicalName,
                            recordId = targetId.ToString("D"),
                            userId = userId.ToString("D"),
                            teamTemplateId = templateId.ToString("D"),
                            teamTemplateName = templateName,
                            accessTeamId = existingTeamId.Value.ToString("D"),
                            grantsOwnerTeamRights = false
                        }));
                }

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return Task.FromResult(McpToolResults.DryRun(
                        $"Would add user {userId:D} to Access Team '{templateName}' ({templateId:D}) on '{logicalName}' record {targetId:D} in '{conn.EnvFolderName}' (record access team only; no owner team rights granted).",
                        new
                        {
                            action = "add_to_access_team",
                            status = "not_executed",
                            dryRun = true,
                            entity = logicalName,
                            recordId = targetId.ToString("D"),
                            userId = userId.ToString("D"),
                            teamTemplateId = templateId.ToString("D"),
                            teamTemplateName = templateName,
                            grantsOwnerTeamRights = false
                        }));
                }

                cancellationToken.ThrowIfCancellationRequested();
                var response = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new AddUserToRecordTeamRequest
                {
                    Record = new EntityReference(logicalName, targetId),
                    TeamTemplateId = templateId,
                    SystemUserId = userId
                });

                var accessTeamId = ExtractGuidResult(response, "AccessTeamId");
                if (accessTeamId == Guid.Empty)
                    accessTeamId = FindRecordAccessTeamId(conn.OrgService, targetId, templateId) ?? Guid.Empty;

                return Task.FromResult(McpToolResults.Success(
                    $"Added user {userId:D} to Access Team '{templateName}' ({templateId:D}) on '{logicalName}' record {targetId:D}.",
                    new
                    {
                        action = "add_to_access_team",
                        status = "added",
                        alreadyMember = false,
                        entity = logicalName,
                        recordId = targetId.ToString("D"),
                        userId = userId.ToString("D"),
                        teamTemplateId = templateId.ToString("D"),
                        teamTemplateName = templateName,
                        accessTeamId = accessTeamId != Guid.Empty ? accessTeamId.ToString("D") : null,
                        grantsOwnerTeamRights = false
                    }));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Task.FromResult(McpToolResults.ThrowExceptionFriendly(ex));
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────────

        private static bool TryResolveDestinationQueueId(McpPayload payload, out Guid queueId, out CallToolResult? error)
        {
            queueId = Guid.Empty;
            error = null;
            var rawDest = payload.GetNullableString("destination_queue_id")?.Trim();
            var rawQueue = payload.GetNullableString("queue_id")?.Trim();
            if (!string.IsNullOrEmpty(rawDest) && !string.IsNullOrEmpty(rawQueue) &&
                !string.Equals(rawDest, rawQueue, StringComparison.OrdinalIgnoreCase))
            {
                error = McpToolResults.Error("payload.destination_queue_id and payload.queue_id must match when both are provided.");
                return false;
            }
            var raw = !string.IsNullOrEmpty(rawDest) ? rawDest : rawQueue;
            if (!Guid.TryParse(raw, out queueId) || queueId == Guid.Empty)
            {
                error = McpToolResults.Error("payload.destination_queue_id must be a non-empty Queue GUID for add_to_queue.");
                return false;
            }
            return true;
        }

        private static bool TryResolveQueueItemId(string? recordId, McpPayload payload, string actionName, out Guid queueItemId, out CallToolResult? error)
        {
            queueItemId = Guid.Empty;
            error = null;
            var rawTop = recordId?.Trim();
            var rawPayload = payload.GetNullableString("queue_item_id")?.Trim();
            if (!string.IsNullOrEmpty(rawTop) && !string.IsNullOrEmpty(rawPayload) &&
                !string.Equals(rawTop, rawPayload, StringComparison.OrdinalIgnoreCase))
            {
                error = McpToolResults.Error($"Top-level record_id and payload.queue_item_id must match for {actionName}.");
                return false;
            }
            var raw = !string.IsNullOrEmpty(rawTop) ? rawTop : rawPayload;
            if (!Guid.TryParse(raw, out queueItemId) || queueItemId == Guid.Empty)
            {
                error = McpToolResults.Error($"record_id (or payload.queue_item_id) must be a non-empty queueitem GUID for {actionName}.");
                return false;
            }
            return true;
        }

        private static bool TryResolveRouteEndpoint(McpPayload payload, out Guid endpointId, out string endpointType, out CallToolResult? error)
        {
            endpointId = Guid.Empty;
            endpointType = "queue";
            error = null;

            var candidates = new List<(string Kind, string Raw)>();
            void Add(string kind, string? val)
            {
                if (!string.IsNullOrWhiteSpace(val))
                    candidates.Add((kind, val.Trim()));
            }

            var rawEndpointId = payload.GetNullableString("endpoint_id")?.Trim();
            var rawEndpointType = payload.GetNullableString("endpoint_type")?.Trim()?.ToLowerInvariant();
            if (!string.IsNullOrEmpty(rawEndpointId))
                Add(string.IsNullOrEmpty(rawEndpointType) ? "queue" : rawEndpointType, rawEndpointId);
            Add("queue", payload.GetNullableString("destination_queue_id"));
            Add("queue", payload.GetNullableString("queue_id"));
            Add("systemuser", payload.GetNullableString("user_id"));
            Add("team", payload.GetNullableString("team_id"));

            if (candidates.Count == 0)
            {
                error = McpToolResults.Error(
                    "A destination is required for route_to_queue.",
                    "Provide payload.endpoint_id (with optional endpoint_type: 'queue'|'systemuser'|'team'), or payload.destination_queue_id / payload.user_id / payload.team_id.");
                return false;
            }

            var distinct = candidates
                .Select(c => (c.Kind, c.Raw.ToLowerInvariant()))
                .Distinct()
                .ToArray();
            if (distinct.Length > 1)
            {
                error = McpToolResults.Error("Provide only one destination selector (endpoint_id, destination_queue_id, user_id, or team_id) for route_to_queue.");
                return false;
            }

            var chosen = candidates[0];
            if (chosen.Kind is not ("queue" or "systemuser" or "team"))
            {
                error = McpToolResults.Error($"Invalid endpoint_type '{chosen.Kind}'. Allowed values: 'queue', 'systemuser', 'team'.");
                return false;
            }
            if (!Guid.TryParse(chosen.Raw, out endpointId) || endpointId == Guid.Empty)
            {
                error = McpToolResults.Error("Destination endpoint ID must be a non-empty GUID for route_to_queue.");
                return false;
            }
            endpointType = chosen.Kind;
            return true;
        }

        private static CallToolResult? VerifyPrivateQueueAccess(IOrganizationService orgService, Entity queue, string queueName)
        {
            Guid currentUserId = Guid.Empty;
            try
            {
                var whoAmI = orgService.Execute(new WhoAmIRequest());
                currentUserId = ExtractGuidResult(whoAmI, "UserId");
            }
            catch
            {
                currentUserId = Guid.Empty;
            }

            if (currentUserId == Guid.Empty)
            {
                return McpToolResults.Error(
                    $"Access denied: could not verify caller membership in private queue '{queueName}' ({queue.Id:D}).",
                    "Ensure the caller is a member or owner of the private queue.",
                    new { errorKind = "private_queue_access_denied", queueId = queue.Id.ToString("D") });
            }

            var ownerRef = queue.GetAttributeValue<EntityReference>("ownerid");
            if (ownerRef != null && ownerRef.Id == currentUserId)
                return null;

            var memberQuery = new QueryExpression("queuemembership")
            {
                ColumnSet = new ColumnSet("systemuserid"),
                TopCount = 1
            };
            memberQuery.Criteria.AddCondition("queueid", ConditionOperator.Equal, queue.Id);
            memberQuery.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, currentUserId);
            var memberships = orgService.RetrieveMultiple(memberQuery);
            if (memberships?.Entities != null && memberships.Entities.Count > 0)
                return null;

            return McpToolResults.Error(
                $"Access denied: current user {currentUserId:D} is not a member of private queue '{queueName}' ({queue.Id:D}).",
                "Add the user to the private queue via manage_admin(resource='queue', action='add_member') or route to a public queue.",
                new
                {
                    errorKind = "private_queue_access_denied",
                    queueId = queue.Id.ToString("D"),
                    queueName,
                    userId = currentUserId.ToString("D")
                });
        }

        private static EntityMetadata EnsureAccessTeamMetadata(IOrganizationService orgService, EntityMetadata meta)
        {
            if (meta.AutoCreateAccessTeams.HasValue && meta.ObjectTypeCode.HasValue)
                return meta;

            try
            {
                var resp = orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = meta.LogicalName,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = true
                });
                if (resp is RetrieveEntityResponse rer && rer.EntityMetadata != null)
                    return rer.EntityMetadata;
                if (resp?.Results != null && resp.Results.Contains("EntityMetadata") && resp.Results["EntityMetadata"] is EntityMetadata em)
                    return em;
            }
            catch
            {
                // Fall back to the metadata already resolved from catalog.
            }
            return meta;
        }

        private static Guid? FindRecordAccessTeamId(IOrganizationService orgService, Guid recordId, Guid templateId)
        {
            var teamQuery = new QueryExpression("team")
            {
                ColumnSet = new ColumnSet("teamid"),
                TopCount = 1
            };
            teamQuery.Criteria.AddCondition("teamtype", ConditionOperator.Equal, TeamTypeAccess);
            teamQuery.Criteria.AddCondition("regardingobjectid", ConditionOperator.Equal, recordId);
            teamQuery.Criteria.AddCondition("teamtemplateid", ConditionOperator.Equal, templateId);
            var teams = orgService.RetrieveMultiple(teamQuery);
            var team = teams?.Entities?.FirstOrDefault();
            return team != null && team.Id != Guid.Empty ? team.Id : null;
        }

        private static bool IsUserInTeam(IOrganizationService orgService, Guid teamId, Guid userId)
        {
            var memberQuery = new QueryExpression("teammembership")
            {
                ColumnSet = new ColumnSet("systemuserid"),
                TopCount = 1
            };
            memberQuery.Criteria.AddCondition("teamid", ConditionOperator.Equal, teamId);
            memberQuery.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, userId);
            var result = orgService.RetrieveMultiple(memberQuery);
            return result?.Entities != null && result.Entities.Count > 0;
        }

        private static Entity? TryRetrieve(IOrganizationService orgService, string entityName, Guid id, ColumnSet columns)
        {
            try
            {
                return orgService.Retrieve(entityName, id, columns);
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }

        private static Guid ExtractGuidResult(OrganizationResponse? response, string key)
        {
            if (response?.Results != null && response.Results.Contains(key) && response.Results[key] is Guid g)
                return g;
            return Guid.Empty;
        }
    }
}
