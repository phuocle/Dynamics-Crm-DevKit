using System.ComponentModel;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;

namespace DynamicsCrm.DevKit.TestMCP.Prompts;

[McpServerPromptType]
public static class TestPrompts
{
    [McpServerPrompt(Name = "test_mcp_prompt", Title = "Test MCP Prompt", IconSource = TestServerState.TealPngDataUri)]
    [Description("Sample MCP prompt to verify prompts/list and prompts/get support in the AI client.")]
    public static ChatMessage TestPrompt(
        [Description("Optional topic to include in the prompt.")] string topic = "all MCP features")
    {
        return new ChatMessage(
            ChatRole.User,
            $"Run a diagnostic check for {topic} using the DynamicsCrm.DevKit.TestMCP tools (start with test_mcp_capabilities).");
    }

    [McpServerPrompt(Name = "test_mcp_prompt_multi", Title = "Test MCP Multi-Message Prompt", IconSource = TestServerState.TealPngDataUri)]
    [Description("Multi-message prompt with a required argument to verify required prompt args and multi-turn prompt messages.")]
    public static IEnumerable<ChatMessage> TestPromptMulti(
        [Description("Required target feature or client name to inspect.")] string target)
    {
        return
        [
            new ChatMessage(
                ChatRole.User,
                $"Prepare a verification summary for '{target}'."),
            new ChatMessage(
                ChatRole.Assistant,
                $"Understood. I will inspect '{target}' via DynamicsCrm.DevKit.TestMCP and keep the summary concise."),
            new ChatMessage(
                ChatRole.User,
                $"Proceed with checking '{target}' and report PASS/FAIL.")
        ];
    }
}
