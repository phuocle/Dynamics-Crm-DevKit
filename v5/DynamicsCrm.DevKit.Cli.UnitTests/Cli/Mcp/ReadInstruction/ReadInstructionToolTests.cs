using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ReadInstruction;

[TestClass]
public sealed class ReadInstructionToolTests
{
    private static Task<CallToolResult> CallAsync(string name = "", string section = null) =>
        new ReadInstructionTool().read_instruction(name, section);

    private static JsonObject Structured(CallToolResult result) =>
        JsonSerializer.SerializeToNode(result.StructuredContent) as JsonObject
        ?? throw new AssertFailedException("StructuredContent is not a JSON object.");

    private static JsonArray EntryArray(JsonObject payload, string property) =>
        payload[property] as JsonArray
        ?? throw new AssertFailedException($"Structured content has no '{property}' array.");

    private static JsonObject Entry(JsonArray array, string uri)
    {
        var match = array.OfType<JsonObject>().FirstOrDefault(e => e["uri"]?.GetValue<string>() == uri);
        Assert.IsNotNull(match, $"Catalog has no entry for '{uri}'.");
        return match;
    }

    [TestMethod]
    public async Task Catalog_EmptyName_ReturnsTwelveInstructionsAndFourSchemas()
    {
        var result = await CallAsync();

        Assert.IsFalse(result.IsError ?? false);
        var text = ((TextContentBlock)result.Content[0]).Text;
        StringAssert.StartsWith(text, "[Success]");
        StringAssert.Contains(text, "12 instruction(s)");
        StringAssert.Contains(text, "4 schema(s)");

        var payload = Structured(result);
        Assert.AreEqual("catalog", payload["kind"]?.GetValue<string>());
        Assert.AreEqual(12, EntryArray(payload, "instructions").Count);
        Assert.AreEqual(4, EntryArray(payload, "schemas").Count);
    }

    [TestMethod]
    public async Task Catalog_EveryEntryCarriesNameTitleUri()
    {
        var payload = Structured(await CallAsync());
        foreach (var property in new[] { "instructions", "schemas" })
        {
            foreach (var entry in EntryArray(payload, property).OfType<JsonObject>())
            {
                Assert.IsFalse(string.IsNullOrEmpty(entry["name"]?.GetValue<string>()));
                Assert.IsFalse(string.IsNullOrEmpty(entry["title"]?.GetValue<string>()));
                Assert.IsFalse(string.IsNullOrEmpty(entry["uri"]?.GetValue<string>()));
            }
        }
    }

    [TestMethod]
    public async Task Catalog_ReferencedBy_DiscoveredFromToolDescriptions()
    {
        var payload = Structured(await CallAsync());

        var instructions = EntryArray(payload, "instructions");
        var ribbon = Entry(instructions, "docs://instructions_for_manage_ribbon");
        var ribbonRefs = ribbon["referencedBy"] as JsonArray;
        Assert.IsNotNull(ribbonRefs);
        Assert.IsTrue(ribbonRefs.Any(n => n?.GetValue<string>() == "manage_commanding"));

        var command = Entry(instructions, "docs://instructions_for_manage_command");
        var commandRefs = command["referencedBy"] as JsonArray;
        Assert.IsNotNull(commandRefs);
        Assert.IsTrue(commandRefs.Any(n => n?.GetValue<string>() == "manage_commanding"));

        var views = Entry(instructions, "docs://instructions_for_views");
        var viewsRefs = views["referencedBy"] as JsonArray;
        Assert.IsNotNull(viewsRefs);
        Assert.IsTrue(viewsRefs.Any(n => n?.GetValue<string>() == "manage_ui"));

        var adminRefs = EntryArray(Entry(instructions, "docs://instructions_for_manage_admin"), "referencedBy");
        Assert.IsTrue(adminRefs.Any(n => n?.GetValue<string>() == "manage_admin"));
        var webResourceRefs = EntryArray(Entry(instructions, "docs://instructions_for_manage_webresource"), "referencedBy");
        Assert.IsTrue(webResourceRefs.Any(n => n?.GetValue<string>() == "manage_assets"));

        var schemas = EntryArray(payload, "schemas");
        var fetchxml = Entry(schemas, "schema://fetchxml");
        var fetchRefs = fetchxml["referencedBy"] as JsonArray;
        Assert.IsNotNull(fetchRefs);
        Assert.IsTrue(fetchRefs.Any(n => n?.GetValue<string>() == "query_data"));
    }

    [TestMethod]
    public async Task Detail_ManageCommandGuide_ReturnsDeleteInstructions()
    {
        var result = await CallAsync("docs://instructions_for_manage_command");
        Assert.IsFalse(result.IsError ?? false);
        var content = Structured(result)["content"]?.GetValue<string>();
        StringAssert.Contains(content, "action='delete'");
        StringAssert.Contains(content, "appmoduleid");
        StringAssert.Contains(content, "Enhanced Migrated");
    }

