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
                new[] { "           --solutions", settings.Solutions ?? "" },
                new[] { "           --out", settings.Output ?? "" }
            };
            if (!string.IsNullOrWhiteSpace(settings.TimeZone))
                rows.Add(new[] { "           --timezone", settings.TimeZone });
            if (!string.IsNullOrWhiteSpace(settings.WikiFormat))
                rows.Add(new[] { "           --wiki-format", settings.WikiFormat });
            if (!string.IsNullOrWhiteSpace(settings.CodeFolders))
                rows.Add(new[] { "           --code-folders", settings.CodeFolders });
            if (!string.IsNullOrWhiteSpace(settings.DevOps))
                rows.Add(new[] { "           --devops", settings.DevOps });
            if (!string.IsNullOrWhiteSpace(settings.Org))
                rows.Add(new[] { "           --org", settings.Org });
            if (!string.IsNullOrWhiteSpace(settings.Project))
                rows.Add(new[] { "           --project", settings.Project });
            return rows;
        }

        internal static List<string> ParseSolutions(string solutions)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(solutions)) return list;
            var seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            foreach (var raw in solutions.Split(new[] { ',', ';' }, System.StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = raw.Trim();
                if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
                    list.Add(trimmed);
            }
            return list;
        }

        internal static string ValidateArgs(ToolDocCommandArgs settings)
        {
            if (settings == null) return "Settings are required.";
            if (ParseSolutions(settings.Solutions).Count == 0) return "--solutions is required.";
            if (string.IsNullOrWhiteSpace(settings.Output)) return "--out is required.";
            var fmt = (settings.WikiFormat ?? "github").Trim();
            if (!fmt.Equals("github", System.StringComparison.OrdinalIgnoreCase) &&
                !fmt.Equals("azdo", System.StringComparison.OrdinalIgnoreCase))
                return "--wiki-format must be 'github' or 'azdo'.";
            if (!string.IsNullOrWhiteSpace(settings.DevOps) && string.IsNullOrWhiteSpace(settings.Org))
                return "--org is required when --devops is specified.";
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
            TaskDocumentGenerator.Run(
                (IOrganizationService)settings.ServiceClient,
                settings.Output,
                settings.Solutions,
                settings.TimeZone,
                settings.WikiFormat,
                settings.CodeFolders,
                settings.DevOps,
                settings.Org,
                settings.Project);
            return Task.CompletedTask;
        }
    }
}
