#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Commands;

[TestClass]
public sealed class CommandsCoverageTests
{
    [TestMethod]
    public void PcfCommand_ValidateSettings_CoversAllBranches()
    {
        Assert.IsNotNull(PcfCommand.ValidateSettings(null!));
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings()));
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "bogus" }));
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionOption = "remove" }));
        Assert.IsNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionOption = "remove", Control = "new_ctrl" }));
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "build" }));
        Assert.IsNotNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "build", Project = "proj", Configuration = "Invalid" }));
        Assert.IsNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "build", Project = "proj", Configuration = "Debug" }));
        Assert.IsNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "package", Project = "proj", Configuration = "Release" }));
        Assert.IsNull(PcfCommand.ValidateSettings(new PcfCommandSettings { ActionArgument = "deploy", Project = "proj" }));
    }

    [TestMethod]
    public void ToolDocCommand_ParseSolutionsAndValidateArgs_CoversAllBranches()
    {
        Assert.AreEqual(0, ToolDocCommand.ParseSolutions("").Count);
        var parsed = ToolDocCommand.ParseSolutions("SolA, solb; SolA , SolC");
        Assert.AreEqual(3, parsed.Count);

        Assert.IsNotNull(ToolDocCommand.ValidateArgs(null!));
        Assert.IsNotNull(ToolDocCommand.ValidateArgs(new ToolDocCommandArgs()));
        Assert.IsNotNull(ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "SolA" }));
        Assert.IsNotNull(ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "SolA", Output = "docs", WikiFormat = "gitlab" }));
        Assert.IsNotNull(ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "SolA", Output = "docs", WikiFormat = "azdo", DevOps = "https://dev.azure.com/x" }));
        Assert.IsNull(ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "SolA", Output = "docs", WikiFormat = "github" }));
        Assert.IsNull(ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "SolA", Output = "docs", WikiFormat = "azdo", DevOps = "proj", Org = "org" }));
    }
}
