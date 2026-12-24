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

        private static readonly string[] RecordShareKeys = ["user_id", "team_id", "access_rights", "replace"];
        private static readonly string[] RecordSetShareKeys = ["user_id", "team_id", "access_rights"];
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
            "Dataverse records, associations, sharing, bulk operations, files/images, Recycle Bin and demo data. Queries: query_data.\n" +
            "- 'record': create | read | read_by_key | update | delete (supports payload.partition_id on create/read/delete and ttlinseconds on create for Elastic Tables; blocks partitionid update) | set_state | assign | merge | qualify_lead | win_opportunity | close_incident | send_email | calculate_rollup | add_to_queue | pick_from_queue (pick) | release_to_queue (release) | route_to_queue (route) | add_to_access_team | associate | disassociate | add_to_solution | remove_from_solution | list_solutions | add_solution_component | share | set_share | unshare | remove_from_access_team | remove_from_queue\n" +
            "- 'connection': list (default) | detail | create | update | delete (Dataverse connection records; distinct from connection_ref)\n" +
            "- 'import': list_maps | detail_map | create_map | update_map | delete_map | replace_mappings | validate | submit | status | list_dataflows | detail_dataflow (blocks private dataflow mutations)\n" +
            "- 'bulk': upsert (default, GUID/alternate key, max 5000) | update_only | set_state | assign | associate | disassociate | delete (max 100 GUIDs, row-version checked or elastic DeleteMultiple) | delete_job/async_delete | delete_job_status | count | schedule_delete | list_schedules | cancel_schedule | transaction (bounded atomic, excludes Elastic/Virtual/protected).\n" +
            "- 'file': info | upload | download | delete | undo. Delete backs up file/full image locally. Restore same record and host.\n" +
            "- 'deleted': list (default), detail, undo, status, turn, set_retention (ON), empty (org-wide, SysAdmin + 2FA)\n" +
            "- 'duplicates': retrieve (single record RetrieveDuplicates) | bulk_detect (BulkDetectDuplicates job) | results (paged duplicaterecord pairs; never merges/deletes source records)\n" +
            "- 'demo': generate (default)\n" +
            "Optional read_instruction (name | sections):\n" +
            "- docs://data_operations_guide | sections: record_share; record_extended; field_formats; bulk_upsert; bulk_batch; bulk_delete; bulk_delete_job; bulk_schedule_transaction; duplicates; file delete and undo=file_backup")]
        public Task<CallToolResult> InvokeAsync(
            McpServer? server = null,
            string? resource = null,
            string? action = null,
            [Description("Display/logical name. delete_job/async_delete: exact logical name. Omit for remove_from_queue or add_solution_component.")] string? entity_name = null,
            [Description("Record/file/deleted GUID. remove_from_queue: queueitem. add_solution_component: component. delete_job_status: job. File undo: from backup.")] string? record_id = null,
            [Description("record: unmanaged display/unique name")] string? solution_name = null,
            [Description("Share: user_id or team_id. File undo: backup_path.")] JsonObject? payload = null,
            [Description(McpToolInvocation.EnvDescription)] string? env = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(resource))
                return Task.FromResult(Error("resource is required.", "Valid values: 'record', 'connection', 'import', 'bulk', 'file', 'deleted', 'duplicates', 'demo'."));

            var normalizedResource = resource.Trim().ToLowerInvariant();
            if (normalizedResource is not ("record" or "connection" or "import" or "bulk" or "file" or "deleted" or "duplicates" or "demo"))
                return Task.FromResult(Error($"Invalid resource '{resource.Trim()}'.", "Valid values: 'record', 'connection', 'import', 'bulk', 'file', 'deleted', 'duplicates', 'demo'."));

            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            var p = McpPayload.From(payload);
            var allowedKeys = normalizedResource switch
            {
                "record" when normalizedAction == "share" => RecordShareKeys,
                "record" when normalizedAction == "set_share" => RecordSetShareKeys,
                "record" when normalizedAction == "unshare" => RecordUnshareKeys,
                "record" when normalizedAction == "set_state" => RecordSetStateKeys,
                "record" when normalizedAction == "remove_from_access_team" => RecordRemoveFromAccessTeamKeys,
                "record" when normalizedAction == "remove_from_queue" => Array.Empty<string>(),
                "record" when normalizedAction == "read_by_key" => RecordExtendedOperations.ReadByKeyPayloadKeys,
                "record" when normalizedAction == "assign" => RecordExtendedOperations.AssignPayloadKeys,
                "record" when normalizedAction == "merge" => RecordExtendedOperations.MergePayloadKeys,
                "record" when normalizedAction == "qualify_lead" => RecordExtendedOperations.QualifyLeadPayloadKeys,
                "record" when normalizedAction == "win_opportunity" => RecordExtendedOperations.WinOpportunityPayloadKeys,
                "record" when normalizedAction == "close_incident" => RecordExtendedOperations.CloseIncidentPayloadKeys,
                "record" when normalizedAction == "send_email" => RecordExtendedOperations.SendEmailPayloadKeys,
                "record" when normalizedAction == "calculate_rollup" => RollupCalculateOperations.PayloadKeys,
                "record" when normalizedAction == "add_to_queue" => RecordQueueAndAccessTeamOperations.AddToQueuePayloadKeys,
                "record" when normalizedAction is "pick_from_queue" or "pick" => RecordQueueAndAccessTeamOperations.PickFromQueuePayloadKeys,
                "record" when normalizedAction is "release_to_queue" or "release" => RecordQueueAndAccessTeamOperations.ReleaseToQueuePayloadKeys,
                "record" when normalizedAction is "route_to_queue" or "route" => RecordQueueAndAccessTeamOperations.RouteToQueuePayloadKeys,
                "record" when normalizedAction == "add_to_access_team" => RecordQueueAndAccessTeamOperations.AddToAccessTeamPayloadKeys,
                "record" => RecordKeys,
                "connection" => ConnectionOperations.AllowedPayloadKeys,
                "import" => ImportOperations.PayloadKeys,
                "bulk" when normalizedAction == "delete" => BulkDeleteKeys,
                "bulk" when normalizedAction is "delete_job" or "async_delete" => BulkDeleteJobKeys,
                "bulk" when normalizedAction == "delete_job_status" => BulkDeleteJobStatusKeys,
                "bulk" when normalizedAction == "update_only" => BulkBatchOperations.UpdateOnlyKeys,
                "bulk" when normalizedAction == "set_state" => BulkBatchOperations.SetStateKeys,
                "bulk" when normalizedAction == "assign" => BulkBatchOperations.AssignKeys,
                "bulk" when normalizedAction is "associate" or "disassociate" => BulkBatchOperations.AssociationKeys,
                "bulk" when normalizedAction == "count" => BulkScheduleAndTransactionOperations.CountKeys,
                "bulk" when normalizedAction == "schedule_delete" => BulkScheduleAndTransactionOperations.ScheduleDeleteKeys,
                "bulk" when normalizedAction == "list_schedules" => BulkScheduleAndTransactionOperations.ListSchedulesKeys,
                "bulk" when normalizedAction == "cancel_schedule" => BulkScheduleAndTransactionOperations.CancelScheduleKeys,
                "bulk" when normalizedAction == "transaction" => BulkScheduleAndTransactionOperations.TransactionKeys,
                "bulk" => BulkKeys,
                "file" when normalizedAction == "undo" => ["backup_path"],
                "file" => FileKeys,
                "deleted" => DeletedKeys,
                "duplicates" => DuplicateDetectionOperations.PayloadKeys,
                _ => DemoKeys
            };
            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_data({normalizedResource})", "docs://data_operations_guide",
                ["resource", "action", "entity_name", "record_id", "solution_name", "env"]);
            if (keyError != null)
                return Task.FromResult(keyError);

            if (normalizedResource == "record" && normalizedAction is ("share" or "set_share" or "unshare" or "set_state" or "remove_from_access_team" or "remove_from_queue" or "read_by_key" or "assign" or "merge" or "qualify_lead" or "win_opportunity" or "close_incident" or "send_email" or "calculate_rollup" or "add_to_queue" or "pick_from_queue" or "pick" or "release_to_queue" or "release" or "route_to_queue" or "route" or "add_to_access_team") && !string.IsNullOrWhiteSpace(solution_name))
                return Task.FromResult(Error($"solution_name is not supported for record {normalizedAction}."));
            if (normalizedResource == "bulk" && normalizedAction is not ("" or "upsert" or "delete" or "delete_job" or "async_delete" or "delete_job_status" or "update_only" or "set_state" or "assign" or "associate" or "disassociate" or "count" or "schedule_delete" or "list_schedules" or "cancel_schedule" or "transaction"))
                return Task.FromResult(Error($"Invalid action '{action?.Trim()}' for resource 'bulk'.", "Valid actions: 'upsert' (default), 'update_only', 'set_state', 'assign', 'associate', 'disassociate', 'delete', 'delete_job' (alias 'async_delete'), 'delete_job_status', 'count', 'schedule_delete', 'list_schedules', 'cancel_schedule', or 'transaction'."));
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
                        "record" when normalizedAction is "share" or "set_share" or "unshare" => RecordSharing.Apply(
                            conn.OrgService, conn.Options, conn.Context, normalizedAction, entity_name, record_id,
                            p.GetNullableString("user_id"), p.GetNullableString("team_id"), p.GetStringArray("access_rights"),
                            p.GetBool("replace", false)),

                        "record" when normalizedAction == "set_state" => RecordStateTransition.Apply(
                            conn, entity_name, record_id, p),

                        "record" when normalizedAction == "remove_from_access_team" => await RecordMembershipRemoval.RemoveFromAccessTeamAsync(
                            conn, entity_name, record_id, p, InteractiveConfirmation.FormHandler(server), cancellationToken).ConfigureAwait(false),

                        "record" when normalizedAction == "remove_from_queue" => await RecordMembershipRemoval.RemoveFromQueueAsync(
                            conn, entity_name, record_id, InteractiveConfirmation.FormHandler(server), cancellationToken).ConfigureAwait(false),

                        "record" when normalizedAction == "calculate_rollup" => await RollupCalculateOperations.ExecuteAsync(
                            conn, entity_name, record_id, p, cancellationToken).ConfigureAwait(false),

                        "record" when normalizedAction is "add_to_queue" or "pick_from_queue" or "pick" or "release_to_queue" or "release" or "route_to_queue" or "route" or "add_to_access_team" =>
                            await RecordQueueAndAccessTeamOperations.ExecuteAsync(
                                conn, normalizedAction, entity_name, record_id, p, cancellationToken).ConfigureAwait(false),

                        "connection" => await ConnectionOperations.RunAsync(
                            conn, normalizedAction, entity_name, record_id, p,
                            InteractiveConfirmation.FormHandler(server), cancellationToken).ConfigureAwait(false),

                        "import" => await ImportOperations.RunAsync(
                            conn, server, normalizedAction, entity_name, record_id, p, cancellationToken).ConfigureAwait(false),

                        "record" when normalizedAction is "read_by_key" or "assign" or "merge" or "qualify_lead" or "win_opportunity" or "close_incident" or "send_email" =>
                            await RecordExtendedOperations.ExecuteAsync(
                                conn, normalizedAction, entity_name, record_id, p,
                                InteractiveConfirmation.FormHandler(server), cancellationToken).ConfigureAwait(false),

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

                        "bulk" when normalizedAction == "update_only" => await BulkBatchOperations.UpdateOnlyAsync(
                            conn, server, entity_name, p, cancellationToken).ConfigureAwait(false),

                        "bulk" when normalizedAction == "set_state" => await BulkBatchOperations.SetStateAsync(
                            conn, server, entity_name, p, cancellationToken).ConfigureAwait(false),

                        "bulk" when normalizedAction == "assign" => await BulkBatchOperations.AssignAsync(
                            conn, server, entity_name, p, cancellationToken).ConfigureAwait(false),

                        "bulk" when normalizedAction == "associate" => await BulkBatchOperations.AssociateAsync(
                            conn, server, entity_name, p, cancellationToken).ConfigureAwait(false),

                        "bulk" when normalizedAction == "disassociate" => await BulkBatchOperations.DisassociateAsync(
                            conn, server, entity_name, p, cancellationToken).ConfigureAwait(false),

                        "bulk" when normalizedAction == "count" => BulkScheduleAndTransactionOperations.Count(
                            conn, entity_name, p),

                        "bulk" when normalizedAction == "schedule_delete" => await BulkScheduleAndTransactionOperations.ScheduleDeleteAsync(
                            conn, server, entity_name, p, cancellationToken).ConfigureAwait(false),

                        "bulk" when normalizedAction == "list_schedules" => BulkScheduleAndTransactionOperations.ListSchedules(
                            conn, entity_name, p),

                        "bulk" when normalizedAction == "cancel_schedule" => await BulkScheduleAndTransactionOperations.CancelScheduleAsync(
                            conn, server, record_id, p, cancellationToken).ConfigureAwait(false),

                        "bulk" when normalizedAction == "transaction" => await BulkScheduleAndTransactionOperations.TransactionAsync(
                            conn, server, p, cancellationToken).ConfigureAwait(false),

                        "bulk" => await new UpsertRecordsTool(conn.Client, conn.Options, conn.Context)
                        {
                            EnvironmentLabel = conn.EnvFolderName
                        }.upsert_records(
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

                        "duplicates" => await DuplicateDetectionOperations.RunAsync(
                            conn,
                            action ?? "",
                            entity_name,
                            record_id,
                            p,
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
