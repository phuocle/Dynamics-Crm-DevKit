using Spectre.Console.Cli;
using Microsoft.PowerPlatform.Dataverse.Client;
using System;
using System.IO;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Shared.Models
{
    /// <summary>
    /// Command settings for legacy Task classes.
    /// This class serves as a compatibility layer or DTO to pass arguments to existing Task logic (TaskServer, TaskGenerator, etc.).
    /// Ideally, Task classes should be refactored to use specific CommandArgs or an interface, and this class should be removed.
    /// Currently, it inherits from DevKitCommandArgs to avoid duplication.
    /// </summary>
    public class CommandLineArgs : DevKitCommandArgs
    {
        [CommandOption("--type")]
        [Description("Type task (generators, webresources, plugins, etc.)")]
        public string Type { get; set; } = string.Empty;

        [CommandOption("--version")]
        [Description("Version number")]
        [DefaultValue("4.44.44.44")]
        public string Version { get; set; } = "4.44.44.44";

        [CommandOption("--command")]
        [Description("Others command")]
        public string Command { get; set; } = string.Empty;

        [CommandOption("--only-assembly")] // Keeping this for backward compatibility if used anywhere else
        [Description("Fast deploy, only update the assembly")]
        public bool OnlyUpdateAssembly { get; set; }

        [CommandOption("--file|-f")]
        [Description("Single web resource file to deploy")]
        public string File { get; set; }

        public string Build { get; set; }

        [CommandOption("--webresource|-w")]
        [Description("Unique name of the web resource in Dataverse")]
        public string WebResource { get; set; }

        public string Report { get; set; }

        public string Language { get; set; }

        /// <summary>
        /// Runtime carrier (not a command option here) — 'devkit webresource
        /// --webresourceid' deploys --file straight to this web resource id
        /// without the Config.json mapping / name lookup.
        /// </summary>
        public Guid? WebResourceId { get; set; }

        /// <summary>
        /// Runtime carrier (not a command option here) — 'devkit report
        /// --type upload --reportid' deploys --file straight to this report
        /// id without the Config.json mapping / name / language lookup.
        /// </summary>
        public Guid? ReportId { get; set; }

        /// <summary>
        /// Runtime carrier — 'devkit report --type upload --create' creates a
        /// new unmanaged SSRS report from --file instead of updating an existing one.
        /// </summary>
        public bool CreateReport { get; set; }

        /// <summary>
        /// Runtime carrier — target unmanaged solution for 'devkit report --type upload --create'.
        /// </summary>
        public string Solution { get; set; }

        /// <summary>
        /// Runtime carrier — comma-separated report visibility values for 'devkit report --type upload'.
        /// </summary>
        public string Visibility { get; set; }

        /// <summary>
        /// Runtime carrier — comma-separated related entity logical names for 'devkit report --type upload'.
        /// </summary>
        public string Entities { get; set; }

        /// <summary>
        /// Runtime carrier — parent report GUID, name, filename, or 'none' to clear for 'devkit report --type upload'.
        /// </summary>
        public string ParentReport { get; set; }
    }
}