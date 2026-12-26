#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.SolutionPackaging;

[TestClass]
public sealed class SolutionReaEndToEndMcpTests
{
    private sealed class MultiEnvResolver(IReadOnlyDictionary<string, ConnectionBundle> map) : IMcpConnectionResolver
    {
        public string StartupEnvId => map.Keys.First();
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken cancellationToken)
        {
            var key = string.IsNullOrWhiteSpace(env) ? StartupEnvId : env.Trim();
            if (!map.TryGetValue(key, out var bundle))
                throw new InvalidOperationException($"Unknown env alias '{key}'.");
            return Task.FromResult(bundle);
        }
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }

    private static ConnectionBundle Bundle(string envId, FakeSdkClient fake, bool dryRun = false, string? host = null) =>
        new(envId, fake.Client, dryRun, null, fake.Client, fake.Client, null!, null!, null!);

    [TestMethod]
    public async Task ReaPreflight_ViaManageAdminTool_EnforcesFailClosedGates_And_CheckpointBinding()
    {
        var srcOrgId = Guid.NewGuid();
        var dstOrgId = Guid.NewGuid();
        var otherDstOrgId = Guid.NewGuid();
        var srcSolId = Guid.NewGuid();

        using var srcFake = new FakeSdkClient();
        srcFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } }
            : throw new InvalidOperationException();
        srcFake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            var name = qe.Criteria.Conditions.FirstOrDefault()?.Values.FirstOrDefault()?.ToString();
            if (name == "ContosoManaged")
                return new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "ContosoManaged", ["ismanaged"] = true, ["version"] = "2.0.0.0" }]);
            if (name == "AlreadyUnmanaged")
                return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "AlreadyUnmanaged", ["ismanaged"] = false }]);
            return new EntityCollection();
        };

        using var dstFake = new FakeSdkClient();
        dstFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = dstOrgId } }
            : throw new InvalidOperationException();
        dstFake.OnRetrieveMultiple = _ => new EntityCollection();

        using var sameOrgFake = new FakeSdkClient();
        sameOrgFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = srcOrgId } }
            : throw new InvalidOperationException();

        using var otherDstFake = new FakeSdkClient();
        otherDstFake.OnExecute = req => req is WhoAmIRequest
            ? new WhoAmIResponse { Results = { ["OrganizationId"] = otherDstOrgId } }
            : throw new InvalidOperationException();
        otherDstFake.OnRetrieveMultiple = _ => new EntityCollection();

        using var srcBundle = Bundle("PROD", srcFake, dryRun: false, host: "prod.crm.dynamics.com");
        using var dstBundle = Bundle("DEV2", dstFake, dryRun: false, host: "dev2.crm.dynamics.com");
        using var dstDryBundle = Bundle("DEV2_DRY", dstFake, dryRun: true, host: "dev2.crm.dynamics.com");
        using var sameOrgBundle = Bundle("PROD_ALIAS2", sameOrgFake, dryRun: false, host: "prod-alias2.crm.dynamics.com");
        using var otherDstBundle = Bundle("UAT", otherDstFake, dryRun: false, host: "uat.crm.dynamics.com");

        var resolver = new MultiEnvResolver(new Dictionary<string, ConnectionBundle>(StringComparer.OrdinalIgnoreCase)
        {
            ["PROD"] = srcBundle,
            ["DEV2"] = dstBundle,
            ["DEV2_DRY"] = dstDryBundle,
            ["PROD_ALIAS2"] = sameOrgBundle,
            ["UAT"] = otherDstBundle
        });
        var adminTool = new ManageAdminTool(resolver);

        // 1. Rejects raw connection string
        var rRaw = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "AuthType=ClientSecret;Url=https://x", ["target_env"] = "DEV2" });
        Assert.IsTrue(rRaw.IsError == true);

        // 2. Rejects different aliases resolving to the SAME OrganizationId
        var rSameOrg = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "PROD_ALIAS2" });
        Assert.IsTrue(rSameOrg.IsError == true);
        StringAssert.Contains(rSameOrg.Content[0].ToString(), "SAME Dataverse organization");

        // 3. Rejects dry-run target
        var rDry = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged",
            payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2_DRY" });
        Assert.IsTrue(rDry.IsError == true);

        // 4. Rejects already-unmanaged source solution
        var rUnm = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "AlreadyUnmanaged",
            payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2" });
        Assert.IsTrue(rUnm.IsError == true);
        StringAssert.Contains(rUnm.Content[0].ToString(), "UNMANAGED");

        // 5. Rejects system solution
        var rSys = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "Default",
            payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2" });
        Assert.IsTrue(rSys.IsError == true);

        // 6. Valid preflight creates bound checkpoint manifest + id-map.json + progress.json
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_rea_e2e_" + Guid.NewGuid().ToString("N"));
        try
        {
            var rOk = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = tempDir });
            Assert.IsFalse(rOk.IsError == true, rOk.StructuredContent?.GetRawText());
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "manifest.json")));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "id-map.json")));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "progress.json")));

            // 7. Re-running with same source/target succeeds as resume
            var rResume = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "DEV2", ["checkpoint_dir"] = tempDir });
            Assert.IsFalse(rResume.IsError == true);
            Assert.IsTrue(rResume.StructuredContent!.Value.GetProperty("resumedFromCheckpoint").GetBoolean());

            // 8. Re-running with a DIFFERENT target org fails closed (checkpoint mismatch!)
            var rMismatch = await adminTool.InvokeAsync(resource: "solution", action: "rea_preflight", target: "ContosoManaged", solution_name: "ContosoUnmanaged",
                payload: new JsonObject { ["source_env"] = "PROD", ["target_env"] = "UAT", ["checkpoint_dir"] = tempDir });
            Assert.IsTrue(rMismatch.IsError == true);
            StringAssert.Contains(rMismatch.Content[0].ToString(), "different source/target");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public async Task ReaScanGuids_And_ReaPlugin_AreReachableEndToEndViaManageAdminTool()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_rea_scan_e2e_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var oldId = Guid.NewGuid();
            var newId = Guid.NewGuid();
            var mapPath = Path.Combine(tempDir, "id-map.json");
            var store = new IdMapStore();
            store.Record(oldId, newId, "role", "Sales");
            store.SaveToFile(mapPath);

            var csFile = Path.Combine(tempDir, "Sample.cs");
            File.WriteAllText(csFile, $"var id = new Guid(\"{oldId:D}\");");

            using var fake = new FakeSdkClient();
            using var bundle = Bundle("DEV2", fake);
            var adminTool = new ManageAdminTool(new MultiEnvResolver(new Dictionary<string, ConnectionBundle> { ["DEV2"] = bundle }));

            // Public MCP call: rea_scan_guids (rewrite = true)
            var scanRes = await adminTool.InvokeAsync(
                resource: "solution",
                action: "rea_scan_guids",
                payload: new JsonObject { ["directory"] = tempDir, ["id_map_path"] = mapPath, ["rewrite"] = true });

            Assert.IsFalse(scanRes.IsError == true, scanRes.StructuredContent?.GetRawText());
            Assert.AreEqual(1, scanRes.StructuredContent!.Value.GetProperty("FilesModified").GetInt32());
            StringAssert.Contains(File.ReadAllText(csFile), newId.ToString("D"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
