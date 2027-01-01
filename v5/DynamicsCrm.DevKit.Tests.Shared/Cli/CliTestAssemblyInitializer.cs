using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using DynamicsCrm.DevKit.Shared.Templates.Handlers;
using HarmonyLib;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Spectre.Console;

namespace DynamicsCrm.DevKit.Tests.Shared.Cli;

public static class CliTestAssemblyInitializer
{
    private static readonly CSharpCompilationOptions T4CompilationOptions =
        new(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug);

    private static readonly CSharpParseOptions T4ParseOptions =
        CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    private static readonly Lazy<(ImmutableArray<MetadataReference> References, HashSet<string> FileNames)> BaseT4References =
        new(BuildBaseT4References);

    private static readonly ConcurrentDictionary<string, MetadataReference> ExtraRefCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static Type? _compilerResultType;
    private static Type? _compilerErrorType;
    private static MethodInfo? _taskFromResultMethod;
    private static PropertyInfo? _argsSourceFilesProp;
    private static PropertyInfo? _argsAssemblyRefsProp;
    private static PropertyInfo? _argsOutputPathProp;
    private static PropertyInfo? _resultSuccessProp;
    private static PropertyInfo? _resultExitCodeProp;
    private static PropertyInfo? _resultErrorsProp;
    private static PropertyInfo? _resultOutputProp;
    private static PropertyInfo? _errorOriginProp;
    private static PropertyInfo? _errorLineProp;
    private static PropertyInfo? _errorColumnProp;
    private static PropertyInfo? _errorEndLineProp;
    private static PropertyInfo? _errorEndColumnProp;
    private static PropertyInfo? _errorSubcategoryProp;
    private static PropertyInfo? _errorIsErrorProp;
    private static PropertyInfo? _errorCodeProp;
    private static PropertyInfo? _errorMessageProp;

    public static void Initialize(TestContext context)
    {
        // FakeXrmEasy answers instantly; the CLI tools' real metadata
        // propagation and retry sleeps (3-20s per mutation) are pure
        // wasted wall time against the in-memory fake service.
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        // Same for the code-generation yields (Helper.DelayAsync, 1s per
        // dialog/webapi render) and the retry backoff (RetryHelper, 2s+
        // exponential): the fake service never throttles or propagates.
        Helper.DelayScalePercent = 0;
        RetryHelper.RetryDelayScalePercent = 0;
        // The standard template registry is process-wide and read-only for
        // the scaffold tests, so it is built once here and never torn down
        // per test. That lets the handler/project test classes run in
        // parallel; only the registry-mutation tests (ScaffoldingEngine*
        // tests, UseFakeHandler tests) stay [DoNotParallelize] and restore
        // the standard set in their cleanup.
        TemplateHandlers.RegisterAll();

        // Pre-seed CodeSigner tool state so parallel invalid-certificate tests do not
        // attempt 'dotnet tool install --global sign' over the network. The dedicated
        // [DoNotParallelize] CodeSignerProcessGapCoverageTests suite resets these flags
        // in its own [TestInitialize]/[TestCleanup].
        const BindingFlags StaticPrivate = BindingFlags.NonPublic | BindingFlags.Static;
        typeof(DynamicsCrm.DevKit.Cli.CodeSigning.CodeSigner).GetField("_toolChecked", StaticPrivate)?.SetValue(null, true);
        typeof(DynamicsCrm.DevKit.Cli.CodeSigning.CodeSigner).GetField("_toolInstalled", StaticPrivate)?.SetValue(null, true);

        InstallFastTestPatches();
    }

