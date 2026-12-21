#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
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
                if (effectiveAction is not ("status" or "set_org" or "set_table" or "set_column" or "delete_record_history" or "purge_logs"))
                    return McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='audit').",
                        "Valid actions: 'status' (default), 'set_org', 'set_table', 'set_column', 'delete_record_history', 'purge_logs'.");

                var tableSelector = !string.IsNullOrWhiteSpace(entityName) ? entityName.Trim() : (target ?? "").Trim();

                return effectiveAction switch
                {
                    "status" => HandleStatus(conn.OrgService, tableSelector, payload),
                    "set_org" => await HandleSetOrgAsync(conn, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "set_table" => await HandleSetTableAsync(conn, tableSelector, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "set_column" => await HandleSetColumnAsync(conn, tableSelector, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "delete_record_history" => await HandleDeleteRecordHistoryAsync(conn, target, entityName, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "purge_logs" => await HandlePurgeLogsAsync(conn, payload, askUser, cancellationToken).ConfigureAwait(false),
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
                    $"Disable organization auditing in {conn.EnvFolderName}?\nNew audit history will stop being recorded.",
                    "confirm_disable_org_audit",
                    "Yes, disable auditing",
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
                var tableLabel = meta.DisplayName?.UserLocalizedLabel?.Label;
                var tableTitle = !string.IsNullOrWhiteSpace(tableLabel) ? $"{tableLabel} ({meta.LogicalName})" : meta.LogicalName;
                var confirmError = await RequireDisableConfirmationAsync(
                    askUser,
                    $"Disable auditing on table {tableTitle} in {conn.EnvFolderName}?",
                    "confirm_disable_table_audit",
                    "Yes, disable table auditing",
                    cancellationToken,
                    conn.Context.BypassElicitation).ConfigureAwait(false);
                if (confirmError != null) return confirmError;
            }

            var change = new EntityMetadata
            {
                LogicalName = meta.LogicalName, MetadataId = meta.MetadataId,
                IsAuditEnabled = new BooleanManagedProperty(reqAudit.Value)
            };
            if (GetTablesTool.ResolveTableType(meta) == "Virtual" && !TableMetadataUpdate.PreserveVirtualSource(change, meta))
                return McpToolResults.Error(TableMetadataUpdate.MissingVirtualSource(meta.LogicalName));
            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new UpdateEntityRequest
            {
                Entity = change,
                MergeLabels = true
            });

            var published = publish && PublishHelper.PublishEntities(conn.Context, conn.OrgService, [meta.LogicalName]);

            return McpToolResults.Success($"Updated table '{meta.LogicalName}' IsAuditEnabled to {reqAudit.Value}." +
                (publish && !published ? " Publish deferred or failed. Inspect pending capabilities." : ""), new
            {
                status = "updated",
                table = meta.LogicalName,
                isAuditEnabled = reqAudit.Value,
                published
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
                var colPreview = colNames.Length <= 5
                    ? string.Join(", ", colNames)
                    : $"{string.Join(", ", colNames.Take(5))} (+{colNames.Length - 5} more)";
                var colTableLabel = meta.DisplayName?.UserLocalizedLabel?.Label;
                var colTableTitle = !string.IsNullOrWhiteSpace(colTableLabel) ? colTableLabel : meta.LogicalName;
                var confirmError = await RequireDisableConfirmationAsync(
                    askUser,
                    $"Disable auditing on {colNames.Length} column(s) of {colTableTitle} in {conn.EnvFolderName}?\n• Columns: {colPreview}",
                    "confirm_disable_column_audit",
                    "Yes, disable column auditing",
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

        private static async Task<CallToolResult> HandleDeleteRecordHistoryAsync(
            ConnectionBundle conn,
            string? target,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error(
                    "entity_name (table logical or display name) is required for audit delete_record_history.",
                    "Pass entity_name='account' and target='<record GUID>' (or payload.record_id).");

            var rawRecordId = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("record_id").Trim();
            if (!Guid.TryParse(rawRecordId, out var recordId) || recordId == Guid.Empty)
                return McpToolResults.Error(
                    "target (or payload.record_id) must be a non-empty record GUID for audit delete_record_history.");

            cancellationToken.ThrowIfCancellationRequested();

            var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_admin(audit)");
            if (!resolved.IsSuccess)
                return McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found.");
            var logicalName = resolved.Value.LogicalName;
            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var envName = conn.EnvFolderName;

            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would PERMANENTLY delete all audit change history for '{logicalName}' record {recordId:D} in '{envName}' (requires System Administrator & 2FA).",
                    new
                    {
                        action = "delete_record_history",
                        status = "not_executed",
                        dryRun = true,
                        requiresConfirmation = true,
                        entityName = logicalName,
                        recordId = recordId.ToString("D")
                    });
            }

            var gateError = CheckLiveMutationGate(conn, "manage_admin(audit, delete_record_history)");
            if (gateError != null) return gateError;

            var auditTableDisplay = resolved.Value.DisplayName?.UserLocalizedLabel?.Label;
            var auditTableLabel = !string.IsNullOrWhiteSpace(auditTableDisplay) ? auditTableDisplay : logicalName;
            var confirmMessage =
                $"Permanently delete all audit history for {auditTableLabel} ({recordId:D}) in {envName}?\n" +
                "This cannot be undone and does not go to the Recycle Bin.";
            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                confirmMessage,
                "confirmDeleteRecordAudit",
                "Yes, purge audit history",
                cancellationToken,
                conn.Context.BypassElicitation,
                requiredTextField: "confirmTableName",
                requiredTextTitle: $"Type '{logicalName}' to confirm",
                expectedTextValue: logicalName).ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting audit history for '{logicalName}' record {recordId:D}",
                    new
                    {
                        action = "delete_record_history",
                        entityName = logicalName,
                        recordId = recordId.ToString("D")
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 25, $"Deleting audit history for '{logicalName}' {recordId:D}...", cancellationToken).ConfigureAwait(false);

            OrganizationResponse? response;
            using (reporter.StartHeartbeat("Waiting for Dataverse DeleteRecordChangeHistory...", 60, 100))
            {
                response = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new DeleteRecordChangeHistoryRequest
                {
                    Target = new EntityReference(logicalName, recordId)
                });
            }

            int? deletedEntries = response is DeleteRecordChangeHistoryResponse typed
                ? typed.DeletedEntriesCount
                : (response?.Results != null && response.Results.TryGetValue("DeletedEntriesCount", out var raw) && raw is int count ? count : null);

            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted audit history for '{logicalName}' {recordId:D}.", cancellationToken).ConfigureAwait(false);

            var countText = deletedEntries.HasValue ? $" ({deletedEntries.Value} audit entry/entries removed)" : "";
            return McpToolResults.Success(
                $"Permanently deleted audit change history for '{logicalName}' record {recordId:D}{countText}.",
                new
                {
                    action = "delete_record_history",
                    status = "deleted",
                    entityName = logicalName,
                    recordId = recordId.ToString("D"),
                    deletedEntriesCount = deletedEntries
                });
        }

        private static async Task<CallToolResult> HandlePurgeLogsAsync(
            ConnectionBundle conn,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var hasDays = payload.HasKey("older_than_days");
            var hasBefore = payload.HasKey("before_date");
            if (hasDays == hasBefore)
                return McpToolResults.Error(
                    "Specify exactly one of payload.older_than_days (positive integer) or payload.before_date (ISO 8601 UTC date in the past) for audit purge_logs.",
                    "Unbounded deletion of all audit logs without a cutoff date is blocked.");

            var nowUtc = DateTime.UtcNow;
            DateTime cutoffUtc;
            if (hasDays)
            {
                var daysEl = payload.GetJsonElement("older_than_days");
                if (daysEl is not { ValueKind: JsonValueKind.Number } || !daysEl.Value.TryGetInt32(out var days) || days < 1)
                    return McpToolResults.Error("payload.older_than_days must be a positive integer (>= 1).");
                cutoffUtc = nowUtc.AddDays(-days);
            }
            else
            {
                var beforeText = payload.GetString("before_date").Trim();
                if (!DateTimeOffset.TryParse(beforeText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                    return McpToolResults.Error($"payload.before_date '{beforeText}' is not a valid ISO 8601 date.");
                cutoffUtc = parsed.UtcDateTime;
                if (cutoffUtc >= nowUtc)
                    return McpToolResults.Error("payload.before_date must be strictly in the past (UTC).");
            }

            var mode = payload.GetString("mode", "bulk_delete").Trim().ToLowerInvariant();
            if (mode is not ("bulk_delete" or "partitions"))
                return McpToolResults.Error(
                    $"Invalid payload.mode '{mode}' for audit purge_logs.",
                    "Valid values: 'bulk_delete' (default, BulkDeleteRequest on audit for all environments) or 'partitions' (DeleteAuditDataRequest by EndDate for partition-based/CMK audit cleanup).");

            var preview = payload.GetBool("preview", true);
            var jobName = payload.GetString("job_name").Trim();
            if (jobName.Length > 256)
                return McpToolResults.Error("payload.job_name must be 256 characters or fewer.");
            if (jobName.Length == 0)
                jobName = $"MCP Audit Log Purge - before {cutoffUtc:yyyy-MM-dd} UTC";

            cancellationToken.ThrowIfCancellationRequested();

            var query = new QueryExpression("audit")
            {
                ColumnSet = new ColumnSet("auditid"),
                Criteria = new FilterExpression(LogicalOperator.And)
                {
                    Conditions =
                    {
                        new ConditionExpression("createdon", ConditionOperator.LessThan, cutoffUtc)
                    }
                }
            };

            var countQuery = new QueryExpression("audit")
            {
                ColumnSet = new ColumnSet("auditid"),
                TopCount = 5000,
                Criteria = query.Criteria
            };
            var sampleResult = conn.OrgService.RetrieveMultiple(countQuery);
            var estimatedCount = sampleResult.Entities.Count;
            var countExceeded5000 = sampleResult.MoreRecords || estimatedCount >= 5000;
            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            var envName = conn.EnvFolderName;
            var cutoffIso = cutoffUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

            if (mode == "bulk_delete" && estimatedCount == 0 && !countExceeded5000)
            {
                return McpToolResults.Success(
                    $"No audit log rows found older than {cutoffIso}. No purge job was submitted.",
                    new
                    {
                        action = "purge_logs",
                        mode,
                        status = "no_matches",
                        cutoffUtc = cutoffIso,
                        estimatedCount = 0,
                        countExceeded5000 = false,
                        jobId = (Guid?)null
                    });
            }

            var countLabel = countExceeded5000 ? "5,000+" : estimatedCount.ToString(CultureInfo.InvariantCulture);
            if (preview || dryRun)
            {
                var modeNote = mode == "partitions"
                    ? " (DeleteAuditDataRequest partition purge — deletes closed partitions ending before cutoff; active partition is never deleted; requires prvDeleteAuditPartitions)"
                    : " (BulkDeleteRequest asynchronous job)";
                var summary = $"Audit log purge preview in '{envName}'{modeNote}: {countLabel} audit row(s) created before {cutoffIso}. No purge was executed.";
                var details = new
                {
                    action = "purge_logs",
                    mode,
                    status = dryRun ? "not_executed" : "preview",
                    cutoffUtc = cutoffIso,
                    estimatedCount,
                    countExceeded5000,
                    jobName = mode == "bulk_delete" ? jobName : null,
                    requiresConfirmation = true
                };
                return dryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
            }

            var gateError = CheckLiveMutationGate(conn, "manage_admin(audit, purge_logs)");
            if (gateError != null) return gateError;

            const string confirmToken = "PURGE_AUDIT_LOGS";
            var confirmMessage = mode == "partitions"
                ? $"Permanently purge closed audit partitions before {cutoffIso} (~{countLabel} rows) in {envName}?\n" +
                  "Purged audit logs cannot be recovered. The active partition is kept."
                : $"Start background job to permanently purge {countLabel} audit log row(s) before {cutoffIso} in {envName}?\n" +
                  "Purged audit logs cannot be recovered.";
            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                confirmMessage,
                "confirmPurgeAuditLogs",
                "Yes, purge audit logs",
                cancellationToken,
                conn.Context.BypassElicitation,
                requiredTextField: "confirmPhrase",
                requiredTextTitle: $"Type '{confirmToken}' to confirm",
                expectedTextValue: confirmToken).ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Purging audit logs before {cutoffIso} in '{envName}'",
                    new
                    {
                        action = "purge_logs",
                        mode,
                        cutoffUtc = cutoffIso,
                        estimatedCount,
                        countExceeded5000
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var reporter = McpProgressContext.Current;

            if (mode == "partitions")
            {
                await McpDeletePipeline.ReportStageAsync(reporter, 25, $"Executing DeleteAuditDataRequest for partitions ending before {cutoffIso}...", cancellationToken).ConfigureAwait(false);

                OrganizationResponse? partResp;
                using (reporter.StartHeartbeat("Waiting for Dataverse DeleteAuditDataRequest...", 65, 100))
                {
                    partResp = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, new DeleteAuditDataRequest
                    {
                        EndDate = cutoffUtc
                    });
                }

                int? partitionsDeleted = partResp is DeleteAuditDataResponse typedPart
                    ? typedPart.PartitionsDeleted
                    : (partResp?.Results != null && partResp.Results.TryGetValue("PartitionsDeleted", out var rawParts) && rawParts is int pCount ? pCount : null);

                await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Completed audit partition purge before {cutoffIso}.", cancellationToken).ConfigureAwait(false);

                var partsText = partitionsDeleted.HasValue ? $" ({partitionsDeleted.Value} partition(s) deleted)" : "";
                return McpToolResults.Success(
                    $"Executed DeleteAuditDataRequest for audit partitions ending before {cutoffIso}{partsText}.",
                    new
                    {
                        action = "purge_logs",
                        mode,
                        status = "deleted",
                        cutoffUtc = cutoffIso,
                        estimatedCount,
                        countExceeded5000,
                        partitionsDeleted
                    });
            }

            await McpDeletePipeline.ReportStageAsync(reporter, 25, $"Submitting Dataverse BulkDelete job to purge audit logs before {cutoffIso}...", cancellationToken).ConfigureAwait(false);

            OrganizationResponse? response;
            using (reporter.StartHeartbeat("Submitting audit log purge BulkDeleteRequest...", 65, 100))
            {
                var request = new BulkDeleteRequest
                {
                    JobName = jobName,
                    QuerySet = [query],
                    StartDateTime = DateTime.UtcNow,
                    RecurrencePattern = string.Empty,
                    SendEmailNotification = false,
                    ToRecipients = [],
                    CCRecipients = []
                };
                response = DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, request);
            }

            Guid? jobId = response is BulkDeleteResponse bulkResp
                ? bulkResp.JobId
                : (response?.Results != null && response.Results.TryGetValue("JobId", out var rawJobId) && rawJobId is Guid g ? g : null);

            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Submitted audit log purge job {(jobId.HasValue ? jobId.Value.ToString("D") : "")}.", cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Submitted asynchronous audit log purge job '{jobName}' (jobId={jobId?.ToString("D") ?? "unknown"}) targeting {countLabel} row(s) before {cutoffIso}.",
                new
                {
                    action = "purge_logs",
                    mode,
                    status = "submitted",
                    cutoffUtc = cutoffIso,
                    estimatedCount,
                    countExceeded5000,
                    jobName,
                    jobId = jobId?.ToString("D")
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

            return InteractiveConfirmation.BuildBlockedResult(outcome, "Disabling audit");
        }
    }
}
