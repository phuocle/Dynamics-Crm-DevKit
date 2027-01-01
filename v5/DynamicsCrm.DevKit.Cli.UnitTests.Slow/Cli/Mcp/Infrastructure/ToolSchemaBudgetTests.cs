#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Infrastructure;

[TestClass]
public sealed class ToolSchemaBudgetTests
{
    public TestContext TestContext { get; set; } = null!;

    public const int DefaultToolMaxBytes = 8_192;
    public const int StrictRouterToolMaxBytes = 7_168;
    public const int MaxTopLevelDescriptionChars = 1_200;
    public const int MaxTopFiveCombinedBytes = 35_840;
    public const int MaxGlobalTotalBytes = 76_800;

    private static readonly string[] TopFiveHeavyToolNames =
    [
        "manage_ui",
        "manage_admin",
        "manage_schema",
        "manage_data",
        "manage_logic"
    ];

    private static readonly Dictionary<string, int> ToolByteLimits = new(StringComparer.Ordinal)
    {
        ["manage_data"] = StrictRouterToolMaxBytes,
        ["manage_logic"] = StrictRouterToolMaxBytes
    };

    private static readonly JsonSerializerOptions WireCompactJsonOptions = new(McpJsonUtilities.DefaultOptions)
    {
        WriteIndented = false
    };

    private static readonly JsonSerializerOptions ClientToolCompactJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record ToolBudgetMeasurement(
        string Name,
        int WireBytes,
        int ClientBytes,
        int MaxBytes,
        int DescriptionChars,
        int InlineObjectPropertyCount);

    private static IReadOnlyList<ToolBudgetMeasurement> MeasureRegisteredTools()
    {
        var services = new ServiceCollection();
        services.AddMcpServer()
            .WithToolsFromAssembly(typeof(McpServerHost).Assembly);
        services.PostConfigure<McpServerOptions>(options =>
            McpServerHost.ConfigureToolCatalog(options, McpServerHost.GetToolCatalog()));

        using var sp = services.BuildServiceProvider();
        var serverOptions = sp.GetRequiredService<IOptions<McpServerOptions>>().Value;
        Assert.IsNotNull(serverOptions.ToolCollection, "MCP ToolCollection must not be null.");
        Assert.IsTrue(serverOptions.ToolCollection.Count > 0, "MCP ToolCollection must register tools.");

        var results = new List<ToolBudgetMeasurement>(serverOptions.ToolCollection.Count);
        foreach (var entry in serverOptions.ToolCollection)
        {
            var tool = entry.ProtocolTool;
            var wireBytes = JsonSerializer.SerializeToUtf8Bytes(tool, WireCompactJsonOptions).Length;
            var clientBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                name = tool.Name,
                description = tool.Description,
                parameters = tool.InputSchema
            }, ClientToolCompactJsonOptions).Length;
            var maxBytes = ToolByteLimits.GetValueOrDefault(tool.Name, DefaultToolMaxBytes);
            var descChars = (tool.Description ?? string.Empty).Length;
            var propCount = CountInlinePayloadOrOptionsProperties(tool);

