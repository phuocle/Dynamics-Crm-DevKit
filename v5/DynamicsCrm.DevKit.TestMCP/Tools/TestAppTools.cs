using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DynamicsCrm.DevKit.TestMCP.Tools;

[McpServerToolType]
public static class TestAppTools
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static DialogSubmission? _lastSubmission;

    public sealed record DialogSubmission(
        string Action,
        string? TextValue,
        bool SingleCheckbox,
        string[] MultiCheckboxes,
        DateTime SubmittedAtUtc);

    [McpServerTool(Name = "test_mcp_app", Title = "Test MCP App Dialog", ReadOnly = true)]
    [McpMeta("ui", JsonValue = """{"resourceUri":"ui://test-mcp/dialog.html"}""")]
    [McpMeta("ui/resourceUri", "ui://test-mcp/dialog.html")]
    [Description("Opens an interactive MCP App dialog (ui://test-mcp/dialog.html) with a textbox, single checkbox, multiple checkboxes, OK button, and Cancel button. Use when the user asks to 'test mcp app'.")]
    public static CallToolResult TestMcpApp(
        [Description("Optional dialog title.")] string? title = null,
        [Description("Optional default text in the textbox.")] string? defaultText = null)
    {
        var payload = new
        {
            dialogTitle = string.IsNullOrWhiteSpace(title) ? "MCP App Test Dialog" : title,
            defaultText = defaultText ?? "Hello MCP App",
            singleCheckboxLabel = "Enable confirmation flag",
            singleCheckboxDefault = true,
            multiCheckboxOptions = new[]
            {
                "Option A - Progress",
                "Option B - Elicitation",
                "Option C - Logging",
                "Option D - Sampling"
            },
            serverTimeUtc = DateTime.UtcNow,
            lastSubmission = _lastSubmission
        };

        return new CallToolResult
        {
            Content =
            [
                new TextContentBlock
                {
                    Text = "MCP App dialog opened (ui://test-mcp/dialog.html). Waiting for user input (OK or Cancel) in the interactive UI."
                }
            ],
            StructuredContent = JsonSerializer.SerializeToElement(payload)
        };
    }

    [McpServerTool(Name = "test_mcp_app_submit", Title = "Submit MCP App Dialog")]
    [McpMeta("ui", JsonValue = """{"visibility":["app"]}""")]
    [Description("App-only tool invoked by the MCP App dialog when the user clicks OK or Cancel.")]
    public static CallToolResult SubmitDialog(
        [Description("Button clicked: 'ok' or 'cancel'.")] string action,
        [Description("Text entered in the textbox.")] string? textValue = null,
        [Description("State of the single checkbox.")] bool singleCheckbox = false,
        [Description("Selected items from the multiple checkboxes.")] string[]? multiCheckboxes = null)
    {
        var submission = new DialogSubmission(
            Action: action,
            TextValue: textValue,
            SingleCheckbox: singleCheckbox,
            MultiCheckboxes: multiCheckboxes ?? [],
            SubmittedAtUtc: DateTime.UtcNow);

        _lastSubmission = submission;

        return new CallToolResult
        {
            Content =
            [
                new TextContentBlock
                {
                    Text = JsonSerializer.Serialize(new { saved = true, submission }, JsonOptions)
                }
            ],
            StructuredContent = JsonSerializer.SerializeToElement(new { saved = true, submission })
        };
    }

    [McpServerTool(Name = "test_mcp_app_last_result", Title = "Get Last MCP App Dialog Submission", ReadOnly = true)]
    [Description("Returns the last value submitted from the test_mcp_app dialog (or null if none yet).")]
    public static string GetLastSubmission()
    {
        return JsonSerializer.Serialize(new
        {
            hasSubmission = _lastSubmission != null,
            lastSubmission = _lastSubmission
        }, JsonOptions);
    }

    [McpServerTool(Name = "test_mcp_app_pane", Title = "TestMCP Dialog (Side Pane)", ReadOnly = true)]
    [McpMeta("ui", JsonValue = """{"resourceUri":"ui://test-mcp/dialog.html"}""")]
    [McpMeta("com.google.antigravity/ui", JsonValue = """{"entrypoints":[{"type":"aux_pane","title":"TestMCP Dialog"},{"type":"global","title":"TestMCP Dialog"}]}""")]
    [Description("Opens the MCP App dialog configured with Antigravity aux_pane and global entrypoints.")]
    public static CallToolResult TestMcpAppPane() =>
        TestMcpApp("MCP App Side Pane / Global Dialog", "Opened via aux_pane / global entrypoint");

    [McpServerTool(Name = "test_mcp_app_file", Title = "TestMCP Dialog (File Entrypoint)", ReadOnly = true)]
    [McpMeta("ui", JsonValue = """{"resourceUri":"ui://test-mcp/dialog.html"}""")]
    [McpMeta("com.google.antigravity/ui", JsonValue = """{"entrypoints":[{"type":"file","title":"TestMCP File App"}]}""")]
    [Description("Opens the MCP App dialog configured with Antigravity 'file' entrypoint.")]
    public static CallToolResult TestMcpAppFile() =>
        TestMcpApp("MCP App File Entrypoint Dialog", "Opened via file entrypoint");
}
