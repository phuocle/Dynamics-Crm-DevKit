#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    internal static class TableDeleteOperation
    {
        internal const int TableComponentType = 1;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string? entityName,
            string? tableName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken,
            Func<Task<string>>? resolveWorkspace = null)
        {
            try
            {
                var selector = !string.IsNullOrWhiteSpace(tableName)
                    ? tableName.Trim()
                    : (!string.IsNullOrWhiteSpace(entityName)
                        ? entityName.Trim()
                        : payload.GetString("logical_name").Trim());
                if (string.IsNullOrWhiteSpace(selector))
                    return McpToolResults.Error(
                        "name (or entity_name / payload.logical_name) is required for table delete.",
                        "Pass the exact table logical_name. Use inspect_metadata(resource='tables') to list tables.");

                if (selector.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
                    return McpToolResults.Error(
                        $"Invalid table logical name '{selector}' for table delete.",
                        "Pass the exact table logical_name (fuzzy/display-name matching is disabled for table deletion). Use inspect_metadata(resource='tables') to list tables.");

                cancellationToken.ThrowIfCancellationRequested();
                var orgService = connection.OrgService;
                var requestedLogical = selector.ToLowerInvariant();

                EntityMetadata? entityMeta;
                try
                {
                    var response = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                    {
                        LogicalName = requestedLogical,
                        EntityFilters = EntityFilters.Entity | EntityFilters.Relationships,
                        RetrieveAsIfPublished = true
                    });
                    entityMeta = response.EntityMetadata;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && IsEntityNotFound(ex))
                {
                    return McpToolResults.Error(
                        $"Table '{selector}' was not found.",
                        "Pass the exact table logical_name (fuzzy matching is disabled for table deletion). Use inspect_metadata(resource='tables') to list tables.");
                }

                if (entityMeta == null ||
                    (!string.Equals(entityMeta.LogicalName, selector, StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(entityMeta.SchemaName, selector, StringComparison.OrdinalIgnoreCase)))
                {
                    return McpToolResults.Error(
                        $"Table '{selector}' was not found.",
                        "Pass the exact table logical_name (fuzzy matching is disabled for table deletion). Use inspect_metadata(resource='tables') to list tables.");
                }

                var entityLogical = entityMeta.LogicalName ?? requestedLogical;
                var schemaName = entityMeta.SchemaName;
                var displayName = entityMeta.DisplayName?.UserLocalizedLabel?.Label;
                var metadataId = entityMeta.MetadataId;
                var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
                var envHost = connection.ConnectionInfo?.ConnectedOrgUri is { IsAbsoluteUri: true } orgUri ? orgUri.Host : null;

                object Details(string status, long? estimatedRecordCount = null, object? dependencyCheck = null, string[]? intersectRelationships = null, string? backupPath = null) => new
                {
                    action = "delete",
                    status,
                    environment = envName,
                    environmentHost = envHost,
                    entityName = entityLogical,
                    logicalName = entityLogical,
                    schemaName,
                    displayName,
                    metadataId = metadataId?.ToString("D"),
                    isCustomEntity = entityMeta.IsCustomEntity,
                    isManaged = entityMeta.IsManaged,
                    isIntersect = entityMeta.IsIntersect,
                    estimatedRecordCount,
                    dependencyCheck,
                    intersectRelationships,
                    backupPath
                };

                // Fast-fail non-deletable tables BEFORE any dependency query, record count, DryRun preview, or Elicitation.
                if (entityMeta.IsCustomEntity == false || ProtectedSystemTables.MatchLogicalName(entityLogical) != null)
                    return McpToolResults.Error(
                        $"System/standard table '{entityLogical}' cannot be deleted.",
                        "Only unmanaged custom tables can be deleted in Dataverse.",
                        Details("blocked_system_table"));

                if (entityMeta.IsManaged == true)
                    return McpToolResults.Error(
                        $"Managed table '{entityLogical}' cannot be deleted.",
                        "Only unmanaged custom tables can be deleted. Uninstall the managed solution that owns this table instead.",
                        Details("blocked_managed"));

                if (entityMeta.IsCustomEntity == null)
                    return McpToolResults.Error(
                        $"Could not verify that table '{entityLogical}' is a custom table. Deletion blocked.",
                        details: Details("custom_status_unknown"));

                if (entityMeta.IsManaged == null)
                    return McpToolResults.Error(
                        $"Could not verify that table '{entityLogical}' is unmanaged. Deletion blocked.",
                        details: Details("managed_status_unknown"));

                if (entityMeta.IsIntersect == true)
                {
                    var nnNames = (entityMeta.ManyToManyRelationships ?? Array.Empty<ManyToManyRelationshipMetadata>())
                        .Where(r => string.Equals(r.IntersectEntityName, entityLogical, StringComparison.OrdinalIgnoreCase))
                        .Select(r => r.SchemaName)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    var nnHint = nnNames.Length > 0
                        ? $"Delete the associated N:N relationship via manage_schema(resource='relationship', action='delete', name='{nnNames[0]}') instead."
                        : "Delete the associated N:N relationship via manage_schema(resource='relationship', action='delete') instead.";
                    return McpToolResults.Error(
                        $"Intersect (N:N) table '{entityLogical}' cannot be deleted directly.",
                        nnHint,
                        Details("blocked_intersect_table", intersectRelationships: nnNames.Length > 0 ? nnNames : null));
                }

                if (!metadataId.HasValue || metadataId.Value == Guid.Empty)
                    return McpToolResults.Error(
                        $"Dataverse did not return a MetadataId for table '{entityLogical}'. Cannot verify deletion dependencies; deletion blocked.",
                        details: Details("metadata_id_missing"));

                // Mandatory dependency check (ComponentType = 1: Entity) — must have zero blockers.
                cancellationToken.ThrowIfCancellationRequested();
                var dependencies = DependencyInspector.RetrieveForDelete(orgService, TableComponentType, metadataId.Value);
                var describedDependencies = dependencies.Entities.Select(DependencyInspector.Describe).ToArray();
                var dependencyCheck = new
                {
                    componentType = TableComponentType,
                    objectId = metadataId.Value,
                    count = dependencies.Entities.Count,
                    hasMore = dependencies.MoreRecords,
                    dependencies = describedDependencies
                };

                if (dependencies.Entities.Count != 0 || dependencies.MoreRecords)
                {
                    var blockerSummary = FormatDependencySummary(dependencies);
                    return McpToolResults.Error(
                        $"Table '{entityLogical}' cannot be deleted because deletion dependencies exist ({blockerSummary}).",
                        $"Remove all dependencies first (relationships with other tables, model-driven apps/sitemaps, forms/subgrids, views, charts, workflows/flows, plugin steps, etc.), publish affected components with manage_admin(resource='publish'), then retry. " +
                        $"Use inspect_metadata(resource='impact', name='{entityLogical}') or inspect_metadata(resource='dependencies', options={{\"component_type\":1,\"object_id\":\"{metadataId.Value:D}\",\"mode\":\"for_delete\"}}) to review blockers.",
                        Details("blocked_dependencies", dependencyCheck: dependencyCheck));
                }

                // Best-effort record count for preview and confirmation transparency (never blocks on Elastic/virtual tables).
                long? estimatedRecordCount = TryGetEstimatedRecordCount(orgService, entityLogical);

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    var dryDisplay = string.IsNullOrWhiteSpace(displayName) ? "" : $" ('{displayName}')";
                    var countSuffix = estimatedRecordCount.HasValue
                        ? $" and all ~{estimatedRecordCount.Value} stored record(s)"
                        : " and all stored records";
                    return McpToolResults.DryRun(
                        $"Would permanently delete unmanaged custom table '{entityLogical}'{dryDisplay}{countSuffix}. No deletion dependencies found.",
                        Details("not_executed", estimatedRecordCount, dependencyCheck));
                }

                var hostSuffix = string.IsNullOrWhiteSpace(envHost) ? "" : $" ({envHost})";
                var displayLine = string.IsNullOrWhiteSpace(displayName) ? "" : $"\nDisplay Name: {displayName}";
                var schemaLine = string.IsNullOrWhiteSpace(schemaName) ? "" : $"\nSchema Name: {schemaName}";
                var recordCountLine = estimatedRecordCount.HasValue
                    ? $"\nEstimated records to be permanently destroyed: {estimatedRecordCount.Value}"
                    : "";
                var confirmMessage =
                    $"Permanently delete unmanaged custom table '{entityLogical}' in '{envName}'{hostSuffix}?" +
                    $"{displayLine}{schemaLine}{recordCountLine}\n" +
                    "Dependencies checked (for_delete): 0 blockers found.\n\n" +
                    $"IRREVERSIBLE: Deleting this table permanently destroys the entire table schema, all columns, forms, views, charts, and ALL records stored in '{entityLogical}' (not recoverable from Recycle Bin).\n" +
                    $"Type '{entityLogical}' in the confirmation form to confirm.";

                var confirmation = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    confirmMessage,
                    "confirmDeleteTable",
                    $"Confirm permanent deletion of table '{entityLogical}'",
                    cancellationToken,
                    connection.Context.BypassElicitation,
                    requiredTextField: "confirmTableName",
                    requiredTextTitle: $"Type '{entityLogical}' to confirm permanent table deletion",
                    expectedTextValue: entityLogical).ConfigureAwait(false);

                if (confirmation.Decision != ConfirmationDecision.Accepted)
                {
                    var blockedDetails = confirmation.Decision is ConfirmationDecision.Declined or ConfirmationDecision.Cancelled or ConfirmationDecision.TextMismatch
                        ? Details("not_confirmed", estimatedRecordCount, dependencyCheck)
                        : Details("confirmation_unavailable", estimatedRecordCount, dependencyCheck);
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Deleting table '{entityLogical}'",
                        blockedDetails);
                }

                cancellationToken.ThrowIfCancellationRequested();
                var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
                var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                    workspace,
                    envName,
                    McpUndoPipeline.ResolveHost(orgService, envHost),
                    tool: "manage_schema",
                    resource: "table",
                    action: "delete",
                    objectId: metadataId.Value,
                    objectName: entityLogical,
                    undoSupported: false,
                    suffixWithExt: "delete.table.json",
                    data: BuildEnrichedTableSnapshot(envName, envHost, entityLogical, schemaName, displayName, entityMeta, estimatedRecordCount));

                var reporter = McpProgressContext.Current;
                await reporter.ReportAsync(10, 100, $"Deleting table '{entityLogical}'...", force: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                using (reporter.StartHeartbeat($"Deleting table '{entityLogical}'", 25, 100))
                {
                    DataverseMutationExecutor.Execute(connection.Context, orgService, new DeleteEntityRequest
                    {
                        LogicalName = entityLogical
                    });
                }

                EntityParserHelper.InvalidateAttributeMetadata(orgService, entityLogical);
                await reporter.ReportAsync(65, 100, $"Deleted table '{entityLogical}'. Waiting for metadata propagation...", force: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                MetadataOperationWaitHelper.WaitAfterMutation(
                    5,
                    $"Waiting for table '{entityLogical}' deletion propagation",
                    reporter.CreateSubScope(65, 95));
                await reporter.ReportAsync(100, 100, $"Deleted table '{entityLogical}'.", force: true, cancellationToken: cancellationToken).ConfigureAwait(false);

                return McpToolResults.Success(
                    $"Deleted unmanaged custom table '{entityLogical}'{(string.IsNullOrWhiteSpace(displayName) ? "" : $" ('{displayName}')")}. Schema snapshot saved to '{backupPath}'.",
                    Details("deleted", estimatedRecordCount, dependencyCheck, backupPath: backupPath));
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(
                    ex.Message,
                    "Check payload types and retry. Call read_instruction(name='docs://schema_tools_guide', section='table') for table usage.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static long? TryGetEstimatedRecordCount(IOrganizationService orgService, string entityLogical)
        {
            try
            {
                var response = (RetrieveTotalRecordCountResponse)DataverseMutationExecutor.ExecuteReadOnly(
                    orgService,
                    new RetrieveTotalRecordCountRequest { EntityNames = [entityLogical] });
                return response.EntityRecordCountCollection != null &&
                       response.EntityRecordCountCollection.TryGetValue(entityLogical, out var count)
                    ? count
                    : null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsEntityNotFound(Exception ex)
        {
            var msg = ex.Message ?? "";
            return msg.Contains("Could not find an entity with name", StringComparison.OrdinalIgnoreCase) ||
                   (msg.Contains("with a Name =", StringComparison.OrdinalIgnoreCase) &&
                    msg.Contains("was not found", StringComparison.OrdinalIgnoreCase)) ||
                   msg.Contains("0x80040217", StringComparison.OrdinalIgnoreCase);
        }

        private static string FormatDependencySummary(EntityCollection dependencies)
        {
            var parts = new List<string>();
            if (dependencies.Entities.Count > 0)
            {
                var groups = dependencies.Entities
                    .GroupBy(ResolveDependentTypeName)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(g => $"{g.Key}: {g.Count()}");
                parts.Add($"{dependencies.Entities.Count} SDK dependency(ies): {string.Join(", ", groups)}");
            }
            if (dependencies.MoreRecords)
                parts.Add("additional dependencies truncated (hasMore=true)");
            return string.Join("; ", parts);
        }

        private static string ResolveDependentTypeName(Entity row)
        {
            const string attr = "dependentcomponenttype";
            if (row.FormattedValues.TryGetValue(attr, out var formatted) && !string.IsNullOrWhiteSpace(formatted))
                return formatted;
            var code = row.GetAttributeValue<OptionSetValue>(attr)?.Value;
            if (code is int typeCode)
                return SolutionComponentDefinitions.FixedTypeNames.GetValueOrDefault(typeCode) ?? $"Type {typeCode}";
            return "Unknown";
        }

        private static object BuildEnrichedTableSnapshot(
            string envName,
            string? envHost,
            string entityLogical,
            string? schemaName,
            string? displayName,
            EntityMetadata entityMeta,
            long? estimatedRecordCount)
        {
            var customColumns = (entityMeta.Attributes ?? Array.Empty<AttributeMetadata>())
                .Where(a => a.IsCustomAttribute == true && string.IsNullOrWhiteSpace(a.AttributeOf))
                .OrderBy(a => a.LogicalName, StringComparer.OrdinalIgnoreCase)
                .Select(a => new
                {
                    logicalName = a.LogicalName,
                    schemaName = a.SchemaName,
                    displayName = a.DisplayName?.UserLocalizedLabel?.Label,
                    attributeType = a.AttributeTypeName?.Value ?? a.AttributeType?.ToString() ?? "Unknown",
                    requiredLevel = a.RequiredLevel?.Value.ToString()
                })
                .ToArray();

            var alternateKeys = (entityMeta.Keys ?? Array.Empty<EntityKeyMetadata>())
                .OrderBy(k => k.LogicalName, StringComparer.OrdinalIgnoreCase)
                .Select(k => new
                {
                    logicalName = k.LogicalName,
                    schemaName = k.SchemaName,
                    displayName = k.DisplayName?.UserLocalizedLabel?.Label,
                    keyAttributes = k.KeyAttributes
                })
                .ToArray();

            var customRelationships = new List<object>();
            foreach (var r in (entityMeta.OneToManyRelationships ?? Array.Empty<OneToManyRelationshipMetadata>()).Where(x => x.IsCustomRelationship == true))
            {
                customRelationships.Add(new { schemaName = r.SchemaName, relationshipType = "1:N", referencedEntity = r.ReferencedEntity, referencingEntity = r.ReferencingEntity, referencingAttribute = r.ReferencingAttribute });
            }
            foreach (var r in (entityMeta.ManyToOneRelationships ?? Array.Empty<OneToManyRelationshipMetadata>()).Where(x => x.IsCustomRelationship == true))
            {
                customRelationships.Add(new { schemaName = r.SchemaName, relationshipType = "N:1", referencedEntity = r.ReferencedEntity, referencingEntity = r.ReferencingEntity, referencingAttribute = r.ReferencingAttribute });
            }
            foreach (var r in (entityMeta.ManyToManyRelationships ?? Array.Empty<ManyToManyRelationshipMetadata>()).Where(x => x.IsCustomRelationship == true))
            {
                customRelationships.Add(new { schemaName = r.SchemaName, relationshipType = "N:N", entity1 = r.Entity1LogicalName, entity2 = r.Entity2LogicalName, intersectEntityName = r.IntersectEntityName });
            }

            return new
            {
                action = "delete",
                savedAtUtc = DateTimeOffset.UtcNow,
                environment = envName,
                environmentHost = envHost,
                logicalName = entityLogical,
                schemaName,
                displayName,
                description = entityMeta.Description?.UserLocalizedLabel?.Label,
                metadataId = entityMeta.MetadataId,
                ownershipType = entityMeta.OwnershipType?.ToString(),
                primaryIdAttribute = entityMeta.PrimaryIdAttribute,
                primaryNameAttribute = entityMeta.PrimaryNameAttribute,
                estimatedRecordCount,
                customColumns,
                alternateKeys,
                customRelationships
            };
        }
    }
}
