using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DynamicsCrm.DevKit.TestMCP;

internal static class Program
{
    private static readonly string[] PromptTopics =
    [
        "all MCP features",
        "progress and cancellation",
        "elicitation form and url",
        "mcp apps ui",
        "resources and completions",
        "tasks and skills"
    ];

    private static readonly string[] EchoMessages =
    [
        "hello-mcp",
        "capabilities-check",
        "completion-works",
        "devkit-v5"
    ];

    private static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Logging.AddConsole(options =>
        {
            options.LogToStandardErrorThreshold = LogLevel.Trace;
        });

        var diagnosticSkill = McpServerSkillPackage.Create(
        [
            McpServerSkillFile.FromText(
                "SKILL.md",
                """
                ---
                name: test-mcp-diagnostic
                description: Diagnostic skill exposed by DynamicsCrm.DevKit.TestMCP to test the MCP Skills extension (SEP-2640).
                ---
                # TestMCP Diagnostic Skill

                Use `test_mcp_capabilities` first to inspect negotiated protocol version, client capabilities, and extensions.
                """,
                "text/markdown")
        ]);

        builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new()
                {
                    Name = "DynamicsCrm.DevKit.TestMCP",
                    Version = "4.44.44.44",
                    Icons =
                    [
                        new Icon
                        {
                            Source = TestServerState.TealPngDataUri,
                            MimeType = "image/png",
                            Sizes = ["64x64"]
                        }
                    ]
                };
                options.ServerInstructions =
                    $"Standalone MCP protocol test server (no Dataverse connection required). " +
                    $"[TESTMCP_INSTRUCTIONS_TOKEN={TestServerState.InstructionsToken}] " +
                    "Use this server to test MCP features across AI clients: " +
                    "Capabilities (test_mcp_capabilities), Progress (test_mcp_process), " +
                    "Elicitation Form/URL/Advanced/Confirm (test_mcp_elicitation, test_mcp_elicitation_url, test_mcp_elicitation_advanced, test_mcp_elicitation_url_required, test_mcp_confirm_dialog), " +
                    "MCP App (test_mcp_app, test_mcp_app_pane, test_mcp_app_file, test_mcp_app_last_result), " +
                    "Logging (test_mcp_logging, test_mcp_logging_level), Sampling (test_mcp_sampling), Roots (test_mcp_roots), " +
                    "Cancellation (test_mcp_cancellation), Annotations (test_mcp_annotations_*), " +
                    "Multimodal & Rich Content (test_mcp_image, test_mcp_audio, test_mcp_resource_blocks, test_mcp_content_annotations), " +
                    "Output Schema & StructuredContent (test_mcp_output_schema, test_mcp_structured_content, test_mcp_structured_content_schema), Error Handling (test_mcp_error), " +
                    "Dynamic Tools (test_mcp_dynamic_tool), Resource Subscriptions (test_mcp_counter_bump), " +
                    "Icons (test_mcp_icons), MCP Tasks (test_mcp_task), MCP Skills (test-mcp-diagnostic), and " +
                    "Checklist Recording (test_mcp_record_result).";
            })
            .WithStdioServerTransport()
            .WithToolsFromAssembly()
            .WithResourcesFromAssembly()
            .WithPromptsFromAssembly()
            .WithCompleteHandler((request, _) =>
            {
                var prefix = request.Params?.Argument?.Value ?? "";
                var argName = request.Params?.Argument?.Name ?? "";
                string[] candidates = request.Params?.Ref switch
                {
                    PromptReference promptRef when promptRef.Name is "test_mcp_prompt" or "test_mcp_prompt_multi"
                        => PromptTopics,
                    ResourceTemplateReference resourceRef when resourceRef.Uri == "test://echo/{message}" || argName == "message"
                        => EchoMessages,
                    _ => []
                };

                var matched = candidates
                    .Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                return ValueTask.FromResult(new CompleteResult
                {
                    Completion = new Completion
                    {
                        Values = matched,
                        Total = matched.Length,
                        HasMore = false
                    }
                });
            })
            .WithSubscribeToResourcesHandler((request, _) =>
            {
                var uri = request.Params?.Uri;
                if (!string.IsNullOrWhiteSpace(uri))
                {
                    TestServerState.SubscribedResources[uri] = 1;
                }
                return ValueTask.FromResult(new EmptyResult());
            })
            .WithUnsubscribeFromResourcesHandler((request, ct) =>
            {
                var uri = request.Params?.Uri;
                if (!string.IsNullOrWhiteSpace(uri))
                {
                    TestServerState.SubscribedResources.TryRemove(uri, out _);
                }
                return ValueTask.FromResult(new EmptyResult());
            })
            .WithSetLoggingLevelHandler((_, _) => ValueTask.FromResult(new EmptyResult()))
            .WithTasks(new InMemoryMcpTaskStore(), taskOptions =>
            {
                taskOptions.ExecutionModeSelector = context =>
                    context.Params?.Name == "test_mcp_task"
                        ? McpTaskExecutionMode.Optional
                        : McpTaskExecutionMode.Synchronous;
            })
            .WithSkillPackages([diagnosticSkill]);

        using var host = builder.Build();
        await host.RunAsync();
    }
}
