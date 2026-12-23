using DynamicsCrm.DevKit.Shared.Models;
using Spectre.Console.Cli;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Cli.Models
{
    public sealed class ToolDocCommandArgs : DevKitCommandArgs
    {
        [CommandOption("--solution <SOLUTION>")]
        [Description("Dataverse solution unique name")]
        public string Solution { get; set; }

        [CommandOption("--out|-o <FOLDER>")]
        [Description("Output folder for generated markdown files")]
        public string Output { get; set; }

        [CommandOption("--timezone <TIMEZONE>")]
        [Description("Timezone override (e.g. +7, -6, 'SE Asia Standard Time'). Defaults to WhoAmI user timezone")]
        public string TimeZone { get; set; }

        [CommandOption("--wiki-format <FORMAT>")]
        [Description("Mermaid fence format: 'github' (default, ```mermaid) or 'azdo' (:::mermaid for Azure DevOps Wiki)")]
        public string WikiFormat { get; set; } = "github";
    }
}
