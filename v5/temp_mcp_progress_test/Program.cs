using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.ComponentModel;

var builder = Host.CreateEmptyApplicationBuilder(settings: null);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation
        {
            Name = "temp-mcp-progress-test",
            Version = "1.0.0"
        };
    })
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();

[McpServerToolType]
public static class ProgressTestTools
{
    [McpServerTool(Name = "test_mcp_progress", ReadOnly = true)]
    [Description("Test MCP progress notifications (notifications/progress). Runs 5 steps (5s each), reports progress if the client supplies a progressToken, and returns diagnostic details.")]
    public static async Task<string> TestMcpProgressAsync(
        McpServer server,
        RequestContext<CallToolRequestParams> requestContext,
        [Description("Number of steps (default 5, 5 seconds per step)")] int steps = 5,
        CancellationToken cancellationToken = default)
    {
        if (steps < 1) steps = 1;
        if (steps > 20) steps = 20;

        var progressToken = requestContext.Params?.ProgressToken;
        var hasToken = progressToken != null;
        var sentCount = 0;

        for (var i = 1; i <= steps; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (hasToken && progressToken != null)
            {
                await server.SendNotificationAsync(
                    NotificationMethods.ProgressNotification,
                    new ProgressNotificationParams
                    {
                        ProgressToken = progressToken.Value,
                        Progress = new ProgressNotificationValue
                        {
                            Progress = i,
                            Total = steps,
                            Message = $"[Test MCP Progress] Step {i}/{steps} ({i * 100 / steps}%)"
                        }
                    },
                    cancellationToken: cancellationToken);
                sentCount++;
            }

            await Task.Delay(5000, cancellationToken);
        }

        return $"Done {steps} steps. Client supplied progressToken: {hasToken} (token={progressToken?.ToString() ?? "null"}), notifications/progress sent: {sentCount}/{steps}.";
    }
}
