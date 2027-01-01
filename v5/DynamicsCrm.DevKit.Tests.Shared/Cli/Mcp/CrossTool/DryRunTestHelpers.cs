using DynamicsCrm.DevKit.Cli.Mcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

/// <summary>
/// Shared helpers for dry-run safety tests.
/// </summary>
internal static class DryRunTestHelpers
{
    /// <summary>
    /// Tokens that MUST NOT appear in any pre-invocation MCP surface
    /// (initialize, tools/list, resources/list, tool parameters, descriptions).
    /// </summary>
    internal static readonly string[] ForbiddenPreInvocationTokens =
    [
        "dry_run",
        "dry-run",
        "--dry-run",
        "dryrun",
        "DRY RUN"
    ];

    /// <summary>
    /// Assert that a string does not contain any forbidden dry-run token
    /// (case-insensitive). The only allowed post-invocation signal is the
    /// exact prefix <c>[DryRun]</c>.
    /// </summary>
    internal static void AssertNoDryRunLeak(string text, string context)
    {
        if (string.IsNullOrEmpty(text)) return;

        foreach (var token in ForbiddenPreInvocationTokens)
        {
            Assert.IsFalse(
                text.Contains(token, StringComparison.OrdinalIgnoreCase),
                $"{context}: contains forbidden token '{token}'.");
        }
    }

    /// <summary>
    /// Create a blocking execution context (simulates --dry-run).
    /// </summary>
    internal static McpExecutionContext BlockedContext() => new(mutationsBlocked: true);

    /// <summary>
    /// Create a non-blocking execution context (normal mode).
    /// </summary>
    internal static McpExecutionContext NormalContext() => new(mutationsBlocked: false);

    /// <summary>
    /// Assert that the text content of a CallToolResult starts with exactly
    /// one <c>[DryRun]</c> prefix.
    /// </summary>
    internal static void AssertDryRunPrefix(ModelContextProtocol.Protocol.CallToolResult result, string context)
    {
        Assert.IsNotNull(result, $"{context}: result is null.");
        Assert.IsNotNull(result.Content, $"{context}: Content is null.");
        Assert.IsTrue(result.Content.Count > 0, $"{context}: Content is empty.");

        var first = result.Content[0];
        Assert.IsInstanceOfType(first, typeof(ModelContextProtocol.Protocol.TextContentBlock),
            $"{context}: first content block is not TextContentBlock.");

        var text = ((ModelContextProtocol.Protocol.TextContentBlock)first).Text ?? "";
        Assert.IsTrue(text.StartsWith("[DryRun]", StringComparison.Ordinal),
            $"{context}: text does not start with '[DryRun]'. Got: {text}");
        // Exactly one prefix — no duplicate
        var prefixCount = text.Split("[DryRun]").Length - 1;
        Assert.AreEqual(1, prefixCount,
            $"{context}: text has {prefixCount} '[DryRun]' prefixes, expected exactly 1.");
    }
}
