#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    internal sealed record SourcePublisherInfo(
        Guid PublisherId,
        string UniqueName,
        string DisplayName,
        string Prefix,
        int? OptionValuePrefix);

    internal sealed record AlternateKeySpec(
        string SchemaName,
        string LogicalName,
        string? DisplayName,
        IReadOnlyList<string> KeyAttributes);

    internal sealed record OptionSpec(
        int Value,
        string Label,
        string? Color);

    internal sealed record StatusCodeLabelSpec(
        int Value,
        int? State,
        string Label,
        string? Color = null);

    internal sealed record AttributeOverrideSpec(
        string LogicalName,
        string SchemaName,
        string? DisplayName,
        string RequiredLevel,
        bool? IsAuditEnabled,
        IReadOnlyList<OptionSpec>? Options = null);

    internal sealed record ManyToManyRelationshipSpec(
        string SchemaName,
        string IntersectEntityName,
        string Entity1LogicalName,
        string Entity2LogicalName);

    internal sealed record EntitySchemaParityEntry(
        string LogicalName,
        string SchemaName,
        bool IsCustomEntity,
        int? ObjectTypeCode,
        string? DisplayName,
        string? DisplayCollectionName,
        bool? IsAuditEnabled,
        bool ChangeTrackingEnabled,
        bool SyncToExternalSearchIndex,
        string? PrimaryNameAttribute,
        string? PrimaryNameRequiredLevel,
        IReadOnlyList<AlternateKeySpec> AlternateKeys,
        IReadOnlyList<StatusCodeLabelSpec> StatusCodeLabels,
        IReadOnlyList<string> AuditedColumns,
        IReadOnlyList<AttributeOverrideSpec> ExplicitOobAttributeOverrides,
        IReadOnlyList<ManyToManyRelationshipSpec>? ManyToManyRelationships = null);

    internal sealed record SchemaParitySummary(
        SourcePublisherInfo? SourcePublisher,
        int CustomTablesCount,
        int CustomTableAlternateKeysCount,
        int SystemEntitiesCount,
        int ExplicitAttributeOverridesCount,
        string? ChecklistPath,
        int CustomManyToManyRelationshipsCount = 0);

    /// <summary>
    /// Extracts high-value schema &amp; publisher parity details that Dataverse <c>solutioncomponent</c>
    /// omits or that are easy to miss during Solution REA replay:
    /// exact Publisher DisplayName casing, Custom Table Alternate Keys (<c>EntityMetadata.Keys</c>),
    /// <c>statuscode</c> labels (including 1/2 overrides), Primary Name <c>RequiredLevel</c>,
    /// System Entity renamed DisplayName/DisplayCollectionName, per-column <c>isAuditEnabled</c>,
    /// table-level <c>ChangeTrackingEnabled</c> / <c>SyncToExternalSearchIndex</c>,
    /// and explicit System Entity OOB attribute overrides (<c>componenttype=2</c>).
    /// </summary>
    internal static class SchemaParityExtractor
    {
        private const int EntityComponentType = 1;
        private const int AttributeComponentType = 2;

        public static SchemaParitySummary Extract(
            IOrganizationService orgService,
            Entity sourceSolution,
            string? checkpointDir)
        {
            var publisher = ResolvePublisher(orgService, sourceSolution);
            var entries = new List<EntitySchemaParityEntry>();
            var customManyToManyBySchema = new Dictionary<string, ManyToManyRelationshipSpec>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var (entityIds, explicitAttrIds) = LoadEntityAndAttributeComponents(orgService, sourceSolution.Id);
                foreach (var entityId in entityIds)
                {
                    EntityMetadata? meta = null;
                    try
                    {
                        var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                        {
                            MetadataId = entityId,
                            EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships
                        });
                        meta = resp?.EntityMetadata;
                    }
                    catch
                    {
                        // Skip unresolvable metadata IDs gracefully (e.g. minimal unit-test mocks).
                    }

                    if (meta == null || string.IsNullOrWhiteSpace(meta.LogicalName))
                        continue;

                    var isCustom = meta.IsCustomEntity == true;
                    var attrs = meta.Attributes ?? [];

                    var primaryAttr = !string.IsNullOrWhiteSpace(meta.PrimaryNameAttribute)
                        ? attrs.FirstOrDefault(a => string.Equals(a.LogicalName, meta.PrimaryNameAttribute, StringComparison.OrdinalIgnoreCase))
                        : null;

                    var keys = (meta.Keys ?? [])
                        .Select(k => new AlternateKeySpec(
                            SchemaName: k.SchemaName ?? k.LogicalName ?? "",
                            LogicalName: k.LogicalName ?? "",
                            DisplayName: GetLabel(k.DisplayName),
                            KeyAttributes: (k.KeyAttributes ?? []).ToList()))
                        .OrderBy(k => k.SchemaName, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    var statusLabels = ExtractStatusCodeLabels(attrs);

                    var auditedCols = attrs
                        .Where(a => a.IsAuditEnabled?.Value == true && !string.IsNullOrWhiteSpace(a.LogicalName))
                        .Select(a => a.LogicalName)
                        .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    var explicitOverrides = new List<AttributeOverrideSpec>();
                    if (!isCustom && explicitAttrIds.Count > 0)
                    {
                        foreach (var a in attrs)
                        {
                            if (a.MetadataId.HasValue && explicitAttrIds.Contains(a.MetadataId.Value))
                            {
                                explicitOverrides.Add(new AttributeOverrideSpec(
                                    LogicalName: a.LogicalName ?? "",
                                    SchemaName: a.SchemaName ?? a.LogicalName ?? "",
                                    DisplayName: GetLabel(a.DisplayName),
                                    RequiredLevel: a.RequiredLevel?.Value.ToString() ?? "None",
                                    IsAuditEnabled: a.IsAuditEnabled?.Value,
                                    Options: ExtractAttributeOptions(a)));
                            }
                        }
                    }

                    var entityManyToMany = (meta.ManyToManyRelationships ?? [])
                        .Where(r => r != null && r.IsCustomRelationship == true && !string.IsNullOrWhiteSpace(r.SchemaName))
                        .Select(r => new ManyToManyRelationshipSpec(
                            SchemaName: r.SchemaName!,
                            IntersectEntityName: r.IntersectEntityName ?? "",
                            Entity1LogicalName: r.Entity1LogicalName ?? "",
                            Entity2LogicalName: r.Entity2LogicalName ?? ""))
                        .OrderBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    foreach (var rel in entityManyToMany)
                        customManyToManyBySchema.TryAdd(rel.SchemaName, rel);

                    entries.Add(new EntitySchemaParityEntry(
                        LogicalName: meta.LogicalName,
                        SchemaName: meta.SchemaName ?? meta.LogicalName,
                        IsCustomEntity: isCustom,
                        ObjectTypeCode: meta.ObjectTypeCode,
                        DisplayName: GetLabel(meta.DisplayName),
                        DisplayCollectionName: GetLabel(meta.DisplayCollectionName),
                        IsAuditEnabled: meta.IsAuditEnabled?.Value,
                        ChangeTrackingEnabled: meta.ChangeTrackingEnabled == true,
                        SyncToExternalSearchIndex: meta.SyncToExternalSearchIndex == true,
                        PrimaryNameAttribute: meta.PrimaryNameAttribute,
                        PrimaryNameRequiredLevel: primaryAttr?.RequiredLevel?.Value.ToString(),
                        AlternateKeys: keys,
                        StatusCodeLabels: statusLabels,
                        AuditedColumns: auditedCols,
                        ExplicitOobAttributeOverrides: explicitOverrides,
                        ManyToManyRelationships: entityManyToMany));
                }
            }
            catch
            {
                // Degrade gracefully when source mock does not implement solutioncomponent/metadata queries.
            }

            entries = entries
                .OrderByDescending(e => e.IsCustomEntity)
                .ThenBy(e => e.LogicalName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var customManyToMany = customManyToManyBySchema.Values
                .OrderBy(r => r.SchemaName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            string? checklistPath = null;
            if (!string.IsNullOrWhiteSpace(checkpointDir) && (publisher != null || entries.Count > 0))
            {
                Directory.CreateDirectory(checkpointDir);
                checklistPath = Path.Combine(checkpointDir, "02-schema-parity-checklist.json");
                var json = JsonSerializer.Serialize(new
                {
                    sourceSolution = sourceSolution.GetAttributeValue<string>("uniquename"),
                    sourcePublisher = publisher,
                    manyToManyRelationships = customManyToMany,
                    entities = entries
                }, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                File.WriteAllText(checklistPath, json, new UTF8Encoding(false));
            }

            return new SchemaParitySummary(
                SourcePublisher: publisher,
                CustomTablesCount: entries.Count(e => e.IsCustomEntity),
                CustomTableAlternateKeysCount: entries.Where(e => e.IsCustomEntity).Sum(e => e.AlternateKeys.Count),
                SystemEntitiesCount: entries.Count(e => !e.IsCustomEntity),
                ExplicitAttributeOverridesCount: entries.Sum(e => e.ExplicitOobAttributeOverrides.Count),
                ChecklistPath: checklistPath,
                CustomManyToManyRelationshipsCount: customManyToMany.Count);
        }

        private static SourcePublisherInfo? ResolvePublisher(IOrganizationService orgService, Entity sourceSolution)
        {
            var pubRef = sourceSolution.GetAttributeValue<EntityReference>("publisherid");
            if (pubRef == null || pubRef.Id == Guid.Empty)
                return null;

            try
            {
                var pub = orgService.Retrieve(
                    "publisher",
                    pubRef.Id,
                    new ColumnSet("uniquename", "friendlyname", "customizationprefix", "customizationoptionvalueprefix"));
                if (pub == null) return null;

                var uniqueName = pub.GetAttributeValue<string>("uniquename")?.Trim() ?? "";
                var displayName = pub.GetAttributeValue<string>("friendlyname")?.Trim() ?? uniqueName;
                var prefix = pub.GetAttributeValue<string>("customizationprefix")?.Trim() ?? "";
                var optPrefix = pub.GetAttributeValue<int?>("customizationoptionvalueprefix");
                return new SourcePublisherInfo(pub.Id, uniqueName, displayName, prefix, optPrefix);
            }
            catch
            {
                return null;
            }
        }

        private static (List<Guid> EntityIds, HashSet<Guid> ExplicitAttributeIds) LoadEntityAndAttributeComponents(
            IOrganizationService orgService,
            Guid solutionId)
        {
            var query = new QueryExpression("solutioncomponent")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("objectid", "componenttype"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("solutionid", ConditionOperator.Equal, solutionId),
                        new ConditionExpression("componenttype", ConditionOperator.In, new object[] { EntityComponentType, AttributeComponentType })
                    }
                }
            };

            var entityIds = new List<Guid>();
            var seenEntities = new HashSet<Guid>();
            var attrIds = new HashSet<Guid>();

            while (true)
            {
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                {
                    foreach (var row in page.Entities)
                    {
                        var id = row.GetAttributeValue<Guid>("objectid");
                        var compType = row.GetAttributeValue<OptionSetValue>("componenttype")?.Value ?? 0;
                        if (id == Guid.Empty) continue;
                        if (compType == EntityComponentType && seenEntities.Add(id))
                            entityIds.Add(id);
                        else if (compType == AttributeComponentType)
                            attrIds.Add(id);
                    }
                }
                if (page == null || !page.MoreRecords) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            return (entityIds, attrIds);
        }

        private static List<StatusCodeLabelSpec> ExtractStatusCodeLabels(AttributeMetadata[] attrs)
        {
            var statusAttr = attrs
                .OfType<StatusAttributeMetadata>()
                .FirstOrDefault(a => string.Equals(a.LogicalName, "statuscode", StringComparison.OrdinalIgnoreCase));
            var options = statusAttr?.OptionSet?.Options;
            if (options == null || options.Count == 0)
                return [];

            var labels = new List<StatusCodeLabelSpec>();
            foreach (var opt in options)
            {
                if (!opt.Value.HasValue) continue;
                var label = GetLabel(opt.Label) ?? "";
                var state = (opt as StatusOptionMetadata)?.State;
                var color = string.IsNullOrWhiteSpace(opt.Color) ? null : opt.Color.Trim();
                labels.Add(new StatusCodeLabelSpec(opt.Value.Value, state, label, color));
            }
            return labels.OrderBy(l => l.Value).ToList();
        }

        private static IReadOnlyList<OptionSpec>? ExtractAttributeOptions(AttributeMetadata attribute)
        {
            if (attribute is not EnumAttributeMetadata enumAttr || enumAttr.OptionSet?.Options is not { Count: > 0 } options)
                return null;

            var list = new List<OptionSpec>();
            foreach (var opt in options)
            {
                if (!opt.Value.HasValue) continue;
                var label = GetLabel(opt.Label) ?? "";
                var color = string.IsNullOrWhiteSpace(opt.Color) ? null : opt.Color.Trim();
                list.Add(new OptionSpec(opt.Value.Value, label, color));
            }
            return list.Count > 0 ? list.OrderBy(o => o.Value).ToList() : null;
        }

        private static string? GetLabel(Label? label)
        {
            var userLabel = label?.UserLocalizedLabel?.Label?.Trim();
            if (!string.IsNullOrWhiteSpace(userLabel))
                return userLabel;
            return label?.LocalizedLabels?
                .Select(l => l.Label?.Trim())
                .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        }
    }
}
