using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Shared.Services;
using ModelContextProtocol.Protocol;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ExecuteWebApi;

/// <summary>
/// execute_webapi on a faked IWebApiExecutor: validation branches, GET/POST
/// execution, truncation notes, header passthrough, dry-run previews, and
/// the $metadata raw path (best-effort — the org host is fake so any HTTP
/// outcome or exception is acceptable).
/// </summary>
[TestClass]
[DoNotParallelize] // Tests temporarily change the process-wide McpToolResults.ClientName.
public sealed class ExecuteWebApiFakeExecutorCoverageTests
{
    private IWebApiExecutor _webApi = null!;
    private IMcpConnectionInfo _connectionInfo = null!;
    private IOrganizationService _orgService = null!;
    private HttpResponseMessage _response = null!;

    [TestInitialize]
    public void Setup()
    {
        _webApi = A.Fake<IWebApiExecutor>();
        _connectionInfo = A.Fake<IMcpConnectionInfo>();
        _orgService = A.Fake<IOrganizationService>();
        A.CallTo(() => _orgService.Execute(A<RetrieveAllEntitiesRequest>._)).Returns(new RetrieveAllEntitiesResponse
        {
            Results = { ["EntityMetadata"] = new[]
            {
                new EntityMetadata { LogicalName = "account", EntitySetName = "accounts" },
                new EntityMetadata { LogicalName = "ab_widget", EntitySetName = "ab_widgets" },
                new EntityMetadata
                {
                    LogicalName = "ab_externalorder",
                    EntitySetName = "ab_externalorders",
                    TableType = "Virtual",
                    DataProviderId = Guid.NewGuid()
                },
                MakeVirtualEntity("abiz_entra_application", "abiz_entra_applications", "abiz_entra_applicationid")
            } }
        });
        A.CallTo(() => _connectionInfo.ConnectedOrgUri).Returns(new Uri("https://fakeorg.crm.dynamics.com"));
        A.CallTo(() => _webApi.CurrentAccessToken).Returns("fake-token");
        _response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"value\":[{\"name\":\"Contoso\"}]}")
        };
        A.CallTo(() => _webApi.ExecuteWebRequest(A<HttpMethod>._, A<string>._, A<string>._,
            A<Dictionary<string, List<string>>>._, A<string>._, A<System.Threading.CancellationToken>._))
            .Returns(_response);
    }

    private ExecuteWebApiTool NewTool(bool dryRun = false) =>
        new(_webApi, new McpDryRunOptions { DryRun = dryRun }, DryRunTestHelpers.NormalContext(), _connectionInfo)
        {
            OrgService = _orgService
        };

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    [TestMethod]
    [DataRow("POST", "usersettingscollection")]
    [DataRow("PUT", "UserSettingsCollection(00000000-0000-0000-0000-000000000001)/paginglimit")]
    [DataRow("PATCH", "usersettingscollection%2800000000-0000-0000-0000-000000000001%29")]
    [DataRow("DELETE", "usersettingscollection(00000000-0000-0000-0000-000000000001)")]
    public void UserSettingsRejectsDirectWritesButAllowsGet(string method, string url)
    {
        var tool = NewTool();
        StringAssert.Contains(tool.execute_webapi(method, url, "{}").GetText(), "manage_admin(resource='user_setting')");
        var read = tool.execute_webapi("GET", "usersettingscollection?$select=paginglimit");
        Assert.AreEqual(200, Structured(read).GetProperty("statusCode").GetInt32());
    }

    [TestMethod]
    public void Get_Success_ReturnsBodyAndStatus()
    {
        var result = NewTool().execute_webapi("GET", "accounts?$top=1", include_headers: true);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.AreEqual(200, json.GetProperty("statusCode").GetInt32());
        Assert.IsTrue(json.GetProperty("isSuccess").GetBoolean());
        StringAssert.Contains(json.GetProperty("responseBody").GetString(), "Contoso");
        // Body must NOT be duplicated inside StructuredContent.summary (eliminates 4.33x wire duplication)
        Assert.IsFalse(json.GetProperty("summary").GetString()!.Contains("Contoso"),
            "StructuredContent.summary must not duplicate responseBody.");
        StringAssert.Contains(result.GetText(), "Status: 200 OK");
    }

    [TestMethod]
    public void Get_Success_AntigravityReceivesSingleCleanResponseBodyWithoutJsonDetailDuplication()
    {
        var previousClient = DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.McpToolResults.ClientName;
        try
        {
            DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.McpToolResults.ClientName = "antigravity";
            var result = NewTool().execute_webapi("GET", "accounts?$top=1");
            Assert.IsFalse(result.IsError == true, result.GetText());
            var text = result.GetText();
            StringAssert.Contains(text, "[Response Body]");
            StringAssert.Contains(text, "Contoso");
            Assert.IsFalse(text.Contains("[Detail]"), "Antigravity WebApi response must not double-wrap in [Detail] JSON.");
        }
        finally
        {
            DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.McpToolResults.ClientName = previousClient;
        }
    }

    [TestMethod]
    public void Get_TruncatesLongBody_WithNote()
    {
        _response.Content = new StringContent(string.Join("\n", Enumerable.Range(1, 50).Select(i => $"row {i}")));
        var result = NewTool().execute_webapi("GET", "accounts", max_response_lines: 5);

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "truncated, showing first 5 lines of 50 total");
    }

    [TestMethod]
    public void Post_ExecutesMutation()
    {
        var result = NewTool().execute_webapi("POST", "accounts", body: "{\"name\":\"A\"}",
            headers: "{\"Prefer\":\"return=representation\"}");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.AreEqual("POST", json.GetProperty("method").GetString());
    }

    [TestMethod]
    [DataRow("""{"name":"A"}""", false)]
    [DataRow("""[{"name":"A"}]""", false)]
    [DataRow("""{"name":"A"}""", true)]
    [DataRow("""[{"name":"A"}]""", true)]
    public async Task Post_McpEntry_ForwardsNativeAndSerializedBody(string expectedBody, bool serialized)
    {
        using var bundle = new ConnectionBundle("default", null!, false, null!, _orgService, null!, _connectionInfo, _webApi, null!);
        var resolver = A.Fake<IMcpConnectionResolver>();
        A.CallTo(() => resolver.StartupEnvId).Returns(bundle.EnvId);
        A.CallTo(() => resolver.ResolveAsync(null!, A<CancellationToken>._)).Returns(Task.FromResult(bundle));
        var tool = new ExecuteWebApiTool(_webApi, bundle.Options, bundle.Context, _connectionInfo, resolver);
        var body = serialized ? JsonValue.Create(expectedBody) : JsonNode.Parse(expectedBody);

        var result = await tool.InvokeAsync("POST", "accounts", body: body);

        Assert.IsFalse(result.IsError == true, result.GetText());
        A.CallTo(() => _webApi.ExecuteWebRequest(HttpMethod.Post, "accounts", expectedBody,
            A<Dictionary<string, List<string>>>._, A<string>._, A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [TestMethod]
    public void Post_DryRun_PreviewsWithoutExecuting()
    {
        var result = NewTool(dryRun: true).execute_webapi("POST", "accounts", body: "{\"name\":\"A\"}");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Would execute POST");
        Assert.AreEqual("Not executed", Structured(result).GetProperty("statusText").GetString());
        AssertNoWebRequest();
    }

    [TestMethod]
    [DataRow("PATCH", "EntityDefinitions(00000000-0000-0000-0000-000000000001)", "IRREVERSIBLE")]
    [DataRow("PUT", "%45ntityDefinit%69ons%2800000000-0000-0000-0000-000000000001%29", "IRREVERSIBLE")]
    [DataRow("PATCH", "%2545ntityDefinitions(guid)", "unambiguous relative")]
    [DataRow("PATCH", "accounts/%2e%2e/EntityDefinitions(guid)", "unambiguous relative")]
    [DataRow("POST", "EntityDefinitions?$select=LogicalName", "IRREVERSIBLE")]
    [DataRow("POST", "Entit%79Definitions", "IRREVERSIBLE")]
    [DataRow("POST", "ImportSolution", "Solution imports")]
    [DataRow("POST", "%49mportSolutionAsync", "Solution imports")]
    [DataRow("POST", "StageAndUpgrade", "Solution upgrades")]
    [DataRow("POST", "ApplySolutionUpgrade", "Solution upgrades")]
    [DataRow("POST", "$batch", "Batch requests")]
    [DataRow("POST", "BulkDelete", "interactive user confirmation")]
    [DataRow("POST", "accounts/Microsoft.Dynamics.CRM.DeleteMultiple", "interactive user confirmation")]
    [DataRow("POST", "RemoveActiveCustomization", "interactive user confirmation")]
    [DataRow("POST", "Microsoft.Dynamics.CRM.RemoveActiveCustomizations", "interactive user confirmation")]
    [DataRow("POST", "BulkRemoveActiveCustomizations", "interactive user confirmation")]
    [DataRow("DELETE", "msdyn_componentlayers(11111111-1111-1111-1111-111111111111)", "interactive user confirmation")]
    [DataRow("POST", "%24b%61tch", "Batch requests")]
    [DataRow("GET", "%24batch", "Batch requests")]
    [DataRow("POST", "workflows", "Workflows contain business process definitions")]
    [DataRow("POST", "new_MyCustomAction", "verified Dataverse row CRUD")]
    [DataRow("POST", "WhoAmI", "verified Dataverse row CRUD")]
    [DataRow("POST", "accounts(guid)/Microsoft.Dynamics.CRM.ab_CustomAction", "verified Dataverse row CRUD")]
    [DataRow("PATCH", "accounts", "verified Dataverse row CRUD")]
    public void ProtectedOrUnverifiedRoutes_AreRejectedBeforeWebRequest(string method, string url, string error)
    {
        var result = NewTool().execute_webapi(method, url);

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), error);
        AssertNoWebRequest();
    }

    [TestMethod]
    [DataRow("post", "X-HTTP-Method-Override", "PATCH")]
    [DataRow("GET", "x-http-method", "POST")]
    [DataRow("GET", "X-Rewrite-URL", "$batch")]
    public void RequestOverrideHeader_IsRejectedBeforeWebRequest(string method, string header, string value)
    {
        var result = NewTool().execute_webapi(method, "accounts", headers: JsonSerializer.Serialize(new Dictionary<string, string> { [header] = value }));

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "override headers");
        AssertNoWebRequest();
    }

    [TestMethod]
    public void Post_WithoutEntitySetMetadata_FailsClosed()
    {
        A.CallTo(() => _orgService.Execute(A<RetrieveAllEntitiesRequest>._)).Returns(new RetrieveAllEntitiesResponse
        {
            Results = { ["EntityMetadata"] = Array.Empty<EntityMetadata>() }
        });

        var result = NewTool().execute_webapi("POST", "accounts", body: "{}");

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "verified Dataverse row CRUD");
        AssertNoWebRequest();
    }

    [TestMethod]
    [DataRow("PATCH", "ab_widgets(00000000-0000-0000-0000-000000000001)")]
    [DataRow("PUT", "accounts(accountnumber='41')")]
    [DataRow("DELETE", "accounts(00000000-0000-0000-0000-000000000001)")]
    public void VerifiedSingleRowRoutes_AreAllowed(string method, string url)
    {
        var tool = NewTool();
        if (method == "DELETE")
        {
            tool.AskUser = (_, _) => System.Threading.Tasks.Task.FromResult(new ModelContextProtocol.Protocol.ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmWebApiDelete"] = JsonDocument.Parse("true").RootElement
                }
            });
        }

        var result = tool.execute_webapi(method, url);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(method, Structured(result).GetProperty("method").GetString());
        A.CallTo(() => _webApi.ExecuteWebRequest(A<HttpMethod>.That.Matches(m => m.Method == method), url, A<string>._,
            A<Dictionary<string, List<string>>>._, A<string>._, A<System.Threading.CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    private void AssertNoWebRequest() =>
        A.CallTo(() => _webApi.ExecuteWebRequest(A<HttpMethod>._, A<string>._, A<string>._,
            A<Dictionary<string, List<string>>>._, A<string>._, A<System.Threading.CancellationToken>._))
            .MustNotHaveHappened();

    [TestMethod]
    public void Validation_BadMethodMissingUrlAbsoluteUrlAndBadHeaders()
    {
        var tool = NewTool();

        var badMethod = tool.execute_webapi("FETCH", "accounts");
        Assert.IsTrue(badMethod.IsError == true);
        StringAssert.Contains(badMethod.GetText(), "Invalid HTTP method");

        var noUrl = tool.execute_webapi("GET", "  ");
        Assert.IsTrue(noUrl.IsError == true);
        StringAssert.Contains(noUrl.GetText(), "url is required");

        var absolute = tool.execute_webapi("GET", "https://evil.example.com/accounts");
        Assert.IsTrue(absolute.IsError == true);
        StringAssert.Contains(absolute.GetText(), "relative Dataverse Web API path");

        var badHeaders = tool.execute_webapi("GET", "accounts", headers: "[1,2,3]");
        Assert.IsTrue(badHeaders.IsError == true);
        StringAssert.Contains(badHeaders.GetText(), "JSON object");
    }

    [TestMethod]
    public void Metadata_UsesRawPath()
    {
        // Best-effort: the org host is fake, so any outcome is acceptable as
        // long as the tool surfaces a result instead of crashing the harness.
        var result = NewTool().execute_webapi("GET", "$metadata");
        Assert.IsNotNull(result);
    }

    [TestMethod]
    [DataRow("OnExternalCreated", "{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.ab_externalorder\",\"ab_externalorderid\":\"00000000-0000-0000-0000-000000000001\",\"ab_name\":\"Order 1\"}}")]
    [DataRow("OnExternalUpdated", "{\"Target\":{\"@odata.type\":\"#Microsoft.Dynamics.CRM.ab_externalorder\",\"ab_externalorderid\":\"00000000-0000-0000-0000-000000000001\"}}")]
    [DataRow("OnExternalDeleted", "{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.ab_externalorder\",\"ab_externalorderid\":\"00000000-0000-0000-0000-000000000001\"}}")]
    [DataRow("Microsoft.Dynamics.CRM.OnExternalCreated", "{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.ab_externalorder\",\"ab_externalorderid\":\"00000000-0000-0000-0000-000000000001\"}}")]
    [DataRow("ab_externalorders/Microsoft.Dynamics.CRM.OnExternalCreated", "{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.ab_externalorder\",\"ab_externalorderid\":\"00000000-0000-0000-0000-000000000001\"}}")]
    [DataRow("ab_externalorders(00000000-0000-0000-0000-000000000001)/Microsoft.Dynamics.CRM.OnExternalUpdated", "{\"Target\":{\"ab_name\":\"Updated\"}}")]
    [DataRow("ab_externalorders(00000000-0000-0000-0000-000000000001)/Microsoft.Dynamics.CRM.OnExternalDeleted", "")]
    public void VirtualTableExternalEvents_AllowVerifiedVirtualTablePost(string url, string body)
    {
        var tool = NewTool();
        var result = tool.execute_webapi("POST", url, body);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual("POST", Structured(result).GetProperty("method").GetString());
        A.CallTo(() => _webApi.ExecuteWebRequest(HttpMethod.Post, url, A<string>._,
            A<Dictionary<string, List<string>>>._, A<string>._, A<System.Threading.CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [TestMethod]
    public void VirtualTableExternalEvents_DryRun_PreviewsWithoutExecuting()
    {
        const string body = "{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.ab_externalorder\",\"ab_externalorderid\":\"00000000-0000-0000-0000-000000000001\"}}";
        var result = NewTool(dryRun: true).execute_webapi("POST", "OnExternalCreated", body);

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Would execute POST OnExternalCreated");
        AssertNoWebRequest();
    }

    [TestMethod]
    [DataRow("PATCH", "OnExternalCreated", "{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.ab_externalorder\"}}", "requires HTTP POST")]
    [DataRow("DELETE", "ab_externalorders/Microsoft.Dynamics.CRM.OnExternalDeleted", "", "requires HTTP POST")]
    [DataRow("POST", "OnExternalCreated", "", "requires a JSON object body")]
    [DataRow("POST", "OnExternalCreated", "{not-json", "Invalid JSON")]
    [DataRow("POST", "OnExternalCreated", "{}", "requires a 'Target' JSON object")]
    [DataRow("POST", "OnExternalCreated", "{\"Target\":{}}", "@odata.type")]
    [DataRow("POST", "OnExternalCreated", "{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.account\"}}", "not a verified Virtual table")]
    [DataRow("POST", "accounts/Microsoft.Dynamics.CRM.OnExternalCreated", "{}", "not a verified Virtual table")]
    [DataRow("POST", "ab_externalorders/Microsoft.Dynamics.CRM.OnExternalUpdated", "{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.account\"}}", "does not match bound virtual table")]
    [DataRow("POST", "OnExternalBogus", "{\"Target\":{\"@odata.type\":\"Microsoft.Dynamics.CRM.ab_externalorder\"}}", "verified Dataverse row CRUD")]
    public void VirtualTableExternalEvents_RejectInvalidMethodPayloadOrNonVirtualTable(
        string method, string url, string body, string expectedError)
    {
        var result = NewTool().execute_webapi(method, url, body);

        Assert.IsTrue(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), expectedError);
        AssertNoWebRequest();
    }

    [TestMethod]
    public void VirtualTableExternalEvents_ExactReproJsonObjectAndAliases_PassAndNormalizeODataType()
    {
        string? capturedBody = null;
        A.CallTo(() => _webApi.ExecuteWebRequest(HttpMethod.Post, "OnExternalUpdated", A<string>._,
            A<Dictionary<string, List<string>>>._, A<string>._, A<System.Threading.CancellationToken>._))
            .Invokes(call => capturedBody = (string?)call.Arguments[2])
            .Returns(_response);

        // 1. Exact repro payload as JsonObject (through CoerceJsonNodeToString)
        var exactBodyNode = new JsonObject
        {
            ["Target"] = new JsonObject
            {
                ["@odata.type"] = "Microsoft.Dynamics.CRM.abiz_entra_application",
                ["abiz_entra_applicationid"] = "8b1fd46c-bed7-4bce-a42f-6c23eeb14180",
                ["abiz_account_enabled"] = true
            }
        };
        var exactRes = NewTool().execute_webapi("POST", "OnExternalUpdated", ExecuteWebApiTool.CoerceJsonNodeToString(exactBodyNode));
        Assert.IsFalse(exactRes.IsError == true, exactRes.GetText());
        StringAssert.Contains(capturedBody!, "\"@odata.type\":\"Microsoft.Dynamics.CRM.abiz_entra_application\"");

        // 2. Case-insensitive @OData.type and odata_type alias are normalized to canonical @odata.type
        foreach (var typeKey in new[] { "@OData.type", "odata_type", "odata.type" })
        {
            capturedBody = null;
            var aliasBody = "{\"Target\":{\"" + typeKey + "\":\"microsoft.dynamics.crm.abiz_entra_application\",\"abiz_entra_applicationid\":\"8b1fd46c-bed7-4bce-a42f-6c23eeb14180\"}}";
            var res = NewTool().execute_webapi("POST", "OnExternalUpdated", aliasBody);
            Assert.IsFalse(res.IsError == true, res.GetText());
            StringAssert.Contains(capturedBody!, "\"@odata.type\":\"Microsoft.Dynamics.CRM.abiz_entra_application\"");
            Assert.IsFalse(capturedBody!.Contains($"\"{typeKey}\"", StringComparison.Ordinal));
        }

        // 3. Fallback when an MCP client strips '@odata.type' but PrimaryIdAttribute is present
        capturedBody = null;
        const string strippedBody = """{"Target":{"abiz_entra_applicationid":"8b1fd46c-bed7-4bce-a42f-6c23eeb14180","abiz_account_enabled":true}}""";
        var inferredRes = NewTool().execute_webapi("POST", "OnExternalUpdated", strippedBody);
        Assert.IsFalse(inferredRes.IsError == true, inferredRes.GetText());
        AssertODataTypeIsFirstProperty(capturedBody!, "Microsoft.Dynamics.CRM.abiz_entra_application");
    }

    [TestMethod]
    public void VirtualTableExternalEvents_CollectionBound_AlwaysSerializesODataTypeFirstInTarget()
    {
        string? capturedBody = null;
        const string boundUrl = "abiz_entra_applications/Microsoft.Dynamics.CRM.OnExternalUpdated";
        A.CallTo(() => _webApi.ExecuteWebRequest(HttpMethod.Post, boundUrl, A<string>._,
            A<Dictionary<string, List<string>>>._, A<string>._, A<System.Threading.CancellationToken>._))
            .Invokes(call => capturedBody = (string?)call.Arguments[2])
            .Returns(_response);

        // 1. @odata.type sent AFTER structural properties is moved to first property verbatim
        const string lateTypeBody = """{"Target":{"abiz_account_enabled":true,"abiz_entra_applicationid":"8b1fd46c-bed7-4bce-a42f-6c23eeb14180","@odata.type":"Microsoft.Dynamics.CRM.abiz_entra_application"}}""";
        var res1 = NewTool().execute_webapi("POST", boundUrl, lateTypeBody);
        Assert.IsFalse(res1.IsError == true, res1.GetText());
        AssertODataTypeIsFirstProperty(capturedBody!, "Microsoft.Dynamics.CRM.abiz_entra_application");

        // 2. @odata.type omitted on collection-bound call is injected as first property from bound table
        capturedBody = null;
        const string missingTypeBody = """{"Target":{"abiz_entra_applicationid":"8b1fd46c-bed7-4bce-a42f-6c23eeb14180","abiz_account_enabled":true}}""";
        var res2 = NewTool().execute_webapi("POST", boundUrl, missingTypeBody);
        Assert.IsFalse(res2.IsError == true, res2.GetText());
        AssertODataTypeIsFirstProperty(capturedBody!, "Microsoft.Dynamics.CRM.abiz_entra_application");
    }

    private static void AssertODataTypeIsFirstProperty(string jsonBody, string expectedType)
    {
        using var doc = JsonDocument.Parse(jsonBody);
        var props = doc.RootElement.GetProperty("Target").EnumerateObject().ToList();
        Assert.IsTrue(props.Count >= 1, jsonBody);
        Assert.AreEqual("@odata.type", props[0].Name, $"Expected @odata.type first in Target, got: {jsonBody}");
        Assert.AreEqual(expectedType, props[0].Value.GetString(), jsonBody);
    }

    private static EntityMetadata MakeVirtualEntity(string logicalName, string entitySetName, string primaryIdAttribute)
    {
        var meta = new EntityMetadata
        {
            LogicalName = logicalName,
            EntitySetName = entitySetName,
            TableType = "Virtual",
            DataProviderId = Guid.NewGuid()
        };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(meta, primaryIdAttribute);
        return meta;
    }
}
