using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Models
{
    /// <summary>
    /// Full table options and flags snapshot emitted only for detail_level='full'.
    /// Properties intentionally omit JsonIgnore(WhenWritingNull) so callers can distinguish
    /// null (missing/unset) from false, true, and empty string "".
    /// </summary>
    internal sealed class TableOptionsEntry
    {
        [JsonPropertyName("isQuickCreateEnabled")]
        public bool? IsQuickCreateEnabled { get; set; }

        [JsonPropertyName("isDuplicateDetectionEnabled")]
        public bool? IsDuplicateDetectionEnabled { get; set; }

        [JsonPropertyName("isDocumentManagementEnabled")]
        public bool? IsDocumentManagementEnabled { get; set; }

        [JsonPropertyName("isAccessTeamsEnabled")]
        public bool? IsAccessTeamsEnabled { get; set; }

        [JsonPropertyName("isOneNoteIntegrationEnabled")]
        public bool? IsOneNoteIntegrationEnabled { get; set; }

        [JsonPropertyName("isMailMergeEnabled")]
        public bool? IsMailMergeEnabled { get; set; }

        [JsonPropertyName("isVisibleInMobile")]
        public bool? IsVisibleInMobile { get; set; }

        [JsonPropertyName("isVisibleInMobileClient")]
        public bool? IsVisibleInMobileClient { get; set; }

        [JsonPropertyName("isReadOnlyInMobileClient")]
        public bool? IsReadOnlyInMobileClient { get; set; }

        [JsonPropertyName("isAvailableOffline")]
        public bool? IsAvailableOffline { get; set; }

        [JsonPropertyName("isMobileOfflineEnabled")]
        public bool? IsMobileOfflineEnabled { get; set; }

        [JsonPropertyName("isCustomHelpEnabled")]
        public bool? IsCustomHelpEnabled { get; set; }

        [JsonPropertyName("customHelpUrl")]
        public string CustomHelpUrl { get; set; }

        [JsonPropertyName("isRetentionEnabled")]
        public bool? IsRetentionEnabled { get; set; }

        [JsonPropertyName("isArchivalEnabled")]
        public bool? IsArchivalEnabled { get; set; }

        [JsonPropertyName("isInteractionCentricEnabled")]
        public bool? IsInteractionCentricEnabled { get; set; }

        [JsonPropertyName("isAuditEnabled")]
        public bool? IsAuditEnabled { get; set; }

        [JsonPropertyName("enforceStateTransitions")]
        public bool? EnforceStateTransitions { get; set; }

        [JsonPropertyName("iconVectorName")]
        public string IconVectorName { get; set; }

        [JsonPropertyName("iconSmallName")]
        public string IconSmallName { get; set; }

        [JsonPropertyName("iconMediumName")]
        public string IconMediumName { get; set; }

        [JsonPropertyName("iconLargeName")]
        public string IconLargeName { get; set; }

        [JsonPropertyName("isReadingPaneEnabled")]
        public bool? IsReadingPaneEnabled { get; set; }

        [JsonPropertyName("isValidForAdvancedFind")]
        public bool? IsValidForAdvancedFind { get; set; }

        [JsonPropertyName("isKnowledgeManagementEnabled")]
        public bool? IsKnowledgeManagementEnabled { get; set; }

        [JsonPropertyName("autoRouteToOwnerQueue")]
        public bool? AutoRouteToOwnerQueue { get; set; }

        [JsonPropertyName("isValidForQueue")]
        public bool? IsValidForQueue { get; set; }

        [JsonPropertyName("isMsTeamsIntegrationEnabled")]
        public bool? IsMsTeamsIntegrationEnabled { get; set; }

        [JsonPropertyName("isEnabledForExternalChannels")]
        public bool? IsEnabledForExternalChannels { get; set; }

        [JsonPropertyName("hasEmailAddresses")]
        public bool? HasEmailAddresses { get; set; }

        [JsonPropertyName("isActivityParty")]
        public bool? IsActivityParty { get; set; }
    }

    internal sealed class ManagedPropertyEntry
    {
        [JsonPropertyName("value")]
        public bool? Value { get; set; }

        [JsonPropertyName("canBeChanged")]
        public bool? CanBeChanged { get; set; }

        [JsonPropertyName("writable")]
        public bool Writable { get; set; }
    }

    /// <summary>
    /// Preserves all four table icon web resource names without collapsing empty string "" to null.
    /// </summary>
    internal sealed class TableIconsEntry
    {
        [JsonPropertyName("iconVectorName")]
        public string IconVectorName { get; set; }

        [JsonPropertyName("iconSmallName")]
        public string IconSmallName { get; set; }

        [JsonPropertyName("iconMediumName")]
        public string IconMediumName { get; set; }

        [JsonPropertyName("iconLargeName")]
        public string IconLargeName { get; set; }
    }
}
