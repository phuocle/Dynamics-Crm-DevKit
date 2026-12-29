#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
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

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    /// <summary>
    /// DEVKIT-RELATIONSHIPS-001 (L552.1): Dataverse Connection (<c>connection</c>) management
    /// for <c>manage_data(resource='connection')</c>: <c>list</c>, <c>detail</c>, <c>create</c>,
    /// <c>update</c>, and <c>delete</c>.
    /// Validates <c>IsConnectionsEnabled</c> table metadata, role object-type compatibility,
    /// reciprocal role associations, effective date order, forward/reverse duplicate prevention,
    /// and bidirectional deduplicated listing.
    /// Strictly separated from Power Platform <c>connectionreference</c> (<c>connection_ref</c>) and MCP <c>.env</c> connections.
    /// </summary>
    internal static class ConnectionOperations
    {
        internal const string ConnectionEntity = "connection";
        internal const int MaxDescriptionLength = 1000;

        internal static readonly string[] AllowedPayloadKeys =
        [
            "connection_id",
            "record1_entity",
            "record1_id",
            "record1_role_id",
            "record1_role_name",
            "record2_entity",
            "record2_id",
            "record2_role_id",
            "record2_role_name",
            "effective_start",
            "effective_end",
            "description",
            "include_inactive",
            "max_records"
        ];

        private static readonly ColumnSet ConnectionColumns = new(
            "connectionid",
            "name",
            "record1id",
            "record2id",
            "record1roleid",
            "record2roleid",
            "relatedconnectionid",
            "effectivestart",
            "effectiveend",
            "description",
            "statecode",
            "statuscode");

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? entityName,
            string? recordId,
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
                    "list" => HandleList(conn.OrgService, entityName, recordId, payload, cancellationToken),
                    "detail" => HandleDetail(conn.OrgService, recordId, payload),
                    "create" => HandleCreate(conn, entityName, recordId, payload, cancellationToken),
                    "update" => HandleUpdate(conn, recordId, payload, cancellationToken),
                    "delete" => await HandleDeleteAsync(conn, recordId, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_data(resource='connection').",
                        "Valid actions: 'list' (default), 'detail', 'create', 'update', 'delete'.")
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
        // list (bidirectional query + reciprocal mirror deduplication)
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult HandleList(
            IOrganizationService orgService,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var includeInactive = payload.GetBool("include_inactive", false);

            var rawRecordId = !string.IsNullOrWhiteSpace(recordId)
                ? recordId.Trim()
                : payload.GetNullableString("record1_id")?.Trim();

            Guid? filterRecordId = null;
            if (!string.IsNullOrWhiteSpace(rawRecordId))
            {
                if (!Guid.TryParse(rawRecordId, out var parsed) || parsed == Guid.Empty)
                    return McpToolResults.Error("record_id (or payload.record1_id) must be a valid non-empty GUID.");
                filterRecordId = parsed;
            }

            var filterEntity = !string.IsNullOrWhiteSpace(entityName)
                ? entityName.Trim().ToLowerInvariant()
                : payload.GetNullableString("record1_entity")?.Trim().ToLowerInvariant();

            var query = new QueryExpression(ConnectionEntity)
            {
                ColumnSet = ConnectionColumns,
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            query.AddOrder("connectionid", OrderType.Ascending);

            if (!includeInactive)
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

            if (filterRecordId.HasValue)
            {
                var orFilter = new FilterExpression(LogicalOperator.Or);
                orFilter.AddCondition("record1id", ConditionOperator.Equal, filterRecordId.Value);
                orFilter.AddCondition("record2id", ConditionOperator.Equal, filterRecordId.Value);
                query.Criteria.AddFilter(orFilter);
            }

            var rawRows = QueryAllPages(orgService, query, cancellationToken);

            // Optional entity filter: keep rows where either end matches filterEntity
            IEnumerable<Entity> candidates = rawRows;
            if (!string.IsNullOrWhiteSpace(filterEntity))
            {
                candidates = candidates.Where(e =>
                {
                    var r1 = e.GetAttributeValue<EntityReference>("record1id");
                    var r2 = e.GetAttributeValue<EntityReference>("record2id");
                    if (filterRecordId.HasValue)
                    {
                        var matchesR1 = r1?.Id == filterRecordId.Value &&
                            string.Equals(r1.LogicalName, filterEntity, StringComparison.OrdinalIgnoreCase);
                        var matchesR2 = r2?.Id == filterRecordId.Value &&
                            string.Equals(r2.LogicalName, filterEntity, StringComparison.OrdinalIgnoreCase);
                        return matchesR1 || matchesR2;
                    }
                    return string.Equals(r1?.LogicalName, filterEntity, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(r2?.LogicalName, filterEntity, StringComparison.OrdinalIgnoreCase);
                });
            }

            // Prefer rows oriented with record1id == filterRecordId first, then deterministic by connectionid
            var ordered = candidates
                .OrderByDescending(e => filterRecordId.HasValue && e.GetAttributeValue<EntityReference>("record1id")?.Id == filterRecordId.Value)
                .ThenBy(e => e.Id)
                .ToList();

            // Deduplicate reciprocal mirror rows (via relatedconnectionid AND normalized undirected pair key)
            var seenIds = new HashSet<Guid>();
            var seenPairKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deduplicated = new List<Entity>();

            foreach (var row in ordered)
            {
                var relatedId = row.GetAttributeValue<EntityReference>("relatedconnectionid")?.Id;
                if (seenIds.Contains(row.Id))
                    continue;
                if (relatedId.HasValue && relatedId.Value != Guid.Empty && seenIds.Contains(relatedId.Value))
                    continue;

                var pairKey = BuildNormalizedPairKey(row);
                if (!seenPairKeys.Add(pairKey))
                    continue;

                seenIds.Add(row.Id);
                if (relatedId.HasValue && relatedId.Value != Guid.Empty)
                    seenIds.Add(relatedId.Value);

                deduplicated.Add(row);
            }

            var hasMore = deduplicated.Count > maxRecords;
            var items = deduplicated.Take(maxRecords).Select(FormatConnection).ToArray();
            var duplicatesRemoved = ordered.Count - deduplicated.Count;

            return McpToolResults.Success(
                $"Found {items.Length} unique connection(s) (raw={ordered.Count}, reciprocal duplicates removed={duplicatesRemoved}){(hasMore ? " (more available)" : "")}.",
                new
                {
                    action = "list",
                    resource = "connection",
                    filter_record_id = filterRecordId?.ToString("D"),
                    filter_entity = filterEntity,
                    total_count = items.Length,
                    total_unique = deduplicated.Count,
                    raw_count = ordered.Count,
                    duplicates_removed = duplicatesRemoved,
                    has_more = hasMore,
                    connections = items
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // detail
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult HandleDetail(
            IOrganizationService orgService,
            string? recordId,
            McpPayload payload)
        {
            if (!TryResolveConnection(orgService, recordId, payload, out var existing, out var error))
                return error!;

            return McpToolResults.Success(
                $"Read connection '{existing!.Id:D}'.",
                new
                {
                    action = "detail",
                    resource = "connection",
                    connection = FormatConnection(existing)
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // create
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult HandleCreate(
            ConnectionBundle conn,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var r1Entity = (payload.GetNullableString("record1_entity") ?? entityName)?.Trim().ToLowerInvariant();
            var r2Entity = payload.GetNullableString("record2_entity")?.Trim().ToLowerInvariant();
            var rawR1Id = (payload.GetNullableString("record1_id") ?? recordId)?.Trim();
            var rawR2Id = payload.GetNullableString("record2_id")?.Trim();

            if (string.IsNullOrWhiteSpace(r1Entity))
                return McpToolResults.Error("payload.record1_entity (or entity_name) is required.");
            if (string.IsNullOrWhiteSpace(r2Entity))
                return McpToolResults.Error("payload.record2_entity is required.");
            if (!Guid.TryParse(rawR1Id, out var r1Id) || r1Id == Guid.Empty)
                return McpToolResults.Error("payload.record1_id (or record_id) must be a valid non-empty GUID.");
            if (!Guid.TryParse(rawR2Id, out var r2Id) || r2Id == Guid.Empty)
                return McpToolResults.Error("payload.record2_id must be a valid non-empty GUID.");

            // Self-connection guard
            if (r1Id == r2Id && string.Equals(r1Entity, r2Entity, StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error(
                    $"Cannot create a connection from '{r1Entity}' ({r1Id:D}) to itself.",
                    "Provide two distinct records for record1 and record2.",
                    new
                    {
                        action = "create",
                        resource = "connection",
                        status = "invalid_input",
                        errorKind = "same_record",
                        executed = false
                    });
            }

            // Effective dates validation
            if (!TryParseOptionalDate(payload, "effective_start", out var effectiveStart, out var startErr))
                return startErr!;
            if (!TryParseOptionalDate(payload, "effective_end", out var effectiveEnd, out var endErr))
                return endErr!;

            if (effectiveStart.HasValue && effectiveEnd.HasValue && effectiveStart.Value > effectiveEnd.Value)
            {
                return McpToolResults.Error(
                    $"effective_start ({effectiveStart.Value:O}) cannot be later than effective_end ({effectiveEnd.Value:O}).",
                    "Ensure effective_start <= effective_end.",
                    new
                    {
                        action = "create",
                        resource = "connection",
                        status = "invalid_date_range",
                        errorKind = "invalid_date_range",
                        executed = false
                    });
            }

            var description = payload.GetNullableString("description")?.Trim();
            if (description != null && description.Length > MaxDescriptionLength)
                return McpToolResults.Error($"payload.description cannot exceed {MaxDescriptionLength} characters.");

            // Validate IsConnectionsEnabled on both target tables
            if (ValidateConnectionsEnabled(conn.OrgService, r1Entity) is { } r1MetaError)
                return r1MetaError;
            if (!string.Equals(r1Entity, r2Entity, StringComparison.OrdinalIgnoreCase) &&
                ValidateConnectionsEnabled(conn.OrgService, r2Entity) is { } r2MetaError)
                return r2MetaError;

            // Resolve and validate roles
            if (!TryResolveOptionalRole(conn.OrgService, payload, "record1_role_id", "record1_role_name", out var role1, out var role1Error))
                return role1Error!;
            if (!TryResolveOptionalRole(conn.OrgService, payload, "record2_role_id", "record2_role_name", out var role2, out var role2Error))
                return role2Error!;

            if (role1 != null && ValidateRoleForEntity(conn.OrgService, role1, r1Entity, "record1", cancellationToken) is { } r1RoleErr)
                return r1RoleErr;
            if (role2 != null && ValidateRoleForEntity(conn.OrgService, role2, r2Entity, "record2", cancellationToken) is { } r2RoleErr)
                return r2RoleErr;

            if (role1 != null && role2 != null &&
                ValidateReciprocalRolePair(conn.OrgService, role1, role2, cancellationToken) is { } pairErr)
                return pairErr;

            // Detect duplicate existing connection in EITHER forward OR reverse direction
            var duplicateCheck = FindDuplicateConnection(
                conn.OrgService,
                r1Entity, r1Id, role1?.Id,
                r2Entity, r2Id, role2?.Id,
                cancellationToken);

            if (duplicateCheck.Duplicate != null)
            {
                var direction = duplicateCheck.IsReverse ? "reverse" : "forward";
                return McpToolResults.Error(
                    $"A matching {direction} connection already exists ({duplicateCheck.Duplicate.Id:D}) between '{r1Entity}' ({r1Id:D}) and '{r2Entity}' ({r2Id:D}).",
                    "Duplicate connections (including reversed reciprocal pairs) are blocked to prevent redundant relationships.",
                    new
                    {
                        action = "create",
                        resource = "connection",
                        status = "duplicate_connection",
                        errorKind = duplicateCheck.IsReverse ? "duplicate_reverse_connection" : "duplicate_connection",
                        direction,
                        executed = false,
                        existing_connection_id = duplicateCheck.Duplicate.Id.ToString("D")
                    });
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE connection between '{r1Entity}' ({r1Id:D}) and '{r2Entity}' ({r2Id:D}).",
                    new
                    {
                        action = "create",
                        resource = "connection",
                        status = "not_executed",
                        executed = false,
                        record1 = new { entity = r1Entity, id = r1Id.ToString("D") },
                        record2 = new { entity = r2Entity, id = r2Id.ToString("D") },
                        record1_role = FormatRoleRef(role1),
                        record2_role = FormatRoleRef(role2),
                        effective_start = effectiveStart?.ToString("O"),
                        effective_end = effectiveEnd?.ToString("O"),
                        description
                    });
            }

            conn.Context.AssertMutationAllowed("manage_data(connection, create)");
            cancellationToken.ThrowIfCancellationRequested();

            var entity = new Entity(ConnectionEntity)
            {
                ["record1id"] = new EntityReference(r1Entity, r1Id),
                ["record2id"] = new EntityReference(r2Entity, r2Id)
            };
            if (role1 != null)
                entity["record1roleid"] = new EntityReference(ConnectionRoleOperations.ConnectionRoleEntity, role1.Id);
            if (role2 != null)
                entity["record2roleid"] = new EntityReference(ConnectionRoleOperations.ConnectionRoleEntity, role2.Id);
            if (effectiveStart.HasValue)
                entity["effectivestart"] = effectiveStart.Value;
            if (effectiveEnd.HasValue)
                entity["effectiveend"] = effectiveEnd.Value;
            if (description != null)
                entity["description"] = description;

            var newId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);

            return McpToolResults.Success(
                $"Created connection ({newId:D}) between '{r1Entity}' ({r1Id:D}) and '{r2Entity}' ({r2Id:D}).",
                new
                {
                    action = "create",
                    resource = "connection",
                    status = "created",
                    executed = true,
                    connection_id = newId.ToString("D"),
                    record1 = new { entity = r1Entity, id = r1Id.ToString("D") },
                    record2 = new { entity = r2Entity, id = r2Id.ToString("D") },
                    record1_role = FormatRoleRef(role1),
                    record2_role = FormatRoleRef(role2),
                    effective_start = effectiveStart?.ToString("O"),
                    effective_end = effectiveEnd?.ToString("O"),
                    description
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // update
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult HandleUpdate(
            ConnectionBundle conn,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolveConnection(conn.OrgService, recordId, payload, out var existing, out var resolveError))
                return resolveError!;

            var updateEntity = new Entity(ConnectionEntity, existing!.Id);
            var changedFields = new List<string>();

            var currentStart = existing.GetAttributeValue<DateTime?>("effectivestart");
            var currentEnd = existing.GetAttributeValue<DateTime?>("effectiveend");
            var finalStart = currentStart;
            var finalEnd = currentEnd;

            if (payload.HasKey("effective_start"))
            {
                if (!TryParseOptionalDate(payload, "effective_start", out var parsedStart, out var startErr))
                    return startErr!;
                finalStart = parsedStart;
                if (finalStart != currentStart)
                {
                    updateEntity["effectivestart"] = finalStart;
                    changedFields.Add("effective_start");
                }
            }

            if (payload.HasKey("effective_end"))
            {
                if (!TryParseOptionalDate(payload, "effective_end", out var parsedEnd, out var endErr))
                    return endErr!;
                finalEnd = parsedEnd;
                if (finalEnd != currentEnd)
                {
                    updateEntity["effectiveend"] = finalEnd;
                    changedFields.Add("effective_end");
                }
            }

            if (finalStart.HasValue && finalEnd.HasValue && finalStart.Value > finalEnd.Value)
            {
                return McpToolResults.Error(
                    $"effective_start ({finalStart.Value:O}) cannot be later than effective_end ({finalEnd.Value:O}).",
                    "Ensure effective_start <= effective_end.",
                    new
                    {
                        action = "update",
                        resource = "connection",
                        status = "invalid_date_range",
                        errorKind = "invalid_date_range",
                        executed = false
                    });
            }

            if (payload.HasKey("description"))
            {
                var newDesc = payload.GetNullableString("description")?.Trim();
                if (newDesc != null && newDesc.Length > MaxDescriptionLength)
                    return McpToolResults.Error($"payload.description cannot exceed {MaxDescriptionLength} characters.");
                var currentDesc = existing.GetAttributeValue<string>("description");
                if (!string.Equals(newDesc, currentDesc, StringComparison.Ordinal))
                {
                    updateEntity["description"] = newDesc;
                    changedFields.Add("description");
                }
            }

            var r1Ref = existing.GetAttributeValue<EntityReference>("record1id");
            var r2Ref = existing.GetAttributeValue<EntityReference>("record2id");
            var existingRole1Ref = existing.GetAttributeValue<EntityReference>("record1roleid");
            var existingRole2Ref = existing.GetAttributeValue<EntityReference>("record2roleid");

            Entity? effectiveRole1 = null;
            Entity? effectiveRole2 = null;
            var role1Updated = payload.HasKey("record1_role_id") || payload.HasKey("record1_role_name");
            var role2Updated = payload.HasKey("record2_role_id") || payload.HasKey("record2_role_name");

            if (role1Updated)
            {
                if (!TryResolveOptionalRole(conn.OrgService, payload, "record1_role_id", "record1_role_name", out effectiveRole1, out var r1Err))
                    return r1Err!;
                if (effectiveRole1 != null && r1Ref != null &&
                    ValidateRoleForEntity(conn.OrgService, effectiveRole1, r1Ref.LogicalName, "record1", cancellationToken) is { } err1)
                    return err1;
                if (effectiveRole1?.Id != existingRole1Ref?.Id)
                {
                    updateEntity["record1roleid"] = effectiveRole1 != null
                        ? new EntityReference(ConnectionRoleOperations.ConnectionRoleEntity, effectiveRole1.Id)
                        : null;
                    changedFields.Add("record1_role");
                }
            }
            else if (existingRole1Ref != null)
            {
                effectiveRole1 = ConnectionRoleOperations.ResolveRoleByIdentifier(conn.OrgService, existingRole1Ref.Id.ToString("D"));
            }

            if (role2Updated)
            {
                if (!TryResolveOptionalRole(conn.OrgService, payload, "record2_role_id", "record2_role_name", out effectiveRole2, out var r2Err))
                    return r2Err!;
                if (effectiveRole2 != null && r2Ref != null &&
                    ValidateRoleForEntity(conn.OrgService, effectiveRole2, r2Ref.LogicalName, "record2", cancellationToken) is { } err2)
                    return err2;
                if (effectiveRole2?.Id != existingRole2Ref?.Id)
                {
                    updateEntity["record2roleid"] = effectiveRole2 != null
                        ? new EntityReference(ConnectionRoleOperations.ConnectionRoleEntity, effectiveRole2.Id)
                        : null;
                    changedFields.Add("record2_role");
                }
            }
            else if (existingRole2Ref != null)
            {
                effectiveRole2 = ConnectionRoleOperations.ResolveRoleByIdentifier(conn.OrgService, existingRole2Ref.Id.ToString("D"));
            }

            if ((role1Updated || role2Updated) && effectiveRole1 != null && effectiveRole2 != null &&
                ValidateReciprocalRolePair(conn.OrgService, effectiveRole1, effectiveRole2, cancellationToken) is { } pairErr)
                return pairErr;

            if (changedFields.Count == 0)
            {
                return McpToolResults.Success(
                    $"Connection '{existing.Id:D}' already matches the requested values (no changes).",
                    new
                    {
                        action = "update",
                        resource = "connection",
                        status = "no_changes",
                        executed = false,
                        connection_id = existing.Id.ToString("D")
                    });
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE connection '{existing.Id:D}': {string.Join(", ", changedFields)}.",
                    new
                    {
                        action = "update",
                        resource = "connection",
                        status = "not_executed",
                        executed = false,
                        connection_id = existing.Id.ToString("D"),
                        changed_fields = changedFields
                    });
            }

            conn.Context.AssertMutationAllowed("manage_data(connection, update)");
            cancellationToken.ThrowIfCancellationRequested();

            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, updateEntity);

            return McpToolResults.Success(
                $"Updated connection '{existing.Id:D}': {string.Join(", ", changedFields)}.",
                new
                {
                    action = "update",
                    resource = "connection",
                    status = "updated",
                    executed = true,
                    connection_id = existing.Id.ToString("D"),
                    changed_fields = changedFields,
                    effective_start = finalStart?.ToString("O"),
                    effective_end = finalEnd?.ToString("O")
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // delete (dry-run + interactive confirmation)
        // ─────────────────────────────────────────────────────────────────────────
        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveConnection(conn.OrgService, recordId, payload, out var existing, out var resolveError))
                return resolveError!;

            var r1 = existing!.GetAttributeValue<EntityReference>("record1id");
            var r2 = existing.GetAttributeValue<EntityReference>("record2id");

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE connection '{existing.Id:D}' ({r1?.LogicalName}:{r1?.Id:D} <-> {r2?.LogicalName}:{r2?.Id:D}).",
                    new
                    {
                        action = "delete",
                        resource = "connection",
                        status = "not_executed",
                        executed = false,
                        connection_id = existing.Id.ToString("D")
                    });
            }

            conn.Context.AssertMutationAllowed("manage_data(connection, delete)");

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Delete connection ({existing.Id:D}) in {conn.EnvFolderName}?\n" +
                $"• Record 1: {r1?.LogicalName ?? "(unknown)"} ({r1?.Id:D})\n" +
                $"• Record 2: {r2?.LogicalName ?? "(unknown)"} ({r2?.Id:D})",
                "confirmDeleteConnection",
                "Yes, delete connection",
                cancellationToken,
                conn.Context.ElicitationPolicy,
                actionDescription: $"Delete connection {existing.Id:D}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting connection '{existing.Id:D}'",
                    new
                    {
                        action = "delete",
                        resource = "connection",
                        connection_id = existing.Id.ToString("D")
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, ConnectionEntity, existing.Id);

            return McpToolResults.Success(
                $"Deleted connection '{existing.Id:D}'.",
                new
                {
                    action = "delete",
                    resource = "connection",
                    status = "deleted",
                    executed = true,
                    connection_id = existing.Id.ToString("D")
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Validation Helpers
        // ─────────────────────────────────────────────────────────────────────────
        private static CallToolResult? ValidateConnectionsEnabled(IOrganizationService orgService, string entityLogicalName)
        {
            EntityMetadata? metadata;
            try
            {
                var response = orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityLogicalName,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = true
                }) as RetrieveEntityResponse;
                metadata = response?.EntityMetadata;
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return McpToolResults.Error(
                    $"Table '{entityLogicalName}' was not found in Dataverse metadata.",
                    "Verify the logical name of the table.",
                    new
                    {
                        action = "create",
                        resource = "connection",
                        status = "table_not_found",
                        errorKind = "table_not_found",
                        executed = false,
                        entity_name = entityLogicalName
                    });
            }

            if (metadata?.IsConnectionsEnabled != null && !metadata.IsConnectionsEnabled.Value)
            {
                return McpToolResults.Error(
                    $"Table '{entityLogicalName}' does not have Connections enabled (IsConnectionsEnabled = false).",
                    "Enable Connections on the table metadata before creating connection records for it.",
                    new
                    {
                        action = "create",
                        resource = "connection",
                        status = "connections_not_enabled",
                        errorKind = "connections_not_enabled",
                        executed = false,
                        entity_name = entityLogicalName
                    });
            }

            return null;
        }

        private static bool TryResolveOptionalRole(
            IOrganizationService orgService,
            McpPayload payload,
            string idKey,
            string nameKey,
            out Entity? role,
            out CallToolResult? error)
        {
            role = null;
            error = null;

            var rawId = payload.GetNullableString(idKey)?.Trim();
            var rawName = payload.GetNullableString(nameKey)?.Trim();
            var identifier = !string.IsNullOrWhiteSpace(rawId) ? rawId : rawName;

            if (string.IsNullOrWhiteSpace(identifier))
                return true;

            var found = ConnectionRoleOperations.ResolveRoleByIdentifier(orgService, identifier);
            if (found == null)
            {
                error = McpToolResults.Error(
                    $"Connection role '{identifier}' (from {(!string.IsNullOrWhiteSpace(rawId) ? idKey : nameKey)}) was not found.",
                    "List available connection roles with manage_admin(resource='connection_role', action='list').",
                    new
                    {
                        resource = "connection",
                        status = "role_not_found",
                        errorKind = "role_not_found",
                        executed = false
                    });
                return false;
            }

            var state = found.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0;
            if (state != 0)
            {
                var roleName = found.GetAttributeValue<string>("name") ?? found.Id.ToString("D");
                error = McpToolResults.Error(
                    $"Connection role '{roleName}' ({found.Id:D}) is inactive and cannot be used.",
                    "Activate the connection role or select an active role.",
                    new
                    {
                        resource = "connection",
                        status = "inactive_role",
                        errorKind = "inactive_role",
                        executed = false,
                        role_id = found.Id.ToString("D")
                    });
                return false;
            }

            role = found;
            return true;
        }

        private static CallToolResult? ValidateRoleForEntity(
            IOrganizationService orgService,
            Entity role,
            string entityLogicalName,
            string sideLabel,
            CancellationToken cancellationToken)
        {
            var otcRows = ConnectionRoleOperations.GetObjectTypeCodeRows(orgService, role.Id, cancellationToken);
            if (otcRows.Count == 0)
                return null; // Applies to all connection-enabled record types

            var allowedTypes = otcRows
                .Select(r => r.GetAttributeValue<string>("associatedobjecttypecode")?.Trim().ToLowerInvariant())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (allowedTypes.Count == 0 || allowedTypes.Contains("all") || allowedTypes.Contains("*")
                || allowedTypes.Contains("none") || allowedTypes.Contains("0"))
                return null;

            if (!allowedTypes.Contains(entityLogicalName))
            {
                var roleName = role.GetAttributeValue<string>("name") ?? role.Id.ToString("D");
                return McpToolResults.Error(
                    $"Connection role '{roleName}' ({role.Id:D}) for {sideLabel} is not allowed for table '{entityLogicalName}'. Allowed table(s): {string.Join(", ", allowedTypes.OrderBy(x => x))}.",
                    "Choose a compatible connection role or update its object_types via manage_admin(resource='connection_role', action='update').",
                    new
                    {
                        resource = "connection",
                        status = "incompatible_role_entity",
                        errorKind = "incompatible_role_entity",
                        executed = false,
                        side = sideLabel,
                        entity_name = entityLogicalName,
                        role_id = role.Id.ToString("D"),
                        allowed_object_types = allowedTypes.OrderBy(x => x).ToArray()
                    });
            }

            return null;
        }

        private static CallToolResult? ValidateReciprocalRolePair(
            IOrganizationService orgService,
            Entity role1,
            Entity role2,
            CancellationToken cancellationToken)
        {
            var associatedIds = ConnectionRoleOperations.GetAssociatedRoleIds(orgService, role1.Id, cancellationToken);
            if (!associatedIds.Contains(role2.Id))
            {
                var r1Name = role1.GetAttributeValue<string>("name") ?? role1.Id.ToString("D");
                var r2Name = role2.GetAttributeValue<string>("name") ?? role2.Id.ToString("D");
                return McpToolResults.Error(
                    $"Connection roles '{r1Name}' ({role1.Id:D}) and '{r2Name}' ({role2.Id:D}) are not associated as matching reciprocal roles.",
                    "Link them via manage_admin(resource='connection_role', action='associate_roles') before creating this connection.",
                    new
                    {
                        resource = "connection",
                        status = "incompatible_role_pair",
                        errorKind = "incompatible_role_pair",
                        executed = false,
                        record1_role_id = role1.Id.ToString("D"),
                        record2_role_id = role2.Id.ToString("D")
                    });
            }

            return null;
        }

        private static (Entity? Duplicate, bool IsReverse) FindDuplicateConnection(
            IOrganizationService orgService,
            string r1Entity,
            Guid r1Id,
            Guid? role1Id,
            string r2Entity,
            Guid r2Id,
            Guid? role2Id,
            CancellationToken cancellationToken)
        {
            var query = new QueryExpression(ConnectionEntity)
            {
                ColumnSet = ConnectionColumns,
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

            var forward = new FilterExpression(LogicalOperator.And);
            forward.AddCondition("record1id", ConditionOperator.Equal, r1Id);
            forward.AddCondition("record2id", ConditionOperator.Equal, r2Id);

            var reverse = new FilterExpression(LogicalOperator.And);
            reverse.AddCondition("record1id", ConditionOperator.Equal, r2Id);
            reverse.AddCondition("record2id", ConditionOperator.Equal, r1Id);

            var pairFilter = new FilterExpression(LogicalOperator.Or);
            pairFilter.AddFilter(forward);
            pairFilter.AddFilter(reverse);
            query.Criteria.AddFilter(pairFilter);

            var existingRows = QueryAllPages(orgService, query, cancellationToken);

            foreach (var row in existingRows)
            {
                var exR1 = row.GetAttributeValue<EntityReference>("record1id");
                var exR2 = row.GetAttributeValue<EntityReference>("record2id");
                var exRole1 = row.GetAttributeValue<EntityReference>("record1roleid")?.Id;
                var exRole2 = row.GetAttributeValue<EntityReference>("record2roleid")?.Id;

                var isForward = exR1?.Id == r1Id && exR2?.Id == r2Id &&
                    (string.IsNullOrEmpty(exR1.LogicalName) || string.Equals(exR1.LogicalName, r1Entity, StringComparison.OrdinalIgnoreCase)) &&
                    (string.IsNullOrEmpty(exR2.LogicalName) || string.Equals(exR2.LogicalName, r2Entity, StringComparison.OrdinalIgnoreCase));

                if (isForward && Nullable.Equals(exRole1, role1Id) && Nullable.Equals(exRole2, role2Id))
                    return (row, false);

                var isReverse = exR1?.Id == r2Id && exR2?.Id == r1Id &&
                    (string.IsNullOrEmpty(exR1.LogicalName) || string.Equals(exR1.LogicalName, r2Entity, StringComparison.OrdinalIgnoreCase)) &&
                    (string.IsNullOrEmpty(exR2.LogicalName) || string.Equals(exR2.LogicalName, r1Entity, StringComparison.OrdinalIgnoreCase));

                if (isReverse && Nullable.Equals(exRole1, role2Id) && Nullable.Equals(exRole2, role1Id))
                    return (row, true);
            }

            return (null, false);
        }

        // ─────────────────────────────────────────────────────────────────────────
        // General Helpers
        // ─────────────────────────────────────────────────────────────────────────
        private static bool TryResolveConnection(
            IOrganizationService orgService,
            string? recordId,
            McpPayload payload,
            out Entity? connection,
            out CallToolResult? error)
        {
            var rawId = !string.IsNullOrWhiteSpace(recordId)
                ? recordId.Trim()
                : payload.GetNullableString("connection_id")?.Trim();

            if (!Guid.TryParse(rawId, out var connId) || connId == Guid.Empty)
            {
                connection = null;
                error = McpToolResults.Error("record_id (or payload.connection_id) must be a valid non-empty connection GUID.");
                return false;
            }

            try
            {
                connection = orgService.Retrieve(ConnectionEntity, connId, ConnectionColumns);
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                connection = null;
            }

            if (connection == null)
            {
                error = McpToolResults.Error($"Connection '{connId:D}' was not found.");
                return false;
            }

            error = null;
            return true;
        }

        private static bool TryParseOptionalDate(
            McpPayload payload,
            string key,
            out DateTime? parsedDate,
            out CallToolResult? error)
        {
            parsedDate = null;
            error = null;
            if (!payload.HasKey(key))
                return true;

            var raw = payload.GetNullableString(key)?.Trim();
            if (string.IsNullOrEmpty(raw))
                return true;

            if (DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            {
                parsedDate = dt;
                return true;
            }

            error = McpToolResults.Error($"payload.{key} ('{raw}') is not a valid ISO-8601 date/time.");
            return false;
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

        private static string BuildNormalizedPairKey(Entity row)
        {
            var r1 = row.GetAttributeValue<EntityReference>("record1id");
            var r2 = row.GetAttributeValue<EntityReference>("record2id");
            var role1 = row.GetAttributeValue<EntityReference>("record1roleid");
            var role2 = row.GetAttributeValue<EntityReference>("record2roleid");

            var end1 = $"{r1?.LogicalName ?? ""}:{r1?.Id:D}:{role1?.Id:D}";
            var end2 = $"{r2?.LogicalName ?? ""}:{r2?.Id:D}:{role2?.Id:D}";
            var orderedPair = string.Compare(end1, end2, StringComparison.OrdinalIgnoreCase) <= 0
                ? $"{end1}|{end2}"
                : $"{end2}|{end1}";

            var start = row.GetAttributeValue<DateTime?>("effectivestart")?.ToUniversalTime().ToString("O") ?? "";
            var end = row.GetAttributeValue<DateTime?>("effectiveend")?.ToUniversalTime().ToString("O") ?? "";
            return $"{orderedPair}|{start}|{end}";
        }

        private static object? FormatRoleRef(Entity? role) =>
            role == null
                ? null
                : new
                {
                    connectionrole_id = role.Id.ToString("D"),
                    name = role.GetAttributeValue<string>("name") ?? role.Id.ToString("D")
                };

        private static object FormatConnection(Entity row)
        {
            var r1 = row.GetAttributeValue<EntityReference>("record1id");
            var r2 = row.GetAttributeValue<EntityReference>("record2id");
            var role1 = row.GetAttributeValue<EntityReference>("record1roleid");
            var role2 = row.GetAttributeValue<EntityReference>("record2roleid");
            var related = row.GetAttributeValue<EntityReference>("relatedconnectionid");
            var state = row.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0;

            return new
            {
                connection_id = row.Id.ToString("D"),
                record1 = r1 == null ? null : new { entity = r1.LogicalName, id = r1.Id.ToString("D"), name = r1.Name },
                record2 = r2 == null ? null : new { entity = r2.LogicalName, id = r2.Id.ToString("D"), name = r2.Name },
                record1_role = role1 == null ? null : new { connectionrole_id = role1.Id.ToString("D"), name = role1.Name },
                record2_role = role2 == null ? null : new { connectionrole_id = role2.Id.ToString("D"), name = role2.Name },
                related_connection_id = related?.Id.ToString("D"),
                effective_start = row.GetAttributeValue<DateTime?>("effectivestart")?.ToUniversalTime().ToString("O"),
                effective_end = row.GetAttributeValue<DateTime?>("effectiveend")?.ToUniversalTime().ToString("O"),
                description = row.GetAttributeValue<string>("description"),
                state = state == 0 ? "Active" : "Inactive"
            };
        }
    }
}
