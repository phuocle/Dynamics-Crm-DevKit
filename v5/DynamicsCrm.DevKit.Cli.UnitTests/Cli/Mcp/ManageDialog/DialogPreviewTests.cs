using Microsoft.Crm.Sdk.Messages;
using DynamicsCrm.DevKit.Cli.Mcp.Prompts;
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

internal sealed class Sandbox
{
    internal Probe Probe = new();
    internal Entity Solution = new("solution", Guid.NewGuid()) { ["uniquename"] = "all_in_one", ["ismanaged"] = false };
    internal Entity Publisher = new("publisher", Guid.NewGuid()) { ["customizationprefix"] = "all" };
    internal Entity? Asset = new("webresource", Guid.NewGuid()) { ["name"] = "all_/dialogs/reject.js", ["webresourcetype"] = new OptionSetValue(3) };
    internal Entity? Published, Draft;
    internal List<string> Requests = [];
    internal Sandbox()
    {
        Solution["publisherid"] = Publisher.ToEntityReference();
        Probe.Query = q => q.EntityName switch
        {
            "solution" => new([Solution]),
            "publisher" => new([Publisher]),
            "organization" => new([new Entity("organization") { ["languagecode"] = 1033 }]),
            "systemform" => new(Published == null ? [] : [Published]),
            "webresource" => new(Asset == null ? [] : [Asset]),
            _ => throw new NotSupportedException(q.EntityName)
        };
        Probe.Message = request =>
        {
            Requests.Add(request.RequestName);
            return request switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
                RetrieveUnpublishedMultipleRequest => new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection(Draft == null ? [] : [Draft]) } },
                _ => throw new NotSupportedException(request.RequestName)
            };
        };
    }
}

[TestClass]
public sealed class DialogPreviewTests
{
    [TestMethod]
    [DataRow("ok", "")]
    [DataRow("missing", "D8_WEBRESOURCE_MISSING")]
    [DataRow("wrong", "D8_WEBRESOURCE_TYPE")]
    [DataRow("managed", "D8_SOLUTION")]
    [DataRow("prefix", "D8_PREFIX")]
    [DataRow("draft", "D8_CONFLICT")]
    [DataRow("language", "D8_LANGUAGE")]
    [DataRow("dry", "D8_DRY_RUN")]
    public async Task ValidateAgainstOrgWithoutWrites(string test, string code)
    {
        var f = new Sandbox();
        var payload = DialogFixtures.Request["payload"]!.AsObject();
        switch (test)
        {
            case "missing": f.Asset = null; break;
            case "wrong": f.Asset!["webresourcetype"] = new OptionSetValue(1); break;
            case "managed": f.Solution["ismanaged"] = true; break;
            case "prefix": f.Publisher["customizationprefix"] = "other"; break;
            case "draft": f.Draft = Probe.Row("all_reject_reason"); break;
            case "language": payload["spec"]!["lcid"] = 1066; break;
            case "dry": f.Probe.Dry = true; break;
        }
        var r = await f.Probe.Run("validate", payload, name: "Lý do từ chối", solution: "all_in_one");
        var json = r.StructuredContent!.Value;
        Assert.AreNotEqual(true, r.IsError, json.ToString());
        Assert.IsTrue(json.GetProperty("valid").GetBoolean());
        Assert.AreEqual(test == "ok", json.GetProperty("canApply").GetBoolean());
        if (test == "ok") Assert.AreEqual(0, json.GetProperty("diagnostics").GetArrayLength());
        else StringAssert.Contains(json.ToString(), code);
        Assert.AreEqual(4, json.GetProperty("preview").GetProperty("controls").GetInt32());
        var expected = DialogFixtures.Gold;
        if (test == "language") foreach (var label in expected.Descendants("label")) label.SetAttributeValue("languagecode", 1066);
        Assert.IsTrue(DialogCompiler.Equivalent(expected, XElement.Parse(json.GetProperty("formXml").GetString()!)));
        Assert.IsEmpty(f.Probe.Writes);
        Assert.IsTrue(f.Requests.All(x => x is "WhoAmI" or "RetrieveUnpublishedMultiple"));
    }

    [TestMethod]
    public async Task BadShapeDoesNotReadMetadata()
    {
        var f = new Sandbox();
        var r = await f.Probe.Run("validate", new() { ["spec"] = new JsonObject() }, name: "Reason", solution: "all_in_one");
        Assert.IsFalse(r.StructuredContent!.Value.GetProperty("valid").GetBoolean());
        Assert.IsEmpty(f.Probe.Reads);
    }

    [TestMethod]
    public void PromptDirectsToPreview()
    {
        var prompt = DevKitPrompts.ScaffoldDialog("create a reason dialog");
        foreach (var key in new[] { "manage_ui", "validate", "GUID", "solution_name", "create a reason dialog" })
            StringAssert.Contains(prompt, key);
    }
}
