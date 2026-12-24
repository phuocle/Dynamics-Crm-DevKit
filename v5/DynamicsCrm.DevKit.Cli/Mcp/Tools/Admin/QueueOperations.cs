#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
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
    /// DEVKIT-QUEUE-001 (L549.2): Queue CRUD and Private Queue membership operations
    /// (<c>list</c>, <c>detail</c>, <c>create</c>, <c>update</c>, <c>delete</c>,
    /// <c>list_members</c>, <c>add_member</c>, <c>remove_member</c>) for
    /// <c>manage_admin(resource='queue')</c>.
    /// </summary>
    internal static class QueueOperations
    {
        private const int QueueViewTypePublic = 0;
        private const int QueueViewTypePrivate = 1;
        private const int StateActive = 0;
        private const int StateInactive = 1;

        internal static readonly string[] AllowedPayloadKeys =
        [
            "queue_id",
            "name",
            "description",
            "queue_view_type",
            "email_address",
            "incoming_email_delivery_method",
            "incoming_email_filtering_method",
            "outgoing_email_delivery_method",
            "owner_id",
            "owner_type",
            "user_id",
            "team_id",
            "principal_id",
            "principal_type",
            "include_inactive",
            "name_filter",
            "max_records"
        ];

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
                    "detail" => HandleDetail(conn.OrgService, target, payload),
                    "create" => HandleCreate(conn, payload, cancellationToken),
                    "update" => HandleUpdate(conn, target, payload, cancellationToken),
                    "delete" => await HandleDeleteAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "list_members" => HandleListMembers(conn.OrgService, target, payload),
                    "add_member" => HandleAddMember(conn, target, payload, cancellationToken),
                    "remove_member" => await HandleRemoveMemberAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='queue').",
                        "Valid actions: 'list' (default), 'detail', 'create', 'update', 'delete', 'list_members', 'add_member', 'remove_member'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(IOrganizationService orgService, McpPayload payload, CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var includeInactive = payload.GetBool("include_inactive", false);
            var nameFilter = payload.GetNullableString("name_filter")?.Trim();

            int? viewTypeFilter = null;
            if (payload.HasKey("queue_view_type"))
            {
                if (!TryParseQueueViewType(payload, out var parsedView, out var viewErr))
                    return viewErr!;
                viewTypeFilter = parsedView;
            }

            var query = new QueryExpression("queue")
            {
                ColumnSet = QueueColumns(),
                PageInfo = new PagingInfo { PageNumber = 1, Count = Math.Min(maxRecords, 500) }
            };
            query.AddOrder("name", OrderType.Ascending);

            if (!includeInactive)
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, StateActive);
            if (viewTypeFilter.HasValue)
                query.Criteria.AddCondition("queueviewtype", ConditionOperator.Equal, viewTypeFilter.Value);
            if (!string.IsNullOrEmpty(nameFilter))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{nameFilter}%");

            var all = new List<Entity>();
            var hasMore = false;
            while (all.Count < maxRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities == null || page.Entities.Count == 0) break;
                all.AddRange(page.Entities);
                hasMore = page.MoreRecords;
                if (!page.MoreRecords) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            var items = all.Take(maxRecords).Select(FormatQueue).ToArray();
            return McpToolResults.Success(
                $"Found {items.Length} queue(s){(hasMore || all.Count > maxRecords ? " (more available)" : "")}.",
                new
                {
                    action = "list",
                    totalCount = items.Length,
                    hasMore = hasMore || all.Count > maxRecords,
                    includeInactive,
                    queues = items
                });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? target, McpPayload payload)
        {
            if (!TryResolveQueue(orgService, target, payload, out var queue, out var err))
                return err!;

            var activeItems = QueryActiveQueueItems(orgService, queue!.Id, 50);
            var members = IsPrivate(queue) ? QueryQueueMemberUserIds(orgService, queue.Id) : Array.Empty<Guid>();
            var name = queue.GetAttributeValue<string>("name") ?? queue.Id.ToString("D");
            var viewLabel = IsPrivate(queue) ? "Private" : "Public";

            return McpToolResults.Success(
                $"Read {viewLabel} queue '{name}' ({queue.Id:D}, activeItems={activeItems.Count}, members={members.Length}).",
                new
                {
                    action = "detail",
                    queue = FormatQueue(queue),
                    activeQueueItemCount = activeItems.Count,
                    memberCount = members.Length,
                    memberUserIds = members.Select(id => id.ToString("D")).ToArray()
                });
        }

        private static CallToolResult HandleCreate(ConnectionBundle conn, McpPayload payload, CancellationToken cancellationToken)
        {
            var name = payload.GetNullableString("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("payload.name is required for queue create.");

            var viewType = QueueViewTypePublic;
            if (payload.HasKey("queue_view_type") && !TryParseQueueViewType(payload, out viewType, out var viewErr))
                return viewErr!;

            var description = payload.GetNullableString("description");
            var emailAddress = payload.GetNullableString("email_address")?.Trim();

            int? incomingDelivery = null;
            if (payload.HasKey("incoming_email_delivery_method"))
            {
                var v = payload.GetInt("incoming_email_delivery_method", 0);
                if (v is < 0 or > 3)
                    return McpToolResults.Error("payload.incoming_email_delivery_method must be an integer between 0 and 3.");
                incomingDelivery = v;
            }

            int? incomingFiltering = null;
            if (payload.HasKey("incoming_email_filtering_method"))
            {
                var v = payload.GetInt("incoming_email_filtering_method", 0);
                if (v is < 0 or > 4)
                    return McpToolResults.Error("payload.incoming_email_filtering_method must be an integer between 0 and 4.");
                incomingFiltering = v;
            }

            int? outgoingDelivery = null;
            if (payload.HasKey("outgoing_email_delivery_method"))
            {
                var v = payload.GetInt("outgoing_email_delivery_method", 0);
                if (v is < 0 or > 2)
                    return McpToolResults.Error("payload.outgoing_email_delivery_method must be an integer between 0 and 2.");
                outgoingDelivery = v;
            }

            EntityReference? ownerRef = null;
            var rawOwnerId = payload.GetNullableString("owner_id")?.Trim();
            if (!string.IsNullOrEmpty(rawOwnerId))
            {
                if (!Guid.TryParse(rawOwnerId, out var ownerId) || ownerId == Guid.Empty)
                    return McpToolResults.Error("payload.owner_id must be a non-empty GUID when provided.");
                var ownerType = (payload.GetNullableString("owner_type")?.Trim() ?? "systemuser").ToLowerInvariant();
                if (ownerType is not ("systemuser" or "team"))
                    return McpToolResults.Error("payload.owner_type must be 'systemuser' or 'team'.");
                ownerRef = new EntityReference(ownerType, ownerId);
            }

            // Guard duplicate queue name
            var dupQuery = new QueryExpression("queue") { ColumnSet = new ColumnSet("queueid"), TopCount = 1 };
            dupQuery.Criteria.AddCondition("name", ConditionOperator.Equal, name);
            if (conn.OrgService.RetrieveMultiple(dupQuery)?.Entities?.Count > 0)
                return McpToolResults.Error($"A queue named '{name}' already exists.");

            var viewLabel = viewType == QueueViewTypePrivate ? "Private" : "Public";
            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE {viewLabel} queue '{name}' in '{conn.EnvFolderName}'.",
                    new
                    {
                        action = "create",
                        status = "not_executed",
                        dryRun = true,
                        name,
                        queueViewType = viewLabel,
                        queueViewTypeCode = viewType,
                        description,
                        emailAddress,
                        incomingEmailDeliveryMethod = incomingDelivery,
                        incomingEmailFilteringMethod = incomingFiltering,
                        outgoingEmailDeliveryMethod = outgoingDelivery,
                        ownerId = ownerRef?.Id.ToString("D"),
                        ownerType = ownerRef?.LogicalName
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            var entity = new Entity("queue")
            {
                ["name"] = name,
                ["queueviewtype"] = new OptionSetValue(viewType)
            };
            if (description != null) entity["description"] = description;
            if (!string.IsNullOrEmpty(emailAddress)) entity["emailaddress"] = emailAddress;
            if (incomingDelivery.HasValue) entity["incomingemaildeliverymethod"] = new OptionSetValue(incomingDelivery.Value);
            if (incomingFiltering.HasValue) entity["incomingemailfilteringmethod"] = new OptionSetValue(incomingFiltering.Value);
            if (outgoingDelivery.HasValue) entity["outgoingemaildeliverymethod"] = new OptionSetValue(outgoingDelivery.Value);
            if (ownerRef != null) entity["ownerid"] = ownerRef;

            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
            return McpToolResults.Success(
                $"Created {viewLabel} queue '{name}' ({createdId:D}).",
                new
                {
                    action = "create",
                    status = "created",
                    queueId = createdId.ToString("D"),
                    name,
                    queueViewType = viewLabel,
                    queueViewTypeCode = viewType,
                    description,
                    emailAddress,
                    incomingEmailDeliveryMethod = incomingDelivery,
                    incomingEmailFilteringMethod = incomingFiltering,
                    outgoingEmailDeliveryMethod = outgoingDelivery
                });
        }

        private static CallToolResult HandleUpdate(ConnectionBundle conn, string? target, McpPayload payload, CancellationToken cancellationToken)
        {
            if (!TryResolveQueue(conn.OrgService, target, payload, out var queue, out var err))
                return err!;

            var updateEntity = new Entity("queue", queue!.Id);
            var updatedFields = new List<string>();

            if (payload.HasKey("name"))
            {
                var newName = payload.GetNullableString("name")?.Trim();
                if (string.IsNullOrWhiteSpace(newName))
                    return McpToolResults.Error("payload.name cannot be empty.");
                updateEntity["name"] = newName;
                updatedFields.Add("name");
            }

            if (payload.HasKey("description"))
            {
                updateEntity["description"] = payload.GetNullableString("description") ?? "";
                updatedFields.Add("description");
            }

            if (payload.HasKey("queue_view_type"))
            {
                if (!TryParseQueueViewType(payload, out var newViewType, out var viewErr))
                    return viewErr!;
                updateEntity["queueviewtype"] = new OptionSetValue(newViewType);
                updatedFields.Add("queueviewtype");
            }

            if (payload.HasKey("email_address"))
            {
                updateEntity["emailaddress"] = payload.GetNullableString("email_address")?.Trim() ?? "";
                updatedFields.Add("emailaddress");
            }

            if (payload.HasKey("incoming_email_delivery_method"))
            {
                var v = payload.GetInt("incoming_email_delivery_method", 0);
                if (v is < 0 or > 3)
                    return McpToolResults.Error("payload.incoming_email_delivery_method must be an integer between 0 and 3.");
                updateEntity["incomingemaildeliverymethod"] = new OptionSetValue(v);
                updatedFields.Add("incomingemaildeliverymethod");
            }

            if (payload.HasKey("incoming_email_filtering_method"))
            {
                var v = payload.GetInt("incoming_email_filtering_method", 0);
                if (v is < 0 or > 4)
                    return McpToolResults.Error("payload.incoming_email_filtering_method must be an integer between 0 and 4.");
                updateEntity["incomingemailfilteringmethod"] = new OptionSetValue(v);
                updatedFields.Add("incomingemailfilteringmethod");
            }

            if (payload.HasKey("outgoing_email_delivery_method"))
            {
                var v = payload.GetInt("outgoing_email_delivery_method", 0);
                if (v is < 0 or > 2)
                    return McpToolResults.Error("payload.outgoing_email_delivery_method must be an integer between 0 and 2.");
                updateEntity["outgoingemaildeliverymethod"] = new OptionSetValue(v);
                updatedFields.Add("outgoingemaildeliverymethod");
            }

            if (updatedFields.Count == 0)
                return McpToolResults.Error(
                    "No updatable fields were supplied for queue update.",
                    "Provide at least one of: name, description, queue_view_type, email_address, incoming_email_delivery_method, incoming_email_filtering_method, outgoing_email_delivery_method.");

            var queueName = queue.GetAttributeValue<string>("name") ?? queue.Id.ToString("D");
            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE queue '{queueName}' ({queue.Id:D}) fields [{string.Join(", ", updatedFields)}] in '{conn.EnvFolderName}'.",
                    new
                    {
                        action = "update",
                        status = "not_executed",
                        dryRun = true,
                        queueId = queue.Id.ToString("D"),
                        name = queueName,
                        updatedFields
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, updateEntity);

            return McpToolResults.Success(
                $"Updated queue '{queueName}' ({queue.Id:D}) fields [{string.Join(", ", updatedFields)}].",
                new
                {
                    action = "update",
                    status = "updated",
                    queueId = queue.Id.ToString("D"),
                    name = updateEntity.Contains("name") ? updateEntity.GetAttributeValue<string>("name") : queueName,
                    updatedFields
                });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveQueue(conn.OrgService, target, payload, out var queue, out var err))
                return err!;

            var queueName = queue!.GetAttributeValue<string>("name") ?? queue.Id.ToString("D");

            // Guard: block delete if queue still has active queueitem records (0 writes).
            var activeItems = QueryActiveQueueItems(conn.OrgService, queue.Id, 20);
            if (activeItems.Count > 0)
            {
                return McpToolResults.Error(
                    $"Cannot delete queue '{queueName}' ({queue.Id:D}) because it still contains {activeItems.Count}+ active queueitem record(s).",
                    "Remove or route all active queue items before deleting this queue.",
                    new
                    {
                        errorKind = "queue_has_active_items",
                        queueId = queue.Id.ToString("D"),
                        queueName,
                        activeQueueItemCount = activeItems.Count,
                        sampleQueueItemIds = activeItems.Take(5).Select(i => i.Id.ToString("D")).ToArray()
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE queue '{queueName}' ({queue.Id:D}) in '{conn.EnvFolderName}'.",
                    new
                    {
                        action = "delete",
                        status = "not_executed",
                        dryRun = true,
                        queueId = queue.Id.ToString("D"),
                        name = queueName,
                        activeQueueItemCount = 0
                    });
            }

            var confirmMessage =
                $"Delete queue \"{queueName}\" ({queue.Id:D}) in {conn.EnvFolderName}?\n" +
                "This action cannot be undone.";
            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                confirmMessage,
                "confirmDeleteQueue",
                "Yes, delete queue",
                cancellationToken,
                conn.Context.BypassElicitation).ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting queue '{queueName}' ({queue.Id:D})",
                    new
                    {
                        action = "delete",
                        queueId = queue.Id.ToString("D"),
                        name = queueName
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, "queue", queue.Id);

            return McpToolResults.Success(
                $"Deleted queue '{queueName}' ({queue.Id:D}).",
                new
                {
                    action = "delete",
                    status = "deleted",
                    queueId = queue.Id.ToString("D"),
                    name = queueName
                });
        }

        private static CallToolResult HandleListMembers(IOrganizationService orgService, string? target, McpPayload payload)
        {
            if (!TryResolveQueue(orgService, target, payload, out var queue, out var err))
                return err!;

            var queueName = queue!.GetAttributeValue<string>("name") ?? queue.Id.ToString("D");
            if (!IsPrivate(queue))
            {
                return McpToolResults.Success(
                    $"Queue '{queueName}' ({queue.Id:D}) is a Public queue (all users have access; no explicit member list).",
                    new
                    {
                        action = "list_members",
                        queueId = queue.Id.ToString("D"),
                        name = queueName,
                        queueViewType = "Public",
                        isPublicQueue = true,
                        totalCount = 0,
                        members = Array.Empty<object>()
                    });
            }

            var memberIds = QueryQueueMemberUserIds(orgService, queue.Id);
            var members = memberIds.Select(id => new { userId = id.ToString("D"), principalType = "systemuser" }).ToArray();
            return McpToolResults.Success(
                $"Found {members.Length} member(s) in Private queue '{queueName}' ({queue.Id:D}).",
                new
                {
                    action = "list_members",
                    queueId = queue.Id.ToString("D"),
                    name = queueName,
                    queueViewType = "Private",
                    isPublicQueue = false,
                    totalCount = members.Length,
                    members
                });
        }

        private static CallToolResult HandleAddMember(ConnectionBundle conn, string? target, McpPayload payload, CancellationToken cancellationToken)
        {
            if (!TryResolveQueue(conn.OrgService, target, payload, out var queue, out var err))
                return err!;

            var queueName = queue!.GetAttributeValue<string>("name") ?? queue.Id.ToString("D");
            if (!IsPrivate(queue))
            {
                return McpToolResults.Error(
                    $"Cannot add members to Public queue '{queueName}' ({queue.Id:D}).",
                    "Only Private queues (queueviewtype=1) support explicit queue membership.",
                    new
                    {
                        errorKind = "public_queue_no_members",
                        queueId = queue.Id.ToString("D"),
                        name = queueName,
                        queueViewType = "Public"
                    });
            }

            if (!TryResolvePrincipal(payload, "add_member", out var principalId, out var principalType, out var principalErr))
                return principalErr!;

            var principal = TryRetrieve(conn.OrgService, principalType, principalId, new ColumnSet(false));
            if (principal == null)
                return McpToolResults.Error($"Principal {principalType} '{principalId:D}' was not found.");

            // Duplicate member guard for systemuser
            if (principalType == "systemuser" && IsUserQueueMember(conn.OrgService, queue.Id, principalId))
            {
                return McpToolResults.Success(
                    $"User {principalId:D} is already a member of Private queue '{queueName}' ({queue.Id:D}); no duplicate membership added.",
                    new
                    {
                        action = "add_member",
                        status = "already_member",
                        executed = false,
                        alreadyMember = true,
                        queueId = queue.Id.ToString("D"),
                        name = queueName,
                        principalId = principalId.ToString("D"),
                        principalType
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would add {principalType} {principalId:D} to Private queue '{queueName}' ({queue.Id:D}) in '{conn.EnvFolderName}'.",
                    new
                    {
                        action = "add_member",
                        status = "not_executed",
                        dryRun = true,
                        queueId = queue.Id.ToString("D"),
                        name = queueName,
                        principalId = principalId.ToString("D"),
                        principalType
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new AddPrincipalToQueueRequest
            {
                QueueId = queue.Id,
                Principal = new Entity(principalType, principalId)
            });

            return McpToolResults.Success(
                $"Added {principalType} {principalId:D} to Private queue '{queueName}' ({queue.Id:D}).",
                new
                {
                    action = "add_member",
                    status = "added",
                    alreadyMember = false,
                    queueId = queue.Id.ToString("D"),
                    name = queueName,
                    principalId = principalId.ToString("D"),
                    principalType
                });
        }

        private static async Task<CallToolResult> HandleRemoveMemberAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveQueue(conn.OrgService, target, payload, out var queue, out var err))
                return err!;

            var queueName = queue!.GetAttributeValue<string>("name") ?? queue.Id.ToString("D");
            if (!IsPrivate(queue))
            {
                return McpToolResults.Error(
                    $"Cannot remove members from Public queue '{queueName}' ({queue.Id:D}).",
                    "Only Private queues (queueviewtype=1) support explicit queue membership.",
                    new
                    {
                        errorKind = "public_queue_no_members",
                        queueId = queue.Id.ToString("D"),
                        name = queueName,
                        queueViewType = "Public"
                    });
            }

            if (!TryResolvePrincipal(payload, "remove_member", out var principalId, out var principalType, out var principalErr))
                return principalErr!;

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would remove {principalType} {principalId:D} from Private queue '{queueName}' ({queue.Id:D}) in '{conn.EnvFolderName}'.",
                    new
                    {
                        action = "remove_member",
                        status = "not_executed",
                        dryRun = true,
                        queueId = queue.Id.ToString("D"),
                        name = queueName,
                        principalId = principalId.ToString("D"),
                        principalType
                    });
            }

            var confirmMessage =
                $"Remove {principalType} {principalId:D} from Private queue \"{queueName}\" ({queue.Id:D}) in {conn.EnvFolderName}?";
            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                confirmMessage,
                "confirmRemoveQueueMember",
                "Yes, remove member",
                cancellationToken,
                conn.Context.BypassElicitation).ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Removing {principalType} {principalId:D} from Private queue '{queueName}' ({queue.Id:D})",
                    new
                    {
                        action = "remove_member",
                        queueId = queue.Id.ToString("D"),
                        principalId = principalId.ToString("D"),
                        principalType
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Disassociate(
                conn.Context,
                conn.OrgService,
                "queue",
                queue.Id,
                new Relationship("queuemembership_association"),
                new EntityReferenceCollection { new EntityReference(principalType, principalId) });

            return McpToolResults.Success(
                $"Removed {principalType} {principalId:D} from Private queue '{queueName}' ({queue.Id:D}).",
                new
                {
                    action = "remove_member",
                    status = "removed",
                    queueId = queue.Id.ToString("D"),
                    name = queueName,
                    principalId = principalId.ToString("D"),
                    principalType
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────────

        private static ColumnSet QueueColumns() => new(
            "queueid",
            "name",
            "description",
            "queueviewtype",
            "emailaddress",
            "incomingemaildeliverymethod",
            "incomingemailfilteringmethod",
            "outgoingemaildeliverymethod",
            "statecode",
            "statuscode",
            "ownerid");

        private static bool IsPrivate(Entity queue) =>
            (queue.GetAttributeValue<OptionSetValue>("queueviewtype")?.Value ?? QueueViewTypePublic) == QueueViewTypePrivate;

        private static object FormatQueue(Entity queue)
        {
            var viewCode = queue.GetAttributeValue<OptionSetValue>("queueviewtype")?.Value ?? QueueViewTypePublic;
            var stateCode = queue.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? StateActive;
            var ownerRef = queue.GetAttributeValue<EntityReference>("ownerid");
            return new
            {
                queueId = queue.Id.ToString("D"),
                name = queue.GetAttributeValue<string>("name"),
                description = queue.GetAttributeValue<string>("description"),
                queueViewType = viewCode == QueueViewTypePrivate ? "Private" : "Public",
                queueViewTypeCode = viewCode,
                emailAddress = queue.GetAttributeValue<string>("emailaddress"),
                incomingEmailDeliveryMethod = queue.GetAttributeValue<OptionSetValue>("incomingemaildeliverymethod")?.Value,
                incomingEmailFilteringMethod = queue.GetAttributeValue<OptionSetValue>("incomingemailfilteringmethod")?.Value,
                outgoingEmailDeliveryMethod = queue.GetAttributeValue<OptionSetValue>("outgoingemaildeliverymethod")?.Value,
                state = stateCode == StateInactive ? "Inactive" : "Active",
                ownerId = ownerRef?.Id.ToString("D"),
                ownerName = ownerRef?.Name
            };
        }

        private static bool TryParseQueueViewType(McpPayload payload, out int viewType, out CallToolResult? error)
        {
            viewType = QueueViewTypePublic;
            error = null;
            var raw = payload.GetNullableString("queue_view_type")?.Trim();
            if (string.IsNullOrEmpty(raw))
                return true;

            if (string.Equals(raw, "public", StringComparison.OrdinalIgnoreCase) || raw == "0")
            {
                viewType = QueueViewTypePublic;
                return true;
            }
            if (string.Equals(raw, "private", StringComparison.OrdinalIgnoreCase) || raw == "1")
            {
                viewType = QueueViewTypePrivate;
                return true;
            }

            error = McpToolResults.Error(
                $"Invalid queue_view_type '{raw}'.",
                "Allowed values: 'public' (0) or 'private' (1).");
            return false;
        }

        private static bool TryResolveQueue(IOrganizationService orgService, string? target, McpPayload payload, out Entity? queue, out CallToolResult? error)
        {
            queue = null;
            error = null;

            var rawTarget = target?.Trim();
            var rawQueueId = payload.GetNullableString("queue_id")?.Trim();
            if (!string.IsNullOrEmpty(rawTarget) && !string.IsNullOrEmpty(rawQueueId) &&
                !string.Equals(rawTarget, rawQueueId, StringComparison.OrdinalIgnoreCase))
            {
                error = McpToolResults.Error("target and payload.queue_id must match when both are provided.");
                return false;
            }

            var selector = !string.IsNullOrEmpty(rawTarget) ? rawTarget : rawQueueId;
            if (string.IsNullOrWhiteSpace(selector))
            {
                error = McpToolResults.Error("A queue selector (target GUID/name or payload.queue_id) is required.");
                return false;
            }

            if (Guid.TryParse(selector, out var id) && id != Guid.Empty)
            {
                queue = TryRetrieve(orgService, "queue", id, QueueColumns());
                if (queue == null)
                {
                    error = McpToolResults.Error($"Queue '{id:D}' was not found.");
                    return false;
                }
                return true;
            }

            var query = new QueryExpression("queue")
            {
                ColumnSet = QueueColumns(),
                TopCount = 2
            };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, selector);
            var matches = orgService.RetrieveMultiple(query)?.Entities;
            if (matches == null || matches.Count == 0)
            {
                error = McpToolResults.Error($"Queue '{selector}' was not found.");
                return false;
            }
            if (matches.Count > 1)
            {
                error = McpToolResults.Error(
                    $"Multiple queues match name '{selector}'.",
                    "Specify the queue GUID in target or payload.queue_id.");
                return false;
            }

            queue = matches[0];
            return true;
        }

        private static bool TryResolvePrincipal(McpPayload payload, string actionName, out Guid principalId, out string principalType, out CallToolResult? error)
        {
            principalId = Guid.Empty;
            principalType = "systemuser";
            error = null;

            var candidates = new List<(string Type, string Raw)>();
            void Add(string type, string? val)
            {
                if (!string.IsNullOrWhiteSpace(val))
                    candidates.Add((type, val.Trim()));
            }

            Add("systemuser", payload.GetNullableString("user_id"));
            Add("team", payload.GetNullableString("team_id"));
            var rawPrincipal = payload.GetNullableString("principal_id")?.Trim();
            if (!string.IsNullOrEmpty(rawPrincipal))
            {
                var pt = (payload.GetNullableString("principal_type")?.Trim() ?? "systemuser").ToLowerInvariant();
                Add(pt, rawPrincipal);
            }

            if (candidates.Count == 0)
            {
                error = McpToolResults.Error($"Provide payload.user_id, payload.team_id, or payload.principal_id for queue {actionName}.");
                return false;
            }
            if (candidates.Select(c => (c.Type, c.Raw.ToLowerInvariant())).Distinct().Count() > 1)
            {
                error = McpToolResults.Error($"Provide only one principal selector (user_id, team_id, or principal_id) for queue {actionName}.");
                return false;
            }

            var chosen = candidates[0];
            if (chosen.Type is not ("systemuser" or "team"))
            {
                error = McpToolResults.Error($"Invalid principal_type '{chosen.Type}'. Allowed values: 'systemuser', 'team'.");
                return false;
            }
            if (!Guid.TryParse(chosen.Raw, out principalId) || principalId == Guid.Empty)
            {
                error = McpToolResults.Error($"Principal ID must be a non-empty GUID for queue {actionName}.");
                return false;
            }

            principalType = chosen.Type;
            return true;
        }

        private static List<Entity> QueryActiveQueueItems(IOrganizationService orgService, Guid queueId, int topCount)
        {
            var query = new QueryExpression("queueitem")
            {
                ColumnSet = new ColumnSet("queueitemid", "title"),
                TopCount = topCount
            };
            query.Criteria.AddCondition("queueid", ConditionOperator.Equal, queueId);
            query.Criteria.AddCondition("statecode", ConditionOperator.Equal, StateActive);
            var result = orgService.RetrieveMultiple(query);
            return result?.Entities?.ToList() ?? [];
        }

        private static Guid[] QueryQueueMemberUserIds(IOrganizationService orgService, Guid queueId)
        {
            var query = new QueryExpression("queuemembership")
            {
                ColumnSet = new ColumnSet("systemuserid"),
                TopCount = 500
            };
            query.Criteria.AddCondition("queueid", ConditionOperator.Equal, queueId);
            var result = orgService.RetrieveMultiple(query);
            if (result?.Entities == null) return Array.Empty<Guid>();

            return result.Entities
                .Select(e => e.GetAttributeValue<Guid?>("systemuserid") ?? Guid.Empty)
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
        }

        private static bool IsUserQueueMember(IOrganizationService orgService, Guid queueId, Guid userId)
        {
            var query = new QueryExpression("queuemembership")
            {
                ColumnSet = new ColumnSet("systemuserid"),
                TopCount = 1
            };
            query.Criteria.AddCondition("queueid", ConditionOperator.Equal, queueId);
            query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, userId);
            var result = orgService.RetrieveMultiple(query);
            return result?.Entities != null && result.Entities.Count > 0;
        }

        private static Entity? TryRetrieve(IOrganizationService orgService, string entityName, Guid id, ColumnSet columns)
        {
            try
            {
                return orgService.Retrieve(entityName, id, columns);
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }
    }
}
