#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.CanvasApp
{
    internal sealed record MsappScreenSummary(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("entryPath")] string EntryPath,
        [property: JsonPropertyName("controlCount")] int ControlCount);

    internal sealed record MsappDataSourceSummary(
        string Name,
        string? Type,
        string? LogicalName,
        string? ApiId,
        string? WorkflowEntityId,
        bool IsDataverse,
        bool IsFlow);

    internal sealed record MsappInspectionResult(
        string? DocVersion,
        string? AppName,
        string? DocumentAppType,
        int TotalEntries,
        int AssetCount,
        IReadOnlyList<MsappScreenSummary> Screens,
        IReadOnlyList<MsappDataSourceSummary> DataSources,
        IReadOnlyList<string> DataverseTables,
        IReadOnlyList<string> NonDataverseConnectors,
        IReadOnlyList<string> ReferencedFlowIds,
        IReadOnlyList<string> CodeComponents);

    /// <summary>
    /// Inspects a Dataverse .msapp ZIP package (Custom Page, Canvas App, or Component Library)
    /// without external CLI dependencies: reads Header.json, Properties.json, DataSources.json,
    /// Controls/*.json screens, embedded PCF code components, and Assets count.
    /// </summary>
    internal static class MsappInspector
    {
        public static MsappInspectionResult Inspect(byte[] msappBytes)
        {
            if (msappBytes == null || msappBytes.Length == 0)
                throw new ArgumentException("msappBytes cannot be empty.", nameof(msappBytes));

            using var archive = new ZipArchive(new MemoryStream(msappBytes), ZipArchiveMode.Read);

            string? docVersion = null;
            string? appName = null;
            string? documentAppType = null;
            var screens = new List<MsappScreenSummary>();
            var dataSources = new List<MsappDataSourceSummary>();
            var dataverseTables = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var nonDataverseConnectors = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var flowIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var codeComponents = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var assetCount = 0;

            long totalDecompressed = 0;

            var headerJson = ReadEntryText(archive, "Header.json", ref totalDecompressed);
            if (!string.IsNullOrWhiteSpace(headerJson))
            {
                using var doc = JsonDocument.Parse(headerJson);
                docVersion = GetString(doc.RootElement, "DocVersion");
            }

            var propsJson = ReadEntryText(archive, "Properties.json", ref totalDecompressed);
            if (!string.IsNullOrWhiteSpace(propsJson))
            {
                using var doc = JsonDocument.Parse(propsJson);
                appName = GetString(doc.RootElement, "Name");
                documentAppType = GetString(doc.RootElement, "DocumentAppType");
            }

            var dataSourcesJson = ReadEntryText(archive, "References/DataSources.json", ref totalDecompressed);
            if (!string.IsNullOrWhiteSpace(dataSourcesJson))
                ParseDataSources(dataSourcesJson, dataSources, dataverseTables, nonDataverseConnectors, flowIds);

            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                if (normalized.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !normalized.EndsWith('/'))
                {
                    assetCount++;
                }
                else if (normalized.StartsWith("Controls/", StringComparison.OrdinalIgnoreCase) &&
                         normalized.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    ParseControlFile(entry, normalized, screens, codeComponents, ref totalDecompressed);
                }
            }

            return new MsappInspectionResult(
                DocVersion: docVersion,
                AppName: appName,
                DocumentAppType: documentAppType,
                TotalEntries: archive.Entries.Count,
                AssetCount: assetCount,
                Screens: screens,
                DataSources: dataSources,
                DataverseTables: dataverseTables.ToArray(),
                NonDataverseConnectors: nonDataverseConnectors.ToArray(),
                ReferencedFlowIds: flowIds.ToArray(),
                CodeComponents: codeComponents.ToArray());
        }

        private static void ParseDataSources(
            string json,
            List<MsappDataSourceSummary> dataSources,
            SortedSet<string> dataverseTables,
            SortedSet<string> nonDataverseConnectors,
            SortedSet<string> flowIds)
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("DataSources", out var dsArr) || dsArr.ValueKind != JsonValueKind.Array)
                return;

            foreach (var item in dsArr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var name = GetString(item, "Name") ?? "(unnamed)";
                var type = GetString(item, "Type");
                var logicalName = GetString(item, "LogicalName") ?? GetString(item, "EntitySetName");
                var apiId = GetString(item, "ApiId");
                var workflowEntityId = GetString(item, "WorkflowEntityId");

                var isDataverse =
                    string.Equals(type, "NativeCDSDataSourceInfo", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(type, "OptionSetInfo", StringComparison.OrdinalIgnoreCase) ||
                    (apiId != null && apiId.Contains("commondataservice", StringComparison.OrdinalIgnoreCase));

                var isFlow =
                    !string.IsNullOrWhiteSpace(workflowEntityId) ||
                    (apiId != null && apiId.Contains("logicflows", StringComparison.OrdinalIgnoreCase));

                dataSources.Add(new MsappDataSourceSummary(
                    name, type, logicalName, apiId, workflowEntityId, isDataverse, isFlow));

                if (isDataverse && !string.IsNullOrWhiteSpace(logicalName))
                    dataverseTables.Add(logicalName);

                if (isFlow && !string.IsNullOrWhiteSpace(workflowEntityId))
                    flowIds.Add(workflowEntityId);

                if (!isDataverse && !isFlow && !string.IsNullOrWhiteSpace(apiId))
                    nonDataverseConnectors.Add(apiId);
            }
        }

        private static void ParseControlFile(
            ZipArchiveEntry entry,
            string normalizedPath,
            List<MsappScreenSummary> screens,
            SortedSet<string> codeComponents,
            ref long totalDecompressed)
        {
            var bytes = MsappRewriter.ReadEntryWithTotalCap(entry, ref totalDecompressed, MsappRewriter.MaxTotalDecompressedBytes);
            var json = System.Text.Encoding.UTF8.GetString(bytes);
            if (string.IsNullOrWhiteSpace(json)) return;

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("TopParent", out var top) || top.ValueKind != JsonValueKind.Object)
                return;

            var templateName = top.TryGetProperty("Template", out var tpl) && tpl.ValueKind == JsonValueKind.Object
                ? GetString(tpl, "Name")
                : null;
            var screenName = GetString(top, "Name") ?? Path.GetFileNameWithoutExtension(normalizedPath);

            var count = CountControlsAndCollectCodeComponents(top, codeComponents);
            if (string.Equals(templateName, "screen", StringComparison.OrdinalIgnoreCase))
                screens.Add(new MsappScreenSummary(screenName, normalizedPath, count));
        }

        private static int CountControlsAndCollectCodeComponents(JsonElement node, SortedSet<string> codeComponents)
        {
            var count = 1;
            if (node.TryGetProperty("Template", out var tpl) && tpl.ValueKind == JsonValueKind.Object)
            {
                var isPcf = tpl.TryGetProperty("IsCustomGroupControlTemplate", out var customFlag) && customFlag.ValueKind == JsonValueKind.True;
                var componentName = GetString(tpl, "Name");
                var templateId = GetString(tpl, "Id");
                if (isPcf || (templateId != null && templateId.Contains("pcf", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!string.IsNullOrWhiteSpace(componentName))
                        codeComponents.Add(componentName);
                }
            }

            if (node.TryGetProperty("Children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in children.EnumerateArray())
                {
                    if (child.ValueKind == JsonValueKind.Object)
                        count += CountControlsAndCollectCodeComponents(child, codeComponents);
                }
            }

            return count;
        }

        private static string? ReadEntryText(ZipArchive archive, string entryPath, ref long totalDecompressed)
        {
            var entry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/'), entryPath, StringComparison.OrdinalIgnoreCase));
            if (entry == null) return null;
            var bytes = MsappRewriter.ReadEntryWithTotalCap(entry, ref totalDecompressed, MsappRewriter.MaxTotalDecompressedBytes);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        private static string? GetString(JsonElement obj, string propName)
        {
            if (obj.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString();
            return null;
        }
    }
}
