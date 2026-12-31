using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Commands
{
    /// <summary>
    /// 'devkit tool solution-layer' — scans one or more Dataverse solutions (expanding
    /// Include-All entities) for unmanaged Active solution layers using batched ExecuteMultiple.
    /// </summary>
    public class ToolSolutionLayerCommand : DevKitCommand<ToolSolutionLayerCommandArgs>
    {
        protected override string CommandName => "tool solution-layer";
        protected override bool IsProfileRequired(ToolSolutionLayerCommandArgs settings) => false;
        protected override bool IsJsonRequired(ToolSolutionLayerCommandArgs settings) => false;

        protected override List<string[]> BuildArgRows(ToolSolutionLayerCommandArgs settings)
        {
            var rows = new List<string[]>
            {
                new[] { "           --solutions", settings.Solutions ?? "" }
            };
            if (!string.IsNullOrWhiteSpace(settings.Output))
                rows.Add(new[] { "           --out", settings.Output });
            return rows;
        }

        internal static string ValidateArgs(ToolSolutionLayerCommandArgs settings)
        {
            if (settings == null) return "Settings are required.";
            if (string.IsNullOrWhiteSpace(settings.Solutions)) return "--solutions is required.";
            var parsed = ParseSolutions(settings.Solutions);
            if (parsed.Length == 0) return "--solutions must contain at least one solution unique name.";
            return null;
        }

        internal static string[] ParseSolutions(string solutions) =>
            (solutions ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToArray();

        protected override async Task<bool> IsValidAsync(ToolSolutionLayerCommandArgs settings)
        {
            var error = ValidateArgs(settings);
            if (!string.IsNullOrEmpty(error))
            {
                SpectreLog.ActionError(error);
                return false;
            }
            return await base.IsValidAsync(settings);
        }

        protected override Task RunTaskAsync(ToolSolutionLayerCommandArgs settings)
        {
            var solutionNames = ParseSolutions(settings.Solutions);
            var outputFile = string.IsNullOrWhiteSpace(settings.Output) ? null : settings.Output;
            TaskSolutionLayer.Run((IOrganizationService)settings.ServiceClient, solutionNames, outputFile);
            return Task.CompletedTask;
        }
    }
}
