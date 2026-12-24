#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics
{
    internal static class SolutionHistoryInspector
    {
        private const int DefaultMaxRecords = 50;
        private const int MaxAllowedRecords = 500;
        private const int MaxMessageLength = 2000;
        private const int PrivilegeDeniedErrorCode = unchecked((int)0x80040220);
        private const int MissingPrivilegeErrorCode = unchecked((int)0x80048306);
        private const int AccessCheckFailedErrorCode = unchecked((int)0x8004021F);

        internal static readonly string[] OptionKeys =
        [
            "action", "solution_name", "import_job_id", "async_operation_id",
            "from_date", "to_date", "status", "operation", "page", "cursor"
        ];

        private static readonly HashSet<string> ValidActions = new(StringComparer.OrdinalIgnoreCase)
        {
            "history", "import_log"
        };

        private static readonly Dictionary<string, int> OperationCodeMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["import"] = 0,
            ["uninstall"] = 1,
            ["export"] = 2,
            ["publish"] = 3
        };

        internal static CallToolResult Inspect(
            IOrganizationService orgService,
            string? recordId,
            int? maxRecords,
            McpPayload options,
            CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var rawAction = options.GetNullableString("action")?.Trim();
                var rawImportJobId = options.GetNullableString("import_job_id")?.Trim();
                var trimmedRecordId = string.IsNullOrWhiteSpace(recordId) ? null : recordId.Trim();

                string action;
                if (!string.IsNullOrWhiteSpace(rawAction))
                {
                    action = rawAction.ToLowerInvariant();
                }
                else if (!string.IsNullOrWhiteSpace(rawImportJobId) ||
                         (trimmedRecordId != null && Guid.TryParse(trimmedRecordId, out var parsedId) && parsedId != Guid.Empty))
                {
                    action = "import_log";
                }
                else
                {
                    action = "history";
                }

                if (!ValidActions.Contains(action))
                    return McpToolResults.Error(
                        $"Invalid options.action '{rawAction}'.",
                        "Valid values: 'history' (default), 'import_log'.");

                return action == "import_log"
                    ? RunImportLog(orgService, trimmedRecordId, options, cancellationToken)
                    : RunHistory(orgService, trimmedRecordId, maxRecords, options, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check options types and retry.");
            }
            catch (Exception ex) when (IsPermissionDenied(ex))
            {
                return BuildPermissionDeniedError(ex);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static CallToolResult InspectHistory(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var maxRecords = payload.HasKey("max_records") ? payload.GetInt("max_records", DefaultMaxRecords) : (int?)null;
                return RunHistory(orgService, string.IsNullOrWhiteSpace(target) ? null : target.Trim(), maxRecords, payload, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check payload types and retry.");
            }
            catch (Exception ex) when (IsPermissionDenied(ex))
            {
                return BuildPermissionDeniedError(ex);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static CallToolResult InspectImportLog(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return RunImportLog(orgService, string.IsNullOrWhiteSpace(target) ? null : target.Trim(), payload, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check payload types and retry.");
            }
            catch (Exception ex) when (IsPermissionDenied(ex))
            {
                return BuildPermissionDeniedError(ex);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult RunHistory(
            IOrganizationService orgService,
            string? recordIdOrTarget,
            int? maxRecords,
            McpPayload options,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var effectiveMaxRecords = maxRecords ?? DefaultMaxRecords;
            if (effectiveMaxRecords is < 1 or > MaxAllowedRecords)
                return McpToolResults.Error($"max_records must be between 1 and {MaxAllowedRecords} for solution history.");

            var solutionName = options.GetNullableString("solution_name")?.Trim();
            if (string.IsNullOrWhiteSpace(solutionName) && !string.IsNullOrWhiteSpace(recordIdOrTarget))
                solutionName = recordIdOrTarget;
            if (string.IsNullOrWhiteSpace(solutionName))
                solutionName = null;

            var rawStatus = options.GetNullableString("status")?.Trim();
            var normalizedStatus = string.IsNullOrWhiteSpace(rawStatus) ? "all" : rawStatus.ToLowerInvariant();
            bool? resultFilter = null;
            int? statusCodeFilter = null;
            switch (normalizedStatus)
            {
                case "all":
                    break;
                case "succeeded":
                case "success":
                    normalizedStatus = "succeeded";
                    resultFilter = true;
                    break;
                case "failed":
                case "failure":
                case "error":
                    normalizedStatus = "failed";
                    resultFilter = false;
                    break;
                case "running":
                case "in_progress":
                case "started":
                    normalizedStatus = "running";
                    statusCodeFilter = 0;
                    break;
                default:
                    return McpToolResults.Error(
                        $"Invalid status '{rawStatus}'.",
                        "Valid values: 'all', 'succeeded', 'failed', 'running'.");
            }

            var rawOperation = options.GetNullableString("operation")?.Trim();
            string? normalizedOperation = null;
            int? operationCode = null;
            if (!string.IsNullOrWhiteSpace(rawOperation))
            {
                if (OperationCodeMap.TryGetValue(rawOperation, out var mappedOp))
                {
                    normalizedOperation = rawOperation.ToLowerInvariant();
                    operationCode = mappedOp;
                }
                else if (int.TryParse(rawOperation, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedOp) && parsedOp >= 0)
                {
                    normalizedOperation = parsedOp.ToString(CultureInfo.InvariantCulture);
                    operationCode = parsedOp;
                }
                else
                {
                    return McpToolResults.Error(
                        $"Invalid operation '{rawOperation}'.",
                        "Valid values: 'import', 'uninstall', 'export', 'publish', or a non-negative operation code.");
                }
            }

            DateTime? fromUtc = null;
            DateTime? toUtc = null;
            var rawFromDate = options.GetNullableString("from_date")?.Trim();
            var rawToDate = options.GetNullableString("to_date")?.Trim();
            if (!string.IsNullOrWhiteSpace(rawFromDate))
            {
                if (!TryParseUtcDate(rawFromDate, out var parsedFrom))
                    return McpToolResults.Error($"Invalid from_date '{rawFromDate}'.", "Use ISO-8601 format, e.g. '2026-01-01T00:00:00Z'.");
                fromUtc = parsedFrom;
            }
            if (!string.IsNullOrWhiteSpace(rawToDate))
            {
                if (!TryParseUtcDate(rawToDate, out var parsedTo))
                    return McpToolResults.Error($"Invalid to_date '{rawToDate}'.", "Use ISO-8601 format, e.g. '2026-01-02T00:00:00Z'.");
                toUtc = parsedTo;
            }
            if (fromUtc.HasValue && toUtc.HasValue && fromUtc.Value > toUtc.Value)
                return McpToolResults.Error("from_date must be earlier than or equal to to_date.");

            int? requestedPage = null;
            if (options.HasKey("page"))
            {
                requestedPage = options.GetInt("page", 1);
                if (requestedPage < 1)
                    return McpToolResults.Error("page must be greater than or equal to 1.");
            }

            SolutionHistoryCursor? cursor = null;
            var rawCursor = options.GetNullableString("cursor")?.Trim();
            if (!string.IsNullOrWhiteSpace(rawCursor))
            {
                if (!TryDecodeCursor(rawCursor, out cursor) || cursor == null)
                    return McpToolResults.Error(
                        "Invalid cursor for solution history.",
                        "Pass the exact nextCursor returned by a previous solution history call.");

                if (!string.Equals(cursor.SolutionName, solutionName, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(cursor.Status, normalizedStatus, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(cursor.Operation, normalizedOperation, StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        "cursor does not match the current solution_name, status, or operation filters.",
                        "Request page 1 without cursor when changing filters.");
                }
            }

            var effectivePage = cursor?.Page ?? requestedPage ?? 1;
            var pagingCookie = cursor?.Cookie;

            // Always query msdyn_solutionhistory — never substitute asyncoperation as full solution history.
            var query = new QueryExpression("msdyn_solutionhistory")
            {
                ColumnSet = new ColumnSet(
                    "msdyn_solutionhistoryid",
                    "msdyn_name",
                    "msdyn_solutionversion",
                    "msdyn_operation",
                    "msdyn_suboperation",
                    "msdyn_status",
                    "msdyn_result",
                    "msdyn_starttime",
                    "msdyn_endtime",
                    "msdyn_totaltime",
                    "msdyn_exceptionmessage",
                    "msdyn_errorcode",
                    "msdyn_ismanaged",
                    "msdyn_isoverwriteunmanagedcustomizations",
                    "msdyn_ispatch",
                    "msdyn_publishername",
                    "msdyn_activityid",
                    "msdyn_correlationid"),
                PageInfo = new PagingInfo
                {
                    Count = effectiveMaxRecords,
                    PageNumber = effectivePage,
                    PagingCookie = pagingCookie
                },
                Orders =
                {
                    new OrderExpression("msdyn_starttime", OrderType.Descending)
                }
            };

            if (!string.IsNullOrWhiteSpace(solutionName))
                query.Criteria.AddCondition("msdyn_name", ConditionOperator.Equal, solutionName);
            if (fromUtc.HasValue)
                query.Criteria.AddCondition("msdyn_starttime", ConditionOperator.GreaterEqual, fromUtc.Value);
            if (toUtc.HasValue)
                query.Criteria.AddCondition("msdyn_starttime", ConditionOperator.LessEqual, toUtc.Value);
            if (resultFilter.HasValue)
                query.Criteria.AddCondition("msdyn_result", ConditionOperator.Equal, resultFilter.Value);
            if (statusCodeFilter.HasValue)
                query.Criteria.AddCondition("msdyn_status", ConditionOperator.Equal, statusCodeFilter.Value);
            if (operationCode.HasValue)
                query.Criteria.AddCondition("msdyn_operation", ConditionOperator.Equal, operationCode.Value);

            var response = orgService.RetrieveMultiple(query) ?? new EntityCollection();
            var items = response.Entities.Select(FormatHistoryItem).ToArray();

            var hasMore = response.MoreRecords;
            string? nextCursor = null;
            if (hasMore && !string.IsNullOrWhiteSpace(response.PagingCookie) &&
                !string.Equals(response.PagingCookie, pagingCookie, StringComparison.Ordinal) &&
                items.Length > 0)
            {
                nextCursor = EncodeCursor(new SolutionHistoryCursor(
                    effectivePage + 1,
                    response.PagingCookie,
                    solutionName,
                    normalizedStatus,
                    normalizedOperation));
            }

            var scopeDesc = solutionName != null ? $"solution '{solutionName}'" : "all solutions";
            var summary = items.Length == 0
                ? $"0 solution history entries found for {scopeDesc} (source=msdyn_solutionhistory, page={effectivePage})."
                : $"Found {items.Length} solution history {(items.Length == 1 ? "entry" : "entries")} for {scopeDesc} (source=msdyn_solutionhistory, page={effectivePage}, hasMore={hasMore}).";

            return McpToolResults.Success(summary, new
            {
                action = "history",
                source = "msdyn_solutionhistory",
                solutionName,
                statusFilter = normalizedStatus == "all" ? null : normalizedStatus,
                operationFilter = normalizedOperation,
                fromDate = fromUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                toDate = toUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                page = effectivePage,
                maxRecords = effectiveMaxRecords,
                count = items.Length,
                hasMore,
                nextCursor,
                items
            });
        }

        private static CallToolResult RunImportLog(
            IOrganizationService orgService,
            string? recordIdOrTarget,
            McpPayload options,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var rawImportJobId = options.GetNullableString("import_job_id")?.Trim();
            var jobIdInput = !string.IsNullOrWhiteSpace(rawImportJobId) ? rawImportJobId : recordIdOrTarget;
            if (string.IsNullOrWhiteSpace(jobIdInput) || !Guid.TryParse(jobIdInput, out var importJobId) || importJobId == Guid.Empty)
                return McpToolResults.Error(
                    "import_job_id (or record_id / target) must be a non-empty importjob GUID for import_log.",
                    "Pass the importJobId returned by solution import or from msdyn_solutionhistory.");

            Guid? requestedAsyncOpId = null;
            var rawAsyncOpId = options.GetNullableString("async_operation_id")?.Trim();
            if (!string.IsNullOrWhiteSpace(rawAsyncOpId))
            {
                if (!Guid.TryParse(rawAsyncOpId, out var parsedAsyncId) || parsedAsyncId == Guid.Empty)
                    return McpToolResults.Error("async_operation_id must be a non-empty GUID.");
                requestedAsyncOpId = parsedAsyncId;
            }

            var importJob = QueryImportJob(orgService, importJobId);
            if (importJob == null)
            {
                if (!requestedAsyncOpId.HasValue)
                {
                    var fallbackAsyncOp = QueryAsyncOperation(orgService, importJobId);
                    if (fallbackAsyncOp != null)
                    {
                        var formattedFallback = FormatAsyncOperation(fallbackAsyncOp);
                        var fallbackState = DeriveAsyncOpJobState(fallbackAsyncOp);
                        return McpToolResults.Success(
                            $"Import job '{importJobId:D}' was not found in importjob, but matched asyncoperation (fallback ID, unconfirmed). Component XML log is unavailable.",
                            new
                            {
                                action = "import_log",
                                source = "asyncoperation_fallback",
                                importJobId = importJobId.ToString("D"),
                                importJobFound = false,
                                idConfirmed = false,
                                isFallbackId = true,
                                jobState = fallbackState,
                                isRunning = fallbackState == "running",
                                isFailed = fallbackState == "failed",
                                isEmptyLog = true,
                                errorCount = 0,
                                warningCount = 0,
                                componentErrors = Array.Empty<object>(),
                                componentWarnings = Array.Empty<object>(),
                                correlationNote = "Provided ID matched asyncoperation rather than importjob; marked as fallback and unconfirmed.",
                                asyncOperation = formattedFallback
                            });
                    }

                    return McpToolResults.Error(
                        $"Import job '{importJobId:D}' was not found.",
                        "Verify import_job_id is a valid importjob GUID. If you only have an asyncOperationId, pass it in async_operation_id.");
                }

                var asyncOnly = QueryAsyncOperation(orgService, requestedAsyncOpId.Value);
                if (asyncOnly == null)
                    return McpToolResults.Error(
                        $"Import job '{importJobId:D}' and async operation '{requestedAsyncOpId.Value:D}' were not found.");

                var asyncOnlyState = DeriveAsyncOpJobState(asyncOnly);
                return McpToolResults.Success(
                    $"Import job '{importJobId:D}' was not found in importjob; returned separate async operation '{requestedAsyncOpId.Value:D}' status (unconfirmed).",
                    new
                    {
                        action = "import_log",
                        source = "importjob",
                        importJobId = importJobId.ToString("D"),
                        importJobFound = false,
                        idConfirmed = false,
                        isFallbackId = false,
                        jobState = asyncOnlyState,
                        isRunning = asyncOnlyState == "running",
                        isFailed = asyncOnlyState == "failed",
                        isEmptyLog = true,
                        errorCount = 0,
                        warningCount = 0,
                        componentErrors = Array.Empty<object>(),
                        componentWarnings = Array.Empty<object>(),
                        correlationNote = "importjob record was not found; asyncOperationId status was queried separately and is unconfirmed.",
                        asyncOperation = FormatAsyncOperation(asyncOnly)
                    });
            }

            var jobName = NullIfWhiteSpace(importJob.GetAttributeValue<string>("name"));
            var solutionName = NullIfWhiteSpace(importJob.GetAttributeValue<string>("solutionname"));
            var progress = ReadDouble(importJob, "progress");
            var startedOn = importJob.GetAttributeValue<DateTime?>("startedon");
            var completedOn = importJob.GetAttributeValue<DateTime?>("completedon");
            var rawData = importJob.GetAttributeValue<string>("data");

            var parsedLog = ParseImportJobXml(rawData);

            Entity? asyncOpEntity = null;
            object? asyncOpOutput = null;
            bool idConfirmed;
            const bool isFallbackId = false;
            string? correlationNote = null;

            if (requestedAsyncOpId.HasValue)
            {
                asyncOpEntity = QueryAsyncOperation(orgService, requestedAsyncOpId.Value);
                if (asyncOpEntity != null)
                {
                    asyncOpOutput = FormatAsyncOperation(asyncOpEntity);
                    var asyncCorrId = asyncOpEntity.GetAttributeValue<Guid?>("correlationid");
                    var linkedByXml = parsedLog.XmlAsyncOperationId.HasValue && parsedLog.XmlAsyncOperationId.Value == requestedAsyncOpId.Value;
                    var linkedByDataText = !string.IsNullOrEmpty(rawData) &&
                                           rawData.Contains(requestedAsyncOpId.Value.ToString("D"), StringComparison.OrdinalIgnoreCase);
                    var linkedByCorrelation = asyncCorrId.HasValue && asyncCorrId.Value == importJobId;

                    idConfirmed = linkedByXml || linkedByDataText || linkedByCorrelation;
                    if (!idConfirmed)
                    {
                        correlationNote = "asyncOperationId was queried separately and has no explicit correlation link to importJobId; ID correlation is unconfirmed.";
                    }
                }
                else
                {
                    idConfirmed = false;
                    asyncOpOutput = new
                    {
                        asyncOperationId = requestedAsyncOpId.Value.ToString("D"),
                        found = false,
                        status = "not_found"
                    };
                    correlationNote = $"asyncOperationId '{requestedAsyncOpId.Value:D}' was not found in asyncoperation; ID correlation is unconfirmed.";
                }
            }
            else if (parsedLog.XmlAsyncOperationId.HasValue)
            {
                asyncOpEntity = QueryAsyncOperation(orgService, parsedLog.XmlAsyncOperationId.Value);
                idConfirmed = asyncOpEntity != null;
                if (asyncOpEntity != null)
                    asyncOpOutput = FormatAsyncOperation(asyncOpEntity);
            }
            else
            {
                idConfirmed = true;
            }

            var asyncState = asyncOpEntity != null ? DeriveAsyncOpJobState(asyncOpEntity) : null;
            var isEmptyLog = string.IsNullOrWhiteSpace(rawData) ||
                             (!parsedLog.HasLogEntries && parsedLog.Errors.Count == 0 && parsedLog.Warnings.Count == 0 && parsedLog.XmlParseError == null);
            var isFailed = parsedLog.Errors.Count > 0 || string.Equals(asyncState, "failed", StringComparison.OrdinalIgnoreCase);
            var isRunning = !isFailed &&
                            !completedOn.HasValue &&
                            ((progress.HasValue && progress.Value < 100.0) || string.Equals(asyncState, "running", StringComparison.OrdinalIgnoreCase));

            var jobState = isFailed
                ? "failed"
                : isRunning
                    ? "running"
                    : isEmptyLog
                        ? "empty_log"
                        : "succeeded";

            var summary = jobState switch
            {
                "failed" => $"Import job '{importJobId:D}' failed with {parsedLog.Errors.Count} component error(s).",
                "running" => $"Import job '{importJobId:D}' is currently running (progress={(progress.HasValue ? $"{progress.Value:0.#}%" : "unknown")}).",
                "empty_log" => $"Import job '{importJobId:D}' has an empty import log.",
                _ => $"Import job '{importJobId:D}' succeeded with 0 component errors."
            };

            return McpToolResults.Success(summary, new
            {
                action = "import_log",
                source = "importjob",
                importJobId = importJobId.ToString("D"),
                importJobFound = true,
                name = jobName,
                solutionName,
                progress,
                startedOn = FormatUtc(startedOn),
                completedOn = FormatUtc(completedOn),
                jobState,
                isRunning,
                isFailed,
                isEmptyLog,
                idConfirmed,
                isFallbackId,
                correlationNote,
                errorCount = parsedLog.Errors.Count,
                warningCount = parsedLog.Warnings.Count,
                componentErrors = parsedLog.Errors.Select(ToComponentOutput).ToArray(),
                componentWarnings = parsedLog.Warnings.Select(ToComponentOutput).ToArray(),
                xmlParseError = parsedLog.XmlParseError,
                asyncOperation = asyncOpOutput
            });
        }

        private static Entity? QueryImportJob(IOrganizationService orgService, Guid importJobId)
        {
            var query = new QueryExpression("importjob")
            {
                ColumnSet = new ColumnSet(
                    "importjobid",
                    "name",
                    "solutionname",
                    "progress",
                    "startedon",
                    "completedon",
                    "data",
                    "solutionid"),
                TopCount = 1
            };
            query.Criteria.AddCondition("importjobid", ConditionOperator.Equal, importJobId);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static Entity? QueryAsyncOperation(IOrganizationService orgService, Guid asyncOperationId)
        {
            var query = new QueryExpression("asyncoperation")
            {
                ColumnSet = new ColumnSet(
                    "asyncoperationid",
                    "name",
                    "statecode",
                    "statuscode",
                    "message",
                    "friendlymessage",
                    "startedon",
                    "completedon",
                    "correlationid",
                    "operationtype"),
                TopCount = 1
            };
            query.Criteria.AddCondition("asyncoperationid", ConditionOperator.Equal, asyncOperationId);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static ParsedImportLog ParseImportJobXml(string? rawXml)
        {
            if (string.IsNullOrWhiteSpace(rawXml))
                return new ParsedImportLog([], [], false, null, null);

            var errors = new List<ComponentLogEntry>();
            var warnings = new List<ComponentLogEntry>();
            Guid? xmlAsyncOpId = null;

            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    MaxCharactersInDocument = 32 * 1024 * 1024
                };
                using var sr = new StringReader(rawXml);
                using var reader = XmlReader.Create(sr, settings);
                var doc = XDocument.Load(reader);
                var root = doc.Root;
                if (root == null)
                    return new ParsedImportLog([], [], false, null, null);

                // Look for optional asyncoperationid reference in XML
                var asyncAttr = root.DescendantsAndSelf()
                    .Select(e => GetAttributeIgnoreCase(e, "asyncoperationid"))
                    .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                if (asyncAttr != null && Guid.TryParse(asyncAttr, out var parsedAsync) && parsedAsync != Guid.Empty)
                    xmlAsyncOpId = parsedAsync;

                var hasLogEntries = false;

                foreach (var el in root.Descendants())
                {
                    var local = el.Name.LocalName;
                    if (local.Equals("result", StringComparison.OrdinalIgnoreCase))
                    {
                        hasLogEntries = true;
                        var resultVal = GetAttributeIgnoreCase(el, "result")?.Trim() ?? "";
                        var isFailure = resultVal.Equals("failure", StringComparison.OrdinalIgnoreCase) ||
                                        resultVal.Equals("error", StringComparison.OrdinalIgnoreCase);
                        var isWarning = resultVal.Equals("warning", StringComparison.OrdinalIgnoreCase);
                        if (!isFailure && !isWarning)
                            continue;

                        var parent = el.Parent;
                        var entry = ExtractComponentEntry(parent, el, isFailure ? "failure" : "warning");
                        if (isFailure)
                            errors.Add(entry);
                        else
                            warnings.Add(entry);
                    }
                    else if (local.Equals("error", StringComparison.OrdinalIgnoreCase))
                    {
                        hasLogEntries = true;
                        var entry = ExtractDirectErrorEntry(el);
                        errors.Add(entry);
                    }
                }

                if (!hasLogEntries)
                {
                    // Check if there are any entity/component/attribute nodes at all
                    hasLogEntries = root.Descendants().Any(e =>
                        e.Name.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.LocalName.Equals("attribute", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.LocalName.Equals("component", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.LocalName.Equals("workflow", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.LocalName.Equals("webresource", StringComparison.OrdinalIgnoreCase));
                }

                return new ParsedImportLog(errors, warnings, hasLogEntries, xmlAsyncOpId, null);
            }
            catch (Exception ex) when (ex is XmlException or InvalidOperationException)
            {
                return new ParsedImportLog(errors, warnings, false, xmlAsyncOpId, $"Failed to parse importjob XML: {ex.Message}");
            }
        }

        private static ComponentLogEntry ExtractComponentEntry(XElement? parent, XElement resultEl, string result)
        {
            var parentTag = parent?.Name.LocalName ?? "component";
            var explicitType = parent != null ? GetAttributeIgnoreCase(parent, "type") : null;
            var componentType = !string.IsNullOrWhiteSpace(explicitType) ? explicitType : parentTag;

            var componentName = parent != null
                ? GetAttributeIgnoreCase(parent, "name")
                  ?? GetAttributeIgnoreCase(parent, "schemaname")
                  ?? GetAttributeIgnoreCase(parent, "localizedname")
                  ?? GetAttributeIgnoreCase(parent, "displayname")
                  ?? GetAttributeIgnoreCase(parent, "id")
                : null;

            string? columnName = null;
            if (parentTag.Equals("attribute", StringComparison.OrdinalIgnoreCase) ||
                parentTag.Equals("column", StringComparison.OrdinalIgnoreCase) ||
                (explicitType != null && (explicitType.Equals("attribute", StringComparison.OrdinalIgnoreCase) ||
                                          explicitType.Equals("column", StringComparison.OrdinalIgnoreCase))))
            {
                columnName = componentName;
            }
            else if (parent != null)
            {
                columnName = GetAttributeIgnoreCase(parent, "column") ?? GetAttributeIgnoreCase(parent, "attribute");
            }

            var entityAncestor = parent?.AncestorsAndSelf()
                .FirstOrDefault(e => e.Name.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase));
            var entityName = entityAncestor != null
                ? GetAttributeIgnoreCase(entityAncestor, "name") ?? GetAttributeIgnoreCase(entityAncestor, "localizedname")
                : (parent != null ? GetAttributeIgnoreCase(parent, "parent") ?? GetAttributeIgnoreCase(parent, "entity") : null);

            var errorCode = GetAttributeIgnoreCase(resultEl, "errorcode") ?? GetAttributeIgnoreCase(resultEl, "code");
            var rawText = GetAttributeIgnoreCase(resultEl, "errortext")
                          ?? GetAttributeIgnoreCase(resultEl, "message")
                          ?? GetAttributeIgnoreCase(resultEl, "description")
                          ?? NullIfWhiteSpace(resultEl.Value);
            var (redactedText, _) = WorkflowLogInspector.RedactSensitiveText(rawText);

            return new ComponentLogEntry(
                ComponentType: componentType,
                ComponentName: NullIfWhiteSpace(componentName),
                ColumnName: NullIfWhiteSpace(columnName),
                EntityName: NullIfWhiteSpace(entityName),
                ErrorCode: NullIfWhiteSpace(errorCode),
                ErrorText: CapText(NullIfWhiteSpace(redactedText), MaxMessageLength),
                Result: result);
        }

        private static ComponentLogEntry ExtractDirectErrorEntry(XElement errorEl)
        {
            var componentType = GetAttributeIgnoreCase(errorEl, "type") ?? GetAttributeIgnoreCase(errorEl, "componenttype") ?? "component";
            var columnName = GetAttributeIgnoreCase(errorEl, "column") ?? GetAttributeIgnoreCase(errorEl, "attribute");
            var componentName = GetAttributeIgnoreCase(errorEl, "component")
                                ?? GetAttributeIgnoreCase(errorEl, "name")
                                ?? columnName;
            var entityName = GetAttributeIgnoreCase(errorEl, "entity") ?? GetAttributeIgnoreCase(errorEl, "table");
            var errorCode = GetAttributeIgnoreCase(errorEl, "errorcode") ?? GetAttributeIgnoreCase(errorEl, "code");
            var rawText = GetAttributeIgnoreCase(errorEl, "errortext")
                          ?? GetAttributeIgnoreCase(errorEl, "message")
                          ?? NullIfWhiteSpace(errorEl.Value);
            var (redactedText, _) = WorkflowLogInspector.RedactSensitiveText(rawText);

            return new ComponentLogEntry(
                ComponentType: componentType,
                ComponentName: NullIfWhiteSpace(componentName),
                ColumnName: NullIfWhiteSpace(columnName),
                EntityName: NullIfWhiteSpace(entityName),
                ErrorCode: NullIfWhiteSpace(errorCode),
                ErrorText: CapText(NullIfWhiteSpace(redactedText), MaxMessageLength),
                Result: "failure");
        }

        private static object ToComponentOutput(ComponentLogEntry e) => new
        {
            componentType = e.ComponentType,
            componentName = e.ComponentName,
            columnName = e.ColumnName,
            entityName = e.EntityName,
            errorCode = e.ErrorCode,
            errorText = e.ErrorText,
            result = e.Result
        };

        private static object FormatHistoryItem(Entity row)
        {
            var opOpt = row.GetAttributeValue<OptionSetValue>("msdyn_operation")?.Value;
            var opLabel = row.FormattedValues.Contains("msdyn_operation")
                ? row.FormattedValues["msdyn_operation"]
                : opOpt switch
                {
                    0 => "Import",
                    1 => "Uninstall",
                    2 => "Export",
                    3 => "Publish",
                    _ => opOpt?.ToString(CultureInfo.InvariantCulture)
                };

            var subOpOpt = row.GetAttributeValue<OptionSetValue>("msdyn_suboperation")?.Value;
            var subOpLabel = row.FormattedValues.Contains("msdyn_suboperation")
                ? row.FormattedValues["msdyn_suboperation"]
                : subOpOpt switch
                {
                    0 => "None",
                    1 => "New",
                    2 => "Upgrade",
                    3 => "Update",
                    4 => "Delete",
                    _ => subOpOpt?.ToString(CultureInfo.InvariantCulture)
                };

            var statusOpt = row.GetAttributeValue<OptionSetValue>("msdyn_status")?.Value;
            var statusLabel = row.FormattedValues.Contains("msdyn_status")
                ? row.FormattedValues["msdyn_status"]
                : statusOpt switch
                {
                    0 => "Start",
                    1 => "End",
                    _ => statusOpt?.ToString(CultureInfo.InvariantCulture)
                };

            var succeeded = ReadHistoryResultBool(row);
            var resultLabel = row.FormattedValues.Contains("msdyn_result")
                ? row.FormattedValues["msdyn_result"]
                : succeeded.HasValue
                    ? (succeeded.Value ? "Succeeded" : "Failed")
                    : (statusOpt == 0 ? "Running" : null);

            var startTime = row.GetAttributeValue<DateTime?>("msdyn_starttime");
            var endTime = row.GetAttributeValue<DateTime?>("msdyn_endtime");
            long? durationMs = null;
            if (startTime.HasValue && endTime.HasValue && endTime.Value >= startTime.Value)
                durationMs = (long)Math.Round((endTime.Value - startTime.Value).TotalMilliseconds);
            else if (row.Attributes.TryGetValue("msdyn_totaltime", out var totalRaw) && totalRaw is int totalSec && totalSec >= 0)
                durationMs = totalSec * 1000L;

            var rawException = row.GetAttributeValue<string>("msdyn_exceptionmessage");
            var (redactedException, _) = WorkflowLogInspector.RedactSensitiveText(rawException);

            return new
            {
                solutionHistoryId = row.Id.ToString("D"),
                solutionName = NullIfWhiteSpace(row.GetAttributeValue<string>("msdyn_name")),
                version = NullIfWhiteSpace(row.GetAttributeValue<string>("msdyn_solutionversion")),
                operation = NullIfWhiteSpace(opLabel),
                operationCode = opOpt,
                subOperation = NullIfWhiteSpace(subOpLabel),
                status = NullIfWhiteSpace(statusLabel),
                statusCode = statusOpt,
                result = NullIfWhiteSpace(resultLabel),
                succeeded,
                isManaged = row.GetAttributeValue<bool?>("msdyn_ismanaged"),
                isPatch = row.GetAttributeValue<bool?>("msdyn_ispatch"),
                publisherName = NullIfWhiteSpace(row.GetAttributeValue<string>("msdyn_publishername")),
                startTime = FormatUtc(startTime),
                endTime = FormatUtc(endTime),
                durationMs,
                errorCode = NullIfWhiteSpace(row.GetAttributeValue<string>("msdyn_errorcode")),
                exceptionSummary = CapText(NullIfWhiteSpace(redactedException), MaxMessageLength),
                activityId = ReadStringOrGuid(row, "msdyn_activityid"),
                correlationId = ReadStringOrGuid(row, "msdyn_correlationid")
            };
        }

        private static object FormatAsyncOperation(Entity row)
        {
            var stateOpt = row.GetAttributeValue<OptionSetValue>("statecode")?.Value;
            var statusOpt = row.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
            var stateLabel = row.FormattedValues.Contains("statecode")
                ? row.FormattedValues["statecode"]
                : stateOpt switch
                {
                    0 => "Ready",
                    1 => "Suspended",
                    2 => "Locked",
                    3 => "Completed",
                    _ => null
                };
            var statusLabel = row.FormattedValues.Contains("statuscode")
                ? row.FormattedValues["statuscode"]
                : statusOpt switch
                {
                    0 => "Waiting For Resources",
                    10 => "Waiting",
                    20 => "In Progress",
                    21 => "Pausing",
                    22 => "Canceling",
                    30 => "Succeeded",
                    31 => "Failed",
                    32 => "Canceled",
                    _ => null
                };

            var rawMsg = row.GetAttributeValue<string>("friendlymessage") ?? row.GetAttributeValue<string>("message");
            var (redactedMsg, _) = WorkflowLogInspector.RedactSensitiveText(rawMsg);

            return new
            {
                asyncOperationId = row.Id.ToString("D"),
                found = true,
                name = NullIfWhiteSpace(row.GetAttributeValue<string>("name")),
                state = stateLabel,
                stateCode = stateOpt,
                status = statusLabel,
                statusCode = statusOpt,
                message = CapText(NullIfWhiteSpace(redactedMsg), MaxMessageLength),
                startedOn = FormatUtc(row.GetAttributeValue<DateTime?>("startedon")),
                completedOn = FormatUtc(row.GetAttributeValue<DateTime?>("completedon")),
                correlationId = row.GetAttributeValue<Guid?>("correlationid")?.ToString("D")
            };
        }

        private static string DeriveAsyncOpJobState(Entity asyncOp)
        {
            var statusOpt = asyncOp.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
            var stateOpt = asyncOp.GetAttributeValue<OptionSetValue>("statecode")?.Value;
            if (statusOpt is 31 or 32)
                return "failed";
            if (statusOpt is 0 or 10 or 20 or 21 or 22 || stateOpt is 0 or 1 or 2)
                return "running";
            return "empty_log";
        }

        private static bool? ReadHistoryResultBool(Entity row)
        {
            if (!row.Attributes.TryGetValue("msdyn_result", out var raw) || raw == null)
                return null;
            return raw switch
            {
                bool b => b,
                OptionSetValue opt => opt.Value != 0,
                int i => i != 0,
                string s when bool.TryParse(s, out var parsed) => parsed,
                string s when s.Equals("succeeded", StringComparison.OrdinalIgnoreCase) || s.Equals("success", StringComparison.OrdinalIgnoreCase) => true,
                string s when s.Equals("failed", StringComparison.OrdinalIgnoreCase) || s.Equals("failure", StringComparison.OrdinalIgnoreCase) => false,
                _ => null
            };
        }

        private static double? ReadDouble(Entity row, string attr)
        {
            if (!row.Attributes.TryGetValue(attr, out var raw) || raw == null)
                return null;
            return raw switch
            {
                double d => d,
                float f => f,
                decimal m => (double)m,
                int i => i,
                long l => l,
                _ => null
            };
        }

        private static string? ReadStringOrGuid(Entity row, string attr)
        {
            if (!row.Attributes.TryGetValue(attr, out var raw) || raw == null)
                return null;
            return raw switch
            {
                Guid g => g == Guid.Empty ? null : g.ToString("D"),
                string s => NullIfWhiteSpace(s),
                _ => raw.ToString()
            };
        }

        private static string? GetAttributeIgnoreCase(XElement element, string name) =>
            element.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

        private static bool TryParseUtcDate(string value, out DateTime utc)
        {
            if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
            {
                utc = dto.UtcDateTime;
                return true;
            }
            utc = default;
            return false;
        }

        private static string? FormatUtc(DateTime? dt) =>
            dt?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        private static string? CapText(string? text, int maxChars)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
                return text;
            return text[..maxChars] + $"... [truncated ({text.Length:N0} chars)]";
        }

        private static string? NullIfWhiteSpace(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static bool IsPermissionDenied(Exception ex)
        {
            if (ex is UnauthorizedAccessException)
                return true;

            if (ex is FaultException<OrganizationServiceFault> fault)
            {
                var code = fault.Detail?.ErrorCode ?? 0;
                if (code is PrivilegeDeniedErrorCode or MissingPrivilegeErrorCode or AccessCheckFailedErrorCode)
                    return true;
                var msg = (fault.Detail?.Message ?? fault.Message ?? "").ToLowerInvariant();
                if (msg.Contains("prvread") || msg.Contains("access is denied") || msg.Contains("missing privilege") ||
                    msg.Contains("seclib") || msg.Contains("insufficient permissions"))
                    return true;
            }

            return false;
        }

        private static CallToolResult BuildPermissionDeniedError(Exception ex)
        {
            string? errorCode = null;
            if (ex is FaultException<OrganizationServiceFault> fault && fault.Detail != null)
                errorCode = $"0x{fault.Detail.ErrorCode:X8}";

            return McpToolResults.Error(
                "Permission denied while reading solution history or import job logs (msdyn_solutionhistory / importjob / asyncoperation).",
                "Verify the signed-in user has read privileges on Solution History and Import Job, then retry.",
                new
                {
                    errorKind = "permission_denied",
                    errorCode,
                    message = ex.Message
                });
        }

        private static string EncodeCursor(SolutionHistoryCursor cursor)
        {
            var json = JsonSerializer.Serialize(cursor);
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        }

        private static bool TryDecodeCursor(string token, out SolutionHistoryCursor? cursor)
        {
            cursor = null;
            try
            {
                var bytes = Convert.FromBase64String(token);
                var parsed = JsonSerializer.Deserialize<SolutionHistoryCursor>(Encoding.UTF8.GetString(bytes));
                if (parsed == null || parsed.Page < 2 || string.IsNullOrWhiteSpace(parsed.Cookie))
                    return false;
                cursor = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private sealed record SolutionHistoryCursor(int Page, string Cookie, string? SolutionName, string Status, string? Operation);

        private sealed record ComponentLogEntry(
            string ComponentType,
            string? ComponentName,
            string? ColumnName,
            string? EntityName,
            string? ErrorCode,
            string? ErrorText,
            string Result);

        private sealed record ParsedImportLog(
            List<ComponentLogEntry> Errors,
            List<ComponentLogEntry> Warnings,
            bool HasLogEntries,
            Guid? XmlAsyncOperationId,
            string? XmlParseError);
    }
}
