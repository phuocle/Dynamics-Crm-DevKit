#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class WebResourceDependencyXmlHelper
    {
        public static List<string> ParseDependencies(string? dependencyXml)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(dependencyXml))
                return result;

            try
            {
                var doc = XDocument.Parse(dependencyXml);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var dependency in doc.Descendants("Dependency"))
                {
                    var componentType = dependency.Attribute("componentType")?.Value;
                    if (!string.IsNullOrWhiteSpace(componentType) &&
                        !string.Equals(componentType.Trim(), "WebResource", StringComparison.OrdinalIgnoreCase))
                        continue;

                    foreach (var library in dependency.Descendants("Library"))
                    {
                        var name = library.Attribute("name")?.Value?.Trim();
                        if (!string.IsNullOrEmpty(name) && seen.Add(name))
                            result.Add(name);
                    }
                }
            }
            catch
            {
                // Ignore malformed XML rather than breaking detail/REA reads.
            }

            return result;
        }

        public static (string DependencyXml, List<string> ResolvedNames, string? Error) ResolveAndBuildDependencyXml(
            IOrganizationService orgService,
            IEnumerable<string>? dependencies)
        {
            var normalized = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (dependencies != null)
            {
                foreach (var raw in dependencies)
                {
                    var trimmed = raw?.Trim();
                    if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
                        normalized.Add(trimmed);
                }
            }

            if (normalized.Count == 0)
                return ("", [], null);

            var query = new QueryExpression("webresource")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("webresourceid", "webresourceidunique", "name", "displayname", "description", "languagecode"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("name", ConditionOperator.In, normalized.Cast<object>().ToArray())
                    }
                }
            };

            var found = orgService.RetrieveMultiple(query);
            var byName = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase);
            if (found?.Entities != null)
            {
                foreach (var entity in found.Entities)
                {
                    var name = entity.GetAttributeValue<string>("name")?.Trim();
                    if (!string.IsNullOrEmpty(name) && !byName.ContainsKey(name))
                        byName[name] = entity;
                }
            }

            var missing = normalized.Where(n => !byName.ContainsKey(n)).ToList();
            if (missing.Count > 0)
            {
                var label = missing.Count == 1 ? "dependency was" : "dependencies were";
                return ("", [], $"Web resource {label} not found in Dataverse: {string.Join(", ", missing)}.");
            }

            var depElem = new XElement("Dependency", new XAttribute("componentType", "WebResource"));
            var resolvedNames = new List<string>(normalized.Count);
            foreach (var depName in normalized)
            {
                var target = byName[depName];
                var canonicalName = target.GetAttributeValue<string>("name")?.Trim() ?? depName;
                var displayName = target.GetAttributeValue<string>("displayname") ?? "";
                var description = target.GetAttributeValue<string>("description") ?? "";
                var languageCode = target.GetAttributeValue<int?>("languagecode")?.ToString() ?? "";
                var uniqueId = target.GetAttributeValue<Guid>("webresourceidunique");
                if (uniqueId == Guid.Empty)
                    uniqueId = target.Id != Guid.Empty ? target.Id : Guid.NewGuid();

                depElem.Add(new XElement("Library",
                    new XAttribute("name", canonicalName),
                    new XAttribute("displayName", displayName),
                    new XAttribute("languagecode", languageCode),
                    new XAttribute("description", description),
                    new XAttribute("libraryUniqueId", $"{{{uniqueId:D}}}")));
                resolvedNames.Add(canonicalName);
            }

            var xml = new XElement("Dependencies", depElem).ToString(SaveOptions.DisableFormatting);
            return (xml, resolvedNames, null);
        }
    }
}
