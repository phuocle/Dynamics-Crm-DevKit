using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Infrastructure;

[TestClass]
public sealed class WaveATokenOptimizationTests
{
    private readonly List<string> _tempDirs = new();

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var dir in _tempDirs)
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    private string CreateTempWorkspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "devkit-wavea-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    [TestMethod]
    public void ManageRecordRead_ManyMediumFieldsExceeding24Kb_CapsInlinePreviewBytesAndOffloadsFullRecord()
    {
        var id = Guid.NewGuid();
        var entity = new Entity("account", id);
        // 150 fields x 350 chars = ~55 KB total, every single field <= 500 chars
        for (var i = 0; i < 150; i++)
            entity[$"new_field_{i:D3}"] = new string((char)('a' + (i % 26)), 350);

        var accountMeta = TestMetadata.Entity("account", "Account", TestMetadata.String("name", "Name"));
        using var fake = new FakeSdkClient
        {
            OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = accountMeta } },
                _ => throw new InvalidOperationException(req.RequestName)
            },
            OnRetrieve = (_, _, _) => entity
        };
        var workspace = CreateTempWorkspace();
        var tool = new ManageRecordTool(fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            WorkspaceFolder = workspace,
            EnvironmentLabel = "test"
        };

        var result = tool.manage_record("read", "account", id.ToString());
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        var sc = result.StructuredContent!.Value;

        var filePath = sc.GetProperty("filePath").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(filePath));
        Assert.IsTrue(File.Exists(filePath), "Full record JSON should be written to disk.");

        var inlineFields = sc.GetProperty("fields");
        var inlineFieldsBytes = Encoding.UTF8.GetByteCount(inlineFields.GetRawText());
        Assert.IsLessThan(12 * 1024, inlineFieldsBytes, $"Inline fields should be capped near 8 KB budget, got {inlineFieldsBytes} bytes.");
        Assert.IsTrue(sc.TryGetProperty("fieldsOmittedCount", out var omittedProp) && omittedProp.GetInt32() > 0,
            "fieldsOmittedCount should report remaining fields omitted inline.");

        using var fileDoc = JsonDocument.Parse(File.ReadAllText(filePath!));
        var diskFields = fileDoc.RootElement.GetProperty("fields");
        Assert.AreEqual(150, diskFields.EnumerateObject().Count(), "Full file must preserve all 150 fields without loss.");
    }

    [TestMethod]
    public void CommandEntry_OmitsNullMetadataAndDefaultIsDisabled()
    {
        var entry = new CommandEntry
        {
            Name = "Mscrm.HomepageGrid.account.NewRecord",
            Entity = "account",
            Location = "main_grid",
            Sequence = 10,
            Hidden = false,
            IsDisabled = false
        };

        var json = JsonSerializer.SerializeToElement(entry);
        Assert.IsFalse(json.TryGetProperty("commandId", out _));
        Assert.IsFalse(json.TryGetProperty("uniqueName", out _));
        Assert.IsFalse(json.TryGetProperty("type", out _));
        Assert.IsFalse(json.TryGetProperty("onClickEventType", out _));
        Assert.IsFalse(json.TryGetProperty("visibilityType", out _));
        Assert.IsFalse(json.TryGetProperty("origin", out _));
        Assert.IsFalse(json.TryGetProperty("isDisabled", out _));
        Assert.IsTrue(json.TryGetProperty("hidden", out var h) && !h.GetBoolean());
    }

    [TestMethod]
    public void ConnectionGroupInfo_OmitsNullOptionalFields()
    {
        var info = new ConnectionGroupInfo
        {
            Env = "default",
            IsStartupDefault = true,
            Connected = false,
            AuthType = "ClientSecret",
            Url = "https://example.crm.dynamics.com",
            DryRun = false
        };

        var json = JsonSerializer.SerializeToElement(info);
        Assert.IsFalse(json.TryGetProperty("alias", out _));
        Assert.IsFalse(json.TryGetProperty("clientId", out _));
        Assert.IsFalse(json.TryGetProperty("username", out _));
        Assert.IsFalse(json.TryGetProperty("asUser", out _));
        Assert.IsFalse(json.TryGetProperty("impersonating", out _));
        Assert.IsFalse(json.TryGetProperty("source", out _));
        Assert.AreEqual("default", json.GetProperty("env").GetString());
    }

    [TestMethod]
    public void CustomControlCatalogDtos_OmitNullOptionalFieldsAndFalseRequired()
    {
        var def = new CustomControlDefinition(
            Guid.NewGuid(),
            "MscrmControls.Grid.GridControl",
            "1.0.0",
            "dataset",
            new[] { "SingleLine.Text" },
            new[]
            {
                new CustomControlProperty("value", "SingleLine.Text", null, new[] { "SingleLine.Text" }, "bound", false, null, Array.Empty<string>())
            },
            new[]
            {
                new CustomControlDataset("data-set", false, Array.Empty<CustomControlProperty>())
            },
            null);

        var json = JsonSerializer.SerializeToElement(def);
        Assert.IsFalse(json.TryGetProperty("manifestError", out _));
        var prop = json.GetProperty("properties")[0];
        Assert.IsFalse(prop.TryGetProperty("ofTypeGroup", out _));
        Assert.IsFalse(prop.TryGetProperty("defaultValue", out _));
        Assert.IsFalse(prop.TryGetProperty("required", out _));
        var ds = json.GetProperty("datasets")[0];
        Assert.IsFalse(ds.TryGetProperty("required", out _));
    }
}
