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
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A;

/// <summary>
/// DEVKIT-UPGRADE-001 tests: preflight_upgrade, apply_upgrade (DeleteAndPromoteRequest),
/// stage_and_upgrade (StageAndUpgradeAsyncRequest / StageAndUpgradeRequest), and
/// uninstall (UninstallSolutionAsyncRequest) with dependency &amp; confirmation guards.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SolutionManagementBoostTests_Step2
{
    private string _dir = "";

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"devkit_sol_upg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = true)
    {
        var connInfo = FakeItEasy.A.Fake<IMcpConnectionInfo>();
        FakeItEasy.A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("mcp-dev", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    private static JsonElement Struct(CallToolResult r) =>
        JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    [TestMethod]
    public async Task PreflightAndApplyUpgrade_BlocksDependenciesMissingHoldingAndReverseVersion_ExecutesDeleteAndPromote()
    {
        using var fake = new FakeSdkClient();
        var solutions = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase)
        {
            ["Core"] = new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "Core", ["friendlyname"] = "Core", ["version"] = "1.0.0.0", ["ismanaged"] = true },
            ["Core_Upgrade"] = new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "Core_Upgrade", ["friendlyname"] = "Core", ["version"] = "2.0.0.0", ["ismanaged"] = true }
        };
        var dependencies = new List<Entity>
        {
            new("dependency", Guid.NewGuid()) { ["dependentcomponenttype"] = new OptionSetValue(1), ["dependentcomponentobjectid"] = Guid.NewGuid() }
        };
        var executed = new List<OrganizationRequest>();
        var promotedId = Guid.NewGuid();

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            var qe = (QueryExpression)q;
            if (qe.EntityName == "role")
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (qe.EntityName == "solution")
            {
                var name = qe.Criteria.Conditions.First(c => c.AttributeName == "uniquename").Values[0]?.ToString() ?? "";
                return solutions.TryGetValue(name, out var s) ? new EntityCollection([s]) : new EntityCollection();
            }
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is RetrieveDependenciesForUninstallRequest)
                return new RetrieveDependenciesForUninstallResponse { Results = { ["EntityCollection"] = new EntityCollection(dependencies) } };
            executed.Add(req);
            if (req is DeleteAndPromoteRequest)
                return new DeleteAndPromoteResponse { Results = { ["SolutionId"] = promotedId } };
            return new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);

        // Preflight sees blocking dependency -> ready=false, 0 writes
        var preBlocked = SolutionUpgradeOperations.HandlePreflightUpgrade(bundle, "Core", McpPayload.From(null));
        Assert.IsFalse(preBlocked.IsError == true, Text(preBlocked));
        Assert.IsFalse(Struct(preBlocked).GetProperty("readyToApplyUpgrade").GetBoolean());
        Assert.AreEqual(1, Struct(preBlocked).GetProperty("dependencyCount").GetInt32());

        // apply_upgrade blocked by dependency -> 0 DeleteAndPromote calls
        var applyBlocked = await SolutionUpgradeOperations.HandleApplyUpgradeAsync(bundle, "Core", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(applyBlocked.IsError == true);
        Assert.AreEqual(0, executed.Count);

        // Clear dependencies, test reverse version rejected
        dependencies.Clear();
        solutions["Core_Upgrade"]["version"] = "0.9.0.0";
        var reverse = await SolutionUpgradeOperations.HandleApplyUpgradeAsync(bundle, "Core", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(reverse.IsError == true);
        StringAssert.Contains(Text(reverse), "must be greater");

        // Restore valid version 2.0.0.0, test dry-run -> 0 writes
        solutions["Core_Upgrade"]["version"] = "2.0.0.0";
        var dry = await SolutionUpgradeOperations.HandleApplyUpgradeAsync(MakeBundle(fake, dryRun: true), "Core", McpPayload.From(null), null, CancellationToken.None);
        Assert.AreEqual("not_executed", Struct(dry).GetProperty("status").GetString());
        Assert.AreEqual(0, executed.Count);

        // Execute DeleteAndPromote
        var ok = await SolutionUpgradeOperations.HandleApplyUpgradeAsync(bundle, "Core", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(ok.IsError == true, Text(ok));
        Assert.AreEqual("upgraded", Struct(ok).GetProperty("status").GetString());
        Assert.IsInstanceOfType<DeleteAndPromoteRequest>(executed.Single());
    }

    [TestMethod]
    public async Task StageAndUpgrade_And_Uninstall_EnforceManagedCheckAndAsyncMessages()
    {
        using var fake = new FakeSdkClient();
        var asyncOpId = Guid.NewGuid();
        var executed = new List<OrganizationRequest>();
        var zipPath = Path.Combine(_dir, "Core_2_0.zip");
        File.WriteAllBytes(zipPath, [0x50, 0x4B, 0x05, 0x06]);

        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            var qe = (QueryExpression)q;
            if (qe.EntityName == "role")
                return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
            if (qe.EntityName == "solution")
            {
                var name = qe.Criteria.Conditions.First(c => c.AttributeName == "uniquename").Values[0]?.ToString() ?? "";
                if (name == "UnmanagedSol")
                    return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "UnmanagedSol", ["version"] = "1.0.0.0", ["ismanaged"] = false }]);
                if (name == "ManagedSol")
                    return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "ManagedSol", ["friendlyname"] = "Managed Sol", ["version"] = "1.0.0.0", ["ismanaged"] = true }]);
            }
            return new EntityCollection();
        };
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is RetrieveDependenciesForUninstallRequest)
                return new RetrieveDependenciesForUninstallResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
            executed.Add(req);
            if (req is StageAndUpgradeAsyncRequest)
                return new StageAndUpgradeAsyncResponse { Results = { ["AsyncOperationId"] = asyncOpId, ["ImportJobKey"] = Guid.NewGuid().ToString("D") } };
            if (req is UninstallSolutionAsyncRequest)
                return new UninstallSolutionAsyncResponse { Results = { ["AsyncOperationId"] = asyncOpId } };
            return new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);

        // StageAndUpgradeAsync executes only StageAndUpgradeAsyncRequest (never DeleteAndPromote)
        var staged = await SolutionUpgradeOperations.HandleStageAndUpgradeAsync(bundle, null,
            McpPayload.From(new JsonObject { ["file_path"] = zipPath, ["async"] = true }), null, CancellationToken.None);
        Assert.IsFalse(staged.IsError == true, Text(staged));
        Assert.AreEqual("queued", Struct(staged).GetProperty("status").GetString());
        Assert.IsInstanceOfType<StageAndUpgradeAsyncRequest>(executed.Single());

        // Uninstall rejects unmanaged solution (does NOT fall back to Delete)
        var unmErr = await SolutionUpgradeOperations.HandleUninstallAsync(bundle, "UnmanagedSol", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsTrue(unmErr.IsError == true);
        StringAssert.Contains(Text(unmErr), "unmanaged");

        // Uninstall declined confirmation -> 0 UninstallSolutionAsyncRequest sent
        var beforeDeclined = executed.Count;
        var declined = await SolutionUpgradeOperations.HandleUninstallAsync(
            MakeBundle(fake, bypass: false), "ManagedSol", McpPayload.From(null),
            (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }), CancellationToken.None);
        Assert.AreEqual(beforeDeclined, executed.Count);
        Assert.IsFalse(declined.IsError == true, Text(declined));

        // Uninstall executes UninstallSolutionAsyncRequest for managed solution
        var uninstalled = await SolutionUpgradeOperations.HandleUninstallAsync(bundle, "ManagedSol", McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(uninstalled.IsError == true, Text(uninstalled));
        Assert.AreEqual("uninstalling", Struct(uninstalled).GetProperty("status").GetString());
        Assert.IsInstanceOfType<UninstallSolutionAsyncRequest>(executed.Last());
    }
}
