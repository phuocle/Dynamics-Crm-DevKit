#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;

[TestClass]
public sealed class McpInputSchemaEnricherTests
{
    public TestContext TestContext { get; set; } = null!;

    private static ServiceProvider BuildServerServices()
    {
        var services = new ServiceCollection();
        services.AddMcpServer()
            .WithToolsFromAssembly(typeof(McpServerHost).Assembly);
        services.PostConfigure<McpServerOptions>(options =>
            McpServerHost.ConfigureToolCatalog(options, McpServerHost.GetToolCatalog()));
        return services.BuildServiceProvider();
    }

    private static Dictionary<string, Tool> BuildEnrichedTools()
    {
        using var sp = BuildServerServices();
        var serverOptions = sp.GetRequiredService<IOptions<McpServerOptions>>().Value;
        Assert.IsNotNull(serverOptions.ToolCollection);

        return serverOptions.ToolCollection.ToDictionary(
            t => t.ProtocolTool.Name,
            t => t.ProtocolTool);
    }

    private static JsonObject ParseSchema(Tool tool)
    {
        var node = JsonNode.Parse(tool.InputSchema.GetRawText()) as JsonObject;
        Assert.IsNotNull(node, $"InputSchema for {tool.Name} must be a JSON object.");
        return node;
    }

    private static string[] GetStringArray(JsonObject obj, string propertyName)
    {
        var arr = obj[propertyName] as JsonArray;
        Assert.IsNotNull(arr, $"Expected array property '{propertyName}'.");
        return arr.Select(x => x!.GetValue<string>()).ToArray();
    }

    [TestMethod]
    public async Task ToolsList_AdvertisesAndExportsAllFourteenSchemas()
    {
        using var services = BuildServerServices();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pipeName = Guid.NewGuid().ToString("N");
        using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var clientPipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(serverPipe.WaitForConnectionAsync(timeout.Token), clientPipe.ConnectAsync(timeout.Token));

        var options = services.GetRequiredService<IOptions<McpServerOptions>>().Value;
        await using var server = McpServer.Create(new StreamServerTransport(serverPipe, serverPipe), options, serviceProvider: services);
        var serverRun = server.RunAsync(timeout.Token);
        try
        {
            await using var client = await McpClient.CreateAsync(new StreamClientTransport(clientPipe, clientPipe), cancellationToken: timeout.Token);
            var response = await client.ListToolsAsync(new ListToolsRequestParams(), timeout.Token);
            Assert.HasCount(14, response.Tools);
            Assert.IsNull(response.NextCursor);
            foreach (var tool in response.Tools)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(tool.Description), tool.Name);
                var schema = ParseSchema(tool);
                AssertPopulatedObjects(schema, tool.Name);
                var props = schema["properties"]!.AsObject();
                foreach (var field in new[] { "resource", "action", "mode", "method", "detail_level", "export_format" })
                {
                    if (props[field] is JsonObject property)
                        Assert.IsTrue(GetStringArray(property, "enum").Length > 0, $"{tool.Name}.{field}");
                }
            }

            var data = ParseSchema(response.Tools.Single(tool => tool.Name == "manage_data"))["properties"]!.AsObject();
            CollectionAssert.Contains(GetStringArray(data["action"]!.AsObject(), "enum"), "async_delete");
            var payload = data["payload"]!["properties"]!.AsObject();
            Assert.IsFalse(payload.ContainsKey("entity_name"));
            Assert.IsFalse(payload.ContainsKey("job_id"));
            Assert.IsFalse(payload.ContainsKey("record_id"));
            Assert.IsTrue(payload["preview"]!["default"]!.GetValue<bool>());

