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

        [CommandOption("--code-folders <FOLDERS>")]
        [Description("Semicolon-separated folders of compiled server-side DLLs to run doc-code on before generating Dataverse docs")]
        public string CodeFolders { get; set; }

        [CommandOption("--devops <DEVOPS>")]
        [Description("DevOps platform for --code-folders WI links: AzureDevOps, GitHub, Jira, Custom")]
        public string DevOps { get; set; }

        [CommandOption("--org <ORG>")]
        [Description("DevOps organization name (required when --devops is specified)")]
        public string Org { get; set; }

        [CommandOption("--project <PROJECT>")]
        [Description("DevOps project name for --devops WI links")]
        public string Project { get; set; }

        [CommandOption("--clean")]
        [Description("Delete orphan DevKit-generated .md files in --out that no longer belong to the solution")]
        public bool Clean { get; set; }
    }
}
