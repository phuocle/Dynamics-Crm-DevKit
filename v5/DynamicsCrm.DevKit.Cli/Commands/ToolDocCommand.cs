using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Microsoft.Xrm.Sdk;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Commands
{
    /// <summary>
    /// 'devkit tool doc' — generates Dataverse solution &amp; entity documentation in Markdown
    /// (with ERD, Global OptionSets, and Business Rule / Calculated / Rollup / Power Fx DSL).
    /// </summary>
    public class ToolDocCommand : DevKitCommand<ToolDocCommandArgs>
    {
        protected override string CommandName => "tool doc";
        protected override bool IsProfileRequired(ToolDocCommandArgs settings) => false;
        protected override bool IsJsonRequired(ToolDocCommandArgs settings) => false;

        protected override List<string[]> BuildArgRows(ToolDocCommandArgs settings)
        {
            var rows = new List<string[]>
            {
                new[] { "           --solution", settings.Solution ?? "" },
                new[] { "           --out", settings.Output ?? "" }
            };
            if (!string.IsNullOrWhiteSpace(settings.TimeZone))
                rows.Add(new[] { "           --timezone", settings.TimeZone });
            if (!string.IsNullOrWhiteSpace(settings.WikiFormat))
                rows.Add(new[] { "           --wiki-format", settings.WikiFormat });
            return rows;
        }

        internal static string ValidateArgs(ToolDocCommandArgs settings)
        {
            if (settings == null) return "Settings are required.";
            if (string.IsNullOrWhiteSpace(settings.Solution)) return "--solution is required.";
            if (string.IsNullOrWhiteSpace(settings.Output)) return "--out is required.";
            var fmt = (settings.WikiFormat ?? "github").Trim();
            if (!fmt.Equals("github", System.StringComparison.OrdinalIgnoreCase) &&
                !fmt.Equals("azdo", System.StringComparison.OrdinalIgnoreCase))
                return "--wiki-format must be 'github' or 'azdo'.";
            return null;
        }

        protected override async Task<bool> IsValidAsync(ToolDocCommandArgs settings)
        {
            var error = ValidateArgs(settings);
            if (!string.IsNullOrEmpty(error))
            {
                SpectreLog.ActionError(error);
                return false;
            }
            return await base.IsValidAsync(settings);
        }

        protected override Task RunTaskAsync(ToolDocCommandArgs settings)
        {
            TaskDocumentGenerator.Run((IOrganizationService)settings.ServiceClient, settings.Output, settings.Solution, settings.TimeZone, settings.WikiFormat);
            return Task.CompletedTask;
        }
    }
}
