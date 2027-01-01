#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.ToolCommands;

[TestClass]
public sealed class ToolNUglifyAndCoverageTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit-cli-nuglify-cov-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }

    [TestMethod]
    public void ToolNUglifyCommand_Validate_ChecksRequired()
    {
        Assert.AreEqual("Settings are required.", ToolNUglifyCommand.Validate(null));
        Assert.AreEqual("--source is required.", ToolNUglifyCommand.Validate(new ToolNUglifyCommandArgs()));
        Assert.AreEqual("--destination is required.", ToolNUglifyCommand.Validate(new ToolNUglifyCommandArgs { Source = "a.js" }));
        Assert.IsNull(ToolNUglifyCommand.Validate(new ToolNUglifyCommandArgs { Source = "a.js", Destination = "b.min.js" }));
    }

    [TestMethod]
    public async Task ToolNUglifyCommand_MinifiesJsCssHtml_AndHandlesErrors()
    {
        var cmd = new ToolNUglifyCommand();
        Assert.AreEqual(ExitCodes.ValidationError, await cmd.ExecuteAsync(null!, new ToolNUglifyCommandArgs(), default));

        var jsSrc = Path.Combine(_tempDir, "app.js");
        var jsDst = Path.Combine(_tempDir, "nested", "app.min.js");
        File.WriteAllText(jsSrc, "function hello(name) { return 'hi ' + name; }");
        Assert.AreEqual(ExitCodes.Success, await cmd.ExecuteAsync(null!, new ToolNUglifyCommandArgs { Source = jsSrc, Destination = jsDst }, default));
        StringAssert.Contains(File.ReadAllText(jsDst), "function hello(");

        var cssSrc = Path.Combine(_tempDir, "site.css");
        var cssDst = Path.Combine(_tempDir, "site.min.css");
        File.WriteAllText(cssSrc, "body { color: #ffffff; margin: 0px; }");
        Assert.AreEqual(ExitCodes.Success, await cmd.ExecuteAsync(null!, new ToolNUglifyCommandArgs { Source = cssSrc, Destination = cssDst }, default));
        StringAssert.Contains(File.ReadAllText(cssDst), "body{");

        var htmlSrc = Path.Combine(_tempDir, "page.html");
        var htmlDst = Path.Combine(_tempDir, "page.min.html");
        File.WriteAllText(htmlSrc, "<div>   <span>Hello</span>   </div>");
        Assert.AreEqual(ExitCodes.Success, await cmd.ExecuteAsync(null!, new ToolNUglifyCommandArgs { Source = htmlSrc, Destination = htmlDst }, default));
        StringAssert.Contains(File.ReadAllText(htmlDst), "<div>");

        // Unsupported extension
        var txtSrc = Path.Combine(_tempDir, "notes.txt");
        File.WriteAllText(txtSrc, "text");
        Assert.AreEqual(ExitCodes.RuntimeError, await cmd.ExecuteAsync(null!, new ToolNUglifyCommandArgs { Source = txtSrc, Destination = Path.Combine(_tempDir, "out.txt") }, default));

        // Missing file
        Assert.AreEqual(ExitCodes.RuntimeError, await cmd.ExecuteAsync(null!, new ToolNUglifyCommandArgs { Source = Path.Combine(_tempDir, "missing.js"), Destination = jsDst }, default));

        // Invalid JS syntax
        var badJs = Path.Combine(_tempDir, "bad.js");
        File.WriteAllText(badJs, "function ( {");
        Assert.AreEqual(ExitCodes.RuntimeError, await cmd.ExecuteAsync(null!, new ToolNUglifyCommandArgs { Source = badJs, Destination = jsDst }, default));
    }

    [TestMethod]
    public void ToolCoverageToXmlCommand_Validate_ChecksRequired()
    {
        Assert.AreEqual("Settings are required.", ToolCoverageToXmlCommand.Validate(null));
        Assert.AreEqual("--coverage is required.", ToolCoverageToXmlCommand.Validate(new ToolCoverageToXmlCommandArgs()));
        Assert.AreEqual("--xml is required.", ToolCoverageToXmlCommand.Validate(new ToolCoverageToXmlCommandArgs { Coverage = "a.coverage" }));
        Assert.IsNull(ToolCoverageToXmlCommand.Validate(new ToolCoverageToXmlCommandArgs { Coverage = "a.coverage", Xml = "out.xml" }));
    }

    [TestMethod]
    public async Task ToolCoverageToXmlCommand_ValidatesAndInvokesProcess()
    {
        var cmd = new ToolCoverageToXmlCommand();
        Assert.AreEqual(ExitCodes.ValidationError, await cmd.ExecuteAsync(null!, new ToolCoverageToXmlCommandArgs(), default));
        Assert.AreEqual(ExitCodes.RuntimeError, await cmd.ExecuteAsync(null!, new ToolCoverageToXmlCommandArgs
        {
            Coverage = Path.Combine(_tempDir, "missing.coverage"),
            Xml = Path.Combine(_tempDir, "out.xml")
        }, default));

        var cov = Path.Combine(_tempDir, "test.coverage");
        File.WriteAllText(cov, "stub");
        var xml = Path.Combine(_tempDir, "sub", "out.xml");

        ProcessStartInfo? captured = null;
        TaskCoverageToXml.Run(cov, xml, "a.dll", psi =>
        {
            captured = psi;
            return (0, "ok", "");
        });

        Assert.IsNotNull(captured);
        Assert.AreEqual("dotnet-coverage", captured!.FileName);
        StringAssert.Contains(captured.Arguments, $"merge \"{cov}\" --output \"{xml}\" --output-format xml");
        Assert.IsTrue(Directory.Exists(Path.GetDirectoryName(xml)));

        // Non-zero exit code throws with stderr/stdout message
        var err = Assert.ThrowsExactly<InvalidOperationException>(() =>
            TaskCoverageToXml.Run(cov, xml, null, _ => (2, "", "bad coverage file")));
        StringAssert.Contains(err.Message, "bad coverage file");

        // Process starter returning null throws install guidance
        var nullStartErr = Assert.ThrowsExactly<InvalidOperationException>(() =>
            TaskCoverageToXml.StartDotNetCoverage(new ProcessStartInfo("dotnet-coverage"), _ => null!));
        StringAssert.Contains(nullStartErr.Message, "dotnet tool install -g dotnet-coverage");
    }
}
