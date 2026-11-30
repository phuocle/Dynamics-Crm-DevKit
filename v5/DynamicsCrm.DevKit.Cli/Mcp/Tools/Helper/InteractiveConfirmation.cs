#nullable enable
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal enum ConfirmationDecision { Accepted, Declined, Unavailable }

    internal static class InteractiveConfirmation
    {
        internal static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? FormHandler(McpServer? server)
        {
            var capability = server?.ClientCapabilities?.Elicitation;
            // Empty capability objects represent form-only clients in the original protocol.
            return capability != null && (capability.Form != null || capability.Url == null)
                ? async (request, token) => await server!.ElicitAsync(request, token).ConfigureAwait(false)
                : null;
        }

        internal static async Task<ConfirmationDecision> RequestAsync(
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> askUser, string message, string field,
            string title, CancellationToken cancellationToken)
        {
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
                return !timeout.IsCancellationRequested && confirmation?.Action == "accept" &&
                    confirmation.Content?.TryGetValue(field, out var approved) == true && approved.ValueKind == JsonValueKind.True
                    ? ConfirmationDecision.Accepted
                    : ConfirmationDecision.Declined;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return ConfirmationDecision.Unavailable;
            }
        }
    }
}
