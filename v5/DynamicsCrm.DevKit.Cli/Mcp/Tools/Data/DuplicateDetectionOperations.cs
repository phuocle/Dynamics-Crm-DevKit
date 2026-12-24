#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    /// <summary>
    /// L535.2 — Runs Dataverse duplicate detection (<c>RetrieveDuplicatesRequest</c> for a single
    /// record, <c>BulkDetectDuplicatesRequest</c> for a dataset) and pages through
    /// <c>duplicaterecord</c> results. Strictly separates detection from merge/delete:
    /// never modifies, merges, or deletes source records.
    /// </summary>
    internal static class DuplicateDetectionOperations
    {
        public static readonly string[] PayloadKeys =
        [
            "matching_entity_name",
            "fields_json",
            "fetchxml",
            "job_name",
            "job_id",
            "send_email",
            "template_id",
            "to_recipients",
            "cc_recipients",
            "recurrence_pattern",
            "recurrence_start_time",
            "page",
            "cursor",
            "max_records"
        ];

        private const int RuleStatePublished = 1;
        private const int AsyncStateCompleted = 3;
        private const int AsyncStatusSucceeded = 30;
        private const int AsyncStatusFailed = 31;
        private const int AsyncStatusCanceled = 32;

        internal static Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var normalized = (action ?? "").Trim().ToLowerInvariant();
            var result = normalized switch
            {
                "retrieve" => Retrieve(conn, entityName, recordId, payload, cancellationToken),
                "bulk_detect" => BulkDetect(conn, entityName, payload, cancellationToken),
                "results" => Results(conn, recordId, payload, cancellationToken),
                _ => McpToolResults.Error(
                    $"Invalid action '{action?.Trim()}' for resource 'duplicates'.",
                    "Valid actions: 'retrieve', 'bulk_detect', 'results'.")
            };
            return Task.FromResult(result);
        }

        // ─────────────────────────────────────────────────────────────────────────
        // retrieve (RetrieveDuplicatesRequest — read-only, 0 writes)
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult Retrieve(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for duplicates 'retrieve'.");

            var page = payload.GetInt("page", 1);
            if (page < 1)
                return McpToolResults.Error("payload.page must be >= 1.");

            var maxRecords = Math.Clamp(payload.GetInt("max_records", 50), 1, 5000);
            var cursor = payload.GetNullableString("cursor");

            Guid? parsedRecordId = null;
            if (!string.IsNullOrWhiteSpace(recordId))
            {
                if (!Guid.TryParse(recordId.Trim(), out var gid) || gid == Guid.Empty)
                    return McpToolResults.Error("record_id must be a valid non-empty GUID.");
                parsedRecordId = gid;
            }

            var hasFieldsJson = payload.HasKey("fields_json");
            if (!parsedRecordId.HasValue && !hasFieldsJson)
                return McpToolResults.Error(
                    "Provide either record_id or payload.fields_json for duplicates 'retrieve'.",
                    "Pass record_id to check an existing record, or payload.fields_json to check a candidate record before saving.");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var orgService = conn.OrgService;

                var logicalEntity = ResolveEntityLogicalName(orgService, entityName, out var resolveError);
                if (resolveError != null) return resolveError;

                var matchingInput = payload.GetNullableString("matching_entity_name");
                string matchingEntity;
                if (string.IsNullOrWhiteSpace(matchingInput))
                {
                    matchingEntity = logicalEntity!;
                }
                else
                {
                    var resolvedMatch = ResolveEntityLogicalName(orgService, matchingInput, out var matchResolveError);
                    if (matchResolveError != null) return matchResolveError;
                    matchingEntity = resolvedMatch!;
                }

                var readinessError = CheckDuplicateDetectionReadiness(orgService, logicalEntity!, matchingEntity, out var publishedRuleCount);
                if (readinessError != null) return readinessError;

                Entity businessEntity;
                if (hasFieldsJson)
                {
                    businessEntity = BuildBusinessEntityFromPayload(orgService, logicalEntity!, payload, parsedRecordId, out var parseError);
                    if (parseError != null) return parseError;
                }
                else
                {
                    try
                    {
                        businessEntity = orgService.Retrieve(logicalEntity!, parsedRecordId!.Value, new ColumnSet(true));
                    }
                    catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                    {
                        return McpToolResults.Error($"Record '{parsedRecordId!.Value:D}' in table '{logicalEntity}' was not found.");
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                var response = (RetrieveDuplicatesResponse)orgService.Execute(new RetrieveDuplicatesRequest
                {
                    BusinessEntity = businessEntity,
                    MatchingEntityName = matchingEntity,
                    PagingInfo = new PagingInfo
                    {
                        PageNumber = page,
                        Count = maxRecords,
                        PagingCookie = cursor,
                        ReturnTotalRecordCount = true
                    }
                });

                var collection = response.DuplicateCollection ?? new EntityCollection();
                var duplicates = collection.Entities.Select(FormatDuplicateEntity).ToArray();
                var nextCursor = collection.MoreRecords ? collection.PagingCookie : null;

                return McpToolResults.Success(
                    $"Found {duplicates.Length} duplicate(s) for '{logicalEntity}' against '{matchingEntity}' (page {page}, moreRecords={collection.MoreRecords}). No source records were modified.",
                    new
                    {
                        resource = "duplicates",
                        action = "retrieve",
                        entityName = logicalEntity,
                        matchingEntityName = matchingEntity,
                        sourceRecordId = parsedRecordId,
                        publishedRuleCount,
                        page,
                        pageSize = maxRecords,
                        count = duplicates.Length,
                        totalRecordCount = collection.TotalRecordCount >= 0 ? (int?)collection.TotalRecordCount : null,
                        moreRecords = collection.MoreRecords,
                        nextCursor,
                        sourceModified = false,
                        duplicates
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // bulk_detect (BulkDetectDuplicatesRequest — async job, dry-run supported)
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult BulkDetect(
            ConnectionBundle conn,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for duplicates 'bulk_detect'.");

            var jobNameInput = payload.GetNullableString("job_name");
            if (!string.IsNullOrWhiteSpace(jobNameInput) && jobNameInput.Trim().Length > 256)
                return McpToolResults.Error("payload.job_name must be 256 characters or fewer.");

            var sendEmail = payload.GetBool("send_email", false);
            var recurrencePattern = payload.GetString("recurrence_pattern", string.Empty);

            var templateId = Guid.Empty;
            var templateInput = payload.GetNullableString("template_id");
            if (!string.IsNullOrWhiteSpace(templateInput))
            {
                if (!Guid.TryParse(templateInput.Trim(), out templateId))
                    return McpToolResults.Error("payload.template_id must be a valid GUID.");
            }

            if (!TryParseGuidArray(payload, "to_recipients", out var toRecipients, out var toError))
                return toError!;
            if (!TryParseGuidArray(payload, "cc_recipients", out var ccRecipients, out var ccError))
                return ccError!;

            var recurrenceStartTime = DateTime.UtcNow;
            var startTimeInput = payload.GetNullableString("recurrence_start_time");
            if (!string.IsNullOrWhiteSpace(startTimeInput))
            {
                if (!DateTime.TryParse(startTimeInput.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out recurrenceStartTime))
                    return McpToolResults.Error("payload.recurrence_start_time must be a valid ISO-8601 date/time string.");
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var orgService = conn.OrgService;

                var logicalEntity = ResolveEntityLogicalName(orgService, entityName, out var resolveError);
                if (resolveError != null) return resolveError;

                var fetchXml = payload.GetNullableString("fetchxml");
                QueryBase query;
                if (!string.IsNullOrWhiteSpace(fetchXml))
                {
                    var fetchError = ValidateFetchXmlForEntity(fetchXml, logicalEntity!);
                    if (fetchError != null) return fetchError;
                    query = new FetchExpression(fetchXml.Trim());
                }
                else
                {
                    query = new QueryExpression(logicalEntity!)
                    {
                        ColumnSet = new ColumnSet(false)
                    };
                }

                var readinessError = CheckDuplicateDetectionReadiness(orgService, logicalEntity!, logicalEntity!, out var publishedRuleCount);
                if (readinessError != null) return readinessError;

                var resolvedJobName = string.IsNullOrWhiteSpace(jobNameInput)
                    ? $"Duplicate Detection - {logicalEntity} ({DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z)"
                    : jobNameInput.Trim();

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would SUBMIT bulk duplicate detection job '{resolvedJobName}' on '{logicalEntity}' ({publishedRuleCount} published rule(s)). No job was submitted and no source records were modified.",
                        new
                        {
                            resource = "duplicates",
                            action = "bulk_detect",
                            status = "not_executed",
                            entityName = logicalEntity,
                            jobName = resolvedJobName,
                            publishedRuleCount,
                            hasFetchXml = !string.IsNullOrWhiteSpace(fetchXml),
                            sendEmail,
                            recurrencePattern,
                            sourceModified = false,
                            env = conn.EnvFolderName
                        });
                }

                var request = new BulkDetectDuplicatesRequest
                {
                    Query = query,
                    JobName = resolvedJobName,
                    SendEmailNotification = sendEmail,
                    TemplateId = templateId,
                    ToRecipients = toRecipients,
                    CCRecipients = ccRecipients,
                    RecurrencePattern = recurrencePattern,
                    RecurrenceStartTime = recurrenceStartTime
                };

                var response = (BulkDetectDuplicatesResponse)DataverseMutationExecutor.Execute(
                    conn.Context,
                    orgService,
                    request);

                return McpToolResults.Success(
                    $"Submitted bulk duplicate detection job '{resolvedJobName}' for '{logicalEntity}'. Job ID: {response.JobId:D}. Source records are not modified.",
                    new
                    {
                        resource = "duplicates",
                        action = "bulk_detect",
                        status = "submitted",
                        jobId = response.JobId,
                        jobName = resolvedJobName,
                        entityName = logicalEntity,
                        publishedRuleCount,
                        hasFetchXml = !string.IsNullOrWhiteSpace(fetchXml),
                        sendEmail,
                        sourceModified = false
                    },
                    hint: $"Track job progress and fetch duplicate pairs via manage_data(resource='duplicates', action='results', record_id='{response.JobId:D}').");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // results (asyncoperation status + paged duplicaterecord — read-only, 0 writes)
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult Results(
            ConnectionBundle conn,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var payloadJobId = payload.GetNullableString("job_id");
            if (!string.IsNullOrWhiteSpace(recordId) && !string.IsNullOrWhiteSpace(payloadJobId) &&
                !string.Equals(recordId.Trim(), payloadJobId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error("Top-level record_id and payload.job_id must match when both are supplied.");
            }

            var rawJobId = !string.IsNullOrWhiteSpace(payloadJobId) ? payloadJobId.Trim() : recordId?.Trim();
            if (!Guid.TryParse(rawJobId, out var jobId) || jobId == Guid.Empty)
                return McpToolResults.Error(
                    "job_id (or record_id) must be a non-empty asyncoperation GUID.",
                    "Pass the jobId returned by manage_data(resource='duplicates', action='bulk_detect').");

            var page = payload.GetInt("page", 1);
            if (page < 1)
                return McpToolResults.Error("payload.page must be >= 1.");

            var maxRecords = Math.Clamp(payload.GetInt("max_records", 50), 1, 5000);
            var cursor = payload.GetNullableString("cursor");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var orgService = conn.OrgService;

                Entity asyncOp;
                try
                {
                    asyncOp = orgService.Retrieve(
                        "asyncoperation",
                        jobId,
                        new ColumnSet("name", "statecode", "statuscode", "startedon", "completedon", "message", "errorcode"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return McpToolResults.Error($"Duplicate detection job '{jobId:D}' (asyncoperation) was not found.");
                }

                var asyncState = asyncOp.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var asyncStatus = asyncOp.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var jobName = asyncOp.GetAttributeValue<string>("name");
                var jobStatus = MapAsyncStatus(asyncState, asyncStatus);
                var jobState = MapAsyncState(asyncState);
                var startedOn = asyncOp.GetAttributeValue<DateTime?>("startedon");
                var completedOn = asyncOp.GetAttributeValue<DateTime?>("completedon");
                var errorCode = asyncOp.GetAttributeValue<int?>("errorcode");
                var message = asyncOp.GetAttributeValue<string>("message");

                if (asyncStatus is AsyncStatusFailed or AsyncStatusCanceled)
                {
                    return McpToolResults.Error(
                        $"Duplicate detection job {jobId:D} {jobStatus.ToLowerInvariant()}" +
                        (!string.IsNullOrWhiteSpace(message) ? $": {message}" : "."),
                        "Review the error details and verify published duplicate detection rules before re-running bulk_detect.",
                        new
                        {
                            resource = "duplicates",
                            action = "results",
                            status = "job_failed",
                            jobId,
                            jobName,
                            jobState,
                            jobStatus,
                            errorCode,
                            errorMessage = message,
                            startedOn,
                            completedOn,
                            sourceModified = false
                        });
                }

                var query = new QueryExpression("duplicaterecord")
                {
                    ColumnSet = new ColumnSet(
                        "duplicateid",
                        "baserecordid",
                        "duplicaterecordid",
                        "duplicateruleid",
                        "asyncoperationid"),
                    PageInfo = new PagingInfo
                    {
                        PageNumber = page,
                        Count = maxRecords,
                        PagingCookie = cursor,
                        ReturnTotalRecordCount = true
                    }
                };
                query.Criteria.AddCondition("asyncoperationid", ConditionOperator.Equal, jobId);

                var collection = orgService.RetrieveMultiple(query) ?? new EntityCollection();
                var pairs = collection.Entities.Select(FormatDuplicatePair).ToArray();
                var nextCursor = collection.MoreRecords ? collection.PagingCookie : null;

                return McpToolResults.Success(
                    $"Duplicate detection job {jobId:D} ({jobStatus}): returned {pairs.Length} duplicate pair(s) on page {page} (moreRecords={collection.MoreRecords}). No source records were modified.",
                    new
                    {
                        resource = "duplicates",
                        action = "results",
                        jobId,
                        jobName,
                        jobState,
                        jobStatus,
                        startedOn,
                        completedOn,
                        page,
                        pageSize = maxRecords,
                        count = pairs.Length,
                        totalRecordCount = collection.TotalRecordCount >= 0 ? (int?)collection.TotalRecordCount : null,
                        moreRecords = collection.MoreRecords,
                        nextCursor,
                        sourceModified = false,
                        pairs
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────────
        private static string? ResolveEntityLogicalName(IOrganizationService orgService, string entityName, out CallToolResult? error)
        {
            var trimmed = entityName.Trim();
            try
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, trimmed, "manage_data(resource='duplicates')");
                if (resolved.Status is ResolveStatus.Ambiguous or ResolveStatus.NotFound)
                {
                    error = McpToolResults.Error(resolved.Error);
                    return null;
                }
                error = null;
                return resolved.IsSuccess ? resolved.Value.LogicalName : trimmed.ToLowerInvariant();
            }
            catch
            {
                error = null;
                return trimmed.ToLowerInvariant();
            }
        }

        private static CallToolResult? CheckDuplicateDetectionReadiness(
            IOrganizationService orgService,
            string baseEntity,
            string matchingEntity,
            out int publishedRuleCount)
        {
            publishedRuleCount = 0;

            var orgError = DuplicateRuleOperations.CheckOrganizationDuplicateDetectionEnabled(orgService);
            if (orgError != null) return orgError;

            var baseTableError = DuplicateRuleOperations.CheckTableDuplicateDetectionEnabled(orgService, baseEntity);
            if (baseTableError != null) return baseTableError;

            if (!string.Equals(baseEntity, matchingEntity, StringComparison.OrdinalIgnoreCase))
            {
                var matchTableError = DuplicateRuleOperations.CheckTableDuplicateDetectionEnabled(orgService, matchingEntity);
                if (matchTableError != null) return matchTableError;
            }

            var ruleQuery = new QueryExpression("duplicaterule")
            {
                ColumnSet = new ColumnSet("duplicateruleid", "name", "statecode", "statuscode", "matchingentityname")
            };
            ruleQuery.Criteria.AddCondition("baseentityname", ConditionOperator.Equal, baseEntity);
            if (!string.Equals(baseEntity, matchingEntity, StringComparison.OrdinalIgnoreCase))
                ruleQuery.Criteria.AddCondition("matchingentityname", ConditionOperator.Equal, matchingEntity);

            var rules = orgService.RetrieveMultiple(ruleQuery)?.Entities?.ToList() ?? [];
            var published = rules.Where(r => r.GetAttributeValue<OptionSetValue>("statecode")?.Value == RuleStatePublished).ToList();
            publishedRuleCount = published.Count;

            if (publishedRuleCount == 0)
            {
                var unpublishedCount = rules.Count;
                var detail = unpublishedCount > 0
                    ? $"Found {unpublishedCount} unpublished rule(s) for '{baseEntity}', but 0 published rule(s)."
                    : $"No duplicate detection rules exist for table '{baseEntity}'.";
                return McpToolResults.Error(
                    $"Cannot run duplicate detection on '{baseEntity}': no published duplicate detection rule is active. {detail}",
                    "Create and publish a rule via manage_logic(resource='duplicate_rule', action='create'|'publish') first.",
                    new
                    {
                        resource = "duplicates",
                        status = "no_published_rule",
                        entityName = baseEntity,
                        matchingEntityName = matchingEntity,
                        publishedRuleCount = 0,
                        unpublishedRuleCount = unpublishedCount
                    });
            }

            return null;
        }

        private static Entity BuildBusinessEntityFromPayload(
            IOrganizationService orgService,
            string logicalEntity,
            McpPayload payload,
            Guid? recordId,
            out CallToolResult? error)
        {
            var rawJson = payload.GetJsonString("fields_json");
            if (string.IsNullOrWhiteSpace(rawJson))
            {
                error = McpToolResults.Error("payload.fields_json must be a non-empty JSON object.");
                return new Entity(logicalEntity);
            }

            try
            {
                error = null;
                return EntityParserHelper.ParseFieldsToEntity(orgService, logicalEntity, rawJson, recordId);
            }
            catch (JsonException ex)
            {
                error = McpToolResults.Error($"payload.fields_json is not valid JSON: {ex.Message}");
                return new Entity(logicalEntity);
            }
            catch (ArgumentException ex)
            {
                error = McpToolResults.Error(ex.Message);
                return new Entity(logicalEntity);
            }
            catch
            {
                // Fallback for lightweight test doubles without RetrieveEntityRequest attribute metadata.
                try
                {
                    var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(rawJson);
                    if (dict == null || dict.Count == 0)
                    {
                        error = McpToolResults.Error("payload.fields_json must be a non-empty JSON object.");
                        return new Entity(logicalEntity);
                    }

                    var entity = recordId.HasValue ? new Entity(logicalEntity, recordId.Value) : new Entity(logicalEntity);
                    foreach (var (key, value) in dict)
                    {
                        entity[key.Trim().ToLowerInvariant()] = value.ValueKind switch
                        {
                            JsonValueKind.String => value.GetString(),
                            JsonValueKind.Number when value.TryGetInt32(out var i) => i,
                            JsonValueKind.Number when value.TryGetDecimal(out var d) => d,
                            JsonValueKind.True => true,
                            JsonValueKind.False => false,
                            JsonValueKind.Null => null,
                            _ => value.GetRawText()
                        };
                    }
                    error = null;
                    return entity;
                }
                catch (Exception fallbackEx)
                {
                    error = McpToolResults.Error($"Failed to parse payload.fields_json: {fallbackEx.Message}");
                    return new Entity(logicalEntity);
                }
            }
        }

        private static CallToolResult? ValidateFetchXmlForEntity(string fetchXml, string expectedEntity)
        {
            try
            {
                var doc = XDocument.Parse(fetchXml);
                var entityElement = doc.Root?.Element("entity");
                var fetchEntity = entityElement?.Attribute("name")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(fetchEntity))
                    return McpToolResults.Error("payload.fetchxml must contain an <entity name=\"...\"> element.");
                if (!string.Equals(fetchEntity, expectedEntity, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error(
                        $"payload.fetchxml targets table '{fetchEntity}', which does not match entity_name '{expectedEntity}'.");
                return null;
            }
            catch (Exception ex)
            {
                return McpToolResults.Error($"payload.fetchxml is not valid XML: {ex.Message}");
            }
        }

        private static bool TryParseGuidArray(McpPayload payload, string key, out Guid[] guids, out CallToolResult? error)
        {
            guids = Array.Empty<Guid>();
            error = null;
            var raw = payload.GetStringArray(key);
            if (raw == null || raw.Length == 0) return true;

            var list = new List<Guid>(raw.Length);
            foreach (var item in raw)
            {
                if (!Guid.TryParse(item?.Trim(), out var gid) || gid == Guid.Empty)
                {
                    error = McpToolResults.Error($"payload.{key} contains an invalid GUID '{item}'.");
                    return false;
                }
                list.Add(gid);
            }
            guids = list.ToArray();
            return true;
        }

        private static object FormatDuplicateEntity(Entity e)
        {
            var fields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in e.Attributes)
            {
                fields[kv.Key] = kv.Value switch
                {
                    EntityReference er => new { id = er.Id, logicalName = er.LogicalName, name = er.Name },
                    OptionSetValue os => os.Value,
                    Money m => m.Value,
                    _ => kv.Value
                };
            }
            return new
            {
                id = e.Id,
                logicalName = e.LogicalName,
                attributes = fields
            };
        }

        private static object FormatDuplicatePair(Entity row)
        {
            var baseRef = row.GetAttributeValue<EntityReference>("baserecordid");
            var dupRef = row.GetAttributeValue<EntityReference>("duplicaterecordid");
            var ruleRef = row.GetAttributeValue<EntityReference>("duplicateruleid");

            var baseId = baseRef?.Id ?? row.GetAttributeValue<Guid?>("baserecordid");
            var dupId = dupRef?.Id ?? row.GetAttributeValue<Guid?>("duplicaterecordid");
            var ruleId = ruleRef?.Id ?? row.GetAttributeValue<Guid?>("duplicateruleid");

            return new
            {
                duplicateRecordRowId = row.Id,
                baseRecordId = baseId,
                baseRecordEntity = baseRef?.LogicalName,
                baseRecordName = baseRef?.Name,
                duplicateRecordId = dupId,
                duplicateRecordEntity = dupRef?.LogicalName,
                duplicateRecordName = dupRef?.Name,
                duplicateRuleId = ruleId,
                duplicateRuleName = ruleRef?.Name
            };
        }

        private static string MapAsyncState(int? stateCode) => stateCode switch
        {
            0 => "Ready",
            1 => "Suspended",
            2 => "Locked",
            AsyncStateCompleted => "Completed",
            _ => "Unknown"
        };

        private static string MapAsyncStatus(int? stateCode, int? statusCode) => statusCode switch
        {
            AsyncStatusSucceeded => "Succeeded",
            AsyncStatusFailed => "Failed",
            AsyncStatusCanceled => "Canceled",
            20 => "InProgress",
            21 => "Pausing",
            22 => "Canceling",
            10 => "Waiting",
            0 => "WaitingForResources",
            _ => MapAsyncState(stateCode)
        };
    }
}
