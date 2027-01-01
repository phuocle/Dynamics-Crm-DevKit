#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Services.Ai;
using DynamicsCrm.DevKit.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Spectre.Console;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Commands;

[TestClass]
[DoNotParallelize]
public sealed class AiInitCommandTests
{
    private static string CreateTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"devkit-ai-init-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }

    [TestMethod]
    public void DefaultInit_AllClients_EmptyFolderWithSolution_GeneratesAll5ValidConfigsAndPointersAndPrompts()
    {
        var dir = CreateTempDir("all");
        try
        {
            var result = AiWorkspaceScaffoldService.Execute(new AiInitOptions
            {
                Directory = dir,
                SolutionUniqueName = "contoso_app"
            });

            Assert.AreEqual("contoso_app", result.Workspace.SolutionUniqueName);
            Assert.AreEqual("contoso", result.Workspace.PublisherPrefix);
            Assert.IsTrue(result.Warnings.Any(w => w.Contains(".gitignore", StringComparison.OrdinalIgnoreCase)));

            // 1. Antigravity: .agents/plugins/devkit/mcp_config.json + plugin.json
            var antiMcpPath = Path.Combine(dir, ".agents", "plugins", "devkit", "mcp_config.json");
            var antiPluginPath = Path.Combine(dir, ".agents", "plugins", "devkit", "plugin.json");
            Assert.IsTrue(File.Exists(antiMcpPath));
            Assert.IsTrue(File.Exists(antiPluginPath));

            var antiMcp = JsonNode.Parse(File.ReadAllText(antiMcpPath))!.AsObject();
            var antiEntry = antiMcp["mcpServers"]!["dynamicscrm-devkit"]!.AsObject();
            Assert.AreEqual("devkit", antiEntry["command"]!.GetValue<string>());
            CollectionAssert.AreEqual(
                new[] { "mcp", "devkit-antigravity" },
                antiEntry["args"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
            Assert.AreEqual(600, antiEntry["timeoutSeconds"]!.GetValue<int>());
            Assert.IsTrue(antiEntry["tools"]!["get_context"]!["eager"]!.GetValue<bool>());

            var antiPlugin = JsonNode.Parse(File.ReadAllText(antiPluginPath))!.AsObject();
            Assert.AreEqual("devkit", antiPlugin["name"]!.GetValue<string>());
            var suggestedPrompts = antiPlugin["suggestedPrompts"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
            CollectionAssert.AreEqual(McpClientConfigBuilder.AntigravitySuggestedPrompts.ToArray(), suggestedPrompts);

            // 2. Codex: .codex/config.toml
            var codexPath = Path.Combine(dir, ".codex", "config.toml");
            Assert.IsTrue(File.Exists(codexPath));
            var codexToml = File.ReadAllText(codexPath);
            StringAssert.Contains(codexToml, "[mcp_servers.dynamicscrm-devkit]");
            StringAssert.Contains(codexToml, "command = \"devkit\"");
            StringAssert.Contains(codexToml, "args = [\"mcp\", \"devkit-codex\"]");
            StringAssert.Contains(codexToml, "startup_timeout_sec = 20");
            StringAssert.Contains(codexToml, "tool_timeout_sec = 600");

            // 3. Claude Code: .mcp.json + CLAUDE.md
            var claudeMcpPath = Path.Combine(dir, ".mcp.json");
            var claudeMdPath = Path.Combine(dir, "CLAUDE.md");
            Assert.IsTrue(File.Exists(claudeMcpPath));
            Assert.IsTrue(File.Exists(claudeMdPath));
            var claudeMcp = JsonNode.Parse(File.ReadAllText(claudeMcpPath))!.AsObject();
            var claudeEntry = claudeMcp["mcpServers"]!["dynamicscrm-devkit"]!.AsObject();
            Assert.AreEqual("devkit", claudeEntry["command"]!.GetValue<string>());
            CollectionAssert.AreEqual(
                new[] { "mcp", "devkit-claude" },
                claudeEntry["args"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
            Assert.AreEqual(600000, claudeEntry["timeout"]!.GetValue<int>());
            StringAssert.Contains(File.ReadAllText(claudeMdPath), "AGENTS.md");

            // 4. ZCode: .zcode/config.json
            var zcodePath = Path.Combine(dir, ".zcode", "config.json");
            Assert.IsTrue(File.Exists(zcodePath));
            var zcode = JsonNode.Parse(File.ReadAllText(zcodePath))!.AsObject();
            var zcodeEntry = zcode["mcp"]!["servers"]!["dynamicscrm-devkit"]!.AsObject();
            Assert.AreEqual("stdio", zcodeEntry["type"]!.GetValue<string>());
            Assert.AreEqual("devkit", zcodeEntry["command"]!.GetValue<string>());
            CollectionAssert.AreEqual(
                new[] { "mcp", "devkit-zcode" },
                zcodeEntry["args"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
            Assert.AreEqual(600000, zcodeEntry["timeoutMs"]!.GetValue<int>());

            // 5. GitHub Copilot: .vscode/mcp.json + .github/copilot-instructions.md
            var copilotMcpPath = Path.Combine(dir, ".vscode", "mcp.json");
            var copilotMdPath = Path.Combine(dir, ".github", "copilot-instructions.md");
            Assert.IsTrue(File.Exists(copilotMcpPath));
            Assert.IsTrue(File.Exists(copilotMdPath));
            var copilot = JsonNode.Parse(File.ReadAllText(copilotMcpPath))!.AsObject();
            var copilotEntry = copilot["servers"]!["dynamicscrm-devkit"]!.AsObject();
            Assert.AreEqual("stdio", copilotEntry["type"]!.GetValue<string>());
            Assert.AreEqual("devkit", copilotEntry["command"]!.GetValue<string>());
            CollectionAssert.AreEqual(
                new[] { "mcp", "devkit-copilot" },
                copilotEntry["args"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
            StringAssert.Contains(File.ReadAllText(copilotMdPath), "AGENTS.md");

            // 6. Managed AGENTS.md + .env.example (and never creates .env!)
            var agentsPath = Path.Combine(dir, "AGENTS.md");
            Assert.IsTrue(File.Exists(agentsPath));
            var agentsText = File.ReadAllText(agentsPath);
            StringAssert.Contains(agentsText, "<!-- BEGIN DEVKIT MANAGED: DO NOT EDIT INSIDE THIS BLOCK");
            StringAssert.Contains(agentsText, "<!-- END DEVKIT MANAGED -->");
            StringAssert.Contains(agentsText, "## Project-Specific Rules");
            StringAssert.Contains(agentsText, "contoso_app");
            StringAssert.Contains(agentsText, "contoso_");

            Assert.IsTrue(File.Exists(Path.Combine(dir, ".env.example")));
            Assert.IsFalse(File.Exists(Path.Combine(dir, ".env")));

            // 7. Built-in MCP prompt skills exported into .agents/plugins/devkit/skills
            var expectedPromptCount = DevKitPromptCatalog.GetCatalog().Count;
            var exportedSkillsDir = Path.Combine(dir, ".agents", "plugins", "devkit", "skills");
            Assert.IsTrue(Directory.Exists(exportedSkillsDir));
            var exportedSkillFiles = Directory.GetFiles(exportedSkillsDir, "SKILL.md", SearchOption.AllDirectories);
            Assert.AreEqual(expectedPromptCount, exportedSkillFiles.Length);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [TestMethod]
    public void SafeMerge_PrePopulatedJsonAndTomlConfigs_PreservesExistingServersAndAddsDevKit()
    {
        var dir = CreateTempDir("merge");
        try
        {
            // Pre-populate .mcp.json
            File.WriteAllText(Path.Combine(dir, ".mcp.json"), """
                {
                  "mcpServers": {
                    "github": {
                      "command": "npx",
                      "args": ["-y", "@modelcontextprotocol/server-github"]
                    }
                  },
                  "customSetting": true
                }
                """);

            // Pre-populate .vscode/mcp.json
            Directory.CreateDirectory(Path.Combine(dir, ".vscode"));
            File.WriteAllText(Path.Combine(dir, ".vscode", "mcp.json"), """
                {
                  "servers": {
                    "filesystem": {
                      "type": "stdio",
                      "command": "npx",
                      "args": ["-y", "@modelcontextprotocol/server-filesystem", "."]
                    }
                  }
                }
                """);

            // Pre-populate .zcode/config.json
            Directory.CreateDirectory(Path.Combine(dir, ".zcode"));
            File.WriteAllText(Path.Combine(dir, ".zcode", "config.json"), """
                {
                  "theme": "dark",
                  "mcp": {
                    "servers": {
                      "github": {
                        "type": "stdio",
                        "command": "npx",
                        "args": ["-y", "@modelcontextprotocol/server-github"]
                      }
                    }
                  }
                }
                """);

            // Pre-populate .codex/config.toml
            Directory.CreateDirectory(Path.Combine(dir, ".codex"));
            File.WriteAllText(Path.Combine(dir, ".codex", "config.toml"), """
                model = "o3"

                [mcp_servers.filesystem]
                command = "npx"
                args = ["-y", "@modelcontextprotocol/server-filesystem", "."]
                """);

            // Pre-populate .gitignore with .env so warning is suppressed
            File.WriteAllText(Path.Combine(dir, ".gitignore"), ".env\nbin/\nobj/\n");

            var result = AiWorkspaceScaffoldService.Execute(new AiInitOptions
            {
                Directory = dir,
                SkillsMode = AiSkillsMode.Minimal
            });

            Assert.AreEqual(0, result.Warnings.Count, "Expected zero warnings when .env is listed in .gitignore.");

            // .mcp.json has BOTH github and dynamicscrm-devkit + customSetting
            var claudeJson = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, ".mcp.json")))!.AsObject();
            Assert.IsTrue(claudeJson["customSetting"]!.GetValue<bool>());
            Assert.IsNotNull(claudeJson["mcpServers"]!["github"]);
            Assert.IsNotNull(claudeJson["mcpServers"]!["dynamicscrm-devkit"]);

            // .vscode/mcp.json has BOTH filesystem and dynamicscrm-devkit
            var vscodeJson = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, ".vscode", "mcp.json")))!.AsObject();
            Assert.IsNotNull(vscodeJson["servers"]!["filesystem"]);
            Assert.IsNotNull(vscodeJson["servers"]!["dynamicscrm-devkit"]);

            // .zcode/config.json has BOTH github and dynamicscrm-devkit + theme
            var zcodeJson = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, ".zcode", "config.json")))!.AsObject();
            Assert.AreEqual("dark", zcodeJson["theme"]!.GetValue<string>());
            Assert.IsNotNull(zcodeJson["mcp"]!["servers"]!["github"]);
            Assert.IsNotNull(zcodeJson["mcp"]!["servers"]!["dynamicscrm-devkit"]);

            // .codex/config.toml has model, [mcp_servers.filesystem], AND [mcp_servers.dynamicscrm-devkit]
            var codexToml = File.ReadAllText(Path.Combine(dir, ".codex", "config.toml"));
            StringAssert.Contains(codexToml, "model = \"o3\"");
            StringAssert.Contains(codexToml, "[mcp_servers.filesystem]");
            StringAssert.Contains(codexToml, "[mcp_servers.dynamicscrm-devkit]");

            // Re-running with --update and --env org-b updates ONLY dynamicscrm-devkit and preserves filesystem
            var updateResult = AiWorkspaceScaffoldService.Execute(new AiInitOptions
            {
                Directory = dir,
                EnvAlias = "org-b",
                SkillsMode = AiSkillsMode.Minimal,
                Update = true
            });
            var updatedToml = File.ReadAllText(Path.Combine(dir, ".codex", "config.toml"));
            StringAssert.Contains(updatedToml, "[mcp_servers.filesystem]");
            StringAssert.Contains(updatedToml, "args = [\"mcp\", \"devkit-codex\", \"--env\", \"org-b\"]");
            Assert.AreEqual(1, updatedToml.Split("[mcp_servers.dynamicscrm-devkit]").Length - 1, "Must not duplicate section on update.");
            Assert.IsTrue(updateResult.UpdatedCount >= 4);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [TestMethod]
    public void SelectedClients_AntigravityAndCodexOnly_DoesNotCreateClaudeZCodeOrCopilotFiles()
    {
        var dir = CreateTempDir("subset");
        try
        {
            Assert.IsTrue(AiWorkspaceScaffoldService.TryParseClients("antigravity,codex", out var clients, out var err), err);
            AiWorkspaceScaffoldService.Execute(new AiInitOptions
            {
                Directory = dir,
                Clients = clients,
                SkillsMode = AiSkillsMode.All
            });

            Assert.IsTrue(File.Exists(Path.Combine(dir, ".agents", "plugins", "devkit", "mcp_config.json")));
            Assert.IsTrue(File.Exists(Path.Combine(dir, ".agents", "plugins", "devkit", "plugin.json")));
            Assert.IsTrue(File.Exists(Path.Combine(dir, ".codex", "config.toml")));
            Assert.IsTrue(File.Exists(Path.Combine(dir, "AGENTS.md")));

            Assert.IsFalse(File.Exists(Path.Combine(dir, ".mcp.json")));
            Assert.IsFalse(File.Exists(Path.Combine(dir, "CLAUDE.md")));
            Assert.IsFalse(Directory.Exists(Path.Combine(dir, ".claude")));
            Assert.IsFalse(File.Exists(Path.Combine(dir, ".zcode", "config.json")));
            Assert.IsFalse(File.Exists(Path.Combine(dir, ".vscode", "mcp.json")));
            Assert.IsFalse(File.Exists(Path.Combine(dir, ".github", "copilot-instructions.md")));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [TestMethod]
    public void EnvAlias_OrgB_AppendsEnvFlagAcrossAll5ClientConfigs()
    {
        var dir = CreateTempDir("env");
        try
        {
            AiWorkspaceScaffoldService.Execute(new AiInitOptions
            {
                Directory = dir,
                EnvAlias = "org-b",
                SkillsMode = AiSkillsMode.Minimal
            });

            void AssertJsonArgs(string relPath, string[] expectedArgs, params string[] jsonPath)
            {
                JsonNode? current = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, relPath)));
                foreach (var key in jsonPath)
                    current = current![key];
                var actual = current!["args"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
                CollectionAssert.AreEqual(expectedArgs, actual, $"Mismatch in {relPath}");
            }

            AssertJsonArgs(".agents/plugins/devkit/mcp_config.json", ["mcp", "devkit-antigravity", "--env", "org-b"], "mcpServers", "dynamicscrm-devkit");
            AssertJsonArgs(".mcp.json", ["mcp", "devkit-claude", "--env", "org-b"], "mcpServers", "dynamicscrm-devkit");
            AssertJsonArgs(".zcode/config.json", ["mcp", "devkit-zcode", "--env", "org-b"], "mcp", "servers", "dynamicscrm-devkit");
            AssertJsonArgs(".vscode/mcp.json", ["mcp", "devkit-copilot", "--env", "org-b"], "servers", "dynamicscrm-devkit");

            var codexToml = File.ReadAllText(Path.Combine(dir, ".codex", "config.toml"));
            StringAssert.Contains(codexToml, "args = [\"mcp\", \"devkit-codex\", \"--env\", \"org-b\"]");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [TestMethod]
    public void AutoDetection_MockRepoWithServerWebResourceSolutionPackager_GeneratesMatchingSkillsAndSkipsPcf()
    {
        var dir = CreateTempDir("detect");
        try
        {
            // DynamicsCrm.DevKit.Cli.json
            File.WriteAllText(Path.Combine(dir, "DynamicsCrm.DevKit.Cli.json"), """
                {
                  "servers": [
                    { "profile": "DEBUG", "folder": "Contoso.Server\\bin\\Debug", "solution": "contoso_core" }
                  ],
                  "webresources": [
                    { "profile": "DEBUG", "solution": "contoso_core", "rootfolder": "Contoso.WebResource", "includefiles": ["entities\\*.min.js"] }
                  ],
                  "solutionpackagers": [
                    { "profile": "Extract-Both", "solution": "contoso_core", "folder": "Contoso.SolutionPackager" }
                  ]
                }
                """);

            // Server project
            var serverDir = Path.Combine(dir, "Contoso.Server");
            Directory.CreateDirectory(serverDir);
            File.WriteAllText(Path.Combine(serverDir, "Contoso.Server.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net462</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"DynamicsCrm.DevKit.Analyzers\" /></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(serverDir, "deploy.debug.bat"), "devkit server --profile DEBUG");
            File.WriteAllText(Path.Combine(serverDir, "deploy.debug.only.bat"), "devkit server --profile DEBUG -o");

            // WebResource project
            var wrDir = Path.Combine(dir, "Contoso.WebResource");
            Directory.CreateDirectory(Path.Combine(wrDir, "entities"));
            Directory.CreateDirectory(Path.Combine(wrDir, "lib"));
            File.WriteAllText(Path.Combine(wrDir, "lib", "devkit.js"), "// devkit");
            File.WriteAllText(Path.Combine(wrDir, "deploy.debug.bat"), "devkit webresource --profile DEBUG");

            // SolutionPackager project
            var spDir = Path.Combine(dir, "Contoso.SolutionPackager");
            Directory.CreateDirectory(spDir);
            File.WriteAllText(Path.Combine(spDir, "Extract-Both.bat"), "devkit solution");
            File.WriteAllText(Path.Combine(spDir, "Pack-Both.bat"), "devkit solution");

            // C# unit test project
            var testDir = Path.Combine(dir, "Contoso.DataverseTests");
            Directory.CreateDirectory(testDir);
            File.WriteAllText(Path.Combine(testDir, "Contoso.DataverseTests.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"FakeXrmEasy.v9\" /></ItemGroup></Project>");

            var result = AiWorkspaceScaffoldService.Execute(new AiInitOptions
            {
                Directory = dir,
                SkillsMode = AiSkillsMode.Auto
            });

            Assert.AreEqual("contoso_core", result.Workspace.SolutionUniqueName);
            Assert.AreEqual("contoso", result.Workspace.PublisherPrefix);
            Assert.AreEqual(1, result.Workspace.ServerProjects.Count);
            Assert.IsNotNull(result.Workspace.WebResourceProject);
            Assert.IsTrue(result.Workspace.WebResourceProject!.UsesMergedBundles);
            Assert.IsNotNull(result.Workspace.SolutionPackagerProject);
            Assert.AreEqual(1, result.Workspace.CSharpTestProjects.Count);
            Assert.AreEqual(0, result.Workspace.PcfProjects.Count);

            // Expected skills created in .agents/skills/ and mirrored to .claude/skills/
            Assert.IsTrue(File.Exists(Path.Combine(dir, ".agents", "skills", "devkit-deploy-server", "SKILL.md")));
            Assert.IsTrue(File.Exists(Path.Combine(dir, ".agents", "skills", "devkit-deploy-webresource", "SKILL.md")));
            Assert.IsTrue(File.Exists(Path.Combine(dir, ".agents", "skills", "devkit-documents", "SKILL.md")));
            Assert.IsTrue(File.Exists(Path.Combine(dir, ".agents", "skills", "devkit-solution-packager", "SKILL.md")));
            Assert.IsTrue(File.Exists(Path.Combine(dir, ".agents", "skills", "devkit-unit-test", "SKILL.md")));
            Assert.IsTrue(File.Exists(Path.Combine(dir, ".agents", "skills", "devkit-sync", "SKILL.md")));

            // Claude skill mirror exists
            Assert.IsTrue(File.Exists(Path.Combine(dir, ".claude", "skills", "devkit-deploy-server", "SKILL.md")));

            // PCF and opt-in commit skills MUST NOT be generated
            Assert.IsFalse(File.Exists(Path.Combine(dir, ".agents", "skills", "devkit-deploy-pcf", "SKILL.md")));
            Assert.IsFalse(File.Exists(Path.Combine(dir, ".agents", "skills", "devkit-commit", "SKILL.md")));

            // Generated docs skill references detected solution & bin/Debug path
            var docsSkill = File.ReadAllText(Path.Combine(dir, ".agents", "skills", "devkit-documents", "SKILL.md"));
            StringAssert.Contains(docsSkill, "--solutions \"contoso_core\"");
            StringAssert.Contains(docsSkill, "Contoso.Server\\bin\\Debug");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [TestMethod]
    public void UpdateMode_PreservesCustomUserTextOutsideManagedMarkersInAgentsMd()
    {
        var dir = CreateTempDir("update");
        try
        {
            AiWorkspaceScaffoldService.Execute(new AiInitOptions
            {
                Directory = dir,
                SolutionUniqueName = "contoso_v1",
                SkillsMode = AiSkillsMode.Minimal
            });

            var agentsPath = Path.Combine(dir, "AGENTS.md");
            var customHeader = "<!-- Team Custom Header -->\n\n";
            var customRules = "\n## Project-Specific Rules\n\n- Always deploy to UAT on Fridays only.\n- Custom secret-free note: Team Alpha owns `contoso_invoice`.\n";
            var initial = File.ReadAllText(agentsPath);
            var endIdx = initial.IndexOf(ManagedBlockMerger.EndMarker, StringComparison.Ordinal) + ManagedBlockMerger.EndMarker.Length;
            var edited = customHeader + initial[..endIdx] + customRules;
            File.WriteAllText(agentsPath, edited);

            // Now run --update with new solution name
            var updateResult = AiWorkspaceScaffoldService.Execute(new AiInitOptions
            {
                Directory = dir,
                SolutionUniqueName = "contoso_v2",
                SkillsMode = AiSkillsMode.Minimal,
                Update = true
            });

            var after = File.ReadAllText(agentsPath);
            Assert.IsTrue(after.StartsWith(customHeader, StringComparison.Ordinal), "Prefix before BEGIN marker must be preserved byte-for-byte.");
            Assert.IsTrue(after.EndsWith(customRules, StringComparison.Ordinal), "Custom rules after END marker must be preserved byte-for-byte.");
            StringAssert.Contains(after, "contoso_v2");
            Assert.IsFalse(after.Contains("contoso_v1", StringComparison.Ordinal));
            Assert.IsTrue(updateResult.Actions.Any(a => a.RelativePath == "AGENTS.md" && a.Action == AiFileActionKind.Update));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [TestMethod]
    public void DryRun_WritesZeroFilesToDisk()
    {
        var dir = CreateTempDir("dryrun");
        try
        {
            var result = AiWorkspaceScaffoldService.Execute(new AiInitOptions
            {
                Directory = dir,
                SolutionUniqueName = "contoso_app",
                SkillsMode = AiSkillsMode.All,
                IncludeCommit = true,
                DryRun = true
            });

            Assert.IsTrue(result.DryRun);
            Assert.IsTrue(result.CreatedCount > 15, $"Expected >15 planned creations, got {result.CreatedCount}.");
            Assert.AreEqual(0, Directory.GetFileSystemEntries(dir).Length, "Dry-run must write zero files or directories to disk.");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [TestMethod]
    public async Task CommandExecution_ValidatesInvalidOptionsAndRunsCleanlyInPlainDryRun()
    {
        var dir = CreateTempDir("cmd");
        try
        {
            var cmd = new AiInitCommand();

            // Invalid client
            var badClientExit = await cmd.ExecuteAsync(null!, new AiInitCommandArgs
            {
                Directory = dir,
                Clients = "unknown-client",
                Plain = true
            }, CancellationToken.None);
            Assert.AreEqual(ExitCodes.ValidationError, badClientExit);

            // Invalid skills mode
            var badSkillsExit = await cmd.ExecuteAsync(null!, new AiInitCommandArgs
            {
                Directory = dir,
                Skills = "bogus",
                Plain = true
            }, CancellationToken.None);
            Assert.AreEqual(ExitCodes.ValidationError, badSkillsExit);

            // Invalid env selector
            var badEnvExit = await cmd.ExecuteAsync(null!, new AiInitCommandArgs
            {
                Directory = dir,
                Env = "01",
                Plain = true
            }, CancellationToken.None);
            Assert.AreEqual(ExitCodes.ValidationError, badEnvExit);

            // Valid dry-run execution
            var okExit = await cmd.ExecuteAsync(null!, new AiInitCommandArgs
            {
                Directory = dir,
                Solution = "contoso_app",
                DryRun = true,
                Plain = true
            }, CancellationToken.None);
            Assert.AreEqual(ExitCodes.Success, okExit);
            Assert.AreEqual(0, Directory.GetFileSystemEntries(dir).Length);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [TestMethod]
    public async Task ProgramMain_AiInitHelp_RendersAllOptionsWithoutMarkupError()
    {
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        var originalAnsi = AnsiConsole.Console;
        var originalPlain = SpectreLog.IsPlain;
        using var sw = new StringWriter();
        var synced = TextWriter.Synchronized(sw);
        try
        {
            Console.SetOut(synced);
            Console.SetError(synced);
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.No,
                Interactive = InteractionSupport.No,
                Out = new AnsiConsoleOutput(synced)
            });
            var exit = await Program.Main(["ai", "init", "--help", "--plain"]);
            synced.Flush();
            var output = sw.ToString();

            Assert.AreEqual(0, exit, output);
            Assert.IsFalse(output.Contains("Could not find color or style", StringComparison.OrdinalIgnoreCase), output);
            StringAssert.Contains(output, "--clients");
            StringAssert.Contains(output, "--solution");
            StringAssert.Contains(output, "--dry-run");
            StringAssert.Contains(output, "[CREATE]/[UPDATE]/[MERGE]/[SKIP]");
        }
        finally
        {
            SpectreLog.IsPlain = originalPlain;
            AnsiConsole.Console = originalAnsi;
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }
}
