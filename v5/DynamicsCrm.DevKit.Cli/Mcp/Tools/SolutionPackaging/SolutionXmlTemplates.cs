#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    internal sealed record MiniSolutionPublisher(
        string UniqueName,
        string DisplayName,
        string CustomizationPrefix,
        int OptionValuePrefix = 10000);

    internal sealed record MiniSolutionMetadata(
        string UniqueName,
        string DisplayName,
        string Version,
        MiniSolutionPublisher Publisher);

    internal sealed record MiniRootComponent(
        int Type,
        string? Id = null,
        string? SchemaName = null,
        int Behavior = 0);

    /// <summary>
    /// Generates strictly escaped, deterministic Dataverse Unmanaged Solution XML documents
    /// ([Content_Types].xml, solution.xml with Managed=0, and minimal customizations.xml).
    /// </summary>
    internal static class SolutionXmlTemplates
    {
        private static readonly XNamespace ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
        private static readonly XNamespace XsiNs = "http://www.w3.org/2001/XMLSchema-instance";

        private static readonly Dictionary<string, string> KnownMimeTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["xml"] = "application/octet-stream",
            ["msapp"] = "application/octet-stream",
            ["json"] = "application/octet-stream",
            ["js"] = "application/octet-stream",
            ["css"] = "application/octet-stream",
            ["resx"] = "application/octet-stream",
            ["png"] = "application/octet-stream",
            ["svg"] = "application/octet-stream",
            ["ico"] = "application/octet-stream",
            ["txt"] = "application/octet-stream"
        };

        public static string BuildContentTypesXml(IEnumerable<string> entryPaths)
        {
            var extensions = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { "xml" };
            if (entryPaths != null)
            {
                foreach (var path in entryPaths)
                {
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    var ext = Path.GetExtension(path).TrimStart('.');
                    if (!string.IsNullOrWhiteSpace(ext))
                        extensions.Add(ext.ToLowerInvariant());
                }
            }

            var root = new XElement(ContentTypesNs + "Types",
                extensions.Select(ext => new XElement(ContentTypesNs + "Default",
                    new XAttribute("Extension", ext),
                    new XAttribute("ContentType", KnownMimeTypes.GetValueOrDefault(ext, "application/octet-stream")))));

            return SerializeXml(new XDocument(new XDeclaration("1.0", "utf-8", null), root));
        }

        public static string BuildSolutionXml(
            MiniSolutionMetadata metadata,
            IReadOnlyList<MiniRootComponent> rootComponents)
        {
            ArgumentNullException.ThrowIfNull(metadata);
            ArgumentNullException.ThrowIfNull(metadata.Publisher);
            ValidateRequired(metadata.UniqueName, nameof(metadata.UniqueName));
            ValidateRequired(metadata.DisplayName, nameof(metadata.DisplayName));
            ValidateRequired(metadata.Version, nameof(metadata.Version));
            ValidateRequired(metadata.Publisher.UniqueName, nameof(metadata.Publisher.UniqueName));
            ValidateRequired(metadata.Publisher.DisplayName, nameof(metadata.Publisher.DisplayName));
            ValidateRequired(metadata.Publisher.CustomizationPrefix, nameof(metadata.Publisher.CustomizationPrefix));

            var rootComponentsElement = new XElement("RootComponents");
            if (rootComponents != null)
            {
                foreach (var rc in rootComponents)
                {
                    var el = new XElement("RootComponent", new XAttribute("type", rc.Type));
                    if (!string.IsNullOrWhiteSpace(rc.Id))
                        el.Add(new XAttribute("id", rc.Id.Trim()));
                    if (!string.IsNullOrWhiteSpace(rc.SchemaName))
                        el.Add(new XAttribute("schemaName", rc.SchemaName.Trim()));
                    el.Add(new XAttribute("behavior", rc.Behavior));
                    rootComponentsElement.Add(el);
                }
            }

            var manifest = new XElement("SolutionManifest",
                new XElement("UniqueName", metadata.UniqueName.Trim()),
                new XElement("LocalizedNames",
                    new XElement("LocalizedName",
                        new XAttribute("description", metadata.DisplayName.Trim()),
                        new XAttribute("languagecode", "1033"))),
                new XElement("Descriptions"),
                new XElement("Version", metadata.Version.Trim()),
                new XElement("Managed", "0"),
                new XElement("Publisher",
                    new XElement("UniqueName", metadata.Publisher.UniqueName.Trim()),
                    new XElement("LocalizedNames",
                        new XElement("LocalizedName",
                            new XAttribute("description", metadata.Publisher.DisplayName.Trim()),
                            new XAttribute("languagecode", "1033"))),
                    new XElement("Descriptions"),
                    new XElement("EMailAddress", new XAttribute(XsiNs + "nil", "true")),
                    new XElement("SupportingWebsiteUrl", new XAttribute(XsiNs + "nil", "true")),
                    new XElement("CustomizationPrefix", metadata.Publisher.CustomizationPrefix.Trim()),
                    new XElement("CustomizationOptionValuePrefix", metadata.Publisher.OptionValuePrefix),
                    new XElement("Addresses")),
                rootComponentsElement,
                new XElement("MissingDependencies"));

            var root = new XElement("ImportExportXml",
                new XAttribute("version", "9.2.0.0"),
                new XAttribute("SolutionPackageVersion", "9.2"),
                new XAttribute("languagecode", "1033"),
                new XAttribute("generatedBy", "DynamicsCrm.DevKit.SolutionREA"),
                new XAttribute(XNamespace.Xmlns + "xsi", XsiNs),
                manifest);

            return SerializeXml(new XDocument(new XDeclaration("1.0", "utf-8", null), root));
        }

        public static string BuildCustomizationsXml(
            IReadOnlyList<XElement>? canvasApps = null,
            IReadOnlyList<XElement>? customControls = null,
            IReadOnlyList<XElement>? connectors = null)
        {
            var root = new XElement("ImportExportXml",
                new XAttribute(XNamespace.Xmlns + "xsi", XsiNs),
                new XElement("Entities"),
                new XElement("Roles"),
                new XElement("Workflows"),
                new XElement("FieldSecurityProfiles"),
                new XElement("Templates"),
                new XElement("EntityMaps"),
                new XElement("EntityRelationships"),
                new XElement("OrganizationSettings"),
                new XElement("optionsets"),
                new XElement("WebResources"),
                new XElement("CustomControls", customControls ?? []),
                new XElement("EntityDataProviders"),
                new XElement("CanvasApps", canvasApps ?? []),
                new XElement("Connectors", connectors ?? []),
                new XElement("Languages", new XElement("Language", "1033")));

            return SerializeXml(new XDocument(new XDeclaration("1.0", "utf-8", null), root));
        }

        private static string SerializeXml(XDocument doc)
        {
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                Indent = true,
                NewLineChars = "\n",
                OmitXmlDeclaration = false
            };

            using var ms = new MemoryStream();
            using (var writer = XmlWriter.Create(ms, settings))
                doc.Save(writer);
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private static void ValidateRequired(string? value, string paramName)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"{paramName} is required.", paramName);
        }
    }
}
