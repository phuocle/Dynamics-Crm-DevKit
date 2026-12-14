using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Templates
{
    /// <summary>
    /// Test-only throttle and local-cache runner for tests that shell out to
    /// 'dotnet build' or 'dotnet test' on a scaffolded project. Using the
    /// machine's local NuGet global-packages cache first (-p:RestoreSources)
    /// avoids redundant nuget.org round-trips on every temp directory while
    /// falling back to online restore if a package is not yet cached. Passing
    /// -m:1 keeps each child build single-node so up to half the CPU cores can
    /// build in parallel without oversubscribing MSBuild/Roslyn.
    /// </summary>
    internal static class TemplateBuildGate
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(Math.Max(2, Environment.ProcessorCount / 3));
        private static readonly Lazy<string> LocalPackagesSource = new Lazy<string>(ResolveLocalPackagesSource, LazyThreadSafetyMode.ExecutionAndPublication);

        public static IDisposable Enter()
        {
            Gate.Wait();
            return new Releaser();
        }

        public static (int ExitCode, string Output) DotnetBuild(string projectPath)
        {
            using var buildGate = Enter();
            var localSource = LocalPackagesSource.Value;
            if (!string.IsNullOrEmpty(localSource))
            {
                var localResult = RunDotnet("build", projectPath, "--nologo", "--verbosity", "quiet",
                    "-p:NuGetAudit=false", $"-p:RestoreSources={localSource}", "-p:RestoreFallbackFolders=", "-m:1");
                if (localResult.ExitCode == 0 || !NeedsOnlineRestore(localResult.Output))
                {
                    return localResult;
                }
            }

            return RunDotnet("build", projectPath, "--nologo", "--verbosity", "quiet", "-p:NuGetAudit=false", "-m:1");
        }

        public static async Task<(int ExitCode, string Output)> DotnetTestAsync(string workingDirectory, string projectFile, string trxName, TimeSpan timeout)
        {
            using var buildGate = Enter();
            var localSource = LocalPackagesSource.Value;
            if (!string.IsNullOrEmpty(localSource))
            {
                var localResult = await RunDotnetAsync(
                    workingDirectory,
                    new[] { "test", projectFile, "--nologo", "-p:NuGetAudit=false", $"-p:RestoreSources={localSource}", "-p:RestoreFallbackFolders=", "-m:1", "--logger", $"trx;LogFileName={trxName}" },
                    timeout).ConfigureAwait(false);
                if (localResult.ExitCode == 0 || !NeedsOnlineRestore(localResult.Output))
                {
                    return localResult;
                }
            }

            return await RunDotnetAsync(
                workingDirectory,
                new[] { "test", projectFile, "--nologo", "-p:NuGetAudit=false", "-m:1", "--logger", $"trx;LogFileName={trxName}" },
                timeout).ConfigureAwait(false);
        }

        private static bool NeedsOnlineRestore(string output)
        {
            if (string.IsNullOrEmpty(output)) return false;
            return output.Contains("NU1101", StringComparison.OrdinalIgnoreCase)
                || output.Contains("NU1102", StringComparison.OrdinalIgnoreCase)
                || output.Contains("NU1103", StringComparison.OrdinalIgnoreCase);
        }

        private static (int ExitCode, string Output) RunDotnet(params string[] arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            // A trailing backslash in the global packages path can escape a manually quoted argument.
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo);
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            var output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
            process.WaitForExit();
            return (process.ExitCode, output);
        }

        private static async Task<(int ExitCode, string Output)> RunDotnetAsync(string workingDirectory, string[] arguments, TimeSpan timeout)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start);
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout);
            try { await process.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync().ConfigureAwait(false); throw; }
            return (process.ExitCode, (await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false)));
        }

        private static string ResolveLocalPackagesSource()
        {
            var env = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
            if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
            {
                return env.Trim();
            }

            try
            {
                var (exitCode, output) = RunDotnet("nuget", "locals", "global-packages", "--list");
                if (exitCode == 0 && !string.IsNullOrWhiteSpace(output))
                {
                    var idx = output.IndexOf(':');
                    if (idx >= 0)
                    {
                        var path = output.Substring(idx + 1).Trim();
                        if (Directory.Exists(path)) return path;
                    }
                }
            }
            catch
            {
                // Fall back to default path below.
            }

            var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
            return Directory.Exists(fallback) ? fallback : null;
        }

        private sealed class Releaser : IDisposable
        {
            private int _released;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _released, 1) == 0) Gate.Release();
            }
        }
    }
}
