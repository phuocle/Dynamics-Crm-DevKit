using DynamicsCrm.DevKit.Tests.Shared.Cli;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow;

[TestClass]
public static class TestAssemblyInit
{
    [AssemblyInitialize]
    public static void Initialize(TestContext context)
        => CliTestAssemblyInitializer.Initialize(context);
}
