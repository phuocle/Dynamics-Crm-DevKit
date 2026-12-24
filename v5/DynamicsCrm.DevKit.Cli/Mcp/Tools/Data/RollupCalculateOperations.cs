#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    /// <summary>
    /// On-demand rollup column calculation for DEVKIT-ROLLUP-001 (L231.1 / L435.1).
    /// Executes CalculateRollupFieldRequest for a validated rollup column (SourceType == 2)
    /// on a specific record without ever overwriting the column via Update.
    /// In dry-run mode, validates metadata and returns a preview with 0 calculate/write calls.
    /// </summary>
    internal static class RollupCalculateOperations
    {
        private const int RollupSourceType = 2;
        private const int ObjectDoesNotExistErrorCode = unchecked((int)0x80040217);

        internal static readonly string[] PayloadKeys = ["field_name", "column_name", "attribute_name"];

        internal static Task<CallToolResult> ExecuteAsync(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken = default)
            => Task.FromResult(Execute(conn, entityName, recordId, payload, cancellationToken));

        internal static CallToolResult Execute(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(conn);
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(entityName))
            {
                return McpToolResults.Error(
                    "entity_name is required for action='calculate_rollup'.",
                    "Specify the table logical or display name (e.g. entity_name='account').");
            }

            if (string.IsNullOrWhiteSpace(recordId) ||
                !Guid.TryParse(recordId.Trim(), out var parsedRecordId) ||
                parsedRecordId == Guid.Empty)
            {
                return McpToolResults.Error(
                    string.IsNullOrWhiteSpace(recordId)
                        ? "record_id (valid non-empty GUID) is required for action='calculate_rollup'."
                        : $"Invalid record_id '{recordId.Trim()}': expected a valid non-empty GUID.",
                    "Pass the target record's GUID in record_id.");
            }

            var (fieldName, fieldError) = ResolveFieldName(payload);
            if (fieldError != null)
            {
                return McpToolResults.Error(
                    fieldError,
                    "Pass the rollup column logical name in payload.field_name (e.g. payload={\"field_name\":\"new_total\"}).");
            }

            try
            {
                var orgService = conn.OrgService;

                var resolved = DisplayNameFirstResolver.ResolveEntity(
                    orgService,
                    entityName.Trim(),
                    "manage_data(resource='record', action='calculate_rollup')",
                    matchMode: EntityNameMatchMode.ExactLogicalNameFirst);
                if (!resolved.IsSuccess)
                {
                    return McpToolResults.Error(
                        resolved.Error ?? $"Table '{entityName.Trim()}' was not found.",
                        "Use inspect_metadata(resource='tables') to discover valid table names.");
                }

                var logicalEntityName = resolved.Value.LogicalName;
                cancellationToken.ThrowIfCancellationRequested();

                // Verify target attribute exists and is a rollup column (SourceType == 2).
                AttributeMetadata? attrMeta;
                try
                {
                    var attrResp = (RetrieveAttributeResponse)DataverseMutationExecutor.ExecuteReadOnly(
                        orgService,
                        new RetrieveAttributeRequest
                        {
                            EntityLogicalName = logicalEntityName,
                            LogicalName = fieldName!,
                            RetrieveAsIfPublished = true
                        });
                    attrMeta = attrResp?.AttributeMetadata;
                }
                catch (Exception ex) when (IsNotFoundException(ex))
                {
                    return McpToolResults.Error(
                        $"Attribute '{fieldName}' was not found on table '{logicalEntityName}'.",
                        $"Use inspect_metadata(resource='tables', name='{logicalEntityName}') to inspect valid rollup columns.",
                        new
                        {
                            errorKind = "attribute_not_found",
                            entity = logicalEntityName,
                            fieldName
                        });
                }

                if (attrMeta == null)
                {
                    return McpToolResults.Error(
                        $"Attribute '{fieldName}' was not found on table '{logicalEntityName}'.",
                        $"Use inspect_metadata(resource='tables', name='{logicalEntityName}') to inspect valid rollup columns.",
                        new
                        {
                            errorKind = "attribute_not_found",
                            entity = logicalEntityName,
                            fieldName
                        });
                }

                var canonicalFieldName = string.IsNullOrWhiteSpace(attrMeta.LogicalName)
                    ? fieldName!
                    : attrMeta.LogicalName;

                if (attrMeta.SourceType != RollupSourceType)
                {
                    var actualSourceType = attrMeta.SourceType ?? 0;
                    var sourceTypeLabel = DescribeSourceType(actualSourceType);
                    return McpToolResults.Error(
                        $"Attribute '{logicalEntityName}.{canonicalFieldName}' is not a rollup column (SourceType={actualSourceType}: {sourceTypeLabel}). CalculateRollupField requires a rollup column (SourceType=2).",
                        "Specify a rollup column (SourceType=2) in payload.field_name.",
                        new
                        {
                            errorKind = "not_rollup_column",
                            entity = logicalEntityName,
                            fieldName = canonicalFieldName,
                            sourceType = actualSourceType,
                            sourceTypeLabel
                        });
                }

                // Dry-run: never invoke CalculateRollupField (0 writes / 0 calculate calls).
                if (conn.Options.DryRun || conn.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would execute CalculateRollupField for '{logicalEntityName}.{canonicalFieldName}' on record '{parsedRecordId:D}'.",
                        new
                        {
                            action = "calculate_rollup",
                            status = "not_executed",
                            dryRun = true,
                            entity = logicalEntityName,
                            recordId = parsedRecordId.ToString("D"),
                            fieldName = canonicalFieldName,
                            attributeType = attrMeta.AttributeType?.ToString(),
                            sourceType = attrMeta.SourceType
                        });
                }

                cancellationToken.ThrowIfCancellationRequested();

                var request = new CalculateRollupFieldRequest
                {
                    Target = new EntityReference(logicalEntityName, parsedRecordId),
                    FieldName = canonicalFieldName
                };

                OrganizationResponse response;
                try
                {
                    response = DataverseMutationExecutor.Execute(conn.Context, orgService, request);
                }
                catch (Exception ex) when (IsNotFoundException(ex))
                {
                    return McpToolResults.Error(
                        $"Record '{parsedRecordId:D}' was not found on table '{logicalEntityName}'.",
                        "Verify the record GUID and table logical name.",
                        new
                        {
                            errorKind = "record_not_found",
                            entity = logicalEntityName,
                            recordId = parsedRecordId.ToString("D"),
                            fieldName = canonicalFieldName
                        });
                }
                catch (FaultException<OrganizationServiceFault> fex)
                {
                    var faultCode = fex.Detail?.ErrorCode;
                    return McpToolResults.Error(
                        $"CalculateRollupField failed for '{logicalEntityName}.{canonicalFieldName}' on record '{parsedRecordId:D}': {fex.Message}",
                        "Verify the rollup definition, related records, and user privileges.",
                        new
                        {
                            errorKind = "calculation_fault",
                            entity = logicalEntityName,
                            recordId = parsedRecordId.ToString("D"),
                            fieldName = canonicalFieldName,
                            errorCode = faultCode
                        });
                }

                var resultEntity = ExtractResultEntity(response);
                var rawValue = resultEntity != null && resultEntity.Contains(canonicalFieldName)
                    ? resultEntity[canonicalFieldName]
                    : null;
                var value = NormalizeCalculatedValue(rawValue);

                string? formattedValue = null;
                if (resultEntity?.FormattedValues != null &&
                    resultEntity.FormattedValues.TryGetValue(canonicalFieldName, out var fv))
                {
                    formattedValue = fv;
                }

                var lastCalculatedOn = ExtractLastCalculatedOn(resultEntity, canonicalFieldName);
                var state = ExtractRollupState(resultEntity, canonicalFieldName);
                var stateLabel = state.HasValue ? DescribeRollupState(state.Value) : null;
                int? errorCode = state.HasValue && state.Value >= 2 ? state.Value : null;

                var calculationStatus = state.HasValue && state.Value >= 2
                    ? "calculation_error"
                    : "calculated";

                var summaryValue = formattedValue ?? (value?.ToString() ?? "null");
                var statePart = stateLabel != null ? $" (state={stateLabel})" : "";
                var summary = $"Calculated rollup '{logicalEntityName}.{canonicalFieldName}' on record '{parsedRecordId:D}': {summaryValue}{statePart}.";

                return McpToolResults.Success(
                    summary,
                    new
                    {
                        action = "calculate_rollup",
                        status = calculationStatus,
                        entity = logicalEntityName,
                        recordId = parsedRecordId.ToString("D"),
                        fieldName = canonicalFieldName,
                        attributeType = attrMeta.AttributeType?.ToString(),
                        value,
                        formattedValue,
                        state,
                        stateLabel,
                        lastCalculatedOn,
                        errorCode
                    },
                    errorCode.HasValue
                        ? $"Rollup calculation reported state '{stateLabel}' (code {errorCode.Value}). Check rollup definition and related data."
                        : null);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return McpToolResults.Error(
                    $"Failed to calculate rollup '{fieldName}' on '{entityName}': {ex.Message}",
                    "Verify the table, record GUID, rollup column name, and connection permissions.");
            }
        }

        private static (string? FieldName, string? Error) ResolveFieldName(McpPayload payload)
        {
            var candidates = new List<(string Key, string Value)>();
            foreach (var key in PayloadKeys)
            {
                var raw = payload.GetNullableString(key);
                if (!string.IsNullOrWhiteSpace(raw))
                    candidates.Add((key, raw.Trim()));
            }

            if (candidates.Count == 0)
                return (null, "payload.field_name is required for action='calculate_rollup'.");

            var first = candidates[0].Value;
            for (var i = 1; i < candidates.Count; i++)
            {
                if (!string.Equals(first, candidates[i].Value, StringComparison.OrdinalIgnoreCase))
                {
                    return (null,
                        $"Conflicting field names provided ({candidates[0].Key}='{first}', {candidates[i].Key}='{candidates[i].Value}'). Provide payload.field_name once.");
                }
            }

            return (first.ToLowerInvariant(), null);
        }

        private static bool IsNotFoundException(Exception ex) =>
            McpDeletePipeline.IsNotFoundException(ex) ||
            (ex is FaultException<OrganizationServiceFault> f && f.Detail?.ErrorCode == ObjectDoesNotExistErrorCode);

        private static Entity? ExtractResultEntity(OrganizationResponse? response)
        {
            if (response is CalculateRollupFieldResponse calcResp)
                return calcResp.Entity;
            if (response?.Results != null &&
                response.Results.TryGetValue("Entity", out var entityObj) &&
                entityObj is Entity entity)
                return entity;
            return null;
        }

        private static object? NormalizeCalculatedValue(object? raw) => raw switch
        {
            null => null,
            Money m => m.Value,
            DateTime dt => dt.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture)
                : dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            OptionSetValue osv => osv.Value,
            EntityReference er => er.Id.ToString("D"),
            _ => raw
        };

        private static string? ExtractLastCalculatedOn(Entity? entity, string fieldName)
        {
            if (entity == null) return null;
            var dateAttr = $"{fieldName}_date";
            if (!entity.Contains(dateAttr) || entity[dateAttr] == null)
                return null;

            if (entity[dateAttr] is DateTime dt)
            {
                return dt.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture)
                    : dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
            }

            return entity[dateAttr]?.ToString();
        }

        private static int? ExtractRollupState(Entity? entity, string fieldName)
        {
            if (entity == null) return null;
            var stateAttr = $"{fieldName}_state";
            if (!entity.Contains(stateAttr) || entity[stateAttr] == null)
                return null;

            return entity[stateAttr] switch
            {
                int i => i,
                OptionSetValue osv => osv.Value,
                _ => null
            };
        }

        private static string DescribeSourceType(int sourceType) => sourceType switch
        {
            0 => "Simple",
            1 => "Calculated",
            2 => "Rollup",
            3 => "Formula",
            _ => "Unknown"
        };

        private static string DescribeRollupState(int state) => state switch
        {
            0 => "NotCalculated",
            1 => "Calculated",
            2 => "OverflowError",
            3 => "OtherError",
            4 => "RetryLimitExceededError",
            5 => "HierarchicalRecursionLimitReachedError",
            6 => "LoopDetectedError",
            _ => $"Unknown({state})"
        };
    }
}
