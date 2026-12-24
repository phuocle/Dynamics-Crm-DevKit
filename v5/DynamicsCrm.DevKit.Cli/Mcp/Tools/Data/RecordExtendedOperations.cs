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
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    internal static class RecordExtendedOperations
    {
        private const string BypassBusinessLogicValue = "CustomSync,CustomAsync";
        private const int ObjectDoesNotExistErrorCode = unchecked((int)0x80040217);
        private const int KeyAttributesNotValidErrorCode = unchecked((int)0x80060892);
        private const int InvalidArgumentErrorCode = unchecked((int)0x80040203);

        private static bool IsRecordNotFound(Exception ex) =>
            McpDeletePipeline.IsNotFoundException(ex) ||
            (ex is FaultException<OrganizationServiceFault> f && f.Detail?.ErrorCode == ObjectDoesNotExistErrorCode);

        private static readonly HashSet<string> SupportedMergeTables = new(StringComparer.OrdinalIgnoreCase)
        {
            "account", "contact", "lead", "incident"
        };

        internal static readonly string[] ReadByKeyPayloadKeys = ["keys", "key_values", "columns"];
        internal static readonly string[] AssignPayloadKeys = ["owner_id", "owner_type", "bypass_custom_logic"];
        internal static readonly string[] MergePayloadKeys = ["target_id", "subordinate_id", "perform_parenting_checks", "update_content"];
        internal static readonly string[] QualifyLeadPayloadKeys =
        [
            "status", "create_account", "create_contact", "create_opportunity",
            "opportunity_currency_id", "opportunity_customer_id", "opportunity_customer_type", "source_campaign_id"
        ];
        internal static readonly string[] WinOpportunityPayloadKeys = ["status", "subject", "actual_revenue", "actual_end", "description"];
        internal static readonly string[] CloseIncidentPayloadKeys = ["status", "subject", "time_spent", "description"];
        internal static readonly string[] SendEmailPayloadKeys = ["email_id", "tracking_token"];

        internal static Task<CallToolResult> ExecuteAsync(
            ConnectionBundle conn,
            string action,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var normalized = action?.Trim().ToLowerInvariant() ?? "";
            return normalized switch
            {
                "read_by_key" => ReadByKeyAsync(conn, entityName, recordId, payload, cancellationToken),
                "assign" => AssignAsync(conn, entityName, recordId, payload, cancellationToken),
                "merge" => MergeAsync(conn, entityName, recordId, payload, askUser, cancellationToken),
                "qualify_lead" => QualifyLeadAsync(conn, entityName, recordId, payload, askUser, cancellationToken),
                "win_opportunity" => WinOpportunityAsync(conn, entityName, recordId, payload, askUser, cancellationToken),
                "close_incident" => CloseIncidentAsync(conn, entityName, recordId, payload, askUser, cancellationToken),
                "send_email" => SendEmailAsync(conn, entityName, recordId, payload, askUser, cancellationToken),
                _ => Task.FromResult(McpToolResults.Error($"Unsupported extended record action '{action}'."))
            };
        }

        // ─────────────────────────────────────────────────────────────────────────
        // L436.3 — read_by_key (Alternate key single / composite read, read-only)
        // ─────────────────────────────────────────────────────────────────────────
        internal static Task<CallToolResult> ReadByKeyAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(entityName))
                    return Task.FromResult(McpToolResults.Error(
                        "entity_name is required for action='read_by_key'.",
                        "Use inspect_metadata(resource='tables') to discover entity logical names."));

                var hasKeys = payload.HasKey("keys");
                var hasKeyValues = payload.HasKey("key_values");
                if (hasKeys && hasKeyValues)
                    return Task.FromResult(McpToolResults.Error(
                        "Provide either payload.keys or payload.key_values, not both.",
                        "Pass a single JSON object mapping alternate key attribute logical names to their values."));

                if (!string.IsNullOrWhiteSpace(recordId))
                    return Task.FromResult(McpToolResults.Error(
                        "Cannot pass record_id (GUID) together with action='read_by_key'. Choose either GUID (action='read') or alternate keys (action='read_by_key'), not both.",
                        "Omit record_id when reading by alternate key, or use action='read' when reading by GUID.",
                        new { errorKind = "conflicting_selector", recordId = recordId.Trim() }));

                var keyElement = hasKeys ? payload.GetJsonElement("keys") : payload.GetJsonElement("key_values");
                if (keyElement is not { ValueKind: JsonValueKind.Object } keyObj)
                    return Task.FromResult(McpToolResults.Error(
                        "payload.keys (or payload.key_values) must be a non-empty JSON object for action='read_by_key'.",
                        "Example: payload={keys:{country:'VN', code:'001'}}.",
                        new { errorKind = "invalid_key" }));

                var rawEntries = new List<(string Key, JsonElement Value)>();
                foreach (var prop in keyObj.EnumerateObject())
                    rawEntries.Add((prop.Name, prop.Value));

                if (rawEntries.Count == 0)
                    return Task.FromResult(McpToolResults.Error(
                        "payload.keys must contain at least one alternate key attribute.",
                        "Example: payload={keys:{country:'VN', code:'001'}}.",
                        new { errorKind = "invalid_key" }));

                var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_data(resource='record', action='read_by_key')");
                if (!resolved.IsSuccess)
                    return Task.FromResult(McpToolResults.Error(
                        resolved.Error ?? $"Table '{entityName.Trim()}' was not found.",
                        "Use inspect_metadata(resource='tables') to discover valid table names."));

                var logicalName = resolved.Value.LogicalName;

                var entityResp = (RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(conn.OrgService, new RetrieveEntityRequest
                {
                    LogicalName = logicalName,
                    EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                    RetrieveAsIfPublished = true
                });
                var entityMeta = entityResp?.EntityMetadata;
                if (entityMeta == null)
                    return Task.FromResult(McpToolResults.Error($"Could not load metadata for table '{logicalName}'."));

                var attrMap = (entityMeta.Attributes ?? [])
                    .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                    .ToDictionary(a => a.LogicalName, a => a, StringComparer.OrdinalIgnoreCase);

                var keyAttributes = new KeyAttributeCollection();
                var resolvedKeysDisplay = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                var providedLogicalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var (rawAttrName, jsonVal) in rawEntries)
                {
                    var trimmedAttr = rawAttrName.Trim();
                    if (!attrMap.TryGetValue(trimmedAttr, out var attrMeta))
                    {
                        return Task.FromResult(McpToolResults.Error(
                            $"Invalid alternate key attribute '{trimmedAttr}' on table '{logicalName}': attribute does not exist.",
                            $"Use inspect_metadata(resource='tables', name='{logicalName}') to inspect valid key attributes.",
                            new { errorKind = "invalid_key", entity = logicalName, invalidAttribute = trimmedAttr }));
                    }

                    if (!providedLogicalNames.Add(attrMeta.LogicalName))
                    {
                        return Task.FromResult(McpToolResults.Error(
                            $"Duplicate alternate key attribute '{attrMeta.LogicalName}' supplied.",
                            "Provide each key attribute once.",
                            new { errorKind = "invalid_key", entity = logicalName, invalidAttribute = attrMeta.LogicalName }));
                    }

                    if (!TryConvertKeyAttributeValue(attrMeta, jsonVal, out var convertedValue, out var conversionError))
                    {
                        return Task.FromResult(McpToolResults.Error(
                            $"Invalid value for alternate key attribute '{attrMeta.LogicalName}' on '{logicalName}': {conversionError}",
                            "Match the attribute's metadata type (e.g., keep string codes like \"001\" as strings).",
                            new { errorKind = "invalid_key", entity = logicalName, invalidAttribute = attrMeta.LogicalName }));
                    }

                    keyAttributes.Add(attrMeta.LogicalName, convertedValue!);
                    resolvedKeysDisplay[attrMeta.LogicalName] = convertedValue is EntityReference er ? er.Id.ToString("D") : convertedValue;
                }

                // If alternate keys are declared in metadata, validate that the provided attribute set matches one.
                if (entityMeta.Keys != null && entityMeta.Keys.Length > 0)
                {
                    var matchedKey = entityMeta.Keys.FirstOrDefault(k =>
                        k.KeyAttributes != null &&
                        k.KeyAttributes.Length == providedLogicalNames.Count &&
                        k.KeyAttributes.All(ka => providedLogicalNames.Contains(ka)));

                    if (matchedKey == null)
                    {
                        var definedKeys = entityMeta.Keys
                            .Select(k => $"{k.LogicalName} ({string.Join(", ", k.KeyAttributes ?? [])})")
                            .ToArray();
                        return Task.FromResult(McpToolResults.Error(
                            $"Provided key attributes ({string.Join(", ", providedLogicalNames)}) do not match any alternate key defined on '{logicalName}'.",
                            $"Defined alternate keys: {string.Join("; ", definedKeys)}.",
                            new { errorKind = "invalid_key", entity = logicalName, definedKeys }));
                    }
                }

                var columnsText = payload.GetString("columns");
                var columnSet = BuildColumnSet(conn.OrgService, logicalName, columnsText);

                var targetRef = new EntityReference(logicalName, keyAttributes);
                var retrieveReq = new RetrieveRequest
                {
                    Target = targetRef,
                    ColumnSet = columnSet
                };

                Entity? entity;
                try
                {
                    var retrieveResp = (RetrieveResponse)DataverseMutationExecutor.ExecuteReadOnly(conn.OrgService, retrieveReq);
                    entity = retrieveResp?.Entity;
                }
                catch (FaultException<OrganizationServiceFault> fault)
                {
                    var errorCode = fault.Detail?.ErrorCode ?? 0;
                    var keySummary = FormatKeySummary(resolvedKeysDisplay);
                    if (errorCode == ObjectDoesNotExistErrorCode || IsRecordNotFound(fault))
                    {
                        return Task.FromResult(McpToolResults.Error(
                            $"No '{logicalName}' record found for alternate key ({keySummary}).",
                            "Verify the alternate key values and try again.",
                            new
                            {
                                errorKind = "record_not_found",
                                entity = logicalName,
                                keys = resolvedKeysDisplay,
                                errorCode = $"0x{errorCode:X8}"
                            }));
                    }

                    if (errorCode is KeyAttributesNotValidErrorCode or InvalidArgumentErrorCode ||
                        IsInvalidKeyMessage(fault.Message))
                    {
                        return Task.FromResult(McpToolResults.Error(
                            $"Invalid alternate key for '{logicalName}': {fault.Message}",
                            "Verify that the alternate key is active and attribute names/types match table metadata.",
                            new
                            {
                                errorKind = "invalid_key",
                                entity = logicalName,
                                keys = resolvedKeysDisplay,
                                errorCode = $"0x{errorCode:X8}"
                            }));
                    }

                    throw;
                }
                catch (Exception ex) when (IsRecordNotFound(ex))
                {
                    var keySummary = FormatKeySummary(resolvedKeysDisplay);
                    return Task.FromResult(McpToolResults.Error(
                        $"No '{logicalName}' record found for alternate key ({keySummary}).",
                        "Verify the alternate key values and try again.",
                        new { errorKind = "record_not_found", entity = logicalName, keys = resolvedKeysDisplay }));
                }

                if (entity == null)
                {
                    var keySummary = FormatKeySummary(resolvedKeysDisplay);
                    return Task.FromResult(McpToolResults.Error(
                        $"No '{logicalName}' record found for alternate key ({keySummary}).",
                        "Verify the alternate key values and try again.",
                        new { errorKind = "record_not_found", entity = logicalName, keys = resolvedKeysDisplay }));
                }

                var fields = FormatRecordFields(entity);
                var formattedKeySummary = FormatKeySummary(resolvedKeysDisplay);

                return Task.FromResult(McpToolResults.Success(
                    $"Read '{logicalName}' record {entity.Id:D} by alternate key ({formattedKeySummary}).",
                    new
                    {
                        action = "read_by_key",
                        entity = logicalName,
                        id = entity.Id.ToString("D"),
                        status = "read",
                        keys = resolvedKeysDisplay,
                        fields
                    }));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Task.FromResult(McpToolResults.ThrowExceptionFriendly(ex));
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // L435.2 — assign (Update ownerid + read-back verification)
        // ─────────────────────────────────────────────────────────────────────────
        internal static async Task<CallToolResult> AssignAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error("entity_name is required for action='assign'.");

                if (!Guid.TryParse(recordId?.Trim(), out var targetId) || targetId == Guid.Empty)
                    return McpToolResults.Error("record_id must be a non-empty GUID for action='assign'.");

                var rawOwnerId = payload.GetString("owner_id").Trim();
                if (!Guid.TryParse(rawOwnerId, out var ownerId) || ownerId == Guid.Empty)
                    return McpToolResults.Error(
                        "payload.owner_id must be a non-empty GUID for action='assign'.",
                        "Provide the systemuser or team GUID in payload.owner_id.");

                var rawOwnerType = payload.GetString("owner_type").Trim().ToLowerInvariant();
                if (rawOwnerType is not ("systemuser" or "team"))
                    return McpToolResults.Error(
                        $"payload.owner_type must be 'systemuser' or 'team' (got '{payload.GetString("owner_type")}').",
                        "Specify owner_type='systemuser' or owner_type='team'.");

                var bypassCustomLogic = payload.GetBool("bypass_custom_logic", false);
                if (bypassCustomLogic && RoleGateHelper.EnsureBypassCustomLogicAllowed(conn.OrgService) is { } gateError)
                    return gateError;

                var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_data(resource='record', action='assign')");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{entityName.Trim()}' was not found.");

                var logicalName = resolved.Value.LogicalName;

                if (ProtectedSystemTables.CheckRecordMutation(logicalName, "assign") is { } protectedBlock)
                    return McpToolResults.Error(protectedBlock.Message, protectedBlock.Hint);

                Entity? existingRecord;
                try
                {
                    existingRecord = conn.OrgService.Retrieve(logicalName, targetId, new ColumnSet("ownerid"));
                }
                catch (Exception ex) when (IsRecordNotFound(ex))
                {
                    existingRecord = null;
                }
                if (existingRecord == null)
                    return McpToolResults.Error($"No '{logicalName}' record found with ID '{targetId:D}'.");

                var ownerNameColumn = rawOwnerType == "systemuser" ? "fullname" : "name";
                Entity? ownerRecord;
                try
                {
                    ownerRecord = conn.OrgService.Retrieve(rawOwnerType, ownerId, new ColumnSet(ownerNameColumn));
                }
                catch (Exception ex) when (IsRecordNotFound(ex))
                {
                    ownerRecord = null;
                }
                if (ownerRecord == null)
                    return McpToolResults.Error(
                        $"Target owner '{rawOwnerType}' ({ownerId:D}) was not found.",
                        $"Verify that payload.owner_id '{ownerId:D}' exists in '{rawOwnerType}'.");

                var ownerDisplayName = ownerRecord.GetAttributeValue<string>(ownerNameColumn) ?? "";
                var previousOwner = existingRecord.GetAttributeValue<EntityReference>("ownerid");
                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would assign '{logicalName}' ({targetId:D}) to {rawOwnerType} '{ownerDisplayName}' ({ownerId:D}).",
                        new
                        {
                            action = "assign",
                            status = "not_executed",
                            dryRun = true,
                            entity = logicalName,
                            id = targetId.ToString("D"),
                            previousOwner = FormatEntityRef(previousOwner),
                            requestedOwner = new { id = ownerId.ToString("D"), logicalName = rawOwnerType, name = ownerDisplayName },
                            bypassCustomLogic = bypassCustomLogic ? true : (bool?)null
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();

                var updateEntity = new Entity(logicalName, targetId)
                {
                    ["ownerid"] = new EntityReference(rawOwnerType, ownerId)
                };
                var updateRequest = new UpdateRequest { Target = updateEntity };
                if (bypassCustomLogic)
                    updateRequest.Parameters["BypassBusinessLogicExecution"] = BypassBusinessLogicValue;

                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, updateRequest);

                // Read back ownerid via RetrieveAsync to confirm the new owner.
                var verifiedRecord = conn.OrgServiceAsync != null
                    ? await conn.OrgServiceAsync.RetrieveAsync(logicalName, targetId, new ColumnSet("ownerid"), cancellationToken).ConfigureAwait(false)
                    : conn.OrgService.Retrieve(logicalName, targetId, new ColumnSet("ownerid"));

                var confirmedOwner = verifiedRecord?.GetAttributeValue<EntityReference>("ownerid");
                var ownerMatches = confirmedOwner != null &&
                    confirmedOwner.Id == ownerId &&
                    string.Equals(confirmedOwner.LogicalName, rawOwnerType, StringComparison.OrdinalIgnoreCase);

                return McpToolResults.Success(
                    $"Assigned '{logicalName}' ({targetId:D}) to {rawOwnerType} '{(string.IsNullOrWhiteSpace(confirmedOwner?.Name) ? ownerDisplayName : confirmedOwner.Name)}' ({ownerId:D}).",
                    new
                    {
                        action = "assign",
                        status = "assigned",
                        entity = logicalName,
                        id = targetId.ToString("D"),
                        previousOwner = FormatEntityRef(previousOwner),
                        owner = FormatEntityRef(confirmedOwner) ?? new { id = ownerId.ToString("D"), logicalName = rawOwnerType, name = ownerDisplayName },
                        verified = ownerMatches,
                        bypassCustomLogic = bypassCustomLogic ? true : (bool?)null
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

        // ─────────────────────────────────────────────────────────────────────────
        // L435.3 — merge (MergeRequest on account/contact/lead/incident only)
        // ─────────────────────────────────────────────────────────────────────────
        internal static async Task<CallToolResult> MergeAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error(
                        "entity_name is required for action='merge'.",
                        "Supported tables: account, contact, lead, incident.");

                var rawEntity = entityName.Trim().ToLowerInvariant();
                if (!SupportedMergeTables.Contains(rawEntity))
                {
                    // Resolve display name only if not already one of the 4 logical names; reject anything outside the 4 tables.
                    var resolvedCheck = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_data(resource='record', action='merge')");
                    var resolvedLogical = resolvedCheck.IsSuccess ? resolvedCheck.Value.LogicalName : rawEntity;
                    if (!SupportedMergeTables.Contains(resolvedLogical))
                        return McpToolResults.Error(
                            $"Merge is only supported for 'account', 'contact', 'lead', and 'incident' (got '{resolvedLogical}').",
                            "Use one of the four supported merge tables: account, contact, lead, or incident.");
                    rawEntity = resolvedLogical;
                }

                var payloadTargetId = payload.GetNullableString("target_id")?.Trim();
                var topTargetId = recordId?.Trim();
                if (!string.IsNullOrWhiteSpace(topTargetId) && !string.IsNullOrWhiteSpace(payloadTargetId) &&
                    !string.Equals(topTargetId, payloadTargetId, StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error("Top-level record_id and payload.target_id must match when both are supplied.");
                }

                var effectiveTargetText = !string.IsNullOrWhiteSpace(topTargetId) ? topTargetId : payloadTargetId;
                if (!Guid.TryParse(effectiveTargetText, out var targetId) || targetId == Guid.Empty)
                    return McpToolResults.Error(
                        "A non-empty target GUID is required in record_id or payload.target_id for action='merge'.");

                var rawSubordinateId = payload.GetString("subordinate_id").Trim();
                if (!Guid.TryParse(rawSubordinateId, out var subordinateId) || subordinateId == Guid.Empty)
                    return McpToolResults.Error(
                        "payload.subordinate_id must be a non-empty GUID for action='merge'.");

                if (targetId == subordinateId)
                    return McpToolResults.Error(
                        $"Cannot merge '{rawEntity}' record {targetId:D} into itself (target_id == subordinate_id).",
                        "Provide two distinct record GUIDs from the same table.");

                var performParentingChecks = payload.GetBool("perform_parenting_checks", true);
                var isIncident = string.Equals(rawEntity, "incident", StringComparison.OrdinalIgnoreCase);

                var hasUpdateContent = payload.HasKey("update_content") && payload.GetJsonElement("update_content") is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined };
                Entity? updateContentEntity = null;
                var updateContentIgnored = false;
                string? incidentWarning = null;
                string? callerPrivilegesNote = isIncident
                    ? "Incident merge executes under the caller's privileges and deactivates (does not delete) the subordinate record."
                    : null;

                if (isIncident)
                {
                    if (hasUpdateContent)
                    {
                        updateContentIgnored = true;
                        incidentWarning = "UpdateContent is ignored for 'incident' merge per Dataverse platform rules.";
                    }
                }
                else if (hasUpdateContent)
                {
                    var updateContentJson = payload.GetJsonString("update_content");
                    if (!string.IsNullOrWhiteSpace(updateContentJson))
                        updateContentEntity = EntityParserHelper.ParseFieldsToEntity(conn.OrgService, rawEntity, updateContentJson);
                }
                else
                {
                    updateContentEntity = new Entity(rawEntity);
                }

                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would merge '{rawEntity}' subordinate {subordinateId:D} into target {targetId:D} (performParentingChecks={performParentingChecks}) in '{envName}'.",
                        new
                        {
                            action = "merge",
                            status = "not_executed",
                            dryRun = true,
                            entity = rawEntity,
                            targetId = targetId.ToString("D"),
                            subordinateId = subordinateId.ToString("D"),
                            performParentingChecks,
                            updateContentIgnored = updateContentIgnored ? true : (bool?)null,
                            warning = incidentWarning,
                            callerPrivilegesNote
                        });
                }

                var confirmMessage =
                    $"Merge '{rawEntity}' subordinate {subordinateId:D} into target {targetId:D} in {envName}?\n" +
                    "Child records will be reparented to the target and the subordinate record will be deactivated (not deleted).";
                if (incidentWarning != null)
                    confirmMessage += $"\nNote: {incidentWarning}";

                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmMergeRecord",
                    "Yes, merge records",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Merging '{rawEntity}' subordinate {subordinateId:D} into target {targetId:D}",
                        new
                        {
                            action = "merge",
                            entity = rawEntity,
                            targetId = targetId.ToString("D"),
                            subordinateId = subordinateId.ToString("D")
                        });

                cancellationToken.ThrowIfCancellationRequested();

                var mergeRequest = new MergeRequest
                {
                    Target = new EntityReference(rawEntity, targetId),
                    SubordinateId = subordinateId,
                    PerformParentingChecks = performParentingChecks,
                    UpdateContent = updateContentEntity
                };

                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, mergeRequest);

                // Read back statecode/statuscode of both target and subordinate. Never delete the subordinate.
                var targetAfter = conn.OrgService.Retrieve(rawEntity, targetId, new ColumnSet("statecode", "statuscode"));
                var subordinateAfter = conn.OrgService.Retrieve(rawEntity, subordinateId, new ColumnSet("statecode", "statuscode"));

                return McpToolResults.Success(
                    $"Merged '{rawEntity}' subordinate {subordinateId:D} into target {targetId:D} (subordinate deactivated, not deleted).",
                    new
                    {
                        action = "merge",
                        status = "merged",
                        entity = rawEntity,
                        targetId = targetId.ToString("D"),
                        subordinateId = subordinateId.ToString("D"),
                        performParentingChecks,
                        subordinateDeleted = false,
                        targetState = FormatStateStatus(targetAfter),
                        subordinateState = FormatStateStatus(subordinateAfter),
                        updateContentIgnored = updateContentIgnored ? true : (bool?)null,
                        warning = incidentWarning,
                        callerPrivilegesNote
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

        // ─────────────────────────────────────────────────────────────────────────
        // L436.4 — qualify_lead (Exact table/message guard + QualifyLeadRequest)
        // ─────────────────────────────────────────────────────────────────────────
        internal static async Task<CallToolResult> QualifyLeadAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(entityName) && !string.Equals(entityName.Trim(), "lead", StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"qualify_lead operates on 'lead' records (got entity_name='{entityName.Trim()}').");

                if (!Guid.TryParse(recordId?.Trim(), out var leadId) || leadId == Guid.Empty)
                    return McpToolResults.Error("record_id must be a non-empty lead GUID for action='qualify_lead'.");

                var availabilityError = VerifyTablesAndMessageExist(conn.OrgService, ["lead"], "QualifyLead", "qualify_lead");
                if (availabilityError != null)
                    return availabilityError;

                Entity? lead;
                try
                {
                    lead = conn.OrgService.Retrieve("lead", leadId, new ColumnSet("statecode", "statuscode", "fullname", "subject"));
                }
                catch (Exception ex) when (IsRecordNotFound(ex))
                {
                    lead = null;
                }
                if (lead == null)
                    return McpToolResults.Error($"Lead '{leadId:D}' was not found.");

                var stateCode = lead.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var statusCode = lead.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                if (stateCode != 0)
                    return McpToolResults.Error(
                        $"Lead '{leadId:D}' is not Open (statecode={stateCode}, statuscode={statusCode}) and cannot be qualified.",
                        "Only Open (statecode=0) leads can be qualified.",
                        new { errorKind = "invalid_state", entity = "lead", id = leadId.ToString("D"), state = stateCode, statusCode });

                var targetStatus = payload.GetInt("status", 3);
                var createAccount = payload.GetBool("create_account", false);
                var createContact = payload.GetBool("create_contact", false);
                var createOpportunity = payload.GetBool("create_opportunity", false);

                EntityReference? opportunityCurrencyRef = null;
                var rawCurrencyId = payload.GetNullableString("opportunity_currency_id")?.Trim();
                if (!string.IsNullOrWhiteSpace(rawCurrencyId))
                {
                    if (!Guid.TryParse(rawCurrencyId, out var currencyId) || currencyId == Guid.Empty)
                        return McpToolResults.Error("payload.opportunity_currency_id must be a non-empty GUID.");
                    opportunityCurrencyRef = new EntityReference("transactioncurrency", currencyId);
                }

                EntityReference? opportunityCustomerRef = null;
                var rawCustomerId = payload.GetNullableString("opportunity_customer_id")?.Trim();
                if (!string.IsNullOrWhiteSpace(rawCustomerId))
                {
                    if (!Guid.TryParse(rawCustomerId, out var customerId) || customerId == Guid.Empty)
                        return McpToolResults.Error("payload.opportunity_customer_id must be a non-empty GUID.");
                    var customerType = payload.GetString("opportunity_customer_type", "account").Trim().ToLowerInvariant();
                    if (customerType is not ("account" or "contact"))
                        return McpToolResults.Error("payload.opportunity_customer_type must be 'account' or 'contact'.");
                    opportunityCustomerRef = new EntityReference(customerType, customerId);
                }

                EntityReference? sourceCampaignRef = null;
                var rawCampaignId = payload.GetNullableString("source_campaign_id")?.Trim();
                if (!string.IsNullOrWhiteSpace(rawCampaignId))
                {
                    if (!Guid.TryParse(rawCampaignId, out var campaignId) || campaignId == Guid.Empty)
                        return McpToolResults.Error("payload.source_campaign_id must be a non-empty GUID.");
                    sourceCampaignRef = new EntityReference("campaign", campaignId);
                }

                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would qualify lead {leadId:D} (status={targetStatus}, createAccount={createAccount}, createContact={createContact}, createOpportunity={createOpportunity}) in '{envName}'.",
                        new
                        {
                            action = "qualify_lead",
                            status = "not_executed",
                            dryRun = true,
                            entity = "lead",
                            id = leadId.ToString("D"),
                            targetStatus,
                            createAccount,
                            createContact,
                            createOpportunity
                        });
                }

                var leadLabel = lead.GetAttributeValue<string>("fullname")
                    ?? lead.GetAttributeValue<string>("subject")
                    ?? leadId.ToString("D");
                var confirmMessage =
                    $"Qualify lead \"{leadLabel}\" ({leadId:D}) in {envName}?\n" +
                    $"Flags: create_account={createAccount}, create_contact={createContact}, create_opportunity={createOpportunity}, status={targetStatus}.";

                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmQualifyLead",
                    "Yes, qualify lead",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Qualifying lead {leadId:D}",
                        new { action = "qualify_lead", entity = "lead", id = leadId.ToString("D") });

                cancellationToken.ThrowIfCancellationRequested();

                var req = new QualifyLeadRequest
                {
                    LeadId = new EntityReference("lead", leadId),
                    Status = new OptionSetValue(targetStatus),
                    CreateAccount = createAccount,
                    CreateContact = createContact,
                    CreateOpportunity = createOpportunity,
                    OpportunityCurrencyId = opportunityCurrencyRef,
                    OpportunityCustomerId = opportunityCustomerRef,
                    SourceCampaignId = sourceCampaignRef
                };

                var resp = (QualifyLeadResponse)DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, req);
                var createdEntities = (resp?.CreatedEntities ?? new EntityReferenceCollection())
                    .Select(er => new
                    {
                        entity = er.LogicalName,
                        id = er.Id.ToString("D"),
                        name = er.Name
                    })
                    .ToArray();

                return McpToolResults.Success(
                    $"Qualified lead {leadId:D} (created {createdEntities.Length} entity record(s)).",
                    new
                    {
                        action = "qualify_lead",
                        status = "qualified",
                        entity = "lead",
                        id = leadId.ToString("D"),
                        targetStatus,
                        createdEntities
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

        // ─────────────────────────────────────────────────────────────────────────
        // L436.4 — win_opportunity (Exact table/message guard + WinOpportunityRequest)
        // ─────────────────────────────────────────────────────────────────────────
        internal static async Task<CallToolResult> WinOpportunityAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(entityName) && !string.Equals(entityName.Trim(), "opportunity", StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"win_opportunity operates on 'opportunity' records (got entity_name='{entityName.Trim()}').");

                if (!Guid.TryParse(recordId?.Trim(), out var opportunityId) || opportunityId == Guid.Empty)
                    return McpToolResults.Error("record_id must be a non-empty opportunity GUID for action='win_opportunity'.");

                var availabilityError = VerifyTablesAndMessageExist(conn.OrgService, ["opportunity", "opportunityclose"], "WinOpportunity", "win_opportunity");
                if (availabilityError != null)
                    return availabilityError;

                Entity? opportunity;
                try
                {
                    opportunity = conn.OrgService.Retrieve("opportunity", opportunityId, new ColumnSet("statecode", "statuscode", "name"));
                }
                catch (Exception ex) when (IsRecordNotFound(ex))
                {
                    opportunity = null;
                }
                if (opportunity == null)
                    return McpToolResults.Error($"Opportunity '{opportunityId:D}' was not found.");

                var stateCode = opportunity.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var statusCode = opportunity.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                if (stateCode != 0)
                    return McpToolResults.Error(
                        $"Opportunity '{opportunityId:D}' is not Open (statecode={stateCode}, statuscode={statusCode}) and cannot be won.",
                        "Only Open (statecode=0) opportunities can be won.",
                        new { errorKind = "invalid_state", entity = "opportunity", id = opportunityId.ToString("D"), state = stateCode, statusCode });

                var targetStatus = payload.GetInt("status", 3);
                var subject = payload.GetNullableString("subject")?.Trim();
                var description = payload.GetNullableString("description");

                decimal? actualRevenue = null;
                if (payload.HasKey("actual_revenue"))
                {
                    var revEl = payload.GetJsonElement("actual_revenue");
                    if (revEl is { ValueKind: JsonValueKind.Number } numEl && numEl.TryGetDecimal(out var decVal))
                        actualRevenue = decVal;
                    else if (revEl is { ValueKind: JsonValueKind.String } strEl &&
                             decimal.TryParse(strEl.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedDec))
                        actualRevenue = parsedDec;
                    else
                        return McpToolResults.Error("payload.actual_revenue must be a valid decimal number.");
                }

                DateTime? actualEnd = null;
                if (payload.HasKey("actual_end"))
                {
                    var rawDate = payload.GetNullableString("actual_end")?.Trim();
                    if (!DateTime.TryParse(rawDate, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDate))
                        return McpToolResults.Error("payload.actual_end must be a valid ISO-8601 date/time string.");
                    actualEnd = parsedDate;
                }

                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would win opportunity {opportunityId:D} (status={targetStatus}) in '{envName}'.",
                        new
                        {
                            action = "win_opportunity",
                            status = "not_executed",
                            dryRun = true,
                            entity = "opportunity",
                            id = opportunityId.ToString("D"),
                            targetStatus,
                            subject,
                            actualRevenue,
                            actualEnd = actualEnd?.ToString("O")
                        });
                }

                var oppName = opportunity.GetAttributeValue<string>("name") ?? opportunityId.ToString("D");
                var confirmMessage =
                    $"Close opportunity \"{oppName}\" ({opportunityId:D}) as Won (status={targetStatus}) in {envName}?\n" +
                    "This creates an opportunityclose activity and closes the opportunity.";

                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmWinOpportunity",
                    "Yes, win opportunity",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Winning opportunity {opportunityId:D}",
                        new { action = "win_opportunity", entity = "opportunity", id = opportunityId.ToString("D") });

                cancellationToken.ThrowIfCancellationRequested();

                var opportunityClose = new Entity("opportunityclose")
                {
                    ["opportunityid"] = new EntityReference("opportunity", opportunityId)
                };
                if (!string.IsNullOrWhiteSpace(subject))
                    opportunityClose["subject"] = subject;
                if (actualRevenue.HasValue)
                    opportunityClose["actualrevenue"] = new Money(actualRevenue.Value);
                if (actualEnd.HasValue)
                    opportunityClose["actualend"] = actualEnd.Value;
                if (!string.IsNullOrWhiteSpace(description))
                    opportunityClose["description"] = description;

                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new WinOpportunityRequest
                {
                    OpportunityClose = opportunityClose,
                    Status = new OptionSetValue(targetStatus)
                });

                // Re-query opportunity and related opportunityclose activity after closing.
                var oppAfter = conn.OrgService.Retrieve("opportunity", opportunityId, new ColumnSet("statecode", "statuscode"));
                var closeQuery = new QueryExpression("opportunityclose")
                {
                    ColumnSet = new ColumnSet("activityid", "subject", "actualrevenue", "actualend", "createdon"),
                    TopCount = 1
                };
                closeQuery.Criteria.AddCondition("opportunityid", ConditionOperator.Equal, opportunityId);
                closeQuery.AddOrder("createdon", OrderType.Descending);
                var closeActivity = conn.OrgService.RetrieveMultiple(closeQuery)?.Entities?.FirstOrDefault();

                return McpToolResults.Success(
                    $"Closed opportunity {opportunityId:D} as Won.",
                    new
                    {
                        action = "win_opportunity",
                        status = "won",
                        entity = "opportunity",
                        id = opportunityId.ToString("D"),
                        targetStatus,
                        opportunityState = FormatStateStatus(oppAfter),
                        opportunityClose = closeActivity != null
                            ? new
                            {
                                id = closeActivity.Id.ToString("D"),
                                subject = closeActivity.GetAttributeValue<string>("subject"),
                                actualRevenue = closeActivity.GetAttributeValue<Money>("actualrevenue")?.Value,
                                actualEnd = closeActivity.GetAttributeValue<DateTime?>("actualend")?.ToString("O")
                            }
                            : null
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

        // ─────────────────────────────────────────────────────────────────────────
        // L436.4 — close_incident (Exact table/message guard + CloseIncidentRequest)
        // ─────────────────────────────────────────────────────────────────────────
        internal static async Task<CallToolResult> CloseIncidentAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(entityName) && !string.Equals(entityName.Trim(), "incident", StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"close_incident operates on 'incident' records (got entity_name='{entityName.Trim()}').");

                if (!Guid.TryParse(recordId?.Trim(), out var incidentId) || incidentId == Guid.Empty)
                    return McpToolResults.Error("record_id must be a non-empty incident GUID for action='close_incident'.");

                var availabilityError = VerifyTablesAndMessageExist(conn.OrgService, ["incident", "incidentresolution"], "CloseIncident", "close_incident");
                if (availabilityError != null)
                    return availabilityError;

                Entity? incident;
                try
                {
                    incident = conn.OrgService.Retrieve("incident", incidentId, new ColumnSet("statecode", "statuscode", "title"));
                }
                catch (Exception ex) when (IsRecordNotFound(ex))
                {
                    incident = null;
                }
                if (incident == null)
                    return McpToolResults.Error($"Incident '{incidentId:D}' was not found.");

                var stateCode = incident.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var statusCode = incident.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                if (stateCode != 0)
                    return McpToolResults.Error(
                        $"Incident '{incidentId:D}' is not Active (statecode={stateCode}, statuscode={statusCode}) and cannot be closed.",
                        "Only Active (statecode=0) incidents can be closed.",
                        new { errorKind = "invalid_state", entity = "incident", id = incidentId.ToString("D"), state = stateCode, statusCode });

                var targetStatus = payload.GetInt("status", 5);
                var subject = payload.GetNullableString("subject")?.Trim();
                var description = payload.GetNullableString("description");
                int? timeSpent = payload.HasKey("time_spent") ? payload.GetInt("time_spent", 0) : null;
                if (timeSpent.HasValue && timeSpent.Value < 0)
                    return McpToolResults.Error("payload.time_spent must be a non-negative integer (minutes).");

                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would close incident {incidentId:D} (status={targetStatus}) in '{envName}'.",
                        new
                        {
                            action = "close_incident",
                            status = "not_executed",
                            dryRun = true,
                            entity = "incident",
                            id = incidentId.ToString("D"),
                            targetStatus,
                            subject,
                            timeSpent
                        });
                }

                var title = incident.GetAttributeValue<string>("title") ?? incidentId.ToString("D");
                var confirmMessage =
                    $"Close incident \"{title}\" ({incidentId:D}) with status={targetStatus} in {envName}?\n" +
                    "This creates an incidentresolution activity and resolves the case.";

                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmCloseIncident",
                    "Yes, close incident",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Closing incident {incidentId:D}",
                        new { action = "close_incident", entity = "incident", id = incidentId.ToString("D") });

                cancellationToken.ThrowIfCancellationRequested();

                var resolution = new Entity("incidentresolution")
                {
                    ["incidentid"] = new EntityReference("incident", incidentId)
                };
                if (!string.IsNullOrWhiteSpace(subject))
                    resolution["subject"] = subject;
                if (timeSpent.HasValue)
                    resolution["timespent"] = timeSpent.Value;
                if (!string.IsNullOrWhiteSpace(description))
                    resolution["description"] = description;

                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new CloseIncidentRequest
                {
                    IncidentResolution = resolution,
                    Status = new OptionSetValue(targetStatus)
                });

                // Re-query incident and related incidentresolution activity after closing.
                var incidentAfter = conn.OrgService.Retrieve("incident", incidentId, new ColumnSet("statecode", "statuscode"));
                var resQuery = new QueryExpression("incidentresolution")
                {
                    ColumnSet = new ColumnSet("activityid", "subject", "timespent", "createdon"),
                    TopCount = 1
                };
                resQuery.Criteria.AddCondition("incidentid", ConditionOperator.Equal, incidentId);
                resQuery.AddOrder("createdon", OrderType.Descending);
                var resolutionActivity = conn.OrgService.RetrieveMultiple(resQuery)?.Entities?.FirstOrDefault();

                return McpToolResults.Success(
                    $"Closed incident {incidentId:D}.",
                    new
                    {
                        action = "close_incident",
                        status = "closed",
                        entity = "incident",
                        id = incidentId.ToString("D"),
                        targetStatus,
                        incidentState = FormatStateStatus(incidentAfter),
                        incidentResolution = resolutionActivity != null
                            ? new
                            {
                                id = resolutionActivity.Id.ToString("D"),
                                subject = resolutionActivity.GetAttributeValue<string>("subject"),
                                timeSpent = resolutionActivity.GetAttributeValue<int?>("timespent")
                            }
                            : null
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

        // ─────────────────────────────────────────────────────────────────────────
        // L436.5 — send_email (Draft + from/to validation + SendEmailRequest)
        // ─────────────────────────────────────────────────────────────────────────
        internal static async Task<CallToolResult> SendEmailAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(entityName) && !string.Equals(entityName.Trim(), "email", StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"send_email operates on 'email' records (got entity_name='{entityName.Trim()}').");

                var payloadEmailId = payload.GetNullableString("email_id")?.Trim();
                var topEmailId = recordId?.Trim();
                if (!string.IsNullOrWhiteSpace(topEmailId) && !string.IsNullOrWhiteSpace(payloadEmailId) &&
                    !string.Equals(topEmailId, payloadEmailId, StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error("Top-level record_id and payload.email_id must match when both are supplied.");
                }

                var effectiveEmailIdText = !string.IsNullOrWhiteSpace(topEmailId) ? topEmailId : payloadEmailId;
                if (!Guid.TryParse(effectiveEmailIdText, out var emailId) || emailId == Guid.Empty)
                    return McpToolResults.Error("A non-empty email GUID is required in record_id or payload.email_id for action='send_email'.");

                var trackingToken = payload.GetString("tracking_token", "");

                Entity? email;
                try
                {
                    email = conn.OrgService.Retrieve("email", emailId,
                        new ColumnSet("subject", "statecode", "statuscode", "from", "to", "cc", "bcc", "directioncode"));
                }
                catch (Exception ex) when (IsRecordNotFound(ex))
                {
                    email = null;
                }
                if (email == null)
                    return McpToolResults.Error($"Email record '{emailId:D}' was not found.");

                var stateCode = email.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var statusCode = email.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                if (stateCode != 0 || statusCode != 1)
                {
                    var statusName = DescribeEmailStatus(stateCode, statusCode);
                    return McpToolResults.Error(
                        $"Email '{emailId:D}' cannot be sent because it is not in Draft status (current: {statusName}, statecode={stateCode}, statuscode={statusCode}).",
                        "Only Draft emails (statecode=0, statuscode=1) can be sent. Duplicate or non-draft sends are blocked.",
                        new
                        {
                            errorKind = "invalid_state",
                            entity = "email",
                            id = emailId.ToString("D"),
                            state = stateCode,
                            statusCode,
                            statusName
                        });
                }

                var fromParties = email.GetAttributeValue<EntityCollection>("from");
                var toParties = email.GetAttributeValue<EntityCollection>("to");
                if (fromParties?.Entities == null || fromParties.Entities.Count == 0)
                    return McpToolResults.Error(
                        $"Email '{emailId:D}' is missing a 'from' sender activityparty.",
                        "Set the 'from' activityparty on the draft email before sending.",
                        new { errorKind = "missing_party", missingField = "from", id = emailId.ToString("D") });

                if (toParties?.Entities == null || toParties.Entities.Count == 0)
                    return McpToolResults.Error(
                        $"Email '{emailId:D}' is missing 'to' recipient activityparty entries.",
                        "Add at least one 'to' activityparty recipient on the draft email before sending.",
                        new { errorKind = "missing_party", missingField = "to", id = emailId.ToString("D") });

                var subject = email.GetAttributeValue<string>("subject") ?? "(no subject)";
                var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
                var envName = conn.EnvFolderName;

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would send draft email \"{subject}\" ({emailId:D}) to {toParties.Entities.Count} recipient(s) in '{envName}'.",
                        new
                        {
                            action = "send_email",
                            status = "not_executed",
                            dryRun = true,
                            entity = "email",
                            id = emailId.ToString("D"),
                            subject,
                            fromCount = fromParties.Entities.Count,
                            toCount = toParties.Entities.Count
                        });
                }

                var confirmMessage =
                    $"Send email \"{subject}\" ({emailId:D}) from {fromParties.Entities.Count} sender(s) to {toParties.Entities.Count} recipient(s) in {envName}?\n" +
                    "Once issued, email delivery cannot be undone.";

                var confirm = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmSendEmail",
                    "Yes, send email",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirm.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirm,
                        $"Sending email \"{subject}\" ({emailId:D})",
                        new { action = "send_email", entity = "email", id = emailId.ToString("D"), subject });

                cancellationToken.ThrowIfCancellationRequested();

                // Issue SendEmailRequest once; never auto-retry on failure or ambiguous state.
                var sendResp = (SendEmailResponse)DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new SendEmailRequest
                {
                    EmailId = emailId,
                    IssueSend = true,
                    TrackingToken = trackingToken
                });

                var emailAfter = conn.OrgService.Retrieve("email", emailId, new ColumnSet("statecode", "statuscode", "subject"));
                var afterState = emailAfter?.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var afterStatus = emailAfter?.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var afterStatusName = DescribeEmailStatus(afterState, afterStatus);

                var (resultStatus, deliveryStatus) = ClassifyEmailDeliveryStatus(afterState, afterStatus);
                var finalSubject = sendResp?.Subject ?? emailAfter?.GetAttributeValue<string>("subject") ?? subject;

                return McpToolResults.Success(
                    $"Issued SendEmail for \"{finalSubject}\" ({emailId:D}): deliveryStatus={deliveryStatus} ({afterStatusName}).",
                    new
                    {
                        action = "send_email",
                        status = resultStatus,
                        deliveryStatus,
                        entity = "email",
                        id = emailId.ToString("D"),
                        subject = finalSubject,
                        state = afterState,
                        statusCode = afterStatus,
                        statusName = afterStatusName,
                        noAutoRetryNote = "SendEmail was executed once without automatic retry. Inspect the email record status before re-sending."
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

        // ─────────────────────────────────────────────────────────────────────────
        // Shared Helpers
        // ─────────────────────────────────────────────────────────────────────────

        private static CallToolResult? VerifyTablesAndMessageExist(
            IOrganizationService orgService,
            string[] requiredTables,
            string requiredMessage,
            string actionName)
        {
            var missingTables = new List<string>();
            foreach (var table in requiredTables)
            {
                try
                {
                    var resp = (RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(orgService, new RetrieveEntityRequest
                    {
                        LogicalName = table,
                        EntityFilters = EntityFilters.Entity,
                        RetrieveAsIfPublished = true
                    });
                    var meta = resp?.EntityMetadata;
                    if (meta == null || !string.Equals(meta.LogicalName, table, StringComparison.OrdinalIgnoreCase))
                        missingTables.Add(table);
                }
                catch (Exception ex) when (IsRecordNotFound(ex) || ex is FaultException<OrganizationServiceFault>)
                {
                    missingTables.Add(table);
                }
            }

            var messageFound = false;
            try
            {
                var query = new QueryExpression("sdkmessage")
                {
                    ColumnSet = new ColumnSet("sdkmessageid", "name"),
                    TopCount = 1
                };
                query.Criteria.AddCondition("name", ConditionOperator.Equal, requiredMessage);
                var result = orgService.RetrieveMultiple(query);
                messageFound = result?.Entities?.Any(e =>
                    string.Equals(e.GetAttributeValue<string>("name"), requiredMessage, StringComparison.Ordinal)) == true;
            }
            catch
            {
                messageFound = false;
            }

            if (missingTables.Count == 0 && messageFound)
                return null;

            var parts = new List<string>();
            if (missingTables.Count > 0)
                parts.Add($"missing table(s): {string.Join(", ", missingTables)}");
            if (!messageFound)
                parts.Add($"missing SDK message: {requiredMessage}");

            return McpToolResults.Error(
                $"Cannot execute '{actionName}' in this environment because required first-party components are absent ({string.Join("; ", parts)}).",
                "This operation requires Dynamics 365 Sales / Customer Service tables and SDK messages to be installed in the target organization.",
                new
                {
                    errorKind = "missing_table_or_message",
                    action = actionName,
                    missingTables = missingTables.ToArray(),
                    missingMessages = messageFound ? Array.Empty<string>() : new[] { requiredMessage }
                });
        }

        private static bool TryConvertKeyAttributeValue(
            AttributeMetadata attrMeta,
            JsonElement jsonVal,
            out object? converted,
            out string? error)
        {
            converted = null;
            error = null;

            if (jsonVal.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                error = "Alternate key value cannot be null.";
                return false;
            }
            if (jsonVal.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                error = "Alternate key value must be a scalar value.";
                return false;
            }

            switch (attrMeta.AttributeType)
            {
                case AttributeTypeCode.String:
                case AttributeTypeCode.Memo:
                    if (jsonVal.ValueKind == JsonValueKind.String)
                    {
                        // Preserve leading zeros and exact string formatting (e.g., "001" stays "001").
                        converted = jsonVal.GetString() ?? "";
                        return true;
                    }
                    error = $"Expected a JSON string for String attribute '{attrMeta.LogicalName}' (got {jsonVal.ValueKind}).";
                    return false;

                case AttributeTypeCode.Integer:
                    if (jsonVal.ValueKind == JsonValueKind.Number && jsonVal.TryGetInt32(out var intVal))
                    {
                        converted = intVal;
                        return true;
                    }
                    if (jsonVal.ValueKind == JsonValueKind.String &&
                        int.TryParse(jsonVal.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                    {
                        converted = parsedInt;
                        return true;
                    }
                    error = $"Expected a 32-bit integer for Integer attribute '{attrMeta.LogicalName}'.";
                    return false;

                case AttributeTypeCode.BigInt:
                    if (jsonVal.ValueKind == JsonValueKind.Number && jsonVal.TryGetInt64(out var longVal))
                    {
                        converted = longVal;
                        return true;
                    }
                    if (jsonVal.ValueKind == JsonValueKind.String &&
                        long.TryParse(jsonVal.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLong))
                    {
                        converted = parsedLong;
                        return true;
                    }
                    error = $"Expected a 64-bit integer for BigInt attribute '{attrMeta.LogicalName}'.";
                    return false;

                case AttributeTypeCode.Decimal:
                    if (jsonVal.ValueKind == JsonValueKind.Number && jsonVal.TryGetDecimal(out var decVal))
                    {
                        converted = decVal;
                        return true;
                    }
                    if (jsonVal.ValueKind == JsonValueKind.String &&
                        decimal.TryParse(jsonVal.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedDec))
                    {
                        converted = parsedDec;
                        return true;
                    }
                    error = $"Expected a decimal number for Decimal attribute '{attrMeta.LogicalName}'.";
                    return false;

                case AttributeTypeCode.DateTime:
                    if (jsonVal.ValueKind == JsonValueKind.String &&
                        DateTime.TryParse(jsonVal.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dtVal))
                    {
                        converted = dtVal;
                        return true;
                    }
                    error = $"Expected an ISO-8601 DateTime string for DateTime attribute '{attrMeta.LogicalName}'.";
                    return false;

                case AttributeTypeCode.Lookup:
                case AttributeTypeCode.Customer:
                case AttributeTypeCode.Owner:
                    if (jsonVal.ValueKind == JsonValueKind.String && Guid.TryParse(jsonVal.GetString(), out var lookupId) && lookupId != Guid.Empty)
                    {
                        var targets = (attrMeta as LookupAttributeMetadata)?.Targets;
                        converted = targets is { Length: 1 }
                            ? new EntityReference(targets[0], lookupId)
                            : lookupId;
                        return true;
                    }
                    error = $"Expected a non-empty GUID string for Lookup attribute '{attrMeta.LogicalName}'.";
                    return false;

                case AttributeTypeCode.Uniqueidentifier:
                    if (jsonVal.ValueKind == JsonValueKind.String && Guid.TryParse(jsonVal.GetString(), out var guidVal) && guidVal != Guid.Empty)
                    {
                        converted = guidVal;
                        return true;
                    }
                    error = $"Expected a non-empty GUID string for Uniqueidentifier attribute '{attrMeta.LogicalName}'.";
                    return false;

                case AttributeTypeCode.Picklist:
                case AttributeTypeCode.State:
                case AttributeTypeCode.Status:
                    if (jsonVal.ValueKind == JsonValueKind.Number && jsonVal.TryGetInt32(out var optVal))
                    {
                        converted = new OptionSetValue(optVal);
                        return true;
                    }
                    if (jsonVal.ValueKind == JsonValueKind.String &&
                        int.TryParse(jsonVal.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedOpt))
                    {
                        converted = new OptionSetValue(parsedOpt);
                        return true;
                    }
                    error = $"Expected an integer option value for Picklist attribute '{attrMeta.LogicalName}'.";
                    return false;

                default:
                    error = $"Attribute type '{attrMeta.AttributeType}' is not supported as an alternate key.";
                    return false;
            }
        }

        private static bool IsInvalidKeyMessage(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return false;
            return message.Contains("alternate key", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("key attribute", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("key with attributes", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("does not exist on entity", StringComparison.OrdinalIgnoreCase);
        }

        private static ColumnSet BuildColumnSet(IOrganizationService orgService, string entityName, string columns)
        {
            if (string.IsNullOrWhiteSpace(columns))
                return new ColumnSet(true);

            var cols = new List<string>();
            foreach (var column in columns.Split(',').Select(c => c.Trim()).Where(c => !string.IsNullOrEmpty(c)))
            {
                var resolved = DisplayNameFirstResolver.ResolveAttribute(orgService, entityName, column, "manage_data(resource='record', action='read_by_key')");
                if (!resolved.IsSuccess)
                    throw new ArgumentException($"Column '{column}': {resolved.Error}", nameof(columns));
                cols.Add(resolved.Value.LogicalName);
            }

            return cols.Count > 0 ? new ColumnSet([.. cols]) : new ColumnSet(true);
        }

        private static Dictionary<string, string> FormatRecordFields(Entity entity)
        {
            return entity.Attributes
                .OrderBy(a => a.Key, StringComparer.Ordinal)
                .ToDictionary(
                    attr => attr.Key,
                    attr => DataverseValueFormatter.FormatValue(entity, attr.Key));
        }

        private static string FormatKeySummary(Dictionary<string, object?> keys) =>
            string.Join(", ", keys.Select(kvp => $"{kvp.Key}={kvp.Value}"));

        private static object? FormatEntityRef(EntityReference? reference) =>
            reference == null
                ? null
                : new
                {
                    id = reference.Id.ToString("D"),
                    logicalName = reference.LogicalName,
                    name = reference.Name ?? ""
                };

        private static object? FormatStateStatus(Entity? entity)
        {
            if (entity == null) return null;
            var state = entity.GetAttributeValue<OptionSetValue>("statecode")?.Value;
            var status = entity.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
            entity.FormattedValues.TryGetValue("statecode", out var stateLabel);
            entity.FormattedValues.TryGetValue("statuscode", out var statusLabel);
            return new
            {
                state,
                stateLabel = stateLabel ?? "",
                status,
                statusLabel = statusLabel ?? ""
            };
        }

        private static string DescribeEmailStatus(int? stateCode, int? statusCode) => (stateCode, statusCode) switch
        {
            (0, 1) => "Draft",
            (0, 6) => "PendingSend",
            (0, 7) => "Sending",
            (0, 8) => "Failed",
            (1, 2) => "Completed",
            (1, 3) => "Sent",
            (1, 4) => "Received",
            (2, 5) => "Canceled",
            _ => $"State={stateCode}/Status={statusCode}"
        };

        private static (string ResultStatus, string DeliveryStatus) ClassifyEmailDeliveryStatus(int? stateCode, int? statusCode)
        {
            if (statusCode == 3 || stateCode == 1)
                return ("sent", "sent");
            if (statusCode is 6 or 7)
                return ("accepted", "pending");
            return ("accepted", "unknown");
        }
    }
}
