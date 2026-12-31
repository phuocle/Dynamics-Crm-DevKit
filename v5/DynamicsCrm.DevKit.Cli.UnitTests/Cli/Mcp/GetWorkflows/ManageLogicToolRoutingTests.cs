#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetWorkflows;

[TestClass]
public sealed class ManageLogicToolRoutingTests
{
    private static ManageLogicTool MakeTool() => new(A.Fake<IMcpConnectionResolver>());

    [TestMethod]
    public async Task InvokeAsync_ValidatesResourceAndActionRoutingErrors()
    {
        var tool = MakeTool();

        // Missing resource
        Assert.IsTrue((await tool.InvokeAsync(resource: "")).IsError == true);

        // Unknown resource
        Assert.IsTrue((await tool.InvokeAsync(resource: "bogus")).IsError == true);

        // Unknown payload key checks across resources
        var badKey = JsonNode.Parse("""{"not_a_real_key":1}""") as JsonObject;
        Assert.IsTrue((await tool.InvokeAsync(resource: "classic_action", action: "list", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "duplicate_rule", action: "list", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "workflow", action: "validate", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "workflow", action: "execute_workflow", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "custom_api", action: "list", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "function", action: "list", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "business_rule", action: "validate", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "bpf", action: "validate", payload: badKey)).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "flow", action: "validate_definition", payload: badKey)).IsError == true);

        // workflow create/update/execute_workflow argument guards
        Assert.IsTrue((await tool.InvokeAsync(resource: "workflow", action: "create", id: "abc", name: "WF")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "workflow", action: "create", name: "")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "workflow", action: "update", id: "not-a-guid")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "workflow", action: "execute_workflow", id: "")).IsError == true);
    }
}
