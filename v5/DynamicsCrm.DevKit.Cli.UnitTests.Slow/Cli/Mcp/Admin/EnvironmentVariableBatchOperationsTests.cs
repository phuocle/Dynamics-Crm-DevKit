#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class EnvironmentVariableBatchOperationsTests
{
    private string _dir = "";

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "devkit-envvar-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static Entity MakeDef(Guid id, string schema, int typeCode, string? defVal = null, string? desc = null, int? secretStore = null, string? connRef = null, string? paramKey = null)
    {
        var e = new Entity("environmentvariabledefinition", id);
        e["schemaname"] = schema;
        e["displayname"] = schema;
        e["type"] = new OptionSetValue(typeCode);
        if (defVal != null) e["defaultvalue"] = defVal;
        if (desc != null) e["description"] = desc;
        if (secretStore.HasValue) e["secretstore"] = new OptionSetValue(secretStore.Value);
        if (connRef != null) e["connectionreferenceid"] = connRef;
        if (paramKey != null) e["parameterkey"] = paramKey;
        return e;
    }

    private static Entity MakeVal(Guid defId, string value)
    {
        var e = new Entity("environmentvariablevalue", Guid.NewGuid());
        e["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", defId);
        e["value"] = value;
        return e;
    }

    [TestMethod]
    public async Task ExportBatchAsync_MasksSecretsPreservesKeyVaultAndWritesFile()
    {
        var fake = new FakeSdkClient();
        var sId = Guid.NewGuid();
        var secId = Guid.NewGuid();
        var dsId = Guid.NewGuid();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role") { ["name"] = "System Administrator" } });
            var qe = (QueryExpression)q;
            return qe.EntityName switch
            {
                "environmentvariabledefinition" => new EntityCollection(new List<Entity>
                {
                    MakeDef(sId, "new_str", 100000000, "hello", "desc"),
                    MakeDef(secId, "new_sec", 100000005, "supersecret", secretStore: 0),
                    MakeDef(dsId, "new_ds", 100000004, connRef: "new_connref", paramKey: "dataset")
                }),
                "environmentvariablevalue" => new EntityCollection(new List<Entity>
                {
                    MakeVal(sId, "world"),
                    MakeVal(secId, "https://myvault.vault.azure.net/secrets/api-key")
                }),
                _ => new EntityCollection()
            };
        };

        var outFile = Path.Combine(_dir, "export", "vars.json");
        var payload = McpPayload.From(JsonNode.Parse($$"""{"output_path": {{System.Text.Json.JsonSerializer.Serialize(outFile)}}}""") as JsonObject);
        var res = await EnvironmentVariableBatchOperations.ExportBatchAsync(MakeBundle(fake), null, payload, CancellationToken.None);
        Assert.IsFalse(res.IsError == true);
        Assert.IsTrue(File.Exists(outFile));
        var json = await File.ReadAllTextAsync(outFile);
        Assert.IsFalse(json.Contains("supersecret", StringComparison.Ordinal));
        Assert.IsTrue(json.Contains("azure_key_vault", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ValidateOrApplyBatchAsync_CoversValidationErrorsDryRunAndApply()
    {
        var fake = new FakeSdkClient();
        var existingId = Guid.NewGuid();
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role") { ["name"] = "System Administrator" } });
            var qe = (QueryExpression)q;
            return qe.EntityName switch
            {
                "environmentvariabledefinition" => new EntityCollection(new List<Entity>
                {
                    MakeDef(existingId, "new_existing", 100000000, "old")
                }),
                "environmentvariablevalue" => new EntityCollection(new List<Entity>
                {
                    MakeVal(existingId, "val1")
                }),
                "systemuserroles" => new EntityCollection(new List<Entity> { new("systemuserroles") }),
                "role" => new EntityCollection(new List<Entity> { new("role") { ["name"] = "System Administrator" } }),
                _ => new EntityCollection()
            };
        };
        fake.OnExecute = req => req is WhoAmIRequest ? new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } } : new OrganizationResponse();

        // Missing file
        var rMissFile = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(
            MakeBundle(fake), "validate_batch", null,
            McpPayload.From(JsonNode.Parse("""{"file_path":"Z:\\does_not_exist.json"}""") as JsonObject), CancellationToken.None);
        Assert.IsTrue(rMissFile.IsError == true);

        // Empty variables
        var rEmpty = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(
            MakeBundle(fake), "validate_batch", null,
            McpPayload.From(JsonNode.Parse("""{"variables":[]}""") as JsonObject), CancellationToken.None);
        Assert.IsTrue(rEmpty.IsError == true);

        // All schema validation error branches in one batch
        var badBatch = McpPayload.From(JsonNode.Parse("""
            {"variables": [
                "not-an-obj",
                {"display_name": "no schema"},
                {"schema_name": "dup_key", "type": "string"},
                {"schema_name": "dup_key", "type": "string"},
                {"schema_name": "bad_type", "type": "imaginary"},
                {"schema_name": "bad_store", "type": "secret", "secret_store": "aws"},
                {"schema_name": "sec_on_str", "type": "string", "secret_store": "azure_key_vault"},
                {"schema_name": "ds_on_str", "type": "string", "connection_reference": "c"},
                {"schema_name": "ds_on_sec", "type": "secret", "connection_reference": "c"}
            ]}
            """) as JsonObject);
        var rBad = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(MakeBundle(fake), "validate_batch", null, badBatch, CancellationToken.None);
        Assert.IsTrue(rBad.IsError == true);

        // Target org validation errors (missing type on create, immutable type change, secret_store on non-secret)
        var targetErrBatch = McpPayload.From(JsonNode.Parse("""
            {"variables": [
                {"schema_name": "new_missing_type", "default_value": "x"},
                {"schema_name": "new_existing", "type": "number"},
                {"schema_name": "new_existing", "type": "string"}
            ]}
            """) as JsonObject);
        var rTargetErr = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(MakeBundle(fake), "validate_batch", null, targetErrBatch, CancellationToken.None);
        Assert.IsTrue(rTargetErr.IsError == true);

        // Valid validate_batch (1 create, 1 update, 1 unchanged)
        var validFile = Path.Combine(_dir, "valid.json");
        await File.WriteAllTextAsync(validFile, """
            {"variables": [
                {"schema_name": "new_brand_new", "type": "string", "default_value": "abc", "value": "xyz"},
                {"schema_name": "new_existing", "default_value": "new_default", "value": "val2"}
            ]}
            """);
        var filePayload = McpPayload.From(JsonNode.Parse($$"""{"file_path": {{System.Text.Json.JsonSerializer.Serialize(validFile)}}}""") as JsonObject);
        var rVal = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(MakeBundle(fake), "validate_batch", null, filePayload, CancellationToken.None);
        Assert.IsFalse(rVal.IsError == true);

        // Dry-run apply_batch
        var rDry = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(MakeBundle(fake, dryRun: true), "apply_batch", null, filePayload, CancellationToken.None);
        Assert.IsFalse(rDry.IsError == true);

        // No-changes apply_batch
        var noChange = McpPayload.From(JsonNode.Parse("""{"variables": [{"schema_name": "new_existing", "default_value": "old", "value": "val1"}]}""") as JsonObject);
        var rNoChange = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(MakeBundle(fake), "apply_batch", null, noChange, CancellationToken.None);
        Assert.IsFalse(rNoChange.IsError == true);
    }
}
