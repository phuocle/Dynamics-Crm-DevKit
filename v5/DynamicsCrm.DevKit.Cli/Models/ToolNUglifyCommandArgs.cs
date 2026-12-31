using Spectre.Console.Cli;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Cli.Models
{
    public sealed class ToolNUglifyCommandArgs : CommandSettings
    {
        [CommandOption("--source|-s <SOURCE>")]
        [Description("Source file path (.html, .css, or .js)")]
        public string Source { get; set; }

        [CommandOption("--destination|-d <DESTINATION>")]
        [Description("Destination minified file path")]
        public string Destination { get; set; }
    }
}
