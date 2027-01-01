#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Phase1PublisherSolutionTests
{
    [TestMethod]
    public async Task PublisherListCreateUpdateAndValidation()
    {
        using var fake = new FakeSdkClient();
        var pubId = Guid.NewGuid();
        var created = new List<Entity>();
        var updated = new List<Entity>();
        var publishers = new List<Entity>
        {
            new("publisher", pubId)
            {
                ["uniquename"] = "ContosoPub",
                ["friendlyname"] = "Contoso Publisher",
                ["customizationprefix"] = "cnt",
                ["customizationoptionvalueprefix"] = 10000,
                ["isreadonly"] = false
            },
            new("publisher", Guid.NewGuid())
            {
                ["uniquename"] = "MicrosoftCorporation",
                ["friendlyname"] = "Microsoft",
                ["customizationprefix"] = "msdyn",
                ["customizationoptionvalueprefix"] = 10000,
                ["isreadonly"] = true
            }
        };

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName == "publisher" ? new EntityCollection(publishers) : new EntityCollection();
        };
        fake.OnCreate = e =>
        {
            created.Add(e);
            return Guid.NewGuid();
        };
        fake.OnUpdate = e => updated.Add(e);

        var conn = CreateBundle(fake);
        var router = new ManageAdminTool(new SingleResolver(conn));

        // List excludes Microsoft by default
        var listRes = await router.InvokeAsync(resource: "publisher", action: "list");
        Assert.IsFalse(listRes.IsError == true);
        Assert.AreEqual(1, listRes.StructuredContent!.Value.GetProperty("totalCount").GetInt32());

        // Reject reserved prefix
        var badPrefix = await router.InvokeAsync(resource: "publisher", action: "create",
            payload: new JsonObject { ["display_name"] = "Bad", ["prefix"] = "mscrm" });
        Assert.IsTrue(badPrefix.IsError == true);

        // Create valid publisher
        var createRes = await router.InvokeAsync(resource: "publisher", action: "create",
            payload: new JsonObject { ["display_name"] = "Acme Corp", ["prefix"] = "acme", ["description"] = "Core" });
        Assert.IsFalse(createRes.IsError == true);
        Assert.AreEqual("created", createRes.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(1, created.Count);
        Assert.AreEqual("acme", created[0]["customizationprefix"]);

        // Reject immutable prefix on update
        var badUpdate = await router.InvokeAsync(resource: "publisher", action: "update", target: "cnt",
            payload: new JsonObject { ["prefix"] = "xyz" });
        Assert.IsTrue(badUpdate.IsError == true);

        // Valid update
        var updateRes = await router.InvokeAsync(resource: "publisher", action: "update", target: "cnt",
            payload: new JsonObject { ["display_name"] = "Contoso Updated" });
        Assert.IsFalse(updateRes.IsError == true);
        Assert.AreEqual("updated", updateRes.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(1, updated.Count);
    }

    [TestMethod]
    public async Task SolutionCreateExportCloneAndElicitedDelete()
    {
        using var fake = new FakeSdkClient();
        var pubId = Guid.NewGuid();
        var solId = Guid.NewGuid();
        var created = new List<Entity>();
        var deleted = new List<(string Entity, Guid Id)>();
        var executed = new List<OrganizationRequest>();

        var pub = new Entity("publisher", pubId)
        {
            ["uniquename"] = "ContosoPub",
            ["friendlyname"] = "Contoso Publisher",
            ["customizationprefix"] = "cnt",
            ["customizationoptionvalueprefix"] = 10000,
            ["isreadonly"] = false
        };
        var sol = new Entity("solution", solId)
        {
            ["uniquename"] = "ContractMgmt",
            ["friendlyname"] = "Contract Management",
            ["version"] = "1.0.0.0",
            ["ismanaged"] = false,
            ["publisherid"] = new EntityReference("publisher", pubId)
        };
        var defaultSol = new Entity("solution", Guid.NewGuid())
        {
            ["uniquename"] = "Default",
            ["friendlyname"] = "Default Solution",
            ["version"] = "1.0.0.0",
            ["ismanaged"] = false
        };

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);
            var qe = (QueryExpression)q;
            if (qe.EntityName == "publisher")
                return new EntityCollection([pub]);
            if (qe.EntityName == "solution")
            {
                if (qe.Criteria.Conditions.Any(c => c.AttributeName == "parentsolutionid"))
                    return new EntityCollection();
                if (qe.Criteria.Conditions.Any(c => c.AttributeName == "uniquename" && c.Values.Contains("NewApp")))
                    return new EntityCollection();
                return new EntityCollection([sol, defaultSol]);
            }
            return new EntityCollection();
        };
        fake.OnCreate = e =>
        {
            created.Add(e);
            return Guid.NewGuid();
        };
        fake.OnDelete = (entity, id) => deleted.Add((entity, id));
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            executed.Add(req);
            if (req is ExportSolutionRequest)
                return new ExportSolutionResponse { Results = { ["ExportSolutionFile"] = new byte[] { 0x50, 0x4B, 0x05, 0x06 } } };
            if (req is CloneAsPatchRequest)
                return new CloneAsPatchResponse { Results = { ["SolutionId"] = Guid.NewGuid() } };
            return new OrganizationResponse();
        };

        var conn = CreateBundle(fake);
        var router = new ManageAdminTool(new SingleResolver(conn));

        // Create unmanaged solution
        var createRes = await router.InvokeAsync(resource: "solution", action: "create",
            payload: new JsonObject { ["display_name"] = "New App", ["unique_name"] = "NewApp", ["publisher"] = "cnt" });
        Assert.IsFalse(createRes.IsError == true);
        Assert.AreEqual("created", createRes.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(1, created.Count);

        // Export solution to temp workspace
        var tempDir = Path.Combine(Path.GetTempPath(), $"devkit-sol-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var exportRes = await SolutionManagement.RunAsync(conn, "export", "ContractMgmt",
                McpPayload.From(new JsonObject { ["managed"] = false }),
                () => Task.FromResult<string?>(tempDir), null, CancellationToken.None);
            Assert.IsFalse(exportRes.IsError == true);
            var savedPath = exportRes.StructuredContent!.Value.GetProperty("savedPath").GetString();
            Assert.IsTrue(!string.IsNullOrWhiteSpace(savedPath) && File.Exists(savedPath));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }

        // Clone patch (requires Elicitation confirmation)
        var cloneRes = await SolutionManagement.RunAsync(conn, "clone_patch", "ContractMgmt",
            McpPayload.From(null), () => Task.FromResult<string?>(null),
            (_, _) => Task.FromResult(new ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, JsonElement> { ["confirmClonePatch"] = JsonDocument.Parse("true").RootElement }
            }), CancellationToken.None);
        Assert.IsFalse(cloneRes.IsError == true);
        Assert.AreEqual("cloned", cloneRes.StructuredContent!.Value.GetProperty("status").GetString());

        // Block deleting Default solution
        var delDefault = await router.InvokeAsync(resource: "solution", action: "delete", target: "Default");
        Assert.IsTrue(delDefault.IsError == true);

        // Delete preview (server-level dry-run)
        var dryConn = CreateBundle(fake, dryRun: true);
        var delPreview = await SolutionManagement.RunAsync(dryConn, "delete", "ContractMgmt",
            McpPayload.From(null), () => Task.FromResult<string?>(null), null, CancellationToken.None);
        Assert.IsFalse(delPreview.IsError == true);
        Assert.AreEqual("not_executed", delPreview.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(0, deleted.Count);

        // Delete confirmed via 2FA Elicitation (writes fail-closed manifest backup)
        var backupTempDir = Path.Combine(Path.GetTempPath(), $"devkit-sol-del-{Guid.NewGuid():N}");
        Directory.CreateDirectory(backupTempDir);
        try
        {
            var delMismatch = await SolutionManagement.RunAsync(conn, "delete", "ContractMgmt",
                McpPayload.From(null),
                () => Task.FromResult<string?>(backupTempDir),
                (_, _) => Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        ["confirmDeleteSolution"] = JsonSerializer.Deserialize<JsonElement>("true"),
                        ["confirmSolutionName"] = JsonSerializer.Deserialize<JsonElement>("\"WrongName\"")
                    }
                }),
                CancellationToken.None);
            Assert.IsFalse(delMismatch.IsError == true);
            Assert.AreEqual("confirmation_text_mismatch", delMismatch.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(0, deleted.Count);

            var delAccepted = await SolutionManagement.RunAsync(conn, "delete", "ContractMgmt",
                McpPayload.From(null),
                () => Task.FromResult<string?>(backupTempDir),
                (_, _) => Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        ["confirmDeleteSolution"] = JsonSerializer.Deserialize<JsonElement>("true"),
                        ["confirmSolutionName"] = JsonSerializer.Deserialize<JsonElement>("\"ContractMgmt\"")
                    }
                }),
                CancellationToken.None);
            Assert.IsFalse(delAccepted.IsError == true);
            Assert.AreEqual("deleted", delAccepted.StructuredContent!.Value.GetProperty("status").GetString());
            var backupPath = delAccepted.StructuredContent!.Value.GetProperty("backupPath").GetString();
            Assert.IsTrue(!string.IsNullOrWhiteSpace(backupPath) && File.Exists(backupPath), $"Expected manifest backup at {backupPath}");
            Assert.AreEqual(1, deleted.Count);
        }
        finally
        {
            if (Directory.Exists(backupTempDir)) Directory.Delete(backupTempDir, true);
        }
    }

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://wu01-test.example.invalid");
        public string ConnectedOrgFriendlyName => "WU01 Test";
        public string ConnectedOrgUniqueName => "wu01test";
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
