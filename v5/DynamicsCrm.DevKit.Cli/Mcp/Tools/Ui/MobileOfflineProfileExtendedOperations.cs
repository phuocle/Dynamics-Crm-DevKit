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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui
{
    internal static class MobileOfflineProfileExtendedOperations
    {
        // ── L314.1: update_profile ────────────────────────────────────────

        internal static CallToolResult HandleUpdateProfile(
            ConnectionBundle conn,
            string? id,
            string? name,
            McpPayload payload)
        {
            var (profile, error) = MobileOfflineProfileOperations.ResolveProfile(conn.OrgService, id, name);
            if (error != null || profile == null)
                return error!;

            var currentName = profile.GetAttributeValue<string>("name") ?? profile.Id.ToString("D");
            if (profile.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error($"Managed Mobile Offline Profile '{currentName}' ({profile.Id:D}) cannot be modified.");

            var hasNewNameKey = payload.HasKey("new_name");
            string? requestedName = null;
            if (hasNewNameKey)
            {
                requestedName = payload.GetNullableString("new_name");
                if (string.IsNullOrWhiteSpace(requestedName))
                    return McpToolResults.Error("payload.new_name cannot be empty.");
                requestedName = requestedName.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
            {
                requestedName = name.Trim();
            }

            var hasDescriptionKey = payload.HasKey("description");
            var requestedDescription = hasDescriptionKey ? (payload.GetNullableString("description")?.Trim() ?? "") : null;

            if (requestedName == null && !hasDescriptionKey)
                return McpToolResults.Error(
                    "At least one field to update is required for offline_profile update_profile.",
                    "Provide payload.new_name (or top-level name when selecting by id) and/or payload.description.");

            var currentDescription = profile.GetAttributeValue<string>("description") ?? "";
            var nameChanged = requestedName != null && !string.Equals(requestedName, currentName, StringComparison.Ordinal);
            var descriptionChanged = hasDescriptionKey && !string.Equals(requestedDescription, currentDescription, StringComparison.Ordinal);

            if (!nameChanged && !descriptionChanged)
            {
                return McpToolResults.Success(
                    $"Mobile Offline Profile '{currentName}' ({profile.Id:D}) already matches the requested metadata (no changes).",
                    new
                    {
                        action = "update_profile",
                        status = "no_changes",
                        profileId = profile.Id,
                        name = currentName,
                        description = string.IsNullOrEmpty(currentDescription) ? null : currentDescription,
                        pendingPublish = false,
                        published = false
                    });
            }

            if (nameChanged)
            {
                var dupQuery = new QueryExpression("mobileofflineprofile")
                {
                    ColumnSet = new ColumnSet("mobileofflineprofileid"),
                    TopCount = 2
                };
                dupQuery.Criteria.AddCondition("name", ConditionOperator.Equal, requestedName!);
                var dupMatches = conn.OrgService.RetrieveMultiple(dupQuery)?.Entities?
                    .Where(e => e.Id != profile.Id)
                    .ToList() ?? [];
                if (dupMatches.Count > 0)
                    return McpToolResults.Error(
                        $"Mobile Offline Profile '{requestedName}' already exists.",
                        "Choose a unique profile name.");
            }

            var finalName = nameChanged ? requestedName! : currentName;
            var finalDescription = descriptionChanged ? requestedDescription! : currentDescription;

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would update Mobile Offline Profile '{currentName}' ({profile.Id:D})" +
                    (nameChanged ? $" -> name='{finalName}'" : "") +
                    (descriptionChanged ? " (description updated)" : "") +
                    ". Existing table items and associations are preserved; explicit publish required.",
                    new
                    {
                        action = "update_profile",
                        status = "not_executed",
                        profileId = profile.Id,
                        previousName = currentName,
                        name = finalName,
                        description = string.IsNullOrEmpty(finalDescription) ? null : finalDescription,
                        pendingPublish = true,
                        published = false
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var updateEntity = new Entity("mobileofflineprofile", profile.Id);
            if (nameChanged)
                updateEntity["name"] = finalName;
            if (descriptionChanged)
                updateEntity["description"] = finalDescription;

            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, updateEntity);

            return McpToolResults.Success(
                $"Updated Mobile Offline Profile '{finalName}' ({profile.Id:D}). Existing items and associations were preserved; run action='publish' to activate changes.",
                new
                {
                    action = "update_profile",
                    status = "updated",
                    profileId = profile.Id,
                    previousName = currentName,
                    name = finalName,
                    description = string.IsNullOrEmpty(finalDescription) ? null : finalDescription,
                    pendingPublish = true,
                    published = false
                });
        }

        // ── L314.1: update_item_filter ────────────────────────────────────

        internal static CallToolResult HandleUpdateItemFilter(
            ConnectionBundle conn,
            string? id,
            string? name,
            string? entityName,
            McpPayload payload)
        {
            var (profile, error) = MobileOfflineProfileOperations.ResolveProfile(conn.OrgService, id, name);
            if (error != null || profile == null)
                return error!;

            var profileName = profile.GetAttributeValue<string>("name") ?? profile.Id.ToString("D");
            if (profile.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error($"Managed Mobile Offline Profile '{profileName}' ({profile.Id:D}) cannot be modified.");

            var itemIdRaw = payload.GetNullableString("item_id");
            if (string.IsNullOrWhiteSpace(entityName) && string.IsNullOrWhiteSpace(itemIdRaw))
                return McpToolResults.Error(
                    "entity_name or payload.item_id is required for offline_profile update_item_filter.");

            var existingItems = MobileOfflineProfileOperations.RetrieveProfileItems(conn.OrgService, profile.Id);

            Entity? item = null;
            string? itemEntityLogicalName = null;
            int? itemEntityTypeCode = null;

            if (!string.IsNullOrWhiteSpace(itemIdRaw))
            {
                if (!Guid.TryParse(itemIdRaw.Trim(), out var itemGuid) || itemGuid == Guid.Empty)
                    return McpToolResults.Error($"'{itemIdRaw}' is not a valid Mobile Offline Profile Item GUID.");

                item = existingItems.FirstOrDefault(i => i.Id == itemGuid);
                if (item == null)
                    return McpToolResults.Error(
                        $"Mobile Offline Profile Item '{itemGuid:D}' was not found in profile '{profileName}'.");

                var (rawTypeCode, rawLogicalName) = MobileOfflineProfileOperations.ReadSelectedEntityTypeCode(item);
                itemEntityTypeCode = rawTypeCode;
                if (!string.IsNullOrWhiteSpace(rawLogicalName))
                    itemEntityLogicalName = rawLogicalName;

                if (!string.IsNullOrWhiteSpace(entityName))
                {
                    var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_ui(offline_profile)");
                    if (!resolved.IsSuccess)
                        return McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found.");

                    var meta = RetrieveEntityMetadata(conn.OrgService, resolved.Value.LogicalName, EntityFilters.Entity);
                    if (meta == null || !meta.ObjectTypeCode.HasValue)
                        return McpToolResults.Error($"Table '{resolved.Value.LogicalName}' does not have an ObjectTypeCode.");

                    if (!MobileOfflineProfileOperations.MatchesEntityTypeCode(item, meta) && (itemEntityTypeCode.HasValue || !string.IsNullOrWhiteSpace(rawLogicalName)))
                        return McpToolResults.Error(
                            $"Mobile Offline Profile Item '{item.Id:D}' ({rawLogicalName ?? $"typeCode={itemEntityTypeCode}"}) does not match table '{meta.LogicalName}' (typeCode={meta.ObjectTypeCode.Value}).");

                    itemEntityLogicalName = meta.LogicalName;
                    itemEntityTypeCode ??= meta.ObjectTypeCode.Value;
                }
                else if (string.IsNullOrWhiteSpace(itemEntityLogicalName) && itemEntityTypeCode.HasValue)
                {
                    itemEntityLogicalName = ResolveEntityLogicalNameByTypeCode(conn.OrgService, itemEntityTypeCode.Value);
                }
            }
            else
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName!.Trim(), "manage_ui(offline_profile)");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found.");

                var meta = RetrieveEntityMetadata(conn.OrgService, resolved.Value.LogicalName, EntityFilters.Entity);
                if (meta == null || !meta.ObjectTypeCode.HasValue)
                    return McpToolResults.Error($"Table '{resolved.Value.LogicalName}' does not have an ObjectTypeCode.");

                itemEntityLogicalName = meta.LogicalName;
                itemEntityTypeCode = meta.ObjectTypeCode.Value;
                item = existingItems.FirstOrDefault(i => MobileOfflineProfileOperations.MatchesEntityTypeCode(i, meta));
                if (item == null)
                    return McpToolResults.Error(
                        $"Table '{meta.LogicalName}' is not in Mobile Offline Profile '{profileName}'.",
                        "Add the table first using action='add_entity'.");
            }

            if (item.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error(
                    $"Managed Mobile Offline Profile Item '{itemEntityLogicalName ?? item.Id.ToString("D")}' ({item.Id:D}) cannot be modified.");

            var hasCriteria = payload.HasKey("criteria");
            var hasFilterXml = payload.HasKey("filter_xml");
            if (!hasCriteria && !hasFilterXml)
                return McpToolResults.Error(
                    "Provide payload.criteria and/or payload.filter_xml for offline_profile update_item_filter.");

            var currentCriteriaCode = item.GetAttributeValue<OptionSetValue>("recorddistributioncriteria")?.Value ?? 1;
            var currentFilterXml = item.GetAttributeValue<string>("profileitementityfilter");

            var requestedFilterXml = hasFilterXml ? payload.GetNullableString("filter_xml") : currentFilterXml;
            int targetCriteriaCode;
            if (hasCriteria)
            {
                var criteriaRaw = payload.GetNullableString("criteria") ?? "";
                if (!MobileOfflineProfileOperations.TryParseCriteria(criteriaRaw, out targetCriteriaCode))
                    return McpToolResults.Error(
                        $"Invalid payload.criteria '{criteriaRaw}'.",
                        "Valid values: 'related_only' (0), 'all_records' (1), 'other' (2), 'custom_filter' (3).");
            }
            else
            {
                targetCriteriaCode = !string.IsNullOrWhiteSpace(requestedFilterXml) ? 3 : currentCriteriaCode;
            }

            // When switching to related_only (0) or all_records (1) without explicitly passing filter_xml, clear old filter.
            string? targetFilterXml;
            if (targetCriteriaCode is 0 or 1 && !hasFilterXml)
            {
                targetFilterXml = null;
            }
            else
            {
                targetFilterXml = string.IsNullOrWhiteSpace(requestedFilterXml) ? null : requestedFilterXml.Trim();
            }

            // Validate FetchXML safely BEFORE any write or publish — always block mismatched target entity!
            if (targetFilterXml != null)
            {
                var xmlError = ValidateOfflineItemFetchXml(targetFilterXml, itemEntityLogicalName);
                if (xmlError != null)
                    return xmlError;

                if (targetCriteriaCode is 0 or 1)
                    return McpToolResults.Error(
                        $"payload.filter_xml cannot be combined with criteria='{MobileOfflineProfileOperations.MapCriteria(targetCriteriaCode)}'.",
                        "Use criteria='custom_filter' (or 'other') when specifying payload.filter_xml, or omit payload.filter_xml to clear the filter.");
            }
            else if (targetCriteriaCode == 3)
            {
                return McpToolResults.Error(
                    "payload.filter_xml (FetchXML) is required when criteria='custom_filter'.");
            }

            var criteriaChanged = targetCriteriaCode != currentCriteriaCode;
            var filterChanged = !string.Equals(targetFilterXml ?? "", currentFilterXml ?? "", StringComparison.Ordinal);
            if (!criteriaChanged && !filterChanged)
            {
                return McpToolResults.Success(
                    $"Mobile Offline Profile Item '{itemEntityLogicalName ?? item.Id.ToString("D")}' already matches the requested filter criteria (no changes).",
                    new
                    {
                        action = "update_item_filter",
                        status = "no_changes",
                        profileId = profile.Id,
                        itemId = item.Id,
                        entity = itemEntityLogicalName,
                        entityTypeCode = itemEntityTypeCode,
                        criteria = MobileOfflineProfileOperations.MapCriteria(targetCriteriaCode),
                        filterXml = targetFilterXml,
                        pendingPublish = false,
                        published = false
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would update filter for table '{itemEntityLogicalName ?? item.Id.ToString("D")}' (itemId={item.Id:D}) in offline profile '{profileName}' to criteria={MobileOfflineProfileOperations.MapCriteria(targetCriteriaCode)}. Explicit publish required.",
                    new
                    {
                        action = "update_item_filter",
                        status = "not_executed",
                        profileId = profile.Id,
                        itemId = item.Id,
                        entity = itemEntityLogicalName,
                        entityTypeCode = itemEntityTypeCode,
                        criteria = MobileOfflineProfileOperations.MapCriteria(targetCriteriaCode),
                        filterXml = targetFilterXml,
                        pendingPublish = true,
                        published = false
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var updateItem = new Entity("mobileofflineprofileitem", item.Id)
            {
                ["recorddistributioncriteria"] = new OptionSetValue(targetCriteriaCode),
                ["profileitementityfilter"] = targetFilterXml
            };

            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, updateItem);

            return McpToolResults.Success(
                $"Updated filter for table '{itemEntityLogicalName ?? item.Id.ToString("D")}' (itemId={item.Id:D}) in Mobile Offline Profile '{profileName}' (criteria={MobileOfflineProfileOperations.MapCriteria(targetCriteriaCode)}). Run action='publish' to activate changes.",
                new
                {
                    action = "update_item_filter",
                    status = "updated",
                    profileId = profile.Id,
                    itemId = item.Id,
                    entity = itemEntityLogicalName,
                    entityTypeCode = itemEntityTypeCode,
                    criteria = MobileOfflineProfileOperations.MapCriteria(targetCriteriaCode),
                    filterXml = targetFilterXml,
                    pendingPublish = true,
                    published = false
                });
        }

        // ── L314.2: assign & unassign ─────────────────────────────────────

        internal static CallToolResult HandleAssign(
            ConnectionBundle conn,
            string? id,
            string? name,
            McpPayload payload) =>
            HandlePrincipalMembership(conn, id, name, payload, assign: true);

        internal static CallToolResult HandleUnassign(
            ConnectionBundle conn,
            string? id,
            string? name,
            McpPayload payload) =>
            HandlePrincipalMembership(conn, id, name, payload, assign: false);

        private static CallToolResult HandlePrincipalMembership(
            ConnectionBundle conn,
            string? id,
            string? name,
            McpPayload payload,
            bool assign)
        {
            var actionName = assign ? "assign" : "unassign";
            var (profile, error) = MobileOfflineProfileOperations.ResolveProfile(conn.OrgService, id, name);
            if (error != null || profile == null)
                return error!;

            var profileName = profile.GetAttributeValue<string>("name") ?? profile.Id.ToString("D");

            var (principalType, principalId, principalError) = ParsePrincipalSelector(payload, actionName);
            if (principalError != null || principalType == null)
                return principalError!;

            var (principalEntity, lookupError) = ResolvePrincipal(conn.OrgService, principalType, principalId);
            if (lookupError != null || principalEntity == null)
                return lookupError!;

            var principalName = principalEntity.GetAttributeValue<string>(principalType == "systemuser" ? "fullname" : "name")
                ?? principalId.ToString("D");

            var relationshipSchema = ResolvePrincipalProfileRelationship(conn.OrgService, principalType);
            var existingProfileIds = GetAssignedProfileIds(conn.OrgService, principalType, principalId, principalEntity);

            var alreadyAssigned = existingProfileIds.Contains(profile.Id);
            var otherProfileIds = existingProfileIds.Where(pid => pid != profile.Id).ToList();

            if (assign)
            {
                if (alreadyAssigned)
                {
                    return McpToolResults.Success(
                        $"{principalType} '{principalName}' ({principalId:D}) is already assigned to Mobile Offline Profile '{profileName}' ({profile.Id:D}) (no changes).",
                        new
                        {
                            action = actionName,
                            status = "no_changes",
                            profileId = profile.Id,
                            profileName,
                            principalType,
                            principalId,
                            principalName,
                            relationshipSchema
                        });
                }

                var allowMultiple = payload.GetBool("allow_multiple", false);
                if (otherProfileIds.Count > 0 && !allowMultiple)
                {
                    var conflictList = string.Join(", ", otherProfileIds.Select(g => g.ToString("D")));
                    return McpToolResults.Error(
                        $"{principalType} '{principalName}' ({principalId:D}) is already assigned to another Mobile Offline Profile ({conflictList}).",
                        "Unassign the existing profile first using action='unassign', or set payload.allow_multiple=true if this environment uses advanced multi-profile offline mode.");
                }
            }
            else
            {
                if (!alreadyAssigned)
                {
                    return McpToolResults.Success(
                        $"{principalType} '{principalName}' ({principalId:D}) is not assigned to Mobile Offline Profile '{profileName}' ({profile.Id:D}) (no changes).",
                        new
                        {
                            action = actionName,
                            status = "no_changes",
                            profileId = profile.Id,
                            profileName,
                            principalType,
                            principalId,
                            principalName,
                            relationshipSchema
                        });
                }
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would {(assign ? "associate" : "disassociate")} {principalType} '{principalName}' ({principalId:D}) {(assign ? "with" : "from")} Mobile Offline Profile '{profileName}' ({profile.Id:D}) via relationship '{relationshipSchema}'.",
                    new
                    {
                        action = actionName,
                        status = "not_executed",
                        profileId = profile.Id,
                        profileName,
                        principalType,
                        principalId,
                        principalName,
                        relationshipSchema
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var targetRef = new EntityReference("mobileofflineprofile", profile.Id);
            var related = new EntityReferenceCollection { new EntityReference(principalType, principalId) };
            var relationship = new Relationship(relationshipSchema);

            if (assign)
            {
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new AssociateRequest
                {
                    Target = targetRef,
                    Relationship = relationship,
                    RelatedEntities = related
                });
            }
            else
            {
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new DisassociateRequest
                {
                    Target = targetRef,
                    Relationship = relationship,
                    RelatedEntities = related
                });
            }

            return McpToolResults.Success(
                $"{(assign ? "Assigned" : "Unassigned")} {principalType} '{principalName}' ({principalId:D}) {(assign ? "to" : "from")} Mobile Offline Profile '{profileName}' ({profile.Id:D}) via '{relationshipSchema}'.",
                new
                {
                    action = actionName,
                    status = assign ? "assigned" : "unassigned",
                    profileId = profile.Id,
                    profileName,
                    principalType,
                    principalId,
                    principalName,
                    relationshipSchema
                });
        }

        // ── L314.3: add_association & remove_association ──────────────────

        internal static CallToolResult HandleAddAssociation(
            ConnectionBundle conn,
            string? id,
            string? name,
            string? entityName,
            McpPayload payload)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name (source table) is required for offline_profile add_association.");

            var relationshipNameInput = payload.GetNullableString("relationship_name");
            if (string.IsNullOrWhiteSpace(relationshipNameInput))
                return McpToolResults.Error("payload.relationship_name is required for offline_profile add_association.");

            var (profile, error) = MobileOfflineProfileOperations.ResolveProfile(conn.OrgService, id, name);
            if (error != null || profile == null)
                return error!;

            var profileName = profile.GetAttributeValue<string>("name") ?? profile.Id.ToString("D");
            if (profile.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error($"Managed Mobile Offline Profile '{profileName}' ({profile.Id:D}) cannot be modified.");

            var resolvedSource = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_ui(offline_profile)");
            if (!resolvedSource.IsSuccess)
                return McpToolResults.Error(resolvedSource.Error ?? $"Table '{entityName}' not found.");

            var sourceMeta = RetrieveEntityMetadata(
                conn.OrgService,
                resolvedSource.Value.LogicalName,
                EntityFilters.Entity | EntityFilters.Relationships);
            if (sourceMeta == null || !sourceMeta.ObjectTypeCode.HasValue)
                return McpToolResults.Error($"Table '{resolvedSource.Value.LogicalName}' does not have an ObjectTypeCode.");

            var existingItems = MobileOfflineProfileOperations.RetrieveProfileItems(conn.OrgService, profile.Id);
            var sourceItem = existingItems.FirstOrDefault(i => MobileOfflineProfileOperations.MatchesEntityTypeCode(i, sourceMeta));
            if (sourceItem == null)
                return McpToolResults.Error(
                    $"Source table '{sourceMeta.LogicalName}' is not in Mobile Offline Profile '{profileName}'.",
                    "Add the source table first using action='add_entity'.");

            if (sourceItem.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error(
                    $"Managed Mobile Offline Profile Item for table '{sourceMeta.LogicalName}' ({sourceItem.Id:D}) cannot be modified.");

            var (relInfo, relError) = ResolveRelationshipOnSource(conn.OrgService, sourceMeta, relationshipNameInput.Trim());
            if (relError != null || relInfo == null)
                return relError!;

            var targetEntityInput = payload.GetNullableString("target_entity");
            if (!string.IsNullOrWhiteSpace(targetEntityInput))
            {
                var resolvedRequestedTarget = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, targetEntityInput.Trim(), "manage_ui(offline_profile)");
                if (!resolvedRequestedTarget.IsSuccess)
                    return McpToolResults.Error(resolvedRequestedTarget.Error ?? $"Target table '{targetEntityInput}' not found.");

                if (!string.Equals(resolvedRequestedTarget.Value.LogicalName, relInfo.TargetEntityLogicalName, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error(
                        $"Relationship '{relInfo.SchemaName}' on '{sourceMeta.LogicalName}' targets '{relInfo.TargetEntityLogicalName}', not '{resolvedRequestedTarget.Value.LogicalName}'.");
            }

            Entity? targetItem;
            if (string.Equals(relInfo.TargetEntityLogicalName, sourceMeta.LogicalName, StringComparison.OrdinalIgnoreCase))
            {
                targetItem = sourceItem;
            }
            else
            {
                var targetMeta = RetrieveEntityMetadata(conn.OrgService, relInfo.TargetEntityLogicalName, EntityFilters.Entity);
                if (targetMeta == null || !targetMeta.ObjectTypeCode.HasValue)
                    return McpToolResults.Error($"Target table '{relInfo.TargetEntityLogicalName}' metadata could not be resolved.");

                targetItem = existingItems.FirstOrDefault(i => MobileOfflineProfileOperations.MatchesEntityTypeCode(i, targetMeta));
                if (targetItem == null)
                    return McpToolResults.Error(
                        $"Target table '{relInfo.TargetEntityLogicalName}' for relationship '{relInfo.SchemaName}' is not in Mobile Offline Profile '{profileName}'.",
                        $"Both source ('{sourceMeta.LogicalName}') and target ('{relInfo.TargetEntityLogicalName}') tables must exist as items in the same profile. Add '{relInfo.TargetEntityLogicalName}' with action='add_entity' first.");
            }

            var existingAssociations = RetrieveItemAssociations(conn.OrgService, sourceItem.Id);
            var duplicate = existingAssociations.FirstOrDefault(a =>
                a.GetAttributeValue<Guid?>("relationshipid") == relInfo.RelationshipId ||
                string.Equals(a.GetAttributeValue<string>("relationshipdisplayname"), relInfo.SchemaName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a.GetAttributeValue<string>("relationshipname"), relInfo.SchemaName, StringComparison.OrdinalIgnoreCase));
            if (duplicate != null)
            {
                return McpToolResults.Error(
                    $"Association for relationship '{relInfo.SchemaName}' already exists on item '{sourceMeta.LogicalName}' in profile '{profileName}' (associationId={duplicate.Id:D}).");
            }

            var associationName = payload.GetNullableString("association_name");
            var finalAssocName = string.IsNullOrWhiteSpace(associationName) ? relInfo.SchemaName : associationName.Trim();

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would add association '{relInfo.SchemaName}' ({relInfo.Direction}: '{sourceMeta.LogicalName}' -> '{relInfo.TargetEntityLogicalName}') to Mobile Offline Profile '{profileName}'. Explicit publish required.",
                    new
                    {
                        action = "add_association",
                        status = "not_executed",
                        profileId = profile.Id,
                        sourceItemId = sourceItem.Id,
                        targetItemId = targetItem.Id,
                        sourceEntity = sourceMeta.LogicalName,
                        targetEntity = relInfo.TargetEntityLogicalName,
                        relationshipId = relInfo.RelationshipId,
                        relationshipName = relInfo.SchemaName,
                        direction = relInfo.Direction,
                        pendingPublish = true,
                        published = false
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            if (sourceItem.GetAttributeValue<bool?>("getrelatedentityrecords") == false)
            {
                DataverseMutationExecutor.Update(conn.Context, conn.OrgService, new Entity("mobileofflineprofileitem", sourceItem.Id)
                {
                    ["getrelatedentityrecords"] = true
                });
            }

            // Do NOT set `selectedrelationshipsschema`: its global option set
            // `selectedmobileofflineenabledentityrelationships` has no static options in metadata,
            // so passing any integer triggers 0x8004431A; the Maker Portal omits it and Dataverse populates it.
            // Do NOT set `relationshipname` (`isValidForCreate: false`, server-computed display label);
            // set `relationshipdisplayname` to the relationship SchemaName, matching the Maker Portal payload.
            var associationEntity = new Entity("mobileofflineprofileitemassociation")
            {
                ["name"] = finalAssocName,
                ["mobileofflineprofileitemid"] = new EntityReference("mobileofflineprofileitem", sourceItem.Id),
                ["relationshipid"] = relInfo.RelationshipId,
                ["relationshipdisplayname"] = relInfo.SchemaName
            };

            var createResp = DataverseMutationExecutor.Execute(
                conn.Context,
                conn.OrgService,
                new CreateRequest { Target = associationEntity });

            var associationId = createResp is CreateResponse typedCreate
                ? typedCreate.id
                : (createResp.Results.TryGetValue("id", out var idObj) && idObj is Guid g ? g : Guid.Empty);

            return McpToolResults.Success(
                $"Added association '{relInfo.SchemaName}' ({relInfo.Direction}: '{sourceMeta.LogicalName}' -> '{relInfo.TargetEntityLogicalName}', associationId={associationId:D}) to Mobile Offline Profile '{profileName}'. Run action='publish' to activate changes.",
                new
                {
                    action = "add_association",
                    status = "created",
                    profileId = profile.Id,
                    associationId,
                    sourceItemId = sourceItem.Id,
                    targetItemId = targetItem.Id,
                    sourceEntity = sourceMeta.LogicalName,
                    targetEntity = relInfo.TargetEntityLogicalName,
                    relationshipId = relInfo.RelationshipId,
                    relationshipName = relInfo.SchemaName,
                    direction = relInfo.Direction,
                    pendingPublish = true,
                    published = false
                });
        }

        internal static async Task<CallToolResult> HandleRemoveAssociationAsync(
            ConnectionBundle conn,
            string? id,
            string? name,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var (profile, error) = MobileOfflineProfileOperations.ResolveProfile(conn.OrgService, id, name);
            if (error != null || profile == null)
                return error!;

            var profileName = profile.GetAttributeValue<string>("name") ?? profile.Id.ToString("D");
            if (profile.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error($"Managed Mobile Offline Profile '{profileName}' ({profile.Id:D}) cannot be modified.");

            var associationIdRaw = payload.GetNullableString("association_id");
            var relationshipNameRaw = payload.GetNullableString("relationship_name");

            if (string.IsNullOrWhiteSpace(associationIdRaw) &&
                (string.IsNullOrWhiteSpace(entityName) || string.IsNullOrWhiteSpace(relationshipNameRaw)))
            {
                return McpToolResults.Error(
                    "Provide payload.association_id, or both entity_name and payload.relationship_name, for offline_profile remove_association.");
            }

            var existingItems = MobileOfflineProfileOperations.RetrieveProfileItems(conn.OrgService, profile.Id);
            var itemIdSet = existingItems.Select(i => i.Id).ToHashSet();

            Entity? association;
            if (!string.IsNullOrWhiteSpace(associationIdRaw))
            {
                if (!Guid.TryParse(associationIdRaw.Trim(), out var assocGuid) || assocGuid == Guid.Empty)
                    return McpToolResults.Error($"'{associationIdRaw}' is not a valid association GUID.");

                var q = new QueryExpression("mobileofflineprofileitemassociation")
                {
                    ColumnSet = new ColumnSet("mobileofflineprofileitemassociationid", "mobileofflineprofileitemid", "relationshipid", "relationshipname", "relationshipdisplayname", "name", "ismanaged"),
                    TopCount = 1
                };
                q.Criteria.AddCondition("mobileofflineprofileitemassociationid", ConditionOperator.Equal, assocGuid);
                association = conn.OrgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
                if (association == null)
                    return McpToolResults.Error($"Mobile Offline Profile Item Association '{assocGuid:D}' not found.");

                var parentRef = association.GetAttributeValue<EntityReference>("mobileofflineprofileitemid");
                if (parentRef == null || !itemIdSet.Contains(parentRef.Id))
                    return McpToolResults.Error(
                        $"Association '{assocGuid:D}' does not belong to Mobile Offline Profile '{profileName}' ({profile.Id:D}).");
            }
            else
            {
                var resolvedSource = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName!.Trim(), "manage_ui(offline_profile)");
                if (!resolvedSource.IsSuccess)
                    return McpToolResults.Error(resolvedSource.Error ?? $"Table '{entityName}' not found.");

                var sourceMeta = RetrieveEntityMetadata(conn.OrgService, resolvedSource.Value.LogicalName, EntityFilters.Entity);
                if (sourceMeta == null || !sourceMeta.ObjectTypeCode.HasValue)
                    return McpToolResults.Error($"Table '{resolvedSource.Value.LogicalName}' does not have an ObjectTypeCode.");

                var sourceItem = existingItems.FirstOrDefault(i => MobileOfflineProfileOperations.MatchesEntityTypeCode(i, sourceMeta));
                if (sourceItem == null)
                    return McpToolResults.Error($"Table '{sourceMeta.LogicalName}' is not in Mobile Offline Profile '{profileName}'.");

                var targetRel = relationshipNameRaw!.Trim();
                var parsedRelGuid = Guid.TryParse(targetRel, out var rg) ? rg : (Guid?)null;
                var associations = RetrieveItemAssociations(conn.OrgService, sourceItem.Id);
                var matches = associations.Where(a =>
                    string.Equals(a.GetAttributeValue<string>("relationshipdisplayname"), targetRel, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.GetAttributeValue<string>("relationshipname"), targetRel, StringComparison.OrdinalIgnoreCase) ||
                    (parsedRelGuid.HasValue && a.GetAttributeValue<Guid?>("relationshipid") == parsedRelGuid.Value)).ToList();

                if (matches.Count == 0)
                    return McpToolResults.Error(
                        $"Association '{targetRel}' was not found on item '{sourceMeta.LogicalName}' in Mobile Offline Profile '{profileName}'.");
                if (matches.Count > 1)
                    return McpToolResults.Error(
                        $"Multiple associations match '{targetRel}' on item '{sourceMeta.LogicalName}'. Pass payload.association_id to select the exact association.");

                association = matches[0];
            }

            if (association.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error(
                    $"Managed Mobile Offline Profile Item Association '{association.Id:D}' cannot be removed.");

            var sourceItemId = association.GetAttributeValue<EntityReference>("mobileofflineprofileitemid")?.Id ?? Guid.Empty;
            var assocRelId = association.GetAttributeValue<Guid?>("relationshipid");
            var assocRelName = association.GetAttributeValue<string>("relationshipdisplayname")
                ?? association.GetAttributeValue<string>("relationshipname")
                ?? association.GetAttributeValue<string>("name")
                ?? association.Id.ToString("D");

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would remove association '{assocRelName}' ({association.Id:D}) from Mobile Offline Profile '{profileName}'. Both table items remain intact; explicit publish required.",
                    new
                    {
                        action = "remove_association",
                        status = "not_executed",
                        profileId = profile.Id,
                        associationId = association.Id,
                        sourceItemId,
                        relationshipId = assocRelId,
                        relationshipName = assocRelName,
                        pendingPublish = true,
                        published = false
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.ElicitationPolicy,
                $"Remove association \"{assocRelName}\" ({association.Id:D}) from Mobile Offline Profile \"{profileName}\" in {envName}?\n" +
                "Both table items will remain intact. Explicit publish is required afterward.",
                "confirmRemoveOfflineProfileAssociation",
                "Yes, remove association",
                $"Removing association '{assocRelName}' from Mobile Offline Profile '{profileName}'",
                cancelledResult: new
                {
                    action = "remove_association",
                    status = "not_confirmed",
                    profileId = profile.Id,
                    associationId = association.Id,
                    sourceItemId,
                    relationshipName = assocRelName
                },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            DataverseMutationExecutor.Execute(
                conn.Context,
                conn.OrgService,
                new DeleteRequest
                {
                    Target = new EntityReference("mobileofflineprofileitemassociation", association.Id)
                });

            return McpToolResults.Success(
                $"Removed association '{assocRelName}' ({association.Id:D}) from Mobile Offline Profile '{profileName}'. Both table items remain intact; run action='publish' to activate changes.",
                new
                {
                    action = "remove_association",
                    status = "removed",
                    profileId = profile.Id,
                    associationId = association.Id,
                    sourceItemId,
                    relationshipId = assocRelId,
                    relationshipName = assocRelName,
                    pendingPublish = true,
                    published = false
                });
        }

        // ── Shared helpers ────────────────────────────────────────────────

        internal static CallToolResult? ValidateOfflineItemFetchXml(string fetchXml, string? expectedEntityLogicalName)
        {
            XDocument doc;
            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersFromEntities = 1024
                };
                using var sr = new StringReader(fetchXml);
                using var reader = XmlReader.Create(sr, settings);
                doc = XDocument.Load(reader);
            }
            catch (XmlException ex)
            {
                return McpToolResults.Error(
                    $"Invalid or unsafe FetchXML in payload.filter_xml: {ex.Message}",
                    "Provide well-formed FetchXML without DTD declarations (e.g. <fetch><entity name=\"account\">...</entity></fetch>).");
            }

            var root = doc.Root;
            if (root == null || !string.Equals(root.Name.LocalName, "fetch", StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error(
                    $"FetchXML root element must be <fetch>, found <{root?.Name.LocalName ?? "(none)"}>.");

            var entityElement = root.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "entity", StringComparison.OrdinalIgnoreCase));
            var fetchEntityName = entityElement?.Attributes()
                .FirstOrDefault(a => string.Equals(a.Name.LocalName, "name", StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();

            if (string.IsNullOrWhiteSpace(fetchEntityName))
                return McpToolResults.Error(
                    "FetchXML in payload.filter_xml must include <entity name=\"...\">.");

            if (!string.IsNullOrWhiteSpace(expectedEntityLogicalName) &&
                !string.Equals(fetchEntityName, expectedEntityLogicalName, StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error(
                    $"FetchXML <entity name='{fetchEntityName}'> does not match Mobile Offline Profile item table '{expectedEntityLogicalName}'.",
                    $"Update payload.filter_xml to target <entity name=\"{expectedEntityLogicalName}\"> or select the '{fetchEntityName}' profile item.");
            }

            return null;
        }

        private static (string? PrincipalType, Guid PrincipalId, CallToolResult? Error) ParsePrincipalSelector(
            McpPayload payload, string actionName)
        {
            var userIdRaw = payload.GetNullableString("user_id");
            var teamIdRaw = payload.GetNullableString("team_id");
            var hasUser = !string.IsNullOrWhiteSpace(userIdRaw);
            var hasTeam = !string.IsNullOrWhiteSpace(teamIdRaw);

            if (hasUser && hasTeam)
                return (null, Guid.Empty, McpToolResults.Error(
                    $"payload.user_id and payload.team_id are mutually exclusive for offline_profile {actionName}.",
                    "Pass either payload.user_id or payload.team_id, not both."));

            if (!hasUser && !hasTeam)
                return (null, Guid.Empty, McpToolResults.Error(
                    $"Either payload.user_id or payload.team_id is required for offline_profile {actionName}."));

            var raw = hasUser ? userIdRaw!.Trim() : teamIdRaw!.Trim();
            if (!Guid.TryParse(raw, out var guid) || guid == Guid.Empty)
                return (null, Guid.Empty, McpToolResults.Error(
                    $"'{raw}' is not a valid {(hasUser ? "user_id" : "team_id")} GUID."));

            return (hasUser ? "systemuser" : "team", guid, null);
        }

        private static (Entity? Principal, CallToolResult? Error) ResolvePrincipal(
            IOrganizationService orgService, string principalType, Guid principalId)
        {
            var idCol = principalType == "systemuser" ? "systemuserid" : "teamid";
            var nameCol = principalType == "systemuser" ? "fullname" : "name";
            var query = new QueryExpression(principalType)
            {
                ColumnSet = new ColumnSet(idCol, nameCol, "mobileofflineprofileid"),
                TopCount = 1
            };
            query.Criteria.AddCondition(idCol, ConditionOperator.Equal, principalId);
            var match = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
            if (match == null)
                return (null, McpToolResults.Error($"{principalType} '{principalId:D}' not found."));

            return (match, null);
        }

        private static string ResolvePrincipalProfileRelationship(IOrganizationService orgService, string principalType)
        {
            var defaultSchema = principalType == "systemuser"
                ? "MobileOfflineProfile_SystemUser"
                : "MobileOfflineProfile_Team";
            var intersectEntity = principalType == "systemuser"
                ? "usermobileofflineprofilemembership"
                : "teammobileofflineprofilemembership";

            try
            {
                var meta = RetrieveEntityMetadata(orgService, "mobileofflineprofile", EntityFilters.Relationships);
                if (meta != null)
                {
                    var nn = meta.ManyToManyRelationships?.FirstOrDefault(r =>
                        string.Equals(r.IntersectEntityName, intersectEntity, StringComparison.OrdinalIgnoreCase) ||
                        (string.Equals(r.Entity1LogicalName, "mobileofflineprofile", StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(r.Entity2LogicalName, principalType, StringComparison.OrdinalIgnoreCase)) ||
                        (string.Equals(r.Entity2LogicalName, "mobileofflineprofile", StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(r.Entity1LogicalName, principalType, StringComparison.OrdinalIgnoreCase)));
                    if (nn != null && !string.IsNullOrWhiteSpace(nn.SchemaName))
                        return nn.SchemaName;

                    var oneToMany = meta.OneToManyRelationships?.FirstOrDefault(r =>
                        string.Equals(r.ReferencedEntity, "mobileofflineprofile", StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(r.ReferencingEntity, principalType, StringComparison.OrdinalIgnoreCase));
                    if (oneToMany != null && !string.IsNullOrWhiteSpace(oneToMany.SchemaName))
                        return oneToMany.SchemaName;
                }
            }
            catch
            {
                // Fall back to canonical Dataverse relationship schema name if metadata query is unavailable.
            }

            return defaultSchema;
        }

        private static HashSet<Guid> GetAssignedProfileIds(
            IOrganizationService orgService,
            string principalType,
            Guid principalId,
            Entity principalEntity)
        {
            var ids = new HashSet<Guid>();

            var directRef = principalEntity.GetAttributeValue<EntityReference>("mobileofflineprofileid");
            if (directRef != null && directRef.Id != Guid.Empty)
                ids.Add(directRef.Id);

            var intersectEntity = principalType == "systemuser"
                ? "usermobileofflineprofilemembership"
                : "teammobileofflineprofilemembership";
            var principalCol = principalType == "systemuser" ? "systemuserid" : "teamid";

            try
            {
                var q = new QueryExpression(intersectEntity)
                {
                    ColumnSet = new ColumnSet("mobileofflineprofileid")
                };
                q.Criteria.AddCondition(principalCol, ConditionOperator.Equal, principalId);
                var rows = orgService.RetrieveMultiple(q)?.Entities;
                if (rows != null)
                {
                    foreach (var row in rows)
                    {
                        var pid = row.GetAttributeValue<Guid?>("mobileofflineprofileid")
                            ?? row.GetAttributeValue<EntityReference>("mobileofflineprofileid")?.Id;
                        if (pid.HasValue && pid.Value != Guid.Empty)
                            ids.Add(pid.Value);
                    }
                }
            }
            catch
            {
                // Some environments without advanced offline membership table rely on the principal lookup.
            }

            return ids;
        }

        private sealed record ResolvedRelationshipInfo(
            Guid RelationshipId,
            string SchemaName,
            string Direction,
            string TargetEntityLogicalName);

        private static (ResolvedRelationshipInfo? Info, CallToolResult? Error) ResolveRelationshipOnSource(
            IOrganizationService orgService,
            EntityMetadata sourceMeta,
            string relationshipName)
        {
            RelationshipMetadataBase? matched = null;

            matched ??= sourceMeta.OneToManyRelationships?.FirstOrDefault(r =>
                string.Equals(r.SchemaName, relationshipName, StringComparison.OrdinalIgnoreCase));
            matched ??= sourceMeta.ManyToOneRelationships?.FirstOrDefault(r =>
                string.Equals(r.SchemaName, relationshipName, StringComparison.OrdinalIgnoreCase));
            matched ??= sourceMeta.ManyToManyRelationships?.FirstOrDefault(r =>
                string.Equals(r.SchemaName, relationshipName, StringComparison.OrdinalIgnoreCase));

            if (matched == null)
            {
                try
                {
                    var resp = (RetrieveRelationshipResponse)DataverseMutationExecutor.ExecuteReadOnly(
                        orgService,
                        new RetrieveRelationshipRequest
                        {
                            Name = relationshipName,
                            RetrieveAsIfPublished = true
                        });
                    matched = resp.RelationshipMetadata;
                }
                catch
                {
                    matched = null;
                }
            }

            if (matched == null)
                return (null, McpToolResults.Error(
                    $"Relationship '{relationshipName}' was not found on table '{sourceMeta.LogicalName}'.",
                    "Verify the exact relationship SchemaName using inspect_metadata(resource='table', entity_name=<table>)."));

            if (!matched.MetadataId.HasValue || matched.MetadataId.Value == Guid.Empty)
                return (null, McpToolResults.Error(
                    $"Relationship '{matched.SchemaName}' metadata is missing MetadataId (relationshipid)."));

            var sourceLogical = sourceMeta.LogicalName;

            if (matched is OneToManyRelationshipMetadata o2m)
            {
                var isReferenced = string.Equals(o2m.ReferencedEntity, sourceLogical, StringComparison.OrdinalIgnoreCase);
                var isReferencing = string.Equals(o2m.ReferencingEntity, sourceLogical, StringComparison.OrdinalIgnoreCase);
                if (!isReferenced && !isReferencing)
                    return (null, McpToolResults.Error(
                        $"Relationship '{o2m.SchemaName}' ({o2m.ReferencedEntity} -> {o2m.ReferencingEntity}) does not belong to source table '{sourceLogical}'."));

                if (isReferenced && isReferencing)
                    return (new ResolvedRelationshipInfo(matched.MetadataId.Value, o2m.SchemaName, "SelfReferencing", sourceLogical), null);

                return isReferenced
                    ? (new ResolvedRelationshipInfo(matched.MetadataId.Value, o2m.SchemaName, "OneToMany", o2m.ReferencingEntity), null)
                    : (new ResolvedRelationshipInfo(matched.MetadataId.Value, o2m.SchemaName, "ManyToOne", o2m.ReferencedEntity), null);
            }

            if (matched is ManyToManyRelationshipMetadata m2m)
            {
                var isEntity1 = string.Equals(m2m.Entity1LogicalName, sourceLogical, StringComparison.OrdinalIgnoreCase);
                var isEntity2 = string.Equals(m2m.Entity2LogicalName, sourceLogical, StringComparison.OrdinalIgnoreCase);
                if (!isEntity1 && !isEntity2)
                    return (null, McpToolResults.Error(
                        $"Many-to-many relationship '{m2m.SchemaName}' ({m2m.Entity1LogicalName} <-> {m2m.Entity2LogicalName}) does not involve source table '{sourceLogical}'."));

                var target = isEntity1 ? m2m.Entity2LogicalName : m2m.Entity1LogicalName;
                return (new ResolvedRelationshipInfo(matched.MetadataId.Value, m2m.SchemaName, "ManyToMany", target), null);
            }

            return (null, McpToolResults.Error(
                $"Unsupported relationship metadata type '{matched.GetType().Name}' for '{relationshipName}'."));
        }

        private static List<Entity> RetrieveItemAssociations(IOrganizationService orgService, Guid sourceItemId)
        {
            var query = new QueryExpression("mobileofflineprofileitemassociation")
            {
                ColumnSet = new ColumnSet("mobileofflineprofileitemassociationid", "mobileofflineprofileitemid", "relationshipid", "relationshipname", "relationshipdisplayname", "name", "ismanaged")
            };
            query.Criteria.AddCondition("mobileofflineprofileitemid", ConditionOperator.Equal, sourceItemId);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
        }

        private static EntityMetadata? RetrieveEntityMetadata(
            IOrganizationService orgService, string logicalName, EntityFilters filters)
        {
            var resp = (RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(
                orgService,
                new RetrieveEntityRequest
                {
                    LogicalName = logicalName,
                    EntityFilters = filters,
                    RetrieveAsIfPublished = true
                });
            return resp.EntityMetadata;
        }

        private static string? ResolveEntityLogicalNameByTypeCode(IOrganizationService orgService, int objectTypeCode)
        {
            var resp = (RetrieveAllEntitiesResponse)DataverseMutationExecutor.ExecuteReadOnly(
                orgService,
                new RetrieveAllEntitiesRequest
                {
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = true
                });
            return resp.EntityMetadata?
                .FirstOrDefault(e => e.ObjectTypeCode == objectTypeCode)
                ?.LogicalName;
        }
    }
}
