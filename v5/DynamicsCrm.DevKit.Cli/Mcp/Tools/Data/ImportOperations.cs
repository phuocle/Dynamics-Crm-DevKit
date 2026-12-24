#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    /// <summary>
    /// Batch 10 — DEVKIT-IMPORT-001 (<c>manage_data(resource='import')</c>):
    /// <list type="bullet">
    ///   <item><b>L579.1</b>: <c>importmap</c> CRUD (<c>list_maps</c>, <c>detail_map</c>, <c>create_map</c>, <c>update_map</c>, <c>delete_map</c>, <c>replace_mappings</c>), pre-submit <c>validate</c> (0 writes), <c>submit</c> (<c>import</c> + <c>importfile</c> + <c>ParseImportRequest</c> -&gt; <c>TransformImportRequest</c> -&gt; <c>ImportRecordsImportRequest</c>), and read-only <c>status</c> (0 writes, never re-submits). Enforces DEVKITV4 limit: <c>columnmapping</c> supports Create/Retrieve/Delete ONLY (never Update/PATCH).</item>
    ///   <item><b>L579.2</b>: Dataflow separation (<c>list_dataflows</c>, <c>detail_dataflow</c> via <c>msdyn_dataflow</c>) with explicit <c>status="unsupported"</c> write-block on <c>create_dataflow</c>, <c>update_dataflow</c>, and <c>refresh_dataflow</c> (<c>CreateDataflow</c>/<c>RefreshDataflow</c> have <c>isprivate=true</c>).</item>
    /// </list>
    /// </summary>
    internal static class ImportOperations
    {
        internal const int DefaultMaxFileSizeBytes = 8 * 1024 * 1024; // 8 MB safe default
        internal const int AbsoluteMaxFileSizeBytes = 32 * 1024 * 1024; // 32 MB Dataverse importfile limit
        private const int DefaultMaxRecords = 50;
        private const int MaxAllowedRecords = 500;
        private const int DefaultMaxWaitSeconds = 120;
        private const int MaxAllowedWaitSeconds = 600;
        private const int PollIntervalSeconds = 2;

        // AsyncOperation states / statuses
        private const int AsyncStateCompleted = 3;
        private const int AsyncStatusSucceeded = 30;
        private const int AsyncStatusFailed = 31;
        private const int AsyncStatusCanceled = 32;

        // AsyncOperation operationtype codes for Data Import
        private const int OperationTypeParse = 12;
        private const int OperationTypeTransform = 13;
        private const int OperationTypeImport = 14;

        // Dataverse permission denied error codes
        private const int PrivilegeDeniedErrorCode = unchecked((int)0x80040220);
        private const int MissingPrivilegeErrorCode = unchecked((int)0x80048306);
        private const int AccessCheckFailedErrorCode = unchecked((int)0x8004021F);

        internal static readonly string[] PayloadKeys =
        [
            "import_map_id",
            "import_id",
            "import_file_id",
            "dataflow_id",
            "name",
            "description",
            "source",
            "entities_per_file",
            "import_map_type",
            "mappings",
            "target_entity_name",
            "csv_content",
            "file_path",
            "file_name",
            "delimiter",
            "field_delimiter_code",
            "data_delimiter_code",
            "is_first_row_header",
            "enable_duplicate_detection",
            "mode_code",
            "import_name",
            "max_file_size_bytes",
            "wait_for_completion",
            "max_wait_seconds",
            "name_filter",
            "max_records",
            "page",
            "cursor",
            "dry_run"
        ];

        private static readonly HashSet<string> AutoPopulatedRequiredAttributes = new(StringComparer.OrdinalIgnoreCase)
        {
            "ownerid", "statecode", "statuscode", "transactioncurrencyid", "createdon", "modifiedon",
            "createdby", "modifiedby", "owningbusinessunit", "owninguser", "owningteam"
        };

        private static readonly Regex EmailRegex = new(
            @"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}",
            RegexOptions.Compiled);

        private static readonly Regex SsnRegex = new(
            @"\b\d{3}-\d{2}-\d{4}\b",
            RegexOptions.Compiled);

        private static readonly Regex PhoneRegex = new(
            @"(?<!\d)(?:\+?\d{1,3}[\s.\-]?)?(?:\(?\d{3}\)?[\s.\-]?\d{3}[\s.\-]?\d{4})(?!\d)",
            RegexOptions.Compiled);

        private static readonly Regex TokenSecretRegex = new(
            @"(?i)(?:\b(?:Bearer\s+[A-Za-z0-9\-._~+/]+=*|eyJ[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+)|(?:password|pwd|secret|api_?key|access_?token|refresh_?token|token)\s*[=:]\s*[^\s;,'""&<>]+)",
            RegexOptions.Compiled);

        internal static Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            McpServer? server,
            string? action,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken = default) =>
            RunAsync(connection, action, entityName, recordId, payload, InteractiveConfirmation.FormHandler(server), cancellationToken);

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string? action,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken = default)
        {
            var normalized = (action ?? "").Trim().ToLowerInvariant();
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return normalized switch
                {
                    "list_maps" => ListMaps(connection.OrgService, payload, cancellationToken),
                    "detail_map" => DetailMap(connection.OrgService, recordId, payload, cancellationToken),
                    "create_map" => await CreateMapAsync(connection, entityName, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "update_map" => await UpdateMapAsync(connection, recordId, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "delete_map" => await DeleteMapAsync(connection, recordId, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "replace_mappings" => await ReplaceMappingsAsync(connection, entityName, recordId, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "validate" => ValidateCsv(connection.OrgService, entityName, recordId, payload, cancellationToken),
                    "submit" => await SubmitImportAsync(connection, entityName, recordId, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "status" => GetImportStatus(connection.OrgService, recordId, payload, cancellationToken),
                    "list_dataflows" => ListDataflows(connection.OrgService, payload, cancellationToken),
                    "detail_dataflow" => DetailDataflow(connection.OrgService, recordId, payload, cancellationToken),
                    "create_dataflow" or "update_dataflow" or "refresh_dataflow" => BlockUnsupportedDataflowWrite(normalized),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action?.Trim()}' for resource 'import'.",
                        "Valid actions: 'list_maps', 'detail_map', 'create_map', 'update_map', 'delete_map', 'replace_mappings', 'validate', 'submit', 'status', 'list_dataflows', 'detail_dataflow'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check payload arguments and retry.");
            }
            catch (Exception ex) when (IsPermissionDenied(ex))
            {
                return BuildPermissionDeniedError(normalized, ex);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ═════════════════════════════════════════════════════════════════════
        // L579.1 — importmap & columnmapping CRUD
        // ═════════════════════════════════════════════════════════════════════

        private static CallToolResult ListMaps(
            IOrganizationService orgService,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var page = payload.GetInt("page", 1);
            if (page < 1)
                return McpToolResults.Error("payload.page must be >= 1.");

            var maxRecords = Math.Clamp(payload.GetInt("max_records", DefaultMaxRecords), 1, MaxAllowedRecords);
            var cursor = payload.GetNullableString("cursor");
            var nameFilter = payload.GetNullableString("name_filter")?.Trim();
            var sourceFilter = payload.GetNullableString("source")?.Trim();

            var query = new QueryExpression("importmap")
            {
                ColumnSet = new ColumnSet(
                    "importmapid", "name", "description", "source",
                    "importmaptype", "entitiesperfile", "statecode", "statuscode",
                    "iswizardcreated", "modifiedon", "createdon"),
                PageInfo = new PagingInfo
                {
                    PageNumber = page,
                    Count = maxRecords,
                    PagingCookie = string.IsNullOrWhiteSpace(cursor) ? null : cursor,
                    ReturnTotalRecordCount = true
                }
            };
            query.AddOrder("modifiedon", OrderType.Descending);

            if (!string.IsNullOrWhiteSpace(nameFilter))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{nameFilter}%");
            if (!string.IsNullOrWhiteSpace(sourceFilter))
                query.Criteria.AddCondition("source", ConditionOperator.Equal, sourceFilter);

            cancellationToken.ThrowIfCancellationRequested();
            var results = orgService.RetrieveMultiple(query);

            var maps = results.Entities.Select(FormatImportMapSummary).ToArray();
            return McpToolResults.Success(
                $"Found {maps.Length} import map(s) (page {page}, hasMore={results.MoreRecords}).",
                new
                {
                    action = "list_maps",
                    page,
                    maxRecords,
                    count = maps.Length,
                    totalRecordCount = results.TotalRecordCount >= 0 ? (int?)results.TotalRecordCount : null,
                    hasMore = results.MoreRecords,
                    nextCursor = results.MoreRecords ? results.PagingCookie : null,
                    columnMappingUpdateSupported = false,
                    writesPerformed = 0,
                    maps
                });
        }

        private static CallToolResult DetailMap(
            IOrganizationService orgService,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolveGuid(payload.GetNullableString("import_map_id"), recordId, out var mapId, out var idError))
                return McpToolResults.Error(idError!, "Pass payload.import_map_id or record_id.");

            Entity mapEntity;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                mapEntity = orgService.Retrieve("importmap", mapId, new ColumnSet(
                    "importmapid", "name", "description", "source",
                    "importmaptype", "entitiesperfile", "statecode", "statuscode",
                    "iswizardcreated", "modifiedon", "createdon"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return McpToolResults.Error($"Import map '{mapId:D}' was not found.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var columnMappings = QueryColumnMappings(orgService, mapId);

            return McpToolResults.Success(
                $"Retrieved import map '{mapEntity.GetAttributeValue<string>("name") ?? mapId.ToString("D")}' with {columnMappings.Count} column mapping(s).",
                new
                {
                    action = "detail_map",
                    map = FormatImportMapSummary(mapEntity),
                    columnMappingCount = columnMappings.Count,
                    columnMappingUpdateSupported = false,
                    columnMappingWritableOperations = new[] { "Create", "Delete" },
                    writesPerformed = 0,
                    columnMappings = columnMappings.Select(FormatColumnMapping).ToArray()
                });
        }

        private static async Task<CallToolResult> CreateMapAsync(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var name = payload.GetNullableString("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("payload.name is required for action 'create_map'.");

            var description = payload.GetNullableString("description")?.Trim();
            var source = payload.GetNullableString("source")?.Trim();
            if (string.IsNullOrWhiteSpace(source)) source = "Standard";

            var entitiesPerFile = payload.GetInt("entities_per_file", 1);
            if (entitiesPerFile is not (1 or 2))
                return McpToolResults.Error("payload.entities_per_file must be 1 (SingleEntityPerFile) or 2 (MultipleEntitiesPerFile).");

            var importMapType = payload.GetInt("import_map_type", 1);
            var defaultTargetEntity = ResolveOptionalTargetEntityName(payload, entityName);

            List<ColumnMappingSpec> mappings = [];
            if (payload.HasKey("mappings"))
            {
                if (!TryParseColumnMappings(payload, defaultTargetEntity, out mappings, out var mapError))
                    return McpToolResults.Error(mapError!);
            }

            var isDryRun = IsDryRun(connection, payload);
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"DRY-RUN preview: would create import map '{name}' with {mappings.Count} column mapping(s).",
                    new
                    {
                        action = "create_map",
                        status = "not_executed",
                        dryRun = true,
                        executed = false,
                        writesPerformed = 0,
                        plannedMap = new
                        {
                            name,
                            description,
                            source,
                            entitiesPerFile,
                            importMapType
                        },
                        plannedColumnMappings = mappings.Select(m => new
                        {
                            sourceEntityName = m.SourceEntityName,
                            sourceAttributeName = m.SourceAttributeName,
                            targetEntityName = m.TargetEntityName,
                            targetAttributeName = m.TargetAttributeName,
                            processCode = m.ProcessCode
                        }).ToArray()
                    });
            }

            var confirmMessage =
                $"Create import map '{name}' in {connection.EnvFolderName} with {mappings.Count} column mapping(s)?";
            var confirmation = await InteractiveConfirmation.RequestAsync(
                askUser,
                confirmMessage,
                "confirmImportMapCreate",
                "Yes, create import map",
                cancellationToken,
                connection.Context.BypassElicitation,
                actionDescription: $"Create import map '{name}'").ConfigureAwait(false);

            if (confirmation.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirmation,
                    $"Create import map '{name}'",
                    new { action = "create_map", name, columnMappingCount = mappings.Count, writesPerformed = 0 });
            }

            var orgService = connection.OrgService;
            var mapEntity = new Entity("importmap")
            {
                ["name"] = name,
                ["source"] = source,
                ["entitiesperfile"] = new OptionSetValue(entitiesPerFile),
                ["importmaptype"] = new OptionSetValue(importMapType)
            };
            if (!string.IsNullOrWhiteSpace(description))
                mapEntity["description"] = description;

            var createdMapId = DataverseMutationExecutor.Create(connection.Context, orgService, mapEntity);
            var createdMappingIds = new List<string>(mappings.Count);

            foreach (var spec in mappings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cmId = DataverseMutationExecutor.Create(
                    connection.Context, orgService, BuildColumnMappingEntity(createdMapId, spec));
                createdMappingIds.Add(cmId.ToString("D"));
            }

            return McpToolResults.Success(
                $"Created import map '{name}' ({createdMapId:D}) with {createdMappingIds.Count} column mapping(s).",
                new
                {
                    action = "create_map",
                    importMapId = createdMapId.ToString("D"),
                    name,
                    description,
                    source,
                    entitiesPerFile,
                    columnMappingIds = createdMappingIds.ToArray(),
                    writesPerformed = 1 + createdMappingIds.Count
                });
        }

        private static async Task<CallToolResult> UpdateMapAsync(
            ConnectionBundle connection,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            // CRITICAL DEVKITV4 LIMIT: columnmapping has NO Update/PATCH message.
            if (payload.HasKey("mappings"))
            {
                return McpToolResults.Error(
                    "Cannot update column mappings via 'update_map': Dataverse 'columnmapping' does not support Update/PATCH (Create, Retrieve, and Delete only).",
                    "Use action='replace_mappings' to replace column mappings via controlled Delete + Create.");
            }

            if (!TryResolveGuid(payload.GetNullableString("import_map_id"), recordId, out var mapId, out var idError))
                return McpToolResults.Error(idError!, "Pass payload.import_map_id or record_id.");

            var updates = new Entity("importmap", mapId);
            var changedFields = new List<string>();

            if (payload.HasKey("name"))
            {
                var name = payload.GetNullableString("name")?.Trim();
                if (string.IsNullOrWhiteSpace(name))
                    return McpToolResults.Error("payload.name cannot be empty.");
                updates["name"] = name;
                changedFields.Add("name");
            }

            if (payload.HasKey("description"))
            {
                updates["description"] = payload.GetNullableString("description") ?? "";
                changedFields.Add("description");
            }

            if (payload.HasKey("source"))
            {
                var source = payload.GetNullableString("source")?.Trim();
                if (string.IsNullOrWhiteSpace(source))
                    return McpToolResults.Error("payload.source cannot be empty.");
                updates["source"] = source;
                changedFields.Add("source");
            }

            if (payload.HasKey("entities_per_file"))
            {
                var epf = payload.GetInt("entities_per_file", 1);
                if (epf is not (1 or 2))
                    return McpToolResults.Error("payload.entities_per_file must be 1 or 2.");
                updates["entitiesperfile"] = new OptionSetValue(epf);
                changedFields.Add("entitiesperfile");
            }

            if (changedFields.Count == 0)
                return McpToolResults.Error(
                    "At least one updatable field (name, description, source, entities_per_file) is required for 'update_map'.",
                    "To change column mappings, use action='replace_mappings'.");

            var orgService = connection.OrgService;
            Entity existing;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                existing = orgService.Retrieve("importmap", mapId, new ColumnSet("importmapid", "name"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return McpToolResults.Error($"Import map '{mapId:D}' was not found.");
            }

            var existingName = existing.GetAttributeValue<string>("name") ?? mapId.ToString("D");

            if (IsDryRun(connection, payload))
            {
                return McpToolResults.DryRun(
                    $"DRY-RUN preview: would update import map '{existingName}' ({mapId:D}) fields [{string.Join(", ", changedFields)}].",
                    new
                    {
                        action = "update_map",
                        status = "not_executed",
                        dryRun = true,
                        executed = false,
                        writesPerformed = 0,
                        importMapId = mapId.ToString("D"),
                        existingName,
                        changedFields = changedFields.ToArray()
                    });
            }

            var confirmation = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Update import map '{existingName}' ({mapId:D}) fields [{string.Join(", ", changedFields)}] in {connection.EnvFolderName}?",
                "confirmImportMapUpdate",
                "Yes, update import map",
                cancellationToken,
                connection.Context.BypassElicitation,
                actionDescription: $"Update import map '{existingName}'").ConfigureAwait(false);

            if (confirmation.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirmation,
                    $"Update import map '{existingName}'",
                    new { action = "update_map", importMapId = mapId.ToString("D"), writesPerformed = 0 });
            }

            DataverseMutationExecutor.Update(connection.Context, orgService, updates);

            return McpToolResults.Success(
                $"Updated import map '{existingName}' ({mapId:D}) fields [{string.Join(", ", changedFields)}].",
                new
                {
                    action = "update_map",
                    importMapId = mapId.ToString("D"),
                    changedFields = changedFields.ToArray(),
                    writesPerformed = 1
                });
        }

        private static async Task<CallToolResult> DeleteMapAsync(
            ConnectionBundle connection,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveGuid(payload.GetNullableString("import_map_id"), recordId, out var mapId, out var idError))
                return McpToolResults.Error(idError!, "Pass payload.import_map_id or record_id.");

            var orgService = connection.OrgService;
            Entity existing;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                existing = orgService.Retrieve("importmap", mapId, new ColumnSet("importmapid", "name"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return McpToolResults.Error($"Import map '{mapId:D}' was not found.");
            }

            var existingName = existing.GetAttributeValue<string>("name") ?? mapId.ToString("D");
            var existingMappings = QueryColumnMappings(orgService, mapId);

            if (IsDryRun(connection, payload))
            {
                return McpToolResults.DryRun(
                    $"DRY-RUN preview: would delete import map '{existingName}' ({mapId:D}) and its {existingMappings.Count} column mapping(s).",
                    new
                    {
                        action = "delete_map",
                        status = "not_executed",
                        dryRun = true,
                        executed = false,
                        writesPerformed = 0,
                        importMapId = mapId.ToString("D"),
                        existingName,
                        columnMappingCount = existingMappings.Count
                    });
            }

            var confirmation = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Delete import map '{existingName}' ({mapId:D}) and its {existingMappings.Count} column mapping(s) in {connection.EnvFolderName}?",
                "confirmImportMapDelete",
                "Yes, delete import map",
                cancellationToken,
                connection.Context.BypassElicitation,
                actionDescription: $"Delete import map '{existingName}'").ConfigureAwait(false);

            if (confirmation.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirmation,
                    $"Delete import map '{existingName}'",
                    new { action = "delete_map", importMapId = mapId.ToString("D"), writesPerformed = 0 });
            }

            DataverseMutationExecutor.Delete(connection.Context, orgService, "importmap", mapId);

            return McpToolResults.Success(
                $"Deleted import map '{existingName}' ({mapId:D}).",
                new
                {
                    action = "delete_map",
                    importMapId = mapId.ToString("D"),
                    deletedName = existingName,
                    writesPerformed = 1
                });
        }

        private static async Task<CallToolResult> ReplaceMappingsAsync(
            ConnectionBundle connection,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveGuid(payload.GetNullableString("import_map_id"), recordId, out var mapId, out var idError))
                return McpToolResults.Error(idError!, "Pass payload.import_map_id or record_id.");

            if (!payload.HasKey("mappings"))
                return McpToolResults.Error("payload.mappings is required for action 'replace_mappings'.");

            var defaultTargetEntity = ResolveOptionalTargetEntityName(payload, entityName);
            if (!TryParseColumnMappings(payload, defaultTargetEntity, out var newMappings, out var parseError))
                return McpToolResults.Error(parseError!);

            var orgService = connection.OrgService;
            Entity mapEntity;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                mapEntity = orgService.Retrieve("importmap", mapId, new ColumnSet("importmapid", "name"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return McpToolResults.Error($"Import map '{mapId:D}' was not found.");
            }

            var mapName = mapEntity.GetAttributeValue<string>("name") ?? mapId.ToString("D");
            var existingMappings = QueryColumnMappings(orgService, mapId);

            // Controlled replacement: Delete old columnmapping records, then Create new ones.
            // NEVER calls Update on columnmapping (DEVKITV4 limit: no Update/PATCH on columnmapping).
            if (IsDryRun(connection, payload))
            {
                return McpToolResults.DryRun(
                    $"DRY-RUN preview: would replace column mappings on '{mapName}' ({mapId:D}) via controlled Delete ({existingMappings.Count}) + Create ({newMappings.Count}); 0 Update calls on columnmapping.",
                    new
                    {
                        action = "replace_mappings",
                        status = "not_executed",
                        dryRun = true,
                        executed = false,
                        writesPerformed = 0,
                        updateCallsPlanned = 0,
                        columnMappingUpdateSupported = false,
                        importMapId = mapId.ToString("D"),
                        mapName,
                        toDelete = existingMappings.Select(FormatColumnMapping).ToArray(),
                        toCreate = newMappings.Select(m => new
                        {
                            sourceEntityName = m.SourceEntityName,
                            sourceAttributeName = m.SourceAttributeName,
                            targetEntityName = m.TargetEntityName,
                            targetAttributeName = m.TargetAttributeName,
                            processCode = m.ProcessCode
                        }).ToArray()
                    });
            }

            var confirmMessage =
                $"Replace column mappings on import map '{mapName}' ({mapId:D}) in {connection.EnvFolderName}?\n" +
                $"• Deletes {existingMappings.Count} existing columnmapping record(s).\n" +
                $"• Creates {newMappings.Count} new columnmapping record(s).\n" +
                $"• Never sends Update/PATCH on columnmapping (unsupported in Dataverse).";
            var confirmation = await InteractiveConfirmation.RequestAsync(
                askUser,
                confirmMessage,
                "confirmReplaceColumnMappings",
                "Yes, replace column mappings",
                cancellationToken,
                connection.Context.BypassElicitation,
                actionDescription: $"Replace column mappings on '{mapName}'").ConfigureAwait(false);

            if (confirmation.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirmation,
                    $"Replace column mappings on '{mapName}'",
                    new
                    {
                        action = "replace_mappings",
                        importMapId = mapId.ToString("D"),
                        existingCount = existingMappings.Count,
                        plannedCreateCount = newMappings.Count,
                        writesPerformed = 0
                    });
            }

            var deletedIds = new List<string>(existingMappings.Count);
            var createdIds = new List<string>(newMappings.Count);

            try
            {
                foreach (var old in existingMappings)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DataverseMutationExecutor.Delete(connection.Context, orgService, "columnmapping", old.Id);
                    deletedIds.Add(old.Id.ToString("D"));
                }

                foreach (var spec in newMappings)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var newId = DataverseMutationExecutor.Create(
                        connection.Context, orgService, BuildColumnMappingEntity(mapId, spec));
                    createdIds.Add(newId.ToString("D"));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Partial(
                    $"Column mapping replacement interrupted on '{mapName}': deleted {deletedIds.Count}/{existingMappings.Count}, created {createdIds.Count}/{newMappings.Count}. Error: {ex.Message}",
                    new
                    {
                        action = "replace_mappings",
                        status = "partial",
                        importMapId = mapId.ToString("D"),
                        deletedCount = deletedIds.Count,
                        createdCount = createdIds.Count,
                        deletedIds = deletedIds.ToArray(),
                        createdIds = createdIds.ToArray(),
                        error = ex.Message
                    });
            }

            return McpToolResults.Success(
                $"Replaced column mappings on '{mapName}' ({mapId:D}): deleted {deletedIds.Count}, created {createdIds.Count} (0 Update calls on columnmapping).",
                new
                {
                    action = "replace_mappings",
                    importMapId = mapId.ToString("D"),
                    mapName,
                    deletedCount = deletedIds.Count,
                    createdCount = createdIds.Count,
                    deletedIds = deletedIds.ToArray(),
                    createdIds = createdIds.ToArray(),
                    updateCallsPerformed = 0,
                    writesPerformed = deletedIds.Count + createdIds.Count
                });
        }

        // ═════════════════════════════════════════════════════════════════════
        // L579.1 — validate (strictly read-only, 0 writes)
        // ═════════════════════════════════════════════════════════════════════

        private static CallToolResult ValidateCsv(
            IOrganizationService orgService,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var outcome = PerformValidation(orgService, entityName, recordId, payload, cancellationToken);
            if (outcome.FatalError != null)
                return outcome.FatalError;

            var summary = outcome.IsValid
                ? $"CSV validation passed for '{outcome.TargetEntity}': {outcome.DataRowCount} data row(s), {outcome.Headers.Length} column(s), 0 issue(s)."
                : $"CSV validation found {outcome.Issues.Count} issue(s) for '{outcome.TargetEntity}' across {outcome.DataRowCount} data row(s). Fix before submit.";

            return McpToolResults.Success(
                summary,
                new
                {
                    action = "validate",
                    valid = outcome.IsValid,
                    canSubmit = outcome.IsValid,
                    writesPerformed = 0,
                    targetEntity = outcome.TargetEntity,
                    fileName = outcome.FileName,
                    sizeBytes = outcome.SizeBytes,
                    maxFileSizeBytes = outcome.MaxFileSizeBytes,
                    importMapId = outcome.ImportMapId?.ToString("D"),
                    headerCount = outcome.Headers.Length,
                    dataRowCount = outcome.DataRowCount,
                    headers = outcome.Headers,
                    resolvedMappings = outcome.ResolvedMappings.Select(m => new
                    {
                        sourceColumn = m.SourceColumn,
                        targetAttribute = m.TargetAttribute,
                        targetType = m.TargetType,
                        required = m.IsRequired
                    }).ToArray(),
                    missingRequiredColumns = outcome.MissingRequiredColumns.ToArray(),
                    issueCount = outcome.Issues.Count,
                    issues = outcome.Issues.ToArray(),
                    warnings = outcome.Warnings.ToArray()
                });
        }

        // ═════════════════════════════════════════════════════════════════════
        // L579.1 — submit (create import + importfile + Parse -> Transform -> ImportRecords)
        // ═════════════════════════════════════════════════════════════════════

        private static async Task<CallToolResult> SubmitImportAsync(
            ConnectionBundle connection,
            string? entityName,
            string? recordId,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;

            // Always validate CSV, size, required columns, types, and mappings before any write.
            var validation = PerformValidation(orgService, entityName, recordId, payload, cancellationToken);
            if (validation.FatalError != null)
                return validation.FatalError;

            if (!validation.IsValid)
            {
                return McpToolResults.Error(
                    $"Pre-submit validation failed with {validation.Issues.Count} issue(s) for '{validation.TargetEntity}'. No import records were created.",
                    "Fix the validation issues reported in details.issues and retry.",
                    new
                    {
                        action = "submit",
                        executed = false,
                        writesPerformed = 0,
                        targetEntity = validation.TargetEntity,
                        missingRequiredColumns = validation.MissingRequiredColumns.ToArray(),
                        issueCount = validation.Issues.Count,
                        issues = validation.Issues.ToArray()
                    });
            }

            var enableDuplicateDetection = payload.GetBool("enable_duplicate_detection", true);
            var isFirstRowHeader = payload.GetBool("is_first_row_header", true);
            var modeCode = payload.GetInt("mode_code", 0);
            if (modeCode is not (0 or 1))
                return McpToolResults.Error("payload.mode_code must be 0 (Create) or 1 (Update).");

            var fieldDelimiterCode = payload.GetInt("field_delimiter_code", DelimiterToCode(validation.Delimiter));
            var dataDelimiterCode = payload.GetInt("data_delimiter_code", 1); // 1 = DoubleQuote
            var waitForCompletion = payload.GetBool("wait_for_completion", true);
            var maxWaitSeconds = Math.Clamp(payload.GetInt("max_wait_seconds", DefaultMaxWaitSeconds), 1, MaxAllowedWaitSeconds);
            var importName = payload.GetNullableString("import_name")?.Trim();
            if (string.IsNullOrWhiteSpace(importName))
                importName = $"MCP Import {validation.FileName} {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}";

            if (IsDryRun(connection, payload))
            {
                return McpToolResults.DryRun(
                    $"DRY-RUN preview: would submit '{validation.FileName}' ({validation.DataRowCount} data row(s)) into '{validation.TargetEntity}' via import -> importfile -> ParseImport -> TransformImport -> ImportRecordsImport.",
                    new
                    {
                        action = "submit",
                        status = "not_executed",
                        dryRun = true,
                        executed = false,
                        writesPerformed = 0,
                        importName,
                        targetEntity = validation.TargetEntity,
                        fileName = validation.FileName,
                        sizeBytes = validation.SizeBytes,
                        dataRowCount = validation.DataRowCount,
                        importMapId = validation.ImportMapId?.ToString("D"),
                        enableDuplicateDetection,
                        isFirstRowHeader,
                        modeCode,
                        plannedSteps = new[]
                        {
                            "create_import",
                            "create_importfile",
                            "ParseImportRequest",
                            "TransformImportRequest",
                            "ImportRecordsImportRequest"
                        }
                    });
            }

            var confirmMessage =
                $"Submit data import '{importName}' into '{validation.TargetEntity}' in {connection.EnvFolderName}?\n" +
                $"• File: {validation.FileName} ({validation.DataRowCount} data row(s), {validation.SizeBytes} bytes)\n" +
                $"• Pipeline: Create import + importfile -> ParseImport -> TransformImport -> ImportRecordsImport\n" +
                $"• Duplicate detection: {enableDuplicateDetection}";
            var confirmation = await InteractiveConfirmation.RequestAsync(
                askUser,
                confirmMessage,
                "confirmDataImportSubmit",
                "Yes, submit data import",
                cancellationToken,
                connection.Context.BypassElicitation,
                actionDescription: $"Submit data import '{importName}'").ConfigureAwait(false);

            if (confirmation.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirmation,
                    $"Submit data import '{importName}'",
                    new
                    {
                        action = "submit",
                        targetEntity = validation.TargetEntity,
                        fileName = validation.FileName,
                        dataRowCount = validation.DataRowCount,
                        writesPerformed = 0
                    });
            }

            // Step 1: Create import
            var importEntity = new Entity("import")
            {
                ["name"] = importName,
                ["modecode"] = new OptionSetValue(modeCode)
            };
            var importId = DataverseMutationExecutor.Create(connection.Context, orgService, importEntity);

            // Step 2: Create importfile
            var importFileEntity = new Entity("importfile")
            {
                ["name"] = validation.FileName,
                ["source"] = validation.FileName,
                ["content"] = validation.CsvContent,
                ["importid"] = new EntityReference("import", importId),
                ["targetentityname"] = validation.TargetEntity,
                ["sourceentityname"] = validation.SourceEntityName,
                ["enableduplicatedetection"] = enableDuplicateDetection,
                ["isfirstrowheader"] = isFirstRowHeader,
                ["fielddelimitercode"] = new OptionSetValue(fieldDelimiterCode),
                ["datadelimitercode"] = new OptionSetValue(dataDelimiterCode),
                ["processcode"] = new OptionSetValue(1), // Process
                ["usesystemmap"] = !validation.ImportMapId.HasValue
            };
            if (validation.ImportMapId.HasValue)
                importFileEntity["importmapid"] = new EntityReference("importmap", validation.ImportMapId.Value);

            var importFileId = DataverseMutationExecutor.Create(connection.Context, orgService, importFileEntity);

            var steps = new List<ImportStepOutcome>(3);

            // Step 3: ParseImportRequest
            var parseResponse = (ParseImportResponse)DataverseMutationExecutor.Execute(
                connection.Context, orgService, new ParseImportRequest { ImportId = importId });
            var parseOutcome = await TrackAsyncStepAsync(
                orgService, "parse", parseResponse.AsyncOperationId, waitForCompletion, maxWaitSeconds, cancellationToken).ConfigureAwait(false);
            steps.Add(parseOutcome);

            if (!parseOutcome.CanProceed)
            {
                steps.Add(ImportStepOutcome.Skipped("transform", "Skipped because parse step did not succeed."));
                steps.Add(ImportStepOutcome.Skipped("import_records", "Skipped because parse step did not succeed."));
                return BuildInterruptedSubmitResult(importId, importFileId, validation.TargetEntity, validation.FileName, steps, "parse");
            }

            // Step 4: TransformImportRequest
            var transformResponse = (TransformImportResponse)DataverseMutationExecutor.Execute(
                connection.Context, orgService, new TransformImportRequest { ImportId = importId });
            var transformOutcome = await TrackAsyncStepAsync(
                orgService, "transform", transformResponse.AsyncOperationId, waitForCompletion, maxWaitSeconds, cancellationToken).ConfigureAwait(false);
            steps.Add(transformOutcome);

            if (!transformOutcome.CanProceed)
            {
                steps.Add(ImportStepOutcome.Skipped("import_records", "Skipped because transform step did not succeed."));
                return BuildInterruptedSubmitResult(importId, importFileId, validation.TargetEntity, validation.FileName, steps, "transform");
            }

            // Step 5: ImportRecordsImportRequest
            var importRecordsResponse = (ImportRecordsImportResponse)DataverseMutationExecutor.Execute(
                connection.Context, orgService, new ImportRecordsImportRequest { ImportId = importId });
            var importRecordsOutcome = await TrackAsyncStepAsync(
                orgService, "import_records", importRecordsResponse.AsyncOperationId, waitForCompletion, maxWaitSeconds, cancellationToken).ConfigureAwait(false);
            steps.Add(importRecordsOutcome);

            if (!importRecordsOutcome.CanProceed)
            {
                return BuildInterruptedSubmitResult(importId, importFileId, validation.TargetEntity, validation.FileName, steps, "import_records");
            }

            // Read final importfile counts (read-only)
            var fileStats = TryReadImportFileStats(orgService, importFileId);
            var hint = fileStats is { FailureCount: > 0 }
                ? $"Inspect per-line failures via inspect_diagnostics(resource='import_log', options={{import_file_id:'{importFileId:D}'}}) without re-submitting."
                : null;

            return McpToolResults.Success(
                $"Submitted and processed data import '{importName}' (importId={importId:D}, importFileId={importFileId:D}).",
                new
                {
                    action = "submit",
                    status = waitForCompletion ? "completed" : "submitted",
                    importId = importId.ToString("D"),
                    importFileId = importFileId.ToString("D"),
                    targetEntity = validation.TargetEntity,
                    fileName = validation.FileName,
                    waitForCompletion,
                    steps = steps.Select(s => s.ToDto()).ToArray(),
                    counts = fileStats == null ? null : new
                    {
                        total = fileStats.TotalCount,
                        success = fileStats.SuccessCount,
                        failure = fileStats.FailureCount,
                        partialFailure = fileStats.PartialFailureCount,
                        statusCode = fileStats.StatusCode
                    }
                },
                hint);
        }

        // ═════════════════════════════════════════════════════════════════════
        // L579.1 — status (strictly read-only, 0 writes, NEVER re-submits)
        // ═════════════════════════════════════════════════════════════════════

        private static CallToolResult GetImportStatus(
            IOrganizationService orgService,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var rawImportId = payload.GetNullableString("import_id")?.Trim();
            var rawImportFileId = payload.GetNullableString("import_file_id")?.Trim();

            Guid? importId = null;
            Guid? importFileId = null;

            if (!string.IsNullOrWhiteSpace(rawImportId))
            {
                if (!Guid.TryParse(rawImportId, out var parsed) || parsed == Guid.Empty)
                    return McpToolResults.Error("payload.import_id must be a valid non-empty GUID.");
                importId = parsed;
            }

            if (!string.IsNullOrWhiteSpace(rawImportFileId))
            {
                if (!Guid.TryParse(rawImportFileId, out var parsed) || parsed == Guid.Empty)
                    return McpToolResults.Error("payload.import_file_id must be a valid non-empty GUID.");
                importFileId = parsed;
            }

            if (!importId.HasValue && !importFileId.HasValue)
            {
                if (string.IsNullOrWhiteSpace(recordId) || !Guid.TryParse(recordId.Trim(), out var parsedRec) || parsedRec == Guid.Empty)
                    return McpToolResults.Error(
                        "Provide payload.import_id, payload.import_file_id, or record_id for action 'status'.");
                importId = parsedRec;
            }

            var importFiles = new List<Entity>();
            Entity? importEntity = null;

            if (importFileId.HasValue)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var file = orgService.Retrieve("importfile", importFileId.Value, new ColumnSet(
                        "importfileid", "name", "source", "targetentityname", "importid", "importmapid",
                        "statecode", "statuscode", "totalcount", "successcount", "failurecount",
                        "partialfailurecount", "completedon", "createdon"));
                    importFiles.Add(file);
                    if (!importId.HasValue && file.GetAttributeValue<EntityReference>("importid") is { Id: var pid } && pid != Guid.Empty)
                        importId = pid;
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return McpToolResults.Error($"Import file '{importFileId.Value:D}' was not found.");
                }
            }

            if (importId.HasValue)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    importEntity = orgService.Retrieve("import", importId.Value, new ColumnSet(
                        "importid", "name", "modecode", "statecode", "statuscode", "createdon", "modifiedon"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    if (importFiles.Count == 0)
                        return McpToolResults.Error($"Import '{importId.Value:D}' was not found.");
                }

                if (importFiles.Count == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var fileQuery = new QueryExpression("importfile")
                    {
                        ColumnSet = new ColumnSet(
                            "importfileid", "name", "source", "targetentityname", "importid", "importmapid",
                            "statecode", "statuscode", "totalcount", "successcount", "failurecount",
                            "partialfailurecount", "completedon", "createdon")
                    };
                    fileQuery.Criteria.AddCondition("importid", ConditionOperator.Equal, importId.Value);
                    importFiles.AddRange(orgService.RetrieveMultiple(fileQuery).Entities);
                }
            }

            var jobs = new List<object>();
            if (importId.HasValue)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var jobQuery = new QueryExpression("asyncoperation")
                {
                    ColumnSet = new ColumnSet(
                        "asyncoperationid", "name", "operationtype", "statecode", "statuscode",
                        "message", "friendlymessage", "startedon", "completedon", "createdon")
                };
                jobQuery.Criteria.AddCondition("regardingobjectid", ConditionOperator.Equal, importId.Value);
                jobQuery.AddOrder("createdon", OrderType.Ascending);

                var jobResults = orgService.RetrieveMultiple(jobQuery);
                foreach (var job in jobResults.Entities)
                {
                    var opType = job.GetAttributeValue<OptionSetValue>("operationtype")?.Value;
                    var stateVal = job.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                    var statusVal = job.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                    jobs.Add(new
                    {
                        asyncOperationId = job.Id.ToString("D"),
                        name = job.GetAttributeValue<string>("name"),
                        operationType = opType,
                        operationTypeLabel = FormatImportOperationType(opType),
                        stateCode = stateVal,
                        statusCode = statusVal,
                        statusLabel = FormatAsyncStatus(stateVal, statusVal),
                        message = RedactSensitiveText(job.GetAttributeValue<string>("friendlymessage")
                                                      ?? job.GetAttributeValue<string>("message")),
                        startedOn = FormatDateTime(job.GetAttributeValue<DateTime?>("startedon")),
                        completedOn = FormatDateTime(job.GetAttributeValue<DateTime?>("completedon"))
                    });
                }
            }

            var formattedFiles = importFiles.Select(f => new
            {
                importFileId = f.Id.ToString("D"),
                name = f.GetAttributeValue<string>("name"),
                source = f.GetAttributeValue<string>("source"),
                targetEntityName = f.GetAttributeValue<string>("targetentityname"),
                importMapId = f.GetAttributeValue<EntityReference>("importmapid")?.Id.ToString("D"),
                stateCode = f.GetAttributeValue<OptionSetValue>("statecode")?.Value,
                statusCode = f.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
                totalCount = f.GetAttributeValue<int?>("totalcount") ?? 0,
                successCount = f.GetAttributeValue<int?>("successcount") ?? 0,
                failureCount = f.GetAttributeValue<int?>("failurecount") ?? 0,
                partialFailureCount = f.GetAttributeValue<int?>("partialfailurecount") ?? 0,
                completedOn = FormatDateTime(f.GetAttributeValue<DateTime?>("completedon")),
                createdOn = FormatDateTime(f.GetAttributeValue<DateTime?>("createdon"))
            }).ToArray();

            var totalFailures = formattedFiles.Sum(f => f.failureCount);
            var hint = totalFailures > 0 && formattedFiles.Length > 0
                ? $"Use inspect_diagnostics(resource='import_log', options={{import_file_id:'{formattedFiles[0].importFileId}'}}) to inspect per-line errors without re-submitting."
                : null;

            return McpToolResults.Success(
                $"Retrieved status for import '{importId?.ToString("D") ?? importFileId?.ToString("D")}': {formattedFiles.Length} file(s), {jobs.Count} job(s), {totalFailures} failure(s).",
                new
                {
                    action = "status",
                    reSubmitted = false,
                    writesPerformed = 0,
                    import = importEntity == null ? null : new
                    {
                        importId = importEntity.Id.ToString("D"),
                        name = importEntity.GetAttributeValue<string>("name"),
                        modeCode = importEntity.GetAttributeValue<OptionSetValue>("modecode")?.Value,
                        stateCode = importEntity.GetAttributeValue<OptionSetValue>("statecode")?.Value,
                        statusCode = importEntity.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
                        createdOn = FormatDateTime(importEntity.GetAttributeValue<DateTime?>("createdon")),
                        modifiedOn = FormatDateTime(importEntity.GetAttributeValue<DateTime?>("modifiedon"))
                    },
                    importFiles = formattedFiles,
                    jobs = jobs.ToArray()
                },
                hint);
        }

        // ═════════════════════════════════════════════════════════════════════
        // L579.2 — Dataflow (read-only list/detail + explicit write-block)
        // ═════════════════════════════════════════════════════════════════════

        private static CallToolResult ListDataflows(
            IOrganizationService orgService,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var page = payload.GetInt("page", 1);
            if (page < 1)
                return McpToolResults.Error("payload.page must be >= 1.");

            var maxRecords = Math.Clamp(payload.GetInt("max_records", DefaultMaxRecords), 1, MaxAllowedRecords);
            var cursor = payload.GetNullableString("cursor");
            var nameFilter = payload.GetNullableString("name_filter")?.Trim();

            var query = new QueryExpression("msdyn_dataflow")
            {
                ColumnSet = new ColumnSet(
                    "msdyn_dataflowid", "msdyn_name", "msdyn_description",
                    "msdyn_refreshsettings", "msdyn_refreshhistory",
                    "statecode", "statuscode", "modifiedon", "createdon"),
                PageInfo = new PagingInfo
                {
                    PageNumber = page,
                    Count = maxRecords,
                    PagingCookie = string.IsNullOrWhiteSpace(cursor) ? null : cursor,
                    ReturnTotalRecordCount = true
                }
            };
            query.AddOrder("modifiedon", OrderType.Descending);

            if (!string.IsNullOrWhiteSpace(nameFilter))
                query.Criteria.AddCondition("msdyn_name", ConditionOperator.Like, $"%{nameFilter}%");

            cancellationToken.ThrowIfCancellationRequested();
            var results = orgService.RetrieveMultiple(query);

            var dataflows = results.Entities.Select(FormatDataflowSummary).ToArray();
            var hint = dataflows.Length == 0
                ? "No msdyn_dataflow records were returned (either none exist or current privileges do not expose them). Direct CreateDataflow/RefreshDataflow APIs are private (isprivate=true); use the Power Query Dataflows connector or Power Apps maker portal for refresh/authoring."
                : "Direct CreateDataflow/RefreshDataflow APIs are private (isprivate=true); use the Power Query Dataflows connector ('Refresh a dataflow' / 'When a dataflow refresh completes') to trigger or monitor refreshes.";

            return McpToolResults.Success(
                $"Found {dataflows.Length} dataflow(s) (page {page}, hasMore={results.MoreRecords}).",
                new
                {
                    action = "list_dataflows",
                    separateFromFileImport = true,
                    page,
                    maxRecords,
                    count = dataflows.Length,
                    totalRecordCount = results.TotalRecordCount >= 0 ? (int?)results.TotalRecordCount : null,
                    hasMore = results.MoreRecords,
                    nextCursor = results.MoreRecords ? results.PagingCookie : null,
                    writesPerformed = 0,
                    dataflows
                },
                hint);
        }

        private static CallToolResult DetailDataflow(
            IOrganizationService orgService,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolveGuid(payload.GetNullableString("dataflow_id"), recordId, out var dataflowId, out var idError))
                return McpToolResults.Error(idError!, "Pass payload.dataflow_id or record_id.");

            Entity entity;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                entity = orgService.Retrieve("msdyn_dataflow", dataflowId, new ColumnSet(
                    "msdyn_dataflowid", "msdyn_name", "msdyn_description",
                    "msdyn_refreshsettings", "msdyn_refreshhistory",
                    "statecode", "statuscode", "modifiedon", "createdon"));
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return McpToolResults.Error($"Dataflow '{dataflowId:D}' was not found.");
            }

            return McpToolResults.Success(
                $"Retrieved dataflow '{entity.GetAttributeValue<string>("msdyn_name") ?? dataflowId.ToString("D")}'.",
                new
                {
                    action = "detail_dataflow",
                    separateFromFileImport = true,
                    writesPerformed = 0,
                    dataflow = FormatDataflowSummary(entity)
                },
                "To refresh or edit mashup/schedule settings, use the Power Query Dataflows connector ('Refresh a dataflow' / 'When a dataflow refresh completes') or Power Apps maker portal.");
        }

        private static CallToolResult BlockUnsupportedDataflowWrite(string action)
        {
            const string guidance =
                "Dataverse CreateDataflow and RefreshDataflow SDK messages are private (isprivate=true), and mashup/schedule JSON must not be guessed or routed through Power BI REST APIs. " +
                "Use the Power Query Dataflows connector ('Refresh a dataflow' / 'When a dataflow refresh completes') or the Power Apps maker portal instead.";

            return McpToolResults.Blocked(
                $"Dataflow write operation '{action}' is unsupported via direct Dataverse SDK/MCP calls (isprivate=true). No changes were made.",
                guidance,
                new
                {
                    action,
                    status = "unsupported",
                    executed = false,
                    writesPerformed = 0,
                    separateFromFileImport = true,
                    reason = "CreateDataflow and RefreshDataflow are private Dataverse messages (isprivate=true); direct mashup JSON mutation and Power BI REST fallback are blocked.",
                    recommendedAlternative = "Power Query Dataflows connector ('Refresh a dataflow', 'When a dataflow refresh completes') or Power Apps maker portal."
                });
        }

        // ═════════════════════════════════════════════════════════════════════
        // Validation & CSV Parsing Helpers
        // ═════════════════════════════════════════════════════════════════════

        private static ValidationOutcome PerformValidation(
            IOrganizationService orgService,
            string? entityName,
            string? recordId,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var rawTargetEntity = ResolveOptionalTargetEntityName(payload, entityName);
            if (string.IsNullOrWhiteSpace(rawTargetEntity))
                return ValidationOutcome.Error(McpToolResults.Error(
                    "entity_name (or payload.target_entity_name) is required.",
                    "Pass the target table logical or display name."));

            var maxFileSizeBytes = payload.GetInt("max_file_size_bytes", DefaultMaxFileSizeBytes);
            if (maxFileSizeBytes < 1 || maxFileSizeBytes > AbsoluteMaxFileSizeBytes)
                return ValidationOutcome.Error(McpToolResults.Error(
                    $"payload.max_file_size_bytes must be between 1 and {AbsoluteMaxFileSizeBytes} bytes."));

            // Load CSV content from inline csv_content or local file_path
            var csvContent = payload.GetNullableString("csv_content");
            var filePath = payload.GetNullableString("file_path")?.Trim();
            var fileName = payload.GetNullableString("file_name")?.Trim();

            if (string.IsNullOrEmpty(csvContent))
            {
                if (string.IsNullOrWhiteSpace(filePath))
                    return ValidationOutcome.Error(McpToolResults.Error(
                        "Provide either payload.csv_content or payload.file_path.",
                        "Pass inline CSV text in payload.csv_content or a local file path in payload.file_path."));

                if (!File.Exists(filePath))
                    return ValidationOutcome.Error(McpToolResults.Error($"CSV file not found: '{filePath}'."));

                var fileInfo = new FileInfo(filePath);
                if (fileInfo.Length > maxFileSizeBytes)
                    return ValidationOutcome.Error(McpToolResults.Error(
                        $"CSV file size ({fileInfo.Length} bytes) exceeds limit ({maxFileSizeBytes} bytes).",
                        "Split the CSV into smaller files or raise payload.max_file_size_bytes up to 32 MB."));

                csvContent = File.ReadAllText(filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(fileName))
                    fileName = Path.GetFileName(filePath);
            }

            var sizeBytes = Encoding.UTF8.GetByteCount(csvContent);
            if (sizeBytes == 0 || string.IsNullOrWhiteSpace(csvContent))
                return ValidationOutcome.Error(McpToolResults.Error("CSV content is empty."));

            if (sizeBytes > maxFileSizeBytes)
                return ValidationOutcome.Error(McpToolResults.Error(
                    $"CSV content size ({sizeBytes} bytes) exceeds limit ({maxFileSizeBytes} bytes).",
                    "Split the CSV into smaller files or raise payload.max_file_size_bytes up to 32 MB."));

            var delimiterStr = payload.GetNullableString("delimiter");
            var delimiter = ParseDelimiter(delimiterStr, out var delimiterError);
            if (delimiterError != null)
                return ValidationOutcome.Error(McpToolResults.Error(delimiterError));

            // Parse CSV (RFC 4180)
            if (!TryParseCsv(csvContent, delimiter, out var rows, out var csvError))
                return ValidationOutcome.Error(McpToolResults.Error($"Invalid CSV format: {csvError}"));

            if (rows.Count < 2)
                return ValidationOutcome.Error(McpToolResults.Error(
                    "CSV must contain a header row and at least one data row."));

            var headers = rows[0].Select(h => h.Trim()).ToArray();
            if (headers.Length == 0 || headers.Any(string.IsNullOrWhiteSpace))
                return ValidationOutcome.Error(McpToolResults.Error("CSV header row contains empty column names."));

            var duplicateHeaders = headers
                .GroupBy(h => h, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToArray();
            if (duplicateHeaders.Length > 0)
                return ValidationOutcome.Error(McpToolResults.Error(
                    $"CSV header row contains duplicate column name(s): {string.Join(", ", duplicateHeaders)}."));

            // Resolve target table metadata (read-only)
            cancellationToken.ThrowIfCancellationRequested();
            var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, rawTargetEntity.Trim(), "manage_data(resource='import')", out _);
            if (!resolved.IsSuccess)
                return ValidationOutcome.Error(McpToolResults.Error(resolved.Error ?? $"Target table '{rawTargetEntity.Trim()}' was not found."));

            var targetLogicalName = resolved.Value.LogicalName;
            if (string.IsNullOrWhiteSpace(fileName))
                fileName = $"{targetLogicalName}_import.csv";

            var entityMetaResp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = targetLogicalName,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                RetrieveAsIfPublished = true
            });
            var entityMetadata = entityMetaResp.EntityMetadata;
            var attributesByLogical = (entityMetadata.Attributes ?? [])
                .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                .ToDictionary(a => a.LogicalName, StringComparer.OrdinalIgnoreCase);
            var attributesByDisplay = new Dictionary<string, AttributeMetadata>(StringComparer.OrdinalIgnoreCase);
            foreach (var attr in attributesByLogical.Values)
            {
                var label = attr.DisplayName?.UserLocalizedLabel?.Label;
                if (!string.IsNullOrWhiteSpace(label) && !attributesByDisplay.ContainsKey(label))
                    attributesByDisplay[label] = attr;
            }

            // Resolve optional import_map_id (read-only)
            Guid? importMapId = null;
            var rawMapId = payload.GetNullableString("import_map_id")?.Trim()
                           ?? (!string.IsNullOrWhiteSpace(recordId) ? recordId.Trim() : null);
            List<ColumnMappingSpec> explicitMappings = [];
            var sourceEntityName = targetLogicalName;

            if (!string.IsNullOrWhiteSpace(rawMapId))
            {
                if (!Guid.TryParse(rawMapId, out var parsedMapId) || parsedMapId == Guid.Empty)
                    return ValidationOutcome.Error(McpToolResults.Error("payload.import_map_id must be a valid non-empty GUID."));

                importMapId = parsedMapId;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    orgService.Retrieve("importmap", parsedMapId, new ColumnSet("importmapid", "name"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return ValidationOutcome.Error(McpToolResults.Error($"Import map '{parsedMapId:D}' was not found."));
                }

                var cmEntities = QueryColumnMappings(orgService, parsedMapId);
                foreach (var cm in cmEntities)
                {
                    var srcEntity = cm.GetAttributeValue<string>("sourceentityname") ?? targetLogicalName;
                    var srcAttr = cm.GetAttributeValue<string>("sourceattributename") ?? "";
                    var tgtEntity = cm.GetAttributeValue<string>("targetentityname") ?? targetLogicalName;
                    var tgtAttr = cm.GetAttributeValue<string>("targetattributename") ?? "";
                    var processCode = cm.GetAttributeValue<OptionSetValue>("processcode")?.Value ?? 1;
                    if (!string.IsNullOrWhiteSpace(srcEntity))
                        sourceEntityName = srcEntity;
                    explicitMappings.Add(new ColumnMappingSpec(srcEntity, srcAttr, tgtEntity, tgtAttr, processCode));
                }
            }
            else if (payload.HasKey("mappings"))
            {
                if (!TryParseColumnMappings(payload, targetLogicalName, out explicitMappings, out var parseErr))
                    return ValidationOutcome.Error(McpToolResults.Error(parseErr!));
            }

            var issues = new List<object>();
            var warnings = new List<string>();
            var resolvedMappings = new List<ResolvedColumnMapping>();
            var headerIndexMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < headers.Length; i++)
                headerIndexMap[headers[i]] = i;

            if (explicitMappings.Count > 0)
            {
                var mappedHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in explicitMappings)
                {
                    if (m.ProcessCode == 2) // Ignore
                    {
                        mappedHeaders.Add(m.SourceAttributeName);
                        continue;
                    }

                    if (!string.Equals(m.TargetEntityName, targetLogicalName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (!headerIndexMap.TryGetValue(m.SourceAttributeName, out var colIdx))
                    {
                        issues.Add(new
                        {
                            scope = "mapping",
                            column = m.SourceAttributeName,
                            targetAttribute = m.TargetAttributeName,
                            error = $"Mapped source column '{m.SourceAttributeName}' is missing from CSV header."
                        });
                        continue;
                    }

                    mappedHeaders.Add(m.SourceAttributeName);

                    if (!attributesByLogical.TryGetValue(m.TargetAttributeName, out var attrMeta))
                    {
                        issues.Add(new
                        {
                            scope = "mapping",
                            column = m.SourceAttributeName,
                            targetAttribute = m.TargetAttributeName,
                            error = $"Target attribute '{m.TargetAttributeName}' does not exist on table '{targetLogicalName}'."
                        });
                        continue;
                    }

                    resolvedMappings.Add(new ResolvedColumnMapping(
                        colIdx,
                        m.SourceAttributeName,
                        attrMeta.LogicalName,
                        attrMeta,
                        attrMeta.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired));
                }

                foreach (var header in headers)
                {
                    if (!mappedHeaders.Contains(header))
                        warnings.Add($"CSV column '{header}' is not mapped in the active import map.");
                }
            }
            else
            {
                for (var i = 0; i < headers.Length; i++)
                {
                    var header = headers[i];
                    if (attributesByLogical.TryGetValue(header, out var attrMeta) ||
                        attributesByDisplay.TryGetValue(header, out attrMeta))
                    {
                        resolvedMappings.Add(new ResolvedColumnMapping(
                            i,
                            header,
                            attrMeta.LogicalName,
                            attrMeta,
                            attrMeta.RequiredLevel?.Value == AttributeRequiredLevel.ApplicationRequired));
                    }
                    else
                    {
                        issues.Add(new
                        {
                            scope = "mapping",
                            column = header,
                            error = $"CSV column '{header}' does not match any attribute on table '{targetLogicalName}'."
                        });
                    }
                }
            }

            // Check required target columns
            var mappedTargets = resolvedMappings
                .Select(m => m.TargetAttribute)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var primaryId = entityMetadata.PrimaryIdAttribute ?? (targetLogicalName + "id");
            var missingRequired = new List<string>();

            foreach (var attr in attributesByLogical.Values)
            {
                if (attr.RequiredLevel?.Value != AttributeRequiredLevel.ApplicationRequired)
                    continue;
                if (attr.IsValidForCreate == false)
                    continue;
                if (string.Equals(attr.LogicalName, primaryId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (AutoPopulatedRequiredAttributes.Contains(attr.LogicalName))
                    continue;

                if (!mappedTargets.Contains(attr.LogicalName))
                {
                    missingRequired.Add(attr.LogicalName);
                    issues.Add(new
                    {
                        scope = "required_column",
                        targetAttribute = attr.LogicalName,
                        error = $"Required attribute '{attr.LogicalName}' on '{targetLogicalName}' is not mapped in the CSV."
                    });
                }
            }

            // Validate each data row (CSV line number = rowIndex + 1, so first data row is line 2)
            for (var r = 1; r < rows.Count; r++)
            {
                var row = rows[r];
                var csvLineNumber = r + 1;
                var dataRowNumber = r;

                if (row.Count != headers.Length)
                {
                    issues.Add(new
                    {
                        scope = "row_format",
                        lineNumber = csvLineNumber,
                        dataRowNumber,
                        expectedColumns = headers.Length,
                        actualColumns = row.Count,
                        error = $"Line {csvLineNumber}: expected {headers.Length} column(s) but found {row.Count}."
                    });
                    continue;
                }

                foreach (var mapping in resolvedMappings)
                {
                    var rawVal = row[mapping.ColumnIndex]?.Trim() ?? "";
                    if (string.IsNullOrEmpty(rawVal))
                    {
                        if (mapping.IsRequired)
                        {
                            issues.Add(new
                            {
                                scope = "row_value",
                                lineNumber = csvLineNumber,
                                dataRowNumber,
                                column = mapping.SourceColumn,
                                targetAttribute = mapping.TargetAttribute,
                                error = $"Line {csvLineNumber}: required column '{mapping.SourceColumn}' ('{mapping.TargetAttribute}') is empty."
                            });
                        }
                        continue;
                    }

                    var typeError = ValidateValueForAttribute(rawVal, mapping.Attribute);
                    if (typeError != null)
                    {
                        issues.Add(new
                        {
                            scope = "row_value",
                            lineNumber = csvLineNumber,
                            dataRowNumber,
                            column = mapping.SourceColumn,
                            targetAttribute = mapping.TargetAttribute,
                            expectedType = mapping.TargetType,
                            sampleValue = RedactSensitiveText(rawVal),
                            error = $"Line {csvLineNumber}: {typeError}"
                        });
                    }
                }
            }

            return new ValidationOutcome
            {
                TargetEntity = targetLogicalName,
                SourceEntityName = sourceEntityName,
                FileName = fileName,
                CsvContent = csvContent,
                Delimiter = delimiter,
                SizeBytes = sizeBytes,
                MaxFileSizeBytes = maxFileSizeBytes,
                ImportMapId = importMapId,
                Headers = headers,
                DataRowCount = rows.Count - 1,
                ResolvedMappings = resolvedMappings,
                MissingRequiredColumns = missingRequired,
                Issues = issues,
                Warnings = warnings
            };
        }

        private static string? ValidateValueForAttribute(string value, AttributeMetadata attr)
        {
            switch (attr.AttributeType)
            {
                case AttributeTypeCode.Integer:
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal))
                        return $"Value is not a valid integer for '{attr.LogicalName}'.";
                    if (attr is IntegerAttributeMetadata intMeta)
                    {
                        if (intMeta.MinValue.HasValue && intVal < intMeta.MinValue.Value)
                            return $"Value {intVal} is below minimum {intMeta.MinValue.Value} for '{attr.LogicalName}'.";
                        if (intMeta.MaxValue.HasValue && intVal > intMeta.MaxValue.Value)
                            return $"Value {intVal} exceeds maximum {intMeta.MaxValue.Value} for '{attr.LogicalName}'.";
                    }
                    return null;

                case AttributeTypeCode.BigInt:
                    if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                        return $"Value is not a valid 64-bit integer for '{attr.LogicalName}'.";
                    return null;

                case AttributeTypeCode.Decimal:
                case AttributeTypeCode.Money:
                    if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
                        return $"Value is not a valid decimal/money number for '{attr.LogicalName}'.";
                    return null;

                case AttributeTypeCode.Double:
                    if (!double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _))
                        return $"Value is not a valid floating-point number for '{attr.LogicalName}'.";
                    return null;

                case AttributeTypeCode.Boolean:
                    if (value.ToLowerInvariant() is not ("true" or "false" or "1" or "0" or "yes" or "no"))
                        return $"Value is not a valid boolean (true/false/1/0/yes/no) for '{attr.LogicalName}'.";
                    return null;

                case AttributeTypeCode.DateTime:
                    if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out _))
                        return $"Value is not a valid date/time for '{attr.LogicalName}'.";
                    return null;

                case AttributeTypeCode.Uniqueidentifier:
                    if (!Guid.TryParse(value, out _))
                        return $"Value is not a valid GUID for '{attr.LogicalName}'.";
                    return null;

                case AttributeTypeCode.Picklist:
                case AttributeTypeCode.State:
                case AttributeTypeCode.Status:
                    if (attr is EnumAttributeMetadata enumMeta && enumMeta.OptionSet?.Options is { Count: > 0 } options)
                    {
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var optInt))
                        {
                            if (!options.Any(o => o.Value == optInt))
                                return $"Option value '{optInt}' is not valid for '{attr.LogicalName}'.";
                            return null;
                        }

                        var matchesLabel = options.Any(o =>
                            string.Equals(o.Label?.UserLocalizedLabel?.Label, value, StringComparison.OrdinalIgnoreCase) ||
                            (o.Label?.LocalizedLabels?.Any(l => string.Equals(l.Label, value, StringComparison.OrdinalIgnoreCase)) ?? false));
                        if (!matchesLabel)
                            return $"Option label '{value}' is not valid for '{attr.LogicalName}'.";
                    }
                    return null;

                case AttributeTypeCode.String:
                    if (attr is StringAttributeMetadata strMeta && strMeta.MaxLength.HasValue && value.Length > strMeta.MaxLength.Value)
                        return $"Value length ({value.Length}) exceeds MaxLength ({strMeta.MaxLength.Value}) for '{attr.LogicalName}'.";
                    return null;

                case AttributeTypeCode.Memo:
                    if (attr is MemoAttributeMetadata memoMeta && memoMeta.MaxLength.HasValue && value.Length > memoMeta.MaxLength.Value)
                        return $"Value length ({value.Length}) exceeds MaxLength ({memoMeta.MaxLength.Value}) for '{attr.LogicalName}'.";
                    return null;

                default:
                    return null;
            }
        }

        private static bool TryParseCsv(string content, char delimiter, out List<List<string>> rows, out string? error)
        {
            rows = [];
            error = null;

            var currentRow = new List<string>();
            var field = new StringBuilder();
            var inQuotes = false;
            var i = 0;

            // Strip UTF-8 BOM if present
            if (content.Length > 0 && content[0] == '\uFEFF')
                i = 1;

            while (i < content.Length)
            {
                var c = content[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < content.Length && content[i + 1] == '"')
                        {
                            field.Append('"');
                            i += 2;
                            continue;
                        }
                        inQuotes = false;
                        i++;
                        continue;
                    }
                    field.Append(c);
                    i++;
                }
                else
                {
                    if (c == '"')
                    {
                        if (field.Length == 0)
                        {
                            inQuotes = true;
                            i++;
                            continue;
                        }
                        field.Append(c);
                        i++;
                    }
                    else if (c == delimiter)
                    {
                        currentRow.Add(field.ToString());
                        field.Clear();
                        i++;
                    }
                    else if (c == '\r' || c == '\n')
                    {
                        currentRow.Add(field.ToString());
                        field.Clear();
                        if (currentRow.Count > 1 || !string.IsNullOrWhiteSpace(currentRow[0]))
                            rows.Add(currentRow);
                        currentRow = [];
                        if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                            i += 2;
                        else
                            i++;
                    }
                    else
                    {
                        field.Append(c);
                        i++;
                    }
                }
            }

            if (inQuotes)
            {
                error = "Unterminated quoted field in CSV.";
                return false;
            }

            if (field.Length > 0 || currentRow.Count > 0)
            {
                currentRow.Add(field.ToString());
                if (currentRow.Count > 1 || !string.IsNullOrWhiteSpace(currentRow[0]))
                    rows.Add(currentRow);
            }

            return true;
        }

        private static char ParseDelimiter(string? raw, out string? error)
        {
            error = null;
            if (string.IsNullOrEmpty(raw) || raw == "," || raw.Equals("comma", StringComparison.OrdinalIgnoreCase))
                return ',';
            if (raw == ";" || raw.Equals("semicolon", StringComparison.OrdinalIgnoreCase))
                return ';';
            if (raw == "\t" || raw.Equals("\\t", StringComparison.Ordinal) || raw.Equals("tab", StringComparison.OrdinalIgnoreCase))
                return '\t';
            if (raw == "|" || raw.Equals("pipe", StringComparison.OrdinalIgnoreCase))
                return '|';
            error = $"Unsupported CSV delimiter '{raw}'. Supported: ',', ';', '\\t', '|'.";
            return ',';
        }

        private static int DelimiterToCode(char delimiter) => delimiter switch
        {
            ',' => 2,  // Comma
            '\t' => 3, // Tab
            ';' => 4,  // Semicolon
            _ => 2
        };

        // ═════════════════════════════════════════════════════════════════════
        // Async Tracking & Formatting Helpers
        // ═════════════════════════════════════════════════════════════════════

        private static async Task<ImportStepOutcome> TrackAsyncStepAsync(
            IOrganizationService orgService,
            string stepName,
            Guid asyncOperationId,
            bool waitForCompletion,
            int maxWaitSeconds,
            CancellationToken cancellationToken)
        {
            if (asyncOperationId == Guid.Empty)
                return new ImportStepOutcome(stepName, Guid.Empty, "failed", null, null, "Dataverse returned an empty AsyncOperationId.", false);

            if (!waitForCompletion)
                return new ImportStepOutcome(stepName, asyncOperationId, "submitted", null, null, null, true);

            var maxAttempts = Math.Max(1, maxWaitSeconds / PollIntervalSeconds);
            var scaledDelayMs = (int)Math.Round(PollIntervalSeconds * 1000.0 * (MetadataOperationWaitHelper.WaitScalePercent / 100.0), MidpointRounding.AwayFromZero);

            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Entity job;
                try
                {
                    job = orgService.Retrieve("asyncoperation", asyncOperationId,
                        new ColumnSet("statecode", "statuscode", "message", "friendlymessage"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return new ImportStepOutcome(stepName, asyncOperationId, "failed", null, null, $"AsyncOperation '{asyncOperationId:D}' was not found.", false);
                }

                var state = job.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                var status = job.GetAttributeValue<OptionSetValue>("statuscode")?.Value;
                var message = RedactSensitiveText(job.GetAttributeValue<string>("friendlymessage")
                                                  ?? job.GetAttributeValue<string>("message"));

                if (state == AsyncStateCompleted)
                {
                    if (status == AsyncStatusSucceeded)
                        return new ImportStepOutcome(stepName, asyncOperationId, "succeeded", state, status, message, true);

                    var label = status == AsyncStatusCanceled ? "canceled" : "failed";
                    return new ImportStepOutcome(stepName, asyncOperationId, label, state, status, message ?? $"Step '{stepName}' ended with status {status}.", false);
                }

                if (scaledDelayMs > 0 && attempt + 1 < maxAttempts)
                    await Task.Delay(scaledDelayMs, cancellationToken).ConfigureAwait(false);
            }

            return new ImportStepOutcome(stepName, asyncOperationId, "timed_out", null, null,
                $"Timed out waiting for '{stepName}' async job '{asyncOperationId:D}'. Check progress via action='status' without re-submitting.", false);
        }

        private static CallToolResult BuildInterruptedSubmitResult(
            Guid importId,
            Guid importFileId,
            string targetEntity,
            string fileName,
            List<ImportStepOutcome> steps,
            string failedStep)
        {
            return McpToolResults.Partial(
                $"Data import interrupted at step '{failedStep}' (importId={importId:D}, importFileId={importFileId:D}). Subsequent steps were skipped.",
                new
                {
                    action = "submit",
                    status = "interrupted",
                    failedStep,
                    importId = importId.ToString("D"),
                    importFileId = importFileId.ToString("D"),
                    targetEntity,
                    fileName,
                    steps = steps.Select(s => s.ToDto()).ToArray(),
                    hint = $"Check status via manage_data(resource='import', action='status', payload={{import_id:'{importId:D}'}}) or inspect_diagnostics(resource='import_log', options={{import_file_id:'{importFileId:D}'}}). Do not re-submit blindly."
                });
        }

        private static ImportFileStats? TryReadImportFileStats(IOrganizationService orgService, Guid importFileId)
        {
            try
            {
                var file = orgService.Retrieve("importfile", importFileId,
                    new ColumnSet("totalcount", "successcount", "failurecount", "partialfailurecount", "statuscode"));
                return new ImportFileStats(
                    file.GetAttributeValue<int?>("totalcount") ?? 0,
                    file.GetAttributeValue<int?>("successcount") ?? 0,
                    file.GetAttributeValue<int?>("failurecount") ?? 0,
                    file.GetAttributeValue<int?>("partialfailurecount") ?? 0,
                    file.GetAttributeValue<OptionSetValue>("statuscode")?.Value);
            }
            catch
            {
                return null;
            }
        }

        private static List<Entity> QueryColumnMappings(IOrganizationService orgService, Guid importMapId)
        {
            var query = new QueryExpression("columnmapping")
            {
                ColumnSet = new ColumnSet(
                    "columnmappingid", "importmapid",
                    "sourceentityname", "sourceattributename",
                    "targetentityname", "targetattributename",
                    "processcode", "statecode", "statuscode")
            };
            query.Criteria.AddCondition("importmapid", ConditionOperator.Equal, importMapId);
            return orgService.RetrieveMultiple(query).Entities.ToList();
        }

        private static Entity BuildColumnMappingEntity(Guid importMapId, ColumnMappingSpec spec) => new("columnmapping")
        {
            ["importmapid"] = new EntityReference("importmap", importMapId),
            ["sourceentityname"] = spec.SourceEntityName,
            ["sourceattributename"] = spec.SourceAttributeName,
            ["targetentityname"] = spec.TargetEntityName,
            ["targetattributename"] = spec.TargetAttributeName,
            ["processcode"] = new OptionSetValue(spec.ProcessCode)
        };

        private static bool TryParseColumnMappings(
            McpPayload payload,
            string? defaultTargetEntity,
            out List<ColumnMappingSpec> mappings,
            out string? error)
        {
            mappings = [];
            error = null;

            var el = payload.GetJsonElement("mappings");
            if (!el.HasValue || el.Value.ValueKind != JsonValueKind.Array)
            {
                error = "payload.mappings must be a JSON array of column mapping objects.";
                return false;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var index = 0;
            foreach (var item in el.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    error = $"payload.mappings[{index}] must be a JSON object.";
                    return false;
                }

                var srcAttr = ReadJsonString(item, "source_attribute_name", "sourceAttributeName")?.Trim();
                var tgtAttr = ReadJsonString(item, "target_attribute_name", "targetAttributeName")?.Trim();
                var tgtEntity = ReadJsonString(item, "target_entity_name", "targetEntityName")?.Trim() ?? defaultTargetEntity;
                var srcEntity = ReadJsonString(item, "source_entity_name", "sourceEntityName")?.Trim() ?? tgtEntity;
                var processCode = ReadJsonInt(item, "process_code", "processCode", 1);

                if (string.IsNullOrWhiteSpace(srcAttr))
                {
                    error = $"payload.mappings[{index}].source_attribute_name is required.";
                    return false;
                }
                if (processCode != 2 && string.IsNullOrWhiteSpace(tgtAttr))
                {
                    error = $"payload.mappings[{index}].target_attribute_name is required when process_code != 2 (Ignore).";
                    return false;
                }
                if (string.IsNullOrWhiteSpace(tgtEntity))
                {
                    error = $"payload.mappings[{index}].target_entity_name (or top-level entity_name) is required.";
                    return false;
                }
                if (processCode is not (1 or 2 or 3))
                {
                    error = $"payload.mappings[{index}].process_code must be 1 (Process), 2 (Ignore), or 3 (Internal).";
                    return false;
                }

                var dedupKey = $"{srcEntity}::{srcAttr}";
                if (!seen.Add(dedupKey))
                {
                    error = $"Duplicate column mapping for source '{srcEntity}.{srcAttr}' at index {index}.";
                    return false;
                }

                mappings.Add(new ColumnMappingSpec(
                    srcEntity ?? tgtEntity,
                    srcAttr,
                    tgtEntity,
                    tgtAttr ?? "",
                    processCode));
                index++;
            }

            return true;
        }

        private static object FormatImportMapSummary(Entity e) => new
        {
            importMapId = e.Id.ToString("D"),
            name = e.GetAttributeValue<string>("name"),
            description = e.GetAttributeValue<string>("description"),
            source = e.GetAttributeValue<string>("source"),
            importMapType = e.GetAttributeValue<OptionSetValue>("importmaptype")?.Value,
            entitiesPerFile = e.GetAttributeValue<OptionSetValue>("entitiesperfile")?.Value,
            stateCode = e.GetAttributeValue<OptionSetValue>("statecode")?.Value,
            statusCode = e.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
            isWizardCreated = e.GetAttributeValue<bool?>("iswizardcreated"),
            modifiedOn = FormatDateTime(e.GetAttributeValue<DateTime?>("modifiedon")),
            createdOn = FormatDateTime(e.GetAttributeValue<DateTime?>("createdon"))
        };

        private static object FormatColumnMapping(Entity e) => new
        {
            columnMappingId = e.Id.ToString("D"),
            sourceEntityName = e.GetAttributeValue<string>("sourceentityname"),
            sourceAttributeName = e.GetAttributeValue<string>("sourceattributename"),
            targetEntityName = e.GetAttributeValue<string>("targetentityname"),
            targetAttributeName = e.GetAttributeValue<string>("targetattributename"),
            processCode = e.GetAttributeValue<OptionSetValue>("processcode")?.Value,
            stateCode = e.GetAttributeValue<OptionSetValue>("statecode")?.Value,
            statusCode = e.GetAttributeValue<OptionSetValue>("statuscode")?.Value
        };

        private static object FormatDataflowSummary(Entity e) => new
        {
            dataflowId = e.Id.ToString("D"),
            name = e.GetAttributeValue<string>("msdyn_name"),
            description = e.GetAttributeValue<string>("msdyn_description"),
            refreshSettings = RedactSensitiveText(e.GetAttributeValue<string>("msdyn_refreshsettings")),
            refreshHistory = RedactSensitiveText(e.GetAttributeValue<string>("msdyn_refreshhistory")),
            stateCode = e.GetAttributeValue<OptionSetValue>("statecode")?.Value,
            statusCode = e.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
            modifiedOn = FormatDateTime(e.GetAttributeValue<DateTime?>("modifiedon")),
            createdOn = FormatDateTime(e.GetAttributeValue<DateTime?>("createdon"))
        };

        private static string? RedactSensitiveText(string? input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            var s = TokenSecretRegex.Replace(input, "[REDACTED_SECRET]");
            s = EmailRegex.Replace(s, "[REDACTED_EMAIL]");
            s = SsnRegex.Replace(s, "[REDACTED_SSN]");
            s = PhoneRegex.Replace(s, "[REDACTED_PHONE]");
            return s;
        }

        private static bool IsDryRun(ConnectionBundle connection, McpPayload payload) =>
            connection.Options.DryRun || connection.Context.MutationsBlocked || payload.GetBool("dry_run", false);

        private static string? ResolveOptionalTargetEntityName(McpPayload payload, string? entityName)
        {
            var fromPayload = payload.GetNullableString("target_entity_name")?.Trim();
            if (!string.IsNullOrWhiteSpace(fromPayload)) return fromPayload;
            return string.IsNullOrWhiteSpace(entityName) ? null : entityName.Trim();
        }

        private static bool TryResolveGuid(string? preferred, string? fallback, out Guid id, out string? error)
        {
            var raw = !string.IsNullOrWhiteSpace(preferred) ? preferred.Trim() : fallback?.Trim();
            if (string.IsNullOrWhiteSpace(raw) || !Guid.TryParse(raw, out id) || id == Guid.Empty)
            {
                id = Guid.Empty;
                error = "A valid non-empty GUID is required.";
                return false;
            }
            error = null;
            return true;
        }

        private static string? ReadJsonString(JsonElement obj, string snakeKey, string camelKey)
        {
            if (obj.TryGetProperty(snakeKey, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString();
            if (obj.TryGetProperty(camelKey, out v) && v.ValueKind == JsonValueKind.String) return v.GetString();
            return null;
        }

        private static int ReadJsonInt(JsonElement obj, string snakeKey, string camelKey, int defaultValue)
        {
            if (obj.TryGetProperty(snakeKey, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
            if (obj.TryGetProperty(camelKey, out v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out i)) return i;
            return defaultValue;
        }

        private static string FormatImportOperationType(int? opType) => opType switch
        {
            OperationTypeParse => "Parse",
            OperationTypeTransform => "Transform",
            OperationTypeImport => "ImportRecords",
            _ => opType?.ToString(CultureInfo.InvariantCulture) ?? "Unknown"
        };

        private static string FormatAsyncStatus(int? stateCode, int? statusCode) => (stateCode, statusCode) switch
        {
            (AsyncStateCompleted, AsyncStatusSucceeded) => "Succeeded",
            (AsyncStateCompleted, AsyncStatusFailed) => "Failed",
            (AsyncStateCompleted, AsyncStatusCanceled) => "Canceled",
            (0, _) => "Ready",
            (1, _) => "Suspended",
            (2, _) => "Locked/InProgress",
            _ => statusCode?.ToString(CultureInfo.InvariantCulture) ?? "Unknown"
        };

        private static string? FormatDateTime(DateTime? dt) =>
            dt.HasValue ? dt.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : null;

        private static bool IsPermissionDenied(Exception ex)
        {
            if (ex is FaultException<OrganizationServiceFault> fault)
            {
                var code = fault.Detail?.ErrorCode ?? 0;
                if (code is PrivilegeDeniedErrorCode or MissingPrivilegeErrorCode or AccessCheckFailedErrorCode)
                    return true;
            }
            return ex.Message.Contains("prvRead", StringComparison.OrdinalIgnoreCase) ||
                   ex.Message.Contains("Principal user", StringComparison.OrdinalIgnoreCase) ||
                   ex.Message.Contains("missing", StringComparison.OrdinalIgnoreCase) && ex.Message.Contains("privilege", StringComparison.OrdinalIgnoreCase);
        }

        private static CallToolResult BuildPermissionDeniedError(string action, Exception ex)
        {
            var hint = action is "list_dataflows" or "detail_dataflow"
                ? "Ensure the caller has Read privilege on msdyn_dataflow, or inspect dataflows in the Power Apps maker portal."
                : "Ensure the caller has the required Dataverse privileges on importmap, columnmapping, import, importfile, and asyncoperation.";
            return McpToolResults.Error($"Permission denied for import action '{action}': {ex.Message}", hint);
        }

        private sealed record ColumnMappingSpec(
            string SourceEntityName,
            string SourceAttributeName,
            string TargetEntityName,
            string TargetAttributeName,
            int ProcessCode);

        private sealed record ResolvedColumnMapping(
            int ColumnIndex,
            string SourceColumn,
            string TargetAttribute,
            AttributeMetadata Attribute,
            bool IsRequired)
        {
            public string TargetType => Attribute.AttributeType?.ToString() ?? "Unknown";
        }

        private sealed class ValidationOutcome
        {
            public CallToolResult? FatalError { get; init; }
            public string TargetEntity { get; init; } = "";
            public string SourceEntityName { get; init; } = "";
            public string FileName { get; init; } = "";
            public string CsvContent { get; init; } = "";
            public char Delimiter { get; init; } = ',';
            public int SizeBytes { get; init; }
            public int MaxFileSizeBytes { get; init; }
            public Guid? ImportMapId { get; init; }
            public string[] Headers { get; init; } = [];
            public int DataRowCount { get; init; }
            public List<ResolvedColumnMapping> ResolvedMappings { get; init; } = [];
            public List<string> MissingRequiredColumns { get; init; } = [];
            public List<object> Issues { get; init; } = [];
            public List<string> Warnings { get; init; } = [];
            public bool IsValid => FatalError == null && Issues.Count == 0;

            public static ValidationOutcome Error(CallToolResult error) => new() { FatalError = error };
        }

        private sealed record ImportStepOutcome(
            string Name,
            Guid AsyncOperationId,
            string Status,
            int? StateCode,
            int? StatusCode,
            string? Message,
            bool CanProceed)
        {
            public static ImportStepOutcome Skipped(string name, string reason) =>
                new(name, Guid.Empty, "skipped", null, null, reason, false);

            public object ToDto() => new
            {
                step = Name,
                asyncOperationId = AsyncOperationId == Guid.Empty ? null : AsyncOperationId.ToString("D"),
                status = Status,
                stateCode = StateCode,
                statusCode = StatusCode,
                message = Message
            };
        }

        private sealed record ImportFileStats(
            int TotalCount,
            int SuccessCount,
            int FailureCount,
            int PartialFailureCount,
            int? StatusCode);
    }
}
