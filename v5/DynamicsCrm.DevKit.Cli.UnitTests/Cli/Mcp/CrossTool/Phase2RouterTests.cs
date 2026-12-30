#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn;
using DynamicsCrm.DevKit.Shared.Services;
using FakeXrmEasy.Middleware;
using FakeXrmEasy.Middleware.Crud;
using FakeXrmEasy.Middleware.Messages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Phase2RouterTests
{
    private static readonly string[] All14ToolNames =
    [
        "get_context", "read_instruction", "query_data",
        "inspect_metadata", "inspect_automation", "inspect_diagnostics",
        "manage_data", "manage_schema", "manage_ui",
        "manage_commanding", "manage_logic", "manage_assets",
        "manage_admin", "execute_webapi"
    ];

    [TestMethod]
    public async Task ManageData_BulkDeleteRoutesWithoutAcceptingAClientSuppliedConfirmation()
    {
        var tool = new ManageDataTool(new FakeResolver(NewFakeService(), false, new StubWebApiExecutor()));
        var missing = await tool.InvokeAsync(resource: "bulk", action: " DELETE ", entity_name: "account");
        Assert.IsTrue(missing.IsError == true);
        StringAssert.Contains(Text(missing), "unfiltered bulk delete is blocked");
        var invalid = await tool.InvokeAsync(resource: "bulk", action: "delete", entity_name: "account",
            payload: new JsonObject { ["importsequencenumber"] = 999990, ["record_ids"] = null });
        Assert.IsTrue(invalid.IsError == true);
        StringAssert.Contains(Text(invalid), "cannot be null");
        var bypass = await tool.InvokeAsync(resource: "bulk", action: "delete", entity_name: "account",
            payload: new JsonObject { ["importsequencenumber"] = 999990, ["confirmed"] = true });
        Assert.IsTrue(bypass.IsError == true);
        StringAssert.Contains(Text(bypass), "docs://data_operations_guide");

        var wrongBypassType = await tool.InvokeAsync(resource: "bulk", action: "delete", entity_name: "account",
            payload: new JsonObject { ["importsequencenumber"] = 999990, ["bypass_custom_logic"] = "true" });
        Assert.IsTrue(wrongBypassType.IsError == true);
        StringAssert.Contains(Text(wrongBypassType), "payload.bypass_custom_logic must be a JSON Boolean");

        var readBypass = await tool.InvokeAsync(resource: "record", action: "read", entity_name: "account",
            record_id: Guid.NewGuid().ToString(), payload: new JsonObject { ["bypass_custom_logic"] = true });
        Assert.IsTrue(readBypass.IsError == true);
        StringAssert.Contains(Text(readBypass), "supported only for record mutations");
    }

    [TestMethod]
    public async Task ManageData_BulkDeleteJobRoutesAndValidatesPayload()
    {
        var tool = new ManageDataTool(new FakeResolver(NewFakeService(), false, new StubWebApiExecutor()));

        var wrongPreviewType = await tool.InvokeAsync(resource: "bulk", action: "delete_job", entity_name: "account",
            payload: new JsonObject { ["preview"] = "false" });
        Assert.IsTrue(wrongPreviewType.IsError == true);
        StringAssert.Contains(Text(wrongPreviewType), "payload.preview must be a JSON Boolean");

        var wrongPayloadKeys = await tool.InvokeAsync(resource: "bulk", action: "async_delete", entity_name: "account",
            payload: new JsonObject { ["record_ids"] = new JsonArray() });
        Assert.IsTrue(wrongPayloadKeys.IsError == true);
        StringAssert.Contains(Text(wrongPayloadKeys), "Unknown option/payload key(s)");

        var invalidStatusId = await tool.InvokeAsync(resource: "bulk", action: "delete_job_status",
            payload: new JsonObject { ["job_id"] = "not-a-guid" });
        Assert.IsTrue(invalidStatusId.IsError == true);
        StringAssert.Contains(Text(invalidStatusId), "non-empty asyncoperation GUID");
    }

    [TestMethod]
    public async Task ManageUi_AppRolesRoutesPayloadAndDryRunAndRejectsWrongTypes()
    {
        using var fake = new Infrastructure.FakeSdkClient();
        var appId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        fake.OnRetrieveMultiple = query =>
        {
            var request = (Microsoft.Xrm.Sdk.Query.QueryExpression)query;
            if (request.EntityName == "appmodule")
                return new EntityCollection([new Entity("appmodule", appId) { ["name"] = "Test App" }]);
            Assert.AreEqual("role", request.EntityName);
            return new EntityCollection(request.LinkEntities.Count == 0
                ? [new Entity("role", roleId) { ["name"] = "App Role" }]
                : []);
        };
        fake.OnExecute = request =>
        {
            Assert.IsInstanceOfType<Microsoft.Crm.Sdk.Messages.RetrieveUnpublishedMultipleRequest>(request);
            return new Microsoft.Crm.Sdk.Messages.RetrieveUnpublishedMultipleResponse
            {
                Results = { ["EntityCollection"] = new EntityCollection() }
            };
        };
        var resolver = new FakeResolver(fake.Client, true, new StubWebApiExecutor());
        var tool = new ManageUiTool(resolver);
        var read = await tool.InvokeAsync(resource: "app", action: "get_roles", id: appId.ToString());
        Assert.IsFalse(read.IsError == true, Text(read));
        Assert.AreEqual(0, read.StructuredContent!.Value.GetProperty("roles").GetArrayLength());
        var preview = await tool.InvokeAsync(resource: "app", action: " SET_ROLES ", id: appId.ToString(),
            payload: new JsonObject { ["role_ids"] = new JsonArray(roleId.ToString()) });
        Assert.IsFalse(preview.IsError == true, Text(preview));
        Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(roleId, preview.StructuredContent.Value.GetProperty("rolesAdded")[0].GetProperty("roleId").GetGuid());
        var invalid = await tool.InvokeAsync(resource: "app", action: "set_roles", id: appId.ToString(),
            payload: new JsonObject { ["role_ids"] = roleId.ToString() });
        Assert.IsTrue(invalid.IsError == true);
        StringAssert.Contains(Text(invalid), "must be an array");
        var wrongAction = await tool.InvokeAsync(resource: "app", action: "get_roles", id: appId.ToString(),
            payload: new JsonObject { ["role_ids"] = new JsonArray() });
        Assert.IsTrue(wrongAction.IsError == true);
        StringAssert.Contains(Text(wrongAction), "docs://instructions_for_manage_app");
    }

    [TestMethod]
    public async Task ManageUi_FormGetRolesReadsPublishedMainFormAndPreservesUnresolvedRoleIds()
    {
        using var fake = new Infrastructure.FakeSdkClient();
        var formId = Guid.NewGuid();
        var assignedRole = Guid.NewGuid();
        var unresolvedRole = Guid.NewGuid();
        var queries = new List<string>();
        fake.OnExecute = _ => throw new AssertFailedException("Form get_roles should only query systemform and role.");
        fake.OnRetrieveMultiple = query =>
        {
            var request = (QueryExpression)query;
            queries.Add(request.EntityName);
            var condition = request.Criteria.Conditions.Single();
            if (request.EntityName == "systemform")
            {
                Assert.AreEqual("formid", condition.AttributeName);
                Assert.AreEqual(ConditionOperator.Equal, condition.Operator);
                Assert.AreEqual(formId, condition.Values.Single());
                var form = new Entity("systemform", formId)
                {
                    ["type"] = new OptionSetValue(2),
                    ["name"] = "Test Main Form",
                    ["objecttypecode"] = "account",
                    ["formxml"] = $"""
                    <form xmlns="urn:devkit:form">
                      <DisplayConditions FallbackForm="1">
                        <Role Id="{assignedRole:B}" /><Role Id="{unresolvedRole:D}" /><Role Id="{assignedRole:D}" />
                      </DisplayConditions>
                    </form>
                    """
                };
                return new EntityCollection([form]);
            }
            Assert.AreEqual("role", request.EntityName);
            Assert.AreEqual("roleid", condition.AttributeName);
            Assert.AreEqual(ConditionOperator.In, condition.Operator);
            CollectionAssert.AreEquivalent(new[] { assignedRole, unresolvedRole }, condition.Values.Cast<Guid>().ToArray());
            return new EntityCollection([new Entity("role", assignedRole) { ["name"] = "Review Team" }]);
        };
        var tool = new ManageUiTool(new FakeResolver(fake.Client, true, new StubWebApiExecutor()));
        var result = await tool.InvokeAsync(resource: " FORM ", action: " GET_ROLES ", id: formId.ToString("B"));

        Assert.IsFalse(result.IsError == true, Text(result));
        CollectionAssert.AreEqual(new[] { "systemform", "role" }, queries);
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(formId, output.GetProperty("formId").GetGuid());
        Assert.AreEqual("Test Main Form", output.GetProperty("formName").GetString());
        Assert.AreEqual("account", output.GetProperty("entity").GetString());
        Assert.IsTrue(output.GetProperty("isFallback").GetBoolean());
        Assert.AreEqual("specific_roles", output.GetProperty("accessMode").GetString());
        Assert.IsFalse(output.TryGetProperty("formXml", out _));
        var roles = output.GetProperty("roles").EnumerateArray().ToDictionary(role => role.GetProperty("roleId").GetGuid());
        Assert.AreEqual(2, roles.Count);
        Assert.AreEqual("Review Team", roles[assignedRole].GetProperty("name").GetString());
        Assert.AreEqual(JsonValueKind.Null, roles[unresolvedRole].GetProperty("name").ValueKind);
    }

    [TestMethod]
    [DataRow("<form><DisplayConditions FallbackForm='false'><Everyone /></DisplayConditions></form>", "everyone", false)]
    [DataRow("<form><DisplayConditions FallbackForm='true' /></form>", "unspecified", true)]
    [DataRow("<form><DisplayConditions><Everyone /></DisplayConditions></form>", "everyone", null)]
    [DataRow("<form />", "unspecified", null)]
    public async Task ManageUi_FormGetRolesDistinguishesExplicitAndUnsetSettings(string xml, string mode, bool? isFallback)
    {
        using var fake = new Infrastructure.FakeSdkClient();
        var formId = Guid.NewGuid();
        fake.OnRetrieveMultiple = query =>
        {
            Assert.AreEqual("systemform", ((QueryExpression)query).EntityName);
            return new EntityCollection([new Entity("systemform", formId) { ["type"] = new OptionSetValue(2), ["formxml"] = xml }]);
        };
        var tool = new ManageUiTool(new FakeResolver(fake.Client, false, new StubWebApiExecutor()));
        var result = await tool.InvokeAsync(resource: "form", action: "get_roles", id: formId.ToString());
        Assert.IsFalse(result.IsError == true, Text(result));
        var output = result.StructuredContent!.Value;
        Assert.AreEqual(mode, output.GetProperty("accessMode").GetString());
        var fallback = output.GetProperty("isFallback");
        Assert.AreEqual(isFallback, fallback.ValueKind == JsonValueKind.Null ? (bool?)null : fallback.GetBoolean());
        Assert.AreEqual(0, output.GetProperty("roles").GetArrayLength());
    }

    [TestMethod]
    [DataRow(-1, null, "No system form found")]
    [DataRow(7, "<form />", "not a Main Form")]
    [DataRow(0, "<form />", "not a Main Form")]
    [DataRow(2, null, "no FormXML")]
    [DataRow(2, "<form>", "FormXML for Main Form")]
    [DataRow(2, "<form><DisplayConditions FallbackForm='invalid' /></form>", "FallbackForm Boolean")]
    [DataRow(2, "<form><DisplayConditions><Role Id='invalid' /></DisplayConditions></form>", "invalid security role GUID")]
    [DataRow(2, "<form><DisplayConditions /><DisplayConditions /></form>", "multiple DisplayConditions")]
    public async Task ManageUi_FormGetRolesRejectsIneligibleFormsAndInvalidMetadata(int formType, string? xml, string expected)
    {
        using var fake = new Infrastructure.FakeSdkClient();
        var formId = Guid.NewGuid();
        fake.OnRetrieveMultiple = query =>
        {
            Assert.AreEqual("systemform", ((QueryExpression)query).EntityName);
            return formType < 0 ? new EntityCollection() : new EntityCollection([
                new Entity("systemform", formId) { ["type"] = new OptionSetValue(formType), ["formxml"] = xml }
            ]);
        };
        var tool = new ManageUiTool(new FakeResolver(fake.Client, false, new StubWebApiExecutor()));
        var result = await tool.InvokeAsync(resource: "form", action: "get_roles", id: formId.ToString());
        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), expected);
    }

    [TestMethod]
    public async Task ManageUi_FormGetRolesRejectsOtherSelectorsAndRequiresGuidBeforeConnecting()
    {
        var tool = new ManageUiTool(null!);
        foreach (var id in new[] { null, "Main Form", Guid.Empty.ToString() })
        {
            var missing = await tool.InvokeAsync(resource: "form", action: "get_roles", id: id);
            Assert.IsTrue(missing.IsError == true);
            StringAssert.Contains(Text(missing), "Main Form GUID");
        }
        var validId = Guid.NewGuid().ToString();
        var alternative = await tool.InvokeAsync(resource: "form", action: "get_roles", id: validId, name: "Another Main Form");
        Assert.IsTrue(alternative.IsError == true);
        StringAssert.Contains(Text(alternative), "uses id only");
        var unused = await tool.InvokeAsync(resource: "form", action: "get_roles", id: validId,
            payload: new JsonObject { ["form_type"] = 2 });
        Assert.IsTrue(unused.IsError == true);
        StringAssert.Contains(Text(unused), "docs://instructions_for_formxml");
    }

    private static readonly string[] Phase1RoToolNames =
    [
        "get_context", "read_instruction", "query_data",
        "inspect_metadata", "inspect_automation", "inspect_diagnostics"
    ];

    [TestMethod]
    public async Task ManageUi_AppSettingsRoutesTypedValueAndRejectsUnknownKeys()
    {
        using var fake = new Infrastructure.FakeSdkClient();
        var appId = Guid.NewGuid();
        var settingId = Guid.NewGuid();
        fake.OnRetrieveMultiple = query =>
        {
            var request = (Microsoft.Xrm.Sdk.Query.QueryExpression)query;
            return request.EntityName switch
            {
                "appmodule" => new EntityCollection([new Entity("appmodule", appId) { ["name"] = "App", ["uniquename"] = "test_app" }]),
                "settingdefinition" => new EntityCollection([new Entity("settingdefinition", settingId)
                {
                    ["uniquename"] = "AsyncOnSave", ["datatype"] = new OptionSetValue(2),
                    ["defaultvalue"] = "false", ["isoverridable"] = true, ["overridablelevel"] = new OptionSetValue(0)
                }]),
                _ => new EntityCollection()
            };
        };
        fake.OnExecute = request =>
        {
            Assert.IsInstanceOfType<Microsoft.Crm.Sdk.Messages.RetrieveUnpublishedMultipleRequest>(request);
            return new Microsoft.Crm.Sdk.Messages.RetrieveUnpublishedMultipleResponse
            {
                Results = { ["EntityCollection"] = new EntityCollection() }
            };
        };
        var tool = new ManageUiTool(new FakeResolver(fake.Client, true, new StubWebApiExecutor()));
        var payload = new JsonObject { ["setting_name"] = "AsyncOnSave", ["value"] = true };
        var preview = await tool.InvokeAsync(resource: "app", action: " SET_SETTING ", id: appId.ToString(), payload: payload);
        Assert.IsFalse(preview.IsError == true, Text(preview));
        Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsTrue(preview.StructuredContent.Value.GetProperty("value").GetBoolean());
        payload["value"] = "true";
        var wrongType = await tool.InvokeAsync(resource: "app", action: "set_setting", id: appId.ToString(), payload: payload);
        Assert.IsTrue(wrongType.IsError == true);
        StringAssert.Contains(Text(wrongType), "JSON Boolean");
        var read = await tool.InvokeAsync(resource: "app", action: "get_settings", id: appId.ToString(),
            payload: new JsonObject { ["setting_name"] = "AsyncOnSave" });
        Assert.IsFalse(read.IsError == true, Text(read));
        Assert.AreEqual("default", read.StructuredContent!.Value.GetProperty("settings")[0].GetProperty("source").GetString());
        var wrongKey = await tool.InvokeAsync(resource: "app", action: "set_setting", id: appId.ToString(),
            payload: new JsonObject { ["setting"] = "AsyncOnSave", ["value"] = true });
        Assert.IsTrue(wrongKey.IsError == true);
        StringAssert.Contains(Text(wrongKey), "docs://instructions_for_manage_app");
    }

    private static readonly string[] Phase2RwToolNames =
    [
        "manage_data", "manage_schema", "manage_ui",
        "manage_commanding", "manage_logic", "manage_assets",
        "manage_admin", "execute_webapi"
    ];

    private static readonly string[] All40RetiredToolNames =
    [
        // Phase 1 retired (18)
        "whoami", "connection_list", "parse_record_url",
        "execute_fetchxml", "execute_sql", "search_records",
        "get_tables", "get_solution_components", "get_custom_controls",
        "get_plugins", "get_workflows", "get_flows", "get_business_process_flows", "get_business_rules", "get_messages",
        "get_audit_history", "get_plugin_trace_logs", "get_system_jobs",
        // Phase 2 retired (22)
        "manage_record", "upsert_records", "manage_record_file", "manage_deleted_records", "generate_demo_data",
        "manage_table", "manage_column", "manage_relationship", "manage_choice",
        "manage_form", "manage_view", "manage_chart", "manage_app",
        "manage_ribbon", "manage_command",
        "manage_custom_api", "manage_function",
        "manage_webresource", "manage_report",
        "manage_role", "manage_environment_variable", "publish_customizations"
    ];

    [TestMethod]
    [DataRow(" SHARE ", "user_id")]
    [DataRow("unshare", "team_id")]
    public async Task ManageData_RecordShareAndUnshareRouteRecipientAndValidatePayload(string action, string principalKey)
    {
        var resolver = new FakeResolver(NewFakeService(), new McpDryRunOptions(), new McpExecutionContext(false), new StubWebApiExecutor());
        var tool = new ManageDataTool(resolver);
        var id = Guid.NewGuid().ToString();
        var payload = new JsonObject { [principalKey] = "invalid-guid" };
        var invalid = await tool.InvokeAsync(resource: "record", action: action, entity_name: "account", record_id: id, payload: payload);
        Assert.IsTrue(invalid.IsError == true);
        StringAssert.Contains(Text(invalid), $"payload.{principalKey} must be a non-empty GUID");

        payload["access_rights"] = new JsonArray("Unsupported");
        var rights = await tool.InvokeAsync(resource: "record", action: action, entity_name: "account", record_id: id, payload: payload);
        Assert.IsTrue(rights.IsError == true);
        StringAssert.Contains(Text(rights), action == "unshare" ? "access_rights" : $"payload.{principalKey}");
        if (action == "unshare")
            StringAssert.Contains(Text(rights), "docs://data_operations_guide");
    }

    // ── Governance, Token Budget, SDK 2.x & Zero-Stale-Hint Guards ───────────

    [TestMethod]
    public void Phase2Schema_HasExact14Tools_CompactBudget_ValidAnnotations_AndZeroStaleHints()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMcpServer().WithToolsFromAssembly(typeof(McpServerHost).Assembly);

        using var sp = services.BuildServiceProvider();
        var protocolTools = sp.GetRequiredService<IOptions<McpServerOptions>>().Value
            .ToolCollection!.Select(t => t.ProtocolTool).ToList();

        Assert.AreEqual(14, protocolTools.Count, "Consolidated server must expose exactly 14 tools (6 RO + 8 RW).");
        Assert.IsTrue(protocolTools.Count <= 16, "Hard tool budget cap is 16 tools.");

        var names = protocolTools.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in All14ToolNames)
            Assert.IsTrue(names.Contains(expected), $"Missing consolidated tool '{expected}'.");
        foreach (var retired in All40RetiredToolNames)
            Assert.IsFalse(names.Contains(retired), $"Retired tool '{retired}' must not be registered.");

        var opts = new JsonSerializerOptions { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        var totalChars = 0;

        var retiredPattern = new Regex(
            @"(?<!\.devkit/)\b(connection_list|parse_record_url|execute_fetchxml|execute_sql|search_records|get_tables|get_solution_components|get_custom_controls|get_plugins|get_workflows|get_flows|get_business_process_flows|get_business_rules|get_messages|get_audit_history|get_plugin_trace_logs|get_system_jobs|manage_record|upsert_records|manage_record_file|manage_deleted_records|generate_demo_data|manage_table|manage_column|manage_relationship|manage_choice|manage_form|manage_view|manage_chart|manage_app|manage_ribbon|manage_command|manage_custom_api|manage_function|manage_webresource|manage_report|manage_role|manage_environment_variable|publish_customizations)\b",
            RegexOptions.Compiled);
        var bareWhoamiPattern = new Regex(
            @"(?<!action=')(?<!['""])\bwhoami\b(?!['""])",
            RegexOptions.Compiled);

        var violations = new List<string>();
        foreach (var tool in protocolTools)
        {
            if (Phase1RoToolNames.Contains(tool.Name))
            {
                Assert.AreEqual(true, tool.Annotations?.ReadOnlyHint, $"{tool.Name} must be ReadOnly=true.");
                Assert.AreEqual(false, tool.Annotations?.DestructiveHint, $"{tool.Name} must be Destructive=false.");
                Assert.AreEqual(true, tool.Annotations?.IdempotentHint, $"{tool.Name} must be Idempotent=true.");
            }
            else if (Phase2RwToolNames.Contains(tool.Name))
            {
                Assert.AreEqual(false, tool.Annotations?.ReadOnlyHint, $"{tool.Name} must be ReadOnly=false.");
                Assert.AreEqual(true, tool.Annotations?.DestructiveHint, $"{tool.Name} must be Destructive=true.");
            }

            // MCP SDK 2.x rule: no optional params forced into required[]
            Assert.IsFalse(
                tool.InputSchema.TryGetProperty("required", out var req) && req.GetArrayLength() > 0,
                $"{tool.Name} has unexpected required[] entries in InputSchema.");

            // All 12 polymorphic routers must emit compact {"type":"object"} outputSchema
            if (tool.Name is not ("read_instruction" or "execute_webapi"))
            {
                Assert.IsTrue(tool.OutputSchema.HasValue, $"{tool.Name} must declare OutputSchemaType=typeof(JsonObject).");
                Assert.AreEqual("{\"type\":\"object\"}", JsonSerializer.Serialize(tool.OutputSchema.Value, opts),
                    $"{tool.Name} polymorphic router must emit compact {{\"type\":\"object\"}} outputSchema.");
            }

            totalChars += JsonSerializer.Serialize(tool, opts).Length;

            var blob = (tool.Description ?? string.Empty) + "\n" + tool.InputSchema.GetRawText();
            foreach (Match m in retiredPattern.Matches(blob))
                violations.Add($"{tool.Name}: mentions retired tool '{m.Value}'");
            foreach (Match m in bareWhoamiPattern.Matches(blob))
                violations.Add($"{tool.Name}: mentions bare retired tool '{m.Value}'");
        }

        Assert.AreEqual(0, violations.Count,
            "Stale retired tool names found in registered MCP tool schemas:\n" + string.Join("\n", violations));

        // Baseline 42 tools = 215,375 chars; consolidated 14 tools must be < 48,000 chars (>77% reduction)
        Assert.IsTrue(totalChars < 48_000,
            $"Consolidated 14 tools serialized to {totalChars} chars, exceeding 48,000-char budget (baseline was 215,375 chars).");
    }

    // ── ManageDataTool (manage_data) Parity & Validation ─────────────────────

    [TestMethod]
    public async Task ManageData_ValidatesResourceActionPayload_AndMatchesLegacyWorkers()
    {
        var service = NewFakeService();
        var opts = new McpDryRunOptions();
        var ctx = new McpExecutionContext(false);
        var webApi = new StubWebApiExecutor();
        var resolver = new FakeResolver(service, opts, ctx, webApi);
        var router = new ManageDataTool(resolver);

        Assert.IsTrue((await router.InvokeAsync()).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "bogus")).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "bulk", action: "delete")).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "demo", action: "delete")).IsError == true);

        var badKey = await router.InvokeAsync(resource: "record", action: "read", payload: JsonNode.Parse("""{"unknownKey":1}""")!.AsObject());
        Assert.IsTrue(badKey.IsError == true);
        StringAssert.Contains(Text(badKey), "docs://data_operations_guide");

        AssertResultParity("manage_data(record invalid action)",
            await router.InvokeAsync(resource: "record", action: "invalid"),
            new ManageRecordTool(service, opts, ctx).manage_record(action: "invalid"));

        AssertResultParity("manage_data(file invalid action)",
            await router.InvokeAsync(resource: "file", action: "invalid"),
            await new ManageRecordFileTool(service, opts, ctx).manage_record_file(null, action: "invalid"));

        AssertResultParity("manage_data(deleted invalid action)",
            await router.InvokeAsync(resource: "deleted", action: "invalid"),
            new ManageDeletedRecordsTool(service, opts, ctx, webApi).manage_deleted_records(action: "invalid"));

        AssertResultParity("manage_data(demo empty entity)",
            await router.InvokeAsync(resource: "demo", entity_name: ""),
            await new GenerateDemoDataTool(service, opts).generate_demo_data(null, entity_name: ""));

        var envResult = await router.InvokeAsync(resource: "record", action: "invalid", env: "2");
        StringAssert.Contains(Text(envResult), "| env 2");
    }

    // ── ManageSchemaTool (manage_schema) Parity & Validation ─────────────────

    [TestMethod]
    [DataRow("upsert", "status_transitions", "missing")]
    [DataRow("upsert", "statusTransitions", "missing")]
    [DataRow(null, "status_transitions", "missing")]
    [DataRow(null, "statusTransitions", "missing")]
    [DataRow("upsert", "status_transitions", "null")]
    [DataRow(null, "statusTransitions", "null")]
    [DataRow("upsert", "statusTransitions", "empty")]
    [DataRow(null, "statusTransitions", "object")]
    public async Task ManageSchema_StatusTransitionsBatch_InvalidBatchNeverCreatesTable(
        string? action, string key, string scenario)
    {
        var service = new MetadataOrgService(NewFakeService(), new FakeMetadataExecutors());
        SeedNotificationSolution(service);
        var router = new ManageSchemaTool(new FakeResolver(service, true, new StubWebApiExecutor()));
        // A normal upsert with these fields would create abiz_Other. Batch errors must take precedence.
        var payload = new JsonObject
        {
            ["display_name"] = "Other", ["display_collection_name"] = "Others", ["schema_name"] = "abiz_Other",
            [key] = scenario switch
            {
                "missing" => new JsonArray(new JsonObject { ["entity_name"] = "abiz_missing", ["enforce_state_transitions"] = false }),
                "empty" => new JsonArray(),
                "object" => new JsonObject(),
                "null" => null,
                _ => throw new ArgumentOutOfRangeException(nameof(scenario))
            }
        };
        var result = await router.InvokeAsync(resource: "table", action: action,
            solution_name: "abiz_Notification", payload: payload);

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), scenario == "missing"
            ? "payload.status_transitions[0]" : "payload.status_transitions must be a non-empty JSON array");
    }

    [TestMethod]
    [DataRow("upsert")]
    [DataRow(null)]
    public async Task ManageSchema_DerivedTableNameCollision_DoesNotUpdate(string? action)
    {
        var metadata = new FakeMetadataExecutors();
        metadata.Entities.Add(TestMetadata.Entity("abiz_ticket", "Existing Ticket"));
        var service = new MetadataOrgService(NewFakeService(), metadata);
        SeedNotificationSolution(service);
        var router = new ManageSchemaTool(new FakeResolver(service, true, new StubWebApiExecutor()));

        var result = await router.InvokeAsync(resource: "table", action: action, solution_name: "abiz_Notification",
            payload: new JsonObject { ["display_name"] = "Ticket", ["display_collection_name"] = "Tickets" });

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "derived logical name 'abiz_ticket' already exists");
        StringAssert.Contains(Text(result), "top-level name");
    }

    [TestMethod]
    [DataRow("table", "update")]
    [DataRow("table", "delete")]
    [DataRow("table", "upsert")]
    [DataRow("key", "create")]
    public async Task ManageSchema_TableAndKeyRejectPayloadLogicalName(string resource, string action)
    {
        var router = new ManageSchemaTool(new FakeResolver(NewFakeService(), true, new StubWebApiExecutor()));
        var result = await router.InvokeAsync(resource: resource, action: action,
            payload: new JsonObject { ["logical_name"] = "abiz_ticket" });
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), $"Unknown option/payload key(s) for manage_schema({resource}): logical_name");
    }

    [TestMethod]
    [DataRow("table", "delete")]
    [DataRow("key", "detail")]
    [DataRow("key", "delete")]
    [DataRow("key", "reactivate")]
    public async Task ManageSchema_MissingSelectorSuggestsPublicName(string resource, string action)
    {
        var metadata = new FakeMetadataExecutors();
        metadata.Entities.Add(TestMetadata.Entity("account", "Account"));
        var service = new MetadataOrgService(NewFakeService(), metadata);
        var router = new ManageSchemaTool(new FakeResolver(service, true, new StubWebApiExecutor()));
        var result = await router.InvokeAsync(resource: resource, action: action,
            entity_name: resource == "key" ? "account" : null);
        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), $"is required for {resource} {action}");
        StringAssert.Contains(Text(result), "name");
        Assert.IsFalse(Text(result).Contains("payload.logical_name"));
    }

    [TestMethod]
    [DataRow("table", "create", true, "already exists")]
    [DataRow("column", "create", true, "already exists")]
    [DataRow("table", "update", false, "not found")]
    [DataRow("column", "update", false, "not found")]
    [DataRow("table", "create", false, "Would CREATE")]
    [DataRow("column", "create", false, "Would CREATE")]
    [DataRow("table", "update", true, "Would UPDATE")]
    [DataRow("column", "update", true, "Would UPDATE")]
    [DataRow("table", "upsert", false, "Would CREATE")]
    [DataRow("column", "upsert", false, "Would CREATE")]
    [DataRow("table", "upsert", true, "Would UPDATE")]
    [DataRow("column", "upsert", true, "Would UPDATE")]
    [DataRow("table", null, false, "Would CREATE")]
    [DataRow("column", null, false, "Would CREATE")]
    [DataRow("table", null, true, "Would UPDATE")]
    [DataRow("column", null, true, "Would UPDATE")]
    public async Task ManageSchema_ExplicitActionsAndDefaultUpsert(
        string resource, string? action, bool exists, string expected)
    {
        var isColumn = resource == "column";
        const string name = "abiz_ticket";
        var metadata = new FakeMetadataExecutors();
        if (isColumn)
            metadata.Entities.Add(TestMetadata.Entity("account", "Account",
                exists ? [TestMetadata.String(name, "Old Ticket")] : []));
        else if (exists)
            metadata.Entities.Add(TestMetadata.Entity(name, "Old Ticket"));

        var service = new MetadataOrgService(NewFakeService(), metadata);
        SeedNotificationSolution(service);
        var router = new ManageSchemaTool(new FakeResolver(service, true, new StubWebApiExecutor()));
        // Supply enough data to create even on update, so the action guard is what prevents creation.
        var payload = new JsonObject { ["display_name"] = "Ticket", ["schema_name"] = "abiz_Ticket" };
        if (isColumn) payload["attribute_type"] = "string";
        else payload["display_collection_name"] = "Tickets";

        var result = await router.InvokeAsync(resource: resource, action: action,
            entity_name: isColumn ? "account" : null, name: name, solution_name: "abiz_Notification", payload: payload);

        var conflict = (action == "create" && exists) || (action == "update" && !exists);
        Assert.AreEqual(conflict, result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), expected);
        if (!conflict)
            Assert.AreEqual("not_executed", result.StructuredContent!.Value.GetProperty("status").GetString());
    }

    [TestMethod]
    public async Task ManageSchema_ValidatesResourceActionPayload_AndMatchesLegacyWorkers()
    {
        var service = NewFakeService();
        var opts = new McpDryRunOptions();
        var ctx = new McpExecutionContext(false);
        var webApi = new StubWebApiExecutor();
        var resolver = new FakeResolver(service, opts, ctx, webApi);
        var router = new ManageSchemaTool(resolver);

        Assert.IsTrue((await router.InvokeAsync()).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "bogus")).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "table", action: "drop")).IsError == true);

        var badKey = await router.InvokeAsync(resource: "column", payload: JsonNode.Parse("""{"nope":true}""")!.AsObject());
        Assert.IsTrue(badKey.IsError == true);
        StringAssert.Contains(Text(badKey), "docs://schema_tools_guide");

        AssertResultParity("manage_schema(table missing fields)",
            await router.InvokeAsync(resource: "table"),
            new ManageTableTool(service, opts, ctx).manage_table());

        AssertResultParity("manage_schema(column missing entity)",
            await router.InvokeAsync(resource: "column", entity_name: ""),
            new ManageColumnTool(service, opts, ctx, webApi, resolver).manage_column(entity_name: ""));

        AssertResultParity("manage_schema(relationship invalid action)",
            await router.InvokeAsync(resource: "relationship", action: "invalid"),
            new ManageRelationshipTool(service, opts, ctx).manage_relationship(action: "invalid"));

        AssertResultParity("manage_schema(choice invalid action)",
            await router.InvokeAsync(resource: "choice", action: "invalid"),
            new ManageChoiceTool(service, opts, ctx).manage_choice(action: "invalid"));
    }

    [TestMethod]
    [DoNotParallelize]
    [DataRow("create", "abiz_body", "Body", "ABIZ_BODY")]
    [DataRow("update", "abiz_bodyplaintext", "Plain Text Message", "Plain Text Message")]
    public async Task ManageSchema_ColumnChange_RefreshesManageDataMetadata(
        string action, string columnName, string displayName, string fieldKey)
    {
        const string entityName = "abiz_notificationtemplate";
        var metadata = new FakeMetadataExecutors();
        var table = new EntityMetadata { LogicalName = entityName, SchemaName = "abiz_NotificationTemplate" };
        AttributeMetadata[] attributes =
        [
            new StringAttributeMetadata { LogicalName = "abiz_bodyfile", SchemaName = "abiz_BodyFile" },
            new StringAttributeMetadata { LogicalName = "abiz_bodyplaintext", SchemaName = "abiz_BodyPlainText" },
            new StringAttributeMetadata { LogicalName = "abiz_bodytemplate", SchemaName = "abiz_BodyTemplate" }
        ];
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(table, attributes);
        metadata.Entities.Add(table);

        var service = new MetadataOrgService(NewFakeService(), metadata);
        var recordId = service.Create(new Entity(entityName));
        var resolver = new FakeResolver(service, false, new StubWebApiExecutor());
        var data = new ManageDataTool(resolver);
        var schema = new ManageSchemaTool(resolver);

        Task<CallToolResult> UpdateRecord(string key, string value) => data.InvokeAsync(
            resource: "record", action: "update", entity_name: entityName, record_id: recordId.ToString(),
            payload: new JsonObject { ["fields_json"] = new JsonObject { [key] = value } });

        var warmup = await UpdateRecord("abiz_bodyfile", "Existing body file");
        Assert.IsFalse(warmup.IsError == true, Text(warmup));
        var before = await UpdateRecord(fieldKey, "Before schema change");
        Assert.IsTrue(before.IsError == true, Text(before));

        var payload = new JsonObject { ["display_name"] = displayName };
        string? solutionName = null;
        if (action == "create")
        {
            StringAssert.Contains(Text(before), "Multiple candidates match");
            SeedNotificationSolution(service);
            solutionName = "abiz_Notification";
            payload["attribute_type"] = "string";
            payload["schema_name"] = "abiz_Body";
        }
        var changed = await schema.InvokeAsync(resource: "column", action: action, entity_name: entityName,
            name: columnName, solution_name: solutionName, payload: payload);
        Assert.IsFalse(changed.IsError == true, Text(changed));
        if (action == "update")
        {
            // Dataverse populates UserLocalizedLabel when it returns the updated metadata.
            var savedLabel = metadata.Updated.Single().DisplayName;
            savedLabel.UserLocalizedLabel = savedLabel.LocalizedLabels.Single();
        }

        var updated = await UpdateRecord(fieldKey, "After schema change");
        Assert.IsFalse(updated.IsError == true, Text(updated));
        StringAssert.Contains(Text(updated), $"Updated {entityName}");
        var record = service.Retrieve(entityName, recordId, new ColumnSet(columnName, "abiz_bodyfile"));
        Assert.AreEqual("After schema change", record.GetAttributeValue<string>(columnName));
        Assert.AreEqual("Existing body file", record.GetAttributeValue<string>("abiz_bodyfile"));
    }

    // ── ManageUiTool (manage_ui) Parity & Validation ─────────────────────────

    [TestMethod]
    public async Task ManageUi_ValidatesResourceAndPayload_AndMatchesLegacyWorkers()
    {
        var service = NewFakeService();
        var opts = new McpDryRunOptions();
        var ctx = new McpExecutionContext(false);
        var webApi = new StubWebApiExecutor();
        var resolver = new FakeResolver(service, opts, ctx, webApi);
        var router = new ManageUiTool(resolver);

        Assert.IsTrue((await router.InvokeAsync()).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "bogus")).IsError == true);

        AssertResultParity("manage_ui(form invalid action)",
            await router.InvokeAsync(resource: "form", action: "invalid"),
            await new ManageFormTool(service, opts, ctx).manage_form(null, action: "invalid"));

        AssertResultParity("manage_ui(view invalid action)",
            await router.InvokeAsync(resource: "view", action: "invalid"),
            await new ManageViewTool(service, opts, ctx, webApi).manage_view(null, action: "invalid"));

        AssertResultParity("manage_ui(chart invalid action)",
            await router.InvokeAsync(resource: "chart", action: "invalid"),
            await new ManageChartTool(service, opts, ctx).manage_chart(null, action: "invalid"));

        AssertResultParity("manage_ui(app invalid action)",
            await router.InvokeAsync(resource: "app", action: "invalid"),
            await new ManageAppTool(service, opts, ctx).manage_app(null, action: "invalid"));
    }

    [TestMethod]
    [DataRow(null, "payload.state must be")]
    [DataRow("bogus", "payload.state must be")]
    [DataRow("active", "valid Public View GUID is required")]
    public async Task ManageUi_ViewSetState_RoutesStateAndValidatesInput(string? state, string expected)
    {
        var resolver = new FakeResolver(NewFakeService(), new McpDryRunOptions(), new McpExecutionContext(false), new StubWebApiExecutor());
        var result = await new ManageUiTool(resolver).InvokeAsync(resource: "view", action: "set_state", entity_name: "account",
            payload: new JsonObject { ["state"] = state });

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), expected);
    }

    [TestMethod]
    public async Task ManageUi_ChartDelete_RoutesIdAndRejectsManagedChart()
    {
        var service = NewFakeService();
        var chartId = service.Create(new Entity("savedqueryvisualization", Guid.NewGuid()) { ["ismanaged"] = true });
        var resolver = new FakeResolver(service, new McpDryRunOptions(), new McpExecutionContext(false), new StubWebApiExecutor());

        var result = await new ManageUiTool(resolver).InvokeAsync(resource: "chart", action: "delete", id: chartId.ToString());

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), $"Managed System Chart '{chartId:D}' cannot be deleted");
    }

    [TestMethod]
    public async Task ManageUi_ViewDelete_RoutesIdAndAcceptsPublishOnlyForDelete()
    {
        var service = NewFakeService();
        var viewId = service.Create(new Entity("savedquery", Guid.NewGuid()) { ["ismanaged"] = true });
        var resolver = new FakeResolver(service, new McpDryRunOptions(), new McpExecutionContext(false), new StubWebApiExecutor());
        var tool = new ManageUiTool(resolver);
        var payload = new JsonObject { ["publish"] = false };

        var result = await tool.InvokeAsync(resource: "view", action: " DELETE ", id: viewId.ToString(), payload: payload);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), $"Managed Public View '{viewId:D}' cannot be deleted");

        var otherAction = await tool.InvokeAsync(resource: "view", action: "list", entity_name: "account", payload: payload);
        Assert.IsTrue(otherAction.IsError == true);
        StringAssert.Contains(Text(otherAction), "publish");
        StringAssert.Contains(Text(otherAction), "docs://instructions_for_views");
    }

    [TestMethod]
    [DataRow(" SHARE ", "user_id")]
    [DataRow("unshare", "team_id")]
    public async Task ManageUi_PersonalViewSharing_RoutesRecipientGuid(string action, string recipientKey)
    {
        var resolver = new FakeResolver(NewFakeService(), new McpDryRunOptions(), new McpExecutionContext(false), new StubWebApiExecutor());
        var tool = new ManageUiTool(resolver);
        var viewId = Guid.NewGuid().ToString("D");

        var invalidId = await tool.InvokeAsync(resource: "view", action: action, id: viewId, payload: new JsonObject { [recipientKey] = "name" });
        Assert.IsTrue(invalidId.IsError == true);
        StringAssert.Contains(Text(invalidId), $"payload.{recipientKey} must be a non-empty GUID");

        var payload = new JsonObject { [recipientKey] = Guid.NewGuid().ToString("D") };
        var missingView = await tool.InvokeAsync(resource: "view", action: action, id: viewId, payload: payload);
        Assert.IsTrue(missingView.IsError == true);
        StringAssert.Contains(Text(missingView), $"Personal View '{viewId}' was not found");

        var otherAction = await tool.InvokeAsync(resource: "view", action: "list", entity_name: "account", payload: payload);
        Assert.IsTrue(otherAction.IsError == true);
        StringAssert.Contains(Text(otherAction), recipientKey);
        StringAssert.Contains(Text(otherAction), "docs://instructions_for_views");
    }

    // ── ManageCommandingTool (manage_commanding) Parity & Validation ─────────

    [TestMethod]
    public async Task ManageCommanding_ValidatesResourceAndPayload_AndMatchesLegacyWorkers()
    {
        var service = NewFakeService();
        var opts = new McpDryRunOptions();
        var ctx = new McpExecutionContext(false);
        var resolver = new FakeResolver(service, opts, ctx, new StubWebApiExecutor());
        var router = new ManageCommandingTool(resolver);

        Assert.IsTrue((await router.InvokeAsync()).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "bogus")).IsError == true);

        AssertResultParity("manage_commanding(ribbon invalid action)",
            await router.InvokeAsync(resource: "ribbon", action: "invalid"),
            await new ManageRibbonTool(service, opts, ctx).manage_ribbon(null, action: "invalid"));

        AssertResultParity("manage_commanding(command invalid action)",
            await router.InvokeAsync(resource: "command", action: "invalid"),
            new ManageCommandTool(service, opts, ctx).manage_command(action: "invalid"));
    }

    // ── ManageLogicTool (manage_logic) Parity & Validation ───────────────────

    [TestMethod]
    public async Task ManageLogic_ValidatesResourceAndPayload_AndMatchesLegacyWorkers()
    {
        var service = NewFakeService();
        var opts = new McpDryRunOptions();
        var ctx = new McpExecutionContext(false);
        var resolver = new FakeResolver(service, opts, ctx, new StubWebApiExecutor());
        var router = new ManageLogicTool(resolver);

        Assert.IsTrue((await router.InvokeAsync()).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "bogus")).IsError == true);

        AssertResultParity("manage_logic(custom_api invalid action)",
            await router.InvokeAsync(resource: "custom_api", action: "invalid"),
            new ManageCustomApiTool(service, opts, ctx).manage_custom_api(action: "invalid"));

        AssertResultParity("manage_logic(function invalid action)",
            await router.InvokeAsync(resource: "function", action: "invalid"),
            new ManageFunctionTool(service, opts, ctx).manage_function(action: "invalid"));
    }

    // ── ManageAssetsTool (manage_assets) Parity & Validation ─────────────────

    [TestMethod]
    public async Task ManageAssets_ValidatesResourceAndPayload_AndMatchesLegacyWorkers()
    {
        var service = NewFakeService();
        var opts = new McpDryRunOptions();
        var ctx = new McpExecutionContext(false);
        var resolver = new FakeResolver(service, opts, ctx, new StubWebApiExecutor());
        var router = new ManageAssetsTool(resolver);

        Assert.IsTrue((await router.InvokeAsync()).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "bogus")).IsError == true);

        AssertResultParity("manage_assets(webresource invalid action)",
            await router.InvokeAsync(resource: "webresource", action: "invalid"),
            new ManageWebResourceTool(service, opts, ctx).manage_webresource(action: "invalid"));

        AssertResultParity("manage_assets(report invalid action)",
            await router.InvokeAsync(resource: "report", action: "invalid"),
            await new ManageReportTool(null!, opts, ctx, new StubConnectionInfo()).manage_report(null, action: "invalid"));
    }

    // ── ManageAdminTool (manage_admin) Parity, Dry-Run & Validation ──────────

    [TestMethod]
    public async Task ManageAdmin_ValidatesResourceActionPayload_MatchesLegacyWorkers_AndPreservesDryRun()
    {
        var service = NewFakeService();
        var opts = new McpDryRunOptions { DryRun = true };
        var ctx = new McpExecutionContext(true);
        var resolver = new FakeResolver(service, true, new StubWebApiExecutor());
        var router = new ManageAdminTool(resolver);

        Assert.IsTrue((await router.InvokeAsync()).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "bogus")).IsError == true);
        Assert.IsTrue((await router.InvokeAsync(resource: "publish", action: "rollback")).IsError == true);

        AssertResultParity("manage_admin(role invalid action)",
            await router.InvokeAsync(resource: "role", action: "invalid"),
            await new ManageRoleTool(service, opts, ctx).manage_role(null, action: "invalid"));

        AssertResultParity("manage_admin(env_var invalid action)",
            await router.InvokeAsync(resource: "env_var", action: "invalid"),
            new ManageEnvironmentVariableTool(service, opts, ctx).manage_environment_variable(action: "invalid"));

        // Dry-run preservation through router on publish (PublishAll 1-1 parity + [DryRun] prefix)
        var rDry = await router.InvokeAsync(resource: "publish");
        var lDry = new PublishCustomizationsTool(service, opts, ctx).publish_customizations();
        AssertResultParity("manage_admin(publish dry-run)", rDry, lDry);
        StringAssert.StartsWith(Text(rDry), "[DryRun]");
    }

    [TestMethod]
    [DataRow("abiz_NotificationAiUrl", "abiz_NotificationAiUrl")]
    [DataRow("NotificationAiUrl", "abiz_NotificationAiUrl")]
    [DataRow("ABIZ_NotificationAiUrl", "abiz_NotificationAiUrl")]
    [DataRow("NotificationAiUrl_V2", "abiz_NotificationAiUrl_V2")]
    [DataRow(null, "abiz_NotificationAIEndpointURL")]
    [DataRow(" ", "abiz_NotificationAIEndpointURL")]
    public async Task ManageAdmin_EnvVarCreate_UsesExpectedSchemaName(string? target, string expectedSchemaName)
    {
        var service = NewFakeService();
        SeedNotificationSolution(service);
        var router = new ManageAdminTool(new FakeResolver(service, false, new StubWebApiExecutor()));
        const string displayName = "Notification AI Endpoint URL";
        var payload = new JsonObject { ["display_name"] = displayName, ["type"] = "string" };

        var result = await router.InvokeAsync(resource: "env_var", action: "create", target: target,
            solution_name: "abiz_Notification", payload: payload);

        Assert.IsFalse(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), $"Created environment variable '{expectedSchemaName}'");
        Assert.AreEqual(expectedSchemaName, result.StructuredContent?.GetProperty("variableName").GetString());
        var definition = service.RetrieveMultiple(new QueryExpression("environmentvariabledefinition")
        {
            ColumnSet = new ColumnSet("schemaname", "displayname")
        }).Entities.Single();
        Assert.AreEqual(expectedSchemaName, definition.GetAttributeValue<string>("schemaname"));
        Assert.AreEqual(displayName, definition.GetAttributeValue<string>("displayname"));
    }

    [TestMethod]
    [DataRow("Notification-AiUrl", "Notification AI Endpoint URL")]
    [DataRow("NotificationAiUrl\n", "Notification AI Endpoint URL")]
    [DataRow("abiz_NotificatiönAiUrl", "Notification AI Endpoint URL")]
    [DataRow(null, "Notification AI-Endpoint URL")]
    public async Task ManageAdmin_EnvVarCreate_RejectsInvalidSchemaName(string? target, string displayName)
    {
        var service = NewFakeService();
        SeedNotificationSolution(service);
        var router = new ManageAdminTool(new FakeResolver(service, false, new StubWebApiExecutor()));

        var result = await router.InvokeAsync(resource: "env_var", action: "create", target: target,
            solution_name: "abiz_Notification", payload: new JsonObject
            {
                ["display_name"] = displayName,
                ["type"] = "string"
            });

        Assert.IsTrue(result.IsError == true, Text(result));
        StringAssert.Contains(Text(result), "Invalid schema name");
        Assert.AreEqual(0, service.RetrieveMultiple(new QueryExpression("environmentvariabledefinition")).Entities.Count);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static void SeedNotificationSolution(IOrganizationService service)
    {
        var publisherId = service.Create(new Entity("publisher") { ["customizationprefix"] = "abiz" });
        service.Create(new Entity("solution")
        {
            ["uniquename"] = "abiz_Notification",
            ["friendlyname"] = "Notification",
            ["publisherid"] = new EntityReference("publisher", publisherId)
        });
    }

    private static string Text(CallToolResult r) =>
        r.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? string.Empty;

    private static void AssertResultParity(string label, CallToolResult routerResult, CallToolResult legacyResult)
    {
        Assert.AreEqual(legacyResult.IsError, routerResult.IsError, $"{label}: IsError mismatch.");
        Assert.AreEqual(Text(legacyResult), Text(routerResult), $"{label}: Text mismatch.");
        var legacyJson = legacyResult.StructuredContent?.GetRawText() ?? string.Empty;
        var routerJson = routerResult.StructuredContent?.GetRawText() ?? string.Empty;
        Assert.AreEqual(legacyJson, routerJson, $"{label}: StructuredContent JSON mismatch.");
    }

    private static readonly Guid CallerUserId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private static IOrganizationService NewFakeService()
    {
        var ctx = MiddlewareBuilder.New()
            .AddCrud()
            .AddFakeMessageExecutors()
            .UseCrud()
            .UseMessages()
            .SetLicense(FakeXrmEasy.Abstractions.Enums.FakeXrmEasyLicense.RPL_1_5)
            .Build();
        var svc = ctx.GetOrganizationService();
        svc.Create(new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 });
        var adminRoleId = Guid.NewGuid();
        svc.Create(new Entity("role", adminRoleId)
        {
            ["name"] = "System Administrator",
            ["roletemplateid"] = new EntityReference("roletemplate", new Guid("627090ff-40a3-4053-8790-584edc5be201"))
        });
        svc.Create(new Entity("systemuserroles", Guid.NewGuid())
        {
            ["systemuserid"] = CallerUserId,
            ["roleid"] = adminRoleId
        });
        return new WhoAmIShimService(svc);
    }

    private sealed class WhoAmIShimService(IOrganizationService inner) : IOrganizationService
    {
        public Guid Create(Entity entity) => inner.Create(entity);
        public Entity Retrieve(string entityName, Guid id, Microsoft.Xrm.Sdk.Query.ColumnSet columnSet) => inner.Retrieve(entityName, id, columnSet);
        public void Update(Entity entity) => inner.Update(entity);
        public void Delete(string entityName, Guid id) => inner.Delete(entityName, id);
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => inner.Associate(entityName, entityId, relationship, relatedEntities);
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => inner.Disassociate(entityName, entityId, relationship, relatedEntities);
        public EntityCollection RetrieveMultiple(Microsoft.Xrm.Sdk.Query.QueryBase query) => inner.RetrieveMultiple(query);
        public OrganizationResponse Execute(OrganizationRequest request) =>
            request is Microsoft.Crm.Sdk.Messages.WhoAmIRequest
                ? new Microsoft.Crm.Sdk.Messages.WhoAmIResponse { ["UserId"] = CallerUserId, ["BusinessUnitId"] = Guid.NewGuid(), ["OrganizationId"] = Guid.NewGuid() }
                : Infrastructure.DraftFixture.TryRead(this, request) ?? inner.Execute(request);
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

        public string CurrentAccessToken => "phase2-router-stub-token";
    }

    private sealed class StubConnectionInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://phase2-router.example.invalid");
        public string ConnectedOrgFriendlyName => "Phase2Router";
        public string ConnectedOrgUniqueName => "phase2router";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "phase2-router-env";
    }

    private sealed class FakeResolver(
        IOrganizationService service,
        bool dryRun,
        IWebApiExecutor webApi) : IMcpConnectionResolver
    {
        public FakeResolver(IOrganizationService service, McpDryRunOptions options, McpExecutionContext context, IWebApiExecutor webApi)
            : this(service, options.DryRun, webApi) { }

        private readonly ConnectionBundle _startup = new(
            "1", null!, dryRun, null!, service, null!, new StubConnectionInfo(), webApi, new MetadataService(null!), null);

        public string StartupEnvId => "1";

        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken)
            => Task.FromResult(string.IsNullOrWhiteSpace(env) || env == StartupEnvId
                ? _startup
                : new ConnectionBundle(env.Trim(), null!, dryRun, null!, service, null!, new StubConnectionInfo(), webApi, new MetadataService(null!), null));

        public IReadOnlyList<ConnectionGroupInfo> ListGroups() =>
        [
            new ConnectionGroupInfo { Env = "1", Alias = "dev", IsStartupDefault = true, DryRun = dryRun }
        ];

        public IDisposable BeginInvocation() => new NoopLease();

        private sealed class NoopLease : IDisposable { public void Dispose() { } }
    }
}
