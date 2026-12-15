#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public sealed class ManageDataTool(IMcpConnectionResolver connections) : McpToolBase
    {
        private static readonly string[] RecordKeys =
        [
            "fields_json", "columns", "related_entity_name", "related_record_id", "relationship_name", "component_type", "bypass_custom_logic", "partition_id"
        ];

        private static readonly string[] RecordShareKeys = ["user_id", "team_id", "access_rights"];
        private static readonly string[] RecordUnshareKeys = ["user_id", "team_id"];
        private static readonly string[] RecordSetStateKeys = ["state", "status", "bypass_custom_logic"];
        private static readonly string[] RecordRemoveFromAccessTeamKeys = ["user_id", "team_template_id"];

        private static readonly string[] BulkKeys =
        [
            "records_json", "records_file_path", "max_parallelism", "bypass_custom_logic", "key_fields"
        ];

        private static readonly string[] BulkDeleteKeys = ["record_ids", "importsequencenumber", "preview", "batch_size", "max_parallelism", "bypass_custom_logic", "partition_id"];
        private static readonly string[] BulkDeleteJobKeys = ["entity_name", "fetchxml", "job_name", "preview", "send_email", "bypass_recycle_bin"];
        private static readonly string[] BulkDeleteJobStatusKeys = ["job_id", "record_id"];

        private static readonly string[] FileKeys =
        [
            "column_name", "file_path", "content_base64", "file_name", "full_size"
        ];

        private static readonly string[] DeletedKeys =
        [
            "record_ids", "name_filter", "max_records", "turn", "retention_days", "name_prefix"
        ];

        private static readonly string[] DemoKeys =
        [
            "from_date", "to_date", "count", "fields", "seed", "field_overrides"
        ];

        [McpServerTool(
            Name = "manage_data",
            Title = "Manage Dataverse records, bulk upserts and deletes, record files, deleted records, and demo data",
            ReadOnly = false,
            Idempotent = false,
            Destructive = true,
            UseStructuredContent = true,
            OutputSchemaType = typeof(JsonObject)),
        Description(
            "Manage Dataverse runtime data: single-record CRUD/associations/solutions/sharing, parallel bulk upsert, synchronous bulk delete (up to 100 explicit GUIDs), asynchronous BulkDelete jobs for large or filtered sets, file/image columns, soft-deleted records (Recycle Bin), and realistic demo data.\n\n" +
            "RESOURCES & ACTIONS:\n" +
            "- 'record': create | read | update | delete (supports payload.partition_id for Elastic Tables) | set_state | associate | disassociate | add_to_solution | remove_from_solution | list_solutions | add_solution_component | share | unshare | remove_from_access_team | remove_from_queue\n" +
            "- 'bulk': upsert (default) — parallel create/update/upsert by GUID or alternate key (up to 5,000 rows). delete — synchronous row-version checked transactions for standard tables or DeleteMultiple for Elastic Tables (optional payload.partition_id), up to 100 explicit GUIDs. delete_job (alias async_delete) — preview or submit a confirmed native asynchronous BulkDeleteRequest for large or filtered sets without sending record GUID arrays. delete_job_status — read job progress and counts.\n" +
            "- 'file': info | upload | download | delete | undo — Delete backs up the file or full-sized image locally before clearing the column. Undo takes payload.backup_path (.meta.json or companion binary) and restores to the original record on the same environment host.\n" +
            "- 'deleted': list (default) | detail | undo | status | turn | set_retention (adjust retention_days 1-30 while ON) | empty (org-wide EmptyRecycleBin, SysAdmin + 2FA) — Recycle Bin / soft-deleted records\n" +
            "- 'demo': generate (default) — generate realistic demo records with date distribution\n\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://data_operations_guide | sections: record share=record_share; record fields=field_formats; bulk upsert=bulk_upsert; bulk delete=bulk_delete; bulk delete job=bulk_delete_job; file delete and undo=file_backup\n" +
            "For read-only queries, use query_data.")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            [Description("Required: 'record', 'bulk', 'file', 'deleted', or 'demo'.")] string? resource = null,
            [Description("Action for the selected resource (see tool description and schema enum).")] string? action = null,
            [Description("Table display or logical name. For bulk delete_job and async_delete, supply the exact table logical name. Omit (or pass 'queueitem') for record remove_from_queue; omit for record add_solution_component.")] string? entity_name = null,
            [Description("Record GUID for record and file actions or deleted detail. File undo reads the target from the backup. For record remove_from_queue, supply the queueitem GUID; for record add_solution_component, supply the component GUID; for bulk delete_job_status, supply the job GUID.")]
            string? record_id = null,
            [Description("Unmanaged solution Display or unique name (for record solution actions).")] string? solution_name = null,
            [Description("Options for the selected resource and action. Pass a field object in fields_json. For bulk upsert, choose inline rows in records_json or a local JSON or CSV file in records_file_path. For record sharing, provide either user_id or team_id. For file undo, provide backup_path.")] JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'record', 'bulk', 'file', 'deleted', 'demo'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("record" or "bulk" or "file" or "deleted" or "demo"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'record', 'bulk', 'file', 'deleted', 'demo'."));

            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            var p = McpPayload.From(payload);
            var allowedKeys = normalizedResource switch
            {
                "record" when normalizedAction == "share" => RecordShareKeys,
                "record" when normalizedAction == "unshare" => RecordUnshareKeys,
                "record" when normalizedAction == "set_state" => RecordSetStateKeys,
                "record" when normalizedAction == "remove_from_access_team" => RecordRemoveFromAccessTeamKeys,
                "record" when normalizedAction == "remove_from_queue" => Array.Empty<string>(),
                "record" => RecordKeys,
                "bulk" when normalizedAction == "delete" => BulkDeleteKeys,
                "bulk" when normalizedAction is "delete_job" or "async_delete" => BulkDeleteJobKeys,
                "bulk" when normalizedAction == "delete_job_status" => BulkDeleteJobStatusKeys,
                "bulk" => BulkKeys,
                "file" when normalizedAction == "undo" => ["backup_path"],
                "file" => FileKeys,
                "deleted" => DeletedKeys,
                _ => DemoKeys
            };
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_data({normalizedResource})", "docs://data_operations_guide");
            if (keyError != null)
                return Task.FromResult(keyError);

            if (normalizedResource == "record" && normalizedAction is ("share" or "unshare" or "set_state" or "remove_from_access_team" or "remove_from_queue") && !string.IsNullOrWhiteSpace(solution_name))
                return Task.FromResult(Error("solution_name is not supported for record share, unshare, set_state, remove_from_access_team, or remove_from_queue."));
            if (normalizedResource == "bulk" && normalizedAction is not ("" or "upsert" or "delete" or "delete_job" or "async_delete" or "delete_job_status"))
                return Task.FromResult(Error($"Invalid action '{action?.Trim()}' for resource 'bulk'.", "Valid actions: 'upsert' (default), 'delete', 'delete_job' (alias 'async_delete'), or 'delete_job_status'."));
            if (normalizedResource == "deleted" && normalizedAction == "set_retention" && !p.HasKey("retention_days"))
                return Task.FromResult(Error("payload.retention_days (integer 1..30) is required for deleted set_retention."));
            if (normalizedResource == "bulk" && normalizedAction == "delete" &&
                (!string.IsNullOrWhiteSpace(record_id) || !string.IsNullOrWhiteSpace(solution_name)))
                return Task.FromResult(Error("Bulk delete accepts selectors only in payload.record_ids or payload.importsequencenumber."));
            if (normalizedResource == "bulk" && normalizedAction == "delete" &&
                Array.Exists(BulkDeleteKeys, key => p.HasKey(key) && p.GetJsonElement(key) == null))
                return Task.FromResult(Error("Bulk delete payload values cannot be null. Omit unused selectors."));
            if (normalizedResource == "bulk" && normalizedAction is ("delete_job" or "async_delete"))
            {
                if (!string.IsNullOrWhiteSpace(record_id) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Bulk delete_job accepts its table and query only through entity_name and payload."));
                if (entity_name != null && p.HasKey("entity_name") &&
                    !string.Equals(entity_name.Trim(), p.GetString("entity_name").Trim(), StringComparison.Ordinal))
                    return Task.FromResult(Error("Top-level entity_name and payload.entity_name must match exactly."));
                if (p.HasKey("entity_name") && p.GetJsonElement("entity_name") is not { ValueKind: System.Text.Json.JsonValueKind.String })
                    return Task.FromResult(Error("payload.entity_name must be a string table logical name."));
                if (p.HasKey("fetchxml") && p.GetJsonElement("fetchxml") is not { ValueKind: System.Text.Json.JsonValueKind.String })
                    return Task.FromResult(Error("payload.fetchxml must be a string."));
                if (p.HasKey("job_name") && p.GetJsonElement("job_name") is not { ValueKind: System.Text.Json.JsonValueKind.String })
                    return Task.FromResult(Error("payload.job_name must be a string."));
                if (p.HasKey("preview") && p.GetJsonElement("preview") is not { ValueKind: System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False })
                    return Task.FromResult(Error("payload.preview must be a JSON Boolean."));
                if (p.HasKey("send_email") && p.GetJsonElement("send_email") is not { ValueKind: System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False })
                    return Task.FromResult(Error("payload.send_email must be a JSON Boolean."));
                if (p.HasKey("bypass_recycle_bin") && p.GetJsonElement("bypass_recycle_bin") is not { ValueKind: System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False })
                    return Task.FromResult(Error("payload.bypass_recycle_bin must be a JSON Boolean."));
            }
            if (normalizedResource == "bulk" && normalizedAction == "delete_job_status")
            {
                if (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(solution_name))
                    return Task.FromResult(Error("Bulk delete_job_status accepts only job_id or record_id."));
                if (p.HasKey("job_id") && p.HasKey("record_id") && !string.Equals(p.GetString("job_id"), p.GetString("record_id"), StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(Error("payload.job_id and payload.record_id must match when both are supplied."));
                var selectedPayloadId = p.GetString("job_id", p.GetString("record_id"));
                if (!string.IsNullOrWhiteSpace(record_id) && !string.IsNullOrWhiteSpace(selectedPayloadId) &&
                    !string.Equals(record_id.Trim(), selectedPayloadId.Trim(), StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(Error("Top-level record_id and payload job ID must match when both are supplied."));
            }
            if (normalizedResource == "demo" && !string.IsNullOrEmpty(normalizedAction) && normalizedAction != "generate")
                return Task.FromResult(Error($"Invalid action '{action?.Trim()}' for resource 'demo'.", "Valid action: 'generate' (or omit action)."));
            if (normalizedResource == "file" && normalizedAction == "undo" &&
                (!string.IsNullOrWhiteSpace(entity_name) || !string.IsNullOrWhiteSpace(record_id) || !string.IsNullOrWhiteSpace(solution_name)))
                return Task.FromResult(Error("File undo accepts payload.backup_path and reads the original target from the backup metadata."));

            string? recordsFilePath = null;
            if (p.HasKey("records_file_path"))
            {
                if (p.HasKey("records_json"))
                    return Task.FromResult(Error("Provide either payload.records_json or payload.records_file_path for bulk upsert."));

                recordsFilePath = p.GetJsonElement("records_file_path") is { ValueKind: JsonValueKind.String } filePath
                    ? filePath.GetString()?.Trim()
                    : null;
                if (recordsFilePath == null || !(recordsFilePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                                                recordsFilePath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)))
                    return Task.FromResult(Error("payload.records_file_path must be a local .json or .csv file path."));
            }

            return McpToolInvocation.InvokeAsync(connections, env, async conn =>
            {
                try
                {
                    return normalizedResource switch
                    {
                        "record" when normalizedAction is "share" or "unshare" => RecordSharing.Apply(
                            conn.OrgService, conn.Options, conn.Context, normalizedAction, entity_name, record_id,
                            p.GetNullableString("user_id"), p.GetNullableString("team_id"), p.GetStringArray("access_rights")),

                        "record" when normalizedAction == "set_state" => RecordStateTransition.Apply(
                            conn, entity_name, record_id, p),

                        "record" when normalizedAction == "remove_from_access_team" => await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
                            conn, entity_name, record_id, p, InteractiveConfirmation.FormHandler(server), cancellationToken).ConfigureAwait(false),

                        "record" when normalizedAction == "remove_from_queue" => await RecordMembershipRemoval.RemoveFromQueueAsync(
                            conn, entity_name, record_id, InteractiveConfirmation.FormHandler(server), cancellationToken).ConfigureAwait(false),

                        "record" => await new ManageRecordTool(conn.OrgService, conn.Options, conn.Context)
                        {
                            AskUser = InteractiveConfirmation.FormHandler(server),
                            EnvironmentLabel = conn.EnvFolderName
                        }.manage_record_async(
                            action ?? "",
                            entity_name ?? "",
                            record_id ?? "",
                            p.GetJsonString("fields_json"),
                            p.GetString("columns"),
                            p.GetString("related_entity_name"),
                            p.GetString("related_record_id"),
                            p.GetString("relationship_name"),
                            solution_name,
                            p.GetJsonElement("component_type"),
                            p.GetBool("bypass_custom_logic", false),
                            cancellationToken,
                            p.GetNullableString("partition_id")).ConfigureAwait(false),

                        "bulk" when normalizedAction == "delete" => await BulkRecordDelete.RunAsync(
                            conn, server, entity_name, p.GetJsonElement("record_ids"), p.GetJsonElement("importsequencenumber"),
                            p.GetJsonElement("preview"), cancellationToken,
                            p.GetInt("batch_size", BulkRecordDelete.DefaultBatchSize),
                            p.GetInt("max_parallelism", BulkRecordDelete.MaxParallelism),
                            p.GetJsonElement("bypass_custom_logic"),
                            p.GetJsonElement("partition_id")).ConfigureAwait(false),

                        "bulk" when normalizedAction is "delete_job" or "async_delete" => await BulkDeleteJob.SubmitAsync(
                            conn, server, p.GetString("entity_name", entity_name ?? ""), p.GetString("fetchxml"),
                            p.GetString("job_name"), p.GetBool("preview", true), p.GetBool("send_email", false), cancellationToken,
                            p.GetBool("bypass_recycle_bin", false)).ConfigureAwait(false),

                        "bulk" when normalizedAction == "delete_job_status" => BulkDeleteJob.GetStatus(conn.OrgService,
                            p.GetString("job_id", p.GetString("record_id", record_id ?? ""))),

                        "bulk" => await new UpsertRecordsTool(conn.Client, conn.Options, conn.Context).upsert_records(
                            entity_name ?? "",
                            recordsFilePath ?? p.GetJsonString("records_json"),
                            p.GetInt("max_parallelism", 0),
                            p.GetBool("bypass_custom_logic", false),
                            p.GetJsonString("key_fields"),
                            cancellationToken).ConfigureAwait(false),

                        "file" when normalizedAction == "undo" => await new ManageRecordFileTool(conn.OrgService, conn.Options, conn.Context)
                        {
                            EnvironmentHost = conn.EnvironmentHost
                        }.UndoAsync(server, p.GetString("backup_path"), cancellationToken).ConfigureAwait(false),

                        "file" => await new ManageRecordFileTool(conn.OrgService, conn.Options, conn.Context)
                        {
                            _envFolder = conn.EnvFolderName,
                            EnvironmentHost = conn.EnvironmentHost,
                            BackupOnDelete = true,
                            AskUser = InteractiveConfirmation.FormHandler(server)
                        }.manage_record_file(
                            server,
                            action ?? "",
                            entity_name ?? "",
                            p.GetString("column_name"),
                            record_id ?? "",
                            p.GetString("file_path"),
                            p.GetString("content_base64"),
                            p.GetString("file_name"),
                            p.GetBool("full_size", false),
                            cancellationToken).ConfigureAwait(false),

                        "deleted" => await new ManageDeletedRecordsTool(conn.OrgService, conn.Options, conn.Context, conn.WebApi)
                        {
                            AskUser = InteractiveConfirmation.FormHandler(server),
                            EnvironmentLabel = conn.EnvFolderName
                        }.manage_deleted_records_async(
                            string.IsNullOrWhiteSpace(action) ? "list" : action,
                            entity_name ?? "",
                            record_id ?? "",
                            p.GetStringArray("record_ids"),
                            p.GetString("name_filter"),
                            p.GetInt("max_records", 100),
                            p.GetString("turn"),
                            p.GetInt("retention_days", 30),
                            p.GetString("name_prefix", "[RESTORE] "),
                            cancellationToken).ConfigureAwait(false),

                        _ => await new GenerateDemoDataTool(conn.OrgService, conn.Options) { _envFolder = conn.EnvFolderName }.generate_demo_data(
                            server,
                            entity_name ?? "",
                            p.GetString("from_date"),
                            p.GetString("to_date"),
                            p.GetInt("count", 10),
                            p.GetString("fields"),
                            p.GetInt("seed", 0),
                            p.GetJsonString("field_overrides")).ConfigureAwait(false)
                    };
                }
                catch (ArgumentException ex)
                {
                    return Error(ex.Message, "Check payload types and retry. See the tool description for optional docs://data_operations_guide sections.");
                }
            }, cancellationToken);
        }
    }
}
