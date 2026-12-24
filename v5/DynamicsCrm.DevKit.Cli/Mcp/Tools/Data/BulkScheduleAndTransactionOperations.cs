#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    /// <summary>
    /// Bulk count, recurring bulk-delete schedules, and bounded atomic transactions
    /// under <c>manage_data(resource='bulk')</c> (DEVKIT-DELETE-001):
    /// <list type="bullet">
    ///   <item><c>count</c> (L454.3): read-only <see cref="RetrieveTotalRecordCountRequest"/> with freshness and limitation notes.</item>
    ///   <item><c>schedule_delete</c> / <c>list_schedules</c> / <c>cancel_schedule</c> (L581.2): recurring <see cref="BulkDeleteRequest"/> with mandatory filter, UTC conversion, duplicate-schedule check, and cancel via <see cref="UpdateRequest"/> (never <see cref="DeleteRequest"/>).</item>
    ///   <item><c>transaction</c> (L442.4): bounded allowlist atomic <see cref="ExecuteTransactionRequest"/> excluding Elastic, Virtual/external provider, and protected tables, with <see cref="ExecuteTransactionFault.FaultedRequestIndex"/> rollback reporting.</item>
    /// </list>
    /// </summary>
    internal static class BulkScheduleAndTransactionOperations
    {
        internal const int MaxCountTables = 100;
        internal const int MaxTransactionOperations = 50;
        private const int BulkDeleteAsyncOperationType = 13;
        private const string BypassBusinessLogicValue = "CustomSync,CustomAsync";

        private static readonly HashSet<string> KnownElasticTables = new(StringComparer.OrdinalIgnoreCase)
        {
            "flowrun",
            "elasticfileattachment"
        };

        private static readonly HashSet<string> AllowedRecurrenceFrequencies = new(StringComparer.OrdinalIgnoreCase)
        {
            "DAILY",
            "WEEKLY",
            "MONTHLY",
            "YEARLY"
        };

        private static readonly HashSet<string> AllowedRecurrenceKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "FREQ", "INTERVAL", "BYDAY", "BYMONTHDAY", "BYMONTH", "BYSETPOS", "COUNT", "UNTIL", "WKST"
        };

        private static readonly HashSet<string> AllowedTransactionOperations = new(StringComparer.OrdinalIgnoreCase)
        {
            "create", "update", "delete", "associate", "disassociate", "set_state", "assign"
        };

        internal static readonly string[] CountKeys =
        [
            "entities", "entity_names"
        ];

        internal static readonly string[] ScheduleDeleteKeys =
        [
            "entity_name", "fetchxml", "fetch_xml", "filter", "recurrence_pattern",
            "start_date_time", "time_zone", "job_name", "send_email", "to_recipients", "cc_recipients", "dry_run"
        ];

        internal static readonly string[] ListSchedulesKeys =
        [
            "entity_name", "include_completed", "max_records"
        ];

        internal static readonly string[] CancelScheduleKeys =
        [
            "job_id", "async_operation_id", "record_id", "dry_run"
        ];

        internal static readonly string[] TransactionKeys =
        [
            "operations", "operations_json", "bypass_custom_logic", "dry_run"
        ];

        // ── L454.3: count (Read-only RetrieveTotalRecordCountRequest) ───────

        internal static CallToolResult Count(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload)
        {
            const string toolLabel = "manage_data(resource='bulk', action='count')";
            try
            {
                var rawEntities = ExtractEntityList(payload, entityName);
                if (rawEntities.Count == 0)
                    return McpToolResults.Error(
                        "Provide payload.entities (or payload.entity_names) or top-level entity_name with at least one table.",
                        "Example: payload={entities:['account','contact']}.");
                if (rawEntities.Count > MaxCountTables)
                    return McpToolResults.Error(
                        $"Requested {rawEntities.Count} tables. Maximum per count request is {MaxCountTables}.");

                var orgService = connection.OrgService;
                var resolvedNames = new List<string>(rawEntities.Count);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var raw in rawEntities)
                {
                    var res = DisplayNameFirstResolver.ResolveEntity(orgService, raw, toolLabel);
                    if (!res.IsSuccess)
                        return McpToolResults.Error(res.Error ?? $"Table '{raw}' was not found.");
                    if (seen.Add(res.Value.LogicalName))
                        resolvedNames.Add(res.Value.LogicalName);
                }

                var response = (RetrieveTotalRecordCountResponse)DataverseMutationExecutor.ExecuteReadOnly(
                    orgService,
                    new RetrieveTotalRecordCountRequest { EntityNames = resolvedNames.ToArray() });

                var collection = response.EntityRecordCountCollection;
                var items = new List<object>(resolvedNames.Count);
                var byEntity = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);

                foreach (var name in resolvedNames)
                {
                    long? count = collection != null && collection.TryGetValue(name, out var value) ? value : null;
                    byEntity[name] = count;
                    items.Add(new { entity = name, count });
                }

                var summary = $"Retrieved snapshot record counts for {resolvedNames.Count} table(s) via RetrieveTotalRecordCountRequest (read-only; counts are cached snapshots).";
                return McpToolResults.Success(summary, new
                {
                    action = "count",
                    status = "succeeded",
                    source = nameof(RetrieveTotalRecordCountRequest),
                    readOnly = true,
                    tableCount = resolvedNames.Count,
                    counts = items,
                    byEntity,
                    freshnessNote = "RetrieveTotalRecordCount returns Dataverse cached/snapshot table counts (refreshed periodically, typically up to 24 hours). Very recent creates or deletes may not be reflected immediately.",
                    limitations = "Counts are organization-wide snapshot totals without FetchXML filtering or user security trimming. Virtual or unsupported tables may return null."
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ── L581.2: schedule_delete ─────────────────────────────────────────

        internal static Task<CallToolResult> ScheduleDeleteAsync(
            ConnectionBundle connection,
            McpServer? server,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken) =>
            ScheduleDeleteAsync(connection, entityName, payload, InteractiveConfirmation.FormHandler(server), cancellationToken);

        internal static async Task<CallToolResult> ScheduleDeleteAsync(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            const string action = "schedule_delete";
            const string toolLabel = "manage_data(resource='bulk', action='schedule_delete')";
            try
            {
                var payloadEntity = payload.GetNullableString("entity_name")?.Trim();
                if (!string.IsNullOrWhiteSpace(entityName) && !string.IsNullOrWhiteSpace(payloadEntity) &&
                    !string.Equals(entityName.Trim(), payloadEntity, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error("Top-level entity_name and payload.entity_name must match when both are provided.");

                var rawEntity = !string.IsNullOrWhiteSpace(payloadEntity) ? payloadEntity : entityName?.Trim();
                if (string.IsNullOrWhiteSpace(rawEntity))
                    return McpToolResults.Error("entity_name is required for bulk schedule_delete.");

                var orgService = connection.OrgService;
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, rawEntity, toolLabel);
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{rawEntity}' was not found.");
                var logicalName = resolved.Value.LogicalName;

                if (ProtectedSystemTables.CheckRecordMutation(logicalName, "bulk schedule_delete") is { } protectedBlock)
                    return McpToolResults.Error(protectedBlock.Message, protectedBlock.Hint);

                // Mandatory non-empty filter (never allow unfiltered recurring deletion).
                var rawFetchXml = payload.GetNullableString("fetchxml") ?? payload.GetNullableString("fetch_xml");
                var rawFilter = payload.GetNullableString("filter");
                if (!string.IsNullOrWhiteSpace(rawFetchXml) && !string.IsNullOrWhiteSpace(rawFilter))
                    return McpToolResults.Error("Provide either payload.fetchxml or payload.filter, not both.");

                string fetchXml;
                if (!string.IsNullOrWhiteSpace(rawFetchXml))
                {
                    fetchXml = rawFetchXml.Trim();
                }
                else if (!string.IsNullOrWhiteSpace(rawFilter))
                {
                    var trimmedFilter = rawFilter.Trim();
                    fetchXml = trimmedFilter.StartsWith("<fetch", StringComparison.OrdinalIgnoreCase)
                        ? trimmedFilter
                        : $"<fetch><entity name='{logicalName}'>{trimmedFilter}</entity></fetch>";
                }
                else
                {
                    return McpToolResults.Error(
                        "A non-empty filter (payload.fetchxml or payload.filter) is required for schedule_delete.",
                        "Unfiltered recurring bulk deletes are blocked to prevent accidental full-table deletion.");
                }

                if (!HasFilterConditions(fetchXml))
                    return McpToolResults.Error(
                        "Filter is empty or contains no <condition> elements. Recurring bulk delete requires at least one explicit filter condition.",
                        "Add a <filter><condition .../></filter> clause targeting only records eligible for scheduled cleanup.");

                // Validate recurrence pattern.
                var rawRecurrence = payload.GetNullableString("recurrence_pattern");
                if (!TryValidateRecurrencePattern(rawRecurrence, out var normalizedRecurrence, out var recurrenceError))
                    return McpToolResults.Error(recurrenceError!,
                        "Examples: 'FREQ=DAILY;INTERVAL=1;', 'FREQ=WEEKLY;INTERVAL=1;', 'FREQ=MONTHLY;INTERVAL=1;'.");

                // Validate start_date_time + time_zone and convert to UTC.
                var rawStart = payload.GetNullableString("start_date_time");
                var rawTimeZone = payload.GetNullableString("time_zone")?.Trim();
                if (!TryParseStartDateTimeUtc(rawStart, rawTimeZone, out var startUtc, out var resolvedTimeZoneId, out var timeError))
                    return McpToolResults.Error(timeError!);

                // Validate recipients if provided.
                if (!TryParseGuidArray(payload, "to_recipients", out var toRecipients, out var toErr))
                    return McpToolResults.Error(toErr!);
                if (!TryParseGuidArray(payload, "cc_recipients", out var ccRecipients, out var ccErr))
                    return McpToolResults.Error(ccErr!);

                var rawJobName = payload.GetNullableString("job_name")?.Trim();
                if (!string.IsNullOrEmpty(rawJobName) && rawJobName.Length > 256)
                    return McpToolResults.Error("payload.job_name must be 256 characters or fewer.");
                var jobName = string.IsNullOrWhiteSpace(rawJobName)
                    ? $"MCP Scheduled Bulk Delete - {logicalName} - {normalizedRecurrence.TrimEnd(';')}"
                    : rawJobName;
                var sendEmail = payload.GetBool("send_email", false);
                var isDryRun = connection.Options.DryRun || connection.Context.MutationsBlocked || payload.GetBool("dry_run", false);

                cancellationToken.ThrowIfCancellationRequested();

                // Convert FetchXML -> QueryExpression and validate entity match.
                var convertResp = (FetchXmlToQueryExpressionResponse)DataverseMutationExecutor.ExecuteReadOnly(
                    orgService,
                    new FetchXmlToQueryExpressionRequest { FetchXml = fetchXml });
                var query = convertResp.Query;
                if (query == null || !string.Equals(query.EntityName, logicalName, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"FetchXML targets '{query?.EntityName ?? "(null)"}', which does not match entity_name '{logicalName}'.");

                // Check for duplicate active recurring schedule (same table + filter signature or same job name).
                var normalizedFilterSignature = NormalizeXmlSignature(fetchXml);
                var duplicate = FindDuplicateActiveSchedule(orgService, logicalName, jobName, normalizedFilterSignature);
                if (duplicate != null)
                {
                    return McpToolResults.Error(
                        $"A recurring bulk delete schedule already exists for '{logicalName}' matching this filter or job name (Job ID: {duplicate.JobId:D}, Name: '{duplicate.Name}').",
                        "Use action='list_schedules' to inspect existing schedules or action='cancel_schedule' before creating a replacement.",
                        new
                        {
                            action,
                            status = "duplicate_schedule",
                            executed = false,
                            existingSchedule = new
                            {
                                jobId = duplicate.JobId,
                                name = duplicate.Name,
                                recurrencePattern = duplicate.RecurrencePattern,
                                nextRun = duplicate.NextRun
                            }
                        });
                }

                // Preview matching count before scheduling.
                var countQuery = ((FetchXmlToQueryExpressionResponse)DataverseMutationExecutor.ExecuteReadOnly(
                    orgService,
                    new FetchXmlToQueryExpressionRequest { FetchXml = fetchXml })).Query ?? query;
                countQuery.ColumnSet = new ColumnSet(false);
                countQuery.TopCount = null;
                countQuery.PageInfo = new PagingInfo { PageNumber = 1, Count = 5, ReturnTotalRecordCount = true };
                var previewMatches = orgService.RetrieveMultiple(countQuery);
                var estimatedCount = previewMatches.TotalRecordCount >= 0
                    ? previewMatches.TotalRecordCount
                    : previewMatches.Entities.Count;
                var countExceeded5000 = previewMatches.TotalRecordCountLimitExceeded;

                if (isDryRun)
                {
                    return McpToolResults.DryRun(
                        $"DRY-RUN preview: would schedule recurring bulk delete '{jobName}' on '{logicalName}' ({normalizedRecurrence}, start {startUtc:O}, ~{estimatedCount}{(countExceeded5000 ? "+" : "")} matching record(s)).",
                        new
                        {
                            action,
                            status = "not_executed",
                            dryRun = true,
                            executed = false,
                            entityName = logicalName,
                            jobName,
                            recurrencePattern = normalizedRecurrence,
                            startDateTimeUtc = startUtc.ToString("O"),
                            timeZone = resolvedTimeZoneId,
                            estimatedCount,
                            countExceeded5000,
                            sendEmail,
                            jobId = (Guid?)null
                        });
                }

                var confirmMessage =
                    $"Create recurring bulk delete schedule \"{jobName}\" on '{logicalName}' in {connection.EnvFolderName}?\n" +
                    $"• Recurrence: {normalizedRecurrence}\n" +
                    $"• First run (UTC): {startUtc:yyyy-MM-dd HH:mm:ss}Z ({resolvedTimeZoneId})\n" +
                    $"• Currently matches ~{estimatedCount}{(countExceeded5000 ? "+" : "")} record(s).\n" +
                    "Runs automatically on schedule; canceling later does not restore already deleted records.";
                var confirmation = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmScheduleDelete",
                    "Yes, create recurring bulk delete schedule",
                    cancellationToken,
                    connection.Context.BypassElicitation,
                    actionDescription: $"Schedule recurring bulk delete on '{logicalName}'").ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                {
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Scheduling recurring bulk delete '{jobName}' on '{logicalName}'",
                        new
                        {
                            action,
                            entityName = logicalName,
                            jobName,
                            recurrencePattern = normalizedRecurrence,
                            startDateTimeUtc = startUtc.ToString("O"),
                            estimatedCount,
                            countExceeded5000,
                            jobId = (Guid?)null
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();
                var response = (BulkDeleteResponse)DataverseMutationExecutor.Execute(
                    connection.Context,
                    orgService,
                    new BulkDeleteRequest
                    {
                        QuerySet = [query],
                        JobName = jobName,
                        RecurrencePattern = normalizedRecurrence,
                        StartDateTime = startUtc,
                        SendEmailNotification = sendEmail,
                        ToRecipients = toRecipients,
                        CCRecipients = ccRecipients
                    });

                return McpToolResults.Success(
                    $"Scheduled recurring bulk delete '{jobName}' on '{logicalName}' ({normalizedRecurrence}, start {startUtc:O}). Job ID: {response.JobId:D}.",
                    new
                    {
                        action,
                        status = "scheduled",
                        jobId = response.JobId,
                        jobName,
                        entityName = logicalName,
                        recurrencePattern = normalizedRecurrence,
                        startDateTimeUtc = startUtc.ToString("O"),
                        timeZone = resolvedTimeZoneId,
                        estimatedCount,
                        countExceeded5000,
                        sendEmail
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

        // ── L581.2: list_schedules (Read-only) ──────────────────────────────

        internal static CallToolResult ListSchedules(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload)
        {
            try
            {
                var filterEntity = (payload.GetNullableString("entity_name") ?? entityName)?.Trim();
                var includeCompleted = payload.GetBool("include_completed", false);
                var maxRecords = Math.Clamp(payload.GetInt("max_records", 50), 1, 200);

                var orgService = connection.OrgService;
                if (!string.IsNullOrWhiteSpace(filterEntity))
                {
                    var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, filterEntity, "manage_data(resource='bulk', action='list_schedules')");
                    if (resolved.IsSuccess)
                        filterEntity = resolved.Value.LogicalName;
                }

                var bulkQuery = new QueryExpression("bulkdeleteoperation")
                {
                    TopCount = maxRecords,
                    ColumnSet = new ColumnSet(
                        "bulkdeleteoperationid", "asyncoperationid", "name", "statecode", "statuscode",
                        "isrecurring", "nextrun", "createdon", "orderedquerysetxml", "successcount", "failurecount"),
                    Orders = { new OrderExpression("createdon", OrderType.Descending) }
                };
                if (!includeCompleted)
                    bulkQuery.Criteria.AddCondition("statecode", ConditionOperator.NotEqual, 3);

                var bulkRows = orgService.RetrieveMultiple(bulkQuery)?.Entities ?? new EntityCollection().Entities;

                // Query recurring bulk-delete asyncoperations to enrich recurrencepattern and catch jobs without bulkdeleteoperation rows yet.
                var asyncQuery = new QueryExpression("asyncoperation")
                {
                    TopCount = maxRecords,
                    ColumnSet = new ColumnSet(
                        "asyncoperationid", "name", "statecode", "statuscode",
                        "recurrencepattern", "recurrencestarttime", "postponeuntil", "createdon"),
                    Orders = { new OrderExpression("createdon", OrderType.Descending) }
                };
                asyncQuery.Criteria.AddCondition("operationtype", ConditionOperator.Equal, BulkDeleteAsyncOperationType);
                if (!includeCompleted)
                    asyncQuery.Criteria.AddCondition("statecode", ConditionOperator.NotEqual, 3);

                var asyncRows = orgService.RetrieveMultiple(asyncQuery)?.Entities ?? new EntityCollection().Entities;
                var asyncById = asyncRows.ToDictionary(e => e.Id);

                var schedules = new List<object>();
                var seenJobIds = new HashSet<Guid>();

                foreach (var row in bulkRows)
                {
                    var asyncRef = row.GetAttributeValue<EntityReference>("asyncoperationid");
                    var jobId = asyncRef?.Id ?? row.Id;
                    asyncById.TryGetValue(jobId, out var asyncRow);

                    var isRecurring = row.GetAttributeValue<bool?>("isrecurring") == true ||
                                      !string.IsNullOrWhiteSpace(asyncRow?.GetAttributeValue<string>("recurrencepattern"));
                    if (!isRecurring)
                        continue;

                    var queryXml = row.GetAttributeValue<string>("orderedquerysetxml");
                    var targetEntities = ExtractEntityNamesFromQueryXml(queryXml);
                    if (!string.IsNullOrWhiteSpace(filterEntity) &&
                        !targetEntities.Contains(filterEntity, StringComparer.OrdinalIgnoreCase) &&
                        !(row.GetAttributeValue<string>("name")?.Contains(filterEntity, StringComparison.OrdinalIgnoreCase) == true))
                        continue;

                    if (!seenJobIds.Add(jobId))
                        continue;

                    var stateVal = asyncRow?.GetAttributeValue<OptionSetValue>("statecode")?.Value
                                   ?? row.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                    var statusVal = asyncRow?.GetAttributeValue<OptionSetValue>("statuscode")?.Value
                                    ?? row.GetAttributeValue<OptionSetValue>("statuscode")?.Value;

                    schedules.Add(new
                    {
                        jobId,
                        bulkDeleteOperationId = row.Id,
                        name = row.GetAttributeValue<string>("name") ?? asyncRow?.GetAttributeValue<string>("name"),
                        stateCode = stateVal,
                        state = FormatAsyncState(stateVal),
                        statusCode = statusVal,
                        status = FormatAsyncStatus(statusVal),
                        isRecurring = true,
                        recurrencePattern = asyncRow?.GetAttributeValue<string>("recurrencepattern"),
                        nextRun = row.GetAttributeValue<DateTime?>("nextrun") ?? asyncRow?.GetAttributeValue<DateTime?>("postponeuntil"),
                        createdOn = row.GetAttributeValue<DateTime?>("createdon") ?? asyncRow?.GetAttributeValue<DateTime?>("createdon"),
                        successCount = row.GetAttributeValue<int?>("successcount"),
                        failureCount = row.GetAttributeValue<int?>("failurecount"),
                        targetEntities
                    });
                }

                // Include recurring asyncoperations that do not yet have a bulkdeleteoperation row.
                foreach (var asyncRow in asyncRows)
                {
                    if (!seenJobIds.Add(asyncRow.Id))
                        continue;
                    var pattern = asyncRow.GetAttributeValue<string>("recurrencepattern");
                    if (string.IsNullOrWhiteSpace(pattern))
                        continue;
                    var name = asyncRow.GetAttributeValue<string>("name");
                    if (!string.IsNullOrWhiteSpace(filterEntity) &&
                        !(name?.Contains(filterEntity, StringComparison.OrdinalIgnoreCase) == true))
                        continue;

                    var stateVal = asyncRow.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                    var statusVal = asyncRow.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                    schedules.Add(new
                    {
                        jobId = asyncRow.Id,
                        bulkDeleteOperationId = (Guid?)null,
                        name,
                        stateCode = stateVal,
                        state = FormatAsyncState(stateVal),
                        statusCode = statusVal,
                        status = FormatAsyncStatus(statusVal),
                        isRecurring = true,
                        recurrencePattern = pattern,
                        nextRun = asyncRow.GetAttributeValue<DateTime?>("postponeuntil") ?? asyncRow.GetAttributeValue<DateTime?>("recurrencestarttime"),
                        createdOn = asyncRow.GetAttributeValue<DateTime?>("createdon"),
                        successCount = (int?)null,
                        failureCount = (int?)null,
                        targetEntities = Array.Empty<string>()
                    });
                }

                return McpToolResults.Success(
                    $"Found {schedules.Count} recurring bulk delete schedule(s) (read-only).",
                    new
                    {
                        action = "list_schedules",
                        status = "succeeded",
                        readOnly = true,
                        includeCompleted,
                        entityFilter = filterEntity,
                        count = schedules.Count,
                        schedules
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ── L581.2: cancel_schedule (UpdateRequest statecode=3, statuscode=32) ──

        internal static Task<CallToolResult> CancelScheduleAsync(
            ConnectionBundle connection,
            McpServer? server,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken) =>
            CancelScheduleAsync(connection, recordId, payload, InteractiveConfirmation.FormHandler(server), cancellationToken);

        internal static async Task<CallToolResult> CancelScheduleAsync(
            ConnectionBundle connection,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            const string action = "cancel_schedule";
            const string dataRecoveryNote =
                "Canceling a scheduled bulk delete stops future runs only; it does NOT restore records deleted by previous runs.";
            try
            {
                var candidates = new[]
                {
                    payload.GetNullableString("job_id")?.Trim(),
                    payload.GetNullableString("async_operation_id")?.Trim(),
                    payload.GetNullableString("record_id")?.Trim(),
                    recordId?.Trim()
                }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                if (candidates.Length == 0)
                    return McpToolResults.Error("Provide job_id (or async_operation_id / record_id) as a valid non-empty GUID.");
                if (candidates.Length > 1)
                    return McpToolResults.Error("Conflicting job IDs were supplied across job_id, async_operation_id, and record_id.");
                if (!Guid.TryParse(candidates[0], out var jobId) || jobId == Guid.Empty)
                    return McpToolResults.Error($"Invalid job_id '{candidates[0]}'. Must be a non-empty GUID.");

                var isDryRun = connection.Options.DryRun || connection.Context.MutationsBlocked || payload.GetBool("dry_run", false);
                var orgService = connection.OrgService;

                var asyncOp = orgService.Retrieve(
                    "asyncoperation",
                    jobId,
                    new ColumnSet("name", "operationtype", "statecode", "statuscode", "recurrencepattern", "postponeuntil"));

                var name = asyncOp.GetAttributeValue<string>("name") ?? jobId.ToString("D");
                var currentState = asyncOp.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var currentStatus = asyncOp.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var recurrence = asyncOp.GetAttributeValue<string>("recurrencepattern");

                // State 3 = Completed (Succeeded=30, Failed=31, Canceled=32) cannot be canceled again.
                if (currentState == 3 || currentStatus is 30 or 31 or 32)
                {
                    return McpToolResults.Error(
                        $"Bulk delete schedule '{name}' ({jobId:D}) is already in terminal state '{FormatAsyncState(currentState)}/{FormatAsyncStatus(currentStatus)}' (statecode={currentState}, statuscode={currentStatus}) and cannot be canceled.",
                        "Only open/waiting/ready/suspended schedules (statecode 0, 1, or 2) can be canceled.");
                }

                if (isDryRun)
                {
                    return McpToolResults.DryRun(
                        $"DRY-RUN preview: would cancel bulk delete schedule '{name}' ({jobId:D}) via UpdateRequest (statecode=3 Completed, statuscode=32 Canceled). {dataRecoveryNote}",
                        new
                        {
                            action,
                            status = "not_executed",
                            dryRun = true,
                            executed = false,
                            jobId,
                            name,
                            recurrencePattern = recurrence,
                            currentStateCode = currentState,
                            currentStatusCode = currentStatus,
                            targetStateCode = 3,
                            targetStatusCode = 32,
                            dataRecoveryNote
                        });
                }

                var confirmMessage =
                    $"Cancel bulk delete schedule \"{name}\" ({jobId:D}) in {connection.EnvFolderName}?\n" +
                    "• Updates asyncoperation to Completed/Canceled (statecode=3, statuscode=32); does NOT delete the job record.\n" +
                    $"• {dataRecoveryNote}";
                var confirmation = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmCancelSchedule",
                    "Yes, cancel this schedule",
                    cancellationToken,
                    connection.Context.BypassElicitation,
                    actionDescription: $"Cancel bulk delete schedule '{name}' ({jobId:D})").ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                {
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Canceling bulk delete schedule '{name}' ({jobId:D})",
                        new
                        {
                            action,
                            jobId,
                            name,
                            dataRecoveryNote
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();
                var updateRequest = new UpdateRequest
                {
                    Target = new Entity("asyncoperation", jobId)
                    {
                        ["statecode"] = new OptionSetValue(3),   // Completed
                        ["statuscode"] = new OptionSetValue(32)  // Canceled
                    }
                };
                DataverseMutationExecutor.Execute(connection.Context, orgService, updateRequest);

                return McpToolResults.Success(
                    $"Canceled bulk delete schedule '{name}' ({jobId:D}) via UpdateRequest (statecode=3, statuscode=32). {dataRecoveryNote}",
                    new
                    {
                        action,
                        status = "canceled",
                        jobId,
                        name,
                        recurrencePattern = recurrence,
                        stateCode = 3,
                        statusCode = 32,
                        dataRecoveryNote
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

        // ── L442.4: transaction (Bounded Atomic ExecuteTransactionRequest) ──

        internal static Task<CallToolResult> TransactionAsync(
            ConnectionBundle connection,
            McpServer? server,
            McpPayload payload,
            CancellationToken cancellationToken) =>
            TransactionAsync(connection, payload, InteractiveConfirmation.FormHandler(server), cancellationToken);

        internal static async Task<CallToolResult> TransactionAsync(
            ConnectionBundle connection,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            const string action = "transaction";
            const string toolLabel = "manage_data(resource='bulk', action='transaction')";
            const string externalSideEffectsWarning =
                "Dataverse rolled back all in-transaction database changes, but external side effects outside the SQL transaction (such as outbound webhooks, external HTTP calls in synchronous plug-ins, or external queues) cannot be automatically rolled back.";
            try
            {
                if (!TryReadOperationsArray(payload, out var opElements, out var arrayError))
                    return McpToolResults.Error(arrayError!);

                var bypassCustomLogic = payload.GetBool("bypass_custom_logic", false);
                var isDryRun = connection.Options.DryRun || connection.Context.MutationsBlocked || payload.GetBool("dry_run", false);

                var orgService = connection.OrgService;
                if (bypassCustomLogic && RoleGateHelper.EnsureBypassCustomLogicAllowed(orgService) is { } gateError)
                    return gateError;

                var entityMetaCache = new Dictionary<string, EntityMetadata>(StringComparer.OrdinalIgnoreCase);
                EntityMetadata? ResolveAndValidateTransactionalTable(string rawTable, out string? error)
                {
                    var trimmed = rawTable.Trim();
                    if (entityMetaCache.TryGetValue(trimmed, out var cached))
                    {
                        error = null;
                        return cached;
                    }

                    // Fast check known Elastic table names even before metadata lookup.
                    if (KnownElasticTables.Contains(trimmed))
                    {
                        error = $"Table '{trimmed}' is an Elastic table and is excluded from atomic ExecuteTransactionRequest.";
                        return null;
                    }

                    var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, trimmed, toolLabel, out var catalog);
                    if (!resolved.IsSuccess)
                    {
                        error = resolved.Error ?? $"Table '{trimmed}' was not found.";
                        return null;
                    }

                    EntityParserHelper.SeedTargetEntities(orgService, catalog);
                    var logicalName = resolved.Value.LogicalName;
                    if (entityMetaCache.TryGetValue(logicalName, out var cachedLogical))
                    {
                        entityMetaCache[trimmed] = cachedLogical;
                        error = null;
                        return cachedLogical;
                    }

                    if (KnownElasticTables.Contains(logicalName))
                    {
                        error = $"Table '{logicalName}' is an Elastic table and is excluded from atomic ExecuteTransactionRequest.";
                        return null;
                    }

                    // Retrieve fresh entity-level metadata to inspect TableType / DataProviderId.
                    var entityMeta = ((RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(
                        orgService,
                        new RetrieveEntityRequest
                        {
                            LogicalName = logicalName,
                            EntityFilters = EntityFilters.Entity,
                            RetrieveAsIfPublished = false
                        })).EntityMetadata ?? resolved.Value;

                    var tableType = GetTablesTool.ResolveTableType(entityMeta);
                    if (string.Equals(tableType, "Elastic", StringComparison.OrdinalIgnoreCase) ||
                        entityMeta.DataProviderId == GetTablesTool.ElasticDataProviderId)
                    {
                        error = $"Table '{logicalName}' is an Elastic table (TableType='{tableType}') and is excluded from atomic ExecuteTransactionRequest.";
                        return null;
                    }

                    if (string.Equals(tableType, "Virtual", StringComparison.OrdinalIgnoreCase) ||
                        (entityMeta.DataProviderId.HasValue && entityMeta.DataProviderId.Value != Guid.Empty) ||
                        (entityMeta.DataSourceId.HasValue && entityMeta.DataSourceId.Value != Guid.Empty))
                    {
                        error = $"Table '{logicalName}' uses an external/virtual data provider (TableType='{tableType}') that does not guarantee atomic Dataverse transactions.";
                        return null;
                    }

                    entityMetaCache[trimmed] = entityMeta;
                    entityMetaCache[logicalName] = entityMeta;
                    error = null;
                    return entityMeta;
                }

                // Validate ALL operations up front before sending operation 0.
                var prepared = new List<PreparedTransactionOp>(opElements.Length);
                var validationErrors = new List<object>();
                var seenAssociationLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var hasDeletes = false;

                for (var i = 0; i < opElements.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var el = opElements[i];
                    if (el.ValueKind != JsonValueKind.Object)
                    {
                        validationErrors.Add(new { index = i, error = "Each operation must be a JSON object." });
                        continue;
                    }

                    var rawOp = GetStringProperty(el, "operation", "action", "op")?.Trim().ToLowerInvariant();
                    if (string.IsNullOrWhiteSpace(rawOp) || !AllowedTransactionOperations.Contains(rawOp))
                    {
                        validationErrors.Add(new
                        {
                            index = i,
                            operation = rawOp,
                            error = $"Unsupported or disallowed transaction operation '{rawOp ?? ""}'. Allowed operations: create, update, delete, associate, disassociate, set_state, assign. Arbitrary SDK requests and nested batches are rejected."
                        });
                        continue;
                    }

                    var rawEntity = GetStringProperty(el, "entity", "entity_name", "entityName");
                    if (string.IsNullOrWhiteSpace(rawEntity))
                    {
                        validationErrors.Add(new { index = i, operation = rawOp, error = "Operation 'entity' is required." });
                        continue;
                    }

                    // Check ProtectedSystemTables before any write (fast check + post-resolve check).
                    if (ProtectedSystemTables.CheckRecordMutation(rawEntity.Trim(), $"transaction {rawOp}") is { } fastProtected)
                    {
                        validationErrors.Add(new { index = i, operation = rawOp, entity = rawEntity.Trim(), error = fastProtected.Message });
                        continue;
                    }

                    var entityMeta = ResolveAndValidateTransactionalTable(rawEntity, out var tableError);
                    if (entityMeta == null)
                    {
                        validationErrors.Add(new { index = i, operation = rawOp, entity = rawEntity.Trim(), error = tableError });
                        continue;
                    }

                    var logicalName = entityMeta.LogicalName;
                    if (ProtectedSystemTables.CheckRecordMutation(logicalName, $"transaction {rawOp}") is { } resolvedProtected)
                    {
                        validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = resolvedProtected.Message });
                        continue;
                    }

                    if (!TryExtractOptionalRowVersion(el, out var rowVersion, out var rvErr))
                    {
                        validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = rvErr });
                        continue;
                    }

                    OrganizationRequest? sdkRequest = null;
                    Guid? targetId = null;
                    string? relatedEntityLogical = null;

                    switch (rawOp)
                    {
                        case "create":
                        {
                            if (!TryGetPropertyIgnoreCase(el, out var fieldsEl, "fields") || fieldsEl.ValueKind != JsonValueKind.Object)
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = "create requires a non-empty 'fields' JSON object." });
                                continue;
                            }
                            Guid? optionalId = null;
                            var rawId = GetStringProperty(el, "id", "record_id");
                            if (!string.IsNullOrWhiteSpace(rawId))
                            {
                                if (!Guid.TryParse(rawId.Trim(), out var parsed) || parsed == Guid.Empty)
                                {
                                    validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = "Optional 'id' for create must be a non-empty GUID." });
                                    continue;
                                }
                                optionalId = parsed;
                            }
                            try
                            {
                                var entity = EntityParserHelper.ParseFieldsToEntity(orgService, logicalName, fieldsEl, optionalId);
                                targetId = optionalId;
                                sdkRequest = new CreateRequest { Target = entity };
                            }
                            catch (Exception ex)
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = ex.Message });
                                continue;
                            }
                            break;
                        }
                        case "update":
                        {
                            if (!TryParseRequiredGuid(el, out var id, out var idErr, "id", "record_id"))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = idErr });
                                continue;
                            }
                            if (!TryGetPropertyIgnoreCase(el, out var fieldsEl, "fields") || fieldsEl.ValueKind != JsonValueKind.Object)
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = "update requires a non-empty 'fields' JSON object." });
                                continue;
                            }
                            try
                            {
                                var entity = EntityParserHelper.ParseFieldsToEntity(orgService, logicalName, fieldsEl, id);
                                if (!string.IsNullOrEmpty(rowVersion))
                                    entity.RowVersion = rowVersion;
                                var req = new UpdateRequest { Target = entity };
                                if (!string.IsNullOrEmpty(rowVersion))
                                    req.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
                                targetId = id;
                                sdkRequest = req;
                            }
                            catch (Exception ex)
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = ex.Message });
                                continue;
                            }
                            break;
                        }
                        case "delete":
                        {
                            if (!TryParseRequiredGuid(el, out var id, out var idErr, "id", "record_id"))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = idErr });
                                continue;
                            }
                            hasDeletes = true;
                            var targetRef = new EntityReference(logicalName, id);
                            if (!string.IsNullOrEmpty(rowVersion))
                                targetRef.RowVersion = rowVersion;
                            var req = new DeleteRequest { Target = targetRef };
                            if (!string.IsNullOrEmpty(rowVersion))
                                req.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
                            targetId = id;
                            sdkRequest = req;
                            break;
                        }
                        case "set_state":
                        {
                            if (!TryParseRequiredGuid(el, out var id, out var idErr, "id", "record_id"))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = idErr });
                                continue;
                            }
                            if (!TryGetRequiredIntProperty(el, out var stateCode, out var stateErr, "statecode", "state") || stateCode < 0)
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = stateErr ?? $"Invalid statecode {stateCode}." });
                                continue;
                            }
                            if (!TryGetOptionalIntProperty(el, out var statusCode, out var statusErr, "statuscode", "status") ||
                                (statusCode.HasValue && statusCode.Value < 1))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = statusErr ?? $"Invalid statuscode {statusCode}." });
                                continue;
                            }
                            var entity = new Entity(logicalName, id)
                            {
                                ["statecode"] = new OptionSetValue(stateCode)
                            };
                            if (statusCode.HasValue)
                                entity["statuscode"] = new OptionSetValue(statusCode.Value);
                            if (!string.IsNullOrEmpty(rowVersion))
                                entity.RowVersion = rowVersion;
                            var req = new UpdateRequest { Target = entity };
                            if (!string.IsNullOrEmpty(rowVersion))
                                req.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
                            targetId = id;
                            sdkRequest = req;
                            break;
                        }
                        case "assign":
                        {
                            if (!TryParseRequiredGuid(el, out var id, out var idErr, "id", "record_id"))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = idErr });
                                continue;
                            }
                            if (!TryParseRequiredGuid(el, out var ownerId, out var ownerErr, "owner_id", "ownerId"))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = ownerErr });
                                continue;
                            }
                            var ownerType = GetStringProperty(el, "owner_type", "ownerType")?.Trim().ToLowerInvariant();
                            if (ownerType is not ("systemuser" or "team"))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = $"Invalid owner_type '{ownerType ?? ""}'. Must be 'systemuser' or 'team'." });
                                continue;
                            }
                            var entity = new Entity(logicalName, id)
                            {
                                ["ownerid"] = new EntityReference(ownerType, ownerId)
                            };
                            if (!string.IsNullOrEmpty(rowVersion))
                                entity.RowVersion = rowVersion;
                            var req = new UpdateRequest { Target = entity };
                            if (!string.IsNullOrEmpty(rowVersion))
                                req.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
                            targetId = id;
                            sdkRequest = req;
                            break;
                        }
                        case "associate":
                        case "disassociate":
                        {
                            if (!TryParseRequiredGuid(el, out var id, out var idErr, "id", "record_id"))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = idErr });
                                continue;
                            }
                            var relName = GetStringProperty(el, "relationship", "relationship_name")?.Trim();
                            if (string.IsNullOrWhiteSpace(relName))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = "relationship is required." });
                                continue;
                            }
                            var rawRelated = GetStringProperty(el, "related_entity", "related_entity_name")?.Trim();
                            if (string.IsNullOrWhiteSpace(rawRelated))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = "related_entity is required." });
                                continue;
                            }
                            if (ProtectedSystemTables.CheckRecordMutation(rawRelated, $"transaction {rawOp}") is { } fastRelProtected)
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = rawRelated, error = fastRelProtected.Message });
                                continue;
                            }
                            var relatedMeta = ResolveAndValidateTransactionalTable(rawRelated, out var relTableErr);
                            if (relatedMeta == null)
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = rawRelated, error = relTableErr });
                                continue;
                            }
                            relatedEntityLogical = relatedMeta.LogicalName;
                            if (ProtectedSystemTables.CheckRecordMutation(relatedEntityLogical, $"transaction {rawOp}") is { } relProtected)
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = relatedEntityLogical, error = relProtected.Message });
                                continue;
                            }
                            if (ProtectedSystemTables.CheckUserSettingsRelationship(logicalName, relatedEntityLogical, $"transaction {rawOp}") is { } usProtected)
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = usProtected.Message });
                                continue;
                            }
                            if (!TryParseRequiredGuid(el, out var relatedId, out var relIdErr, "related_id", "related_record_id"))
                            {
                                validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = relIdErr });
                                continue;
                            }
                            var roleRaw = GetStringProperty(el, "primary_entity_role", "primaryEntityRole")?.Trim();
                            EntityRole? role = null;
                            if (!string.IsNullOrWhiteSpace(roleRaw))
                            {
                                if (string.Equals(roleRaw, "Referencing", StringComparison.OrdinalIgnoreCase))
                                    role = EntityRole.Referencing;
                                else if (string.Equals(roleRaw, "Referenced", StringComparison.OrdinalIgnoreCase))
                                    role = EntityRole.Referenced;
                                else
                                {
                                    validationErrors.Add(new { index = i, operation = rawOp, entity = logicalName, error = $"Invalid primary_entity_role '{roleRaw}'. Must be 'Referencing' or 'Referenced'." });
                                    continue;
                                }
                            }

                            var linkKey = $"{rawOp}|{logicalName}|{id:D}|{relName}|{role?.ToString() ?? ""}|{relatedEntityLogical}|{relatedId:D}";
                            if (!seenAssociationLinks.Add(linkKey))
                            {
                                validationErrors.Add(new
                                {
                                    index = i,
                                    operation = rawOp,
                                    entity = logicalName,
                                    error = $"Duplicate {rawOp} link in transaction for {logicalName}({id:D}) -[{relName}]-> {relatedEntityLogical}({relatedId:D})."
                                });
                                continue;
                            }

                            var rel = new Relationship(relName);
                            if (role.HasValue)
                                rel.PrimaryEntityRole = role.Value;
                            var relRefs = new EntityReferenceCollection { new EntityReference(relatedEntityLogical, relatedId) };
                            targetId = id;
                            sdkRequest = rawOp == "associate"
                                ? new AssociateRequest
                                {
                                    Target = new EntityReference(logicalName, id),
                                    Relationship = rel,
                                    RelatedEntities = relRefs
                                }
                                : new DisassociateRequest
                                {
                                    Target = new EntityReference(logicalName, id),
                                    Relationship = rel,
                                    RelatedEntities = relRefs
                                };
                            break;
                        }
                    }

                    if (sdkRequest == null)
                        continue;

                    if (bypassCustomLogic)
                        sdkRequest.Parameters["BypassBusinessLogicExecution"] = BypassBusinessLogicValue;

                    prepared.Add(new PreparedTransactionOp(i, rawOp, logicalName, targetId, relatedEntityLogical, rowVersion, sdkRequest));
                }

                // Atomic all-or-nothing pre-flight gate: if ANY item is blocked/invalid, reject the whole batch with 0 writes.
                if (validationErrors.Count > 0)
                {
                    return McpToolResults.Error(
                        $"Transaction validation failed for {validationErrors.Count} of {opElements.Length} operation(s). Entire transaction was rejected with 0 writes.",
                        "Fix all blocked or invalid operations and retry. Atomic transactions are never partially executed or split.",
                        new
                        {
                            action,
                            status = "rejected",
                            executed = false,
                            operationCount = opElements.Length,
                            validationErrors
                        });
                }

                if (isDryRun)
                {
                    return McpToolResults.DryRun(
                        $"DRY-RUN preview: would execute {prepared.Count} operation(s) atomically in a single ExecuteTransactionRequest.",
                        new
                        {
                            action,
                            status = "not_executed",
                            dryRun = true,
                            executed = false,
                            operationCount = prepared.Count,
                            containsDeletes = hasDeletes,
                            bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                            operations = prepared.Select(p => new
                            {
                                index = p.Index,
                                operation = p.Operation,
                                entity = p.EntityLogical,
                                id = p.TargetId?.ToString("D"),
                                relatedEntity = p.RelatedEntityLogical,
                                rowVersion = p.RowVersion
                            }).ToArray()
                        });
                }

                var tablesList = string.Join(", ", prepared.Select(p => p.EntityLogical).Distinct(StringComparer.OrdinalIgnoreCase));
                var deleteNote = hasDeletes ? "\n• Includes DELETE operations (irreversible once committed unless Recycle Bin applies)." : "";
                var confirmMessage =
                    $"Execute atomic transaction with {prepared.Count} operation(s) on [{tablesList}] in {connection.EnvFolderName}?{deleteNote}\n" +
                    "All in-transaction database writes commit or roll back together.";
                var confirmation = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmTransaction",
                    "Yes, execute atomic transaction",
                    cancellationToken,
                    connection.Context.BypassElicitation,
                    actionDescription: $"Atomic transaction ({prepared.Count} operation(s))").ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                {
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Atomic transaction ({prepared.Count} operation(s) on {tablesList})",
                        new
                        {
                            action,
                            operationCount = prepared.Count,
                            executed = false
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();
                var txRequest = new ExecuteTransactionRequest
                {
                    Requests = new OrganizationRequestCollection(),
                    ReturnResponses = true
                };
                foreach (var op in prepared)
                    txRequest.Requests.Add(op.Request);

                try
                {
                    var txResponse = (ExecuteTransactionResponse)DataverseMutationExecutor.Execute(
                        connection.Context, orgService, txRequest);

                    var responses = txResponse?.Responses;
                    var results = new List<object>(prepared.Count);
                    for (var i = 0; i < prepared.Count; i++)
                    {
                        var op = prepared[i];
                        var resp = responses != null && i < responses.Count ? responses[i] : null;
                        Guid? createdId = resp is CreateResponse cr
                            ? cr.id
                            : resp?.Results.TryGetValue("id", out var idObj) == true && idObj is Guid g ? g : null;

                        results.Add(new
                        {
                            index = op.Index,
                            operation = op.Operation,
                            entity = op.EntityLogical,
                            id = (createdId ?? op.TargetId)?.ToString("D"),
                            relatedEntity = op.RelatedEntityLogical,
                            status = "committed"
                        });
                    }

                    return McpToolResults.Success(
                        $"Committed atomic transaction with {prepared.Count} operation(s) on [{tablesList}].",
                        new
                        {
                            action,
                            status = "committed",
                            operationCount = prepared.Count,
                            rolledBack = false,
                            bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                            results
                        });
                }
                catch (FaultException<OrganizationServiceFault> ex) when (ex.Detail is ExecuteTransactionFault txFault)
                {
                    var faultedIndex = txFault.FaultedRequestIndex;
                    var faultedOp = faultedIndex >= 0 && faultedIndex < prepared.Count
                        ? prepared[faultedIndex]
                        : null;
                    var faultMessage = string.IsNullOrWhiteSpace(txFault.Message) ? ex.Message : txFault.Message;

                    return McpToolResults.Failed(
                        $"Atomic transaction rolled back by Dataverse at operation index {faultedIndex}: {faultMessage}",
                        new
                        {
                            action,
                            status = "rolled_back",
                            rolledBack = true,
                            operationCount = prepared.Count,
                            faultedRequestIndex = faultedIndex,
                            faultedOperation = faultedOp == null ? null : new
                            {
                                index = faultedOp.Index,
                                operation = faultedOp.Operation,
                                entity = faultedOp.EntityLogical,
                                id = faultedOp.TargetId?.ToString("D")
                            },
                            errorCode = txFault.ErrorCode,
                            error = faultMessage,
                            externalSideEffectsWarning
                        });
                }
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

        // ── Shared Helpers ──────────────────────────────────────────────────

        private static List<string> ExtractEntityList(McpPayload payload, string? fallbackEntityName)
        {
            var result = new List<string>();
            var array = payload.GetStringArray("entities") ?? payload.GetStringArray("entity_names");
            if (array != null)
            {
                foreach (var entry in array)
                {
                    if (string.IsNullOrWhiteSpace(entry)) continue;
                    foreach (var part in entry.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                        result.Add(part);
                }
            }
            else if (!string.IsNullOrWhiteSpace(fallbackEntityName))
            {
                foreach (var part in fallbackEntityName.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    result.Add(part);
            }
            return result;
        }

        private static bool TryReadOperationsArray(McpPayload payload, out JsonElement[] elements, out string? error)
        {
            elements = [];
            error = null;

            var hasOps = payload.HasKey("operations");
            var hasOpsJson = payload.HasKey("operations_json");
            if (!hasOps && !hasOpsJson)
            {
                error = "Provide payload.operations (or payload.operations_json) as a non-empty JSON array.";
                return false;
            }
            if (hasOps && hasOpsJson)
            {
                error = "Provide either payload.operations or payload.operations_json, not both.";
                return false;
            }

            var key = hasOps ? "operations" : "operations_json";
            var raw = payload.GetJsonElement(key);
            if (raw == null)
            {
                error = $"payload.{key} cannot be null.";
                return false;
            }

            JsonElement arrEl;
            if (raw.Value.ValueKind == JsonValueKind.Array)
            {
                arrEl = raw.Value;
            }
            else if (raw.Value.ValueKind == JsonValueKind.String)
            {
                var text = raw.Value.GetString();
                if (string.IsNullOrWhiteSpace(text))
                {
                    error = $"payload.{key} must be a non-empty JSON array.";
                    return false;
                }
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        error = $"payload.{key} must be a JSON array.";
                        return false;
                    }
                    arrEl = doc.RootElement.Clone();
                }
                catch (JsonException ex)
                {
                    error = $"payload.{key} contains invalid JSON: {ex.Message}";
                    return false;
                }
            }
            else
            {
                error = $"payload.{key} must be a JSON array.";
                return false;
            }

            elements = arrEl.EnumerateArray().Select(e => e.Clone()).ToArray();
            if (elements.Length == 0)
            {
                error = $"payload.{key} is empty. Provide 1 to {MaxTransactionOperations} operations.";
                return false;
            }
            if (elements.Length > MaxTransactionOperations)
            {
                error = $"payload.{key} has {elements.Length} operations. Maximum atomic transaction size is {MaxTransactionOperations} (atomic batches are never split).";
                return false;
            }
            return true;
        }

        private static bool HasFilterConditions(string fetchXml)
        {
            try
            {
                var doc = XDocument.Parse(fetchXml);
                return doc.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "condition", StringComparison.OrdinalIgnoreCase))
                    .Any(c => !c.Ancestors().Any(a =>
                        string.Equals(a.Name.LocalName, "link-entity", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(a.Attribute("link-type")?.Value?.Trim(), "outer", StringComparison.OrdinalIgnoreCase)));
            }
            catch
            {
                return false;
            }
        }

        internal static bool TryValidateRecurrencePattern(string? raw, out string normalized, out string? error)
        {
            normalized = "";
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "payload.recurrence_pattern is required for schedule_delete.";
                return false;
            }

            var tokens = raw.Trim().Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0)
            {
                error = "payload.recurrence_pattern is empty.";
                return false;
            }

            var normalizedParts = new List<string>(tokens.Length);
            var hasFreq = false;
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var token in tokens)
            {
                var eqIdx = token.IndexOf('=');
                if (eqIdx <= 0 || eqIdx == token.Length - 1)
                {
                    error = $"Invalid recurrence_pattern segment '{token}'. Expected KEY=VALUE pairs separated by ';'.";
                    return false;
                }

                var key = token[..eqIdx].Trim().ToUpperInvariant();
                var val = token[(eqIdx + 1)..].Trim().ToUpperInvariant();
                if (!AllowedRecurrenceKeys.Contains(key))
                {
                    error = $"Unsupported recurrence_pattern key '{key}'.";
                    return false;
                }
                if (!seenKeys.Add(key))
                {
                    error = $"Duplicate recurrence_pattern key '{key}'.";
                    return false;
                }

                if (key == "FREQ")
                {
                    if (!AllowedRecurrenceFrequencies.Contains(val))
                    {
                        error = $"Unsupported FREQ '{val}'. Allowed frequencies: DAILY, WEEKLY, MONTHLY, YEARLY.";
                        return false;
                    }
                    hasFreq = true;
                }
                else if (key == "INTERVAL")
                {
                    if (!int.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out var interval) || interval < 1 || interval > 365)
                    {
                        error = $"Invalid INTERVAL '{val}'. Must be an integer between 1 and 365.";
                        return false;
                    }
                }
                else if (key == "COUNT")
                {
                    if (!int.TryParse(val, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1)
                    {
                        error = $"Invalid COUNT '{val}'. Must be a positive integer.";
                        return false;
                    }
                }

                normalizedParts.Add($"{key}={val}");
            }

            if (!hasFreq)
            {
                error = "recurrence_pattern must include FREQ (DAILY, WEEKLY, MONTHLY, or YEARLY).";
                return false;
            }

            normalized = string.Join(';', normalizedParts) + ";";
            return true;
        }

        internal static bool TryParseStartDateTimeUtc(
            string? rawStart,
            string? rawTimeZone,
            out DateTime startUtc,
            out string resolvedTimeZoneId,
            out string? error)
        {
            startUtc = default;
            resolvedTimeZoneId = "UTC";
            error = null;

            TimeZoneInfo tz = TimeZoneInfo.Utc;
            if (!string.IsNullOrWhiteSpace(rawTimeZone))
            {
                try
                {
                    tz = TimeZoneInfo.FindSystemTimeZoneById(rawTimeZone.Trim());
                    resolvedTimeZoneId = tz.Id;
                }
                catch (Exception)
                {
                    error = $"Invalid time_zone '{rawTimeZone.Trim()}'. Provide a valid IANA or Windows timezone identifier (e.g. 'UTC', 'Asia/Ho_Chi_Minh', 'SE Asia Standard Time').";
                    return false;
                }
            }

            if (string.IsNullOrWhiteSpace(rawStart))
            {
                startUtc = DateTime.UtcNow.AddMinutes(5);
                return true;
            }

            var trimmed = rawStart.Trim();
            var hasExplicitOffset = trimmed.EndsWith("Z", StringComparison.OrdinalIgnoreCase) ||
                                    (trimmed.Length >= 6 && (trimmed[^6] == '+' || trimmed[^6] == '-') && trimmed[^3] == ':');

            if (hasExplicitOffset)
            {
                if (!DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                {
                    error = $"Invalid start_date_time '{trimmed}'. Use ISO-8601 format (e.g. '2026-05-01T02:00:00Z' or '2026-05-01T09:00:00').";
                    return false;
                }
                startUtc = dto.UtcDateTime;
                return true;
            }

            if (!DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localDt))
            {
                error = $"Invalid start_date_time '{trimmed}'. Use ISO-8601 format (e.g. '2026-05-01T02:00:00Z' or '2026-05-01T09:00:00').";
                return false;
            }

            var unspecified = DateTime.SpecifyKind(localDt, DateTimeKind.Unspecified);
            startUtc = TimeZoneInfo.ConvertTimeToUtc(unspecified, tz);
            return true;
        }

        private static bool TryParseGuidArray(McpPayload payload, string key, out Guid[] guids, out string? error)
        {
            guids = [];
            error = null;
            if (!payload.HasKey(key))
                return true;

            var strings = payload.GetStringArray(key);
            if (strings == null || strings.Length == 0)
                return true;

            var list = new List<Guid>(strings.Length);
            foreach (var raw in strings)
            {
                if (!Guid.TryParse(raw?.Trim(), out var gid) || gid == Guid.Empty)
                {
                    error = $"payload.{key} contains an invalid GUID '{raw}'.";
                    return false;
                }
                list.Add(gid);
            }
            guids = list.ToArray();
            return true;
        }

        private static DuplicateScheduleInfo? FindDuplicateActiveSchedule(
            IOrganizationService orgService,
            string logicalName,
            string jobName,
            string normalizedFilterSignature)
        {
            try
            {
                var bulkQuery = new QueryExpression("bulkdeleteoperation")
                {
                    TopCount = 100,
                    ColumnSet = new ColumnSet("asyncoperationid", "name", "isrecurring", "nextrun", "orderedquerysetxml", "statecode")
                };
                bulkQuery.Criteria.AddCondition("statecode", ConditionOperator.NotEqual, 3);
                bulkQuery.Criteria.AddCondition("isrecurring", ConditionOperator.Equal, true);

                var bulkRows = orgService.RetrieveMultiple(bulkQuery)?.Entities ?? new EntityCollection().Entities;

                var asyncQuery = new QueryExpression("asyncoperation")
                {
                    TopCount = 100,
                    ColumnSet = new ColumnSet("asyncoperationid", "name", "recurrencepattern", "postponeuntil", "statecode")
                };
                asyncQuery.Criteria.AddCondition("operationtype", ConditionOperator.Equal, BulkDeleteAsyncOperationType);
                asyncQuery.Criteria.AddCondition("statecode", ConditionOperator.NotEqual, 3);
                var asyncRows = orgService.RetrieveMultiple(asyncQuery)?.Entities ?? new EntityCollection().Entities;
                var asyncById = asyncRows.ToDictionary(e => e.Id);

                foreach (var row in bulkRows)
                {
                    var asyncId = row.GetAttributeValue<EntityReference>("asyncoperationid")?.Id ?? row.Id;
                    asyncById.TryGetValue(asyncId, out var asyncRow);
                    var existingName = row.GetAttributeValue<string>("name") ?? asyncRow?.GetAttributeValue<string>("name") ?? "";
                    var existingXml = row.GetAttributeValue<string>("orderedquerysetxml");
                    var existingPattern = asyncRow?.GetAttributeValue<string>("recurrencepattern");
                    var nextRun = row.GetAttributeValue<DateTime?>("nextrun") ?? asyncRow?.GetAttributeValue<DateTime?>("postponeuntil");

                    if (!string.IsNullOrWhiteSpace(existingName) &&
                        string.Equals(existingName.Trim(), jobName.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return new DuplicateScheduleInfo(asyncId, existingName, existingPattern, nextRun);
                    }

                    if (!string.IsNullOrWhiteSpace(existingXml))
                    {
                        var existingEntities = ExtractEntityNamesFromQueryXml(existingXml);
                        var existingSig = NormalizeXmlSignature(existingXml);
                        if (existingEntities.Contains(logicalName, StringComparer.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(normalizedFilterSignature) &&
                            string.Equals(existingSig, normalizedFilterSignature, StringComparison.OrdinalIgnoreCase))
                        {
                            return new DuplicateScheduleInfo(asyncId, existingName, existingPattern, nextRun);
                        }
                    }
                }

                foreach (var asyncRow in asyncRows)
                {
                    var pattern = asyncRow.GetAttributeValue<string>("recurrencepattern");
                    if (string.IsNullOrWhiteSpace(pattern)) continue;
                    var existingName = asyncRow.GetAttributeValue<string>("name") ?? "";
                    if (string.Equals(existingName.Trim(), jobName.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return new DuplicateScheduleInfo(asyncRow.Id, existingName, pattern, asyncRow.GetAttributeValue<DateTime?>("postponeuntil"));
                    }
                }
            }
            catch
            {
                // If duplicate lookup query fails on a minimal environment, do not swallow later validation.
            }

            return null;
        }

        private static string NormalizeXmlSignature(string xml)
        {
            try
            {
                var doc = XDocument.Parse(xml);
                var conditions = doc.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "condition", StringComparison.OrdinalIgnoreCase))
                    .Select(c => string.Join("|",
                        c.Attributes()
                            .OrderBy(a => a.Name.LocalName, StringComparer.OrdinalIgnoreCase)
                            .Select(a => $"{a.Name.LocalName.ToLowerInvariant()}={a.Value.Trim()}")))
                    .OrderBy(s => s, StringComparer.OrdinalIgnoreCase);
                return string.Join(";", conditions);
            }
            catch
            {
                return xml.Trim();
            }
        }

        private static string[] ExtractEntityNamesFromQueryXml(string? xml)
        {
            if (string.IsNullOrWhiteSpace(xml))
                return [];
            try
            {
                var doc = XDocument.Parse(xml);
                return doc.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "entity", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Attribute("name")?.Value?.Trim())
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()!;
            }
            catch
            {
                return [];
            }
        }

        private static bool TryExtractOptionalRowVersion(JsonElement obj, out string? rowVersion, out string? error)
        {
            rowVersion = null;
            error = null;
            if (!TryGetPropertyIgnoreCase(obj, out var rvEl, "row_version", "rowVersion") || rvEl.ValueKind == JsonValueKind.Null)
                return true;

            if (rvEl.ValueKind == JsonValueKind.String)
            {
                var s = rvEl.GetString()?.Trim();
                if (string.IsNullOrEmpty(s))
                {
                    error = "row_version must be a non-empty string or positive integer.";
                    return false;
                }
                rowVersion = s;
                return true;
            }
            if (rvEl.ValueKind == JsonValueKind.Number && rvEl.TryGetInt64(out var num) && num > 0)
            {
                rowVersion = num.ToString(CultureInfo.InvariantCulture);
                return true;
            }
            error = "row_version must be a non-empty string or positive integer.";
            return false;
        }

        private static bool TryParseRequiredGuid(JsonElement obj, out Guid guid, out string? error, params string[] names)
        {
            guid = Guid.Empty;
            error = null;
            var raw = GetStringProperty(obj, names);
            if (!Guid.TryParse(raw?.Trim(), out guid) || guid == Guid.Empty)
            {
                error = $"Field '{names[0]}' must be a valid non-empty GUID.";
                return false;
            }
            return true;
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement obj, out JsonElement value, params string[] names)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                foreach (var name in names)
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }
            value = default;
            return false;
        }

        private static string? GetStringProperty(JsonElement obj, params string[] names)
        {
            if (!TryGetPropertyIgnoreCase(obj, out var el, names))
                return null;
            return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
        }

        private static bool TryGetRequiredIntProperty(JsonElement obj, out int value, out string? error, params string[] names)
        {
            value = 0;
            error = null;
            if (!TryGetPropertyIgnoreCase(obj, out var el, names) || el.ValueKind == JsonValueKind.Null)
            {
                error = $"Missing required integer field '{names[0]}'.";
                return false;
            }
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value))
                return true;
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return true;
            error = $"Field '{names[0]}' must be a valid integer.";
            return false;
        }

        private static bool TryGetOptionalIntProperty(JsonElement obj, out int? value, out string? error, params string[] names)
        {
            value = null;
            error = null;
            if (!TryGetPropertyIgnoreCase(obj, out var el, names) || el.ValueKind == JsonValueKind.Null)
                return true;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var parsed))
            {
                value = parsed;
                return true;
            }
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedStr))
            {
                value = parsedStr;
                return true;
            }
            error = $"Field '{names[0]}' must be a valid integer when provided.";
            return false;
        }

        private static string FormatAsyncState(int? state) => state switch
        {
            0 => "Ready",
            1 => "Suspended",
            2 => "Locked",
            3 => "Completed",
            _ => "Unknown"
        };

        private static string FormatAsyncStatus(int? status) => status switch
        {
            0 => "Waiting For Resources",
            10 => "Waiting",
            20 => "In Progress",
            21 => "Pausing",
            22 => "Canceling",
            30 => "Succeeded",
            31 => "Failed",
            32 => "Canceled",
            _ => "Unknown"
        };

        private sealed record DuplicateScheduleInfo(Guid JobId, string Name, string? RecurrencePattern, DateTime? NextRun);

        private sealed record PreparedTransactionOp(
            int Index,
            string Operation,
            string EntityLogical,
            Guid? TargetId,
            string? RelatedEntityLogical,
            string? RowVersion,
            OrganizationRequest Request);
    }
}
