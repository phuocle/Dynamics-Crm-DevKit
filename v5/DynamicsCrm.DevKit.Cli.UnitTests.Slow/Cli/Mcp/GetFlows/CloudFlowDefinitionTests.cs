#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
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
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.GetFlows;

[TestClass]
public sealed class CloudFlowDefinitionTests
{
    private const string Sample = """
        {
          "properties": {
            "connectionReferences": {
              "dv": {
                "runtimeSource":"embedded",
                "connection":{"name":"private-instance","connectionReferenceLogicalName":"sample_dv"},
                "api":{"name":"shared_commondataserviceforapps"}
              }
            },
            "definition": {
              "parameters": {
                "$authentication":{"type":"SecureObject","defaultValue":"private-authentication"},
                "Queue (sample_queue)":{"type":"String","defaultValue":"private-default","metadata":{"schemaName":"sample_queue"}}
              },
              "triggers": {
                "manual":{"type":"Request","kind":"Button","inputs":{"headers":{"Authorization":"private-header"}}}
              },
              "actions": {
                "Load":{"type":"OpenApiConnection","inputs":{"host":{"apiId":"/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps","operationId":"ListRecords","connectionName":"dv"},"parameters":{"first":"private-input"}}},
                "Check": {
                  "type":"If","expression":{"equals":["private-operand",true]},"runAfter":{"Load":["Succeeded"]},
                  "actions":{"Apply":{"type":"Foreach","actions":{"Work":{"type":"Compose"}}}},
                  "else":{"actions":{"Stop":{"type":"Terminate"}}}
                },
                "Choose": {
                  "type":"Switch","cases":{"A":{"case":"private-case","actions":{"CaseAction":{"type":"Compose"}}}},
                  "default":{"actions":{}}
                }
              }
            }
          }
        }
        """;

    [TestMethod]
    public async Task DefinitionDetailProjectsStructureWithoutChangingRecentRuns()
    {
        using var probe = new Probe(Sample);
        var response = await probe.Inspect(probe.Id, new JsonObject { ["include_definition"] = true });
        var result = Result(response);
        Assert.AreEqual("detail", result.GetProperty("action").GetString());
        Assert.AreEqual(probe.Id, result.GetProperty("flows")[0].GetProperty("workflowId").GetGuid());
        Assert.AreEqual("Succeeded", result.GetProperty("runs")[0].GetProperty("status").GetString());
        var flow = result.GetProperty("flows")[0];
        Assert.AreEqual("available", flow.GetProperty("definitionStatus").GetString());
        var definition = flow.GetProperty("definition");
        var trigger = definition.GetProperty("triggers")[0];
        Assert.AreEqual("manual", trigger.GetProperty("name").GetString());
        Assert.AreEqual("Button", trigger.GetProperty("kind").GetString());
        var actions = definition.GetProperty("actions");
        Assert.AreEqual("ListRecords", actions[0].GetProperty("operationId").GetString());
        Assert.AreEqual("dv", actions[0].GetProperty("connectionReference").GetString());
        Assert.AreEqual("Succeeded", actions[1].GetProperty("runAfter").GetProperty("Load")[0].GetString());
        var conditional = actions[1].GetProperty("branches");
        Assert.AreEqual("actions", conditional[0].GetProperty("kind").GetString());
        Assert.AreEqual("Work", conditional[0].GetProperty("actions")[0].GetProperty("branches")[0]
            .GetProperty("actions")[0].GetProperty("name").GetString());
        Assert.AreEqual("else", conditional[1].GetProperty("kind").GetString());
        var cases = actions[2].GetProperty("branches");
        Assert.AreEqual("case", cases[0].GetProperty("kind").GetString());
        Assert.AreEqual("A", cases[0].GetProperty("name").GetString());
        Assert.AreEqual("default", cases[1].GetProperty("kind").GetString());
        Assert.AreEqual(0, cases[1].GetProperty("actions").GetArrayLength());

        var connection = definition.GetProperty("connectionReferences")[0];
        Assert.AreEqual("sample_dv", connection.GetProperty("logicalName").GetString());
        Assert.AreEqual("shared_commondataserviceforapps", connection.GetProperty("connector").GetString());
        Assert.AreEqual(2, definition.GetProperty("parameters").GetArrayLength());
        var variables = definition.GetProperty("environmentVariables");
        Assert.AreEqual(1, variables.GetArrayLength());
        Assert.AreEqual("sample_queue", variables[0].GetProperty("schemaName").GetString());
        Assert.AreEqual("String", variables[0].GetProperty("type").GetString());
        Assert.DoesNotContain("private-", result.GetRawText());

        Assert.HasCount(2, probe.Queries);
        var query = probe.Queries[0];
        Assert.IsTrue(HasColumn(query, "clientdata") && HasColumn(query, "clientdataiscompressed"));
        var conditions = query.Descendants("condition").ToDictionary(condition => (string)condition.Attribute("attribute")!);
        Assert.AreEqual(probe.Id, (Guid)conditions["workflowid"].Attribute("value")!);
        Assert.AreEqual("5", (string?)conditions["category"].Attribute("value"));
        Assert.AreEqual("1", (string?)conditions["type"].Attribute("value"));
    }

