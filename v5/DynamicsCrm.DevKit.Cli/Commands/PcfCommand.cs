using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.Xrm.Sdk;
using Spectre.Console.Cli;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Commands
{
    public sealed class PcfCommandSettings : DevKitCommandArgs
    {
        [CommandArgument(0, "[action]")]
        [Description("PCF action: build, package, deploy, remove")]
        public string ActionArgument { get; set; } = string.Empty;

        [CommandOption("-a|--action")]
        [Description("PCF action: build, package, deploy, remove (alternative to positional argument)")]
        public string ActionOption { get; set; } = string.Empty;

        [CommandOption("-p|--project")]
        [Description("Path to the PCF project directory (containing ControlManifest.Input.xml and package.json)")]
        public string Project { get; set; } = string.Empty;

        [CommandOption("-c|--configuration")]
        [Description("Build configuration: Debug or Release (default: Release)")]
        [DefaultValue("Release")]
        public string Configuration { get; set; } = "Release";

        [CommandOption("-o|--out")]
        [Description("Output or solution staging directory")]
        public string Output { get; set; } = string.Empty;

        [CommandOption("-s|--solution")]
        [Description("Solution project directory (or .zip path for deploy)")]
        public string Solution { get; set; } = string.Empty;

        [CommandOption("--package-type")]
        [Description("Solution package type: Unmanaged, Managed, or Both (default: Unmanaged)")]
        [DefaultValue("Unmanaged")]
        public string PackageType { get; set; } = "Unmanaged";

        [CommandOption("--environment")]
        [Description("Target Dataverse environment URL or ID for pac solution import")]
        public string Environment { get; set; } = string.Empty;

        [CommandOption("--push-dev")]
        [Description("Explicitly use 'pac pcf push' for dev deployment instead of solution import")]
        public bool PushDev { get; set; }

        [CommandOption("--publisher-prefix")]
        [Description("Publisher prefix for --push-dev (defaults to manifest namespace)")]
        public string PublisherPrefix { get; set; } = string.Empty;

        [CommandOption("--control")]
        [Description("Custom control name or GUID (required for remove)")]
        public string Control { get; set; } = string.Empty;

        [CommandOption("--dry-run")]
        [Description("Preview planned commands or dependency checks without executing mutating processes or writes")]
        public bool DryRun { get; set; }

        internal string ResolvedAction =>
            !string.IsNullOrWhiteSpace(ActionArgument) ? ActionArgument.Trim() : (ActionOption ?? string.Empty).Trim();
    }

    /// <summary>
    /// 'devkit pcf' — build, package, deploy, or safely remove PCF custom controls.
    /// Separates local build/package from deployment and enforces managed/dependency checks before remove.
    /// </summary>
    public sealed class PcfCommand : DevKitCommand<PcfCommandSettings>
    {
        private static readonly HashSet<string> ValidActions = new(StringComparer.OrdinalIgnoreCase)
        {
            "build", "package", "deploy", "remove"
        };

        protected override string CommandName => "pcf";
        protected override bool IsProfileRequired(PcfCommandSettings settings) => false;
        protected override bool IsJsonRequired(PcfCommandSettings settings) => false;

        internal IPcfProcessRunner ProcessRunner { get; set; }
        internal IOrganizationService OrgServiceOverride { get; set; }

        internal static string ValidateSettings(PcfCommandSettings settings)
        {
            if (settings == null) return "Settings are required.";

            var action = settings.ResolvedAction;
            if (string.IsNullOrWhiteSpace(action))
                return "Action is required. Valid actions: build, package, deploy, remove.";

            if (!ValidActions.Contains(action))
                return $"Unknown action '{action}'. Valid actions: build, package, deploy, remove.";

            if (action.Equals("remove", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(settings.Control))
                    return "--control is required for 'devkit pcf remove'.";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(settings.Project))
                    return $"--project is required for 'devkit pcf {action.ToLowerInvariant()}'.";
            }

            if (!string.IsNullOrWhiteSpace(settings.Configuration) &&
                !settings.Configuration.Equals("Debug", StringComparison.OrdinalIgnoreCase) &&
                !settings.Configuration.Equals("Release", StringComparison.OrdinalIgnoreCase))
            {
                return $"Invalid --configuration '{settings.Configuration}'. Valid values: Debug, Release.";
            }

            return null;
        }

        protected override List<string[]> BuildArgRows(PcfCommandSettings settings)
        {
            var rows = new List<string[]>
            {
                new[] { "           action", settings.ResolvedAction }
            };
            if (!string.IsNullOrWhiteSpace(settings.Project))
                rows.Add(new[] { "           --project", settings.Project });
            if (!string.IsNullOrWhiteSpace(settings.Configuration))
                rows.Add(new[] { "           --configuration", settings.Configuration });
            if (!string.IsNullOrWhiteSpace(settings.Solution))
                rows.Add(new[] { "           --solution", settings.Solution });
            if (!string.IsNullOrWhiteSpace(settings.Output))
                rows.Add(new[] { "           --out", settings.Output });
            if (!string.IsNullOrWhiteSpace(settings.Environment))
                rows.Add(new[] { "           --environment", settings.Environment });
            if (settings.PushDev)
                rows.Add(new[] { "           --push-dev", "true" });
            if (!string.IsNullOrWhiteSpace(settings.Control))
                rows.Add(new[] { "           --control", settings.Control });
            if (settings.DryRun)
                rows.Add(new[] { "           --dry-run", "true" });
            return rows;
        }

        protected override async Task<bool> IsValidAsync(PcfCommandSettings settings)
        {
            var error = ValidateSettings(settings);
            if (!string.IsNullOrEmpty(error))
            {
                SpectreLog.ActionError(error);
                return false;
            }

            var action = settings.ResolvedAction;
            if (action.Equals("remove", StringComparison.OrdinalIgnoreCase) && OrgServiceOverride == null)
            {
                return await base.IsValidAsync(settings);
            }

            return true;
        }

        protected override async Task RunTaskAsync(PcfCommandSettings settings)
        {
            var options = new PcfTaskOptions
            {
                Action = settings.ResolvedAction,
                ProjectPath = settings.Project,
                Configuration = string.IsNullOrWhiteSpace(settings.Configuration) ? "Release" : settings.Configuration,
                OutputPath = settings.Output,
                SolutionPath = settings.Solution,
                PackageType = string.IsNullOrWhiteSpace(settings.PackageType) ? "Unmanaged" : settings.PackageType,
                EnvironmentUrl = !string.IsNullOrWhiteSpace(settings.Environment) ? settings.Environment : settings.Url,
                PushDev = settings.PushDev,
                PublisherPrefix = settings.PublisherPrefix,
                ControlNameOrId = settings.Control,
                DryRun = settings.DryRun
            };

            var orgService = OrgServiceOverride ?? settings.ServiceClient;
            var task = new TaskPcf(ProcessRunner, orgService);
            var result = await task.ExecuteAsync(options);

            RenderResult(result);

            if (!result.Success)
            {
                if (result.ExitCode == ExitCodes.ValidationError)
                    throw new DevKitValidationException(result.Message);
                if (result.ExitCode == ExitCodes.ConfigurationError)
                    throw new DevKitConfigurationException(result.Message);
                if (result.ExitCode == ExitCodes.ConnectionError)
                    throw new DevKitConnectionException(result.Message);
                throw new DevKitDeploymentException(result.Message);
            }
        }

        private static void RenderResult(PcfTaskResult result)
        {
            var rows = new List<string[]>
            {
                new[] { "Action", result.Action },
                new[] { "Mode", result.IsDryRun ? "Dry-Run (Preview)" : "Execute" },
                new[] { "Status", result.Success ? "Success" : "Failed" },
                new[] { "Exit Code", result.ExitCode.ToString() }
            };
            if (!string.IsNullOrWhiteSpace(result.ControlName))
                rows.Add(new[] { "Control", result.ControlName });
            if (!string.IsNullOrWhiteSpace(result.ControlVersion))
                rows.Add(new[] { "Version", result.ControlVersion });
            if (!string.IsNullOrWhiteSpace(result.ArtifactPath))
                rows.Add(new[] { "Artifact", result.ArtifactPath });
            if (!string.IsNullOrWhiteSpace(result.BlockedReason))
                rows.Add(new[] { "Blocked Reason", result.BlockedReason });

            SpectreLog.WriteTable(rows);

            if (result.PlannedCommands.Count > 0)
            {
                SpectreLog.ActionWithLevel0("[PLANNED COMMANDS]");
                foreach (var cmd in result.PlannedCommands)
                {
                    SpectreLog.ActionWithLevel1(cmd);
                }
            }

            if (result.BlockingDependencies.Count > 0)
            {
                SpectreLog.ActionError($"Blocking dependencies ({result.BlockingDependencies.Count}):");
                foreach (var dep in result.BlockingDependencies)
                {
                    SpectreLog.ActionWithLevel1($"[{dep.Source}] {dep.ComponentType}: {dep.Name} ({dep.ObjectId}) - {dep.Details}");
                }
            }

            if (result.Logs.Count > 0)
            {
                foreach (var log in result.Logs)
                {
                    SpectreLog.WriteProcessOutput(log);
                }
            }

            if (result.Success)
                SpectreLog.ActionWithLevel0("[OK]", result.Message);
            else
                SpectreLog.ActionError(result.Message);
        }
    }
}
