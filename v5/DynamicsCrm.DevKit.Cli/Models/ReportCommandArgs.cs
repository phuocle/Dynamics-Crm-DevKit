using Spectre.Console.Cli;
using System.ComponentModel;

namespace DynamicsCrm.DevKit.Shared.Models
{
    /// <summary>
    /// Command settings for 'devkit report' — report operations selected by --type:
    /// dataset (manage FetchXML datasets in a .rdl), upload (moved from
    /// 'devkit uploadreport'), download (moved from 'devkit downloadreport').
    /// </summary>
    public class ReportCommandArgs : DevKitCommandArgs
    {
        [CommandOption("--type|-t")]
        [Description("dataset | upload | download")]
        public string Type { get; set; }

        [CommandOption("--file|-f")]
        [Description(".rdl file (dataset: manage datasets; upload: fast deploy)")]
        public string File { get; set; }

        [CommandOption("--action|-a")]
        [Description("dataset: list | validate | add | update | delete (default: list)")]
        public string Action { get; set; }

        [CommandOption("--name|-n")]
        [Description("dataset: dataset name")]
        public string Name { get; set; }

        [CommandOption("--new-name")]
        [Description("dataset: new dataset name (rename on update)")]
        public string NewName { get; set; }

        [CommandOption("--fetchxml")]
        [Description("dataset: FetchXML inline (use either --fetchxml or --fetchxml-file, not both)")]
        public string FetchXml { get; set; }

        [CommandOption("--fetchxml-file")]
        [Description("dataset: path of a file containing FetchXML")]
        public string FetchXmlFile { get; set; }

        [CommandOption("--prefilter|-p")]
        [Description("dataset: pre-filter toggles, e.g. \"account=on,ctry=off\"")]
        public string PreFilter { get; set; }

        [CommandOption("--force")]
        [Description("dataset: skip confirmations (removed fields on update, references on delete)")]
        public bool Force { get; set; }

        [CommandOption("--report|-r")]
        [Description("upload: existing report name, filename, or GUID (or new report display name with --create; defaults to file name without .rdl)")]
        public string Report { get; set; }

        [CommandOption("--reportid")]
        [Description("upload: existing report GUID to deploy --file directly or register in --solution without name lookup (exclusive with --report and --create); '-rid' is accepted as a shorthand")]
        public string ReportId { get; set; }

        [CommandOption("--language|-l")]
        [Description("upload: language name (e.g. 'English') or LCID (default: 1033)")]
        public string Language { get; set; }

        [CommandOption("--create")]
        [Description("upload: opt-in to create a new organization-owned unmanaged SSRS report from --file (requires --file; exclusive with --reportid)")]
        public bool Create { get; set; }

        [CommandOption("--solution|-s")]
        [Description("upload --create or --reportid: target unmanaged solution unique or display name to register the report in")]
        public string Solution { get; set; }

        [CommandOption("--visibility|--display-in")]
        [Description("upload: Display In locations, comma-separated (reports_area|1, form|2, list|3, or none to clear)")]
        public string Visibility { get; set; }

        [CommandOption("--entities|--related-entities")]
        [Description("upload: Related Record Types, comma-separated table logical names (or none to clear)")]
        public string Entities { get; set; }

        [CommandOption("--parent|--parent-report")]
        [Description("upload: Parent Report GUID, name, or filename for a subreport (or none to clear)")]
        public string ParentReport { get; set; }
    }
}
