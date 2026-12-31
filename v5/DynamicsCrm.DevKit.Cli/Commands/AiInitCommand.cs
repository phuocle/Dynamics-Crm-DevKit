#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Services.Ai;
using DynamicsCrm.DevKit.Shared;
using Spectre.Console;
using Spectre.Console.Cli;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Commands
{
    /// <summary>
    /// <c>devkit ai init</c> — bootstraps an AI-ready Dataverse workspace with multi-client
    /// local MCP configs, managed <c>AGENTS.md</c> (+ thin client pointers), and core
    /// <c>devkit-*</c> skills using the same config/skill builders as <c>devkit mcp</c>.
    /// </summary>
    public sealed class AiInitCommand : AsyncCommand<AiInitCommandArgs>
    {
        public override Task<int> ExecuteAsync(CommandContext context, AiInitCommandArgs settings, CancellationToken cancellationToken)
        {
            var previousPlain = SpectreLog.IsPlain;
            if (settings.Plain)
                SpectreLog.IsPlain = true;

            try
            {
                if (!TryBuildOptions(settings, out var options, out var validationError))
                {
                    SpectreLog.ActionError(validationError!);
                    return Task.FromResult(ExitCodes.ValidationError);
                }

                var result = AiWorkspaceScaffoldService.Execute(options!);
                WriteReport(result);
                return Task.FromResult(ExitCodes.Success);
            }
            catch (Exception ex)
            {
                SpectreLog.ActionError($"AI workspace initialization failed: {ex.Message}");
                return Task.FromResult(ExitCodes.RuntimeError);
            }
            finally
            {
                SpectreLog.IsPlain = previousPlain;
            }
        }

        internal static bool TryBuildOptions(AiInitCommandArgs settings, out AiInitOptions? options, out string? error)
        {
            options = null;
            error = null;

            if (settings == null)
            {
                error = "Settings are required.";
                return false;
            }

            if (!AiWorkspaceScaffoldService.TryParseClients(settings.Clients, out var clients, out var clientError))
            {
                error = clientError;
                return false;
            }

            if (!AiWorkspaceScaffoldService.TryParseSkillsMode(settings.Skills, out var skillsMode, out var skillsError))
            {
                error = skillsError;
                return false;
            }

            if (!string.IsNullOrWhiteSpace(settings.Env) && !McpConnectionSnapshot.IsSelector(settings.Env.Trim()))
            {
                error = $"Invalid --env value '{settings.Env}'. Expected a positive integer group ID without leading zeros, an alias, or default (for example: 1, 2, org-b, default).";
                return false;
            }

            var targetDir = string.IsNullOrWhiteSpace(settings.Directory) ? "." : settings.Directory.Trim();
            if (!Directory.Exists(targetDir))
            {
                error = $"Target directory does not exist: {Path.GetFullPath(targetDir)}";
                return false;
            }

            if (!TryResolveBoolFlag("--include-mcp-prompts", settings.IncludeMcpPrompts, out var includeMcpPrompts, out error))
                return false;
            if (!TryResolveBoolFlag("--include-pcf", settings.IncludePcf, out var includePcf, out error))
                return false;
            if (!TryResolveBoolFlag("--include-sync", settings.IncludeSync, out var includeSync, out error))
                return false;

            options = new AiInitOptions
            {
                Directory = Path.GetFullPath(targetDir),
                Clients = clients,
                SolutionUniqueName = string.IsNullOrWhiteSpace(settings.Solution) ? null : settings.Solution.Trim(),
                PublisherPrefix = string.IsNullOrWhiteSpace(settings.Prefix) ? null : settings.Prefix.Trim(),
                EnvAlias = string.IsNullOrWhiteSpace(settings.Env) ? null : settings.Env.Trim(),
                SkillsMode = skillsMode,
                IncludeMcpPrompts = includeMcpPrompts,
                IncludePcf = includePcf,
                IncludeSync = includeSync,
                IncludeCommit = settings.IncludeCommit,
                Update = settings.Update,
                Force = settings.Force,
                DryRun = settings.DryRun
            };

            return true;
        }

        private static bool TryResolveBoolFlag(string optionName, FlagValue<string>? flag, out bool? value, out string? error)
        {
            value = null;
            error = null;
            if (flag == null || !flag.IsSet)
                return true;

            if (string.IsNullOrWhiteSpace(flag.Value))
            {
                value = true;
                return true;
            }

            if (bool.TryParse(flag.Value.Trim(), out var parsed))
            {
                value = parsed;
                return true;
            }

            error = $"Invalid value '{flag.Value}' for {optionName}. Expected 'true' or 'false'.";
            return false;
        }

        private static void WriteReport(AiInitResult result)
        {
            var ws = result.Workspace;
            var modeLabel = result.DryRun ? "DRY-RUN (no files written)" : "APPLIED";
            var rows = new List<string[]>
            {
                new[] { "Mode", modeLabel },
                new[] { "Target Directory", ws.RootDirectory },
                new[] { "Clients", string.Join(", ", result.Clients.Select(c => c.ToString().ToLowerInvariant())) },
                new[] { "Solution", ws.SolutionUniqueName ?? "(not detected — pass --solution)" },
                new[] { "Publisher Prefix", ws.PublisherPrefix ?? "(not detected — pass --prefix)" },
                new[] { "Detected Projects", BuildDetectedSummary(ws) }
            };
            SpectreLog.WriteTable(rows);
            SpectreLog.WriteLine();

            foreach (var action in result.Actions)
            {
                var tag = action.Action switch
                {
                    AiFileActionKind.Create => "[CREATE]",
                    AiFileActionKind.Update => "[UPDATE]",
                    AiFileActionKind.Merge => "[MERGE]",
                    AiFileActionKind.Skip => "[SKIP]",
                    _ => "[INFO]"
                };
                var suffix = string.IsNullOrWhiteSpace(action.Note) ? "" : $" ({action.Note})";

                if (SpectreLog.IsPlain)
                {
                    Console.WriteLine($"  {tag,-8} {action.RelativePath}{suffix}");
                }
                else
                {
                    var color = action.Action switch
                    {
                        AiFileActionKind.Create => "green",
                        AiFileActionKind.Update => "cyan",
                        AiFileActionKind.Merge => "yellow",
                        _ => "grey"
                    };
                    AnsiConsole.MarkupLine($"  [{color}]{Markup.Escape(tag.PadRight(8))}[/] {Markup.Escape(action.RelativePath)}[grey]{Markup.Escape(suffix)}[/]");
                }
            }

            SpectreLog.WriteLine();
            var summaryLine = $"Summary: {result.CreatedCount} created, {result.MergedCount} merged, {result.UpdatedCount} updated, {result.SkippedCount} skipped.";
            if (SpectreLog.IsPlain)
                Console.WriteLine(summaryLine);
            else
                AnsiConsole.MarkupLine($"[green]{Markup.Escape(summaryLine)}[/]");

            foreach (var warning in result.Warnings)
                SpectreLog.ActionWarning(warning);

            if (!result.DryRun)
            {
                SpectreLog.WriteLine();
                if (SpectreLog.IsPlain)
                {
                    Console.WriteLine("Next steps:");
                    Console.WriteLine("  1. Copy .env.example to .env, fill in your Dataverse connection group(s), and keep .env out of Git.");
                    Console.WriteLine("  2. Reload your AI client and call get_context(action='connections') + get_context(action='whoami').");
                    Console.WriteLine("  3. Run 'devkit ai init --update' anytime to refresh DevKit-managed blocks and skills.");
                }
                else
                {
                    AnsiConsole.MarkupLine("[green]Next steps:[/]");
                    AnsiConsole.MarkupLine("  [cyan]1.[/] Copy [yellow].env.example[/] to [yellow].env[/], fill in your Dataverse connection group(s), and keep [bold].env[/] out of Git.");
                    AnsiConsole.MarkupLine("  [cyan]2.[/] Reload your AI client and call [grey]get_context(action='connections')[/] + [grey]get_context(action='whoami')[/].");
                    AnsiConsole.MarkupLine("  [cyan]3.[/] Run [cyan]devkit ai init --update[/] anytime to refresh DevKit-managed blocks and skills.");
                }
            }
        }

        private static string BuildDetectedSummary(DetectedWorkspace ws)
        {
            var parts = new List<string>();
            if (ws.ServerProjects.Count > 0) parts.Add($"{ws.ServerProjects.Count} server");
            if (ws.WebResourceProject != null) parts.Add("webresource");
            if (ws.SolutionPackagerProject != null) parts.Add("solution-packager");
            if (ws.CSharpTestProjects.Count > 0) parts.Add($"{ws.CSharpTestProjects.Count} C# test");
            if (ws.JsTestProjects.Count > 0) parts.Add($"{ws.JsTestProjects.Count} JS test");
            if (ws.PcfProjects.Count > 0) parts.Add($"{ws.PcfProjects.Count} PCF");
            return parts.Count > 0 ? string.Join(", ", parts) : "empty/new workspace";
        }
    }
}