    private static void InstallFastTestPatches()
    {
        var harmony = new Harmony("DynamicsCrm.DevKit.Tests.Shared.FastTestPatches");

        // 1. Skip Win32 FlushFileBuffers hardware NVMe sync barriers on ephemeral temp files
        // while keeping managed FileStream buffer flushes to the OS page cache intact.
        // Patch both FileStream.Flush(bool) and the underlying CoreLib FileStreamStrategy /
        // FileStreamHelpers targets because FileStream.Flush(bool) can be inlined by JIT/R2R.
        var skipFlushMethod = new HarmonyMethod(typeof(CliTestAssemblyInitializer), nameof(SkipHardwareFlushToDiskPrefix));
        var flushBool = typeof(FileStream).GetMethod(nameof(FileStream.Flush), new[] { typeof(bool) });
        if (flushBool != null) harmony.Patch(flushBool, prefix: skipFlushMethod);

        const BindingFlags AnyDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var corlib = typeof(FileStream).Assembly;
        foreach (var strategyTypeName in new[]
        {
            "System.IO.Strategies.BufferedFileStreamStrategy",
            "System.IO.Strategies.OSFileStreamStrategy"
        })
        {
            var strategyFlush = corlib.GetType(strategyTypeName)?.GetMethod("Flush", AnyDeclared, null, new[] { typeof(bool) }, null);
            if (strategyFlush != null)
            {
                try { harmony.Patch(strategyFlush, prefix: skipFlushMethod); } catch { }
            }
        }
        var flushToDiskHelper = corlib.GetType("System.IO.Strategies.FileStreamHelpers")?.GetMethod("FlushToDisk", AnyDeclared);
        if (flushToDiskHelper != null)
        {
            try { harmony.Patch(flushToDiskHelper, prefix: new HarmonyMethod(typeof(CliTestAssemblyInitializer), nameof(SkipFlushFileBuffersPrefix))); } catch { }
        }

        // 2. Make Spectre.Console.Cli CommandApp default to AnsiConsole.Console when no
        // explicit console was configured, so in-process CLI tests capture --help output.
        var commandAppType = typeof(Spectre.Console.Cli.CommandApp);
        var settingsType = commandAppType.Assembly.GetType("Spectre.Console.Cli.CommandAppSettings");
        var getConsole = settingsType?.GetProperty("Console", AnyDeclared)?.GetGetMethod(nonPublic: true);
        if (getConsole != null)
        {
            harmony.Patch(
                getConsole,
                postfix: new HarmonyMethod(typeof(CliTestAssemblyInitializer), nameof(CommandAppSettingsGetConsolePostfix)));
        }

        // 2. Compile Mono.TextTemplating T4 templates in-process via Roslyn instead of
        // spawning ~35 external 'dotnet csc.dll' subprocesses across parallel tests.
        var monoAsm = typeof(Mono.TextTemplating.TemplateGenerator).Assembly;
        var cscCompilerType = monoAsm.GetType("Mono.TextTemplating.CodeCompilation.CscCodeCompiler");
        var compilerArgsType = monoAsm.GetType("Mono.TextTemplating.CodeCompilation.CodeCompilerArguments");
        _compilerResultType = monoAsm.GetType("Mono.TextTemplating.CodeCompilation.CodeCompilerResult");
        _compilerErrorType = monoAsm.GetType("Mono.TextTemplating.CodeCompilation.CodeCompilerError");
        var compileFileMethod = cscCompilerType?.GetMethod(
            "CompileFile",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

        if (compileFileMethod != null && compilerArgsType != null && _compilerResultType != null && _compilerErrorType != null)
        {
            const BindingFlags InstanceProps = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            _taskFromResultMethod = typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(_compilerResultType);

            _argsSourceFilesProp = compilerArgsType.GetProperty("SourceFiles", InstanceProps);
            _argsAssemblyRefsProp = compilerArgsType.GetProperty("AssemblyReferences", InstanceProps);
            _argsOutputPathProp = compilerArgsType.GetProperty("OutputPath", InstanceProps);

            _resultSuccessProp = _compilerResultType.GetProperty("Success", InstanceProps);
            _resultExitCodeProp = _compilerResultType.GetProperty("ExitCode", InstanceProps);
            _resultErrorsProp = _compilerResultType.GetProperty("Errors", InstanceProps);
            _resultOutputProp = _compilerResultType.GetProperty("Output", InstanceProps);

            _errorOriginProp = _compilerErrorType.GetProperty("Origin", InstanceProps);
            _errorLineProp = _compilerErrorType.GetProperty("Line", InstanceProps);
            _errorColumnProp = _compilerErrorType.GetProperty("Column", InstanceProps);
            _errorEndLineProp = _compilerErrorType.GetProperty("EndLine", InstanceProps);
            _errorEndColumnProp = _compilerErrorType.GetProperty("EndColumn", InstanceProps);
            _errorSubcategoryProp = _compilerErrorType.GetProperty("Subcategory", InstanceProps);
            _errorIsErrorProp = _compilerErrorType.GetProperty("IsError", InstanceProps);
            _errorCodeProp = _compilerErrorType.GetProperty("Code", InstanceProps);
            _errorMessageProp = _compilerErrorType.GetProperty("Message", InstanceProps);

            harmony.Patch(
                compileFileMethod,
                prefix: new HarmonyMethod(typeof(CliTestAssemblyInitializer), nameof(CompileT4InProcessPrefix)));
        }
    }

    private static void SkipHardwareFlushToDiskPrefix(ref bool flushToDisk)
    {
        flushToDisk = false;
    }

    private static bool SkipFlushFileBuffersPrefix() => false;

    private static void CommandAppSettingsGetConsolePostfix(ref IAnsiConsole? __result)
    {
        __result ??= AnsiConsole.Console;
    }

    private static bool CompileT4InProcessPrefix(object[] __args, ref object __result)
    {
        try
        {
            if (__args == null || __args.Length == 0 || __args[0] == null ||
                _compilerResultType == null || _compilerErrorType == null || _taskFromResultMethod == null ||
                _argsSourceFilesProp == null || _argsAssemblyRefsProp == null || _argsOutputPathProp == null ||
                _resultSuccessProp == null || _resultExitCodeProp == null || _resultErrorsProp == null || _resultOutputProp == null)
            {
                return true;
            }

            var arguments = __args[0];
            var sourceFiles = _argsSourceFilesProp.GetValue(arguments) as List<string>;
            var assemblyRefs = _argsAssemblyRefsProp.GetValue(arguments) as List<string>;
            var outputPath = _argsOutputPathProp.GetValue(arguments) as string;

            if (sourceFiles == null || sourceFiles.Count == 0 || string.IsNullOrEmpty(outputPath))
            {
                return true;
            }

            var syntaxTrees = new SyntaxTree[sourceFiles.Count];
            for (var i = 0; i < sourceFiles.Count; i++)
            {
                var srcPath = sourceFiles[i];
                syntaxTrees[i] = CSharpSyntaxTree.ParseText(File.ReadAllText(srcPath), T4ParseOptions, srcPath);
            }

            var (baseRefs, baseNames) = BaseT4References.Value;
            var references = new List<MetadataReference>(baseRefs.Length + (assemblyRefs?.Count ?? 0));
            references.AddRange(baseRefs);

            if (assemblyRefs != null)
            {
                foreach (var candidate in assemblyRefs)
                {
                    if (string.IsNullOrWhiteSpace(candidate)) continue;
                    var fileName = Path.GetFileName(candidate);
                    if (baseNames.Contains(fileName)) continue;

                    string? resolved = null;
                    if (Path.IsPathRooted(candidate) && File.Exists(candidate))
                    {
                        resolved = candidate;
                    }
                    else
                    {
                        var localCandidate = Path.Combine(AppContext.BaseDirectory, candidate);
                        if (File.Exists(localCandidate)) resolved = localCandidate;
                    }

                    if (resolved != null)
                    {
                        references.Add(ExtraRefCache.GetOrAdd(
                            Path.GetFullPath(resolved),
                            static fullPath => MetadataReference.CreateFromFile(fullPath)));
                    }
                }
            }

            var compilation = CSharpCompilation.Create(
                Path.GetFileNameWithoutExtension(outputPath) + "_" + Guid.NewGuid().ToString("N"),
                syntaxTrees,
                references,
                T4CompilationOptions);

            using var peStream = new MemoryStream();
            var emitResult = compilation.Emit(peStream);

            var resultObj = Activator.CreateInstance(_compilerResultType, nonPublic: true)!;
            var errorsListType = typeof(List<>).MakeGenericType(_compilerErrorType);
            var errorsList = (IList)Activator.CreateInstance(errorsListType)!;
            var outputLines = new List<string>();

            if (emitResult.Success)
            {
                var outDir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
                File.WriteAllBytes(outputPath, peStream.ToArray());

                _resultSuccessProp.SetValue(resultObj, true);
                _resultExitCodeProp.SetValue(resultObj, 0);
            }
            else
            {
                foreach (var diag in emitResult.Diagnostics)
                {
                    if (diag.Severity != DiagnosticSeverity.Error) continue;
                    var span = diag.Location.GetMappedLineSpan();
                    var err = Activator.CreateInstance(_compilerErrorType, nonPublic: true)!;
                    _errorOriginProp?.SetValue(err, span.Path ?? string.Empty);
                    _errorLineProp?.SetValue(err, span.StartLinePosition.Line + 1);
                    _errorColumnProp?.SetValue(err, span.StartLinePosition.Character + 1);
                    _errorEndLineProp?.SetValue(err, span.EndLinePosition.Line + 1);
                    _errorEndColumnProp?.SetValue(err, span.EndLinePosition.Character + 1);
                    _errorSubcategoryProp?.SetValue(err, string.Empty);
                    _errorIsErrorProp?.SetValue(err, true);
                    _errorCodeProp?.SetValue(err, diag.Id);
                    _errorMessageProp?.SetValue(err, diag.GetMessage());
                    errorsList.Add(err);
                    outputLines.Add(diag.ToString());
                }

                _resultSuccessProp.SetValue(resultObj, false);
                _resultExitCodeProp.SetValue(resultObj, 1);
            }

            _resultErrorsProp.SetValue(resultObj, errorsList);
            _resultOutputProp.SetValue(resultObj, outputLines);
            __result = _taskFromResultMethod.Invoke(null, new[] { resultObj })!;
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static (ImmutableArray<MetadataReference> References, HashSet<string> FileNames) BuildBaseT4References()
    {
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var builder = ImmutableArray.CreateBuilder<MetadataReference>();

        void AddIfExists(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            var name = Path.GetFileName(path);
            if (!fileNames.Add(name)) return;
            builder.Add(MetadataReference.CreateFromFile(path));
        }

        AddIfExists(typeof(object).Assembly.Location);
        AddIfExists(typeof(Mono.TextTemplating.TemplateGenerator).Assembly.Location);
        AddIfExists(typeof(System.CodeDom.Compiler.CompilerError).Assembly.Location);
        AddIfExists(typeof(T4Context).Assembly.Location);

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var name = Path.GetFileName(path);
                if (name.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Microsoft.CSharp.dll", StringComparison.OrdinalIgnoreCase) ||
                    (name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) &&
                     !name.StartsWith("System.Private.", StringComparison.OrdinalIgnoreCase)))
                {
                    AddIfExists(path);
                }
            }
        }

        return (builder.ToImmutable(), fileNames);
    }
}
