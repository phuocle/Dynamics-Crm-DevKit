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

            var manageData = response.Tools.Single(tool => tool.Name == "manage_data");
            var data = ParseSchema(manageData)["properties"]!.AsObject();
            CollectionAssert.Contains(GetStringArray(data["action"]!.AsObject(), "enum"), "async_delete");
            CollectionAssert.Contains(GetStringArray(data["action"]!.AsObject(), "enum"), "undo");
            StringAssert.Contains(manageData.Description, "'file': info | upload | download | delete | undo");
            var payload = data["payload"]!["properties"]!.AsObject();
            Assert.AreEqual("string", payload["backup_path"]!["type"]!.GetValue<string>());
            StringAssert.Contains(payload["backup_path"]!["description"]!.GetValue<string>(), "file undo");
            Assert.IsFalse(payload.ContainsKey("entity_name"));
            Assert.IsFalse(payload.ContainsKey("job_id"));
            Assert.IsFalse(payload.ContainsKey("record_id"));
            Assert.IsTrue(payload["preview"]!["default"]!.GetValue<bool>());
            Assert.AreEqual("array", payload["records_json"]!["type"]!.GetValue<string>());
            Assert.AreEqual("object", payload["records_json"]!["items"]!["type"]!.GetValue<string>());
            Assert.AreEqual("string", payload["records_file_path"]!["type"]!.GetValue<string>());
            Assert.AreEqual("array", payload["key_fields"]!["type"]!.GetValue<string>());
            Assert.AreEqual("string", payload["key_fields"]!["items"]!["type"]!.GetValue<string>());

            var body = ParseSchema(response.Tools.Single(tool => tool.Name == "execute_webapi"))["properties"]!["body"]!.AsObject();
            Assert.AreEqual("object", body["type"]!.GetValue<string>());
            Assert.IsFalse(body.ContainsKey("items"));
            Assert.IsFalse(body.ContainsKey("oneOf"));
            Assert.IsFalse(body.ContainsKey("anyOf"));
            Assert.IsFalse(body.ContainsKey("required"));
            Assert.IsTrue(body["additionalProperties"]!.GetValue<bool>());
            Assert.IsFalse(body["properties"]!.AsObject().ContainsKey("reason"));

            var logic = ParseSchema(response.Tools.Single(tool => tool.Name == "manage_logic"))["properties"]!["payload"]!["properties"]!.AsObject();
            Assert.AreEqual("object", logic["definition_json"]!["type"]!.GetValue<string>());
            Assert.AreEqual("object", logic["arguments_json"]!["type"]!.GetValue<string>());
            foreach (var field in new[] { "request_parameters", "response_properties" })
            {
                Assert.AreEqual("array", logic[field]!["type"]!.GetValue<string>());
                Assert.AreEqual("object", logic[field]!["items"]!["type"]!.GetValue<string>());
            }

            // read_instruction binds JsonNode so a wrong JSON type gets the tool's [Error]/[Hint]/[Detail] shape,
            // but the wire schema must still advertise plain strings.
            var instruction = ParseSchema(response.Tools.Single(tool => tool.Name == "read_instruction"))["properties"]!.AsObject();
            foreach (var field in new[] { "name", "section" })
            {
                var property = instruction[field]!.AsObject();
                Assert.AreEqual("string", property["type"]!.GetValue<string>(), $"read_instruction.{field}");
                CollectionAssert.AreEquivalent(new[] { "type", "description" }, property.Select(p => p.Key).ToArray(),
                    $"read_instruction.{field} must advertise only type + description.");
            }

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

    [TestMethod]
    [DataRow("section", "[\"bulk_upsert\"]", "array")]
    [DataRow("section", "5", "number")]
    [DataRow("section", "true", "boolean")]
    [DataRow("section", "{\"key\":\"bulk_upsert\"}", "object")]
    [DataRow("name", "[\"docs://data_operations_guide\"]", "array")]
    public async Task ToolsCall_ReadInstructionWithNonStringArgument_ReturnsThreePartErrorOverTheWire(
        string parameter, string json, string receivedType)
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
            var arguments = new Dictionary<string, object?>
            {
                ["name"] = "docs://data_operations_guide",
                ["section"] = "bulk_upsert"
            };
            arguments[parameter] = JsonNode.Parse(json);

            var result = await client.CallToolAsync("read_instruction", arguments, cancellationToken: timeout.Token);

            Assert.IsTrue(result.IsError == true);
            var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));
            StringAssert.StartsWith(text, $"[Error] Parameter '{parameter}' must be a JSON string.\n[Hint] ");
            StringAssert.Contains(text, "\"code\":\"invalid_argument_type\"");
            StringAssert.Contains(text, $"\"receivedType\":\"{receivedType}\"");
            Assert.IsFalse(text.Contains("An error occurred invoking"), text);

            // The same call with plain strings still succeeds over the wire.
            var ok = await client.CallToolAsync("read_instruction", new Dictionary<string, object?>
            {
                ["name"] = "docs://data_operations_guide",
                ["section"] = "bulk_upsert"
            }, cancellationToken: timeout.Token);
            Assert.IsFalse(ok.IsError == true, string.Join("\n", ok.Content.OfType<TextContentBlock>().Select(block => block.Text)));
        }
        finally
        {
            await timeout.CancelAsync();
            try { await serverRun; } catch (OperationCanceledException) { }
        }
    }

    private static void AssertPopulatedObjects(JsonObject schema, string path)
    {
        Assert.IsTrue(schema.Count > 0, $"{path} has an empty schema.");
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
            ["read_instruction"] = ["name", "section"],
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
    public void Enrich_ExecuteWebApi_HeadersAcceptObjectsOrStrings()
    {
        var tools = BuildEnrichedTools();
        var props = ParseSchema(tools["execute_webapi"])["properties"]!.AsObject();

        CollectionAssert.AreEquivalent(
            new[] { "object", "string" },
            GetStringArray(props["headers"]!.AsObject(), "type"));
    }

    [DataRow("fields_json", """{"name":"Contoso"}""")]
    [DataRow("records_json", """[{"name":"Contoso"}]""")]
    [DataRow("key_fields", """["accountnumber"]""")]
    [DataRow("definition_json", """{"displayName":"Contoso","formula":"{result:1}"}""")]
    [DataRow("arguments_json", """{"count":1}""")]
    [DataRow("request_parameters", """[{"name":"count","type":"Integer"}]""")]
    [DataRow("response_properties", """[{"name":"result","type":"Boolean"}]""")]
    [DataRow("cell_updates_json", """[{"cell_name":"name","set_attributes":{"width":"125"}}]""")]
    [TestMethod]
    public void PayloadJson_NativeAndSerializedInputsUseTheSameParser(string key, string json)
    {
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

    [TestMethod]
    public void ManageSchema_ChoiceOptionsExposeColor_AndOptionColorsClarifiesChoiceOnly()
    {
        var tools = BuildEnrichedTools();
        var schema = ParseSchema(tools["manage_schema"]);
        var payloadProps = schema["properties"]!["payload"]!["properties"]!.AsObject();

        foreach (var key in new[] { "options", "add_options", "update_options" })
        {
            var itemProps = payloadProps[key]!["items"]!["properties"]!.AsObject();
            Assert.IsTrue(itemProps.ContainsKey("color"), $"manage_schema.payload.{key}.items should document 'color'.");
        }

        var optionColorsDesc = payloadProps["option_colors"]!["description"]!.GetValue<string>();
        StringAssert.Contains(optionColorsDesc, "choice only");
        StringAssert.Contains(optionColorsDesc, "color");
    }

    [TestMethod]
    public async Task ManageUi_ViewUpdate_AcceptsPublishPayloadKey()
    {
        var tool = new ManageUiTool(null!);
        var result = await tool.InvokeAsync(
            resource: "view",
            action: "update",
            entity_name: "account",
            id: Guid.NewGuid().ToString(),
            payload: new JsonObject { ["publish"] = false });

        // Fails on missing connection resolver (null!), NOT on unknown payload key validation.
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Assert.IsFalse(text.Contains("Unknown option/payload key", StringComparison.OrdinalIgnoreCase),
            $"manage_ui(view, update) must accept payload.publish, got: {text}");
    }
}
