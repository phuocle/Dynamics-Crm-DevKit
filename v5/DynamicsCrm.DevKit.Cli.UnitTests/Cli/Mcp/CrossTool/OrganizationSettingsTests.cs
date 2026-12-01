#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class OrganizationSettingsTests
{
    [TestMethod]
    public async Task ListReadsOnlyKnownColumnsAndReturnsTypedSettings()
    {
        using var probe = new Probe();
        var list = Result(await probe.Tool.InvokeAsync(resource: "ORG_SETTING"), "success");
        Assert.AreEqual(probe.OrganizationId, list.GetProperty("organizationId").GetGuid());
        Assert.AreEqual("sandbox", list.GetProperty("env").GetString());
        var settings = list.GetProperty("settings").EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!);
        Assert.IsFalse(settings["is_audit_enabled"].GetProperty("value").GetBoolean());
        Assert.IsTrue(settings["quick_find_record_limit_enabled"].GetProperty("value").GetBoolean());
        Assert.AreEqual("is_audit_enabled", settings["is_user_access_audit_enabled"].GetProperty("requiresEnabled").GetString());
        Assert.AreEqual(5_242_880, settings["max_upload_file_size_bytes"].GetProperty("value").GetInt32());
        Assert.AreEqual("bytes", settings["max_upload_file_size_bytes"].GetProperty("unit").GetString());
        Assert.AreEqual(131_072_000, settings["max_upload_file_size_bytes"].GetProperty("max").GetInt32());
        Assert.AreEqual("off", settings["plugin_trace_log"].GetProperty("value").GetString());
        CollectionAssert.AreEqual(new[] { "off", "exception", "all" }, settings["plugin_trace_log"]
            .GetProperty("allowedValues").EnumerateArray().Select(item => item.GetString()).ToArray());
        CollectionAssert.AreEquivalent(new[] { "isauditenabled", "isuseraccessauditenabled", "quickfindrecordlimitenabled",
            "isautosaveenabled", "modernadvancedfindfiltering", "allowusershidingsystemviews", "isduplicatedetectionenabled",
            "isduplicatedetectionenabledforonlinecreateupdate", "maxrecordsforexporttoexcel",
            "plugintracelogsetting", "maxuploadfilesize" }, probe.ReadColumns.Single());
        Assert.IsTrue(settings["form_fill_assistance"].GetProperty("detailRequired").GetBoolean());
        Assert.HasCount(0, probe.Updates);
        Assert.AreEqual(0, probe.RoleReads);
    }

    [TestMethod]
    public async Task DetailReadsOneColumnAndSurfacesUnknownChoiceAsNull()
    {
        using var probe = new Probe();
        probe.Values["plugintracelogsetting"] = new OptionSetValue(13);
        var result = Result(await probe.Tool.InvokeAsync(resource: "org_setting", action: "detail", target: " PLUGIN_TRACE_LOG "), "success");
        var items = result.GetProperty("settings").EnumerateArray().ToArray();
        Assert.HasCount(1, items);
        Assert.AreEqual("plugin_trace_log", items[0].GetProperty("name").GetString());
        Assert.AreEqual(JsonValueKind.Null, items[0].GetProperty("value").ValueKind);
        CollectionAssert.AreEqual(new[] { "plugintracelogsetting" }, probe.ReadColumns.Single());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DefaultPreviewAndServerDryRunShowBothValuesWithoutWriting(bool serverDryRun)
    {
        using var probe = new Probe(serverDryRun);
        var output = Result(await probe.Set("is_audit_enabled", "true", serverDryRun ? false : null), "not_executed");
        Assert.IsFalse(output.GetProperty("previousValue").GetBoolean());
        Assert.IsTrue(output.GetProperty("requestedValue").GetBoolean());
        Assert.IsFalse(output.GetProperty("currentValue").GetBoolean());
        StringAssert.Contains(output.GetProperty("summary").GetString(), "from false to true");
        Assert.HasCount(0, probe.Updates);
        Assert.AreEqual(0, probe.RoleReads);
    }

    [TestMethod]
    [DataRow("is_audit_enabled", "true", "isauditenabled", true)]
    [DataRow("is_audit_enabled", "false", "isauditenabled", false)]
    [DataRow("quick_find_record_limit_enabled", "false", "quickfindrecordlimitenabled", false)]
    [DataRow("is_user_access_audit_enabled", "true", "isuseraccessauditenabled", true)]
    [DataRow("plugin_trace_log", "\"exception\"", "plugintracelogsetting", 1)]
    [DataRow("plugin_trace_log", "\"ALL\"", "plugintracelogsetting", 2)]
    [DataRow("plugin_trace_log", "\"off\"", "plugintracelogsetting", 0)]
    [DataRow("max_upload_file_size_bytes", "131072000", "maxuploadfilesize", 131072000)]
    [DataRow("is_auto_save_enabled", "true", "isautosaveenabled", true)]
    [DataRow("modern_advanced_find_enabled", "true", "modernadvancedfindfiltering", true)]
    [DataRow("allow_users_hiding_system_views", "true", "allowusershidingsystemviews", true)]
    [DataRow("is_duplicate_detection_enabled", "true", "isduplicatedetectionenabled", true)]
    [DataRow("duplicate_detection_on_create_update", "true", "isduplicatedetectionenabledforonlinecreateupdate", true)]
    [DataRow("max_records_for_export_to_excel", "0", "maxrecordsforexporttoexcel", 0)]
    [DataRow("max_records_for_export_to_excel", "2147483647", "maxrecordsforexporttoexcel", 2147483647)]
    public async Task ApplyingChangesOneColumnAndVerifiesItsReadback(string key, string value, string column, object expected)
    {
        using var probe = new Probe();
        if (key == "is_user_access_audit_enabled")
            probe.Values["isauditenabled"] = true;
        if (key == "duplicate_detection_on_create_update")
            probe.Values["isduplicatedetectionenabled"] = true;
        if (key == "is_audit_enabled" && value == "false")
            probe.Values[column] = true;
        if (key == "plugin_trace_log" && value == "\"off\"")
            probe.Values[column] = new OptionSetValue(2);
        var result = Result(await probe.Set(key, value, false), "updated");
        var change = probe.Updates.Single();
        Assert.AreEqual(probe.OrganizationId, change.Id);
        Assert.AreEqual("organization", change.LogicalName);
        Assert.HasCount(1, change.Attributes);
        var written = change[column] is OptionSetValue option ? option.Value : change[column];
        Assert.AreEqual(expected, written);
        Assert.AreEqual(2, probe.ReadColumns.Count);
        Assert.AreEqual(1, probe.RoleReads);
        Assert.AreEqual(result.GetProperty("requestedValue").ToString(), result.GetProperty("currentValue").ToString());
        Result(await probe.Set(key, value, false), "no_changes");
        Assert.HasCount(1, probe.Updates);
    }

    [TestMethod]
    [DataRow("is_audit_enabled", "\"true\"")]
    [DataRow("is_audit_enabled", "null")]
    [DataRow("is_audit_enabled", "1")]
    [DataRow("plugin_trace_log", "true")]
    [DataRow("plugin_trace_log", "\"on\"")]
    [DataRow("max_upload_file_size_bytes", "0")]
    [DataRow("max_upload_file_size_bytes", "131072001")]
    [DataRow("max_upload_file_size_bytes", "3.5")]
    [DataRow("max_upload_file_size_bytes", "\"5242880\"")]
    [DataRow("max_records_for_export_to_excel", "-1")]
    [DataRow("max_records_for_export_to_excel", "2147483648")]
    [DataRow("max_records_for_export_to_excel", "2.5")]
    [DataRow("is_auto_save_enabled", "\"true\"")]
    [DataRow("orgdborgsettings", "\"ignored\"")]
    public async Task InvalidValuesAndUnlistedColumnsCannotReachDataverse(string key, string value)
    {
        using var probe = new Probe();
        Assert.IsTrue((await probe.Set(key, value, false)).IsError);
        Assert.AreEqual(0, probe.IdentityReads);
        Assert.HasCount(0, probe.ReadColumns);
        Assert.HasCount(0, probe.Updates);
    }

    [TestMethod]
    public async Task UserAccessAuditRequiresOrgAuditOnlyWhenEnabling()
    {
        using var probe = new Probe();
        Result(await probe.Set("is_user_access_audit_enabled", "true", false), "prerequisite_disabled", error: true);
        CollectionAssert.AreEquivalent(new[] { "isauditenabled", "isuseraccessauditenabled" }, probe.ReadColumns.Single());
        Assert.HasCount(0, probe.Updates);
        probe.Values["isuseraccessauditenabled"] = true;
        Result(await probe.Set("is_user_access_audit_enabled", "false", false), "updated");
        Assert.AreEqual(false, probe.Values["isuseraccessauditenabled"]);
        Assert.AreEqual(false, probe.Values["isauditenabled"]);
    }

    [TestMethod]
    public async Task LiveUpdateRequiresSystemAdministrator()
    {
        using var probe = new Probe { IsAdministrator = false };
        var result = await probe.Set("is_audit_enabled", "true", false);
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.StructuredContent!.Value.GetProperty("error").GetString(), "System Administrator");
        Assert.HasCount(0, probe.Updates);
    }

    [TestMethod]
    public async Task OnlineDuplicateDetectionRequiresGlobalSwitchWhenEnabling()
    {
        using var probe = new Probe();
        Result(await probe.Set("duplicate_detection_on_create_update", "true", false), "prerequisite_disabled", error: true);
        Assert.HasCount(0, probe.Updates);
        probe.Values["isduplicatedetectionenabledforonlinecreateupdate"] = true;
        Result(await probe.Set("duplicate_detection_on_create_update", "false", false), "updated");
    }

    [TestMethod]
    [DataRow(false, "updated_readback_mismatch")]
    [DataRow(true, "updated_readback_failed")]
    public async Task UpdateNotVerifiedReturnsPartialResult(bool failReadback, string status)
    {
        using var probe = new Probe { IgnoreUpdate = true, FailReadback = failReadback };
        var result = Result(await probe.Set("is_audit_enabled", "true", false), status, error: true);
        Assert.HasCount(1, probe.Updates);
        Assert.IsFalse(result.GetProperty("previousValue").GetBoolean());
        Assert.IsTrue(result.GetProperty("requestedValue").GetBoolean());
        if (!failReadback)
            Assert.IsFalse(result.GetProperty("currentValue").GetBoolean());
    }

    [TestMethod]
    public async Task RouterRejectsUnknownActionAndPayloadWithoutPublishing()
    {
        using var probe = new Probe();
        var result = await probe.Tool.InvokeAsync(resource: "org_setting", action: "publish");
        Assert.IsTrue(result.IsError);
        result = await probe.Tool.InvokeAsync(resource: "org_setting", action: "detail", target: "is_audit_enabled",
            payload: new JsonObject { ["value"] = true });
        Assert.IsTrue(result.IsError);
        result = await probe.Tool.InvokeAsync(resource: "org_setting", action: "set", target: "is_audit_enabled",
            payload: new JsonObject { ["value"] = true, ["dry_run"] = "false" });
        Assert.IsTrue(result.IsError);
        Assert.AreEqual(0, probe.IdentityReads);
        Assert.HasCount(0, probe.Updates);
    }

    private static JsonElement Result(CallToolResult result, string status, bool error = false)
    {
        Assert.AreEqual(error, result.IsError == true);
        var payload = result.StructuredContent!.Value;
        if (payload.TryGetProperty("details", out var details))
            payload = details;
        Assert.AreEqual(status, payload.GetProperty("status").GetString());
        return payload;
    }

    private sealed class Probe : IDisposable
    {
        private readonly FakeSdkClient _fake = new();
        public Guid OrganizationId { get; } = Guid.NewGuid();
        public ManageAdminTool Tool { get; }
        public bool IsAdministrator { get; init; } = true;
        public bool IgnoreUpdate { get; init; }
        public bool FailReadback { get; init; }
        public int RoleReads { get; private set; }
        public int IdentityReads { get; private set; }
        public List<Entity> Updates { get; } = [];
        public List<string[]> ReadColumns { get; } = [];
        public Dictionary<string, object> Values { get; } = new()
        {
            ["isauditenabled"] = false,
            ["isuseraccessauditenabled"] = false,
            ["quickfindrecordlimitenabled"] = true,
            ["isautosaveenabled"] = false,
            ["modernadvancedfindfiltering"] = false,
            ["allowusershidingsystemviews"] = false,
            ["isduplicatedetectionenabled"] = false,
            ["isduplicatedetectionenabledforonlinecreateupdate"] = false,
            ["maxrecordsforexporttoexcel"] = 100000,
            ["plugintracelogsetting"] = new OptionSetValue(0),
            ["maxuploadfilesize"] = 5_242_880,
            ["name"] = "Test only"
        };

        public Probe(bool dryRun = false)
        {
            var connection = new ConnectionBundle("sandbox", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
                null!, null!, null!);
            Tool = new ManageAdminTool(new Resolver(connection));
            _fake.OnExecute = request =>
            {
                Assert.IsInstanceOfType<WhoAmIRequest>(request);
                IdentityReads++;
                return new WhoAmIResponse { Results = { ["OrganizationId"] = OrganizationId, ["UserId"] = Guid.NewGuid() } };
            };
            _fake.OnRetrieveMultiple = query =>
            {
                Assert.IsInstanceOfType<FetchExpression>(query);
                RoleReads++;
                return new EntityCollection([new Entity("role") { ["name"] = IsAdministrator ? "System Administrator" : "Basic User" }]);
            };
            _fake.OnRetrieve = (entity, id, columns) =>
            {
                Assert.AreEqual("organization", entity);
                Assert.AreEqual(OrganizationId, id);
                if (FailReadback && Updates.Count != 0)
                    throw new InvalidOperationException("Simulated readback failure.");
                ReadColumns.Add(columns.Columns.ToArray());
                var result = new Entity(entity, id);
                foreach (var name in columns.Columns)
                    if (Values.TryGetValue(name, out var value))
                        result[name] = value;
                return result;
            };
            _fake.OnUpdate = record =>
            {
                Updates.Add(record);
                if (!IgnoreUpdate)
                    foreach (var attribute in record.Attributes)
                        Values[attribute.Key] = attribute.Value;
            };
        }

        public Task<CallToolResult> Set(string name, string value, bool? dryRun)
        {
            var payload = new JsonObject { ["value"] = JsonNode.Parse(value) };
            if (dryRun.HasValue)
                payload["dry_run"] = dryRun.Value;
            return Tool.InvokeAsync(resource: "org_setting", action: "set", target: name, payload: payload);
        }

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
