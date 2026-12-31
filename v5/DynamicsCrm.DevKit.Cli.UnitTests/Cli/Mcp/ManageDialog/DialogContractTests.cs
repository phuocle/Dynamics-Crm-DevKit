using DynamicsCrm.DevKit.Cli.Mcp.Resources;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using System.Text;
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


[TestClass]
public class DialogContractTests
{
    [TestMethod]
    public void DigestIgnoresIndentationButTracksIdentity()
    {
        var row = Probe.Row("all_reject_reason");
        var digest = DialogRecords.Digest(row);
        var xml = DialogFixtures.Gold;
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        Assert.AreEqual(digest, DialogRecords.Digest(row));
        xml.Descendants("control").First().SetAttributeValue("uniqueid", Guid.NewGuid());
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        Assert.AreNotEqual(digest, DialogRecords.Digest(row));
    }

    [TestMethod]
    public async Task NoElevationForImpersonatedConnection()
    {
        var f = new AuthoringFixture();
        f.Service.Impersonated = "Test Reader";
        f.Service.Admin = false;
        var result = await f.Service.Run("validate", DialogFixtures.Request["payload"]!.AsObject(), name: "Example", solution: "all_in_one", env: "test");
        StringAssert.Contains(result.StructuredContent.ToString(), "D8_ROLE");
        Assert.AreEqual("test", f.Service.Selected);
        Assert.AreEqual("blocked", AuthoringFixture.Status(f.Create()));
        Assert.IsEmpty(f.Service.Writes);
    }

    [TestMethod]
    public async Task DiscoveryAndInstructionGroups()
    {
        var schema = await new SchemaResources().DialogXmlSchema();
        Assert.AreEqual("schema", XElement.Parse(schema).Name.LocalName);
        CollectionAssert.Contains(McpServerHost.ToolResourceMap[nameof(ManageUiTool)], "dialogxml_schema");
        var tool = new ReadInstructionTool();
        foreach (var section in new[] { "intent,list_detail", "spec,controls,events,parameters", "lookup,wizard,pcf", "validate,create,publish,update_undo", "limitations,diagnostics,client_example" })
        {
            var result = await tool.read_instruction("docs://instructions_for_dialogxml", section);
            Assert.AreNotEqual(true, result.IsError, result.StructuredContent.ToString());
        }
        foreach (var key in new[] { "schema://dialogxml", "dialogxml", "dialogxml_schema" })
            StringAssert.Contains((await tool.read_instruction(key, "spec")).StructuredContent.ToString(), "schema://dialogxml");
    }

    [TestMethod]
    public async Task RuntimeInputSchema()
    {
        var services = new ServiceCollection();
        services.AddMcpServer().WithToolsFromAssembly(typeof(McpServerHost).Assembly);
        services.PostConfigure<McpServerOptions>(o => McpServerHost.ConfigureToolCatalog(o, McpServerHost.GetToolCatalog()));
        using var provider = services.BuildServiceProvider();
        var tools = provider.GetRequiredService<IOptions<McpServerOptions>>().Value.ToolCollection!;
        var ui = tools.Single(t => t.ProtocolTool.Name == "manage_ui").ProtocolTool;
        var properties = JsonNode.Parse(ui.InputSchema.GetRawText())!["properties"]!;
        StringAssert.Contains(properties["resource"]!.ToString(), "dialog");
        StringAssert.Contains(properties["action"]!.ToString(), "validate");
        var payloadObj = properties["payload"]!.AsObject();
        Assert.IsTrue(payloadObj["additionalProperties"]!.GetValue<bool>());
        var payload = payloadObj["properties"]!;
        foreach (var key in new[] { "spec", "expected_version", "include_formxml" })
            Assert.IsNotNull(payload[key], key);
        StringAssert.Contains(ui.Description, "list, detail, validate, create, publish, update, copy, delete, undo");
        var spec = payload["spec"]!.AsObject();
        Assert.IsTrue(spec["additionalProperties"]!.GetValue<bool>());
        CollectionAssert.AreEquivalent(new[] { 1 }, spec["properties"]!["version"]!["enum"]!.AsArray().Select(k => k!.GetValue<int>()).ToArray());
        StringAssert.Contains(payload["include_formxml"]!.ToString(), "dialog");
        StringAssert.Contains(ui.Description, "schema://dialogxml");

        // Specialized dialog keys and full DialogControl spec fields remain documented in docs://instructions_for_dialogxml.
        var guide = await new ReadInstructionTool().read_instruction(
            "docs://instructions_for_dialogxml",
            "list_detail, parameters, controls, publish");
        Assert.IsFalse(guide.IsError == true);
        var guideText = guide.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
        foreach (var token in new[] { "include_managed", "continuation_token", "include_spec", "expected_digest", "inout" })
            StringAssert.Contains(guideText, token);
    }

    [TestMethod]
    public async Task SummaryIsBoundedAndKeysAreCamelCase()
    {
        var row = Probe.Row("all_reject_reason");
        var probe = new Probe { Query = _ => new([row]) };
        var list = (await probe.Run("list")).StructuredContent!.Value;
        var item = list.GetProperty("items")[0];
        Assert.IsTrue(Encoding.UTF8.GetByteCount(item.GetRawText()) < 1024);
        Assert.IsTrue(item.TryGetProperty("formId", out _));
        Assert.IsFalse(item.TryGetProperty("formXml", out _));
        var detail = (await probe.Run("detail", id: row.Id.ToString())).StructuredContent!.Value;
        Assert.IsTrue(detail.GetProperty("roundTripSafe").GetBoolean());
        Assert.IsTrue(Encoding.UTF8.GetByteCount(detail.GetRawText()) < 4096);
        Assert.IsFalse(detail.TryGetProperty("formXml", out _));
        Assert.IsTrue(detail.TryGetProperty("spec", out _));
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    public async Task IsolatedPublicationContexts()
    {
        async Task<string> Create(bool suppress)
        {
            using var scope = suppress ? PublishHelper.SuppressPublish() : null;
            await Task.Yield();
            var f = new AuthoringFixture();
            return AuthoringFixture.Status(f.Create());
        }
        var states = await Task.WhenAll(Create(true), Create(false));
        CollectionAssert.AreEqual(new[] { "created_unpublished", "created" }, states);
        Assert.IsFalse(PublishHelper.IsPublishSuppressed);
    }

    [TestMethod]
    public void UnresolvedRemoteMetadataCannotInjectXml()
    {
        var spec = DialogCompilerTests.Spec;
        var c = DialogCompilerTests.Field(spec);
        c["kind"] = "lookup"; c.Remove("max_length");
        c["targets"] = JsonNode.Parse("""[{"entity":"team","default_view":"Missing"}]""");
        var issue = Assert.ThrowsExactly<DialogException>(() => DialogCompiler.Build(DialogCompiler.Parse(spec)));
        Assert.AreEqual("D8_VIEW", issue.Issue.Code);
        StringAssert.StartsWith(issue.Issue.Path, "/spec/tabs/0/sections/0/controls/0/targets");
    }
}
