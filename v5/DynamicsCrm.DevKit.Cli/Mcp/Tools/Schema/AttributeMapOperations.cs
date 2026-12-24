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
using System.Linq;
using System.ServiceModel;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    internal static class AttributeMapOperations
    {
        public static readonly string[] AllowedKeys =
        [
            "source_entity",
            "target_entity",
            "source_attribute",
            "target_attribute",
            "entity_map_id",
            "attribute_map_id",
            "include_system",
            "max_records",
            "publish"
        ];

        private const int DefaultMaxRecords = 200;
        private const int MaxRecordsUpperBound = 5000;

        private static readonly string[] EntityMapColumns =
        [
            "entitymapid",
            "sourceentityname",
            "targetentityname",
            "ismanaged"
        ];

        private static readonly string[] AttributeMapColumns =
        [
            "attributemapid",
            "entitymapid",
            "sourceattributename",
            "targetattributename",
            "issystem",
            "ismanaged",
            "parentattributemapid"
        ];

        private static readonly HashSet<string> BlockedSystemAttributes = new(StringComparer.OrdinalIgnoreCase)
        {
            "createdon",
            "createdby",
            "createdonbehalfby",
            "modifiedon",
            "modifiedby",
            "modifiedonbehalfby",
            "versionnumber",
            "statecode",
            "statuscode",
            "overriddencreatedon",
            "importsequencenumber",
            "timezoneruleversionnumber",
            "utcconversiontimezonecode",
            "owningbusinessunit",
            "owningteam",
            "owninguser",
            "organizationid"
        };

        private static readonly HashSet<AttributeTypeCode> DirectMatchTypes =
        [
            AttributeTypeCode.String,
            AttributeTypeCode.Memo,
            AttributeTypeCode.Integer,
            AttributeTypeCode.BigInt,
            AttributeTypeCode.Decimal,
            AttributeTypeCode.Double,
            AttributeTypeCode.Money,
            AttributeTypeCode.DateTime,
            AttributeTypeCode.Boolean,
            AttributeTypeCode.Uniqueidentifier
        ];

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? entityName,
            string? name,
            string? solutionName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var normalizedAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
            if (normalizedAction is not ("list" or "detail" or "create" or "delete"))
            {
                return McpToolResults.Error(
                    $"Invalid action '{action?.Trim()}' for resource 'attribute_map'.",
                    "Valid actions: 'list' (default), 'detail', 'create', 'delete'.");
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return normalizedAction switch
                {
                    "list" => HandleList(conn, entityName, payload, cancellationToken),
                    "detail" => HandleDetail(conn, entityName, name, payload, cancellationToken),
                    "create" => HandleCreate(conn, entityName, solutionName, payload, cancellationToken),
                    _ => await HandleDeleteAsync(conn, entityName, name, payload, askUser, cancellationToken).ConfigureAwait(false)
                };
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(
                    ex.Message,
                    "Check payload types and retry. Call read_instruction(name='docs://schema_tools_guide', section='attribute_map') for field details.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(
            ConnectionBundle conn,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var sourceEntity = ResolveSourceEntity(entityName, payload);
            var targetEntity = NormalizeLogicalName(payload.GetString("target_entity"));
            var sourceAttrFilter = NormalizeLogicalName(payload.GetString("source_attribute"));
            var targetAttrFilter = NormalizeLogicalName(payload.GetString("target_attribute"));
            var includeSystem = payload.GetBool("include_system", false);
            var maxRecords = payload.GetInt("max_records", DefaultMaxRecords);
            if (maxRecords < 1 || maxRecords > MaxRecordsUpperBound)
                return McpToolResults.Error($"payload.max_records must be between 1 and {MaxRecordsUpperBound}.");

            if (!TryParseOptionalGuid(payload.GetString("entity_map_id"), "entity_map_id", out var entityMapId, out var guidError))
                return guidError!;

            cancellationToken.ThrowIfCancellationRequested();
            var orgService = conn.OrgService;
            var hasEntityMapFilter = entityMapId.HasValue || !string.IsNullOrEmpty(sourceEntity) || !string.IsNullOrEmpty(targetEntity);

            var entityMaps = QueryEntityMaps(orgService, entityMapId, sourceEntity, targetEntity);
            var entityMapsById = entityMaps.ToDictionary(GetEntityMapId, e => e);

            if (hasEntityMapFilter && entityMapsById.Count == 0)
            {
                return McpToolResults.Success(
                    "Found 0 attribute map(s).",
                    new
                    {
                        action = "list",
                        status = "success",
                        sourceEntity = EmptyToNull(sourceEntity),
                        targetEntity = EmptyToNull(targetEntity),
                        entityMapId,
                        includeSystem,
                        totalCount = 0,
                        attributeMaps = Array.Empty<object>()
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            var attrQuery = new QueryExpression("attributemap")
            {
                ColumnSet = new ColumnSet(AttributeMapColumns),
                TopCount = maxRecords
            };
            if (hasEntityMapFilter)
            {
                if (entityMapsById.Count == 1)
                    attrQuery.Criteria.AddCondition("entitymapid", ConditionOperator.Equal, entityMapsById.Keys.First());
                else
                    attrQuery.Criteria.AddCondition("entitymapid", ConditionOperator.In, entityMapsById.Keys.Cast<object>().ToArray());
            }
            if (!includeSystem)
                attrQuery.Criteria.AddCondition("issystem", ConditionOperator.NotEqual, true);
            if (!string.IsNullOrEmpty(sourceAttrFilter))
                attrQuery.Criteria.AddCondition("sourceattributename", ConditionOperator.Equal, sourceAttrFilter);
            if (!string.IsNullOrEmpty(targetAttrFilter))
                attrQuery.Criteria.AddCondition("targetattributename", ConditionOperator.Equal, targetAttrFilter);

            var rawMaps = (IEnumerable<Entity>?)orgService.RetrieveMultiple(attrQuery)?.Entities ?? Array.Empty<Entity>();

            var filtered = rawMaps
                .Where(e =>
                {
                    var mapEntityMapId = GetAttributeMapEntityMapId(e);
                    if (hasEntityMapFilter && (!mapEntityMapId.HasValue || !entityMapsById.ContainsKey(mapEntityMapId.Value)))
                        return false;
                    if (!includeSystem && e.GetAttributeValue<bool>("issystem"))
                        return false;
                    if (!string.IsNullOrEmpty(sourceAttrFilter) &&
                        !string.Equals(e.GetAttributeValue<string>("sourceattributename"), sourceAttrFilter, StringComparison.OrdinalIgnoreCase))
                        return false;
                    if (!string.IsNullOrEmpty(targetAttrFilter) &&
                        !string.Equals(e.GetAttributeValue<string>("targetattributename"), targetAttrFilter, StringComparison.OrdinalIgnoreCase))
                        return false;
                    return true;
                })
                .Select(e =>
                {
                    var mapEntityMapId = GetAttributeMapEntityMapId(e);
                    Entity? parentEntityMap = null;
                    if (mapEntityMapId.HasValue)
                        entityMapsById.TryGetValue(mapEntityMapId.Value, out parentEntityMap);
                    return BuildMapProjection(e, parentEntityMap);
                })
                .OrderBy(m => m.SourceEntity ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.TargetEntity ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.SourceAttribute ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.TargetAttribute ?? "", StringComparer.OrdinalIgnoreCase)
                .Take(maxRecords)
                .Select(FormatProjection)
                .ToArray();

            return McpToolResults.Success(
                $"Found {filtered.Length} attribute map(s).",
                new
                {
                    action = "list",
                    status = "success",
                    sourceEntity = EmptyToNull(sourceEntity),
                    targetEntity = EmptyToNull(targetEntity),
                    entityMapId,
                    includeSystem,
                    totalCount = filtered.Length,
                    attributeMaps = filtered
                });
        }

        private static CallToolResult HandleDetail(
            ConnectionBundle conn,
            string? entityName,
            string? name,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var resolved = ResolveTargetAttributeMap(conn.OrgService, entityName, name, payload, "detail");
            if (resolved.Error != null)
                return resolved.Error;

            var p = resolved.Projection!;
            return McpToolResults.Success(
                $"Attribute map '{p.SourceEntity}.{p.SourceAttribute}' -> '{p.TargetEntity}.{p.TargetAttribute}' ({p.AttributeMapId}).",
                new
                {
                    action = "detail",
                    status = "success",
                    attributeMapId = p.AttributeMapId,
                    entityMapId = p.EntityMapId,
                    sourceEntity = p.SourceEntity,
                    targetEntity = p.TargetEntity,
                    sourceAttribute = p.SourceAttribute,
                    targetAttribute = p.TargetAttribute,
                    isSystem = p.IsSystem,
                    isManaged = p.IsManaged,
                    parentAttributeMapId = p.ParentAttributeMapId
                });
        }

        private static CallToolResult HandleCreate(
            ConnectionBundle conn,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var sourceEntity = ResolveSourceEntity(entityName, payload);
            var targetEntity = NormalizeLogicalName(payload.GetString("target_entity"));
            var sourceAttribute = NormalizeLogicalName(payload.GetString("source_attribute"));
            var targetAttribute = NormalizeLogicalName(payload.GetString("target_attribute"));

            if (string.IsNullOrEmpty(sourceEntity) || string.IsNullOrEmpty(targetEntity) ||
                string.IsNullOrEmpty(sourceAttribute) || string.IsNullOrEmpty(targetAttribute))
            {
                return McpToolResults.Error(
                    "source_entity (or entity_name), target_entity, source_attribute, and target_attribute are required for attribute_map create.",
                    "Example: payload={ source_entity: 'account', target_entity: 'contact', source_attribute: 'address1_city', target_attribute: 'address1_city' }.");
            }

            if (!TryParseOptionalGuid(payload.GetString("entity_map_id"), "entity_map_id", out var explicitEntityMapId, out var guidError))
                return guidError!;

            var publishRequested = payload.GetBool("publish", true) && !PublishHelper.IsPublishSuppressed;
            var orgService = conn.OrgService;

            // 1. Resolve exact direction entitymap (source -> target). Never allow reverse direction.
            cancellationToken.ThrowIfCancellationRequested();
            Entity? entityMap = null;
            if (explicitEntityMapId.HasValue)
            {
                var explicitMatches = QueryEntityMaps(orgService, explicitEntityMapId.Value, null, null);
                var foundExplicit = explicitMatches.FirstOrDefault(e => GetEntityMapId(e) == explicitEntityMapId.Value);
                if (foundExplicit == null)
                {
                    return McpToolResults.Error(
                        $"Entity map '{explicitEntityMapId.Value}' was not found.",
                        "Verify entity_map_id or omit it to resolve automatically from source_entity -> target_entity.",
                        new
                        {
                            action = "create",
                            status = "entity_map_not_found",
                            reason = "entity_map_not_found",
                            executed = false,
                            entityMapId = explicitEntityMapId.Value,
                            sourceEntity,
                            targetEntity
                        });
                }

                var emSource = NormalizeLogicalName(foundExplicit.GetAttributeValue<string>("sourceentityname"));
                var emTarget = NormalizeLogicalName(foundExplicit.GetAttributeValue<string>("targetentityname"));
                if (string.Equals(emSource, targetEntity, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(emTarget, sourceEntity, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(sourceEntity, targetEntity, StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        $"Entity map '{explicitEntityMapId.Value}' has reverse direction '{emSource}' -> '{emTarget}', which does not match requested '{sourceEntity}' -> '{targetEntity}' (wrong_direction).",
                        $"Swap source_entity/target_entity to '{emSource}' -> '{emTarget}' or use an entity map with direction '{sourceEntity}' -> '{targetEntity}'.",
                        new
                        {
                            action = "create",
                            status = "wrong_direction",
                            reason = "wrong_direction",
                            executed = false,
                            entityMapId = explicitEntityMapId.Value,
                            sourceEntity,
                            targetEntity,
                            actualSourceEntity = emSource,
                            actualTargetEntity = emTarget
                        });
                }

                if (!string.Equals(emSource, sourceEntity, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(emTarget, targetEntity, StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        $"Entity map '{explicitEntityMapId.Value}' maps '{emSource}' -> '{emTarget}', not '{sourceEntity}' -> '{targetEntity}'.",
                        "Provide an entity_map_id that matches source_entity and target_entity.",
                        new
                        {
                            action = "create",
                            status = "entity_map_mismatch",
                            reason = "entity_map_mismatch",
                            executed = false,
                            entityMapId = explicitEntityMapId.Value,
                            sourceEntity,
                            targetEntity,
                            actualSourceEntity = emSource,
                            actualTargetEntity = emTarget
                        });
                }

                entityMap = foundExplicit;
            }
            else
            {
                var exactMatches = QueryEntityMaps(orgService, null, sourceEntity, targetEntity);
                entityMap = exactMatches.FirstOrDefault();
                if (entityMap == null)
                {
                    var reverseMatches = !string.Equals(sourceEntity, targetEntity, StringComparison.OrdinalIgnoreCase)
                        ? QueryEntityMaps(orgService, null, targetEntity, sourceEntity)
                        : [];
                    var reverseMap = reverseMatches.FirstOrDefault();
                    if (reverseMap != null)
                    {
                        var reverseId = GetEntityMapId(reverseMap);
                        return McpToolResults.Error(
                            $"No entity map exists in direction '{sourceEntity}' -> '{targetEntity}', but a reverse entity map exists for '{targetEntity}' -> '{sourceEntity}' (wrong_direction).",
                            $"Verify the 1:N relationship direction (parent -> child). Existing map '{reverseId}' maps '{targetEntity}' -> '{sourceEntity}'.",
                            new
                            {
                                action = "create",
                                status = "wrong_direction",
                                reason = "wrong_direction",
                                executed = false,
                                sourceEntity,
                                targetEntity,
                                reverseEntityMapId = reverseId
                            });
                    }

                    return McpToolResults.Error(
                        $"No entity map found for '{sourceEntity}' -> '{targetEntity}'.",
                        "Ensure a 1:N relationship exists between the source (parent) table and target (child) table.",
                        new
                        {
                            action = "create",
                            status = "entity_map_not_found",
                            reason = "entity_map_not_found",
                            executed = false,
                            sourceEntity,
                            targetEntity
                        });
                }
            }

            var entityMapId = GetEntityMapId(entityMap);

            // 2. Retrieve metadata for both tables and validate columns, system restrictions, type & length.
            cancellationToken.ThrowIfCancellationRequested();
            var sourceMeta = RetrieveEntityAttributes(orgService, sourceEntity);
            if (sourceMeta == null)
                return McpToolResults.Error($"Source table '{sourceEntity}' was not found.");

            var targetMeta = string.Equals(sourceEntity, targetEntity, StringComparison.OrdinalIgnoreCase)
                ? sourceMeta
                : RetrieveEntityAttributes(orgService, targetEntity);
            if (targetMeta == null)
                return McpToolResults.Error($"Target table '{targetEntity}' was not found.");

            if (targetMeta.IsCustomizable?.Value == false)
            {
                return McpToolResults.Error(
                    $"Target table '{targetEntity}' is not customizable (IsCustomizable=false).",
                    "Choose a customizable target table.",
                    new
                    {
                        action = "create",
                        status = "not_customizable",
                        reason = "not_customizable",
                        executed = false,
                        sourceEntity,
                        targetEntity
                    });
            }

            var sourceAttr = FindAttribute(sourceMeta, sourceAttribute);
            if (sourceAttr == null)
            {
                return McpToolResults.Error(
                    $"Source column '{sourceAttribute}' does not exist on table '{sourceEntity}'.",
                    "Call inspect_metadata(resource='tables', name='...') to verify column logical names.");
            }

            var targetAttr = FindAttribute(targetMeta, targetAttribute);
            if (targetAttr == null)
            {
                return McpToolResults.Error(
                    $"Target column '{targetAttribute}' does not exist on table '{targetEntity}'.",
                    "Call inspect_metadata(resource='tables', name='...') to verify column logical names.");
            }

            var sourceSystemBlock = ValidateMappableAttribute(sourceMeta, sourceAttr, isTarget: false);
            if (sourceSystemBlock != null)
            {
                return McpToolResults.Error(
                    $"Source column '{sourceEntity}.{sourceAttribute}' cannot be mapped: {sourceSystemBlock}.",
                    "Choose a non-system readable source column.",
                    new
                    {
                        action = "create",
                        status = "system_column_blocked",
                        reason = "system_column_blocked",
                        executed = false,
                        sourceEntity,
                        targetEntity,
                        sourceAttribute,
                        targetAttribute
                    });
            }

            var targetSystemBlock = ValidateMappableAttribute(targetMeta, targetAttr, isTarget: true);
            if (targetSystemBlock != null)
            {
                return McpToolResults.Error(
                    $"Target column '{targetEntity}.{targetAttribute}' cannot be mapped: {targetSystemBlock}.",
                    "Choose a writable non-system target column (IsValidForCreate=true).",
                    new
                    {
                        action = "create",
                        status = "system_column_blocked",
                        reason = "system_column_blocked",
                        executed = false,
                        sourceEntity,
                        targetEntity,
                        sourceAttribute,
                        targetAttribute
                    });
            }

            var compatError = ValidateAttributeCompatibility(sourceEntity, sourceAttr, targetEntity, targetAttr);
            if (compatError != null)
                return compatError;

            // 3. Check for duplicate or conflicting mappings on the resolved entitymap.
            cancellationToken.ThrowIfCancellationRequested();
            var existingMaps = QueryAttributeMapsForEntityMap(orgService, entityMapId);
            var exactDuplicate = existingMaps.FirstOrDefault(e =>
                string.Equals(e.GetAttributeValue<string>("sourceattributename"), sourceAttribute, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.GetAttributeValue<string>("targetattributename"), targetAttribute, StringComparison.OrdinalIgnoreCase));

            if (exactDuplicate != null)
            {
                var existingId = GetAttributeMapId(exactDuplicate);
                return McpToolResults.Success(
                    $"Attribute map '{sourceEntity}.{sourceAttribute}' -> '{targetEntity}.{targetAttribute}' already exists ({existingId}). No new mapping was created.",
                    new
                    {
                        action = "create",
                        status = "already_exists",
                        created = false,
                        attributeMapId = existingId,
                        entityMapId,
                        sourceEntity,
                        targetEntity,
                        sourceAttribute,
                        targetAttribute,
                        isSystem = exactDuplicate.GetAttributeValue<bool>("issystem"),
                        isManaged = exactDuplicate.GetAttributeValue<bool>("ismanaged")
                    });
            }

            var conflictingTarget = existingMaps.FirstOrDefault(e =>
                string.Equals(e.GetAttributeValue<string>("targetattributename"), targetAttribute, StringComparison.OrdinalIgnoreCase));

            if (conflictingTarget != null)
            {
                var conflictId = GetAttributeMapId(conflictingTarget);
                var conflictSource = conflictingTarget.GetAttributeValue<string>("sourceattributename");
                return McpToolResults.Error(
                    $"Target column '{targetEntity}.{targetAttribute}' is already mapped from '{sourceEntity}.{conflictSource}' on entity map '{entityMapId}' (target_already_mapped).",
                    "Delete the existing attribute map before creating a new mapping to the same target column.",
                    new
                    {
                        action = "create",
                        status = "target_already_mapped",
                        reason = "target_already_mapped",
                        executed = false,
                        existingAttributeMapId = conflictId,
                        existingSourceAttribute = conflictSource,
                        entityMapId,
                        sourceEntity,
                        targetEntity,
                        sourceAttribute,
                        targetAttribute
                    });
            }

            // 4. Dry-run preview (0 writes).
            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would create attribute map '{sourceEntity}.{sourceAttribute}' -> '{targetEntity}.{targetAttribute}' on entity map '{entityMapId}'.",
                    new
                    {
                        action = "create",
                        status = "not_executed",
                        executed = false,
                        entityMapId,
                        sourceEntity,
                        targetEntity,
                        sourceAttribute,
                        targetAttribute,
                        solutionName = EmptyToNull(solutionName),
                        publishRequested
                    });
            }

            // 5. Create attributemap, verify, and optionally publish.
            var newMap = new Entity("attributemap")
            {
                ["entitymapid"] = new EntityReference("entitymap", entityMapId),
                ["sourceattributename"] = sourceAttribute,
                ["targetattributename"] = targetAttribute
            };

            cancellationToken.ThrowIfCancellationRequested();
            var createdId = DataverseMutationExecutor.Create(conn.Context, orgService, newMap);

            var verifiedSource = sourceAttribute;
            var verifiedTarget = targetAttribute;
            var verified = TryRetrieveAttributeMap(orgService, createdId);
            if (verified != null)
            {
                verifiedSource = verified.GetAttributeValue<string>("sourceattributename") ?? sourceAttribute;
                verifiedTarget = verified.GetAttributeValue<string>("targetattributename") ?? targetAttribute;
            }

            var published = false;
            if (publishRequested)
            {
                var tablesToPublish = string.Equals(sourceEntity, targetEntity, StringComparison.OrdinalIgnoreCase)
                    ? new[] { sourceEntity }
                    : new[] { sourceEntity, targetEntity };
                published = PublishHelper.PublishEntities(conn.Context, orgService, tablesToPublish);
            }

            return McpToolResults.Success(
                $"Created attribute map '{sourceEntity}.{verifiedSource}' -> '{targetEntity}.{verifiedTarget}' ({createdId}).",
                new
                {
                    action = "create",
                    status = "created",
                    created = true,
                    attributeMapId = createdId,
                    entityMapId,
                    sourceEntity,
                    targetEntity,
                    sourceAttribute = verifiedSource,
                    targetAttribute = verifiedTarget,
                    publishRequested,
                    published
                });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? entityName,
            string? name,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var orgService = conn.OrgService;
            var publishRequested = payload.GetBool("publish", true) && !PublishHelper.IsPublishSuppressed;

            var resolved = ResolveTargetAttributeMap(orgService, entityName, name, payload, "delete");
            if (resolved.Error != null)
                return resolved.Error;

            var p = resolved.Projection!;

            if (p.IsSystem)
            {
                return McpToolResults.Error(
                    $"Cannot delete system attribute map '{p.AttributeMapId}' ('{p.SourceEntity}.{p.SourceAttribute}' -> '{p.TargetEntity}.{p.TargetAttribute}') (blocked_system).",
                    "System attribute maps are owned by Dataverse and cannot be deleted.",
                    new
                    {
                        action = "delete",
                        status = "blocked_system",
                        reason = "blocked_system",
                        executed = false,
                        attributeMapId = p.AttributeMapId,
                        entityMapId = p.EntityMapId,
                        sourceEntity = p.SourceEntity,
                        targetEntity = p.TargetEntity,
                        sourceAttribute = p.SourceAttribute,
                        targetAttribute = p.TargetAttribute,
                        isSystem = true,
                        isManaged = p.IsManaged
                    });
            }

            if (p.IsManaged)
            {
                return McpToolResults.Error(
                    $"Cannot delete managed attribute map '{p.AttributeMapId}' ('{p.SourceEntity}.{p.SourceAttribute}' -> '{p.TargetEntity}.{p.TargetAttribute}') (blocked_managed).",
                    "Uninstall the managed solution that owns this attribute map instead.",
                    new
                    {
                        action = "delete",
                        status = "blocked_managed",
                        reason = "blocked_managed",
                        executed = false,
                        attributeMapId = p.AttributeMapId,
                        entityMapId = p.EntityMapId,
                        sourceEntity = p.SourceEntity,
                        targetEntity = p.TargetEntity,
                        sourceAttribute = p.SourceAttribute,
                        targetAttribute = p.TargetAttribute,
                        isSystem = p.IsSystem,
                        isManaged = true
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would delete attribute map '{p.AttributeMapId}' ('{p.SourceEntity}.{p.SourceAttribute}' -> '{p.TargetEntity}.{p.TargetAttribute}'). Parent entity map '{p.EntityMapId}' will NOT be deleted.",
                    new
                    {
                        action = "delete",
                        status = "not_executed",
                        executed = false,
                        attributeMapId = p.AttributeMapId,
                        entityMapId = p.EntityMapId,
                        parentEntityMapPreserved = true,
                        sourceEntity = p.SourceEntity,
                        targetEntity = p.TargetEntity,
                        sourceAttribute = p.SourceAttribute,
                        targetAttribute = p.TargetAttribute,
                        publishRequested
                    });
            }

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Delete attribute map '{p.SourceEntity}.{p.SourceAttribute}' -> '{p.TargetEntity}.{p.TargetAttribute}' ({p.AttributeMapId}) in {envName}?\n" +
                $"Only this attribute map will be deleted; the shared parent entity map ({p.EntityMapId}) will NOT be deleted.",
                "confirmDeleteAttributeMap",
                "Yes, delete attribute map",
                $"Deleting attribute map '{p.SourceEntity}.{p.SourceAttribute}' -> '{p.TargetEntity}.{p.TargetAttribute}'",
                cancelledResult: new
                {
                    action = "delete",
                    status = "not_confirmed",
                    executed = false,
                    attributeMapId = p.AttributeMapId,
                    entityMapId = p.EntityMapId,
                    parentEntityMapPreserved = true,
                    sourceEntity = p.SourceEntity,
                    targetEntity = p.TargetEntity,
                    sourceAttribute = p.SourceAttribute,
                    targetAttribute = p.TargetAttribute
                },
                cancellationToken: cancellationToken,
                treatFalseAsDeclined: true).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            // Delete ONLY the attributemap record — NEVER delete the shared parent entitymap.
            DataverseMutationExecutor.Delete(conn.Context, orgService, "attributemap", p.AttributeMapId);

            var published = false;
            if (publishRequested && !string.IsNullOrWhiteSpace(p.SourceEntity) && !string.IsNullOrWhiteSpace(p.TargetEntity))
            {
                var tablesToPublish = string.Equals(p.SourceEntity, p.TargetEntity, StringComparison.OrdinalIgnoreCase)
                    ? new[] { p.SourceEntity }
                    : new[] { p.SourceEntity, p.TargetEntity };
                published = PublishHelper.PublishEntities(conn.Context, orgService, tablesToPublish);
            }

            return McpToolResults.Success(
                $"Deleted attribute map '{p.AttributeMapId}' ('{p.SourceEntity}.{p.SourceAttribute}' -> '{p.TargetEntity}.{p.TargetAttribute}'). Parent entity map '{p.EntityMapId}' was preserved.",
                new
                {
                    action = "delete",
                    status = "deleted",
                    deleted = true,
                    attributeMapId = p.AttributeMapId,
                    entityMapId = p.EntityMapId,
                    parentEntityMapPreserved = true,
                    sourceEntity = p.SourceEntity,
                    targetEntity = p.TargetEntity,
                    sourceAttribute = p.SourceAttribute,
                    targetAttribute = p.TargetAttribute,
                    publishRequested,
                    published
                });
        }

        // ── Validation helpers ────────────────────────────────────────────────

        private static string? ValidateMappableAttribute(EntityMetadata entityMeta, AttributeMetadata attr, bool isTarget)
        {
            var logicalName = attr.LogicalName ?? "";
            if (attr.IsPrimaryId == true ||
                (!string.IsNullOrWhiteSpace(entityMeta.PrimaryIdAttribute) &&
                 string.Equals(logicalName, entityMeta.PrimaryIdAttribute, StringComparison.OrdinalIgnoreCase)))
            {
                return "primary ID column is a system column and cannot be mapped";
            }

            if (BlockedSystemAttributes.Contains(logicalName))
                return $"'{logicalName}' is a protected system column";

            if (!string.IsNullOrWhiteSpace(attr.AttributeOf))
                return $"'{logicalName}' is a virtual/backing column of '{attr.AttributeOf}'";

            if (isTarget)
            {
                if (attr.IsValidForCreate == false)
                    return "target column has IsValidForCreate=false";
                if (attr.IsValidForCreate == false && attr.IsValidForUpdate == false)
                    return "target column is not valid for create or update";
            }
            else
            {
                if (attr.IsValidForRead == false)
                    return "source column has IsValidForRead=false";
            }

            return null;
        }

        private static CallToolResult? ValidateAttributeCompatibility(
            string sourceEntity,
            AttributeMetadata sourceAttr,
            string targetEntity,
            AttributeMetadata targetAttr)
        {
            var sourceType = sourceAttr.AttributeType;
            var targetType = targetAttr.AttributeType;

            if (!sourceType.HasValue || !targetType.HasValue)
            {
                return IncompatibleTypeError(
                    sourceEntity, sourceAttr.LogicalName, sourceType?.ToString() ?? "Unknown",
                    targetEntity, targetAttr.LogicalName, targetType?.ToString() ?? "Unknown",
                    "Attribute metadata did not report a valid AttributeType.");
            }

            var typesCompatible = false;
            string? compatibilityReason = null;

            if (DirectMatchTypes.Contains(sourceType.Value) && sourceType.Value == targetType.Value)
            {
                typesCompatible = true;
            }
            else if ((sourceType.Value == AttributeTypeCode.Picklist && targetType.Value == AttributeTypeCode.Picklist) ||
                     (sourceAttr is MultiSelectPicklistAttributeMetadata && targetAttr is MultiSelectPicklistAttributeMetadata))
            {
                var sourceOpt = (sourceAttr as EnumAttributeMetadata)?.OptionSet;
                var targetOpt = (targetAttr as EnumAttributeMetadata)?.OptionSet;
                var sourceGlobal = sourceOpt?.IsGlobal == true;
                var targetGlobal = targetOpt?.IsGlobal == true;

                if (sourceGlobal || targetGlobal)
                {
                    if (sourceGlobal && targetGlobal &&
                        !string.IsNullOrWhiteSpace(sourceOpt?.Name) &&
                        string.Equals(sourceOpt.Name, targetOpt?.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        typesCompatible = true;
                    }
                    else
                    {
                        compatibilityReason =
                            $"Choice columns must share the same global OptionSet (source: '{sourceOpt?.Name ?? "(local)"}', target: '{targetOpt?.Name ?? "(local)"}').";
                    }
                }
                else
                {
                    typesCompatible = true;
                }
            }
            else if (IsLookupFamily(sourceType.Value) && IsLookupFamily(targetType.Value))
            {
                var sameFamily = sourceType.Value == targetType.Value ||
                                 (sourceType.Value is AttributeTypeCode.Lookup or AttributeTypeCode.Customer &&
                                  targetType.Value is AttributeTypeCode.Lookup or AttributeTypeCode.Customer);
                if (!sameFamily)
                {
                    compatibilityReason = $"Lookup family types '{sourceType.Value}' and '{targetType.Value}' are not compatible.";
                }
                else
                {
                    var sourceTargets = (sourceAttr as LookupAttributeMetadata)?.Targets;
                    var targetTargets = (targetAttr as LookupAttributeMetadata)?.Targets;
                    if (sourceTargets is { Length: > 0 } && targetTargets is { Length: > 0 })
                    {
                        var common = sourceTargets.Intersect(targetTargets, StringComparer.OrdinalIgnoreCase).Any();
                        if (common)
                            typesCompatible = true;
                        else
                            compatibilityReason =
                                $"Lookup columns share no common target table (source targets: [{string.Join(", ", sourceTargets)}], target targets: [{string.Join(", ", targetTargets)}]).";
                    }
                    else
                    {
                        typesCompatible = true;
                    }
                }
            }

            if (!typesCompatible)
            {
                return IncompatibleTypeError(
                    sourceEntity, sourceAttr.LogicalName, sourceType.Value.ToString(),
                    targetEntity, targetAttr.LogicalName, targetType.Value.ToString(),
                    compatibilityReason ?? $"Source type '{sourceType.Value}' is not compatible with target type '{targetType.Value}'.");
            }

            // Length check for String / Memo columns: target.MaxLength must be >= source.MaxLength.
            var sourceMaxLength = GetMaxLength(sourceAttr);
            var targetMaxLength = GetMaxLength(targetAttr);
            if (sourceMaxLength.HasValue && targetMaxLength.HasValue && targetMaxLength.Value < sourceMaxLength.Value)
            {
                return McpToolResults.Error(
                    $"Target column '{targetEntity}.{targetAttr.LogicalName}' max length ({targetMaxLength.Value}) is shorter than source column '{sourceEntity}.{sourceAttr.LogicalName}' max length ({sourceMaxLength.Value}) (incompatible_length).",
                    "Increase the target column max length so it is greater than or equal to the source column max length.",
                    new
                    {
                        action = "create",
                        status = "incompatible_length",
                        reason = "incompatible_length",
                        executed = false,
                        sourceEntity,
                        targetEntity,
                        sourceAttribute = sourceAttr.LogicalName,
                        targetAttribute = targetAttr.LogicalName,
                        sourceMaxLength = sourceMaxLength.Value,
                        targetMaxLength = targetMaxLength.Value
                    });
            }

            return null;
        }

        private static CallToolResult IncompatibleTypeError(
            string sourceEntity,
            string sourceAttribute,
            string sourceType,
            string targetEntity,
            string targetAttribute,
            string targetType,
            string reasonDetail) =>
            McpToolResults.Error(
                $"Incompatible column types for '{sourceEntity}.{sourceAttribute}' ({sourceType}) -> '{targetEntity}.{targetAttribute}' ({targetType}): {reasonDetail} (incompatible_type).",
                "Map columns with compatible Dataverse data types (e.g., String->String, Integer->Integer, Lookup->Lookup with a common target, Picklist->Picklist with the same global OptionSet).",
                new
                {
                    action = "create",
                    status = "incompatible_type",
                    reason = "incompatible_type",
                    executed = false,
                    sourceEntity,
                    targetEntity,
                    sourceAttribute,
                    targetAttribute,
                    sourceType,
                    targetType
                });

        private static bool IsLookupFamily(AttributeTypeCode typeCode) =>
            typeCode is AttributeTypeCode.Lookup or AttributeTypeCode.Customer or AttributeTypeCode.Owner;

        private static int? GetMaxLength(AttributeMetadata attr) => attr switch
        {
            StringAttributeMetadata s => s.MaxLength,
            MemoAttributeMetadata m => m.MaxLength,
            _ => null
        };

        // ── Query & resolution helpers ────────────────────────────────────────

        private sealed record AttributeMapProjection(
            Guid AttributeMapId,
            Guid? EntityMapId,
            string? SourceEntity,
            string? TargetEntity,
            string? SourceAttribute,
            string? TargetAttribute,
            bool IsSystem,
            bool IsManaged,
            Guid? ParentAttributeMapId);

        private static (AttributeMapProjection? Projection, CallToolResult? Error) ResolveTargetAttributeMap(
            IOrganizationService orgService,
            string? entityName,
            string? name,
            McpPayload payload,
            string actionLabel)
        {
            var rawAttrMapId = payload.GetString("attribute_map_id").Trim();
            Guid? attributeMapId = null;

            if (!string.IsNullOrEmpty(rawAttrMapId))
            {
                if (!Guid.TryParse(rawAttrMapId, out var parsed) || parsed == Guid.Empty)
                    return (null, McpToolResults.Error($"payload.attribute_map_id '{rawAttrMapId}' is not a valid GUID."));
                attributeMapId = parsed;
            }
            else if (!string.IsNullOrWhiteSpace(name) && Guid.TryParse(name.Trim(), out var parsedName) && parsedName != Guid.Empty)
            {
                attributeMapId = parsedName;
            }

            if (attributeMapId.HasValue)
            {
                var found = TryRetrieveAttributeMap(orgService, attributeMapId.Value);
                if (found == null)
                {
                    return (null, McpToolResults.Error(
                        $"Attribute map '{attributeMapId.Value}' was not found.",
                        "Verify attribute_map_id using manage_schema(resource='attribute_map', action='list')."));
                }

                var emId = GetAttributeMapEntityMapId(found);
                Entity? parentEntityMap = null;
                if (emId.HasValue)
                {
                    parentEntityMap = QueryEntityMaps(orgService, emId.Value, null, null)
                        .FirstOrDefault(e => GetEntityMapId(e) == emId.Value);
                }

                return (BuildMapProjection(found, parentEntityMap), null);
            }

            var sourceEntity = ResolveSourceEntity(entityName, payload);
            var targetEntity = NormalizeLogicalName(payload.GetString("target_entity"));
            var sourceAttribute = NormalizeLogicalName(payload.GetString("source_attribute"));
            var targetAttribute = NormalizeLogicalName(payload.GetString("target_attribute"));

            if (string.IsNullOrEmpty(sourceEntity) || string.IsNullOrEmpty(targetEntity) ||
                string.IsNullOrEmpty(sourceAttribute) || string.IsNullOrEmpty(targetAttribute))
            {
                return (null, McpToolResults.Error(
                    $"Specify payload.attribute_map_id (or name as GUID), or provide source_entity, target_entity, source_attribute, and target_attribute for attribute_map {actionLabel}."));
            }

            var entityMap = QueryEntityMaps(orgService, null, sourceEntity, targetEntity).FirstOrDefault();
            if (entityMap == null)
            {
                return (null, McpToolResults.Error(
                    $"No entity map found for '{sourceEntity}' -> '{targetEntity}'.",
                    "Verify source_entity and target_entity direction."));
            }

            var entityMapId = GetEntityMapId(entityMap);
            var match = QueryAttributeMapsForEntityMap(orgService, entityMapId)
                .FirstOrDefault(e =>
                    string.Equals(e.GetAttributeValue<string>("sourceattributename"), sourceAttribute, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.GetAttributeValue<string>("targetattributename"), targetAttribute, StringComparison.OrdinalIgnoreCase));

            if (match == null)
            {
                return (null, McpToolResults.Error(
                    $"Attribute map '{sourceEntity}.{sourceAttribute}' -> '{targetEntity}.{targetAttribute}' was not found on entity map '{entityMapId}'."));
            }

            return (BuildMapProjection(match, entityMap), null);
        }

        private static List<Entity> QueryEntityMaps(
            IOrganizationService orgService,
            Guid? entityMapId,
            string? sourceEntity,
            string? targetEntity)
        {
            var query = new QueryExpression("entitymap")
            {
                ColumnSet = new ColumnSet(EntityMapColumns)
            };
            if (entityMapId.HasValue)
                query.Criteria.AddCondition("entitymapid", ConditionOperator.Equal, entityMapId.Value);
            if (!string.IsNullOrEmpty(sourceEntity))
                query.Criteria.AddCondition("sourceentityname", ConditionOperator.Equal, sourceEntity);
            if (!string.IsNullOrEmpty(targetEntity))
                query.Criteria.AddCondition("targetentityname", ConditionOperator.Equal, targetEntity);

            var results = (IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? Array.Empty<Entity>();
            return results
                .Where(e =>
                {
                    if (entityMapId.HasValue && GetEntityMapId(e) != entityMapId.Value)
                        return false;
                    if (!string.IsNullOrEmpty(sourceEntity) &&
                        !string.Equals(e.GetAttributeValue<string>("sourceentityname"), sourceEntity, StringComparison.OrdinalIgnoreCase))
                        return false;
                    if (!string.IsNullOrEmpty(targetEntity) &&
                        !string.Equals(e.GetAttributeValue<string>("targetentityname"), targetEntity, StringComparison.OrdinalIgnoreCase))
                        return false;
                    return true;
                })
                .ToList();
        }

        private static List<Entity> QueryAttributeMapsForEntityMap(IOrganizationService orgService, Guid entityMapId)
        {
            var query = new QueryExpression("attributemap")
            {
                ColumnSet = new ColumnSet(AttributeMapColumns)
            };
            query.Criteria.AddCondition("entitymapid", ConditionOperator.Equal, entityMapId);

            var results = (IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? Array.Empty<Entity>();
            return results
                .Where(e => GetAttributeMapEntityMapId(e) == entityMapId)
                .ToList();
        }

        private static Entity? TryRetrieveAttributeMap(IOrganizationService orgService, Guid attributeMapId)
        {
            try
            {
                var retrieved = orgService.Retrieve("attributemap", attributeMapId, new ColumnSet(AttributeMapColumns));
                if (retrieved != null)
                    return retrieved;
            }
            catch (FaultException)
            {
                return null;
            }
            catch (KeyNotFoundException)
            {
                return null;
            }

            // Fallback to RetrieveMultiple if Retrieve returned null.
            var query = new QueryExpression("attributemap")
            {
                ColumnSet = new ColumnSet(AttributeMapColumns),
                TopCount = 1
            };
            query.Criteria.AddCondition("attributemapid", ConditionOperator.Equal, attributeMapId);
            return ((IEnumerable<Entity>?)orgService.RetrieveMultiple(query)?.Entities ?? Array.Empty<Entity>())
                .FirstOrDefault(e => GetAttributeMapId(e) == attributeMapId);
        }

        private static EntityMetadata? RetrieveEntityAttributes(IOrganizationService orgService, string logicalName)
        {
            var response = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = logicalName,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = true
            });
            return response.EntityMetadata;
        }

        private static AttributeMetadata? FindAttribute(EntityMetadata meta, string logicalName) =>
            (meta.Attributes ?? Array.Empty<AttributeMetadata>())
                .FirstOrDefault(a => string.Equals(a.LogicalName, logicalName, StringComparison.OrdinalIgnoreCase));

        private static AttributeMapProjection BuildMapProjection(Entity attrMap, Entity? entityMap)
        {
            var id = GetAttributeMapId(attrMap);
            var entityMapId = GetAttributeMapEntityMapId(attrMap) ?? (entityMap != null ? GetEntityMapId(entityMap) : null);
            var parentAttrMapRef = attrMap.GetAttributeValue<EntityReference>("parentattributemapid");
            return new AttributeMapProjection(
                AttributeMapId: id,
                EntityMapId: entityMapId,
                SourceEntity: entityMap?.GetAttributeValue<string>("sourceentityname"),
                TargetEntity: entityMap?.GetAttributeValue<string>("targetentityname"),
                SourceAttribute: attrMap.GetAttributeValue<string>("sourceattributename"),
                TargetAttribute: attrMap.GetAttributeValue<string>("targetattributename"),
                IsSystem: attrMap.GetAttributeValue<bool>("issystem"),
                IsManaged: attrMap.GetAttributeValue<bool>("ismanaged"),
                ParentAttributeMapId: parentAttrMapRef?.Id);
        }

        private static object FormatProjection(AttributeMapProjection p) => new
        {
            attributeMapId = p.AttributeMapId,
            entityMapId = p.EntityMapId,
            sourceEntity = p.SourceEntity,
            targetEntity = p.TargetEntity,
            sourceAttribute = p.SourceAttribute,
            targetAttribute = p.TargetAttribute,
            isSystem = p.IsSystem,
            isManaged = p.IsManaged,
            parentAttributeMapId = p.ParentAttributeMapId
        };

        private static Guid GetEntityMapId(Entity entityMap) =>
            entityMap.Id != Guid.Empty ? entityMap.Id : entityMap.GetAttributeValue<Guid>("entitymapid");

        private static Guid GetAttributeMapId(Entity attrMap) =>
            attrMap.Id != Guid.Empty ? attrMap.Id : attrMap.GetAttributeValue<Guid>("attributemapid");

        private static Guid? GetAttributeMapEntityMapId(Entity attrMap)
        {
            if (attrMap.TryGetAttributeValue<EntityReference>("entitymapid", out var er) && er != null && er.Id != Guid.Empty)
                return er.Id;
            if (attrMap.TryGetAttributeValue<Guid>("entitymapid", out var g) && g != Guid.Empty)
                return g;
            return null;
        }

        private static string ResolveSourceEntity(string? entityName, McpPayload payload)
        {
            var fromPayload = payload.GetString("source_entity");
            if (!string.IsNullOrWhiteSpace(fromPayload))
                return NormalizeLogicalName(fromPayload);
            return NormalizeLogicalName(entityName);
        }

        private static string NormalizeLogicalName(string? value) =>
            string.IsNullOrWhiteSpace(value) ? "" : value.Trim().ToLowerInvariant();

        private static string? EmptyToNull(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static bool TryParseOptionalGuid(string raw, string keyName, out Guid? parsed, out CallToolResult? error)
        {
            parsed = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
                return true;
            if (!Guid.TryParse(raw.Trim(), out var g) || g == Guid.Empty)
            {
                error = McpToolResults.Error($"payload.{keyName} '{raw.Trim()}' is not a valid GUID.");
                return false;
            }
            parsed = g;
            return true;
        }
    }
}