            results.Add(new ToolBudgetMeasurement(
                tool.Name,
                wireBytes,
                clientBytes,
                maxBytes,
                descChars,
                propCount));
        }

        return results
            .OrderByDescending(m => m.WireBytes)
            .ThenBy(m => m.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static int CountInlinePayloadOrOptionsProperties(Tool tool)
    {
        if (JsonNode.Parse(tool.InputSchema.GetRawText()) is not JsonObject root ||
            root["properties"] is not JsonObject topProps)
        {
            return 0;
        }

        foreach (var bagName in new[] { "payload", "options" })
        {
            if (topProps[bagName] is JsonObject bag &&
                bag["properties"] is JsonObject nestedProps)
            {
                return nestedProps.Count;
            }
        }

        return 0;
    }

    private static string BuildPerToolByteExceededMessage(ToolBudgetMeasurement tool)
    {
        var overBytes = tool.WireBytes - tool.MaxBytes;
        return
            $"[SCHEMA BUDGET EXCEEDED] Tool '{tool.Name}' serialized JSON schema is {tool.WireBytes} bytes (limit: {tool.MaxBytes} bytes, over by {overBytes} bytes).\n" +
            "ACTION REQUIRED FOR AI / DEVELOPER:\n" +
            "Do NOT increase the byte limit to make this test pass (limits may only be changed if explicitly requested by the user). Instead, compact this tool's JSON schema immediately:\n" +
            "1. Move verbose rules, parameter notes, and examples out of top-level `description` (limit: 1200 chars) into `docs://instructions_for_*` (`read_instruction`).\n" +
            "2. Remove redundant/self-explanatory `description` strings from `payload.properties`.\n" +
            "3. Collapse rare or deeply nested `payload.properties` into `{ \"type\": \"object\" }` / `{ \"type\": \"array\" }` or omit them from the inline schema (relying on `additionalProperties: true`), keeping their full contract documented in `docs://instructions_for_*`.\n" +
            "4. Re-run `ToolSchemaBudgetTests` until every tool is within its byte & description budget.";
    }

    private static string BuildDescriptionExceededMessage(ToolBudgetMeasurement tool)
    {
        var overChars = tool.DescriptionChars - MaxTopLevelDescriptionChars;
        return
            $"[SCHEMA DESCRIPTION BUDGET EXCEEDED] Tool '{tool.Name}' top-level `description` is {tool.DescriptionChars} chars (limit: {MaxTopLevelDescriptionChars} chars, over by {overChars} chars).\n" +
            "ACTION REQUIRED FOR AI / DEVELOPER:\n" +
            "Do NOT increase the 1200-char description limit to make this test pass (limits may only be changed if explicitly requested by the user). Instead, compact this tool's top-level `description` immediately:\n" +
            "1. Keep only the 1-2 sentence tool purpose, concise `resource: action1 | action2` routing list, and `Optional read_instruction (name | sections):` index.\n" +
            "2. Move verbose rules, edge cases, parameter notes, and detailed examples into `docs://instructions_for_*` (`read_instruction`) without deleting domain knowledge.\n" +
            "3. Ensure every H2 section in `docs://` guides remains advertised and resolvable.\n" +
            "4. Re-run `ToolSchemaBudgetTests` until every tool is within its byte & description budget.";
    }

    private static string BuildCombinedExceededMessage(
        string scopeLabel,
        int actualBytes,
        int maxBytes,
        IEnumerable<ToolBudgetMeasurement> breakdown)
    {
        var overBytes = actualBytes - maxBytes;
        var ranked = string.Join("\n", breakdown
            .OrderByDescending(m => m.WireBytes)
            .Select(m => $"  - {m.Name}: {m.WireBytes} B (limit {m.MaxBytes} B, client {m.ClientBytes} B, desc {m.DescriptionChars} chars, inline props {m.InlineObjectPropertyCount})"));

        return
            $"[SCHEMA BUDGET EXCEEDED] {scopeLabel} serialized JSON schema total is {actualBytes} bytes (limit: {maxBytes} bytes, over by {overBytes} bytes).\n" +
            "Heaviest tools ranked by serialized byte size:\n" +
            ranked + "\n" +
            "ACTION REQUIRED FOR AI / DEVELOPER:\n" +
            "Do NOT increase the byte limit to make this test pass (limits may only be changed if explicitly requested by the user). Instead, compact the heaviest tools listed above immediately:\n" +
            "1. Move verbose rules, parameter notes, and examples out of top-level `description` (limit: 1200 chars) into `docs://instructions_for_*` (`read_instruction`).\n" +
            "2. Remove redundant/self-explanatory `description` strings from `payload.properties` / `options.properties`.\n" +
            "3. Collapse rare or deeply nested `payload.properties` into `{ \"type\": \"object\" }` / `{ \"type\": \"array\" }` or omit them from the inline schema (relying on `additionalProperties: true`), keeping their full contract documented in `docs://instructions_for_*`.\n" +
            "4. Re-run `ToolSchemaBudgetTests` until every tool and combined total is within budget.";
    }

    [TestMethod]
    public void RegisteredTools_PerToolSerializedSchemaBytes_StayWithinHardCap()
    {
        var measurements = MeasureRegisteredTools();
        var failures = measurements
            .Where(m => m.WireBytes > m.MaxBytes)
            .Select(BuildPerToolByteExceededMessage)
            .ToList();

        Assert.AreEqual(0, failures.Count, "\n\n" + string.Join("\n\n", failures));
    }

    [TestMethod]
    public void RegisteredTools_TopLevelDescriptionLength_StaysWithin1200Chars()
    {
        var measurements = MeasureRegisteredTools();
        var failures = measurements
            .Where(m => m.DescriptionChars > MaxTopLevelDescriptionChars)
            .Select(BuildDescriptionExceededMessage)
            .ToList();

        Assert.AreEqual(0, failures.Count, "\n\n" + string.Join("\n\n", failures));
    }

    [TestMethod]
    public void RegisteredTools_TopFiveHeavyToolsCombined_StayWithin35KB()
    {
        var measurements = MeasureRegisteredTools();
        var byName = measurements.ToDictionary(m => m.Name, StringComparer.Ordinal);
        foreach (var requiredTool in TopFiveHeavyToolNames)
            Assert.IsTrue(byName.ContainsKey(requiredTool), $"Expected Top-5 tool '{requiredTool}' to be registered.");

        var topFive = TopFiveHeavyToolNames.Select(name => byName[name]).ToList();
        var combinedWireBytes = topFive.Sum(m => m.WireBytes);

        Assert.IsTrue(
            combinedWireBytes <= MaxTopFiveCombinedBytes,
            "\n" + BuildCombinedExceededMessage("Top-5 heavy MCP tools (manage_ui, manage_admin, manage_schema, manage_data, manage_logic)", combinedWireBytes, MaxTopFiveCombinedBytes, topFive));
    }

    [TestMethod]
    public void RegisteredTools_GlobalTotalSerializedBytes_StaysWithin75KB()
    {
        var measurements = MeasureRegisteredTools();
        var globalWireBytes = measurements.Sum(m => m.WireBytes);
        var globalClientBytes = measurements.Sum(m => m.ClientBytes);

        foreach (var m in measurements)
        {
            TestContext.WriteLine(
                $"{m.Name,-20} | wire={m.WireBytes,5} B | client={m.ClientBytes,5} B | limit={m.MaxBytes,5} B | desc={m.DescriptionChars,4} chars | props={m.InlineObjectPropertyCount,3}");
        }
        TestContext.WriteLine($"TOTAL ({measurements.Count} tools) | wire={globalWireBytes} B | client={globalClientBytes} B | limit={MaxGlobalTotalBytes} B");

        Assert.IsTrue(
            globalWireBytes <= MaxGlobalTotalBytes,
            "\n" + BuildCombinedExceededMessage($"All {measurements.Count} registered MCP tools", globalWireBytes, MaxGlobalTotalBytes, measurements));
    }

    [TestMethod]
    public void FailureMessages_IncludeAiSelfCompactInstructions_AndForbidRaisingLimits()
    {
        var sample = new ToolBudgetMeasurement(
            Name: "manage_example",
            WireBytes: 9_000,
            ClientBytes: 8_700,
            MaxBytes: DefaultToolMaxBytes,
            DescriptionChars: 1_350,
            InlineObjectPropertyCount: 99);

        var perToolMsg = BuildPerToolByteExceededMessage(sample);
        StringAssert.Contains(perToolMsg, "[SCHEMA BUDGET EXCEEDED] Tool 'manage_example' serialized JSON schema is 9000 bytes (limit: 8192 bytes, over by 808 bytes).");
        StringAssert.Contains(perToolMsg, "Do NOT increase the byte limit");
        StringAssert.Contains(perToolMsg, "docs://instructions_for_*");
        StringAssert.Contains(perToolMsg, "additionalProperties: true");

        var descMsg = BuildDescriptionExceededMessage(sample);
        StringAssert.Contains(descMsg, "[SCHEMA DESCRIPTION BUDGET EXCEEDED] Tool 'manage_example'");
        StringAssert.Contains(descMsg, "1350 chars (limit: 1200 chars, over by 150 chars)");
        StringAssert.Contains(descMsg, "Do NOT increase the 1200-char description limit");

        var combinedMsg = BuildCombinedExceededMessage("Top-5 heavy MCP tools", 40_000, MaxTopFiveCombinedBytes, [sample]);
        StringAssert.Contains(combinedMsg, "40000 bytes (limit: 35840 bytes, over by 4160 bytes)");
        StringAssert.Contains(combinedMsg, "- manage_example: 9000 B");
        StringAssert.Contains(combinedMsg, "Do NOT increase the byte limit");
    }
}
