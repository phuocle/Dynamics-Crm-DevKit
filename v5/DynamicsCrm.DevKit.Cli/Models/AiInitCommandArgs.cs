#nullable enable
using Spectre.Console.Cli;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Cli.Models
{
    public sealed class AiInitCommandArgs : CommandSettings
    {
        [CommandOption("--dir <PATH>")]
        [Description("Target repository root directory (default: .)")]
        [DefaultValue(".")]
        public string Directory { get; set; } = ".";

        [CommandOption("--clients <LIST>")]
        [Description("Comma-separated client list or 'all': all, antigravity, codex, claude, zcode, copilot (default: all)")]
        [DefaultValue("all")]
        public string Clients { get; set; } = "all";

        [CommandOption("--solution <UNIQUE_NAME>")]
        [Description("Unmanaged Dataverse solution unique name (auto-detected from DynamicsCrm.DevKit.Cli.json if omitted)")]
        public string? Solution { get; set; }

        [CommandOption("--prefix <PUBLISHER_PREFIX>")]
        [Description("Publisher prefix (inferred from solution name before first '_' if omitted)")]
        public string? Prefix { get; set; }

        [CommandOption("--env <ALIAS>")]
        [Description("Optional startup --env <id|alias|default> appended to MCP server args in all generated configs")]
        public string? Env { get; set; }

        [CommandOption("--skills <MODE>")]
        [Description("Skill generation mode: auto (default), all, or minimal")]
        [DefaultValue("auto")]
        public string Skills { get; set; } = "auto";

        [CommandOption("--include-mcp-prompts [BOOL]")]
        [Description("Export built-in MCP prompt playbooks to .agents/plugins/devkit/skills (default: true unless --skills minimal)")]
        public FlagValue<string>? IncludeMcpPrompts { get; set; }

        [CommandOption("--include-pcf [BOOL]")]
        [Description("Include devkit-deploy-pcf skill (auto-enabled in auto mode when PCF controls are detected)")]
        public FlagValue<string>? IncludePcf { get; set; }

        [CommandOption("--include-sync [BOOL]")]
        [Description("Include devkit-sync orchestrator skill (default: true in auto/all)")]
        public FlagValue<string>? IncludeSync { get; set; }

        [CommandOption("--include-commit")]
        [Description("Include opt-in safe local-only devkit-commit skill (default: false)")]
        [DefaultValue(false)]
        public bool IncludeCommit { get; set; }

        [CommandOption("--update")]
        [Description("Update DevKit-managed blocks, devkit-* skills, and dynamicscrm-devkit MCP entries without touching user rules or other servers")]
        [DefaultValue(false)]
        public bool Update { get; set; }

        [CommandOption("--force")]
        [Description("Overwrite existing DevKit-generated files")]
        [DefaultValue(false)]
        public bool Force { get; set; }

        [CommandOption("--dry-run")]
        [Description("Preview planned [[CREATE]]/[[UPDATE]]/[[MERGE]]/[[SKIP]] actions without writing to disk")]
        [DefaultValue(false)]
        public bool DryRun { get; set; }

        [CommandOption("--plain")]
        [Description("Plain text output without ANSI markup")]
        [DefaultValue(false)]
        public bool Plain { get; set; }
    }
}
