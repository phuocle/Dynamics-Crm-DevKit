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
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    /// <summary>
    /// DEVKIT-SHAREPOINT-001 (L578.1): SharePoint Site (<c>sharepointsite</c>) and Document Location
    /// (<c>sharepointdocumentlocation</c>) CRUD, validation, hierarchy resolution, path-traversal protection,
    /// cross-tenant guard, cycle detection, and guarded metadata-only delete for <c>manage_admin</c>.
    /// </summary>
    internal static class SharePointOperations
    {
        internal const string SiteEntity = "sharepointsite";
        internal const string LocationEntity = "sharepointdocumentlocation";
        internal const string SiteResource = "sharepoint_site";
        internal const string LocationResource = "document_location";

        private const int MaxHierarchyDepth = 32;
        private const string MetadataOnlyDeleteNote =
            "Deleting only removes the Dataverse metadata record and NEVER deletes files or folders in SharePoint.";

        internal static readonly string[] AllowedPayloadKeys =
        [
            "name",
            "description",
            "absolute_url",
            "relative_url",
            "parent_id",
            "parent_type",
            "regarding_entity",
            "regarding_id",
            "is_default",
            "site_type",
            "location_type",
            "service_type",
            "allowed_tenant_host",
            "filter",
            "max_records"
        ];

        private static readonly ColumnSet SiteColumns = new(
            "sharepointsiteid",
            "name",
            "description",
            "absoluteurl",
            "relativeurl",
            "parentsite",
            "isdefault",
            "servicetype",
            "validationstatus",
            "validationstatuserrorcode",
            "statecode",
            "statuscode",
            "createdon",
            "modifiedon");

        private static readonly ColumnSet LocationColumns = new(
            "sharepointdocumentlocationid",
            "name",
            "description",
            "absoluteurl",
            "relativeurl",
            "parentsiteorlocation",
            "regardingobjectid",
            "locationtype",
            "servicetype",
            "statecode",
            "statuscode",
            "createdon",
            "modifiedon");

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string resource,
            string action,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var normalizedResource = NormalizeResource(resource);
                if (normalizedResource == null)
                {
                    return McpToolResults.Error(
                        $"Invalid resource '{resource}' for SharePoint operations.",
                        $"Valid resources: '{SiteResource}', '{LocationResource}'.");
                }

                var isSite = normalizedResource == SiteResource;
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();

                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, isSite, normalizedResource, payload, cancellationToken),
                    "detail" => HandleDetail(conn.OrgService, isSite, normalizedResource, target, cancellationToken),
                    "validate" => HandleValidate(conn.OrgService, isSite, normalizedResource, target, payload, cancellationToken),
                    "create" => await HandleCreateAsync(conn, isSite, normalizedResource, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "update" => await HandleUpdateAsync(conn, isSite, normalizedResource, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "delete" => await HandleDeleteAsync(conn, isSite, normalizedResource, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='{normalizedResource}').",
                        "Valid actions: 'list' (default), 'detail', 'validate', 'create', 'update', 'delete'.")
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

        private static string? NormalizeResource(string? resource)
        {
            if (string.IsNullOrWhiteSpace(resource)) return null;
            return resource.Trim().ToLowerInvariant() switch
            {
                SiteResource or SiteEntity => SiteResource,
                LocationResource or LocationEntity => LocationResource,
                _ => null
            };
        }

        private static CallToolResult HandleList(
            IOrganizationService orgService,
            bool isSite,
            string resource,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var filter = payload.GetNullableString("filter")?.Trim();
            var entityName = isSite ? SiteEntity : LocationEntity;

            string? regardingEntity = null;
            Guid? regardingId = null;
            if (!isSite)
            {
                regardingEntity = payload.GetNullableString("regarding_entity")?.Trim().ToLowerInvariant();
                var rawRegardingId = payload.GetNullableString("regarding_id")?.Trim();
                if (!string.IsNullOrWhiteSpace(rawRegardingId))
                {
                    if (!Guid.TryParse(rawRegardingId, out var parsedId) || parsedId == Guid.Empty)
                        return McpToolResults.Error("payload.regarding_id must be a valid non-empty GUID.");
                    regardingId = parsedId;
                }
            }

            var query = new QueryExpression(entityName)
            {
                ColumnSet = isSite ? SiteColumns : LocationColumns,
                PageInfo = new PagingInfo { PageNumber = 1, Count = Math.Min(maxRecords, 500) }
            };
            query.AddOrder("name", OrderType.Ascending);

            if (!string.IsNullOrEmpty(filter))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{filter}%");

            if (!isSite && regardingId.HasValue)
                query.Criteria.AddCondition("regardingobjectid", ConditionOperator.Equal, regardingId.Value);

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

            IEnumerable<Entity> filtered = all;
            if (!isSite && !string.IsNullOrWhiteSpace(regardingEntity))
            {
                filtered = filtered.Where(e =>
                {
                    var regarding = e.GetAttributeValue<EntityReference>("regardingobjectid");
                    return regarding != null &&
                           string.Equals(regarding.LogicalName, regardingEntity, StringComparison.OrdinalIgnoreCase);
                });
            }

            var records = filtered.Take(maxRecords).ToList();
            var cache = new Dictionary<(string, Guid), Entity?>();
            foreach (var r in records)
                cache[(r.LogicalName, r.Id)] = r;

            var items = records.Select(r => FormatRecordWithHierarchy(orgService, r, cache)).ToArray();
            var moreAvailable = hasMore || all.Count > maxRecords;

            if (isSite)
            {
                return McpToolResults.Success(
                    $"Found {items.Length} SharePoint site(s){(moreAvailable ? " (more available)" : "")}.",
                    new
                    {
                        action = "list",
                        resource,
                        totalCount = items.Length,
                        hasMore = moreAvailable,
                        sites = items
                    });
            }

            return McpToolResults.Success(
                $"Found {items.Length} SharePoint document location(s){(moreAvailable ? " (more available)" : "")}.",
                new
                {
                    action = "list",
                    resource,
                    totalCount = items.Length,
                    hasMore = moreAvailable,
                    regardingEntity,
                    regardingId = regardingId?.ToString("D"),
                    locations = items
                });
        }

        private static CallToolResult HandleDetail(
            IOrganizationService orgService,
            bool isSite,
            string resource,
            string? target,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error($"target ({resource} GUID or name) is required for detail.");

            var entityName = isSite ? SiteEntity : LocationEntity;
            var record = ResolveRecord(orgService, entityName, target.Trim());
            if (record == null)
                return McpToolResults.Error($"{FormatResourceLabel(isSite)} '{target.Trim()}' was not found.");

            var cache = new Dictionary<(string, Guid), Entity?> { [(record.LogicalName, record.Id)] = record };
            var hierarchy = ResolveExistingHierarchy(orgService, record, cache);
            var children = FindChildren(orgService, isSite, record.Id);
            var name = record.GetAttributeValue<string>("name") ?? record.Id.ToString("D");

            return McpToolResults.Success(
                $"Read {FormatResourceLabel(isSite)} '{name}' ({record.Id:D})" +
                (hierarchy.ResolvedUrl != null ? $" -> {hierarchy.ResolvedUrl}." : "."),
                new
                {
                    action = "detail",
                    resource,
                    record = FormatRecord(record),
                    resolvedUrl = hierarchy.ResolvedUrl,
                    parentChain = hierarchy.ParentChain,
                    hierarchyError = hierarchy.Error,
                    regarding = FormatRegarding(record),
                    children = FormatChildrenSummary(children)
                });
        }

        private static CallToolResult HandleValidate(
            IOrganizationService orgService,
            bool isSite,
            string resource,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entityName = isSite ? SiteEntity : LocationEntity;
            Entity? existing = null;

            if (!string.IsNullOrWhiteSpace(target))
            {
                existing = ResolveRecord(orgService, entityName, target.Trim());
                if (existing == null)
                    return McpToolResults.Error($"{FormatResourceLabel(isSite)} '{target.Trim()}' was not found.");
            }

            var validation = ValidateInput(orgService, isSite, resource, existing, payload, isUpdate: existing != null);
            if (validation.ErrorResult != null)
                return validation.ErrorResult;

            return McpToolResults.Success(
                $"Validation passed for {FormatResourceLabel(isSite)} '{validation.Name ?? existing?.Id.ToString("D") ?? "(proposed)"}'" +
                (validation.ResolvedUrl != null ? $" (resolved URL: {validation.ResolvedUrl})." : ".") +
                " No records were created or modified.",
                new
                {
                    action = "validate",
                    resource,
                    status = "valid",
                    isValid = true,
                    executed = false,
                    targetId = existing?.Id.ToString("D"),
                    name = validation.Name,
                    absoluteUrl = validation.AbsoluteUrl,
                    relativeUrl = validation.RelativeUrl,
                    parentId = validation.ParentRef?.Id.ToString("D"),
                    parentType = validation.ParentRef?.LogicalName,
                    resolvedUrl = validation.ResolvedUrl,
                    tenantHost = validation.TenantHost,
                    parentChain = validation.ParentChain,
                    regarding = validation.RegardingRef != null
                        ? new
                        {
                            entity = validation.RegardingRef.LogicalName,
                            id = validation.RegardingRef.Id.ToString("D"),
                            documentManagementEnabled = validation.DocumentManagementEnabled
                        }
                        : null
                });
        }

        private static async Task<CallToolResult> HandleCreateAsync(
            ConnectionBundle conn,
            bool isSite,
            string resource,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var validation = ValidateInput(conn.OrgService, isSite, resource, existing: null, payload, isUpdate: false);
            if (validation.ErrorResult != null)
                return validation.ErrorResult;

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE {FormatResourceLabel(isSite)} '{validation.Name}'" +
                    (validation.ResolvedUrl != null ? $" -> {validation.ResolvedUrl}." : "."),
                    new
                    {
                        action = "create",
                        resource,
                        status = "not_executed",
                        executed = false,
                        name = validation.Name,
                        description = validation.Description,
                        absoluteUrl = validation.AbsoluteUrl,
                        relativeUrl = validation.RelativeUrl,
                        parentId = validation.ParentRef?.Id.ToString("D"),
                        parentType = validation.ParentRef?.LogicalName,
                        resolvedUrl = validation.ResolvedUrl,
                        parentChain = validation.ParentChain,
                        regarding = validation.RegardingRef != null
                            ? new { entity = validation.RegardingRef.LogicalName, id = validation.RegardingRef.Id.ToString("D") }
                            : null,
                        isDefault = validation.IsDefault
                    });
            }

            conn.Context.AssertMutationAllowed($"manage_admin({resource}, create)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Create {FormatResourceLabel(isSite)} \"{validation.Name}\" in {conn.EnvFolderName}?\n" +
                $"• Resolved URL: {validation.ResolvedUrl ?? "(none)"}\n" +
                (validation.RegardingRef != null
                    ? $"• Regarding: {validation.RegardingRef.LogicalName} ({validation.RegardingRef.Id:D})\n"
                    : "") +
                "• Only Dataverse metadata will be created.",
                isSite ? "confirmCreateSharePointSite" : "confirmCreateDocumentLocation",
                isSite ? "Yes, create SharePoint site" : "Yes, create document location",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Create {resource} {validation.Name}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Creating {FormatResourceLabel(isSite)} '{validation.Name}'",
                    new
                    {
                        action = "create",
                        resource,
                        name = validation.Name,
                        resolvedUrl = validation.ResolvedUrl
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var entity = BuildEntityForCreate(isSite, validation);
            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);

            // Re-read the created record to verify persisted fields and regarding link
            var persisted = TryRetrieveRecord(conn.OrgService, entity.LogicalName, createdId);
            if (persisted == null)
            {
                entity.Id = createdId;
                persisted = entity;
            }

            var cache = new Dictionary<(string, Guid), Entity?> { [(persisted.LogicalName, persisted.Id)] = persisted };
            var hierarchy = ResolveExistingHierarchy(conn.OrgService, persisted, cache);
            var resolvedUrl = hierarchy.ResolvedUrl ?? validation.ResolvedUrl;

            return McpToolResults.Success(
                $"Created {FormatResourceLabel(isSite)} '{validation.Name}' ({createdId:D})" +
                (resolvedUrl != null ? $" -> {resolvedUrl}." : "."),
                new
                {
                    action = "create",
                    resource,
                    status = "created",
                    executed = true,
                    id = createdId.ToString("D"),
                    record = FormatRecord(persisted),
                    resolvedUrl,
                    parentChain = hierarchy.ParentChain.Count > 0 ? hierarchy.ParentChain : validation.ParentChain,
                    regarding = FormatRegarding(persisted)
                });
        }

        private static async Task<CallToolResult> HandleUpdateAsync(
            ConnectionBundle conn,
            bool isSite,
            string resource,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error($"target ({resource} GUID or name) is required for update.");

            var entityName = isSite ? SiteEntity : LocationEntity;
            var existing = ResolveRecord(conn.OrgService, entityName, target.Trim());
            if (existing == null)
                return McpToolResults.Error($"{FormatResourceLabel(isSite)} '{target.Trim()}' was not found.");

            var validation = ValidateInput(conn.OrgService, isSite, resource, existing, payload, isUpdate: true);
            if (validation.ErrorResult != null)
                return validation.ErrorResult;

            var update = new Entity(entityName, existing.Id);
            var changed = new List<string>();

            if (payload.HasKey("name") && !string.Equals(validation.Name, existing.GetAttributeValue<string>("name"), StringComparison.Ordinal))
            {
                update["name"] = validation.Name;
                changed.Add("name");
            }
            if (payload.HasKey("description") && !string.Equals(validation.Description, existing.GetAttributeValue<string>("description"), StringComparison.Ordinal))
            {
                update["description"] = validation.Description;
                changed.Add("description");
            }
            if (payload.HasKey("absolute_url") && !string.Equals(validation.AbsoluteUrl, existing.GetAttributeValue<string>("absoluteurl"), StringComparison.Ordinal))
            {
                update["absoluteurl"] = validation.AbsoluteUrl;
                changed.Add("absolute_url");
            }
            if (payload.HasKey("relative_url") && !string.Equals(validation.RelativeUrl, existing.GetAttributeValue<string>("relativeurl"), StringComparison.Ordinal))
            {
                update["relativeurl"] = validation.RelativeUrl;
                changed.Add("relative_url");
            }
            if (payload.HasKey("parent_id"))
            {
                var parentAttr = isSite ? "parentsite" : "parentsiteorlocation";
                var existingParent = existing.GetAttributeValue<EntityReference>(parentAttr);
                if (existingParent?.Id != validation.ParentRef?.Id ||
                    !string.Equals(existingParent?.LogicalName, validation.ParentRef?.LogicalName, StringComparison.OrdinalIgnoreCase))
                {
                    update[parentAttr] = validation.ParentRef;
                    changed.Add("parent_id");
                }
            }
            if (!isSite && (payload.HasKey("regarding_entity") || payload.HasKey("regarding_id")))
            {
                var existingRegarding = existing.GetAttributeValue<EntityReference>("regardingobjectid");
                if (existingRegarding?.Id != validation.RegardingRef?.Id ||
                    !string.Equals(existingRegarding?.LogicalName, validation.RegardingRef?.LogicalName, StringComparison.OrdinalIgnoreCase))
                {
                    update["regardingobjectid"] = validation.RegardingRef;
                    changed.Add("regarding");
                }
            }
            if (isSite && payload.HasKey("is_default") && validation.IsDefault.HasValue)
            {
                if (existing.GetAttributeValue<bool?>("isdefault") != validation.IsDefault.Value)
                {
                    update["isdefault"] = validation.IsDefault.Value;
                    changed.Add("is_default");
                }
            }
            if (validation.ServiceType.HasValue && (payload.HasKey("service_type") || (isSite && payload.HasKey("site_type"))))
            {
                if (existing.GetAttributeValue<OptionSetValue>("servicetype")?.Value != validation.ServiceType.Value)
                {
                    update["servicetype"] = new OptionSetValue(validation.ServiceType.Value);
                    changed.Add("service_type");
                }
            }
            if (!isSite && validation.LocationType.HasValue && payload.HasKey("location_type"))
            {
                if (existing.GetAttributeValue<OptionSetValue>("locationtype")?.Value != validation.LocationType.Value)
                {
                    update["locationtype"] = new OptionSetValue(validation.LocationType.Value);
                    changed.Add("location_type");
                }
            }

            var currentName = existing.GetAttributeValue<string>("name") ?? existing.Id.ToString("D");
            if (changed.Count == 0)
            {
                return McpToolResults.Success(
                    $"{FormatResourceLabel(isSite)} '{currentName}' ({existing.Id:D}) already matches the requested values (no changes).",
                    new
                    {
                        action = "update",
                        resource,
                        status = "no_changes",
                        executed = false,
                        id = existing.Id.ToString("D"),
                        name = currentName,
                        resolvedUrl = validation.ResolvedUrl
                    });
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE {FormatResourceLabel(isSite)} '{currentName}' ({existing.Id:D}): {string.Join(", ", changed)}.",
                    new
                    {
                        action = "update",
                        resource,
                        status = "not_executed",
                        executed = false,
                        id = existing.Id.ToString("D"),
                        name = validation.Name ?? currentName,
                        changedFields = changed,
                        resolvedUrl = validation.ResolvedUrl,
                        parentChain = validation.ParentChain
                    });
            }

            conn.Context.AssertMutationAllowed($"manage_admin({resource}, update)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Update {FormatResourceLabel(isSite)} \"{currentName}\" ({existing.Id:D}) in {conn.EnvFolderName}?\n" +
                $"• Changed fields: {string.Join(", ", changed)}\n" +
                $"• Resolved URL: {validation.ResolvedUrl ?? "(none)"}",
                isSite ? "confirmUpdateSharePointSite" : "confirmUpdateDocumentLocation",
                isSite ? "Yes, update SharePoint site" : "Yes, update document location",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Update {resource} {currentName}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Updating {FormatResourceLabel(isSite)} '{currentName}' ({existing.Id:D})",
                    new
                    {
                        action = "update",
                        resource,
                        id = existing.Id.ToString("D"),
                        name = currentName,
                        changedFields = changed
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            var persisted = TryRetrieveRecord(conn.OrgService, entityName, existing.Id) ?? existing;
            var cache = new Dictionary<(string, Guid), Entity?> { [(persisted.LogicalName, persisted.Id)] = persisted };
            var hierarchy = ResolveExistingHierarchy(conn.OrgService, persisted, cache);
            var resolvedUrl = hierarchy.ResolvedUrl ?? validation.ResolvedUrl;

            return McpToolResults.Success(
                $"Updated {FormatResourceLabel(isSite)} '{validation.Name ?? currentName}' ({existing.Id:D}): {string.Join(", ", changed)}.",
                new
                {
                    action = "update",
                    resource,
                    status = "updated",
                    executed = true,
                    id = existing.Id.ToString("D"),
                    changedFields = changed,
                    record = FormatRecord(persisted),
                    resolvedUrl,
                    parentChain = hierarchy.ParentChain.Count > 0 ? hierarchy.ParentChain : validation.ParentChain,
                    regarding = FormatRegarding(persisted)
                });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            bool isSite,
            string resource,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error($"target ({resource} GUID or name) is required for delete.");

            var entityName = isSite ? SiteEntity : LocationEntity;
            var existing = ResolveRecord(conn.OrgService, entityName, target.Trim());
            if (existing == null)
                return McpToolResults.Error($"{FormatResourceLabel(isSite)} '{target.Trim()}' was not found.");

            var name = existing.GetAttributeValue<string>("name") ?? existing.Id.ToString("D");

            // Block deletion if any child sites or child document locations still reference this record
            var children = FindChildren(conn.OrgService, isSite, existing.Id);
            if (children.TotalCount > 0)
            {
                var parts = new List<string>();
                if (children.ChildSites.Count > 0)
                    parts.Add($"{children.ChildSites.Count} child SharePoint site(s)");
                if (children.ChildLocations.Count > 0)
                    parts.Add($"{children.ChildLocations.Count} child document location(s)");

                return McpToolResults.Error(
                    $"Cannot delete {FormatResourceLabel(isSite)} '{name}' ({existing.Id:D}) while it still has {string.Join(" and ", parts)}.",
                    "Delete or reparent all child sites/document locations before deleting this record.",
                    new
                    {
                        action = "delete",
                        resource,
                        status = "blocked_has_children",
                        executed = false,
                        id = existing.Id.ToString("D"),
                        name,
                        childSiteIds = children.ChildSites.Select(c => c.Id.ToString("D")).ToArray(),
                        childLocationIds = children.ChildLocations.Select(c => c.Id.ToString("D")).ToArray(),
                        children = FormatChildrenSummary(children),
                        sharepointContentDeleted = false
                    });
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE Dataverse metadata record for {FormatResourceLabel(isSite)} '{name}' ({existing.Id:D}). {MetadataOnlyDeleteNote}",
                    new
                    {
                        action = "delete",
                        resource,
                        status = "not_executed",
                        executed = false,
                        id = existing.Id.ToString("D"),
                        name,
                        childCount = 0,
                        sharepointContentDeleted = false,
                        note = MetadataOnlyDeleteNote
                    });
            }

            conn.Context.AssertMutationAllowed($"manage_admin({resource}, delete)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Delete Dataverse metadata record for {FormatResourceLabel(isSite)} \"{name}\" ({existing.Id:D}) in {conn.EnvFolderName}?\n" +
                $"• Child records verified: 0\n" +
                $"• {MetadataOnlyDeleteNote}",
                isSite ? "confirmDeleteSharePointSite" : "confirmDeleteDocumentLocation",
                isSite ? "Yes, delete SharePoint site metadata" : "Yes, delete document location metadata",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Delete {resource} {name}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting {FormatResourceLabel(isSite)} '{name}' ({existing.Id:D})",
                    new
                    {
                        action = "delete",
                        resource,
                        id = existing.Id.ToString("D"),
                        name,
                        sharepointContentDeleted = false
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, entityName, existing.Id);

            return McpToolResults.Success(
                $"Deleted Dataverse metadata record for {FormatResourceLabel(isSite)} '{name}' ({existing.Id:D}). {MetadataOnlyDeleteNote}",
                new
                {
                    action = "delete",
                    resource,
                    status = "deleted",
                    executed = true,
                    id = existing.Id.ToString("D"),
                    name,
                    sharepointContentDeleted = false,
                    note = MetadataOnlyDeleteNote
                });
        }

        // =========================================================================
        // Validation & Hierarchy Resolution
        // =========================================================================

        private sealed class ValidationResult
        {
            public CallToolResult? ErrorResult { get; init; }
            public string? Name { get; init; }
            public string? Description { get; init; }
            public string? AbsoluteUrl { get; init; }
            public string? RelativeUrl { get; init; }
            public EntityReference? ParentRef { get; init; }
            public EntityReference? RegardingRef { get; init; }
            public bool? DocumentManagementEnabled { get; init; }
            public bool? IsDefault { get; init; }
            public int? ServiceType { get; init; }
            public int? LocationType { get; init; }
            public string? ResolvedUrl { get; init; }
            public string? TenantHost { get; init; }
            public List<object> ParentChain { get; init; } = [];
        }

        private static ValidationResult ValidateInput(
            IOrganizationService orgService,
            bool isSite,
            string resource,
            Entity? existing,
            McpPayload payload,
            bool isUpdate)
        {
            var name = payload.HasKey("name")
                ? payload.GetNullableString("name")?.Trim()
                : existing?.GetAttributeValue<string>("name");

            if (!isUpdate && string.IsNullOrWhiteSpace(name))
                return Fail(McpToolResults.Error($"payload.name is required for {resource} create."));
            if (payload.HasKey("name") && string.IsNullOrWhiteSpace(name))
                return Fail(McpToolResults.Error("payload.name cannot be empty."));

            var description = payload.HasKey("description")
                ? payload.GetNullableString("description")
                : existing?.GetAttributeValue<string>("description");

            var isDefault = isSite
                ? (payload.HasKey("is_default") ? payload.GetNullableBool("is_default") : existing?.GetAttributeValue<bool?>("isdefault"))
                : null;

            int? serviceType = null;
            if (payload.HasKey("service_type"))
            {
                if (!TryParseServiceType(payload.GetNullableString("service_type"), out var parsedService))
                    return Fail(McpToolResults.Error(
                        $"Invalid payload.service_type '{payload.GetNullableString("service_type")}'.",
                        "Valid values: 'sharepoint' (0), 'onedrive' (1), 'shared_with_me' (2), 'ms_teams' (3)."));
                serviceType = parsedService;
            }
            else if (isSite && payload.HasKey("site_type"))
            {
                if (!TryParseServiceType(payload.GetNullableString("site_type"), out var parsedSiteType))
                    return Fail(McpToolResults.Error(
                        $"Invalid payload.site_type '{payload.GetNullableString("site_type")}'.",
                        "Valid values: 'sharepoint' (0), 'onedrive' (1), 'shared_with_me' (2), 'ms_teams' (3)."));
                serviceType = parsedSiteType;
            }
            else if (existing != null)
            {
                serviceType = existing.GetAttributeValue<OptionSetValue>("servicetype")?.Value;
            }

            int? locationType = null;
            if (!isSite && payload.HasKey("location_type"))
            {
                if (!TryParseLocationType(payload.GetNullableString("location_type"), out var parsedLocType))
                    return Fail(McpToolResults.Error(
                        $"Invalid payload.location_type '{payload.GetNullableString("location_type")}'.",
                        "Valid values: 'general' (0) or 'onenote' (1)."));
                locationType = parsedLocType;
            }
            else if (!isSite && existing != null)
            {
                locationType = existing.GetAttributeValue<OptionSetValue>("locationtype")?.Value;
            }

            // Resolve effective absolute_url, relative_url, parent
            var parentAttr = isSite ? "parentsite" : "parentsiteorlocation";
            var absoluteUrl = payload.HasKey("absolute_url")
                ? payload.GetNullableString("absolute_url")?.Trim()
                : existing?.GetAttributeValue<string>("absoluteurl")?.Trim();

            var relativeUrl = payload.HasKey("relative_url")
                ? payload.GetNullableString("relative_url")?.Trim()
                : existing?.GetAttributeValue<string>("relativeurl")?.Trim();

            EntityReference? parentRef = existing?.GetAttributeValue<EntityReference>(parentAttr);
            if (payload.HasKey("parent_id"))
            {
                var rawParentId = payload.GetNullableString("parent_id")?.Trim();
                if (string.IsNullOrWhiteSpace(rawParentId))
                {
                    parentRef = null;
                }
                else
                {
                    if (!Guid.TryParse(rawParentId, out var parsedParentId) || parsedParentId == Guid.Empty)
                        return Fail(McpToolResults.Error("payload.parent_id must be a valid non-empty GUID."));

                    var parentTypeResult = ResolveParentEntityType(orgService, isSite, parsedParentId, payload.GetNullableString("parent_type"), existing);
                    if (parentTypeResult.Error != null)
                        return Fail(parentTypeResult.Error);

                    parentRef = new EntityReference(parentTypeResult.LogicalName!, parsedParentId);
                }
            }

            var hasAbsolute = !string.IsNullOrWhiteSpace(absoluteUrl);
            var hasParent = parentRef != null && parentRef.Id != Guid.Empty;
            var hasRelative = !string.IsNullOrWhiteSpace(relativeUrl);

            if (hasAbsolute && hasParent)
                return Fail(McpToolResults.Error(
                    $"Provide either absolute_url OR parent_id + relative_url for {resource}, not both."));

            if (!hasAbsolute && !hasParent)
                return Fail(McpToolResults.Error(
                    $"Provide either absolute_url (for a root record) OR parent_id + relative_url for {resource}."));

            // Resolve expected tenant host (explicit allowed_tenant_host or existing default/root sharepointsite)
            var explicitTenantRaw = payload.GetNullableString("allowed_tenant_host")?.Trim();
            string? expectedTenantHost = null;
            if (!string.IsNullOrWhiteSpace(explicitTenantRaw))
            {
                if (!TryNormalizeTenantHost(explicitTenantRaw, out expectedTenantHost))
                    return Fail(McpToolResults.Error($"Invalid payload.allowed_tenant_host '{explicitTenantRaw}'."));
            }
            else
            {
                expectedTenantHost = DiscoverExistingTenantHost(orgService);
            }

            string? resolvedUrl = null;
            string? resolvedTenantHost = null;
            var parentChain = new List<object>();

            if (hasAbsolute)
            {
                var urlError = ValidateAbsoluteUrl(absoluteUrl!, out var parsedUri);
                if (urlError != null)
                    return Fail(urlError);

                resolvedTenantHost = parsedUri!.Host;
                if (!string.IsNullOrWhiteSpace(expectedTenantHost) &&
                    !string.Equals(parsedUri.Host, expectedTenantHost, StringComparison.OrdinalIgnoreCase))
                {
                    return Fail(McpToolResults.Error(
                        $"Cross-tenant SharePoint URL rejected: host '{parsedUri.Host}' does not match allowed tenant host '{expectedTenantHost}'.",
                        "Use a SharePoint URL within the environment's configured tenant or pass the matching allowed_tenant_host.",
                        new
                        {
                            status = "blocked_cross_tenant",
                            isValid = false,
                            executed = false,
                            urlHost = parsedUri.Host,
                            expectedTenantHost
                        }));
                }

                resolvedUrl = parsedUri.AbsoluteUri.TrimEnd('/');
            }
            else
            {
                // Parent + relative_url mode
                if (!hasRelative)
                    return Fail(McpToolResults.Error($"payload.relative_url is required when parent_id is specified for {resource}."));

                var relError = ValidateRelativeUrl(relativeUrl!);
                if (relError != null)
                    return Fail(relError);

                var cache = new Dictionary<(string, Guid), Entity?>();
                if (existing != null)
                    cache[(existing.LogicalName, existing.Id)] = existing;

                var chainResult = WalkParentChain(
                    orgService,
                    parentRef!,
                    selfEntityName: existing?.LogicalName,
                    selfId: existing?.Id,
                    cache);

                if (chainResult.Error != null)
                    return Fail(chainResult.Error);

                parentChain = chainResult.Chain;

                if (chainResult.RootUri == null)
                    return Fail(McpToolResults.Error(
                        "Parent hierarchy does not resolve to a valid root SharePoint absolute URL."));

                resolvedTenantHost = chainResult.RootUri.Host;
                if (!string.IsNullOrWhiteSpace(expectedTenantHost) &&
                    !string.Equals(chainResult.RootUri.Host, expectedTenantHost, StringComparison.OrdinalIgnoreCase))
                {
                    return Fail(McpToolResults.Error(
                        $"Cross-tenant SharePoint URL rejected: resolved root host '{chainResult.RootUri.Host}' does not match allowed tenant host '{expectedTenantHost}'.",
                        "Use a parent site within the environment's configured tenant.",
                        new
                        {
                            status = "blocked_cross_tenant",
                            isValid = false,
                            executed = false,
                            urlHost = chainResult.RootUri.Host,
                            expectedTenantHost
                        }));
                }

                if (!TryCombineWithinBase(chainResult.ResolvedParentUri!, relativeUrl!, out var combinedUri, out var combineError))
                {
                    return Fail(McpToolResults.Error(
                        combineError!,
                        "Use a clean relative folder/segment name without path traversal ('..', '%2e', backslashes, or scheme prefixes).",
                        new
                        {
                            status = "blocked_path_traversal",
                            isValid = false,
                            executed = false,
                            relativeUrl,
                            parentUrl = chainResult.ResolvedParentUri!.AbsoluteUri.TrimEnd('/')
                        }));
                }

                resolvedUrl = combinedUri!.AbsoluteUri.TrimEnd('/');
            }

            // Regarding record validation (document_location only)
            EntityReference? regardingRef = !isSite ? existing?.GetAttributeValue<EntityReference>("regardingobjectid") : null;
            bool? docMgmtEnabled = null;

            if (!isSite && (payload.HasKey("regarding_entity") || payload.HasKey("regarding_id")))
            {
                var regEntity = payload.GetNullableString("regarding_entity")?.Trim().ToLowerInvariant();
                var rawRegId = payload.GetNullableString("regarding_id")?.Trim();

                if (string.IsNullOrWhiteSpace(regEntity) && string.IsNullOrWhiteSpace(rawRegId))
                {
                    regardingRef = null;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(regEntity) || string.IsNullOrWhiteSpace(rawRegId))
                        return Fail(McpToolResults.Error("Both payload.regarding_entity and payload.regarding_id must be provided together."));

                    if (!Guid.TryParse(rawRegId, out var parsedRegId) || parsedRegId == Guid.Empty)
                        return Fail(McpToolResults.Error("payload.regarding_id must be a valid non-empty GUID."));

                    var regError = ValidateRegardingRecord(orgService, regEntity, parsedRegId, out docMgmtEnabled);
                    if (regError != null)
                        return Fail(regError);

                    regardingRef = new EntityReference(regEntity, parsedRegId);
                }
            }
            else if (!isSite && regardingRef != null && regardingRef.Id != Guid.Empty && !string.IsNullOrWhiteSpace(regardingRef.LogicalName))
            {
                // On validate of an existing document_location, also check its regarding record
                if (!isUpdate || payload.HasKey("regarding_entity") || payload.HasKey("regarding_id"))
                {
                    var regError = ValidateRegardingRecord(orgService, regardingRef.LogicalName, regardingRef.Id, out docMgmtEnabled);
                    if (regError != null)
                        return Fail(regError);
                }
            }

            return new ValidationResult
            {
                Name = name,
                Description = description,
                AbsoluteUrl = hasAbsolute ? absoluteUrl : null,
                RelativeUrl = hasParent ? relativeUrl : null,
                ParentRef = hasParent ? parentRef : null,
                RegardingRef = regardingRef,
                DocumentManagementEnabled = docMgmtEnabled,
                IsDefault = isDefault,
                ServiceType = serviceType,
                LocationType = locationType,
                ResolvedUrl = resolvedUrl,
                TenantHost = resolvedTenantHost,
                ParentChain = parentChain
            };
        }

        private static ValidationResult Fail(CallToolResult error) => new() { ErrorResult = error };

        internal static CallToolResult? ValidateAbsoluteUrl(string url, out Uri? parsedUri)
        {
            parsedUri = null;
            if (string.IsNullOrWhiteSpace(url))
                return McpToolResults.Error("payload.absolute_url cannot be empty.");

            if (ContainsPathTraversalOrUnsafeChars(url, rejectAnyEncodedDot: false))
            {
                return McpToolResults.Error(
                    $"Invalid absolute_url '{url}': path traversal ('..', '%2e%2e') or backslashes are not allowed.",
                    "Provide a clean HTTPS SharePoint site URL without traversal sequences or backslashes.",
                    new { status = "blocked_path_traversal", isValid = false, executed = false, absoluteUrl = url });
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return McpToolResults.Error($"Invalid absolute_url '{url}': must be a valid absolute HTTPS URI.");

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error(
                    $"Invalid absolute_url '{url}': only 'https://' URLs are allowed (got '{uri.Scheme}').");

            if (!string.IsNullOrEmpty(uri.UserInfo))
                return McpToolResults.Error($"Invalid absolute_url '{url}': userinfo credentials in URL are not allowed.");

            if (!string.IsNullOrEmpty(uri.Fragment))
                return McpToolResults.Error($"Invalid absolute_url '{url}': URL fragments ('#...') are not allowed.");

            if (!string.IsNullOrEmpty(uri.Query))
                return McpToolResults.Error($"Invalid absolute_url '{url}': query strings ('?...') are not allowed.");

            if (string.IsNullOrWhiteSpace(uri.Host))
                return McpToolResults.Error($"Invalid absolute_url '{url}': host is required.");

            parsedUri = uri;
            return null;
        }

        internal static CallToolResult? ValidateRelativeUrl(string relativeUrl)
        {
            if (string.IsNullOrWhiteSpace(relativeUrl))
                return McpToolResults.Error("payload.relative_url cannot be empty or whitespace.");

            var trimmed = relativeUrl.Trim();

            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("://", StringComparison.Ordinal) ||
                trimmed.StartsWith("//", StringComparison.Ordinal) ||
                trimmed.StartsWith("/", StringComparison.Ordinal))
            {
                return McpToolResults.Error(
                    $"Invalid relative_url '{relativeUrl}': scheme prefixes and root-relative paths are not allowed.",
                    "Provide a relative folder/site path beneath the parent (e.g. 'account' or 'Contoso_123').",
                    new { status = "blocked_path_traversal", isValid = false, executed = false, relativeUrl });
            }

            if (ContainsPathTraversalOrUnsafeChars(trimmed, rejectAnyEncodedDot: true))
            {
                return McpToolResults.Error(
                    $"Invalid relative_url '{relativeUrl}': path traversal ('..', '%2e') or backslashes are not allowed.",
                    "Provide a relative path that stays within the parent SharePoint site/location.",
                    new { status = "blocked_path_traversal", isValid = false, executed = false, relativeUrl });
            }

            return null;
        }

        private static bool ContainsPathTraversalOrUnsafeChars(string raw, bool rejectAnyEncodedDot)
        {
            if (raw.IndexOf('\0') >= 0 || raw.Any(char.IsControl))
                return true;

            if (raw.Contains('\\', StringComparison.Ordinal))
                return true;

            if (raw.Contains("..", StringComparison.Ordinal))
                return true;

            if (raw.Contains("%5c", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("%00", StringComparison.OrdinalIgnoreCase))
                return true;

            if (rejectAnyEncodedDot && raw.Contains("%2e", StringComparison.OrdinalIgnoreCase))
                return true;

            if (raw.Contains("%2e%2e", StringComparison.OrdinalIgnoreCase))
                return true;

            // Iteratively URL-decode up to 3 times to catch single/double-encoded traversal
            var decoded = raw;
            for (var i = 0; i < 3; i++)
            {
                string next;
                try
                {
                    next = Uri.UnescapeDataString(decoded);
                }
                catch
                {
                    return true;
                }

                if (next.Contains('\\', StringComparison.Ordinal) ||
                    next.Contains("..", StringComparison.Ordinal) ||
                    next.IndexOf('\0') >= 0)
                    return true;

                // Check individual path segments for '.' or '..'
                var segments = next.Split('/', StringSplitOptions.RemoveEmptyEntries);
                foreach (var seg in segments)
                {
                    if (seg == "." || seg == "..")
                        return true;
                }

                if (string.Equals(next, decoded, StringComparison.Ordinal))
                    break;
                decoded = next;
            }

            return false;
        }

        private static bool TryCombineWithinBase(Uri baseUri, string relativePath, out Uri? combinedUri, out string? error)
        {
            combinedUri = null;
            error = null;

            var baseText = baseUri.AbsoluteUri;
            if (!baseText.EndsWith("/", StringComparison.Ordinal))
                baseText += "/";
            var normalizedBase = new Uri(baseText, UriKind.Absolute);

            if (!Uri.TryCreate(normalizedBase, relativePath.Trim(), out var candidate))
            {
                error = $"Could not resolve relative_url '{relativePath}' against parent URL '{baseUri.AbsoluteUri.TrimEnd('/')}'.";
                return false;
            }

            if (!string.Equals(candidate.Scheme, normalizedBase.Scheme, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(candidate.Host, normalizedBase.Host, StringComparison.OrdinalIgnoreCase) ||
                candidate.Port != normalizedBase.Port ||
                !candidate.AbsolutePath.StartsWith(normalizedBase.AbsolutePath, StringComparison.OrdinalIgnoreCase))
            {
                error = $"Invalid relative_url '{relativePath}': resolved URI '{candidate.AbsoluteUri}' escapes outside parent base URI '{normalizedBase.AbsoluteUri}'.";
                return false;
            }

            combinedUri = candidate;
            return true;
        }

        private sealed class ParentChainResult
        {
            public CallToolResult? Error { get; init; }
            public Uri? RootUri { get; init; }
            public Uri? ResolvedParentUri { get; init; }
            public List<object> Chain { get; init; } = [];
        }

        private static ParentChainResult WalkParentChain(
            IOrganizationService orgService,
            EntityReference immediateParent,
            string? selfEntityName,
            Guid? selfId,
            Dictionary<(string, Guid), Entity?> cache)
        {
            var visited = new HashSet<(string, Guid)>();
            if (selfId.HasValue && selfId.Value != Guid.Empty && !string.IsNullOrWhiteSpace(selfEntityName))
            {
                var selfKey = (selfEntityName.ToLowerInvariant(), selfId.Value);
                visited.Add(selfKey);
                if (string.Equals(immediateParent.LogicalName, selfEntityName, StringComparison.OrdinalIgnoreCase) &&
                    immediateParent.Id == selfId.Value)
                {
                    return new ParentChainResult
                    {
                        Error = McpToolResults.Error(
                            $"Parent hierarchy cycle detected: record '{selfId.Value:D}' cannot be its own parent.",
                            "Choose a different ancestor site or document location as parent_id.",
                            new { status = "blocked_cycle", isValid = false, executed = false, selfId = selfId.Value.ToString("D") })
                    };
                }
            }

            var nodes = new List<Entity>();
            var currentRef = immediateParent;
            var depth = 0;

            while (currentRef != null && currentRef.Id != Guid.Empty)
            {
                if (++depth > MaxHierarchyDepth)
                {
                    return new ParentChainResult
                    {
                        Error = McpToolResults.Error(
                            $"Parent hierarchy exceeded maximum depth ({MaxHierarchyDepth}); possible cycle detected.",
                            "Verify parent references do not form a loop.",
                            new { status = "blocked_cycle", isValid = false, executed = false })
                    };
                }

                var key = (currentRef.LogicalName.ToLowerInvariant(), currentRef.Id);
                if (!visited.Add(key))
                {
                    var cycleLabels = nodes.Select(n => n.GetAttributeValue<string>("name") ?? n.Id.ToString("D")).ToList();
                    cycleLabels.Add(currentRef.Id.ToString("D"));
                    return new ParentChainResult
                    {
                        Error = McpToolResults.Error(
                            $"Parent hierarchy cycle detected involving '{currentRef.LogicalName}' ({currentRef.Id:D}).",
                            "Break the parent loop or choose a parent that is not a descendant of this record.",
                            new
                            {
                                status = "blocked_cycle",
                                isValid = false,
                                executed = false,
                                cycleNodeId = currentRef.Id.ToString("D"),
                                cyclePath = cycleLabels
                            })
                    };
                }

                var entity = GetCachedOrRetrieve(orgService, currentRef.LogicalName, currentRef.Id, cache);
                if (entity == null)
                {
                    return new ParentChainResult
                    {
                        Error = McpToolResults.Error(
                            $"Parent {currentRef.LogicalName} '{currentRef.Id:D}' was not found.",
                            "Verify payload.parent_id and payload.parent_type refer to an existing SharePoint site or document location.")
                    };
                }

                nodes.Add(entity);

                var absUrl = entity.GetAttributeValue<string>("absoluteurl")?.Trim();
                if (!string.IsNullOrWhiteSpace(absUrl))
                {
                    // Reached root
                    var urlErr = ValidateAbsoluteUrl(absUrl, out var rootUri);
                    if (urlErr != null)
                        return new ParentChainResult { Error = urlErr };

                    nodes.Reverse(); // Root -> ... -> immediate parent
                    var runningUri = rootUri!;
                    var chain = new List<object>();

                    for (var i = 0; i < nodes.Count; i++)
                    {
                        var node = nodes[i];
                        if (i > 0)
                        {
                            var rel = node.GetAttributeValue<string>("relativeurl")?.Trim();
                            if (string.IsNullOrWhiteSpace(rel))
                            {
                                return new ParentChainResult
                                {
                                    Error = McpToolResults.Error(
                                        $"Ancestor {node.LogicalName} '{node.Id:D}' is missing relativeurl.")
                                };
                            }

                            var relErr = ValidateRelativeUrl(rel);
                            if (relErr != null)
                                return new ParentChainResult { Error = relErr };

                            if (!TryCombineWithinBase(runningUri, rel, out var nextUri, out var combineErr))
                                return new ParentChainResult { Error = McpToolResults.Error(combineErr!) };

                            runningUri = nextUri!;
                        }

                        chain.Add(new
                        {
                            entity = node.LogicalName,
                            id = node.Id.ToString("D"),
                            name = node.GetAttributeValue<string>("name"),
                            absoluteUrl = node.GetAttributeValue<string>("absoluteurl"),
                            relativeUrl = node.GetAttributeValue<string>("relativeurl"),
                            resolvedUrl = runningUri.AbsoluteUri.TrimEnd('/')
                        });
                    }

                    return new ParentChainResult
                    {
                        RootUri = rootUri,
                        ResolvedParentUri = runningUri,
                        Chain = chain
                    };
                }

                var parentAttr = string.Equals(entity.LogicalName, SiteEntity, StringComparison.OrdinalIgnoreCase)
                    ? "parentsite"
                    : "parentsiteorlocation";
                currentRef = entity.GetAttributeValue<EntityReference>(parentAttr);
            }

            return new ParentChainResult
            {
                Error = McpToolResults.Error(
                    $"Parent chain for '{immediateParent.LogicalName}' ({immediateParent.Id:D}) does not terminate at a root record with an absoluteurl.")
            };
        }

        private static (string? ResolvedUrl, List<object> ParentChain, string? Error) ResolveExistingHierarchy(
            IOrganizationService orgService,
            Entity record,
            Dictionary<(string, Guid), Entity?> cache)
        {
            var abs = record.GetAttributeValue<string>("absoluteurl")?.Trim();
            if (!string.IsNullOrWhiteSpace(abs))
            {
                return (abs.TrimEnd('/'), [], null);
            }

            var parentAttr = string.Equals(record.LogicalName, SiteEntity, StringComparison.OrdinalIgnoreCase)
                ? "parentsite"
                : "parentsiteorlocation";
            var parentRef = record.GetAttributeValue<EntityReference>(parentAttr);
            var rel = record.GetAttributeValue<string>("relativeurl")?.Trim();

            if (parentRef == null || parentRef.Id == Guid.Empty)
                return (null, [], "Record has neither absoluteurl nor parent reference.");

            var chainResult = WalkParentChain(orgService, parentRef, record.LogicalName, record.Id, cache);
            if (chainResult.Error != null)
            {
                var errText = string.Join(" ", chainResult.Error.Content.OfType<TextContentBlock>().Select(b => b.Text));
                return (null, [], errText);
            }

            if (string.IsNullOrWhiteSpace(rel))
                return (chainResult.ResolvedParentUri?.AbsoluteUri.TrimEnd('/'), chainResult.Chain, "Record is missing relativeurl.");

            string? combineErr = null;
            if (ValidateRelativeUrl(rel) != null ||
                !TryCombineWithinBase(chainResult.ResolvedParentUri!, rel, out var combined, out combineErr))
            {
                return (null, chainResult.Chain, combineErr ?? $"Invalid relativeurl '{rel}'.");
            }

            return (combined!.AbsoluteUri.TrimEnd('/'), chainResult.Chain, null);
        }

        private static CallToolResult? ValidateRegardingRecord(
            IOrganizationService orgService,
            string regardingEntity,
            Guid regardingId,
            out bool? docMgmtEnabled)
        {
            docMgmtEnabled = null;

            // Check IsDocumentManagementEnabled when table metadata is available
            try
            {
                var resp = DataverseMutationExecutor.ExecuteReadOnly(orgService, new RetrieveEntityRequest
                {
                    LogicalName = regardingEntity,
                    EntityFilters = EntityFilters.Entity
                });
                if (resp is RetrieveEntityResponse metaResp && metaResp.EntityMetadata != null)
                {
                    docMgmtEnabled = metaResp.EntityMetadata.IsDocumentManagementEnabled;
                    if (docMgmtEnabled == false)
                    {
                        return McpToolResults.Error(
                            $"SharePoint document management is not enabled on table '{regardingEntity}' (IsDocumentManagementEnabled=false).",
                            $"Enable SharePoint document management for table '{regardingEntity}' before linking document locations.",
                            new
                            {
                                status = "blocked_doc_mgmt_disabled",
                                isValid = false,
                                executed = false,
                                regardingEntity,
                                documentManagementEnabled = false
                            });
                    }
                }
            }
            catch
            {
                // Gracefully proceed if metadata check is unavailable or unmocked
            }

            // Verify target record exists
            try
            {
                var found = orgService.Retrieve(regardingEntity, regardingId, new ColumnSet(false));
                if (found == null)
                {
                    return McpToolResults.Error(
                        $"Regarding record '{regardingEntity}' ({regardingId:D}) was not found.",
                        "Verify payload.regarding_entity and payload.regarding_id refer to an existing Dataverse record.");
                }
            }
            catch (Exception ex)
            {
                return McpToolResults.Error(
                    $"Regarding record '{regardingEntity}' ({regardingId:D}) could not be verified: {ex.Message}",
                    "Verify payload.regarding_entity and payload.regarding_id refer to an existing Dataverse record.");
            }

            return null;
        }

        private static (string? LogicalName, CallToolResult? Error) ResolveParentEntityType(
            IOrganizationService orgService,
            bool isSite,
            Guid parentId,
            string? rawParentType,
            Entity? existing)
        {
            if (isSite)
            {
                if (!string.IsNullOrWhiteSpace(rawParentType))
                {
                    var norm = rawParentType.Trim().ToLowerInvariant();
                    if (norm is not (SiteEntity or SiteResource or "site"))
                        return (null, McpToolResults.Error(
                            $"Invalid payload.parent_type '{rawParentType}' for {SiteResource}.",
                            $"A SharePoint site parent must be '{SiteEntity}'."));
                }
                return (SiteEntity, null);
            }

            if (!string.IsNullOrWhiteSpace(rawParentType))
            {
                return rawParentType.Trim().ToLowerInvariant() switch
                {
                    SiteEntity or SiteResource or "site" => (SiteEntity, null),
                    LocationEntity or LocationResource or "location" => (LocationEntity, null),
                    _ => (null, McpToolResults.Error(
                        $"Invalid payload.parent_type '{rawParentType}' for {LocationResource}.",
                        $"Valid values: '{SiteEntity}' or '{LocationEntity}'."))
                };
            }

            // Auto-detect when parent_type is omitted for document_location
            if (TryRetrieveRecord(orgService, SiteEntity, parentId) != null)
                return (SiteEntity, null);
            if (TryRetrieveRecord(orgService, LocationEntity, parentId) != null)
                return (LocationEntity, null);

            var existingParentType = existing?.GetAttributeValue<EntityReference>("parentsiteorlocation")?.LogicalName;
            if (!string.IsNullOrWhiteSpace(existingParentType))
                return (existingParentType, null);

            return (LocationEntity, null);
        }

        private static string? DiscoverExistingTenantHost(IOrganizationService orgService)
        {
            try
            {
                var query = new QueryExpression(SiteEntity)
                {
                    ColumnSet = new ColumnSet("sharepointsiteid", "absoluteurl", "isdefault", "parentsite"),
                    TopCount = 50
                };
                var result = orgService.RetrieveMultiple(query);
                if (result?.Entities == null || result.Entities.Count == 0)
                    return null;

                // Prefer default root site, then any root site with a valid HTTPS absoluteurl
                var candidates = result.Entities
                    .OrderByDescending(e => e.GetAttributeValue<bool?>("isdefault") == true)
                    .ThenBy(e => e.GetAttributeValue<EntityReference>("parentsite") != null);

                foreach (var site in candidates)
                {
                    var abs = site.GetAttributeValue<string>("absoluteurl")?.Trim();
                    if (!string.IsNullOrWhiteSpace(abs) &&
                        Uri.TryCreate(abs, UriKind.Absolute, out var uri) &&
                        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(uri.Host))
                    {
                        return uri.Host;
                    }
                }
            }
            catch
            {
                // Best-effort discovery
            }
            return null;
        }

        private static bool TryNormalizeTenantHost(string raw, out string? host)
        {
            host = null;
            var trimmed = raw.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) return false;

            if (trimmed.Contains("://", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
                    return false;
                host = uri.Host.ToLowerInvariant();
                return true;
            }

            var cleaned = trimmed.TrimEnd('/');
            if (cleaned.Contains('/', StringComparison.Ordinal) || cleaned.Contains('\\', StringComparison.Ordinal) || cleaned.Contains(' ', StringComparison.Ordinal))
                return false;

            host = cleaned.ToLowerInvariant();
            return true;
        }

        // =========================================================================
        // Entity Helpers & Formatting
        // =========================================================================

        private static Entity BuildEntityForCreate(bool isSite, ValidationResult validation)
        {
            var entity = new Entity(isSite ? SiteEntity : LocationEntity)
            {
                ["name"] = validation.Name
            };
            if (!string.IsNullOrEmpty(validation.Description))
                entity["description"] = validation.Description;

            if (!string.IsNullOrWhiteSpace(validation.AbsoluteUrl))
            {
                entity["absoluteurl"] = validation.AbsoluteUrl;
            }
            else if (validation.ParentRef != null)
            {
                entity[isSite ? "parentsite" : "parentsiteorlocation"] = validation.ParentRef;
                entity["relativeurl"] = validation.RelativeUrl;
            }

            if (isSite && validation.IsDefault.HasValue)
                entity["isdefault"] = validation.IsDefault.Value;

            if (validation.ServiceType.HasValue)
                entity["servicetype"] = new OptionSetValue(validation.ServiceType.Value);

            if (!isSite)
            {
                if (validation.RegardingRef != null)
                    entity["regardingobjectid"] = validation.RegardingRef;
                if (validation.LocationType.HasValue)
                    entity["locationtype"] = new OptionSetValue(validation.LocationType.Value);
            }

            return entity;
        }

        private sealed class ChildrenInfo
        {
            public List<Entity> ChildSites { get; } = [];
            public List<Entity> ChildLocations { get; } = [];
            public int TotalCount => ChildSites.Count + ChildLocations.Count;
        }

        private static ChildrenInfo FindChildren(IOrganizationService orgService, bool isSite, Guid parentId)
        {
            var info = new ChildrenInfo();

            if (isSite)
            {
                var siteQuery = new QueryExpression(SiteEntity)
                {
                    ColumnSet = new ColumnSet("sharepointsiteid", "name", "relativeurl")
                };
                siteQuery.Criteria.AddCondition("parentsite", ConditionOperator.Equal, parentId);
                var sites = orgService.RetrieveMultiple(siteQuery);
                if (sites?.Entities != null)
                    info.ChildSites.AddRange(sites.Entities);
            }

            var locQuery = new QueryExpression(LocationEntity)
            {
                ColumnSet = new ColumnSet("sharepointdocumentlocationid", "name", "relativeurl")
            };
            locQuery.Criteria.AddCondition("parentsiteorlocation", ConditionOperator.Equal, parentId);
            var locs = orgService.RetrieveMultiple(locQuery);
            if (locs?.Entities != null)
                info.ChildLocations.AddRange(locs.Entities);

            return info;
        }

        private static Entity? ResolveRecord(IOrganizationService orgService, string entityName, string target)
        {
            if (Guid.TryParse(target, out var id) && id != Guid.Empty)
                return TryRetrieveRecord(orgService, entityName, id);

            var query = new QueryExpression(entityName)
            {
                ColumnSet = string.Equals(entityName, SiteEntity, StringComparison.OrdinalIgnoreCase) ? SiteColumns : LocationColumns,
                TopCount = 2
            };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, target);
            var result = orgService.RetrieveMultiple(query);
            return result?.Entities?.FirstOrDefault();
        }

        private static Entity? TryRetrieveRecord(IOrganizationService orgService, string entityName, Guid id)
        {
            try
            {
                var cols = string.Equals(entityName, SiteEntity, StringComparison.OrdinalIgnoreCase) ? SiteColumns : LocationColumns;
                return orgService.Retrieve(entityName, id, cols);
            }
            catch
            {
                return null;
            }
        }

        private static Entity? GetCachedOrRetrieve(
            IOrganizationService orgService,
            string entityName,
            Guid id,
            Dictionary<(string, Guid), Entity?> cache)
        {
            var key = (entityName.ToLowerInvariant(), id);
            if (cache.TryGetValue(key, out var cached))
                return cached;

            var fetched = TryRetrieveRecord(orgService, entityName, id);
            cache[key] = fetched;
            return fetched;
        }

        private static object FormatRecordWithHierarchy(
            IOrganizationService orgService,
            Entity record,
            Dictionary<(string, Guid), Entity?> cache)
        {
            var hierarchy = ResolveExistingHierarchy(orgService, record, cache);
            var isSite = string.Equals(record.LogicalName, SiteEntity, StringComparison.OrdinalIgnoreCase);
            var parentRef = record.GetAttributeValue<EntityReference>(isSite ? "parentsite" : "parentsiteorlocation");

            return new
            {
                id = record.Id.ToString("D"),
                entity = record.LogicalName,
                name = record.GetAttributeValue<string>("name"),
                description = record.GetAttributeValue<string>("description"),
                absoluteUrl = record.GetAttributeValue<string>("absoluteurl"),
                relativeUrl = record.GetAttributeValue<string>("relativeurl"),
                resolvedUrl = hierarchy.ResolvedUrl,
                parentId = parentRef?.Id.ToString("D"),
                parentType = parentRef?.LogicalName,
                parentName = parentRef?.Name,
                parentChain = hierarchy.ParentChain,
                isDefault = isSite ? record.GetAttributeValue<bool?>("isdefault") : null,
                serviceType = record.GetAttributeValue<OptionSetValue>("servicetype")?.Value,
                locationType = !isSite ? record.GetAttributeValue<OptionSetValue>("locationtype")?.Value : null,
                regarding = FormatRegarding(record)
            };
        }

        private static object FormatRecord(Entity record)
        {
            var isSite = string.Equals(record.LogicalName, SiteEntity, StringComparison.OrdinalIgnoreCase);
            var parentRef = record.GetAttributeValue<EntityReference>(isSite ? "parentsite" : "parentsiteorlocation");

            return new
            {
                id = record.Id.ToString("D"),
                entity = record.LogicalName,
                name = record.GetAttributeValue<string>("name"),
                description = record.GetAttributeValue<string>("description"),
                absoluteUrl = record.GetAttributeValue<string>("absoluteurl"),
                relativeUrl = record.GetAttributeValue<string>("relativeurl"),
                parentId = parentRef?.Id.ToString("D"),
                parentType = parentRef?.LogicalName,
                parentName = parentRef?.Name,
                isDefault = isSite ? record.GetAttributeValue<bool?>("isdefault") : null,
                serviceType = record.GetAttributeValue<OptionSetValue>("servicetype")?.Value,
                locationType = !isSite ? record.GetAttributeValue<OptionSetValue>("locationtype")?.Value : null,
                stateCode = record.GetAttributeValue<OptionSetValue>("statecode")?.Value,
                statusCode = record.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
                regarding = FormatRegarding(record)
            };
        }

        private static object? FormatRegarding(Entity record)
        {
            if (string.Equals(record.LogicalName, SiteEntity, StringComparison.OrdinalIgnoreCase))
                return null;
            var regarding = record.GetAttributeValue<EntityReference>("regardingobjectid");
            if (regarding == null || regarding.Id == Guid.Empty)
                return null;
            return new
            {
                entity = regarding.LogicalName,
                id = regarding.Id.ToString("D"),
                name = regarding.Name
            };
        }

        private static object FormatChildrenSummary(ChildrenInfo children) => new
        {
            totalCount = children.TotalCount,
            childSites = children.ChildSites.Select(c => new
            {
                id = c.Id.ToString("D"),
                name = c.GetAttributeValue<string>("name"),
                relativeUrl = c.GetAttributeValue<string>("relativeurl")
            }).ToArray(),
            childLocations = children.ChildLocations.Select(c => new
            {
                id = c.Id.ToString("D"),
                name = c.GetAttributeValue<string>("name"),
                relativeUrl = c.GetAttributeValue<string>("relativeurl")
            }).ToArray()
        };

        private static bool TryParseServiceType(string? raw, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim().ToLowerInvariant();
            if (int.TryParse(s, out var parsed) && parsed is >= 0 and <= 3)
            {
                value = parsed;
                return true;
            }
            switch (s)
            {
                case "sharepoint": value = 0; return true;
                case "onedrive": value = 1; return true;
                case "sharedwithme":
                case "shared_with_me": value = 2; return true;
                case "msteams":
                case "ms_teams":
                case "teams": value = 3; return true;
                default: return false;
            }
        }

        private static bool TryParseLocationType(string? raw, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            var s = raw.Trim().ToLowerInvariant();
            if (int.TryParse(s, out var parsed) && parsed is >= 0 and <= 1)
            {
                value = parsed;
                return true;
            }
            switch (s)
            {
                case "general": value = 0; return true;
                case "onenote":
                case "dedicated_for_onenote": value = 1; return true;
                default: return false;
            }
        }

        private static string FormatResourceLabel(bool isSite) =>
            isSite ? "SharePoint site" : "SharePoint document location";
    }
}
