using DynamicsCrm.DevKit.Shared.Services;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class GetTablesTool : McpToolBase
    {
        private readonly MetadataService _metadataService;
        private IOrganizationService _orgService;

        internal static GetTablesTool ForConnection(ConnectionBundle connection) =>
            new(connection.Metadata) { _orgService = connection.OrgService };

        internal GetTablesTool WithOrgService(IOrganizationService orgService)
        {
            _orgService = orgService;
            return this;
        }

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public GetTablesTool(MetadataService metadataService) : this(metadataService, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public GetTablesTool(MetadataService metadataService, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _metadataService = metadataService;
        }

        
        [Description(
            "Dataverse entity metadata. entity_name empty = list; set = detail (attributes, relationships, alternate keys).\n\n" +
            "WHEN TO USE:\n" +
            "- Discover entity/attribute names before building FetchXML or calling other tools\n" +
            "- Find join columns, picklist options, required fields, primary key, lookup targets\n" +
            "- Clone or copy a column (detail_level='full' required — compact/standard lack clone metadata)\n" +
            "- Inspect a formula in full detail: rawFormulaDefinition is the exact Dataverse definition. formulaDefinition is the entity:attribute clone reference.\n" +
            "- Inspect 1:N and N:1 cascade behavior, hierarchy, and associated menu settings with detail_level='full'.\n" +
            "- AI MUST use inspect_metadata(resource='tables') for entity/attribute metadata — do NOT use execute_webapi with EntityDefinitions\n\n" +
            "RELATED TOOLS:\n" +
            "- manage_schema(resource='column') → create/update columns (pass the formulaDefinition reference as formula_definition to clone)\n" +
            "- manage_schema(resource='table') → create/update tables\n" +
            "- manage_schema(resource='relationship') → create/update relationships\n" +
            "- query_data(mode='fetchxml') → query data once you know attribute names")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("Logical name → detail mode. Empty = list mode.")] string entity_name = "",
            [Description("LIST: keyword filter on entity. DETAIL: single value = prefix match on logical names; comma/pipe/semicolon-separated = word-boundary match on logical name + exact match on display name.")] string filter = "",
            [Description("LIST: custom tables only; DETAIL: custom attributes only (IsCustomAttribute=true).")] bool custom_only = false,
            [Description("LIST: include N:N intersect entities.")] bool include_intersect = false,
            [Description("LIST: comma-separated logical names. Overrides filter/custom_only.")] string names = "",
            [Description("DETAIL: 'compact' (default), 'standard', or 'full'. Full includes cascadeConfiguration, isHierarchical, and associatedMenuConfiguration for 1:N and N:1 relationships.")] string detail_level = "compact",
            [Description("LIST: maximum 1-500 entities. Default 100.")] int max_records = 100,
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = ForConnection(conn);
                return worker.get_tables(entity_name, filter, custom_only, include_intersect, names, detail_level, max_records);
            }, cancellationToken);
        }

        public Task<CallToolResult> get_tables(
            [Description("Logical name → detail mode. Empty = list mode.")] string entity_name = "",
            [Description("LIST: keyword filter on entity. DETAIL: single value = prefix match on logical names; comma/pipe/semicolon-separated = word-boundary match on logical name + exact match on display name.")] string filter = "",
            [Description("LIST: custom tables only; DETAIL: custom attributes only (IsCustomAttribute=true).")] bool custom_only = false,
            [Description("LIST: include N:N intersect entities.")] bool include_intersect = false,
            [Description("LIST: comma-separated logical names. Overrides filter/custom_only.")] string names = "",
            [Description("DETAIL: 'compact' (default), 'standard', or 'full'.")] string detail_level = "compact",
            [Description("LIST: maximum 1-500 entities. Default 100.")] int max_records = 100,
            [Description("LIST: optional table type filter ('standard', 'virtual', 'elastic', 'activity').")] string table_type = "",
            [Description("DETAIL: include 1:N, N:1, N:N relationships (default true; false omits relationships in standard/full).")] bool include_relationships = true)
            => GetTablesAsync(entity_name, filter, custom_only, include_intersect, names, detail_level, max_records, table_type, include_relationships, null);

        internal async Task<CallToolResult> GetTablesAsync(
            string entity_name = "",
            string filter = "",
            bool custom_only = false,
            bool include_intersect = false,
            string names = "",
            string detail_level = "compact",
            int max_records = 100,
            string table_type = "",
            bool include_relationships = true,
            IReadOnlyCollection<string> attribute_names = null)
        {
            try
            {
                var trimmedFilter = string.IsNullOrWhiteSpace(filter) ? "" : filter.Trim();
                var detailLevel = (detail_level ?? "compact").Trim().ToLowerInvariant();
                if (detailLevel is not ("compact" or "standard" or "full"))
                    return Error($"'{detail_level}' is not a valid detail_level.", "Valid values: compact, standard, full.");

                var tableTypeFilter = string.IsNullOrWhiteSpace(table_type) ? "" : table_type.Trim().ToLowerInvariant();
                if (!string.IsNullOrEmpty(tableTypeFilter) && tableTypeFilter is not ("standard" or "virtual" or "elastic" or "activity"))
                    return Error($"'{table_type}' is not a valid table_type.", "Valid values: standard, virtual, elastic, activity.");

                if (!string.IsNullOrWhiteSpace(entity_name))
                    return await GetEntityDetail(entity_name.Trim(), trimmedFilter, detailLevel, include_relationships, custom_only, attribute_names);

                if (max_records <= 0) max_records = 100;
                if (max_records > 500) max_records = 500;
                return await ListAllEntities(trimmedFilter, custom_only, include_intersect, names, max_records, tableTypeFilter);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private async Task<CallToolResult> GetEntityDetail(string entityName, string attributeFilter, string detailLevel,
            bool includeRelationships = true, bool customOnly = false, IReadOnlyCollection<string> attributeNames = null)
        {
            var entities = await _metadataService.GetEntitiesMetadataAsync(EntityFilters.Entity);
            var candidates = entities.Select(e => new DisplayNameFirstCandidate<EntityMetadata>
            {
                Value = e,
                DisplayName = e.DisplayName?.UserLocalizedLabel?.Label,
                LogicalName = e.LogicalName,
                SchemaName = e.SchemaName,
                Id = e.MetadataId,
                Kind = "entity",
                CanonicalName = e.LogicalName
            });
            var resolved = DisplayNameFirstResolver.Resolve(
                entityName,
                candidates,
                null,
                null,
                null,
                "entity_name");

            if (!resolved.IsSuccess)
            {
                if (resolved.Status == ResolveStatus.NotFound)
                    return Error(
                        $"'{entityName}' was not found by Display Name or Logical/Unique/Schema Name.",
                        "Use inspect_metadata(resource='tables') with no entity_name to list available tables.");
                if (resolved.Status == ResolveStatus.Ambiguous)
                {
                    var message = resolved.Error.Split("\r\n")[0];
                    var matches = resolved.Candidates.Select(c => new TableMatchEntry
                    {
                        DisplayName = c.DisplayName ?? "",
                        LogicalName = c.LogicalName ?? "",
                        SchemaName = c.SchemaName ?? ""
                    }).ToList();
                    return Error(message, "Re-call with a more specific entity_name value.", new GetTablesResult
                    {
                        Mode = "detail",
                        Count = 0,
                        EntityName = entityName,
                        TableMatches = matches
                    });
                }
                return Error(resolved.Error);
            }

            var logicalName = resolved.Value.LogicalName;
            var metadata = await _metadataService.FetchEntityMetadataAsync(logicalName);
            var exactAttributeNames = attributeNames != null
                ? new HashSet<string>(attributeNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase)
                : null;
            if (exactAttributeNames is { Count: 0 })
                exactAttributeNames = null;
            var filterInfo = ParseDetailFilter(attributeFilter);
            var usedSubstringFallback = false;
            var labelResolver = detailLevel == "full"
                ? DslOptionLabelResolver.FromEntity(metadata, name => _metadataService.FetchEntityMetadataAsync(name).GetAwaiter().GetResult())
                : null;
            var table = BuildTableDetail(metadata, filterInfo, detailLevel, includeRelationships, customOnly, out usedSubstringFallback, labelResolver, exactAttributeNames);
            // The entity catalog includes drafts. FetchEntityMetadataAsync reads published metadata.
            // Only emit draftCapabilities and pendingPublish when unpublished capability changes exist.
            var pendingPublish = TableCapabilitiesOperation.PendingPublish(resolved.Value, metadata);
            if (pendingPublish.Length > 0)
            {
                table.DraftCapabilities = TableCapabilitiesOperation.Describe(resolved.Value);
                table.PendingPublish = pendingPublish;
            }
            if (detailLevel == "full")
            {
                var pendingOptionChanges = TableOptionsHelper.PendingOptionChanges(resolved.Value, metadata);
                if (pendingOptionChanges.Length > 0)
                {
                    table.DraftTableOptions = TableOptionsHelper.BuildTableOptions(resolved.Value);
                    table.PendingOptionChanges = pendingOptionChanges;
                }
            }
            var structured = new GetTablesResult
            {
                Mode = "detail",
                EntityName = logicalName,
                Filter = string.IsNullOrWhiteSpace(attributeFilter) ? null : attributeFilter,
                DetailLevel = detailLevel,
                Count = 1,
                Table = table
            };
            var attrCount = table?.Attributes?.Count ?? 0;
            var scopeTag = customOnly ? $"detail={detailLevel}, custom_only=true" : $"detail={detailLevel}";
            var summary = attrCount > 0
                ? $"{logicalName} ({scopeTag}): {attrCount} attributes."
                : filterInfo.HasFilter
                    ? $"{logicalName} ({scopeTag}): 0 attributes matched filter '{attributeFilter}'."
                    : $"{logicalName} ({scopeTag}): 0 custom attributes.";

            if (table.PendingPublish is { Length: > 0 })
                summary += $" Draft capabilities not confirmed as published: {string.Join(", ", table.PendingPublish)}.";

            if (usedSubstringFallback && attrCount > 0)
            {
                structured.Hint = $"No attributes start with '{attributeFilter}'; showing {attrCount} substring match(es) on logical name.";
            }
            else if (attrCount == 0 && filterInfo.HasFilter)
            {
                var suggestions = FindClosestAttributeMatches(metadata.Attributes, filterInfo, 5);
                structured.Hint = suggestions.Count > 0
                    ? $"filter '{attributeFilter}' matched no attributes. Did you mean: {string.Join(", ", suggestions)}?"
                    : $"filter '{attributeFilter}' matched no attributes. Try a broader filter or omit filter to list all attributes.";
            }
            if (detailLevel == "full" && attrCount > 0 && _orgService != null)
            {
                try
                {
                    var renderers = ColumnVisualization.Read(_orgService, logicalName);
                    var byName = table.Attributes.ToDictionary(a => a.LogicalName, StringComparer.OrdinalIgnoreCase);
                    foreach (var attribute in metadata.Attributes)
                    {
                        if (attribute.MetadataId is Guid id && byName.TryGetValue(attribute.LogicalName, out var entry))
                            entry.Visualization = renderers.GetValueOrDefault(id)?.Name ?? ColumnVisualization.None;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    structured.Hint = $"{structured.Hint} Could not read column visualizations for '{logicalName}': {ex.Message}".TrimStart();
                }
            }
            if (table.TableType == "Virtual" && metadata.MetadataId is Guid tableId && tableId != Guid.Empty && _orgService != null)
            {
                try
                {
                    var events = VirtualTableEventsOperation.Find(_orgService, tableId);
                    if (events != null)
                        table.VirtualEvents = VirtualTableEventsOperation.Describe(events);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Reading the settings row needs permissions separate from table metadata.
                    structured.Hint = $"{structured.Hint} Could not read virtual_events for '{logicalName}': {ex.Message}".TrimStart();
                }
            }
            return Success(summary, structured);
        }

        private async Task<CallToolResult> ListAllEntities(string filter, bool customOnly, bool includeIntersect, string names, int maxRecords, string tableTypeFilter = "")
        {
            var entities = await _metadataService.GetEntitiesMetadataAsync(EntityFilters.Entity);
            var query = entities.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(names))
            {
                var nameSet = names
                    .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(n => n.Trim().ToLowerInvariant())
                    .Where(n => !string.IsNullOrEmpty(n))
                    .ToHashSet();
                query = query.Where(x => nameSet.Contains(x.LogicalName));
            }
            else
            {
                if (!includeIntersect)
                    query = query.Where(x => x.IsIntersect != true);

                if (customOnly)
                    query = query.Where(x => x.IsCustomEntity == true);

                if (!string.IsNullOrWhiteSpace(tableTypeFilter))
                    query = query.Where(x => ResolveTableType(x).Equals(tableTypeFilter, StringComparison.OrdinalIgnoreCase));

                if (!string.IsNullOrWhiteSpace(filter))
                {
                    var keyword = filter.Trim().ToLowerInvariant();
                    query = query.Where(x =>
                        (!string.IsNullOrWhiteSpace(x.LogicalName) && x.LogicalName.ToLowerInvariant().Contains(keyword)) ||
                        (!string.IsNullOrWhiteSpace(x.DisplayName?.UserLocalizedLabel?.Label) &&
                         x.DisplayName.UserLocalizedLabel.Label.ToLowerInvariant().Contains(keyword)));
                }
            }

            // Materialize the full match count before Take so truncation is explicit:
            // "N entities returned" alone could be misread as the complete list.
            var allMatches = query.OrderBy(x => x.LogicalName).ToList();
            var totalMatched = allMatches.Count;
            var sorted = allMatches.Take(maxRecords).ToList();
            var truncated = totalMatched > maxRecords;
            var structured = new GetTablesResult
            {
                Mode = "list",
                Filter = string.IsNullOrWhiteSpace(filter) ? null : filter,
                Count = sorted.Count,
                TotalMatched = truncated ? totalMatched : null,
                Tables = sorted.Count > 0 ? sorted.Select(BuildTableSummary).ToList() : null
            };
            var summary = truncated
                ? $"{sorted.Count} of {totalMatched} entities returned (truncated by max_records; raise max_records to see more)."
                : $"{sorted.Count} entities returned.";
            return Success(summary, structured);
        }

        private static TableSummaryEntry BuildTableSummary(EntityMetadata metadata) => new()
        {
            LogicalName = metadata.LogicalName,
            SchemaName = metadata.SchemaName,
            DisplayName = Norm(metadata.DisplayName?.UserLocalizedLabel?.Label),
            OwnershipType = Norm(metadata.OwnershipType?.ToString()),
            TableType = ResolveTableType(metadata),
            DataSourceId = NormalizeGuid(metadata.DataSourceId),
            IsCustom = metadata.IsCustomEntity == true,
            IsActivity = metadata.IsActivity == true,
            IsAuditEnabled = metadata.IsAuditEnabled?.Value == true
        };

        internal static readonly Guid ElasticDataProviderId = new("1d9bde74-9ebd-4da9-8ff5-aa74945b9f74");

        internal static string ResolveTableType(EntityMetadata metadata)
        {
            var raw = metadata?.TableType?.Trim();
            if (!string.IsNullOrEmpty(raw))
            {
                if (raw.Equals("Elastic", StringComparison.OrdinalIgnoreCase))
                    return "Elastic";
                if (raw.Equals("Virtual", StringComparison.OrdinalIgnoreCase))
                    return "Virtual";
                if (raw.Equals("Activity", StringComparison.OrdinalIgnoreCase))
                    return "Activity";
                if (!raw.Equals("Standard", StringComparison.OrdinalIgnoreCase))
                    return raw;
            }

            if (NormalizeGuid(metadata?.DataProviderId) == ElasticDataProviderId)
                return "Elastic";

            if (NormalizeGuid(metadata?.DataSourceId).HasValue || NormalizeGuid(metadata?.DataProviderId).HasValue)
                return "Virtual";

            if (metadata?.IsActivity == true)
                return "Activity";

            return "Standard";
        }

        internal static bool IsVirtualTable(EntityMetadata metadata) =>
            metadata != null &&
            string.Equals(ResolveTableType(metadata), "Virtual", StringComparison.OrdinalIgnoreCase);

        private static Guid? NormalizeGuid(Guid? value) =>
            value.HasValue && value.Value != Guid.Empty ? value.Value : null;

        private static TableDetailEntry BuildTableDetail(EntityMetadata metadata, DetailFilterInfo filterInfo, string detailLevel,
            bool includeRelationships, bool customOnly, out bool usedSubstringFallback, DslOptionLabelResolver labelResolver = null,
            HashSet<string> exactAttributeNames = null)
        {
            var summary = BuildTableSummary(metadata);
            var full = detailLevel == "full";
            var isVirtualTable = string.Equals(summary.TableType, "Virtual", StringComparison.OrdinalIgnoreCase);
            var enforceStateTransitions = metadata.EnforceStateTransitions == true;
            var matchedAttributes = FilterAttributesForOutput(metadata.Attributes, filterInfo, customOnly: customOnly, exactAttributeNames: exactAttributeNames).ToList();
            usedSubstringFallback = false;
            if (matchedAttributes.Count == 0 && exactAttributeNames == null && filterInfo.HasFilter && !filterInfo.IsMultiValue)
            {
                var substringMatches = FilterAttributesForOutput(metadata.Attributes, filterInfo, substringFallback: true, customOnly: customOnly).ToList();
                if (substringMatches.Count > 0)
                {
                    matchedAttributes = substringMatches;
                    usedSubstringFallback = true;
                }
            }
            var attributes = matchedAttributes
                .OrderBy(a => a.LogicalName)
                .Select(attribute => BuildAttributeCore(metadata.LogicalName, attribute, detailLevel, metadata.Attributes, isVirtualTable, enforceStateTransitions, labelResolver))
                .ToList();
            var emitRelationships = includeRelationships && detailLevel != "compact";
            var oneToMany = emitRelationships
                ? (metadata.OneToManyRelationships ?? [])
                    .Where(r => (!customOnly || r.IsCustomRelationship == true) && MatchesRelationshipFilter(r, filterInfo))
                    .OrderBy(r => r.ReferencingEntity)
                    .Select(r => BuildRelationship(r, full))
                    .ToList()
                : [];
            var manyToOne = emitRelationships
                ? (metadata.ManyToOneRelationships ?? [])
                    .Where(r => (!customOnly || r.IsCustomRelationship == true) && MatchesRelationshipFilter(r, filterInfo))
                    .OrderBy(r => r.ReferencedEntity)
                    .Select(r => BuildRelationship(r, full))
                    .ToList()
                : [];
            var manyToMany = emitRelationships
                ? (metadata.ManyToManyRelationships ?? [])
                    .Where(r => (!customOnly || r.IsCustomRelationship == true) && MatchesManyToManyFilter(r, filterInfo))
                    .OrderBy(r => r.IntersectEntityName)
                    .Select(r => new TableManyToManyRelationshipEntry
                    {
                        SchemaName = r.SchemaName,
                        Entity1 = r.Entity1LogicalName,
                        Entity2 = r.Entity2LogicalName,
                        IntersectEntityName = r.IntersectEntityName
                    })
                    .ToList()
                : [];
            var alternateKeys = (metadata.Keys ?? [])
                .OrderBy(k => k.SchemaName)
                .Select(k => new TableKeyEntry
                {
                    SchemaName = k.SchemaName,
                    DisplayName = Norm(k.DisplayName?.UserLocalizedLabel?.Label),
                    KeyAttributes = (k.KeyAttributes ?? []).ToList()
                })
                .ToList();

            if (full && alternateKeys.Count > 0)
            {
                var keyAttrSet = new HashSet<string>(
                    alternateKeys.SelectMany(k => k.KeyAttributes ?? Enumerable.Empty<string>()),
                    StringComparer.OrdinalIgnoreCase);
                foreach (var attrEntry in attributes)
                {
                    if (!string.IsNullOrEmpty(attrEntry.LogicalName) && keyAttrSet.Contains(attrEntry.LogicalName))
                        attrEntry.IsAlternateKey = true;
                }
            }

            var detail = new TableDetailEntry
            {
                LogicalName = summary.LogicalName,
                SchemaName = summary.SchemaName,
                DisplayName = summary.DisplayName,
                OwnershipType = summary.OwnershipType,
                TableType = summary.TableType,
                DataSourceId = summary.DataSourceId,
                DataProviderId = NormalizeGuid(metadata.DataProviderId),
                ExternalName = isVirtualTable ? Norm(metadata.ExternalName) : null,
                ExternalCollectionName = isVirtualTable ? Norm(metadata.ExternalCollectionName) : null,
                IsCustom = summary.IsCustom,
                IsActivity = summary.IsActivity,
                IsAuditEnabled = summary.IsAuditEnabled,
                Capabilities = TableCapabilitiesOperation.Describe(metadata),
                IsInteractionCentricEnabled = metadata.IsInteractionCentricEnabled == true,
                EnforceStateTransitions = metadata.EnforceStateTransitions,
                TableOptionsSource = full ? "published" : null,
                TableOptions = full ? TableOptionsHelper.BuildTableOptions(metadata) : null,
                ManagedProperties = full ? TableOptionsHelper.BuildManagedProperties(metadata) : null,
                PrimaryIdAttribute = metadata.PrimaryIdAttribute,
                PrimaryNameAttribute = metadata.PrimaryNameAttribute,
                MetadataId = NormalizeGuid(metadata.MetadataId),
                EntitySetName = Norm(metadata.EntitySetName),
                Attributes = attributes.Count > 0 ? attributes : null,
                OneToManyRelationships = oneToMany.Count > 0 ? oneToMany : null,
                ManyToOneRelationships = manyToOne.Count > 0 ? manyToOne : null,
                ManyToManyRelationships = manyToMany.Count > 0 ? manyToMany : null,
                AlternateKeys = alternateKeys.Count > 0 ? alternateKeys : null
            };

            // Apply tier-based stripping to reduce payload
            if (detailLevel == "compact")
            {
                detail.IsInteractionCentricEnabled = null;
                detail.OneToManyRelationships = null;
                detail.ManyToOneRelationships = null;
                detail.ManyToManyRelationships = null;
                detail.AlternateKeys = null;
            }
            else if (detailLevel == "standard")
            {
                detail.AlternateKeys = null;
            }

            return detail;
        }

        /// <summary>
        /// Filters attributes for output:
        /// - Excludes virtual auxiliary fields that Dataverse auto-creates for Money/Rollup columns.
        ///   These have suffixes _base (Money base-currency), _date and _state (Rollup tracking).
        ///   A field is only excluded when a matching parent field exists in the attribute set,
        ///   so user-defined columns ending in _base/_date/_state (e.g. ab_this_is_base) are kept.
        /// - Keeps ImageAttributeMetadata even when AttributeOf is set (image backing field).
        /// - Applies the optional logical-name prefix filter.
        /// </summary>
        private static IEnumerable<AttributeMetadata> FilterAttributesForOutput(
            AttributeMetadata[] attributes, DetailFilterInfo filterInfo, bool substringFallback = false, bool customOnly = false,
            HashSet<string> exactAttributeNames = null)
        {
            var logicalNames = new HashSet<string>(
                attributes.Select(a => a.LogicalName ?? ""),
                StringComparer.OrdinalIgnoreCase);

            foreach (var a in attributes)
            {
                // Drop Dataverse auto-generated auxiliary fields first (before AttributeOf/prefix
                // checks) because some of them (e.g. rollup _date/_state) may not set AttributeOf.
                if (a is not ImageAttributeMetadata
                    && IsAutoAuxiliaryField(a.LogicalName, out var parentName)
                    && logicalNames.Contains(parentName))
                {
                    continue;
                }

                // Skip other virtual fields (AttributeOf set) unless they are image backing fields.
                if (a.AttributeOf != null && a is not ImageAttributeMetadata)
                    continue;

                if (customOnly && a.IsCustomAttribute != true)
                    continue;

                if (exactAttributeNames != null)
                {
                    var matchLogical = !string.IsNullOrEmpty(a.LogicalName) && exactAttributeNames.Contains(a.LogicalName);
                    var matchSchema = !string.IsNullOrEmpty(a.SchemaName) && exactAttributeNames.Contains(a.SchemaName);
                    if (!matchLogical && !matchSchema)
                        continue;
                }

                if (filterInfo.HasFilter)
                {
                    var matched = substringFallback
                        ? (a.LogicalName ?? "").Contains(filterInfo.PrefixFilter, StringComparison.OrdinalIgnoreCase)
                        : MatchesDetailFilter(a, filterInfo);
                    if (!matched)
                        continue;
                }

                yield return a;
            }
        }

        /// <summary>
        /// Checks whether <paramref name="logicalName"/> is a Dataverse auto-generated auxiliary field
        /// (_base for Money base currency, _date / _state for Rollup last-updated/state tracking)
        /// and returns the parent field logical name via <paramref name="parentName"/>.
        /// Only matches exact suffixes; user fields like ab_this_is_base are NOT auxiliary.
        /// Comparison is case-insensitive because LogicalName is lowercase while SchemaName uses
        /// PascalCase suffix (_Date / _State) — Dataverse normalises both to lowercase logical names.
        /// </summary>
        private static bool IsAutoAuxiliaryField(string logicalName, out string parentName)
        {
            parentName = null;
            if (string.IsNullOrEmpty(logicalName)) return false;

            if (logicalName.EndsWith("_base", StringComparison.OrdinalIgnoreCase))
            {
                parentName = logicalName.Substring(0, logicalName.Length - "_base".Length);
                return true;
            }
            if (logicalName.EndsWith("_date", StringComparison.OrdinalIgnoreCase))
            {
                parentName = logicalName.Substring(0, logicalName.Length - "_date".Length);
                return true;
            }
            if (logicalName.EndsWith("_state", StringComparison.OrdinalIgnoreCase))
            {
                parentName = logicalName.Substring(0, logicalName.Length - "_state".Length);
                return true;
            }
            return false;
        }

        // ── Detail filter helpers ────────────────────────────────────────

        private sealed record DetailFilterInfo(bool HasFilter, bool IsMultiValue, string PrefixFilter, HashSet<string> ExactValues);

        private static DetailFilterInfo ParseDetailFilter(string filter)
        {
            if (string.IsNullOrEmpty(filter))
                return new(false, false, "", null);

            if (filter.IndexOfAny([',', '|', ';']) >= 0)
            {
                var values = filter.Split([',', '|', ';'], StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => v.Trim().ToLowerInvariant())
                    .Where(v => v.Length > 0)
                    .ToHashSet();
                return new(values.Count > 0, true, filter, values);
            }

            return new(true, false, filter, null);
        }

        private static bool MatchesDetailFilter(AttributeMetadata attribute, DetailFilterInfo filterInfo)
        {
            if (!filterInfo.HasFilter) return true;

            var logicalName = attribute.LogicalName ?? "";
            var schemaName = attribute.SchemaName ?? "";
            var displayName = attribute.DisplayName?.UserLocalizedLabel?.Label ?? "";

            if (filterInfo.IsMultiValue)
            {
                // Multi-value: word-boundary match on logical name, exact match on display name.
                // This lets callers use familiar fragments like "regarding" to find "regardingobjectid",
                // or "direction" to find "directioncode", without short tokens like "to" or "cc"
                // accidentally matching inside unrelated names such as "attachmentopencount" or
                // "acceptingentityid". Display name is exact-only to avoid false positives like
                // "Correlated subject changed" matching "subject".
                foreach (var value in filterInfo.ExactValues!)
                {
                    if (IsWordBoundaryMatch(logicalName, value)) return true;
                    if (displayName.Equals(value, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }

            // Single value: prefix match on logical name (e.g. "v5_" matches custom fields).
            return logicalName.StartsWith(filterInfo.PrefixFilter, StringComparison.OrdinalIgnoreCase);
        }

        private static List<string> FindClosestAttributeMatches(AttributeMetadata[] attributes, DetailFilterInfo filterInfo, int maxSuggestions)
        {
            if (attributes == null || !filterInfo.HasFilter) return [];

            var filterValues = filterInfo.IsMultiValue
                ? filterInfo.ExactValues!.ToList()
                : new List<string> { filterInfo.PrefixFilter.ToLowerInvariant() };

            var scored = attributes
                .Where(a => !string.IsNullOrEmpty(a.LogicalName))
                .Select(a =>
                {
                    var logicalName = a.LogicalName.ToLowerInvariant();
                    var schemaName = (a.SchemaName ?? "").ToLowerInvariant();
                    var displayName = (a.DisplayName?.UserLocalizedLabel?.Label ?? "").ToLowerInvariant();

                    var bestScore = filterValues.Min(value =>
                    {
                        if (logicalName.Equals(value, StringComparison.OrdinalIgnoreCase)
                            || displayName.Equals(value, StringComparison.OrdinalIgnoreCase)) return 0;
                        if (IsWordBoundaryMatch(logicalName, value)) return 1;
                        return int.MaxValue;
                    });

                    return new { a.LogicalName, Score = bestScore };
                })
                .Where(x => x.Score < int.MaxValue)
                .OrderBy(x => x.Score)
                .ThenBy(x => x.LogicalName)
                .Take(maxSuggestions)
                .Select(x => x.LogicalName)
                .ToList();

            return scored;
        }

        private static bool IsWordBoundaryMatch(string name, string value)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(value)) return false;
            if (name.Equals(value, StringComparison.OrdinalIgnoreCase)) return true;

            var lowerName = name.ToLowerInvariant();
            var lowerValue = value.ToLowerInvariant();

            for (var i = 0; i <= lowerName.Length - lowerValue.Length; i++)
            {
                if (!lowerName.Substring(i, lowerValue.Length).Equals(lowerValue, StringComparison.Ordinal))
                    continue;

                // Left boundary: start of string, after '_'/' ', or camelCase boundary (lowercase → uppercase).
                if (i > 0)
                {
                    var prev = name[i - 1];
                    var current = name[i];
                    if (prev != '_' && prev != ' ' && !(char.IsLower(prev) && char.IsUpper(current)))
                        continue;
                }

                return true;
            }

            return false;
        }

        private static bool MatchesRelationshipFilter(OneToManyRelationshipMetadata r, DetailFilterInfo filterInfo)
        {
            if (!filterInfo.HasFilter || filterInfo.IsMultiValue) return true;
            var prefix = filterInfo.PrefixFilter;
            return (!string.IsNullOrEmpty(r.SchemaName) && r.SchemaName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(r.ReferencingAttribute) && r.ReferencingAttribute.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(r.ReferencedEntity) && r.ReferencedEntity.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(r.ReferencingEntity) && r.ReferencingEntity.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        private static bool MatchesManyToManyFilter(ManyToManyRelationshipMetadata r, DetailFilterInfo filterInfo)
        {
            if (!filterInfo.HasFilter || filterInfo.IsMultiValue) return true;
            var prefix = filterInfo.PrefixFilter;
            return (!string.IsNullOrEmpty(r.SchemaName) && r.SchemaName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(r.IntersectEntityName) && r.IntersectEntityName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(r.Entity1LogicalName) && r.Entity1LogicalName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrEmpty(r.Entity2LogicalName) && r.Entity2LogicalName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        // ── Attribute building with detail-level tiers ───────────────────

        private static TableAttributeEntry BuildAttribute(string entityLogicalName, AttributeMetadata attribute, string detailLevel) =>
            BuildAttributeCore(entityLogicalName, attribute, detailLevel, null, false);

        private static TableAttributeEntry BuildAttributeCore(string entityLogicalName, AttributeMetadata attribute, string detailLevel,
            IReadOnlyList<AttributeMetadata> allEntityAttributes, bool isVirtualTable, bool enforceStateTransitions = false,
            DslOptionLabelResolver labelResolver = null)
        {
            // Compact: identity + type + required/create/update flags (the bare minimum
            // to know which fields a caller can/should set on a new record).
            if (detailLevel == "compact")
            {
                return new TableAttributeEntry
                {
                    LogicalName = attribute.LogicalName,
                    SchemaName = attribute.SchemaName,
                    Type = FormatAttributeType(attribute),
                    Required = IsAttributeRequired(attribute),
                    IsValidForCreate = attribute.IsValidForCreate == true,
                    IsValidForUpdate = attribute.IsValidForUpdate == true,
                    DisplayName = Norm(attribute.DisplayName?.UserLocalizedLabel?.Label),
                    IsPromptColumn = attribute.SourceType == 4 ? true : null,
                    ExternalName = isVirtualTable ? Norm(attribute.ExternalName) : null,
                };
            }

            // Standard and Full: build full entry first
            var entry = new TableAttributeEntry
            {
                LogicalName = attribute.LogicalName,
                SchemaName = attribute.SchemaName,
                Type = FormatAttributeType(attribute),
                Required = IsAttributeRequired(attribute),
                RequiredLevel = MapRequiredLevel(attribute.RequiredLevel?.Value),
                IsValidForCreate = attribute.IsValidForCreate == true,
                IsValidForUpdate = attribute.IsValidForUpdate == true,
                DisplayName = Norm(attribute.DisplayName?.UserLocalizedLabel?.Label),
                Description = Norm(attribute.Description?.UserLocalizedLabel?.Label),
                IsAuditEnabled = attribute.IsAuditEnabled?.Value,
                IsValidForAdvancedFind = attribute.IsValidForAdvancedFind?.Value,
                IsSecured = attribute.IsSecured,
                IsSortable = attribute.IsSortableEnabled?.Value,
                IsGlobalFilterEnabled = attribute.IsGlobalFilterEnabled?.Value,
                SourceType = ResolveSourceTypeInfo(attribute),
                IsPromptColumn = attribute.SourceType == 4 ? true : null,
                ExternalName = isVirtualTable ? Norm(attribute.ExternalName) : null
            };

            PopulateAttributeDetails(entry, attribute, enforceStateTransitions);
            if (detailLevel == "full")
                PopulateFormulaInfo(entry, entityLogicalName, attribute, allEntityAttributes, labelResolver);

            // Standard: strip full-only fields to reduce payload (keep isAuditEnabled and OptionSet color)
            if (detailLevel == "standard")
            {
                entry.Description = null;
                entry.IsValidForAdvancedFind = null;
                entry.IsSecured = null;
                entry.IsSortable = null;
                entry.IsGlobalFilterEnabled = null;
                entry.SourceType = null;
                entry.DefaultValue = null;
                entry.MinValue = null;
                entry.MaxValue = null;
                entry.Precision = null;
                entry.PrecisionSource = null;
                entry.Behavior = null;
                entry.TrueLabel = null;
                entry.FalseLabel = null;
                entry.IsGlobal = null;
                entry.GlobalOptionSetName = null;
                entry.CanStoreFullImage = null;
                entry.IsPrimaryImage = null;
                if (entry.Options != null)
                    foreach (var o in entry.Options) { o.Description = null; }
                if (entry.Options is { Count: 0 })
                    entry.Options = null;
            }

            return entry;
        }

        private static string ResolveSourceTypeInfo(AttributeMetadata attribute)
        {
            // AttributeMetadata.SourceType: 0/null = Simple, 1 = Calculated, 2 = Rollup, 3 = Power Fx, 4 = AI Prompt.
            // Dataverse sets SourceType=null on system/legacy attributes (Memo, BigInt, Lookup,
            // File, Image, State, Status, ...). Treat null the same as 0 → "Simple" so the
            // `sourceType` property is ALWAYS present for every attribute (clients/AI rely on
            // it to know whether a field is plain, formula-driven, or AI prompt-backed; missing = ambiguous).
            return attribute.SourceType switch
            {
                1 => "Calculated",
                2 => "Rollup",
                3 => "PowerFx",
                4 => "Prompt",
                0 => "Simple",
                null => "Simple",
                _ => $"SourceType{attribute.SourceType}"
            };
        }

        /// <summary>
        /// True when the attribute must be supplied to create a record.
        /// Maps both <c>SystemRequired</c> (e.g. createdon, statecode) and
        /// <c>ApplicationRequired</c> (business-required) to true. Recommended
        /// fields stay false — they're a hint, not a constraint.
        /// </summary>
        private static bool IsAttributeRequired(AttributeMetadata attribute) =>
            attribute.RequiredLevel?.Value is
                AttributeRequiredLevel.ApplicationRequired or
                AttributeRequiredLevel.SystemRequired;

        /// <summary>
        /// Maps Dataverse's <c>AttributeRequiredLevel</c> enum to a human label.
        /// SystemRequired and ApplicationRequired both surface as "Required" because
        /// AI callers only need the "is it required?" answer; callers that need
        /// the nuance should rely on the <c>required</c> boolean + the original SDK.
        /// </summary>
        private static string MapRequiredLevel(AttributeRequiredLevel? level) => level switch
        {
            AttributeRequiredLevel.ApplicationRequired => "Required",
            AttributeRequiredLevel.SystemRequired => "Required",
            AttributeRequiredLevel.Recommended => "Recommended",
            _ => null
        };

        private static void PopulateFormulaInfo(TableAttributeEntry entry, string entityLogicalName, AttributeMetadata attribute,
            IReadOnlyList<AttributeMetadata> allEntityAttributes = null, DslOptionLabelResolver labelResolver = null)
        {
            // Calculated (1), Rollup (2), Power Fx (3), and AI Prompt (4) carry a definition.
            if (attribute.SourceType is not (1 or 2 or 3 or 4))
                return;

            var rawFormula = FormulaColumnSpec.ReadDefinition(attribute);
            if (string.IsNullOrWhiteSpace(rawFormula))
                return;

            if (attribute.SourceType == 1)
            {
                var decompiled = Schema.Formula.CalculatedColumnXamlDecompiler.Decompile(rawFormula, labelResolver, entityLogicalName);
                if (!string.IsNullOrWhiteSpace(decompiled.FormulaText))
                    entry.FormulaText = decompiled.FormulaText;
            }
            else if (attribute.SourceType == 2)
            {
                var decompiled = Schema.Formula.RollupColumnXamlDecompiler.Decompile(rawFormula, labelResolver, entityLogicalName);
                if (!string.IsNullOrWhiteSpace(decompiled.FormulaText))
                    entry.FormulaText = decompiled.FormulaText;
            }
            else if (attribute.SourceType == 3)
            {
                entry.FormulaText = Schema.Formula.PowerFxFormulaFormatter.Format(rawFormula, labelResolver, entityLogicalName);
            }
            else if (attribute.SourceType == 4)
            {
                entry.FormulaText = rawFormula.Trim();
            }

            if (attribute.SourceType is 1 or 2 or 3 &&
                !string.IsNullOrWhiteSpace(entityLogicalName) &&
                !string.IsNullOrWhiteSpace(attribute.LogicalName))
            {
                entry.FormulaDependencies = FormulaReferenceHelper.ExtractDependencies(entityLogicalName, attribute, allEntityAttributes);
            }
        }

        private static void PopulateAttributeDetails(TableAttributeEntry entry, AttributeMetadata attribute, bool enforceStateTransitions = false)
        {
            switch (attribute)
            {
                case StringAttributeMetadata str:
                    entry.MaxLength = str.MaxLength;
                    entry.Format = str.FormatName?.Value;
                    entry.AutoNumberFormat = string.IsNullOrEmpty(str.AutoNumberFormat) ? null : str.AutoNumberFormat;
                    break;

                case MemoAttributeMetadata memo:
                    entry.MaxLength = memo.MaxLength;
                    entry.Format = memo.FormatName?.Value;
                    break;

                case IntegerAttributeMetadata i:
                    entry.MinValue = i.MinValue;
                    entry.MaxValue = i.MaxValue;
                    entry.Format = i.Format?.ToString();
                    break;

                case BigIntAttributeMetadata:
                    // No range constraints
                    break;

                case DecimalAttributeMetadata dec:
                    entry.MinValue = dec.MinValue != null ? (double?)dec.MinValue.Value : null;
                    entry.MaxValue = dec.MaxValue != null ? (double?)dec.MaxValue.Value : null;
                    entry.Precision = dec.Precision;
                    break;

                case DoubleAttributeMetadata dbl:
                    entry.MinValue = dbl.MinValue;
                    entry.MaxValue = dbl.MaxValue;
                    entry.Precision = dbl.Precision;
                    break;

                case MoneyAttributeMetadata money:
                    entry.MinValue = money.MinValue != null ? (double?)money.MinValue.Value : null;
                    entry.MaxValue = money.MaxValue != null ? (double?)money.MaxValue.Value : null;
                    entry.Precision = money.Precision;
                    entry.PrecisionSource = money.PrecisionSource;
                    break;

                case BooleanAttributeMetadata b:
                    entry.TrueLabel = b.OptionSet?.TrueOption?.Label?.UserLocalizedLabel?.Label;
                    entry.FalseLabel = b.OptionSet?.FalseOption?.Label?.UserLocalizedLabel?.Label;
                    // Boolean default: emitted only when DefaultValue is set (null → omitted).
                    entry.DefaultValue = b.DefaultValue.HasValue ? (object)b.DefaultValue.Value : null;
                    break;

                case DateTimeAttributeMetadata dt:
                    entry.Format = dt.Format?.ToString();
                    entry.Behavior = dt.DateTimeBehavior?.Value;
                    break;

                case LookupAttributeMetadata lookup:
                    entry.LookupTargets = (lookup.Targets ?? []).ToList();
                    break;

                case PicklistAttributeMetadata pk:
                    PopulatePicklistDetails(entry, pk.OptionSet);
                    // Picklist default (DefaultFormValue): Dataverse uses -1 as the
                    // "no default" sentinel (Maker Portal assigns it on create).
                    // Normalize -1 → null so clone comparisons don't report false diffs.
                    entry.DefaultValue = pk.DefaultFormValue.HasValue && pk.DefaultFormValue.Value != -1
                        ? (object)pk.DefaultFormValue.Value : null;
                    break;

                case MultiSelectPicklistAttributeMetadata mp:
                    PopulatePicklistDetails(entry, mp.OptionSet);
                    // MultiSelectPicklist has no user-settable default value in the
                    // Power Apps UI; Dataverse always reports -1 (no default sentinel).
                    break;

                case StatusAttributeMetadata st:
                    PopulatePicklistDetails(entry, st.OptionSet, enforceStateTransitions);
                    // Status (statuscode) is system-managed; Dataverse exposes no
                    // user-settable default value (DefaultFormValue is always null).
                    break;

                case StateAttributeMetadata sa:
                    PopulatePicklistDetails(entry, sa.OptionSet);
                    // State (statecode) is system-managed; Dataverse exposes no default
                    // value property on StateAttributeMetadata.
                    break;

                case ImageAttributeMetadata img:
                    entry.MaxLength = img.MaxSizeInKB;
                    entry.CanStoreFullImage = img.CanStoreFullImage;
                    entry.IsPrimaryImage = img.IsPrimaryImage;
                    break;

                case FileAttributeMetadata file:
                    entry.MaxLength = file.MaxSizeInKB;
                    break;
            }
        }

        private static void PopulatePicklistDetails(TableAttributeEntry entry, OptionSetMetadataBase optionSet, bool enforceStateTransitions = false)
        {
            if (optionSet is OptionSetMetadata osm && osm.Options != null)
            {
                entry.IsGlobal = osm.IsGlobal == true;
                if (osm.IsGlobal == true && !string.IsNullOrEmpty(osm.Name))
                    entry.GlobalOptionSetName = osm.Name;

                var options = osm.Options
                    .OrderBy(o => o.Value)
                    .Select(o => new ChoiceOptionItem
                    {
                        Value = o.Value ?? 0,
                        Label = o.Label?.UserLocalizedLabel?.Label ?? "",
                        Color = o.Color,
                        Description = Norm(o.Description?.UserLocalizedLabel?.Label),
                        AllowedTransitions = o is StatusOptionMetadata statusOpt
                            ? StatusTransitionHelper.ParseAllowedTransitions(statusOpt.TransitionData)
                              ?? (enforceStateTransitions ? new List<int>() : null)
                            : null
                    })
                    .ToList();
                entry.Options = options.Count > 0 ? options : null;
            }
        }

        private static TableRelationshipEntry BuildRelationship(OneToManyRelationshipMetadata relationship, bool full) => new()
        {
            SchemaName = relationship.SchemaName,
            ReferencedEntity = relationship.ReferencedEntity,
            ReferencingEntity = relationship.ReferencingEntity,
            ReferencingAttribute = relationship.ReferencingAttribute,
            IsHierarchical = full ? relationship.IsHierarchical : null,
            CascadeConfiguration = full && relationship.CascadeConfiguration is { } cascade
                ? new TableCascadeConfiguration
                {
                    Delete = cascade.Delete?.ToString(),
                    Assign = cascade.Assign?.ToString(),
                    Share = cascade.Share?.ToString(),
                    Unshare = cascade.Unshare?.ToString(),
                    Reparent = cascade.Reparent?.ToString(),
                    Merge = cascade.Merge?.ToString(),
                    Archive = cascade.Archive?.ToString(),
                    RollupView = cascade.RollupView?.ToString()
                }
                : null,
            AssociatedMenuConfiguration = full && relationship.AssociatedMenuConfiguration is { } menu
                ? new TableAssociatedMenuConfiguration
                {
                    Behavior = menu.Behavior?.ToString(),
                    Group = menu.Group?.ToString(),
                    Order = menu.Order,
                    Label = menu.Label?.UserLocalizedLabel?.Label ?? menu.Label?.LocalizedLabels?.FirstOrDefault()?.Label
                }
                : null
        };

        private static string FormatAttributeType(AttributeMetadata attribute) => attribute switch
        {
            LookupAttributeMetadata lookup => FormatLookupType(lookup),
            PicklistAttributeMetadata => "Picklist",
            StatusAttributeMetadata => "Status",
            StateAttributeMetadata => "State",
            MultiSelectPicklistAttributeMetadata => "MultiSelect",
            ImageAttributeMetadata => "Image",
            FileAttributeMetadata => "File",
            _ => attribute.AttributeType?.ToString() ?? "Unknown"
        };

        // Distinguish single Lookup vs Customer vs Polymorphic so the type string
        // matches manage_column's `attribute_type` enum and AI can clone the column
        // back without guessing. Targets detail is exposed via TableAttributeEntry.LookupTargets.
        private static string FormatLookupType(LookupAttributeMetadata lookup)
        {
            var typeName = lookup.AttributeTypeName?.Value;
            if (string.Equals(typeName, "CustomerType", StringComparison.OrdinalIgnoreCase))
                return "Customer";
            var targets = lookup.Targets ?? [];
            if (targets.Length > 1)
                return "Polymorphic";
            return "Lookup";
        }

        /// <summary>
        /// Reads the current environment-specific autonumber seed for a table's autonumber column
        /// via the read-only <c>GetAutoNumberSeed</c> message. Never calls <c>SetAutoNumberSeed</c>
        /// or creates test records.
        /// </summary>
        public async Task<CallToolResult> get_auto_number_seed(
            string entity_name,
            string attribute_name,
            string environmentLabel = null,
            string environmentHost = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(entity_name))
                    return Error(
                        "name (table logical name) is required for action='get_auto_number_seed'.",
                        "Pass top-level name='<table_logical_name>' and options.attribute_name='<column_logical_name>'.");

                if (string.IsNullOrWhiteSpace(attribute_name))
                    return Error(
                        "options.attribute_name is required for action='get_auto_number_seed'.",
                        "Pass options.attribute_name='<column_logical_name>'.");

                if (_orgService == null)
                    return Error(
                        "Organization service is unavailable for GetAutoNumberSeed.",
                        "Reconnect and retry inspect_metadata(resource='tables', options={action:'get_auto_number_seed', ...}).");

                var trimmedEntity = entity_name.Trim();
                var trimmedAttr = attribute_name.Trim();

                var entities = await _metadataService.GetEntitiesMetadataAsync(EntityFilters.Entity);
                var candidates = entities.Select(e => new DisplayNameFirstCandidate<EntityMetadata>
                {
                    Value = e,
                    DisplayName = e.DisplayName?.UserLocalizedLabel?.Label,
                    LogicalName = e.LogicalName,
                    SchemaName = e.SchemaName,
                    Id = e.MetadataId,
                    Kind = "entity",
                    CanonicalName = e.LogicalName
                });
                var resolved = DisplayNameFirstResolver.Resolve(
                    trimmedEntity,
                    candidates,
                    null,
                    null,
                    null,
                    "entity_name");

                if (!resolved.IsSuccess)
                {
                    if (resolved.Status == ResolveStatus.NotFound)
                        return Error(
                            $"Table '{trimmedEntity}' was not found.",
                            "Use inspect_metadata(resource='tables') with no name to list available tables.");
                    if (resolved.Status == ResolveStatus.Ambiguous)
                        return Error(
                            resolved.Error.Split("\r\n")[0],
                            "Re-call with an exact table logical name.");
                    return Error(resolved.Error);
                }

                var logicalEntity = resolved.Value.LogicalName;
                var metadata = await _metadataService.FetchEntityMetadataAsync(logicalEntity);
                var attr = metadata.Attributes?.FirstOrDefault(a =>
                    string.Equals(a.LogicalName, trimmedAttr, StringComparison.OrdinalIgnoreCase));

                if (attr == null)
                    return Error(
                        $"Column '{trimmedAttr}' was not found on table '{logicalEntity}'.",
                        $"Use inspect_metadata(resource='tables', name='{logicalEntity}', detail_level='standard') to inspect columns.");

                if (attr is not StringAttributeMetadata strAttr || string.IsNullOrWhiteSpace(strAttr.AutoNumberFormat))
                    return Error(
                        $"Column '{logicalEntity}.{attr.LogicalName}' is not an AutoNumber column (AutoNumberFormat is not set).",
                        "GetAutoNumberSeed applies only to string columns with an AutoNumberFormat pattern. No seed request was sent.");

                OrganizationResponse response;
                try
                {
                    var request = new OrganizationRequest("GetAutoNumberSeed")
                    {
                        ["EntityName"] = logicalEntity,
                        ["AttributeName"] = strAttr.LogicalName
                    };
                    response = _orgService.Execute(request);
                }
                catch (FaultException<OrganizationServiceFault> fault)
                {
                    if (IsPermissionDeniedFault(fault))
                        return Error(
                            $"Permission denied calling GetAutoNumberSeed for '{logicalEntity}.{strAttr.LogicalName}': {fault.Message}",
                            "Verify read/customization privileges on this environment. Seed value is unknown (do not assume 0).");

                    if (IsUnsupportedGetAutoNumberSeedFault(fault))
                        return Error(
                            $"GetAutoNumberSeed is not supported on this environment for '{logicalEntity}.{strAttr.LogicalName}': {fault.Message}",
                            "Confirm the Dataverse environment version supports the GetAutoNumberSeed message.");

                    return ThrowExceptionFriendly(fault);
                }

                if (!TryReadSeedValue(response, out var seed))
                    return Error(
                        $"GetAutoNumberSeed response for '{logicalEntity}.{strAttr.LogicalName}' did not contain AutoNumberSeedValue.",
                        "Verify environment support for GetAutoNumberSeed.");

                var note = seed == 0
                    ? "Returned seed is 0 (environment-specific value; no custom seed override or seed is 0). Does not guarantee the next generated record value under concurrent writes."
                    : "Environment-specific seed returned by GetAutoNumberSeed. Does not guarantee the next generated record value under concurrent writes.";

                var structured = new AutoNumberSeedResult
                {
                    EntityName = logicalEntity,
                    AttributeName = strAttr.LogicalName,
                    AutoNumberFormat = strAttr.AutoNumberFormat,
                    Seed = seed,
                    Environment = Norm(environmentLabel),
                    EnvironmentHost = Norm(environmentHost),
                    Note = note
                };
                var envTag = !string.IsNullOrWhiteSpace(environmentLabel) ? $" ({environmentLabel})" : "";
                var summary = $"{logicalEntity}.{strAttr.LogicalName} autonumber seed{envTag}: {seed} (format: {strAttr.AutoNumberFormat}).";
                return Success(summary, structured);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private static bool TryReadSeedValue(OrganizationResponse response, out long seed)
        {
            seed = 0;
            if (response?.Results == null) return false;
            object raw = null;
            if (response.Results.Contains("AutoNumberSeedValue"))
                raw = response.Results["AutoNumberSeedValue"];
            else
            {
                foreach (var kv in response.Results)
                {
                    if (string.Equals(kv.Key, "AutoNumberSeedValue", StringComparison.OrdinalIgnoreCase))
                    {
                        raw = kv.Value;
                        break;
                    }
                }
            }
            if (raw == null) return false;
            try
            {
                seed = raw switch
                {
                    long l => l,
                    int i => i,
                    short s => s,
                    decimal d => Convert.ToInt64(d),
                    System.Text.Json.JsonElement je when je.ValueKind == System.Text.Json.JsonValueKind.Number => je.GetInt64(),
                    _ => Convert.ToInt64(raw, CultureInfo.InvariantCulture)
                };
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsPermissionDeniedFault(FaultException<OrganizationServiceFault> fault)
        {
            var code = fault.Detail?.ErrorCode ?? 0;
            // 0x80040220 (-2147220960) PrivilegeDenied / AccessDenied, 0x80048306 (-2147187962) SecLibAccessCheck
            if (code is -2147220960 or -2147187962)
                return true;
            var msg = fault.Message ?? "";
            return msg.Contains("SecLib::AccessCheck", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("privilege", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("permission", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("access denied", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("unauthorized", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsUnsupportedGetAutoNumberSeedFault(FaultException<OrganizationServiceFault> fault)
        {
            var code = fault.Detail?.ErrorCode ?? 0;
            // 0x80040216 (-2147220970) Unexpected/Unrecognized, 0x8004023B (-2147220933) Request not supported, 0x80040217 (-2147220969) ObjectDoesNotExist
            var msg = fault.Message ?? "";
            if (msg.Contains("not supported", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("unrecognized", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("unknown message", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("invalid message", StringComparison.OrdinalIgnoreCase)
                || (msg.Contains("GetAutoNumberSeed", StringComparison.OrdinalIgnoreCase)
                    && (msg.Contains("not found", StringComparison.OrdinalIgnoreCase)
                        || msg.Contains("does not exist", StringComparison.OrdinalIgnoreCase))))
                return true;
            return code == -2147220933;
        }

        /// <summary>
        /// Reads localized labels (DisplayName, Description, and DisplayCollectionName for tables)
        /// by LCID for a table, column, or option set value. Strictly read-only (0 writes).
        /// </summary>
        public async Task<CallToolResult> get_labels(
            string tableName,
            string attributeName = "",
            int? optionValue = null,
            int[] lcids = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(tableName))
                    return Error(
                        "name (table logical name) is required for action='get_labels'.",
                        "Pass top-level name='<table_logical_name>' (and optional options.attribute_name, options.option_value, options.lcids).");

                var trimmedTable = tableName.Trim();
                var trimmedAttr = string.IsNullOrWhiteSpace(attributeName) ? "" : attributeName.Trim();
                var hasAttr = !string.IsNullOrEmpty(trimmedAttr);

                if (optionValue.HasValue && !hasAttr)
                    return Error(
                        "options.attribute_name is required when options.option_value is specified.",
                        "Pass options.attribute_name='<column_logical_name>' along with options.option_value.");

                HashSet<int> lcidFilter = null;
                if (lcids != null && lcids.Length > 0)
                {
                    if (lcids.Any(x => x <= 0))
                        return Error("All LCIDs in options.lcids must be positive integers (e.g. 1033, 1066).");
                    lcidFilter = lcids.ToHashSet();
                }

                EntityMetadata metadata = null;
                if (_orgService != null)
                {
                    var req = new RetrieveEntityRequest
                    {
                        LogicalName = trimmedTable,
                        EntityFilters = hasAttr ? EntityFilters.Attributes : EntityFilters.Entity,
                        RetrieveAsIfPublished = true
                    };
                    var resp = (RetrieveEntityResponse)_orgService.Execute(req);
                    metadata = resp?.EntityMetadata;
                }
                else if (_metadataService != null)
                {
                    metadata = await _metadataService.FetchEntityMetadataAsync(trimmedTable);
                }

                if (metadata == null)
                    return Error(
                        $"Table '{trimmedTable}' was not found.",
                        "Use inspect_metadata(resource='tables') with no name to list available tables.");

                var logicalEntity = string.IsNullOrWhiteSpace(metadata.LogicalName) ? trimmedTable : metadata.LogicalName;
                var filterLcids = lcidFilter != null ? lcidFilter.OrderBy(x => x).ToArray() : null;

                if (!hasAttr)
                {
                    var displayName = BuildLocalizedLabelSnapshot(metadata.DisplayName, lcidFilter);
                    var displayCollectionName = BuildLocalizedLabelSnapshot(metadata.DisplayCollectionName, lcidFilter);
                    var description = BuildLocalizedLabelSnapshot(metadata.Description, lcidFilter);
                    var summary = $"Read localized labels for table '{logicalEntity}' ({displayName.LocalizedLabels.Count} display label(s)).";
                    return Success(summary, new
                    {
                        action = "get_labels",
                        scope = "table",
                        readOnly = true,
                        entityName = logicalEntity,
                        schemaName = metadata.SchemaName,
                        metadataId = NormalizeGuid(metadata.MetadataId),
                        filterLcids,
                        displayName,
                        displayCollectionName,
                        description
                    });
                }

                var attr = metadata.Attributes?.FirstOrDefault(a =>
                    string.Equals(a.LogicalName, trimmedAttr, StringComparison.OrdinalIgnoreCase));
                if (attr == null)
                    return Error(
                        $"Column '{trimmedAttr}' was not found on table '{logicalEntity}'.",
                        $"Use inspect_metadata(resource='tables', name='{logicalEntity}', detail_level='standard') to inspect columns.");

                if (!optionValue.HasValue)
                {
                    var displayName = BuildLocalizedLabelSnapshot(attr.DisplayName, lcidFilter);
                    var description = BuildLocalizedLabelSnapshot(attr.Description, lcidFilter);
                    var summary = $"Read localized labels for column '{logicalEntity}.{attr.LogicalName}' ({displayName.LocalizedLabels.Count} display label(s)).";
                    return Success(summary, new
                    {
                        action = "get_labels",
                        scope = "attribute",
                        readOnly = true,
                        entityName = logicalEntity,
                        attributeName = attr.LogicalName,
                        schemaName = attr.SchemaName,
                        attributeType = FormatAttributeType(attr),
                        metadataId = NormalizeGuid(attr.MetadataId),
                        filterLcids,
                        displayName,
                        description
                    });
                }

                OptionMetadata option = null;
                bool isGlobalOptionSet = false;
                string globalOptionSetName = null;

                if (attr is EnumAttributeMetadata enumAttr && enumAttr.OptionSet?.Options != null)
                {
                    isGlobalOptionSet = enumAttr.OptionSet.IsGlobal == true;
                    globalOptionSetName = isGlobalOptionSet ? Norm(enumAttr.OptionSet.Name) : null;
                    option = enumAttr.OptionSet.Options.FirstOrDefault(o => o.Value == optionValue.Value);
                }
                else if (attr is BooleanAttributeMetadata boolAttr && boolAttr.OptionSet != null)
                {
                    option = optionValue.Value switch
                    {
                        1 => boolAttr.OptionSet.TrueOption,
                        0 => boolAttr.OptionSet.FalseOption,
                        _ => null
                    };
                }
                else
                {
                    return Error(
                        $"Column '{logicalEntity}.{attr.LogicalName}' ({FormatAttributeType(attr)}) does not have an option set.",
                        "Omit options.option_value to read the column's own labels.");
                }

                if (option == null)
                    return Error(
                        $"Option value {optionValue.Value} was not found on '{logicalEntity}.{attr.LogicalName}'.",
                        $"Use inspect_metadata(resource='tables', name='{logicalEntity}', filter='{attr.LogicalName}', detail_level='standard') to inspect valid option values.");

                var optLabel = BuildLocalizedLabelSnapshot(option.Label, lcidFilter);
                var optDescription = BuildLocalizedLabelSnapshot(option.Description, lcidFilter);
                var optSummary = $"Read localized labels for option {optionValue.Value} on '{logicalEntity}.{attr.LogicalName}' ({optLabel.LocalizedLabels.Count} label(s)).";
                return Success(optSummary, new
                {
                    action = "get_labels",
                    scope = "option",
                    readOnly = true,
                    entityName = logicalEntity,
                    attributeName = attr.LogicalName,
                    optionValue = optionValue.Value,
                    isGlobalOptionSet,
                    globalOptionSetName,
                    filterLcids,
                    displayName = optLabel,
                    description = optDescription
                });
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private sealed class LocalizedLabelSnapshot
        {
            [System.Text.Json.Serialization.JsonPropertyName("localizedLabels")]
            public Dictionary<string, string> LocalizedLabels { get; init; } = new();
            [System.Text.Json.Serialization.JsonPropertyName("availableLcids")]
            public int[] AvailableLcids { get; init; } = [];
            [System.Text.Json.Serialization.JsonPropertyName("userLocalizedLabel")]
            public object UserLocalizedLabel { get; init; }
        }

        private static LocalizedLabelSnapshot BuildLocalizedLabelSnapshot(Label label, HashSet<int> lcidFilter)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var available = new SortedSet<int>();

            if (label?.LocalizedLabels != null)
            {
                foreach (var loc in label.LocalizedLabels)
                {
                    if (loc == null) continue;
                    available.Add(loc.LanguageCode);
                    if (lcidFilter != null && !lcidFilter.Contains(loc.LanguageCode))
                        continue;
                    map[loc.LanguageCode.ToString(CultureInfo.InvariantCulture)] = loc.Label ?? "";
                }
            }

            object userLabel = null;
            if (label?.UserLocalizedLabel != null)
            {
                userLabel = new
                {
                    languageCode = label.UserLocalizedLabel.LanguageCode,
                    label = label.UserLocalizedLabel.Label ?? ""
                };
            }

            return new LocalizedLabelSnapshot
            {
                LocalizedLabels = map,
                AvailableLcids = available.ToArray(),
                UserLocalizedLabel = userLabel
            };
        }

        /// <summary>
        /// Normalize an SDK label string for JSON output: empty or whitespace-only
        /// values become <c>null</c> so <c>[JsonIgnore(WhenWritingNull)]</c> drops
        /// the property entirely. Dataverse frequently returns "" for unset
        /// labels/descriptions, which would otherwise serialize as "".
        /// </summary>
        private static string Norm(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
