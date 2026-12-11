using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using CliManageReportTool = DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageAssetsTool;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageReport;

[TestClass]
public sealed class ManageReportToolTests
{
    [TestMethod]
    public void ToolType_RegistersManageReport()
    {
        var toolType = typeof(CliManageReportTool);
        Assert.IsNotNull(toolType.GetCustomAttribute<McpServerToolTypeAttribute>());

        var method = toolType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Single(candidate => candidate.GetCustomAttribute<McpServerToolAttribute>() != null);
        var attribute = method.GetCustomAttribute<McpServerToolAttribute>();

        Assert.AreEqual("manage_assets", attribute!.Name);

        var workerMethod = typeof(ManageReportTool)
            .GetMethod(nameof(ManageReportTool.manage_report))!;
        var prefilter = workerMethod.GetParameters().Single(parameter => parameter.Name == "prefilter");
        Assert.AreEqual(typeof(bool), prefilter.ParameterType);
        Assert.IsTrue((bool)prefilter.DefaultValue!);
    }

    [TestMethod]
    public void ReportBackupHelper_And_HandleUndo_SupportsUpdateAndLocalDatasetBackups()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit-report-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var reportId = Guid.NewGuid();
            Entity? capturedUpdate = null;
            using var fake = new FakeSdkClient
            {
                OnUpdate = e => capturedUpdate = e
            };
            var tool = new ManageReportTool(
                fake.Client,
                new McpDryRunOptions { DryRun = false },
                new McpExecutionContext(false),
                new StubConnInfo(new Uri("https://org.crm.dynamics.com")));

            // 1) Server update backup -> undo restores entity fields
            var updateBackup = ReportBackupHelper.SaveServerUpdateBackup(
                reportId, "Sales Summary", "Sales.rdl", 1033, "Original desc", "<filter/>", "<Report>old</Report>",
                tempRoot, "dev", "org.crm.dynamics.com");
            var handleUndo = typeof(ManageReportTool).GetMethod("HandleUndo", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var updateUndoRes = (CallToolResult)handleUndo.Invoke(tool, new object?[] { updateBackup, null, tempRoot })!;
            Assert.IsFalse(updateUndoRes.IsError == true, ((TextContentBlock)updateUndoRes.Content.First()).Text);
            Assert.IsNotNull(capturedUpdate);
            Assert.AreEqual(reportId, capturedUpdate!.Id);
            Assert.AreEqual("Original desc", capturedUpdate["description"]);
            Assert.AreEqual("<Report>old</Report>", capturedUpdate["bodytext"]);

            // 2) Local dataset backup -> undo restores local .rdl file
            var localRdl = Path.Combine(tempRoot, "LocalReport.rdl");
            File.WriteAllText(localRdl, "<Report>before-dataset-edit</Report>");
            var datasetBackup = ReportBackupHelper.SaveBackup(localRdl, "DSAccounts", tempRoot, "dev", "org.crm.dynamics.com");
            File.WriteAllText(localRdl, "<Report>after-dataset-edit</Report>");

            var datasetUndoRes = (CallToolResult)handleUndo.Invoke(tool, new object?[] { datasetBackup, null, tempRoot })!;
            Assert.IsFalse(datasetUndoRes.IsError == true, ((TextContentBlock)datasetUndoRes.Content.First()).Text);
            Assert.AreEqual("<Report>before-dataset-edit</Report>", File.ReadAllText(localRdl));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class StubConnInfo(Uri uri) : IMcpConnectionInfo
    {
        public Uri? ConnectedOrgUri => uri;
        public string? ConnectedOrgFriendlyName => "Test Org";
        public string? ConnectedOrgUniqueName => "testorg";
        public Version? ConnectedOrgVersion => new(9, 2, 0, 0);
        public Guid TenantId => Guid.Empty;
        public string? EnvironmentId => null;
    }
}
