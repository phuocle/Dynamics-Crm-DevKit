#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    /// <summary>
    /// Read-only rollup column limit check for DEVKIT-ROLLUP-001 (L231.2).
    /// Queries organization.maxrollupfieldsperorg and organization.maxrollupfieldsperentity
    /// (published defaults: 200 per org, 50 per table — never hard-coded to 10) and counts
    /// unique rollup columns (SourceType == 2) by MetadataId across the environment and
    /// target table, including unpublished changes (RetrieveAsIfPublished = true).
    /// Strictly read-only: performs 0 writes.
    /// </summary>
    internal static class RollupLimitsOperations
    {
        internal const int DefaultMaxRollupFieldsPerOrg = 200;
        internal const int DefaultMaxRollupFieldsPerEntity = 50;
        internal const int RollupSourceType = 2;

        internal static readonly string[] AllowedKeys = [];

        internal static CallToolResult Run(
            ConnectionBundle connection,
            string? entityName,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(connection);
            cancellationToken.ThrowIfCancellationRequested();

            var orgService = connection.OrgService;
            var warnings = new List<string>();
            var errors = new List<string>();

            // 1. Query organization entity for configured rollup limits (read-only).
            var (orgLimit, orgLimitSource, entityLimit, entityLimitSource, orgQueryError) =
                ReadOrganizationRollupLimits(orgService);

            if (orgQueryError != null)
            {
                errors.Add(orgQueryError);
                warnings.Add(
                    "Organization rollup limits could not be retrieved; quota availability is unknown and cannot be assumed available.");
            }
            else if (orgLimitSource == "default_fallback" || entityLimitSource == "default_fallback")
            {
                warnings.Add(
                    $"Organization record omitted one or more rollup limit attributes; using published Microsoft defaults ({DefaultMaxRollupFieldsPerOrg}/org, {DefaultMaxRollupFieldsPerEntity}/table).");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 2. Retrieve all entity attributes including unpublished changes (read-only).
            EntityMetadata[]? allEntities = null;
            string? metadataError = null;
            try
            {
                var response = (RetrieveAllEntitiesResponse)DataverseMutationExecutor.ExecuteReadOnly(
                    orgService,
                    new RetrieveAllEntitiesRequest
                    {
                        EntityFilters = EntityFilters.Attributes,
                        RetrieveAsIfPublished = true
                    });
                allEntities = response?.EntityMetadata;
                if (allEntities == null)
                    metadataError = "RetrieveAllEntitiesRequest returned null EntityMetadata.";
            }
            catch (Exception ex)
            {
                metadataError = $"Failed to retrieve entity attribute metadata: {ex.Message}";
            }

            if (metadataError != null)
            {
                errors.Add(metadataError);
                warnings.Add(
                    "Rollup column counts could not be retrieved from metadata; quota availability is unknown and cannot be assumed available.");
            }

            // 3. Resolve target entity if entity_name was provided.
            EntityMetadata? targetEntity = null;
            string? requestedEntity = string.IsNullOrWhiteSpace(entityName) ? null : entityName.Trim();
            if (requestedEntity != null && allEntities != null)
            {
                targetEntity = ResolveEntityMetadata(allEntities, requestedEntity);
                if (targetEntity == null)
                {
                    return McpToolResults.Error(
                        $"Table '{requestedEntity}' was not found.",
                        "Use inspect_metadata(resource='tables') to discover valid table logical or display names.");
                }
            }

            // 4. Count unique rollup columns (SourceType == 2) by MetadataId.
            int? orgUsed = null;
            int? entityUsed = null;
            string[]? entityRollupColumns = null;

            if (allEntities != null)
            {
                orgUsed = CountUniqueRollupColumns(allEntities);

                if (targetEntity != null)
                {
                    var (count, columnNames) = CountEntityRollupColumns(targetEntity);
                    entityUsed = count;
                    entityRollupColumns = columnNames;
                }
            }

            // 5. Compute remaining quota, overall limitSource, status, and canCreate.
            var orgRemaining = orgUsed.HasValue && orgLimit.HasValue
                ? Math.Max(0, orgLimit.Value - orgUsed.Value)
                : (int?)null;

            var entityRemaining = targetEntity != null && entityUsed.HasValue && entityLimit.HasValue
                ? Math.Max(0, entityLimit.Value - entityUsed.Value)
                : (int?)null;

            var overallLimitSource = DetermineOverallLimitSource(orgLimitSource, entityLimitSource, requestedEntity != null);

            var hasUnknownData = orgQueryError != null || metadataError != null ||
                                 !orgUsed.HasValue || !orgLimit.HasValue ||
                                 (requestedEntity != null && (!entityUsed.HasValue || !entityLimit.HasValue));

            string status;
            bool canCreate;

            if (hasUnknownData)
            {
                status = "unknown";
                canCreate = false;
            }
            else
            {
                var orgExceeded = orgUsed!.Value > orgLimit!.Value;
                var orgAtLimit = orgUsed.Value == orgLimit.Value;
                var entityExceeded = targetEntity != null && entityUsed!.Value > entityLimit!.Value;
                var entityAtLimit = targetEntity != null && entityUsed!.Value == entityLimit!.Value;

                if (orgExceeded || entityExceeded)
                {
                    status = "exceeded";
                    canCreate = false;
                }
                else if (orgAtLimit || entityAtLimit)
                {
                    status = "at_limit";
                    canCreate = false;
                }
                else if (IsNearLimit(orgUsed.Value, orgLimit.Value) ||
                         (targetEntity != null && IsNearLimit(entityUsed!.Value, entityLimit!.Value)))
                {
                    status = "near_limit";
                    canCreate = true;
                }
                else
                {
                    status = "ok";
                    canCreate = true;
                }

                if (orgExceeded)
                    warnings.Add($"Organization rollup column count ({orgUsed}/{orgLimit}) exceeds the configured limit.");
                else if (orgAtLimit)
                    warnings.Add($"Organization rollup column count ({orgUsed}/{orgLimit}) has reached the limit. Cannot create additional rollup columns.");
                else if (IsNearLimit(orgUsed.Value, orgLimit.Value))
                    warnings.Add($"Organization rollup column count ({orgUsed}/{orgLimit}, {orgRemaining} remaining) is near the limit.");

                if (targetEntity != null)
                {
                    if (entityExceeded)
                        warnings.Add($"Table '{targetEntity.LogicalName}' rollup column count ({entityUsed}/{entityLimit}) exceeds the configured limit.");
                    else if (entityAtLimit)
                        warnings.Add($"Table '{targetEntity.LogicalName}' rollup column count ({entityUsed}/{entityLimit}) has reached the limit. Cannot create additional rollup columns on this table.");
                    else if (IsNearLimit(entityUsed!.Value, entityLimit!.Value))
                        warnings.Add($"Table '{targetEntity.LogicalName}' rollup column count ({entityUsed}/{entityLimit}, {entityRemaining} remaining) is near the limit.");
                }
            }

            var entityLogicalName = targetEntity?.LogicalName ?? requestedEntity;
            var summary = BuildSummary(status, canCreate, overallLimitSource, orgUsed, orgLimit, entityLogicalName, entityUsed, entityLimit);

            var structured = new
            {
                action = "check_rollup_limits",
                status,
                canCreate,
                limitSource = overallLimitSource,
                includeUnpublished = true,
                organization = new
                {
                    used = orgUsed,
                    limit = orgLimit,
                    remaining = orgRemaining,
                    limitSource = orgLimitSource
                },
                entity = entityLogicalName != null
                    ? new
                    {
                        logicalName = entityLogicalName,
                        used = entityUsed,
                        limit = entityLimit,
                        remaining = entityRemaining,
                        limitSource = entityLimitSource,
                        rollupColumns = entityRollupColumns
                    }
                    : null,
                warnings = warnings.ToArray(),
                errors = errors.Count > 0 ? errors.ToArray() : null
            };

            string? hint = status switch
            {
                "unknown" => "Grant read privilege on 'organization' and metadata, then retry check_rollup_limits before creating rollup columns.",
                "at_limit" or "exceeded" => "Delete unused rollup columns or request a limit review before adding new rollup columns.",
                "near_limit" => "Approaching rollup column quota; review existing rollup columns before adding more.",
                _ => null
            };

            return McpToolResults.Success(summary, structured, hint);
        }

        private static (int? OrgLimit, string OrgLimitSource, int? EntityLimit, string EntityLimitSource, string? Error)
            ReadOrganizationRollupLimits(IOrganizationService orgService)
        {
            try
            {
                var query = new QueryExpression("organization")
                {
                    ColumnSet = new ColumnSet("maxrollupfieldsperorg", "maxrollupfieldsperentity"),
                    TopCount = 1
                };
                var result = orgService.RetrieveMultiple(query);
                var org = result?.Entities?.FirstOrDefault();
                if (org == null)
                {
                    return (null, "unknown", null, "unknown",
                        "Organization record was not returned when querying rollup limits.");
                }

                var rawOrgLimit = org.GetAttributeValue<int?>("maxrollupfieldsperorg");
                var rawEntityLimit = org.GetAttributeValue<int?>("maxrollupfieldsperentity");

                int orgLimit;
                string orgLimitSource;
                if (rawOrgLimit.HasValue && rawOrgLimit.Value > 0)
                {
                    orgLimit = rawOrgLimit.Value;
                    orgLimitSource = "organization_config";
                }
                else
                {
                    orgLimit = DefaultMaxRollupFieldsPerOrg;
                    orgLimitSource = "default_fallback";
                }

                int entityLimit;
                string entityLimitSource;
                if (rawEntityLimit.HasValue && rawEntityLimit.Value > 0)
                {
                    entityLimit = rawEntityLimit.Value;
                    entityLimitSource = "organization_config";
                }
                else
                {
                    entityLimit = DefaultMaxRollupFieldsPerEntity;
                    entityLimitSource = "default_fallback";
                }

                return (orgLimit, orgLimitSource, entityLimit, entityLimitSource, null);
            }
            catch (Exception ex)
            {
                return (null, "unknown", null, "unknown",
                    $"Failed to query organization rollup limits: {ex.Message}");
            }
        }

        private static EntityMetadata? ResolveEntityMetadata(EntityMetadata[] allEntities, string input)
        {
            var exactLogical = allEntities.FirstOrDefault(e =>
                !string.IsNullOrWhiteSpace(e.LogicalName) &&
                string.Equals(e.LogicalName, input, StringComparison.OrdinalIgnoreCase));
            if (exactLogical != null)
                return exactLogical;

            var bySchema = allEntities.FirstOrDefault(e =>
                !string.IsNullOrWhiteSpace(e.SchemaName) &&
                string.Equals(e.SchemaName, input, StringComparison.OrdinalIgnoreCase));
            if (bySchema != null)
                return bySchema;

            return allEntities.FirstOrDefault(e =>
            {
                var userLabel = e.DisplayName?.UserLocalizedLabel?.Label;
                if (!string.IsNullOrWhiteSpace(userLabel) &&
                    string.Equals(userLabel, input, StringComparison.OrdinalIgnoreCase))
                    return true;

                return e.DisplayName?.LocalizedLabels?.Any(l =>
                    !string.IsNullOrWhiteSpace(l?.Label) &&
                    string.Equals(l.Label, input, StringComparison.OrdinalIgnoreCase)) == true;
            });
        }

        private static int CountUniqueRollupColumns(EntityMetadata[] allEntities)
        {
            var seenIds = new HashSet<Guid>();
            var seenFallbackKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var entity in allEntities)
            {
                if (entity?.Attributes == null) continue;
                var entityKey = entity.LogicalName ?? "";
                foreach (var attr in entity.Attributes)
                {
                    if (attr?.SourceType != RollupSourceType) continue;
                    if (attr.MetadataId.HasValue && attr.MetadataId.Value != Guid.Empty)
                        seenIds.Add(attr.MetadataId.Value);
                    else
                        seenFallbackKeys.Add($"{entityKey}.{attr.LogicalName ?? ""}");
                }
            }

            return seenIds.Count + seenFallbackKeys.Count;
        }

        private static (int Count, string[] ColumnNames) CountEntityRollupColumns(EntityMetadata entity)
        {
            var seenIds = new HashSet<Guid>();
            var seenFallbackKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new List<string>();

            if (entity.Attributes != null)
            {
                foreach (var attr in entity.Attributes)
                {
                    if (attr?.SourceType != RollupSourceType) continue;
                    bool added;
                    if (attr.MetadataId.HasValue && attr.MetadataId.Value != Guid.Empty)
                        added = seenIds.Add(attr.MetadataId.Value);
                    else
                        added = seenFallbackKeys.Add(attr.LogicalName ?? "");

                    if (added && !string.IsNullOrWhiteSpace(attr.LogicalName))
                        names.Add(attr.LogicalName);
                }
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            return (seenIds.Count + seenFallbackKeys.Count, names.ToArray());
        }

        private static bool IsNearLimit(int used, int limit)
        {
            if (limit <= 0 || used >= limit) return false;
            var remaining = limit - used;
            return remaining <= 5 || (long)used * 10 >= (long)limit * 8;
        }

        private static string DetermineOverallLimitSource(string orgLimitSource, string entityLimitSource, bool hasEntity)
        {
            if (orgLimitSource == "unknown" || (hasEntity && entityLimitSource == "unknown"))
                return "unknown";
            if (orgLimitSource == "organization_config" && (!hasEntity || entityLimitSource == "organization_config"))
                return "organization_config";
            return "default_fallback";
        }

        private static string BuildSummary(
            string status,
            bool canCreate,
            string limitSource,
            int? orgUsed,
            int? orgLimit,
            string? entityName,
            int? entityUsed,
            int? entityLimit)
        {
            var orgPart = orgUsed.HasValue && orgLimit.HasValue
                ? $"org {orgUsed}/{orgLimit}"
                : $"org {(orgUsed.HasValue ? orgUsed.Value.ToString() : "?")}/{(orgLimit.HasValue ? orgLimit.Value.ToString() : "?")}";

            var entityPart = entityName != null
                ? $", table '{entityName}' {(entityUsed.HasValue ? entityUsed.Value.ToString() : "?")}/{(entityLimit.HasValue ? entityLimit.Value.ToString() : "?")}"
                : "";

            return $"Rollup limits ({status}, canCreate={canCreate.ToString().ToLowerInvariant()}, source={limitSource}): {orgPart}{entityPart}.";
        }
    }
}
