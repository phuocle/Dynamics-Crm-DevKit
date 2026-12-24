using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Tasks
{
    public sealed record PcfProcessResult(int ExitCode, string StandardOutput, string StandardError);

    public interface IPcfProcessRunner
    {
        Task<PcfProcessResult> RunAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken = default);
    }

    public sealed class DelegatePcfProcessRunner : IPcfProcessRunner
    {
        private readonly Func<ProcessStartInfo, CancellationToken, Task<PcfProcessResult>> _handler;

        public DelegatePcfProcessRunner(Func<ProcessStartInfo, PcfProcessResult> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _handler = (psi, _) => Task.FromResult(handler(psi));
        }

        public DelegatePcfProcessRunner(Func<ProcessStartInfo, CancellationToken, Task<PcfProcessResult>> handler)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        public Task<PcfProcessResult> RunAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken = default) =>
            _handler(startInfo, cancellationToken);
    }

    public sealed class DefaultPcfProcessRunner : IPcfProcessRunner
    {
        public async Task<PcfProcessResult> RunAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken = default)
        {
            if (startInfo == null) throw new ArgumentNullException(nameof(startInfo));

            startInfo.UseShellExecute = false;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;
            startInfo.CreateNoWindow = true;

            try
            {
                using var process = new Process { StartInfo = startInfo };
                process.Start();

                var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

                await process.WaitForExitAsync(cancellationToken);
                var stdout = await stdoutTask;
                var stderr = await stderrTask;

                return new PcfProcessResult(process.ExitCode, stdout, stderr);
            }
            catch (Win32Exception ex)
            {
                return new PcfProcessResult(-1, string.Empty, $"Executable '{startInfo.FileName}' not found: {ex.Message}");
            }
            catch (FileNotFoundException ex)
            {
                return new PcfProcessResult(-1, string.Empty, $"Executable '{startInfo.FileName}' not found: {ex.Message}");
            }
        }
    }

    public sealed class PcfManifestMetadata
    {
        public string ManifestPath { get; init; } = string.Empty;
        public string Namespace { get; init; } = string.Empty;
        public string Constructor { get; init; } = string.Empty;
        public string Version { get; init; } = string.Empty;
        public string DisplayNameKey { get; init; } = string.Empty;
        public string DescriptionKey { get; init; } = string.Empty;
        public string ControlType { get; init; } = string.Empty;
        public string ControlFullName => string.IsNullOrEmpty(Namespace) ? Constructor : $"{Namespace}.{Constructor}";
    }

    public sealed class PcfProjectValidationResult
    {
        public bool IsValid { get; init; }
        public string ErrorMessage { get; init; } = string.Empty;
        public string ProjectDirectory { get; init; } = string.Empty;
        public string PackageJsonPath { get; init; } = string.Empty;
        public string LockfilePath { get; init; } = string.Empty;
        public bool HasLockfile => !string.IsNullOrEmpty(LockfilePath);
        public PcfManifestMetadata Manifest { get; init; }
    }

    public sealed class PcfDependencyInfo
    {
        public string Source { get; init; } = string.Empty;
        public string ComponentType { get; init; } = string.Empty;
        public string ObjectId { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Details { get; init; } = string.Empty;
    }

    public sealed class PcfTaskOptions
    {
        public string Action { get; set; } = string.Empty;
        public string ProjectPath { get; set; } = string.Empty;
        public string Configuration { get; set; } = "Release";
        public string OutputPath { get; set; } = string.Empty;
        public string SolutionPath { get; set; } = string.Empty;
        public string PackageType { get; set; } = "Unmanaged";
        public string EnvironmentUrl { get; set; } = string.Empty;
        public bool PushDev { get; set; }
        public string PublisherPrefix { get; set; } = string.Empty;
        public string ControlNameOrId { get; set; } = string.Empty;
        public bool DryRun { get; set; }
    }

    public sealed class PcfTaskResult
    {
        public bool Success { get; init; }
        public int ExitCode { get; init; }
        public string Action { get; init; } = string.Empty;
        public bool IsDryRun { get; init; }
        public string Message { get; init; } = string.Empty;
        public string ControlName { get; init; } = string.Empty;
        public string ControlVersion { get; init; } = string.Empty;
        public PcfManifestMetadata Manifest { get; init; }
        public string ArtifactPath { get; init; } = string.Empty;
        public string BlockedReason { get; init; } = string.Empty;
        public bool? IsManaged { get; init; }
        public bool Deleted { get; init; }
        public IReadOnlyList<string> PlannedCommands { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Logs { get; init; } = Array.Empty<string>();
        public IReadOnlyList<PcfDependencyInfo> BlockingDependencies { get; init; } = Array.Empty<PcfDependencyInfo>();
        public IReadOnlyList<PcfDependencyInfo> ChildResources { get; init; } = Array.Empty<PcfDependencyInfo>();
    }

    /// <summary>
    /// Implements 'devkit pcf' operations: build, package, deploy, and safe remove.
    /// Process execution and Dataverse access are injectable for 100% offline unit testing.
    /// </summary>
    public sealed class TaskPcf
    {
        public const int CustomControlComponentType = 66;

        private static readonly Regex SemVerRegex = new(@"^\d+\.\d+\.\d+$", RegexOptions.Compiled);
        private static readonly Regex IdentifierRegex = new(@"^[A-Za-z_][A-Za-z0-9_.]*$", RegexOptions.Compiled);
        private static readonly Regex BearerTokenRegex = new(@"(Bearer\s+)[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex JwtRegex = new(@"\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b", RegexOptions.Compiled);
        private static readonly Regex SecretKeyValueRegex = new(
            @"(?<key>\b(?:ClientSecret|client_secret|Password|Pwd|AccessToken|access_token|RefreshToken|refresh_token|ApiKey|api_key|Secret|SharedAccessKey|_authToken|Token)\b)(?<sep>\s*[:=]\s*)(?<val>""[^""]*""|'[^']*'|[^\s;,&""']+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly IPcfProcessRunner _processRunner;
        private readonly IOrganizationService _orgService;

        public TaskPcf(IPcfProcessRunner processRunner = null, IOrganizationService orgService = null)
        {
            _processRunner = processRunner ?? new DefaultPcfProcessRunner();
            _orgService = orgService;
        }

        public static string RedactSecrets(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;

            var redacted = BearerTokenRegex.Replace(input, "$1***REDACTED***");
            redacted = JwtRegex.Replace(redacted, "***REDACTED_JWT***");
            redacted = SecretKeyValueRegex.Replace(redacted, "${key}${sep}***REDACTED***");
            return redacted;
        }

        public static PcfProjectValidationResult ValidateProject(string projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                return new PcfProjectValidationResult
                {
                    IsValid = false,
                    ErrorMessage = "--project is required."
                };
            }

            string fullProjectDir;
            try
            {
                fullProjectDir = Path.GetFullPath(projectPath);
            }
            catch (Exception ex)
            {
                return new PcfProjectValidationResult
                {
                    IsValid = false,
                    ErrorMessage = $"Invalid --project path '{projectPath}': {ex.Message}"
                };
            }

            if (!Directory.Exists(fullProjectDir))
            {
                return new PcfProjectValidationResult
                {
                    IsValid = false,
                    ErrorMessage = $"PCF project directory not found: '{fullProjectDir}'."
                };
            }

            var packageJsonPath = Path.Combine(fullProjectDir, "package.json");
            if (!File.Exists(packageJsonPath))
            {
                return new PcfProjectValidationResult
                {
                    IsValid = false,
                    ProjectDirectory = fullProjectDir,
                    ErrorMessage = $"package.json not found in '{fullProjectDir}'."
                };
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(packageJsonPath));
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return new PcfProjectValidationResult
                    {
                        IsValid = false,
                        ProjectDirectory = fullProjectDir,
                        PackageJsonPath = packageJsonPath,
                        ErrorMessage = $"package.json in '{fullProjectDir}' must be a JSON object."
                    };
                }
            }
            catch (Exception ex)
            {
                return new PcfProjectValidationResult
                {
                    IsValid = false,
                    ProjectDirectory = fullProjectDir,
                    PackageJsonPath = packageJsonPath,
                    ErrorMessage = $"Invalid package.json: {ex.Message}"
                };
            }

            var manifestPath = FindControlManifest(fullProjectDir);
            if (string.IsNullOrEmpty(manifestPath))
            {
                return new PcfProjectValidationResult
                {
                    IsValid = false,
                    ProjectDirectory = fullProjectDir,
                    PackageJsonPath = packageJsonPath,
                    ErrorMessage = $"ControlManifest.Input.xml not found in '{fullProjectDir}' or its control subfolder."
                };
            }

            var (manifest, manifestError) = ParseAndValidateManifest(manifestPath);
            if (!string.IsNullOrEmpty(manifestError))
            {
                return new PcfProjectValidationResult
                {
                    IsValid = false,
                    ProjectDirectory = fullProjectDir,
                    PackageJsonPath = packageJsonPath,
                    ErrorMessage = manifestError
                };
            }

            var lockfilePath = FindLockfile(fullProjectDir);

            return new PcfProjectValidationResult
            {
                IsValid = true,
                ProjectDirectory = fullProjectDir,
                PackageJsonPath = packageJsonPath,
                LockfilePath = lockfilePath,
                Manifest = manifest
            };
        }

        internal static string FindControlManifest(string projectDir)
        {
            var rootManifest = Path.Combine(projectDir, "ControlManifest.Input.xml");
            if (File.Exists(rootManifest)) return rootManifest;

            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "node_modules", "out", "bin", "obj", ".git"
            };

            foreach (var subDir in Directory.EnumerateDirectories(projectDir))
            {
                var dirName = Path.GetFileName(subDir);
                if (excluded.Contains(dirName)) continue;

                var candidate = Path.Combine(subDir, "ControlManifest.Input.xml");
                if (File.Exists(candidate)) return candidate;
            }

            return string.Empty;
        }

        internal static string FindLockfile(string projectDir)
        {
            var packageLock = Path.Combine(projectDir, "package-lock.json");
            if (File.Exists(packageLock)) return packageLock;

            var shrinkwrap = Path.Combine(projectDir, "npm-shrinkwrap.json");
            if (File.Exists(shrinkwrap)) return shrinkwrap;

            return string.Empty;
        }

        internal static (PcfManifestMetadata Manifest, string Error) ParseAndValidateManifest(string manifestPath)
        {
            try
            {
                var doc = XDocument.Load(manifestPath);
                var controlEl = doc.Descendants("control").FirstOrDefault();
                if (controlEl == null)
                {
                    return (null, $"ControlManifest.Input.xml at '{manifestPath}' is missing a <control> element.");
                }

                var ns = (string)controlEl.Attribute("namespace") ?? string.Empty;
                var ctor = (string)controlEl.Attribute("constructor") ?? string.Empty;
                var version = (string)controlEl.Attribute("version") ?? string.Empty;

                if (string.IsNullOrWhiteSpace(ns) || !IdentifierRegex.IsMatch(ns.Trim()))
                {
                    return (null, $"ControlManifest.Input.xml has an invalid or missing 'namespace' attribute: '{ns}'.");
                }

                if (string.IsNullOrWhiteSpace(ctor) || !IdentifierRegex.IsMatch(ctor.Trim()))
                {
                    return (null, $"ControlManifest.Input.xml has an invalid or missing 'constructor' attribute: '{ctor}'.");
                }

                if (string.IsNullOrWhiteSpace(version) || !SemVerRegex.IsMatch(version.Trim()))
                {
                    return (null, $"ControlManifest.Input.xml has an invalid 'version' attribute '{version}'. Expected format: x.y.z (e.g., 1.0.0).");
                }

                var metadata = new PcfManifestMetadata
                {
                    ManifestPath = manifestPath,
                    Namespace = ns.Trim(),
                    Constructor = ctor.Trim(),
                    Version = version.Trim(),
                    DisplayNameKey = ((string)controlEl.Attribute("display-name-key") ?? string.Empty).Trim(),
                    DescriptionKey = ((string)controlEl.Attribute("description-key") ?? string.Empty).Trim(),
                    ControlType = ((string)controlEl.Attribute("control-type") ?? string.Empty).Trim()
                };

                return (metadata, string.Empty);
            }
            catch (Exception ex)
            {
                return (null, $"Failed to parse ControlManifest.Input.xml '{manifestPath}': {ex.Message}");
            }
        }

        public async Task<PcfTaskResult> ExecuteAsync(PcfTaskOptions options, CancellationToken cancellationToken = default)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));

            var action = (options.Action ?? string.Empty).Trim().ToLowerInvariant();
            return action switch
            {
                "build" => await BuildAsync(options, cancellationToken),
                "package" => await PackageAsync(options, cancellationToken),
                "deploy" => await DeployAsync(options, cancellationToken),
                "remove" => await RemoveAsync(options, cancellationToken),
                _ => new PcfTaskResult
                {
                    Success = false,
                    ExitCode = ExitCodes.ValidationError,
                    Action = action,
                    Message = $"Unknown PCF action '{options.Action}'. Valid actions: build, package, deploy, remove."
                }
            };
        }

        public async Task<PcfTaskResult> BuildAsync(PcfTaskOptions options, CancellationToken cancellationToken = default)
        {
            var validation = ValidateProject(options.ProjectPath);
            if (!validation.IsValid)
            {
                return ValidationFailure("build", validation.ErrorMessage, options.DryRun);
            }

            var configuration = NormalizeConfiguration(options.Configuration);
            if (configuration == null)
            {
                return ValidationFailure("build", $"Invalid --configuration '{options.Configuration}'. Valid values: Debug, Release.", options.DryRun);
            }

            var planned = BuildPlannedBuildCommands(validation, configuration);
            if (options.DryRun)
            {
                return new PcfTaskResult
                {
                    Success = true,
                    ExitCode = ExitCodes.Success,
                    Action = "build",
                    IsDryRun = true,
                    Message = $"[DRY-RUN] Validated PCF project '{validation.Manifest.ControlFullName}' v{validation.Manifest.Version}. Planned {planned.Count} command(s); no processes executed.",
                    ControlName = validation.Manifest.ControlFullName,
                    ControlVersion = validation.Manifest.Version,
                    Manifest = validation.Manifest,
                    PlannedCommands = planned
                };
            }

            var logs = new List<string>();
            var (npmOk, npmError) = await VerifyToolchainAsync("npm", new[] { "--version" }, logs, cancellationToken);
            if (!npmOk)
            {
                return ToolchainFailure("build", npmError, validation.Manifest, logs);
            }

            var (buildOk, exitCode, buildError) = await RunBuildStepsAsync(validation, configuration, logs, cancellationToken);
            if (!buildOk)
            {
                return new PcfTaskResult
                {
                    Success = false,
                    ExitCode = exitCode != 0 ? exitCode : ExitCodes.RuntimeError,
                    Action = "build",
                    Message = buildError,
                    ControlName = validation.Manifest.ControlFullName,
                    ControlVersion = validation.Manifest.Version,
                    Manifest = validation.Manifest,
                    Logs = logs
                };
            }

            return new PcfTaskResult
            {
                Success = true,
                ExitCode = ExitCodes.Success,
                Action = "build",
                Message = $"Built PCF control '{validation.Manifest.ControlFullName}' v{validation.Manifest.Version} ({configuration}).",
                ControlName = validation.Manifest.ControlFullName,
                ControlVersion = validation.Manifest.Version,
                Manifest = validation.Manifest,
                ArtifactPath = Path.Combine(validation.ProjectDirectory, "out", "controls"),
                Logs = logs
            };
        }

        public async Task<PcfTaskResult> PackageAsync(PcfTaskOptions options, CancellationToken cancellationToken = default)
        {
            var validation = ValidateProject(options.ProjectPath);
            if (!validation.IsValid)
            {
                return ValidationFailure("package", validation.ErrorMessage, options.DryRun);
            }

            var configuration = NormalizeConfiguration(options.Configuration);
            if (configuration == null)
            {
                return ValidationFailure("package", $"Invalid --configuration '{options.Configuration}'. Valid values: Debug, Release.", options.DryRun);
            }

            var solutionDir = ResolveSolutionDirectory(options, validation.ProjectDirectory);
            var planned = BuildPlannedBuildCommands(validation, configuration);
            planned.Add(FormatCommandForPreview("pac", new[] { "solution", "add-reference", "--path", validation.ProjectDirectory }));
            planned.Add(FormatCommandForPreview("dotnet", new[] { "build", "-c", configuration }));

            if (options.DryRun)
            {
                return new PcfTaskResult
                {
                    Success = true,
                    ExitCode = ExitCodes.Success,
                    Action = "package",
                    IsDryRun = true,
                    Message = $"[DRY-RUN] Validated PCF project '{validation.Manifest.ControlFullName}' v{validation.Manifest.Version}. Planned {planned.Count} command(s) for solution packaging in '{solutionDir}'; no processes executed.",
                    ControlName = validation.Manifest.ControlFullName,
                    ControlVersion = validation.Manifest.Version,
                    Manifest = validation.Manifest,
                    PlannedCommands = planned
                };
            }

            var logs = new List<string>();
            var (npmOk, npmError) = await VerifyToolchainAsync("npm", new[] { "--version" }, logs, cancellationToken);
            if (!npmOk)
            {
                return ToolchainFailure("package", npmError, validation.Manifest, logs);
            }

            var (pacOk, pacError) = await VerifyToolchainAsync("pac", new[] { "help" }, logs, cancellationToken);
            if (!pacOk)
            {
                return ToolchainFailure("package", pacError, validation.Manifest, logs);
            }

            // Build MUST succeed before packaging; non-zero build exit blocks all downstream pac/dotnet calls.
            var (buildOk, buildExit, buildError) = await RunBuildStepsAsync(validation, configuration, logs, cancellationToken);
            if (!buildOk)
            {
                return new PcfTaskResult
                {
                    Success = false,
                    ExitCode = buildExit != 0 ? buildExit : ExitCodes.RuntimeError,
                    Action = "package",
                    BlockedReason = "BuildFailed",
                    Message = $"Build failed (exit code {buildExit}); packaging blocked. {buildError}",
                    ControlName = validation.Manifest.ControlFullName,
                    ControlVersion = validation.Manifest.Version,
                    Manifest = validation.Manifest,
                    Logs = logs
                };
            }

            var (pkgOk, pkgExit, artifactZip, pkgError) = await RunPackageStepsAsync(validation, solutionDir, configuration, options.PackageType, logs, cancellationToken);
            if (!pkgOk)
            {
                return new PcfTaskResult
                {
                    Success = false,
                    ExitCode = pkgExit != 0 ? pkgExit : ExitCodes.RuntimeError,
                    Action = "package",
                    Message = pkgError,
                    ControlName = validation.Manifest.ControlFullName,
                    ControlVersion = validation.Manifest.Version,
                    Manifest = validation.Manifest,
                    Logs = logs
                };
            }

            return new PcfTaskResult
            {
                Success = true,
                ExitCode = ExitCodes.Success,
                Action = "package",
                Message = $"Packaged PCF control '{validation.Manifest.ControlFullName}' v{validation.Manifest.Version} ({configuration}).",
                ControlName = validation.Manifest.ControlFullName,
                ControlVersion = validation.Manifest.Version,
                Manifest = validation.Manifest,
                ArtifactPath = artifactZip,
                Logs = logs
            };
        }

        public async Task<PcfTaskResult> DeployAsync(PcfTaskOptions options, CancellationToken cancellationToken = default)
        {
            var validation = ValidateProject(options.ProjectPath);
            if (!validation.IsValid)
            {
                return ValidationFailure("deploy", validation.ErrorMessage, options.DryRun);
            }

            var configuration = NormalizeConfiguration(options.Configuration);
            if (configuration == null)
            {
                return ValidationFailure("deploy", $"Invalid --configuration '{options.Configuration}'. Valid values: Debug, Release.", options.DryRun);
            }

            var solutionDir = ResolveSolutionDirectory(options, validation.ProjectDirectory);
            var publisherPrefix = string.IsNullOrWhiteSpace(options.PublisherPrefix)
                ? validation.Manifest.Namespace
                : options.PublisherPrefix.Trim();

            var planned = BuildPlannedBuildCommands(validation, configuration);
            if (options.PushDev)
            {
                planned.Add(FormatCommandForPreview("pac", new[] { "pcf", "push", "--publisher-prefix", publisherPrefix }));
            }
            else
            {
                var plannedZip = ResolvePlannedZipPath(options, solutionDir, configuration);
                if (!IsExplicitZipFile(options.SolutionPath))
                {
                    planned.Add(FormatCommandForPreview("pac", new[] { "solution", "add-reference", "--path", validation.ProjectDirectory }));
                    planned.Add(FormatCommandForPreview("dotnet", new[] { "build", "-c", configuration }));
                }
                planned.Add(FormatCommandForPreview("pac", BuildSolutionImportArgs(plannedZip, options.EnvironmentUrl)));
            }

            if (options.DryRun)
            {
                var modeLabel = options.PushDev ? "dev push (pac pcf push)" : "solution import (pac solution import)";
                return new PcfTaskResult
                {
                    Success = true,
                    ExitCode = ExitCodes.Success,
                    Action = "deploy",
                    IsDryRun = true,
                    Message = $"[DRY-RUN] Validated PCF project '{validation.Manifest.ControlFullName}' v{validation.Manifest.Version}. Planned {planned.Count} command(s) for {modeLabel}; no processes executed.",
                    ControlName = validation.Manifest.ControlFullName,
                    ControlVersion = validation.Manifest.Version,
                    Manifest = validation.Manifest,
                    PlannedCommands = planned
                };
            }

            var logs = new List<string>();
            var (npmOk, npmError) = await VerifyToolchainAsync("npm", new[] { "--version" }, logs, cancellationToken);
            if (!npmOk)
            {
                return ToolchainFailure("deploy", npmError, validation.Manifest, logs);
            }

            var (pacOk, pacError) = await VerifyToolchainAsync("pac", new[] { "help" }, logs, cancellationToken);
            if (!pacOk)
            {
                return ToolchainFailure("deploy", pacError, validation.Manifest, logs);
            }

            // Build MUST succeed before package or deploy; non-zero exit blocks all downstream calls.
            var (buildOk, buildExit, buildError) = await RunBuildStepsAsync(validation, configuration, logs, cancellationToken);
            if (!buildOk)
            {
                return new PcfTaskResult
                {
                    Success = false,
                    ExitCode = buildExit != 0 ? buildExit : ExitCodes.RuntimeError,
                    Action = "deploy",
                    BlockedReason = "BuildFailed",
                    Message = $"Build failed (exit code {buildExit}); packaging and deployment blocked. {buildError}",
                    ControlName = validation.Manifest.ControlFullName,
                    ControlVersion = validation.Manifest.Version,
                    Manifest = validation.Manifest,
                    Logs = logs
                };
            }

            if (options.PushDev)
            {
                var pushStartInfo = CreateStartInfo("pac", validation.ProjectDirectory, "pcf", "push", "--publisher-prefix", publisherPrefix);
                var pushResult = await RunLoggedProcessAsync(pushStartInfo, logs, cancellationToken);
                if (pushResult.ExitCode != 0)
                {
                    return new PcfTaskResult
                    {
                        Success = false,
                        ExitCode = pushResult.ExitCode,
                        Action = "deploy",
                        Message = $"pac pcf push failed with exit code {pushResult.ExitCode}: {RedactSecrets(pushResult.StandardError)}",
                        ControlName = validation.Manifest.ControlFullName,
                        ControlVersion = validation.Manifest.Version,
                        Manifest = validation.Manifest,
                        Logs = logs
                    };
                }

                return new PcfTaskResult
                {
                    Success = true,
                    ExitCode = ExitCodes.Success,
                    Action = "deploy",
                    Message = $"Pushed PCF control '{validation.Manifest.ControlFullName}' v{validation.Manifest.Version} to dev environment via pac pcf push.",
                    ControlName = validation.Manifest.ControlFullName,
                    ControlVersion = validation.Manifest.Version,
                    Manifest = validation.Manifest,
                    Logs = logs
                };
            }

            string zipToImport;
            if (IsExplicitZipFile(options.SolutionPath))
            {
                zipToImport = Path.GetFullPath(options.SolutionPath);
            }
            else
            {
                var (pkgOk, pkgExit, artifactZip, pkgError) = await RunPackageStepsAsync(validation, solutionDir, configuration, options.PackageType, logs, cancellationToken);
                if (!pkgOk)
                {
                    return new PcfTaskResult
                    {
                        Success = false,
                        ExitCode = pkgExit != 0 ? pkgExit : ExitCodes.RuntimeError,
                        Action = "deploy",
                        BlockedReason = "PackageFailed",
                        Message = $"Packaging failed (exit code {pkgExit}); deployment blocked. {pkgError}",
                        ControlName = validation.Manifest.ControlFullName,
                        ControlVersion = validation.Manifest.Version,
                        Manifest = validation.Manifest,
                        Logs = logs
                    };
                }
                zipToImport = artifactZip;
            }

            var importArgs = BuildSolutionImportArgs(zipToImport, options.EnvironmentUrl);
            var importStartInfo = CreateStartInfo("pac", solutionDir, importArgs);
            var importResult = await RunLoggedProcessAsync(importStartInfo, logs, cancellationToken);
            if (importResult.ExitCode != 0)
            {
                return new PcfTaskResult
                {
                    Success = false,
                    ExitCode = importResult.ExitCode,
                    Action = "deploy",
                    Message = $"pac solution import failed with exit code {importResult.ExitCode}: {RedactSecrets(importResult.StandardError)}",
                    ControlName = validation.Manifest.ControlFullName,
                    ControlVersion = validation.Manifest.Version,
                    Manifest = validation.Manifest,
                    ArtifactPath = zipToImport,
                    Logs = logs
                };
            }

            return new PcfTaskResult
            {
                Success = true,
                ExitCode = ExitCodes.Success,
                Action = "deploy",
                Message = $"Deployed PCF control '{validation.Manifest.ControlFullName}' v{validation.Manifest.Version} via pac solution import.",
                ControlName = validation.Manifest.ControlFullName,
                ControlVersion = validation.Manifest.Version,
                Manifest = validation.Manifest,
                ArtifactPath = zipToImport,
                Logs = logs
            };
        }

        public Task<PcfTaskResult> RemoveAsync(PcfTaskOptions options, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(options.ControlNameOrId))
            {
                return Task.FromResult(ValidationFailure("remove", "--control is required for remove (custom control name or GUID).", options.DryRun));
            }

            if (_orgService == null)
            {
                return Task.FromResult(new PcfTaskResult
                {
                    Success = false,
                    ExitCode = ExitCodes.ConnectionError,
                    Action = "remove",
                    IsDryRun = options.DryRun,
                    Message = "A Dataverse connection is required to inspect or remove a customcontrol."
                });
            }

            var control = RetrieveCustomControl(_orgService, options.ControlNameOrId.Trim());
            if (control == null)
            {
                return Task.FromResult(new PcfTaskResult
                {
                    Success = false,
                    ExitCode = ExitCodes.ValidationError,
                    Action = "remove",
                    IsDryRun = options.DryRun,
                    Message = $"Custom control '{options.ControlNameOrId}' not found."
                });
            }

            var controlId = control.Id != Guid.Empty
                ? control.Id
                : control.GetAttributeValue<Guid>("customcontrolid");
            var controlName = control.GetAttributeValue<string>("name") ?? options.ControlNameOrId.Trim();
            var controlVersion = control.GetAttributeValue<string>("version") ?? string.Empty;
            var isManaged = control.GetAttributeValue<bool>("ismanaged");

            // L308.2: Managed custom controls cannot be deleted directly; never auto-uninstall solutions.
            if (isManaged)
            {
                return Task.FromResult(new PcfTaskResult
                {
                    Success = false,
                    ExitCode = ExitCodes.ValidationError,
                    Action = "remove",
                    IsDryRun = options.DryRun,
                    ControlName = controlName,
                    ControlVersion = controlVersion,
                    IsManaged = true,
                    Deleted = false,
                    BlockedReason = "ManagedControl",
                    Message = $"Custom control '{controlName}' (v{controlVersion}) is managed and cannot be deleted directly. Upgrade or uninstall the owning managed solution through your approved ALM process (DevKit will not auto-uninstall solutions)."
                });
            }

            var blocking = new List<PcfDependencyInfo>();
            var childResources = new List<PcfDependencyInfo>();

            // 1. Official Dataverse dependency check (ComponentType = 66: CustomControl)
            var depRequest = new RetrieveDependenciesForDeleteRequest
            {
                ComponentType = CustomControlComponentType,
                ObjectId = controlId
            };
            var depResponse = (RetrieveDependenciesForDeleteResponse)_orgService.Execute(depRequest);
            if (depResponse?.EntityCollection?.Entities != null)
            {
                foreach (var dep in depResponse.EntityCollection.Entities)
                {
                    var dependentObjId = dep.GetAttributeValue<Guid>("dependentcomponentobjectid");
                    var dependentType = dep.GetAttributeValue<OptionSetValue>("dependentcomponenttype")?.Value;
                    blocking.Add(new PcfDependencyInfo
                    {
                        Source = "RetrieveDependenciesForDelete",
                        ComponentType = dependentType?.ToString() ?? "Unknown",
                        ObjectId = dependentObjId != Guid.Empty ? dependentObjId.ToString() : dep.Id.ToString(),
                        Name = dep.GetAttributeValue<string>("dependentcomponentname") ?? string.Empty,
                        Details = $"Dependent component type {dependentType?.ToString() ?? "unknown"} ({dependentObjId})"
                    });
                }
            }

            // 2. Check Form, View, and Table Grid (customcontroldefaultconfig) references
            CheckUiReferences(_orgService, controlName, blocking);

            // 3. Check customcontrolresource children
            CheckChildResources(_orgService, controlId, childResources, blocking);

            if (blocking.Count > 0)
            {
                var summary = string.Join("; ", blocking.Select(b => $"{b.Source}:{b.ComponentType}({(string.IsNullOrEmpty(b.Name) ? b.ObjectId : b.Name)})"));
                return Task.FromResult(new PcfTaskResult
                {
                    Success = false,
                    ExitCode = ExitCodes.ValidationError,
                    Action = "remove",
                    IsDryRun = options.DryRun,
                    ControlName = controlName,
                    ControlVersion = controlVersion,
                    IsManaged = false,
                    Deleted = false,
                    BlockedReason = "DependenciesExist",
                    BlockingDependencies = blocking,
                    ChildResources = childResources,
                    Message = $"Cannot delete unmanaged custom control '{controlName}': {blocking.Count} blocking dependency/reference(s) found [{summary}]. Remove references first."
                });
            }

            if (options.DryRun)
            {
                return Task.FromResult(new PcfTaskResult
                {
                    Success = true,
                    ExitCode = ExitCodes.Success,
                    Action = "remove",
                    IsDryRun = true,
                    ControlName = controlName,
                    ControlVersion = controlVersion,
                    IsManaged = false,
                    Deleted = false,
                    BlockingDependencies = blocking,
                    ChildResources = childResources,
                    PlannedCommands = new[] { $"DeleteRequest customcontrol ({controlId}) '{controlName}'" },
                    Message = $"[DRY-RUN] Unmanaged custom control '{controlName}' (v{controlVersion}) has 0 dependencies and is eligible for deletion. No changes were written."
                });
            }

            _orgService.Execute(new DeleteRequest
            {
                Target = new EntityReference("customcontrol", controlId)
            });

            return Task.FromResult(new PcfTaskResult
            {
                Success = true,
                ExitCode = ExitCodes.Success,
                Action = "remove",
                IsDryRun = false,
                ControlName = controlName,
                ControlVersion = controlVersion,
                IsManaged = false,
                Deleted = true,
                BlockingDependencies = blocking,
                ChildResources = childResources,
                Message = $"Deleted unmanaged custom control '{controlName}' (v{controlVersion}, id={controlId})."
            });
        }

        private static Entity RetrieveCustomControl(IOrganizationService orgService, string nameOrId)
        {
            var query = new QueryExpression("customcontrol")
            {
                ColumnSet = new ColumnSet("customcontrolid", "name", "version", "ismanaged", "compatibledatatypes", "manifest"),
                TopCount = 1
            };

            if (Guid.TryParse(nameOrId, out var controlId))
            {
                query.Criteria.AddCondition("customcontrolid", ConditionOperator.Equal, controlId);
            }
            else
            {
                query.Criteria.AddCondition("name", ConditionOperator.Equal, nameOrId);
            }

            var result = orgService.RetrieveMultiple(query);
            return result?.Entities?.FirstOrDefault();
        }

        private static void CheckUiReferences(IOrganizationService orgService, string controlName, List<PcfDependencyInfo> blocking)
        {
            // Forms (systemform.formxml)
            var formQuery = new QueryExpression("systemform")
            {
                ColumnSet = new ColumnSet("formid", "name", "objecttypecode", "type", "formxml")
            };
            formQuery.Criteria.AddCondition("formxml", ConditionOperator.Like, $"%{controlName}%");
            var forms = orgService.RetrieveMultiple(formQuery);
            if (forms?.Entities != null)
            {
                foreach (var form in forms.Entities)
                {
                    var xml = form.GetAttributeValue<string>("formxml") ?? string.Empty;
                    if (!xml.Contains(controlName, StringComparison.OrdinalIgnoreCase)) continue;
                    blocking.Add(new PcfDependencyInfo
                    {
                        Source = "FormReference",
                        ComponentType = "systemform",
                        ObjectId = form.Id.ToString(),
                        Name = form.GetAttributeValue<string>("name") ?? form.Id.ToString(),
                        Details = $"Form '{form.GetAttributeValue<string>("name")}' on table '{form.GetAttributeValue<string>("objecttypecode")}' references '{controlName}'."
                    });
                }
            }

            // Views (savedquery.layoutxml)
            var viewQuery = new QueryExpression("savedquery")
            {
                ColumnSet = new ColumnSet("savedqueryid", "name", "returnedtypecode", "layoutxml")
            };
            viewQuery.Criteria.AddCondition("layoutxml", ConditionOperator.Like, $"%{controlName}%");
            var views = orgService.RetrieveMultiple(viewQuery);
            if (views?.Entities != null)
            {
                foreach (var view in views.Entities)
                {
                    var xml = view.GetAttributeValue<string>("layoutxml") ?? string.Empty;
                    if (!xml.Contains(controlName, StringComparison.OrdinalIgnoreCase)) continue;
                    blocking.Add(new PcfDependencyInfo
                    {
                        Source = "ViewReference",
                        ComponentType = "savedquery",
                        ObjectId = view.Id.ToString(),
                        Name = view.GetAttributeValue<string>("name") ?? view.Id.ToString(),
                        Details = $"View '{view.GetAttributeValue<string>("name")}' on table '{view.GetAttributeValue<string>("returnedtypecode")}' references '{controlName}'."
                    });
                }
            }

            // Table Grid / Entity default control (customcontroldefaultconfig.controldescriptionxml)
            var gridQuery = new QueryExpression("customcontroldefaultconfig")
            {
                ColumnSet = new ColumnSet("customcontroldefaultconfigid", "primaryentitytypecode", "controldescriptionxml")
            };
            gridQuery.Criteria.AddCondition("controldescriptionxml", ConditionOperator.Like, $"%{controlName}%");
            var grids = orgService.RetrieveMultiple(gridQuery);
            if (grids?.Entities != null)
            {
                foreach (var grid in grids.Entities)
                {
                    var xml = grid.GetAttributeValue<string>("controldescriptionxml") ?? string.Empty;
                    if (!xml.Contains(controlName, StringComparison.OrdinalIgnoreCase)) continue;
                    var tableName = grid.GetAttributeValue<string>("primaryentitytypecode") ?? string.Empty;
                    blocking.Add(new PcfDependencyInfo
                    {
                        Source = "TableGridReference",
                        ComponentType = "customcontroldefaultconfig",
                        ObjectId = grid.Id.ToString(),
                        Name = string.IsNullOrEmpty(tableName) ? grid.Id.ToString() : tableName,
                        Details = $"Table grid default control config on '{tableName}' references '{controlName}'."
                    });
                }
            }
        }

        private static void CheckChildResources(
            IOrganizationService orgService,
            Guid controlId,
            List<PcfDependencyInfo> childResources,
            List<PcfDependencyInfo> blocking)
        {
            var resourceQuery = new QueryExpression("customcontrolresource")
            {
                ColumnSet = new ColumnSet("customcontrolresourceid", "name", "webresourceid", "version", "customcontrolid")
            };
            resourceQuery.Criteria.AddCondition("customcontrolid", ConditionOperator.Equal, controlId);
            var resources = orgService.RetrieveMultiple(resourceQuery);
            if (resources?.Entities == null) return;

            foreach (var res in resources.Entities)
            {
                var info = new PcfDependencyInfo
                {
                    Source = "CustomControlResource",
                    ComponentType = "customcontrolresource",
                    ObjectId = res.Id.ToString(),
                    Name = res.GetAttributeValue<string>("name") ?? res.Id.ToString(),
                    Details = $"Child customcontrolresource '{res.GetAttributeValue<string>("name")}' (webresourceid={res.GetAttributeValue<Guid>("webresourceid")})"
                };
                childResources.Add(info);
                blocking.Add(info);
            }
        }

        private async Task<(bool Ok, string Error)> VerifyToolchainAsync(
            string executable,
            string[] probeArgs,
            List<string> logs,
            CancellationToken cancellationToken)
        {
            var startInfo = CreateStartInfo(executable, workingDirectory: null, probeArgs);
            var result = await _processRunner.RunAsync(startInfo, cancellationToken);
            if (result.ExitCode != 0)
            {
                var stderr = RedactSecrets(result.StandardError);
                if (!string.IsNullOrWhiteSpace(stderr)) logs.Add(stderr);
                var guidance = executable.Equals("pac", StringComparison.OrdinalIgnoreCase)
                    ? "Install Power Platform CLI manually: dotnet tool install --global Microsoft.PowerApps.CLI.Tool"
                    : "Install Node.js / npm manually and ensure it is on PATH.";
                return (false, $"Required tool '{executable}' is not available (exit code {result.ExitCode}). {guidance} (DevKit will not auto-install missing tools.)");
            }
            return (true, string.Empty);
        }

        private async Task<(bool Ok, int ExitCode, string Error)> RunBuildStepsAsync(
            PcfProjectValidationResult validation,
            string configuration,
            List<string> logs,
            CancellationToken cancellationToken)
        {
            if (validation.HasLockfile)
            {
                var ciStartInfo = CreateStartInfo("npm", validation.ProjectDirectory, "ci");
                var ciResult = await RunLoggedProcessAsync(ciStartInfo, logs, cancellationToken);
                if (ciResult.ExitCode != 0)
                {
                    var redactedErr = RedactSecrets(ciResult.StandardError);
                    return (false, ciResult.ExitCode, $"npm ci failed with exit code {ciResult.ExitCode}: {redactedErr}".TrimEnd(':', ' '));
                }
            }
            else
            {
                logs.Add("[WARN] No package-lock.json or npm-shrinkwrap.json found; skipping 'npm ci'.");
            }

            var buildArgs = configuration.Equals("Release", StringComparison.OrdinalIgnoreCase)
                ? new[] { "run", "build", "--", "--buildMode", "release" }
                : new[] { "run", "build" };
            var buildStartInfo = CreateStartInfo("npm", validation.ProjectDirectory, buildArgs);
            var buildResult = await RunLoggedProcessAsync(buildStartInfo, logs, cancellationToken);
            if (buildResult.ExitCode != 0)
            {
                var redactedErr = RedactSecrets(buildResult.StandardError);
                return (false, buildResult.ExitCode, $"npm run build failed with exit code {buildResult.ExitCode}: {redactedErr}".TrimEnd(':', ' '));
            }

            return (true, 0, string.Empty);
        }

        private async Task<(bool Ok, int ExitCode, string ArtifactZip, string Error)> RunPackageStepsAsync(
            PcfProjectValidationResult validation,
            string solutionDir,
            string configuration,
            string packageType,
            List<string> logs,
            CancellationToken cancellationToken)
        {
            var addRefStartInfo = CreateStartInfo("pac", solutionDir, "solution", "add-reference", "--path", validation.ProjectDirectory);
            var addRefResult = await RunLoggedProcessAsync(addRefStartInfo, logs, cancellationToken);
            if (addRefResult.ExitCode != 0)
            {
                var redactedErr = RedactSecrets(addRefResult.StandardError);
                return (false, addRefResult.ExitCode, string.Empty, $"pac solution add-reference failed with exit code {addRefResult.ExitCode}: {redactedErr}".TrimEnd(':', ' '));
            }

            var buildSolStartInfo = CreateStartInfo("dotnet", solutionDir, "build", "-c", configuration);
            var buildSolResult = await RunLoggedProcessAsync(buildSolStartInfo, logs, cancellationToken);
            if (buildSolResult.ExitCode != 0)
            {
                var redactedErr = RedactSecrets(buildSolResult.StandardError);
                return (false, buildSolResult.ExitCode, string.Empty, $"Solution package build failed with exit code {buildSolResult.ExitCode}: {redactedErr}".TrimEnd(':', ' '));
            }

            var zipPath = FindPackagedSolutionZip(solutionDir, configuration, packageType);
            return (true, 0, zipPath, string.Empty);
        }

        private async Task<PcfProcessResult> RunLoggedProcessAsync(
            ProcessStartInfo startInfo,
            List<string> logs,
            CancellationToken cancellationToken)
        {
            logs.Add($"> {FormatCommandForPreview(startInfo.FileName, startInfo.ArgumentList)}");
            var result = await _processRunner.RunAsync(startInfo, cancellationToken);
            if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                logs.Add(RedactSecrets(result.StandardOutput));
            }
            if (!string.IsNullOrWhiteSpace(result.StandardError))
            {
                logs.Add(RedactSecrets(result.StandardError));
            }
            return result;
        }

        internal static ProcessStartInfo CreateStartInfo(string fileName, string workingDirectory, params string[] arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            if (!string.IsNullOrWhiteSpace(workingDirectory))
            {
                startInfo.WorkingDirectory = workingDirectory;
            }

            if (arguments != null)
            {
                foreach (var arg in arguments)
                {
                    startInfo.ArgumentList.Add(arg);
                }
            }

            return startInfo;
        }

        private static List<string> BuildPlannedBuildCommands(PcfProjectValidationResult validation, string configuration)
        {
            var planned = new List<string>();
            if (validation.HasLockfile)
            {
                planned.Add(FormatCommandForPreview("npm", new[] { "ci" }));
            }

            var buildArgs = configuration.Equals("Release", StringComparison.OrdinalIgnoreCase)
                ? new[] { "run", "build", "--", "--buildMode", "release" }
                : new[] { "run", "build" };
            planned.Add(FormatCommandForPreview("npm", buildArgs));
            return planned;
        }

        private static string[] BuildSolutionImportArgs(string zipPath, string environmentUrl)
        {
            var args = new List<string> { "solution", "import", "--path", zipPath };
            if (!string.IsNullOrWhiteSpace(environmentUrl))
            {
                args.Add("--environment");
                args.Add(environmentUrl.Trim());
            }
            return args.ToArray();
        }

        private static string ResolveSolutionDirectory(PcfTaskOptions options, string projectDirectory)
        {
            if (!string.IsNullOrWhiteSpace(options.SolutionPath) && !IsExplicitZipFile(options.SolutionPath))
            {
                return Path.GetFullPath(options.SolutionPath);
            }

            if (!string.IsNullOrWhiteSpace(options.OutputPath))
            {
                return Path.GetFullPath(options.OutputPath);
            }

            return Path.Combine(projectDirectory, "Solutions");
        }

        private static bool IsExplicitZipFile(string path) =>
            !string.IsNullOrWhiteSpace(path) &&
            path.Trim().EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        private static string ResolvePlannedZipPath(PcfTaskOptions options, string solutionDir, string configuration)
        {
            if (IsExplicitZipFile(options.SolutionPath))
            {
                return Path.GetFullPath(options.SolutionPath);
            }
            return Path.Combine(solutionDir, "bin", configuration, "solution.zip");
        }

        private static string FindPackagedSolutionZip(string solutionDir, string configuration, string packageType)
        {
            var binConfigDir = Path.Combine(solutionDir, "bin", configuration);
            if (Directory.Exists(binConfigDir))
            {
                var zips = Directory.GetFiles(binConfigDir, "*.zip");
                if (zips.Length > 0)
                {
                    if (string.Equals(packageType, "Managed", StringComparison.OrdinalIgnoreCase))
                    {
                        var managed = zips.FirstOrDefault(z => z.EndsWith("_managed.zip", StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrEmpty(managed)) return managed;
                    }
                    return zips.OrderBy(z => z, StringComparer.OrdinalIgnoreCase).First();
                }
            }

            return Path.Combine(binConfigDir, "solution.zip");
        }

        private static string NormalizeConfiguration(string configuration)
        {
            if (string.IsNullOrWhiteSpace(configuration)) return "Release";
            var trimmed = configuration.Trim();
            if (trimmed.Equals("Debug", StringComparison.OrdinalIgnoreCase)) return "Debug";
            if (trimmed.Equals("Release", StringComparison.OrdinalIgnoreCase)) return "Release";
            return null;
        }

        private static string FormatCommandForPreview(string fileName, IEnumerable<string> args)
        {
            var sb = new StringBuilder(fileName);
            foreach (var arg in args)
            {
                sb.Append(' ');
                if (arg.Contains(' ') || arg.Contains('\t'))
                {
                    sb.Append('"').Append(arg.Replace("\"", "\\\"")).Append('"');
                }
                else
                {
                    sb.Append(arg);
                }
            }
            return sb.ToString();
        }

        private static PcfTaskResult ValidationFailure(string action, string message, bool isDryRun) =>
            new()
            {
                Success = false,
                ExitCode = ExitCodes.ValidationError,
                Action = action,
                IsDryRun = isDryRun,
                Message = message
            };

        private static PcfTaskResult ToolchainFailure(string action, string message, PcfManifestMetadata manifest, List<string> logs) =>
            new()
            {
                Success = false,
                ExitCode = ExitCodes.ConfigurationError,
                Action = action,
                BlockedReason = "MissingToolchain",
                Message = message,
                ControlName = manifest?.ControlFullName ?? string.Empty,
                ControlVersion = manifest?.Version ?? string.Empty,
                Manifest = manifest,
                Logs = logs
            };
    }
}
