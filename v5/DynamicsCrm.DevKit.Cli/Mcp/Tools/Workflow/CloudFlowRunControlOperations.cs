#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow
{
    /// <summary>
    /// Abstraction over the external Power Automate Management API channel (outside Dataverse SDK).
    /// Implementations must operate on individual flow runs and must NEVER invoke CancelAllCloudFlowRuns
    /// or private callPowerAutomateAPI endpoints.
    /// </summary>
    internal interface ICloudFlowManagementClient
    {
        Task<CloudFlowResubmitResponse> ResubmitRunAsync(
            CloudFlowResubmitRequest request,
            CancellationToken cancellationToken);

        Task<CloudFlowCancelResponse> CancelRunAsync(
            CloudFlowCancelRequest request,
            CancellationToken cancellationToken);

        Task<CloudFlowTriggerResponse> TriggerFlowAsync(
            CloudFlowTriggerRequest request,
            CancellationToken cancellationToken);

        Task<CloudFlowActionIoResponse> GetActionIoAsync(
            CloudFlowActionIoRequest request,
            CancellationToken cancellationToken);
    }

    internal sealed record CloudFlowResubmitRequest(
        Guid FlowId,
        string RunId,
        string? TriggerName,
        string? EnvironmentId,
        string? IdempotencyKey);

    internal sealed record CloudFlowResubmitResponse(
        bool Accepted,
        string? NewRunId = null,
        string? Status = null,
        string? Message = null);

    internal sealed record CloudFlowCancelRequest(
        Guid FlowId,
        string RunId,
        string? EnvironmentId);

    internal sealed record CloudFlowCancelResponse(
        bool Cancelled,
        string? Status = null,
        string? Message = null);

    internal sealed record CloudFlowTriggerRequest(
        Guid FlowId,
        string TriggerName,
        string TriggerType,
        string? TriggerKind,
        JsonNode? Inputs,
        string? EnvironmentId);

    internal sealed record CloudFlowTriggerResponse(
        bool Accepted,
        string? RunId = null,
        string? Status = null,
        string? Message = null,
        string? TriggerUrl = null);

    internal sealed record CloudFlowActionIoRequest(
        Guid FlowId,
        string RunId,
        string ActionName,
        string? EnvironmentId);

    internal sealed record CloudFlowActionIoResponse(
        string Outcome,
        string? ActionStatus = null,
        string? Code = null,
        string? StartTime = null,
        string? EndTime = null,
        bool? SecureInputs = null,
        bool? SecureOutputs = null,
        JsonNode? Inputs = null,
        JsonNode? Outputs = null,
        string? InputsLink = null,
        string? OutputsLink = null,
        string? ErrorCode = null,
        string? ErrorMessage = null,
        string? Message = null);

    /// <summary>
    /// Handles Cloud Flow run control operations (L381.2: run, resubmit, cancel) and
    /// read-only action I/O inspection (L381.3: action_io) with strict external-channel
    /// boundaries, terminal-state guards, idempotency protection, and secureInputs/secureOutputs enforcement.
    /// </summary>
    internal static class CloudFlowRunControlOperations
    {
        private const int CloudFlowCategory = 5;
        private const int DefinitionType = 1;
        private const int ActivatedState = 1;

        private static readonly TimeSpan ResubmitGuardWindow = TimeSpan.FromMinutes(15);
        private static readonly ConcurrentDictionary<string, DateTimeOffset> RecentResubmits = new(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> TerminalRunStatuses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Succeeded",
            "Failed",
            "Cancelled",
            "Canceled",
            "Skipped",
            "TimedOut"
        };

        private static readonly HashSet<string> CancellableRunStatuses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Running",
            "Waiting",
            "Paused",
            "Suspended"
        };

        public static readonly string[] RunControlPayloadKeys =
        [
            "run_id",
            "trigger_name",
            "inputs_json",
            "idempotency_key",
            "environment_id"
        ];

        private static readonly ColumnSet FlowMetadataColumns = new(
            "name", "category", "type", "statecode", "statuscode", "ismanaged",
            "clientdata", "clientdataiscompressed");

        internal static Task<CallToolResult> RunControlAsync(
            ConnectionBundle conn,
            string action,
            string? id,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null,
            ICloudFlowManagementClient? managementClient = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(conn);
            ArgumentNullException.ThrowIfNull(payload);

            var normalizedAction = action?.Trim().ToLowerInvariant() ?? "";
            return normalizedAction switch
            {
                "resubmit" => ResubmitAsync(conn, id, payload, askUser, managementClient, cancellationToken),
                "cancel" => CancelAsync(conn, id, payload, askUser, managementClient, cancellationToken),
                "run" => TriggerAsync(conn, id, payload, managementClient, cancellationToken),
                _ => Task.FromResult(McpToolResults.Error(
                    $"Unsupported cloud flow run-control action '{action}'.",
                    "Valid cloud flow run-control actions: 'run', 'resubmit', 'cancel'."))
            };
        }

        // ─────────────────────────────────────────────────────────────────────
        // L381.2 — resubmit (confirmation + idempotency guard + no retry on timeout + never infer newRunId)
        // ─────────────────────────────────────────────────────────────────────

        private static async Task<CallToolResult> ResubmitAsync(
            ConnectionBundle conn,
            string? id,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            ICloudFlowManagementClient? managementClient,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Guid.TryParse(id?.Trim(), out var flowId) || flowId == Guid.Empty)
                return McpToolResults.Error(
                    "id must be a non-empty cloud flow GUID for 'resubmit'.",
                    "Use inspect_automation(resource='flows') to find the workflowid.");

            var runId = payload.GetNullableString("run_id")?.Trim();
            if (string.IsNullOrWhiteSpace(runId))
                return McpToolResults.Error(
                    "payload.run_id is required for flow 'resubmit'.",
                    "Use inspect_automation(resource='flows', id='<flowId>', options={action:'runs'}) to find a run_id.");

            var loaded = LoadCloudFlow(conn.OrgService, flowId, "resubmit");
            if (loaded.Error != null) return loaded.Error;
            var flow = loaded.Entity!;
            var flowName = flow.GetAttributeValue<string>("name") ?? flowId.ToString("D");

            if (managementClient == null)
                return BuildExternalChannelRequired("flow", "resubmit", flowId, runId, null);

            var triggerName = payload.GetNullableString("trigger_name")?.Trim();
            var idempotencyKey = payload.GetNullableString("idempotency_key")?.Trim();
            var environmentId = payload.GetNullableString("environment_id")?.Trim();

            var guardKey = BuildResubmitGuardKey(flowId, runId, idempotencyKey);
            PruneExpiredResubmits();
            if (RecentResubmits.ContainsKey(guardKey))
            {
                return McpToolResults.Error(
                    $"Duplicate resubmit blocked for cloud flow '{flowName}' ({flowId:D}), run '{runId}'.",
                    "Inspect recent runs before resubmitting again, or pass a new payload.idempotency_key if a separate resubmission is genuinely intended.",
                    new
                    {
                        resource = "flow",
                        action = "resubmit",
                        status = "duplicate_resubmit_blocked",
                        id = flowId,
                        name = flowName,
                        originalRunId = runId,
                        idempotencyKey,
                        writesExecuted = 0
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would RESUBMIT run '{runId}' of cloud flow '{flowName}' ({flowId:D}) via Power Automate Management API.",
                    new
                    {
                        resource = "flow",
                        action = "resubmit",
                        status = "not_executed",
                        id = flowId,
                        name = flowName,
                        originalRunId = runId,
                        triggerName,
                        idempotencyKey,
                        writesExecuted = 0,
                        env = conn.EnvFolderName
                    });
            }

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Resubmit run \"{runId}\" of cloud flow \"{flowName}\" in {envName}?\n" +
                "• This starts a new execution using the original trigger inputs.",
                "confirmResubmitFlowRun",
                "Yes, resubmit flow run",
                $"Resubmitting run '{runId}' of cloud flow '{flowName}' ({flowId:D})",
                cancelledResult: new
                {
                    resource = "flow",
                    action = "resubmit",
                    status = "not_confirmed",
                    id = flowId,
                    name = flowName,
                    originalRunId = runId,
                    writesExecuted = 0,
                    env = envName
                },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            CloudFlowResubmitResponse response;
            try
            {
                // Execute once — NEVER auto-retry on timeout to avoid duplicate run submissions.
                response = await managementClient.ResubmitRunAsync(
                    new CloudFlowResubmitRequest(flowId, runId, triggerName, environmentId, idempotencyKey),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                return McpToolResults.Error(
                    $"Resubmit request for run '{runId}' of cloud flow '{flowName}' timed out and was NOT retried: {CloudFlowSecretRedactor.RedactString(ex.Message)}",
                    "Check inspect_automation(resource='flows', id='<flowId>', options={action:'runs'}) before trying again to avoid duplicate runs.",
                    new
                    {
                        resource = "flow",
                        action = "resubmit",
                        status = "timeout_not_retried",
                        retried = false,
                        id = flowId,
                        name = flowName,
                        originalRunId = runId
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to resubmit run '{runId}' of cloud flow '{flowName}': {CloudFlowSecretRedactor.RedactString(ex.Message)}");
            }

            RecentResubmits[guardKey] = DateTimeOffset.UtcNow;

            // Never infer or reuse the old runId as the new runId.
            var newRunId = !string.IsNullOrWhiteSpace(response.NewRunId) &&
                           !string.Equals(response.NewRunId.Trim(), runId, StringComparison.OrdinalIgnoreCase)
                ? response.NewRunId.Trim()
                : null;

            var effectiveStatus = newRunId != null ? "resubmitted" : "accepted";
            var summary = newRunId != null
                ? $"Resubmitted run '{runId}' of cloud flow '{flowName}' ({flowId:D}); new runId: '{newRunId}'."
                : $"Resubmit accepted for run '{runId}' of cloud flow '{flowName}' ({flowId:D}); new runId not returned by management API.";

            return McpToolResults.Success(
                summary,
                new
                {
                    resource = "flow",
                    action = "resubmit",
                    status = effectiveStatus,
                    id = flowId,
                    name = flowName,
                    originalRunId = runId,
                    runId = newRunId,
                    accepted = response.Accepted,
                    idempotencyKey,
                    message = string.IsNullOrWhiteSpace(response.Message) ? null : CloudFlowSecretRedactor.RedactString(response.Message),
                    secretsRedacted = true,
                    env = envName
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // L381.2 — cancel (read status first; block terminal runs; single-run only; never CancelAllCloudFlowRuns)
        // ─────────────────────────────────────────────────────────────────────

        private static async Task<CallToolResult> CancelAsync(
            ConnectionBundle conn,
            string? id,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            ICloudFlowManagementClient? managementClient,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Guid.TryParse(id?.Trim(), out var flowId) || flowId == Guid.Empty)
                return McpToolResults.Error(
                    "id must be a non-empty cloud flow GUID for 'cancel'.",
                    "Use inspect_automation(resource='flows') to find the workflowid.");

            var runId = payload.GetNullableString("run_id")?.Trim();
            if (string.IsNullOrWhiteSpace(runId))
                return McpToolResults.Error(
                    "payload.run_id is required for flow 'cancel'.",
                    "Pass the specific run_id to cancel. Bulk cancellation (CancelAllCloudFlowRuns) is intentionally not supported.");

            var loaded = LoadCloudFlow(conn.OrgService, flowId, "cancel");
            if (loaded.Error != null) return loaded.Error;
            var flow = loaded.Entity!;
            var flowName = flow.GetAttributeValue<string>("name") ?? flowId.ToString("D");

            // Read current run status from Dataverse before allowing cancel.
            var runStatus = ReadFlowRunStatus(conn.OrgService, flowId, runId);
            if (runStatus != null)
            {
                if (TerminalRunStatuses.Contains(runStatus))
                {
                    return McpToolResults.Error(
                        $"Cannot cancel run '{runId}' of cloud flow '{flowName}' ({flowId:D}) because it has already reached terminal status '{runStatus}'.",
                        "Only in-progress runs (Running, Waiting, Paused, Suspended) can be cancelled.",
                        new
                        {
                            resource = "flow",
                            action = "cancel",
                            status = "blocked_terminal_run",
                            id = flowId,
                            name = flowName,
                            runId,
                            currentRunStatus = runStatus,
                            writesExecuted = 0
                        });
                }

                if (!CancellableRunStatuses.Contains(runStatus))
                {
                    return McpToolResults.Error(
                        $"Cannot cancel run '{runId}' of cloud flow '{flowName}' ({flowId:D}) in status '{runStatus}'.",
                        "Only runs in Running, Waiting, Paused, or Suspended status can be cancelled.",
                        new
                        {
                            resource = "flow",
                            action = "cancel",
                            status = "blocked_non_cancellable_status",
                            id = flowId,
                            name = flowName,
                            runId,
                            currentRunStatus = runStatus,
                            writesExecuted = 0
                        });
                }
            }

            if (managementClient == null)
                return BuildExternalChannelRequired("flow", "cancel", flowId, runId, null);

            if (runStatus == null)
            {
                return McpToolResults.Error(
                    $"Run '{runId}' was not found for cloud flow '{flowName}' ({flowId:D}); refusing to cancel without verified in-progress status.",
                    "Use inspect_automation(resource='flows', id='<flowId>', options={action:'runs'}) to verify the run_id and status.",
                    new
                    {
                        resource = "flow",
                        action = "cancel",
                        status = "run_not_found",
                        id = flowId,
                        name = flowName,
                        runId,
                        writesExecuted = 0
                    });
            }

            var environmentId = payload.GetNullableString("environment_id")?.Trim();

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CANCEL single run '{runId}' (current status: '{runStatus}') of cloud flow '{flowName}' ({flowId:D}).",
                    new
                    {
                        resource = "flow",
                        action = "cancel",
                        status = "not_executed",
                        id = flowId,
                        name = flowName,
                        runId,
                        previousStatus = runStatus,
                        writesExecuted = 0,
                        env = conn.EnvFolderName
                    });
            }

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Cancel active run \"{runId}\" (status: {runStatus}) of cloud flow \"{flowName}\" in {envName}?\n" +
                "• Only this single run will be cancelled.",
                "confirmCancelFlowRun",
                "Yes, cancel flow run",
                $"Cancelling run '{runId}' of cloud flow '{flowName}' ({flowId:D})",
                cancelledResult: new
                {
                    resource = "flow",
                    action = "cancel",
                    status = "not_confirmed",
                    id = flowId,
                    name = flowName,
                    runId,
                    previousStatus = runStatus,
                    writesExecuted = 0,
                    env = envName
                },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            CloudFlowCancelResponse response;
            try
            {
                response = await managementClient.CancelRunAsync(
                    new CloudFlowCancelRequest(flowId, runId, environmentId),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to cancel run '{runId}' of cloud flow '{flowName}': {CloudFlowSecretRedactor.RedactString(ex.Message)}");
            }

            return McpToolResults.Success(
                $"Cancelled run '{runId}' of cloud flow '{flowName}' ({flowId:D}).",
                new
                {
                    resource = "flow",
                    action = "cancel",
                    status = response.Cancelled ? (response.Status ?? "cancelled") : (response.Status ?? "cancel_not_confirmed"),
                    cancelled = response.Cancelled,
                    id = flowId,
                    name = flowName,
                    runId,
                    previousStatus = runStatus,
                    message = string.IsNullOrWhiteSpace(response.Message) ? null : CloudFlowSecretRedactor.RedactString(response.Message),
                    secretsRedacted = true,
                    env = envName
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // L381.2 — run (trigger explicit contract only; never expose trigger URL/SAS/token; no retry on timeout)
        // ─────────────────────────────────────────────────────────────────────

        private static async Task<CallToolResult> TriggerAsync(
            ConnectionBundle conn,
            string? id,
            McpPayload payload,
            ICloudFlowManagementClient? managementClient,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Guid.TryParse(id?.Trim(), out var flowId) || flowId == Guid.Empty)
                return McpToolResults.Error(
                    "id must be a non-empty cloud flow GUID for 'run'.",
                    "Use inspect_automation(resource='flows') to find the workflowid.");

            var loaded = LoadCloudFlow(conn.OrgService, flowId, "run");
            if (loaded.Error != null) return loaded.Error;
            var flow = loaded.Entity!;
            var flowName = flow.GetAttributeValue<string>("name") ?? flowId.ToString("D");

            var stateCode = Option(flow, "statecode");
            if (stateCode != ActivatedState)
            {
                return McpToolResults.Error(
                    $"Cloud flow '{flowName}' ({flowId:D}) is not Active (statecode={stateCode?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}) and cannot be triggered.",
                    "Activate the cloud flow before triggering it.",
                    new
                    {
                        resource = "flow",
                        action = "run",
                        status = "blocked_not_active",
                        id = flowId,
                        name = flowName,
                        writesExecuted = 0
                    });
            }

            var requestedTriggerName = payload.GetNullableString("trigger_name")?.Trim();
            var triggerMatch = ResolveExplicitTriggerContract(
                flow.GetAttributeValue<string>("clientdata"),
                flow.GetAttributeValue<bool>("clientdataiscompressed"),
                requestedTriggerName);

            if (!triggerMatch.IsSupported)
            {
                return McpToolResults.Error(
                    $"Cloud flow '{flowName}' ({flowId:D}) does not expose a supported explicit trigger contract: {triggerMatch.Reason}",
                    "Only flows with an explicit Request trigger contract (for example, authorized HTTP Request or Manual/Button trigger) can be triggered directly.",
                    new
                    {
                        resource = "flow",
                        action = "run",
                        status = "unsupported_trigger_contract",
                        id = flowId,
                        name = flowName,
                        requestedTriggerName,
                        writesExecuted = 0,
                        secretsRedacted = true
                    });
            }

            if (managementClient == null)
                return BuildExternalChannelRequired("flow", "run", flowId, null, triggerMatch.TriggerName);

            JsonNode? inputsNode = null;
            if (payload.HasKey("inputs_json"))
            {
                var rawInputs = payload.GetNullableString("inputs_json");
                if (!string.IsNullOrWhiteSpace(rawInputs))
                {
                    try
                    {
                        inputsNode = JsonNode.Parse(rawInputs);
                    }
                    catch (JsonException)
                    {
                        return McpToolResults.Error(
                            "payload.inputs_json is not valid JSON.",
                            "Pass a valid JSON object or value for payload.inputs_json.");
                    }
                }
            }

            var environmentId = payload.GetNullableString("environment_id")?.Trim();

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would TRIGGER cloud flow '{flowName}' ({flowId:D}) via explicit trigger '{triggerMatch.TriggerName}' (type: {triggerMatch.TriggerType}).",
                    new
                    {
                        resource = "flow",
                        action = "run",
                        status = "not_executed",
                        id = flowId,
                        name = flowName,
                        triggerName = triggerMatch.TriggerName,
                        triggerType = triggerMatch.TriggerType,
                        triggerKind = triggerMatch.TriggerKind,
                        writesExecuted = 0,
                        secretsRedacted = true,
                        env = conn.EnvFolderName
                    });
            }

            CloudFlowTriggerResponse response;
            try
            {
                // Execute once — NEVER retry on timeout.
                response = await managementClient.TriggerFlowAsync(
                    new CloudFlowTriggerRequest(
                        flowId,
                        triggerMatch.TriggerName!,
                        triggerMatch.TriggerType!,
                        triggerMatch.TriggerKind,
                        inputsNode,
                        environmentId),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                return McpToolResults.Error(
                    $"Trigger request for cloud flow '{flowName}' timed out and was NOT retried: {CloudFlowSecretRedactor.RedactString(ex.Message)}",
                    "Inspect run history before retrying to avoid duplicate triggers.",
                    new
                    {
                        resource = "flow",
                        action = "run",
                        status = "timeout_not_retried",
                        retried = false,
                        id = flowId,
                        name = flowName,
                        triggerName = triggerMatch.TriggerName,
                        secretsRedacted = true
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to trigger cloud flow '{flowName}': {CloudFlowSecretRedactor.RedactString(ex.Message)}");
            }

            var runId = string.IsNullOrWhiteSpace(response.RunId) ? null : response.RunId.Trim();
            var status = runId != null ? "triggered" : "accepted";
            var summary = runId != null
                ? $"Triggered cloud flow '{flowName}' ({flowId:D}) via '{triggerMatch.TriggerName}'; runId: '{runId}'."
                : $"Trigger accepted for cloud flow '{flowName}' ({flowId:D}) via '{triggerMatch.TriggerName}'.";

            // Intentionally never surface response.TriggerUrl or any SAS signature / token.
            return McpToolResults.Success(
                summary,
                new
                {
                    resource = "flow",
                    action = "run",
                    status,
                    accepted = response.Accepted,
                    id = flowId,
                    name = flowName,
                    runId,
                    triggerName = triggerMatch.TriggerName,
                    triggerType = triggerMatch.TriggerType,
                    triggerKind = triggerMatch.TriggerKind,
                    message = string.IsNullOrWhiteSpace(response.Message) ? null : CloudFlowSecretRedactor.RedactString(response.Message),
                    secretsRedacted = true,
                    env = conn.EnvFolderName
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // L381.3 — action_io (read-only, 0 writes, strict secureInputs/secureOutputs, never fetch/expose tokenized URLs)
        // ─────────────────────────────────────────────────────────────────────

        internal static async Task<CallToolResult> GetActionIoAsync(
            IOrganizationService orgService,
            string? flowIdInput,
            string? runIdInput,
            string? actionNameInput,
            ICloudFlowManagementClient? managementClient = null,
            string? environmentId = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(orgService);

            if (!Guid.TryParse(flowIdInput?.Trim(), out var flowId) || flowId == Guid.Empty)
                return McpToolResults.Error(
                    "action='action_io' requires a valid cloud flow GUID in id / flow_id.",
                    "Use inspect_automation(resource='flows') to find the workflowid.");

            var runId = runIdInput?.Trim();
            if (string.IsNullOrWhiteSpace(runId))
                return McpToolResults.Error(
                    "action='action_io' requires options.run_id.",
                    "Use inspect_automation(resource='flows', id='<flowId>', options={action:'runs'}) to find a run_id.");

            var actionName = actionNameInput?.Trim();
            if (string.IsNullOrWhiteSpace(actionName))
                return McpToolResults.Error(
                    "action='action_io' requires options.action_name.",
                    "Pass the exact action name from the cloud flow definition.");

            var flowName = GetCloudFlowNameReadOnly(orgService, flowId);
            if (flowName == null)
            {
                return McpToolResults.Error(
                    $"Cloud flow '{flowId:D}' not found (or not a cloud flow).",
                    "Use inspect_automation(resource='flows') without id to list available cloud flows.",
                    new
                    {
                        resource = "flows",
                        action = "action_io",
                        status = "not_found",
                        flowId,
                        runId,
                        actionName,
                        writesExecuted = 0
                    });
            }

            if (managementClient == null)
                return BuildExternalChannelRequired("flows", "action_io", flowId, runId, actionName);

            CloudFlowActionIoResponse response;
            try
            {
                response = await managementClient.GetActionIoAsync(
                    new CloudFlowActionIoRequest(flowId, runId, actionName, environmentId),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Failed to inspect action '{actionName}' for run '{runId}' of cloud flow '{flowName}': {CloudFlowSecretRedactor.RedactString(ex.Message)}",
                    details: new
                    {
                        resource = "flows",
                        action = "action_io",
                        status = "error",
                        flowId,
                        flowName,
                        runId,
                        actionName,
                        writesExecuted = 0
                    });
            }

            var outcome = (response.Outcome ?? "ok").Trim().ToLowerInvariant();
            if (outcome == "access_denied")
            {
                return McpToolResults.Error(
                    $"Access denied when reading action '{actionName}' for run '{runId}' of cloud flow '{flowName}'.",
                    "Verify Power Automate run-history read permissions for this environment.",
                    new
                    {
                        resource = "flows",
                        action = "action_io",
                        status = "access_denied",
                        reason = "access_denied",
                        flowId,
                        flowName,
                        runId,
                        actionName,
                        tokenizedUrlsExcluded = true,
                        writesExecuted = 0
                    });
            }

            if (outcome == "expired_or_not_stored")
            {
                return McpToolResults.Error(
                    $"Action I/O for '{actionName}' in run '{runId}' of cloud flow '{flowName}' is expired or not stored.",
                    "Power Automate run history retention (typically 28 days) or action storage settings may have purged the payload.",
                    new
                    {
                        resource = "flows",
                        action = "action_io",
                        status = "expired_or_not_stored",
                        reason = "expired_or_not_stored",
                        flowId,
                        flowName,
                        runId,
                        actionName,
                        actionStatus = response.ActionStatus,
                        tokenizedUrlsExcluded = true,
                        writesExecuted = 0
                    });
            }

            if (outcome == "not_found")
            {
                return McpToolResults.Error(
                    $"Action '{actionName}' or run '{runId}' was not found for cloud flow '{flowName}'.",
                    "Verify run_id and action_name against the flow definition and run history.",
                    new
                    {
                        resource = "flows",
                        action = "action_io",
                        status = "not_found",
                        reason = "not_found",
                        flowId,
                        flowName,
                        runId,
                        actionName,
                        tokenizedUrlsExcluded = true,
                        writesExecuted = 0
                    });
            }

            // Fail-closed security enforcement:
            // Only expose redacted inputs when SecureInputs is explicitly false;
            // if true OR null (unknown), block payload completely!
            var allowInputs = response.SecureInputs == false;
            var allowOutputs = response.SecureOutputs == false;

            var inputsRedactionReason = response.SecureInputs switch
            {
                true => "secure_inputs_enabled",
                null => "security_status_unknown",
                false => null
            };
            var outputsRedactionReason = response.SecureOutputs switch
            {
                true => "secure_outputs_enabled",
                null => "security_status_unknown",
                false => null
            };

            // NEVER return response.InputsLink or response.OutputsLink (tokenized SAS URLs).
            var safeInputs = allowInputs ? CloudFlowSecretRedactor.RedactJsonNode(response.Inputs) : null;
            var safeOutputs = allowOutputs ? CloudFlowSecretRedactor.RedactJsonNode(response.Outputs) : null;
            var actionStatus = string.IsNullOrWhiteSpace(response.ActionStatus) ? "Unknown" : response.ActionStatus.Trim();

            return McpToolResults.Success(
                $"Cloud flow '{flowName}' run '{runId}' action '{actionName}': status={actionStatus} (inputsRedacted={!allowInputs}, outputsRedacted={!allowOutputs}).",
                new
                {
                    resource = "flows",
                    action = "action_io",
                    flowId,
                    flowName,
                    runId,
                    actionName,
                    actionStatus,
                    code = response.Code,
                    startTime = response.StartTime,
                    endTime = response.EndTime,
                    secureInputs = response.SecureInputs,
                    secureOutputs = response.SecureOutputs,
                    inputsRedacted = !allowInputs,
                    outputsRedacted = !allowOutputs,
                    inputsRedactionReason,
                    outputsRedactionReason,
                    inputs = safeInputs,
                    outputs = safeOutputs,
                    errorCode = response.ErrorCode,
                    errorMessage = string.IsNullOrWhiteSpace(response.ErrorMessage)
                        ? null
                        : CloudFlowSecretRedactor.RedactString(response.ErrorMessage),
                    tokenizedUrlsExcluded = true,
                    writesExecuted = 0
                });
        }

        // ─────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────

        internal static void ClearResubmitGuardForTests() => RecentResubmits.Clear();

        private static string BuildResubmitGuardKey(Guid flowId, string runId, string? idempotencyKey) =>
            $"{flowId:D}|{runId}|{idempotencyKey ?? ""}";

        private static void PruneExpiredResubmits()
        {
            var cutoff = DateTimeOffset.UtcNow - ResubmitGuardWindow;
            foreach (var kvp in RecentResubmits)
            {
                if (kvp.Value < cutoff)
                    RecentResubmits.TryRemove(kvp.Key, out _);
            }
        }

        private static CallToolResult BuildExternalChannelRequired(
            string resource,
            string action,
            Guid flowId,
            string? runId,
            string? targetName)
        {
            var guidance = action == "action_io"
                ? "Dataverse SDK does not expose per-run cloud flow action input/output payloads. Use the Power Automate Management API or 'pac power-automate list-flow-actions' (preview) with an authenticated Power Automate Management channel."
                : "Dataverse SDK does not expose per-run Power Automate Management actions (run/resubmit/cancel). Configure a Power Automate Management API channel or use 'pac power-automate'. Bulk 'CancelAllCloudFlowRuns' and private 'callPowerAutomateAPI' are intentionally NOT used.";

            return McpToolResults.Error(
                $"Cloud flow '{action}' requires an external Power Automate Management channel outside Dataverse SDK.",
                guidance,
                new
                {
                    resource,
                    action,
                    status = "external_channel_required",
                    boundary = "outside_dataverse_sdk",
                    flowId,
                    runId,
                    targetName,
                    writesExecuted = 0,
                    disallowedPrivateApis = new[] { "CancelAllCloudFlowRuns", "callPowerAutomateAPI" }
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
                entity = orgService.Retrieve("workflow", flowId, FlowMetadataColumns);
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return (null, McpToolResults.Error(
                    $"Cloud flow '{flowId:D}' was not found.",
                    "Use inspect_automation(resource='flows') to find the workflowid.",
                    new { resource = "flow", action, status = "not_found", id = flowId, writesExecuted = 0 }));
            }

            var category = Option(entity, "category");
            var type = Option(entity, "type");
            if (category != CloudFlowCategory || type != DefinitionType)
            {
                return (null, McpToolResults.Error(
                    $"Process '{flowId:D}' is not a Cloud Flow definition (category={category?.ToString(CultureInfo.InvariantCulture) ?? "null"}, type={type?.ToString(CultureInfo.InvariantCulture) ?? "null"}; expected category=5, type=1).",
                    details: new { resource = "flow", action, status = "blocked_wrong_type", id = flowId, writesExecuted = 0 }));
            }

            return (entity, null);
        }

        private static string? GetCloudFlowNameReadOnly(IOrganizationService orgService, Guid flowId)
        {
            var fetchXml = $@"<fetch top='1'>
  <entity name='workflow'>
    <attribute name='name'/>
    <filter>
      <condition attribute='workflowid' operator='eq' value='{flowId:D}'/>
      <condition attribute='category' operator='eq' value='5'/>
    </filter>
  </entity>
</fetch>";
            var result = orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            return result.Entities.Count > 0
                ? result.Entities[0].GetAttributeValue<string>("name") ?? flowId.ToString("D")
                : null;
        }

        private static string? ReadFlowRunStatus(IOrganizationService orgService, Guid flowId, string runId)
        {
            var escapedRunId = EscapeXml(runId);
            var idFilter = Guid.TryParse(runId, out var parsedRunGuid)
                ? $@"<filter type='or'>
        <condition attribute='name' operator='eq' value='{escapedRunId}'/>
        <condition attribute='flowrunid' operator='eq' value='{parsedRunGuid:D}'/>
      </filter>"
                : $"<condition attribute='name' operator='eq' value='{escapedRunId}'/>";

            var fetchXml = $@"<fetch top='1'>
  <entity name='flowrun'>
    <attribute name='flowrunid'/>
    <attribute name='name'/>
    <attribute name='status'/>
    <filter type='and'>
      <condition attribute='workflow' operator='eq' value='{flowId:D}'/>
      {idFilter}
    </filter>
  </entity>
</fetch>";

            var result = orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            if (result.Entities.Count == 0)
                return null;

            var status = result.Entities[0].GetAttributeValue<string>("status");
            return string.IsNullOrWhiteSpace(status) ? "NotSpecified" : status.Trim();
        }

        private sealed record TriggerContractResult(
            bool IsSupported,
            string? TriggerName = null,
            string? TriggerType = null,
            string? TriggerKind = null,
            string? Reason = null);

        private static TriggerContractResult ResolveExplicitTriggerContract(
            string? clientData,
            bool isCompressed,
            string? requestedTriggerName)
        {
            if (isCompressed)
                return new TriggerContractResult(false, Reason: "Flow clientdata is compressed and trigger contract cannot be verified.");
            if (string.IsNullOrWhiteSpace(clientData))
                return new TriggerContractResult(false, Reason: "Flow clientdata is empty.");

            try
            {
                using var doc = JsonDocument.Parse(clientData);
                if (!doc.RootElement.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object ||
                    !props.TryGetProperty("definition", out var def) || def.ValueKind != JsonValueKind.Object ||
                    !def.TryGetProperty("triggers", out var triggers) || triggers.ValueKind != JsonValueKind.Object)
                {
                    return new TriggerContractResult(false, Reason: "Flow definition has no triggers section.");
                }

                var candidates = new List<(string Name, string Type, string? Kind)>();
                foreach (var trigger in triggers.EnumerateObject())
                {
                    if (trigger.Value.ValueKind != JsonValueKind.Object)
                        continue;

                    var tType = trigger.Value.TryGetProperty("type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
                        ? typeProp.GetString()?.Trim()
                        : null;
                    var tKind = trigger.Value.TryGetProperty("kind", out var kindProp) && kindProp.ValueKind == JsonValueKind.String
                        ? kindProp.GetString()?.Trim()
                        : null;

                    if (string.Equals(tType, "Request", StringComparison.OrdinalIgnoreCase))
                        candidates.Add((trigger.Name, tType!, tKind));
                }

                if (!string.IsNullOrWhiteSpace(requestedTriggerName))
                {
                    var match = candidates.FirstOrDefault(c =>
                        string.Equals(c.Name, requestedTriggerName, StringComparison.OrdinalIgnoreCase));
                    if (match.Name == null)
                        return new TriggerContractResult(false, Reason: $"Requested trigger '{requestedTriggerName}' is not an explicit Request trigger.");
                    return new TriggerContractResult(true, match.Name, match.Type, match.Kind);
                }

                if (candidates.Count == 0)
                    return new TriggerContractResult(false, Reason: "No explicit Request trigger (e.g., authorized HTTP Request or Manual trigger) found.");

                var first = candidates[0];
                return new TriggerContractResult(true, first.Name, first.Type, first.Kind);
            }
            catch (JsonException)
            {
                return new TriggerContractResult(false, Reason: "Flow clientdata is not valid JSON.");
            }
        }

        private static int? Option(Entity row, string attribute) =>
            row.GetAttributeValue<OptionSetValue>(attribute)?.Value;

        private static string EscapeXml(string value) =>
            value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&apos;").Replace("\"", "&quot;");
    }
}