    [TestMethod]
    public async Task Detail_ByBareName_ReturnsFullContent()
    {
        var result = await CallAsync("instructions_for_views");

        Assert.IsFalse(result.IsError ?? false);
        var text = ((TextContentBlock)result.Content[0]).Text;
        StringAssert.StartsWith(text, "[Success]");
        StringAssert.Contains(text, "instructions_for_views");
        StringAssert.Contains(text, "docs://instructions_for_views");

        var payload = Structured(result);
        Assert.AreEqual("instruction", payload["kind"]?.GetValue<string>());
        Assert.AreEqual("instructions_for_views", payload["name"]?.GetValue<string>());
        Assert.AreEqual("docs://instructions_for_views", payload["uri"]?.GetValue<string>());
        var lines = payload["lines"]?.GetValue<int>() ?? 0;
        Assert.IsTrue(lines > 0);
        StringAssert.Contains(payload["content"]?.GetValue<string>(), "remove_attributes");
    }

    [TestMethod]
    public async Task Detail_ByDocsUriForm_ResolvesSameResource()
    {
        var result = await CallAsync("docs://instructions_for_views");
        var payload = Structured(result);
        Assert.AreEqual("instructions_for_views", payload["name"]?.GetValue<string>());
        StringAssert.Contains(payload["content"]?.GetValue<string>(), "remove_attributes");
    }

    [TestMethod]
    public async Task Detail_CaseInsensitiveAndTrailingSlash_Resolves()
    {
        var result = await CallAsync("DOCS://INSTRUCTIONS_FOR_VIEWS/");
        var payload = Structured(result);
        Assert.AreEqual("instructions_for_views", payload["name"]?.GetValue<string>());
    }

    [TestMethod]
    public async Task Detail_ByResourceNameForSchema_Resolves()
    {
        var result = await CallAsync("fetchxml_schema");
        var payload = Structured(result);
        Assert.AreEqual("schema", payload["kind"]?.GetValue<string>());
        Assert.AreEqual("schema://fetchxml", payload["uri"]?.GetValue<string>());
        StringAssert.Contains(payload["content"]?.GetValue<string>(), "fetch");
    }

    [TestMethod]
    public async Task Detail_BySchemaUriForm_Resolves()
    {
        var result = await CallAsync("schema://formxml");
        var payload = Structured(result);
        Assert.AreEqual("formxml_schema", payload["name"]?.GetValue<string>());
        Assert.IsTrue((payload["lines"]?.GetValue<int>() ?? 0) > 0);
    }

    [TestMethod]
    public async Task UnknownName_ReturnsErrorWithHintListingValidNames()
    {
        var result = await CallAsync("instructions_for_nonexistent");

        Assert.IsTrue(result.IsError ?? false);
        var text = ((TextContentBlock)result.Content[0]).Text;
        StringAssert.StartsWith(text, "[Error]");
        StringAssert.Contains(text, "[Hint]");
        StringAssert.Contains(text, "instructions_for_views");
        StringAssert.Contains(text, "schema://fetchxml");
    }

    [TestMethod]
    public async Task WhitespaceName_ReturnsCatalog()
    {
        var result = await CallAsync("   ");
        var payload = Structured(result);
        Assert.AreEqual("catalog", payload["kind"]?.GetValue<string>());
    }

    [TestMethod]
    public async Task LargeGuide_WithoutSection_ReturnsAutoToc()
    {
        var result = await CallAsync("docs://instructions_for_formxml");
        Assert.IsFalse(result.IsError ?? false);

        var payload = Structured(result);
        Assert.AreEqual("toc", payload["mode"]?.GetValue<string>());
        var sections = EntryArray(payload, "sections");
        Assert.IsTrue(sections.Count >= 20);
        Assert.IsTrue((payload["totalLines"]?.GetValue<int>() ?? 0) > (payload["lines"]?.GetValue<int>() ?? 0));
        StringAssert.Contains(payload["content"]?.GetValue<string>(), "Table of Contents");
    }

    [TestMethod]
    public async Task LargeGuide_WithSectionAll_ReturnsFullContent()
    {
        var result = await CallAsync("docs://schema_tools_guide", "all");
        Assert.IsFalse(result.IsError ?? false);

        var payload = Structured(result);
        Assert.AreEqual("full", payload["mode"]?.GetValue<string>());
        StringAssert.Contains(payload["content"]?.GetValue<string>(), "Composite Alternate Keys");
        StringAssert.Contains(payload["content"]?.GetValue<string>(), "manage_schema(resource='choice')");
    }

