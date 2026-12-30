#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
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

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    /// <summary>
    /// Helper for relationship cascade/menu validation (L239.1, L240.1, L240.3)
    /// and delete snapshot / undo restoration (L240.4).
    /// </summary>
    internal static class RelationshipUndoOperation
    {
        internal const int DefaultLcid = 1033;
        internal const int MaxCapturedLinks = 5000;
        private const int LinkCapturePageSize = 500;

        internal sealed class MenuConfigInput
        {
            public string? Behavior { get; init; }
            public string? Group { get; init; }
            public int? Order { get; init; }
            public string? Label { get; init; }
            public int? Lcid { get; init; }

            public bool HasAnyField =>
                !string.IsNullOrWhiteSpace(Behavior) ||
                !string.IsNullOrWhiteSpace(Group) ||
                Order.HasValue ||
                !string.IsNullOrWhiteSpace(Label) ||
                Lcid.HasValue;
        }

        internal sealed record LinkPair(Guid SourceId, Guid TargetId);

        internal sealed record CapturedLinksResult(
            bool CaptureAttempted,
            int LinksCaptured,
            bool LinksTruncated,
            string? LinksMissingReason,
            List<LinkPair> Links);

        // ─────────────────────────────────────────────────────────────────────
        // L239.1: CascadeConfiguration.Archive (blocked) & RollupView (allowlist)
        // ─────────────────────────────────────────────────────────────────────

        internal static CallToolResult? ValidateArchiveNotProvided(string? cascadeArchive)
        {
            if (string.IsNullOrWhiteSpace(cascadeArchive))
                return null;

            return McpToolResults.Error(
                "cascade_archive is not supported: CascadeConfiguration.Archive is marked internal in Dataverse and cannot be set via create_1n, update, or add_target.",
                "Remove cascade_archive from the request. Existing Archive values are preserved automatically on update.");
        }

        internal static bool TryParseRollupView(string? value, out CascadeType? parsed, out CallToolResult? error)
        {
            parsed = null;
            error = null;
            if (string.IsNullOrWhiteSpace(value))
                return true;

            switch (value.Trim().ToLowerInvariant())
            {
                case "nocascade":
                    parsed = CascadeType.NoCascade;
                    return true;
                case "cascade":
                    parsed = CascadeType.Cascade;
                    return true;
                default:
                    error = McpToolResults.Error(
                        $"Invalid cascade_rollup_view '{value.Trim()}'. Only 'NoCascade' and 'Cascade' are valid for CascadeConfiguration.RollupView.",
                        "Use 'Cascade' or 'NoCascade' (Active, UserOwned, RemoveLink, and Restrict are not valid for RollupView).");
                    return false;
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // L240.1 & L240.3: AssociatedMenuConfiguration + LCID Labels + N:N Menus
        // ─────────────────────────────────────────────────────────────────────

        internal static bool TryValidateLcid(int? lcid, string paramName, out int effectiveLcid, out CallToolResult? error)
        {
            error = null;
            if (!lcid.HasValue)
            {
                effectiveLcid = DefaultLcid;
                return true;
            }

            if (lcid.Value <= 0)
            {
                effectiveLcid = DefaultLcid;
                error = McpToolResults.Error(
                    $"Invalid {paramName} '{lcid.Value}'. LCID must be a positive integer (e.g., 1033 for English, 1066 for Vietnamese).");
                return false;
            }

            effectiveLcid = lcid.Value;
            return true;
        }

        internal static bool HasNonEmptyLabel(Label? label)
        {
            if (label == null)
                return false;
            if (!string.IsNullOrWhiteSpace(label.UserLocalizedLabel?.Label))
                return true;
            if (label.LocalizedLabels != null &&
                label.LocalizedLabels.Any(l => !string.IsNullOrWhiteSpace(l?.Label)))
                return true;
            return false;
        }

        internal static string? GetLabelForLcid(Label? label, int lcid)
        {
            if (label == null)
                return null;
            var exact = label.LocalizedLabels?.FirstOrDefault(l => l != null && l.LanguageCode == lcid);
            if (exact != null)
                return exact.Label;
            if (label.UserLocalizedLabel != null && label.UserLocalizedLabel.LanguageCode == lcid)
                return label.UserLocalizedLabel.Label;
            return null;
        }

        internal static void ApplyLocalizedLabel(AssociatedMenuConfiguration menu, string labelText, int lcid)
        {
            var trimmed = labelText.Trim();
            if (menu.Label == null)
            {
                menu.Label = new Label(trimmed, lcid);
                return;
            }

            var existing = menu.Label.LocalizedLabels?.FirstOrDefault(l => l != null && l.LanguageCode == lcid);
            if (existing != null)
            {
                existing.Label = trimmed;
            }
            else
            {
                menu.Label.LocalizedLabels?.Add(new LocalizedLabel(trimmed, lcid));
            }

            if (menu.Label.UserLocalizedLabel == null || menu.Label.UserLocalizedLabel.LanguageCode == lcid)
            {
                menu.Label.UserLocalizedLabel = new LocalizedLabel(trimmed, lcid);
            }
        }

        internal static bool TryParseMenuConfigJson(string? json, string paramName, out MenuConfigInput? parsed, out CallToolResult? error)
        {
            parsed = null;
            error = null;
            if (string.IsNullOrWhiteSpace(json))
                return true;

            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    error = McpToolResults.Error(
                        $"{paramName} must be a JSON object with optional keys: behavior, group, order, label, lcid.");
                    return false;
                }

                string? behavior = null;
                string? group = null;
                int? order = null;
                string? label = null;
                int? lcid = null;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    switch (prop.Name.Trim().ToLowerInvariant())
                    {
                        case "behavior":
                        case "menu_behavior":
                            if (prop.Value.ValueKind == JsonValueKind.String)
                                behavior = prop.Value.GetString();
                            else if (prop.Value.ValueKind != JsonValueKind.Null)
                            {
                                error = McpToolResults.Error($"{paramName}.behavior must be a string.");
                                return false;
                            }
                            break;
                        case "group":
                        case "menu_group":
                            if (prop.Value.ValueKind == JsonValueKind.String)
                                group = prop.Value.GetString();
                            else if (prop.Value.ValueKind != JsonValueKind.Null)
                            {
                                error = McpToolResults.Error($"{paramName}.group must be a string.");
                                return false;
                            }
                            break;
                        case "order":
                        case "menu_order":
                            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var ord))
                                order = ord;
                            else if (prop.Value.ValueKind != JsonValueKind.Null)
                            {
                                error = McpToolResults.Error($"{paramName}.order must be an integer.");
                                return false;
                            }
                            break;
                        case "label":
                        case "menu_label":
                            if (prop.Value.ValueKind == JsonValueKind.String)
                                label = prop.Value.GetString();
                            else if (prop.Value.ValueKind != JsonValueKind.Null)
                            {
                                error = McpToolResults.Error($"{paramName}.label must be a string.");
                                return false;
                            }
                            break;
                        case "lcid":
                        case "menu_label_lcid":
                            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var lc))
                                lcid = lc;
                            else if (prop.Value.ValueKind != JsonValueKind.Null)
                            {
                                error = McpToolResults.Error($"{paramName}.lcid must be a positive integer.");
                                return false;
                            }
                            break;
                        default:
                            error = McpToolResults.Error(
                                $"Unknown key '{prop.Name}' in {paramName}. Allowed keys: behavior, group, order, label, lcid.");
                            return false;
                    }
                }

                parsed = new MenuConfigInput
                {
                    Behavior = behavior,
                    Group = group,
                    Order = order,
                    Label = label,
                    Lcid = lcid
                };
                return true;
            }
            catch (JsonException ex)
            {
                error = McpToolResults.Error(
                    $"Invalid JSON in {paramName}: {ex.Message}",
                    "Provide a JSON object such as {\"behavior\":\"UseLabel\",\"group\":\"Sales\",\"order\":10000,\"label\":\"My Label\",\"lcid\":1033}.");
                return false;
            }
        }

        internal static bool TryBuildCreateMenuConfiguration(
            MenuConfigInput? input,
            string contextPrefix,
            out AssociatedMenuConfiguration menu,
            out CallToolResult? error)
        {
            error = null;
            menu = new AssociatedMenuConfiguration
            {
                Behavior = AssociatedMenuBehavior.UseCollectionName,
                Group = AssociatedMenuGroup.Details,
                Order = 10000
            };

            if (input == null || !input.HasAnyField)
                return true;

            if (!TryValidateLcid(input.Lcid, $"{contextPrefix}lcid", out var lcid, out error))
                return false;

            AssociatedMenuBehavior behavior;
            AssociatedMenuGroup group;
            try
            {
                behavior = ManageRelationshipTool.ParseMenuBehavior(input.Behavior ?? "");
                group = ManageRelationshipTool.ParseMenuGroup(input.Group ?? "");
            }
            catch (ArgumentException ex)
            {
                error = McpToolResults.Error(ex.Message);
                return false;
            }

            if (behavior == AssociatedMenuBehavior.UseLabel && string.IsNullOrWhiteSpace(input.Label))
            {
                error = McpToolResults.Error(
                    $"{contextPrefix}label is required when {contextPrefix}behavior is 'UseLabel'.",
                    "Provide a non-empty menu label (and optional LCID, default 1033) when using behavior='UseLabel'.");
                return false;
            }

            menu.Behavior = behavior;
            menu.Group = group;
            menu.Order = input.Order ?? 10000;
            if (!string.IsNullOrWhiteSpace(input.Label))
            {
                ApplyLocalizedLabel(menu, input.Label, lcid);
            }

            return true;
        }

        internal static bool TryApplyMenuUpdate(
            AssociatedMenuConfiguration existing,
            MenuConfigInput input,
            string changePrefix,
            string paramPrefix,
            bool ignoreOrderWhen10000,
            Dictionary<string, UpdateAttributeChange> changes,
            out CallToolResult? error)
        {
            error = null;
            if (!TryValidateLcid(input.Lcid, $"{paramPrefix}lcid", out var lcid, out error))
                return false;

            AssociatedMenuBehavior? requestedBehavior = null;
            if (!string.IsNullOrWhiteSpace(input.Behavior))
            {
                try
                {
                    requestedBehavior = ManageRelationshipTool.ParseMenuBehavior(input.Behavior);
                }
                catch (ArgumentException ex)
                {
                    error = McpToolResults.Error(ex.Message);
                    return false;
                }
            }

            AssociatedMenuGroup? requestedGroup = null;
            if (!string.IsNullOrWhiteSpace(input.Group))
            {
                try
                {
                    requestedGroup = ManageRelationshipTool.ParseMenuGroup(input.Group);
                }
                catch (ArgumentException ex)
                {
                    error = McpToolResults.Error(ex.Message);
                    return false;
                }
            }

            var hasNewLabel = !string.IsNullOrWhiteSpace(input.Label);
            var effectiveBehavior = requestedBehavior ?? existing.Behavior ?? AssociatedMenuBehavior.UseCollectionName;

            if (effectiveBehavior == AssociatedMenuBehavior.UseLabel)
            {
                var changingToUseLabel = requestedBehavior == AssociatedMenuBehavior.UseLabel &&
                                         existing.Behavior != AssociatedMenuBehavior.UseLabel;
                var hasExistingLabel = HasNonEmptyLabel(existing.Label);

                if (!hasNewLabel && (changingToUseLabel || !hasExistingLabel))
                {
                    error = McpToolResults.Error(
                        $"{paramPrefix}label is required when {paramPrefix}behavior is 'UseLabel'.",
                        "Provide a non-empty menu label (and optional LCID, default 1033) when setting behavior='UseLabel'.");
                    return false;
                }
            }

            if (requestedBehavior.HasValue && existing.Behavior != requestedBehavior.Value)
            {
                changes[$"{changePrefix}Behavior"] = new UpdateAttributeChange
                {
                    OldValue = existing.Behavior?.ToString(),
                    NewValue = requestedBehavior.Value.ToString()
                };
                existing.Behavior = requestedBehavior.Value;
            }

            if (requestedGroup.HasValue && existing.Group != requestedGroup.Value)
            {
                changes[$"{changePrefix}Group"] = new UpdateAttributeChange
                {
                    OldValue = existing.Group?.ToString(),
                    NewValue = requestedGroup.Value.ToString()
                };
                existing.Group = requestedGroup.Value;
            }

            if (input.Order.HasValue &&
                (!ignoreOrderWhen10000 || input.Order.Value != 10000) &&
                existing.Order != input.Order.Value)
            {
                changes[$"{changePrefix}Order"] = new UpdateAttributeChange
                {
                    OldValue = existing.Order?.ToString(),
                    NewValue = input.Order.Value.ToString()
                };
                existing.Order = input.Order.Value;
            }

            if (hasNewLabel)
            {
                var trimmedLabel = input.Label!.Trim();
                var oldLabel = GetLabelForLcid(existing.Label, lcid);
                if (!string.Equals(oldLabel, trimmedLabel, StringComparison.Ordinal))
                {
                    changes[$"{changePrefix}Label"] = new UpdateAttributeChange
                    {
                        OldValue = oldLabel,
                        NewValue = $"{trimmedLabel} (LCID {lcid})"
                    };
                    ApplyLocalizedLabel(existing, trimmedLabel, lcid);
                }
            }

            return true;
        }

        // ─────────────────────────────────────────────────────────────────────
        // L240.4: Delete Snapshot Capture
        // ─────────────────────────────────────────────────────────────────────

        internal static CapturedLinksResult CaptureRelationshipLinks(
            IOrganizationService orgService,
            RelationshipMetadataBase metadata,
            CancellationToken cancellationToken)
        {
            var links = new List<LinkPair>();
            try
            {
                if (metadata is OneToManyRelationshipMetadata otm)
                {
                    if (string.IsNullOrWhiteSpace(otm.ReferencingEntity) || string.IsNullOrWhiteSpace(otm.ReferencingAttribute))
                        return new CapturedLinksResult(false, 0, false, "1:N metadata is missing referencingEntity or referencingAttribute.", links);

                    var query = new QueryExpression(otm.ReferencingEntity)
                    {
                        ColumnSet = new ColumnSet(otm.ReferencingAttribute),
                        PageInfo = new PagingInfo { Count = LinkCapturePageSize, PageNumber = 1 }
                    };
                    query.Criteria.AddCondition(otm.ReferencingAttribute, ConditionOperator.NotNull);

                    return PageLinkQuery(orgService, query, entity =>
                    {
                        var targetRef = entity.GetAttributeValue<EntityReference>(otm.ReferencingAttribute);
                        if (entity.Id == Guid.Empty || targetRef == null || targetRef.Id == Guid.Empty)
                            return null;
                        return new LinkPair(entity.Id, targetRef.Id);
                    }, cancellationToken);
                }

                if (metadata is ManyToManyRelationshipMetadata mtm)
                {
                    if (string.IsNullOrWhiteSpace(mtm.IntersectEntityName))
                        return new CapturedLinksResult(false, 0, false, "N:N metadata is missing intersectEntityName.", links);

                    var attr1 = !string.IsNullOrWhiteSpace(mtm.Entity1IntersectAttribute)
                        ? mtm.Entity1IntersectAttribute
                        : $"{mtm.Entity1LogicalName}id";
                    var attr2 = !string.IsNullOrWhiteSpace(mtm.Entity2IntersectAttribute)
                        ? mtm.Entity2IntersectAttribute
                        : $"{mtm.Entity2LogicalName}id";

                    var query = new QueryExpression(mtm.IntersectEntityName)
                    {
                        ColumnSet = string.Equals(attr1, attr2, StringComparison.OrdinalIgnoreCase)
                            ? new ColumnSet(attr1)
                            : new ColumnSet(attr1, attr2),
                        PageInfo = new PagingInfo { Count = LinkCapturePageSize, PageNumber = 1 }
                    };

                    return PageLinkQuery(orgService, query, entity =>
                    {
                        var id1 = ExtractGuidAttribute(entity, attr1);
                        var id2 = ExtractGuidAttribute(entity, attr2);
                        if (!id1.HasValue || !id2.HasValue)
                            return null;
                        return new LinkPair(id1.Value, id2.Value);
                    }, cancellationToken);
                }

                return new CapturedLinksResult(false, 0, false, "Unsupported relationship metadata type for link capture.", links);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new CapturedLinksResult(true, links.Count, false, $"Link capture failed: {ex.Message}", links);
            }
        }

        private static CapturedLinksResult PageLinkQuery(
            IOrganizationService orgService,
            QueryExpression query,
            Func<Entity, LinkPair?> extractPair,
            CancellationToken cancellationToken)
        {
            var links = new List<LinkPair>();
            var truncated = false;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities == null)
                    break;

                foreach (var entity in page.Entities)
                {
                    var pair = extractPair(entity);
                    if (pair == null)
                        continue;

                    if (links.Count >= MaxCapturedLinks)
                    {
                        truncated = true;
                        break;
                    }

                    links.Add(pair);
                }

                if (truncated)
                    break;

                if (!page.MoreRecords)
                    break;

                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            return new CapturedLinksResult(true, links.Count, truncated, null, links);
        }

        private static Guid? ExtractGuidAttribute(Entity entity, string attributeName)
        {
            if (!entity.Attributes.TryGetValue(attributeName, out var raw) || raw == null)
                return null;
            if (raw is Guid g && g != Guid.Empty)
                return g;
            if (raw is EntityReference er && er.Id != Guid.Empty)
                return er.Id;
            return null;
        }

        internal static object BuildDeleteSnapshot(
            string environment,
            string? environmentHost,
            string relationshipName,
            RelationshipMetadataBase metadata,
            AttributeMetadata? lookupAttribute,
            CapturedLinksResult linkCapture)
        {
            var otm = metadata as OneToManyRelationshipMetadata;
            var mtm = metadata as ManyToManyRelationshipMetadata;

            return new
            {
                action = "delete",
                savedAtUtc = DateTimeOffset.UtcNow,
                environment,
                environmentHost,
                relationshipName,
                metadataId = metadata.MetadataId,
                relationshipType = otm != null ? "OneToMany" : mtm != null ? "ManyToMany" : "Unknown",
                isCustomRelationship = metadata.IsCustomRelationship,
                isManaged = metadata.IsManaged,
                dependencies = new
                {
                    @checked = true,
                    count = 0,
                    hasMore = false,
                    items = Array.Empty<object>()
                },
                oneToMany = otm == null ? null : new
                {
                    schemaName = otm.SchemaName,
                    referencedEntity = otm.ReferencedEntity,
                    referencedAttribute = otm.ReferencedAttribute,
                    referencingEntity = otm.ReferencingEntity,
                    referencingAttribute = otm.ReferencingAttribute,
                    isHierarchical = otm.IsHierarchical,
                    cascade = otm.CascadeConfiguration == null ? null : new
                    {
                        assign = otm.CascadeConfiguration.Assign?.ToString(),
                        delete = otm.CascadeConfiguration.Delete?.ToString(),
                        merge = otm.CascadeConfiguration.Merge?.ToString(),
                        reparent = otm.CascadeConfiguration.Reparent?.ToString(),
                        share = otm.CascadeConfiguration.Share?.ToString(),
                        unshare = otm.CascadeConfiguration.Unshare?.ToString(),
                        rollupView = otm.CascadeConfiguration.RollupView?.ToString(),
                        archive = otm.CascadeConfiguration.Archive?.ToString()
                    },
                    associatedMenuConfiguration = SerializeMenuConfig(otm.AssociatedMenuConfiguration),
                    lookupAttribute = SerializeLookupAttribute(lookupAttribute, otm)
                },
                manyToMany = mtm == null ? null : new
                {
                    schemaName = mtm.SchemaName,
                    entity1LogicalName = mtm.Entity1LogicalName,
                    entity2LogicalName = mtm.Entity2LogicalName,
                    entity1IntersectAttribute = mtm.Entity1IntersectAttribute,
                    entity2IntersectAttribute = mtm.Entity2IntersectAttribute,
                    intersectEntityName = mtm.IntersectEntityName,
                    entity1AssociatedMenuConfiguration = SerializeMenuConfig(mtm.Entity1AssociatedMenuConfiguration),
                    entity2AssociatedMenuConfiguration = SerializeMenuConfig(mtm.Entity2AssociatedMenuConfiguration)
                },
                linkSnapshot = new
                {
                    captureAttempted = linkCapture.CaptureAttempted,
                    linksCaptured = linkCapture.LinksCaptured,
                    linksTruncated = linkCapture.LinksTruncated,
                    linksMissingReason = linkCapture.LinksMissingReason,
                    links = linkCapture.Links.Select(l => new
                    {
                        sourceId = l.SourceId.ToString("D"),
                        targetId = l.TargetId.ToString("D")
                    }).ToArray()
                }
            };
        }

        private static object? SerializeMenuConfig(AssociatedMenuConfiguration? menu)
        {
            if (menu == null)
                return null;
            return new
            {
                behavior = menu.Behavior?.ToString(),
                group = menu.Group?.ToString(),
                order = menu.Order,
                labels = SerializeLabel(menu.Label)
            };
        }

        private static object[]? SerializeLabel(Label? label)
        {
            if (label == null)
                return null;

            var list = new List<object>();
            var seen = new HashSet<int>();
            if (label.LocalizedLabels != null)
            {
                foreach (var loc in label.LocalizedLabels)
                {
                    if (loc == null || string.IsNullOrWhiteSpace(loc.Label))
                        continue;
                    if (seen.Add(loc.LanguageCode))
                        list.Add(new { lcid = loc.LanguageCode, label = loc.Label });
                }
            }

            if (label.UserLocalizedLabel != null &&
                !string.IsNullOrWhiteSpace(label.UserLocalizedLabel.Label) &&
                seen.Add(label.UserLocalizedLabel.LanguageCode))
            {
                list.Add(new { lcid = label.UserLocalizedLabel.LanguageCode, label = label.UserLocalizedLabel.Label });
            }

            return list.Count > 0 ? list.ToArray() : null;
        }

        private static object SerializeLookupAttribute(AttributeMetadata? attr, OneToManyRelationshipMetadata otm)
        {
            var schemaName = !string.IsNullOrWhiteSpace(attr?.SchemaName) ? attr.SchemaName : otm.ReferencingAttribute;
            var logicalName = !string.IsNullOrWhiteSpace(attr?.LogicalName) ? attr.LogicalName : otm.ReferencingAttribute;
            var displayLabel = attr?.DisplayName?.UserLocalizedLabel?.Label
                ?? attr?.DisplayName?.LocalizedLabels?.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l?.Label))?.Label
                ?? schemaName;

            return new
            {
                schemaName,
                logicalName,
                displayName = displayLabel,
                displayNameLabels = SerializeLabel(attr?.DisplayName),
                descriptionLabels = SerializeLabel(attr?.Description),
                requiredLevel = attr?.RequiredLevel?.Value.ToString() ?? AttributeRequiredLevel.None.ToString()
            };
        }

        // ─────────────────────────────────────────────────────────────────────
        // L240.4: Undo Execution
        // ─────────────────────────────────────────────────────────────────────

        internal static async Task<CallToolResult> RunUndoAsync(
            IOrganizationService orgService,
            McpDryRunOptions options,
            McpExecutionContext context,
            string? backupPathInput,
            string? solutionName,
            string? workspaceFolder,
            string? environmentLabel,
            string? environmentHost,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var currentHost = McpUndoPipeline.ResolveHost(orgService, environmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                workspaceFolder,
                expectedResource: "relationship",
                currentEnvironmentHost: currentHost,
                allowedActions: new[] { "delete" });
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var relationshipName = McpUndoPipeline.GetString(data, "relationshipName") ?? loaded.Envelope.ObjectName;
            var relationshipType = McpUndoPipeline.GetString(data, "relationshipType");
            var originalMetadataId = McpUndoPipeline.GetString(data, "metadataId") ?? loaded.Envelope.ObjectId;

            if (string.IsNullOrWhiteSpace(relationshipName) || string.IsNullOrWhiteSpace(relationshipType))
            {
                return McpToolResults.Error(
                    $"Relationship backup '{loaded.ResolvedPath}' is missing required 'relationshipName' or 'relationshipType'.",
                    "Use an unmodified Envelope v2 relationship delete backup created by DevKit MCP.");
            }

            var isOneToMany = string.Equals(relationshipType, "OneToMany", StringComparison.OrdinalIgnoreCase);
            var isManyToMany = string.Equals(relationshipType, "ManyToMany", StringComparison.OrdinalIgnoreCase);
            if (!isOneToMany && !isManyToMany)
            {
                return McpToolResults.Error(
                    $"Unsupported relationshipType '{relationshipType}' in backup '{loaded.ResolvedPath}'.");
            }

            // Validate relationship section
            JsonElement relSection = default;
            if (isOneToMany)
            {
                if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "oneToMany", out relSection) ||
                    relSection.ValueKind != JsonValueKind.Object)
                {
                    return McpToolResults.Error($"Backup '{loaded.ResolvedPath}' is missing 'oneToMany' schema definition.");
                }
                if (string.IsNullOrWhiteSpace(McpUndoPipeline.GetString(relSection, "referencedEntity")) ||
                    string.IsNullOrWhiteSpace(McpUndoPipeline.GetString(relSection, "referencingEntity")) ||
                    string.IsNullOrWhiteSpace(McpUndoPipeline.GetString(relSection, "referencingAttribute")))
                {
                    return McpToolResults.Error($"Backup '{loaded.ResolvedPath}' has incomplete 'oneToMany' metadata (referencedEntity, referencingEntity, and referencingAttribute are required).");
                }
            }
            else
            {
                if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "manyToMany", out relSection) ||
                    relSection.ValueKind != JsonValueKind.Object)
                {
                    return McpToolResults.Error($"Backup '{loaded.ResolvedPath}' is missing 'manyToMany' schema definition.");
                }
                if (string.IsNullOrWhiteSpace(McpUndoPipeline.GetString(relSection, "entity1LogicalName")) ||
                    string.IsNullOrWhiteSpace(McpUndoPipeline.GetString(relSection, "entity2LogicalName")) ||
                    string.IsNullOrWhiteSpace(McpUndoPipeline.GetString(relSection, "intersectEntityName")))
                {
                    return McpToolResults.Error($"Backup '{loaded.ResolvedPath}' has incomplete 'manyToMany' metadata (entity1LogicalName, entity2LogicalName, and intersectEntityName are required).");
                }
            }

            // Parse optional linkSnapshot
            var (capturedLinks, linksTruncated, linksMissingReason, linkDataIncomplete) = ParseLinkSnapshot(data);

            // Resolve optional solution
            string? resolvedSolutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return McpToolResults.Error(sol.Error);
                resolvedSolutionUniqueName = sol.UniqueName;
            }

            // DryRun check (0 writes)
            if (options.DryRun || context.MutationsBlocked)
            {
                var dryWarnings = new List<string>
                {
                    "Recreating a deleted relationship generates a new MetadataId (metadataIdChanged=true)."
                };
                if (linkDataIncomplete)
                    dryWarnings.Add(BuildIncompleteLinkWarning(linksTruncated, linksMissingReason));

                return McpToolResults.DryRun(
                    $"Would UNDO delete (re-create) {relationshipType} relationship '{relationshipName}' from '{loaded.ResolvedPath}' and attempt to restore {capturedLinks.Count} captured link(s).",
                    new ManageRelationshipResult
                    {
                        Action = "undo",
                        RelationshipName = relationshipName,
                        RelationshipType = relationshipType,
                        ReferencedEntity = isOneToMany ? McpUndoPipeline.GetString(relSection, "referencedEntity") : null,
                        ReferencingEntity = isOneToMany ? McpUndoPipeline.GetString(relSection, "referencingEntity") : null,
                        LookupAttributeName = isOneToMany ? McpUndoPipeline.GetString(relSection, "referencingAttribute") : null,
                        Entity1 = isManyToMany ? McpUndoPipeline.GetString(relSection, "entity1LogicalName") : null,
                        Entity2 = isManyToMany ? McpUndoPipeline.GetString(relSection, "entity2LogicalName") : null,
                        IntersectEntityName = isManyToMany ? McpUndoPipeline.GetString(relSection, "intersectEntityName") : null,
                        OriginalMetadataId = originalMetadataId,
                        MetadataIdChanged = true,
                        SolutionName = resolvedSolutionUniqueName,
                        RestoredFromBackup = loaded.ResolvedPath,
                        LinksCaptured = capturedLinks.Count,
                        LinksTruncated = linksTruncated,
                        LinksMissingReason = linksMissingReason,
                        Warnings = dryWarnings,
                        Published = false,
                        Status = "not_executed"
                    });
            }

            // Confirmation check (0 writes if declined/unavailable)
            var envName = string.IsNullOrWhiteSpace(environmentLabel) ? "default" : environmentLabel;
            var linkSummary = linkDataIncomplete
                ? $"Link snapshot is incomplete ({BuildIncompleteLinkWarning(linksTruncated, linksMissingReason)})."
                : $"Will verify endpoints and restore up to {capturedLinks.Count} captured link(s).";
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                context.ElicitationPolicy,
                $"Undo delete of {relationshipType} relationship \"{relationshipName}\" in {envName}?\n" +
                $"• Recreates relationship schema with a new MetadataId.\n" +
                $"• {linkSummary}",
                "confirmUndoRelationship",
                "Yes, restore relationship",
                $"Restoring relationship '{relationshipName}'",
                unavailableDetails: new ManageRelationshipResult
                {
                    Action = "undo",
                    RelationshipName = relationshipName,
                    RelationshipType = relationshipType,
                    RestoredFromBackup = loaded.ResolvedPath,
                    Status = "confirmation_unavailable",
                    Published = false
                },
                cancelledResult: new ManageRelationshipResult
                {
                    Action = "undo",
                    RelationshipName = relationshipName,
                    RelationshipType = relationshipType,
                    RestoredFromBackup = loaded.ResolvedPath,
                    Status = "not_confirmed",
                    Published = false
                },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            Guid newMetadataId;
            var entitiesToPublish = new List<string>();
            var warnings = new List<string>();

            string? referencedEntity = null;
            string? referencingEntity = null;
            string? lookupAttrLogical = null;
            string? entity1Logical = null;
            string? entity2Logical = null;
            string? intersectEntity = null;

            if (isOneToMany)
            {
                referencedEntity = McpUndoPipeline.GetString(relSection, "referencedEntity")!;
                referencingEntity = McpUndoPipeline.GetString(relSection, "referencingEntity")!;
                lookupAttrLogical = McpUndoPipeline.GetString(relSection, "referencingAttribute")!;
                var isHierarchical = McpUndoPipeline.GetBool(relSection, "isHierarchical") ?? false;

                var cascade = DeserializeCascadeConfiguration(relSection);
                var menu = DeserializeMenuConfiguration(relSection, "associatedMenuConfiguration");
                var lookupMeta = DeserializeLookupMetadata(relSection, lookupAttrLogical);

                var createReq = new CreateOneToManyRequest
                {
                    OneToManyRelationship = new OneToManyRelationshipMetadata
                    {
                        SchemaName = relationshipName,
                        ReferencedEntity = referencedEntity,
                        ReferencingEntity = referencingEntity,
                        IsHierarchical = isHierarchical,
                        CascadeConfiguration = cascade,
                        AssociatedMenuConfiguration = menu
                    },
                    Lookup = lookupMeta
                };
                if (!string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                    SolutionComponentCreateHelper.ApplySolutionUniqueName(createReq, resolvedSolutionUniqueName);

                var resp = (CreateOneToManyResponse)DataverseMutationExecutor.Execute(context, orgService, createReq);
                newMetadataId = resp.RelationshipId;

                entitiesToPublish.Add(referencingEntity);
                if (!string.Equals(referencedEntity, referencingEntity, StringComparison.OrdinalIgnoreCase))
                    entitiesToPublish.Add(referencedEntity);
            }
            else
            {
                entity1Logical = McpUndoPipeline.GetString(relSection, "entity1LogicalName")!;
                entity2Logical = McpUndoPipeline.GetString(relSection, "entity2LogicalName")!;
                intersectEntity = McpUndoPipeline.GetString(relSection, "intersectEntityName")!;

                var menu1 = DeserializeMenuConfiguration(relSection, "entity1AssociatedMenuConfiguration");
                var menu2 = DeserializeMenuConfiguration(relSection, "entity2AssociatedMenuConfiguration");

                var createReq = new CreateManyToManyRequest
                {
                    IntersectEntitySchemaName = intersectEntity,
                    ManyToManyRelationship = new ManyToManyRelationshipMetadata
                    {
                        SchemaName = relationshipName,
                        Entity1LogicalName = entity1Logical,
                        Entity2LogicalName = entity2Logical,
                        Entity1AssociatedMenuConfiguration = menu1,
                        Entity2AssociatedMenuConfiguration = menu2
                    }
                };
                if (!string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                    SolutionComponentCreateHelper.ApplySolutionUniqueName(createReq, resolvedSolutionUniqueName);

                var resp = (CreateManyToManyResponse)DataverseMutationExecutor.Execute(context, orgService, createReq);
                newMetadataId = resp.ManyToManyRelationshipId;

                entitiesToPublish.Add(entity1Logical);
                if (!string.Equals(entity2Logical, entity1Logical, StringComparison.OrdinalIgnoreCase))
                    entitiesToPublish.Add(entity2Logical);
            }

            foreach (var ent in entitiesToPublish)
                EntityParserHelper.InvalidateAttributeMetadata(orgService, ent);
            if (!string.IsNullOrWhiteSpace(intersectEntity))
                EntityParserHelper.InvalidateAttributeMetadata(orgService, intersectEntity);

            var published = PublishHelper.PublishEntities(context, orgService, entitiesToPublish);

            // Restore captured links only where BOTH endpoints still exist
            var restoredLinks = 0;
            var skippedMissingEndpoints = 0;
            var failedLinks = 0;
            var existsCache = new Dictionary<(string Entity, Guid Id), bool>();

            bool EndpointExists(string entityName, Guid id)
            {
                var key = (entityName.ToLowerInvariant(), id);
                if (existsCache.TryGetValue(key, out var cached))
                    return cached;

                try
                {
                    var rec = orgService.Retrieve(entityName, id, new ColumnSet(false));
                    var exists = rec != null;
                    existsCache[key] = exists;
                    return exists;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    existsCache[key] = false;
                    return false;
                }
                catch
                {
                    existsCache[key] = false;
                    return false;
                }
            }

            foreach (var link in capturedLinks)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var sourceEntity = isOneToMany ? referencingEntity! : entity1Logical!;
                var targetEntity = isOneToMany ? referencedEntity! : entity2Logical!;

                if (!EndpointExists(sourceEntity, link.SourceId) || !EndpointExists(targetEntity, link.TargetId))
                {
                    skippedMissingEndpoints++;
                    continue;
                }

                try
                {
                    if (isOneToMany)
                    {
                        var updateEntity = new Entity(referencingEntity!, link.SourceId)
                        {
                            [lookupAttrLogical!] = new EntityReference(referencedEntity!, link.TargetId)
                        };
                        DataverseMutationExecutor.Execute(context, orgService, new UpdateRequest { Target = updateEntity });
                    }
                    else
                    {
                        var rel = new Relationship(relationshipName);
                        if (string.Equals(entity1Logical, entity2Logical, StringComparison.OrdinalIgnoreCase))
                            rel.PrimaryEntityRole = EntityRole.Referencing;

                        DataverseMutationExecutor.Execute(context, orgService, new AssociateRequest
                        {
                            Target = new EntityReference(entity1Logical!, link.SourceId),
                            Relationship = rel,
                            RelatedEntities = new EntityReferenceCollection
                            {
                                new EntityReference(entity2Logical!, link.TargetId)
                            }
                        });
                    }

                    restoredLinks++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failedLinks++;
                    warnings.Add($"Failed to restore link ({link.SourceId:D} -> {link.TargetId:D}): {ex.Message}");
                }
            }

            warnings.Insert(0,
                $"MetadataId changed after recreation (original: '{originalMetadataId ?? "unknown"}' -> new: '{newMetadataId:D}'). Any solution components referencing the old MetadataId must be updated.");

            if (linkDataIncomplete)
                warnings.Add(BuildIncompleteLinkWarning(linksTruncated, linksMissingReason));

            if (skippedMissingEndpoints > 0)
                warnings.Add($"Skipped {skippedMissingEndpoints} link(s) because one or both endpoint records no longer exist.");

            if (PublishHelper.Failed(published))
                warnings.Add($"Publishing affected table(s) ({string.Join(", ", entitiesToPublish)}) failed.");

            var isPartial = linkDataIncomplete || skippedMissingEndpoints > 0 || failedLinks > 0 || PublishHelper.Failed(published);

            var structured = new ManageRelationshipResult
            {
                Action = "undo",
                RelationshipName = relationshipName,
                RelationshipType = relationshipType,
                ReferencedEntity = referencedEntity,
                ReferencingEntity = referencingEntity,
                LookupAttributeName = lookupAttrLogical,
                Entity1 = entity1Logical,
                Entity2 = entity2Logical,
                IntersectEntityName = intersectEntity,
                MetadataId = newMetadataId.ToString("D"),
                OriginalMetadataId = originalMetadataId,
                MetadataIdChanged = true,
                SolutionName = resolvedSolutionUniqueName,
                RestoredFromBackup = loaded.ResolvedPath,
                LinksCaptured = capturedLinks.Count,
                LinksTruncated = linksTruncated,
                LinksMissingReason = linksMissingReason,
                RestoredLinks = restoredLinks,
                SkippedMissingEndpointLinks = skippedMissingEndpoints,
                FailedLinks = failedLinks > 0 ? failedLinks : null,
                Published = published,
                Warnings = warnings,
                Status = isPartial ? "partial" : "undone"
            };

            if (isPartial)
            {
                var summary =
                    $"Partially restored {relationshipType} relationship '{relationshipName}' (new MetadataId '{newMetadataId:D}', metadataIdChanged=true): " +
                    $"restored {restoredLinks} link(s), skipped {skippedMissingEndpoints} missing-endpoint link(s)" +
                    (failedLinks > 0 ? $", failed {failedLinks} link(s)" : "") +
                    (linkDataIncomplete ? $". Link data incomplete: {BuildIncompleteLinkWarning(linksTruncated, linksMissingReason)}" : ".");
                return McpToolResults.Partial(summary, structured);
            }

            return McpToolResults.Success(
                $"Restored {relationshipType} relationship '{relationshipName}' (new MetadataId '{newMetadataId:D}', metadataIdChanged=true) and {restoredLinks} link(s) from '{loaded.ResolvedPath}'.{(published ? "" : " " + PublishHelper.Skipped)}",
                structured);
        }

        private static (List<LinkPair> Links, bool Truncated, string? MissingReason, bool Incomplete) ParseLinkSnapshot(JsonElement data)
        {
            var links = new List<LinkPair>();
            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "linkSnapshot", out var ls) ||
                ls.ValueKind != JsonValueKind.Object)
            {
                return (links, false, "Backup snapshot does not contain captured relationship link data.", true);
            }

            var truncated = McpUndoPipeline.GetBool(ls, "linksTruncated") ?? false;
            var missingReason = McpUndoPipeline.GetString(ls, "linksMissingReason");
            var captureAttempted = McpUndoPipeline.GetBool(ls, "captureAttempted") ?? false;

            var hasLinksArray = McpUndoPipeline.TryGetPropertyIgnoreCase(ls, "links", out var linksEl) &&
                                linksEl.ValueKind == JsonValueKind.Array;

            if (hasLinksArray)
            {
                foreach (var item in linksEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                        continue;
                    var src = McpUndoPipeline.GetGuid(item, "sourceId");
                    var tgt = McpUndoPipeline.GetGuid(item, "targetId");
                    if (src.HasValue && tgt.HasValue)
                        links.Add(new LinkPair(src.Value, tgt.Value));
                }
            }

            var incomplete = !hasLinksArray || !captureAttempted || truncated || !string.IsNullOrWhiteSpace(missingReason);
            if (!hasLinksArray && string.IsNullOrWhiteSpace(missingReason))
                missingReason = "Backup snapshot 'linkSnapshot' is missing the 'links' array.";
            else if (!captureAttempted && string.IsNullOrWhiteSpace(missingReason))
                missingReason = "Relationship link capture was not performed during delete.";

            return (links, truncated, missingReason, incomplete);
        }

        private static string BuildIncompleteLinkWarning(bool truncated, string? missingReason)
        {
            if (!string.IsNullOrWhiteSpace(missingReason))
                return $"Relationship link data is incomplete ({missingReason}); cannot guarantee full link restoration.";
            if (truncated)
                return $"Relationship link capture was truncated at {MaxCapturedLinks} records; additional links were not backed up and could not be restored.";
            return "Relationship link data is missing from the backup snapshot; only schema could be recreated.";
        }

        private static CascadeConfiguration DeserializeCascadeConfiguration(JsonElement oneToManyEl)
        {
            var config = new CascadeConfiguration
            {
                Assign = CascadeType.NoCascade,
                Delete = CascadeType.RemoveLink,
                Merge = CascadeType.NoCascade,
                Reparent = CascadeType.NoCascade,
                Share = CascadeType.NoCascade,
                Unshare = CascadeType.NoCascade
            };

            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(oneToManyEl, "cascade", out var cEl) ||
                cEl.ValueKind != JsonValueKind.Object)
                return config;

            if (TryParseNullableCascade(McpUndoPipeline.GetString(cEl, "assign"), out var assign)) config.Assign = assign;
            if (TryParseNullableCascade(McpUndoPipeline.GetString(cEl, "delete"), out var del)) config.Delete = del;
            if (TryParseNullableCascade(McpUndoPipeline.GetString(cEl, "merge"), out var merge)) config.Merge = merge;
            if (TryParseNullableCascade(McpUndoPipeline.GetString(cEl, "reparent"), out var rep)) config.Reparent = rep;
            if (TryParseNullableCascade(McpUndoPipeline.GetString(cEl, "share"), out var share)) config.Share = share;
            if (TryParseNullableCascade(McpUndoPipeline.GetString(cEl, "unshare"), out var unshare)) config.Unshare = unshare;

            // Only restore RollupView if it is in the valid allowlist; never set Archive (internal).
            var rollupStr = McpUndoPipeline.GetString(cEl, "rollupView");
            if (TryParseRollupView(rollupStr, out var rollupVal, out _) && rollupVal.HasValue)
                config.RollupView = rollupVal.Value;

            return config;
        }

        private static bool TryParseNullableCascade(string? raw, out CascadeType value)
        {
            value = CascadeType.NoCascade;
            if (string.IsNullOrWhiteSpace(raw))
                return false;
            try
            {
                var parsed = ManageRelationshipTool.ParseCascadeType(raw);
                if (parsed.HasValue)
                {
                    value = parsed.Value;
                    return true;
                }
            }
            catch
            {
                // ignore invalid values from legacy backups
            }
            return false;
        }

        private static AssociatedMenuConfiguration DeserializeMenuConfiguration(JsonElement parentEl, string propertyName)
        {
            var menu = new AssociatedMenuConfiguration
            {
                Behavior = AssociatedMenuBehavior.UseCollectionName,
                Group = AssociatedMenuGroup.Details,
                Order = 10000
            };

            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(parentEl, propertyName, out var mEl) ||
                mEl.ValueKind != JsonValueKind.Object)
                return menu;

            var behaviorStr = McpUndoPipeline.GetString(mEl, "behavior");
            if (!string.IsNullOrWhiteSpace(behaviorStr))
            {
                try { menu.Behavior = ManageRelationshipTool.ParseMenuBehavior(behaviorStr); } catch { }
            }

            var groupStr = McpUndoPipeline.GetString(mEl, "group");
            if (!string.IsNullOrWhiteSpace(groupStr))
            {
                try { menu.Group = ManageRelationshipTool.ParseMenuGroup(groupStr); } catch { }
            }

            var order = McpUndoPipeline.GetInt(mEl, "order");
            if (order.HasValue)
                menu.Order = order.Value;

            var label = DeserializeLabel(mEl, "labels");
            if (label != null)
                menu.Label = label;

            return menu;
        }

        private static Label? DeserializeLabel(JsonElement parentEl, string propertyName)
        {
            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(parentEl, propertyName, out var labelsEl) ||
                labelsEl.ValueKind != JsonValueKind.Array)
                return null;

            Label? result = null;
            foreach (var item in labelsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                var lcid = McpUndoPipeline.GetInt(item, "lcid") ?? DefaultLcid;
                var text = McpUndoPipeline.GetString(item, "label");
                if (string.IsNullOrWhiteSpace(text))
                    continue;

                if (result == null)
                    result = new Label(text, lcid);
                else
                    result.LocalizedLabels.Add(new LocalizedLabel(text, lcid));
            }
            return result;
        }

        private static LookupAttributeMetadata DeserializeLookupMetadata(JsonElement oneToManyEl, string fallbackAttrName)
        {
            var schemaName = fallbackAttrName;
            var logicalName = fallbackAttrName.ToLowerInvariant();
            Label? displayName = null;
            Label? description = null;
            var requiredLevel = AttributeRequiredLevel.None;

            if (McpUndoPipeline.TryGetPropertyIgnoreCase(oneToManyEl, "lookupAttribute", out var attrEl) &&
                attrEl.ValueKind == JsonValueKind.Object)
            {
                schemaName = McpUndoPipeline.GetString(attrEl, "schemaName") ?? schemaName;
                logicalName = McpUndoPipeline.GetString(attrEl, "logicalName") ?? schemaName.ToLowerInvariant();
                displayName = DeserializeLabel(attrEl, "displayNameLabels");
                if (displayName == null)
                {
                    var displayStr = McpUndoPipeline.GetString(attrEl, "displayName");
                    if (!string.IsNullOrWhiteSpace(displayStr))
                        displayName = new Label(displayStr, DefaultLcid);
                }
                description = DeserializeLabel(attrEl, "descriptionLabels");

                var reqStr = McpUndoPipeline.GetString(attrEl, "requiredLevel");
                if (!string.IsNullOrWhiteSpace(reqStr) && Enum.TryParse<AttributeRequiredLevel>(reqStr, true, out var parsedReq))
                    requiredLevel = parsedReq;
            }

            return new LookupAttributeMetadata
            {
                SchemaName = schemaName,
                LogicalName = logicalName,
                DisplayName = displayName ?? new Label(schemaName, DefaultLcid),
                Description = description,
                RequiredLevel = new AttributeRequiredLevelManagedProperty(requiredLevel)
            };
        }
    }
}
