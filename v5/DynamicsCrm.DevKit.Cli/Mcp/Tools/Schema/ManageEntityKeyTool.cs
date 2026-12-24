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
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    internal static class ManageEntityKeyTool
    {
        private static readonly Regex SchemaNamePattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);

        private static readonly HashSet<AttributeTypeCode> AllowedKeyAttributeTypes =
        [
            AttributeTypeCode.String,
            AttributeTypeCode.Integer,
            AttributeTypeCode.BigInt,
            AttributeTypeCode.Decimal,
            AttributeTypeCode.DateTime,
            AttributeTypeCode.Lookup,
            AttributeTypeCode.Customer,
            AttributeTypeCode.Owner,
            AttributeTypeCode.Picklist,
            AttributeTypeCode.State,
            AttributeTypeCode.Status,
            AttributeTypeCode.Uniqueidentifier
        ];

        private const int EntityKeyComponentType = 14;
        private const int FallbackLcid = 1033;
        private const int DefaultTimeoutSeconds = 60;
        private const int MinTimeoutSeconds = 1;
        private const int MaxTimeoutSeconds = 600;
        private const int DefaultPollIntervalMs = 2000;
        private const int MinPollIntervalMs = 100;
        private const int MaxPollIntervalMs = 60000;

        private static int? _waitScalePercentOverride;

        /// <summary>
        /// Scales index-polling delays. Defaults to <see cref="MetadataOperationWaitHelper.WaitScalePercent"/>
        /// (100 in production, 0 in unit tests via TestAssemblyInit). Tests may also set this directly.
        /// </summary>
        internal static int WaitScalePercent
        {
            get => _waitScalePercentOverride ?? MetadataOperationWaitHelper.WaitScalePercent;
            set => _waitScalePercentOverride = value;
        }

        internal static void ResetWaitScalePercent() => _waitScalePercentOverride = null;

        private readonly record struct BackupLocalizedLabel(int Lcid, string Label);

        private sealed class WaitForIndexResult
        {
            public Guid? MetadataId { get; init; }
            public string IndexStatus { get; init; } = EntityKeyIndexStatus.Pending.ToString();
            public bool TimedOut { get; init; }
            public bool Cancelled { get; init; }
            public int Polls { get; init; }
            public Guid? AsyncJobId { get; init; }
            public string? IndexingError { get; init; }
        }

        internal static CallToolResult Run(
            ConnectionBundle connection,
            string action,
            string? entityName,
            string? keyName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, System.Threading.Tasks.Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser = null,
            Func<Task<string>>? resolveWorkspace = null) =>
            RunAsync(connection, action, entityName, keyName, solutionName, payload, cancellationToken, askUser, resolveWorkspace)
                .GetAwaiter().GetResult();

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            string? entityName,
            string? keyName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, System.Threading.Tasks.Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser = null,
            Func<Task<string>>? resolveWorkspace = null)
        {
            var normalizedAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
            if (normalizedAction is not ("list" or "detail" or "create" or "delete" or "reactivate" or "undo"))
                return McpToolResults.Error($"Invalid action '{action?.Trim()}' for resource 'key'.",
                    "Valid actions: 'list' (default), 'detail', 'create', 'delete', 'reactivate', 'undo'.");

            if (normalizedAction == "undo")
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return await HandleUndoAsync(connection, entityName, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false);
                }
                catch (ArgumentException ex)
                {
                    return McpToolResults.Error(ex.Message, "Check payload types and retry.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.ThrowExceptionFriendly(ex);
                }
            }

            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for resource 'key'.");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resolvedEntity = DisplayNameFirstResolver.ResolveEntity(connection.OrgService, entityName.Trim(), "manage_schema(resource='key')");
                if (resolvedEntity.Status is ResolveStatus.Ambiguous or ResolveStatus.NotFound)
                    return McpToolResults.Error(resolvedEntity.Error);
                var entityLogical = resolvedEntity.IsSuccess ? resolvedEntity.Value.LogicalName : entityName.Trim().ToLowerInvariant();
                return normalizedAction switch
                {
                    "list" => HandleList(connection.OrgService, entityLogical),
                    "detail" => HandleDetail(connection.OrgService, entityLogical, keyName, payload),
                    "create" => await HandleCreateAsync(connection, entityLogical, keyName, solutionName, payload, cancellationToken).ConfigureAwait(false),
                    "delete" => await HandleDeleteAsync(connection, entityLogical, keyName, payload, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    _ => await HandleReactivateAsync(connection, entityLogical, keyName, payload, cancellationToken).ConfigureAwait(false)
                };
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check payload types and retry. Call read_instruction(name='docs://schema_tools_guide', section='key') for the key fields and examples.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(IOrganizationService orgService, string entityLogical)
        {
            var response = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = entityLogical,
                EntityFilters = EntityFilters.All,
                RetrieveAsIfPublished = true
            });
            var keys = (response.EntityMetadata?.Keys ?? Array.Empty<EntityKeyMetadata>())
                .OrderBy(k => k.LogicalName, StringComparer.OrdinalIgnoreCase)
                .Select(FormatKey)
                .ToArray();

            return McpToolResults.Success(
                $"Found {keys.Length} alternate key(s) on '{entityLogical}'.",
                new
                {
                    action = "list",
                    status = "success",
                    entityName = entityLogical,
                    totalCount = keys.Length,
                    keys
                });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string entityLogical, string? keyName, McpPayload payload)
        {
            var selector = !string.IsNullOrWhiteSpace(keyName) ? keyName.Trim() : payload.GetString("logical_name").Trim();
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("name is required for key detail.");

            var response = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = entityLogical,
                EntityFilters = EntityFilters.All,
                RetrieveAsIfPublished = true
            });
            var match = (response.EntityMetadata?.Keys ?? Array.Empty<EntityKeyMetadata>())
                .FirstOrDefault(k =>
                    string.Equals(k.LogicalName, selector, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(k.SchemaName, selector, StringComparison.OrdinalIgnoreCase));
            if (match == null)
                return McpToolResults.Error($"Alternate key '{selector}' was not found on '{entityLogical}'.");

            return McpToolResults.Success(
                $"Alternate key '{match.LogicalName}' on '{entityLogical}' ({match.EntityKeyIndexStatus}).",
                new
                {
                    action = "detail",
                    status = "success",
                    entityName = entityLogical,
                    key = FormatKey(match)
                });
        }

        private static async Task<CallToolResult> HandleCreateAsync(
            ConnectionBundle connection,
            string entityLogical,
            string? keyName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var displayName = payload.GetString("display_name");
            if (string.IsNullOrWhiteSpace(displayName))
                return McpToolResults.Error("payload.display_name is required for key create.");

            var rawAttrs = payload.GetStringArray("key_attributes");
            if (rawAttrs == null || rawAttrs.Length == 0 || rawAttrs.Length > 5)
                return McpToolResults.Error("payload.key_attributes must be an array of 1 to 5 distinct column logical names.");

            var keyAttributes = rawAttrs
                .Select(a => a?.Trim().ToLowerInvariant() ?? "")
                .Where(a => a.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (keyAttributes.Length != rawAttrs.Length)
                return McpToolResults.Error("payload.key_attributes must contain distinct non-empty column logical names.");

            if (!TryParseWaitOptions(payload, out var waitForIndex, out var timeoutSeconds, out var pollIntervalMs, out var waitOptError))
                return waitOptError!;

            var orgService = connection.OrgService;
            var (resolvedLcid, lcidError) = ResolveAndValidateLcid(orgService, payload);
            if (lcidError != null)
                return lcidError;

            string? resolvedPrefix = null;
            string? resolvedSolutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return McpToolResults.Error(sol.Error);
                resolvedPrefix = sol.Prefix;
                resolvedSolutionUniqueName = sol.UniqueName;
            }

            var entityResponse = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = entityLogical,
                EntityFilters = EntityFilters.Entity | EntityFilters.Attributes
            });
            var entityMeta = entityResponse.EntityMetadata;
            if (entityMeta == null)
                return McpToolResults.Error($"Table '{entityLogical}' was not found.");

            var attrMap = (entityMeta.Attributes ?? Array.Empty<AttributeMetadata>())
                .Where(a => !string.IsNullOrWhiteSpace(a.LogicalName))
                .ToDictionary(a => a.LogicalName, StringComparer.OrdinalIgnoreCase);

            foreach (var attrName in keyAttributes)
            {
                if (!attrMap.TryGetValue(attrName, out var attr))
                    return McpToolResults.Error($"Column '{attrName}' does not exist on table '{entityLogical}'.",
                        "Call inspect_metadata(resource='tables', name='...') to verify column logical names.");
                if (attr.AttributeType is not { } typeCode || !AllowedKeyAttributeTypes.Contains(typeCode))
                    return McpToolResults.Error(
                        $"Column '{attrName}' has type '{attr.AttributeType}', which cannot be used in a Dataverse Alternate Key.",
                        "Supported types: String, Integer, BigInt, Decimal, DateTime, Lookup, Picklist, Uniqueidentifier.");
            }

            var schemaName = payload.GetString("schema_name").Trim();
            var topLevelName = keyName?.Trim() ?? "";
            var payloadLogicalName = payload.GetString("logical_name").Trim();
            if (!string.IsNullOrWhiteSpace(topLevelName) && !string.IsNullOrWhiteSpace(payloadLogicalName) &&
                !string.Equals(topLevelName, payloadLogicalName, StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error($"name '{topLevelName}' does not match payload.logical_name '{payloadLogicalName}'.",
                    "Pass one explicit key name (prefer payload.schema_name or top-level name).");

            var logicalOverride = !string.IsNullOrWhiteSpace(topLevelName)
                ? topLevelName.ToLowerInvariant()
                : payloadLogicalName.ToLowerInvariant();
            var explicitNameProvided = !string.IsNullOrWhiteSpace(schemaName) || !string.IsNullOrWhiteSpace(logicalOverride);
            if (string.IsNullOrWhiteSpace(schemaName))
            {
                if (!string.IsNullOrWhiteSpace(logicalOverride))
                    schemaName = logicalOverride;
                else
                {
                    var stem = new string(displayName.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').ToArray());
                    if (string.IsNullOrWhiteSpace(stem)) stem = "AlternateKey";
                    schemaName = !string.IsNullOrWhiteSpace(resolvedPrefix)
                        ? $"{resolvedPrefix}_{stem}"
                        : $"new_{stem}";
                }
            }
            if (!SchemaNamePattern.IsMatch(schemaName))
                return McpToolResults.Error($"Invalid key schema_name '{schemaName}'.");

            if (explicitNameProvided && !string.IsNullOrWhiteSpace(resolvedPrefix))
            {
                var prefixWithUnderscore = $"{resolvedPrefix.TrimEnd('_')}_";
                if (!schemaName.StartsWith(prefixWithUnderscore, StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error(
                        $"Key schema_name '{schemaName}' must start with the publisher prefix '{prefixWithUnderscore}' (resolved from solution '{resolvedSolutionUniqueName}').",
                        $"Pass a prefixed name such as '{prefixWithUnderscore}my_key_name' in payload.schema_name or top-level name.");
            }

            var effectiveLogical = schemaName.ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(logicalOverride) && !string.Equals(logicalOverride, effectiveLogical, StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error($"logical_name '{logicalOverride}' must match lowercase schema_name '{effectiveLogical}'.");

            var existingKeys = entityMeta.Keys ?? Array.Empty<EntityKeyMetadata>();
            if (existingKeys.Any(k => string.Equals(k.LogicalName, effectiveLogical, StringComparison.OrdinalIgnoreCase)))
                return McpToolResults.Error($"Alternate key '{effectiveLogical}' already exists on '{entityLogical}'.");

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would create alternate key '{schemaName}' ({string.Join(" + ", keyAttributes)}) on '{entityLogical}'.",
                    new
                    {
                        action = "create",
                        status = "not_executed",
                        entityName = entityLogical,
                        schemaName,
                        logicalName = effectiveLogical,
                        displayName,
                        lcid = resolvedLcid,
                        keyAttributes,
                        solutionName = resolvedSolutionUniqueName,
                        waitForIndex,
                        timeoutSeconds
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            var keyMeta = new EntityKeyMetadata
            {
                SchemaName = schemaName,
                DisplayName = new Label(displayName, resolvedLcid),
                KeyAttributes = keyAttributes
            };
            var request = new CreateEntityKeyRequest
            {
                EntityName = entityLogical,
                EntityKey = keyMeta
            };
            if (!string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                request.SolutionUniqueName = resolvedSolutionUniqueName;

            var resp = (CreateEntityKeyResponse)DataverseMutationExecutor.Execute(connection.Context, orgService, request);
            if (!waitForIndex)
            {
                return McpToolResults.Success(
                    $"Created alternate key '{schemaName}' ({string.Join(" + ", keyAttributes)}) on '{entityLogical}'. Index creation runs asynchronously in Dataverse.",
                    new
                    {
                        action = "create",
                        status = "created",
                        entityName = entityLogical,
                        entityKeyId = resp.EntityKeyId,
                        schemaName,
                        logicalName = effectiveLogical,
                        displayName,
                        lcid = resolvedLcid,
                        keyAttributes,
                        solutionName = resolvedSolutionUniqueName
                    });
            }

            var waitResult = await WaitForKeyIndexAsync(
                orgService,
                entityLogical,
                effectiveLogical,
                resp.EntityKeyId,
                timeoutSeconds,
                pollIntervalMs,
                cancellationToken).ConfigureAwait(false);

            return BuildCreateWaitResult(
                entityLogical,
                resp.EntityKeyId,
                schemaName,
                effectiveLogical,
                displayName,
                resolvedLcid,
                keyAttributes,
                resolvedSolutionUniqueName,
                waitResult);
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle connection,
            string entityLogical,
            string? keyName,
            McpPayload payload,
            Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, System.Threading.Tasks.Task<ModelContextProtocol.Protocol.ElicitResult>>? askUser,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var selector = !string.IsNullOrWhiteSpace(keyName) ? keyName.Trim().ToLowerInvariant() : payload.GetString("logical_name").ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("name is required for key delete.");

            cancellationToken.ThrowIfCancellationRequested();
            var orgService = connection.OrgService;
            var entityResponse = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = entityLogical,
                EntityFilters = EntityFilters.All,
                RetrieveAsIfPublished = true
            });
            var match = (entityResponse.EntityMetadata?.Keys ?? Array.Empty<EntityKeyMetadata>())
                .FirstOrDefault(k => string.Equals(k.LogicalName, selector, StringComparison.OrdinalIgnoreCase));
            if (match == null)
                return McpToolResults.Error($"Alternate key '{selector}' was not found on '{entityLogical}'.");

            if (match.IsManaged == true)
                return McpToolResults.Error(
                    $"Managed alternate key '{match.LogicalName}' on '{entityLogical}' cannot be deleted.",
                    "Uninstall the managed solution that owns this alternate key instead.");

            if (match.EntityKeyIndexStatus == EntityKeyIndexStatus.InProgress)
                return McpToolResults.Error(
                    $"Alternate key '{match.LogicalName}' on '{entityLogical}' currently has index creation InProgress and cannot be deleted yet.",
                    "Wait for the async index job to finish (or check inspect_diagnostics(resource='system_jobs')), then retry.");

            if (match.MetadataId is Guid keyMetadataId && keyMetadataId != Guid.Empty)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var depCheck = McpDeletePipeline.CheckDependenciesForDelete(orgService, EntityKeyComponentType, keyMetadataId);
                if (depCheck.HasBlockers)
                    return McpDeletePipeline.BuildDependencyBlockedError(
                        $"Alternate key '{match.LogicalName}' on '{entityLogical}'",
                        depCheck);
            }

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would delete alternate key '{match.LogicalName}' ({string.Join(" + ", match.KeyAttributes ?? Array.Empty<string>())}) from '{entityLogical}'.",
                    new
                    {
                        action = "delete",
                        status = "not_executed",
                        entityName = entityLogical,
                        key = FormatKey(match)
                    });
            }

            var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser, connection.Context.BypassElicitation,
                $"Delete alternate key \"{match.LogicalName}\" ({string.Join(" + ", match.KeyAttributes ?? Array.Empty<string>())}) on \"{entityLogical}\" in {envName}?\n" +
                "Integrations using this key for upsert/lookup will fail. Backup saved automatically.",
                "confirmDeleteAlternateKey",
                "Yes, delete alternate key",
                $"Deleting alternate key '{match.LogicalName}' on '{entityLogical}'",
                cancelledResult: new { action = "delete", status = "not_confirmed", entityName = entityLogical, logicalName = match.LogicalName },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var localizedLabels = ExtractLocalizedLabels(match.DisplayName);
            var primaryDisplayName = match.DisplayName?.UserLocalizedLabel?.Label
                ?? localizedLabels.FirstOrDefault().Label;
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                envName,
                McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost),
                tool: "manage_schema",
                resource: "key",
                action: "delete",
                objectId: match.MetadataId ?? Guid.Empty,
                objectName: match.LogicalName,
                undoSupported: true,
                suffixWithExt: "delete.key.json",
                data: new
                {
                    action = "delete",
                    savedAtUtc = DateTimeOffset.UtcNow,
                    environment = envName,
                    entityName = entityLogical,
                    logicalName = match.LogicalName,
                    schemaName = match.SchemaName,
                    displayName = primaryDisplayName,
                    localizedLabels = localizedLabels.Select(l => new { lcid = l.Lcid, label = l.Label }).ToArray(),
                    keyAttributes = match.KeyAttributes,
                    metadataId = match.MetadataId,
                    indexStatus = match.EntityKeyIndexStatus.ToString()
                },
                entityLogical);

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 25, $"Deleting alternate key '{match.LogicalName}' on '{entityLogical}'...", cancellationToken).ConfigureAwait(false);
            using (reporter.StartHeartbeat($"Deleting alternate key '{match.LogicalName}'", 50, 100))
            {
                DataverseMutationExecutor.Execute(connection.Context, orgService, new DeleteEntityKeyRequest
                {
                    EntityLogicalName = entityLogical,
                    Name = match.LogicalName
                });
            }
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted alternate key '{match.LogicalName}' from '{entityLogical}'.", cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Deleted alternate key '{match.LogicalName}' from '{entityLogical}'. Schema snapshot saved to '{backupPath}'.",
                new
                {
                    action = "delete",
                    status = "deleted",
                    entityName = entityLogical,
                    logicalName = match.LogicalName,
                    backupPath
                });
        }

        private static async Task<CallToolResult> HandleUndoAsync(
            ConnectionBundle connection,
            string? requestedEntityName,
            string? solutionName,
            McpPayload payload,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var backupPathInput = payload.GetNullableString("backup_path");
            if (string.IsNullOrWhiteSpace(backupPathInput))
                return McpToolResults.Error("payload.backup_path is required for key undo.",
                    "Pass the .key.json backup path returned by a previous key delete.");

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var currentHost = McpUndoPipeline.ResolveHost(connection.OrgService, connection.EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                workspace,
                expectedResource: "key",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".key.json");
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var entityLogical = McpUndoPipeline.GetString(data, "entityName");
            if (string.IsNullOrWhiteSpace(entityLogical))
                entityLogical = requestedEntityName?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(entityLogical))
                return McpToolResults.Error($"Key backup '{loaded.ResolvedPath}' is missing 'entityName'.");

            if (!string.IsNullOrWhiteSpace(requestedEntityName) &&
                !string.Equals(entityLogical, requestedEntityName.Trim(), StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error($"Backup belongs to table '{entityLogical}', not '{requestedEntityName.Trim()}'.");

            var schemaName = McpUndoPipeline.GetString(data, "schemaName") ?? McpUndoPipeline.GetString(data, "logicalName");
            var logicalName = McpUndoPipeline.GetString(data, "logicalName") ?? schemaName?.ToLowerInvariant();
            var displayName = McpUndoPipeline.GetString(data, "displayName") ?? schemaName ?? logicalName ?? "Restored Key";
            var backupLabels = ReadBackupLocalizedLabels(data);
            var keyAttributes = new List<string>();
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "keyAttributes", out var attrsEl) &&
                attrsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in attrsEl.EnumerateArray())
                {
                    if (a.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(a.GetString()))
                        keyAttributes.Add(a.GetString()!);
                }
            }

            if (string.IsNullOrWhiteSpace(schemaName) || keyAttributes.Count == 0)
                return McpToolResults.Error($"Key backup '{loaded.ResolvedPath}' is missing schemaName or keyAttributes.");

            var hasExplicitLcid = payload.TryGetNode("lcid", out var undoLcidNode) && undoLcidNode != null;
            int? validatedExplicitLcid = null;
            if (hasExplicitLcid)
            {
                var (explicitLcid, lcidErr) = ResolveAndValidateLcid(connection.OrgService, payload);
                if (lcidErr != null)
                    return lcidErr;
                validatedExplicitLcid = explicitLcid;
            }

            Label restoredDisplayName;
            int resolvedLcid;
            if (backupLabels.Count > 0)
            {
                restoredDisplayName = new Label();
                foreach (var item in backupLabels)
                    restoredDisplayName.LocalizedLabels.Add(new LocalizedLabel(item.Label, item.Lcid));

                var chosen = validatedExplicitLcid.HasValue && backupLabels.Any(l => l.Lcid == validatedExplicitLcid.Value)
                    ? backupLabels.First(l => l.Lcid == validatedExplicitLcid.Value)
                    : backupLabels.FirstOrDefault(l => string.Equals(l.Label, displayName, StringComparison.Ordinal)) is { Lcid: > 0 } matched
                        ? matched
                        : backupLabels[0];

                restoredDisplayName.UserLocalizedLabel = new LocalizedLabel(chosen.Label, chosen.Lcid);
                resolvedLcid = chosen.Lcid;
            }
            else
            {
                if (validatedExplicitLcid.HasValue)
                {
                    resolvedLcid = validatedExplicitLcid.Value;
                }
                else
                {
                    var (fallbackLcid, lcidErr) = ResolveAndValidateLcid(connection.OrgService, payload);
                    if (lcidErr != null)
                        return lcidErr;
                    resolvedLcid = fallbackLcid;
                }
                restoredDisplayName = new Label(displayName, resolvedLcid);
            }

            var restoredLabelsPayload = ExtractLocalizedLabels(restoredDisplayName)
                .Select(l => new { lcid = l.Lcid, label = l.Label })
                .ToArray();

            string? resolvedSolutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(connection.OrgService, solutionName, requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return McpToolResults.Error(sol.Error);
                resolvedSolutionUniqueName = sol.UniqueName;
            }

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would UNDO delete (re-create) alternate key '{schemaName}' ({string.Join(" + ", keyAttributes)}) on '{entityLogical}' from '{loaded.ResolvedPath}'.",
                    new
                    {
                        action = "undo",
                        status = "not_executed",
                        entityName = entityLogical,
                        schemaName,
                        logicalName,
                        displayName,
                        lcid = resolvedLcid,
                        localizedLabels = restoredLabelsPayload,
                        keyAttributes,
                        solutionName = resolvedSolutionUniqueName,
                        restoredFromBackup = loaded.ResolvedPath
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var keyMeta = new EntityKeyMetadata
            {
                SchemaName = schemaName,
                DisplayName = restoredDisplayName,
                KeyAttributes = keyAttributes.ToArray()
            };
            var request = new CreateEntityKeyRequest
            {
                EntityName = entityLogical,
                EntityKey = keyMeta
            };
            if (!string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
                request.SolutionUniqueName = resolvedSolutionUniqueName;

            var resp = (CreateEntityKeyResponse)DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, request);
            return McpToolResults.Success(
                $"Undid delete — re-created alternate key '{schemaName}' ({string.Join(" + ", keyAttributes)}) on '{entityLogical}' from '{loaded.ResolvedPath}'. Index creation runs asynchronously in Dataverse.",
                new
                {
                    action = "undo",
                    status = "undone",
                    entityName = entityLogical,
                    entityKeyId = resp.EntityKeyId,
                    schemaName,
                    logicalName,
                    displayName,
                    lcid = resolvedLcid,
                    localizedLabels = restoredLabelsPayload,
                    keyAttributes,
                    solutionName = resolvedSolutionUniqueName,
                    restoredFromBackup = loaded.ResolvedPath
                });
        }

        private static async Task<CallToolResult> HandleReactivateAsync(
            ConnectionBundle connection,
            string entityLogical,
            string? keyName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var selector = !string.IsNullOrWhiteSpace(keyName) ? keyName.Trim().ToLowerInvariant() : payload.GetString("logical_name").ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("name is required for key reactivate.");

            if (!TryParseWaitOptions(payload, out var waitForIndex, out var timeoutSeconds, out var pollIntervalMs, out var waitOptError))
                return waitOptError!;

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would reactivate alternate key index '{selector}' on '{entityLogical}'.",
                    new
                    {
                        action = "reactivate",
                        status = "not_executed",
                        entityName = entityLogical,
                        logicalName = selector,
                        waitForIndex,
                        timeoutSeconds
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, new ReactivateEntityKeyRequest
            {
                EntityLogicalName = entityLogical,
                EntityKeyLogicalName = selector
            });

            if (!waitForIndex)
            {
                return McpToolResults.Success(
                    $"Submitted reactivation for alternate key '{selector}' on '{entityLogical}'.",
                    new
                    {
                        action = "reactivate",
                        status = "reactivated",
                        entityName = entityLogical,
                        logicalName = selector
                    });
            }

            var waitResult = await WaitForKeyIndexAsync(
                connection.OrgService,
                entityLogical,
                selector,
                expectedKeyId: null,
                timeoutSeconds,
                pollIntervalMs,
                cancellationToken).ConfigureAwait(false);

            return BuildReactivateWaitResult(entityLogical, selector, waitResult);
        }

        private static (int Lcid, CallToolResult? Error) ResolveAndValidateLcid(IOrganizationService orgService, McpPayload payload)
        {
            var hasExplicit = payload.TryGetNode("lcid", out var node) && node != null;
            int? explicitLcid = null;
            if (hasExplicit)
            {
                var parsed = payload.GetInt("lcid", 0);
                if (parsed <= 0)
                    return (0, McpToolResults.Error("payload.lcid must be a positive integer (e.g., 1033, 1066)."));
                explicitLcid = parsed;
            }

            var provisioned = TryGetProvisionedLanguages(orgService);
            if (explicitLcid.HasValue)
            {
                if (provisioned != null)
                {
                    if (!provisioned.Contains(explicitLcid.Value))
                    {
                        var enabledText = provisioned.Length > 0
                            ? $"Enabled language LCIDs: {string.Join(", ", provisioned)}."
                            : "No provisioned languages were reported by the organization.";
                        return (0, McpToolResults.Error(
                            $"Language LCID {explicitLcid.Value} is not enabled/provisioned in this Dataverse organization.",
                            $"{enabledText} Enable the language in Dataverse or choose a provisioned LCID."));
                    }
                }
                return (explicitLcid.Value, null);
            }

            if (provisioned is { Length: > 0 })
                return (provisioned[0], null);

            return (FallbackLcid, null);
        }

        private static int[]? TryGetProvisionedLanguages(IOrganizationService orgService)
        {
            try
            {
                var response = orgService.Execute(new RetrieveProvisionedLanguagesRequest());
                if (response is RetrieveProvisionedLanguagesResponse langResp)
                    return langResp.RetrieveProvisionedLanguages ?? Array.Empty<int>();
            }
            catch
            {
                // Some unit-test fakes or restricted environments do not implement RetrieveProvisionedLanguagesRequest.
            }
            return null;
        }

        private static bool TryParseWaitOptions(
            McpPayload payload,
            out bool waitForIndex,
            out int timeoutSeconds,
            out int pollIntervalMs,
            out CallToolResult? error)
        {
            waitForIndex = payload.GetBool("wait_for_index", false);
            timeoutSeconds = payload.GetInt("timeout_seconds", DefaultTimeoutSeconds);
            pollIntervalMs = payload.GetInt("poll_interval_ms", DefaultPollIntervalMs);
            error = null;

            if (timeoutSeconds < MinTimeoutSeconds || timeoutSeconds > MaxTimeoutSeconds)
            {
                error = McpToolResults.Error(
                    $"payload.timeout_seconds must be between {MinTimeoutSeconds} and {MaxTimeoutSeconds} (got {timeoutSeconds}).");
                return false;
            }

            if (pollIntervalMs < MinPollIntervalMs || pollIntervalMs > MaxPollIntervalMs)
            {
                error = McpToolResults.Error(
                    $"payload.poll_interval_ms must be between {MinPollIntervalMs} and {MaxPollIntervalMs} (got {pollIntervalMs}).");
                return false;
            }

            return true;
        }

        private static async Task<WaitForIndexResult> WaitForKeyIndexAsync(
            IOrganizationService orgService,
            string entityLogical,
            string keyLogicalName,
            Guid? expectedKeyId,
            int timeoutSeconds,
            int pollIntervalMs,
            CancellationToken cancellationToken)
        {
            var scale = Math.Max(0, WaitScalePercent);
            var scaledDelayMs = (int)Math.Round(pollIntervalMs * (scale / 100.0), MidpointRounding.AwayFromZero);
            var maxPolls = Math.Max(1, (int)Math.Ceiling((timeoutSeconds * 1000.0) / pollIntervalMs));
            var deadline = TimeSpan.FromSeconds(timeoutSeconds);
            var sw = Stopwatch.StartNew();

            var polls = 0;
            Guid? lastMetadataId = expectedKeyId is Guid eid && eid != Guid.Empty ? eid : null;
            Guid? lastAsyncJobId = null;
            var lastStatus = EntityKeyIndexStatus.Pending;

            while (polls < maxPolls)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return new WaitForIndexResult
                    {
                        MetadataId = lastMetadataId,
                        IndexStatus = lastStatus.ToString(),
                        TimedOut = false,
                        Cancelled = true,
                        Polls = polls,
                        AsyncJobId = lastAsyncJobId
                    };
                }

                polls++;
                EntityKeyMetadata? keyMeta;
                try
                {
                    keyMeta = TryRetrieveKeyMetadata(orgService, entityLogical, keyLogicalName, lastMetadataId);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return new WaitForIndexResult
                    {
                        MetadataId = lastMetadataId,
                        IndexStatus = lastStatus.ToString(),
                        TimedOut = false,
                        Cancelled = true,
                        Polls = polls,
                        AsyncJobId = lastAsyncJobId
                    };
                }

                if (keyMeta != null)
                {
                    if (lastMetadataId == null && keyMeta.MetadataId is Guid mid && mid != Guid.Empty)
                        lastMetadataId = mid;
                    if (keyMeta.AsyncJob != null && keyMeta.AsyncJob.Id != Guid.Empty)
                        lastAsyncJobId = keyMeta.AsyncJob.Id;
                    lastStatus = keyMeta.EntityKeyIndexStatus;

                    if (lastStatus == EntityKeyIndexStatus.Active)
                    {
                        return new WaitForIndexResult
                        {
                            MetadataId = lastMetadataId,
                            IndexStatus = EntityKeyIndexStatus.Active.ToString(),
                            TimedOut = false,
                            Cancelled = false,
                            Polls = polls,
                            AsyncJobId = lastAsyncJobId
                        };
                    }

                    if (lastStatus == EntityKeyIndexStatus.Failed)
                    {
                        var indexingError = TryReadAsyncJobError(orgService, lastAsyncJobId);
                        return new WaitForIndexResult
                        {
                            MetadataId = lastMetadataId,
                            IndexStatus = EntityKeyIndexStatus.Failed.ToString(),
                            TimedOut = false,
                            Cancelled = false,
                            Polls = polls,
                            AsyncJobId = lastAsyncJobId,
                            IndexingError = indexingError
                        };
                    }
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    return new WaitForIndexResult
                    {
                        MetadataId = lastMetadataId,
                        IndexStatus = lastStatus.ToString(),
                        TimedOut = false,
                        Cancelled = true,
                        Polls = polls,
                        AsyncJobId = lastAsyncJobId
                    };
                }

                if (polls >= maxPolls)
                    break;

                if (scaledDelayMs > 0)
                {
                    if (sw.Elapsed >= deadline)
                        break;

                    var remainingMs = (int)Math.Max(1, (deadline - sw.Elapsed).TotalMilliseconds);
                    var delayMs = Math.Min(scaledDelayMs, remainingMs);
                    try
                    {
                        await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return new WaitForIndexResult
                        {
                            MetadataId = lastMetadataId,
                            IndexStatus = lastStatus.ToString(),
                            TimedOut = false,
                            Cancelled = true,
                            Polls = polls,
                            AsyncJobId = lastAsyncJobId
                        };
                    }

                    if (sw.Elapsed >= deadline)
                        break;
                }
            }

            return new WaitForIndexResult
            {
                MetadataId = lastMetadataId,
                IndexStatus = lastStatus.ToString(),
                TimedOut = true,
                Cancelled = false,
                Polls = polls,
                AsyncJobId = lastAsyncJobId
            };
        }

        private static EntityKeyMetadata? TryRetrieveKeyMetadata(
            IOrganizationService orgService,
            string entityLogical,
            string keyLogicalName,
            Guid? expectedKeyId)
        {
            try
            {
                var req = new RetrieveEntityKeyRequest
                {
                    EntityLogicalName = entityLogical,
                    LogicalName = keyLogicalName,
                    MetadataId = expectedKeyId ?? Guid.Empty,
                    RetrieveAsIfPublished = true
                };
                if (orgService.Execute(req) is RetrieveEntityKeyResponse keyResp && keyResp.EntityKeyMetadata != null)
                {
                    if (expectedKeyId is Guid eid && eid != Guid.Empty &&
                        keyResp.EntityKeyMetadata.MetadataId is Guid actualId && actualId != Guid.Empty &&
                        actualId != eid)
                    {
                        return null;
                    }
                    return keyResp.EntityKeyMetadata;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Fall back to RetrieveEntityRequest if RetrieveEntityKeyRequest is unavailable in a mock or transient state.
            }

            try
            {
                var entResp = orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityLogical,
                    EntityFilters = EntityFilters.All,
                    RetrieveAsIfPublished = true
                }) as RetrieveEntityResponse;
                var keys = entResp?.EntityMetadata?.Keys ?? Array.Empty<EntityKeyMetadata>();
                if (expectedKeyId is Guid id && id != Guid.Empty)
                    return keys.FirstOrDefault(k => k.MetadataId == id);
                return keys.FirstOrDefault(k => string.Equals(k.LogicalName, keyLogicalName, StringComparison.OrdinalIgnoreCase));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return null;
            }
        }

        private static string? TryReadAsyncJobError(IOrganizationService orgService, Guid? asyncJobId)
        {
            if (asyncJobId is not Guid id || id == Guid.Empty)
                return null;

            try
            {
                var job = orgService.Retrieve("asyncoperation", id, new ColumnSet("friendlymessage", "message"));
                if (job == null)
                    return null;
                var friendly = job.GetAttributeValue<string>("friendlymessage");
                if (!string.IsNullOrWhiteSpace(friendly))
                    return friendly;
                var message = job.GetAttributeValue<string>("message");
                return string.IsNullOrWhiteSpace(message) ? null : message;
            }
            catch
            {
                return null;
            }
        }

        private static CallToolResult BuildCreateWaitResult(
            string entityLogical,
            Guid createdKeyId,
            string schemaName,
            string effectiveLogical,
            string displayName,
            int resolvedLcid,
            string[] keyAttributes,
            string? resolvedSolutionUniqueName,
            WaitForIndexResult wait)
        {
            var effectiveId = wait.MetadataId ?? createdKeyId;
            if (wait.IndexStatus == EntityKeyIndexStatus.Active.ToString())
            {
                return McpToolResults.Success(
                    $"Created alternate key '{schemaName}' ({string.Join(" + ", keyAttributes)}) on '{entityLogical}' and index is Active after {wait.Polls} poll(s).",
                    new
                    {
                        action = "create",
                        status = "created",
                        entityName = entityLogical,
                        entityKeyId = effectiveId,
                        metadataId = effectiveId,
                        schemaName,
                        logicalName = effectiveLogical,
                        displayName,
                        lcid = resolvedLcid,
                        keyAttributes,
                        solutionName = resolvedSolutionUniqueName,
                        indexStatus = wait.IndexStatus,
                        timedOut = false,
                        cancelled = false,
                        polls = wait.Polls,
                        asyncJobId = wait.AsyncJobId,
                        indexingError = wait.IndexingError
                    });
            }

            if (wait.IndexStatus == EntityKeyIndexStatus.Failed.ToString())
            {
                var errSuffix = string.IsNullOrWhiteSpace(wait.IndexingError) ? "" : $" Reason: {wait.IndexingError}";
                return McpToolResults.Partial(
                    $"Created alternate key '{schemaName}' on '{entityLogical}', but index creation Failed.{errSuffix}",
                    new
                    {
                        action = "create",
                        status = "index_failed",
                        entityName = entityLogical,
                        entityKeyId = effectiveId,
                        metadataId = effectiveId,
                        schemaName,
                        logicalName = effectiveLogical,
                        displayName,
                        lcid = resolvedLcid,
                        keyAttributes,
                        solutionName = resolvedSolutionUniqueName,
                        indexStatus = wait.IndexStatus,
                        timedOut = false,
                        cancelled = false,
                        polls = wait.Polls,
                        asyncJobId = wait.AsyncJobId,
                        indexingError = wait.IndexingError
                    });
            }

            if (wait.Cancelled)
            {
                return McpToolResults.Success(
                    $"Created alternate key '{schemaName}' on '{entityLogical}', but waiting for index was cancelled (last status: {wait.IndexStatus}).",
                    new
                    {
                        action = "create",
                        status = "wait_cancelled",
                        entityName = entityLogical,
                        entityKeyId = effectiveId,
                        metadataId = effectiveId,
                        schemaName,
                        logicalName = effectiveLogical,
                        displayName,
                        lcid = resolvedLcid,
                        keyAttributes,
                        solutionName = resolvedSolutionUniqueName,
                        indexStatus = wait.IndexStatus,
                        timedOut = false,
                        cancelled = true,
                        polls = wait.Polls,
                        asyncJobId = wait.AsyncJobId,
                        indexingError = wait.IndexingError
                    },
                    hint: $"The key was not re-created. Check its current status with manage_schema(resource='key', action='detail', entity_name='{entityLogical}', name='{effectiveLogical}').");
            }

            return McpToolResults.Success(
                $"Created alternate key '{schemaName}' on '{entityLogical}', but index did not complete before timeout (status: {wait.IndexStatus} after {wait.Polls} poll(s)).",
                new
                {
                    action = "create",
                    status = "timed_out",
                    entityName = entityLogical,
                    entityKeyId = effectiveId,
                    metadataId = effectiveId,
                    schemaName,
                    logicalName = effectiveLogical,
                    displayName,
                    lcid = resolvedLcid,
                    keyAttributes,
                    solutionName = resolvedSolutionUniqueName,
                    indexStatus = wait.IndexStatus,
                    timedOut = true,
                    cancelled = false,
                    polls = wait.Polls,
                    asyncJobId = wait.AsyncJobId,
                    indexingError = wait.IndexingError
                },
                hint: $"Do not re-create the key. Check its status later with manage_schema(resource='key', action='detail', entity_name='{entityLogical}', name='{effectiveLogical}').");
        }

        private static CallToolResult BuildReactivateWaitResult(
            string entityLogical,
            string selector,
            WaitForIndexResult wait)
        {
            if (wait.IndexStatus == EntityKeyIndexStatus.Active.ToString())
            {
                return McpToolResults.Success(
                    $"Reactivated alternate key '{selector}' on '{entityLogical}' and index is Active after {wait.Polls} poll(s).",
                    new
                    {
                        action = "reactivate",
                        status = "reactivated",
                        entityName = entityLogical,
                        entityKeyId = wait.MetadataId,
                        metadataId = wait.MetadataId,
                        logicalName = selector,
                        indexStatus = wait.IndexStatus,
                        timedOut = false,
                        cancelled = false,
                        polls = wait.Polls,
                        asyncJobId = wait.AsyncJobId,
                        indexingError = wait.IndexingError
                    });
            }

            if (wait.IndexStatus == EntityKeyIndexStatus.Failed.ToString())
            {
                var errSuffix = string.IsNullOrWhiteSpace(wait.IndexingError) ? "" : $" Reason: {wait.IndexingError}";
                return McpToolResults.Partial(
                    $"Reactivated alternate key '{selector}' on '{entityLogical}', but index creation Failed.{errSuffix}",
                    new
                    {
                        action = "reactivate",
                        status = "index_failed",
                        entityName = entityLogical,
                        entityKeyId = wait.MetadataId,
                        metadataId = wait.MetadataId,
                        logicalName = selector,
                        indexStatus = wait.IndexStatus,
                        timedOut = false,
                        cancelled = false,
                        polls = wait.Polls,
                        asyncJobId = wait.AsyncJobId,
                        indexingError = wait.IndexingError
                    });
            }

            if (wait.Cancelled)
            {
                return McpToolResults.Success(
                    $"Submitted reactivation for alternate key '{selector}' on '{entityLogical}', but waiting for index was cancelled (last status: {wait.IndexStatus}).",
                    new
                    {
                        action = "reactivate",
                        status = "wait_cancelled",
                        entityName = entityLogical,
                        entityKeyId = wait.MetadataId,
                        metadataId = wait.MetadataId,
                        logicalName = selector,
                        indexStatus = wait.IndexStatus,
                        timedOut = false,
                        cancelled = true,
                        polls = wait.Polls,
                        asyncJobId = wait.AsyncJobId,
                        indexingError = wait.IndexingError
                    },
                    hint: $"Check its current status with manage_schema(resource='key', action='detail', entity_name='{entityLogical}', name='{selector}').");
            }

            return McpToolResults.Success(
                $"Submitted reactivation for alternate key '{selector}' on '{entityLogical}', but index did not complete before timeout (status: {wait.IndexStatus} after {wait.Polls} poll(s)).",
                new
                {
                    action = "reactivate",
                    status = "timed_out",
                    entityName = entityLogical,
                    entityKeyId = wait.MetadataId,
                    metadataId = wait.MetadataId,
                    logicalName = selector,
                    indexStatus = wait.IndexStatus,
                    timedOut = true,
                    cancelled = false,
                    polls = wait.Polls,
                    asyncJobId = wait.AsyncJobId,
                    indexingError = wait.IndexingError
                },
                hint: $"Do not re-create the key. Check its status later with manage_schema(resource='key', action='detail', entity_name='{entityLogical}', name='{selector}').");
        }

        private static List<BackupLocalizedLabel> ExtractLocalizedLabels(Label? label)
        {
            var result = new List<BackupLocalizedLabel>();
            if (label == null)
                return result;

            var seen = new HashSet<int>();
            if (label.LocalizedLabels != null)
            {
                foreach (var loc in label.LocalizedLabels)
                {
                    if (loc == null || loc.LanguageCode <= 0 || string.IsNullOrWhiteSpace(loc.Label))
                        continue;
                    if (seen.Add(loc.LanguageCode))
                        result.Add(new BackupLocalizedLabel(loc.LanguageCode, loc.Label));
                }
            }

            if (label.UserLocalizedLabel != null &&
                label.UserLocalizedLabel.LanguageCode > 0 &&
                !string.IsNullOrWhiteSpace(label.UserLocalizedLabel.Label) &&
                seen.Add(label.UserLocalizedLabel.LanguageCode))
            {
                result.Add(new BackupLocalizedLabel(label.UserLocalizedLabel.LanguageCode, label.UserLocalizedLabel.Label));
            }

            return result;
        }

        private static List<BackupLocalizedLabel> ReadBackupLocalizedLabels(JsonElement data)
        {
            var result = new List<BackupLocalizedLabel>();
            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "localizedLabels", out var labelsEl) ||
                labelsEl.ValueKind != JsonValueKind.Array)
                return result;

            var seen = new HashSet<int>();
            foreach (var item in labelsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                if (!McpUndoPipeline.TryGetPropertyIgnoreCase(item, "lcid", out var lcidEl) ||
                    lcidEl.ValueKind != JsonValueKind.Number ||
                    !lcidEl.TryGetInt32(out var lcid) ||
                    lcid <= 0)
                    continue;
                var labelText = McpUndoPipeline.GetString(item, "label");
                if (string.IsNullOrWhiteSpace(labelText))
                    continue;
                if (seen.Add(lcid))
                    result.Add(new BackupLocalizedLabel(lcid, labelText));
            }

            return result;
        }

        private static object FormatKey(EntityKeyMetadata key) => new
        {
            metadataId = key.MetadataId,
            logicalName = key.LogicalName,
            schemaName = key.SchemaName,
            displayName = key.DisplayName?.UserLocalizedLabel?.Label,
            keyAttributes = key.KeyAttributes ?? Array.Empty<string>(),
            indexStatus = key.EntityKeyIndexStatus.ToString(),
            asyncJobId = key.AsyncJob?.Id,
            isManaged = key.IsManaged
        };
    }
}
