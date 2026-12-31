#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;

[TestClass, DoNotParallelize]
public sealed class McpResultAuditTests
{
    public TestContext TestContext { get; set; } = null!;
    private const string Id = "de000000-0000-0000-0000-000000000007";
    private const string Sql = "SELECT TOP 20 name, revenue FROM account";

    // Fixed business data. Invoke the real routers and serializers in both modes.
    private sealed class AccountsApi : IWebApiExecutor
    {
        public string CurrentAccessToken => "fixture";
        public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string? body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null, CancellationToken cancellationToken = default)
        {
            var rows = Enumerable.Range(1, 20).Select(i => new Dictionary<string, object>
            {
                ["@odata.etag"] = $"W/\"{10000 + i}\"",
                ["name"] = $"Account {i}",
                ["revenue"] = 1000 + i,
                ["revenue@OData.Community.Display.V1.FormattedValue"] = $"USD {1000 + i}.00"
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { value = rows }))
            });
        }

        public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string? body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class Resolver(FakeSdkClient fake) : IMcpConnectionResolver
    {
        public string StartupEnvId => "sample";
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) =>
            Task.FromResult(new ConnectionBundle(StartupEnvId, fake.Client, false, null!, fake.Client, fake.Client,
                null!, new AccountsApi(), new MetadataService(fake.Client)));
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }

    private static FakeSdkClient Sample()
    {
        var fields = Enumerable.Range(1, 24).Select(i => $"new_field{i:D2}").ToArray();
        var account = TestMetadata.Entity("account", "Account", fields.Select(key => TestMetadata.String(key, key)).ToArray());
        var view = new Entity("savedquery", Guid.Parse(Id))
        {
            ["savedqueryid"] = Guid.Parse(Id), ["name"] = "Account overview", ["returnedtypecode"] = "account",
            ["fetchxml"] = "<fetch><entity name='account'>" + string.Concat(fields.Select(f => $"<attribute name='{f}'/>")) + "</entity></fetch>",
            ["layoutxml"] = "<grid name='resultset'><row name='result' id='accountid'>" +
                string.Concat(fields.Select(f => $"<cell name='{f}' width='120'/>")) + "</row></grid>",
            ["layoutjson"] = JsonSerializer.Serialize(fields.Select(f => new { name = f, width = 120 })),
            ["conditionalformatting"] = "{}"
        };
        var form = new Entity("systemform", Guid.Parse(Id))
        {
            ["formid"] = Guid.Parse(Id), ["name"] = "Account main", ["type"] = new OptionSetValue(2),
            ["objecttypecode"] = "account", ["version"] = 7,
            ["formxml"] = "<form><tabs><tab><columns><column><sections><section><rows>" +
                string.Concat(fields.Select(f => $"<row><cell><control id='{f}' datafieldname='{f}'/></cell></row>")) +
                "</rows></section></sections></column></columns></tab></tabs></form>"
        };
        var steps = Enumerable.Range(1, 12).Select(i => new Entity("sdkmessageprocessingstep",
            Guid.Parse($"de000000-0000-0000-0000-{i:D12}")) { ["name"] = $"Update account {i}",
            ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account") }).ToList();
        return new FakeSdkClient
        {
            MirrorDraftReads = true,
            OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { account } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = account } },
                Microsoft.Crm.Sdk.Messages.RetrieveUnpublishedRequest => new Microsoft.Crm.Sdk.Messages.RetrieveUnpublishedResponse { Results = { ["Entity"] = form } },
                _ => throw new InvalidOperationException(req.RequestName)
            },
            OnRetrieve = (table, _, _) => table == "systemform" ? form : view,
            OnRetrieveMultiple = q => ((Microsoft.Xrm.Sdk.Query.QueryExpression)q).EntityName switch
            {
                "sdkmessageprocessingstep" => new EntityCollection(steps),
                "savedquery" => new EntityCollection([view]),
                "systemform" => new EntityCollection([form]),
                _ => new EntityCollection()
            }
        };
    }

    [TestMethod]
    public async Task ExportResultSamples()
    {
        using var fake = Sample();
        var resolver = new Resolver(fake);
        var samples = new Dictionary<string, CallToolResult>();
        async Task<JsonElement> Record(string key, Task<CallToolResult> call)
        {
            var result = await call;
            Assert.IsFalse(result.IsError == true, key + ": " + JsonSerializer.Serialize(result));
            samples.Add(key, result);
            return result.StructuredContent!.Value;
        }

        var query = new QueryDataTool(resolver);
        var metadata = new InspectMetadataTool(resolver);
        var ui = new ManageUiTool(resolver);
        var diagnostics = new InspectDiagnosticsTool(resolver);
        var sql = await Record("sql", query.InvokeAsync(mode: "sql", query: Sql));
        var table = await Record("table", metadata.InvokeAsync(name: "account"));
        var form = await Record("form", ui.InvokeAsync(resource: "form", action: "detail", entity_name: "account", id: Id));
        var view = await Record("view", ui.InvokeAsync(resource: "view", action: "detail", entity_name: "account", id: Id));
        var options = new JsonObject { ["checks"] = new JsonArray("plugin_filtering") };
        var health = await Record("health", diagnostics.InvokeAsync(resource: "health_check", options: options));
        Assert.AreEqual(20, sql.GetProperty("rows").GetArrayLength());
        Assert.AreEqual(24, table.GetProperty("table").GetProperty("attributes").GetArrayLength());
        Assert.IsTrue(form.TryGetProperty("formXml", out _));
        Assert.IsTrue(view.TryGetProperty("layoutXml", out _));
        Assert.AreEqual(12, health.GetProperty("findings").GetArrayLength());

        var raw = await Record("sql/small", query.InvokeAsync(mode: "sql", query: Sql, detail_level: "compact"));
        var rows = raw.GetProperty("rows");
        Assert.AreEqual(20, rows.GetArrayLength());
        for (int i = 0; i < rows.GetArrayLength(); ++i)
        {
            Assert.AreEqual($"Account {i + 1}", rows[i].GetProperty("name").GetString());
            Assert.AreEqual(1001 + i, rows[i].GetProperty("revenue").GetInt32());
            Assert.IsFalse(rows[i].TryGetProperty("@odata.etag", out _));
        }
        var selected = await Record("table/small", metadata.InvokeAsync(name: "account", filter: "new_field07"));
        var attribute = selected.GetProperty("table").GetProperty("attributes").EnumerateArray().Single();
        Assert.AreEqual("new_field07", attribute.GetProperty("logicalName").GetString());
        Assert.AreEqual("String", attribute.GetProperty("type").GetString());

        var basic = await Record("form/small", ui.InvokeAsync(resource: "form", action: "detail", entity_name: "account",
            id: Id, payload: new JsonObject { ["include_formxml"] = false }));
        Assert.AreEqual(form.GetProperty("version").GetInt32(), basic.GetProperty("version").GetInt32());
        Assert.IsFalse(basic.TryGetProperty("formXml", out _));

        var columns = await Record("view/small", ui.InvokeAsync(resource: "view", action: "detail", entity_name: "account",
            id: Id, payload: new JsonObject { ["include_view_definition"] = false }));
        Assert.AreEqual(24, columns.GetProperty("columns").GetArrayLength());
        Assert.IsTrue(JsonElement.DeepEquals(view.GetProperty("columns"), columns.GetProperty("columns")));
        foreach (var key in new[] { "fetchXml", "layoutXml", "conditionalFormatting" })
        {
            Assert.IsTrue(view.TryGetProperty(key, out _), key);
            Assert.IsFalse(columns.TryGetProperty(key, out _), key);
        }
        Assert.IsFalse(view.TryGetProperty("layoutJson", out _), "default view detail omits layoutJson when layoutXml is present");
        Assert.IsFalse(columns.TryGetProperty("layoutJson", out _));
        Assert.IsFalse(columns.GetProperty("summary").GetString()!.Contains("xml in structuredContent"));

        options["include_findings"] = false;
        var counts = await Record("health/small", diagnostics.InvokeAsync(resource: "health_check", options: options));
        Assert.IsTrue(JsonElement.DeepEquals(health.GetProperty("counts"), counts.GetProperty("counts")));
        Assert.AreEqual("warnings", counts.GetProperty("healthStatus").GetString());
        Assert.AreEqual(JsonValueKind.Null, counts.GetProperty("findings").ValueKind);
        Assert.AreEqual(12, counts.GetProperty("counts").GetProperty("warnings").GetInt32());

        var path = Path.Combine(TestContext.ResultsDirectory!, "mcp-result-samples.json");
        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(samples), TestContext.CancellationToken);
        TestContext.AddResultFile(path);
    }

    [TestMethod]
    public async Task CountsOnly_PreservesSkippedChecksAndUnfilteredCounts()
    {
        using var fake = Sample();
        var diagnostics = new InspectDiagnosticsTool(new Resolver(fake));
        var options = new JsonObject
        {
            ["checks"] = new JsonArray("plugin_filtering", "missing_dependencies"),
            ["severity_filter"] = "error",
            ["include_findings"] = false
        };
        var result = await diagnostics.InvokeAsync(resource: "health_check", options: options);
        Assert.IsFalse(result.IsError == true);
        var data = result.StructuredContent!.Value;
        Assert.AreEqual(12, data.GetProperty("counts").GetProperty("warnings").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, data.GetProperty("findings").ValueKind);
        StringAssert.Contains(data.GetProperty("skipped")[0].GetString()!, "missing_dependencies");
        options["include_findings"] = true;
        var details = await diagnostics.InvokeAsync(resource: "health_check", options: options);
        Assert.AreEqual(0, details.StructuredContent!.Value.GetProperty("findings").GetArrayLength());
        Assert.IsTrue(JsonElement.DeepEquals(data.GetProperty("counts"), details.StructuredContent.Value.GetProperty("counts")));
    }

    [TestMethod]
    public async Task ViewDefinition_SingleMatchListKeepsColumnSummary()
    {
        using var fake = Sample();
        var ui = new ManageUiTool(new Resolver(fake));
        var result = await ui.InvokeAsync(resource: "view", action: "list", entity_name: "account",
            name: "Account overview", payload: new JsonObject { ["include_view_definition"] = false });
        Assert.IsFalse(result.IsError == true);
        var data = result.StructuredContent!.Value;
        Assert.AreEqual("detail", data.GetProperty("action").GetString());
        Assert.IsFalse(data.TryGetProperty("layoutXml", out _));
        Assert.AreEqual(24, data.GetProperty("columns").GetArrayLength());
    }

    [TestMethod]
    public async Task ResultSwitches_RejectContradictionsAndInvalidTypes()
    {
        using var fake = Sample();
        var resolver = new Resolver(fake);
        var ui = new ManageUiTool(resolver);
        var options = new JsonObject { ["include_view_definition"] = false, ["include_layoutjson"] = true };
        var conflict = await ui.InvokeAsync(resource: "view", action: "detail", entity_name: "account", id: Id, payload: options);
        Assert.IsTrue(conflict.IsError == true);
        StringAssert.Contains(((TextContentBlock)conflict.Content.Single()).Text, "include_layoutjson=true requires");
        options.Remove("include_layoutjson");
        var mutation = await ui.InvokeAsync(resource: "view", action: "update", entity_name: "account", id: Id, payload: options);
        Assert.IsTrue(mutation.IsError == true);
        StringAssert.Contains(((TextContentBlock)mutation.Content.Single()).Text, "include_view_definition");
        options["include_view_definition"] = 0;
        var invalid = await ui.InvokeAsync(resource: "view", action: "detail", entity_name: "account", id: Id, payload: options);
        Assert.IsTrue(invalid.IsError == true);
        var diagnostics = new InspectDiagnosticsTool(resolver);
        var bad = await diagnostics.InvokeAsync(resource: "health_check", options: new JsonObject { ["include_findings"] = 0 });
        Assert.IsTrue(bad.IsError == true);
        StringAssert.Contains(((TextContentBlock)bad.Content.Single()).Text, "include_findings");
    }
}
