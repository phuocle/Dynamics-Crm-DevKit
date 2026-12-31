#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using System.Text.RegularExpressions;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics
{
    /// <summary>
    /// Batch 10 — DEVKIT-IMPORT-001 (<c>inspect_diagnostics(resource='import_log')</c>, L579.1):
    /// Strictly read-only, paged inspection of Dataverse <c>importlog</c> records filtered by
    /// <c>import_file_id</c> or <c>import_id</c>. Redacts PII (email, phone, SSN, card numbers,
    /// bearer/JWT/secret tokens) in <c>columnvalue</c> and <c>errordescription</c>.
    /// Never writes to Dataverse and never re-submits an import.
    /// </summary>
    internal static class ImportLogInspector
    {
        private const int DefaultMaxRecords = 50;
        private const int MaxAllowedRecords = 500;
        private const int MaxTextLength = 2000;
        private const int PrivilegeDeniedErrorCode = unchecked((int)0x80040220);
        private const int MissingPrivilegeErrorCode = unchecked((int)0x80048306);
        private const int AccessCheckFailedErrorCode = unchecked((int)0x8004021F);

        internal static readonly string[] OptionKeys =
        [
            "import_file_id",
            "import_id",
            "line_number",
            "error_number",
            "page",
            "cursor"
        ];

        private static readonly Regex BearerHeaderRegex = new(
            @"(?i)\b(Authorization\s*:\s*(?:Bearer|Basic)\s+|Bearer\s+)([A-Za-z0-9\-._~+/]+=*)",
            RegexOptions.Compiled);

        private static readonly Regex JwtRegex = new(
            @"\beyJ[A-Za-z0-9_\-]{6,}\.[A-Za-z0-9_\-]{6,}\.[A-Za-z0-9_\-]{6,}\b",
            RegexOptions.Compiled);

        private static readonly Regex KeyValueSecretRegex = new(
            @"(?i)(\b(?:client_?secret|password|pwd|secret|api_?key|access_?token|refresh_?token|sharedaccesskey|accountkey|sas_?token|private_?key|token)\s*[=:]\s*)([^\s;,'""&<>]+)",
            RegexOptions.Compiled);

        private static readonly Regex EmailRegex = new(
            @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
            RegexOptions.Compiled);

        private static readonly Regex SsnRegex = new(
            @"\b\d{3}-\d{2}-\d{4}\b",
            RegexOptions.Compiled);

        private static readonly Regex CreditCardRegex = new(
            @"(?<!\d)(?:\d{4}[\s\-]?){3}\d{4}(?!\d)",
            RegexOptions.Compiled);

        private static readonly Regex PhoneRegex = new(
            @"(?<!\d)(?:\+?\d{1,3}[\s.\-]?)?(?:\(?\d{3}\)?[\s.\-]?\d{3}[\s.\-]?\d{4})(?!\d)",
            RegexOptions.Compiled);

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

                var effectiveMaxRecords = maxRecords ?? DefaultMaxRecords;
                if (effectiveMaxRecords is < 1 or > MaxAllowedRecords)
                    return McpToolResults.Error(
                        $"max_records must be between 1 and {MaxAllowedRecords} for resource='import_log'.");

                var page = options.GetInt("page", 1);
                if (page < 1)
                    return McpToolResults.Error("options.page must be >= 1 for resource='import_log'.");

                var cursor = options.GetNullableString("cursor")?.Trim();
                var rawImportFileId = options.GetNullableString("import_file_id")?.Trim();
                var rawImportId = options.GetNullableString("import_id")?.Trim();
                var trimmedRecordId = string.IsNullOrWhiteSpace(recordId) ? null : recordId.Trim();

                Guid? importFileId = null;
                Guid? importId = null;

                if (!string.IsNullOrWhiteSpace(rawImportFileId))
                {
                    if (!Guid.TryParse(rawImportFileId, out var parsedFile) || parsedFile == Guid.Empty)
                        return McpToolResults.Error("options.import_file_id must be a valid non-empty GUID.");
                    importFileId = parsedFile;
                }

                if (!string.IsNullOrWhiteSpace(rawImportId))
                {
                    if (!Guid.TryParse(rawImportId, out var parsedImport) || parsedImport == Guid.Empty)
                        return McpToolResults.Error("options.import_id must be a valid non-empty GUID.");
                    importId = parsedImport;
                }

                if (!importFileId.HasValue && !importId.HasValue)
                {
                    if (trimmedRecordId == null || !Guid.TryParse(trimmedRecordId, out var parsedRec) || parsedRec == Guid.Empty)
                        return McpToolResults.Error(
                            "Provide options.import_file_id, options.import_id, or record_id (importfile GUID) for resource='import_log'.");
                    importFileId = parsedRec;
                }

                int? lineNumberFilter = null;
                if (options.HasKey("line_number"))
                {
                    var ln = options.GetInt("line_number", 0);
                    if (ln < 1)
                        return McpToolResults.Error("options.line_number must be >= 1.");
                    lineNumberFilter = ln;
                }

                int? errorNumberFilter = null;
                if (options.HasKey("error_number"))
                    errorNumberFilter = options.GetInt("error_number", 0);

                // Resolve importfile IDs (strictly read-only)
                var targetFileIds = new List<Guid>();
                if (importFileId.HasValue)
                {
                    targetFileIds.Add(importFileId.Value);
                }
                else if (importId.HasValue)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var fileQuery = new QueryExpression("importfile")
                    {
                        ColumnSet = new ColumnSet("importfileid")
                    };
                    fileQuery.Criteria.AddCondition("importid", ConditionOperator.Equal, importId.Value);
                    var files = orgService.RetrieveMultiple(fileQuery);
                    foreach (var f in files.Entities)
                    {
                        if (f.Id != Guid.Empty)
                            targetFileIds.Add(f.Id);
                    }

                    if (targetFileIds.Count == 0)
                    {
                        return McpToolResults.Success(
                            $"No importfile records found for import '{importId.Value:D}'; 0 import_log entries.",
                            new
                            {
                                resource = "import_log",
                                importId = importId.Value.ToString("D"),
                                importFileIds = Array.Empty<string>(),
                                page,
                                maxRecords = effectiveMaxRecords,
                                count = 0,
                                totalRecordCount = 0,
                                hasMore = false,
                                nextCursor = (string?)null,
                                redactedEntryCount = 0,
                                reSubmitted = false,
                                writesPerformed = 0,
                                entries = Array.Empty<object>()
                            });
                    }
                }

                // Query importlog (strictly read-only, paged)
                var logQuery = new QueryExpression("importlog")
                {
                    ColumnSet = new ColumnSet(
                        "importlogid", "importfileid", "linenumber", "sequencenumber",
                        "headercolumn", "columnvalue", "errordescription", "errornumber",
                        "logphasecode", "createdon"),
                    PageInfo = new PagingInfo
                    {
                        PageNumber = page,
                        Count = effectiveMaxRecords,
                        PagingCookie = string.IsNullOrWhiteSpace(cursor) ? null : cursor,
                        ReturnTotalRecordCount = true
                    }
                };
                logQuery.AddOrder("linenumber", OrderType.Ascending);
                logQuery.AddOrder("sequencenumber", OrderType.Ascending);

                if (targetFileIds.Count == 1)
                    logQuery.Criteria.AddCondition("importfileid", ConditionOperator.Equal, targetFileIds[0]);
                else
                    logQuery.Criteria.AddCondition("importfileid", ConditionOperator.In, targetFileIds.Cast<object>().ToArray());

                if (lineNumberFilter.HasValue)
                    logQuery.Criteria.AddCondition("linenumber", ConditionOperator.Equal, lineNumberFilter.Value);
                if (errorNumberFilter.HasValue)
                    logQuery.Criteria.AddCondition("errornumber", ConditionOperator.Equal, errorNumberFilter.Value);

                cancellationToken.ThrowIfCancellationRequested();
                var results = orgService.RetrieveMultiple(logQuery);

                var entries = new List<object>(results.Entities.Count);
                var redactedEntryCount = 0;

                foreach (var entity in results.Entities)
                {
                    var rawColVal = entity.GetAttributeValue<string>("columnvalue");
                    var rawErrDesc = entity.GetAttributeValue<string>("errordescription");

                    var colVal = RedactPii(rawColVal, out var colRedacted);
                    var errDesc = RedactPii(rawErrDesc, out var errRedacted);
                    var entryRedacted = colRedacted || errRedacted;
                    if (entryRedacted) redactedEntryCount++;

                    var phaseCode = entity.GetAttributeValue<OptionSetValue>("logphasecode")?.Value;

                    entries.Add(new
                    {
                        importLogId = entity.Id.ToString("D"),
                        importFileId = entity.GetAttributeValue<EntityReference>("importfileid")?.Id.ToString("D"),
                        lineNumber = entity.GetAttributeValue<int?>("linenumber"),
                        sequenceNumber = entity.GetAttributeValue<int?>("sequencenumber"),
                        headerColumn = entity.GetAttributeValue<string>("headercolumn"),
                        columnValue = Truncate(colVal, MaxTextLength),
                        errorDescription = Truncate(errDesc, MaxTextLength),
                        errorNumber = entity.GetAttributeValue<int?>("errornumber"),
                        logPhaseCode = phaseCode,
                        logPhaseLabel = FormatLogPhase(phaseCode),
                        redacted = entryRedacted,
                        createdOn = FormatDateTime(entity.GetAttributeValue<DateTime?>("createdon"))
                    });
                }

                return McpToolResults.Success(
                    $"Retrieved {entries.Count} import_log entry(ies) (page {page}, hasMore={results.MoreRecords}, redacted={redactedEntryCount}).",
                    new
                    {
                        resource = "import_log",
                        importId = importId?.ToString("D"),
                        importFileIds = targetFileIds.Select(id => id.ToString("D")).ToArray(),
                        page,
                        maxRecords = effectiveMaxRecords,
                        count = entries.Count,
                        totalRecordCount = results.TotalRecordCount >= 0 ? (int?)results.TotalRecordCount : null,
                        hasMore = results.MoreRecords,
                        nextCursor = results.MoreRecords ? results.PagingCookie : null,
                        redactedEntryCount,
                        reSubmitted = false,
                        writesPerformed = 0,
                        entries = entries.ToArray()
                    });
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
                return McpToolResults.Error(
                    $"Permission denied reading import_log: {ex.Message}",
                    "Ensure the caller has Read privilege on importlog and importfile.");
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static string? RedactPii(string? input, out bool redacted)
        {
            redacted = false;
            if (string.IsNullOrEmpty(input))
                return input;

            var current = input;

            var next = BearerHeaderRegex.Replace(current, "$1[REDACTED_SECRET]");
            if (!ReferenceEquals(next, current) && next != current) { redacted = true; current = next; }

            next = JwtRegex.Replace(current, "[REDACTED_TOKEN]");
            if (!ReferenceEquals(next, current) && next != current) { redacted = true; current = next; }

            next = KeyValueSecretRegex.Replace(current, "$1[REDACTED_SECRET]");
            if (!ReferenceEquals(next, current) && next != current) { redacted = true; current = next; }

            next = EmailRegex.Replace(current, "[REDACTED_EMAIL]");
            if (!ReferenceEquals(next, current) && next != current) { redacted = true; current = next; }

            next = SsnRegex.Replace(current, "[REDACTED_SSN]");
            if (!ReferenceEquals(next, current) && next != current) { redacted = true; current = next; }

            next = CreditCardRegex.Replace(current, "[REDACTED_CARD]");
            if (!ReferenceEquals(next, current) && next != current) { redacted = true; current = next; }

            next = PhoneRegex.Replace(current, "[REDACTED_PHONE]");
            if (!ReferenceEquals(next, current) && next != current) { redacted = true; current = next; }

            return current;
        }

        private static string? Truncate(string? value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
                return value;
            return value[..maxLength] + "...[truncated]";
        }

        private static string FormatLogPhase(int? phaseCode) => phaseCode switch
        {
            0 => "Parse",
            1 => "Transform",
            2 => "Import",
            _ => phaseCode?.ToString(CultureInfo.InvariantCulture) ?? "Unknown"
        };

        private static string? FormatDateTime(DateTime? dt) =>
            dt.HasValue ? dt.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : null;

        private static bool IsPermissionDenied(Exception ex)
        {
            if (ex is FaultException<OrganizationServiceFault> fault)
            {
                var code = fault.Detail?.ErrorCode ?? 0;
                if (code is PrivilegeDeniedErrorCode or MissingPrivilegeErrorCode or AccessCheckFailedErrorCode)
                    return true;
            }
            return ex.Message.Contains("prvRead", StringComparison.OrdinalIgnoreCase) ||
                   ex.Message.Contains("Principal user", StringComparison.OrdinalIgnoreCase);
        }
    }
}
