#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ModelContextProtocol;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal enum ConfirmationDecision { Accepted, Declined, Cancelled, Unsupported, Unavailable }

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
            "This action was NOT executed because interactive MCP Elicitation confirmation is unsupported or did not complete. " +
            "Report this block to the user and DO NOT attempt to perform this action using another tool.";

        internal const string UserCancelledNote =
            "No changes were made. Do not retry or attempt to perform this action using another tool.";

        internal static object UnsupportedDiagnostic(string capability = "form_missing") => new
        {
            clientCapability = capability,
            rawOutcome = "not_called",
            errorCode = (int?)null
        };

        internal static async Task<ConfirmationOutcome> RequestAsync(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser, string message, string field,
            string title, CancellationToken cancellationToken, bool bypassWhenUnsupported = false)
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
            var form = new ElicitRequestParams
            {
                Message = message,
                RequestedSchema = new ElicitRequestParams.RequestSchema
                {
                    Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                    {
                        [field] = new ElicitRequestParams.BooleanSchema { Title = title }
                    },
                    Required = [field]
                }
            };
            try
            {
                var confirmation = await askUser(form, timeout.Token).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (timeout.IsCancellationRequested)
                    return new ConfirmationOutcome(ConfirmationDecision.Unavailable, new
                    {
                        clientCapability = "form_advertised",
                        rawOutcome = "timeout",
                        errorCode = (int?)null
                    });

                var action = confirmation?.Action;
                if (string.Equals(action, "accept", StringComparison.OrdinalIgnoreCase) &&
                    confirmation?.Content?.TryGetValue(field, out var approved) == true && approved.ValueKind == JsonValueKind.True)
                    return new ConfirmationOutcome(ConfirmationDecision.Accepted, new
                    {
                        clientCapability = "form_advertised", rawOutcome = "accept", errorCode = (int?)null
                    });

                if (string.Equals(action, "decline", StringComparison.OrdinalIgnoreCase))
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
    }
}
