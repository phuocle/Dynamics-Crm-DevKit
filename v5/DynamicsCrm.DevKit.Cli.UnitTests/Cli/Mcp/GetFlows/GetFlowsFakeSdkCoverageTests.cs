using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using ModelContextProtocol.Protocol;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Xml.Linq;

using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetFlows;

/// <summary>
/// get_flows list/detail/runs on a FakeSdkClient: workflow + flowsession
/// fetches, owner-filter paging, status summaries, and validation branches.
/// </summary>
[TestClass]
public sealed class GetFlowsFakeSdkCoverageTests
{
    private FakeSdkClient _fake = null!;
    private List<Entity> _flows = null!;
    private List<Entity> _runs = null!;
    private int _listCalls;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _flows = new List<Entity>();
        _runs = new List<Entity>();
        _listCalls = 0;
        _fake.OnRetrieveMultiple = RetrieveMultipleHandler;
    }

    public void Dispose() => _fake.Dispose();

    private Entity MakeFlow(string name, string ownerName = "Jane Doe", bool active = true)
    {
        var flow = new Entity("workflow", Guid.NewGuid())
        {
            ["workflowid"] = Guid.NewGuid(),
            ["name"] = name,
            ["description"] = $"{name} description",
            ["statecode"] = new OptionSetValue(active ? 1 : 0),
            ["statuscode"] = new OptionSetValue(active ? 2 : 1),
            ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) { Name = ownerName },
            ["ismanaged"] = false,
            ["createdon"] = DateTime.UtcNow.AddDays(-10),
            ["modifiedon"] = DateTime.UtcNow.AddDays(-1),
            ["modifiedby"] = new EntityReference("systemuser", Guid.NewGuid()) { Name = "Admin" },
            ["uniquename"] = name.Replace(" ", "")
        };
        // workflowid must match the entity id used by detail/looks-ups
        flow["workflowid"] = flow.Id;
        return flow;
    }

    private Entity MakeRun(Entity flow, int statusCode, string? error = null)
    {
        var run = new Entity("flowsession", Guid.NewGuid())
        {
            ["flowsessionid"] = Guid.NewGuid(),
            ["name"] = $"{flow.GetAttributeValue<string>("name")} run",
            ["startedon"] = DateTime.UtcNow.AddMinutes(-30),
            ["completedon"] = DateTime.UtcNow.AddMinutes(-29),
            ["statuscode"] = new OptionSetValue(statusCode),
            ["errorcode"] = error != null ? "500" : null,
            ["errormessage"] = error,
            ["runduration"] = 1000,
            ["triggertype"] = "Automated"
        };
        run["regardingobjectid"] = new EntityReference("workflow", flow.Id);
        return run;
    }

    private EntityCollection RetrieveMultipleHandler(QueryBase query)
    {
        const string Quote = "\"";
        const string Apostrophe = "'";
        var fetch = ((query as FetchExpression)?.Query ?? string.Empty).Replace(Quote, Apostrophe);
        if (fetch.Contains("<entity name='workflow'"))
        {
            if (fetch.Contains("<condition attribute='workflowid'") && _flows.Count > 0)
                return new EntityCollection(new[] { _flows[0] });
            _listCalls++;
            return new EntityCollection(_flows.ToList());
        }
        if (fetch.Contains("<entity name='flowsession'"))
            return new EntityCollection(_runs.Where(r =>
                ((EntityReference)r["regardingobjectid"]).Id == _flows[0].Id).ToList());
        return new EntityCollection();
    }

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    [TestMethod]
    public void List_ReturnsFlowEntries()
    {
        _flows.Add(MakeFlow("Nightly Sync"));
        _flows.Add(MakeFlow("Daily Digest", ownerName: "Bob"));

        var result = new GetFlowsTool(_fake.Client).get_flows();

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "2 active flows found.");
        var json = Structured(result);
        Assert.AreEqual(2, json.GetProperty("totalCount").GetInt32());
        Assert.AreEqual("list", json.GetProperty("action").GetString());
        Assert.AreEqual(2, json.GetProperty("flows").GetArrayLength());
    }

    [TestMethod]
    public void List_Empty_ReportsZero()
    {
        var result = new GetFlowsTool(_fake.Client).get_flows();
        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "0 cloud flows found.");
    }

    [TestMethod]
    public void List_OwnerFilter_PagesThroughResults()
    {
        _flows.Add(MakeFlow("Flow A", ownerName: "Jane Doe"));
        _flows.Add(MakeFlow("Flow B", ownerName: "Bob Smith"));

        var result = new GetFlowsTool(_fake.Client).get_flows(owner_filter: "jane");

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "1 active flow found.");
        var json = Structured(result);
        Assert.AreEqual(1, json.GetProperty("flows").GetArrayLength());
        StringAssert.Contains(json.GetProperty("flows")[0].GetProperty("name").GetString()!, "Flow A");
    }

    [TestMethod]
    public void List_StatusVariants_AppearInSummary()
    {
        _flows.Add(MakeFlow("Draft Flow", active: false));

        var draft = new GetFlowsTool(_fake.Client).get_flows(status: "draft");
        StringAssert.Contains(draft.GetText(), "1 draft flow found.");

        var all = new GetFlowsTool(_fake.Client).get_flows(status: "all");
        StringAssert.Contains(all.GetText(), "1 flow found.");
    }

    [TestMethod]
    public void Detail_ReturnsEntryAndRecentRuns()
    {
        var flow = MakeFlow("Nightly Sync");
        _flows.Add(flow);
        _runs.Add(MakeRun(flow, 4));
        _runs.Add(MakeRun(flow, 8, error: "Throttled"));

        var result = new GetFlowsTool(_fake.Client).get_flows(flow_id: flow.Id.ToString());

        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "Nightly Sync: detail + 2 recent runs.");
        var json = Structured(result);
        Assert.AreEqual("detail", json.GetProperty("action").GetString());
        Assert.AreEqual(2, json.GetProperty("runs").GetArrayLength());
    }

    [TestMethod]
    public void Detail_NotFound_ReturnsError()
    {
        var result = new GetFlowsTool(_fake.Client).get_flows(flow_id: Guid.NewGuid().ToString());
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "not found (or not a cloud flow)");
    }

    [TestMethod]
    public void Runs_SummarizesStatusCounts()
    {
        var flow = MakeFlow("Nightly Sync");
        _flows.Add(flow);
        _runs.Add(MakeRun(flow, 4));
        _runs.Add(MakeRun(flow, 4));
        _runs.Add(MakeRun(flow, 8, error: "Boom"));

        var result = new GetFlowsTool(_fake.Client).get_flows(
            flow_id: flow.Id.ToString(), action: "runs", minutes_ago: 120, max_records: 100);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.AreEqual("runs", json.GetProperty("action").GetString());
        Assert.AreEqual(2, json.GetProperty("runSummary").GetProperty("succeeded").GetInt32());
        Assert.AreEqual(1, json.GetProperty("runSummary").GetProperty("failed").GetInt32());
    }

    [TestMethod]
    public void Runs_FlowNotFound_ReturnsError()
    {
        var result = new GetFlowsTool(_fake.Client).get_flows(flow_id: Guid.NewGuid().ToString(), action: "runs");
        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "not found");
    }

    [TestMethod]
    public void Validation_BadActionRunsStatusGuidAndFilter()
    {
        var tool = new GetFlowsTool(_fake.Client);

        var badAction = tool.get_flows(action: "delete");
        Assert.IsTrue(badAction.IsError == true);
        StringAssert.Contains(badAction.GetText(), "Invalid action");

        var noId = tool.get_flows(action: "runs");
        Assert.IsTrue(noId.IsError == true);
        StringAssert.Contains(noId.GetText(), "requires flow_id");

        var badStatus = tool.get_flows(status: "paused");
        Assert.IsTrue(badStatus.IsError == true);
        StringAssert.Contains(badStatus.GetText(), "Invalid status");

        var badGuid = tool.get_flows(flow_id: "not-a-guid");
        Assert.IsTrue(badGuid.IsError == true);
        StringAssert.Contains(badGuid.GetText(), "not a valid GUID");

        var badRunFilter = tool.get_flows(flow_id: Guid.NewGuid().ToString(), action: "runs", status_filter: "weird");
        Assert.IsTrue(badRunFilter.IsError == true);
        StringAssert.Contains(badRunFilter.GetText(), "Invalid status_filter");
    }

    // ──────────────────────────────────────────────
    // DEVKIT-RUNS-001 — Verification tests (F1/F2, flowrun vs flowsession, permissions, retention, paging, read-only)
    // ──────────────────────────────────────────────

    [TestMethod]
    public void Runs_TwoFlowsSameTimestamp_MatchesOnlyRequestedFlowAndRun_AndRemainsReadOnly()
    {
        var f1 = MakeFlow("Cloud Flow F1");
        var f2 = MakeFlow("Cloud Flow F2");
        var sharedUtc = DateTime.UtcNow.AddMinutes(-15);
        var r1 = new Entity("flowsession", Guid.NewGuid())
        {
            ["flowsessionid"] = Guid.NewGuid(),
            ["startedon"] = sharedUtc,
            ["completedon"] = sharedUtc.AddSeconds(12),
            ["statuscode"] = new OptionSetValue(4),
            ["regardingobjectid"] = new EntityReference("workflow", f1.Id),
            ["triggertype"] = "Automated"
        };
        var r2 = new Entity("flowsession", Guid.NewGuid())
        {
            ["flowsessionid"] = Guid.NewGuid(),
            ["startedon"] = sharedUtc,
            ["completedon"] = sharedUtc.AddSeconds(12),
            ["statuscode"] = new OptionSetValue(8),
            ["regardingobjectid"] = new EntityReference("workflow", f2.Id),
            ["triggertype"] = "Automated"
        };

        var writeCalls = 0;
        var seenQueries = new List<string>();
        _fake.OnExecute = _ => { writeCalls++; throw new InvalidOperationException("Unexpected mutation"); };
        _fake.OnRetrieveMultiple = query =>
        {
            var fetch = ((FetchExpression)query).Query;
            seenQueries.Add(fetch);
            var doc = XDocument.Parse(fetch);
            var entityName = doc.Root!.Element("entity")!.Attribute("name")!.Value;
            if (entityName == "workflow")
            {
                var wfId = doc.Descendants("condition").First(c => c.Attribute("attribute")?.Value == "workflowid").Attribute("value")!.Value;
                var match = new[] { f1, f2 }.Where(f => f.Id.ToString().Equals(wfId, StringComparison.OrdinalIgnoreCase)).ToList();
                return new EntityCollection(match);
            }
            if (entityName == "flowsession")
            {
                var regId = doc.Descendants("condition").First(c => c.Attribute("attribute")?.Value == "regardingobjectid").Attribute("value")!.Value;
                var match = new[] { r1, r2 }.Where(r => ((EntityReference)r["regardingobjectid"]).Id.ToString().Equals(regId, StringComparison.OrdinalIgnoreCase)).ToList();
                return new EntityCollection(match);
            }
            return new EntityCollection();
        };

        var result = new GetFlowsTool(_fake.Client).get_flows(flow_id: f1.Id.ToString(), action: "runs", minutes_ago: 60, max_records: 50);

        Assert.IsFalse(result.IsError == true, result.GetText());
        var json = Structured(result);
        Assert.AreEqual("flowsession", json.GetProperty("sourceEntity").GetString());
        Assert.AreEqual(1, json.GetProperty("totalCount").GetInt32());
        Assert.AreEqual(r1.Id.ToString(), json.GetProperty("runs")[0].GetProperty("flowSessionId").GetString());
        Assert.AreEqual("Succeeded", json.GetProperty("runs")[0].GetProperty("status").GetString());
        Assert.AreEqual(0, writeCalls);
    }

    [TestMethod]
    public void Runs_CloudFlowRunOnlyInFlowRunTable_ReturnsZeroFromFlowSessionWithExplicitDiagnosticNote()
    {
        var f1 = MakeFlow("Solution Cloud Flow");
        var flowRunRecord = new Entity("flowrun", Guid.NewGuid())
        {
            ["workflowid"] = new EntityReference("workflow", f1.Id),
            ["starttime"] = DateTime.UtcNow.AddMinutes(-10),
            ["status"] = "Succeeded"
        };

        var queriedEntities = new List<string>();
        _fake.OnRetrieveMultiple = query =>
        {
            var doc = XDocument.Parse(((FetchExpression)query).Query);
            var entityName = doc.Root!.Element("entity")!.Attribute("name")!.Value;
            queriedEntities.Add(entityName);
            if (entityName == "workflow") return new EntityCollection(new[] { f1 });
            if (entityName == "flowrun") return new EntityCollection(new[] { flowRunRecord });
            return new EntityCollection(); // flowsession is empty for solution cloud flow
        };

        var result = new GetFlowsTool(_fake.Client).get_flows(flow_id: f1.Id.ToString(), action: "runs", minutes_ago: 60);

        Assert.IsFalse(result.IsError == true, result.GetText());
        CollectionAssert.Contains(queriedEntities, "flowsession");
        CollectionAssert.DoesNotContain(queriedEntities, "flowrun");
        var json = Structured(result);
        Assert.AreEqual(0, json.GetProperty("totalCount").GetInt32());
        Assert.AreEqual("flowsession", json.GetProperty("sourceEntity").GetString());
        var note = json.GetProperty("runHistoryNote").GetString()!;
        StringAssert.Contains(note, "flowrun");
        StringAssert.Contains(note, "flow_run_ttl_seconds");
    }

    [TestMethod]
    public void Runs_PermissionDeniedOnFlowSession_ReturnsError()
    {
        var f1 = MakeFlow("Secured Flow");
        _fake.OnRetrieveMultiple = query =>
        {
            var doc = XDocument.Parse(((FetchExpression)query).Query);
            var entityName = doc.Root!.Element("entity")!.Attribute("name")!.Value;
            if (entityName == "workflow") return new EntityCollection(new[] { f1 });
            throw new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220960, Message = "Principal user is missing prvReadflowsession privilege." },
                new FaultReason("Principal user is missing prvReadflowsession privilege."));
        };

        var result = new GetFlowsTool(_fake.Client).get_flows(flow_id: f1.Id.ToString(), action: "runs");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "prvReadflowsession");
    }

    [TestMethod]
    public void Runs_RetentionCutoffAndMaxRecordsClamp_EnforcedInFetchXml()
    {
        var f1 = MakeFlow("Retention Flow");
        string? capturedRunFetch = null;
        _fake.OnRetrieveMultiple = query =>
        {
            var fetch = ((FetchExpression)query).Query;
            var doc = XDocument.Parse(fetch);
            var entityName = doc.Root!.Element("entity")!.Attribute("name")!.Value;
            if (entityName == "workflow") return new EntityCollection(new[] { f1 });
            capturedRunFetch = fetch;
            return new EntityCollection();
        };

        var before = DateTime.UtcNow;
        var result = new GetFlowsTool(_fake.Client).get_flows(
            flow_id: f1.Id.ToString(), action: "runs", minutes_ago: 999999, max_records: 999);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.IsNotNull(capturedRunFetch);
        var doc = XDocument.Parse(capturedRunFetch);
        Assert.AreEqual("250", doc.Root!.Attribute("top")!.Value);
        var startedOnValue = doc.Descendants("condition")
            .First(c => c.Attribute("attribute")?.Value == "startedon")
            .Attribute("value")!.Value;
        var parsedCutoff = DateTime.Parse(startedOnValue, null, System.Globalization.DateTimeStyles.RoundtripKind);
        Assert.AreEqual(DateTimeKind.Utc, parsedCutoff.Kind);
        // Clamped to 43200 minutes (30 days)
        Assert.IsTrue((before.AddMinutes(-43200) - parsedCutoff).Duration() < TimeSpan.FromMinutes(1));
    }
}
