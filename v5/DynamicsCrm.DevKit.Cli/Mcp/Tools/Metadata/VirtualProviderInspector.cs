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
using System.ServiceModel;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata
{
    /// <summary>
    /// Read-only inspector for Dataverse virtual table data providers, data source tables,
    /// data source records, registered plugin handlers, and linked virtual tables.
    /// Never emits connection strings, secrets, passwords, tokens, or credentials.
    /// </summary>
    internal static class VirtualProviderInspector
    {
        internal const int DefaultMaxRecords = 100;
        internal const int MaxAllowedRecords = 500;
        private const int QueryPageSize = 500;
        private const int MaxQueryRows = 5000;

        internal static readonly string[] OptionKeys =
        [
            "action",
            "provider_id",
            "data_source_id",
            "include_sources",
            "include_virtual_tables"
        ];

        // Strict allowlists of non-secret identifier columns only.
        private static readonly string[] ProviderSafeColumns =
        [
            "entitydataproviderid",
            "name",
            "description",
            "datasourcelogicalname",
            "retrieveplugin",
            "retrievemultipleplugin",
            "createplugin",
            "updateplugin",
            "deleteplugin",
            "ismanaged"
        ];

        private static readonly string[] DataSourceSafeColumns =
        [
            "entitydatasourceid",
            "name",
            "description",
            "entitydataproviderid",
            "entityname"
        ];

        private static readonly string[] SensitiveColumnTokens =
        [
            "secret",
            "password",
            "passwd",
            "pwd",
            "connectionstring",
            "connectiondefinition",
            "clientsecret",
            "apikey",
            "accesskey",
            "privatekey",
            "token",
            "credential",
            "sas",
            "authorization",
            "bearer"
        ];

        private static readonly Regex UriCredentialsRegex = new(
            @"(?<scheme>[a-zA-Z][a-zA-Z0-9+.-]*://)[^/\s@]+@",
            RegexOptions.Compiled);

        internal static Task<CallToolResult> InspectAsync(
            ConnectionBundle connection,
            string? name,
            string? filter,
            int? maxRecords,
            McpPayload options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Inspect(connection.OrgService, name, filter, maxRecords, options, cancellationToken));

        internal static CallToolResult Inspect(
            IOrganizationService orgService,
            string? name,
            string? filter,
            int? maxRecords,
            McpPayload options,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var action = options.GetString("action", "list_providers").Trim().ToLowerInvariant();
                if (string.IsNullOrEmpty(action)) action = "list_providers";
                if (action is not ("list_providers" or "list_sources" or "detail"))
                    return McpToolResults.Error(
                        $"Invalid virtual_providers action '{action}'.",
                        "Valid options.action values: 'list_providers' (default), 'list_sources', 'detail'.");

                Guid? providerIdFilter = null;
                var rawProviderId = options.GetString("provider_id", "").Trim();
                if (!string.IsNullOrEmpty(rawProviderId))
                {
                    if (!Guid.TryParse(rawProviderId, out var parsedProviderId) || parsedProviderId == Guid.Empty)
                        return McpToolResults.Error(
                            $"Invalid options.provider_id '{rawProviderId}'.",
                            "Pass a non-empty GUID for options.provider_id.");
                    providerIdFilter = parsedProviderId;
                }

                Guid? dataSourceIdFilter = null;
                var rawDataSourceId = options.GetString("data_source_id", "").Trim();
                if (!string.IsNullOrEmpty(rawDataSourceId))
                {
                    if (!Guid.TryParse(rawDataSourceId, out var parsedDataSourceId) || parsedDataSourceId == Guid.Empty)
                        return McpToolResults.Error(
                            $"Invalid options.data_source_id '{rawDataSourceId}'.",
                            "Pass a non-empty GUID for options.data_source_id.");
                    dataSourceIdFilter = parsedDataSourceId;
                }

                var trimmedName = string.IsNullOrWhiteSpace(name) ? "" : name.Trim();
                var trimmedFilter = string.IsNullOrWhiteSpace(filter) ? "" : filter.Trim();

                if (action == "detail" && !providerIdFilter.HasValue && !dataSourceIdFilter.HasValue && string.IsNullOrEmpty(trimmedName))
                    return McpToolResults.Error(
                        "options.action='detail' requires top-level name, options.provider_id, or options.data_source_id.",
                        "Pass name='<provider name>', options.provider_id='<guid>', or options.data_source_id='<guid>'.");

                var limit = maxRecords ?? DefaultMaxRecords;
                if (limit <= 0) limit = DefaultMaxRecords;
                if (limit > MaxAllowedRecords) limit = MaxAllowedRecords;

                var includeSources = options.GetBool("include_sources", true);
                var includeVirtualTables = options.GetBool("include_virtual_tables", true);

                var warnings = new List<string>();

                // 1. Read entity metadata (for dataSourceTableMetadataId + linked virtual tables).
                var entityMetaByLogicalName = new Dictionary<string, EntityMetadata>(StringComparer.OrdinalIgnoreCase);
                var virtualTables = new List<VirtualTableRef>();
                ReadEntityCatalog(orgService, includeVirtualTables, entityMetaByLogicalName, virtualTables, warnings, cancellationToken);

                // 2. Read entitydataprovider rows (safe columns only).
                var providerRows = ReadSafeEntities(
                    orgService,
                    "entitydataprovider",
                    ProviderSafeColumns,
                    warnings,
                    cancellationToken,
                    out var providerAccessDenied);

                if (providerAccessDenied)
                    return McpToolResults.Error(
                        "Access denied while reading entitydataprovider.",
                        "Ensure the signed-in user has read privilege on entitydataprovider.",
                        new { action, accessDenied = true, entity = "entitydataprovider" });

                // 3. Read entitydatasource rows (safe columns only) when sources are needed.
                var entityDataSourceRows = Array.Empty<Entity>();
                var entityDataSourceAccessDenied = false;
                if (includeSources || action is "list_sources" or "detail")
                {
                    entityDataSourceRows = ReadSafeEntities(
                        orgService,
                        "entitydatasource",
                        DataSourceSafeColumns,
                        warnings,
                        cancellationToken,
                        out entityDataSourceAccessDenied);
                }

                // 4. Build normalized provider models with separated 4 components.
                var providers = BuildProviderEntries(
                    orgService,
                    providerRows,
                    entityDataSourceRows,
                    entityDataSourceAccessDenied,
                    entityMetaByLogicalName,
                    virtualTables,
                    includeSources || action is "list_sources" or "detail",
                    includeVirtualTables,
                    warnings,
                    cancellationToken);

                // 5. Identify missing data sources referenced by virtual tables.
                var allKnownSourceIds = new HashSet<Guid>(
                    providers.SelectMany(p => p.Sources ?? []).Select(s => s.DataSourceRecordId));
                var missingSources = BuildMissingSources(providers, virtualTables, allKnownSourceIds, warnings);

                return action switch
                {
                    "list_providers" => BuildListProvidersResult(providers, missingSources, warnings, providerIdFilter, dataSourceIdFilter, trimmedName, trimmedFilter, limit),
                    "list_sources" => BuildListSourcesResult(providers, missingSources, warnings, providerIdFilter, dataSourceIdFilter, trimmedName, trimmedFilter, limit),
                    _ => BuildDetailResult(providers, missingSources, warnings, providerIdFilter, dataSourceIdFilter, trimmedName)
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (IsAccessDenied(ex))
                    return McpToolResults.Error(
                        $"Access denied while inspecting virtual providers: {ex.Message}",
                        "Verify read permissions on entitydataprovider, entitydatasource, and custom data source tables.",
                        new { accessDenied = true, message = ex.Message });

                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static void ReadEntityCatalog(
            IOrganizationService orgService,
            bool includeVirtualTables,
            Dictionary<string, EntityMetadata> entityMetaByLogicalName,
            List<VirtualTableRef> virtualTables,
            List<string> warnings,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var response = (RetrieveAllEntitiesResponse)orgService.Execute(new RetrieveAllEntitiesRequest
                {
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = true
                });

                foreach (var meta in response.EntityMetadata ?? [])
                {
                    if (string.IsNullOrWhiteSpace(meta?.LogicalName)) continue;
                    entityMetaByLogicalName[meta.LogicalName] = meta;

                    if (includeVirtualTables && GetTablesTool.IsVirtualTable(meta))
                    {
                        virtualTables.Add(new VirtualTableRef
                        {
                            LogicalName = meta.LogicalName,
                            SchemaName = meta.SchemaName,
                            DisplayName = Norm(meta.DisplayName?.UserLocalizedLabel?.Label),
                            MetadataId = NormalizeGuid(meta.MetadataId),
                            DataProviderId = NormalizeGuid(meta.DataProviderId),
                            DataSourceId = NormalizeGuid(meta.DataSourceId)
                        });
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"Could not read entity metadata catalog (virtual table links and dataSourceTableMetadataId may be incomplete): {ex.Message}");
            }
        }

        private static List<VirtualProviderEntry> BuildProviderEntries(
            IOrganizationService orgService,
            Entity[] providerRows,
            Entity[] entityDataSourceRows,
            bool entityDataSourceAccessDenied,
            Dictionary<string, EntityMetadata> entityMetaByLogicalName,
            List<VirtualTableRef> virtualTables,
            bool loadSources,
            bool includeVirtualTables,
            List<string> warnings,
            CancellationToken cancellationToken)
        {
            var sourcesByProviderFromSystem = new Dictionary<Guid, List<VirtualDataSourceEntry>>();
            foreach (var row in entityDataSourceRows)
            {
                var sourceId = ExtractRecordId(row, "entitydatasourceid");
                if (sourceId == Guid.Empty) continue;

                var provId = ExtractProviderId(row);
                var tableName = Norm(row.GetAttributeValue<string>("entityname")) ?? "entitydatasource";
                entityMetaByLogicalName.TryGetValue(tableName, out var tableMeta);

                var entry = new VirtualDataSourceEntry
                {
                    DataSourceRecordId = sourceId,
                    Name = SanitizeDisplayText(row.GetAttributeValue<string>("name")),
                    Description = SanitizeDisplayText(row.GetAttributeValue<string>("description")),
                    ProviderId = provId,
                    DataSourceTableLogicalName = tableName,
                    DataSourceTableMetadataId = NormalizeGuid(tableMeta?.MetadataId),
                    Origin = "entitydatasource",
                    IsMissing = false
                };

                if (provId.HasValue)
                {
                    if (!sourcesByProviderFromSystem.TryGetValue(provId.Value, out var list))
                    {
                        list = new List<VirtualDataSourceEntry>();
                        sourcesByProviderFromSystem[provId.Value] = list;
                    }
                    list.Add(entry);
                }
            }

            var results = new List<VirtualProviderEntry>();
            var customTableCache = new Dictionary<string, (Entity[] Rows, bool AccessDenied, string? Warning)>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in providerRows)
            {
                var providerId = ExtractRecordId(row, "entitydataproviderid");
                if (providerId == Guid.Empty) continue;

                var providerName = SanitizeDisplayText(row.GetAttributeValue<string>("name"));
                var providerDesc = SanitizeDisplayText(row.GetAttributeValue<string>("description"));
                var dsTableLogicalName = Norm(row.GetAttributeValue<string>("datasourcelogicalname"));
                var isManaged = row.GetAttributeValue<bool?>("ismanaged");

                EntityMetadata? dsTableMeta = null;
                if (!string.IsNullOrEmpty(dsTableLogicalName))
                    entityMetaByLogicalName.TryGetValue(dsTableLogicalName, out dsTableMeta);

                var dsTableMetadataId = NormalizeGuid(dsTableMeta?.MetadataId);
                var dsTableInfo = new DataSourceTableInfo
                {
                    LogicalName = dsTableLogicalName,
                    MetadataId = dsTableMetadataId,
                    DisplayName = Norm(dsTableMeta?.DisplayName?.UserLocalizedLabel?.Label),
                    PrimaryIdAttribute = Norm(dsTableMeta?.PrimaryIdAttribute),
                    PrimaryNameAttribute = Norm(dsTableMeta?.PrimaryNameAttribute),
                    Exists = string.IsNullOrEmpty(dsTableLogicalName)
                        ? null
                        : dsTableMeta != null || string.Equals(dsTableLogicalName, "entitydatasource", StringComparison.OrdinalIgnoreCase)
                };

                var handlers = new ProviderPluginHandlers
                {
                    RetrievePluginId = NormalizeGuid(ExtractGuidAttribute(row, "retrieveplugin")),
                    RetrieveMultiplePluginId = NormalizeGuid(ExtractGuidAttribute(row, "retrievemultipleplugin")),
                    CreatePluginId = NormalizeGuid(ExtractGuidAttribute(row, "createplugin")),
                    UpdatePluginId = NormalizeGuid(ExtractGuidAttribute(row, "updateplugin")),
                    DeletePluginId = NormalizeGuid(ExtractGuidAttribute(row, "deleteplugin"))
                };

                var providerSources = new Dictionary<Guid, VirtualDataSourceEntry>();

                if (loadSources)
                {
                    if (sourcesByProviderFromSystem.TryGetValue(providerId, out var sysSources))
                    {
                        foreach (var src in sysSources)
                        {
                            src.ProviderName = providerName;
                            if (!string.IsNullOrEmpty(dsTableLogicalName) && string.Equals(src.DataSourceTableLogicalName, "entitydatasource", StringComparison.OrdinalIgnoreCase))
                            {
                                src.DataSourceTableLogicalName = dsTableLogicalName;
                                src.DataSourceTableMetadataId ??= dsTableMetadataId;
                            }
                            providerSources[src.DataSourceRecordId] = src;
                        }
                    }

                    if (!string.IsNullOrEmpty(dsTableLogicalName) &&
                        !string.Equals(dsTableLogicalName, "entitydatasource", StringComparison.OrdinalIgnoreCase))
                    {
                        var (customRows, accessDenied, tableWarning) = ReadCustomDataSourceTable(
                            orgService,
                            dsTableLogicalName,
                            dsTableMeta,
                            customTableCache,
                            warnings,
                            cancellationToken);

                        dsTableInfo.AccessDenied = accessDenied ? true : null;
                        dsTableInfo.Warning = tableWarning;

                        var idAttr = Norm(dsTableMeta?.PrimaryIdAttribute) ?? $"{dsTableLogicalName}id";
                        var nameAttr = ResolveSafePrimaryNameAttribute(dsTableMeta);

                        foreach (var customRow in customRows)
                        {
                            var recordId = ExtractRecordId(customRow, idAttr);
                            if (recordId == Guid.Empty) continue;

                            var recordName = nameAttr != null
                                ? SanitizeDisplayText(customRow.GetAttributeValue<string>(nameAttr))
                                : null;

                            if (providerSources.TryGetValue(recordId, out var existing))
                            {
                                existing.Name ??= recordName;
                                existing.DataSourceTableLogicalName = dsTableLogicalName;
                                existing.DataSourceTableMetadataId ??= dsTableMetadataId;
                            }
                            else
                            {
                                providerSources[recordId] = new VirtualDataSourceEntry
                                {
                                    DataSourceRecordId = recordId,
                                    Name = recordName,
                                    ProviderId = providerId,
                                    ProviderName = providerName,
                                    DataSourceTableLogicalName = dsTableLogicalName,
                                    DataSourceTableMetadataId = dsTableMetadataId,
                                    Origin = "datasource_table",
                                    IsMissing = false
                                };
                            }
                        }
                    }
                    else if (entityDataSourceAccessDenied)
                    {
                        dsTableInfo.AccessDenied = true;
                        dsTableInfo.Warning = "Access denied while reading entitydatasource.";
                    }
                }

                // Attach virtual tables to each source and to the provider.
                var orderedSources = providerSources.Values
                    .OrderBy(s => s.Name ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(s => s.DataSourceRecordId)
                    .ToList();

                if (includeVirtualTables)
                {
                    foreach (var src in orderedSources)
                    {
                        var linked = virtualTables
                            .Where(vt => vt.DataSourceId == src.DataSourceRecordId)
                            .OrderBy(vt => vt.LogicalName, StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        src.VirtualTables = linked.Count > 0 ? linked : null;
                    }
                }

                var providerVirtualTables = includeVirtualTables
                    ? virtualTables
                        .Where(vt => vt.DataProviderId == providerId ||
                                     (vt.DataSourceId.HasValue && providerSources.ContainsKey(vt.DataSourceId.Value)))
                        .GroupBy(vt => vt.LogicalName, StringComparer.OrdinalIgnoreCase)
                        .Select(g => g.First())
                        .OrderBy(vt => vt.LogicalName, StringComparer.OrdinalIgnoreCase)
                        .ToList()
                    : new List<VirtualTableRef>();

                var isCustomProvider = isManaged == false ||
                    (!string.IsNullOrEmpty(dsTableLogicalName) &&
                     !string.Equals(dsTableLogicalName, "entitydatasource", StringComparison.OrdinalIgnoreCase) &&
                     !dsTableLogicalName.StartsWith("msdyn_", StringComparison.OrdinalIgnoreCase));

                results.Add(new VirtualProviderEntry
                {
                    ProviderId = providerId,
                    Name = providerName,
                    Description = providerDesc,
                    IsManaged = isManaged,
                    IsCustomProvider = isCustomProvider,
                    DataSourceTableLogicalName = dsTableLogicalName,
                    DataSourceTableMetadataId = dsTableMetadataId,
                    DataSourceTable = dsTableInfo,
                    PluginHandlers = handlers,
                    SourceCount = orderedSources.Count,
                    Sources = loadSources ? orderedSources : null,
                    VirtualTableCount = providerVirtualTables.Count,
                    VirtualTables = includeVirtualTables && providerVirtualTables.Count > 0 ? providerVirtualTables : null
                });
            }

            return results
                .OrderBy(p => p.Name ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.ProviderId)
                .ToList();
        }

        private static (Entity[] Rows, bool AccessDenied, string? Warning) ReadCustomDataSourceTable(
            IOrganizationService orgService,
            string tableLogicalName,
            EntityMetadata? tableMeta,
            Dictionary<string, (Entity[] Rows, bool AccessDenied, string? Warning)> cache,
            List<string> warnings,
            CancellationToken cancellationToken)
        {
            if (cache.TryGetValue(tableLogicalName, out var cached))
                return cached;

            var idAttr = Norm(tableMeta?.PrimaryIdAttribute) ?? $"{tableLogicalName}id";
            var nameAttr = ResolveSafePrimaryNameAttribute(tableMeta);

            var columns = new List<string> { idAttr };
            if (!string.IsNullOrEmpty(nameAttr) && !string.Equals(nameAttr, idAttr, StringComparison.OrdinalIgnoreCase))
                columns.Add(nameAttr);

            try
            {
                var rows = QuerySafeRows(orgService, tableLogicalName, columns.ToArray(), cancellationToken);
                var result = (rows, false, (string?)null);
                cache[tableLogicalName] = result;
                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (IsAccessDenied(ex))
                {
                    var warn = $"Access denied reading custom data source table '{tableLogicalName}': {ex.Message}";
                    warnings.Add(warn);
                    var result = (Array.Empty<Entity>(), true, (string?)warn);
                    cache[tableLogicalName] = result;
                    return result;
                }

                var errWarn = $"Could not read data source table '{tableLogicalName}': {ex.Message}";
                warnings.Add(errWarn);
                var fallback = (Array.Empty<Entity>(), false, (string?)errWarn);
                cache[tableLogicalName] = fallback;
                return fallback;
            }
        }

        private static List<MissingDataSourceEntry> BuildMissingSources(
            List<VirtualProviderEntry> providers,
            List<VirtualTableRef> virtualTables,
            HashSet<Guid> knownSourceIds,
            List<string> warnings)
        {
            var providerById = providers.ToDictionary(p => p.ProviderId);
            var missingGroups = virtualTables
                .Where(vt => vt.DataSourceId.HasValue && !knownSourceIds.Contains(vt.DataSourceId.Value))
                .GroupBy(vt => vt.DataSourceId!.Value)
                .OrderBy(g => g.Key);

            var missing = new List<MissingDataSourceEntry>();
            foreach (var group in missingGroups)
            {
                var dsId = group.Key;
                var providerId = group.Select(vt => vt.DataProviderId).FirstOrDefault(id => id.HasValue);
                VirtualProviderEntry? provider = null;
                if (providerId.HasValue)
                    providerById.TryGetValue(providerId.Value, out provider);

                var blockedByPermission = provider?.DataSourceTable?.AccessDenied == true;
                var reason = blockedByPermission
                    ? $"Data source record '{dsId:D}' could not be verified because read access to '{provider?.DataSourceTableLogicalName ?? "entitydatasource"}' was denied."
                    : $"Data source record '{dsId:D}' referenced by virtual table(s) was not found.";

                missing.Add(new MissingDataSourceEntry
                {
                    DataSourceRecordId = dsId,
                    ProviderId = providerId,
                    ProviderName = provider?.Name,
                    DataSourceTableLogicalName = provider?.DataSourceTableLogicalName,
                    AccessDenied = blockedByPermission ? true : null,
                    ReferencedByVirtualTables = group.Select(vt => vt.LogicalName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray(),
                    Reason = reason
                });
                warnings.Add(reason);
            }

            return missing;
        }

        private static CallToolResult BuildListProvidersResult(
            List<VirtualProviderEntry> allProviders,
            List<MissingDataSourceEntry> missingSources,
            List<string> warnings,
            Guid? providerIdFilter,
            Guid? dataSourceIdFilter,
            string name,
            string filter,
            int limit)
        {
            IEnumerable<VirtualProviderEntry> query = allProviders;

            if (providerIdFilter.HasValue)
                query = query.Where(p => p.ProviderId == providerIdFilter.Value);

            if (dataSourceIdFilter.HasValue)
                query = query.Where(p => p.Sources?.Any(s => s.DataSourceRecordId == dataSourceIdFilter.Value) == true);

            if (!string.IsNullOrEmpty(name))
                query = query.Where(p => MatchesProviderText(p, name));

            if (!string.IsNullOrEmpty(filter))
                query = query.Where(p => MatchesProviderText(p, filter));

            var matched = query.ToList();
            var totalMatched = matched.Count;
            var page = matched.Take(limit).ToList();
            var truncated = totalMatched > limit;

            var summary = truncated
                ? $"Found {page.Count} of {totalMatched} virtual data provider(s) (truncated by max_records={limit})."
                : $"Found {page.Count} virtual data provider(s).";

            return McpToolResults.Success(summary, new
            {
                action = "list_providers",
                count = page.Count,
                totalMatched,
                truncated,
                maxRecords = limit,
                providers = page,
                missingSources = missingSources.Count > 0 ? missingSources : null,
                warnings = warnings.Count > 0 ? warnings.Distinct(StringComparer.Ordinal).ToArray() : null
            });
        }

        private static CallToolResult BuildListSourcesResult(
            List<VirtualProviderEntry> allProviders,
            List<MissingDataSourceEntry> missingSources,
            List<string> warnings,
            Guid? providerIdFilter,
            Guid? dataSourceIdFilter,
            string name,
            string filter,
            int limit)
        {
            var allSources = allProviders
                .SelectMany(p => p.Sources ?? [])
                .ToList();

            IEnumerable<VirtualDataSourceEntry> query = allSources;

            if (providerIdFilter.HasValue)
                query = query.Where(s => s.ProviderId == providerIdFilter.Value);

            if (dataSourceIdFilter.HasValue)
                query = query.Where(s => s.DataSourceRecordId == dataSourceIdFilter.Value);

            if (!string.IsNullOrEmpty(name))
                query = query.Where(s => MatchesSourceText(s, name));

            if (!string.IsNullOrEmpty(filter))
                query = query.Where(s => MatchesSourceText(s, filter));

            var matched = query
                .OrderBy(s => s.Name ?? "", StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.DataSourceRecordId)
                .ToList();

            var totalMatched = matched.Count;
            var page = matched.Take(limit).ToList();
            var truncated = totalMatched > limit;

            var filteredMissing = missingSources.Where(m =>
                (!providerIdFilter.HasValue || m.ProviderId == providerIdFilter.Value) &&
                (!dataSourceIdFilter.HasValue || m.DataSourceRecordId == dataSourceIdFilter.Value))
                .ToList();

            var summary = truncated
                ? $"Found {page.Count} of {totalMatched} virtual data source(s) (truncated by max_records={limit})."
                : $"Found {page.Count} virtual data source(s).";

            return McpToolResults.Success(summary, new
            {
                action = "list_sources",
                count = page.Count,
                totalMatched,
                truncated,
                maxRecords = limit,
                sources = page,
                missingSources = filteredMissing.Count > 0 ? filteredMissing : null,
                warnings = warnings.Count > 0 ? warnings.Distinct(StringComparer.Ordinal).ToArray() : null
            });
        }

        private static CallToolResult BuildDetailResult(
            List<VirtualProviderEntry> allProviders,
            List<MissingDataSourceEntry> missingSources,
            List<string> warnings,
            Guid? providerIdFilter,
            Guid? dataSourceIdFilter,
            string name)
        {
            List<VirtualProviderEntry> candidates;

            if (providerIdFilter.HasValue)
            {
                candidates = allProviders.Where(p => p.ProviderId == providerIdFilter.Value).ToList();
            }
            else if (dataSourceIdFilter.HasValue)
            {
                candidates = allProviders
                    .Where(p => p.Sources?.Any(s => s.DataSourceRecordId == dataSourceIdFilter.Value) == true)
                    .ToList();
            }
            else
            {
                var exact = allProviders.Where(p =>
                    string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.DataSourceTableLogicalName, name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                candidates = exact.Count > 0
                    ? exact
                    : allProviders.Where(p => MatchesProviderText(p, name)).ToList();
            }

            if (candidates.Count == 0)
            {
                var targetDesc = providerIdFilter.HasValue
                    ? $"provider_id '{providerIdFilter.Value:D}'"
                    : dataSourceIdFilter.HasValue
                        ? $"data_source_id '{dataSourceIdFilter.Value:D}'"
                        : $"name '{name}'";
                return McpToolResults.Error(
                    $"Virtual data provider matching {targetDesc} was not found.",
                    "Call inspect_metadata(resource='virtual_providers', options={\"action\":\"list_providers\"}) to list available providers.",
                    new
                    {
                        action = "detail",
                        found = false,
                        providerId = providerIdFilter,
                        dataSourceId = dataSourceIdFilter,
                        name = string.IsNullOrEmpty(name) ? null : name,
                        missingSources = missingSources.Count > 0 ? missingSources : null
                    });
            }

            if (candidates.Count > 1)
            {
                return McpToolResults.Error(
                    $"Multiple virtual data providers ({candidates.Count}) matched '{name}'.",
                    "Pass options.provider_id to disambiguate.",
                    new
                    {
                        action = "detail",
                        ambiguous = true,
                        matches = candidates.Select(c => new
                        {
                            providerId = c.ProviderId,
                            name = c.Name,
                            dataSourceTableLogicalName = c.DataSourceTableLogicalName
                        }).ToArray()
                    });
            }

            var provider = candidates[0];
            var providerMissing = missingSources
                .Where(m => m.ProviderId == provider.ProviderId)
                .ToList();

            var summary = $"Virtual data provider '{provider.Name ?? provider.ProviderId.ToString("D")}': {provider.SourceCount} source(s), {provider.VirtualTableCount} virtual table(s).";

            return McpToolResults.Success(summary, new
            {
                action = "detail",
                provider,
                missingSources = providerMissing.Count > 0 ? providerMissing : null,
                warnings = warnings.Count > 0 ? warnings.Distinct(StringComparer.Ordinal).ToArray() : null
            });
        }

        private static bool MatchesProviderText(VirtualProviderEntry provider, string needle) =>
            (!string.IsNullOrEmpty(provider.Name) && provider.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(provider.Description) && provider.Description.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(provider.DataSourceTableLogicalName) && provider.DataSourceTableLogicalName.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
            provider.ProviderId.ToString("D").Equals(needle, StringComparison.OrdinalIgnoreCase) ||
            (provider.Sources?.Any(s => MatchesSourceText(s, needle)) == true);

        private static bool MatchesSourceText(VirtualDataSourceEntry source, string needle) =>
            (!string.IsNullOrEmpty(source.Name) && source.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(source.ProviderName) && source.ProviderName.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(source.DataSourceTableLogicalName) && source.DataSourceTableLogicalName.Contains(needle, StringComparison.OrdinalIgnoreCase)) ||
            source.DataSourceRecordId.ToString("D").Equals(needle, StringComparison.OrdinalIgnoreCase);

        private static Entity[] ReadSafeEntities(
            IOrganizationService orgService,
            string entityLogicalName,
            string[] safeColumns,
            List<string> warnings,
            CancellationToken cancellationToken,
            out bool accessDenied)
        {
            accessDenied = false;
            try
            {
                return QuerySafeRows(orgService, entityLogicalName, safeColumns, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (IsAccessDenied(ex))
                {
                    accessDenied = true;
                    warnings.Add($"Access denied reading '{entityLogicalName}': {ex.Message}");
                    return Array.Empty<Entity>();
                }
                throw;
            }
        }

        private static Entity[] QuerySafeRows(
            IOrganizationService orgService,
            string entityLogicalName,
            string[] safeColumns,
            CancellationToken cancellationToken)
        {
            var query = new QueryExpression(entityLogicalName)
            {
                ColumnSet = new ColumnSet(safeColumns),
                PageInfo = new PagingInfo { Count = QueryPageSize, PageNumber = 1 }
            };

            var rows = new List<Entity>();
            EntityCollection page;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                    rows.AddRange(page.Entities);
                if (rows.Count >= MaxQueryRows)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page?.PagingCookie;
            } while (page?.MoreRecords == true);

            return rows.ToArray();
        }

        private static string? ResolveSafePrimaryNameAttribute(EntityMetadata? tableMeta)
        {
            var candidate = Norm(tableMeta?.PrimaryNameAttribute) ?? "name";
            return IsSensitiveColumnName(candidate) ? null : candidate;
        }

        private static bool IsSensitiveColumnName(string columnName)
        {
            var norm = columnName.Replace("_", "", StringComparison.Ordinal)
                .Replace("-", "", StringComparison.Ordinal)
                .ToLowerInvariant();
            foreach (var token in SensitiveColumnTokens)
            {
                if (norm.Contains(token, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static string? SanitizeDisplayText(string? value)
        {
            var norm = Norm(value);
            if (norm == null) return null;
            return UriCredentialsRegex.Replace(norm, "${scheme}[REDACTED]@");
        }

        private static Guid ExtractRecordId(Entity row, string idAttribute)
        {
            if (row.Id != Guid.Empty) return row.Id;
            return ExtractGuidAttribute(row, idAttribute) ?? Guid.Empty;
        }

        private static Guid? ExtractProviderId(Entity row)
        {
            if (!row.Attributes.TryGetValue("entitydataproviderid", out var val) || val == null)
                return null;
            if (val is EntityReference er) return NormalizeGuid(er.Id);
            if (val is Guid g) return NormalizeGuid(g);
            if (val is string s && Guid.TryParse(s, out var parsed)) return NormalizeGuid(parsed);
            return null;
        }

        private static Guid? ExtractGuidAttribute(Entity row, string attributeName)
        {
            if (!row.Attributes.TryGetValue(attributeName, out var val) || val == null)
                return null;
            if (val is Guid g) return NormalizeGuid(g);
            if (val is EntityReference er) return NormalizeGuid(er.Id);
            if (val is string s && Guid.TryParse(s, out var parsed)) return NormalizeGuid(parsed);
            return null;
        }

        private static Guid? NormalizeGuid(Guid? value) =>
            value.HasValue && value.Value != Guid.Empty ? value.Value : null;

        private static string? Norm(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static bool IsAccessDenied(Exception ex)
        {
            if (ex is UnauthorizedAccessException) return true;
            if (ex is FaultException<OrganizationServiceFault> fex &&
                fex.Detail?.ErrorCode == unchecked((int)0x80040220))
                return true;

            var msg = ex.Message ?? "";
            return msg.Contains("missing prv", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("access is denied", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("access denied", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("insufficient permission", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("seclib::accesscheckex", StringComparison.OrdinalIgnoreCase);
        }

        internal sealed class VirtualProviderEntry
        {
            [JsonPropertyName("providerId")]
            public Guid ProviderId { get; set; }

            [JsonPropertyName("name")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Name { get; set; }

            [JsonPropertyName("description")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Description { get; set; }

            [JsonPropertyName("isManaged")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public bool? IsManaged { get; set; }

            [JsonPropertyName("isCustomProvider")]
            public bool IsCustomProvider { get; set; }

            [JsonPropertyName("dataSourceTableLogicalName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DataSourceTableLogicalName { get; set; }

            [JsonPropertyName("dataSourceTableMetadataId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? DataSourceTableMetadataId { get; set; }

            [JsonPropertyName("dataSourceTable")]
            public DataSourceTableInfo DataSourceTable { get; set; } = new();

            [JsonPropertyName("pluginHandlers")]
            public ProviderPluginHandlers PluginHandlers { get; set; } = new();

            [JsonPropertyName("sourceCount")]
            public int SourceCount { get; set; }

            [JsonPropertyName("sources")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<VirtualDataSourceEntry>? Sources { get; set; }

            [JsonPropertyName("virtualTableCount")]
            public int VirtualTableCount { get; set; }

            [JsonPropertyName("virtualTables")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<VirtualTableRef>? VirtualTables { get; set; }
        }

        internal sealed class DataSourceTableInfo
        {
            [JsonPropertyName("logicalName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? LogicalName { get; set; }

            [JsonPropertyName("metadataId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? MetadataId { get; set; }

            [JsonPropertyName("displayName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DisplayName { get; set; }

            [JsonPropertyName("primaryIdAttribute")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? PrimaryIdAttribute { get; set; }

            [JsonPropertyName("primaryNameAttribute")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? PrimaryNameAttribute { get; set; }

            [JsonPropertyName("exists")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public bool? Exists { get; set; }

            [JsonPropertyName("accessDenied")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public bool? AccessDenied { get; set; }

            [JsonPropertyName("warning")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Warning { get; set; }
        }

        internal sealed class ProviderPluginHandlers
        {
            [JsonPropertyName("retrievePluginId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? RetrievePluginId { get; set; }

            [JsonPropertyName("retrieveMultiplePluginId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? RetrieveMultiplePluginId { get; set; }

            [JsonPropertyName("createPluginId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? CreatePluginId { get; set; }

            [JsonPropertyName("updatePluginId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? UpdatePluginId { get; set; }

            [JsonPropertyName("deletePluginId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? DeletePluginId { get; set; }

            [JsonPropertyName("registeredCount")]
            public int RegisteredCount =>
                (RetrievePluginId.HasValue ? 1 : 0) +
                (RetrieveMultiplePluginId.HasValue ? 1 : 0) +
                (CreatePluginId.HasValue ? 1 : 0) +
                (UpdatePluginId.HasValue ? 1 : 0) +
                (DeletePluginId.HasValue ? 1 : 0);
        }

        internal sealed class VirtualDataSourceEntry
        {
            [JsonPropertyName("dataSourceRecordId")]
            public Guid DataSourceRecordId { get; set; }

            [JsonPropertyName("name")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Name { get; set; }

            [JsonPropertyName("description")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Description { get; set; }

            [JsonPropertyName("providerId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? ProviderId { get; set; }

            [JsonPropertyName("providerName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? ProviderName { get; set; }

            [JsonPropertyName("dataSourceTableLogicalName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DataSourceTableLogicalName { get; set; }

            [JsonPropertyName("dataSourceTableMetadataId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? DataSourceTableMetadataId { get; set; }

            [JsonPropertyName("origin")]
            public string Origin { get; set; } = "entitydatasource";

            [JsonPropertyName("isMissing")]
            public bool IsMissing { get; set; }

            [JsonPropertyName("virtualTables")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<VirtualTableRef>? VirtualTables { get; set; }
        }

        internal sealed class VirtualTableRef
        {
            [JsonPropertyName("logicalName")]
            public string LogicalName { get; set; } = "";

            [JsonPropertyName("schemaName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? SchemaName { get; set; }

            [JsonPropertyName("displayName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DisplayName { get; set; }

            [JsonPropertyName("metadataId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? MetadataId { get; set; }

            [JsonPropertyName("dataProviderId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? DataProviderId { get; set; }

            [JsonPropertyName("dataSourceId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? DataSourceId { get; set; }
        }

        internal sealed class MissingDataSourceEntry
        {
            [JsonPropertyName("dataSourceRecordId")]
            public Guid DataSourceRecordId { get; set; }

            [JsonPropertyName("providerId")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Guid? ProviderId { get; set; }

            [JsonPropertyName("providerName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? ProviderName { get; set; }

            [JsonPropertyName("dataSourceTableLogicalName")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DataSourceTableLogicalName { get; set; }

            [JsonPropertyName("accessDenied")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public bool? AccessDenied { get; set; }

            [JsonPropertyName("referencedByVirtualTables")]
            public string[] ReferencedByVirtualTables { get; set; } = [];

            [JsonPropertyName("reason")]
            public string Reason { get; set; } = "";
        }
    }
}
