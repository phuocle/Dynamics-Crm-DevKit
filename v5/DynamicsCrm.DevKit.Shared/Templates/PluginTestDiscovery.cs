using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Shared.Templates
{
    /// <summary>
    /// Cross-platform port of the VSIX PluginTestDiscovery
    /// (DynamicsCrm.DevKit.Lib): the test-plugin combo of the Test item
    /// template. Scans the .cs files of the test project's ProjectReference
    /// folders for non-abstract classes inheriting IPlugin or CodeActivity
    /// that carry a [CrmPluginRegistration] attribute. GetTestCandidates
    /// applies the wizard's combo filter (a class whose {ClassName}Test
    /// already exists in the test project is dropped); GetAllTestCandidates
    /// keeps every class for explicit --test-target resolution. The parse
    /// is regex-based, exactly like the wizard's — no Roslyn, no compiled
    /// assemblies — so every host agrees on the candidate list.
    /// </summary>
    public static class PluginTestDiscovery
    {
        private static readonly Regex NamespaceRegex = new Regex(@"\bnamespace\s+(?<name>[A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.Compiled);
        private static readonly Regex ClassRegex = new Regex(@"\b(?<modifiers>(?:(?:public|internal|private|protected|abstract|sealed|partial|static)\s+)*)class\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)(?:\s*:\s*(?<bases>[^{]+))?", RegexOptions.Compiled);
        private static readonly Regex RegistrationRegex = new Regex(@"\[CrmPluginRegistration\((?<args>[\s\S]*?)\)\]", RegexOptions.Compiled);
        private static readonly ConcurrentDictionary<string, List<ClassDeclaration>> ReferencedClassCache = new ConcurrentDictionary<string, List<ClassDeclaration>>();

        /// <summary>
        /// The test candidates of one test project: the classes of its
        /// ProjectReference folders, minus the ones whose {ClassName}Test
        /// already exists in the test project (the wizard's combo — the
        /// convention test was already written). Null/missing project file
        /// or no project references yield an empty list (the wizard's
        /// empty combo — the class name is typed instead).
        /// </summary>
        public static Task<List<PluginTestCandidate>> GetTestCandidatesAsync(string testProjectFile)
        {
            return GetSelectableCandidatesCoreAsync(testProjectFile, excludeExistingTests: true);
        }

        /// <summary>
        /// Every testable class of the test project's references — NO
        /// {ClassName}Test exclusion. The resolution of an explicit
        /// --test-target (flag reruns included) scans this list: a test
        /// class that already exists never blocks regenerating it, it
        /// only disappears from the wizard's combo.
        /// </summary>
        public static Task<List<PluginTestCandidate>> GetAllTestCandidatesAsync(string testProjectFile)
        {
            return GetSelectableCandidatesCoreAsync(testProjectFile, excludeExistingTests: false);
        }

        internal static Task<List<PluginTestCandidate>> GetDataverseTestCandidatesAsync(string testProjectFile)
            => GetSelectableCandidatesCoreAsync(testProjectFile, excludeExistingTests: false, dataverseTest: true);

        private static async Task<List<PluginTestCandidate>> GetSelectableCandidatesCoreAsync(string testProjectFile, bool excludeExistingTests, bool dataverseTest = false)
        {
            if (string.IsNullOrWhiteSpace(testProjectFile) || !File.Exists(testProjectFile))
                return new List<PluginTestCandidate>();

            var referencedProjectFolders = GetReferencedProjectFolders(testProjectFile, dataverseTest);
            if (referencedProjectFolders.Count == 0)
                return new List<PluginTestCandidate>();
            var testProjectFolder = Path.GetDirectoryName(Path.GetFullPath(testProjectFile));

            return await Task.Run(() =>
            {
                var sourceFiles = referencedProjectFolders.SelectMany(GetCSharpFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var classes = GetReferencedClasses(sourceFiles);
                var testClassNames = excludeExistingTests ? GetTestClassNames(testProjectFolder) : new HashSet<string>(StringComparer.Ordinal);
                var classMap = classes
                    .GroupBy(@class => @class.FullClassName, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

                return classes
                    .Where(@class => !@class.IsAbstract)
                    .Where(@class => InheritsFrom(@class, classMap, "IPlugin", "Microsoft.Xrm.Sdk.IPlugin") ||
                                     InheritsFrom(@class, classMap, "CodeActivity", "System.Activities.CodeActivity"))
                    .Select(@class => dataverseTest ? CreateDataverseTestCandidate(@class, classMap) : CreateCandidate(@class))
                    .Where(candidate => !HasConventionTestClass(candidate, testClassNames))
                    .OrderBy(candidate => candidate.FullClassName)
                    .ToList();
            });
        }

        private static List<ClassDeclaration> GetReferencedClasses(List<string> sourceFiles)
        {
            var cacheKey = GetSourceFilesCacheKey(sourceFiles);
            if (ReferencedClassCache.TryGetValue(cacheKey, out var cachedClasses))
            {
                return cachedClasses;
            }

            var classes = sourceFiles.SelectMany(ReadClassDeclarations).ToList();
            ReferencedClassCache[cacheKey] = classes;
            return classes;
        }

        private static string GetSourceFilesCacheKey(List<string> sourceFiles)
        {
            long latestWriteUtc = 0;
            long totalLength = 0;
            foreach (var sourceFile in sourceFiles)
            {
                try
                {
                    var info = new FileInfo(sourceFile);
                    latestWriteUtc = Math.Max(latestWriteUtc, info.LastWriteTimeUtc.Ticks);
                    totalLength += info.Length;
                }
                catch
                {
                }
            }

            return $"{sourceFiles.Count}:{latestWriteUtc}:{totalLength}:{string.Join("|", sourceFiles.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))}";
        }

        private static List<string> GetReferencedProjectFolders(string testProjectFile, bool dataverseTest)
        {
            var folders = new List<string>();
            var projectFolder = Path.GetDirectoryName(Path.GetFullPath(testProjectFile));
            if (dataverseTest)
            {
                return System.Xml.Linq.XDocument.Load(testProjectFile).Descendants()
                    .Where(element => element.Name.LocalName == "ProjectReference")
                    .Select(element => (string)element.Attribute("Include"))
                    .Where(include => !string.IsNullOrWhiteSpace(include) && include.IndexOf("$(", StringComparison.Ordinal) < 0)
                    .Select(include => Handlers.DataverseTestProjectHandler.ResolvePath(projectFolder, include))
                    .Where(File.Exists)
                    .Select(Path.GetDirectoryName)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            try
            {
                var content = File.ReadAllText(testProjectFile);
                foreach (Match match in Regex.Matches(content, @"<ProjectReference\s+Include=""(?<include>[^""]+)""", RegexOptions.IgnoreCase))
                {
                    var include = match.Groups["include"].Value
                        .Replace('\\', Path.DirectorySeparatorChar)
                        .Replace('/', Path.DirectorySeparatorChar);
                    var projectPath = Path.GetFullPath(Path.Combine(projectFolder, include));
                    var referencedFolder = Path.GetDirectoryName(projectPath);
                    if (!string.IsNullOrWhiteSpace(referencedFolder) && Directory.Exists(referencedFolder))
                        folders.Add(referencedFolder);
                }
            }
            catch
            {
            }

            return folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static IEnumerable<string> GetCSharpFiles(string solutionFolder)
        {
            return Directory.EnumerateFiles(solutionFolder, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsIgnoredPath(path))
                .ToList();
        }

        private static bool IsIgnoredPath(string path)
        {
            var normalized = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            return normalized.IndexOf($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normalized.IndexOf($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normalized.IndexOf($"{Path.DirectorySeparatorChar}.vs{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normalized.IndexOf($"{Path.DirectorySeparatorChar}packages{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static HashSet<string> GetTestClassNames(string testProjectFolder)
        {
            if (string.IsNullOrWhiteSpace(testProjectFolder) || !Directory.Exists(testProjectFolder))
                return new HashSet<string>(StringComparer.Ordinal);

            return GetCSharpFiles(testProjectFolder)
                .SelectMany(ReadClassDeclarations)
                .Select(@class => @class.ClassName)
                .ToHashSet(StringComparer.Ordinal);
        }

        private static bool HasConventionTestClass(PluginTestCandidate candidate, HashSet<string> testClassNames)
        {
            if (candidate == null || string.IsNullOrWhiteSpace(candidate.ClassName)) return false;
            return testClassNames.Contains($"{candidate.ClassName}Test");
        }

        private static IEnumerable<ClassDeclaration> ReadClassDeclarations(string sourceFile)
        {
            string source;
            try
            {
                source = File.ReadAllText(sourceFile);
            }
            catch
            {
                yield break;
            }

            var previousClassEnd = 0;
            foreach (Match classMatch in ClassRegex.Matches(source))
            {
                var className = classMatch.Groups["name"].Value;
                var ns = FindNamespaceBeforeClass(source, classMatch.Index);
                if (string.IsNullOrWhiteSpace(ns)) continue;

                var sourceText = ExtractClassSource(source, classMatch.Index);
                var registrationCount = classMatch.Index >= previousClassEnd
                    ? RegistrationRegex.Matches(RemoveComments(source.Substring(previousClassEnd, classMatch.Index - previousClassEnd))).Count
                    : 0;
                var nested = classMatch.Index < previousClassEnd;
                previousClassEnd = Math.Max(previousClassEnd, classMatch.Index + sourceText.Length);
                yield return new ClassDeclaration
                {
                    BaseTypes = SplitBaseTypes(classMatch.Groups["bases"].Value).ToList(),
                    ClassName = className,
                    FullClassName = $"{ns}.{className}",
                    IsAbstract = classMatch.Groups["modifiers"].Value.IndexOf("abstract", StringComparison.Ordinal) >= 0,
                    IsPublic = classMatch.Groups["modifiers"].Value.IndexOf("public", StringComparison.Ordinal) >= 0,
                    Namespace = ns,
                    RegistrationArgs = FindRegistrationBeforeClass(source, classMatch.Index)?.Groups["args"].Value,
                    SourceText = sourceText,
                    RegistrationCount = registrationCount,
                    CanReference = !nested && !source.Substring(classMatch.Index + classMatch.Length).TrimStart().StartsWith("<", StringComparison.Ordinal),
                    SourceFile = sourceFile
                };
            }
        }

        private static PluginTestCandidate CreateCandidate(ClassDeclaration @class)
        {
            var args = @class.RegistrationArgs ?? string.Empty;
            var message = ReadStringArgument(args, 0);
            var entityLogicalName = ReadStringArgument(args, 1);
            var stage = ReadEnumValue(args, "StageEnum");
            var executionMode = ReadEnumValue(args, "ExecutionModeEnum");
            var supportsGuardTest =
                !string.IsNullOrWhiteSpace(message) &&
                !string.IsNullOrWhiteSpace(entityLogicalName) &&
                !string.IsNullOrWhiteSpace(stage) &&
                !string.IsNullOrWhiteSpace(executionMode) &&
                IsDefaultPluginTemplateClass(@class, stage, message, entityLogicalName, executionMode);

            var candidate = new PluginTestCandidate
            {
                ClassName = @class.ClassName,
                EntityLogicalName = entityLogicalName,
                EntitySchemaName = entityLogicalName,
                ExecutionMode = executionMode,
                FullClassName = @class.FullClassName,
                HasPostImage = args.IndexOf("ImageTypeEnum.PostImage", StringComparison.Ordinal) >= 0,
                HasPreImage = args.IndexOf("ImageTypeEnum.PreImage", StringComparison.Ordinal) >= 0,
                MessageName = message,
                Namespace = @class.Namespace,
                SourceFile = @class.SourceFile,
                Stage = stage,
                SupportsGuardTest = supportsGuardTest
            };
            candidate.DisplayName = supportsGuardTest
                ? $"{candidate.FullClassName} ({candidate.Stage}, {candidate.MessageName}, {candidate.EntityLogicalName}, {candidate.ExecutionMode})"
                : candidate.FullClassName;
            return candidate;
        }

        private static PluginTestCandidate CreateDataverseTestCandidate(ClassDeclaration @class, Dictionary<string, ClassDeclaration> classMap)
        {
            var candidate = CreateCandidate(@class);
            var args = @class.RegistrationArgs ?? string.Empty;
            candidate.ComponentKind = InheritsFrom(@class, classMap, "CodeActivity", "System.Activities.CodeActivity")
                ? "Workflow" : ReadEnumValue(args, "PluginType");
            if (string.IsNullOrEmpty(candidate.ComponentKind))
                candidate.ComponentKind = "Plugin";
            if (candidate.ComponentKind is "CustomApi" or "DataProvider")
            {
                candidate.MessageName = ReadStringArgument(args, 1);
                candidate.EntityLogicalName = Regex.Match(args, @"\bEntityLogicalName\s*=\s*""([^""]*)""").Groups[1].Value;
                candidate.EntitySchemaName = candidate.EntityLogicalName;
            }
            if (candidate.ComponentKind == "Workflow")
                candidate.MessageName = candidate.EntityLogicalName = candidate.EntitySchemaName = string.Empty;
            candidate.CanConstruct = @class.IsPublic && @class.CanReference &&
                HasPublicParameterlessConstructor(@class, RemoveComments(@class.SourceText));
            candidate.SupportsGuardTest &= candidate.CanConstruct && @class.RegistrationCount == 1 && candidate.ComponentKind == "Plugin";
            return candidate;
        }

        private static bool IsDefaultPluginTemplateClass(ClassDeclaration @class, string stage, string message, string entityLogicalName, string executionMode)
        {
            if (@class == null || string.IsNullOrWhiteSpace(@class.SourceText)) return false;

            var source = RemoveComments(@class.SourceText);
            return HasPublicParameterlessConstructor(@class, source) &&
                   Regex.IsMatch(source, @"\bpublic\s+void\s+Execute\s*\(\s*IServiceProvider\s+serviceProvider\s*\)", RegexOptions.Singleline) &&
                   source.IndexOf($"Stage does not equals {stage}", StringComparison.Ordinal) >= 0 &&
                   source.IndexOf($"MessageName does not equals {message}", StringComparison.Ordinal) >= 0 &&
                   source.IndexOf($"PrimaryEntityName does not equals {entityLogicalName}", StringComparison.Ordinal) >= 0 &&
                   source.IndexOf($"Execution does not equals {executionMode}", StringComparison.Ordinal) >= 0;
        }

        private static bool HasPublicParameterlessConstructor(ClassDeclaration @class, string source)
        {
            var constructors = Regex.Matches(source ?? string.Empty, $@"\b(?<access>public|protected|internal|private)?\s*{Regex.Escape(@class.ClassName)}\s*\((?<parameters>[^)]*)\)");
            if (constructors.Count == 0)
                return @class.IsPublic;

            foreach (Match constructor in constructors)
            {
                var access = constructor.Groups["access"].Value;
                var parameters = constructor.Groups["parameters"].Value;
                if (string.Equals(access, "public", StringComparison.Ordinal) && string.IsNullOrWhiteSpace(parameters))
                    return true;
            }
            return false;
        }

        private static string ExtractClassSource(string source, int classIndex)
        {
            if (string.IsNullOrEmpty(source) || classIndex < 0 || classIndex >= source.Length) return string.Empty;
            var openBrace = source.IndexOf('{', classIndex);
            if (openBrace < 0) return source.Substring(classIndex);

            var depth = 0;
            for (var i = openBrace; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                        return source.Substring(classIndex, i - classIndex + 1);
                }
            }
            return source.Substring(classIndex);
        }

        private static string RemoveComments(string source)
        {
            if (string.IsNullOrEmpty(source)) return string.Empty;

            var result = new System.Text.StringBuilder(source.Length);
            var inString = false;
            var inChar = false;
            var inVerbatimString = false;

            for (var i = 0; i < source.Length; i++)
            {
                var current = source[i];
                var next = i + 1 < source.Length ? source[i + 1] : '\0';

                if (!inString && !inChar && current == '/' && next == '/')
                {
                    while (i < source.Length && source[i] != '\r' && source[i] != '\n') i++;
                    if (i < source.Length) result.Append(source[i]);
                    continue;
                }

                if (!inString && !inChar && current == '/' && next == '*')
                {
                    i += 2;
                    while (i < source.Length - 1 && !(source[i] == '*' && source[i + 1] == '/')) i++;
                    i++;
                    continue;
                }

                result.Append(current);

                if (inString)
                {
                    if (inVerbatimString)
                    {
                        if (current == '"' && next == '"')
                        {
                            result.Append(next);
                            i++;
                        }
                        else if (current == '"')
                        {
                            inString = false;
                            inVerbatimString = false;
                        }
                    }
                    else if (current == '\\' && next != '\0')
                    {
                        result.Append(next);
                        i++;
                    }
                    else if (current == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (inChar)
                {
                    if (current == '\\' && next != '\0')
                    {
                        result.Append(next);
                        i++;
                    }
                    else if (current == '\'')
                    {
                        inChar = false;
                    }
                    continue;
                }

                if (current == '"' && i > 0 && source[i - 1] == '@')
                {
                    inString = true;
                    inVerbatimString = true;
                }
                else if (current == '"')
                {
                    inString = true;
                }
                else if (current == '\'')
                {
                    inChar = true;
                }
            }

            return result.ToString();
        }

        private static Match FindRegistrationBeforeClass(string source, int classIndex)
        {
            Match found = null;
            foreach (Match match in RegistrationRegex.Matches(source))
            {
                if (match.Index > classIndex) break;
                var between = source.Substring(match.Index + match.Length, classIndex - match.Index - match.Length);
                if (Regex.IsMatch(between, @"\bclass\b")) continue;
                found = match;
            }
            return found;
        }

        private static string FindNamespaceBeforeClass(string source, int classIndex)
        {
            Match found = null;
            foreach (Match match in NamespaceRegex.Matches(source))
            {
                if (match.Index > classIndex) break;
                found = match;
            }
            return found?.Groups["name"].Value;
        }

        private static IEnumerable<string> SplitBaseTypes(string bases)
        {
            if (string.IsNullOrWhiteSpace(bases)) yield break;

            var depth = 0;
            var start = 0;
            for (var i = 0; i <= bases.Length; i++)
            {
                if (i == bases.Length || (bases[i] == ',' && depth == 0))
                {
                    var baseType = NormalizeTypeName(bases.Substring(start, i - start));
                    if (!string.IsNullOrWhiteSpace(baseType))
                        yield return baseType;
                    start = i + 1;
                    continue;
                }

                if (bases[i] == '<') depth++;
                else if (bases[i] == '>' && depth > 0) depth--;
            }
        }

        private static string NormalizeTypeName(string typeName)
        {
            var normalized = (typeName ?? string.Empty).Trim();
            var genericIndex = normalized.IndexOf("<", StringComparison.Ordinal);
            if (genericIndex >= 0)
                normalized = normalized.Substring(0, genericIndex).Trim();
            if (normalized.StartsWith("global::", StringComparison.Ordinal))
                normalized = normalized.Substring("global::".Length);
            return normalized;
        }

        private static bool InheritsFrom(ClassDeclaration @class, Dictionary<string, ClassDeclaration> classMap, string shortName, string fullName)
        {
            return InheritsFrom(@class, classMap, shortName, fullName, new HashSet<string>(StringComparer.Ordinal));
        }

        private static bool InheritsFrom(ClassDeclaration @class, Dictionary<string, ClassDeclaration> classMap, string shortName, string fullName, HashSet<string> visited)
        {
            if (@class == null || !visited.Add(@class.FullClassName)) return false;
            foreach (var baseType in @class.BaseTypes)
            {
                if (IsSameType(baseType, shortName, fullName)) return true;
                if (TryGetClassDeclaration(baseType, @class.Namespace, classMap, out var baseClass) &&
                    InheritsFrom(baseClass, classMap, shortName, fullName, visited))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsSameType(string typeName, string shortName, string fullName)
        {
            return string.Equals(typeName, shortName, StringComparison.Ordinal) ||
                   string.Equals(typeName, fullName, StringComparison.Ordinal) ||
                   typeName.EndsWith($".{shortName}", StringComparison.Ordinal);
        }

        private static bool TryGetClassDeclaration(string typeName, string currentNamespace, Dictionary<string, ClassDeclaration> classMap, out ClassDeclaration declaration)
        {
            declaration = null;
            if (classMap.TryGetValue(typeName, out declaration)) return true;
            if (!typeName.Contains(".") &&
                !string.IsNullOrWhiteSpace(currentNamespace) &&
                classMap.TryGetValue($"{currentNamespace}.{typeName}", out declaration))
            {
                return true;
            }

            var matches = classMap.Values
                .Where(@class => string.Equals(@class.ClassName, typeName, StringComparison.Ordinal))
                .Take(2)
                .ToList();
            if (matches.Count == 1)
            {
                declaration = matches[0];
                return true;
            }
            return false;
        }

        private static string ReadStringArgument(string args, int index)
        {
            var matches = Regex.Matches(args ?? string.Empty, @"""(?<value>[^""]*)""");
            return matches.Count > index ? matches[index].Groups["value"].Value : string.Empty;
        }

        private static string ReadEnumValue(string args, string enumName)
        {
            var match = Regex.Match(args ?? string.Empty, $@"\b{Regex.Escape(enumName)}\.(?<value>[A-Za-z_][A-Za-z0-9_]*)");
            return match.Success ? match.Groups["value"].Value : string.Empty;
        }

        private sealed class ClassDeclaration
        {
            public List<string> BaseTypes { get; set; } = new List<string>();
            public string ClassName { get; set; }
            public string FullClassName { get; set; }
            public bool IsAbstract { get; set; }
            public bool IsPublic { get; set; }
            public string Namespace { get; set; }
            public string RegistrationArgs { get; set; }
            public string SourceText { get; set; }
            public string SourceFile { get; set; }
            public int RegistrationCount { get; set; }
            public bool CanReference { get; set; }
        }
    }

    /// <summary>
    /// One testable plugin/workflow class of the test-plugin combo — the
    /// port of DynamicsCrm.DevKit.Lib.PluginTestCandidate.
    /// </summary>
    public sealed class PluginTestCandidate
    {
        public string ClassName { get; set; }
        public string DisplayName { get; set; }
        public string EntityLogicalName { get; set; }
        public string EntitySchemaName { get; set; }
        public string ExecutionMode { get; set; }
        public string FullClassName { get; set; }
        public bool HasPostImage { get; set; }
        public bool HasPreImage { get; set; }
        public string MessageName { get; set; }
        public string Namespace { get; set; }
        public string SourceFile { get; set; }
        public string Stage { get; set; }
        public bool SupportsGuardTest { get; set; }
        internal string ComponentKind { get; set; }
        internal bool CanConstruct { get; set; }

        /// <summary>
        /// The class-textbox auto-fill (FormPlugin.
        /// ApplySelectedTestPluginToForm): the picked class name — the
        /// template appends its own Test suffix.
        /// </summary>
        public string SuggestedTestClassBaseName => ClassName ?? string.Empty;
    }
}
