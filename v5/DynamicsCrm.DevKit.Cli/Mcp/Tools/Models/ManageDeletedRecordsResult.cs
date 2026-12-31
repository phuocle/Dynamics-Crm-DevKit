using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Models
{
    /// <summary>
    /// Result of <c>manage_deleted_records</c> for actions list/detail/restore/status.
    /// All string/bool/int properties are null-aware — properties with null values are
    /// omitted from JSON output to keep the payload compact.
    /// </summary>
    internal sealed class ManageDeletedRecordsResult
    {
        [JsonPropertyName("action")]
        public string Action { get; set; }

        // ---- Common (list/detail/restore) ----

        [JsonPropertyName("entityName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EntityName { get; set; }

        [JsonPropertyName("entityDisplayName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EntityDisplayName { get; set; }

        [JsonPropertyName("timeScope")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TimeScope { get; set; }

        [JsonPropertyName("totalCount")]
        public int TotalCount { get; set; }

        [JsonPropertyName("records")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<DeletedRecordEntry> Records { get; set; }

        [JsonPropertyName("filePath")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FilePath { get; set; }

        [JsonPropertyName("recordsTruncated")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? RecordsTruncated { get; set; }

        [JsonPropertyName("recordsPreviewCount")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? RecordsPreviewCount { get; set; }

        [JsonPropertyName("hasMore")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? HasMore { get; set; }

        [JsonPropertyName("pagingCookie")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string PagingCookie { get; set; }

        // ---- Detail only ----

        [JsonPropertyName("recordId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RecordId { get; set; }

        [JsonPropertyName("recordName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RecordName { get; set; }

        [JsonPropertyName("modifiedOn")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ModifiedOn { get; set; }

        [JsonPropertyName("createdOn")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string CreatedOn { get; set; }

        [JsonPropertyName("expiresOn")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ExpiresOn { get; set; }

        [JsonPropertyName("attributes")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string> Attributes { get; set; }

        [JsonPropertyName("notFound")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? NotFound { get; set; }

        [JsonPropertyName("notFoundHint")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string NotFoundHint { get; set; }

        // ---- Status only ----

        [JsonPropertyName("softDeleteSupported")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? SoftDeleteSupported { get; set; }

        [JsonPropertyName("maxRetentionDays")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? MaxRetentionDays { get; set; }

        [JsonPropertyName("currentRetentionDays")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CurrentRetentionDays { get; set; }

        [JsonPropertyName("enabledTableCount")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? EnabledTableCount { get; set; }

        [JsonPropertyName("dataverseVersion")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DataverseVersion { get; set; }

        [JsonPropertyName("deletedCount")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? DeletedCount { get; set; }

        [JsonPropertyName("status")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Status { get; set; }

        [JsonPropertyName("executed")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Executed { get; set; }

        [JsonPropertyName("supported")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Supported { get; set; }

        [JsonPropertyName("reason")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Reason { get; set; }

        [JsonPropertyName("transport")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Transport { get; set; }

        [JsonPropertyName("dataverseErrorCode")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DataverseErrorCode { get; set; }

        [JsonPropertyName("dataverseMessage")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string DataverseMessage { get; set; }

        [JsonPropertyName("httpStatusCode")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? HttpStatusCode { get; set; }

        [JsonPropertyName("requestMethod")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RequestMethod { get; set; }

        [JsonPropertyName("requestUrl")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RequestUrl { get; set; }

        [JsonPropertyName("requestPayload")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RequestPayload { get; set; }

        // ---- Turn on / turn off only ----

        [JsonPropertyName("previousValue")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? PreviousValue { get; set; }

        [JsonPropertyName("newValue")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? NewValue { get; set; }

        // ---- Restore only ----

        [JsonPropertyName("totalRequested")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? TotalRequested { get; set; }

        [JsonPropertyName("restored")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Restored { get; set; }

        [JsonPropertyName("failed")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Failed { get; set; }

        [JsonPropertyName("results")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<RestoreResultEntry> Results { get; set; }

        // ---- Warnings (any action) ----

        [JsonPropertyName("warnings")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> Warnings { get; set; }
    }

    /// <summary>
    /// One row in the list of soft-deleted records.
    /// </summary>
    internal sealed class DeletedRecordEntry
    {
        [JsonPropertyName("recordId")]
        public string RecordId { get; set; }

        [JsonPropertyName("recordName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RecordName { get; set; }

        // Bin records (datasource="bin") do NOT expose system fields like deletedon/deletedby
        // (verified via probe — only entity attributes are returned). modifiedOn is the closest
        // proxy for "when the record was deleted" since delete is a final update operation.
        [JsonPropertyName("modifiedOn")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ModifiedOn { get; set; }

        [JsonPropertyName("createdOn")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string CreatedOn { get; set; }

        [JsonPropertyName("modifiedBy")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ModifiedBy { get; set; }

        [JsonPropertyName("expiresOn")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ExpiresOn { get; set; }

        [JsonPropertyName("canRestore")]
        public bool CanRestore { get; set; } = true;
    }

    /// <summary>
    /// Per-record outcome of a restore operation.
    /// </summary>
    internal sealed class RestoreResultEntry
    {
        [JsonPropertyName("recordId")]
        public string RecordId { get; set; }

        /// <summary>
        /// "not_executed", "restored" (success), or "failed" (per-record error).
        /// </summary>
        [JsonPropertyName("status")]
        public string Status { get; set; }

        [JsonPropertyName("message")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Message { get; set; }

        [JsonPropertyName("restoredRecordId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RestoredRecordId { get; set; }
    }
}
