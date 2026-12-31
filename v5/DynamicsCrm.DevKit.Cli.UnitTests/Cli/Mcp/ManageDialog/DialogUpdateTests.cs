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

internal sealed class DialogOrgInfo : IMcpConnectionInfo
{
    public Uri ConnectedOrgUri => new("https://dialog.example.invalid");
    public string ConnectedOrgUniqueName => "testdialog";
    public string ConnectedOrgFriendlyName => "Test";
    public Version ConnectedOrgVersion => new(9, 2);
    public Guid TenantId => Guid.Empty;
    public string EnvironmentId => "env-test";
}

[TestClass]
public sealed class DialogUpdateTests
{
    private readonly AuthoringFixture f = new();
    private readonly string root = Directory.CreateTempSubdirectory("dialog-test-").FullName;
    private readonly JsonObject spec = DialogCompilerTests.Spec;
    private Entity Published => f.Org.Published!;
    private string original = null!;
    private const string Name = "Lý do từ chối";
    private const string Solution = "all_in_one";
    private const string Label = "Thay đổi";
    private UpdateRequest? sent;

    [TestInitialize]
    public void Setup()
    {
        Assert.AreEqual("created", AuthoringFixture.Status(f.Create()));
        f.Service.Writes.Clear();
        original = Published.GetAttributeValue<string>("formxml");
        DialogCompilerTests.Field(spec)["label"] = Label;
        var message = f.Service.Message;
        f.Service.Message = request =>
        {
            if (request is not UpdateRequest update) return message(request);
            sent = update;
            f.Service.Writes.Add("update");
            var row = new Entity("systemform", f.Id) { RowVersion = (int.Parse(f.Org.Draft!.RowVersion) + 1).ToString() };
            foreach (var a in f.Org.Draft.Attributes) row[a.Key] = a.Value;
            foreach (var a in update.Target.Attributes) row[a.Key] = a.Value;
            f.Org.Draft = row;
            if (f.Failure == "timeout") throw new TimeoutException();
            if (f.Failure == "readback") row["name"] = "drift";
            return new UpdateResponse();
        };
    }

    [TestCleanup] public void Cleanup() => Directory.Delete(root, true);
    private CallToolResult Edit(bool publish = true) => f.Writer.Update(f.Id, "17", spec, Name, Solution, publish, root);
    private CallToolResult Undo(string path) => f.Writer.Undo(f.Id, "18", path, Solution, true, root);
    private static string Backup(CallToolResult result) => result.StructuredContent!.Value.GetProperty("backupPath").GetString()!;

    [TestMethod]
    public async Task DetailSpecCanBeReusedForReplacementWithoutAddingDirection()
    {
        using var workspace = WorkspaceFolderHelper.OverrideCurrentDirectory(root);
        var detail = (await f.Service.Run("detail", id: f.Id.ToString())).StructuredContent!.Value;
        Assert.IsTrue(detail.GetProperty("roundTripSafe").GetBoolean());
        Assert.AreEqual(0, detail.GetProperty("diagnostics").GetArrayLength());
        var version = detail.GetProperty("version").GetString()!;
        var exported = JsonNode.Parse(detail.GetProperty("spec").GetRawText())!.AsObject();
        var parameter = exported["parameters"]![0]!.AsObject();
        Assert.AreEqual("SafeString", parameter["type"]!.GetValue<string>());
        Assert.IsFalse(parameter.ContainsKey("direction"));

        var preview = (await f.Service.Run("validate", new()
        {
            ["spec"] = exported.DeepClone(), ["expected_version"] = version, ["include_formxml"] = true
        }, f.Id.ToString(), Name, Solution)).StructuredContent!.Value;
        Assert.IsTrue(preview.GetProperty("valid").GetBoolean(), preview.GetProperty("diagnostics").ToString());
        Assert.AreEqual(0, preview.GetProperty("unresolved").GetArrayLength());
        Assert.IsTrue(preview.GetProperty("canApply").GetBoolean());
        Assert.AreEqual(original, XElement.Parse(preview.GetProperty("formXml").GetString()!).ToString(SaveOptions.DisableFormatting));

        Task<CallToolResult> Replace() => f.Service.Run("update", new()
        {
            ["spec"] = exported.DeepClone(), ["expected_version"] = version
        }, f.Id.ToString(), Name, Solution);
        var unchanged = await Replace();
        Assert.AreEqual("unchanged", AuthoringFixture.Status(unchanged));
        Assert.IsEmpty(f.Service.Writes);
        DialogCompilerTests.Field(exported)["label"] = Label;
        var changed = await Replace();
        Assert.AreEqual("updated", AuthoringFixture.Status(changed));
        Assert.AreEqual(original.Replace("Lý do\"", Label + "\""), Published.GetAttributeValue<string>("formxml"));
        Assert.IsFalse(parameter.ContainsKey("direction"));
        var undo = await f.Service.Run("undo", new()
        {
            ["expected_version"] = changed.StructuredContent!.Value.GetProperty("version").GetString(),
            ["backup_path"] = Backup(changed)
        }, f.Id.ToString());
        Assert.AreEqual("restored", AuthoringFixture.Status(undo), undo.StructuredContent.ToString());
        Assert.AreEqual(original, Published.GetAttributeValue<string>("formxml"));
        CollectionAssert.AreEqual(new[] { "update", "publish", "update", "publish" }, f.Service.Writes);
    }

