using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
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
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ReadInstruction;

[TestClass]
[DoNotParallelize] // Tests temporarily change the process-wide McpToolResults.ClientName.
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
    public async Task AllGuides_EveryH2HasValidUniqueSnakeCaseKey_AndNoReservedKeys()
    {
        Assert.AreEqual(15, ReadInstructionTool.GuideEntries.Length);
        Assert.IsTrue(ReadInstructionTool.GuideEntries.Any(e => e.Name == "instructions_for_dialogxml"));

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
    public async Task FileBackupSection_ListsBothPathsAndFullSizeImageBehavior()
    {
        var result = await CallAsync("docs://data_operations_guide", "file_backup");
        Assert.IsFalse(result.IsError ?? false, Text(result));
        var content = Structured(result)["content"]!.GetValue<string>();
        StringAssert.Contains(content, "backupPath");
        StringAssert.Contains(content, "metaBackupPath");
        StringAssert.Contains(content, "payload.backup_path");
        StringAssert.Contains(content, "full-size");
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
        // Errors carry only the 3-part shape; no legacy catalog/entry/schema fields may reappear.
        CollectionAssert.AreEquivalent(new[] { "error", "hint", "details" }, payload.Select(p => p.Key).ToArray());
    }

    [TestMethod]
    [DataRow("name", "[\"docs://data_operations_guide\"]", "array")]
    [DataRow("name", "42", "number")]
    [DataRow("name", "true", "boolean")]
    [DataRow("name", "{}", "object")]
    [DataRow("section", "[\"bulk_upsert\"]", "array")]
    [DataRow("section", "1", "number")]
    [DataRow("section", "false", "boolean")]
    [DataRow("section", "{\"key\":\"bulk_upsert\"}", "object")]
    public async Task NonStringJsonArgument_ReturnsThreePartError_InsteadOfSdkBindingFailure(
        string parameter, string json, string receivedType)
    {
        var node = JsonNode.Parse(json);
        var result = await new ReadInstructionTool().read_instruction(
            name: parameter == "name" ? node : "docs://data_operations_guide",
            section: parameter == "section" ? node : "bulk_upsert");

        Assert.IsTrue(result.IsError ?? false);
        Assert.AreEqual("invalid_argument_type", ErrorCode(result));
        var text = Text(result);
        StringAssert.StartsWith(text, $"[Error] Parameter '{parameter}' must be a JSON string.\n[Hint] ");
        StringAssert.Contains(text, "read_instruction(name='docs://data_operations_guide', section='bulk_upsert')");
        var payload = Structured(result);
        Assert.AreEqual(parameter, payload["details"]?["parameter"]?.GetValue<string>());
        Assert.AreEqual(receivedType, payload["details"]?["receivedType"]?.GetValue<string>());
        Assert.IsNull(payload["content"]);
    }

    [TestMethod]
    [DataRow("all")]
    [DataRow("ALL")]
    [DataRow("null")]
    [DataRow("default")]
    [DataRow("toc")]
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
        StringAssert.Contains(text, "Available sections in 'data_operations_guide':");
        Assert.IsNotNull(Structured(result)["details"]?["availableSections"]);
        Assert.IsNull(Structured(result)["content"]);
    }

    [TestMethod]
    public async Task UppercaseSectionKey_NormalizedToLowercase_ResolvesCleanly()
    {
        var result = await CallAsync("docs://data_operations_guide", "Bulk_Upsert");
        Assert.IsFalse(result.IsError ?? false, Text(result));
        StringAssert.Contains(Structured(result)["content"]!.GetValue<string>(), "5,000");
    }

    [TestMethod]
    public async Task SectionCountLimit_CountsDistinctKeysAfterNormalization()
    {
        var guide = new ReadInstructionTool.GuideEntry("test", "Test", "docs://test",
            () => Task.FromResult("## `a`\n## `b`\n## `c`\n## `d`\n## `e`"));
        var four = await ReadInstructionTool.ReadSectionsAsync(guide.Name, "a, b, c, d, A", _ => guide);
        Assert.IsFalse(four.IsError ?? false, Text(four));
        CollectionAssert.AreEqual(new[] { "a", "b", "c", "d" },
            EntryArray(Structured(four), "matchedSections").Select(k => k.GetValue<string>()).ToArray());

        var five = await ReadInstructionTool.ReadSectionsAsync(guide.Name, "a, b, c, d, e", _ => guide);
        Assert.AreEqual("too_many_sections", ErrorCode(five));
    }

    [TestMethod]
    [DataRow(16384)]
    [DataRow(16385)]
    public async Task MultiSectionLimit_CountsUtf8BytesIncludingTwoNewlines(int bytes)
    {
        const string prefix = "## `a`\né\n\n## `b`\n";
        var markdown = prefix + new string('x', bytes - Encoding.UTF8.GetByteCount(prefix));
        var guide = new ReadInstructionTool.GuideEntry("test", "Test", "docs://test", () => Task.FromResult(markdown));
        var result = await ReadInstructionTool.ReadSectionsAsync(guide.Name, "a,b", _ => guide);
        if (bytes == 16384)
        {
            Assert.IsFalse(result.IsError ?? false, Text(result));
            Assert.AreEqual(markdown, Structured(result)["content"].GetValue<string>());
        }
        else
        {
            Assert.AreEqual("section_size_limit_exceeded", ErrorCode(result));
            Assert.AreEqual(bytes, Structured(result)["details"]["actualBytes"].GetValue<int>());
            Assert.IsNull(Structured(result)["content"]);
        }
    }

    [TestMethod]
    public async Task TooManySections_RejectedByGapG7Cap()
    {
        var result = await CallAsync("docs://data_operations_guide", "record_access, record_share, poa_report, bulk_upsert, bulk_delete");
        Assert.IsTrue(result.IsError ?? false);
        Assert.AreEqual("too_many_sections", ErrorCode(result));
    }

    [TestMethod]
    public async Task AntigravityClient_ReceivesCleanMarkdownWithoutDetailJsonEscaping()
    {
        var previousClient = DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.McpToolResults.ClientName;
        try
        {
            DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.McpToolResults.ClientName = "antigravity";
            var result = await CallAsync("docs://data_operations_guide", "bulk_upsert");
            Assert.IsFalse(result.IsError ?? false, Text(result));
            var text = Text(result);
            StringAssert.Contains(text, "## `bulk_upsert`");
            Assert.IsFalse(text.Contains("[Detail]"), "Antigravity must receive raw Markdown directly, not escaped [Detail] JSON.");
            Assert.IsNotNull(Structured(result)["content"], "StructuredContent must remain populated for structured clients.");
        }
        finally
        {
            DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.McpToolResults.ClientName = previousClient;
        }
    }

    [TestMethod]
    [DataRow("schema://dialogxml")]
    [DataRow("schema://formxml")]
    [DataRow("schema://layoutxml")]
    [DataRow("schema://fetchxml")]
    [DataRow("fetchxml_schema")]
    public async Task SchemaUris_RejectedByReadInstruction_DirectedToResourcesRead(string name)
    {
        var result = await CallAsync(name, "table");

        Assert.IsTrue(result.IsError ?? false);
        Assert.AreEqual("schema_use_resource", ErrorCode(result));
        StringAssert.Contains(Text(result), "resources/read");
    }

    [TestMethod]
    [DataRow("schema://unknown")]
    [DataRow("schema://formxml/extra")]
    [DataRow("SCHEMA://nosuch")]
    public async Task UnknownSchemaUri_ReturnsSchemaNotFound_WithKnownSchemaList(string name)
    {
        var result = await CallAsync(name, "table");

        Assert.IsTrue(result.IsError ?? false);
        Assert.AreEqual("schema_not_found", ErrorCode(result));
        var text = Text(result);
        StringAssert.StartsWith(text, "[Error] XML schema '");
        StringAssert.Contains(text, "not found.");
        StringAssert.Contains(text, "schema://formxml, schema://layoutxml, schema://fetchxml");
        StringAssert.Contains(text, "resources/read");
        Assert.IsNull(Structured(result)["content"]);
    }

    [TestMethod]
    [DataRow("docs://schema_tools_guide", "column_autonumber", "{RANDSTRING:n}")]
    [DataRow("docs://instructions_for_manage_report", "actions", "devkit report --type upload --create")]
    [DataRow("docs://instructions_for_manage_webresource", "list_detail", "payload.include_content=true")]
    [DataRow("docs://instructions_for_manage_app", "read_before_write", "For `list`, use optional `name`")]
    [DataRow("docs://instructions_for_sql", "conversion_cheat_sheet", "as the SQL reference.")]
    [DataRow("docs://instructions_for_manage_ribbon", "operation_contract", "add_flyout_static")]
    public async Task GuidanceFormerlyInUnreachablePreamble_IsReadableUnderASectionKey(
        string guide, string section, string expectedText)
    {
        var result = await CallAsync(guide, section);

        Assert.IsFalse(result.IsError ?? false, Text(result));
        StringAssert.Contains(Structured(result)["content"]?.GetValue<string>() ?? "", expectedText);
    }

    [TestMethod]
    public async Task AutonumberSection_IsSeparateFromColumnSection_AndColumnPointsToIt()
    {
        var column = await CallAsync("docs://schema_tools_guide", "column");
        var autonumber = await CallAsync("docs://schema_tools_guide", "column_autonumber");

        Assert.IsFalse(column.IsError ?? false, Text(column));
        Assert.IsFalse(autonumber.IsError ?? false, Text(autonumber));
        var columnContent = Structured(column)["content"]?.GetValue<string>() ?? "";
        var autonumberContent = Structured(autonumber)["content"]?.GetValue<string>() ?? "";
        StringAssert.Contains(autonumberContent, "{SEQNUM:n}");
        StringAssert.Contains(columnContent, "read section `column_autonumber`");
        Assert.IsFalse(columnContent.Contains("{SEQNUM:n}"), "Autonumber rules must live in column_autonumber, not in column.");
    }

    [TestMethod]
    [DataRow("table")]
    [DataRow("column")]
    public async Task SchemaGuide_DistinguishesExplicitActionsFromDefaultUpsert(string resource)
    {
        var result = await CallAsync("schema_tools_guide", resource);
        Assert.IsFalse(result.IsError ?? false, Text(result));
        var content = Structured(result)["content"]!.GetValue<string>();
        StringAssert.Contains(content, $"`create` fails if the {resource} already exists");
        StringAssert.Contains(content, $"`update` fails if the {resource} does not exist");
        StringAssert.Contains(content, "`upsert` (default) updates an existing");
        StringAssert.Contains(content, "creates a new one");
        Assert.IsFalse(content.Contains("same automatic detection as `upsert`"));
    }

    [TestMethod]
    [DataRow("table", "top-level `name`", "derived name collision", "rejects `create`")]
    [DataRow("key", "top-level `name`", "payload.schema_name", "case-insensitively")]
    [DataRow("column", "blocked_multiple_targets", "remove_target", "one target remains")]
    [DataRow("column_status", "status_transitions", "action='update'", "rejects `create`")]
    public async Task SchemaGuide_ExplainsSelectorAndMutationGuards(string key, string first, string second, string third)
    {
        var result = await CallAsync("schema_tools_guide", key);
        Assert.IsFalse(result.IsError ?? false, Text(result));
        var content = Structured(result)["content"]!.GetValue<string>();
        foreach (var marker in new[] { first, second, third })
            StringAssert.Contains(content, marker);
        Assert.IsFalse(content.Contains("payload.logical_name"));
        Assert.IsFalse(content.Contains("An explicit match selects Update"));
    }

    [TestMethod]
    [DataRow("instructions_for_manage_admin", "env_settings", "env_apps_teams_ai", "allow_leading_wildcards_in_grid_search", "ms_teams_enabled")]
    [DataRow("instructions_for_manage_admin", "env_settings", "env_orgdb", "disable_empty_address_record_creation", "preserving all other XML elements")]
    [DataRow("instructions_for_manage_admin", "env_settings", "env_overrides", "form_fill_assistance", "setting:EnableGenerativePages")]
    [DataRow("instructions_for_manage_admin", "env_settings", "env_mcp_clients", "allowedmcpclient", "Set-AdminPowerAppEnvironment")]
    [DataRow("instructions_for_manage_admin", "user_setting", "user_setting_regional", "vi-VN (1066) uses 1", "US017")]
    [DataRow("instructions_for_manage_admin", "user_setting", "user_setting_bulk", "Above 20 affected users", "manifest.json")]
    [DataRow("instructions_for_manage_admin", "user_setting", "user_setting_profiles", "list_presets", "Destinations must be unique")]
    [DataRow("schema_tools_guide", "table", "table_options", "is_retention_enabled", "batch rejects `create`")]
    [DataRow("schema_tools_guide", "table", "table_virtual_events", "on_external_created", "Asynchronous Post-Operation")]
    [DataRow("schema_tools_guide", "table", "table_delete", "confirmDeleteTable", "RetrieveDependenciesForDelete")]
    [DataRow("instructions_for_manage_ribbon", "operation_contract", "ribbon_js", "PrimaryControl", "ask the user")]
    [DataRow("instructions_for_manage_ribbon", "operation_contract", "dynamic_flyout", "populate_only_once", "update_flyout_dynamic")]
    [DataRow("instructions_for_manage_ribbon", "operation_contract", "ribbon_rules", "SelectionCountRule", "FormStateRule")]
    [DataRow("instructions_for_manage_ribbon", "operation_contract", "ribbon_dependencies", "isNaN", "supply `[]` to clear")]
    public async Task SplitGuides_LinkToFocusedSectionsWithoutRepeatingTheirDetails(
        string guide, string root, string key, string marker, string guard)
    {
        var main = await CallAsync(guide, root);
        var detail = await CallAsync(guide, key);
        Assert.IsFalse(main.IsError ?? false, Text(main));
        Assert.IsFalse(detail.IsError ?? false, Text(detail));
        var index = Structured(main)["content"]!.GetValue<string>();
        var content = Structured(detail)["content"]!.GetValue<string>();
        StringAssert.Contains(index, $"`{key}`");
        Assert.IsFalse(index.Contains(marker, StringComparison.Ordinal), marker);
        StringAssert.Contains(content, marker);
        StringAssert.Contains(content, guard);
    }

    [TestMethod]
    [DataRow("instructions_for_manage_admin", "env_settings", "is_auto_save_enabled", "Live updates require System Administrator")]
    [DataRow("instructions_for_manage_admin", "user_setting", "same user", "is_send_as_allowed")]
    [DataRow("schema_tools_guide", "table", "derived name collision", "status_transitions")]
    [DataRow("instructions_for_manage_ribbon", "operation_contract", "add_flyout_static", "backupPath")]
    public async Task SplitGuides_KeepCoreActionsAndSafeguardsOnOriginalKeys(string guide, string root, string action, string guard)
    {
        var result = await CallAsync(guide, root);
        Assert.IsFalse(result.IsError ?? false, Text(result));
        var content = Structured(result)["content"]!.GetValue<string>();
        StringAssert.Contains(content, action);
        StringAssert.Contains(content, guard);
    }

    [TestMethod]
    public async Task ColumnSection_KeepsTypeAndDeletionGuidanceForExistingHints()
    {
        var result = await CallAsync("schema_tools_guide", "column");
        Assert.IsFalse(result.IsError ?? false, Text(result));
        var content = Structured(result)["content"]?.GetValue<string>() ?? "";
        foreach (var marker in new[] { "Attribute Type Matrix", "Format Values by Type", "precision_source",
            "RetrieveDependenciesForDelete", "confirmColumnName", "delete.column.json", "delete_options" })
            StringAssert.Contains(content, marker);
    }

    [TestMethod]
    [DataRow("column_formula", "calculated_definition", "Mandatory backup & undo on formula update", "backupPath")]
    [DataRow("column_status", "allowed_transitions", "MCP Elicitation", "verification_failed")]
    public async Task ColumnTopics_AreDiscoverableAndIndependentlyReadable(
        string key, string field, string safeguard, string outcome)
    {
        const string guide = "docs://schema_tools_guide";
        Assert.IsTrue(DescriptionIndexEntries().Any(entry =>
            entry.Tool == "manage_schema" && entry.Guide == guide && entry.Keys.Contains(key)),
            $"manage_schema must advertise {guide} section {key}.");
        var column = await CallAsync(guide, "column");
        var topic = await CallAsync(guide, key);
        Assert.IsFalse(column.IsError ?? false, Text(column));
        Assert.IsFalse(topic.IsError ?? false, Text(topic));
        var main = Structured(column)["content"]?.GetValue<string>() ?? "";
        var details = Structured(topic)["content"]?.GetValue<string>() ?? "";
        StringAssert.Contains(main, $"`{key}`");
        Assert.IsFalse(main.Contains(field), $"Keep {field} in {key}.");
        StringAssert.Contains(details, field);
        StringAssert.Contains(details, safeguard);
        StringAssert.Contains(details, outcome);
    }

    [TestMethod]
    [DataRow("column")]
    [DataRow("column_formula")]
    [DataRow("column_status")]
    public async Task ColumnExamples_UsePublicNamesAndValidJson(string key)
    {
        var result = await CallAsync("schema_tools_guide", key);
        Assert.IsFalse(result.IsError ?? false, Text(result));
        var content = Structured(result)["content"]!.GetValue<string>();
        Assert.IsFalse(content.Contains("payload.logical_name") || content.Contains("`logical_name`"));
        var examples = Regex.Matches(content, @"^```json\n([\s\S]*?)\n```$", RegexOptions.Multiline)
            .Select(m => JsonNode.Parse(m.Groups[1].Value)!.AsObject()).ToArray();
        Assert.IsTrue(examples.Length > 0);
        foreach (var example in examples)
        {
            Assert.IsFalse(example.ContainsKey("logical_name"));
            Assert.IsFalse(example["payload"]?.AsObject().ContainsKey("logical_name") == true);
            if (example["resource"]?.GetValue<string>() == "column" &&
                example["action"]?.GetValue<string>() is "update" or "delete")
                Assert.IsFalse(string.IsNullOrWhiteSpace(example["name"]?.GetValue<string>()));
        }
        if (key == "column_formula")
            Assert.IsTrue(examples.Any(e => e["name"] != null && e["payload"]?["formula_expression"] != null));
        if (key == "column_status")
            foreach (var field in new[] { "add_options", "update_options", "delete_options" })
                Assert.IsTrue(examples.Any(e => e.Count == 1 && e[field] is JsonArray { Count: > 0 }), field);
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
            new[] { "schema://dialogxml", "schema://formxml", "schema://layoutxml", "schema://fetchxml" },
            uris);
    }

    private const string ReadInstructionIndexHeader = "Optional read_instruction (name | sections):";

    // The one index format every tool description uses for read_instruction:
    //   Optional read_instruction (name | sections):
    //   - docs://<guide> | sections: <label>=<keys>, <keys>; <keys>
    // A "label=key" group must stand alone in its own ";" group.
    private static readonly Regex DescriptionIndexLineRegex = new(
        @"^- (docs://[a-z0-9_]+) \| sections:\s*(.+)$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static IEnumerable<MethodInfo> IndexedToolMethods() =>
        typeof(McpServerHost).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null && t != typeof(ReadInstructionTool))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null);

    private static bool RepeatsSectionLabel(string label, string[] keys)
    {
        var normalized = label.Replace(' ', '_').Replace('/', '_').ToLowerInvariant();
        // Some removed labels paraphrased a key or repeated the SQL guide's subject.
        var key = normalized switch
        {
            "env_setting" => "env_settings",
            "record_fields" => "field_formats",
            "events_and_controls" => "specialized_controls",
            "add_components" => "app_components",
            "sql" => "inspect_schema",
            _ => null
        };
        return keys.Any(k => k == key || $"_{k}_".Contains($"_{normalized}_", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    [DataRow("env_setting=env_settings")]
    [DataRow("record fields=field_formats")]
    [DataRow("roles=read_roles, set_roles")]
    [DataRow("fields=manage_fields, manage_subgrid")]
    [DataRow("events_and_controls=libraries_events, specialized_controls")]
    [DataRow("conventions=naming_conventions, placement_rules")]
    [DataRow("reference=structure_reference, control_classids")]
    [DataRow("nav=nav_positions, nav_examples")]
    [DataRow("add_components=app_components, pages_bpf_wiring")]
    [DataRow("sql=inspect_schema, column_types, paging_limits, conversion_cheat_sheet")]
    public void RedundantLabels_IncludeAliasesAndGroups(string entry)
    {
        var parts = entry.Split('=');
        Assert.IsTrue(RepeatsSectionLabel(parts[0], parts[1].Split(',', StringSplitOptions.TrimEntries)));
    }

    // (Tool, Guide, SectionArgument, Keys). SectionArgument is the advertised text of one ";" group
    // without an optional "label=" prefix, so it is exactly what a caller may pass as `section`.
    private static List<(string Tool, string Guide, string SectionArgument, string[] Keys)> DescriptionIndexEntries()
    {
        var entries = new List<(string, string, string, string[])>();
        foreach (var method in IndexedToolMethods())
        {
            var toolName = method.GetCustomAttribute<McpServerToolAttribute>()!.Name ?? method.Name;
            var desc = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description ?? "";

            foreach (Match m in DescriptionIndexLineRegex.Matches(desc))
            {
                var guide = m.Groups[1].Value;
                foreach (var entry in m.Groups[2].Value.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var part = entry.Trim();
                    var eq = part.IndexOf('=');
                    var label = eq > 0 ? part[..eq].Trim() : null;
                    if (label != null) part = part[(eq + 1)..].Trim();
                    var keys = part.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(k => k.Trim()).ToArray();
                    Assert.IsTrue(keys.Length > 0, $"Tool '{toolName}' advertises an empty section group for '{guide}'.");
                    if (label != null)
                        Assert.IsFalse(RepeatsSectionLabel(label, keys),
                            $"Tool '{toolName}' has redundant label '{label}={part}'; write '{part}' directly.");
                    entries.Add((toolName, guide, part, keys));
                }
            }
        }
        return entries;
    }

    [TestMethod]
    public async Task AllToolDescriptions_EveryAdvertisedSectionArgument_ResolvesCleanly()
    {
        var entries = DescriptionIndexEntries();

        foreach (var (toolName, guide, _, keys) in entries)
        {
            foreach (var key in keys)
            {
                var res = await CallAsync(guide, key);
                Assert.IsFalse(res.IsError ?? false,
                    $"Tool '{toolName}' references '{guide}' section '{key}' which failed: {Text(res)}");
            }
        }

        Assert.IsTrue(entries.Count >= 20, $"Expected to verify >= 20 tool description guide entries, checked {entries.Count}.");
    }

    [TestMethod]
    public async Task AllToolDescriptions_EveryAdvertisedGroup_ResolvesInOneCall()
    {
        foreach (var (tool, guide, argument, keys) in DescriptionIndexEntries())
            await AssertSectionsAsync(tool, guide, argument, keys);
    }

    [TestMethod]
    public Task ReadInstruction_ParameterExamples_ResolveInOneCall()
    {
        var method = typeof(ReadInstructionTool).GetMethod(nameof(ReadInstructionTool.read_instruction));
        var description = method.GetParameters().Single(p => p.Name == "section")
            .GetCustomAttribute<System.ComponentModel.DescriptionAttribute>().Description;
        return AssertExamplesAsync("read_instruction", description);
    }

    [TestMethod]
    public Task ScaffoldMdaModule_GuideExamples_ResolveInOneCall() =>
        AssertExamplesAsync("scaffold_mda_module", DevKitPrompts.ScaffoldMdaModule("Tickets", "CoreSol"));

    [TestMethod]
    public Task GuideExamples_AcceptFlexibleWhitespaceAndQuotes() =>
        AssertExamplesAsync("example", """
            read_instruction ( name = "schema_tools_guide",
                section = "dependencies, component_layers" )
            read_instruction(name='schema_tools_guide',section='column')
            """);

    [TestMethod]
    [DataRow("read_instruction(name='schema_tools_guide',section='nonexistent_key')", "section_not_found")]
    [DataRow("read_instruction(name='schema_tools_guide', section='column'", "Malformed")]
    public async Task GuideExamples_RejectInvalidSecondCall(string secondCall, string expectedError)
    {
        var text = "read_instruction(name='schema_tools_guide', section='table') or " + secondCall;
        var error = await Assert.ThrowsExactlyAsync<AssertFailedException>(() => AssertExamplesAsync("example", text));
        StringAssert.Contains(error.Message, "example #2");
        StringAssert.Contains(error.Message, expectedError);
    }

    private static async Task AssertExamplesAsync(string source, string description)
    {
        // Find call sites independently so one valid example cannot hide a malformed one.
        var calls = Regex.Matches(description, @"\bread_instruction\s*\(");
        Assert.IsTrue(calls.Count > 0, description);
        var arguments = new Regex("""
            \G\s*name\s*=\s*(?<q1>['"])(?<guide>[^'"]+)\k<q1>\s*,\s*section\s*=\s*(?<q2>['"])(?<keys>[^'"]+)\k<q2>\s*\)
            """);
        for (var i = 0; i < calls.Count; i++)
        {
            var call = calls[i];
            var context = $"{source} #{i + 1}";
            var match = arguments.Match(description, call.Index + call.Length);
            Assert.IsTrue(match.Success, $"Malformed {context}: {description[call.Index..]}");
            var argument = match.Groups["keys"].Value;
            await AssertSectionsAsync(context, match.Groups["guide"].Value, argument,
                argument.Split(new[] { ' ', '\t', '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries));
        }
    }

    private static async Task AssertSectionsAsync(string tool, string guide, string argument, string[] keys)
    {
        var result = await CallAsync(guide, argument);
        var context = $"{tool} / {guide} / '{argument}'";
        Assert.IsFalse(result.IsError ?? false, $"{context}: {ErrorCode(result)} {Text(result)}");
        CollectionAssert.AreEqual(keys,
            EntryArray(Structured(result), "matchedSections").Select(k => k.GetValue<string>()).ToArray(), context);
    }

    [TestMethod]
    public async Task EveryGuideSection_IsAdvertisedByAtLeastOneToolDescription()
    {
        // read_instruction has no catalog/TOC mode, so an unadvertised section is unreachable for agents.
        var advertised = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, guide, _, keys) in DescriptionIndexEntries())
            foreach (var key in keys)
                advertised.Add(guide + "|" + key);

        var total = 0;
        foreach (var entry in ReadInstructionTool.GuideEntries)
        {
            foreach (var section in ReadInstructionTool.ParseSections(await entry.Load()))
            {
                Assert.IsTrue(advertised.Contains(entry.Uri + "|" + section.Key),
                    $"Section '{section.Key}' of '{entry.Uri}' is readable but no tool description advertises it.");
                total++;
            }
        }

        Assert.IsTrue(total >= 100, $"Expected >= 100 guide sections, found {total}.");
    }

    [TestMethod]
    public void ToolDescriptionsThatMentionReadInstruction_UseTheSingleIndexFormat_WithNoRawGuideMentions()
    {
        var methods = IndexedToolMethods().ToList();
        Assert.AreEqual(13, methods.Count);

        var indexedTools = 0;
        foreach (var method in methods)
        {
            var toolName = method.GetCustomAttribute<McpServerToolAttribute>()!.Name ?? method.Name;
            var desc = method.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()?.Description ?? "";
            if (!desc.Contains("read_instruction") && !desc.Contains("docs://"))
                continue;
            indexedTools++;

            var lines = desc.Split('\n');
            var headerIndex = Array.IndexOf(lines, ReadInstructionIndexHeader);
            Assert.IsTrue(headerIndex >= 0,
                $"Tool '{toolName}' must list read_instruction sections under the '{ReadInstructionIndexHeader}' header.");
            Assert.IsTrue(headerIndex + 1 < lines.Length && DescriptionIndexLineRegex.IsMatch(lines[headerIndex + 1]),
                $"Tool '{toolName}': the index header must be followed directly by '- docs://<guide> | sections: ...' lines.");
            Assert.IsFalse(desc.Contains("Optional read_instruction (docs://"),
                $"Tool '{toolName}' still uses the legacy single-line read_instruction format.");

            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("docs://")) continue;
                Assert.IsTrue(DescriptionIndexLineRegex.IsMatch(lines[i]),
                    $"Tool '{toolName}' line {i + 1} mentions a docs:// guide outside the index format: {lines[i]}");
            }
        }

        Assert.IsTrue(indexedTools >= 11, $"Expected >= 11 tools advertising read_instruction sections, found {indexedTools}.");
    }

    [TestMethod]
    public async Task AllGuides_BeforeFirstKeyedH2_OnlyTitleCalloutAndOneTagline()
    {
        // read_instruction returns keyed H2 sections only, so body text before the first keyed H2 can never be read.
        var keyedH2Regex = new Regex(@"^##\s+`", RegexOptions.CultureInvariant);
        var guidanceLineRegex = new Regex(@"^\s*(?:[-*+]\s|\d+[.)]\s|\||#|>|`{3,}|~{3,})", RegexOptions.CultureInvariant);

        foreach (var entry in ReadInstructionTool.GuideEntries)
        {
            var lines = (await entry.Load()).Replace("\r\n", "\n").Split('\n');
            var firstKeyedH2 = Array.FindIndex(lines, keyedH2Regex.IsMatch);
            Assert.IsTrue(firstKeyedH2 >= 0, $"Guide '{entry.Name}' has no keyed H2 section.");

            var preamble = lines.Take(firstKeyedH2).ToList();
            Assert.AreEqual(1, preamble.Count(l => l.StartsWith("# ", StringComparison.Ordinal)),
                $"Guide '{entry.Name}' must have exactly one H1 title before its first keyed H2.");

            // Before the H1: only the optional routing callout.
            var beforeTitle = preamble.TakeWhile(l => !l.StartsWith("# ", StringComparison.Ordinal))
                .Where(l => l.Trim().Length > 0).ToList();
            Assert.IsTrue(beforeTitle.All(l => l.StartsWith("> ", StringComparison.Ordinal)),
                $"Guide '{entry.Name}' has body text before its H1 that read_instruction can never return: " +
                string.Join(" | ", beforeTitle));

            // After the H1: at most one short plain-text tagline; no lists, tables, fences, or rules.
            var afterTitle = preamble.SkipWhile(l => !l.StartsWith("# ", StringComparison.Ordinal)).Skip(1)
                .Where(l => l.Trim().Length > 0).ToList();
            Assert.IsTrue(afterTitle.Count <= 1,
                $"Guide '{entry.Name}' has {afterTitle.Count} body line(s) between its H1 and its first keyed H2 that read_instruction can never return: " +
                string.Join(" | ", afterTitle));
            var tagline = afterTitle.FirstOrDefault() ?? "";
            Assert.IsTrue(tagline.Length <= 300 && !guidanceLineRegex.IsMatch(tagline),
                $"Guide '{entry.Name}': the line under the H1 must be one short plain sentence, not guidance: {tagline}");
        }
    }

    [TestMethod]
    public async Task AllGuides_HaveNoDeadPreH1RoutingCallouts()
    {
        foreach (var entry in ReadInstructionTool.GuideEntries)
        {
            var text = (await entry.Load()).TrimStart();
            Assert.IsTrue(text.StartsWith("# ", StringComparison.Ordinal),
                $"Guide '{entry.Name}' should start directly with its '# ' H1 heading (no dead pre-H1 routing callout).");
        }
    }

    [TestMethod]
    public async Task AllGuides_JsonRouterExamples_HaveNoRemovedLegacyPayloadKeys()
    {
        var removedLegacyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "assembly_id", "logical_name", "relationship_name", "optionset_name",
            "app_name", "role_id", "variable_name", "entities"
        };
        var fenceRegex = new Regex(@"```json\s*\r?\n([\s\S]*?)```", RegexOptions.CultureInvariant);
        var violations = new List<string>();

        foreach (var entry in ReadInstructionTool.GuideEntries)
        {
            var content = await entry.Load();
            foreach (Match match in fenceRegex.Matches(content))
            {
                var block = match.Groups[1].Value.Trim();
                if (!block.StartsWith("{", StringComparison.Ordinal))
                    continue;
                try
                {
                    using var doc = JsonDocument.Parse(block);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("resource", out var resProp))
                        continue;

                    var resource = resProp.GetString() ?? "";
                    foreach (var bagName in new[] { "payload", "options" })
                    {
                        if (!root.TryGetProperty(bagName, out var bag) || bag.ValueKind != JsonValueKind.Object)
                            continue;
                        foreach (var prop in bag.EnumerateObject())
                        {
                            // Note: manage_commanding(command) legitimately has payload.app_name (not a removed legacy key).
                            if (string.Equals(resource, "command", StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(prop.Name, "app_name", StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (removedLegacyKeys.Contains(prop.Name))
                                violations.Add($"{entry.Name} ({resource}.{bagName}.{prop.Name})");
                        }
                    }
                }
                catch (JsonException)
                {
                    // Non-strict illustrative snippet with comments/ellipses — skip JSON parsing.
                }
            }
        }

        Assert.AreEqual(0, violations.Count,
            "Found removed D-07 legacy keys in guide JSON examples: " + string.Join(", ", violations));
    }
}
