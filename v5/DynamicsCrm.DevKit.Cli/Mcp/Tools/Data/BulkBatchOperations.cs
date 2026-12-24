#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    /// <summary>
    /// Bulk batch operations under <c>manage_data(resource='bulk')</c>:
    /// <list type="bullet">
    ///   <item><c>update_only</c> (L442.1): partial updates strictly via <see cref="UpdateRequest"/> (never <see cref="UpsertRequest"/>), with optional <c>row_version</c> optimistic concurrency.</item>
    ///   <item><c>associate</c> / <c>disassociate</c> (L442.2): batch relationship mutations with optional <c>primary_entity_role</c> and per-row error isolation.</item>
    ///   <item><c>set_state</c> / <c>assign</c> (L442.3): batch state/status and owner updates via <see cref="ExecuteMultipleRequest"/> + <see cref="UpdateRequest"/> with explicit non-atomic <c>ContinueOnError</c> reporting.</item>
    /// </list>
    /// </summary>
    internal static class BulkBatchOperations
    {
        internal const int MaxBatchSize = 500;
        private const string BypassBusinessLogicValue = "CustomSync,CustomAsync";
        private const string NonAtomicNotice =
            "Non-atomic batch: ExecuteMultiple with ContinueOnError does not roll back succeeded items when other items fail.";

        internal static readonly string[] UpdateOnlyKeys =
        [
            "records", "records_json", "key_fields", "continue_on_error", "bypass_custom_logic", "dry_run"
        ];

        internal static readonly string[] SetStateKeys =
        [
            "records", "records_json", "key_fields", "continue_on_error", "bypass_custom_logic", "dry_run"
        ];

        internal static readonly string[] AssignKeys =
        [
            "records", "records_json", "key_fields", "owner_id", "owner_type", "continue_on_error", "bypass_custom_logic", "dry_run"
        ];

        internal static readonly string[] AssociationKeys =
        [
            "items", "records", "records_json", "relationship", "related_entity", "primary_entity_role",
            "continue_on_error", "bypass_custom_logic", "dry_run"
        ];

        // ── L442.1: update_only ─────────────────────────────────────────────

        internal static Task<CallToolResult> UpdateOnlyAsync(
            ConnectionBundle connection,
            McpServer? server,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken) =>
            UpdateOnlyAsync(connection, entityName, payload, InteractiveConfirmation.FormHandler(server), cancellationToken);

        internal static async Task<CallToolResult> UpdateOnlyAsync(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            const string action = "update_only";
            const string toolLabel = "manage_data(resource='bulk', action='update_only')";
            try
            {
                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error("entity_name is required for bulk update_only.");

                if (!TryReadItemsArray(payload, allowItemsKey: false, out var elements, out var arrayError))
                    return McpToolResults.Error(arrayError!);

                var continueOnError = payload.GetBool("continue_on_error", true);
                var bypassCustomLogic = payload.GetBool("bypass_custom_logic", false);
                var isDryRun = connection.Options.DryRun || connection.Context.MutationsBlocked || payload.GetBool("dry_run", false);

                if (!TryParseKeyFields(payload, out var rawKeyFields))
                    return McpToolResults.Error(
                        "payload.key_fields must be a comma-separated list or a JSON array of field names.");

                var orgService = connection.OrgService;
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), toolLabel, out var catalog);
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{entityName.Trim()}' was not found.");

                EntityParserHelper.SeedTargetEntities(orgService, catalog);
                var logicalName = resolved.Value.LogicalName;
                var primaryIdAttr = resolved.Value.PrimaryIdAttribute ?? (logicalName + "id");

                if (ProtectedSystemTables.CheckRecordMutation(logicalName, "bulk update_only") is { } protectedBlock)
                    return McpToolResults.Error(protectedBlock.Message, protectedBlock.Hint);

                if (bypassCustomLogic && RoleGateHelper.EnsureBypassCustomLogicAllowed(orgService) is { } gateError)
                    return gateError;

                var resolvedKeyFields = ResolveBatchKeyFields(orgService, logicalName, rawKeyFields, out var keyFieldError);
                if (keyFieldError != null)
                    return McpToolResults.Error(keyFieldError);

                var prepared = new List<PreparedUpdateItem>(elements.Length);
                var validationErrors = new List<object>();
                var seenTargets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < elements.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var el = elements[i];
                    if (el.ValueKind != JsonValueKind.Object)
                    {
                        validationErrors.Add(new { index = i, error = "Each item must be a JSON object." });
                        continue;
                    }

                    if (!TryExtractTarget(el, primaryIdAttr, resolvedKeyFields, orgService, logicalName,
                            out var recordId, out var keyAttributes, out var targetSig, out var rowVersion, out var targetError))
                    {
                        validationErrors.Add(new { index = i, error = targetError });
                        continue;
                    }

                    if (seenTargets.TryGetValue(targetSig!, out var firstIndex))
                    {
                        validationErrors.Add(new
                        {
                            index = i,
                            duplicateOfIndex = firstIndex,
                            target = targetSig,
                            error = $"Duplicate target '{targetSig}' in batch (already specified at index {firstIndex})."
                        });
                        continue;
                    }
                    seenTargets[targetSig!] = i;

                    if (!TryExtractUpdateFields(el, primaryIdAttr, resolvedKeyFields, out var fieldsElement, out var fieldsError))
                    {
                        validationErrors.Add(new { index = i, id = FormatId(recordId), error = fieldsError });
                        continue;
                    }

                    Entity entity;
                    try
                    {
                        entity = EntityParserHelper.ParseFieldsToEntity(orgService, logicalName, fieldsElement, recordId);
                        if (!recordId.HasValue && keyAttributes is { Count: > 0 })
                        {
                            foreach (var kvp in keyAttributes)
                                entity.KeyAttributes[kvp.Key] = kvp.Value;
                        }
                        if (!string.IsNullOrEmpty(rowVersion))
                            entity.RowVersion = rowVersion;
                    }
                    catch (Exception ex)
                    {
                        validationErrors.Add(new { index = i, id = FormatId(recordId), error = ex.Message });
                        continue;
                    }

                    if (entity.Attributes.Count == 0)
                    {
                        validationErrors.Add(new { index = i, id = FormatId(recordId), error = "No updatable fields were parsed for this item." });
                        continue;
                    }

                    var updateRequest = new UpdateRequest { Target = entity };
                    if (!string.IsNullOrEmpty(rowVersion))
                        updateRequest.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
                    if (bypassCustomLogic)
                        updateRequest.Parameters["BypassBusinessLogicExecution"] = BypassBusinessLogicValue;

                    prepared.Add(new PreparedUpdateItem(
                        i,
                        recordId,
                        keyAttributes,
                        rowVersion,
                        entity.Attributes.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray(),
                        updateRequest));
                }

                if (validationErrors.Count > 0)
                {
                    return McpToolResults.Error(
                        $"Bulk update_only validation failed for {validationErrors.Count} of {elements.Length} item(s). No records were updated.",
                        "Fix the invalid or duplicate items and retry. update_only never creates missing records.",
                        new
                        {
                            action,
                            entity = logicalName,
                            total = elements.Length,
                            executed = false,
                            validationErrors
                        });
                }

                if (isDryRun)
                {
                    return McpToolResults.DryRun(
                        $"DRY-RUN preview: would partial-update {prepared.Count} '{logicalName}' record(s) via UpdateRequest (never creates missing records; continue_on_error={continueOnError}).",
                        new
                        {
                            action,
                            status = "not_executed",
                            dryRun = true,
                            executed = false,
                            entity = logicalName,
                            total = prepared.Count,
                            continueOnError,
                            atomicRollback = false,
                            nonAtomicNotice = NonAtomicNotice,
                            bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                            items = prepared.Select(p => new
                            {
                                index = p.Index,
                                status = "planned",
                                id = FormatId(p.RecordId),
                                keys = FormatKeys(p.Keys),
                                fields = p.Fields,
                                rowVersion = p.RowVersion,
                                concurrencyBehavior = p.Request.ConcurrencyBehavior.ToString()
                            }).ToArray()
                        });
                }

                var confirmMessage =
                    $"Update {prepared.Count} '{logicalName}' record(s) in {connection.EnvFolderName} via bulk update_only?\n" +
                    $"• Uses UpdateRequest only (missing records fail instead of being created).\n" +
                    $"• continue_on_error={continueOnError} (non-atomic; no rollback of succeeded rows).";
                var confirmation = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmBulkUpdate",
                    "Yes, update these records",
                    cancellationToken,
                    connection.Context.BypassElicitation,
                    actionDescription: $"Bulk update_only {prepared.Count} '{logicalName}' record(s)").ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                {
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Bulk update_only on {prepared.Count} '{logicalName}' record(s)",
                        new
                        {
                            action,
                            entity = logicalName,
                            total = prepared.Count,
                            succeeded = 0,
                            failed = 0
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();
                var batchRequest = BuildExecuteMultiple(prepared.Select(p => (OrganizationRequest)p.Request), continueOnError);
                var batchResponse = (ExecuteMultipleResponse)DataverseMutationExecutor.Execute(connection.Context, orgService, batchRequest);

                var byRequestIndex = IndexResponses(batchResponse);
                var itemResults = new List<object>(prepared.Count);
                var succeeded = 0;
                var failed = 0;
                var notExecuted = 0;

                for (var reqIdx = 0; reqIdx < prepared.Count; reqIdx++)
                {
                    var item = prepared[reqIdx];
                    if (byRequestIndex.TryGetValue(reqIdx, out var respItem))
                    {
                        if (respItem.Fault != null)
                        {
                            failed++;
                            itemResults.Add(new
                            {
                                index = item.Index,
                                status = "error",
                                id = FormatId(item.RecordId),
                                keys = FormatKeys(item.Keys),
                                fields = item.Fields,
                                rowVersion = item.RowVersion,
                                error = FormatFault(respItem.Fault)
                            });
                        }
                        else
                        {
                            succeeded++;
                            itemResults.Add(new
                            {
                                index = item.Index,
                                status = "updated",
                                id = FormatId(item.RecordId),
                                keys = FormatKeys(item.Keys),
                                fields = item.Fields,
                                rowVersion = item.RowVersion
                            });
                        }
                    }
                    else
                    {
                        notExecuted++;
                        itemResults.Add(new
                        {
                            index = item.Index,
                            status = "not_executed",
                            id = FormatId(item.RecordId),
                            keys = FormatKeys(item.Keys),
                            fields = item.Fields,
                            rowVersion = item.RowVersion,
                            error = continueOnError
                                ? "No response returned by Dataverse for this item."
                                : "Skipped because continue_on_error=false and an earlier item failed."
                        });
                    }
                }

                var overallStatus = ComputeBatchStatus(succeeded, failed, notExecuted);
                var summary = $"Bulk update_only on '{logicalName}': {succeeded} updated, {failed} failed" +
                              (notExecuted > 0 ? $", {notExecuted} not_executed" : "") +
                              $" of {prepared.Count} (continue_on_error={continueOnError}, non-atomic).";
                var structured = new
                {
                    action,
                    status = overallStatus,
                    entity = logicalName,
                    total = prepared.Count,
                    succeeded,
                    failed,
                    notExecuted,
                    continueOnError,
                    atomicRollback = false,
                    nonAtomicNotice = NonAtomicNotice,
                    bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                    items = itemResults
                };

                return FormatBatchCallToolResult(overallStatus, summary, structured);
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

        // ── L442.3: set_state ───────────────────────────────────────────────

        internal static Task<CallToolResult> SetStateAsync(
            ConnectionBundle connection,
            McpServer? server,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken) =>
            SetStateAsync(connection, entityName, payload, InteractiveConfirmation.FormHandler(server), cancellationToken);

        internal static async Task<CallToolResult> SetStateAsync(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            const string action = "set_state";
            const string toolLabel = "manage_data(resource='bulk', action='set_state')";
            try
            {
                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error("entity_name is required for bulk set_state.");

                if (!TryReadItemsArray(payload, allowItemsKey: false, out var elements, out var arrayError))
                    return McpToolResults.Error(arrayError!);

                var continueOnError = payload.GetBool("continue_on_error", true);
                var bypassCustomLogic = payload.GetBool("bypass_custom_logic", false);
                var isDryRun = connection.Options.DryRun || connection.Context.MutationsBlocked || payload.GetBool("dry_run", false);

                if (!TryParseKeyFields(payload, out var rawKeyFields))
                    return McpToolResults.Error(
                        "payload.key_fields must be a comma-separated list or a JSON array of field names.");

                var orgService = connection.OrgService;
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), toolLabel, out var catalog);
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{entityName.Trim()}' was not found.");

                EntityParserHelper.SeedTargetEntities(orgService, catalog);
                var logicalName = resolved.Value.LogicalName;
                var primaryIdAttr = resolved.Value.PrimaryIdAttribute ?? (logicalName + "id");

                if (ProtectedSystemTables.CheckRecordMutation(logicalName, "bulk set_state") is { } protectedBlock)
                    return McpToolResults.Error(protectedBlock.Message, protectedBlock.Hint);

                if (bypassCustomLogic && RoleGateHelper.EnsureBypassCustomLogicAllowed(orgService) is { } gateError)
                    return gateError;

                var resolvedKeyFields = ResolveBatchKeyFields(orgService, logicalName, rawKeyFields, out var keyFieldError);
                if (keyFieldError != null)
                    return McpToolResults.Error(keyFieldError);

                // Optional metadata validation when StateAttributeMetadata / StatusAttributeMetadata options are present.
                var stateMeta = TryFindAttribute(orgService, logicalName, "statecode") as StateAttributeMetadata;
                var statusMeta = TryFindAttribute(orgService, logicalName, "statuscode") as StatusAttributeMetadata;
                var stateOptions = stateMeta?.OptionSet?.Options?.OfType<StateOptionMetadata>()
                    .Where(o => o.Value.HasValue).ToDictionary(o => o.Value!.Value);
                var statusOptions = statusMeta?.OptionSet?.Options?.OfType<StatusOptionMetadata>()
                    .Where(o => o.Value.HasValue).ToDictionary(o => o.Value!.Value);

                var prepared = new List<PreparedSetStateItem>(elements.Length);
                var validationErrors = new List<object>();
                var seenTargets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < elements.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var el = elements[i];
                    if (el.ValueKind != JsonValueKind.Object)
                    {
                        validationErrors.Add(new { index = i, error = "Each item must be a JSON object." });
                        continue;
                    }

                    if (!TryExtractTarget(el, primaryIdAttr, resolvedKeyFields, orgService, logicalName,
                            out var recordId, out var keyAttributes, out var targetSig, out var rowVersion, out var targetError))
                    {
                        validationErrors.Add(new { index = i, error = targetError });
                        continue;
                    }

                    if (seenTargets.TryGetValue(targetSig!, out var firstIndex))
                    {
                        validationErrors.Add(new
                        {
                            index = i,
                            duplicateOfIndex = firstIndex,
                            target = targetSig,
                            error = $"Duplicate target '{targetSig}' in batch (already specified at index {firstIndex})."
                        });
                        continue;
                    }
                    seenTargets[targetSig!] = i;

                    if (!TryGetRequiredIntProperty(el, out var stateCode, out var stateErr, "statecode", "state"))
                    {
                        validationErrors.Add(new { index = i, id = FormatId(recordId), error = stateErr });
                        continue;
                    }
                    if (stateCode < 0)
                    {
                        validationErrors.Add(new { index = i, id = FormatId(recordId), error = $"Invalid statecode {stateCode}: must be a non-negative integer." });
                        continue;
                    }
                    if (stateOptions is { Count: > 0 } && !stateOptions.ContainsKey(stateCode))
                    {
                        validationErrors.Add(new { index = i, id = FormatId(recordId), error = $"Invalid statecode {stateCode} for '{logicalName}'." });
                        continue;
                    }

                    if (!TryGetOptionalIntProperty(el, out var statusCode, out var statusErr, "statuscode", "status"))
                    {
                        validationErrors.Add(new { index = i, id = FormatId(recordId), error = statusErr });
                        continue;
                    }
                    if (statusCode.HasValue)
                    {
                        if (statusCode.Value < 1)
                        {
                            validationErrors.Add(new { index = i, id = FormatId(recordId), error = $"Invalid statuscode {statusCode.Value}: must be a positive integer." });
                            continue;
                        }
                        if (statusOptions is { Count: > 0 })
                        {
                            if (!statusOptions.TryGetValue(statusCode.Value, out var statusOpt))
                            {
                                validationErrors.Add(new { index = i, id = FormatId(recordId), error = $"Invalid statuscode {statusCode.Value} for '{logicalName}'." });
                                continue;
                            }
                            if (statusOpt.State.HasValue && statusOpt.State.Value != stateCode)
                            {
                                validationErrors.Add(new
                                {
                                    index = i,
                                    id = FormatId(recordId),
                                    error = $"statuscode {statusCode.Value} belongs to statecode {statusOpt.State.Value}, not {stateCode}."
                                });
                                continue;
                            }
                        }
                    }

                    // Build UpdateRequest containing ONLY statecode (and optional statuscode).
                    var entity = recordId.HasValue
                        ? new Entity(logicalName, recordId.Value)
                        : new Entity(logicalName);
                    if (!recordId.HasValue && keyAttributes is { Count: > 0 })
                    {
                        foreach (var kvp in keyAttributes)
                            entity.KeyAttributes[kvp.Key] = kvp.Value;
                    }
                    entity["statecode"] = new OptionSetValue(stateCode);
                    if (statusCode.HasValue)
                        entity["statuscode"] = new OptionSetValue(statusCode.Value);
                    if (!string.IsNullOrEmpty(rowVersion))
                        entity.RowVersion = rowVersion;

                    var updateRequest = new UpdateRequest { Target = entity };
                    if (!string.IsNullOrEmpty(rowVersion))
                        updateRequest.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
                    if (bypassCustomLogic)
                        updateRequest.Parameters["BypassBusinessLogicExecution"] = BypassBusinessLogicValue;

                    prepared.Add(new PreparedSetStateItem(i, recordId, keyAttributes, stateCode, statusCode, rowVersion, updateRequest));
                }

                if (validationErrors.Count > 0)
                {
                    return McpToolResults.Error(
                        $"Bulk set_state validation failed for {validationErrors.Count} of {elements.Length} item(s). No records were updated.",
                        "Provide valid id/key, non-negative integer statecode, and optional valid positive integer statuscode for each item.",
                        new
                        {
                            action,
                            entity = logicalName,
                            total = elements.Length,
                            executed = false,
                            validationErrors
                        });
                }

                if (isDryRun)
                {
                    return McpToolResults.DryRun(
                        $"DRY-RUN preview: would set state on {prepared.Count} '{logicalName}' record(s) via UpdateRequest (continue_on_error={continueOnError}, non-atomic).",
                        new
                        {
                            action,
                            status = "not_executed",
                            dryRun = true,
                            executed = false,
                            entity = logicalName,
                            total = prepared.Count,
                            continueOnError,
                            atomicRollback = false,
                            nonAtomicNotice = NonAtomicNotice,
                            distinctFromUpsertStateUpdate = true,
                            bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                            items = prepared.Select(p => new
                            {
                                index = p.Index,
                                status = "planned",
                                id = FormatId(p.RecordId),
                                keys = FormatKeys(p.Keys),
                                statecode = p.StateCode,
                                statuscode = p.StatusCode,
                                rowVersion = p.RowVersion
                            }).ToArray()
                        });
                }

                var confirmMessage =
                    $"Change state/status on {prepared.Count} '{logicalName}' record(s) in {connection.EnvFolderName}?\n" +
                    $"• Sends UpdateRequest with only statecode/statuscode via ExecuteMultiple.\n" +
                    $"• continue_on_error={continueOnError} (non-atomic; succeeded rows are not rolled back on partial failure).";
                var confirmation = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmBulkSetState",
                    "Yes, change record states",
                    cancellationToken,
                    connection.Context.BypassElicitation,
                    actionDescription: $"Bulk set_state on {prepared.Count} '{logicalName}' record(s)").ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                {
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Bulk set_state on {prepared.Count} '{logicalName}' record(s)",
                        new
                        {
                            action,
                            entity = logicalName,
                            total = prepared.Count,
                            succeeded = 0,
                            failed = 0
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();
                var batchRequest = BuildExecuteMultiple(prepared.Select(p => (OrganizationRequest)p.Request), continueOnError);
                var batchResponse = (ExecuteMultipleResponse)DataverseMutationExecutor.Execute(connection.Context, orgService, batchRequest);

                var byRequestIndex = IndexResponses(batchResponse);
                var itemResults = new List<object>(prepared.Count);
                var succeeded = 0;
                var failed = 0;
                var notExecuted = 0;

                for (var reqIdx = 0; reqIdx < prepared.Count; reqIdx++)
                {
                    var item = prepared[reqIdx];
                    if (byRequestIndex.TryGetValue(reqIdx, out var respItem))
                    {
                        if (respItem.Fault != null)
                        {
                            failed++;
                            itemResults.Add(new
                            {
                                index = item.Index,
                                requestIndex = reqIdx,
                                status = "error",
                                id = FormatId(item.RecordId),
                                keys = FormatKeys(item.Keys),
                                statecode = item.StateCode,
                                statuscode = item.StatusCode,
                                error = FormatFault(respItem.Fault)
                            });
                        }
                        else
                        {
                            succeeded++;
                            itemResults.Add(new
                            {
                                index = item.Index,
                                requestIndex = reqIdx,
                                status = "updated",
                                id = FormatId(item.RecordId),
                                keys = FormatKeys(item.Keys),
                                statecode = item.StateCode,
                                statuscode = item.StatusCode
                            });
                        }
                    }
                    else
                    {
                        notExecuted++;
                        itemResults.Add(new
                        {
                            index = item.Index,
                            requestIndex = reqIdx,
                            status = "not_executed",
                            id = FormatId(item.RecordId),
                            keys = FormatKeys(item.Keys),
                            statecode = item.StateCode,
                            statuscode = item.StatusCode,
                            error = continueOnError
                                ? "No response returned by Dataverse for this item."
                                : "Skipped because continue_on_error=false and an earlier item failed."
                        });
                    }
                }

                var overallStatus = ComputeBatchStatus(succeeded, failed, notExecuted);
                var summary = $"Bulk set_state on '{logicalName}': {succeeded} updated, {failed} failed" +
                              (notExecuted > 0 ? $", {notExecuted} not_executed" : "") +
                              $" of {prepared.Count} (continue_on_error={continueOnError}, non-atomic, no rollback).";
                var structured = new
                {
                    action,
                    status = overallStatus,
                    entity = logicalName,
                    total = prepared.Count,
                    succeeded,
                    failed,
                    notExecuted,
                    continueOnError,
                    atomicRollback = false,
                    nonAtomicNotice = NonAtomicNotice,
                    distinctFromUpsertStateUpdate = true,
                    bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                    items = itemResults
                };

                return FormatBatchCallToolResult(overallStatus, summary, structured);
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

        // ── L442.3: assign ──────────────────────────────────────────────────

        internal static Task<CallToolResult> AssignAsync(
            ConnectionBundle connection,
            McpServer? server,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken) =>
            AssignAsync(connection, entityName, payload, InteractiveConfirmation.FormHandler(server), cancellationToken);

        internal static async Task<CallToolResult> AssignAsync(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            const string action = "assign";
            const string toolLabel = "manage_data(resource='bulk', action='assign')";
            try
            {
                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error("entity_name is required for bulk assign.");

                if (!TryReadItemsArray(payload, allowItemsKey: false, out var elements, out var arrayError))
                    return McpToolResults.Error(arrayError!);

                var continueOnError = payload.GetBool("continue_on_error", true);
                var bypassCustomLogic = payload.GetBool("bypass_custom_logic", false);
                var isDryRun = connection.Options.DryRun || connection.Context.MutationsBlocked || payload.GetBool("dry_run", false);

                var defaultOwnerIdRaw = payload.GetNullableString("owner_id");
                var defaultOwnerTypeRaw = payload.GetNullableString("owner_type");

                if (!TryParseKeyFields(payload, out var rawKeyFields))
                    return McpToolResults.Error(
                        "payload.key_fields must be a comma-separated list or a JSON array of field names.");

                var orgService = connection.OrgService;
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), toolLabel, out var catalog);
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{entityName.Trim()}' was not found.");

                EntityParserHelper.SeedTargetEntities(orgService, catalog);
                var logicalName = resolved.Value.LogicalName;
                var primaryIdAttr = resolved.Value.PrimaryIdAttribute ?? (logicalName + "id");

                if (ProtectedSystemTables.CheckRecordMutation(logicalName, "bulk assign") is { } protectedBlock)
                    return McpToolResults.Error(protectedBlock.Message, protectedBlock.Hint);

                if (bypassCustomLogic && RoleGateHelper.EnsureBypassCustomLogicAllowed(orgService) is { } gateError)
                    return gateError;

                var resolvedKeyFields = ResolveBatchKeyFields(orgService, logicalName, rawKeyFields, out var keyFieldError);
                if (keyFieldError != null)
                    return McpToolResults.Error(keyFieldError);

                var prepared = new List<PreparedAssignItem>(elements.Length);
                var validationErrors = new List<object>();
                var seenTargets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < elements.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var el = elements[i];
                    if (el.ValueKind != JsonValueKind.Object)
                    {
                        validationErrors.Add(new { index = i, error = "Each item must be a JSON object." });
                        continue;
                    }

                    if (!TryExtractTarget(el, primaryIdAttr, resolvedKeyFields, orgService, logicalName,
                            out var recordId, out var keyAttributes, out var targetSig, out var rowVersion, out var targetError))
                    {
                        validationErrors.Add(new { index = i, error = targetError });
                        continue;
                    }

                    if (seenTargets.TryGetValue(targetSig!, out var firstIndex))
                    {
                        validationErrors.Add(new
                        {
                            index = i,
                            duplicateOfIndex = firstIndex,
                            target = targetSig,
                            error = $"Duplicate target '{targetSig}' in batch (already specified at index {firstIndex})."
                        });
                        continue;
                    }
                    seenTargets[targetSig!] = i;

                    var rawOwnerId = GetStringProperty(el, "owner_id", "ownerId") ?? defaultOwnerIdRaw;
                    if (!Guid.TryParse(rawOwnerId?.Trim(), out var ownerId) || ownerId == Guid.Empty)
                    {
                        validationErrors.Add(new
                        {
                            index = i,
                            id = FormatId(recordId),
                            error = "owner_id must be a valid non-empty GUID."
                        });
                        continue;
                    }

                    var rawOwnerType = (GetStringProperty(el, "owner_type", "ownerType") ?? defaultOwnerTypeRaw)?.Trim().ToLowerInvariant();
                    if (rawOwnerType is not ("systemuser" or "team"))
                    {
                        validationErrors.Add(new
                        {
                            index = i,
                            id = FormatId(recordId),
                            error = $"Invalid owner_type '{rawOwnerType ?? ""}'. Must be 'systemuser' or 'team'."
                        });
                        continue;
                    }

                    // Build UpdateRequest containing ONLY ownerid.
                    var entity = recordId.HasValue
                        ? new Entity(logicalName, recordId.Value)
                        : new Entity(logicalName);
                    if (!recordId.HasValue && keyAttributes is { Count: > 0 })
                    {
                        foreach (var kvp in keyAttributes)
                            entity.KeyAttributes[kvp.Key] = kvp.Value;
                    }
                    entity["ownerid"] = new EntityReference(rawOwnerType, ownerId);
                    if (!string.IsNullOrEmpty(rowVersion))
                        entity.RowVersion = rowVersion;

                    var updateRequest = new UpdateRequest { Target = entity };
                    if (!string.IsNullOrEmpty(rowVersion))
                        updateRequest.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
                    if (bypassCustomLogic)
                        updateRequest.Parameters["BypassBusinessLogicExecution"] = BypassBusinessLogicValue;

                    prepared.Add(new PreparedAssignItem(i, recordId, keyAttributes, ownerId, rawOwnerType, rowVersion, updateRequest));
                }

                if (validationErrors.Count > 0)
                {
                    return McpToolResults.Error(
                        $"Bulk assign validation failed for {validationErrors.Count} of {elements.Length} item(s). No records were reassigned.",
                        "Provide valid id/key, non-empty owner_id GUID, and owner_type ('systemuser' or 'team') for each item.",
                        new
                        {
                            action,
                            entity = logicalName,
                            total = elements.Length,
                            executed = false,
                            validationErrors
                        });
                }

                if (isDryRun)
                {
                    return McpToolResults.DryRun(
                        $"DRY-RUN preview: would assign {prepared.Count} '{logicalName}' record(s) via UpdateRequest (continue_on_error={continueOnError}, non-atomic).",
                        new
                        {
                            action,
                            status = "not_executed",
                            dryRun = true,
                            executed = false,
                            entity = logicalName,
                            total = prepared.Count,
                            continueOnError,
                            atomicRollback = false,
                            nonAtomicNotice = NonAtomicNotice,
                            bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                            items = prepared.Select(p => new
                            {
                                index = p.Index,
                                status = "planned",
                                id = FormatId(p.RecordId),
                                keys = FormatKeys(p.Keys),
                                ownerId = p.OwnerId.ToString("D"),
                                ownerType = p.OwnerType,
                                rowVersion = p.RowVersion
                            }).ToArray()
                        });
                }

                var confirmMessage =
                    $"Reassign owner on {prepared.Count} '{logicalName}' record(s) in {connection.EnvFolderName}?\n" +
                    $"• Sends UpdateRequest with only ownerid via ExecuteMultiple.\n" +
                    $"• continue_on_error={continueOnError} (non-atomic; succeeded rows are not rolled back on partial failure).";
                var confirmation = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmBulkAssign",
                    "Yes, reassign these records",
                    cancellationToken,
                    connection.Context.BypassElicitation,
                    actionDescription: $"Bulk assign on {prepared.Count} '{logicalName}' record(s)").ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                {
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Bulk assign on {prepared.Count} '{logicalName}' record(s)",
                        new
                        {
                            action,
                            entity = logicalName,
                            total = prepared.Count,
                            succeeded = 0,
                            failed = 0
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();
                var batchRequest = BuildExecuteMultiple(prepared.Select(p => (OrganizationRequest)p.Request), continueOnError);
                var batchResponse = (ExecuteMultipleResponse)DataverseMutationExecutor.Execute(connection.Context, orgService, batchRequest);

                var byRequestIndex = IndexResponses(batchResponse);
                var itemResults = new List<object>(prepared.Count);
                var succeeded = 0;
                var failed = 0;
                var notExecuted = 0;

                for (var reqIdx = 0; reqIdx < prepared.Count; reqIdx++)
                {
                    var item = prepared[reqIdx];
                    if (byRequestIndex.TryGetValue(reqIdx, out var respItem))
                    {
                        if (respItem.Fault != null)
                        {
                            failed++;
                            itemResults.Add(new
                            {
                                index = item.Index,
                                requestIndex = reqIdx,
                                status = "error",
                                id = FormatId(item.RecordId),
                                keys = FormatKeys(item.Keys),
                                ownerId = item.OwnerId.ToString("D"),
                                ownerType = item.OwnerType,
                                error = FormatFault(respItem.Fault)
                            });
                        }
                        else
                        {
                            succeeded++;
                            itemResults.Add(new
                            {
                                index = item.Index,
                                requestIndex = reqIdx,
                                status = "assigned",
                                id = FormatId(item.RecordId),
                                keys = FormatKeys(item.Keys),
                                ownerId = item.OwnerId.ToString("D"),
                                ownerType = item.OwnerType
                            });
                        }
                    }
                    else
                    {
                        notExecuted++;
                        itemResults.Add(new
                        {
                            index = item.Index,
                            requestIndex = reqIdx,
                            status = "not_executed",
                            id = FormatId(item.RecordId),
                            keys = FormatKeys(item.Keys),
                            ownerId = item.OwnerId.ToString("D"),
                            ownerType = item.OwnerType,
                            error = continueOnError
                                ? "No response returned by Dataverse for this item."
                                : "Skipped because continue_on_error=false and an earlier item failed."
                        });
                    }
                }

                var overallStatus = ComputeBatchStatus(succeeded, failed, notExecuted);
                var summary = $"Bulk assign on '{logicalName}': {succeeded} assigned, {failed} failed" +
                              (notExecuted > 0 ? $", {notExecuted} not_executed" : "") +
                              $" of {prepared.Count} (continue_on_error={continueOnError}, non-atomic, no rollback).";
                var structured = new
                {
                    action,
                    status = overallStatus,
                    entity = logicalName,
                    total = prepared.Count,
                    succeeded,
                    failed,
                    notExecuted,
                    continueOnError,
                    atomicRollback = false,
                    nonAtomicNotice = NonAtomicNotice,
                    bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                    items = itemResults
                };

                return FormatBatchCallToolResult(overallStatus, summary, structured);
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

        // ── L442.2: associate & disassociate ────────────────────────────────

        internal static Task<CallToolResult> AssociateAsync(
            ConnectionBundle connection,
            McpServer? server,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken) =>
            AssociateAsync(connection, entityName, payload, InteractiveConfirmation.FormHandler(server), cancellationToken);

        internal static Task<CallToolResult> AssociateAsync(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken) =>
            ExecuteAssociationBatchAsync(connection, entityName, payload, isAssociate: true, askUser, cancellationToken);

        internal static Task<CallToolResult> DisassociateAsync(
            ConnectionBundle connection,
            McpServer? server,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken) =>
            DisassociateAsync(connection, entityName, payload, InteractiveConfirmation.FormHandler(server), cancellationToken);

        internal static Task<CallToolResult> DisassociateAsync(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken) =>
            ExecuteAssociationBatchAsync(connection, entityName, payload, isAssociate: false, askUser, cancellationToken);

        private static async Task<CallToolResult> ExecuteAssociationBatchAsync(
            ConnectionBundle connection,
            string? defaultEntityName,
            McpPayload payload,
            bool isAssociate,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var action = isAssociate ? "associate" : "disassociate";
            var toolLabel = $"manage_data(resource='bulk', action='{action}')";
            try
            {
                if (!TryReadItemsArray(payload, allowItemsKey: true, out var elements, out var arrayError))
                    return McpToolResults.Error(arrayError!);

                var continueOnError = payload.GetBool("continue_on_error", true);
                var bypassCustomLogic = payload.GetBool("bypass_custom_logic", false);
                var isDryRun = connection.Options.DryRun || connection.Context.MutationsBlocked || payload.GetBool("dry_run", false);

                var batchRelationship = payload.GetNullableString("relationship")?.Trim();
                var batchRelatedEntity = payload.GetNullableString("related_entity")?.Trim();
                var batchRoleRaw = payload.GetNullableString("primary_entity_role")?.Trim();

                var orgService = connection.OrgService;
                if (bypassCustomLogic && RoleGateHelper.EnsureBypassCustomLogicAllowed(orgService) is { } gateError)
                    return gateError;

                var resolvedEntityCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string? ResolveCachedEntity(string rawName, out string? resolveError)
                {
                    var key = rawName.Trim();
                    if (resolvedEntityCache.TryGetValue(key, out var cached))
                    {
                        resolveError = null;
                        return cached;
                    }
                    var res = DisplayNameFirstResolver.ResolveEntity(orgService, key, toolLabel);
                    if (!res.IsSuccess)
                    {
                        resolveError = res.Error ?? $"Table '{key}' was not found.";
                        return null;
                    }
                    resolvedEntityCache[key] = res.Value.LogicalName;
                    resolveError = null;
                    return res.Value.LogicalName;
                }

                var prepared = new List<PreparedAssociationItem>(elements.Length);
                var validationErrors = new List<object>();

                for (var i = 0; i < elements.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var el = elements[i];
                    if (el.ValueKind != JsonValueKind.Object)
                    {
                        validationErrors.Add(new { index = i, error = "Each item must be a JSON object." });
                        continue;
                    }

                    var rawEntity = GetStringProperty(el, "entity", "entity_name", "entityName") ?? defaultEntityName?.Trim();
                    if (string.IsNullOrWhiteSpace(rawEntity))
                    {
                        validationErrors.Add(new { index = i, error = "entity (or top-level entity_name) is required." });
                        continue;
                    }

                    var rawId = GetStringProperty(el, "id", "record_id", "recordId");
                    if (!Guid.TryParse(rawId?.Trim(), out var targetId) || targetId == Guid.Empty)
                    {
                        validationErrors.Add(new { index = i, error = "id must be a valid non-empty GUID." });
                        continue;
                    }

                    var relationshipName = (GetStringProperty(el, "relationship", "relationship_name", "relationshipName") ?? batchRelationship)?.Trim();
                    if (string.IsNullOrWhiteSpace(relationshipName))
                    {
                        validationErrors.Add(new { index = i, id = targetId.ToString("D"), error = "relationship schema name is required." });
                        continue;
                    }

                    var rawRelatedEntity = (GetStringProperty(el, "related_entity", "related_entity_name", "relatedEntity") ?? batchRelatedEntity)?.Trim();
                    if (string.IsNullOrWhiteSpace(rawRelatedEntity))
                    {
                        validationErrors.Add(new { index = i, id = targetId.ToString("D"), error = "related_entity is required." });
                        continue;
                    }

                    if (!TryExtractRelatedIds(el, out var relatedIds, out var relatedIdsError))
                    {
                        validationErrors.Add(new { index = i, id = targetId.ToString("D"), error = relatedIdsError });
                        continue;
                    }

                    var roleRaw = (GetStringProperty(el, "primary_entity_role", "primaryEntityRole") ?? batchRoleRaw)?.Trim();
                    EntityRole? primaryEntityRole = null;
                    if (!string.IsNullOrWhiteSpace(roleRaw))
                    {
                        if (string.Equals(roleRaw, "Referencing", StringComparison.OrdinalIgnoreCase))
                            primaryEntityRole = EntityRole.Referencing;
                        else if (string.Equals(roleRaw, "Referenced", StringComparison.OrdinalIgnoreCase))
                            primaryEntityRole = EntityRole.Referenced;
                        else
                        {
                            validationErrors.Add(new
                            {
                                index = i,
                                id = targetId.ToString("D"),
                                error = $"Invalid primary_entity_role '{roleRaw}'. Must be 'Referencing' or 'Referenced'."
                            });
                            continue;
                        }
                    }

                    var entityLogical = ResolveCachedEntity(rawEntity, out var entityResolveErr);
                    if (entityLogical == null)
                    {
                        validationErrors.Add(new { index = i, id = targetId.ToString("D"), error = entityResolveErr });
                        continue;
                    }

                    var relatedLogical = ResolveCachedEntity(rawRelatedEntity, out var relatedResolveErr);
                    if (relatedLogical == null)
                    {
                        validationErrors.Add(new { index = i, id = targetId.ToString("D"), error = relatedResolveErr });
                        continue;
                    }

                    // Check ProtectedSystemTables on BOTH sides before any write.
                    if (ProtectedSystemTables.CheckRecordMutation(entityLogical, $"bulk {action}") is { } leftProtected)
                        return McpToolResults.Error(leftProtected.Message, leftProtected.Hint);
                    if (ProtectedSystemTables.CheckRecordMutation(relatedLogical, $"bulk {action}") is { } rightProtected)
                        return McpToolResults.Error(rightProtected.Message, rightProtected.Hint);
                    if (ProtectedSystemTables.CheckUserSettingsRelationship(entityLogical, relatedLogical, $"bulk {action}") is { } userSettingsProtected)
                        return McpToolResults.Error(userSettingsProtected.Message, userSettingsProtected.Hint);

                    var relationship = new Relationship(relationshipName);
                    if (primaryEntityRole.HasValue)
                        relationship.PrimaryEntityRole = primaryEntityRole.Value;

                    var relatedRefs = new EntityReferenceCollection(
                        relatedIds.Select(rid => new EntityReference(relatedLogical, rid)).ToList());

                    OrganizationRequest request = isAssociate
                        ? new AssociateRequest
                        {
                            Target = new EntityReference(entityLogical, targetId),
                            Relationship = relationship,
                            RelatedEntities = relatedRefs
                        }
                        : new DisassociateRequest
                        {
                            Target = new EntityReference(entityLogical, targetId),
                            Relationship = relationship,
                            RelatedEntities = relatedRefs
                        };

                    if (bypassCustomLogic)
                        request.Parameters["BypassBusinessLogicExecution"] = BypassBusinessLogicValue;

                    prepared.Add(new PreparedAssociationItem(
                        i,
                        entityLogical,
                        targetId,
                        relationshipName,
                        primaryEntityRole,
                        relatedLogical,
                        relatedIds,
                        request));
                }

                if (validationErrors.Count > 0)
                {
                    return McpToolResults.Error(
                        $"Bulk {action} validation failed for {validationErrors.Count} of {elements.Length} item(s). No relationships were modified.",
                        "Provide valid entity, id, relationship, related_entity, and related_id/related_ids for each item.",
                        new
                        {
                            action,
                            total = elements.Length,
                            executed = false,
                            validationErrors
                        });
                }

                if (isDryRun)
                {
                    return McpToolResults.DryRun(
                        $"DRY-RUN preview: would {action} {prepared.Count} relationship link item(s) via {(isAssociate ? nameof(AssociateRequest) : nameof(DisassociateRequest))} (continue_on_error={continueOnError}).",
                        new
                        {
                            action,
                            status = "not_executed",
                            dryRun = true,
                            executed = false,
                            total = prepared.Count,
                            continueOnError,
                            atomicRollback = false,
                            nonAtomicNotice = NonAtomicNotice,
                            bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                            items = prepared.Select(p => new
                            {
                                index = p.Index,
                                status = "planned",
                                entity = p.EntityLogical,
                                id = p.TargetId.ToString("D"),
                                relationship = p.Relationship,
                                primaryEntityRole = p.PrimaryEntityRole?.ToString(),
                                relatedEntity = p.RelatedEntityLogical,
                                relatedIds = p.RelatedIds.Select(g => g.ToString("D")).ToArray()
                            }).ToArray()
                        });
                }

                var confirmMessage =
                    $"{(isAssociate ? "Associate" : "Disassociate")} {prepared.Count} relationship item(s) in {connection.EnvFolderName}?\n" +
                    $"• continue_on_error={continueOnError} (per-row error isolation; non-atomic).";
                var confirmation = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    isAssociate ? "confirmBulkAssociate" : "confirmBulkDisassociate",
                    isAssociate ? "Yes, associate these records" : "Yes, disassociate these records",
                    cancellationToken,
                    connection.Context.BypassElicitation,
                    actionDescription: $"Bulk {action} ({prepared.Count} item(s))").ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                {
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Bulk {action} ({prepared.Count} item(s))",
                        new
                        {
                            action,
                            total = prepared.Count,
                            succeeded = 0,
                            failed = 0
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();
                var batchRequest = BuildExecuteMultiple(prepared.Select(p => p.Request), continueOnError);
                var batchResponse = (ExecuteMultipleResponse)DataverseMutationExecutor.Execute(connection.Context, orgService, batchRequest);

                var byRequestIndex = IndexResponses(batchResponse);
                var itemResults = new List<object>(prepared.Count);
                var succeeded = 0;
                var failed = 0;
                var notExecuted = 0;
                var successStatus = isAssociate ? "associated" : "disassociated";

                for (var reqIdx = 0; reqIdx < prepared.Count; reqIdx++)
                {
                    var item = prepared[reqIdx];
                    if (byRequestIndex.TryGetValue(reqIdx, out var respItem))
                    {
                        if (respItem.Fault != null)
                        {
                            failed++;
                            itemResults.Add(new
                            {
                                index = item.Index,
                                requestIndex = reqIdx,
                                status = "error",
                                entity = item.EntityLogical,
                                id = item.TargetId.ToString("D"),
                                relationship = item.Relationship,
                                primaryEntityRole = item.PrimaryEntityRole?.ToString(),
                                relatedEntity = item.RelatedEntityLogical,
                                relatedIds = item.RelatedIds.Select(g => g.ToString("D")).ToArray(),
                                error = FormatFault(respItem.Fault)
                            });
                        }
                        else
                        {
                            succeeded++;
                            itemResults.Add(new
                            {
                                index = item.Index,
                                requestIndex = reqIdx,
                                status = successStatus,
                                entity = item.EntityLogical,
                                id = item.TargetId.ToString("D"),
                                relationship = item.Relationship,
                                primaryEntityRole = item.PrimaryEntityRole?.ToString(),
                                relatedEntity = item.RelatedEntityLogical,
                                relatedIds = item.RelatedIds.Select(g => g.ToString("D")).ToArray()
                            });
                        }
                    }
                    else
                    {
                        notExecuted++;
                        itemResults.Add(new
                        {
                            index = item.Index,
                            requestIndex = reqIdx,
                            status = "not_executed",
                            entity = item.EntityLogical,
                            id = item.TargetId.ToString("D"),
                            relationship = item.Relationship,
                            primaryEntityRole = item.PrimaryEntityRole?.ToString(),
                            relatedEntity = item.RelatedEntityLogical,
                            relatedIds = item.RelatedIds.Select(g => g.ToString("D")).ToArray(),
                            error = continueOnError
                                ? "No response returned by Dataverse for this item."
                                : "Skipped because continue_on_error=false and an earlier item failed."
                        });
                    }
                }

                var overallStatus = ComputeBatchStatus(succeeded, failed, notExecuted);
                var summary = $"Bulk {action}: {succeeded} {successStatus}, {failed} failed" +
                              (notExecuted > 0 ? $", {notExecuted} not_executed" : "") +
                              $" of {prepared.Count} (continue_on_error={continueOnError}, non-atomic).";
                var structured = new
                {
                    action,
                    status = overallStatus,
                    total = prepared.Count,
                    succeeded,
                    failed,
                    notExecuted,
                    continueOnError,
                    atomicRollback = false,
                    nonAtomicNotice = NonAtomicNotice,
                    bypassCustomLogic = bypassCustomLogic ? (bool?)true : null,
                    items = itemResults
                };

                return FormatBatchCallToolResult(overallStatus, summary, structured);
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

        // ── Shared Parsing & Execution Helpers ──────────────────────────────

        private static bool TryReadItemsArray(McpPayload payload, bool allowItemsKey, out JsonElement[] elements, out string? error)
        {
            elements = [];
            error = null;

            var hasItems = allowItemsKey && payload.HasKey("items");
            var hasRecords = payload.HasKey("records");
            var hasRecordsJson = payload.HasKey("records_json");
            var suppliedCount = (hasItems ? 1 : 0) + (hasRecords ? 1 : 0) + (hasRecordsJson ? 1 : 0);

            if (suppliedCount == 0)
            {
                error = allowItemsKey
                    ? "Provide payload.items (or payload.records / payload.records_json) as a non-empty JSON array."
                    : "Provide payload.records (or payload.records_json) as a non-empty JSON array.";
                return false;
            }
            if (suppliedCount > 1)
            {
                error = "Provide only one of payload.items, payload.records, or payload.records_json.";
                return false;
            }

            var key = hasItems ? "items" : hasRecords ? "records" : "records_json";
            var rawEl = payload.GetJsonElement(key);
            if (rawEl == null)
            {
                error = $"payload.{key} cannot be null.";
                return false;
            }

            JsonElement arrayEl;
            if (rawEl.Value.ValueKind == JsonValueKind.Array)
            {
                arrayEl = rawEl.Value;
            }
            else if (rawEl.Value.ValueKind == JsonValueKind.String)
            {
                var rawText = rawEl.Value.GetString();
                if (string.IsNullOrWhiteSpace(rawText))
                {
                    error = $"payload.{key} must be a non-empty JSON array.";
                    return false;
                }
                try
                {
                    using var doc = JsonDocument.Parse(rawText);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        error = $"payload.{key} must be a JSON array.";
                        return false;
                    }
                    arrayEl = doc.RootElement.Clone();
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

            elements = arrayEl.EnumerateArray().Select(e => e.Clone()).ToArray();
            if (elements.Length == 0)
            {
                error = $"payload.{key} array is empty. Provide at least 1 item (max {MaxBatchSize}).";
                return false;
            }
            if (elements.Length > MaxBatchSize)
            {
                error = $"payload.{key} has {elements.Length} items. Maximum batch size is {MaxBatchSize}.";
                return false;
            }
            return true;
        }

        private static bool TryParseKeyFields(McpPayload payload, out List<string> keyFields)
        {
            keyFields = [];
            if (!payload.HasKey("key_fields"))
                return true;

            var el = payload.GetJsonElement("key_fields");
            if (el == null || el.Value.ValueKind == JsonValueKind.Null)
                return true;

            if (el.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in el.Value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                        return false;
                    keyFields.Add(item.GetString()!.Trim());
                }
                return keyFields.Count > 0;
            }

            if (el.Value.ValueKind == JsonValueKind.String)
            {
                var raw = el.Value.GetString()?.Trim();
                if (string.IsNullOrEmpty(raw))
                    return true;
                if (raw.StartsWith('['))
                {
                    try
                    {
                        var parsed = JsonSerializer.Deserialize<string[]>(raw);
                        if (parsed == null || parsed.Length == 0 || parsed.Any(string.IsNullOrWhiteSpace))
                            return false;
                        keyFields.AddRange(parsed.Select(s => s.Trim()));
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }
                var parts = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0)
                    return false;
                keyFields.AddRange(parts);
                return true;
            }

            return false;
        }

        private static List<string> ResolveBatchKeyFields(
            IOrganizationService orgService,
            string logicalName,
            List<string> rawKeyFields,
            out string? error)
        {
            error = null;
            var resolved = new List<string>(rawKeyFields.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in rawKeyFields)
            {
                try
                {
                    var attr = EntityParserHelper.ResolveAttribute(orgService, logicalName, field);
                    if (seen.Add(attr.LogicalName))
                        resolved.Add(attr.LogicalName);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return [];
                }
            }
            return resolved;
        }

        private static bool TryExtractTarget(
            JsonElement item,
            string primaryIdAttr,
            IReadOnlyList<string> batchKeyFields,
            IOrganizationService orgService,
            string logicalName,
            out Guid? recordId,
            out KeyAttributeCollection? keyAttributes,
            out string? targetSignature,
            out string? rowVersion,
            out string? error)
        {
            recordId = null;
            keyAttributes = null;
            targetSignature = null;
            rowVersion = null;
            error = null;

            // Optional row_version / rowVersion
            if (TryGetPropertyIgnoreCase(item, out var rvEl, "row_version", "rowVersion"))
            {
                if (rvEl.ValueKind == JsonValueKind.String)
                {
                    var s = rvEl.GetString()?.Trim();
                    if (string.IsNullOrEmpty(s))
                    {
                        error = "row_version must be a non-empty string or positive integer.";
                        return false;
                    }
                    rowVersion = s;
                }
                else if (rvEl.ValueKind == JsonValueKind.Number && rvEl.TryGetInt64(out var rvNum) && rvNum > 0)
                {
                    rowVersion = rvNum.ToString(CultureInfo.InvariantCulture);
                }
                else if (rvEl.ValueKind != JsonValueKind.Null)
                {
                    error = "row_version must be a non-empty string or positive integer.";
                    return false;
                }
            }

            // Primary GUID: 'id' or '<primaryIdAttr>'
            var hasIdProp = TryGetPropertyIgnoreCase(item, out var idEl, "id", primaryIdAttr);
            if (hasIdProp && idEl.ValueKind != JsonValueKind.Null)
            {
                if (idEl.ValueKind != JsonValueKind.String || !Guid.TryParse(idEl.GetString()?.Trim(), out var parsedId) || parsedId == Guid.Empty)
                {
                    error = $"Target id/'{primaryIdAttr}' must be a valid non-empty GUID.";
                    return false;
                }
                recordId = parsedId;
            }

            // Alternate keys: item.keys object OR batch key_fields on item
            if (TryGetPropertyIgnoreCase(item, out var keysEl, "keys") && keysEl.ValueKind != JsonValueKind.Null)
            {
                if (keysEl.ValueKind != JsonValueKind.Object)
                {
                    error = "Item 'keys' must be a JSON object of alternate key column/value pairs.";
                    return false;
                }
                var parsedKeys = new KeyAttributeCollection();
                foreach (var prop in keysEl.EnumerateObject())
                {
                    if (!TryConvertKeyValue(orgService, logicalName, prop.Name, prop.Value, out var keyLogical, out var keyVal, out var keyErr))
                    {
                        error = keyErr;
                        return false;
                    }
                    parsedKeys[keyLogical!] = keyVal!;
                }
                if (parsedKeys.Count == 0)
                {
                    error = "Item 'keys' object must contain at least one alternate key column.";
                    return false;
                }
                keyAttributes = parsedKeys;
            }
            else if (batchKeyFields.Count > 0 && !recordId.HasValue)
            {
                var parsedKeys = new KeyAttributeCollection();
                foreach (var kf in batchKeyFields)
                {
                    if (!TryGetPropertyIgnoreCase(item, out var kfVal, kf) || kfVal.ValueKind == JsonValueKind.Null)
                    {
                        error = $"Missing required alternate key field '{kf}' on item.";
                        return false;
                    }
                    if (!TryConvertKeyValue(orgService, logicalName, kf, kfVal, out var keyLogical, out var keyVal, out var keyErr))
                    {
                        error = keyErr;
                        return false;
                    }
                    parsedKeys[keyLogical!] = keyVal!;
                }
                keyAttributes = parsedKeys;
            }

            if (!recordId.HasValue && (keyAttributes == null || keyAttributes.Count == 0))
            {
                error = $"Item must specify a valid non-empty GUID ('id' or '{primaryIdAttr}') or alternate keys ('keys' / payload.key_fields).";
                return false;
            }

            targetSignature = recordId.HasValue
                ? $"id:{recordId.Value:D}"
                : "keys:" + string.Join("|", keyAttributes!
                    .OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(k => $"{k.Key.ToLowerInvariant()}={Convert.ToString(k.Value, CultureInfo.InvariantCulture)}"));

            return true;
        }

        private static bool TryConvertKeyValue(
            IOrganizationService orgService,
            string logicalName,
            string keyName,
            JsonElement value,
            out string? resolvedKeyName,
            out object? convertedValue,
            out string? error)
        {
            resolvedKeyName = null;
            convertedValue = null;
            error = null;

            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                error = $"Alternate key '{keyName}' cannot be null.";
                return false;
            }

            try
            {
                var singleFieldObj = JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { [keyName] = value });
                var parsed = EntityParserHelper.ParseFieldsToEntity(orgService, logicalName, singleFieldObj);
                var first = parsed.Attributes.FirstOrDefault();
                if (string.IsNullOrEmpty(first.Key) || first.Value == null)
                {
                    error = $"Alternate key '{keyName}' must have a non-empty value.";
                    return false;
                }
                if (first.Value is string s && string.IsNullOrWhiteSpace(s))
                {
                    error = $"Alternate key '{keyName}' must have a non-empty string value.";
                    return false;
                }
                resolvedKeyName = first.Key;
                convertedValue = first.Value;
                return true;
            }
            catch (Exception ex)
            {
                error = $"Invalid alternate key '{keyName}': {ex.Message}";
                return false;
            }
        }

        private static bool TryExtractUpdateFields(
            JsonElement item,
            string primaryIdAttr,
            IReadOnlyList<string> batchKeyFields,
            out JsonElement fieldsElement,
            out string? error)
        {
            fieldsElement = default;
            error = null;

            if (TryGetPropertyIgnoreCase(item, out var nestedFields, "fields"))
            {
                if (nestedFields.ValueKind != JsonValueKind.Object)
                {
                    error = "Item 'fields' must be a non-empty JSON object.";
                    return false;
                }
                if (!nestedFields.EnumerateObject().Any())
                {
                    error = "Item 'fields' must contain at least one field to update.";
                    return false;
                }
                fieldsElement = nestedFields;
                return true;
            }

            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "id", primaryIdAttr, "keys", "row_version", "rowVersion"
            };
            foreach (var kf in batchKeyFields)
                reserved.Add(kf);

            var flat = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in item.EnumerateObject())
            {
                if (reserved.Contains(prop.Name))
                    continue;
                flat[prop.Name] = prop.Value;
            }

            if (flat.Count == 0)
            {
                error = "No fields specified to update. Provide a 'fields' object or updatable columns on the item.";
                return false;
            }

            fieldsElement = JsonSerializer.SerializeToElement(flat);
            return true;
        }

        private static bool TryExtractRelatedIds(JsonElement item, out Guid[] relatedIds, out string? error)
        {
            relatedIds = [];
            error = null;

            var hasSingle = TryGetPropertyIgnoreCase(item, out var singleEl, "related_id", "related_record_id", "relatedId");
            var hasMany = TryGetPropertyIgnoreCase(item, out var manyEl, "related_ids", "related_record_ids", "relatedIds");

            if (!hasSingle && !hasMany)
            {
                error = "Item must specify related_id or related_ids.";
                return false;
            }
            if (hasSingle && hasMany)
            {
                error = "Specify either related_id or related_ids on an item, not both.";
                return false;
            }

            if (hasSingle)
            {
                if (singleEl.ValueKind != JsonValueKind.String || !Guid.TryParse(singleEl.GetString()?.Trim(), out var gid) || gid == Guid.Empty)
                {
                    error = "related_id must be a valid non-empty GUID.";
                    return false;
                }
                relatedIds = [gid];
                return true;
            }

            if (manyEl.ValueKind != JsonValueKind.Array)
            {
                error = "related_ids must be a non-empty array of GUID strings.";
                return false;
            }

            var list = new List<Guid>();
            var seen = new HashSet<Guid>();
            foreach (var elem in manyEl.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.String || !Guid.TryParse(elem.GetString()?.Trim(), out var gid) || gid == Guid.Empty)
                {
                    error = "related_ids must contain only valid non-empty GUID strings.";
                    return false;
                }
                if (!seen.Add(gid))
                {
                    error = $"Duplicate related_id '{gid:D}' in related_ids.";
                    return false;
                }
                list.Add(gid);
            }

            if (list.Count == 0)
            {
                error = "related_ids must contain at least one GUID.";
                return false;
            }

            relatedIds = list.ToArray();
            return true;
        }

        private static AttributeMetadata? TryFindAttribute(IOrganizationService orgService, string logicalName, string attributeName)
        {
            try
            {
                return EntityParserHelper.FindAttribute(orgService, logicalName, attributeName);
            }
            catch
            {
                return null;
            }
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

        private static ExecuteMultipleRequest BuildExecuteMultiple(IEnumerable<OrganizationRequest> requests, bool continueOnError)
        {
            var req = new ExecuteMultipleRequest
            {
                Settings = new ExecuteMultipleSettings
                {
                    ContinueOnError = continueOnError,
                    ReturnResponses = true
                },
                Requests = new OrganizationRequestCollection()
            };
            foreach (var child in requests)
                req.Requests.Add(child);
            return req;
        }

        private static Dictionary<int, ExecuteMultipleResponseItem> IndexResponses(ExecuteMultipleResponse response)
        {
            var dict = new Dictionary<int, ExecuteMultipleResponseItem>();
            if (response?.Responses == null)
                return dict;
            foreach (var item in response.Responses)
                dict[item.RequestIndex] = item;
            return dict;
        }

        private static string FormatFault(OrganizationServiceFault fault)
        {
            var message = string.IsNullOrWhiteSpace(fault.Message) ? "Dataverse fault." : fault.Message.Trim();
            if (fault.ErrorCode != 0)
                message = $"(0x{fault.ErrorCode:X8}) {message}";
            if (fault.InnerFault != null && !string.IsNullOrWhiteSpace(fault.InnerFault.Message) &&
                !message.Contains(fault.InnerFault.Message.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                message += $" | Inner: {fault.InnerFault.Message.Trim()}";
            }
            return message;
        }

        private static string ComputeBatchStatus(int succeeded, int failed, int notExecuted)
        {
            if (failed == 0 && notExecuted == 0) return "succeeded";
            if (succeeded > 0) return "partial";
            return "failed";
        }

        private static CallToolResult FormatBatchCallToolResult(string status, string summary, object structured) =>
            status switch
            {
                "succeeded" => McpToolResults.Success(summary, structured),
                "partial" => McpToolResults.Partial(summary, structured),
                _ => McpToolResults.Failed(summary, structured)
            };

        private static string? FormatId(Guid? id) => id.HasValue ? id.Value.ToString("D") : null;

        private static Dictionary<string, string?>? FormatKeys(KeyAttributeCollection? keys)
        {
            if (keys == null || keys.Count == 0)
                return null;
            return keys.ToDictionary(
                k => k.Key,
                k => Convert.ToString(k.Value, CultureInfo.InvariantCulture),
                StringComparer.OrdinalIgnoreCase);
        }

        private sealed record PreparedUpdateItem(
            int Index,
            Guid? RecordId,
            KeyAttributeCollection? Keys,
            string? RowVersion,
            string[] Fields,
            UpdateRequest Request);

        private sealed record PreparedSetStateItem(
            int Index,
            Guid? RecordId,
            KeyAttributeCollection? Keys,
            int StateCode,
            int? StatusCode,
            string? RowVersion,
            UpdateRequest Request);

        private sealed record PreparedAssignItem(
            int Index,
            Guid? RecordId,
            KeyAttributeCollection? Keys,
            Guid OwnerId,
            string OwnerType,
            string? RowVersion,
            UpdateRequest Request);

        private sealed record PreparedAssociationItem(
            int Index,
            string EntityLogical,
            Guid TargetId,
            string Relationship,
            EntityRole? PrimaryEntityRole,
            string RelatedEntityLogical,
            Guid[] RelatedIds,
            OrganizationRequest Request);
    }
}
