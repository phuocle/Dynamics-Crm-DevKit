using Spectre.Console.Cli;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Cli.Models
{
    public sealed class ToolDocCodeCommandArgs : CommandSettings
    {
        [CommandOption("--folders|-f <FOLDERS>")]
        [Description("Semicolon-separated folder(s) containing compiled DLL assemblies to scan (e.g. 'Server\\bin\\Debug;Server2\\bin\\Debug')")]
        public string Folders { get; set; }

        [CommandOption("--out|-o <OUTPUT>")]
        [Description("Output folder for generated markdown files")]
        public string Output { get; set; }

        [CommandOption("--devops <DEVOPS>")]
        [Description("DevOps platform: AzureDevOps, GitHub, Jira, Custom")]
        public string DevOps { get; set; }

        [CommandOption("--org <ORG>")]
        [Description("DevOps organization name (e.g. 'phuocle' for Azure DevOps, 'owner' for GitHub)")]
        public string Org { get; set; }

        [CommandOption("--project <PROJECT>")]
        [Description("DevOps project name (e.g. 'CONTOSO PL' for Azure DevOps, 'repo' for GitHub)")]
        public string Project { get; set; }
    }
}
