using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Templates;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;
using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli
{
    public class Program
    {
        [STAThread]
        public static async Task<int> Main(string[] args)
        {
            try
            {

                // Ensure flushed output for AI agents and correct encoding
                Console.OutputEncoding = System.Text.Encoding.UTF8;
                // Force console width to 8000 to prevent wrapping
                AnsiConsole.Profile.Width = 8000;

                // Normal commands may discover project color settings here. MCP
                // defers .env color to source selection; --plain itself is args-only.
                var plainRequested = args != null && args.Any(a => a.Equals("--plain", StringComparison.OrdinalIgnoreCase));
                var isMcp = args?.Length > 0 && args[0].Equals("mcp", StringComparison.OrdinalIgnoreCase);
                if (plainRequested)
                {
                    SpectreLog.IsPlain = true;
                    // Remove --plain from args so Spectre.Console.Cli doesn't reject it
                    args = args.Where(a => !a.Equals("--plain", StringComparison.OrdinalIgnoreCase)).ToArray();
                }
                else if (!isMcp && IsPlainFromProjectEnvironment())
                {
                    SpectreLog.IsPlain = true;
                }


                // Convert legacy /arg:value format to --arg value if needed
                var originalArgs = args;
                args = LegacyArgConverter.Convert(args);
                args = LegacyArgConverter.RewriteShorthandOptions(args);
                args = LegacyArgConverter.RewriteTrailingHelp(args);

                // 'devkit new' was removed with the new-project/new-item
                // split (aP: keeping a list-only 'new' serves no purpose —
                // listing lives in 'devkit new-project list' and
                // 'devkit new-item list'). Point old scripts the right way.
                if (args != null && args.Length > 0 && args[0].Equals("new", StringComparison.OrdinalIgnoreCase))
                {
                    SpectreLog.WriteHeader();
                    SpectreLog.WriteException(new InvalidOperationException("'devkit new' was removed — the scaffold split into 'devkit new-project' and 'devkit new-item'. List templates with 'devkit new-project list' / 'devkit new-item list'."));
                    return 1;
                }

                var updateTask = UpdateChecker.CheckAsync();

                // Show help if no args or explicit help request — the bare
                // word 'help' (what users naturally type) counts as --help
                // (aP: 'devkit help' must not die on "No such command").
                if (args == null || args.Length == 0 ||
                    (args.Length == 1 && (args[0] == "--help" || args[0] == "-h" ||
                                          args[0].Equals("help", StringComparison.OrdinalIgnoreCase))))
                {
                    SpectreLog.WriteHeader();
                    SpectreLog.WriteHelp();
                    try
                    {
                        var updateResult = await updateTask;
                        UpdateChecker.ShowNotification(updateResult);
                    }
                    catch { /* best-effort update notification — failure is non-critical */ }
                    SpectreLog.WaitForKeyPress();
                    return 0;
                }

                // These commands require arguments; show their normal help when
                // invoked bare. Configured MCP and scaffold wizards retain their startup flow.
                var bareMcpHelp = !plainRequested && args != null && args.Length == 1 &&
                    args[0].Equals("mcp", StringComparison.OrdinalIgnoreCase) && ShouldShowBareCommandHelp(args);
                if (bareMcpHelp || (!isMcp && ShouldShowBareCommandHelp(args)))
                    args = new[] { args[0], "--help" };
                var app = new CommandApp();
                app.Configure(config =>
                {
                    var defaults = HelpProviderStyle.Default;
                    var green = new Style(Color.Green);
                    config.Settings.HelpProviderStyles = new HelpProviderStyle
                    {
                        Description = new DescriptionStyle { Header = green },
                        Usage = new UsageStyle { Header = green, CurrentCommand = new Style(Color.White), Command = defaults.Usage.Command, Options = defaults.Usage.Options, RequiredArgument = defaults.Usage.RequiredArgument, OptionalArgument = defaults.Usage.OptionalArgument },
                        Examples = new ExampleStyle { Header = green, Arguments = defaults.Examples.Arguments },
                        Arguments = new ArgumentStyle { Header = green, RequiredArgument = defaults.Arguments.RequiredArgument, OptionalArgument = defaults.Arguments.OptionalArgument },
                        Options = new OptionStyle { Header = green, DefaultValueHeader = defaults.Options.DefaultValueHeader, DefaultValue = defaults.Options.DefaultValue, RequiredOption = defaults.Options.RequiredOption, RequiredOptionValue = defaults.Options.RequiredOptionValue, OptionalOptionValue = defaults.Options.OptionalOptionValue },
                        Commands = new CommandStyle { Header = green, ChildCommand = defaults.Commands.ChildCommand, RequiredArgument = defaults.Commands.RequiredArgument }
                    };
                    config.SetHelpProvider(new DevKitHelpProvider(config.Settings));
                    config.SetApplicationName("devkit");
                    config.SetApplicationVersion($"{DynamicsCrm.DevKit.Shared.Const.Version} Build: {DynamicsCrm.DevKit.Shared.Const.Build}");

                    // Generator command
                    config.AddCommand<GeneratorCommand>("generator")
                          .WithDescription("Generate JavaScript/TypeScript Form and Web API code, and C# late-bound code")
                          .WithExample(new[] { "generator", "list" })
                          .WithExample(new[] { "generator", "--type", "JsForm", "--entities", "account", "--out", "entities", "--rootnamespace", "Contoso" })
                          .WithExample(new[] { "generator", "--json", "DynamicsCrm.DevKit.Cli.json", "--profile", "Account" });

                    // Server commands (plugin/workflow deployment)
                    config.AddCommand<ServerCommand>("server")
                          .WithDescription("Deploy plugins, workflows, dataproviders; create datasources; unregister image/step/assembly/package; manage plugin managed identities (set Unregister = true in [[CrmPluginRegistration(...)]] to unregister/rename on deploy)")
                          .WithExample(new[] { "server", "--json", "DynamicsCrm.DevKit.Cli.json", "--profile", "DEBUG" })
                          .WithExample(new[] { "server", "--json", "DynamicsCrm.DevKit.Cli.json", "--profile", "DEBUG", "-t", "plugins", "-o" })
                          .WithExample(new[] { "server", "--env", "DEV", "--type", "unregister", "--target-type", "package", "--id", "00000000-0000-0000-0000-000000000000", "--dry-run" })
                          .WithExample(new[] { "server", "--env", "DEV", "--type", "unregister", "--target-type", "package", "--id", "00000000-0000-0000-0000-000000000000", "--yes" });

                    config.AddCommand<PluginCommand>("plugin")
                          .WithDescription("[red]DEPRECATED[/] Use: devkit server");

                    config.AddCommand<WorkflowCommand>("workflow")
                          .WithDescription("[red]DEPRECATED[/] Use: devkit server");

                    config.AddCommand<DataProviderCommand>("dataprovider")
                          .WithDescription("[red]DEPRECATED[/] Use: devkit server");

                    config.AddCommand<WebResourceCommand>("webresource")
                          .WithDescription("Deploy or download web resources (--type upload | download; --file .ts --build debug | release)")
                          .WithExample(new[] { "webresource", "--json", "DynamicsCrm.DevKit.Cli.json", "--profile", "DEBUG" })
                          .WithExample(new[] { "webresource", "--file", "entities/Account.ts", "--build", "release", "--webresource", "dev_/entities/Account.js" })
                          .WithExample(new[] { "webresource", "--file", "entities/Account.ts", "--build", "release", "-wid", "00000000-0000-0000-0000-000000000000" })
                          .WithExample(new[] { "webresource", "--type", "download", "--json", "DynamicsCrm.DevKit.Cli.json", "--profile", "DOWNLOAD" });

                    config.AddCommand<ProxyTypeCommand>("proxytype")
                          .WithDescription("[red]DEPRECATED[/] Auto-redirects to: devkit modelbuilder");

                    config.AddCommand<ModelBuilderCommand>("modelbuilder")
                          .WithDescription("Generate early-bound entity classes using PAC ModelBuilder")
                          .WithExample(new[] { "modelbuilder", "--json", "DynamicsCrm.DevKit.Cli.json", "--profile", "ALL" });

                    config.AddCommand<SolutionPackagerCommand>("legacy-solution")
                          .WithDescription("[red]DEPRECATED[/] Auto-redirects to: devkit solution");

                    config.AddCommand<PacSolutionPackagerCommand>("solution")
                          .WithDescription("Extract or pack solutions using PAC CLI")
                          .WithExample(new[] { "solution", "--json", "DynamicsCrm.DevKit.Cli.json", "--profile", "Extract-Both" });

                    config.AddCommand<PcfCommand>("pcf")
                          .WithDescription("Build, package, deploy, or safely remove PCF custom controls (build | package | deploy | remove; supports --dry-run)")
                          .WithExample(new[] { "pcf", "build", "--project", "./MyControl", "--configuration", "Release" })
                          .WithExample(new[] { "pcf", "package", "--project", "./MyControl", "--solution", "./MySolution", "--configuration", "Release" })
                          .WithExample(new[] { "pcf", "deploy", "--project", "./MyControl", "--solution", "./MySolution", "--dry-run" })
                          .WithExample(new[] { "pcf", "remove", "--control", "Contoso.MyControl", "--dry-run" });

                    config.AddCommand<ReportCommand>("report")
                          .WithDescription("Report operations (--type dataset | upload | download; use --type upload --create to create a new unmanaged SSRS report)")
                          .WithExample(new[] { "report", "--type", "dataset", "--file", "Account.rdl", "--action", "list" })
                          .WithExample(new[] { "report", "--type", "dataset", "-f", "Account.rdl", "-a", "add", "-n", "Dataset2", "--fetchxml-file", "filter.xml", "-p", "account=on" })
                          .WithExample(new[] { "report", "--type", "upload", "--file", "Report1.rdl", "--report", "Revenue", "--language", "1033" })
                          .WithExample(new[] { "report", "--type", "upload", "--create", "--file", "Report1.rdl", "--report", "Revenue", "--language", "1033", "--solution", "MySolution" })
                          .WithExample(new[] { "report", "--type", "download", "--json", "DynamicsCrm.DevKit.Cli.json", "--profile", "DEBUG" });

                    config.AddCommand<DownloadReportCommand>("downloadreport")
                          .WithDescription("[red]DEPRECATED[/] Auto-redirects to: devkit report --type download");

                    config.AddCommand<UploadReportCommand>("uploadreport")
                          .WithDescription("[red]DEPRECATED[/] Auto-redirects to: devkit report --type upload");

                    config.AddCommand<DownloadWebResourceCommand>("downloadwebresource")
                          .WithDescription("[red]DEPRECATED[/] Auto-redirects to: devkit webresource --type download");

                    config.AddCommand<DataSourceCommand>("datasource")
                          .WithDescription("[red]DEPRECATED[/] Auto-redirects to: devkit server --type datasources");

                    // The 'new' family split (aP): one combined scaffold
                    // command mixed two argument sets and could not own its
                    // requirements — 'devkit new-project' and
                    // 'devkit new-item' scaffold with their own required
                    // arguments, and each lists its own catalog ('list').
                    config.AddCommand<NewProjectCommand>("new-project")
                          .WithDescription("Create a DevKit project in an existing solution. Creation requires a Dataverse connection.")
                          .WithExample(new[] { "new-project", "list" })
                          .WithExample(new[] { "new-project", "--type", TemplateCatalog.SharedId, "--name", "Contoso.Shared", "--solution", "MySolution.slnx" })
                          .WithExample(new[] { "new-project", "--type", TemplateCatalog.DataverseTestId, "--name", "Contoso.DataverseTests", "--solution", "Contoso.slnx" });

                    config.AddCommand<NewItemCommand>("new-item")
                          .WithDescription("Create a DevKit item in an existing project. Creation requires a Dataverse connection.")
                          .WithExample(new[] { "new-item", "list" })
                          .WithExample(new[] { "new-item", "--type", TemplateCatalog.LateBoundId, "--entity", "Account", "--project", "Contoso.Shared" })
                          .WithExample(new[] { "new-item", "--type", TemplateCatalog.WorkflowId, "--name", "MyWorkflow", "--project", "Contoso.Server" })
                          .WithExample(new[] { "new-item", "--type", TemplateCatalog.DataverseTestId, "--project", "Contoso.DataverseTests", "--test-target", "Contoso.OnUpdate" });

                    config.AddBranch("ai", ai =>
                    {
                        ai.SetDescription("AI workspace setup (multi-client MCP configs, AGENTS.md, and DevKit skills)");
                        ai.AddCommand<AiInitCommand>("init")
                            .WithDescription("Bootstrap an AI-ready Dataverse workspace (Antigravity, Codex, Claude Code, ZCode, GitHub Copilot MCP configs, managed AGENTS.md, and DevKit skills)")
                            .WithExample(new[] { "ai", "init" })
                            .WithExample(new[] { "ai", "init", "--dir", ".", "--clients", "all", "--solution", "contoso_app" })
                            .WithExample(new[] { "ai", "init", "--clients", "antigravity,codex", "--env", "org-b", "--dry-run" })
                            .WithExample(new[] { "ai", "init", "--update" });
                    });

                    config.AddBranch("auth", auth =>
                    {
                        auth.SetDescription("Authentication and security utilities (certificate generation, connection helpers)");
                        auth.AddCommand<AuthCertCommand>("cert")
                            .WithDescription("Generate a self-signed X.509 certificate (.cer + .pfx) for Dataverse Certificate authentication")
                            .WithExample(new[] { "auth", "cert", "--name", "DevKit-SPN", "--out", "./certs" })
                            .WithExample(new[] { "auth", "cert", "--name", "DevKit-SPN", "--out", "./certs", "--years", "2", "--password", "MyPfxPassword", "--install" });
                    });

                    config.AddBranch("tool", tool =>
                    {
                        tool.SetDescription("Utility tools (documentation, minification, coverage conversion, solution layer audit)");
                        tool.AddCommand<ToolDocCommand>("doc")
                            .WithDescription("Generate Dataverse solution & entity Markdown docs from one or more solutions (--solutions \"SolA,SolB\"; generates README index, ERD, Global OptionSets, Apps, WebResources, PluginSteps, Automations, Env Vars, Security Roles, Custom APIs, Reports/Dashboards, Field Security, Connection Refs, and BR/Calculated/Rollup/Power Fx DSL; auto-cleans stale DevKit docs & supports --code-folders one-command pipeline)")
                            .WithExample(new[] { "tool", "doc", "--solutions", "MySolution", "--out", "./docs" })
                            .WithExample(new[] { "tool", "doc", "--solutions", "Core,WebResources,Plugins", "--out", "./docs", "--timezone", "+7", "--wiki-format", "azdo" })
                            .WithExample(new[] { "tool", "doc", "--solutions", "MySolution", "--out", "./docs", "--code-folders", "Server\\bin\\Debug;Server2\\bin\\Debug", "--devops", "AzureDevOps", "--org", "myorg", "--project", "MyProject" });
                        tool.AddCommand<ToolDocCodeCommand>("doc-code")
                            .WithDescription("Generate server-side code documentation in Markdown from compiled assemblies in one or more folders ([[DocumentMethod]])")
                            .WithExample(new[] { "tool", "doc-code", "--folders", "./bin/Debug", "--out", "./docs" })
                            .WithExample(new[] { "tool", "doc-code", "--folders", "Server\\bin\\Debug;Server2\\bin\\Debug", "--out", "./docs", "--devops", "AzureDevOps", "--org", "myorg", "--project", "MyProject" });
                        tool.AddCommand<ToolNUglifyCommand>("nuglify")
                            .WithDescription("Minify HTML, CSS, or JS files using NUglify")
                            .WithExample(new[] { "tool", "nuglify", "--source", "input.js", "--destination", "output.min.js" });
                        tool.AddCommand<ToolCoverageToXmlCommand>("coverage-to-xml")
                            .WithDescription("Convert a Visual Studio .coverage file to XML via dotnet-coverage")
                            .WithExample(new[] { "tool", "coverage-to-xml", "--coverage", "file.coverage", "--xml", "output.xml" });
                        tool.AddCommand<ToolSolutionLayerCommand>("solution-layer")
                            .WithDescription("Audit unmanaged Active solution layers across one or more Dataverse solutions (expands Include-All entities)")
                            .WithExample(new[] { "tool", "solution-layer", "--solutions", "Core,Client" })
                            .WithExample(new[] { "tool", "solution-layer", "--solutions", "Core,Client", "--out", "./report.txt" });
                    });

                    var mcp = config.AddCommand<McpCommand>("mcp");
                    // --plain is consumed before parsing, but still selects args-only mode.
                    mcp.WithData(plainRequested);
                    mcp.WithDescription(Mcp.McpStartupConfiguration.Description)
                          .WithExample(new[] { "mcp", "devkit-codex" })
                          .WithExample(new[] { "mcp", "devkit-codex", "--env", "org-b" })
                          .WithExample(new[] { "mcp", "--setup-guide" })
                          .WithExample(new[] { "mcp", "--tools" })
                          .WithExample(new[] { "mcp", "--prompts" })
                          .WithExample(new[] { "mcp", "--export-skills", ".agents/skills" })
                          .WithExample(new[] { "mcp", "--auth", "FromPac" })
                          .WithExample(new[] { "mcp", "devkit-codex", "--auth", "FromPac", "--pacprofile", "PAC_PROFILE_NAME", "--dry-run" });
                });

                // A client owns stdout when it starts MCP over stdio. Send the
                // missing-configuration help to stderr and signal startup failure.
                if (bareMcpHelp && Console.IsInputRedirected)
                {
                    var previousOut = Console.Out;
                    var previousConsole = AnsiConsole.Console;
                    var previousPlain = SpectreLog.IsPlain;
                    try
                    {
                        SpectreLog.WriteHeader(Console.Error);
                        Console.SetOut(Console.Error);
                        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
                        {
                            Out = new AnsiConsoleOutput(Console.Error),
                            Ansi = AnsiSupport.No,
                            Interactive = InteractionSupport.No
                        });
                        SpectreLog.IsPlain = true;
                        Console.Error.WriteLine("[DevKit MCP ERROR] --auth or --conn is required; configure the project .env or pass connection arguments.");
                        await app.RunAsync(args);
                        return 2;
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[DevKit MCP ERROR] {ex.Message}");
                        return 2;
                    }
                    finally
                    {
                        AnsiConsole.Console = previousConsole;
                        Console.SetOut(previousOut);
                        SpectreLog.IsPlain = previousPlain;
                    }
                }

                var mcpHelp = isMcp && args.Any(a =>
                    a.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
                    a.Equals("-h", StringComparison.OrdinalIgnoreCase));
                var mcpInfoOrHelp = isMcp && args.Any(a =>
                    a.Equals("--tools", StringComparison.OrdinalIgnoreCase) ||
                    a.Equals("--prompts", StringComparison.OrdinalIgnoreCase) ||
                    a.Equals("--export-skills", StringComparison.OrdinalIgnoreCase) ||
                    a.StartsWith("--export-skills=", StringComparison.OrdinalIgnoreCase) ||
                    a.Equals("--setup-guide", StringComparison.OrdinalIgnoreCase) ||
                    a.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
                    a.Equals("-h", StringComparison.OrdinalIgnoreCase));
                if (isMcp && !mcpInfoOrHelp)
                {
                    // MCP stdio server startup: the client owns stdout, so the
                    // banner goes to stderr; plain args-only mode writes none.
                    if (!plainRequested)
                        SpectreLog.WriteHeader(Console.Error);
                }
                else if (mcpHelp || !(isMcp && plainRequested))
                {
                    // Help renders and every non-MCP command print the header
                    // once on stdout, even when --plain is requested; MCP
                    // --tools/--setup-guide keep their plain output header-free.
                    SpectreLog.WriteHeader();
                }

                var result = await app.RunAsync(args);

                try
                {
                    var updateResult = await updateTask;
                    UpdateChecker.ShowNotification(updateResult);
                }
                catch
                {
                }

                SpectreLog.WaitForKeyPress();
                return result;
            }
            catch (Exception ex)
            {
                SpectreLog.WriteException(ex);
                SpectreLog.WaitForKeyPress();
                return 1;
            }
        }

        private static readonly HashSet<string> BareHelpCommands = new(StringComparer.OrdinalIgnoreCase)
        {
            "generator", "server", "plugin", "workflow", "dataprovider", "datasource",
            "webresource", "downloadwebresource", "modelbuilder", "proxytype",
            "solution", "legacy-solution", "pcf", "report", "downloadreport", "uploadreport"
        };

        internal static bool ShouldShowBareCommandHelp(string[] args, string currentDirectory = null)
        {
            if (args == null || args.Length != 1) return false;
            if (BareHelpCommands.Contains(args[0])) return true;
            if (!args[0].Equals("new-item", StringComparison.OrdinalIgnoreCase) &&
                !args[0].Equals("new-project", StringComparison.OrdinalIgnoreCase) &&
                !args[0].Equals("mcp", StringComparison.OrdinalIgnoreCase)) return false;

            var envFile = ProjectEnvironment.FindFile(currentDirectory ?? Directory.GetCurrentDirectory());
            var values = ProjectEnvironment.Read(envFile);
            return string.IsNullOrWhiteSpace(ProjectEnvironment.GetValue(values, ProjectEnvironment.AuthType)) &&
                   string.IsNullOrWhiteSpace(ProjectEnvironment.GetValue(values, ProjectEnvironment.Connection));
        }
        // HelpProvider sections already include their own line breaks. Concatenate
        // their segments without the extra separators that Rows adds.
        private sealed class HelpContent : Renderable
        {
            private readonly IEnumerable<IRenderable> _sections;

            public HelpContent(IEnumerable<IRenderable> sections) => _sections = sections;

            protected override IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
            {
                foreach (var section in _sections)
                    foreach (var segment in section.Render(options, maxWidth))
                        yield return segment;
            }
        }
        private sealed class DevKitHelpProvider : HelpProvider
        {
            public DevKitHelpProvider(ICommandAppSettings settings) : base(settings) { }

            public override IEnumerable<IRenderable> GetOptions(ICommandModel model, ICommandInfo command)
            {
                return base.GetOptions(model, command?.Name is "mcp" or "new-project" or "new-item"
                    ? new CommandInfoWithPlainOption(command, command.Name == "mcp")
                    : command);
            }

            public override IEnumerable<IRenderable> GetExamples(ICommandModel model, ICommandInfo command)
            {
                if (command == null) return base.GetExamples(model, command);
                var examples = command.Examples.ToList();
                if (examples.Count == 0 && BareHelpCommands.Contains(command.Name))
                    examples.Add(new[] { command.Name, "--json", "DynamicsCrm.DevKit.Cli.json", "--profile", "DEBUG" });
                if (examples.Count == 0) return base.GetExamples(model, command);

                if (SpectreLog.IsPlain)
                {
                    var lines = examples.Select(example => "    devkit " + string.Join(" ", example));
                    return new IRenderable[] { new Text("\nEXAMPLES:\n" + string.Join("\n", lines) + "\n") };
                }

                var styledLines = examples.Select(example => "    devkit " + string.Join(" ",
                    example.Select(part => part.StartsWith("-", StringComparison.Ordinal)
                        ? Markup.Escape(part)
                        : $"[cyan]{Markup.Escape(part)}[/]")));
                return new IRenderable[] { new Markup("\n[green]EXAMPLES:[/]\n" + string.Join("\n", styledLines) + "\n") };
            }

            public override IEnumerable<IRenderable> Write(ICommandModel model, ICommandInfo command)
            {
                var help = base.Write(model, command);
                if (SpectreLog.IsPlain) return help;

                var title = string.IsNullOrWhiteSpace(command?.Name) ? "devkit" : $"devkit {command.Name}";
                return new IRenderable[]
                {
                    new Panel(new HelpContent(help))
                    {
                        Border = BoxBorder.Double,
                        BorderStyle = new Style(Color.Green),
                        Header = new PanelHeader($" [bold]{Markup.Escape(title)} Help[/] ", Justify.Left),
                        Padding = new Padding(2, 1),
                        Width = 114
                    }
                };
            }
        }

        private sealed class CommandInfoWithPlainOption(ICommandInfo command, bool isMcp) : ICommandInfo
        {
            public string Name => command.Name;
            public string Description => command.Description;
            public bool IsBranch => command.IsBranch;
            public bool IsDefaultCommand => command.IsDefaultCommand;
            public bool IsHidden => command.IsHidden;
            public ICommandInfo Parent => command.Parent;
            public IReadOnlyList<string[]> Examples => command.Examples;
            public IReadOnlyList<ICommandInfo> Commands => command.Commands;
            public ICommandInfo DefaultCommand => command.DefaultCommand;

            public IReadOnlyList<ICommandParameter> Parameters { get; } = command.Parameters
                .Where(parameter => parameter is not ICommandOption option ||
                    !option.LongNames.Any(name => name == "sdk-login" ||
                        (isMcp && name is "json" or "profile" or "transport")))
                .Append(new PlainHelpOption(isMcp
                    ? "Use plain output. When starting MCP, this selects args-only mode and requires complete connection arguments."
                    : "Print plain text and disable scaffold prompts"))
                .ToArray();
        }

        // Program consumes --plain before Spectre sees the arguments.
        private sealed class PlainHelpOption(string description) : ICommandOption
        {
            public IReadOnlyList<string> LongNames { get; } = new[] { "plain" };
            public IReadOnlyList<string> ShortNames => Array.Empty<string>();
            public string ValueName => null;
            public bool ValueIsOptional => false;
            public bool IsFlag => true;
            public bool IsRequired => false;
            public string Description => description;
            public System.ComponentModel.DefaultValueAttribute DefaultValue => null;
            public bool IsHidden => false;
        }

        /// <summary>
        /// Plain output is also requested through DEVKIT_NO_COLOR in the project
        /// .env file, found by the same walk-up search as connection values:
        /// from the current directory upward to the drive root. Any non-empty
        /// value enables plain output; OS environment variables are never read.
        /// </summary>
        internal static bool IsPlainFromProjectEnvironment()
        {
            try
            {
                var envFile = ProjectEnvironment.FindFile(Directory.GetCurrentDirectory());
                if (envFile == null) return false;
                var value = ProjectEnvironment.GetValue(ProjectEnvironment.Read(envFile), ProjectEnvironment.NoColor);
                return !string.IsNullOrWhiteSpace(value);
            }
            catch
            {
                return false;
            }
        }
    }
}
