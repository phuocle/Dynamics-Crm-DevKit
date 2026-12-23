using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Spectre.Console.Cli;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Commands
{
    /// <summary>
    /// 'devkit tool coverage-to-xml' — converts Visual Studio .coverage files to XML via dotnet-coverage (offline).
    /// </summary>
    public sealed class ToolCoverageToXmlCommand : AsyncCommand<ToolCoverageToXmlCommandArgs>
    {
        public override Task<int> ExecuteAsync(CommandContext context, ToolCoverageToXmlCommandArgs settings, CancellationToken cancellationToken)
        {
            var validationError = Validate(settings);
            if (!string.IsNullOrEmpty(validationError))
            {
                SpectreLog.ActionError(validationError);
                return Task.FromResult(ExitCodes.ValidationError);
            }

            try
            {
                TaskCoverageToXml.Run(settings.Coverage, settings.Xml, settings.Dlls);
                return Task.FromResult(ExitCodes.Success);
            }
            catch (Exception ex)
            {
                SpectreLog.ActionError($"Coverage conversion failed: {ex.Message}");
                return Task.FromResult(ExitCodes.RuntimeError);
            }
        }

        internal static string Validate(ToolCoverageToXmlCommandArgs settings)
        {
            if (settings == null) return "Settings are required.";
            if (string.IsNullOrWhiteSpace(settings.Coverage)) return "--coverage is required.";
            if (string.IsNullOrWhiteSpace(settings.Xml)) return "--xml is required.";
            return null;
        }
    }
}
