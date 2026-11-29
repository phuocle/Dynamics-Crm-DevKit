using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Xrm.Sdk;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class ViewBackupHelper
    {
        public static (string FetchBackupPath, string LayoutBackupPath) SaveBackup(
            string entityName, Guid viewId, string viewName, string currentFetchXml, string currentLayoutXml, string workspaceFolder = "")
        {
            var backupDir = GetBackupDirectory(workspaceFolder, entityName);
            Directory.CreateDirectory(backupDir);

            var timestamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            var fetchFile = $"{viewId:N}_{timestamp}.fetchxml.xml";
            var layoutFile = $"{viewId:N}_{timestamp}.layoutxml.xml";
            var fetchBackupPath = Path.Combine(backupDir, fetchFile);
            var layoutBackupPath = Path.Combine(backupDir, layoutFile);

            WriteBackupFile(fetchBackupPath, viewName, entityName, viewId, currentFetchXml,
                "<!-- (empty — no FetchXML on this view) -->");
            WriteBackupFile(layoutBackupPath, viewName, entityName, viewId, currentLayoutXml,
                "<!-- (empty — no LayoutXML on this view) -->");

            return (fetchBackupPath, layoutBackupPath);
        }

        public static string SaveDeleteBackup(string workspaceFolder, string entityName, Entity view)
        {
            var backupDir = GetBackupDirectory(workspaceFolder, entityName);
            Directory.CreateDirectory(backupDir);

            var timestamp = DateTimeOffset.UtcNow;
            var backupPath = Path.Combine(backupDir, $"{view.Id:N}_{timestamp:yyyyMMddHHmmss}_delete_{Guid.NewGuid():N}.view.json");
            var snapshot = new
            {
                entity = entityName,
                viewId = view.Id,
                viewName = view.GetAttributeValue<string>("name"),
                timestamp,
                description = view.GetAttributeValue<string>("description"),
                queryType = view.GetAttributeValue<int?>("querytype"),
                stateCode = view.GetAttributeValue<OptionSetValue>("statecode")?.Value,
                statusCode = view.GetAttributeValue<OptionSetValue>("statuscode")?.Value,
                fetchXml = view.GetAttributeValue<string>("fetchxml"),
                layoutXml = view.GetAttributeValue<string>("layoutxml"),
                layoutJson = view.GetAttributeValue<string>("layoutjson"),
                columnSetXml = view.GetAttributeValue<string>("columnsetxml"),
                conditionalFormatting = view.GetAttributeValue<string>("conditionalformatting"),
                roleDisplayConditionsXml = view.GetAttributeValue<string>("roledisplayconditionsxml"),
                advancedGroupBy = view.GetAttributeValue<string>("advancedgroupby"),
                offlineSqlQuery = view.GetAttributeValue<string>("offlinesqlquery"),
                enableCrossPartition = view.GetAttributeValue<bool?>("enablecrosspartition"),
                introducedVersion = view.GetAttributeValue<string>("introducedversion")
            };
            using var stream = new FileStream(backupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, snapshot, new JsonSerializerOptions { WriteIndented = true });
            return backupPath;
        }

        private static string GetBackupDirectory(string workspaceFolder, string entityName) =>
            Path.Combine(workspaceFolder, ".devkit", "manage_view", entityName);

        private static void WriteBackupFile(string path, string viewName, string entityName, Guid viewId,
            string xml, string emptyPlaceholder)
        {
            var sb = new StringBuilder((xml?.Length ?? 0) + 320);
            sb.AppendLine($"<!-- Backup: {viewName} ({entityName}) -->");
            sb.AppendLine($"<!-- ViewId: {viewId} -->");
            sb.AppendLine($"<!-- Timestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss} -->");
            sb.AppendLine($"<!-- To restore: call manage_ui(resource='view') with action='undo' and pass BOTH files of this backup pair — fetchxml=<.fetchxml.xml path> and layoutxml=<.layoutxml.xml path> -->");
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(xml))
                sb.Append(ViewXmlHelper.PrettyPrintXml(xml));
            else
                sb.Append(emptyPlaceholder);
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }
    }
}
