using System;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Templates
{
    /// <summary>
    /// Test-only throttle for the tests that shell out to a real 'dotnet build'
    /// of a scaffolded project. Dozens of those run at once under MethodLevel
    /// parallelism; each build already fans out into several MSBuild/compiler
    /// processes, so unbounded concurrency only oversubscribes the CPU and disk
    /// and makes every build (and everything else) slower. A small gate keeps
    /// the machine saturated without thrashing.
    /// </summary>
    internal static class TemplateBuildGate
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(Math.Max(2, Environment.ProcessorCount / 3));

        public static IDisposable Enter()
        {
            Gate.Wait();
            return new Releaser();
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
