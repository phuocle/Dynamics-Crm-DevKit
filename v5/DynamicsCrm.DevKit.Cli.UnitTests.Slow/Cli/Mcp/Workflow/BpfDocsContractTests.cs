#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Resources;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Workflow;

[TestClass]
public sealed class BpfDocsContractTests
{
    private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken = default) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }

    private static string ExtractBpfSectionFromServerLogicGuide()
    {
        var full = InstructionResources.ServerLogicGuide();
        var start = full.IndexOf("## `bpfs`", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0, "Expected '## `bpfs`' section in server_logic_guide.md.");
        var nextH2 = full.IndexOf("\n## ", start + 5, StringComparison.Ordinal);
        return nextH2 >= 0 ? full.Substring(start, nextH2 - start) : full.Substring(start);
    }

    private static JsonObject ExtractFirstJsonCodeBlock(string markdown)
    {
        var match = Regex.Match(markdown, @"```json\s*(\{[\s\S]*?\})\s*```", RegexOptions.Singleline);
        Assert.IsTrue(match.Success, "Expected a ```json ... ``` runnable example in docs://server_logic_guide#bpfs.");
        var parsed = JsonNode.Parse(match.Groups[1].Value);
        Assert.IsNotNull(parsed);
        return parsed.AsObject();
    }

    [TestMethod]
    public async Task ServerLogicGuide_BpfsSection_ValidateExample_RunsVerbatimViaManageLogic_WithZeroWrites()
    {
        var bpfsSection = ExtractBpfSectionFromServerLogicGuide();
        StringAssert.Contains(bpfsSection, "definition");
        StringAssert.Contains(bpfsSection, "create_definition");
        StringAssert.Contains(bpfsSection, "attributeName");

        var examplePayload = ExtractFirstJsonCodeBlock(bpfsSection);

        var writeCount = 0;
        using var fake = new FakeSdkClient
        {
            OnCreate = _ => { writeCount++; return Guid.NewGuid(); },
            OnUpdate = _ => { writeCount++; },
            OnDelete = (_, _) => { writeCount++; },
            OnExecute = req =>
            {
                if (req is CreateRequest or UpdateRequest or DeleteRequest or UpsertRequest)
                    writeCount++;
                return new OrganizationResponse();
            }
        };

        var bundle = new ConnectionBundle("test", fake.Client, dryRun: false, null, fake.Client, fake.Client, null!, null!, null!);
        var tool = new ManageLogicTool(new SingleResolver(bundle));

        var result = await tool.InvokeAsync(
            resource: "bpf",
            action: "validate",
            payload: examplePayload);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, writeCount, "manage_logic(resource='bpf', action='validate') must perform 0 writes.");

        Assert.IsNotNull(result.StructuredContent);
        var structured = JsonNode.Parse(result.StructuredContent.Value.GetRawText())!.AsObject();
        Assert.AreEqual(true, structured["valid"]?.GetValue<bool>());
        Assert.AreEqual(3, structured["stageCount"]?.GetValue<int>());
        Assert.AreEqual(2, structured["edgeCount"]?.GetValue<int>());
        Assert.AreEqual(0, structured["errorCount"]?.GetValue<int>());
    }

    [TestMethod]
    public async Task ManageLogic_BpfValidate_RejectsXaml_WhileCreateDefinitionAcceptsXamlInDryRun()
    {
        var writeCount = 0;
        using var fake = new FakeSdkClient
        {
            OnCreate = _ => { writeCount++; return Guid.NewGuid(); },
            OnUpdate = _ => { writeCount++; },
            OnDelete = (_, _) => { writeCount++; }
        };

        // 1. validate rejects payload.xaml
        var liveBundle = new ConnectionBundle("test", fake.Client, dryRun: false, null, fake.Client, fake.Client, null!, null!, null!);
        var liveTool = new ManageLogicTool(new SingleResolver(liveBundle));
        var validateWithXaml = await liveTool.InvokeAsync(
            resource: "bpf",
            action: "validate",
            payload: new JsonObject { ["xaml"] = "<Activity />" });

        Assert.IsTrue(validateWithXaml.IsError == true, "bpf:validate must reject payload.xaml.");
        StringAssert.Contains(validateWithXaml.GetText(), "xaml");
        Assert.AreEqual(0, writeCount);

        // 2. create_definition accepts payload.xaml (verified in DryRun with 0 writes)
        var dryBundle = new ConnectionBundle("test", fake.Client, dryRun: true, null, fake.Client, fake.Client, null!, null!, null!);
        var dryTool = new ManageLogicTool(new SingleResolver(dryBundle));
        var createDef = await dryTool.InvokeAsync(
            resource: "bpf",
            action: "create_definition",
            name: "Document Approval Process",
            entity_name: "account",
            payload: new JsonObject
            {
                ["uniquename"] = "abiz_docapproval",
                ["xaml"] = "<Activity xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><Sequence DisplayName=\"BPF\" /></Activity>"
            });

        Assert.IsFalse(createDef.IsError == true, createDef.GetText());
        Assert.AreEqual(0, writeCount);
    }
}
