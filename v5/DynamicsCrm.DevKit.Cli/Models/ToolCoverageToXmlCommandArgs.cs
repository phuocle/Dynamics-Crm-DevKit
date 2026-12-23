using Spectre.Console.Cli;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Cli.Models
{
    public sealed class ToolCoverageToXmlCommandArgs : CommandSettings
    {
        [CommandOption("--coverage|-c <COVERAGE>")]
        [Description("Visual Studio .coverage file path")]
        public string Coverage { get; set; }

        [CommandOption("--xml|-x <XML>")]
        [Description("Output XML file path")]
        public string Xml { get; set; }

        [CommandOption("--dlls <DLLS>")]
        [Description("Optional DLL file paths (separated by ';')")]
        public string Dlls { get; set; }
    }
}
