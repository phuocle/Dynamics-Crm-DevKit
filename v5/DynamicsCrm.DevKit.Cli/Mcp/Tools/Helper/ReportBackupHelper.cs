using System;
using System.IO;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class ReportBackupHelper
    {
        public static string SaveBackup(string resolvedRdlPath, string datasetName, string workspaceFolder, string envFolder = "default")
        {
            var backupDir = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, "report");
            var baseName = FileColumnTransferHelper.SanitizeFolderName(Path.GetFileNameWithoutExtension(resolvedRdlPath));
            var safeDatasetName = FileColumnTransferHelper.SanitizeFolderName(datasetName);
            var suffix = $"{baseName}-{safeDatasetName}.rdl";
            var bytes = File.ReadAllBytes(resolvedRdlPath);
            return DevKitWorkspaceHelper.CreateUniqueBackupFile(backupDir, Guid.NewGuid(), suffix, stream =>
                stream.Write(bytes, 0, bytes.Length));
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
            string envFolder = "default")
        {
            var backupDir = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, "report");
            var snapshot = new
            {
                reportId = reportId.ToString(),
                name = reportName,
                fileName,
                languageCode,
                description,
                defaultFilter,
                bodyText,
                timestamp = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                timestampUtc = DateTime.UtcNow.ToString("O")
            };
            var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            return DevKitWorkspaceHelper.WriteUniqueBackupText(backupDir, reportId, "update.report.json", json);
        }
    }
}
