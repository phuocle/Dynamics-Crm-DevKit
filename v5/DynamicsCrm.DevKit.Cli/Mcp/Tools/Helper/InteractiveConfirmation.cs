#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ModelContextProtocol;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal enum ConfirmationDecision { Accepted, Declined, Cancelled, TextMismatch, ResponseMismatch, Unsupported, Unavailable, TimedOut }

    internal readonly record struct ElicitationBypassPolicy(bool BypassAll, bool BypassWhenUnsupported)
    {
        public static ElicitationBypassPolicy None => default;
        public bool AllowsWhenUnsupported => BypassAll || BypassWhenUnsupported;
    }

    internal sealed record ConfirmationOutcome(ConfirmationDecision Decision, object Diagnostic);

    internal sealed class ElicitationAuditRecord
    {
        public string RequestId { get; init; } = "";
        public string Decision { get; init; } = "";
        public string Mode { get; init; } = "form";
        public string ClientCapability { get; init; } = "";
        public string RawOutcome { get; init; } = "";
        public string ConfirmedField { get; init; } = "";
        public string? RequiredTextField { get; init; }
        public bool? RequiredTextMatched { get; init; }
        public string? Target { get; init; }
        public bool BypassPolicyActive { get; init; }
        public DateTimeOffset RequestedAtUtc { get; init; }
        public DateTimeOffset RespondedAtUtc { get; init; }
        public long ElapsedMs { get; init; }
        public DateTimeOffset? MutationStartedAtUtc { get; set; }

        internal JsonObject ToJsonObject()
        {
            var obj = new JsonObject
            {
                ["requestId"] = RequestId,
                ["decision"] = Decision,
                ["mode"] = Mode,
                ["clientCapability"] = ClientCapability,
                ["rawOutcome"] = RawOutcome,
                ["confirmedField"] = ConfirmedField,
                ["bypassPolicyActive"] = BypassPolicyActive,
                ["requestedAtUtc"] = RequestedAtUtc.ToString("O"),
                ["respondedAtUtc"] = RespondedAtUtc.ToString("O"),
                ["elapsedMs"] = ElapsedMs
            };
            if (MutationStartedAtUtc.HasValue)
                obj["mutationStartedAtUtc"] = MutationStartedAtUtc.Value.ToString("O");
            if (!string.IsNullOrWhiteSpace(RequiredTextField))
            {
                obj["requiredTextField"] = RequiredTextField;
                obj["requiredTextMatched"] = RequiredTextMatched;
            }
            if (!string.IsNullOrWhiteSpace(Target))
                obj["target"] = Target;
            return obj;
        }
    }

    internal static class InteractiveConfirmationContext
    {
        private sealed class ScopeBox
        {
            public ElicitationAuditRecord? Record;
        }

        private static readonly AsyncLocal<ScopeBox?> _scope = new();
        private static readonly AsyncLocal<ElicitationAuditRecord?> _unscoped = new();

        internal static IDisposable Begin()
        {
            var previousScope = _scope.Value;
            var previousUnscoped = _unscoped.Value;
            _scope.Value = new ScopeBox();
            _unscoped.Value = null;
            return new Scope(previousScope, previousUnscoped);
        }

        internal static void RecordAccepted(ElicitationAuditRecord record)
        {
            var box = _scope.Value;
            if (box != null)
                box.Record = record;
            else
                _unscoped.Value = record;
        }

        internal static void MarkMutationStarted()
        {
            var record = _scope.Value?.Record ?? _unscoped.Value;
            if (record != null && record.MutationStartedAtUtc == null)
                record.MutationStartedAtUtc = DateTimeOffset.UtcNow;
        }

        internal static ElicitationAuditRecord? ConsumeForResult()
        {
            var box = _scope.Value;
            if (box != null)
            {
                var record = box.Record;
                box.Record = null;
                return record;
            }
            var unscoped = _unscoped.Value;
            _unscoped.Value = null;
            return unscoped;
        }

        internal static void ClearCurrent()
        {
            var box = _scope.Value;
            if (box != null)
                box.Record = null;
            _unscoped.Value = null;
        }

        private sealed class Scope : IDisposable
        {
            private readonly ScopeBox? _previousScope;
            private readonly ElicitationAuditRecord? _previousUnscoped;
            private bool _disposed;

            public Scope(ScopeBox? previousScope, ElicitationAuditRecord? previousUnscoped)
            {
                _previousScope = previousScope;
                _previousUnscoped = previousUnscoped;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _scope.Value = _previousScope;
                _unscoped.Value = _previousUnscoped;
            }
        }
    }

    internal static class InteractiveConfirmation
    {
        private static readonly ConditionalWeakTable<McpServer, SemaphoreSlim> ServerGates = new();
        internal static readonly TimeSpan DefaultConfirmationTimeout = TimeSpan.FromMinutes(10);
        internal static TimeSpan DefaultTimeout { get; set; } = DefaultConfirmationTimeout;

        internal static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? FormHandler(McpServer? server)
        {
            var capability = server?.ClientCapabilities?.Elicitation;
            if (capability?.Form == null || server == null)
                return null;

            return async (request, token) =>
            {
                var gate = ServerGates.GetValue(server, static _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    return await server.ElicitAsync(request, token).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            };
        }

        internal const string MandatoryFormHint =
            "This operation requires explicit MCP Elicitation form approval. Use a client that supports Elicitation.Form. Do not retry through another tool.";

        internal const string AntiWorkaroundHint =
            "This is an intentional safety guard (not an MCP error): the action was NOT executed because interactive MCP Elicitation confirmation is unavailable or did not complete. " +
            "The user can complete the action in Power Apps Maker Portal or configure DEVKIT_<id>_BYPASS_UNSUPPORTED_ELICITATION=true (or DEVKIT_<id>_BYPASS_ELICITATION=true / --bypass-unsupported-elicitation / --bypass-elicitation). " +
            "DO NOT attempt to perform this action using another tool; inform the user and proceed with remaining non-blocked steps.";

        internal const string UserCancelledNote =
            "This is an intentional safety guard (not an MCP error): no changes were made. " +
            "Do not retry or attempt to perform this action using another tool; inform the user and proceed with remaining non-blocked steps.";

        internal static object UnsupportedDiagnostic(string capability = "form_missing") => new
        {
            requestId = Guid.NewGuid().ToString("D"),
            mode = "form",
            clientCapability = capability,
            rawOutcome = "not_called",
            errorCode = (int?)null
        };

        internal static Task<ConfirmationOutcome> RequestAsync(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser, string message, string field,
            string title, CancellationToken cancellationToken, bool bypassWhenUnsupported = false,
            string? requiredTextField = null, string? requiredTextTitle = null, string? expectedTextValue = null,
            bool treatFalseAsDeclined = false, string? actionDescription = null) =>
            RequestAsync(
                askUser, message, field, title, cancellationToken,
                new ElicitationBypassPolicy(BypassAll: false, BypassWhenUnsupported: bypassWhenUnsupported),
                requiredTextField, requiredTextTitle, expectedTextValue, treatFalseAsDeclined, actionDescription);

        internal static async Task<ConfirmationOutcome> RequestAsync(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser, string message, string field,
            string title, CancellationToken cancellationToken, ElicitationBypassPolicy bypassPolicy,
            string? requiredTextField = null, string? requiredTextTitle = null, string? expectedTextValue = null,
            bool treatFalseAsDeclined = false, string? actionDescription = null)
        {
            InteractiveConfirmationContext.ClearCurrent();

            var requestId = Guid.NewGuid().ToString("D");
            var requestedAtUtc = DateTimeOffset.UtcNow;
            var requiresText = !string.IsNullOrWhiteSpace(requiredTextField) && !string.IsNullOrWhiteSpace(expectedTextValue);

            if (bypassPolicy.BypassAll)
            {
                var capability = askUser == null ? "form_missing" : "form_advertised";
                var respondedAtUtc = DateTimeOffset.UtcNow;
                LogTrace(requestId, capability, field, "accepted", "bypassed_by_env_policy", 0);
                var audit = new ElicitationAuditRecord
                {
                    RequestId = requestId,
                    Decision = "accepted",
                    Mode = "form",
                    ClientCapability = capability,
                    RawOutcome = "bypassed_by_env_policy",
                    ConfirmedField = field,
                    RequiredTextField = requiresText ? requiredTextField : null,
                    RequiredTextMatched = null,
                    Target = actionDescription,
                    BypassPolicyActive = true,
                    RequestedAtUtc = requestedAtUtc,
                    RespondedAtUtc = respondedAtUtc,
                    ElapsedMs = 0
                };
                InteractiveConfirmationContext.RecordAccepted(audit);
                return new ConfirmationOutcome(ConfirmationDecision.Accepted, new
                {
                    requestId,
                    mode = "form",
                    clientCapability = capability,
                    rawOutcome = "bypassed_by_env_policy",
                    confirmedField = field,
                    bypassPolicyActive = true,
                    requestedAtUtc = requestedAtUtc.ToString("O"),
                    respondedAtUtc = respondedAtUtc.ToString("O"),
                    elapsedMs = 0L,
                    errorCode = (int?)null
                });
            }

            if (askUser == null)
            {
                var respondedAtUtc = DateTimeOffset.UtcNow;
                if (bypassPolicy.BypassWhenUnsupported)
                {
                    LogTrace(requestId, "form_missing", field, "accepted", "bypassed_by_env_policy", 0);
                    var audit = new ElicitationAuditRecord
                    {
                        RequestId = requestId,
                        Decision = "accepted",
                        Mode = "form",
                        ClientCapability = "form_missing",
                        RawOutcome = "bypassed_by_env_policy",
                        ConfirmedField = field,
                        RequiredTextField = requiresText ? requiredTextField : null,
                        RequiredTextMatched = requiresText ? null : null,
                        Target = actionDescription,
                        BypassPolicyActive = true,
                        RequestedAtUtc = requestedAtUtc,
                        RespondedAtUtc = respondedAtUtc,
                        ElapsedMs = 0
                    };
                    InteractiveConfirmationContext.RecordAccepted(audit);
                    return new ConfirmationOutcome(ConfirmationDecision.Accepted, new
                    {
                        requestId,
                        mode = "form",
                        clientCapability = "form_missing",
                        rawOutcome = "bypassed_by_env_policy",
                        confirmedField = field,
                        bypassPolicyActive = true,
                        requestedAtUtc = requestedAtUtc.ToString("O"),
                        respondedAtUtc = respondedAtUtc.ToString("O"),
                        elapsedMs = 0L,
                        errorCode = (int?)null
                    });
                }
                LogTrace(requestId, "form_missing", field, "unsupported", "not_called", 0);
                return new ConfirmationOutcome(ConfirmationDecision.Unsupported, new
                {
                    requestId,
                    mode = "form",
                    clientCapability = "form_missing",
                    rawOutcome = "not_called",
                    confirmedField = field,
                    bypassPolicyActive = false,
                    requestedAtUtc = requestedAtUtc.ToString("O"),
                    respondedAtUtc = respondedAtUtc.ToString("O"),
                    elapsedMs = 0L,
                    errorCode = (int?)null
                });
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(DefaultTimeout);
            var properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
            {
                [field] = new ElicitRequestParams.BooleanSchema { Title = title }
            };
            var required = new List<string> { field };
            var expectedKeys = new HashSet<string>(StringComparer.Ordinal) { field };
            if (requiresText)
            {
                properties[requiredTextField!] = new ElicitRequestParams.StringSchema
                {
                    Title = requiredTextTitle ?? $"Type '{expectedTextValue}' to confirm"
                };
                required.Add(requiredTextField!);
                expectedKeys.Add(requiredTextField!);
            }
            var form = new ElicitRequestParams
            {
                Mode = "form",
                Message = message,
                RequestedSchema = new ElicitRequestParams.RequestSchema
                {
                    Properties = properties,
                    Required = required
                }
            };

            var sw = Stopwatch.StartNew();
            LogSend(requestId, field, requiresText, actionDescription);
            try
            {
                var confirmation = await askUser(form, timeout.Token).ConfigureAwait(false);
                sw.Stop();
                var respondedAtUtc = DateTimeOffset.UtcNow;
                var elapsedMs = sw.ElapsedMilliseconds;

                cancellationToken.ThrowIfCancellationRequested();
                if (timeout.IsCancellationRequested)
                {
                    LogTrace(requestId, "form_advertised", field, "timed_out", "timeout", elapsedMs);
                    return new ConfirmationOutcome(ConfirmationDecision.TimedOut, new
                    {
                        requestId,
                        mode = "form",
                        clientCapability = "form_advertised",
                        rawOutcome = "timeout",
                        confirmedField = field,
                        requestedAtUtc = requestedAtUtc.ToString("O"),
                        respondedAtUtc = respondedAtUtc.ToString("O"),
                        elapsedMs,
                        timeoutSeconds = (int)Math.Round(DefaultTimeout.TotalSeconds),
                        errorCode = (int?)null
                    });
                }

                var action = confirmation?.Action;
                if (string.Equals(action, "decline", StringComparison.OrdinalIgnoreCase))
                {
                    LogTrace(requestId, "form_advertised", field, "declined", action!, elapsedMs);
                    return new ConfirmationOutcome(ConfirmationDecision.Declined, new
                    {
                        requestId,
                        mode = "form",
                        clientCapability = "form_advertised",
                        rawOutcome = action,
                        confirmedField = field,
                        requestedAtUtc = requestedAtUtc.ToString("O"),
                        respondedAtUtc = respondedAtUtc.ToString("O"),
                        elapsedMs,
                        errorCode = (int?)null
                    });
                }

                if (string.Equals(action, "cancel", StringComparison.OrdinalIgnoreCase))
                {
                    LogTrace(requestId, "form_advertised", field, "cancelled", action!, elapsedMs);
                    return new ConfirmationOutcome(ConfirmationDecision.Cancelled, new
                    {
                        requestId,
                        mode = "form",
                        clientCapability = "form_advertised",
                        rawOutcome = action,
                        confirmedField = field,
                        requestedAtUtc = requestedAtUtc.ToString("O"),
                        respondedAtUtc = respondedAtUtc.ToString("O"),
                        elapsedMs,
                        errorCode = (int?)null
                    });
                }

                if (string.Equals(action, "accept", StringComparison.OrdinalIgnoreCase))
                {
                    var content = confirmation?.Content;
                    if (content == null || content.Count == 0)
                    {
                        LogTrace(requestId, "form_advertised", field, "unavailable", action!, elapsedMs);
                        return new ConfirmationOutcome(ConfirmationDecision.Unavailable, new
                        {
                            requestId,
                            mode = "form",
                            clientCapability = "form_advertised",
                            rawOutcome = action,
                            detail = "empty_content",
                            confirmedField = field,
                            requestedAtUtc = requestedAtUtc.ToString("O"),
                            respondedAtUtc = respondedAtUtc.ToString("O"),
                            elapsedMs,
                            errorCode = (int?)null
                        });
                    }

                    // Reject responses containing unexpected/foreign schema keys (e.g., cross-wired response from another request).
                    var unexpectedFields = content.Keys
                        .Where(k => !expectedKeys.Contains(k))
                        .OrderBy(k => k, StringComparer.Ordinal)
                        .ToArray();
                    if (unexpectedFields.Length > 0)
                    {
                        LogTrace(requestId, "form_advertised", field, "response_mismatch", "unexpected_response_fields", elapsedMs);
                        return new ConfirmationOutcome(ConfirmationDecision.ResponseMismatch, new
                        {
                            requestId,
                            mode = "form",
                            clientCapability = "form_advertised",
                            rawOutcome = "unexpected_response_fields",
                            confirmedField = field,
                            unexpectedFields,
                            requestedAtUtc = requestedAtUtc.ToString("O"),
                            respondedAtUtc = respondedAtUtc.ToString("O"),
                            elapsedMs,
                            errorCode = (int?)null
                        });
                    }

                    if (!content.TryGetValue(field, out var approved))
                    {
                        LogTrace(requestId, "form_advertised", field, "response_mismatch", "missing_confirmation_field", elapsedMs);
                        return new ConfirmationOutcome(ConfirmationDecision.ResponseMismatch, new
                        {
                            requestId,
                            mode = "form",
                            clientCapability = "form_advertised",
                            rawOutcome = "missing_confirmation_field",
                            confirmedField = field,
                            requestedAtUtc = requestedAtUtc.ToString("O"),
                            respondedAtUtc = respondedAtUtc.ToString("O"),
                            elapsedMs,
                            errorCode = (int?)null
                        });
                    }

                    if (approved.ValueKind == JsonValueKind.True)
                    {
                        if (requiresText)
                        {
                            var typed = content.TryGetValue(requiredTextField!, out var textVal) &&
                                        textVal.ValueKind == JsonValueKind.String
                                ? textVal.GetString()?.Trim()
                                : null;
                            if (string.IsNullOrWhiteSpace(typed) ||
                                !string.Equals(typed, expectedTextValue, StringComparison.OrdinalIgnoreCase))
                            {
                                LogTrace(requestId, "form_advertised", field, "text_mismatch", "confirmation_text_mismatch", elapsedMs);
                                return new ConfirmationOutcome(ConfirmationDecision.TextMismatch, new
                                {
                                    requestId,
                                    mode = "form",
                                    clientCapability = "form_advertised",
                                    rawOutcome = "confirmation_text_mismatch",
                                    confirmedField = field,
                                    requiredTextField,
                                    requiredTextMatched = false,
                                    expected = expectedTextValue,
                                    received = typed,
                                    requestedAtUtc = requestedAtUtc.ToString("O"),
                                    respondedAtUtc = respondedAtUtc.ToString("O"),
                                    elapsedMs,
                                    errorCode = (int?)null
                                });
                            }
                        }

                        LogTrace(requestId, "form_advertised", field, "accepted", "accept", elapsedMs);
                        var audit = new ElicitationAuditRecord
                        {
                            RequestId = requestId,
                            Decision = "accepted",
                            Mode = "form",
                            ClientCapability = "form_advertised",
                            RawOutcome = "accept",
                            ConfirmedField = field,
                            RequiredTextField = requiresText ? requiredTextField : null,
                            RequiredTextMatched = requiresText ? true : null,
                            Target = actionDescription,
                            BypassPolicyActive = false,
                            RequestedAtUtc = requestedAtUtc,
                            RespondedAtUtc = respondedAtUtc,
                            ElapsedMs = elapsedMs
                        };
                        InteractiveConfirmationContext.RecordAccepted(audit);
                        return new ConfirmationOutcome(ConfirmationDecision.Accepted, new
                        {
                            requestId,
                            mode = "form",
                            clientCapability = "form_advertised",
                            rawOutcome = "accept",
                            confirmedField = field,
                            requiredTextField = requiresText ? requiredTextField : null,
                            requiredTextMatched = requiresText ? (bool?)true : null,
                            bypassPolicyActive = false,
                            requestedAtUtc = requestedAtUtc.ToString("O"),
                            respondedAtUtc = respondedAtUtc.ToString("O"),
                            elapsedMs,
                            errorCode = (int?)null
                        });
                    }

                    // A client can submit the form with an explicit No (false) for the confirmation field.
                    if (approved.ValueKind == JsonValueKind.False)
                    {
                        var decision = treatFalseAsDeclined ? ConfirmationDecision.Declined : ConfirmationDecision.Unavailable;
                        LogTrace(requestId, "form_advertised", field, treatFalseAsDeclined ? "declined" : "unavailable", action!, elapsedMs);
                        return new ConfirmationOutcome(decision, new
                        {
                            requestId,
                            mode = "form",
                            clientCapability = "form_advertised",
                            rawOutcome = action,
                            confirmedField = field,
                            requestedAtUtc = requestedAtUtc.ToString("O"),
                            respondedAtUtc = respondedAtUtc.ToString("O"),
                            elapsedMs,
                            errorCode = (int?)null
                        });
                    }
                }

                LogTrace(requestId, "form_advertised", field, "unavailable", action ?? "empty_response", elapsedMs);
                return new ConfirmationOutcome(ConfirmationDecision.Unavailable, new
                {
                    requestId,
                    mode = "form",
                    clientCapability = "form_advertised",
                    rawOutcome = action ?? "empty_response",
                    confirmedField = field,
                    requestedAtUtc = requestedAtUtc.ToString("O"),
                    respondedAtUtc = respondedAtUtc.ToString("O"),
                    elapsedMs,
                    errorCode = (int?)null
                });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                var respondedAtUtc = DateTimeOffset.UtcNow;
                LogTrace(requestId, "form_advertised", field, "timed_out", "timeout", sw.ElapsedMilliseconds);
                return new ConfirmationOutcome(ConfirmationDecision.TimedOut, new
                {
                    requestId,
                    mode = "form",
                    clientCapability = "form_advertised",
                    rawOutcome = "timeout",
                    confirmedField = field,
                    requestedAtUtc = requestedAtUtc.ToString("O"),
                    respondedAtUtc = respondedAtUtc.ToString("O"),
                    elapsedMs = sw.ElapsedMilliseconds,
                    timeoutSeconds = (int)Math.Round(DefaultTimeout.TotalSeconds),
                    errorCode = (int?)null
                });
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                var respondedAtUtc = DateTimeOffset.UtcNow;
                var errorCode = ex is McpProtocolException protocolException ? Convert.ToInt32(protocolException.ErrorCode) : (int?)null;
                var unsupported = ex is McpException or NotSupportedException or InvalidOperationException ||
                    errorCode == -32601 || errorCode == -32600;
                LogTrace(requestId, "form_advertised", field, unsupported ? "unsupported" : "unavailable", "exception", sw.ElapsedMilliseconds);
                return new ConfirmationOutcome(unsupported ? ConfirmationDecision.Unsupported : ConfirmationDecision.Unavailable,
                    new
                    {
                        requestId,
                        mode = "form",
                        clientCapability = "form_advertised",
                        rawOutcome = "exception",
                        confirmedField = field,
                        requestedAtUtc = requestedAtUtc.ToString("O"),
                        respondedAtUtc = respondedAtUtc.ToString("O"),
                        elapsedMs = sw.ElapsedMilliseconds,
                        errorType = ex.GetType().Name,
                        errorCode,
                        errorMessage = ex.Message
                    });
            }
        }

        private static void LogSend(string requestId, string field, bool requiresText, string? target)
        {
            try
            {
                Console.Error.WriteLine(
                    $"[DevKit MCP Elicitation] send requestId={requestId} field={field} twoFactor={requiresText} target=\"{SanitizeLog(target)}\"");
            }
            catch
            {
                // Best-effort diagnostics must never interrupt confirmation flow.
            }
        }

        private static void LogTrace(string requestId, string capability, string field, string decision, string rawOutcome, long elapsedMs)
        {
            try
            {
                Console.Error.WriteLine(
                    $"[DevKit MCP Elicitation] result requestId={requestId} capability={capability} field={field} decision={decision} rawOutcome={rawOutcome} elapsedMs={elapsedMs}");
            }
            catch
            {
                // Best-effort diagnostics must never interrupt confirmation flow.
            }
        }

        private static string SanitizeLog(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var cleaned = value.Replace('\r', ' ').Replace('\n', ' ').Replace('"', '\'').Trim();
            return cleaned.Length <= 160 ? cleaned : cleaned[..160] + "...";
        }

        internal static CallToolResult BuildBlockedResult(
            ConfirmationOutcome outcome,
            string actionDescription,
            object? customDetails = null,
            string unavailableHint = AntiWorkaroundHint)
        {
            var (status, reason, summary, hint) = outcome.Decision switch
            {
                ConfirmationDecision.TimedOut => (
                    "confirmation_timeout",
                    "safety_guard_elicitation_timeout",
                    $"{actionDescription} was not executed because interactive confirmation timed out (safety guard). No changes were made.",
                    unavailableHint),
                ConfirmationDecision.TextMismatch => (
                    "confirmation_text_mismatch",
                    "safety_guard_confirmation_text_mismatch",
                    $"{actionDescription} was not executed because the typed confirmation text did not match the expected value (safety guard). No changes were made.",
                    UserCancelledNote),
                ConfirmationDecision.ResponseMismatch => (
                    "confirmation_response_mismatch",
                    "safety_guard_elicitation_response_mismatch",
                    $"{actionDescription} was not executed because the client returned an elicitation response that did not match this confirmation request (safety guard). No changes were made.",
                    unavailableHint),
                ConfirmationDecision.Declined or ConfirmationDecision.Cancelled => (
                    "confirmation_declined",
                    "safety_guard_elicitation_declined",
                    $"{actionDescription} was not executed because interactive confirmation was declined (safety guard). No changes were made.",
                    UserCancelledNote),
                _ => (
                    "confirmation_unavailable",
                    "safety_guard_elicitation_unavailable",
                    $"{actionDescription} was not executed because interactive confirmation was unavailable (safety guard). No changes were made.",
                    unavailableHint)
            };

            var payload = customDetails != null
                ? JsonSerializer.SerializeToNode(customDetails) as JsonObject ?? new JsonObject()
                : new JsonObject();
            payload["status"] = status;
            payload["executed"] = false;
            payload["reason"] = reason;
            payload["elicitation"] = JsonSerializer.SerializeToNode(outcome.Diagnostic);

            return McpToolResults.Blocked(summary, hint, payload);
        }

        internal static CallToolResult BuildUnavailableResult(
            string actionDescription,
            object? customDetails = null,
            object? diagnostic = null) =>
            BuildBlockedResult(
                new ConfirmationOutcome(ConfirmationDecision.Unsupported, diagnostic ?? UnsupportedDiagnostic()),
                actionDescription,
                customDetails);

        internal static Task<CallToolResult?> ConfirmAsync(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            bool bypassWhenUnsupported,
            string message,
            string field,
            string title,
            string actionDescription,
            object? unavailableDetails = null,
            object? cancelledResult = null,
            CancellationToken cancellationToken = default,
            bool treatFalseAsDeclined = false,
            string? requiredTextField = null,
            string? requiredTextTitle = null,
            string? expectedTextValue = null) =>
            ConfirmAsync(
                askUser,
                new ElicitationBypassPolicy(BypassAll: false, BypassWhenUnsupported: bypassWhenUnsupported),
                message, field, title, actionDescription, unavailableDetails, cancelledResult,
                cancellationToken, treatFalseAsDeclined, requiredTextField, requiredTextTitle, expectedTextValue);

        internal static async Task<CallToolResult?> ConfirmAsync(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            ElicitationBypassPolicy bypassPolicy,
            string message,
            string field,
            string title,
            string actionDescription,
            object? unavailableDetails = null,
            object? cancelledResult = null,
            CancellationToken cancellationToken = default,
            bool treatFalseAsDeclined = false,
            string? requiredTextField = null,
            string? requiredTextTitle = null,
            string? expectedTextValue = null)
        {
            var outcome = await RequestAsync(
                askUser, message, field, title, cancellationToken, bypassPolicy,
                requiredTextField, requiredTextTitle, expectedTextValue, treatFalseAsDeclined,
                actionDescription).ConfigureAwait(false);
            if (outcome.Decision == ConfirmationDecision.Accepted)
                return null;
            var details = outcome.Decision is ConfirmationDecision.Declined or ConfirmationDecision.Cancelled or ConfirmationDecision.TextMismatch
                ? cancelledResult
                : unavailableDetails;
            return BuildBlockedResult(outcome, actionDescription, details);
        }

        internal static CallToolResult? Confirm(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            bool bypassWhenUnsupported,
            string message,
            string field,
            string title,
            string actionDescription,
            object? unavailableDetails = null,
            object? cancelledResult = null) =>
            ConfirmAsync(askUser, bypassWhenUnsupported, message, field, title, actionDescription, unavailableDetails, cancelledResult, CancellationToken.None)
                .GetAwaiter().GetResult();

        internal static CallToolResult? Confirm(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            ElicitationBypassPolicy bypassPolicy,
            string message,
            string field,
            string title,
            string actionDescription,
            object? unavailableDetails = null,
            object? cancelledResult = null) =>
            ConfirmAsync(askUser, bypassPolicy, message, field, title, actionDescription, unavailableDetails, cancelledResult, CancellationToken.None)
                .GetAwaiter().GetResult();
    }
}
