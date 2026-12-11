#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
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
                    "create" => HandleCreate(connection, entityLogical, keyName, solutionName, payload),
                    "delete" => await HandleDeleteAsync(connection, entityLogical, keyName, payload, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    _ => HandleReactivate(connection, entityLogical, keyName, payload)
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
                return McpToolResults.Error("name (or payload.logical_name) is required for key detail.");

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

        private static CallToolResult HandleCreate(
            ConnectionBundle connection,
            string entityLogical,
            string? keyName,
            string? solutionName,
            McpPayload payload)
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

            var orgService = connection.OrgService;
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
                        keyAttributes,
                        solutionName = resolvedSolutionUniqueName
                    });
            }

            var keyMeta = new EntityKeyMetadata
            {
                SchemaName = schemaName,
                DisplayName = new Label(displayName, 1033),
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
                    keyAttributes,
                    solutionName = resolvedSolutionUniqueName
                });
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
                return McpToolResults.Error("name (or payload.logical_name) is required for key delete.");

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
                $"Permanently delete alternate key '{match.LogicalName}' ({string.Join(" + ", match.KeyAttributes ?? Array.Empty<string>())}) on table '{entityLogical}' in '{envName}'?\n" +
                "A schema snapshot backup will be saved first. Integrations relying on this alternate key for upsert/lookup will fail.",
                "confirmDeleteAlternateKey",
                $"Confirm permanent deletion of alternate key '{match.LogicalName}'",
                $"Deleting alternate key '{match.LogicalName}' on '{entityLogical}'",
                cancelledResult: new { action = "delete", status = "not_confirmed", entityName = entityLogical, logicalName = match.LogicalName },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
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
                    displayName = match.DisplayName?.UserLocalizedLabel?.Label,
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
            var keyAttributes = new List<string>();
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "keyAttributes", out var attrsEl) &&
                attrsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var a in attrsEl.EnumerateArray())
                {
                    if (a.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(a.GetString()))
                        keyAttributes.Add(a.GetString()!);
                }
            }

            if (string.IsNullOrWhiteSpace(schemaName) || keyAttributes.Count == 0)
                return McpToolResults.Error($"Key backup '{loaded.ResolvedPath}' is missing schemaName or keyAttributes.");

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
                    new { action = "undo", status = "not_executed", entityName = entityLogical, schemaName, logicalName, displayName, keyAttributes, solutionName = resolvedSolutionUniqueName, restoredFromBackup = loaded.ResolvedPath });

            cancellationToken.ThrowIfCancellationRequested();
            var keyMeta = new EntityKeyMetadata
            {
                SchemaName = schemaName,
                DisplayName = new Label(displayName, 1033),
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
                    keyAttributes,
                    solutionName = resolvedSolutionUniqueName,
                    restoredFromBackup = loaded.ResolvedPath
                });
        }

        private static CallToolResult HandleReactivate(ConnectionBundle connection, string entityLogical, string? keyName, McpPayload payload)
        {
            var selector = !string.IsNullOrWhiteSpace(keyName) ? keyName.Trim().ToLowerInvariant() : payload.GetString("logical_name").ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("name (or payload.logical_name) is required for key reactivate.");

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
                        logicalName = selector
                    });
            }

            DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, new ReactivateEntityKeyRequest
            {
                EntityLogicalName = entityLogical,
                EntityKeyLogicalName = selector
            });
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
