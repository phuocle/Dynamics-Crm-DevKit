using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DynamicsCrm.DevKit.Cli.UnitTests;

/// <summary>
/// Static Policy Gate for the fast CLI unit test suite.
/// Keeps DynamicsCrm.DevKit.Cli.UnitTests fast and parallel-friendly by
/// preventing slow APIs and new [DoNotParallelize] classes from creeping in.
/// Slow, subprocess, Roslyn-compilation, sleep/delay, or sequential tests
/// belong in DynamicsCrm.DevKit.Cli.UnitTests.Slow.
/// </summary>
[TestClass]
public sealed class FastSuitePolicyGateTests
{
    // Baseline count of files with [DoNotParallelize] in DynamicsCrm.DevKit.Cli.UnitTests
    // after splitting slow tests into DynamicsCrm.DevKit.Cli.UnitTests.Slow.
    // Lower this number as existing tests are made parallel-safe or moved to .Slow;
    // never raise it.
    private const int MaxDoNotParallelizeFilesBaseline = 83;

    private static readonly (string Name, Regex Pattern)[] ForbiddenSlowApis =
    [
        ("Process.Start", new Regex(@"\bProcess\.Start\b", RegexOptions.Compiled)),
        ("Thread.Sleep", new Regex(@"\bThread\.Sleep\b", RegexOptions.Compiled)),
        ("Task.Delay", new Regex(@"\bTask\.Delay\b", RegexOptions.Compiled)),
        ("TcpListener", new Regex(@"\bTcpListener\b", RegexOptions.Compiled)),
        ("CSharpCompilation", new Regex(@"\bCSharpCompilation\b", RegexOptions.Compiled)),
    ];

    private static readonly Lazy<IReadOnlyList<(string RelPath, string Content)>> SourceFilesCache = new(LoadFastTestSourceFiles);

    private static string LocateFastTestProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "DynamicsCrm.DevKit.Cli.UnitTests.csproj");
            if (File.Exists(candidate)) return dir.FullName;

            var nested = Path.Combine(dir.FullName, "DynamicsCrm.DevKit.Cli.UnitTests", "DynamicsCrm.DevKit.Cli.UnitTests.csproj");
            if (File.Exists(nested)) return Path.GetDirectoryName(nested)!;

            dir = dir.Parent;
        }

        Assert.Fail($"Could not locate DynamicsCrm.DevKit.Cli.UnitTests.csproj starting from '{AppContext.BaseDirectory}'.");
        return string.Empty;
    }

    private static IReadOnlyList<(string RelPath, string Content)> LoadFastTestSourceFiles()
    {
        var projectRoot = LocateFastTestProjectRoot();
        var paths = Directory.EnumerateFiles(projectRoot, "*.cs", SearchOption.AllDirectories)
            .Select(file => (FullPath: file, RelPath: Path.GetRelativePath(projectRoot, file)))
            .Where(x =>
                !x.RelPath.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !x.RelPath.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !x.RelPath.StartsWith("TestResults" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !x.RelPath.StartsWith("Lib" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !x.RelPath.Equals("FastSuitePolicyGateTests.cs", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var results = new List<(string RelPath, string Content)>(paths.Length);
        foreach (var item in paths)
        {
            results.Add((item.RelPath, File.ReadAllText(item.FullPath)));
        }
        return results;
    }

    [TestMethod]
    public void FastSuite_MustNotUseForbiddenSlowApis()
    {
        var violations = new List<string>();

        foreach (var (rel, content) in SourceFilesCache.Value)
        {
            foreach (var (name, regex) in ForbiddenSlowApis)
            {
                if (regex.IsMatch(content))
                {
                    violations.Add($"{rel} uses '{name}'");
                }
            }
        }

        Assert.AreEqual(
            0,
            violations.Count,
            "Forbidden slow APIs found in DynamicsCrm.DevKit.Cli.UnitTests. " +
            "Move these tests to DynamicsCrm.DevKit.Cli.UnitTests.Slow (namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.*):\n  - " +
            string.Join("\n  - ", violations));
    }

    [TestMethod]
    public void FastSuite_DoNotParallelizeFileCount_MustNotExceedBaseline()
    {
        var dnpFiles = new List<string>();

        foreach (var (rel, content) in SourceFilesCache.Value)
        {
            if (content.Contains("[DoNotParallelize]", StringComparison.Ordinal) ||
                content.Contains("DoNotParallelize]", StringComparison.Ordinal) ||
                content.Contains("[DoNotParallelize,", StringComparison.Ordinal))
            {
                dnpFiles.Add(rel);
            }
        }

        Assert.IsTrue(
            dnpFiles.Count <= MaxDoNotParallelizeFilesBaseline,
            $"DynamicsCrm.DevKit.Cli.UnitTests has {dnpFiles.Count} files with [DoNotParallelize], exceeding baseline ({MaxDoNotParallelizeFilesBaseline}). " +
            "Do not add new [DoNotParallelize] tests to the fast suite: either make the test parallel-safe or move it to DynamicsCrm.DevKit.Cli.UnitTests.Slow.");
    }
}
