using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Infrastructure;

[TestClass]
public sealed class WaveCTokenOptimizationTests
{
    private readonly List<string> _tempDirs = new();

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var dir in _tempDirs)
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private string CreateTempWorkspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "devkit-wavec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    [TestMethod]
    public void ExecuteWebApi_LargeJsonResponse_OffloadsPrettyJsonToFileAndReturnsPreview()
    {
        var bigJson = "{\"value\":[" + string.Join(",", Enumerable.Range(1, 200).Select(i => $"{{\"accountid\":\"{Guid.NewGuid()}\",\"name\":\"Account {i} {new string('x', 80)}\"}}")) + "]}";
        Assert.IsGreaterThan(ExecuteWebApiTool.OffloadCharThreshold, bigJson.Length);

        var workspace = CreateTempWorkspace();
        var webApi = new StubWebApiExecutor(bigJson);
        var tool = new ExecuteWebApiTool(webApi, new McpDryRunOptions(), new McpExecutionContext(false), new StubConnectionInfo())
        {
            WorkspaceFolder = workspace,
            EnvironmentLabel = "test"
        };

        var result = tool.execute_webapi(method: "GET", url: "accounts");
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());

        var sc = result.StructuredContent!.Value;
        var filePath = sc.GetProperty("filePath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(filePath));
        Assert.IsTrue(File.Exists(filePath));
        Assert.IsTrue(sc.GetProperty("truncated").GetBoolean());
        Assert.AreEqual(ExecuteWebApiTool.OffloadPreviewChars, sc.GetProperty("responseBody").GetString()!.Length);
        StringAssert.Contains(sc.GetProperty("hint").GetString()!, filePath);

        using var doc = JsonDocument.Parse(File.ReadAllText(filePath!));
        Assert.AreEqual(200, doc.RootElement.GetProperty("value").GetArrayLength());
    }

    [TestMethod]
    public void QueryExportHelper_TakeByteCappedPreview_CapsLargeRowsUnderBudget()
    {
        // 20 rows x 2 KB = 40 KB — must cap well below 20 rows while keeping >= 1 row
        var rows = Enumerable.Range(1, 20)
            .Select(i => new Dictionary<string, string>
            {
                ["name"] = $"Row {i}",
                ["memo"] = new string('M', 2000)
            })
            .ToList();

        var preview = QueryExportHelper.TakeByteCappedPreview(rows, maxRows: 20, maxBytes: 8 * 1024);
        Assert.IsGreaterThanOrEqualTo(1, preview.Count);
        Assert.IsLessThan(6, preview.Count, $"Expected <6 rows for 2KB rows under 8KB budget, got {preview.Count}");
        Assert.IsLessThanOrEqualTo(8 * 1024, QueryExportHelper.EstimateUtf8Bytes(preview));
    }

    [TestMethod]
    public void GetSystemJobs_ListMode_CapsLongFriendlyMessage()
    {
        var job = new Entity("asyncoperation", Guid.NewGuid())
        {
            ["name"] = "Big Failed Job",
            ["friendlymessage"] = new string('E', 1500),
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(31)
        };
        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { job })
        };

        var tool = new GetSystemJobsTool(fake.Client);
        var result = tool.get_system_jobs(status: "failed");
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());

        var friendly = result.StructuredContent!.Value.GetProperty("jobs")[0].GetProperty("friendlyMessage").GetString()!;
        StringAssert.Contains(friendly, "truncated");
        Assert.IsLessThan(400, friendly.Length);
    }

    private sealed class StubWebApiExecutor : IWebApiExecutor
    {
        private readonly string _body;
        public StubWebApiExecutor(string body) => _body = body;
        public string CurrentAccessToken => "fake";
        public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string body, Dictionary<string, List<string>> customHeaders, string contentType = null, CancellationToken cancellationToken = default) =>
            new(HttpStatusCode.OK) { Content = new StringContent(_body, Encoding.UTF8, "application/json") };
        public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string body, Dictionary<string, List<string>> customHeaders, string contentType = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));
    }

    private sealed class StubConnectionInfo : IMcpConnectionInfo
    {
        public string ConnectedOrgFriendlyName => "Test";
        public string ConnectedOrgUniqueName => "test";
        public Version ConnectedOrgVersion => new(9, 2, 0, 0);
        public Uri ConnectedOrgUri => new("https://example.crm.dynamics.com");
        public Uri ConnectedOrgUriActual => new("https://example.crm.dynamics.com");
        public string ActiveAuthenticationType => "ClientSecret";
        public Guid? CallerId => null;
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "env-test";
    }
}
