using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli;

[TestClass]
public sealed class TaskServerPackageCoverageTests
{
    private string _root = null!;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "DevKitCli_TaskServerPackage", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [TestMethod]
    public void NugetPackageHelper_ExtractsAndSelectsAssemblyOffline()
    {
        var repositoryRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var package = Path.Combine(repositoryRoot, "DynamicsCrm.DevKit.Tests", "TestAllInOne", "Dev.AllInOne.SolutionPackager", "all_in_one", "Both", "pluginpackages", "all_Dev.AllInOne.Package", "package", "all_Dev.AllInOne.Package.nupkg");
        Assert.IsTrue(File.Exists(package), "Expected checked-in package fixture was not found.");

        var task = new TaskServer(new CommandLineArgs { Type = "servers", Profile = "p" }, new Json
        {
            servers = new List<JsonServer> { new() { profile = "p", folder = "plugins", solution = "solution" } }
        }) { CurrentDirectory = _root };
        var method = typeof(TaskServer).GetMethod("GetDllFileFromNugetPackage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var dll = (string)method.Invoke(task, new object[] { package })!;

        Assert.IsFalse(string.IsNullOrEmpty(dll));
        Assert.AreEqual("Dev.AllInOne.Package.dll", Path.GetFileName(dll));
        Assert.IsTrue(File.Exists(dll));
        Assert.IsTrue(Directory.GetFiles(_root, "*.dll", SearchOption.AllDirectories).Length > 0);
    }

    [TestMethod]
    public void NugetPackageHelper_ResolvesMainDll_WhenFolderContainsPackageIdAndPackageHasPdbAndDependencies()
    {
        // Reproduces real-world layout: folder path itself contains PackageId,
        // filename uses normalized 3-part version (1.0.0) while nuspec uses 4-part (1.0.0.0),
        // and lib/net462 contains .dll, .pdb, and third-party dependency .dlls.
        var projectDir = Path.Combine(_root, "Abiz.UnionHub.Server3");
        var debugDir = Path.Combine(projectDir, "bin", "Debug");
        Directory.CreateDirectory(debugDir);
        var nupkgPath = Path.Combine(debugDir, "Abiz.UnionHub.Server3.1.0.0.nupkg");

        using (var archive = ZipFile.Open(nupkgPath, ZipArchiveMode.Create))
        {
            AddEntry(archive, "Abiz.UnionHub.Server3.nuspec", """
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>Abiz.UnionHub.Server3</id>
                    <version>1.0.0.0</version>
                    <authors>Abiz</authors>
                    <description>Plugin package</description>
                  </metadata>
                </package>
                """);
            AddEntry(archive, "lib/net462/Abiz.UnionHub.Server3.dll", "fake-main-dll");
            AddEntry(archive, "lib/net462/Abiz.UnionHub.Server3.pdb", "fake-pdb");
            AddEntry(archive, "lib/net462/SixLabors.ImageSharp.dll", "fake-dep-1");
            AddEntry(archive, "lib/net462/SixLabors.Fonts.dll", "fake-dep-2");
        }

        var task = new TaskServer(new CommandLineArgs { Type = "servers", Profile = "DEBUG" }, new Json
        {
            servers = new List<JsonServer> { new() { profile = "DEBUG", folder = @"bin\Debug", solution = "abiz_union_hub" } }
        }) { CurrentDirectory = projectDir };

        var method = typeof(TaskServer).GetMethod("GetDllFileFromNugetPackage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var dll = (string)method.Invoke(task, new object[] { nupkgPath })!;

        Assert.IsFalse(string.IsNullOrEmpty(dll));
        Assert.AreEqual("Abiz.UnionHub.Server3.dll", Path.GetFileName(dll));
        Assert.IsTrue(File.Exists(dll));
    }

    private static void AddEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }
}
