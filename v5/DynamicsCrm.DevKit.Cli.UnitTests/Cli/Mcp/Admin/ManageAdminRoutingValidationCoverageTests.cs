using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Threading.Tasks;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
public sealed class ManageAdminRoutingValidationCoverageTests
{
    [TestMethod]
    public async Task Dispatcher_RejectsInvalidActionsAndUnsupportedSelectorsBeforeResolvingConnection()
    {
        var tool = new ManageAdminTool(null!);

        await AssertError(tool, null);
        await AssertError(tool, "unknown");
        await AssertError(tool, "field_security", action: "unsupported");
        await AssertError(tool, "field_security", action: "list", entityName: "account");
        await AssertError(tool, "field_security", action: "detail", target: "not-a-guid");
        await AssertError(tool, "field_security", action: "list", target: "unexpected");
        await AssertError(tool, "field_security", action: "assign", target: "00000000-0000-0000-0000-000000000001");
        await AssertError(tool, "field_security", action: "assign", target: "00000000-0000-0000-0000-000000000001",
            payload: new JsonObject { ["user_id"] = "not-a-guid" });
        await AssertError(tool, "env_setting", action: "bad-action");
        await AssertError(tool, "env_setting", action: "detail", solutionName: "DevKit");
        await AssertError(tool, "env_setting", action: "list", target: "unexpected");
        await AssertError(tool, "publisher", action: "list", entityName: "account");
        await AssertError(tool, "solution", action: "remove_active_layer", target: "not-a-guid");
        await AssertError(tool, "solution", action: "remove_active_layer", target: "00000000-0000-0000-0000-000000000001",
            payload: new JsonObject { ["component_type"] = 0 });
        await AssertError(tool, "solution", action: "export", entityName: "account");
        await AssertError(tool, "connection_ref", action: "list", entityName: "account");
        await AssertError(tool, "audit", action: "status", solutionName: "DevKit");
        await AssertError(tool, "diagnostics", action: "cleanup", entityName: "account");
        await AssertError(tool, "team", action: "list", solutionName: "DevKit");
        await AssertError(tool, "search_index", action: "status", solutionName: "DevKit");
        await AssertError(tool, "publish", action: "unsupported");
    }

    private static async Task AssertError(ManageAdminTool tool, string? resource, string? action = null,
        string? target = null, string? entityName = null, string? solutionName = null, JsonObject? payload = null)
    {
        var result = await tool.InvokeAsync(resource: resource, action: action, target: target,
            entity_name: entityName, solution_name: solutionName, payload: payload);
        Assert.IsTrue(result.IsError == true, result.StructuredContent?.GetRawText());
    }
}
