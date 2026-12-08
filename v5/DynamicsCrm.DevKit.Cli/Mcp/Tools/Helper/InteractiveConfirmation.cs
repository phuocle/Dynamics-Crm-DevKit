#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ModelContextProtocol;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal enum ConfirmationDecision { Accepted, Declined, Cancelled, TextMismatch, Unsupported, Unavailable, TimedOut }

    internal sealed record ConfirmationOutcome(ConfirmationDecision Decision, object Diagnostic);

    internal static class InteractiveConfirmation
    {
        internal static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? FormHandler(McpServer? server)
        {
            var capability = server?.ClientCapabilities?.Elicitation;
            return capability?.Form != null
                ? async (request, token) => await server!.ElicitAsync(request, token).ConfigureAwait(false)
                : null;
        }

        internal const string AntiWorkaroundHint =
            "This is an intentional safety guard (not an MCP error): the action was NOT executed because interactive MCP Elicitation confirmation is unavailable or did not complete. " +
            "The user can complete the action in Power Apps Maker Portal or configure DEVKIT_<id>_BYPASS_ELICITATION=true (or --bypass-elicitation). " +
            "DO NOT attempt to perform this action using another tool; inform the user and proceed with remaining non-blocked steps.";

        internal const string UserCancelledNote =
            "This is an intentional safety guard (not an MCP error): no changes were made. " +
            "Do not retry or attempt to perform this action using another tool; inform the user and proceed with remaining non-blocked steps.";

        internal static object UnsupportedDiagnostic(string capability = "form_missing") => new
        {
            clientCapability = capability,
            rawOutcome = "not_called",
            errorCode = (int?)null
        };

        internal static async Task<ConfirmationOutcome> RequestAsync(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser, string message, string field,
            string title, CancellationToken cancellationToken, bool bypassWhenUnsupported = false,
            string? requiredTextField = null, string? requiredTextTitle = null, string? expectedTextValue = null,
            bool treatFalseAsDeclined = false)
        {
            if (askUser == null)
            {
                if (bypassWhenUnsupported)
                    return new ConfirmationOutcome(ConfirmationDecision.Accepted, new
                    {
                        clientCapability = "form_missing",
                        rawOutcome = "bypassed_by_env_policy",
                        errorCode = (int?)null
                    });
                return new ConfirmationOutcome(ConfirmationDecision.Unsupported, UnsupportedDiagnostic());
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
            {
                [field] = new ElicitRequestParams.BooleanSchema { Title = title }
            };
            var required = new List<string> { field };
            if (!string.IsNullOrWhiteSpace(requiredTextField) && !string.IsNullOrWhiteSpace(expectedTextValue))
            {
                properties[requiredTextField] = new ElicitRequestParams.StringSchema
                {
                    Title = requiredTextTitle ?? $"Type '{expectedTextValue}' to confirm"
                };
                required.Add(requiredTextField);
            }
            var form = new ElicitRequestParams
            {
                Message = message,
                RequestedSchema = new ElicitRequestParams.RequestSchema
                {
                    Properties = properties,
                    Required = required
                }
            };
            try
            {
                var confirmation = await askUser(form, timeout.Token).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (timeout.IsCancellationRequested)
                    return new ConfirmationOutcome(ConfirmationDecision.TimedOut, new
                    {
                        clientCapability = "form_advertised",
                        rawOutcome = "timeout",
                        errorCode = (int?)null
                    });

                var action = confirmation?.Action;
                if (string.Equals(action, "accept", StringComparison.OrdinalIgnoreCase) &&
                    confirmation?.Content?.TryGetValue(field, out var approved) == true && approved.ValueKind == JsonValueKind.True)
                {
                    if (!string.IsNullOrWhiteSpace(requiredTextField) && !string.IsNullOrWhiteSpace(expectedTextValue))
                    {
                        var typed = confirmation.Content.TryGetValue(requiredTextField, out var textVal) &&
                                    textVal.ValueKind == JsonValueKind.String
                            ? textVal.GetString()?.Trim()
                            : null;
                        if (!string.Equals(typed, expectedTextValue, StringComparison.OrdinalIgnoreCase))
                            return new ConfirmationOutcome(ConfirmationDecision.TextMismatch, new
                            {
                                clientCapability = "form_advertised",
                                rawOutcome = "confirmation_text_mismatch",
                                expected = expectedTextValue,
                                received = typed,
                                errorCode = (int?)null
                            });
                    }
                    return new ConfirmationOutcome(ConfirmationDecision.Accepted, new
                    {
                        clientCapability = "form_advertised", rawOutcome = "accept", errorCode = (int?)null
                    });
                }

                // A client can submit the form with an explicit No for the confirmation field.
                if (string.Equals(action, "decline", StringComparison.OrdinalIgnoreCase) ||
                    (treatFalseAsDeclined && string.Equals(action, "accept", StringComparison.OrdinalIgnoreCase) &&
                     confirmation?.Content?.TryGetValue(field, out var declined) == true && declined.ValueKind == JsonValueKind.False))
                    return new ConfirmationOutcome(ConfirmationDecision.Declined, new
                    {
                        clientCapability = "form_advertised", rawOutcome = action, errorCode = (int?)null
                    });

                if (string.Equals(action, "cancel", StringComparison.OrdinalIgnoreCase))
                    return new ConfirmationOutcome(ConfirmationDecision.Cancelled, new
                    {
                        clientCapability = "form_advertised", rawOutcome = action, errorCode = (int?)null
                    });

                return new ConfirmationOutcome(ConfirmationDecision.Unavailable, new
                {
                    clientCapability = "form_advertised",
                    rawOutcome = action ?? "empty_response",
                    errorCode = (int?)null
                });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new ConfirmationOutcome(ConfirmationDecision.TimedOut, new
                {
                    clientCapability = "form_advertised",
                    rawOutcome = "timeout",
                    errorCode = (int?)null
                });
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                var errorCode = ex is McpProtocolException protocolException ? Convert.ToInt32(protocolException.ErrorCode) : (int?)null;
                var unsupported = ex is McpException or NotSupportedException or InvalidOperationException ||
                    errorCode == -32601 || errorCode == -32600;
                return new ConfirmationOutcome(unsupported ? ConfirmationDecision.Unsupported : ConfirmationDecision.Unavailable,
                    new
                    {
                        clientCapability = "form_advertised",
                        rawOutcome = "exception",
                        errorType = ex.GetType().Name,
                        errorCode,
                        errorMessage = ex.Message
                    });
            }
        }

        internal static CallToolResult BuildBlockedResult(
            ConfirmationOutcome outcome,
            string actionDescription,
            object? customDetails = null)
        {
            var (status, reason, summary, hint) = outcome.Decision switch
            {
                ConfirmationDecision.TimedOut => (
                    "confirmation_timeout",
                    "safety_guard_elicitation_timeout",
                    $"{actionDescription} was not executed because interactive confirmation timed out (safety guard). No changes were made.",
                    AntiWorkaroundHint),
                ConfirmationDecision.TextMismatch => (
                    "confirmation_text_mismatch",
                    "safety_guard_confirmation_text_mismatch",
                    $"{actionDescription} was not executed because the typed confirmation text did not match the expected value (safety guard). No changes were made.",
                    UserCancelledNote),
                ConfirmationDecision.Declined or ConfirmationDecision.Cancelled => (
                    "confirmation_declined",
                    "safety_guard_elicitation_declined",
                    $"{actionDescription} was not executed because interactive confirmation was declined (safety guard). No changes were made.",
                    UserCancelledNote),
                _ => (
                    "confirmation_unavailable",
                    "safety_guard_elicitation_unavailable",
                    $"{actionDescription} was not executed because interactive confirmation was unavailable (safety guard). No changes were made.",
                    AntiWorkaroundHint)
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

        internal static async Task<CallToolResult?> ConfirmAsync(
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
            string? expectedTextValue = null)
        {
            var outcome = await RequestAsync(
                askUser, message, field, title, cancellationToken, bypassWhenUnsupported,
                requiredTextField, requiredTextTitle, expectedTextValue, treatFalseAsDeclined).ConfigureAwait(false);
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
    }
}
