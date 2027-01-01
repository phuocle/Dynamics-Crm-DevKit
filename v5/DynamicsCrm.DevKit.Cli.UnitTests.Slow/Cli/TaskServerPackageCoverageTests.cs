using DynamicsCrm.DevKit.Cli.Tasks;
using DynamicsCrm.DevKit.Cli.Tasks.Server;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Mono.Cecil;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli;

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
    public void NugetPackageHelper_InspectsAndSelectsAssemblyInMemoryOffline()
    {
        var repositoryRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var package = Path.Combine(repositoryRoot, "DynamicsCrm.DevKit.Tests", "TestAllInOne", "Dev.AllInOne.SolutionPackager", "all_in_one", "Both", "pluginpackages", "all_Dev.AllInOne.Package", "package", "all_Dev.AllInOne.Package.nupkg");
        Assert.IsTrue(File.Exists(package), "Expected checked-in package fixture was not found.");

        var task = new TaskServer(new CommandLineArgs { Type = "servers", Profile = "p" }, new Json
        {
            servers = new List<JsonServer> { new() { profile = "p", folder = "plugins", solution = "solution" } }
        }) { CurrentDirectory = _root };
        var method = typeof(TaskServer).GetMethod("InspectNugetIntoCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var inspected = (InspectedAssemblyInfo)method.Invoke(task, new object[] { package })!;

        Assert.IsNotNull(inspected);
        Assert.AreEqual("Dev.AllInOne.Package.dll", Path.GetFileName(inspected.FilePath));
        Assert.AreEqual("Dev.AllInOne.Package", inspected.Name);
        Assert.IsNotNull(inspected.RawBytes);
        Assert.IsTrue(inspected.RawBytes.Length > 0);
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "plugins", "DynamicsCrm.DevKit.Cli.Temp")));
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

        var mainDllBytes = CreateMinimalAssemblyBytes("Abiz.UnionHub.Server3", new Version(1, 0, 0, 0));
        var dep1Bytes = CreateMinimalAssemblyBytes("SixLabors.ImageSharp", new Version(1, 0, 0, 0));
        var dep2Bytes = CreateMinimalAssemblyBytes("SixLabors.Fonts", new Version(1, 0, 0, 0));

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
            AddBytesEntry(archive, "lib/net462/Abiz.UnionHub.Server3.dll", mainDllBytes);
            AddEntry(archive, "lib/net462/Abiz.UnionHub.Server3.pdb", "fake-pdb");
            AddBytesEntry(archive, "lib/net462/SixLabors.ImageSharp.dll", dep1Bytes);
            AddBytesEntry(archive, "lib/net462/SixLabors.Fonts.dll", dep2Bytes);
        }

        var task = new TaskServer(new CommandLineArgs { Type = "servers", Profile = "DEBUG" }, new Json
        {
            servers = new List<JsonServer> { new() { profile = "DEBUG", folder = @"bin\Debug", solution = "abiz_union_hub" } }
        }) { CurrentDirectory = projectDir };

        var method = typeof(TaskServer).GetMethod("InspectNugetIntoCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var inspected = (InspectedAssemblyInfo)method.Invoke(task, new object[] { nupkgPath })!;

        Assert.IsNotNull(inspected);
        Assert.AreEqual("Abiz.UnionHub.Server3.dll", Path.GetFileName(inspected.FilePath));
        Assert.AreEqual("Abiz.UnionHub.Server3", inspected.Name);
        Assert.IsFalse(Directory.Exists(Path.Combine(debugDir, "DynamicsCrm.DevKit.Cli.Temp")));
    }

    private static byte[] CreateMinimalAssemblyBytes(string name, Version version)
    {
        using var asm = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(name, version), name, ModuleKind.Dll);
        using var ms = new MemoryStream();
        asm.Write(ms);
        return ms.ToArray();
    }

    private static void AddEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(content);
    }

    private static void AddBytesEntry(ZipArchive archive, string entryName, byte[] content)
    {
        var entry = archive.CreateEntry(entryName);
        using var stream = entry.Open();
        stream.Write(content, 0, content.Length);
    }
}