    [TestMethod]
    [DataRow("membership", "D8_SOLUTION")]
    [DataRow("versionnumber-only", "D8_CONFLICT")]
    [DataRow("draft-version", "D8_CONFLICT")]
    public async Task PreviewReflectsWriterRequirements(string scenario, string issue)
    {
        if (scenario == "membership") f.Linked = false;
        if (scenario == "versionnumber-only")
        {
            Published.RowVersion = null;
            Published["versionnumber"] = 17L;
        }
        if (scenario == "draft-version")
        {
            var draft = new Entity("systemform", f.Id) { RowVersion = "18" };
            foreach (var item in Published.Attributes) draft[item.Key] = item.Value;
            f.Org.Draft = draft;
        }
        var result = await f.Service.Run("validate", new() { ["spec"] = spec.DeepClone(), ["expected_version"] = "17" },
            f.Id.ToString(), Name, Solution);
        var preview = result.StructuredContent!.Value;
        Assert.IsFalse(preview.GetProperty("canApply").GetBoolean());
        StringAssert.Contains(preview.GetProperty("unresolved").ToString(), issue);
        Assert.AreEqual("blocked", AuthoringFixture.Status(Edit()));
        Assert.IsEmpty(f.Service.Writes);
    }

    [TestMethod]
    public void SameContentDoesNothing()
    {
        var r = f.Writer.Update(f.Id, "17", DialogCompilerTests.Spec, Name, Solution, true, root);
        Assert.AreEqual("unchanged", AuthoringFixture.Status(r));
        Assert.IsEmpty(f.Service.Writes);
        Assert.IsEmpty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
    }