            var path = Path.Combine(TestContext.ResultsDirectory!, "mcp-tools-list.json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
            {
                tools = response.Tools.OrderBy(tool => tool.Name, StringComparer.Ordinal)
                    .Select(tool => new { name = tool.Name, description = tool.Description, inputSchema = tool.InputSchema })
            }, new JsonSerializerOptions { WriteIndented = true }), timeout.Token);
            TestContext.AddResultFile(path);
            TestContext.WriteLine(path);
        }
        finally
        {
            await timeout.CancelAsync();
            try { await serverRun; } catch (OperationCanceledException) { }
        }
    }

    private static void AssertPopulatedObjects(JsonObject schema, string path)
    {
        var type = schema["type"];
        if (type is JsonValue value && value.GetValue<string>() == "object" ||
            type is JsonArray types && types.Any(item => item!.GetValue<string>() == "object"))
        {
            Assert.IsTrue(schema["properties"] is JsonObject { Count: > 0 }, $"{path} has no declared properties.");
        }
        if (schema["properties"] is JsonObject properties)
        {
            foreach (var (key, property) in properties)
                AssertPopulatedObjects(property!.AsObject(), $"{path}.{key}");
        }
        if (schema["items"] is JsonObject items)
            AssertPopulatedObjects(items, $"{path}[]");
    }

    [TestMethod]
    public void Enrich_All14Tools_HaveExpectedRequiredAndEnums()
    {
        var tools = BuildEnrichedTools();
        Assert.AreEqual(14, tools.Count);

        var expectedRequired = new Dictionary<string, string[]>
        {
            ["query_data"] = ["mode"],
            ["execute_webapi"] = ["url"],
            ["inspect_automation"] = ["resource"],
            ["inspect_diagnostics"] = ["resource"],
            ["manage_schema"] = ["resource"],
            ["manage_ui"] = ["resource"],
            ["manage_commanding"] = ["resource"],
            ["manage_logic"] = ["resource"],
            ["manage_assets"] = ["resource"],
            ["manage_data"] = ["resource"],
            ["manage_admin"] = ["resource"]
        };

        foreach (var (toolName, reqFields) in expectedRequired)
        {
            var schema = ParseSchema(tools[toolName]);
            var actualReq = GetStringArray(schema, "required");
            CollectionAssert.AreEquivalent(reqFields, actualReq, $"Mismatch required for {toolName}");

            var props = schema["properties"]!.AsObject();
            foreach (var reqField in reqFields)
            {
                var prop = props[reqField]!.AsObject();
                Assert.AreEqual("string", prop["type"]?.GetValue<string>(), $"{toolName}.{reqField} should have non-null string type.");
                Assert.IsFalse(prop.ContainsKey("default"), $"{toolName}.{reqField} should not have default:null.");
            }
        }

        // Tools with optional defaults should not force required
        Assert.IsFalse(ParseSchema(tools["get_context"]).ContainsKey("required"));
        Assert.IsFalse(ParseSchema(tools["inspect_metadata"]).ContainsKey("required"));
        Assert.IsFalse(ParseSchema(tools["read_instruction"]).ContainsKey("required"));

        // Spot-check key enums
        var queryProps = ParseSchema(tools["query_data"])["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(
            new[] { "fetchxml", "sql", "search", "search_status" },
            GetStringArray(queryProps["mode"]!.AsObject(), "enum"));
        CollectionAssert.AreEquivalent(
            new[] { "compact", "full" },
            GetStringArray(queryProps["detail_level"]!.AsObject(), "enum"));
        CollectionAssert.AreEquivalent(
            new[] { "auto", "none", "csv", "json", "import_json" },
            GetStringArray(queryProps["export_format"]!.AsObject(), "enum"));

        var webApiProps = ParseSchema(tools["execute_webapi"])["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(
            new[] { "GET", "POST", "PUT", "PATCH", "DELETE" },
            GetStringArray(webApiProps["method"]!.AsObject(), "enum"));

        var ctxProps = ParseSchema(tools["get_context"])["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(
            new[] { "whoami", "connections", "parse_url" },
            GetStringArray(ctxProps["action"]!.AsObject(), "enum"));

        var metaProps = ParseSchema(tools["inspect_metadata"])["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(
            new[] { "compact", "standard", "full" },
            GetStringArray(metaProps["detail_level"]!.AsObject(), "enum"));
    }

    [TestMethod]
    public void Enrich_All10RouterTools_HaveRichObjectSchemaWithoutSyntheticReason()
    {
        var tools = BuildEnrichedTools();

        var objectParams = new Dictionary<string, string>
        {
            ["inspect_metadata"] = "options",
            ["inspect_automation"] = "options",
            ["inspect_diagnostics"] = "options",
            ["manage_schema"] = "payload",
            ["manage_ui"] = "payload",
            ["manage_commanding"] = "payload",
            ["manage_logic"] = "payload",
            ["manage_assets"] = "payload",
            ["manage_data"] = "payload",
            ["manage_admin"] = "payload"
        };

        foreach (var (toolName, paramName) in objectParams)
        {
            var schema = ParseSchema(tools[toolName]);
            var objParam = schema["properties"]![paramName]!.AsObject();

            Assert.AreEqual("object", objParam["type"]?.GetValue<string>(), $"{toolName}.{paramName} type should be object.");
            Assert.IsTrue(objParam["additionalProperties"]?.GetValue<bool>() == true, $"{toolName}.{paramName} must set additionalProperties:true.");
            Assert.IsFalse(objParam.ContainsKey("required"), $"{toolName}.{paramName} must not have required fields.");
            Assert.IsFalse(objParam.ContainsKey("default"), $"{toolName}.{paramName} must not have default:null.");

            var nestedProps = objParam["properties"] as JsonObject;
            Assert.IsNotNull(nestedProps, $"{toolName}.{paramName} should declare common optional properties.");
            Assert.IsTrue(nestedProps.Count > 0, $"{toolName}.{paramName} should have at least one declared property.");
            Assert.IsFalse(nestedProps.ContainsKey("reason"), $"{toolName}.{paramName} must not declare synthetic 'reason'.");
        }
    }

    [TestMethod]
    public void Enrich_ExecuteWebApi_BodyAndHeadersAcceptObjectsOrStrings()
    {
        var tools = BuildEnrichedTools();
        var props = ParseSchema(tools["execute_webapi"])["properties"]!.AsObject();

        CollectionAssert.AreEquivalent(
            new[] { "object", "array", "string" },
            GetStringArray(props["body"]!.AsObject(), "type"));
        Assert.IsNull(props["body"]!["items"]!["type"], "Request arrays can contain any JSON value.");

        CollectionAssert.AreEquivalent(
            new[] { "object", "string" },
            GetStringArray(props["headers"]!.AsObject(), "type"));
    }

    [DataRow("manage_data", "fields_json", "object", """{"name":"Contoso"}""")]
    [DataRow("manage_data", "records_json", "array", """[{"name":"Contoso"}]""")]
    [DataRow("manage_logic", "definition_json", "object", """{"displayName":"Contoso","formula":"{result:1}"}""")]
    [DataRow("manage_logic", "arguments_json", "object", """{"count":1}""")]
    [DataRow("manage_ui", "cell_updates_json", "array", """[{"cell_name":"name","set_attributes":{"width":"125"}}]""")]
    [TestMethod]
    public void PayloadJson_NativeAndSerializedInputsUseTheSameParser(string toolName, string key, string type, string json)
    {
        var props = ParseSchema(BuildEnrichedTools()[toolName])["properties"]!["payload"]!["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(new[] { type, "string" }, GetStringArray(props[key]!.AsObject(), "type"));
        Assert.AreEqual(json, McpPayload.From(new JsonObject { [key] = JsonNode.Parse(json) }).GetJsonString(key));
        Assert.AreEqual(json, McpPayload.From(new JsonObject { [key] = JsonValue.Create(json) }).GetJsonString(key));
    }

    [TestMethod]
    public void ExecuteWebApi_CoerceJsonNodeToString_HandlesNullStringObjectAndArray()
    {
        Assert.AreEqual("", ExecuteWebApiTool.CoerceJsonNodeToString(null));
        Assert.AreEqual("{\"name\":\"Contoso\"}", ExecuteWebApiTool.CoerceJsonNodeToString(JsonValue.Create("{\"name\":\"Contoso\"}")));

        var obj = new JsonObject { ["Prefer"] = "return=representation" };
        Assert.AreEqual("{\"Prefer\":\"return=representation\"}", ExecuteWebApiTool.CoerceJsonNodeToString(obj));

        var arr = new JsonArray { 1, 2 };
        Assert.AreEqual("[1,2]", ExecuteWebApiTool.CoerceJsonNodeToString(arr));
    }

    [TestMethod]
    public void Enrich_HandlesNullAndUnknownToolsGracefully()
    {
        McpInputSchemaEnricher.Enrich(null);

        var unknown = new Tool
        {
            Name = "unknown_tool",
            InputSchema = JsonSerializer.SerializeToElement(new { type = "object" })
        };
        var before = unknown.InputSchema.GetRawText();
        McpInputSchemaEnricher.Enrich(unknown);
        Assert.AreEqual(before, unknown.InputSchema.GetRawText());
    }
}
