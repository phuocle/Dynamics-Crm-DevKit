#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A.BoostStore;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.E;

[TestClass]
[DoNotParallelize]
public sealed class BulkDeleteJobBoostTests
{
    private static object? Priv(string name, params object?[] args)
    {
        var m = typeof(BulkDeleteJob).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!;
        return m.Invoke(null, args);
    }

    private static BoostStore Store(Func<OrganizationRequest, OrganizationResponse?>? extra = null, string? primaryName = "name")
    {
        var s = new BoostStore();
        s.ExecuteOverride = req =>
        {
            var o = extra?.Invoke(req);
            if (o != null) return o;
            if (req is RetrieveEntityRequest r)
            {
                var md = new EntityMetadata { LogicalName = r.LogicalName };
                typeof(EntityMetadata).GetProperty("PrimaryIdAttribute")!.SetValue(md, r.LogicalName + "id");
                typeof(EntityMetadata).GetProperty("PrimaryNameAttribute")!.SetValue(md, primaryName);
                return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = md } };
            }
            if (req is RetrieveTotalRecordCountRequest)
            {
                var c = new EntityRecordCountCollection();
                c.Add("account", 7L);
                return new RetrieveTotalRecordCountResponse { Results = new ParameterCollection { ["EntityRecordCountCollection"] = c } };
            }
            return null;
        };
        return s;
    }

    private static Task<ModelContextProtocol.Protocol.CallToolResult> Submit(BoostStore s, string? entity, string? fetch = null,
        string? job = null, bool preview = false, bool dry = false, bool bypassRecycle = false, bool bypassElicit = true,
        Func<ModelContextProtocol.Protocol.ElicitRequestParams, CancellationToken, Task<ModelContextProtocol.Protocol.ElicitResult>>? ask = null) =>
        BulkDeleteJob.SubmitAsync(s.Bundle(dry, bypassElicit), entity, fetch, job, preview, false, ask, CancellationToken.None, bypassRecycle);

    [TestMethod]
    public async Task Validation_Errors()
    {
        using var s = Store();
        Assert.AreEqual(true, (await Submit(s, null)).IsError);
        Assert.AreEqual(true, (await Submit(s, "Account")).IsError);
        Assert.AreEqual(true, (await Submit(s, "acc-ount")).IsError);
        Assert.AreEqual(true, (await Submit(s, "account", job: new string('x', 300))).IsError);
        Assert.AreEqual(true, (await Submit(s, "systemuser")).IsError);
    }

    [TestMethod]
    public async Task Preview_And_DryRun_And_Missing()
    {
        using var s = Store();
        var p = await Submit(s, "account", preview: true, bypassRecycle: true);
        Assert.AreNotEqual(true, p.IsError, Text(p));
        Assert.AreEqual("preview", Status(p));
        var d = await Submit(s, "account", dry: true);
        Assert.AreEqual("preview", Status(d));

        using var noName = Store(primaryName: null);
        Assert.AreNotEqual(true, (await Submit(noName, "account", preview: true)).IsError);

        using var bad = Store(req => req is RetrieveEntityRequest
            ? new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = new EntityMetadata { LogicalName = "other" } } } : null);
        Assert.AreEqual(true, (await Submit(bad, "account", preview: true)).IsError);
    }

    [TestMethod]
    public async Task Submit_Guards()
    {
        using var s = Store();
        // no matches (count 7 for account -> use unknown entity so count missing => null)
        s.IsAdmin = false;
        var denied = await Submit(s, "account", bypassRecycle: true);
        Assert.AreEqual(true, denied.IsError);
        s.IsAdmin = true;

        var needsAsk = await Submit(s, "account", bypassElicit: false);
        Assert.AreEqual("elicitation_unsupported", Status(needsAsk));

        var webapi = await Submit(s, "account", bypassRecycle: true);
        Assert.AreEqual(true, webapi.IsError);

        var declined = await Submit(s, "account", bypassElicit: false, ask: Decline());
        Assert.AreEqual(false, declined.IsError ?? false);
        Assert.AreNotEqual("submitted", Struct(declined).TryGetProperty("status", out var st) ? st.GetString() : null);
    }

    [TestMethod]
    public void GetStatus_Variants()
    {
        using var s = new BoostStore();
        Assert.AreEqual(true, BulkDeleteJob.GetStatus(s.Fake.Client, "nope").IsError);
        var id = Guid.NewGuid();
        s.List("asyncoperation").Add(new Entity("asyncoperation", id)
        {
            ["statecode"] = new OptionSetValue(3),
            ["statuscode"] = new OptionSetValue(31),
            ["message"] = "boom",
            ["errorcode"] = 5,
        });
        var failed = BulkDeleteJob.GetStatus(s.Fake.Client, id.ToString());
        Assert.AreEqual("failed", Struct(failed).GetProperty("status").GetString());
        Assert.AreEqual("boom", Struct(failed).GetProperty("errorMessage").GetString());

        var op = new Entity("bulkdeleteoperation", Guid.NewGuid()) { ["statuscode"] = new OptionSetValue(20), ["successcount"] = 3, ["failurecount"] = 1 };
        op["asyncoperationid"] = id;
        s.List("bulkdeleteoperation").Add(op);
        var running = BulkDeleteJob.GetStatus(s.Fake.Client, id.ToString());
        Assert.AreEqual("in_progress", Struct(running).GetProperty("status").GetString());

        Assert.AreEqual(true, BulkDeleteJob.GetStatus(s.Fake.Client, Guid.NewGuid().ToString()).IsError);
    }

    [TestMethod]
    public void Private_Mappings()
    {
        foreach (var t in new[] { "in progress", "waiting for resources", "canceled", "success", "failed", "retrying", "paused", "waiting",
            "pausing", "canceling", "ready", "suspended", "completed", "", "Some Other" })
            Assert.IsNotNull(Priv("NormalizeStatus", t));
        Assert.AreEqual("unknown", Priv("NormalizeStatus", new object?[] { null }));
        foreach (var v in new int?[] { 0, 1, 2, 3, 9, null })
            Priv("GetState", v);
        foreach (var v in new int?[] { 0, 10, 11, 12, 20, 21, 22, 30, 31, 32, 99, null })
            Priv("GetStatusReason", v);
    }

    [TestMethod]
    public void Serialization_Helpers()
    {
        var q = new QueryExpression("account");
        q.Criteria.AddCondition("name", ConditionOperator.Equal, "x", 1, 2L, 3m, 4.5d, true, Guid.NewGuid(), DateTime.UtcNow,
            new OptionSetValue(5), new EntityReference("a", Guid.NewGuid()), new Money(2m), new object());
        q.Criteria.AddCondition(new ConditionExpression("a", "b", ConditionOperator.Null) { EntityName = "l" });
        var sub = new FilterExpression(LogicalOperator.Or);
        sub.AddCondition("c", ConditionOperator.NotNull);
        q.Criteria.AddFilter(sub);
        var link = q.AddLink("contact", "id", "pid", JoinOperator.LeftOuter);
        link.EntityAlias = "al";
        link.LinkCriteria.AddCondition("z", ConditionOperator.Equal, 1);
        link.AddLink("task", "x", "y");
        var json = (JsonObject)Priv("SerializeQueryExpression", q)!;
        Assert.IsNotNull(json["LinkEntities"]);
        Assert.IsNotNull(json["Criteria"]);
        Assert.AreEqual("System.String", ((dynamic)Priv("FormatConditionValue", new object?[] { null })!).Item1);
    }
}
