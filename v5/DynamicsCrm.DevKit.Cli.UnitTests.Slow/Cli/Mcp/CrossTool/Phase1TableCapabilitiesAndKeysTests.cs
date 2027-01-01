#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Phase1TableCapabilitiesAndKeysTests
{
    [TestMethod]
    [DataRow("enable_capabilities", "table_options", "has_notes")]
    [DataRow("delete", "table_delete", "confirmDeleteTable")]
    public async Task TableArgumentErrorPointsToActionSpecificGuide(string action, string section, string marker)
    {
        using var fake = new FakeSdkClient();
        const string table = "ctr_contract";
        const string message = "Invalid metadata argument";
        fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = new[] { new EntityMetadata { LogicalName = table } } }
            },
            RetrieveEntityRequest => throw new ArgumentException(message),
            _ => throw new InvalidOperationException(request.RequestName)
        };
        var router = new ManageSchemaTool(new SingleResolver(CreateBundle(fake, dryRun: true)));
        var result = await router.InvokeAsync(resource: "table", action: action, entity_name: table,
            payload: action == "enable_capabilities" ? new JsonObject { ["has_notes"] = true } : null);

        Assert.IsTrue(result.IsError == true);
        var error = result.StructuredContent!.Value;
        Assert.AreEqual(message, error.GetProperty("error").GetString());
        const string guide = "docs://schema_tools_guide";
        var expected = $"read_instruction(name='{guide}', section='{section}')";
        StringAssert.Contains(error.GetProperty("hint").GetString(), expected);
        StringAssert.Contains(((TextContentBlock)result.Content[0]).Text, expected);

        var read = await new ReadInstructionTool().read_instruction(guide, section);
        Assert.IsFalse(read.IsError == true);
        var content = read.StructuredContent!.Value.GetProperty("content").GetString();
        StringAssert.Contains(content, $"\"action\":\"{action}\"");
        StringAssert.Contains(content, marker);
    }

    [TestMethod]
    public async Task EnableCapabilitiesRejectsFalseAndRequiresElicitation()
    {
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();

        var entityMeta = new EntityMetadata { LogicalName = "ctr_contract", MetadataId = Guid.NewGuid(), HasNotes = false, ChangeTrackingEnabled = false };
        fake.OnRetrieveMultiple = q => q is FetchExpression
            ? new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }])
            : new EntityCollection();
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } };
            if (req is RetrieveEntityRequest)
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } };
            executed.Add(req);
            if (req is UpdateEntityRequest update)
            {
                entityMeta.HasNotes = update.HasNotes;
                entityMeta.HasFeedback = update.HasFeedback;
                entityMeta.ChangeTrackingEnabled = update.Entity.ChangeTrackingEnabled;
                entityMeta.IsBusinessProcessEnabled = update.Entity.IsBusinessProcessEnabled;
                entityMeta.IsActivityParty = update.Entity.IsActivityParty;
            }
            return new OrganizationResponse();
        };

        var conn = CreateBundle(fake);
        var router = new ManageSchemaTool(new SingleResolver(conn));

        // Reject false
        var rejectFalse = await router.InvokeAsync(resource: "table", action: "enable_capabilities", entity_name: "ctr_contract",
            payload: new JsonObject { ["has_notes"] = false });
        Assert.IsTrue(rejectFalse.IsError == true);

        // Server-level dry-run preview
        var dryRouter = new ManageSchemaTool(new SingleResolver(CreateBundle(fake, dryRun: true)));
        var preview = await dryRouter.InvokeAsync(resource: "table", action: "enable_capabilities", entity_name: "ctr_contract",
            payload: new JsonObject { ["has_notes"] = true, ["change_tracking"] = true });
        Assert.IsFalse(preview.IsError == true);
        Assert.AreEqual("not_executed", preview.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, executed.Count);

        // Declined elicitation does not mutate
        var declined = await TableCapabilitiesOperation.RunAsync(conn, "ctr_contract", null,
            McpPayload.From(new JsonObject { ["has_notes"] = true }),
            (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }),
            CancellationToken.None);
        Assert.IsFalse(declined.IsError == true);
        Assert.AreEqual("confirmation_declined", declined.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.IsFalse(declined.StructuredContent!.Value.GetProperty("executed").GetBoolean());
        Assert.AreEqual(0, executed.Count);

        // Accepted elicitation updates entity and publishes (including feedback, BPF, sending email)
        var accepted = await TableCapabilitiesOperation.RunAsync(conn, "ctr_contract", null,
            McpPayload.From(new JsonObject
            {
                ["has_notes"] = true,
                ["has_feedback"] = true,
                ["change_tracking"] = true,
                ["is_bpf_enabled"] = true,
                ["is_sending_email_enabled"] = true
            }),
            (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement>
                {
                    ["confirmEnableTableCapabilities"] = JsonSerializer.Deserialize<JsonElement>("true")
                }
            }),
            CancellationToken.None);
        Assert.IsFalse(accepted.IsError == true);
        Assert.AreEqual("enabled", accepted.StructuredContent!.Value.GetProperty("status").GetString());
        var updateReq = executed.OfType<UpdateEntityRequest>().Single();
        Assert.AreEqual(true, updateReq.HasNotes);
        Assert.AreEqual(true, updateReq.HasFeedback);
        Assert.AreEqual(true, updateReq.Entity.ChangeTrackingEnabled);
        Assert.AreEqual(true, updateReq.Entity.IsBusinessProcessEnabled);
        Assert.AreEqual(true, updateReq.Entity.IsActivityParty);
    }

    [TestMethod]
    public async Task CompositeAlternateKeyListCreateDeleteAndTypeValidation()
    {
        using var fake = new FakeSdkClient();
        var executed = new List<OrganizationRequest>();

        var existingKey = new EntityKeyMetadata
        {
            LogicalName = "ctr_code_key",
            SchemaName = "ctr_Code_Key",
            DisplayName = new Label("Code Key", 1033),
            KeyAttributes = ["ctr_code"]
        };
        var entityMeta = new EntityMetadata
        {
            LogicalName = "ctr_contract",
            MetadataId = Guid.NewGuid()
        };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Keys))!
            .SetValue(entityMeta, new[] { existingKey });
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!
            .SetValue(entityMeta, new AttributeMetadata[]
            {
                new StringAttributeMetadata { LogicalName = "ctr_code" },
                new IntegerAttributeMetadata { LogicalName = "ctr_year" },
                new MemoAttributeMetadata { LogicalName = "ctr_notes" }
            });

        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
                return new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } };
            if (req is RetrieveEntityRequest)
                return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } };
            executed.Add(req);
            if (req is CreateEntityKeyRequest)
                return new CreateEntityKeyResponse { Results = { ["EntityKeyId"] = Guid.NewGuid() } };
            return new OrganizationResponse();
        };

        var conn = CreateBundle(fake);
        var router = new ManageSchemaTool(new SingleResolver(conn));

        // List keys
        var listRes = await router.InvokeAsync(resource: "key", action: "list", entity_name: "ctr_contract");
        Assert.IsFalse(listRes.IsError == true);
        Assert.AreEqual(1, listRes.StructuredContent!.Value.GetProperty("totalCount").GetInt32());

        // Reject Memo column in alternate key
        var badType = await router.InvokeAsync(resource: "key", action: "create", entity_name: "ctr_contract",
            payload: new JsonObject
            {
                ["display_name"] = "Invalid Memo Key",
                ["key_attributes"] = new JsonArray("ctr_code", "ctr_notes")
            });
        Assert.IsTrue(badType.IsError == true);

        // Create composite 2-column alternate key
        var createRes = await router.InvokeAsync(resource: "key", action: "create", entity_name: "ctr_contract",
            payload: new JsonObject
            {
                ["display_name"] = "Code And Year",
                ["schema_name"] = "ctr_code_year_key",
                ["key_attributes"] = new JsonArray("ctr_code", "ctr_year")
            });
        Assert.IsFalse(createRes.IsError == true);
        Assert.AreEqual("created", createRes.StructuredContent!.Value.GetProperty("status").GetString());
        var createReq = executed.OfType<CreateEntityKeyRequest>().Single();
        CollectionAssert.AreEqual(new[] { "ctr_code", "ctr_year" }, createReq.EntityKey.KeyAttributes);

        // Delete preview (server-level dry-run)
        var dryRouter = new ManageSchemaTool(new SingleResolver(CreateBundle(fake, dryRun: true)));
        var delPreview = await dryRouter.InvokeAsync(resource: "key", action: "delete", entity_name: "ctr_contract", name: "ctr_code_key");
        Assert.IsFalse(delPreview.IsError == true);
        Assert.AreEqual("not_executed", delPreview.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, executed.OfType<DeleteEntityKeyRequest>().Count());

        // Delete live (requires Elicitation confirmation)
        var delLive = ManageEntityKeyTool.Run(conn, "delete", "ctr_contract", "ctr_code_key", null, McpPayload.From(null), CancellationToken.None,
            (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement> { ["confirmDeleteAlternateKey"] = JsonDocument.Parse("true").RootElement }
            }));
        Assert.IsFalse(delLive.IsError == true);
        Assert.AreEqual("deleted", delLive.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(1, executed.OfType<DeleteEntityKeyRequest>().Count());
    }

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://wu02-test.example.invalid");
        public string ConnectedOrgFriendlyName => "WU02 Test";
        public string ConnectedOrgUniqueName => "wu02test";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }

    private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
