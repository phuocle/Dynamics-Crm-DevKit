using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Spectre.Console.Cli;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Commands
{
    /// <summary>
    /// 'devkit tool doc-code' — scans compiled server-side assemblies for [DocumentMethod]
    /// attributes via Mono.Cecil and emits Markdown documentation (offline, no Dataverse connection).
    /// </summary>
    public sealed class ToolDocCodeCommand : AsyncCommand<ToolDocCodeCommandArgs>
    {
        public override Task<int> ExecuteAsync(CommandContext context, ToolDocCodeCommandArgs settings, CancellationToken cancellationToken)
        {
            var validationError = Validate(settings);
            if (!string.IsNullOrEmpty(validationError))
            {
                SpectreLog.ActionError(validationError);
                return Task.FromResult(ExitCodes.ValidationError);
            }

            try
            {
                TaskDocumentCodeGenerator.Run(settings.Folder, settings.Output, settings.DevOps, settings.Org, settings.Project);
                return Task.FromResult(ExitCodes.Success);
            }
            catch (Exception ex)
            {
                SpectreLog.ActionError($"Document code generation failed: {ex.Message}");
                return Task.FromResult(ExitCodes.RuntimeError);
            }
        }

        internal static string Validate(ToolDocCodeCommandArgs settings)
        {
            if (settings == null) return "Settings are required.";
            if (string.IsNullOrWhiteSpace(settings.Folder)) return "--folder is required.";
            if (string.IsNullOrWhiteSpace(settings.Output)) return "--out is required.";
            if (!string.IsNullOrWhiteSpace(settings.DevOps) && string.IsNullOrWhiteSpace(settings.Org))
                return "--org is required when --devops is specified.";
            return null;
        }
    }
}
