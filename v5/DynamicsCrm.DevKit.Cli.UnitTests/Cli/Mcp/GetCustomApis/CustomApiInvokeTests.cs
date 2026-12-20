#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.CustomApi;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetCustomApis;

[TestClass]
public sealed class CustomApiInvokeTests
{
    [TestMethod]
    public async Task Invoke_UnboundAction_ExecutesAndReturnsDeclaredOutputs()
    {
        using var env = new TestEnv();
        var apiId = env.AddApi("abiz_custom_api", isFunction: false, bindingType: 0);
        env.AddRequestParam(apiId, "f", type: 10, isOptional: false);
        env.AddRequestParam(apiId, "input", type: 10, isOptional: true);
        env.AddResponseProp(apiId, "output", type: 10);
        env.AddResponseProp(apiId, "optionalEmpty", type: 10);

        env.OnCustomApiExecute = req =>
        {
            Assert.AreEqual("abiz_custom_api", req.RequestName);
            Assert.AreEqual("NumberToVietnameseWords", req["f"]);
            Assert.AreEqual("{\"number\":1000000}", req["input"]);
            return new OrganizationResponse
            {
                Results = { ["output"] = "một triệu" }
            };
        };

        var result = await env.Tool.InvokeAsync(
            resource: "custom_api",
            action: "invoke",
            name: "abiz_custom_api",
            payload: new JsonObject
            {
                ["arguments_json"] = new JsonObject
                {
                    ["f"] = "NumberToVietnameseWords",
                    ["input"] = "{\"number\":1000000}"
                }
            });

        Assert.IsFalse(result.IsError == true, Raw(result));
        var data = result.StructuredContent!.Value;
        Assert.AreEqual("executed", data.GetProperty("status").GetString());
        Assert.AreEqual("abiz_custom_api", data.GetProperty("uniqueName").GetString());
        Assert.AreEqual("Global", data.GetProperty("bindingType").GetString());
        Assert.IsFalse(data.GetProperty("isFunction").GetBoolean());
        Assert.IsTrue(data.GetProperty("elapsedMs").GetInt64() >= 0);

        var outputs = data.GetProperty("outputs");
        Assert.AreEqual("một triệu", outputs.GetProperty("output").GetString());
        Assert.AreEqual(JsonValueKind.Null, outputs.GetProperty("optionalEmpty").ValueKind);

        // Summary must never echo raw input/output values
        var summary = data.GetProperty("summary").GetString() ?? "";
        Assert.IsFalse(summary.Contains("NumberToVietnameseWords", StringComparison.Ordinal));
        Assert.IsFalse(summary.Contains("một triệu", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Invoke_UnboundFunction_AllowedOnDryRunConnection()
    {
        using var env = new TestEnv(serverDryRun: true);
        var apiId = env.AddApi("abiz_calc", isFunction: true, bindingType: 0);
        env.AddRequestParam(apiId, "x", type: 7, isOptional: false);
        env.AddResponseProp(apiId, "doubled", type: 7);

        env.OnCustomApiExecute = req =>
        {
            Assert.AreEqual(21, req["x"]);
            return new OrganizationResponse { Results = { ["doubled"] = 42 } };
        };

        var result = await env.Tool.InvokeAsync(
            resource: "custom_api",
            action: "invoke",
            name: "abiz_calc",
            payload: new JsonObject { ["arguments_json"] = new JsonObject { ["x"] = 21 } });

        Assert.IsFalse(result.IsError == true, Raw(result));
        var data = result.StructuredContent!.Value;
        Assert.AreEqual("executed", data.GetProperty("status").GetString());
        Assert.IsTrue(data.GetProperty("isFunction").GetBoolean());
        Assert.AreEqual(42, data.GetProperty("outputs").GetProperty("doubled").GetInt32());
        Assert.AreEqual(1, env.ExecutedCustomApis.Count);
    }

    [TestMethod]
    public async Task Invoke_Action_BlockedOnDryRunConnection()
    {
        using var env = new TestEnv(serverDryRun: true);
        var apiId = env.AddApi("abiz_mutate", isFunction: false, bindingType: 0);
        env.AddRequestParam(apiId, "secretToken", type: 10, isOptional: false);

        var result = await env.Tool.InvokeAsync(
            resource: "custom_api",
            action: "invoke",
            name: "abiz_mutate",
            payload: new JsonObject { ["arguments_json"] = new JsonObject { ["secretToken"] = "super-secret-value" } });

        Assert.IsFalse(result.IsError == true, Raw(result));
        var data = result.StructuredContent!.Value;
        Assert.AreEqual("not_executed", data.GetProperty("status").GetString());
        Assert.IsFalse(data.GetProperty("invoked").GetBoolean());
        Assert.AreEqual(0, env.ExecutedCustomApis.Count);
        Assert.IsFalse(Raw(result).Contains("super-secret-value", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Invoke_EntityBound_AttachesTargetAndRequiresRecordId()
    {
        using var env = new TestEnv();
        var apiId = env.AddApi("abiz_approve", isFunction: false, bindingType: 1, boundEntity: "account");
        env.AddResponseProp(apiId, "ok", type: 0);

        var missingId = await env.Tool.InvokeAsync(
            resource: "custom_api",
            action: "invoke",
            name: "abiz_approve");
        Assert.IsTrue(missingId.IsError == true, Raw(missingId));
        StringAssert.Contains(Raw(missingId), "record_id");

        var recordId = Guid.NewGuid();
        env.OnCustomApiExecute = req =>
        {
            var target = (EntityReference)req["Target"];
            Assert.AreEqual("account", target.LogicalName);
            Assert.AreEqual(recordId, target.Id);
            return new OrganizationResponse { Results = { ["ok"] = true } };
        };

        var result = await env.Tool.InvokeAsync(
            resource: "custom_api",
            action: "invoke",
            name: "abiz_approve",
            payload: new JsonObject { ["record_id"] = recordId.ToString("D") });

        Assert.IsFalse(result.IsError == true, Raw(result));
        Assert.IsTrue(result.StructuredContent!.Value.GetProperty("outputs").GetProperty("ok").GetBoolean());
    }

    [TestMethod]
    public async Task Invoke_MissingRequiredAndUnknownParams_RejectedWithHint()
    {
        using var env = new TestEnv();
        var apiId = env.AddApi("abiz_check", isFunction: false, bindingType: 0);
        env.AddRequestParam(apiId, "reqA", type: 10, isOptional: false);
        env.AddRequestParam(apiId, "optB", type: 7, isOptional: true);

        var missing = await env.Tool.InvokeAsync(
            resource: "custom_api",
            action: "invoke",
            name: "abiz_check",
            payload: new JsonObject { ["arguments_json"] = new JsonObject { ["optB"] = 5 } });
        Assert.IsTrue(missing.IsError == true, Raw(missing));
        StringAssert.Contains(Raw(missing), "reqA");

        var unknown = await env.Tool.InvokeAsync(
            resource: "custom_api",
            action: "invoke",
            name: "abiz_check",
            payload: new JsonObject { ["arguments_json"] = new JsonObject { ["reqA"] = "hi", ["bogus"] = 1 } });
        Assert.IsTrue(unknown.IsError == true, Raw(unknown));
        StringAssert.Contains(Raw(unknown), "bogus");
        StringAssert.Contains(Raw(unknown), "reqA");
        StringAssert.Contains(Raw(unknown), "optB");
    }

    [TestMethod]
    public async Task Invoke_RedactFields_BoolAndExplicitArray()
    {
        using var env = new TestEnv();
        var apiId = env.AddApi("abiz_auth", isFunction: true, bindingType: 0);
        env.AddResponseProp(apiId, "accessToken", type: 10);
        env.AddResponseProp(apiId, "clientSecret", type: 10);
        env.AddResponseProp(apiId, "expiresIn", type: 7);

        env.OnCustomApiExecute = _ => new OrganizationResponse
        {
            Results =
            {
                ["accessToken"] = "tok-123",
                ["clientSecret"] = "sec-456",
                ["expiresIn"] = 3600
            }
        };

        var boolRes = await env.Tool.InvokeAsync(
            resource: "custom_api",
            action: "invoke",
            name: "abiz_auth",
            payload: new JsonObject { ["redact_fields"] = true });
        Assert.IsFalse(boolRes.IsError == true, Raw(boolRes));
        var boolOut = boolRes.StructuredContent!.Value.GetProperty("outputs");
        Assert.AreEqual(CustomApiInvoker.RedactedMarker, boolOut.GetProperty("accessToken").GetString());
        Assert.AreEqual(CustomApiInvoker.RedactedMarker, boolOut.GetProperty("clientSecret").GetString());
        Assert.AreEqual(3600, boolOut.GetProperty("expiresIn").GetInt32());

        var listRes = await env.Tool.InvokeAsync(
            resource: "custom_api",
            action: "invoke",
            name: "abiz_auth",
            payload: new JsonObject { ["redact_fields"] = new JsonArray("clientSecret") });
        Assert.IsFalse(listRes.IsError == true, Raw(listRes));
        var listOut = listRes.StructuredContent!.Value.GetProperty("outputs");
        Assert.AreEqual("tok-123", listOut.GetProperty("accessToken").GetString());
        Assert.AreEqual(CustomApiInvoker.RedactedMarker, listOut.GetProperty("clientSecret").GetString());
    }

    [TestMethod]
    public void CustomApiInvoker_ConvertsAll13ParameterTypes()
    {
        var guid = Guid.NewGuid();
        var refId = Guid.NewGuid();
        var entId = Guid.NewGuid();

        static JsonElement El(string json) => JsonDocument.Parse(json).RootElement.Clone();

        Assert.AreEqual(true, CustomApiInvoker.ConvertValue("p", "Boolean", El("true")));
        Assert.AreEqual(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), CustomApiInvoker.ConvertValue("p", "DateTime", El("\"2026-01-02T03:04:05Z\"")));
        Assert.AreEqual(12.34m, CustomApiInvoker.ConvertValue("p", "Decimal", El("12.34")));
        Assert.AreEqual(1.5d, CustomApiInvoker.ConvertValue("p", "Float", El("1.5")));
        Assert.AreEqual(42, CustomApiInvoker.ConvertValue("p", "Integer", El("42")));
        Assert.AreEqual("abc", CustomApiInvoker.ConvertValue("p", "String", El("\"abc\"")));
        CollectionAssert.AreEqual(new[] { "a", "b" }, (string[])CustomApiInvoker.ConvertValue("p", "StringArray", El("[\"a\",\"b\"]"))!);
        Assert.AreEqual(guid, CustomApiInvoker.ConvertValue("p", "Guid", El($"\"{guid:D}\"")));
        Assert.AreEqual(100, ((OptionSetValue)CustomApiInvoker.ConvertValue("p", "Picklist", El("100"))!).Value);
        Assert.AreEqual(200, ((OptionSetValue)CustomApiInvoker.ConvertValue("p", "Picklist", El("{\"value\":200}"))!).Value);
        Assert.AreEqual(99.5m, ((Money)CustomApiInvoker.ConvertValue("p", "Money", El("99.5"))!).Value);
        Assert.AreEqual(50m, ((Money)CustomApiInvoker.ConvertValue("p", "Money", El("{\"value\":50}"))!).Value);

        var er = (EntityReference)CustomApiInvoker.ConvertValue("p", "EntityReference", El($"{{\"id\":\"{refId:D}\",\"logicalName\":\"contact\",\"name\":\"Ada\"}}"))!;
        Assert.AreEqual("contact", er.LogicalName);
        Assert.AreEqual(refId, er.Id);
        Assert.AreEqual("Ada", er.Name);

        var erBare = (EntityReference)CustomApiInvoker.ConvertValue("p", "EntityReference", El($"\"{refId:D}\""), "account")!;
        Assert.AreEqual("account", erBare.LogicalName);
        Assert.AreEqual(refId, erBare.Id);

        var entity = (Entity)CustomApiInvoker.ConvertValue("p", "Entity", El($"{{\"logicalName\":\"account\",\"id\":\"{entId:D}\",\"name\":\"Contoso\"}}"))!;
        Assert.AreEqual("account", entity.LogicalName);
        Assert.AreEqual(entId, entity.Id);
        Assert.AreEqual("Contoso", entity["name"]);

        var ec = (EntityCollection)CustomApiInvoker.ConvertValue("p", "EntityCollection", El("[{\"logicalName\":\"account\",\"name\":\"A\"}]"))!;
        Assert.AreEqual(1, ec.Entities.Count);
        Assert.AreEqual("A", ec.Entities[0]["name"]);
    }

    [TestMethod]
    public void CustomApiInvoker_RejectsMalformedPoliciesPlansAndArgumentValues()
    {
        AssertArgument(() => CustomApiInvoker.ParseRedactionPolicy("{"), "not valid JSON");
        AssertArgument(() => CustomApiInvoker.ParseRedactionPolicy("{}"), "boolean or an array");
        AssertArgument(() => CustomApiInvoker.ParseRedactionPolicy("[\"token\", 1]"), "non-empty string");

        AssertArgument(() => CustomApiInvoker.BuildPlan("api", "Entity", "account", [], null, null), "record_id is required");
        AssertArgument(() => CustomApiInvoker.BuildPlan("api", "Entity", "account", [], null, "bad-guid"), "valid GUID");
        AssertArgument(() => CustomApiInvoker.BuildPlan("api", "Entity", null, [], null, Guid.NewGuid().ToString("D")), "without a bound entity");
        AssertArgument(() => CustomApiInvoker.BuildPlan("api", "Global", null, [], "[]", null), "must be a JSON object");
        AssertArgument(() => CustomApiInvoker.BuildPlan("api", "Global", null, [], "{", null), "not valid JSON");
        AssertArgument(() => CustomApiInvoker.BuildPlan("api", "Global", null,
            [new Entity("customapirequestparameter") { ["uniquename"] = "required", ["type"] = new OptionSetValue(10) }],
            "{}", null), "Missing required argument 'required'");
        AssertArgument(() => CustomApiInvoker.BuildPlan("api", "Global", null, [], "{\"extra\":1}", null), "Unknown argument(s)");

        var ignoredRecordId = CustomApiInvoker.BuildPlan("api", "Global", null, [], null, Guid.NewGuid().ToString("D"));
        Assert.AreEqual(1, ignoredRecordId.Warnings.Count);

        var invalidValues = new (string Type, string Json, string? LogicalName, string Expected)[]
        {
            ("Boolean", "1", null, "JSON boolean"),
            ("Integer", "1.5", null, "whole number"),
            ("Integer", "2147483648", null, "Int32 range"),
            ("Decimal", "\"1.5\"", null, "JSON number"),
            ("Float", "\"1.5\"", null, "JSON number"),
            ("String", "{}", null, "JSON string"),
            ("StringArray", "[\"ok\",1]", null, "array of strings"),
            ("DateTime", "\"yesterday\"", null, "ISO 8601"),
            ("Guid", "\"bad\"", null, "valid GUID"),
            ("Picklist", "{}", null, "option set value"),
            ("Money", "true", null, "JSON number"),
            ("EntityReference", "1", null, "EntityReference object"),
            ("EntityReference", "\"bad\"", "account", "valid GUID string"),
            ("EntityReference", "\"00000000-0000-0000-0000-000000000001\"", null, "no bound table"),
            ("EntityReference", "{\"logicalName\":\"account\"}", null, "valid 'id' GUID"),
            ("EntityReference", "{\"id\":\"00000000-0000-0000-0000-000000000001\"}", null, "logicalName"),
            ("Entity", "[]", null, "JSON object"),
            ("EntityCollection", "{}", null, "JSON array of Entity objects"),
            ("Unknown", "null", null, "unsupported parameter type")
        };

        foreach (var (type, json, logicalName, expected) in invalidValues)
            AssertArgument(() => CustomApiInvoker.ConvertValue("value", type, ParseJson(json), logicalName), expected);
    }

    [TestMethod]
    public void CustomApiInvoker_MapsDynamicEntityShapesAndSdkResponseValues()
    {
        var entity = (Entity)CustomApiInvoker.ConvertValue("entity", "Entity", ParseJson(
            "{\"logical_name\":\"contact\",\"id\":\"00000000-0000-0000-0000-000000000001\",\"attributes\":{" +
            "\"integer\":7,\"long\":2147483648,\"decimal\":1.25,\"boolean\":true,\"nil\":null,\"nested\":{\"x\":1}}}"))!;
        Assert.AreEqual("contact", entity.LogicalName);
        Assert.AreEqual(7, entity["integer"]);
        Assert.AreEqual(2147483648L, entity["long"]);
        Assert.AreEqual(1.25m, entity["decimal"]);
        Assert.AreEqual(true, entity["boolean"]);
        Assert.IsNull(entity["nil"]);
        Assert.AreEqual("{\"x\":1}", entity["nested"]);

        var collection = (EntityCollection)CustomApiInvoker.ConvertValue("items", "EntityCollection", ParseJson(
            "{\"entity_name\":\"account\",\"entities\":[{\"name\":\"Contoso\"}]}"))!;
        Assert.AreEqual("account", collection.EntityName);
        Assert.AreEqual("Contoso", collection.Entities.Single()["name"]);

        var id = Guid.NewGuid();
        var response = new OrganizationResponse
        {
            Results =
            {
                ["reference"] = new EntityReference("account", id) { Name = "Contoso" },
                ["option"] = new OptionSetValue(3),
                ["money"] = new Money(12.5m),
                ["date"] = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                ["guid"] = id,
                ["array"] = new[] { "a", "b" },
                ["entity"] = new Entity("account", id) { ["name"] = "Contoso" },
                ["entities"] = new EntityCollection(new[] { new Entity("account", id) { ["name"] = "Contoso" } })
            }
        };
        var properties = new[]
        {
            "reference", "option", "money", "date", "guid", "array", "entity", "entities", "missing", "secret"
        }.Select(name => new Entity("customapiresponseproperty") { ["uniquename"] = name }).ToArray();
        var redaction = new CustomApiInvoker.RedactionPolicy { ExplicitFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "secret" } };
        var mapped = CustomApiInvoker.MapResponse(response, properties, redaction);

        Assert.AreEqual(id.ToString("D"), ((Dictionary<string, object?>)mapped["reference"]!)["id"]);
        Assert.AreEqual(3, mapped["option"]);
        Assert.AreEqual(12.5m, mapped["money"]);
        Assert.AreEqual(id.ToString("D"), mapped["guid"]);
        Assert.AreEqual(JsonValueKind.Null, JsonDocument.Parse(JsonSerializer.Serialize(mapped["missing"])).RootElement.ValueKind);
        Assert.AreEqual(CustomApiInvoker.RedactedMarker, mapped["secret"]);
        Assert.AreEqual(1, ((List<object?>)mapped["entities"]!).Count);
        Assert.AreEqual("account", ((Dictionary<string, object?>)((List<object?>)mapped["entities"]!)[0]!)["logicalName"]);

        var omitted = CustomApiInvoker.MapResponse(null, properties);
        Assert.IsNull(omitted["reference"]);
        Assert.IsNull(omitted["missing"]);
    }

    private static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void AssertArgument(Action action, string expectedMessage)
    {
        var exception = Assert.ThrowsExactly<ArgumentException>(action);
        StringAssert.Contains(exception.Message, expectedMessage);
    }

    private static string Raw(CallToolResult r) => r.StructuredContent?.GetRawText() ?? "";

    private sealed class TestEnv : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly Dictionary<Guid, Entity> _apis = new();
        private readonly List<Entity> _requestParams = [];
        private readonly List<Entity> _responseProps = [];
        internal ManageLogicTool Tool { get; }
        internal List<OrganizationRequest> ExecutedCustomApis { get; } = [];
        internal Func<OrganizationRequest, OrganizationResponse>? OnCustomApiExecute { get; set; }

        internal TestEnv(bool serverDryRun = false)
        {
            var conn = new ConnectionBundle("dev", _fake.Client, serverDryRun, null, _fake.Client, _fake.Client, null!, null!, null!);
            Tool = new ManageLogicTool(new SingleResolver(conn));

            _fake.OnRetrieve = (table, id, cols) =>
            {
                if (table == "customapi" && _apis.TryGetValue(id, out var api))
                    return api;
                throw new InvalidOperationException($"Unexpected Retrieve({table}, {id})");
            };

            _fake.OnRetrieveMultiple = query =>
            {
                var qe = (QueryExpression)query;
                if (qe.EntityName == "customapi")
                {
                    var conditions = qe.Criteria.Conditions.Concat(qe.Criteria.Filters.SelectMany(f => f.Conditions));
                    var nameCond = conditions.FirstOrDefault(c => c.AttributeName is "uniquename" or "displayname" or "name");
                    if (nameCond != null && nameCond.Values.Count > 0)
                    {
                        var val = (nameCond.Values[0]?.ToString() ?? "").Trim('%');
                        var matched = _apis.Values.Where(a =>
                            (a.GetAttributeValue<string>(nameCond.AttributeName) ?? "")
                                .Contains(val, StringComparison.OrdinalIgnoreCase)).ToList();
                        return new EntityCollection(matched);
                    }
                    return new EntityCollection(_apis.Values.ToList());
                }

                if (qe.EntityName == "customapirequestparameter")
                {
                    var apiId = (Guid)qe.Criteria.Conditions.Single(c => c.AttributeName == "customapiid").Values[0];
                    return new EntityCollection(_requestParams.Where(p => p.GetAttributeValue<EntityReference>("customapiid").Id == apiId).ToList());
                }

                if (qe.EntityName == "customapiresponseproperty")
                {
                    var apiId = (Guid)qe.Criteria.Conditions.Single(c => c.AttributeName == "customapiid").Values[0];
                    return new EntityCollection(_responseProps.Where(p => p.GetAttributeValue<EntityReference>("customapiid").Id == apiId).ToList());
                }

                return new EntityCollection();
            };

            _fake.OnExecute = req =>
            {
                if (_apis.Values.Any(a => string.Equals(a.GetAttributeValue<string>("uniquename"), req.RequestName, StringComparison.Ordinal)))
                {
                    ExecutedCustomApis.Add(req);
                    return OnCustomApiExecute?.Invoke(req) ?? new OrganizationResponse();
                }
                throw new InvalidOperationException($"Unexpected Execute({req.RequestName})");
            };
        }

        internal Guid AddApi(string uniqueName, bool isFunction, int bindingType, string? boundEntity = null, int stateCode = 0)
        {
            var id = Guid.NewGuid();
            var e = new Entity("customapi", id)
            {
                ["customapiid"] = id,
                ["uniquename"] = uniqueName,
                ["displayname"] = uniqueName,
                ["name"] = uniqueName,
                ["isfunction"] = isFunction,
                ["bindingtype"] = new OptionSetValue(bindingType),
                ["statecode"] = new OptionSetValue(stateCode),
                ["statuscode"] = new OptionSetValue(stateCode == 0 ? 1 : 2)
            };
            if (!string.IsNullOrWhiteSpace(boundEntity))
                e["boundentitylogicalname"] = boundEntity;
            _apis[id] = e;
            return id;
        }

        internal void AddRequestParam(Guid apiId, string uniqueName, int type, bool isOptional, string? logicalEntityName = null)
        {
            var e = new Entity("customapirequestparameter", Guid.NewGuid())
            {
                ["customapiid"] = new EntityReference("customapi", apiId),
                ["uniquename"] = uniqueName,
                ["name"] = uniqueName,
                ["type"] = new OptionSetValue(type),
                ["isoptional"] = isOptional,
                ["statecode"] = new OptionSetValue(0)
            };
            if (!string.IsNullOrWhiteSpace(logicalEntityName))
                e["logicalentityname"] = logicalEntityName;
            _requestParams.Add(e);
        }

        internal void AddResponseProp(Guid apiId, string uniqueName, int type)
        {
            _responseProps.Add(new Entity("customapiresponseproperty", Guid.NewGuid())
            {
                ["customapiid"] = new EntityReference("customapi", apiId),
                ["uniquename"] = uniqueName,
                ["name"] = uniqueName,
                ["type"] = new OptionSetValue(type),
                ["statecode"] = new OptionSetValue(0)
            });
        }

        public void Dispose() => _fake.Dispose();
    }

    private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