    [TestMethod]
    public async Task LargeGuide_WithSingleAndMultiSectionKeywords_ReturnsOnlyMatchedSections()
    {
        var keyResult = await CallAsync("schema_tools_guide", "key");
        Assert.IsFalse(keyResult.IsError ?? false);
        var keyPayload = Structured(keyResult);
        Assert.AreEqual("section", keyPayload["mode"]?.GetValue<string>());
        Assert.AreEqual(1, EntryArray(keyPayload, "matchedSections").Count);
        Assert.IsTrue((keyPayload["lines"]?.GetValue<int>() ?? 999) < 40);
        StringAssert.Contains(keyPayload["content"]?.GetValue<string>(), "Composite Alternate Keys");

        var multiResult = await CallAsync("instructions_for_formxml", "manage_subgrid,specialized");
        Assert.IsFalse(multiResult.IsError ?? false);
        var multiPayload = Structured(multiResult);
        Assert.AreEqual("section", multiPayload["mode"]?.GetValue<string>());
        Assert.AreEqual(2, EntryArray(multiPayload, "matchedSections").Count);
        StringAssert.Contains(multiPayload["content"]?.GetValue<string>(), "manage_subgrid");
        StringAssert.Contains(multiPayload["content"]?.GetValue<string>(), "manage_lookup");
    }

    [TestMethod]
    public async Task LargeGuide_WithBodySubtopicKeyword_FallsBackToMatchingSection()
    {
        var result = await CallAsync("instructions_for_formxml", "manage_lookup");
        Assert.IsFalse(result.IsError ?? false);

        var payload = Structured(result);
        Assert.AreEqual("section", payload["mode"]?.GetValue<string>());
        var matched = EntryArray(payload, "matchedSections");
        Assert.IsTrue(matched.Any(m => (m?.GetValue<string>() ?? "").Contains("Specialized Form Controls")));
    }

    [TestMethod]
    public async Task SmallGuide_WithExplicitToc_ReturnsToc()
    {
        var result = await CallAsync("instructions_for_views", "toc");
        Assert.IsFalse(result.IsError ?? false);

        var payload = Structured(result);
        Assert.AreEqual("toc", payload["mode"]?.GetValue<string>());
        Assert.IsTrue(EntryArray(payload, "sections").Count > 0);
    }

    [TestMethod]
    public async Task UnknownSectionKeyword_ReturnsErrorWithAvailableSectionsToc()
    {
        var result = await CallAsync("schema_tools_guide", "nonexistent_topic_xyz");
        Assert.IsTrue(result.IsError ?? false);

        var text = ((TextContentBlock)result.Content[0]).Text;
        StringAssert.Contains(text, "No section in 'schema_tools_guide' matched");
        StringAssert.Contains(text, "Available sections:");
    }

    [TestMethod]
    public async Task LargeGuides_MustDeclareValidKeySections_AndBeDocumentedInToolDescriptions()
    {
        var catalog = Structured(await CallAsync());
        var catalogInstructions = EntryArray(catalog, "instructions");

        var toolDescriptions = typeof(ReadInstructionTool).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null && t != typeof(ReadInstructionTool))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null)
            .Select(m => (
                Name: m.GetCustomAttribute<McpServerToolAttribute>()!.Name ?? m.Name,
                Description: m.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description ?? ""))
            .ToList();

        foreach (var entry in ReadInstructionTool.CatalogEntries.Where(e => e.Kind == "instruction"))
        {
            var content = await entry.Load();
            var bytes = Encoding.UTF8.GetByteCount(content);
            if (bytes < ReadInstructionTool.AutoTocThresholdBytes)
                continue;

            // 1. Large guide MUST declare KeySections in ReadInstructionTool.CatalogEntries
            Assert.IsNotNull(entry.KeySections,
                $"Guide '{entry.Name}' is {bytes:N0} bytes (>= {ReadInstructionTool.AutoTocThresholdBytes:N0}). " +
                "Add KeySections to ReadInstructionTool.CatalogEntries and list section hints in referencing tool [Description]s.");
            Assert.IsTrue(entry.KeySections.Length > 0, $"Guide '{entry.Name}' must declare at least one KeySection.");

            // 2. Catalog output exposes isLarge=true and keySections
            var catalogEntry = Entry(catalogInstructions, entry.Uri);
            Assert.IsTrue(catalogEntry["isLarge"]?.GetValue<bool>() == true);
            Assert.AreEqual(entry.KeySections.Length, EntryArray(catalogEntry, "keySections").Count);

            // 3. Every declared KeySection must actually match at least 1 section in the markdown file
            foreach (var key in entry.KeySections)
            {
                var res = await CallAsync(entry.Uri, key);
                Assert.IsFalse(res.IsError ?? false,
                    $"Declared KeySection '{key}' in '{entry.Name}' did not match any section.");
                var payload = Structured(res);
                Assert.AreEqual("section", payload["mode"]?.GetValue<string>());
            }

            // 4. Every MCP tool [Description] referencing this large guide URI must mention section hint(s)
            foreach (var tool in toolDescriptions.Where(t => t.Description.Contains(entry.Uri, StringComparison.OrdinalIgnoreCase)))
            {
                var hasSectionHint = tool.Description.Contains("section:", StringComparison.OrdinalIgnoreCase) ||
                                     tool.Description.Contains("sections:", StringComparison.OrdinalIgnoreCase);
                Assert.IsTrue(hasSectionHint,
                    $"Tool '{tool.Name}' references large guide '{entry.Uri}' ({bytes:N0} bytes) without listing section hints in its [Description].");
            }
        }
    }
}
