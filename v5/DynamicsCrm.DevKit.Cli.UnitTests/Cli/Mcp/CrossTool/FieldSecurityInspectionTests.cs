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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class FieldSecurityInspectionTests
{
    [TestMethod]
    public async Task ListWorksWithServerDryRunAndPagesProfiles()
    {
        using var probe = new Probe();
        var pages = 0;
        probe.Fake.OnRetrieveMultiple = query =>
        {
            var request = (QueryExpression)query;
            Assert.AreEqual("fieldsecurityprofile", request.EntityName);
            Assert.AreEqual(++pages, request.PageInfo.PageNumber);
            if (pages == 2) Assert.AreEqual("cookie", request.PageInfo.PagingCookie);
            return new EntityCollection([probe.Profile]) { MoreRecords = pages == 1, PagingCookie = "cookie" };
        };
        var result = Result(await probe.Tool.InvokeAsync(resource: " FIELD_SECURITY "));
        Assert.AreEqual(2, result.GetProperty("totalCount").GetInt32());
        Assert.AreEqual("sandbox", result.GetProperty("env").GetString());
        Assert.IsTrue(result.GetProperty("profiles")[0].GetProperty("isManaged").GetBoolean());
    }

    [TestMethod]
    public async Task DetailPagesAllChildrenAndScopesMembershipToProfile()
    {
        using var probe = new Probe();
        var counts = new Dictionary<string, int>();
        probe.Fake.OnRetrieveMultiple = query =>
        {
            var request = (QueryExpression)query;
            var table = request.EntityName;
            counts.TryGetValue(table, out var seen);
            counts[table] = ++seen;
            Assert.AreEqual(seen, request.PageInfo.PageNumber);
            Assert.AreEqual(5000, request.PageInfo.Count);
            Assert.AreEqual(OrderType.Ascending, request.Orders.Single().OrderType);
            Assert.IsFalse(request.ColumnSet.AllColumns);
            if (seen == 2) Assert.AreEqual("cookie-" + table, request.PageInfo.PagingCookie);
            var scope = table is "systemuser" or "team"
                ? request.LinkEntities.Single().LinkCriteria : request.Criteria;
            var filter = scope.Conditions.Single();
            Assert.AreEqual("fieldsecurityprofileid", filter.AttributeName);
            Assert.AreEqual(probe.Profile.Id, filter.Values.Single());
            if (table == "fieldsecurityprofile") return new EntityCollection([probe.Profile]);
            Entity row;
            if (table == "fieldpermission")
                row = new Entity(table, Guid.NewGuid())
                {
                    ["entityname"] = "account", ["attributelogicalname"] = "new_secret",
                    ["canread"] = new OptionSetValue(4), ["cancreate"] = new OptionSetValue(0),
                    ["canupdate"] = new OptionSetValue(13)
                };
            else
            {
                var link = request.LinkEntities.Single();
                Assert.AreEqual(table == "team" ? "teamprofiles" : "systemuserprofiles", link.LinkToEntityName);
                Assert.AreEqual(table + "id", link.LinkFromAttributeName);
                row = new Entity(table, Guid.NewGuid()) { [table == "team" ? "name" : "fullname"] = "Member" };
            }
            return new EntityCollection([row]) { MoreRecords = seen == 1, PagingCookie = "cookie-" + table };
        };
        var result = Result(await probe.Tool.InvokeAsync(resource: "field_security", action: "DETAIL", target: probe.Profile.Id.ToString()));
        foreach (var key in new[] { "permissionCount", "userCount", "teamCount" })
            Assert.AreEqual(2, result.GetProperty(key).GetInt32());
        var permission = result.GetProperty("permissions")[0];
        Assert.AreEqual("Allowed", permission.GetProperty("canRead").GetProperty("label").GetString());
        Assert.AreEqual("Not Allowed", permission.GetProperty("canCreate").GetProperty("label").GetString());
        Assert.AreEqual(13, permission.GetProperty("canUpdate").GetProperty("value").GetInt32());
        Assert.AreEqual("Unknown", permission.GetProperty("canUpdate").GetProperty("label").GetString());
    }

    [TestMethod]
    public async Task EmptyChildrenAndAbsentPermissionsAreRepresentedExplicitly()
    {
        using var probe = new Probe();
        probe.Fake.OnRetrieveMultiple = query => ((QueryExpression)query).EntityName switch
        {
            "fieldsecurityprofile" => new EntityCollection([probe.Profile]),
            "fieldpermission" => new EntityCollection([new Entity("fieldpermission", Guid.NewGuid())]),
            _ => new EntityCollection()
        };
        var result = Result(await probe.Tool.InvokeAsync(resource: "field_security", action: "detail", target: probe.Profile.Id.ToString()));
        Assert.AreEqual(0, result.GetProperty("users").GetArrayLength());
        Assert.AreEqual(0, result.GetProperty("teams").GetArrayLength());
        Assert.AreEqual(JsonValueKind.Null, result.GetProperty("permissions")[0].GetProperty("canRead").GetProperty("value").ValueKind);
    }

    [TestMethod]
    public async Task NotFoundAndSdkFailuresReturnErrors()
    {
        using var probe = new Probe();
        probe.Fake.OnRetrieveMultiple = _ => new EntityCollection();
        Assert.AreEqual(0, Result(await probe.Tool.InvokeAsync(resource: "field_security")).GetProperty("totalCount").GetInt32());
        Assert.IsTrue((await probe.Tool.InvokeAsync(resource: "field_security", action: "detail", target: probe.Profile.Id.ToString())).IsError);
        probe.Fake.OnRetrieveMultiple = _ => throw new InvalidOperationException("Read denied");
        var denied = await probe.Tool.InvokeAsync(resource: "field_security");
        Assert.IsTrue(denied.IsError);
        StringAssert.Contains(denied.StructuredContent!.Value.GetProperty("error").GetString(), "Read denied");
    }

    [TestMethod]
    public async Task EmptyPageWithMoreRecordsFailsWithoutPartialSuccess()
    {
        using var probe = new Probe();
        probe.Fake.OnRetrieveMultiple = _ => new EntityCollection { MoreRecords = true };
        var result = await probe.Tool.InvokeAsync(resource: "field_security");
        Assert.IsTrue(result.IsError);
    }

    [TestMethod]
    public async Task RouterRejectsInvalidTargetsAndMutationPayloadsBeforeConnecting()
    {
        var tool = new ManageAdminTool(null!);
        var requests = new[]
        {
            tool.InvokeAsync(resource: "field_security", action: "create"),
            tool.InvokeAsync(resource: "field_security", action: "detail", target: "profile name"),
            tool.InvokeAsync(resource: "field_security", action: "detail", target: Guid.Empty.ToString()),
            tool.InvokeAsync(resource: "field_security", target: Guid.NewGuid().ToString()),
            tool.InvokeAsync(resource: "field_security", entity_name: "account"),
            tool.InvokeAsync(resource: "field_security", solution_name: "Solution"),
            tool.InvokeAsync(resource: "field_security", payload: new JsonObject { ["user_id"] = "x" })
        };
        foreach (var request in requests)
        {
            var result = await request;
            Assert.IsTrue(result.IsError);
            Assert.DoesNotContain("Connection routing", result.StructuredContent!.Value.GetProperty("error").GetString()!);
        }
    }

    private static JsonElement Result(CallToolResult result)
    {
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        return result.StructuredContent!.Value;
    }

    private sealed class Probe : IDisposable
    {
        internal FakeSdkClient Fake { get; } = new();
        internal Entity Profile { get; } = new("fieldsecurityprofile", Guid.NewGuid()) { ["name"] = "Test", ["ismanaged"] = true };
        internal ManageAdminTool Tool { get; }
        internal Probe()
        {
            var connection = new ConnectionBundle("sandbox", Fake.Client, true, null, Fake.Client, Fake.Client, null!, null!, null!);
            Tool = new ManageAdminTool(new Resolver(connection));
            Fake.OnExecute = _ => throw new AssertFailedException("Unexpected Execute");
            Fake.OnCreate = _ => throw new AssertFailedException("Unexpected Create");
            Fake.OnUpdate = _ => throw new AssertFailedException("Unexpected Update");
            Fake.OnDelete = (_, _) => throw new AssertFailedException("Unexpected Delete");
        }
        public void Dispose() => Fake.Dispose();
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
