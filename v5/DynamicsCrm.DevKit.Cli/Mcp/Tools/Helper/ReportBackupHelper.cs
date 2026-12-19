using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using System;
using System.IO;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class ReportBackupHelper
    {
        public static string SaveBackup(
            string resolvedRdlPath,
            string datasetName,
            string workspaceFolder,
            string envFolder = "default",
            string environmentHost = null,
            string backupAction = "update_dataset")
        {
            var baseName = FileColumnTransferHelper.SanitizeFolderName(Path.GetFileNameWithoutExtension(resolvedRdlPath));
            var safeDatasetName = FileColumnTransferHelper.SanitizeFolderName(datasetName);
            var bytes = File.ReadAllBytes(resolvedRdlPath);
            var (contentPath, _) = McpUndoPipeline.SaveEnvelopeBinaryBackup(
                workspaceFolder: workspaceFolder,
                envFolder: envFolder,
                environmentHost: environmentHost,
                tool: "manage_assets",
                resource: "report",
                action: string.IsNullOrWhiteSpace(backupAction) ? "update_dataset" : backupAction,
                objectId: Guid.NewGuid(),
                objectName: $"{baseName}-{safeDatasetName}",
                undoSupported: true,
                contentExtension: ".rdl",
                contentBytes: bytes,
                metadata: new
                {
                    targetPath = resolvedRdlPath,
                    datasetName,
                    fileName = Path.GetFileName(resolvedRdlPath)
                });
            return contentPath;
        }

        public static string SaveServerUpdateBackup(
            Guid reportId,
            string reportName,
            string fileName,
            int? languageCode,
            string description,
            string defaultFilter,
            string bodyText,
            string workspaceFolder,
            string envFolder = "default",
            string environmentHost = null,
            Guid? parentReportId = null,
            string parentReportName = null)
        {
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder: workspaceFolder,
                envFolder: envFolder,
                environmentHost: environmentHost,
                tool: "manage_assets",
                resource: "report",
                action: "update",
                objectId: reportId,
                objectName: reportName,
                undoSupported: true,
                suffixWithExt: "update.report.json",
                data: new
                {
                    reportId = reportId.ToString(),
                    name = reportName,
                    fileName,
                    languageCode,
                    description,
                    defaultFilter,
                    bodyText,
                    parentReportId = parentReportId?.ToString(),
                    parentReportName
                });
        }
    }
}
