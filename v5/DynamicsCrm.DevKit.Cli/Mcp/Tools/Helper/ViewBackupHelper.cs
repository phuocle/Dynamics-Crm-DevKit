using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class ViewBackupHelper
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static (string FetchBackupPath, string LayoutBackupPath) SaveBackup(
            string entityName, Guid viewId, string viewName, string currentFetchXml, string currentLayoutXml,
            string workspaceFolder = "", string envFolder = "default", string action = "update",
            string environmentHost = null)
        {
            var backupDir = GetBackupDirectory(workspaceFolder, envFolder, entityName);
            var safeAction = string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();
            var normalizedHost = McpUndoPipeline.NormalizeHost(environmentHost);
            var fetchBytes = BuildBackupBytes(viewName, entityName, viewId, currentFetchXml,
                "<!-- (empty — no FetchXML on this view) -->", normalizedHost);
            var layoutBytes = BuildBackupBytes(viewName, entityName, viewId, currentLayoutXml,
                "<!-- (empty — no LayoutXML on this view) -->", normalizedHost);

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

        public static string SaveDeleteBackup(string workspaceFolder, string entityName, Entity view, string envFolder = "default", string environmentHost = null)
        {
            var timestampUtc = DateTimeOffset.UtcNow;
            var viewName = view.GetAttributeValue<string>("name");
            var snapshot = new
            {
                entity = entityName,
                viewId = view.Id,
                viewName,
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
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder,
                envFolder,
                environmentHost,
                tool: "manage_ui",
                resource: "view",
                action: "delete",
                objectId: view.Id,
                objectName: viewName,
                undoSupported: true,
                suffixWithExt: "delete.view.json",
                data: snapshot,
                subSegments: entityName);
        }

        public static string ExtractEnvironmentHostFromXmlComment(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return null;
            var match = Regex.Match(content, @"<!--\s*EnvironmentHost:\s*([^\s>]+)\s*-->", RegexOptions.IgnoreCase);
            return match.Success ? McpUndoPipeline.NormalizeHost(match.Groups[1].Value) : null;
        }

        private static string GetBackupDirectory(string workspaceFolder, string envFolder, string entityName) =>
            DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, envFolder, "view", entityName);

        private static byte[] BuildBackupBytes(string viewName, string entityName, Guid viewId,
            string xml, string emptyPlaceholder, string normalizedHost)
        {
            var sb = new StringBuilder((xml?.Length ?? 0) + 380);
            sb.AppendLine($"<!-- Backup: {viewName} ({entityName}) -->");
            sb.AppendLine($"<!-- ViewId: {viewId} -->");
            if (!string.IsNullOrWhiteSpace(normalizedHost))
                sb.AppendLine($"<!-- EnvironmentHost: {normalizedHost} -->");
            sb.AppendLine($"<!-- Timestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss} -->");
            sb.AppendLine($"<!-- To undo: call manage_ui(resource='view', action='undo', payload={{\"backup_path\":\"<.fetchxml.xml>\",\"backup_path2\":\"<.layoutxml.xml>\"}}) -->");
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(xml))
                sb.Append(ViewXmlHelper.PrettyPrintXml(xml));
            else
                sb.Append(emptyPlaceholder);
            return Utf8NoBom.GetBytes(sb.ToString());
        }
    }
}
