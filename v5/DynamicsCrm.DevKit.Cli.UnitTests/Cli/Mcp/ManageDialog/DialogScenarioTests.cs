using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Messages;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using ModelContextProtocol.Protocol;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog;

[TestClass, DoNotParallelize]
public sealed class DialogScenarioTests
{
    [TestMethod]
    public async Task NaturalLanguageExampleOnlyWritesAfterDependenciesAndGate()
    {
        var f = new AuthoringFixture();
        var asset = f.Org.Asset;
        f.Org.Asset = null;
        var body = DialogFixtures.Request["payload"]!.AsObject();
        var preview = await f.Service.Run("validate", body, name: "Lý do từ chối", solution: "all_in_one");
        StringAssert.Contains(preview.StructuredContent.ToString(), "D8_WEBRESOURCE_MISSING");
        Assert.AreEqual("blocked", AuthoringFixture.Status(f.Create()));
        f.Org.Asset = asset;
        body.Remove("include_formxml");
        var request = await f.Service.Run("create", body, name: "Lý do từ chối", solution: "all_in_one");
        StringAssert.Contains(request.StructuredContent.ToString(), "D8_RELEASE_GATE");
        Assert.IsEmpty(f.Service.Writes);
        Assert.AreEqual("created", AuthoringFixture.Status(f.Create()));
        Assert.IsTrue(DialogCompiler.Equivalent(DialogFixtures.Gold, DialogXmlReader.Parse((string)f.Org.Published!["formxml"])));
        CollectionAssert.AreEqual(new[] { "create", "link", "publish" }, f.Service.Writes);
    }

    [TestMethod]
    public async Task ConcurrentCallsCannotCreateTwice()
    {
        var f = new AuthoringFixture();
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => AuthoringFixture.Status(f.Create(false)))));
        Assert.AreEqual(1, results.Count(r => r == "created_unpublished"));
        Assert.AreEqual(4, results.Count(r => r == "blocked"));
        Assert.HasCount(2, f.Service.Writes);
    }

    [TestMethod]
    public void CancelAfterCreatePreservesId()
    {
        var f = new AuthoringFixture();
        using var source = new CancellationTokenSource();
        var create = f.Service.CreateHandler;
        f.Service.CreateHandler = e => { source.Cancel(); return create(e); };
        var result = new DialogWriter(f.Service.Bundle, source.Token).Create(DialogCompilerTests.Spec, "Reason", "all_in_one", true);
        Assert.AreEqual("created_solution_failed", AuthoringFixture.Status(result));
        Assert.AreEqual(f.Id, result.StructuredContent!.Value.GetProperty("formId").GetGuid());
        Assert.HasCount(1, f.Service.Writes);
    }
}
