#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// Redacts secrets, bearer/SAS tokens, credentials, and signed Power Automate trigger/callback URLs
    /// so cloud flow authoring, run control, and action I/O inspection never leak sensitive material.
    /// </summary>
    internal static class CloudFlowSecretRedactor
    {
        internal const string RedactedPlaceholder = "[REDACTED]";

        private static readonly Regex SignedUrlRegex = new(
            @"https?://[^\s""'<>]*?(?:logic\.azure\.com|api\.powerplatform\.com|api\.flow\.microsoft\.com|blob\.core\.windows\.net)[^\s""'<>]*",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex QuerySecretRegex = new(
            @"([?&](?:sig|sv|sp|se|sr|st|skt|ske|sks|skv|code|api-key|apikey|access_token|token|secret)=)[^&\s""'<>]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AuthHeaderRegex = new(
            @"\b(Bearer|Basic|SharedAccessSignature)\s+[A-Za-z0-9\-._~+/=]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly string[] SensitiveKeyFragments =
        [
            "secret", "token", "password", "passwd", "pwd", "authorization",
            "apikey", "api_key", "api-key", "x-api-key", "cookie", "sas",
            "signature", "sig", "connectionstring", "privatekey", "clientsecret",
            "accesskey", "authentication", "callbackurl", "triggerurl",
            "inputslink", "outputslink", "contentlink"
        ];

        internal static string RedactString(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            var result = SignedUrlRegex.Replace(text, RedactedPlaceholder);
            result = QuerySecretRegex.Replace(result, $"$1{RedactedPlaceholder}");
            result = AuthHeaderRegex.Replace(result, $"$1 {RedactedPlaceholder}");
            return result;
        }

        internal static bool IsSensitiveKey(string? key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return false;

            var normalized = key.Trim().ToLowerInvariant();
            foreach (var fragment in SensitiveKeyFragments)
            {
                if (normalized.Contains(fragment, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        internal static bool ContainsSensitivePattern(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            return SignedUrlRegex.IsMatch(value)
                || QuerySecretRegex.IsMatch(value)
                || AuthHeaderRegex.IsMatch(value);
        }

        internal static JsonNode? RedactJsonNode(JsonNode? node)
        {
            if (node == null)
                return null;

            if (node is JsonObject obj)
            {
                var sanitized = new JsonObject();
                foreach (var kvp in obj)
                {
                    if (IsSensitiveKey(kvp.Key))
                    {
                        sanitized[kvp.Key] = RedactedPlaceholder;
                    }
                    else
                    {
                        sanitized[kvp.Key] = RedactJsonNode(kvp.Value);
                    }
                }
                return sanitized;
            }

            if (node is JsonArray arr)
            {
                var sanitized = new JsonArray();
                foreach (var item in arr)
                    sanitized.Add(RedactJsonNode(item));
                return sanitized;
            }

            if (node is JsonValue val && val.TryGetValue<string>(out var str))
                return JsonValue.Create(RedactString(str));

            return node.DeepClone();
        }
    }

    /// <summary>
    /// Handles Cloud Flow (workflow category=5, type=1) authoring operations (L381.1):
    /// validate_definition, create_definition (Draft only), and update_definition (optimistic concurrency + backup + readback).
    /// </summary>
    internal static class CloudFlowAuthoringOperations
    {
        private const int CloudFlowCategory = 5;
        private const int DefinitionType = 1;
        private const int DraftState = 0;
        private const int ActivatedState = 1;
        private const int SuspendedState = 2;
        private const int DraftStatus = 1;
        private const int WorkflowComponentType = 29;

        internal const string LocalValidationDisclaimer =
            "Local structural and connection-reference validation does NOT prove the cloud flow will execute successfully at runtime or that connections are authorized.";

        public static readonly string[] PayloadKeys =
        [
            "clientdata",
            "definition_json",
            "description",
            "expected_version",
            "check_connection_references"
        ];

        private static readonly ColumnSet WorkflowReadColumns = new(
            "name", "uniquename", "category", "type", "ismanaged",
            "primaryentity", "statecode", "statuscode", "description",
            "versionnumber", "clientdata", "clientdataiscompressed");

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? id,
            string? name,
            string? solutionName,
            McpPayload payload,
            Func<Task<string?>>? resolveWorkspace = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(conn);
            ArgumentNullException.ThrowIfNull(payload);

            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            return normalizedAction switch
            {
                "validate_definition" => ValidateDefinition(conn, id, payload, cancellationToken),
                "create_definition" => CreateDefinition(conn, id, name, solutionName, payload, cancellationToken),
                "update_definition" => await UpdateDefinitionAsync(conn, id, name, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                _ => McpToolResults.Error(
                    $"Unsupported cloud flow authoring action '{action}'.",
                    "Valid cloud flow authoring actions: 'validate_definition', 'create_definition', 'update_definition'.")
            };
        }

        // ─────────────────────────────────────────────────────────────────────
        // L381.1 — validate_definition (read-only, 0 writes)
        // ─────────────────────────────────────────────────────────────────────

        private static CallToolResult ValidateDefinition(
            ConnectionBundle conn,
            string? id,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var clientData = GetClientDataInput(payload);
            var expectedVersion = payload.GetNullableString("expected_version");
            var checkConnectionReferences = payload.GetBool("check_connection_references", true);

            Guid? existingFlowId = null;
            string? existingName = null;
            string? currentVersion = null;

            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out var parsedId) || parsedId == Guid.Empty)
                    return McpToolResults.Error("id must be a non-empty cloud flow GUID.");

                existingFlowId = parsedId;
                var loaded = LoadCloudFlow(conn.OrgService, parsedId, "validate_definition");
                if (loaded.Error != null) return loaded.Error;

                var existing = loaded.Entity!;
                existingName = existing.GetAttributeValue<string>("name") ?? parsedId.ToString("D");
                currentVersion = GetRowVersion(existing);

                if (!string.IsNullOrWhiteSpace(expectedVersion) &&
                    !string.Equals(expectedVersion.Trim(), currentVersion, StringComparison.Ordinal))
                {
                    return McpToolResults.Error(
                        $"Version mismatch on cloud flow '{existingName}' ({parsedId:D}): expected '{expectedVersion.Trim()}', actual '{currentVersion ?? "unknown"}'.",
                        "Re-read the cloud flow definition before updating.",
                        new
                        {
                            resource = "flow",
                            action = "validate_definition",
                            valid = false,
                            status = "version_mismatch",
                            id = parsedId,
                            expectedVersion = expectedVersion.Trim(),
                            actualVersion = currentVersion,
                            localValidationOnly = true,
                            validationNote = LocalValidationDisclaimer,
                            secretsRedacted = true
                        });
                }

                if (string.IsNullOrWhiteSpace(clientData))
                {
                    if (existing.GetAttributeValue<bool>("clientdataiscompressed"))
                    {
                        return McpToolResults.Error(
                            $"Cloud flow '{existingName}' ({parsedId:D}) stores compressed clientdata which cannot be validated locally.",
                            details: new
                            {
                                resource = "flow",
                                action = "validate_definition",
                                valid = false,
                                status = "unsupported_compression",
                                id = parsedId,
                                localValidationOnly = true,
                                validationNote = LocalValidationDisclaimer,
                                secretsRedacted = true
                            });
                    }
                    clientData = existing.GetAttributeValue<string>("clientdata");
                }
            }

            if (string.IsNullOrWhiteSpace(clientData))
            {
                return McpToolResults.Error(
                    "flow 'validate_definition' requires payload.clientdata (or payload.definition_json), or id of an existing cloud flow.",
                    "Pass the cloud flow clientdata JSON in payload.clientdata.");
            }

            var validation = ValidateClientData(clientData, checkConnectionReferences ? conn.OrgService : null);
            if (!validation.IsValid)
            {
                return BuildValidationError("validate_definition", existingFlowId, validation);
            }

            return McpToolResults.Success(
                $"Cloud flow definition is structurally valid ({validation.TriggerCount} trigger(s), {validation.ActionCount} action(s), {validation.ConnectionReferenceLogicalNames.Count} connection reference(s)).",
                new
                {
                    resource = "flow",
                    action = "validate_definition",
                    valid = true,
                    status = "valid",
                    id = existingFlowId,
                    name = existingName,
                    currentVersion,
                    triggerCount = validation.TriggerCount,
                    actionCount = validation.ActionCount,
                    connectionReferences = validation.ConnectionReferenceLogicalNames,
                    connectionReferencesVerifiedInDataverse = validation.CheckedConnectionReferencesInDataverse,
                    sanitizedDefinition = validation.SanitizedDefinition,
                    localValidationOnly = true,
                    validationNote = LocalValidationDisclaimer,
                    secretsRedacted = true
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // L381.1 — create_definition (always Draft; never auto-activate)
        // ─────────────────────────────────────────────────────────────────────

        private static CallToolResult CreateDefinition(
            ConnectionBundle conn,
            string? id,
            string? name,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.IsNullOrWhiteSpace(id))
                return McpToolResults.Error("flow 'create_definition' does not accept id. Omit id and pass name with payload.clientdata.");

            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error(
                    "name is required for flow 'create_definition'.",
                    "Pass the new cloud flow display name in top-level name.");

            var clientData = GetClientDataInput(payload);
            if (string.IsNullOrWhiteSpace(clientData))
                return McpToolResults.Error(
                    "payload.clientdata (or payload.definition_json) is required for flow 'create_definition'.");

            var trimmedName = name.Trim();
            var description = payload.GetNullableString("description");
            var checkConnectionReferences = payload.GetBool("check_connection_references", true);

            var validation = ValidateClientData(clientData, checkConnectionReferences ? conn.OrgService : null);
            if (!validation.IsValid)
                return BuildValidationError("create_definition", null, validation);

            string? solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solRes = SolutionResolverHelper.Resolve(conn.OrgService, solutionName, requireUnmanaged: true);
                if (!solRes.IsSuccess)
                    return McpToolResults.Error(solRes.Error);
                solutionUniqueName = solRes.UniqueName;
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE cloud flow '{trimmedName}' in Draft state ({validation.TriggerCount} trigger(s), {validation.ActionCount} action(s)). Flow will NOT be auto-activated.",
                    new
                    {
                        resource = "flow",
                        action = "create_definition",
                        status = "not_executed",
                        name = trimmedName,
                        description,
                        category = CloudFlowCategory,
                        type = DefinitionType,
                        state = "draft",
                        statusCode = DraftStatus,
                        primaryEntity = "none",
                        autoActivated = false,
                        triggerCount = validation.TriggerCount,
                        actionCount = validation.ActionCount,
                        connectionReferences = validation.ConnectionReferenceLogicalNames,
                        sanitizedDefinition = validation.SanitizedDefinition,
                        solutionUniqueName,
                        secretsRedacted = true,
                        env = conn.EnvFolderName
                    });
            }

            var entity = new Entity("workflow")
            {
                ["name"] = trimmedName,
                ["category"] = new OptionSetValue(CloudFlowCategory),
                ["type"] = new OptionSetValue(DefinitionType),
                ["statecode"] = new OptionSetValue(DraftState),
                ["statuscode"] = new OptionSetValue(DraftStatus),
                ["primaryentity"] = "none",
                ["clientdata"] = clientData.Trim()
            };
            if (!string.IsNullOrWhiteSpace(description))
                entity["description"] = description;

            Guid createdId;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
                if (createdId == Guid.Empty)
                    return McpToolResults.Error($"Dataverse returned an empty workflow ID when creating cloud flow '{trimmedName}'.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to create cloud flow '{trimmedName}': {CloudFlowSecretRedactor.RedactString(ex.Message)}");
            }

            SolutionComponentCreateResult? solutionResult = null;
            if (!string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                solutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                    conn.Context, conn.OrgService, createdId, WorkflowComponentType, solutionUniqueName);
            }

            return ReadbackAfterCreate(conn, createdId, trimmedName, solutionResult);
        }

        private static CallToolResult ReadbackAfterCreate(
            ConnectionBundle conn,
            Guid createdId,
            string requestedName,
            SolutionComponentCreateResult? solutionResult)
        {
            try
            {
                var after = conn.OrgService.Retrieve("workflow", createdId, WorkflowReadColumns);
                var readCategory = Option(after, "category");
                var readType = Option(after, "type");
                var readState = Option(after, "statecode");
                var readStatus = Option(after, "statuscode");
                var readName = after.GetAttributeValue<string>("name") ?? requestedName;
                var readVersion = GetRowVersion(after);
                var readClientData = after.GetAttributeValue<string>("clientdata");
                var readCompressed = after.GetAttributeValue<bool>("clientdataiscompressed");
                var (defStatus, sanitizedDef) = CloudFlowDefinition.Read(readClientData, readCompressed);

                var mismatchReasons = new List<string>();
                if (readCategory != CloudFlowCategory)
                    mismatchReasons.Add($"category={readCategory?.ToString(CultureInfo.InvariantCulture) ?? "null"} (expected 5)");
                if (readType != DefinitionType)
                    mismatchReasons.Add($"type={readType?.ToString(CultureInfo.InvariantCulture) ?? "null"} (expected 1)");
                if (readState != DraftState)
                    mismatchReasons.Add($"statecode={readState?.ToString(CultureInfo.InvariantCulture) ?? "null"} (expected 0/draft)");
                if (string.IsNullOrWhiteSpace(readClientData))
                    mismatchReasons.Add("clientdata read back empty");

                var details = new
                {
                    resource = "flow",
                    action = "create_definition",
                    status = mismatchReasons.Count == 0 ? "created_draft" : "created_readback_mismatch",
                    id = createdId,
                    name = readName,
                    state = StateName(readState),
                    statusCode = readStatus,
                    autoActivated = false,
                    version = readVersion,
                    definitionStatus = defStatus,
                    sanitizedDefinition = sanitizedDef,
                    solutionUniqueName = solutionResult?.SolutionUniqueName,
                    addedToSolution = solutionResult?.IsAddToSolution,
                    solutionWarning = solutionResult?.AddToSolutionWarning,
                    readbackMismatches = mismatchReasons.Count > 0 ? mismatchReasons : null,
                    secretsRedacted = true,
                    env = conn.EnvFolderName
                };

                if (mismatchReasons.Count > 0)
                    return McpToolResults.Partial(
                        $"Created cloud flow '{readName}' ({createdId:D}), but readback verification found differences: {string.Join("; ", mismatchReasons)}.",
                        details);

                return McpToolResults.Success(
                    $"Created cloud flow '{readName}' ({createdId:D}) in Draft state and verified readback.",
                    details,
                    hint: $"Activate with manage_logic(resource='flow', action='activate', id='{createdId:D}') after verifying connection references.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Partial(
                    $"Created cloud flow '{requestedName}' ({createdId:D}), but readback verification failed: {CloudFlowSecretRedactor.RedactString(ex.Message)}",
                    new
                    {
                        resource = "flow",
                        action = "create_definition",
                        status = "created_readback_failed",
                        id = createdId,
                        name = requestedName,
                        autoActivated = false,
                        solutionUniqueName = solutionResult?.SolutionUniqueName,
                        addedToSolution = solutionResult?.IsAddToSolution,
                        solutionWarning = solutionResult?.AddToSolutionWarning,
                        secretsRedacted = true,
                        env = conn.EnvFolderName
                    });
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // L381.1 — update_definition (unmanaged only, expected_version, backup, patch-only, readback, no auto-activate)
        // ─────────────────────────────────────────────────────────────────────

        private static async Task<CallToolResult> UpdateDefinitionAsync(
            ConnectionBundle conn,
            string? id,
            string? name,
            string? solutionName,
            McpPayload payload,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Guid.TryParse(id?.Trim(), out var flowId) || flowId == Guid.Empty)
                return McpToolResults.Error(
                    "id must be a non-empty cloud flow GUID for 'update_definition'.",
                    "Use inspect_automation(resource='flows') to find the workflowid.");

            var clientData = GetClientDataInput(payload);
            var hasClientData = !string.IsNullOrWhiteSpace(clientData);
            var hasName = !string.IsNullOrWhiteSpace(name);
            var hasDescription = payload.HasKey("description");
            var description = hasDescription ? payload.GetNullableString("description") : null;
            var expectedVersion = payload.GetNullableString("expected_version");
            var checkConnectionReferences = payload.GetBool("check_connection_references", true);

            if (!hasClientData && !hasName && !hasDescription)
                return McpToolResults.Error(
                    "flow 'update_definition' requires at least one field to update (payload.clientdata / payload.definition_json, name, or payload.description).");

            var loaded = LoadCloudFlow(conn.OrgService, flowId, "update_definition");
            if (loaded.Error != null) return loaded.Error;
            var existing = loaded.Entity!;

            var existingName = existing.GetAttributeValue<string>("name") ?? flowId.ToString("D");
            var isManaged = existing.GetAttributeValue<bool?>("ismanaged");
            if (isManaged != false)
            {
                return McpToolResults.Error(
                    $"Cloud flow '{existingName}' ({flowId:D}) is managed (or ismanaged could not be verified as unmanaged) and cannot be updated.",
                    details: new
                    {
                        resource = "flow",
                        action = "update_definition",
                        status = "blocked_managed",
                        id = flowId,
                        name = existingName,
                        isManaged
                    });
            }

            var currentVersion = GetRowVersion(existing);
            if (!string.IsNullOrWhiteSpace(expectedVersion) &&
                !string.Equals(expectedVersion.Trim(), currentVersion, StringComparison.Ordinal))
            {
                return McpToolResults.Error(
                    $"Version mismatch on cloud flow '{existingName}' ({flowId:D}): expected '{expectedVersion.Trim()}', actual '{currentVersion ?? "unknown"}'.",
                    "Re-read the cloud flow definition before retrying update_definition.",
                    new
                    {
                        resource = "flow",
                        action = "update_definition",
                        status = "version_mismatch",
                        id = flowId,
                        name = existingName,
                        expectedVersion = expectedVersion.Trim(),
                        actualVersion = currentVersion
                    });
            }

            ClientDataValidationResult? validation = null;
            if (hasClientData)
            {
                validation = ValidateClientData(clientData!, checkConnectionReferences ? conn.OrgService : null);
                if (!validation.IsValid)
                    return BuildValidationError("update_definition", flowId, validation);
            }

            string? solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solRes = SolutionResolverHelper.Resolve(conn.OrgService, solutionName, requireUnmanaged: true);
                if (!solRes.IsSuccess)
                    return McpToolResults.Error(solRes.Error);
                solutionUniqueName = solRes.UniqueName;
            }

            var effectiveName = hasName ? name!.Trim() : existingName;
            var updatedFields = new List<string>();
            if (hasClientData) updatedFields.Add("clientdata");
            if (hasName) updatedFields.Add("name");
            if (hasDescription) updatedFields.Add("description");

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE cloud flow '{effectiveName}' ({flowId:D}) (fields: {string.Join(", ", updatedFields)}). Flow state will NOT be changed.",
                    new
                    {
                        resource = "flow",
                        action = "update_definition",
                        status = "not_executed",
                        id = flowId,
                        name = effectiveName,
                        state = StateName(Option(existing, "statecode")),
                        autoActivated = false,
                        currentVersion,
                        updatedFields,
                        sanitizedDefinition = validation?.SanitizedDefinition,
                        solutionUniqueName,
                        secretsRedacted = true,
                        env = conn.EnvFolderName
                    });
            }

            // Save backup of previous definition before writing
            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                conn.EnvFolderName,
                McpUndoPipeline.ResolveHost(conn.OrgService, conn.EnvironmentHost),
                tool: "manage_logic",
                resource: "flow",
                action: "update_definition",
                objectId: flowId,
                objectName: existingName,
                undoSupported: false,
                suffixWithExt: "update.flow.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    workflowId = flowId,
                    name = existingName,
                    uniqueName = existing.GetAttributeValue<string>("uniquename"),
                    stateCode = Option(existing, "statecode"),
                    statusCode = Option(existing, "statuscode"),
                    version = currentVersion,
                    description = existing.GetAttributeValue<string>("description"),
                    clientData = existing.GetAttributeValue<string>("clientdata")
                });

            // Patch only requested fields; never mutate statecode/statuscode
            var target = new Entity("workflow", flowId);
            if (hasClientData)
                target["clientdata"] = clientData!.Trim();
            if (hasName)
                target["name"] = effectiveName;
            if (hasDescription)
                target["description"] = description ?? "";

            var updateRequest = new UpdateRequest { Target = target };
            if (!string.IsNullOrWhiteSpace(currentVersion))
            {
                target.RowVersion = currentVersion;
                updateRequest.ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, updateRequest);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to update cloud flow '{existingName}' ({flowId:D}): {CloudFlowSecretRedactor.RedactString(ex.Message)}",
                    "Re-read the cloud flow definition and retry with the current version.");
            }

            SolutionComponentCreateResult? solutionResult = null;
            if (!string.IsNullOrWhiteSpace(solutionUniqueName))
            {
                solutionResult = SolutionComponentCreateHelper.AddExistingComponent(
                    conn.Context, conn.OrgService, flowId, WorkflowComponentType, solutionUniqueName);
            }

            return ReadbackAfterUpdate(conn, flowId, effectiveName, currentVersion, updatedFields, backupPath, solutionResult);
        }

        private static CallToolResult ReadbackAfterUpdate(
            ConnectionBundle conn,
            Guid flowId,
            string requestedName,
            string? previousVersion,
            List<string> updatedFields,
            string backupPath,
            SolutionComponentCreateResult? solutionResult)
        {
            try
            {
                var after = conn.OrgService.Retrieve("workflow", flowId, WorkflowReadColumns);
                var readName = after.GetAttributeValue<string>("name") ?? requestedName;
                var readState = Option(after, "statecode");
                var readStatus = Option(after, "statuscode");
                var readVersion = GetRowVersion(after);
                var readClientData = after.GetAttributeValue<string>("clientdata");
                var readCompressed = after.GetAttributeValue<bool>("clientdataiscompressed");
                var (defStatus, sanitizedDef) = CloudFlowDefinition.Read(readClientData, readCompressed);

                return McpToolResults.Success(
                    $"Updated cloud flow '{readName}' ({flowId:D}) (fields: {string.Join(", ", updatedFields)}) and verified readback. Backup: {backupPath}",
                    new
                    {
                        resource = "flow",
                        action = "update_definition",
                        status = "updated",
                        id = flowId,
                        name = readName,
                        state = StateName(readState),
                        statusCode = readStatus,
                        autoActivated = false,
                        previousVersion,
                        version = readVersion,
                        updatedFields,
                        backupPath,
                        definitionStatus = defStatus,
                        sanitizedDefinition = sanitizedDef,
                        solutionUniqueName = solutionResult?.SolutionUniqueName,
                        addedToSolution = solutionResult?.IsAddToSolution,
                        solutionWarning = solutionResult?.AddToSolutionWarning,
                        secretsRedacted = true,
                        env = conn.EnvFolderName
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Partial(
                    $"Updated cloud flow '{requestedName}' ({flowId:D}), but readback verification failed: {CloudFlowSecretRedactor.RedactString(ex.Message)}",
                    new
                    {
                        resource = "flow",
                        action = "update_definition",
                        status = "updated_readback_failed",
                        id = flowId,
                        name = requestedName,
                        autoActivated = false,
                        previousVersion,
                        updatedFields,
                        backupPath,
                        solutionUniqueName = solutionResult?.SolutionUniqueName,
                        addedToSolution = solutionResult?.IsAddToSolution,
                        solutionWarning = solutionResult?.AddToSolutionWarning,
                        secretsRedacted = true,
                        env = conn.EnvFolderName
                    });
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Structural + ConnectionReference validation
        // ─────────────────────────────────────────────────────────────────────

        internal sealed class ClientDataValidationResult
        {
            public bool IsValid { get; init; }
            public string Status { get; init; } = "valid";
            public List<string> Errors { get; init; } = [];
            public int TriggerCount { get; init; }
            public int ActionCount { get; init; }
            public List<string> ConnectionReferenceLogicalNames { get; init; } = [];
            public List<string> MissingConnectionReferences { get; init; } = [];
            public bool CheckedConnectionReferencesInDataverse { get; init; }
            public JsonObject? SanitizedDefinition { get; init; }
        }

        internal static ClientDataValidationResult ValidateClientData(string clientData, IOrganizationService? orgService)
        {
            var errors = new List<string>();
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(clientData);
            }
            catch (JsonException)
            {
                // Intentionally omit raw exception text / input slice so malformed JSON containing secrets is never echoed.
                return new ClientDataValidationResult
                {
                    IsValid = false,
                    Status = "invalid_json",
                    Errors = ["clientdata is not valid JSON."]
                };
            }

            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return new ClientDataValidationResult
                    {
                        IsValid = false,
                        Status = "invalid_structure",
                        Errors = ["clientdata root must be a JSON object."]
                    };
                }

                if (!doc.RootElement.TryGetProperty("properties", out var properties) ||
                    properties.ValueKind != JsonValueKind.Object)
                {
                    return new ClientDataValidationResult
                    {
                        IsValid = false,
                        Status = "missing_properties",
                        Errors = ["clientdata must contain a 'properties' JSON object."]
                    };
                }

                if (!properties.TryGetProperty("definition", out var definition) ||
                    definition.ValueKind != JsonValueKind.Object)
                {
                    return new ClientDataValidationResult
                    {
                        IsValid = false,
                        Status = "missing_definition",
                        Errors = ["clientdata.properties must contain a 'definition' JSON object."]
                    };
                }

                var triggerCount = 0;
                if (!definition.TryGetProperty("triggers", out var triggers) ||
                    triggers.ValueKind != JsonValueKind.Object)
                {
                    errors.Add("clientdata.properties.definition must contain a 'triggers' JSON object.");
                }
                else
                {
                    foreach (var trigger in triggers.EnumerateObject())
                    {
                        triggerCount++;
                        if (trigger.Value.ValueKind != JsonValueKind.Object ||
                            !trigger.Value.TryGetProperty("type", out var tType) ||
                            tType.ValueKind != JsonValueKind.String ||
                            string.IsNullOrWhiteSpace(tType.GetString()))
                        {
                            errors.Add($"Trigger '{CloudFlowSecretRedactor.RedactString(trigger.Name)}' must be an object with a non-empty 'type' string.");
                        }
                    }

                    if (triggerCount == 0)
                        errors.Add("clientdata.properties.definition.triggers must declare at least one trigger.");
                }

                var actionCount = 0;
                var referencedConnectionKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                if (!definition.TryGetProperty("actions", out var actions) ||
                    actions.ValueKind != JsonValueKind.Object)
                {
                    errors.Add("clientdata.properties.definition must contain an 'actions' JSON object.");
                }
                else
                {
                    ValidateStepsRecursive(actions, errors, referencedConnectionKeys, ref actionCount);
                }

                if (triggers.ValueKind == JsonValueKind.Object)
                    CollectReferencedConnectionKeys(triggers, referencedConnectionKeys);

                // Inspect connectionReferences
                var declaredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var logicalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (properties.TryGetProperty("connectionReferences", out var connRefs))
                {
                    if (connRefs.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add("clientdata.properties.connectionReferences must be a JSON object when present.");
                    }
                    else
                    {
                        foreach (var cr in connRefs.EnumerateObject())
                        {
                            declaredKeys.Add(cr.Name);
                            if (cr.Value.ValueKind != JsonValueKind.Object)
                            {
                                errors.Add($"Connection reference '{cr.Name}' must be a JSON object.");
                                continue;
                            }

                            var logicalName = ExtractConnectionReferenceLogicalName(cr.Value);
                            if (!string.IsNullOrWhiteSpace(logicalName))
                                logicalNames.Add(logicalName);
                        }
                    }
                }

                foreach (var refKey in referencedConnectionKeys)
                {
                    if (!declaredKeys.Contains(refKey))
                        errors.Add($"Step references connection '{CloudFlowSecretRedactor.RedactString(refKey)}' which is not declared in properties.connectionReferences.");
                }

                var missingConnectionRefs = new List<string>();
                var checkedInDataverse = false;
                if (orgService != null && logicalNames.Count > 0)
                {
                    checkedInDataverse = true;
                    missingConnectionRefs = FindMissingConnectionReferences(orgService, logicalNames);
                    foreach (var missing in missingConnectionRefs)
                        errors.Add($"Connection reference '{missing}' was not found in Dataverse table 'connectionreference'.");
                }

                var (_, sanitizedDef) = CloudFlowDefinition.Read(clientData, false);

                var status = "valid";
                if (errors.Count > 0)
                {
                    if (missingConnectionRefs.Count > 0)
                        status = "missing_connection_references";
                    else if (triggerCount == 0)
                        status = "missing_trigger";
                    else
                        status = "invalid_definition";
                }

                return new ClientDataValidationResult
                {
                    IsValid = errors.Count == 0,
                    Status = status,
                    Errors = errors,
                    TriggerCount = triggerCount,
                    ActionCount = actionCount,
                    ConnectionReferenceLogicalNames = logicalNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                    MissingConnectionReferences = missingConnectionRefs,
                    CheckedConnectionReferencesInDataverse = checkedInDataverse,
                    SanitizedDefinition = sanitizedDef
                };
            }
        }

        private static void ValidateStepsRecursive(
            JsonElement steps,
            List<string> errors,
            HashSet<string> referencedConnectionKeys,
            ref int actionCount)
        {
            foreach (var step in steps.EnumerateObject())
            {
                actionCount++;
                var body = step.Value;
                if (body.ValueKind != JsonValueKind.Object)
                {
                    errors.Add($"Action '{CloudFlowSecretRedactor.RedactString(step.Name)}' must be a JSON object.");
                    continue;
                }

                if (!body.TryGetProperty("type", out var aType) ||
                    aType.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(aType.GetString()))
                {
                    errors.Add($"Action '{CloudFlowSecretRedactor.RedactString(step.Name)}' must have a non-empty 'type' string.");
                }

                CollectStepConnectionKey(body, referencedConnectionKeys);

                if (body.TryGetProperty("actions", out var nested) && nested.ValueKind == JsonValueKind.Object)
                    ValidateStepsRecursive(nested, errors, referencedConnectionKeys, ref actionCount);

                if (body.TryGetProperty("else", out var elseObj) && elseObj.ValueKind == JsonValueKind.Object &&
                    elseObj.TryGetProperty("actions", out var elseActions) && elseActions.ValueKind == JsonValueKind.Object)
                    ValidateStepsRecursive(elseActions, errors, referencedConnectionKeys, ref actionCount);

                if (body.TryGetProperty("cases", out var casesObj) && casesObj.ValueKind == JsonValueKind.Object)
                {
                    foreach (var c in casesObj.EnumerateObject())
                    {
                        if (c.Value.ValueKind == JsonValueKind.Object &&
                            c.Value.TryGetProperty("actions", out var caseActions) &&
                            caseActions.ValueKind == JsonValueKind.Object)
                            ValidateStepsRecursive(caseActions, errors, referencedConnectionKeys, ref actionCount);
                    }
                }

                if (body.TryGetProperty("default", out var defaultObj) && defaultObj.ValueKind == JsonValueKind.Object &&
                    defaultObj.TryGetProperty("actions", out var defaultActions) && defaultActions.ValueKind == JsonValueKind.Object)
                    ValidateStepsRecursive(defaultActions, errors, referencedConnectionKeys, ref actionCount);
            }
        }

        private static void CollectReferencedConnectionKeys(JsonElement steps, HashSet<string> referencedConnectionKeys)
        {
            foreach (var step in steps.EnumerateObject())
            {
                if (step.Value.ValueKind == JsonValueKind.Object)
                    CollectStepConnectionKey(step.Value, referencedConnectionKeys);
            }
        }

        private static void CollectStepConnectionKey(JsonElement stepBody, HashSet<string> referencedConnectionKeys)
        {
            if (!stepBody.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Object)
                return;
            if (!inputs.TryGetProperty("host", out var host) || host.ValueKind != JsonValueKind.Object)
                return;

            if (host.TryGetProperty("connectionName", out var cn) && cn.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(cn.GetString()))
                referencedConnectionKeys.Add(cn.GetString()!.Trim());

            if (host.TryGetProperty("connectionReferenceName", out var crn) && crn.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(crn.GetString()))
                referencedConnectionKeys.Add(crn.GetString()!.Trim());
        }

        private static string? ExtractConnectionReferenceLogicalName(JsonElement referenceObj)
        {
            if (referenceObj.TryGetProperty("connection", out var connObj) &&
                connObj.ValueKind == JsonValueKind.Object &&
                connObj.TryGetProperty("connectionReferenceLogicalName", out var nestedLogical) &&
                nestedLogical.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(nestedLogical.GetString()))
            {
                return nestedLogical.GetString()!.Trim();
            }

            if (referenceObj.TryGetProperty("connectionReferenceLogicalName", out var directLogical) &&
                directLogical.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(directLogical.GetString()))
            {
                return directLogical.GetString()!.Trim();
            }

            return null;
        }

        private static List<string> FindMissingConnectionReferences(
            IOrganizationService orgService,
            HashSet<string> logicalNames)
        {
            var query = new QueryExpression("connectionreference")
            {
                ColumnSet = new ColumnSet("connectionreferencelogicalname")
            };
            query.Criteria.AddCondition(
                "connectionreferencelogicalname",
                ConditionOperator.In,
                logicalNames.Cast<object>().ToArray());

            var result = orgService.RetrieveMultiple(query);
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in result.Entities)
            {
                var logical = row.GetAttributeValue<string>("connectionreferencelogicalname");
                if (!string.IsNullOrWhiteSpace(logical))
                    existing.Add(logical.Trim());
            }

            return logicalNames
                .Where(name => !existing.Contains(name))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static CallToolResult BuildValidationError(
            string action,
            Guid? flowId,
            ClientDataValidationResult validation)
        {
            var firstError = validation.Errors.FirstOrDefault() ?? "Cloud flow clientdata validation failed.";
            return McpToolResults.Error(
                $"Cloud flow definition validation failed: {firstError}",
                "Fix the clientdata structure or create the missing connection references in Dataverse before retrying.",
                new
                {
                    resource = "flow",
                    action,
                    valid = false,
                    status = validation.Status,
                    id = flowId,
                    errors = validation.Errors,
                    missingConnectionReferences = validation.MissingConnectionReferences.Count > 0
                        ? validation.MissingConnectionReferences
                        : null,
                    localValidationOnly = true,
                    validationNote = LocalValidationDisclaimer,
                    secretsRedacted = true
                });
        }

        private static (Entity? Entity, CallToolResult? Error) LoadCloudFlow(
            IOrganizationService orgService,
            Guid flowId,
            string action)
        {
            Entity entity;
            try
            {
                entity = orgService.Retrieve("workflow", flowId, WorkflowReadColumns);
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return (null, McpToolResults.Error(
                    $"Cloud flow '{flowId:D}' was not found.",
                    "Use inspect_automation(resource='flows') to find the workflowid.",
                    new { resource = "flow", action, status = "not_found", id = flowId }));
            }

            var category = Option(entity, "category");
            var type = Option(entity, "type");
            if (category != CloudFlowCategory || type != DefinitionType)
            {
                return (null, McpToolResults.Error(
                    $"Process '{flowId:D}' is not a Cloud Flow definition (category={category?.ToString(CultureInfo.InvariantCulture) ?? "null"}, type={type?.ToString(CultureInfo.InvariantCulture) ?? "null"}; expected category=5, type=1).",
                    details: new
                    {
                        resource = "flow",
                        action,
                        status = "blocked_wrong_type",
                        id = flowId,
                        category,
                        type
                    }));
            }

            return (entity, null);
        }

        private static string? GetClientDataInput(McpPayload payload)
        {
            if (payload.HasKey("clientdata"))
                return payload.GetNullableString("clientdata");
            if (payload.HasKey("definition_json"))
                return payload.GetNullableString("definition_json");
            return null;
        }

        private static int? Option(Entity row, string attribute) =>
            row.GetAttributeValue<OptionSetValue>(attribute)?.Value;

        private static string? GetRowVersion(Entity row) =>
            !string.IsNullOrWhiteSpace(row.RowVersion)
                ? row.RowVersion
                : row.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);

        private static string? StateName(int? state) => state switch
        {
            DraftState => "draft",
            ActivatedState => "active",
            SuspendedState => "suspended",
            _ => null
        };
    }
}
