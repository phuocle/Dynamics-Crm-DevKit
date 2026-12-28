#nullable enable
using DynamicsCrm.DevKit.Cli.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Tasks;

[TestClass]
public sealed class TaskPcfValidateProjectTests
{
    private string _dir = "";

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "devkit-pcf-val-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    [TestMethod]
    public void ValidateProject_CoversInvalidAndValidProjectLayouts()
    {
        Assert.IsFalse(TaskPcf.ValidateProject("").IsValid);
        Assert.IsFalse(TaskPcf.ValidateProject("   ").IsValid);
        Assert.IsFalse(TaskPcf.ValidateProject(Path.Combine(_dir, "does_not_exist")).IsValid);

        // Missing package.json
        Assert.IsFalse(TaskPcf.ValidateProject(_dir).IsValid);

        // Non-object package.json
        File.WriteAllText(Path.Combine(_dir, "package.json"), "[]");
        Assert.IsFalse(TaskPcf.ValidateProject(_dir).IsValid);

        // Invalid JSON package.json
        File.WriteAllText(Path.Combine(_dir, "package.json"), "{bad");
        Assert.IsFalse(TaskPcf.ValidateProject(_dir).IsValid);

        // Valid package.json but missing ControlManifest.Input.xml
        File.WriteAllText(Path.Combine(_dir, "package.json"), """{"name":"sample-pcf"}""");
        Assert.IsFalse(TaskPcf.ValidateProject(_dir).IsValid);

        // Add ControlManifest.Input.xml in nested folder
        var ctrlDir = Path.Combine(_dir, "SampleControl");
        Directory.CreateDirectory(ctrlDir);
        File.WriteAllText(Path.Combine(ctrlDir, "ControlManifest.Input.xml"),
            """<manifest><control namespace="Sample" constructor="SampleControl" version="1.0.0" display-name-key="Sample" description-key="Desc" control-type="standard"><property name="val" display-name-key="Val" of-type="SingleLine.Text" usage="bound" required="true"/></control></manifest>""");
        var ok = TaskPcf.ValidateProject(_dir);
        Assert.IsTrue(ok.IsValid, ok.ErrorMessage);
    }
}
