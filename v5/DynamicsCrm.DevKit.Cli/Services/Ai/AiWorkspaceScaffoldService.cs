#nullable enable
using DynamicsCrm.DevKit.Shared;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.Services.Ai
{
    public enum AiSkillsMode
    {
        Auto,
        All,
        Minimal
    }

    public sealed class AiInitOptions
    {
        public string Directory { get; init; } = ".";
        public IReadOnlyList<AiClientKind> Clients { get; init; } =
            [AiClientKind.Antigravity, AiClientKind.Codex, AiClientKind.Claude, AiClientKind.ZCode, AiClientKind.Copilot];
        public string? SolutionUniqueName { get; init; }
        public string? PublisherPrefix { get; init; }
        public string? EnvAlias { get; init; }
        public AiSkillsMode SkillsMode { get; init; } = AiSkillsMode.Auto;
        public bool? IncludeMcpPrompts { get; init; }
        public bool? IncludePcf { get; init; }
        public bool? IncludeSync { get; init; }
        public bool IncludeCommit { get; init; }
        public bool Update { get; init; }
        public bool Force { get; init; }
        public bool DryRun { get; init; }
    }

    public sealed record AiPlannedAction(
        string RelativePath,
        AiFileActionKind Action,
        string Category,
        string? Note = null);

    public sealed class AiInitResult
    {
        public DetectedWorkspace Workspace { get; init; } = new();
        public IReadOnlyList<AiClientKind> Clients { get; init; } = Array.Empty<AiClientKind>();
        public IReadOnlyList<AiPlannedAction> Actions { get; init; } = Array.Empty<AiPlannedAction>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public bool DryRun { get; init; }

        public int CreatedCount => Actions.Count(a => a.Action == AiFileActionKind.Create);
        public int UpdatedCount => Actions.Count(a => a.Action == AiFileActionKind.Update);
        public int MergedCount => Actions.Count(a => a.Action == AiFileActionKind.Merge);
        public int SkippedCount => Actions.Count(a => a.Action == AiFileActionKind.Skip);
    }

    /// <summary>
    /// Orchestrates <c>devkit ai init</c>: workspace auto-detection, safe multi-client
    /// MCP config upserts, managed <c>AGENTS.md</c> + thin client pointers, core
    /// <c>devkit-*</c> skills, built-in MCP prompt skills export, and <c>.env.example</c>.
    /// </summary>
    internal static class AiWorkspaceScaffoldService
    {
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        internal static bool TryParseClients(string? raw, out List<AiClientKind> clients, out string? error)
        {
            clients = [];
            error = null;

            if (string.IsNullOrWhiteSpace(raw))
            {
                clients.AddRange([AiClientKind.Antigravity, AiClientKind.Codex, AiClientKind.Claude, AiClientKind.ZCode, AiClientKind.Copilot]);
                return true;
            }

            var tokens = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (tokens.Length == 0)
            {
                error = "--clients must specify 'all' or a comma-separated list of: antigravity, codex, claude, zcode, copilot.";
                return false;
            }

            var set = new HashSet<AiClientKind>();
            foreach (var token in tokens)
            {
                switch (token.ToLowerInvariant())
                {
                    case "all":
                        foreach (var c in new[] { AiClientKind.Antigravity, AiClientKind.Codex, AiClientKind.Claude, AiClientKind.ZCode, AiClientKind.Copilot })
                            set.Add(c);
                        break;
                    case "antigravity":
                        set.Add(AiClientKind.Antigravity);
                        break;
                    case "codex":
                        set.Add(AiClientKind.Codex);
                        break;
                    case "claude":
                    case "claude-code":
                        set.Add(AiClientKind.Claude);
                        break;
                    case "zcode":
                        set.Add(AiClientKind.ZCode);
                        break;
                    case "copilot":
                    case "vscode":
                    case "github-copilot":
                        set.Add(AiClientKind.Copilot);
                        break;
                    default:
                        error = $"Unknown client '{token}' in --clients. Valid values: all, antigravity, codex, claude, zcode, copilot.";
                        return false;
                }
            }

            // Preserve canonical deterministic order
            foreach (var c in new[] { AiClientKind.Antigravity, AiClientKind.Codex, AiClientKind.Claude, AiClientKind.ZCode, AiClientKind.Copilot })
            {
                if (set.Contains(c))
                    clients.Add(c);
            }

            return true;
        }

        internal static bool TryParseSkillsMode(string? raw, out AiSkillsMode mode, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                mode = AiSkillsMode.Auto;
                return true;
            }

            switch (raw.Trim().ToLowerInvariant())
            {
                case "auto":
                    mode = AiSkillsMode.Auto;
                    return true;
                case "all":
                    mode = AiSkillsMode.All;
                    return true;
                case "minimal":
                    mode = AiSkillsMode.Minimal;
                    return true;
                default:
                    mode = AiSkillsMode.Auto;
                    error = $"Invalid --skills value '{raw}'. Valid values: auto, all, minimal.";
                    return false;
            }
        }

        internal static AiInitResult Execute(AiInitOptions options)
        {
            var root = Path.GetFullPath(string.IsNullOrWhiteSpace(options.Directory) ? "." : options.Directory);
            var workspace = WorkspaceDetector.Detect(root, options.SolutionUniqueName, options.PublisherPrefix);
            var clients = options.Clients.ToHashSet();
            var overwriteManaged = options.Update || options.Force;
            var actions = new List<AiPlannedAction>();
            var warnings = new List<string>();

            if (!workspace.EnvIgnoredInGitIgnore)
            {
                warnings.Add(workspace.HasGitIgnore
                    ? ".env is not listed in .gitignore — add '.env' to .gitignore so Dataverse credentials are never committed."
                    : "No .gitignore found — create one containing '.env' so Dataverse credentials are never committed.");
            }

            // 1. Multi-client MCP configs
            if (clients.Contains(AiClientKind.Antigravity))
            {
                ApplyJsonMcpConfig(
                    root,
                    ".agents/plugins/devkit/mcp_config.json",
                    rootKey: "mcpServers",
                    nestedKey: null,
                    McpClientConfigBuilder.BuildAntigravityServerEntry(options.EnvAlias),
                    overwriteManaged,
                    options.DryRun,
                    "Antigravity MCP",
                    actions);

                ApplyAntigravityPluginJson(
                    root,
                    ".agents/plugins/devkit/plugin.json",
                    Const.Version,
                    overwriteManaged,
                    options.DryRun,
                    actions);
            }

            if (clients.Contains(AiClientKind.Codex))
            {
                ApplyCodexTomlConfig(
                    root,
                    ".codex/config.toml",
                    McpClientConfigBuilder.BuildCodexTomlSection(options.EnvAlias),
                    overwriteManaged,
                    options.DryRun,
                    actions);
            }

            if (clients.Contains(AiClientKind.Claude))
            {
                ApplyJsonMcpConfig(
                    root,
                    ".mcp.json",
                    rootKey: "mcpServers",
                    nestedKey: null,
                    McpClientConfigBuilder.BuildClaudeServerEntry(options.EnvAlias),
                    overwriteManaged,
                    options.DryRun,
                    "Claude Code MCP",
                    actions);
            }

            if (clients.Contains(AiClientKind.ZCode))
            {
                ApplyJsonMcpConfig(
                    root,
                    ".zcode/config.json",
                    rootKey: "mcp",
                    nestedKey: "servers",
                    McpClientConfigBuilder.BuildZCodeServerEntry(options.EnvAlias),
                    overwriteManaged,
                    options.DryRun,
                    "ZCode MCP",
                    actions);
            }

            if (clients.Contains(AiClientKind.Copilot))
            {
                ApplyJsonMcpConfig(
                    root,
                    ".vscode/mcp.json",
                    rootKey: "servers",
                    nestedKey: null,
                    McpClientConfigBuilder.BuildCopilotServerEntry(options.EnvAlias),
                    overwriteManaged,
                    options.DryRun,
                    "GitHub Copilot MCP",
                    actions);
            }

            // 2. Managed AGENTS.md + thin client pointers
            ApplyManagedMarkdown(
                root,
                "AGENTS.md",
                AiContentTemplates.BuildAgentsManagedBody(workspace),
                AiContentTemplates.AgentsDefaultTrailingSection,
                Const.Version,
                options.Update,
                options.Force,
                options.DryRun,
                "Instructions",
                actions);

            if (clients.Contains(AiClientKind.Claude))
            {
                ApplyManagedMarkdown(
                    root,
                    "CLAUDE.md",
                    AiContentTemplates.BuildClaudePointerBody(),
                    defaultTrailingContent: null,
                    Const.Version,
                    options.Update,
                    options.Force,
                    options.DryRun,
                    "Claude Pointer",
                    actions);
            }

            if (clients.Contains(AiClientKind.Copilot))
            {
                ApplyManagedMarkdown(
                    root,
                    ".github/copilot-instructions.md",
                    AiContentTemplates.BuildCopilotPointerBody(),
                    defaultTrailingContent: null,
                    Const.Version,
                    options.Update,
                    options.Force,
                    options.DryRun,
                    "Copilot Pointer",
                    actions);
            }

            // 3. .env.example (never touch .env!)
            ApplyEnvExample(root, options.Force, options.DryRun, actions);

            // 4. Core DevKit CLI skills (.agents/skills/devkit-*/SKILL.md + mirror to .claude/skills/ when claude enabled)
            var coreSkills = BuildSelectedCoreSkills(workspace, options);
            if (coreSkills.Count > 0)
            {
                foreach (var skill in coreSkills)
                {
                    WriteSkillFile(
                        root,
                        $".agents/skills/{skill.SkillName}/SKILL.md",
                        skill.Markdown,
                        overwriteManaged,
                        options.DryRun,
                        "DevKit Skill",
                        actions);

                    if (clients.Contains(AiClientKind.Claude))
                    {
                        WriteSkillFile(
                            root,
                            $".claude/skills/{skill.SkillName}/SKILL.md",
                            skill.Markdown,
                            overwriteManaged,
                            options.DryRun,
                            "Claude Skill Mirror",
                            actions);
                    }
                }
            }

            // 5. Export built-in MCP prompt playbooks into .agents/plugins/devkit/skills
            var includeMcpPrompts = options.IncludeMcpPrompts ??
                (options.SkillsMode != AiSkillsMode.Minimal && clients.Contains(AiClientKind.Antigravity));
            if (includeMcpPrompts)
            {
                var pluginSkillsDir = Path.Combine(root, ".agents", "plugins", "devkit", "skills");
                var exported = McpSkillExporter.Export(pluginSkillsDir, overwriteExisting: overwriteManaged, dryRun: options.DryRun);
                foreach (var entry in exported)
                {
                    var relPath = Path.GetRelativePath(root, entry.FullPath).Replace('\\', '/');
                    actions.Add(new AiPlannedAction(relPath, entry.Action, "MCP Prompt Skill", $"prompt: {entry.PromptName}"));
                }
            }

            return new AiInitResult
            {
                Workspace = workspace,
                Clients = options.Clients.ToArray(),
                Actions = actions,
                Warnings = warnings,
                DryRun = options.DryRun
            };
        }

        private static List<GeneratedSkillFile> BuildSelectedCoreSkills(DetectedWorkspace ws, AiInitOptions options)
        {
            if (options.SkillsMode == AiSkillsMode.Minimal)
                return [];

            var skills = new List<GeneratedSkillFile>();
            var isAll = options.SkillsMode == AiSkillsMode.All;

            if (isAll || ws.ServerProjects.Count > 0 || ws.ServerProfiles.Count > 0)
                skills.Add(AiContentTemplates.BuildDeployServerSkill(ws));

            if (isAll || ws.WebResourceProject != null || ws.WebResourceProfiles.Count > 0)
                skills.Add(AiContentTemplates.BuildDeployWebResourceSkill(ws));

            if (isAll || ws.ServerProjects.Count > 0 || !string.IsNullOrWhiteSpace(ws.SolutionUniqueName))
                skills.Add(AiContentTemplates.BuildDocumentsSkill(ws));

            if (isAll || ws.SolutionPackagerProject != null || ws.SolutionPackagerProfiles.Count > 0)
                skills.Add(AiContentTemplates.BuildSolutionPackagerSkill(ws));

            if (isAll || ws.CSharpTestProjects.Count > 0 || ws.JsTestProjects.Count > 0 || ws.PcfProjects.Count > 0)
                skills.Add(AiContentTemplates.BuildUnitTestSkill(ws));

            var includePcf = options.IncludePcf ?? (isAll || ws.PcfProjects.Count > 0);
            if (includePcf)
                skills.Add(AiContentTemplates.BuildDeployPcfSkill(ws));

            var includeSync = options.IncludeSync ?? true;
            if (includeSync)
            {
                var names = skills.Select(s => s.SkillName).ToArray();
                skills.Add(AiContentTemplates.BuildSyncSkill(ws, names));
            }

            if (options.IncludeCommit)
                skills.Add(AiContentTemplates.BuildCommitSkill());

            return skills;
        }

        private static void ApplyJsonMcpConfig(
            string root,
            string relativePath,
            string rootKey,
            string? nestedKey,
            System.Text.Json.Nodes.JsonObject serverEntry,
            bool overwriteExisting,
            bool dryRun,
            string category,
            List<AiPlannedAction> actions)
        {
            var fullPath = ToFullPath(root, relativePath);
            var existing = File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;

            var merged = McpClientConfigBuilder.MergeJsonMcpConfig(
                existing,
                rootKey,
                nestedKey,
                McpClientConfigBuilder.ServerKey,
                serverEntry,
                overwriteExisting,
                out var outcome);

            var action = MapOutcome(outcome);
            WriteIfChanged(fullPath, merged, action, dryRun);
            actions.Add(new AiPlannedAction(relativePath, action, category));
        }

        private static void ApplyAntigravityPluginJson(
            string root,
            string relativePath,
            string version,
            bool overwriteExisting,
            bool dryRun,
            List<AiPlannedAction> actions)
        {
            var fullPath = ToFullPath(root, relativePath);
            var existing = File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;

            var merged = McpClientConfigBuilder.MergeAntigravityPluginJson(
                existing,
                version,
                overwriteExisting,
                out var outcome);

            var action = MapOutcome(outcome);
            WriteIfChanged(fullPath, merged, action, dryRun);
            actions.Add(new AiPlannedAction(relativePath, action, "Antigravity Plugin"));
        }

        private static void ApplyCodexTomlConfig(
            string root,
            string relativePath,
            string sectionText,
            bool overwriteExisting,
            bool dryRun,
            List<AiPlannedAction> actions)
        {
            var fullPath = ToFullPath(root, relativePath);
            var existing = File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;

            var merged = McpClientConfigBuilder.MergeCodexTomlConfig(
                existing,
                McpClientConfigBuilder.ServerKey,
                sectionText,
                overwriteExisting,
                out var outcome);

            var action = MapOutcome(outcome);
            WriteIfChanged(fullPath, merged, action, dryRun);
            actions.Add(new AiPlannedAction(relativePath, action, "Codex MCP"));
        }

        private static void ApplyManagedMarkdown(
            string root,
            string relativePath,
            string managedInner,
            string? defaultTrailingContent,
            string version,
            bool update,
            bool force,
            bool dryRun,
            string category,
            List<AiPlannedAction> actions)
        {
            var fullPath = ToFullPath(root, relativePath);
            var existing = File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;

            var merged = ManagedBlockMerger.Merge(
                existing,
                managedInner,
                defaultTrailingContent,
                version,
                update,
                force,
                out var outcome);

            var action = MapOutcome(outcome);
            WriteIfChanged(fullPath, merged, action, dryRun);
            actions.Add(new AiPlannedAction(relativePath, action, category));
        }

        private static void ApplyEnvExample(
            string root,
            bool force,
            bool dryRun,
            List<AiPlannedAction> actions)
        {
            const string relPath = ".env.example";
            var fullPath = ToFullPath(root, relPath);
            var content = McpClientConfigBuilder.BuildEnvExampleSample() + Environment.NewLine;

            if (!File.Exists(fullPath))
            {
                WriteIfChanged(fullPath, content, AiFileActionKind.Create, dryRun);
                actions.Add(new AiPlannedAction(relPath, AiFileActionKind.Create, "Env Template", "copy to .env (keep .env out of Git)"));
            }
            else if (force)
            {
                var current = File.ReadAllText(fullPath);
                var action = NormalizeLf(current) == NormalizeLf(content) ? AiFileActionKind.Skip : AiFileActionKind.Update;
                WriteIfChanged(fullPath, content, action, dryRun);
                actions.Add(new AiPlannedAction(relPath, action, "Env Template"));
            }
            else
            {
                actions.Add(new AiPlannedAction(relPath, AiFileActionKind.Skip, "Env Template", "already exists"));
            }
        }

        private static void WriteSkillFile(
            string root,
            string relativePath,
            string markdown,
            bool overwriteExisting,
            bool dryRun,
            string category,
            List<AiPlannedAction> actions)
        {
            var fullPath = ToFullPath(root, relativePath);
            AiFileActionKind action;
            if (!File.Exists(fullPath))
            {
                action = AiFileActionKind.Create;
            }
            else if (!overwriteExisting)
            {
                action = AiFileActionKind.Skip;
            }
            else
            {
                var current = File.ReadAllText(fullPath);
                action = NormalizeLf(current) == NormalizeLf(markdown)
                    ? AiFileActionKind.Skip
                    : AiFileActionKind.Update;
            }

            WriteIfChanged(fullPath, markdown, action, dryRun);
            actions.Add(new AiPlannedAction(relativePath, action, category));
        }

        private static void WriteIfChanged(string fullPath, string content, AiFileActionKind action, bool dryRun)
        {
            if (dryRun || action == AiFileActionKind.Skip)
                return;

            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(fullPath, content, Utf8NoBom);
        }

        private static AiFileActionKind MapOutcome(ConfigMergeOutcome outcome) => outcome switch
        {
            ConfigMergeOutcome.Created => AiFileActionKind.Create,
            ConfigMergeOutcome.Merged => AiFileActionKind.Merge,
            ConfigMergeOutcome.Updated => AiFileActionKind.Update,
            ConfigMergeOutcome.Skipped => AiFileActionKind.Skip,
            _ => AiFileActionKind.Skip
        };

        private static string ToFullPath(string root, string relativePath) =>
            Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));

        private static string NormalizeLf(string text) =>
            text.Replace("\r\n", "\n").Replace("\r", "\n");
    }
}
