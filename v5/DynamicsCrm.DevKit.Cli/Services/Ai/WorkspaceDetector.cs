#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Services.Ai
{
    public sealed class DetectedServerProject
    {
        public string Name { get; init; } = "";
        public string RelativeFolder { get; init; } = "";
        public string CsprojRelativePath { get; init; } = "";
        public string BinDebugRelativePath { get; init; } = "";
        public bool IsDependentAssembly { get; init; }
        public bool HasDeployDebugBat { get; init; }
        public bool HasDeployDebugOnlyBat { get; init; }
    }

    public sealed class DetectedWebResourceProject
    {
        public string RelativeFolder { get; init; } = "";
        public bool HasDeployDebugBat { get; init; }
        public bool HasEntitiesFolder { get; init; }
        public bool HasDevKitJs { get; init; }
        public bool UsesMergedBundles { get; init; }
        public string? GenAndMergeScriptRelativePath { get; init; }
    }

    public sealed class DetectedSolutionPackagerProject
    {
        public string RelativeFolder { get; init; } = "";
        public bool HasExtractBothBat { get; init; }
        public bool HasPackBothBat { get; init; }
    }

    public sealed class DetectedCSharpTestProject
    {
        public string Name { get; init; } = "";
        public string CsprojRelativePath { get; init; } = "";
        public string RelativeFolder { get; init; } = "";
        public bool IsDataverseTest { get; init; }
    }

    public sealed class DetectedJsTestProject
    {
        public string RelativeFolder { get; init; } = "";
        public bool HasTestCovScript { get; init; }
        public bool HasTestScript { get; init; }
    }

    public sealed class DetectedPcfProject
    {
        public string Name { get; init; } = "";
        public string RelativeFolder { get; init; } = "";
        public bool HasTestScript { get; init; }
        public bool HasLintScript { get; init; }
    }

    public sealed class DetectedWorkspace
    {
        public string RootDirectory { get; init; } = "";
        public string? CliJsonRelativePath { get; init; }
        public string? SolutionUniqueName { get; init; }
        public string? PublisherPrefix { get; init; }
        public IReadOnlyList<string> ServerProfiles { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> WebResourceProfiles { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> SolutionPackagerProfiles { get; init; } = Array.Empty<string>();
        public IReadOnlyList<DetectedServerProject> ServerProjects { get; init; } = Array.Empty<DetectedServerProject>();
        public DetectedWebResourceProject? WebResourceProject { get; init; }
        public DetectedSolutionPackagerProject? SolutionPackagerProject { get; init; }
        public IReadOnlyList<DetectedCSharpTestProject> CSharpTestProjects { get; init; } = Array.Empty<DetectedCSharpTestProject>();
        public IReadOnlyList<DetectedJsTestProject> JsTestProjects { get; init; } = Array.Empty<DetectedJsTestProject>();
        public IReadOnlyList<DetectedPcfProject> PcfProjects { get; init; } = Array.Empty<DetectedPcfProject>();
        public string DocsRelativeFolder { get; init; } = "Documents";
        public bool DocsFolderExisted { get; init; }
        public bool HasGitIgnore { get; init; }
        public bool EnvIgnoredInGitIgnore { get; init; }
        public bool HasSharedProject { get; init; }
    }

    /// <summary>
    /// Scans a target repository root to auto-detect DevKit CLI JSON profiles,
    /// Server projects, WebResource project, SolutionPackager folder, unit test
    /// projects (C#, JS, PCF), and docs output folder. Never reads <c>.env</c>.
    /// </summary>
    internal static class WorkspaceDetector
    {
        private static readonly HashSet<string> ExcludedDirNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", ".vscode", ".idea", ".agents", ".claude", ".codex", ".zcode", ".devkit",
            "bin", "obj", "node_modules", "packages", "Published", "TestResults", "coverage", "dist", "out"
        };

        private static readonly JsonDocumentOptions LenientJsonOptions = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        internal static DetectedWorkspace Detect(string rootDirectory, string? explicitSolution = null, string? explicitPrefix = null)
        {
            var root = Path.GetFullPath(string.IsNullOrWhiteSpace(rootDirectory) ? "." : rootDirectory);

            var allDirs = EnumerateWorkspaceDirectories(root);
            var cliJsonPath = FindCliJson(root, allDirs);
            var cliJsonInfo = ParseCliJson(root, cliJsonPath);

            var pcfProjects = DetectPcfProjects(root, allDirs);
            var pcfDirSet = pcfProjects.Select(p => NormalizeRel(p.RelativeFolder)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var (serverProjects, csharpTests, hasShared) = DetectCsprojProjects(root, allDirs, cliJsonInfo);
            var webResourceProject = DetectWebResourceProject(root, allDirs, cliJsonInfo);
            var solutionPackagerProject = DetectSolutionPackagerProject(root, allDirs, cliJsonInfo);
            var jsTests = DetectJsTestProjects(root, allDirs, pcfDirSet);
            var (docsFolder, docsExisted) = DetectDocsFolder(root);
            var (hasGitIgnore, envIgnored) = InspectGitIgnore(root);

            var resolvedSolution = !string.IsNullOrWhiteSpace(explicitSolution)
                ? explicitSolution.Trim()
                : cliJsonInfo.SolutionUniqueName;

            var resolvedPrefix = !string.IsNullOrWhiteSpace(explicitPrefix)
                ? explicitPrefix.Trim()
                : InferPublisherPrefix(resolvedSolution);

            return new DetectedWorkspace
            {
                RootDirectory = root,
                CliJsonRelativePath = cliJsonPath != null ? ToRelativeUnixPath(root, cliJsonPath) : null,
                SolutionUniqueName = resolvedSolution,
                PublisherPrefix = resolvedPrefix,
                ServerProfiles = cliJsonInfo.ServerProfiles,
                WebResourceProfiles = cliJsonInfo.WebResourceProfiles,
                SolutionPackagerProfiles = cliJsonInfo.SolutionPackagerProfiles,
                ServerProjects = serverProjects,
                WebResourceProject = webResourceProject,
                SolutionPackagerProject = solutionPackagerProject,
                CSharpTestProjects = csharpTests,
                JsTestProjects = jsTests,
                PcfProjects = pcfProjects,
                DocsRelativeFolder = docsFolder,
                DocsFolderExisted = docsExisted,
                HasGitIgnore = hasGitIgnore,
                EnvIgnoredInGitIgnore = envIgnored,
                HasSharedProject = hasShared
            };
        }

        internal static string? InferPublisherPrefix(string? solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(solutionUniqueName)) return null;
            var trimmed = solutionUniqueName.Trim();
            var underscoreIdx = trimmed.IndexOf('_');
            if (underscoreIdx > 0)
                return trimmed[..underscoreIdx].ToLowerInvariant();
            return null;
        }

        private static List<string> EnumerateWorkspaceDirectories(string root)
        {
            var result = new List<string>();
            if (!Directory.Exists(root)) return result;

            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((root, 0));

            while (stack.Count > 0)
            {
                var (current, depth) = stack.Pop();
                result.Add(current);
                if (depth >= 4) continue;

                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(current))
                    {
                        var name = Path.GetFileName(sub);
                        if (string.IsNullOrEmpty(name) || ExcludedDirNames.Contains(name))
                            continue;
                        stack.Push((sub, depth + 1));
                    }
                }
                catch
                {
                    // Skip unreadable directories safely.
                }
            }

            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        private static string? FindCliJson(string root, List<string> allDirs)
        {
            var rootCandidate = Path.Combine(root, "DynamicsCrm.DevKit.Cli.json");
            if (File.Exists(rootCandidate)) return rootCandidate;

            foreach (var dir in allDirs)
            {
                var candidate = Path.Combine(dir, "DynamicsCrm.DevKit.Cli.json");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private sealed class CliJsonInfo
        {
            public string? SolutionUniqueName { get; set; }
            public List<string> ServerProfiles { get; } = [];
            public List<string> WebResourceProfiles { get; } = [];
            public List<string> SolutionPackagerProfiles { get; } = [];
            public bool MergedBundlesHint { get; set; }
            public List<string> ServerFoldersFromJson { get; } = [];
            public List<string> WebResourceRootFolders { get; } = [];
            public List<string> SolutionPackagerFolders { get; } = [];
            public bool HasNupkgServer { get; set; }
        }

        private static CliJsonInfo ParseCliJson(string root, string? cliJsonPath)
        {
            var info = new CliJsonInfo();
            if (cliJsonPath == null || !File.Exists(cliJsonPath)) return info;

            try
            {
                var text = File.ReadAllText(cliJsonPath);
                var node = JsonNode.Parse(text, documentOptions: LenientJsonOptions) as JsonObject;
                if (node == null) return info;

                var cliDir = Path.GetDirectoryName(cliJsonPath) ?? root;

                void ReadProfileArray(string sectionKey, List<string> targetProfiles, Action<JsonObject>? inspect = null)
                {
                    if (!TryGetPropertyIgnoreCase(node, sectionKey, out var sectionNode) || sectionNode is not JsonArray arr)
                        return;

                    foreach (var item in arr.OfType<JsonObject>())
                    {
                        var profile = GetStringIgnoreCase(item, "profile");
                        if (!string.IsNullOrWhiteSpace(profile) && !targetProfiles.Contains(profile, StringComparer.OrdinalIgnoreCase))
                            targetProfiles.Add(profile);

                        var sol = GetStringIgnoreCase(item, "solution");
                        if (string.IsNullOrWhiteSpace(info.SolutionUniqueName) && !string.IsNullOrWhiteSpace(sol) && !IsPlaceholderValue(sol))
                            info.SolutionUniqueName = sol.Trim();

                        inspect?.Invoke(item);
                    }
                }

                ReadProfileArray("servers", info.ServerProfiles, item =>
                {
                    var folder = GetStringIgnoreCase(item, "folder");
                    if (!string.IsNullOrWhiteSpace(folder)) info.ServerFoldersFromJson.Add(folder);
                    if (ArrayContainsPattern(item, "includefiles", ".nupkg")) info.HasNupkgServer = true;
                });
                ReadProfileArray("plugins", info.ServerProfiles, item =>
                {
                    var folder = GetStringIgnoreCase(item, "folder");
                    if (!string.IsNullOrWhiteSpace(folder)) info.ServerFoldersFromJson.Add(folder);
                });
                ReadProfileArray("workflows", info.ServerProfiles);
                ReadProfileArray("dataproviders", info.ServerProfiles);

                ReadProfileArray("webresources", info.WebResourceProfiles, item =>
                {
                    var rootFolder = GetStringIgnoreCase(item, "rootfolder");
                    if (!string.IsNullOrWhiteSpace(rootFolder))
                        info.WebResourceRootFolders.Add(Path.GetFullPath(Path.Combine(cliDir, rootFolder)));

                    if (ArrayContainsPattern(item, "includefiles", ".min.js") ||
                        ArrayContainsPattern(item, "includefiles", "bundle") ||
                        ArrayContainsPattern(item, "excludefiles", ".form.js"))
                    {
                        info.MergedBundlesHint = true;
                    }
                });

                ReadProfileArray("solutionpackagers", info.SolutionPackagerProfiles, item =>
                {
                    var folder = GetStringIgnoreCase(item, "folder");
                    if (!string.IsNullOrWhiteSpace(folder)) info.SolutionPackagerFolders.Add(folder);
                });
            }
            catch
            {
                // Non-fatal: malformed JSON simply falls back to filesystem detection.
            }

            return info;
        }

        private static (List<DetectedServerProject> Servers, List<DetectedCSharpTestProject> Tests, bool HasShared) DetectCsprojProjects(
            string root,
            List<string> allDirs,
            CliJsonInfo cliJsonInfo)
        {
            var servers = new List<DetectedServerProject>();
            var tests = new List<DetectedCSharpTestProject>();
            var hasShared = false;

            foreach (var dir in allDirs)
            {
                if (Directory.EnumerateFiles(dir, "*.shproj").Any())
                    hasShared = true;

                foreach (var csproj in Directory.EnumerateFiles(dir, "*.csproj"))
                {
                    var projectName = Path.GetFileNameWithoutExtension(csproj);
                    var relFolder = ToRelativeUnixPath(root, dir);
                    var relCsproj = ToRelativeUnixPath(root, csproj);

                    string content;
                    try { content = File.ReadAllText(csproj); }
                    catch { continue; }

                    var isTest =
                        projectName.Contains("Test", StringComparison.OrdinalIgnoreCase) ||
                        content.Contains("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase) ||
                        content.Contains("MSTest.TestFramework", StringComparison.OrdinalIgnoreCase) ||
                        content.Contains("FakeXrmEasy", StringComparison.OrdinalIgnoreCase) ||
                        content.Contains("xunit", StringComparison.OrdinalIgnoreCase) ||
                        content.Contains("NUnit", StringComparison.OrdinalIgnoreCase);

                    if (isTest)
                    {
                        var isDataverseTest =
                            projectName.Contains("DataverseTest", StringComparison.OrdinalIgnoreCase) ||
                            content.Contains("FakeXrmEasy", StringComparison.OrdinalIgnoreCase) ||
                            content.Contains("DynamicsCrm.DevKit", StringComparison.OrdinalIgnoreCase);

                        tests.Add(new DetectedCSharpTestProject
                        {
                            Name = projectName,
                            CsprojRelativePath = relCsproj,
                            RelativeFolder = relFolder,
                            IsDataverseTest = isDataverseTest
                        });
                        continue;
                    }

                    var hasDeployDebugBat = File.Exists(Path.Combine(dir, "deploy.debug.bat"));
                    var hasDeployDebugOnlyBat = File.Exists(Path.Combine(dir, "deploy.debug.only.bat"));

                    // Avoid misclassifying a WebResource folder that also happens to have a .csproj
                    var looksLikeWebResource =
                        Directory.Exists(Path.Combine(dir, "entities")) ||
                        File.Exists(Path.Combine(dir, "lib", "devkit.js"));
                    if (looksLikeWebResource)
                        continue;

                    var referencesDevKitOrCrm =
                        content.Contains("DynamicsCrm.DevKit", StringComparison.OrdinalIgnoreCase) ||
                        content.Contains("Microsoft.CrmSdk.CoreAssemblies", StringComparison.OrdinalIgnoreCase) ||
                        content.Contains("Microsoft.PowerPlatform.Dataverse", StringComparison.OrdinalIgnoreCase);

                    var hasRegistrationAttr = !referencesDevKitOrCrm && !hasDeployDebugBat && DirectoryHasCrmPluginRegistration(dir);

                    if (hasDeployDebugBat || hasDeployDebugOnlyBat || referencesDevKitOrCrm || hasRegistrationAttr)
                    {
                        var isDependentAssembly =
                            content.Contains("GeneratePackageOnBuild", StringComparison.OrdinalIgnoreCase) ||
                            content.Contains("PowerApps.MSBuild.Plugin", StringComparison.OrdinalIgnoreCase) ||
                            content.Contains("<PackageId>", StringComparison.OrdinalIgnoreCase) ||
                            (cliJsonInfo.HasNupkgServer && hasDeployDebugBat);

                        var binDebug = string.IsNullOrEmpty(relFolder) || relFolder == "."
                            ? "bin/Debug"
                            : $"{relFolder}/bin/Debug";

                        servers.Add(new DetectedServerProject
                        {
                            Name = projectName,
                            RelativeFolder = relFolder,
                            CsprojRelativePath = relCsproj,
                            BinDebugRelativePath = binDebug,
                            IsDependentAssembly = isDependentAssembly,
                            HasDeployDebugBat = hasDeployDebugBat,
                            HasDeployDebugOnlyBat = hasDeployDebugOnlyBat
                        });
                    }
                }
            }

            servers.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativeFolder, b.RelativeFolder));
            tests.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativeFolder, b.RelativeFolder));
            return (servers, tests, hasShared);
        }

        private static bool DirectoryHasCrmPluginRegistration(string dir)
        {
            try
            {
                var checkedCount = 0;
                foreach (var cs in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
                {
                    if (cs.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                        cs.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (File.ReadAllText(cs).Contains("[CrmPluginRegistration", StringComparison.Ordinal))
                        return true;

                    if (++checkedCount >= 40) break;
                }
            }
            catch
            {
                // Ignore read failures.
            }
            return false;
        }

        private static DetectedWebResourceProject? DetectWebResourceProject(
            string root,
            List<string> allDirs,
            CliJsonInfo cliJsonInfo)
        {
            string? bestDir = null;
            var bestScore = 0;

            foreach (var dir in allDirs)
            {
                var hasDeploy = File.Exists(Path.Combine(dir, "deploy.debug.bat"));
                var hasEntities = Directory.Exists(Path.Combine(dir, "entities"));
                var hasDevKitJs = File.Exists(Path.Combine(dir, "lib", "devkit.js"));
                var matchesCliRoot = cliJsonInfo.WebResourceRootFolders.Any(f =>
                    string.Equals(Path.GetFullPath(f), Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase));

                var score = 0;
                if (hasDeploy && (hasEntities || hasDevKitJs)) score += 10;
                if (matchesCliRoot) score += 8;
                if (hasDevKitJs) score += 5;
                if (hasEntities) score += 3;
                if (Path.GetFileName(dir).Contains("WebResource", StringComparison.OrdinalIgnoreCase)) score += 2;

                if (score > bestScore && (hasEntities || hasDevKitJs || matchesCliRoot))
                {
                    bestScore = score;
                    bestDir = dir;
                }
            }

            if (bestDir == null) return null;

            var genMergePath = FindGenAndMergeScript(root, bestDir);
            var usesMerged = cliJsonInfo.MergedBundlesHint || genMergePath != null || HasMergedBundleHintInFolder(bestDir);

            return new DetectedWebResourceProject
            {
                RelativeFolder = ToRelativeUnixPath(root, bestDir),
                HasDeployDebugBat = File.Exists(Path.Combine(bestDir, "deploy.debug.bat")),
                HasEntitiesFolder = Directory.Exists(Path.Combine(bestDir, "entities")),
                HasDevKitJs = File.Exists(Path.Combine(bestDir, "lib", "devkit.js")),
                UsesMergedBundles = usesMerged,
                GenAndMergeScriptRelativePath = genMergePath != null ? ToRelativeUnixPath(root, genMergePath) : null
            };
        }

        private static string? FindGenAndMergeScript(string root, string webResourceDir)
        {
            var candidates = new[]
            {
                Path.Combine(webResourceDir, "scripts", "gen-and-merge.ps1"),
                Path.Combine(root, "scripts", "gen-and-merge.ps1")
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        private static bool HasMergedBundleHintInFolder(string webResourceDir)
        {
            try
            {
                var entitiesDir = Path.Combine(webResourceDir, "entities");
                if (Directory.Exists(entitiesDir) && Directory.EnumerateFiles(entitiesDir, "*.min.js").Any())
                    return true;
            }
            catch
            {
                // Ignore read errors.
            }
            return false;
        }

        private static DetectedSolutionPackagerProject? DetectSolutionPackagerProject(
            string root,
            List<string> allDirs,
            CliJsonInfo cliJsonInfo)
        {
            foreach (var dir in allDirs)
            {
                var hasExtract = File.Exists(Path.Combine(dir, "Extract-Both.bat"));
                var hasPack = File.Exists(Path.Combine(dir, "Pack-Both.bat"));
                if (hasExtract || hasPack)
                {
                    return new DetectedSolutionPackagerProject
                    {
                        RelativeFolder = ToRelativeUnixPath(root, dir),
                        HasExtractBothBat = hasExtract,
                        HasPackBothBat = hasPack
                    };
                }
            }

            if (cliJsonInfo.SolutionPackagerProfiles.Count > 0)
            {
                var namedDir = allDirs.FirstOrDefault(d =>
                    Path.GetFileName(d).Contains("SolutionPackager", StringComparison.OrdinalIgnoreCase));
                if (namedDir != null)
                {
                    return new DetectedSolutionPackagerProject
                    {
                        RelativeFolder = ToRelativeUnixPath(root, namedDir),
                        HasExtractBothBat = false,
                        HasPackBothBat = false
                    };
                }
            }

            return null;
        }

        private static List<DetectedPcfProject> DetectPcfProjects(string root, List<string> allDirs)
        {
            var list = new List<DetectedPcfProject>();
            foreach (var dir in allDirs)
            {
                var pkgPath = Path.Combine(dir, "package.json");
                if (!File.Exists(pkgPath)) continue;

                var hasManifest =
                    File.Exists(Path.Combine(dir, "ControlManifest.Input.xml")) ||
                    Directory.EnumerateDirectories(dir)
                        .Where(sub => !ExcludedDirNames.Contains(Path.GetFileName(sub)))
                        .Any(sub => File.Exists(Path.Combine(sub, "ControlManifest.Input.xml")));

                if (!hasManifest) continue;

                var (hasTest, hasTestCov, hasLint) = ReadPackageJsonScripts(pkgPath);
                list.Add(new DetectedPcfProject
                {
                    Name = Path.GetFileName(dir),
                    RelativeFolder = ToRelativeUnixPath(root, dir),
                    HasTestScript = hasTest || hasTestCov,
                    HasLintScript = hasLint
                });
            }

            list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativeFolder, b.RelativeFolder));
            return list;
        }

        private static List<DetectedJsTestProject> DetectJsTestProjects(
            string root,
            List<string> allDirs,
            HashSet<string> pcfDirs)
        {
            var list = new List<DetectedJsTestProject>();
            foreach (var dir in allDirs)
            {
                var rel = NormalizeRel(ToRelativeUnixPath(root, dir));
                if (pcfDirs.Contains(rel)) continue;

                var pkgPath = Path.Combine(dir, "package.json");
                if (!File.Exists(pkgPath)) continue;

                var (hasTest, hasTestCov, _) = ReadPackageJsonScripts(pkgPath);
                if (!hasTest && !hasTestCov) continue;

                list.Add(new DetectedJsTestProject
                {
                    RelativeFolder = rel,
                    HasTestCovScript = hasTestCov,
                    HasTestScript = hasTest
                });
            }

            list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativeFolder, b.RelativeFolder));
            return list;
        }

        private static (bool HasTest, bool HasTestCov, bool HasLint) ReadPackageJsonScripts(string pkgPath)
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(pkgPath), documentOptions: LenientJsonOptions) as JsonObject;
                if (node == null || !TryGetPropertyIgnoreCase(node, "scripts", out var scriptsNode) || scriptsNode is not JsonObject scripts)
                    return (false, false, false);

                var hasTest = TryGetPropertyIgnoreCase(scripts, "test", out var testVal) &&
                              !string.IsNullOrWhiteSpace(testVal?.ToString()) &&
                              !testVal!.ToString().Contains("no test specified", StringComparison.OrdinalIgnoreCase);
                var hasTestCov = TryGetPropertyIgnoreCase(scripts, "test:cov", out var covVal) &&
                                 !string.IsNullOrWhiteSpace(covVal?.ToString());
                var hasLint = TryGetPropertyIgnoreCase(scripts, "lint", out var lintVal) &&
                              !string.IsNullOrWhiteSpace(lintVal?.ToString());

                return (hasTest, hasTestCov, hasLint);
            }
            catch
            {
                return (false, false, false);
            }
        }

        private static (string Folder, bool Existed) DetectDocsFolder(string root)
        {
            if (Directory.Exists(root))
            {
                try
                {
                    var match = Directory.EnumerateDirectories(root)
                        .Select(Path.GetFileName)
                        .Where(name => !string.IsNullOrEmpty(name) &&
                                       !ExcludedDirNames.Contains(name) &&
                                       name.Contains("Documents", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();

                    if (!string.IsNullOrEmpty(match))
                        return (match, true);
                }
                catch
                {
                    // Fall back to default Documents folder.
                }
            }

            return ("Documents", false);
        }

        private static (bool HasGitIgnore, bool EnvIgnored) InspectGitIgnore(string root)
        {
            var gitIgnorePath = Path.Combine(root, ".gitignore");
            if (!File.Exists(gitIgnorePath))
                return (false, false);

            try
            {
                foreach (var rawLine in File.ReadLines(gitIgnorePath))
                {
                    var line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                        continue;

                    if (line is ".env" or "/.env" or "**/.env" or ".env*" or "*.env")
                        return (true, true);
                }
            }
            catch
            {
                // Ignore read failure.
            }

            return (true, false);
        }

        private static bool TryGetPropertyIgnoreCase(JsonObject obj, string name, out JsonNode? value)
        {
            foreach (var kv in obj)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }
            value = null;
            return false;
        }

        private static string? GetStringIgnoreCase(JsonObject obj, string name) =>
            TryGetPropertyIgnoreCase(obj, name, out var node) && node is JsonValue v && v.TryGetValue<string>(out var s)
                ? s
                : null;

        private static bool ArrayContainsPattern(JsonObject obj, string propertyName, string substring)
        {
            if (!TryGetPropertyIgnoreCase(obj, propertyName, out var node) || node is not JsonArray arr)
                return false;

            return arr.Any(item => item?.ToString()?.Contains(substring, StringComparison.OrdinalIgnoreCase) == true);
        }

        private static bool IsPlaceholderValue(string value)
        {
            var trimmed = value.Trim();
            return trimmed.StartsWith("???", StringComparison.Ordinal) ||
                   trimmed.StartsWith("<", StringComparison.Ordinal) ||
                   string.Equals(trimmed, "YourSolution", StringComparison.OrdinalIgnoreCase);
        }

        private static string ToRelativeUnixPath(string root, string fullPath)
        {
            var rel = Path.GetRelativePath(root, fullPath);
            return NormalizeRel(rel);
        }

        private static string NormalizeRel(string rel)
        {
            var normalized = rel.Replace('\\', '/').Trim();
            return string.IsNullOrEmpty(normalized) ? "." : normalized;
        }
    }
}
