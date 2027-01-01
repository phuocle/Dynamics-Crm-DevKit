using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Infrastructure;

[TestClass]
public sealed class WaveETokenOptimizationTests
{
    private readonly List<string> _filesToClean = new();

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var path in _filesToClean)
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [TestMethod]
    public void DependencyInspector_Over100Dependencies_OffloadsToFileAndReturns50Preview()
    {
        var targetId = Guid.NewGuid();
        var entities = Enumerable.Range(1, 120).Select(i => new Entity("dependency", Guid.NewGuid())
        {
            ["dependencytype"] = new OptionSetValue(1),
            ["dependentcomponenttype"] = new OptionSetValue(60),
            ["dependentcomponentobjectid"] = Guid.NewGuid(),
            ["requiredcomponenttype"] = new OptionSetValue(1),
            ["requiredcomponentobjectid"] = targetId
        }).ToList();

        using var fake = new FakeSdkClient
        {
            OnExecute = req => req is RetrieveDependentComponentsRequest
                ? new RetrieveDependentComponentsResponse { Results = { ["EntityCollection"] = new EntityCollection(entities) } }
                : throw new InvalidOperationException(req.RequestName)
        };

        var result = DependencyInspector.Inspect(fake.Client, 1, targetId, "dependent");
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual(120, sc.GetProperty("count").GetInt32());
        Assert.AreEqual(50, sc.GetProperty("dependencies").GetArrayLength());
        Assert.IsTrue(sc.GetProperty("truncated").GetBoolean());
        var filePath = sc.GetProperty("filePath").GetString()!;
        _filesToClean.Add(filePath);
        Assert.IsTrue(File.Exists(filePath));
        StringAssert.Contains(sc.GetProperty("hint").GetString()!, filePath);
    }

    [TestMethod]
    public void SearchRecordEntry_OmitsNullHighlights()
    {
        var entry = new SearchRecordEntry
        {
            Id = Guid.NewGuid().ToString(),
            EntityName = "account",
            ObjectTypeCode = 1,
            Score = 10.5,
            Name = "Contoso",
            Attributes = null,
            Highlights = null
        };

        var json = JsonSerializer.SerializeToElement(entry);
        Assert.IsFalse(json.TryGetProperty("highlights", out _), "Empty/null highlights should be omitted.");
        Assert.IsFalse(json.TryGetProperty("attributes", out _));
    }

    [TestMethod]
    public void GetCustomControls_HonorsMaxRecords()
    {
        var rows = Enumerable.Range(1, 10).Select(i => new Entity("customcontrol", Guid.NewGuid())
        {
            ["name"] = $"Contoso.Control{i:D2}",
            ["version"] = "1.0.0",
            ["manifest"] = "<manifest><control namespace=\"Contoso\" constructor=\"C\" version=\"1.0.0\"><property name=\"val\" of-type=\"SingleLine.Text\" usage=\"bound\" /></control></manifest>"
        }).ToList();

        using var fake = new FakeSdkClient
        {
            OnRetrieveMultiple = _ => new EntityCollection(rows)
        };

        var tool = new GetCustomControlsTool(fake.Client);
        var result = tool.get_custom_controls(max_records: 3);
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var sc = result.StructuredContent!.Value;
        Assert.AreEqual(10, sc.GetProperty("totalCount").GetInt32());
        Assert.AreEqual(3, sc.GetProperty("customControls").GetArrayLength());
    }
}
