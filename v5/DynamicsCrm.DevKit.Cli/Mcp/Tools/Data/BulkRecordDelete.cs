#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Data
{
    internal static class BulkRecordDelete
    {
        internal const int MaxRecords = 100;
        internal const int DefaultBatchSize = 25;
        internal const int MaxParallelism = 4;
        private const string ImportSequenceNumber = "importsequencenumber";
        private const string ConfirmationField = "confirmDelete";
        private const string ConfirmationHint = "Use payload.preview=true to inspect the batch, then use an MCP client with interactive form confirmation. Do not use another delete route to bypass approval.";

        internal static Task<CallToolResult> RunAsync(ConnectionBundle connection, McpServer? server, string? entityName,
            JsonElement? recordIds, JsonElement? importSequenceNumber, JsonElement? preview, CancellationToken cancellationToken,
            int batchSize = DefaultBatchSize, int maxParallelism = MaxParallelism, JsonElement? bypassCustomLogic = null,
            JsonElement? partitionId = null)
        {
            return RunAsync(connection, entityName, recordIds, importSequenceNumber, preview,
                InteractiveConfirmation.FormHandler(server),
                cancellationToken, batchSize, maxParallelism, bypassCustomLogic, partitionId);
        }

        internal static async Task<CallToolResult> RunAsync(ConnectionBundle connection, string? entityName, JsonElement? recordIds,
            JsonElement? importSequenceNumber, JsonElement? preview, Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken, int batchSize = DefaultBatchSize, int maxParallelism = MaxParallelism, JsonElement? bypassCustomLogic = null,
            JsonElement? partitionId = null)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name must be an explicit table logical name for bulk delete.");
            if (preview is { ValueKind: not (JsonValueKind.True or JsonValueKind.False) })
                return McpToolResults.Error("payload.preview must be a JSON Boolean.");
            if (bypassCustomLogic is { ValueKind: not (JsonValueKind.True or JsonValueKind.False) })
                return McpToolResults.Error("payload.bypass_custom_logic must be a JSON Boolean.");
            if (batchSize is < 1 or > MaxRecords)
                return McpToolResults.Error($"payload.batch_size must be between 1 and {MaxRecords}.");
            if (maxParallelism is < 1 or > MaxParallelism)
                return McpToolResults.Error($"payload.max_parallelism must be between 1 and {MaxParallelism}.");

            string? partitionIdValue = null;
            if (partitionId is { } partitionJson)
            {
                if (partitionJson.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(partitionJson.GetString()))
                    return McpToolResults.Error("payload.partition_id must be a non-empty string.");
                partitionIdValue = partitionJson.GetString()!.Trim();
            }

            var bypass = bypassCustomLogic?.ValueKind == JsonValueKind.True;

            var ids = new HashSet<Guid>();
            if (recordIds is { } idsJson)
            {
                if (idsJson.ValueKind != JsonValueKind.Array || idsJson.GetArrayLength() is < 1 or > MaxRecords)
                    return McpToolResults.Error($"payload.record_ids must be a non-empty array of at most {MaxRecords} GUIDs.");
                foreach (var item in idsJson.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || !item.TryGetGuid(out var id) || id == Guid.Empty || !ids.Add(id))
                        return McpToolResults.Error("payload.record_ids must contain distinct non-empty GUIDs.");
                }
            }

            int? sequence = null;
            if (importSequenceNumber is { } sequenceJson)
            {
                if (sequenceJson.ValueKind != JsonValueKind.Number || !sequenceJson.TryGetInt32(out var parsed) || parsed <= 0)
                    return McpToolResults.Error("payload.importsequencenumber must be a positive 32-bit integer.");
                sequence = parsed;
            }
            if (ids.Count == 0 && sequence == null)
                return McpToolResults.Error("Specify payload.record_ids, payload.importsequencenumber, or both. An unfiltered bulk delete is blocked.");

            var orgService = connection.OrgService;
            var resolvedEntity = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "manage_data(resource='bulk', action='delete')");
            if (resolvedEntity.Status is ResolveStatus.Ambiguous or ResolveStatus.NotFound)
                return McpToolResults.Error(resolvedEntity.Error);
            var logicalName = resolvedEntity.IsSuccess ? resolvedEntity.Value.LogicalName : entityName.Trim().ToLowerInvariant();
            var systemBlock = ProtectedSystemTables.CheckRecordMutation(logicalName, "bulk delete");
            if (systemBlock != null)
                return McpToolResults.Error(systemBlock.Value.Message, systemBlock.Value.Hint);
            var environment = connection.EnvFolderName;
            var environmentHost = connection.ConnectionInfo.ConnectedOrgUri?.Host;
            var isDryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            var previewOnly = preview?.ValueKind != JsonValueKind.False || isDryRun;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (bypass && RoleGateHelper.EnsureBypassCustomLogicAllowed(orgService) is { } gateError)
                    return gateError;
                var table = ((RetrieveEntityResponse)DataverseMutationExecutor.ExecuteReadOnly(orgService, new RetrieveEntityRequest
                {
                    LogicalName = logicalName,
                    EntityFilters = EntityFilters.Entity | EntityFilters.Attributes | EntityFilters.Relationships,
                    RetrieveAsIfPublished = false
                })).EntityMetadata;
                if (table == null || !string.Equals(logicalName, table.LogicalName, StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrEmpty(table.PrimaryIdAttribute))
                    return McpToolResults.Error($"No table with logical name '{logicalName}' was found.");

                var isElastic = string.Equals(table.TableType, "Elastic", StringComparison.OrdinalIgnoreCase);
                if (!isElastic && partitionIdValue != null)
                    return McpToolResults.Error($"payload.partition_id is only supported for Elastic tables ('{logicalName}' has TableType='{table.TableType ?? "Standard"}').");
                if (!isElastic && table.IsOptimisticConcurrencyEnabled != true)
                    return McpToolResults.Error($"Table '{logicalName}' does not support row-version checks. Bulk delete is blocked.");
                if (sequence.HasValue && table.Attributes?.Any(attribute => attribute.LogicalName == ImportSequenceNumber
                    && attribute.AttributeType == AttributeTypeCode.Integer && attribute.IsValidForRead == true) != true)
                    return McpToolResults.Error($"Table '{logicalName}' has no readable {ImportSequenceNumber} integer column.");

                var hasPartitionIdAttr = isElastic && table.Attributes?.Any(a => string.Equals(a.LogicalName, "partitionid", StringComparison.OrdinalIgnoreCase)) == true;
                var query = new QueryExpression(logicalName)
                {
                    TopCount = MaxRecords + 1,
                    ColumnSet = isElastic
                        ? new ColumnSet(table.PrimaryIdAttribute)
                        : new ColumnSet(table.PrimaryIdAttribute, "versionnumber"),
                    Orders = { new OrderExpression(table.PrimaryIdAttribute, OrderType.Ascending) }
                };
                if (hasPartitionIdAttr)
                    query.ColumnSet.AddColumn("partitionid");
                if (!string.IsNullOrEmpty(table.PrimaryNameAttribute))
                    query.ColumnSet.AddColumn(table.PrimaryNameAttribute);
                if (ids.Count != 0)
                    query.Criteria.AddCondition(table.PrimaryIdAttribute, ConditionOperator.In, ids.Cast<object>().ToArray());
                if (sequence is int number)
                    query.Criteria.AddCondition(ImportSequenceNumber, ConditionOperator.Equal, number);
                if (isElastic && partitionIdValue != null)
                    query.Criteria.AddCondition("partitionid", ConditionOperator.Equal, partitionIdValue);

                var matches = orgService.RetrieveMultiple(query);
                if (matches.MoreRecords || matches.Entities.Count > MaxRecords)
                    return McpToolResults.Error($"Bulk delete matched more than {MaxRecords} records. Refine the selection with explicit record_ids.");
                var rows = matches.Entities.Select(row => new DeleteTarget(
                    row.Id,
                    string.IsNullOrEmpty(table.PrimaryNameAttribute) ? null : row.GetAttributeValue<string>(table.PrimaryNameAttribute),
                    isElastic ? null : (row.RowVersion ?? row.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture)),
                    isElastic ? (row.GetAttributeValue<string>("partitionid") ?? partitionIdValue) : null)).ToArray();
                var matchedIds = rows.Select(row => row.Id).ToHashSet();
                if (ids.Count != 0 && !ids.SetEquals(matchedIds))
                    return McpToolResults.Error("Some supplied record IDs were not found, visible, or matched by importsequencenumber. The whole request was stopped.");
                if (matchedIds.Count != rows.Length || rows.Any(row => row.Id == Guid.Empty)
                    || (!isElastic && rows.Any(row => !long.TryParse(row.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version <= 0)))
                    return McpToolResults.Error("The batch contains missing or duplicate IDs or invalid row versions. Bulk delete is blocked.");

                var cascadeRelationships = table.OneToManyRelationships?
                    .Where(relationship => relationship.CascadeConfiguration?.Delete is CascadeType.Cascade or CascadeType.Active or CascadeType.UserOwned)
                    .Select(relationship => relationship.SchemaName)
                    .Where(name => !string.IsNullOrEmpty(name))
                    .OrderBy(name => name, StringComparer.Ordinal).ToArray() ?? [];

                var batches = rows.Chunk(batchSize).ToArray();
                var parallelism = Math.Min(maxParallelism, batches.Length);
                var confirmationGranted = false;
                CallToolResult Report(string status, int deleted, string summary, BatchResult[]? batchResults = null,
                    object? elicitationDetail = null)
                {
                    var details = new
                    {
                        status, environment, environmentHost, entityName = logicalName,
                        tableType = isElastic ? "Elastic" : null,
                        partitionId = partitionIdValue,
                        importSequenceNumber = sequence,
                        matched = rows.Length, deleted, records = rows.Select(row => new { id = row.Id, name = row.Name }).ToArray(),
                        cascadeRelationships, confirmationRequired = rows.Length != 0 && !confirmationGranted,
                        batchSize, batchCount = batches.Length, parallelism,
                        bypassCustomLogic = bypass ? (bool?)true : null,
                        batches = batchResults, elicitationDetail
                    };
                    if (status is "elicitation_unsupported" or "elicitation_unavailable" or "confirmation_unavailable" or "confirmation_timeout" or "confirmation_declined" or "cancelled" or "declined")
                        return McpToolResults.Blocked(summary, InteractiveConfirmation.AntiWorkaroundHint, details);
                    if (status == "partial")
                        return McpToolResults.Partial(summary, details);
                    if (status == "failed")
                        return McpToolResults.Failed(summary, details);
                    return isDryRun ? McpToolResults.DryRun(summary, details) : McpToolResults.Success(summary, details);
                }

                if (rows.Length == 0)
                    return Report("no_matches", 0, "No records matched bulk delete.");
                if (previewOnly)
                    return Report(isDryRun ? "not_executed" : "preview", 0,
                        $"Bulk delete matched {rows.Length} record(s) in '{logicalName}'. Dataverse cascade rules and delete plugins can affect related records. Execution requires interactive user confirmation.");
                if (askUser == null && !connection.Context.BypassElicitation)
                    return Report("elicitation_unsupported", 0,
                        "Bulk delete requires MCP Elicitation confirmation, which is not supported by the current MCP client. No records were deleted.",
                        elicitationDetail: InteractiveConfirmation.UnsupportedDiagnostic());
                if (string.IsNullOrWhiteSpace(environmentHost))
                    return InteractiveConfirmation.BuildUnavailableResult($"Bulk deleting records in '{logicalName}'");

                var filter = sequence is int batch ? $" Import sequence: {batch}." : "";
                var partitionNote = partitionIdValue != null ? $" Partition ID: '{partitionIdValue}'." : "";
                var bypassNote = bypass
                    ? " Custom sync+async plugins/workflows will be bypassed (BypassBusinessLogicExecution=CustomSync,CustomAsync)."
                    : "";
                var requires2fa = rows.Length >= 20 || cascadeRelationships.Length > 0;
                var twoFactorNote = requires2fa
                    ? $"\nType '{logicalName}' in the confirmation form to confirm ({(rows.Length >= 20 ? $"{rows.Length} records" : "")}{(rows.Length >= 20 && cascadeRelationships.Length > 0 ? ", " : "")}{(cascadeRelationships.Length > 0 ? $"cascade relationships: {string.Join(", ", cascadeRelationships)}" : "")})."
                    : "";
                var executionModeLine = isElastic
                    ? $"Execution uses Elastic Table DeleteMultiple in {batches.Length} batch(es), up to {parallelism} concurrently."
                    : $"Execution uses {batches.Length} transaction batch(es), up to {parallelism} concurrently. A failed batch cannot roll back other batches.";
                var message = $"Permanently delete {rows.Length} record(s) from '{logicalName}' in '{environment}' ({environmentHost})?{filter}{partitionNote}\n" +
                    $"{executionModeLine}\n" +
                    $"Dataverse cascade rules and delete plugins can delete or change related records outside this list.{bypassNote} Confirm only if you intend this deletion.{twoFactorNote}\n" +
                    $"Record IDs:\n{string.Join("\n", rows.Select(row => row.Id.ToString("D")))}";
                var confirmation = await InteractiveConfirmation.RequestAsync(askUser, message, ConfirmationField,
                    "Confirm deletion of the listed records", cancellationToken, connection.Context.BypassElicitation,
                    requiredTextField: requires2fa ? "confirmTableName" : null,
                    requiredTextTitle: requires2fa ? $"Type '{logicalName}' to confirm bulk deletion" : null,
                    expectedTextValue: requires2fa ? logicalName : null).ConfigureAwait(false);
                if (confirmation.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmation,
                        $"Bulk deleting {rows.Length} record(s) from '{logicalName}'",
                        new
                        {
                            environment,
                            environmentHost,
                            entityName = logicalName,
                            importSequenceNumber = sequence,
                            matched = rows.Length,
                            deleted = 0,
                            confirmationRequired = true
                        });

                confirmationGranted = true;
                cancellationToken.ThrowIfCancellationRequested();
                var reporter = McpProgressContext.Current;
                await reporter.ReportAsync(
                    0, batches.Length,
                    $"Deleting {rows.Length} record(s) from '{logicalName}' in {batches.Length} transaction batch(es)...",
                    force: true,
                    cancellationToken).ConfigureAwait(false);

                var results = new BatchResult[batches.Length];
                var completedBatches = 0;
                // Retain the result of requests already sent if this invocation is cancelled.
                await Parallel.ForEachAsync(Enumerable.Range(0, batches.Length),
                    new ParallelOptions { MaxDegreeOfParallelism = parallelism }, async (index, _) =>
                    {
                        results[index] = await ExecuteBatchAsync(connection, logicalName, batches[index], index + 1,
                            parallelism > 1, bypass, isElastic, cancellationToken).ConfigureAwait(false);
                        var done = Interlocked.Increment(ref completedBatches);
                        await reporter.ReportAsync(
                            done, batches.Length,
                            $"Deleted batch {done}/{batches.Length} from '{logicalName}'...",
                            force: done == batches.Length,
                            cancellationToken).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                var deleted = results.Sum(batchResult => batchResult.deleted);
                var summary = $"Dataverse confirmed deletion of {deleted} of {rows.Length} direct record(s) from '{logicalName}'.";
                if (deleted == rows.Length)
                    return Report("deleted", deleted, summary, results);
                return Report(deleted == 0 ? "failed" : "partial", deleted,
                    summary + " Check batch outcomes before retrying. Each successful batch is committed independently.", results);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static async Task<BatchResult> ExecuteBatchAsync(ConnectionBundle connection, string logicalName, DeleteTarget[] rows,
            int batchNumber, bool cloneClient, bool bypassCustomLogic, bool isElastic, CancellationToken cancellationToken)
        {
            var ids = rows.Select(row => row.Id).ToArray();
            DateTimeOffset? startedAt = null;
            BatchResult Outcome(string status, int deleted = 0, string? error = null) =>
                new(batchNumber, status, ids, deleted, startedAt, DateTimeOffset.UtcNow, error);
            if (cancellationToken.IsCancellationRequested)
                return Outcome("not_started", error: "The caller cancelled before dispatch.");

            OrganizationRequest request;
            if (isElastic)
            {
                var targets = new EntityReferenceCollection();
                foreach (var row in rows)
                {
                    var reference = new EntityReference(logicalName, row.Id);
                    if (!string.IsNullOrWhiteSpace(row.PartitionId))
                        reference.KeyAttributes["partitionid"] = row.PartitionId;
                    targets.Add(reference);
                }
                request = new OrganizationRequest("DeleteMultiple")
                {
                    Parameters =
                    {
                        ["Targets"] = targets
                    }
                };
                if (bypassCustomLogic)
                    request.Parameters["BypassBusinessLogicExecution"] = "CustomSync,CustomAsync";
            }
            else
            {
                var requests = new OrganizationRequestCollection();
                foreach (var row in rows)
                {
                    var deleteRequest = new DeleteRequest
                    {
                        Target = new EntityReference(logicalName, row.Id) { RowVersion = row.Version },
                        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
                    };
                    if (bypassCustomLogic)
                        deleteRequest.Parameters["BypassBusinessLogicExecution"] = "CustomSync,CustomAsync";
                    requests.Add(deleteRequest);
                }
                request = new ExecuteTransactionRequest { Requests = requests, ReturnResponses = false };
            }
            try
            {
                var serviceClient = connection.Client;
                using var ownedWorker = cloneClient ? serviceClient?.Clone() : null;
                if (ownedWorker != null && serviceClient != null)
                    ownedWorker.CallerId = serviceClient.CallerId;
                if (cancellationToken.IsCancellationRequested)
                    return Outcome("not_started", error: "The caller cancelled before dispatch.");

                startedAt = DateTimeOffset.UtcNow;
                var worker = ownedWorker ?? connection.OrgServiceAsync;
                if (worker != null)
                    await DataverseMutationExecutor.ExecuteAsync(connection.Context, worker, request, CancellationToken.None).ConfigureAwait(false);
                else
                    DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, request);
                return Outcome("deleted", rows.Length);
            }
            catch (FaultException<OrganizationServiceFault> ex) when (ex.Detail is ExecuteTransactionFault fault)
            {
                var failedId = fault.FaultedRequestIndex >= 0 && fault.FaultedRequestIndex < rows.Length
                    ? rows[fault.FaultedRequestIndex].Id.ToString("D") : "unknown";
                return Outcome("rolled_back", error: $"Dataverse rolled back the bulk delete transaction. Failing record: {failedId}. {fault.Message}");
            }
            catch (Exception)
            {
                return startedAt.HasValue
                    ? Outcome("outcome_unknown", error: "Dataverse did not confirm the bulk delete outcome. Check the listed records before retrying.")
                    : Outcome("not_started", error: "The Dataverse worker could not be initialized.");
            }
        }

        private sealed record DeleteTarget(Guid Id, string? Name, string? Version, string? PartitionId = null);
        private sealed record BatchResult(int batchNumber, string status, Guid[] recordIds, int deleted,
            DateTimeOffset? startedAtUtc, DateTimeOffset completedAtUtc, string? error);
    }
}
