#nullable enable
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Best-effort MCP notifications/progress helper for long-running operations.
    /// Safely no-ops when the client does not supply a progressToken or server is unavailable.
    /// </summary>
    internal static class McpProgressHelper
    {
        internal static async Task ReportAsync(
            McpServer? server,
            ProgressToken? progressToken,
            double progress,
            double? total = null,
            string? message = null,
            CancellationToken cancellationToken = default)
        {
            if (server == null || progressToken == null)
                return;

            try
            {
                await server.SendNotificationAsync(
                    NotificationMethods.ProgressNotification,
                    new ProgressNotificationParams
                    {
                        ProgressToken = progressToken.Value,
                        Progress = new ProgressNotificationValue
                        {
                            Progress = (float)progress,
                            Total = total.HasValue ? (float)total.Value : null,
                            Message = message
                        }
                    },
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Progress reporting is best-effort and must never fail the underlying tool call.
            }
        }
    }
}
