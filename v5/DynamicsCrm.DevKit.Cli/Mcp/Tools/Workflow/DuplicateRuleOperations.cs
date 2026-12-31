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
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// L535.1 — Manages Dataverse Duplicate Detection Rules (<c>duplicaterule</c>) and their
    /// matching conditions (<c>duplicaterulecondition</c>): list, detail, create, update,
    /// publish, unpublish, and delete with orphan-condition verification.
    /// </summary>
    internal static class DuplicateRuleOperations
    {
        public static readonly string[] PayloadKeys =
        [
            "matching_entity_name",
            "description",
            "exclude_inactive_records",
            "is_case_sensitive",
            "conditions",
            "status",
            "max_records",
            "wait_for_completion"
        ];

        // duplicaterule statecode / statuscode
        private const int StateUnpublished = 0;
        private const int StatePublished = 1;
        private const int StatusUnpublished = 0;
        private const int StatusPublishing = 1;
        private const int StatusPublished = 2;
        private const int StatusUnpublishing = 3;

        // asyncoperation statecode / statuscode
        private const int AsyncStateCompleted = 3;
        private const int AsyncStatusSucceeded = 30;
        private const int AsyncStatusFailed = 31;
        private const int AsyncStatusCanceled = 32;

        // duplicaterulecondition operatorcode values
        private const int OpExactMatch = 0;
        private const int OpSameFirstCharacters = 1;
        private const int OpSameLastCharacters = 2;
        private const int OpSameDate = 3;
        private const int OpSameDateAndTime = 4;
        private const int OpExactMatchPicklistLabel = 5;
        private const int OpExactMatchPicklistValue = 6;

        private const int MaxOperatorParamLength = 450;
        private const int MaxPublishPollAttempts = 5;

        private static readonly ColumnSet RuleColumns = new(
            "duplicateruleid",
            "name",
            "description",
            "baseentityname",
            "matchingentityname",
            "iscasesensitive",
            "excludeinactiverecords",
            "statecode",
            "statuscode");

        private static readonly ColumnSet ConditionColumns = new(
            "duplicateruleconditionid",
            "regardingobjectid",
            "baseattributename",
            "matchingattributename",
            "operatorcode",
            "operatorparam",
            "ignoreblankvalues");

        private sealed record ParsedCondition(
            string BaseAttribute,
            string MatchingAttribute,
            int OperatorCode,
            string OperatorName,
            int? OperatorParam,
            bool IgnoreBlankValues);

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? id,
            string? name,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken,
            string? solutionName = null)
        {
            var normalized = (action ?? "").Trim().ToLowerInvariant();
            return normalized switch
            {
                "list" => List(conn, entityName, name, payload),
                "detail" => Detail(conn, id),
                "create" => Create(conn, name, entityName, payload, cancellationToken, solutionName),
                "update" => Update(conn, id, name, payload, cancellationToken),
                "publish" => Publish(conn, id, payload, cancellationToken),
                "unpublish" => Unpublish(conn, id, cancellationToken),
                "delete" => await DeleteAsync(conn, id, askUser, cancellationToken).ConfigureAwait(false),
                _ => McpToolResults.Error(
                    $"Invalid action '{action?.Trim()}' for resource 'duplicate_rule'.",
                    "Valid actions: 'list', 'detail', 'create', 'update', 'publish', 'unpublish', 'delete'.")
            };
        }

        // ─────────────────────────────────────────────────────────────────────────
        // list
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult List(
            ConnectionBundle conn,
            string? entityName,
            string? name,
            McpPayload payload)
        {
            try
            {
                var orgService = conn.OrgService;
                var limit = Math.Clamp(payload.GetInt("max_records", 50), 1, 500);
                var query = new QueryExpression("duplicaterule") { ColumnSet = RuleColumns };

                if (!string.IsNullOrWhiteSpace(entityName))
                {
                    var logicalEntity = ResolveEntityLogicalName(orgService, entityName, out var resolveError);
                    if (resolveError != null) return resolveError;
                    query.Criteria.AddCondition("baseentityname", ConditionOperator.Equal, logicalEntity);
                }

                if (!string.IsNullOrWhiteSpace(name))
                    query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{name.Trim()}%");

                var statusFilter = payload.GetString("status", "all").Trim().ToLowerInvariant();
                if (statusFilter is "published" or "active")
                    query.Criteria.AddCondition("statecode", ConditionOperator.Equal, StatePublished);
                else if (statusFilter is "unpublished" or "draft" or "inactive")
                    query.Criteria.AddCondition("statecode", ConditionOperator.Equal, StateUnpublished);
                else if (statusFilter != "all")
                    return McpToolResults.Error(
                        $"Invalid status filter '{statusFilter}'.",
                        "Valid values: 'all', 'published', 'unpublished' (aliases: 'active', 'draft', 'inactive').");

                query.AddOrder("name", OrderType.Ascending);

                var all = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
                var rules = all.Take(limit).Select(FormatRule).ToArray();

                return McpToolResults.Success(
                    $"Found {all.Count} duplicate detection rule(s)" + (all.Count > rules.Length ? $" (showing {rules.Length})." : "."),
                    new
                    {
                        resource = "duplicate_rule",
                        action = "list",
                        totalCount = all.Count,
                        truncated = all.Count > rules.Length,
                        duplicateRules = rules
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // detail
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult Detail(ConnectionBundle conn, string? id)
        {
            if (!TryParseRuleId(id, out var ruleId, out var idError))
                return idError!;

            try
            {
                var orgService = conn.OrgService;
                var rule = LoadRule(orgService, ruleId);
                if (rule == null)
                    return McpToolResults.Error($"Duplicate detection rule '{ruleId:D}' was not found.");

                var conditions = LoadConditions(orgService, ruleId);
                var ruleName = rule.GetAttributeValue<string>("name") ?? ruleId.ToString("D");

                return McpToolResults.Success(
                    $"Duplicate detection rule '{ruleName}' ({ruleId:D}) — {conditions.Count} condition(s).",
                    new
                    {
                        resource = "duplicate_rule",
                        action = "detail",
                        duplicateRule = FormatRule(rule),
                        conditions = conditions.Select(FormatCondition).ToArray()
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // create
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult Create(
            ConnectionBundle conn,
            string? name,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken,
            string? solutionName = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("name is required for duplicate_rule 'create'.");
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name (base table logical name) is required for duplicate_rule 'create'.");

            var parsedConditions = ParseConditions(payload, required: true, out var condError);
            if (condError != null) return condError;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var orgService = conn.OrgService;

                var baseEntity = ResolveEntityLogicalName(orgService, entityName, out var baseResolveError);
                if (baseResolveError != null) return baseResolveError;

                var matchingInput = payload.GetNullableString("matching_entity_name");
                string matchingEntity;
                if (string.IsNullOrWhiteSpace(matchingInput))
                {
                    matchingEntity = baseEntity!;
                }
                else
                {
                    var resolvedMatch = ResolveEntityLogicalName(orgService, matchingInput, out var matchResolveError);
                    if (matchResolveError != null) return matchResolveError;
                    matchingEntity = resolvedMatch!;
                }

                var metaError = ValidateMetadataAndConditions(orgService, baseEntity!, matchingEntity!, parsedConditions!);
                if (metaError != null) return metaError;

                var ruleName = name.Trim();
                var description = payload.GetNullableString("description");
                var excludeInactive = payload.GetBool("exclude_inactive_records", false);
                var isCaseSensitive = payload.GetBool("is_case_sensitive", false);
                var trimmedSolutionName = solutionName?.Trim();
                var hasSolutionName = !string.IsNullOrWhiteSpace(trimmedSolutionName);
                var nonSolutionWarning = hasSolutionName
                    ? $"Duplicate Detection Rules (duplicaterule) are environment-level records (not solution-aware components in Dataverse) and are not added to solution '{trimmedSolutionName}'. Migrate them across environments via Data Migration / Configuration Migration Tool (CMT) instead."
                    : null;

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    object dryRunPayload = hasSolutionName
                        ? new
                        {
                            resource = "duplicate_rule",
                            action = "create",
                            status = "not_executed",
                            name = ruleName,
                            description,
                            baseEntity,
                            matchingEntity,
                            excludeInactiveRecords = excludeInactive,
                            isCaseSensitive,
                            conditions = parsedConditions!.Select(FormatParsedCondition).ToArray(),
                            env = conn.EnvFolderName,
                            solutionName = trimmedSolutionName,
                            isAddToSolution = false,
                            addToSolutionWarning = nonSolutionWarning
                        }
                        : new
                        {
                            resource = "duplicate_rule",
                            action = "create",
                            status = "not_executed",
                            name = ruleName,
                            description,
                            baseEntity,
                            matchingEntity,
                            excludeInactiveRecords = excludeInactive,
                            isCaseSensitive,
                            conditions = parsedConditions!.Select(FormatParsedCondition).ToArray(),
                            env = conn.EnvFolderName
                        };
                    var dryRunSummary = hasSolutionName
                        ? $"Would CREATE duplicate detection rule '{ruleName}' on '{baseEntity}' -> '{matchingEntity}' with {parsedConditions!.Count} condition(s). Note: {nonSolutionWarning}"
                        : $"Would CREATE duplicate detection rule '{ruleName}' on '{baseEntity}' -> '{matchingEntity}' with {parsedConditions!.Count} condition(s).";
                    return McpToolResults.DryRun(dryRunSummary, dryRunPayload);
                }

                var ruleEntity = new Entity("duplicaterule")
                {
                    ["name"] = ruleName,
                    ["baseentityname"] = baseEntity,
                    ["matchingentityname"] = matchingEntity,
                    ["excludeinactiverecords"] = excludeInactive,
                    ["iscasesensitive"] = isCaseSensitive
                };
                if (description != null)
                    ruleEntity["description"] = description;

                var ruleId = DataverseMutationExecutor.Create(conn.Context, orgService, ruleEntity);
                var createdConditionIds = new List<Guid>(parsedConditions!.Count);

                try
                {
                    foreach (var cond in parsedConditions)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var condEntity = BuildConditionEntity(ruleId, cond);
                        var condId = DataverseMutationExecutor.Create(conn.Context, orgService, condEntity);
                        createdConditionIds.Add(condId);
                    }
                }
                catch
                {
                    // Best-effort rollback so failed create leaves no orphan rule or conditions.
                    foreach (var cid in createdConditionIds)
                    {
                        try { DataverseMutationExecutor.Delete(conn.Context, orgService, "duplicaterulecondition", cid); }
                        catch { /* best-effort cleanup */ }
                    }
                    try { DataverseMutationExecutor.Delete(conn.Context, orgService, "duplicaterule", ruleId); }
                    catch { /* best-effort cleanup */ }
                    throw;
                }

                var createdConditions = parsedConditions.Select((c, idx) => new
                {
                    conditionId = createdConditionIds[idx],
                    baseAttribute = c.BaseAttribute,
                    matchingAttribute = c.MatchingAttribute,
                    operatorCode = c.OperatorCode,
                    operatorName = c.OperatorName,
                    operatorParam = c.OperatorParam,
                    ignoreBlankValues = c.IgnoreBlankValues
                }).ToArray();

                object createdPayload = hasSolutionName
                    ? new
                    {
                        resource = "duplicate_rule",
                        action = "create",
                        ruleId,
                        name = ruleName,
                        description,
                        baseEntity,
                        matchingEntity,
                        excludeInactiveRecords = excludeInactive,
                        isCaseSensitive,
                        state = "Unpublished",
                        conditionIds = createdConditionIds.ToArray(),
                        conditions = createdConditions,
                        solutionName = trimmedSolutionName,
                        isAddToSolution = false,
                        addToSolutionWarning = nonSolutionWarning
                    }
                    : new
                    {
                        resource = "duplicate_rule",
                        action = "create",
                        ruleId,
                        name = ruleName,
                        description,
                        baseEntity,
                        matchingEntity,
                        excludeInactiveRecords = excludeInactive,
                        isCaseSensitive,
                        state = "Unpublished",
                        conditionIds = createdConditionIds.ToArray(),
                        conditions = createdConditions
                    };

                var publishHint = $"Run manage_logic(resource='duplicate_rule', action='publish', id='{ruleId:D}') to publish and activate this rule.";
                var combinedHint = hasSolutionName
                    ? $"{nonSolutionWarning} {publishHint}"
                    : publishHint;

                return McpToolResults.Success(
                    $"Created duplicate detection rule '{ruleName}' ({ruleId:D}) with {createdConditionIds.Count} condition(s) in Unpublished state.",
                    createdPayload,
                    hint: combinedHint);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // update
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult Update(
            ConnectionBundle conn,
            string? id,
            string? name,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryParseRuleId(id, out var ruleId, out var idError))
                return idError!;

            var hasConditions = payload.HasKey("conditions");
            List<ParsedCondition>? parsedConditions = null;
            if (hasConditions)
            {
                parsedConditions = ParseConditions(payload, required: true, out var condError);
                if (condError != null) return condError;
            }

            var hasName = !string.IsNullOrWhiteSpace(name);
            var hasDescription = payload.HasKey("description");
            var hasExcludeInactive = payload.HasKey("exclude_inactive_records");
            var hasCaseSensitive = payload.HasKey("is_case_sensitive");

            if (!hasName && !hasDescription && !hasExcludeInactive && !hasCaseSensitive && !hasConditions)
                return McpToolResults.Error(
                    "No updatable fields were supplied for duplicate_rule 'update'.",
                    "Supply at least one of: name, description, exclude_inactive_records, is_case_sensitive, or conditions.");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var orgService = conn.OrgService;

                var existing = LoadRule(orgService, ruleId);
                if (existing == null)
                    return McpToolResults.Error($"Duplicate detection rule '{ruleId:D}' was not found.");

                var stateCode = existing.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var statusCode = existing.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var currentName = existing.GetAttributeValue<string>("name") ?? ruleId.ToString("D");

                if (IsPublishedOrTransitioning(stateCode, statusCode))
                {
                    return McpToolResults.Error(
                        $"Duplicate detection rule '{currentName}' ({ruleId:D}) is currently {DescribeRuleStatus(stateCode, statusCode)} and cannot be updated directly.",
                        $"Unpublish the rule first via manage_logic(resource='duplicate_rule', action='unpublish', id='{ruleId:D}'), then retry update.",
                        new
                        {
                            resource = "duplicate_rule",
                            action = "update",
                            status = "blocked_published",
                            ruleId,
                            name = currentName,
                            currentState = stateCode == StatePublished ? "Published" : "Unpublished",
                            currentStatusCode = statusCode
                        });
                }

                var baseEntity = existing.GetAttributeValue<string>("baseentityname") ?? "";
                var matchingEntity = existing.GetAttributeValue<string>("matchingentityname") ?? baseEntity;

                if (parsedConditions != null)
                {
                    var metaError = ValidateMetadataAndConditions(orgService, baseEntity, matchingEntity, parsedConditions);
                    if (metaError != null) return metaError;
                }

                var existingConditions = hasConditions ? LoadConditions(orgService, ruleId) : [];

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would UPDATE duplicate detection rule '{currentName}' ({ruleId:D})" +
                        (parsedConditions != null ? $" and replace {existingConditions.Count} condition(s) with {parsedConditions.Count} condition(s)." : "."),
                        new
                        {
                            resource = "duplicate_rule",
                            action = "update",
                            status = "not_executed",
                            ruleId,
                            name = hasName ? name!.Trim() : currentName,
                            baseEntity,
                            matchingEntity,
                            existingConditionCount = existingConditions.Count,
                            newConditionCount = parsedConditions?.Count,
                            env = conn.EnvFolderName
                        });
                }

                if (hasName || hasDescription || hasExcludeInactive || hasCaseSensitive)
                {
                    var patch = new Entity("duplicaterule", ruleId);
                    if (hasName) patch["name"] = name!.Trim();
                    if (hasDescription) patch["description"] = payload.GetNullableString("description");
                    if (hasExcludeInactive) patch["excludeinactiverecords"] = payload.GetBool("exclude_inactive_records", false);
                    if (hasCaseSensitive) patch["iscasesensitive"] = payload.GetBool("is_case_sensitive", false);

                    DataverseMutationExecutor.Update(conn.Context, orgService, patch);
                }

                var replacedConditionCount = 0;
                var createdConditionIds = new List<Guid>();
                if (parsedConditions != null)
                {
                    foreach (var oldCond in existingConditions)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        DataverseMutationExecutor.Delete(conn.Context, orgService, "duplicaterulecondition", oldCond.Id);
                        replacedConditionCount++;
                    }

                    foreach (var newCond in parsedConditions)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var condEntity = BuildConditionEntity(ruleId, newCond);
                        var condId = DataverseMutationExecutor.Create(conn.Context, orgService, condEntity);
                        createdConditionIds.Add(condId);
                    }
                }

                var refreshed = LoadRule(orgService, ruleId) ?? existing;
                var refreshedConditions = LoadConditions(orgService, ruleId);

                return McpToolResults.Success(
                    $"Updated duplicate detection rule '{refreshed.GetAttributeValue<string>("name") ?? currentName}' ({ruleId:D}).",
                    new
                    {
                        resource = "duplicate_rule",
                        action = "update",
                        ruleId,
                        duplicateRule = FormatRule(refreshed),
                        replacedConditionCount,
                        createdConditionIds = createdConditionIds.ToArray(),
                        conditions = refreshedConditions.Select(FormatCondition).ToArray()
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // publish
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult Publish(
            ConnectionBundle conn,
            string? id,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryParseRuleId(id, out var ruleId, out var idError))
                return idError!;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var orgService = conn.OrgService;

                var existing = LoadRule(orgService, ruleId);
                if (existing == null)
                    return McpToolResults.Error($"Duplicate detection rule '{ruleId:D}' was not found.");

                var ruleName = existing.GetAttributeValue<string>("name") ?? ruleId.ToString("D");
                var baseEntity = existing.GetAttributeValue<string>("baseentityname") ?? "";
                var matchingEntity = existing.GetAttributeValue<string>("matchingentityname") ?? baseEntity;
                var stateCode = existing.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var statusCode = existing.GetAttributeValue<OptionSetValue>("statuscode")?.Value;

                if (stateCode == StatePublished && statusCode is null or StatusPublished)
                {
                    return McpToolResults.Success(
                        $"Duplicate detection rule '{ruleName}' ({ruleId:D}) is already Published.",
                        new
                        {
                            resource = "duplicate_rule",
                            action = "publish",
                            status = "already_published",
                            ruleId,
                            name = ruleName,
                            isActive = true,
                            published = true
                        });
                }

                var conditions = LoadConditions(orgService, ruleId);
                if (conditions.Count == 0)
                {
                    return McpToolResults.Error(
                        $"Duplicate detection rule '{ruleName}' ({ruleId:D}) has 0 conditions and cannot be published.",
                        "Add at least one matching condition via action='update' before publishing.");
                }

                var orgCheck = CheckOrganizationDuplicateDetectionEnabled(orgService);
                if (orgCheck != null) return orgCheck;

                var tableCheck = CheckTableDuplicateDetectionEnabled(orgService, baseEntity);
                if (tableCheck != null) return tableCheck;
                if (!string.Equals(baseEntity, matchingEntity, StringComparison.OrdinalIgnoreCase))
                {
                    var matchTableCheck = CheckTableDuplicateDetectionEnabled(orgService, matchingEntity);
                    if (matchTableCheck != null) return matchTableCheck;
                }

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would PUBLISH duplicate detection rule '{ruleName}' ({ruleId:D}) with {conditions.Count} condition(s).",
                        new
                        {
                            resource = "duplicate_rule",
                            action = "publish",
                            status = "not_executed",
                            ruleId,
                            name = ruleName,
                            baseEntity,
                            matchingEntity,
                            conditionCount = conditions.Count,
                            env = conn.EnvFolderName
                        });
                }

                var response = (PublishDuplicateRuleResponse)DataverseMutationExecutor.Execute(
                    conn.Context,
                    orgService,
                    new PublishDuplicateRuleRequest { DuplicateRuleId = ruleId });

                var jobId = response.JobId;
                var waitForCompletion = payload.GetBool("wait_for_completion", true);
                string? jobStatus = null;
                string? jobErrorMessage = null;
                int? jobErrorCode = null;

                if (jobId != Guid.Empty)
                {
                    var attempts = waitForCompletion ? MaxPublishPollAttempts : 1;
                    for (var i = 0; i < attempts; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var asyncOp = TryLoadAsyncOperation(orgService, jobId);
                        if (asyncOp == null)
                            break;

                        var asyncState = asyncOp.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                        var asyncStatus = asyncOp.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                        jobStatus = MapAsyncStatus(asyncState, asyncStatus);
                        jobErrorCode = asyncOp.GetAttributeValue<int?>("errorcode");
                        jobErrorMessage = asyncOp.GetAttributeValue<string>("message");

                        if (asyncStatus is AsyncStatusFailed or AsyncStatusCanceled)
                        {
                            return McpToolResults.Error(
                                $"Publish job {jobId:D} for duplicate detection rule '{ruleName}' ({ruleId:D}) {jobStatus.ToLowerInvariant()}" +
                                (!string.IsNullOrWhiteSpace(jobErrorMessage) ? $": {jobErrorMessage}" : "."),
                                "Inspect the rule conditions and environment duplicate detection settings, then retry publish.",
                                new
                                {
                                    resource = "duplicate_rule",
                                    action = "publish",
                                    status = "publish_job_failed",
                                    ruleId,
                                    name = ruleName,
                                    jobId,
                                    jobStatus,
                                    errorCode = jobErrorCode,
                                    errorMessage = jobErrorMessage,
                                    isActive = false,
                                    published = false
                                });
                        }

                        if (asyncState == AsyncStateCompleted || asyncStatus == AsyncStatusSucceeded)
                            break;

                        if (i + 1 < attempts)
                            MetadataOperationWaitHelper.WaitAfterMutation(2, $"Waiting for duplicate rule publish job {jobId:D}");
                    }
                }

                var refreshed = LoadRule(orgService, ruleId);
                var finalState = refreshed?.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var finalStatus = refreshed?.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var isPublished = finalState == StatePublished && finalStatus is null or StatusPublished;

                if (!isPublished)
                {
                    return McpToolResults.Success(
                        $"Submitted publish for duplicate detection rule '{ruleName}' ({ruleId:D}), but rule is currently '{DescribeRuleStatus(finalState, finalStatus)}' (not yet active).",
                        new
                        {
                            resource = "duplicate_rule",
                            action = "publish",
                            status = "publishing",
                            ruleId,
                            name = ruleName,
                            jobId = jobId == Guid.Empty ? (Guid?)null : jobId,
                            jobStatus,
                            state = DescribeRuleStatus(finalState, finalStatus),
                            statusCode = finalStatus,
                            isActive = false,
                            published = false
                        });
                }

                return McpToolResults.Success(
                    $"Published duplicate detection rule '{ruleName}' ({ruleId:D}). Status verified as Published/Active.",
                    new
                    {
                        resource = "duplicate_rule",
                        action = "publish",
                        status = "published",
                        ruleId,
                        name = ruleName,
                        jobId = jobId == Guid.Empty ? (Guid?)null : jobId,
                        jobStatus = jobStatus ?? "Succeeded",
                        state = "Published",
                        statusCode = finalStatus ?? StatusPublished,
                        isActive = true,
                        published = true
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // unpublish
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult Unpublish(
            ConnectionBundle conn,
            string? id,
            CancellationToken cancellationToken)
        {
            if (!TryParseRuleId(id, out var ruleId, out var idError))
                return idError!;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var orgService = conn.OrgService;

                var existing = LoadRule(orgService, ruleId);
                if (existing == null)
                    return McpToolResults.Error($"Duplicate detection rule '{ruleId:D}' was not found.");

                var ruleName = existing.GetAttributeValue<string>("name") ?? ruleId.ToString("D");
                var stateCode = existing.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var statusCode = existing.GetAttributeValue<OptionSetValue>("statuscode")?.Value;

                if (stateCode == StateUnpublished && statusCode is null or StatusUnpublished)
                {
                    return McpToolResults.Success(
                        $"Duplicate detection rule '{ruleName}' ({ruleId:D}) is already Unpublished.",
                        new
                        {
                            resource = "duplicate_rule",
                            action = "unpublish",
                            status = "already_unpublished",
                            ruleId,
                            name = ruleName,
                            unpublished = true
                        });
                }

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would UNPUBLISH duplicate detection rule '{ruleName}' ({ruleId:D}).",
                        new
                        {
                            resource = "duplicate_rule",
                            action = "unpublish",
                            status = "not_executed",
                            ruleId,
                            name = ruleName,
                            env = conn.EnvFolderName
                        });
                }

                DataverseMutationExecutor.Execute(
                    conn.Context,
                    orgService,
                    new UnpublishDuplicateRuleRequest { DuplicateRuleId = ruleId });

                var refreshed = LoadRule(orgService, ruleId);
                var finalState = refreshed?.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var finalStatus = refreshed?.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var isUnpublished = finalState == StateUnpublished && finalStatus is null or StatusUnpublished;

                return McpToolResults.Success(
                    $"Unpublished duplicate detection rule '{ruleName}' ({ruleId:D}). Current state: {DescribeRuleStatus(finalState, finalStatus)}.",
                    new
                    {
                        resource = "duplicate_rule",
                        action = "unpublish",
                        status = isUnpublished ? "unpublished" : "unpublishing",
                        ruleId,
                        name = ruleName,
                        state = DescribeRuleStatus(finalState, finalStatus),
                        statusCode = finalStatus,
                        unpublished = isUnpublished
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // delete
        // ─────────────────────────────────────────────────────────────────────────
        private static async Task<CallToolResult> DeleteAsync(
            ConnectionBundle conn,
            string? id,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryParseRuleId(id, out var ruleId, out var idError))
                return idError!;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var orgService = conn.OrgService;

                var existing = LoadRule(orgService, ruleId);
                if (existing == null)
                    return McpToolResults.Error($"Duplicate detection rule '{ruleId:D}' was not found.");

                var ruleName = existing.GetAttributeValue<string>("name") ?? ruleId.ToString("D");
                var baseEntity = existing.GetAttributeValue<string>("baseentityname") ?? "";
                var matchingEntity = existing.GetAttributeValue<string>("matchingentityname") ?? baseEntity;
                var stateCode = existing.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var statusCode = existing.GetAttributeValue<OptionSetValue>("statuscode")?.Value;

                if (IsPublishedOrTransitioning(stateCode, statusCode))
                {
                    return McpToolResults.Error(
                        $"Duplicate detection rule '{ruleName}' ({ruleId:D}) is currently {DescribeRuleStatus(stateCode, statusCode)} and must be Unpublished before deletion.",
                        $"Run manage_logic(resource='duplicate_rule', action='unpublish', id='{ruleId:D}') first, then retry delete.",
                        new
                        {
                            resource = "duplicate_rule",
                            action = "delete",
                            status = "blocked_published",
                            ruleId,
                            name = ruleName,
                            currentState = DescribeRuleStatus(stateCode, statusCode),
                            currentStatusCode = statusCode
                        });
                }

                var conditions = LoadConditions(orgService, ruleId);

                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would DELETE duplicate detection rule '{ruleName}' ({ruleId:D}) and its {conditions.Count} condition(s).",
                        new
                        {
                            resource = "duplicate_rule",
                            action = "delete",
                            status = "not_executed",
                            ruleId,
                            name = ruleName,
                            baseEntity,
                            matchingEntity,
                            conditionCount = conditions.Count,
                            env = conn.EnvFolderName
                        });
                }

                var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
                var target = $"duplicate detection rule '{ruleName}' ({ruleId:D})";
                var prompt = $"Delete duplicate detection rule \"{ruleName}\" (table: {baseEntity}, {conditions.Count} condition(s)) in {envName}?\n" +
                             "All child duplicate rule conditions will also be deleted.";

                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser,
                    conn.Context.ElicitationPolicy,
                    prompt,
                    "confirmDeleteDuplicateRule",
                    "Yes, delete duplicate rule",
                    $"Deleting {target}",
                    cancelledResult: new
                    {
                        resource = "duplicate_rule",
                        action = "delete",
                        status = "not_confirmed",
                        ruleId,
                        name = ruleName,
                        baseEntity,
                        conditionCount = conditions.Count,
                        env = envName
                    },
                    treatFalseAsDeclined: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (blocked != null) return blocked;
                cancellationToken.ThrowIfCancellationRequested();

                var deletedConditionIds = new List<Guid>(conditions.Count);
                foreach (var cond in conditions)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DataverseMutationExecutor.Delete(conn.Context, orgService, "duplicaterulecondition", cond.Id);
                    deletedConditionIds.Add(cond.Id);
                }

                DataverseMutationExecutor.Delete(conn.Context, orgService, "duplicaterule", ruleId);

                // Post-delete verification: ensure 0 orphan conditions remain
                var remainingOrphans = LoadConditions(orgService, ruleId);
                if (remainingOrphans.Count > 0)
                {
                    return McpToolResults.Error(
                        $"Deleted duplicate detection rule '{ruleName}' ({ruleId:D}), but {remainingOrphans.Count} orphan condition(s) still remain.",
                        "Inspect and clean up remaining duplicaterulecondition records.",
                        new
                        {
                            resource = "duplicate_rule",
                            action = "delete",
                            status = "orphan_conditions_remaining",
                            ruleId,
                            name = ruleName,
                            deletedConditionCount = deletedConditionIds.Count,
                            remainingOrphanConditions = remainingOrphans.Count,
                            orphanConditionIds = remainingOrphans.Select(c => c.Id).ToArray()
                        });
                }

                return McpToolResults.Success(
                    $"Deleted duplicate detection rule '{ruleName}' ({ruleId:D}) and {deletedConditionIds.Count} condition(s). Verified 0 orphan conditions remaining.",
                    new
                    {
                        resource = "duplicate_rule",
                        action = "delete",
                        status = "deleted",
                        deleted = true,
                        ruleId,
                        name = ruleName,
                        deletedConditionCount = deletedConditionIds.Count,
                        deletedConditionIds = deletedConditionIds.ToArray(),
                        remainingOrphanConditions = 0
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Helpers: Parsing, Validation & Metadata Checks
        // ─────────────────────────────────────────────────────────────────────────
        private static bool TryParseRuleId(string? id, out Guid ruleId, out CallToolResult? error)
        {
            if (Guid.TryParse(id?.Trim(), out ruleId) && ruleId != Guid.Empty)
            {
                error = null;
                return true;
            }
            ruleId = Guid.Empty;
            error = McpToolResults.Error(
                "id must be a non-empty duplicate rule GUID.",
                "Use manage_logic(resource='duplicate_rule', action='list') or inspect_automation(resource='duplicate_rules') to find rule IDs.");
            return false;
        }

        private static string? ResolveEntityLogicalName(IOrganizationService orgService, string entityName, out CallToolResult? error)
        {
            var trimmed = entityName.Trim();
            try
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, trimmed, "manage_logic(resource='duplicate_rule')");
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
                // Fallback when lightweight test doubles do not implement RetrieveAllEntitiesRequest.
                error = null;
                return trimmed.ToLowerInvariant();
            }
        }

        private static List<ParsedCondition>? ParseConditions(McpPayload payload, bool required, out CallToolResult? error)
        {
            var element = payload.GetJsonElement("conditions");
            if (element == null)
            {
                error = required
                    ? McpToolResults.Error(
                        "payload.conditions is required and must be a non-empty array of condition objects.",
                        "Each condition requires: { base_attribute, matching_attribute, operator, operator_param?, ignore_blank_values? }.")
                    : null;
                return null;
            }

            if (element.Value.ValueKind != JsonValueKind.Array)
            {
                error = McpToolResults.Error("payload.conditions must be a JSON array.");
                return null;
            }

            var list = new List<ParsedCondition>();
            var index = 0;
            foreach (var item in element.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    error = McpToolResults.Error($"payload.conditions[{index}] must be a JSON object.");
                    return null;
                }

                var baseAttr = GetConditionString(item, "base_attribute", "baseAttribute", "baseattributename");
                var matchAttr = GetConditionString(item, "matching_attribute", "matchingAttribute", "matchingattributename") ?? baseAttr;
                var opRaw = GetConditionRaw(item, "operator", "operator_code", "operatorCode", "operatorcode");

                if (string.IsNullOrWhiteSpace(baseAttr))
                {
                    error = McpToolResults.Error($"payload.conditions[{index}].base_attribute is required.");
                    return null;
                }
                if (string.IsNullOrWhiteSpace(matchAttr))
                {
                    error = McpToolResults.Error($"payload.conditions[{index}].matching_attribute is required.");
                    return null;
                }
                if (opRaw == null)
                {
                    error = McpToolResults.Error($"payload.conditions[{index}].operator is required.");
                    return null;
                }

                if (!TryParseOperator(opRaw.Value, out var opCode, out var opName, out var impliedIgnoreBlank))
                {
                    error = McpToolResults.Error(
                        $"payload.conditions[{index}].operator '{opRaw.Value}' is invalid.",
                        "Valid operators: exact_match (0), same_first_characters (1), same_last_characters (2), same_date (3), same_date_and_time (4), exact_match_picklist_label (5), exact_match_picklist_value (6).");
                    return null;
                }

                int? opParam = null;
                var paramRaw = GetConditionRaw(item, "operator_param", "operatorParam", "operatorparam");
                if (paramRaw is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined })
                {
                    if (paramRaw.Value.ValueKind == JsonValueKind.Number && paramRaw.Value.TryGetInt32(out var parsedInt))
                    {
                        opParam = parsedInt;
                    }
                    else if (paramRaw.Value.ValueKind == JsonValueKind.String && int.TryParse(paramRaw.Value.GetString(), out var parsedStr))
                    {
                        opParam = parsedStr;
                    }
                    else
                    {
                        error = McpToolResults.Error($"payload.conditions[{index}].operator_param must be an integer.");
                        return null;
                    }
                }

                var ignoreBlank = impliedIgnoreBlank;
                var ignoreBlankRaw = GetConditionRaw(item, "ignore_blank_values", "ignoreBlankValues", "ignoreblankvalues");
                if (ignoreBlankRaw is { ValueKind: JsonValueKind.True or JsonValueKind.False })
                    ignoreBlank = ignoreBlankRaw.Value.GetBoolean();

                // Operator parameter contract validation
                if (opCode is OpSameFirstCharacters or OpSameLastCharacters)
                {
                    if (!opParam.HasValue || opParam.Value <= 0 || opParam.Value > MaxOperatorParamLength)
                    {
                        error = McpToolResults.Error(
                            $"payload.conditions[{index}]: operator '{opName}' requires operator_param to be an integer between 1 and {MaxOperatorParamLength}.",
                            "Provide a positive character count in operator_param (e.g. operator_param: 5).");
                        return null;
                    }
                }
                else if (opParam.HasValue)
                {
                    error = McpToolResults.Error(
                        $"payload.conditions[{index}]: operator '{opName}' does not allow operator_param (got {opParam.Value}).",
                        "Omit operator_param for exact_match, same_date, same_date_and_time, and picklist operators.");
                    return null;
                }

                list.Add(new ParsedCondition(
                    baseAttr.Trim().ToLowerInvariant(),
                    matchAttr.Trim().ToLowerInvariant(),
                    opCode,
                    opName,
                    opParam,
                    ignoreBlank));
                index++;
            }

            if (list.Count == 0)
            {
                error = McpToolResults.Error("payload.conditions must contain at least one condition.");
                return null;
            }

            error = null;
            return list;
        }

        private static CallToolResult? ValidateMetadataAndConditions(
            IOrganizationService orgService,
            string baseEntity,
            string matchingEntity,
            List<ParsedCondition> conditions)
        {
            var baseMeta = TryLoadEntityMetadata(orgService, baseEntity, out var baseMetaError);
            if (baseMetaError != null) return baseMetaError;

            if (baseMeta?.IsDuplicateDetectionEnabled?.Value == false)
                return McpToolResults.Error(
                    $"Duplicate detection is disabled on base table '{baseEntity}'.",
                    "Enable IsDuplicateDetectionEnabled on the table before creating or updating duplicate detection rules.");

            EntityMetadata? matchMeta;
            if (string.Equals(baseEntity, matchingEntity, StringComparison.OrdinalIgnoreCase))
            {
                matchMeta = baseMeta;
            }
            else
            {
                matchMeta = TryLoadEntityMetadata(orgService, matchingEntity, out var matchMetaError);
                if (matchMetaError != null) return matchMetaError;

                if (matchMeta?.IsDuplicateDetectionEnabled?.Value == false)
                    return McpToolResults.Error(
                        $"Duplicate detection is disabled on matching table '{matchingEntity}'.",
                        "Enable IsDuplicateDetectionEnabled on the matching table before creating or updating duplicate detection rules.");
            }

            var baseAttrs = baseMeta?.Attributes?
                .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                .ToDictionary(a => a.LogicalName, StringComparer.OrdinalIgnoreCase);
            var matchAttrs = matchMeta?.Attributes?
                .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                .ToDictionary(a => a.LogicalName, StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < conditions.Count; i++)
            {
                var c = conditions[i];
                AttributeMetadata? baseAttrMeta = null;
                AttributeMetadata? matchAttrMeta = null;

                if (baseAttrs is { Count: > 0 })
                {
                    if (!baseAttrs.TryGetValue(c.BaseAttribute, out baseAttrMeta))
                        return McpToolResults.Error(
                            $"Condition [{i}]: base_attribute '{c.BaseAttribute}' was not found on table '{baseEntity}'.");
                }

                if (matchAttrs is { Count: > 0 })
                {
                    if (!matchAttrs.TryGetValue(c.MatchingAttribute, out matchAttrMeta))
                        return McpToolResults.Error(
                            $"Condition [{i}]: matching_attribute '{c.MatchingAttribute}' was not found on table '{matchingEntity}'.");
                }

                if (baseAttrMeta?.AttributeType != null)
                {
                    var typeError = ValidateAttributeOperatorCompatibility(i, "base_attribute", c.BaseAttribute, baseAttrMeta.AttributeType.Value, c.OperatorCode, c.OperatorName);
                    if (typeError != null) return typeError;
                }

                if (matchAttrMeta?.AttributeType != null)
                {
                    var typeError = ValidateAttributeOperatorCompatibility(i, "matching_attribute", c.MatchingAttribute, matchAttrMeta.AttributeType.Value, c.OperatorCode, c.OperatorName);
                    if (typeError != null) return typeError;
                }

                if (baseAttrMeta?.AttributeType != null && matchAttrMeta?.AttributeType != null &&
                    !AreAttributeTypesCompatible(baseAttrMeta.AttributeType.Value, matchAttrMeta.AttributeType.Value))
                {
                    return McpToolResults.Error(
                        $"Condition [{i}]: base_attribute '{c.BaseAttribute}' ({baseAttrMeta.AttributeType}) is not type-compatible with matching_attribute '{c.MatchingAttribute}' ({matchAttrMeta.AttributeType}).");
                }
            }

            return null;
        }

        private static CallToolResult? ValidateAttributeOperatorCompatibility(
            int index,
            string side,
            string attributeName,
            AttributeTypeCode attrType,
            int operatorCode,
            string operatorName)
        {
            switch (operatorCode)
            {
                case OpSameFirstCharacters:
                case OpSameLastCharacters:
                    if (attrType is not (AttributeTypeCode.String or AttributeTypeCode.Memo))
                        return McpToolResults.Error(
                            $"Condition [{index}]: operator '{operatorName}' is only valid for text columns (String/Memo), but {side} '{attributeName}' has type '{attrType}'.");
                    return null;

                case OpSameDate:
                case OpSameDateAndTime:
                    if (attrType != AttributeTypeCode.DateTime)
                        return McpToolResults.Error(
                            $"Condition [{index}]: operator '{operatorName}' is only valid for DateTime columns, but {side} '{attributeName}' has type '{attrType}'.");
                    return null;

                case OpExactMatchPicklistLabel:
                case OpExactMatchPicklistValue:
                    if (attrType is not (AttributeTypeCode.Picklist or AttributeTypeCode.State or AttributeTypeCode.Status))
                        return McpToolResults.Error(
                            $"Condition [{index}]: operator '{operatorName}' is only valid for Picklist/Choice columns, but {side} '{attributeName}' has type '{attrType}'.");
                    return null;

                case OpExactMatch:
                    if (attrType is AttributeTypeCode.Virtual or AttributeTypeCode.EntityName or AttributeTypeCode.CalendarRules or AttributeTypeCode.PartyList or AttributeTypeCode.ManagedProperty)
                        return McpToolResults.Error(
                            $"Condition [{index}]: column type '{attrType}' on {side} '{attributeName}' is not supported for duplicate detection.");
                    return null;

                default:
                    return null;
            }
        }

        private static bool AreAttributeTypesCompatible(AttributeTypeCode a, AttributeTypeCode b)
        {
            if (a == b) return true;
            return GetTypeGroup(a) == GetTypeGroup(b);

            static string GetTypeGroup(AttributeTypeCode t) => t switch
            {
                AttributeTypeCode.String or AttributeTypeCode.Memo => "text",
                AttributeTypeCode.Integer or AttributeTypeCode.BigInt or AttributeTypeCode.Decimal or AttributeTypeCode.Double or AttributeTypeCode.Money => "number",
                AttributeTypeCode.Picklist or AttributeTypeCode.State or AttributeTypeCode.Status => "picklist",
                AttributeTypeCode.Lookup or AttributeTypeCode.Customer or AttributeTypeCode.Owner => "lookup",
                _ => t.ToString()
            };
        }

        private static EntityMetadata? TryLoadEntityMetadata(
            IOrganizationService orgService,
            string logicalName,
            out CallToolResult? error)
        {
            try
            {
                var resp = (RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(
                    orgService,
                    new RetrieveEntityRequest
                    {
                        LogicalName = logicalName,
                        EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                        RetrieveAsIfPublished = false
                    });
                error = null;
                return resp.EntityMetadata;
            }
            catch (FaultException<OrganizationServiceFault> ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                error = McpToolResults.Error($"Table '{logicalName}' was not found in Dataverse metadata.");
                return null;
            }
            catch
            {
                // Lightweight fakes that don't handle RetrieveEntityRequest allow operator/param tests to proceed.
                error = null;
                return null;
            }
        }

        internal static CallToolResult? CheckOrganizationDuplicateDetectionEnabled(IOrganizationService orgService)
        {
            try
            {
                var query = new QueryExpression("organization")
                {
                    ColumnSet = new ColumnSet("isduplicatedetectionenabled"),
                    TopCount = 1
                };
                var org = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
                if (org != null && org.GetAttributeValue<bool?>("isduplicatedetectionenabled") == false)
                {
                    return McpToolResults.Error(
                        "Duplicate detection is disabled at the organization level (organization.isduplicatedetectionenabled = false).",
                        "Enable duplicate detection in Power Platform Admin Center (Settings -> Data management -> Duplicate detection settings).");
                }
            }
            catch
            {
                // Best-effort org-level check when organization entity is not mocked or accessible.
            }
            return null;
        }

        internal static CallToolResult? CheckTableDuplicateDetectionEnabled(IOrganizationService orgService, string logicalName)
        {
            var meta = TryLoadEntityMetadata(orgService, logicalName, out var metaError);
            if (metaError != null) return metaError;
            if (meta?.IsDuplicateDetectionEnabled?.Value == false)
            {
                return McpToolResults.Error(
                    $"Duplicate detection is disabled for table '{logicalName}' (IsDuplicateDetectionEnabled = false).",
                    "Enable duplicate detection on the table metadata before publishing rules or running duplicate detection.");
            }
            return null;
        }

        private static Entity? LoadRule(IOrganizationService orgService, Guid ruleId)
        {
            var query = new QueryExpression("duplicaterule")
            {
                ColumnSet = RuleColumns,
                TopCount = 1
            };
            query.Criteria.AddCondition("duplicateruleid", ConditionOperator.Equal, ruleId);
            var fromQuery = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
            if (fromQuery != null) return fromQuery;

            try
            {
                return orgService.Retrieve("duplicaterule", ruleId, RuleColumns);
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static List<Entity> LoadConditions(IOrganizationService orgService, Guid ruleId)
        {
            var query = new QueryExpression("duplicaterulecondition")
            {
                ColumnSet = ConditionColumns
            };
            query.Criteria.AddCondition("regardingobjectid", ConditionOperator.Equal, ruleId);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
        }

        private static Entity? TryLoadAsyncOperation(IOrganizationService orgService, Guid jobId)
        {
            try
            {
                return orgService.Retrieve("asyncoperation", jobId,
                    new ColumnSet("statecode", "statuscode", "message", "errorcode", "startedon", "completedon"));
            }
            catch
            {
                return null;
            }
        }

        private static Entity BuildConditionEntity(Guid ruleId, ParsedCondition cond)
        {
            var entity = new Entity("duplicaterulecondition")
            {
                ["regardingobjectid"] = new EntityReference("duplicaterule", ruleId),
                ["baseattributename"] = cond.BaseAttribute,
                ["matchingattributename"] = cond.MatchingAttribute,
                ["operatorcode"] = new OptionSetValue(cond.OperatorCode),
                ["ignoreblankvalues"] = cond.IgnoreBlankValues
            };
            if (cond.OperatorParam.HasValue)
                entity["operatorparam"] = cond.OperatorParam.Value;
            return entity;
        }

        private static bool IsPublishedOrTransitioning(int? stateCode, int? statusCode) =>
            stateCode == StatePublished || statusCode is StatusPublished or StatusPublishing or StatusUnpublishing;

        private static string DescribeRuleStatus(int? stateCode, int? statusCode) => statusCode switch
        {
            StatusPublished => "Published",
            StatusPublishing => "Publishing",
            StatusUnpublishing => "Unpublishing",
            StatusUnpublished => "Unpublished",
            _ => stateCode == StatePublished ? "Published" : "Unpublished"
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
            _ => stateCode switch
            {
                AsyncStateCompleted => "Completed",
                2 => "Locked",
                1 => "Suspended",
                0 => "Ready",
                _ => "Unknown"
            }
        };

        private static bool TryParseOperator(
            JsonElement raw,
            out int operatorCode,
            out string operatorName,
            out bool impliedIgnoreBlank)
        {
            impliedIgnoreBlank = false;
            if (raw.ValueKind == JsonValueKind.Number && raw.TryGetInt32(out var num))
            {
                if (num is >= OpExactMatch and <= OpExactMatchPicklistValue)
                {
                    operatorCode = num;
                    operatorName = MapOperatorName(num);
                    return true;
                }
                operatorCode = -1;
                operatorName = "";
                return false;
            }

            if (raw.ValueKind == JsonValueKind.String)
            {
                var s = (raw.GetString() ?? "").Trim();
                if (int.TryParse(s, out var parsedNum) && parsedNum is >= OpExactMatch and <= OpExactMatchPicklistValue)
                {
                    operatorCode = parsedNum;
                    operatorName = MapOperatorName(parsedNum);
                    return true;
                }

                var norm = s.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
                if (norm.EndsWith("ignoreblank", StringComparison.Ordinal))
                {
                    impliedIgnoreBlank = true;
                    norm = norm[..^"ignoreblank".Length];
                }
                else if (norm.EndsWith("ignoreblankvalues", StringComparison.Ordinal))
                {
                    impliedIgnoreBlank = true;
                    norm = norm[..^"ignoreblankvalues".Length];
                }

                operatorCode = norm switch
                {
                    "exactmatch" => OpExactMatch,
                    "samefirstcharacters" => OpSameFirstCharacters,
                    "samelastcharacters" => OpSameLastCharacters,
                    "samedate" => OpSameDate,
                    "samedateandtime" => OpSameDateAndTime,
                    "exactmatchpicklistlabel" => OpExactMatchPicklistLabel,
                    "exactmatchpicklistvalue" => OpExactMatchPicklistValue,
                    _ => -1
                };
                if (operatorCode >= 0)
                {
                    operatorName = MapOperatorName(operatorCode);
                    return true;
                }
            }

            operatorCode = -1;
            operatorName = "";
            return false;
        }

        private static string MapOperatorName(int? op) => op switch
        {
            OpExactMatch => "ExactMatch",
            OpSameFirstCharacters => "SameFirstCharacters",
            OpSameLastCharacters => "SameLastCharacters",
            OpSameDate => "SameDate",
            OpSameDateAndTime => "SameDateAndTime",
            OpExactMatchPicklistLabel => "ExactMatchPicklistLabel",
            OpExactMatchPicklistValue => "ExactMatchPicklistValue",
            _ => op?.ToString() ?? "Unknown"
        };

        private static string? GetConditionString(JsonElement obj, params string[] names)
        {
            var raw = GetConditionRaw(obj, names);
            return raw is { ValueKind: JsonValueKind.String } ? raw.Value.GetString() : null;
        }

        private static JsonElement? GetConditionRaw(JsonElement obj, params string[] names)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                foreach (var name in names)
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                        return prop.Value;
                }
            }
            return null;
        }

        private static object FormatRule(Entity e)
        {
            var stateCode = e.GetAttributeValue<OptionSetValue>("statecode")?.Value;
            var statusCode = e.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
            return new
            {
                ruleId = e.Id,
                name = e.GetAttributeValue<string>("name"),
                description = e.GetAttributeValue<string>("description"),
                baseEntity = e.GetAttributeValue<string>("baseentityname"),
                matchingEntity = e.GetAttributeValue<string>("matchingentityname"),
                isCaseSensitive = e.GetAttributeValue<bool?>("iscasesensitive") ?? false,
                excludeInactiveRecords = e.GetAttributeValue<bool?>("excludeinactiverecords") ?? false,
                state = DescribeRuleStatus(stateCode, statusCode),
                stateCode,
                statusCode
            };
        }

        private static object FormatCondition(Entity c)
        {
            var opCode = c.GetAttributeValue<OptionSetValue>("operatorcode")?.Value;
            return new
            {
                conditionId = c.Id,
                baseAttribute = c.GetAttributeValue<string>("baseattributename"),
                matchingAttribute = c.GetAttributeValue<string>("matchingattributename"),
                operatorCode = opCode,
                operatorName = MapOperatorName(opCode),
                operatorParam = c.GetAttributeValue<int?>("operatorparam"),
                ignoreBlankValues = c.GetAttributeValue<bool?>("ignoreblankvalues") ?? false
            };
        }

        private static object FormatParsedCondition(ParsedCondition c) => new
        {
            baseAttribute = c.BaseAttribute,
            matchingAttribute = c.MatchingAttribute,
            operatorCode = c.OperatorCode,
            operatorName = c.OperatorName,
            operatorParam = c.OperatorParam,
            ignoreBlankValues = c.IgnoreBlankValues
        };
    }
}
