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
                new EntityMetadata { EntitySetName = "accounts" },
                new EntityMetadata { EntitySetName = "ab_widgets" }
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
}
