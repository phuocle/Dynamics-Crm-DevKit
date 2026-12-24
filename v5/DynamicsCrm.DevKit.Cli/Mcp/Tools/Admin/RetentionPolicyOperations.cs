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
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    /// <summary>
    /// Long-Term Data Retention policy management (<c>manage_admin / retention_policy</c>, DEVKIT-RETENTION-001 / L581.1).
    /// Operates strictly on Dataverse <c>retentionconfig</c> (Archival, Type=0) and <c>retentionoperation</c> / <c>asyncoperation</c>.
    /// Separated from Recycle Bin and BulkDelete (<c>DEVKIT-DELETE-001</c>).
    /// </summary>
    internal static class RetentionPolicyOperations
    {
        internal const string RetentionConfigEntity = "retentionconfig";
        internal const string RetentionOperationEntity = "retentionoperation";
        internal const string AsyncOperationEntity = "asyncoperation";

        internal const int TypeArchival = 0;
        internal const int TypeDeletion = 1;

        internal const int StateActive = 0;
        internal const int StateInactive = 1;

        internal const int StatusActive = 10;
        internal const int StatusScheduled = 20;
        internal const int StatusInactive = 30;

        internal static readonly string[] AllowedKeys =
        [
            "name",
            "criteria",
            "start_time",
            "timezone",
            "recurrence",
            "type",
            "state",
            "preview",
            "max_records",
            "include_operations"
        ];

        private static readonly HashSet<string> KnownFrequencies = new(StringComparer.OrdinalIgnoreCase)
        {
            "once", "daily", "weekly", "monthly", "yearly"
        };

        private static readonly ColumnSet PolicyColumns = new(
            "retentionconfigid",
            "name",
            "entitylogicalname",
            "criteria",
            "starttime",
            "recurrence",
            "type",
            "statecode",
            "statuscode",
            "createdon",
            "modifiedon");

        private static readonly ColumnSet OperationColumns = new(
            "retentionoperationid",
            "name",
            "entitylogicalname",
            "retentionconfigid",
            "statecode",
            "statuscode",
            "starttime",
            "endtime",
            "rootentityretentioncount",
            "asyncoperationid",
            "createdon",
            "modifiedon");

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, entityName, payload, cancellationToken),
                    "detail" => HandleDetail(conn.OrgService, target, payload, cancellationToken),
                    "validate" => HandleValidate(conn.OrgService, target, entityName, payload, cancellationToken),
                    "create" => await HandleCreateAsync(conn, entityName, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "update" => await HandleUpdateAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "suspend" => await HandleSuspendAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "resume" => await HandleResumeAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "delete" => await HandleDeleteAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "status" => HandleStatus(conn.OrgService, target, payload, cancellationToken),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='retention_policy').",
                        "Valid actions: 'list' (default), 'detail', 'validate', 'create', 'update', 'suspend', 'resume', 'delete', 'status'.")
                };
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

        private static CallToolResult HandleList(
            IOrganizationService orgService,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var tableFilter = NormalizeTableName(entityName);
            var nameFilter = payload.GetNullableString("name")?.Trim();
            var rawState = payload.GetNullableString("state")?.Trim().ToLowerInvariant();

            int? stateFilter = null;
            if (!string.IsNullOrEmpty(rawState) && rawState != "all")
            {
                stateFilter = rawState switch
                {
                    "0" or "active" => StateActive,
                    "1" or "inactive" or "suspended" => StateInactive,
                    _ => -1
                };
                if (stateFilter == -1)
                    return McpToolResults.Error(
                        $"Invalid payload.state '{rawState}'.",
                        "Valid values: 'active' (0), 'suspended'/'inactive' (1), or 'all'.");
            }

            int? typeFilter = null;
            var rawType = payload.GetNullableString("type")?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(rawType))
            {
                if (!TryParsePolicyType(rawType, out var parsedType))
                    return McpToolResults.Error(
                        $"Invalid payload.type '{rawType}'.",
                        "Valid values: 'archival' (0) or 'deletion' (1).");
                typeFilter = parsedType;
            }

            var query = new QueryExpression(RetentionConfigEntity)
            {
                ColumnSet = PolicyColumns,
                PageInfo = new PagingInfo { PageNumber = 1, Count = Math.Min(maxRecords, 500) }
            };
            query.AddOrder("name", OrderType.Ascending);

            if (!string.IsNullOrEmpty(tableFilter))
                query.Criteria.AddCondition("entitylogicalname", ConditionOperator.Equal, tableFilter);
            if (!string.IsNullOrEmpty(nameFilter))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{nameFilter}%");
            if (stateFilter.HasValue)
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, stateFilter.Value);
            if (typeFilter.HasValue)
                query.Criteria.AddCondition("type", ConditionOperator.Equal, typeFilter.Value);

            var all = new List<Entity>();
            var hasMore = false;
            while (all.Count < maxRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                    all.AddRange(page.Entities);
                hasMore = page?.MoreRecords == true;
                if (!hasMore || page?.Entities == null || page.Entities.Count == 0)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            var items = all.Take(maxRecords).Select(FormatPolicy).ToArray();
            var moreAvailable = hasMore || all.Count > maxRecords;
            return McpToolResults.Success(
                $"Found {items.Length} retention polic{(items.Length == 1 ? "y" : "ies")}{(moreAvailable ? " (more available)" : "")}.",
                new
                {
                    action = "list",
                    scope = "long_term_retention",
                    entityName = tableFilter,
                    totalCount = items.Length,
                    hasMore = moreAvailable,
                    policies = items
                });
        }

        private static CallToolResult HandleDetail(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("target (retention policy GUID or name) is required for detail.");

            var policy = ResolvePolicy(orgService, target.Trim());
            if (policy == null)
                return McpToolResults.Error($"Retention policy '{target.Trim()}' was not found.");

            var includeOperations = payload.GetBool("include_operations", true);
            var maxOperations = Math.Clamp(payload.GetInt("max_records", 20), 1, 100);
            object[]? operations = null;
            if (includeOperations)
                operations = ReadPolicyOperations(orgService, policy.Id, maxOperations, cancellationToken);

            var tableName = policy.GetAttributeValue<string>("entitylogicalname");
            string[] cascadeRelationships = [];
            bool? isRetentionEnabled = null;
            if (!string.IsNullOrWhiteSpace(tableName))
            {
                var meta = TryRetrieveTableMetadata(orgService, tableName);
                if (meta != null)
                {
                    isRetentionEnabled = meta.IsRetentionEnabled;
                    cascadeRelationships = GetCascadeRelationships(meta);
                }
            }

            var policyName = policy.GetAttributeValue<string>("name") ?? policy.Id.ToString("D");
            return McpToolResults.Success(
                $"Read retention policy '{policyName}' ({policy.Id:D}).",
                new
                {
                    action = "detail",
                    scope = "long_term_retention",
                    policy = FormatPolicy(policy),
                    tableRetentionEnabled = isRetentionEnabled,
                    cascadeRelationships,
                    recentOperations = operations
                });
        }

        private static CallToolResult HandleValidate(
            IOrganizationService orgService,
            string? target,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var resolvedTable = NormalizeTableName(entityName);
            Guid? excludePolicyId = null;

            if (!string.IsNullOrWhiteSpace(target))
            {
                var existing = ResolvePolicy(orgService, target.Trim());
                if (existing != null)
                {
                    excludePolicyId = existing.Id;
                    if (string.IsNullOrWhiteSpace(resolvedTable))
                        resolvedTable = NormalizeTableName(existing.GetAttributeValue<string>("entitylogicalname"));
                }
            }

            if (string.IsNullOrWhiteSpace(resolvedTable))
                return McpToolResults.Error(
                    "entity_name is required for retention_policy validate.",
                    "Pass the exact lowercase Dataverse table logical name in entity_name.");

            var validation = ValidatePolicyInput(
                orgService,
                resolvedTable,
                payload,
                requireAllFields: true,
                excludePolicyId: excludePolicyId,
                cancellationToken: cancellationToken);

            if (validation.ErrorResult != null)
                return validation.ErrorResult;

            var candidate = BuildRetentionConfigEntity(
                validation.Name!,
                resolvedTable,
                validation.Criteria!,
                validation.StartTimeUtc!.Value,
                validation.Recurrence!,
                validation.PolicyType);

            bool serverValidated = false;
            string? serverValidationMessage = null;
            string serverValidationStatus = "skipped";
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var req = new OrganizationRequest("ValidateRetentionConfig")
                {
                    ["RetentionConfig"] = candidate
                };
                DataverseMutationExecutor.ExecuteReadOnly(orgService, req);
                serverValidated = true;
                serverValidationStatus = "passed";
            }
            catch (Exception ex)
            {
                serverValidated = false;
                serverValidationStatus = "failed";
                serverValidationMessage = ex.Message;
            }

            var isValid = serverValidated && validation.Conflicts.Count == 0;
            var status = isValid ? "valid" : "invalid";
            var summary = isValid
                ? $"Retention policy '{validation.Name}' for table '{resolvedTable}' passed validation (Archival, UTC start={FormatUtc(validation.StartTimeUtc.Value)}). No records were created or modified."
                : $"Retention policy '{validation.Name}' for table '{resolvedTable}' failed validation: {serverValidationMessage ?? string.Join("; ", validation.Conflicts)}. No records were created or modified.";

            return McpToolResults.Success(summary, new
            {
                action = "validate",
                status,
                isValid,
                executed = false,
                scope = "long_term_retention",
                entityName = resolvedTable,
                tableRetentionEnabled = true,
                name = validation.Name,
                policyType = FormatPolicyType(validation.PolicyType),
                policyTypeCode = validation.PolicyType,
                startTimeUtc = FormatUtc(validation.StartTimeUtc.Value),
                inputStartTime = validation.InputStartTime,
                timeZone = validation.TimeZoneId,
                recurrence = validation.Recurrence,
                cascadeRelationships = validation.CascadeRelationships,
                conflicts = validation.Conflicts,
                serverValidation = new
                {
                    status = serverValidationStatus,
                    passed = serverValidated,
                    message = serverValidationMessage
                }
            });
        }

        private static async Task<CallToolResult> HandleCreateAsync(
            ConnectionBundle conn,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var tableName = NormalizeTableName(entityName);
            if (string.IsNullOrWhiteSpace(tableName))
                return McpToolResults.Error(
                    "entity_name is required for retention_policy create.",
                    "Pass the exact lowercase Dataverse table logical name in entity_name.");

            var validation = ValidatePolicyInput(
                conn.OrgService,
                tableName,
                payload,
                requireAllFields: true,
                excludePolicyId: null,
                cancellationToken: cancellationToken);

            if (validation.ErrorResult != null)
                return validation.ErrorResult;

            if (validation.Conflicts.Count > 0)
                return McpToolResults.Error(
                    $"Cannot create retention policy '{validation.Name}' on table '{tableName}': {string.Join(" ", validation.Conflicts)}",
                    "Use a distinct policy name and non-overlapping active schedule, or update the existing policy.");

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var startUtcIso = FormatUtc(validation.StartTimeUtc!.Value);

            if (preview || isDryRun)
            {
                var summary = isDryRun
                    ? $"Would CREATE long-term retention policy '{validation.Name}' on table '{tableName}' (Type=Archival, start={startUtcIso}, recurrence='{validation.Recurrence}')."
                    : $"Preview: CREATE long-term retention policy '{validation.Name}' on table '{tableName}' (Type=Archival, start={startUtcIso}, recurrence='{validation.Recurrence}'). No policy was created and no records were deleted.";
                var details = new
                {
                    action = "create",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    scope = "long_term_retention",
                    entityName = tableName,
                    name = validation.Name,
                    policyType = FormatPolicyType(validation.PolicyType),
                    policyTypeCode = validation.PolicyType,
                    startTimeUtc = startUtcIso,
                    inputStartTime = validation.InputStartTime,
                    timeZone = validation.TimeZoneId,
                    recurrence = validation.Recurrence,
                    criteria = validation.Criteria,
                    cascadeRelationships = validation.CascadeRelationships,
                    note = "Long-term retention (Archival, Type=0) is separate from Recycle Bin and Bulk Delete. Preview does not create a policy or delete records."
                };
                return isDryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
            }

            conn.Context.AssertMutationAllowed("manage_admin(retention_policy, create)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var cascadeNote = validation.CascadeRelationships.Length > 0
                ? $"\n• Cascade delete relationships on '{tableName}': {validation.CascadeRelationships.Length} ({string.Join(", ", validation.CascadeRelationships.Take(5))})."
                : "";
            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Create long-term retention (Archival) policy \"{validation.Name}\" on table '{tableName}' in {conn.EnvFolderName}?\n" +
                $"• Type: Archival (0) — separate from Recycle Bin and Bulk Delete\n" +
                $"• Start (UTC): {startUtcIso} | Recurrence: {validation.Recurrence}{cascadeNote}",
                "confirmCreateRetentionPolicy",
                "Yes, create retention policy",
                cancellationToken,
                conn.Context.BypassElicitation).ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Creating retention policy '{validation.Name}' on table '{tableName}'",
                    new
                    {
                        action = "create",
                        entityName = tableName,
                        name = validation.Name,
                        startTimeUtc = startUtcIso,
                        recurrence = validation.Recurrence
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var entity = BuildRetentionConfigEntity(
                validation.Name!,
                tableName,
                validation.Criteria!,
                validation.StartTimeUtc.Value,
                validation.Recurrence!,
                validation.PolicyType);

            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
            return McpToolResults.Success(
                $"Created long-term retention policy '{validation.Name}' ({createdId:D}) on table '{tableName}' (Archival, start={startUtcIso}, recurrence='{validation.Recurrence}').",
                new
                {
                    action = "create",
                    status = "created",
                    executed = true,
                    scope = "long_term_retention",
                    policyId = createdId.ToString("D"),
                    entityName = tableName,
                    name = validation.Name,
                    policyType = FormatPolicyType(validation.PolicyType),
                    policyTypeCode = validation.PolicyType,
                    state = "Active",
                    startTimeUtc = startUtcIso,
                    inputStartTime = validation.InputStartTime,
                    timeZone = validation.TimeZoneId,
                    recurrence = validation.Recurrence,
                    cascadeRelationships = validation.CascadeRelationships
                });
        }

        private static async Task<CallToolResult> HandleUpdateAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("target (retention policy GUID or name) is required for update.");

            if (payload.HasKey("type"))
                return McpToolResults.Error(
                    "payload.type cannot be changed after retention policy creation.",
                    "Long-term retention policies are created with type=0 (Archival). Create a new policy if a different type is needed.");

            var existing = ResolvePolicy(conn.OrgService, target.Trim());
            if (existing == null)
                return McpToolResults.Error($"Retention policy '{target.Trim()}' was not found.");

            var policyId = existing.Id;
            var currentName = existing.GetAttributeValue<string>("name") ?? policyId.ToString("D");
            var tableName = NormalizeTableName(existing.GetAttributeValue<string>("entitylogicalname"));
            var currentCriteria = existing.GetAttributeValue<string>("criteria");
            var currentStartUtc = NormalizeExistingUtc(existing.GetAttributeValue<DateTime?>("starttime"));
            var currentRecurrence = existing.GetAttributeValue<string>("recurrence");

            var hasName = payload.HasKey("name");
            var hasCriteria = payload.HasKey("criteria");
            var hasStartTime = payload.HasKey("start_time");
            var hasRecurrence = payload.HasKey("recurrence");
            if (!hasName && !hasCriteria && !hasStartTime && !hasRecurrence)
                return McpToolResults.Error("Provide at least one field to update: payload.name, payload.criteria, payload.start_time, or payload.recurrence.");

            var update = new Entity(RetentionConfigEntity, policyId);
            var changedFields = new List<string>();

            var effectiveName = currentName;
            if (hasName)
            {
                var newName = payload.GetNullableString("name")?.Trim();
                if (string.IsNullOrWhiteSpace(newName))
                    return McpToolResults.Error("payload.name cannot be empty.");
                if (!string.Equals(newName, currentName, StringComparison.Ordinal))
                {
                    update["name"] = newName;
                    changedFields.Add("name");
                }
                effectiveName = newName;
            }

            if (hasCriteria)
            {
                var newCriteria = payload.GetNullableString("criteria")?.Trim();
                var criteriaError = ValidateCriteria(newCriteria, tableName);
                if (criteriaError != null)
                    return criteriaError;
                if (!string.Equals(newCriteria, currentCriteria, StringComparison.Ordinal))
                {
                    update["criteria"] = newCriteria!;
                    changedFields.Add("criteria");
                }
            }

            DateTime? effectiveStartUtc = currentStartUtc;
            string? inputStartTime = null;
            string? timeZoneId = null;
            if (hasStartTime)
            {
                var rawStart = payload.GetNullableString("start_time")?.Trim();
                var rawTz = payload.GetNullableString("timezone")?.Trim();
                if (!TryParseStartTimeUtc(rawStart, rawTz, out var parsedUtc, out var resolvedTz, out var timeError))
                    return timeError!;
                inputStartTime = rawStart;
                timeZoneId = resolvedTz;
                if (!currentStartUtc.HasValue || currentStartUtc.Value != parsedUtc)
                {
                    update["starttime"] = parsedUtc;
                    changedFields.Add("start_time");
                }
                effectiveStartUtc = parsedUtc;
            }
            else if (payload.HasKey("timezone"))
            {
                var rawTz = payload.GetNullableString("timezone")?.Trim();
                if (!string.IsNullOrWhiteSpace(rawTz) && !TryResolveTimeZone(rawTz, out _, out var tzErr))
                    return tzErr!;
            }

            var effectiveRecurrence = currentRecurrence;
            if (hasRecurrence)
            {
                var rawRecurrence = payload.GetNullableString("recurrence")?.Trim();
                if (!TryNormalizeRecurrence(rawRecurrence, out var normalizedRecurrence, out var recError))
                    return recError!;
                if (!string.Equals(normalizedRecurrence, currentRecurrence, StringComparison.Ordinal))
                {
                    update["recurrence"] = normalizedRecurrence;
                    changedFields.Add("recurrence");
                }
                effectiveRecurrence = normalizedRecurrence;
            }

            if (changedFields.Count == 0)
            {
                return McpToolResults.Success(
                    $"Retention policy '{currentName}' ({policyId:D}) already matches the requested values (no changes).",
                    new
                    {
                        action = "update",
                        status = "no_changes",
                        executed = false,
                        policyId = policyId.ToString("D"),
                        name = currentName,
                        entityName = tableName
                    });
            }

            // Check duplicate name / active schedule conflict against other policies on the same table
            if (!string.IsNullOrWhiteSpace(tableName))
            {
                var conflicts = FindPolicyConflicts(conn.OrgService, tableName, effectiveName, effectiveStartUtc, effectiveRecurrence, policyId);
                if (conflicts.Count > 0)
                    return McpToolResults.Error(
                        $"Cannot update retention policy '{currentName}' ({policyId:D}): {string.Join(" ", conflicts)}");
            }

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (preview || isDryRun)
            {
                var summary = isDryRun
                    ? $"Would UPDATE retention policy '{currentName}' ({policyId:D}): {string.Join(", ", changedFields)}."
                    : $"Preview: UPDATE retention policy '{currentName}' ({policyId:D}): {string.Join(", ", changedFields)}. No changes were applied.";
                var details = new
                {
                    action = "update",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    policyId = policyId.ToString("D"),
                    name = effectiveName,
                    entityName = tableName,
                    changedFields,
                    startTimeUtc = effectiveStartUtc.HasValue ? FormatUtc(effectiveStartUtc.Value) : null,
                    inputStartTime,
                    timeZone = timeZoneId,
                    recurrence = effectiveRecurrence
                };
                return isDryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
            }

            conn.Context.AssertMutationAllowed("manage_admin(retention_policy, update)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Update retention policy \"{currentName}\" ({policyId:D}) on table '{tableName}' in {conn.EnvFolderName}?\n" +
                $"• Changed fields: {string.Join(", ", changedFields)}" +
                (effectiveStartUtc.HasValue ? $"\n• Start (UTC): {FormatUtc(effectiveStartUtc.Value)}" : ""),
                "confirmUpdateRetentionPolicy",
                "Yes, update retention policy",
                cancellationToken,
                conn.Context.BypassElicitation).ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Updating retention policy '{currentName}' ({policyId:D})",
                    new
                    {
                        action = "update",
                        policyId = policyId.ToString("D"),
                        name = currentName,
                        changedFields
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            return McpToolResults.Success(
                $"Updated retention policy '{effectiveName}' ({policyId:D}): {string.Join(", ", changedFields)}.",
                new
                {
                    action = "update",
                    status = "updated",
                    executed = true,
                    policyId = policyId.ToString("D"),
                    name = effectiveName,
                    entityName = tableName,
                    changedFields,
                    startTimeUtc = effectiveStartUtc.HasValue ? FormatUtc(effectiveStartUtc.Value) : null,
                    inputStartTime,
                    timeZone = timeZoneId,
                    recurrence = effectiveRecurrence
                });
        }

        private static async Task<CallToolResult> HandleSuspendAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("target (retention policy GUID or name) is required for suspend.");

            var existing = ResolvePolicy(conn.OrgService, target.Trim());
            if (existing == null)
                return McpToolResults.Error($"Retention policy '{target.Trim()}' was not found.");

            var policyId = existing.Id;
            var policyName = existing.GetAttributeValue<string>("name") ?? policyId.ToString("D");
            var tableName = existing.GetAttributeValue<string>("entitylogicalname");
            var stateCode = existing.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? StateActive;

            if (stateCode == StateInactive)
            {
                return McpToolResults.Success(
                    $"Retention policy '{policyName}' ({policyId:D}) is already suspended (no changes).",
                    new
                    {
                        action = "suspend",
                        status = "already_suspended",
                        alreadySuspended = true,
                        executed = false,
                        policyId = policyId.ToString("D"),
                        name = policyName,
                        entityName = tableName,
                        state = "Inactive"
                    });
            }

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            const string runningNote = "Suspending stops future scheduled runs, but does not guarantee interrupting an already in-progress retention run.";

            if (preview || isDryRun)
            {
                var summary = isDryRun
                    ? $"Would SUSPEND (deactivate) retention policy '{policyName}' ({policyId:D}) on table '{tableName}'."
                    : $"Preview: SUSPEND (deactivate) retention policy '{policyName}' ({policyId:D}) on table '{tableName}'. No changes were applied.";
                var details = new
                {
                    action = "suspend",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    policyId = policyId.ToString("D"),
                    name = policyName,
                    entityName = tableName,
                    previousState = "Active",
                    targetState = "Inactive",
                    note = runningNote
                };
                return isDryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
            }

            conn.Context.AssertMutationAllowed("manage_admin(retention_policy, suspend)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Suspend (deactivate) retention policy \"{policyName}\" ({policyId:D}) on table '{tableName}' in {conn.EnvFolderName}?\n" +
                $"• {runningNote}",
                "confirmSuspendRetentionPolicy",
                "Yes, suspend retention policy",
                cancellationToken,
                conn.Context.BypassElicitation).ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Suspending retention policy '{policyName}' ({policyId:D})",
                    new
                    {
                        action = "suspend",
                        policyId = policyId.ToString("D"),
                        name = policyName,
                        entityName = tableName
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var deactivate = new Entity(RetentionConfigEntity, policyId)
            {
                ["statecode"] = new OptionSetValue(StateInactive),
                ["statuscode"] = new OptionSetValue(StatusInactive)
            };
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, deactivate);

            return McpToolResults.Success(
                $"Suspended retention policy '{policyName}' ({policyId:D}) on table '{tableName}'. {runningNote}",
                new
                {
                    action = "suspend",
                    status = "suspended",
                    alreadySuspended = false,
                    executed = true,
                    policyId = policyId.ToString("D"),
                    name = policyName,
                    entityName = tableName,
                    state = "Inactive",
                    note = runningNote
                });
        }

        private static async Task<CallToolResult> HandleResumeAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("target (retention policy GUID or name) is required for resume.");

            var existing = ResolvePolicy(conn.OrgService, target.Trim());
            if (existing == null)
                return McpToolResults.Error($"Retention policy '{target.Trim()}' was not found.");

            var policyId = existing.Id;
            var policyName = existing.GetAttributeValue<string>("name") ?? policyId.ToString("D");
            var tableName = NormalizeTableName(existing.GetAttributeValue<string>("entitylogicalname"));
            var stateCode = existing.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? StateActive;
            var existingStartUtc = NormalizeExistingUtc(existing.GetAttributeValue<DateTime?>("starttime"));
            var existingRecurrence = existing.GetAttributeValue<string>("recurrence");

            // Idempotent guard: resuming an already-active policy must NOT create a second policy or schedule
            if (stateCode == StateActive)
            {
                return McpToolResults.Success(
                    $"Retention policy '{policyName}' ({policyId:D}) is already active (no changes; no duplicate policy or schedule created).",
                    new
                    {
                        action = "resume",
                        status = "already_active",
                        alreadyActive = true,
                        executed = false,
                        policyId = policyId.ToString("D"),
                        name = policyName,
                        entityName = tableName,
                        state = "Active",
                        startTimeUtc = existingStartUtc.HasValue ? FormatUtc(existingStartUtc.Value) : null,
                        recurrence = existingRecurrence
                    });
            }

            // Resuming requires a valid future schedule (either provided or existing future start_time)
            DateTime resumeStartUtc;
            string? inputStartTime = null;
            string? timeZoneId = null;
            if (payload.HasKey("start_time"))
            {
                var rawStart = payload.GetNullableString("start_time")?.Trim();
                var rawTz = payload.GetNullableString("timezone")?.Trim();
                if (!TryParseStartTimeUtc(rawStart, rawTz, out var parsedUtc, out var resolvedTz, out var timeError))
                    return timeError!;
                if (parsedUtc <= DateTime.UtcNow)
                    return McpToolResults.Error(
                        $"payload.start_time ({FormatUtc(parsedUtc)}) must be in the future (UTC) to resume retention policy '{policyName}'.",
                        "Provide a future UTC or timezone-offset ISO-8601 timestamp in payload.start_time.");
                resumeStartUtc = parsedUtc;
                inputStartTime = rawStart;
                timeZoneId = resolvedTz;
            }
            else if (existingStartUtc.HasValue && existingStartUtc.Value > DateTime.UtcNow)
            {
                resumeStartUtc = existingStartUtc.Value;
            }
            else
            {
                return McpToolResults.Error(
                    $"Cannot resume suspended retention policy '{policyName}' ({policyId:D}) without a valid future schedule.",
                    "Provide a future ISO-8601 timestamp in payload.start_time (and optional payload.timezone / payload.recurrence) to reactivate this policy.");
            }

            var effectiveRecurrence = existingRecurrence;
            if (payload.HasKey("recurrence"))
            {
                var rawRecurrence = payload.GetNullableString("recurrence")?.Trim();
                if (!TryNormalizeRecurrence(rawRecurrence, out var normalizedRecurrence, out var recError))
                    return recError!;
                effectiveRecurrence = normalizedRecurrence;
            }

            if (!string.IsNullOrWhiteSpace(tableName))
            {
                var conflicts = FindPolicyConflicts(conn.OrgService, tableName, policyName, resumeStartUtc, effectiveRecurrence, policyId);
                if (conflicts.Count > 0)
                    return McpToolResults.Error(
                        $"Cannot resume retention policy '{policyName}' ({policyId:D}): {string.Join(" ", conflicts)}");
            }

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var resumeStartIso = FormatUtc(resumeStartUtc);

            if (preview || isDryRun)
            {
                var summary = isDryRun
                    ? $"Would RESUME retention policy '{policyName}' ({policyId:D}) on table '{tableName}' with start={resumeStartIso}."
                    : $"Preview: RESUME retention policy '{policyName}' ({policyId:D}) on table '{tableName}' with start={resumeStartIso}. No changes were applied.";
                var details = new
                {
                    action = "resume",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    policyId = policyId.ToString("D"),
                    name = policyName,
                    entityName = tableName,
                    previousState = "Inactive",
                    targetState = "Active",
                    startTimeUtc = resumeStartIso,
                    inputStartTime,
                    timeZone = timeZoneId,
                    recurrence = effectiveRecurrence
                };
                return isDryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
            }

            conn.Context.AssertMutationAllowed("manage_admin(retention_policy, resume)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Resume (reactivate) retention policy \"{policyName}\" ({policyId:D}) on table '{tableName}' in {conn.EnvFolderName}?\n" +
                $"• Next start (UTC): {resumeStartIso} | Recurrence: {effectiveRecurrence ?? "(unchanged)"}",
                "confirmResumeRetentionPolicy",
                "Yes, resume retention policy",
                cancellationToken,
                conn.Context.BypassElicitation).ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Resuming retention policy '{policyName}' ({policyId:D})",
                    new
                    {
                        action = "resume",
                        policyId = policyId.ToString("D"),
                        name = policyName,
                        startTimeUtc = resumeStartIso
                    });

            cancellationToken.ThrowIfCancellationRequested();
            // Always update the existing policy in place — never Create a second policy
            var reactivate = new Entity(RetentionConfigEntity, policyId)
            {
                ["statecode"] = new OptionSetValue(StateActive),
                ["statuscode"] = new OptionSetValue(StatusActive),
                ["starttime"] = resumeStartUtc
            };
            if (!string.IsNullOrWhiteSpace(effectiveRecurrence))
                reactivate["recurrence"] = effectiveRecurrence;

            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, reactivate);

            return McpToolResults.Success(
                $"Resumed retention policy '{policyName}' ({policyId:D}) on table '{tableName}' (start={resumeStartIso}).",
                new
                {
                    action = "resume",
                    status = "resumed",
                    alreadyActive = false,
                    executed = true,
                    policyId = policyId.ToString("D"),
                    name = policyName,
                    entityName = tableName,
                    state = "Active",
                    startTimeUtc = resumeStartIso,
                    inputStartTime,
                    timeZone = timeZoneId,
                    recurrence = effectiveRecurrence
                });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("target (retention policy GUID or name) is required for delete.");

            var existing = ResolvePolicy(conn.OrgService, target.Trim());
            if (existing == null)
                return McpToolResults.Error($"Retention policy '{target.Trim()}' was not found.");

            var policyId = existing.Id;
            var policyName = existing.GetAttributeValue<string>("name") ?? policyId.ToString("D");
            var tableName = existing.GetAttributeValue<string>("entitylogicalname");
            const string deleteSafetyNote =
                "Deleting a retention policy removes only the policy configuration. It does not issue record deletion commands and does not guarantee restoring previously archived or deleted rows.";

            var preview = payload.GetBool("preview", false);
            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (preview || isDryRun)
            {
                var summary = isDryRun
                    ? $"Would DELETE retention policy '{policyName}' ({policyId:D}) on table '{tableName}'. {deleteSafetyNote}"
                    : $"Preview: DELETE retention policy '{policyName}' ({policyId:D}) on table '{tableName}'. No policy or record was deleted.";
                var details = new
                {
                    action = "delete",
                    status = isDryRun ? "not_executed" : "preview",
                    executed = false,
                    policyId = policyId.ToString("D"),
                    name = policyName,
                    entityName = tableName,
                    recordsDeleted = false,
                    note = deleteSafetyNote
                };
                return isDryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
            }

            conn.Context.AssertMutationAllowed("manage_admin(retention_policy, delete)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Delete retention policy \"{policyName}\" ({policyId:D}) on table '{tableName}' in {conn.EnvFolderName}?\n" +
                $"• {deleteSafetyNote}",
                "confirmDeleteRetentionPolicy",
                "Yes, delete retention policy",
                cancellationToken,
                conn.Context.BypassElicitation).ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting retention policy '{policyName}' ({policyId:D})",
                    new
                    {
                        action = "delete",
                        policyId = policyId.ToString("D"),
                        name = policyName,
                        entityName = tableName
                    });

            cancellationToken.ThrowIfCancellationRequested();
            // Strictly delete ONLY the retentionconfig configuration record — never issue record delete or BulkDelete
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, RetentionConfigEntity, policyId);

            return McpToolResults.Success(
                $"Deleted retention policy '{policyName}' ({policyId:D}) on table '{tableName}'. {deleteSafetyNote}",
                new
                {
                    action = "delete",
                    status = "deleted",
                    executed = true,
                    policyId = policyId.ToString("D"),
                    name = policyName,
                    entityName = tableName,
                    recordsDeleted = false,
                    note = deleteSafetyNote
                });
        }

        private static CallToolResult HandleStatus(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("target (retention policy GUID or name) is required for status.");

            var policy = ResolvePolicy(orgService, target.Trim());
            if (policy == null)
                return McpToolResults.Error($"Retention policy '{target.Trim()}' was not found.");

            var maxRecords = Math.Clamp(payload.GetInt("max_records", 50), 1, 500);
            var operations = ReadPolicyOperations(orgService, policy.Id, maxRecords, cancellationToken);
            var policyName = policy.GetAttributeValue<string>("name") ?? policy.Id.ToString("D");

            return McpToolResults.Success(
                $"Retention policy '{policyName}' ({policy.Id:D}) is {FormatState(policy.GetAttributeValue<OptionSetValue>("statecode")?.Value)}: {operations.Length} retention run(s) found.",
                new
                {
                    action = "status",
                    scope = "long_term_retention",
                    policy = FormatPolicy(policy),
                    operationCount = operations.Length,
                    operations
                });
        }

        private sealed record PolicyValidationResult(
            CallToolResult? ErrorResult,
            string? Name,
            string? Criteria,
            DateTime? StartTimeUtc,
            string? InputStartTime,
            string? TimeZoneId,
            string? Recurrence,
            int PolicyType,
            string[] CascadeRelationships,
            List<string> Conflicts);

        private static PolicyValidationResult ValidatePolicyInput(
            IOrganizationService orgService,
            string tableName,
            McpPayload payload,
            bool requireAllFields,
            Guid? excludePolicyId,
            CancellationToken cancellationToken)
        {
            // 1. Validate table logical name syntax
            if (!IsValidLogicalName(tableName))
                return Fail(McpToolResults.Error("entity_name must be an exact lowercase Dataverse table logical name."));

            // 2. Validate policy type: Long-Term Data Retention strictly uses Type=0 (Archival)
            var policyType = TypeArchival;
            if (payload.HasKey("type"))
            {
                var rawType = payload.GetNullableString("type")?.Trim();
                if (!TryParsePolicyType(rawType, out policyType))
                    return Fail(McpToolResults.Error(
                        $"Invalid payload.type '{rawType}'.",
                        "Long-term data retention uses type='archival' (0)."));
                if (policyType == TypeDeletion)
                    return Fail(McpToolResults.Error(
                        "manage_admin(resource='retention_policy') manages Long-Term Data Retention (type=0 / Archival) only; type=1 (Deletion) is blocked here.",
                        "Keep Long-Term Data Retention (Archival, Type=0) separate from Recycle Bin and Bulk Delete jobs."));
            }

            // 3. Validate name
            var name = payload.GetNullableString("name")?.Trim();
            if (requireAllFields && string.IsNullOrWhiteSpace(name))
                return Fail(McpToolResults.Error("payload.name is required for retention policy creation/validation."));

            // 4. Validate criteria (must not be empty and must target tableName with at least one filter condition)
            var criteria = payload.GetNullableString("criteria")?.Trim();
            if (requireAllFields || payload.HasKey("criteria"))
            {
                var criteriaErr = ValidateCriteria(criteria, tableName);
                if (criteriaErr != null)
                    return Fail(criteriaErr);
            }

            // 5. Validate start_time and optional timezone -> normalize to UTC
            DateTime? startTimeUtc = null;
            var rawStart = payload.GetNullableString("start_time")?.Trim();
            var rawTz = payload.GetNullableString("timezone")?.Trim();
            string? resolvedTz = null;
            if (requireAllFields || payload.HasKey("start_time"))
            {
                if (!TryParseStartTimeUtc(rawStart, rawTz, out var parsedUtc, out resolvedTz, out var timeError))
                    return Fail(timeError!);
                startTimeUtc = parsedUtc;
            }

            // 6. Validate recurrence
            string? recurrence = null;
            if (requireAllFields || payload.HasKey("recurrence"))
            {
                var rawRecurrence = payload.GetNullableString("recurrence")?.Trim();
                if (!TryNormalizeRecurrence(rawRecurrence, out recurrence, out var recError))
                    return Fail(recError!);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 7. Retrieve table metadata and verify IsRetentionEnabled == true
            var metadata = TryRetrieveTableMetadata(orgService, tableName);
            if (metadata == null || !string.Equals(metadata.LogicalName, tableName, StringComparison.OrdinalIgnoreCase))
                return Fail(McpToolResults.Error($"Table '{tableName}' was not found in Dataverse metadata."));

            if (metadata.IsRetentionEnabled != true)
                return Fail(McpToolResults.Error(
                    $"Table '{tableName}' does not have Long-Term Data Retention enabled (IsRetentionEnabled={metadata.IsRetentionEnabled?.ToString() ?? "false"}).",
                    $"Enable retention on table '{tableName}' first (is_retention_enabled=true) before creating or validating a retention policy."));

            var cascadeRelationships = GetCascadeRelationships(metadata);

            // 8. Check duplicate policy name and overlapping active schedules on the same table
            var conflicts = FindPolicyConflicts(orgService, tableName, name, startTimeUtc, recurrence, excludePolicyId);

            return new PolicyValidationResult(
                null, name, criteria, startTimeUtc, rawStart, resolvedTz, recurrence, policyType, cascadeRelationships, conflicts);

            static PolicyValidationResult Fail(CallToolResult err) =>
                new(err, null, null, null, null, null, null, TypeArchival, [], []);
        }

        private static CallToolResult? ValidateCriteria(string? criteria, string? expectedTable)
        {
            if (string.IsNullOrWhiteSpace(criteria))
                return McpToolResults.Error(
                    "payload.criteria (FetchXML filter) is required and cannot be empty.",
                    "Provide a valid <fetch><entity name='...'><filter><condition .../></filter></entity></fetch> XML.");

            XDocument doc;
            try
            {
                doc = XDocument.Parse(criteria);
            }
            catch (Exception ex)
            {
                return McpToolResults.Error($"payload.criteria is not valid XML: {ex.Message}");
            }

            if (doc.Root == null || !string.Equals(doc.Root.Name.LocalName, "fetch", StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error("payload.criteria must be a FetchXML document with a <fetch> root element.");

            var entityEl = doc.Root.Elements().FirstOrDefault(e =>
                string.Equals(e.Name.LocalName, "entity", StringComparison.OrdinalIgnoreCase));
            var criteriaEntity = entityEl?.Attribute("name")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(criteriaEntity))
                return McpToolResults.Error("payload.criteria must contain an <entity name='...'> element.");

            if (!string.IsNullOrWhiteSpace(expectedTable) &&
                !string.Equals(criteriaEntity, expectedTable, StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error(
                    $"payload.criteria targets table '{criteriaEntity}', which does not match policy table '{expectedTable}'.");

            var hasCondition = doc.Descendants().Any(e =>
                string.Equals(e.Name.LocalName, "condition", StringComparison.OrdinalIgnoreCase));
            if (!hasCondition)
                return McpToolResults.Error(
                    "payload.criteria must include at least one <filter><condition .../></filter> predicate.",
                    "Empty or unfiltered retention criteria is blocked to prevent archiving all records unintentionally.");

            return null;
        }

        private static bool TryParseStartTimeUtc(
            string? rawStart,
            string? rawTimeZone,
            out DateTime utc,
            out string? resolvedTimeZone,
            out CallToolResult? error)
        {
            utc = default;
            resolvedTimeZone = null;
            error = null;

            if (string.IsNullOrWhiteSpace(rawStart))
            {
                error = McpToolResults.Error(
                    "payload.start_time is required (ISO-8601 timestamp, e.g. '2026-07-01T02:00:00Z' or '2026-07-01T09:00:00+07:00').");
                return false;
            }

            TimeZoneInfo? tz = null;
            if (!string.IsNullOrWhiteSpace(rawTimeZone))
            {
                if (!TryResolveTimeZone(rawTimeZone, out tz, out error))
                    return false;
                resolvedTimeZone = tz!.Id;
            }

            var hasExplicitOffset = HasExplicitTimezoneOffset(rawStart);
            if (hasExplicitOffset)
            {
                if (!DateTimeOffset.TryParse(rawStart, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                {
                    error = McpToolResults.Error($"Invalid payload.start_time '{rawStart}'. Provide a valid ISO-8601 timestamp.");
                    return false;
                }
                utc = DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Utc);
                resolvedTimeZone ??= "UTC";
                return true;
            }

            if (!DateTime.TryParse(rawStart, CultureInfo.InvariantCulture, DateTimeStyles.None, out var localOrNaive))
            {
                error = McpToolResults.Error($"Invalid payload.start_time '{rawStart}'. Provide a valid ISO-8601 timestamp.");
                return false;
            }

            if (tz != null)
            {
                var unspecified = DateTime.SpecifyKind(localOrNaive, DateTimeKind.Unspecified);
                utc = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(unspecified, tz), DateTimeKind.Utc);
                return true;
            }

            utc = DateTime.SpecifyKind(localOrNaive, DateTimeKind.Utc);
            resolvedTimeZone = "UTC";
            return true;
        }

        private static bool HasExplicitTimezoneOffset(string raw)
        {
            var trimmed = raw.Trim();
            if (trimmed.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
                return true;
            var tIndex = trimmed.IndexOf('T');
            if (tIndex < 0) tIndex = trimmed.IndexOf(' ');
            if (tIndex < 0) return false;
            var timePart = trimmed[(tIndex + 1)..];
            return timePart.Contains('+') || timePart.Contains('-');
        }

        private static bool TryResolveTimeZone(string rawTimeZone, out TimeZoneInfo? tz, out CallToolResult? error)
        {
            tz = null;
            error = null;
            try
            {
                tz = TimeZoneInfo.FindSystemTimeZoneById(rawTimeZone.Trim());
                return true;
            }
            catch (Exception)
            {
                error = McpToolResults.Error(
                    $"Unknown payload.timezone '{rawTimeZone}'.",
                    "Provide a valid IANA (e.g. 'Asia/Ho_Chi_Minh', 'UTC') or Windows timezone ID (e.g. 'SE Asia Standard Time').");
                return false;
            }
        }

        private static bool TryNormalizeRecurrence(string? rawRecurrence, out string normalized, out CallToolResult? error)
        {
            normalized = "";
            error = null;

            if (string.IsNullOrWhiteSpace(rawRecurrence))
            {
                error = McpToolResults.Error(
                    "payload.recurrence is required.",
                    "Examples: 'daily', 'weekly', 'monthly', 'yearly', 'once', or a Dataverse recurrence pattern/JSON.");
                return false;
            }

            var trimmed = rawRecurrence.Trim();
            if (trimmed.Length > 500)
            {
                error = McpToolResults.Error("payload.recurrence must be 500 characters or fewer.");
                return false;
            }

            if (KnownFrequencies.Contains(trimmed))
            {
                normalized = char.ToUpperInvariant(trimmed[0]) + trimmed[1..].ToLowerInvariant();
                return true;
            }

            if (trimmed.StartsWith('{'))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(trimmed);
                    if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
                    {
                        error = McpToolResults.Error("payload.recurrence JSON must be an object.");
                        return false;
                    }
                    normalized = trimmed;
                    return true;
                }
                catch (Exception ex)
                {
                    error = McpToolResults.Error($"payload.recurrence is not valid JSON: {ex.Message}");
                    return false;
                }
            }

            if (trimmed.StartsWith("FREQ=", StringComparison.OrdinalIgnoreCase))
            {
                normalized = trimmed;
                return true;
            }

            error = McpToolResults.Error(
                $"Unsupported payload.recurrence '{trimmed}'.",
                "Use 'once', 'daily', 'weekly', 'monthly', 'yearly', a 'FREQ=...' rule, or a valid JSON recurrence object.");
            return false;
        }

        private static List<string> FindPolicyConflicts(
            IOrganizationService orgService,
            string tableName,
            string? policyName,
            DateTime? startTimeUtc,
            string? recurrence,
            Guid? excludePolicyId)
        {
            var conflicts = new List<string>();
            var query = new QueryExpression(RetentionConfigEntity)
            {
                ColumnSet = new ColumnSet("retentionconfigid", "name", "entitylogicalname", "starttime", "recurrence", "statecode")
            };
            query.Criteria.AddCondition("entitylogicalname", ConditionOperator.Equal, tableName);

            var existingPolicies = orgService.RetrieveMultiple(query)?.Entities;
            if (existingPolicies == null || existingPolicies.Count == 0)
                return conflicts;

            foreach (var p in existingPolicies)
            {
                if (excludePolicyId.HasValue && p.Id == excludePolicyId.Value)
                    continue;

                var existingName = p.GetAttributeValue<string>("name");
                if (!string.IsNullOrWhiteSpace(policyName) &&
                    !string.IsNullOrWhiteSpace(existingName) &&
                    string.Equals(existingName.Trim(), policyName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    conflicts.Add($"A retention policy named '{existingName}' ({p.Id:D}) already exists for table '{tableName}'.");
                }

                var existingState = p.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? StateActive;
                var existingStart = NormalizeExistingUtc(p.GetAttributeValue<DateTime?>("starttime"));
                var existingRecurrence = p.GetAttributeValue<string>("recurrence");
                if (existingState == StateActive &&
                    startTimeUtc.HasValue &&
                    existingStart.HasValue &&
                    existingStart.Value == startTimeUtc.Value &&
                    !string.IsNullOrWhiteSpace(recurrence) &&
                    string.Equals(existingRecurrence?.Trim(), recurrence.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    conflicts.Add($"Schedule conflict with active policy '{existingName ?? p.Id.ToString("D")}' ({p.Id:D}) on table '{tableName}' at {FormatUtc(startTimeUtc.Value)} ({recurrence}).");
                }
            }

            return conflicts;
        }

        private static Entity? ResolvePolicy(IOrganizationService orgService, string target)
        {
            if (Guid.TryParse(target, out var id) && id != Guid.Empty)
            {
                try
                {
                    return orgService.Retrieve(RetentionConfigEntity, id, PolicyColumns);
                }
                catch
                {
                    return null;
                }
            }

            var query = new QueryExpression(RetentionConfigEntity)
            {
                ColumnSet = PolicyColumns,
                TopCount = 2
            };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, target);
            var matches = orgService.RetrieveMultiple(query)?.Entities;
            return matches?.FirstOrDefault();
        }

        private static EntityMetadata? TryRetrieveTableMetadata(IOrganizationService orgService, string tableName)
        {
            try
            {
                var response = (RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(orgService, new RetrieveEntityRequest
                {
                    LogicalName = tableName,
                    EntityFilters = EntityFilters.Entity | EntityFilters.Relationships,
                    RetrieveAsIfPublished = false
                });
                return response.EntityMetadata;
            }
            catch
            {
                return null;
            }
        }

        private static string[] GetCascadeRelationships(EntityMetadata metadata) =>
            metadata.OneToManyRelationships?
                .Where(r => r.CascadeConfiguration?.Delete is CascadeType.Cascade or CascadeType.Active or CascadeType.UserOwned)
                .Select(r => r.SchemaName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray() ?? [];

        private static object[] ReadPolicyOperations(
            IOrganizationService orgService,
            Guid policyId,
            int maxRecords,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = new QueryExpression(RetentionOperationEntity)
            {
                ColumnSet = OperationColumns,
                TopCount = maxRecords
            };
            query.Criteria.AddCondition("retentionconfigid", ConditionOperator.Equal, policyId);
            query.AddOrder("createdon", OrderType.Descending);

            var opEntities = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            if (opEntities.Count == 0)
                return [];

            var asyncIds = opEntities
                .Select(ExtractAsyncOperationId)
                .Where(id => id.HasValue && id.Value != Guid.Empty)
                .Select(id => id!.Value)
                .Distinct()
                .ToArray();

            var asyncById = new Dictionary<Guid, Entity>();
            if (asyncIds.Length > 0)
            {
                try
                {
                    var asyncQuery = new QueryExpression(AsyncOperationEntity)
                    {
                        ColumnSet = new ColumnSet("asyncoperationid", "name", "statecode", "statuscode", "startedon", "completedon", "message", "errorcode")
                    };
                    asyncQuery.Criteria.AddCondition("asyncoperationid", ConditionOperator.In, asyncIds.Cast<object>().ToArray());
                    var asyncRows = orgService.RetrieveMultiple(asyncQuery)?.Entities;
                    if (asyncRows != null)
                    {
                        foreach (var row in asyncRows)
                            asyncById[row.Id] = row;
                    }
                }
                catch
                {
                    // Best-effort asyncoperation enrichment; never fail retentionoperation status read
                }
            }

            return opEntities.Select(op =>
            {
                var asyncId = ExtractAsyncOperationId(op);
                asyncById.TryGetValue(asyncId ?? Guid.Empty, out var asyncRow);
                return (object)new
                {
                    operationId = op.Id.ToString("D"),
                    name = op.GetAttributeValue<string>("name"),
                    entityName = op.GetAttributeValue<string>("entitylogicalname"),
                    stateCode = op.GetAttributeValue<OptionSetValue>("statecode")?.Value,
                    state = op.FormattedValues.TryGetValue("statecode", out var sf) ? sf : FormatState(op.GetAttributeValue<OptionSetValue>("statecode")?.Value),
                    statusCode = op.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
                    statusReason = op.FormattedValues.TryGetValue("statuscode", out var rf) ? rf : null,
                    startTimeUtc = FormatNullableUtc(op.GetAttributeValue<DateTime?>("starttime")),
                    endTimeUtc = FormatNullableUtc(op.GetAttributeValue<DateTime?>("endtime")),
                    retainedRecordCount = op.GetAttributeValue<long?>("rootentityretentioncount")
                        ?? op.GetAttributeValue<int?>("rootentityretentioncount"),
                    asyncOperationId = asyncId?.ToString("D"),
                    asyncOperation = asyncRow == null ? null : new
                    {
                        asyncOperationId = asyncRow.Id.ToString("D"),
                        name = asyncRow.GetAttributeValue<string>("name"),
                        stateCode = asyncRow.GetAttributeValue<OptionSetValue>("statecode")?.Value,
                        statusCode = asyncRow.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
                        statusReason = asyncRow.FormattedValues.TryGetValue("statuscode", out var arf) ? arf : null,
                        startedOnUtc = FormatNullableUtc(asyncRow.GetAttributeValue<DateTime?>("startedon")),
                        completedOnUtc = FormatNullableUtc(asyncRow.GetAttributeValue<DateTime?>("completedon")),
                        errorCode = asyncRow.GetAttributeValue<int?>("errorcode"),
                        message = asyncRow.GetAttributeValue<string>("message")
                    }
                };
            }).ToArray();
        }

        private static Guid? ExtractAsyncOperationId(Entity op)
        {
            if (op.Attributes.TryGetValue("asyncoperationid", out var raw))
            {
                if (raw is EntityReference er) return er.Id;
                if (raw is Guid g) return g;
            }
            return null;
        }

        private static Entity BuildRetentionConfigEntity(
            string name,
            string tableName,
            string criteria,
            DateTime startTimeUtc,
            string recurrence,
            int policyType) =>
            new(RetentionConfigEntity)
            {
                ["name"] = name,
                ["entitylogicalname"] = tableName,
                ["criteria"] = criteria,
                ["starttime"] = DateTime.SpecifyKind(startTimeUtc, DateTimeKind.Utc),
                ["recurrence"] = recurrence,
                ["type"] = new OptionSetValue(policyType)
            };

        private static object FormatPolicy(Entity policy)
        {
            var typeCode = policy.GetAttributeValue<OptionSetValue>("type")?.Value ?? TypeArchival;
            var stateCode = policy.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? StateActive;
            var statusCode = policy.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
            return new
            {
                policyId = policy.Id.ToString("D"),
                name = policy.GetAttributeValue<string>("name"),
                entityName = policy.GetAttributeValue<string>("entitylogicalname"),
                policyType = FormatPolicyType(typeCode),
                policyTypeCode = typeCode,
                state = FormatState(stateCode),
                stateCode,
                statusCode,
                statusReason = policy.FormattedValues.TryGetValue("statuscode", out var rf) ? rf : FormatStatus(statusCode),
                startTimeUtc = FormatNullableUtc(policy.GetAttributeValue<DateTime?>("starttime")),
                recurrence = policy.GetAttributeValue<string>("recurrence"),
                criteria = policy.GetAttributeValue<string>("criteria"),
                createdOnUtc = FormatNullableUtc(policy.GetAttributeValue<DateTime?>("createdon")),
                modifiedOnUtc = FormatNullableUtc(policy.GetAttributeValue<DateTime?>("modifiedon"))
            };
        }

        private static bool TryParsePolicyType(string? raw, out int policyType)
        {
            policyType = TypeArchival;
            if (string.IsNullOrWhiteSpace(raw)) return true;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "0":
                case "archival":
                case "archive":
                case "long_term_retention":
                    policyType = TypeArchival;
                    return true;
                case "1":
                case "deletion":
                case "delete":
                    policyType = TypeDeletion;
                    return true;
                default:
                    return false;
            }
        }

        private static string FormatPolicyType(int code) => code switch
        {
            TypeArchival => "Archival",
            TypeDeletion => "Deletion",
            _ => $"Unknown({code})"
        };

        private static string FormatState(int? stateCode) => stateCode switch
        {
            StateActive => "Active",
            StateInactive => "Inactive",
            null => "Unknown",
            _ => $"State({stateCode})"
        };

        private static string? FormatStatus(int? statusCode) => statusCode switch
        {
            StatusActive => "Active",
            StatusScheduled => "Scheduled",
            StatusInactive => "Inactive",
            _ => null
        };

        private static string? NormalizeTableName(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

        private static bool IsValidLogicalName(string name) =>
            !string.IsNullOrWhiteSpace(name) &&
            string.Equals(name, name.ToLowerInvariant(), StringComparison.Ordinal) &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

        private static DateTime? NormalizeExistingUtc(DateTime? dt) =>
            dt.HasValue ? DateTime.SpecifyKind(dt.Value.Kind == DateTimeKind.Local ? dt.Value.ToUniversalTime() : dt.Value, DateTimeKind.Utc) : null;

        private static string FormatUtc(DateTime utc) =>
            DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        private static string? FormatNullableUtc(DateTime? dt) =>
            dt.HasValue ? FormatUtc(NormalizeExistingUtc(dt)!.Value) : null;
    }
}
