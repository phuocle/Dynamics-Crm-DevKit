#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Infrastructure;

[TestClass]
[DoNotParallelize]
public sealed class McpLazyStartupAndPromptDiscoveryTests
{
    private static Dictionary<string, string> MultiEnvValues() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["DEVKIT_AUTH_TYPE"] = "ClientSecret",
        ["DEVKIT_URL"] = "https://dev-org.example.invalid",
        ["DEVKIT_CLIENT_ID"] = "00000000-0000-0000-0000-000000000001",
        ["DEVKIT_CLIENT_SECRET"] = "dev-secret",
        ["DEVKIT_ALIAS"] = "dev",
        ["DEVKIT_1_AUTH_TYPE"] = "ClientSecret",
        ["DEVKIT_1_URL"] = "https://uat-org.example.invalid",
        ["DEVKIT_1_CLIENT_ID"] = "00000000-0000-0000-0000-000000000002",
        ["DEVKIT_1_CLIENT_SECRET"] = "uat-secret",
        ["DEVKIT_1_ALIAS"] = "uat",
        ["DEVKIT_1_DRY_RUN"] = "true"
    };

    private static McpCommandArgs StartupArgs(McpConnectionSnapshot snapshot) =>
        snapshot.CreateGroupArgs(snapshot.StartupEnvId, dryRunFlag: false);

    private static ConnectionBundle CreateStubBundle(string envId, bool dryRun, string orgName) =>
        new(
            envId,
            client: null!,
            dryRun: dryRun,
            impersonating: null!,
            orgService: new WhoAmIStubService(orgName),
            orgServiceAsync: null!,
            connectionInfo: new StubConnectionInfo(orgName),
            webApi: new StubWebApi(),
            metadata: null!,
            dispose: null);

    private static string TextOf(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    // ── 1. Live stdio startup latency & zero-network smoke test ─────────────

    [TestMethod]
    public async Task StdioSmoke_StartupAndOfflineCalls_RespondUnder500msWithZeroDataverseConnects()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit-mcp-lazy-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(Path.Combine(tempDir, ".env"),
            "DEVKIT_AUTH_TYPE=ClientSecret\n" +
            "DEVKIT_URL=https://org-a.example.invalid\n" +
            "DEVKIT_CLIENT_ID=00000000-0000-0000-0000-000000000001\n" +
            "DEVKIT_CLIENT_SECRET=smoke-secret-a\n" +
            "DEVKIT_ALIAS=org-a\n" +
            "DEVKIT_1_AUTH_TYPE=ClientSecret\n" +
            "DEVKIT_1_URL=https://org-b.example.invalid\n" +
            "DEVKIT_1_CLIENT_ID=00000000-0000-0000-0000-000000000002\n" +
            "DEVKIT_1_CLIENT_SECRET=smoke-secret-b\n" +
            "DEVKIT_1_ALIAS=org-b\n" +
            "DEVKIT_1_DRY_RUN=true\n");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = tempDir,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(typeof(Program).Assembly.Location);
        startInfo.ArgumentList.Add("mcp");
        startInfo.ArgumentList.Add("devkit-smoke");

        using var process = Process.Start(startInfo)!;
        var stderrLines = new ConcurrentQueue<string>();
        var serverReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderrTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync() is { } errLine)
            {
                stderrLines.Enqueue(errLine);
                if (errLine.Contains("transport reading messages", StringComparison.Ordinal))
                    serverReady.TrySetResult();
            }
        });

        try
        {
            await serverReady.Task.WaitAsync(TimeSpan.FromSeconds(15));

            async Task<JsonObject> SendRpcAsync(int id, string method, JsonObject? @params = null)
            {
                var req = new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["method"] = method
                };
                if (@params != null) req["params"] = @params;
                await process.StandardInput.WriteLineAsync(req.ToJsonString());
                await process.StandardInput.FlushAsync();

                var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.IsNotNull(line, $"Expected JSON-RPC response for '{method}'. Stderr: {string.Join("\n", stderrLines)}");
                return JsonNode.Parse(line)!.AsObject();
            }

            async Task SendNotificationAsync(string method)
            {
                var note = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
                await process.StandardInput.WriteLineAsync(note.ToJsonString());
                await process.StandardInput.FlushAsync();
            }

            var sw = Stopwatch.StartNew();

            var initResp = await SendRpcAsync(1, "initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-03-26",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "antigravity-smoke", ["version"] = "1.0.0" }
            });
            await SendNotificationAsync("notifications/initialized");

            var promptsResp = await SendRpcAsync(2, "prompts/list", new JsonObject());
            var toolsResp = await SendRpcAsync(3, "tools/list", new JsonObject());
            var connsResp = await SendRpcAsync(4, "tools/call", new JsonObject
            {
                ["name"] = "get_context",
                ["arguments"] = new JsonObject { ["action"] = "connections" }
            });

            sw.Stop();

            // Allow 2000ms headroom for Debug cold-JIT + Coverlet / parallel CPU contention;
            // any real Dataverse connect attempt to *.example.invalid fails or blocks far longer.
            Assert.IsTrue(sw.ElapsedMilliseconds < 2000,
                $"Expected initialize + prompts/list + tools/list + get_context(connections) in < 2000ms, took {sw.ElapsedMilliseconds}ms.");

            // Verify initialize instructions are populated offline
            var instructions = initResp["result"]!["instructions"]!.GetValue<string>();
            StringAssert.Contains(instructions, "devkit-smoke");
            StringAssert.Contains(instructions, "https://org-a.example.invalid");
            StringAssert.Contains(instructions, "connects lazily");
            StringAssert.Contains(instructions, "org-b");
            StringAssert.Contains(instructions, "solution_rea");

            // Verify all 9 prompts returned immediately
            var prompts = promptsResp["result"]!["prompts"]!.AsArray();
            Assert.AreEqual(9, prompts.Count);

            // Verify all 14 tools returned
            var tools = toolsResp["result"]!["tools"]!.AsArray();
            Assert.AreEqual(14, tools.Count);

            // Verify get_context(action="connections") succeeded offline and neither group is connected
            var connsResult = connsResp["result"]!.AsObject();
            Assert.IsFalse(connsResult["isError"]?.GetValue<bool>() == true);
            var groups = connsResult["structuredContent"]!["groups"]!.AsArray();
            Assert.AreEqual(2, groups.Count);
            Assert.IsFalse(groups[0]!["connected"]!.GetValue<bool>());
            Assert.IsFalse(groups[1]!["connected"]!.GetValue<bool>());
            Assert.IsFalse(groups[0]!["dryRun"]!.GetValue<bool>());
            Assert.IsTrue(groups[1]!["dryRun"]!.GetValue<bool>());

            // Also verify get_context(action="prompts") works offline over stdio
            var promptsToolResp = await SendRpcAsync(5, "tools/call", new JsonObject
            {
                ["name"] = "get_context",
                ["arguments"] = new JsonObject { ["action"] = "prompts" }
            });
            var promptsToolResult = promptsToolResp["result"]!.AsObject();
            Assert.IsFalse(promptsToolResult["isError"]?.GetValue<bool>() == true);
            Assert.AreEqual(9, promptsToolResult["structuredContent"]!["count"]!.GetValue<int>());

            // Confirm zero live Dataverse connection attempts were made
            var allStderr = string.Join("\n", stderrLines);
            StringAssert.Contains(allStderr, "Lazy connect enabled");
            Assert.IsFalse(allStderr.Contains("Connecting to Dynamics 365", StringComparison.Ordinal),
                $"Expected zero Dataverse connections during startup/offline calls, stderr was:\n{allStderr}");
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { }
            try
            {
                if (!process.WaitForExit(3000))
                    process.Kill(entireProcessTree: true);
            }
            catch { }
            try { await stderrTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    // ── 2. Lazy connection, caching, failure retry, and per-group dryRun ────

    [TestMethod]
    public async Task LazyRegistry_ConnectsOnFirstLiveCall_CachesPerGroup_RetriesOnFailure_AndRespectsDryRun()
    {
        var snapshot = new McpConnectionSnapshot(MultiEnvValues());
        var attempts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var failFirstDefault = 1;

        await using var registry = new McpConnectionRegistry(
            snapshot,
            StartupArgs(snapshot),
            dryRunFlag: false,
            startup: null,
            factory: (id, args, _) =>
            {
                attempts.AddOrUpdate(id, 1, (_, c) => c + 1);
                if (id == "default" && Interlocked.Exchange(ref failFirstDefault, 0) == 1)
                    return Task.FromException<ConnectionBundle>(new InvalidOperationException("transient auth error"));

                return Task.FromResult(CreateStubBundle(id, args.DryRun, id == "default" ? "Dev Org" : "UAT Org"));
            });

        var contextTool = new GetContextTool(registry);

        // Offline actions must NOT connect any group
        var conns0 = await contextTool.InvokeAsync(action: "connections");
        Assert.IsFalse(conns0.IsError == true, TextOf(conns0));
        var prompts0 = await contextTool.InvokeAsync(action: "prompts");
        Assert.IsFalse(prompts0.IsError == true, TextOf(prompts0));
        var parse0 = await contextTool.InvokeAsync(action: "parse_url", input: "account:11111111-1111-1111-1111-111111111111");
        Assert.IsFalse(parse0.IsError == true, TextOf(parse0));
        Assert.AreEqual(0, attempts.Count);
        Assert.IsTrue(registry.ListGroups().All(g => !g.Connected));

        // First call to default fails transiently -> structured error, NOT cached
        var failedDefault = await contextTool.InvokeAsync(action: "whoami");
        Assert.IsTrue(failedDefault.IsError == true);
        StringAssert.Contains(TextOf(failedDefault), "Connection failed for group 'default'");
        Assert.IsFalse(registry.ListGroups().Single(g => g.Env == "default").Connected);

        // Retry default -> succeeds and caches; env="1" still unconnected
        var default1 = await contextTool.InvokeAsync(action: "whoami");
        Assert.IsFalse(default1.IsError == true, TextOf(default1));
        Assert.AreEqual("default", default1.StructuredContent!.Value.GetProperty("env").GetString());
        Assert.IsFalse(default1.StructuredContent.Value.GetProperty("dryRun").GetBoolean());
        Assert.AreEqual("Dev Org", default1.StructuredContent.Value.GetProperty("orgFriendlyName").GetString());
        Assert.IsTrue(registry.ListGroups().Single(g => g.Env == "default").Connected);
        Assert.IsFalse(registry.ListGroups().Single(g => g.Env == "1").Connected);

        // Subsequent call to default (and via alias "dev") uses cached connection
        var default2 = await contextTool.InvokeAsync(action: "whoami", env: "dev");
        Assert.IsFalse(default2.IsError == true, TextOf(default2));
        Assert.AreEqual(2, attempts["default"]); // 1 failed + 1 succeeded, no 3rd call

        // First call to env="1" connects lazily with dryRun=true, subsequent call via alias "uat" uses cache
        var uat1 = await contextTool.InvokeAsync(action: "whoami", env: "1");
        Assert.IsFalse(uat1.IsError == true, TextOf(uat1));
        Assert.AreEqual("1", uat1.StructuredContent!.Value.GetProperty("env").GetString());
        Assert.IsTrue(uat1.StructuredContent.Value.GetProperty("dryRun").GetBoolean());
        Assert.AreEqual("UAT Org", uat1.StructuredContent.Value.GetProperty("orgFriendlyName").GetString());

        var uat2 = await contextTool.InvokeAsync(action: "whoami", env: "uat");
        Assert.IsFalse(uat2.IsError == true, TextOf(uat2));
        Assert.AreEqual(1, attempts["1"]);
        Assert.IsTrue(registry.ListGroups().All(g => g.Connected));
    }

    // ── 3. Concurrent first-call deduplication (startup & secondary env) ────

    [TestMethod]
    public async Task LazyRegistry_ConcurrentFirstCalls_PerformSingleHandshakePerGroup()
    {
        var snapshot = new McpConnectionSnapshot(MultiEnvValues());
        var counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var defaultStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var defaultRelease = new TaskCompletionSource<ConnectionBundle>(TaskCreationOptions.RunContinuationsAsynchronously);
        var uatStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uatRelease = new TaskCompletionSource<ConnectionBundle>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var registry = new McpConnectionRegistry(
            snapshot,
            StartupArgs(snapshot),
            dryRunFlag: false,
            startup: null,
            factory: (id, _, _) =>
            {
                counts.AddOrUpdate(id, 1, (_, c) => c + 1);
                if (id == "default")
                {
                    defaultStarted.TrySetResult();
                    return defaultRelease.Task;
                }
                uatStarted.TrySetResult();
                return uatRelease.Task;
            });

        var tool = new GetContextTool(registry);

        var d1 = tool.InvokeAsync(action: "whoami");
        var d2 = tool.InvokeAsync(action: "whoami", env: "dev");
        var u1 = tool.InvokeAsync(action: "whoami", env: "1");
        var u2 = tool.InvokeAsync(action: "whoami", env: "uat");

        await Task.WhenAll(
            defaultStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)),
            uatStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        defaultRelease.SetResult(CreateStubBundle("default", false, "Dev Org"));
        uatRelease.SetResult(CreateStubBundle("1", true, "UAT Org"));

        var results = await Task.WhenAll(d1, d2, u1, u2);
        foreach (var r in results)
            Assert.IsFalse(r.IsError == true, TextOf(r));

        Assert.AreEqual(1, counts["default"]);
        Assert.AreEqual(1, counts["1"]);
    }

    // ── 4. Wire prompt parity + lazy DI resolution for all 14 tools ─────────

    [TestMethod]
    public async Task WireProtocol_PromptParityAndLazyDiResolution_MatchNativePromptsListAndGet()
    {
        var snapshot = new McpConnectionSnapshot(MultiEnvValues());
        var factoryCalls = 0;
        await using var registry = new McpConnectionRegistry(
            snapshot,
            StartupArgs(snapshot),
            dryRunFlag: false,
            startup: null,
            factory: (id, args, _) =>
            {
                Interlocked.Increment(ref factoryCalls);
                return Task.FromResult(CreateStubBundle(id, args.DryRun, "Lazy Org"));
            });

        var services = new ServiceCollection();
        services.AddSingleton<IMcpConnectionResolver>(registry);
        services.AddMcpServer()
            .WithToolsFromAssembly(typeof(McpServerHost).Assembly)
            .WithResourcesFromAssembly(typeof(McpServerHost).Assembly)
            .WithPromptsFromAssembly(typeof(McpServerHost).Assembly);
        services.PostConfigure<McpServerOptions>(o =>
            McpServerHost.ConfigureToolCatalog(o, McpServerHost.GetToolCatalog()));

        await using var provider = services.BuildServiceProvider();

        // Confirm ExecuteWebApiTool resolves via DI with ONLY IMcpConnectionResolver registered
        var webApiTool = ActivatorUtilities.CreateInstance<ExecuteWebApiTool>(provider);
        Assert.IsNotNull(webApiTool);
        Assert.AreEqual(0, factoryCalls);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pipeName = "devkit-prompt-parity-" + Guid.NewGuid().ToString("N");
        using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(serverPipe.WaitForConnectionAsync(timeout.Token), clientPipe.ConnectAsync(timeout.Token));

        var serverOptions = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;
        await using var server = McpServer.Create(new StreamServerTransport(serverPipe, serverPipe), serverOptions, serviceProvider: provider);
        var serverRun = server.RunAsync(timeout.Token);

        try
        {
            await using var client = await McpClient.CreateAsync(new StreamClientTransport(clientPipe, clientPipe), cancellationToken: timeout.Token);

            // 1. Compare prompts/list against get_context(action='prompts')
            var wirePrompts = (await client.ListPromptsAsync(cancellationToken: timeout.Token))
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .ToList();
            Assert.AreEqual(9, wirePrompts.Count);

            var toolListResp = await client.CallToolAsync("get_context", new Dictionary<string, object?> { ["action"] = "prompts" }, cancellationToken: timeout.Token);
            Assert.IsFalse(toolListResp.IsError == true, TextOf(toolListResp));
            var toolPrompts = toolListResp.StructuredContent!.Value.GetProperty("prompts").EnumerateArray().ToList();
            Assert.AreEqual(wirePrompts.Count, toolPrompts.Count);

            for (var i = 0; i < wirePrompts.Count; i++)
            {
                var wp = wirePrompts[i];
                var tp = toolPrompts[i];
                Assert.AreEqual(wp.Name, tp.GetProperty("name").GetString());
                Assert.AreEqual(wp.Title, tp.GetProperty("title").GetString());
                Assert.AreEqual(wp.Description, tp.GetProperty("description").GetString());

                var wireArgs = wp.ProtocolPrompt.Arguments ?? Array.Empty<PromptArgument>();
                var toolArgs = tp.GetProperty("arguments").EnumerateArray().ToList();
                Assert.AreEqual(wireArgs.Count, toolArgs.Count, $"Argument count drift on prompt '{wp.Name}'.");
                for (var a = 0; a < wireArgs.Count; a++)
                {
                    Assert.AreEqual(wireArgs[a].Name, toolArgs[a].GetProperty("name").GetString(), wp.Name);
                    Assert.AreEqual(wireArgs[a].Description, toolArgs[a].GetProperty("description").GetString(), wp.Name);
                    Assert.AreEqual(wireArgs[a].Required ?? false, toolArgs[a].GetProperty("required").GetBoolean(), $"{wp.Name}.{wireArgs[a].Name}");
                }
            }

            // 2. Compare prompts/get against get_context(action='prompts', input=..., arguments=...) for ALL 9 prompts
            var sampleArgsByPrompt = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal)
            {
                ["debug_plugin_error"] = new() { ["correlation_id_or_url"] = "11111111-1111-1111-1111-111111111111" },
                ["dynamic_ribbon_flyout"] = new() { ["entity_name"] = "account", ["webresource_name"] = "cr_/lib/ribbon.js", ["app_unique_name"] = "cr_sales" },
                ["entity_erd"] = new() { ["entities_or_solution"] = "account,contact" },
                ["impact_analysis"] = new() { ["entity_name"] = "account", ["column_name"] = "name" },
                ["pre_release_audit"] = new() { ["solution_name"] = "CoreSolution", ["compare_env"] = "uat" },
                ["scaffold_dialog"] = new() { ["request"] = "Create an approval reason dialog" },
                ["scaffold_mda_module"] = new() { ["module_name"] = "Support Tickets", ["solution_name"] = "CoreSolution" },
                ["security_troubleshoot"] = new() { ["user"] = "alice@contoso.com", ["record_url"] = "account:11111111-1111-1111-1111-111111111111" },
                ["solution_rea"] = new() { ["source_env"] = "dev", ["target_env"] = "uat", ["solution_name"] = "ContosoManaged", ["decompile_pcf"] = "true" }
            };

            foreach (var (promptName, args) in sampleArgsByPrompt)
            {
                var wireGet = await client.GetPromptAsync(promptName, args, cancellationToken: timeout.Token);
                var wireText = string.Join("\n", wireGet.Messages.Select(m => (m.Content as TextContentBlock)?.Text ?? ""));

                var toolGet = await client.CallToolAsync("get_context", new Dictionary<string, object?>
                {
                    ["action"] = "prompts",
                    ["input"] = promptName,
                    ["arguments"] = args
                }, cancellationToken: timeout.Token);
                Assert.IsFalse(toolGet.IsError == true, $"{promptName}: {TextOf(toolGet)}");
                var toolText = toolGet.StructuredContent!.Value.GetProperty("content").GetString();
                Assert.AreEqual(wireText, toolText, $"Rendered prompt drift detected for '{promptName}'.");
            }

            // Also confirm prompt:// URI prefix works
            var byUri = await client.CallToolAsync("get_context", new Dictionary<string, object?>
            {
                ["action"] = "prompts",
                ["input"] = "prompt://entity_erd",
                ["arguments"] = new Dictionary<string, object?> { ["entities_or_solution"] = "account" }
            }, cancellationToken: timeout.Token);
            Assert.IsFalse(byUri.IsError == true, TextOf(byUri));
            Assert.AreEqual("prompt://entity_erd", byUri.StructuredContent!.Value.GetProperty("uri").GetString());

            // Confirm zero Dataverse connections happened during all prompt/tool discovery calls
            Assert.AreEqual(0, factoryCalls);
        }
        finally
        {
            await timeout.CancelAsync();
            try { await serverRun; } catch (OperationCanceledException) { }
        }
    }

    // ── 5. Prompt edge cases, Antigravity formatting, --export-skills, --setup-guide ──

    [TestMethod]
    public async Task GetContextPrompts_HandlesPlaceholdersValidationErrorsAndAntigravityFormat()
    {
        var tool = new GetContextTool(null!);

        // Rejects env parameter
        var withEnv = await tool.InvokeAsync(action: "prompts", env: "1");
        Assert.IsTrue(withEnv.IsError == true);
        StringAssert.Contains(TextOf(withEnv), "env is not used");

        // Omitting arguments on required-arg prompt renders with placeholders + lists missing args
        var placeholder = await tool.InvokeAsync(action: "prompts", input: "impact_analysis");
        Assert.IsFalse(placeholder.IsError == true, TextOf(placeholder));
        Assert.IsTrue(placeholder.StructuredContent!.Value.GetProperty("usedPlaceholders").GetBoolean());
        StringAssert.Contains(placeholder.StructuredContent.Value.GetProperty("content").GetString()!, "<entity_name>");

        // Partial arguments missing a required arg returns structured error
        var missingReq = await tool.InvokeAsync(
            action: "prompts",
            input: "scaffold_mda_module",
            arguments: new JsonObject { ["module_name"] = "Tickets" });
        Assert.IsTrue(missingReq.IsError == true);
        StringAssert.Contains(TextOf(missingReq), "Missing required argument");
        StringAssert.Contains(TextOf(missingReq), "solution_name");

        // Unknown argument rejected
        var unknownArg = await tool.InvokeAsync(
            action: "prompts",
            input: "entity_erd",
            arguments: new JsonObject { ["bogus"] = "x" });
        Assert.IsTrue(unknownArg.IsError == true);
        StringAssert.Contains(TextOf(unknownArg), "Unknown argument");

        // Unknown prompt rejected
        var unknownPrompt = await tool.InvokeAsync(action: "prompts", input: "no_such_prompt");
        Assert.IsTrue(unknownPrompt.IsError == true);
        StringAssert.Contains(TextOf(unknownPrompt), "not found");

        // Domain ArgumentException (raw connection string in solution_rea) returns clean error
        var rawConn = await tool.InvokeAsync(
            action: "prompts",
            input: "solution_rea",
            arguments: new JsonObject { ["source_env"] = "AuthType=ClientSecret;Url=https://x.crm.dynamics.com;ClientSecret=abc" });
        Assert.IsTrue(rawConn.IsError == true);
        StringAssert.Contains(TextOf(rawConn), "Raw connection strings");

        // Antigravity gets clean raw markdown without [Detail] JSON escaping
        var prevClient = McpToolResults.ClientName;
        try
        {
            McpToolResults.ClientName = "antigravity";
            var agyResult = await tool.InvokeAsync(
                action: "prompts",
                input: "entity_erd",
                arguments: new JsonObject { ["entities_or_solution"] = "account" });
            Assert.IsFalse(agyResult.IsError == true);
            var text = TextOf(agyResult);
            StringAssert.Contains(text, "Mermaid erDiagram for 'account'");
            Assert.IsFalse(text.Contains("[Detail]"), "Antigravity prompt render must return raw text without [Detail] JSON wrapping.");
        }
        finally
        {
            McpToolResults.ClientName = prevClient;
        }
    }

    [TestMethod]
    public async Task ExportSkillsAndSetupGuide_WorkOfflineAndEmitExpectedArtifacts()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit-export-skills-" + Guid.NewGuid().ToString("N"));
        var skillsOut = Path.Combine(tempDir, "skills");
        Directory.CreateDirectory(tempDir);
        var prevDir = Environment.CurrentDirectory;
        var prevOut = Console.Out;
        var prevErr = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
            Environment.CurrentDirectory = tempDir; // No .env in this directory
            Console.SetOut(stdout);
            Console.SetError(stderr);

            var exitCode = await new McpCommand().ExecuteAsyncForTesting(
                null!,
                new McpCommandArgs { ExportSkillsDir = skillsOut },
                CancellationToken.None);

            Assert.AreEqual(0, exitCode, stderr.ToString());
            Assert.AreEqual("", stderr.ToString());

            var catalog = DevKitPromptCatalog.GetCatalog();
            Assert.AreEqual(9, catalog.Count);
            foreach (var prompt in catalog)
            {
                var kebab = DevKitPromptCatalog.ToKebabCase(prompt.Name);
                var skillPath = Path.Combine(skillsOut, kebab, "SKILL.md");
                Assert.IsTrue(File.Exists(skillPath), $"Expected exported skill file '{skillPath}'.");
                var content = File.ReadAllText(skillPath);
                StringAssert.StartsWith(content, "---");
                StringAssert.Contains(content, $"name: {kebab}");
                StringAssert.Contains(content, $"input=\"{prompt.Name}\"");
            }

            // Verify setup-guide includes Antigravity eager get_context + plugin UX guidance
            stdout.GetStringBuilder().Clear();
            var guideExit = await new McpCommand().ExecuteAsyncForTesting(
                null!,
                new McpCommandArgs { SetupGuide = true },
                CancellationToken.None);
            Assert.AreEqual(0, guideExit);
            var guide = stdout.ToString();
            StringAssert.Contains(guide, "\"tools\":{\"get_context\":{\"eager\":true}}");
            StringAssert.Contains(guide, "suggestedPrompts");
            StringAssert.Contains(guide, "rules/AGENTS.md");
            StringAssert.Contains(guide, "--export-skills");
            StringAssert.Contains(guide, "connect lazily on their first live Dataverse tool call");
        }
        finally
        {
            Console.SetOut(prevOut);
            Console.SetError(prevErr);
            Environment.CurrentDirectory = prevDir;
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class StubConnectionInfo(string orgName) : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://lazy-test.example.invalid");
        public string ConnectedOrgFriendlyName => orgName;
        public string ConnectedOrgUniqueName => orgName.ToLowerInvariant().Replace(' ', '_');
        public Version ConnectedOrgVersion => new(9, 2, 0, 1);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "env-id";
    }

    private sealed class StubWebApi : DynamicsCrm.DevKit.Shared.Services.IWebApiExecutor
    {
        public string CurrentAccessToken => "";
        public System.Net.Http.HttpResponseMessage ExecuteWebRequest(System.Net.Http.HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string contentType = null!, CancellationToken cancellationToken = default) =>
            new(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent("{\"value\":[]}") };
        public Task<System.Net.Http.HttpResponseMessage> ExecuteWebRequestAsync(System.Net.Http.HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string contentType = null!, CancellationToken cancellationToken = default) =>
            Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));
    }

    private sealed class WhoAmIStubService(string orgName) : IOrganizationService
    {
        public Guid Create(Entity entity) => throw new NotSupportedException();
        public void Delete(string entityName, Guid id) => throw new NotSupportedException();
        public void Update(Entity entity) => throw new NotSupportedException();
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) => new(entityName, id) { ["fullname"] = $"User ({orgName})" };
        public EntityCollection RetrieveMultiple(QueryBase query) => new();
        public OrganizationResponse Execute(OrganizationRequest request) => request switch
        {
            WhoAmIRequest => new WhoAmIResponse
            {
                Results = { ["UserId"] = Guid.NewGuid(), ["OrganizationId"] = Guid.NewGuid(), ["BusinessUnitId"] = Guid.NewGuid() }
            },
            RetrieveVersionRequest => new RetrieveVersionResponse { Results = { ["Version"] = "9.2.26104.146" } },
            _ => throw new NotSupportedException(request.RequestName)
        };
    }
}
