using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetPages;

[TestClass]
public sealed class GetPagesToolCoverageTests
{
    [TestMethod]
    public void GetPages_ValidatesFiltersAndFormatsKinds()
    {
        using var fake = new FakeSdkClient();
        var solutionId = Guid.NewGuid();
        var includeSolution = true;
        fake.OnRetrieveMultiple = query =>
        {
            var entityName = ((Microsoft.Xrm.Sdk.Query.QueryExpression)query).EntityName;
            if (entityName == "solution")
                return includeSolution
                    ? new EntityCollection(new List<Entity> { new("solution", solutionId) { ["uniquename"] = "Sales" } })
                    : new EntityCollection();
            return new EntityCollection(new List<Entity>
            {
                new("canvasapp", Guid.NewGuid()) { ["name"] = "custom", ["displayname"] = "Custom Page", ["canvasapptype"] = new OptionSetValue(2) },
                new("canvasapp", Guid.NewGuid()) { ["name"] = "future", ["canvasapptype"] = new OptionSetValue(9), ["ismanaged"] = true }
            });
        };
        var tool = new GetPagesTool(fake.Client);

        Assert.IsTrue(tool.get_pages(kind: "invalid").IsError == true);
        includeSolution = false;
        Assert.IsTrue(tool.get_pages(solutionName: "Missing").IsError == true);
        includeSolution = true;

        var list = tool.get_pages(name: " custom ", kind: " CUSTOM_PAGE ", solutionName: " Sales ", maxRecords: 0);
        Assert.IsFalse(list.IsError == true);
        using var structured = JsonDocument.Parse(list.StructuredContent!.Value.GetRawText());
        var root = structured.RootElement;
        Assert.AreEqual("custom_page", root.GetProperty("kind").GetString());
        Assert.AreEqual(2, root.GetProperty("pages").GetArrayLength());
        Assert.AreEqual("custom_page", root.GetProperty("pages")[0].GetProperty("kind").GetString());
        Assert.AreEqual("unknown(9)", root.GetProperty("pages")[1].GetProperty("kind").GetString());
        Assert.IsTrue(root.GetProperty("pages")[1].GetProperty("isManaged").GetBoolean());
    }
}