    [TestMethod]
    [DataRow(null, false, "missing_clientdata")]
    [DataRow("", false, "missing_clientdata")]
    [DataRow("not-json-private-input", false, "invalid_json")]
    [DataRow("opaque-private-input", true, "unsupported_compression")]
    [DataRow("[]", false, "missing_definition")]
    [DataRow("{\"properties\":{\"definition\":[]}}", false, "missing_definition")]
    public async Task UnavailableDefinitionKeepsDetailAndRuns(string? data, bool compressed, string status)
    {
        using var probe = new Probe(data, compressed);
        var result = Result(await probe.Inspect(probe.Id, new JsonObject { ["include_definition"] = true }));
        var flow = result.GetProperty("flows")[0];
        Assert.AreEqual(status, flow.GetProperty("definitionStatus").GetString());
        Assert.IsFalse(flow.TryGetProperty("definition", out _));
        Assert.AreEqual(1, result.GetProperty("runs").GetArrayLength());
        Assert.DoesNotContain("private-input", result.GetRawText());
    }

    [TestMethod]
    public async Task AbsentOptionalSectionsReturnEmptyArrays()
    {
        using var probe = new Probe("""{"properties":{"definition":{"triggers":null,"actions":{}}}}""");
        var result = Result(await probe.Inspect(probe.Id, new JsonObject { ["include_definition"] = true }));
        var flow = result.GetProperty("flows")[0];
        Assert.AreEqual("available", flow.GetProperty("definitionStatus").GetString());
        foreach (var section in flow.GetProperty("definition").EnumerateObject())
            Assert.AreEqual(0, section.Value.GetArrayLength(), section.Name);
    }

    [TestMethod]
    public async Task ListDefaultDetailAndExtendedRunsDoNotFetchClientdata()
    {
        using var probe = new Probe(Sample);
        var list = Result(await probe.Inspect(null, null));
        var detail = Result(await probe.Inspect(probe.Id, new JsonObject { ["include_definition"] = false }));
        var runs = Result(await probe.Inspect(probe.Id, new JsonObject { ["action"] = "runs" }));
        Assert.AreEqual("list", list.GetProperty("action").GetString());
        Assert.AreEqual("detail", detail.GetProperty("action").GetString());
        Assert.AreEqual("runs", runs.GetProperty("action").GetString());
        Assert.IsFalse(list.GetProperty("flows")[0].TryGetProperty("definitionStatus", out _));
        Assert.IsFalse(detail.GetProperty("flows")[0].TryGetProperty("definition", out _));
        Assert.IsFalse(detail.GetProperty("flows")[0].TryGetProperty("definitionStatus", out _));
        Assert.HasCount(5, probe.Queries);
        Assert.IsTrue(probe.Queries.All(query => !HasColumn(query, "clientdata") &&
            !HasColumn(query, "clientdataiscompressed") && !query.Descendants("all-attributes").Any()));
    }

    [TestMethod]
    public async Task InvalidOptionOrModeFailsBeforeAnyDataverseQuery()
    {
        using var probe = new Probe(Sample);
        var missingId = await probe.Inspect(null, new JsonObject { ["include_definition"] = true });
        var emptyId = await probe.Inspect(Guid.Empty, new JsonObject { ["include_definition"] = true });
        var runs = await probe.Inspect(probe.Id, new JsonObject { ["include_definition"] = true, ["action"] = "runs" });
        var stringFlag = await probe.Inspect(probe.Id, new JsonObject { ["include_definition"] = "true" });
        var nullFlag = await probe.Inspect(probe.Id, new JsonObject { ["include_definition"] = null });
        foreach (var result in new[] { missingId, emptyId, runs, stringFlag, nullFlag })
        {
            Assert.IsTrue(result.IsError);
            StringAssert.Contains(result.StructuredContent!.Value.GetProperty("error").GetString(), "include_definition");
        }
        Assert.HasCount(0, probe.Queries);
    }

    private static JsonElement Result(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        return result.StructuredContent!.Value;
    }

    private static bool HasColumn(XDocument query, string name) =>
        query.Descendants("attribute").Any(attribute => (string?)attribute.Attribute("name") == name);

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        private readonly InspectAutomationTool _tool;
        internal Guid Id { get; } = Guid.NewGuid();
        internal List<XDocument> Queries { get; } = [];

        internal Probe(string? clientData, bool compressed = false)
        {
            var connection = new ConnectionBundle("sandbox", _fake.Client, true, null, _fake.Client, _fake.Client,
                null!, null!, null!);
            _tool = new InspectAutomationTool(new Resolver(connection));
            _fake.OnRetrieveMultiple = query =>
            {
                Assert.IsInstanceOfType<FetchExpression>(query);
                var fetch = XDocument.Parse(((FetchExpression)query).Query);
                Queries.Add(fetch);
                var table = (string?)fetch.Root?.Element("entity")?.Attribute("name");
                if (table == "flowsession")
                    return new EntityCollection([new Entity("flowsession", Guid.NewGuid()) { ["statuscode"] = new OptionSetValue(4) }]);
                if (table == "flowrun")
                    return new EntityCollection([new Entity("flowrun", Guid.NewGuid()) { ["status"] = "Succeeded" }]);

                Assert.AreEqual("workflow", table);
                var row = new Entity("workflow", Id) { ["name"] = "Sample flow", ["statecode"] = new OptionSetValue(0) };
                if (HasColumn(fetch, "clientdata") && clientData != null)
                    row["clientdata"] = clientData;
                if (HasColumn(fetch, "clientdataiscompressed"))
                    row["clientdataiscompressed"] = compressed;
                return new EntityCollection([row]);
            };
        }

        internal Task<CallToolResult> Inspect(Guid? id, JsonObject? options) =>
            _tool.InvokeAsync(resource: "flows", id: id?.ToString("D"), options: options);

        public void Dispose() => _fake.Dispose();
    }

    private sealed class Resolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
