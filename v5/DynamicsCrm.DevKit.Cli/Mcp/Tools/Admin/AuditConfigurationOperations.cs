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
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class AuditConfigurationOperations
    {
        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "status" : action.Trim().ToLowerInvariant();
                if (effectiveAction is not ("status" or "set_org" or "set_table" or "set_column"))
                    return McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='audit').",
                        "Valid actions: 'status' (default), 'set_org', 'set_table', 'set_column'.");

                var tableSelector = !string.IsNullOrWhiteSpace(entityName) ? entityName.Trim() : (target ?? "").Trim();

                return effectiveAction switch
                {
                    "status" => HandleStatus(conn.OrgService, tableSelector, payload),
                    "set_org" => await HandleSetOrgAsync(conn, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "set_table" => await HandleSetTableAsync(conn, tableSelector, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "set_column" => await HandleSetColumnAsync(conn, tableSelector, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error($"Unsupported audit action '{effectiveAction}'.")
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

        private static CallToolResult HandleStatus(IOrganizationService orgService, string tableSelector, McpPayload payload)
        {
            var org = ReadOrganization(orgService);
            var orgAuditEnabled = org?.GetAttributeValue<bool?>("isauditenabled") ?? false;
            var userAccessAudit = org?.GetAttributeValue<bool?>("isuseraccessauditenabled") ?? false;
            var retentionDays = org?.GetAttributeValue<int?>("auditretentionperiodv2");

            if (!string.IsNullOrWhiteSpace(tableSelector))
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, tableSelector, "manage_admin(audit)");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{tableSelector}' not found.");

                var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = resolved.Value.LogicalName,
                    EntityFilters = EntityFilters.Attributes,
                    RetrieveAsIfPublished = true
                });
                var meta = resp.EntityMetadata;
                var auditedColumns = (meta.Attributes ?? Array.Empty<AttributeMetadata>())
                    .Where(a => a.IsAuditEnabled?.Value == true)
                    .OrderBy(a => a.LogicalName, StringComparer.OrdinalIgnoreCase)
                    .Select(a => new
                    {
                        logicalName = a.LogicalName,
                        displayName = a.DisplayName?.UserLocalizedLabel?.Label,
                        canBeChanged = a.IsAuditEnabled?.CanBeChanged ?? true
                    })
                    .ToArray();

                var summary = $"Audit status for '{meta.LogicalName}': orgAudit={orgAuditEnabled}, tableAudit={meta.IsAuditEnabled?.Value ?? false}, auditedColumns={auditedColumns.Length}.";
                return McpToolResults.Success(summary, new
                {
                    action = "status",
                    organization = new { isAuditEnabled = orgAuditEnabled, isUserAccessAuditEnabled = userAccessAudit, retentionDays },
                    table = new
                    {
                        logicalName = meta.LogicalName,
                        displayName = meta.DisplayName?.UserLocalizedLabel?.Label,
                        isAuditEnabled = meta.IsAuditEnabled?.Value ?? false,
                        canBeChanged = meta.IsAuditEnabled?.CanBeChanged ?? true,
                        auditedColumnCount = auditedColumns.Length,
                        auditedColumns
                    }
                });
            }

            var customOnly = payload.GetBool("custom_only", false);
            var allResp = (RetrieveAllEntitiesResponse)orgService.Execute(new RetrieveAllEntitiesRequest
            {
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            var auditedTables = (allResp.EntityMetadata ?? Array.Empty<EntityMetadata>())
                .Where(e => e.IsAuditEnabled?.Value == true && (!customOnly || e.IsCustomEntity == true))
                .OrderBy(e => e.LogicalName, StringComparer.OrdinalIgnoreCase)
                .Select(e => new
                {
                    logicalName = e.LogicalName,
                    displayName = e.DisplayName?.UserLocalizedLabel?.Label,
                    isCustomEntity = e.IsCustomEntity ?? false
                })
                .ToArray();

            var orgSummary = $"Org audit status: isAuditEnabled={orgAuditEnabled}, isUserAccessAuditEnabled={userAccessAudit}, auditedTables={auditedTables.Length}.";
            return McpToolResults.Success(orgSummary, new
            {
                action = "status",
                organization = new { isAuditEnabled = orgAuditEnabled, isUserAccessAuditEnabled = userAccessAudit, retentionDays },
                customOnly,
                auditedTableCount = auditedTables.Length,
                auditedTables
            });
        }

        private static async Task<CallToolResult> HandleSetOrgAsync(
            ConnectionBundle conn,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var reqAudit = GetNullableBool(payload, "is_audit_enabled");
            var reqUserAccess = GetNullableBool(payload, "is_user_access_audit_enabled");
            if (reqAudit == null && reqUserAccess == null)
                return McpToolResults.Error("Provide at least one of payload.is_audit_enabled or payload.is_user_access_audit_enabled (boolean).");

            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var org = ReadOrganization(conn.OrgService);
            if (org == null)
                return McpToolResults.Error("Could not read organization record.");

            var curAudit = org.GetAttributeValue<bool?>("isauditenabled") ?? false;
            var curUserAccess = org.GetAttributeValue<bool?>("isuseraccessauditenabled") ?? false;

            var auditChanges = reqAudit.HasValue && reqAudit.Value != curAudit;
            var userAccessChanges = reqUserAccess.HasValue && reqUserAccess.Value != curUserAccess;
            if (!auditChanges && !userAccessChanges)
            {
                return McpToolResults.Success("No changes required: organization audit settings already match requested values.", new
                {
                    status = "no_changes",
                    isAuditEnabled = curAudit,
                    isUserAccessAuditEnabled = curUserAccess
                });
            }

            var isDisabling = (auditChanges && reqAudit == false) || (userAccessChanges && reqUserAccess == false);
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would update organization audit settings{(isDisabling ? " (DISABLING AUDIT — requires MCP Elicitation)" : "")}.",
                    new
                    {
                        status = "not_executed",
                        dryRun = true,
                        requiresConfirmation = isDisabling,
                        current = new { isAuditEnabled = curAudit, isUserAccessAuditEnabled = curUserAccess },
                        requested = new { isAuditEnabled = reqAudit ?? curAudit, isUserAccessAuditEnabled = reqUserAccess ?? curUserAccess }
                    });
            }

            var gateError = CheckLiveMutationGate(conn, "manage_admin(audit, set_org)");
            if (gateError != null) return gateError;

            if (isDisabling)
            {
                var confirmError = await RequireDisableConfirmationAsync(
                    askUser,
                    $"Confirm DISABLING organization-level Dataverse auditing on '{conn.EnvFolderName}'? Audit history will stop being recorded.",
                    "confirm_disable_org_audit",
                    "Disable organization auditing",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirmError != null) return confirmError;
            }

            var update = new Entity("organization", org.Id);
            if (auditChanges) update["isauditenabled"] = reqAudit!.Value;
            if (userAccessChanges) update["isuseraccessauditenabled"] = reqUserAccess!.Value;
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            return McpToolResults.Success("Updated organization audit settings.", new
            {
                status = "updated",
                organizationId = org.Id,
                isAuditEnabled = reqAudit ?? curAudit,
                isUserAccessAuditEnabled = reqUserAccess ?? curUserAccess
            });
        }

        private static async Task<CallToolResult> HandleSetTableAsync(
            ConnectionBundle conn,
            string tableSelector,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(tableSelector))
                return McpToolResults.Error("entity_name or target (table logical/display name) is required for set_table.");

            var reqAudit = GetNullableBool(payload, "is_audit_enabled");
            if (reqAudit == null)
                return McpToolResults.Error("payload.is_audit_enabled (boolean) is required for set_table.");

            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var publish = payload.GetBool("publish", true);

            var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, tableSelector, "manage_admin(audit)");
            if (!resolved.IsSuccess)
                return McpToolResults.Error(resolved.Error ?? $"Table '{tableSelector}' not found.");

            var resp = (RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = resolved.Value.LogicalName,
                EntityFilters = EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            var meta = resp.EntityMetadata;
            var current = meta.IsAuditEnabled?.Value ?? false;

            if (current == reqAudit.Value)
                return McpToolResults.Success($"No changes required: table '{meta.LogicalName}' IsAuditEnabled is already {current}.",
                    new { status = "no_changes", table = meta.LogicalName, isAuditEnabled = current });

            if (meta.IsAuditEnabled?.CanBeChanged == false)
                return McpToolResults.Error($"Table '{meta.LogicalName}' does not allow changing IsAuditEnabled (CanBeChanged=false).");

            var isDisabling = !reqAudit.Value;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would set table '{meta.LogicalName}' IsAuditEnabled {current} -> {reqAudit.Value}{(isDisabling ? " (requires MCP Elicitation)" : "")}.",
                    new { status = "not_executed", dryRun = true, requiresConfirmation = isDisabling, table = meta.LogicalName, current, requested = reqAudit.Value, publish });
            }

            var gateError = CheckLiveMutationGate(conn, "manage_admin(audit, set_table)");
            if (gateError != null) return gateError;

            if (isDisabling)
            {
                var confirmError = await RequireDisableConfirmationAsync(
                    askUser,
                    $"Confirm DISABLING auditing on table '{meta.LogicalName}' in '{conn.EnvFolderName}'?",
                    "confirm_disable_table_audit",
                    $"Disable auditing on {meta.LogicalName}",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirmError != null) return confirmError;
            }

            meta.IsAuditEnabled = new BooleanManagedProperty(reqAudit.Value);
            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new UpdateEntityRequest
            {
                Entity = meta,
                MergeLabels = true
            });

            if (publish)
                PublishHelper.PublishEntities(conn.Context, conn.OrgService, [meta.LogicalName]);

            return McpToolResults.Success($"Updated table '{meta.LogicalName}' IsAuditEnabled to {reqAudit.Value}.", new
            {
                status = "updated",
                table = meta.LogicalName,
                isAuditEnabled = reqAudit.Value,
                published = publish
            });
        }

        private static async Task<CallToolResult> HandleSetColumnAsync(
            ConnectionBundle conn,
            string tableSelector,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(tableSelector))
                return McpToolResults.Error("entity_name or target (table logical/display name) is required for set_column.");

            var reqAudit = GetNullableBool(payload, "is_audit_enabled");
            if (reqAudit == null)
                return McpToolResults.Error("payload.is_audit_enabled (boolean) is required for set_column.");

            var columns = payload.GetStringArray("columns");
            if (columns == null || columns.Length == 0)
                return McpToolResults.Error("payload.columns (non-empty string array of column logical names) is required for set_column.");

            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var publish = payload.GetBool("publish", true);

            var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, tableSelector, "manage_admin(audit)");
            if (!resolved.IsSuccess)
                return McpToolResults.Error(resolved.Error ?? $"Table '{tableSelector}' not found.");

            var resp = (RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = resolved.Value.LogicalName,
                EntityFilters = EntityFilters.Attributes,
                RetrieveAsIfPublished = true
            });
            var meta = resp.EntityMetadata;
            var attrByName = (meta.Attributes ?? Array.Empty<AttributeMetadata>())
                .ToDictionary(a => a.LogicalName, StringComparer.OrdinalIgnoreCase);

            var toUpdate = new List<AttributeMetadata>();
            foreach (var col in columns.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!attrByName.TryGetValue(col, out var attr))
                    return McpToolResults.Error($"Column '{col}' was not found on table '{meta.LogicalName}'.");
                if (attr.IsAuditEnabled?.CanBeChanged == false)
                    return McpToolResults.Error($"Column '{meta.LogicalName}.{attr.LogicalName}' does not allow changing IsAuditEnabled.");
                if ((attr.IsAuditEnabled?.Value ?? false) != reqAudit.Value)
                    toUpdate.Add(attr);
            }

            if (toUpdate.Count == 0)
                return McpToolResults.Success($"No changes required: all specified column(s) on '{meta.LogicalName}' already have IsAuditEnabled={reqAudit.Value}.",
                    new { status = "no_changes", table = meta.LogicalName, isAuditEnabled = reqAudit.Value });

            var isDisabling = !reqAudit.Value;
            var colNames = toUpdate.Select(a => a.LogicalName).ToArray();
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would set IsAuditEnabled={reqAudit.Value} on {colNames.Length} column(s) of '{meta.LogicalName}'{(isDisabling ? " (requires MCP Elicitation)" : "")}.",
                    new { status = "not_executed", dryRun = true, requiresConfirmation = isDisabling, table = meta.LogicalName, columns = colNames, requested = reqAudit.Value, publish });
            }

            var gateError = CheckLiveMutationGate(conn, "manage_admin(audit, set_column)");
            if (gateError != null) return gateError;

            if (isDisabling)
            {
                var confirmError = await RequireDisableConfirmationAsync(
                    askUser,
                    $"Confirm DISABLING auditing on {colNames.Length} column(s) of '{meta.LogicalName}' ({string.Join(", ", colNames)}) in '{conn.EnvFolderName}'?",
                    "confirm_disable_column_audit",
                    $"Disable column auditing on {meta.LogicalName}",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirmError != null) return confirmError;
            }

            var reporter = toUpdate.Count > 1 ? McpProgressContext.Current : McpProgressReporter.None;
            var colScope = publish ? reporter.CreateSubScope(0, 50, 100) : reporter.CreateSubScope(0, 100, 100);
            var updatedCount = 0;
            foreach (var attr in toUpdate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attr.IsAuditEnabled = new BooleanManagedProperty(reqAudit.Value);
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new UpdateAttributeRequest
                {
                    EntityName = meta.LogicalName,
                    Attribute = attr,
                    MergeLabels = true
                });
                updatedCount++;
                if (toUpdate.Count > 1)
                    colScope.ReportStep(updatedCount, toUpdate.Count, $"Updated audit on column {updatedCount}/{toUpdate.Count} ('{attr.LogicalName}') of '{meta.LogicalName}'...");
            }

            if (publish)
                PublishHelper.PublishEntities(conn.Context, conn.OrgService, [meta.LogicalName]);

            return McpToolResults.Success($"Updated IsAuditEnabled={reqAudit.Value} on {colNames.Length} column(s) of '{meta.LogicalName}'.", new
            {
                status = "updated",
                table = meta.LogicalName,
                columns = colNames,
                isAuditEnabled = reqAudit.Value,
                published = publish
            });
        }

        private static Entity? ReadOrganization(IOrganizationService orgService)
        {
            var query = new QueryExpression("organization")
            {
                ColumnSet = new ColumnSet("organizationid", "name", "isauditenabled", "isuseraccessauditenabled", "auditretentionperiodv2"),
                TopCount = 1
            };
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static bool? GetNullableBool(McpPayload payload, string key)
        {
            if (!payload.HasKey(key)) return null;
            var el = payload.GetJsonElement(key);
            if (el?.ValueKind == JsonValueKind.True) return true;
            if (el?.ValueKind == JsonValueKind.False) return false;
            throw new ArgumentException($"payload.{key} must be a JSON Boolean.");
        }

        private static CallToolResult? CheckLiveMutationGate(ConnectionBundle conn, string operation)
        {
            conn.Context.AssertMutationAllowed(operation);
            if (!RoleGateHelper.IsSystemAdministrator(conn.OrgService))
                return McpToolResults.Error($"System Administrator role is required for {operation}.");
            return null;
        }

        private static async Task<CallToolResult?> RequireDisableConfirmationAsync(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            string message,
            string field,
            string title,
            CancellationToken cancellationToken,
            bool bypassWhenUnsupported)
        {
            var outcome = await InteractiveConfirmation.RequestAsync(askUser, message, field, title, cancellationToken, bypassWhenUnsupported).ConfigureAwait(false);
            if (outcome.Decision == ConfirmationDecision.Accepted)
                return null;

            if (outcome.Decision is ConfirmationDecision.Unsupported or ConfirmationDecision.Unavailable)
                return McpToolResults.Error(
                    $"Disabling audit requires interactive MCP Elicitation confirmation (decision: {outcome.Decision}). No changes were applied.",
                    InteractiveConfirmation.AntiWorkaroundHint,
                    new { status = "confirmation_unavailable", elicitation = outcome.Diagnostic });

            return McpToolResults.Success(
                $"Disabling audit was not confirmed (decision: {outcome.Decision}). {InteractiveConfirmation.UserCancelledNote}",
                new { status = "not_confirmed", elicitation = outcome.Diagnostic });
        }
    }
}
