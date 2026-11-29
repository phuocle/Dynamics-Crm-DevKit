using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Xrm.Sdk;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class ViewBackupHelper
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static (string FetchBackupPath, string LayoutBackupPath) SaveBackup(
            string entityName, Guid viewId, string viewName, string currentFetchXml, string currentLayoutXml,
            string workspaceFolder = "", string envFolder = "default", string action = "update")
        {
            var backupDir = GetBackupDirectory(workspaceFolder, envFolder, entityName);
            var safeAction = string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();
            var fetchBytes = BuildBackupBytes(viewName, entityName, viewId, currentFetchXml,
                "<!-- (empty — no FetchXML on this view) -->");
            var layoutBytes = BuildBackupBytes(viewName, entityName, viewId, currentLayoutXml,
                "<!-- (empty — no LayoutXML on this view) -->");

            var (fetchBackupPath, layoutBackupPath) = DevKitWorkspaceHelper.CreateUniqueBackupPair(
                backupDir,
                viewId,
                safeAction,
                ".fetchxml.xml",
                ".layoutxml.xml",
                stream => stream.Write(fetchBytes, 0, fetchBytes.Length),
                stream => stream.Write(layoutBytes, 0, layoutBytes.Length));

            return (fetchBackupPath, layoutBackupPath);
        }

        public static string SaveDeleteBackup(string workspaceFolder, string entityName, Entity view, string envFolder = "default")
        {
            var backupDir = GetBackupDirectory(workspaceFolder, envFolder, entityName);
            var timestampUtc = DateTimeOffset.UtcNow;
            var snapshot = new
            {
                entity = entityName,
                viewId = view.Id,
                viewName = view.GetAttributeValue<string>("name"),
                timestamp = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                timestampUtc = timestampUtc.ToString("O"),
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
            var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
            return DevKitWorkspaceHelper.WriteUniqueBackupText(backupDir, view.Id, "delete.view.json", json);
        }

        private static string GetBackupDirectory(string workspaceFolder, string envFolder, string entityName) =>
            DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, "view", entityName);

        private static byte[] BuildBackupBytes(string viewName, string entityName, Guid viewId,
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
            return Utf8NoBom.GetBytes(sb.ToString());
        }
    }
}
