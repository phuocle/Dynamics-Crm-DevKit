#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    internal static class TableOptionsHelper
    {
        private sealed record ManagedPropertyDescriptor(
            string Name,
            bool Writable,
            Func<EntityMetadata, BooleanManagedProperty?> Read,
            Action<EntityMetadata, BooleanManagedProperty>? Write);

        // Allowlist derived from EntityMetadata BooleanManagedProperty members.
        // Only the 11 properties with public setters on EntityMetadata are writable;
        // the 3 relationship capability flags are read-only in the Dataverse SDK.
        private static readonly ManagedPropertyDescriptor[] AllManagedProperties =
        [
            new(nameof(EntityMetadata.IsCustomizable), true, m => m.IsCustomizable, (m, v) => m.IsCustomizable = v),
            new(nameof(EntityMetadata.CanCreateAttributes), true, m => m.CanCreateAttributes, (m, v) => m.CanCreateAttributes = v),
            new(nameof(EntityMetadata.CanCreateViews), true, m => m.CanCreateViews, (m, v) => m.CanCreateViews = v),
            new(nameof(EntityMetadata.CanCreateForms), true, m => m.CanCreateForms, (m, v) => m.CanCreateForms = v),
            new(nameof(EntityMetadata.CanCreateCharts), true, m => m.CanCreateCharts, (m, v) => m.CanCreateCharts = v),
            new(nameof(EntityMetadata.CanModifyAdditionalSettings), true, m => m.CanModifyAdditionalSettings, (m, v) => m.CanModifyAdditionalSettings = v),
            new(nameof(EntityMetadata.CanChangeHierarchicalRelationship), true, m => m.CanChangeHierarchicalRelationship, (m, v) => m.CanChangeHierarchicalRelationship = v),
            new(nameof(EntityMetadata.CanEnableSyncToExternalSearchIndex), true, m => m.CanEnableSyncToExternalSearchIndex, (m, v) => m.CanEnableSyncToExternalSearchIndex = v),
            new(nameof(EntityMetadata.CanChangeTrackingBeEnabled), true, m => m.CanChangeTrackingBeEnabled, (m, v) => m.CanChangeTrackingBeEnabled = v),
            new(nameof(EntityMetadata.IsRenameable), true, m => m.IsRenameable, (m, v) => m.IsRenameable = v),
            new(nameof(EntityMetadata.IsMappable), true, m => m.IsMappable, (m, v) => m.IsMappable = v),
            new(nameof(EntityMetadata.CanBePrimaryEntityInRelationship), false, m => m.CanBePrimaryEntityInRelationship, null),
            new(nameof(EntityMetadata.CanBeRelatedEntityInRelationship), false, m => m.CanBeRelatedEntityInRelationship, null),
            new(nameof(EntityMetadata.CanBeInManyToMany), false, m => m.CanBeInManyToMany, null)
        ];

        private static readonly Dictionary<string, ManagedPropertyDescriptor> ManagedPropertyLookup =
            AllManagedProperties.ToDictionary(d => d.Name, d => d, StringComparer.OrdinalIgnoreCase);

        internal static readonly string[] WritableManagedPropertyNames =
            AllManagedProperties.Where(d => d.Writable).Select(d => d.Name).ToArray();

        private static readonly HashSet<string> AllowedLegacyIconExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".ico", ".gif", ".jpg", ".jpeg"
        };

        // Dataverse webresourcetype option values: 5=PNG, 6=JPG, 7=GIF, 10=ICO
        private static readonly HashSet<int> AllowedLegacyIconWebResourceTypes = [5, 6, 7, 10];

        internal static TableOptionsEntry BuildTableOptions(EntityMetadata metadata) => new()
        {
            IsQuickCreateEnabled = metadata.IsQuickCreateEnabled,
            IsDuplicateDetectionEnabled = metadata.IsDuplicateDetectionEnabled?.Value,
            IsDocumentManagementEnabled = metadata.IsDocumentManagementEnabled,
            IsAccessTeamsEnabled = metadata.AutoCreateAccessTeams,
            IsOneNoteIntegrationEnabled = metadata.IsOneNoteIntegrationEnabled,
            IsMailMergeEnabled = metadata.IsMailMergeEnabled?.Value,
            IsVisibleInMobile = metadata.IsVisibleInMobile?.Value,
            IsVisibleInMobileClient = metadata.IsVisibleInMobileClient?.Value,
            IsReadOnlyInMobileClient = metadata.IsReadOnlyInMobileClient?.Value,
            IsAvailableOffline = metadata.IsAvailableOffline,
            IsMobileOfflineEnabled = metadata.IsOfflineInMobileClient?.Value,
            IsCustomHelpEnabled = metadata.EntityHelpUrlEnabled,
            CustomHelpUrl = metadata.EntityHelpUrl,
            IsRetentionEnabled = metadata.IsRetentionEnabled,
            IsArchivalEnabled = metadata.IsArchivalEnabled,
            IsInteractionCentricEnabled = metadata.IsInteractionCentricEnabled,
            IsAuditEnabled = metadata.IsAuditEnabled?.Value,
            EnforceStateTransitions = metadata.EnforceStateTransitions,
            IconVectorName = metadata.IconVectorName,
            IconSmallName = metadata.IconSmallName,
            IconMediumName = metadata.IconMediumName,
            IconLargeName = metadata.IconLargeName,
            IsReadingPaneEnabled = metadata.IsReadingPaneEnabled,
            IsValidForAdvancedFind = metadata.IsValidForAdvancedFind,
            IsKnowledgeManagementEnabled = metadata.IsKnowledgeManagementEnabled,
            AutoRouteToOwnerQueue = metadata.AutoRouteToOwnerQueue,
            IsValidForQueue = metadata.IsValidForQueue?.Value,
            IsMsTeamsIntegrationEnabled = metadata.IsMSTeamsIntegrationEnabled,
            IsEnabledForExternalChannels = metadata.IsEnabledForExternalChannels,
            HasEmailAddresses = metadata.HasEmailAddresses,
            IsActivityParty = metadata.IsActivityParty
        };

        internal static TableIconsEntry BuildIcons(EntityMetadata metadata) => new()
        {
            IconVectorName = metadata.IconVectorName,
            IconSmallName = metadata.IconSmallName,
            IconMediumName = metadata.IconMediumName,
            IconLargeName = metadata.IconLargeName
        };

        internal static Dictionary<string, ManagedPropertyEntry> BuildManagedProperties(EntityMetadata metadata)
        {
            var result = new Dictionary<string, ManagedPropertyEntry>(StringComparer.Ordinal);
            foreach (var desc in AllManagedProperties)
            {
                var prop = desc.Read(metadata);
                result[desc.Name] = new ManagedPropertyEntry
                {
                    Value = prop?.Value,
                    CanBeChanged = prop?.CanBeChanged,
                    Writable = desc.Writable
                };
            }
            return result;
        }

        internal static string[] PendingOptionChanges(EntityMetadata? draft, EntityMetadata? published)
        {
            if (draft == null || published == null)
                return [];

            var d = BuildTableOptions(draft);
            var p = BuildTableOptions(published);
            var diffs = new List<string>();

            void CheckBool(string key, bool? dv, bool? pv)
            {
                if (dv != pv) diffs.Add(key);
            }

            void CheckStr(string key, string? dv, string? pv)
            {
                if (!string.Equals(dv, pv, StringComparison.Ordinal)) diffs.Add(key);
            }

            CheckBool("isQuickCreateEnabled", d.IsQuickCreateEnabled, p.IsQuickCreateEnabled);
            CheckBool("isDuplicateDetectionEnabled", d.IsDuplicateDetectionEnabled, p.IsDuplicateDetectionEnabled);
            CheckBool("isDocumentManagementEnabled", d.IsDocumentManagementEnabled, p.IsDocumentManagementEnabled);
            CheckBool("isAccessTeamsEnabled", d.IsAccessTeamsEnabled, p.IsAccessTeamsEnabled);
            CheckBool("isOneNoteIntegrationEnabled", d.IsOneNoteIntegrationEnabled, p.IsOneNoteIntegrationEnabled);
            CheckBool("isMailMergeEnabled", d.IsMailMergeEnabled, p.IsMailMergeEnabled);
            CheckBool("isVisibleInMobile", d.IsVisibleInMobile, p.IsVisibleInMobile);
            CheckBool("isVisibleInMobileClient", d.IsVisibleInMobileClient, p.IsVisibleInMobileClient);
            CheckBool("isReadOnlyInMobileClient", d.IsReadOnlyInMobileClient, p.IsReadOnlyInMobileClient);
            CheckBool("isAvailableOffline", d.IsAvailableOffline, p.IsAvailableOffline);
            CheckBool("isMobileOfflineEnabled", d.IsMobileOfflineEnabled, p.IsMobileOfflineEnabled);
            CheckBool("isCustomHelpEnabled", d.IsCustomHelpEnabled, p.IsCustomHelpEnabled);
            CheckStr("customHelpUrl", d.CustomHelpUrl, p.CustomHelpUrl);
            CheckBool("isRetentionEnabled", d.IsRetentionEnabled, p.IsRetentionEnabled);
            CheckBool("isArchivalEnabled", d.IsArchivalEnabled, p.IsArchivalEnabled);
            CheckBool("isInteractionCentricEnabled", d.IsInteractionCentricEnabled, p.IsInteractionCentricEnabled);
            CheckBool("isAuditEnabled", d.IsAuditEnabled, p.IsAuditEnabled);
            CheckBool("enforceStateTransitions", d.EnforceStateTransitions, p.EnforceStateTransitions);
            CheckStr("iconVectorName", d.IconVectorName, p.IconVectorName);
            CheckStr("iconSmallName", d.IconSmallName, p.IconSmallName);
            CheckStr("iconMediumName", d.IconMediumName, p.IconMediumName);
            CheckStr("iconLargeName", d.IconLargeName, p.IconLargeName);
            CheckBool("isReadingPaneEnabled", d.IsReadingPaneEnabled, p.IsReadingPaneEnabled);
            CheckBool("isValidForAdvancedFind", d.IsValidForAdvancedFind, p.IsValidForAdvancedFind);
            CheckBool("isKnowledgeManagementEnabled", d.IsKnowledgeManagementEnabled, p.IsKnowledgeManagementEnabled);
            CheckBool("autoRouteToOwnerQueue", d.AutoRouteToOwnerQueue, p.AutoRouteToOwnerQueue);
            CheckBool("isValidForQueue", d.IsValidForQueue, p.IsValidForQueue);
            CheckBool("isMsTeamsIntegrationEnabled", d.IsMsTeamsIntegrationEnabled, p.IsMsTeamsIntegrationEnabled);
            CheckBool("isEnabledForExternalChannels", d.IsEnabledForExternalChannels, p.IsEnabledForExternalChannels);
            CheckBool("hasEmailAddresses", d.HasEmailAddresses, p.HasEmailAddresses);
            CheckBool("isActivityParty", d.IsActivityParty, p.IsActivityParty);

            return diffs.ToArray();
        }

        internal static CallToolResult? ValidateLegacyIconName(IOrganizationService? orgService, string paramName, string value)
        {
            if (string.IsNullOrEmpty(value))
                return null;

            if (Guid.TryParse(value, out _))
                return McpToolResults.Error(
                    $"'{paramName}' must be a web resource name (e.g. 'dev_/icons/table_16.png'), not a GUID.",
                    "Pass the web resource unique name, not its webresourceid GUID.");

            if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                value.Contains(";base64,", StringComparison.OrdinalIgnoreCase) ||
                value.Any(char.IsWhiteSpace) ||
                value.Any(char.IsControl) ||
                LooksLikeRawBase64(value))
                return McpToolResults.Error(
                    $"'{paramName}' must be a web resource name, not binary data or a data URI/base64 payload.",
                    "Upload the image as a web resource first, then pass its web resource name.");

            var ext = Path.GetExtension(value);
            if (!string.IsNullOrEmpty(ext) && !AllowedLegacyIconExtensions.Contains(ext))
                return McpToolResults.Error(
                    $"'{paramName}' ('{value}') has unsupported extension '{ext}' for a legacy table icon. Supported image formats: PNG, ICO, GIF, JPG/JPEG.",
                    "Use a PNG, ICO, GIF, or JPG web resource for legacy icons, or use icon_vector_name for SVG icons.");

            var hasValidExtension = !string.IsNullOrEmpty(ext) && AllowedLegacyIconExtensions.Contains(ext);

            if (orgService != null)
            {
                try
                {
                    var query = new QueryExpression("webresource")
                    {
                        ColumnSet = new ColumnSet("name", "webresourcetype"),
                        TopCount = 1
                    };
                    query.Criteria.AddCondition("name", ConditionOperator.Equal, value);
                    var found = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
                    if (found != null)
                    {
                        var wrType = found.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value;
                        if (wrType.HasValue && !AllowedLegacyIconWebResourceTypes.Contains(wrType.Value))
                            return McpToolResults.Error(
                                $"Web resource '{value}' for '{paramName}' has webresourcetype={wrType.Value}, which is not a supported legacy icon image type (5=PNG, 6=JPG, 7=GIF, 10=ICO).",
                                "Use a PNG, JPG, GIF, or ICO web resource for legacy table icons.");
                        return null;
                    }
                }
                catch
                {
                    // Fall back to extension validation when webresource lookup is unavailable.
                }
            }

            if (!hasValidExtension)
                return McpToolResults.Error(
                    $"'{paramName}' ('{value}') does not have a recognized legacy icon image extension (.png, .ico, .gif, .jpg, .jpeg) and could not be verified as an image web resource.",
                    "Pass an existing PNG, ICO, GIF, or JPG web resource name.");

            return null;
        }

        private static bool LooksLikeRawBase64(string value)
        {
            if (value.Contains('=') || value.Contains('+'))
                return true;
            if (value.Length >= 40 && !value.Contains('.') && !value.Contains('/') && !value.Contains('_') && !value.Contains('-'))
                return true;
            return false;
        }

        internal static CallToolResult? ValidateAndApplyManagedProperties(
            JsonNode? managedPropertiesNode,
            EntityMetadata existingMetadata,
            EntityMetadata targetMetadata,
            string entityName,
            Dictionary<string, UpdateAttributeChange> structuredChanges,
            List<string> changes)
        {
            if (managedPropertiesNode == null)
                return null;

            if (managedPropertiesNode is not JsonObject obj)
                return McpToolResults.Error(
                    "managed_properties must be a JSON object mapping allowed managed property names to boolean values.",
                    $"Example: {{\"CanCreateViews\": false}}. Allowed properties: {string.Join(", ", WritableManagedPropertyNames)}.");

            if (obj.Count == 0)
                return null;

            foreach (var kvp in obj)
            {
                var key = kvp.Key?.Trim() ?? "";
                if (!ManagedPropertyLookup.TryGetValue(key, out var desc))
                    return McpToolResults.Error(
                        $"Managed property '{key}' is not in the writable managed_properties allowlist.",
                        $"Allowed writable managed properties: {string.Join(", ", WritableManagedPropertyNames)}.");

                if (!desc.Writable || desc.Write == null)
                    return McpToolResults.Error(
                        $"Managed property '{desc.Name}' is read-only on EntityMetadata (no public setter in the Dataverse SDK) and cannot be updated.",
                        $"Allowed writable managed properties: {string.Join(", ", WritableManagedPropertyNames)}.");

                if (kvp.Value is not JsonValue jval || jval.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                    return McpToolResults.Error(
                        $"managed_properties.{desc.Name} must be a JSON boolean (true or false). CanBeChanged cannot be modified.",
                        $"Pass a boolean value, e.g. {{\"{desc.Name}\": false}}.");

                var requestedValue = jval.GetValue<bool>();
                var existingProp = desc.Read(existingMetadata);
                if (existingProp == null)
                    return McpToolResults.Error(
                        $"Cannot update managed property '{desc.Name}' on table '{entityName}': current managed property metadata (including CanBeChanged) is unavailable.",
                        "Inspect the table with detail_level='full' to verify managed property availability.");

                if (!existingProp.CanBeChanged)
                    return McpToolResults.Error(
                        $"Cannot update managed property '{desc.Name}' on table '{entityName}': CanBeChanged is false (current value={existingProp.Value.ToString().ToLowerInvariant()}, canBeChanged=false).",
                        "Only managed properties with CanBeChanged=true can be modified. CanBeChanged itself is never changed.");

                if (existingProp.Value != requestedValue)
                {
                    // Preserve CanBeChanged as-is; never modify CanBeChanged.
                    desc.Write(targetMetadata, new BooleanManagedProperty(requestedValue) { CanBeChanged = existingProp.CanBeChanged });
                    var oldStr = existingProp.Value.ToString().ToLowerInvariant();
                    var newStr = requestedValue.ToString().ToLowerInvariant();
                    changes.Add($"managedProperties.{desc.Name}: {oldStr} -> {newStr}");
                    structuredChanges[$"managedProperties.{desc.Name}"] = new UpdateAttributeChange
                    {
                        OldValue = oldStr,
                        NewValue = newStr
                    };
                }
            }

            return null;
        }
    }
}
