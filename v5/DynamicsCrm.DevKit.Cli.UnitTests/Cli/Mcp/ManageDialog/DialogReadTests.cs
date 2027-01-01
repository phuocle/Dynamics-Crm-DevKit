using ModelContextProtocol.Protocol;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog;

[TestClass]
public sealed class DialogReadTests
{
    [TestMethod]
    public async Task PagingAndFiltersBoundToEnv()
    {
        var row = Probe.Row();
        var probe = new Probe { Query = _ => new([row]) { MoreRecords = true, PagingCookie = "<cookie page='1'/>" } };
        var payload = new JsonObject { ["max_records"] = 1, ["include_managed"] = false };
        var r = await probe.Run("list", payload, name: "Reason", env: "uat");
        var data = r.StructuredContent!.Value;
        Assert.AreNotEqual(true, r.IsError, data.ToString());
        Assert.AreEqual(1, probe.Resolutions);
        Assert.AreEqual("uat", probe.Selected);
        var query = probe.Reads.Single();
        Assert.IsTrue(query.Criteria.Conditions.Any(c => c.AttributeName == "type" && (int)c.Values[0] == 8));
        Assert.IsTrue(query.Criteria.Conditions.Any(c => c.AttributeName == "ismanaged"));
        Assert.IsFalse(query.ColumnSet.Columns.Contains("formxml"));
        Assert.AreEqual(0, data.GetProperty("items")[0].GetProperty("activationState").GetInt32());
        Assert.IsFalse(data.ToString().Contains("all_confirm"));
        payload["continuation_token"] = data.GetProperty("continuationToken").GetString();
        Assert.AreNotEqual(true, (await probe.Run("list", payload, name: "Reason", env: "uat")).IsError);
        Assert.AreEqual(2, probe.Reads.Last().PageInfo.PageNumber);
        Assert.IsTrue((await probe.Run("list", payload, name: "Reason", env: "other")).IsError == true);
        payload["continuation_token"] = "not-valid";
        Assert.IsTrue((await probe.Run("list", payload, name: "Reason")).IsError == true);
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    public async Task ListRestrictsMembershipAndHandlesBadSelectors()
    {
        var solution = new Entity("solution", Guid.NewGuid());
        var probe = new Probe { Query = q => q.EntityName == "solution" ? new([solution]) : new([Probe.Row(), Probe.Row(type: 2)]) };
        var result = await probe.Run("list", solution: "a");
        Assert.AreEqual(1, result.StructuredContent!.Value.GetProperty("count").GetInt32());
        var link = probe.Reads.Last().LinkEntities.Single();
        Assert.AreEqual("solutioncomponent", link.LinkToEntityName);
        CollectionAssert.AreEquivalent(new object[] { 60, solution.Id }, link.LinkCriteria.Conditions.Select(c => c.Values.Single()).ToArray());
        Assert.IsTrue((await probe.Run("detail", id: Guid.Empty.ToString())).IsError == true);
        Assert.IsTrue((await probe.Run("detail", id: "broken")).IsError == true);
        Assert.IsTrue((await probe.Run("detail", id: Guid.NewGuid().ToString(), name: "x")).IsError == true);
        Assert.AreEqual(1, probe.Resolutions);
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    public async Task DetailRequiresExactSingleDialog()
    {
        var row = Probe.Row();
        var probe = new Probe { Query = _ => new([row]) };
        var r = await probe.Run("detail", name: "ALL_REASON");
        Assert.AreNotEqual(true, r.IsError, r.StructuredContent.ToString());
        Assert.IsFalse(r.StructuredContent!.Value.TryGetProperty("formXml", out _));
        foreach (var type in new[] { 0, 2, 7, 10 })
        {
            row["type"] = new OptionSetValue(type);
            Assert.IsTrue((await probe.Run("detail", id: row.Id.ToString())).IsError == true);
        }
        probe.Query = _ => new([Probe.Row(), Probe.Row()]);
        Assert.IsTrue((await probe.Run("detail", name: "all_reason")).IsError == true);
        probe.Query = _ => new();
        Assert.IsTrue((await probe.Run("detail", name: "all_reason")).IsError == true);
        Assert.IsTrue((await probe.Run("list", ct: new CancellationToken(true))).IsError == true);
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    [DataRow("list", "{\"include_managed\":\"true\"}")]
    [DataRow("list", "{\"max_records\":201}")]
    [DataRow("list", "{\"includeManaged\":true,\"include_managed\":true}")]
    [DataRow("list", "{\"form_type\":8}")]
    [DataRow("list", "{\"max_records\":null}")]
    [DataRow("detail", "{}")]
    [DataRow("", "{}")]
    [DataRow("delete", "{}")]
    public async Task RejectBeforeResolve(string action, string body)
    {
        var probe = new Probe();
        Assert.IsTrue((await probe.Run(action, JsonNode.Parse(body)!.AsObject())).IsError == true);
        Assert.AreEqual(0, probe.Resolutions);
    }

    [TestMethod]
    [DataRow("<form><mystery/></form>")]
    [DataRow("<!DOCTYPE a SYSTEM 'file:///invalid'><form/>")]
    [DataRow("<form")]
    public async Task UnknownAndUnsafeContentIsReadOnly(string xml)
    {
        var row = Probe.Row(); row["formxml"] = xml;
        var probe = new Probe { Query = _ => new([row]) };
        var result = (await probe.Run("detail", new() { ["include_formxml"] = true }, row.Id.ToString())).StructuredContent!.Value;
        Assert.AreEqual(xml, result.GetProperty("formXml").GetString());
        Assert.IsFalse(result.GetProperty("roundTripSafe").GetBoolean());
        Assert.IsTrue(result.GetProperty("diagnostics").GetArrayLength() > 0);
        Assert.IsEmpty(probe.Writes);
    }
}
