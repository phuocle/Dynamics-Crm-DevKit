using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DynamicsCrm.DevKit.TestMCP.Resources;

[McpServerResourceType]
public static class TestResources
{
    private const string EmbeddedDialogName = "DynamicsCrm.DevKit.TestMCP.App.dialog.html";

    [McpServerResource(
        UriTemplate = "ui://test-mcp/dialog.html",
        Name = "test_mcp_dialog_ui",
        Title = "Test MCP App Dialog UI",
        MimeType = "text/html;profile=mcp-app",
        IconSource = TestServerState.TealPngDataUri)]
    [McpMeta("ui", JsonValue = """{"prefersBorder":true}""")]
    [Description("Self-contained HTML UI for the test_mcp_app interactive dialog.")]
    public static string GetDialogHtml()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(EmbeddedDialogName);
        if (stream == null)
        {
            return "<!doctype html><html><body><p>Error: Embedded dialog.html not found.</p></body></html>";
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [McpServerResource(
        UriTemplate = "test://info",
        Name = "test_mcp_info",
        Title = "TestMCP Server Info",
        MimeType = "application/json",
        IconSource = TestServerState.TealPngDataUri)]
    [Description("Static JSON resource describing DynamicsCrm.DevKit.TestMCP.")]
    public static string GetServerInfo()
    {
        return JsonSerializer.Serialize(new
        {
            name = "DynamicsCrm.DevKit.TestMCP",
            version = "4.44.44.44",
            dataverseRequired = false,
            instructionsToken = TestServerState.InstructionsToken,
            features = new[]
            {
                "capabilities (test_mcp_capabilities)",
                "progress (test_mcp_process)",
                "elicitation form/url/advanced/confirm (test_mcp_elicitation, test_mcp_elicitation_url, test_mcp_elicitation_advanced, test_mcp_elicitation_url_required, test_mcp_confirm_dialog)",
                "mcp-app (test_mcp_app, test_mcp_app_pane, test_mcp_app_file, test_mcp_app_last_result)",
                "logging & setLevel (test_mcp_logging, test_mcp_logging_level)",
                "sampling (test_mcp_sampling)",
                "roots (test_mcp_roots)",
                "cancellation (test_mcp_cancellation)",
                "tool annotations (test_mcp_annotations_readonly / destructive)",
                "prompts (test_mcp_prompt, test_mcp_prompt_multi)",
                "resources & subscriptions (test://info, test://echo/{message}, test://counter, test://logo.png)",
                "completions (completion/complete)",
                "multimodal & rich content (test_mcp_image, test_mcp_audio, test_mcp_resource_blocks, test_mcp_content_annotations)",
                "outputSchema (test_mcp_output_schema)",
                "error handling (test_mcp_error)",
                "dynamic tools list_changed (test_mcp_dynamic_tool)",
                "icons (test_mcp_icons)",
                "tasks SEP-2663 (test_mcp_task)",
                "skills SEP-2640 (test-mcp-diagnostic)"
            }
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    [McpServerResource(
        UriTemplate = "test://echo/{message}",
        Name = "test_mcp_echo",
        Title = "TestMCP Echo Resource Template",
        MimeType = "text/plain",
        IconSource = TestServerState.TealPngDataUri)]
    [Description("Dynamic resource template that echoes the {message} URI parameter.")]
    public static string EchoResource(string message) => $"TestMCP Echo: {message}";

    [McpServerResource(
        UriTemplate = TestServerState.CounterResourceUri,
        Name = "test_mcp_counter",
        Title = "TestMCP Subscribable Counter",
        MimeType = "application/json",
        IconSource = TestServerState.TealPngDataUri)]
    [Description("Mutable counter resource for testing resources/subscribe and notifications/resources/updated (bump with test_mcp_counter_bump).")]
    public static string GetCounter()
    {
        var (value, updatedAtUtc) = TestServerState.GetCounter();
        return JsonSerializer.Serialize(new
        {
            uri = TestServerState.CounterResourceUri,
            counter = value,
            updatedAtUtc,
            isSubscribed = TestServerState.SubscribedResources.ContainsKey(TestServerState.CounterResourceUri)
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    [McpServerResource(
        UriTemplate = "test://logo.png",
        Name = "test_mcp_logo_png",
        Title = "TestMCP Binary Blob PNG",
        MimeType = "image/png",
        IconSource = TestServerState.TealPngDataUri)]
    [Description("Binary BlobResourceContents resource (64x64 solid teal PNG) for testing binary resource reading.")]
    public static BlobResourceContents GetLogoPng() =>
        BlobResourceContents.FromBytes(TestServerState.TealPngBytes, "test://logo.png", "image/png");
}
