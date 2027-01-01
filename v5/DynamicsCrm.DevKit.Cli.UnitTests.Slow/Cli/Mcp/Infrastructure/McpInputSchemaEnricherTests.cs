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
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Infrastructure;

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

            // Bind the catalog to the exact embedded Markdown without changing the measured tools array.
            var sections = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var guide in ReadInstructionTool.GuideEntries)
                foreach (var section in ReadInstructionTool.ParseSections(await guide.Load()))
                    sections.Add($"{guide.Name}/{section.Key}", section.Content);
            var sectionBytes = JsonSerializer.SerializeToUtf8Bytes(sections);
            var sectionsPath = Path.Combine(TestContext.ResultsDirectory!, "mcp-guide-sections.json");
            await File.WriteAllBytesAsync(sectionsPath, sectionBytes, timeout.Token);
            TestContext.AddResultFile(sectionsPath);

            var path = Path.Combine(TestContext.ResultsDirectory!, "mcp-tools-list.json");
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
            {
                guideSectionsSha256 = Convert.ToHexStringLower(SHA256.HashData(sectionBytes)),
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
    public void CompactCatalog_RoutesAreDiscoverableWithoutRepeatingSelectors()
    {
        foreach (var (name, tool) in BuildEnrichedTools())
        {
            var properties = ParseSchema(tool)["properties"]!.AsObject();
            var selector = name == "query_data" ? "mode" : "resource";
            if (properties[selector] is not JsonObject field) continue;

            Assert.IsFalse(field.ContainsKey("description"), name);
            foreach (var resource in GetStringArray(field, "enum"))
                StringAssert.Contains(tool.Description!, resource, name);

            if (!name.StartsWith("manage_", StringComparison.Ordinal)) continue;
            var action = properties["action"]!.AsObject();
            Assert.IsFalse(action.ContainsKey("description"), name);
            Assert.IsTrue(GetStringArray(action, "enum").Length > 0, name);
        }
    }

    [TestMethod]
    public void CompactCatalog_OmittingProseKeepsDescriptionFieldsAndTypedDefaults()
    {
        var tools = BuildEnrichedTools();
        JsonObject Payload(string name) => ParseSchema(tools[name])["properties"]!["payload"]!["properties"]!.AsObject();
        foreach (var name in new[] { "manage_admin", "manage_schema", "manage_ui", "manage_assets" })
        {
            var field = Payload(name)["description"]!.AsObject();
            Assert.AreEqual("string", field["type"]!.GetValue<string>(), name);
            Assert.IsFalse(field.ContainsKey("description"), name);
        }

        var schema = Payload("manage_schema");
        CollectionAssert.AreEqual(new[] { "None", "HeatMap", "LineChart", "RadialDial", "StarRating" },
            GetStringArray(schema["visualization"]!.AsObject(), "enum"));
        Assert.IsTrue(schema["publish"]!["default"]!.GetValue<bool>());
        Assert.AreEqual("boolean", schema["is_sla_enabled"]!["type"]!.GetValue<string>());
        Assert.AreEqual("integer", schema["options"]!["items"]!["properties"]!["value"]!["type"]!.GetValue<string>());
        Assert.AreEqual("boolean", Payload("manage_ui")["enable_filtering"]!["type"]!.GetValue<string>());
        Assert.IsTrue(Payload("manage_data")["preview"]!["default"]!.GetValue<bool>());
        Assert.IsTrue(Payload("manage_admin")["settings"]!["additionalProperties"]!.GetValue<bool>());
    }

    [TestMethod]
    public void ResultOptions_AdvertiseFullResultsByDefault()
    {
        var tools = BuildEnrichedTools();
        foreach (var (name, container, key) in new[]
        {
            ("inspect_metadata", "options", "include_relationships"),
            ("manage_ui", "payload", "include_view_definition"),
            ("inspect_diagnostics", "options", "include_findings")
        })
        {
            var option = ParseSchema(tools[name])["properties"]![container]!["properties"]![key]!;
            Assert.AreEqual("boolean", option["type"]!.GetValue<string>(), key);
            Assert.IsTrue(option["default"]!.GetValue<bool>(), key);
            StringAssert.Contains(option["description"]!.GetValue<string>(), "false");
        }
        var metaOpts = ParseSchema(tools["inspect_metadata"])["properties"]!["options"]!["properties"]!.AsObject();
        Assert.IsFalse(metaOpts.ContainsKey("include_raw_formula"), "Zero-XAML: include_raw_formula must not be exposed.");
    }

    [TestMethod]
    public void CompactCatalog_KeepsRoutingAndDestructiveActionGuards()
    {
        var tools = BuildEnrichedTools();
        StringAssert.Contains(tools["manage_commanding"].Description!, "DEFAULT to resource='ribbon'");
        StringAssert.Contains(tools["manage_commanding"].Description!, "resource='command' ONLY");
        StringAssert.Contains(tools["manage_admin"].Description!, "prepare_batch for all_users or over 100 users");
        StringAssert.Contains(tools["manage_schema"].Description!, "two-factor MCP Elicitation");
        StringAssert.Contains(tools["manage_data"].Description!, "SysAdmin + 2FA");
        StringAssert.Contains(tools["execute_webapi"].Description!, "verified row CRUD");
        StringAssert.Contains(tools["query_data"].Description!, "No SELECT *");
    }

    [TestMethod]
    public void InspectMetadata_ComponentType_AdvertisesPositiveCodesAndOptionalSolutionFilter()
    {
        var schema = ParseSchema(BuildEnrichedTools()["inspect_metadata"]);
        var filter = schema["properties"]!["options"]!["properties"]!["component_type"]!.AsObject();
        CollectionAssert.AreEquivalent(new[] { "integer", "string", "array", "null" }, GetStringArray(filter, "type"));
        Assert.AreEqual(1, filter["minItems"]!.GetValue<int>());
        var item = filter["items"]!.AsObject();
        CollectionAssert.AreEquivalent(new[] { "integer", "string" }, GetStringArray(item, "type"));
        foreach (var (code, acceptsCsv) in new[] { (filter, true), (item, false) })
        {
            Assert.AreEqual(1, code["minimum"]!.GetValue<int>());
            Assert.AreEqual(int.MaxValue, code["maximum"]!.GetValue<int>());
            var pattern = new Regex(code["pattern"]!.GetValue<string>());
            Assert.IsTrue(pattern.IsMatch(" 61 "));
            Assert.IsTrue(pattern.IsMatch("+001"));
            foreach (var valid in new[] { "999999999", "1999999999", "2099999999", "2139999999", "2146999999",
                "2147399999", "2147479999", "2147482999", "2147483599", "2147483639", " +0002147483647 " })
                Assert.IsTrue(pattern.IsMatch(valid), valid);
            foreach (var invalid in new[] { "", "0", "-1", "1,", "1,,60", "1,0", "abc", "1.0",
                "1, ", "1,+", "1,++1", "1 +2" })
                Assert.IsFalse(pattern.IsMatch(invalid), invalid);
            Assert.AreEqual(acceptsCsv, pattern.IsMatch("61, 1, 61"));
            Assert.AreEqual(acceptsCsv, pattern.IsMatch("2147483647, +0001, 2147483647"));
        }
    }

    [TestMethod]
    public void InspectMetadata_ComponentType_OnlyAllowsListsForExplicitSolutionComponents()
    {
        var schema = ParseSchema(BuildEnrichedTools()["inspect_metadata"]);
        var condition = schema["if"] as JsonObject;
        Assert.IsNotNull(condition);
        CollectionAssert.AreEqual(new[] { "resource" }, GetStringArray(condition, "required"));
        Assert.AreEqual("solution_components", condition["properties"]!["resource"]!["const"]!.GetValue<string>());
        var single = schema["else"]!["properties"]!["options"]!["properties"]!["component_type"]!;
        Assert.AreEqual("integer", single["type"]!.GetValue<string>());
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
            new[] { "fetchxml", "sql", "search", "suggest", "autocomplete", "search_status" },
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
            new[] { "whoami", "connections", "prompts", "parse_url" },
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
    public void ManageAdmin_DoNotIncludeSubcomponents_DocumentsConditionalDefaultWithoutFixedDefault()
    {
        var tools = BuildEnrichedTools();
        var schema = ParseSchema(tools["manage_admin"]);
        var prop = schema["properties"]!["payload"]!["properties"]!["do_not_include_subcomponents"]!.AsObject();

        Assert.IsFalse(prop.ContainsKey("default"), "Conditional default should not publish a fixed JSON Schema default.");
        var desc = prop["description"]!.GetValue<string>();
        StringAssert.Contains(desc, "component_type 1");
        StringAssert.Contains(desc, "false");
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

    [TestMethod]
    public void Phase1_QuickWinSchemaFixes_AreReflectedInEnrichedSchemas()
    {
        var tools = BuildEnrichedTools();

        var manageUi = tools["manage_ui"];
        var uiDesc = manageUi.Description ?? "";
        foreach (var expectedToken in new[] { "apply_modern", "add_entity", "update_navigation", "bind_control", "| form |", "| theme |", "| offline_profile |" })
            StringAssert.Contains(uiDesc, expectedToken);
        var uiPayload = ParseSchema(manageUi)["properties"]!["payload"]!["properties"]!.AsObject();
        Assert.IsTrue(uiPayload.ContainsKey("app"), "manage_ui.payload should declare 'app'.");

        var manageAssets = tools["manage_assets"];
        var assetsDesc = manageAssets.Description ?? "";
        StringAssert.Contains(assetsDesc, "local .rdl");
        StringAssert.Contains(assetsDesc, "devkit report --type upload --create");

        var autoOpts = ParseSchema(tools["inspect_automation"])["properties"]!["options"]!["properties"]!.AsObject();
        var stage = autoOpts["stage"]!.AsObject();
        Assert.AreEqual("string", stage["type"]!.GetValue<string>());
        CollectionAssert.AreEquivalent(
            new[] { "prevalidation", "preoperation", "postoperation", "mainoperation" },
            GetStringArray(stage, "enum"));

        var diagOpts = ParseSchema(tools["inspect_diagnostics"])["properties"]!["options"]!["properties"]!.AsObject();
        var userFilterDesc = diagOpts["user_filter"]!["description"]!.GetValue<string>();
        StringAssert.Contains(userFilterDesc, "email");
        Assert.IsFalse(userFilterDesc.Contains("GUID", StringComparison.Ordinal));
        var opEnum = GetStringArray(diagOpts["operation"]!.AsObject(), "enum");
        CollectionAssert.Contains(opEnum, "SetState");
        CollectionAssert.DoesNotContain(opEnum, "Qualify");
        CollectionAssert.DoesNotContain(opEnum, "Disqualify");

        var schemaPayload = ParseSchema(tools["manage_schema"])["properties"]!["payload"]!["properties"]!.AsObject();
        Assert.IsFalse(schemaPayload.ContainsKey("formula_definition"), "Zero-XAML: legacy formula_definition must be removed.");
        Assert.IsFalse(schemaPayload.ContainsKey("raw_formula_definition"), "Zero-XAML: legacy raw_formula_definition must be removed.");
        Assert.IsFalse(schemaPayload.ContainsKey("formula_source_type"), "Zero-XAML: legacy formula_source_type must be removed.");
        Assert.IsTrue(schemaPayload.ContainsKey("calculated_definition"));
        Assert.IsTrue(schemaPayload.ContainsKey("rollup_definition"));
        Assert.IsTrue(schemaPayload.ContainsKey("formula_expression"));

        var logicPayload = ParseSchema(tools["manage_logic"])["properties"]!["payload"]!["properties"]!.AsObject();
        Assert.IsFalse(logicPayload.ContainsKey("include_xaml"), "Zero-XAML: include_xaml must be removed from manage_logic.");
        var reqProps = logicPayload["request_parameters"]!["items"]!["properties"]!.AsObject();
        var resProps = logicPayload["response_properties"]!["items"]!["properties"]!.AsObject();
        Assert.IsTrue(reqProps.ContainsKey("is_optional"), "request_parameters should include is_optional.");
        Assert.IsFalse(resProps.ContainsKey("is_optional"), "response_properties must not include is_optional.");
    }

    [TestMethod]
    public async Task Phase2_ClosedSetEnumsAndOrphanResourceGuides_AreReflectedInEnrichedSchemas()
    {
        var tools = BuildEnrichedTools();

        var metaOpts = ParseSchema(tools["inspect_metadata"])["properties"]!["options"]!["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(new[] { "standard", "virtual", "elastic", "activity" }, GetStringArray(metaOpts["table_type"]!.AsObject(), "enum"));
        CollectionAssert.AreEquivalent(new[] { "get_auto_number_seed", "get_labels", "list_providers", "list_sources", "detail", "bundle_info" }, GetStringArray(metaOpts["action"]!.AsObject(), "enum"));
        Assert.AreEqual("string", metaOpts["attribute_name"]!["type"]!.GetValue<string>());
        CollectionAssert.AreEquivalent(new[] { "for_delete", "dependent", "required" }, GetStringArray(metaOpts["mode"]!.AsObject(), "enum"));
        CollectionAssert.AreEquivalent(new[] { "contains", "prefix", "exact" }, GetStringArray(metaOpts["name_match"]!.AsObject(), "enum"));
        CollectionAssert.AreEquivalent(new[] { "solution", "table", "env_vars", "roles" }, GetStringArray(metaOpts["scope"]!.AsObject(), "enum"));

        var queryProps = ParseSchema(tools["query_data"])["properties"]!.AsObject();
        var ctType = queryProps["continuation_token"]!["type"]!;
        Assert.IsTrue(ctType is JsonValue v && v.GetValue<string>() == "string" ||
                      ctType is JsonArray arr && arr.Any(x => x!.GetValue<string>() == "string"));

        var autoOpts = ParseSchema(tools["inspect_automation"])["properties"]!["options"]!["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(new[] { "sync", "async", "background", "realtime" }, GetStringArray(autoOpts["mode"]!.AsObject(), "enum"));
        CollectionAssert.Contains(GetStringArray(autoOpts["status_filter"]!.AsObject(), "enum"), "cancelled");

        var diagOpts = ParseSchema(tools["inspect_diagnostics"])["properties"]!["options"]!["properties"]!.AsObject();
        CollectionAssert.Contains(GetStringArray(diagOpts["operation"]!.AsObject(), "enum"), "SetState");
        CollectionAssert.AreEquivalent(new[] { "sync", "async" }, GetStringArray(diagOpts["mode"]!.AsObject(), "enum"));
        CollectionAssert.Contains(GetStringArray(diagOpts["checks"]!["items"]!.AsObject(), "enum"), "active_layers");
        CollectionAssert.AreEquivalent(new[] { "activity", "table", "organization" }, GetStringArray(diagOpts["scope"]!.AsObject(), "enum"));
        CollectionAssert.AreEquivalent(new[] { "list", "steps", "detail", "history", "import_log" }, GetStringArray(diagOpts["action"]!.AsObject(), "enum"));
        Assert.IsTrue(diagOpts.ContainsKey("top_n"));
        Assert.IsTrue(diagOpts.ContainsKey("cursor"));
        Assert.IsTrue(diagOpts.ContainsKey("workflow_id"));
        Assert.IsTrue(diagOpts.ContainsKey("instance_id"));
        var diagResources = GetStringArray(ParseSchema(tools["inspect_diagnostics"])["properties"]!["resource"]!.AsObject(), "enum");
        CollectionAssert.Contains(diagResources, "workflow_log");

        var schemaPayload = ParseSchema(tools["manage_schema"])["properties"]!["payload"]!["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(new[] { "User", "Organization" }, GetStringArray(schemaPayload["ownership_type"]!.AsObject(), "enum"));
        CollectionAssert.Contains(GetStringArray(schemaPayload["attribute_type"]!.AsObject(), "enum"), "multipicklist");
        CollectionAssert.AreEquivalent(new[] { "Parental", "Referential", "ReferentialRestrictDelete" }, GetStringArray(schemaPayload["cascade_preset"]!.AsObject(), "enum"));

        var uiPayload = ParseSchema(tools["manage_ui"])["properties"]!["payload"]!["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(new[] { "active", "inactive" }, GetStringArray(uiPayload["state"]!.AsObject(), "enum"));
        CollectionAssert.Contains(GetStringArray(uiPayload["chart_type"]!.AsObject(), "enum"), "Doughnut");
        CollectionAssert.Contains(GetStringArray(uiPayload["chart_type"]!.AsObject(), "enum"), "StackedColumn100");
        CollectionAssert.Contains(GetStringArray(uiPayload["chart_type"]!.AsObject(), "enum"), "StackedBar100");
        CollectionAssert.Contains(GetStringArray(uiPayload["chart_type"]!.AsObject(), "enum"), "StackedArea100");
        CollectionAssert.AreEquivalent(new[] { "day", "week", "month", "quarter", "year" }, GetStringArray(uiPayload["date_grouping"]!.AsObject(), "enum"));
        CollectionAssert.AreEquivalent(new[] { "system", "personal" }, GetStringArray(uiPayload["scope"]!.AsObject(), "enum"));
        CollectionAssert.Contains(GetStringArray(uiPayload["kind"]!.AsObject(), "enum"), "powerbi");
        CollectionAssert.Contains(GetStringArray(uiPayload["layout"]!.AsObject(), "enum"), "focal_left");
        var tileColumnSchema = uiPayload["tiles"]!["items"]!["properties"]!["column"]!.AsObject();
        StringAssert.Contains(tileColumnSchema["description"]!.GetValue<string>(), "1-based");
        Assert.AreEqual(1, tileColumnSchema["minimum"]!.GetValue<int>());
        var tileProps = uiPayload["tiles"]!["items"]!["properties"]!.AsObject();
        Assert.AreEqual("boolean", tileProps["enable_chart_picker"]!["type"]!.GetValue<string>());

        var cmdPayload = ParseSchema(tools["manage_commanding"])["properties"]!["payload"]!["properties"]!.AsObject();
        Assert.IsFalse(cmdPayload.ContainsKey("publish_scope"), "manage_commanding.payload must not advertise publish_scope.");
        CollectionAssert.Contains(GetStringArray(cmdPayload["location"]!.AsObject(), "enum"), "main_grid");
        CollectionAssert.AreEquivalent(new[] { "none", "javascript", "formula" }, GetStringArray(cmdPayload["onclick_type"]!.AsObject(), "enum"));
        CollectionAssert.AreEquivalent(new[] { "app", "table", "global" }, GetStringArray(cmdPayload["scope"]!.AsObject(), "enum"));

        var logicPayload = ParseSchema(tools["manage_logic"])["properties"]!["payload"]!["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(new[] { "add", "update", "remove" }, GetStringArray(logicPayload["request_parameters"]!["items"]!["properties"]!["action"]!.AsObject(), "enum"));

        var assetsPayload = ParseSchema(tools["manage_assets"])["properties"]!["payload"]!["properties"]!.AsObject();
        CollectionAssert.Contains(GetStringArray(assetsPayload["type"]!.AsObject(), "enum"), "resx");

        var dataPayload = ParseSchema(tools["manage_data"])["properties"]!["payload"]!["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(new[] { "on", "off" }, GetStringArray(dataPayload["turn"]!.AsObject(), "enum"));
        CollectionAssert.Contains(GetStringArray(dataPayload["access_rights"]!["items"]!.AsObject(), "enum"), "AppendTo");

        var admin = ParseSchema(tools["manage_admin"])["properties"]!.AsObject();
        CollectionAssert.Contains(GetStringArray(admin["resource"]!.AsObject(), "enum"), "user_setting");
        CollectionAssert.Contains(GetStringArray(admin["action"]!.AsObject(), "enum"), "list_timezones");
        var adminPayload = admin["payload"]!["properties"]!.AsObject();
        foreach (var action in new[] { "copy", "compare", "list_currencies", "list_languages", "list_locales" })
            CollectionAssert.Contains(GetStringArray(admin["action"]!.AsObject(), "enum"), action);
        foreach (var action in new[] { "bulk_set", "bulk_copy", "export", "import", "list_presets", "apply_preset", "save_preset", "delete_preset", "preview" })
            CollectionAssert.Contains(GetStringArray(admin["action"]!.AsObject(), "enum"), action);
        foreach (var action in new[] { "list_targets", "bulk_compare", "validate", "prepare_batch", "apply_batch",
            "batch_status", "resume_batch", "batch_detail", "history", "reset_regional" })
            CollectionAssert.Contains(GetStringArray(admin["action"]!.AsObject(), "enum"), action);
        Assert.AreEqual("string", adminPayload["role_name"]!["type"]!.GetValue<string>());
        Assert.AreEqual("string", adminPayload["setting"]!["type"]!.GetValue<string>());
        Assert.IsNull(adminPayload["setting"]!["enum"]);
        Assert.AreEqual("object", adminPayload["settings"]!["type"]!.GetValue<string>());
        Assert.IsTrue(adminPayload["settings"]!["additionalProperties"]!.GetValue<bool>());
        Assert.IsTrue(tools["manage_admin"].InputSchema.GetRawText().Length <= ToolSchemaBudgetTests.DefaultToolMaxBytes,
            $"manage_admin InputSchema regressed in size: {tools["manage_admin"].InputSchema.GetRawText().Length} chars.");
        CollectionAssert.Contains(GetStringArray(adminPayload["privileges"]!["items"]!["properties"]!["depth"]!.AsObject(), "enum"), "Parent:ChildBU");
        CollectionAssert.Contains(GetStringArray(adminPayload["type"]!.AsObject(), "enum"), "secret");
        foreach (var expectedMode in new[] { "bulk_delete", "partitions" })
            CollectionAssert.Contains(GetStringArray(adminPayload["mode"]!.AsObject(), "enum"), expectedMode);

        // Verify orphan resource guides resolve cleanly via read_instruction
        var reader = new ReadInstructionTool();
        var appSections = await reader.read_instruction(
            JsonValue.Create("docs://instructions_for_manage_app"),
            JsonValue.Create("theme, offline_profile"));
        Assert.IsFalse(appSections.IsError == true);
        var adminSections = await reader.read_instruction(
            JsonValue.Create("docs://instructions_for_manage_admin"),
            JsonValue.Create("search_index, user_setting"));
        Assert.IsFalse(adminSections.IsError == true);
        CollectionAssert.AreEqual(new[] { "search_index", "user_setting" },
            adminSections.StructuredContent!.Value.GetProperty("matchedSections").EnumerateArray().Select(key => key.GetString()).ToArray());
        StringAssert.Contains(adminSections.StructuredContent!.Value.GetProperty("content").GetString(), "bulk_copy");
        var batchGuide = await reader.read_instruction(JsonValue.Create("docs://instructions_for_manage_admin"),
            JsonValue.Create("user_setting_batches"));
        Assert.IsFalse(batchGuide.IsError == true);
        StringAssert.Contains(batchGuide.StructuredContent!.Value.GetProperty("content").GetString(), "resume_batch");
    }

    [TestMethod]
    public async Task Phase3_AiExperiencePolishAndFlyoutSequence_AreReflected()
    {
        var tools = BuildEnrichedTools();

        var cmdPayload = ParseSchema(tools["manage_commanding"])["properties"]!["payload"]!["properties"]!.AsObject();
        var ribbonOpActions = GetStringArray(cmdPayload["operations"]!["items"]!["properties"]!["action"]!.AsObject(), "enum");
        Assert.AreEqual(25, ribbonOpActions.Length);
        CollectionAssert.Contains(ribbonOpActions, "uncustomise_button");
        CollectionAssert.Contains(ribbonOpActions, "add_button");
        CollectionAssert.Contains(ribbonOpActions, "add_flyout_dynamic");
        CollectionAssert.Contains(ribbonOpActions, "update_flyout_dynamic");
        CollectionAssert.Contains(ribbonOpActions, "show_flyout_item");
        var flyoutItemProps = cmdPayload["items"]!["items"]!["properties"]!.AsObject();
        Assert.IsTrue(flyoutItemProps.ContainsKey("sequence"), "manage_commanding.payload.items[] should declare 'sequence'.");

        var readInstrDesc = tools["read_instruction"].Description ?? "";
        StringAssert.Contains(readInstrDesc, "4 sections");
        StringAssert.Contains(readInstrDesc, "For multiple sections only");
        StringAssert.Contains(readInstrDesc, "16,384 UTF-8 bytes");

        var dataPayload = ParseSchema(tools["manage_data"])["properties"]!["payload"]!["properties"]!.AsObject();
        StringAssert.Contains(dataPayload["file_path"]!["description"]!.GetValue<string>(), "http(s)://");
        StringAssert.Contains(dataPayload["content_base64"]!["description"]!.GetValue<string>(), "< 1 MB");
        StringAssert.Contains(dataPayload["max_parallelism"]!["description"]!.GetValue<string>(), "1-4");

        var logicPayload = ParseSchema(tools["manage_logic"])["properties"]!["payload"]!["properties"]!.AsObject();
        StringAssert.Contains(logicPayload["include_microsoft"]!["description"]!.GetValue<string>(), "3rd-party");

        var webApiDesc = tools["execute_webapi"].Description ?? "";
        StringAssert.Contains(webApiDesc, "asyncoperations");
        StringAssert.Contains(webApiDesc, "workflows");
        var maxLinesDesc = ParseSchema(tools["execute_webapi"])["properties"]!["max_response_lines"]!["description"]!.GetValue<string>();
        StringAssert.Contains(maxLinesDesc, "20,000 chars");

        var logicTool = new ManageLogicTool(null!);
        var bpfUndo = await logicTool.InvokeAsync(resource: "bpf", action: "undo");
        Assert.IsTrue(bpfUndo.IsError == true);
        var bpfText = string.Join("\n", bpfUndo.Content.OfType<TextContentBlock>().Select(b => b.Text));
        StringAssert.Contains(bpfText, "BPF action must be");
    }

    [TestMethod]
    public void ClosedSetEnums_FinalFiveFields_HaveExpectedEnums()
    {
        var tools = BuildEnrichedTools();

        var metaOpts = ParseSchema(tools["inspect_metadata"])["properties"]!["options"]!["properties"]!.AsObject();
        CollectionAssert.AreEquivalent(
            new[] { "field", "dataset", "all", "custom_page", "generative_page", "canvas_app" },
            GetStringArray(metaOpts["kind"]!.AsObject(), "enum"));

        var schemaPayload = ParseSchema(tools["manage_schema"])["properties"]!["payload"]!["properties"]!.AsObject();
        var formatEnum = GetStringArray(schemaPayload["format"]!.AsObject(), "enum");
        Assert.AreEqual(17, formatEnum.Length);
        CollectionAssert.Contains(formatEnum, "Json");
        CollectionAssert.Contains(formatEnum, "PhoneticGuide");
        CollectionAssert.Contains(formatEnum, "VersionNumber");
        CollectionAssert.Contains(formatEnum, "TickerSymbol");
        CollectionAssert.Contains(formatEnum, "Duration");
        CollectionAssert.Contains(formatEnum, "DateOnly");

        var precEnum = schemaPayload["precision_source"]!["enum"]!.AsArray().Select(x => x!.GetValue<int>()).ToArray();
        CollectionAssert.AreEquivalent(new[] { 0, 1, 2 }, precEnum);

        var uiPayload = ParseSchema(tools["manage_ui"])["properties"]!["payload"]!["properties"]!.AsObject();
        var formTypeEnum = uiPayload["form_type"]!["enum"]!.AsArray().Select(x => x!.GetValue<int>()).ToArray();
        CollectionAssert.AreEquivalent(new[] { 2, 4, 5, 6, 7, 8, 11, 12 }, formTypeEnum);

        var ffEnum = uiPayload["form_factors"]!["items"]!["enum"]!.AsArray().Select(x => x!.GetValue<int>()).ToArray();
        CollectionAssert.AreEquivalent(new[] { 0, 1, 2 }, ffEnum);
    }

    [TestMethod]
    public void Step3A_ManageDataActionsAndPayloadProperties_AreAdvertised()
    {
        var tools = BuildEnrichedTools();
        var manageData = tools["manage_data"];
        var schema = ParseSchema(manageData);
        var props = schema["properties"]!.AsObject();
        var actions = GetStringArray(props["action"]!.AsObject(), "enum");

        foreach (var expectedAction in new[]
        {
            "read_by_key", "assign", "merge", "qualify_lead", "win_opportunity", "close_incident", "send_email",
            "update_only", "set_state", "associate", "disassociate",
            "count", "schedule_delete", "list_schedules", "cancel_schedule", "transaction"
        })
        {
            CollectionAssert.Contains(actions, expectedAction, $"manage_data.action must include '{expectedAction}'.");
        }

        var payload = props["payload"]!["properties"]!.AsObject();
        Assert.IsTrue(props["payload"]!["additionalProperties"]!.GetValue<bool>());
        foreach (var expectedProp in new[]
        {
            "keys", "owner_id", "owner_type", "records", "continue_on_error", "dry_run"
        })
        {
            Assert.IsTrue(payload.ContainsKey(expectedProp), $"manage_data.payload must declare core key '{expectedProp}'.");
        }

        Assert.IsFalse(payload.ContainsKey("entity_name"));
        Assert.IsFalse(payload.ContainsKey("job_id"));
        Assert.IsFalse(payload.ContainsKey("record_id"));
    }

    [TestMethod]
    public async Task Step4A_ManageSchemaTableOptionsFlagsAndRelations_AreAdvertised()
    {
        var tools = BuildEnrichedTools();
        var manageSchema = tools["manage_schema"];
        var schema = ParseSchema(manageSchema);
        var props = schema["properties"]!.AsObject();
        var actions = GetStringArray(props["action"]!.AsObject(), "enum");
        CollectionAssert.Contains(actions, "undo");

        Assert.IsTrue(props["payload"]!["additionalProperties"]!.GetValue<bool>());
        var payload = props["payload"]!["properties"]!.AsObject();
        var rollupEnum = GetStringArray(payload["cascade_rollup_view"]!.AsObject(), "enum");
        CollectionAssert.AreEquivalent(new[] { "NoCascade", "Cascade" }, rollupEnum);
        Assert.IsFalse(payload.ContainsKey("cascade_archive"), "Internal Archive must not be advertised as writable.");
        Assert.IsFalse(payload.ContainsKey("is_reading_pane_enabled"), "Internal IsReadingPaneEnabled must not be advertised as writable.");
        Assert.IsFalse(payload.ContainsKey("has_email_addresses"), "Read-only HasEmailAddresses must not be advertised as writable.");

        var guide = await new ReadInstructionTool().read_instruction("docs://schema_tools_guide", "table_options, relationship");
        Assert.IsFalse(guide.IsError == true);
        var guideText = guide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[]
        {
            "icon_small_name", "icon_medium_name", "icon_large_name",
            "is_archival_enabled", "auto_route_to_owner_queue",
            "is_ms_teams_integration_enabled", "is_enabled_for_external_channels",
            "managed_properties", "menu_label", "menu_label_lcid", "entity1_menu", "entity2_menu", "menu_side"
        })
        {
            StringAssert.Contains(guideText, documentedKey);
        }
    }

    [TestMethod]
    public void Step5B_ManageCommandingActionsAndPayloadProperties_AreAdvertised()
    {
        var tools = BuildEnrichedTools();
        var commanding = tools["manage_commanding"];
        var schema = ParseSchema(commanding);
        var props = schema["properties"]!.AsObject();
        var actions = GetStringArray(props["action"]!.AsObject(), "enum");

        foreach (var expectedAction in new[]
        {
            "set_visibility", "list_rules", "associate_rule", "create_rule", "update_rule", "delete_rule",
            "create_group", "update_group", "reorder_group", "delete_group"
        })
        {
            CollectionAssert.Contains(actions, expectedAction, $"manage_commanding.action must include '{expectedAction}'.");
        }

        var payload = props["payload"]!["properties"]!.AsObject();
        var opActions = GetStringArray(payload["operations"]!["items"]!["properties"]!["action"]!.AsObject(), "enum");
        foreach (var expectedOp in new[]
        {
            "add_tab", "update_tab", "remove_tab",
            "add_group", "update_group", "remove_group",
            "set_scaling", "set_tab_display_rule", "add_tab_display_rule", "remove_tab_display_rule"
        })
        {
            CollectionAssert.Contains(opActions, expectedOp, $"manage_commanding.payload.operations[].action must include '{expectedOp}'.");
        }

        foreach (var expectedProp in new[]
        {
            "formula_component_library_id", "formula_component_name", "formula_function_name",
            "visibility_type", "visibility_component_library_id", "visibility_component_name", "visibility_function_name",
            "rule_id", "rule_name", "rule_type", "rule_definition",
            "parent_appaction_id", "button_sequence_priority"
        })
        {
            Assert.IsTrue(payload.ContainsKey(expectedProp), $"manage_commanding.payload must declare '{expectedProp}'.");
        }
    }

    [TestMethod]
    public void Step5A_InspectMetadataAndManageAssets_AreAdvertised()
    {
        var tools = BuildEnrichedTools();

        var inspectMeta = ParseSchema(tools["inspect_metadata"])["properties"]!.AsObject();
        CollectionAssert.Contains(GetStringArray(inspectMeta["resource"]!.AsObject(), "enum"), "virtual_providers");
        var metaOpts = inspectMeta["options"]!["properties"]!.AsObject();
        foreach (var opt in new[] { "provider_id", "data_source_id", "include_sources", "include_virtual_tables", "include_changes", "include_component_json", "max_json_chars" })
            Assert.IsTrue(metaOpts.ContainsKey(opt), $"inspect_metadata.options must declare '{opt}'.");
        foreach (var act in new[] { "get_auto_number_seed", "list_providers", "list_sources", "detail" })
            CollectionAssert.Contains(GetStringArray(metaOpts["action"]!.AsObject(), "enum"), act);

        var manageAssets = ParseSchema(tools["manage_assets"])["properties"]!.AsObject();
        var assetActions = GetStringArray(manageAssets["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "activate", "deactivate", "share", "unshare" })
            CollectionAssert.Contains(assetActions, act, $"manage_assets.action must include '{act}'.");
        var assetPayload = manageAssets["payload"]!["properties"]!.AsObject();
        foreach (var prop in new[] { "categories", "category_codes", "user_id", "team_id", "access_rights", "replace" })
            Assert.IsTrue(assetPayload.ContainsKey(prop), $"manage_assets.payload must declare '{prop}'.");
    }

    [TestMethod]
    public async Task Step6B_ManageLogicAndDuplicates_AreAdvertised()
    {
        var tools = BuildEnrichedTools();

        var logic = ParseSchema(tools["manage_logic"])["properties"]!.AsObject();
        var logicResources = GetStringArray(logic["resource"]!.AsObject(), "enum");
        CollectionAssert.Contains(logicResources, "classic_action");
        CollectionAssert.Contains(logicResources, "duplicate_rule");

        var logicActions = GetStringArray(logic["action"]!.AsObject(), "enum");
        foreach (var expectedAction in new[] { "execute_workflow", "publish", "unpublish" })
            CollectionAssert.Contains(logicActions, expectedAction);

        Assert.IsTrue(logic["payload"]!["additionalProperties"]!.GetValue<bool>());
        var logicPayload = logic["payload"]!["properties"]!.AsObject();
        foreach (var expectedProp in new[] { "xaml", "conditions" })
            Assert.IsTrue(logicPayload.ContainsKey(expectedProp), $"manage_logic.payload must declare core key '{expectedProp}'.");

        var data = ParseSchema(tools["manage_data"])["properties"]!.AsObject();
        var dataResources = GetStringArray(data["resource"]!.AsObject(), "enum");
        CollectionAssert.Contains(dataResources, "duplicates");

        var dataActions = GetStringArray(data["action"]!.AsObject(), "enum");
        foreach (var expectedAction in new[] { "retrieve", "bulk_detect", "results" })
            CollectionAssert.Contains(dataActions, expectedAction);

        Assert.IsTrue(data["payload"]!["additionalProperties"]!.GetValue<bool>());
        var dataPayload = data["payload"]!["properties"]!.AsObject();
        Assert.IsFalse(dataPayload.ContainsKey("job_id"));

        var reader = new ReadInstructionTool();
        var logicGuide = await reader.read_instruction("docs://server_logic_guide", "workflow_authoring, duplicate_rule");
        Assert.IsFalse(logicGuide.IsError == true);
        var logicGuideText = logicGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[] { "template_id", "ondemand", "matching_entity_name", "wait_for_completion" })
            StringAssert.Contains(logicGuideText, documentedKey);

        var dupGuide = await reader.read_instruction("docs://data_operations_guide", "duplicates");
        Assert.IsFalse(dupGuide.IsError == true);
        var dupGuideText = dupGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[] { "page", "cursor" })
            StringAssert.Contains(dupGuideText, documentedKey);
    }

    [TestMethod]
    public async Task Step6A_ManageUiFormsDialogsViewsCharts_AreAdvertised()
    {
        var tools = BuildEnrichedTools();
        var manageUi = ParseSchema(tools["manage_ui"])["properties"]!.AsObject();
        var actions = GetStringArray(manageUi["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "copy", "delete", "list_shares", "share_batch" })
            CollectionAssert.Contains(actions, act, $"manage_ui.action must include '{act}'.");

        Assert.IsTrue(manageUi["payload"]!["additionalProperties"]!.GetValue<bool>());
        var payload = manageUi["payload"]!["properties"]!.AsObject();
        foreach (var prop in new[] { "query_type", "scope" })
            Assert.IsTrue(payload.ContainsKey(prop), $"manage_ui.payload must declare core key '{prop}'.");

        var reader = new ReadInstructionTool();
        var viewsGuide = await reader.read_instruction("docs://instructions_for_views", "structure");
        Assert.IsFalse(viewsGuide.IsError == true);
        var viewsText = viewsGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[] { "status_code", "recipients", "user_ids", "team_ids", "access_rights", "replace", "page" })
            StringAssert.Contains(viewsText, documentedKey);

        var chartGuide = await reader.read_instruction("docs://schema_tools_guide", "chart");
        Assert.IsFalse(chartGuide.IsError == true);
        var chartText = chartGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[] { "datadescription", "owner_id" })
            StringAssert.Contains(chartText, documentedKey);
    }

    [TestMethod]
    public async Task Step7B_ManageUiLogicAndInspectAutomation_AreAdvertised()
    {
        var tools = BuildEnrichedTools();

        var ui = ParseSchema(tools["manage_ui"])["properties"]!.AsObject();
        var uiActions = GetStringArray(ui["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "update_profile", "update_item_filter", "assign", "unassign", "add_association", "remove_association" })
            CollectionAssert.Contains(uiActions, act, $"manage_ui.action must include '{act}'.");
        Assert.IsTrue(ui["payload"]!["additionalProperties"]!.GetValue<bool>());

        var logic = ParseSchema(tools["manage_logic"])["properties"]!.AsObject();
        var logicActions = GetStringArray(logic["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "validate_definition", "create_definition", "update_definition", "run", "resubmit", "cancel" })
            CollectionAssert.Contains(logicActions, act, $"manage_logic.action must include '{act}'.");
        Assert.IsTrue(logic["payload"]!["additionalProperties"]!.GetValue<bool>());
        var logicPayload = logic["payload"]!["properties"]!.AsObject();
        Assert.IsTrue(logicPayload.ContainsKey("clientdata"), "manage_logic.payload must declare core key 'clientdata'.");

        var autoOpts = ParseSchema(tools["inspect_automation"])["properties"]!["options"]!["properties"]!.AsObject();
        CollectionAssert.Contains(GetStringArray(autoOpts["action"]!.AsObject(), "enum"), "action_io");
        foreach (var opt in new[] { "run_id", "action_name", "include_details" })
            Assert.IsTrue(autoOpts.ContainsKey(opt), $"inspect_automation.options must declare '{opt}'.");

        var reader = new ReadInstructionTool();
        var appGuide = await reader.read_instruction("docs://instructions_for_manage_app", "nav_examples, offline_profile");
        Assert.IsFalse(appGuide.IsError == true);
        var appText = appGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[] { "item_id", "allow_multiple", "relationship_name", "target_entity", "association_id", "is_app_aware", "include_xml", "sitemap_xml", "confirm_default_sitemap" })
            StringAssert.Contains(appText, documentedKey);

        var flowBpfGuide = await reader.read_instruction("docs://server_logic_guide", "flows, bpfs");
        Assert.IsFalse(flowBpfGuide.IsError == true);
        var flowBpfText = flowBpfGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[] { "check_connection_references", "run_id", "trigger_name", "inputs_json", "idempotency_key", "check_active_instances" })
            StringAssert.Contains(flowBpfText, documentedKey);
    }

    [TestMethod]
    public async Task Step7A_ManageSchemaResourcesActionsAndProperties_AreAdvertised()
    {
        var tools = BuildEnrichedTools();
        var schema = ParseSchema(tools["manage_schema"])["properties"]!.AsObject();

        var resources = GetStringArray(schema["resource"]!.AsObject(), "enum");
        CollectionAssert.Contains(resources, "attribute_map");

        var actions = GetStringArray(schema["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "reorder", "update_external_values", "update_state_labels", "update_option_descriptions" })
            CollectionAssert.Contains(actions, act, $"manage_schema.action must include '{act}'.");

        Assert.IsTrue(schema["payload"]!["additionalProperties"]!.GetValue<bool>());
        var guide = await new ReadInstructionTool().read_instruction("docs://schema_tools_guide", "table, key, choice, attribute_map");
        Assert.IsFalse(guide.IsError == true);
        var guideText = guide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[]
        {
            "activity_type_mask", "entity_color",
            "source_entity", "target_entity", "source_attribute", "target_attribute", "entity_map_id", "attribute_map_id",
            "option_order", "external_values", "state_labels", "option_descriptions",
            "lcid", "wait_for_index", "timeout_seconds", "poll_interval_ms"
        })
        {
            StringAssert.Contains(guideText, documentedKey);
        }
    }

    [TestMethod]
    public async Task Step8A_ManageSchemaColumnAndRollup_AreAdvertised()
    {
        var tools = BuildEnrichedTools();

        var schema = ParseSchema(tools["manage_schema"])["properties"]!.AsObject();
        var schemaActions = GetStringArray(schema["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "validate_formula", "check_rollup_limits", "inspect_prompt" })
            CollectionAssert.Contains(schemaActions, act, $"manage_schema.action must include '{act}'.");
        Assert.IsTrue(schema["payload"]!["additionalProperties"]!.GetValue<bool>());

        var data = ParseSchema(tools["manage_data"])["properties"]!.AsObject();
        var dataActions = GetStringArray(data["action"]!.AsObject(), "enum");
        CollectionAssert.Contains(dataActions, "calculate_rollup", "manage_data.action must include 'calculate_rollup'.");
        Assert.IsTrue(data["payload"]!["additionalProperties"]!.GetValue<bool>());

        var reader = new ReadInstructionTool();
        var formulaGuide = await reader.read_instruction("docs://schema_tools_guide", "column_formula");
        Assert.IsFalse(formulaGuide.IsError == true);
        var formulaText = formulaGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[] { "ime_mode", "true_color", "false_color", "true_description", "false_description" })
            StringAssert.Contains(formulaText, documentedKey);

        var dataGuide = await reader.read_instruction("docs://data_operations_guide", "record_extended");
        Assert.IsFalse(dataGuide.IsError == true);
        StringAssert.Contains(dataGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "", "field_name");
    }

    [TestMethod]
    public void Step10_P2FinalBatch_QueueConnectionsImportAndDiagnostics_AreAdvertised()
    {
        var tools = BuildEnrichedTools();

        var adminTool = tools["manage_admin"];
        Assert.IsTrue(adminTool.InputSchema.GetRawText().Length <= ToolSchemaBudgetTests.DefaultToolMaxBytes,
            $"manage_admin InputSchema length ({adminTool.InputSchema.GetRawText().Length}) must stay <= {ToolSchemaBudgetTests.DefaultToolMaxBytes} chars.");
        var admin = ParseSchema(adminTool)["properties"]!.AsObject();
        var adminResources = GetStringArray(admin["resource"]!.AsObject(), "enum");
        CollectionAssert.Contains(adminResources, "queue");
        CollectionAssert.Contains(adminResources, "connection_role");

        var schema = ParseSchema(tools["manage_schema"])["properties"]!.AsObject();
        CollectionAssert.Contains(GetStringArray(schema["resource"]!.AsObject(), "enum"), "team_template");

        var data = ParseSchema(tools["manage_data"])["properties"]!.AsObject();
        var dataResources = GetStringArray(data["resource"]!.AsObject(), "enum");
        CollectionAssert.Contains(dataResources, "connection");
        CollectionAssert.Contains(dataResources, "import");
        var dataActions = GetStringArray(data["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "add_to_queue", "pick_from_queue", "release_to_queue", "route_to_queue", "add_to_access_team", "list_maps", "replace_mappings", "validate", "submit", "list_dataflows" })
            CollectionAssert.Contains(dataActions, act, $"manage_data.action must include '{act}'.");

        var diag = ParseSchema(tools["inspect_diagnostics"])["properties"]!.AsObject();
        CollectionAssert.Contains(GetStringArray(diag["resource"]!.AsObject(), "enum"), "import_log");
    }

    [TestMethod]
    public async Task Step11_P3CoreBatch_PublisherThemeHierarchy_AreAdvertised()
    {
        var tools = BuildEnrichedTools();

        var adminTool = tools["manage_admin"];
        var adminLen = adminTool.InputSchema.GetRawText().Length;
        Assert.IsTrue(adminLen <= ToolSchemaBudgetTests.DefaultToolMaxBytes,
            $"manage_admin InputSchema length ({adminLen}) must stay <= {ToolSchemaBudgetTests.DefaultToolMaxBytes} chars.");
        var admin = ParseSchema(adminTool)["properties"]!.AsObject();
        CollectionAssert.Contains(GetStringArray(admin["resource"]!.AsObject(), "enum"), "hierarchy");
        var adminActions = GetStringArray(admin["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "list_positions", "assign_position", "inspect_model", "configure_model", "search_status", "reindex" })
            CollectionAssert.Contains(adminActions, act, $"manage_admin.action must include '{act}'.");
        Assert.IsTrue(admin["payload"]!["additionalProperties"]!.GetValue<bool>());

        var ui = ParseSchema(tools["manage_ui"])["properties"]!.AsObject();
        var uiActions = GetStringArray(ui["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "create_classic", "get_modern", "reset_modern" })
            CollectionAssert.Contains(uiActions, act, $"manage_ui.action must include '{act}'.");
        Assert.IsTrue(ui["payload"]!["additionalProperties"]!.GetValue<bool>());

        var logic = ParseSchema(tools["manage_logic"])["properties"]!.AsObject();
        var logicActions = GetStringArray(logic["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "list_automated", "capabilities" })
            CollectionAssert.Contains(logicActions, act, $"manage_logic.action must include '{act}'.");

        var reader = new ReadInstructionTool();
        var pubGuide = await reader.read_instruction("docs://instructions_for_manage_admin", "publisher");
        Assert.IsFalse(pubGuide.IsError == true);
        var pubText = pubGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[] { "phone", "address_line1", "city", "postal_code", "country", "position_id", "parent_position_id", "max_depth" })
            StringAssert.Contains(pubText, documentedKey);

        var themeGuide = await reader.read_instruction("docs://instructions_for_manage_app", "theme");
        Assert.IsFalse(themeGuide.IsError == true);
        StringAssert.Contains(themeGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "", "logo_id");
    }

    [TestMethod]
    public async Task Pr186_SolutionReaBpfAuthoringAndWorkflowTriggers_AreAdvertised()
    {
        var tools = BuildEnrichedTools();

        var metaOpts = ParseSchema(tools["inspect_metadata"])["properties"]!["options"]!["properties"]!.AsObject();
        Assert.IsTrue(metaOpts.ContainsKey("include_layer_delta"));
        CollectionAssert.Contains(GetStringArray(metaOpts["action"]!.AsObject(), "enum"), "bundle_info");

        var logic = ParseSchema(tools["manage_logic"])["properties"]!.AsObject();
        var logicActions = GetStringArray(logic["action"]!.AsObject(), "enum");
        foreach (var act in new[] { "assign_roles", "revoke_roles" })
            CollectionAssert.Contains(logicActions, act, $"manage_logic.action must include '{act}'.");
        Assert.IsTrue(logic["payload"]!["additionalProperties"]!.GetValue<bool>());
        var logicPayload = logic["payload"]!["properties"]!.AsObject();
        foreach (var prop in new[] { "uniquename", "role_ids" })
            Assert.IsTrue(logicPayload.ContainsKey(prop), $"manage_logic.payload must declare core key '{prop}'.");

        var adminTool = tools["manage_admin"];
        var adminLen = adminTool.InputSchema.GetRawText().Length;
        Assert.IsTrue(adminLen <= ToolSchemaBudgetTests.DefaultToolMaxBytes,
            $"manage_admin InputSchema length ({adminLen}) must stay <= {ToolSchemaBudgetTests.DefaultToolMaxBytes} chars.");
        var admin = ParseSchema(adminTool)["properties"]!.AsObject();
        var adminActions = GetStringArray(admin["action"]!.AsObject(), "enum");
        foreach (var act in new[]
        {
            "rea_preflight", "rea_layer_delta", "rea_canvas_app", "rea_pcf",
            "rea_plugin", "rea_scan_guids", "rea_connector", "rea_replay_config"
        })
            CollectionAssert.Contains(adminActions, act, $"manage_admin.action must include '{act}'.");
        Assert.IsTrue(admin["payload"]!["additionalProperties"]!.GetValue<bool>());

        var reader = new ReadInstructionTool();
        var logicGuide = await reader.read_instruction("docs://server_logic_guide", "bpfs, workflow_authoring");
        Assert.IsFalse(logicGuide.IsError == true);
        var logicGuideText = logicGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[]
        {
            "uniquename", "preserve_id", "backing_entity", "role_ids", "role_names", "depth",
            "triggeroncreate", "triggerondelete", "triggeronupdateattributelist", "subprocess", "runas", "asyncautodelete", "syncworkflowlogonfailure"
        })
            StringAssert.Contains(logicGuideText, documentedKey);

        var reaGuide = await reader.read_instruction("docs://solution_rea_guide", "token_budget_and_batching");
        Assert.IsFalse(reaGuide.IsError == true);
        var reaText = reaGuide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var documentedKey in new[]
        {
            "source_env", "target_env", "source_solution", "target_solution", "checkpoint_dir", "allow_reuse_unmanaged",
            "object_id", "include_changes", "include_component_json", "canvas_app", "output_dir", "id_map_path",
            "source_environment_id", "target_environment_id", "source_instance_url", "target_instance_url",
            "connection_reference_map", "publisher_unique_name", "publisher_display_name", "publisher_prefix",
            "control_name", "assembly_id", "solution_path", "include_unsecure_config", "directory", "rewrite",
            "extensions", "tables", "seed_tables", "record_ids", "activate_parents"
        })
            StringAssert.Contains(reaText, documentedKey);
    }
}
