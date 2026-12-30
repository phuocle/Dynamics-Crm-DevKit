#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    internal static class TableCapabilitiesOperation
    {
        private sealed record Capability(string Key, string Property, string Label, Func<EntityMetadata, bool?> Read, Action<UpdateEntityRequest> Enable);

        private static readonly Capability[] Capabilities =
        [
            new("has_notes", nameof(EntityMetadata.HasNotes), "Notes & Attachments (HasNotes / Timeline)", m => m.HasNotes, r => r.HasNotes = true),
            new("has_activities", nameof(EntityMetadata.HasActivities), "Activities (HasActivities)", m => m.HasActivities, r => r.HasActivities = true),
            new("has_feedback", nameof(EntityMetadata.HasFeedback), "Feedback (HasFeedback)", m => m.HasFeedback, r => r.HasFeedback = true),
            new("change_tracking", nameof(EntityMetadata.ChangeTrackingEnabled), "Change Tracking (ChangeTrackingEnabled)", m => m.ChangeTrackingEnabled, r => r.Entity.ChangeTrackingEnabled = true),
            new("is_bpf_enabled", nameof(EntityMetadata.IsBusinessProcessEnabled), "Business Process Flows (IsBusinessProcessEnabled)", m => m.IsBusinessProcessEnabled, r => r.Entity.IsBusinessProcessEnabled = true),
            new("is_connections_enabled", nameof(EntityMetadata.IsConnectionsEnabled), "Connections (IsConnectionsEnabled)", m => m.IsConnectionsEnabled?.Value, r => r.Entity.IsConnectionsEnabled = new BooleanManagedProperty(true) { CanBeChanged = true }),
            new("is_queues_enabled", nameof(EntityMetadata.IsValidForQueue), "Queues (IsValidForQueue)", m => m.IsValidForQueue?.Value, r => r.Entity.IsValidForQueue = new BooleanManagedProperty(true) { CanBeChanged = true }),
            new("is_sending_email_enabled", nameof(EntityMetadata.IsActivityParty), "Sending Email (IsActivityParty, may create an email column)", m => m.IsActivityParty, r => r.Entity.IsActivityParty = true),
            new("is_sla_enabled", nameof(EntityMetadata.IsSLAEnabled), "Service Level Agreements (IsSLAEnabled, adds SLAId and SLAInvokedId)", m => m.IsSLAEnabled, r => r.Entity.IsSLAEnabled = true)
        ];

        internal static IEnumerable<string> Keys => Capabilities.Select(c => c.Key);
        internal static readonly string[] AllowedKeys = [.. Keys, "publish"];
        internal static readonly string[] ActivityKeys = ["has_notes", "has_feedback", "is_connections_enabled", "is_queues_enabled"];
        internal static readonly string[] RequiredActivityKeys = ["has_notes", "is_connections_enabled", "is_queues_enabled"];

        internal static string[] ImportKeys(HashSet<string> properties) =>
            Capabilities.Where(c => properties.Contains(c.Property) ||
                (properties.Contains("IsActivity") && ActivityKeys.Contains(c.Key)))
                .Select(c => c.Key).ToArray();

        internal static string[] Enabled(EntityMetadata metadata) =>
            Capabilities.Where(c => c.Read(metadata) == true).Select(c => c.Key).ToArray();

        internal static Dictionary<string, bool?> Describe(EntityMetadata metadata) =>
            Capabilities.ToDictionary(c => c.Key, c => c.Read(metadata));

        internal static string[] PendingPublish(EntityMetadata draft, EntityMetadata? published) =>
            Capabilities.Where(c => c.Read(draft) == true && (published == null || c.Read(published) != true))
                .Select(c => c.Key).ToArray();

        // https://learn.microsoft.com/power-apps/developer/data-platform/apply-slas-entities
        private static readonly HashSet<string> SlaSystemTables = new(StringComparer.OrdinalIgnoreCase)
        {
            "account", "contact", "invoice", "incident", "opportunity", "quote", "lead", "salesorder"
        };

        private static string? UnsupportedReason(EntityMetadata metadata, string logicalName, string key)
        {
            var type = GetTablesTool.ResolveTableType(metadata);
            if (metadata.IsCustomizable?.Value == false)
                return "IsCustomizable=false";
            if (key == "change_tracking" && metadata.CanChangeTrackingBeEnabled?.Value == false)
                return "CanChangeTrackingBeEnabled=false";
            if (key == "is_queues_enabled" && metadata.IsValidForQueue?.CanBeChanged == false)
                return "IsValidForQueue.CanBeChanged=false";
            if (key == "is_connections_enabled" && metadata.IsConnectionsEnabled?.CanBeChanged == false)
                return "IsConnectionsEnabled.CanBeChanged=false";
            if (type == "Virtual" && key is "change_tracking" or "is_bpf_enabled" or "is_sla_enabled" or "is_sending_email_enabled" or "is_queues_enabled")
                return "unsupported on virtual tables";
            if (type == "Elastic" && key is "is_bpf_enabled" or "is_connections_enabled" or "is_queues_enabled")
                return "unsupported on elastic tables";
            if (type == "Activity" && key is "has_activities" or "is_sending_email_enabled")
                return "unsupported on activity tables";
            if (key == "is_queues_enabled" && logicalName.ToLowerInvariant() is "queue" or "queueitem")
                return "queue and queueitem cannot be enabled for queues";
            if (key == "is_sla_enabled" &&
                (logicalName.Equals("recurringappointmentmaster", StringComparison.OrdinalIgnoreCase) ||
                 (metadata.IsCustomEntity == false && type != "Activity" && !SlaSystemTables.Contains(logicalName))))
                return "this system table does not support SLAs";
            return null;
        }

        internal const string ActivityDefaults = "Activity tables have fixed Notes & Attachments, Feedback, Connections and Queues.";

        internal static string? Host(ConnectionBundle? connection) =>
            connection?.ConnectionInfo?.ConnectedOrgUri is { IsAbsoluteUri: true } uri ? uri.Host : null;

        internal static string Target(string logicalName, string environment, string? host, string? solution) =>
            $"table '{logicalName}' in {environment} ({host}), solution: {solution ?? "(unspecified)"}, publish: {(PublishHelper.IsPublishSuppressed ? "no" : "yes")}";

        internal sealed class Approval(IOrganizationService orgService, string name, Guid? id, string[] keys, CancellationToken token)
        {
            private int _used;

            internal void Verify(IOrganizationService service, OrganizationRequest request, string[] actual)
            {
                token.ThrowIfCancellationRequested();
                var matches = request switch
                {
                    CreateEntityRequest create => !id.HasValue && create.Entity.IsActivity == true && create.Entity.LogicalName == name,
                    UpdateEntityRequest update => id.HasValue && update.Entity.MetadataId == id && update.Entity.LogicalName == name,
                    _ => false
                };
                if (Interlocked.Exchange(ref _used, 1) != 0 || service != orgService || !matches || !keys.ToHashSet().SetEquals(actual))
                    throw new InvalidOperationException("The table change does not match the approved scope.");
            }
        }

        // Both explicit enables and the defaults on new activity tables require a real form response.
        internal static async Task<(CallToolResult? Blocked, Approval? Approval)> ConfirmAsync(
            IOrganizationService orgService, string name, Guid? id, string[] keys,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            string? host, string target, string changes, object details, CancellationToken cancellationToken,
            bool createActivity = false, ElicitationBypassPolicy bypassPolicy = default)
        {
            var action = createActivity ? $"Creating activity {target}" : $"Enabling irreversible capabilities on {target}";
            var confirmation = !bypassPolicy.BypassAll && !(bypassPolicy.BypassWhenUnsupported && askUser == null) && string.IsNullOrWhiteSpace(host)
                ? new ConfirmationOutcome(ConfirmationDecision.Unavailable, InteractiveConfirmation.UnsupportedDiagnostic("environment_host_missing"))
                : await InteractiveConfirmation.RequestAsync(
                    askUser,
                    (createActivity ? $"Create activity {target}?" : $"Enable one-way capabilities on {target}?") +
                        $"\n{changes}\nOnce enabled, these cannot be turned off.",
                    createActivity ? "confirmCreateActivityTable" : "confirmEnableTableCapabilities",
                    createActivity ? "Yes, create this activity table" : "Yes, enable capabilities",
                    cancellationToken, bypassPolicy, treatFalseAsDeclined: true,
                    actionDescription: action).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            if (confirmation.Decision == ConfirmationDecision.Accepted)
                return (null, new Approval(orgService, name, id, keys.ToArray(), cancellationToken));

            return (InteractiveConfirmation.BuildBlockedResult(confirmation, action, details,
                "Irreversible table settings require a verified environment host and explicit MCP Elicitation form approval. " +
                "Use a client that supports Elicitation.Form. Do not retry through another tool."), null);
        }

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken,
            string? name = null)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                entityName = name;
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name (or name) is required for table enable_capabilities.",
                    "Pass the table logical name or display name.");

            try
            {
                var requested = new List<Capability>();
                foreach (var cap in Capabilities)
                {
                    if (!payload.HasKey(cap.Key)) continue;
                    var elem = payload.GetJsonElement(cap.Key);
                    if (elem?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return McpToolResults.Error($"payload.{cap.Key} must be a JSON Boolean.");
                    if (!elem.Value.GetBoolean())
                        return McpToolResults.Error(
                            $"payload.{cap.Key}=false is not supported: Dataverse one-way table capabilities cannot be disabled once enabled.",
                            "Pass true only for capabilities you want to enable.");
                    requested.Add(cap);
                }

                if (requested.Count == 0)
                    return McpToolResults.Error(
                        "Specify at least one capability set to true in payload.",
                        $"Supported capabilities: {string.Join(", ", Capabilities.Select(c => c.Key))}.");

                var orgService = connection.OrgService;
                var resolvedEntity = DisplayNameFirstResolver.ResolveTableSelectors(orgService, entityName.Trim(), name, "manage_schema(resource='table', action='enable_capabilities')");
                if (!resolvedEntity.IsSuccess)
                    return McpToolResults.Error(resolvedEntity.Error);
                var logicalName = resolvedEntity.Value.LogicalName;

                string? resolvedSolutionUniqueName = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var sol = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                    if (!sol.IsSuccess)
                        return McpToolResults.Error(sol.Error);
                    resolvedSolutionUniqueName = sol.UniqueName;
                }

                EntityMetadata? Retrieve(bool includeDraft) =>
                    ((RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                    {
                        LogicalName = logicalName,
                        EntityFilters = EntityFilters.Entity,
                        RetrieveAsIfPublished = includeDraft
                    })).EntityMetadata;

                cancellationToken.ThrowIfCancellationRequested();
                var metadata = Retrieve(includeDraft: true);
                if (metadata == null)
                    return McpToolResults.Error($"Table '{logicalName}' was not found.");

                var toEnable = requested.Where(c => c.Read(metadata) != true).ToList();
                foreach (var cap in toEnable)
                {
                    if (UnsupportedReason(metadata, logicalName, cap.Key) is { } reason)
                        return McpToolResults.Error($"Cannot enable '{cap.Key}' on table '{logicalName}': {reason}.");
                }

                var originalId = metadata.MetadataId;
                var update = new EntityMetadata { LogicalName = logicalName, MetadataId = originalId };
                if (toEnable.Count > 0 && GetTablesTool.ResolveTableType(metadata) == "Virtual" &&
                    !TableMetadataUpdate.PreserveVirtualSource(update, metadata))
                    return McpToolResults.Error(TableMetadataUpdate.MissingVirtualSource(logicalName));

                var existing = requested.Except(toEnable).ToArray();
                var publishRequested = !PublishHelper.IsPublishSuppressed;
                // PublishXml scopes to the whole table, including changes outside this payload.
                var publishingTable = publishRequested && toEnable.Count > 0;
                var checkDraft = publishingTable ? Capabilities : existing;
                var publishedBefore = checkDraft.Any(c => c.Read(metadata) == true) ? Retrieve(includeDraft: false) : null;
                var pending = existing.Where(c => publishedBefore == null || c.Read(publishedBefore) != true)
                    .Select(c => c.Key).ToArray();
                var otherPending = publishingTable
                    ? PendingPublish(metadata, publishedBefore).Except(pending).ToArray()
                    : Array.Empty<string>();
                var environment = connection.EnvFolderName;
                var environmentHost = Host(connection);
                var target = Target(logicalName, environment, environmentHost, resolvedSolutionUniqueName);
                var keys = toEnable.Select(c => c.Key).ToArray();

                object Details(string status, bool? published = null, string[]? unverified = null, string? failureReason = null) => new
                {
                    action = "enable_capabilities",
                    status,
                    environment,
                    environmentHost,
                    entityName = logicalName,
                    metadataId = originalId,
                    solutionName = resolvedSolutionUniqueName,
                    capabilitiesToEnable = keys,
                    alreadyEnabled = existing.Select(c => c.Key).ToArray(),
                    pendingPublishBefore = pending,
                    otherPendingPublish = otherPending,
                    irreversible = true,
                    publishRequested,
                    published,
                    executed = published.HasValue,
                    failureReason,
                    unverified
                };

                var pendingText = pending.Length == 0 ? "" : $"\nAlready enabled in draft: {string.Join(", ", pending)}.";
                if (toEnable.Count == 0)
                    return McpToolResults.Success(
                        $"Table '{logicalName}' already has all requested capabilities enabled." + pendingText,
                        Details("no_changes"));

                var id = originalId.GetValueOrDefault();
                if (id == Guid.Empty || !logicalName.Equals(metadata.LogicalName, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"Cannot verify the identity of table '{logicalName}'.");
                var before = Describe(metadata);
                var originalType = GetTablesTool.ResolveTableType(metadata);
                var changes = string.Join("\n", toEnable.Select(c => $"• {c.Label}"));
                if (publishingTable)
                {
                    pendingText += "\nPublishing applies to the entire table, including other pending changes.";
                    if (otherPending.Length > 0)
                        pendingText += $"\nOther draft capabilities to publish: {string.Join(", ", otherPending)}.";
                }
                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would enable IRREVERSIBLE capabilities on {target}. Once enabled in Dataverse, these capabilities cannot be disabled.\n{changes}" + pendingText,
                        Details("not_executed"));

                if (askUser != null && !string.IsNullOrWhiteSpace(environmentHost) &&
                    RoleGateHelper.EnsureSystemAdministrator(orgService) is { } roleError)
                    return roleError;

                var (blocked, approval) = await ConfirmAsync(orgService, logicalName, id, keys, askUser, environmentHost, target, changes + pendingText,
                    Details("confirmation_unavailable"), cancellationToken, bypassPolicy: connection.Context.ElicitationPolicy).ConfigureAwait(false);
                if (blocked != null)
                    return blocked;

                // Snapshot values, not the mutable SDK instance. The form can stay open for minutes.
                var fresh = Retrieve(includeDraft: true);
                if (fresh?.MetadataId != id || !logicalName.Equals(fresh.LogicalName, StringComparison.OrdinalIgnoreCase) ||
                    !before.SequenceEqual(Describe(fresh)) ||
                    toEnable.Any(c => UnsupportedReason(fresh, logicalName, c.Key) != null) ||
                    GetTablesTool.ResolveTableType(fresh) != originalType ||
                    (GetTablesTool.ResolveTableType(fresh) == "Virtual" &&
                        (fresh.DataProviderId != update.DataProviderId || fresh.DataSourceId != update.DataSourceId ||
                         fresh.ExternalName != update.ExternalName || fresh.ExternalCollectionName != update.ExternalCollectionName)) ||
                    (publishingTable && before.ContainsValue(true) &&
                        !TablePublishGuard.SamePending(fresh, Retrieve(includeDraft: false), pending.Concat(otherPending))))
                    return McpToolResults.Blocked(
                        "Table or capability state changed during confirmation. No changes were made.",
                        "Inspect the table and request fresh approval.", Details("confirmation_stale"));

                var updateRequest = new UpdateEntityRequest
                {
                    Entity = update,
                    MergeLabels = true
                };
                if (!string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                    updateRequest.SolutionUniqueName = resolvedSolutionUniqueName;
                foreach (var cap in toEnable)
                    cap.Enable(updateRequest);

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.ExecuteApprovedTableChange(connection.Context, orgService, updateRequest, approval!);
                // From this point the update is committed. Never turn a failed read into a retry of the write.
                var published = false;
                var expected = requested.Select(c => c.Key).Concat(otherPending).ToArray();
                var publishMessage = publishRequested ? "Publish not completed." : "Publish skipped (publish=false).";
                try
                {
                    EntityParserHelper.InvalidateAttributeMetadata(orgService, logicalName);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (publishRequested)
                    {
                        var publishApproval = TablePublishGuard.ForChange(orgService, logicalName, id,
                            keys.Concat(pending).Concat(otherPending),
                            before.Where(pair => pair.Value == true).Select(pair => pair.Key).Concat(keys), cancellationToken);
                        published = PublishHelper.PublishApprovedTable(connection.Context, orgService, logicalName, publishApproval);
                        publishMessage = published ? "Published." : TableMetadataUpdate.PublishFailure(logicalName, connection);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    var actual = Retrieve(includeDraft: !published);
                    if (TablePublishGuard.IdentityError(actual, logicalName, id) is { } identityError)
                        return VerificationFailure(expected, identityError);

                    var unverified = Capabilities.Where(c => expected.Contains(c.Key) && c.Read(actual!) != true)
                        .Select(c => c.Key).ToArray();
                    if (unverified.Length > 0)
                        return VerificationFailure(unverified, "capability_mismatch");

                    var status = !publishRequested ? "enabled_unpublished" : published ? "enabled" : "enabled_publish_failed";
                    var summary = $"Enabled capabilities ({string.Join(", ", keys)}) on table '{logicalName}'. {publishMessage}";
                    return McpToolResults.Success(summary, Details(status, published, unverified));
                }
                catch (TablePublishGuard.BlockedException ex)
                {
                    publishMessage = ex.Message;
                    return VerificationFailure(expected, ex.Reason);
                }
                catch (Exception ex)
                {
                    return VerificationFailure(expected, TableMetadataUpdate.FailureReason(ex, cancellationToken.IsCancellationRequested));
                }

                CallToolResult VerificationFailure(string[] fields, string reason) =>
                    McpToolResults.Partial(
                        $"Table '{logicalName}' ({id}) was updated. {publishMessage} Could not verify " +
                        $"{string.Join(", ", fields)} in {(published ? "published" : "draft")} metadata. " +
                        "Inspect the table before taking further action. Do not repeat the update.",
                        Details("verification_failed", published, fields, reason));
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check payload types and retry. Call read_instruction(name='docs://schema_tools_guide', section='table_options') for the capability fields and examples.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }
    }
}
