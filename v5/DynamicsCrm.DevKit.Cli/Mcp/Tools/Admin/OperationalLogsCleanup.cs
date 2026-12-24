#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class OperationalLogsCleanup
    {
        internal static readonly string[] AllowedPayloadKeys =
        [
            "target_type",
            "older_than_days",
            "status_filter",
            "preview",
            "job_name",
            "start_time",
            "timezone",
            "recurrence",
            "max_records",
            "postpone_until"
        ];

        private const int CompletedStateCode = 3;
        private const int StatusSucceeded = 30;
        private const int StatusFailed = 31;
        private const int StatusCanceled = 32;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "cleanup" : action.Trim().ToLowerInvariant();
                if (effectiveAction is "cancel_job" or "pause_job" or "resume_job" or "retry_job")
                    return await SystemJobControlOperations.RunJobControlAsync(conn, effectiveAction, target, payload, askUser, cancellationToken).ConfigureAwait(false);
                if (effectiveAction == "list_schedules")
                    return SystemJobControlOperations.ListCleanupSchedules(conn, payload, cancellationToken);
                if (effectiveAction == "create_schedule")
                    return await SystemJobControlOperations.CreateCleanupScheduleAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false);
                if (effectiveAction == "cancel_schedule")
                    return await SystemJobControlOperations.CancelCleanupScheduleAsync(conn, target, askUser, cancellationToken).ConfigureAwait(false);

                if (effectiveAction != "cleanup")
                    return McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='diagnostics').",
                        "Valid actions: 'cleanup', 'cancel_job', 'pause_job', 'resume_job', 'retry_job', 'list_schedules', 'create_schedule', 'cancel_schedule'.");

                var rawTarget = !string.IsNullOrWhiteSpace(target)
                    ? target.Trim().ToLowerInvariant()
                    : payload.GetString("target_type").Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(rawTarget))
                    return McpToolResults.Error(
                        "target (or payload.target_type) is required for diagnostics cleanup.",
                        "Valid target types: 'plugin_traces', 'system_jobs', 'bulk_delete_jobs', 'import_files'.");

                var (tableName, idColumn, supportsCompletedStatus) = rawTarget switch
                {
                    "plugin_traces" or "plugintracelog" => ("plugintracelog", "plugintracelogid", false),
                    "system_jobs" or "asyncoperation" => ("asyncoperation", "asyncoperationid", true),
                    "bulk_delete_jobs" or "bulkdeleteoperation" => ("bulkdeleteoperation", "bulkdeleteoperationid", true),
                    "import_files" or "importfile" => ("importfile", "importfileid", false),
                    _ => ("", "", false)
                };
                if (string.IsNullOrEmpty(tableName))
                    return McpToolResults.Error(
                        $"Unsupported diagnostics cleanup target '{rawTarget}'.",
                        "Valid target types: 'plugin_traces', 'system_jobs', 'bulk_delete_jobs', 'import_files'.");

                var olderThanDays = 30;
                if (payload.HasKey("older_than_days"))
                {
                    var el = payload.GetJsonElement("older_than_days");
                    if (el is not { ValueKind: System.Text.Json.JsonValueKind.Number } || !el.Value.TryGetInt32(out olderThanDays) || olderThanDays < 1)
                        return McpToolResults.Error("payload.older_than_days must be a positive integer (>= 1).");
                }

                var statusFilter = payload.GetString("status_filter", "completed_all").Trim().ToLowerInvariant();
                if (supportsCompletedStatus)
                {
                    if (statusFilter is not ("completed_all" or "succeeded" or "failed" or "canceled"))
                        return McpToolResults.Error(
                            $"Invalid payload.status_filter '{statusFilter}' for '{tableName}'.",
                            "Valid values: 'completed_all' (default), 'succeeded', 'failed', 'canceled'. Active or in-progress jobs are never deleted.");
                }
                else if (payload.HasKey("status_filter"))
                {
                    return McpToolResults.Error($"payload.status_filter is only supported for 'system_jobs' and 'bulk_delete_jobs' (not '{rawTarget}').");
                }

                var preview = payload.GetBool("preview", true);
                var cutoffUtc = DateTime.UtcNow.AddDays(-olderThanDays);
                var cutoffIso = cutoffUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var jobName = payload.GetString("job_name").Trim();
                if (jobName.Length > 256)
                    return McpToolResults.Error("payload.job_name must be 256 characters or fewer.");
                if (jobName.Length == 0)
                    jobName = $"MCP Diagnostics Cleanup ({tableName}) - older than {olderThanDays}d";

                cancellationToken.ThrowIfCancellationRequested();

                var criteria = new FilterExpression(LogicalOperator.And);
                criteria.AddCondition("createdon", ConditionOperator.LessThan, cutoffUtc);
                if (supportsCompletedStatus)
                {
                    criteria.AddCondition("statecode", ConditionOperator.Equal, CompletedStateCode);
                    if (statusFilter == "succeeded")
                        criteria.AddCondition("statuscode", ConditionOperator.Equal, StatusSucceeded);
                    else if (statusFilter == "failed")
                        criteria.AddCondition("statuscode", ConditionOperator.Equal, StatusFailed);
                    else if (statusFilter == "canceled")
                        criteria.AddCondition("statuscode", ConditionOperator.Equal, StatusCanceled);
                }

                var deleteQuery = new QueryExpression(tableName)
                {
                    ColumnSet = new ColumnSet(idColumn),
                    Criteria = criteria
                };

                var countQuery = new QueryExpression(tableName)
                {
                    ColumnSet = new ColumnSet(idColumn),
                    TopCount = 5000,
                    Criteria = criteria
                };
                var sample = conn.OrgService.RetrieveMultiple(countQuery);
                var estimatedCount = sample.Entities.Count;
                var countExceeded5000 = sample.MoreRecords || estimatedCount >= 5000;
                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;
                var filterDesc = supportsCompletedStatus
                    ? $"createdon < {cutoffIso} AND statecode = Completed ({statusFilter})"
                    : $"createdon < {cutoffIso}";

                if (estimatedCount == 0 && !countExceeded5000)
                {
                    return McpToolResults.Success(
                        $"No '{tableName}' rows matched diagnostics cleanup ({filterDesc}). No job was submitted.",
                        new
                        {
                            action = "cleanup",
                            status = "no_matches",
                            targetType = rawTarget,
                            table = tableName,
                            olderThanDays,
                            cutoffUtc = cutoffIso,
                            statusFilter = supportsCompletedStatus ? statusFilter : null,
                            estimatedCount = 0,
                            countExceeded5000 = false,
                            jobId = (Guid?)null
                        });
                }

                var countLabel = countExceeded5000 ? "5,000+" : estimatedCount.ToString(CultureInfo.InvariantCulture);
                if (preview || dryRun)
                {
                    var summary = $"Diagnostics cleanup preview for '{tableName}' in '{envName}': {countLabel} row(s) matching ({filterDesc}). No job was submitted.";
                    var details = new
                    {
                        action = "cleanup",
                        status = dryRun ? "not_executed" : "preview",
                        targetType = rawTarget,
                        table = tableName,
                        olderThanDays,
                        cutoffUtc = cutoffIso,
                        statusFilter = supportsCompletedStatus ? statusFilter : null,
                        estimatedCount,
                        countExceeded5000,
                        jobName,
                        requiresConfirmation = true
                    };
                    return dryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
                }

                conn.Context.AssertMutationAllowed("manage_admin(diagnostics, cleanup)");
                if (!RoleGateHelper.IsSystemAdministrator(conn.OrgService))
                    return McpToolResults.Error("System Administrator role is required for manage_admin(diagnostics, cleanup).");

                var confirmMessage =
                    $"Delete ~{countLabel} {tableName} log row(s) ({filterDesc}) in {envName}?\n" +
                    (supportsCompletedStatus
                        ? "Runs in background. Only Completed jobs are deleted; active jobs are kept."
                        : "Runs in background. Deleted logs cannot be recovered.");
                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmDiagnosticsCleanup",
                    "Yes, clean up logs",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Cleaning up '{tableName}' logs in '{envName}'",
                        new
                        {
                            action = "cleanup",
                            targetType = rawTarget,
                            table = tableName,
                            cutoffUtc = cutoffIso,
                            estimatedCount,
                            countExceeded5000
                        });

                cancellationToken.ThrowIfCancellationRequested();
                var reporter = McpProgressContext.Current;
                await McpDeletePipeline.ReportStageAsync(reporter, 25, $"Submitting BulkDelete cleanup job for '{tableName}'...", cancellationToken).ConfigureAwait(false);

                OrganizationResponse? response;
                using (reporter.StartHeartbeat($"Submitting {tableName} cleanup BulkDeleteRequest...", 65, 100))
                {
                    var request = new BulkDeleteRequest
                    {
                        JobName = jobName,
                        QuerySet = [deleteQuery],
                        StartDateTime = DateTime.UtcNow,
                        RecurrencePattern = string.Empty,
                        SendEmailNotification = false,
                        ToRecipients = [],
                        CCRecipients = []
                    };
                    response = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, request);
                }

                Guid? jobId = response is BulkDeleteResponse bulkResp
                    ? bulkResp.JobId
                    : (response?.Results != null && response.Results.TryGetValue("JobId", out var rawJobId) && rawJobId is Guid g ? g : null);

                await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Submitted '{tableName}' cleanup job {(jobId.HasValue ? jobId.Value.ToString("D") : "")}.", cancellationToken).ConfigureAwait(false);

                return McpToolResults.Success(
                    $"Submitted asynchronous cleanup job '{jobName}' (jobId={jobId?.ToString("D") ?? "unknown"}) targeting {countLabel} '{tableName}' row(s) ({filterDesc}).",
                    new
                    {
                        action = "cleanup",
                        status = "submitted",
                        targetType = rawTarget,
                        table = tableName,
                        olderThanDays,
                        cutoffUtc = cutoffIso,
                        statusFilter = supportsCompletedStatus ? statusFilter : null,
                        estimatedCount,
                        countExceeded5000,
                        jobName,
                        jobId = jobId?.ToString("D")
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
