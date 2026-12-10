#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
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
    internal static class ColumnDeleteOperation
    {
        internal const int AttributeComponentType = 2;
        internal const int RelationshipComponentType = 10;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string? entityName,
            string? columnName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken,
            Func<Task<string>>? resolveWorkspace = null)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error(
                    "entity_name is required for column delete.",
                    "Use inspect_metadata(resource='tables') to list tables.");

            try
            {
                var selector = !string.IsNullOrWhiteSpace(columnName)
                    ? columnName.Trim()
                    : payload.GetString("logical_name").Trim();
                if (string.IsNullOrWhiteSpace(selector))
                    return McpToolResults.Error(
                        "name (or payload.logical_name) is required for column delete.",
                        "Pass the exact column logical_name. Use inspect_metadata(resource='tables', name='...') to list columns.");

                cancellationToken.ThrowIfCancellationRequested();
                var orgService = connection.OrgService;

                var resolvedEntity = DisplayNameFirstResolver.ResolveEntity(
                    orgService,
                    entityName.Trim(),
                    "manage_schema(resource='column', action='delete')",
                    matchMode: EntityNameMatchMode.ExactLogicalNameFirst);
                if (!resolvedEntity.IsSuccess)
                    return McpToolResults.Error(
                        resolvedEntity.Error.Split("\r\n")[0],
                        "Use inspect_metadata(resource='tables') to list tables.");

                var entityLogical = resolvedEntity.Value.LogicalName;

                cancellationToken.ThrowIfCancellationRequested();
                var entityResponse = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityLogical,
                    EntityFilters = EntityFilters.All,
                    RetrieveAsIfPublished = true
                });
                var entityMeta = entityResponse.EntityMetadata;
                if (entityMeta == null)
                    return McpToolResults.Error($"Table '{entityLogical}' was not found.");

                var attributes = entityMeta.Attributes ?? Array.Empty<AttributeMetadata>();
                var attribute = attributes.FirstOrDefault(a =>
                        string.Equals(a.LogicalName, selector, StringComparison.OrdinalIgnoreCase))
                    ?? attributes.FirstOrDefault(a =>
                        string.Equals(a.SchemaName, selector, StringComparison.OrdinalIgnoreCase));
                if (attribute == null)
                    return McpToolResults.Error(
                        $"Column '{selector}' was not found on table '{entityLogical}'.",
                        $"Pass the exact column logical_name (fuzzy matching is disabled for deletion). Use inspect_metadata(resource='tables', name='{entityLogical}') to list columns.");

                var attributeLogical = attribute.LogicalName ?? selector.ToLowerInvariant();
                var schemaName = attribute.SchemaName;
                var displayName = attribute.DisplayName?.UserLocalizedLabel?.Label;
                var attributeType = attribute.AttributeTypeName?.Value ?? attribute.AttributeType?.ToString() ?? "Unknown";
                var metadataId = attribute.MetadataId;
                var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
                var envHost = connection.ConnectionInfo?.ConnectedOrgUri is { IsAbsoluteUri: true } orgUri ? orgUri.Host : null;
                var columnLabel = $"{entityLogical}.{attributeLogical}";

                var backingRelationships = (entityMeta.ManyToOneRelationships ?? Array.Empty<OneToManyRelationshipMetadata>())
                    .Where(r => string.Equals(r.ReferencingAttribute, attributeLogical, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var backingRelNames = backingRelationships
                    .Select(r => r.SchemaName)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var isCustomerColumn = attribute.AttributeType == AttributeTypeCode.Customer ||
                    string.Equals(attribute.AttributeTypeName?.Value, "CustomerType", StringComparison.OrdinalIgnoreCase);
                var isCustomPolymorphicLookup = attribute is LookupAttributeMetadata && !isCustomerColumn;
                var lookupTargets = GetDistinctLookupTargets(attribute, backingRelationships);

                object Details(string status, bool published = false, object? dependencyCheck = null, string[]? publishedEntities = null, string? backupPath = null, string[]? targets = null, bool? verifiedDeleted = null) => new
                {
                    action = "delete",
                    status,
                    environment = envName,
                    environmentHost = envHost,
                    entityName = entityLogical,
                    attributeName = attributeLogical,
                    logicalName = attributeLogical,
                    schemaName,
                    displayName,
                    attributeType,
                    metadataId = metadataId?.ToString("D"),
                    lookupTargets = (targets ?? lookupTargets) is { Length: > 0 } effectiveTargets ? effectiveTargets : null,
                    targetCount = (targets ?? lookupTargets) is { Length: > 0 } countedTargets ? (int?)countedTargets.Length : null,
                    associatedRelationships = backingRelNames.Length > 0 ? backingRelNames : null,
                    published,
                    publishedEntities,
                    verifiedDeleted,
                    dependencyCheck,
                    backupPath
                };

                if (!string.IsNullOrWhiteSpace(attribute.AttributeOf))
                    return McpToolResults.Error(
                        $"Column '{columnLabel}' is a system-managed companion attribute of '{attribute.AttributeOf}' and cannot be deleted directly.",
                        $"Delete parent column '{attribute.AttributeOf}' instead if it is an unmanaged custom column.",
                        Details("blocked_virtual_attribute"));

                if (attribute.IsPrimaryId == true ||
                    attribute.IsPrimaryName == true ||
                    string.Equals(attributeLogical, entityMeta.PrimaryIdAttribute, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(attributeLogical, entityMeta.PrimaryNameAttribute, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error(
                        $"Primary column '{columnLabel}' cannot be deleted.",
                        "Dataverse does not allow deleting a table's Primary ID or Primary Name column.",
                        Details("blocked_primary_column"));

                if (attribute.IsCustomAttribute == false)
                    return McpToolResults.Error(
                        $"System/standard column '{columnLabel}' cannot be deleted.",
                        "Only unmanaged custom columns can be deleted in Dataverse.",
                        Details("blocked_system_column"));

                if (attribute.IsCustomAttribute == null)
                    return McpToolResults.Error(
                        $"Could not verify that column '{columnLabel}' is a custom column. Deletion blocked.",
                        details: Details("custom_status_unknown"));

                if (attribute.IsManaged == true)
                    return McpToolResults.Error(
                        $"Managed column '{columnLabel}' cannot be deleted.",
                        "Uninstall the managed solution that owns this column instead.",
                        Details("blocked_managed"));

                if (attribute.IsManaged == null)
                    return McpToolResults.Error(
                        $"Could not verify that column '{columnLabel}' is unmanaged. Deletion blocked.",
                        details: Details("managed_status_unknown"));

                var managedBackingRel = backingRelationships.FirstOrDefault(r => r.IsManaged == true);
                if (managedBackingRel != null)
                    return McpToolResults.Error(
                        $"Column '{columnLabel}' is backed by managed relationship '{managedBackingRel.SchemaName}' and cannot be deleted.",
                        "Uninstall the managed solution that owns this relationship instead.",
                        Details("blocked_managed"));

                if (isCustomPolymorphicLookup && lookupTargets.Length > 1)
                    return McpToolResults.Error(
                        $"Polymorphic lookup column '{columnLabel}' still has {lookupTargets.Length} targets ({string.Join(", ", lookupTargets)}) and cannot be deleted directly.",
                        $"Remove extra targets one by one with manage_schema(resource='relationship', action='remove_target', entity_name='{entityLogical}', payload={{\"attribute_name\":\"{attributeLogical}\",\"referenced_entity\":\"<target>\"}}) until only 1 target remains, then retry manage_schema(resource='column', action='delete').",
                        Details("blocked_multiple_targets", targets: lookupTargets));

                if (!metadataId.HasValue || metadataId.Value == Guid.Empty)
                    return McpToolResults.Error(
                        $"Dataverse did not return a MetadataId for column '{columnLabel}'. Cannot verify deletion dependencies; deletion blocked.",
                        details: Details("metadata_id_missing"));

                var missingRelMetadata = backingRelationships.FirstOrDefault(r => !r.MetadataId.HasValue || r.MetadataId.Value == Guid.Empty);
                if (missingRelMetadata != null)
                    return McpToolResults.Error(
                        $"Dataverse did not return a MetadataId for associated relationship '{missingRelMetadata.SchemaName}' on column '{columnLabel}'. Cannot verify deletion dependencies; deletion blocked.",
                        details: Details("relationship_metadata_id_missing"));

                cancellationToken.ThrowIfCancellationRequested();
                var backingRelIds = backingRelationships
                    .Select(r => r.MetadataId!.Value)
                    .ToHashSet();

                var attrDeps = DependencyInspector.RetrieveForDelete(orgService, AttributeComponentType, metadataId.Value);
                var hasMoreDeps = attrDeps.MoreRecords;
                var blockingDepEntities = new List<Entity>();
                var seenDepKeys = new HashSet<(int?, Guid?, Guid?)>();

                void AddBlockingDependencies(IEnumerable<Entity> rows, bool excludeBackingRels, bool excludeSelfAttr)
                {
                    foreach (var row in rows)
                    {
                        var depType = row.GetAttributeValue<OptionSetValue>("dependentcomponenttype")?.Value;
                        var depObjectId = row.GetAttributeValue<Guid?>("dependentcomponentobjectid");
                        if (excludeBackingRels && depType == RelationshipComponentType && depObjectId.HasValue && backingRelIds.Contains(depObjectId.Value))
                            continue;
                        if (excludeSelfAttr && depType == AttributeComponentType && depObjectId == metadataId.Value)
                            continue;
                        var dedupeKey = (depType, depObjectId, row.Id == Guid.Empty ? (Guid?)null : row.Id);
                        if (seenDepKeys.Add(dedupeKey))
                            blockingDepEntities.Add(row);
                    }
                }

                AddBlockingDependencies(attrDeps.Entities, excludeBackingRels: true, excludeSelfAttr: true);

                foreach (var rel in backingRelationships)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var relDeps = DependencyInspector.RetrieveForDelete(orgService, RelationshipComponentType, rel.MetadataId!.Value);
                    if (relDeps.MoreRecords)
                        hasMoreDeps = true;
                    AddBlockingDependencies(relDeps.Entities, excludeBackingRels: true, excludeSelfAttr: true);
                }

                var describedDependencies = blockingDepEntities.Select(DependencyInspector.Describe).ToArray();
                var blockingAlternateKeys = (entityMeta.Keys ?? Array.Empty<EntityKeyMetadata>())
                    .Where(k => k.KeyAttributes != null &&
                                k.KeyAttributes.Any(a => string.Equals(a, attributeLogical, StringComparison.OrdinalIgnoreCase)))
                    .Select(k => k.LogicalName ?? k.SchemaName ?? "(unnamed key)")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                var dependencyCheck = new
                {
                    componentType = AttributeComponentType,
                    objectId = metadataId.Value,
                    checkedRelationshipIds = backingRelationships.Length > 0
                        ? backingRelationships.Select(r => r.MetadataId!.Value).ToArray()
                        : null,
                    count = blockingDepEntities.Count,
                    hasMore = hasMoreDeps,
                    dependencies = describedDependencies,
                    blockingAlternateKeys = blockingAlternateKeys.Length > 0 ? blockingAlternateKeys : null
                };

                if (blockingDepEntities.Count != 0 || hasMoreDeps || blockingAlternateKeys.Length != 0)
                {
                    var blockerSummary = FormatDependencySummary(blockingDepEntities, hasMoreDeps, blockingAlternateKeys);
                    return McpToolResults.Error(
                        $"Column '{columnLabel}' cannot be deleted because deletion dependencies exist ({blockerSummary}).",
                        $"Remove all dependencies first (forms, views, charts, workflows, business rules, formulas, alternate keys, subgrids, etc.), publish affected components with manage_admin(resource='publish'), then retry. " +
                        $"Use inspect_metadata(resource='impact', name='{entityLogical}', filter='{attributeLogical}') or inspect_metadata(resource='dependencies', options={{\"component_type\":2,\"object_id\":\"{metadataId.Value:D}\",\"mode\":\"for_delete\"}}) to review blockers.",
                        Details("blocked_dependencies", dependencyCheck: dependencyCheck));
                }

                var entitiesToPublish = new List<string> { entityLogical };
                foreach (var rel in backingRelationships)
                {
                    if (!string.IsNullOrWhiteSpace(rel.ReferencedEntity) &&
                        !entitiesToPublish.Contains(rel.ReferencedEntity, StringComparer.OrdinalIgnoreCase))
                    {
                        entitiesToPublish.Add(rel.ReferencedEntity);
                    }
                }
                var publishTargetLabel = entitiesToPublish.Count == 1
                    ? $"table '{entityLogical}'"
                    : $"tables {string.Join(", ", entitiesToPublish.Select(e => $"'{e}'"))}";

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    var dryDisplay = string.IsNullOrWhiteSpace(displayName) ? "" : $", display name '{displayName}'";
                    var dryRelSuffix = backingRelNames.Length > 0
                        ? $" (including associated 1:N relationship(s): {string.Join(", ", backingRelNames)})"
                        : "";
                    return McpToolResults.DryRun(
                        $"Would permanently delete custom column '{columnLabel}' (type '{attributeType}'{dryDisplay}){dryRelSuffix} and publish {publishTargetLabel}. No deletion dependencies found.",
                        Details("not_executed", dependencyCheck: dependencyCheck));
                }

                var hostSuffix = string.IsNullOrWhiteSpace(envHost) ? "" : $" ({envHost})";
                var displayLine = string.IsNullOrWhiteSpace(displayName) ? "" : $"\nDisplay Name: {displayName}";
                var schemaLine = string.IsNullOrWhiteSpace(schemaName) ? "" : $"\nSchema Name: {schemaName}";
                var relLine = backingRelNames.Length > 0
                    ? $"\nAssociated 1:N relationship(s) also deleted: {string.Join(", ", backingRelNames)}"
                    : "";
                var targetLine = lookupTargets.Length > 0
                    ? $"\nLookup Target(s) ({lookupTargets.Length}): {string.Join(", ", lookupTargets)}"
                    : "";
                var confirmMessage =
                    $"Permanently delete custom column '{columnLabel}' in '{envName}'{hostSuffix}?" +
                    $"{displayLine}{schemaLine}\n" +
                    $"Type: {attributeType}{targetLine}{relLine}\n" +
                    $"Dependencies checked (for_delete): 0 blockers found. A schema snapshot backup will be saved first.\n\n" +
                    $"IRREVERSIBLE: Deleting this column permanently removes the column definition{(backingRelNames.Length > 0 ? ", its associated 1:N relationship(s)," : "")} and ALL data stored in this column across all records in the table. Affected {publishTargetLabel} will be published afterward.\n" +
                    $"To confirm, check the box and type '{attributeLogical}' exactly.";

                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser,
                    connection.Context.BypassElicitation,
                    confirmMessage,
                    "confirmDeleteColumn",
                    $"Confirm permanent deletion of column '{columnLabel}'",
                    $"Deleting column '{columnLabel}'",
                    unavailableDetails: Details("confirmation_unavailable", dependencyCheck: dependencyCheck),
                    cancelledResult: Details("not_confirmed", dependencyCheck: dependencyCheck),
                    cancellationToken: cancellationToken,
                    treatFalseAsDeclined: true,
                    requiredTextField: "confirmColumnName",
                    requiredTextTitle: $"Type '{attributeLogical}' to confirm permanent column deletion",
                    expectedTextValue: attributeLogical).ConfigureAwait(false);
                if (blocked != null)
                    return blocked;

                cancellationToken.ThrowIfCancellationRequested();

                // Re-verify target count immediately before mutation for custom lookup columns.
                if (isCustomPolymorphicLookup)
                {
                    var recheckResponse = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                    {
                        LogicalName = entityLogical,
                        EntityFilters = EntityFilters.All,
                        RetrieveAsIfPublished = true
                    });
                    var recheckMeta = recheckResponse?.EntityMetadata;
                    if (recheckMeta != null)
                    {
                        var recheckAttr = (recheckMeta.Attributes ?? Array.Empty<AttributeMetadata>())
                            .FirstOrDefault(a => string.Equals(a.LogicalName, attributeLogical, StringComparison.OrdinalIgnoreCase));
                        var recheckRels = (recheckMeta.ManyToOneRelationships ?? Array.Empty<OneToManyRelationshipMetadata>())
                            .Where(r => string.Equals(r.ReferencingAttribute, attributeLogical, StringComparison.OrdinalIgnoreCase))
                            .ToArray();
                        if (recheckAttr != null)
                        {
                            var recheckTargets = GetDistinctLookupTargets(recheckAttr, recheckRels);
                            if (recheckTargets.Length > 1)
                                return McpToolResults.Error(
                                    $"Polymorphic lookup column '{columnLabel}' now has {recheckTargets.Length} targets ({string.Join(", ", recheckTargets)}) and cannot be deleted directly.",
                                    $"Target count changed before mutation. Remove extra targets with manage_schema(resource='relationship', action='remove_target') until only 1 target remains, then retry.",
                                    Details("blocked_multiple_targets", targets: recheckTargets));
                        }
                    }
                }

                var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
                var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                    workspace,
                    envName,
                    McpUndoPipeline.ResolveHost(orgService, envHost),
                    tool: "manage_schema",
                    resource: "column",
                    action: "delete",
                    objectId: metadataId.Value,
                    objectName: columnLabel,
                    undoSupported: false,
                    suffixWithExt: "delete.column.json",
                    data: BuildEnrichedColumnSnapshot(envName, envHost, entityLogical, attribute, backingRelNames),
                    entityLogical);

                var reporter = McpProgressContext.Current;
                await reporter.ReportAsync(10, 100, $"Deleting column '{columnLabel}'...", force: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                using (reporter.StartHeartbeat($"Deleting column '{columnLabel}'", 20, 100))
                {
                    DataverseMutationExecutor.Execute(connection.Context, orgService, new DeleteAttributeRequest
                    {
                        EntityLogicalName = entityLogical,
                        LogicalName = attributeLogical
                    });
                }

                EntityParserHelper.InvalidateAttributeMetadata(orgService, entityLogical);
                await reporter.ReportAsync(40, 100, $"Deleted column '{columnLabel}'. Publishing {publishTargetLabel}...", force: true, cancellationToken: cancellationToken).ConfigureAwait(false);

                var published = PublishHelper.PublishEntities(connection.Context, orgService, entitiesToPublish);
                if (!published)
                {
                    await reporter.ReportAsync(100, 100, $"Deleted column '{columnLabel}' (publish failed).", force: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                    return McpToolResults.Partial(
                        $"Deleted custom column '{columnLabel}', but publishing {publishTargetLabel} failed. Schema snapshot saved to '{backupPath}'. Retry with manage_admin(resource='publish', target='{string.Join(",", entitiesToPublish)}').",
                        Details("deleted_publish_failed", published: false, dependencyCheck: dependencyCheck, publishedEntities: entitiesToPublish.ToArray(), backupPath: backupPath));
                }

                var verifiedDeleted = ReadBackColumnDeleted(orgService, entityLogical, attributeLogical);
                await reporter.ReportAsync(100, 100, $"Deleted column '{columnLabel}'.", force: true, cancellationToken: cancellationToken).ConfigureAwait(false);
                return McpToolResults.Success(
                    $"Deleted custom column '{columnLabel}' (type '{attributeType}') and published {publishTargetLabel}. Schema snapshot saved to '{backupPath}'.",
                    Details("deleted", published: true, dependencyCheck: dependencyCheck, publishedEntities: entitiesToPublish.ToArray(), backupPath: backupPath, verifiedDeleted: verifiedDeleted));
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(
                    ex.Message,
                    "Check payload types and retry. Call read_instruction(name='docs://schema_tools_guide', section='column') for column usage.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static string[] GetDistinctLookupTargets(AttributeMetadata attribute, OneToManyRelationshipMetadata[] backingRelationships)
        {
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (attribute is LookupAttributeMetadata lkp && lkp.Targets != null)
            {
                foreach (var target in lkp.Targets)
                {
                    if (!string.IsNullOrWhiteSpace(target))
                        targets.Add(target);
                }
            }
            foreach (var rel in backingRelationships)
            {
                if (!string.IsNullOrWhiteSpace(rel.ReferencedEntity))
                    targets.Add(rel.ReferencedEntity);
            }
            return targets.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static bool? ReadBackColumnDeleted(IOrganizationService orgService, string entityLogical, string attributeLogical)
        {
            try
            {
                var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityLogical,
                    EntityFilters = EntityFilters.Attributes,
                    RetrieveAsIfPublished = true
                });
                var attrs = resp?.EntityMetadata?.Attributes;
                if (attrs == null) return null;
                return !attrs.Any(a => string.Equals(a.LogicalName, attributeLogical, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return null;
            }
        }

        private static string FormatDependencySummary(List<Entity> dependencies, bool hasMore, string[] blockingAlternateKeys)
        {
            var parts = new List<string>();
            if (dependencies.Count > 0)
            {
                var groups = dependencies
                    .GroupBy(ResolveDependentTypeName)
                    .OrderByDescending(g => g.Count())
                    .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(g => $"{g.Key}: {g.Count()}");
                parts.Add($"{dependencies.Count} SDK dependency(ies): {string.Join(", ", groups)}");
            }
            if (hasMore)
                parts.Add("additional dependencies truncated (hasMore=true)");
            if (blockingAlternateKeys.Length > 0)
                parts.Add($"alternate key(s): {string.Join(", ", blockingAlternateKeys)}");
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

        private static object BuildEnrichedColumnSnapshot(
            string envName,
            string? envHost,
            string entityLogical,
            AttributeMetadata attribute,
            string[] backingRelNames)
        {
            int? maxLength = null;
            int? precision = null;
            int? precisionSource = null;
            object? minValue = null;
            object? maxValue = null;
            string? format = null;
            string? dateTimeBehavior = null;
            string? autoNumberFormat = null;
            object? defaultFormValue = null;
            string? formulaDefinition = null;
            int? sourceType = attribute.SourceType;
            string[]? lookupTargets = null;
            bool? isGlobalOptionSet = null;
            string? globalOptionSetName = null;
            object[]? options = null;

            switch (attribute)
            {
                case StringAttributeMetadata s:
                    maxLength = s.MaxLength;
                    format = s.FormatName?.Value ?? s.Format?.ToString();
                    autoNumberFormat = s.AutoNumberFormat;
                    formulaDefinition = s.FormulaDefinition;
                    break;
                case MemoAttributeMetadata m:
                    maxLength = m.MaxLength;
                    format = m.FormatName?.Value ?? m.Format?.ToString();
                    break;
                case IntegerAttributeMetadata i:
                    minValue = i.MinValue;
                    maxValue = i.MaxValue;
                    format = i.Format?.ToString();
                    formulaDefinition = i.FormulaDefinition;
                    break;
                case BigIntAttributeMetadata bi:
                    minValue = bi.MinValue;
                    maxValue = bi.MaxValue;
                    break;
                case DecimalAttributeMetadata dec:
                    minValue = dec.MinValue;
                    maxValue = dec.MaxValue;
                    precision = dec.Precision;
                    formulaDefinition = dec.FormulaDefinition;
                    break;
                case DoubleAttributeMetadata dbl:
                    minValue = dbl.MinValue;
                    maxValue = dbl.MaxValue;
                    precision = dbl.Precision;
                    break;
                case MoneyAttributeMetadata mon:
                    minValue = mon.MinValue;
                    maxValue = mon.MaxValue;
                    precision = mon.Precision;
                    precisionSource = mon.PrecisionSource;
                    formulaDefinition = mon.FormulaDefinition;
                    break;
                case DateTimeAttributeMetadata dt:
                    format = dt.Format?.ToString();
                    dateTimeBehavior = dt.DateTimeBehavior?.Value;
                    formulaDefinition = dt.FormulaDefinition;
                    break;
                case LookupAttributeMetadata lkp:
                    lookupTargets = lkp.Targets;
                    break;
                case BooleanAttributeMetadata b:
                    defaultFormValue = b.DefaultValue;
                    formulaDefinition = b.FormulaDefinition;
                    if (b.OptionSet != null)
                    {
                        options =
                        [
                            new { value = b.OptionSet.TrueOption?.Value ?? 1, label = b.OptionSet.TrueOption?.Label?.UserLocalizedLabel?.Label, color = b.OptionSet.TrueOption?.Color },
                            new { value = b.OptionSet.FalseOption?.Value ?? 0, label = b.OptionSet.FalseOption?.Label?.UserLocalizedLabel?.Label, color = b.OptionSet.FalseOption?.Color }
                        ];
                    }
                    break;
                case EnumAttributeMetadata en:
                    defaultFormValue = en.DefaultFormValue;
                    if (en is PicklistAttributeMetadata pl) formulaDefinition = pl.FormulaDefinition;
                    if (en.OptionSet != null)
                    {
                        isGlobalOptionSet = en.OptionSet.IsGlobal;
                        globalOptionSetName = en.OptionSet.IsGlobal == true ? en.OptionSet.Name : null;
                        options = en.OptionSet.Options?
                            .Select(o => (object)new
                            {
                                value = o.Value,
                                label = o.Label?.UserLocalizedLabel?.Label,
                                description = o.Description?.UserLocalizedLabel?.Label,
                                color = o.Color
                            }).ToArray();
                    }
                    break;
            }

            return new
            {
                action = "delete",
                savedAtUtc = DateTimeOffset.UtcNow,
                environment = envName,
                environmentHost = envHost,
                entityName = entityLogical,
                logicalName = attribute.LogicalName,
                schemaName = attribute.SchemaName,
                displayName = attribute.DisplayName?.UserLocalizedLabel?.Label,
                description = attribute.Description?.UserLocalizedLabel?.Label,
                attributeType = attribute.AttributeTypeName?.Value ?? attribute.AttributeType?.ToString() ?? "Unknown",
                metadataId = attribute.MetadataId,
                requiredLevel = attribute.RequiredLevel?.Value.ToString(),
                isAuditEnabled = attribute.IsAuditEnabled?.Value,
                isValidForAdvancedFind = attribute.IsValidForAdvancedFind?.Value,
                isSecured = attribute.IsSecured,
                maxLength,
                precision,
                precisionSource,
                minValue,
                maxValue,
                format,
                dateTimeBehavior,
                autoNumberFormat,
                defaultFormValue,
                formulaDefinition,
                sourceType,
                lookupTargets,
                isGlobalOptionSet,
                globalOptionSetName,
                options,
                associatedRelationships = backingRelNames
            };
        }
    }
}
