using DynamicsCrm.DevKit.Shared.Models;
using Spectre.Console.Cli;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Cli.Models
{
    public sealed class ToolSolutionLayerCommandArgs : DevKitCommandArgs
    {
        [CommandOption("--solutions <SOLUTIONS>")]
        [Description("Comma-separated Dataverse solution unique names (e.g. 'Core,Client')")]
        public string Solutions { get; set; }

        [CommandOption("--out|-o <FILE>")]
        [Description("Optional output file path for the report (prints to console if omitted)")]
        public string Output { get; set; }
    }
}
