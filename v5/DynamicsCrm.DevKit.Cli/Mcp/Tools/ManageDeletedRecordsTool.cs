using Microsoft.Crm.Sdk.Messages;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using WebApiHttpException = Microsoft.PowerPlatform.Dataverse.Client.Exceptions.HttpOperationException;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageDeletedRecordsTool : McpToolBase
    {
        private const string RecycleBinConfigTable = "recyclebinconfig";
        private const string OrgRowName = "organization";
        private const int MinRetentionDays = 1;
        private const int MaxRetentionDays = 30;
        private const int DefaultRetentionDays = 30;
        internal const int InlineListLimit = 100;
        private const int InlineListPreviewLimit = 20;

        private static Guid? _cachedOrganizationEntityId;

        private readonly IOrganizationService _orgService;
        private readonly IWebApiExecutor _webApi;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal Func<ModelContextProtocol.Protocol.ElicitRequestParams, System.Threading.CancellationToken, System.Threading.Tasks.Task<ModelContextProtocol.Protocol.ElicitResult>> AskUser { get; set; }
        internal string EnvironmentLabel { get; set; }
        internal string WorkspaceFolder { get; init; }

        public ManageDeletedRecordsTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, IWebApiExecutor webApi) : this(orgService, options, context, webApi, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageDeletedRecordsTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, IWebApiExecutor webApi, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _webApi = webApi;
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        
        [Description(
            "Manage soft-deleted (recycle bin) records. Actions: 'list', 'detail', 'status' (read-only) | 'undo', 'turn', 'set_retention', 'empty' (mutations). " +
            "Soft-deleted records stay recoverable up to the retention period (1-30 days, default 30), then are auto-purged. " +
            "Bin exposes record attributes only (no deletedon/deletedby; use modifiedOn as delete-time proxy).\n\n" +
            "WHEN TO USE:\n" +
            "- List or inspect records in the recycle bin before undoing deletion\n" +
            "- Undo deletion of one or many soft-deleted records back to the live table via Dataverse Restore API (undo prepends name_prefix, default '[RESTORE] ', to the primary name)\n" +
            "- Check (status), toggle (turn on/off), or adjust retention_days (set_retention) for the org-level 'Keep deleted Dataverse records' setting\n\n" +
            "RELATED TOOLS:\n" +
            "- manage_data(resource='record') → live CRUD; delete becomes soft-delete when the bin is ON\n" +
            "- inspect_diagnostics(resource='audit') → who deleted a record and when\n" +
            "- execute_webapi → raw access (Restore action is redirected here)")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("Action: 'list' (default) | 'detail' | 'undo' | 'status' | 'turn' | 'set_retention' | 'empty'.")] string action = "list",
            [Description("Entity Display/logical name. Required for list, detail, and undo, including mixed-entity undos. Not used for status, turn, set_retention, or empty.")] string entity_name = "",
            [Description("Single GUID. detail: required. list/status/turn/set_retention/empty: not used. undo: optional if record_ids set.")] string record_id = "",
            [Description("Array of GUIDs (preferred for undo). detail/list: not used. undo: alternative to record_id.")] string[] record_ids = null,
            [Description("Search by primary attribute value (contains, case-insensitive). list only. Empty = all deleted records of entity.")] string name_filter = "",
            [Description("Max records. list: default 100, max 5000. detail/undo/status/turn/set_retention/empty: not used.")] int max_records = 100,
            [Description("Toggle direction for action='turn': 'on' to enable soft-delete, 'off' to disable. Required when action='turn'.")] string turn = "",
            [Description("Retention days for action='turn' (turn='on') or action='set_retention'. Integer 1..30 inclusive. Default 30.")] int retention_days = 30,
            [Description("undo only. Prefix prepended to the primary name of each restored record. Default '[RESTORE] '. Pass '' (empty string) to keep names unchanged.")] string name_prefix = "[RESTORE] ",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageDeletedRecordsTool(conn.OrgService, conn.Options, conn.Context, conn.WebApi)
                {
                    EnvironmentLabel = conn.EnvFolderName
                };
                return worker.manage_deleted_records_async(action, entity_name, record_id, record_ids, name_filter, max_records, turn, retention_days, name_prefix, cancellationToken);
            }, cancellationToken);
        }

        public CallToolResult manage_deleted_records(
            [Description("Action: 'list' (default) | 'detail' | 'undo' | 'status' | 'turn' | 'empty'.")] string action = "list",
            [Description("Entity Display/logical name. Required for list, detail, and undo, including mixed-entity undos. Not used for status, turn, or empty.")] string entity_name = "",
            [Description("Single GUID. detail: required. list/status/turn/empty: not used. undo: optional if record_ids set.")] string record_id = "",
            [Description("Array of GUIDs (preferred for undo). detail/list: not used. undo: alternative to record_id.")] string[] record_ids = null,
            [Description("Search by primary attribute value (contains, case-insensitive). list only. Empty = all deleted records of entity.")] string name_filter = "",
            [Description("Max records. list: default 100, max 5000. detail/undo/status/turn/empty: not used.")] int max_records = 100,
            [Description("Toggle direction for action='turn': 'on' to enable soft-delete, 'off' to disable. Required when action='turn'.")] string turn = "",
            [Description("Retention days for action='turn' turn='on'. Integer 1..30 inclusive. Default 30. Ignored for turn='off' or other actions.")] int retention_days = 30,
            [Description("undo only. Prefix prepended to the primary name of each restored record. Default '[RESTORE] '. Pass '' (empty string) to keep names unchanged.")] string name_prefix = "[RESTORE] ") =>
            manage_deleted_records_async(action, entity_name, record_id, record_ids, name_filter, max_records, turn, retention_days, name_prefix, CancellationToken.None).GetAwaiter().GetResult();

        public async Task<CallToolResult> manage_deleted_records_async(
            string action = "list",
            string entity_name = "",
            string record_id = "",
            string[] record_ids = null,
            string name_filter = "",
            int max_records = 100,
            string turn = "",
            int retention_days = 30,
            string name_prefix = "[RESTORE] ",
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.", "Valid values: 'list', 'detail', 'undo', 'status', 'turn', 'set_retention', 'empty'.");

                var normalized = action.Trim().ToLowerInvariant();
                return normalized switch
                {
                    "list" => ExecuteList(entity_name, name_filter, max_records),
                    "detail" => ExecuteDetail(entity_name, record_id),
                    "undo" => ExecuteUndo(entity_name, record_id, record_ids, name_prefix),
                    "status" => ExecuteStatus(),
                    "turn" => await ExecuteTurnAsync(turn, retention_days, cancellationToken).ConfigureAwait(false),
                    "set_retention" => ExecuteSetRetention(retention_days, entity_name, record_id),
                    "empty" => await ExecuteEmptyAsync(entity_name, record_id, cancellationToken).ConfigureAwait(false),
                    _ => Error($"Invalid action '{action}'.", "Valid values: 'list', 'detail', 'undo', 'status', 'turn', 'set_retention', 'empty'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult ExecuteList(string entityName, string nameFilter, int maxRecords)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return Error("entity_name is required when action='list'.",
                    "Pass entity_name (Display Name or logical name, e.g. 'Account' or 'account').");

            if (maxRecords < 1) maxRecords = 100;
            if (maxRecords > 5000) maxRecords = 5000;

            entityName = entityName.Trim();
            nameFilter = nameFilter?.Trim() ?? "";

            var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, entityName, "manage_data(resource='deleted')");
            if (!entityResult.IsSuccess)
                return Error(entityResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='tables') to list entities.");
            var logicalName = entityResult.Value.LogicalName;
            var displayName = entityResult.Value.DisplayName?.UserLocalizedLabel?.Label ?? logicalName;
            var primaryKey = entityResult.Value.PrimaryIdAttribute ?? GetPrimaryKeyAttribute(logicalName);
            var primaryName = entityResult.Value.PrimaryNameAttribute ?? GetPrimaryNameAttribute(logicalName);

            var fetchXml = BuildListFetchXml(logicalName, primaryKey, primaryName, nameFilter, maxRecords);
            var ec = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));

            var maxRetentionDays = GetMaxRetentionDays();

            var records = new List<DeletedRecordEntry>();
            foreach (var e in ec.Entities)
            {
                var modifiedOn = e.GetAttributeValue<DateTime?>("modifiedon");
                var createdOn = e.GetAttributeValue<DateTime?>("createdon");
                var modifiedBy = e.GetAttributeValue<EntityReference>("modifiedby")?.Name;
                var recordName = e.GetAttributeValue<string>(primaryName) ?? "";

                records.Add(new DeletedRecordEntry
                {
                    RecordId = e.Id.ToString(),
                    RecordName = recordName,
                    ModifiedOn = FormatDate(modifiedOn),
                    CreatedOn = FormatDate(createdOn),
                    ModifiedBy = string.IsNullOrEmpty(modifiedBy) ? null : modifiedBy,
                    ExpiresOn = FormatDate(modifiedOn?.AddDays(maxRetentionDays)),
                    CanRestore = true
                });
            }

            var structured = new ManageDeletedRecordsResult
            {
                Action = "list",
                EntityName = logicalName,
                EntityDisplayName = displayName,
                TotalCount = records.Count,
                Records = records.Count > 0 ? records : null
            };

            var text = records.Count == 0
                ? $"{logicalName}: 0 deleted records."
                : $"{logicalName}: {records.Count} deleted record(s).";

            string offloadHint = null;
            if (records.Count > InlineListLimit)
            {
                var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(WorkspaceFolder, EnvironmentLabel, "deleted_records", logicalName);
                var fullJson = JsonSerializer.Serialize(new
                {
                    action = "list",
                    entityName = logicalName,
                    entityDisplayName = displayName,
                    totalCount = records.Count,
                    records
                }, new JsonSerializerOptions { WriteIndented = true });
                var filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, Guid.NewGuid(), "list.json", fullJson);

                structured.Records = records.Take(InlineListPreviewLimit).ToList();
                structured.FilePath = filePath;
                structured.RecordsTruncated = true;
                structured.RecordsPreviewCount = structured.Records.Count;
                text += $" Full list written to file (showing first {structured.Records.Count} preview record(s)).";
                offloadHint = McpFileOffloadHint.InspectFile(filePath);
            }

            return Success(text, structured, hint: offloadHint);
        }

        private static string BuildListFetchXml(string entityLogicalName, string primaryKey, string primaryName, string nameFilter, int top)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"<fetch top='{top}' datasource='bin'>");
            sb.AppendLine($"  <entity name='{entityLogicalName}'>");
            sb.AppendLine($"    <attribute name='{primaryKey}' />");
            sb.AppendLine($"    <attribute name='{primaryName}' />");
            sb.AppendLine($"    <attribute name='createdon' />");
            sb.AppendLine($"    <attribute name='modifiedon' />");
            sb.AppendLine($"    <attribute name='modifiedby' />");
            if (!string.IsNullOrWhiteSpace(nameFilter))
            {
                sb.AppendLine($"    <filter type='and'>");
                sb.AppendLine($"      <condition attribute='{primaryName}' operator='like' value='%{EscapeXml(nameFilter)}%' />");
                sb.AppendLine($"    </filter>");
            }
            sb.AppendLine($"  </entity>");
            sb.AppendLine($"</fetch>");
            return sb.ToString();
        }

        private CallToolResult ExecuteDetail(string entityName, string recordId)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return Error("entity_name is required when action='detail'.",
                    "Pass entity_name (Display Name or logical name, e.g. 'Account' or 'account').");
            if (string.IsNullOrWhiteSpace(recordId))
                return Error("record_id is required when action='detail'.",
                    "Pass a GUID of a soft-deleted record.");
            if (!Guid.TryParse(recordId.Trim(), out _))
                return Error($"'{recordId}' is not a valid GUID.",
                    "record_id must be a GUID in the format '00000000-0000-0000-0000-000000000000'.");

            entityName = entityName.Trim();

            var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, entityName, "manage_data(resource='deleted')");
            if (!entityResult.IsSuccess)
                return Error(entityResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='tables') to list entities.");
            var logicalName = entityResult.Value.LogicalName;
            var displayName = entityResult.Value.DisplayName?.UserLocalizedLabel?.Label ?? logicalName;

            var primaryKey = entityResult.Value.PrimaryIdAttribute ?? GetPrimaryKeyAttribute(logicalName);
            var primaryName = entityResult.Value.PrimaryNameAttribute ?? GetPrimaryNameAttribute(logicalName);

            var fetchXml = $"<fetch top='1' datasource='bin'>" +
                           $"  <entity name='{logicalName}'>" +
                           $"    <all-attributes />" +
                           $"    <filter type='and'>" +
                           $"      <condition attribute='{primaryKey}' operator='eq' value='{recordId.Trim()}' />" +
                           $"    </filter>" +
                           $"  </entity>" +
                           $"</fetch>";

            EntityCollection ec = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));

            if (ec.Entities.Count == 0)
            {
                var notFound = new ManageDeletedRecordsResult
                {
                    Action = "detail",
                    EntityName = logicalName,
                    EntityDisplayName = displayName,
                    RecordId = recordId.Trim(),
                    NotFound = true,
                    NotFoundHint = $"Record not found in the bin. It may be live (not deleted), or it never existed, or the retention window has passed. Try manage_data(resource='record', action='read', entity_name='{displayName}', record_id='{recordId.Trim()}') to check if it's live."
                };
                return Success($"{logicalName} {recordId.Trim()}: not found in bin.", notFound);
            }

            var entity = ec.Entities[0];
            var maxRetentionDays = GetMaxRetentionDays();

            var attributes = new Dictionary<string, string>();
            foreach (var kv in entity.Attributes.OrderBy(k => k.Key))
            {
                if (kv.Value == null) continue;
                var formatted = entity.FormattedValues.ContainsKey(kv.Key)
                    ? entity.FormattedValues[kv.Key]
                    : FormatRawValue(kv.Value);
                if (string.IsNullOrEmpty(formatted)) continue;
                attributes[kv.Key] = formatted;
            }

            var modifiedOn = entity.GetAttributeValue<DateTime?>("modifiedon");
            var createdOn = entity.GetAttributeValue<DateTime?>("createdon");
            var recordName = entity.GetAttributeValue<string>(primaryName) ?? "";

            const int detailInlineByteLimit = 24 * 1024;
            const int detailFieldCharLimit = 4 * 1024;
            const int detailFieldPreviewChars = 500;
            const int detailInlinePreviewByteBudget = 8 * 1024;

            var hasOversizedAttr = attributes.Values.Any(v => v != null && v.Length > detailFieldCharLimit);
            var serializedAttrBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(attributes));
            string detailFilePath = null;
            string detailHint = null;
            var inlineAttributes = attributes;

            if (hasOversizedAttr || serializedAttrBytes > detailInlineByteLimit)
            {
                var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(WorkspaceFolder, EnvironmentLabel, "deleted_records", logicalName);
                var fullJson = JsonSerializer.Serialize(new
                {
                    action = "detail",
                    entityName = logicalName,
                    entityDisplayName = displayName,
                    recordId = entity.Id.ToString(),
                    recordName,
                    attributes
                }, new JsonSerializerOptions { WriteIndented = true });
                detailFilePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, entity.Id, "detail.json", fullJson);
                detailHint = McpFileOffloadHint.InspectFile(detailFilePath);

                inlineAttributes = new Dictionary<string, string>();
                var charCap = serializedAttrBytes > detailInlineByteLimit ? detailFieldPreviewChars : detailFieldCharLimit;
                var inlineBytes = 2;
                foreach (var kv in attributes)
                {
                    var val = kv.Value != null && kv.Value.Length > charCap
                        ? kv.Value.Substring(0, Math.Min(detailFieldPreviewChars, kv.Value.Length)) + $"... [truncated ({kv.Value.Length} chars), full value in file]"
                        : kv.Value;
                    var entryBytes = Encoding.UTF8.GetByteCount(kv.Key) + Encoding.UTF8.GetByteCount(val ?? "null") + 6;
                    if (inlineAttributes.Count > 0 && inlineBytes + entryBytes > detailInlinePreviewByteBudget)
                        break;
                    inlineAttributes[kv.Key] = val;
                    inlineBytes += entryBytes;
                }
            }

            var structured = new ManageDeletedRecordsResult
            {
                Action = "detail",
                EntityName = logicalName,
                EntityDisplayName = displayName,
                RecordId = entity.Id.ToString(),
                RecordName = recordName,
                ModifiedOn = FormatDate(modifiedOn),
                CreatedOn = FormatDate(createdOn),
                ExpiresOn = FormatDate(modifiedOn?.AddDays(maxRetentionDays)),
                TotalCount = 1,
                Attributes = inlineAttributes.Count > 0 ? inlineAttributes : null,
                FilePath = detailFilePath
            };

            var detailText = detailFilePath != null
                ? $"{logicalName} {entity.Id}: {attributes.Count} attributes from bin (full payload written to '{detailFilePath}', showing {inlineAttributes.Count} inline)."
                : $"{logicalName} {entity.Id}: {attributes.Count} attributes from bin.";
            return Success(detailText, structured, hint: detailHint);
        }

        private CallToolResult ExecuteUndo(string entityName, string recordId, string[] recordIds, string namePrefix)
        {
            namePrefix = namePrefix ?? "";
            var guids = new List<string>();
            if (recordIds != null && recordIds.Length > 0)
                guids.AddRange(recordIds.Where(g => !string.IsNullOrWhiteSpace(g)));
            if (guids.Count == 0 && !string.IsNullOrWhiteSpace(recordId))
                guids.Add(recordId.Trim());

            if (guids.Count == 0)
                return Error("record_id or record_ids is required when action='undo'.",
                    "Pass 1+ GUIDs of soft-deleted records (e.g. record_id='abc-...' or record_ids=['abc-...','def-...']).");

            for (int i = 0; i < guids.Count; i++)
            {
                if (!Guid.TryParse(guids[i].Trim(), out _))
                    return Error($"record_ids[{i}] '{guids[i]}' is not a valid GUID.",
                        "Each record_ids value must be a GUID in the format '00000000-0000-0000-0000-000000000000'.");
                guids[i] = guids[i].Trim();
            }

            if (string.IsNullOrWhiteSpace(entityName))
                return Error("entity_name is required when action='undo'.",
                    "Pass entity_name (e.g. 'Account' or 'account'). Even when undoing mixed entities, entity_name is required to build the Target Entity.");

            entityName = entityName.Trim();
            var entityResult = DisplayNameFirstResolver.ResolveEntity(_orgService, entityName, "manage_data(resource='deleted')");
            if (!entityResult.IsSuccess)
                return Error(entityResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='tables') to list entities.");
            var logicalName = entityResult.Value.LogicalName;
            var displayName = entityResult.Value.DisplayName?.UserLocalizedLabel?.Label ?? logicalName;
            var primaryKey = entityResult.Value.PrimaryIdAttribute ?? GetPrimaryKeyAttribute(logicalName);
            var primaryName = entityResult.Value.PrimaryNameAttribute ?? GetPrimaryNameAttribute(logicalName);
            var applyPrefix = namePrefix.Length > 0;

            if (_options.DryRun)
            {
                var previewResults = guids.Select(g => new RestoreResultEntry
                {
                    RecordId = g,
                    Status = "not_executed",
                    Message = "The record was not restored."
                }).ToList();

                var previewStructured = new ManageDeletedRecordsResult
                {
                    Action = "undo",
                    EntityName = logicalName,
                    EntityDisplayName = displayName,
                    TotalRequested = guids.Count,
                    Restored = 0,
                    Failed = 0,
                    Results = previewResults
                };

                var previewText = $"Would undo deletion of {guids.Count} record(s) of {logicalName}.";
                return DryRun(previewText, previewStructured);
            }

            EnsureMutationAllowed();

            var originalNames = new Dictionary<Guid, string>();
            if (applyPrefix)
            {
                var values = string.Join("", guids.Select(g => $"<value>{EscapeXml(g.Trim())}</value>"));
                var nameFetch = $"<fetch datasource='bin'>" +
                                $"  <entity name='{logicalName}'>" +
                                $"    <attribute name='{primaryName}' />" +
                                $"    <filter type='and'>" +
                                $"      <condition attribute='{primaryKey}' operator='in'>{values}</condition>" +
                                $"    </filter>" +
                                $"  </entity>" +
                                $"</fetch>";
                var binNames = _orgService.RetrieveMultiple(new FetchExpression(nameFetch));
                foreach (var e in binNames.Entities)
                {
                    var n = e.GetAttributeValue<string>(primaryName);
                    if (!string.IsNullOrEmpty(n)) originalNames[e.Id] = n;
                }
            }

            var results = new List<RestoreResultEntry>();
            var reporter = guids.Count > 1 ? McpProgressContext.Current : McpProgressReporter.None;
            if (guids.Count > 1)
                reporter.Report(0, guids.Count, $"Restoring {guids.Count} soft-deleted '{logicalName}' record(s)...", force: true);

            int restored = 0;
            int processed = 0;
            foreach (var g in guids)
            {
                reporter.CancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var target = new Entity(logicalName, Guid.Parse(g));
                    if (applyPrefix && originalNames.TryGetValue(target.Id, out var originalName))
                        target[primaryName] = namePrefix + originalName;
                    var restore = new OrganizationRequest("Restore")
                    {
                        Parameters =
                        {
                            ["Target"] = target
                        }
                    };
                    DataverseMutationExecutor.Execute(_context, _orgService, restore);
                    results.Add(new RestoreResultEntry
                    {
                        RecordId = g,
                        Status = "restored",
                        RestoredRecordId = g
                    });
                    restored++;
                }
                catch (Exception ex)
                {
                    results.Add(new RestoreResultEntry
                    {
                        RecordId = g,
                        Status = "failed",
                        Message = ex.Message
                    });
                }
                processed++;
                if (guids.Count > 1)
                    reporter.Report(processed, guids.Count, $"Restored {processed}/{guids.Count} '{logicalName}' record(s)...", force: processed == guids.Count);
            }

            var failed = results.Count(r => r.Status == "failed");

            var structured = new ManageDeletedRecordsResult
            {
                Action = "undo",
                EntityName = logicalName,
                EntityDisplayName = displayName,
                TotalRequested = guids.Count,
                Restored = restored,
                Failed = failed,
                Results = results
            };

            var text = failed == 0
                ? $"{logicalName}: Restored {restored}/{guids.Count} record(s)."
                : (restored == 0
                    ? $"{logicalName}: Restored 0/{guids.Count} record(s), {failed} failed."
                    : $"{logicalName}: Restored {restored}/{guids.Count} record(s), {failed} failed.");
            if (applyPrefix && restored > 0)
                text += $" Primary names prefixed with '{namePrefix}'. To restore without this prefix next time, pass name_prefix='' (empty).";

            if (failed == 0)
                return Success(text, structured);
            if (restored == 0)
                return Failed(text, structured);
            return Partial(text, structured);
        }

        private CallToolResult ExecuteStatus()
        {
            var orgRow = GetOrgRecycleBinConfigRow();
            bool? isOn;
            if (orgRow == null)
            {
                isOn = null;
            }
            else
            {
                bool isReady = orgRow.GetAttributeValue<bool?>("isreadyforrecyclebin").GetValueOrDefault(false);
                int state = orgRow.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 1;
                isOn = state == 0 && isReady;
            }
            int? currentDays = orgRow?.GetAttributeValue<int?>("cleanupintervalindays");
            int maxDays = GetMaxRetentionDays();

            int enabledTableCount = 0;
            var qe = new QueryExpression(RecycleBinConfigTable)
            {
                ColumnSet = new ColumnSet("recyclebinconfigid"),
                Criteria = new FilterExpression(LogicalOperator.And)
                {
                    Conditions =
                    {
                        new ConditionExpression("name", ConditionOperator.NotEqual, OrgRowName)
                    }
                }
            };
            enabledTableCount = _orgService.RetrieveMultiple(qe).Entities.Count;

            var warnings = new List<string>();
            if (!isOn.HasValue)
            {
                warnings.Add("Org-level RecycleBinConfig row not found -- deleted record keeping may be disabled.");
            }
            if (currentDays.HasValue && currentDays.Value >= MaxRetentionDays)
            {
                warnings.Add($"CleanupIntervalInDays at or near max ({MaxRetentionDays}). Records older than {MaxRetentionDays} days are auto-purged and cannot be restored.");
            }

            var structured = new ManageDeletedRecordsResult
            {
                Action = "status",
                SoftDeleteSupported = isOn,
                MaxRetentionDays = maxDays,
                CurrentRetentionDays = currentDays,
                EnabledTableCount = enabledTableCount,
                Warnings = warnings.Count > 0 ? warnings : null
            };

            var text = isOn == true
                ? $"Soft-delete is ON ({enabledTableCount} table(s), retention={currentDays ?? maxDays} days)."
                : isOn == false
                    ? $"Soft-delete is OFF (0 tables, retention would be {maxDays} days when enabled)."
                    : "Soft-delete state UNKNOWN (org row missing).";

            return Success(text, structured);
        }

        private CallToolResult ExecuteTurn(string turn, int retentionDays) =>
            ExecuteTurnAsync(turn, retentionDays, CancellationToken.None).GetAwaiter().GetResult();

        private async Task<CallToolResult> ExecuteTurnAsync(string turn, int retentionDays, CancellationToken cancellationToken)
        {
            var t = (turn ?? "").Trim().ToLowerInvariant();
            if (t != "on" && t != "off")
            {
                return Error(
                    $"turn='{turn}' is not valid.",
                    "Valid values: turn='on' (enable soft-delete) | turn='off' (disable soft-delete). " +
                    "Both empty and anything other than 'on'/'off' are rejected to avoid accidental toggles.");
            }

            if (_options.DryRun)
            {
                var retentionText = t == "on" ? $" with retention_days={retentionDays}" : "";
                var previewText = $"Would turn soft-delete {t.ToUpperInvariant()}{retentionText}.";
                var previewStructured = new ManageDeletedRecordsResult
                {
                    Action = "turn",
                    NewValue = t == "on",
                    MaxRetentionDays = t == "on" ? retentionDays : (int?)null,
                    CurrentRetentionDays = t == "on" ? retentionDays : (int?)null
                };
                return DryRun(previewText, previewStructured);
            }

            var currentOrgRow = GetOrgRecycleBinConfigRow();
            bool currentIsReady = currentOrgRow?.GetAttributeValue<bool?>("isreadyforrecyclebin").GetValueOrDefault(false) ?? false;
            int currentState = currentOrgRow?.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 1;
            bool currentlyOn = currentState == 0 && currentIsReady;
            bool requestedOn = t == "on";
            if (currentlyOn == requestedOn)
            {
                var stateWord = requestedOn ? "ON" : "OFF";
                var hint = requestedOn
                    ? "Call action='turn' turn='off' first to disable, then re-run with turn='on'."
                    : "Call action='turn' turn='on' first to enable, then re-run with turn='off'.";
                return Error(
                    $"Soft-delete is already {stateWord} at the org level. No state change was made.",
                    $"The org-level 'Keep deleted Dataverse records' feature is currently {stateWord} " +
                    $"(recyclebinconfig[organization].statecode={(currentOrgRow == null ? "(row missing)" : currentState.ToString())}, " +
                    $"isreadyforrecyclebin={(currentOrgRow == null ? "(row missing)" : currentIsReady.ToString())}). " +
                    $"This turn='{t}' request would be a no-op, so it was rejected to avoid unnecessary " +
                    $"DELETE + POST round-trips. {hint}");
            }

            const string requiredRoleName = DynamicsCrm.DevKit.Shared.Const.SystemAdministratorRoleName;
            if (!RoleGateHelper.IsSystemAdministrator(_orgService))
            {
                var haveRoles = RoleGateHelper.GetCurrentRoleNames(_orgService);
                var haveList = haveRoles.Count > 0
                    ? string.Join(", ", haveRoles)
                    : "(no roles assigned)";
                return Error(
                    $"Action 'turn' requires the '{requiredRoleName}' role. The calling user does not have it.",
                    $"Toggling soft-delete on/off at the org level is destructive (cascades per-table recyclebinconfig rows; turns future Deletes into permanent hard-deletes). " +
                    $"Ask a System Administrator to assign the '{requiredRoleName}' role to your user, then retry. " +
                    $"Current roles on the calling user: {haveList}.");
            }

            int actualRetention = retentionDays;
            if (t == "on")
            {
                if (retentionDays < MinRetentionDays ||
                    retentionDays > MaxRetentionDays)
                {
                    return Error(
                        $"retention_days={retentionDays} out of range.",
                        $"Valid range: {MinRetentionDays}..{MaxRetentionDays}. Default = {DefaultRetentionDays}.");
                }
            }
            else
            {
                actualRetention = DefaultRetentionDays;
            }

            var prevRow = GetOrgRecycleBinConfigRow();
            bool? previousOn;
            if (prevRow == null)
            {
                previousOn = null;
            }
            else
            {
                bool prevIsReady = prevRow.GetAttributeValue<bool?>("isreadyforrecyclebin").GetValueOrDefault(false);
                int prevState = prevRow.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 1;
                previousOn = prevState == 0 && prevIsReady;
            }

            if (t == "on")
            {
                var newId = TurnOn(actualRetention);
                var text = $"Soft-delete turned ON (new id={newId}, retention={actualRetention} days). Dataverse will provision per-table rows in the background (operationtype=104 'Process Table For RecycleBin').";
                var structured = new ManageDeletedRecordsResult
                {
                    Action = "turn",
                    PreviousValue = previousOn,
                    NewValue = true,
                    MaxRetentionDays = actualRetention,
                    CurrentRetentionDays = actualRetention
                };
                return Success(text, structured);
            }
            else
            {
                var envName = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    AskUser, _context.BypassElicitation,
                    $"Turn off Recycle Bin in {envName}?\n" +
                    "Future deletions will be permanent and cannot be restored.",
                    "confirmDisableRecycleBin",
                    "Yes, turn off Recycle Bin",
                    $"Disabling org-wide Recycle Bin in '{envName}'",
                    cancelledResult: new ManageDeletedRecordsResult { Action = "turn", PreviousValue = previousOn, NewValue = previousOn },
                    treatFalseAsDeclined: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (blocked != null) return blocked;
                cancellationToken.ThrowIfCancellationRequested();

                var deletedId = TurnOff();
                var text = $"Soft-delete turned OFF (deleted recyclebinconfig id={deletedId}). Dataverse will cascade-delete per-table rows in the background.";
                var structured = new ManageDeletedRecordsResult
                {
                    Action = "turn",
                    PreviousValue = previousOn,
                    NewValue = false
                };
                return Success(text, structured);
            }
        }

        private CallToolResult ExecuteSetRetention(int retentionDays, string entityName, string recordId)
        {
            if (!string.IsNullOrWhiteSpace(entityName) || !string.IsNullOrWhiteSpace(recordId))
                return Error(
                    "action='set_retention' configures org-level Recycle Bin retention. Omit entity_name and record_id.");

            if (retentionDays < MinRetentionDays || retentionDays > MaxRetentionDays)
                return Error(
                    $"retention_days={retentionDays} out of range.",
                    $"Valid range: {MinRetentionDays}..{MaxRetentionDays}. Default = {DefaultRetentionDays}.");

            var orgRow = GetOrgRecycleBinConfigRow();
            bool isReady = orgRow?.GetAttributeValue<bool?>("isreadyforrecyclebin").GetValueOrDefault(false) ?? false;
            int state = orgRow?.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 1;
            bool isOn = orgRow != null && state == 0 && isReady;
            if (!isOn)
            {
                return Error(
                    "Dataverse Recycle Bin is currently OFF (or not provisioned). Cannot update retention_days while disabled.",
                    "Enable Recycle Bin first via manage_data(resource='deleted', action='turn', payload={\"turn\":\"on\",\"retention_days\":30}).");
            }

            var currentDays = orgRow.GetAttributeValue<int?>("cleanupintervalindays");
            if (currentDays.HasValue && currentDays.Value == retentionDays)
            {
                return Success(
                    $"Soft-delete retention is already {retentionDays} day(s) (no changes).",
                    new ManageDeletedRecordsResult
                    {
                        Action = "set_retention",
                        Status = "no_changes",
                        SoftDeleteSupported = true,
                        MaxRetentionDays = retentionDays,
                        CurrentRetentionDays = retentionDays
                    });
            }

            if (_options.DryRun || _context.MutationsBlocked)
            {
                var beforeText = currentDays.HasValue ? currentDays.Value.ToString(CultureInfo.InvariantCulture) : "(default)";
                return DryRun(
                    $"Would update soft-delete retention period from {beforeText} to {retentionDays} day(s).",
                    new ManageDeletedRecordsResult
                    {
                        Action = "set_retention",
                        Status = "not_executed",
                        SoftDeleteSupported = true,
                        MaxRetentionDays = retentionDays,
                        CurrentRetentionDays = currentDays
                    });
            }

            const string requiredRoleName = DynamicsCrm.DevKit.Shared.Const.SystemAdministratorRoleName;
            if (!RoleGateHelper.IsSystemAdministrator(_orgService))
            {
                var haveRoles = RoleGateHelper.GetCurrentRoleNames(_orgService);
                var haveList = haveRoles.Count > 0 ? string.Join(", ", haveRoles) : "(no roles assigned)";
                return Error(
                    $"Action 'set_retention' requires the '{requiredRoleName}' role. The calling user does not have it.",
                    $"Ask a System Administrator to assign the '{requiredRoleName}' role to your user, then retry. Current roles on the calling user: {haveList}.");
            }

            EnsureMutationAllowed();
            var update = new Entity(RecycleBinConfigTable, orgRow.Id)
            {
                ["cleanupintervalindays"] = retentionDays
            };
            DataverseMutationExecutor.Update(_context, _orgService, update);

            var readback = GetOrgRecycleBinConfigRow();
            var verifiedDays = readback?.GetAttributeValue<int?>("cleanupintervalindays");
            if (verifiedDays != retentionDays)
            {
                return Partial(
                    $"Updated Recycle Bin retention to {retentionDays} day(s), but readback returned {verifiedDays?.ToString(CultureInfo.InvariantCulture) ?? "null"}.",
                    new ManageDeletedRecordsResult
                    {
                        Action = "set_retention",
                        Status = "updated_readback_mismatch",
                        SoftDeleteSupported = true,
                        MaxRetentionDays = verifiedDays ?? retentionDays,
                        CurrentRetentionDays = verifiedDays
                    });
            }

            return Success(
                $"Updated soft-delete retention period from {currentDays?.ToString(CultureInfo.InvariantCulture) ?? "(default)"} to {retentionDays} day(s).",
                new ManageDeletedRecordsResult
                {
                    Action = "set_retention",
                    Status = "updated",
                    SoftDeleteSupported = true,
                    MaxRetentionDays = retentionDays,
                    CurrentRetentionDays = retentionDays
                });
        }

        private async Task<CallToolResult> ExecuteEmptyAsync(string entityName, string recordId, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(entityName) || !string.IsNullOrWhiteSpace(recordId))
                return Error(
                    "action='empty' purges the entire org-level Recycle Bin. Omit entity_name and record_id.",
                    "EmptyRecycleBin removes all soft-deleted records and attachments across every Recycle Bin-enabled table in the environment.");

            cancellationToken.ThrowIfCancellationRequested();

            var orgRow = GetOrgRecycleBinConfigRow();
            bool isReady = orgRow?.GetAttributeValue<bool?>("isreadyforrecyclebin").GetValueOrDefault(false) ?? false;
            int state = orgRow?.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 1;
            bool isOn = orgRow != null && state == 0 && isReady;
            if (!isOn)
            {
                return Error(
                    "Dataverse Recycle Bin is currently OFF (or not provisioned). Nothing to empty.",
                    "Call manage_data(resource='deleted', action='status') to inspect Recycle Bin configuration.");
            }

            var tableQuery = new QueryExpression(RecycleBinConfigTable)
            {
                ColumnSet = new ColumnSet("recyclebinconfigid"),
                Criteria = new FilterExpression(LogicalOperator.And)
                {
                    Conditions =
                    {
                        new ConditionExpression("name", ConditionOperator.NotEqual, OrgRowName)
                    }
                }
            };
            var enabledTableCount = _orgService.RetrieveMultiple(tableQuery).Entities.Count;
            var envName = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;

            if (_options.DryRun || _context.MutationsBlocked)
            {
                var preview = new ManageDeletedRecordsResult
                {
                    Action = "empty",
                    SoftDeleteSupported = true,
                    EnabledTableCount = enabledTableCount,
                    Warnings = new List<string>
                    {
                        "EmptyRecycleBin permanently and irreversibly purges ALL soft-deleted records and attachments across the entire environment.",
                        "Execution requires System Administrator role and strict 2FA confirmation (typing 'EMPTY_RECYCLE_BIN')."
                    }
                };
                return DryRun(
                    $"Would PERMANENTLY EMPTY the Dataverse Recycle Bin in '{envName}' ({enabledTableCount} enabled table(s)).",
                    preview);
            }

            const string requiredRoleName = DynamicsCrm.DevKit.Shared.Const.SystemAdministratorRoleName;
            if (!RoleGateHelper.IsSystemAdministrator(_orgService))
            {
                var haveRoles = RoleGateHelper.GetCurrentRoleNames(_orgService);
                var haveList = haveRoles.Count > 0 ? string.Join(", ", haveRoles) : "(no roles assigned)";
                return Error(
                    $"Action 'empty' requires the '{requiredRoleName}' role. The calling user does not have it.",
                    $"Emptying the Recycle Bin permanently deletes all soft-deleted records org-wide and cannot be undone. Current roles: {haveList}.");
            }

            const string confirmToken = "EMPTY_RECYCLE_BIN";
            var confirmMessage =
                $"Permanently empty the Recycle Bin in {envName} ({enabledTableCount} table(s))?\n" +
                "All soft-deleted records and files will be permanently lost and cannot be restored.";

            var confirm = await InteractiveConfirmation.RequestAsync(
                AskUser,
                confirmMessage,
                "confirmEmptyRecycleBin",
                "Yes, empty Recycle Bin",
                cancellationToken,
                _context.BypassElicitation,
                requiredTextField: "confirmPhrase",
                requiredTextTitle: $"Type '{confirmToken}' to confirm",
                expectedTextValue: confirmToken,
                actionDescription: $"Emptying Dataverse Recycle Bin in '{envName}'").ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Emptying Dataverse Recycle Bin in '{envName}'",
                    new ManageDeletedRecordsResult
                    {
                        Action = "empty",
                        SoftDeleteSupported = true,
                        EnabledTableCount = enabledTableCount
                    });

            EnsureMutationAllowed();
            cancellationToken.ThrowIfCancellationRequested();

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 25, $"Emptying Dataverse Recycle Bin in '{envName}'...", cancellationToken).ConfigureAwait(false);
            EmptyRecycleBinOutcome emptyResult;
            using (reporter.StartHeartbeat("Waiting for Dataverse EmptyRecycleBin...", 60, 100))
            {
                emptyResult = ExecuteEmptyRecycleBin();
            }

            if (emptyResult.IsUnsupported)
            {
                await McpDeletePipeline.ReportStageAsync(reporter, 100, $"EmptyRecycleBin is not supported in '{envName}'. No data was modified.", cancellationToken).ConfigureAwait(false);
                var unsupportedStructured = new ManageDeletedRecordsResult
                {
                    Action = "empty",
                    Status = "unsupported",
                    Executed = false,
                    Supported = false,
                    Reason = "dataverse_empty_recycle_bin_unsupported",
                    SoftDeleteSupported = true,
                    EnabledTableCount = enabledTableCount,
                    DataverseErrorCode = emptyResult.ErrorCode,
                    DataverseMessage = emptyResult.ErrorMessage,
                    HttpStatusCode = emptyResult.HttpStatusCode,
                    RequestMethod = emptyResult.RequestMethod,
                    RequestUrl = emptyResult.RequestUrl,
                    RequestPayload = emptyResult.RequestPayload,
                    Warnings = new List<string>
                    {
                        "Dataverse does not support EmptyRecycleBin on this environment. No soft-deleted records were purged; all Recycle Bin records remain intact.",
                        "Soft-deleted records will auto-purge after the retention window, or you can disable Recycle Bin via manage_data(resource='deleted', action='turn', payload={\"turn\":\"off\"})."
                    }
                };
                return Failed(
                    $"EmptyRecycleBin is not supported by Dataverse in '{envName}'. No soft-deleted records were purged; Recycle Bin data was preserved.",
                    unsupportedStructured);
            }

            if (!emptyResult.Succeeded)
            {
                await McpDeletePipeline.ReportStageAsync(reporter, 100, $"EmptyRecycleBin failed in '{envName}'.", cancellationToken).ConfigureAwait(false);
                var hint = emptyResult.IsContractMismatch
                    ? "Dataverse rejected the EmptyRecycleBin Web API request contract/payload. Inspect the reported HTTP status, request URL/method/payload, and environment $metadata signature for EmptyRecycleBin."
                    : "Check Dataverse permissions/status and inspect Recycle Bin state via manage_data(resource='deleted', action='status').";
                return Error(
                    emptyResult.ErrorMessage,
                    hint,
                    details: new
                    {
                        action = "empty",
                        executed = false,
                        errorCategory = emptyResult.IsContractMismatch ? "contract_mismatch" : "webapi_error",
                        transport = emptyResult.Transport,
                        requestMethod = emptyResult.RequestMethod,
                        requestUrl = emptyResult.RequestUrl,
                        requestPayload = emptyResult.RequestPayload,
                        httpStatusCode = emptyResult.HttpStatusCode,
                        httpReasonPhrase = emptyResult.HttpReasonPhrase,
                        errorCode = emptyResult.ErrorCode,
                        message = emptyResult.ErrorMessage,
                        responseBody = emptyResult.ResponseBody
                    });
            }

            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Dataverse Recycle Bin emptied in '{envName}'.", cancellationToken).ConfigureAwait(false);

            var deletedCount = emptyResult.DeletedCount;
            var structured = new ManageDeletedRecordsResult
            {
                Action = "empty",
                Status = "emptied",
                Executed = true,
                Supported = true,
                Transport = emptyResult.Transport,
                RequestMethod = emptyResult.RequestMethod,
                RequestUrl = emptyResult.RequestUrl,
                RequestPayload = emptyResult.RequestPayload,
                SoftDeleteSupported = true,
                EnabledTableCount = enabledTableCount,
                DeletedCount = deletedCount
            };
            var countSummary = deletedCount.HasValue ? $" Removed {deletedCount.Value} deleted-item reference(s)." : "";
            return Success(
                $"Emptied Dataverse Recycle Bin in '{envName}' ({enabledTableCount} enabled table(s)).{countSummary} All soft-deleted records and attachments have been permanently purged.",
                structured);
        }

        private sealed class EmptyRecycleBinWebApiContract
        {
            public bool MetadataInspected { get; init; }
            public bool HasPublicScopeParameter { get; init; }
            public bool HasHiddenScopeFieldMask4 { get; init; }
            public string RequestBody => HasPublicScopeParameter ? """{"Scope":"Org"}""" : "{}";
        }

        private sealed class EmptyRecycleBinOutcome
        {
            public bool Succeeded { get; init; }
            public bool IsUnsupported { get; init; }
            public bool IsContractMismatch { get; init; }
            public int? DeletedCount { get; init; }
            public string Transport { get; init; }
            public string ErrorCode { get; init; }
            public string ErrorMessage { get; init; }
            public int? HttpStatusCode { get; init; }
            public string HttpReasonPhrase { get; init; }
            public string RequestMethod { get; init; }
            public string RequestUrl { get; init; }
            public string RequestPayload { get; init; }
            public string ResponseBody { get; init; }

            public static EmptyRecycleBinOutcome Success(
                int? deletedCount,
                string transport,
                string requestMethod = null,
                string requestUrl = null,
                string requestPayload = null) => new()
            {
                Succeeded = true,
                DeletedCount = deletedCount,
                Transport = transport,
                RequestMethod = requestMethod,
                RequestUrl = requestUrl,
                RequestPayload = requestPayload
            };

            public static EmptyRecycleBinOutcome Unsupported(
                string errorCode,
                string errorMessage,
                int? httpStatusCode = null,
                string requestMethod = null,
                string requestUrl = null,
                string requestPayload = null) => new()
            {
                IsUnsupported = true,
                ErrorCode = errorCode,
                ErrorMessage = errorMessage,
                HttpStatusCode = httpStatusCode,
                RequestMethod = requestMethod,
                RequestUrl = requestUrl,
                RequestPayload = requestPayload
            };

            public static EmptyRecycleBinOutcome Failure(
                string errorCode,
                string errorMessage,
                string transport = "webapi",
                bool isContractMismatch = false,
                int? httpStatusCode = null,
                string httpReasonPhrase = null,
                string requestMethod = null,
                string requestUrl = null,
                string requestPayload = null,
                string responseBody = null) => new()
            {
                ErrorCode = errorCode,
                ErrorMessage = errorMessage,
                Transport = transport,
                IsContractMismatch = isContractMismatch,
                HttpStatusCode = httpStatusCode,
                HttpReasonPhrase = httpReasonPhrase,
                RequestMethod = requestMethod,
                RequestUrl = requestUrl,
                RequestPayload = requestPayload,
                ResponseBody = responseBody
            };
        }

        private EmptyRecycleBinOutcome ExecuteEmptyRecycleBin()
        {
            EmptyRecycleBinOutcome webApiUnsupported = null;

            if (_webApi != null)
            {
                var contract = ResolveEmptyRecycleBinWebApiContract();
                var webApiOutcome = TryExecuteEmptyRecycleBinWebApi(contract);
                if (webApiOutcome.Succeeded || !webApiOutcome.IsUnsupported)
                    return webApiOutcome;
                webApiUnsupported = webApiOutcome;
            }

            if (_orgService != null)
            {
                var orgOutcome = TryExecuteEmptyRecycleBinOrgService();
                if (orgOutcome.Succeeded || !orgOutcome.IsUnsupported)
                    return orgOutcome;

                if (webApiUnsupported != null)
                {
                    var combinedMessage = string.IsNullOrWhiteSpace(webApiUnsupported.ErrorMessage)
                        ? orgOutcome.ErrorMessage
                        : string.IsNullOrWhiteSpace(orgOutcome.ErrorMessage)
                            ? webApiUnsupported.ErrorMessage
                            : $"Web API: {webApiUnsupported.ErrorMessage} | Organization Service: {orgOutcome.ErrorMessage}";
                    return EmptyRecycleBinOutcome.Unsupported(
                        orgOutcome.ErrorCode ?? webApiUnsupported.ErrorCode,
                        combinedMessage,
                        httpStatusCode: webApiUnsupported.HttpStatusCode,
                        requestMethod: webApiUnsupported.RequestMethod,
                        requestUrl: webApiUnsupported.RequestUrl,
                        requestPayload: webApiUnsupported.RequestPayload);
                }

                return orgOutcome;
            }

            return webApiUnsupported ?? EmptyRecycleBinOutcome.Unsupported("0x80040315", "EmptyRecycleBin is not supported by Dataverse.");
        }

        /// <summary>
        /// Best-effort read-only inspection of <c>sdkmessagerequestfield</c> for
        /// <c>EmptyRecycleBin</c> on <c>endpoint='api/data'</c>.
        /// <list type="bullet">
        ///   <item>If <c>Scope</c> is exposed publicly in OData CSDL (<c>(fieldmask &amp; 4) == 0</c>), sends <c>{"Scope":"Org"}</c> (matching <c>msft_RecycleBinUtils.js</c>).</item>
        ///   <item>Otherwise (0 parameters or <c>Scope</c> hidden from CSDL by <c>fieldmask=4</c>), sends <c>{}</c> to match the published 0-parameter CSDL signature.</item>
        /// </list>
        /// </summary>
        private EmptyRecycleBinWebApiContract ResolveEmptyRecycleBinWebApiContract()
        {
            if (_orgService == null)
                return new EmptyRecycleBinWebApiContract();

            try
            {
                const string fetch = """
                    <fetch top="20">
                      <entity name="sdkmessagerequestfield">
                        <attribute name="name" />
                        <attribute name="fieldmask" />
                        <attribute name="optional" />
                        <link-entity name="sdkmessagerequest" from="sdkmessagerequestid" to="sdkmessagerequestid" alias="req">
                          <filter>
                            <condition attribute="name" operator="eq" value="EmptyRecycleBin" />
                          </filter>
                          <link-entity name="sdkmessagepair" from="sdkmessagepairid" to="sdkmessagepairid" alias="pair">
                            <filter>
                              <condition attribute="endpoint" operator="eq" value="api/data" />
                            </filter>
                          </link-entity>
                        </link-entity>
                      </entity>
                    </fetch>
                    """;

                var fields = _orgService.RetrieveMultiple(new FetchExpression(fetch));
                if (fields?.Entities == null || fields.Entities.Count == 0)
                    return new EmptyRecycleBinWebApiContract { MetadataInspected = true };

                var hasPublicScope = false;
                var hasHiddenScopeMask4 = false;
                foreach (var field in fields.Entities)
                {
                    var name = field.GetAttributeValue<string>("name");
                    if (!string.Equals(name, "Scope", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var mask = field.GetAttributeValue<int?>("fieldmask") ?? 0;
                    if ((mask & 4) != 0)
                        hasHiddenScopeMask4 = true;
                    else
                        hasPublicScope = true;
                }

                return new EmptyRecycleBinWebApiContract
                {
                    MetadataInspected = true,
                    HasPublicScopeParameter = hasPublicScope,
                    HasHiddenScopeFieldMask4 = hasHiddenScopeMask4
                };
            }
            catch
            {
                return new EmptyRecycleBinWebApiContract();
            }
        }

        private EmptyRecycleBinOutcome TryExecuteEmptyRecycleBinWebApi(EmptyRecycleBinWebApiContract contract)
        {
            const string requestMethod = "POST";
            const string requestUrl = "EmptyRecycleBin";
            var requestPayload = contract.RequestBody;
            var headers = new Dictionary<string, List<string>>
            {
                { "Accept", new List<string> { "application/json" } },
                { "OData-MaxVersion", new List<string> { "4.0" } },
                { "OData-Version", new List<string> { "4.0" } }
            };

            try
            {
                using var resp = DataverseWebApiMutationExecutor.Execute(
                    _context,
                    _webApi,
                    HttpMethod.Post,
                    requestUrl,
                    requestPayload,
                    headers,
                    "application/json");

                var body = resp.Content != null ? resp.Content.ReadAsStringAsync().GetAwaiter().GetResult() : "";
                var statusCode = (int)resp.StatusCode;
                var reasonPhrase = resp.ReasonPhrase ?? resp.StatusCode.ToString();
                if (statusCode >= 200 && statusCode < 300)
                {
                    var deletedCount = ParseDeletedCountFromJson(body);
                    return EmptyRecycleBinOutcome.Success(deletedCount, "webapi", requestMethod, requestUrl, requestPayload);
                }

                return ClassifyWebApiError(statusCode, reasonPhrase, body, null, contract, requestMethod, requestUrl, requestPayload);
            }
            catch (WebApiHttpException webApiEx)
            {
                var statusCode = webApiEx.Response != null ? (int)webApiEx.Response.StatusCode : 0;
                var reasonPhrase = webApiEx.Response?.ReasonPhrase ?? (statusCode > 0 ? ((System.Net.HttpStatusCode)statusCode).ToString() : "");
                var body = webApiEx.Response?.Content ?? "";
                return ClassifyWebApiError(statusCode, reasonPhrase, body, webApiEx.Message, contract, requestMethod, requestUrl, requestPayload);
            }
        }

        private static EmptyRecycleBinOutcome ClassifyWebApiError(
            int statusCode,
            string reasonPhrase,
            string body,
            string fallbackMessage,
            EmptyRecycleBinWebApiContract contract,
            string requestMethod,
            string requestUrl,
            string requestPayload)
        {
            var (odataCode, odataMessage) = ExtractODataError(body);
            var displayMessage = !string.IsNullOrWhiteSpace(odataMessage)
                ? odataMessage
                : (!string.IsNullOrWhiteSpace(body)
                    ? body.Trim()
                    : (!string.IsNullOrWhiteSpace(fallbackMessage)
                        ? fallbackMessage
                        : $"HTTP {statusCode} {reasonPhrase}"));
            var displayCode = !string.IsNullOrWhiteSpace(odataCode)
                ? odataCode
                : (statusCode > 0 ? $"HTTP {statusCode}" : null);

            if (IsEmptyRecycleBinUnsupportedHttp(statusCode, odataCode, displayMessage, body, contract))
            {
                var unsupportedMsg = statusCode > 0
                    ? $"HTTP {statusCode} ({displayCode ?? "unsupported"}): {displayMessage}"
                    : displayMessage;
                return EmptyRecycleBinOutcome.Unsupported(
                    displayCode,
                    unsupportedMsg,
                    httpStatusCode: statusCode > 0 ? statusCode : null,
                    requestMethod: requestMethod,
                    requestUrl: requestUrl,
                    requestPayload: requestPayload);
            }

            var isContractMismatch = IsEmptyRecycleBinContractMismatchHttp(statusCode, odataCode, displayMessage, body);
            var truncatedBody = string.IsNullOrWhiteSpace(body)
                ? null
                : (body.Length > 2000 ? body.Substring(0, 2000) + "... (truncated)" : body);
            var statusLabel = statusCode > 0
                ? (string.IsNullOrWhiteSpace(reasonPhrase) ? $"HTTP {statusCode}" : $"HTTP {statusCode} {reasonPhrase}")
                : "Web API error";
            return EmptyRecycleBinOutcome.Failure(
                displayCode,
                $"{requestMethod} {requestUrl} returned {statusLabel}: {displayMessage}",
                transport: "webapi",
                isContractMismatch: isContractMismatch,
                httpStatusCode: statusCode > 0 ? statusCode : null,
                httpReasonPhrase: string.IsNullOrWhiteSpace(reasonPhrase) ? null : reasonPhrase,
                requestMethod: requestMethod,
                requestUrl: requestUrl,
                requestPayload: requestPayload,
                responseBody: truncatedBody);
        }

        private EmptyRecycleBinOutcome TryExecuteEmptyRecycleBinOrgService()
        {
            try
            {
                var emptyResponse = DataverseMutationExecutor.Execute(_context, _orgService, new OrganizationRequest("EmptyRecycleBin"));
                int? deletedCount = null;
                if (emptyResponse?.Results != null && emptyResponse.Results.TryGetValue("DeletedCount", out var rawDeletedCount) && rawDeletedCount != null)
                {
                    if (rawDeletedCount is int intCount)
                        deletedCount = intCount;
                    else if (rawDeletedCount is long longCount && longCount <= int.MaxValue && longCount >= int.MinValue)
                        deletedCount = (int)longCount;
                    else if (int.TryParse(rawDeletedCount.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCount))
                        deletedCount = parsedCount;
                }
                return EmptyRecycleBinOutcome.Success(deletedCount, "organization_service");
            }
            catch (FaultException<OrganizationServiceFault> faultEx) when (IsEmptyRecycleBinUnsupportedFault(faultEx))
            {
                var code = faultEx.Detail != null ? $"0x{faultEx.Detail.ErrorCode:X8}" : "0x80040315";
                var msg = faultEx.Detail?.Message ?? faultEx.Message;
                return EmptyRecycleBinOutcome.Unsupported(code, msg);
            }
            catch (NotSupportedException ex)
            {
                return EmptyRecycleBinOutcome.Unsupported("0x80040315", ex.Message);
            }
        }

        private static bool IsEmptyRecycleBinUnsupportedFault(FaultException<OrganizationServiceFault> faultEx)
        {
            const int notSupportedCode = unchecked((int)0x80040315);
            const int featureDisabledCode = unchecked((int)0x80061113);
            if (faultEx?.Detail?.ErrorCode == notSupportedCode ||
                faultEx?.Detail?.InnerFault?.ErrorCode == notSupportedCode ||
                faultEx?.Detail?.ErrorCode == featureDisabledCode ||
                faultEx?.Detail?.InnerFault?.ErrorCode == featureDisabledCode)
                return true;

            var combined = $"{faultEx?.Detail?.Message} {faultEx?.Detail?.InnerFault?.Message} {faultEx?.Message}";
            return IsEmptyRecycleBinUnsupportedText(combined);
        }

        private static bool IsEmptyRecycleBinUnsupportedHttp(
            int statusCode,
            string odataCode,
            string odataMessage,
            string body,
            EmptyRecycleBinWebApiContract contract)
        {
            if (statusCode == 404 || statusCode == 501)
                return true;

            if (!string.IsNullOrWhiteSpace(odataCode) &&
                (odataCode.Contains("0x80040315", StringComparison.OrdinalIgnoreCase) ||
                 odataCode.Contains("-2147220715", StringComparison.OrdinalIgnoreCase) ||
                 odataCode.Contains("0x80061113", StringComparison.OrdinalIgnoreCase) ||
                 odataCode.Contains("-2147086061", StringComparison.OrdinalIgnoreCase)))
                return true;

            // Server-side Dataverse platform mismatch (verified on Dataverse 9.2.26112.150 /
            // msft_RecycleBinBaseComponents 1.0.27.0): EmptyRecycleBin registers Scope with
            // fieldmask=4 (hidden from OData CSDL), yet its InternalOperation MethodInfo step
            // demands <Input><Name>Scope</Name></Input>. When the client sends the published
            // 0-parameter payload "{}", Dataverse returns HTTP 405 / 0x8004023b: "Unknown field: Scope".
            // Because we did NOT send "Scope", this is an unusable server-side action registration
            // rather than a client payload error.
            var combined = $"{odataMessage} {body}";
            if (statusCode == 405 &&
                contract != null &&
                !contract.HasPublicScopeParameter &&
                !string.IsNullOrWhiteSpace(odataCode) &&
                (odataCode.Contains("0x8004023b", StringComparison.OrdinalIgnoreCase) ||
                 odataCode.Contains("-2147220933", StringComparison.OrdinalIgnoreCase)) &&
                combined.Contains("Unknown field: Scope", StringComparison.OrdinalIgnoreCase))
                return true;

            return IsEmptyRecycleBinUnsupportedText(combined);
        }

        private static bool IsEmptyRecycleBinContractMismatchHttp(int statusCode, string odataCode, string odataMessage, string body)
        {
            if (statusCode == 400 || statusCode == 405 || statusCode == 415 || statusCode == 422)
                return true;

            if (!string.IsNullOrWhiteSpace(odataCode) &&
                (odataCode.Contains("0x80048d19", StringComparison.OrdinalIgnoreCase) ||
                 odataCode.Contains("0x8004023b", StringComparison.OrdinalIgnoreCase)))
                return true;

            var combined = $"{odataMessage} {body}";
            return combined.Contains("not a valid parameter", StringComparison.OrdinalIgnoreCase) ||
                   combined.Contains("Error identified in Payload", StringComparison.OrdinalIgnoreCase) ||
                   combined.Contains("Unknown field:", StringComparison.OrdinalIgnoreCase) ||
                   combined.Contains("ODataException", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsEmptyRecycleBinUnsupportedText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;

            if (text.Contains("0x80040315", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("-2147220715", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("0x80061113", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("-2147086061", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Request not supported", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Resource not found for the segment", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("No sdk message", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("action is not supported", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("feature isn't enabled for your organization", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("feature is not enabled for your organization", StringComparison.OrdinalIgnoreCase))
                return true;

            return text.Contains("EmptyRecycleBin", StringComparison.OrdinalIgnoreCase) &&
                   (text.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("does not exist", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("unknown message", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("unidentified resource", StringComparison.OrdinalIgnoreCase));
        }

        private static int? ParseDeletedCountFromJson(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return null;

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return null;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!string.Equals(prop.Name, "DeletedCount", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (prop.Value.ValueKind == JsonValueKind.Number)
                    {
                        if (prop.Value.TryGetInt32(out var intVal))
                            return intVal;
                        if (prop.Value.TryGetInt64(out var longVal) && longVal >= int.MinValue && longVal <= int.MaxValue)
                            return (int)longVal;
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.String &&
                             int.TryParse(prop.Value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedVal))
                    {
                        return parsedVal;
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed or non-JSON body on 2xx responses.
            }

            return null;
        }

        private static (string Code, string Message) ExtractODataError(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return (null, null);

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return (null, null);

                if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
                {
                    var code = err.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.String
                        ? codeEl.GetString()
                        : null;
                    var msg = err.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                        ? msgEl.GetString()
                        : null;
                    return (code, msg);
                }

                if (doc.RootElement.TryGetProperty("Message", out var topMsg) && topMsg.ValueKind == JsonValueKind.String)
                    return (null, topMsg.GetString());
                if (doc.RootElement.TryGetProperty("message", out var lowerMsg) && lowerMsg.ValueKind == JsonValueKind.String)
                    return (null, lowerMsg.GetString());
            }
            catch (JsonException)
            {
                // Body is not JSON.
            }

            return (null, null);
        }

        private Guid? TurnOff()
        {
            EnsureMutationAllowed();
            var row = GetOrgRecycleBinConfigRow();
            if (row == null) return null;
            var id = row.Id;

            var setState = new SetStateRequest
            {
                EntityMoniker = new EntityReference(RecycleBinConfigTable, id),
                State = new OptionSetValue(1),
                Status = new OptionSetValue(2)
            };
            DataverseMutationExecutor.Execute(_context, _orgService, setState);
            return id;
        }

        private string TurnOn(int retentionDays)
        {
            EnsureMutationAllowed();
            if (retentionDays < MinRetentionDays) retentionDays = MinRetentionDays;
            if (retentionDays > MaxRetentionDays) retentionDays = MaxRetentionDays;

            var row = GetOrgRecycleBinConfigRow();
            if (row != null)
            {
                var setState = new SetStateRequest
                {
                    EntityMoniker = new EntityReference(RecycleBinConfigTable, row.Id),
                    State = new OptionSetValue(0),
                    Status = new OptionSetValue(1)
                };
                    DataverseMutationExecutor.Execute(_context, _orgService, setState);

                var currentDays = row.GetAttributeValue<int?>("cleanupintervalindays");
                if (!currentDays.HasValue || currentDays.Value != retentionDays)
                {
                    var update = new Entity(RecycleBinConfigTable, row.Id)
                    {
                        ["cleanupintervalindays"] = retentionDays
                    };
                    DataverseMutationExecutor.Update(_context, _orgService, update);
                }

                return row.Id.ToString();
            }

            var entityId = GetOrganizationEntityId();

            var payload = "{" +
                "\"cleanupintervalindays\":" + retentionDays.ToString(CultureInfo.InvariantCulture) + "," +
                "\"extensionofrecordid@OData.Community.Display.V1.FormattedValue\":\"OrganizationId\"," +
                "\"extensionofrecordid@odata.bind\":\"entities(" + entityId.ToString() + ")\"" +
                "}";
            var headers = new Dictionary<string, List<string>>
            {
                { "Accept", new List<string> { "application/json" } },
                { "OData-MaxVersion", new List<string> { "4.0" } },
                { "OData-Version", new List<string> { "4.0" } },
                { "Prefer", new List<string> { "return=representation", "odata.include-annotations=\"*\"" } }
            };

            using var resp = DataverseWebApiMutationExecutor.Execute(
                _context,
                _webApi,
                HttpMethod.Post,
                "recyclebinconfigs",
                payload,
                headers,
                "application/json");

            var body = resp.Content != null ? resp.Content.ReadAsStringAsync().GetAwaiter().GetResult() : "";
            int code = (int)resp.StatusCode;
            if (code < 200 || code >= 300)
                throw new InvalidOperationException("POST /recyclebinconfigs returned HTTP " + code + ": " + body);

            string newId = "(see response body)";
            if (resp.Headers != null && resp.Headers.TryGetValues("OData-EntityId", out var vals))
            {
                var entId = string.Join("", vals);
                int idx = entId.LastIndexOf('(');
                if (idx > 0 && entId.EndsWith(")"))
                    newId = entId.Substring(idx + 1, entId.Length - idx - 2);
            }
            if (newId == "(see response body)")
            {
                int iStart = body.IndexOf("recyclebinconfigs(", StringComparison.OrdinalIgnoreCase);
                if (iStart >= 0)
                {
                    int iEnd = body.IndexOf(')', iStart);
                    if (iEnd > iStart)
                        newId = body.Substring(iStart + "recyclebinconfigs(".Length, iEnd - iStart - "recyclebinconfigs(".Length);
                }
            }
            if (newId == "(see response body)" && !string.IsNullOrWhiteSpace(body))
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("recyclebinconfigid", out var idProperty))
                {
                    var idText = idProperty.GetString();
                    if (!string.IsNullOrWhiteSpace(idText))
                        newId = idText;
                }
            }

            return newId;
        }

        private void EnsureMutationAllowed()
        {
            // Keep one fail-closed mutation policy. Action-level _options.DryRun
            // checks are only for producing the preview response; this assertion
            // protects the boundary even if a caller reaches the helper directly.
            _context.AssertMutationAllowed("Manage deleted records mutation");
        }

        private int GetMaxRetentionDays()
        {
            var row = GetOrgRecycleBinConfigRow();
            if (row == null) return MaxRetentionDays;
            int? days = row.GetAttributeValue<int?>("cleanupintervalindays");
            if (!days.HasValue || days.Value < 1) return MaxRetentionDays;
            return Math.Min(days.Value, MaxRetentionDays);
        }

        private Entity GetOrgRecycleBinConfigRow()
        {
            var qe = new QueryExpression(RecycleBinConfigTable)
            {
                ColumnSet = new ColumnSet("recyclebinconfigid", "name", "isreadyforrecyclebin", "cleanupintervalindays", "statecode"),
                Criteria = new FilterExpression(LogicalOperator.And)
                {
                    Conditions =
                    {
                        new ConditionExpression("name", ConditionOperator.Equal, OrgRowName)
                    }
                }
            };
            var result = _orgService.RetrieveMultiple(qe);
            return result.Entities.Count == 1 ? result.Entities[0] : null;
        }

        private Guid GetOrganizationEntityId()
        {
            if (_cachedOrganizationEntityId.HasValue) return _cachedOrganizationEntityId.Value;
            var qe = new QueryExpression("entity")
            {
                ColumnSet = new ColumnSet("entityid"),
                Criteria = new FilterExpression(LogicalOperator.And)
                {
                    Conditions =
                    {
                        new ConditionExpression("logicalname", ConditionOperator.Equal, "organization")
                    }
                }
            };
            var result = _orgService.RetrieveMultiple(qe);
            if (result.Entities.Count == 0)
                throw new InvalidOperationException("entity row not found for logicalname='organization'");
            _cachedOrganizationEntityId = result.Entities[0].Id;
            return _cachedOrganizationEntityId.Value;
        }

        private static string GetPrimaryKeyAttribute(string entityLogicalName)
        {
            if (entityLogicalName.EndsWith("ies", StringComparison.OrdinalIgnoreCase))
                return entityLogicalName.Substring(0, entityLogicalName.Length - 3) + "yid";
            if (entityLogicalName.EndsWith("s", StringComparison.OrdinalIgnoreCase))
                return entityLogicalName.Substring(0, entityLogicalName.Length - 1) + "id";
            return entityLogicalName + "id";
        }

        private static string GetPrimaryNameAttribute(string entityLogicalName)
        {
            return "name";
        }

        private static string FormatDate(DateTime? dt) =>
            dt.HasValue ? dt.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : null;

        private static string FormatRawValue(object v)
        {
            if (v == null) return "";
            return v switch
            {
                EntityReference er => string.IsNullOrWhiteSpace(er.Name) ? $"{er.LogicalName}:{er.Id}" : er.Name,
                OptionSetValue osv => osv.Value.ToString(),
                Money m => m.Value.ToString("N2", CultureInfo.InvariantCulture),
                DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                bool b => b ? "Yes" : "No",
                Guid g => g.ToString(),
                _ => v.ToString()
            };
        }

        private static string EscapeXml(string s) =>
            string.IsNullOrEmpty(s) ? s : s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
    }
}
