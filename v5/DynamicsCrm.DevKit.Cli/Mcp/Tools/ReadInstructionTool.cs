using DynamicsCrm.DevKit.Cli.Mcp.Resources;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    [McpServerToolType]
    public class ReadInstructionTool : McpToolBase
    {
        // Single source of truth for the resource catalog: each entry delegates to the
        // same method the matching [McpServerResource] serves, so the tool output and the
        // resource content can never drift apart. Referencing tools are discovered by
        // scanning tool descriptions at first use (never hand-maintained).
        internal static readonly List<CatalogEntry> CatalogEntries = new()
        {
            new("docs://data_operations_guide", "data_operations_guide", "Guide for Dataverse data operations (manage_data, query_data)", "instruction", () => Task.FromResult(InstructionResources.DataOperationsGuide())),
            new("docs://instructions_for_sql", "instructions_for_sql", "Instructions for Dataverse SQL queries", "instruction", () => Task.FromResult(InstructionResources.SqlInstructions())),
            new("docs://instructions_for_manage_ribbon", "instructions_for_manage_ribbon", "Instructions for classic ribbon operations (manage_commanding resource='ribbon')", "instruction", () => Task.FromResult(InstructionResources.ManageRibbonInstructions())),
            new("docs://instructions_for_manage_command", "instructions_for_manage_command", "Instructions for modern command bar appactions (manage_commanding resource='command')", "instruction", () => Task.FromResult(InstructionResources.ManageCommandInstructions())),
            new("docs://instructions_for_manage_report", "instructions_for_manage_report", "Instructions for SSRS reports and local RDL datasets (manage_assets resource='report')", "instruction", () => Task.FromResult(InstructionResources.ManageReportInstructions())),
            new("docs://instructions_for_manage_webresource", "instructions_for_manage_webresource", "Instructions for Dataverse web resources (manage_assets resource='webresource')", "instruction", () => Task.FromResult(InstructionResources.ManageWebResourceInstructions())),
            new("docs://instructions_for_manage_admin", "instructions_for_manage_admin", "Instructions for roles, environment variables, and publishing (manage_admin)", "instruction", () => Task.FromResult(InstructionResources.ManageAdminInstructions())),
            new("docs://instructions_for_manage_app", "instructions_for_manage_app", "Instructions for model-driven apps (manage_ui resource='app')", "instruction", () => Task.FromResult(InstructionResources.ManageAppInstructions())),
            new("docs://instructions_for_formxml", "instructions_for_formxml", "Instructions for manipulating Dataverse FormXML (manage_ui resource='form')", "instruction", () => Task.FromResult(InstructionResources.FormXmlInstructions()),
                KeySections: ["roles", "order", "state", "delete", "create", "tab", "fields", "subgrid", "webresource", "pcf", "navigation", "event", "specialized"]),
            new("docs://instructions_for_views", "instructions_for_views", "Instructions for manipulating Dataverse view LayoutXML (manage_ui resource='view')", "instruction", () => Task.FromResult(InstructionResources.ViewInstructions())),
            new("docs://schema_tools_guide", "schema_tools_guide", "Guide for Dataverse schema tools (manage_schema)", "instruction", () => Task.FromResult(InstructionResources.SchemaToolsGuide()),
                KeySections: ["dependencies", "component_layers", "table", "key", "column", "chart", "relationship", "choice"]),
            new("docs://server_logic_guide", "server_logic_guide", "Guide for server-side logic tools (inspect_automation, manage_logic)", "instruction", () => Task.FromResult(InstructionResources.ServerLogicGuide())),
            new("schema://formxml", "formxml_schema", "Dataverse FormXML Schema", "schema", () => new SchemaResources().FormXmlSchema()),
            new("schema://layoutxml", "layoutxml_schema", "Dataverse LayoutXML Schema", "schema", () => new SchemaResources().LayoutXmlSchema()),
            new("schema://fetchxml", "fetchxml_schema", "Dataverse FetchXML Schema", "schema", () => new SchemaResources().FetchXmlSchema()),
            new("schema://sitemapxml", "sitemapxml_schema", "Dataverse SiteMap XML Schema and Instructions", "schema", () => new SchemaResources().SiteMapXmlSchema()),
        };

        internal const int AutoTocThresholdBytes = 20_000;

        private static Dictionary<string, List<string>> _references;

        [McpServerTool(Name = "read_instruction", Title = "Read instruction and schema resource content",
            Idempotent = true, Destructive = false, ReadOnly = true,
            UseStructuredContent = true, OutputSchemaType = typeof(ReadInstructionResult)),
        Description(
            "Fetch the markdown/XML content behind the docs:// and schema:// resources referenced by tool descriptions. Use this when your client cannot read MCP resources (resources/read unsupported) — it returns the same content as tool output.\n\n" +
            "name empty → returns the catalog of all instructions and schemas with the tools that reference them; name set → returns the resource content. Accepts a bare resource name ('instructions_for_manage_ribbon') or a full URI ('docs://instructions_for_manage_ribbon', 'schema://fetchxml'); case-insensitive.\n\n" +
            "SECTION FILTERING (token-saving progressive disclosure):\n" +
            "- Guides < 20 KB return full content in one call when section is omitted.\n" +
            "- Large guides (>= 20 KB, e.g. instructions_for_formxml, schema_tools_guide) return a compact Table of Contents (TOC) when section is omitted — pass section='<keyword1,keyword2>' (e.g. section='subgrid,specialized' or section='key') directly in 1 call to fetch only the matching sections, section='toc' for headings only, or section='all' for the full guide.\n\n" +
            "WHEN TO USE:\n" +
            "- A tool description says 'Read docs://X' (pass the listed section keyword directly when given)\n" +
            "- Check which instructions/schemas exist before a complex operation\n" +
            "- Re-read a guide on demand (FetchXML syntax, FormXML rules, schema tool contracts, server-logic modes)\n\n" +
            "RELATED TOOLS:\n" +
            "- inspect_metadata → entity/attribute metadata (live data, not instructions)\n" +
            "- every tool whose description references docs:// — see the catalog returned when name is empty")]
        public async Task<CallToolResult> read_instruction(
            [Description("Resource name or URI: 'instructions_for_manage_ribbon', 'docs://instructions_for_views', 'schema://fetchxml'. Omit or pass empty to return the catalog of all instructions and schemas.")] string name = null,
            [Description("Optional section filter for markdown guides: comma-separated keyword(s) (e.g. 'subgrid,specialized' or 'key'), 'toc' (headings only), or 'all' (force full guide). Omit on large guides (>=20 KB) to get the TOC.")] string section = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(name))
                    return BuildCatalogResult();

                var entry = ResolveEntry(name);
                if (entry == null)
                {
                    var instructionCount = CatalogEntries.Count(e => e.Kind == "instruction");
                    var schemaCount = CatalogEntries.Count(e => e.Kind == "schema");
                    return Error(
                        $"Unknown instruction or schema '{name.Trim()}'.",
                        $"Call read_instruction with no name to list the {CatalogEntries.Count} available resources ({instructionCount} docs:// instructions, {schemaCount} schema:// schemas). " +
                        $"Valid names: {string.Join(", ", CatalogEntries.Select(e => $"{e.Name} ({e.Uri})"))}.");
                }

                var content = await entry.Load();
                var referencedBy = GetReferences()[entry.Uri] ?? new List<string>();
                var totalLines = CountLines(content);
                var totalBytes = Encoding.UTF8.GetByteCount(content);
                var normalizedSection = section?.Trim();

                if (entry.Kind == "instruction")
                {
                    var parsedSections = ParseMarkdownSections(content);
                    if (parsedSections.Count > 0)
                    {
                        var isTocRequest = string.Equals(normalizedSection, "toc", StringComparison.OrdinalIgnoreCase);
                        var isAllRequest = string.Equals(normalizedSection, "all", StringComparison.OrdinalIgnoreCase);
                        var isAutoToc = string.IsNullOrEmpty(normalizedSection) && totalBytes >= AutoTocThresholdBytes;

                        if (isTocRequest || isAutoToc)
                        {
                            var tocEntries = parsedSections
                                .Select(s => new ReadInstructionSectionEntry { Heading = s.Heading, Lines = s.Lines, Bytes = s.Bytes })
                                .ToList();
                            var tocMarkdown = BuildTocMarkdown(entry, parsedSections, totalLines, totalBytes);
                            var tocResult = new ReadInstructionResult
                            {
                                Kind = entry.Kind,
                                Name = entry.Name,
                                Title = entry.Title,
                                Uri = entry.Uri,
                                ReferencedBy = referencedBy.Count > 0 ? referencedBy : null,
                                Mode = "toc",
                                Lines = CountLines(tocMarkdown),
                                TotalLines = totalLines,
                                Sections = tocEntries,
                                Content = tocMarkdown
                            };
                            var tocText = $"{entry.Name} ({entry.Uri}) — TOC ({parsedSections.Count} sections, {totalLines} total lines, {totalBytes:N0} bytes). " +
                                          $"Call read_instruction(name='{entry.Name}', section='<keyword1,keyword2>') to read specific sections, or section='all' for the full guide.";
                            return Success(tocText, tocResult);
                        }

                        if (!string.IsNullOrEmpty(normalizedSection) && !isAllRequest)
                        {
                            var keywords = normalizedSection
                                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                .Where(k => k.Length > 0)
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .ToArray();

                            var matched = MatchSections(parsedSections, keywords);
                            if (matched.Count == 0)
                            {
                                var tocEntries = parsedSections
                                    .Select(s => new ReadInstructionSectionEntry { Heading = s.Heading, Lines = s.Lines, Bytes = s.Bytes })
                                    .ToList();
                                var notFoundResult = new ReadInstructionResult
                                {
                                    Kind = entry.Kind,
                                    Name = entry.Name,
                                    Title = entry.Title,
                                    Uri = entry.Uri,
                                    ReferencedBy = referencedBy.Count > 0 ? referencedBy : null,
                                    Mode = "section_not_found",
                                    TotalLines = totalLines,
                                    Sections = tocEntries
                                };
                                return Error(
                                    $"No section in '{entry.Name}' matched '{normalizedSection}'.",
                                    $"Available sections: {string.Join(" | ", parsedSections.Select(s => s.Heading))}. Pass section='<keyword>' or section='all'.",
                                    notFoundResult);
                            }

                            var combined = string.Join("\n\n", matched.Select(s => s.Body.TrimEnd()));
                            var sectionResult = new ReadInstructionResult
                            {
                                Kind = entry.Kind,
                                Name = entry.Name,
                                Title = entry.Title,
                                Uri = entry.Uri,
                                ReferencedBy = referencedBy.Count > 0 ? referencedBy : null,
                                Mode = "section",
                                Lines = CountLines(combined),
                                TotalLines = totalLines,
                                MatchedSections = matched.Select(s => s.Heading).ToList(),
                                Content = combined
                            };
                            var sectionText = $"{entry.Name} ({entry.Uri}) — {matched.Count}/{parsedSections.Count} section(s) matched '{normalizedSection}' ({sectionResult.Lines}/{totalLines} lines).";
                            return Success(sectionText, sectionResult);
                        }
                    }
                }

                var structured = new ReadInstructionResult
                {
                    Kind = entry.Kind,
                    Name = entry.Name,
                    Title = entry.Title,
                    Uri = entry.Uri,
                    ReferencedBy = referencedBy.Count > 0 ? referencedBy : null,
                    Mode = "full",
                    Lines = totalLines,
                    Content = content
                };

                var text = $"{entry.Name} ({entry.Uri}) — {structured.Lines} line(s)" +
                           (referencedBy.Count > 0 ? $", referenced by: {string.Join(", ", referencedBy)}" : "") + ".";
                return Success(text, structured);
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult BuildCatalogResult()
        {
            var references = GetReferences();
            var instructions = CatalogEntries
                .Where(e => e.Kind == "instruction")
                .Select(e => ToEntry(e, references))
                .ToList();
            var schemas = CatalogEntries
                .Where(e => e.Kind == "schema")
                .Select(e => ToEntry(e, references))
                .ToList();

            var structured = new ReadInstructionResult
            {
                Kind = "catalog",
                Instructions = instructions,
                Schemas = schemas
            };

            var text = $"{instructions.Count} instruction(s) (docs://) and {schemas.Count} schema(s) (schema://) available. " +
                       "Pass a resource name or URI (e.g. 'docs://instructions_for_views') to read its full content.";
            return Success(text, structured);
        }

        private static ReadInstructionEntry ToEntry(CatalogEntry entry, Dictionary<string, List<string>> references) =>
            new()
            {
                Name = entry.Name,
                Title = entry.Title,
                Uri = entry.Uri,
                ReferencedBy = references.TryGetValue(entry.Uri, out var list) && list.Count > 0 ? list : null,
                IsLarge = entry.KeySections is { Length: > 0 } ? true : null,
                KeySections = entry.KeySections is { Length: > 0 } ? entry.KeySections.ToList() : null
            };

        private static CatalogEntry ResolveEntry(string name)
        {
            var normalized = name.Trim().TrimEnd('/');
            if (normalized.StartsWith("docs://", StringComparison.OrdinalIgnoreCase))
                normalized = normalized.Substring("docs://".Length);
            else if (normalized.StartsWith("schema://", StringComparison.OrdinalIgnoreCase))
                normalized = normalized.Substring("schema://".Length);
            normalized = normalized.Trim();

            return CatalogEntries.FirstOrDefault(e =>
                string.Equals(e.Name, normalized, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.Uri, normalized, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.Uri.Substring(e.Uri.IndexOf("://", StringComparison.Ordinal) + 3), normalized, StringComparison.OrdinalIgnoreCase));
        }

        private static Dictionary<string, List<string>> GetReferences()
        {
            if (_references != null) return _references;

            var uris = CatalogEntries.Select(e => e.Uri).ToArray();
            var references = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var type in typeof(ReadInstructionTool).Assembly.GetTypes())
            {
                if (type.GetCustomAttribute<McpServerToolTypeAttribute>() == null) continue;
                if (type == typeof(ReadInstructionTool)) continue;

                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                {
                    var toolAttr = method.GetCustomAttribute<McpServerToolAttribute>();
                    if (toolAttr == null) continue;

                    var description = method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";
                    var toolName = toolAttr.Name ?? method.Name;
                    foreach (var uri in uris)
                    {
                        if (!description.Contains(uri, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!references.TryGetValue(uri, out var list))
                            references[uri] = list = new List<string>();
                        list.Add(toolName);
                    }
                }
            }

            _references = references;
            return _references;
        }

        private static int CountLines(string content)
        {
            if (string.IsNullOrEmpty(content)) return 0;
            var lines = 0;
            var index = 0;
            while ((index = content.IndexOf('\n', index)) >= 0)
            {
                lines++;
                index++;
            }
            if (content.Length > 0 && !content.EndsWith("\n", StringComparison.Ordinal)) lines++;
            return lines;
        }

        private static List<MarkdownSection> ParseMarkdownSections(string content)
        {
            var result = new List<MarkdownSection>();
            if (string.IsNullOrEmpty(content)) return result;

            var lines = content.Replace("\r\n", "\n").Split('\n');
            var inFence = false;
            string currentHeading = null;
            var currentLines = new List<string>();

            void Flush()
            {
                if (currentHeading == null) return;
                var body = string.Join("\n", currentLines);
                result.Add(new MarkdownSection(
                    currentHeading,
                    body,
                    currentLines.Count,
                    Encoding.UTF8.GetByteCount(body)));
            }

            foreach (var line in lines)
            {
                var trimmedStart = line.TrimStart();
                if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
                    inFence = !inFence;

                if (!inFence && line.StartsWith("## ", StringComparison.Ordinal))
                {
                    Flush();
                    currentHeading = line.Substring(3).Trim();
                    currentLines = new List<string> { line };
                }
                else if (currentHeading != null)
                {
                    currentLines.Add(line);
                }
            }
            Flush();
            return result;
        }

        private static List<MarkdownSection> MatchSections(List<MarkdownSection> sections, string[] keywords)
        {
            var matchedIndices = new HashSet<int>();
            foreach (var keyword in keywords)
            {
                var headingHits = new List<int>();
                for (var i = 0; i < sections.Count; i++)
                {
                    if (sections[i].Heading.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                        headingHits.Add(i);
                }

                if (headingHits.Count > 0)
                {
                    foreach (var idx in headingHits)
                        matchedIndices.Add(idx);
                    continue;
                }

                // Fallback: match section body so sub-topics (e.g. 'lookup', 'timer', 'copy') resolve in 1 call
                for (var i = 0; i < sections.Count; i++)
                {
                    if (sections[i].Body.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                        matchedIndices.Add(i);
                }
            }

            return matchedIndices.OrderBy(i => i).Select(i => sections[i]).ToList();
        }

        private static string BuildTocMarkdown(CatalogEntry entry, List<MarkdownSection> sections, int totalLines, int totalBytes)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# {entry.Title} — Table of Contents");
            sb.AppendLine($"Resource: `{entry.Name}` (`{entry.Uri}`) — {totalLines} lines ({totalBytes:N0} bytes), {sections.Count} sections.");
            sb.AppendLine($"Call `read_instruction(name='{entry.Name}', section='<keyword1,keyword2>')` to read only the sections you need, or `section='all'` for the full guide.");
            sb.AppendLine();
            for (var i = 0; i < sections.Count; i++)
            {
                var s = sections[i];
                sb.AppendLine($"{i + 1}. **{s.Heading}** ({s.Lines} lines)");
            }
            return sb.ToString().TrimEnd();
        }

        private sealed record MarkdownSection(string Heading, string Body, int Lines, int Bytes);

        internal sealed record CatalogEntry(
            string Uri,
            string Name,
            string Title,
            string Kind,
            Func<Task<string>> Load,
            string[] KeySections = null);
    }
}
