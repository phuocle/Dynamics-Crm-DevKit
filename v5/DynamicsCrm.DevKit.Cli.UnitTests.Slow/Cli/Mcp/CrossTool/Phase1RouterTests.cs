#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using FakeXrmEasy.Middleware;
using FakeXrmEasy.Middleware.Crud;
using FakeXrmEasy.Middleware.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Phase1RouterTests
{
    private static readonly string[] Phase1ToolNames =
    [
        "get_context",
        "read_instruction",
        "query_data",
        "inspect_metadata",
        "inspect_automation",
        "inspect_diagnostics"
    ];

    private static readonly string[] RetiredPhase1ToolNames =
    [
        "whoami", "connection_list", "parse_record_url",
        "execute_fetchxml", "execute_sql", "search_records",
        "get_tables", "get_solution_components", "get_custom_controls",
        "get_plugins", "get_workflows", "get_flows", "get_business_process_flows", "get_business_rules", "get_messages",
        "get_audit_history", "get_plugin_trace_logs", "get_system_jobs"
    ];

    // ── McpPayload unit tests ────────────────────────────────────────────────

    [TestMethod]
    public void McpPayload_SupportsDualSnakeAndCamelCase_AndJsonCoercion()
    {
        var json = JsonNode.Parse("""
        {
          "maxLength": 250,
          "custom_only": true,
          "operations": [{"action": "add_button"}],
          "viewIds": ["v1", "v2"],
          "precision": "4",
          "ratio": 1.5
        }
        """)!.AsObject();

        var p = McpPayload.From(json);
        Assert.IsTrue(p.HasKey("max_length"));
        Assert.AreEqual(250, p.GetInt("max_length", 0));
        Assert.IsTrue(p.GetBool("custom_only", false));
        Assert.AreEqual("[{\"action\":\"add_button\"}]", p.GetJsonString("operations"));
        CollectionAssert.AreEqual(new[] { "v1", "v2" }, p.GetStringArray("view_ids"));
        Assert.AreEqual(4, p.GetInt("precision", -1));
        Assert.AreEqual(1.5, p.GetNullableDouble("ratio"));
    }

    [TestMethod]
    public void McpPayload_ValidateAllowedKeys_RejectsUnknownKeysWithHint()
    {
        var p = McpPayload.From(JsonNode.Parse("""{"custom_only": true, "bogusKey": 123}""")!.AsObject());
        var err = p.ValidateAllowedKeys(["custom_only", "include_intersect"], "inspect_metadata(tables)", "docs://schema_tools_guide");

        Assert.IsNotNull(err);
        Assert.IsTrue(err.IsError == true);
        var text = Text(err);
        StringAssert.Contains(text, "bogusKey");
        StringAssert.Contains(text, "custom_only, include_intersect");
        StringAssert.Contains(text, "docs://schema_tools_guide");
    }

    [TestMethod]
    public async Task ValidateAllowedKeys_HighlightsMisplacedTopLevelArgs_InPayloadAndRouterTools()
    {
        var p = McpPayload.From(JsonNode.Parse("""{"detailLevel": "full", "filter": "devkit_"}""")!.AsObject());
        var err = p.ValidateAllowedKeys(
            ["custom_only", "include_intersect"],
            "inspect_metadata(tables)",
            "docs://schema_tools_guide",
            ["resource", "name", "filter", "detail_level", "max_records", "env"]);

        Assert.IsNotNull(err);
        Assert.IsTrue(err.IsError == true);
        var text = Text(err);
        StringAssert.Contains(text, "Unknown option/payload key(s)");
        StringAssert.Contains(text, "Pass detail_level, filter as top-level argument(s), not inside options/payload.");

        // End-to-end on InspectMetadataTool
        var inspectTool = new InspectMetadataTool(new FakeResolver(NewFakeService()));
        var inspectErr = await inspectTool.InvokeAsync(
            resource: "tables",
            name: "account",
            options: JsonNode.Parse("""{"detail_level":"full","filter":"devkit_"}""")!.AsObject());
        Assert.IsTrue(inspectErr.IsError == true);
        StringAssert.Contains(Text(inspectErr), "Pass detail_level, filter as top-level argument(s), not inside options/payload.");

        // End-to-end on ManageSchemaTool
        var schemaTool = new ManageSchemaTool(new FakeResolver(NewFakeService()));
        var schemaErr = await schemaTool.InvokeAsync(
            resource: "column",
            action: "create",
            payload: JsonNode.Parse("""{"entity_name":"account","display_name":"Test"}""")!.AsObject());
        Assert.IsTrue(schemaErr.IsError == true);
        StringAssert.Contains(Text(schemaErr), "Pass entity_name as top-level argument(s), not inside options/payload.");
    }

    [TestMethod]
    public void McpPayload_InvalidTypes_ThrowArgumentException()
    {
        var p = McpPayload.From(JsonNode.Parse("""{"n": "not-an-int", "b": "maybe"}""")!.AsObject());
        Assert.ThrowsExactly<ArgumentException>(() => p.GetInt("n", 0));
        Assert.ThrowsExactly<ArgumentException>(() => p.GetBool("b", false));
    }

    // ── GetContextTool tests ─────────────────────────────────────────────────

    [TestMethod]
    public async Task GetContext_RoutesConnectionsParseUrlAndRejectsInvalidAction()
    {
        var resolver = new FakeResolver(NewFakeService());
        var tool = new GetContextTool(resolver);

        var conns = await tool.InvokeAsync(action: "connections");
        Assert.IsFalse(conns.IsError == true, Text(conns));
        StringAssert.Contains(Text(conns), "connection group");

        var connsWithEnv = await tool.InvokeAsync(action: "connections", env: "2");
        Assert.IsTrue(connsWithEnv.IsError == true);
        StringAssert.Contains(Text(connsWithEnv), "env is not used");

        var parsed = await tool.InvokeAsync(
            action: "parse_url",
            input: "https://org.crm.dynamics.com/main.aspx?etn=account&id=11111111-1111-1111-1111-111111111111");
        Assert.IsFalse(parsed.IsError == true, Text(parsed));
        StringAssert.Contains(Text(parsed), "account");
        StringAssert.Contains(Text(parsed), "11111111-1111-1111-1111-111111111111");

        var invalid = await tool.InvokeAsync(action: "unknown");
        Assert.IsTrue(invalid.IsError == true);
        StringAssert.Contains(Text(invalid), "Invalid action");
    }

    [TestMethod]
    public async Task GetContext_DefaultAction_RoutesWhoAmIWithEnvAttribution()
    {
        var resolver = new FakeResolver(NewFakeService());
        var tool = new GetContextTool(resolver);

        var result = await tool.InvokeAsync(env: "2");
        StringAssert.Contains(Text(result), "| env 2");
    }

    // ── QueryDataTool tests ──────────────────────────────────────────────────

    [TestMethod]
    public async Task QueryData_ValidatesMode_AndRoutesFetchXmlSqlAndSearch()
    {
        var resolver = new FakeResolver(NewFakeService());
        var tool = new QueryDataTool(resolver);

        var missing = await tool.InvokeAsync();
        Assert.IsTrue(missing.IsError == true);
        StringAssert.Contains(Text(missing), "mode is required");

        var invalid = await tool.InvokeAsync(mode: "graphql");
        Assert.IsTrue(invalid.IsError == true);
        StringAssert.Contains(Text(invalid), "Invalid mode");

        var badFetch = await tool.InvokeAsync(mode: "fetchxml", query: "");
        Assert.IsTrue(badFetch.IsError == true);
        StringAssert.Contains(Text(badFetch), "fetchxml is required");

        var badSql = await tool.InvokeAsync(mode: "sql", query: "DELETE FROM account");
        Assert.IsTrue(badSql.IsError == true);
        StringAssert.Contains(Text(badSql), "Only SELECT statements are supported");

        var badSearch = await tool.InvokeAsync(mode: "search", query: "");
        Assert.IsTrue(badSearch.IsError == true);
        StringAssert.Contains(Text(badSearch), "search_term is required");
    }

    // ── InspectMetadataTool tests ────────────────────────────────────────────

    [TestMethod]
    public async Task InspectMetadata_ValidatesResourceAndOptions_AndRoutesAllResources()
    {
        var resolver = new FakeResolver(NewFakeService());
        var tool = new InspectMetadataTool(resolver);

        var invalid = await tool.InvokeAsync(resource: "widgets");
        Assert.IsTrue(invalid.IsError == true);
        StringAssert.Contains(Text(invalid), "Invalid resource");

        var badOpt = await tool.InvokeAsync(resource: "tables", options: JsonNode.Parse("""{"bad_key":true}""")!.AsObject());
        Assert.IsTrue(badOpt.IsError == true);
        StringAssert.Contains(Text(badOpt), "Unknown option/payload key");

        var missingSol = await tool.InvokeAsync(resource: "solution_components", name: "");
        Assert.IsTrue(missingSol.IsError == true);
        StringAssert.Contains(Text(missingSol), "solution_name is required");

        var badPcf = await tool.InvokeAsync(resource: "custom_controls", options: JsonNode.Parse("""{"nameMatch":"regex"}""")!.AsObject());
        Assert.IsTrue(badPcf.IsError == true);
        StringAssert.Contains(Text(badPcf), "name_match must be contains, prefix, or exact");
    }

    [TestMethod]
    [DataRow("for_delete", "RetrieveDependenciesForDelete")]
    [DataRow(" DEPENDENT ", "RetrieveDependentComponents")]
    [DataRow("required", "RetrieveRequiredComponents")]
    public async Task InspectMetadata_Dependencies_ExecutesExpectedRequestAndReturnsBothEndpoints(string mode, string requestName)
    {
        var objectId = Guid.NewGuid();
        var dependentId = Guid.NewGuid();
        var dependencyId = Guid.NewGuid();
        var row = new Entity("dependency", dependencyId)
        {
            ["dependencytype"] = new OptionSetValue(2),
            ["dependentcomponentobjectid"] = dependentId,
            ["dependentcomponenttype"] = new OptionSetValue(60),
            ["requiredcomponentobjectid"] = objectId,
            ["requiredcomponenttype"] = new OptionSetValue(61)
        };
        row.FormattedValues["dependentcomponenttype"] = "System Form (localized)";
        var rows = new EntityCollection([row]);
        var requests = new List<OrganizationRequest>();
        using var fake = new FakeSdkClient();
        fake.OnExecute = request =>
        {
            requests.Add(request);
            return request switch
            {
                RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = rows } },
                RetrieveDependentComponentsRequest => new RetrieveDependentComponentsResponse { Results = { ["EntityCollection"] = rows } },
                RetrieveRequiredComponentsRequest => new RetrieveRequiredComponentsResponse { Results = { ["EntityCollection"] = rows } },
                _ => throw new InvalidOperationException($"Unexpected SDK request '{request.RequestName}'.")
            };
        };

        var result = await new InspectMetadataTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: "dependencies", options: new JsonObject
            {
                ["component_type"] = 61,
                ["object_id"] = objectId.ToString(),
                ["mode"] = mode
            });

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(1, requests.Count);
        Assert.AreEqual(requestName, requests[0].RequestName);
        Assert.AreEqual(61, requests[0]["ComponentType"]);
        Assert.AreEqual(objectId, requests[0]["ObjectId"]);
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(mode.Trim().ToLowerInvariant(), output.GetProperty("mode").GetString());
        Assert.AreEqual(1, output.GetProperty("count").GetInt32());
        var dependency = output.GetProperty("dependencies")[0];
        Assert.AreEqual(dependencyId, dependency.GetProperty("dependencyId").GetGuid());
        Assert.AreEqual(2, dependency.GetProperty("dependencyType").GetInt32());
        Assert.AreEqual(dependentId, dependency.GetProperty("dependent").GetProperty("objectId").GetGuid());
        Assert.AreEqual("System Form (localized)", dependency.GetProperty("dependent").GetProperty("componentTypeName").GetString());
        Assert.AreEqual(objectId, dependency.GetProperty("required").GetProperty("objectId").GetGuid());
        Assert.AreEqual("Web Resource", dependency.GetProperty("required").GetProperty("componentTypeName").GetString());
    }

    [TestMethod]
    public async Task InspectMetadata_Dependencies_DefaultsToForDeleteAndReturnsEmptyArray()
    {
        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request is RetrieveDependenciesForDeleteRequest
            ? new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } }
            : throw new InvalidOperationException($"Unexpected SDK request '{request.RequestName}'.");
        var result = await new InspectMetadataTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: "dependencies", options: JsonNode.Parse(
                """{"component_type":61,"object_id":"11111111-1111-1111-1111-111111111111"}""")!.AsObject());

        Assert.IsFalse(result.IsError == true, Text(result));
        var output = result.StructuredContent!.Value;
        Assert.AreEqual("for_delete", output.GetProperty("mode").GetString());
        Assert.AreEqual(0, output.GetProperty("count").GetInt32());
        Assert.AreEqual(0, output.GetProperty("dependencies").GetArrayLength());
    }

    [TestMethod]
    [DataRow("component_type", "null", "options.component_type")]
    [DataRow("component_type", "0", "options.component_type")]
    [DataRow("component_type", "4294967297", "options.component_type")]
    [DataRow("component_type", "61.5", "options.component_type")]
    [DataRow("object_id", "\"bad-guid\"", "options.object_id")]
    [DataRow("object_id", "\"00000000-0000-0000-0000-000000000000\"", "options.object_id")]
    [DataRow("mode", "\"all\"", "Invalid dependency mode")]
    [DataRow("unknown", "true", "Unknown option/payload key")]
    public async Task InspectMetadata_Dependencies_RejectsInvalidOptionsBeforeConnecting(string key, string value, string expected)
    {
        var options = JsonNode.Parse("""{"component_type":61,"object_id":"11111111-1111-1111-1111-111111111111"}""")!.AsObject();
        options[key] = JsonNode.Parse(value);

        var result = await new InspectMetadataTool(null!).InvokeAsync(resource: "dependencies", options: options);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), expected);
    }

    [TestMethod]
    public async Task InspectMetadata_ComponentLayers_UsesComponentScopeAndSortsTheEntireStack()
    {
        var objectId = Guid.NewGuid();
        using var fake = new FakeSdkClient();
        var queryCount = 0;
        fake.OnRetrieveMultiple = queryBase =>
        {
            var query = (QueryExpression)queryBase;
            Assert.AreEqual("msdyn_componentlayer", query.EntityName);
            CollectionAssert.AreEquivalent(new[] { "msdyn_order", "msdyn_solutionname" }, query.ColumnSet.Columns.ToArray());
            var conditions = query.Criteria.Conditions.ToDictionary(condition => condition.AttributeName);
            Assert.AreEqual(2, conditions.Count);
            Assert.IsTrue(conditions.Values.All(condition => condition.Operator == ConditionOperator.Equal));
            Assert.AreEqual("Entity", conditions["msdyn_solutioncomponentname"].Values.Single());
            Assert.AreEqual(objectId.ToString("D"), conditions["msdyn_componentid"].Values.Single());
            Assert.AreEqual(++queryCount, query.PageInfo.PageNumber);

            if (queryCount == 1)
            {
                return new EntityCollection([
                    new Entity("msdyn_componentlayer") { ["msdyn_order"] = 1, ["msdyn_solutionname"] = "System" },
                    new Entity("msdyn_componentlayer") { ["msdyn_solutionname"] = "OrderNotSupplied" }
                ]) { MoreRecords = true, PagingCookie = "layer-cursor" };
            }

            Assert.AreEqual("layer-cursor", query.PageInfo.PagingCookie);
            return new EntityCollection([
                new Entity("msdyn_componentlayer") { ["msdyn_order"] = 3, ["msdyn_solutionname"] = "active" },
                new Entity("msdyn_componentlayer") { ["msdyn_order"] = 2, ["msdyn_solutionname"] = "ManagedSolution" }
            ]);
        };

        var result = await new InspectMetadataTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: " COMPONENT_LAYERS ", options: new JsonObject { ["component_type"] = 1, ["object_id"] = objectId.ToString() });

        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(2, queryCount);
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(1, output.GetProperty("componentType").GetInt32());
        Assert.AreEqual(objectId, output.GetProperty("objectId").GetGuid());
        Assert.AreEqual(4, output.GetProperty("count").GetInt32());
        Assert.IsTrue(output.GetProperty("hasActiveLayer").GetBoolean());
        var layers = output.GetProperty("layers").EnumerateArray().ToArray();
        CollectionAssert.AreEqual(new[] { "active", "ManagedSolution", "System", "OrderNotSupplied" },
            layers.Select(layer => layer.GetProperty("solutionName").GetString()).ToArray());
        CollectionAssert.AreEqual(new int?[] { 3, 2, 1, null },
            layers.Select(layer => layer.GetProperty("order") is { ValueKind: JsonValueKind.Number } order ? (int?)order.GetInt32() : null).ToArray());
        CollectionAssert.AreEqual(new[] { true, false, false, false },
            layers.Select(layer => layer.GetProperty("isActiveLayer").GetBoolean()).ToArray());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InspectMetadata_ComponentLayers_UsesAppModuleAndDoesNotMarkManagedOrEmptyStackActive(bool empty)
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query =>
        {
            var type = ((QueryExpression)query).Criteria.Conditions.Single(condition => condition.AttributeName == "msdyn_solutioncomponentname");
            Assert.AreEqual("AppModule", type.Values.Single());
            return empty ? new EntityCollection() : new EntityCollection([
                new Entity("msdyn_componentlayer") { ["msdyn_order"] = 1, ["msdyn_solutionname"] = "ActiveAccounts" }
            ]);
        };
        var result = await new InspectMetadataTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: "component_layers", options: new JsonObject { ["componentType"] = 80, ["objectId"] = Guid.NewGuid().ToString() });

        Assert.IsFalse(result.IsError == true, Text(result));
        var output = result.StructuredContent!.Value;
        Assert.IsFalse(output.GetProperty("hasActiveLayer").GetBoolean());
        Assert.AreEqual(empty ? 0 : 1, output.GetProperty("count").GetInt32());
        var layers = output.GetProperty("layers");
        Assert.AreEqual(empty ? 0 : 1, layers.GetArrayLength());
        if (!empty)
            Assert.IsFalse(layers[0].GetProperty("isActiveLayer").GetBoolean());
    }

    [TestMethod]
    public async Task InspectMetadata_ComponentLayers_ResolvesDynamicComponentType()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = queryBase =>
        {
            var query = (QueryExpression)queryBase;
            if (query.EntityName == "solutioncomponentdefinition")
            {
                return new EntityCollection([
                    new Entity("solutioncomponentdefinition")
                    {
                        ["solutioncomponenttype"] = 10389, ["primaryentityname"] = "customapi", ["name"] = "Custom API"
                    }
                ]);
            }

            Assert.AreEqual("msdyn_componentlayer", query.EntityName);
            var type = query.Criteria.Conditions.Single(condition => condition.AttributeName == "msdyn_solutioncomponentname");
            Assert.AreEqual("CustomApi", type.Values.Single());
            return new EntityCollection();
        };
        var result = await new InspectMetadataTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: "component_layers", options: new JsonObject { ["component_type"] = 10389, ["object_id"] = Guid.NewGuid().ToString() });
        Assert.IsFalse(result.IsError == true, Text(result));
        Assert.AreEqual(0, result.StructuredContent!.Value.GetProperty("count").GetInt32());
    }

    [TestMethod]
    [DataRow("component_type", "null", "options.component_type")]
    [DataRow("component_type", "0", "options.component_type")]
    [DataRow("component_type", "2147483648", "options.component_type")]
    [DataRow("component_type", "1.5", "options.component_type")]
    [DataRow("object_id", "null", "options.object_id")]
    [DataRow("object_id", "\"invalid\"", "options.object_id")]
    [DataRow("object_id", "\"00000000-0000-0000-0000-000000000000\"", "options.object_id")]
    [DataRow("mode", "\"all\"", "docs://schema_tools_guide")]
    public async Task InspectMetadata_ComponentLayers_RejectsInvalidOptionsBeforeConnecting(string key, string value, string expected)
    {
        var options = new JsonObject { ["component_type"] = 1, ["object_id"] = Guid.NewGuid().ToString() };
        options[key] = JsonNode.Parse(value);
        var result = await new InspectMetadataTool(null!).InvokeAsync(resource: "component_layers", options: options);
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), expected);
    }

    // ── InspectAutomationTool tests ──────────────────────────────────────────

    [TestMethod]
    public async Task InspectAutomation_ValidatesResourceAndOptions_AndRoutesAllSixResources()
    {
        var resolver = new FakeResolver(NewFakeService());
        var tool = new InspectAutomationTool(resolver);

        var missing = await tool.InvokeAsync();
        Assert.IsTrue(missing.IsError == true);
        StringAssert.Contains(Text(missing), "resource is required");

        var invalid = await tool.InvokeAsync(resource: "triggers");
        Assert.IsTrue(invalid.IsError == true);
        StringAssert.Contains(Text(invalid), "Invalid resource");

        var badOpt = await tool.InvokeAsync(resource: "workflows", options: JsonNode.Parse("""{"wrong":1}""")!.AsObject());
        Assert.IsTrue(badOpt.IsError == true);
        StringAssert.Contains(Text(badOpt), "docs://server_logic_guide");

        var badFlow = await tool.InvokeAsync(resource: "flows", options: JsonNode.Parse("""{"action":"runs"}""")!.AsObject());
        Assert.IsTrue(badFlow.IsError == true);
        StringAssert.Contains(Text(badFlow), "requires flow_id");

        var badBpf = await tool.InvokeAsync(resource: "bpfs", status: "bogus");
        Assert.IsTrue(badBpf.IsError == true);
        StringAssert.Contains(Text(badBpf), "Invalid status");

        var badBr = await tool.InvokeAsync(resource: "business_rules", entity_name: "");
        Assert.IsTrue(badBr.IsError == true);
        StringAssert.Contains(Text(badBr), "entity_name is required");

        var badWf = await tool.InvokeAsync(resource: "workflows", options: JsonNode.Parse("""{"mode":"invalid"}""")!.AsObject());
        Assert.IsTrue(badWf.IsError == true);
        StringAssert.Contains(Text(badWf), "not a valid mode");
    }

    // ── InspectDiagnosticsTool tests ─────────────────────────────────────────

    [TestMethod]
    public async Task InspectDiagnostics_PoaReportRoutesReadOnlyAndRejectsUnknownOptions()
    {
        using var fake = new FakeSdkClient();
        var metadataCalls = 0;
        fake.OnExecute = request =>
        {
            Assert.IsInstanceOfType<RetrieveAllEntitiesRequest>(request);
            metadataCalls++;
            return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = Array.Empty<EntityMetadata>() } };
        };
        var tool = new InspectDiagnosticsTool(new FakeResolver(fake.Client));

        var badOption = await tool.InvokeAsync(resource: "poa_report", options: new JsonObject { ["sample_size"] = 1 });
        Assert.IsTrue(badOption.IsError == true);
        StringAssert.Contains(Text(badOption), "Unknown option/payload key");
        Assert.AreEqual(0, metadataCalls);

        var report = await tool.InvokeAsync(resource: " POA_REPORT ");
        Assert.IsFalse(report.IsError == true, Text(report));
        Assert.AreEqual(1, metadataCalls);
        Assert.AreEqual(0L, report.StructuredContent!.Value.GetProperty("totalPoaRows").GetInt64());
        Assert.AreEqual(0, report.StructuredContent!.Value.GetProperty("rows").GetArrayLength());
    }

    [TestMethod]
    [DataRow("user_id", "systemuser", true)]
    [DataRow("team_id", "team", true)]
    [DataRow("user_id", "systemuser", false)]
    public async Task InspectDiagnostics_RecordAccessSeparatesEffectiveAndDirectRights(string key, string principalType, bool hasEffectiveAccess)
    {
        var recordId = Guid.NewGuid();
        var principalId = Guid.NewGuid();
        var target = new EntityReference("account", recordId);
        var principal = new EntityReference(principalType, principalId);
        var effectiveRights = hasEffectiveAccess ? AccessRights.ReadAccess | AccessRights.WriteAccess : AccessRights.None;
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (logicalName, id, columns) =>
        {
            Assert.AreEqual(target.LogicalName, logicalName);
            Assert.AreEqual(target.Id, id);
            Assert.AreEqual(0, columns.Columns.Count);
            return new Entity(logicalName, id);
        };
        var requests = new List<OrganizationRequest>();
        fake.OnExecute = request =>
        {
            requests.Add(request);
            if (request is RetrieveAllEntitiesRequest)
                return RecordAccessTableCatalog();
            if (request is RetrievePrincipalAccessRequest effective)
            {
                Assert.AreEqual(target, effective.Target);
                Assert.AreEqual(principal, effective.Principal);
                return new RetrievePrincipalAccessResponse { Results = { ["AccessRights"] = effectiveRights } };
            }
            if (request is RetrieveSharedPrincipalsAndAccessRequest direct)
            {
                Assert.AreEqual(target, direct.Target);
                return DirectShareResponse(new PrincipalAccess { Principal = principal, AccessMask = AccessRights.ReadAccess });
            }
            throw new InvalidOperationException($"Unexpected SDK request '{request.RequestName}'.");
        };

        var result = await new InspectDiagnosticsTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: " RECORD_ACCESS ", entity_name: "Accounts", record_id: recordId.ToString(),
            options: new JsonObject { [key] = principalId.ToString() });

        Assert.IsFalse(result.IsError == true, Text(result));
        CollectionAssert.AreEqual(new[] { "RetrieveAllEntities", "RetrievePrincipalAccess", "RetrieveSharedPrincipalsAndAccess" },
            requests.Select(request => request.RequestName).ToArray());
        var output = result.StructuredContent!.Value;
        Assert.AreEqual("account", output.GetProperty("entity").GetString());
        Assert.AreEqual(recordId, output.GetProperty("recordId").GetGuid());
        var effectiveAccess = output.GetProperty("effectiveAccess");
        Assert.AreEqual(principalId, effectiveAccess.GetProperty("principalId").GetGuid());
        Assert.AreEqual(principalType, effectiveAccess.GetProperty("principalType").GetString());
        Assert.AreEqual((int)effectiveRights, effectiveAccess.GetProperty("accessMask").GetInt32());
        CollectionAssert.AreEqual(hasEffectiveAccess ? new[] { "ReadAccess", "WriteAccess" } : Array.Empty<string>(),
            effectiveAccess.GetProperty("rights")
            .EnumerateArray().Select(right => right.GetString()).ToArray());
        var directAccess = output.GetProperty("directShares")[0];
        Assert.AreEqual(principalId, directAccess.GetProperty("principalId").GetGuid());
        Assert.AreEqual((int)AccessRights.ReadAccess, directAccess.GetProperty("accessMask").GetInt32());
        Assert.AreEqual(1, output.GetProperty("directShareCount").GetInt32());
        Assert.IsFalse(output.GetProperty("sharesTruncated").GetBoolean());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task InspectDiagnostics_RecordAccessListsDirectSharesWithoutAnEffectivePrincipal(bool hasShares)
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (table, id, _) => new Entity(table, id);
        var user = new EntityReference("systemuser", Guid.NewGuid()) { Name = "Recipient" };
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => RecordAccessTableCatalog(),
            RetrieveSharedPrincipalsAndAccessRequest => hasShares
                ? DirectShareResponse(
                    new PrincipalAccess { Principal = new EntityReference("team", Guid.NewGuid()), AccessMask = AccessRights.ReadAccess },
                    new PrincipalAccess { Principal = user, AccessMask = AccessRights.ReadAccess })
                : DirectShareResponse(),
            _ => throw new InvalidOperationException($"Unexpected SDK request '{request.RequestName}'.")
        };

        var result = await new InspectDiagnosticsTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: "record_access", entity_name: "account", record_id: Guid.NewGuid().ToString(), max_records: 1);

        Assert.IsFalse(result.IsError == true, Text(result));
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(JsonValueKind.Null, output.GetProperty("effectiveAccess").ValueKind);
        Assert.AreEqual(hasShares ? 2 : 0, output.GetProperty("directShareCount").GetInt32());
        Assert.AreEqual(hasShares, output.GetProperty("sharesTruncated").GetBoolean());
        var shares = output.GetProperty("directShares");
        Assert.AreEqual(hasShares ? 1 : 0, shares.GetArrayLength());
        if (hasShares)
        {
            Assert.AreEqual(user.Id, shares[0].GetProperty("principalId").GetGuid());
            Assert.AreEqual("Recipient", shares[0].GetProperty("principalName").GetString());
        }
    }

    [TestMethod]
    [DataRow("", "11111111-1111-1111-1111-111111111111", "{}", 50, "entity_name is required")]
    [DataRow("account", "00000000-0000-0000-0000-000000000000", "{}", 50, "record_id must be a non-empty GUID")]
    [DataRow("account", "11111111-1111-1111-1111-111111111111", "{\"user_id\":123}", 50, "options.user_id must be a non-empty GUID")]
    [DataRow("account", "11111111-1111-1111-1111-111111111111", "{\"team_id\":\"\"}", 50, "options.team_id must be a non-empty GUID")]
    [DataRow("account", "11111111-1111-1111-1111-111111111111", "{\"user_id\":\"one\",\"team_id\":\"two\"}", 50, "Pass at most one")]
    [DataRow("account", "11111111-1111-1111-1111-111111111111", "{}", 501, "max_records must be between 1 and 500")]
    [DataRow("account", "11111111-1111-1111-1111-111111111111", "{\"action\":\"share\"}", 50, "Unknown option/payload key")]
    public async Task InspectDiagnostics_RecordAccessRejectsInvalidInputBeforeSdkCalls(string entityName, string recordId,
        string options, int maxRecords, string expected)
    {
        using var fake = new FakeSdkClient();
        var requests = 0;
        fake.OnExecute = _ => { requests++; return RecordAccessTableCatalog(); };
        var result = await new InspectDiagnosticsTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: "record_access", entity_name: entityName, record_id: recordId, max_records: maxRecords,
            options: JsonNode.Parse(options)!.AsObject());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), expected);
        Assert.AreEqual(0, requests);
    }

    [TestMethod]
    public async Task InspectDiagnostics_RecordAccessReportsReadFailureAsError()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (table, id, _) => new Entity(table, id);
        fake.OnExecute = request => request is RetrieveAllEntitiesRequest
            ? RecordAccessTableCatalog()
            : throw new InvalidOperationException("Sharing access is unavailable.");
        var result = await new InspectDiagnosticsTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: "record_access", entity_name: "account", record_id: Guid.NewGuid().ToString());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "Sharing access is unavailable");
        Assert.IsFalse(result.StructuredContent!.Value.TryGetProperty("directShareCount", out _));
    }

    [TestMethod]
    public async Task InspectDiagnostics_RecordAccessStopsWhenTargetCannotBeRead()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, _, _) => null!;
        var requests = new List<string>();
        fake.OnExecute = request =>
        {
            requests.Add(request.RequestName);
            return RecordAccessTableCatalog();
        };
        var result = await new InspectDiagnosticsTool(new FakeResolver(fake.Client)).InvokeAsync(
            resource: "record_access", entity_name: "account", record_id: Guid.NewGuid().ToString());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "was not found in 'account'");
        CollectionAssert.AreEqual(new[] { "RetrieveAllEntities" }, requests);
    }

    private static RetrieveAllEntitiesResponse RecordAccessTableCatalog() =>
        new()
        {
            Results =
            {
                ["EntityMetadata"] = new EntityMetadata[]
                {
                    new()
                    {
                        LogicalName = "account",
                        SchemaName = "Account",
                        DisplayName = new Label("Accounts", 1033) { UserLocalizedLabel = new LocalizedLabel("Accounts", 1033) }
                    }
                }
            }
        };

    private static RetrieveSharedPrincipalsAndAccessResponse DirectShareResponse(params PrincipalAccess[] shares) =>
        new() { Results = { ["PrincipalAccesses"] = shares } };

    [TestMethod]
    public async Task InspectDiagnostics_ValidatesResourceAndOptions_AndRoutesAllThreeResources()
    {
        var resolver = new FakeResolver(NewFakeService());
        var tool = new InspectDiagnosticsTool(resolver);

        var missing = await tool.InvokeAsync();
        Assert.IsTrue(missing.IsError == true);
        StringAssert.Contains(Text(missing), "resource is required");

        var invalid = await tool.InvokeAsync(resource: "metrics");
        Assert.IsTrue(invalid.IsError == true);
        StringAssert.Contains(Text(invalid), "Invalid resource");

        var badAudit = await tool.InvokeAsync(resource: "audit", record_id: Guid.NewGuid().ToString(), entity_name: "");
        Assert.IsTrue(badAudit.IsError == true);
        StringAssert.Contains(Text(badAudit), "entity_name is required");

        var badTrace = await tool.InvokeAsync(resource: "plugin_traces", options: JsonNode.Parse("""{"mode":"parallel"}""")!.AsObject());
        Assert.IsTrue(badTrace.IsError == true);
        StringAssert.Contains(Text(badTrace), "Invalid mode");

        var badJob = await tool.InvokeAsync(resource: "system_jobs", options: JsonNode.Parse("""{"status":"exploded"}""")!.AsObject());
        Assert.IsTrue(badJob.IsError == true);
        StringAssert.Contains(Text(badJob), "not a valid status");
    }

    // ── MCP SDK 2.x Schema & Token Budget Verification ───────────────────────

    [TestMethod]
    public void Phase1Schema_HasExpectedToolCount_Annotations_OutputSchema_AndReducedTokenFootprint()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMcpServer().WithToolsFromAssembly(typeof(McpServerHost).Assembly);

        using var sp = services.BuildServiceProvider();
        var protocolTools = sp.GetRequiredService<IOptions<McpServerOptions>>().Value
            .ToolCollection!.Select(t => t.ProtocolTool).ToList();

        Assert.AreEqual(14, protocolTools.Count, "Consolidated MCP server must expose exactly 14 tools (6 RO + 8 RW).");

        var names = protocolTools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in Phase1ToolNames)
            Assert.IsTrue(names.Contains(expected), $"Missing Phase 1 tool '{expected}'.");
        foreach (var retired in RetiredPhase1ToolNames)
            Assert.IsFalse(names.Contains(retired), $"Retired tool '{retired}' should not be registered.");

        var opts = new JsonSerializerOptions { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        var roTools = protocolTools.Where(t => Phase1ToolNames.Contains(t.Name)).ToList();
        Assert.AreEqual(6, roTools.Count);

        var roTotalChars = 0;
        foreach (var tool in roTools)
        {
            Assert.AreEqual(true, tool.Annotations?.ReadOnlyHint, $"{tool.Name} must be ReadOnly=true.");
            Assert.AreEqual(false, tool.Annotations?.DestructiveHint, $"{tool.Name} must be Destructive=false.");
            Assert.AreEqual(true, tool.Annotations?.IdempotentHint, $"{tool.Name} must be Idempotent=true.");

            // Verify MCP SDK 2.x rule: no optional params accidentally forced into required[]
            Assert.IsFalse(
                tool.InputSchema.TryGetProperty("required", out var req) && req.GetArrayLength() > 0,
                $"{tool.Name} has unexpected required[] entries in InputSchema (use nullable optional params).");

            if (tool.Name != "read_instruction")
            {
                Assert.IsTrue(tool.OutputSchema.HasValue, $"{tool.Name} must declare OutputSchemaType=typeof(JsonObject).");
                Assert.AreEqual("{\"type\":\"object\"}", JsonSerializer.Serialize(tool.OutputSchema.Value, opts),
                    $"{tool.Name} polymorphic router must emit compact {{\"type\":\"object\"}} outputSchema.");
            }

            roTotalChars += JsonSerializer.Serialize(tool, opts).Length;
        }

        // Baseline 19 RO tools = 80,571 chars; Phase 1 6 RO tools must be < 17,000 chars (>78% reduction)
        Assert.IsTrue(roTotalChars < 17_000,
            $"Phase 1 RO tools serialized to {roTotalChars} chars, exceeding 17,000-char budget (baseline was 80,571 chars).");
    }

    [TestMethod]
    public void Phase1Schema_NoRegisteredToolDescriptionMentionsRetiredToolNames()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMcpServer().WithToolsFromAssembly(typeof(McpServerHost).Assembly);

        using var sp = services.BuildServiceProvider();
        var protocolTools = sp.GetRequiredService<IOptions<McpServerOptions>>().Value
            .ToolCollection!.Select(t => t.ProtocolTool).ToList();

        var retiredPattern = new Regex(
            @"(?<!\.devkit/)\b(connection_list|parse_record_url|execute_fetchxml|execute_sql|search_records|get_tables|get_solution_components|get_custom_controls|get_plugins|get_workflows|get_flows|get_business_process_flows|get_business_rules|get_messages|get_audit_history|get_plugin_trace_logs|get_system_jobs)\b",
            RegexOptions.Compiled);
        var bareWhoamiPattern = new Regex(
            @"(?<!action=')(?<!['""])\bwhoami\b(?!['""])",
            RegexOptions.Compiled);

        var violations = new List<string>();
        foreach (var tool in protocolTools)
        {
            var blob = (tool.Description ?? string.Empty) + "\n" + tool.InputSchema.GetRawText();
            foreach (Match m in retiredPattern.Matches(blob))
                violations.Add($"{tool.Name}: mentions retired tool '{m.Value}'");
            foreach (Match m in bareWhoamiPattern.Matches(blob))
                violations.Add($"{tool.Name}: mentions bare retired tool '{m.Value}'");
        }

        Assert.AreEqual(0, violations.Count,
            "Stale retired Phase 1 tool names found in registered MCP tool schemas:\n" + string.Join("\n", violations));
    }

    // ── 1-to-1 Router vs Legacy Worker Parity Tests ──────────────────────────

    [TestMethod]
    public async Task GetContext_ParityWithLegacyWorkers_ConnectionsAndParseUrl()
    {
        var service = NewFakeService();
        var resolver = new FakeResolver(service);
        var router = new GetContextTool(resolver);
        var legacyConn = new ConnectionListTool(resolver);
        var legacyParse = new ParseRecordUrlTool(service);

        // 1. connections parity
        var rConn = await router.InvokeAsync(action: "connections");
        var lConn = legacyConn.connection_list();
        AssertResultParity("get_context(connections)", rConn, lConn);

        // 2. parse_url valid parity
        const string validUrl = "https://org.crm.dynamics.com/main.aspx?etn=account&id=11111111-1111-1111-1111-111111111111";
        var rValid = await router.InvokeAsync(action: "parse_url", input: validUrl);
        var lValid = legacyParse.parse_record_url(validUrl);
        AssertResultParity("get_context(parse_url valid)", rValid, lValid);

        // 3. parse_url invalid parity
        var rInvalid = await router.InvokeAsync(action: "parse_url", input: "not-a-url");
        var lInvalid = legacyParse.parse_record_url("not-a-url");
        AssertResultParity("get_context(parse_url invalid)", rInvalid, lInvalid);
    }

    [TestMethod]
    public async Task QueryData_ParityWithLegacyWorkers_FetchXmlSqlAndSearch()
    {
        var service = NewFakeService();
        var resolver = new FakeResolver(service);
        var router = new QueryDataTool(resolver);
        var webApi = new StubWebApiExecutor();
        var metadata = new MetadataService(null!);
        var legacyFetch = new ExecuteFetchXmlTool(service);
        var legacySql = new ExecuteSqlTool(webApi, metadata);
        var legacySearch = new SearchRecordsTool(service, new McpDryRunOptions(), webApi);

        // 1. FetchXML empty query parity
        AssertResultParity("query_data(fetchxml empty)",
            await router.InvokeAsync(mode: "fetchxml", query: ""),
            legacyFetch.execute_fetchxml(""));

        // 2. SQL policy errors parity (SELECT *, DELETE, multi-statement, TOP 0)
        foreach (var sql in new[] { "SELECT * FROM account", "DELETE FROM account", "SELECT name FROM account; SELECT name FROM contact", "SELECT TOP 0 name FROM account" })
        {
            AssertResultParity($"query_data(sql: {sql})",
                await router.InvokeAsync(mode: "sql", query: sql),
                await legacySql.execute_sql(sql));
        }

        // 3. Search empty query parity
        AssertResultParity("query_data(search empty)",
            await router.InvokeAsync(mode: "search", query: ""),
            await legacySearch.search_records(null!, "search", ""));

        // 4. Non-startup env forwarding parity
        var envResult = await router.InvokeAsync(mode: "sql", query: "SELECT * FROM account", env: "2");
        Assert.IsTrue(envResult.IsError == true);
        StringAssert.Contains(Text(envResult), "| env 2");
    }

    [TestMethod]
    public async Task InspectMetadata_ParityWithLegacyWorkers_SolutionComponentsAndCustomControls()
    {
        var service = NewFakeService();
        var resolver = new FakeResolver(service);
        var router = new InspectMetadataTool(resolver);
        var legacySol = new GetSolutionComponentsTool(service);
        var legacyPcf = new GetCustomControlsTool(service);

        // 1. solution_components missing name parity
        AssertResultParity("inspect_metadata(solution_components empty)",
            await router.InvokeAsync(resource: "solution_components", name: ""),
            legacySol.get_solution_components(""));

        // 2. custom_controls invalid name_match parity (camelCase option -> snake_case worker arg)
        AssertResultParity("inspect_metadata(custom_controls invalid name_match)",
            await router.InvokeAsync(resource: "custom_controls", options: JsonNode.Parse("""{"nameMatch":"regex"}""")!.AsObject()),
            legacyPcf.get_custom_controls(name_match: "regex"));

        // 3. env forwarding parity
        var envResult = await router.InvokeAsync(resource: "solution_components", name: "", env: "2");
        Assert.IsTrue(envResult.IsError == true);
        StringAssert.Contains(Text(envResult), "| env 2");
    }

    [TestMethod]
    public async Task InspectAutomation_ParityWithLegacyWorkers_AllSixResources()
    {
        var service = NewFakeService();
        var resolver = new FakeResolver(service);
        var router = new InspectAutomationTool(resolver);

        AssertResultParity("inspect_automation(flows runs without flow_id)",
            await router.InvokeAsync(resource: "flows", options: JsonNode.Parse("""{"action":"runs"}""")!.AsObject()),
            new GetFlowsTool(service).get_flows(action: "runs"));

        AssertResultParity("inspect_automation(bpfs invalid status)",
            await router.InvokeAsync(resource: "bpfs", status: "bogus"),
            new GetBusinessProcessFlowsTool(service).get_business_process_flows(status: "bogus"));

        AssertResultParity("inspect_automation(business_rules missing entity)",
            await router.InvokeAsync(resource: "business_rules", entity_name: ""),
            new GetBusinessRulesTool(service).get_business_rules(entity_name: ""));

        AssertResultParity("inspect_automation(workflows invalid mode)",
            await router.InvokeAsync(resource: "workflows", options: JsonNode.Parse("""{"mode":"invalid"}""")!.AsObject()),
            new GetWorkflowsTool(service).get_workflows(mode: "invalid"));

        AssertResultParity("inspect_automation(plugins invalid stage)",
            await router.InvokeAsync(resource: "plugins", options: JsonNode.Parse("""{"stage":"bogus"}""")!.AsObject()),
            await new GetPluginsTool(service).get_plugins(stage: "bogus"));

        var msgEnvResult = await router.InvokeAsync(resource: "messages", max_records: 0, env: "2");
        StringAssert.Contains(Text(msgEnvResult), "| env 2");
    }

    [TestMethod]
    public async Task InspectDiagnostics_ParityWithLegacyWorkers_AllThreeResources()
    {
        var service = NewFakeService();
        var resolver = new FakeResolver(service);
        var router = new InspectDiagnosticsTool(resolver);
        var id = Guid.NewGuid().ToString();

        AssertResultParity("inspect_diagnostics(audit missing entity)",
            await router.InvokeAsync(resource: "audit", record_id: id, entity_name: ""),
            new GetAuditHistoryTool(service).get_audit_history(entity_name: "", record_id: id));

        AssertResultParity("inspect_diagnostics(plugin_traces invalid mode)",
            await router.InvokeAsync(resource: "plugin_traces", options: JsonNode.Parse("""{"mode":"parallel"}""")!.AsObject()),
            new GetPluginTraceLogsTool(service).get_plugin_trace_logs(mode: "parallel"));

        AssertResultParity("inspect_diagnostics(system_jobs invalid status)",
            await router.InvokeAsync(resource: "system_jobs", options: JsonNode.Parse("""{"status":"exploded"}""")!.AsObject()),
            new GetSystemJobsTool(service).get_system_jobs(status: "exploded"));

        var envResult = await router.InvokeAsync(resource: "system_jobs", options: JsonNode.Parse("""{"status":"exploded"}""")!.AsObject(), env: "2");
        Assert.IsTrue(envResult.IsError == true);
        StringAssert.Contains(Text(envResult), "| env 2");
    }

    [TestMethod]
    public async Task ReadInstruction_RequiresNameAndSection_AndReadsExactSection()
    {
        var tool = new ReadInstructionTool();
        var missing = await tool.read_instruction(name: null, section: null);
        Assert.IsTrue(missing.IsError == true);
        StringAssert.Contains(Text(missing), "section_required");

        var unknown = await tool.read_instruction(name: "docs://does_not_exist", section: "bulk_upsert");
        Assert.IsTrue(unknown.IsError == true);
        StringAssert.Contains(Text(unknown), "guide_not_found");

        var guide = await tool.read_instruction(name: "docs://data_operations_guide", section: "bulk_upsert");
        Assert.IsFalse(guide.IsError == true, Text(guide));
        StringAssert.Contains(Text(guide), "bulk_upsert");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static void AssertResultParity(string label, CallToolResult routerResult, CallToolResult legacyResult)
    {
        Assert.AreEqual(legacyResult.IsError, routerResult.IsError, $"{label}: IsError mismatch.");
        Assert.AreEqual(Text(legacyResult), Text(routerResult), $"{label}: Text mismatch.");
        var legacyJson = legacyResult.StructuredContent?.GetRawText() ?? string.Empty;
        var routerJson = routerResult.StructuredContent?.GetRawText() ?? string.Empty;
        Assert.AreEqual(legacyJson, routerJson, $"{label}: StructuredContent JSON mismatch.");
    }

    private static string Text(CallToolResult r) =>
        r.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? string.Empty;

    private static IOrganizationService NewFakeService()
    {
        var ctx = MiddlewareBuilder.New()
            .AddCrud()
            .AddFakeMessageExecutors()
            .UseCrud()
            .UseMessages()
            .SetLicense(FakeXrmEasy.Abstractions.Enums.FakeXrmEasyLicense.RPL_1_5)
            .Build();
        ctx.GetOrganizationService().Create(new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 });
        return ctx.GetOrganizationService();
    }

    private sealed class StubWebApiExecutor : IWebApiExecutor
    {
        public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null,
            CancellationToken cancellationToken = default)
            => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { Content = new StringContent("{}") };

        public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));

        public string CurrentAccessToken => "phase1-router-stub-token";
    }

    private sealed class StubConnectionInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://phase1-router.example.invalid");
        public string ConnectedOrgFriendlyName => "Phase1Router";
        public string ConnectedOrgUniqueName => "phase1router";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "phase1-router-env";
    }

    private sealed class FakeResolver(IOrganizationService service) : IMcpConnectionResolver
    {
        private readonly ConnectionBundle _startup = new(
            "1", null!, false, null!, service, null!, new StubConnectionInfo(), new StubWebApiExecutor(), new MetadataService(null!), null);

        public string StartupEnvId => "1";

        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken)
            => Task.FromResult(string.IsNullOrWhiteSpace(env) || env == StartupEnvId
                ? _startup
                : new ConnectionBundle(env.Trim(), null!, false, null!, service, null!, new StubConnectionInfo(), new StubWebApiExecutor(), new MetadataService(null!), null));

        public IReadOnlyList<ConnectionGroupInfo> ListGroups() =>
        [
            new ConnectionGroupInfo
            {
                Env = "1",
                Alias = "dev",
                IsStartupDefault = true,
                DryRun = false
            }
        ];

        public IDisposable BeginInvocation() => new NoopLease();

        private sealed class NoopLease : IDisposable
        {
            public void Dispose() { }
        }
    }
}
