#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    internal static class RecordMembershipRemoval
    {
        internal static async Task<CallToolResult> RemoveFromAccessTeamAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error("entity_name is required for remove_from_access_team.");
                if (!Guid.TryParse(recordId?.Trim(), out var targetId) || targetId == Guid.Empty)
                    return McpToolResults.Error("record_id must be a non-empty GUID for remove_from_access_team.");

                var rawUserId = payload.GetString("user_id").Trim();
                if (!Guid.TryParse(rawUserId, out var userId) || userId == Guid.Empty)
                    return McpToolResults.Error("payload.user_id must be a non-empty SystemUser GUID for remove_from_access_team.");

                var rawTemplateId = payload.GetString("team_template_id").Trim();
                if (!Guid.TryParse(rawTemplateId, out var templateId) || templateId == Guid.Empty)
                    return McpToolResults.Error("payload.team_template_id must be a non-empty TeamTemplate GUID for remove_from_access_team.");

                cancellationToken.ThrowIfCancellationRequested();

                var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_data(resource='record')");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found.");
                var logicalName = resolved.Value.LogicalName;

                Entity? record;
                try
                {
                    record = conn.OrgService.Retrieve(logicalName, targetId, new ColumnSet(false));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    record = null;
                }
                if (record == null)
                    return McpToolResults.Error($"No '{logicalName}' record found with ID '{targetId:D}'.");

                Entity? template;
                try
                {
                    template = conn.OrgService.Retrieve("teamtemplate", templateId, new ColumnSet("teamtemplatename", "objecttypecode"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    template = null;
                }
                if (template == null)
                    return McpToolResults.Error($"TeamTemplate '{templateId:D}' was not found.");

                var templateName = template.GetAttributeValue<string>("teamtemplatename") ?? templateId.ToString("D");
                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would remove user {userId:D} from Access Team '{templateName}' ({templateId:D}) on '{logicalName}' record {targetId:D} in '{envName}'.",
                        new
                        {
                            action = "remove_from_access_team",
                            status = "not_executed",
                            dryRun = true,
                            entity = logicalName,
                            recordId = targetId.ToString("D"),
                            userId = userId.ToString("D"),
                            teamTemplateId = templateId.ToString("D"),
                            teamTemplateName = templateName
                        });
                }

                var tableDisplay = resolved.Value.DisplayName?.UserLocalizedLabel?.Label;
                var tableLabel = !string.IsNullOrWhiteSpace(tableDisplay) ? tableDisplay : logicalName;
                var confirmMessage =
                    $"Remove user {userId:D} from Access Team \"{templateName}\" on {tableLabel} ({targetId:D}) in {envName}?\n" +
                    "This user will lose access granted by this team.";
                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmRemoveFromAccessTeam",
                    "Yes, remove user",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Removing user {userId:D} from Access Team '{templateName}' on '{logicalName}' {targetId:D}",
                        new
                        {
                            action = "remove_from_access_team",
                            entity = logicalName,
                            recordId = targetId.ToString("D"),
                            userId = userId.ToString("D"),
                            teamTemplateId = templateId.ToString("D")
                        });

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new RemoveUserFromRecordTeamRequest
                {
                    Record = new EntityReference(logicalName, targetId),
                    SystemUserId = userId,
                    TeamTemplateId = templateId
                });

                return McpToolResults.Success(
                    $"Removed user {userId:D} from Access Team '{templateName}' ({templateId:D}) on '{logicalName}' record {targetId:D}.",
                    new
                    {
                        action = "remove_from_access_team",
                        status = "removed",
                        entity = logicalName,
                        recordId = targetId.ToString("D"),
                        userId = userId.ToString("D"),
                        teamTemplateId = templateId.ToString("D"),
                        teamTemplateName = templateName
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

        internal static async Task<CallToolResult> RemoveFromQueueAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(entityName) && !string.Equals(entityName.Trim(), "queueitem", StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error(
                        $"remove_from_queue operates on 'queueitem' records (got entity_name='{entityName.Trim()}').",
                        "Pass the queueitem GUID in record_id and omit entity_name (or set entity_name='queueitem').");

                if (!Guid.TryParse(recordId?.Trim(), out var queueItemId) || queueItemId == Guid.Empty)
                    return McpToolResults.Error("record_id must be a non-empty queueitem GUID for remove_from_queue.");

                cancellationToken.ThrowIfCancellationRequested();

                Entity? item;
                try
                {
                    item = conn.OrgService.Retrieve("queueitem", queueItemId, new ColumnSet("title", "queueid", "objectid"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    item = null;
                }
                if (item == null)
                    return McpToolResults.Error($"Queue item '{queueItemId:D}' was not found.");

                var title = item.GetAttributeValue<string>("title");
                var queueRef = item.GetAttributeValue<EntityReference>("queueid");
                var objRef = item.GetAttributeValue<EntityReference>("objectid");
                var itemLabel = !string.IsNullOrWhiteSpace(title) ? $"'{title}' ({queueItemId:D})" : queueItemId.ToString("D");
                var queueLabel = queueRef != null ? (string.IsNullOrWhiteSpace(queueRef.Name) ? queueRef.Id.ToString("D") : $"'{queueRef.Name}' ({queueRef.Id:D})") : "unknown queue";
                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would remove queue item {itemLabel} from queue {queueLabel} in '{envName}'.",
                        new
                        {
                            action = "remove_from_queue",
                            status = "not_executed",
                            dryRun = true,
                            queueItemId = queueItemId.ToString("D"),
                            title,
                            queueId = queueRef?.Id.ToString("D"),
                            queueName = queueRef?.Name,
                            objectLogicalName = objRef?.LogicalName,
                            objectId = objRef?.Id.ToString("D")
                        });
                }

                var shortItem = !string.IsNullOrWhiteSpace(title) ? $"\"{title}\"" : queueItemId.ToString("D");
                var shortQueue = queueRef != null ? (string.IsNullOrWhiteSpace(queueRef.Name) ? queueRef.Id.ToString("D") : $"\"{queueRef.Name}\"") : "queue";
                var confirmMessage =
                    $"Remove {shortItem} from queue {shortQueue} in {envName}?\n" +
                    "The underlying record will not be deleted.";
                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmRemoveFromQueue",
                    "Yes, remove from queue",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Removing queue item {itemLabel} from queue {queueLabel}",
                        new
                        {
                            action = "remove_from_queue",
                            queueItemId = queueItemId.ToString("D"),
                            queueId = queueRef?.Id.ToString("D")
                        });

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new RemoveFromQueueRequest
                {
                    QueueItemId = queueItemId
                });

                return McpToolResults.Success(
                    $"Removed queue item {itemLabel} from queue {queueLabel}.",
                    new
                    {
                        action = "remove_from_queue",
                        status = "removed",
                        queueItemId = queueItemId.ToString("D"),
                        title,
                        queueId = queueRef?.Id.ToString("D"),
                        queueName = queueRef?.Name,
                        objectLogicalName = objRef?.LogicalName,
                        objectId = objRef?.Id.ToString("D")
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
    }
}
