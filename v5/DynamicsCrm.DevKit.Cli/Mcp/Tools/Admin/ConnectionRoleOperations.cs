#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    /// <summary>
    /// DEVKIT-RELATIONSHIPS-001 (L552.1): Dataverse Connection Role (<c>connectionrole</c>) management
    /// for <c>manage_admin(resource='connection_role')</c>: <c>list</c>, <c>detail</c>, <c>create</c>,
    /// <c>update</c>, <c>delete</c>, <c>associate_roles</c>, and <c>disassociate_roles</c>.
    /// Strictly separated from Power Platform <c>connectionreference</c> (<c>connection_ref</c>) and MCP <c>.env</c> connections.
    /// </summary>
    internal static class ConnectionRoleOperations
    {
        internal const string ConnectionRoleEntity = "connectionrole";
        internal const string ConnectionRoleObjectTypeCodeEntity = "connectionroleobjecttypecode";
        internal const string ConnectionRoleAssociationEntity = "connectionroleassociation";
        internal const string ConnectionRoleAssociationRelationship = "connectionroleassociation_association";
        internal const string ConnectionEntity = "connection";

        internal const int MaxNameLength = 100;
        internal const int MaxDescriptionLength = 1000;
        internal const int DefaultCategory = 1; // Business

        internal static readonly string[] AllowedPayloadKeys =
        [
            "role_id",
            "name",
            "category",
            "description",
            "object_types",
            "associated_role_id",
            "associated_role_ids",
            "include_inactive",
            "filter",
            "max_records"
        ];

        private static readonly ColumnSet RoleColumns = new(
            "connectionroleid",
            "name",
            "category",
            "description",
            "statecode",
            "statuscode",
            "ismanaged");

        private static readonly Dictionary<string, int> CategoryNameMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["business"] = 1,
            ["family"] = 2,
            ["social"] = 3,
            ["sales"] = 4,
            ["other"] = 5,
            ["stakeholder"] = 1000,
            ["sales_team"] = 1001,
            ["salesteam"] = 1001,
            ["service"] = 1002
        };

        private static readonly Dictionary<int, string> CategoryCodeLabels = new()
        {
            [1] = "Business",
            [2] = "Family",
            [3] = "Social",
            [4] = "Sales",
            [5] = "Other",
            [1000] = "Stakeholder",
            [1001] = "Sales Team",
            [1002] = "Service"
        };

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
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
                    "list" => HandleList(conn.OrgService, payload, cancellationToken),
                    "detail" => HandleDetail(conn.OrgService, target, payload, cancellationToken),
                    "create" => HandleCreate(conn, payload, cancellationToken),
                    "update" => HandleUpdate(conn, target, payload, cancellationToken),
                    "associate_roles" => HandleAssociateRoles(conn, target, payload, associate: true, cancellationToken),
                    "disassociate_roles" => HandleAssociateRoles(conn, target, payload, associate: false, cancellationToken),
                    "delete" => await HandleDeleteAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='connection_role').",
                        "Valid actions: 'list' (default), 'detail', 'create', 'update', 'delete', 'associate_roles', 'disassociate_roles'.")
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

        // ─────────────────────────────────────────────────────────────────────────
        // list
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult HandleList(
            IOrganizationService orgService,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var includeInactive = payload.GetBool("include_inactive", false);
            var filter = payload.GetNullableString("filter")?.Trim();

            int? categoryFilter = null;
            if (payload.HasKey("category"))
            {
                if (!TryParseCategory(payload, out var parsedCategory, out var catError))
                    return catError!;
                categoryFilter = parsedCategory;
            }

            var query = new QueryExpression(ConnectionRoleEntity)
            {
                ColumnSet = RoleColumns,
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            query.AddOrder("name", OrderType.Ascending);
            query.AddOrder("connectionroleid", OrderType.Ascending);

            if (!includeInactive)
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
            if (categoryFilter.HasValue)
                query.Criteria.AddCondition("category", ConditionOperator.Equal, categoryFilter.Value);

            var all = QueryAllPages(orgService, query, cancellationToken);

            IEnumerable<Entity> filtered = all;
            if (!string.IsNullOrEmpty(filter))
            {
                filtered = all.Where(e =>
                    ContainsIgnoreCase(e.GetAttributeValue<string>("name"), filter) ||
                    ContainsIgnoreCase(e.GetAttributeValue<string>("description"), filter) ||
                    ContainsIgnoreCase(e.Id.ToString("D"), filter));
            }

            var matched = filtered.ToList();
            var hasMore = matched.Count > maxRecords;
            var items = matched.Take(maxRecords).Select(FormatRole).ToArray();

            return McpToolResults.Success(
                $"Found {items.Length} connection role(s){(hasMore ? " (more available)" : "")}.",
                new
                {
                    action = "list",
                    resource = "connection_role",
                    total_count = items.Length,
                    total_matched = matched.Count,
                    has_more = hasMore,
                    include_inactive = includeInactive,
                    connection_roles = items
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // detail
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult HandleDetail(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolveRole(orgService, target, payload, out var role, out var error))
                return error!;

            var otcRows = GetObjectTypeCodeRows(orgService, role!.Id, cancellationToken);
            var objectTypes = otcRows
                .Select(e => e.GetAttributeValue<string>("associatedobjecttypecode")?.Trim().ToLowerInvariant())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var associatedRoleIds = GetAssociatedRoleIds(orgService, role.Id, cancellationToken);
            var associatedRoles = ResolveAssociatedRoleSummaries(orgService, associatedRoleIds);

            var name = role.GetAttributeValue<string>("name") ?? role.Id.ToString("D");
            return McpToolResults.Success(
                $"Read connection role '{name}' ({role.Id:D}) with {objectTypes.Length} allowed table(s) and {associatedRoles.Length} reciprocal role(s).",
                new
                {
                    action = "detail",
                    resource = "connection_role",
                    connection_role = FormatRole(role),
                    object_types = objectTypes,
                    applies_to_all_types = objectTypes.Length == 0,
                    associated_roles = associatedRoles
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // create
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult HandleCreate(
            ConnectionBundle conn,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var rawName = payload.GetNullableString("name")?.Trim();
            if (string.IsNullOrWhiteSpace(rawName))
                return McpToolResults.Error("payload.name is required to create a connection role.");
            if (rawName.Length > MaxNameLength)
                return McpToolResults.Error($"payload.name cannot exceed {MaxNameLength} characters.");

            var category = DefaultCategory;
            if (payload.HasKey("category"))
            {
                if (!TryParseCategory(payload, out var parsedCategory, out var catError))
                    return catError!;
                category = parsedCategory;
            }

            var description = payload.GetNullableString("description")?.Trim();
            if (description != null && description.Length > MaxDescriptionLength)
                return McpToolResults.Error($"payload.description cannot exceed {MaxDescriptionLength} characters.");

            if (!TryParseObjectTypes(payload, out var objectTypes, out var otcError))
                return otcError!;

            // Prevent duplicate connection role name
            var duplicate = FindRoleByName(conn.OrgService, rawName);
            if (duplicate != null)
            {
                return McpToolResults.Error(
                    $"A connection role named '{rawName}' already exists ({duplicate.Id:D}).",
                    "Use a unique name or update the existing connection role.",
                    new
                    {
                        action = "create",
                        resource = "connection_role",
                        status = "duplicate_role",
                        executed = false,
                        existing_role_id = duplicate.Id.ToString("D")
                    });
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE connection role '{rawName}' (category={FormatCategoryLabel(category)}, object_types={(objectTypes.Length == 0 ? "all" : string.Join(", ", objectTypes))}).",
                    new
                    {
                        action = "create",
                        resource = "connection_role",
                        status = "not_executed",
                        executed = false,
                        name = rawName,
                        category,
                        category_label = FormatCategoryLabel(category),
                        description,
                        object_types = objectTypes,
                        applies_to_all_types = objectTypes.Length == 0
                    });
            }

            conn.Context.AssertMutationAllowed("manage_admin(connection_role, create)");
            cancellationToken.ThrowIfCancellationRequested();

            var entity = new Entity(ConnectionRoleEntity)
            {
                ["name"] = rawName,
                ["category"] = new OptionSetValue(category)
            };
            if (description != null)
                entity["description"] = description;

            var newId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);

            foreach (var logicalName in objectTypes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var otc = new Entity(ConnectionRoleObjectTypeCodeEntity)
                {
                    ["connectionroleid"] = new EntityReference(ConnectionRoleEntity, newId),
                    ["associatedobjecttypecode"] = logicalName
                };
                DataverseMutationExecutor.Create(conn.Context, conn.OrgService, otc);
            }

            return McpToolResults.Success(
                $"Created connection role '{rawName}' ({newId:D}) with {(objectTypes.Length == 0 ? "all record types" : $"{objectTypes.Length} allowed table(s)")}.",
                new
                {
                    action = "create",
                    resource = "connection_role",
                    status = "created",
                    executed = true,
                    connectionrole_id = newId.ToString("D"),
                    name = rawName,
                    category,
                    category_label = FormatCategoryLabel(category),
                    description,
                    object_types = objectTypes,
                    applies_to_all_types = objectTypes.Length == 0
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // update
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult HandleUpdate(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolveRole(conn.OrgService, target, payload, out var existing, out var resolveError))
                return resolveError!;

            var currentName = existing!.GetAttributeValue<string>("name") ?? existing.Id.ToString("D");
            var updateEntity = new Entity(ConnectionRoleEntity, existing.Id);
            var changedFields = new List<string>();

            var finalName = currentName;
            if (payload.HasKey("name"))
            {
                var newName = payload.GetNullableString("name")?.Trim();
                if (string.IsNullOrWhiteSpace(newName))
                    return McpToolResults.Error("payload.name cannot be empty.");
                if (newName.Length > MaxNameLength)
                    return McpToolResults.Error($"payload.name cannot exceed {MaxNameLength} characters.");

                if (!string.Equals(newName, currentName, StringComparison.Ordinal))
                {
                    var dup = FindRoleByName(conn.OrgService, newName);
                    if (dup != null && dup.Id != existing.Id)
                    {
                        return McpToolResults.Error(
                            $"Another connection role named '{newName}' already exists ({dup.Id:D}).",
                            "Choose a distinct name.");
                    }
                    updateEntity["name"] = newName;
                    changedFields.Add("name");
                    finalName = newName;
                }
            }

            if (payload.HasKey("category"))
            {
                if (!TryParseCategory(payload, out var newCategory, out var catError))
                    return catError!;
                var existingCat = existing.GetAttributeValue<OptionSetValue>("category")?.Value;
                if (existingCat != newCategory)
                {
                    updateEntity["category"] = new OptionSetValue(newCategory);
                    changedFields.Add("category");
                }
            }

            if (payload.HasKey("description"))
            {
                var newDesc = payload.GetNullableString("description")?.Trim();
                if (newDesc != null && newDesc.Length > MaxDescriptionLength)
                    return McpToolResults.Error($"payload.description cannot exceed {MaxDescriptionLength} characters.");
                var existingDesc = existing.GetAttributeValue<string>("description");
                if (!string.Equals(newDesc, existingDesc, StringComparison.Ordinal))
                {
                    updateEntity["description"] = newDesc;
                    changedFields.Add("description");
                }
            }

            string[]? desiredObjectTypes = null;
            var toAdd = new List<string>();
            var toRemove = new List<Entity>();
            if (payload.HasKey("object_types"))
            {
                if (!TryParseObjectTypes(payload, out var parsedTypes, out var otcError))
                    return otcError!;
                desiredObjectTypes = parsedTypes;

                var existingRows = GetObjectTypeCodeRows(conn.OrgService, existing.Id, cancellationToken);
                var existingByType = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in existingRows)
                {
                    var logical = row.GetAttributeValue<string>("associatedobjecttypecode")?.Trim().ToLowerInvariant();
                    if (!string.IsNullOrWhiteSpace(logical))
                        existingByType[logical] = row;
                }

                var desiredSet = new HashSet<string>(desiredObjectTypes, StringComparer.OrdinalIgnoreCase);
                foreach (var desired in desiredObjectTypes)
                {
                    if (!existingByType.ContainsKey(desired))
                        toAdd.Add(desired);
                }
                foreach (var kvp in existingByType)
                {
                    if (!desiredSet.Contains(kvp.Key))
                        toRemove.Add(kvp.Value);
                }

                if (toAdd.Count > 0 || toRemove.Count > 0)
                    changedFields.Add("object_types");
            }

            if (changedFields.Count == 0)
            {
                return McpToolResults.Success(
                    $"Connection role '{currentName}' ({existing.Id:D}) already matches the requested values (no changes).",
                    new
                    {
                        action = "update",
                        resource = "connection_role",
                        status = "no_changes",
                        executed = false,
                        connectionrole_id = existing.Id.ToString("D"),
                        name = currentName
                    });
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE connection role '{currentName}' ({existing.Id:D}): {string.Join(", ", changedFields)}.",
                    new
                    {
                        action = "update",
                        resource = "connection_role",
                        status = "not_executed",
                        executed = false,
                        connectionrole_id = existing.Id.ToString("D"),
                        name = finalName,
                        changed_fields = changedFields,
                        object_types_to_add = toAdd,
                        object_types_to_remove = toRemove
                            .Select(r => r.GetAttributeValue<string>("associatedobjecttypecode"))
                            .Where(s => !string.IsNullOrWhiteSpace(s))
                            .ToArray()
                    });
            }

            conn.Context.AssertMutationAllowed("manage_admin(connection_role, update)");
            cancellationToken.ThrowIfCancellationRequested();

            if (updateEntity.Attributes.Count > 0)
                DataverseMutationExecutor.Update(conn.Context, conn.OrgService, updateEntity);

            foreach (var addType in toAdd)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Create(conn.Context, conn.OrgService, new Entity(ConnectionRoleObjectTypeCodeEntity)
                {
                    ["connectionroleid"] = new EntityReference(ConnectionRoleEntity, existing.Id),
                    ["associatedobjecttypecode"] = addType
                });
            }

            foreach (var remRow in toRemove)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remType = remRow.GetAttributeValue<string>("associatedobjecttypecode")?.Trim();
                var isAllTypesSentinel = string.Equals(remType, "none", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(remType, "0", StringComparison.Ordinal);
                try
                {
                    DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, ConnectionRoleObjectTypeCodeEntity, remRow.Id);
                }
                catch (System.ServiceModel.FaultException<OrganizationServiceFault> ex)
                    when (isAllTypesSentinel && toAdd.Count > 0 && ex.Detail?.ErrorCode == unchecked((int)0x80040217))
                {
                    // Dataverse automatically deletes the "none" (All Record Types) sentinel row when a specific object type is added.
                }
            }

            return McpToolResults.Success(
                $"Updated connection role '{finalName}' ({existing.Id:D}): {string.Join(", ", changedFields)}.",
                new
                {
                    action = "update",
                    resource = "connection_role",
                    status = "updated",
                    executed = true,
                    connectionrole_id = existing.Id.ToString("D"),
                    name = finalName,
                    changed_fields = changedFields,
                    object_types = desiredObjectTypes
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // associate_roles / disassociate_roles
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult HandleAssociateRoles(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            bool associate,
            CancellationToken cancellationToken)
        {
            var actionName = associate ? "associate_roles" : "disassociate_roles";
            if (!TryResolveRole(conn.OrgService, target, payload, out var primaryRole, out var resolveError))
                return resolveError!;

            var rawRelated = new List<string>();
            var singleRelated = payload.GetNullableString("associated_role_id")?.Trim();
            if (!string.IsNullOrWhiteSpace(singleRelated))
                rawRelated.Add(singleRelated);

            var multiRelated = payload.GetStringArray("associated_role_ids");
            if (multiRelated != null)
            {
                foreach (var item in multiRelated)
                {
                    var trimmed = item?.Trim();
                    if (!string.IsNullOrWhiteSpace(trimmed))
                        rawRelated.Add(trimmed);
                }
            }

            if (rawRelated.Count == 0)
                return McpToolResults.Error($"Provide payload.associated_role_id or payload.associated_role_ids for {actionName}.");

            var resolvedTargets = new List<Entity>();
            var seenIds = new HashSet<Guid>();
            foreach (var raw in rawRelated)
            {
                var found = ResolveRoleByIdentifier(conn.OrgService, raw);
                if (found == null)
                    return McpToolResults.Error($"Associated connection role '{raw}' was not found.");
                if (seenIds.Add(found.Id))
                    resolvedTargets.Add(found);
            }

            var existingAssociatedIds = GetAssociatedRoleIds(conn.OrgService, primaryRole!.Id, cancellationToken);
            var primaryName = primaryRole.GetAttributeValue<string>("name") ?? primaryRole.Id.ToString("D");

            if (associate)
            {
                var alreadyAssociated = resolvedTargets.Where(r => existingAssociatedIds.Contains(r.Id)).ToList();
                if (alreadyAssociated.Count > 0)
                {
                    var dupNames = string.Join(", ", alreadyAssociated.Select(r => $"'{r.GetAttributeValue<string>("name") ?? r.Id.ToString("D")}' ({r.Id:D})"));
                    return McpToolResults.Error(
                        $"Connection role '{primaryName}' ({primaryRole.Id:D}) is already associated with {dupNames}.",
                        "Duplicate reciprocal role association was blocked (0 writes).",
                        new
                        {
                            action = actionName,
                            resource = "connection_role",
                            status = "duplicate_association",
                            executed = false,
                            role_id = primaryRole.Id.ToString("D"),
                            duplicate_role_ids = alreadyAssociated.Select(r => r.Id.ToString("D")).ToArray()
                        });
                }
            }
            else
            {
                var notAssociated = resolvedTargets.Where(r => !existingAssociatedIds.Contains(r.Id)).ToList();
                if (notAssociated.Count > 0)
                {
                    var missingNames = string.Join(", ", notAssociated.Select(r => $"'{r.GetAttributeValue<string>("name") ?? r.Id.ToString("D")}' ({r.Id:D})"));
                    return McpToolResults.Error(
                        $"Connection role '{primaryName}' ({primaryRole.Id:D}) is not currently associated with {missingNames}.",
                        "Verify reciprocal roles via detail before disassociating.",
                        new
                        {
                            action = actionName,
                            resource = "connection_role",
                            status = "not_associated",
                            executed = false,
                            role_id = primaryRole.Id.ToString("D"),
                            missing_role_ids = notAssociated.Select(r => r.Id.ToString("D")).ToArray()
                        });
                }
            }

            var targetSummaries = resolvedTargets.Select(r => new
            {
                connectionrole_id = r.Id.ToString("D"),
                name = r.GetAttributeValue<string>("name") ?? r.Id.ToString("D")
            }).ToArray();

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                var verb = associate ? "ASSOCIATE" : "DISASSOCIATE";
                return McpToolResults.DryRun(
                    $"Would {verb} connection role '{primaryName}' ({primaryRole.Id:D}) with {resolvedTargets.Count} reciprocal role(s).",
                    new
                    {
                        action = actionName,
                        resource = "connection_role",
                        status = "not_executed",
                        executed = false,
                        role_id = primaryRole.Id.ToString("D"),
                        role_name = primaryName,
                        associated_roles = targetSummaries
                    });
            }

            conn.Context.AssertMutationAllowed($"manage_admin(connection_role, {actionName})");
            cancellationToken.ThrowIfCancellationRequested();

            var relatedRefs = new EntityReferenceCollection(
                resolvedTargets.Select(r => new EntityReference(ConnectionRoleEntity, r.Id)).ToList());

            OrganizationRequest request = associate
                ? new AssociateRequest
                {
                    Target = new EntityReference(ConnectionRoleEntity, primaryRole.Id),
                    Relationship = new Relationship(ConnectionRoleAssociationRelationship),
                    RelatedEntities = relatedRefs
                }
                : new DisassociateRequest
                {
                    Target = new EntityReference(ConnectionRoleEntity, primaryRole.Id),
                    Relationship = new Relationship(ConnectionRoleAssociationRelationship),
                    RelatedEntities = relatedRefs
                };

            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, request);

            return McpToolResults.Success(
                $"{(associate ? "Associated" : "Disassociated")} connection role '{primaryName}' ({primaryRole.Id:D}) with {resolvedTargets.Count} reciprocal role(s).",
                new
                {
                    action = actionName,
                    resource = "connection_role",
                    status = associate ? "associated" : "disassociated",
                    executed = true,
                    role_id = primaryRole.Id.ToString("D"),
                    role_name = primaryName,
                    associated_roles = targetSummaries
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // delete (in-use check + dry-run + interactive confirmation)
        // ─────────────────────────────────────────────────────────────────────────
        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveRole(conn.OrgService, target, payload, out var existing, out var resolveError))
                return resolveError!;

            var name = existing!.GetAttributeValue<string>("name") ?? existing.Id.ToString("D");

            // Check if any connection still references this role on either side (record1roleid or record2roleid)
            var referencing = FindReferencingConnections(conn.OrgService, existing.Id);
            if (referencing.Count > 0)
            {
                return McpToolResults.Error(
                    $"Cannot delete connection role '{name}' ({existing.Id:D}) because it is still referenced by {referencing.Count} connection record(s).",
                    "Delete or update all connections using this role before deleting the connection role.",
                    new
                    {
                        action = "delete",
                        resource = "connection_role",
                        status = "blocked_in_use",
                        errorKind = "role_in_use",
                        executed = false,
                        connectionrole_id = existing.Id.ToString("D"),
                        name,
                        referencing_connection_count = referencing.Count,
                        sample_connection_ids = referencing.Take(5).Select(c => c.Id.ToString("D")).ToArray()
                    });
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE connection role '{name}' ({existing.Id:D}).",
                    new
                    {
                        action = "delete",
                        resource = "connection_role",
                        status = "not_executed",
                        executed = false,
                        connectionrole_id = existing.Id.ToString("D"),
                        name
                    });
            }

            conn.Context.AssertMutationAllowed("manage_admin(connection_role, delete)");

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Delete connection role \"{name}\" ({existing.Id:D}) in {conn.EnvFolderName}?\n" +
                $"• This permanently removes the Dataverse connectionrole definition.",
                "confirmDeleteConnectionRole",
                "Yes, delete connection role",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Delete connection_role {name}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting connection role '{name}' ({existing.Id:D})",
                    new
                    {
                        action = "delete",
                        resource = "connection_role",
                        connectionrole_id = existing.Id.ToString("D"),
                        name
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, ConnectionRoleEntity, existing.Id);

            return McpToolResults.Success(
                $"Deleted connection role '{name}' ({existing.Id:D}).",
                new
                {
                    action = "delete",
                    resource = "connection_role",
                    status = "deleted",
                    executed = true,
                    connectionrole_id = existing.Id.ToString("D"),
                    name
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────────
        private static bool TryResolveRole(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            out Entity? role,
            out CallToolResult? error)
        {
            var identifier = !string.IsNullOrWhiteSpace(target)
                ? target.Trim()
                : payload.GetNullableString("role_id")?.Trim();

            if (string.IsNullOrWhiteSpace(identifier))
            {
                role = null;
                error = McpToolResults.Error("target (or payload.role_id) is required: provide a connection role GUID or name.");
                return false;
            }

            role = ResolveRoleByIdentifier(orgService, identifier);
            if (role == null)
            {
                error = McpToolResults.Error($"Connection role '{identifier}' was not found.");
                return false;
            }

            error = null;
            return true;
        }

        internal static Entity? ResolveRoleByIdentifier(IOrganizationService orgService, string identifier)
        {
            if (Guid.TryParse(identifier, out var guid) && guid != Guid.Empty)
            {
                try
                {
                    return orgService.Retrieve(ConnectionRoleEntity, guid, RoleColumns);
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return null;
                }
            }

            return FindRoleByName(orgService, identifier);
        }

        private static Entity? FindRoleByName(IOrganizationService orgService, string name)
        {
            var query = new QueryExpression(ConnectionRoleEntity)
            {
                ColumnSet = RoleColumns,
                TopCount = 2
            };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, name);
            var results = orgService.RetrieveMultiple(query);
            return results?.Entities?.FirstOrDefault(e =>
                string.Equals(e.GetAttributeValue<string>("name")?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        internal static List<Entity> GetObjectTypeCodeRows(
            IOrganizationService orgService,
            Guid roleId,
            CancellationToken cancellationToken)
        {
            var query = new QueryExpression(ConnectionRoleObjectTypeCodeEntity)
            {
                ColumnSet = new ColumnSet("connectionroleobjecttypecodeid", "connectionroleid", "associatedobjecttypecode"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            query.Criteria.AddCondition("connectionroleid", ConditionOperator.Equal, roleId);
            return QueryAllPages(orgService, query, cancellationToken);
        }

        internal static HashSet<Guid> GetAssociatedRoleIds(
            IOrganizationService orgService,
            Guid roleId,
            CancellationToken cancellationToken)
        {
            var query = new QueryExpression(ConnectionRoleAssociationEntity)
            {
                ColumnSet = new ColumnSet("connectionroleid", "associatedconnectionroleid"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            var orFilter = new FilterExpression(LogicalOperator.Or);
            orFilter.AddCondition("connectionroleid", ConditionOperator.Equal, roleId);
            orFilter.AddCondition("associatedconnectionroleid", ConditionOperator.Equal, roleId);
            query.Criteria.AddFilter(orFilter);

            var rows = QueryAllPages(orgService, query, cancellationToken);
            var result = new HashSet<Guid>();
            foreach (var row in rows)
            {
                var left = ExtractGuid(row, "connectionroleid");
                var right = ExtractGuid(row, "associatedconnectionroleid");
                if (left == roleId && right.HasValue)
                    result.Add(right.Value);
                else if (right == roleId && left.HasValue)
                    result.Add(left.Value);
            }
            return result;
        }

        private static object[] ResolveAssociatedRoleSummaries(IOrganizationService orgService, HashSet<Guid> roleIds)
        {
            var summaries = new List<object>();
            foreach (var id in roleIds.OrderBy(g => g))
            {
                string? name = null;
                try
                {
                    var entity = orgService.Retrieve(ConnectionRoleEntity, id, new ColumnSet("name"));
                    name = entity?.GetAttributeValue<string>("name");
                }
                catch
                {
                    // Fallback to GUID only if retrieve fails
                }

                summaries.Add(new
                {
                    connectionrole_id = id.ToString("D"),
                    name = name ?? id.ToString("D")
                });
            }
            return summaries.ToArray();
        }

        private static List<Entity> FindReferencingConnections(IOrganizationService orgService, Guid roleId)
        {
            var query = new QueryExpression(ConnectionEntity)
            {
                ColumnSet = new ColumnSet("connectionid", "record1roleid", "record2roleid"),
                TopCount = 50
            };
            var orFilter = new FilterExpression(LogicalOperator.Or);
            orFilter.AddCondition("record1roleid", ConditionOperator.Equal, roleId);
            orFilter.AddCondition("record2roleid", ConditionOperator.Equal, roleId);
            query.Criteria.AddFilter(orFilter);

            var result = orgService.RetrieveMultiple(query);
            return result?.Entities?.ToList() ?? [];
        }

        private static List<Entity> QueryAllPages(
            IOrganizationService orgService,
            QueryExpression query,
            CancellationToken cancellationToken)
        {
            var all = new List<Entity>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                    all.AddRange(page.Entities);
                if (page?.MoreRecords != true || page.Entities == null || page.Entities.Count == 0)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return all;
        }

        private static bool TryParseCategory(McpPayload payload, out int category, out CallToolResult? error)
        {
            category = DefaultCategory;
            error = null;
            var elem = payload.GetJsonElement("category");
            if (elem == null)
                return true;

            if (elem.Value.ValueKind == JsonValueKind.Number && elem.Value.TryGetInt32(out var num) && num > 0)
            {
                category = num;
                return true;
            }

            if (elem.Value.ValueKind == JsonValueKind.String)
            {
                var raw = elem.Value.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                    {
                        category = parsed;
                        return true;
                    }
                    if (CategoryNameMap.TryGetValue(raw.Replace(" ", "_"), out var mapped))
                    {
                        category = mapped;
                        return true;
                    }
                }
            }

            error = McpToolResults.Error(
                "payload.category must be a positive integer or a known category name (business, family, social, sales, other, stakeholder, sales_team, service).");
            return false;
        }

        private static bool TryParseObjectTypes(McpPayload payload, out string[] objectTypes, out CallToolResult? error)
        {
            objectTypes = [];
            error = null;
            if (!payload.HasKey("object_types"))
                return true;

            var raw = payload.GetStringArray("object_types");
            if (raw == null || raw.Length == 0)
                return true;

            var cleaned = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in raw)
            {
                var normalized = item?.Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(normalized))
                {
                    error = McpToolResults.Error("payload.object_types cannot contain empty entries.");
                    return false;
                }
                if (normalized is "all" or "*")
                {
                    objectTypes = [];
                    return true;
                }
                if (seen.Add(normalized))
                    cleaned.Add(normalized);
            }

            objectTypes = cleaned.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
            return true;
        }

        private static Guid? ExtractGuid(Entity entity, string attributeName)
        {
            if (!entity.Attributes.TryGetValue(attributeName, out var raw) || raw == null)
                return null;
            return raw switch
            {
                Guid g => g,
                EntityReference er => er.Id,
                string s when Guid.TryParse(s, out var parsed) => parsed,
                _ => null
            };
        }

        private static string FormatCategoryLabel(int? category) =>
            category.HasValue && CategoryCodeLabels.TryGetValue(category.Value, out var label)
                ? label
                : category?.ToString(CultureInfo.InvariantCulture) ?? "Unknown";

        private static object FormatRole(Entity role)
        {
            var category = role.GetAttributeValue<OptionSetValue>("category")?.Value;
            var state = role.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0;
            return new
            {
                connectionrole_id = role.Id.ToString("D"),
                name = role.GetAttributeValue<string>("name") ?? "",
                category,
                category_label = FormatCategoryLabel(category),
                description = role.GetAttributeValue<string>("description"),
                state = state == 0 ? "Active" : "Inactive",
                is_managed = role.GetAttributeValue<bool?>("ismanaged")
            };
        }

        private static bool ContainsIgnoreCase(string? source, string term) =>
            !string.IsNullOrEmpty(source) && source.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}
