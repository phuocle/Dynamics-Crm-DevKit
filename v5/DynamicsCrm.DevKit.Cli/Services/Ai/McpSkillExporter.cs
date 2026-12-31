#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.Services.Ai
{
    public enum AiFileActionKind
    {
        Create,
        Update,
        Merge,
        Skip
    }

    public sealed record ExportedSkillEntry(
        string SkillKebabName,
        string PromptName,
        string FullPath,
        AiFileActionKind Action);

    /// <summary>
    /// Shared exporter for built-in MCP prompt playbooks (<c>SKILL.md</c> files).
    /// Used by both <c>devkit mcp --export-skills &lt;dir&gt;</c> and <c>devkit ai init</c>.
    /// </summary>
    internal static class McpSkillExporter
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        internal static IReadOnlyList<ExportedSkillEntry> Export(
            string outputDir,
            bool overwriteExisting = true,
            bool dryRun = false)
        {
            if (string.IsNullOrWhiteSpace(outputDir))
                throw new ArgumentException("Output directory path is required.", nameof(outputDir));

            var rootDir = Path.GetFullPath(outputDir.Trim());
            if (!dryRun)
                Directory.CreateDirectory(rootDir);

            var prompts = DevKitPromptCatalog.GetCatalog();
            var results = new List<ExportedSkillEntry>(prompts.Count);

            foreach (var prompt in prompts)
            {
                var kebab = DevKitPromptCatalog.ToKebabCase(prompt.Name);
                var skillDir = Path.Combine(rootDir, kebab);
                var skillFile = Path.Combine(skillDir, "SKILL.md");
                var markdown = DevKitPromptCatalog.BuildSkillMarkdown(prompt);

                var exists = File.Exists(skillFile);
                AiFileActionKind action;
                if (!exists)
                {
                    action = AiFileActionKind.Create;
                }
                else if (!overwriteExisting)
                {
                    action = AiFileActionKind.Skip;
                }
                else
                {
                    var current = File.ReadAllText(skillFile);
                    action = string.Equals(NormalizeLineEndings(current), NormalizeLineEndings(markdown), StringComparison.Ordinal)
                        ? AiFileActionKind.Skip
                        : AiFileActionKind.Update;
                }

                if (!dryRun && action is AiFileActionKind.Create or AiFileActionKind.Update)
                {
                    Directory.CreateDirectory(skillDir);
                    File.WriteAllText(skillFile, markdown, Utf8NoBom);
                }

                results.Add(new ExportedSkillEntry(kebab, prompt.Name, skillFile, action));
            }

            return results;
        }

        private static string NormalizeLineEndings(string text) =>
            text.Replace("\r\n", "\n").Replace("\r", "\n");
    }
}
