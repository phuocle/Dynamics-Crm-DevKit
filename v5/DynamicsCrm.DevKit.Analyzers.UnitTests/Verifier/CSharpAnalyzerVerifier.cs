using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Testing;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Diagnostics;
namespace DynamicsCrm.DevKit.Analyzers.UnitTests.Verifier
{
    internal static class SharedAnalyzerReferences
    {
        public static readonly MetadataReference CorlibReference =
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location);

        // Reuse the .NET Framework 4.8 runtime assemblies directly once per process
        // instead of resolving NuGet ReferenceAssemblies 21 separate times (once per
        // closed generic CSharpAnalyzerVerifier<TAnalyzer>).
        public static readonly ImmutableArray<MetadataReference> Net48MetadataReferences = BuildNet48References();

        public static readonly ReferenceAssemblies EmptyReferenceAssemblies = new ReferenceAssemblies("net48");

        public static readonly ReferenceAssemblies FallbackReferenceAssemblies = new ReferenceAssemblies(
            "net48",
            new PackageIdentity("Microsoft.NETFramework.ReferenceAssemblies.net48", "1.0.3"),
            "build/.NETFramework/v4.8")
            .WithAssemblies(ImmutableArray.Create(
                "mscorlib", "System", "System.Core", "System.Data",
                "System.Data.DataSetExtensions", "System.Net.Http", "System.Xml", "System.Xml.Linq"));

        private static ImmutableArray<MetadataReference> BuildNet48References()
        {
            var runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
            var names = new[]
            {
                "mscorlib.dll",
                "System.dll",
                "System.Core.dll",
                "System.Data.dll",
                "System.Data.DataSetExtensions.dll",
                "System.Net.Http.dll",
                "System.Xml.dll",
                "System.Xml.Linq.dll"
            };

            var builder = ImmutableArray.CreateBuilder<MetadataReference>(names.Length);
            foreach (var name in names)
            {
                var path = Path.Combine(runtimeDir, name);
                if (!File.Exists(path))
                {
                    return ImmutableArray<MetadataReference>.Empty;
                }

                builder.Add(string.Equals(name, "mscorlib.dll", StringComparison.OrdinalIgnoreCase)
                    ? CorlibReference
                    : MetadataReference.CreateFromFile(path));
            }

            return builder.MoveToImmutable();
        }
    }

    public static class CSharpAnalyzerVerifier<TAnalyzer>
        where TAnalyzer : DiagnosticAnalyzer, new()
    {
        public static DiagnosticResult Diagnostic(string diagnosticId)
            => new DiagnosticResult(diagnosticId, DiagnosticSeverity.Warning);

        public static DiagnosticResult Diagnostic(DiagnosticDescriptor descriptor)
            => new DiagnosticResult(descriptor);

        public static async Task VerifyAnalyzerAsync(string source, params DiagnosticResult[] expected)
        {
            var test = new Test { TestCode = source };
            if (!SharedAnalyzerReferences.Net48MetadataReferences.IsDefaultOrEmpty)
            {
                test.ReferenceAssemblies = SharedAnalyzerReferences.EmptyReferenceAssemblies;
                test.TestState.AdditionalReferences.AddRange(SharedAnalyzerReferences.Net48MetadataReferences);
            }
            else
            {
                test.ReferenceAssemblies = SharedAnalyzerReferences.FallbackReferenceAssemblies;
            }
            test.MarkupOptions = MarkupOptions.UseFirstDescriptor;
            test.SolutionTransforms.Add((solution, projectId) =>
            {
                var project = solution.GetProject(projectId)!;
                project = project.WithParseOptions(((Microsoft.CodeAnalysis.CSharp.CSharpParseOptions)project.ParseOptions!)
                    .WithLanguageVersion(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Preview));
                return project.Solution;
            });

            test.ExpectedDiagnostics.AddRange(expected);
            await test.RunAsync(CancellationToken.None);
        }

        private class Test : CSharpAnalyzerTest<TAnalyzer, DefaultVerifier>
        {
        }
    }
}
