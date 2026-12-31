#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class SystemJobControlOperations
    {
        private const int StateReady = 0;
        private const int StateSuspended = 1;
        private const int StateLocked = 2;
        private const int StateCompleted = 3;

        private const int StatusWaitingForResources = 0;
        private const int StatusWaiting = 10;
        private const int StatusInProgress = 20;
        private const int StatusPausing = 21;
        private const int StatusCanceling = 22;
        private const int StatusSucceeded = 30;
        private const int StatusFailed = 31;
        private const int StatusCanceled = 32;

        private const int OpTypeBulkDelete = 13;
        private const int OpTypeBulkDeleteSubprocess = 23;

        private static readonly HashSet<string> DefaultSystemCleanupJobNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Plug-in Trace Log Cleanup",
            "Plugin Trace Log Cleanup",
            "Clean up Plug-in Trace Logs",
            "System Job Cleanup",
            "Bulk Delete System Jobs"
        };

        private static readonly HashSet<string> ValidRruleFrequencies = new(StringComparer.OrdinalIgnoreCase)
        {
            "HOURLY", "DAILY", "WEEKLY", "MONTHLY", "YEARLY"
        };

        internal static async Task<CallToolResult> RunJobControlAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                if (!Guid.TryParse(target?.Trim(), out var jobId) || jobId == Guid.Empty)
                    return McpToolResults.Error(
                        $"target must be a non-empty asyncoperation GUID for manage_admin(diagnostics, {action}).",
                        "Use inspect_diagnostics(resource='system_jobs') to obtain a valid jobId.");

                cancellationToken.ThrowIfCancellationRequested();

                var job = ReadAsyncOperation(conn.OrgService, jobId);
                if (job == null)
                    return McpToolResults.Error(
                        $"System job '{jobId:D}' not found.",
                        "Use inspect_diagnostics(resource='system_jobs') to verify the jobId.");

                var before = BuildJobSnapshot(job);
                var jobName = job.GetAttributeValue<string>("name") ?? jobId.ToString("D");
                var stateCode = job.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? -1;
                var statusCode = job.GetAttributeValue<OptionSetValue>("statuscode")?.Value ?? -1;
                var opTypeCode = job.GetAttributeValue<OptionSetValue>("operationtype")?.Value;

                if (action == "retry_job")
                {
                    return McpToolResults.Blocked(
                        $"Generic retry is not supported for system job '{jobName}' ({jobId:D}).",
                        "Dataverse does not provide a safe generic retry message for terminal asyncoperation jobs because re-running may cause duplicate side effects. Re-trigger the source operation or use a dedicated safe message instead.",
                        new
                        {
                            action = "retry_job",
                            status = "unsupported_retry",
                            executed = false,
                            jobId = jobId.ToString("D"),
                            jobName,
                            operationTypeCode = opTypeCode,
                            before,
                            reason = "Dataverse has no safe generic retry contract for asyncoperation jobs; retrying terminal or failed jobs can trigger duplicate side effects."
                        });
                }

                int targetState;
                int targetStatus;
                DateTime? postponeUntilUtc = null;
                string verb;

                switch (action)
                {
                    case "cancel_job":
                        if (stateCode == StateCompleted)
                            return McpToolResults.Error(
                                $"System job '{jobName}' ({jobId:D}) is already Completed (status={FormatStatus(statusCode)}) and cannot be canceled.",
                                "Only Ready (0), Suspended (1), or Locked (2) system jobs can be canceled.");
                        if (stateCode is not (StateReady or StateSuspended or StateLocked))
                            return McpToolResults.Error(
                                $"System job '{jobName}' ({jobId:D}) is in state {stateCode} and cannot be canceled.");
                        targetState = StateCompleted;
                        targetStatus = StatusCanceled;
                        verb = "Cancel";
                        break;

                    case "pause_job":
                        if (stateCode != StateReady)
                            return McpToolResults.Error(
                                $"System job '{jobName}' ({jobId:D}) is in state {FormatState(stateCode)} ({stateCode}) and cannot be paused.",
                                "Only Ready (0) system jobs can be paused.");
                        if (payload.HasKey("postpone_until"))
                        {
                            var rawPostpone = payload.GetString("postpone_until").Trim();
                            if (!TryParseUtcTimestamp(rawPostpone, null, out var parsedPostpone, out var parseError))
                                return McpToolResults.Error(parseError!);
                            postponeUntilUtc = parsedPostpone;
                        }
                        targetState = StateSuspended;
                        targetStatus = StatusWaiting;
                        verb = "Pause";
                        break;

                    case "resume_job":
                        if (stateCode != StateSuspended)
                            return McpToolResults.Error(
                                $"System job '{jobName}' ({jobId:D}) is in state {FormatState(stateCode)} ({stateCode}) and cannot be resumed.",
                                "Only Suspended (1) system jobs can be resumed.");
                        targetState = StateReady;
                        targetStatus = StatusWaitingForResources;
                        verb = "Resume";
                        break;

                    default:
                        return McpToolResults.Error($"Unsupported job control action '{action}'.");
                }

                var plannedAfter = new
                {
                    state = FormatState(targetState),
                    stateCode = targetState,
                    status = FormatStatus(targetStatus),
                    statusCode = targetStatus,
                    postponeUntilUtc = postponeUntilUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
                };

                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;
                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Dry-run: would {verb.ToLowerInvariant()} system job '{jobName}' ({jobId:D}) in '{envName}' ({FormatState(stateCode)}/{FormatStatus(statusCode)} → {FormatState(targetState)}/{FormatStatus(targetStatus)}).",
                        new
                        {
                            action,
                            status = "not_executed",
                            executed = false,
                            jobId = jobId.ToString("D"),
                            jobName,
                            operationTypeCode = opTypeCode,
                            before,
                            plannedAfter,
                            requiresConfirmation = true
                        });
                }

                conn.Context.AssertMutationAllowed($"manage_admin(diagnostics, {action})");
                if (!RoleGateHelper.IsSystemAdministrator(conn.OrgService))
                    return McpToolResults.Error($"System Administrator role is required for manage_admin(diagnostics, {action}).");

                var confirmMessage =
                    $"{verb} system job '{jobName}' ({jobId:D}) in {envName}?\n" +
                    $"Current state: {FormatState(stateCode)} ({stateCode}) / {FormatStatus(statusCode)} ({statusCode}) → Target: {FormatState(targetState)} ({targetState}) / {FormatStatus(targetStatus)} ({targetStatus}).";
                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    $"confirm_{action}",
                    $"Yes, {verb.ToLowerInvariant()} job",
                    cancellationToken,
                    conn.Context.ElicitationPolicy).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"{verb} system job '{jobName}' ({jobId:D}) in '{envName}'",
                        new
                        {
                            action,
                            jobId = jobId.ToString("D"),
                            jobName,
                            operationTypeCode = opTypeCode,
                            before,
                            plannedAfter
                        });

                cancellationToken.ThrowIfCancellationRequested();

                var updateEntity = new Entity("asyncoperation", jobId)
                {
                    ["statecode"] = new OptionSetValue(targetState),
                    ["statuscode"] = new OptionSetValue(targetStatus)
                };
                if (postponeUntilUtc.HasValue)
                    updateEntity["postponeuntil"] = postponeUntilUtc.Value;

                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new UpdateRequest { Target = updateEntity });

                var afterEntity = ReadAsyncOperation(conn.OrgService, jobId);
                var after = afterEntity != null ? BuildJobSnapshot(afterEntity) : null;
                var afterStateCode = afterEntity?.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var afterStatusCode = afterEntity?.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var raceDetected = afterEntity != null && (afterStateCode != targetState || afterStatusCode != targetStatus);

                var summary = raceDetected
                    ? $"Requested {action} on system job '{jobName}' ({jobId:D}), but re-read observed state {FormatState(afterStateCode ?? -1)}/{FormatStatus(afterStatusCode ?? -1)} (concurrent state change detected)."
                    : $"Updated system job '{jobName}' ({jobId:D}): {FormatState(stateCode)}/{FormatStatus(statusCode)} → {FormatState(afterStateCode ?? targetState)}/{FormatStatus(afterStatusCode ?? targetStatus)}.";

                return McpToolResults.Success(
                    summary,
                    new
                    {
                        action,
                        status = raceDetected ? "race_detected" : "updated",
                        executed = true,
                        jobId = jobId.ToString("D"),
                        jobName,
                        operationTypeCode = opTypeCode,
                        before,
                        after = after ?? (object)plannedAfter,
                        raceDetected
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

        internal static CallToolResult ListCleanupSchedules(
            ConnectionBundle conn,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var maxRecords = payload.GetInt("max_records", 50);
                if (maxRecords <= 0) maxRecords = 50;
                if (maxRecords > 200) maxRecords = 200;

                var statusFilter = payload.GetString("status_filter", "active").Trim().ToLowerInvariant();
                if (statusFilter is not ("active" or "all"))
                    return McpToolResults.Error(
                        $"Invalid payload.status_filter '{statusFilter}' for list_schedules.",
                        "Valid values: 'active' (default) or 'all'.");

                var jobs = QueryCleanupScheduleJobs(conn.OrgService, activeOnly: statusFilter == "active", maxRecords);
                var schedules = jobs.Select(BuildScheduleEntry).ToList();
                var activeCount = schedules.Count(s => s.StateCode is StateReady or StateSuspended or StateLocked);
                var systemDefaultCount = schedules.Count(s => s.IsSystemDefault);
                var userScheduleCount = schedules.Count - systemDefaultCount;

                return McpToolResults.Success(
                    $"Found {schedules.Count} cleanup schedule(s) ({userScheduleCount} user-created, {systemDefaultCount} system default).",
                    new
                    {
                        action = "list_schedules",
                        status = "ok",
                        statusFilter,
                        totalCount = schedules.Count,
                        activeCount,
                        systemDefaultCount,
                        userScheduleCount,
                        schedules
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

        internal static async Task<CallToolResult> CreateCleanupScheduleAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                var rawTarget = !string.IsNullOrWhiteSpace(target)
                    ? target.Trim().ToLowerInvariant()
                    : payload.GetString("target_type", "plugin_traces").Trim().ToLowerInvariant();
                if (rawTarget is not ("plugin_traces" or "plugintracelog"))
                    return McpToolResults.Error(
                        $"Unsupported schedule target '{rawTarget}'.",
                        "Scheduled log cleanup currently supports 'plugin_traces' ('plugintracelog').");

                var olderThanDays = 30;
                if (payload.HasKey("older_than_days"))
                {
                    var el = payload.GetJsonElement("older_than_days");
                    if (el is not { ValueKind: JsonValueKind.Number } || !el.Value.TryGetInt32(out olderThanDays) || olderThanDays < 1 || olderThanDays > 3650)
                        return McpToolResults.Error("payload.older_than_days must be an integer between 1 and 3650.");
                }

                var rawRecurrence = payload.GetString("recurrence").Trim();
                if (!TryNormalizeRecurrence(rawRecurrence, out var recurrencePattern, out var recurrenceError))
                    return McpToolResults.Error(recurrenceError!);

                var rawTimezone = payload.GetString("timezone").Trim();
                var rawStartTime = payload.GetString("start_time").Trim();
                DateTime startTimeUtc;
                if (string.IsNullOrEmpty(rawStartTime))
                {
                    if (!string.IsNullOrEmpty(rawTimezone) && !TryResolveTimeZone(rawTimezone, out _, out var tzErr))
                        return McpToolResults.Error(tzErr!);
                    startTimeUtc = DateTime.UtcNow.AddMinutes(5);
                }
                else
                {
                    if (!TryParseUtcTimestamp(rawStartTime, string.IsNullOrEmpty(rawTimezone) ? null : rawTimezone, out startTimeUtc, out var parseError))
                        return McpToolResults.Error(parseError!);
                }

                var jobName = payload.GetString("job_name").Trim();
                if (jobName.Length > 256)
                    return McpToolResults.Error("payload.job_name must be 256 characters or fewer.");
                if (jobName.Length == 0)
                    jobName = $"MCP Plugin Trace Log Cleanup Schedule (older than {olderThanDays}d)";

                cancellationToken.ThrowIfCancellationRequested();

                // Duplicate schedule check against active recurring Bulk Delete jobs
                var activeSchedules = QueryCleanupScheduleJobs(conn.OrgService, activeOnly: true, maxRecords: 200);
                var duplicate = activeSchedules.FirstOrDefault(existing =>
                {
                    var existingName = existing.GetAttributeValue<string>("name")?.Trim() ?? "";
                    if (string.Equals(existingName, jobName, StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (!IsDefaultSystemCleanupJob(existing) && IsPluginTraceLogSchedule(existing))
                    {
                        var existingPattern = NormalizePatternForComparison(existing.GetAttributeValue<string>("recurrencepattern"));
                        if (string.Equals(existingPattern, NormalizePatternForComparison(recurrencePattern), StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    return false;
                });

                if (duplicate != null)
                {
                    var dupName = duplicate.GetAttributeValue<string>("name") ?? duplicate.Id.ToString("D");
                    return McpToolResults.Blocked(
                        $"Duplicate active cleanup schedule detected: '{dupName}' ({duplicate.Id:D}).",
                        "Inspect existing schedules with manage_admin(resource='diagnostics', action='list_schedules') or cancel the conflicting user schedule before creating a new one.",
                        new
                        {
                            action = "create_schedule",
                            status = "duplicate_schedule",
                            executed = false,
                            table = "plugintracelog",
                            jobName,
                            recurrencePattern,
                            existingScheduleId = duplicate.Id.ToString("D"),
                            existingScheduleName = dupName,
                            existingRecurrencePattern = duplicate.GetAttributeValue<string>("recurrencepattern")
                        });
                }

                // Estimate current matching rows without modifying anything
                var cutoffUtc = DateTime.UtcNow.AddDays(-olderThanDays);
                var countQuery = new QueryExpression("plugintracelog")
                {
                    ColumnSet = new ColumnSet("plugintracelogid"),
                    TopCount = 5000,
                    Criteria = new FilterExpression(LogicalOperator.And)
                };
                countQuery.Criteria.AddCondition("createdon", ConditionOperator.LessThan, cutoffUtc);
                var sample = conn.OrgService.RetrieveMultiple(countQuery);
                var estimatedCount = sample.Entities.Count;
                var countExceeded5000 = sample.MoreRecords || estimatedCount >= 5000;
                var countLabel = countExceeded5000 ? "5,000+" : estimatedCount.ToString(CultureInfo.InvariantCulture);

                var startTimeUtcIso = startTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                var preview = payload.GetBool("preview", true);
                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;

                if (preview || dryRun)
                {
                    var summary = $"Cleanup schedule preview for 'plugintracelog' in '{envName}': '{jobName}', start={startTimeUtcIso}, recurrence='{recurrencePattern}', older_than_days={olderThanDays} (~{countLabel} matching row(s) currently). No schedule was created.";
                    var details = new
                    {
                        action = "create_schedule",
                        status = dryRun ? "not_executed" : "preview",
                        executed = false,
                        table = "plugintracelog",
                        jobName,
                        olderThanDays,
                        startTimeUtc = startTimeUtcIso,
                        timezone = string.IsNullOrEmpty(rawTimezone) ? "UTC" : rawTimezone,
                        recurrencePattern,
                        estimatedCount,
                        countExceeded5000,
                        requiresConfirmation = true
                    };
                    return dryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
                }

                conn.Context.AssertMutationAllowed("manage_admin(diagnostics, create_schedule)");
                if (!RoleGateHelper.IsSystemAdministrator(conn.OrgService))
                    return McpToolResults.Error("System Administrator role is required for manage_admin(diagnostics, create_schedule).");

                var confirmMessage =
                    $"Create recurring plugintracelog cleanup schedule '{jobName}' in {envName}?\n" +
                    $"Deletes plugintracelog rows older than {olderThanDays} day(s) (~{countLabel} currently eligible). Start (UTC): {startTimeUtcIso}. Recurrence: {recurrencePattern}.";
                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmCreateCleanupSchedule",
                    "Yes, create cleanup schedule",
                    cancellationToken,
                    conn.Context.ElicitationPolicy).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Creating cleanup schedule '{jobName}' in '{envName}'",
                        new
                        {
                            action = "create_schedule",
                            table = "plugintracelog",
                            jobName,
                            olderThanDays,
                            startTimeUtc = startTimeUtcIso,
                            recurrencePattern,
                            estimatedCount,
                            countExceeded5000
                        });

                cancellationToken.ThrowIfCancellationRequested();

                var deleteQuery = new QueryExpression("plugintracelog")
                {
                    ColumnSet = new ColumnSet("plugintracelogid"),
                    Criteria = new FilterExpression(LogicalOperator.And)
                };
                deleteQuery.Criteria.AddCondition("createdon", ConditionOperator.OlderThanXDays, olderThanDays);

                var request = new BulkDeleteRequest
                {
                    JobName = jobName,
                    QuerySet = [deleteQuery],
                    StartDateTime = startTimeUtc,
                    RecurrencePattern = recurrencePattern,
                    SendEmailNotification = false,
                    ToRecipients = [],
                    CCRecipients = []
                };

                var response = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, request);
                Guid? jobId = response is BulkDeleteResponse bulkResp
                    ? bulkResp.JobId
                    : (response?.Results != null && response.Results.TryGetValue("JobId", out var rawJobId) && rawJobId is Guid g ? g : null);

                return McpToolResults.Success(
                    $"Created recurring plugintracelog cleanup schedule '{jobName}' (jobId={jobId?.ToString("D") ?? "unknown"}, startUtc={startTimeUtcIso}, recurrence='{recurrencePattern}').",
                    new
                    {
                        action = "create_schedule",
                        status = "created",
                        executed = true,
                        table = "plugintracelog",
                        jobId = jobId?.ToString("D"),
                        jobName,
                        olderThanDays,
                        startTimeUtc = startTimeUtcIso,
                        timezone = string.IsNullOrEmpty(rawTimezone) ? "UTC" : rawTimezone,
                        recurrencePattern,
                        estimatedCount,
                        countExceeded5000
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

        internal static async Task<CallToolResult> CancelCleanupScheduleAsync(
            ConnectionBundle conn,
            string? target,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                if (!Guid.TryParse(target?.Trim(), out var scheduleId) || scheduleId == Guid.Empty)
                    return McpToolResults.Error(
                        "target must be a non-empty asyncoperation GUID for manage_admin(diagnostics, cancel_schedule).",
                        "Use manage_admin(resource='diagnostics', action='list_schedules') to find user-created cleanup schedules.");

                cancellationToken.ThrowIfCancellationRequested();

                var job = ReadAsyncOperation(conn.OrgService, scheduleId);
                if (job == null)
                    return McpToolResults.Error(
                        $"Cleanup schedule '{scheduleId:D}' not found.",
                        "Use manage_admin(resource='diagnostics', action='list_schedules') to list active schedules.");

                var jobName = job.GetAttributeValue<string>("name") ?? scheduleId.ToString("D");
                var opTypeCode = job.GetAttributeValue<OptionSetValue>("operationtype")?.Value;
                var stateCode = job.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? -1;
                var statusCode = job.GetAttributeValue<OptionSetValue>("statuscode")?.Value ?? -1;
                var before = BuildJobSnapshot(job);

                if (IsDefaultSystemCleanupJob(job))
                {
                    return McpToolResults.Blocked(
                        $"Cannot cancel default system cleanup job '{jobName}' ({scheduleId:D}).",
                        "Default platform background cleanup jobs are protected. Only user-created cleanup schedules may be canceled.",
                        new
                        {
                            action = "cancel_schedule",
                            status = "system_default_protected",
                            executed = false,
                            scheduleId = scheduleId.ToString("D"),
                            jobName,
                            isSystemDefault = true,
                            before
                        });
                }

                if (opTypeCode is not (OpTypeBulkDelete or OpTypeBulkDeleteSubprocess))
                    return McpToolResults.Error(
                        $"System job '{jobName}' ({scheduleId:D}) is not a Bulk Delete schedule (operationtype={opTypeCode?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}).",
                        "Use manage_admin(resource='diagnostics', action='cancel_job') for non-schedule system jobs.");

                if (stateCode == StateCompleted)
                    return McpToolResults.Error(
                        $"Cleanup schedule '{jobName}' ({scheduleId:D}) is already Completed (status={FormatStatus(statusCode)}) and cannot be canceled.");

                var plannedAfter = new
                {
                    state = FormatState(StateCompleted),
                    stateCode = StateCompleted,
                    status = FormatStatus(StatusCanceled),
                    statusCode = StatusCanceled
                };

                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;
                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Dry-run: would cancel user cleanup schedule '{jobName}' ({scheduleId:D}) in '{envName}'.",
                        new
                        {
                            action = "cancel_schedule",
                            status = "not_executed",
                            executed = false,
                            scheduleId = scheduleId.ToString("D"),
                            jobName,
                            isSystemDefault = false,
                            before,
                            plannedAfter,
                            requiresConfirmation = true
                        });
                }

                conn.Context.AssertMutationAllowed("manage_admin(diagnostics, cancel_schedule)");
                if (!RoleGateHelper.IsSystemAdministrator(conn.OrgService))
                    return McpToolResults.Error("System Administrator role is required for manage_admin(diagnostics, cancel_schedule).");

                var confirmMessage =
                    $"Cancel user cleanup schedule '{jobName}' ({scheduleId:D}) in {envName}?\n" +
                    $"Current state: {FormatState(stateCode)} ({stateCode}) / {FormatStatus(statusCode)} ({statusCode}) → Completed / Canceled (32).";
                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmCancelCleanupSchedule",
                    "Yes, cancel cleanup schedule",
                    cancellationToken,
                    conn.Context.ElicitationPolicy).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Canceling cleanup schedule '{jobName}' ({scheduleId:D}) in '{envName}'",
                        new
                        {
                            action = "cancel_schedule",
                            scheduleId = scheduleId.ToString("D"),
                            jobName,
                            before,
                            plannedAfter
                        });

                cancellationToken.ThrowIfCancellationRequested();

                var updateEntity = new Entity("asyncoperation", scheduleId)
                {
                    ["statecode"] = new OptionSetValue(StateCompleted),
                    ["statuscode"] = new OptionSetValue(StatusCanceled)
                };
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new UpdateRequest { Target = updateEntity });

                var afterEntity = ReadAsyncOperation(conn.OrgService, scheduleId);
                var after = afterEntity != null ? BuildJobSnapshot(afterEntity) : null;
                var afterStateCode = afterEntity?.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var afterStatusCode = afterEntity?.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var raceDetected = afterEntity != null && (afterStateCode != StateCompleted || afterStatusCode != StatusCanceled);

                return McpToolResults.Success(
                    raceDetected
                        ? $"Requested cancel on cleanup schedule '{jobName}' ({scheduleId:D}), but re-read observed state {FormatState(afterStateCode ?? -1)}/{FormatStatus(afterStatusCode ?? -1)}."
                        : $"Canceled cleanup schedule '{jobName}' ({scheduleId:D}).",
                    new
                    {
                        action = "cancel_schedule",
                        status = raceDetected ? "race_detected" : "canceled",
                        executed = true,
                        scheduleId = scheduleId.ToString("D"),
                        jobName,
                        isSystemDefault = false,
                        before,
                        after = after ?? (object)plannedAfter,
                        raceDetected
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

        // ── Helpers ───────────────────────────────────────────────────────────

        private static Entity? ReadAsyncOperation(IOrganizationService orgService, Guid jobId)
        {
            // Note: asyncoperation does NOT have an 'issystemmanaged' attribute in Dataverse (0x80041103).
            var query = new QueryExpression("asyncoperation")
            {
                TopCount = 1,
                ColumnSet = new ColumnSet(
                    "asyncoperationid", "name", "operationtype", "statecode", "statuscode",
                    "postponeuntil", "recurrencepattern", "recurrencestarttime", "startedon",
                    "completedon", "createdon", "primaryentitytype", "data")
            };
            query.Criteria.AddCondition("asyncoperationid", ConditionOperator.Equal, jobId);
            var result = orgService.RetrieveMultiple(query);
            return result.Entities.Count > 0 ? result.Entities[0] : null;
        }

        private static List<Entity> QueryCleanupScheduleJobs(IOrganizationService orgService, bool activeOnly, int maxRecords)
        {
            // Note: asyncoperation does NOT have an 'issystemmanaged' attribute in Dataverse (0x80041103).
            var query = new QueryExpression("asyncoperation")
            {
                TopCount = maxRecords,
                ColumnSet = new ColumnSet(
                    "asyncoperationid", "name", "operationtype", "statecode", "statuscode",
                    "postponeuntil", "recurrencepattern", "recurrencestarttime", "createdon",
                    "primaryentitytype", "data")
            };
            query.Criteria.FilterOperator = LogicalOperator.And;
            query.Criteria.AddCondition("operationtype", ConditionOperator.Equal, OpTypeBulkDelete);
            query.Criteria.AddCondition("recurrencepattern", ConditionOperator.NotNull);
            query.Criteria.AddCondition("recurrencepattern", ConditionOperator.NotEqual, string.Empty);

            if (activeOnly)
                query.Criteria.AddCondition("statecode", ConditionOperator.In, StateReady, StateSuspended, StateLocked);

            query.AddOrder("createdon", OrderType.Descending);
            return orgService.RetrieveMultiple(query).Entities.ToList();
        }

        internal static bool IsDefaultSystemCleanupJob(Entity job)
        {
            var isSystemManaged = job.GetAttributeValue<bool?>("issystemmanaged");
            if (isSystemManaged == true)
                return true;

            var name = job.GetAttributeValue<string>("name")?.Trim() ?? "";
            if (isSystemManaged != false && DefaultSystemCleanupJobNames.Contains(name))
                return true;

            return false;
        }

        internal static bool IsPluginTraceLogSchedule(Entity job)
        {
            var primaryEntity = job.GetAttributeValue<string>("primaryentitytype")?.Trim() ?? "";
            if (string.Equals(primaryEntity, "plugintracelog", StringComparison.OrdinalIgnoreCase))
                return true;

            var name = job.GetAttributeValue<string>("name") ?? "";
            if (name.Contains("plugintracelog", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("plugin trace", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("plug-in trace", StringComparison.OrdinalIgnoreCase))
                return true;

            var data = job.GetAttributeValue<string>("data") ?? "";
            if (data.Contains("plugintracelog", StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        private static bool TryNormalizeRecurrence(string raw, out string pattern, out string? error)
        {
            pattern = string.Empty;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "payload.recurrence is required (e.g. 'daily', 'weekly', 'monthly', or 'FREQ=DAILY;INTERVAL=1;').";
                return false;
            }

            switch (raw.Trim().ToLowerInvariant())
            {
                case "daily":
                    pattern = "FREQ=DAILY;INTERVAL=1;";
                    return true;
                case "weekly":
                    pattern = "FREQ=WEEKLY;INTERVAL=1;";
                    return true;
                case "monthly":
                    pattern = "FREQ=MONTHLY;INTERVAL=1;";
                    return true;
            }

            var upper = raw.Trim().ToUpperInvariant();
            if (!upper.StartsWith("FREQ=", StringComparison.Ordinal))
            {
                error = $"Invalid payload.recurrence '{raw}'. Use 'daily', 'weekly', 'monthly', or a valid RRULE starting with 'FREQ='.";
                return false;
            }

            var parts = upper.Split(';', StringSplitOptions.RemoveEmptyEntries);
            var freqValue = parts[0].Substring("FREQ=".Length).Trim();
            if (!ValidRruleFrequencies.Contains(freqValue))
            {
                error = $"Invalid RRULE frequency '{freqValue}' in payload.recurrence. Supported: HOURLY, DAILY, WEEKLY, MONTHLY, YEARLY.";
                return false;
            }

            pattern = upper.EndsWith(';') ? upper : upper + ";";
            return true;
        }

        private static string NormalizePatternForComparison(string? pattern) =>
            (pattern ?? string.Empty).Trim().TrimEnd(';').ToUpperInvariant();

        private static bool TryResolveTimeZone(string timezoneId, out TimeZoneInfo tz, out string? error)
        {
            try
            {
                tz = TimeZoneInfo.FindSystemTimeZoneById(timezoneId);
                error = null;
                return true;
            }
            catch (Exception)
            {
                tz = TimeZoneInfo.Utc;
                error = $"Invalid payload.timezone '{timezoneId}'. Provide a valid IANA or Windows timezone identifier (e.g. 'UTC', 'Asia/Ho_Chi_Minh', 'America/New_York').";
                return false;
            }
        }

        private static bool TryParseUtcTimestamp(string raw, string? timezoneId, out DateTime utc, out string? error)
        {
            utc = default;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "Timestamp cannot be empty.";
                return false;
            }

            TimeZoneInfo? tzInfo = null;
            if (!string.IsNullOrWhiteSpace(timezoneId) && !TryResolveTimeZone(timezoneId, out tzInfo, out error))
                return false;

            var hasExplicitOffset = raw.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                                    (raw.Length > 10 && (raw.LastIndexOf('+') > 10 || raw.LastIndexOf('-') > 10));

            if (hasExplicitOffset)
            {
                if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                {
                    error = $"'{raw}' is not a valid ISO-8601 date/time.";
                    return false;
                }
                utc = dto.UtcDateTime;
                return true;
            }

            if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localDt))
            {
                error = $"'{raw}' is not a valid ISO-8601 date/time.";
                return false;
            }

            var unspecified = DateTime.SpecifyKind(localDt, DateTimeKind.Unspecified);
            utc = tzInfo != null
                ? TimeZoneInfo.ConvertTimeToUtc(unspecified, tzInfo)
                : DateTime.SpecifyKind(localDt, DateTimeKind.Utc);
            return true;
        }

        private static object BuildJobSnapshot(Entity job)
        {
            var stateCode = job.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? -1;
            var statusCode = job.GetAttributeValue<OptionSetValue>("statuscode")?.Value ?? -1;
            var postpone = job.GetAttributeValue<DateTime?>("postponeuntil");
            return new
            {
                state = job.FormattedValues.Contains("statecode") ? job.FormattedValues["statecode"] : FormatState(stateCode),
                stateCode,
                status = job.FormattedValues.Contains("statuscode") ? job.FormattedValues["statuscode"] : FormatStatus(statusCode),
                statusCode,
                postponeUntilUtc = postpone?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
            };
        }

        private static ScheduleEntry BuildScheduleEntry(Entity job)
        {
            var stateCode = job.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? -1;
            var statusCode = job.GetAttributeValue<OptionSetValue>("statuscode")?.Value ?? -1;
            return new ScheduleEntry(
                job.Id.ToString("D"),
                job.GetAttributeValue<string>("name") ?? "",
                job.FormattedValues.Contains("statecode") ? job.FormattedValues["statecode"] : FormatState(stateCode),
                stateCode,
                job.FormattedValues.Contains("statuscode") ? job.FormattedValues["statuscode"] : FormatStatus(statusCode),
                statusCode,
                job.GetAttributeValue<string>("recurrencepattern") ?? "",
                job.GetAttributeValue<DateTime?>("recurrencestarttime")?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                job.GetAttributeValue<DateTime?>("postponeuntil")?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                IsDefaultSystemCleanupJob(job),
                IsPluginTraceLogSchedule(job),
                job.GetAttributeValue<DateTime?>("createdon")?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        }

        private static string FormatState(int stateCode) => stateCode switch
        {
            StateReady => "Ready",
            StateSuspended => "Suspended",
            StateLocked => "Locked",
            StateCompleted => "Completed",
            _ => $"Unknown({stateCode})"
        };

        private static string FormatStatus(int statusCode) => statusCode switch
        {
            StatusWaitingForResources => "Waiting For Resources",
            StatusWaiting => "Waiting",
            StatusInProgress => "In Progress",
            StatusPausing => "Pausing",
            StatusCanceling => "Canceling",
            StatusSucceeded => "Succeeded",
            StatusFailed => "Failed",
            StatusCanceled => "Canceled",
            _ => $"Unknown({statusCode})"
        };

        private sealed record ScheduleEntry(
            [property: JsonPropertyName("asyncOperationId")] string AsyncOperationId,
            [property: JsonPropertyName("name")] string Name,
            [property: JsonPropertyName("state")] string State,
            [property: JsonPropertyName("stateCode")] int StateCode,
            [property: JsonPropertyName("status")] string Status,
            [property: JsonPropertyName("statusCode")] int StatusCode,
            [property: JsonPropertyName("recurrencePattern")] string RecurrencePattern,
            [property: JsonPropertyName("recurrenceStartTimeUtc")] string? RecurrenceStartTimeUtc,
            [property: JsonPropertyName("postponeUntilUtc")] string? PostponeUntilUtc,
            [property: JsonPropertyName("isSystemDefault")] bool IsSystemDefault,
            [property: JsonPropertyName("isPluginTraceLog")] bool IsPluginTraceLog,
            [property: JsonPropertyName("createdOnUtc")] string? CreatedOnUtc);
    }
}
