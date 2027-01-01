#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.CanvasApp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Pcf;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Report;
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
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave37PureGoldTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void CanvasAppExtractor_CoversValidationNotFoundAndSaveToDirectory()
    {
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        Assert.ThrowsExactly<ArgumentException>(() => CanvasAppExtractor.Extract(fake.Client, Guid.Empty));
        Assert.ThrowsExactly<ArgumentException>(() => CanvasAppExtractor.ExtractByName(fake.Client, " "));
        Assert.ThrowsExactly<InvalidOperationException>(() => CanvasAppExtractor.ExtractByName(fake.Client, "MissingApp"));

        var outDir = Path.Combine(Path.GetTempPath(), "devkit-ca-ext-" + Guid.NewGuid().ToString("N"));
        try
        {
            var extracted = new CanvasAppExtractResult(
                Guid.NewGuid(),
                "new_MyApp",
                "My App",
                0,
                "canvas_app",
                false,
                "desc",
                "{}",
                "{}",
                "{}",
                Encoding.UTF8.GetBytes("msapp"),
                "MyApp.msapp");
            var saved = CanvasAppExtractor.SaveToDirectory(extracted, outDir);
            Assert.IsTrue(File.Exists(saved));
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "new_MyApp.meta.json")));
            Assert.AreEqual("canvas_app", CanvasAppExtractor.MapKind(0));
            Assert.ThrowsExactly<ArgumentException>(() => CanvasAppExtractor.SaveToDirectory(extracted, ""));
        }
        finally
        {
            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        }
    }

    [TestMethod]
    public void PcfExtractor_CoversValidationNotFoundAndSaveToDirectory()
    {
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        Assert.ThrowsExactly<ArgumentException>(() => PcfExtractor.Extract(fake.Client, Guid.Empty));
        Assert.ThrowsExactly<ArgumentException>(() => PcfExtractor.ExtractByName(fake.Client, " "));
        Assert.ThrowsExactly<InvalidOperationException>(() => PcfExtractor.ExtractByName(fake.Client, "MissingPcf"));

        var outDir = Path.Combine(Path.GetTempPath(), "devkit-pcf-ext-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bundle = new PcfAssetFile("cc_Test/bundle.js", "bundle.js", 3, Encoding.UTF8.GetBytes("console.log(1);"));
            var extracted = new PcfExtractResult(
                Guid.NewGuid(),
                "TestControl",
                "SingleLine.Text",
                "1.0.0",
                false,
                "<manifest/>",
                "Ns",
                "TestControl",
                [bundle],
                bundle);
            var manifestPath = PcfExtractor.SaveToDirectory(extracted, outDir);
            Assert.IsTrue(File.Exists(manifestPath));
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "bundle.js")));
            Assert.ThrowsExactly<ArgumentException>(() => PcfExtractor.SaveToDirectory(extracted, ""));
        }
        finally
        {
            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        }
    }

    [TestMethod]
    public async Task ReportCategoryAndSolutionHelper_SyncCategoriesAsync_CoversSuccessDeleteFailAndCreateFail()
    {
        var reportId = Guid.NewGuid();
        var row1 = Guid.NewGuid();
        var row2 = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("reportcategory", row1) { ["reportcategoryid"] = row1, ["categorycode"] = new OptionSetValue(1) },
            new("reportcategory", row2) { ["reportcategoryid"] = row2, ["categorycode"] = new OptionSetValue(2) }
        });

        // Happy path: keep 1, remove 2, add 3
        var ok = await ReportCategoryAndSolutionHelper.SyncCategoriesAsync(
            fake.Client, reportId, [1, 3],
            _ => Task.CompletedTask,
            (_, _) => Task.CompletedTask);
        Assert.IsNull(ok.Error);
        Assert.AreEqual(1, ok.AddedCodes.Count);
        Assert.AreEqual(1, ok.RemovedCodes.Count);

        // Delete failure
        var delFail = await ReportCategoryAndSolutionHelper.SyncCategoriesAsync(
            fake.Client, reportId, [1, 3],
            _ => Task.CompletedTask,
            (_, _) => throw new InvalidOperationException("delete boom"));
        Assert.AreEqual("delete", delFail.FailedOperation);

        // Create failure
        var addFail = await ReportCategoryAndSolutionHelper.SyncCategoriesAsync(
            fake.Client, reportId, [1, 3],
            _ => throw new InvalidOperationException("create boom"),
            (_, _) => Task.CompletedTask);
        Assert.AreEqual("create", addFail.FailedOperation);

        Assert.IsTrue(ReportCategoryAndSolutionHelper.FormatCategoryCodes([1, 2, 99]).Count == 3);
    }

    [TestMethod]
    public async Task PersonalDashboard_HandleUndoAsync_CoversExistingAndRecreateBranches()
    {
        var ws = Path.Combine(Path.GetTempPath(), "devkit-pdash-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        try
        {
            var dashId = Guid.NewGuid();
            var otherId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var exists = true;

            var fake = new FakeSdkClient();
            fake.OnUpdate = _ => { };
            fake.OnCreate = _ => dashId;
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
                RetrievePrincipalAccessRequest => new RetrievePrincipalAccessResponse { Results = { ["AccessRights"] = AccessRights.ReadAccess | AccessRights.WriteAccess } },
                _ => new OrganizationResponse()
            };
            fake.OnRetrieve = (_, id, _) => exists
                ? new Entity("userform", id) { ["userformid"] = id, ["name"] = "OldDash", ["type"] = new OptionSetValue(0), ["formxml"] = "<form/>" }
                : throw new InvalidOperationException("not found");
            fake.OnRetrieveMultiple = q =>
            {
                if (!exists) return new EntityCollection();
                return new EntityCollection(new List<Entity>
                {
                    new("userform", dashId) { ["userformid"] = dashId, ["name"] = "OldDash", ["type"] = new OptionSetValue(0), ["formxml"] = "<form/>" }
                });
            };

            Task<string> GetWs() => Task.FromResult(ws);
            var bakPath = Path.Combine(ws, "dash.userform.json");
            await File.WriteAllTextAsync(bakPath, $$"""
                {
                    "schemaVersion": 2,
                    "tool": "manage_ui",
                    "resource": "dashboard",
                    "action": "delete",
                    "environmentHost": "test.crm.dynamics.com",
                    "objectId": "{{dashId:D}}",
                    "data": {
                        "id": "{{dashId:D}}",
                        "name": "Restored Dash",
                        "description": "Restored desc",
                        "formxml": "<form><tabs/></form>"
                    }
                }
                """);

            var bundle = MakeBundle(fake);
            var dry = MakeBundle(fake, dryRun: true);
            var payload = P($$"""{"backup_path":"{{bakPath.Replace("\\", "\\\\")}}"}""");

            // solution_name rejected
            Assert.IsTrue((await PersonalDashboardOperations.HandleUndoAsync(bundle, dashId.ToString("D"), "MySol", payload, GetWs, CancellationToken.None)).IsError == true);
            // mismatched id
            Assert.IsTrue((await PersonalDashboardOperations.HandleUndoAsync(bundle, otherId.ToString("D"), null, payload, GetWs, CancellationToken.None)).IsError == true);
            // existing dry-run
            Assert.IsNotNull(await PersonalDashboardOperations.HandleUndoAsync(dry, dashId.ToString("D"), null, payload, GetWs, CancellationToken.None));
            // existing update
            Assert.IsNotNull(await PersonalDashboardOperations.HandleUndoAsync(bundle, dashId.ToString("D"), null, payload, GetWs, CancellationToken.None));

            // missing -> dry-run & recreate
            exists = false;
            Assert.IsNotNull(await PersonalDashboardOperations.HandleUndoAsync(dry, dashId.ToString("D"), null, payload, GetWs, CancellationToken.None));
            Assert.IsNotNull(await PersonalDashboardOperations.HandleUndoAsync(bundle, dashId.ToString("D"), null, payload, GetWs, CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(ws)) Directory.Delete(ws, true);
        }
    }

    [TestMethod]
    public void VirtualProviderInspector_Detail_CoversNotFoundAndAmbiguous()
    {
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "entitydataprovider")
                return new EntityCollection(new List<Entity>
                {
                    new("entitydataprovider", p1) { ["entitydataproviderid"] = p1, ["name"] = "AlphaProvider", ["datasourcelogicalname"] = "new_alpha" },
                    new("entitydataprovider", p2) { ["entitydataproviderid"] = p2, ["name"] = "AlphaProvider Two", ["datasourcelogicalname"] = "new_alpha2" }
                });
            return new EntityCollection();
        };

        // Not found by provider_id
        Assert.IsTrue(VirtualProviderInspector.Inspect(fake.Client, "detail", null, null, P($$"""{"action":"detail","provider_id":"{{Guid.NewGuid():D}}"}""")).IsError == true);
        // Not found by data_source_id
        Assert.IsTrue(VirtualProviderInspector.Inspect(fake.Client, "detail", null, null, P($$"""{"action":"detail","data_source_id":"{{Guid.NewGuid():D}}"}""")).IsError == true);
        // Not found by name
        Assert.IsTrue(VirtualProviderInspector.Inspect(fake.Client, "detail", "NoSuchProvider", null, P("""{"action":"detail"}""")).IsError == true);
        // Ambiguous by name
        Assert.IsTrue(VirtualProviderInspector.Inspect(fake.Client, "detail", "Alpha", null, P("""{"action":"detail"}""")).IsError == true);
    }
}
