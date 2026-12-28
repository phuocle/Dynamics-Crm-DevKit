#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Admin;

[TestClass]
public sealed class ManageAdminToolRoutingTests
{
    private static ManageAdminTool MakeTool() => new(A.Fake<IMcpConnectionResolver>());

    [TestMethod]
    public async Task InvokeAsync_ValidatesResourceAndUnknownPayloadKeys()
    {
        var tool = MakeTool();

        Assert.IsTrue((await tool.InvokeAsync(resource: "")).IsError == true);
        Assert.IsTrue((await tool.InvokeAsync(resource: "bogus_resource")).IsError == true);

        var badKey = JsonNode.Parse("""{"not_a_real_key":1}""") as JsonObject;
        var resources = new[]
        {
            "role", "environment_variable", "publisher", "solution", "connection_reference",
            "user_settings", "environment_setting", "field_security_profile", "masking_rule",
            "audit", "team", "search_index", "user", "business_unit", "retention_policy",
            "currency", "service_endpoint", "sharepoint", "queue", "connection_role", "hierarchy"
        };

        foreach (var r in resources)
        {
            var res = await tool.InvokeAsync(resource: r, action: "list", payload: badKey);
            Assert.IsTrue(res.IsError == true, $"Expected error for resource '{r}' with unknown payload key.");
        }
    }
}
