using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;

[TestClass]
public sealed class WaveBTokenOptimizationTests
{
    [TestMethod]
    public void CustomActionDetail_SerializesWorkflowTextAndIgnoresStepsAst()
    {
        var detail = new CustomActionDetail
        {
            WorkflowId = Guid.NewGuid().ToString(),
            Name = "new_ApproveOrder",
            WorkflowText = "1. SetState(salesorder, Won)",
            Steps = new List<WorkflowStepNode>
            {
                new() { StepNumber = "1", StepType = "SetState", Name = "Set Won" }
            }
        };

        var json = JsonSerializer.SerializeToElement(detail);
        Assert.AreEqual("1. SetState(salesorder, Won)", json.GetProperty("workflowText").GetString());
        Assert.IsFalse(json.TryGetProperty("steps", out _), "CustomActionDetail.Steps AST should be JsonIgnored.");
    }

    [TestMethod]
    public async Task ExecuteFetchXml_SingleEntityWithPrimaryKey_OmitsRedundantEntityAndIdPerRow()
    {
        var id = Guid.NewGuid();
        var entity = new Entity("account", id)
        {
            ["accountid"] = id,
            ["name"] = "Contoso"
        };
        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = _ => new EntityCollection(new List<Entity> { entity }) { EntityName = "account" }
        };

        var tool = new ExecuteFetchXmlTool(fake.Client);
        var result = await tool.ExecuteWithExportAsync(null, "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/></entity></fetch>", 10, false, "none", true);
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());

        var sc = result.StructuredContent!.Value;
        Assert.AreEqual("account", sc.GetProperty("entity").GetString());
        var row = sc.GetProperty("records")[0];
        Assert.IsFalse(row.TryGetProperty("_entity", out _), "Per-row _entity is redundant when root entity is set.");
        Assert.IsFalse(row.TryGetProperty("_id", out _), "Per-row _id is redundant when accountid is already present.");
        Assert.AreEqual(id.ToString(), row.GetProperty("accountid").GetString());
        Assert.AreEqual("Contoso", row.GetProperty("name").GetString());
    }

    [TestMethod]
    public void HealthCheck_PluginFiltering_HoistsBoilerplateToRootRecommendations()
    {
        var step1 = new Entity("sdkmessageprocessingstep", Guid.NewGuid())
        {
            ["name"] = "Step One",
            ["filteringattributes"] = "",
            ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
        };
        var step2 = new Entity("sdkmessageprocessingstep", Guid.NewGuid())
        {
            ["name"] = "Step Two",
            ["filteringattributes"] = null,
            ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "contact")
        };

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = q => q is QueryExpression qe && qe.EntityName == "sdkmessageprocessingstep"
                ? new EntityCollection(new List<Entity> { step1, step2 })
                : new EntityCollection()
        };

        var options = McpPayload.From(new JsonObject { ["checks"] = new JsonArray("plugin_filtering") });
        var result = HealthCheckInspector.Inspect(fake.Client, options, CancellationToken.None);
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());

        var sc = result.StructuredContent!.Value;
        var rec = sc.GetProperty("recommendations").GetProperty("plugin_filtering").GetString()!;
        StringAssert.Contains(rec, "formulaDependencies");

        foreach (var finding in sc.GetProperty("findings").EnumerateArray())
        {
            var detail = finding.GetProperty("detail").GetString()!;
            Assert.IsFalse(detail.Contains("formulaDependencies", StringComparison.Ordinal),
                "Per-finding detail should not repeat the 210-char boilerplate.");
            Assert.IsLessThan(100, detail.Length);
        }
    }
}
