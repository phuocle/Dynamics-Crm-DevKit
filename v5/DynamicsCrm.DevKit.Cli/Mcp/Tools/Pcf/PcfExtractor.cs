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

        public const int MaxAssetBytes = 50 * 1024 * 1024; // 50 MB safety cap (P2-07)

        public static string SaveToDirectory(PcfExtractResult extracted, string outputDirectory)
        {
            ArgumentNullException.ThrowIfNull(extracted);
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("outputDirectory is required.", nameof(outputDirectory));

            var canonicalRoot = Path.GetFullPath(outputDirectory);
            var rootPrefix = canonicalRoot.EndsWith(Path.DirectorySeparatorChar)
                ? canonicalRoot
                : canonicalRoot + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(canonicalRoot);

            var manifestPath = Path.Combine(canonicalRoot, "ControlManifest.xml");
            File.WriteAllText(manifestPath, extracted.ManifestXml, new UTF8Encoding(false));

            foreach (var asset in extracted.Assets)
            {
                var rel = asset.RelativePath.Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrWhiteSpace(rel) || rel.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(rel))
                    throw new InvalidOperationException($"Unsafe PCF asset path '{asset.RelativePath}'.");
                if (asset.Content.Length > MaxAssetBytes)
                    throw new InvalidOperationException($"PCF asset '{rel}' exceeds maximum allowed size ({MaxAssetBytes} bytes).");

                var localPath = Path.GetFullPath(Path.Combine(canonicalRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!localPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"PCF asset path '{asset.RelativePath}' escapes target directory '{canonicalRoot}'.");

                var dir = Path.GetDirectoryName(localPath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllBytes(localPath, asset.Content);
            }

            return manifestPath;
        }

        /// <summary>
        /// Cross-checks &lt;resources&gt; entries (code, css, resx) in ControlManifest.xml against extracted assets (P2-05).
        /// Returns relative paths declared in manifest that are missing from extracted assets.
        /// </summary>
        public static IReadOnlyList<string> ValidateManifestAssets(string manifestXml, IReadOnlyList<PcfAssetFile> assets)
        {
            if (string.IsNullOrWhiteSpace(manifestXml))
                return ["<empty ControlManifest.xml>"];

            var declared = new List<string>();
            try
            {
                var doc = XDocument.Parse(manifestXml);
                var resources = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "resources");
                if (resources != null)
                {
                    foreach (var el in resources.Elements())
                    {
                        if (el.Name.LocalName is "code" or "css" or "resx")
                        {
                            var path = NormalizeManifestRelativePath(el.Attribute("path")?.Value);
                            if (!string.IsNullOrWhiteSpace(path))
                                declared.Add(path);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // P2-05: Never return empty list on malformed XML — block packaging explicitly
                return [$"<malformed ControlManifest.xml: {ex.Message}>"];
            }

            if (declared.Count == 0)
                return [];

            var available = new HashSet<string>(
                assets.Select(a => NormalizeManifestRelativePath(a.RelativePath))
                      .Where(p => !string.IsNullOrWhiteSpace(p)),
                StringComparer.OrdinalIgnoreCase);

            var missing = new List<string>();
            var hasBundleJs = available.Contains("bundle.js");
            foreach (var req in declared)
            {
                // PCF builds <code path="index.ts" /> into bundle.js at runtime
                if ((req.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || req.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase)) && hasBundleJs)
                    continue;

                // R3-11: Exact normalized relative path matching relative to manifest root (no broad suffix or basename match)
                if (!available.Contains(req))
                    missing.Add(req);
            }
            return missing;
        }

        private static string NormalizeManifestRelativePath(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "";
            var norm = raw.Trim().Replace('\\', '/');
            while (norm.StartsWith("./", StringComparison.Ordinal))
                norm = norm[2..];
            return norm.TrimStart('/');
        }

        private static PcfExtractResult BuildExtractResult(IOrganizationService orgService, Entity row)
        {
            var name = row.GetAttributeValue<string>("name")?.Trim() ?? row.Id.ToString("D");
            var manifestXml = row.GetAttributeValue<string>("manifest") ?? "";
            var (ns, ctor, versionFromManifest) = ParseManifestHeader(manifestXml);

            var assets = LoadControlWebResources(orgService, name, ns, ctor);
            var bundle = assets.FirstOrDefault(a =>
                a.RelativePath.Equals("bundle.js", StringComparison.OrdinalIgnoreCase));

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

        private static List<PcfAssetFile> LoadControlWebResources(
            IOrganizationService orgService,
            string controlName,
            string? manifestNamespace = null,
            string? manifestConstructor = null)
        {
            var prefixes = new List<string>
            {
                $"cc_{controlName}/",
                $"/cc_{controlName}/"
            };
            if (!string.IsNullOrWhiteSpace(manifestNamespace) && !string.IsNullOrWhiteSpace(manifestConstructor))
            {
                var nsCtor = $"{manifestNamespace.Trim()}.{manifestConstructor.Trim()}";
                var p3 = $"cc_{nsCtor}/";
                var p4 = $"/cc_{nsCtor}/";
                if (!prefixes.Contains(p3, StringComparer.OrdinalIgnoreCase)) prefixes.Add(p3);
                if (!prefixes.Contains(p4, StringComparer.OrdinalIgnoreCase)) prefixes.Add(p4);
            }

            var criteria = new FilterExpression(LogicalOperator.Or);
            foreach (var p in prefixes)
                criteria.Conditions.Add(new ConditionExpression("name", ConditionOperator.BeginsWith, p));

            var query = new QueryExpression("webresource")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("webresourceid", "name", "webresourcetype", "content"),
                Criteria = criteria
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

                var relPath = StripControlPrefix(wrName, prefixes);
                if (string.IsNullOrWhiteSpace(relPath) || !seen.Add(relPath))
                    continue;

                var base64 = wr.GetAttributeValue<string>("content") ?? "";
                var bytes = string.IsNullOrWhiteSpace(base64) ? [] : Convert.FromBase64String(base64);
                var wrType = wr.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value ?? 0;

                assets.Add(new PcfAssetFile(wrName, relPath, wrType, bytes));
            }

            return assets.OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static string StripControlPrefix(string webResourceName, IReadOnlyList<string> prefixes)
        {
            var normalized = webResourceName.Replace('\\', '/');
            foreach (var p in prefixes)
            {
                if (normalized.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                    return normalized[p.Length..].TrimStart('/');
            }
            return normalized.TrimStart('/');
        }

        internal static string StripControlPrefix(string webResourceName, string prefix1, string prefix2) =>
            StripControlPrefix(webResourceName, [prefix2, prefix1]);
    }
}
