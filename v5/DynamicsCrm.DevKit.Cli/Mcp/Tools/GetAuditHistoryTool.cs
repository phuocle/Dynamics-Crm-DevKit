using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Text.RegularExpressions;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class GetAuditHistoryTool : McpToolBase
    {
        private readonly IOrganizationService _orgService;
        private const int PagingPageSize = 5000;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public GetAuditHistoryTool(IOrganizationService orgService) : this(orgService, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public GetAuditHistoryTool(IOrganizationService orgService, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
        }

        internal static readonly string[] AllowedOptionKeys =
        [
            "action", "audit_id", "user_filter", "operation", "action_code", "attribute_name", "from_date", "to_date"
        ];

        // Action name → int for the audit 'action' field
        private static readonly Dictionary<string, int> ActionNameMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["create"] = 1,
            ["update"] = 2,
            ["delete"] = 3,
            ["activate"] = 4,
            ["deactivate"] = 5,
            ["cascade"] = 11,
            ["merge"] = 12,
            ["assign"] = 13,
            ["share"] = 14,
            ["setstate"] = 41,
            ["modifyshare"] = 48,
            ["unshare"] = 49,
            ["user_access"] = 64,
            ["useraccess"] = 64,
            ["user_access_web"] = 64,
            ["user_access_web_services"] = 65,
            ["login"] = 64
        };

        // Multi-code action filters (e.g. login/user_access match both Web=64 and Web Services=65; share matches Share=14 and ModifyShare=48)
        private static readonly Dictionary<string, int[]> MultiActionFilterMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["user_access"] = [64, 65],
            ["useraccess"] = [64, 65],
            ["login"] = [64, 65],
            ["share"] = [14, 48]
        };

        private static readonly string[] SensitiveFieldMarkers =
        [
            "password", "passwd", "pwd", "secret", "token", "apikey", "api_key",
            "accesskey", "access_key", "privatekey", "private_key", "clientsecret",
            "client_secret", "credential", "connectionstring", "connection_string",
            "ssn", "socialsecurity", "taxid", "creditcard", "cardnumber", "cvv", "cvc",
            "passphrase", "authkey", "encryptionkey", "signingkey", "iban", "bankaccount",
            "routingnumber", "certificate"
        ];

        private static readonly Regex InlineSecretPattern = new(
            @"(?i)\b(password|passwd|pwd|clientsecret|client_secret|sharedaccesskey|accountkey|apikey|api_key|secret|token)\s*=\s*[^;\s]+",
            RegexOptions.Compiled);

        private static readonly Regex BearerTokenPattern = new(
            @"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*",
            RegexOptions.Compiled);

        // Compatibility helper for the audit query/test contract. Keep the
        // canonical action map in one place so validation and FetchXML filters
        // cannot disagree.
        private static int? ParseActionName(string operation)
        {
            if (string.IsNullOrWhiteSpace(operation)) return null;
            var trimmed = operation.Trim();
            if (ActionNameMap.TryGetValue(trimmed, out var value)) return value;
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericCode) && numericCode > 0)
                return numericCode;
            return null;
        }

        private static int[] ResolveActionFilterCodes(string operation)
        {
            if (string.IsNullOrWhiteSpace(operation)) return Array.Empty<int>();
            var trimmed = operation.Trim();
            if (MultiActionFilterMap.TryGetValue(trimmed, out var multi)) return multi;
            if (ActionNameMap.TryGetValue(trimmed, out var single)) return [single];
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericCode) && numericCode > 0)
                return [numericCode];
            return null;
        }

        
        [Description(
            "Browse audit events or inspect field-level changes for one Dataverse record.\n\n" +
            "WHEN TO USE:\n" +
            "- Identify who changed a record, when, and which logical fields changed\n" +
            "- Browse recent audited create/update/delete/state events\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_diagnostics(resource='plugin_traces') → plugin execution traces\n" +
            "- inspect_diagnostics(resource='system_jobs') → asynchronous failures\n" +
            "- inspect_metadata(resource='tables') → verify entity and attribute logical names")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("Entity Display/logical name. Required with record_id. Optional in browse mode.")] string entity_name = "",
            [Description("GUID → detail mode. Empty = browse list.")] string record_id = "",
            [Description("Last N min. Default 1440 (24h). Max 43200. Ignored if from_date set.")] int minutes_ago = 1440,
            [Description("User name (contains) or email. Empty = all users.")] string user_filter = "",
            [Description("Create, Update, Delete, Activate, Deactivate, Assign, Merge, Cascade, SetState. Empty = all.")] string operation = "",
            [Description("Detail mode only. Filter one field. Error if set without record_id.")] string attribute_name = "",
            [Description("Default 50. Max 500.")] int max_records = 50,
            [Description("ISO 8601. Overrides minutes_ago.")] string from_date = "",
            [Description("ISO 8601. With from_date. Default = now.")] string to_date = "",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new GetAuditHistoryTool(conn.OrgService);
                return System.Threading.Tasks.Task.FromResult(worker.get_audit_history(entity_name, record_id, minutes_ago, user_filter, operation, attribute_name, max_records, from_date, to_date));
            }, cancellationToken);
        }

        public CallToolResult get_audit_history(
            [Description("Entity Display/logical name. Required with record_id. Optional in browse mode.")] string entity_name = "",
            [Description("GUID → detail mode. Empty = browse list.")] string record_id = "",
            [Description("Last N min. Default 1440 (24h). Max 43200. Ignored if from_date set.")] int minutes_ago = 1440,
            [Description("User name (contains) or email. Empty = all users.")] string user_filter = "",
            [Description("Create, Update, Delete, Activate, Deactivate, Assign, Merge, Cascade, SetState. Empty = all.")] string operation = "",
            [Description("Detail mode only. Filter one field. Error if set without record_id.")] string attribute_name = "",
            [Description("Default 50. Max 500.")] int max_records = 50,
            [Description("ISO 8601. Overrides minutes_ago.")] string from_date = "",
            [Description("ISO 8601. With from_date. Default = now.")] string to_date = "")
        {
            try
            {
                return Execute(entity_name, record_id, minutes_ago, user_filter,
                    operation, attribute_name, max_records, from_date, to_date);
            }
            catch (FaultException<OrganizationServiceFault> fault)
            {
                if (IsPermissionDeniedFault(fault.Detail?.ErrorCode, fault.Detail?.Message ?? fault.Message))
                    return Error(
                        $"Permission denied reading audit history: {fault.Detail?.Message ?? fault.Message}",
                        "Verify the caller has prvReadAuditSummary / prvReadAuditHistory privileges. Do not assume audit events are absent when privileges are missing.");
                return ThrowExceptionFriendly(fault);
            }
            catch (FaultException fault)
            {
                if (IsPermissionDeniedFault(null, fault.Message))
                    return Error(
                        $"Permission denied reading audit history: {fault.Message}",
                        "Verify the caller has prvReadAuditSummary / prvReadAuditHistory privileges. Do not assume audit events are absent when privileges are missing.");
                return ThrowExceptionFriendly(fault);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        public CallToolResult get_audit_detail(string audit_id)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(audit_id) || !Guid.TryParse(audit_id.Trim(), out var parsedId) || parsedId == Guid.Empty)
                    return Error(
                        $"'{audit_id}' is not a valid audit GUID.",
                        "Pass a non-empty auditid GUID obtained from audit browse mode.");

                var response = _orgService.Execute(new RetrieveAuditDetailsRequest
                {
                    AuditId = parsedId
                });

                var auditDetail = (response as RetrieveAuditDetailsResponse)?.AuditDetail
                    ?? (response?.Results != null && response.Results.TryGetValue("AuditDetail", out var raw)
                        ? raw as AuditDetail
                        : null);

                if (auditDetail == null)
                    return Error(
                        $"Audit record '{parsedId:D}' was not found or returned no details.",
                        "Verify the auditid exists and has not been purged.");

                var audit = auditDetail.AuditRecord;
                var createdOn = audit?.GetAttributeValue<DateTime?>("createdon");
                var userRef = audit?.GetAttributeValue<EntityReference>("userid");
                var objectRef = audit?.GetAttributeValue<EntityReference>("objectid");
                var entityLogicalName = NullIfEmpty(audit?.GetAttributeValue<string>("objecttypecode"))
                    ?? NullIfEmpty(objectRef?.LogicalName);
                var actionValue = audit?.GetAttributeValue<OptionSetValue>("action")?.Value ?? 0;
                var operationValue = audit?.GetAttributeValue<OptionSetValue>("operation")?.Value ?? 0;
                var actionStr = FormatAction(actionValue);
                var operationStr = FormatOperation(operationValue);
                var timestamp = createdOn?.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

                var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var after = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var changes = new List<object>();
                var redactedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                object shareDetail = null;
                object userAccessDetail = null;

                if (auditDetail is AttributeAuditDetail attrAudit)
                {
                    var oldValues = attrAudit.OldValue?.Attributes;
                    var newValues = attrAudit.NewValue?.Attributes;
                    var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (oldValues != null) foreach (var a in oldValues) touched.Add(a.Key);
                    if (newValues != null) foreach (var a in newValues) touched.Add(a.Key);

                    var emptyMetadata = new AttributeMetadataCache();
                    foreach (var field in touched.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    {
                        object oldRaw = null, newRaw = null;
                        var hasOld = oldValues != null && oldValues.TryGetValue(field, out oldRaw);
                        var hasNew = newValues != null && newValues.TryGetValue(field, out newRaw);

                        var oldFormatted = hasOld ? CapAuditValue(FormatAttributeValue(oldRaw, attrAudit.OldValue, field, emptyMetadata)) : null;
                        var newFormatted = hasNew ? CapAuditValue(FormatAttributeValue(newRaw, attrAudit.NewValue, field, emptyMetadata)) : null;

                        var wasRedacted = false;
                        if (hasOld)
                        {
                            oldFormatted = RedactAuditValue(field, oldFormatted, out var oldRedacted);
                            if (oldRedacted) wasRedacted = true;
                            before[field] = oldFormatted;
                        }
                        if (hasNew)
                        {
                            newFormatted = RedactAuditValue(field, newFormatted, out var newRedacted);
                            if (newRedacted) wasRedacted = true;
                            after[field] = newFormatted;
                        }
                        if (wasRedacted) redactedFields.Add(field);

                        changes.Add(new
                        {
                            logicalName = field,
                            oldValue = oldFormatted,
                            newValue = newFormatted,
                            redacted = wasRedacted
                        });
                    }
                }
                else if (auditDetail is ShareAuditDetail shareAudit)
                {
                    shareDetail = new
                    {
                        principalId = shareAudit.Principal?.Id.ToString("D"),
                        principalType = shareAudit.Principal?.LogicalName,
                        principalName = NullIfEmpty(shareAudit.Principal?.Name),
                        oldPrivileges = shareAudit.OldPrivileges.ToString(),
                        newPrivileges = shareAudit.NewPrivileges.ToString()
                    };
                }
                else if (auditDetail is UserAccessAuditDetail uaAudit)
                {
                    userAccessDetail = new
                    {
                        accessTime = uaAudit.AccessTime == DateTime.MinValue
                            ? null
                            : uaAudit.AccessTime.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                        interval = uaAudit.Interval
                    };
                }

                var summary = $"Audit {parsedId:D}: {actionStr} ({operationStr})"
                    + (entityLogicalName != null ? $" on {entityLogicalName}" : "")
                    + (changes.Count > 0 ? $", {changes.Count} field change(s)" : "")
                    + (redactedFields.Count > 0 ? $", {redactedFields.Count} redacted" : "")
                    + ".";

                return Success(summary, new
                {
                    mode = "audit_detail",
                    auditId = parsedId.ToString("D"),
                    detailType = auditDetail.GetType().Name,
                    timestamp,
                    user = NullIfEmpty(userRef?.Name ?? userRef?.Id.ToString("D")),
                    action = actionStr,
                    actionCode = actionValue,
                    operation = operationStr,
                    entity = entityLogicalName,
                    recordId = objectRef?.Id.ToString("D"),
                    recordName = NullIfEmpty(objectRef?.Name),
                    before,
                    after,
                    changes,
                    redactedFields = redactedFields.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray(),
                    share = shareDetail,
                    userAccess = userAccessDetail
                });
            }
            catch (FaultException<OrganizationServiceFault> fault)
            {
                var errorCode = fault.Detail?.ErrorCode;
                var detailMessage = fault.Detail?.Message ?? fault.Message;
                if (IsPermissionDeniedFault(errorCode, detailMessage))
                    return Error(
                        $"Permission denied reading audit detail '{audit_id}': {detailMessage}",
                        "Verify the caller has prvReadAuditHistory / prvReadAuditSummary privileges.");
                if (IsNotFoundFault(errorCode, detailMessage))
                    return Error(
                        $"Audit record '{audit_id}' was not found: {detailMessage}",
                        "Verify the auditid exists and has not been purged.");
                return ThrowExceptionFriendly(fault);
            }
            catch (FaultException fault)
            {
                if (IsPermissionDeniedFault(null, fault.Message))
                    return Error(
                        $"Permission denied reading audit detail '{audit_id}': {fault.Message}",
                        "Verify the caller has prvReadAuditHistory / prvReadAuditSummary privileges.");
                if (IsNotFoundFault(null, fault.Message))
                    return Error(
                        $"Audit record '{audit_id}' was not found: {fault.Message}",
                        "Verify the auditid exists and has not been purged.");
                return ThrowExceptionFriendly(fault);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        // ── Main flow ────────────────────────────────────────────────────────────

        private CallToolResult Execute(
            string entityName, string recordId, int minutesAgo, string userFilter,
            string operation, string attributeName, int maxRecords,
            string fromDate, string toDate)
        {
            // ── Validation ──────────────────────────────────────────────────────
            if (!string.IsNullOrWhiteSpace(recordId) && string.IsNullOrWhiteSpace(entityName))
                return Error("entity_name is required when record_id is provided.",
                    "Pass entity_name (Display Name or logical name, e.g. 'Account' or 'account') + record_id GUID.");

            if (string.IsNullOrWhiteSpace(recordId) && !string.IsNullOrWhiteSpace(attributeName))
                return Error("attribute_name requires record_id (detail mode).",
                    "Browse mode does not support attribute-level filtering.");

            if (!string.IsNullOrWhiteSpace(recordId) && !Guid.TryParse(recordId.Trim(), out _))
                return Error($"'{recordId}' is not a valid GUID.",
                    "record_id must be a GUID in the format '00000000-0000-0000-0000-000000000000'.");

            if (minutesAgo < 1) minutesAgo = 1440;
            if (minutesAgo > 43200) minutesAgo = 43200;
            if (maxRecords < 1) maxRecords = 50;
            if (maxRecords > 500) maxRecords = 500;

            entityName = entityName?.Trim() ?? "";
            attributeName = attributeName?.Trim() ?? "";
            operation = operation?.Trim() ?? "";

            // ── Resolve entity → logical name ───────────────────────────────────
            if (!string.IsNullOrWhiteSpace(entityName))
            {
                var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, entityName, "inspect_diagnostics(resource='audit')");
                if (!entityResult.IsSuccess)
                    return Error($"entity_name '{entityName}': {entityResult.Error}");
                entityName = entityResult.Value.LogicalName;
            }

            // ── Resolve attribute → logical name (detail mode only) ─────────────
            if (!string.IsNullOrWhiteSpace(recordId) && !string.IsNullOrWhiteSpace(attributeName))
            {
                var attributeResult = DisplayNameFirstResolver.ResolveAttribute(_orgService, entityName, attributeName, "inspect_diagnostics(resource='audit')");
                if (!attributeResult.IsSuccess)
                    return Error($"attribute_name '{attributeName}': {attributeResult.Error}");
                attributeName = attributeResult.Value.LogicalName;
            }

            // ── Validate operation ──────────────────────────────────────────────
            if (!string.IsNullOrWhiteSpace(operation) && ResolveActionFilterCodes(operation) == null)
                return Error($"'{operation}' is not a valid operation.",
                    "Valid values: Create, Update, Delete, Activate, Deactivate, Assign, Merge, Cascade, Share, ModifyShare, Unshare, SetState, User_Access, Login, or a positive numeric audit action code.");

            // ── Parse dates ─────────────────────────────────────────────────────
            if (!TryParseDate(fromDate, "from_date", out var fromUtc, out var fromError))
                return Error(fromError);
            if (!TryParseDate(toDate, "to_date", out var toUtc, out var toError))
                return Error(toError);

            if (fromUtc.HasValue && toUtc.HasValue && fromUtc.Value > toUtc.Value)
                return Error($"from_date '{fromDate}' is after to_date '{toDate}'.",
                    "Swap the values or correct the range.");

            // ── Resolve user filter ─────────────────────────────────────────────
            var resolvedUserFilter = ResolveUserFilter(userFilter, out var resolvedUserId);
            if (resolvedUserFilter.StartsWith("[AMBIGUOUS_USER]"))
                return Error(resolvedUserFilter.Substring("[AMBIGUOUS_USER]".Length));

            // ── Compute time window ─────────────────────────────────────────────
            bool usedFromDate = fromUtc.HasValue;
            var sinceUtc = fromUtc ?? DateTime.UtcNow.AddMinutes(-minutesAgo);
            var untilUtc = toUtc ?? DateTime.UtcNow;

            var timeScope = usedFromDate
                ? $"{sinceUtc:yyyy-MM-dd} to {untilUtc:yyyy-MM-dd}"
                : $"last {FormatTimeWindow(minutesAgo)}";

            // ── Dispatch ────────────────────────────────────────────────────────
            if (!string.IsNullOrWhiteSpace(recordId))
                return ExecuteDetailMode(entityName, Guid.Parse(recordId.Trim()), sinceUtc, untilUtc,
                    resolvedUserFilter, resolvedUserId, operation, attributeName, maxRecords, timeScope);

            return ExecuteBrowseMode(entityName, sinceUtc, untilUtc,
                resolvedUserFilter, resolvedUserId, operation, maxRecords, timeScope);
        }

        // ── Detail mode ─────────────────────────────────────────────────────────

        private CallToolResult ExecuteDetailMode(string entityName, Guid id,
            DateTime sinceUtc, DateTime untilUtc,
            string userFilter, Guid? userId, string operationFilter, string attributeFilter,
            int maxRecords, string timeScope)
        {
            // Audit response only gives logical names of touched fields (no display
            // name, no option-set label). Fetch the entity's attribute metadata
            // ONCE so we can attach a human-readable displayName to every change
            // and resolve option-set values to their labels. Falls back to
            // empty maps on failure -- in that case the JSON simply omits the
            // fields (WhenWritingNull) so AI can still fall back to the
            // logical name / raw value.
            var metadata = GetEntityAttributeMetadata(entityName);

            // RetrieveRecordChangeHistory has no server-side user filter, so a
            // client-side user filter must page past page 1; otherwise matches on
            // later pages would be dropped (false zero).
            var needsPaging = !string.IsNullOrWhiteSpace(userFilter);
            var entries = new List<AuditHistoryEntry>();

            var page = 1;
            string pagingCookie = null;
            while (true)
            {
                var request = new RetrieveRecordChangeHistoryRequest
                {
                    Target = new EntityReference(entityName, id),
                    PagingInfo = new PagingInfo
                    {
                        PageNumber = page,
                        Count = needsPaging ? PagingPageSize : maxRecords,
                        PagingCookie = pagingCookie
                    }
                };
                var response = (RetrieveRecordChangeHistoryResponse)_orgService.Execute(request);
                var auditDetails = response.AuditDetailCollection;

                if (auditDetails?.AuditDetails != null && auditDetails.AuditDetails.Count > 0)
                    entries.AddRange(FormatDetailEntries(auditDetails, sinceUtc, untilUtc,
                        userFilter, userId, operationFilter, attributeFilter, metadata));

                if (!needsPaging || entries.Count >= maxRecords ||
                    auditDetails == null || !auditDetails.MoreRecords ||
                    auditDetails.AuditDetails == null || auditDetails.AuditDetails.Count == 0)
                    break;

                pagingCookie = auditDetails.PagingCookie;
                page++;
            }

            if (needsPaging && entries.Count > maxRecords)
                entries = entries.Take(maxRecords).ToList();

            var structured = new GetAuditHistoryResult
            {
                Mode = "detail",
                EntityName = NullIfEmpty(entityName),
                RecordId = id.ToString(),
                TimeScope = timeScope,
                TotalCount = entries.Count,
                Entries = entries
            };

            return Success(BuildDetailText(entityName, id, entries, timeScope), structured);
        }

        /// <summary>
        /// One-shot fetch of attribute metadata for the target entity:
        ///   - Display Name per attribute (user-localized label, fallback to SchemaName)
        ///   - OptionSet value -> label for every local picklist attribute
        /// Both maps are keyed by attribute logical name. Metadata failures bubble
        /// to the single tool catch so partial labels are never reported as complete.
        /// </summary>
        private AttributeMetadataCache GetEntityAttributeMetadata(string entityName)
        {
            var empty = new AttributeMetadataCache();
            if (string.IsNullOrWhiteSpace(entityName)) return empty;

            var response = (RetrieveEntityResponse)_orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityName,
                    EntityFilters = EntityFilters.Attributes
            });

            foreach (var a in response.EntityMetadata.Attributes ?? Array.Empty<AttributeMetadata>())
            {
                if (string.IsNullOrWhiteSpace(a.LogicalName)) continue;

                var label = a.DisplayName?.UserLocalizedLabel?.Label;
                if (string.IsNullOrWhiteSpace(label)) label = a.SchemaName;
                if (!string.IsNullOrWhiteSpace(label))
                    empty.DisplayNames[a.LogicalName] = label;

                if (a is PicklistAttributeMetadata pick && pick.OptionSet?.Options != null)
                {
                    var optionMap = new Dictionary<int, string>();
                    foreach (var opt in pick.OptionSet.Options)
                    {
                        var optLabel = opt.Label?.UserLocalizedLabel?.Label;
                        if (!string.IsNullOrWhiteSpace(optLabel) && opt.Value.HasValue)
                            optionMap[opt.Value.Value] = optLabel;
                    }
                    if (optionMap.Count > 0) empty.OptionSetLabels[a.LogicalName] = optionMap;
                }
                else if (a is StateAttributeMetadata stateAttr && stateAttr.OptionSet?.Options != null)
                {
                    var optionMap = new Dictionary<int, string>();
                    foreach (var opt in stateAttr.OptionSet.Options)
                    {
                        var optLabel = opt.Label?.UserLocalizedLabel?.Label;
                        if (!string.IsNullOrWhiteSpace(optLabel) && opt.Value.HasValue)
                            optionMap[opt.Value.Value] = optLabel;
                    }
                    if (optionMap.Count > 0) empty.OptionSetLabels[a.LogicalName] = optionMap;
                }
                else if (a is StatusAttributeMetadata statusAttr && statusAttr.OptionSet?.Options != null)
                {
                    var optionMap = new Dictionary<int, string>();
                    foreach (var opt in statusAttr.OptionSet.Options)
                    {
                        var optLabel = opt.Label?.UserLocalizedLabel?.Label;
                        if (!string.IsNullOrWhiteSpace(optLabel) && opt.Value.HasValue)
                            optionMap[opt.Value.Value] = optLabel;
                    }
                    if (optionMap.Count > 0) empty.OptionSetLabels[a.LogicalName] = optionMap;
                }
                else if (a is BooleanAttributeMetadata booleanAttribute)
                {
                    var boolMap = new Dictionary<int, string>();
                    var trueLabel = booleanAttribute.OptionSet?.TrueOption?.Label?.UserLocalizedLabel?.Label;
                    var falseLabel = booleanAttribute.OptionSet?.FalseOption?.Label?.UserLocalizedLabel?.Label;
                    if (!string.IsNullOrWhiteSpace(trueLabel)) boolMap[1] = trueLabel;
                    if (!string.IsNullOrWhiteSpace(falseLabel)) boolMap[0] = falseLabel;
                    if (boolMap.Count > 0) empty.OptionSetLabels[a.LogicalName] = boolMap;
                }
            }

            return empty;
        }

        private static List<AuditHistoryEntry> FormatDetailEntries(
            AuditDetailCollection auditDetails,
            DateTime sinceUtc, DateTime untilUtc,
            string userFilter, Guid? userId, string operationFilter, string attributeFilter,
            AttributeMetadataCache metadata)
        {
            var entries = new List<AuditHistoryEntry>();

            foreach (var auditDetail in auditDetails.AuditDetails)
            {
                var audit = auditDetail.AuditRecord;

                var createdOn = audit.GetAttributeValue<DateTime?>("createdon");
                if (createdOn.HasValue)
                {
                    var utc = createdOn.Value.ToUniversalTime();
                    if (utc < sinceUtc || utc > untilUtc) continue;
                }

                var actionValue = audit.GetAttributeValue<OptionSetValue>("action")?.Value ?? 0;
                var actionStr = FormatAction(actionValue);

                if (!MatchesOperationFilter(actionValue, actionStr, operationFilter))
                    continue;

                var userRef = audit.GetAttributeValue<EntityReference>("userid");
                var userName = userRef?.Name ?? userRef?.Id.ToString() ?? "";

                // When the filter resolved to a unique user id, match by id to avoid
                // duplicate-name false positives; otherwise fall back to name contains.
                if (!string.IsNullOrWhiteSpace(userFilter))
                {
                    var userMatches = userId.HasValue
                        ? userRef != null && userRef.Id == userId.Value
                        : userName.IndexOf(userFilter, StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!userMatches) continue;
                }

                var timestamp = createdOn?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "";

                // Build one entry per audit event; collect all field changes inside it.
                var entry = new AuditHistoryEntry
                {
                    Timestamp = timestamp,
                    User = userName,
                    Action = actionStr
                };

                if (auditDetail is AttributeAuditDetail attrAudit)
                    entry.Changes = ExtractAttributeChanges(attrAudit, attributeFilter, metadata);
                else
                    entry.Event = ExtractNonAttributeEventName(auditDetail);

                // If user asked to filter on attribute_name and this event has no matching
                // changes, drop the whole event from the result.
                if (!string.IsNullOrWhiteSpace(attributeFilter))
                {
                    if (entry.Changes == null || entry.Changes.Count == 0) continue;
                }

                entries.Add(entry);
            }

            return entries;
        }

        /// <summary>
        /// Build the <c>changes</c> array for one <see cref="AttributeAuditDetail"/> event.
        /// One event can produce many changes (each touched field = 1 change).
        /// OldValue and NewValue are paired by attribute logical name.
        /// </summary>
        private static List<AuditHistoryChange> ExtractAttributeChanges(
            AttributeAuditDetail attrAudit, string attributeFilter,
            AttributeMetadataCache metadata)
        {
            var oldValues = attrAudit.OldValue?.Attributes;
            var newValues = attrAudit.NewValue?.Attributes;
            var changes = new List<AuditHistoryChange>();

            // Collect the union of attribute names touched by this event.
            var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (oldValues != null) foreach (var a in oldValues) touched.Add(a.Key);
            if (newValues != null) foreach (var a in newValues) touched.Add(a.Key);

            foreach (var field in touched)
            {
                if (!string.IsNullOrWhiteSpace(attributeFilter) &&
                    !field.Equals(attributeFilter, StringComparison.OrdinalIgnoreCase))
                    continue;

                object oldRaw = null, newRaw = null;
                var hasOld = oldValues != null && oldValues.TryGetValue(field, out oldRaw);
                var hasNew = newValues != null && newValues.TryGetValue(field, out newRaw);

                string displayName = null;
                metadata.DisplayNames.TryGetValue(field, out displayName);

                var change = new AuditHistoryChange
                {
                    LogicalName = field,
                    DisplayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName,
                    OldValue = hasOld ? CapAuditValue(FormatAttributeValue(oldRaw, attrAudit.OldValue, field, metadata)) : null,
                    NewValue = hasNew ? CapAuditValue(FormatAttributeValue(newRaw, attrAudit.NewValue, field, metadata)) : null
                };
                changes.Add(change);
            }

            return changes;
        }

        private static string CapAuditValue(string value)
        {
            const int maxAuditValueChars = 2000;
            if (string.IsNullOrEmpty(value) || value.Length <= maxAuditValueChars)
                return value;
            return value.Substring(0, maxAuditValueChars) + $"... [truncated ({value.Length:N0} chars)]";
        }

        /// <summary>
        /// Human-readable label for non-attribute audit details (system/relationship/share events).
        /// </summary>
        private static string ExtractNonAttributeEventName(AuditDetail auditDetail)
        {
            return auditDetail.GetType().Name switch
            {
                "RelationshipAuditDetail" => "Relationship",
                "ShareAuditDetail" => "Share",
                "RolePrivilegeAuditDetail" => "RolePrivilege",
                _ => "Activity"
            };
        }

        // ── Browse mode ─────────────────────────────────────────────────────────

        private CallToolResult ExecuteBrowseMode(string entityName,
            DateTime sinceUtc, DateTime untilUtc,
            string userFilter, Guid? userId, string operation,
            int maxRecords, string timeScope)
        {
            int? objectTypeCode = null;
            if (!string.IsNullOrWhiteSpace(entityName))
            {
                var otc = ResolveObjectTypeCode(entityName);
                if (otc == null)
                    return Error($"Entity '{entityName}' has no ObjectTypeCode.");
                objectTypeCode = otc;
            }

            // A user filter that resolved to a unique user id can be pushed into
            // FetchXML (server-side, exact); a name fragment still filters
            // client-side because the audit 'userid' name is not queryable.
            var serverLimit = string.IsNullOrWhiteSpace(userFilter) || userId.HasValue ? maxRecords : 0;
            var fetchXml = BuildBrowseFetchXml(objectTypeCode, sinceUtc, untilUtc, operation, serverLimit, userId);

            var filtered = new List<Entity>();
            if (!string.IsNullOrWhiteSpace(userFilter) && !userId.HasValue)
            {
                // Page through ALL audit pages: a single RetrieveMultiple returns one
                // page, so matches on later pages would be dropped (false zero).
                var page = 1;
                string pagingCookie = null;
                while (filtered.Count < maxRecords)
                {
                    var pagedFetchXml = FetchXmlPagingHelper.ApplyPaging(fetchXml, page, PagingPageSize, pagingCookie);
                    var pageResult = _orgService.RetrieveMultiple(new FetchExpression(pagedFetchXml));

                    foreach (var e in pageResult.Entities)
                    {
                        var userRef = e.GetAttributeValue<EntityReference>("userid");
                        var userName = userRef?.Name ?? userRef?.Id.ToString() ?? "";
                        if (userName.IndexOf(userFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                            filtered.Add(e);
                    }

                    if (!pageResult.MoreRecords || pageResult.Entities.Count == 0)
                        break;

                    pagingCookie = pageResult.PagingCookie;
                    page++;
                }
            }
            else
            {
                var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
                filtered.AddRange(result.Entities);
            }

            var entries = filtered.Take(maxRecords).Select(BuildBrowseEntry).ToList();

            var structured = new GetAuditHistoryResult
            {
                Mode = "browse",
                EntityName = NullIfEmpty(entityName),
                TimeScope = timeScope,
                TotalCount = entries.Count,
                Entries = entries
            };

            return Success(BuildBrowseText(entityName, timeScope, userFilter, operation, entries.Count), structured);
        }

        private static AuditHistoryEntry BuildBrowseEntry(Entity e)
        {
            var created = e.GetAttributeValue<DateTime?>("createdon");
            var userRef = e.GetAttributeValue<EntityReference>("userid");
            var objectRef = e.GetAttributeValue<EntityReference>("objectid");
            var objectTypeCode = e.GetAttributeValue<string>("objecttypecode") ?? "";
            var actionValue = e.GetAttributeValue<OptionSetValue>("action")?.Value ?? 0;
            var operationValue = e.GetAttributeValue<OptionSetValue>("operation")?.Value ?? 0;

            var auditId = e.Id != Guid.Empty
                ? e.Id.ToString("D")
                : e.GetAttributeValue<Guid?>("auditid")?.ToString("D");

            return new AuditHistoryEntry
            {
                AuditId = NullIfEmpty(auditId),
                Timestamp = created?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                User = NullIfEmpty(userRef?.Name ?? userRef?.Id.ToString()),
                Entity = NullIfEmpty(objectTypeCode),
                RecordName = NullIfEmpty(objectRef?.Name ?? objectRef?.Id.ToString()),
                RecordId = objectRef?.Id.ToString(),
                Action = FormatAction(actionValue),
                Operation = FormatOperation(operationValue)
            };
        }

        // ── User filter resolution ──────────────────────────────────────────────

        private string ResolveUserFilter(string userFilter, out Guid? resolvedUserId)
        {
            resolvedUserId = null;
            if (string.IsNullOrWhiteSpace(userFilter)) return "";
            if (!userFilter.Contains('@')) return userFilter;

            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("fullname", "internalemailaddress", "isdisabled", "businessunitid")
            };
            query.Criteria.AddCondition("internalemailaddress", ConditionOperator.Equal, userFilter);

            var result = _orgService.RetrieveMultiple(query);
            if (result.Entities.Count > 1)
                return "[AMBIGUOUS_USER]" + FormatMultipleUsers(userFilter, result.Entities);
            if (result.Entities.Count == 1)
            {
                // Keep the systemuserid so callers can filter server-side / match by
                // id instead of by display name (duplicate full names are possible).
                resolvedUserId = result.Entities[0].Id;
                var fullName = result.Entities[0].GetAttributeValue<string>("fullname");
                if (!string.IsNullOrWhiteSpace(fullName)) return fullName;
            }
            return userFilter;
        }

        private static string FormatMultipleUsers(string input, DataCollection<Entity> users)
        {
            var sb = new StringBuilder(users.Count * 120 + 256);
            sb.AppendLine($"{users.Count} users match '{input}'. Re-call with the exact display name:");
            sb.AppendLine();
            sb.AppendLine("systemuserid\tfullname\temail\tstatus\tbusinessunit");
            foreach (var u in users)
            {
                var id = u.GetAttributeValue<Guid>("systemuserid");
                var name = u.GetAttributeValue<string>("fullname") ?? "";
                var email = u.GetAttributeValue<string>("internalemailaddress") ?? "";
                var disabled = u.GetAttributeValue<bool>("isdisabled");
                var buName = u.GetAttributeValue<EntityReference>("businessunitid")?.Name ?? "";
                sb.AppendLine($"{id}\t{EscapeTab(name)}\t{EscapeTab(email)}\t{(disabled ? "Disabled" : "Active")}\t{EscapeTab(buName)}");
            }
            return sb.ToString();
        }

        // ── ObjectTypeCode resolution ───────────────────────────────────────────

        private int? ResolveObjectTypeCode(string entityName)
        {
            var response = (RetrieveEntityResponse)_orgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = entityName,
                EntityFilters = EntityFilters.Entity
            });
            return response.EntityMetadata.ObjectTypeCode;
        }

        // ── FetchXML builder ────────────────────────────────────────────────────

        private static string BuildBrowseFetchXml(int? objectTypeCode,
            DateTime sinceUtc, DateTime untilUtc,
            string operation, int maxRecords, Guid? userId = null)
        {
            var sb = new StringBuilder(512);
            sb.Append(maxRecords > 0 ? $"<fetch top='{maxRecords}'>" : "<fetch>");
            sb.Append("<entity name='audit'>");
            sb.Append("<attribute name='auditid'/>");
            sb.Append("<attribute name='createdon'/>");
            sb.Append("<attribute name='userid'/>");
            sb.Append("<attribute name='objectid'/>");
            sb.Append("<attribute name='action'/>");
            sb.Append("<attribute name='operation'/>");
            sb.Append("<attribute name='objecttypecode'/>");
            sb.Append("<filter type='and'>");
            sb.Append($"<condition attribute='createdon' operator='ge' value='{sinceUtc:yyyy-MM-ddTHH:mm:ssZ}'/>");
            sb.Append($"<condition attribute='createdon' operator='le' value='{untilUtc:yyyy-MM-ddTHH:mm:ssZ}'/>");

            if (objectTypeCode.HasValue)
                sb.Append($"<condition attribute='objecttypecode' operator='eq' value='{objectTypeCode.Value}'/>");

            if (!string.IsNullOrWhiteSpace(operation))
            {
                var actionCodes = ResolveActionFilterCodes(operation);
                if (actionCodes != null && actionCodes.Length == 1)
                {
                    sb.Append($"<condition attribute='action' operator='eq' value='{actionCodes[0]}'/>");
                }
                else if (actionCodes != null && actionCodes.Length > 1)
                {
                    sb.Append("<condition attribute='action' operator='in'>");
                    foreach (var code in actionCodes)
                        sb.Append($"<value>{code}</value>");
                    sb.Append("</condition>");
                }
            }

            if (userId.HasValue)
                sb.Append($"<condition attribute='userid' operator='eq' value='{userId.Value}'/>");

            sb.Append("</filter>");
            sb.Append("<order attribute='createdon' descending='true'/>");
            sb.Append("</entity>");
            sb.Append("</fetch>");
            return sb.ToString();
        }

        // ── Text builders (1 line, concise) ─────────────────────────────────────

        private static string BuildDetailText(string entityName, Guid recordId,
            List<AuditHistoryEntry> entries, string timeScope)
        {
            var n = entries.Count;
            if (n == 0)
                return $"{entityName} {recordId}: 0 audit entries ({timeScope}).";
            var word = n == 1 ? "entry" : "entries";
            return $"{entityName} {recordId}: {n} {word} ({timeScope}).";
        }

        private static string BuildBrowseText(string entityName, string timeScope,
            string userFilter, string operation, int count)
        {
            var scope = string.IsNullOrWhiteSpace(entityName) ? "all entities" : entityName;
            var word = count == 1 ? "entry" : "entries";
            var suffix = (string.IsNullOrWhiteSpace(userFilter) ? "" : $", user contains \"{userFilter}\"") +
                         (string.IsNullOrWhiteSpace(operation) ? "" : $", op={operation}");
            return $"{scope} ({timeScope}{suffix}): {count} {word}.";
        }

        // ── Static formatting helpers ───────────────────────────────────────────

        private static string FormatAttributeValue(object value, Entity entity, string attributeName, AttributeMetadataCache metadata)
        {
            if (value == null) return "-";

            // 1. Entity's own FormattedValues (Dataverse-provided label for picklist
            //    / status / boolean / lookup display-name etc.) -- highest priority
            //    because it reflects what the user actually saw at audit time
            //    (covers global option sets, FormattedValues come for free).
            if (entity != null && entity.FormattedValues.TryGetValue(attributeName, out var formatted) && !string.IsNullOrEmpty(formatted))
                return formatted;

            // 2. Local picklist / state / status / boolean -- use cached value->label
            //    map built from the attribute's own OptionSet.
            if (value is OptionSetValue osv
                && metadata.OptionSetLabels.TryGetValue(attributeName, out var labels)
                && labels.TryGetValue(osv.Value, out var label))
            {
                return label;
            }

            return value switch
            {
                EntityReference er => string.IsNullOrWhiteSpace(er.Name) ? er.Id.ToString() : er.Name,
                OptionSetValue osvFallback => osvFallback.Value.ToString(CultureInfo.InvariantCulture),
                Money money => money.Value.ToString("N2", CultureInfo.InvariantCulture),
                DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                bool b => b ? "Yes" : "No",
                Guid g => g.ToString(),
                _ => value.ToString()
            };
        }

        private static bool MatchesOperationFilter(int actionValue, string actionStr, string operationFilter)
        {
            if (string.IsNullOrWhiteSpace(operationFilter)) return true;
            var codes = ResolveActionFilterCodes(operationFilter);
            if (codes != null && codes.Length > 0)
                return Array.IndexOf(codes, actionValue) >= 0;
            return actionStr.Equals(operationFilter.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static string RedactAuditValue(string attributeName, string value, out bool redacted)
        {
            redacted = false;
            if (string.IsNullOrEmpty(value) || value == "-") return value;

            if (IsSensitiveAttribute(attributeName))
            {
                redacted = true;
                return "[REDACTED]";
            }

            var updated = InlineSecretPattern.Replace(value, "$1=[REDACTED]");
            updated = BearerTokenPattern.Replace(updated, "Bearer [REDACTED]");
            if (!string.Equals(updated, value, StringComparison.Ordinal))
                redacted = true;
            return updated;
        }

        private static bool IsSensitiveAttribute(string attributeName)
        {
            if (string.IsNullOrWhiteSpace(attributeName)) return false;
            foreach (var marker in SensitiveFieldMarkers)
            {
                if (attributeName.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static bool IsPermissionDeniedFault(int? errorCode, string message)
        {
            if (errorCode is -2147220960 or -2147220943 or -2147187962)
                return true;
            if (string.IsNullOrWhiteSpace(message)) return false;
            return message.IndexOf("privilege", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("prvReadAudit", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("Access is denied", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("AccessCheckEx", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("unauthorized", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("forbidden", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsNotFoundFault(int? errorCode, string message)
        {
            if (errorCode is -2147220969 or -2147220970)
                return true;
            if (string.IsNullOrWhiteSpace(message)) return false;
            return message.IndexOf("does not exist", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0
                || message.IndexOf("could not be found", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string FormatAction(int actionValue) => actionValue switch
        {
            1 => "Create",
            2 => "Update",
            3 => "Delete",
            4 => "Activate",
            5 => "Deactivate",
            11 => "Cascade",
            12 => "Merge",
            13 => "Assign",
            14 => "Share",
            41 => "SetState",
            48 => "ModifyShare",
            49 => "Unshare",
            64 => "User Access via Web",
            65 => "User Access via Web Services",
            _ => $"Action({actionValue})"
        };

        private static string FormatOperation(int operationValue) => operationValue switch
        {
            1 => "Create",
            2 => "Update",
            3 => "Delete",
            4 => "Access",
            _ => $"Op({operationValue})"
        };

        private static string FormatTimeWindow(int minutesAgo)
        {
            if (minutesAgo <= 60) return $"{minutesAgo} min";
            if (minutesAgo <= 1440)
            {
                var hours = minutesAgo / 60;
                var remainder = minutesAgo % 60;
                return remainder == 0 ? $"{hours}h" : $"{hours}h {remainder}min";
            }
            var days = minutesAgo / 1440;
            var remainingHours = (minutesAgo % 1440) / 60;
            return remainingHours == 0 ? $"{days}d" : $"{days}d {remainingHours}h";
        }

        private static bool TryParseDate(string input, string fieldName, out DateTime? result, out string error)
        {
            result = null;
            error = null;
            if (string.IsNullOrWhiteSpace(input)) return true;

            if (!DateTime.TryParse(input.Trim(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            {
                error = $"'{input}' is not a valid ISO 8601 date for {fieldName}. " +
                        "Expected format: 'YYYY-MM-DD' or 'YYYY-MM-DDTHH:mm:ssZ'.";
                return false;
            }
            result = parsed;
            return true;
        }

        private static string NullIfEmpty(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string EscapeTab(string value) =>
            value?.Replace("\t", " ").Replace("\n", " ").Replace("\r", "") ?? "";

        private static string EscapeXml(string value) =>
            System.Security.SecurityElement.Escape(value ?? "") ?? "";
    }

    /// <summary>
    /// Per-request cache of an entity's attribute metadata. Built once per
    /// detail-mode call so every <c>change</c> in the response can carry
    /// a human-readable display name and option-set label.
    /// </summary>
    internal sealed class AttributeMetadataCache
    {
        public Dictionary<string, string> DisplayNames { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        // attribute logical name -> (option-set int value -> user-localized label)
        public Dictionary<string, Dictionary<int, string>> OptionSetLabels { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }
}
