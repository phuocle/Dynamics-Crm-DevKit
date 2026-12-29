using DynamicsCrm.DevKit.Cli.Mcp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;

[TestClass]
public sealed class McpServerHostCoverageTests
{
    [TestMethod]
    public void GetToolCatalog_IncludesAllEnabledTools()
    {
        var names = McpServerHost.GetToolCatalog().Select(tool => tool.Name).ToArray();

        Assert.AreEqual(14, names.Length);
        CollectionAssert.AllItemsAreUnique(names);
        CollectionAssert.Contains(names, "get_context");
        CollectionAssert.Contains(names, "read_instruction");
        CollectionAssert.Contains(names, "query_data");
        CollectionAssert.Contains(names, "inspect_metadata");
        CollectionAssert.Contains(names, "inspect_automation");
        CollectionAssert.Contains(names, "inspect_diagnostics");
        CollectionAssert.Contains(names, "manage_data");
        CollectionAssert.Contains(names, "manage_schema");
        CollectionAssert.Contains(names, "manage_ui");
        CollectionAssert.Contains(names, "manage_commanding");
        CollectionAssert.Contains(names, "manage_logic");
        CollectionAssert.Contains(names, "manage_assets");
        CollectionAssert.Contains(names, "manage_admin");
        CollectionAssert.Contains(names, "execute_webapi");
    }

    [TestMethod]
    public void BuildServerInstructions_IncludesInstanceFallbackGroupConnectionSourceAndConnectedOrg()
    {
        var groupInstructions = McpServerHost.BuildServerInstructions(
            serverName: "devkit-codex-2",
            toolCount: 41,
            connectedOrgUriActual: new Uri("https://org-one.crm.dynamics.com/"),
            connectedOrgFriendlyName: "Org One",
            connectedOrgUniqueName: "unq_one",
            connectedOrgVersion: new Version(9, 2, 0, 0),
            impersonatedUserDisplay: null,
            envGroup: "1",
            connectionSource: "project .env (DEVKIT_1_*)",
            usedFallback: true);

        StringAssert.Contains(groupInstructions, "Instance: devkit-codex-2");
        StringAssert.Contains(groupInstructions, "Fallback group: 1 (DEVKIT_1_*)");
        StringAssert.Contains(groupInstructions, "Connection source: project .env (DEVKIT_1_*)");
        StringAssert.Contains(groupInstructions, "Connected to Dataverse environment: https://org-one.crm.dynamics.com |");
        StringAssert.Contains(groupInstructions, "Org: Org One (unq_one)");
        StringAssert.Contains(groupInstructions, "Available tools: 41.");
        StringAssert.Contains(groupInstructions, "Only if needed, call read_instruction(name, section)");
        StringAssert.Contains(groupInstructions, "resources/read for schema://");

        var explicitInstructions = McpServerHost.BuildServerInstructions(
            serverName: null,
            toolCount: 41,
            connectedOrgUriActual: new Uri("https://explicit.crm.dynamics.com/"),
            connectedOrgFriendlyName: "Explicit Org",
            connectedOrgUniqueName: "unq_explicit",
            connectedOrgVersion: new Version(9, 2, 0, 0),
            impersonatedUserDisplay: "Alice (alice@contoso.com)",
            envGroup: "99",
            connectionSource: null,
            usedFallback: false);

        StringAssert.Contains(explicitInstructions, "Instance: DynamicsCrm.DevKit | ");
        StringAssert.Contains(explicitInstructions, "Fallback group: 99 (DEVKIT_99_*; fallback not used)");
        StringAssert.Contains(explicitInstructions, "Connection source: command-line arguments (fallback not used)");
        StringAssert.Contains(explicitInstructions, "Impersonating: Alice (alice@contoso.com)");
    }

    [TestMethod]
    public void BuildServerInstructions_IncludesAllRegisteredBuiltInPrompts()
    {
        var promptNames = McpServerHost.GetPromptCatalog().Select(p => p.Name).ToArray();
        Assert.IsTrue(promptNames.Length > 0);

        var instructions = McpServerHost.BuildServerInstructions(
            serverName: "devkit-test",
            toolCount: 14,
            connectedOrgUriActual: new Uri("https://org-one.crm.dynamics.com/"),
            connectedOrgFriendlyName: "Org One",
            connectedOrgUniqueName: "unq_one",
            connectedOrgVersion: new Version(9, 2, 0, 0));

        var expectedSegment =
            $" | Built-in MCP prompts ({promptNames.Length}, invoke via / in chat): {string.Join(", ", promptNames)}. " +
            "Mention relevant prompts when onboarding or when the user's request matches a built-in workflow.";

        StringAssert.Contains(instructions, expectedSegment);
        Assert.IsFalse(instructions.Contains('\n'));
        Assert.IsFalse(instructions.Contains('\r'));

        foreach (var expectedPrompt in new[] { "solution_rea", "impact_analysis", "entity_erd", "pre_release_audit" })
        {
            CollectionAssert.Contains(promptNames, expectedPrompt);
            StringAssert.Contains(instructions, expectedPrompt);
        }
    }

    [TestMethod]
    public void BuildServerInstructions_OmitsPromptSegment_WhenNoPromptsRegistered()
    {
        var instructions = McpServerHost.BuildServerInstructions(
            serverName: "devkit-test",
            toolCount: 14,
            connectedOrgUriActual: new Uri("https://org-one.crm.dynamics.com/"),
            connectedOrgFriendlyName: "Org One",
            connectedOrgUniqueName: "unq_one",
            connectedOrgVersion: new Version(9, 2, 0, 0),
            promptNames: Array.Empty<string>());

        Assert.IsFalse(instructions.Contains("Built-in MCP prompts", StringComparison.Ordinal));
        Assert.AreEqual(string.Empty, McpServerHost.BuildPromptInstructions(null));
        Assert.AreEqual(string.Empty, McpServerHost.BuildPromptInstructions(Array.Empty<string>()));
        Assert.AreEqual(string.Empty, McpServerHost.BuildPromptInstructions(new[] { "", "   " }));
    }

    [TestMethod]
    public void CreateServerIcons_ReturnsEmbeddedPngDataUri()
    {
        var icons = McpServerHost.CreateServerIcons();

        Assert.IsNotNull(icons);
        Assert.AreEqual(1, icons.Count);
        Assert.AreEqual("image/png", icons[0].MimeType);
        StringAssert.StartsWith(icons[0].Source, "data:image/png;base64,");
        CollectionAssert.Contains(icons[0].Sizes?.ToArray(), "128x128");
    }
}
