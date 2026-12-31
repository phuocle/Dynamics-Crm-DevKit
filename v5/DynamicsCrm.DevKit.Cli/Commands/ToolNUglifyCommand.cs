using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Spectre.Console.Cli;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Commands
{
    /// <summary>
    /// 'devkit tool nuglify' — minifies HTML, CSS, or JS files using NUglify (offline).
    /// </summary>
    public sealed class ToolNUglifyCommand : AsyncCommand<ToolNUglifyCommandArgs>
    {
        public override Task<int> ExecuteAsync(CommandContext context, ToolNUglifyCommandArgs settings, CancellationToken cancellationToken)
        {
            var validationError = Validate(settings);
            if (!string.IsNullOrEmpty(validationError))
            {
                SpectreLog.ActionError(validationError);
                return Task.FromResult(ExitCodes.ValidationError);
            }

            try
            {
                TaskNUglify.Run(settings.Source, settings.Destination);
                return Task.FromResult(ExitCodes.Success);
            }
            catch (Exception ex)
            {
                SpectreLog.ActionError($"Minification failed: {ex.Message}");
                return Task.FromResult(ExitCodes.RuntimeError);
            }
        }

        internal static string Validate(ToolNUglifyCommandArgs settings)
        {
            if (settings == null) return "Settings are required.";
            if (string.IsNullOrWhiteSpace(settings.Source)) return "--source is required.";
            if (string.IsNullOrWhiteSpace(settings.Destination)) return "--destination is required.";
            return null;
        }
    }
}
