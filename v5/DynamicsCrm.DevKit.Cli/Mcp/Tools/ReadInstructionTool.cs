using DynamicsCrm.DevKit.Cli.Mcp.Resources;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public class ReadInstructionTool
    {
        internal sealed record GuideEntry(
            string Name,
            string Title,
            string Uri,
            Func<Task<string>> Load);

        internal sealed record MarkdownSection(string Key, string Title, string Heading, string Content, int LineCount);

        internal static readonly Regex SectionKeyRegex = new(
            "^[a-z][a-z0-9]*(?:_[a-z0-9]+)*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static readonly HashSet<string> ReservedSectionKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "all", "null", "default", "toc"
        };

        private static readonly Regex H2SectionHeaderRegex = new(
            "^##\\s+`([^`]+)`(?:\\s*(?:\u2014|--|-)\\s*(.*))?$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex FenceRegex = new(
            "^\\s*(`{3,}|~{3,})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private const int MaxSectionsPerCall = 4;
        private const int MaxCombinedBytesPerCall = 16 * 1024;

        private static readonly char[] SectionDelimiters = [' ', '\t', '\r', '\n', ',', ';'];

        private static readonly Dictionary<string, string> SchemaUriMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["dialogxml_schema"] = "schema://dialogxml",
            ["schema://dialogxml"] = "schema://dialogxml",
            ["dialogxml"] = "schema://dialogxml",
            ["formxml_schema"] = "schema://formxml",
            ["schema://formxml"] = "schema://formxml",
            ["formxml"] = "schema://formxml",
            ["layoutxml_schema"] = "schema://layoutxml",
            ["schema://layoutxml"] = "schema://layoutxml",
            ["layoutxml"] = "schema://layoutxml",
            ["fetchxml_schema"] = "schema://fetchxml",
            ["schema://fetchxml"] = "schema://fetchxml",
            ["fetchxml"] = "schema://fetchxml",
        };

        internal static readonly GuideEntry[] GuideEntries =
        [
            new("data_operations_guide", "Dataverse Data Operations & Query Guide", "docs://data_operations_guide",
                () => Task.FromResult(InstructionResources.DataOperationsGuide())),
            new("instructions_for_sql", "Dataverse SQL Query Instructions", "docs://instructions_for_sql",
                () => Task.FromResult(InstructionResources.SqlInstructions())),
            new("instructions_for_manage_ribbon", "Dataverse RibbonDiffXml Editing Instructions", "docs://instructions_for_manage_ribbon",
                () => Task.FromResult(InstructionResources.ManageRibbonInstructions())),
            new("instructions_for_manage_command", "Dataverse Modern Command Bar Editing Instructions", "docs://instructions_for_manage_command",
                () => Task.FromResult(InstructionResources.ManageCommandInstructions())),
            new("instructions_for_manage_report", "Dataverse Report Management Instructions", "docs://instructions_for_manage_report",
                () => Task.FromResult(InstructionResources.ManageReportInstructions())),
            new("instructions_for_manage_document_template", "Dataverse Document Template Management Instructions", "docs://instructions_for_manage_document_template",
                () => Task.FromResult(InstructionResources.ManageDocumentTemplateInstructions())),
            new("instructions_for_manage_webresource", "Dataverse WebResource Management Instructions", "docs://instructions_for_manage_webresource",
                () => Task.FromResult(InstructionResources.ManageWebResourceInstructions())),
            new("instructions_for_manage_admin", "Dataverse Admin Management Instructions", "docs://instructions_for_manage_admin",
                () => Task.FromResult(InstructionResources.ManageAdminInstructions())),
            new("instructions_for_manage_app", "Dataverse Model-Driven App Management Instructions", "docs://instructions_for_manage_app",
                () => Task.FromResult(InstructionResources.ManageAppInstructions())),
            new("instructions_for_dialogxml", "Native Dialog XML", "docs://instructions_for_dialogxml",
                () => Task.FromResult(InstructionResources.DialogInstructions())),
            new("instructions_for_formxml", "Dataverse FormXML Editing Instructions", "docs://instructions_for_formxml",
                () => Task.FromResult(InstructionResources.FormXmlInstructions())),
            new("instructions_for_views", "Dataverse View Editing Instructions", "docs://instructions_for_views",
                () => Task.FromResult(InstructionResources.ViewInstructions())),
            new("schema_tools_guide", "Dataverse Schema Tools Guide", "docs://schema_tools_guide",
                () => Task.FromResult(InstructionResources.SchemaToolsGuide())),
            new("server_logic_guide", "Dataverse Server Logic & Automation Guide", "docs://server_logic_guide",
                () => Task.FromResult(InstructionResources.ServerLogicGuide())),
            new("solution_rea_guide", "Dataverse Solution REA (Managed to Unmanaged) Guide", "docs://solution_rea_guide",
                () => Task.FromResult(InstructionResources.SolutionReaGuide())),
        ];

        [McpServerTool(Name = "read_instruction", Title = "Read specific instruction section(s)",
            Idempotent = true, Destructive = false, ReadOnly = true,
            UseStructuredContent = true, OutputSchemaType = typeof(ReadInstructionResult)),
        Description(
            "Read one or more exact H2 sections from a docs:// instruction guide listed in a tool description. " +
            "Both name and section are required. Max 4 sections after deduplication. For multiple sections only, the combined limit is 16 KiB (16,384 UTF-8 bytes). " +
            "No full-guide, catalog, or TOC mode; read schema:// XML schemas via resources/read.")]
        public Task<CallToolResult> read_instruction(
            [Description("Guide URI or name listed in a tool description, e.g. 'docs://data_operations_guide' or 'data_operations_guide'. Required.")] JsonNode name = null,
            [Description("Required. Exact snake_case keys separated by space, comma, or semicolon. Example: read_instruction(name='schema_tools_guide', section='dependencies, component_layers'). Reserved: all, null, default, toc.")] JsonNode section = null)
        {
            // Both arguments bind as JsonNode so a wrong JSON type gets the [Error]/[Hint]/[Detail] shape
            // below instead of the SDK's generic "An error occurred invoking" text. McpInputSchemaEnricher
            // still advertises both as type "string".
            var (nameText, nameError) = ReadStringArgument(name, "name");
            if (nameError != null) return Task.FromResult(nameError);
            var (sectionText, sectionError) = ReadStringArgument(section, "section");
            if (sectionError != null) return Task.FromResult(sectionError);
            return ReadSectionsAsync(nameText, sectionText, FindGuide);
        }

        private static (string Text, CallToolResult Error) ReadStringArgument(JsonNode node, string parameter)
        {
            if (node == null || node.GetValueKind() == JsonValueKind.Null) return (null, null);
            if (node is JsonValue value && value.TryGetValue<string>(out var text)) return (text, null);

            var kind = node.GetValueKind();
            var receivedType = kind == JsonValueKind.True || kind == JsonValueKind.False
                ? "boolean"
                : kind.ToString().ToLowerInvariant();
            return (null, McpToolResults.Error(
                $"Parameter '{parameter}' must be a JSON string.",
                "Pass one string per parameter, e.g. read_instruction(name='docs://data_operations_guide', section='bulk_upsert'). " +
                "Separate multiple section keys with space, comma, or semicolon inside the section string.",
                details: new { code = "invalid_argument_type", parameter, receivedType }));
        }

        internal static async Task<CallToolResult> ReadSectionsAsync(string name, string section, Func<string, GuideEntry> findGuide)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                var missingSection = string.IsNullOrWhiteSpace(section);
                var code = missingSection ? "section_required" : "name_required";
                return McpToolResults.Error(
                    "Both 'name' and 'section' are required. Full-guide and catalog reads are not supported.",
                    "Pass the docs:// guide name and exact snake_case section key(s) listed in the target tool's description.",
                    details: new { code });
            }

            var normalizedName = name.Trim().TrimEnd('/');

            if (SchemaUriMap.TryGetValue(normalizedName, out var schemaUri))
            {
                return McpToolResults.Error(
                    $"XML schema '{schemaUri}' is not served by read_instruction.",
                    $"Read '{schemaUri}' directly via MCP resources/read.",
                    details: new { code = "schema_use_resource", uri = schemaUri });
            }

            if (normalizedName.StartsWith("schema://", StringComparison.OrdinalIgnoreCase))
            {
                var knownSchemaUris = SchemaUriMap.Values.Distinct().ToList();
                return McpToolResults.Error(
                    $"XML schema '{normalizedName}' not found.",
                    $"Known schema URIs: {string.Join(", ", knownSchemaUris)}. Read them via MCP resources/read.",
                    details: new { code = "schema_not_found", name = normalizedName, knownSchemaUris });
            }

            if (section == null)
            {
                return McpToolResults.Error(
                    "Parameter 'section' is required and cannot be null or omitted.",
                    "Pass one or more exact snake_case section keys listed in the target tool's description.",
                    details: new { code = "section_required", name = normalizedName });
            }

            var rawTokens = section.Split(SectionDelimiters, StringSplitOptions.RemoveEmptyEntries);
            if (rawTokens.Length == 0)
            {
                return McpToolResults.Error(
                    "Parameter 'section' must contain at least one exact snake_case section key.",
                    "Pass one or more exact snake_case section keys separated by space, comma, or semicolon.",
                    details: new { code = "section_required", name = normalizedName });
            }

            // Normalize to lowercase and deduplicate preserving first-appearance order.
            var requestedKeys = new List<string>(rawTokens.Length);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rawToken in rawTokens)
            {
                var token = rawToken.Trim().ToLowerInvariant();
                if (token.Length > 0 && seen.Add(token))
                    requestedKeys.Add(token);
            }

            if (requestedKeys.Count > MaxSectionsPerCall)
            {
                return McpToolResults.Error(
                    $"Too many section keys requested ({requestedKeys.Count}). Maximum is {MaxSectionsPerCall} sections per call.",
                    $"Request at most {MaxSectionsPerCall} targeted section keys needed for your current action.",
                    details: new { code = "too_many_sections", name = normalizedName, maxSections = MaxSectionsPerCall, requestedCount = requestedKeys.Count });
            }

            // Validate ALL requested keys before returning any content (all-or-nothing).
            var invalidKeys = requestedKeys
                .Where(k => ReservedSectionKeys.Contains(k) || !SectionKeyRegex.IsMatch(k))
                .ToList();
            if (invalidKeys.Count > 0)
            {
                return McpToolResults.Error(
                    $"Invalid section key(s): {string.Join(", ", invalidKeys)}.",
                    "Section keys must be lowercase snake_case matching ^[a-z][a-z0-9]*(?:_[a-z0-9]+)*$ and cannot be reserved words (all, null, default, toc).",
                    details: new { code = "invalid_section_key", name = normalizedName, invalidKeys });
            }

            var entry = findGuide(normalizedName);
            if (entry == null)
            {
                var availableGuides = GuideEntries.Select(g => g.Uri).ToArray();
                return McpToolResults.Error(
                    $"Instruction guide '{name}' not found.",
                    $"Available guides: {string.Join(", ", availableGuides)}.",
                    details: new { code = "guide_not_found", name = normalizedName, availableGuides });
            }

            var fullContent = await entry.Load();
            var totalLines = CountLines(fullContent);
            var sections = ParseSections(fullContent);
            var sectionMap = new Dictionary<string, MarkdownSection>(StringComparer.Ordinal);
            foreach (var s in sections)
            {
                if (!sectionMap.ContainsKey(s.Key))
                    sectionMap[s.Key] = s;
            }

            var missingKeys = requestedKeys
                .Where(k => !sectionMap.ContainsKey(k))
                .ToList();
            if (missingKeys.Count > 0)
            {
                var availableSections = sections.Select(s => s.Key).ToArray();
                return McpToolResults.Error(
                    $"Section key(s) not found in '{entry.Name}': {string.Join(", ", missingKeys)}.",
                    $"Available sections in '{entry.Name}': {string.Join(", ", availableSections)}.",
                    details: new { code = "section_not_found", name = entry.Name, uri = entry.Uri, missingKeys, availableSections });
            }

            var matched = requestedKeys.Select(k => sectionMap[k]).ToList();
            var combined = string.Join("\n\n", matched.Select(m => m.Content));
            var combinedBytes = System.Text.Encoding.UTF8.GetByteCount(combined);
            if (matched.Count > 1 && combinedBytes > MaxCombinedBytesPerCall)
            {
                return McpToolResults.Error(
                    $"Combined guide payload ({combinedBytes:N0} bytes) exceeds the {MaxCombinedBytesPerCall:N0}-byte limit for multi-section calls.",
                    "Request fewer section keys per call.",
                    details: new { code = "section_size_limit_exceeded", name = entry.Name, uri = entry.Uri, maxBytes = MaxCombinedBytesPerCall, actualBytes = combinedBytes, requestedKeys });
            }
            const int maxSingleSectionBytes = 32 * 1024;
            if (matched.Count == 1 && combinedBytes > maxSingleSectionBytes)
            {
                var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(null, "default", "instructions");
                var filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, Guid.NewGuid(), $"{entry.Name}_{matched[0].Key}.md", combined);
                var preview = combined.Substring(0, Math.Min(4096, combined.Length)) + $"\n\n... [truncated ({combinedBytes:N0} bytes), full section written to '{filePath}']";
                var offloadedPayload = new ReadInstructionResult
                {
                    Kind = "instruction",
                    Mode = "section",
                    Name = entry.Name,
                    Title = entry.Title,
                    Uri = entry.Uri,
                    Lines = CountLines(combined),
                    TotalLines = totalLines,
                    MatchedSections = matched.Select(m => m.Key).ToList(),
                    Content = preview
                };
                return McpToolResults.Success(
                    $"Instruction '{entry.Name}' ({entry.Uri}): section [{matched[0].Key}] ({combinedBytes:N0} bytes) written to '{filePath}'.",
                    offloadedPayload,
                    hint: McpFileOffloadHint.InspectFile(filePath));
            }
            var matchedLines = CountLines(combined);
            var matchedKeys = matched.Select(m => m.Key).ToList();

            var payload = new ReadInstructionResult
            {
                Kind = "instruction",
                Mode = "section",
                Name = entry.Name,
                Title = entry.Title,
                Uri = entry.Uri,
                Lines = matchedLines,
                TotalLines = totalLines,
                MatchedSections = matchedKeys,
                Content = combined
            };

            return McpToolResults.Success(
                $"Instruction '{entry.Name}' ({entry.Uri}): returned {matched.Count} section(s) [{string.Join(", ", matchedKeys)}] ({matchedLines} of {totalLines} lines).",
                payload);
        }

        internal static GuideEntry FindGuide(string normalizedName)
        {
            foreach (var entry in GuideEntries)
            {
                if (string.Equals(entry.Name, normalizedName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.Uri, normalizedName, StringComparison.OrdinalIgnoreCase))
                    return entry;
            }
            return null;
        }

        internal static List<MarkdownSection> ParseSections(string markdown)
        {
            var result = new List<MarkdownSection>();
            if (string.IsNullOrEmpty(markdown)) return result;

            var lines = markdown.Replace("\r\n", "\n").Split('\n');
            var sectionStarts = new List<(int LineIndex, string Key, string Title, string Heading)>();

            string activeFenceChar = null;
            int activeFenceLen = 0;

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var fenceMatch = FenceRegex.Match(line);
                if (fenceMatch.Success)
                {
                    var marker = fenceMatch.Groups[1].Value;
                    var markerChar = marker.Substring(0, 1);
                    if (activeFenceChar == null)
                    {
                        activeFenceChar = markerChar;
                        activeFenceLen = marker.Length;
                    }
                    else if (markerChar == activeFenceChar && marker.Length >= activeFenceLen && line.Trim().Length == marker.Length)
                    {
                        activeFenceChar = null;
                        activeFenceLen = 0;
                    }
                    continue;
                }

                if (activeFenceChar != null) continue;

                var h2Match = H2SectionHeaderRegex.Match(line);
                if (h2Match.Success)
                {
                    var key = h2Match.Groups[1].Value.Trim();
                    var title = h2Match.Groups[2].Success ? h2Match.Groups[2].Value.Trim() : "";
                    sectionStarts.Add((i, key, title, line.Substring(3).Trim()));
                }
            }

            for (var s = 0; s < sectionStarts.Count; s++)
            {
                var start = sectionStarts[s].LineIndex;
                var end = s + 1 < sectionStarts.Count ? sectionStarts[s + 1].LineIndex : lines.Length;
                while (end > start + 1 && string.IsNullOrWhiteSpace(lines[end - 1]))
                    end--;
                var slice = string.Join("\n", lines.Skip(start).Take(end - start));
                result.Add(new MarkdownSection(
                    sectionStarts[s].Key,
                    sectionStarts[s].Title,
                    sectionStarts[s].Heading,
                    slice,
                    end - start));
            }

            return result;
        }

        private static int CountLines(string content)
        {
            if (string.IsNullOrEmpty(content)) return 0;
            var count = 1;
            foreach (var ch in content)
                if (ch == '\n') count++;
            return count;
        }
    }
}
