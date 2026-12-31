#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    internal sealed record MiniSolutionPayloadFile(string RelativePath, byte[] Content);

    /// <summary>
    /// Cross-platform, pure-C# builder for minimal Dataverse Unmanaged Solution ZIP packages
    /// (&lt;Managed&gt;0&lt;/Managed&gt;) supporting CanvasApp/CustomPage, PCF CustomControl, and CustomConnector.
    /// </summary>
    internal static class MiniSolutionZipBuilder
    {
        public const int CustomControlComponentType = 66;
        public const int CanvasAppComponentType = 300;
        public const int ConnectorComponentType = 372;

        private static readonly HashSet<string> ReservedRootEntries = new(StringComparer.OrdinalIgnoreCase)
        {
            "[Content_Types].xml",
            "solution.xml",
            "customizations.xml"
        };

        private static readonly Regex DriveRootRegex = new(@"^[A-Za-z]:", RegexOptions.Compiled);

        public static string GenerateTempSolutionUniqueName() =>
            "devkit_rea_tmp_" + Guid.NewGuid().ToString("N")[..12];

        /// <summary>
        /// Normalizes a ZIP entry path to forward slashes and blocks path traversal or reserved root overwrites.
        /// </summary>
        public static string NormalizeAndValidateEntryPath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("ZIP entry path cannot be empty.", nameof(relativePath));

            if (relativePath.Contains('\0'))
                throw new ArgumentException("ZIP entry path contains invalid null character.", nameof(relativePath));

            var normalized = relativePath.Replace('\\', '/').Trim();
            if (normalized.StartsWith('/') || DriveRootRegex.IsMatch(normalized))
                throw new ArgumentException($"ZIP entry path '{relativePath}' must be relative, not rooted.", nameof(relativePath));

            var segments = normalized.Split('/', StringSplitOptions.None);
            var cleanSegments = new List<string>(segments.Length);
            foreach (var seg in segments)
            {
                if (seg.Length == 0 || seg == ".")
                    continue;
                if (seg == "..")
                    throw new ArgumentException($"ZIP entry path '{relativePath}' cannot contain parent traversal ('..').", nameof(relativePath));
                cleanSegments.Add(seg);
            }

            if (cleanSegments.Count == 0)
                throw new ArgumentException($"ZIP entry path '{relativePath}' resolved to empty path.", nameof(relativePath));

            var result = string.Join("/", cleanSegments);
            if (ReservedRootEntries.Contains(result))
                throw new ArgumentException($"ZIP entry path '{result}' collides with a reserved solution root file.", nameof(relativePath));

            return result;
        }

        public static byte[] BuildZipBytes(
            MiniSolutionMetadata metadata,
            IReadOnlyList<MiniRootComponent> rootComponents,
            IReadOnlyList<MiniSolutionPayloadFile> payloadFiles,
            IReadOnlyList<XElement>? canvasApps = null,
            IReadOnlyList<XElement>? customControls = null,
            IReadOnlyList<XElement>? connectors = null)
        {
            ArgumentNullException.ThrowIfNull(metadata);

            var normalizedPayloads = new List<(string EntryPath, byte[] Content)>();
            var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (payloadFiles != null)
            {
                foreach (var file in payloadFiles)
                {
                    var entryPath = NormalizeAndValidateEntryPath(file.RelativePath);
                    if (!seenEntries.Add(entryPath))
                        throw new ArgumentException($"Duplicate ZIP entry path '{entryPath}'.", nameof(payloadFiles));
                    normalizedPayloads.Add((entryPath, file.Content ?? []));
                }
            }

            var contentTypesXml = SolutionXmlTemplates.BuildContentTypesXml(normalizedPayloads.Select(p => p.EntryPath));
            var solutionXml = SolutionXmlTemplates.BuildSolutionXml(metadata, rootComponents ?? []);
            var customizationsXml = SolutionXmlTemplates.BuildCustomizationsXml(canvasApps, customControls, connectors);

            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteTextEntry(archive, "[Content_Types].xml", contentTypesXml);
                WriteTextEntry(archive, "solution.xml", solutionXml);
                WriteTextEntry(archive, "customizations.xml", customizationsXml);

                foreach (var (entryPath, content) in normalizedPayloads.OrderBy(p => p.EntryPath, StringComparer.OrdinalIgnoreCase))
                {
                    var entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
                    using var stream = entry.Open();
                    stream.Write(content, 0, content.Length);
                }
            }

            return ms.ToArray();
        }

        public static byte[] BuildCanvasAppZip(
            MiniSolutionMetadata metadata,
            string canvasAppName,
            string displayName,
            int canvasAppType,
            byte[] msappBytes,
            string? databaseReferencesJson = null,
            string? connectionReferencesJson = null,
            string? description = null)
        {
            if (string.IsNullOrWhiteSpace(canvasAppName))
                throw new ArgumentException("canvasAppName is required.", nameof(canvasAppName));
            if (msappBytes == null || msappBytes.Length == 0)
                throw new ArgumentException("msappBytes cannot be empty.", nameof(msappBytes));

            var cleanName = canvasAppName.Trim();
            var msappPath = $"CanvasApps/{cleanName}_DocumentUri.msapp";

            var appElement = new XElement("CanvasApp",
                new XElement("Name", cleanName),
                new XElement("DisplayName", string.IsNullOrWhiteSpace(displayName) ? cleanName : displayName.Trim()),
                new XElement("CanvasAppType", canvasAppType),
                new XElement("DocumentUri", $"/{msappPath}"),
                new XElement("Description", description ?? ""),
                new XElement("DatabaseReferences", string.IsNullOrWhiteSpace(databaseReferencesJson) ? "{}" : databaseReferencesJson),
                new XElement("ConnectionReferences", string.IsNullOrWhiteSpace(connectionReferencesJson) ? "{}" : connectionReferencesJson));

            var rootComponents = new[]
            {
                new MiniRootComponent(CanvasAppComponentType, SchemaName: cleanName, Behavior: 0)
            };

            var payloads = new[]
            {
                new MiniSolutionPayloadFile(msappPath, msappBytes)
            };

            return BuildZipBytes(metadata, rootComponents, payloads, canvasApps: [appElement]);
        }

        public static byte[] BuildPcfControlZip(
            MiniSolutionMetadata metadata,
            string controlUniqueName,
            string manifestXml,
            IReadOnlyList<MiniSolutionPayloadFile> controlAssets)
        {
            if (string.IsNullOrWhiteSpace(controlUniqueName))
                throw new ArgumentException("controlUniqueName is required.", nameof(controlUniqueName));
            if (string.IsNullOrWhiteSpace(manifestXml))
                throw new ArgumentException("manifestXml is required.", nameof(manifestXml));

            var cleanName = controlUniqueName.Trim();
            var controlElement = new XElement("CustomControl",
                new XElement("Name", cleanName),
                new XElement("FileName", $"/Controls/{cleanName}/ControlManifest.xml"));

            var rootComponents = new[]
            {
                new MiniRootComponent(CustomControlComponentType, SchemaName: cleanName, Behavior: 0)
            };

            var payloads = new List<MiniSolutionPayloadFile>
            {
                new($"Controls/{cleanName}/ControlManifest.xml", Encoding.UTF8.GetBytes(manifestXml))
            };

            if (controlAssets != null)
            {
                foreach (var asset in controlAssets)
                {
                    var normalizedAsset = asset.RelativePath.Replace('\\', '/').TrimStart('/');
                    var entryPath = normalizedAsset.StartsWith($"Controls/{cleanName}/", StringComparison.OrdinalIgnoreCase)
                        ? normalizedAsset
                        : $"Controls/{cleanName}/{normalizedAsset}";
                    payloads.Add(new MiniSolutionPayloadFile(entryPath, asset.Content));
                }
            }

            return BuildZipBytes(metadata, rootComponents, payloads, customControls: [controlElement]);
        }

        public static byte[] BuildCustomConnectorZip(
            MiniSolutionMetadata metadata,
            string connectorName,
            string displayName,
            string openApiDefinitionJson,
            string? connectionParametersJson = null,
            string? policyTemplateInstancesJson = null)
        {
            if (string.IsNullOrWhiteSpace(connectorName))
                throw new ArgumentException("connectorName is required.", nameof(connectorName));
            if (string.IsNullOrWhiteSpace(openApiDefinitionJson))
                throw new ArgumentException("openApiDefinitionJson is required.", nameof(openApiDefinitionJson));

            var cleanName = connectorName.Trim();
            var openApiPath = $"Connectors/{cleanName}_openapidefinition.json";
            var connParamsPath = $"Connectors/{cleanName}_connectionparameters.json";

            var connectorElement = new XElement("Connector",
                new XElement("name", cleanName),
                new XElement("displayname", string.IsNullOrWhiteSpace(displayName) ? cleanName : displayName.Trim()),
                new XElement("openapidefinition", $"/{openApiPath}"),
                new XElement("connectionparameters", $"/{connParamsPath}"));

            var payloads = new List<MiniSolutionPayloadFile>
            {
                new(openApiPath, Encoding.UTF8.GetBytes(openApiDefinitionJson)),
                new(connParamsPath, Encoding.UTF8.GetBytes(string.IsNullOrWhiteSpace(connectionParametersJson) ? "{}" : connectionParametersJson))
            };

            if (!string.IsNullOrWhiteSpace(policyTemplateInstancesJson))
            {
                var policyPath = $"Connectors/{cleanName}_policytemplateinstances.json";
                connectorElement.Add(new XElement("policytemplateinstances", $"/{policyPath}"));
                payloads.Add(new MiniSolutionPayloadFile(policyPath, Encoding.UTF8.GetBytes(policyTemplateInstancesJson)));
            }

            var rootComponents = new[]
            {
                new MiniRootComponent(ConnectorComponentType, SchemaName: cleanName, Behavior: 0)
            };

            return BuildZipBytes(metadata, rootComponents, payloads, connectors: [connectorElement]);
        }

        private static void WriteTextEntry(ZipArchive archive, string entryName, string content)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var stream = entry.Open();
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
            stream.Write(bytes, 0, bytes.Length);
        }
    }
}
