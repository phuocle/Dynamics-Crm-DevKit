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
    [DataRow("create", "Create requires")]
    [DataRow("publish", "Publish requires")]
    [DataRow("update", "Update requires")]
    [DataRow("undo", "Undo requires")]
    public async Task IncompleteWriteRequestsAreRejectedBeforeConnection(string action, string error)
    {
        var probe = new Probe();
        var result = await probe.Run(action);
        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.StructuredContent.ToString(), error);
        Assert.AreEqual(0, probe.Resolutions);
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    public async Task NaturalLanguageExampleOnlyWritesAfterDependenciesAreResolved()
    {
        var f = new AuthoringFixture();
        var asset = f.Org.Asset;
        f.Org.Asset = null;
        var body = DialogFixtures.Request["payload"]!.AsObject();
        var preview = await f.Service.Run("validate", body, name: "Lý do từ chối", solution: "all_in_one");
        StringAssert.Contains(preview.StructuredContent.ToString(), "D8_WEBRESOURCE_MISSING");
        body.Remove("include_formxml");
        var blocked = await f.Service.Run("create", body, name: "Lý do từ chối", solution: "all_in_one");
        Assert.AreEqual("blocked", AuthoringFixture.Status(blocked));
        Assert.IsEmpty(f.Service.Writes);
        f.Org.Asset = asset;
        var request = await f.Service.Run("create", body, name: "Lý do từ chối", solution: "all_in_one");
        Assert.AreEqual("created", AuthoringFixture.Status(request), request.StructuredContent.ToString());
        Assert.IsTrue(DialogCompiler.Equivalent(DialogFixtures.Gold, DialogXmlReader.Parse((string)f.Org.Published!["formxml"])));
        CollectionAssert.AreEqual(new[] { "create", "link", "publish" }, f.Service.Writes);
    }

    [TestMethod]
    public async Task PublicPublishRequiresMatchingDraftReceipt()
    {
        var f = new AuthoringFixture();
        var create = await f.Service.Run("create", new() { ["spec"] = DialogCompilerTests.Spec.DeepClone(), ["publish"] = false },
            name: "Lý do từ chối", solution: "all_in_one");
        Assert.AreEqual("created_unpublished", AuthoringFixture.Status(create), create.StructuredContent.ToString());
        var draft = create.StructuredContent!.Value;
        var id = draft.GetProperty("formId").GetGuid().ToString();
        var payload = new JsonObject { ["expected_version"] = draft.GetProperty("version").GetString(), ["expected_digest"] = "stale" };
        Assert.AreEqual("blocked", AuthoringFixture.Status(await f.Service.Run("publish", payload, id)));
        Assert.IsNull(f.Publication);
        payload["expected_digest"] = draft.GetProperty("digest").GetString();
        var result = await f.Service.Run("publish", payload, id);
        Assert.AreEqual("published", AuthoringFixture.Status(result), result.StructuredContent.ToString());
        Assert.AreEqual(id, XElement.Parse(f.Publication!).Element("dialogs")!.Element("dialog")!.Value);
        CollectionAssert.AreEqual(new[] { "create", "link", "publish" }, f.Service.Writes);
    }

    [TestMethod]
    [DataRow("create")]
    [DataRow("publish")]
    [DataRow("update")]
    [DataRow("undo")]
    public async Task PublicWritesStillRespectStartupDryRun(string action)
    {
        var f = new AuthoringFixture();
        f.Service.Dry = true;
        var author = action is "create" or "update";
        var payload = new JsonObject();
        if (author) payload["spec"] = DialogCompilerTests.Spec.DeepClone();
        if (action != "create") payload["expected_version"] = "17";
        if (action == "publish") payload["expected_digest"] = "digest";
        if (action == "undo") payload["backup_path"] = "unused";
        var result = await f.Service.Run(action, payload, action == "create" ? null : f.Id.ToString(),
            author ? "Reason" : null, author ? "all_in_one" : null);
        Assert.AreEqual("not_executed", AuthoringFixture.Status(result), result.StructuredContent.ToString());
        Assert.IsEmpty(f.Service.Writes);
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
