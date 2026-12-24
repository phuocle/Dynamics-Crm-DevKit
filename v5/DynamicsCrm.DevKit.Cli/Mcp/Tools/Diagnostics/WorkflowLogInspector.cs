#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics
{
    internal static class WorkflowLogInspector
    {
        private const int ClassicWorkflowCategory = 0;
        private const int CloudFlowCategory = 5;
        private const int ClassicWorkflowOperationType = 10;
        private const int DefaultMaxRecords = 50;
        private const int MaxAllowedRecords = 500;
        private const int DefaultMinutesAgo = 1440;
        private const int MaxMinutesAgo = 43200;
        private const int MaxMessageLength = 4000;
        private const int PrivilegeDeniedErrorCode = unchecked((int)0x80040220);
        private const int MissingPrivilegeErrorCode = unchecked((int)0x80048306);
        private const int AccessCheckFailedErrorCode = unchecked((int)0x8004021F);

        private static readonly HashSet<string> ValidActions = new(StringComparer.OrdinalIgnoreCase)
        {
            "list", "steps", "detail"
        };

        private static readonly Dictionary<string, int> StatusCodeMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["in_progress"] = 1,
            ["succeeded"] = 2,
            ["failed"] = 3,
            ["canceled"] = 4,
            ["waiting"] = 5
        };

        private static readonly Regex BearerHeaderRegex = new(
            @"(?i)\b(Authorization\s*:\s*(?:Bearer|Basic)\s+|Bearer\s+)([A-Za-z0-9\-._~+/]+=*)",
            RegexOptions.Compiled);

        private static readonly Regex JsonSecretRegex = new(
            @"(?i)(""(?:client_?secret|password|pwd|secret|api_?key|access_?token|refresh_?token|sharedaccesskey|accountkey|sas_?token|private_?key|token)""\s*:\s*"")([^""]*)("")",
            RegexOptions.Compiled);

        private static readonly Regex KeyValueSecretRegex = new(
            @"(?i)(\b(?:client_?secret|password|pwd|secret|api_?key|access_?token|refresh_?token|sharedaccesskey|accountkey|sas_?token|private_?key|token)\s*[=:]\s*)([^\s;,'""&<>]+)",
            RegexOptions.Compiled);

        private static readonly Regex QueryStringSecretRegex = new(
            @"(?i)([?&](?:sig|code|apikey|api_key|token|access_token|client_secret)=)([^&\s'""<>]+)",
            RegexOptions.Compiled);

        internal static CallToolResult Inspect(
            IOrganizationService orgService,
            string? recordId,
            string? entityName,
            int? minutesAgo,
            int? maxRecords,
            string? correlationId,
            McpPayload options,
            CancellationToken cancellationToken = default)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var rawAction = options.GetNullableString("action")?.Trim();
                var rawWorkflowId = options.GetNullableString("workflow_id")?.Trim();
                var rawInstanceId = options.GetNullableString("instance_id")?.Trim();
                var rawAsyncOpId = options.GetNullableString("asyncoperation_id")?.Trim();
                var rawStatus = options.GetNullableString("status")?.Trim();
                var rawFromDate = options.GetNullableString("from_date")?.Trim();
                var rawToDate = options.GetNullableString("to_date")?.Trim();
                var rawCursor = options.GetNullableString("cursor")?.Trim();
                var trimmedRecordId = string.IsNullOrWhiteSpace(recordId) ? null : recordId.Trim();
                var trimmedCorrelationId = string.IsNullOrWhiteSpace(correlationId) ? null : correlationId.Trim();

                if (!string.IsNullOrWhiteSpace(rawInstanceId) && !string.IsNullOrWhiteSpace(rawAsyncOpId) &&
                    !string.Equals(rawInstanceId, rawAsyncOpId, StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        "options.instance_id and options.asyncoperation_id cannot specify different GUIDs.",
                        "Pass only one of options.instance_id or options.asyncoperation_id.");
                }

                var effectiveInstanceInput = !string.IsNullOrWhiteSpace(rawInstanceId) ? rawInstanceId : rawAsyncOpId;

                var action = string.IsNullOrWhiteSpace(rawAction)
                    ? (!string.IsNullOrWhiteSpace(effectiveInstanceInput) ? "steps" : (trimmedRecordId != null ? "detail" : "list"))
                    : rawAction.ToLowerInvariant();

                if (!ValidActions.Contains(action))
                    return McpToolResults.Error(
                        $"Invalid options.action '{rawAction}'.",
                        "Valid values: 'list', 'steps', 'detail'.");

                if (action == "detail")
                {
                    if (trimmedRecordId == null || !Guid.TryParse(trimmedRecordId, out var logId) || logId == Guid.Empty)
                        return McpToolResults.Error(
                            "record_id must be a non-empty workflowlog GUID when options.action='detail'.",
                            "Pass a workflowLogId returned by inspect_diagnostics(resource='workflow_log', options={action:'list'|'steps'}).");
                    return HandleDetail(orgService, logId, cancellationToken);
                }

                var effectiveMaxRecords = maxRecords ?? DefaultMaxRecords;
                if (effectiveMaxRecords is < 1 or > MaxAllowedRecords)
                    return McpToolResults.Error(
                        $"max_records must be between 1 and {MaxAllowedRecords} for resource='workflow_log'.");

                if (minutesAgo.HasValue && minutesAgo.Value is < 1 or > MaxMinutesAgo)
                    return McpToolResults.Error(
                        $"minutes_ago must be between 1 and {MaxMinutesAgo} for resource='workflow_log'.");

                Guid? workflowId = null;
                if (!string.IsNullOrWhiteSpace(rawWorkflowId))
                {
                    if (!Guid.TryParse(rawWorkflowId, out var parsedWf) || parsedWf == Guid.Empty)
                        return McpToolResults.Error("options.workflow_id must be a non-empty GUID.");
                    workflowId = parsedWf;
                }

                Guid? instanceId = null;
                var instanceSource = effectiveInstanceInput ?? trimmedRecordId;
                if (!string.IsNullOrWhiteSpace(instanceSource))
                {
                    if (!Guid.TryParse(instanceSource, out var parsedInst) || parsedInst == Guid.Empty)
                        return McpToolResults.Error("instance_id / record_id must be a non-empty workflow instance (asyncoperation) GUID.");
                    instanceId = parsedInst;
                }

                if (action == "steps" && !instanceId.HasValue && !workflowId.HasValue)
                    return McpToolResults.Error(
                        "options.action='steps' requires options.instance_id (or record_id) or options.workflow_id.",
                        "Pass a classic workflow instance GUID (asyncoperationid) or classic workflow GUID.");

                Guid? parsedCorrelationId = null;
                if (trimmedCorrelationId != null)
                {
                    if (!Guid.TryParse(trimmedCorrelationId, out var corr) || corr == Guid.Empty)
                        return McpToolResults.Error("correlation_id must be a non-empty GUID.");
                    parsedCorrelationId = corr;
                }

                var normalizedStatus = string.IsNullOrWhiteSpace(rawStatus) ? "all" : rawStatus.ToLowerInvariant();
                int? statusValue = null;
                if (normalizedStatus != "all")
                {
                    if (!StatusCodeMap.TryGetValue(normalizedStatus, out var mappedStatus))
                        return McpToolResults.Error(
                            $"Invalid options.status '{rawStatus}'.",
                            "Valid values: 'all', 'succeeded', 'failed', 'in_progress', 'waiting', 'canceled'.");
                    statusValue = mappedStatus;
                }

                DateTime? fromUtc = null;
                DateTime? toUtc = null;
                if (!string.IsNullOrWhiteSpace(rawFromDate))
                {
                    if (!TryParseUtcDate(rawFromDate, out var parsedFrom))
                        return McpToolResults.Error($"Invalid options.from_date '{rawFromDate}'.", "Use ISO-8601 format, e.g. '2026-01-01T00:00:00Z'.");
                    fromUtc = parsedFrom;
                }
                if (!string.IsNullOrWhiteSpace(rawToDate))
                {
                    if (!TryParseUtcDate(rawToDate, out var parsedTo))
                        return McpToolResults.Error($"Invalid options.to_date '{rawToDate}'.", "Use ISO-8601 format, e.g. '2026-01-02T00:00:00Z'.");
                    toUtc = parsedTo;
                }
                if (fromUtc.HasValue && toUtc.HasValue && fromUtc.Value > toUtc.Value)
                    return McpToolResults.Error("options.from_date must be earlier than or equal to options.to_date.");

                if (!fromUtc.HasValue && !toUtc.HasValue)
                {
                    if (minutesAgo.HasValue)
                        fromUtc = DateTime.UtcNow.AddMinutes(-minutesAgo.Value);
                    else if (action == "list" && !workflowId.HasValue && !instanceId.HasValue && !parsedCorrelationId.HasValue)
                        fromUtc = DateTime.UtcNow.AddMinutes(-DefaultMinutesAgo);
                }

                WorkflowLogCursor? cursor = null;
                if (!string.IsNullOrWhiteSpace(rawCursor))
                {
                    if (!TryDecodeCursor(rawCursor, out cursor) || cursor == null)
                        return McpToolResults.Error(
                            "Invalid options.cursor for resource='workflow_log'.",
                            "Pass the exact nextCursor returned by a previous workflow_log call.");

                    if (!string.Equals(cursor.Action, action, StringComparison.OrdinalIgnoreCase) ||
                        cursor.InstanceId != instanceId ||
                        cursor.WorkflowId != workflowId)
                    {
                        return McpToolResults.Error(
                            "options.cursor does not match the current action, instance_id, or workflow_id and cannot be reused across different workflow instances.",
                            "Request page 1 without options.cursor when switching workflow or instance.");
                    }
                }

                // Resolve optional entity filter
                string? resolvedEntityLogical = null;
                int? entityTypeCode = null;
                if (!string.IsNullOrWhiteSpace(entityName))
                {
                    var entityResult = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "inspect_diagnostics(resource='workflow_log')");
                    if (!entityResult.IsSuccess)
                        return McpToolResults.Error(entityResult.Error, "Use inspect_metadata(resource='tables') to find valid entity names.");
                    resolvedEntityLogical = entityResult.Value.LogicalName;
                    entityTypeCode = entityResult.Value.ObjectTypeCode;
                    if (entityTypeCode is not > 0)
                    {
                        var metaResp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                        {
                            LogicalName = resolvedEntityLogical,
                            EntityFilters = EntityFilters.Entity
                        });
                        entityTypeCode = metaResp.EntityMetadata.ObjectTypeCode;
                    }
                }

                // Verify classic workflow definition if workflow_id was provided
                WorkflowInfo? verifiedWorkflow = null;
                if (workflowId.HasValue)
                {
                    var wfCheck = VerifyClassicWorkflow(orgService, workflowId.Value, cancellationToken);
                    if (wfCheck.Error != null)
                        return wfCheck.Error;
                    verifiedWorkflow = wfCheck.Workflow;
                }

                // Verify classic workflow instance (asyncoperation) if instance_id was provided
                InstanceInfo? verifiedInstance = null;
                if (instanceId.HasValue)
                {
                    var instCheck = VerifyClassicWorkflowInstance(orgService, instanceId.Value, workflowId, cancellationToken);
                    if (instCheck.Error != null)
                        return instCheck.Error;
                    verifiedInstance = instCheck.Instance;
                }

                return HandleQuery(
                    orgService,
                    action,
                    workflowId,
                    verifiedWorkflow,
                    instanceId,
                    verifiedInstance,
                    resolvedEntityLogical,
                    entityTypeCode,
                    statusValue,
                    normalizedStatus,
                    fromUtc,
                    toUtc,
                    parsedCorrelationId,
                    effectiveMaxRecords,
                    cursor,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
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

        private static CallToolResult HandleDetail(IOrganizationService orgService, Guid workflowLogId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fetch = BuildDetailFetch(workflowLogId);
            var response = orgService.RetrieveMultiple(new FetchExpression(fetch.ToString(SaveOptions.DisableFormatting)));
            if (response.Entities.Count == 0)
                return McpToolResults.Error(
                    $"Workflow log entry '{workflowLogId:D}' was not found.",
                    "Use inspect_diagnostics(resource='workflow_log', options={action:'list'}) to find valid workflowLogId values.");

            var row = response.Entities[0];
            var opType = ReadAliasedOptionSet(row, "job.operationtype");
            if (opType.HasValue && opType.Value != ClassicWorkflowOperationType)
            {
                return McpToolResults.Error(
                    $"Log entry '{workflowLogId:D}' belongs to a non-workflow system job (operationtype={opType.Value}), not a Classic Workflow.",
                    "Use inspect_diagnostics(resource='system_jobs') for generic system jobs.",
                    new { errorKind = "non_workflow_system_job", workflowLogId, operationType = opType.Value });
            }

            var mapped = MapEntry(row, includeFullMessage: true);
            var statusLabel = mapped.Status ?? "Unknown";
            var summary = $"Workflow log detail {mapped.WorkflowLogId}: step '{mapped.StepName ?? "(unnamed)"}' ({statusLabel}).";

            return McpToolResults.Success(summary, new
            {
                action = "detail",
                workflowLogId = mapped.WorkflowLogId,
                instanceId = mapped.InstanceId,
                workflowName = mapped.WorkflowName,
                correlationId = mapped.CorrelationId,
                step = ToOutputEntry(mapped)
            });
        }

        private static CallToolResult HandleQuery(
            IOrganizationService orgService,
            string action,
            Guid? workflowId,
            WorkflowInfo? verifiedWorkflow,
            Guid? instanceId,
            InstanceInfo? verifiedInstance,
            string? entityLogicalName,
            int? entityTypeCode,
            int? statusValue,
            string normalizedStatus,
            DateTime? fromUtc,
            DateTime? toUtc,
            Guid? correlationId,
            int maxRecords,
            WorkflowLogCursor? cursor,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = cursor?.Page ?? 1;
            var fetch = BuildListOrStepsFetch(
                action,
                workflowId,
                instanceId,
                entityTypeCode,
                statusValue,
                fromUtc,
                toUtc,
                correlationId,
                maxRecords,
                page,
                cursor?.Cookie);

            var response = orgService.RetrieveMultiple(new FetchExpression(fetch.ToString(SaveOptions.DisableFormatting)));

            var mapped = new List<MappedLogEntry>(response.Entities.Count);
            foreach (var row in response.Entities)
            {
                var entry = MapEntry(row, includeFullMessage: action == "steps");
                // Defensive guard: never mix rows from another instance when scoped to instanceId.
                if (instanceId.HasValue &&
                    !string.IsNullOrWhiteSpace(entry.InstanceId) &&
                    !string.Equals(entry.InstanceId, instanceId.Value.ToString("D"), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                mapped.Add(entry);
            }

            var ordered = action == "steps" || instanceId.HasValue
                ? mapped
                    .OrderBy(e => e.SortStartUtc)
                    .ThenBy(e => e.SortEndUtc)
                    .ThenBy(e => e.StepName ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.WorkflowLogId, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : mapped
                    .OrderByDescending(e => e.SortStartUtc)
                    .ThenBy(e => e.InstanceId ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.WorkflowLogId, StringComparer.OrdinalIgnoreCase)
                    .ToList();

            var hasMore = response.MoreRecords;
            string? nextCursor = null;
            if (hasMore && !string.IsNullOrWhiteSpace(response.PagingCookie) &&
                !string.Equals(response.PagingCookie, cursor?.Cookie, StringComparison.Ordinal) &&
                response.Entities.Count > 0)
            {
                nextCursor = EncodeCursor(new WorkflowLogCursor(page + 1, response.PagingCookie, action, instanceId, workflowId));
            }

            var distinctInstances = ordered
                .Select(e => e.InstanceId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var failedCount = ordered.Count(e => string.Equals(e.Status, "Failed", StringComparison.OrdinalIgnoreCase));
            var redactedCount = ordered.Count(e => e.MessageRedacted);

            var warnings = new List<string>();
            if (hasMore && nextCursor == null)
                warnings.Add("More workflow log rows exist, but Dataverse did not return a usable paging cookie.");

            var scopeDesc = instanceId.HasValue
                ? $"instance {instanceId.Value:D}"
                : (workflowId.HasValue ? $"workflow {workflowId.Value:D}" : "classic workflows");

            var summary = ordered.Count == 0
                ? $"0 classic workflow log entries found for {scopeDesc}."
                : $"Found {ordered.Count} classic workflow log {(ordered.Count == 1 ? "entry" : "entries")} for {scopeDesc} (page={page}, failed={failedCount}, hasMore={hasMore}).";

            return McpToolResults.Success(summary, new
            {
                action,
                workflowId = workflowId?.ToString("D"),
                workflowName = verifiedWorkflow?.Name ?? verifiedInstance?.WorkflowName,
                instanceId = instanceId?.ToString("D"),
                instanceName = verifiedInstance?.Name,
                entityName = entityLogicalName,
                statusFilter = normalizedStatus == "all" ? null : normalizedStatus,
                correlationId = correlationId?.ToString("D"),
                fromDate = fromUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                toDate = toUtc?.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                page,
                maxRecords,
                count = ordered.Count,
                failedCount,
                redactedCount,
                distinctInstanceCount = distinctInstances.Length,
                hasMore,
                nextCursor,
                warnings = warnings.Count > 0 ? warnings.ToArray() : null,
                entries = ordered.Select(ToOutputEntry).ToArray()
            });
        }

        private static (WorkflowInfo? Workflow, CallToolResult? Error) VerifyClassicWorkflow(
            IOrganizationService orgService,
            Guid workflowId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fetch = new XElement("fetch", new XAttribute("top", 1),
                new XElement("entity", new XAttribute("name", "workflow"),
                    new XElement("attribute", new XAttribute("name", "workflowid")),
                    new XElement("attribute", new XAttribute("name", "name")),
                    new XElement("attribute", new XAttribute("name", "category")),
                    new XElement("attribute", new XAttribute("name", "primaryentity")),
                    new XElement("filter",
                        new XElement("condition",
                            new XAttribute("attribute", "workflowid"),
                            new XAttribute("operator", "eq"),
                            new XAttribute("value", workflowId.ToString("D"))))));

            var result = orgService.RetrieveMultiple(new FetchExpression(fetch.ToString(SaveOptions.DisableFormatting)));
            if (result.Entities.Count == 0)
            {
                return (null, McpToolResults.Error(
                    $"Workflow '{workflowId:D}' was not found.",
                    "Use inspect_automation(resource='workflows') to find valid Classic Workflow IDs."));
            }

            var wf = result.Entities[0];
            var name = wf.GetAttributeValue<string>("name") ?? workflowId.ToString("D");
            var category = wf.GetAttributeValue<OptionSetValue>("category")?.Value;

            if (category == CloudFlowCategory)
            {
                return (null, McpToolResults.Error(
                    $"Workflow '{name}' ({workflowId:D}) is a Power Automate Cloud Flow (category=5), not a Classic Workflow.",
                    "Use inspect_automation(resource='flows') to inspect Cloud Flow run history. workflow_log does not return Cloud Flow history.",
                    new { errorKind = "cloud_flow_not_supported", workflowId, category }));
            }

            if (category.HasValue && category.Value != ClassicWorkflowCategory)
            {
                return (null, McpToolResults.Error(
                    $"Workflow '{name}' ({workflowId:D}) is not a Classic Workflow (category={category.Value}).",
                    "Pass a Classic Workflow ID (category=0). Use inspect_automation(resource='workflows') to list Classic Workflows.",
                    new { errorKind = "unsupported_workflow_category", workflowId, category = category.Value }));
            }

            return (new WorkflowInfo(workflowId, name, wf.GetAttributeValue<string>("primaryentity")), null);
        }

        private static (InstanceInfo? Instance, CallToolResult? Error) VerifyClassicWorkflowInstance(
            IOrganizationService orgService,
            Guid instanceId,
            Guid? expectedWorkflowId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fetch = new XElement("fetch", new XAttribute("top", 1),
                new XElement("entity", new XAttribute("name", "asyncoperation"),
                    new XElement("attribute", new XAttribute("name", "asyncoperationid")),
                    new XElement("attribute", new XAttribute("name", "name")),
                    new XElement("attribute", new XAttribute("name", "operationtype")),
                    new XElement("attribute", new XAttribute("name", "workflowactivationid")),
                    new XElement("attribute", new XAttribute("name", "correlationid")),
                    new XElement("filter",
                        new XElement("condition",
                            new XAttribute("attribute", "asyncoperationid"),
                            new XAttribute("operator", "eq"),
                            new XAttribute("value", instanceId.ToString("D")))),
                    new XElement("link-entity",
                        new XAttribute("name", "workflow"),
                        new XAttribute("from", "workflowid"),
                        new XAttribute("to", "workflowactivationid"),
                        new XAttribute("alias", "wf"),
                        new XAttribute("link-type", "outer"),
                        new XElement("attribute", new XAttribute("name", "workflowid")),
                        new XElement("attribute", new XAttribute("name", "parentworkflowid")),
                        new XElement("attribute", new XAttribute("name", "category")),
                        new XElement("attribute", new XAttribute("name", "name")))));

            var result = orgService.RetrieveMultiple(new FetchExpression(fetch.ToString(SaveOptions.DisableFormatting)));
            if (result.Entities.Count == 0)
            {
                return (null, McpToolResults.Error(
                    $"Workflow instance (system job) '{instanceId:D}' was not found.",
                    "Use inspect_diagnostics(resource='system_jobs', options={operation_type:'workflow', status:'all'}) to find valid workflow instance IDs."));
            }

            var job = result.Entities[0];
            var opType = job.GetAttributeValue<OptionSetValue>("operationtype")?.Value;
            if (opType.HasValue && opType.Value != ClassicWorkflowOperationType)
            {
                return (null, McpToolResults.Error(
                    $"System job '{instanceId:D}' is not a Classic Workflow instance (operationtype={opType.Value}).",
                    "Use inspect_diagnostics(resource='system_jobs', record_id=...) for generic system jobs.",
                    new { errorKind = "non_workflow_system_job", instanceId, operationType = opType.Value }));
            }

            var wfCategory = ReadAliasedOptionSet(job, "wf.category");
            if (wfCategory == CloudFlowCategory)
            {
                return (null, McpToolResults.Error(
                    $"Instance '{instanceId:D}' belongs to a Power Automate Cloud Flow (category=5), not a Classic Workflow.",
                    "Use inspect_automation(resource='flows') to inspect Cloud Flow run history.",
                    new { errorKind = "cloud_flow_not_supported", instanceId, category = wfCategory }));
            }

            var activationRef = job.GetAttributeValue<EntityReference>("workflowactivationid");
            var wfId = ReadAliasedGuid(job, "wf.workflowid");
            var parentWfId = ReadAliasedEntityReference(job, "wf.parentworkflowid")?.Id;

            if (expectedWorkflowId.HasValue && (activationRef != null || wfId.HasValue || parentWfId.HasValue))
            {
                var matches = (activationRef != null && activationRef.Id == expectedWorkflowId.Value) ||
                              (wfId.HasValue && wfId.Value == expectedWorkflowId.Value) ||
                              (parentWfId.HasValue && parentWfId.Value == expectedWorkflowId.Value);
                if (!matches)
                {
                    return (null, McpToolResults.Error(
                        $"Workflow instance '{instanceId:D}' does not belong to workflow '{expectedWorkflowId.Value:D}'.",
                        "Verify options.instance_id and options.workflow_id belong to the same Classic Workflow."));
                }
            }

            var instanceName = job.GetAttributeValue<string>("name");
            var workflowName = ReadAliasedString(job, "wf.name") ?? activationRef?.Name;
            return (new InstanceInfo(instanceId, instanceName, workflowName), null);
        }

        private static XElement BuildListOrStepsFetch(
            string action,
            Guid? workflowId,
            Guid? instanceId,
            int? entityTypeCode,
            int? statusValue,
            DateTime? fromUtc,
            DateTime? toUtc,
            Guid? correlationId,
            int maxRecords,
            int page,
            string? cookie)
        {
            var fetch = new XElement("fetch",
                new XAttribute("count", maxRecords),
                new XAttribute("page", page));
            if (!string.IsNullOrWhiteSpace(cookie))
                fetch.SetAttributeValue("paging-cookie", cookie);

            var entity = new XElement("entity", new XAttribute("name", "workflowlog"),
                new XElement("attribute", new XAttribute("name", "workflowlogid")),
                new XElement("attribute", new XAttribute("name", "asyncoperationid")),
                new XElement("attribute", new XAttribute("name", "regardingobjectid")),
                new XElement("attribute", new XAttribute("name", "stepname")),
                new XElement("attribute", new XAttribute("name", "stagename")),
                new XElement("attribute", new XAttribute("name", "activityname")),
                new XElement("attribute", new XAttribute("name", "description")),
                new XElement("attribute", new XAttribute("name", "status")),
                new XElement("attribute", new XAttribute("name", "errorcode")),
                new XElement("attribute", new XAttribute("name", "message")),
                new XElement("attribute", new XAttribute("name", "startedon")),
                new XElement("attribute", new XAttribute("name", "completedon")),
                new XElement("attribute", new XAttribute("name", "duration")),
                new XElement("attribute", new XAttribute("name", "createdon")),
                new XElement("attribute", new XAttribute("name", "childworkflowinstanceid")));

            var filter = new XElement("filter", new XAttribute("type", "and"));
            if (instanceId.HasValue)
                filter.Add(new XElement("condition",
                    new XAttribute("attribute", "asyncoperationid"),
                    new XAttribute("operator", "eq"),
                    new XAttribute("value", instanceId.Value.ToString("D"))));
            if (statusValue.HasValue)
                filter.Add(new XElement("condition",
                    new XAttribute("attribute", "status"),
                    new XAttribute("operator", "eq"),
                    new XAttribute("value", statusValue.Value)));
            if (fromUtc.HasValue)
                filter.Add(new XElement("condition",
                    new XAttribute("attribute", "createdon"),
                    new XAttribute("operator", "ge"),
                    new XAttribute("value", fromUtc.Value.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))));
            if (toUtc.HasValue)
                filter.Add(new XElement("condition",
                    new XAttribute("attribute", "createdon"),
                    new XAttribute("operator", "le"),
                    new XAttribute("value", toUtc.Value.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))));

            if (filter.HasElements)
                entity.Add(filter);

            // Always join asyncoperation with operationtype = 10 (Classic Workflow)
            var jobLink = new XElement("link-entity",
                new XAttribute("name", "asyncoperation"),
                new XAttribute("from", "asyncoperationid"),
                new XAttribute("to", "asyncoperationid"),
                new XAttribute("alias", "job"),
                new XAttribute("link-type", "inner"),
                new XElement("attribute", new XAttribute("name", "name")),
                new XElement("attribute", new XAttribute("name", "operationtype")),
                new XElement("attribute", new XAttribute("name", "workflowactivationid")),
                new XElement("attribute", new XAttribute("name", "correlationid")),
                new XElement("attribute", new XAttribute("name", "primaryentitytype")));

            var jobFilter = new XElement("filter", new XAttribute("type", "and"),
                new XElement("condition",
                    new XAttribute("attribute", "operationtype"),
                    new XAttribute("operator", "eq"),
                    new XAttribute("value", ClassicWorkflowOperationType)));
            if (correlationId.HasValue)
                jobFilter.Add(new XElement("condition",
                    new XAttribute("attribute", "correlationid"),
                    new XAttribute("operator", "eq"),
                    new XAttribute("value", correlationId.Value.ToString("D"))));
            if (entityTypeCode.HasValue)
                jobFilter.Add(new XElement("condition",
                    new XAttribute("attribute", "primaryentitytype"),
                    new XAttribute("operator", "eq"),
                    new XAttribute("value", entityTypeCode.Value)));
            jobLink.Add(jobFilter);

            if (workflowId.HasValue)
            {
                var wfLink = new XElement("link-entity",
                    new XAttribute("name", "workflow"),
                    new XAttribute("from", "workflowid"),
                    new XAttribute("to", "workflowactivationid"),
                    new XAttribute("alias", "wf"),
                    new XAttribute("link-type", "inner"),
                    new XElement("attribute", new XAttribute("name", "name")),
                    new XElement("filter", new XAttribute("type", "and"),
                        new XElement("condition",
                            new XAttribute("attribute", "category"),
                            new XAttribute("operator", "eq"),
                            new XAttribute("value", ClassicWorkflowCategory)),
                        new XElement("filter", new XAttribute("type", "or"),
                            new XElement("condition",
                                new XAttribute("attribute", "workflowid"),
                                new XAttribute("operator", "eq"),
                                new XAttribute("value", workflowId.Value.ToString("D"))),
                            new XElement("condition",
                                new XAttribute("attribute", "parentworkflowid"),
                                new XAttribute("operator", "eq"),
                                new XAttribute("value", workflowId.Value.ToString("D"))))));
                jobLink.Add(wfLink);
            }

            entity.Add(jobLink);

            var descending = action == "list" && !instanceId.HasValue;
            entity.Add(new XElement("order", new XAttribute("attribute", "startedon"), new XAttribute("descending", descending ? "true" : "false")));
            entity.Add(new XElement("order", new XAttribute("attribute", "createdon"), new XAttribute("descending", descending ? "true" : "false")));
            entity.Add(new XElement("order", new XAttribute("attribute", "workflowlogid"), new XAttribute("descending", "false")));

            fetch.Add(entity);
            return fetch;
        }

        private static XElement BuildDetailFetch(Guid workflowLogId) =>
            new("fetch", new XAttribute("top", 1),
                new XElement("entity", new XAttribute("name", "workflowlog"),
                    new XElement("attribute", new XAttribute("name", "workflowlogid")),
                    new XElement("attribute", new XAttribute("name", "asyncoperationid")),
                    new XElement("attribute", new XAttribute("name", "regardingobjectid")),
                    new XElement("attribute", new XAttribute("name", "stepname")),
                    new XElement("attribute", new XAttribute("name", "stagename")),
                    new XElement("attribute", new XAttribute("name", "activityname")),
                    new XElement("attribute", new XAttribute("name", "description")),
                    new XElement("attribute", new XAttribute("name", "status")),
                    new XElement("attribute", new XAttribute("name", "errorcode")),
                    new XElement("attribute", new XAttribute("name", "message")),
                    new XElement("attribute", new XAttribute("name", "startedon")),
                    new XElement("attribute", new XAttribute("name", "completedon")),
                    new XElement("attribute", new XAttribute("name", "duration")),
                    new XElement("attribute", new XAttribute("name", "createdon")),
                    new XElement("attribute", new XAttribute("name", "childworkflowinstanceid")),
                    new XElement("filter",
                        new XElement("condition",
                            new XAttribute("attribute", "workflowlogid"),
                            new XAttribute("operator", "eq"),
                            new XAttribute("value", workflowLogId.ToString("D")))),
                    new XElement("link-entity",
                        new XAttribute("name", "asyncoperation"),
                        new XAttribute("from", "asyncoperationid"),
                        new XAttribute("to", "asyncoperationid"),
                        new XAttribute("alias", "job"),
                        new XAttribute("link-type", "outer"),
                        new XElement("attribute", new XAttribute("name", "name")),
                        new XElement("attribute", new XAttribute("name", "operationtype")),
                        new XElement("attribute", new XAttribute("name", "workflowactivationid")),
                        new XElement("attribute", new XAttribute("name", "correlationid")))));

        private static MappedLogEntry MapEntry(Entity row, bool includeFullMessage)
        {
            var asyncOpRef = row.GetAttributeValue<EntityReference>("asyncoperationid");
            var regardingRef = row.GetAttributeValue<EntityReference>("regardingobjectid");
            var childRef = row.GetAttributeValue<EntityReference>("childworkflowinstanceid");
            var startedOn = row.GetAttributeValue<DateTime?>("startedon");
            var completedOn = row.GetAttributeValue<DateTime?>("completedon");
            var createdOn = row.GetAttributeValue<DateTime?>("createdon");
            var rawDuration = row.GetAttributeValue<int?>("duration");

            long? durationMs = null;
            if (startedOn.HasValue && completedOn.HasValue && completedOn.Value >= startedOn.Value)
                durationMs = (long)Math.Round((completedOn.Value - startedOn.Value).TotalMilliseconds);
            else if (rawDuration.HasValue && rawDuration.Value >= 0)
                durationMs = rawDuration.Value * 1000L;

            var statusOpt = row.GetAttributeValue<OptionSetValue>("status")?.Value;
            var statusLabel = row.FormattedValues.Contains("status")
                ? row.FormattedValues["status"]
                : statusOpt switch
                {
                    1 => "In Progress",
                    2 => "Succeeded",
                    3 => "Failed",
                    4 => "Canceled",
                    5 => "Waiting",
                    _ => null
                };

            var rawMessage = row.GetAttributeValue<string>("message");
            var (redactedMessage, msgRedacted) = RedactSensitiveText(rawMessage);
            var cappedMessage = CapText(redactedMessage, includeFullMessage ? MaxMessageLength : 500);

            var rawDescription = row.GetAttributeValue<string>("description");
            var (redactedDescription, descRedacted) = RedactSensitiveText(rawDescription);

            var workflowActivation = ReadAliasedEntityReference(row, "job.workflowactivationid");
            var workflowName = ReadAliasedString(row, "wf.name") ?? workflowActivation?.Name ?? ReadAliasedString(row, "job.name");
            var correlationGuid = ReadAliasedGuid(row, "job.correlationid");

            return new MappedLogEntry(
                WorkflowLogId: row.Id.ToString("D"),
                InstanceId: asyncOpRef?.Id.ToString("D"),
                InstanceName: asyncOpRef?.Name ?? ReadAliasedString(row, "job.name"),
                WorkflowName: NullIfWhiteSpace(workflowName),
                StepName: NullIfWhiteSpace(row.GetAttributeValue<string>("stepname")),
                StageName: NullIfWhiteSpace(row.GetAttributeValue<string>("stagename")),
                ActivityName: NullIfWhiteSpace(row.GetAttributeValue<string>("activityname")),
                Description: NullIfWhiteSpace(redactedDescription),
                Status: NullIfWhiteSpace(statusLabel),
                StatusCode: statusOpt,
                ErrorCode: row.GetAttributeValue<int?>("errorcode"),
                Message: NullIfWhiteSpace(cappedMessage),
                MessageRedacted: msgRedacted || descRedacted,
                StartedOn: FormatUtc(startedOn),
                CompletedOn: FormatUtc(completedOn),
                CreatedOn: FormatUtc(createdOn),
                DurationMs: durationMs,
                RegardingRecord: regardingRef != null ? $"{regardingRef.LogicalName}/{regardingRef.Id:D}" : null,
                ChildWorkflowInstanceId: childRef?.Id.ToString("D"),
                CorrelationId: correlationGuid?.ToString("D"),
                SortStartUtc: ToSortUtc(startedOn ?? createdOn),
                SortEndUtc: ToSortUtc(completedOn));
        }

        private static DateTime ToSortUtc(DateTime? dt) =>
            dt.HasValue ? (dt.Value.Kind == DateTimeKind.Utc ? dt.Value : dt.Value.ToUniversalTime()) : DateTime.MaxValue;

        private static object ToOutputEntry(MappedLogEntry e) => new
        {
            workflowLogId = e.WorkflowLogId,
            instanceId = e.InstanceId,
            instanceName = e.InstanceName,
            workflowName = e.WorkflowName,
            stepName = e.StepName,
            stageName = e.StageName,
            activityName = e.ActivityName,
            description = e.Description,
            status = e.Status,
            statusCode = e.StatusCode,
            errorCode = e.ErrorCode,
            message = e.Message,
            messageRedacted = e.MessageRedacted,
            startedOn = e.StartedOn,
            completedOn = e.CompletedOn,
            createdOn = e.CreatedOn,
            durationMs = e.DurationMs,
            regardingRecord = e.RegardingRecord,
            childWorkflowInstanceId = e.ChildWorkflowInstanceId,
            correlationId = e.CorrelationId
        };

        internal static (string? Redacted, bool WasRedacted) RedactSensitiveText(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return (text, false);

            var current = text;
            var changed = false;

            string Apply(Regex regex, string replacement)
            {
                var updated = regex.Replace(current, replacement);
                if (!string.Equals(updated, current, StringComparison.Ordinal))
                    changed = true;
                return updated;
            }

            current = Apply(BearerHeaderRegex, "$1[REDACTED]");
            current = Apply(JsonSecretRegex, "$1[REDACTED]$3");
            current = Apply(KeyValueSecretRegex, "$1[REDACTED]");
            current = Apply(QueryStringSecretRegex, "$1[REDACTED]");

            return (current, changed);
        }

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
                    msg.Contains("seclib") || msg.Contains("principal user") || msg.Contains("insufficient permissions"))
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
                "Permission denied while reading classic workflow logs (workflowlog / asyncoperation / workflow). This is an access error, not an empty log.",
                "Verify the signed-in user has read privileges on Workflow Log (prvReadWorkflowSession / prvReadAsyncOperation / prvReadWorkflow), then retry.",
                new
                {
                    errorKind = "permission_denied",
                    errorCode,
                    message = ex.Message
                });
        }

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

        private static int? ReadAliasedOptionSet(Entity row, string alias)
        {
            if (!row.Attributes.TryGetValue(alias, out var raw)) return null;
            var val = raw is AliasedValue av ? av.Value : raw;
            return val switch
            {
                OptionSetValue opt => opt.Value,
                int i => i,
                _ => null
            };
        }

        private static string? ReadAliasedString(Entity row, string alias)
        {
            if (!row.Attributes.TryGetValue(alias, out var raw)) return null;
            var val = raw is AliasedValue av ? av.Value : raw;
            return val as string;
        }

        private static Guid? ReadAliasedGuid(Entity row, string alias)
        {
            if (!row.Attributes.TryGetValue(alias, out var raw)) return null;
            var val = raw is AliasedValue av ? av.Value : raw;
            return val is Guid g ? g : null;
        }

        private static EntityReference? ReadAliasedEntityReference(Entity row, string alias)
        {
            if (!row.Attributes.TryGetValue(alias, out var raw)) return null;
            var val = raw is AliasedValue av ? av.Value : raw;
            return val as EntityReference;
        }

        private static string EncodeCursor(WorkflowLogCursor cursor)
        {
            var json = JsonSerializer.Serialize(cursor);
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        }

        private static bool TryDecodeCursor(string token, out WorkflowLogCursor? cursor)
        {
            cursor = null;
            try
            {
                var bytes = Convert.FromBase64String(token);
                var parsed = JsonSerializer.Deserialize<WorkflowLogCursor>(Encoding.UTF8.GetString(bytes));
                if (parsed == null || parsed.Page < 2 || string.IsNullOrWhiteSpace(parsed.Cookie) || string.IsNullOrWhiteSpace(parsed.Action))
                    return false;
                cursor = parsed;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private sealed record WorkflowInfo(Guid Id, string Name, string? PrimaryEntity);
        private sealed record InstanceInfo(Guid Id, string? Name, string? WorkflowName);
        private sealed record WorkflowLogCursor(int Page, string Cookie, string Action, Guid? InstanceId, Guid? WorkflowId);

        private sealed record MappedLogEntry(
            string WorkflowLogId,
            string? InstanceId,
            string? InstanceName,
            string? WorkflowName,
            string? StepName,
            string? StageName,
            string? ActivityName,
            string? Description,
            string? Status,
            int? StatusCode,
            int? ErrorCode,
            string? Message,
            bool MessageRedacted,
            string? StartedOn,
            string? CompletedOn,
            string? CreatedOn,
            long? DurationMs,
            string? RegardingRecord,
            string? ChildWorkflowInstanceId,
            string? CorrelationId,
            DateTime SortStartUtc,
            DateTime SortEndUtc);
    }
}