    [TestMethod]
    public void StableIdsAndReversibleChange()
    {
        var result = Edit();
        Assert.AreEqual("updated", AuthoringFixture.Status(result), result.StructuredContent.ToString());
        Assert.AreEqual("17", sent!.Target.RowVersion);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, sent.ConcurrencyBehavior);
        Assert.AreEqual("formxml", sent.Target.Attributes.Keys.Single());
        Assert.AreEqual(original.Replace("Lý do\"", Label + "\""), Published.GetAttributeValue<string>("formxml"));
        var backup = Backup(result);
        Assert.IsTrue(File.Exists(backup));
        var undo = Undo(backup);
        Assert.AreEqual("restored", AuthoringFixture.Status(undo), undo.StructuredContent.ToString());
        Assert.AreNotEqual(backup, Backup(undo));
        Assert.IsTrue(File.Exists(Backup(undo)));
        Assert.AreEqual(original, Published.GetAttributeValue<string>("formxml"));
        CollectionAssert.AreEqual(new[] { "update", "publish", "update", "publish" }, f.Service.Writes);
        f.Service.Writes.Clear();
        Assert.AreEqual("blocked", AuthoringFixture.Status(Undo(backup)));
        Assert.IsEmpty(f.Service.Writes);
    }

    [TestMethod]
    [DataRow("protected")]
    [DataRow("draft")]
    [DataRow("version")]
    [DataRow("membership")]
    [DataRow("unsupported")]
    [DataRow("rename")]
    [DataRow("role")]
    [DataRow("parameter")]
    [DataRow("backup")]
    public void CannotOverwrite(string scenario)
    {
        switch (scenario)
        {
            case "protected": Published.Attributes.Remove("iscustomizable"); break;
            case "draft": f.Org.Draft = Probe.Row(); break;
            case "version": Published.RowVersion = "18"; break;
            case "membership": f.Linked = false; break;
            case "unsupported": Published["formxml"] = original.Replace("</form>", "<future/></form>"); break;
            case "rename": DialogCompilerTests.Field(spec)["id"] = "all_changed"; break;
            case "role": f.Service.Admin = false; break;
            case "parameter": spec.Remove("parameters"); break;
            case "backup": File.WriteAllText(Path.Combine(root, ".devkit"), "occupied"); break;
        }
        Assert.AreEqual("blocked", AuthoringFixture.Status(Edit()));
        Assert.IsEmpty(f.Service.Writes);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("content")]
    [DataRow("tool")]
    [DataRow("objectId")]
    [DataRow("resource")]
    [DataRow("environmentHost")]
    [DataRow("environment")]
    [DataRow("action")]
    [DataRow("schemaVersion")]
    [DataRow("drift")]
    [DataRow("outside")]
    [DataRow("traversal")]
    [DataRow("role")]
    public void UndoRequiresOriginalVerifiedBackup(string scenario)
    {
        var path = Backup(Edit());
        f.Service.Writes.Clear();
        switch (scenario)
        {
            case "role": f.Service.Admin = false; break;
            case "missing": File.Delete(path); break;
            case "outside": var copy = Path.Combine(root, "other.json"); File.Copy(path, copy); path = copy; break;
            case "traversal": path = Path.Combine(Path.GetDirectoryName(path)!, "..", "dialog", Path.GetFileName(path)); break;
            case "drift": Published["name"] = "Other"; break;
            default:
                var json = JsonNode.Parse(File.ReadAllText(path))!;
                if (scenario == "content") json["data"]!["name"] = "Changed";
                else json[scenario] = "foreign";
                File.WriteAllText(path, json.ToJsonString()); break;
        }
        Assert.AreEqual("blocked", AuthoringFixture.Status(Undo(path)));
        Assert.IsEmpty(f.Service.Writes);
    }

    [TestMethod]
    [DataRow("timeout", "update_unknown")]
    [DataRow("readback", "updated_readback_mismatch")]
    public void UnprovenPostimageCannotUndo(string failure, string expected)
    {
        f.Failure = failure;
        var result = Edit();
        Assert.AreEqual(expected, AuthoringFixture.Status(result));
        CollectionAssert.AreEqual(new[] { "update" }, f.Service.Writes);
        Assert.AreEqual("blocked", AuthoringFixture.Status(Undo(Backup(result))));
        Assert.AreEqual(1, f.Service.Writes.Count);
    }

    [TestMethod]
    public void SuppressedDraftCanBeReverted()
    {
        using (PublishHelper.SuppressPublish())
        {
            var r = Edit();
            Assert.AreEqual("updated_unpublished", AuthoringFixture.Status(r));
            Assert.AreEqual(original, Published.GetAttributeValue<string>("formxml"));
            Assert.AreEqual("restored_unpublished", AuthoringFixture.Status(Undo(Backup(r))));
        }
        CollectionAssert.AreEqual(new[] { "update", "update" }, f.Service.Writes);
        Assert.AreEqual(original, f.Org.Draft!.GetAttributeValue<string>("formxml"));
    }

    [TestMethod]
    public void CancelledBeforePreflight()
    {
        var writer = new DialogWriter(f.Service.Bundle, new CancellationToken(true));
        Assert.ThrowsExactly<OperationCanceledException>(() => writer.Update(f.Id, "17", spec, Name, Solution, true, root));
        Assert.IsEmpty(f.Service.Writes);
        Assert.IsEmpty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
    }

    [TestMethod]
    public async Task ReplacementPreviewRetainsNodeIdsAndBlocksUnexpectedContent()
    {
        async Task<JsonElement> Preview()
        {
            var r = await f.Service.Run("validate", new() { ["spec"] = spec.DeepClone(), ["include_formxml"] = true, ["expected_version"] = "17" },
                f.Id.ToString(), Name, Solution);
            return r.StructuredContent!.Value;
        }
        var result = await Preview();
        Assert.AreEqual(original.Replace("Lý do\"", Label + "\""), XElement.Parse(result.GetProperty("formXml").GetString()!).ToString(SaveOptions.DisableFormatting));
        Published["formxml"] = original.Replace("</form>", "<extra/></form>");
        var failed = await Preview();
        Assert.IsFalse(failed.GetProperty("valid").GetBoolean());
        Assert.IsFalse(failed.TryGetProperty("formXml", out _));
        Assert.IsEmpty(f.Service.Writes);
    }

    [TestMethod]
    public async Task ConcurrentReplacement()
    {
        var results = await Task.WhenAll(Task.Run(() => Edit()), Task.Run(() => Edit()));
        CollectionAssert.AreEquivalent(new[] { "blocked", "updated" }, results.Select(AuthoringFixture.Status).ToArray());
        CollectionAssert.AreEqual(new[] { "update", "publish" }, f.Service.Writes);
    }
}
