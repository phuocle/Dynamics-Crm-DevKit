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
        private static readonly (string Key, string Label, Func<EntityMetadata, bool> IsEnabled)[] Capabilities =
        [
            ("has_notes", "Notes & Attachments (HasNotes / Timeline)", m => m.HasNotes == true),
            ("has_activities", "Activities (HasActivities)", m => m.HasActivities == true),
            ("has_feedback", "Feedback (HasFeedback)", m => m.HasFeedback == true),
            ("change_tracking", "Change Tracking (ChangeTrackingEnabled)", m => m.ChangeTrackingEnabled == true),
            ("is_bpf_enabled", "Business Process Flows (IsBusinessProcessEnabled)", m => m.IsBusinessProcessEnabled == true),
            ("is_connections_enabled", "Connections (IsConnectionsEnabled)", m => m.IsConnectionsEnabled?.Value == true),
            ("is_queues_enabled", "Queues (IsValidForQueue)", m => m.IsValidForQueue?.Value == true),
            ("is_sending_email_enabled", "Sending Email / Activity Party (IsActivityParty)", m => m.IsActivityParty == true)
        ];

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name (or name) is required for table enable_capabilities.",
                    "Pass the table logical name or display name.");

            try
            {
                var requested = new List<(string Key, string Label, Func<EntityMetadata, bool> IsEnabled)>();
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
                        "Supported capabilities: has_notes, has_activities, has_feedback, change_tracking, is_bpf_enabled, is_connections_enabled, is_queues_enabled, is_sending_email_enabled.");

                var dryRunElem = payload.GetJsonElement("dry_run");
                if (payload.HasKey("dry_run") && dryRunElem?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return McpToolResults.Error("payload.dry_run must be a JSON Boolean.");
                var dryRun = dryRunElem?.ValueKind != JsonValueKind.False;

                var orgService = connection.OrgService;
                var logicalName = entityName.Trim().ToLowerInvariant();

                string? resolvedSolutionUniqueName = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var sol = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                    if (!sol.IsSuccess)
                        return McpToolResults.Error(sol.Error);
                    resolvedSolutionUniqueName = sol.UniqueName;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var retrieveResponse = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = logicalName,
                    EntityFilters = EntityFilters.Entity
                });
                var metadata = retrieveResponse.EntityMetadata;
                if (metadata == null)
                    return McpToolResults.Error($"Table '{logicalName}' was not found.");

                var toEnable = requested.Where(c => !c.IsEnabled(metadata)).ToList();
                var alreadyEnabled = requested.Where(c => c.IsEnabled(metadata)).Select(c => c.Key).ToArray();
                var environment = connection.EnvFolderName;
                var environmentHost = connection.ConnectionInfo.ConnectedOrgUri?.Host;

                object Details(string status, bool? published = null) => new
                {
                    action = "enable_capabilities",
                    status,
                    environment,
                    environmentHost,
                    entityName = metadata.LogicalName ?? logicalName,
                    solutionName = resolvedSolutionUniqueName,
                    capabilitiesToEnable = toEnable.Select(c => c.Key).ToArray(),
                    alreadyEnabled,
                    irreversible = true,
                    published
                };

                if (toEnable.Count == 0)
                    return McpToolResults.Success(
                        $"Table '{metadata.LogicalName ?? logicalName}' already has all requested capabilities enabled.",
                        Details("no_changes"));

                var preview = dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked;
                var capListText = string.Join(", ", toEnable.Select(c => c.Label));
                if (preview)
                {
                    return McpToolResults.DryRun(
                        $"Would enable IRREVERSIBLE table capabilities on '{metadata.LogicalName ?? logicalName}' in '{environment}' ({environmentHost}): {capListText}. Once enabled in Dataverse, these capabilities cannot be disabled.",
                        Details("not_executed"));
                }

                if (askUser == null || string.IsNullOrWhiteSpace(environmentHost))
                    return McpToolResults.Error(
                        "Enabling irreversible table capabilities requires an identifiable environment and interactive MCP form confirmation.",
                        "Use payload.dry_run=true to preview, then use an MCP client with interactive form confirmation.",
                        Details("confirmation_unavailable"));

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } roleError)
                    return roleError;

                var confirmation = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    $"IRREVERSIBLE ACTION on '{environment}' ({environmentHost}):\nEnable the following one-way capabilities on table '{metadata.LogicalName ?? logicalName}':\n- {string.Join("\n- ", toEnable.Select(c => c.Label))}\n\nOnce enabled in Dataverse, these capabilities cannot be turned off.",
                    "confirmEnableTableCapabilities",
                    "Confirm enabling these irreversible table capabilities",
                    cancellationToken).ConfigureAwait(false);

                if (confirmation.Decision is ConfirmationDecision.Unavailable or ConfirmationDecision.Unsupported)
                    return McpToolResults.Error(
                        "Interactive confirmation did not complete. No metadata update was sent.",
                        "Use payload.dry_run=true to preview.",
                        Details("confirmation_unavailable"));
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                    return McpToolResults.Success(
                        "Enabling table capabilities was not confirmed. No metadata update was sent.",
                        Details("not_confirmed"));

                cancellationToken.ThrowIfCancellationRequested();
                var updateEntity = new EntityMetadata
                {
                    LogicalName = metadata.LogicalName ?? logicalName,
                    MetadataId = metadata.MetadataId
                };
                var updateRequest = new UpdateEntityRequest
                {
                    Entity = updateEntity,
                    MergeLabels = true
                };
                if (!string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                    updateRequest.SolutionUniqueName = resolvedSolutionUniqueName;

                foreach (var cap in toEnable)
                {
                    switch (cap.Key)
                    {
                        case "has_notes":
                            updateRequest.HasNotes = true;
                            break;
                        case "has_activities":
                            updateRequest.HasActivities = true;
                            break;
                        case "has_feedback":
                            updateRequest.HasFeedback = true;
                            break;
                        case "change_tracking":
                            updateEntity.ChangeTrackingEnabled = true;
                            break;
                        case "is_bpf_enabled":
                            updateEntity.IsBusinessProcessEnabled = true;
                            break;
                        case "is_connections_enabled":
                            updateEntity.IsConnectionsEnabled = new BooleanManagedProperty(true);
                            break;
                        case "is_queues_enabled":
                            updateEntity.IsValidForQueue = new BooleanManagedProperty(true);
                            break;
                        case "is_sending_email_enabled":
                            updateEntity.IsActivityParty = true;
                            break;
                    }
                }

                DataverseMutationExecutor.Execute(connection.Context, orgService, updateRequest);
                var published = PublishHelper.PublishEntity(connection.Context, orgService, metadata.LogicalName ?? logicalName);
                var status = published ? "enabled" : "enabled_publish_failed";

                return McpToolResults.Success(
                    $"Enabled capabilities ({string.Join(", ", toEnable.Select(c => c.Key))}) on table '{metadata.LogicalName ?? logicalName}'" +
                    (published ? " and published." : ", but publishing failed — call manage_admin(resource='publish')."),
                    Details(status, published));
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check payload types and retry. Read docs://schema_tools_guide.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }
    }
}
