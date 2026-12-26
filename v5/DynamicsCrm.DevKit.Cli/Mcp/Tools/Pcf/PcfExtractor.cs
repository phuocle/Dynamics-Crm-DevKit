#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Pcf
{
    internal sealed record PcfAssetFile(
        string WebResourceName,
        string RelativePath,
        int WebResourceType,
        byte[] Content);

    internal sealed record PcfExtractResult(
        Guid CustomControlId,
        string Name,
        string? CompatibleDataTypes,
        string? Version,
        bool IsManaged,
        string ManifestXml,
        string? Namespace,
        string? Constructor,
        IReadOnlyList<PcfAssetFile> Assets,
        PcfAssetFile? BundleJs);

    /// <summary>
    /// Extracts a Dataverse PCF control (customcontrol.manifest + all webresources under /cc_&lt;name&gt;/*
    /// such as bundle.js, .css, .resx, and icons).
    /// </summary>
    internal static class PcfExtractor
    {
        private static readonly ColumnSet ControlColumns = new(
            "customcontrolid",
            "name",
            "compatibledatatypes",
            "version",
            "ismanaged",
            "manifest");

        public static PcfExtractResult Extract(IOrganizationService orgService, Guid customControlId)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (customControlId == Guid.Empty)
                throw new ArgumentException("customControlId cannot be empty.", nameof(customControlId));

            var row = orgService.Retrieve("customcontrol", customControlId, ControlColumns)
                ?? throw new InvalidOperationException($"CustomControl '{customControlId:D}' was not found.");

            return BuildExtractResult(orgService, row);
        }

        public static PcfExtractResult ExtractByName(IOrganizationService orgService, string name)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("name is required.", nameof(name));

            var trimmed = name.Trim();
            var query = new QueryExpression("customcontrol")
            {
                NoLock = true,
                TopCount = 1,
                ColumnSet = ControlColumns,
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("name", ConditionOperator.Equal, trimmed) }
                }
            };

            var row = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault()
                ?? throw new InvalidOperationException($"CustomControl '{trimmed}' was not found.");

            return BuildExtractResult(orgService, row);
        }

        public static string SaveToDirectory(PcfExtractResult extracted, string outputDirectory)
        {
            ArgumentNullException.ThrowIfNull(extracted);
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("outputDirectory is required.", nameof(outputDirectory));

            Directory.CreateDirectory(outputDirectory);
            var manifestPath = Path.Combine(outputDirectory, "ControlManifest.xml");
            File.WriteAllText(manifestPath, extracted.ManifestXml, new UTF8Encoding(false));

            foreach (var asset in extracted.Assets)
            {
                var rel = asset.RelativePath.Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrWhiteSpace(rel) || rel.Contains(".."))
                    continue;
                var localPath = Path.Combine(outputDirectory, rel.Replace('/', Path.DirectorySeparatorChar));
                var dir = Path.GetDirectoryName(localPath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllBytes(localPath, asset.Content);
            }

            return manifestPath;
        }

        private static PcfExtractResult BuildExtractResult(IOrganizationService orgService, Entity row)
        {
            var name = row.GetAttributeValue<string>("name")?.Trim() ?? row.Id.ToString("D");
            var manifestXml = row.GetAttributeValue<string>("manifest") ?? "";
            var (ns, ctor, versionFromManifest) = ParseManifestHeader(manifestXml);

            var assets = LoadControlWebResources(orgService, name);
            var bundle = assets.FirstOrDefault(a =>
                a.RelativePath.Equals("bundle.js", StringComparison.OrdinalIgnoreCase) ||
                a.RelativePath.EndsWith("/bundle.js", StringComparison.OrdinalIgnoreCase));

            return new PcfExtractResult(
                CustomControlId: row.Id,
                Name: name,
                CompatibleDataTypes: row.GetAttributeValue<string>("compatibledatatypes"),
                Version: row.GetAttributeValue<string>("version") ?? versionFromManifest,
                IsManaged: row.GetAttributeValue<bool>("ismanaged"),
                ManifestXml: manifestXml,
                Namespace: ns,
                Constructor: ctor,
                Assets: assets,
                BundleJs: bundle);
        }

        private static (string? Namespace, string? Constructor, string? Version) ParseManifestHeader(string manifestXml)
        {
            if (string.IsNullOrWhiteSpace(manifestXml))
                return (null, null, null);

            try
            {
                var doc = XDocument.Parse(manifestXml);
                var control = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "control");
                if (control == null)
                    return (null, null, null);

                return (
                    control.Attribute("namespace")?.Value,
                    control.Attribute("constructor")?.Value,
                    control.Attribute("version")?.Value);
            }
            catch
            {
                return (null, null, null);
            }
        }

        private static List<PcfAssetFile> LoadControlWebResources(IOrganizationService orgService, string controlName)
        {
            var prefix1 = $"cc_{controlName}/";
            var prefix2 = $"/cc_{controlName}/";

            var query = new QueryExpression("webresource")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("webresourceid", "name", "webresourcetype", "content"),
                Criteria = new FilterExpression(LogicalOperator.Or)
                {
                    Conditions =
                    {
                        new ConditionExpression("name", ConditionOperator.BeginsWith, prefix1),
                        new ConditionExpression("name", ConditionOperator.BeginsWith, prefix2)
                    }
                }
            };

            var rows = orgService.RetrieveMultiple(query)?.Entities;
            if (rows == null || rows.Count == 0)
                return [];

            var assets = new List<PcfAssetFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var wr in rows)
            {
                var wrName = wr.GetAttributeValue<string>("name")?.Trim() ?? "";
                if (string.IsNullOrWhiteSpace(wrName)) continue;

                var relPath = StripControlPrefix(wrName, prefix1, prefix2);
                if (string.IsNullOrWhiteSpace(relPath) || !seen.Add(relPath))
                    continue;

                var base64 = wr.GetAttributeValue<string>("content") ?? "";
                var bytes = string.IsNullOrWhiteSpace(base64) ? [] : Convert.FromBase64String(base64);
                var wrType = wr.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 0;

                assets.Add(new PcfAssetFile(wrName, relPath, wrType, bytes));
            }

            return assets.OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static string StripControlPrefix(string webResourceName, string prefix1, string prefix2)
        {
            var normalized = webResourceName.Replace('\\', '/');
            if (normalized.StartsWith(prefix2, StringComparison.OrdinalIgnoreCase))
                return normalized[prefix2.Length..].TrimStart('/');
            if (normalized.StartsWith(prefix1, StringComparison.OrdinalIgnoreCase))
                return normalized[prefix1.Length..].TrimStart('/');
            return normalized.TrimStart('/');
        }
    }
}
