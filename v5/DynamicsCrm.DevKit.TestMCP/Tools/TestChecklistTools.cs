using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace DynamicsCrm.DevKit.TestMCP.Tools;

[McpServerToolType]
public static class TestChecklistTools
{
    private static readonly string[] ClientColumns =
    [
        "Antigravity",
        "Claude Desktop",
        "Claude CLI",
        "Codex App",
        "Copilot (VS Ext)",
        "ZCode"
    ];

    [McpServerTool(Name = "test_mcp_record_result", Title = "Record MCP Test Result", ReadOnly = false, Idempotent = true)]
    [Description("Records a test result and status ([x] pass or [-] fail) into MCP_CLIENT_TEST_CHECKLIST.md for a given client and feature.")]
    public static string RecordResult(
        McpServer server,
        [Description("Feature name matching Summary table / checklist item (1-18: 'Capabilities', 'Progress (Process)', 'Elicitation', 'MCP App (Dialog UI)', 'MCP App Callback', 'Logging', 'Sampling', 'Roots', 'Cancellation', 'Annotations ReadOnly', 'Annotations Destructive', 'MCP Prompts', 'Resource Static', 'Resource Template', 'Elicitation (URL Mode)', 'Image Content Block', 'Output Schema', 'MCP App (Side Pane / Global)'; 19-36: 'Audio Content Block', 'Resource Link & Embedded', 'Content Annotations', 'Tool Error Handling', 'Dynamic List Changed', 'Completions', 'Resource Subscriptions', 'Binary Blob Resource', 'Server Instructions', 'Tool & Resource Icons', 'Elicitation (Advanced)', 'Elicitation (URL Error)', 'Logging SetLevel', 'Prompt (Multi-Message)', 'MCP App (Extended)', 'MCP App (File Entrypoint)', 'MCP Tasks (SEP-2663)', 'MCP Skills (SEP-2640)').")] string feature,
        [Description("Whether the feature worked (true = [x], false = [-]).")] bool passed,
        [Description("Observed output / result summary to save under the client's checklist item.")] string resultText,
        [Description("Client section name: 'Antigravity', 'Claude Desktop', 'Claude CLI', 'Codex App', 'Copilot (VS Ext)', or 'ZCode'. Omit to infer from ClientInfo.Name.")] string? client = null)
    {
        var checklistPath = FindChecklistPath();
        if (checklistPath == null)
        {
            return JsonSerializer.Serialize(new
            {
                saved = false,
                error = "Could not locate MCP_CLIENT_TEST_CHECKLIST.md from BaseDirectory or CurrentDirectory."
            });
        }

        var resolvedClient = ResolveClientName(client, server.ClientInfo?.Name);
        var colIndex = Array.FindIndex(ClientColumns, c => string.Equals(c, resolvedClient, StringComparison.OrdinalIgnoreCase));
        if (colIndex < 0)
        {
            return JsonSerializer.Serialize(new
            {
                saved = false,
                error = $"Unknown client '{resolvedClient}'. Expected one of: {string.Join(", ", ClientColumns)}"
            });
        }

        var statusMark = passed ? "[x]" : "[-]";
        var lines = File.ReadAllLines(checklistPath, Encoding.UTF8).ToList();

        // 1. Update Summary table row (resolve target client column dynamically from header row)
        var summaryUpdated = false;
        var summaryClientCellIdx = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!line.StartsWith("| ", StringComparison.Ordinal)) continue;
            var cells = line.Split('|');
            if (cells.Length < 10) continue;

            if (summaryClientCellIdx < 0)
            {
                summaryClientCellIdx = Array.FindIndex(
                    cells,
                    c => string.Equals(c.Trim(), ClientColumns[colIndex], StringComparison.OrdinalIgnoreCase));
                continue;
            }

            var featureCell = cells[2].Trim();
            if (!string.Equals(featureCell, feature, StringComparison.OrdinalIgnoreCase)) continue;

            if (summaryClientCellIdx >= 0 && summaryClientCellIdx < cells.Length)
            {
                cells[summaryClientCellIdx] = $" {statusMark} ";
                lines[i] = string.Join('|', cells);
                summaryUpdated = true;
            }
            break;
        }

        // 2. Update client section item + result block
        var sectionHeader = $"## {ClientColumns[colIndex]}";
        var sectionStart = lines.FindIndex(l => string.Equals(l.Trim(), sectionHeader, StringComparison.OrdinalIgnoreCase));
        var detailUpdated = false;

        if (sectionStart >= 0)
        {
            var sectionEnd = lines.Count;
            for (var i = sectionStart + 1; i < lines.Count; i++)
            {
                if (lines[i].StartsWith("## ", StringComparison.Ordinal))
                {
                    sectionEnd = i;
                    break;
                }
            }

            var itemMarker = $"**{feature}**";
            for (var i = sectionStart + 1; i < sectionEnd; i++)
            {
                if (!lines[i].Contains(itemMarker, StringComparison.OrdinalIgnoreCase)) continue;

                // Update checkbox on this line
                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("- [", StringComparison.Ordinal) && trimmed.Length >= 5)
                {
                    var rest = trimmed.Substring(5);
                    lines[i] = $"- {statusMark}{rest}";
                }

                // Remove any existing indented ```text ... ``` block immediately following this item
                var nextIdx = i + 1;
                if (nextIdx < sectionEnd && lines[nextIdx].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    var closeIdx = nextIdx + 1;
                    while (closeIdx < sectionEnd && !lines[closeIdx].TrimStart().StartsWith("```", StringComparison.Ordinal))
                    {
                        closeIdx++;
                    }
                    if (closeIdx < sectionEnd)
                    {
                        lines.RemoveRange(nextIdx, closeIdx - nextIdx + 1);
                    }
                }

                // Insert new indented ```text ... ``` block
                var blockLines = new List<string> { "  ```text" };
                foreach (var rLine in resultText.Replace("\r\n", "\n").Split('\n'))
                {
                    blockLines.Add($"  {rLine}");
                }
                blockLines.Add("  ```");
                lines.InsertRange(i + 1, blockLines);
                detailUpdated = true;
                break;
            }
        }

        File.WriteAllLines(checklistPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return JsonSerializer.Serialize(new
        {
            saved = true,
            path = checklistPath,
            client = ClientColumns[colIndex],
            feature,
            status = statusMark,
            summaryUpdated,
            detailUpdated
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string ResolveClientName(string? explicitClient, string? clientInfoName)
    {
        var raw = string.IsNullOrWhiteSpace(explicitClient) ? clientInfoName ?? "" : explicitClient;
        var lower = raw.ToLowerInvariant();
        if (lower.Contains("antigravity")) return "Antigravity";
        if (lower.Contains("claude-desktop") || lower.Contains("claude desktop")) return "Claude Desktop";
        if (lower.Contains("claude")) return "Claude CLI";
        if (lower.Contains("codex")) return "Codex App";
        if (lower.Contains("copilot") || lower.Contains("vscode")) return "Copilot (VS Ext)";
        if (lower.Contains("zcode")) return "ZCode";
        return raw;
    }

    private static string? FindChecklistPath()
    {
        var candidates = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        foreach (var start in candidates)
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                var direct = Path.Combine(dir.FullName, "MCP_CLIENT_TEST_CHECKLIST.md");
                if (File.Exists(direct)) return direct;

                var nested = Path.Combine(dir.FullName, "DynamicsCrm.DevKit.TestMCP", "MCP_CLIENT_TEST_CHECKLIST.md");
                if (File.Exists(nested)) return nested;

                dir = dir.Parent;
            }
        }
        return null;
    }
}
