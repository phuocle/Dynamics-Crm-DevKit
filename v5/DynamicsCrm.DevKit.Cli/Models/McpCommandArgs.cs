using Spectre.Console.Cli;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Shared.Models
{
    public class McpCommandArgs : DevKitCommandArgs
    {
        [CommandArgument(0, "[name]")]
        [Description("Optional MCP instance display name. With no configuration options, connections come only from project .env.")]
        public string Name { get; set; }

        [CommandOption("--transport")]
        [Description("Args-only MCP transport type: stdio (default). An explicit option requires complete connection arguments and cannot accompany --env.")]
        [DefaultValue("stdio")]
        public string Transport { get; set; } = "stdio";

        [CommandOption("--setup-guide")]
        [Description("Show MCP client and env group setup instructions")]
        [DefaultValue(false)]
        public bool SetupGuide { get; set; }

        [CommandOption("--tools")]
        [Description("List all available MCP tools")]
        [DefaultValue(false)]
        public bool ListTools { get; set; }

        [CommandOption("--prompts")]
        [Description("List all available built-in MCP prompt playbooks")]
        [DefaultValue(false)]
        public bool ListPrompts { get; set; }

        [CommandOption("--export-skills <DIR>")]
        [Description("Export built-in MCP prompts as Antigravity SKILL.md files into the target directory without connecting")]
        public string ExportSkillsDir { get; set; }

        [CommandOption("--dry-run")]
        [Description("Args-only mutation protection. Requires complete connection arguments; cannot accompany --env. In .env mode use the group's DRY_RUN key.")]
        [DefaultValue(false)]
        public bool DryRun { get; set; }

        [CommandOption("--bypass-elicitation")]
        [Description("Args-only flag bypassing MCP Elicitation prompts for ALL clients (supported or unsupported). Requires complete connection arguments; cannot accompany --env. In .env mode use the group's BYPASS_ELICITATION key.")]
        [DefaultValue(false)]
        public bool BypassElicitation { get; set; }

        [CommandOption("--bypass-unsupported-elicitation")]
        [Description("Args-only flag allowing Elicitation-gated actions only when the MCP client does not support Elicitation.Form (still prompts when the client supports Elicitation). Requires complete connection arguments; cannot accompany --env. In .env mode use the group's BYPASS_UNSUPPORTED_ELICITATION key.")]
        [DefaultValue(false)]
        public bool BypassUnsupportedElicitation { get; set; }

        [CommandOption("--as-user")]
        [Description("Args-only impersonation (GUID or email). Requires complete connection arguments and admin privileges; cannot be combined with --env.")]
        public string AsUser { get; set; }

        internal System.Collections.Generic.IDictionary<string, string> EnvironmentSnapshot { get; set; }
        internal string EnvironmentSnapshotPath { get; set; }
        internal string AuthenticationCacheName { get; set; }
        internal bool UsedEnvironmentFallback { get; set; }
        internal bool UsedEnvironmentGroupFallback { get; set; }
        internal string ResolvedConnectionSource { get; set; }
        internal bool IgnoreInvalidAsUser { get; set; }
    }
}
