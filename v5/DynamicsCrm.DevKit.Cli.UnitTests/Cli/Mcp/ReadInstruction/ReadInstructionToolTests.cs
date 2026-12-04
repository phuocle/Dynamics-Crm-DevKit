using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Resources;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ReadInstruction;

[TestClass]
public sealed class ReadInstructionToolTests
{
    private static Task<CallToolResult> CallAsync(string name = null, string section = null) =>
        new ReadInstructionTool().read_instruction(name, section);

    private static JsonObject Structured(CallToolResult result) =>
        JsonSerializer.SerializeToNode(result.StructuredContent) as JsonObject
        ?? throw new AssertFailedException("StructuredContent is not a JSON object.");

    private static string ErrorCode(CallToolResult result) =>
        Structured(result)["details"]?["code"]?.GetValue<string>();

    private static string Text(CallToolResult result) =>
        ((TextContentBlock)result.Content[0]).Text;

    private static JsonArray EntryArray(JsonObject payload, string property) =>
        payload[property] as JsonArray
        ?? throw new AssertFailedException($"Structured content has no '{property}' array.");

    [TestMethod]
    public async Task AllTwelveGuides_EveryH2HasValidUniqueSnakeCaseKey_AndNoReservedKeys()
    {
        Assert.AreEqual(12, ReadInstructionTool.GuideEntries.Length);

        var fenceRegex = new Regex(@"^\s*(`{3,}|~{3,})", RegexOptions.CultureInvariant);
        var h2Regex = new Regex(@"^##\s+", RegexOptions.CultureInvariant);

        foreach (var entry in ReadInstructionTool.GuideEntries)
        {
            var markdown = await entry.Load();
            Assert.IsFalse(string.IsNullOrWhiteSpace(markdown), $"Guide '{entry.Name}' is empty.");

            var sections = ReadInstructionTool.ParseSections(markdown);
            Assert.IsTrue(sections.Count > 0, $"Guide '{entry.Name}' must have at least one H2 section.");

            // Count raw H2 headings outside code fences to verify none were missed by the snake_case H2 parser.
            var lines = markdown.Replace("\r\n", "\n").Split('\n');
            string fenceChar = null;
            int fenceLen = 0;
            int rawH2Count = 0;
            foreach (var line in lines)
            {
                var fm = fenceRegex.Match(line);
                if (fm.Success)
                {
                    var marker = fm.Groups[1].Value;
                    var ch = marker.Substring(0, 1);
                    if (fenceChar == null) { fenceChar = ch; fenceLen = marker.Length; }
                    else if (ch == fenceChar && marker.Length >= fenceLen && line.Trim().Length == marker.Length)
                    { fenceChar = null; fenceLen = 0; }
                    continue;
                }
                if (fenceChar != null) continue;
                if (h2Regex.IsMatch(line)) rawH2Count++;
            }

            Assert.AreEqual(rawH2Count, sections.Count,
                $"Guide '{entry.Name}' has {rawH2Count} H2 headings outside code fences, but only {sections.Count} matched '## `section_key` — Title'.");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in sections)
            {
                Assert.IsTrue(ReadInstructionTool.SectionKeyRegex.IsMatch(s.Key),
                    $"Guide '{entry.Name}' has invalid section key '{s.Key}'.");
                Assert.IsFalse(ReadInstructionTool.ReservedSectionKeys.Contains(s.Key),
                    $"Guide '{entry.Name}' uses reserved section key '{s.Key}'.");
                Assert.IsTrue(seen.Add(s.Key),
                    $"Guide '{entry.Name}' has duplicate section key '{s.Key}'.");
            }
        }
    }

    [TestMethod]
    public void ParseSections_IgnoresHeadingsInsideFencedCodeBlocks_AndKeepsH3InsideParentH2()
    {
        var md = """
            # Guide Title

            General intro before first H2.

            ## `first_section` — First Section
            Intro line.

            ### Child H3 Heading
            Child content.

            ```markdown
            ## `fake_in_fence` — Should be ignored
            ```

            ~~~
            ## `fake_tilde` — Also ignored
            ~~~

            ## `second_section` — Second Section
            Second content.
            """;

        var sections = ReadInstructionTool.ParseSections(md);
        Assert.AreEqual(2, sections.Count);
        Assert.AreEqual("first_section", sections[0].Key);
        StringAssert.Contains(sections[0].Content, "### Child H3 Heading");
        StringAssert.Contains(sections[0].Content, "fake_in_fence");
        Assert.AreEqual("second_section", sections[1].Key);
        Assert.IsFalse(sections[0].Content.Contains("General intro before first H2."));
    }

    [TestMethod]
    public async Task SingleSection_ByUriAndBareNameAndCaseInsensitive_ReturnsExactSectionOnly()
    {
        var byUri = await CallAsync("docs://data_operations_guide", "bulk_upsert");
        Assert.IsFalse(byUri.IsError ?? false);
        var payload = Structured(byUri);
        Assert.AreEqual("instruction", payload["kind"]?.GetValue<string>());
        Assert.AreEqual("section", payload["mode"]?.GetValue<string>());
        Assert.AreEqual("data_operations_guide", payload["name"]?.GetValue<string>());
        Assert.AreEqual("docs://data_operations_guide", payload["uri"]?.GetValue<string>());
        CollectionAssert.AreEqual(new[] { "bulk_upsert" },
            EntryArray(payload, "matchedSections").Select(n => n.GetValue<string>()).ToArray());
        var content = payload["content"]?.GetValue<string>() ?? "";
        StringAssert.Contains(content, "5,000");
        Assert.IsFalse(content.Contains("bulk_delete_job"));

        var byBare = await CallAsync("DATA_OPERATIONS_GUIDE/", "bulk_upsert");
        Assert.IsFalse(byBare.IsError ?? false);
        Assert.AreEqual(content, Structured(byBare)["content"]?.GetValue<string>());
    }

    [TestMethod]
    [DataRow("bulk_upsert,bulk_delete,bulk_delete_job")]
    [DataRow("bulk_upsert, bulk_delete, bulk_delete_job")]
    [DataRow("bulk_upsert;bulk_delete;bulk_delete_job")]
    [DataRow("bulk_upsert bulk_delete bulk_delete_job")]
    public async Task MultiSection_AllDelimiterStyles_ReturnExactThreeSectionsInOrder(string sectionArg)
    {
        var result = await CallAsync("docs://data_operations_guide", sectionArg);
        Assert.IsFalse(result.IsError ?? false, Text(result));
        var payload = Structured(result);
        var matched = EntryArray(payload, "matchedSections").Select(n => n.GetValue<string>()).ToArray();
        CollectionAssert.AreEqual(new[] { "bulk_upsert", "bulk_delete", "bulk_delete_job" }, matched);
    }

    [TestMethod]
    public async Task MultiSection_SupportsSpaceCommaSemicolonMixed_AndDeduplicatesPreservingOrder()
    {
        var result = await CallAsync(
            "docs://data_operations_guide",
            "bulk_delete_job, bulk_upsert; bulk_delete bulk_upsert, bulk_delete_job");

        Assert.IsFalse(result.IsError ?? false);
        var payload = Structured(result);
        var matched = EntryArray(payload, "matchedSections").Select(n => n.GetValue<string>()).ToArray();
        CollectionAssert.AreEqual(new[] { "bulk_delete_job", "bulk_upsert", "bulk_delete" }, matched);

        var content = payload["content"]?.GetValue<string>() ?? "";
        var idx1 = content.IndexOf("`bulk_delete_job`", StringComparison.Ordinal);
        var idx2 = content.IndexOf("`bulk_upsert`", StringComparison.Ordinal);
        var idx3 = content.IndexOf("`bulk_delete`", StringComparison.Ordinal);
        Assert.IsTrue(idx1 >= 0 && idx2 > idx1 && idx3 > idx2,
            "Returned sections must preserve first-appearance order.");
    }

    [TestMethod]
    [DataRow(null, null, "section_required")]
    [DataRow("", null, "section_required")]
    [DataRow("   ", "   ", "section_required")]
    [DataRow("docs://data_operations_guide", null, "section_required")]
    [DataRow("docs://data_operations_guide", "", "section_required")]
    [DataRow("docs://data_operations_guide", "   ", "section_required")]
    [DataRow("docs://data_operations_guide", " , ; \t ", "section_required")]
    [DataRow("", "bulk_upsert", "name_required")]
    public async Task MissingOrBlankNameOrSection_ReturnsErrorWithNoCatalogOrContent(
        string name, string section, string expectedCode)
    {
        var result = await CallAsync(name, section);

        Assert.IsTrue(result.IsError ?? false);
        Assert.AreEqual(expectedCode, ErrorCode(result));
        var payload = Structured(result);
        Assert.IsNull(payload["content"]);
        Assert.IsNull(payload["instructions"]);
        Assert.IsNull(payload["schemas"]);
    }

    [TestMethod]
    [DataRow("all")]
    [DataRow("ALL")]
    [DataRow("null")]
    [DataRow("default")]
    [DataRow("toc")]
    [DataRow("Bulk_Upsert")]
    [DataRow("bulk-upsert")]
    [DataRow("123_abc")]
    [DataRow("bulk__upsert")]
    [DataRow("_bulk")]
    [DataRow("bulk_")]
    [DataRow("bulk_upsert, all")]
    [DataRow("bulk_upsert; toc")]
    public async Task ReservedOrInvalidSectionKey_FailsAllOrNothingWithNoContentLeaked(string section)
    {
        var result = await CallAsync("docs://data_operations_guide", section);

        Assert.IsTrue(result.IsError ?? false);
        Assert.AreEqual("invalid_section_key", ErrorCode(result));
        var text = Text(result);
        Assert.IsFalse(text.Contains("5,000"), "No Markdown content may be leaked on error.");
        Assert.IsNull(Structured(result)["content"]);
    }

    [TestMethod]
    [DataRow("upsert")] // substring of bulk_upsert — exact match only
    [DataRow("manage_lookup")] // body text in formxml — no body search fallback
    [DataRow("nonexistent_key")]
    [DataRow("bulk_upsert, nonexistent_key")] // mixed valid + missing must fail all-or-nothing
    public async Task MissingSectionKey_FailsAllOrNothingWithSectionNotFoundAndNoLeakedContent(string section)
    {
        var result = await CallAsync("docs://data_operations_guide", section);

        Assert.IsTrue(result.IsError ?? false);
        Assert.AreEqual("section_not_found", ErrorCode(result));
        var text = Text(result);
        Assert.IsFalse(text.Contains("5,000"), "Valid section content must not be leaked when another key is missing.");
        Assert.IsFalse(text.Contains("Available sections:"), "Must not leak full TOC on section_not_found.");
        Assert.IsNull(Structured(result)["content"]);
    }

    [TestMethod]
    [DataRow("schema://formxml")]
    [DataRow("schema://layoutxml")]
    [DataRow("schema://fetchxml")]
    [DataRow("schema://sitemapxml")]
    [DataRow("fetchxml_schema")]
    public async Task SchemaUris_RejectedByReadInstruction_DirectedToResourcesRead(string name)
    {
        var result = await CallAsync(name, "table");

        Assert.IsTrue(result.IsError ?? false);
        Assert.AreEqual("schema_use_resource", ErrorCode(result));
        StringAssert.Contains(Text(result), "resources/read");
    }

    [TestMethod]
    public async Task UnknownGuide_ReturnsGuideNotFound()
    {
        var result = await CallAsync("docs://nonexistent_guide", "some_key");

        Assert.IsTrue(result.IsError ?? false);
        Assert.AreEqual("guide_not_found", ErrorCode(result));
    }

    [TestMethod]
    public void RootDocsGuides_AreNotRegisteredAsMcpResources_OnlySchemaResourcesRemain()
    {
        Assert.IsNull(typeof(InstructionResources).GetCustomAttribute<McpServerResourceTypeAttribute>(),
            "InstructionResources must not register root docs:// guides as MCP resources.");
        var docResourceMethods = typeof(InstructionResources)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .Where(m => m.GetCustomAttribute<McpServerResourceAttribute>() != null)
            .ToList();
        Assert.AreEqual(0, docResourceMethods.Count);

        Assert.AreEqual(4, McpServerHost.GetResourceCount(),
            "Only the 4 schema:// XML resources should be registered.");
    }

    [TestMethod]
    public void ToolsListDescriptions_MatchSourceDescriptionAttributes_CharacterForCharacter()
    {
        var services = new ServiceCollection();
        services.AddMcpServer()
            .WithToolsFromAssembly(typeof(McpServerHost).Assembly)
            .WithResourcesFromAssembly(typeof(McpServerHost).Assembly);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<McpServerOptions>>().Value;
        McpServerHost.ConfigureToolCatalog(options, McpServerHost.GetToolCatalog());

        var sourceDescriptions = typeof(McpServerHost).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null)
            .ToDictionary(
                m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name ?? m.Name,
                m => m.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description ?? "",
                StringComparer.Ordinal);

        Assert.AreEqual(14, sourceDescriptions.Count);
        Assert.AreEqual(14, options.ToolCollection.Count);

        foreach (var registered in options.ToolCollection)
        {
            var name = registered.ProtocolTool.Name;
            Assert.IsTrue(sourceDescriptions.TryGetValue(name, out var expected),
                $"Unexpected tool '{name}' in ToolCollection.");
            Assert.AreEqual(expected, registered.ProtocolTool.Description,
                $"Tool '{name}' description was modified at runtime; tools/list must match [Description] in source character-for-character.");
        }

        // Verify no root docs:// resource is in ResourceCollection, and all 4 schema:// resources are present.
        var uris = options.ResourceCollection
            .Select(r => r.ProtocolResource.Uri)
            .ToList();
        Assert.IsFalse(uris.Any(u => u != null && u.StartsWith("docs://", StringComparison.OrdinalIgnoreCase)),
            "No root docs:// resource may be registered in ResourceCollection.");
        CollectionAssert.AreEquivalent(
            new[] { "schema://formxml", "schema://layoutxml", "schema://fetchxml", "schema://sitemapxml" },
            uris);
    }

    [TestMethod]
    public async Task AllToolDescriptions_EveryReferencedGuideAndSectionKey_ResolvesCleanly()
    {
        var toolMethods = typeof(McpServerHost).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null && t != typeof(ReadInstructionTool))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null)
            .ToList();

        var singleGuideRegex = new Regex(
            @"Optional read_instruction \((docs://[a-z0-9_]+)\):\s*sections\s+([^\n.]+)",
            RegexOptions.CultureInvariant);
        var multiGuideLineRegex = new Regex(
            @"^- (docs://[a-z0-9_]+) \| sections:\s*(.+)$",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        var totalChecked = 0;

        foreach (var method in toolMethods)
        {
            var toolName = method.GetCustomAttribute<McpServerToolAttribute>()!.Name ?? method.Name;
            var desc = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description ?? "";

            var pairs = new List<(string Guide, string Mapping)>();
            foreach (Match m in singleGuideRegex.Matches(desc))
                pairs.Add((m.Groups[1].Value, m.Groups[2].Value));
            foreach (Match m in multiGuideLineRegex.Matches(desc))
                pairs.Add((m.Groups[1].Value, m.Groups[2].Value));

            foreach (var (guide, mapping) in pairs)
            {
                var trimmedMapping = mapping.Trim();
                if (trimmedMapping.StartsWith("sections ", StringComparison.OrdinalIgnoreCase))
                    trimmedMapping = trimmedMapping.Substring("sections ".Length).Trim();

                foreach (var entry in trimmedMapping.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var part = entry.Trim();
                    var eq = part.IndexOf('=');
                    if (eq > 0)
                    {
                        var label = part.Substring(0, eq).Trim();
                        var keysPart = part.Substring(eq + 1).Trim();
                        Assert.AreNotEqual(label, keysPart,
                            $"Tool '{toolName}' has redundant self-mapping '{label}={keysPart}'; write '{keysPart}' directly.");
                        part = keysPart;
                    }
                    var res = await CallAsync(guide, part);
                    Assert.IsFalse(res.IsError ?? false,
                        $"Tool '{toolName}' references '{guide}' section '{part}' which failed: {Text(res)}");
                    totalChecked++;
                }
            }
        }

        Assert.IsTrue(totalChecked >= 20, $"Expected to verify >= 20 tool description guide entries, checked {totalChecked}.");
    }
}
