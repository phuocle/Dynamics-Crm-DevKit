#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageEnvironmentVariable;

/// <summary>
/// DEVKIT-VARIABLES-001 tests: L500.1 secret_store (Azure Key Vault) &amp; datasource
/// connection_reference/parameter_key separation, L500.2 export_batch, validate_batch,
/// and apply_batch round-trip without leaking plaintext secrets.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ManageEnvironmentVariableToolTests_Step2
{
    private string _dir = "";

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_envvar_step2_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("mcp-dev", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null);
    }

    private static JsonElement Struct(CallToolResult r) =>
        JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    [TestMethod]
    public async Task ExportAndImportBatch_RoundTripsSecretKeyVaultRefAndDataSource_WithoutPlaintextSecret()
    {
        using var fake = new FakeSdkClient();
        var k1Id = Guid.NewGuid();
        var k2Id = Guid.NewGuid();
        var k3Id = Guid.NewGuid();
        const string kvLocator = "/subscriptions/sub1/resourceGroups/rg1/providers/Microsoft.KeyVault/vaults/Vault1/secrets/ApiKey";

        var defs = new List<Entity>
        {
            new("environmentvariabledefinition", k1Id) { ["schemaname"] = "dev_k1", ["displayname"] = "Secret K1", ["type"] = new OptionSetValue(100000005), ["secretstore"] = new OptionSetValue(0), ["defaultvalue"] = kvLocator },
            new("environmentvariabledefinition", k2Id) { ["schemaname"] = "dev_k2", ["displayname"] = "DS K2", ["type"] = new OptionSetValue(100000004), ["connectionreferenceid"] = "dev_ref1", ["parameterkey"] = "site" },
            // Per live proof: secretstore=0 can appear on String definitions -> must classify by Type first!
            new("environmentvariabledefinition", k3Id) { ["schemaname"] = "dev_k3", ["displayname"] = "Plain Str", ["type"] = new OptionSetValue(100000000), ["secretstore"] = new OptionSetValue(0), ["defaultvalue"] = "hello" }
        };
        var vals = new List<Entity>
        {
            new("environmentvariablevalue", Guid.NewGuid()) { ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", k1Id), ["value"] = kvLocator },
            new("environmentvariablevalue", Guid.NewGuid()) { ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", k3Id), ["value"] = "world" }
        };

        fake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } }
            : new OrganizationResponse();
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "role")
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (qe.EntityName == "environmentvariabledefinition") return new EntityCollection(defs);
            if (qe.EntityName == "environmentvariablevalue") return new EntityCollection(vals);
            return new EntityCollection();
        };

        var exportPath = Path.Combine(_dir, "envvars.json");
        var bundle = MakeBundle(fake);
        var exp = await EnvironmentVariableBatchOperations.ExportBatchAsync(bundle, null,
            McpPayload.From(new JsonObject { ["output_path"] = exportPath }), CancellationToken.None);

        Assert.IsFalse(exp.IsError == true, Text(exp));
        Assert.IsTrue(File.Exists(exportPath));
        var exportedVars = Struct(exp).GetProperty("variables").EnumerateArray().ToList();
        Assert.AreEqual(3, exportedVars.Count);

        var v1 = exportedVars.Single(v => v.GetProperty("schema_name").GetString() == "dev_k1");
        Assert.AreEqual("azure_key_vault", v1.GetProperty("secret_store").GetString());
        Assert.AreEqual(kvLocator, v1.GetProperty("secret_reference").GetString());
        Assert.AreEqual("(secret)", v1.GetProperty("value").GetString());

        var v2 = exportedVars.Single(v => v.GetProperty("schema_name").GetString() == "dev_k2");
        Assert.AreEqual("dev_ref1", v2.GetProperty("connection_reference").GetString());
        Assert.AreEqual("site", v2.GetProperty("parameter_key").GetString());

        var v3 = exportedVars.Single(v => v.GetProperty("schema_name").GetString() == "dev_k3");
        Assert.AreEqual(JsonValueKind.Null, v3.GetProperty("secret_store").ValueKind, "Must classify by Type first, not secretstore=0 on String.");

        // Re-applying exported JSON to identical target org -> no_changes (0 writes)
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;
        var reapply = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(bundle, "apply_batch", null,
            McpPayload.From(new JsonObject { ["file_path"] = exportPath }), CancellationToken.None);
        Assert.IsFalse(reapply.IsError == true, Text(reapply));
        Assert.AreEqual("no_changes", Struct(reapply).GetProperty("status").GetString());
        Assert.AreEqual(0, writes);
    }

    [TestMethod]
    public async Task BatchValidation_RejectsDuplicateKeysAndSchemaMixing_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var writes = 0;
        fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => writes++;

        var dupPayload = McpPayload.From(new JsonObject
        {
            ["variables"] = new JsonArray(
                new JsonObject { ["schema_name"] = "dev_a", ["type"] = "string", ["value"] = "1" },
                new JsonObject { ["schema_name"] = "DEV_A", ["type"] = "string", ["value"] = "2" })
        });
        var dupRes = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(MakeBundle(fake), "apply_batch", null, dupPayload, CancellationToken.None);
        Assert.IsTrue(dupRes.IsError == true);
        StringAssert.Contains(Text(dupRes), "validation failed");
        Assert.AreEqual(0, writes);

        var mixPayload = McpPayload.From(new JsonObject
        {
            ["variables"] = new JsonArray(
                new JsonObject { ["schema_name"] = "dev_bad", ["type"] = "secret", ["connection_reference"] = "dev_ref1" })
        });
        var mixRes = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(MakeBundle(fake), "apply_batch", null, mixPayload, CancellationToken.None);
        Assert.IsTrue(mixRes.IsError == true);
        Assert.AreEqual(0, writes);
    }
}
