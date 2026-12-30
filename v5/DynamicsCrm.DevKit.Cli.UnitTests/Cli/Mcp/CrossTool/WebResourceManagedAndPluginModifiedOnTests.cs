#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class WebResourceManagedAndPluginModifiedOnTests
{
    [TestMethod]
    public void ManageAssets_Schema_ExposesIncludeManagedDefaultFalse()
    {
        var tool = new Tool
        {
            Name = "manage_assets",
            InputSchema = JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = new { resource = new { type = "string" }, action = new { type = "string" }, payload = new { type = "object" } }
            })
        };
        McpInputSchemaEnricher.Enrich(tool);
        var prop = JsonNode.Parse(tool.InputSchema.GetRawText())!["properties"]!["payload"]!["properties"]!["include_managed"]!.AsObject();
        Assert.AreEqual("boolean", prop["type"]!.GetValue<string>());
        Assert.IsFalse(prop["default"]!.GetValue<bool>());
    }

    [TestMethod]
    public async Task WebResourceList_IncludeManaged_ControlsFilterMetadataAndSummary()
    {
        string? capturedFetch = null;
        var managedWr = new Entity("webresource", Guid.NewGuid())
        {
            ["name"] = "hs_/app.js",
            ["displayname"] = "HS App",
            ["webresourcetype"] = new OptionSetValue(3),
            ["ismanaged"] = true
        };
        var unmanagedWr = new Entity("webresource", Guid.NewGuid())
        {
            ["name"] = "new_/custom.js",
            ["displayname"] = "Custom",
            ["webresourcetype"] = new OptionSetValue(3),
            ["ismanaged"] = false
        };

        using var fake = new FakeSdkClient
        {
            MirrorDraftReads = true,
            OnRetrieveMultiple = q =>
            {
                capturedFetch = (q as FetchExpression)?.Query;
                var excludesManaged = capturedFetch?.Contains("condition attribute='ismanaged'", StringComparison.OrdinalIgnoreCase) == true;
                return new EntityCollection(excludesManaged ? [unmanagedWr] : [unmanagedWr, managedWr]);
            }
        };
        var tool = new ManageWebResourceTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false));

        // Default: include_managed = false
        var defaultRes = await tool.manage_webresource_async("list");
        Assert.IsFalse(defaultRes.IsError == true, Text(defaultRes));
        StringAssert.Contains(capturedFetch!, "attribute='ismanaged' operator='eq' value='0'");
        StringAssert.Contains(Text(defaultRes), "1 web resource found.");
        StringAssert.Contains(Text(defaultRes), "managed excluded");
        var defaultData = Data(defaultRes);
        Assert.IsFalse(defaultData.GetProperty("includeManaged").GetBoolean());
        Assert.AreEqual(1, defaultData.GetProperty("totalCount").GetInt32());

        // include_managed = true
        var includeRes = await tool.manage_webresource_async("list", include_managed: true);
        Assert.IsFalse(includeRes.IsError == true, Text(includeRes));
        Assert.IsFalse(capturedFetch!.Contains("attribute='ismanaged' operator='eq' value='0'", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(capturedFetch.Contains("<filter type='and'>", StringComparison.OrdinalIgnoreCase));
        StringAssert.Contains(Text(includeRes), "2 web resources found.");
        Assert.IsFalse(Text(includeRes).Contains("managed excluded", StringComparison.OrdinalIgnoreCase));
        var includeData = Data(includeRes);
        Assert.IsTrue(includeData.GetProperty("includeManaged").GetBoolean());
        Assert.AreEqual(2, includeData.GetProperty("totalCount").GetInt32());
    }

    [TestMethod]
    public async Task GetPlugins_ListMode_IncludesIsoUtcModifiedOnForAssemblies()
    {
        var asmId = Guid.NewGuid();
        var asmNoDateId = Guid.NewGuid();
        var modified = new DateTime(2026, 12, 18, 11, 30, 45, DateTimeKind.Utc);
        string? assemblyFetch = null;

        using var fake = new FakeSdkClient
        {
            MirrorDraftReads = true,
            OnRetrieveMultiple = q =>
            {
                var fetch = (q as FetchExpression)?.Query ?? "";
                if (fetch.Contains("<entity name='pluginassembly'>", StringComparison.OrdinalIgnoreCase) &&
                    fetch.Contains("isolationmode", StringComparison.OrdinalIgnoreCase))
                {
                    assemblyFetch = fetch;
                    return new EntityCollection([
                        new Entity("pluginassembly", asmId)
                        {
                            ["name"] = "Contoso.Plugins",
                            ["version"] = "1.0.0.0",
                            ["isolationmode"] = new OptionSetValue(2),
                            ["sourcetype"] = new OptionSetValue(0),
                            ["ismanaged"] = false,
                            ["modifiedon"] = modified
                        },
                        new Entity("pluginassembly", asmNoDateId)
                        {
                            ["name"] = "Contoso.NoDate",
                            ["version"] = "1.0.0.0",
                            ["isolationmode"] = new OptionSetValue(2),
                            ["sourcetype"] = new OptionSetValue(0),
                            ["ismanaged"] = false
                        }
                    ]);
                }
                return new EntityCollection();
            }
        };

        var tool = new GetPluginsTool(fake.Client);
        var res = await tool.get_plugins();
        Assert.IsFalse(res.IsError == true, Text(res));
        StringAssert.Contains(assemblyFetch!, "<attribute name='modifiedon'/>");

        var assemblies = Data(res).GetProperty("assemblies").EnumerateArray().ToList();
        var withDate = assemblies.Single(a => a.GetProperty("name").GetString() == "Contoso.Plugins");
        Assert.AreEqual("2026-12-18T11:30:45Z", withDate.GetProperty("modifiedOn").GetString());

        var withoutDate = assemblies.Single(a => a.GetProperty("name").GetString() == "Contoso.NoDate");
        Assert.IsFalse(withoutDate.TryGetProperty("modifiedOn", out _));
    }

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static JsonElement Data(CallToolResult r)
    {
        var root = r.StructuredContent!.Value;
        return root.TryGetProperty("details", out var d) ? d : root;
    }
}
