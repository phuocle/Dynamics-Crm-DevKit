using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using CliManageReportTool = DynamicsCrm.DevKit.Cli.Mcp.Tools.ManageAssetsTool;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageReport;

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

    [TestMethod]
    public void HandleUndo_DeleteBackup_DryRunsReportRecreation()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit-report-delete-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var reportId = Guid.NewGuid();
            var (contentPath, metaPath) = McpUndoPipeline.SaveEnvelopeBinaryBackup(
                tempRoot, "dev", "org.crm.dynamics.com", "manage_assets", "report", "delete",
                reportId, "Monthly Summary", true, ".rdl", Encoding.UTF8.GetBytes("<Report />"),
                new { reportId = reportId.ToString("D"), name = "Monthly Summary", fileName = "Monthly.rdl", languageCode = 1033, reportTypeCode = 1 });
            using var fake = new FakeSdkClient();
            var tool = new ManageReportTool(fake.Client, new McpDryRunOptions { DryRun = true },
                new McpExecutionContext(true), new StubConnInfo(new Uri("https://org.crm.dynamics.com")));
            var handleUndo = typeof(ManageReportTool).GetMethod("HandleUndo", BindingFlags.NonPublic | BindingFlags.Instance)!;

            var result = (CallToolResult)handleUndo.Invoke(tool, new object?[] { contentPath, null, tempRoot })!;
            Assert.IsFalse(result.IsError == true);
            using var structured = System.Text.Json.JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
            Assert.AreEqual("not_executed", structured.RootElement.GetProperty("status").GetString());
            Assert.AreEqual(reportId.ToString("D"), structured.RootElement.GetProperty("reports")[0].GetProperty("reportId").GetString());
            Assert.IsTrue(File.Exists(metaPath));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void HandleUndo_DeleteBackup_RecreatesReportAndRelatedRows()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit-report-delete-undo-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var reportId = Guid.NewGuid();
            var parentReportId = Guid.NewGuid();
            var created = new System.Collections.Generic.List<Entity>();
            using var fake = new FakeSdkClient
            {
                OnCreate = entity =>
                {
                    created.Add(entity);
                    return entity.Id == Guid.Empty ? Guid.NewGuid() : entity.Id;
                }
            };
            var (contentPath, _) = McpUndoPipeline.SaveEnvelopeBinaryBackup(
                tempRoot, "dev", "org.crm.dynamics.com", "manage_assets", "report", "delete",
                reportId, "Monthly Summary", true, ".rdl", Encoding.UTF8.GetBytes("<Report />"),
                new
                {
                    reportId = reportId.ToString("D"),
                    name = "Monthly Summary",
                    fileName = "Monthly.rdl",
                    languageCode = 1033,
                    description = "Restored description",
                    reportTypeCode = 2,
                    parentReportId = parentReportId.ToString("D"),
                    defaultFilter = "<filter />",
                    reportEntities = new object[] { "account", "", 12 },
                    reportCategories = new object[] { 4, "bad" },
                    reportVisibilities = new object[] { 1, "bad" }
                });
            var tool = new ManageReportTool(fake.Client, new McpDryRunOptions { DryRun = false },
                new McpExecutionContext(false), new StubConnInfo(new Uri("https://org.crm.dynamics.com")));
            var handleUndo = typeof(ManageReportTool).GetMethod("HandleUndo", BindingFlags.NonPublic | BindingFlags.Instance)!;

            var result = (CallToolResult)handleUndo.Invoke(tool, new object?[] { contentPath, null, tempRoot })!;

            Assert.IsFalse(result.IsError == true, ((TextContentBlock)result.Content.First()).Text);
            var report = created.Single(entity => entity.LogicalName == "report");
            Assert.AreEqual(reportId, report.Id);
            Assert.AreEqual("Monthly.rdl", report["filename"]);
            Assert.AreEqual("Restored description", report["description"]);
            Assert.AreEqual("<filter />", report["defaultfilter"]);
            Assert.AreEqual(parentReportId, ((EntityReference)report["parentreportid"]).Id);
            Assert.AreEqual(4, created.Count);
            Assert.IsTrue(created.Any(entity => entity.LogicalName == "reportentity" && (string)entity["objecttypecode"] == "account"));
            Assert.IsTrue(created.Any(entity => entity.LogicalName == "reportcategory" && ((OptionSetValue)entity["categorycode"]).Value == 4));
            Assert.IsTrue(created.Any(entity => entity.LogicalName == "reportvisibility" && ((OptionSetValue)entity["visibilitycode"]).Value == 1));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void HandleUndo_ServerUpdateBackup_DryRunsAndRejectsMissingReportId()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "devkit-report-update-undo-dry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var validBackup = ReportBackupHelper.SaveServerUpdateBackup(
                Guid.NewGuid(), "Monthly Summary", "Monthly.rdl", 1033, null, null, "<Report />",
                tempRoot, "dev", "org.crm.dynamics.com");
            var invalidBackup = McpUndoPipeline.SaveEnvelopeBackup(
                tempRoot, "dev", "org.crm.dynamics.com", "manage_assets", "report", "update",
                Guid.NewGuid(), "Broken", true, "update.report.json", new { name = "Broken" });
            using var fake = new FakeSdkClient();
            var tool = new ManageReportTool(fake.Client, new McpDryRunOptions { DryRun = true },
                new McpExecutionContext(true), new StubConnInfo(new Uri("https://org.crm.dynamics.com")));
            var handleUndo = typeof(ManageReportTool).GetMethod("HandleUndo", BindingFlags.NonPublic | BindingFlags.Instance)!;

            var dryRun = (CallToolResult)handleUndo.Invoke(tool, new object?[] { validBackup, null, tempRoot })!;
            var invalid = (CallToolResult)handleUndo.Invoke(tool, new object?[] { invalidBackup, null, tempRoot })!;

            Assert.IsFalse(dryRun.IsError == true);
            StringAssert.Contains(((TextContentBlock)invalid.Content.First()).Text, "missing a valid reportId");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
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
