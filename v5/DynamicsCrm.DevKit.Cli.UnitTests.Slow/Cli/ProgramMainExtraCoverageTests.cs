using DynamicsCrm.DevKit.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Spectre.Console;
using System;
using System.IO;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli;

/// <summary>
/// Wave-2 entry-point coverage: Program.Main dispatch paths that run the
/// CommandApp Configure lambda ('new-item list', 'generator --help'), the
/// removed-'devkit new' guard, and the DEVKIT_NO_COLOR project-.env plain
/// mode detection (IsPlainFromProjectEnvironment). The .env probe uses an
/// isolated temp root OUTSIDE the repository tree because ProjectEnvironment
/// walks up from the current directory to the drive root.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ProgramMainExtraCoverageTests
{
    [TestMethod]
    public async Task Main_NewCommand_Removed_ReportsTheSplitAndReturnsOne()
    {
        // 'devkit new' was removed — the error branch returns 1 directly.
        var exit = await Program.Main(new[] { "new" });
        Assert.AreEqual(1, exit, "'devkit new' reports the scaffold split and exits 1.");
        SpectreLog.IsPlain = false;
    }

    [TestMethod]
    public async Task Main_NewItemList_RunsTheCommandAppConfigureLambda()
    {
        // A real command dispatch: the Configure lambda (every AddCommand)
        // runs and the CommandApp executes 'new-item list' offline.
        var exit = await Program.Main(new[] { "new-item", "list" });
        Assert.AreEqual(0, exit, "'new-item list' is an offline catalog print.");
    }

    [TestMethod]
    public async Task Main_GeneratorHelp_RunsConfigureAndShowsCommandHelp()
    {
        var exit = await Program.Main(new[] { "generator", "--help" });
        Assert.AreEqual(0, exit, "command help exits 0.");
    }

    [TestMethod]
    [DataRow("server", "help")]
    [DataRow("server", "--help")]
    [DataRow("server", "-h")]
    [DataRow("generator", "help")]
    [DataRow("mcp", "--help")]
    public async Task Main_SubcommandHelp_PrintsPlainHeaderOnce(string command, string help)
    {
        var (exitCode, output) = await RunCliAsync(command, "--plain", help);
        Assert.AreEqual(0, exitCode);
        StringAssert.Contains(output, "| DynamicsCrm.DevKit.Cli ");
        StringAssert.Contains(output, "DESCRIPTION:");
        Assert.IsTrue(output.IndexOf("| DynamicsCrm.DevKit.Cli ", StringComparison.Ordinal) <
                      output.IndexOf("DESCRIPTION:", StringComparison.Ordinal));
        Assert.AreEqual(output.IndexOf("| DynamicsCrm.DevKit.Cli ", StringComparison.Ordinal),
                        output.LastIndexOf("| DynamicsCrm.DevKit.Cli ", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("generator")]
    [DataRow("server")]
    [DataRow("plugin")]
    [DataRow("workflow")]
    [DataRow("dataprovider")]
    [DataRow("datasource")]
    [DataRow("webresource")]
    [DataRow("downloadwebresource")]
    [DataRow("modelbuilder")]
    [DataRow("proxytype")]
    [DataRow("solution")]
    [DataRow("legacy-solution")]
    [DataRow("report")]
    [DataRow("downloadreport")]
    [DataRow("uploadreport")]
    public async Task Main_BareCommand_PrintsHelp(string command)
    {
        var (exitCode, output) = await RunCliAsync(command, "--plain");
        Assert.AreEqual(0, exitCode);
        StringAssert.Contains(output, "DESCRIPTION:");
        StringAssert.Contains(output, $"devkit {command}");
        StringAssert.Contains(output, "OPTIONS:");
    }

    [TestMethod]
    public void BareHelpDispatch_PreservesMcpWizardsAndExplicitArguments()
    {
        Assert.IsFalse(Program.ShouldShowBareCommandHelp(new[] { "server", "--profile", "help" }));
        Assert.IsFalse(Program.ShouldShowBareCommandHelp(new[] { "unknown" }));
        Assert.IsTrue(Program.ShouldShowBareCommandHelp(new[] { "SERVER" }));
    }
    [TestMethod]
    [DataRow("new-item")]
    [DataRow("new-project")]
    [DataRow("mcp")]
    public void BareScaffoldHelp_UsesNearestProjectEnvironment(string command)
    {
        var root = Path.Combine(Path.GetTempPath(), "DevKitCli_ScaffoldEnv_" + Guid.NewGuid().ToString("N"));
        var child = Path.Combine(root, "child");
        Directory.CreateDirectory(child);
        try
        {
            Assert.IsTrue(Program.ShouldShowBareCommandHelp(new[] { command }, child));
            File.WriteAllText(Path.Combine(root, ".env"), "DEVKIT_AUTH_TYPE=ClientSecret\n");
            Assert.IsFalse(Program.ShouldShowBareCommandHelp(new[] { command }, child));
            File.WriteAllText(Path.Combine(child, ".env"), "DEVKIT_NO_COLOR=1\n");
            Assert.IsTrue(Program.ShouldShowBareCommandHelp(new[] { command }, child), "Nearest .env wins.");
            File.WriteAllText(Path.Combine(child, ".env"), "DEVKIT_CONNECTION=AuthType=OAuth;\n");
            Assert.IsFalse(Program.ShouldShowBareCommandHelp(new[] { command }, child));
            Assert.IsFalse(Program.ShouldShowBareCommandHelp(new[] { command, "list" }, child));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
    [TestMethod]
    public async Task Main_McpSetupGuide_DoesNotPrintHeader()
    {
        var (exitCode, output) = await RunCliAsync("mcp", "--plain", "--setup-guide");
        Assert.AreEqual(0, exitCode);
        StringAssert.Contains(output, "DevKit MCP Setup Guide");
        Assert.IsFalse(output.Contains("| DynamicsCrm.DevKit.Cli "));

        var (promptsExit, promptsOutput) = await RunCliAsync("mcp", "--plain", "--prompts");
        Assert.AreEqual(0, promptsExit);
        StringAssert.Contains(promptsOutput, "DevKit MCP Prompts (9)");
        Assert.IsFalse(promptsOutput.Contains("| DynamicsCrm.DevKit.Cli "));
    }

    [TestMethod]
    public async Task Main_RootAndMcpHelp_IncludeEnvOptionAndFallbackGuidance()
    {
        var (rootExit, rootOutput) = await RunCliAsync("help", "--plain");
        Assert.AreEqual(0, rootExit);
        StringAssert.Contains(rootOutput, "devkit <command> [options]");
        StringAssert.Contains(rootOutput, "devkit <command> --help");
        StringAssert.Contains(rootOutput, "Search starts at the resolved --json file's directory");
        StringAssert.Contains(rootOutput, "MCP .env mode searches upward from the server's working directory.");
        StringAssert.Contains(rootOutput, "MCP server (14 tools, 4 resources, 9 prompts)");
        StringAssert.Contains(rootOutput, "devkit mcp --prompts");
        StringAssert.Contains(rootOutput, "One server in .env mode can serve multiple env groups.");
        StringAssert.Contains(rootOutput, "--plain, --dry-run, --bypass-elicitation and --as-user");
        StringAssert.Contains(rootOutput, "devkit mcp devkit-codex --env org-b");
        Assert.IsFalse(rootOutput.Contains("--sdk-login"));
        Assert.IsFalse(rootOutput.Contains("--profile PROD"));

        var (mcpHelpExit, mcpHelpOutput) = await RunCliAsync("mcp", "help", "--plain");
        Assert.AreEqual(0, mcpHelpExit);
        StringAssert.Contains(mcpHelpOutput, "over stdio only");
        StringAssert.Contains(mcpHelpOutput, "--env");
        StringAssert.Contains(mcpHelpOutput, "--plain");
        StringAssert.Contains(mcpHelpOutput, "devkit mcp devkit-codex --env org-b");
        StringAssert.Contains(mcpHelpOutput, "devkit mcp --prompts");
        StringAssert.Contains(mcpHelpOutput, "devkit mcp --auth FromPac");
        StringAssert.Contains(mcpHelpOutput, "devkit mcp devkit-codex --auth FromPac --pacprofile PAC_PROFILE_NAME --dry-run");
        Assert.IsFalse(mcpHelpOutput.Contains("--json"));
        Assert.IsFalse(mcpHelpOutput.Contains("--profile"));
        Assert.IsFalse(mcpHelpOutput.Contains("--sdk-login"));
        Assert.IsFalse(mcpHelpOutput.Contains("--transport"));

        // '--env help' treats 'help' as the option value for --env, not as a help alias.
        var (envHelpExit, envHelpOutput) = await RunCliAsync("mcp", "--plain", "--env", "help");
        Assert.AreNotEqual(0, envHelpExit);
        StringAssert.Contains(envHelpOutput, "--env cannot be combined");
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("help")]
    public async Task Main_McpParserHelp_BypassesEnvSelectorValidation(string selector)
    {
        var (exitCode, output) = await RunCliAsync("mcp", "--env", selector, "--help", "--plain");
        Assert.AreEqual(0, exitCode);
        StringAssert.Contains(output, "DESCRIPTION:");
        StringAssert.Contains(output, "--env");
        Assert.IsFalse(output.Contains("Invalid --env value"));
    }

    private static async Task<(int ExitCode, string Output)> RunCliAsync(params string[] args)
    {
        var prevOut = Console.Out;
        var prevErr = Console.Error;
        var prevAnsi = AnsiConsole.Console;
        var prevPlain = SpectreLog.IsPlain;
        using var writer = new StringWriter();
        var synced = TextWriter.Synchronized(writer);
        try
        {
            SpectreLog.IsPlain = false;
            Console.SetOut(synced);
            Console.SetError(synced);
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.No,
                Interactive = InteractionSupport.No,
                Out = new AnsiConsoleOutput(synced)
            });
            var exitCode = await Program.Main(args);
            synced.Flush();
            return (exitCode, writer.ToString());
        }
        finally
        {
            SpectreLog.IsPlain = prevPlain;
            AnsiConsole.Console = prevAnsi;
            Console.SetOut(prevOut);
            Console.SetError(prevErr);
        }
    }
    // ────────────────────────────────────────────────────────────────────
    // IsPlainFromProjectEnvironment — the DEVKIT_NO_COLOR project-.env probe.
    // ────────────────────────────────────────────────────────────────────

    private string _originalCwd = null!;

    private string NewIsolatedTempRoot()
    {
        // The .env walk-up goes to the drive root: the fixture must live
        // OUTSIDE the repository tree so no repo-level .env is found.
        var root = Path.Combine(Path.GetTempPath(), "DevKitCli_PlainEnv_" + Guid.NewGuid().ToString("N"), "work");
        Directory.CreateDirectory(root);
        return root;
    }

    [TestMethod]
    public void IsPlainFromProjectEnvironment_NoEnvFile_ReturnsFalse()
    {
        _originalCwd = Directory.GetCurrentDirectory();
        var root = NewIsolatedTempRoot();
        try
        {
            Directory.SetCurrentDirectory(root);
            Assert.IsFalse(Program.IsPlainFromProjectEnvironment(), "no .env on the walk-up — rich output stays.");
        }
        finally
        {
            Directory.SetCurrentDirectory(_originalCwd);
            Directory.Delete(Path.GetDirectoryName(root)!, true);
        }
    }

    [TestMethod]
    public async Task Main_EnvFileWithNoColor_SwitchesToPlainMode()
    {
        _originalCwd = Directory.GetCurrentDirectory();
        var root = NewIsolatedTempRoot();
        try
        {
            Directory.SetCurrentDirectory(root);
            File.WriteAllText(Path.Combine(root, ProjectEnvironment.FileName), "DEVKIT_NO_COLOR=1\n");
            Assert.IsTrue(Program.IsPlainFromProjectEnvironment(), "DEVKIT_NO_COLOR in the project .env enables plain mode.");

            // Through Main: the probe branch runs before the help dispatch.
            var exit = await Program.Main(Array.Empty<string>());
            Assert.AreEqual(0, exit);
            Assert.IsTrue(SpectreLog.IsPlain, "Main switched the logger to plain mode from the project .env.");
            SpectreLog.IsPlain = false;
        }
        finally
        {
            SpectreLog.IsPlain = false;
            Directory.SetCurrentDirectory(_originalCwd);
            Directory.Delete(Path.GetDirectoryName(root)!, true);
        }
    }

    [TestMethod]
    public void IsPlainFromProjectEnvironment_EmptyNoColorValue_ReturnsFalse()
    {
        _originalCwd = Directory.GetCurrentDirectory();
        var root = NewIsolatedTempRoot();
        try
        {
            Directory.SetCurrentDirectory(root);
            File.WriteAllText(Path.Combine(root, ProjectEnvironment.FileName), "DEVKIT_NO_COLOR=\n");
            Assert.IsFalse(Program.IsPlainFromProjectEnvironment(), "a whitespace value does not enable plain mode.");
        }
        finally
        {
            Directory.SetCurrentDirectory(_originalCwd);
            Directory.Delete(Path.GetDirectoryName(root)!, true);
        }
    }

    // NOTE (skipped branch): the catch inside IsPlainFromProjectEnvironment
    // (ProjectEnvironment.Read/FindFile throwing) has no reachable trigger —
    // FindFile catches its own IO failures and Read parses plain text, so a
    // deterministic fixture cannot force it. Left uncovered by design.
}
