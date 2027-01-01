using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Templates
{
    /// <summary>
    /// Test-only throttle and local-cache runner for tests that shell out to
    /// 'dotnet build', 'dotnet pack', or 'dotnet test' on a scaffolded project.
    /// Uses MSBuild Server reuse plus RestoreFallbackFolders against the local
    /// NuGet global-packages folder (with a tiny junctioned feed for floating
    /// wildcard package versions such as 1.0.* and 2.*) so restore avoids both
    /// nuget.org round-trips and full 400+ folder local-feed scans.
    /// </summary>
    internal static class TemplateBuildGate
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount / 4, 2, 4));
        private static readonly Lazy<LocalNuGetCache> LocalCache = new Lazy<LocalNuGetCache>(InitializeLocalCache, LazyThreadSafetyMode.ExecutionAndPublication);

        public static IDisposable Enter()
        {
            Gate.Wait();
            return new Releaser();
        }

        public static (int ExitCode, string Output) DotnetBuild(string projectPath, bool noRestore = false)
        {
            using var buildGate = Enter();
            if (noRestore)
            {
                return RunDotnet("build", projectPath, "--no-restore", "--nologo", "--verbosity", "quiet", "-p:NuGetAudit=false", "-m:1");
            }

            var cache = LocalCache.Value;
            if (!string.IsNullOrEmpty(cache.GlobalPackagesPath))
            {
                var args = new List<string>
                {
                    "build",
                    projectPath,
                    "--nologo",
                    "--verbosity",
                    "quiet",
                    "-p:NuGetAudit=false"
                };
                AddLocalRestoreArgs(args, cache);
                args.Add("-m:1");
                var localResult = RunDotnet(args.ToArray());
                if (localResult.ExitCode == 0 || !NeedsOnlineRestore(localResult.Output))
                {
                    return localResult;
                }
            }

            var onlineArgs = new List<string>
            {
                "build",
                projectPath,
                "--nologo",
                "--verbosity",
                "quiet",
                "-p:NuGetAudit=false"
            };
            if (!string.IsNullOrEmpty(cache.LocalPublishedFeedPath))
            {
                onlineArgs.Add($"-p:RestoreSources={cache.LocalPublishedFeedPath};https://api.nuget.org/v3/index.json");
            }
            onlineArgs.Add("-m:1");
            return RunDotnet(onlineArgs.ToArray());
        }

        public static (int ExitCode, string Output) DotnetPack(params string[] packArguments)
        {
            using var buildGate = Enter();
            var args = new string[packArguments.Length + 2];
            args[0] = "pack";
            Array.Copy(packArguments, 0, args, 1, packArguments.Length);
            args[args.Length - 1] = "-m:1";
            return RunDotnet(args);
        }

        public static async Task<(int ExitCode, string Output)> DotnetTestAsync(string workingDirectory, string projectFile, string trxName, TimeSpan timeout)
        {
            using var buildGate = Enter();
            var cache = LocalCache.Value;
            if (!string.IsNullOrEmpty(cache.GlobalPackagesPath))
            {
                var args = new List<string>
                {
                    "test",
                    projectFile,
                    "--nologo",
                    "-p:NuGetAudit=false"
                };
                AddLocalRestoreArgs(args, cache);
                args.Add("-m:1");
                args.Add("--logger");
                args.Add($"trx;LogFileName={trxName}");

                var localResult = await RunDotnetAsync(workingDirectory, args.ToArray(), timeout).ConfigureAwait(false);
                if (localResult.ExitCode == 0 || !NeedsOnlineRestore(localResult.Output))
                {
                    return localResult;
                }
            }

            var onlineArgs = new List<string>
            {
                "test",
                projectFile,
                "--nologo",
                "-p:NuGetAudit=false"
            };
            if (!string.IsNullOrEmpty(cache.LocalPublishedFeedPath))
            {
                onlineArgs.Add($"-p:RestoreSources={cache.LocalPublishedFeedPath};https://api.nuget.org/v3/index.json");
            }
            onlineArgs.Add("-m:1");
            onlineArgs.Add("--logger");
            onlineArgs.Add($"trx;LogFileName={trxName}");
            return await RunDotnetAsync(workingDirectory, onlineArgs.ToArray(), timeout).ConfigureAwait(false);
        }

        private static void AddLocalRestoreArgs(List<string> args, LocalNuGetCache cache)
        {
            var primarySource = !string.IsNullOrEmpty(cache.FloatingFeedPath)
                ? cache.FloatingFeedPath
                : cache.GlobalPackagesPath;
            var sources = !string.IsNullOrEmpty(cache.LocalPublishedFeedPath)
                ? $"{cache.LocalPublishedFeedPath};{primarySource}"
                : primarySource;

            args.Add($"-p:RestoreSources={sources}");
            args.Add(!string.IsNullOrEmpty(cache.FloatingFeedPath)
                ? $"-p:RestoreFallbackFolders={cache.GlobalPackagesPath}"
                : "-p:RestoreFallbackFolders=");
        }

        private static bool NeedsOnlineRestore(string output)
        {
            if (string.IsNullOrEmpty(output)) return false;
            return output.Contains("NU1101", StringComparison.OrdinalIgnoreCase)
                || output.Contains("NU1102", StringComparison.OrdinalIgnoreCase)
                || output.Contains("NU1103", StringComparison.OrdinalIgnoreCase);
        }

        private static void ConfigureDotnetEnvironment(ProcessStartInfo startInfo)
        {
            startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            startInfo.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
            startInfo.Environment["DOTNET_NOLOGO"] = "1";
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
            ConfigureDotnetEnvironment(startInfo);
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
            ConfigureDotnetEnvironment(start);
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

        private static LocalNuGetCache InitializeLocalCache()
        {
            var localPublishedFeed = ResolveLocalPublishedFeed();
            var globalPackages = ResolveLocalPackagesSource();
            if (string.IsNullOrEmpty(globalPackages) || !Directory.Exists(globalPackages))
            {
                return new LocalNuGetCache(null, null, localPublishedFeed);
            }

            var floatingFeed = TryCreateFloatingPackageFeed(globalPackages);
            return new LocalNuGetCache(globalPackages, floatingFeed, localPublishedFeed);
        }

        private static string ResolveLocalPublishedFeed()
        {
            try
            {
                var version = DynamicsCrm.DevKit.Shared.Const.Version;
                if (string.IsNullOrWhiteSpace(version)) return null;

                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                while (dir != null)
                {
                    var candidate = Path.Combine(dir.FullName, "Published", version);
                    if (Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                    dir = dir.Parent;
                }
            }
            catch
            {
                // Optional local feed for unreleased DevKit package versions.
            }
            return null;
        }

        private static string TryCreateFloatingPackageFeed(string globalPackages)
        {
            try
            {
                var candidates = new List<string>();
                foreach (var dir in Directory.EnumerateDirectories(globalPackages))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith("microsoft.netframework.referenceassemblies", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("fakexrmeasy", StringComparison.OrdinalIgnoreCase))
                    {
                        candidates.Add(dir);
                    }
                }

                if (candidates.Count == 0) return null;

                var feedDir = Path.Combine(Path.GetTempPath(), $"devkit-ut-minifeed-{Environment.ProcessId}-{Guid.NewGuid():N}");
                Directory.CreateDirectory(feedDir);
                var links = new List<string>(candidates.Count);

                if (OperatingSystem.IsWindows())
                {
                    var cmdBuilder = new StringBuilder();
                    foreach (var target in candidates)
                    {
                        var link = Path.Combine(feedDir, Path.GetFileName(target));
                        if (cmdBuilder.Length > 0) cmdBuilder.Append(" & ");
                        cmdBuilder.Append($"mklink /J \"{link}\" \"{target}\" >nul");
                        links.Add(link);
                    }

                    using var proc = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + cmdBuilder)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    });
                    proc?.WaitForExit(5000);
                    if (proc == null || proc.ExitCode != 0)
                    {
                        SafeRemoveJunctionFeed(feedDir, links);
                        return null;
                    }
                }
                else
                {
                    foreach (var target in candidates)
                    {
                        var link = Path.Combine(feedDir, Path.GetFileName(target));
                        Directory.CreateSymbolicLink(link, target);
                        links.Add(link);
                    }
                }

                AppDomain.CurrentDomain.ProcessExit += (_, _) => SafeRemoveJunctionFeed(feedDir, links);
                return feedDir;
            }
            catch
            {
                return null;
            }
        }

        private static void SafeRemoveJunctionFeed(string feedDir, List<string> links)
        {
            foreach (var link in links)
            {
                try { if (Directory.Exists(link)) Directory.Delete(link, recursive: false); } catch { }
            }
            try { if (Directory.Exists(feedDir)) Directory.Delete(feedDir, recursive: false); } catch { }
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

        private readonly struct LocalNuGetCache
        {
            public LocalNuGetCache(string globalPackagesPath, string floatingFeedPath, string localPublishedFeedPath)
            {
                GlobalPackagesPath = globalPackagesPath;
                FloatingFeedPath = floatingFeedPath;
                LocalPublishedFeedPath = localPublishedFeedPath;
            }

            public string GlobalPackagesPath { get; }
            public string FloatingFeedPath { get; }
            public string LocalPublishedFeedPath { get; }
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
