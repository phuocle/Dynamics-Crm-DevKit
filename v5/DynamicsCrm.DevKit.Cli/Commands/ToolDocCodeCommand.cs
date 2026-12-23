using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Spectre.Console.Cli;
using System;
using System.Collections.Generic;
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
                foreach (var folder in ParseFolders(settings.Folders))
                    TaskDocumentCodeGenerator.Run(folder, settings.Output, settings.DevOps, settings.Org, settings.Project);
                return Task.FromResult(ExitCodes.Success);
            }
            catch (Exception ex)
            {
                SpectreLog.ActionError($"Document code generation failed: {ex.Message}");
                return Task.FromResult(ExitCodes.RuntimeError);
            }
        }

        internal static List<string> ParseFolders(string folders)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(folders)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in folders.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = raw.Trim();
                if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
                    list.Add(trimmed);
            }
            return list;
        }

        internal static string Validate(ToolDocCodeCommandArgs settings)
        {
            if (settings == null) return "Settings are required.";
            if (ParseFolders(settings.Folders).Count == 0) return "--folders is required.";
            if (string.IsNullOrWhiteSpace(settings.Output)) return "--out is required.";
            if (!string.IsNullOrWhiteSpace(settings.DevOps) && string.IsNullOrWhiteSpace(settings.Org))
                return "--org is required when --devops is specified.";
            return null;
        }
    }
}
