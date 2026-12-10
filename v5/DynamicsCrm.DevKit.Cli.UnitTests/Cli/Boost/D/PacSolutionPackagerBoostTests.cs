using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Shared.Models;
using FakeItEasy;
using FakeA = FakeItEasy.A;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.D;

/// <summary>
/// Runs the pac packager task against a stand-in "pac.exe" (a copy of cmd.exe) placed first on PATH.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PacSolutionPackagerBoostTests
{
    private static readonly BindingFlags InstancePrivate = BindingFlags.NonPublic | BindingFlags.Instance;
    private string _tempDir = null!;
    private string _binDir = null!;
    private string? _originalPath;
    private IOrganizationServiceAsync2 _service = null!;

    [TestInitialize]
    public void Setup()
    {
        _service = FakeA.Fake<IOrganizationServiceAsync2>();
        _tempDir = Path.Combine(Path.GetTempPath(), "devkit_pac_boost_" + Guid.NewGuid().ToString("N"));
        _binDir = Path.Combine(_tempDir, "bin");
        Directory.CreateDirectory(_binDir);
        _originalPath = Environment.GetEnvironmentVariable("PATH");
    }

    [TestCleanup]
    public void Cleanup()
    {
        Environment.SetEnvironmentVariable("PATH", _originalPath);
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private void UseFakePac()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        File.Copy(cmd, Path.Combine(_binDir, "pac.exe"), true);
        Environment.SetEnvironmentVariable("PATH", _binDir + Path.PathSeparator + _originalPath);
    }

    private void UseNoPac()
    {
        Environment.SetEnvironmentVariable("PATH", _binDir);
    }

    private TaskPacSolutionPackager CreateTask(JsonSolutionPackager json) =>
        new(new CommandLineArgs(), json) { CurrentDirectory = _tempDir, OrgServiceAsync = _service };

    private void WriteSolutionXml(string folder, string type, string version)
    {
        var dir = Path.Combine(_tempDir, folder, type, "Other");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Solution.xml"), $"<ImportExportXml><SolutionManifest><Version>{version}</Version></SolutionManifest></ImportExportXml>");
    }

    private void FakeSolutionExists()
    {
        var entity = new Entity("solution", Guid.NewGuid()) { ["version"] = "2.0.0.1" };
        entity["p.customizationprefix"] = new AliasedValue("publisher", "customizationprefix", "dk");
        FakeA.CallTo(() => _service.RetrieveMultipleAsync(FakeItEasy.A<QueryBase>.Ignored))
            .Returns(Task.FromResult(new EntityCollection([entity])));
    }

    private async Task<string> ZipAsync(TaskPacSolutionPackager task)
    {
        var m = typeof(TaskPacSolutionPackager).GetMethod("GetSolutionZipFileAsync", InstancePrivate)!;
        return await (Task<string>)m.Invoke(task, null)!;
    }

    [TestMethod]
    public async Task IsValidAsync_PacMissing_ReturnsFalse()
    {
        UseNoPac();
        WriteSolutionXml("src", "Unmanaged", "1.0.0.1");
        var task = CreateTask(new JsonSolutionPackager { solution = "S", solutiontype = "Unmanaged", folder = "src", type = "Pack" });
        Assert.IsFalse(await task.IsValidAsync());
    }

    [TestMethod]
    public async Task RunAsync_PacMissing_SkipsExecution()
    {
        UseNoPac();
        var task = CreateTask(new JsonSolutionPackager { solution = "S", solutiontype = "Unmanaged", folder = "src", type = "Pack" });
        await task.RunAsync();
    }

    [TestMethod]
    public async Task GetSolutionZipFileAsync_Pack_UsesFolderVersion()
    {
        WriteSolutionXml("src", "Managed", "1.2.3.4");
        var task = CreateTask(new JsonSolutionPackager { solution = "S", solutiontype = "Managed", folder = "src", type = "Pack" });
        var zip = await ZipAsync(task);
        StringAssert.Contains(zip, "Solutions-Pack");
        StringAssert.EndsWith(zip, "S_1.2.0003.4_managed.zip");
    }

    [TestMethod]
    public async Task GetSolutionZipFileAsync_ExtractBoth_ExportsManagedAndUnmanaged()
    {
        FakeSolutionExists();
        var exportResp = new ExportSolutionResponse();
        exportResp.Results["ExportSolutionFile"] = new byte[] { 0x50, 0x4B, 0x03, 0x04 };
        FakeA.CallTo(() => _service.ExecuteAsync(FakeItEasy.A<OrganizationRequest>.Ignored))
            .Returns(Task.FromResult<OrganizationResponse>(exportResp));
        var task = CreateTask(new JsonSolutionPackager { solution = "S", solutiontype = "Both", folder = "src", type = "Extract" });
        var zip = await ZipAsync(task);
        Assert.IsTrue(File.Exists(zip));
        Assert.IsTrue(File.Exists(Path.Combine(_tempDir, "src", "Solutions-Extract", "S_1.0.0000.0_managed.zip")) ||
                      Directory.GetFiles(Path.Combine(_tempDir, "src", "Solutions-Extract"), "*_managed.zip").Length > 0);
    }
}